param([string]$Path, [int]$Max = 60)
$b = [IO.File]::ReadAllBytes($Path)
$p = 0; if ([BitConverter]::ToUInt32($b, 0) -eq 2596720087) { $p = 22 }
"header: type=$([BitConverter]::ToUInt16($b,$p)) ver=0x{0:X4} objects=$([BitConverter]::ToUInt16($b,$p+10)) maxrec=$([BitConverter]::ToUInt32($b,$p+12))" -f [BitConverter]::ToUInt16($b,$p+4)
$p += 18; $n = 0
while ($p + 6 -le $b.Length -and $n -lt $Max) {
  $sz = [BitConverter]::ToUInt32($b, $p); $fn = [BitConverter]::ToUInt16($b, $p + 4)
  $params = @(); for ($k = 0; $k -lt [Math]::Min(6, $sz - 3); $k++) { $params += [BitConverter]::ToInt16($b, $p + 6 + 2*$k) }
  $extra = ''
  if ($fn -eq 0x0538) { $np = [BitConverter]::ToUInt16($b,$p+6); $cnts = @(); for($k=0;$k -lt [Math]::Min($np,8);$k++){ $cnts += [BitConverter]::ToUInt16($b,$p+8+2*$k) }; $fx=[BitConverter]::ToInt16($b,$p+8+2*$np); $fy=[BitConverter]::ToInt16($b,$p+10+2*$np); $extra = " polys=$np counts=[$($cnts -join ',')] firstpt=($fx,$fy)" ; $params=@() }
  "{0,3}: size={1,-6} fn=0x{2:X4} {3}{4}" -f $n, $sz, $fn, ($params -join ' '), $extra
  if ($sz -lt 3) { break }; $p += 2 * $sz; $n++
}
