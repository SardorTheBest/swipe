# Сборка Swipe встроенным в Windows компилятором. Ничего не скачивает.
#   build.ps1            Swipe.exe рядом со скриптом
#   build.ps1 -Test      test\SwipeTest.exe: проверки на пробной папке
#   build.ps1 -Release   dist\: установщик, портативная версия и контрольные суммы
param([switch]$Test, [switch]$Release)
$ErrorActionPreference = 'Stop'
$version = '1.0.0'

$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"; $wpf = "$fx\WPF"; $md = "$env:WINDIR\System32\WinMetadata"
$src = Join-Path $PSScriptRoot 'src'; $dist = Join-Path $PSScriptRoot 'dist'
$refs = "$wpf\PresentationFramework.dll","$wpf\PresentationCore.dll","$wpf\WindowsBase.dll","$wpf\UIAutomationTypes.dll","$fx\System.Xaml.dll","$fx\System.Core.dll","$fx\System.Web.Extensions.dll","$fx\Microsoft.CSharp.dll","$fx\System.Xml.dll",
  "$fx\System.IO.Compression.dll","$fx\System.IO.Compression.FileSystem.dll","$fx\System.Runtime.dll","$fx\System.Runtime.WindowsRuntime.dll","$fx\System.Runtime.InteropServices.WindowsRuntime.dll","$fx\System.Threading.Tasks.dll",
  "$md\Windows.Foundation.winmd","$md\Windows.Storage.winmd","$md\Windows.Data.winmd" | ForEach-Object { "/r:$_" }

# Номер версии один на все программы.
$ver = Join-Path ([IO.Path]::GetTempPath()) "swipe-version-$PID.cs"
"using System.Reflection;`r`n[assembly: AssemblyVersion(`"$version.0`")]`r`n[assembly: AssemblyFileVersion(`"$version.0`")]`r`n[assembly: AssemblyInformationalVersion(`"$version`")]" | Set-Content $ver -Encoding utf8

function Invoke-Compiler([string]$out, [string[]]$opts) {
  & "$fx\csc.exe" /nologo /utf8output /codepage:65001 /unsafe /optimize+ /platform:x64 /nowarn:1701,1702 "/out:$out" "/win32icon:$src\swipe.ico" "/resource:$src\swipe.ico,swipe.ico" $refs $opts $ver
  if ($LASTEXITCODE -ne 0) { throw "не собралось: $out" }
  "Готово: $out, {0:N0} КБ" -f ((Get-Item $out).Length / 1KB)
}

try {
  $files = Get-ChildItem $src -Filter *.cs | ForEach-Object FullName
  $app = @("/resource:$src\ui.xaml,ui.xaml") + $files
  if ($Test) { Invoke-Compiler (Join-Path $PSScriptRoot 'test\SwipeTest.exe') (@('/target:exe','/main:SwipeTest.Program', (Join-Path $PSScriptRoot 'test\Test.cs')) + $app); return }
  if (-not $Release) { Invoke-Compiler (Join-Path $PSScriptRoot 'Swipe.exe') (@('/target:winexe','/main:Swipe.App') + $app); return }

  New-Item -ItemType Directory -Force $dist | Out-Null
  $exe = Join-Path $dist 'Swipe.exe'; $setup = Join-Path $dist 'Swipe-Setup.exe'; $zip = Join-Path $dist 'Swipe-portable.zip'
  Invoke-Compiler $exe (@('/target:winexe','/main:Swipe.App') + $app)
  Invoke-Compiler $setup @('/target:winexe','/main:SwipeSetup.Program',"/resource:$PSScriptRoot\setup\setup.xaml,setup.xaml","/resource:$exe,Swipe.exe","$PSScriptRoot\setup\Setup.cs")

  Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
  if (Test-Path $zip) { Remove-Item $zip }
  $z = [IO.Compression.ZipFile]::Open($zip, 'Create')
  try {
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $exe, 'Swipe/Swipe.exe')
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, "$PSScriptRoot\setup\portable\protected.txt", 'Swipe/data/protected.txt')
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, "$PSScriptRoot\setup\portable\README.txt", 'Swipe/README.txt')
  } finally { $z.Dispose() }
  Remove-Item $exe

  $sums = foreach ($f in $setup, $zip) { '{0}  {1}' -f (Get-FileHash $f -Algorithm SHA256).Hash.ToLower(), (Split-Path $f -Leaf) }
  [IO.File]::WriteAllText((Join-Path $dist 'SHA256.txt'), ($sums -join "`n") + "`n")
  $sums
} finally { Remove-Item $ver -ErrorAction SilentlyContinue }
