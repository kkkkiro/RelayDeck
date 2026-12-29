# Windows x64, .NET SDK 10 and Microsoft WebView2.
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    New-Item -ItemType Directory -Force -Path artifacts\render | Out-Null
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    dotnet restore src\OrcaClaude\OrcaClaude.csproj --configfile NuGet.Config
    if ($LASTEXITCODE) {throw "Restore failed"}
    dotnet publish src\OrcaClaude\OrcaClaude.csproj --no-restore -c Release --output artifacts\orca
    if ($LASTEXITCODE) {throw "Launcher publish failed"}
    dotnet restore tests\Checks\Checks.csproj --configfile NuGet.Config
    if ($LASTEXITCODE) {throw "Restore failed"}
    dotnet build tests\Checks\Checks.csproj --no-restore -c Release
    if ($LASTEXITCODE) {throw "Build failed"}
    & .\tests\Checks\bin\Release\net10.0-windows\win-x64\Checks.exe
    if ($LASTEXITCODE) {throw "Tests failed"}
    dotnet publish src\RelayDeck\RelayDeck.csproj --no-restore -c Release --output .\release
    if ($LASTEXITCODE) {throw "Publish failed"}
    Get-FileHash -LiteralPath .\release\RelayDeck.exe -Algorithm SHA256
} finally {
    Pop-Location
}
