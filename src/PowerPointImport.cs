// PowerPoint input: uses the Microsoft PowerPoint installed on this PC (COM automation, no network).
// Default: each slide becomes one high-resolution PNG, cropped to its visible objects.
// perObject: each visible top-level object (picture, group, shape, text box) becomes its own PNG:
// the slide is rendered with only that object visible and cropped to it.
// PowerPoint opens a temporary COPY of the file, read-only, which is never saved: the original is untouched.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WmfConverter
{
    public static class PowerPointImport
    {
        const int TargetPx = 3000;     // longest side of each exported picture
        const int MaxSlidePx = 9000;   // cap for the rendered slide

        public static bool IsPowerPoint(string path)
        {
            string e = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return e == ".pptx" || e == ".ppt";
        }

        // vector = true: slides/objects are exported as EMF vector drawings (text, shapes and lines stay exact
        // vectors, only pictures get rasterized later); false: as high-resolution PNG pictures (older behaviour).
        public static List<Job> Extract(string pptPath, string tempRoot, bool perObject, Action<string> status)
        {
            return Extract(pptPath, tempRoot, perObject, true, status);
        }

        public static List<Job> Extract(string pptPath, string tempRoot, bool perObject, bool vector, Action<string> status)
        {
            Type t = Type.GetTypeFromProgID("PowerPoint.Application");
            if (t == null)
                throw new InvalidOperationException("Microsoft PowerPoint ist auf diesem PC nicht installiert - PowerPoint-Dateien können nicht gelesen werden.");

            string work = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string copy = Path.Combine(work, "source" + Path.GetExtension(pptPath));
            File.Copy(pptPath, copy);
            File.SetAttributes(copy, FileAttributes.Normal);

            string baseName = Path.GetFileNameWithoutExtension(pptPath);
            List<Job> jobs = new List<Job>();
            dynamic app = Activator.CreateInstance(t);
            dynamic pres = null;
            try
            {
                pres = app.Presentations.Open(copy, -1 /*ReadOnly*/, 0 /*Untitled*/, 0 /*WithWindow*/);
                double sw = pres.PageSetup.SlideWidth, sh = pres.PageSetup.SlideHeight;
                int slideCount = pres.Slides.Count;
                for (int si = 1; si <= slideCount; si++)
                {
                    dynamic slide = pres.Slides.Item(si);
                    try { slide.DisplayMasterShapes = 0; } catch (Exception) { }
                    try
                    {
                        slide.FollowMasterBackground = 0;
                        slide.Background.Fill.Solid();
                        slide.Background.Fill.ForeColor.RGB = 0xFFFFFF;
                    }
                    catch (Exception) { }

                    int n = slide.Shapes.Count;
                    bool[] visible = new bool[n + 1];
                    for (int k = 1; k <= n; k++) visible[k] = (int)slide.Shapes.Item(k).Visible != 0;

                    if (!perObject)
                    {
                        // whole slide as one picture: all visible objects together, cropped to their extent
                        double ux0 = double.MaxValue, uy0 = double.MaxValue, ux1 = double.MinValue, uy1 = double.MinValue;
                        for (int k = 1; k <= n; k++)
                        {
                            if (!visible[k]) continue;
                            double[] b = Bounds(slide.Shapes.Item(k), sw, sh);
                            if (b == null) continue;
                            ux0 = Math.Min(ux0, b[0]); uy0 = Math.Min(uy0, b[1]); ux1 = Math.Max(ux1, b[2]); uy1 = Math.Max(uy1, b[3]);
                        }
                        if (ux1 <= ux0) continue;
                        if (status != null) status("Folie " + si + ": exportiere ganze Folie ...");
                        if (vector)
                        {
                            // the converter trims the drawing to its content (the white slide background does not count)
                            string emf = Path.Combine(work, Sanitize(baseName + "_slide" + si) + ".emf");
                            slide.Export(emf, "EMF");
                            jobs.Add(MakeJob(pptPath, emf, "Folie " + si, baseName + "_Folie" + si));
                            continue;
                        }
                        string outPng = Path.Combine(work, Sanitize(baseName + "_slide" + si) + ".png");
                        if (!ExportRegion(slide, work, sw, sh, ux0, uy0, ux1, uy1, outPng)) continue;
                        jobs.Add(MakeJob(pptPath, outPng, "Folie " + si, baseName + "_Folie" + si));
                        continue;
                    }

                    for (int k = 1; k <= n; k++)
                    {
                        if (!visible[k]) continue;
                        dynamic shape = slide.Shapes.Item(k);
                        string name = (string)shape.Name;
                        double[] b = Bounds(shape, sw, sh);
                        if (b == null) continue;

                        if (status != null) status("Folie " + si + ": exportiere " + name + " ...");
                        for (int m = 1; m <= n; m++) if (visible[m]) slide.Shapes.Item(m).Visible = (m == k) ? -1 : 0;
                        if (vector)
                        {
                            string emf = Path.Combine(work, Sanitize(baseName + "_slide" + si + "_" + name) + "_" + k + ".emf");
                            slide.Export(emf, "EMF");
                            jobs.Add(MakeJob(pptPath, emf, "Folie " + si + "  -  " + name, baseName + "_Folie" + si + "_" + name));
                            continue;
                        }

                        string outPng = Path.Combine(work, Sanitize(baseName + "_slide" + si + "_" + name) + "_" + k + ".png");
                        if (!ExportRegion(slide, work, sw, sh, b[0], b[1], b[2], b[3], outPng)) continue;   // e.g. an empty placeholder
                        jobs.Add(MakeJob(pptPath, outPng, "Folie " + si + "  -  " + name, baseName + "_Folie" + si + "_" + name));
                    }
                }
            }
            finally
            {
                if (pres != null) { try { pres.Close(); } catch (Exception) { } }
                try { if ((int)app.Presentations.Count == 0) app.Quit(); } catch (Exception) { }
                try { Marshal.FinalReleaseComObject(app); } catch (Exception) { }
                try { File.Delete(copy); } catch (Exception) { }
            }
            if (jobs.Count == 0) throw new InvalidDataException("Keine druckbaren Objekte in dieser PowerPoint-Datei gefunden.");
            return jobs;
        }

        static Job MakeJob(string pptPath, string png, string what, string outBase)
        {
            Job j = new Job();
            j.Input = png;
            j.Display = Path.GetFileName(pptPath) + "  -  " + what;
            j.OutFolder = Path.GetDirectoryName(pptPath);
            j.Source = pptPath;
            j.OutBase = Sanitize(outBase);
            return j;
        }

        // Shape extent on the slide in points (left, top, right, bottom), including rotation, clipped to the slide.
        static double[] Bounds(dynamic shape, double sw, double sh)
        {
            double l = shape.Left, tp = shape.Top, wd = shape.Width, ht = shape.Height, rot = shape.Rotation;
            if (wd < 2 && ht < 2) return null;
            if (rot != 0)
            {
                double a = rot * Math.PI / 180, c = Math.Abs(Math.Cos(a)), s = Math.Abs(Math.Sin(a));
                double nw = wd * c + ht * s, nh = wd * s + ht * c;
                l += (wd - nw) / 2; tp += (ht - nh) / 2; wd = nw; ht = nh;
            }
            double x0 = Math.Max(0, l), y0 = Math.Max(0, tp);
            double x1 = Math.Min(sw, l + wd), y1 = Math.Min(sh, tp + ht);
            if (x1 - x0 < 1 || y1 - y0 < 1) return null;
            return new double[] { x0, y0, x1, y1 };
        }

        // Renders the slide (as currently visible) so the region gets about TargetPx on its long side,
        // crops to the region, trims white margins and saves a PNG whose DPI keeps PowerPoint's size.
        // Returns false if nothing visible is in the region.
        static bool ExportRegion(dynamic slide, string work, double sw, double sh, double x0, double y0, double x1, double y1, string outPng)
        {
            double scale = Math.Min(TargetPx / Math.Max(x1 - x0, y1 - y0), MaxSlidePx / Math.Max(sw, sh));
            int W = (int)Math.Round(sw * scale), H = (int)Math.Round(sh * scale);
            string slidePng = Path.Combine(work, "slide.png");
            slide.Export(slidePng, "PNG", W, H);
            bool empty;
            using (Bitmap full = LoadNoLock(slidePng))
            {
                double fx = full.Width / sw, fy = full.Height / sh;
                Rectangle r = Rectangle.FromLTRB(
                    (int)Math.Floor(x0 * fx), (int)Math.Floor(y0 * fy),
                    Math.Min(full.Width, (int)Math.Ceiling(x1 * fx)), Math.Min(full.Height, (int)Math.Ceiling(y1 * fy)));
                using (Bitmap crop = full.Clone(r, PixelFormat.Format24bppRgb))
                {
                    Rectangle content = ContentBounds(crop);   // drop empty white margins
                    empty = content.Width <= 0 || content.Height <= 0;
                    if (!empty)
                    {
                        using (Bitmap trimmed = crop.Clone(content, PixelFormat.Format24bppRgb))
                        {
                            trimmed.SetResolution((float)(fx * 72), (float)(fy * 72));   // keeps PowerPoint's size
                            trimmed.Save(outPng, ImageFormat.Png);
                        }
                    }
                }
            }
            File.Delete(slidePng);
            return !empty;
        }

        static Bitmap LoadNoLock(string path)
        {
            using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(path)))
            using (Image img = Image.FromStream(ms))
                return new Bitmap(img);
        }

        // Bounding box of everything that is not (near) white; empty rectangle if the image is blank.
        internal static Rectangle ContentBounds(Bitmap b)
        {
            int w = b.Width, h = b.Height;
            BitmapData bd = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            byte[] row = new byte[bd.Stride];
            int minX = w, minY = h, maxX = -1, maxY = -1;
            try
            {
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(new IntPtr(bd.Scan0.ToInt64() + (long)y * bd.Stride), row, 0, bd.Stride);
                    for (int x = 0; x < w; x++)
                    {
                        if (row[x * 3] < 245 || row[x * 3 + 1] < 245 || row[x * 3 + 2] < 245)
                        {
                            if (x < minX) minX = x; if (x > maxX) maxX = x;
                            if (y < minY) minY = y; if (y > maxY) maxY = y;
                        }
                    }
                }
            }
            finally { b.UnlockBits(bd); }
            if (maxX < 0) return Rectangle.Empty;
            return Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        }

        static string Sanitize(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char ch in s) sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch == ' ' ? '_' : ch);
            return sb.ToString();
        }
    }
}
