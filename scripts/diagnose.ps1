[CmdletBinding()]
param(
    [ValidateRange(1,86400)] [int]$Samples = 30,
    [ValidateRange(20,30000)] [int]$IntervalMs = 1000,
    [string]$Executable = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\win-x64\GPUProcessMonitor.App.exe')
)
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $Executable)) { throw 'Publish the app first or specify -Executable.' }
# Get-Counter uses localized names. The native collector below is language-neutral.
try {
    Get-Counter -ListSet '*GPU*' | Format-Table CounterSetName,Paths -AutoSize
    $sample = Get-Counter '\GPU Engine(*)\Utilization Percentage','\GPU Process Memory(*)\Dedicated Usage','\GPU Adapter Memory(*)\Shared Usage' -ErrorAction SilentlyContinue
    $sample.CounterSamples | Group-Object { $_.Path.Split('\')[-1] } | Format-Table Name, Count
} catch { Write-Warning $_.Exception.Message }
$report = Join-Path (Get-Location).Path ("gpu-sample-" + [Guid]::NewGuid().ToString('N') + ".json")
$job = Start-Process -FilePath $Executable -ArgumentList @('--diagnose', ('"' + $report + '"'), $Samples, $IntervalMs) -Wait -WindowStyle Hidden -PassThru
if (Test-Path $report) { Get-Content -Raw -LiteralPath $report; Write-Host "Saved $report" }
if ($job.ExitCode -eq 3) { Write-Warning 'No engine counters were readable.' }
elseif ($job.ExitCode) { throw "Collector exited with code $($job.ExitCode)" }
