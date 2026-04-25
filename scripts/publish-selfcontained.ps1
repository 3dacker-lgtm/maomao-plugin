param(
  [string]$Runtime = "win-x64",
  [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$apiProject = Join-Path $repoRoot "MaomaoApp.Api\MaomaoApp.Api.csproj"
$apiDataDir = Join-Path $repoRoot "MaomaoApp.Api\data"
$publishDir = Join-Path $repoRoot ("publish\MaomaoApp.Api-{0}" -f $Runtime)

$localDb = Join-Path $env:LOCALAPPDATA "MaomaoApp\ozon.db"
$seedDb = Join-Path $apiDataDir "ozon.db"

if (Test-Path $localDb) {
  New-Item -ItemType Directory -Force -Path $apiDataDir | Out-Null
  Copy-Item -LiteralPath $localDb -Destination $seedDb -Force
  Write-Host "Seed DB copied:" $seedDb
} else {
  Write-Host "Local DB not found, skip seed copy:" $localDb
}

dotnet publish $apiProject `
  -c $Configuration `
  -r $Runtime `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:PublishTrimmed=false `
  -o $publishDir

Write-Host "Publish output:" $publishDir
