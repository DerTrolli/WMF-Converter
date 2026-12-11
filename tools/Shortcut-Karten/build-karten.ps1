# Builds the cue-card generator (uses the WMF converter's writer) and creates the four cards in this folder.
#   powershell -ExecutionPolicy Bypass -File .\build-karten.ps1
param([string]$Converter)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Converter) { $Converter = Join-Path (Split-Path -Parent (Split-Path -Parent $here)) 'dist\WmfConverter.exe' }
$fw  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$work = Join-Path $env:TEMP 'WmfKarten'
New-Item -ItemType Directory -Force $work | Out-Null
Copy-Item $Converter (Join-Path $work 'WmfConverter.exe') -Force          # the generator loads it from its own folder
$exe = Join-Path $work 'KartenGenerator.exe'
& $csc /nologo /codepage:65001 /target:exe /platform:anycpu /optimize+ "/out:$exe" /r:System.Drawing.dll "/r:$(Join-Path $work 'WmfConverter.exe')" (Join-Path $here 'KartenGenerator.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
& $exe $here
