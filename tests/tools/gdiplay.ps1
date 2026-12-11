param([string]$Wmf, [int]$W, [int]$H, [string]$OutPng)
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class GdiPlay {
  [DllImport("gdi32.dll")] static extern IntPtr SetMetaFileBitsEx(uint size, byte[] data);
  [DllImport("gdi32.dll")] static extern bool PlayMetaFile(IntPtr hdc, IntPtr hmf);
  [DllImport("gdi32.dll")] static extern bool DeleteMetaFile(IntPtr hmf);
  [DllImport("gdi32.dll")] static extern int SetMapMode(IntPtr hdc, int mode);
  [DllImport("gdi32.dll")] static extern bool SetViewportExtEx(IntPtr hdc, int x, int y, IntPtr old);
  public static Bitmap Play(byte[] file, int w, int h) {
    int off = (BitConverter.ToUInt32(file, 0) == 0x9AC6CDD7) ? 22 : 0;
    byte[] body = new byte[file.Length - off]; Array.Copy(file, off, body, 0, body.Length);
    IntPtr hmf = SetMetaFileBitsEx((uint)body.Length, body);
    if (hmf == IntPtr.Zero) throw new Exception("SetMetaFileBitsEx failed");
    Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
    using (Graphics g = Graphics.FromImage(bmp)) {
      g.Clear(Color.Magenta);
      IntPtr hdc = g.GetHdc();
      SetMapMode(hdc, 8);
      SetViewportExtEx(hdc, w, h, IntPtr.Zero);
      bool ok = PlayMetaFile(hdc, hmf);
      g.ReleaseHdc(hdc);
      if (!ok) throw new Exception("PlayMetaFile failed");
    }
    DeleteMetaFile(hmf);
    return bmp;
  }
}
"@
$bmp = [GdiPlay]::Play([IO.File]::ReadAllBytes($Wmf), $W, $H)
$row = (0..7 | % { $c = $bmp.GetPixel($_, 0); "$($c.R),$($c.G),$($c.B)" }) -join ' | '
$last = $bmp.GetPixel($W-1, $H-1)
"GDI PlayMetaFile row0: $row   last: $($last.R),$($last.G),$($last.B)"
if ($OutPng) { $bmp.Save($OutPng) }
