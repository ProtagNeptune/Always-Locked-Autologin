# SPDX-License-Identifier: GPL-2.0-or-later
#requires -Version 7.0
<#
Host coordinator. Supply a trusted lab adapter for guest input, power and
overlay operations. Never invoke trial.ps1 on the host. See Suite.md.
#>
param(
    [Parameter(Mandatory)][ValidateSet('quick','crash','standard','full')][string]$Profile,
    [Parameter(Mandatory)][string]$Folder,
    [Parameter(Mandatory)][scriptblock]$Control,
    [ValidateRange(1,3600)][int]$TimeoutSeconds=600
)
$ErrorActionPreference='Stop'
$lab=Join-Path $PSScriptRoot '../../scripts/lab.ps1'
$Profile=$Profile.ToLowerInvariant()
$plan=& $lab suite $Profile | ConvertFrom-Json
function Close-SuiteGuest([bool]$Completed) {
    try { & $Control 'close' $Folder | Out-Null }
    catch {
        if ($Completed) { throw }
        Write-Warning "Guest cleanup also failed. Check the VM before continuing. $_"
    }
}
function Invoke-SerialPlan {
    $total=[Diagnostics.Stopwatch]::StartNew()
    $closeNeeded=$false
    try {
        foreach ($step in $plan.steps) {
            $stem=if ($step -match '^(pause|unlock)([0-9]+)$') { "pause$($Matches[2])" } else { 'main' }
            $log=Join-Path $Folder "$stem.log"
            Write-Output "Waiting for $step"
            $closeNeeded=$true
            & $Control $step $log | Out-Null
            $timer=[Diagnostics.Stopwatch]::StartNew()
            $length=-1
            $missing=@('no serial data')
            while ($true) {
                if ($timer.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                    throw "Timeout at $step. $($missing -join ', ')"
                }
                if (Test-Path -LiteralPath $log -PathType Leaf) {
                    $size=(Get-Item -LiteralPath $log).Length
                    if ($size -lt $length) { throw "Serial capture truncated at $step" }
                    if ($size -gt $length) {
                        $length=$size
                        $missing=@(& $lab suite $Profile $Folder --step $step --record | ConvertFrom-Json)
                        if (!$missing.Count) { break }
                        if ('guest fixture failed' -in $missing) { throw "Guest fixture failed at $step" }
                        if ($missing -match 'inconclusive unlock timing|checkpoint already exists') {
                            throw "Stopped at $step. $($missing -join ', ')"
                        }
                    }
                }
                Start-Sleep -Milliseconds 500
            }
            Write-Output "$step checked in $([int]$timer.Elapsed.TotalSeconds)s"
            # Keep each guest alive until the verifier has seen a full
            # post-unlock poll. Close it before moving to another copy.
            if ($step -eq 'ownerrecover' -or $step -like 'unlock*') {
                $closeNeeded=$false
                Close-SuiteGuest $true
            }
        }
    } finally {
        if ($closeNeeded) { Close-SuiteGuest $false }
    }
    & $lab suite $Profile $Folder
    Write-Output "Automated steps took $([int]$total.Elapsed.TotalSeconds)s"
    foreach ($review in $plan.separate_reviews) {
        $completed=$false
        try {
            & $Control $review (Join-Path $Folder "$review.log") | Out-Null
            $completed=$true
        } finally { Close-SuiteGuest $completed }
        Write-Output "$review requires separate review"
    }
}

$gate=[Threading.Mutex]::new($false,'Local\AlwaysLockedAutologin-QemuSuite')
$held=$false
try {
    $held=$gate.WaitOne(0)
    if (!$held) { throw 'Another suite is running in this session' }
    # Never replay a reset from a prior run.
    $Folder=(New-Item -ItemType Directory -Path $Folder).FullName
    Invoke-SerialPlan
} finally {
    if ($held) { $gate.ReleaseMutex() }
    $gate.Dispose()
}
