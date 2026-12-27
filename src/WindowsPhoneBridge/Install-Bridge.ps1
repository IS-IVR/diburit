$ErrorActionPreference = 'Stop'
$packageSource = Join-Path $PSScriptRoot 'Package'
$required = @('HfpBridge.exe', 'AppxManifest.xml', 'logo.png')
foreach ($name in $required) {
    if (-not (Test-Path (Join-Path $packageSource $name))) {
        throw "Bridge package file is missing: $name. Run the repository build.ps1 first."
    }
}
$destination = Join-Path $env:LOCALAPPDATA 'IS-IVR\Diburit\bridge-1.18.0.0'
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item -Path (Join-Path $packageSource '*') -Destination $destination -Recurse -Force
$manifest = Join-Path $destination 'AppxManifest.xml'
try {
    Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion -ErrorAction Stop
    Write-Host 'רכיב הדיבורית נרשם בהצלחה ב-Windows.'
    Write-Host 'אפשר לסגור חלון זה ולחזור לתוכנת דיבורית.'
}
catch {
    Write-Error ("רישום רכיב הדיבורית נכשל: " + $_.Exception.Message)
    Write-Host 'בדוק שמצב מפתחים מופעל וששירות חומת האש של Windows פועל.'
    exit 1
}