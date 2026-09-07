$ErrorActionPreference = 'Stop'
foreach ($project in @('ConfigPersistence/ConfigPersistence.csproj', 'CoreRegression/CoreRegression.csproj')) {
    & dotnet run --project (Join-Path $PSScriptRoot $project)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
