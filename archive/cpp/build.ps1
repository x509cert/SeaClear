[CmdletBinding()]
param(
    [ValidateSet('Auto','x64','arm64','All')][string]$Architecture = 'Auto',
    [switch]$Test,
    [switch]$Run,
    [string]$VideoTools
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$native = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
if ($native -notin @('x64','arm64')) { throw 'Only Windows x64 and ARM64 are supported.' }
$targets = switch ($Architecture) { 'Auto' { $native } 'All' { 'x64'; 'arm64' } default { $Architecture } }
if (($Test -or $Run) -and $native -notin $targets) { throw 'Testing/running requires the native architecture.' }
$cmake = Get-Command cmake.exe -ErrorAction SilentlyContinue
if ($cmake) { $cmake = $cmake.Source }
else {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Install Visual Studio 2022 C++ desktop tools with CMake and the Windows SDK.' }
    $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    $cmake = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
}
foreach ($target in $targets) {
    $output = Join-Path $PSScriptRoot "out\$target"
    $platform = if ($target -eq 'arm64') { 'ARM64' } else { 'x64' }
    & $cmake -S $PSScriptRoot -B $output -G 'Visual Studio 17 2022' -A $platform
    if ($LASTEXITCODE) { throw "CMake configure failed for $target. Install the matching MSVC x64/ARM64 tools." }
    & $cmake --build $output --config Release --parallel
    if ($LASTEXITCODE) { throw "Native Release build failed for $target." }
    if ($VideoTools) {
        $tools = Join-Path $output 'Release\tools\ffmpeg'
        New-Item -ItemType Directory -Force -Path $tools | Out-Null
        foreach ($name in @('ffmpeg.exe','ffprobe.exe')) {
            Copy-Item -LiteralPath (Join-Path $VideoTools $name) -Destination $tools
        }
        Get-ChildItem -LiteralPath $VideoTools -File | Where-Object Name -Match 'license|copying' |
            Copy-Item -Destination $tools
    }
}
$binary = Join-Path $PSScriptRoot "out\$native\Release"
if ($Test) {
    & (Join-Path $binary 'SeaClearNativeTests.exe')
    if ($LASTEXITCODE) { throw 'Native core/media tests failed.' }
    $smoke = Start-Process -FilePath (Join-Path $binary 'SeaClearCpp.exe') -ArgumentList '--self-test' -Wait -PassThru
    if ($smoke.ExitCode) { throw "Native desktop smoke test failed: $($smoke.ExitCode)." }
}
if ($Run) {
    $app = Start-Process -FilePath (Join-Path $binary 'SeaClearCpp.exe') -Wait -PassThru
    if ($app.ExitCode) { throw "SeaClear exited with code $($app.ExitCode)." }
}
