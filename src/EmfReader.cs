// Vector input from metafiles: EMF (also EMF+ dual files as exported by PowerPoint / Word) and WMF
// (with or without the Aldus placeable header). Produces a VectorDoc (see VectorDoc.cs for the contract).
//
// How it works: GDI itself interprets the records. The metafile is enumerated (EnumEnhMetaFile) into a memory
// DC whose destination rectangle is scaled so that 1 device unit = 0.01 mm. State records (objects, transforms,
// mapping modes, clipping ...) are simply played. Drawing records are played inside a path bracket
// (BeginPath / record / EndPath) and the resulting path is read back in device coordinates (GetPath with the
// transform temporarily reset), so coordinates, arcs, round rects, fonts and glyph outlines are exactly what
// Windows would draw. Fill color comes from the selected brush, strokes are widened with WPF from the selected
// pen, bitmaps / gradients / pattern brushes become pictures. WMF files are converted with SetWinMetaFileBits.
//
// Everything is private to this file (own P/Invoke declarations) - no dependency besides VectorDoc.cs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace WmfConverter
{
    public static class EmfReader
    {
        const double UnitsPerMm = 100.0;     // device units per mm during playback
        const double Tol = 0.005;            // mm: flattening tolerance for widening / clipping
        const double MinStrokeMm = 0.1;      // thinner pens (cosmetic / hairline) are widened to this
        const int MaxPicturePixels = 16000000;
        const int MaxRenderPixels = 4000000;

        public static bool IsMetafile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext;
            try { ext = Path.GetExtension(path); } catch (ArgumentException) { return false; }
            return string.Equals(ext, ".emf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".wmf", StringComparison.OrdinalIgnoreCase);
        }

        public static VectorDoc Load(string path)
        {
            string name = path ?? "";
            byte[] data;
            try
            {
                name = Path.GetFileName(path);
                data = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException("Die Datei „" + name + "“ konnte nicht gelesen werden: " + ex.Message, ex);
            }
            if (IsEmf(data)) return FromEmfBytes(data, name);
            if (IsWmf(data))
            {
                return Guard(delegate()
                {
                    double w, h, k;
                    byte[] emf = WmfToEmf(data, name, out w, out h, out k);
                    return Read(emf, name, w, h, k);
                });
            }
            throw new InvalidDataException("„" + name + "“ ist keine gültige EMF- oder WMF-Datei.");
        }

        public static VectorDoc FromEmfBytes(byte[] emf, string source)
        {
            if (emf == null || !IsEmf(emf))
                throw new InvalidDataException("„" + (source ?? "EMF") + "“ enthält keine gültigen EMF-Daten.");
            return Guard(delegate() { return Read(emf, source, 0, 0, 1); });
        }

        // Sta.Run wraps exceptions of the worker thread; give callers the original InvalidDataException back.
        static VectorDoc Guard(Func<VectorDoc> f)
        {
            try { return Sta.Run(f); }
            catch (System.Reflection.TargetInvocationException ex)
            {
                InvalidDataException ide = ex.InnerException as InvalidDataException;
                if (ide != null) throw new InvalidDataException(ide.Message, ide);
                Exception inner = ex.InnerException ?? ex;
                throw new InvalidDataException("Die Metadatei konnte nicht gelesen werden: " + inner.Message, inner);
            }
        }

        static bool IsEmf(byte[] d)
        {
            return d.Length >= 88 && BitConverter.ToInt32(d, 0) == 1 && BitConverter.ToInt32(d, 40) == 0x464D4520;
        }

        static bool IsPlaceable(byte[] d)
        {
            return d.Length >= 40 && BitConverter.ToUInt32(d, 0) == 0x9AC6CDD7;
        }

        static bool IsWmf(byte[] d)
        {
            if (IsPlaceable(d)) return true;
            if (d.Length < 18) return false;
            int type = BitConverter.ToUInt16(d, 0), hdr = BitConverter.ToUInt16(d, 2), ver = BitConverter.ToUInt16(d, 4);
            return (type == 1 || type == 2) && hdr == 9 && (ver == 0x0300 || ver == 0x0100);
        }

        // ------------------------------------------------------------------ WMF -> EMF

        // Converts a WMF to EMF bytes. The picture is declared k times larger than it is, so that the viewport
        // SetWinMetaFileBits computes in (coarse) screen pixels is precise; Read divides k out again.
        static byte[] WmfToEmf(byte[] wmf, string name, out double wMm, out double hMm, out double k)
        {
            wMm = 0; hMm = 0; k = 1;
            int start = 0;
            if (IsPlaceable(wmf))
            {
                int l = BitConverter.ToInt16(wmf, 6), t = BitConverter.ToInt16(wmf, 8), r = BitConverter.ToInt16(wmf, 10), b = BitConverter.ToInt16(wmf, 12);
                int inch = BitConverter.ToUInt16(wmf, 14);
                if (inch <= 0) inch = 1440;
                wMm = Math.Abs(r - l) * 25.4 / inch; hMm = Math.Abs(b - t) * 25.4 / inch;
                start = 22;
            }
            else GuessWmfSize(wmf, out wMm, out hMm);

            byte[] body = new byte[wmf.Length - start];
            Buffer.BlockCopy(wmf, start, body, 0, body.Length);
            IntPtr hemf;
            if (wMm > 0.01 && hMm > 0.01)
            {
                k = Math.Floor(4000.0 / Math.Max(wMm, hMm));
                if (k < 1) k = 1;
                if (k > 200) k = 200;
                N.METAFILEPICT mfp = new N.METAFILEPICT();
                mfp.mm = 8;   // MM_ANISOTROPIC
                mfp.xExt = (int)Math.Round(wMm * 100 * k); mfp.yExt = (int)Math.Round(hMm * 100 * k);
                hemf = N.SetWinMetaFileBits(body.Length, body, IntPtr.Zero, ref mfp);
            }
            else
            {
                wMm = 0; hMm = 0;
                hemf = N.SetWinMetaFileBits(body.Length, body, IntPtr.Zero, IntPtr.Zero);
            }
            if (hemf == IntPtr.Zero) throw new InvalidDataException("„" + name + "“ ist keine gültige WMF-Datei (Windows kann sie nicht lesen).");
            try
            {
                int n = N.GetEnhMetaFileBits(hemf, 0, null);
                byte[] emf = new byte[n];
                if (n <= 0 || N.GetEnhMetaFileBits(hemf, n, emf) != n)
                    throw new InvalidDataException("„" + name + "“ konnte nicht umgewandelt werden.");
                return emf;
            }
            finally { N.DeleteEnhMetaFile(hemf); }
        }

        // WMF without placeable header: no physical size is stored. Use the window extent; large extents are
        // taken as twips (1/1440 inch), small ones as screen pixels (1/96 inch).
        static void GuessWmfSize(byte[] d, out double wMm, out double hMm)
        {
            wMm = 0; hMm = 0;
            int pos = BitConverter.ToUInt16(d, 2) * 2;
            while (pos + 6 <= d.Length)
            {
                long size = BitConverter.ToUInt32(d, pos) * 2L;
                int func = BitConverter.ToUInt16(d, pos + 4);
                if (size < 6 || func == 0) break;
                if (func == 0x020C && pos + 10 <= d.Length)
                {
                    int h = Math.Abs((int)BitConverter.ToInt16(d, pos + 6)), w = Math.Abs((int)BitConverter.ToInt16(d, pos + 8));
                    if (w > 1 && h > 1)
                    {
                        double unit = Math.Max(w, h) > 4000 ? 25.4 / 1440 : 25.4 / 96;
                        wMm = w * unit; hMm = h * unit;
                        return;
                    }
                }
                pos += (int)Math.Min(size, int.MaxValue / 2);
            }
        }

        // ------------------------------------------------------------------ EMF playback

        static VectorDoc Read(byte[] emf, string source, double forceW, double forceH, double k)
        {
            string name = source ?? "EMF";
            int hdrSize = BitConverter.ToInt32(emf, 4);
            double fw = BitConverter.ToInt32(emf, 32) - BitConverter.ToInt32(emf, 24);   // rclFrame, 0.01 mm
            double fh = BitConverter.ToInt32(emf, 36) - BitConverter.ToInt32(emf, 28);
            int devX = BitConverter.ToInt32(emf, 72), devY = BitConverter.ToInt32(emf, 76);
            int mmX = BitConverter.ToInt32(emf, 80), mmY = BitConverter.ToInt32(emf, 84);
            if (fw <= 0 || fh <= 0)
                throw new InvalidDataException("„" + name + "“ enthält keine Zeichnung (leerer Rahmen).");

            // The frame is computed from the reference device's size in whole millimetres; newer headers also
            // carry it in micrometres. Correct the small scale error (e.g. 279 mm instead of 279.4 mm).
            double corrX = 1, corrY = 1;
            if (forceW <= 0 && hdrSize >= 108 && emf.Length >= 108 && mmX > 0 && mmY > 0)
            {
                double cx = BitConverter.ToInt32(emf, 100) / (mmX * 1000.0), cy = BitConverter.ToInt32(emf, 104) / (mmY * 1000.0);
                if (cx > 0.97 && cx < 1.03) corrX = cx;
                if (cy > 0.97 && cy < 1.03) corrY = cy;
            }
            double realW = fw / 100.0 / k * corrX, realH = fh / 100.0 / k * corrY;
            double units = UnitsPerMm;
            double maxDim = Math.Max(realW, realH);
            if (maxDim * units > 4000000) units = 4000000 / maxDim;
            N.RECT rect = new N.RECT();
            rect.right = Math.Max(1, (int)Math.Round(realW * units));
            rect.bottom = Math.Max(1, (int)Math.Round(realH * units));

            VectorDoc doc = new VectorDoc();
            doc.Source = source;
            doc.WidthMm = forceW > 0 ? forceW : realW;
            doc.HeightMm = forceH > 0 ? forceH : realH;

            Player p = new Player();
            p.Doc = doc;
            p.MmX = realW / rect.right; p.MmY = realH / rect.bottom;
            double refPx = (devX > 0 && mmX > 0) ? (double)mmX / devX / k : 0.1;
            p.RefPxMm = refPx;

            IntPtr hemf = N.SetEnhMetaFileBits(emf.Length, emf);
            if (hemf == IntPtr.Zero) throw new InvalidDataException("„" + name + "“ enthält keine gültigen EMF-Daten.");
            IntPtr dc = IntPtr.Zero;
            Dib surface = null;
            try
            {
                surface = new Dib(8, 8);
                dc = surface.Dc;
                p.Hdc = dc;
                N.EnumProc proc = p.Callback;
                N.EnumEnhMetaFile(dc, hemf, proc, IntPtr.Zero, ref rect);
                GC.KeepAlive(proc);
                if (p.Error != null)
                {
                    if (p.Error is InvalidDataException) throw new InvalidDataException(p.Error.Message, p.Error);
                    throw new InvalidDataException("„" + name + "“ konnte nicht gelesen werden: " + p.Error.Message, p.Error);
                }
            }
            finally
            {
                if (surface != null) surface.Dispose();
                N.DeleteEnhMetaFile(hemf);
            }
            return doc;
        }

        // ------------------------------------------------------------------ helper types

        sealed class PathData
        {
            public N.POINT[] Pts; public byte[] Types; public int Count;
        }

        sealed class PenInfo
        {
            public int Rgb; public double Width; public bool Cosmetic;
            public PenLineCap Cap = PenLineCap.Round; public PenLineJoin Join = PenLineJoin.Round;
            public double[] Dash; public bool DashInPixels, DashPreset;   // Dash: multiples of the pen width, or reference pixels
        }

        sealed class BrushInfo
        {
            public bool Solid; public int Rgb; public int Style; public IntPtr Handle;
        }

        // 32bpp top-down DIB section with its own memory DC.
        sealed class Dib : IDisposable
        {
            public IntPtr Dc, Bmp, Old, Bits; public int W, H;

            public Dib(int w, int h)
            {
                W = w; H = h;
                Dc = N.CreateCompatibleDC(IntPtr.Zero);
                N.BITMAPINFOHEADER bi = new N.BITMAPINFOHEADER();
                bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
                Bmp = N.CreateDIBSection(Dc, ref bi, 0, out Bits, IntPtr.Zero, 0);
                if (Dc == IntPtr.Zero || Bmp == IntPtr.Zero || Bits == IntPtr.Zero)
                {
                    Dispose();
                    throw new InvalidDataException("Nicht genug Speicher für ein Bild der Größe " + w + " × " + h + " Pixel.");
                }
                Old = N.SelectObject(Dc, Bmp);
            }

            public void Fill(int rgb)
            {
                int[] px = new int[W];
                for (int i = 0; i < W; i++) px[i] = rgb;
                for (int y = 0; y < H; y++) Marshal.Copy(px, 0, new IntPtr(Bits.ToInt64() + (long)y * W * 4), W);
            }

            public int[] Pixels()
            {
                N.GdiFlush();
                int[] px = new int[W * H];
                Marshal.Copy(Bits, px, 0, px.Length);
                return px;
            }

            public void Dispose()
            {
                if (Dc != IntPtr.Zero && Old != IntPtr.Zero) N.SelectObject(Dc, Old);
                if (Bmp != IntPtr.Zero) N.DeleteObject(Bmp);
                if (Dc != IntPtr.Zero) N.DeleteDC(Dc);
                Dc = Bmp = Old = Bits = IntPtr.Zero;
            }
        }

        // Pixels are 0xAARRGGBB. alpha=false: 24bpp (alpha ignored), alpha=true: 32bpp ARGB (straight alpha).
        static System.Drawing.Bitmap MakeBitmap(int[] px, int w, int h, bool alpha)
        {
            System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(w, h,
                alpha ? System.Drawing.Imaging.PixelFormat.Format32bppArgb : System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            System.Drawing.Imaging.BitmapData d = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
                System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
            try
            {
                if (alpha)
                {
                    for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), w);
                }
                else
                {
                    byte[] row = new byte[d.Stride];
                    for (int y = 0; y < h; y++)
                    {
                        int o = y * w;
                        for (int x = 0, j = 0; x < w; x++, j += 3)
                        {
                            int c = px[o + x];
                            row[j] = (byte)c; row[j + 1] = (byte)(c >> 8); row[j + 2] = (byte)(c >> 16);
                        }
                        Marshal.Copy(row, 0, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), row.Length);
                    }
                }
            }
            finally { bmp.UnlockBits(d); }
            return bmp;
        }

        // ------------------------------------------------------------------ the record interpreter

        sealed class Player
        {
            public VectorDoc Doc;
            public IntPtr Hdc;
            public double MmX, MmY;       // mm per device unit
            public double RefPxMm;        // size of one pixel of the metafile's reference device, mm
            public Exception Error;

            IntPtr table, rec; int nObj, recSize;
            bool inEmfPath;               // between the metafile's own BEGINPATH and ENDPATH
            bool pending;                 // our own open path bracket collecting LineTo/PolylineTo/... records

            // current clip (mm). clip == null: none.
            Geometry clip; bool clipIsRect; Rect clipBounds;
            readonly List<Geometry> clipStack = new List<Geometry>();

            public int Callback(IntPtr hdc, IntPtr hTable, IntPtr record, int n, IntPtr data)
            {
                try
                {
                    Hdc = hdc; table = hTable; rec = record; nObj = n;
                    recSize = Marshal.ReadInt32(rec, 4);
                    OnRecord(Marshal.ReadInt32(rec, 0));
                    return 1;
                }
                catch (Exception ex) { Error = ex; return 0; }
            }

            int I(int off) { return off + 4 <= recSize ? Marshal.ReadInt32(rec, off) : 0; }
            void Play() { N.PlayEnhMetaFileRecord(Hdc, table, rec, nObj); }

            static bool IsContinuation(int t) { return t == 54 || t == 6 || t == 89 || t == 5 || t == 88 || t == 55; }

            void OnRecord(int type)
            {
                if (pending && !(IsContinuation(type) || type == 27)) FlushPending();

                if (inEmfPath)
                {
                    // the metafile builds a path itself: let GDI collect it
                    if (type == 60 || type == 68) inEmfPath = false;
                    if (type != 70) Play();
                    return;
                }

                switch (type)
                {
                    case 70:    // GDICOMMENT (EMF+ records etc.)
                    case 15:    // SETPIXELV
                    case 53:    // EXTFLOODFILL
                    case 73:    // INVERTRGN
                        return;

                    case 59: Play(); inEmfPath = true; return;                       // BEGINPATH
                    case 62: FillAndStroke(GetDevicePath(), true, false); N.AbortPath(Hdc); return;    // FILLPATH
                    case 63: FillAndStroke(GetDevicePath(), true, true, true); N.AbortPath(Hdc); return;   // STROKEANDFILLPATH (closes open figures)
                    case 64: FillAndStroke(GetDevicePath(), false, true); N.AbortPath(Hdc); return;    // STROKEPATH
                    case 67:    // SELECTCLIPPATH
                    {
                        PathData p = GetDevicePath();
                        Geometry g = Build(p, CurrentFillRule(), false);
                        int mode = I(8);
                        Geometry exact = null;
                        if (mode == 5) exact = g;
                        else if (clip == null) { if (mode == 1) exact = g; }
                        else if (mode >= 1 && mode <= 4)
                            exact = Geometry.Combine(clip, g, mode == 1 ? GeometryCombineMode.Intersect : mode == 2 ? GeometryCombineMode.Union
                                : mode == 3 ? GeometryCombineMode.Xor : GeometryCombineMode.Exclude, null, Tol, ToleranceType.Absolute);
                        Play();
                        SyncClip(exact);
                        return;
                    }

                    case 33: Play(); clipStack.Add(clip); return;                    // SAVEDC
                    case 34:    // RESTOREDC
                    {
                        int n = I(8);
                        Geometry restored = clip; bool known = false;
                        int target = n < 0 ? clipStack.Count + n : n - 1;
                        if (target >= 0 && target < clipStack.Count)
                        {
                            restored = clipStack[target]; known = true;
                            clipStack.RemoveRange(target, clipStack.Count - target);
                        }
                        Play();
                        SyncClip(known ? restored : null);
                        return;
                    }
                    case 29:    // EXCLUDECLIPRECT
                    case 30:    // INTERSECTCLIPRECT
                    {
                        Geometry exact = null;
                        Geometry quad = Quad(LogicalToMm(), I(8), I(12), I(16), I(20));
                        if (clip != null)
                            exact = Geometry.Combine(clip, quad, type == 30 ? GeometryCombineMode.Intersect : GeometryCombineMode.Exclude, null, Tol, ToleranceType.Absolute);
                        else if (type == 30) exact = quad;
                        Play();
                        SyncClip(exact);
                        return;
                    }
                    case 26:    // OFFSETCLIPRGN
                    case 28:    // SETMETARGN
                    case 75:    // EXTSELECTCLIPRGN
                        Play(); SyncClip(null); return;

                    // closed shapes: fill + outline
                    case 3: case 86: case 8: case 91: case 42: case 43: case 44: case 46: case 47:
                        FillAndStroke(PlayIntoPath(1), true, true); return;
                    // open shapes: outline only
                    case 2: case 85: case 4: case 87: case 7: case 90: case 45: case 41: case 56: case 92:
                        FillAndStroke(PlayIntoPath(1), false, true); return;
                    // LineTo & co: collect consecutive records into one stroke (keeps the line joins)
                    case 54: case 6: case 89: case 5: case 88: case 55:
                        if (!pending) { N.BeginPath(Hdc); pending = true; }
                        Play();
                        return;

                    case 83: case 84: case 96: case 97: case 108:
                        Text(type); return;

                    case 81: StretchDIBits(false); return;
                    case 80: StretchDIBits(true); return;
                    case 76: case 77: case 78: case 114: case 116:
                        Blt(type); return;
                    case 79: PlgBlt(); return;
                    case 118: GradientFill(); return;
                    case 71: case 72: case 74:
                        Region(type); return;

                    default:
                        Play(); return;     // state records: objects, transforms, modes, colors ...
                }
            }

            void FlushPending()
            {
                pending = false;
                N.EndPath(Hdc);
                PathData p = GetDevicePath();
                N.AbortPath(Hdc);
                FillAndStroke(p, false, true);
            }

            // ---------------------------------------------------------------- transforms and paths

            // logical -> device, as GDI currently maps (world transform * window/viewport mapping)
            Matrix LogicalToDevice()
            {
                Matrix m = Matrix.Identity;
                N.XFORM x;
                if (N.GetGraphicsMode(Hdc) == 2 && N.GetWorldTransform(Hdc, out x))
                    m = new Matrix(x.eM11, x.eM12, x.eM21, x.eM22, x.eDx, x.eDy);
                                {
                    N.SIZE we, ve; N.POINT wo, vo;
                    N.GetWindowExtEx(Hdc, out we); N.GetViewportExtEx(Hdc, out ve);
                    N.GetWindowOrgEx(Hdc, out wo); N.GetViewportOrgEx(Hdc, out vo);
                    if (we.cx != 0 && we.cy != 0 && (we.cx != ve.cx || we.cy != ve.cy || wo.x != 0 || wo.y != 0 || vo.x != 0 || vo.y != 0))
                    {
                        double sx = (double)ve.cx / we.cx, sy = (double)ve.cy / we.cy;
                        m.Append(new Matrix(sx, 0, 0, sy, vo.x - wo.x * sx, vo.y - wo.y * sy));
                    }
                }
                return m;
            }

            Matrix LogicalToMm()
            {
                Matrix m = LogicalToDevice();
                m.Append(new Matrix(MmX, 0, 0, MmY, 0, 0));
                return m;
            }

            // Reads the DC's current path in DEVICE coordinates (GetPath converts to logical coordinates, so
            // the transform is reset to identity around the call and restored exactly).
            PathData GetDevicePath()
            {
                PathData p = new PathData();
                N.XFORM saved = new N.XFORM();
                bool hasWorld = N.GetGraphicsMode(Hdc) == 2 && N.GetWorldTransform(Hdc, out saved);
                int mapMode = N.GetMapMode(Hdc);
                N.SIZE we, ve; N.POINT wo, vo;
                N.GetWindowExtEx(Hdc, out we); N.GetViewportExtEx(Hdc, out ve);
                N.GetWindowOrgEx(Hdc, out wo); N.GetViewportOrgEx(Hdc, out vo);
                bool page = mapMode != 1 || wo.x != 0 || wo.y != 0 || vo.x != 0 || vo.y != 0;
                if (hasWorld) N.ModifyWorldTransform(Hdc, IntPtr.Zero, 1);
                if (page)
                {
                    N.SetMapMode(Hdc, 1);
                    N.SetWindowOrgEx(Hdc, 0, 0, IntPtr.Zero); N.SetViewportOrgEx(Hdc, 0, 0, IntPtr.Zero);
                }
                try
                {
                    int n = N.GetPath(Hdc, null, null, 0);
                    if (n > 0)
                    {
                        p.Pts = new N.POINT[n]; p.Types = new byte[n];
                        int got = N.GetPath(Hdc, p.Pts, p.Types, n);
                        p.Count = got > 0 ? got : 0;
                    }
                }
                finally
                {
                    if (page)
                    {
                        N.SetMapMode(Hdc, mapMode);
                        N.SetWindowExtEx(Hdc, we.cx, we.cy, IntPtr.Zero); N.SetViewportExtEx(Hdc, ve.cx, ve.cy, IntPtr.Zero);
                        N.SetWindowOrgEx(Hdc, wo.x, wo.y, IntPtr.Zero); N.SetViewportOrgEx(Hdc, vo.x, vo.y, IntPtr.Zero);
                    }
                    if (hasWorld) N.SetWorldTransform(Hdc, ref saved);
                }
                return p;
            }

            // Plays the current record inside a path bracket and returns the path (device coordinates).
            // shrink > 1: play with the world transform scaled down by that factor (very large fonts overflow
            // GDI's glyph coordinates) and scale the result back up.
            PathData PlayIntoPath(int shrink) { return PlayIntoPath(shrink, false); }

            // EXTTEXTOUTA/W drawn by calling ExtTextOut ourselves (without the opaque / clip options, which are
            // handled separately). Needed for records made in GM_COMPATIBLE mode (Word): PlayEnhMetaFileRecord
            // plays those in a way that leaves nothing in an open path bracket.
            bool TextOutDirect()
            {
                int type = I(0);
                if (type != 83 && type != 84) return false;
                int n = I(44), offStr = I(48), options = I(52), offDx = I(72);
                int charSize = type == 84 ? 2 : 1;
                if (n <= 0 || offStr <= 0 || (long)offStr + (long)n * charSize > recSize) return false;
                int perChar = (options & 0x2000) != 0 ? 8 : 4;   // ETO_PDY: pairs
                IntPtr dx = offDx > 0 && (long)offDx + (long)n * perChar <= recSize ? new IntPtr(rec.ToInt64() + offDx) : IntPtr.Zero;
                IntPtr str = new IntPtr(rec.ToInt64() + offStr);
                int opt = options & ~6;
                return type == 84 ? N.ExtTextOutW(Hdc, I(36), I(40), opt, IntPtr.Zero, str, n, dx)
                                  : N.ExtTextOutA(Hdc, I(36), I(40), opt, IntPtr.Zero, str, n, dx);
            }

            PathData PlayIntoPath(int shrink, bool textDirect)
            {
                N.XFORM saved = new N.XFORM(); bool scaled = false;
                if (shrink > 1 && N.GetGraphicsMode(Hdc) == 2 && N.GetWorldTransform(Hdc, out saved))
                {
                    N.XFORM s = saved; float f = 1f / shrink;
                    s.eM11 *= f; s.eM12 *= f; s.eM21 *= f; s.eM22 *= f; s.eDx *= f; s.eDy *= f;
                    scaled = N.SetWorldTransform(Hdc, ref s);
                }
                PathData p;
                try
                {
                    N.BeginPath(Hdc);
                    if (!textDirect || !TextOutDirect()) Play();
                    N.EndPath(Hdc);
                    p = GetDevicePath();
                    N.AbortPath(Hdc);
                }
                finally { if (scaled) N.SetWorldTransform(Hdc, ref saved); }
                if (scaled)
                    for (int i = 0; i < p.Count; i++) { p.Pts[i].x *= shrink; p.Pts[i].y *= shrink; }
                return p;
            }

            // Path -> geometry in mm. stroke=false: all figures closed and filled; stroke=true: figures as drawn.
            StreamGeometry Build(PathData p, FillRule rule, bool stroke) { return Build(p, 0, p.Count, rule, stroke, false); }

            StreamGeometry Build(PathData p, int from, int to, FillRule rule, bool stroke, bool closeAll)
            {
                StreamGeometry g = new StreamGeometry();
                g.FillRule = rule;
                using (StreamGeometryContext ctx = g.Open())
                {
                    int i = from;
                    while (i < to)
                    {
                        int end = i + 1;
                        while (end < to && (p.Types[end] & 6) != 6) end++;
                        if (end - i >= 2)
                        {
                            bool closed = closeAll || (p.Types[end - 1] & 1) != 0;
                            ctx.BeginFigure(Mm(p.Pts[i]), !stroke, stroke ? closed : true);
                            int j = i + 1;
                            while (j < end)
                            {
                                if ((p.Types[j] & 6) == 4 && j + 2 < end)
                                {
                                    ctx.BezierTo(Mm(p.Pts[j]), Mm(p.Pts[j + 1]), Mm(p.Pts[j + 2]), true, false);
                                    j += 3;
                                }
                                else { ctx.LineTo(Mm(p.Pts[j]), true, false); j++; }
                            }
                        }
                        i = end;
                    }
                }
                return g;
            }

            Point Mm(N.POINT p) { return new Point(p.x * MmX, p.y * MmY); }

            static Geometry Quad(Matrix m, double l, double t, double r, double b)
            {
                Point p0 = m.Transform(new Point(l, t)), p1 = m.Transform(new Point(r, t)), p2 = m.Transform(new Point(r, b)), p3 = m.Transform(new Point(l, b));
                if (Math.Abs(p0.Y - p1.Y) < 1e-9 && Math.Abs(p0.X - p3.X) < 1e-9) return new RectangleGeometry(new Rect(p0, p2));
                StreamGeometry g = new StreamGeometry();
                using (StreamGeometryContext ctx = g.Open())
                {
                    ctx.BeginFigure(p0, true, true);
                    ctx.LineTo(p1, true, false); ctx.LineTo(p2, true, false); ctx.LineTo(p3, true, false);
                }
                return g;
            }

            FillRule CurrentFillRule() { return N.GetPolyFillMode(Hdc) == 2 ? FillRule.Nonzero : FillRule.EvenOdd; }

            static bool IsEmpty(Geometry g)
            {
                if (g == null || g.IsEmpty()) return true;
                Rect b = g.Bounds;
                return b.IsEmpty || double.IsNaN(b.Width) || (b.Width <= 0 && b.Height <= 0);
            }

            // ---------------------------------------------------------------- clipping

            // Brings the tracked clip in line with GDI after a clip-changing record. 'exact' is our own exact
            // result of the operation (may be null); GDI's region is the truth: simple rectangles are taken
            // from GDI, complex regions use 'exact' when it matches GDI's bounding box (smooth curves instead
            // of scanline steps), else the region's rectangles.
            void SyncClip(Geometry exact)
            {
                IntPtr rgn = N.CreateRectRgn(0, 0, 0, 0), meta = N.CreateRectRgn(0, 0, 0, 0);
                try
                {
                    int has = N.GetClipRgn(Hdc, rgn);
                    if (N.GetMetaRgn(Hdc, meta) == 1)
                    {
                        if (has == 1) N.CombineRgn(rgn, rgn, meta, 1);
                        else { N.CombineRgn(rgn, meta, IntPtr.Zero, 5); has = 1; }
                    }
                    if (has != 1) { clip = null; return; }
                    N.RECT box;
                    int kind = N.GetRgnBox(rgn, out box);
                    Rect boxMm = new Rect(box.left * MmX, box.top * MmY, Math.Max(0, box.right - box.left) * MmX, Math.Max(0, box.bottom - box.top) * MmY);
                    if (kind <= 1 || boxMm.Width <= 0 || boxMm.Height <= 0)
                    {
                        clip = Geometry.Empty; clipIsRect = true; clipBounds = Rect.Empty; return;
                    }
                    if (kind == 2)
                    {
                        clip = new RectangleGeometry(boxMm); clip.Freeze();
                        clipIsRect = true; clipBounds = boxMm; return;
                    }
                    if (exact != null && !exact.IsEmpty())
                    {
                        Rect eb = exact.Bounds; double t = 0.06;
                        if (Math.Abs(eb.Left - boxMm.Left) < t && Math.Abs(eb.Top - boxMm.Top) < t && Math.Abs(eb.Right - boxMm.Right) < t && Math.Abs(eb.Bottom - boxMm.Bottom) < t)
                        {
                            if (exact.CanFreeze && !exact.IsFrozen) exact.Freeze();
                            clip = exact; clipIsRect = false; clipBounds = eb; return;
                        }
                    }
                    clip = FromRegion(rgn);
                    clipIsRect = false; clipBounds = boxMm;
                }
                finally { N.DeleteObject(rgn); N.DeleteObject(meta); }
            }

            Geometry FromRegion(IntPtr rgn)
            {
                int size = N.GetRegionData(rgn, 0, IntPtr.Zero);
                StreamGeometry g = new StreamGeometry();
                g.FillRule = FillRule.Nonzero;
                if (size < 32) return g;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    N.GetRegionData(rgn, size, buf);
                    int count = Marshal.ReadInt32(buf, 8);
                    // merge rectangles of consecutive bands that have the same left/right edge
                    List<int[]> rects = new List<int[]>();
                    Dictionary<long, int> open = new Dictionary<long, int>();
                    for (int i = 0; i < count; i++)
                    {
                        int o = 32 + i * 16;
                        int l = Marshal.ReadInt32(buf, o), t = Marshal.ReadInt32(buf, o + 4), r = Marshal.ReadInt32(buf, o + 8), b = Marshal.ReadInt32(buf, o + 12);
                        long key = ((long)l << 32) ^ (uint)r;
                        int idx;
                        if (open.TryGetValue(key, out idx) && rects[idx][3] == t) rects[idx][3] = b;
                        else { open[key] = rects.Count; rects.Add(new int[] { l, t, r, b }); }
                    }
                    using (StreamGeometryContext ctx = g.Open())
                    {
                        foreach (int[] r in rects)
                        {
                            ctx.BeginFigure(new Point(r[0] * MmX, r[1] * MmY), true, true);
                            ctx.LineTo(new Point(r[2] * MmX, r[1] * MmY), true, false);
                            ctx.LineTo(new Point(r[2] * MmX, r[3] * MmY), true, false);
                            ctx.LineTo(new Point(r[0] * MmX, r[3] * MmY), true, false);
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
                g.Freeze();
                return g;
            }

            // Returns the visible part of g (null when nothing is left).
            Geometry ApplyClip(Geometry g)
            {
                if (IsEmpty(g)) return null;
                if (clip == null) return g;
                if (clipBounds.IsEmpty) return null;
                Rect b = g.Bounds;
                if (!clipBounds.IntersectsWith(b)) return null;
                if (clipIsRect && clipBounds.Contains(b)) return g;
                Geometry r = Geometry.Combine(g, clip, GeometryCombineMode.Intersect, null, Tol, ToleranceType.Absolute);
                return IsEmpty(r) ? null : r;
            }

            void AddSolid(Geometry g, int rgb)
            {
                g = ApplyClip(g);
                if (g != null) Doc.Shapes.Add(VShape.Solid(g, rgb));
            }

            // ---------------------------------------------------------------- colors, pens, brushes

            int Rgb(uint colorRef)
            {
                if ((colorRef >> 24) == 1)
                {
                    IntPtr pal = N.GetCurrentObject(Hdc, 5);
                    N.PALETTEENTRY e;
                    if (pal != IntPtr.Zero && N.GetPaletteEntries(pal, (int)(colorRef & 0xFFFF), 1, out e) == 1)
                        return (e.r << 16) | (e.g << 8) | e.b;
                    return 0;
                }
                return (int)(((colorRef & 0xFF) << 16) | (colorRef & 0xFF00) | ((colorRef >> 16) & 0xFF));
            }

            PenInfo GetPen()
            {
                IntPtr h = N.GetCurrentObject(Hdc, 1);
                if (h == IntPtr.Zero) return null;
                PenInfo pen = new PenInfo();
                int style, width; uint color; uint[] entries = null; bool ext = N.GetObjectType(h) == 11;
                if (ext)
                {
                    int size = N.GetObject(h, 0, IntPtr.Zero);
                    if (size < 20 + IntPtr.Size) return null;
                    IntPtr buf = Marshal.AllocHGlobal(size);
                    try
                    {
                        if (N.GetObject(h, size, buf) == 0) return null;
                        style = Marshal.ReadInt32(buf, 0); width = Marshal.ReadInt32(buf, 4);
                        if (Marshal.ReadInt32(buf, 8) == 1) return null;   // BS_NULL
                        color = (uint)Marshal.ReadInt32(buf, 12);
                        int nOff = 16 + IntPtr.Size;
                        int n = Marshal.ReadInt32(buf, nOff);
                        if (n > 0 && nOff + 4 + n * 4 <= size)
                        {
                            entries = new uint[n];
                            for (int i = 0; i < n; i++) entries[i] = (uint)Marshal.ReadInt32(buf, nOff + 4 + i * 4);
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
                else
                {
                    N.LOGPEN lp;
                    if (N.GetObject(h, Marshal.SizeOf(typeof(N.LOGPEN)), out lp) == 0) return null;
                    style = (int)lp.style; width = lp.widthX; color = lp.color;
                    if (h == N.GetStockObject(19)) color = N.GetDCPenColor(Hdc);
                }
                int st = style & 0xF;
                if (st == 5) return null;   // PS_NULL
                pen.Rgb = Rgb(color);
                bool geometric = ext ? (style & 0xF0000) == 0x10000 : width > 1;
                pen.Cosmetic = !geometric && (ext || width <= 0);
                pen.Width = pen.Cosmetic ? 0 : Math.Max(1, width);
                if (ext && geometric)
                {
                    int cap = style & 0xF00, join = style & 0xF000;
                    pen.Cap = cap == 0x100 ? PenLineCap.Square : cap == 0x200 ? PenLineCap.Flat : PenLineCap.Round;
                    pen.Join = join == 0x1000 ? PenLineJoin.Bevel : join == 0x2000 ? PenLineJoin.Miter : PenLineJoin.Round;
                    pen.DashPreset = st >= 1 && st <= 4;
                    if (st == 1) pen.Dash = new double[] { 3, 1 };
                    else if (st == 2) pen.Dash = new double[] { 1, 1 };
                    else if (st == 3) pen.Dash = new double[] { 3, 1, 1, 1 };
                    else if (st == 4) pen.Dash = new double[] { 3, 1, 1, 1, 1, 1 };
                    else if (st == 7 && entries != null)
                    {
                        pen.Dash = new double[entries.Length];
                        for (int i = 0; i < entries.Length; i++) pen.Dash[i] = entries[i] / pen.Width;
                    }
                }
                else if (!geometric)
                {
                    // thin pens: dash patterns are counted in device pixels
                    pen.Cap = PenLineCap.Flat;
                    pen.DashInPixels = true;
                    if (st == 1) pen.Dash = new double[] { 18, 6 };
                    else if (st == 2) pen.Dash = new double[] { 3, 3 };
                    else if (st == 3) pen.Dash = new double[] { 9, 6, 3, 6 };
                    else if (st == 4) pen.Dash = new double[] { 9, 3, 3, 3, 3, 3 };
                    else if (st == 8) pen.Dash = new double[] { 1, 1 };
                    else if (st == 7 && entries != null)
                    {
                        pen.Dash = new double[entries.Length];
                        for (int i = 0; i < entries.Length; i++) pen.Dash[i] = entries[i];
                    }
                }
                return pen;
            }

            BrushInfo GetBrush(IntPtr h)
            {
                if (h == IntPtr.Zero) h = N.GetCurrentObject(Hdc, 2);
                if (h == IntPtr.Zero) return null;
                N.LOGBRUSH lb;
                if (N.GetObject(h, Marshal.SizeOf(typeof(N.LOGBRUSH)), out lb) == 0) return null;
                if (lb.style == 1) return null;   // BS_NULL
                BrushInfo b = new BrushInfo();
                b.Handle = h; b.Style = (int)lb.style;
                b.Solid = lb.style == 0;
                uint color = lb.color;
                if (h == N.GetStockObject(18)) color = N.GetDCBrushColor(Hdc);
                b.Rgb = Rgb(color);
                return b;
            }

            // ---------------------------------------------------------------- fills and strokes

            void FillAndStroke(PathData p, bool fill, bool stroke) { FillAndStroke(p, fill, stroke, false); }

            void FillAndStroke(PathData p, bool fill, bool stroke, bool closeAll)
            {
                if (p == null || p.Count < 2) return;
                int rop2 = N.GetROP2(Hdc);
                if (rop2 == 11) return;   // R2_NOP
                if (fill)
                {
                    BrushInfo b = GetBrush(IntPtr.Zero);
                    if (b != null)
                    {
                        Geometry area = Build(p, CurrentFillRule(), false);
                        if (rop2 == 9 && !b.Solid && ditherStage == 1 && !IsEmpty(area))
                        {
                            // R2_MASKPEN with a mask pattern between two PATINVERTs: see Dither
                            Rect ab = area.Bounds, dr = ditherRect;
                            dr.Inflate(0.5, 0.5);
                            if (dr.Contains(ab) && DitherMask(area, b)) return;
                        }
                        FillGeometry(area, b, rop2);
                    }
                }
                if (stroke)
                {
                    PenInfo pen = GetPen();
                    if (pen != null)
                    {
                        if (rop2 == 1) pen.Rgb = 0; else if (rop2 == 16) pen.Rgb = 0xFFFFFF;
                        StreamGeometry line = Build(p, 0, p.Count, FillRule.Nonzero, true, closeAll);
                        if (!IsEmpty(line))
                        {
                            // quick reject before the (expensive) widening
                            bool visible = true;
                            if (clip != null)
                            {
                                Rect lb = line.Bounds;
                                if (clipBounds.IsEmpty) visible = false;
                                else { lb.Inflate(50, 50); visible = clipBounds.IntersectsWith(lb); }
                            }
                            if (visible) AddSolid(Widen(line, pen, LogicalToMm()), pen.Rgb);
                        }
                    }
                }
            }

            void FillGeometry(Geometry g, BrushInfo b, int rop2)
            {
                if (IsEmpty(g)) return;
                if (rop2 == 1) { AddSolid(g, 0); return; }
                if (rop2 == 16) { AddSolid(g, 0xFFFFFF); return; }
                if (b.Solid) { AddSolid(g, b.Rgb); return; }
                g = ApplyClip(g);
                if (g == null) return;
                PatternFill(g, b);
            }

            // Hatched / pattern brushes: render the brush with GDI into a picture covering the shape.
            void PatternFill(Geometry g, BrushInfo b)
            {
                Rect r = g.Bounds;
                double px = Math.Min(0.5, Math.Max(RefPxMm, 25.4 / 600));
                int w, h;
                while (true)
                {
                    w = Math.Max(1, (int)Math.Ceiling(r.Width / px)); h = Math.Max(1, (int)Math.Ceiling(r.Height / px));
                    if ((long)w * h <= MaxRenderPixels) break;
                    px *= 2;
                }
                bool transparent = b.Style == 2 && N.GetBkMode(Hdc) == 1;   // hatch lines only
                int[] onWhite = RenderBrush(b, w, h, r, px, 0xFFFFFF);
                if (onWhite == null) { AddSolid(g, b.Rgb); return; }
                if (transparent)
                {
                    int[] onBlack = RenderBrush(b, w, h, r, px, 0x000000);
                    if (onBlack != null)
                        for (int i = 0; i < onWhite.Length; i++)
                            onWhite[i] = ((onWhite[i] ^ onBlack[i]) & 0xFFFFFF) == 0 ? (onWhite[i] | unchecked((int)0xFF000000)) : 0x00FFFFFF;
                }
                Rect ir = new Rect(r.Left, r.Top, w * px, h * px);
                Doc.Shapes.Add(VShape.Picture(g, MakeBitmap(onWhite, w, h, transparent), ir));
            }

            int[] RenderBrush(BrushInfo b, int w, int h, Rect r, double px, int background)
            {
                using (Dib d = new Dib(w, h))
                {
                    d.Fill(background);
                    N.SetBkMode(d.Dc, N.GetBkMode(Hdc));
                    N.SetBkColor(d.Dc, N.GetBkColor(Hdc));
                    N.SetTextColor(d.Dc, N.GetTextColor(Hdc));
                    int ox = (int)Math.Floor(r.Left / px), oy = (int)Math.Floor(r.Top / px);
                    N.SetBrushOrgEx(d.Dc, -(((ox % 8) + 8) % 8), -(((oy % 8) + 8) % 8), IntPtr.Zero);
                    // Rectangle (not FillRect/PatBlt): only shape fills honor the TRANSPARENT background mode
                    IntPtr oldBrush = N.SelectObject(d.Dc, b.Handle), oldPen = N.SelectObject(d.Dc, N.GetStockObject(8));
                    bool ok = oldBrush != IntPtr.Zero && N.Rectangle(d.Dc, 0, 0, w + 1, h + 1);
                    N.SelectObject(d.Dc, oldBrush); N.SelectObject(d.Dc, oldPen);
                    if (!ok) return null;
                    return d.Pixels();
                }
            }

            // Stroke outline of 'line' (mm) for the pen. m = logical -> mm (pen widths are logical units).
            Geometry Widen(Geometry line, PenInfo pen, Matrix m)
            {
                double det = m.M11 * m.M22 - m.M12 * m.M21;
                double s = Math.Sqrt(Math.Abs(det));
                double a = m.M11 * m.M11 + m.M12 * m.M12, b = m.M21 * m.M21 + m.M22 * m.M22, dot = m.M11 * m.M21 + m.M12 * m.M22;
                double mx = Math.Max(a, b);
                bool similar = pen.Cosmetic || mx <= 0 || (Math.Abs(a - b) <= 0.02 * mx && Math.Abs(dot) <= 0.01 * mx);
                double cosmeticMm = Math.Min(0.3, RefPxMm);
                double wMm = pen.Cosmetic ? cosmeticMm : pen.Width * s;
                bool thin = wMm < MinStrokeMm;
                if (thin) { wMm = MinStrokeMm; similar = true; }
                if (s <= 0) similar = true;

                Pen wp = new Pen(Brushes.Black, wMm);
                wp.StartLineCap = pen.Cap; wp.EndLineCap = pen.Cap; wp.DashCap = pen.Cap;
                wp.LineJoin = pen.Join;
                if (pen.Join == PenLineJoin.Miter)
                {
                    float limit;
                    wp.MiterLimit = N.GetMiterLimit(Hdc, out limit) && limit >= 1 ? limit : 10;
                }
                if (pen.Dash != null && pen.Dash.Length > 0)
                {
                    double[] d = new double[pen.Dash.Length];
                    double sum = 0;
                    for (int i = 0; i < d.Length; i++)
                    {
                        if (pen.DashInPixels) d[i] = pen.Dash[i] * Math.Max(cosmeticMm, 0.04) / wMm;
                        else d[i] = thin ? pen.Dash[i] * (pen.Width * s) / wMm : pen.Dash[i];
                        if (pen.DashPreset && pen.Cap != PenLineCap.Flat)
                        {
                            // GDI's preset styles count the caps as part of the dash, WPF adds them (verified)
                            if (i % 2 == 0) d[i] = Math.Max(0.01, d[i] - 1); else d[i] += 1;
                        }
                        sum += d[i];
                    }
                    if (sum > 0.05) wp.DashStyle = new DashStyle(d, 0);
                }

                PathGeometry wide;
                if (similar)
                {
                    wide = line.GetWidenedPathGeometry(wp, Tol, ToleranceType.Absolute);
                }
                else
                {
                    // non-uniform scaling: widen in logical space, then transform the outline
                    Matrix inv = m; inv.Invert();
                    Geometry lg = line.Clone();
                    lg.Transform = new MatrixTransform(inv);
                    wp.Thickness = pen.Width;
                    PathGeometry wl = lg.GetWidenedPathGeometry(wp, Tol / s, ToleranceType.Absolute);
                    wl.Transform = new MatrixTransform(m);
                    wide = wl;
                }
                wide.FillRule = FillRule.Nonzero;
                // one clean outline (the widened pieces overlap at joins and dashes)
                PathGeometry outline = wide.GetOutlinedPathGeometry(Tol, ToleranceType.Absolute);
                outline.FillRule = FillRule.Nonzero;
                return outline;
            }

            // ---------------------------------------------------------------- text

            void Text(int type)
            {
                int options = 0, nChars = 1; bool single = false; int rclOff = 0;
                if (type == 83 || type == 84) { nChars = I(44); options = I(52); rclOff = 56; single = true; }
                else if (type == 108) { nChars = I(16); options = I(20); rclOff = (options & 0x100) != 0 ? 0 : 36; single = true; }
                int rop2 = N.GetROP2(Hdc);

                // very large fonts: GDI's glyph outlines overflow above ~32000 device units per em
                int shrink = 1;
                IntPtr font = N.GetCurrentObject(Hdc, 6);
                byte[] lf = new byte[92];
                bool haveFont = font != IntPtr.Zero && N.GetObject(font, 92, lf) > 0;
                Matrix dev = LogicalToDevice();
                double ys = Math.Sqrt(dev.M21 * dev.M21 + dev.M22 * dev.M22), xs = Math.Sqrt(dev.M11 * dev.M11 + dev.M12 * dev.M12);
                double em = Math.Abs(haveFont ? BitConverter.ToInt32(lf, 0) : 16);
                if (em == 0) em = 16;
                em *= Math.Max(xs, ys);
                if (em > 12000) shrink = (int)Math.Ceiling(em / 8000);

                N.POINT cp0; N.GetCurrentPositionEx(Hdc, out cp0);
                int oldBk = N.SetBkMode(Hdc, 1);   // TRANSPARENT: glyphs only, no character cells in the path
                PathData glyphs = PlayIntoPath(shrink);
                bool direct = false;
                if (glyphs.Count == 0 && nChars > 0 && (type == 83 || type == 84))
                {
                    direct = true;
                    N.MoveToEx(Hdc, cp0.x, cp0.y, IntPtr.Zero);
                    glyphs = PlayIntoPath(shrink, true);
                }
                N.POINT cp1; N.GetCurrentPositionEx(Hdc, out cp1);
                IntPtr substitute = IntPtr.Zero, oldFont = IntPtr.Zero;
                if (glyphs.Count == 0 && nChars > 0 && haveFont)
                {
                    // bitmap / vector fonts give no outlines: use Arial with the same metrics
                    lf[24] = 7;   // OUT_TT_ONLY_PRECIS
                    byte[] face = System.Text.Encoding.Unicode.GetBytes("Arial\0");
                    Array.Clear(lf, 28, 64);
                    Buffer.BlockCopy(face, 0, lf, 28, face.Length);
                    substitute = N.CreateFontIndirectW(lf);
                    if (substitute != IntPtr.Zero)
                    {
                        oldFont = N.SelectObject(Hdc, substitute);
                        N.MoveToEx(Hdc, cp0.x, cp0.y, IntPtr.Zero);
                        glyphs = PlayIntoPath(shrink, direct);
                        N.GetCurrentPositionEx(Hdc, out cp1);
                    }
                }
                try
                {
                    Matrix m = LogicalToMm();
                    bool opaqueRect = single && rclOff != 0 && (options & 2) != 0;
                    Geometry rcl = null;
                    if (single && rclOff != 0 && (options & 6) != 0)
                        rcl = Quad(m, I(rclOff), I(rclOff + 4), I(rclOff + 8), I(rclOff + 12));
                    int bk = Rgb(N.GetBkColor(Hdc));
                    if (rop2 != 11)
                    {
                        if (opaqueRect && rcl != null) AddSolid(rcl, bk);
                        if (oldBk == 2 && single)
                        {
                            // OPAQUE background mode: GDI puts the text cell in front of the glyphs in the path
                            N.SetBkMode(Hdc, 2);
                            N.MoveToEx(Hdc, cp0.x, cp0.y, IntPtr.Zero);
                            PathData both = PlayIntoPath(shrink, direct);
                            int extra = both.Count - glyphs.Count;
                            if (extra >= 3) AddSolid(Build(both, 0, extra, FillRule.Nonzero, false, false), bk);
                        }
                        if (glyphs.Count >= 3)
                        {
                            Geometry g = Build(glyphs, FillRule.Nonzero, false);
                            if ((options & 4) != 0 && rcl != null && !IsEmpty(g))
                                g = Geometry.Combine(g, rcl, GeometryCombineMode.Intersect, null, Tol, ToleranceType.Absolute);
                            int color = Rgb(N.GetTextColor(Hdc));
                            if (rop2 == 1) color = 0; else if (rop2 == 16) color = 0xFFFFFF;
                            AddSolid(g, color);
                        }
                    }
                }
                finally
                {
                    N.SetBkMode(Hdc, oldBk);
                    N.MoveToEx(Hdc, cp1.x, cp1.y, IntPtr.Zero);
                    if (substitute != IntPtr.Zero)
                    {
                        N.SelectObject(Hdc, oldFont);
                        N.DeleteObject(substitute);
                    }
                }
            }

            // ---------------------------------------------------------------- pictures

            // Decodes (a part of) the DIB stored in the current record with GDI (all bit depths and
            // compressions GDI knows). Source rectangle in StretchDIBits convention. Pixels 0xFFRRGGBB.
            int[] DecodeDib(int offBmi, int offBits, int usage, int xs, int ys, int cxs, int cys, out int w, out int h)
            {
                w = Math.Abs(cxs); h = Math.Abs(cys);
                if (w == 0 || h == 0) return null;
                double f = Math.Sqrt((double)MaxPicturePixels / ((double)w * h));
                if (f < 1) { w = Math.Max(1, (int)(w * f)); h = Math.Max(1, (int)(h * f)); }
                IntPtr bmi = new IntPtr(rec.ToInt64() + offBmi), bits = new IntPtr(rec.ToInt64() + offBits);
                using (Dib d = new Dib(w, h))
                {
                    d.Fill(0xFFFFFF);
                    N.SetStretchBltMode(d.Dc, f < 1 ? 4 : 3);   // HALFTONE when shrinking, else COLORONCOLOR
                    N.StretchDIBits(d.Dc, 0, 0, w, h, xs, ys, cxs, cys, bits, bmi, usage, 0x00CC0020);
                    int[] px = d.Pixels();
                    for (int i = 0; i < px.Length; i++) px[i] |= unchecked((int)0xFF000000);
                    return px;
                }
            }

            bool DibInfo(int offBmi, int cbBmi, out int w, out int h, out bool bottomUp, out int bpp, out int compression)
            {
                w = h = bpp = compression = 0; bottomUp = true;
                if (offBmi <= 0 || cbBmi < 12 || offBmi + cbBmi > recSize) return false;
                int size = I(offBmi);
                if (size == 12)
                {
                    w = Marshal.ReadInt16(rec, offBmi + 4) & 0xFFFF; h = Marshal.ReadInt16(rec, offBmi + 6) & 0xFFFF;
                    bpp = Marshal.ReadInt16(rec, offBmi + 10);
                }
                else
                {
                    if (cbBmi < 40) return false;
                    w = I(offBmi + 4); h = I(offBmi + 8);
                    bpp = Marshal.ReadInt16(rec, offBmi + 14); compression = I(offBmi + 16);
                    if (h < 0) { h = -h; bottomUp = false; }
                }
                return w > 0 && h > 0;
            }

            // EMR_STRETCHDIBITS / EMR_SETDIBITSTODEVICE
            void StretchDIBits(bool toDevice)
            {
                int xD = I(24), yD = I(28), xS = I(32), yS = I(36), cxS = I(40), cyS = I(44);
                int offBmi = I(48), cbBmi = I(52), offBits = I(56), cbBits = I(60), usage = I(64);
                uint rop = toDevice ? 0x00CC0020u : (uint)I(68);
                int cxD = toDevice ? cxS : I(72), cyD = toDevice ? cyS : I(76);
                int bw, bh, bpp, comp; bool bottomUp;
                bool hasSrc = DibInfo(offBmi, cbBmi, out bw, out bh, out bottomUp, out bpp, out comp) && offBits > 0 && cbBits > 0;
                Point l0 = new Point(xD, yD), l1 = new Point(xD + cxD, yD), l2 = new Point(xD, yD + cyD);
                if (!RopNeedsSource(rop) || !hasSrc) { RopWithoutSource(rop, l0, l1, l2); return; }
                int w, h;
                int[] px = DecodeDib(offBmi, offBits, usage, xS, yS, cxS, cyS, out w, out h);
                if (px == null) return;
                EmitRopPicture(rop, px, w, h, l0, l1, l2);
            }

            // EMR_BITBLT / STRETCHBLT / MASKBLT / ALPHABLEND / TRANSPARENTBLT (same record layout up to cbBitsSrc)
            void Blt(int type)
            {
                int xD = I(24), yD = I(28), cxD = I(32), cyD = I(36);
                uint rop = (uint)I(40);
                int xS = I(44), yS = I(48);
                int usage = I(80), offBmi = I(84), cbBmi = I(88), offBits = I(92), cbBits = I(96);
                Point l0 = new Point(xD, yD), l1 = new Point(xD + cxD, yD), l2 = new Point(xD, yD + cyD);
                int bw, bh, bpp, comp; bool bottomUp;
                bool hasSrc = DibInfo(offBmi, cbBmi, out bw, out bh, out bottomUp, out bpp, out comp) && offBits > 0 && cbBits > 0;
                bool plain = type == 76 || type == 77 || type == 78;
                if (!hasSrc || (plain && !RopNeedsSource(rop)))
                {
                    if (plain) RopWithoutSource(rop, l0, l1, l2);
                    return;
                }
                // source rectangle in bitmap pixels (top-down); the record's source transform is applied
                double sx = xS, sy = yS, sw, sh;
                if (type == 76 || type == 78) { sw = bw - xS; sh = bh - yS; }
                else { sw = I(100); sh = I(104); }
                float m11 = F(52), m12 = F(56), m21 = F(60), m22 = F(64), dx = F(68), dy = F(72);
                if (m12 == 0 && m21 == 0 && m11 != 0 && m22 != 0 && (m11 != 1 || m22 != 1 || dx != 0 || dy != 0))
                {
                    sx = sx * m11 + dx; sy = sy * m22 + dy;
                    if (type != 76 && type != 78) { sw *= m11; sh *= m22; }
                    else { sw = bw - sx; sh = bh - sy; }
                }
                int ix = (int)Math.Round(sx), iy = (int)Math.Round(sy), iw = (int)Math.Round(sw), ih = (int)Math.Round(sh);
                if (iw < 0) { ix += iw; iw = -iw; Point t = l0; l0 = l1; l1 = t; l2 = new Point(l2.X + (l0.X - l1.X), l2.Y + (l0.Y - l1.Y)); }
                if (ih < 0) { iy += ih; ih = -ih; Point t = l0; l0 = l2; l2 = t; l1 = new Point(l1.X + (l0.X - l2.X), l1.Y + (l0.Y - l2.Y)); }
                if (ix < 0 || iy < 0 || ix + iw > bw || iy + ih > bh || iw == 0 || ih == 0)
                {
                    // source partly outside the bitmap: keep it simple and use what is there
                    int nx = Math.Max(0, ix), ny = Math.Max(0, iy);
                    iw = Math.Min(bw, ix + iw) - nx; ih = Math.Min(bh, iy + ih) - ny; ix = nx; iy = ny;
                    if (iw <= 0 || ih <= 0) return;
                }

                if (type == 114)
                {
                    int sca = (int)((rop >> 16) & 0xFF); bool perPixel = ((rop >> 24) & 1) != 0 && bpp == 32 && (comp == 0 || comp == 3);
                    if (sca == 0) return;
                    int w, h; int[] px;
                    if (perPixel) { px = ReadArgb(offBmi, offBits, cbBits, bw, bh, bottomUp, ix, iy, iw, ih); w = iw; h = ih; }
                    else px = DecodeDib(offBmi, offBits, usage, ix, bottomUp ? bh - iy - ih : iy, iw, ih, out w, out h);
                    if (px == null) return;
                    bool anyAlpha = false;
                    for (int i = 0; i < px.Length; i++)
                    {
                        int c = px[i];
                        int a = perPixel ? (c >> 24) & 0xFF : 255;
                        int r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF;
                        if (perPixel && a > 0 && a < 255) { r = Math.Min(255, r * 255 / a); g = Math.Min(255, g * 255 / a); b = Math.Min(255, b * 255 / a); }
                        if (perPixel)
                        {
                            a = a * sca / 255;
                            if (a < 255) anyAlpha = true;
                            px[i] = (a << 24) | (r << 16) | (g << 8) | b;
                        }
                        else
                        {
                            // constant alpha only: blend over white
                            r = 255 - (255 - r) * sca / 255; g = 255 - (255 - g) * sca / 255; b = 255 - (255 - b) * sca / 255;
                            px[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
                        }
                    }
                    EmitPicture(MakeBitmap(px, w, h, anyAlpha), l0, l1, l2);
                    return;
                }

                int dw, dh;
                int[] pix = DecodeDib(offBmi, offBits, usage, ix, bottomUp ? bh - iy - ih : iy, iw, ih, out dw, out dh);
                if (pix == null) return;
                if (type == 116)
                {
                    int key = Rgb(rop) & 0xFFFFFF; bool any = false;
                    for (int i = 0; i < pix.Length; i++) if ((pix[i] & 0xFFFFFF) == key) { pix[i] = 0x00FFFFFF; any = true; }
                    EmitPicture(MakeBitmap(pix, dw, dh, any), l0, l1, l2);
                    return;
                }
                EmitRopPicture(rop, pix, dw, dh, l0, l1, l2);
            }

            float F(int off)
            {
                return off + 4 <= recSize ? BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(rec, off)), 0) : 0f;
            }

            // EMR_PLGBLT: destination is a parallelogram
            void PlgBlt()
            {
                Point l0 = new Point(I(24), I(28)), l1 = new Point(I(32), I(36)), l2 = new Point(I(40), I(44));
                int xS = I(48), yS = I(52), cxS = I(56), cyS = I(60);
                int usage = I(92), offBmi = I(96), cbBmi = I(100), offBits = I(104), cbBits = I(108);
                int bw, bh, bpp, comp; bool bottomUp;
                if (!DibInfo(offBmi, cbBmi, out bw, out bh, out bottomUp, out bpp, out comp) || offBits <= 0 || cbBits <= 0) return;
                if (xS < 0 || yS < 0 || cxS <= 0 || cyS <= 0 || xS + cxS > bw || yS + cyS > bh) { xS = 0; yS = 0; cxS = bw; cyS = bh; }
                int w, h;
                int[] px = DecodeDib(offBmi, offBits, usage, xS, bottomUp ? bh - yS - cyS : yS, cxS, cyS, out w, out h);
                if (px != null) EmitPicture(MakeBitmap(px, w, h, false), l0, l1, l2);
            }

            // 32bpp DIB with per-pixel alpha: raw pixels (premultiplied 0xAARRGGBB), rows top-down.
            int[] ReadArgb(int offBmi, int offBits, int cbBits, int bw, int bh, bool bottomUp, int x, int y, int w, int h)
            {
                if ((long)offBits + (long)bw * bh * 4 > recSize) return null;
                int[] px = new int[w * h];
                for (int r = 0; r < h; r++)
                {
                    int srcRow = bottomUp ? bh - 1 - (y + r) : y + r;
                    Marshal.Copy(new IntPtr(rec.ToInt64() + offBits + ((long)srcRow * bw + x) * 4), px, r * w, w);
                }
                return px;
            }

            static bool RopNeedsSource(uint rop)
            {
                uint r = (rop >> 16) & 0xFF;
                return ((r >> 2) & 0x33) != (r & 0x33);
            }

            // Raster operations that do not read a bitmap: pattern fill, blackness, whiteness.
            void RopWithoutSource(uint rop, Point l0, Point l1, Point l2)
            {
                uint r = (rop >> 16) & 0xFF;
                Matrix m = LogicalToMm();
                Geometry g = Quad(m, l0, l1, l2);
                if (r == 0xF0) { BrushInfo b = GetBrush(IntPtr.Zero); if (b != null) FillGeometry(g, b, 13); }
                else if (r == 0x00) AddSolid(g, 0);
                else if (r == 0xFF) AddSolid(g, 0xFFFFFF);
                else if (r == 0x5A || r == 0xA0) Dither(r, g);
                if (r != 0x5A && r != 0xA0) ditherStage = 0;
            }

            // GDI+ (and so PowerPoint / Word) draws half-transparent fills in plain EMF records as a dither:
            // PATINVERT with the color, AND with a monochrome mask pattern, PATINVERT with the color again.
            // Result: the color where the mask is black. That is a transparency of (share of black mask pixels);
            // emitted as the color blended over white.
            // The mask may also be a path filled with the mask pattern and ROP2 = R2_MASKPEN (non-rectangular shapes).
            int ditherStage, ditherRgb; double ditherAlpha; Rect ditherRect; Geometry ditherArea;

            bool DitherMask(Geometry area, BrushInfo mask)
            {
                int[] px = RenderBrush(mask, 8, 8, new Rect(0, 0, 8, 8), 1, 0xFFFFFF);
                if (px == null) { ditherStage = 0; return false; }
                int black = 0;
                for (int i = 0; i < px.Length; i++) if ((px[i] & 0xFFFFFF) == 0) black++;
                ditherAlpha = black / 64.0;
                ditherArea = area;
                ditherStage = 2;
                return true;
            }

            void Dither(uint r, Geometry g)
            {
                Rect gb = g.Bounds;
                bool same = ditherStage > 0 && Math.Abs(gb.Left - ditherRect.Left) < 0.3 && Math.Abs(gb.Top - ditherRect.Top) < 0.3
                    && Math.Abs(gb.Right - ditherRect.Right) < 0.3 && Math.Abs(gb.Bottom - ditherRect.Bottom) < 0.3;
                BrushInfo b = GetBrush(IntPtr.Zero);
                if (b == null) { ditherStage = 0; return; }
                if (r == 0x5A)
                {
                    if (ditherStage == 2 && same && b.Solid && b.Rgb == ditherRgb)
                    {
                        ditherStage = 0;
                        if (ditherAlpha <= 0.001) return;
                        int cr = (ditherRgb >> 16) & 255, cg = (ditherRgb >> 8) & 255, cb = ditherRgb & 255;
                        cr = 255 - (int)Math.Round((255 - cr) * ditherAlpha); cg = 255 - (int)Math.Round((255 - cg) * ditherAlpha); cb = 255 - (int)Math.Round((255 - cb) * ditherAlpha);
                        AddSolid(ditherArea ?? g, (cr << 16) | (cg << 8) | cb);
                        ditherArea = null;
                        return;
                    }
                    if (b.Solid) { ditherStage = 1; ditherRgb = b.Rgb; ditherRect = gb; }
                    else ditherStage = 0;
                    return;
                }
                // 0xA0: destination AND pattern
                if (ditherStage != 1 || !same) { ditherStage = 0; return; }
                DitherMask(g, b);
            }

            static Geometry Quad(Matrix m, Point l0, Point l1, Point l2)
            {
                Point p0 = m.Transform(l0), p1 = m.Transform(l1), p2 = m.Transform(l2);
                Point p3 = new Point(p1.X + p2.X - p0.X, p1.Y + p2.Y - p0.Y);
                StreamGeometry g = new StreamGeometry();
                using (StreamGeometryContext ctx = g.Open())
                {
                    ctx.BeginFigure(p0, true, true);
                    ctx.LineTo(p1, true, false); ctx.LineTo(p3, true, false); ctx.LineTo(p2, true, false);
                }
                return g;
            }

            int[] maskPx; int maskW, maskH; Point maskOrigin;

            void EmitRopPicture(uint rop, int[] px, int w, int h, Point l0, Point l1, Point l2)
            {
                uint r = (rop >> 16) & 0xFF;
                bool alpha = false;
                Point origin = LogicalToMm().Transform(l0);
                if (r == 0xEE)
                {
                    // SRCPAINT with a mask (white = picture area), followed by SRCAND with the picture: the way
                    // GDI+ / Office draw pictures with transparent parts. Keep the mask for the next record.
                    maskPx = px; maskW = w; maskH = h; maskOrigin = origin;
                    return;
                }
                if (r == 0x88)
                {
                    bool paired = maskPx != null && maskW == w && maskH == h && Math.Abs(maskOrigin.X - origin.X) < 0.3 && Math.Abs(maskOrigin.Y - origin.Y) < 0.3;
                    for (int i = 0; i < px.Length; i++)
                    {
                        // without a mask: SRCAND with white leaves the background untouched -> transparent
                        bool clear = paired ? (maskPx[i] & 0xFFFFFF) == 0 : (px[i] & 0xFFFFFF) == 0xFFFFFF;
                        if (clear) { px[i] = 0x00FFFFFF; alpha = true; }
                    }
                    maskPx = null;
                }
                else if (r == 0x33)
                {
                    for (int i = 0; i < px.Length; i++) px[i] ^= 0xFFFFFF;   // NOTSRCCOPY
                }
                else if (r != 0xCC && r != 0xC0) return;   // SRCCOPY, MERGECOPY; XOR / OR tricks are not supported
                EmitPicture(MakeBitmap(px, w, h, alpha), l0, l1, l2);
            }

            // Places a picture: l0 = logical position of its top-left corner, l1 = top-right, l2 = bottom-left.
            void EmitPicture(System.Drawing.Bitmap bmp, Point l0, Point l1, Point l2)
            {
                Matrix m = LogicalToMm();
                Point p0 = m.Transform(l0), p1 = m.Transform(l1), p2 = m.Transform(l2);
                const double eps = 0.005;
                if (Math.Abs(p1.Y - p0.Y) < eps && Math.Abs(p2.X - p0.X) < eps)
                {
                    bool flipX = p1.X < p0.X, flipY = p2.Y < p0.Y;
                    Rect r = new Rect(Math.Min(p0.X, p1.X), Math.Min(p0.Y, p2.Y), Math.Abs(p1.X - p0.X), Math.Abs(p2.Y - p0.Y));
                    if (r.Width <= 0 || r.Height <= 0) { bmp.Dispose(); return; }
                    if (flipX && flipY) bmp.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipXY);
                    else if (flipX) bmp.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipX);
                    else if (flipY) bmp.RotateFlip(System.Drawing.RotateFlipType.RotateNoneFlipY);
                    Geometry area = ApplyClip(new RectangleGeometry(r));
                    if (area == null) { bmp.Dispose(); return; }
                    Doc.Shapes.Add(VShape.Picture(area, bmp, r));
                    return;
                }

                // rotated / skewed: render into an axis-aligned picture with transparent corners
                Point p3 = new Point(p1.X + p2.X - p0.X, p1.Y + p2.Y - p0.Y);
                double minX = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X)), maxX = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
                double minY = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y)), maxY = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
                double lenX = (p1 - p0).Length, lenY = (p2 - p0).Length;
                if (lenX <= 0 || lenY <= 0 || maxX - minX <= 0 || maxY - minY <= 0) { bmp.Dispose(); return; }
                double pxMm = Math.Max(Math.Min(lenX / bmp.Width, lenY / bmp.Height), 25.4 / 600);
                int w, h;
                while (true)
                {
                    w = Math.Max(1, (int)Math.Ceiling((maxX - minX) / pxMm)); h = Math.Max(1, (int)Math.Ceiling((maxY - minY) / pxMm));
                    if ((long)w * h <= MaxPicturePixels) break;
                    pxMm *= 1.5;
                }
                Geometry quad = ApplyClip(Quad(m, l0, l1, l2));
                if (quad == null) { bmp.Dispose(); return; }
                System.Drawing.Bitmap outBmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(outBmp))
                {
                    g.Clear(System.Drawing.Color.FromArgb(0, 255, 255, 255));
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    System.Drawing.PointF[] dst = new System.Drawing.PointF[]
                    {
                        new System.Drawing.PointF((float)((p0.X - minX) / pxMm), (float)((p0.Y - minY) / pxMm)),
                        new System.Drawing.PointF((float)((p1.X - minX) / pxMm), (float)((p1.Y - minY) / pxMm)),
                        new System.Drawing.PointF((float)((p2.X - minX) / pxMm), (float)((p2.Y - minY) / pxMm))
                    };
                    g.DrawImage(bmp, dst);
                }
                bmp.Dispose();
                Doc.Shapes.Add(VShape.Picture(quad, outBmp, new Rect(minX, minY, w * pxMm, h * pxMm)));
            }

            // EMR_GRADIENTFILL: let GDI render the gradient into a picture over its bounding box.
            void GradientFill()
            {
                int nVer = I(24), nMesh = I(28), mode = I(32);
                int vOff = 36, mOff = 36 + nVer * 16;
                bool triangles = mode == 2;
                int per = triangles ? 3 : 2;
                if (nVer <= 0 || nMesh <= 0 || (long)mOff + (long)nMesh * per * 4 > recSize) return;
                Matrix m = LogicalToMm();
                StreamGeometry area = new StreamGeometry();
                area.FillRule = FillRule.Nonzero;
                using (StreamGeometryContext ctx = area.Open())
                {
                    for (int i = 0; i < nMesh; i++)
                    {
                        int a = I(mOff + i * per * 4), b = I(mOff + i * per * 4 + 4), c = triangles ? I(mOff + i * per * 4 + 8) : 0;
                        if (a < 0 || a >= nVer || b < 0 || b >= nVer || c < 0 || c >= nVer) continue;
                        Point pa = new Point(I(vOff + a * 16), I(vOff + a * 16 + 4)), pb = new Point(I(vOff + b * 16), I(vOff + b * 16 + 4));
                        if (triangles)
                        {
                            Point pc = new Point(I(vOff + c * 16), I(vOff + c * 16 + 4));
                            ctx.BeginFigure(m.Transform(pa), true, true);
                            ctx.LineTo(m.Transform(pb), true, false); ctx.LineTo(m.Transform(pc), true, false);
                        }
                        else
                        {
                            ctx.BeginFigure(m.Transform(pa), true, true);
                            ctx.LineTo(m.Transform(new Point(pb.X, pa.Y)), true, false);
                            ctx.LineTo(m.Transform(pb), true, false);
                            ctx.LineTo(m.Transform(new Point(pa.X, pb.Y)), true, false);
                        }
                    }
                }
                Geometry visible = ApplyClip(area);
                if (visible == null) return;
                Rect r = area.Bounds;
                double px = 0.1;
                int w, h;
                while (true)
                {
                    w = Math.Max(2, (int)Math.Ceiling(r.Width / px)); h = Math.Max(2, (int)Math.Ceiling(r.Height / px));
                    if ((long)w * h <= MaxRenderPixels) break;
                    px *= 1.5;
                }
                using (Dib d = new Dib(w, h))
                {
                    d.Fill(0xFFFFFF);
                    Matrix t = m;
                    t.Append(new Matrix(1 / px, 0, 0, 1 / px, -r.Left / px, -r.Top / px));
                    N.SetGraphicsMode(d.Dc, 2);
                    N.XFORM x = new N.XFORM();
                    x.eM11 = (float)t.M11; x.eM12 = (float)t.M12; x.eM21 = (float)t.M21; x.eM22 = (float)t.M22; x.eDx = (float)t.OffsetX; x.eDy = (float)t.OffsetY;
                    N.SetWorldTransform(d.Dc, ref x);
                    bool ok = N.GdiGradientFill(d.Dc, new IntPtr(rec.ToInt64() + vOff), nVer, new IntPtr(rec.ToInt64() + mOff), nMesh, mode);
                    if (!ok)
                    {
                        // fallback: average color of the vertices
                        long rr = 0, gg = 0, bb = 0;
                        for (int i = 0; i < nVer; i++)
                        {
                            rr += (Marshal.ReadInt16(rec, vOff + i * 16 + 8) & 0xFFFF) >> 8;
                            gg += (Marshal.ReadInt16(rec, vOff + i * 16 + 10) & 0xFFFF) >> 8;
                            bb += (Marshal.ReadInt16(rec, vOff + i * 16 + 12) & 0xFFFF) >> 8;
                        }
                        Doc.Shapes.Add(VShape.Solid(visible, (int)(((rr / nVer) << 16) | ((gg / nVer) << 8) | (bb / nVer))));
                        return;
                    }
                    int[] pix = d.Pixels();
                    Doc.Shapes.Add(VShape.Picture(visible, MakeBitmap(pix, w, h, false), new Rect(r.Left, r.Top, w * px, h * px)));
                }
            }

            // EMR_FILLRGN / EMR_FRAMERGN / EMR_PAINTRGN: region rectangles are taken as logical units (current transform).
            void Region(int type)
            {
                int cb = I(24);
                int dataOff = type == 71 ? 32 : type == 72 ? 40 : 28;
                if (cb < 32 || dataOff + cb > recSize) return;
                int count = I(dataOff + 8);
                if (count <= 0 || dataOff + 32 + (long)count * 16 > recSize) return;
                Matrix m = LogicalToMm();
                bool axis = Math.Abs(m.M12) < 1e-9 && Math.Abs(m.M21) < 1e-9;
                StreamGeometry g = new StreamGeometry();
                g.FillRule = FillRule.Nonzero;
                using (StreamGeometryContext ctx = g.Open())
                {
                    for (int i = 0; i < count; i++)
                    {
                        int o = dataOff + 32 + i * 16;
                        double l = I(o), t = I(o + 4), r = I(o + 8), b = I(o + 12);
                        ctx.BeginFigure(m.Transform(new Point(l, t)), true, true);
                        ctx.LineTo(m.Transform(new Point(r, t)), true, false);
                        ctx.LineTo(m.Transform(new Point(r, b)), true, false);
                        ctx.LineTo(m.Transform(new Point(l, b)), true, false);
                    }
                }
                if (IsEmpty(g)) return;
                BrushInfo brush;
                if (type == 74) brush = GetBrush(IntPtr.Zero);
                else
                {
                    int ih = I(28);
                    IntPtr h = (ih & 0x80000000) != 0 ? N.GetStockObject(ih & 0x7FFFFFFF)
                        : (ih > 0 && ih < nObj ? Marshal.ReadIntPtr(table, ih * IntPtr.Size) : IntPtr.Zero);
                    if (h == IntPtr.Zero) return;
                    brush = GetBrush(h);
                }
                if (brush == null) return;
                Geometry area = g;
                if (type == 72)
                {
                    // frame: a band of the given width along the inside of the region's border
                    double s = Math.Sqrt(Math.Abs(m.M11 * m.M22 - m.M12 * m.M21));
                    double wMm = Math.Max(MinStrokeMm, Math.Max(Math.Abs(I(32)), Math.Abs(I(36))) * s);
                    PathGeometry outline = g.GetOutlinedPathGeometry(Tol, ToleranceType.Absolute);
                    Pen wp = new Pen(Brushes.Black, wMm * 2);
                    wp.LineJoin = PenLineJoin.Miter;
                    PathGeometry band = outline.GetWidenedPathGeometry(wp, Tol, ToleranceType.Absolute);
                    band.FillRule = FillRule.Nonzero;
                    area = Geometry.Combine(band, outline, GeometryCombineMode.Intersect, null, Tol, ToleranceType.Absolute);
                }
                FillGeometry(area, brush, N.GetROP2(Hdc));
            }
        }

        // ------------------------------------------------------------------ Win32

        static class N
        {
            [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; }
            [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
            [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
            [StructLayout(LayoutKind.Sequential)] public struct XFORM { public float eM11, eM12, eM21, eM22, eDx, eDy; }
            [StructLayout(LayoutKind.Sequential)] public struct METAFILEPICT { public int mm, xExt, yExt; public IntPtr hMF; }
            [StructLayout(LayoutKind.Sequential)] public struct LOGPEN { public uint style; public int widthX, widthY; public uint color; }
            [StructLayout(LayoutKind.Sequential)] public struct LOGBRUSH { public uint style; public uint color; public IntPtr hatch; }
            [StructLayout(LayoutKind.Sequential)] public struct PALETTEENTRY { public byte r, g, b, flags; }
            [StructLayout(LayoutKind.Sequential)]
            public struct BITMAPINFOHEADER
            {
                public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
                public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            }

            public delegate int EnumProc(IntPtr hdc, IntPtr table, IntPtr record, int nObj, IntPtr data);

            const string G = "gdi32.dll";
            [DllImport(G)] public static extern IntPtr SetEnhMetaFileBits(int size, byte[] data);
            [DllImport(G)] public static extern int GetEnhMetaFileBits(IntPtr hemf, int size, byte[] data);
            [DllImport(G)] public static extern bool DeleteEnhMetaFile(IntPtr hemf);
            [DllImport(G)] public static extern IntPtr SetWinMetaFileBits(int size, byte[] data, IntPtr hdcRef, ref METAFILEPICT mfp);
            [DllImport(G)] public static extern IntPtr SetWinMetaFileBits(int size, byte[] data, IntPtr hdcRef, IntPtr mfp);
            [DllImport(G)] public static extern bool EnumEnhMetaFile(IntPtr hdc, IntPtr hemf, EnumProc proc, IntPtr data, ref RECT rect);
            [DllImport(G)] public static extern bool PlayEnhMetaFileRecord(IntPtr hdc, IntPtr table, IntPtr record, int nObj);
            [DllImport(G)] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
            [DllImport(G)] public static extern bool DeleteDC(IntPtr hdc);
            [DllImport(G)] public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, int usage, out IntPtr bits, IntPtr section, int offset);
            [DllImport(G)] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
            [DllImport(G)] public static extern bool DeleteObject(IntPtr obj);
            [DllImport(G)] public static extern bool GdiFlush();
            [DllImport(G)] public static extern bool BeginPath(IntPtr hdc);
            [DllImport(G)] public static extern bool EndPath(IntPtr hdc);
            [DllImport(G)] public static extern bool AbortPath(IntPtr hdc);
            [DllImport(G)] public static extern int GetPath(IntPtr hdc, [Out] POINT[] pts, [Out] byte[] types, int n);
            [DllImport(G)] public static extern bool GetWorldTransform(IntPtr hdc, out XFORM x);
            [DllImport(G)] public static extern bool SetWorldTransform(IntPtr hdc, ref XFORM x);
            [DllImport(G)] public static extern bool ModifyWorldTransform(IntPtr hdc, IntPtr x, int mode);
            [DllImport(G)] public static extern int GetGraphicsMode(IntPtr hdc);
            [DllImport(G)] public static extern int SetGraphicsMode(IntPtr hdc, int mode);
            [DllImport(G)] public static extern int GetMapMode(IntPtr hdc);
            [DllImport(G)] public static extern int SetMapMode(IntPtr hdc, int mode);
            [DllImport(G)] public static extern bool GetWindowExtEx(IntPtr hdc, out SIZE s);
            [DllImport(G)] public static extern bool GetViewportExtEx(IntPtr hdc, out SIZE s);
            [DllImport(G)] public static extern bool GetWindowOrgEx(IntPtr hdc, out POINT p);
            [DllImport(G)] public static extern bool GetViewportOrgEx(IntPtr hdc, out POINT p);
            [DllImport(G)] public static extern bool SetWindowExtEx(IntPtr hdc, int x, int y, IntPtr old);
            [DllImport(G)] public static extern bool SetViewportExtEx(IntPtr hdc, int x, int y, IntPtr old);
            [DllImport(G)] public static extern bool SetWindowOrgEx(IntPtr hdc, int x, int y, IntPtr old);
            [DllImport(G)] public static extern bool SetViewportOrgEx(IntPtr hdc, int x, int y, IntPtr old);
            [DllImport(G)] public static extern IntPtr GetCurrentObject(IntPtr hdc, int type);
            [DllImport(G)] public static extern int GetObjectType(IntPtr obj);
            [DllImport(G, EntryPoint = "GetObjectW")] public static extern int GetObject(IntPtr obj, int size, IntPtr buf);
            [DllImport(G, EntryPoint = "GetObjectW")] public static extern int GetObject(IntPtr obj, int size, [Out] byte[] buf);
            [DllImport(G, EntryPoint = "GetObjectW")] public static extern int GetObject(IntPtr obj, int size, out LOGPEN pen);
            [DllImport(G, EntryPoint = "GetObjectW")] public static extern int GetObject(IntPtr obj, int size, out LOGBRUSH brush);
            [DllImport(G)] public static extern IntPtr GetStockObject(int i);
            [DllImport(G)] public static extern uint GetDCBrushColor(IntPtr hdc);
            [DllImport(G)] public static extern uint GetDCPenColor(IntPtr hdc);
            [DllImport(G)] public static extern uint GetTextColor(IntPtr hdc);
            [DllImport(G)] public static extern uint GetBkColor(IntPtr hdc);
            [DllImport(G)] public static extern int GetBkMode(IntPtr hdc);
            [DllImport(G)] public static extern int SetBkMode(IntPtr hdc, int mode);
            [DllImport(G)] public static extern uint SetBkColor(IntPtr hdc, uint color);
            [DllImport(G)] public static extern uint SetTextColor(IntPtr hdc, uint color);
            [DllImport(G)] public static extern int GetPolyFillMode(IntPtr hdc);
            [DllImport(G)] public static extern int GetROP2(IntPtr hdc);
            [DllImport(G)] public static extern bool GetMiterLimit(IntPtr hdc, out float limit);
            [DllImport(G)] public static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
            [DllImport(G)] public static extern int GetClipRgn(IntPtr hdc, IntPtr rgn);
            [DllImport(G)] public static extern int GetMetaRgn(IntPtr hdc, IntPtr rgn);
            [DllImport(G)] public static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
            [DllImport(G)] public static extern int GetRgnBox(IntPtr rgn, out RECT box);
            [DllImport(G)] public static extern int GetRegionData(IntPtr rgn, int size, IntPtr data);
            [DllImport(G)] public static extern int StretchDIBits(IntPtr hdc, int xd, int yd, int wd, int hd, int xs, int ys, int ws, int hs, IntPtr bits, IntPtr bmi, int usage, int rop);
            [DllImport(G)] public static extern int SetStretchBltMode(IntPtr hdc, int mode);
            [DllImport(G)] public static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr old);
            [DllImport(G)] public static extern bool GetCurrentPositionEx(IntPtr hdc, out POINT p);
            [DllImport(G)] public static extern bool MoveToEx(IntPtr hdc, int x, int y, IntPtr old);
            [DllImport(G)] public static extern IntPtr CreateFontIndirectW(byte[] logFont);
            [DllImport(G)] public static extern bool ExtTextOutW(IntPtr hdc, int x, int y, int options, IntPtr rect, IntPtr text, int n, IntPtr dx);
            [DllImport(G)] public static extern bool ExtTextOutA(IntPtr hdc, int x, int y, int options, IntPtr rect, IntPtr text, int n, IntPtr dx);
            [DllImport(G)] public static extern int GetPaletteEntries(IntPtr pal, int start, int count, out PALETTEENTRY e);
            [DllImport(G)] public static extern bool GdiGradientFill(IntPtr hdc, IntPtr vertices, int nVertices, IntPtr mesh, int nMesh, int mode);
            [DllImport(G)] public static extern bool Rectangle(IntPtr hdc, int l, int t, int r, int b);
        }
    }
}
