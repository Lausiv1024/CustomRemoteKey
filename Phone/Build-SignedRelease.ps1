<#
.SYNOPSIS
    スマホアプリ (Android) の署名付き Release APK を作る。

.DESCRIPTION
    キーストアのパスワードはこのスクリプトの中で伏せ字で入力させ、ビルドの間だけ
    このプロセスの環境変数 CRK_KEYSTORE_PASS に置く。終わったら (失敗しても) 必ず消す。
    ファイルやユーザー/マシンの環境変数には書かない。

    MSBuild のノードやビルドサーバは使い回さない。使い回すと、パスワード入りの環境を
    受け継いだプロセスがビルドの後も残るため。

    ビルドの後、出来た APK がキーストアと同じ証明書で署名されているかを確かめる。
    デバッグ鍵で署名されていたら失敗にする。
#>
[CmdletBinding()]
param(
    [string]$KeyStore = (Join-Path $env:USERPROFILE '.android-keys\customremotekey.keystore'),
    [string]$Alias = 'customremotekey'
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Phone.csproj'
$publishDir = Join-Path $PSScriptRoot 'bin\Release\net10.0-android\publish'

# 行の並びから最初に当たったグループ 1 を返す。当たらなければ $null。
function Get-FirstMatch($lines, [string]$pattern) {
    $hit = $lines | ForEach-Object { "$_" } | Select-String -Pattern $pattern | Select-Object -First 1
    if ($hit) { $hit.Matches[0].Groups[1].Value } else { $null }
}

if (-not (Test-Path $KeyStore)) { throw "キーストアが見つかりません: $KeyStore" }

$keytool = (Get-Command keytool -ErrorAction SilentlyContinue).Source
if (-not $keytool) { throw 'keytool が見つかりません (JDK の bin を PATH に入れてください)。' }

$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk", "${env:ProgramFiles(x86)}\Android\android-sdk") |
    Where-Object { $_ -and (Test-Path (Join-Path $_ 'build-tools')) } | Select-Object -First 1
$apksigner = Get-ChildItem (Join-Path $sdk 'build-tools') -Recurse -Filter apksigner.bat -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $apksigner) { throw 'apksigner が見つかりません (Android SDK の build-tools を入れてください)。' }

$secure = Read-Host -AsSecureString "キーストアのパスワード ($Alias)"
try {
    $env:CRK_KEYSTORE_PASS = [System.Net.NetworkCredential]::new('', $secure).Password

    # 1. パスワードが合っているか、署名に使う証明書を先に確かめる
    #    出力の照合が文字化けで外れないよう、keytool は英語で出させる
    $listing = & $keytool '-J-Duser.language=en' -list -v -keystore $KeyStore -alias $Alias -storepass:env CRK_KEYSTORE_PASS 2>&1
    if ($LASTEXITCODE -ne 0) { throw "キーストアを開けませんでした (パスワード違い?):`n$($listing | Out-String)" }
    $keyFingerprint = (Get-FirstMatch $listing 'SHA256:\s*([0-9A-F:]+)') -replace ':', ''
    $owner = Get-FirstMatch $listing '^Owner:\s*(.+)$'
    if (-not $keyFingerprint) { throw "キーストアの証明書の指紋を読み取れませんでした:`n$($listing | Out-String)" }
    Write-Host "署名に使う証明書: $owner"
    Write-Host "  SHA-256: $($keyFingerprint.ToLower())"

    # 2. ビルド (ノードもビルドサーバも使い回さない)
    & dotnet publish $project -f net10.0-android -c Release -nodeReuse:false --disable-build-servers
    if ($LASTEXITCODE -ne 0) { throw 'ビルドに失敗しました。' }
}
finally {
    Remove-Item Env:CRK_KEYSTORE_PASS -ErrorAction SilentlyContinue
    $secure.Dispose()
}

# 3. 出来た APK の署名を確かめる (パスワードは要らない)
$apk = Get-ChildItem $publishDir -Filter '*-Signed.apk' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $apk) { throw "署名済み APK が見つかりません: $publishDir" }

$certs = & $apksigner.FullName verify --print-certs $apk.FullName 2>&1
if ($LASTEXITCODE -ne 0) { throw "APK の署名を検証できませんでした:`n$($certs | Out-String)" }
$apkFingerprint = Get-FirstMatch $certs 'certificate SHA-256 digest:\s*([0-9a-f]+)'
$apkOwner = Get-FirstMatch $certs 'certificate DN:\s*(.+)$'

if ($apkOwner -match 'Android Debug') { throw "デバッグ鍵で署名されています ($apkOwner)。署名設定が効いていません。" }
if ($apkFingerprint -ne $keyFingerprint.ToLower()) {
    throw "APK の証明書がキーストアと一致しません。APK: $apkFingerprint / キーストア: $($keyFingerprint.ToLower())"
}

Write-Host ''
Write-Host "署名付き APK を作りました: $($apk.FullName)" -ForegroundColor Green
Write-Host "  証明書: $apkOwner"
Write-Host "  SHA-256: $apkFingerprint"
