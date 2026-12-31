# SPDX-License-Identifier: GPL-2.0-or-later
# Run the offline tools from PowerShell 7 with captured output and no console window.
#requires -Version 7.0
param(
    [ValidateSet('build', 'test', 'verify', 'suite')]
    [string]$Task
)

$ErrorActionPreference = 'Stop'
if (!$Task) { throw 'Choose build, test, verify or suite.' }
$tool = switch ($Task) {
    'build'  { 'build_lab.py' }
    'suite'  { 'suite.py' }
    'verify' { 'verify_boots.py' }
}

$start = [Diagnostics.ProcessStartInfo]::new((Get-Command pythonw.exe -CommandType Application | Select-Object -First 1).Source)
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.Encoding]::UTF8
$start.Environment['PYTHONIOENCODING'] = 'utf-8'
$start.ArgumentList.Add('-B')
if ($Task -eq 'test') {
    foreach ($arg in '-m','unittest','discover','-s',(Join-Path $PSScriptRoot '../tests')) {
        $start.ArgumentList.Add($arg)
    }
} else {
    $start.ArgumentList.Add((Join-Path $PSScriptRoot $tool))
}
foreach ($argument in $args) {
    $start.ArgumentList.Add($argument)
}

$child = [Diagnostics.Process]::Start($start)
try {
    try { $child.PriorityClass = 'Idle' } catch [InvalidOperationException] {}
    $output = $child.StandardOutput.ReadToEndAsync()
    $errors = $child.StandardError.ReadToEndAsync()
    $child.WaitForExit()
    if ($output.Result) { Write-Output $output.Result.TrimEnd() }
    if ($errors.Result) { Write-Output $errors.Result.TrimEnd() }
    if ($child.ExitCode -ne 0) { throw "Lab $Task ended with exit code $($child.ExitCode)" }
} finally {
    $child.Dispose()
}
