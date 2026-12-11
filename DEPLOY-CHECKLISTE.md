# Deploy-Checkliste (für jede neue Version)

Jede Änderung, die ausgeliefert wird, bekommt eine **neue Versionsnummer**. So sieht man am Fenstertitel
(„WMF-Konverter V2.8.1“), ob man die neueste Version hat.

## Vorher

1. **Versionsnummer erhöhen**, nur an einer Stelle: `src\WmfConverter.cs`, `VersionText` und `VersionNumber`
   (drei Teile: Haupt.Neben.Korrektur, siehe `CHANGELOG.md` „Versionsnummern“)
   - kleine Änderung / Fehlerbehebung: 2.8.1 → 2.8.2
   - größere Änderung / neue Funktion: 2.8.2 → 2.9.0
   - kompletter Umbau, Überarbeitung oder Aufräumen nach vielen größeren Änderungen: 2.9.0 → 3.0.0
   - `VersionNumber` = `VersionText` + `.0`, z. B. `"2.8.2.0"`
2. **Änderungsprotokoll** `CHANGELOG.md` ergänzen: ganz oben einen neuen Abschnitt `## V2.8.2 – TT.MM.JJJJ` (Datum der
   Auslieferung) mit kurzen Stichpunkten (deutsch). Das Protokoll wird in die exe eingebaut und ist im Programm
   über „Was ist neu?“ (unten links) und in den Erweiterten Einstellungen lesbar.
3. **Hat sich etwas an Vektor-WMFs oder am Druck geändert?** Dann zuerst einen **Testdruck in Lighthouse**
   (Feste Grafik + Einfarbige Farbbänder + Trenne Farben) mit `tests\reference\Quadrate_rot_schwarz.png`.
   Lighthouse trennt Farben nur bei genau einem bestimmten Aufbau der Datei, siehe README „Technischer Hintergrund“.
4. **Programm schließen** (die exe kann sonst nicht ersetzt werden).

## Ausliefern

5. `powershell -ExecutionPolicy Bypass -File .\deploy.ps1` starten. Das Skript prüft der Reihe nach und bricht beim ersten Fehler ab:
   - Programm ist geschlossen
   - Version hat drei Teile, ist höher als die vorige im `CHANGELOG.md` und steht dort mit Datum
   - Bauen, das Änderungsprotokoll ist in der exe und enthält die neue Version
   - Regressionstests (`tests\regression.ps1`)
   - Vektor-WMF ist byte-genau gleich der am Drucker bestätigten Referenz
     (`tests\reference\Quadrate_rot_schwarz.wmf`). Nur nach erfolgreichem Testdruck (Punkt 3) mit
     `-AcceptLighthouseChange` eine neue Referenz übernehmen.
   - Fenstertitel zeigt die neue Version

## Nicht vergessen

6. **Einstellungen der Nutzer nicht anfassen**: `%APPDATA%\WmfConverter\einstellungen.txt` nie löschen.
7. **Nutzer informieren**: neue Versionsnummer nennen und was sich geändert hat. Alte, mit einer früheren Version
   erzeugte WMF-Dateien bei Druck-Änderungen neu umwandeln lassen.
