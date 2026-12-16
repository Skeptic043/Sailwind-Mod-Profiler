param(
    [Parameter(Mandatory=$true)][string]$ReferenceDir,
    [Parameter(Mandatory=$true)][string]$GameManagedDir,
    [string]$ModSynchronizerRoot
)

$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath($PSScriptRoot)
if (-not $ModSynchronizerRoot) {
    $ModSynchronizerRoot = [System.IO.Path]::GetFullPath((Join-Path $root '..\SailwindModSynchronizer'))
}

& (Join-Path $root 'tests\Core\Run.ps1') -ReferenceDir $ReferenceDir -GameManagedDir $GameManagedDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $root 'tests\Instrumentation\Run.ps1') -ReferenceDir $ReferenceDir -GameManagedDir $GameManagedDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $root 'Build.ps1') -ReferenceDir $ReferenceDir -GameManagedDir $GameManagedDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$metadataProject = Join-Path $root 'tests\Metadata\MetadataTests.csproj'
& dotnet build $metadataProject -c Release "-p:ReferenceDir=$ReferenceDir" '-p:NuGetAudit=false'
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $root 'tests\Metadata\bin\Release\net472\MetadataTests.exe') `
    (Join-Path $root 'src\Plugin\bin\Release\net471\SailwindModProfiler.dll')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$zip = & (Join-Path $root 'Package.ps1') -ReferenceDir $ReferenceDir -GameManagedDir $GameManagedDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$zip = $zip | Select-Object -Last 1
$validation = Join-Path $root 'artifacts\validation'
if (-not ([System.IO.Path]::GetFullPath($validation).StartsWith($root + [System.IO.Path]::DirectorySeparatorChar,
    [System.StringComparison]::OrdinalIgnoreCase))) {
    throw "Refusing to clean validation outside the project: $validation"
}
if (Test-Path -LiteralPath $validation) { Remove-Item -LiteralPath $validation -Recurse -Force }
Expand-Archive -LiteralPath $zip -DestinationPath $validation
$expected = @(
    'BepInEx\plugins\SailwindModProfiler\SailwindModProfiler.dll',
    'README.md',
    'LICENSE',
    'CHANGELOG.md'
)
foreach ($relative in $expected) {
    if (-not (Test-Path -LiteralPath (Join-Path $validation $relative))) {
        throw "Package is missing $relative"
    }
}
Write-Output "PASS: package extracts with the complete plugin layout"
& (Join-Path $root 'tests\ModSync\Run.ps1') -ModSynchronizerRoot $ModSynchronizerRoot -Package $zip
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
