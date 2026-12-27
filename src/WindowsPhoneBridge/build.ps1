# MODIFIED BY IS-IVR: adapted from YAHBDK Diburit 1.18.0.0; see third_party/YAHBDK/NOTICE.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$package = Join-Path $here 'Package'
New-Item -ItemType Directory -Force -Path $package | Out-Null

# Generate the required package logo locally. No external asset is downloaded.
Add-Type -AssemblyName System.Drawing
$bitmap = New-Object System.Drawing.Bitmap(150, 150)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.Clear([System.Drawing.Color]::FromArgb(248, 250, 252))
$body = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(31, 63, 98))
$screen = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(235, 242, 249))
$pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(31, 63, 98), 6)
$graphics.FillRectangle($body, 42, 24, 66, 102)
$graphics.FillRectangle($screen, 49, 36, 52, 76)
$graphics.DrawEllipse($screen, 71, 116, 8, 8)
$graphics.DrawArc($pen, 57, 47, 36, 36, 210, 120)
$graphics.DrawArc($pen, 54, 57, 42, 42, 30, 120)
$bitmap.Save((Join-Path $package 'logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$pen.Dispose(); $screen.Dispose(); $body.Dispose(); $graphics.Dispose(); $bitmap.Dispose()

$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$md = "$env:WINDIR\System32\WinMetadata"
$csc = Join-Path $fw 'csc.exe'
if (-not (Test-Path $csc)) { throw "Framework C# compiler not found: $csc" }

$refs = @(
    "$fw\System.Runtime.dll",
    "$fw\System.Runtime.WindowsRuntime.dll",
    "$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
    "$fw\System.Threading.Tasks.dll",
    "$md\Windows.Foundation.winmd",
    "$md\Windows.ApplicationModel.winmd",
    "$md\Windows.Devices.winmd",
    "$md\Windows.UI.winmd",
    "$md\Windows.System.winmd",
    "$md\Windows.Storage.winmd",
    "$md\Windows.Security.winmd",
    "$md\Windows.Media.winmd"
)
foreach ($ref in $refs) {
    if (-not (Test-Path $ref)) { throw "Required Windows metadata reference is missing: $ref" }
}
$refArgs = $refs | ForEach-Object { "/r:$_" }

& $csc /nologo /utf8output /target:winexe /platform:x64 /optimize+ "/win32manifest:$package\HfpBridge.exe.manifest" "/out:$package\HfpBridge.exe" $refArgs "$here\Upstream\HfpBridge.cs" "$here\Upstream\SoundMeter.cs" "$here\Upstream\Obex.cs" "$here\Upstream\Info.cs"
if ($LASTEXITCODE -ne 0) { throw "HfpBridge compilation failed with exit code $LASTEXITCODE" }

& $csc /nologo /utf8output /target:winexe /platform:x64 /optimize+ "/out:$package\Voice.exe" $refArgs "$here\Upstream\Voice.cs" "$here\Upstream\Recorder.cs" "$here\Upstream\InfoVoice.cs"
if ($LASTEXITCODE -ne 0) { throw "Voice compilation failed with exit code $LASTEXITCODE" }

Write-Host "HfpBridge.exe and Voice.exe built successfully in $package"
