# Deploy: builds a new version of dist\WmfConverter.exe and runs every automatic check of DEPLOY-CHECKLISTE.md.
#   powershell -ExecutionPolicy Bypass -File .\deploy.ps1
# Stops at the first failed check. Never touches the user's settings (%APPDATA%\WmfConverter).

param([switch]$AcceptLighthouseChange)   # only after a successful test print of the new layout on the printer
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe  = Join-Path $root 'dist\WmfConverter.exe'
$ok = $true
function Step($text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }
function Fail($text) { Write-Host "FEHLER: $text" -ForegroundColor Red; exit 1 }
function Pass($text) { Write-Host "OK: $text" -ForegroundColor Green }

Step "1. Programm geschlossen?"
if (Get-Process WmfConverter -ErrorAction SilentlyContinue) { Fail "WmfConverter.exe läuft noch - bitte schließen und erneut starten." }
Pass "nicht geöffnet"

Step "2. Versionsnummer erhöht und im Änderungsprotokoll (CHANGELOG.md)?"
$src = Get-Content (Join-Path $root 'src\WmfConverter.cs') -Raw -Encoding UTF8
$version = [regex]::Match($src, 'VersionText\s*=\s*"([^"]+)"').Groups[1].Value
$number  = [regex]::Match($src, 'VersionNumber\s*=\s*"([^"]+)"').Groups[1].Value
if (-not $version -or -not $number) { Fail "VersionText/VersionNumber nicht gefunden in src\WmfConverter.cs" }
# three parts: major.minor.patch (2.8.1 -> 2.8.2 small change/fix, -> 2.9.0 new feature, -> 3.0.0 overhaul)
if ($version -notmatch '^\d+\.\d+\.\d+$') { Fail "VersionText ($version) muss drei Teile haben, z. B. 2.8.2 (siehe DEPLOY-CHECKLISTE.md)" }
if ($number -ne "$version.0") { Fail "VersionNumber ($number) muss $version.0 sein" }
if (Test-Path $exe) {
    $old = (Get-Item $exe).VersionInfo.ProductVersion
    if ($old -eq $version) { Fail "Version $version ist schon ausgeliefert - VersionText in src\WmfConverter.cs erhöhen." }
    Write-Host "bisher: V$old  ->  neu: V$version"
}
$changelog = Join-Path $root 'CHANGELOG.md'
if (-not (Test-Path $changelog)) { Fail "CHANGELOG.md fehlt." }
$cl = Get-Content $changelog -Raw -Encoding UTF8
$heads = [regex]::Matches($cl, '(?m)^## V(\d+(?:\.\d+){1,2}) – \d\d\.\d\d\.\d{4}')
if ($heads.Count -eq 0 -or $heads[0].Groups[1].Value -ne $version) { Fail "CHANGELOG.md: ganz oben fehlt der Abschnitt '## V$version – TT.MM.JJJJ' (mit Datum)." }
if ($heads.Count -gt 1 -and [version]$version -le [version]$heads[1].Groups[1].Value) { Fail "V$version ist nicht höher als die vorige Version V$($heads[1].Groups[1].Value)" }
Pass "V$version"

Step "3. Bauen"
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build.ps1')
if ($LASTEXITCODE -ne 0) { Fail "Build fehlgeschlagen" }
if ((Get-Item $exe).VersionInfo.ProductVersion -ne $version) { Fail "exe meldet nicht V$version" }
# the change log is built into the exe and shown in the program ("Was ist neu?"): it must contain this version
$asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
$res = $asm.GetManifestResourceStream('WmfConverter.CHANGELOG.md')
if (-not $res) { Fail "Änderungsprotokoll fehlt in der exe (build.ps1 bindet CHANGELOG.md ein)" }
$embedded = (New-Object IO.StreamReader($res, [Text.Encoding]::UTF8)).ReadToEnd()
if ($embedded -notmatch "(?m)^## V$([regex]::Escape($version)) – ") { Fail "Änderungsprotokoll in der exe enthält V$version nicht" }
Pass "dist\WmfConverter.exe gebaut, mit Änderungsprotokoll"

Step "4. Regressionstests"
$out = & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tests\regression.ps1') -Exe $exe
$pass = ($out | Select-String '^PASS').Count
$fails = $out | Select-String '^FAIL '
if ($fails) { $fails | ForEach-Object { Write-Host $_ }; Fail "$($fails.Count) Test(s) fehlgeschlagen" }
Pass "$pass Prüfungen bestanden"

Step "5. Lighthouse-Referenz (am Drucker bestätigtes Format)"
$work = Join-Path $env:TEMP 'WmfConverter-Deploy'
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
$p = Start-Process -Wait -PassThru -WindowStyle Hidden -FilePath $exe -ArgumentList @('-mode','spot','-inks','schwarz,rot','-widthmm','40','-noautocrop','-out',"`"$work`"","`"$(Join-Path $root 'tests\reference\Quadrate_rot_schwarz.png')`"")
$new = [IO.File]::ReadAllBytes((Join-Path $work 'Quadrate_rot_schwarz.wmf'))
$ref = [IO.File]::ReadAllBytes((Join-Path $root 'tests\reference\Quadrate_rot_schwarz.wmf'))
if ([Convert]::ToBase64String($new) -ne [Convert]::ToBase64String($ref)) {
    if ($AcceptLighthouseChange) {
        Copy-Item (Join-Path $work 'Quadrate_rot_schwarz.wmf') (Join-Path $root 'tests\reference\Quadrate_rot_schwarz.wmf') -Force
        Write-Host "Referenz aktualisiert (nach erfolgreichem Testdruck)." -ForegroundColor Yellow
    } else {
        Fail "Vektor-WMF weicht vom am Drucker getesteten Format ab. Erst Testdruck in Lighthouse, dann mit -AcceptLighthouseChange erneut starten."
    }
} else { Pass "identisch mit der Referenz" }

Step "6. Fenstertitel zeigt die neue Version?"
$proc = Start-Process $exe -PassThru
$title = ''
for ($i = 0; $i -lt 20 -and -not $title; $i++) { Start-Sleep -Milliseconds 500; $proc.Refresh(); $title = $proc.MainWindowTitle }
Stop-Process -Id $proc.Id -ErrorAction SilentlyContinue   # killed, not closed: does not save settings
if ($title -ne "WMF-Konverter V$version") { Fail "Fenstertitel ist '$title', erwartet 'WMF-Konverter V$version'" }
Pass "'$title'"

Write-Host ""
Write-Host "Fertig: V$version ist ausgeliefert in dist\WmfConverter.exe" -ForegroundColor Green
Write-Host "Noch von Hand (siehe DEPLOY-CHECKLISTE.md): Nutzer informieren, bei Druck-Änderungen Testdruck."
