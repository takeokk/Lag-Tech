# 配布物を dist/<版番号>/ に作る（古い版の記録や設定を上書きしないため）: テスト → 単一EXE とフォルダ形式を同時にビルド → SHA-256
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$app = 'src/LagTech/LagTech.csproj'
$version = ([xml](Get-Content $app -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = "dist/$version"
if (Get-Process LagTech -ErrorAction SilentlyContinue | Where-Object { $_.Path -like (Join-Path $PSScriptRoot "dist\$version\*") }) { throw "$version が動作中です。終了してからビルドしてください" }
$common = @($app, '-c', 'Release', '-v', 'q', '--nologo')
$jobs = @(
    @{ Name = 'test';   Args = @('build', 'tests/LagTech.Tests/LagTech.Tests.csproj', '-v', 'q', '--nologo', '-p:NoElevate=true', '--artifacts-path', 'artifacts/test') },
    @{ Name = 'single'; Args = @('publish') + $common + @('-p:PublishSingleFile=true', '--artifacts-path', 'artifacts/single', '-o', "$out/single") },
    @{ Name = 'folder'; Args = @('publish') + $common + @('--artifacts-path', 'artifacts/folder', '-o', "$out/folder") }
) | ForEach-Object { Start-Job -Name $_.Name -ArgumentList $PSScriptRoot, $_.Args { param($dir, $a) Set-Location $dir; & dotnet @a; if ($LASTEXITCODE) { throw "exit $LASTEXITCODE" } } }
$jobs | Wait-Job | Out-Null
foreach ($j in $jobs) { if ($j.State -ne 'Completed') { Receive-Job $j -ErrorAction Continue; throw "$($j.Name) のビルドに失敗しました" } }
$jobs | Remove-Job
& artifacts/test/bin/LagTech.Tests/debug_win-x64/LagTech.Tests.exe
if ($LASTEXITCODE) { throw 'テストに失敗しました。dist/ は配布しないでください' }
foreach ($d in "$out/single", "$out/folder") {
    New-Item -ItemType Directory -Force "$d/profiles" | Out-Null
    Copy-Item profiles/*.json "$d/profiles"; Copy-Item -LiteralPath '使い方.txt', 'テスター向け.txt' $d
    # フォルダ形式の LagTech.exe は起動役だけで、中身は LagTech.dll にある
    $h = Get-ChildItem $d -File | Where-Object { $_.Name -in 'LagTech.exe', 'LagTech.dll' } | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash)  $($_.Name)" }
    $h | Out-File "$d/SHA256.txt" -Encoding ascii
    "{0}: {1:N0} MB  {2}" -f $d, ((Get-ChildItem $d -Recurse | Measure-Object Length -Sum).Sum / 1MB), ($h -join ' / ')
}

# 渡すための zip。試験中の記録や設定が混ざらないよう、入れるものを決めておく
$stage = "artifacts/zip/Lag-Tech-$version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($f in 'LagTech.exe', 'SHA256.txt', '使い方.txt', 'テスター向け.txt', 'profiles') { Copy-Item -LiteralPath "$out/single/$f" $stage -Recurse }
Compress-Archive -Path $stage -DestinationPath "$out/Lag-Tech-$version.zip" -Force
"{0}: {1:N0} MB" -f "$out/Lag-Tech-$version.zip", ((Get-Item "$out/Lag-Tech-$version.zip").Length / 1MB)
