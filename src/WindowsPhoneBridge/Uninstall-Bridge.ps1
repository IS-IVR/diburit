$ErrorActionPreference = 'Continue'
Get-AppxPackage -Name 'ISIVR.Diburit.HandsFree' | Remove-AppxPackage
$destination = Join-Path $env:LOCALAPPDATA 'IS-IVR\Diburit\bridge-1.18.0.0'
if (Test-Path $destination) {
    Remove-Item -Path $destination -Recurse -Force
}
Write-Host 'רכיב הדיבורית הוסר.'