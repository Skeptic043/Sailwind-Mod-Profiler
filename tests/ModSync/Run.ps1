param(
    [Parameter(Mandatory=$true)][string]$ModSynchronizerRoot,
    [Parameter(Mandatory=$true)][string]$Package
)

$ErrorActionPreference = 'Stop'
$python = Join-Path $ModSynchronizerRoot '.venv\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python)) {
    throw "Mod Synchronizer Python environment not found: $python"
}

$tempRoot = Join-Path (Split-Path -Parent ([System.IO.Path]::GetFullPath($Package))) 'modsync-temp'
New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
$env:TEMP = $tempRoot
$env:TMP = $tempRoot
$env:PYTHONPATH = Join-Path $ModSynchronizerRoot 'src'
& $python (Join-Path $PSScriptRoot 'check_package.py') $Package
exit $LASTEXITCODE
