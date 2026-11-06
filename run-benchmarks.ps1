# Runs every configuration of Task 1 as a SEPARATE process (so the peak memory of each
# configuration is measured on its own) and appends all results to results.csv.
#
# Usage (from the folder that contains numbers.txt):
#   powershell -ExecutionPolicy Bypass -File .\run-benchmarks.ps1 [-Repeats 3] [-Tasks 1a,1b,1c,1c-q6]
#
# Task 2 is NOT run here: the USB drive must be unplugged/replugged before every run,
# see README.md.

param(
    [int]$Repeats = 3,
    [string[]]$Tasks = @("1a", "1b", "1c", "1c-q6"),
    [string]$Csv = "results.csv"
)

$ErrorActionPreference = "Stop"
$exe = Join-Path $PSScriptRoot "Lab1\bin\Release\net8.0\Lab1.exe"
if (-not (Test-Path $exe)) {
    dotnet build (Join-Path $PSScriptRoot "Lab1\Lab1.csproj") -c Release
}

$threadCounts = 1, 2, 4, 8, 16, 32, 64

if ($Tasks -contains "1a") {
    foreach ($t in $threadCounts) {
        for ($r = 1; $r -le $Repeats; $r++) { & $exe task1a --threads $t --csv $Csv }
    }
}

if ($Tasks -contains "1b") {
    # version 1 three times, versions 2 and 3 once (as the lab requires)
    & $exe task1b --version all --csv $Csv
}

if ($Tasks -contains "1c") {
    foreach ($t in $threadCounts) {
        for ($r = 1; $r -le $Repeats; $r++) { & $exe task1c --workers $t --csv $Csv }
    }
}

if ($Tasks -contains "1c-q6") {
    # Question 6 of Task 1c: batches of a single line (4 workers), and a queue with no size limit.
    # With 1 worker the reader is faster than the worker, so an unbounded queue keeps growing.
    & $exe task1c --workers 4 --batch 1 --csv $Csv
    & $exe task1c --workers 1 --capacity 0 --csv $Csv
    & $exe task1c --workers 4 --capacity 0 --csv $Csv
}

Write-Host "Done. Results appended to $Csv"
