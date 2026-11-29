<#
.SYNOPSIS
Displays or sets SeaClear's version number in Directory.Build.props using the nn.nnnn.nnnn format.
.EXAMPLE
.\set-version.ps1
.EXAMPLE
.\set-version.ps1 01.0002.0015
.EXAMPLE
.\set-version.ps1 -Version 01.2026.1129
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$propsPath = Join-Path $PSScriptRoot 'Directory.Build.props'
if (-not (Test-Path -LiteralPath $propsPath -PathType Leaf)) {
    throw "Version file not found: $propsPath"
}

$content = Get-Content -LiteralPath $propsPath -Raw
$match = [regex]::Match($content, '<SeaClearVersion>([^<]+)</SeaClearVersion>')
if (-not $match.Success) {
    throw "Could not find <SeaClearVersion> in $propsPath."
}
$current = $match.Groups[1].Value.Trim()

if ([string]::IsNullOrWhiteSpace($Version)) {
    Write-Output "Current SeaClear version: $current"
    return
}

$Version = $Version.Trim()
if ($Version -notmatch '^\d{2}\.\d{4}\.\d{4}$') {
    throw "Invalid version '$Version'. Expected format nn.nnnn.nnnn (for example 01.0002.0015)."
}

$updated = [regex]::Replace($content, '<SeaClearVersion>[^<]+</SeaClearVersion>', "<SeaClearVersion>$Version</SeaClearVersion>", 1)
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
[System.IO.File]::WriteAllText($propsPath, $updated, $utf8NoBom)
Write-Output "Updated SeaClear version: $current -> $Version"
