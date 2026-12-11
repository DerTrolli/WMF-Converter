# Builds WmfConverter.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# No downloads, no SDK, no NuGet packages needed.
#   powershell -ExecutionPolicy Bypass -File .\build.ps1

param([string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw   = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path $fw)) { $fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$csc  = Join-Path $fw 'csc.exe'
$winmd = Join-Path $env:WINDIR 'System32\WinMetadata'
if (-not (Test-Path $csc)) { throw "csc.exe not found in $fw (.NET Framework 4.x is required)." }

$src  = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$icon = Join-Path $root 'src\app.ico'
$out  = if ($Out) { $Out } else { Join-Path $root 'dist\WmfConverter.exe' }
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

$refs = @(
    'System.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xml.Linq.dll', 'Microsoft.CSharp.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Xaml.dll',
    (Join-Path $fw 'WPF\PresentationCore.dll'), (Join-Path $fw 'WPF\WindowsBase.dll'),
    # PDF import: the PDF engine built into Windows 10/11 (Windows.Data.Pdf), used through WinRT
    (Join-Path $fw 'System.Runtime.dll'),
    (Join-Path $winmd 'Windows.Foundation.winmd'), (Join-Path $winmd 'Windows.Data.winmd'),
    (Join-Path $winmd 'Windows.Storage.winmd')
) | ForEach-Object { "/r:$_" }

$cscArgs = @('/nologo', '/codepage:65001','/target:winexe', '/platform:anycpu', '/optimize+', "/out:$out") + $refs
if (Test-Path $icon) { $cscArgs += "/win32icon:$icon" }
# company logo (Troll-IT), shown in the settings
$logo = Join-Path $root 'src\logo.png'
if (Test-Path $logo) { $cscArgs += "/resource:$logo,WmfConverter.logo.png" }
# change log, shown in the program ("Was ist neu?") - always the one that belongs to this build
$changelog = Join-Path $root 'CHANGELOG.md'
if (Test-Path $changelog) { $cscArgs += "/resource:$changelog,WmfConverter.CHANGELOG.md" }
$cscArgs += $src

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
Write-Host "Built $out"
