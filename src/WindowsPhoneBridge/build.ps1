$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$package = Join-Path $here 'Package'
New-Item -ItemType Directory -Force -Path $package | Out-Null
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
Write-Host "HfpBridge.exe built successfully: $package\HfpBridge.exe"