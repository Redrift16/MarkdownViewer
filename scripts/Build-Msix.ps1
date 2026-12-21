#Requires -Version 7.0
[CmdletBinding()]
param(
    [ValidatePattern('^[0-9a-fA-F]{40}$')][string]$CertificateThumbprint = '2AD9DD0F222A2D85BDC5275CDDE74B15FA10450F',
    [Parameter(Mandatory)][version]$Version
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).ProviderPath
$output = Join-Path $root 'output'
$obj = Join-Path $root 'obj'
$tag = "v$Version"
$filename = "MarkdownViewer-$Version-x64.msix"
if ($Version.Revision -lt 0) { throw '패키지 버전은 네 부분으로 지정하세요.' }

function Get-ReleaseCommit {
    $commit = git rev-parse --verify HEAD
    if ($LASTEXITCODE) { throw '설치본을 만들 로컬 커밋이 필요합니다.' }
    # Match the desktop project's design\*.css input without including nested design studies.
    $changes = git status --porcelain=v1 --untracked-files=all -- src scripts packaging ':(glob)design/*.css' `
        package.json package-lock.json 'Directory.Build.*' Directory.Packages.props global.json
    if ($LASTEXITCODE) { throw '빌드 입력의 Git 상태를 확인하지 못했습니다.' }
    if ($changes) { throw "설치본에 필요한 변경을 먼저 커밋하세요.`n$($changes -join "`n")" }
    return $commit
}

function Assert-NewVersion {
    $tags = git tag --list 'v*'
    if ($LASTEXITCODE) { throw '로컬 버전 태그를 확인하지 못했습니다.' }
    foreach ($name in $tags) {
        if ($name -match '^v(\d+\.\d+\.\d+\.\d+)$' -and [version]$Matches[1] -ge $Version) {
            throw "기존 태그 ${name}보다 높은 버전을 지정하세요."
        }
    }
    $packages = Join-Path $output 'msix'
    if (Test-Path -LiteralPath $packages) {
        foreach ($file in Get-ChildItem -LiteralPath $packages -File -Force) {
            if ($file.Name -match '^MarkdownViewer-(\d+\.\d+\.\d+\.\d+)-x64\.msix$' -and [version]$Matches[1] -ge $Version) {
                throw "기존 설치 파일 $($file.Name)보다 높은 버전을 지정하세요."
            }
        }
    }
}

# output 전체가 교체 대상입니다. 연결된 다른 폴더를 따라가거나 삭제하지 않습니다.
function Assert-LocalDirectory([string]$Path, [switch]$Recurse) {
    if (!(Test-Path -LiteralPath $Path)) { return }
    $dir = Get-Item -LiteralPath $Path -Force
    if (!$dir.PSIsContainer -or !$dir.FullName.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase) -or
        ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($Recurse -and (Get-ChildItem -LiteralPath $Path -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1))) {
        throw "프로젝트 내부의 일반 디렉터리만 사용할 수 있습니다. $Path"
    }
}

# 탐색기 창, 작업 폴더, 백신 검사처럼 하위 항목을 연 프로세스가 있으면 Windows가 디렉터리 이동을 거부합니다.
# 그때는 파일을 하나씩 옮기고, 실패하면 옮긴 파일을 되돌립니다. 열려 있는 빈 폴더는 그대로 둡니다.
function Move-Tree([string]$Source, [string]$Destination) {
    if (!(Test-Path -LiteralPath $Destination)) {
        try { [IO.Directory]::Move($Source, $Destination); return }
        catch [IO.IOException], [UnauthorizedAccessException] {
            Write-Warning "디렉터리 이동이 거부되어 파일 단위로 옮깁니다. $Source ($($_.Exception.Message))"
        }
    }
    Assert-LocalDirectory $Source -Recurse
    [IO.Directory]::CreateDirectory($Destination) | Out-Null
    Assert-LocalDirectory $Destination -Recurse
    $Source = (Get-Item -LiteralPath $Source -Force).FullName
    $Destination = (Get-Item -LiteralPath $Destination -Force).FullName
    $folders = @(Get-ChildItem -LiteralPath $Source -Recurse -Directory -Force)
    $moved = [Collections.Generic.List[string[]]]::new()
    try {
        foreach ($folder in $folders) {
            [IO.Directory]::CreateDirectory((Join-Path $Destination ([IO.Path]::GetRelativePath($Source, $folder.FullName)))) | Out-Null
        }
        foreach ($file in @(Get-ChildItem -LiteralPath $Source -Recurse -File -Force)) {
            $target = [IO.Path]::GetFullPath((Join-Path $Destination ([IO.Path]::GetRelativePath($Source, $file.FullName))))
            if (!$target.StartsWith("$Destination\", [StringComparison]::OrdinalIgnoreCase)) { throw "예상하지 못한 이동 위치 $target" }
            [IO.File]::Move($file.FullName, $target)
            $moved.Add(@($file.FullName, $target))
        }
    }
    catch {
        for ($i = $moved.Count - 1; $i -ge 0; $i--) { [IO.File]::Move($moved[$i][1], $moved[$i][0]) }
        throw
    }
    foreach ($folder in $folders | Sort-Object { $_.FullName.Length } -Descending) {
        try { [IO.Directory]::Delete($folder.FullName) }
        catch { Write-Warning "사용 중인 빈 폴더를 남겨 둡니다. $($folder.FullName)" }
    }
    try { [IO.Directory]::Delete($Source) } catch { }
}

function New-SignedPackage([string]$stage, [string]$msix) {
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
    if (!$cert.HasPrivateKey -or $cert.NotBefore -gt (Get-Date) -or $cert.NotAfter -le (Get-Date) -or
        '1.3.6.1.5.5.7.3.3' -notin $cert.EnhancedKeyUsageList.ObjectId) {
        throw '현재 사용자 저장소의 유효한 코드 서명 인증서와 개인 키가 필요합니다.'
    }
    $kits = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin'
    $sdk = Get-ChildItem -LiteralPath $kits -Directory |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and
            (Test-Path "$($_.FullName)\x64\makeappx.exe") -and (Test-Path "$($_.FullName)\x64\signtool.exe") } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$sdk) { throw 'Windows SDK x64 MakeAppx 및 SignTool을 찾을 수 없습니다.' }

    $project = 'src\MarkdownViewer.Desktop'
    if (!(Test-Path 'node_modules\esbuild')) { throw '먼저 프로젝트 루트에서 npm ci를 실행하세요.' }
    dotnet publish "$project\MarkdownViewer.Desktop.csproj" -c Release -p:Platform=x64 -r win-x64 `
        --self-contained true -o $stage -p:DebugType=None -p:DebugSymbols=false -p:PublishTrimmed=false `
        --disable-build-servers -m:1 -v:minimal
    if ($LASTEXITCODE) { throw 'Release 빌드에 실패했습니다.' }

    # The WinUI compiler emits the XBF files and merged PRI in the build directory.
    $bin = "$project\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64"
    Copy-Item -Path "$bin\*.xbf" -Destination $stage
    Copy-Item -LiteralPath "$bin\MarkdownViewer.pri" -Destination "$stage\resources.pri"
    foreach ($asset in 'MarkdownViewer.exe','App.xbf','MainWindow.xbf','DocumentView.xbf','resources.pri','coreclr.dll',
        'Microsoft.ui.xaml.dll','Reader\index.html','Assets\MarkdownViewer.ico','Assets\Square44x44Logo.png',
        'Assets\Square150x150Logo.png','Assets\MarkdownDocument.ico','Assets\MarkdownDocument.png',
        'Assets\Square44x44Logo.targetsize-24_altform-unplated.png',
        'Assets\Square44x44Logo.targetsize-24_altform-lightunplated.png') {
        if (!(Test-Path -LiteralPath "$stage\$asset" -PathType Leaf)) { throw "패키지 파일 누락 $asset" }
    }
    if ((Get-ChildItem -LiteralPath $stage -Recurse -File | Where-Object Extension -in '.md','.pfx','.pdb','.key') -or
        (Select-String -LiteralPath "$stage\Reader\index.html" -SimpleMatch 'id="document"' -Quiet)) {
        throw '개인용 파일이나 비교 문서를 배포 폴더에서 발견했습니다.'
    }

    [xml]$manifest = Get-Content -LiteralPath 'packaging\AppxManifest.xml' -Raw
    $manifest.Package.Identity.Publisher = $cert.Subject
    $manifest.Package.Identity.Version = $Version.ToString()
    $manifest.Package.Properties.PublisherDisplayName = $cert.GetNameInfo('SimpleName', $false)
    $manifest.Save("$stage\AppxManifest.xml")

    & "$($sdk.FullName)\x64\makeappx.exe" pack /d $stage /p $msix /o
    if ($LASTEXITCODE) { throw 'MSIX 만들기에 실패했습니다.' }
    & "$($sdk.FullName)\x64\signtool.exe" sign /fd SHA256 /sha1 $cert.Thumbprint /s My $msix
    if ($LASTEXITCODE) { throw 'MSIX 서명에 실패했습니다.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $msix
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $cert.Thumbprint) {
        throw "MSIX 서명 또는 서명자 확인에 실패했습니다. $($signature.StatusMessage)"
    }
}

$buildLock = $null
Push-Location -LiteralPath $root
try {
    $repo = git rev-parse --show-toplevel
    if ($LASTEXITCODE -or [IO.Path]::GetFullPath($repo) -ne $root) { throw 'MarkdownViewer 저장소 루트를 확인하세요.' }
    Assert-LocalDirectory $obj
    [IO.Directory]::CreateDirectory($obj) | Out-Null
    # 같은 작업 폴더에서 두 빌드가 동시에 output을 교체하지 않도록 합니다.
    try {
        $buildLock = [IO.FileStream]::new((Join-Path $obj 'msix.lock'), [IO.FileMode]::CreateNew,
            [IO.FileAccess]::Write, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
    }
    catch [IO.IOException] { throw "MSIX 빌드 잠금을 얻지 못했습니다. $($_.Exception.Message)" }
    $commit = Get-ReleaseCommit
    Assert-LocalDirectory $output -Recurse
    Assert-NewVersion
    $work = (New-Item -ItemType Directory -Path (Join-Path $obj "msix-$([guid]::NewGuid().ToString('N'))")).FullName
    $ready = Join-Path $work 'ready'
    $previous = Join-Path $work 'previous'
    $published = $tagged = $false
    try {
        $stage = (New-Item -ItemType Directory -Path (Join-Path $work 'stage')).FullName
        $destination = (New-Item -ItemType Directory -Path (Join-Path $ready 'msix')).FullName
        $candidate = Join-Path $destination $filename
        New-SignedPackage $stage $candidate
        $hash = (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash
        if ((Get-ReleaseCommit) -ne $commit) { throw '빌드 중 HEAD가 바뀌었습니다.' }
        Assert-LocalDirectory $output -Recurse
        Assert-LocalDirectory $work -Recurse
        Assert-NewVersion

        # 태그 생성에 실패해도 이전 설치 파일과 검증 자료를 함께 되돌릴 수 있도록 보관합니다.
        if (Test-Path -LiteralPath $output) { Move-Tree $output $previous }
        try {
            Move-Tree $ready $output
            $published = $true
            $tagMessage = git tag -a $tag $commit -m "MarkdownViewer $Version x64 설치본" -m "SHA-256 $hash" 2>&1
            if ($LASTEXITCODE) { throw "로컬 태그 $tag 생성에 실패했습니다. $tagMessage" }
            $tagged = $true
        }
        catch {
            if ($published) { Move-Tree $output $ready }
            if (Test-Path -LiteralPath $previous) { Move-Tree $previous $output }
            throw
        }
    }
    finally {
        if (!$tagged -and (Test-Path -LiteralPath $previous)) {
            Write-Warning "이전 output 자동 복구에 실패했습니다. 원본 보관 위치 $previous"
        }
        else {
            try {
                Assert-LocalDirectory $obj
                Assert-LocalDirectory $work -Recurse
                Remove-Item -LiteralPath $work -Recurse -Force
            }
            catch { Write-Warning "임시 폴더를 정리하지 못했습니다. $work ($($_.Exception.Message))" }
        }
    }
    [pscustomobject]@{ File = Join-Path $output "msix\$filename"; Tag = $tag; Commit = $commit; SHA256 = $hash }
}
finally {
    if ($buildLock) { $buildLock.Dispose() }
    Pop-Location
}
