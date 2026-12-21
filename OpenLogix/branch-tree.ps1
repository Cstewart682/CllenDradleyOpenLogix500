# branch-tree.ps1 — reconstruct the CBranch/CBranchLeg tree from branch-listing.txt
$lines = Get-Content D:\Strata\Workspace\OpenLogix\branch-listing.txt
$stack = New-Object System.Collections.ArrayList   # entries: 'B' (branch) or 'L' (leg)
$violations = @()
$branches = @()      # each: @{ legs = list of leg instruction lists; depth }
$standaloneLegs = 0
$legInstrCounts = @()
$curLeg = $null
$curBranch = $null
$op09ctx = @()

function Pop($expect, $line) {
    if ($script:stack.Count -eq 0 -or $script:stack[$script:stack.Count-1] -ne $expect) {
        $script:violations += "line '$($script:lines[$line])' expected $expect, stack=$($script:stack -join '')"
        return $false
    }
    $script:stack.RemoveAt($script:stack.Count-1)
    return $true
}

$lineNo = 0
foreach ($ln in $lines) {
    $lineNo++
    if ($ln -match 'op=02 ') {
        [void]$stack.Add('B')
        $curBranch = New-Object ArrayList
    }
    elseif ($ln -match 'op=04 ') {
        if ($stack.Count -gt 0 -and $stack[$stack.Count-1] -eq 'B') {
            [void]$stack.Add('L')
            $curLeg = New-Object ArrayList
        } else {
            $standaloneLegs++
            [void]$stack.Add('L')
            $curLeg = New-Object ArrayList
            $violations += "standalone leg at $ln"
        }
    }
    elseif ($ln -match 'op=05 ') {
        if (Pop 'L' $lineNo) {
            $legInstrCounts.Add($curLeg.Count)
            if ($curBranch -ne $null) { [void]$curBranch.Add($curLeg) }
            $curLeg = $null
        }
    }
    elseif ($ln -match 'op=03 ') {
        if (Pop 'B' $lineNo) {
            $branches += @{ legs = $curBranch; depth = $stack.Count }
            $curBranch = $null
        }
    }
    elseif ($ln -match 'op=09 ') {
        $op09ctx += "$ln :: ctx=[$($stack -join '')]"
    }
    elseif ($ln -match 'op=([0-9A-F]{2}) ') {
        # instruction record
        if ($curLeg -ne $null) { [void]$curLeg.Add($Matches[1]) }
        elseif ($stack.Count -gt 0 -and $stack[$stack.Count-1] -eq 'B') {
            $violations += "instruction op=$($Matches[1]) directly inside branch (no leg) at line $lineNo"
        }
    }
}

Write-Host "branches: $($branches.Count)  legs: $($legInstrCounts.Count)  standalone legs: $standaloneLegs"
Write-Host "violations: $($violations.Count)"
$violations | Select-Object -First 10 | ForEach-Object { "  $_" }
Write-Host ''
Write-Host 'legs per branch distribution:'
$branches | ForEach-Object { $_.legs.Count } | Group-Object | Sort-Object Name | ForEach-Object { "  $($_.Count) branches have $($_.Name) legs" }
Write-Host ''
Write-Host 'instructions per leg distribution:'
$legInstrCounts | Group-Object | Sort-Object { [int]$_.Name } | ForEach-Object { "  $($_.Count) legs have $($_.Name) instructions" }
Write-Host ''
Write-Host "op 0x09 occurrences: $($op09ctx.Count)"
$op09ctx | ForEach-Object { "  $_" }
Write-Host ''
Write-Host '--- first 3 branches reconstructed (legs -> opcodes) ---'
$b = 0
foreach ($br in $branches | Select-Object -First 3) {
    Write-Host "branch #$b (depth $($br.depth)):"
    $l = 0
    foreach ($leg in $br.legs) { Write-Host "    leg $l : [$($leg -join ' ')]"; $l++ }
    $b++
}
Write-Host ''
Write-Host '--- largest branch ---'
$big = $branches | Sort-Object { $_.legs.Count } -Descending | Select-Object -First 1
Write-Host "legs: $($big.legs.Count)"
$l = 0
foreach ($leg in $big.legs) { Write-Host "    leg $l : [$($leg -join ' ')]"; $l++ }