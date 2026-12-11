// WMF Converter - converts raster images (PNG, JPG, BMP, GIF, TIFF, ICO, WebP*, HEIC*)
// into Windows Metafiles (.wmf) in color, grayscale or black & white.
// Runs fully offline. No network access, no installer, no external libraries.
//
// Build with the C# compiler that ships with Windows (.NET Framework 4.x): see build.ps1.
// Note: that compiler only understands C# 5, so no string interpolation, ?. etc.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Version: change ONLY WmfConverter.Program.VersionText / VersionNumber (see DEPLOY-CHECKLISTE.md).
[assembly: System.Reflection.AssemblyTitle("WMF-Konverter")]
[assembly: System.Reflection.AssemblyProduct("WMF-Konverter")]
[assembly: System.Reflection.AssemblyCompany("Troll-IT")]
[assembly: System.Reflection.AssemblyCopyright("© 2026 Troll-IT")]
[assembly: System.Reflection.AssemblyInformationalVersion(WmfConverter.Program.VersionText)]
[assembly: System.Reflection.AssemblyVersion(WmfConverter.Program.VersionNumber)]
[assembly: System.Reflection.AssemblyFileVersion(WmfConverter.Program.VersionNumber)]
[assembly: System.Reflection.AssemblyDescription("Offline image to WMF converter (color / grayscale / black & white)")]

namespace WmfConverter
{
    public enum ColorMode { Color, Grayscale, BlackWhite, Dithered, Spot, SpotDither }

    public class ConvertOptions
    {
        public ColorMode Mode = ColorMode.Color;
        public int Threshold = 128;      // 1..254, used by BlackWhite and Dithered
        public bool Invert = false;
        public double Dpi = 0;           // > 0: force this DPI. 0: use the image's own DPI
        public double WidthMm = 0;       // > 0: set physical width in mm (overrides Dpi)
        public bool Vector = false;      // trace into filled shapes instead of embedding pixels
        public int Colors = 8;           // vector color/grayscale: number of colors (2..16)
        // Spot mode (printer ribbon colors, always vector):
        public List<Ink> Inks = new List<Ink>(new Ink[] {
            Ink.Find("schwarz"), Ink.Find("weiss"), Ink.Find("rot"), Ink.Find("gelb"), Ink.Find("blau"), Ink.Find("gruen") });
        public int Material = 0xFFFFFF;  // color of the label material: areas in this color are not printed
        public bool Separate = false;    // also write one WMF per ribbon color (SpotDither always does)
        public double PrinterDpi = 300;  // dithered modes: dots are made at this resolution (0 = keep image pixels)
        public DitherMethod Dither = DitherMethod.BlueNoise;
        public bool MixInks = true;      // SpotDither: in-between hues as a dot mix of the two neighbouring ribbons
        public int Detail = 3;           // 1 = coarse/smooth .. 5 = fine/raw (dithering cleanup, vector outline accuracy)
        public int WhitePoint = -1;      // picked color that becomes pure white (0xRRGGBB), -1 = none
        public int BlackPoint = -1;      // picked color that becomes pure black, -1 = none
        public int Contrast = 0;         // -50..+100 %
        public int Details = 0;          // 0..100: bring out fine details (local contrast at printer resolution)
        public bool AutoCrop = true;     // cut off empty borders (white, or the foil color in the ribbon modes)
        public RectangleF Crop = RectangleF.Empty;   // manual crop, as fractions (0..1) of the source; Empty = none

        public ConvertOptions Clone() { return (ConvertOptions)MemberwiseClone(); }
    }

    public sealed class LoadedImage : IDisposable
    {
        public Bitmap Bitmap;   // 24bpp RGB, already flattened onto white (null for vector drawings)
        public double Dpi;      // DPI stored in the source file (may be 0/unknown)
        public VectorDoc Vector; // vector input (SVG, EMF/WMF, PowerPoint/Word as EMF): used instead of Bitmap
        public void Dispose()
        {
            if (Bitmap != null) { Bitmap.Dispose(); Bitmap = null; }
            if (Vector != null)
            {
                foreach (VShape s in Vector.Shapes) if (s.Image != null) s.Image.Dispose();
                Vector = null;
            }
        }
    }

    public sealed class ConvertResult
    {
        public byte[] Wmf;
        public int PixelWidth, PixelHeight;
        public double Dpi;
        public double WidthMm, HeightMm;
        public bool IsVector;
        public int Shapes, Points, ColorCount;
        public List<KeyValuePair<string, byte[]>> Separations;   // ink name -> WMF (spot mode with Separate)
        public string InkSummary;                               // e.g. "Schwarz, Rot, Gelb"
        public List<int> InkRgbs = new List<int>();             // ribbons this print needs (colors)
        public List<string> InkLabels = new List<string>();     // ... and their German names
        public List<int> InkLooks = new List<int>();            // ... and how the real ribbons look (preview)
        public int PreviewBackground = 0xFFFFFF;                // material color for the preview
        public RectangleF SourceRect = new RectangleF(0, 0, 1, 1);   // part of the source used (fractions), after cropping
    }

    // ------------------------------------------------------------------------------------
    //  Core conversion
    // ------------------------------------------------------------------------------------
    public static class Converter
    {
        public static readonly string[] Extensions = {
            ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".dib", ".gif", ".tif", ".tiff", ".ico",
            ".webp", ".heic", ".heif", ".avif", ".jxr", ".wdp",
            ".svg", ".emf", ".wmf"   // vector drawings: kept as exact vector areas
        };

        // Vector drawings are read as shapes, not as pixels.
        public static bool IsVectorFile(string path) { return SvgReader.IsSvg(path) || EmfReader.IsMetafile(path); }

        public static bool IsSupported(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            ext = ext.ToLowerInvariant();
            foreach (string e in Extensions) if (e == ext) return true;
            return false;
        }

        // ---------- Loading ----------

        public static LoadedImage Load(string path)
        {
            if (SvgReader.IsSvg(path)) { LoadedImage lv = new LoadedImage(); lv.Vector = SvgReader.Load(path); return lv; }
            if (EmfReader.IsMetafile(path)) { LoadedImage lv = new LoadedImage(); lv.Vector = EmfReader.Load(path); return lv; }
            byte[] data = File.ReadAllBytes(path);
            try
            {
                return LoadWithGdiPlus(data);
            }
            catch (Exception)
            {
                // GDI+ can't read WebP / HEIC / AVIF etc. Windows Imaging Component (via WPF) can,
                // if the matching codec is installed on this PC.
                try { return LoadWithWic(data); }
                catch (Exception)
                {
                    throw new InvalidDataException(
                        "Bild kann nicht gelesen werden: Format nicht unterstuetzt oder Datei beschaedigt. " +
                        "(WebP/HEIC/AVIF brauchen die passende Windows-Bilderweiterung.)");
                }
            }
        }

        static LoadedImage LoadWithGdiPlus(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream(data))
            using (Image img = Image.FromStream(ms, true, true))
            {
                if (img is Metafile) throw new NotSupportedException("WMF/EMF-Dateien werden als Eingabe nicht angenommen.");
                // Without a stored DPI, GDI+ reports the screen DPI - treat that as "unknown" (-> 96 later).
                double dpi = (img.Flags & (int)ImageFlags.HasRealDpi) != 0 ? img.HorizontalResolution : 0;
                ApplyExifOrientation(img);
                int w = img.Width, h = img.Height;
                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                try
                {
                    bmp.SetResolution(96f, 96f);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);   // WMF has no transparency -> flatten onto white
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(img, new Rectangle(0, 0, w, h), 0, 0, w, h, GraphicsUnit.Pixel);
                    }
                }
                catch { bmp.Dispose(); throw; }
                LoadedImage li = new LoadedImage();
                li.Bitmap = bmp;
                li.Dpi = dpi;
                return li;
            }
        }

        static void ApplyExifOrientation(Image img)
        {
            const int OrientationId = 0x0112;
            if (Array.IndexOf(img.PropertyIdList, OrientationId) < 0) return;
            PropertyItem p = img.GetPropertyItem(OrientationId);
            if (p.Value == null || p.Value.Length < 2) return;
            int o = BitConverter.ToUInt16(p.Value, 0);
            RotateFlipType t;
            switch (o)
            {
                case 2: t = RotateFlipType.RotateNoneFlipX; break;
                case 3: t = RotateFlipType.Rotate180FlipNone; break;
                case 4: t = RotateFlipType.Rotate180FlipX; break;
                case 5: t = RotateFlipType.Rotate90FlipX; break;
                case 6: t = RotateFlipType.Rotate90FlipNone; break;
                case 7: t = RotateFlipType.Rotate270FlipX; break;
                case 8: t = RotateFlipType.Rotate270FlipNone; break;
                default: return;
            }
            img.RotateFlip(t);
        }

        static LoadedImage LoadWithWic(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream(data))
            {
                System.Windows.Media.Imaging.BitmapDecoder dec = System.Windows.Media.Imaging.BitmapDecoder.Create(
                    ms, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                System.Windows.Media.Imaging.BitmapFrame frame = dec.Frames[0];
                System.Windows.Media.Imaging.FormatConvertedBitmap conv = new System.Windows.Media.Imaging.FormatConvertedBitmap(
                    frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                int srcStride = w * 4;
                byte[] px = new byte[(long)srcStride * h];
                conv.CopyPixels(px, srcStride, 0);

                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                bmp.SetResolution(96f, 96f);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    byte[] row = new byte[bd.Stride];
                    for (int y = 0; y < h; y++)
                    {
                        int s = y * srcStride;
                        for (int x = 0; x < w; x++, s += 4)
                        {
                            int a = px[s + 3], ia = 255 - a;
                            row[x * 3 + 0] = (byte)((px[s + 0] * a + 255 * ia + 127) / 255);
                            row[x * 3 + 1] = (byte)((px[s + 1] * a + 255 * ia + 127) / 255);
                            row[x * 3 + 2] = (byte)((px[s + 2] * a + 255 * ia + 127) / 255);
                        }
                        Marshal.Copy(row, 0, new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), bd.Stride);
                    }
                }
                finally { bmp.UnlockBits(bd); }

                LoadedImage li = new LoadedImage();
                li.Bitmap = bmp;
                li.Dpi = frame.DpiX;
                return li;
            }
        }

        // ---------- Conversion ----------

        public static double EffectiveDpi(LoadedImage img, ConvertOptions o)
        {
            if (o.WidthMm > 0) return img.Bitmap.Width * 25.4 / o.WidthMm;
            if (o.Dpi > 0) return o.Dpi;
            if (img.Dpi >= 1 && !double.IsNaN(img.Dpi) && !double.IsInfinity(img.Dpi)) return img.Dpi;
            return 96;
        }

        // Labels are small: anything larger than this on one side is almost always a wrong size setting
        // (e.g. "Originalgröße" of a web picture stored at 72 dpi = poster size). The user is asked first.
        public const double LargeMm = 300;
        // Dot patterns are made at printer resolution: above this many printer dots the WMF gets hundreds of MB,
        // takes minutes and can exhaust memory. Refused with a clear message.
        public const double MaxDots = 40e6;

        public static void PrintSize(LoadedImage img, ConvertOptions o, out double wMm, out double hMm)
        {
            if (img.Vector != null) { VectorCompose.PrintSize(img.Vector, o, out wMm, out hMm); return; }
            Rectangle r = CropRect(img.Bitmap, o);
            double dpi = o.WidthMm > 0 ? r.Width * 25.4 / o.WidthMm : EffectiveDpi(img, o);
            wMm = r.Width * 25.4 / dpi;
            hMm = r.Height * 25.4 / dpi;
        }

        // Part of the picture that is used: the manual crop (if any), then trimmed to the printed content.
        // "Printed" = differs from white (and, in the ribbon modes, from the foil color) by more than a small
        // tolerance (JPEG noise); rows/columns with fewer than 2 such pixels count as empty (single specks of dust).
        public static Rectangle CropRect(Bitmap b, ConvertOptions o)
        {
            int w = b.Width, h = b.Height;
            Rectangle r = new Rectangle(0, 0, w, h);
            if (!o.Crop.IsEmpty)
            {
                int x0 = Clamp((int)Math.Floor(o.Crop.Left * w), 0, w - 1), y0 = Clamp((int)Math.Floor(o.Crop.Top * h), 0, h - 1);
                int x1 = Clamp((int)Math.Ceiling(o.Crop.Right * w), x0 + 1, w), y1 = Clamp((int)Math.Ceiling(o.Crop.Bottom * h), y0 + 1, h);
                r = Rectangle.FromLTRB(x0, y0, x1, y1);
            }
            if (!o.AutoCrop) return r;
            bool ribbons = o.Mode == ColorMode.Spot || o.Mode == ColorMode.SpotDither;
            int[] bg = ribbons && o.Material != 0xFFFFFF ? new int[] { 0xFFFFFF, o.Material } : new int[] { 0xFFFFFF };
            if (o.Invert && !ribbons) bg = new int[] { 0x000000 };   // inverted: black prints as white paper
            byte[][] lut = Tone.Active(o) ? Tone.Luts(o) : null;   // what counts as white after the adjustments
            int[] rowCount = new int[r.Height], colCount = new int[r.Width];
            BitmapData bd = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                byte[] row = new byte[r.Width * 3];
                for (int y = 0; y < r.Height; y++)
                {
                    Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), row, 0, row.Length);
                    for (int x = 0; x < r.Width; x++)
                    {
                        int bl = row[x * 3], g = row[x * 3 + 1], rd = row[x * 3 + 2];
                        if (lut != null) { rd = lut[0][rd]; g = lut[1][g]; bl = lut[2][bl]; }
                        bool background = false;
                        foreach (int c in bg)
                            if (Math.Abs(rd - ((c >> 16) & 255)) <= 24 && Math.Abs(g - ((c >> 8) & 255)) <= 24 && Math.Abs(bl - (c & 255)) <= 24) { background = true; break; }
                        if (!background) { rowCount[y]++; colCount[x]++; }
                    }
                }
            }
            finally { b.UnlockBits(bd); }
            int top = 0, bottom = r.Height - 1, left = 0, right = r.Width - 1;
            while (top <= bottom && rowCount[top] < 2) top++;
            while (bottom >= top && rowCount[bottom] < 2) bottom--;
            while (left <= right && colCount[left] < 2) left++;
            while (right >= left && colCount[right] < 2) right--;
            if (top > bottom || left > right) return r;   // nothing printed: keep the whole area
            return new Rectangle(r.X + left, r.Y + top, right - left + 1, bottom - top + 1);
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        public static string SizeText(double wMm, double hMm)
        {
            return string.Format("{0:0} x {1:0} mm", wMm, hMm);
        }

        public static ConvertResult Convert(LoadedImage img, ConvertOptions o)
        {
            if (img.Vector != null)
            {
                if (!Tone.Active(o) && o.Details <= 0) return VectorCompose.Convert(img.Vector, o);   // exact vector areas
                VectorDoc adjusted = Tone.Apply(img.Vector, o);
                try { return VectorCompose.Convert(adjusted, o); }
                finally { Tone.Free(adjusted); }
            }
            Rectangle cr = CropRect(img.Bitmap, o);
            bool whole = cr.X == 0 && cr.Y == 0 && cr.Width == img.Bitmap.Width && cr.Height == img.Bitmap.Height;
            if (whole && !Tone.Active(o)) return ConvertPicture(img, o);
            using (LoadedImage part = new LoadedImage())
            {
                part.Bitmap = img.Bitmap.Clone(cr, PixelFormat.Format24bppRgb);
                if (Tone.Active(o)) Tone.ApplyInPlace(part.Bitmap, Tone.Luts(o));   // white/black point, contrast
                part.Dpi = img.Dpi;
                ConvertResult r = ConvertPicture(part, o);
                if (!whole)
                    r.SourceRect = new RectangleF((float)cr.X / img.Bitmap.Width, (float)cr.Y / img.Bitmap.Height,
                        (float)cr.Width / img.Bitmap.Width, (float)cr.Height / img.Bitmap.Height);
                return r;
            }
        }

        static ConvertResult ConvertPicture(LoadedImage img, ConvertOptions o)
        {
            int w = img.Bitmap.Width, h = img.Bitmap.Height;
            double dpi = EffectiveDpi(img, o);
            if ((o.Mode == ColorMode.Dithered || o.Mode == ColorMode.SpotDither) && o.PrinterDpi > 0)
            {
                double dots = (w * o.PrinterDpi / dpi) * (h * o.PrinterDpi / dpi);
                if (dots > MaxDots)
                    throw new InvalidDataException("Zu groß zum Rastern: " + SizeText(w * 25.4 / dpi, h * 25.4 / dpi) +
                        ". Bitte unter \u201EGröße\u201C eine Breite in mm eintragen (z. B. 50 mm).");
            }
            // Dot patterns must be made at the printer's own resolution: if the printer had to shrink them they
            // would smear. So dithered modes resample the image to exactly PrinterDpi at the final print size.
            // Also: WMF coordinates are signed 16-bit, so never exceed 32000 px (keeps the physical size).
            Bitmap src = img.Bitmap;
            bool scaled = false;
            const int MaxPx = 32000;
            double f = 1;
            bool dithered = o.Mode == ColorMode.Dithered || o.Mode == ColorMode.SpotDither;
            if (dithered && o.PrinterDpi > 0) f = o.PrinterDpi / dpi;
            if (Math.Max(w, h) * f > MaxPx) f = (double)MaxPx / Math.Max(w, h);
            int tw = Math.Max(1, (int)Math.Round(w * f)), th = Math.Max(1, (int)Math.Round(h * f));
            if (tw != w || th != h)
            {
                int nw = tw, nh = th;
                src = new Bitmap(nw, nh, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(src))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(img.Bitmap, new Rectangle(0, 0, nw, nh), 0, 0, w, h, GraphicsUnit.Pixel, ia);
                    }
                }
                dpi = dpi * nw / w;
                w = nw; h = nh;
                scaled = true;
            }
            if (o.Details > 0)
            {
                // local contrast at the size the dots are made, so thin lines stay visible in the dot pattern
                if (!scaled) { src = src.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format24bppRgb); scaled = true; }
                int radius = dithered ? 2 : Math.Max(1, (int)Math.Round(2 * dpi / Math.Max(1, o.PrinterDpi)));
                Tone.Sharpen(src, radius, o.Details);
            }
            ConvertResult r = new ConvertResult();
            if (o.Mode == ColorMode.SpotDither)
            {
                Vectorizer.Segmentation seg;
                try { seg = Vectorizer.RibbonDither(src, o); }
                finally { if (scaled) src.Dispose(); }
                // Combined file: the dots as vector squares in the record layout Lighthouse separates by color.
                VectorImage dots = Vectorizer.KnockoutExact(seg);
                r.Wmf = VectorWmf.Build(dots, dpi);
                r.IsVector = true;
                r.Shapes = dots.ShapeCount;
                r.Points = dots.PointCount;
                r.PreviewBackground = o.Material;
                List<string> used = new List<string>();
                // per-ribbon dot files only when asked for ("Zusaetzlich je Druckfarbe eine WMF")
                r.Separations = o.Separate ? new List<KeyValuePair<string, byte[]>>() : null;
                for (int c = 1; c < seg.Palette.Length; c++)
                {
                    if (seg.Count[c] == 0) continue;
                    Ink ink = Ink.Find(seg.Names[c]);
                    used.Add(ink != null ? ink.Label : seg.Names[c]);
                    r.InkLabels.Add(used[used.Count - 1]); r.InkRgbs.Add(seg.Palette[c]); r.InkLooks.Add(ink != null ? ink.Look : seg.Palette[c]);
                    if (r.Separations != null)
                        r.Separations.Add(new KeyValuePair<string, byte[]>(seg.Names[c], BuildWmf(BuildMaskDib(seg, c, dpi), w, h, dpi, 1)));
                }
                r.InkSummary = used.Count > 0 ? string.Join(", ", used.ToArray()) : "(nichts zu drucken)";
                r.ColorCount = seg.Palette.Length;
                r.PixelWidth = w; r.PixelHeight = h; r.Dpi = dpi;
                r.WidthMm = w * 25.4 / dpi; r.HeightMm = h * 25.4 / dpi;
                return r;
            }
            if (o.Vector || o.Mode == ColorMode.Spot)
            {
                Vectorizer.Segmentation seg;
                try { seg = Vectorizer.Segment(src, o); }
                finally { if (scaled) src.Dispose(); }
                bool spot = o.Mode == ColorMode.Spot;
                VectorImage v = spot ? Vectorizer.Knockout(seg) : Vectorizer.Stacked(seg, o.Invert);
                r.Wmf = VectorWmf.Build(v, dpi);
                r.PreviewBackground = spot ? o.Material : 0xFFFFFF;
                if (seg.Names != null)
                {
                    List<string> used = new List<string>();
                    for (int c = 0; c < seg.Palette.Length; c++)
                        if (seg.Count[c] > 0 && c != seg.PaperIndex)
                        {
                            Ink ink = Ink.Find(seg.Names[c]);
                            used.Add(ink != null ? ink.Label : seg.Names[c]);
                            r.InkLabels.Add(used[used.Count - 1]); r.InkRgbs.Add(seg.Palette[c]); r.InkLooks.Add(ink != null ? ink.Look : seg.Palette[c]);
                        }
                    r.InkSummary = used.Count > 0 ? string.Join(", ", used.ToArray()) : "(nichts zu drucken)";
                    if (o.Separate)
                    {
                        r.Separations = new List<KeyValuePair<string, byte[]>>();
                        for (int c = 0; c < seg.Palette.Length; c++)
                            if (seg.Count[c] > 0 && c != seg.PaperIndex)
                                r.Separations.Add(new KeyValuePair<string, byte[]>(seg.Names[c], VectorWmf.Build(Vectorizer.Single(seg, c), dpi)));
                    }
                }
                r.IsVector = true;
                r.Shapes = v.ShapeCount;
                r.Points = v.PointCount;
                r.ColorCount = v.Colors.Length;
                r.PixelWidth = w; r.PixelHeight = h; r.Dpi = dpi;
                r.WidthMm = w * 25.4 / dpi; r.HeightMm = h * 25.4 / dpi;
                return r;
            }
            byte[] dib;
            try { dib = BuildDib(src, o, dpi); }
            finally { if (scaled) src.Dispose(); }
            // Stretch mode used when the label/office program scales the picture.
            // Without it Windows defaults to BLACKONWHITE, which turns dithered images almost black when shrunk.
            int stretchMode = o.Mode == ColorMode.BlackWhite ? 1 /* BLACKONWHITE: keeps thin black lines */ : 3 /* COLORONCOLOR */;
            r.Wmf = BuildWmf(dib, w, h, dpi, stretchMode);
            r.PixelWidth = w;
            r.PixelHeight = h;
            r.Dpi = dpi;
            r.WidthMm = w * 25.4 / dpi;
            r.HeightMm = h * 25.4 / dpi;
            return r;
        }

        static int Luma(int r, int g, int b) { return (r * 299 + g * 587 + b * 114 + 500) / 1000; }

        static byte[] DibHeader(int w, int h, int bpp, int palCount, int stride, double dpi)
        {
            byte[] dib = new byte[40 + palCount * 4 + (long)stride * h];
            int ppm = (int)Math.Round(dpi / 0.0254);
            PutI32(dib, 0, 40); PutI32(dib, 4, w); PutI32(dib, 8, h);
            PutU16(dib, 12, 1); PutU16(dib, 14, bpp);
            PutI32(dib, 16, 0); PutI32(dib, 20, stride * h);
            PutI32(dib, 24, ppm); PutI32(dib, 28, ppm);
            PutI32(dib, 32, palCount); PutI32(dib, 36, 0);
            return dib;
        }

        // 8-bit DIB whose palette is the ribbon colors (index 0 = material): the combined dithered picture.
        static byte[] BuildIndexedDib(Vectorizer.Segmentation s, double dpi)
        {
            int w = s.Width, h = s.Height, pc = s.Palette.Length;
            int stride = ((w * 8 + 31) / 32) * 4;
            byte[] dib = DibHeader(w, h, 8, pc, stride, dpi);
            for (int i = 0; i < pc; i++)
            {
                int c = s.Palette[i], p = 40 + i * 4;
                dib[p] = (byte)(c & 255); dib[p + 1] = (byte)((c >> 8) & 255); dib[p + 2] = (byte)((c >> 16) & 255);
            }
            int off = 40 + pc * 4;
            for (int y = 0; y < h; y++)
            {
                int d = off + (h - 1 - y) * stride;
                for (int x = 0; x < w; x++) dib[d + x] = (byte)s.Labels[y * w + x];
            }
            return dib;
        }

        // 1-bit DIB for one ribbon: black = print this ribbon here, white = nothing.
        static byte[] BuildMaskDib(Vectorizer.Segmentation s, int label, double dpi)
        {
            int w = s.Width, h = s.Height;
            int stride = ((w + 31) / 32) * 4;
            byte[] dib = DibHeader(w, h, 1, 2, stride, dpi);
            dib[44] = dib[45] = dib[46] = 255;   // index 1 = white
            int off = 48;
            for (int y = 0; y < h; y++)
            {
                int d = off + (h - 1 - y) * stride;
                for (int x = 0; x < w; x++)
                    if (s.Labels[y * w + x] != label) dib[d + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            }
            return dib;
        }

        // Builds a packed DIB (BITMAPINFOHEADER + palette + bottom-up pixel rows).
        static byte[] BuildDib(Bitmap bmp, ConvertOptions o, double dpi)
        {
            int w = bmp.Width, h = bmp.Height;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            int srcStride = bd.Stride;
            byte[] src = new byte[(long)srcStride * h];
            Marshal.Copy(bd.Scan0, src, 0, src.Length);
            bmp.UnlockBits(bd);

            int bpp, palCount;
            switch (o.Mode)
            {
                case ColorMode.Grayscale: bpp = 8; palCount = 256; break;
                case ColorMode.BlackWhite:
                case ColorMode.Dithered: bpp = 1; palCount = 2; break;
                default: bpp = 24; palCount = 0; break;
            }
            int dstStride = ((w * bpp + 31) / 32) * 4;
            int headerLen = 40 + palCount * 4;
            long total = headerLen + (long)dstStride * h;
            if (total > int.MaxValue - 1024) throw new InvalidDataException("Bild ist zu gross fuer eine WMF-Datei.");
            byte[] dib = new byte[total];

            int ppm = (int)Math.Round(dpi / 0.0254);
            PutI32(dib, 0, 40);
            PutI32(dib, 4, w);
            PutI32(dib, 8, h);              // positive = bottom-up rows
            PutU16(dib, 12, 1);             // planes
            PutU16(dib, 14, bpp);
            PutI32(dib, 16, 0);             // BI_RGB (uncompressed)
            PutI32(dib, 20, dstStride * h);
            PutI32(dib, 24, ppm);
            PutI32(dib, 28, ppm);
            PutI32(dib, 32, palCount);
            PutI32(dib, 36, 0);

            if (palCount == 256)
            {
                for (int i = 0; i < 256; i++)
                {
                    int p = 40 + i * 4;
                    dib[p] = dib[p + 1] = dib[p + 2] = (byte)i;
                }
            }
            else if (palCount == 2)
            {
                // index 0 = black, index 1 = white
                dib[44] = dib[45] = dib[46] = 255;
            }

            bool inv = o.Invert;
            int thr = Math.Max(1, Math.Min(254, o.Threshold));

            if (o.Mode == ColorMode.Color)
            {
                for (int y = 0; y < h; y++)
                {
                    int s = y * srcStride;
                    int d = headerLen + (h - 1 - y) * dstStride;
                    if (inv) { for (int i = 0; i < w * 3; i++) dib[d + i] = (byte)(255 - src[s + i]); }
                    else Buffer.BlockCopy(src, s, dib, d, w * 3);
                }
            }
            else if (o.Mode == ColorMode.Grayscale)
            {
                for (int y = 0; y < h; y++)
                {
                    int s = y * srcStride;
                    int d = headerLen + (h - 1 - y) * dstStride;
                    for (int x = 0; x < w; x++, s += 3)
                    {
                        int l = Luma(src[s + 2], src[s + 1], src[s]);
                        dib[d + x] = (byte)(inv ? 255 - l : l);
                    }
                }
            }
            else if (o.Mode == ColorMode.BlackWhite)
            {
                for (int y = 0; y < h; y++)
                {
                    int s = y * srcStride;
                    int d = headerLen + (h - 1 - y) * dstStride;
                    for (int x = 0; x < w; x++, s += 3)
                    {
                        bool white = Luma(src[s + 2], src[s + 1], src[s]) >= thr;
                        if (white != inv) dib[d + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
            else // dithered black & white (method chosen by the user)
            {
                float[] cov = new float[w * h];   // black coverage
                for (int y = 0; y < h; y++)
                {
                    int s = y * srcStride;
                    for (int x = 0; x < w; x++, s += 3) cov[y * w + x] = 255 - Luma(src[s + 2], src[s + 1], src[s]);
                }
                bool[] hard = Dithering.Prepare(cov, w, h, o.Detail);
                bool[] black = Dithering.Run(cov, null, hard, w, h, o.Dither, thr - 128, o.PrinterDpi, o.Detail);
                for (int y = 0; y < h; y++)
                {
                    int d = headerLen + (h - 1 - y) * dstStride;
                    for (int x = 0; x < w; x++)
                        if (!black[y * w + x] != inv) dib[d + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
            return dib;
        }

        // Wraps a DIB into a placeable ("Aldus") WMF:
        //   placeable header | META_HEADER | SETMAPMODE | SETWINDOWORG | SETWINDOWEXT | SETSTRETCHBLTMODE | STRETCHDIB | EOF
        // Logical units = image pixels (max 32000); the placeable header's "units per inch" carries the physical size.
        static byte[] BuildWmf(byte[] dib, int pxW, int pxH, double dpi, int stretchMode)
        {
            if (pxW > 32767 || pxH > 32767) throw new ArgumentException("Image too large for WMF coordinates.");
            int logW = pxW, logH = pxH;
            int inch = (int)Math.Round(dpi);
            if (inch < 1) inch = 1;
            if (inch > 32767) inch = 32767;

            const int StretchDibFixed = 28; // 6 record header + 4 rop + 2 usage + 8 * 2 coordinates
            long stretchBytes = StretchDibFixed + (long)dib.Length;
            if ((stretchBytes & 1) != 0) throw new InvalidOperationException("DIB length must be even.");
            long stretchWords = stretchBytes / 2;
            const int fixedRecordBytes = 8 + 10 + 10 + 10 + 6;   // SETMAPMODE + SETWINDOWORG + SETWINDOWEXT + SETSTRETCHBLTMODE + EOF
            long fileWords = (18 + fixedRecordBytes + stretchBytes) / 2;

            MemoryStream ms = new MemoryStream((int)(22 + 18 + fixedRecordBytes + stretchBytes));
            BinaryWriter bw = new BinaryWriter(ms);

            // --- Placeable header (22 bytes) ---
            byte[] ph = new byte[22];
            PutI32(ph, 0, unchecked((int)0x9AC6CDD7));
            PutU16(ph, 4, 0);       // hWmf
            PutU16(ph, 6, 0);       // left
            PutU16(ph, 8, 0);       // top
            PutU16(ph, 10, logW);   // right
            PutU16(ph, 12, logH);   // bottom
            PutU16(ph, 14, inch);   // logical units per inch
            PutI32(ph, 16, 0);      // reserved
            int checksum = 0;
            for (int i = 0; i < 20; i += 2) checksum ^= ph[i] | (ph[i + 1] << 8);
            PutU16(ph, 20, checksum);
            bw.Write(ph);

            // --- META_HEADER (18 bytes) ---
            bw.Write((ushort)1);            // MEMORYMETAFILE
            bw.Write((ushort)9);            // header size in words
            bw.Write((ushort)0x0300);       // version
            bw.Write((uint)fileWords);      // file size in words
            bw.Write((ushort)0);            // number of objects
            bw.Write((uint)stretchWords);   // largest record in words
            bw.Write((ushort)0);            // unused

            // META_SETMAPMODE (MM_ANISOTROPIC)
            bw.Write((uint)4); bw.Write((ushort)0x0103); bw.Write((short)8);
            // META_SETWINDOWORG (y, x)
            bw.Write((uint)5); bw.Write((ushort)0x020B); bw.Write((short)0); bw.Write((short)0);
            // META_SETWINDOWEXT (height, width)
            bw.Write((uint)5); bw.Write((ushort)0x020C); bw.Write((short)logH); bw.Write((short)logW);
            // META_SETSTRETCHBLTMODE (mode, reserved)
            bw.Write((uint)5); bw.Write((ushort)0x0107); bw.Write((ushort)stretchMode); bw.Write((ushort)0);

            // META_STRETCHDIB
            bw.Write((uint)stretchWords);
            bw.Write((ushort)0x0F43);
            bw.Write((uint)0x00CC0020);     // SRCCOPY
            bw.Write((ushort)0);            // DIB_RGB_COLORS
            bw.Write((short)pxH);           // source height
            bw.Write((short)pxW);           // source width
            bw.Write((short)0);             // ySrc
            bw.Write((short)0);             // xSrc
            bw.Write((short)logH);          // dest height
            bw.Write((short)logW);          // dest width
            bw.Write((short)0);             // yDst
            bw.Write((short)0);             // xDst
            bw.Write(dib);

            // META_EOF
            bw.Write((uint)3); bw.Write((ushort)0);

            bw.Flush();
            return ms.ToArray();
        }

        [DllImport("gdi32.dll")] static extern IntPtr SetMetaFileBitsEx(uint size, byte[] data);
        [DllImport("gdi32.dll")] static extern bool PlayMetaFile(IntPtr hdc, IntPtr hmf);
        [DllImport("gdi32.dll")] static extern bool DeleteMetaFile(IntPtr hmf);
        [DllImport("gdi32.dll")] static extern int SetMapMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] static extern bool SetViewportExtEx(IntPtr hdc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] static extern bool SetViewportOrgEx(IntPtr hdc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr old);

        // Renders WMF bytes into a bitmap that fits in maxW x maxH (used for the preview).
        // Plays the file through native Windows GDI - the same engine most label/office software uses -
        // so the preview shows what the file really contains. (GDI+'s own WMF playback blurs fine detail.)
        // Copy of the WMF in which every brush color of a ribbon is replaced by how the real ribbon looks
        // (the file itself keeps the pure colors Lighthouse separates by). Only used for the preview.
        public static byte[] WithRealColors(ConvertResult r)
        {
            Dictionary<int, int> map = new Dictionary<int, int>();
            for (int i = 0; i < r.InkRgbs.Count && i < r.InkLooks.Count; i++)
                if (r.InkRgbs[i] != r.InkLooks[i]) map[ColorRef(r.InkRgbs[i])] = ColorRef(r.InkLooks[i]);
            if (map.Count == 0 || r.Wmf == null) return r.Wmf;
            byte[] w = (byte[])r.Wmf.Clone();
            int pos = 22 + 18;   // placeable header + META_HEADER
            while (pos + 6 <= w.Length)
            {
                long size = BitConverter.ToUInt32(w, pos);
                int fn = BitConverter.ToUInt16(w, pos + 4);
                if (fn == 0x02FC && pos + 12 <= w.Length)   // META_CREATEBRUSHINDIRECT: style, COLORREF, hatch
                {
                    int c = BitConverter.ToInt32(w, pos + 8), to;
                    if (map.TryGetValue(c, out to)) Array.Copy(BitConverter.GetBytes(to), 0, w, pos + 8, 4);
                }
                if (size < 3) break;
                pos += (int)(size * 2);
            }
            return w;
        }

        static int ColorRef(int rgb) { return ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF); }

        public static Bitmap RenderPreview(byte[] wmf, int pxW, int pxH, int maxW, int maxH)
        {
            return RenderPreview(wmf, pxW, pxH, maxW, maxH, 0xFFFFFF);
        }

        // Draws part of the WMF for the zoomed preview: the whole picture is fullW x fullH screen pixels, of which the
        // window (ox, oy, w, h) is drawn. Only the visible part is allocated, so deep zoom needs no huge bitmap.
        public static Bitmap RenderView(byte[] wmf, int fullW, int fullH, int ox, int oy, int w, int h, int background, bool smooth)
        {
            return RenderView(wmf, fullW, fullH, ox, oy, w, h, background, smooth, 0);
        }

        // dotsW = the picture's width in printer dots. When shown smaller than one screen pixel per dot, GDI would
        // drop or merge single dots (coarse blocks, moire); then it is drawn at about one pixel per dot first and
        // shrunk smoothly, which shows the true color impression of the dot pattern.
        public static Bitmap RenderView(byte[] wmf, int fullW, int fullH, int ox, int oy, int w, int h, int background, bool smooth, int dotsW)
        {
            if (dotsW > fullW && fullW > 0)
            {
                double k = Math.Min((double)dotsW / fullW, 8);
                double area = (double)w * h * k * k;
                if (area > 16e6) k = Math.Sqrt(16e6 / ((double)w * h));
                if (k > 1.2)
                {
                    int bw = (int)Math.Ceiling(w * k), bh = (int)Math.Ceiling(h * k);
                    using (Bitmap big = RenderView(wmf, (int)Math.Round(fullW * k), (int)Math.Round(fullH * k), (int)Math.Round(ox * k), (int)Math.Round(oy * k), bw, bh, background, false, 0))
                    {
                        Bitmap small = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format24bppRgb);
                        using (Graphics g = Graphics.FromImage(small))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(big, new Rectangle(0, 0, w, h), 0, 0, bw, bh, GraphicsUnit.Pixel);
                        }
                        return small;
                    }
                }
            }
            const int placeable = 22;
            byte[] body = new byte[wmf.Length - placeable];
            Buffer.BlockCopy(wmf, placeable, body, 0, body.Length);
            IntPtr hmf = SetMetaFileBitsEx((uint)body.Length, body);
            if (hmf == IntPtr.Zero) throw new InvalidDataException("Windows konnte die erzeugte WMF nicht lesen.");
            Bitmap bmp = new Bitmap(Math.Max(1, w), Math.Max(1, h), PixelFormat.Format24bppRgb);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(255, (background >> 16) & 255, (background >> 8) & 255, background & 255));
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        if (smooth) { SetStretchBltMode(hdc, 4 /* HALFTONE */); SetBrushOrgEx(hdc, 0, 0, IntPtr.Zero); }
                        else SetStretchBltMode(hdc, 3 /* COLORONCOLOR */);
                        SetMapMode(hdc, 8 /* MM_ANISOTROPIC */);
                        SetViewportOrgEx(hdc, -ox, -oy, IntPtr.Zero);
                        SetViewportExtEx(hdc, Math.Max(1, fullW), Math.Max(1, fullH), IntPtr.Zero);
                        if (!PlayMetaFile(hdc, hmf)) throw new InvalidDataException("Windows konnte die erzeugte WMF nicht zeichnen.");
                    }
                    finally { g.ReleaseHdc(hdc); }
                }
            }
            catch { bmp.Dispose(); throw; }
            finally { DeleteMetaFile(hmf); }
            return bmp;
        }

        public static Bitmap RenderPreview(byte[] wmf, int pxW, int pxH, int maxW, int maxH, int background)
        {
            double scale = Math.Min((double)maxW / pxW, (double)maxH / pxH);
            if (scale > 1) scale = Math.Max(1, Math.Floor(scale)); // integer zoom for small images
            int w = Math.Max(1, (int)Math.Round(pxW * scale));
            int h = Math.Max(1, (int)Math.Round(pxH * scale));

            const int placeable = 22;
            byte[] body = new byte[wmf.Length - placeable];
            Buffer.BlockCopy(wmf, placeable, body, 0, body.Length);
            IntPtr hmf = SetMetaFileBitsEx((uint)body.Length, body);
            if (hmf == IntPtr.Zero) throw new InvalidDataException("Windows konnte die erzeugte WMF nicht lesen.");

            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.FromArgb(255, (background >> 16) & 255, (background >> 8) & 255, background & 255));
                    IntPtr hdc = g.GetHdc();
                    try
                    {
                        if (scale < 1) { SetStretchBltMode(hdc, 4 /* HALFTONE */); SetBrushOrgEx(hdc, 0, 0, IntPtr.Zero); }
                        else SetStretchBltMode(hdc, 3 /* COLORONCOLOR */);
                        SetMapMode(hdc, 8 /* MM_ANISOTROPIC */);
                        SetViewportExtEx(hdc, w, h, IntPtr.Zero);
                        if (!PlayMetaFile(hdc, hmf)) throw new InvalidDataException("Windows konnte die erzeugte WMF nicht zeichnen.");
                    }
                    finally { g.ReleaseHdc(hdc); }
                }
            }
            catch { bmp.Dispose(); throw; }
            finally { DeleteMetaFile(hmf); }
            return bmp;
        }

        static void PutU16(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        static void PutI32(byte[] b, int o, int v)
        {
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
        }

        // ---------- Helpers shared by GUI and command line ----------

        public static IEnumerable<string> ExpandInputs(IEnumerable<string> paths)
        {
            foreach (string p in paths)
            {
                if (Directory.Exists(p))
                {
                    string[] files;
                    try { files = Directory.GetFiles(p, "*", SearchOption.AllDirectories); }
                    catch (Exception) { continue; }
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (string f in files)
                        if ((IsSupported(f) || PowerPointImport.IsPowerPoint(f) || PdfImport.IsPdf(f) || WordImport.IsWord(f)) && !Path.GetFileName(f).StartsWith("~$")
                            && !EmfReader.IsMetafile(f))   // WMF/EMF in folders are usually earlier output: only when picked one by one
                            yield return Path.GetFullPath(f);
                }
                else if (File.Exists(p) && (IsSupported(p) || PowerPointImport.IsPowerPoint(p) || PdfImport.IsPdf(p) || WordImport.IsWord(p))) yield return Path.GetFullPath(p);
            }
        }

        public static Job JobFor(string imagePath)
        {
            Job j = new Job();
            j.Input = imagePath;
            j.Display = Path.GetFileName(imagePath);
            j.OutFolder = Path.GetDirectoryName(imagePath);
            j.OutBase = Path.GetFileNameWithoutExtension(imagePath);
            j.Source = imagePath;
            return j;
        }

        // Output path: <outDir or source folder>\<name>.wmf; avoids clobbering a file written earlier in the same batch.
        public static string OutputPath(Job job, string outDir, HashSet<string> usedInBatch)
        {
            string dir = string.IsNullOrEmpty(outDir) ? job.OutFolder : outDir;
            string baseName = job.OutBase;
            string candidate = Path.Combine(dir, baseName + ".wmf");
            // a WMF/EMF converted into the same folder must not overwrite its own source
            if (SameFile(candidate, job.Input) || SameFile(candidate, job.Source))
            {
                baseName += "_Lighthouse";
                candidate = Path.Combine(dir, baseName + ".wmf");
            }
            int n = 2;
            while (usedInBatch.Contains(candidate.ToLowerInvariant()))
                candidate = Path.Combine(dir, baseName + "_" + (n++) + ".wmf");
            usedInBatch.Add(candidate.ToLowerInvariant());
            return candidate;
        }

        public static ConvertResult ConvertFile(string input, string output, ConvertOptions o)
        {
            return ConvertFile(input, output, o, null);
        }

        static bool SameFile(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }

        // confirmLarge: asked (with the print size) before converting something larger than LargeMm;
        // returning false skips the file (OperationCanceledException).
        public static ConvertResult ConvertFile(string input, string output, ConvertOptions o, Func<double, double, bool> confirmLarge)
        {
            using (LoadedImage img = Load(input))
            {
                double wMm, hMm;
                PrintSize(img, o, out wMm, out hMm);
                if (confirmLarge != null && Math.Max(wMm, hMm) > LargeMm && !confirmLarge(wMm, hMm))
                    throw new OperationCanceledException("übersprungen: zu groß (" + SizeText(wMm, hMm) + ")");
                ConvertResult r = Convert(img, o);
                string dir = Path.GetDirectoryName(output);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(output, r.Wmf);
                if (r.Separations != null)
                {
                    string stem = Path.Combine(dir ?? "", Path.GetFileNameWithoutExtension(output));
                    foreach (KeyValuePair<string, byte[]> s in r.Separations)
                        File.WriteAllBytes(stem + "_" + s.Key + ".wmf", s.Value);
                }
                return r;
            }
        }
    }

    // One entry in the conversion list: an image file, or a picture exported from a PowerPoint file.
    public sealed class Job
    {
        public RectangleF Crop = RectangleF.Empty;   // manual crop drawn in the preview (fractions of the source)
        public int WhitePoint = -1, BlackPoint = -1;  // colors picked in the original (-1 = none)
        public PointF WhitePos = new PointF(-1, -1), BlackPos = new PointF(-1, -1);   // where (fractions), for the marks
        public int Contrast = 0, Details = 0;         // sliders under the preview
        public bool Adjusted { get { return WhitePoint >= 0 || BlackPoint >= 0 || Contrast != 0 || Details != 0; } }
        public void ApplyTo(ConvertOptions o)
        {
            o.Crop = Crop; o.WhitePoint = WhitePoint; o.BlackPoint = BlackPoint; o.Contrast = Contrast; o.Details = Details;
        }
        public string Input;      // image file to convert
        public string Display;    // name shown in the list
        public string OutFolder;  // "same folder as the source" means this folder
        public string OutBase;    // output file name without extension
        public string Source;     // the file the user added (image or PowerPoint file)
    }

    // ------------------------------------------------------------------------------------
    //  Entry point (GUI by default, command line when arguments are given)
    // ------------------------------------------------------------------------------------
    static class Program
    {
        // The ONE place for the version number (window title, exe properties, help text). Bump for every release.
        public const string VersionText = "2.8.1";
        public const string VersionNumber = "2.8.1.0";

        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] static extern int GetFileType(IntPtr h);

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                // Output redirected to a file/pipe: write there. Otherwise borrow the calling console window.
                IntPtr h = GetStdHandle(-11);
                int type = (h == IntPtr.Zero || h == new IntPtr(-1)) ? 0 : GetFileType(h);
                bool redirected = type == 1 /* disk */ || type == 3 /* pipe */;
                return CommandLine.Run(args, redirected || AttachConsole(-1));
            }

            try { SetProcessDPIAware(); } catch (Exception) { }
            // Never die silently: show what went wrong.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { ShowCrash(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { ShowCrash(e.ExceptionObject as Exception); };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }

        public static string ErrorText(Exception ex)
        {
            if (ex is OutOfMemoryException)
                return "Nicht genug Arbeitsspeicher - das Ergebnis wäre zu groß. Bitte unter \u201EGröße\u201C eine kleinere Breite in mm eintragen.";
            return ex.Message;
        }

        static void ShowCrash(Exception ex)
        {
            try
            {
                MessageBox.Show("Unerwarteter Fehler im WMF-Konverter V" + VersionText + ":\n\n" +
                    (ex != null ? ErrorText(ex) + "\n\n(" + ex.GetType().Name + ")" : "unbekannt"),
                    "WMF-Konverter", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception) { }
        }
    }

    static class CommandLine
    {
        static readonly string Help = "WMF-Konverter V" + Program.VersionText + @" - Bilder in WMF umwandeln (offline)

Aufruf:
  WmfConverter.exe [Optionen] <Datei oder Ordner> [weitere Dateien/Ordner...]

Optionen:
  -mode color|gray|bw|dither|spot   Ausgabefarben (Standard: color)
                                 color  = Farbe (24 Bit)
                                 gray   = Graustufen (8 Bit)
                                 bw     = Schwarzweiss, scharf (Schwellwert)
                                 dither = Schwarzweiss, gerastert (fuer Fotos)
                                 spot   = nur die Farbbaender des Druckers, Flaechen (Vektor)
                                 spotdither = Farbbaender gerastert (Abstufungen, Schatten)
  -printerdpi <n>              dither/spotdither: Aufloesung des Druckers (Standard: 300)
  -raster gleichmaessig|bayer|halbton   dither/spotdither: Rasterverfahren (Standard: gleichmaessig)
                                 gleichmaessig = blaues Rauschen: gleichmaessig verteilt, ohne Muster
                                 bayer   = geordnet, regelmaessiges Gitter
                                 halbton = runde Punktgruppen (druckt auf Thermotransfer am zuverlaessigsten)
                                 (alt, weiter moeglich: stucki, fs = Fehlerdiffusion)
  -detail <1-5>                1 = grob/glatt .. 5 = fein (Standard: 3)
                               gerastert: Entrauschen und Punktgroesse; Vektor: Genauigkeit der Umrisse
  -whitepoint RRGGBB           diese Farbe (und Hellere) wird reines Weiss, z. B. -whitepoint FFF2D0
  -blackpoint RRGGBB           diese Farbe (und Dunklere) wird reines Schwarz
  -contrast <-50..100>         Kontrast in % (Standard: 0)
  -details <0-100>             feine Details hervorheben (Standard: 0)
  -vector                      Als Vektorformen nachzeichnen (in jeder Groesse scharf)
  -colors <2-16>               Vektor Farbe/Grau: Anzahl Farben (Standard: 8)
  -material <farbe>            spot: Farbe der Folie, wird nicht gedruckt (Standard: weiss). Lighthouse-Folien:
                               weiss, gelb, gruen, rot, blau, orange, schwarz, silbergrau, braun, violett,
                               transparent, flieder, hellblau, ocker - oder #RRGGBB
  -inks schwarz,rot,...        spot: vorhandene Farbbaender (schwarz, weiss, rot, gelb, blau, gruen,
                               orange oder #RRGGBB; Standard: schwarz,weiss,rot,gelb,blau,gruen)
  -looks standard|iso|rein     Echte Farbbandfarben fuer die Zuordnung: standard (Gruen = RAL 6032),
                               iso (Sicherheitsfarben RAL 3001/1003/5005/6032), rein (Bildschirmfarben)
  -noautocrop                  leere (weisse) Raender NICHT abschneiden (Standard: abschneiden)
  -nomix                       spotdither: Farben NICHT mischen (keine Zwischentoene, dunkle Toene ohne Schwarz)
  -separate                    spot/spotdither: zusaetzlich eine WMF pro Druckfarbe (<name>_rot.wmf, ...)
  -threshold <1-254>           Hell/Dunkel-Grenze, hoeher = dunkler (Standard: 128)
  -invert                      Ausgabe invertieren (Negativ)
  -dpi <n>                     Druckgroesse ueber diese DPI (Standard: aus dem Bild, sonst 96)
  -widthmm <n>                 WMF genau <n> mm breit machen (ersetzt -dpi)
  -out <ordner>                Alle .wmf-Dateien hierhin (Standard: neben die Quelldatei)
  -pptobjects                  PowerPoint: jedes Objekt einzeln statt jede Folie als ein Bild
  -officeraster                PowerPoint: Folien als Pixelbild statt Text/Formen als Vektor uebernehmen

Eingaben: Bilder (PNG, JPG, BMP, GIF, TIFF, ...) und PowerPoint-Dateien (.pptx/.ppt, PowerPoint
muss installiert sein): jede Folie wird eine WMF (mit -pptobjects jedes Objekt einzeln).
PDF-Dateien (.pdf): jede Seite wird eine WMF, zugeschnitten auf den bedruckten Bereich.
Vektorgrafiken (.svg, .wmf, .emf) und Word-Dateien (.docx/.doc, Word muss installiert sein): Text, Formen und
Linien bleiben exakte Vektorflaechen (keine Rasterung); nur enthaltene Bilder werden gerastert. So wird auch
jede WMF in eine Lighthouse-taugliche WMF (mit Farbtrennung) umgewandelt.

Ohne Argumente startet das Programmfenster.
Tipp: in PowerShell  Start-Process -Wait .\WmfConverter.exe -ArgumentList ...  wartet auf das Ende.
";

        public static int Run(string[] args, bool hasConsole)
        {
            ConvertOptions o = new ConvertOptions();
            string outDir = null;
            bool pptObjects = false, officeRaster = false;
            List<string> inputs = new List<string>();
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    string key = a.ToLowerInvariant();
                    if (key == "-h" || key == "--help" || key == "/?" || key == "-?") { Console.Write(Help); return 0; }
                    else if (key == "-mode" || key == "--mode")
                    {
                        string m = Next(args, ref i).ToLowerInvariant();
                        if (m == "color" || m == "colour") o.Mode = ColorMode.Color;
                        else if (m == "gray" || m == "grey" || m == "grayscale") o.Mode = ColorMode.Grayscale;
                        else if (m == "bw" || m == "mono" || m == "threshold") o.Mode = ColorMode.BlackWhite;
                        else if (m == "dither" || m == "dithered") o.Mode = ColorMode.Dithered;
                        else if (m == "spot" || m == "inks" || m == "ribbon") o.Mode = ColorMode.Spot;
                        else if (m == "spotdither" || m == "spotraster" || m == "gerastert") o.Mode = ColorMode.SpotDither;
                        else throw new ArgumentException("Unbekannter Modus: " + m);
                    }
                    else if (key == "-inks" || key == "--inks")
                    {
                        o.Inks = new List<Ink>();
                        foreach (string nm in Next(args, ref i).Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            Ink ink = Ink.Find(nm);
                            if (ink == null) throw new ArgumentException("Unbekannte Farbe: " + nm);
                            o.Inks.Add(ink);
                        }
                    }
                    else if (key == "-material" || key == "--material")
                    {
                        string nm = Next(args, ref i);
                        Ink m = Ink.FindFoil(nm);
                        if (m == null) throw new ArgumentException("Unbekannte Materialfarbe: " + nm);
                        o.Material = m.Rgb;
                    }
                    else if (key == "-separate" || key == "--separate") o.Separate = true;
                    else if (key == "-nomix" || key == "--nomix") o.MixInks = false;
                    else if (key == "-noautocrop" || key == "--noautocrop") o.AutoCrop = false;
                    else if (key == "-autocrop" || key == "--autocrop") o.AutoCrop = true;
                    else if (key == "-looks" || key == "--looks" || key == "-farben")
                    {
                        string m = Next(args, ref i).ToLowerInvariant();
                        if (m == "iso" || m == "ral" || m == "sicherheit") Ink.UseSafetyLooks();
                        else if (m == "rein" || m == "pure") Ink.UsePureLooks();
                        else if (m != "standard") throw new ArgumentException("Unbekannte Farbband-Farben: " + m);
                    }
                    else if (key == "-mix" || key == "--mix") o.MixInks = true;
                    else if (key == "-printerdpi" || key == "--printerdpi") o.PrinterDpi = ParseD(Next(args, ref i));
                    else if (key == "-denoise" || key == "--denoise" || key == "-entrauschen")
                    {
                        string m = Next(args, ref i).ToLowerInvariant();
                        if (m == "off" || m == "aus") o.Detail = 5;
                        else if (m == "normal") o.Detail = 3;
                        else if (m == "strong" || m == "stark") o.Detail = 1;
                        else throw new ArgumentException("Unbekannte Entrauschen-Stufe: " + m);
                    }
                    else if (key == "-whitepoint" || key == "--whitepoint") o.WhitePoint = Convert.ToInt32(Next(args, ref i).TrimStart('#'), 16) & 0xFFFFFF;
                    else if (key == "-blackpoint" || key == "--blackpoint") o.BlackPoint = Convert.ToInt32(Next(args, ref i).TrimStart('#'), 16) & 0xFFFFFF;
                    else if (key == "-contrast" || key == "--contrast") o.Contrast = Math.Max(-50, Math.Min(100, int.Parse(Next(args, ref i))));
                    else if (key == "-details" || key == "--details") o.Details = Math.Max(0, Math.Min(100, int.Parse(Next(args, ref i))));
                    else if (key == "-detail" || key == "--detail")
                    {
                        o.Detail = int.Parse(Next(args, ref i));
                        if (o.Detail < 1 || o.Detail > 5) throw new ArgumentException("Detail muss 1-5 sein.");
                    }
                    else if (key == "-raster" || key == "--raster" || key == "-dithermethod")
                    {
                        string m = Next(args, ref i).ToLowerInvariant();
                        if (m == "bayer" || m == "geordnet") o.Dither = DitherMethod.Bayer;
                        else if (m == "gleichmaessig" || m == "gleichmäßig" || m == "blau" || m == "bluenoise" || m == "rauschen") o.Dither = DitherMethod.BlueNoise;
                        else if (m == "halftone" || m == "halbton" || m == "punkt") o.Dither = DitherMethod.Halftone;
                        else if (m == "stucki" || m == "fein") o.Dither = DitherMethod.Stucki;
                        else if (m == "fs" || m == "floyd" || m == "floydsteinberg") o.Dither = DitherMethod.FloydSteinberg;
                        else throw new ArgumentException("Unbekanntes Rasterverfahren: " + m);
                    }
                    else if (key == "-threshold" || key == "--threshold") o.Threshold = int.Parse(Next(args, ref i));
                    else if (key == "-dpi" || key == "--dpi") o.Dpi = ParseD(Next(args, ref i));
                    else if (key == "-widthmm" || key == "--widthmm" || key == "--width-mm") o.WidthMm = ParseD(Next(args, ref i));
                    else if (key == "-invert" || key == "--invert") o.Invert = true;
                    else if (key == "-vector" || key == "--vector") o.Vector = true;
                    else if (key == "-colors" || key == "--colors") o.Colors = int.Parse(Next(args, ref i));
                    else if (key == "-out" || key == "--out") outDir = Next(args, ref i);
                    else if (key == "-pptobjects" || key == "--pptobjects" || key == "-objekte") pptObjects = true;
                    else if (key == "-officeraster" || key == "--officeraster") officeRaster = true;
                    else inputs.Add(a);
                }
                if (o.Threshold < 1 || o.Threshold > 254) throw new ArgumentException("Schwellwert muss 1-254 sein.");
                if (o.Dpi < 0 || o.WidthMm < 0) throw new ArgumentException("DPI / Breite muss positiv sein.");
                if (o.Colors < 2 || o.Colors > 16) throw new ArgumentException("Anzahl Farben muss 2-16 sein.");
                if (o.Vector && o.Mode == ColorMode.Dithered) throw new ArgumentException("Rastern ist im Vektormodus nicht moeglich (-mode bw verwenden).");
                if ((o.Mode == ColorMode.Spot || o.Mode == ColorMode.SpotDither) && o.Inks.Count == 0) throw new ArgumentException("Der spot-Modus braucht mindestens eine Druckfarbe (-inks).");
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine("Fehler: " + ex.Message);
                Console.WriteLine("Hilfe mit -h.");
                return 2;
            }

            List<string> files = new List<string>(Converter.ExpandInputs(inputs));
            Console.WriteLine();
            if (files.Count == 0) { Console.WriteLine("Keine unterstuetzten Dateien gefunden. Hilfe mit -h."); return 2; }

            int ok = 0, failed = 0;
            string tempRoot = Path.Combine(Path.GetTempPath(), "WmfConverter_" + Guid.NewGuid().ToString("N"));
            try
            {
                List<Job> jobs = new List<Job>();
                foreach (string f in files)
                {
                    bool isPdf = PdfImport.IsPdf(f), isWord = WordImport.IsWord(f);
                    if (!isPdf && !isWord && !PowerPointImport.IsPowerPoint(f)) { jobs.Add(Converter.JobFor(f)); continue; }
                    try
                    {
                        Console.WriteLine((isPdf ? "Lese PDF-Datei " : isWord ? "Lese Word-Datei " : "Lese PowerPoint-Datei ") + f + " ...");
                        jobs.AddRange(isPdf ? PdfImport.Extract(f, tempRoot, null)
                                    : isWord ? WordImport.Extract(f, tempRoot, null)
                                    : PowerPointImport.Extract(f, tempRoot, pptObjects, !officeRaster, null));
                    }
                    catch (Exception ex) { Console.WriteLine("FEHLER  " + f + ": " + ex.Message); failed++; }
                }

                HashSet<string> used = new HashSet<string>();
                foreach (Job j in jobs)
                {
                    string outPath = Converter.OutputPath(j, outDir, used);
                    try
                    {
                        ConvertResult r = Converter.ConvertFile(j.Input, outPath, o);
                        Console.WriteLine(string.Format("OK    {0} -> {1}  ({2}x{3} px, {4:0.#} x {5:0.#} mm{6}{7})",
                            j.Display, outPath, r.PixelWidth, r.PixelHeight, r.WidthMm, r.HeightMm,
                            r.IsVector ? ", Vektor " + r.Shapes + " Formen" : "",
                            r.InkSummary != null ? ", Druckfarben: " + r.InkSummary : ""));
                        ok++;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("FEHLER  " + j.Display + ": " + ex.Message);
                        failed++;
                    }
                }
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch (Exception) { }
            }
            Console.WriteLine(string.Format("Fertig: {0} umgewandelt, {1} fehlgeschlagen.", ok, failed));
            return failed > 0 ? 1 : 0;
        }

        static string Next(string[] args, ref int i)
        {
            if (i + 1 >= args.Length) throw new ArgumentException("Wert fehlt nach " + args[i]);
            return args[++i];
        }

        static double ParseD(string s)
        {
            return double.Parse(s.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
