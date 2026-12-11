param([string]$Path)
$b = [IO.File]::ReadAllBytes($Path)
$p = 0
if ([BitConverter]::ToUInt32($b, 0) -eq 2596720087) { "placeable: bbox $([BitConverter]::ToInt16($b,6)),$([BitConverter]::ToInt16($b,8)) - $([BitConverter]::ToInt16($b,10)),$([BitConverter]::ToInt16($b,12)) inch=$([BitConverter]::ToUInt16($b,14))"; $p = 22 }
else { "no placeable header, first dword {0:X8}" -f [BitConverter]::ToUInt32($b, 0) }
if ([BitConverter]::ToUInt32($b, $p) -eq 1) { }
$hdrType = [BitConverter]::ToUInt16($b, $p); $p += 18
$names = @{ 0x0103='SETMAPMODE'; 0x020B='SETWINDOWORG'; 0x020C='SETWINDOWEXT'; 0x0106='SETPOLYFILLMODE'; 0x02FC='CREATEBRUSHINDIRECT'; 0x02FA='CREATEPENINDIRECT'; 0x012D='SELECTOBJECT'; 0x01F0='DELETEOBJECT'; 0x0324='POLYGON'; 0x0325='POLYLINE'; 0x0538='POLYPOLYGON'; 0x0626='ESCAPE'; 0x0418='ELLIPSE'; 0x041B='RECTANGLE'; 0x0F43='STRETCHDIB'; 0x0B41='DIBSTRETCHBLT'; 0x0940='DIBBITBLT'; 0x0201='SETBKCOLOR'; 0x0102='SETBKMODE'; 0x0104='SETROP2'; 0x0107='SETSTRETCHBLTMODE'; 0x0209='SETTEXTCOLOR'; 0x001E='SAVEDC'; 0x0127='RESTOREDC'; 0x0000='EOF'; 0x0142='DIBCREATEPATTERNBRUSH'; 0x0416='INTERSECTCLIPRECT'; 0x0A32='EXTTEXTOUT'; 0x02FB='CREATEFONTINDIRECT'; 0x020D='SETVIEWPORTORG'; 0x020E='SETVIEWPORTEXT'; 0x0211='OFFSETVIEWPORTORG'; 0x0213='LINETO'; 0x0214='MOVETO'; 0x0817='ARC'; 0x081A='PIE'; 0x0830='CHORD'; 0x061C='ROUNDRECT'; 0x0231='SETMAPPERFLAGS'; 0x0412='SCALEVIEWPORTEXT'; 0x0410='SCALEWINDOWEXT'; 0x020F='OFFSETWINDOWORG'; 0x0105='SETRELABS'; 0x0128='SETTEXTALIGN' }
$counts = @{}; $colors = @{}
while ($p + 6 -le $b.Length) {
  $sz = [BitConverter]::ToUInt32($b, $p); $fn = [BitConverter]::ToUInt16($b, $p + 4)
  $nm = if ($names.ContainsKey([int]$fn)) { $names[[int]$fn] } else { '0x{0:X4}' -f $fn }
  $counts[$nm] = 1 + $counts[$nm]
  if ($fn -eq 0x02FC) { $st=[BitConverter]::ToUInt16($b,$p+6); $c=[BitConverter]::ToUInt32($b,$p+8); $k = 'brush style{0} RGB({1},{2},{3})' -f $st, ($c -band 255), (($c -shr 8) -band 255), (($c -shr 16) -band 255); $colors[$k] = 1 + $colors[$k] }
  if ($fn -eq 0x02FA) { $st=[BitConverter]::ToUInt16($b,$p+6); $c=[BitConverter]::ToUInt32($b,$p+12); $k = 'pen style{0} width{1} RGB({2},{3},{4})' -f $st, [BitConverter]::ToInt16($b,$p+8), ($c -band 255), (($c -shr 8) -band 255), (($c -shr 16) -band 255); $colors[$k] = 1 + $colors[$k] }
  if ($fn -eq 0x0626) { $esc=[BitConverter]::ToUInt16($b,$p+6); $len=[BitConverter]::ToUInt16($b,$p+8); $k = 'ESCAPE func 0x{0:X4} len {1}' -f $esc, $len; if ($esc -eq 0x000F) { $k += ' MFCOMMENT: ' + ([Text.Encoding]::ASCII.GetString($b, $p+10, [Math]::Min(24,$len)) -replace '[^\x20-\x7E]','.') }; $colors[$k] = 1 + $colors[$k] }
  if ($fn -eq 0x0201 -or $fn -eq 0x0209) { $c=[BitConverter]::ToUInt32($b,$p+6); $k = '{0} RGB({1},{2},{3})' -f $nm, ($c -band 255), (($c -shr 8) -band 255), (($c -shr 16) -band 255); $colors[$k] = 1 + $colors[$k] }
  if ($sz -lt 3) { break }; $p += 2 * $sz
}
"records: " + (($counts.GetEnumerator() | Sort-Object Name | % { "$($_.Name)x$($_.Value)" }) -join ', ')
$colors.GetEnumerator() | Sort-Object Name | % { "  $($_.Name)  x$($_.Value)" }
