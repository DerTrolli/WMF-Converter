// Vector mode: traces a raster image into filled polygons and writes them as WMF records.
//
//  1. Reduce the image to a few flat colors (threshold for black & white, k-means for color/grayscale).
//  2. Clean anti-aliased edge pixels (they would otherwise become thin "rims" of an in-between color)
//     and remove tiny specks.
//  3. Stack the colors: biggest area first. Each layer covers its own pixels plus all layers above it,
//     so neighbouring colors overlap instead of leaving hairline gaps.
//  4. Trace each layer's outlines along pixel edges, simplify them (Douglas-Peucker), and write each
//     connected shape (outline + holes) as one META_POLYPOLYGON with alternate (even-odd) fill.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace WmfConverter
{
    public sealed class VectorImage
    {
        public int Width, Height;
        public int[] Colors;                 // draw order, 0xRRGGBB. Layer 0 is the full background rectangle.
        public List<List<int[]>>[] Layers;   // [layer] -> shapes -> loops (x0,y0,x1,y1,... in pixel-corner units)
        public int ShapeCount, PointCount;
        public bool NoBackground;            // layer 0 is not drawn (transparent; used for per-ink files)
    }

    public enum DitherMethod { Bayer, Halftone, Stucki, FloydSteinberg, BlueNoise }

    // Turns a coverage map (0 = no ink .. 255 = full ink) into printed / not printed dots.
    public static class Dithering
    {
        // Cleans the coverage map before dithering and returns the "hard" mask: pixels on strong edges that
        // are cut at 50% instead of dithered (crisp borders, text and rings instead of ragged dot edges).
        //  - median filter: removes noise / compression speckle from the source
        //  - tone limits: nearly full coverage prints solid, nearly none prints nothing (no pinholes / stray dots)
        // detail: 1 = coarse (strong smoothing) .. 5 = fine (raw raster, no cleanup)
        public static bool[] Prepare(float[] cov, int w, int h, int detail)
        {
            detail = Math.Max(1, Math.Min(5, detail));
            if (detail == 5) return null;
            int[] medianPasses = { 2, 1, 1, 0 };
            float[] los = { 0.14f, 0.10f, 0.08f, 0.04f }, his = { 0.78f, 0.84f, 0.88f, 0.94f }, edges = { 70f, 90f, 110f, 140f };
            int k = detail - 1;
            for (int p = 0; p < medianPasses[k]; p++) Median3(cov, w, h);
            float lo = los[k] * 255f, hi = his[k] * 255f;
            for (int i = 0; i < cov.Length; i++)
            {
                float c = (cov[i] - lo) / (hi - lo) * 255f;
                cov[i] = c < 0 ? 0 : c > 255 ? 255 : c;
            }
            float edge = edges[k];
            bool[] hard = new bool[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float mn = 255, mx = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int yy = y + dy; if (yy < 0 || yy >= h) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx; if (xx < 0 || xx >= w) continue;
                            float c = cov[yy * w + xx];
                            if (c < mn) mn = c; if (c > mx) mx = c;
                        }
                    }
                    hard[y * w + x] = mx - mn >= edge;
                }
            return hard;
        }

        static void Median3(float[] cov, int w, int h)
        {
            float[] src = (float[])cov.Clone();
            float[] win = new float[9];
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    int k = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++) win[k++] = src[(y + dy) * w + x + dx];
                    Array.Sort(win);
                    cov[y * w + x] = win[4];
                }
        }

        // active[i] == false: never print there and pass no error on (e.g. material areas).
        // hard[i] == true: plain 50% cut, no dithering (edges). bias: added to coverage (slider: 0 = neutral).
        public static bool[] Run(float[] cov, bool[] active, bool[] hard, int w, int h, DitherMethod m, float bias, double printerDpi, int detail)
        {
            if (m == DitherMethod.Bayer || m == DitherMethod.Halftone || m == DitherMethod.BlueNoise)
                return Ordered(cov, active, hard, w, h, MapFor(m, printerDpi, detail), bias);
            return Diffuse(cov, active, hard, w, h, m == DitherMethod.Stucki, bias);
        }

        // Mixed ribbon colors: which ribbon each printed dot uses. 0 = the pixel's ribbon, 1 = its second ribbon
        // (frac = share of the second among the colored dots), 2 = black (kfrac = share of black dots).
        // Ordered methods use the same threshold map as the printing decision: the lowest-ranked printed dots
        // take black, the next ones the second ribbon, so all colors are spread evenly.
        // Error diffusion diffuses the black share first, then the second-ribbon share.
        public static byte[] Split(float[] frac, float[] kfrac, bool[] print, float[] cov, bool[] hard, int w, int h, DitherMethod m, float bias, double printerDpi, int detail)
        {
            byte[] r = new byte[w * h];
            if (m == DitherMethod.Bayer || m == DitherMethod.Halftone || m == DitherMethod.BlueNoise)
            {
                float[,] map = MapFor(m, printerDpi, detail);
                int n = map.GetLength(0);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (!print[i] || (frac[i] <= 0 && kfrac[i] <= 0)) continue;
                        // share of dots printed at this tone (solid areas and hard edges: all)
                        float c = (hard != null && hard[i]) || cov[i] >= 255 ? 1f : Math.Max(0f, Math.Min(1f, (cov[i] + bias) / 255f));
                        float t = map[y % n, x % n], k = kfrac[i];
                        if (k >= 1 || t < c * k) r[i] = 2;
                        else if (frac[i] >= 1 || t < c * (k + (1 - k) * frac[i])) r[i] = 1;
                    }
                return r;
            }
            bool[] blk = DiffuseShare(kfrac, print, w, h);
            bool[] rest = (bool[])print.Clone();
            for (int i = 0; i < rest.Length; i++) if (blk[i]) { rest[i] = false; r[i] = 2; }
            bool[] sec = DiffuseShare(frac, rest, w, h);
            for (int i = 0; i < r.Length; i++) if (sec[i]) r[i] = 1;
            return r;
        }

        // Serpentine Floyd-Steinberg on a 0..1 share, only over the given dots.
        static bool[] DiffuseShare(float[] frac, bool[] print, int w, int h)
        {
            bool[] r = new bool[w * h];
            float[] err = new float[w * h];
            for (int y = 0; y < h; y++)
            {
                bool ltr = (y & 1) == 0;
                for (int s = 0; s < w; s++)
                {
                    int x = ltr ? s : w - 1 - s, i = y * w + x;
                    if (!print[i]) continue;
                    float v = frac[i] + err[i];
                    bool b = v >= 0.5f;
                    r[i] = b;
                    float e = v - (b ? 1f : 0f);
                    int dx = ltr ? 1 : -1;
                    if (x + dx >= 0 && x + dx < w) err[i + dx] += e * 7 / 16f;
                    if (y + 1 < h)
                    {
                        if (x - dx >= 0 && x - dx < w) err[i + w - dx] += e * 3 / 16f;
                        err[i + w] += e * 5 / 16f;
                        if (x + dx >= 0 && x + dx < w) err[i + w + dx] += e * 1 / 16f;
                    }
                }
            }
            return r;
        }

        // ----- ordered (threshold map) -----

        static bool[] Ordered(float[] cov, bool[] active, bool[] hard, int w, int h, float[,] map, float bias)
        {
            int n = map.GetLength(0);
            bool[] r = new bool[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (active != null && !active[i]) continue;
                    float c = cov[i];
                    if (c <= 0) continue;
                    if (c >= 255) { r[i] = true; continue; }
                    if (hard != null && hard[i]) { r[i] = c + bias >= 127.5f; continue; }
                    r[i] = c + bias > map[y % n, x % n] * 255f;
                }
            return r;
        }

        static float[,] MapFor(DitherMethod m, double printerDpi, int detail)
        {
            return m == DitherMethod.Bayer ? BayerMap() : m == DitherMethod.BlueNoise ? BlueNoiseMap() : HalftoneMap(printerDpi, detail);
        }

        // Blue noise threshold map (64 x 64, void-and-cluster, Ulichney 1993): at every tone the dots are spread
        // evenly but WITHOUT a regular pattern - no grid like Bayer, no "worms" like error diffusion. Gradients stay
        // smooth because every tone uses a fixed, well spread subset of the dots. Made once (fixed seed: the same
        // picture always gives the same WMF).
        static float[,] blueNoise;
        static readonly object blueNoiseLock = new object();

        static float[,] BlueNoiseMap()
        {
            lock (blueNoiseLock)
            {
                if (blueNoise != null) return blueNoise;
                const int N = 64, count = N * N;
                const double sigma = 1.5;
                double[] kern = new double[count];
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        int dx = Math.Min(x, N - x), dy = Math.Min(y, N - y);   // distance on the torus (map repeats)
                        kern[y * N + x] = Math.Exp(-(dx * dx + dy * dy) / (2 * sigma * sigma));
                    }
                bool[] on = new bool[count];
                double[] energy = new double[count];
                Random rnd = new Random(20261209);
                int ones = count / 10;
                for (int placed = 0; placed < ones; )
                {
                    int p0 = rnd.Next(count);
                    if (on[p0]) continue;
                    on[p0] = true; Splat(energy, kern, N, p0, 1); placed++;
                }
                // relax: move the point in the tightest cluster to the largest void until stable
                for (int it = 0; it < 4 * count; it++)
                {
                    int t = Extreme(energy, on, true, true);
                    on[t] = false; Splat(energy, kern, N, t, -1);
                    int v = Extreme(energy, on, false, false);
                    on[v] = true; Splat(energy, kern, N, v, 1);
                    if (v == t) break;
                }
                int[] rank = new int[count];
                // ranks below the start pattern: take the tightest clusters away one by one
                bool[] on1 = (bool[])on.Clone(); double[] e1 = (double[])energy.Clone();
                for (int r = ones - 1; r >= 0; r--)
                {
                    int t = Extreme(e1, on1, true, true);
                    on1[t] = false; Splat(e1, kern, N, t, -1); rank[t] = r;
                }
                // ranks above: fill the largest voids one by one
                for (int r = ones; r < count; r++)
                {
                    int v = Extreme(energy, on, false, false);
                    on[v] = true; Splat(energy, kern, N, v, 1); rank[v] = r;
                }
                float[,] m = new float[N, N];
                for (int i = 0; i < count; i++) m[i / N, i % N] = (rank[i] + 0.5f) / count;
                blueNoise = m;
                return m;
            }
        }

        static void Splat(double[] e, double[] kern, int n, int p, double sign)
        {
            int py = p / n, px = p % n;
            for (int y = 0; y < n; y++)
            {
                int ky = ((y - py) % n + n) % n;
                for (int x = 0; x < n; x++) e[y * n + x] += sign * kern[ky * n + ((x - px) % n + n) % n];
            }
        }

        // highest energy among the set points (tightest cluster) or lowest among the free ones (largest void)
        static int Extreme(double[] e, bool[] on, bool wantOn, bool max)
        {
            int best = -1;
            for (int i = 0; i < e.Length; i++)
            {
                if (on[i] != wantOn) continue;
                if (best < 0 || (max ? e[i] > e[best] : e[i] < e[best])) best = i;
            }
            return best;
        }

        // 8x8 Bayer matrix: dots spread as evenly as possible -> smooth, regular gradients.
        static float[,] BayerMap()
        {
            // recursive construction: M(2n) = [[4M, 4M+2], [4M+3, 4M+1]]
            int[,] b = new int[1, 1];
            for (int size = 1; size < 8; size *= 2)
            {
                int[,] nb = new int[size * 2, size * 2];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        int v = 4 * b[y, x];
                        nb[y, x] = v;
                        nb[y, x + size] = v + 2;
                        nb[y + size, x] = v + 3;
                        nb[y + size, x + size] = v + 1;
                    }
                b = nb;
            }
            float[,] m = new float[8, 8];
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++) m[y, x] = (b[y, x] + 0.5f) / 64f;
            return m;
        }

        // Clustered-dot halftone (round dots): dots grow from cell centres, so ink lands in small clumps -
        // prints more reliably on thermal-transfer ribbons than single dots. Detail sets the screen:
        // coarse = 35 lines per inch (big dots) .. fine = 75 lines per inch.
        static float[,] HalftoneMap(double printerDpi, int detail)
        {
            double[] lpi = { 35, 42, 50, 60, 75 };
            int n = (int)Math.Round((printerDpi > 0 ? printerDpi : 300) / lpi[Math.Max(1, Math.Min(5, detail)) - 1]);
            if (n < 4) n = 4; if (n > 12) n = 12;
            int count = n * n;
            double[] key = new double[count];
            int[] idx = new int[count];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    double dx = (x + 0.5) - n / 2.0, dy = (y + 0.5) - n / 2.0;
                    // low value = turned on first: round dot growing from the cell centre; ties broken by angle
                    // so the dot grows evenly in all directions
                    double ang = Math.Atan2(dy, dx);
                    if (ang < 0) ang += 2 * Math.PI;
                    key[y * n + x] = (dx * dx + dy * dy) + ang * 1e-4;
                    idx[y * n + x] = y * n + x;
                }
            Array.Sort(key, idx);
            float[,] m = new float[n, n];
            for (int r = 0; r < count; r++) m[idx[r] / n, idx[r] % n] = (r + 0.5f) / count;
            return m;
        }

        // ----- error diffusion (serpentine) -----

        static readonly int[] FsDx = { 1, -1, 0, 1 }, FsDy = { 0, 1, 1, 1 }, FsW = { 7, 3, 5, 1 };
        static readonly int[] StDx = { 1, 2, -2, -1, 0, 1, 2, -2, -1, 0, 1, 2 };
        static readonly int[] StDy = { 0, 0, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2 };
        static readonly int[] StW = { 8, 4, 2, 4, 8, 4, 2, 1, 2, 4, 2, 1 };

        static bool[] Diffuse(float[] cov, bool[] active, bool[] hard, int w, int h, bool stucki, float bias)
        {
            int[] dxs = stucki ? StDx : FsDx, dys = stucki ? StDy : FsDy, ws = stucki ? StW : FsW;
            float div = stucki ? 42f : 16f;
            int pw = w + 4;
            float[][] rows = { new float[pw], new float[pw], new float[pw] };
            bool[] r = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                float[] cur = rows[y % 3];
                bool ltr = (y & 1) == 0;
                for (int s = 0; s < w; s++)
                {
                    int x = ltr ? s : w - 1 - s;
                    int i = y * w + x;
                    if (active != null && !active[i]) { cur[x + 2] = 0; continue; }
                    if (hard != null && hard[i] || cov[i] >= 255 || cov[i] <= 0)
                    {
                        // edges and solid / empty areas: decided directly, error is not passed on
                        r[i] = cov[i] >= 255 || (cov[i] > 0 && cov[i] + bias >= 127.5f);
                        continue;
                    }
                    float v = cov[i] + cur[x + 2];
                    bool on = v + bias >= 127.5f;
                    r[i] = on;
                    float e = v - (on ? 255f : 0f);
                    for (int k = 0; k < dxs.Length; k++)
                    {
                        int xx = x + (ltr ? dxs[k] : -dxs[k]);
                        if (xx < 0 || xx >= w) continue;
                        rows[(y + dys[k]) % 3][xx + 2] += e * ws[k] / div;
                    }
                }
                Array.Clear(cur, 0, pw);   // this row becomes y+3
            }
            return r;
        }
    }

    // A ribbon color (or the material color). Name is German and used in file names (e.g. logo_rot.wmf).
    public sealed class Ink
    {
        public string Name, Label, English;
        public int Rgb;    // value written into the WMF - must stay the pure color Lighthouse separates by
        public int Look;   // how the real ribbon looks: used to decide which picture colors it prints, and for the preview
        public Ink(string name, string label, string english, int rgb) : this(name, label, english, rgb, rgb) { }
        public Ink(string name, string label, string english, int rgb, int look) { Name = name; Label = label; English = english; Rgb = rgb; Look = look; }

        // The Lighthouse CPM-200 full-color ribbons (order sheet: CPMR240 black ... CPMR246 orange).
        // Rgb = the pure value written into the WMF (Lighthouse's own clipart colors - only these are separated).
        // Look = how the ribbon looks, from the color swatches of Lighthouse's order sheet; used for matching
        // and the preview. Adjustable in the program ("Echte Farbbandfarben").
        public static readonly Ink[] All = {
            new Ink("schwarz", "Schwarz", "black", 0x000000),
            new Ink("weiss", "Weiß", "white", 0xFFFFFF),
            new Ink("rot", "Rot", "red", 0xFF0000, 0xE52332),          // CPMR242
            new Ink("gelb", "Gelb", "yellow", 0xFFFF00, 0xFFF911),     // CPMR245
            new Ink("blau", "Blau", "blue", 0x0000FF, 0x0051B1),       // CPMR243
            new Ink("gruen", "Grün", "green", 0x00FF00, 0x2AA24F),     // CPMR244 (used for exit signs)
            new Ink("orange", "Orange", "orange", 0xFF6600, 0xFD950F)  // CPMR246; WMF value = Lighthouse clipart orange
        };

        // Lighthouse CPM-200 label foils (order sheet, vinyl CPM201 ... CPM219), for "Farbe der Folie".
        // Areas in the foil color are not printed.
        public static readonly Ink[] Foils = {
            new Ink("weiss", "Weiß", "white", 0xFFFFFF),
            new Ink("gelb", "Gelb", "yellow", 0xFFF805),
            new Ink("gruen", "Grün", "green", 0x239E47),
            new Ink("rot", "Rot", "red", 0xE1202E),
            new Ink("blau", "Blau", "blue", 0x0448A9),
            new Ink("orange", "Orange", "orange", 0xFB910C),
            new Ink("schwarz", "Schwarz", "black", 0x0E1111),
            new Ink("silbergrau", "Silbergrau", "silver", 0xD3D7E5),
            new Ink("braun", "Braun", "brown", 0x9F5823),
            new Ink("violett", "Violett", "violet", 0x6D3D9C),
            new Ink("transparent", "Transparent", "transparent", 0xFFFFFF),
            new Ink("flieder", "Flieder", "lilac", 0xAFABED),
            new Ink("hellblau", "Hellblau", "light blue", 0x01B5F7),
            new Ink("ocker", "Ocker", "ochre", 0xDCA370)
        };

        // A ribbon in (almost) the foil's color is not needed: those areas stay unprinted.
        public static bool SameAsMaterial(Ink ink, int material)
        {
            if (ink.Rgb == material) return true;
            int d = 0;
            foreach (int sh in new int[] { 16, 8, 0 }) { int a = (ink.Look >> sh) & 255, b = (material >> sh) & 255; d += (a - b) * (a - b); }
            return d < 45 * 45;
        }

        public static Ink FindFoil(string name)
        {
            name = (name ?? "").Trim();
            foreach (Ink i in Foils)
                if (string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.Label, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.English, name, StringComparison.OrdinalIgnoreCase)) return i;
            return Find(name);
        }

        // ISO 3864 safety colors (RAL signal colors) for ribbons made for safety signs
        public static readonly System.Collections.Generic.Dictionary<string, int> SafetyLooks =
            new System.Collections.Generic.Dictionary<string, int> {
                { "rot", 0x9B2423 },     // RAL 3001 signal red
                { "gelb", 0xF9A900 },    // RAL 1003 signal yellow
                { "blau", 0x005387 },    // RAL 5005 signal blue
                { "gruen", 0x237F52 } }; // RAL 6032 signal green (exit signs)

        public static void UseSafetyLooks() { foreach (Ink i in All) { int v; if (SafetyLooks.TryGetValue(i.Name, out v)) i.Look = v; } }
        public static void UsePureLooks() { foreach (Ink i in All) i.Look = i.Rgb; }

        public static Ink Find(string name)
        {
            name = (name ?? "").Trim();
            foreach (Ink i in All)
                if (string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.Label, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.English, name, StringComparison.OrdinalIgnoreCase)) return i;
            // #RRGGBB or RRGGBB -> custom color
            string hex = name.TrimStart('#');
            int v;
            if (hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out v)) return Custom(v);
            return null;
        }

        public static Ink Custom(int rgb)
        {
            string hex = rgb.ToString("X6");
            return new Ink("farbe_" + hex, "#" + hex, "#" + hex, rgb);
        }

        public override string ToString() { return Label; }
    }

    public static class Vectorizer
    {
        // Max deviation of the simplified (smoothed) outline, in source pixels. Set from the Detail level by
        // Segment() on the converting thread (preview and conversion may run at the same time).
        [ThreadStatic] static double tolerance;
        [ThreadStatic] static bool exactOutlines;   // true while tracing dot patterns (no smoothing)
        static double Tolerance { get { return tolerance > 0 ? tolerance : 0.45; } }

        static readonly double[] DetailTolerance = { 1.2, 0.8, 0.45, 0.35, 0.25 };
        static readonly int[] DetailMajority = { 3, 2, 2, 1, 0 };
        static readonly double[] DetailMinArea = { 4, 2, 1, 0.5, 0.25 };

        static int Luma(int r, int g, int b) { return (r * 299 + g * 587 + b * 114 + 500) / 1000; }

        // Result of color reduction: every pixel labelled with a palette index.
        public sealed class Segmentation
        {
            public int Width, Height;
            public int[] Labels;
            public int[] Palette;     // 0xRRGGBB
            public string[] Names;    // ink names in printer-color mode, else null
            public int PaperIndex = -1;   // printer-color mode: label that means "no ink"
            public int[] Count;
        }

        public static VectorImage Trace(Bitmap bmp, ConvertOptions o)
        {
            Segmentation s = Segment(bmp, o);
            return o.Mode == ColorMode.Spot ? Knockout(s) : Stacked(s, o.Invert);
        }

        public static Segmentation Segment(Bitmap bmp, ConvertOptions o)
        {
            int w = bmp.Width, h = bmp.Height, n = w * h;
            byte[] px = ReadRgb(bmp);   // B,G,R per pixel, no row padding
            int[] pal, outPal = null;   // outPal: pure WMF colors when matching used the ribbons' real colors
            int[] lab = new int[n];
            Segmentation seg = new Segmentation();

            if (o.Mode == ColorMode.BlackWhite || o.Mode == ColorMode.Dithered)
            {
                pal = new int[] { 0xFFFFFF, 0x000000 };
                int thr = Math.Max(1, Math.Min(254, o.Threshold));
                for (int i = 0; i < n; i++)
                    lab[i] = Luma(px[i * 3 + 2], px[i * 3 + 1], px[i * 3]) >= thr ? 0 : 1;
            }
            else if (o.Mode == ColorMode.Spot)
            {
                // Fixed palette: material (= not printed) + the ribbons the user has. Every pixel goes straight to
                // the ribbon it matches (hue for colorful pixels, brightness vs. threshold for neutral ones).
                List<Ink> inks = new List<Ink>();
                foreach (Ink ink in o.Inks)
                {
                    if (Ink.SameAsMaterial(ink, o.Material)) continue;   // same as the foil: nothing to print
                    bool dup = false;
                    foreach (Ink e in inks) if (e.Rgb == ink.Rgb) dup = true;
                    if (!dup) inks.Add(ink);
                }
                pal = new int[inks.Count + 1];
                string[] names = new string[inks.Count + 1];
                pal[0] = o.Material;
                names[0] = "material";
                for (int i = 0; i < inks.Count; i++) { pal[i + 1] = inks[i].Rgb; names[i + 1] = inks[i].Name; }
                // match with the ribbons' real colors, write the pure WMF values
                outPal = (int[])pal.Clone();
                for (int i = 0; i < inks.Count; i++) pal[i + 1] = inks[i].Look;
                Dictionary<int, int> cacheMap = new Dictionary<int, int>();
                for (int i = 0; i < n; i++)
                {
                    int rgb = (px[i * 3 + 2] << 16) | (px[i * 3 + 1] << 8) | px[i * 3];
                    int m;
                    if (!cacheMap.TryGetValue(rgb, out m)) { m = MapToInk(rgb, pal, outPal, o.Threshold); cacheMap[rgb] = m; }
                    lab[i] = m;
                }
                seg.Names = names;
                seg.PaperIndex = 0;
            }
            else
            {
                if (o.Mode == ColorMode.Grayscale)
                {
                    for (int i = 0; i < n; i++)
                    {
                        byte l = (byte)Luma(px[i * 3 + 2], px[i * 3 + 1], px[i * 3]);
                        px[i * 3] = px[i * 3 + 1] = px[i * 3 + 2] = l;
                    }
                }
                int k = Math.Max(2, Math.Min(16, o.Colors));
                pal = KMeans(px, n, k);
                Assign(px, n, pal, lab);
                lab = CleanEdges(px, w, h, pal, lab);
            }

            // Smooth ragged boundaries (soft/upscaled sources make noisy color edges).
            int dk = Math.Max(1, Math.Min(5, o.Detail)) - 1;
            tolerance = DetailTolerance[dk];
            for (int pass = 0; pass < DetailMajority[dk]; pass++) lab = MajorityFilter(lab, w, h, pal.Length);

            int minArea = Math.Max(2, (int)(Math.Max(4, n / 150000.0) * DetailMinArea[dk]));
            Despeckle(lab, w, h, minArea, pal.Length);

            seg.Width = w; seg.Height = h; seg.Labels = lab; seg.Palette = outPal ?? pal;
            seg.Count = new int[pal.Length];
            for (int i = 0; i < n; i++) seg.Count[lab[i]]++;
            return seg;
        }

        static bool Chromatic(int rgb)
        {
            int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
            return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) >= 40;
        }

        static int LumaOf(int rgb) { return Luma((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255); }

        // Picks what a color becomes. Candidates: spotPal[0] = material (not printed), spotPal[1..] = ribbons.
        //  - colorful -> the candidate with the closest hue (within 45 degrees), e.g. pink -> red, light blue -> blue
        //  - otherwise by brightness vs. the threshold: dark -> darkest neutral candidate (black ribbon or black
        //    material), light -> lightest neutral candidate (white material or white ribbon)
        //  - if none fits: the nearest color.
        static int MapToInk(int rgb, int[] spotPal, int[] purePal, int threshold)
        {
            int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
            if (Chromatic(rgb))
            {
                int best = ClosestHue(rgb, spotPal, purePal);
                if (best >= 0) return best;
            }
            bool dark = Luma(r, g, b) < threshold;
            int pick = -1, pl = dark ? 256 : -1;
            for (int i = 0; i < spotPal.Length; i++)
            {
                if (Chromatic(spotPal[i])) continue;
                int l = LumaOf(spotPal[i]);
                if (dark && l < 128 && l < pl) { pl = l; pick = i; }
                if (!dark && l >= 128 && l > pl) { pl = l; pick = i; }
            }
            if (pick >= 0) return pick;
            int near = 0; double nd = double.MaxValue;
            for (int i = 0; i < spotPal.Length; i++)
            {
                int c = spotPal[i];
                double d = Sq(r - ((c >> 16) & 255)) + Sq(g - ((c >> 8) & 255)) + Sq(b - (c & 255));
                if (d < nd) { nd = d; near = i; }
            }
            return near;
        }

        // Dithered ribbon colors: every pixel picks ONE ribbon (by hue, or black/white for neutral tones) and how
        // strongly it is covered (0 = material, 1 = full ribbon). Floyd-Steinberg error diffusion (serpentine)
        // then turns coverage into dots: light red -> sparse red dots, grey -> black dots, soft shadows survive.
        // Labels: 0 = material (nothing printed), 1.. = ribbons.
        // Black dots are mixed into a color only when it is clearly darker than its ribbon (shadows, brown, dark red):
        // a safety-sign red or exit-sign green that is just a bit darker than the ribbon prints as a solid color.
        const double BlackMixStart = 0.35;

        public static Segmentation RibbonDither(Bitmap bmp, ConvertOptions o)
        {
            int w = bmp.Width, h = bmp.Height, n = w * h;
            byte[] px = ReadRgb(bmp);
            List<Ink> inks = new List<Ink>();
            foreach (Ink ink in o.Inks)
            {
                if (Ink.SameAsMaterial(ink, o.Material)) continue;
                bool dup = false;
                foreach (Ink e in inks) if (e.Rgb == ink.Rgb) dup = true;
                if (!dup) inks.Add(ink);
            }
            int[] pal = new int[inks.Count + 1];
            string[] names = new string[inks.Count + 1];
            pal[0] = o.Material; names[0] = "material";
            for (int i = 0; i < inks.Count; i++) { pal[i + 1] = inks[i].Rgb; names[i + 1] = inks[i].Name; }
            // all matching below uses the ribbons' real colors; the WMF gets the pure values (outPal)
            int[] outPal = (int[])pal.Clone();
            for (int i = 0; i < inks.Count; i++) pal[i + 1] = inks[i].Look;

            int mr = (o.Material >> 16) & 255, mg = (o.Material >> 8) & 255, mb = o.Material & 255;
            int ml = LumaOf(o.Material);
            // black ribbon for darkening colors (dark red = red + black dots); not on dark material
            int black = -1;
            for (int i = 1; i < pal.Length; i++)
                if (!Chromatic(pal[i]) && LumaOf(pal[i]) < 64 && (black < 0 || LumaOf(pal[i]) < LumaOf(pal[black]))) black = i;
            if (black > 0 && ml - LumaOf(pal[black]) < 100) black = -1;

            // per pixel: chosen ribbon, coverage (0..255), for in-between hues a second ribbon and its share,
            // and the share of black dots for dark tones
            int[] inkOf = new int[n], ink2 = new int[n];
            float[] cov = new float[n], frac = new float[n], kfrac = new float[n];
            Dictionary<int, int> memo = new Dictionary<int, int>();
            List<float[]> mixes = new List<float[]>();   // {ink, ink2, share, coverage, black share}
            double[][] palLin = new double[pal.Length][];   // real ribbon colors in linear light (how dots add up)
            for (int i = 0; i < pal.Length; i++) palLin[i] = Lin3(pal[i]);
            for (int i = 0; i < n; i++)
            {
                int rgb = (px[i * 3 + 2] << 16) | (px[i * 3 + 1] << 8) | px[i * 3];
                int mi;
                if (!memo.TryGetValue(rgb, out mi))
                {
                    int k = PickRibbon(rgb, pal, outPal, ml), k2 = k;
                    double f = 0;
                    if (o.MixInks && Chromatic(rgb) && !(k == 0 && Chromatic(pal[0])))
                    {
                        // dot shares that reproduce the color (see SolveMix)
                        float[] sm = SolveMix(rgb, pal, outPal, k, black, palLin);
                        mi = mixes.Count;
                        mixes.Add(sm);
                        memo[rgb] = mi;
                        float[] mz = mixes[mi];
                        inkOf[i] = (int)mz[0]; ink2[i] = (int)mz[1]; frac[i] = mz[2]; cov[i] = mz[3]; kfrac[i] = mz[4];
                        continue;
                    }
                    // colorful pixels are mixed from the neighbouring ribbons (also colors no single ribbon is near,
                    // e.g. purple or cyan) - but a color that matches the foil stays unprinted
                    if (o.MixInks && Chromatic(rgb) && !(k == 0 && Chromatic(pal[0]))) { MixPair(rgb, pal, outPal, ref k, out k2, out f); k2 = f > 0 ? k2 : k; }
                    int mixRgb = f <= 0 ? pal[k] : Blend(pal[k], pal[k2], f);
                    double t = k > 0 ? CoverageOf(rgb, mixRgb, o.Material) : 0;
                    double ks = 0;
                    if (o.MixInks && black > 0 && k > 0 && k != black && Chromatic(pal[k]) && Chromatic(rgb))
                    {
                        double a, b;
                        Barycentric(rgb, o.Material, mixRgb, pal[black], out a, out b);
                        double cv = 1 - a;                           // printed share: color + black
                        double raw = cv > 0 ? (1 - a - b) / cv : 0;
                        const double snapLo = BlackMixStart, snapHi = 0.9;    // only clearly darker tones get black dots
                        if (raw > snapLo)
                        {
                            ks = raw >= snapHi ? 1 : (raw - snapLo) / (snapHi - snapLo);
                            t = cv;
                        }
                    }
                    mi = mixes.Count;
                    mixes.Add(new float[] { k, k2, (float)f, (float)(t * 255.0), (float)ks });
                    memo[rgb] = mi;
                }
                float[] mx = mixes[mi];
                inkOf[i] = (int)mx[0]; ink2[i] = (int)mx[1]; frac[i] = mx[2]; cov[i] = mx[3]; kfrac[i] = mx[4];
            }

            int detail = Math.Max(1, Math.Min(5, o.Detail));
            if (detail < 5)
            {
                // tidy the ribbon choice (single pixels choosing a different ribbon = colored specks)
                int[] before = inkOf;
                for (int p = 0; p < (detail <= 2 ? 2 : 1); p++) inkOf = MajorityFilter(inkOf, w, h, pal.Length);
                for (int i = 0; i < n; i++)
                {
                    if (inkOf[i] == before[i]) continue;
                    // with mixing, color-to-color transitions are handled by the mix: keep the pixel's own choice
                    if (o.MixInks && before[i] > 0 && inkOf[i] > 0 && Chromatic(pal[before[i]]) && Chromatic(pal[inkOf[i]]))
                    { inkOf[i] = before[i]; continue; }
                    int rgb = (px[i * 3 + 2] << 16) | (px[i * 3 + 1] << 8) | px[i * 3];
                    ink2[i] = inkOf[i]; frac[i] = 0; kfrac[i] = 0;
                    cov[i] = inkOf[i] == 0 ? 0 : (float)(CoverageOf(rgb, pal[inkOf[i]], o.Material) * 255.0);
                }
            }
            bool[] hard = Dithering.Prepare(cov, w, h, detail);

            // threshold slider: 128 = neutral, higher = more ink
            float bias = Math.Max(1, Math.Min(254, o.Threshold)) - 128;
            bool[] active = new bool[n];
            for (int i = 0; i < n; i++) active[i] = inkOf[i] > 0;   // material areas: no ink, no error passed on
            bool[] print = Dithering.Run(cov, active, hard, w, h, o.Dither, bias, o.PrinterDpi, detail);
            byte[] choice = o.MixInks ? Dithering.Split(frac, kfrac, print, cov, hard, w, h, o.Dither, bias, o.PrinterDpi, detail) : null;
            int[] lab = new int[n];
            for (int i = 0; i < n; i++)
            {
                if (!print[i]) continue;
                int c = choice == null ? 0 : choice[i];
                lab[i] = c == 2 ? black : c == 1 ? ink2[i] : inkOf[i];
            }

            Segmentation seg = new Segmentation();
            seg.Width = w; seg.Height = h; seg.Labels = lab; seg.Palette = outPal; seg.Names = names; seg.PaperIndex = 0;
            seg.Count = new int[pal.Length];
            for (int i = 0; i < n; i++) seg.Count[lab[i]]++;
            return seg;
        }

        // In-between hues: the two ribbons on either side of the pixel's hue and the share of the second one.
        // Orange from red + yellow, purple/magenta from red + blue, cyan/turquoise from blue + green.
        // Hues are compared in OKLab (computed from sRGB), which matches how people see color: there purple lies
        // between red and blue, and sky blue lies much closer to blue than to green.
        // The share is chosen so that the dot mix (average color of the dots) has the pixel's hue.
        // Shares close to 0 or 1 snap to one ribbon: flat areas with slight color noise get no stray dots, and for
        // ribbons far apart in hue (blue/green, blue/red) a wider zone stays pure, so light blue stays blue.
        const double MaxMixGap = 180;

        static void MixPair(int rgb, int[] pal, int[] pure, ref int k, out int k2, out double f)
        {
            int nb, na; double gap, pos;
            MixPair(rgb, pal, pure, ref k, out k2, out f, out nb, out na, out gap, out pos);
        }

        // also reports the two neighbouring ribbons, their hue gap and where the color lies between them (0..1,
        // measured from the edges of the ribbons' own hue ranges)
        static void MixPair(int rgb, int[] pal, int[] pure, ref int k, out int k2, out double f, out int nbOut, out int naOut, out double gapOut, out double posOut)
        {
            k2 = k; f = 0; nbOut = -1; naOut = -1; gapOut = 0; posOut = 0;
            double hue = OkHue(rgb);
            int below = -1, above = -1; double db = 999, da = 999;
            for (int i = 1; i < pal.Length; i++)
            {
                if (!Chromatic(pal[i]) && !Chromatic(pure[i])) continue;
                double h1 = OkHue(pure[i]), h2 = OkHue(pal[i]);
                if (InArc(hue, h1, h2)) { k = i; return; }        // inside the ribbon's own hue range: that ribbon alone
                double up = Math.Min(Up(hue, h1), Up(hue, h2));    // how far the ribbon lies above the pixel's hue
                double down = Math.Min(Up(h1, hue), Up(h2, hue));  // ... and below it
                if (up < da) { da = up; above = i; }
                if (down < db) { db = down; below = i; }
            }
            if (below < 0 || above < 0 || below == above) return;
            double gap = da + db;
            nbOut = below; naOut = above; gapOut = gap; posOut = gap > 0 ? db / gap : 0;
            if (gap > MaxMixGap || gap <= 0) return;
            // s = share of "above" whose dot mix (real ribbon colors) has the pixel's hue
            double lookB = OkHue(pal[below]), edgeB = hue - db;
            double s = MatchShare(pal[below], pal[above], Up(lookB, hue));
            double share;
            if (gap <= 85)
            {
                // close ribbons (red/orange/ocher/yellow/green; red-yellow are 81 degrees apart): shares near 0 or 1
                // snap to one ribbon, so flat areas with slight color noise get no stray dots
                const double snap = 0.12;
                share = (s - snap) / (1 - 2 * snap);
            }
            else
            {
                // ribbons far apart (blue to the teal green ribbon 88, blue-red 125 degrees): 42 degrees next to each
                // ribbon stay pure - light blue and sky blue stay blue, violet stays blue, pink stays red, cyan and
                // turquoise go to the teal green ribbon; purple/magenta mix red + blue.
                // The share is rescaled so it runs smoothly from 0 to 1 across the mixing zone (no jump at its edges).
                // (V2.8: next to the green ribbon only 22 degrees, so cyan/turquoise become green + blue and the
                // green-blue transition is about twice as wide; blue and red keep 42 - light blue stays blue)
                double snapLo = Math.Min(0.49, PureZone(pal[below]) / gap), snapHi = Math.Min(0.49, PureZone(pal[above]) / gap);
                double t = db / gap;                          // position of the pixel's hue between the two ribbons
                if (t <= snapLo) { k = below; return; }
                if (t >= 1 - snapHi) { k = above; return; }
                double sLo = MatchShare(pal[below], pal[above], Up(lookB, edgeB + snapLo * gap));
                double sHi = MatchShare(pal[below], pal[above], Up(lookB, edgeB + (1 - snapHi) * gap));
                share = sHi > sLo ? (s - sLo) / (sHi - sLo) : t;
            }
            if (share <= 0) { k = below; return; }
            if (share >= 1) { k = above; return; }
            k = below; k2 = above; f = share;
        }

        // ---------- physical dot mixing ----------
        // Seen from a distance the dots blend: the color of an area is the AVERAGE of its dots' colors in linear
        // light (dot area coverage; Neugebauer model without dot gain). For every color:
        //  1. Hue: the two neighbouring ribbons (MixPair rules: light blue stays blue, purple = red + blue, ...)
        //     and their share s, so that their mix Q has the color's hue. Q is the most colorful printable
        //     color of that hue ("cusp").
        //  2. Gamut mapping: printable at that hue is the triangle foil - Q - black. A color outside (much more
        //     vivid than any ribbon, e.g. pure screen colors) is moved smoothly onto the triangle, toward a grey of
        //     Q's lightness (as in print color management): vivid colors become solid Q, light ones Q + foil,
        //     dark ones Q + black. No jumps, so gradients stay smooth.
        //  3. Exact shares of foil, Q (split into the two ribbons by s) and black for the mapped color.
        //  Black dots depend on how much DARKER (OKLab lightness) the color is than the ribbon mix Q: none up to
        //  BlackFadeLo (safety colors like RAL 3001 / 5005 / 6032 are up to 0.14 darker than the order-sheet
        //  swatches and must print solid), the full needed share from BlackFadeHi on (dark red, navy, dark brown).
        //  Shares below MinShare are dropped (single stray dots: pure red with 3 % white specks, or a few black
        //  dots in orange) - thermal transfer does not print isolated dots reliably anyway.
        const double BlackFadeLo = 0.15, BlackFadeHi = 0.25, ShareSnap = 0.06, MinShare = 0.04;

        // returns {ink, ink2, share of ink2 among the colored dots, coverage 0..255, share of black among printed}
        static float[] SolveMix(int rgb, int[] pal, int[] pure, int k, int black, double[][] palLin)
        {
            int km = k, k2m, nb, na; double fm, gap, pos;
            MixPair(rgb, pal, pure, ref km, out k2m, out fm, out nb, out na, out gap, out pos);
            int a = km, b = -1; double s = 0;
            if (nb > 0 && na > 0 && nb != na)
            {
                if (gap <= 85)
                {
                    // close ribbons: share by hue in linear light, with a small snap at both ends (no stray dots
                    // in flat areas with slight color noise), rescaled so it still runs smoothly from 0 to 1
                    a = nb; b = na;
                    // the color's place between the two ribbons' hue ranges, carried over to the real ribbon
                    // colors: s runs from 0 at ribbon A's range to 1 at B's (no jump at the range edges)
                    double ha = OkHue3(palLin[a]), hb = OkHue3(palLin[b]);
                    s = MatchShareLin(palLin[a], palLin[b], ha + pos * Up(ha, hb));
                    s = Math.Max(0, Math.Min(1, (s - ShareSnap) / (1 - 2 * ShareSnap)));
                }
                else if (fm > 0) { a = km; b = k2m; s = fm; }   // far apart: the rule's smoothly rescaled share
            }
            if (a <= 0) return new float[] { 0, 0, 0, 0, 0 };
            if (b <= 0) s = 0;
            double[] P = palLin[0], Q = b > 0 ? Mix3(palLin[a], palLin[b], s) : palLin[a];
            bool useBlack = black > 0 && a != black && b != black && Chromatic(pal[a]);
            double[] K = useBlack ? palLin[black] : null;

            // 2. gamut mapping in the color's hue plane (OKLab: lightness L, chroma along the color's hue)
            double[] T = Lin3(rgb), Lt = OkLab3(T);
            double ct = Math.Sqrt(Lt[1] * Lt[1] + Lt[2] * Lt[2]);
            double[] Lp = OkLab3(P), Lq = OkLab3(Q);
            // the hue plane is Q's: where a ribbon's pure zone applies (e.g. violet -> blue) the color is taken
            // as that ribbon's hue with its own lightness and colorfulness
            double cq = Math.Sqrt(Lq[1] * Lq[1] + Lq[2] * Lq[2]);
            double ux = cq > 1e-9 ? Lq[1] / cq : 1, uy = cq > 1e-9 ? Lq[2] / cq : 0;
            double px = Lp[0], py = Lp[1] * ux + Lp[2] * uy, qx = Lq[0], qy = Lq[1] * ux + Lq[2] * uy;
            double kx = 0, ky = 0;
            if (K != null) { double[] Lk = OkLab3(K); kx = Lk[0]; ky = Lk[1] * ux + Lk[2] * uy; }
            else { kx = qx; ky = qy; }
            double tx = Lt[0], ty = ct;
            // vivid colors LIGHTER than the ribbon keep their vividness rather than their lightness (perceptual
            // rendering): screen green 00FF00 or yellow FFFF00 print as solid ribbon, not ribbon + white gaps.
            // Pale colors (chroma well below the ribbon's) keep their exact lightness; darker colors are untouched.
            if (tx > qx && qy > 1e-6)
            {
                double r = ct / qy, v = Math.Max(0, Math.Min(1, (r - 0.25) / 0.75));   // full at the ribbon's own vividness, gentle below
                v = v * v * (3 - 2 * v);
                tx = qx + (tx - qx) * (1 - v);
            }
            T = OkLabToLin(tx, ty * ux, ty * uy);
            if (!InTriangle(tx, ty, px, py, qx, qy, kx, ky))
            {
                double ax = qx, ay = 0;                       // anchor: grey of Q's lightness
                double best = 1;
                best = Math.Min(best, SegHit(tx, ty, ax, ay, px, py, qx, qy));
                best = Math.Min(best, SegHit(tx, ty, ax, ay, qx, qy, kx, ky));
                best = Math.Min(best, SegHit(tx, ty, ax, ay, kx, ky, px, py));
                tx = tx + (ax - tx) * best; ty = ty + (ay - ty) * best;
                T = OkLabToLin(tx, ty * ux, ty * uy);
            }

            // 3. exact shares of foil, Q and black (least squares in linear light, all shares >= 0)
            List<double[]> Pts = new List<double[]>();
            Pts.Add(P); Pts.Add(Q); if (K != null) Pts.Add(K);
            double[] bestW = null; double bestErr = double.MaxValue;
            for (int mask = 1; mask < (1 << Pts.Count); mask++)
            {
                double[] wv = SolveSubset(Pts, mask, T);
                if (wv == null) continue;
                double err = 0;
                for (int c = 0; c < 3; c++)
                {
                    double v = -T[c];
                    for (int j = 0; j < Pts.Count; j++) v += wv[j] * Pts[j][c];
                    err += v * v;
                }
                if (err < bestErr - 1e-12) { bestErr = err; bestW = wv; }
            }
            if (bestW == null) return new float[] { a, a, 0, 0, 0 };
            double wP = bestW[0], wQ = bestW[1], wK = K != null ? bestW[2] : 0;
            if (wP < MinShare) wP = 0;                                    // nearly solid: solid
            double printedShare = 1 - wP;
            if (printedShare < MinShare) return new float[] { a, a, 0, 0, 0 };   // a few dots on foil: none
            double rawK = wK / printedShare, ks = 0;
            double darker = Lq[0] - Lt[0];                               // how much darker than the ribbon mix
            if (darker > BlackFadeLo) ks = rawK * Math.Min(1, (darker - BlackFadeLo) / (BlackFadeHi - BlackFadeLo));
            if (ks < MinShare) ks = 0;
            if (wQ <= 1e-6 || ks >= 1 - MinShare) return new float[] { black, black, 0, (float)(printedShare * 255.0), 0 };   // only black
            int ink = a, ink2 = b > 0 ? b : a; double share = b > 0 ? s : 0;
            if (share > 0.5) { ink = b; ink2 = a; share = 1 - share; }   // main ribbon = the larger share
            if (share < MinShare) { share = 0; ink2 = ink; }
            return new float[] { ink, ink2, (float)share, (float)(printedShare * 255.0), (float)ks };
        }

        // share s of b in a linear-light mix of a and b whose OKLab hue is 'hue' (hue moves steadily from a to b)
        static double MatchShareLin(double[] a, double[] b, double hue)
        {
            double ha = OkHue3(a), hb = OkHue3(b);
            double span = Up(ha, hb); bool fwd = span <= 180;
            if (!fwd) span = 360 - span;
            double target = fwd ? Up(ha, hue) : Up(hue, ha);
            if (target > 300) target = 0;
            double lo = 0, hi = 1;
            for (int it = 0; it < 20; it++)
            {
                double m = (lo + hi) / 2;
                double hm = OkHue3(Mix3(a, b, m));
                double d = fwd ? Up(ha, hm) : Up(hm, ha);
                if (d > 300) d = 0;
                if (d < target) lo = m; else hi = m;
            }
            return (lo + hi) / 2;
        }

        static double OkHue3(double[] lin)
        {
            double[] L = OkLab3(lin);
            double h = Math.Atan2(L[2], L[1]) * 180 / Math.PI;
            return h < 0 ? h + 360 : h;
        }

        static bool InTriangle(double x, double y, double ax, double ay, double bx, double by, double cx, double cy)
        {
            double d1 = (x - bx) * (ay - by) - (ax - bx) * (y - by);
            double d2 = (x - cx) * (by - cy) - (bx - cx) * (y - cy);
            double d3 = (x - ax) * (cy - ay) - (cx - ax) * (y - ay);
            bool neg = d1 < -1e-12 || d2 < -1e-12 || d3 < -1e-12, pos = d1 > 1e-12 || d2 > 1e-12 || d3 > 1e-12;
            return !(neg && pos);
        }

        // where (0..1) the line from t to anchor first crosses the segment e1-e2; 1 if it does not
        static double SegHit(double tx, double ty, double ax, double ay, double e1x, double e1y, double e2x, double e2y)
        {
            double dx = ax - tx, dy = ay - ty, ex = e2x - e1x, ey = e2y - e1y;
            double den = dx * ey - dy * ex;
            if (Math.Abs(den) < 1e-12) return 1;
            double u = ((e1x - tx) * ey - (e1y - ty) * ex) / den;    // along t -> anchor
            double v = ((e1x - tx) * dy - (e1y - ty) * dx) / den;    // along the edge
            if (u < 0 || u > 1 || v < -1e-9 || v > 1 + 1e-9) return 1;
            return u;
        }

        static double[] OkLabToLin(double L, double A, double B)
        {
            double l = L + 0.3963377774 * A + 0.2158037573 * B, m = L - 0.1055613458 * A - 0.0638541728 * B, s = L - 0.0894841775 * A - 1.2914855480 * B;
            l = l * l * l; m = m * m * m; s = s * s * s;
            return new double[] { Math.Max(0, 4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s),
                                  Math.Max(0, -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s),
                                  Math.Max(0, -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s) };
        }

        // least squares weights (sum 1) of the inks in 'mask' for target T; null if a weight would be negative
        static double[] SolveSubset(List<double[]> P, int mask, double[] T)
        {
            List<int> idx = new List<int>();
            for (int j = 0; j < P.Count; j++) if ((mask & (1 << j)) != 0) idx.Add(j);
            double[] w = new double[P.Count];
            int m = idx.Count;
            if (m == 1) { w[idx[0]] = 1; return w; }
            // w_last = 1 - sum(others): minimise |sum_j x_j (P_j - P_last) - (T - P_last)|^2
            int last = idx[m - 1], n = m - 1;
            double[,] A = new double[n, n + 1];
            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    double v = 0;
                    for (int d = 0; d < 3; d++) v += (P[idx[r]][d] - P[last][d]) * (P[idx[c]][d] - P[last][d]);
                    A[r, c] = v;
                }
                double rhs = 0;
                for (int d = 0; d < 3; d++) rhs += (P[idx[r]][d] - P[last][d]) * (T[d] - P[last][d]);
                A[r, n] = rhs;
            }
            // Gauss elimination with pivoting (n <= 3)
            for (int c = 0; c < n; c++)
            {
                int piv = c;
                for (int r = c + 1; r < n; r++) if (Math.Abs(A[r, c]) > Math.Abs(A[piv, c])) piv = r;
                if (Math.Abs(A[piv, c]) < 1e-12) return null;
                if (piv != c) for (int k = 0; k <= n; k++) { double t = A[c, k]; A[c, k] = A[piv, k]; A[piv, k] = t; }
                for (int r = 0; r < n; r++)
                {
                    if (r == c) continue;
                    double f = A[r, c] / A[c, c];
                    for (int k = c; k <= n; k++) A[r, k] -= f * A[c, k];
                }
            }
            double sum = 0;
            for (int r = 0; r < n; r++)
            {
                double x = A[r, n] / A[r, r];
                if (x < -1e-6) return null;
                w[idx[r]] = Math.Max(0, x); sum += w[idx[r]];
            }
            if (sum > 1 + 1e-6) return null;
            w[last] = Math.Max(0, 1 - sum);
            return w;
        }

        static double[] Lin3(int rgb) { return new double[] { SrgbToLinear((rgb >> 16) & 255), SrgbToLinear((rgb >> 8) & 255), SrgbToLinear(rgb & 255) }; }

        static double[] Mix3(double[] x, double[] y, double f) { return new double[] { x[0] * (1 - f) + y[0] * f, x[1] * (1 - f) + y[1] * f, x[2] * (1 - f) + y[2] * f }; }

        // OKLab (L, a, b) from linear RGB
        static double[] OkLab3(double[] c)
        {
            double l = Cbrt(0.4122214708 * c[0] + 0.5363325363 * c[1] + 0.0514459929 * c[2]);
            double m = Cbrt(0.2119034982 * c[0] + 0.6806995451 * c[1] + 0.1073969566 * c[2]);
            double s = Cbrt(0.0883024619 * c[0] + 0.2817188376 * c[1] + 0.6299787005 * c[2]);
            return new double[] { 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                                  1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                                  0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s };
        }

        // degrees next to a ribbon that stay pure when its neighbour is far away in hue
        static double PureZone(int look)
        {
            double h = OkHue(look);
            return h >= 100 && h <= 200 ? 22 : 42;   // green ribbon: narrow; blue, red: wide
        }

        // How many degrees 'to' lies above 'from' on the hue circle (0..360).
        static double Up(double from, double to)
        {
            double d = (to - from) % 360;
            return d < 0 ? d + 360 : d;
        }

        // Is hue h on the short arc between a and b?
        static bool InArc(double h, double a, double b)
        {
            double ab = Up(a, b);
            if (ab > 180) { double t = a; a = b; b = t; ab = 360 - ab; }
            return Up(a, h) <= ab;
        }

        // Hue distance from h to the arc between a and b (0 inside).
        static double ArcDist(double h, double a, double b)
        {
            if (InArc(h, a, b)) return 0;
            return Math.Min(Math.Min(Up(h, a), Up(a, h)), Math.Min(Up(h, b), Up(b, h)));
        }

        // Share m of ink b in a dot mix of a and b whose hue lies 'offset' degrees past a's hue (OKLab).
        // Binary search: the hue of the mix moves steadily from a to b.
        static double MatchShare(int a, int b, double offset)
        {
            double ha = OkHue(a), lo = 0, hi = 1;
            for (int it = 0; it < 18; it++)
            {
                double m = (lo + hi) / 2;
                double d = OkHue(Blend(a, b, m)) - ha; if (d < 0) d += 360;
                if (d > 300) d = 0;                               // rounding just below the start hue
                if (d < offset) lo = m; else hi = m;
            }
            return (lo + hi) / 2;
        }

        // Hue angle (0..360) in OKLab, computed from sRGB. OKLab is a perceptual color space like CIELAB but
        // more even, especially for blues: sky blue lies close to blue, cyan halfway between green and blue,
        // purple halfway between blue and red.
        static double OkHue(int rgb)
        {
            double r = SrgbToLinear((rgb >> 16) & 255), g = SrgbToLinear((rgb >> 8) & 255), b = SrgbToLinear(rgb & 255);
            double l = Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
            double m = Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
            double s = Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
            double A = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
            double B = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
            double h = Math.Atan2(B, A) * 180 / Math.PI;
            return h < 0 ? h + 360 : h;
        }

        static double Cbrt(double v) { return v < 0 ? -Math.Pow(-v, 1.0 / 3) : Math.Pow(v, 1.0 / 3); }

        static double SrgbToLinear(int c)
        {
            double v = c / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        // Weights (a for material, b for ink, rest black) of the mix of material, ink and black that comes
        // closest to the color (least squares inside the triangle).
        static void Barycentric(int rgb, int material, int ink, int black, out double a, out double b)
        {
            double[] C = Rgb3(rgb), M = Rgb3(material), I = Rgb3(ink), K = Rgb3(black);
            double[] u = Sub3(M, K), v = Sub3(I, K), d = Sub3(C, K);
            double uu = Dot3(u, u), uv = Dot3(u, v), vv = Dot3(v, v), ud = Dot3(u, d), vd = Dot3(v, d);
            double det = uu * vv - uv * uv;
            if (det > 1e-9)
            {
                a = (ud * vv - vd * uv) / det; b = (vd * uu - ud * uv) / det;
                if (a >= 0 && b >= 0 && a + b <= 1) return;
            }
            // outside the triangle: best point on its edges
            double bestErr = double.MaxValue; a = 0; b = 0;
            double t;
            t = uu > 0 ? Math.Max(0, Math.Min(1, ud / uu)) : 0; TryEdge(C, M, I, K, t, 0, ref a, ref b, ref bestErr);   // black..material
            t = vv > 0 ? Math.Max(0, Math.Min(1, vd / vv)) : 0; TryEdge(C, M, I, K, 0, t, ref a, ref b, ref bestErr);   // black..ink
            double[] mi = Sub3(I, M), cm = Sub3(C, M);
            double mm = Dot3(mi, mi);
            t = mm > 0 ? Math.Max(0, Math.Min(1, Dot3(cm, mi) / mm)) : 0; TryEdge(C, M, I, K, 1 - t, t, ref a, ref b, ref bestErr); // material..ink
        }

        static void TryEdge(double[] C, double[] M, double[] I, double[] K, double wa, double wb, ref double a, ref double b, ref double bestErr)
        {
            double wk = 1 - wa - wb, err = 0;
            for (int c = 0; c < 3; c++) { double e = wa * M[c] + wb * I[c] + wk * K[c] - C[c]; err += e * e; }
            if (err < bestErr) { bestErr = err; a = wa; b = wb; }
        }

        static double[] Rgb3(int c) { return new double[] { (c >> 16) & 255, (c >> 8) & 255, c & 255 }; }
        static double[] Sub3(double[] x, double[] y) { return new double[] { x[0] - y[0], x[1] - y[1], x[2] - y[2] }; }
        static double Dot3(double[] x, double[] y) { return x[0] * y[0] + x[1] * y[1] + x[2] * y[2]; }

        static int Blend(int a, int b, double f)
        {
            int r = (int)Math.Round(((a >> 16) & 255) * (1 - f) + ((b >> 16) & 255) * f);
            int g = (int)Math.Round(((a >> 8) & 255) * (1 - f) + ((b >> 8) & 255) * f);
            int bl = (int)Math.Round((a & 255) * (1 - f) + (b & 255) * f);
            return (r << 16) | (g << 8) | bl;
        }

        // How far a color lies from the material toward the ribbon color (0..1).
        static double CoverageOf(int rgb, int ink, int material)
        {
            int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
            int mr = (material >> 16) & 255, mg = (material >> 8) & 255, mb = material & 255;
            double vx = ((ink >> 16) & 255) - mr, vy = ((ink >> 8) & 255) - mg, vz = (ink & 255) - mb;
            double len2 = vx * vx + vy * vy + vz * vz;
            if (len2 <= 0) return 0;
            double t = ((r - mr) * vx + (g - mg) * vy + (b - mb) * vz) / len2;
            return t < 0 ? 0 : t > 1 ? 1 : t;
        }

        // Which ribbon a color is made of: colorful -> closest hue (within 45 degrees; may be the material itself),
        // neutral -> darkest neutral ribbon if darker than the material, lightest if lighter. 0 = material.
        static int PickRibbon(int rgb, int[] pal, int[] pure, int materialLuma)
        {
            int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
            if (Chromatic(rgb))
            {
                int best = ClosestHue(rgb, pal, pure);
                if (best >= 0) return best;
            }
            int l = Luma(r, g, b);
            int pick = 0, pl = l < materialLuma ? 256 : -1;
            for (int i = 1; i < pal.Length; i++)
            {
                if (Chromatic(pal[i])) continue;
                int il = LumaOf(pal[i]);
                if (l < materialLuma && il < materialLuma && il < pl) { pl = il; pick = i; }
                if (l > materialLuma && il > materialLuma && il > pl) { pl = il; pick = i; }
            }
            return pick;
        }

        // Colorful pixel -> the colorful candidate with the closest hue (within 45 degrees), -1 if none.
        // When several candidates have a similar hue (e.g. orange, ocher, yellow, gold) the one whose lighter
        // and darker variants come closest to the pixel wins: golden yellow -> yellow, dark gold -> ocher.
        // pal = the ribbons' real colors (Look), pure = their WMF colors. A ribbon whose real color differs from its
        // pure color (e.g. the teal green ribbon vs. screen green) covers all hues in between.
        static int ClosestHue(int rgb, int[] pal, int[] pure)
        {
            double hue = Hue((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            double[] diff = new double[pal.Length];
            double bd = 46; int best = -1;
            for (int i = 0; i < pal.Length; i++)
            {
                diff[i] = 999;
                if (!Chromatic(pal[i]) && !Chromatic(pure[i])) continue;
                double d = ArcDist(hue, Hue((pure[i] >> 16) & 255, (pure[i] >> 8) & 255, pure[i] & 255),
                                        Hue((pal[i] >> 16) & 255, (pal[i] >> 8) & 255, pal[i] & 255));
                diff[i] = d;
                if (d < bd) { bd = d; best = i; }
            }
            if (best < 0) return -1;
            double limit = Math.Min(45, bd + 25);
            // several candidates: if one is clearly closer in perceived hue (OKLab), it wins (sky blue -> blue, not
            // the teal green ribbon); otherwise the lighter/darker variants decide (golden yellow -> yellow, dark gold -> ocher)
            double okHue = OkHue(rgb), ok1 = 999, ok2 = 999; int okBest = best, count = 0;
            bool ranged = false;   // only when a ribbon with a separate real color (the teal green) competes
            for (int i = 0; i < pal.Length; i++)
            {
                if (diff[i] > limit) continue;
                count++;
                if (pal[i] != pure[i]) ranged = true;
                double d = ArcDist(okHue, OkHue(pure[i]), OkHue(pal[i]));
                if (d < ok1) { ok2 = ok1; ok1 = d; okBest = i; } else if (d < ok2) ok2 = d;
            }
            if (count <= 1) return best;
            if (ranged && ok2 - ok1 > 8) return okBest;
            int pick = best; double pd = double.MaxValue;
            for (int i = 0; i < pal.Length; i++)
            {
                if (diff[i] > limit) continue;
                double d = Math.Min(MixDistance(rgb, pal[i]), MixDistance(rgb, pure[i]));
                if (d < pd - 1e-9) { pd = d; pick = i; }
            }
            return pick;
        }

        // Distance from a color to the nearest mix of the ink with white and black (tints and shades).
        static double MixDistance(int rgb, int ink)
        {
            double r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
            double ir = (ink >> 16) & 255, ig = (ink >> 8) & 255, ib = ink & 255;
            double best = double.MaxValue;
            for (int si = 0; si <= 20; si++)          // share of ink
                for (int wi = 0; wi <= 20 - si; wi++) // share of white, the rest is black
                {
                    double s = si / 20.0, w = wi / 20.0 * 255;
                    double dr = s * ir + w - r, dg = s * ig + w - g, db = s * ib + w - b;
                    double d = dr * dr + dg * dg + db * db;
                    if (d < best) best = d;
                }
            return best;
        }

        // Spot output: every ribbon color covers only its own areas (no overlaps), material areas stay empty.
        // Dithered ribbon colors as vector shapes: every dot (or run of touching dots) becomes an exact square /
        // pixel outline in its ribbon color. Lets Lighthouse separate the colors like with its own clipart.
        // ---------- helpers for vector input (VectorCompose): same color decisions as for pictures ----------

        // Ribbon palette: [0] = material (not printed), then the usable ribbons.
        // look = how the ribbons really look (used for matching), pure = colors written into the WMF.
        public static void InkPalette(ConvertOptions o, out int[] look, out int[] pure, out string[] names)
        {
            List<Ink> inks = new List<Ink>();
            foreach (Ink ink in o.Inks)
            {
                if (Ink.SameAsMaterial(ink, o.Material)) continue;
                bool dup = false;
                foreach (Ink e in inks) if (e.Rgb == ink.Rgb) dup = true;
                if (!dup) inks.Add(ink);
            }
            look = new int[inks.Count + 1]; pure = new int[inks.Count + 1]; names = new string[inks.Count + 1];
            look[0] = pure[0] = o.Material; names[0] = "material";
            for (int i = 0; i < inks.Count; i++) { look[i + 1] = inks[i].Look; pure[i + 1] = inks[i].Rgb; names[i + 1] = inks[i].Name; }
        }

        // "Scharfe Flächen": the palette entry a solid color prints with (0 = material, not printed).
        public static int SpotInkOf(int rgb, int[] look, int[] pure, int threshold)
        {
            return MapToInk(rgb, look, pure, threshold);
        }

        // "Mit Abstufungen": true if a solid color prints as one full ribbon area (no dots); ink = palette index
        // (0 = material, nothing to print). False: the color needs dots (lighter tint, mix of two ribbons, black dots).
        public static bool SolidRibbon(int rgb, int[] look, int[] pure, ConvertOptions o, out int ink)
        {
            int ml = LumaOf(o.Material);
            int k = PickRibbon(rgb, look, pure, ml), k2 = k;
            double f = 0;
            if (o.MixInks && Chromatic(rgb) && !(k == 0 && Chromatic(look[0]))) MixPair(rgb, look, pure, ref k, out k2, out f);
            ink = k;
            if (k == 0) return true;
            if (f > 0) return false;
            double t = CoverageOf(rgb, look[k], o.Material);
            int black = -1;
            for (int i = 1; i < look.Length; i++)
                if (!Chromatic(look[i]) && LumaOf(look[i]) < 64 && (black < 0 || LumaOf(look[i]) < LumaOf(look[black]))) black = i;
            if (black > 0 && ml - LumaOf(look[black]) < 100) black = -1;
            if (o.MixInks && black > 0 && k != black && Chromatic(look[k]) && Chromatic(rgb))
            {
                double a, b;
                Barycentric(rgb, o.Material, look[k], look[black], out a, out b);
                double cv = 1 - a, raw = cv > 0 ? (1 - a - b) / cv : 0;
                if (raw > BlackMixStart) return false;   // dark tone: black dots mixed in
            }
            // same tone limit the dithering uses: nearly full coverage prints solid
            int detail = Math.Max(1, Math.Min(5, o.Detail));
            double[] his = { 0.78, 0.84, 0.88, 0.94, 0.985 };
            float bias = Math.Max(1, Math.Min(254, o.Threshold)) - 128;
            return t * 255 + bias >= his[detail - 1] * 255;
        }

        public static int LumaRgb(int rgb) { return LumaOf(rgb); }

        public static VectorImage KnockoutExact(Segmentation s)
        {
            bool old = exactOutlines;
            exactOutlines = true;
            try { return Knockout(s); }
            finally { exactOutlines = old; }
        }

        public static VectorImage Knockout(Segmentation s)
        {
            int w = s.Width, h = s.Height, n = w * h;
            List<int> labels = new List<int>();
            for (int c = 0; c < s.Palette.Length; c++) if (c != s.PaperIndex && s.Count[c] > 0) labels.Add(c);
            labels.Sort(delegate(int a, int b) { return s.Count[b].CompareTo(s.Count[a]); });
            VectorImage v = new VectorImage();
            v.Width = w; v.Height = h;
            v.NoBackground = true;
            v.Colors = new int[labels.Count + 1];
            v.Colors[0] = s.PaperIndex >= 0 ? s.Palette[s.PaperIndex] : 0xFFFFFF;
            v.Layers = new List<List<int[]>>[labels.Count + 1];
            byte[] mask = new byte[n];
            int[] comp = new int[n], buf = new int[n];
            for (int li = 0; li < labels.Count; li++)
            {
                int c = labels[li];
                for (int i = 0; i < n; i++) mask[i] = (byte)(s.Labels[i] == c ? 1 : 0);
                int pts;
                v.Colors[li + 1] = s.Palette[c];
                v.Layers[li + 1] = exactOutlines ? TraceBanded(mask, w, h, out pts) : TraceMask(mask, w, h, comp, buf, out pts);
                v.PointCount += pts;
                v.ShapeCount += v.Layers[li + 1].Count;
            }
            return v;
        }

        static double Hue(int r, int g, int b)
        {
            int max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double c = max - min;
            if (c == 0) return 0;
            double hh;
            if (max == r) hh = ((g - b) / c) % 6;
            else if (max == g) hh = (b - r) / c + 2;
            else hh = (r - g) / c + 4;
            hh *= 60;
            if (hh < 0) hh += 360;
            return hh;
        }

        // One file per ink: only that ink's own pixels, no background (all files share the same frame).
        // Filled solid black: label software prints a picture in the one ribbon color assigned to it, and solid
        // black converts cleanly (a red or white fill would be dithered or vanish). The file name says the ribbon.
        public static VectorImage Single(Segmentation s, int label)
        {
            int w = s.Width, h = s.Height, n = w * h;
            byte[] mask = new byte[n];
            for (int i = 0; i < n; i++) mask[i] = (byte)(s.Labels[i] == label ? 1 : 0);
            VectorImage v = new VectorImage();
            v.Width = w; v.Height = h;
            v.NoBackground = true;
            v.Colors = new int[] { 0x000000, 0x000000 };
            v.Layers = new List<List<int[]>>[2];
            int pts;
            v.Layers[1] = TraceMask(mask, w, h, new int[n], new int[n], out pts);
            v.PointCount = pts;
            v.ShapeCount = v.Layers[1].Count;
            return v;
        }

        public static VectorImage Stacked(Segmentation s, bool invert)
        {
            int w = s.Width, h = s.Height, n = w * h;
            int[] pal = s.Palette, lab = s.Labels, count = s.Count;
            // Order colors by area, biggest first (it becomes the background).
            List<int> order = new List<int>();
            for (int c = 0; c < pal.Length; c++) if (count[c] > 0) order.Add(c);
            order.Sort(delegate(int a, int b) { return count[b].CompareTo(count[a]); });
            int[] rank = new int[pal.Length];
            for (int i = 0; i < order.Count; i++) rank[order[i]] = i;

            VectorImage v = new VectorImage();
            v.Width = w; v.Height = h;
            v.Colors = new int[order.Count];
            for (int i = 0; i < order.Count; i++) v.Colors[i] = invert ? (0xFFFFFF ^ pal[order[i]]) : pal[order[i]];
            v.Layers = new List<List<int[]>>[order.Count];
            v.ShapeCount = 1; v.PointCount = 4;   // background rectangle

            byte[] mask = new byte[n];
            int[] comp = new int[n];
            int[] buf = new int[n];
            for (int li = 1; li < order.Count; li++)
            {
                for (int i = 0; i < n; i++) mask[i] = (byte)(rank[lab[i]] >= li ? 1 : 0);
                int pts;
                v.Layers[li] = TraceMask(mask, w, h, comp, buf, out pts);
                v.PointCount += pts;
                v.ShapeCount += v.Layers[li].Count;
            }
            return v;
        }

        static byte[] ReadRgb(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            byte[] px = new byte[(long)w * h * 3];
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), px, y * w * 3, w * 3);
            }
            finally { bmp.UnlockBits(bd); }
            return px;
        }

        // ---------- Color reduction ----------

        static int[] KMeans(byte[] px, int n, int k)
        {
            int step = Math.Max(1, n / 80000);
            int m = (n + step - 1) / step;
            int[] sr = new int[m], sg = new int[m], sb = new int[m];
            for (int i = 0, j = 0; j < m; i += step, j++) { sb[j] = px[i * 3]; sg[j] = px[i * 3 + 1]; sr[j] = px[i * 3 + 2]; }

            Random rnd = new Random(12345);   // fixed seed: same image -> same result
            double[] cr = new double[k], cg = new double[k], cb = new double[k];
            int first = rnd.Next(m);
            cr[0] = sr[first]; cg[0] = sg[first]; cb[0] = sb[first];
            double[] d2 = new double[m];
            for (int j = 0; j < m; j++) d2[j] = Sq(sr[j] - cr[0]) + Sq(sg[j] - cg[0]) + Sq(sb[j] - cb[0]);
            int kk = 1;
            for (; kk < k; kk++)   // k-means++ seeding
            {
                double sum = 0;
                for (int j = 0; j < m; j++) sum += d2[j];
                if (sum <= 0) break;
                double r = rnd.NextDouble() * sum, acc = 0;
                int pick = m - 1;
                for (int j = 0; j < m; j++) { acc += d2[j]; if (acc >= r) { pick = j; break; } }
                cr[kk] = sr[pick]; cg[kk] = sg[pick]; cb[kk] = sb[pick];
                for (int j = 0; j < m; j++)
                {
                    double d = Sq(sr[j] - cr[kk]) + Sq(sg[j] - cg[kk]) + Sq(sb[j] - cb[kk]);
                    if (d < d2[j]) d2[j] = d;
                }
            }
            k = kk;

            int[] asg = new int[m];
            double[] tr = new double[k], tg = new double[k], tb = new double[k];
            int[] tc = new int[k];
            for (int iter = 0; iter < 30; iter++)
            {
                bool changed = false;
                Array.Clear(tr, 0, k); Array.Clear(tg, 0, k); Array.Clear(tb, 0, k); Array.Clear(tc, 0, k);
                for (int j = 0; j < m; j++)
                {
                    int best = 0; double bd = double.MaxValue;
                    for (int c = 0; c < k; c++)
                    {
                        double d = Sq(sr[j] - cr[c]) + Sq(sg[j] - cg[c]) + Sq(sb[j] - cb[c]);
                        if (d < bd) { bd = d; best = c; }
                    }
                    if (asg[j] != best || iter == 0) { changed = true; asg[j] = best; }
                    tr[best] += sr[j]; tg[best] += sg[j]; tb[best] += sb[j]; tc[best]++;
                }
                for (int c = 0; c < k; c++)
                    if (tc[c] > 0) { cr[c] = tr[c] / tc[c]; cg[c] = tg[c] / tc[c]; cb[c] = tb[c] / tc[c]; }
                if (!changed) break;
            }

            // Snap near-black / near-white to pure black / white, and merge near-duplicates.
            List<int> cols = new List<int>();
            for (int c = 0; c < k; c++)
            {
                int r = (int)Math.Round(cr[c]), g = (int)Math.Round(cg[c]), b = (int)Math.Round(cb[c]);
                if (r <= 30 && g <= 30 && b <= 30) { r = g = b = 0; }
                else if (r >= 235 && g >= 235 && b >= 235) { r = g = b = 255; }
                bool dup = false;
                foreach (int e in cols)
                    if (Sq(((e >> 16) & 255) - r) + Sq(((e >> 8) & 255) - g) + Sq((e & 255) - b) < 144) { dup = true; break; }
                if (!dup) cols.Add((r << 16) | (g << 8) | b);
            }
            return cols.ToArray();
        }

        static double Sq(double v) { return v * v; }

        static void Assign(byte[] px, int n, int[] pal, int[] lab)
        {
            int k = pal.Length;
            int[] pr = new int[k], pg = new int[k], pb = new int[k];
            for (int c = 0; c < k; c++) { pr[c] = (pal[c] >> 16) & 255; pg[c] = (pal[c] >> 8) & 255; pb[c] = pal[c] & 255; }
            for (int i = 0; i < n; i++)
            {
                int b = px[i * 3], g = px[i * 3 + 1], r = px[i * 3 + 2];
                int best = 0, bd = int.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    int dr = r - pr[c], dg = g - pg[c], db = b - pb[c];
                    int d = dr * dr + dg * dg + db * db;
                    if (d < bd) { bd = d; best = c; }
                }
                lab[i] = best;
            }
        }

        // An anti-aliased pixel between two colors A and B (e.g. grey between black text and white paper)
        // gets assigned to whatever palette color is closest - often a third color, which would trace as a
        // thin rim. If two different other colors are nearby and the pixel lies on the color line between
        // them, give it to the nearer of the two.
        static int[] CleanEdges(byte[] px, int w, int h, int[] pal, int[] lab)
        {
            int k = pal.Length;
            int[] pr = new int[k], pg = new int[k], pb = new int[k];
            for (int c = 0; c < k; c++) { pr[c] = (pal[c] >> 16) & 255; pg[c] = (pal[c] >> 8) & 255; pb[c] = pal[c] & 255; }
            int[] outL = (int[])lab.Clone();
            int[] others = new int[k];
            int[] stamp = new int[k];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, g0 = lab[i];
                    bool edge = false; int same3 = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int yy = y + dy; if (yy < 0 || yy >= h) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx; if (xx < 0 || xx >= w) continue;
                            if (lab[yy * w + xx] != g0) edge = true; else same3++;
                        }
                    }
                    if (!edge) continue;
                    int no = 0;
                    for (int dy = -2; dy <= 2; dy++)
                    {
                        int yy = y + dy; if (yy < 0 || yy >= h) continue;
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int xx = x + dx; if (xx < 0 || xx >= w) continue;
                            int l = lab[yy * w + xx];
                            if (l != g0 && stamp[l] != i + 1) { stamp[l] = i + 1; others[no++] = l; }
                        }
                    }
                    if (no < 2) continue;
                    int R = px[i * 3 + 2], G = px[i * 3 + 1], B = px[i * 3];
                    double dG = Sq(R - pr[g0]) + Sq(G - pg[g0]) + Sq(B - pb[g0]);
                    double best = double.MaxValue; int bestL = g0;
                    for (int a = 0; a < no; a++)
                    {
                        for (int b = a + 1; b < no; b++)
                        {
                            int la = others[a], lb = others[b];
                            double vx = pr[lb] - pr[la], vy = pg[lb] - pg[la], vz = pb[lb] - pb[la];
                            double len2 = vx * vx + vy * vy + vz * vz;
                            if (len2 <= 0) continue;
                            double t = ((R - pr[la]) * vx + (G - pg[la]) * vy + (B - pb[la]) * vz) / len2;
                            if (t < 0) t = 0; else if (t > 1) t = 1;
                            double d = Sq(R - (pr[la] + t * vx)) + Sq(G - (pg[la] + t * vy)) + Sq(B - (pb[la] + t * vz));
                            if (d < best) { best = d; bestL = t < 0.5 ? la : lb; }
                        }
                    }
                    bool thin = same3 <= 4;
                    if (best < dG || (thin && best < 45 * 45)) outL[i] = bestL;
                }
            }
            return outL;
        }

        // Each pixel takes the color that holds a clear majority (>= 5 of 9) of its 3x3 neighbourhood.
        // Straightens single-pixel bumps and notches; features 2+ pixels wide survive.
        static int[] MajorityFilter(int[] lab, int w, int h, int k)
        {
            int[] outL = (int[])lab.Clone();
            int[] cnt = new int[k];
            for (int y = 1; y < h - 1; y++)
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x, c = lab[i];
                    // fast path: all 8 neighbours equal
                    if (lab[i - 1] == c && lab[i + 1] == c && lab[i - w] == c && lab[i + w] == c &&
                        lab[i - w - 1] == c && lab[i - w + 1] == c && lab[i + w - 1] == c && lab[i + w + 1] == c) continue;
                    int a0 = lab[i - w - 1], a1 = lab[i - w], a2 = lab[i - w + 1], a3 = lab[i - 1], a4 = c,
                        a5 = lab[i + 1], a6 = lab[i + w - 1], a7 = lab[i + w], a8 = lab[i + w + 1];
                    cnt[a0]++; cnt[a1]++; cnt[a2]++; cnt[a3]++; cnt[a4]++; cnt[a5]++; cnt[a6]++; cnt[a7]++; cnt[a8]++;
                    int best = c, bc = cnt[c];
                    if (cnt[a0] > bc) { best = a0; bc = cnt[a0]; } if (cnt[a1] > bc) { best = a1; bc = cnt[a1]; }
                    if (cnt[a2] > bc) { best = a2; bc = cnt[a2]; } if (cnt[a3] > bc) { best = a3; bc = cnt[a3]; }
                    if (cnt[a5] > bc) { best = a5; bc = cnt[a5]; } if (cnt[a6] > bc) { best = a6; bc = cnt[a6]; }
                    if (cnt[a7] > bc) { best = a7; bc = cnt[a7]; } if (cnt[a8] > bc) { best = a8; bc = cnt[a8]; }
                    if (best != c && bc >= 5) outL[i] = best;
                    cnt[a0] = cnt[a1] = cnt[a2] = cnt[a3] = cnt[a4] = cnt[a5] = cnt[a6] = cnt[a7] = cnt[a8] = 0;
                }
            }
            return outL;
        }

        // Re-colors connected areas smaller than minArea pixels with their most common neighbour color.
        static void Despeckle(int[] lab, int w, int h, int minArea, int k)
        {
            int n = w * h;
            bool[] done = new bool[n];
            int[] buf = new int[n];
            int[] tally = new int[k];
            for (int s = 0; s < n; s++)
            {
                if (done[s]) continue;
                int L = lab[s];
                int head = 0, tail = 0;
                buf[tail++] = s; done[s] = true;
                while (head < tail)
                {
                    int p = buf[head++];
                    int x = p % w, y = p / w;
                    if (x > 0 && !done[p - 1] && lab[p - 1] == L) { done[p - 1] = true; buf[tail++] = p - 1; }
                    if (x < w - 1 && !done[p + 1] && lab[p + 1] == L) { done[p + 1] = true; buf[tail++] = p + 1; }
                    if (y > 0 && !done[p - w] && lab[p - w] == L) { done[p - w] = true; buf[tail++] = p - w; }
                    if (y < h - 1 && !done[p + w] && lab[p + w] == L) { done[p + w] = true; buf[tail++] = p + w; }
                }
                if (tail >= minArea) continue;
                Array.Clear(tally, 0, k);
                for (int j = 0; j < tail; j++)
                {
                    int p = buf[j], x = p % w, y = p / w;
                    if (x > 0 && lab[p - 1] != L) tally[lab[p - 1]]++;
                    if (x < w - 1 && lab[p + 1] != L) tally[lab[p + 1]]++;
                    if (y > 0 && lab[p - w] != L) tally[lab[p - w]]++;
                    if (y < h - 1 && lab[p + w] != L) tally[lab[p + w]]++;
                }
                int best = -1, bc = 0;
                for (int c = 0; c < k; c++) if (tally[c] > bc) { bc = tally[c]; best = c; }
                if (best >= 0) for (int j = 0; j < tail; j++) lab[buf[j]] = best;
            }
        }

        // ---------- Outline tracing ----------

        static readonly int[] DX = { 1, 0, -1, 0 };   // 0=E 1=S 2=W 3=N (y grows downwards)
        static readonly int[] DY = { 0, 1, 0, -1 };

        // Walks every boundary edge of the mask (filled pixel always on the right-hand side), producing closed
        // loops grouped by 4-connected component: one outline plus its holes per group.
        // Dot patterns: one connected dot area can have hundreds of thousands of holes, but a WMF polygon record
        // counts its polygons in 16 bits (max 65535). Tracing in horizontal strips keeps every shape small.
        // Strips share exact pixel edges, so they fit together without gaps or overlaps.
        static List<List<int[]>> TraceBanded(byte[] mask, int w, int h, out int pointCount)
        {
            int rows = Math.Max(1, Math.Min(64, 100000 / Math.Max(1, w)));
            List<List<int[]>> all = new List<List<int[]>>();
            pointCount = 0;
            int bn = w * rows;
            byte[] bm = new byte[bn];
            int[] comp = new int[bn], buf = new int[bn];
            for (int y0 = 0; y0 < h; y0 += rows)
            {
                int bh = Math.Min(rows, h - y0);
                Array.Copy(mask, (long)y0 * w, bm, 0, (long)bh * w);
                bool any = false;
                for (int i = 0; i < bh * w; i++) if (bm[i] != 0) { any = true; break; }
                if (!any) continue;
                int pts;
                List<List<int[]>> part = TraceMask(bm, w, bh, comp, buf, out pts);
                pointCount += pts;
                int dy = y0 * Sub;
                foreach (List<int[]> shape in part)
                    foreach (int[] loop in shape)
                        for (int k = 1; k < loop.Length; k += 2) loop[k] += dy;
                all.AddRange(part);
            }
            return all;
        }

        static List<List<int[]>> TraceMask(byte[] mask, int w, int h, int[] comp, int[] buf, out int pointCount)
        {
            int n = w * h;
            for (int i = 0; i < n; i++) comp[i] = -1;
            int nc = 0;
            for (int s = 0; s < n; s++)
            {
                if (mask[s] == 0 || comp[s] >= 0) continue;
                int head = 0, tail = 0;
                buf[tail++] = s; comp[s] = nc;
                while (head < tail)
                {
                    int p = buf[head++], x = p % w, y = p / w;
                    if (x > 0 && mask[p - 1] != 0 && comp[p - 1] < 0) { comp[p - 1] = nc; buf[tail++] = p - 1; }
                    if (x < w - 1 && mask[p + 1] != 0 && comp[p + 1] < 0) { comp[p + 1] = nc; buf[tail++] = p + 1; }
                    if (y > 0 && mask[p - w] != 0 && comp[p - w] < 0) { comp[p - w] = nc; buf[tail++] = p - w; }
                    if (y < h - 1 && mask[p + w] != 0 && comp[p + w] < 0) { comp[p + w] = nc; buf[tail++] = p + w; }
                }
                nc++;
            }

            int vw = w + 1;
            byte[] ob = new byte[(long)vw * (h + 1)];   // outgoing boundary edges per pixel corner
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (mask[i] == 0) continue;
                    if (y == 0 || mask[i - w] == 0) ob[y * vw + x] |= 1;               // top edge, going E
                    if (x == w - 1 || mask[i + 1] == 0) ob[y * vw + x + 1] |= 2;       // right edge, going S
                    if (y == h - 1 || mask[i + w] == 0) ob[(y + 1) * vw + x + 1] |= 4; // bottom edge, going W
                    if (x == 0 || mask[i - 1] == 0) ob[(y + 1) * vw + x] |= 8;         // left edge, going N
                }
            }

            Dictionary<int, List<int[]>> groups = new Dictionary<int, List<int[]>>();
            List<int> groupOrder = new List<int>();
            List<int> pts = new List<int>();
            pointCount = 0;
            for (int v = 0; v < ob.Length; v++)
            {
                while (ob[v] != 0)
                {
                    int sx = v % vw, sy = v / vw;
                    int sd = 0;
                    while ((ob[v] & (1 << sd)) == 0) sd++;
                    int rx = sd == 0 || sd == 3 ? sx : sx - 1;
                    int ry = sd == 0 || sd == 1 ? sy : sy - 1;
                    int cid = comp[ry * w + rx];

                    pts.Clear();
                    pts.Add(sx); pts.Add(sy);
                    int x = sx, y = sy, d = sd;
                    while (true)
                    {
                        ob[y * vw + x] &= (byte)~(1 << d);
                        x += DX[d]; y += DY[d];
                        int bits = ob[y * vw + x];
                        int nd;
                        if (x == sx && y == sy)
                        {
                            nd = Choose(d, bits | (1 << sd));
                            if (nd == sd) break;
                        }
                        else nd = Choose(d, bits);
                        if (nd < 0) break;   // cannot happen for a valid boundary
                        pts.Add(x); pts.Add(y);   // every pixel corner: needed for smoothing
                        d = nd;
                    }

                    int[] loop = Simplify(pts);
                    if (loop == null) continue;
                    List<int[]> g;
                    if (!groups.TryGetValue(cid, out g)) { g = new List<int[]>(); groups[cid] = g; groupOrder.Add(cid); }
                    g.Add(loop);
                    pointCount += loop.Length / 2;
                }
            }
            List<List<int[]>> result = new List<List<int[]>>(groupOrder.Count);
            foreach (int c in groupOrder) result.Add(groups[c]);
            return result;
        }

        // Prefer turning right, then straight, then left: keeps diagonal-touching pixels apart (4-connectivity).
        static int Choose(int d, int bits)
        {
            int r = (d + 1) & 3, l = (d + 3) & 3;
            if ((bits & (1 << r)) != 0) return r;
            if ((bits & (1 << d)) != 0) return d;
            if ((bits & (1 << l)) != 0) return l;
            return -1;
        }

        public const int Sub = 16;   // loop coordinates are stored in 1/16 pixel

        // Smooths the pixel staircase (moving average over 5 corners), then Douglas-Peucker simplifies the
        // closed loop. Input: pixel-corner x,y pairs. Output: x,y pairs in 1/16 pixel, or null if degenerate.
        static int[] Simplify(List<int> raw)
        {
            int m = raw.Count / 2;
            if (m < 3) return null;
            if (exactOutlines)
            {
                // dot patterns: keep the exact pixel outline, only drop points in the middle of straight runs
                List<int> r = new List<int>();
                for (int i = 0; i < m; i++)
                {
                    int a = (i + m - 1) % m, b = (i + 1) % m;
                    int dx1 = raw[2 * i] - raw[2 * a], dy1 = raw[2 * i + 1] - raw[2 * a + 1];
                    int dx2 = raw[2 * b] - raw[2 * i], dy2 = raw[2 * b + 1] - raw[2 * i + 1];
                    if (dx1 * dy2 - dy1 * dx2 == 0) continue;   // collinear
                    r.Add(raw[2 * i] * Sub); r.Add(raw[2 * i + 1] * Sub);
                }
                return r.Count >= 6 ? r.ToArray() : null;
            }
            List<double> p = new List<double>(raw.Count);
            if (m < 8)
            {
                foreach (int v in raw) p.Add(v);
            }
            else
            {
                for (int i = 0; i < m; i++)
                {
                    double sx = 0, sy = 0;
                    for (int k = -2; k <= 2; k++)
                    {
                        int j = (i + k + m) % m;
                        sx += raw[2 * j]; sy += raw[2 * j + 1];
                    }
                    p.Add(sx / 5); p.Add(sy / 5);
                }
            }
            if (m <= 4) return ToSub(p);
            int far = 0; double fd = -1;
            for (int i = 1; i < m; i++)
            {
                double d = Sq(p[2 * i] - p[0]) + Sq(p[2 * i + 1] - p[1]);
                if (d > fd) { fd = d; far = i; }
            }
            bool[] keep = new bool[m];
            keep[0] = true; keep[far] = true;
            Stack<long> st = new Stack<long>();
            st.Push(((long)0 << 32) | (uint)far);
            st.Push(((long)far << 32) | (uint)m);
            double tol2 = Tolerance * Tolerance;
            while (st.Count > 0)
            {
                long e = st.Pop();
                int a = (int)(e >> 32), b = (int)(e & 0xFFFFFFFF);
                if (b - a < 2) continue;
                int bi = b % m;
                double ax = p[2 * a], ay = p[2 * a + 1], bx = p[2 * bi], by = p[2 * bi + 1];
                double vx = bx - ax, vy = by - ay, len2 = vx * vx + vy * vy;
                int idx = -1; double md = tol2;
                for (int i = a + 1; i < b; i++)
                {
                    double qx = p[2 * i] - ax, qy = p[2 * i + 1] - ay, d;
                    if (len2 <= 0) d = qx * qx + qy * qy;
                    else
                    {
                        double t = (qx * vx + qy * vy) / len2;
                        if (t < 0) t = 0; else if (t > 1) t = 1;
                        d = Sq(qx - t * vx) + Sq(qy - t * vy);
                    }
                    if (d > md) { md = d; idx = i; }
                }
                if (idx >= 0)
                {
                    keep[idx] = true;
                    st.Push(((long)a << 32) | (uint)idx);
                    st.Push(((long)idx << 32) | (uint)b);
                }
            }
            List<double> kept = new List<double>();
            for (int i = 0; i < m; i++) if (keep[i]) { kept.Add(p[2 * i]); kept.Add(p[2 * i + 1]); }
            if (kept.Count < 6) return null;
            return ToSub(kept);
        }

        static int[] ToSub(List<double> p)
        {
            int[] r = new int[p.Count];
            for (int i = 0; i < p.Count; i++) r[i] = (int)Math.Round(p[i] * Sub);
            return r;
        }
    }

    // Writes a VectorImage as a placeable WMF made of solid-filled polygons (no pen outlines).
    public static class VectorWmf
    {
        const int MaxPointsPerRecord = 8000;

        public static byte[] Build(VectorImage v, double dpi)
        {
            int maxDim = Math.Max(v.Width, v.Height);
            // Logical units = pixel corners * s (sub-pixel room, kept inside signed 16-bit coordinates).
            int s = (int)Math.Floor(Math.Min(16.0, Math.Min(32000.0 / maxDim, 32767.0 / Math.Max(1.0, dpi))));
            if (s < 1) s = 1;
            int logW = v.Width * s, logH = v.Height * s;
            // Physical size in the placeable header as 1/1000 inch (like Lighthouse's own clipart); the window
            // extents carry the drawing coordinates.
            double wIn = v.Width / dpi, hIn = v.Height / dpi;
            int inch = 1000;
            if (Math.Max(wIn, hIn) * inch > 32000) inch = Math.Max(1, (int)Math.Floor(32000 / Math.Max(wIn, hIn)));
            int bboxW = Math.Max(1, (int)Math.Round(wIn * inch)), bboxH = Math.Max(1, (int)Math.Round(hIn * inch));

            MemoryStream body = new MemoryStream();
            BinaryWriter bw = new BinaryWriter(body);
            long maxRec = 8;

            // Record pattern copied exactly from Lighthouse's own CPM clipart (e.g. GHS002.wmf). Lighthouse's
            // "separate colors during print" only follows color changes written this way (verified on the printer):
            //   preamble: SETMAPMODE / WINDOWORG / WINDOWEXT(1,1) twice, then the real WINDOWEXT and WINDOWORG
            //   1st color: brush -> slot 0, select; null pen -> slot 1, select; draw
            //   next color: select helper pen (slot 2) and white helper brush (slot 3), delete slot 0,
            //               new brush -> slot 0, select 0, select 1 (null pen), draw
            //   end: select 2, select 3, delete 0
            WriteMapMode(bw); WriteWindowOrg(bw, 0, 0); WriteWindowExt(bw, 1, 1);
            WriteMapMode(bw); WriteWindowOrg(bw, 0, 0); WriteWindowExt(bw, 1, 1);
            WriteWindowExt(bw, logW, logH); WriteWindowOrg(bw, 0, 0);
            WriteFillMode(bw);

            bool first = true, helpers = false;
            for (int li = 0; li < v.Colors.Length; li++)
            {
                if (li == 0 && v.NoBackground) continue;
                if (li > 0 && (v.Layers[li] == null || v.Layers[li].Count == 0)) continue;
                int c = v.Colors[li];
                if (first)
                {
                    WriteBrush(bw, c); WriteSelect(bw, 0);
                    WriteNullPen(bw); WriteSelect(bw, 1);
                    first = false;
                }
                else
                {
                    SelectHelpers(bw, ref helpers);
                    WriteDelete(bw, 0);
                    WriteBrush(bw, c); WriteSelect(bw, 0);
                    WriteSelect(bw, 1);
                }

                if (li == 0)
                {
                    // background: whole picture
                    List<int[]> bg = new List<int[]>();
                    bg.Add(new int[] { 0, 0, v.Width * Vectorizer.Sub, 0, v.Width * Vectorizer.Sub, v.Height * Vectorizer.Sub, 0, v.Height * Vectorizer.Sub, 0, 0 });
                    WriteFillMode(bw);
                    maxRec = Math.Max(maxRec, WritePolyPolygon(bw, bg, 5, s));
                    continue;
                }

                List<int[]> batch = new List<int[]>();
                int batchPts = 0;
                foreach (List<int[]> shape in v.Layers[li])
                {
                    int sp = 0;
                    foreach (int[] loop in shape) sp += loop.Length / 2;
                    if (batch.Count > 0 && batchPts + sp > MaxPointsPerRecord)
                    {
                        WriteFillMode(bw);
                        maxRec = Math.Max(maxRec, WritePolyPolygon(bw, batch, batchPts, s));
                        batch.Clear(); batchPts = 0;
                    }
                    foreach (int[] loop in shape) if (loop.Length / 2 <= 65535) { batch.Add(loop); batchPts += loop.Length / 2; }
                }
                if (batch.Count > 0) { WriteFillMode(bw); maxRec = Math.Max(maxRec, WritePolyPolygon(bw, batch, batchPts, s)); }
            }
            if (!first)
            {
                SelectHelpers(bw, ref helpers);
                WriteDelete(bw, 0);
            }
            bw.Write((uint)3); bw.Write((ushort)0);   // EOF
            bw.Flush();
            byte[] records = body.ToArray();

            MemoryStream ms = new MemoryStream(22 + 18 + records.Length);
            BinaryWriter w = new BinaryWriter(ms);
            byte[] ph = new byte[22];
            PutU16(ph, 0, 0xCDD7); PutU16(ph, 2, 0x9AC6);
            PutU16(ph, 10, bboxW); PutU16(ph, 12, bboxH); PutU16(ph, 14, inch);
            int checksum = 0;
            for (int i = 0; i < 20; i += 2) checksum ^= ph[i] | (ph[i + 1] << 8);
            PutU16(ph, 20, checksum);
            w.Write(ph);
            w.Write((ushort)1); w.Write((ushort)9); w.Write((ushort)0x0300);
            w.Write((uint)((18 + records.Length) / 2));
            w.Write((ushort)4);            // objects: color brush, null pen, helper pen, white helper brush
            w.Write((uint)maxRec);
            w.Write((ushort)0);
            w.Write(records);
            w.Flush();
            return ms.ToArray();
        }

        static void WriteMapMode(BinaryWriter bw) { bw.Write((uint)4); bw.Write((ushort)0x0103); bw.Write((short)8); }   // MM_ANISOTROPIC
        static void WriteWindowOrg(BinaryWriter bw, int x, int y) { bw.Write((uint)5); bw.Write((ushort)0x020B); bw.Write((short)y); bw.Write((short)x); }
        static void WriteWindowExt(BinaryWriter bw, int w, int h) { bw.Write((uint)5); bw.Write((ushort)0x020C); bw.Write((short)h); bw.Write((short)w); }
        static void WriteSelect(BinaryWriter bw, int i) { bw.Write((uint)4); bw.Write((ushort)0x012D); bw.Write((ushort)i); }
        static void WriteDelete(BinaryWriter bw, int i) { bw.Write((uint)4); bw.Write((ushort)0x01F0); bw.Write((ushort)i); }

        static void WriteBrush(BinaryWriter bw, int rgb)   // CREATEBRUSHINDIRECT, solid
        {
            uint colorRef = (uint)(((rgb >> 16) & 255) | (((rgb >> 8) & 255) << 8) | ((rgb & 255) << 16));
            bw.Write((uint)7); bw.Write((ushort)0x02FC); bw.Write((ushort)0); bw.Write(colorRef); bw.Write((ushort)0);
        }

        static void WriteNullPen(BinaryWriter bw)   // CREATEPENINDIRECT PS_NULL, width 1
        {
            bw.Write((uint)8); bw.Write((ushort)0x02FA); bw.Write((ushort)5); bw.Write((short)1); bw.Write((short)0); bw.Write((uint)0);
        }

        // Helper pen (slot 2) and white helper brush (slot 3): created once, then just re-selected.
        static void SelectHelpers(BinaryWriter bw, ref bool made)
        {
            if (!made)
            {
                bw.Write((uint)8); bw.Write((ushort)0x02FA); bw.Write((ushort)0); bw.Write((short)0); bw.Write((short)0); bw.Write((uint)0); // solid black pen
                WriteSelect(bw, 2);
                WriteBrush(bw, 0xFFFFFF);
                WriteSelect(bw, 3);
                made = true;
            }
            else { WriteSelect(bw, 2); WriteSelect(bw, 3); }
        }

        static void WriteFillMode(BinaryWriter bw)
        {
            bw.Write((uint)5); bw.Write((ushort)0x0106); bw.Write((ushort)1); bw.Write((ushort)0);   // SETPOLYFILLMODE alternate
        }

        // META_POLYPOLYGON: count, points per polygon, then x,y pairs. Returns record size in words.
        static long WritePolyPolygon(BinaryWriter bw, List<int[]> loops, int totalPts, int s)
        {
            long words = 3 + 1 + loops.Count + 2L * totalPts;
            bw.Write((uint)words);
            if (loops.Count > 65535)
                throw new InvalidDataException("Eine Fläche ist zu kompliziert für eine WMF (mehr als 65535 Teilformen). Bitte eine kleinere Breite oder weniger Detail wählen.");
            bw.Write((ushort)0x0538);
            bw.Write((ushort)loops.Count);
            foreach (int[] l in loops) bw.Write((ushort)(l.Length / 2));
            foreach (int[] l in loops)
                for (int i = 0; i < l.Length; i += 2)
                {
                    bw.Write((short)((l[i] * s + Vectorizer.Sub / 2) / Vectorizer.Sub));
                    bw.Write((short)((l[i + 1] * s + Vectorizer.Sub / 2) / Vectorizer.Sub));
                }
            return words;
        }

        static void PutU16(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
    }
}
