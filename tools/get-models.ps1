<#
.SYNOPSIS
    Downloads the Whisper ggml model files used by the engine prototype.

.DESCRIPTION
    Model files are multi-gigabyte binaries and are deliberately not committed
    to git. Run this once on a fresh clone.

    Models come from the whisper.cpp model repository on Hugging Face. They are
    the same weights OpenAI released under the MIT licence, converted to the
    ggml format that whisper.cpp reads.
#>
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\models'),
    [string[]]$Models = @('ggml-small.bin', 'ggml-large-v3-turbo.bin', 'ggml-large-v3.bin')
)

$ErrorActionPreference = 'Stop'
$base = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main'

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$Destination = (Resolve-Path $Destination).Path

foreach ($model in $Models) {
    $target = Join-Path $Destination $model

    if (Test-Path $target) {
        $sizeMb = [math]::Round((Get-Item $target).Length / 1MB, 1)
        Write-Host "SKIP  $model already present ($sizeMb MB)"
        continue
    }

    Write-Host "GET   $model ..."
    & curl.exe -L --fail --progress-bar -o $target "$base/$model"

    if ($LASTEXITCODE -ne 0) {
        if (Test-Path $target) { Remove-Item $target -Force }
        throw "Download failed for $model (curl exit $LASTEXITCODE)"
    }

    $sizeMb = [math]::Round((Get-Item $target).Length / 1MB, 1)
    Write-Host "OK    $model ($sizeMb MB)"
}

Write-Host ''
Write-Host "Models are in $Destination"
