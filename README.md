# WMF-Konverter

Kleines Windows-Programm, das Bilder, PowerPoint-Folien und PDF-Seiten in **WMF-Dateien** umwandelt, z. B. für
**Lighthouse for MAX** und Etikettendrucker mit Farbbändern.

- Eine Datei: `dist\WmfConverter.exe`. Keine Installation, keine Adminrechte, kein Download.
- 100 % lokal: Das Programm hat keinen Netzwerk-Code. Dateien werden nur gelesen und als .wmf gespeichert.
- Läuft auf Windows 10/11 (nutzt das in Windows eingebaute .NET Framework 4.8).
- Die Einstellungen werden beim Umwandeln und beim Schließen gemerkt.

## Bedienung

1. `WmfConverter.exe` doppelklicken.
2. Bilder, PowerPoint-Dateien, PDFs oder ganze Ordner in die Liste ziehen (oder **Dateien hinzufügen…**).
3. Links unter der Liste, bei **Einstellungen**:
   - **Was wird gedruckt?** **Scharfe Farbflächen** (Logos, Schrift, Symbole) oder **Mit Abstufungen** (Fotos, Schatten, Verläufe).
   - **Farbe der Folie**, z. B. Weiß oder Ocker. Diese Farbe wird nicht gedruckt.
   - **Größe:** Breite in mm, z. B. 50 mm für ein 5-cm-Etikett.
     **Weiße Ränder abschneiden** (Standard: an) entfernt leere Ränder, die Breite gilt dann für das eigentliche Motiv.
   - **Farbbänder:** die vorhandenen ankreuzen.
   - **Feinheit:** Regler *grob ↔ fein* (grob = glatter, kleine Flecken verschwinden; fein = mehr Details) und
     **Farben mischen** (nur bei *Mit Abstufungen*: Zwischentöne aus zwei Farbbändern).
   - **Speichern in:** gleicher Ordner wie die Datei oder ein eigener Ordner; bei Bedarf
     **Zusätzlich eine Datei pro Farbband**.
   - Seltenes (andere Ausgabearten, Raster-Art, Hell/Dunkel-Grenze, Drucker-dpi, echte Farbbandfarben) steht unter
     **Erweiterte Einstellungen…**.
4. Die Vorschau zeigt zwei Bilder: links das **Original**, rechts das **Ergebnis** (so wird gedruckt, mit automatisch
   abgeschnittenen Rändern), darunter groß, **welche Farbbänder für diesen Druck nötig sind**.
   Unter der Vorschau, jeweils für das ausgewählte Bild:
   - **Zuschneiden…**: im Original einen Rahmen neu ziehen, verschieben oder an Ecken/Kanten größer und kleiner
     machen; rechts erscheint sofort das Ergebnis. Dann **Übernehmen**. **Zuschnitt ändern… → Ganzes Bild** hebt ihn auf.
   - **Weißpunkt** / **Schwarzpunkt**, dann ins **Original** klicken: diese Stelle (und alles Hellere bzw. Dunklere) wird
     reines Weiß (nicht gedruckt) bzw. volles Schwarz, z. B. die Sonne und eine dunkle Düne. Ringe im Original
     zeigen, wo gewählt wurde.
   - **Kontrast** und **Details** (feine Linien und kleine Formen bleiben im Punkteraster sichtbar).
     **Bild zurücksetzen** nimmt Weiß-/Schwarzpunkt, Kontrast und Details zurück.
   - **Zoom** im Ergebnis mit **+**/**−** oder dem Mausrad, vergrößert mit der Maus verschieben; der mittlere Knopf zeigt
     wieder das ganze Bild. So lassen sich die einzelnen Druckpunkte prüfen.
   - **Großansicht** (oder Doppelklick auf ein Vorschaubild) öffnet die Vorschau in einem eigenen, großen Fenster, z. B.
     auf dem zweiten Bildschirm; alle Werkzeuge funktionieren dort genauso. Schließen (oder **Zurück**/Esc) holt sie zurück.
   Original und Ergebnis stehen nebeneinander oder untereinander, je nachdem, was das Bild größer zeigt. Die Trennlinie
   zwischen links und rechts lässt sich verschieben; Fenstergröße und Trennlinie werden gemerkt.
   Die Spalte *Status* zeigt *zugeschnitten* bzw. *angepasst*.
5. **In WMF umwandeln** klicken. Die Spalte *Status* zeigt das Ergebnis jeder Datei, **Ordner öffnen** zeigt die fertige Datei.

Alles Weitere (Raster, Detail, Hell/Dunkel-Grenze, andere Ausgabearten, Speicherort) steht unter
**Erweiterte Einstellungen…** in einem eigenen Fenster. Änderungen dort wirken sofort auf die Vorschau.
Weichen die Einstellungen von den beiden Vorlagen ab, steht bei „Was wird gedruckt?“ **Eigene Einstellungen**.
**Einstellungen zurücksetzen** stellt den Anfangszustand wieder her (scharfe Farbflächen, weiße Folie, 50 mm).

### Ausgabefarben

| Option | Wofür |
|---|---|
| Farbe / Graustufen | Normale Bilder (als Pixelbild in der WMF oder mit **Vektorformen** als Flächen) |
| Schwarzweiß - scharf | Logos, Text, Symbole in einer Farbe |
| Schwarzweiß - gerastert | Fotos auf einfarbigen Druckern (nur Pixelbild) |
| **Farbbänder - Flächen** | Mehrfarbige Etiketten mit Volltonfarben, scharfe Vektorflächen ohne Abstufungen |
| **Farbbänder - gerastert** | Mehrfarbige Etiketten mit **Abstufungen**: helleres Rot = rote Punkte, Grau = schwarze Punkte, Schatten bleiben |

### Gerastert: Rasterverfahren und Druckerauflösung

Bei **gerastert** entstehen Punktmuster. Damit sie sauber drucken, werden sie genau in der Auflösung des Druckers
erzeugt (Einstellung **Drucker: 300 dpi**, einmal passend zum Drucker einstellen). Jeder Punkt ist so klein wie ein
Druckerpunkt. Ein größerer Druck bekommt daher automatisch mehr Punkte und damit mehr Details.
Die Größe am besten direkt mit **Breite** einstellen (z. B. 50 mm).

| Raster | Wirkung |
|---|---|
| **Gleichmäßig, ohne Muster** (Standard) | „blaues Rauschen“: Punkte gleichmäßig verteilt, aber ohne erkennbares Gitter und ohne „Würmer“ - ruhige, glatte Verläufe |
| **Geordnet (Bayer)** | gleichmäßiges, regelmäßiges Gitter - saubere Verläufe, das Muster ist aus der Nähe sichtbar |
| **Punktraster (Halbton)** | Punkte wachsen als kleine runde Gruppen (ca. 50 Linien/Zoll). Einzelne Punkte übertragen sich bei Thermotransfer oft schlecht, Gruppen sicherer. Ausprobieren, wenn der Druck blass oder lückenhaft ist. |

(Die früheren Fehlerdiffusions-Raster Stucki und Floyd-Steinberg sahen praktisch gleich aus und sind nur noch über
die Befehlszeile verfügbar; gespeicherte Einstellungen damit öffnen als „Gleichmäßig“.)

**Farbmischung bei „Mit Abstufungen“:** Für jede Farbe werden die Anteile von bis zu vier Punktarten berechnet - zwei
benachbarte Farbbänder, Schwarz und freie Folie -, deren Mischung aus der Entfernung genau diese Farbe ergibt (in
linearem Licht, wie sich Punkte für das Auge mischen). Farben, die kräftiger sind als jedes Farbband (reine
Bildschirmfarben), werden auf die kräftigste druckbare Farbe gleichen Farbtons gelegt: reines Rot, Grün, Gelb,
Blau, Orange drucken vollflächig. Sicherheitsfarben (RAL 3001, 5005, 6032 usw.) drucken vollflächig ohne schwarze
Punkte; Schwarz kommt erst bei deutlich dunkleren Tönen dazu (Dunkelrot, Marineblau, Dunkelbraun). Hellblau bleibt
Blau, Violett wird Blau, Lila = Rot + Blau, Cyan = Grün + Blau. Einzelne verirrte Punkte (unter 4 %) entfallen.

Die **Hell/Dunkel-Grenze** wirkt hier wie ein Dichteregler: höher = mehr Farbe.

### Detail-Regler (grob ↔ fein)

Der **Detail**-Regler (Standard: Mitte) steuert, wie viel geglättet wird.

Bei **gerastert**:
- In der Mitte und Richtung grob werden fast volle Flächen voll gedruckt (keine weißen Löcher im schwarzen Rand),
  und fast leere bleiben leer.
- Harte Kanten (Rand, Zahlen, Schrift) werden scharf geschnitten statt gerastert. Gerastert werden nur weiche
  Bereiche wie helle Farben und Schatten.
- Rauschen aus der Vorlage wird geglättet.
- Grob: stärker geglättet, größere Halbton-Punkte. Fein: feinere Punkte. Ganz rechts: reines, ungeglättetes Raster.

Bei **Vektor**:
- Grob: glattere Umrisse, kleine Flecken verschwinden.
- Fein: Umrisse folgen dem Bild genauer, kleine Details bleiben.

Bei **gerastert** werden die Punkte als winzige Vektor-Quadrate in der WMF gespeichert. Dadurch trennt Lighthouse
auch hier die Farben aus **einer** Datei. Mit „Zusätzlich je Druckfarbe eine WMF“ entstehen außerdem reine
Schwarz/Weiß-Punktbilder je Farbband (Ersatzweg, siehe unten).

**Vektorformen** zeichnet das Bild als gefüllte Flächen nach. Die WMF ist dann in jeder Größe scharf
und meist viel kleiner. Mit **Anzahl Farben** legen Sie fest, auf wie viele Farben reduziert wird.

### Drucken mit Farbbändern (Lighthouse for MAX)

Der Drucker druckt jede Farbe mit einem eigenen Farbband. Ein normales Farbbild verlangt dort CMYK
(Cyan, Magenta, Gelb, Schwarz). Darum druckte es entweder nur einfarbig gerastert oder hielt beim
fehlenden Magenta an.

Mit den beiden **Farbbänder**-Modi entsteht nur Druck in Ihren Farbband-Farben:

- **Farbe der Folie:** die Lighthouse-Folien aus der Bestellliste: Weiß, Gelb, Grün, Rot, Blau, Orange, Schwarz,
  Silbergrau, Braun, Violett, Transparent, Flieder, Hellblau, Ocker (Farben aus den Farbfeldern der Bestellliste),
  oder **Andere Farbe…**. Flächen in dieser Farbe werden **nicht gedruckt**. Auf Weiß wird also kein Weiß gedruckt.
  Auf farbiger Folie wird Weiß mit dem weißen Farbband gedruckt, und Töne ähnlich der Folienfarbe bleiben frei.
- **Vorhandene Farbbänder:** die Lighthouse-Vollfarbbänder Schwarz, Weiß, Rot, Blau, Grün, Gelb, Orange
  (CPMR240-246). Ankreuzen, was Sie haben. Mit **Eigene Farbe…** fügen Sie weitere hinzu.
- **Echte Farbbandfarben:** Das Programm ordnet die Farben des Bildes danach zu, wie die Farbbänder **wirklich** aussehen,
  und die Vorschau zeigt diese Farben. In der WMF stehen trotzdem die reinen Farben (z. B. Grün = 0,255,0), denn nur diese
  trennt Lighthouse als Farben.
  - Standard sind die Farbfelder der **Lighthouse-Bestellliste**: Rot #E52332, Gelb #FFF911, Blau #0051B1,
    Grün #2AA24F, Orange #FD950F.
  - Unter **Erweiterte Einstellungen… → Echte Farbbandfarben…** lässt sich jede Farbe per Klick einstellen.
    **Sicherheitsfarben ISO 3864 / RAL** setzt Rot = RAL 3001 (#9B2423), Gelb = RAL 1003 (#F9A900), Blau = RAL 5005 (#005387),
    Grün = RAL 6032 (#237F52, Notausgang-Grün). Dann drucken Sicherheitszeichen in diesen Farben (GHS, ISO 7010)
    sauber einfarbig statt mit schwarzen oder orangen Punkten gemischt.
  - Befehlszeile: `-looks standard|iso|rein`.
- **Zuordnung** (wie das Programm entscheidet, welches Farbband wohin kommt):
  1. Bunte Farben gehen an das angekreuzte Farbband mit dem **ähnlichsten Farbton** (höchstens 45° entfernt):
     rosa → rot, hellblau → blau, dunkelrot → rot.
  2. Liegen mehrere Farbbänder im Farbton nah beieinander (Orange, Ocker, Gelb, Gold), entscheidet zusätzlich die
     **Helligkeit**: Goldgelb (z. B. FFCC00) → Gelb, Gold/Senf/Dunkelgold → Ocker, Orange/Pfirsich → Orange.
  3. Graue und fast farblose Töne werden mit der **Hell/Dunkel-Grenze** zu Schwarz oder Material/Weiß.
  4. Passt kein Farbband, nimmt das Programm das im Farbwert nächste.
  Die Vorschau zeigt das Ergebnis sofort. Bei **gerastert** wird außerdem die Stärke als Punktdichte gedruckt.
- **Farben mischen** (nur gerastert, Standard: an):
  - **Zwischentöne:** Ein Farbton **zwischen** zwei Farbbändern wird aus Punkten beider Farbbänder gedruckt. Ein Verlauf
    Rot → Orange → Gelb wird so zu einem fließenden Übergang aus roten und gelben Punkten statt einer harten Kante.
    Auch Farben ohne eigenes Farbband entstehen so: **Lila/Violett/Magenta = Rot + Blau**, **Cyan/Türkis = Blau + Grün**.
  - Wie das Programm rechnet: Die Farbtöne werden im Farbraum **OKLab** verglichen (aus sRGB berechnet). Er entspricht
    dem menschlichen Sehen besser als RGB: Lila liegt dort genau zwischen Rot und Blau, Himmelblau nahe bei Blau.
    Das Mischverhältnis wird so gewählt, dass die Punkte zusammen den richtigen Farbton ergeben.
  - Bei weit auseinanderliegenden Farbbändern (Blau/Grün, Blau/Rot) bleibt das Drittel neben jedem Farbband rein:
    **Hellblau und Himmelblau bleiben Blau**, Rosa bleibt Rot. Erst Cyan, Türkis und Lila werden gemischt.
  - Farben, die der Folie entsprechen, bleiben immer ungedruckt.
  - **Dunkle Töne:** Ist Schwarz angekreuzt, bekommen dunkle Farbtöne zusätzlich schwarze Punkte: Dunkelrot = Rot + Schwarz,
    Braun = Orange/Rot + Schwarz. Schatten bleiben so dunkel, statt als helles Rot gedruckt zu werden.
    (Nicht auf dunklem Material, z. B. schwarzer Folie.)
  - Fast reine Flächen bleiben einfarbig, es entstehen keine einzelnen fremden Punkte.
  - Ausschalten, wenn jede Fläche nur ein Farbband bekommen soll.
- Jede Farbe deckt nur ihre eigenen Flächen ab. Nichts wird übereinander gedruckt.
- **Zusätzlich je Druckfarbe eine WMF:** erzeugt z. B. `logo_rot.wmf`, `logo_schwarz.wmf`, `logo_weiss.wmf`.
  Die Flächen darin sind **schwarz gefüllt**. Lighthouse druckt ein Bild in der Farbe, die Sie ihm zuweisen;
  eine schwarze Fläche wird dabei sauber und vollflächig umgesetzt. Der Dateiname sagt, welches Farbband dazugehört.
  Alle Dateien haben denselben Rahmen und passen deckungsgleich übereinander.

**In Lighthouse for MAX 6** (am Drucker getestet):

- **Eine Datei genügt** (Flächen und gerastert): die WMF als **Feste Grafik** einfügen und unter
  *Grafik → Status* einstellen: **„Einfarbige Farbbänder nutzen“** und **„Trenne Farben während des Drucks“**.
  Der Drucker druckt dann jede Farbe nacheinander mit ihrem Farbband.
- **Ersatzweg** mit den Einzeldateien (`_rot`, `_schwarz`, ...): alle auf dieselbe Position und Größe setzen,
  **„Trenne Farben“ ausschalten** und jedem Bild die Volltonfarbe aus seinem Dateinamen zuweisen.
- **Größe:** Lighthouse zeigt WMF-Dateien derzeit etwa 4 % größer an (50 mm erscheinen als ca. 52 mm).
  Bis das geklärt ist, in Lighthouse unter *Darstellung* „Seitenverhältnis behalten“ ankreuzen und die Breite eintragen.

Technischer Hintergrund: Lighthouse folgt Farbwechseln in einer WMF nur, wenn sie genau so aufgebaut ist wie
seine eigenen Cliparts (Ordner `Clipart\CPM`). Der Konverter schreibt Vektor-WMFs deshalb exakt in diesem Aufbau.
Andere, ebenso gültige WMF-Dateien druckt Lighthouse komplett in einer einzigen Farbe.

### PowerPoint-Dateien (.pptx / .ppt)

Braucht ein installiertes Microsoft PowerPoint. Das Programm öffnet eine **Kopie** der Datei schreibgeschützt,
die Originaldatei wird nicht verändert.

Neben den Listen-Knöpfen wählen Sie unter **PowerPoint**, wie eine Datei aufgeteilt wird
(gilt für PowerPoint-Dateien, die danach hinzugefügt werden):

- **Ganze Folie als ein Bild** (Standard): alles auf einer Folie, z. B. Bild und Textfeld darüber, wird **eine** WMF.
- **Jedes Objekt einzeln:** jedes sichtbare Objekt (Bild, Gruppe, Form, Textfeld) wird ein eigener Listeneintrag.
  Nicht benötigte Einträge entfernen Sie einfach.

Leere weiße Ränder werden abgeschnitten, daher gilt die eingestellte Breite für das sichtbare Motiv.

Tipp: Wenn das Motiv in PowerPoint gestaltet wurde, ist die PowerPoint-Datei die bessere Quelle als ein Export.
Der Text wird dabei in hoher Auflösung gerendert und dadurch schärfer.

### PDF-Dateien (.pdf)

Braucht keine Zusatzsoftware: Das Programm nutzt die PDF-Anzeige, die in Windows 10/11 eingebaut ist.
Die PDF wird nur gelesen, nicht verändert. Jede Seite wird **ein** Listeneintrag und auf den bedruckten Bereich
zugeschnitten (leere weiße Ränder fallen weg). **Originalgröße** übernimmt die Größe aus der PDF.

Tipp: Eine PDF direkt aus dem Gestaltungsprogramm (z. B. „Speichern als PDF“ in PowerPoint) ist eine sehr gute Quelle,
weil Schrift und Formen dort scharf gespeichert sind und in hoher Auflösung gelesen werden.
PDFs mit Passwort lassen sich nicht öffnen.

PDFs werden gerastert gelesen (die in Windows eingebaute PDF-Anzeige liefert nur Pixel). Für gestochen scharfe Texte
besser die Original-Datei verwenden (PowerPoint, Word oder SVG, siehe unten).

### Vektorgrafiken: SVG, WMF, EMF, Word und PowerPoint

Diese Dateien enthalten Text, Formen und Linien bereits als **Vektoren**. Das Programm übernimmt sie **direkt**, ohne sie
zu rastern und wieder nachzuzeichnen:

- Text, Formen und Linien bleiben **exakte Vektorflächen**: gestochen scharf in jeder Größe, kein Rauschen, saubere Kanten.
- Jede Fläche bekommt ihr Farbband (gleiche Zuordnung wie bei Bildern). Liegen Flächen übereinander (z. B. weißer Text
  auf rotem Kasten), wird die untere Fläche **exakt ausgeschnitten**: jedes Farbband druckt nur seine eigenen Flächen.
- Nur echte **Bilder** darin (Fotos) werden gerastert und wie gewohnt verarbeitet. Bei **Mit Abstufungen** bekommen
  außerdem helle Farbtöne, die nur mit Punkten gehen (z. B. Rosa), Punkte - aber nur innerhalb ihrer exakten Kontur.
- Die Zeichnung wird auf ihren Inhalt zugeschnitten (ein weißer Seitenhintergrund zählt nicht).

| Datei | Hinweise |
|---|---|
| **SVG** (.svg) | z. B. aus Inkscape, Illustrator, Affinity, Figma oder Office („Als SVG speichern“). Text wird mit den auf diesem PC installierten Schriften umgewandelt. |
| **WMF / EMF** (.wmf, .emf) | Beliebige WMF/EMF-Dateien werden zu **Lighthouse-tauglichen WMFs** mit Farbtrennung umgewandelt. Beim Hinzufügen eines **Ordners** werden WMF/EMF übersprungen (das sind meist frühere Ergebnisse) - einzeln auswählen. Eine WMF im selben Ordner wird nie überschrieben, das Ergebnis heißt dann `…_Lighthouse.wmf`. |
| **Word** (.docx, .doc) | Braucht installiertes Word. Jede Seite wird ein Eintrag. Original bleibt unverändert. |
| **PowerPoint** (.pptx, .ppt) | Text und Formen werden als Vektor übernommen (abschaltbar unter Erweiterte Einstellungen: „PowerPoint/Word: Text und Formen als Vektor übernehmen“). |

### Größe

**Originalgröße der Datei** übernimmt die in der Datei gespeicherte Größe (fehlt sie, wird mit 96 dpi gerechnet).
Vorsicht bei Bildern aus dem Internet: Sie sind oft mit 72 dpi gespeichert, ihre „Originalgröße“ ist dann ein Plakat
(z. B. 75 × 106 cm). Ist das Ergebnis größer als 30 cm, warnt die Vorschau und das Programm fragt vor dem Umwandeln nach.
Gerastert wird höchstens bis ca. 50 × 50 cm, darüber erscheint eine Fehlermeldung statt endloser Rechenzeit.
PowerPoint-Objekte behalten ihre Foliengröße. **Breite … mm** setzt die Breite genau, und die Höhe passt sich an.

## Gut zu wissen

- **IrfanView** zeigt WMF-Dateien nur in ihrer gespeicherten Druckgröße an (50 mm sind 189 Pixel) und vergrößert beim
  Zoomen nur dieses kleine Bild. Das gilt auch für Vektor-Dateien. Lighthouse und Word zeichnen dagegen in jeder Größe neu.
- Transparente Bereiche werden weiß. WMF kennt keine Transparenz; bei Vektor-Ausgabe bleiben Materialflächen leer.
- Unterstützte Eingaben: PNG, JPG, BMP, GIF, TIFF, ICO, SVG, WMF, EMF, .pptx/.ppt, .docx/.doc und .pdf. WebP/HEIC/AVIF gehen nur, wenn die passende
  Windows-Bilderweiterung installiert ist (ungetestet).
- Die exe ist nicht signiert. Auf anderen PCs warnt eventuell Windows SmartScreen.

## Befehlszeile (optional)

```
WmfConverter.exe -h
WmfConverter.exe -mode spot -material weiss -inks schwarz,rot,gelb,blau,gruen -widthmm 50 -separate -out C:\Etiketten C:\Pokal.pptx
WmfConverter.exe -pptobjects -mode spot -widthmm 50 C:\Pokal.pptx      (jedes Objekt einzeln)
WmfConverter.exe -noautocrop -widthmm 50 C:\Logo.png                   (weiße Ränder behalten)
WmfConverter.exe -mode spotdither -whitepoint FCF3E6 -blackpoint 27130E -details 60 -widthmm 50 C:\Dune.webp
WmfConverter.exe -mode spotdither -raster halbton -detail 2 -printerdpi 300 -widthmm 50 -out C:\Etiketten C:\Pokal.pptx
```

In PowerShell mit `Start-Process -Wait` starten, wenn ein Skript auf das Ende warten soll.

## Versionshistorie

Im Programm: **„Was ist neu?“** unten links zeigt das Änderungsprotokoll.

Alle Versionen mit ihren Änderungen stehen in **[CHANGELOG.md](CHANGELOG.md)**. Die Versionsnummer steht im
Fenstertitel. Versionsnummern: Haupt.Neben.Korrektur (2.8.1 → 2.8.2 kleine Änderung, → 2.9.0 neue Funktion,
→ 3.0.0 kompletter Umbau). Neue Versionen werden nach `DEPLOY-CHECKLISTE.md` ausgeliefert.

## Selbst bauen

Der Quellcode liegt in `src\`. Gebaut wird mit dem C#-Compiler, der in Windows enthalten ist
(kein Visual Studio nötig):

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Eine neue Version ausliefern (mit allen Prüfungen): siehe `DEPLOY-CHECKLISTE.md` und `deploy.ps1`.
