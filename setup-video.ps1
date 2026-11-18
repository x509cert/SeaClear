<#
.SYNOPSIS
Downloads portable FFmpeg video tools locally; no administrator access or PATH changes required.
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64')]
    [string]$Architecture = 'x64'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$destination = Join-Path $PSScriptRoot 'tools\ffmpeg'
if ($Architecture -eq 'arm64') {
    $destination = Join-Path $PSScriptRoot 'tools\ffmpeg-arm64'
}
if ((Test-Path (Join-Path $destination 'ffmpeg.exe')) -and (Test-Path (Join-Path $destination 'ffprobe.exe'))) {
    Write-Host 'Portable video tools are already installed.'
    return
}
if (Test-Path $destination) {
    throw "Video tools are incomplete in $destination. Remove that directory and run setup-video.ps1 again."
}

$temporary = Join-Path ([System.IO.Path]::GetTempPath()) ('SeaClear.FFmpeg-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    $url = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
    $checksumUrl = $url + '.sha256'
    $assetName = ''
    if ($Architecture -eq 'arm64') {
        $assetName = 'ffmpeg-n9.0-latest-winarm64-gpl-9.0.zip'
        $releaseUrl = 'https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/latest'
        $url = "$releaseUrl/$assetName"
        $checksumUrl = "$releaseUrl/checksums.sha256"
    }
    $archive = Join-Path $temporary 'ffmpeg.zip'
    $checksum = Join-Path $temporary 'ffmpeg.sha256'
    Write-Host "Downloading portable $Architecture FFmpeg tools..."
    Invoke-WebRequest -Uri $checksumUrl -OutFile $checksum -UseBasicParsing
    Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing
    $checksumText = (Get-Content $checksum -Raw).Trim()
    if ($assetName) {
        $lines = @($checksumText -split '\r?\n' | Where-Object {
            $_ -match ('^[0-9a-fA-F]{64}\s+\*?' + [regex]::Escape($assetName) + '$')
        })
        if ($lines.Count -ne 1) {
            throw "No unique SHA-256 checksum found for $assetName."
        }
        $checksumText = $lines[0]
    }
    $expected = ($checksumText -split '\s+')[0]
    if ($expected -notmatch '^[0-9a-fA-F]{64}$' -or (Get-FileHash $archive -Algorithm SHA256).Hash -ne $expected) {
        throw 'FFmpeg download failed SHA-256 verification. Run setup-video.ps1 again.'
    }
    $expanded = Join-Path $temporary 'expanded'
    Expand-Archive -LiteralPath $archive -DestinationPath $expanded
    $packages = @(Get-ChildItem -LiteralPath $expanded -Directory)
    if ($packages.Count -ne 1) {
        throw 'Unexpected FFmpeg archive structure.'
    }
    $package = $packages[0].FullName
    $staging = Join-Path $temporary 'ready'
    New-Item -ItemType Directory -Path $staging | Out-Null
    foreach ($name in @('ffmpeg.exe', 'ffprobe.exe')) {
        Copy-Item -LiteralPath (Join-Path $package "bin\$name") -Destination $staging
    }
    $notices = @(Get-ChildItem -LiteralPath $package -File | Where-Object { $_.Name -match '^(LICENSE|COPYING|README)' })
    if (@($notices | Where-Object { $_.Name -match '^(LICENSE|COPYING)' }).Count -eq 0) {
        throw 'FFmpeg archive contains no license notices.'
    }
    foreach ($notice in $notices) {
        Copy-Item -LiteralPath $notice.FullName -Destination $staging
    }
    foreach ($name in @('doc', 'licenses')) {
        $directory = Join-Path $package $name
        if (Test-Path -LiteralPath $directory -PathType Container) {
            Copy-Item -LiteralPath $directory -Destination $staging -Recurse
        }
    }
    New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
    Move-Item -LiteralPath $staging -Destination $destination
    Write-Host "Video tools installed in $destination"
}
finally {
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
