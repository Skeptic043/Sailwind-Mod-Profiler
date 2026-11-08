param(
    [Parameter(Mandatory=$true)][string]$ReferenceDir,
    [Parameter(Mandatory=$true)][string]$GameManagedDir
)

$ErrorActionPreference = 'Stop'
& dotnet build (Join-Path $PSScriptRoot 'CoreTests.csproj') -c Release `
    "-p:ReferenceDir=$ReferenceDir" "-p:GameManagedDir=$GameManagedDir" '-p:NuGetAudit=false'
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $PSScriptRoot 'bin\Release\net472\CoreTests.exe')
exit $LASTEXITCODE
