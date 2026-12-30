# Собирает Sakura Clip и установщик: dist\SakuraClip-Setup-<версия>.exe
# Нужны .NET 10 SDK и Visual Studio Build Tools с C++. Ничего не скачивает: .NET для вложения берётся из установленного.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot; $dist = Join-Path $root 'dist'
$work = Join-Path ([IO.Path]::GetTempPath()) 'sakura-clip-build'; $app = Join-Path $work 'app'   # короткий путь: в .NET длинные имена файлов
$version = ([xml](Get-Content (Join-Path $root 'app\SakuraClip.csproj') -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

& cmd.exe /c (Join-Path $root 'engine\build.cmd'); if ($LASTEXITCODE) { throw 'engine build failed' }
foreach ($d in $dist, $work) { New-Item -ItemType Directory -Force $d | Out-Null; Get-ChildItem -LiteralPath $d -Force | Remove-Item -Recurse -Force }
& dotnet publish (Join-Path $root 'app\SakuraClip.csproj') -c Release --no-self-contained -o $app -v q --nologo; if ($LASTEXITCODE) { throw 'app build failed' }
Remove-Item (Join-Path $app '*.pdb')

# Своя копия .NET рядом с программой, чтобы на другом компьютере ничего не доставлять
$dotnet = Split-Path (Get-Command dotnet).Source; $rt = Join-Path $app 'runtime'
$v = (Get-ChildItem (Join-Path $dotnet 'shared\Microsoft.WindowsDesktop.App') -Directory -Filter '10.*' | Where-Object Name -notmatch '-' | Sort-Object { [version]$_.Name } | Select-Object -Last 1).Name
foreach ($p in "host\fxr\$v", "shared\Microsoft.NETCore.App\$v", "shared\Microsoft.WindowsDesktop.App\$v") { $to = Join-Path $rt (Split-Path $p); New-Item -ItemType Directory -Force $to | Out-Null; Copy-Item -LiteralPath (Join-Path $dotnet $p) $to -Recurse }
foreach ($f in 'LICENSE.txt', 'ThirdPartyNotices.txt') { Copy-Item -LiteralPath (Join-Path $dotnet $f) $rt }
Copy-Item (Join-Path $root 'app\fonts\OFL.txt') (Join-Path $app 'Unbounded-OFL.txt'); Copy-Item (Join-Path $root 'LICENSE') (Join-Path $app 'LICENSE.txt')

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'; $wpf = Join-Path (Split-Path $csc) 'WPF'; $info = Join-Path $work 'info.cs'
"using System.Reflection; [assembly: AssemblyTitle(`"Sakura Clip`")] [assembly: AssemblyProduct(`"Sakura Clip`")] [assembly: AssemblyVersion(`"$version.0`")] [assembly: AssemblyFileVersion(`"$version.0`")]" | Set-Content $info -Encoding UTF8
function Build-Setup($out, $extra) {
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$out" "/win32icon:$root\app\sakura-clip.ico" "/win32manifest:$root\installer\setup.manifest" "/lib:$wpf" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.CSharp.dll /r:System.Core.dll $extra "$root\installer\Setup.cs" $info
    if ($LASTEXITCODE) { throw 'installer build failed' }
}
Build-Setup (Join-Path $app 'Uninstall.exe') @()
$zip = Join-Path $work 'payload.zip'; Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, 'Optimal', $false)
$setup = Join-Path $dist "SakuraClip-Setup-$version.exe"; Build-Setup $setup @("/resource:$zip,payload.zip")
"{0}  {1:0.0} MB  SHA256 {2}" -f (Split-Path $setup -Leaf), ((Get-Item $setup).Length / 1MB), (Get-FileHash $setup).Hash
