// Word input (.docx/.doc/.docm): uses the Microsoft Word installed on this PC (COM automation, no network).
// Every page is taken as a vector drawing (EMF from Word's page layout): text, shapes and lines stay exact
// vectors, only pictures are rasterized later. Word opens a temporary COPY read-only; the original is untouched.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace WmfConverter
{
    public static class WordImport
    {
        public static bool IsWord(string path)
        {
            string e = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return (e == ".docx" || e == ".doc" || e == ".docm") && !Path.GetFileName(path).StartsWith("~$");
        }

        public static List<Job> Extract(string docPath, string tempRoot, Action<string> status)
        {
            Type t = Type.GetTypeFromProgID("Word.Application");
            if (t == null)
                throw new InvalidOperationException("Microsoft Word ist auf diesem PC nicht installiert - Word-Dateien können nicht gelesen werden.");

            string work = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string copy = Path.Combine(work, "source" + Path.GetExtension(docPath));
            File.Copy(docPath, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            string baseName = Path.GetFileNameWithoutExtension(docPath);

            List<Job> jobs = new List<Job>();
            dynamic app = Activator.CreateInstance(t);
            dynamic doc = null;
            try
            {
                try { app.DisplayAlerts = 0; } catch (Exception) { }
                doc = app.Documents.Open(copy, false, true, false);   // FileName, ConfirmConversions, ReadOnly, AddToRecentFiles
                try { doc.ActiveWindow.View.Type = 3; } catch (Exception) { }   // print layout: pages exist
                dynamic pages = doc.ActiveWindow.Panes.Item(1).Pages;
                int count = pages.Count;
                for (int i = 1; i <= count; i++)
                {
                    if (status != null) status("Seite " + i + " von " + count + ": wird gelesen ...");
                    byte[] bits = (byte[])pages.Item(i).EnhMetaFileBits;
                    if (bits == null || bits.Length < 200) continue;   // empty page
                    string emf = Path.Combine(work, "seite" + i + ".emf");
                    File.WriteAllBytes(emf, bits);
                    Job j = new Job();
                    j.Input = emf;
                    j.Display = Path.GetFileName(docPath) + (count > 1 ? "  -  Seite " + i : "");
                    j.OutFolder = Path.GetDirectoryName(docPath);
                    j.Source = docPath;
                    j.OutBase = count > 1 ? baseName + "_Seite" + i : baseName;
                    jobs.Add(j);
                }
            }
            finally
            {
                if (doc != null) { try { doc.Close(0); } catch (Exception) { } }
                try { if ((int)app.Documents.Count == 0) app.Quit(0); } catch (Exception) { }
                try { Marshal.FinalReleaseComObject(app); } catch (Exception) { }
                try { File.Delete(copy); } catch (Exception) { }
            }
            if (jobs.Count == 0) throw new InvalidDataException("Keine druckbaren Seiten in dieser Word-Datei gefunden.");
            return jobs;
        }
    }
}
