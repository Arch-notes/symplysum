# SymplySum の Microsoft Store 提出用パッケージ (.msixupload) を作るスクリプト。
#
# 処理の流れ:
#   1. アプリを Release ビルドする（既存 CI の build ジョブと同じ方法）
#   2. ステージングフォルダへ exe / Core.dll / LICENSE / マニフェスト / Assets を集める
#   3. Windows SDK の makeappx.exe で .msix を作る
#   4. マニフェストの Publisher と完全一致する自己署名証明書をその場で作成し、
#      signtool で署名する（Visual Studio の Store フローと同じ方式。
#      証明書は永続化せず、Store 側で再署名される）
#   5. .msix を zip に入れて .msixupload を作る
#
# 成果物と中間ファイルは packaging/out/ に出力される（.gitignore の out/ で除外済み）。
# 前提: .NET SDK (dotnet) と Windows SDK (makeappx.exe / signtool.exe) が使えること。

[CmdletBinding()]
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

$packagingDir = $PSScriptRoot
$repoRoot = Split-Path -Parent $packagingDir
$workDir = Join-Path $packagingDir 'out'
$buildDir = Join-Path $workDir 'build'
$stageDir = Join-Path $workDir 'staging'

# マニフェストからバージョンと Publisher を読む（成果物のファイル名と証明書の Subject に使う）
$manifestPath = Join-Path $packagingDir 'Package.appxmanifest'
[xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
$version = [string]$manifest.Package.Identity.Version
$publisher = [string]$manifest.Package.Identity.Publisher
Write-Host "Package version : $version"
Write-Host "Publisher       : $publisher"

# --- 1. アプリのビルド（既存 CI と同じコマンド） ---
New-Item -ItemType Directory -Force $buildDir | Out-Null
$csproj = Join-Path $repoRoot 'src\SymplySum\SymplySum.csproj'
& dotnet build $csproj -c $Configuration -p:DebugType=None -p:DebugSymbols=false -o $buildDir
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit $LASTEXITCODE)" }

# --- 2. ステージング ---
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force $stageDir | Out-Null
Copy-Item (Join-Path $buildDir 'SymplySum.exe') $stageDir
Copy-Item (Join-Path $buildDir 'SymplySum.Core.dll') $stageDir
Copy-Item (Join-Path $repoRoot 'LICENSE') $stageDir
# makeappx がパッケージのマニフェストとして探す名前 (AppxManifest.xml) で配置する
Copy-Item $manifestPath (Join-Path $stageDir 'AppxManifest.xml')
Copy-Item (Join-Path $packagingDir 'Assets') (Join-Path $stageDir 'Assets') -Recurse

# --- Windows SDK ツール (makeappx / signtool) の探索 ---
function Find-SdkTool {
    param([Parameter(Mandatory)][string]$Name)
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kitsBin = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path $kitsBin) {
        $found = Get-ChildItem -Path $kitsBin -Directory |
            ForEach-Object { Join-Path $_.FullName "x64\$Name" } |
            Where-Object { Test-Path $_ } |
            Sort-Object -Descending |
            Select-Object -First 1
        if ($found) { return $found }
    }
    throw "$Name was not found. Windows SDK is required."
}
$makeappx = Find-SdkTool 'makeappx.exe'
$signtool = Find-SdkTool 'signtool.exe'
Write-Host "makeappx: $makeappx"
Write-Host "signtool: $signtool"

# --- 3. makeappx pack ---
$msixPath = Join-Path $workDir "SymplySum_$version.msix"
& $makeappx pack /d $stageDir /p $msixPath /o
if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed (exit $LASTEXITCODE)" }

# --- 4. 自己署名証明書で署名（Subject はマニフェストの Publisher と完全一致させる） ---
$cert = New-SelfSignedCertificate -Type Custom -Subject $publisher `
    -KeyUsage DigitalSignature -FriendlyName 'SymplySum MSIX (temporary, CI)' `
    -CertStoreLocation 'Cert:\CurrentUser\My' `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
try {
    & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint $msixPath
    if ($LASTEXITCODE -ne 0) { throw "signtool sign failed (exit $LASTEXITCODE)" }
} finally {
    # 証明書はその場限り。署名が終わったらストアから消す（永続化しない）
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -Force -ErrorAction SilentlyContinue
}

# --- 5. .msixupload (中身は .msix 1つの zip) ---
$uploadPath = Join-Path $workDir "SymplySum_$version.msixupload"
$zipPath = Join-Path $workDir "SymplySum_$version.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
if (Test-Path $uploadPath) { Remove-Item $uploadPath -Force }
Compress-Archive -LiteralPath $msixPath -DestinationPath $zipPath
Move-Item $zipPath $uploadPath

# --- 結果表示 ---
Write-Host ''
Write-Host "Created: $uploadPath"
Get-Item $msixPath, $uploadPath | ForEach-Object { Write-Host ("  {0} ({1:N0} bytes)" -f $_.Name, $_.Length) }
Write-Host ''
Write-Host 'MSIX contents:'
try { Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue } catch { }
$zipFile = [System.IO.Compression.ZipFile]::OpenRead($msixPath)
try {
    $zipFile.Entries | Sort-Object FullName | ForEach-Object { Write-Host "  $($_.FullName)" }
} finally {
    $zipFile.Dispose()
}
