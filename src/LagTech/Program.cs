using System.Runtime.InteropServices;
using LagTech.Core;
using LagTech.Profiles;
using LagTech.UI;
using Monitor = LagTech.Core.Monitor;

namespace LagTech;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if DEV
        const string MutexName = @"Global\LagTech.Dev"; // 開発版は、動作中の配布版と同時に動かせる
#else
        const string MutexName = @"Global\LagTech.SingleInstance";
#endif
        Mutex? single = null; bool first;
        try { single = new Mutex(true, MutexName, out first); }
        catch (UnauthorizedAccessException) { first = false; } // 管理者で動作中のものがある
        using var _ = single;
        if (!first) { PostMessageW(0xFFFF, (uint)MainForm.WmShow, 0, 0); return 0; }

        ApplicationConfiguration.Initialize();
        var settings = AppSettings.Load();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => { if (CrashLog.Write(settings.DataDir, "画面", e.Exception) is { } f) MessageBox.Show("想定外のエラーが起きました。監視は続けています。\n内容を次のファイルに残しました。\n\n" + f, "Lag-Tech"); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) CrashLog.Write(settings.DataDir, "停止", x); };
        var errors = new List<string>();
        var profiles = Profile.LoadAll(Path.Combine(AppSettings.BaseDir, "profiles"), errors);
        var profile = profiles.FirstOrDefault(p => p.ProfileName == settings.Profile) ?? profiles[0];
        using var mon = new Monitor(settings, profile);

        // 画面を出さずに診断結果を1ファイルへ書き出す: LagTech.exe --check 出力先.json
        if (args is ["--check", var output])
        {
            Thread.Sleep(5000);
            Json.Save(output, mon.BuildReport());
            return (int)Diagnosis.Worst(mon.Check());
        }

        using var form = new MainForm(settings, profiles, profile, mon, errors);
        if (args.Contains("--minimized")) { GC.KeepAlive(form.Handle); Application.Run(); }
        else { form.Show(); Application.Run(); }
        return 0;
    }

    [DllImport("user32")] private static extern bool PostMessageW(nint h, uint m, nint w, nint l);
}
