param(
    [Parameter(Mandatory=$true)][string]$ReferenceDir,
    [Parameter(Mandatory=$true)][string]$GameManagedDir
)

$ErrorActionPreference = 'Stop'
$personal = Join-Path $PSScriptRoot '..\Fixtures\PersonalFixture\PersonalFixture.csproj'
$excluded = Join-Path $PSScriptRoot '..\Fixtures\ExcludedFixture\ExcludedFixture.csproj'
$late = Join-Path $PSScriptRoot '..\Fixtures\LateFixture\LateFixture.csproj'
foreach ($project in @($personal, $excluded, $late, (Join-Path $PSScriptRoot 'InstrumentationTests.csproj'))) {
    & dotnet build $project -c Release "-p:ReferenceDir=$ReferenceDir" `
        "-p:GameManagedDir=$GameManagedDir" '-p:NuGetAudit=false'
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$personalDll = Join-Path $PSScriptRoot '..\Fixtures\PersonalFixture\bin\Release\net472\PersonalFixture.dll'
$excludedDll = Join-Path $PSScriptRoot '..\Fixtures\ExcludedFixture\bin\Release\net472\ExcludedFixture.dll'
$lateDll = Join-Path $PSScriptRoot '..\Fixtures\LateFixture\bin\Release\net472\LateFixture.dll'
& (Join-Path $PSScriptRoot 'bin\Release\net472\InstrumentationTests.exe') $personalDll $excludedDll $lateDll
exit $LASTEXITCODE
