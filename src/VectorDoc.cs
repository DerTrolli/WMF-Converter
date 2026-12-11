// Vector input: a drawing read from a vector file (SVG, EMF/WMF, PowerPoint/Word exported as EMF).
// Readers (SvgReader, EmfReader) fill a VectorDoc; VectorCompose turns it into the output WMF: real vector areas
// stay exact (no rasterizing / tracing), overlaps are cut out exactly, only pictures are rasterized.
//
// CONTRACT for readers (keep it stable - several files depend on it):
//  - Units: millimetres. Origin = top-left corner of the drawing, x to the right, y DOWN.
//  - Shapes are in paint order: Shapes[0] is painted first (bottom), the last one is on top.
//  - VShape.Area is the area that gets painted, as a WPF Geometry in mm. Strokes/lines are already converted
//    to filled outlines (widened); text is already converted to glyph outlines. The geometry's own FillRule
//    is respected (PathGeometry.FillRule / GeometryGroup.FillRule). The geometry must be Frozen (Freeze())
//    so it can be used on other threads.
//  - Solid shapes: Image == null, Rgb = fill color 0xRRGGBB. Partly transparent fills are pre-blended with
//    white by the reader (labels are printed on a light material; exact transparency is not needed).
//  - Pictures (embedded images, and fills the reader cannot express as one color such as gradients or
//    patterns): Image = the picture as a Bitmap, ImageRect = where the bitmap's full extent lands (mm),
//    Area = the visible region (usually the same rectangle, or a clip / the gradient-filled shape).
//    The bitmap should be 24bpp RGB with transparency already flattened onto white, or 32bpp ARGB.
//  - Invisible things (display:none, fill none + stroke none, zero-size, fully transparent) are skipped.
//  - WidthMm/HeightMm = the drawing's page size (SVG viewport, EMF frame). Shapes may lie outside it; the
//    composer clips to the page.

using System;
using System.Collections.Generic;
using System.Threading;

namespace WmfConverter
{
    public sealed class VectorDoc
    {
        public double WidthMm, HeightMm;
        public readonly List<VShape> Shapes = new List<VShape>();
        public string Source;   // file name, for messages
    }

    public sealed class VShape
    {
        public System.Windows.Media.Geometry Area;   // painted area in mm, frozen
        public int Rgb;                              // solid color 0xRRGGBB (ignored when Image != null)
        public System.Drawing.Bitmap Image;          // picture, or null for a solid shape
        public System.Windows.Rect ImageRect;        // where Image lands, in mm

        public static VShape Solid(System.Windows.Media.Geometry area, int rgb)
        {
            if (area != null && area.CanFreeze && !area.IsFrozen) area.Freeze();
            VShape s = new VShape(); s.Area = area; s.Rgb = rgb & 0xFFFFFF; return s;
        }

        public static VShape Picture(System.Windows.Media.Geometry area, System.Drawing.Bitmap image, System.Windows.Rect imageRect)
        {
            if (area != null && area.CanFreeze && !area.IsFrozen) area.Freeze();
            VShape s = new VShape(); s.Area = area; s.Image = image; s.ImageRect = imageRect; return s;
        }
    }

    // WPF geometry code is safest on an STA thread. Runs f on a fresh STA thread and waits for it.
    public static class Sta
    {
        public static T Run<T>(Func<T> f)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return f();
            T result = default(T); Exception error = null;
            Thread t = new Thread(delegate()
            {
                try { result = f(); }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join();
            // rethrow the original exception (type and message unchanged, e.g. OutOfMemoryException)
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            return result;
        }
    }
}
