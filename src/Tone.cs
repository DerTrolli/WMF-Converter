// Image adjustments before the colors are matched to the ribbons ("Bild anpassen" in the preview):
//  - white point / black point: a color picked in the picture becomes pure white / pure black. Per channel
//    (like the eyedroppers in photo editors), so a slightly yellowish sun really becomes white paper and a
//    dark purple dune really becomes solid black ribbon. Everything in between is stretched accordingly.
//  - contrast: per-channel stretch around the middle.
//  - details: local contrast (unsharp mask) at printer resolution, so thin lines (e.g. small dark shapes on
//    an orange sky) survive the dot pattern.
// Neutral settings change nothing (the conversion then never touches this code).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WmfConverter
{
    public static class Tone
    {
        // Colors within this distance (per channel) of the picked point are treated as exactly that point:
        // pictures are never perfectly even (JPEG noise, slight shading), and "the sun" should be white all over.
        const int PickMargin = 10;

        public static bool Active(ConvertOptions o) { return o.WhitePoint >= 0 || o.BlackPoint >= 0 || o.Contrast != 0; }

        // One lookup table per channel: [0] = red, [1] = green, [2] = blue.
        public static byte[][] Luts(ConvertOptions o)
        {
            byte[][] lut = new byte[3][];
            double k = 1 + Math.Max(-90, Math.Min(300, o.Contrast)) / 100.0;
            for (int c = 0; c < 3; c++)
            {
                int shift = 16 - 8 * c;
                int lo = o.BlackPoint >= 0 ? ((o.BlackPoint >> shift) & 255) + PickMargin : 0;
                int hi = o.WhitePoint >= 0 ? ((o.WhitePoint >> shift) & 255) - PickMargin : 255;
                lo = Math.Max(0, Math.Min(240, lo));
                hi = Math.Max(15, Math.Min(255, hi));
                if (hi - lo < 12)   // white and black picked (almost) the same in this channel: keep a usable range
                {
                    int mid = (hi + lo) / 2;
                    lo = Math.Max(0, mid - 6); hi = Math.Min(255, lo + 12);
                }
                byte[] t = new byte[256];
                for (int v = 0; v < 256; v++)
                {
                    double x = (v - lo) / (double)(hi - lo);
                    x = Math.Max(0, Math.Min(1, x));
                    x = 0.5 + (x - 0.5) * k;
                    t[v] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(x * 255)));
                }
                lut[c] = t;
            }
            return lut;
        }

        public static int Map(int rgb, byte[][] lut)
        {
            return (lut[0][(rgb >> 16) & 255] << 16) | (lut[1][(rgb >> 8) & 255] << 8) | lut[2][rgb & 255];
        }

        // Applies the tables to a 24bpp or 32bpp bitmap in place (alpha is kept).
        public static void ApplyInPlace(Bitmap b, byte[][] lut)
        {
            int bpp = b.PixelFormat == PixelFormat.Format24bppRgb ? 3 : 4;
            PixelFormat pf = bpp == 3 ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb;
            BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadWrite, pf);
            try
            {
                byte[] row = new byte[b.Width * bpp];
                for (int y = 0; y < b.Height; y++)
                {
                    IntPtr p = new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride);
                    Marshal.Copy(p, row, 0, row.Length);
                    for (int i = 0; i < row.Length; i += bpp)
                    {
                        row[i] = lut[2][row[i]];
                        row[i + 1] = lut[1][row[i + 1]];
                        row[i + 2] = lut[0][row[i + 2]];
                    }
                    Marshal.Copy(row, 0, p, row.Length);
                }
            }
            finally { b.UnlockBits(d); }
        }

        // Unsharp mask on a 24bpp bitmap in place: x + amount * (x - blur(x)). radius in pixels (box blur, 3 passes
        // ~ gaussian). strength 0..100. Very large pictures are left alone (memory).
        public static void Sharpen(Bitmap b, int radius, int strength)
        {
            if (strength <= 0 || radius < 1) return;
            int w = b.Width, h = b.Height;
            if ((long)w * h > 25000000L) return;
            double amount = strength / 100.0 * 2.0;
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                int stride = d.Stride;
                byte[] px = new byte[stride * h];
                Marshal.Copy(d.Scan0, px, 0, px.Length);
                float[] ch = new float[w * h], tmp = new float[w * h];
                for (int c = 0; c < 3; c++)
                {
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++) ch[y * w + x] = px[y * stride + x * 3 + c];
                    float[] blur = (float[])ch.Clone();
                    for (int pass = 0; pass < 3; pass++) { BoxH(blur, tmp, w, h, radius); BoxV(tmp, blur, w, h, radius); }
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            int i = y * w + x;
                            double v = ch[i] + amount * (ch[i] - blur[i]);
                            px[y * stride + x * 3 + c] = (byte)(v < 0 ? 0 : v > 255 ? 255 : (int)(v + 0.5));
                        }
                }
                Marshal.Copy(px, 0, d.Scan0, px.Length);
            }
            finally { b.UnlockBits(d); }
        }

        static void BoxH(float[] src, float[] dst, int w, int h, int r)
        {
            float inv = 1f / (2 * r + 1);
            for (int y = 0; y < h; y++)
            {
                int o = y * w;
                float sum = 0;
                for (int x = -r; x <= r; x++) sum += src[o + Math.Max(0, Math.Min(w - 1, x))];
                for (int x = 0; x < w; x++)
                {
                    dst[o + x] = sum * inv;
                    sum += src[o + Math.Min(w - 1, x + r + 1)] - src[o + Math.Max(0, x - r)];
                }
            }
        }

        static void BoxV(float[] src, float[] dst, int w, int h, int r)
        {
            float inv = 1f / (2 * r + 1);
            for (int x = 0; x < w; x++)
            {
                float sum = 0;
                for (int y = -r; y <= r; y++) sum += src[Math.Max(0, Math.Min(h - 1, y)) * w + x];
                for (int y = 0; y < h; y++)
                {
                    dst[y * w + x] = sum * inv;
                    sum += src[Math.Min(h - 1, y + r + 1) * w + x] - src[Math.Max(0, y - r) * w + x];
                }
            }
        }

        // A vector drawing with the adjustments applied: solid colors through the tables, pictures copied and
        // adjusted (and sharpened at about printer resolution). Geometry is shared (frozen, read-only).
        public static VectorDoc Apply(VectorDoc doc, ConvertOptions o)
        {
            byte[][] lut = Active(o) ? Luts(o) : null;
            VectorDoc d = new VectorDoc();
            d.WidthMm = doc.WidthMm; d.HeightMm = doc.HeightMm; d.Source = doc.Source;
            foreach (VShape s in doc.Shapes)
            {
                VShape n = new VShape();
                n.Area = s.Area; n.ImageRect = s.ImageRect;
                n.Rgb = lut != null ? Map(s.Rgb, lut) : s.Rgb;
                if (s.Image != null)
                {
                    bool alpha = s.Image.PixelFormat != PixelFormat.Format24bppRgb;
                    Bitmap img = s.Image.Clone(new Rectangle(0, 0, s.Image.Width, s.Image.Height),
                        alpha ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb);
                    if (lut != null) ApplyInPlace(img, lut);
                    if (o.Details > 0 && !alpha && s.ImageRect.Width > 0)
                    {
                        double pxPerDot = img.Width / s.ImageRect.Width * 25.4 / Math.Max(1, o.PrinterDpi);
                        Sharpen(img, Math.Max(1, (int)Math.Round(2 * pxPerDot)), o.Details);
                    }
                    n.Image = img;
                }
                d.Shapes.Add(n);
            }
            return d;
        }

        // Frees the pictures of a drawing made by Apply (the original keeps its own).
        public static void Free(VectorDoc adjusted)
        {
            foreach (VShape s in adjusted.Shapes) if (s.Image != null) s.Image.Dispose();
        }

        // ---------- picking a color ----------

        // Average color of a small patch of the picture around (fx, fy) given as fractions of its size.
        public static int Sample(Bitmap b, double fx, double fy)
        {
            int cx = (int)(fx * b.Width), cy = (int)(fy * b.Height);
            int r = Math.Max(1, Math.Min(b.Width, b.Height) / 300);   // ~7x7 on a 1000 px picture
            r = Math.Max(2, Math.Min(6, r + 1));
            Rectangle a = Rectangle.Intersect(new Rectangle(cx - r, cy - r, 2 * r + 1, 2 * r + 1), new Rectangle(0, 0, b.Width, b.Height));
            if (a.Width <= 0 || a.Height <= 0) return 0xFFFFFF;
            long sr = 0, sg = 0, sb = 0, n = 0;
            BitmapData d = b.LockBits(a, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] row = new byte[a.Width * 4];
                for (int y = 0; y < a.Height; y++)
                {
                    Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), row, 0, row.Length);
                    for (int i = 0; i < row.Length; i += 4)
                    {
                        // transparent pixels count as white paper
                        int al = row[i + 3];
                        sb += (row[i] * al + 255 * (255 - al)) / 255;
                        sg += (row[i + 1] * al + 255 * (255 - al)) / 255;
                        sr += (row[i + 2] * al + 255 * (255 - al)) / 255;
                        n++;
                    }
                }
            }
            finally { b.UnlockBits(d); }
            return (int)((sr / n) << 16 | (sg / n) << 8 | (sb / n));
        }

        // Color of a vector drawing at a point (mm): the topmost shape there; white paper if nothing.
        public static int Sample(VectorDoc doc, double xMm, double yMm)
        {
            return Sta.Run(delegate
            {
                System.Windows.Point p = new System.Windows.Point(xMm, yMm);
                for (int i = doc.Shapes.Count - 1; i >= 0; i--)
                {
                    VShape s = doc.Shapes[i];
                    if (s.Area == null || !s.Area.FillContains(p)) continue;
                    if (s.Image == null) return s.Rgb;
                    if (s.ImageRect.Width <= 0 || s.ImageRect.Height <= 0) continue;
                    double fx = (xMm - s.ImageRect.X) / s.ImageRect.Width, fy = (yMm - s.ImageRect.Y) / s.ImageRect.Height;
                    if (fx < 0 || fy < 0 || fx > 1 || fy > 1) continue;
                    // a see-through part of a picture shows what is below it
                    int px = Math.Min(s.Image.Width - 1, (int)(fx * s.Image.Width)), py = Math.Min(s.Image.Height - 1, (int)(fy * s.Image.Height));
                    if (s.Image.GetPixel(px, py).A < 128) continue;
                    return Sample(s.Image, fx, fy);
                }
                return 0xFFFFFF;
            });
        }
    }
}
