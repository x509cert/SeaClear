<#
.SYNOPSIS
Builds and verifies a standalone ARM64 test APK in Mobile\Android\artifacts.
#>
[CmdletBinding()]
param(
    [string]$DotNet = 'dotnet',
    [string]$AndroidSdk = $env:ANDROID_HOME,
    [string]$JavaSdk = $env:JAVA_HOME,
    [ValidateRange(1,2100000000)][int]$VersionCode = 1,
    [switch]$TrustedSigner
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)." }
}
Push-Location $PSScriptRoot
try {
    if (!$AndroidSdk -or !$JavaSdk) { throw 'Set ANDROID_HOME and JAVA_HOME or pass -AndroidSdk and -JavaSdk.' }
    $package = 'org.seaclear.pocket.preview'
    $signing = @()
    if ($TrustedSigner) {
        foreach ($key in 'POCKET_KEYSTORE','POCKET_ALIAS','POCKET_KEY_PASSWORD','POCKET_STORE_PASSWORD') {
            if (![Environment]::GetEnvironmentVariable($key)) { throw "Missing $key for the test signing identity." }
        }
        $package = 'org.seaclear.pocket.test'
        $signing = @('-p:AndroidKeyStore=true', "-p:AndroidSigningKeyStore=$env:POCKET_KEYSTORE",
            "-p:AndroidSigningKeyAlias=$env:POCKET_ALIAS", '-p:AndroidSigningKeyPass=env:POCKET_KEY_PASSWORD',
            '-p:AndroidSigningStorePass=env:POCKET_STORE_PASSWORD')
    }
    $out = Join-Path $PSScriptRoot "artifacts/package/$package"
    $checks = Join-Path $PSScriptRoot 'artifacts/checks'
    $intermediate = Join-Path $PSScriptRoot "artifacts/build/$package"
    Invoke-Checked $DotNet @('run','--project','Tests/Pocket.Checks.csproj','-c','Release','--artifacts-path',$checks)
    $properties = @('-r','android-arm64','--artifacts-path',$intermediate,
        "-p:ApplicationId=$package","-p:ApplicationVersion=$VersionCode","-p:AndroidSdkDirectory=$AndroidSdk",
        "-p:JavaSdkDirectory=$JavaSdk")
    Invoke-Checked $DotNet (@('restore','App/SeaClear.Pocket.csproj','-p:Configuration=Release') + $properties)
    Invoke-Checked $DotNet (@('publish','App/SeaClear.Pocket.csproj','-c','Release','--no-restore','-o',$out) + $properties + $signing)
    $apks = @(Get-ChildItem -LiteralPath $out -Filter '*-Signed.apk')
    if ($apks.Count -ne 1) { throw 'Expected one signed APK.' }
    $apk = $apks[0].FullName
    $tools = Get-Item (Join-Path $AndroidSdk 'build-tools/36.0.0')
    $windows = [OperatingSystem]::IsWindows()
    $apksigner = Join-Path $tools.FullName $(if ($windows) {'apksigner.bat'} else {'apksigner'})
    $aapt = Join-Path $tools.FullName $(if ($windows) {'aapt.exe'} else {'aapt'})
    Invoke-Checked $apksigner @('verify','--verbose',$apk)
    $info = (& $aapt dump badging $apk) -join "`n"
    if ($LASTEXITCODE -ne 0 -or !$info.Contains("package: name='$package' versionCode='$VersionCode'") -or
        !$info.Contains("sdkVersion:'30'") -or $info -notmatch "(?m)^native-code: 'arm64-v8a'\s*$" -or
        !$info.Contains('launchable-activity:')) {
        throw 'APK metadata does not match the expected app ID, architecture, launcher and Android minimum version.'
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($apk)
    try {
        foreach ($entry in 'classes.dex','lib/arm64-v8a/libmonodroid.so','lib/arm64-v8a/libassembly-store.so') {
            if (!$archive.GetEntry($entry)) { throw "Standalone APK is missing $entry." }
        }
    } finally { $archive.Dispose() }
    $output = Join-Path $PSScriptRoot 'artifacts/download'
    New-Item -ItemType Directory -Force -Path $output | Out-Null
    $name = 'SeaClear-Pocket-arm64.apk'
    $file = Join-Path $output $name
    Copy-Item -LiteralPath $apk -Destination $file -Force
    "$((Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant())  $name" |
        Set-Content -LiteralPath "$file.sha256" -Encoding ascii
    Write-Host "Verified APK: $file"
}
finally { Pop-Location }
