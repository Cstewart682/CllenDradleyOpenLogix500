# Structural walker for PROGRAM_FILES stream
# Parses forward: class decls, 0B 80 CIns records, 07 80/09 80/03 80 markers, units, gaps.
param([int]$From = 0, [int]$To = 0)
$b = [System.IO.File]::ReadAllBytes('D:\Strata\Workspace\OpenLogix\rss-raw\PROGRAM_FILES__ObjectData.bin')
if ($To -eq 0) { $To = $b.Length }

$knownOps = @(0x00,0x01,0x02,0x03,0x04,0x05,0x09,0x0C,0x13,0x14,0x15,0x16,0x1C,0x21,0x22,0x23,0x27,0x29,0x2A,0x2F,0x30,0x31,0x32,0x33,0x34,0x35,0x36,0x37,0x39,0x3A,0x3B,0x3F,0x9C,0xA7)

function Parse-CIns([byte[]]$b, [int]$p) {
  # returns @{End=..; Cnt=..; Strings=@(); Flag=..; Op=..} or $null
  if ($b[$p] -ne 0x0B -or $b[$p+1] -ne 0x80) { return $null }
  $cnt = [BitConverter]::ToUInt16($b, $p + 2)
  if ($cnt -gt 16) { return $null }
  $q = $p + 4
  $strs = @()
  for ($k = 0; $k -lt $cnt; $k++) {
    if ($q -ge $b.Length) { return $null }
    $len = $b[$q]
    if ($len -gt 64 -or ($q + 1 + $len) -gt $b.Length) { return $null }
    if ($len -eq 0) { $strs += ''; $q += 1; continue }
    $s = [System.Text.Encoding]::ASCII.GetString($b, $q + 1, $len)
    # validate: printable or common PLC chars
    if ($s -notmatch '^[\x20-\x7E]+$') { return $null }
    $strs += $s
    $q += 1 + $len
  }
  if (($q + 4) -gt $b.Length) { return $null }
  $flag = [BitConverter]::ToUInt16($b, $q)
  $op = [BitConverter]::ToUInt16($b, $q + 2)
  if ($flag -gt 1) { return $null }
  if ($knownOps -notcontains $op) { return $null }
  return @{ End = $q + 4; Cnt = $cnt; Strings = $strs; Flag = $flag; Op = $op }
}

$out = New-Object System.Text.StringBuilder
$i = $From
$recCount = 0
while ($i -lt $To) {
  # 1. class declaration?
  if ($b[$i] -eq 0xFF -and $b[$i+1] -eq 0xFF -and $b[$i+2] -eq 0x80 -and $b[$i+3] -eq 0x00) {
    $len = [BitConverter]::ToUInt16($b, $i + 4)
    $name = [System.Text.Encoding]::ASCII.GetString($b, $i + 6, $len)
    [void]$out.AppendLine(('CLASS  {0:X6}  {1}' -f $i, $name))
    $i += 6 + $len
    continue
  }
  # 2. CIns record?
  if ($b[$i] -eq 0x0B -and $b[$i+1] -eq 0x80) {
    $r = Parse-CIns $b $i
    if ($null -ne $r) {
      $opHex = '0x{0:X2}' -f $r.Op
      $strTxt = if ($r.Strings.Count -gt 0) { '[' + ($r.Strings -join '|') + ']' } else { '' }
      [void]$out.AppendLine(('REC    {0:X6}  op={1,-5} flag={2} cnt={3} {4}' -f $i, $opHex, $r.Flag, $r.Cnt, $strTxt))
      $recCount++
      $i = $r.End
      continue
    }
  }
  # 3. rung header block 07 80 09 80 NN 00?
  if ($b[$i] -eq 0x07 -and $b[$i+1] -eq 0x80 -and $b[$i+2] -eq 0x09 -and $b[$i+3] -eq 0x80) {
    $nn = $b[$i+4]
    [void]$out.AppendLine(('RUNGHDR {0:X6}  07 80 09 80 NN=0x{1:X2}' -f $i, $nn))
    $i += 6
    continue
  }
  # 4. 03 80 unit (21 bytes, zeros + counter) or name record?
  if ($b[$i] -eq 0x03 -and $b[$i+1] -eq 0x80) {
    # unit test: bytes 2..16 all zero (except pattern 03 00 at 4..5)? check bytes 6..15 zero
    $isUnit = $true
    for ($k = 6; $k -le 15; $k++) { if ($b[$i+$k] -ne 0) { $isUnit = $false; break } }
    if ($isUnit -and ($i + 21) -le $b.Length) {
      $counter = [BitConverter]::ToUInt32($b, $i + 16)
      [void]$out.AppendLine(('UNIT   {0:X6}  counter={1}' -f $i, $counter))
      $i += 21
      continue
    }
    # name record: 03 80 | u16 A | u16 B | string...
    $a = [BitConverter]::ToUInt16($b, $i + 2)
    $bb = [BitConverter]::ToUInt16($b, $i + 4)
    $raw = ($b[$i..($i+15)] | ForEach-Object { $_.ToString('X2') }) -join ' '
    [void]$out.AppendLine(('MARK03 {0:X6}  A=0x{1:X2} B=0x{2:X2}  raw: {3}' -f $i, $a, $bb, $raw))
    $i += 2
    continue
  }
  # 5. gap: scan forward to next anchor
  $j = $i + 1
  while ($j -lt $To) {
    if ($b[$j] -eq 0xFF -and $j+3 -lt $To -and $b[$j+1] -eq 0xFF -and $b[$j+2] -eq 0x80 -and $b[$j+3] -eq 0x00) { break }
    if ($b[$j] -eq 0x0B -and $b[$j+1] -eq 0x80) { $rr = Parse-CIns $b $j; if ($null -ne $rr) { break } }
    if ($b[$j] -eq 0x07 -and $b[$j+1] -eq 0x80 -and $b[$j+2] -eq 0x09 -and $b[$j+3] -eq 0x80) { break }
    if ($b[$j] -eq 0x03 -and $b[$j+1] -eq 0x80) { break }
    $j++
  }
  $gapLen = $j - $i
  if ($gapLen -gt 0) {
    $hex = ($b[$i..([Math]::Min($i+31, $j-1))] | ForEach-Object { $_.ToString('X2') }) -join ' '
    if ($gapLen -gt 32) { $hex += ' ...' }
    [void]$out.AppendLine(('GAP    {0:X6}  len={1,-4} {2}' -f $i, $gapLen, $hex))
  }
  $i = $j
}
$out.ToString() | Out-File -FilePath 'D:\Strata\Workspace\map-out.txt' -Encoding ascii
Write-Host "records: $recCount, output written"