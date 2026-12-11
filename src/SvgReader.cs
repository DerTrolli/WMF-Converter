// SVG input: reads an SVG file into a VectorDoc (see the contract in VectorDoc.cs).
// Everything is converted to filled areas in millimetres: shapes and paths, strokes (widened), text (glyph
// outlines), gradients / patterns / images (pictures). WPF does the geometry work, so Load runs on an STA thread.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using D = System.Drawing;
using W = System.Windows;
using M = System.Windows.Media;

namespace WmfConverter
{
    public static class SvgReader
    {
        const double PxToMm = 25.4 / 96.0;   // CSS px -> mm
        const double TolMm = 0.005;          // flattening tolerance of the finished areas
        const double PicPxPerMm = 12;        // resolution of rendered pictures (gradients, rotated images), about 300 dpi
        const int MaxPicPx = 4096;           // ... limited to this many pixels per side
        const int MaxDepth = 60;             // nesting limit (use chains, groups) - a stack overflow could not be caught
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static bool IsSvg(string path)
        {
            return path != null && path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        }

        public static VectorDoc Load(string path)
        {
            try
            {
                return Sta.Run<VectorDoc>(delegate() { return new Loader(path).Run(); });
            }
            catch (Exception ex)
            {
                // Sta.Run wraps errors of the worker thread; callers always get an InvalidDataException.
                for (Exception e = ex; e != null; e = e.InnerException)
                    if (e is InvalidDataException) throw new InvalidDataException(e.Message, ex);
                Exception inner = ex;
                while (inner is System.Reflection.TargetInvocationException && inner.InnerException != null) inner = inner.InnerException;
                if (inner is XmlException)
                    throw new InvalidDataException("Die SVG-Datei ist beschädigt oder kein gültiges SVG: " + inner.Message, ex);
                if (inner is IOException || inner is UnauthorizedAccessException)
                    throw new InvalidDataException("Die SVG-Datei konnte nicht geöffnet werden: " + inner.Message, ex);
                throw new InvalidDataException("Die SVG-Datei konnte nicht gelesen werden: " + inner.Message, ex);
            }
        }

        // ---------------------------------------------------------------- small data classes

        // Drawing state handed down the element tree.
        sealed class Ctx
        {
            public M.Matrix Ctm = M.Matrix.Identity;   // user space -> mm
            public Dictionary<string, string> Inh;     // inherited properties (font-size already resolved to user units)
            public double Opacity = 1;                 // product of the group opacities
            public M.Geometry Clip;                    // clip area in mm, or null
            public double VpW = 300, VpH = 150;        // current viewport in user units (for percentages)
            public int Depth;
        }

        sealed class Paint
        {
            public int Kind;          // 0 none, 1 color, 2 paint server (gradient / pattern)
            public int Rgb;
            public double A = 1;
            public XElement Server;
            public Paint Fallback;
        }

        static readonly HashSet<string> Inherited = new HashSet<string>(new string[] {
            "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity", "stroke-linecap",
            "stroke-linejoin", "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "color", "visibility",
            "font-family", "font-size", "font-weight", "font-style", "font-stretch", "text-anchor", "letter-spacing",
            "word-spacing", "clip-rule", "text-decoration", "space", "white-space", "paint-order" });

        // ---------------------------------------------------------------- the loader

        sealed class Loader
        {
            readonly string path;
            string baseDir;
            XElement root;
            List<VShape> Out = new List<VShape>();
            readonly Dictionary<string, XElement> ids = new Dictionary<string, XElement>(StringComparer.Ordinal);
            int clipMode;        // > 0 while the children of a clipPath are collected (geometry only)
            bool measuring;      // bounding-box run (uses clipMode too)

            public Loader(string path) { this.path = path; }

            public VectorDoc Run()
            {
                if (!File.Exists(path)) throw new InvalidDataException("Die SVG-Datei wurde nicht gefunden: " + path);
                baseDir = Path.GetDirectoryName(Path.GetFullPath(path));
                XmlReaderSettings xs = new XmlReaderSettings();
                xs.DtdProcessing = DtdProcessing.Parse;   // Illustrator declares entities in the internal subset
                xs.XmlResolver = null;                    // ... but never load anything external (DTDs, network)
                xs.IgnoreComments = true;
                xs.IgnoreProcessingInstructions = true;
                XDocument xd;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (XmlReader xr = XmlReader.Create(fs, xs))
                    xd = XDocument.Load(xr, LoadOptions.PreserveWhitespace);
                root = xd.Root;
                if (root == null || root.Name.LocalName != "svg")
                    throw new InvalidDataException("Die Datei ist kein SVG (das Wurzelelement <svg> fehlt).");
                foreach (XElement e in root.DescendantsAndSelf())
                {
                    XAttribute id = e.Attribute("id");
                    if (id != null && !ids.ContainsKey(id.Value)) ids[id.Value] = e;
                }
                ReadStyleSheets();

                VectorDoc doc = new VectorDoc();
                doc.Source = Path.GetFileName(path);
                Ctx c0 = new Ctx();
                c0.Inh = new Dictionary<string, string>(StringComparer.Ordinal);
                c0.Inh["font-size"] = "16";
                Dictionary<string, string> p = Props(root);

                // page size: width/height, else the viewBox, else (later) the extent of the content
                double[] vb = ParseViewBox(Get(p, "viewBox"));
                double wPx = RootLen(Get(p, "width")), hPx = RootLen(Get(p, "height"));
                if (vb != null)
                {
                    if (double.IsNaN(wPx) && double.IsNaN(hPx)) { wPx = vb[2]; hPx = vb[3]; }
                    else if (double.IsNaN(wPx)) wPx = hPx * vb[2] / vb[3];
                    else if (double.IsNaN(hPx)) hPx = wPx * vb[3] / vb[2];
                }
                bool sizeKnown = !double.IsNaN(wPx) && !double.IsNaN(hPx) && wPx > 0 && hPx > 0;
                if (!sizeKnown) { wPx = 300; hPx = 150; }
                M.Matrix m = M.Matrix.Identity;
                c0.VpW = wPx; c0.VpH = hPx;
                if (vb != null) { m = ViewBoxMatrix(vb, 0, 0, wPx, hPx, Get(p, "preserveAspectRatio")); c0.VpW = vb[2]; c0.VpH = vb[3]; }
                m.Scale(PxToMm, PxToMm);
                c0.Ctm = m;

                Ctx c = Child(c0, p, false);
                DrawChildren(root, c);

                if (!sizeKnown)
                {
                    W.Rect all = W.Rect.Empty;
                    foreach (VShape s in Out) all.Union(s.Area.Bounds);
                    if (!all.IsEmpty && all.Right > 0 && all.Bottom > 0) { wPx = all.Right / PxToMm; hPx = all.Bottom / PxToMm; }
                }
                doc.WidthMm = wPx * PxToMm; doc.HeightMm = hPx * PxToMm;
                doc.Shapes.AddRange(Out);
                if (doc.Shapes.Count == 0)
                    throw new InvalidDataException("Die SVG-Datei enthält keine sichtbaren Flächen, Linien oder Texte.");
                return doc;
            }

            // Root width/height in px; NaN when missing or relative (percent).
            double RootLen(string s)
            {
                if (string.IsNullOrEmpty(s) || s.Trim().EndsWith("%")) return double.NaN;
                double v = Len(s, null, 2, double.NaN);
                return v > 0 ? v : double.NaN;
            }

            // ------------------------------------------------------------ properties

            // All properties an element specifies itself: attributes < style sheet rules < inline style.
            Dictionary<string, string> Props(XElement e)
            {
                Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (XAttribute a in e.Attributes())
                {
                    if (a.IsNamespaceDeclaration) continue;
                    string n = a.Name.LocalName;
                    if (a.Name.Namespace != XNamespace.None && n != "href" && n != "space") continue;
                    if (n == "href" && d.ContainsKey("href") && a.Name.Namespace != XNamespace.None) continue;   // plain href wins
                    d[n] = a.Value.Trim();
                }
                ApplyCss(e, d);
                string style;
                if (d.TryGetValue("style", out style)) ParseDeclarations(style, d);
                return d;
            }

            static void ParseDeclarations(string text, Dictionary<string, string> d)
            {
                foreach (string part in text.Split(';'))
                {
                    int i = part.IndexOf(':');
                    if (i <= 0) continue;
                    string k = part.Substring(0, i).Trim().ToLowerInvariant(), v = part.Substring(i + 1).Trim();
                    int bang = v.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
                    if (bang >= 0) v = v.Substring(0, bang).Trim();
                    if (k.Length > 0 && v.Length > 0) d[k] = v;
                }
            }

            static string Get(Dictionary<string, string> d, string name)
            {
                string v;
                return d.TryGetValue(name, out v) ? v : null;
            }

            static string Inh(Ctx c, string name, string def)
            {
                string v;
                return c.Inh.TryGetValue(name, out v) ? v : def;
            }

            // State for an element: inherited properties, opacity, transform (clip-path is added by the caller).
            Ctx Child(Ctx parent, Dictionary<string, string> p, bool withTransform)
            {
                Ctx c = new Ctx();
                c.Inh = new Dictionary<string, string>(parent.Inh, StringComparer.Ordinal);
                c.Opacity = parent.Opacity; c.Clip = parent.Clip; c.VpW = parent.VpW; c.VpH = parent.VpH; c.Depth = parent.Depth + 1;
                c.Ctm = parent.Ctm;
                foreach (KeyValuePair<string, string> kv in p)
                {
                    if (!Inherited.Contains(kv.Key) || kv.Value == "inherit") continue;
                    if (kv.Key == "font-size")
                    {
                        double fs = FontSize(kv.Value, parent);
                        if (fs > 0) c.Inh["font-size"] = fs.ToString("R", Inv);
                    }
                    else c.Inh[kv.Key] = kv.Value;
                }
                string op = Get(p, "opacity");
                if (op != null) c.Opacity *= Unit01(op, 1);
                if (withTransform)
                {
                    string tr = Get(p, "transform");
                    if (tr != null) c.Ctm = ParseTransform(tr) * parent.Ctm;
                }
                return c;
            }

            static double Unit01(string s, double def)
            {
                if (string.IsNullOrEmpty(s)) return def;
                s = s.Trim();
                double v;
                if (s.EndsWith("%"))
                {
                    if (!double.TryParse(s.Substring(0, s.Length - 1), NumberStyles.Float, Inv, out v)) return def;
                    v /= 100;
                }
                else if (!double.TryParse(s, NumberStyles.Float, Inv, out v)) return def;
                return v < 0 ? 0 : v > 1 ? 1 : v;
            }

            // ------------------------------------------------------------ element tree

            void DrawChildren(XElement parent, Ctx c)
            {
                foreach (XElement e in parent.Elements()) Draw(e, c);
            }

            void Draw(XElement e, Ctx parent)
            {
                if (parent.Depth > MaxDepth) return;
                string name = e.Name.LocalName;
                switch (name)
                {
                    case "defs": case "symbol": case "clipPath": case "mask": case "marker": case "pattern":
                    case "linearGradient": case "radialGradient": case "style": case "title": case "desc":
                    case "metadata": case "script": case "filter": case "foreignObject":
                        return;
                }
                Dictionary<string, string> p = Props(e);
                if (Get(p, "display") == "none") return;
                Ctx c = Child(parent, p, true);
                if (c.Opacity <= 0.003 && clipMode == 0) return;
                if (!ApplyClipPath(e, name, p, c)) return;
                DrawContent(e, name, p, c);
            }

            void DrawContent(XElement e, string name, Dictionary<string, string> p, Ctx c)
            {
                switch (name)
                {
                    case "g": case "a": DrawChildren(e, c); break;
                    case "svg": DrawNestedSvg(e, p, c); break;
                    case "switch": DrawSwitch(e, c); break;
                    case "use": DrawUse(e, p, c); break;
                    case "image": DrawImage(e, p, c); break;
                    case "text": DrawText(e, p, c); break;
                    case "path": Emit(ParsePath(Get(p, "d")), c, true, false); break;
                    case "rect":
                        {
                            double x = Len(Get(p, "x"), c, 0, 0), y = Len(Get(p, "y"), c, 1, 0);
                            double w = Len(Get(p, "width"), c, 0, 0), h = Len(Get(p, "height"), c, 1, 0);
                            double rx = Len(Get(p, "rx"), c, 0, double.NaN), ry = Len(Get(p, "ry"), c, 1, double.NaN);
                            if (double.IsNaN(rx)) rx = ry; if (double.IsNaN(ry)) ry = rx;
                            if (double.IsNaN(rx) || rx < 0 || ry < 0) rx = ry = 0;
                            if (w <= 0 || h <= 0) break;
                            Emit(new M.RectangleGeometry(new W.Rect(x, y, w, h), Math.Min(rx, w / 2), Math.Min(ry, h / 2)), c, true, false);
                            break;
                        }
                    case "circle":
                        {
                            double r = Len(Get(p, "r"), c, 2, 0);
                            if (r <= 0) break;
                            Emit(new M.EllipseGeometry(new W.Point(Len(Get(p, "cx"), c, 0, 0), Len(Get(p, "cy"), c, 1, 0)), r, r), c, true, false);
                            break;
                        }
                    case "ellipse":
                        {
                            double rx = Len(Get(p, "rx"), c, 0, 0), ry = Len(Get(p, "ry"), c, 1, 0);
                            if (rx <= 0 || ry <= 0) break;
                            Emit(new M.EllipseGeometry(new W.Point(Len(Get(p, "cx"), c, 0, 0), Len(Get(p, "cy"), c, 1, 0)), rx, ry), c, true, false);
                            break;
                        }
                    case "line":
                        {
                            W.Point a = new W.Point(Len(Get(p, "x1"), c, 0, 0), Len(Get(p, "y1"), c, 1, 0));
                            W.Point b = new W.Point(Len(Get(p, "x2"), c, 0, 0), Len(Get(p, "y2"), c, 1, 0));
                            Emit(new M.LineGeometry(a, b), c, false, false);
                            break;
                        }
                    case "polyline": case "polygon":
                        {
                            List<double> n = Numbers(Get(p, "points"));
                            if (n.Count < 4) break;
                            M.StreamGeometry sg = new M.StreamGeometry();
                            using (M.StreamGeometryContext g = sg.Open())
                            {
                                g.BeginFigure(new W.Point(n[0], n[1]), true, name == "polygon");
                                for (int i = 2; i + 1 < n.Count; i += 2) g.LineTo(new W.Point(n[i], n[i + 1]), true, false);
                            }
                            Emit(sg, c, true, false);
                            break;
                        }
                }
            }

            // ------------------------------------------------------------ painting

            // Paints one piece of geometry (user space): fill and stroke according to the state.
            void Emit(M.Geometry local, Ctx c, bool canFill, bool isText)
            {
                if (local == null || local.IsEmpty()) return;
                string vis = Inh(c, "visibility", "visible");
                if (vis == "hidden" || vis == "collapse") return;
                bool strokeFirst = Inh(c, "paint-order", "normal").TrimStart().StartsWith("stroke", StringComparison.Ordinal);
                if (strokeFirst) EmitStroke(local, c);
                if (canFill) EmitFill(local, c, isText);
                if (!strokeFirst) EmitStroke(local, c);
            }

            void EmitFill(M.Geometry local, Ctx c, bool isText)
            {
                if (clipMode > 0)
                {
                    // inside a clipPath (or while measuring a bounding box) only the geometry counts, not the paint
                    M.FillRule cr = !isText && Inh(c, "clip-rule", "nonzero") == "evenodd" ? M.FillRule.EvenOdd : M.FillRule.Nonzero;
                    M.Geometry ca = ClipTo(Bake(local, c.Ctm, measuring ? M.FillRule.Nonzero : cr), c.Clip);
                    if (ca != null) Out.Add(VShape.Solid(ca, 0));
                    return;
                }
                Paint paint = ParsePaint(Inh(c, "fill", "black"), c);
                if (paint.Kind == 0) return;
                double a = Unit01(Inh(c, "fill-opacity", "1"), 1) * c.Opacity;
                M.FillRule rule = !isText && Inh(c, "fill-rule", "nonzero") == "evenodd" ? M.FillRule.EvenOdd : M.FillRule.Nonzero;
                M.Geometry area = ClipTo(Bake(local, c.Ctm, rule), c.Clip);
                if (area == null) return;
                AddPainted(area, paint, a, local.Bounds, c);
            }

            // area: finished area in mm. bbox: bounding box of the element in user space (for objectBoundingBox units).
            void AddPainted(M.Geometry area, Paint paint, double a, W.Rect bbox, Ctx c)
            {
                if (paint.Kind == 2)
                {
                    if (EmitServer(area, paint, a, bbox, c)) return;
                    paint = paint.Fallback;
                    if (paint == null || paint.Kind != 1) return;
                }
                a *= paint.A;
                if (a <= 0.003) return;
                Out.Add(VShape.Solid(area, Blend(paint.Rgb, a)));
            }

            // Partly transparent colors are pre-blended with white (see the contract).
            static int Blend(int rgb, double a)
            {
                if (a >= 0.997) return rgb & 0xFFFFFF;
                int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
                r = (int)Math.Round(255 - a * (255 - r)); g = (int)Math.Round(255 - a * (255 - g)); b = (int)Math.Round(255 - a * (255 - b));
                return (r << 16) | (g << 8) | b;
            }

            // User-space geometry -> flattened area in mm (transform baked into the points). Null when it has no area.
            static M.Geometry Bake(M.Geometry g, M.Matrix m, M.FillRule rule)
            {
                if (g == null || g.IsEmpty()) return null;
                M.Geometry t = g.Clone();
                M.Matrix own = g.Transform != null ? g.Transform.Value : M.Matrix.Identity;
                t.Transform = new M.MatrixTransform(own * m);
                M.PathGeometry flat = t.GetFlattenedPathGeometry(TolMm, M.ToleranceType.Absolute);
                flat.Transform = null;
                flat.FillRule = rule;
                W.Rect b = flat.Bounds;
                if (b.IsEmpty || !(b.Width > 0) || !(b.Height > 0) || double.IsInfinity(b.Width) || double.IsInfinity(b.Height)) return null;
                return flat;
            }

            static M.Geometry ClipTo(M.Geometry area, M.Geometry clip)
            {
                if (area == null || clip == null) return area;
                M.PathGeometry r = M.Geometry.Combine(area, clip, M.GeometryCombineMode.Intersect, null, TolMm, M.ToleranceType.Absolute);
                W.Rect b = r.Bounds;
                if (r.IsEmpty() || b.IsEmpty || !(b.Width > 0) || !(b.Height > 0)) return null;
                return r;
            }

            static double ScaleOf(M.Matrix m)
            {
                double s = Math.Sqrt(Math.Abs(m.Determinant));
                return s > 1e-9 ? s : 1e-9;
            }

            Paint ParsePaint(string v, Ctx c)
            {
                Paint p = new Paint();
                if (v == null) return p;
                v = v.Trim();
                if (v.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                {
                    int close = v.IndexOf(')');
                    if (close < 0) return p;
                    string id = v.Substring(4, close - 4).Trim().Trim('"', '\'').Trim().TrimStart('#');
                    string rest = v.Substring(close + 1).Trim();
                    Paint fb = rest.Length > 0 ? ParsePaint(rest, c) : null;
                    XElement s;
                    if (ids.TryGetValue(id, out s))
                    {
                        string n = s.Name.LocalName;
                        if (n == "linearGradient" || n == "radialGradient" || n == "pattern") { p.Kind = 2; p.Server = s; p.Fallback = fb; return p; }
                    }
                    return fb ?? p;
                }
                if (v.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) v = Inh(c, "color", "black");
                int rgb; double a;
                if (ParseColor(v, out rgb, out a)) { p.Kind = 1; p.Rgb = rgb; p.A = a; }
                return p;
            }

            // ------------------------------------------------------------ numbers, lengths, transforms

            // Length in user units. axis: 0 = x (percent of the viewport width), 1 = y, 2 = other. def when missing/invalid.
            double Len(string s, Ctx c, int axis, double def)
            {
                if (string.IsNullOrEmpty(s)) return def;
                Scan sc = new Scan(s);
                double v;
                if (!sc.Number(out v)) return def;
                string u = sc.Rest().Trim().ToLowerInvariant();
                switch (u)
                {
                    case "": case "px": return v;
                    case "pt": return v * 96.0 / 72.0;
                    case "pc": return v * 16;
                    case "mm": return v * 96.0 / 25.4;
                    case "cm": return v * 96.0 / 2.54;
                    case "in": return v * 96;
                    case "q": return v * 96.0 / 101.6;
                    case "em": case "rem": return v * EmOf(c);
                    case "ex": case "ch": return v * EmOf(c) / 2;
                    case "%":
                        if (c == null) return def;
                        return v / 100 * (axis == 0 ? c.VpW : axis == 1 ? c.VpH : Math.Sqrt((c.VpW * c.VpW + c.VpH * c.VpH) / 2));
                }
                return def;
            }

            static double EmOf(Ctx c)
            {
                double v;
                if (c != null && double.TryParse(Inh(c, "font-size", "16"), NumberStyles.Float, Inv, out v) && v > 0) return v;
                return 16;
            }

            double FontSize(string s, Ctx parent)
            {
                double em = EmOf(parent);
                switch (s.Trim().ToLowerInvariant())
                {
                    case "xx-small": return 9; case "x-small": return 10; case "small": return 13; case "medium": return 16;
                    case "large": return 18; case "x-large": return 24; case "xx-large": return 32;
                    case "larger": return em * 1.2; case "smaller": return em / 1.2;
                }
                if (s.Trim().EndsWith("%")) { double pc = Len(s.Trim().TrimEnd('%'), parent, 2, 100); return em * pc / 100; }
                return Len(s, parent, 2, em);
            }

            static List<double> Numbers(string s)
            {
                List<double> l = new List<double>();
                if (s == null) return l;
                Scan sc = new Scan(s);
                double v;
                while (sc.Number(out v)) l.Add(v);
                return l;
            }

            static double[] ParseViewBox(string s)
            {
                List<double> n = Numbers(s);
                if (n.Count != 4 || !(n[2] > 0) || !(n[3] > 0)) return null;
                return n.ToArray();
            }

            // Maps the viewBox vb onto the viewport (x, y, w, h) according to preserveAspectRatio.
            static M.Matrix ViewBoxMatrix(double[] vb, double x, double y, double w, double h, string par)
            {
                double sx = w / vb[2], sy = h / vb[3];
                par = (par ?? "").Trim();
                if (par.StartsWith("defer")) par = par.Substring(5).Trim();
                string align = par.Length == 0 ? "xMidYMid" : par.Split(' ')[0];
                double tx = x - vb[0] * sx, ty = y - vb[1] * sy;
                if (align != "none")
                {
                    double s = par.EndsWith("slice") ? Math.Max(sx, sy) : Math.Min(sx, sy);
                    double fx = align.Contains("xMin") ? 0 : align.Contains("xMax") ? 1 : 0.5;
                    double fy = align.Contains("YMin") ? 0 : align.Contains("YMax") ? 1 : 0.5;
                    tx = x - vb[0] * s + (w - vb[2] * s) * fx;
                    ty = y - vb[1] * s + (h - vb[3] * s) * fy;
                    sx = sy = s;
                }
                return new M.Matrix(sx, 0, 0, sy, tx, ty);
            }

            static M.Matrix ParseTransform(string s)
            {
                M.Matrix m = M.Matrix.Identity;
                if (s == null) return m;
                int pos = 0;
                while (pos < s.Length)
                {
                    int open = s.IndexOf('(', pos);
                    if (open < 0) break;
                    int close = s.IndexOf(')', open);
                    if (close < 0) break;
                    string name = s.Substring(pos, open - pos).Trim(' ', ',', '\t', '\r', '\n');
                    List<double> a = Numbers(s.Substring(open + 1, close - open - 1));
                    pos = close + 1;
                    M.Matrix t = M.Matrix.Identity;
                    switch (name)
                    {
                        case "matrix": if (a.Count >= 6) t = new M.Matrix(a[0], a[1], a[2], a[3], a[4], a[5]); break;
                        case "translate": if (a.Count >= 1) t.Translate(a[0], a.Count >= 2 ? a[1] : 0); break;
                        case "scale": if (a.Count >= 1) t.Scale(a[0], a.Count >= 2 ? a[1] : a[0]); break;
                        case "rotate":
                            if (a.Count >= 3) t.RotateAt(a[0], a[1], a[2]);
                            else if (a.Count >= 1) t.Rotate(a[0]);
                            break;
                        case "skewX": if (a.Count >= 1) t = new M.Matrix(1, 0, Math.Tan(a[0] * Math.PI / 180), 1, 0, 0); break;
                        case "skewY": if (a.Count >= 1) t = new M.Matrix(1, Math.Tan(a[0] * Math.PI / 180), 0, 1, 0, 0); break;
                    }
                    m = t * m;   // the rightmost transform is applied to the points first
                }
                return m;
            }

            // ------------------------------------------------------------ path data

            // SVG path mini-language -> PathGeometry (user space). Reads as far as the data is valid (like browsers do).
            static M.Geometry ParsePath(string d)
            {
                if (string.IsNullOrEmpty(d)) return null;
                M.PathGeometry pg = new M.PathGeometry();
                M.PathFigure fig = null;
                Scan sc = new Scan(d);
                W.Point cur = new W.Point(0, 0), start = cur, ctrl = cur;
                char cmd = '\0', last = '\0';
                bool seenMove = false;
                while (true)
                {
                    char ch = sc.Peek();
                    if (ch == '\0') break;
                    if ((ch >= 'a' && ch <= 'z' && ch != 'e') || (ch >= 'A' && ch <= 'Z' && ch != 'E'))
                    {
                        cmd = ch; sc.Next();
                        if (cmd == 'Z' || cmd == 'z')
                        {
                            if (fig != null) fig.IsClosed = true;
                            fig = null; cur = start; last = 'Z';
                            continue;
                        }
                    }
                    else if (cmd == '\0' || cmd == 'Z' || cmd == 'z') break;   // numbers without a command
                    bool rel = cmd >= 'a';
                    char u = char.ToUpperInvariant(cmd);
                    if (!seenMove && u != 'M') break;                          // path data must start with a moveto
                    double x, y, x1, y1, x2, y2;
                    W.Point pt;
                    bool ok = true;
                    switch (u)
                    {
                        case 'M':
                            if (!(sc.Number(out x) && sc.Number(out y))) { ok = false; break; }
                            cur = rel ? new W.Point(cur.X + x, cur.Y + y) : new W.Point(x, y);
                            start = cur; fig = null; seenMove = true;
                            cmd = rel ? 'l' : 'L';                             // further pairs are implicit linetos
                            break;
                        case 'L':
                            if (!(sc.Number(out x) && sc.Number(out y))) { ok = false; break; }
                            pt = rel ? new W.Point(cur.X + x, cur.Y + y) : new W.Point(x, y);
                            Fig(pg, ref fig, cur).Segments.Add(new M.LineSegment(pt, true));
                            cur = pt;
                            break;
                        case 'H':
                            if (!sc.Number(out x)) { ok = false; break; }
                            pt = new W.Point(rel ? cur.X + x : x, cur.Y);
                            Fig(pg, ref fig, cur).Segments.Add(new M.LineSegment(pt, true));
                            cur = pt;
                            break;
                        case 'V':
                            if (!sc.Number(out y)) { ok = false; break; }
                            pt = new W.Point(cur.X, rel ? cur.Y + y : y);
                            Fig(pg, ref fig, cur).Segments.Add(new M.LineSegment(pt, true));
                            cur = pt;
                            break;
                        case 'C':
                        case 'S':
                            {
                                W.Point c1;
                                if (u == 'C')
                                {
                                    if (!(sc.Number(out x1) && sc.Number(out y1))) { ok = false; break; }
                                    c1 = rel ? new W.Point(cur.X + x1, cur.Y + y1) : new W.Point(x1, y1);
                                }
                                else c1 = last == 'C' || last == 'S' ? new W.Point(2 * cur.X - ctrl.X, 2 * cur.Y - ctrl.Y) : cur;
                                if (!(sc.Number(out x2) && sc.Number(out y2) && sc.Number(out x) && sc.Number(out y))) { ok = false; break; }
                                W.Point c2 = rel ? new W.Point(cur.X + x2, cur.Y + y2) : new W.Point(x2, y2);
                                pt = rel ? new W.Point(cur.X + x, cur.Y + y) : new W.Point(x, y);
                                Fig(pg, ref fig, cur).Segments.Add(new M.BezierSegment(c1, c2, pt, true));
                                ctrl = c2; cur = pt;
                                break;
                            }
                        case 'Q':
                        case 'T':
                            {
                                W.Point c1;
                                if (u == 'Q')
                                {
                                    if (!(sc.Number(out x1) && sc.Number(out y1))) { ok = false; break; }
                                    c1 = rel ? new W.Point(cur.X + x1, cur.Y + y1) : new W.Point(x1, y1);
                                }
                                else c1 = last == 'Q' || last == 'T' ? new W.Point(2 * cur.X - ctrl.X, 2 * cur.Y - ctrl.Y) : cur;
                                if (!(sc.Number(out x) && sc.Number(out y))) { ok = false; break; }
                                pt = rel ? new W.Point(cur.X + x, cur.Y + y) : new W.Point(x, y);
                                Fig(pg, ref fig, cur).Segments.Add(new M.QuadraticBezierSegment(c1, pt, true));
                                ctrl = c1; cur = pt;
                                break;
                            }
                        case 'A':
                            {
                                double rx, ry, rot; bool large, sweep;
                                if (!(sc.Number(out rx) && sc.Number(out ry) && sc.Number(out rot) && sc.Flag(out large) && sc.Flag(out sweep)
                                      && sc.Number(out x) && sc.Number(out y))) { ok = false; break; }
                                pt = rel ? new W.Point(cur.X + x, cur.Y + y) : new W.Point(x, y);
                                rx = Math.Abs(rx); ry = Math.Abs(ry);
                                if (pt == cur) break;                          // an arc to the same point draws nothing
                                if (rx < 1e-12 || ry < 1e-12) Fig(pg, ref fig, cur).Segments.Add(new M.LineSegment(pt, true));
                                else Fig(pg, ref fig, cur).Segments.Add(new M.ArcSegment(pt, new W.Size(rx, ry), rot, large,
                                    sweep ? M.SweepDirection.Clockwise : M.SweepDirection.Counterclockwise, true));
                                cur = pt;
                                break;
                            }
                        default: ok = false; break;
                    }
                    if (!ok) break;
                    last = u;
                }
                return pg.Figures.Count > 0 ? pg : null;
            }

            static M.PathFigure Fig(M.PathGeometry pg, ref M.PathFigure fig, W.Point startPoint)
            {
                if (fig == null)
                {
                    fig = new M.PathFigure();
                    fig.StartPoint = startPoint; fig.IsFilled = true; fig.IsClosed = false;
                    pg.Figures.Add(fig);
                }
                return fig;
            }

            // ------------------------------------------------------------ nested viewports

            void DrawNestedSvg(XElement e, Dictionary<string, string> p, Ctx c)
            {
                double x = Len(Get(p, "x"), c, 0, 0), y = Len(Get(p, "y"), c, 1, 0);
                double w = Len(Get(p, "width"), c, 0, c.VpW), h = Len(Get(p, "height"), c, 1, c.VpH);
                DrawViewport(e, p, c, x, y, w, h);
            }

            // Children of an <svg> or <symbol> inside the viewport (x, y, w, h) of the current user space.
            void DrawViewport(XElement e, Dictionary<string, string> p, Ctx c, double x, double y, double w, double h)
            {
                if (!(w > 0) || !(h > 0)) return;
                string ov = Get(p, "overflow");
                if (ov != "visible" && ov != "auto")
                    if (!IntersectClip(c, new M.RectangleGeometry(new W.Rect(x, y, w, h)), c.Ctm)) return;
                double[] vb = ParseViewBox(Get(p, "viewBox"));
                M.Matrix m = vb != null ? ViewBoxMatrix(vb, x, y, w, h, Get(p, "preserveAspectRatio")) : new M.Matrix(1, 0, 0, 1, x, y);
                c.Ctm = m * c.Ctm;
                if (vb != null) { c.VpW = vb[2]; c.VpH = vb[3]; } else { c.VpW = w; c.VpH = h; }
                DrawChildren(e, c);
            }

            // Narrows the clip area of c by a geometry given in the space m. False when nothing stays visible.
            static bool IntersectClip(Ctx c, M.Geometry local, M.Matrix m)
            {
                M.Geometry g = Bake(local, m, M.FillRule.Nonzero);
                if (g == null) return false;
                g = ClipTo(g, c.Clip);
                if (g == null) return false;
                if (g.CanFreeze) g.Freeze();
                c.Clip = g;
                return true;
            }

            // ------------------------------------------------------------ strokes

            // The stroke of a geometry becomes a filled outline: widened in user space (so non-uniform scaling
            // distorts it like in a browser), then transformed to mm.
            void EmitStroke(M.Geometry local, Ctx c)
            {
                if (clipMode > 0) return;
                Paint paint = ParsePaint(Inh(c, "stroke", "none"), c);
                if (paint.Kind == 0) return;
                double w = Len(Inh(c, "stroke-width", "1"), c, 2, 1);
                if (!(w > 0)) return;
                double a = Unit01(Inh(c, "stroke-opacity", "1"), 1) * c.Opacity;
                M.Pen pen = MakePen(c, w);
                double scale = ScaleOf(c.Ctm);
                M.Geometry wide;
                try
                {
                    // flatten first: widening curves directly leaves slivers at tight bends of thick strokes
                    M.PathGeometry poly = local.GetFlattenedPathGeometry(TolMm / scale, M.ToleranceType.Absolute);
                    M.PathGeometry wg = poly.GetWidenedPathGeometry(pen, TolMm / scale, M.ToleranceType.Absolute);
                    wg.FillRule = M.FillRule.Nonzero;
                    // the widened outline overlaps itself at joins and crossings; unite it into a clean area
                    wide = wg.GetOutlinedPathGeometry(TolMm / scale, M.ToleranceType.Absolute);
                }
                catch (Exception) { return; }
                M.Geometry area = ClipTo(Bake(wide, c.Ctm, M.FillRule.Nonzero), c.Clip);
                if (area == null) return;
                AddPainted(area, paint, a, local.Bounds, c);
            }

            M.Pen MakePen(Ctx c, double w)
            {
                M.Pen pen = new M.Pen(M.Brushes.Black, w);
                M.PenLineCap cap = M.PenLineCap.Flat;
                switch (Inh(c, "stroke-linecap", "butt")) { case "round": cap = M.PenLineCap.Round; break; case "square": cap = M.PenLineCap.Square; break; }
                pen.StartLineCap = cap; pen.EndLineCap = cap; pen.DashCap = cap;
                switch (Inh(c, "stroke-linejoin", "miter"))
                {
                    case "round": pen.LineJoin = M.PenLineJoin.Round; break;
                    case "bevel": pen.LineJoin = M.PenLineJoin.Bevel; break;
                    default: pen.LineJoin = M.PenLineJoin.Miter; break;
                }
                double ml;
                if (!double.TryParse(Inh(c, "stroke-miterlimit", "4"), NumberStyles.Float, Inv, out ml) || ml < 1) ml = 4;
                pen.MiterLimit = ml;

                string da = Inh(c, "stroke-dasharray", "none");
                if (da != "none" && da.Length > 0)
                {
                    List<double> dashes = new List<double>();
                    double sum = 0; bool valid = true;
                    foreach (string part in da.Split(new char[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        double v = Len(part, c, 2, double.NaN);
                        if (double.IsNaN(v) || v < 0) { valid = false; break; }
                        dashes.Add(v / w); sum += v;
                    }
                    if (valid && dashes.Count > 0 && sum > 0)
                    {
                        if (dashes.Count % 2 == 1) dashes.AddRange(dashes.ToArray());   // odd lists repeat (SVG rule)
                        double off = Len(Inh(c, "stroke-dashoffset", "0"), c, 2, 0);
                        pen.DashStyle = new M.DashStyle(dashes, off / w);
                    }
                }
                return pen;
            }

            // ------------------------------------------------------------ text

            // An element of a text tree (text / tspan) with its position lists; Count = characters placed so far.
            sealed class TNode
            {
                public TNode Parent; public Ctx C;
                public List<double> X, Y, Dx, Dy;
                public int Count;
            }
            sealed class Seg { public string Text; public TNode Node; }
            sealed class Piece { public M.Geometry G; public Ctx C; }

            void DrawText(XElement e, Dictionary<string, string> p, Ctx c)
            {
                List<Seg> segs = new List<Seg>();
                Gather(e, TextNode(null, c, p), segs, 0);
                CollapseWhitespace(segs);

                List<Piece> chunk = new List<Piece>();
                double x = 0, y = 0, chunkStart = 0;
                string anchor = null;
                foreach (Seg s in segs)
                {
                    int pos = 0, n = s.Text.Length;
                    while (pos < n)
                    {
                        // characters with their own x/y/dx/dy are placed one by one, the rest of the string in one piece
                        int take = Explicit(s.Node) > 1 ? 1 : n - pos;
                        double ax, ay, dx, dy;
                        bool hasX = Lookup(s.Node, 0, out ax), hasY = Lookup(s.Node, 1, out ay);
                        Lookup(s.Node, 2, out dx); Lookup(s.Node, 3, out dy);
                        for (TNode t = s.Node; t != null; t = t.Parent) t.Count += take;
                        if (hasX || hasY || anchor == null)
                        {
                            FlushChunk(chunk, anchor, x - chunkStart);
                            if (hasX) x = ax;
                            if (hasY) y = ay;
                            chunkStart = x;
                            anchor = Inh(s.Node.C, "text-anchor", "start");
                        }
                        x += dx; y += dy;
                        double adv;
                        M.Geometry g = TextGeometry(s.Text.Substring(pos, take), s.Node.C, x, y, out adv);
                        if (g != null) { Piece pc = new Piece(); pc.G = g; pc.C = s.Node.C; chunk.Add(pc); }
                        x += adv;
                        pos += take;
                    }
                }
                FlushChunk(chunk, anchor, x - chunkStart);
            }

            // Paints the pieces of one text chunk, shifted according to text-anchor.
            void FlushChunk(List<Piece> chunk, string anchor, double length)
            {
                double shift = anchor == "middle" ? -length / 2 : anchor == "end" ? -length : 0;
                foreach (Piece pc in chunk)
                {
                    Ctx c = pc.C;
                    if (shift != 0)
                    {
                        c = Child(pc.C, new Dictionary<string, string>(), false);
                        c.Ctm = new M.Matrix(1, 0, 0, 1, shift, 0) * pc.C.Ctm;
                    }
                    Emit(pc.G, c, true, true);
                }
                chunk.Clear();
            }

            TNode TextNode(TNode parent, Ctx c, Dictionary<string, string> p)
            {
                TNode t = new TNode();
                t.Parent = parent; t.C = c;
                t.X = LenList(Get(p, "x"), c, 0); t.Y = LenList(Get(p, "y"), c, 1);
                t.Dx = LenList(Get(p, "dx"), c, 0); t.Dy = LenList(Get(p, "dy"), c, 1);
                return t;
            }

            List<double> LenList(string s, Ctx c, int axis)
            {
                if (string.IsNullOrEmpty(s)) return null;
                List<double> l = new List<double>();
                foreach (string part in s.Split(new char[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    double v = Len(part, c, axis, double.NaN);
                    if (double.IsNaN(v)) break;
                    l.Add(v);
                }
                return l.Count > 0 ? l : null;
            }

            void Gather(XElement el, TNode node, List<Seg> segs, int depth)
            {
                if (depth > MaxDepth) return;
                foreach (XNode n in el.Nodes())
                {
                    XText tx = n as XText;
                    if (tx != null)
                    {
                        Seg s = new Seg(); s.Text = tx.Value; s.Node = node; segs.Add(s);
                        continue;
                    }
                    XElement ce = n as XElement;
                    if (ce == null) continue;
                    string name = ce.Name.LocalName;
                    if (name != "tspan" && name != "a" && name != "textPath") continue;
                    Dictionary<string, string> p = Props(ce);
                    if (Get(p, "display") == "none") continue;
                    Ctx cc = Child(node.C, p, false);
                    Gather(ce, TextNode(node, cc, p), segs, depth + 1);
                }
            }

            // Whitespace like in a browser: line breaks and tabs are spaces, runs of spaces collapse (also across
            // tspans), the text starts and ends without a space. xml:space="preserve" keeps the spaces.
            static void CollapseWhitespace(List<Seg> segs)
            {
                bool lastSpace = true;
                Seg lastWithSpace = null;
                foreach (Seg s in segs)
                {
                    bool preserve = Inh(s.Node.C, "space", "default") == "preserve" || Inh(s.Node.C, "white-space", "normal").StartsWith("pre", StringComparison.Ordinal);
                    StringBuilder sb = new StringBuilder(s.Text.Length);
                    foreach (char ch0 in s.Text)
                    {
                        char ch = ch0 == '\t' || ch0 == '\r' || ch0 == '\n' ? ' ' : ch0;
                        if (preserve) { if (ch0 != '\r') sb.Append(ch); lastSpace = false; continue; }
                        if (ch == ' ') { if (lastSpace) continue; lastSpace = true; }
                        else lastSpace = false;
                        sb.Append(ch);
                    }
                    s.Text = sb.ToString();
                    if (s.Text.Length > 0) lastWithSpace = !preserve && s.Text[s.Text.Length - 1] == ' ' ? s : null;
                }
                if (lastWithSpace != null) lastWithSpace.Text = lastWithSpace.Text.Substring(0, lastWithSpace.Text.Length - 1);
            }

            // Value of the position list (0 x, 1 y, 2 dx, 3 dy) for the next character; the innermost element wins.
            static bool Lookup(TNode node, int which, out double v)
            {
                v = 0;
                for (TNode t = node; t != null; t = t.Parent)
                {
                    List<double> l = which == 0 ? t.X : which == 1 ? t.Y : which == 2 ? t.Dx : t.Dy;
                    if (l != null && t.Count < l.Count) { v = l[t.Count]; return true; }
                }
                return false;
            }

            // How many of the next characters still have individual positions.
            static int Explicit(TNode node)
            {
                int k = 0;
                for (TNode t = node; t != null; t = t.Parent)
                {
                    if (t.X != null) k = Math.Max(k, t.X.Count - t.Count);
                    if (t.Y != null) k = Math.Max(k, t.Y.Count - t.Count);
                    if (t.Dx != null) k = Math.Max(k, t.Dx.Count - t.Count);
                    if (t.Dy != null) k = Math.Max(k, t.Dy.Count - t.Count);
                }
                return k;
            }

            // Glyph outlines of a string with the alphabetic baseline starting at (x, y), in user space.
#pragma warning disable 0618   // the FormattedText constructor without pixelsPerDip also exists on older .NET 4.x
            M.Geometry TextGeometry(string text, Ctx c, double x, double y, out double advance)
            {
                advance = 0;
                if (text.Length == 0) return null;
                const double Em = 100;                    // glyphs are built at a fixed size and scaled
                double k = EmOf(c) / Em;
                M.Typeface tf = MakeTypeface(c);
                string ls = Inh(c, "letter-spacing", "normal"), ws = Inh(c, "word-spacing", "normal");
                double letter = ls == "normal" ? 0 : Len(ls, c, 2, 0), word = ws == "normal" ? 0 : Len(ws, c, 2, 0);
                string deco = Inh(c, "text-decoration", "none");
                M.GeometryGroup all = new M.GeometryGroup();
                all.FillRule = M.FillRule.Nonzero;
                try
                {
                    int step = letter == 0 && word == 0 ? text.Length : 1;   // spacing: character by character
                    for (int i = 0; i < text.Length; i += step)
                    {
                        string part = text.Substring(i, step);
                        if (step == 1 && char.IsHighSurrogate(part[0]) && i + 1 < text.Length) { part = text.Substring(i, 2); i++; }
                        M.FormattedText ft = new M.FormattedText(part, CultureInfo.CurrentUICulture, W.FlowDirection.LeftToRight, tf, Em, M.Brushes.Black);
                        if (deco.Contains("underline")) ft.SetTextDecorations(W.TextDecorations.Underline);
                        else if (deco.Contains("line-through")) ft.SetTextDecorations(W.TextDecorations.Strikethrough);
                        M.Geometry g = ft.BuildGeometry(new W.Point(advance / k, -ft.Baseline));
                        if (g != null && !g.IsEmpty()) all.Children.Add(g);
                        advance += ft.WidthIncludingTrailingWhitespace * k;
                        if (step == 1) advance += letter + (part == " " ? word : 0);
                    }
                }
                catch (Exception) { }   // a broken font must not stop the import
                if (all.Children.Count == 0) return null;
                all.Transform = new M.MatrixTransform(k, 0, 0, k, x, y);
                return all;
            }
#pragma warning restore 0618

            static HashSet<string> installedFonts;

            M.Typeface MakeTypeface(Ctx c)
            {
                if (installedFonts == null)
                {
                    HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        foreach (M.FontFamily ff in M.Fonts.SystemFontFamilies)
                        {
                            set.Add(ff.Source);
                            foreach (string nm in ff.FamilyNames.Values) set.Add(nm);
                        }
                    }
                    catch (Exception) { }
                    installedFonts = set;
                }
                bool bold = false, italic = false;
                string family = null;
                foreach (string raw in Inh(c, "font-family", "Arial").Split(','))
                {
                    string n = raw.Trim().Trim('"', '\'').Trim();
                    if (n.Length == 0) continue;
                    switch (n.ToLowerInvariant())
                    {
                        case "sans-serif": case "helvetica": case "helvetica neue": case "system-ui": case "ui-sans-serif": n = "Arial"; break;
                        case "serif": case "times": case "ui-serif": n = "Times New Roman"; break;
                        case "monospace": case "courier": case "ui-monospace": n = "Courier New"; break;
                        case "cursive": n = "Comic Sans MS"; break;
                        case "fantasy": n = "Impact"; break;
                    }
                    if (installedFonts.Contains(n)) { family = n; break; }
                    // PostScript names as written by Illustrator / PDF tools: "ArialMT", "Arial-BoldMT", "Verdana-BoldItalic"
                    string ps = n, style = "";
                    int dash = ps.IndexOf('-');
                    if (dash > 0) { style = ps.Substring(dash + 1).ToLowerInvariant(); ps = ps.Substring(0, dash); }
                    if (ps.EndsWith("MT", StringComparison.Ordinal)) ps = ps.Substring(0, ps.Length - 2);
                    if (ps.EndsWith("PS", StringComparison.Ordinal)) ps = ps.Substring(0, ps.Length - 2);
                    if (ps == "Helvetica") ps = "Arial";
                    if (ps == "TimesNewRoman" || ps == "Times") ps = "Times New Roman";
                    if (ps == "CourierNew" || ps == "Courier") ps = "Courier New";
                    if (ps.Length > 0 && ps != n && installedFonts.Contains(ps))
                    {
                        family = ps;
                        bold = style.Contains("bold") || style.Contains("black") || style.Contains("heavy");
                        italic = style.Contains("italic") || style.Contains("oblique");
                        break;
                    }
                }
                if (family == null) family = "Arial";

                int weight = 400;
                string fw = Inh(c, "font-weight", "normal").Trim().ToLowerInvariant();
                double num;
                if (fw == "bold") weight = 700;
                else if (fw == "bolder") weight = 700;
                else if (fw == "lighter") weight = 300;
                else if (double.TryParse(fw, NumberStyles.Float, Inv, out num)) weight = (int)Math.Max(1, Math.Min(999, num));
                if (bold && weight < 600) weight = 700;
                string fst = Inh(c, "font-style", "normal").Trim().ToLowerInvariant();
                if (fst.StartsWith("italic", StringComparison.Ordinal) || fst.StartsWith("oblique", StringComparison.Ordinal)) italic = true;
                try
                {
                    // the extra families supply characters the font lacks (symbols, check marks, other scripts)
                    return new M.Typeface(new M.FontFamily(family + ", Segoe UI Symbol, Global User Interface"), italic ? W.FontStyles.Italic : W.FontStyles.Normal,
                        W.FontWeight.FromOpenTypeWeight(weight), W.FontStretches.Normal, new M.FontFamily("Arial"));
                }
                catch (Exception) { return new M.Typeface("Arial"); }
            }

            // ------------------------------------------------------------ style sheets (simple CSS)

            sealed class Rule
            {
                public string Tag, Id;
                public List<string> Classes = new List<string>();
                public int Spec, Order;
                public Dictionary<string, string> Decl;
            }
            readonly List<Rule> rules = new List<Rule>();

            // Reads all <style> elements. Supported selectors: tag, .class, #id, tag.class, * and comma lists.
            void ReadStyleSheets()
            {
                foreach (XElement e in root.Descendants())
                {
                    if (e.Name.LocalName != "style") continue;
                    string type = (string)e.Attribute("type");
                    if (!string.IsNullOrEmpty(type) && type.Trim().ToLowerInvariant() != "text/css") continue;
                    ParseCss(e.Value);
                }
                rules.Sort(delegate(Rule a, Rule b) { return a.Spec != b.Spec ? a.Spec.CompareTo(b.Spec) : a.Order.CompareTo(b.Order); });
            }

            void ParseCss(string css)
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < css.Length; i++)      // remove comments
                {
                    if (css[i] == '/' && i + 1 < css.Length && css[i + 1] == '*')
                    {
                        int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                        if (end < 0) break;
                        i = end + 1;
                        continue;
                    }
                    sb.Append(css[i]);
                }
                css = sb.ToString().Replace("<!--", " ").Replace("-->", " ");
                int pos = 0;
                while (pos < css.Length)
                {
                    int open = css.IndexOf('{', pos);
                    if (open < 0) break;
                    string selector = css.Substring(pos, open - pos).Trim();
                    int semi = selector.LastIndexOf(';');   // e.g. "@import ...; .a" or "@charset ...;"
                    if (semi >= 0) selector = selector.Substring(semi + 1).Trim();
                    int close;
                    if (selector.StartsWith("@", StringComparison.Ordinal))
                    {
                        int depth = 1; close = open + 1;       // @media, @font-face ...: skip the whole block
                        while (close < css.Length && depth > 0) { if (css[close] == '{') depth++; else if (css[close] == '}') depth--; close++; }
                        pos = close;
                        continue;
                    }
                    close = css.IndexOf('}', open);
                    if (close < 0) close = css.Length;
                    Dictionary<string, string> decl = new Dictionary<string, string>(StringComparer.Ordinal);
                    ParseDeclarations(css.Substring(open + 1, close - open - 1), decl);
                    pos = Math.Min(css.Length, close + 1);
                    if (decl.Count == 0) continue;
                    foreach (string one in selector.Split(','))
                    {
                        Rule r = ParseSelector(one.Trim());
                        if (r == null) continue;
                        r.Decl = decl; r.Order = rules.Count;
                        rules.Add(r);
                    }
                }
            }

            static Rule ParseSelector(string s)
            {
                if (s.Length == 0 || s.IndexOfAny(new char[] { ' ', '>', '+', '~', '[', ':', '\t', '\n', '\r' }) >= 0) return null;   // too complex
                Rule r = new Rule();
                int i = 0;
                while (i < s.Length)
                {
                    char kind = s[i] == '.' || s[i] == '#' ? s[i] : ' ';
                    int start = kind == ' ' ? i : i + 1, j = start;
                    while (j < s.Length && s[j] != '.' && s[j] != '#') j++;
                    string name = s.Substring(start, j - start);
                    if (name.Length == 0) return null;
                    if (kind == '.') { r.Classes.Add(name); r.Spec += 10; }
                    else if (kind == '#') { r.Id = name; r.Spec += 100; }
                    else if (name != "*") { r.Tag = name; r.Spec += 1; }
                    i = j;
                }
                return r;
            }

            void ApplyCss(XElement e, Dictionary<string, string> d)
            {
                if (rules.Count == 0) return;
                string id = Get(d, "id"), cls = Get(d, "class");
                string[] classes = cls == null ? null : cls.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (Rule r in rules)
                {
                    if (r.Tag != null && r.Tag != e.Name.LocalName) continue;
                    if (r.Id != null && r.Id != id) continue;
                    bool ok = true;
                    foreach (string rc in r.Classes)
                        if (classes == null || Array.IndexOf(classes, rc) < 0) { ok = false; break; }
                    if (!ok) continue;
                    foreach (KeyValuePair<string, string> kv in r.Decl) d[kv.Key] = kv.Value;
                }
            }

            // ------------------------------------------------------------ use, symbol, switch

            readonly HashSet<XElement> useStack = new HashSet<XElement>();

            void DrawUse(XElement e, Dictionary<string, string> p, Ctx c)
            {
                string href = Get(p, "href");
                XElement t;
                if (href == null || !href.StartsWith("#", StringComparison.Ordinal) || !ids.TryGetValue(href.Substring(1), out t)) return;
                if (useStack.Contains(t)) return;   // reference loop
                c.Ctm = new M.Matrix(1, 0, 0, 1, Len(Get(p, "x"), c, 0, 0), Len(Get(p, "y"), c, 1, 0)) * c.Ctm;
                useStack.Add(t);
                try
                {
                    string tn = t.Name.LocalName;
                    if (tn == "symbol" || tn == "svg")
                    {
                        Dictionary<string, string> tp = Props(t);
                        if (Get(tp, "display") == "none" && tn == "svg") return;
                        Ctx sc = Child(c, tp, tn == "svg");
                        if (!ApplyClipPath(t, tn, tp, sc)) return;
                        // width/height on the use element replace those of the symbol / svg
                        double w = Len(Get(p, "width") ?? Get(tp, "width"), c, 0, c.VpW), h = Len(Get(p, "height") ?? Get(tp, "height"), c, 1, c.VpH);
                        double x = tn == "svg" ? Len(Get(tp, "x"), c, 0, 0) : 0, y = tn == "svg" ? Len(Get(tp, "y"), c, 1, 0) : 0;
                        DrawViewport(t, tp, sc, x, y, w, h);
                    }
                    else Draw(t, c);
                }
                finally { useStack.Remove(t); }
            }

            // <switch>: the first child that can be shown (Illustrator puts a foreignObject first, then the drawing).
            void DrawSwitch(XElement e, Ctx c)
            {
                foreach (XElement ch in e.Elements())
                {
                    if (ch.Name.LocalName == "foreignObject" || ch.Attribute("requiredExtensions") != null) continue;
                    Draw(ch, c);
                    return;
                }
            }

            // ------------------------------------------------------------ clipping

            // Applies the clip-path property of an element to c.Clip. False when nothing stays visible.
            bool ApplyClipPath(XElement e, string name, Dictionary<string, string> p, Ctx c)
            {
                string v = Get(p, "clip-path");
                if (v == null || !v.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) return true;
                int close = v.IndexOf(')');
                if (close < 0) return true;
                XElement cp;
                string id = v.Substring(4, close - 4).Trim().Trim('"', '\'').Trim().TrimStart('#');
                if (!ids.TryGetValue(id, out cp) || cp.Name.LocalName != "clipPath") return true;
                if (c.Depth > MaxDepth || useStack.Contains(cp)) return true;

                Dictionary<string, string> cpp = Props(cp);
                M.Matrix m = c.Ctm;
                if (Get(cpp, "clipPathUnits") == "objectBoundingBox")
                {
                    W.Rect bb = BBox(e, name, p, c);
                    if (bb.IsEmpty || !(bb.Width > 0) || !(bb.Height > 0)) return false;
                    m = new M.Matrix(bb.Width, 0, 0, bb.Height, bb.X, bb.Y) * m;
                }
                List<VShape> saved = Out;
                Out = new List<VShape>();
                clipMode++; useStack.Add(cp);
                bool wasMeasuring = measuring; measuring = false;
                M.Geometry clip = null;
                try
                {
                    Ctx cc = new Ctx();
                    cc.Inh = new Dictionary<string, string>(c.Inh, StringComparer.Ordinal);
                    cc.Inh.Remove("visibility");
                    cc.Ctm = m; cc.VpW = c.VpW; cc.VpH = c.VpH; cc.Depth = c.Depth + 1;
                    cc = Child(cc, cpp, true);
                    if (ApplyClipPath(cp, "clipPath", cpp, cc))     // a clipPath can be clipped itself
                    {
                        DrawChildren(cp, cc);
                        foreach (VShape s in Out)
                            clip = clip == null ? s.Area : M.Geometry.Combine(clip, s.Area, M.GeometryCombineMode.Union, null, TolMm, M.ToleranceType.Absolute);
                    }
                }
                finally { clipMode--; useStack.Remove(cp); Out = saved; measuring = wasMeasuring; }
                if (clip == null) return false;
                clip = ClipTo(clip, c.Clip);
                if (clip == null) return false;
                if (clip.CanFreeze) clip.Freeze();
                c.Clip = clip;
                return true;
            }

            // Bounding box of an element's geometry in its own user space (fills only), for objectBoundingBox units.
            W.Rect BBox(XElement e, string name, Dictionary<string, string> p, Ctx c)
            {
                List<VShape> saved = Out;
                Out = new List<VShape>();
                clipMode++;
                bool wasMeasuring = measuring; measuring = true;
                W.Rect r = W.Rect.Empty;
                try
                {
                    Ctx cc = new Ctx();
                    cc.Inh = new Dictionary<string, string>(c.Inh, StringComparer.Ordinal);
                    cc.VpW = c.VpW; cc.VpH = c.VpH; cc.Depth = c.Depth + 1;
                    cc.Ctm = M.Matrix.Identity;
                    DrawContent(e, name, p, cc);
                    foreach (VShape s in Out) r.Union(s.Area.Bounds);
                }
                finally { clipMode--; measuring = wasMeasuring; Out = saved; }
                return r;
            }

            // ------------------------------------------------------------ images

            void DrawImage(XElement e, Dictionary<string, string> p, Ctx c)
            {
                if (clipMode > 0) return;
                string vis = Inh(c, "visibility", "visible");
                if (vis == "hidden" || vis == "collapse") return;
                D.Bitmap bmp = LoadBitmap(Get(p, "href"));
                if (bmp == null) return;
                try
                {
                    double iw = bmp.Width, ih = bmp.Height;
                    double x = Len(Get(p, "x"), c, 0, 0), y = Len(Get(p, "y"), c, 1, 0);
                    double w = Len(Get(p, "width"), c, 0, double.NaN), h = Len(Get(p, "height"), c, 1, double.NaN);
                    if (double.IsNaN(w) && double.IsNaN(h)) { w = iw; h = ih; }
                    else if (double.IsNaN(w)) w = h * iw / ih;
                    else if (double.IsNaN(h)) h = w * ih / iw;
                    if (!(w > 0) || !(h > 0)) return;
                    // image pixels -> user space (preserveAspectRatio like a viewBox of the image size)
                    M.Matrix im = ViewBoxMatrix(new double[] { 0, 0, iw, ih }, x, y, w, h, Get(p, "preserveAspectRatio"));
                    W.Rect dest = new W.Rect(im.OffsetX, im.OffsetY, iw * im.M11, ih * im.M22);
                    W.Rect visible = W.Rect.Intersect(dest, new W.Rect(x, y, w, h));
                    if (visible.IsEmpty) return;
                    M.Geometry area = ClipTo(Bake(new M.RectangleGeometry(visible), c.Ctm, M.FillRule.Nonzero), c.Clip);
                    if (area == null) return;
                    M.Matrix m = c.Ctm;
                    double eps = 1e-6 * ScaleOf(m);
                    if (Math.Abs(m.M12) < eps && Math.Abs(m.M21) < eps && m.M11 > 0 && m.M22 > 0)
                    {
                        // upright: keep the original pixels
                        W.Rect r = new W.Rect(m.Transform(dest.TopLeft), m.Transform(dest.BottomRight));
                        Out.Add(VShape.Picture(area, FlattenBitmap(bmp, c.Opacity), r));
                        return;
                    }
                    // rotated / mirrored / skewed: render into an upright bitmap over the bounding box
                    W.Rect b = area.Bounds;
                    double ppm = Math.Min(PicPxPerMm, MaxPicPx / Math.Max(b.Width, b.Height));
                    int pw = Math.Max(1, (int)Math.Ceiling(b.Width * ppm)), ph = Math.Max(1, (int)Math.Ceiling(b.Height * ppm));
                    D.Bitmap o = new D.Bitmap(pw, ph, D.Imaging.PixelFormat.Format24bppRgb);
                    using (D.Graphics g = D.Graphics.FromImage(o))
                    {
                        g.Clear(D.Color.White);
                        g.InterpolationMode = D.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = D.Drawing2D.PixelOffsetMode.Half;
                        M.Matrix t = im * m;
                        t.Translate(-b.X, -b.Y);
                        t.Scale(ppm, ppm);
                        using (D.Drawing2D.Matrix gm = new D.Drawing2D.Matrix((float)t.M11, (float)t.M12, (float)t.M21, (float)t.M22, (float)t.OffsetX, (float)t.OffsetY))
                        {
                            g.Transform = gm;
                            DrawBitmap(g, bmp, c.Opacity);
                        }
                    }
                    Out.Add(VShape.Picture(area, o, new W.Rect(b.X, b.Y, pw / ppm, ph / ppm)));
                }
                finally { bmp.Dispose(); }
            }

            // Copy of a bitmap as 24 bpp with transparency (and the given opacity) flattened onto white.
            static D.Bitmap FlattenBitmap(D.Bitmap src, double opacity)
            {
                D.Bitmap o = new D.Bitmap(src.Width, src.Height, D.Imaging.PixelFormat.Format24bppRgb);
                using (D.Graphics g = D.Graphics.FromImage(o))
                {
                    g.Clear(D.Color.White);
                    g.InterpolationMode = D.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = D.Drawing2D.PixelOffsetMode.Half;
                    DrawBitmap(g, src, opacity);
                }
                return o;
            }

            static void DrawBitmap(D.Graphics g, D.Bitmap src, double opacity)
            {
                using (D.Imaging.ImageAttributes ia = new D.Imaging.ImageAttributes())
                {
                    ia.SetWrapMode(D.Drawing2D.WrapMode.TileFlipXY);   // no pale seam at the edges when scaling
                    if (opacity < 0.997)
                    {
                        D.Imaging.ColorMatrix cm = new D.Imaging.ColorMatrix();
                        cm.Matrix33 = (float)Math.Max(0, opacity);
                        ia.SetColorMatrix(cm);
                    }
                    g.DrawImage(src, new D.Rectangle(0, 0, src.Width, src.Height), 0, 0, src.Width, src.Height, D.GraphicsUnit.Pixel, ia);
                }
            }

            // Embedded (data: URI) or local picture file. Nothing is ever loaded from the network.
            D.Bitmap LoadBitmap(string href)
            {
                if (string.IsNullOrEmpty(href)) return null;
                try
                {
                    byte[] bytes;
                    if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        int comma = href.IndexOf(',');
                        if (comma < 0) return null;
                        string head = href.Substring(5, comma - 5).ToLowerInvariant();
                        if (!head.Contains("base64") || head.Contains("svg")) return null;
                        StringBuilder sb = new StringBuilder(href.Length - comma);
                        for (int i = comma + 1; i < href.Length; i++)
                            if (!char.IsWhiteSpace(href[i])) sb.Append(href[i]);
                        string b64 = Uri.UnescapeDataString(sb.ToString());
                        while (b64.Length % 4 != 0) b64 += "=";
                        bytes = Convert.FromBase64String(b64);
                    }
                    else
                    {
                        string f = href;
                        if (f.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || f.StartsWith("https:", StringComparison.OrdinalIgnoreCase)
                            || f.StartsWith("ftp:", StringComparison.OrdinalIgnoreCase) || f.StartsWith("//", StringComparison.Ordinal)
                            || f.StartsWith("\\\\", StringComparison.Ordinal)) return null;
                        if (f.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) f = f.Substring(5).TrimStart('/');
                        f = Uri.UnescapeDataString(f).Replace('/', Path.DirectorySeparatorChar);
                        if (!Path.IsPathRooted(f)) f = Path.Combine(baseDir, f);
                        if (!File.Exists(f) || IsSvg(f)) return null;
                        bytes = File.ReadAllBytes(f);
                    }
                    using (MemoryStream ms = new MemoryStream(bytes))
                    using (D.Image tmp = D.Image.FromStream(ms))
                        return new D.Bitmap(tmp);   // independent copy (GDI+ would otherwise need the stream kept open)
                }
                catch (Exception) { return null; }
            }

            // ------------------------------------------------------------ gradients and patterns

            // Fills area (mm) with a gradient / pattern: rendered into a picture. False = use the fallback color.
            bool EmitServer(M.Geometry area, Paint paint, double a, W.Rect bbox, Ctx c)
            {
                if (a <= 0.003) return true;
                try
                {
                    // the element and everything it inherits through href: first definition of an attribute wins
                    List<XElement> els = new List<XElement>();
                    List<Dictionary<string, string>> chain = new List<Dictionary<string, string>>();
                    for (XElement e = paint.Server; e != null && els.Count < 20 && !els.Contains(e); )
                    {
                        Dictionary<string, string> ep = Props(e);
                        els.Add(e); chain.Add(ep);
                        string href = Get(ep, "href");
                        if (href == null || !href.StartsWith("#", StringComparison.Ordinal) || !ids.TryGetValue(href.Substring(1), out e)) break;
                    }
                    bool pattern = paint.Server.Name.LocalName == "pattern";
                    string units = ChainGet(chain, pattern ? "patternUnits" : "gradientUnits");
                    bool obb = units != "userSpaceOnUse";
                    if (obb && (bbox.IsEmpty || !(bbox.Width > 0) || !(bbox.Height > 0))) return false;
                    M.Matrix tr = ParseTransform(ChainGet(chain, pattern ? "patternTransform" : "gradientTransform"));
                    if (!tr.HasInverse) return false;

                    M.Brush brush = pattern ? PatternBrush(els, chain, obb, bbox, tr, c) : GradientBrush(els, chain, obb, bbox, tr, c);
                    if (brush == null) return false;
                    M.SolidColorBrush solid = brush as M.SolidColorBrush;
                    if (solid != null)
                    {
                        M.Color sc = solid.Color;
                        double sa = a * sc.A / 255.0;
                        if (sa > 0.003) Out.Add(VShape.Solid(area, Blend((sc.R << 16) | (sc.G << 8) | sc.B, sa)));
                        return true;
                    }
                    brush.Opacity = a;
                    return RenderBrush(brush, c.Ctm, area);
                }
                catch (Exception) { return false; }
            }

            static string ChainGet(List<Dictionary<string, string>> chain, string name)
            {
                foreach (Dictionary<string, string> d in chain)
                {
                    string v;
                    if (d.TryGetValue(name, out v)) return v;
                }
                return null;
            }

            // Gradient coordinate: fraction of the bounding box (objectBoundingBox) or a user-space length.
            double GLen(List<Dictionary<string, string>> chain, string name, bool obb, Ctx c, int axis, double defFraction)
            {
                string s = ChainGet(chain, name);
                if (obb)
                {
                    if (s == null) return defFraction;
                    s = s.Trim();
                    double v;
                    bool pc = s.EndsWith("%");
                    if (!double.TryParse(pc ? s.Substring(0, s.Length - 1) : s, NumberStyles.Float, Inv, out v)) return defFraction;
                    return pc ? v / 100 : v;
                }
                double full = axis == 0 ? c.VpW : axis == 1 ? c.VpH : Math.Sqrt((c.VpW * c.VpW + c.VpH * c.VpH) / 2);
                return Len(s, c, axis, defFraction * full);
            }

            M.Brush GradientBrush(List<XElement> els, List<Dictionary<string, string>> chain, bool obb, W.Rect bbox, M.Matrix tr, Ctx c)
            {
                // stops come from the first gradient in the chain that has any
                M.GradientStopCollection stops = new M.GradientStopCollection();
                double lastOffset = 0;
                foreach (XElement g in els)
                {
                    foreach (XElement st in g.Elements())
                    {
                        if (st.Name.LocalName != "stop") continue;
                        Dictionary<string, string> sp = Props(st);
                        double off = Unit01(Get(sp, "offset"), 0);
                        if (off < lastOffset) off = lastOffset;
                        lastOffset = off;
                        string col = Get(sp, "stop-color") ?? "black";
                        if (col.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) col = Inh(c, "color", "black");
                        int rgb; double ca;
                        if (!ParseColor(col, out rgb, out ca)) { rgb = 0; ca = col == "transparent" ? 0 : 1; }
                        ca *= Unit01(Get(sp, "stop-opacity"), 1);
                        stops.Add(new M.GradientStop(M.Color.FromArgb((byte)Math.Round(255 * ca), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb), off));
                    }
                    if (stops.Count > 0) break;
                }
                if (stops.Count == 0) return null;
                bool same = true;
                foreach (M.GradientStop gs in stops) if (gs.Color != stops[0].Color) same = false;
                if (same) return new M.SolidColorBrush(stops[0].Color);

                M.Matrix m = tr;
                if (obb) m = tr * new M.Matrix(bbox.Width, 0, 0, bbox.Height, bbox.X, bbox.Y);
                M.GradientBrush gb;
                if (els[0].Name.LocalName == "linearGradient")
                {
                    W.Point p1 = new W.Point(GLen(chain, "x1", obb, c, 0, 0), GLen(chain, "y1", obb, c, 1, 0));
                    W.Point p2 = new W.Point(GLen(chain, "x2", obb, c, 0, 1), GLen(chain, "y2", obb, c, 1, 0));
                    if (p1 == p2) return new M.SolidColorBrush(stops[stops.Count - 1].Color);
                    gb = new M.LinearGradientBrush(stops, p1, p2);
                }
                else
                {
                    double cx = GLen(chain, "cx", obb, c, 0, 0.5), cy = GLen(chain, "cy", obb, c, 1, 0.5), r = GLen(chain, "r", obb, c, 2, 0.5);
                    if (!(r > 0)) return new M.SolidColorBrush(stops[stops.Count - 1].Color);
                    double fx = ChainGet(chain, "fx") != null ? GLen(chain, "fx", obb, c, 0, 0.5) : cx;
                    double fy = ChainGet(chain, "fy") != null ? GLen(chain, "fy", obb, c, 1, 0.5) : cy;
                    double fd = Math.Sqrt((fx - cx) * (fx - cx) + (fy - cy) * (fy - cy));
                    if (fd > 0.98 * r) { fx = cx + (fx - cx) * 0.98 * r / fd; fy = cy + (fy - cy) * 0.98 * r / fd; }   // focus stays inside
                    M.RadialGradientBrush rb = new M.RadialGradientBrush(stops);
                    rb.Center = new W.Point(cx, cy); rb.GradientOrigin = new W.Point(fx, fy);
                    rb.RadiusX = r; rb.RadiusY = r;
                    gb = rb;
                }
                gb.MappingMode = M.BrushMappingMode.Absolute;
                gb.ColorInterpolationMode = M.ColorInterpolationMode.SRgbLinearInterpolation;
                string spread = ChainGet(chain, "spreadMethod");
                gb.SpreadMethod = spread == "reflect" ? M.GradientSpreadMethod.Reflect : spread == "repeat" ? M.GradientSpreadMethod.Repeat : M.GradientSpreadMethod.Pad;
                gb.Transform = new M.MatrixTransform(m);
                return gb;
            }

            // The pattern tile is drawn with the normal machinery into vector shapes and repeated by a tile brush.
            M.Brush PatternBrush(List<XElement> els, List<Dictionary<string, string>> chain, bool obb, W.Rect bbox, M.Matrix tr, Ctx c)
            {
                double tx = GLen(chain, "x", obb, c, 0, 0), ty = GLen(chain, "y", obb, c, 1, 0);
                double tw = GLen(chain, "width", obb, c, 0, 0), th = GLen(chain, "height", obb, c, 1, 0);
                if (obb) { tx = bbox.X + tx * bbox.Width; ty = bbox.Y + ty * bbox.Height; tw *= bbox.Width; th *= bbox.Height; }
                if (!(tw > 0) || !(th > 0)) return null;
                XElement content = null;
                foreach (XElement g in els) if (g.HasElements) { content = g; break; }
                if (content == null) return null;

                // the tile is drawn at about its final size in mm so that the flattening tolerance fits
                double s = ScaleOf(tr * c.Ctm);
                M.Matrix k = M.Matrix.Identity;
                double[] vb = ParseViewBox(ChainGet(chain, "viewBox"));
                if (vb != null) k = ViewBoxMatrix(vb, 0, 0, tw, th, ChainGet(chain, "preserveAspectRatio"));
                else if (ChainGet(chain, "patternContentUnits") == "objectBoundingBox")
                {
                    if (bbox.IsEmpty) return null;
                    k = new M.Matrix(bbox.Width, 0, 0, bbox.Height, 0, 0);
                }
                k.Scale(s, s);
                List<VShape> saved = Out, tile = new List<VShape>();
                Out = tile;
                useStack.Add(els[0]);
                try
                {
                    Ctx pc = new Ctx();
                    pc.Inh = new Dictionary<string, string>(StringComparer.Ordinal);
                    pc.Inh["font-size"] = "16";
                    pc.Ctm = k; pc.VpW = c.VpW; pc.VpH = c.VpH; pc.Depth = c.Depth + 1;
                    pc.Clip = new M.RectangleGeometry(new W.Rect(0, 0, tw * s, th * s));
                    pc = Child(pc, chain[els.IndexOf(content)], false);
                    DrawChildren(content, pc);
                }
                finally { Out = saved; useStack.Remove(els[0]); }
                if (tile.Count == 0) return null;

                M.DrawingGroup dg = new M.DrawingGroup();
                foreach (VShape sh in tile)
                {
                    if (sh.Image != null) { sh.Image.Dispose(); continue; }   // pictures inside a pattern are left out
                    M.Color col = M.Color.FromRgb((byte)(sh.Rgb >> 16), (byte)(sh.Rgb >> 8), (byte)sh.Rgb);
                    dg.Children.Add(new M.GeometryDrawing(new M.SolidColorBrush(col), null, sh.Area));
                }
                if (dg.Children.Count == 0) return null;
                M.DrawingBrush db = new M.DrawingBrush(dg);
                db.TileMode = M.TileMode.Tile; db.Stretch = M.Stretch.Fill;
                db.ViewboxUnits = M.BrushMappingMode.Absolute; db.Viewbox = new W.Rect(0, 0, tw * s, th * s);
                db.ViewportUnits = M.BrushMappingMode.Absolute; db.Viewport = new W.Rect(tx, ty, tw, th);
                db.Transform = new M.MatrixTransform(tr);
                return db;
            }

            // Renders a brush (defined in user space) over the bounds of area into a picture shape.
            bool RenderBrush(M.Brush brush, M.Matrix userToMm, M.Geometry area)
            {
                W.Rect b = area.Bounds;
                double ppm = Math.Min(PicPxPerMm, MaxPicPx / Math.Max(b.Width, b.Height));
                int pw = Math.Max(1, (int)Math.Ceiling(b.Width * ppm)), ph = Math.Max(1, (int)Math.Ceiling(b.Height * ppm));
                M.Matrix t = userToMm;
                t.Translate(-b.X, -b.Y);
                t.Scale(ppm, ppm);
                M.Matrix own = brush.Transform != null ? brush.Transform.Value : M.Matrix.Identity;
                brush.Transform = new M.MatrixTransform(own * t);
                M.DrawingVisual dv = new M.DrawingVisual();
                using (M.DrawingContext dc = dv.RenderOpen())
                {
                    W.Rect all = new W.Rect(0, 0, pw, ph);
                    dc.DrawRectangle(M.Brushes.White, null, all);   // transparency is flattened onto white
                    dc.DrawRectangle(brush, null, all);
                }
                M.Imaging.RenderTargetBitmap rtb = new M.Imaging.RenderTargetBitmap(pw, ph, 96, 96, M.PixelFormats.Pbgra32);
                rtb.Render(dv);
                M.Imaging.FormatConvertedBitmap fc = new M.Imaging.FormatConvertedBitmap(rtb, M.PixelFormats.Bgr24, null, 0);
                D.Bitmap o = new D.Bitmap(pw, ph, D.Imaging.PixelFormat.Format24bppRgb);
                D.Imaging.BitmapData bd = o.LockBits(new D.Rectangle(0, 0, pw, ph), D.Imaging.ImageLockMode.WriteOnly, D.Imaging.PixelFormat.Format24bppRgb);
                try { fc.CopyPixels(new W.Int32Rect(0, 0, pw, ph), bd.Scan0, bd.Stride * ph, bd.Stride); }
                finally { o.UnlockBits(bd); }
                Out.Add(VShape.Picture(area, o, new W.Rect(b.X, b.Y, pw / ppm, ph / ppm)));
                return true;
            }

        }

        // ---------------------------------------------------------------- scanner for number lists and path data

        // Reads SVG numbers including the compact forms: "1.5.5" (= 1.5 0.5), "1-2", "1e-5", ".5".
        sealed class Scan
        {
            readonly string s;
            int p;
            public Scan(string s) { this.s = s ?? ""; }

            public void Skip()
            {
                while (p < s.Length && (s[p] == ' ' || s[p] == ',' || s[p] == '\t' || s[p] == '\r' || s[p] == '\n')) p++;
            }
            public char Peek() { Skip(); return p < s.Length ? s[p] : '\0'; }
            public void Next() { p++; }
            public string Rest() { return s.Substring(p); }

            public bool Number(out double v)
            {
                v = 0;
                Skip();
                int start = p, q = p;
                if (q < s.Length && (s[q] == '+' || s[q] == '-')) q++;
                int digits = 0;
                while (q < s.Length && s[q] >= '0' && s[q] <= '9') { q++; digits++; }
                if (q < s.Length && s[q] == '.')
                {
                    q++;
                    while (q < s.Length && s[q] >= '0' && s[q] <= '9') { q++; digits++; }
                }
                if (digits == 0) return false;
                if (q < s.Length && (s[q] == 'e' || s[q] == 'E'))
                {
                    int r = q + 1;
                    if (r < s.Length && (s[r] == '+' || s[r] == '-')) r++;
                    if (r < s.Length && s[r] >= '0' && s[r] <= '9')
                    {
                        while (r < s.Length && s[r] >= '0' && s[r] <= '9') r++;
                        q = r;
                    }
                }
                if (!double.TryParse(s.Substring(start, q - start), NumberStyles.Float, Inv, out v)) return false;
                if (double.IsNaN(v) || double.IsInfinity(v)) return false;
                p = q;
                return true;
            }

            // Arc flags are single characters and may be glued to the next number ("a1 1 0 011 1").
            public bool Flag(out bool f)
            {
                f = false;
                Skip();
                if (p >= s.Length || (s[p] != '0' && s[p] != '1')) return false;
                f = s[p] == '1';
                p++;
                return true;
            }
        }

        // ---------------------------------------------------------------- colors

        static bool ParseColor(string v, out int rgb, out double alpha)
        {
            rgb = 0; alpha = 1;
            if (string.IsNullOrEmpty(v)) return false;
            v = v.Trim().ToLowerInvariant();
            if (v == "none" || v == "transparent") return false;
            if (v[0] == '#')
            {
                string h = v.Substring(1);
                uint n;
                if (!uint.TryParse(h, NumberStyles.HexNumber, Inv, out n)) return false;
                if (h.Length == 3 || h.Length == 4)
                {
                    if (h.Length == 4) { alpha = (n & 15) / 15.0; n >>= 4; }
                    uint r = (n >> 8) & 15, g = (n >> 4) & 15, b = n & 15;
                    rgb = (int)((r * 17 << 16) | (g * 17 << 8) | (b * 17));
                    return true;
                }
                if (h.Length == 8) { alpha = (n & 255) / 255.0; n >>= 8; }
                else if (h.Length != 6) return false;
                rgb = (int)(n & 0xFFFFFF);
                return true;
            }
            int open = v.IndexOf('('), close = v.LastIndexOf(')');
            if (open > 0 && close > open)
            {
                string fn = v.Substring(0, open).Trim();
                string[] parts = v.Substring(open + 1, close - open - 1).Split(new char[] { ',', ' ', '/', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) return false;
                if (parts.Length >= 4) alpha = Unit01(parts[3]);
                if (fn == "rgb" || fn == "rgba")
                {
                    int c = 0;
                    for (int i = 0; i < 3; i++)
                    {
                        double x;
                        string t = parts[i];
                        bool pc = t.EndsWith("%");
                        if (!double.TryParse(pc ? t.Substring(0, t.Length - 1) : t, NumberStyles.Float, Inv, out x)) return false;
                        if (pc) x = x * 255 / 100;
                        c = (c << 8) | (int)Math.Max(0, Math.Min(255, Math.Round(x)));
                    }
                    rgb = c;
                    return true;
                }
                if (fn == "hsl" || fn == "hsla")
                {
                    double hh, ss, ll;
                    string hs = parts[0].Replace("deg", "");
                    if (!double.TryParse(hs, NumberStyles.Float, Inv, out hh)) return false;
                    if (!double.TryParse(parts[1].TrimEnd('%'), NumberStyles.Float, Inv, out ss)) return false;
                    if (!double.TryParse(parts[2].TrimEnd('%'), NumberStyles.Float, Inv, out ll)) return false;
                    hh = ((hh % 360) + 360) % 360 / 360.0; ss = Math.Max(0, Math.Min(1, ss / 100)); ll = Math.Max(0, Math.Min(1, ll / 100));
                    double q = ll < 0.5 ? ll * (1 + ss) : ll + ss - ll * ss, p2 = 2 * ll - q;
                    int r = (int)Math.Round(255 * Hue(p2, q, hh + 1.0 / 3)), g = (int)Math.Round(255 * Hue(p2, q, hh)), b = (int)Math.Round(255 * Hue(p2, q, hh - 1.0 / 3));
                    rgb = (r << 16) | (g << 8) | b;
                    return true;
                }
                return false;
            }
            return NamedColor(v, out rgb);
        }

        static double Unit01(string s)
        {
            double v;
            bool pc = s.EndsWith("%");
            if (!double.TryParse(pc ? s.Substring(0, s.Length - 1) : s, NumberStyles.Float, Inv, out v)) return 1;
            if (pc) v /= 100;
            return v < 0 ? 0 : v > 1 ? 1 : v;
        }

        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1; if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }

        // --- NAMED COLORS ---
        const string ColorTable =
            "aliceblue:f0f8ff,antiquewhite:faebd7,aqua:00ffff,aquamarine:7fffd4,azure:f0ffff,beige:f5f5dc," +
            "bisque:ffe4c4,black:000000,blanchedalmond:ffebcd,blue:0000ff,blueviolet:8a2be2,brown:a52a2a," +
            "burlywood:deb887,cadetblue:5f9ea0,chartreuse:7fff00,chocolate:d2691e,coral:ff7f50,cornflowerblue:6495ed," +
            "cornsilk:fff8dc,crimson:dc143c,cyan:00ffff,darkblue:00008b,darkcyan:008b8b,darkgoldenrod:b8860b," +
            "darkgray:a9a9a9,darkgreen:006400,darkgrey:a9a9a9,darkkhaki:bdb76b,darkmagenta:8b008b,darkolivegreen:556b2f," +
            "darkorange:ff8c00,darkorchid:9932cc,darkred:8b0000,darksalmon:e9967a,darkseagreen:8fbc8f,darkslateblue:483d8b," +
            "darkslategray:2f4f4f,darkslategrey:2f4f4f,darkturquoise:00ced1,darkviolet:9400d3,deeppink:ff1493,deepskyblue:00bfff," +
            "dimgray:696969,dimgrey:696969,dodgerblue:1e90ff,firebrick:b22222,floralwhite:fffaf0,forestgreen:228b22," +
            "fuchsia:ff00ff,gainsboro:dcdcdc,ghostwhite:f8f8ff,gold:ffd700,goldenrod:daa520,gray:808080," +
            "grey:808080,green:008000,greenyellow:adff2f,honeydew:f0fff0,hotpink:ff69b4,indianred:cd5c5c," +
            "indigo:4b0082,ivory:fffff0,khaki:f0e68c,lavender:e6e6fa,lavenderblush:fff0f5,lawngreen:7cfc00," +
            "lemonchiffon:fffacd,lightblue:add8e6,lightcoral:f08080,lightcyan:e0ffff,lightgoldenrodyellow:fafad2,lightgray:d3d3d3," +
            "lightgreen:90ee90,lightgrey:d3d3d3,lightpink:ffb6c1,lightsalmon:ffa07a,lightseagreen:20b2aa,lightskyblue:87cefa," +
            "lightslategray:778899,lightslategrey:778899,lightsteelblue:b0c4de,lightyellow:ffffe0,lime:00ff00,limegreen:32cd32," +
            "linen:faf0e6,magenta:ff00ff,maroon:800000,mediumaquamarine:66cdaa,mediumblue:0000cd,mediumorchid:ba55d3," +
            "mediumpurple:9370db,mediumseagreen:3cb371,mediumslateblue:7b68ee,mediumspringgreen:00fa9a,mediumturquoise:48d1cc,mediumvioletred:c71585," +
            "midnightblue:191970,mintcream:f5fffa,mistyrose:ffe4e1,moccasin:ffe4b5,navajowhite:ffdead,navy:000080," +
            "oldlace:fdf5e6,olive:808000,olivedrab:6b8e23,orange:ffa500,orangered:ff4500,orchid:da70d6," +
            "palegoldenrod:eee8aa,palegreen:98fb98,paleturquoise:afeeee,palevioletred:db7093,papayawhip:ffefd5,peachpuff:ffdab9," +
            "peru:cd853f,pink:ffc0cb,plum:dda0dd,powderblue:b0e0e6,purple:800080,rebeccapurple:663399," +
            "red:ff0000,rosybrown:bc8f8f,royalblue:4169e1,saddlebrown:8b4513,salmon:fa8072,sandybrown:f4a460," +
            "seagreen:2e8b57,seashell:fff5ee,sienna:a0522d,silver:c0c0c0,skyblue:87ceeb,slateblue:6a5acd," +
            "slategray:708090,slategrey:708090,snow:fffafa,springgreen:00ff7f,steelblue:4682b4,tan:d2b48c," +
            "teal:008080,thistle:d8bfd8,tomato:ff6347,turquoise:40e0d0,violet:ee82ee,wheat:f5deb3," +
            "white:ffffff,whitesmoke:f5f5f5,yellow:ffff00,yellowgreen:9acd32";
        static Dictionary<string, int> named;

        static bool NamedColor(string name, out int rgb)
        {
            if (named == null)
            {
                Dictionary<string, int> d = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (string item in ColorTable.Split(','))
                {
                    int i = item.IndexOf(':');
                    d[item.Substring(0, i)] = int.Parse(item.Substring(i + 1), NumberStyles.HexNumber, Inv);
                }
                named = d;
            }
            return named.TryGetValue(name, out rgb);
        }
        // --- END NAMED COLORS ---
    }
}
