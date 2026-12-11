// Turns a VectorDoc (from SVG, EMF/WMF, PowerPoint/Word exported as EMF) into the output WMF:
//  - every shape is cut by the shapes painted above it (exact geometry, WPF), so no two colors overlap -
//    each ribbon prints only its own areas, like the converter's other ribbon output
//  - solid areas stay exact vector areas (no rasterizing, no tracing) in the color the mode asks for
//    (ribbon colors use the same matching as pictures)
//  - only pictures - and, in the dithered modes, tints that need dots - are rasterized at printer resolution
//    and go through the normal picture pipeline, limited to the area where they are visible
//  - the drawing is trimmed to its content (a page-sized white background does not count)
// The result is written with VectorWmf.Build, i.e. in Lighthouse's clipart record layout.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using W = System.Windows;
using M = System.Windows.Media;

namespace WmfConverter
{
    public static class VectorCompose
    {
        const double Tol = 0.05;   // geometry tolerance in output pixels (1/300 inch -> 0.004 mm)

        public static ConvertResult Convert(VectorDoc doc, ConvertOptions o)
        {
            return Sta.Run(delegate { return ConvertCore(doc, o); });
        }

        // Print size in mm with the current size options (for the size warnings).
        public static void PrintSize(VectorDoc doc, ConvertOptions o, out double wMm, out double hMm)
        {
            W.Rect c = Sta.Run(delegate { return ContentRect(doc, o); });
            double sc = Scale(c, o);
            wMm = c.Width * sc; hMm = c.Height * sc;
        }

        // Area used: the page (or the manual crop of it); with auto-crop trimmed to the union of all shapes in it,
        // except a page-sized white background at the bottom.
        static W.Rect ContentRect(VectorDoc doc, ConvertOptions o)
        {
            W.Rect page = new W.Rect(0, 0, Math.Max(0.01, doc.WidthMm), Math.Max(0.01, doc.HeightMm));
            W.Rect full = page;
            if (!o.Crop.IsEmpty)
                page = new W.Rect(full.Width * o.Crop.Left, full.Height * o.Crop.Top,
                    Math.Max(0.01, full.Width * o.Crop.Width), Math.Max(0.01, full.Height * o.Crop.Height));
            if (!o.AutoCrop) return page;
            W.Rect u = W.Rect.Empty;
            for (int i = 0; i < doc.Shapes.Count; i++)
            {
                VShape s = doc.Shapes[i];
                if (s.Area == null) continue;
                W.Rect b = s.Area.Bounds;
                if (b.IsEmpty) continue;
                if (s.Image == null && s.Rgb == 0xFFFFFF && b.Width * b.Height >= 0.9 * full.Width * full.Height) continue;
                b.Intersect(page);
                if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) continue;
                u.Union(b);
            }
            return u.IsEmpty ? page : u;
        }

        static double Scale(W.Rect content, ConvertOptions o)
        {
            if (o.WidthMm > 0 && content.Width > 0) return o.WidthMm / content.Width;
            return 1;
        }

        static ConvertResult ConvertCore(VectorDoc doc, ConvertOptions o)
        {
            W.Rect content = ContentRect(doc, o);
            double sc = Scale(content, o);
            double dpi = o.PrinterDpi > 0 ? o.PrinterDpi : 300;
            double pxPerMm = dpi / 25.4 * sc;
            int width = Math.Max(1, (int)Math.Ceiling(content.Width * pxPerMm - 1e-6));
            int height = Math.Max(1, (int)Math.Ceiling(content.Height * pxPerMm - 1e-6));
            if (Math.Max(width, height) > 32000)
                throw new InvalidDataException("Zu groß: " + Converter.SizeText(content.Width * sc, content.Height * sc) +
                    ". Bitte unter „Größe“ eine kleinere Breite in mm eintragen.");

            M.Matrix toPx = M.Matrix.Identity;
            toPx.Translate(-content.X, -content.Y);
            toPx.Scale(pxPerMm, pxPerMm);
            M.Geometry page = new M.RectangleGeometry(new W.Rect(0, 0, width, height));
            page.Freeze();

            // 1) shapes in output pixels, clipped to the page; the combine also cleans up self-overlaps
            int n = doc.Shapes.Count;
            M.Geometry[] clean = new M.Geometry[n];
            W.Rect[] bounds = new W.Rect[n];
            for (int i = 0; i < n; i++)
            {
                VShape s = doc.Shapes[i];
                if (s.Area == null) continue;
                M.Geometry g = s.Area.Clone();
                M.Matrix m = s.Area.Transform != null ? s.Area.Transform.Value : M.Matrix.Identity;
                g.Transform = new M.MatrixTransform(m * toPx);
                M.Geometry c = M.Geometry.Combine(g, page, M.GeometryCombineMode.Intersect, null, Tol, M.ToleranceType.Absolute);
                if (c.IsEmpty() || c.Bounds.IsEmpty) continue;
                if (s.Image != null)
                {
                    // pictures are rasterized on the pixel grid: snap a rectangular picture area to whole pixels so the
                    // exact vector edges around it meet the rasterized part without hairline gaps
                    W.Rect rb = c.Bounds;
                    double area = c.GetArea(Tol, M.ToleranceType.Absolute);
                    if (area >= rb.Width * rb.Height * 0.995)
                    {
                        double x0 = Math.Round(rb.Left), y0 = Math.Round(rb.Top), x1 = Math.Round(rb.Right), y1 = Math.Round(rb.Bottom);
                        if (x1 > x0 && y1 > y0) c = new M.RectangleGeometry(new W.Rect(x0, y0, x1 - x0, y1 - y0));
                    }
                }
                c.Freeze();
                clean[i] = c; bounds[i] = c.Bounds;
            }

            // 2) cut every shape by everything painted above it (top shape first)
            M.Geometry[] vis = new M.Geometry[n];
            for (int i = n - 1; i >= 0; i--)
            {
                if (clean[i] == null) continue;
                M.GeometryGroup above = null;
                for (int j = i + 1; j < n; j++)
                {
                    if (clean[j] == null || !bounds[j].IntersectsWith(bounds[i])) continue;
                    if (above == null) { above = new M.GeometryGroup(); above.FillRule = M.FillRule.Nonzero; }
                    above.Children.Add(clean[j]);
                }
                M.Geometry v = clean[i];
                if (above != null)
                {
                    v = M.Geometry.Combine(clean[i], above, M.GeometryCombineMode.Exclude, null, Tol, M.ToleranceType.Absolute);
                    if (v.IsEmpty() || v.Bounds.IsEmpty) continue;
                    v.Freeze();
                }
                vis[i] = v;
            }

            // 2b) pictures with transparent parts (e.g. a PNG logo with transparent background over a colored box):
            //     what lies under them must stay visible. The part of a lower shape under such a picture goes into the
            //     raster canvas (painted before the picture, which is then drawn over it with its transparency)
            //     instead of being cut away.
            bool[] seeThrough = new bool[n];
            bool anySee = false;
            for (int j = 0; j < n; j++)
                if (clean[j] != null && doc.Shapes[j].Image != null && HasTransparency(doc.Shapes[j].Image)) { seeThrough[j] = true; anySee = true; }
            M.Geometry[] under = new M.Geometry[n];
            if (anySee)
                for (int i = 0; i < n; i++)
                {
                    if (clean[i] == null || doc.Shapes[i].Image != null) continue;
                    M.GeometryGroup pics = null, others = null;
                    for (int j = i + 1; j < n; j++)
                    {
                        if (clean[j] == null || !bounds[j].IntersectsWith(bounds[i])) continue;
                        if (seeThrough[j]) { if (pics == null) { pics = new M.GeometryGroup(); pics.FillRule = M.FillRule.Nonzero; } pics.Children.Add(clean[j]); }
                        else { if (others == null) { others = new M.GeometryGroup(); others.FillRule = M.FillRule.Nonzero; } others.Children.Add(clean[j]); }
                    }
                    if (pics == null) continue;
                    M.Geometry u = M.Geometry.Combine(clean[i], pics, M.GeometryCombineMode.Intersect, null, Tol, M.ToleranceType.Absolute);
                    if (others != null && !u.IsEmpty()) u = M.Geometry.Combine(u, others, M.GeometryCombineMode.Exclude, null, Tol, M.ToleranceType.Absolute);
                    if (u.IsEmpty() || u.Bounds.IsEmpty) continue;
                    u.Freeze();
                    under[i] = u;
                }

            // 3) decide per shape: exact vector area in some color, or rasterized (pictures, tints that need dots)
            bool ribbons = o.Mode == ColorMode.Spot || o.Mode == ColorMode.SpotDither;
            int[] look = null, pure = null; string[] names = null;
            if (ribbons) Vectorizer.InkPalette(o, out look, out pure, out names);
            bool invert = o.Invert && !ribbons;
            int threshold = Math.Max(1, Math.Min(254, o.Threshold));

            Dictionary<int, List<List<int[]>>> layers = new Dictionary<int, List<List<int[]>>>();
            List<int> order = new List<int>();
            List<M.Geometry> rasterOwned = new List<M.Geometry>();   // areas where the rasterized result is used
            int vectorShapes = 0;
            for (int i = 0; i < n; i++)
            {
                if (under[i] != null) rasterOwned.Add(under[i]);   // under a see-through picture
                if (vis[i] == null) continue;
                VShape s = doc.Shapes[i];
                int outColor = -1;          // >= 0: exact vector area in this WMF color
                bool raster = s.Image != null;
                if (!raster)
                {
                    int c = invert ? (0xFFFFFF ^ s.Rgb) : s.Rgb;
                    switch (o.Mode)
                    {
                        case ColorMode.Spot:
                        {
                            int k = Vectorizer.SpotInkOf(c, look, pure, threshold);
                            if (k > 0) outColor = pure[k];
                            break;
                        }
                        case ColorMode.SpotDither:
                        {
                            int k;
                            if (Vectorizer.SolidRibbon(c, look, pure, o, out k)) { if (k > 0) outColor = pure[k]; }
                            else raster = true;
                            break;
                        }
                        case ColorMode.Grayscale:
                        {
                            int l = Vectorizer.LumaRgb(c);
                            outColor = (l << 16) | (l << 8) | l;
                            break;
                        }
                        case ColorMode.BlackWhite:
                            if (Vectorizer.LumaRgb(c) < threshold) outColor = 0x000000;
                            break;
                        case ColorMode.Dithered:
                        {
                            int cov = 255 - Vectorizer.LumaRgb(c);
                            if (cov >= 0.86 * 255) outColor = 0x000000;
                            else if (cov > 0.12 * 255) raster = true;
                            break;
                        }
                        default:
                            outColor = c;
                            break;
                    }
                }
                if (raster) { rasterOwned.Add(vis[i]); continue; }
                if (outColor < 0) continue;   // not printed (material / white paper), but it still cut the shapes below
                List<int[]> loops = Loops(vis[i]);
                if (loops.Count == 0) continue;
                List<List<int[]>> layer;
                if (!layers.TryGetValue(outColor, out layer)) { layer = new List<List<int[]>>(); layers[outColor] = layer; order.Add(outColor); }
                layer.Add(loops);
                vectorShapes++;
            }

            // 4) rasterized parts (pictures, tints that need dots, areas under see-through pictures): the WHOLE drawing is
            //    painted at printer resolution so the picture pipeline sees the real neighbours at the edges (no eroded
            //    seams), but only the raster-owned areas (mask) are used; everything else stays exact vector
            if (rasterOwned.Count > 0)
            {
                if ((double)width * height > Converter.MaxDots)
                    throw new InvalidDataException("Zu groß zum Rastern: " + Converter.SizeText(content.Width * sc, content.Height * sc) +
                        ". Bitte unter \u201EGröße\u201C eine Breite in mm eintragen (z. B. 50 mm).");
                Bitmap canvas = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                Bitmap mask = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                try
                {
                    using (Graphics gc = Graphics.FromImage(canvas))
                    using (Graphics gm = Graphics.FromImage(mask))
                    {
                        gc.Clear(Color.White); gm.Clear(Color.Black);
                        gc.SmoothingMode = SmoothingMode.None; gm.SmoothingMode = SmoothingMode.None;
                        // pixel centers at x+0.5: a pixel belongs to an area exactly when its centre lies inside (matches the
                        // exact vector edges, no half-pixel gaps)
                        gc.PixelOffsetMode = PixelOffsetMode.Half; gm.PixelOffsetMode = PixelOffsetMode.Half;
                        for (int i = 0; i < n; i++)
                        {
                            if (clean[i] == null) continue;
                            VShape s = doc.Shapes[i];
                            using (GraphicsPath path = ToGdiPath(clean[i]))
                            {
                                if (s.Image != null)
                                {
                                    gc.SetClip(path);
                                    W.Point p0 = toPx.Transform(s.ImageRect.TopLeft), p1 = toPx.Transform(s.ImageRect.BottomRight);
                                    gc.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    gc.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                    using (ImageAttributes ia = new ImageAttributes())
                                    {
                                        ia.SetWrapMode(WrapMode.TileFlipXY);
                                        gc.DrawImage(s.Image, new Rectangle((int)Math.Round(p0.X), (int)Math.Round(p0.Y),
                                            Math.Max(1, (int)Math.Round(p1.X - p0.X)), Math.Max(1, (int)Math.Round(p1.Y - p0.Y))),
                                            0, 0, s.Image.Width, s.Image.Height, GraphicsUnit.Pixel, ia);
                                    }
                                    gc.ResetClip();
                                    gc.PixelOffsetMode = PixelOffsetMode.Half;
                                }
                                else
                                {
                                    // original color; RasterPart inverts the whole canvas when "Invertieren" is on
                                    int c = s.Rgb;
                                    using (SolidBrush b = new SolidBrush(Color.FromArgb(255, (c >> 16) & 255, (c >> 8) & 255, c & 255)))
                                        gc.FillPath(b, path);
                                }
                            }
                        }
                        foreach (M.Geometry g in rasterOwned)
                            using (GraphicsPath p = ToGdiPath(g)) gm.FillPath(Brushes.White, p);
                    }
                    VectorImage rv = RasterPart(canvas, mask, o, invert);
                    if (rv != null)
                        for (int li = 1; li < rv.Colors.Length; li++)
                        {
                            if (rv.Layers[li] == null || rv.Layers[li].Count == 0) continue;
                            int c = rv.Colors[li];
                            List<List<int[]>> layer;
                            if (!layers.TryGetValue(c, out layer)) { layer = new List<List<int[]>>(); layers[c] = layer; order.Add(c); }
                            layer.AddRange(rv.Layers[li]);
                        }
                }
                finally { canvas.Dispose(); mask.Dispose(); }
            }

            // 5) write the WMF
            int background = ribbons ? o.Material : 0xFFFFFF;
            VectorImage v2 = new VectorImage();
            v2.Width = width; v2.Height = height; v2.NoBackground = true;
            v2.Colors = new int[order.Count + 1];
            v2.Layers = new List<List<int[]>>[order.Count + 1];
            v2.Colors[0] = background;
            v2.Layers[0] = new List<List<int[]>>();
            int points = 0, shapes = 0;
            for (int i = 0; i < order.Count; i++)
            {
                v2.Colors[i + 1] = order[i];
                v2.Layers[i + 1] = layers[order[i]];
                foreach (List<int[]> sh in v2.Layers[i + 1]) { shapes++; foreach (int[] l in sh) points += l.Length / 2; }
            }
            v2.ShapeCount = shapes; v2.PointCount = points;

            ConvertResult r2 = new ConvertResult();
            r2.Wmf = VectorWmf.Build(v2, dpi);
            r2.IsVector = true;
            r2.Shapes = shapes; r2.Points = points; r2.ColorCount = order.Count;
            r2.PixelWidth = width; r2.PixelHeight = height; r2.Dpi = dpi;
            r2.WidthMm = width * 25.4 / dpi; r2.HeightMm = height * 25.4 / dpi;
            r2.PreviewBackground = background;
            r2.SourceRect = new RectangleF((float)(content.X / doc.WidthMm), (float)(content.Y / doc.HeightMm),
                (float)(content.Width / doc.WidthMm), (float)(content.Height / doc.HeightMm));
            if (ribbons)
            {
                List<string> used = new List<string>();
                if (o.Separate) r2.Separations = new List<KeyValuePair<string, byte[]>>();
                for (int i = 0; i < order.Count; i++)
                {
                    int idx = Array.IndexOf(pure, order[i]);
                    string name = idx > 0 ? names[idx] : "farbe_" + order[i].ToString("X6");
                    Ink ink = Ink.Find(name);
                    string label = ink != null ? ink.Label : name;
                    used.Add(label);
                    r2.InkLabels.Add(label); r2.InkRgbs.Add(order[i]); r2.InkLooks.Add(ink != null ? ink.Look : order[i]);
                    if (r2.Separations != null)
                    {
                        VectorImage one = new VectorImage();
                        one.Width = width; one.Height = height; one.NoBackground = true;
                        one.Colors = new int[] { 0xFFFFFF, 0x000000 };
                        one.Layers = new List<List<int[]>>[] { new List<List<int[]>>(), layers[order[i]] };
                        r2.Separations.Add(new KeyValuePair<string, byte[]>(name, VectorWmf.Build(one, dpi)));
                    }
                }
                r2.InkSummary = used.Count > 0 ? string.Join(", ", used.ToArray()) : "(nichts zu drucken)";
            }
            return r2;
        }

        // Pictures / tints: run the canvas through the picture pipeline of the current mode; pixels outside the
        // mask become "not printed".
        static VectorImage RasterPart(Bitmap canvas, Bitmap mask, ConvertOptions o, bool invert)
        {
            int w = canvas.Width, h = canvas.Height, n = w * h;
            bool[] inside = ReadMask(mask);
            bool any = false;
            for (int i = 0; i < n; i++) if (inside[i]) { any = true; break; }
            if (!any) return null;
            if (invert) InvertBitmap(canvas);

            Vectorizer.Segmentation seg;
            switch (o.Mode)
            {
                case ColorMode.SpotDither:
                    seg = Vectorizer.RibbonDither(canvas, o); break;
                case ColorMode.Spot:
                    seg = Vectorizer.Segment(canvas, o); break;
                case ColorMode.Dithered:
                {
                    seg = DitherBlackWhite(canvas, o); break;
                }
                default:
                {
                    ConvertOptions vo = o.Clone(); vo.Vector = true;
                    seg = Vectorizer.Segment(canvas, vo);
                    break;
                }
            }

            // outside the visible picture area: not printed
            int paper = seg.PaperIndex;
            if (paper < 0)
            {
                int[] pal = new int[seg.Palette.Length + 1];
                Array.Copy(seg.Palette, pal, seg.Palette.Length);
                pal[pal.Length - 1] = 0xFFFFFF;
                paper = pal.Length - 1;
                seg.Palette = pal;
                if (seg.Names != null)
                {
                    string[] nm = new string[pal.Length];
                    Array.Copy(seg.Names, nm, seg.Names.Length);
                    nm[paper] = "material";
                    seg.Names = nm;
                }
                seg.PaperIndex = paper;
            }
            for (int i = 0; i < n; i++) if (!inside[i]) seg.Labels[i] = paper;
            seg.Count = new int[seg.Palette.Length];
            for (int i = 0; i < n; i++) seg.Count[seg.Labels[i]]++;
            // exact pixel outlines (no smoothing): the rasterized part then meets the exact vector edges around it
            // without hairline gaps, and nothing overlaps (overlaps of one color would cancel out in the WMF's
            // alternate fill). At printer resolution the pixel steps are not visible in print.
            return Vectorizer.KnockoutExact(seg);
        }

        // black & white dither of the canvas (mode "Schwarzweiß - gerastert"), dots at printer resolution
        static Vectorizer.Segmentation DitherBlackWhite(Bitmap canvas, ConvertOptions o)
        {
            int w = canvas.Width, h = canvas.Height, n = w * h;
            byte[] px = ReadRgb(canvas);
            float[] cov = new float[n];
            for (int i = 0; i < n; i++)
            {
                int l = (px[i * 3 + 2] * 299 + px[i * 3 + 1] * 587 + px[i * 3] * 114 + 500) / 1000;
                cov[i] = 255 - l;
            }
            int detail = Math.Max(1, Math.Min(5, o.Detail));
            bool[] hard = Dithering.Prepare(cov, w, h, detail);
            bool[] on = Dithering.Run(cov, null, hard, w, h, o.Dither, Math.Max(1, Math.Min(254, o.Threshold)) - 128, o.PrinterDpi, detail);
            Vectorizer.Segmentation s = new Vectorizer.Segmentation();
            s.Width = w; s.Height = h; s.Labels = new int[n];
            for (int i = 0; i < n; i++) s.Labels[i] = on[i] ? 1 : 0;
            s.Palette = new int[] { 0xFFFFFF, 0x000000 };
            s.PaperIndex = 0;
            return s;
        }

        // ---------- geometry -> polygons ----------

        // Loops (pixel units x Sub, closed) of a geometry; one entry per figure (outlines and holes, even-odd).
        static List<int[]> Loops(M.Geometry g)
        {
            List<int[]> loops = new List<int[]>();
            M.PathGeometry pg = g.GetFlattenedPathGeometry(Tol, M.ToleranceType.Absolute);
            foreach (M.PathFigure f in pg.Figures)
            {
                List<int> pts = new List<int>();
                Add(pts, f.StartPoint);
                foreach (M.PathSegment seg in f.Segments)
                {
                    M.PolyLineSegment pl = seg as M.PolyLineSegment;
                    if (pl != null) { foreach (W.Point p in pl.Points) Add(pts, p); continue; }
                    M.LineSegment ls = seg as M.LineSegment;
                    if (ls != null) { Add(pts, ls.Point); continue; }
                    M.PolyBezierSegment pb = seg as M.PolyBezierSegment;   // should not occur after flattening
                    if (pb != null) foreach (W.Point p in pb.Points) Add(pts, p);
                }
                if (pts.Count < 6) continue;
                if (pts[0] != pts[pts.Count - 2] || pts[1] != pts[pts.Count - 1]) { pts.Add(pts[0]); pts.Add(pts[1]); }
                if (pts.Count >= 8 && pts.Count / 2 <= 65535) loops.Add(pts.ToArray());
            }
            return loops;
        }

        static void Add(List<int> pts, W.Point p)
        {
            int x = (int)Math.Round(p.X * Vectorizer.Sub), y = (int)Math.Round(p.Y * Vectorizer.Sub);
            int c = pts.Count;
            if (c >= 2 && pts[c - 2] == x && pts[c - 1] == y) return;   // skip duplicates
            pts.Add(x); pts.Add(y);
        }

        // GDI+ path of a geometry (pixel units), for drawing pictures/tints into the canvas
        // The drawing as it looks in the file (for the "Original" view): the page, maxPx pixels on its longer side.
        public static Bitmap RenderOriginal(VectorDoc doc, int maxPx)
        {
            return Sta.Run(delegate
            {
                double wMm = Math.Max(0.01, doc.WidthMm), hMm = Math.Max(0.01, doc.HeightMm);
                double sc = maxPx / Math.Max(wMm, hMm);
                int w = Math.Max(1, (int)Math.Round(wMm * sc)), h = Math.Max(1, (int)Math.Round(hMm * sc));
                Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.White);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    M.ScaleTransform st = new M.ScaleTransform(sc, sc);
                    foreach (VShape s in doc.Shapes)
                    {
                        if (s.Area == null) continue;
                        M.Geometry geo = s.Area.Clone();
                        geo.Transform = st;
                        M.PathGeometry pg = geo.GetFlattenedPathGeometry(0.25, M.ToleranceType.Absolute);
                        using (GraphicsPath path = new GraphicsPath(pg.FillRule == M.FillRule.Nonzero ? FillMode.Winding : FillMode.Alternate))
                        {
                            foreach (M.PathFigure f in pg.Figures)
                            {
                                List<PointF> pts = new List<PointF>();
                                pts.Add(new PointF((float)f.StartPoint.X, (float)f.StartPoint.Y));
                                foreach (M.PathSegment seg in f.Segments)
                                {
                                    M.PolyLineSegment pl = seg as M.PolyLineSegment;
                                    if (pl != null) { foreach (W.Point q in pl.Points) pts.Add(new PointF((float)q.X, (float)q.Y)); continue; }
                                    M.LineSegment ls = seg as M.LineSegment;
                                    if (ls != null) pts.Add(new PointF((float)ls.Point.X, (float)ls.Point.Y));
                                }
                                if (pts.Count >= 3) path.AddPolygon(pts.ToArray());
                            }
                            if (s.Image != null)
                            {
                                g.SetClip(path);
                                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                                g.DrawImage(s.Image, new RectangleF((float)(s.ImageRect.X * sc), (float)(s.ImageRect.Y * sc),
                                    (float)(s.ImageRect.Width * sc), (float)(s.ImageRect.Height * sc)));
                                g.ResetClip();
                            }
                            else
                                using (SolidBrush br = new SolidBrush(Color.FromArgb(255, (s.Rgb >> 16) & 255, (s.Rgb >> 8) & 255, s.Rgb & 255)))
                                    g.FillPath(br, path);
                        }
                    }
                }
                return b;
            });
        }

        static GraphicsPath ToGdiPath(M.Geometry g)
        {
            GraphicsPath path = new GraphicsPath(FillMode.Alternate);
            M.PathGeometry pg = g.GetFlattenedPathGeometry(Tol, M.ToleranceType.Absolute);
            foreach (M.PathFigure f in pg.Figures)
            {
                List<PointF> pts = new List<PointF>();
                pts.Add(new PointF((float)f.StartPoint.X, (float)f.StartPoint.Y));
                foreach (M.PathSegment seg in f.Segments)
                {
                    M.PolyLineSegment pl = seg as M.PolyLineSegment;
                    if (pl != null) { foreach (W.Point p in pl.Points) pts.Add(new PointF((float)p.X, (float)p.Y)); continue; }
                    M.LineSegment ls = seg as M.LineSegment;
                    if (ls != null) pts.Add(new PointF((float)ls.Point.X, (float)ls.Point.Y));
                }
                if (pts.Count >= 3) path.AddPolygon(pts.ToArray());
            }
            return path;
        }

        // ---------- bitmaps ----------

        static bool[] Dilate(bool[] m, int w, int h)
        {
            bool[] r = (bool[])m.Clone();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (m[i]) continue;
                    if ((x > 0 && m[i - 1]) || (x < w - 1 && m[i + 1]) || (y > 0 && m[i - w]) || (y < h - 1 && m[i + w])) r[i] = true;
                }
            return r;
        }

        // true if the picture has (partly) transparent pixels
        static bool HasTransparency(Bitmap b)
        {
            if (!Image.IsAlphaPixelFormat(b.PixelFormat)) return false;
            BitmapData bd = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[b.Width * 4];
                for (int y = 0; y < b.Height; y++)
                {
                    Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), row, 0, row.Length);
                    for (int x = 3; x < row.Length; x += 4) if (row[x] < 250) return true;
                }
            }
            finally { b.UnlockBits(bd); }
            return false;
        }

        static bool[] ReadMask(Bitmap mask)
        {
            byte[] px = ReadRgb(mask);
            bool[] r = new bool[mask.Width * mask.Height];
            for (int i = 0; i < r.Length; i++) r[i] = px[i * 3] > 127;
            return r;
        }

        static void InvertBitmap(Bitmap b)
        {
            BitmapData bd = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                byte[] row = new byte[bd.Stride];
                for (int y = 0; y < b.Height; y++)
                {
                    IntPtr p = new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride);
                    Marshal.Copy(p, row, 0, bd.Stride);
                    for (int x = 0; x < b.Width * 3; x++) row[x] = (byte)(255 - row[x]);
                    Marshal.Copy(row, 0, p, bd.Stride);
                }
            }
            finally { b.UnlockBits(bd); }
        }

        static byte[] ReadRgb(Bitmap b)
        {
            int w = b.Width, h = b.Height;
            byte[] px = new byte[(long)w * h * 3];
            BitmapData bd = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), px, y * w * 3, w * 3);
            }
            finally { b.UnlockBits(bd); }
            return px;
        }
    }
}
