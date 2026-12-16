param(
    [Parameter(Mandatory=$true)][string]$ReferenceDir,
    [Parameter(Mandatory=$true)][string]$GameManagedDir
)

$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath($PSScriptRoot)
& (Join-Path $root 'Build.ps1') -ReferenceDir $ReferenceDir -GameManagedDir $GameManagedDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$artifacts = Join-Path $root 'artifacts'
$stage = Join-Path $artifacts 'package-root'
$zip = Join-Path $artifacts 'SailwindModProfiler-0.2.4.zip'
if (-not ([System.IO.Path]::GetFullPath($stage).StartsWith($root + [System.IO.Path]::DirectorySeparatorChar,
    [System.StringComparison]::OrdinalIgnoreCase))) {
    throw "Refusing to clean staging outside the project: $stage"
}
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'BepInEx\plugins\SailwindModProfiler') | Out-Null

Copy-Item -LiteralPath (Join-Path $root 'src\Plugin\bin\Release\net471\SailwindModProfiler.dll') `
    -Destination (Join-Path $stage 'BepInEx\plugins\SailwindModProfiler\SailwindModProfiler.dll')
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $stage
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $stage
Copy-Item -LiteralPath (Join-Path $root 'CHANGELOG.md') -Destination $stage

New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
Write-Output $zip
