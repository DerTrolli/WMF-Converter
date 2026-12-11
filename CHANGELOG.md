# Änderungsprotokoll WMF-Konverter

Alle ausgelieferten Versionen, die neueste oben. Die Versionsnummer steht im Fenstertitel des Programms.
Neue Versionen werden nach `DEPLOY-CHECKLISTE.md` ausgeliefert; jede bekommt hier einen eigenen Abschnitt
`## Vx.y.z – TT.MM.JJJJ` (das Auslieferungsskript `deploy.ps1` prüft das).

## Versionsnummern

Ab V2.8.1 hat jede Version drei Teile: **Haupt.Neben.Korrektur** (z. B. 2.8.1).

| Art der Änderung | Beispiel | wird zu |
|---|---|---|
| kleine Änderung, Fehlerbehebung | Logo eingefügt, Tippfehler, Absturz behoben | 2.8.**1** → 2.8.**2** |
| größere Änderung, neue Funktion | neues Werkzeug, neue Farbmischung | 2.**8**.2 → 2.**9**.0 |
| kompletter Umbau, Überarbeitung oder Aufräumen nach vielen größeren Änderungen | neue Oberfläche, neuer Kern | **2**.9.0 → **3**.0.0 |

Ältere Versionen haben nur zwei Teile (V2.8 = 2.8.0).

## V2.8.1 – 11.12.2026
- **Firmenlogo Troll-IT**: oben rechts in der Karte „Einstellungen“ und unten im Fenster „Erweiterte Einstellungen“
  (dort mit Versionsnummer). Das Logo ist in die exe eingebaut, es wird keine zusätzliche Datei gebraucht.
- In den Dateieigenschaften der exe stehen jetzt Firma „Troll-IT“ und „© 2026 Troll-IT“.
- **Was ist neu?**: unten links im Hauptfenster (und in den Erweiterten Einstellungen) öffnet dieses
  Änderungsprotokoll im Programm. Es ist in die exe eingebaut und gehört immer zur laufenden Version.
- Neue Versionsnummern mit drei Teilen (siehe oben). Diese Version wurde zuerst kurz als V2.9 ausgeliefert.

## V2.8 – 10.12.2026
- **Neue Farbmischung** bei „Mit Abstufungen“: genaue Anteile aus zwei Farbbändern, Schwarz und Folie (physikalisches
  Punktmischmodell + Farbraum-Anpassung wie im Druck-Farbmanagement). Verläufe laufen gleichmäßig statt in Stufen und
  harten Kanten; dunkle Töne gehen sauber in Schwarz über; reine Bildschirmfarben und Sicherheitsfarben drucken
  vollflächig.
- Cyan/Türkis = Grün + Blau (breiterer Übergang Grün-Blau), Hellblau bleibt Blau.
- **Neues Raster „Gleichmäßig, ohne Muster“** (blaues Rauschen) als Standard. Die Raster-Liste hat nur noch drei
  deutlich verschiedene Einträge: Gleichmäßig, Geordnet (Bayer), Punktraster (Halbton).
- Befehlszeile: `-raster gleichmaessig` (Standard).

## V2.7 – 09.12.2026
- **Neue Aufteilung:** Einstellungen links unter der Dateiliste, die Vorschau nutzt rechts die volle Höhe
  (bei 1320 x 880 etwa 3,5-mal so große Vorschaubilder).
- Werkzeuge beim passenden Bild: Zuschneiden/Weiß-/Schwarzpunkt unter dem Original, Zoom unter dem Ergebnis.
- Original und Ergebnis nebeneinander oder untereinander, je nachdem, was größer ist.
- **Großansicht:** Vorschau in einem eigenen, großen Fenster (auch per Doppelklick).
- Fenstergröße, Trennlinie und Großansicht-Fenster werden gemerkt; auf großen Bildschirmen startet das Fenster größer.

## V2.6 – 09.12.2026
- Vorschau mit **zwei Ansichten**: links das Original, rechts das Ergebnis. Zuschnitt und Weiß-/Schwarzpunkt werden im
  Original gewählt (dort ist das ganze Bild zu sehen, ein Zuschnitt bleibt als Rahmen sichtbar, Ringe markieren die
  gewählten Punkte); das Ergebnis zeigt den automatischen Randschnitt, das Punkteraster und den Zoom.
- Beim Zuschneiden folgt das Ergebnis dem Rahmen sofort.
- Die nötigen Farbbänder brechen nicht mehr zwischen Farbfeld und Name um.

## V2.5 – 09.12.2026
- **Zuschneiden als eigener Schritt:** ganzes Bild mit verschiebbarem Rahmen und Anfassern, dann *Übernehmen*.
- **Weißpunkt/Schwarzpunkt** per Klick ins Bild (pro Farbkanal, mit kleiner Toleranz gegen Bildrauschen): z. B. die Sonne
  wird komplett unbedruckt, die dunkle Düne voll schwarz. Gilt auch für Vektor-Dateien.
- **Kontrast** und **Details** (lokaler Kontrast in Druckauflösung, damit dünne Linien im Raster erhalten bleiben).
- **Zoom** in der Vorschau (bis 16 Bildschirmpunkte pro Druckpunkt), Mausrad, Verschieben mit der Maus.
- Die verkleinerte Vorschau zeigt jetzt den echten Farbeindruck des Punkterasters (vorher grobe Blockmuster).
- Befehlszeile: `-whitepoint`, `-blackpoint`, `-contrast`, `-details`.
- Fehlermeldungen mit kaputten Umlauten („groÃŸ“) korrigiert.

## V2.4 – 09.12.2026
- Häufig genutzte Einstellungen sind wieder im Hauptfenster: **Feinheit** (grob ↔ fein), **Farben mischen**,
  **Speichern in** und **Zusätzlich eine Datei pro Farbband**. Unter *Erweiterte Einstellungen* bleibt nur Seltenes.
- Feinheit und Farben mischen schalten die Auswahl *Was wird gedruckt?* nicht mehr auf „Eigene Einstellungen“ um.

## V2.3 – 09.12.2026
- **Weiße Ränder abschneiden** (Standard: an): leere Ränder werden automatisch entfernt, bei Bildern, SVG, WMF/EMF,
  Word, PowerPoint und PDF. Als leer gilt Weiß und bei den Farbband-Modi auch die Farbe der Folie. Leichtes
  JPEG-Rauschen und einzelne Staubpunkte werden ignoriert. Die Breite gilt für das eigentliche Motiv.
- **Zuschneiden in der Vorschau:** Rechteck mit der Maus aufziehen; bei Vektoren wird exakt an der Kante geschnitten.
  Jede Datei behält ihren eigenen Zuschnitt. **Zuschnitt aufheben** stellt alles wieder her.
- Befehlszeile: `-noautocrop` behält die Ränder.

## V2.2 – 09.12.2026
- **Vektor-Eingabe:** SVG, WMF, EMF, Word und PowerPoint werden als **exakte Vektoren** übernommen (Text, Formen, Linien
  gestochen scharf, kein Rastern und Nachzeichnen). Überlagerte Flächen werden exakt ausgeschnitten, nur Bilder werden
  gerastert. Damit wird auch **jede WMF in eine Lighthouse-taugliche WMF** mit Farbtrennung umgewandelt.
- **Word-Dateien** (.docx/.doc) als neue Eingabe, jede Seite wird eine WMF.
- **Farben aus der Lighthouse-Bestellliste:** Farbbänder Schwarz, Weiß, Rot, Blau, Grün, Gelb, Orange mit ihren echten
  Farben; „Farbe der Folie“ mit allen 14 Lighthouse-Folien (inkl. Ocker, Silbergrau, Braun, Violett, Flieder, Hellblau).
- Schwarze Punkte nur noch bei deutlich dunklen Tönen: Sicherheitsfarben (Notausgang-Grün, Signalrot, Signalblau)
  drucken einfarbig.

## V2.1 – 09.12.2026 (zusammen mit V2.2 ausgeliefert)
- **Windows-11-Design:** abgerundete Fenster, Karten und Knöpfe, Windows-11-Schrift (Segoe UI Variable), Titelleiste in
  Fensterfarbe, Windows-11-Schieberegler und schmaler Fortschrittsbalken.
- Grün = **Notausgang-Grün RAL 6032** (#237F52) als Standard.
- Neues Fenster **Echte Farbbandfarben** (unter Erweiterte Einstellungen): jede Farbbandfarbe einstellbar, mit Vorgabe
  **Sicherheitsfarben ISO 3864 / RAL** für Rot, Gelb, Blau, Grün. Befehlszeile `-looks`.

## V2.0 – 08.12.2026
- **Echte Farbe des grünen Farbbands** (Petrolgrün, ca. #20826F) wird berücksichtigt: Petrol, Türkis und Cyan drucken jetzt
  mit dem grünen Farbband statt schwarz/leer bzw. grün-blau gemischt. Bildschirmgrün, Grasgrün, Hellblau und Himmelblau
  bleiben wie bisher. Die WMF enthält weiterhin reines Grün für die Farbtrennung in Lighthouse.
- Vorschau und Farbfelder zeigen das echte Petrolgrün.

## V1.9 – 08.12.2026
- **Farben ohne eigenes Farbband werden gemischt** (gerastert): Lila/Violett/Magenta aus Rot + Blau, Cyan/Türkis aus
  Blau + Grün. Vorher wurden diese Farben grau/schwarz. Die Farbtöne werden dafür im Farbraum OKLab (aus sRGB) verglichen.
  Hellblau bleibt Blau, Verläufe Rot → Gelb und bisherige Motive bleiben praktisch unverändert.
- Testdatei `test-output\Lighthouse-Test\12_sRGB_Farbmischung.wmf` (sRGB-Farbtafel, 60 mm).

## V1.8 – 08.12.2026
- **Neue, moderne Oberfläche** (Windows-11-Stil) mit einfacher Ansicht: „Was wird gedruckt?“ (scharfe Farbflächen /
  mit Abstufungen), Farbe der Folie, Breite, vorhandene Farbbänder. Alles andere unter **Erweiterte Einstellungen…**
  in einem eigenen Fenster.
- Unter der Vorschau steht groß mit Farbfeldern, **welche Farbbänder der Druck braucht** (mit Hinweis, wenn auf farbiger
  Folie Weiß gedruckt wird).
- Neue Knöpfe **Ordner öffnen** (zeigt die fertige Datei) und **Einstellungen zurücksetzen**.
- Beim ersten Start: Farbbänder-Modus und Breite 50 mm statt „Farbe“ und Originalgröße.
- Größere Schrift, das Fenster passt auch auf kleine Laptop-Bildschirme.
- Die Eingabetaste startet nicht mehr versehentlich das Umwandeln. Fehler beim Umwandeln werden zusätzlich als Meldung angezeigt.

## V1.7 – 08.12.2026
- **Fehler behoben:** Bei „Farbbänder - gerastert“ konnten größere gleichmäßige Flächen (z. B. dunkles Grau ab ca. 4 × 4 cm)
  fehlerhaft gespeichert werden und leer oder falsch drucken. Die Punkte werden jetzt in Streifen gespeichert, die nahtlos
  aneinanderpassen. Neuer Test dafür in `tests\regression.ps1`.
- **Dunkle Farbtöne mit Schwarz mischen** (gerastert): Dunkelrot, Braun und Schatten bekommen schwarze Punkte dazu und bleiben dunkel.
  Teil der Option „Farben mischen“ (Befehlszeile weiterhin `-nomix` zum Abschalten).

## V1.6 – 08.12.2026
- Sehr große Ergebnisse (z. B. „Originalgröße“ eines 72-dpi-Internetbildes = 75 × 106 cm) blockieren das Programm nicht mehr:
  Warnung in der Vorschau, Rückfrage vor dem Umwandeln, beim Rastern eine klare Fehlermeldung statt hunderter MB.
- Unerwartete Fehler werden immer mit einer Meldung angezeigt, „zu wenig Arbeitsspeicher“ mit einem Hinweis zur Lösung.

## V1.5 – 08.12.2026
- **Farbübergänge mischen** (gerastert): Farbtöne zwischen zwei Farbbändern werden als Punkte beider Farbbänder gedruckt,
  z. B. ein Verlauf Rot → Gelb. Abschaltbar, Befehlszeile: `-nomix`. Bilder ohne solche Zwischentöne bleiben unverändert.

## V1.4 – 08.12.2026
- Neue Farbe **Ocker** (orange-gold, als Farbband oder als Material/Folie). Ähnliche Farbtöne (Orange, Ocker, Gelb, Gold) werden jetzt zusätzlich nach
  Helligkeit unterschieden. Mit den bisherigen Farbbändern ändert sich am Ergebnis nichts.

## V1.3 – 08.12.2026
- **PDF-Dateien** können jetzt umgewandelt werden: jede Seite wird eine WMF.
- PowerPoint: jede Folie wird jetzt standardmäßig als **ein** Bild umgewandelt (Bild + Text zusammen).
  Die bisherige Aufteilung gibt es weiter unter **PowerPoint: Jedes Objekt einzeln** (Befehlszeile: `-pptobjects`).

## V1.2 – 08.12.2026
- Gerastert schreibt die Einzeldateien je Farbband nur noch, wenn „Zusätzlich je Druckfarbe eine WMF“ angekreuzt ist.

## V1.1 – 08.12.2026
- **Farbbänder - gerastert** funktioniert jetzt auch als **eine Datei** mit „Trenne Farben während des Drucks“:
  die Rasterpunkte werden als Vektor-Quadrate gespeichert, die Lighthouse nach Farben trennt.
- Orange entspricht jetzt dem Lighthouse-Orange (255,102,0).
- Versionsnummer im Fenstertitel, Deploy-Checkliste und Tests im Projekt.

## V1.0 – erste Version
- Vektor-WMFs im Aufbau der Lighthouse-Cliparts: **Farbtrennung in Lighthouse funktioniert** (am Drucker bestätigt).
- Farbbänder-Modi (Flächen / gerastert), Material-Farbe, eigene Farben, PowerPoint-Import, Detail-Regler,
  Rasterverfahren, deutsche Oberfläche.
