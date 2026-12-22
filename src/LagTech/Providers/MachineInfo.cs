using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace LagTech.Providers;

/// <summary>全台比較に使う構成情報。起動時に1回だけ読む。</summary>
public sealed record MachineInfo(string Key, string Cpu, string WindowsBuild, string Bios, int MemoryGB, int MemorySticks, int MemoryMTps)
{
    public static unsafe MachineInfo Read()
    {
        using var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        string build = $"{cv?.GetValue("DisplayVersion")} ({cv?.GetValue("CurrentBuild")}.{cv?.GetValue("UBR")})";
        byte[] uuid = []; int sticks = 0, speed = 0; long mb = 0;
        const uint Rsmb = 0x52534D42;
        uint size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        var buf = new byte[size];
        fixed (byte* p = buf) size = GetSystemFirmwareTable(Rsmb, 0, p, size);
        // SMBIOS: 先頭8バイトのヘッダーの後に構造体が並び、各構造体の後ろに文字列（ヌル2つで終端）が続く
        for (int i = 8; i + 4 < size;)
        {
            int type = buf[i], len = buf[i + 1];
            if (len < 4 || type == 127) break;
            if (type == 1 && len >= 24) uuid = buf[(i + 8)..(i + 24)];
            if (type == 17 && len >= 0x17)
            {
                int cap = BitConverter.ToUInt16(buf, i + 0x0C);
                if (cap is not (0 or 0xFFFF))
                {
                    sticks++;
                    mb += cap == 0x7FFF && len >= 0x20 ? BitConverter.ToInt32(buf, i + 0x1C) & 0x7FFFFFFF : (cap & 0x8000) != 0 ? (cap & 0x7FFF) / 1024 : cap;
                    int sp = len >= 0x22 ? BitConverter.ToUInt16(buf, i + 0x20) : 0;
                    if (sp == 0) sp = BitConverter.ToUInt16(buf, i + 0x15);
                    speed = speed == 0 ? sp : Math.Min(speed, sp);
                }
            }
            i += len;
            while (i + 1 < size && (buf[i] != 0 || buf[i + 1] != 0)) i++;
            i += 2;
        }
        // 同じイメージから複製したPCでも重ならないよう、本体固有の UUID から短い識別子を作る（元の値は保存しない）
        string key = Convert.ToHexString(SHA256.HashData(uuid.Length > 0 ? uuid : System.Text.Encoding.UTF8.GetBytes(Environment.MachineName)))[..10].ToLowerInvariant();
        return new(key, (cpu?.GetValue("ProcessorNameString") as string)?.Trim() ?? "不明", build, bios?.GetValue("BIOSVersion") as string ?? "不明", (int)(mb / 1024), sticks, speed);
    }

    [DllImport("kernel32")] private static extern unsafe uint GetSystemFirmwareTable(uint sig, uint id, byte* buf, uint size);
}
