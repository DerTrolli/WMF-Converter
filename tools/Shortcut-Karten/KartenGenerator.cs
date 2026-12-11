// Generates the keyboard shortcut cue cards (Word/Excel and Windows, German and English) as black vector WMF
// files in the Lighthouse clipart format (via the WMF converter's writer) plus PNG previews.
// Text is converted to outlines, so the WMF needs no fonts on the printing PC.
//   build: see build-karten.ps1

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using WmfConverter;

static class Karten
{
    const float K = 40f;                     // drawing units per mm (1016 dpi)
    static string FontName = "Tahoma";
    static GraphicsPath ink;                 // everything black on the card

    static float U(float mm) { return mm * K; }

    // ---------- primitives ----------

    static float TextWidth(string s, bool bold, float em)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        using (GraphicsPath p = new GraphicsPath())
        {
            p.AddString(s, new FontFamily(FontName), (int)(bold ? FontStyle.Bold : FontStyle.Regular), U(em), new PointF(0, 0), StringFormat.GenericTypographic);
            RectangleF b = p.GetBounds();
            // right edge of the ink (leading spaces shift it); trailing spaces have no ink, add their advance
            int trailing = s.Length - s.TrimEnd(' ').Length;
            return (b.Width <= 0 ? 0 : b.Right / K) + trailing * em * 0.3f;
        }
    }

    static void Text(string s, bool bold, float em, float x, float baselineTop)
    {
        if (string.IsNullOrEmpty(s)) return;
        ink.AddString(s, new FontFamily(FontName), (int)(bold ? FontStyle.Bold : FontStyle.Regular), U(em), new PointF(U(x), U(baselineTop)), StringFormat.GenericTypographic);
    }

    static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
    {
        GraphicsPath p = new GraphicsPath();
        float d = U(r) * 2;
        RectangleF rc = new RectangleF(U(x), U(y), U(w), U(h));
        p.AddArc(rc.X, rc.Y, d, d, 180, 90);
        p.AddArc(rc.Right - d, rc.Y, d, d, 270, 90);
        p.AddArc(rc.Right - d, rc.Bottom - d, d, d, 0, 90);
        p.AddArc(rc.X, rc.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static void Frame(float x, float y, float w, float h, float r, float line)
    {
        using (GraphicsPath p = RoundRect(x, y, w, h, r))
        using (Pen pen = new Pen(Color.Black, U(line)))
        {
            pen.LineJoin = LineJoin.Round;
            p.Widen(pen, null, 0.05f);
            ink.AddPath(p, false);
        }
    }

    static void Fill(params PointF[] mm)
    {
        PointF[] pts = new PointF[mm.Length];
        for (int i = 0; i < mm.Length; i++) pts[i] = new PointF(U(mm[i].X), U(mm[i].Y));
        ink.AddPolygon(pts);
    }

    static void Square(float x, float y, float s) { Fill(new PointF(x, y), new PointF(x + s, y), new PointF(x + s, y + s), new PointF(x, y + s)); }

    // Windows logo: four squares
    static void WinLogo(float x, float y, float size)
    {
        float g = size * 0.1f, s = (size - g) / 2;
        Square(x, y, s); Square(x + s + g, y, s); Square(x, y + s + g, s); Square(x + s + g, y + s + g, s);
    }

    // arrow inside a key cap: dir 0=left 1=right 2=up 3=down
    static void Arrow(float cx, float cy, float len, int dir)
    {
        float hw = len * 0.42f, sh = len * 0.13f, head = len * 0.48f;
        PointF[] a = { new PointF(-len / 2, 0), new PointF(-len / 2 + head, -hw), new PointF(-len / 2 + head, -sh), new PointF(len / 2, -sh),
                       new PointF(len / 2, sh), new PointF(-len / 2 + head, sh), new PointF(-len / 2 + head, hw) };
        for (int i = 0; i < a.Length; i++)
        {
            float x = a[i].X, y = a[i].Y;
            if (dir == 1) x = -x;
            if (dir == 2) { float t = x; x = y; y = t; }
            if (dir == 3) { float t = x; x = y; y = -t; }
            a[i] = new PointF(cx + x, cy + y);
        }
        Fill(a);
    }

    static void Triangle(float x, float cy, float h)   // bullet "▶"
    {
        Fill(new PointF(x, cy - h / 2), new PointF(x + h * 0.85f, cy), new PointF(x, cy + h / 2));
    }

    // ---------- key markup ----------
    // A key string is a list of tokens separated by '|':
    //   plain text  -> bold          ~text~ -> regular (e.g. "or")
    //   [WIN]       -> key cap with Windows logo
    //   [L] [R] [U] [D] -> key cap with arrow left/right/up/down
    //   [text]      -> key cap with bold text
    static float KeyWidth(string key, float em)
    {
        float w = 0;
        foreach (string t in key.Split('|'))
        {
            if (t.Length == 0) continue;
            if (t.StartsWith("[") && t.EndsWith("]"))
            {
                string c = t.Substring(1, t.Length - 2);
                if (c == "WIN" || c == "L" || c == "R" || c == "U" || c == "D") w += em * 1.45f;
                else w += TextWidth(c, true, em) + em * 0.55f;
                w += em * 0.12f;
            }
            else if (t.StartsWith("~")) w += TextWidth(t.Trim('~'), false, em * 0.85f) + em * 0.45f;
            else w += TextWidth(t, true, em);
        }
        return w;
    }

    static void Key(string key, float em, float x, float top, float rowH)
    {
        float cy = top + rowH / 2;
        foreach (string t in key.Split('|'))
        {
            if (t.Length == 0) continue;
            if (t.StartsWith("[") && t.EndsWith("]"))
            {
                string c = t.Substring(1, t.Length - 2);
                float h = rowH * 0.92f, line = Math.Max(0.12f, em * 0.07f);
                float w = (c == "WIN" || c == "L" || c == "R" || c == "U" || c == "D") ? em * 1.45f : TextWidth(c, true, em) + em * 0.55f;
                Frame(x + line / 2, cy - h / 2, w - line, h, h * 0.22f, line);
                if (c == "WIN") WinLogo(x + w / 2 - em * 0.4f, cy - em * 0.4f, em * 0.8f);
                else if (c == "L") Arrow(x + w / 2, cy, em * 0.85f, 0);
                else if (c == "R") Arrow(x + w / 2, cy, em * 0.85f, 1);
                else if (c == "U") Arrow(x + w / 2, cy, em * 0.85f, 2);
                else if (c == "D") Arrow(x + w / 2, cy, em * 0.85f, 3);
                else Text(c, true, em, x + em * 0.27f, cy - em * 0.6f);
                x += w + em * 0.12f;
            }
            else if (t.StartsWith("~"))
            {
                string s = t.Trim('~');
                Text(s, false, em * 0.85f, x + em * 0.15f, cy - em * 0.5f);
                x += TextWidth(s, false, em * 0.85f) + em * 0.45f;
            }
            else
            {
                Text(t, true, em, x, cy - em * 0.6f);
                x += TextWidth(t, true, em);
            }
        }
    }

    // ---------- boxes ----------

    const float Line = 0.22f, Radius = 1.6f, Pad = 0.9f;

    // Box with rows "key = description"; key left (bold), description right-aligned. Font size fits the box.
    // largest font size (mm) at which every row fits the box width and height
    static float FitEm(float w, float h, string[] rows, float maxEm)
    {
        float innerW = w - 2 * Pad, rowH = (h - 2 * Pad * 0.7f) / rows.Length;
        float em = Math.Min(maxEm, rowH * 0.78f);
        for (int guard = 0; guard < 40; guard++)
        {
            bool ok = true;
            foreach (string r in rows)
            {
                string[] kv = r.Split(new[] { " = " }, StringSplitOptions.None);
                float need = KeyWidth(kv[0], em) + (kv.Length > 1 ? TextWidth(kv[1], false, em) + em * 0.5f : 0);
                if (need > innerW) { ok = false; break; }
            }
            if (ok) break;
            em *= 0.96f;
        }
        return em;
    }

    static void ListBox(float x, float y, float w, float h, string[] rows, float maxEm, bool frame)
    {
        if (frame) Frame(x, y, w, h, Radius, Line);
        float rowH = (h - 2 * Pad * 0.7f) / rows.Length;
        float em = FitEm(w, h, rows, maxEm);
        float top = y + Pad * 0.7f;
        foreach (string r in rows)
        {
            string[] kv = r.Split(new[] { " = " }, StringSplitOptions.None);
            Key(kv[0], em, x + Pad, top, rowH);
            if (kv.Length > 1)
            {
                float tw = TextWidth(kv[1], false, em);
                Text(kv[1], false, em, x + w - Pad - tw, top + rowH / 2 - em * 0.6f);
            }
            top += rowH;
        }
    }

    static void Title(string s, float em, float x, float y, float w, int align)   // align 0 left, 1 center, 2 right
    {
        float tw = TextWidth(s, true, em);
        float tx = align == 0 ? x : align == 1 ? x + (w - tw) / 2 : x + w - tw;
        Text(s, true, em, tx, y);
    }

    // ---------- cards ----------

    static void WordExcel(bool de)
    {
        float W = 92, H = 63.5f;
        Frame(0.3f, 0.3f, W - 0.6f, H - 0.6f, 3.2f, 0.18f);          // card outline
        float x1 = 2.0f, w1 = 19.5f, x2 = x1 + w1 + 1.0f, w2 = 32.5f, x3 = x2 + w2 + 1.0f, w3 = W - 2.0f - x3;
        float top = 6.4f, bottomTop = 52.8f, bottomH = H - 1.8f - bottomTop;

        // header row
        Key(de ? "[Strg+]" : "[Ctrl+]", 1.9f, x1, 1.6f, 3.1f);
        Title(de ? "Allgemein" : "Common", 2.5f, x1 + (de ? 7.6f : 7.8f), 1.55f, 20, 0);
        Key(de ? "[Strg+Umschalt+]" : "[Ctrl+Shift+]", 1.9f, x2, 1.6f, 3.1f);
        Title("WORD", 3.4f, x2 + 14, 1.0f, w2 - 14, 1);
        Title(de ? "EXCEL" : "EXCEL (for PC)", 3.4f, x3, 1.0f, w3, 1);

        string[] common = de ? new[] {
            "A = alles markieren", "Z = rückgängig", "Y = wiederholen", "X = ausschneiden", "C = kopieren", "V = einfügen",
            "E = zentrieren", "L = linksbündig", "R = rechtsbündig", "B = Blocksatz", "S = speichern", "O = öffnen",
            "N = neu", "P = drucken", "W = schließen", "K = Hyperlink", "F = suchen", "H = ersetzen", "D = Schriftart" }
        : new[] {
            "A = select all", "B = bold", "I = italic", "Z = undo", "Y = redo", "X = cut", "C = copy", "V = paste",
            "U = underline", "E = align center", "L = align left", "R = align right", "S = save", "O = open",
            "N = new", "P = print", "W = close", "K = hyperlink", "H = find/replace" };
        ListBox(x1, top, w1, bottomTop - 0.8f - top, common, 2.4f, true);

        string[] wordTop = de ? new[] {
            "F = fett", "K = kursiv", "U = unterstrichen", "W = Wörter unterstreichen", "D = doppelt unterstreichen",
            "Q = Kapitälchen", "G = GROSSBUCHSTABEN", "E = Änderungen verfolgen", "Leertaste = geschütztes Leerzeichen" }
        : new[] {
            "W = underline words only", "D = double underline", "K = small caps", "C/V = copy/paste formatting",
            "E = change tracking on/off", "Space = non-breaking space" };
        string[] wordBottom = de ? new[] {
            "Strg+# = tiefgestellt", "Strg+1/2/5 = Zeilenabstand", "Strg+Umschalt+> = Schrift größer", "Strg+< = Schrift kleiner",
            "Strg+Alt+H = hervorheben", "Strg+Alt+K = Kommentar", "Strg+Alt+C/V = Format kopieren/einfügen",
            "Strg+Eingabe = Seitenumbruch", "Umschalt+Eingabe = Zeilenumbruch", "Umschalt+F3 = groß/klein",
            "Strg+Alt+. = … (Auslassung)", "Strg+Alt+R/T = ®/™" }
        : new[] {
            "Ctrl+= = subscript", "Ctrl+Shift+= = superscript", "Ctrl+D = font dialog", "Ctrl+1/2/5 = line spacing",
            "Ctrl+]/[ = font size +/–", "Ctrl+Alt+H = highlight", "Ctrl+Alt+M = comment", "Ctrl+Enter = page break",
            "Shift+Enter = line break", "Shift+F3 = upper/lowercase", "Ctrl+Alt+. = …", "Ctrl+Shift+2,Space = °",
            "Ctrl+Alt+C/R/T = ©/®/™" };
        float total = bottomTop - 0.8f - top, n = wordTop.Length + wordBottom.Length;
        float hTop = total * wordTop.Length / n + 0.6f;
        ListBox(x2, top, w2, hTop, wordTop, 2.4f, true);
        ListBox(x2, top + hTop + 0.8f, w2, total - hTop - 0.8f, wordBottom, 2.4f, true);

        string[] excel = de ? new[] {
            "F2 = Zelle bearbeiten", "Umschalt+Rücktaste = nur aktive Zelle", "Umschalt+Leertaste = Zeile markieren",
            "Strg+Leertaste = Spalte markieren", "Strg+T = Tabelle erstellen", "Alt+F1 = Diagramm erstellen",
            "Strg++ = Zellen einfügen", "Strg+. = heutiges Datum", "Umschalt+F2 = Notiz einfügen",
            "Umschalt+F3 = Funktion einfügen", "Alt+Eingabe = neue Zeile in Zelle", "Alt+F8 = Makros",
            "Strg+5 = durchgestrichen", "Strg+Alt+V = Inhalte einfügen", "Strg+1 = Zellen formatieren",
            "Alt+Umschalt+0 = AutoSumme", "Umschalt+F9 = Blatt berechnen", "F9 = alles berechnen", "Strg+Q = Schnellanalyse" }
        : new[] {
            "F2 = edit active cell content", "Shift+Backsp = select cell", "Shift+Space = select row",
            "Ctrl+Space = select column", "Ctrl+T = create table", "Alt+F1 = create chart", "Ctrl+Shift+= = insert cells",
            "Ctrl+; = insert current date", "Shift+F2 = insert a note", "Shift+F3 = insert a function",
            "Alt+Enter = new line in cell", "Alt+F8 = create/edit a macro", "Ctrl+5 = strikethrough",
            "Ctrl+Alt+V = paste special", "Ctrl+` = show formulas", "Alt+= = autosum cells", "Shift+F9 = calculate sheet",
            "F9 = calculate all sheets", "Ctrl+Q = quick analysis" };
        ListBox(x3, top, w3, bottomTop - 0.8f - top, excel, 2.4f, true);

        // bottom box: function keys + ribbon hint
        Frame(x1, bottomTop, W - 2 * x1, bottomH, Radius, Line);
        string[] fkeys = de ? new[] { "F12 = Speichern unter", "F7 = Rechtschreibung", "Umschalt+F7 = Thesaurus" }
                            : new[] { "F12 = save as", "F7 = spellcheck", "Shift+F7 = thesaurus" };
        float rowH = (bottomH - 1.0f) / 3, em = Math.Min(2.3f, rowH * 0.8f), ty = bottomTop + 0.5f;
        foreach (string r in fkeys)
        {
            string[] kv = r.Split(new[] { " = " }, StringSplitOptions.None);
            Key(kv[0], em, x1 + Pad, ty, rowH);
            Text(kv[1], false, em, x1 + Pad + KeyWidth(kv[0], em) + em * 0.35f, ty + rowH / 2 - em * 0.6f);
            ty += rowH;
        }
        float hx = x1 + 27, hw = W - x1 - 1.0f - hx;
        if (de)
        {
            Title("Alt drücken: Menüband-Tasten werden angezeigt", em, hx, bottomTop + 0.5f + rowH / 2 - em * 0.6f, hw, 1);
            string l2 = "Dann die angezeigten Buchstaben nacheinander tippen,";
            string l3 = "z. B. Register öffnen und Befehl auswählen";
            Text(l2, false, em, hx + (hw - TextWidth(l2, false, em)) / 2, bottomTop + 0.5f + rowH * 1.5f - em * 0.6f);
            Text(l3, false, em, hx + (hw - TextWidth(l3, false, em)) / 2, bottomTop + 0.5f + rowH * 2.5f - em * 0.6f);
        }
        else
        {
            string l1a = "Hold ", l1b = "Alt", l1c = " for 'Ribbon shortcuts', for example:";
            float lw = TextWidth(l1a, false, em) + TextWidth(l1b, true, em) + TextWidth(l1c, false, em), lx = hx + (hw - lw) / 2;
            float ly = bottomTop + 0.5f + rowH / 2 - em * 0.6f;
            Text(l1a, false, em, lx, ly); lx += TextWidth(l1a, false, em);
            Text(l1b, true, em, lx, ly); lx += TextWidth(l1b, true, em);
            Text(l1c, false, em, lx, ly);
            float c1 = hx + hw * 0.27f, c2 = hx + hw * 0.75f;
            CenterKeyDesc("Alt+N+U", "= symbols", em, c1, bottomTop + 0.5f + rowH * 1.5f - em * 0.6f);
            CenterKeyDesc("Alt+A+SS", "= sort data", em, c2, bottomTop + 0.5f + rowH * 1.5f - em * 0.6f);
            Text("(in Word)", false, em, c1 - TextWidth("(in Word)", false, em) / 2, bottomTop + 0.5f + rowH * 2.5f - em * 0.6f);
            Text("(in Excel)", false, em, c2 - TextWidth("(in Excel)", false, em) / 2, bottomTop + 0.5f + rowH * 2.5f - em * 0.6f);
        }
    }

    static void CenterKeyDesc(string key, string desc, float em, float cx, float y)
    {
        float gap = em * 0.35f, w = TextWidth(key, true, em) + gap + TextWidth(desc, false, em), x = cx - w / 2;
        Text(key, true, em, x, y); Text(desc, false, em, x + TextWidth(key, true, em) + gap, y);
    }

    static void Windows(bool de)
    {
        float W = 76, H = 62.6f;
        Frame(0.3f, 0.3f, W - 0.6f, H - 0.6f, 3.2f, 0.18f);
        float xl = 1.8f, wl = 38.5f, xr = xl + wl + 1.0f, wr = W - 1.8f - xr, top = 6.0f, midY = 44.2f;

        Title(de ? "Grundlagen" : "Essentials", 2.5f, xl + 1.0f, 2.2f, wl, 0);
        Title("Windows", 4.2f, 0, 0.9f, W, 1);
        Title("Desktop", 2.5f, xr, 2.2f, wr - 1.0f, 2);

        // Essentials: two columns (Ctrl+ / Win+)
        Frame(xl, top, wl, midY - top, Radius, Line);
        float colGap = 0.4f, cw1 = de ? 16.8f : 13.8f, cw2 = wl - cw1 - colGap;
        string[] ctrl = de ? new[] { "A = alles markieren", "C = kopieren", "V = einfügen", "X = ausschneiden", "Z = rückgängig",
                                      "Y = wiederholen", "D = löschen", "P = drucken", "F = suchen", "S = speichern", "N = neu", "O = öffnen", "W = schließen" }
                           : new[] { "A = select all", "C = copy", "V = paste", "X = cut", "Z = undo", "Y = redo", "D = delete",
                                      "P = print", "F = find", "S = save", "N = new", "O = open", "W = close" };
        string[] win = de ? new[] { "I = Einstellungen", "E = Datei-Explorer", "A = Info-Center", "L = Bildschirm sperren", "V = Zwischenablage",
                                     "[.]|~oder~|[;] = Emojis", "D = Desktop anzeigen", "M = alles minimieren", "X = Schnellzugriff-Menü",
                                     "P = Projizieren", "S = Suche", "R = Ausführen", "Tab = Aufgabenansicht" }
                          : new[] { "I = Windows settings", "E = File Explorer", "A = Action Center", "L = lock screen", "V = clipboard history",
                                     "[.]|~or~|[;] = emoji panel", "D = show desktop", "M = minimize all", "X = Quick Link menu",
                                     "P = project screen", "S = open Search", "R = open “Run”", "Tab = Task View" };
        float hdrH = 3.3f, listTop = top + 0.6f + hdrH;
        Key(de ? "[Strg+]" : "[Ctrl+]", 1.9f, xl + Pad, top + 0.5f, hdrH);
        Key("[WIN]|+", 1.9f, xl + Pad + cw1 + colGap, top + 0.5f, hdrH);
        // same font size in both columns
        float lh = midY - 0.3f - listTop;
        float colEm = Math.Min(FitEm(cw1 + Pad, lh, ctrl, 2.3f), FitEm(cw2, lh, win, 2.3f));
        ListBox(xl + 0.0f, listTop, cw1 + Pad, lh, ctrl, colEm, false);
        ListBox(xl + cw1 + colGap, listTop, cw2, lh, win, colEm, false);

        string[] desk = de ? new[] {
            "[WIN]|~oder~|Strg+Esc = Startmenü", "Strg+Umschalt+Esc = Task-Manager", "Alt+F4 = Fenster schließen",
            "Strg+F5|~oder~|Strg+R = aktualisieren", "Strg+Alt+Tab = offene Apps", "Alt+Tab = Apps wechseln",
            "[WIN]|+|[L]|[R] = Fenster links/rechts", "[WIN]|+|[U]|[D] = maximieren/minimieren", "Alt+Esc = Fenster durchgehen",
            "[WIN]|+Strg+D = neuer virt. Desktop", "Strg+Umschalt+Klick = als Admin", "Strg+Umschalt+T = Tab wiederherstellen" }
        : new[] {
            "[WIN]|~or~|Ctrl+Esc = Start menu", "Ctrl+Shift+Esc = Task Manager", "Alt+F4 = close active window",
            "Ctrl+F5|~or~|Ctrl+R = refresh", "Ctrl+Alt+Tab = view open apps", "Alt+Tab = switch recent apps",
            "[WIN]|+|[L]|[R] = snap window left/right", "[WIN]|+|[U]|[D] = maximize/minimize", "Alt+Esc = cycle open windows",
            "[WIN]|+Ctrl+D = new virtual desktop", "Ctrl+Shift+Click = run as admin", "Ctrl+Shift+T = restore closed tab" };
        ListBox(xr, top, wr, midY - top, desk, 2.4f, true);

        // screenshots
        float by = midY + 1.0f, bh = H - 1.8f - by, ws = 46.0f;
        Frame(xl, by, ws, bh, Radius, Line);
        Title(de ? "Bildschirmfotos" : "Screenshots", 2.3f, xl, by + 0.6f, ws, 1);
        string[] shots = de ? new[] { "Druck = Ausschnitt in Zwischenablage", "Alt+Druck = aktives Fenster in Zwischenablage",
                                       "[WIN]|+Druck = in Ordner Bilder\\Screenshots", "[WIN]|+Umschalt+S = Ausschnitt mit Snipping Tool" }
                            : new[] { "PrtScn = snip area to clipboard", "Alt+PrtScn = active window to clipboard",
                                       "[WIN]|+PrtScn = save to Screenshots folder", "[WIN]|+Shift+S = capture with Snipping Tool" };
        ListBox(xl, by + 3.4f, ws, bh - 3.6f, shots, 2.2f, false);

        // Ctrl+Alt+Del
        float xd = xl + ws + 1.0f, wd = W - 1.8f - xd;
        Frame(xd, by, wd, bh, Radius, Line);
        Title(de ? "Strg+Alt+Entf" : "Ctrl+Alt+Del", 2.3f, xd, by + 0.6f, wd, 1);
        string[] del = de ? new[] { "Sperren", "Benutzer wechseln", "Abmelden", "Kennwort ändern", "Task-Manager:", "~hängende Apps beenden" }
                          : new[] { "Lock", "Switch User", "Sign Out", "Change a Password", "Task Manager:", "~close frozen apps" };
        float rh = (bh - 4.0f) / del.Length, em = Math.Min(2.1f, rh * 0.8f), yy = by + 3.6f;
        foreach (string d in del)
        {
            bool sub = d.StartsWith("~");
            string s = d.TrimStart('~');
            float tx = xd + 1.0f;
            if (!sub) Triangle(tx, yy + rh / 2, em * 0.62f);
            Text(s, !sub, em, tx + (sub ? em * 0.9f : em * 0.85f), yy + rh / 2 - em * 0.6f);
            yy += rh;
        }
    }

    // ---------- output ----------

    static void Save(string dir, string name, float wMm, float hMm)
    {
        int w = (int)Math.Ceiling(U(wMm)), h = (int)Math.Ceiling(U(hMm));
        // flatten curves into polygons and hand them to the converter's WMF writer (Lighthouse clipart format)
        GraphicsPath flat = (GraphicsPath)ink.Clone();
        flat.Flatten(null, 0.25f);
        PointF[] pts = flat.PathPoints; byte[] types = flat.PathTypes;
        List<int[]> loops = new List<int[]>();
        List<int> cur = new List<int>();
        int pointCount = 0;
        for (int i = 0; i < pts.Length; i++)
        {
            if ((types[i] & 7) == 0 && cur.Count > 0) { Close(loops, cur, ref pointCount); cur = new List<int>(); }
            cur.Add((int)Math.Round(pts[i].X * Vectorizer.Sub)); cur.Add((int)Math.Round(pts[i].Y * Vectorizer.Sub));
            if ((types[i] & 0x80) != 0) { Close(loops, cur, ref pointCount); cur = new List<int>(); }
        }
        if (cur.Count > 0) Close(loops, cur, ref pointCount);
        // group loops into shapes of about 200 loops (one POLYPOLYGON record each, alternate fill). A letter's
        // outline and its holes (o, b, e ...) must stay in the same record, so a new record only starts where
        // the next loop does not touch the previous one.
        List<List<int[]>> shapes = new List<List<int[]>>();
        List<int[]> group = new List<int[]>();
        for (int i = 0; i < loops.Count; i++)
        {
            if (group.Count >= 200 && !Touch(Box(loops[i]), Box(group[group.Count - 1])))
            {
                shapes.Add(group); group = new List<int[]>();
            }
            group.Add(loops[i]);
        }
        if (group.Count > 0) shapes.Add(group);
        VectorImage v = new VectorImage();
        v.Width = w; v.Height = h; v.NoBackground = true;
        v.Colors = new int[] { 0xFFFFFF, 0x000000 };
        v.Layers = new List<List<int[]>>[] { new List<List<int[]>>(), shapes };
        v.ShapeCount = shapes.Count; v.PointCount = pointCount;
        byte[] wmf = VectorWmf.Build(v, K * 25.4);
        File.WriteAllBytes(Path.Combine(dir, name + ".wmf"), wmf);
        using (Bitmap prev = Converter.RenderPreview(wmf, w, h, (int)(wMm * 14), (int)(hMm * 14), 0xFFFFFF))
            prev.Save(Path.Combine(dir, name + "_Vorschau.png"), ImageFormat.Png);
        Console.WriteLine("{0}.wmf  {1:0.0} x {2:0.0} mm  {3} Konturen, {4} KB", name, wMm, hMm, loops.Count, wmf.Length / 1024);
    }

    static int[] Box(int[] loop)
    {
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        for (int i = 0; i < loop.Length; i += 2)
        {
            x0 = Math.Min(x0, loop[i]); x1 = Math.Max(x1, loop[i]); y0 = Math.Min(y0, loop[i + 1]); y1 = Math.Max(y1, loop[i + 1]);
        }
        return new int[] { x0, y0, x1, y1 };
    }

    static bool Touch(int[] a, int[] b) { return a[0] <= b[2] && b[0] <= a[2] && a[1] <= b[3] && b[1] <= a[3]; }

    static void Close(List<int[]> loops, List<int> cur, ref int pointCount)
    {
        if (cur.Count < 6) return;
        // close the loop explicitly (first point repeated), like the converter's tracer
        if (cur[0] != cur[cur.Count - 2] || cur[1] != cur[cur.Count - 1]) { cur.Add(cur[0]); cur.Add(cur[1]); }
        loops.Add(cur.ToArray());
        pointCount += cur.Count / 2;
    }

    static int Main(string[] args)
    {
        string dir = args.Length > 0 ? args[0] : ".";
        Directory.CreateDirectory(dir);
        foreach (FontFamily f in FontFamily.Families) if (f.Name == "Tahoma") FontName = "Tahoma";
        ink = new GraphicsPath(FillMode.Alternate); WordExcel(true); Save(dir, "Tastenkuerzel_Word_Excel_DE", 92, 63.5f);
        ink = new GraphicsPath(FillMode.Alternate); WordExcel(false); Save(dir, "Shortcuts_Word_Excel_EN", 92, 63.5f);
        ink = new GraphicsPath(FillMode.Alternate); Windows(true); Save(dir, "Tastenkuerzel_Windows_DE", 76, 62.6f);
        ink = new GraphicsPath(FillMode.Alternate); Windows(false); Save(dir, "Shortcuts_Windows_EN", 76, 62.6f);
        return 0;
    }
}
