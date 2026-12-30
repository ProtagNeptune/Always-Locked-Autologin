#requires -Version 7.0
<#
Host coordinator. Supply a trusted lab adapter for guest input, power and
overlay operations. Never invoke trial.ps1 on the host. See Suite.md.
#>
param(
    [Parameter(Mandatory)][ValidateSet('quick','standard','full')][string]$Profile,
    [Parameter(Mandatory)][string]$Folder,
    [Parameter(Mandatory)][scriptblock]$Control,
    [ValidateRange(1,3600)][int]$TimeoutSeconds=600
)
$ErrorActionPreference='Stop'
$lab=Join-Path $PSScriptRoot '../../scripts/lab.ps1'
$Profile=$Profile.ToLowerInvariant()
$plan=& $lab suite $Profile | ConvertFrom-Json
function Invoke-SerialPlan {
    $total=[Diagnostics.Stopwatch]::StartNew()
    try {
        foreach ($step in $plan.steps) {
            $stem=if ($step -match '^(pause|unlock)([0-9]+)$') { "pause$($Matches[2])" } else { 'main' }
            $log=Join-Path $Folder "$stem.log"
            $timer=[Diagnostics.Stopwatch]::StartNew()
            Write-Output "Waiting for $step"
            & $Control $step $log | Out-Null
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
                        $missing=@(& $lab suite $Profile $Folder --step $step | ConvertFrom-Json)
                        if (!$missing.Count) { break }
                        if ('guest fixture failed' -in $missing) { throw "Guest fixture failed at $step" }
                    }
                }
                Start-Sleep -Milliseconds 500
            }
            Write-Output "$step checked in $([int]$timer.Elapsed.TotalSeconds)s"
        }
    } finally {
        & $Control 'close' $Folder | Out-Null
    }
    & $lab suite $Profile $Folder
    Write-Output "Automated steps took $([int]$total.Elapsed.TotalSeconds)s"
    foreach ($review in $plan.separate_reviews) {
        try { & $Control $review (Join-Path $Folder "$review.log") | Out-Null }
        finally { & $Control 'close' $Folder | Out-Null }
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
