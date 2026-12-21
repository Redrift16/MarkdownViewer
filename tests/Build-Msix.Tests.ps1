#Requires -Version 7.0
# 실제 Windows SDK와 현재 사용자의 서명 인증서로 격리된 로컬 저장소에서만 빌드합니다.
param([Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$CertificateThumbprint)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$obj = Join-Path $root 'obj'
if ($env:GIT_DIR -or $env:GIT_WORK_TREE -or $env:GIT_INDEX_FILE) { throw 'Git 경로 설정을 확인하세요.' }
if ((Test-Path -LiteralPath $obj) -and (Get-Item -LiteralPath $obj -Force).LinkType) { throw 'obj 연결 경로를 사용할 수 없습니다.' }
$sandbox = (New-Item -ItemType Directory -Path (Join-Path $obj "test-msix-$([guid]::NewGuid().ToString('N'))")).FullName
$modules = Join-Path $sandbox 'node_modules'

function Invoke-TestGit {
    $result = git -C $sandbox @args
    if ($LASTEXITCODE) { throw "테스트 저장소 Git 명령 실패 $args" }
    return $result
}

# 다른 프로세스의 작업 폴더가 output 안에 있으면 Windows가 output 디렉터리 이동을 거부합니다.
function Start-OutputHolder {
    Start-Process pwsh -ArgumentList '-NoProfile', '-Command', 'Start-Sleep 900' -WorkingDirectory "$sandbox\output\msix" `
        -WindowStyle Hidden -PassThru
}

function Assert-BuildFailure([string]$Version, [string]$Expected) {
    try {
        & "$sandbox\scripts\Build-Msix.ps1" -Version $Version -CertificateThumbprint $CertificateThumbprint -WarningAction SilentlyContinue | Out-Null
    }
    catch {
        if ($_.Exception.Message -notlike "*$Expected*") { throw }
        if ((Get-Content -LiteralPath $old -Raw).Trim() -ne 'original' -or
            !(Test-Path -LiteralPath "$sandbox\output\playwright\test.png") -or
            (Invoke-TestGit tag --list "v$Version") -or
            (Get-ChildItem -LiteralPath "$sandbox\obj" -Filter 'msix-*' -ErrorAction SilentlyContinue)) {
            throw "실패 후 설치 파일, 검증 자료, 태그 또는 임시 폴더 상태 오류 $Version"
        }
        Write-Host "통과  $Expected"
        return
    }
    throw "빌드 실패 예상 $Expected"
}

try {
    $files = git -C $root -c core.quotepath=false ls-files -- .gitignore src packaging scripts ':(glob)design/*.css' package.json package-lock.json
    if ($LASTEXITCODE) { throw '빌드 입력 조회 실패' }
    foreach ($file in $files) {
        $path = Join-Path $sandbox $file
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        Copy-Item -LiteralPath (Join-Path $root $file) -Destination $path
    }
    Invoke-TestGit init -q
    if ([IO.Path]::GetFullPath((Invoke-TestGit rev-parse --show-toplevel)) -ne $sandbox) { throw '테스트 저장소 경로 오류' }
    Invoke-TestGit config --local user.name MarkdownViewerTest
    Invoke-TestGit config --local user.email 'test@example.invalid'
    Invoke-TestGit config --local tag.gpgSign false
    Invoke-TestGit -c core.autocrlf=false add -- .gitignore src scripts packaging design package.json package-lock.json
    Invoke-TestGit -c commit.gpgSign=false commit -qm '설치본 테스트용 소스 준비'
    $commit = Invoke-TestGit rev-parse HEAD
    New-Item -ItemType Junction -Path $modules -Target (Join-Path $root 'node_modules') | Out-Null
    New-Item -ItemType Directory -Path "$sandbox\output\msix","$sandbox\output\playwright" | Out-Null
    $old = "$sandbox\output\msix\MarkdownViewer-1.0.9.0-x64.msix"
    Set-Content -LiteralPath $old -Value 'original'
    Set-Content -LiteralPath "$sandbox\output\playwright\test.png" -Value 'capture'
    Set-Content -LiteralPath "$sandbox\output\probe.mjs" -Value 'check'

    Assert-BuildFailure '1.0.8.0' '기존 설치 파일'
    $lock = [IO.File]::Open("$sandbox\obj\msix.lock", 'CreateNew', 'Write', 'None')
    try { Assert-BuildFailure '1.0.10.0' '빌드 잠금' }
    finally {
        $lock.Dispose()
        Remove-Item -LiteralPath "$sandbox\obj\msix.lock"
    }
    $link = "$sandbox\output\playwright\linked"
    New-Item -ItemType Junction -Path $link -Target "$sandbox\src" | Out-Null
    try { Assert-BuildFailure '1.0.10.0' '일반 디렉터리' }
    finally { Remove-Item -LiteralPath $link -Force }
    $untracked = "$sandbox\src\Untracked.cs"
    Set-Content -LiteralPath $untracked -Value '// test'
    Assert-BuildFailure '1.0.10.0' '먼저 커밋'
    Remove-Item -LiteralPath $untracked
    $stylesheet = "$sandbox\design\Untracked.css"
    Set-Content -LiteralPath $stylesheet -Value '/* test */'
    Assert-BuildFailure '1.0.10.0' '먼저 커밋'
    # 앱에서 사용하지 않는 하위 폴더의 시안은 패키징을 막지 않습니다.
    New-Item -ItemType Directory -Path "$sandbox\design\icons" | Out-Null
    Move-Item -LiteralPath $stylesheet -Destination "$sandbox\design\icons\gallery.css"
    # Git이 태그를 쓰는 마지막 단계에서만 이름 충돌이 일어나도록 합니다.
    Invoke-TestGit tag 'v1.0.10.0/blocked'
    # output을 붙잡은 상태에서도 파일 단위로 옮긴 뒤 실패하면 이전 output을 되돌립니다.
    $holder = Start-OutputHolder
    try {
        Start-Sleep -Seconds 1
        Assert-BuildFailure '1.0.10.0' '태그 v1.0.10.0 생성에 실패'
    }
    finally { Stop-Process -Id $holder.Id -ErrorAction SilentlyContinue; $holder.WaitForExit() }

    $holder = Start-OutputHolder
    try {
        Start-Sleep -Seconds 1
        & "$sandbox\scripts\Build-Msix.ps1" -Version '1.0.11.0' -CertificateThumbprint $CertificateThumbprint `
            -WarningVariable fallback -WarningAction SilentlyContinue | Out-Null
    }
    finally { Stop-Process -Id $holder.Id -ErrorAction SilentlyContinue; $holder.WaitForExit() }
    if (!($fallback | Where-Object { "$_" -like '*파일 단위로 옮깁니다*' })) { throw 'output 이동 거부 상황을 재현하지 못했습니다.' }
    Write-Host '통과  output을 다른 프로세스가 사용 중일 때 파일 단위로 교체'
    $latest = "$sandbox\output\msix\MarkdownViewer-1.0.11.0-x64.msix"
    $entries = @(Get-ChildItem -LiteralPath "$sandbox\output" -Recurse -Force)
    if ($entries.Count -ne 2 -or $entries.FullName -notcontains $latest) { throw '최신 설치 파일 이외의 출력 발견' }
    $sig = Get-AuthenticodeSignature -LiteralPath $latest
    $hash = (Get-FileHash -LiteralPath $latest -Algorithm SHA256).Hash
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Thumbprint -ne $CertificateThumbprint -or
        (Invoke-TestGit rev-parse 'v1.0.11.0^{commit}') -ne $commit -or
        (Invoke-TestGit tag --list 'v1.0.11.0' '--format=%(contents)') -notcontains "SHA-256 $hash" -or
        (Get-ChildItem -LiteralPath "$sandbox\obj" -Force) -or !(Test-Path -LiteralPath "$modules\esbuild")) {
        throw '설치 파일 서명, 커밋, 해시 또는 정리 결과 오류'
    }
    Write-Host '통과  최신 설치 파일만 보존, 서명과 로컬 태그의 커밋 및 해시 일치'
    try {
        & "$sandbox\scripts\Build-Msix.ps1" -Version '1.0.11.0' -CertificateThumbprint $CertificateThumbprint | Out-Null
        throw '태그 중복 검사 누락'
    }
    catch {
        if ($_.Exception.Message -notlike '*기존 태그*' -or (Get-FileHash -LiteralPath $latest).Hash -ne $hash) { throw }
        Write-Host '통과  기존 태그와 설치 파일 보존'
    }
}
finally {
    if ((Resolve-Path -LiteralPath $sandbox).ProviderPath -ne $sandbox -or
        (Split-Path -Parent $sandbox) -ne $obj -or (Get-Item -LiteralPath $sandbox -Force).LinkType) {
        throw '테스트 폴더 경로 확인 실패'
    }
    if ((Get-Item -LiteralPath $modules -Force -ErrorAction SilentlyContinue).LinkType -eq 'Junction') {
        Remove-Item -LiteralPath $modules -Force
    }
    if (Get-ChildItem -LiteralPath $sandbox -Force -Recurse -Attributes ReparsePoint) { throw '테스트 폴더에 연결 경로 존재' }
    Remove-Item -LiteralPath $sandbox -Force -Recurse
}
