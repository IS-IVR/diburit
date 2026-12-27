param(
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host 'Restoring Diburit solution...'
dotnet restore "$PSScriptRoot\Diburit.sln"
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed: $LASTEXITCODE" }

Write-Host 'Building solution (the WPF project builds the Windows HFP bridge first)...'
dotnet build "$PSScriptRoot\Diburit.sln" -c Release --no-restore
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed: $LASTEXITCODE" }

if (-not $SkipTests) {
    Write-Host 'Running tests...'
    dotnet test "$PSScriptRoot\Diburit.sln" -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed: $LASTEXITCODE" }
}
Write-Host 'Diburit build completed.'
