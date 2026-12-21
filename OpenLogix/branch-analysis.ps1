# branch-analysis.ps1 — walk the inflated PROGRAM FILES stream and list every CIns record
# with offset, opcode, operands; highlight structural ops (0x00-0x05, 0x09, 0x0C) and
# the RUNGHDR blocks (07 80 09 80). Output: branch-listing.txt
$ErrorActionPreference = 'Stop'
$bytes = [System.IO.File]::ReadAllBytes('D:\Strata\Workspace\OpenLogix\rss-raw\PROGRAM_FILES__ObjectData.bin')
$n = $bytes.Length

function ReadU16([byte[]]$b, [int]$o) { return $b[$o] -bor ($b[$o+1] -shl 8) }

$known = @(0x00,0x01,0x02,0x03,0x04,0x05,0x09,0x0C,0x13,0x14,0x15,0x16,0x1C,
           0x21,0x22,0x23,0x27,0x29,0x2A,0x2F,0x30,0x31,0x32,0x33,0x34,0x35,
           0x36,0x37,0x39,0x3A,0x3B,0x3F,0x9C,0xA7)

$out = New-Object System.Text.StringBuilder
$i = 0
$recCount = 0
$structDepth = @{}   # opcode -> current open count (nesting check)
$problems = @()

while ($i -lt $n) {
    # class declaration
    if ($bytes[$i] -eq 0xFF -and $bytes[$i+1] -eq 0xFF -and $bytes[$i+2] -eq 0x80 -and $bytes[$i+3] -eq 0x00) {
        $len = ReadU16 $bytes ($i+4)
        if ($len -ge 3 -and $len -le 32 -and ($i+6+$len) -le $n) {
            $ok = $true
            for ($k=0; $k -lt $len; $k++) { $c = $bytes[$i+6+$k]; if ($c -lt 0x20 -or $c -gt 0x7E) { $ok=$false; break } }
            if ($ok) {
                $name = [System.Text.Encoding]::ASCII.GetString($bytes, $i+6, $len)
                [void]$out.AppendLine((("@{0:X6} CLASSDECL {1}" -f $i, $name)))
                $i += 6 + $len
                continue
            }
        }
    }
    # CIns record
    if ($bytes[$i] -eq 0x0B -and $bytes[$i+1] -eq 0x80) {
        $p = $i + 2
        if ($p + 2 -le $n) {
            $cnt = ReadU16 $bytes $p; $p += 2
            if ($cnt -ge 0 -and $cnt -le 16) {
                $strs = @()
                $ok = $true
                for ($k=0; $k -lt $cnt; $k++) {
                    if ($p+1 -gt $n) { $ok=$false; break }
                    $len = $bytes[$p]; $p += 1
                    if ($len -gt 64 -or ($p+$len) -gt $n) { $ok=$false; break }
                    $strs += [System.Text.Encoding]::ASCII.GetString($bytes, $p, $len)
                    $p += $len
                }
                if ($ok -and ($p+4) -le $n) {
                    $flag = ReadU16 $bytes $p; $p += 2
                    $op = ReadU16 $bytes $p; $p += 2
                    if ($flag -le 1 -and $known -contains $op) {
                        $recCount++
                        $ops = $strs -join ' | '
                        $mark = ''
                        switch ($op) {
                            0 { $mark = 'MARK00/RUNG-HDR' }
                            1 { $mark = 'MARK01/RUNG-END' }
                            2 { $mark = 'S02-OPEN' }
                            3 { $mark = 'S03-CLOSE' }
                            4 { $mark = 'S04-OPEN' }
                            5 { $mark = 'S05-CLOSE' }
                            9 { $mark = 'S09' }
                            12 { $mark = 'END' }
                        }
                        [void]$out.AppendLine((("@{0:X6} op={1:X2} flag={2} cnt={3} {4} [{5}]" -f $i, $op, $flag, $cnt, $mark, $ops)))
                        # nesting bookkeeping for 0x02-0x05
                        if (-not $structDepth.ContainsKey($op)) { $structDepth[$op] = 0 }
                        if ($op -eq 2 -or $op -eq 4) { $structDepth[$op] += 1 }
                        if ($op -eq 3 -or $op -eq 5) { $structDepth[$op] -= 1 }
                        $i = $p
                        continue
                    }
                }
            }
        }
    }
    # RUNGHDR block
    if ($bytes[$i] -eq 0x07 -and $bytes[$i+1] -eq 0x80 -and $bytes[$i+2] -eq 0x09 -and $bytes[$i+3] -eq 0x80) {
        $nn = ReadU16 $bytes ($i+4)
        [void]$out.AppendLine((("@{0:X6} RUNGHDR NN={1}" -f $i, $nn)))
        $i += 6
        continue
    }
    # 03 80 records
    if ($bytes[$i] -eq 0x03 -and $bytes[$i+1] -eq 0x80) {
        # empty rung slot?
        $isZero = $true
        if (($i+21) -le $n) {
            for ($k=10; $k -lt 20; $k++) { if ($bytes[$i+$k] -ne 0) { $isZero=$false; break } }
        } else { $isZero = $false }
        if ($isZero) { [void]$out.AppendLine((("@{0:X6} UNIT-SLOT(21B)" -f $i))); $i += 21; continue }
        # program name record: subtype 01 00 at +4
        if (($i+6) -le $n -and $bytes[$i+4] -eq 0x01 -and $bytes[$i+5] -eq 0x00) {
            $q = $i + 6
            $sb = New-Object System.Text.StringBuilder
            while ($q -lt $n -and $sb.Length -lt 32) {
                $c = $bytes[$q]
                if ($c -lt 0x20 -or $c -gt 0x7E) { break }
                [void]$sb.Append([char]$c); $q++
            }
            if ($sb.Length -gt 0) {
                [void]$out.AppendLine((("@{0:X6} PROGNAME '{1}'" -f $i, $sb.ToString())))
                $i = $q
                continue
            }
        }
    }
    # gap: resync
    $i++
}

[void]$out.AppendLine("")
[void]$out.AppendLine("records: $recCount")
[void]$out.AppendLine((("final nesting: 0x02 open={0} 0x03 open={1} 0x04 open={2} 0x05 open={3}" -f $structDepth[2], $structDepth[3], $structDepth[4], $structDepth[5])))
[System.IO.File]::WriteAllText('D:\Strata\Workspace\OpenLogix\branch-listing.txt', $out.ToString())
Write-Host "records: $recCount"
Write-Host "final nesting: 0x02=$($structDepth[2]) 0x03=$($structDepth[3]) 0x04=$($structDepth[4]) 0x05=$($structDepth[5])"