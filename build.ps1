<#
.SYNOPSIS
Builds optimized Release binaries for Windows x64 or ARM64, with optional tests and launch.
.EXAMPLE
.\build.ps1
.EXAMPLE
.\build.ps1 -Architecture All -Test
.EXAMPLE
.\build.ps1 -Test -Run
.EXAMPLE
.\build.ps1 -Setup -Run
#>
[CmdletBinding()]
param(
    [ValidateSet('Auto', 'x64', 'arm64', 'All')]
    [string]$Architecture = 'Auto',
    [switch]$Test,
    [switch]$Run,
    [switch]$Setup
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Write-Host "Build started: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')"

if (-not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
    [System.Runtime.InteropServices.OSPlatform]::Windows)) {
    throw 'SeaClear requires Windows desktop support.'
}
$nativeArchitecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
if ($nativeArchitecture -notin @('x64', 'arm64')) {
    throw "Unsupported CPU architecture: $nativeArchitecture. SeaClear supports x64 and ARM64."
}
$architectures = switch ($Architecture) {
    'Auto' { $nativeArchitecture }
    'All' { 'x64'; 'arm64' }
    default { $Architecture.ToLowerInvariant() }
}
if (($Run -or $Test) -and $nativeArchitecture -notin $architectures) {
    throw "Testing and launching require a native $nativeArchitecture build. Use -Architecture Auto or All."
}

if (-not (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)) {
    throw 'The .NET SDK was not found. Install the .NET 10 SDK with Windows desktop support.'
}

$project = Join-Path $PSScriptRoot 'tests\DiveClear.Tests\DiveClear.Tests.csproj'
if ($Setup) {
    & (Join-Path $PSScriptRoot 'setup-video.ps1')
}
foreach ($target in $architectures) {
    $runtime = "win-$target"
    Write-Host "Building optimized Release for $runtime (native CPU: $nativeArchitecture)..."
    & dotnet build $project --configuration Release --runtime $runtime --self-contained false --nologo `
        "-p:PlatformTarget=$target" -p:Optimize=true -p:TieredCompilation=true -p:TieredPGO=true `
        -p:TieredCompilationQuickJitForLoops=true
    if ($LASTEXITCODE -ne 0) {
        throw "SeaClear $runtime Release build failed with exit code $LASTEXITCODE."
    }
    Write-Host "SeaClear $runtime Release build completed successfully."
}

if ($Test) {
    Write-Host "Running verification on native $nativeArchitecture..."
    $testExecutable = Join-Path $PSScriptRoot "tests\DiveClear.Tests\bin\Release\net10.0-windows\win-$nativeArchitecture\DiveClear.Tests.exe"
    & $testExecutable
    if ($LASTEXITCODE -ne 0) {
        throw "SeaClear tests failed with exit code $LASTEXITCODE."
    }
}

if ($Run) {
    $appExecutable = Join-Path $PSScriptRoot "src\DiveClear.App\bin\Release\net10.0-windows\win-$nativeArchitecture\SeaClear.exe"
    $process = Start-Process -FilePath $appExecutable -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw "SeaClear exited with code $($process.ExitCode)."
    }
}
