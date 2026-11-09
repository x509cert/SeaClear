<#
.SYNOPSIS
Downloads portable FFmpeg video tools locally; no administrator access or PATH changes required.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$destination = Join-Path $PSScriptRoot 'tools\ffmpeg'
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
    $archive = Join-Path $temporary 'ffmpeg.zip'
    $checksum = Join-Path $temporary 'ffmpeg.sha256'
    Write-Host 'Downloading portable FFmpeg tools (approximately 110 MB)...'
    Invoke-WebRequest -Uri ($url + '.sha256') -OutFile $checksum -UseBasicParsing
    Invoke-WebRequest -Uri $url -OutFile $archive -UseBasicParsing
    $expected = ((Get-Content $checksum -Raw).Trim() -split '\s+')[0]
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
    foreach ($name in @('LICENSE', 'README.txt')) {
        Copy-Item -LiteralPath (Join-Path $package $name) -Destination $staging
    }
    New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
    Move-Item -LiteralPath $staging -Destination $destination
    Write-Host "Video tools installed in $destination"
}
finally {
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
