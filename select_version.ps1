$ErrorActionPreference = "Stop"
$rootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$releasesRoot = Join-Path $rootDir "releases"
$curVer = if (Test-Path (Join-Path $rootDir "VERSION.txt")) { (Get-Content (Join-Path $rootDir "VERSION.txt") -Raw).Trim() } else { "1.1.0" }

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "  WinPadLink 버전별 보관 목록 (현재 기본 버전: v$curVer)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan

$dirs = Get-ChildItem -Path $releasesRoot -Directory -ErrorAction SilentlyContinue | Sort-Object Name
if (-not $dirs -or $dirs.Count -eq 0) {
    Write-Host "보관된 버전이 없습니다." -ForegroundColor Yellow
    Read-Host "종료하려면 Enter"
    exit 0
}

for ($i = 0; $i -lt $dirs.Count; $i++) {
    $d = $dirs[$i]
    $verTag = $d.Name
    $exe = Get-ChildItem -Path $d.FullName -Filter "*.exe" -File -ErrorAction SilentlyContinue | Select-Object -First 1
    $ipa = Get-ChildItem -Path $d.FullName -Filter "*.ipa" -File -ErrorAction SilentlyContinue | Select-Object -First 1
    $exeStatus = if ($exe) { "EXE 있음 ($($exe.Name))" } else { "EXE 없음" }
    $ipaStatus = if ($ipa) { "IPA 있음 ($($ipa.Name))" } else { "IPA 미빌드" }
    Write-Host ("  [{0}] {1,-8}  |  {2,-34}  |  {3}" -f ($i + 1), $verTag, $exeStatus, $ipaStatus)
}

Write-Host ""
$choice = (Read-Host "실행하거나 폴더를 열 번호를 입력하세요 (1~$($dirs.Count), 그냥 Enter=releases 폴더 열기)").Trim()
if ([string]::IsNullOrWhiteSpace($choice)) {
    Start-Process explorer.exe $releasesRoot
    exit 0
}

$idx = 0
if ([int]::TryParse($choice, [ref]$idx) -and $idx -ge 1 -and $idx -le $dirs.Count) {
    $selectedDir = $dirs[$idx - 1]
    $exe = Get-ChildItem -Path $selectedDir.FullName -Filter "*.exe" -File | Select-Object -First 1
    Start-Process explorer.exe $selectedDir.FullName
    if ($exe) {
        $runNow = Read-Host "$($exe.Name) 을(를) 바로 실행하시겠습니까? (Y/n)"
        if ($runNow -eq "" -or $runNow -match "^[Yy]") {
            Start-Process $exe.FullName
        }
    }
}
