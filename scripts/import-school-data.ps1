# Downloads and loads the open school datasets (NSW intake zones, NSW public schools, OpenStreetMap private schools + childcare).
# Raw downloads go to src/PropertySite.Api/App_Data/school-data (git-ignored). Stop a running API first if the build is locked.
$ErrorActionPreference = 'Stop'
$api = Join-Path $PSScriptRoot '..\src\PropertySite.Api'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project $api -- import-school-data
exit $LASTEXITCODE
