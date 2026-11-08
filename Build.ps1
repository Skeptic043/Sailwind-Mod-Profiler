param(
    [Parameter(Mandatory=$true)][string]$ReferenceDir,
    [Parameter(Mandatory=$true)][string]$GameManagedDir
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$projects = @((Join-Path $root 'src\Plugin\SailwindModProfiler.csproj'))

foreach ($project in $projects) {
    & dotnet build $project -c Release "-p:ReferenceDir=$ReferenceDir" "-p:GameManagedDir=$GameManagedDir" '-p:NuGetAudit=false'
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
