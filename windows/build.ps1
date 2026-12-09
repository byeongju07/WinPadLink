param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$winmd = "C:\Windows\System32\WinMetadata"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $scriptDir
$versionFile = Join-Path $rootDir "VERSION.txt"

if ([string]::IsNullOrWhiteSpace($Version)) {
    if (Test-Path $versionFile) {
        $Version = (Get-Content $versionFile -Raw).Trim()
    } else {
        $Version = "1.1.0"
    }
} else {
    $Version = $Version.Trim().TrimStart("v", "V")
    Set-Content -Path $versionFile -Value $Version -Encoding UTF8
}

# Sync AppVersion.cs
$fourPart = if (($Version.Split(".")).Count -eq 3) { "$Version.0" } else { "1.1.0.0" }
$appVerPath = Join-Path $scriptDir "src\AppVersion.cs"
$appVerContent = @"
using System.Reflection;

[assembly: AssemblyTitle("WinPadLink Host v$Version")]
[assembly: AssemblyProduct("WinPadLink")]
[assembly: AssemblyVersion("$fourPart")]
[assembly: AssemblyFileVersion("$fourPart")]

namespace WinPadLinkHost
{
    internal static class AppVersion
    {
        public const string Current = "$Version";
    }
}
"@
Set-Content -Path $appVerPath -Value $appVerContent -Encoding UTF8

# Prepare versioned release directory
$releaseDir = Join-Path $rootDir "releases\v$Version"
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null

$outExe = Join-Path $releaseDir "WinPadLinkHost_v$Version.exe"
if (Test-Path $outExe) {
    $backupDir = Join-Path $releaseDir "backups"
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    $stamp = Get-Date -Format "yyyyMMdd_HHmmss"
    $bakExe = Join-Path $backupDir "WinPadLinkHost_v${Version}_$stamp.exe"
    Copy-Item -Path $outExe -Destination $bakExe -Force
    Write-Host "Backed up previous build to: $bakExe" -ForegroundColor DarkGray
    try {
        Remove-Item $outExe -Force -ErrorAction Stop
    } catch {
        Move-Item $outExe "$outExe.running_$stamp.bak" -Force -ErrorAction SilentlyContinue
    }
}

$sources = Get-ChildItem -Path (Join-Path $scriptDir "src") -Filter "*.cs" | ForEach-Object { $_.FullName }

$refs = @(
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Web.Extensions.dll",
    "/r:$fw\System.Runtime.WindowsRuntime.dll",
    "/r:$fw\System.Runtime.dll",
    "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
    "/r:$fw\System.Threading.Tasks.dll",
    "/r:$winmd\Windows.Foundation.winmd",
    "/r:$winmd\Windows.Devices.winmd",
    "/r:$winmd\Windows.Storage.winmd"
)

Write-Host "Building WinPadLinkHost v$Version -> $outExe ..."
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/out:$outExe" @refs @sources
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

# Save per-version source snapshot (windows/src + ios)
$snapDir = Join-Path $releaseDir "src_snapshot"
if (Test-Path $snapDir) { Remove-Item $snapDir -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $snapDir "windows") -Force | Out-Null
Copy-Item -Path (Join-Path $scriptDir "src") -Destination (Join-Path $snapDir "windows\src") -Recurse -Force
Copy-Item -Path (Join-Path $rootDir "ios") -Destination (Join-Path $snapDir "ios") -Recurse -Force

# Clean legacy unversioned exe if not in use
$legacyExe = Join-Path $scriptDir "WinPadLinkHost.exe"
if (Test-Path $legacyExe) {
    Remove-Item $legacyExe -Force -ErrorAction SilentlyContinue
}

Write-Host "Build & snapshot succeeded: $outExe" -ForegroundColor Green
