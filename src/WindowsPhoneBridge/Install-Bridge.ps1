$ErrorActionPreference = 'Stop'

$os = Get-CimInstance Win32_OperatingSystem
if ([int]$os.BuildNumber -lt 20348) {
    throw "רכיב השיחות של Windows דורש build 20348 ומעלה. גרסת המערכת הנוכחית: $($os.BuildNumber)."
}

$developerMode = 0
try {
    $developerMode = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -Name AllowDevelopmentWithoutDevLicense -ErrorAction Stop).AllowDevelopmentWithoutDevLicense
}
catch { }

if ($developerMode -ne 1) {
    Start-Process 'ms-settings:developers'
    throw 'יש להפעיל תחילה מצב מפתח (Developer Mode) בהגדרות Windows, ואז להריץ שוב את התקנת רכיב Bluetooth.'
}

$firewall = Get-Service -Name MpsSvc -ErrorAction SilentlyContinue
if ($firewall -and $firewall.Status -ne 'Running') {
    throw 'שירות חומת האש של Windows אינו פועל. רכיב AppX לא יירשם בלעדיו. יש להפעיל את Windows Defender Firewall ולנסות שוב.'
}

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
    Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion -ForceTargetApplicationShutdown -ErrorAction Stop
    Write-Host 'רכיב הדיבורית נרשם בהצלחה ב-Windows.'
    Write-Host 'כעת ניתן לחזור לתוכנת דיבורית ולסרוק טלפונים.'
}
catch {
    $detail = $_.Exception.Message
    if ($detail -match '80073D0A') {
        throw 'רישום רכיב הדיבורית נכשל מפני ששירות חומת האש של Windows כבוי. יש להפעיל אותו, לאתחל את המחשב ולנסות שוב.'
    }
    throw ("רישום רכיב הדיבורית נכשל: " + $detail)
}