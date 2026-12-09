# WinPadLink - 버전별 분리 관리형 GitHub Actions(macOS) SideStore .ipa 자동 빌드 & 다운로드 스크립트
$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$rootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$versionFile = Join-Path $rootDir "VERSION.txt"
$currentVer = if (Test-Path $versionFile) { (Get-Content $versionFile -Raw).Trim() } else { "1.1.0" }

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "  WinPadLink 버전별 iOS (.ipa) 클라우드 자동 빌드 도구" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host ""
Write-Host "기존 버전 파일을 덮어쓰지 않고 releases\v{버전}\ 폴더에 분리 저장합니다." -ForegroundColor Gray
$verInput = (Read-Host "빌드할 버전을 입력하세요 (그냥 Enter 입력 시 현재 버전 v$currentVer 사용)").Trim()
$targetVer = if ([string]::IsNullOrWhiteSpace($verInput)) { $currentVer } else { $verInput.TrimStart("v", "V") }

if ($targetVer -ne $currentVer) {
    Set-Content -Path $versionFile -Value $targetVer -Encoding UTF8
    $projYml = Join-Path $rootDir "ios\project.yml"
    if (Test-Path $projYml) {
        $ymlText = Get-Content $projYml -Raw
        $ymlText = [regex]::Replace($ymlText, 'MARKETING_VERSION:\s*"[^"]+"', "MARKETING_VERSION: `"$targetVer`"")
        Set-Content -Path $projYml -Value $ymlText -Encoding UTF8
    }
    Write-Host "  -> 새 버전 v$targetVer 으로 설정되었으며 Windows 호스트도 v$targetVer 으로 함께 빌드합니다..." -ForegroundColor Green
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $rootDir "windows\build.ps1") -Version $targetVer
}

$releaseDir = Join-Path $rootDir "releases\v$targetVer"
New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
$ipaFileName = "WinPadLink_v$targetVer.ipa"
$destIpa = Join-Path $releaseDir $ipaFileName

Write-Host ""
Write-Host "[빌드 대상] v$targetVer  ->  저장 위치: releases\v$targetVer\$ipaFileName" -ForegroundColor Yellow
Write-Host "[준비물] GitHub Personal Access Token (Classic) — 'repo' 와 'workflow' 권한 체크" -ForegroundColor Yellow

$tokenDir = Join-Path $env:LOCALAPPDATA "WinPadLink"
$tokenPath = Join-Path $tokenDir "github_token.dat"

function Load-SavedGitHubToken {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return $null }
    try {
        $enc = (Get-Content -Path $Path -Raw).Trim()
        if ([string]::IsNullOrWhiteSpace($enc)) { return $null }
        $sec = ConvertTo-SecureString $enc
        $cred = New-Object System.Net.NetworkCredential("", $sec)
        return $cred.Password
    } catch {
        return $null
    }
}

function Save-GitHubToken {
    param([string]$Path, [string]$PlainToken)
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $sec = ConvertTo-SecureString $PlainToken -AsPlainText -Force
    $enc = ConvertFrom-SecureString $sec
    Set-Content -Path $Path -Value $enc -Encoding UTF8
}

function Prompt-NewGitHubToken {
    param([string]$Path)
    $openTokenPage = Read-Host "브라우저에서 GitHub 토큰 발급 페이지를 여시겠습니까? (이미 토큰이 있으면 n 입력) [y/N]"
    if ($openTokenPage -match "^[Yy]") {
        Start-Process "https://github.com/settings/tokens/new?scopes=repo,workflow&description=WinPadLink-IPA-Builder"
        Write-Host "브라우저에서 토큰 생성 후 ghp_... 문자열을 복사해 오세요." -ForegroundColor Green
        Write-Host ""
    }

    $entered = (Read-Host "GitHub 토큰(ghp_...)을 붙여넣고 Enter를 누르세요").Trim()
    if ([string]::IsNullOrWhiteSpace($entered)) {
        Write-Host "토큰이 입력되지 않아 종료합니다." -ForegroundColor Red
        exit 1
    }

    $saveChoice = Read-Host "다음부터 입력 없이 쓸 수 있도록 이 PC에 암호화 저장할까요? [Y/n]"
    if ($saveChoice -eq "" -or $saveChoice -match "^[Yy]") {
        Save-GitHubToken -Path $Path -PlainToken $entered
        Write-Host "  -> 토큰을 Windows 계정 암호화로 안전하게 저장했습니다 ($Path)" -ForegroundColor Green
    }
    return $entered
}

$token = $null
$savedToken = Load-SavedGitHubToken -Path $tokenPath
if (-not [string]::IsNullOrWhiteSpace($savedToken)) {
    $masked = if ($savedToken.Length -gt 10) { $savedToken.Substring(0, 6) + "..." + $savedToken.Substring($savedToken.Length - 4) } else { "***" }
    Write-Host ""
    Write-Host "저장된 GitHub 토큰을 찾았습니다: $masked" -ForegroundColor Green
    $useSaved = Read-Host "저장된 토큰을 바로 사용할까요? (Enter=사용 / n=새 토큰 입력 / d=저장된 토큰 삭제) [Y/n/d]"
    if ($useSaved -match "^[Dd]") {
        Remove-Item -Path $tokenPath -Force -ErrorAction SilentlyContinue
        Write-Host "  -> 저장된 토큰을 삭제했습니다." -ForegroundColor Yellow
        $token = Prompt-NewGitHubToken -Path $tokenPath
    } elseif ($useSaved -match "^[Nn]") {
        $token = Prompt-NewGitHubToken -Path $tokenPath
    } else {
        $token = $savedToken
    }
} else {
    $token = Prompt-NewGitHubToken -Path $tokenPath
}

$headers = @{
    "Authorization"        = "Bearer $token"
    "Accept"               = "application/vnd.github+json"
    "User-Agent"           = "WinPadLink-Builder"
    "X-GitHub-Api-Version" = "2022-11-28"
}

Write-Host "`n[1/5] GitHub 계정 확인 중..." -ForegroundColor Cyan
try {
    $user = Invoke-RestMethod -Method Get -Uri "https://api.github.com/user" -Headers $headers
} catch {
    Write-Host "GitHub 인증에 실패했습니다. 토큰이 만료되었거나 잘못되었습니다." -ForegroundColor Red
    if (Test-Path $tokenPath) {
        Remove-Item -Path $tokenPath -Force -ErrorAction SilentlyContinue
        Write-Host "기존에 저장된 잘못된 토큰을 삭제했습니다. 새 토큰을 입력해 주세요." -ForegroundColor Yellow
    }
    $token = Prompt-NewGitHubToken -Path $tokenPath
    $headers["Authorization"] = "Bearer $token"
    $user = Invoke-RestMethod -Method Get -Uri "https://api.github.com/user" -Headers $headers
}
$owner = $user.login
Write-Host "  -> 로그인 확인됨: $owner" -ForegroundColor Green

$repoName = "WinPadLink"
Write-Host "`n[2/5] GitHub 저장소($owner/$repoName) 확인 중..." -ForegroundColor Cyan
$repo = $null
try {
    $repo = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName" -Headers $headers
    Write-Host "  -> 저장소 연결됨: $($repo.html_url)" -ForegroundColor Green
} catch {
    $createBody = @{
        name        = $repoName
        description = "Windows to iPhone/iPad Keyboard, Mouse, Clipboard & Dual Monitor Link"
        private     = $false
        auto_init   = $true
    } | ConvertTo-Json
    $repo = Invoke-RestMethod -Method Post -Uri "https://api.github.com/user/repos" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($createBody))
    Write-Host "  -> 새 Public 저장소 생성 완료: $($repo.html_url)" -ForegroundColor Green
    Start-Sleep -Seconds 3
}

$branch = if ($repo.default_branch) { $repo.default_branch } else { "main" }
$refInfo = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName/git/ref/heads/$branch" -Headers $headers
$parentSha = $refInfo.object.sha

Write-Host "`n[3/5] v$targetVer 소스 업로드 중 (기존 releases 보관 폴더는 건드리지 않음)..." -ForegroundColor Cyan
$allFiles = Get-ChildItem -Path $rootDir -Recurse -File | Where-Object {
    $rel = $_.FullName.Substring($rootDir.Length + 1).Replace("\", "/")
    (-not $rel.StartsWith("releases/")) -and
    (-not $rel.StartsWith(".git/")) -and
    (-not $rel.EndsWith(".exe")) -and
    (-not $rel.EndsWith(".ipa")) -and
    (-not $rel.EndsWith(".zip")) -and
    (-not $rel.EndsWith(".bak"))
}

$treeItems = @()
foreach ($f in $allFiles) {
    $relPath = $f.FullName.Substring($rootDir.Length + 1).Replace("\", "/")
    $bytes = [System.IO.File]::ReadAllBytes($f.FullName)
    $b64 = [Convert]::ToBase64String($bytes)
    $blobBody = @{
        content  = $b64
        encoding = "base64"
    } | ConvertTo-Json -Compress
    $blob = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$owner/$repoName/git/blobs" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($blobBody))
    $treeItems += @{
        path = $relPath
        mode = "100644"
        type = "blob"
        sha  = $blob.sha
    }
    Write-Host "  업로드됨: $relPath"
}

$treeBody = @{ tree = $treeItems } | ConvertTo-Json -Depth 5 -Compress
$newTree = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$owner/$repoName/git/trees" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($treeBody))

$commitBody = @{
    message = "Release WinPadLink v$targetVer"
    tree    = $newTree.sha
    parents = @($parentSha)
} | ConvertTo-Json -Compress
$newCommit = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$owner/$repoName/git/commits" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($commitBody))

$refBody = @{ sha = $newCommit.sha; force = $true } | ConvertTo-Json -Compress
$null = Invoke-RestMethod -Method Patch -Uri "https://api.github.com/repos/$owner/$repoName/git/refs/heads/$branch" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($refBody))
Write-Host "  -> v$targetVer 커밋 완료 ($($newCommit.sha.Substring(0, 7)))" -ForegroundColor Green

Write-Host "`n[4/5] GitHub Actions macOS 클라우드에서 $ipaFileName 빌드 대기 중 (약 2~3분 소요)..." -ForegroundColor Cyan
Write-Host "  실시간 웹 확인: https://github.com/$owner/$repoName/actions" -ForegroundColor DarkGray

$run = $null
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Seconds 6
    $runsResp = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName/actions/runs?head_sha=$($newCommit.sha)" -Headers $headers
    if ($runsResp.total_count -gt 0) {
        $run = $runsResp.workflow_runs[0]
        Write-Host ("  상태: {0} {1}" -f $run.status, $run.conclusion)
        if ($run.status -eq "completed") {
            break
        }
    } else {
        Write-Host "  워크플로우 시작 대기 중..."
    }
}

if (-not $run -or $run.status -ne "completed") {
    Write-Host "빌드가 아직 진행 중입니다. 완료 후 아래 버전별 Releases 페이지에서 다운로드하세요:" -ForegroundColor Yellow
    Write-Host "https://github.com/$owner/$repoName/releases/tag/v$targetVer" -ForegroundColor Cyan
    exit 0
}

if ($run.conclusion -ne "success") {
    Write-Host "빌드가 실패했습니다 ($($run.conclusion)). 아래 로그를 확인해 주세요:" -ForegroundColor Red
    Write-Host $run.html_url -ForegroundColor Yellow
    exit 1
}

Write-Host "`n[5/5] 빌드 성공! releases\v$targetVer\$ipaFileName 저장 중..." -ForegroundColor Green

# Backup existing IPA of same version if present instead of overwriting
if (Test-Path $destIpa) {
    $backupDir = Join-Path $releaseDir "backups"
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
    $stamp = Get-Date -Format "yyyyMMdd_HHmmss"
    $bakIpa = Join-Path $backupDir "WinPadLink_v${targetVer}_$stamp.ipa"
    Move-Item -Path $destIpa -Destination $bakIpa -Force
    Write-Host "  기존 동일 버전 IPA 백업됨: $bakIpa" -ForegroundColor DarkGray
}

$downloaded = $false
try {
    Start-Sleep -Seconds 2
    $release = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName/releases/tags/v$targetVer" -Headers $headers
    $ipaAsset = $release.assets | Where-Object { $_.name -eq $ipaFileName } | Select-Object -First 1
    if ($ipaAsset) {
        Invoke-WebRequest -Uri $ipaAsset.browser_download_url -OutFile $destIpa -UseBasicParsing
        $downloaded = $true
    }
} catch { }

if (-not $downloaded) {
    $arts = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName/actions/runs/$($run.id)/artifacts" -Headers $headers
    $art = $arts.artifacts | Where-Object { $_.name -eq "WinPadLink-IPA-v$targetVer" } | Select-Object -First 1
    if ($art) {
        $tmpZip = Join-Path $releaseDir "artifact_tmp.zip"
        Invoke-WebRequest -Uri $art.archive_download_url -Headers $headers -OutFile $tmpZip -UseBasicParsing
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($tmpZip, $releaseDir)
        Remove-Item $tmpZip -Force -ErrorAction SilentlyContinue
        $downloaded = Test-Path $destIpa
    }
}

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
if ($downloaded -and (Test-Path $destIpa)) {
    Write-Host "  완료! 버전별 분리 저장 완료:" -ForegroundColor Green
    Write-Host "  -> 로컬 IPA 파일: $destIpa" -ForegroundColor White
}
Write-Host "  -> 아이폰/아이패드 v$targetVer 다운로드 링크:" -ForegroundColor Green
Write-Host "     https://github.com/$owner/$repoName/releases/tag/v$targetVer" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Green
Read-Host "`n종료하려면 Enter를 누르세요"
