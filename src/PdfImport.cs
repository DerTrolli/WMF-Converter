// PDF input: rendered with the PDF engine built into Windows 10/11 (Windows.Data.Pdf), no extra software,
// no network. Each page becomes one high-resolution PNG, cropped to its printed content.
// The PDF is only read, never changed.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace WmfConverter
{
    public static class PdfImport
    {
        const int TargetPx = 3000;     // longest side of the content of each page
        const int MaxPx = 12000;       // cap for one rendered page
        const int ScoutPx = 1200;      // first, coarse render to find where the content is

        public static bool IsPdf(string path)
        {
            return (Path.GetExtension(path) ?? "").ToLowerInvariant() == ".pdf";
        }

        // Runs the import on a fresh MTA thread (WinRT async calls are waited for synchronously there).
        public static List<Job> Extract(string pdfPath, string tempRoot, Action<string> status)
        {
            List<Job> result = null; Exception error = null;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                try { result = ExtractCore(pdfPath, tempRoot, status); }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(System.Threading.ApartmentState.MTA);
            t.IsBackground = true;
            t.Start();
            t.Join();
            if (error != null)
            {
                AggregateException ae = error as AggregateException;
                if (ae != null && ae.InnerException != null) error = ae.InnerException;
                if (error is InvalidDataException) throw error;
                throw new InvalidDataException("PDF konnte nicht gelesen werden: " + error.Message, error);
            }
            return result;
        }

        static List<Job> ExtractCore(string pdfPath, string tempRoot, Action<string> status)
        {
            string work = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string baseName = Path.GetFileNameWithoutExtension(pdfPath);
            List<Job> jobs = new List<Job>();

            using (InMemoryRandomAccessStream ras = new InMemoryRandomAccessStream())
            {
                // copy the file into memory (the PDF on disk is only read)
                byte[] bytes = File.ReadAllBytes(pdfPath);
                using (DataWriter dw0 = new DataWriter(ras.GetOutputStreamAt(0)))
                {
                    dw0.WriteBytes(bytes);
                    Wait(dw0.StoreAsync());
                    Wait(dw0.FlushAsync());
                    dw0.DetachStream();
                }
                PdfDocument doc;
                try { doc = Wait(PdfDocument.LoadFromStreamAsync(ras)); }
                catch (Exception ex)
                {
                    if (ex is AggregateException && ex.InnerException != null) ex = ex.InnerException;
                    throw new InvalidDataException("PDF konnte nicht geöffnet werden (beschädigt oder mit Passwort geschützt?): " + ex.Message);
                }
                int pages = (int)doc.PageCount;
                for (int pi = 0; pi < pages; pi++)
                {
                    if (status != null) status("Seite " + (pi + 1) + " von " + pages + ": wird gelesen ...");
                    using (PdfPage page = doc.GetPage((uint)pi))
                    {
                        double pw, ph; PageSize(page, out pw, out ph);   // in 1/96 inch
                        if (pw < 1 || ph < 1) continue;

                        // 1) coarse render of the whole page to find the content
                        double s0 = ScoutPx / Math.Max(pw, ph);
                        Rectangle c0;
                        using (Bitmap scout = Render(page, null, (uint)Math.Max(1, Math.Round(pw * s0))))
                            c0 = PowerPointImport.ContentBounds(scout);
                        if (c0.Width <= 0 || c0.Height <= 0) continue;   // empty page

                        // region in page units, one coarse pixel of margin each side
                        double rx0 = Math.Max(0, (c0.Left - 1) / s0), ry0 = Math.Max(0, (c0.Top - 1) / s0);
                        double rx1 = Math.Min(pw, (c0.Right + 1) / s0), ry1 = Math.Min(ph, (c0.Bottom + 1) / s0);

                        // 2) sharp render of that region
                        double scale = TargetPx / Math.Max(rx1 - rx0, ry1 - ry0);
                        scale = Math.Min(scale, MaxPx / Math.Max(rx1 - rx0, ry1 - ry0));
                        uint dw = (uint)Math.Max(1, Math.Round((rx1 - rx0) * scale));
                        string outPng = Path.Combine(work, "page" + (pi + 1) + ".png");
                        bool empty;
                        using (Bitmap region = Render(page, new double[] { rx0, ry0, rx1 - rx0, ry1 - ry0 }, dw))
                        {
                            Rectangle content = PowerPointImport.ContentBounds(region);
                            empty = content.Width <= 0 || content.Height <= 0;
                            if (!empty)
                            {
                                using (Bitmap trimmed = region.Clone(content, PixelFormat.Format24bppRgb))
                                {
                                    double dpiX = region.Width / ((rx1 - rx0) / 96.0), dpiY = region.Height / ((ry1 - ry0) / 96.0);
                                    trimmed.SetResolution((float)dpiX, (float)dpiY);   // keeps the PDF's size
                                    trimmed.Save(outPng, ImageFormat.Png);
                                }
                            }
                        }
                        if (empty) continue;

                        Job j = new Job();
                        j.Input = outPng;
                        j.Display = Path.GetFileName(pdfPath) + (pages > 1 ? "  -  Seite " + (pi + 1) : "");
                        j.OutFolder = Path.GetDirectoryName(pdfPath);
                        j.Source = pdfPath;
                        j.OutBase = pages > 1 ? baseName + "_Seite" + (pi + 1) : baseName;
                        jobs.Add(j);
                    }
                }
            }
            if (jobs.Count == 0) throw new InvalidDataException("Keine druckbaren Inhalte in dieser PDF-Datei gefunden.");
            return jobs;
        }

        static Bitmap Render(PdfPage page, double[] source, uint destWidth)
        {
            PdfPageRenderOptions opt = new PdfPageRenderOptions();
            // background: white is the default
            if (source != null) SetSourceRect(opt, source);
            opt.DestinationWidth = destWidth;
            using (InMemoryRandomAccessStream ms = new InMemoryRandomAccessStream())
            {
                Wait(page.RenderToStreamAsync(ms, opt));
                byte[] png = new byte[ms.Size];
                using (DataReader rd = new DataReader(ms.GetInputStreamAt(0)))
                {
                    Wait(rd.LoadAsync((uint)ms.Size));
                    rd.ReadBytes(png);
                    rd.DetachStream();
                }
                using (MemoryStream s = new MemoryStream(png))
                using (Image img = Image.FromStream(s))
                {
                    Bitmap b = new Bitmap(img.Width, img.Height, PixelFormat.Format24bppRgb);
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        g.Clear(Color.White);
                        g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
                    }
                    return b;
                }
            }
        }

        // PdfPage.Size and PdfPageRenderOptions.SourceRect are Windows.Foundation types, which .NET maps to a type in
        // System.Runtime.WindowsRuntime.dll. Compiling against that needs the Windows SDK, so it is set by reflection.
        static void PageSize(PdfPage page, out double w, out double h)
        {
            object size = typeof(PdfPage).GetProperty("Size").GetValue(page, null);   // Windows.Foundation.Size, see above
            w = Convert.ToDouble(size.GetType().GetProperty("Width").GetValue(size, null));
            h = Convert.ToDouble(size.GetType().GetProperty("Height").GetValue(size, null));
        }

        static void SetSourceRect(PdfPageRenderOptions opt, double[] r)
        {
            System.Reflection.PropertyInfo prop = typeof(PdfPageRenderOptions).GetProperty("SourceRect");
            object rect = Activator.CreateInstance(prop.PropertyType, r[0], r[1], r[2], r[3]);
            prop.SetValue(opt, rect, null);
        }

        // Waits for a WinRT async call (no Windows SDK helpers needed).
        static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            using (System.Threading.ManualResetEvent done = new System.Threading.ManualResetEvent(false))
            {
                op.Completed = delegate { done.Set(); };
                done.WaitOne();
            }
            return op.GetResults();   // throws if the call failed
        }

        static void Wait(Windows.Foundation.IAsyncAction op)
        {
            using (System.Threading.ManualResetEvent done = new System.Threading.ManualResetEvent(false))
            {
                op.Completed = delegate { done.Set(); };
                done.WaitOne();
            }
            op.GetResults();
        }
    }
}
