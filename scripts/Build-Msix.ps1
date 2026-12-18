#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$CertificateThumbprint,
    [version]$Version = '1.0.1.0'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
if (!$cert.HasPrivateKey -or $cert.NotBefore -gt (Get-Date) -or $cert.NotAfter -le (Get-Date) -or
    '1.3.6.1.5.5.7.3.3' -notin $cert.EnhancedKeyUsageList.ObjectId) {
    throw '현재 사용자 저장소의 유효한 코드 서명 인증서와 개인 키가 필요합니다.'
}
if ($Version.Revision -lt 0) { throw '패키지 버전은 네 부분으로 지정하세요.' }
$kits = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin'
$sdk = Get-ChildItem -LiteralPath $kits -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and
        (Test-Path "$($_.FullName)\x64\makeappx.exe") -and (Test-Path "$($_.FullName)\x64\signtool.exe") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk) { throw 'Windows SDK x64 MakeAppx 및 SignTool을 찾을 수 없습니다.' }

Push-Location $root
try {
    $project = 'src\MarkdownViewer.Desktop'
    $out = (New-Item -ItemType Directory -Force -Path 'output\msix').FullName
    $stage = (New-Item -ItemType Directory -Path (Join-Path $out ([guid]::NewGuid().ToString('N')))).FullName
    $msix = Join-Path $out "MarkdownViewer-$Version-x64.msix"
    if (!(Test-Path 'node_modules\esbuild')) { throw '먼저 프로젝트 루트에서 npm ci를 실행하세요.' }
    dotnet publish "$project\MarkdownViewer.Desktop.csproj" -c Release -p:Platform=x64 -r win-x64 `
        --self-contained true -o $stage -p:DebugType=None -p:DebugSymbols=false -p:PublishTrimmed=false `
        --disable-build-servers -m:1 -v:minimal
    if ($LASTEXITCODE) { throw 'Release 빌드에 실패했습니다.' }

    # The WinUI compiler emits the XBF files and merged PRI in the build directory.
    $bin = "$project\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64"
    Copy-Item -Path "$bin\*.xbf" -Destination $stage
    Copy-Item -LiteralPath "$bin\MarkdownViewer.pri" -Destination "$stage\resources.pri"
    foreach ($asset in 'MarkdownViewer.exe','App.xbf','MainWindow.xbf','resources.pri','coreclr.dll',
        'Microsoft.ui.xaml.dll','Reader\index.html','Assets\MarkdownViewer.ico','Assets\Square44x44Logo.png',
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
    if ($signature.SignerCertificate.Thumbprint -ne $cert.Thumbprint) { throw '서명자가 일치하지 않습니다.' }
    $signature | Select-Object Status, StatusMessage
    Get-FileHash -LiteralPath $msix -Algorithm SHA256
}
finally { Pop-Location }
