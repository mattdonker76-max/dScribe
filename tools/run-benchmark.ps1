<#
.SYNOPSIS
    Runs the Phase 1 GPU-vs-CPU benchmark matrix.

.DESCRIPTION
    whisper.cpp loads its native library once per process and keeps it for the
    life of that process, so a single run can only ever exercise one backend.
    This script therefore launches a separate process for every
    (model, backend) combination and collects the results into one CSV.

.EXAMPLE
    .\tools\run-benchmark.ps1 -Count 25
#>
param(
    # Deliberately not named $Input -- that is a reserved PowerShell automatic
    # variable (the pipeline input enumerator) and binding it breaks the script.
    [string]$InputPath = 'C:\_RadiotoWeb\sdr_transcriber 2\Process\Transcribed',
    [string[]]$Models = @('ggml-small.bin', 'ggml-large-v3-turbo.bin', 'ggml-large-v3.bin'),
    [string[]]$Backends = @('vulkan', 'cpu'),
    [int]$Count = 25,
    [int]$MinKb = 8,
    [string]$OutputDir = (Join-Path $PSScriptRoot '..\benchmark-results')
)

$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$modelDir = Join-Path $repo 'models'
$exe = Join-Path $repo 'src\RadioTranscriber.EngineProto\bin\Release\net9.0\RadioTranscriber.EngineProto.exe'

if (-not (Test-Path $exe)) {
    throw "Release build not found. Run: dotnet build $repo\RadioTranscriber.sln -c Release"
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$summaryPath = Join-Path $OutputDir "benchmark-$stamp.txt"
$combinedCsv = Join-Path $OutputDir "benchmark-$stamp.csv"

Write-Host "Benchmark matrix: $($Models.Count) models x $($Backends.Count) backends = $($Models.Count * $Backends.Count) runs"
Write-Host "Clips per run   : $Count (min $MinKb KB)"
Write-Host "Results         : $summaryPath"
Write-Host ''

$first = $true

foreach ($model in $Models) {
    $modelPath = Join-Path $modelDir $model

    if (-not (Test-Path $modelPath)) {
        Write-Warning "SKIP $model - not downloaded. Run tools\get-models.ps1"
        continue
    }

    foreach ($backend in $Backends) {
        $label = "$model / $backend"
        Write-Host "=== $label" -ForegroundColor Cyan

        $runCsv = Join-Path $OutputDir "run-$stamp-$($model -replace '\.bin$','')-$backend.csv"

        $output = & $exe --model $modelPath --input $InputPath --backend $backend `
                         --count $Count --min-kb $MinKb --csv $runCsv --quiet 2>&1 | Out-String

        Write-Host $output
        Add-Content -Path $summaryPath -Value "=== $label" -Encoding utf8
        Add-Content -Path $summaryPath -Value $output -Encoding utf8

        # Merge this run's rows into the combined CSV, keeping only one header.
        if (Test-Path $runCsv) {
            if ($first) {
                Get-Content $runCsv | Set-Content $combinedCsv -Encoding utf8
                $first = $false
            } else {
                Get-Content $runCsv | Select-Object -Skip 1 | Add-Content $combinedCsv -Encoding utf8
            }
        }
    }
}

Write-Host ''
Write-Host "Done. Summary: $summaryPath"
Write-Host "      Combined CSV: $combinedCsv"
