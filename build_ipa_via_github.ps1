# WinPadLink - Git 설치 없이 GitHub Actions(macOS)로 SideStore용 .ipa 자동 빌드 & 다운로드 스크립트
$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "  WinPadLink iOS (.ipa) 클라우드 자동 빌드 도구 (Mac/Git 불필요)" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host ""
Write-Host "이 스크립트는 무료 GitHub 계정의 GitHub Actions(macOS)를 이용해"
Write-Host "WinPadLink iOS 앱을 컴파일하고 SideStore용 WinPadLink.ipa 파일을"
Write-Host "이 폴더로 자동 다운로드합니다."
Write-Host ""
Write-Host "[준비물] GitHub Personal Access Token (Classic) — 'repo' 와 'workflow' 권한 체크" -ForegroundColor Yellow

$openTokenPage = Read-Host "브라우저에서 GitHub 토큰 발급 페이지를 바로 여시겠습니까? (Y/n)"
if ($openTokenPage -eq "" -or $openTokenPage -match "^[Yy]") {
    Start-Process "https://github.com/settings/tokens/new?scopes=repo,workflow&description=WinPadLink-IPA-Builder"
    Write-Host "브라우저에서 로그인 후 하단 [Generate token]을 눌러 생성된 ghp_... 토큰을 복사해 오세요." -ForegroundColor Green
    Write-Host ""
}

$token = (Read-Host "복사한 GitHub 토큰(ghp_...)을 붙여넣고 Enter를 누르세요").Trim()
if ([string]::IsNullOrWhiteSpace($token)) {
    Write-Host "토큰이 입력되지 않아 종료합니다." -ForegroundColor Red
    exit 1
}

$headers = @{
    "Authorization" = "Bearer $token"
    "Accept"        = "application/vnd.github+json"
    "User-Agent"    = "WinPadLink-Builder"
    "X-GitHub-Api-Version" = "2022-11-28"
}

Write-Host "`n[1/5] GitHub 계정 확인 중..." -ForegroundColor Cyan
$user = Invoke-RestMethod -Method Get -Uri "https://api.github.com/user" -Headers $headers
$owner = $user.login
Write-Host "  -> 로그인 확인됨: $owner" -ForegroundColor Green

$repoName = "WinPadLink"
Write-Host "`n[2/5] GitHub 저장소($owner/$repoName) 준비 중..." -ForegroundColor Cyan
$repo = $null
try {
    $repo = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName" -Headers $headers
    Write-Host "  -> 기존 저장소를 사용합니다: $($repo.html_url)" -ForegroundColor Green
} catch {
    $createBody = @{
        name        = $repoName
        description = "Windows to iPhone/iPad Dual Monitor, Mouse/Keyboard & Clipboard Link"
        private     = $false
        auto_init   = $true
    } | ConvertTo-Json
    $repo = Invoke-RestMethod -Method Post -Uri "https://api.github.com/user/repos" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($createBody))
    Write-Host "  -> 새 Public 저장소 생성 완료 (무료 macOS 빌드 사용): $($repo.html_url)" -ForegroundColor Green
    Start-Sleep -Seconds 3
}

$branch = if ($repo.default_branch) { $repo.default_branch } else { "main" }
$refInfo = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName/git/ref/heads/$branch" -Headers $headers
$parentSha = $refInfo.object.sha

Write-Host "`n[3/5] iOS 및 Windows 프로젝트 소스 업로드 중..." -ForegroundColor Cyan
$rootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$allFiles = Get-ChildItem -Path $rootDir -Recurse -File | Where-Object {
    $rel = $_.FullName.Substring($rootDir.Length + 1).Replace("\", "/")
    (-not $rel.EndsWith(".exe")) -and
    (-not $rel.EndsWith(".ipa")) -and
    (-not $rel.EndsWith(".zip")) -and
    (-not $rel.StartsWith(".git/"))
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
    message = "Build WinPadLink iOS IPA for SideStore"
    tree    = $newTree.sha
    parents = @($parentSha)
} | ConvertTo-Json -Compress
$newCommit = Invoke-RestMethod -Method Post -Uri "https://api.github.com/repos/$owner/$repoName/git/commits" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($commitBody))

$refBody = @{ sha = $newCommit.sha; force = $true } | ConvertTo-Json -Compress
$null = Invoke-RestMethod -Method Patch -Uri "https://api.github.com/repos/$owner/$repoName/git/refs/heads/$branch" -Headers $headers -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($refBody))
Write-Host "  -> 커밋 완료 ($($newCommit.sha.Substring(0, 7)))" -ForegroundColor Green

Write-Host "`n[4/5] GitHub Actions macOS 클라우드에서 WinPadLink.ipa 빌드 대기 중 (약 2~3분 소요)..." -ForegroundColor Cyan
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
    Write-Host "빌드가 아직 진행 중입니다. 아래 링크에서 완료 후 WinPadLink.ipa를 다운로드하세요:" -ForegroundColor Yellow
    Write-Host "https://github.com/$owner/$repoName/releases" -ForegroundColor Cyan
    exit 0
}

if ($run.conclusion -ne "success") {
    Write-Host "빌드가 실패했습니다 ($($run.conclusion)). 아래 로그를 확인해 주세요:" -ForegroundColor Red
    Write-Host $run.html_url -ForegroundColor Yellow
    exit 1
}

Write-Host "`n[5/5] 빌드 성공! WinPadLink.ipa 다운로드 중..." -ForegroundColor Green
$destIpa = Join-Path $rootDir "WinPadLink.ipa"
$downloaded = $false

try {
    Start-Sleep -Seconds 2
    $release = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName/releases/tags/latest" -Headers $headers
    $ipaAsset = $release.assets | Where-Object { $_.name -eq "WinPadLink.ipa" } | Select-Object -First 1
    if ($ipaAsset) {
        Invoke-WebRequest -Uri $ipaAsset.browser_download_url -OutFile $destIpa -UseBasicParsing
        $downloaded = $true
    }
} catch { }

if (-not $downloaded) {
    $arts = Invoke-RestMethod -Method Get -Uri "https://api.github.com/repos/$owner/$repoName/actions/runs/$($run.id)/artifacts" -Headers $headers
    $art = $arts.artifacts | Where-Object { $_.name -eq "WinPadLink-IPA" } | Select-Object -First 1
    if ($art) {
        $tmpZip = Join-Path $rootDir "WinPadLink-IPA.zip"
        Invoke-WebRequest -Uri $art.archive_download_url -Headers $headers -OutFile $tmpZip -UseBasicParsing
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        if (Test-Path $destIpa) { Remove-Item $destIpa -Force }
        [System.IO.Compression.ZipFile]::ExtractToDirectory($tmpZip, $rootDir)
        Remove-Item $tmpZip -Force -ErrorAction SilentlyContinue
        $downloaded = Test-Path $destIpa
    }
}

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
if ($downloaded -and (Test-Path $destIpa)) {
    Write-Host "  완료! WinPadLink.ipa 생성 완료:" -ForegroundColor Green
    Write-Host "  -> 로컬 파일: $destIpa" -ForegroundColor White
}
Write-Host "  -> 아이폰/아이패드에서 바로 다운로드 주소:" -ForegroundColor Green
Write-Host "     https://github.com/$owner/$repoName/releases/latest" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Green
Read-Host "`n종료하려면 Enter를 누르세요"
