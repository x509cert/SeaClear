<#
.SYNOPSIS
Builds optimized Release binaries, optionally creating self-contained x64 and ARM64 ZIPs.
.EXAMPLE
.\build.ps1
.EXAMPLE
.\build.ps1 -Architecture All -Test
.EXAMPLE
.\build.ps1 -Test -Run
.EXAMPLE
.\build.ps1 -Setup -Run
.EXAMPLE
.\build.ps1 -Bundle
#>
[CmdletBinding()]
param(
    [ValidateSet('Auto', 'x64', 'arm64', 'All')]
    [string]$Architecture = 'Auto',
    [switch]$Test,
    [switch]$Run,
    [switch]$Setup,
    [switch]$Bundle
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$buildStarted = Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz'
$buildTimer = [System.Diagnostics.Stopwatch]::StartNew()
Write-Host "Build started: $buildStarted"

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
if ($Bundle) {
    if ($Architecture -notin @('Auto', 'All')) {
        throw '-Bundle creates both architectures. Omit -Architecture or use -Architecture All.'
    }
    $architectures = @('x64', 'arm64')
}
if (($Run -or $Test) -and $nativeArchitecture -notin $architectures) {
    throw "Testing and launching require a native $nativeArchitecture build. Use -Architecture Auto or All."
}

if (-not (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)) {
    throw 'The .NET SDK was not found. Install the .NET 10 SDK with Windows desktop support.'
}

function Stop-RunningExecutable {
    param([Parameter(Mandatory)][string]$ExecutablePath)

    $fullPath = [System.IO.Path]::GetFullPath($ExecutablePath)
    $processName = [System.IO.Path]::GetFileNameWithoutExtension($fullPath)
    foreach ($proc in @(Get-Process -Name $processName -ErrorAction SilentlyContinue)) {
        $procPath = $null
        try {
            $procPath = $proc.Path
        }
        catch {
            continue
        }
        if ([string]::IsNullOrEmpty($procPath)) {
            continue
        }
        if ([System.StringComparer]::OrdinalIgnoreCase.Equals([System.IO.Path]::GetFullPath($procPath), $fullPath)) {
            Write-Host "Stopping running $($proc.ProcessName) (PID $($proc.Id)) at $fullPath before build..."
            try {
                Stop-Process -Id $proc.Id -Force -ErrorAction Stop
            }
            catch {
                try {
                    if ($proc.HasExited) {
                        continue
                    }
                }
                catch {
                    continue
                }
                throw
            }
            if (-not $proc.WaitForExit(5000)) {
                throw "Timed out waiting for $($proc.ProcessName) (PID $($proc.Id)) to exit before building."
            }
        }
    }
}

function Step-BuildVersion {
    $propsPath = Join-Path $PSScriptRoot 'Directory.Build.props'
    $content = Get-Content -LiteralPath $propsPath -Raw
    $match = [regex]::Match($content, '<SeaClearVersion>(\d{2})\.(\d{4})\.(\d{4})</SeaClearVersion>')
    if (-not $match.Success) {
        throw "Could not find a valid nn.nnnn.nnnn <SeaClearVersion> in $propsPath."
    }
    $nextPatch = [int]$match.Groups[3].Value + 1
    if ($nextPatch -gt 9999) {
        throw "Build number exceeded 9999 in $($match.Groups[1].Value).$($match.Groups[2].Value).$($match.Groups[3].Value). Use .\set-version.ps1 to advance the minor version."
    }
    $nextVersion = '{0}.{1}.{2:D4}' -f $match.Groups[1].Value, $match.Groups[2].Value, $nextPatch
    & (Join-Path $PSScriptRoot 'set-version.ps1') $nextVersion | ForEach-Object { Write-Host $_ }
}

$project = Join-Path $PSScriptRoot 'tests\DiveClear.Tests\DiveClear.Tests.csproj'
$appProject = Join-Path $PSScriptRoot 'src\DiveClear.App\DiveClear.App.csproj'
$appProcess = $null
if ($Setup) {
    & (Join-Path $PSScriptRoot 'setup-video.ps1')
}
Step-BuildVersion
foreach ($target in $architectures) {
    $runtime = "win-$target"
    foreach ($executable in @(
        (Join-Path $PSScriptRoot "src\DiveClear.App\bin\Release\net10.0-windows\$runtime\SeaClear.exe"),
        (Join-Path $PSScriptRoot "tests\DiveClear.Tests\bin\Release\net10.0-windows\$runtime\SeaClear.exe"),
        (Join-Path $PSScriptRoot "tests\DiveClear.Tests\bin\Release\net10.0-windows\$runtime\DiveClear.Tests.exe")
    )) {
        Stop-RunningExecutable -ExecutablePath $executable
    }
    # Old self-contained publishes can leave hosts that override installed runtime discovery.
    foreach ($output in @('src\DiveClear.App', 'tests\DiveClear.Tests')) {
        $outputDirectory = Join-Path $PSScriptRoot "$output\bin\Release\net10.0-windows\$runtime"
        foreach ($file in @('hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll')) {
            $runtimeFile = Join-Path $outputDirectory $file
            if (Test-Path -LiteralPath $runtimeFile -PathType Leaf) {
                Remove-Item -LiteralPath $runtimeFile -Force
            }
        }
    }
    $testBuildArguments = @()
    if ($Run -and $target -eq $nativeArchitecture) {
        Write-Host "Building optimized SeaClear Release for $runtime..."
        & dotnet build $appProject --configuration Release --runtime $runtime --self-contained false --nologo `
            "-p:PlatformTarget=$target" -p:Optimize=true
        if ($LASTEXITCODE -ne 0) {
            throw "SeaClear $runtime Release build failed with exit code $LASTEXITCODE."
        }
        $appExecutable = Join-Path $PSScriptRoot "src\DiveClear.App\bin\Release\net10.0-windows\$runtime\SeaClear.exe"
        $appProcess = Start-Process -FilePath $appExecutable -PassThru
        # Do not rebuild application files while the editor is using them.
        $testBuildArguments = @('--no-dependencies')
    }
    Write-Host "Building optimized Release tests for $runtime (native CPU: $nativeArchitecture)..."
    & dotnet build $project --configuration Release --runtime $runtime --self-contained false --nologo `
        "-p:PlatformTarget=$target" -p:Optimize=true @testBuildArguments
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

if ($Bundle) {
    $artifacts = Join-Path $PSScriptRoot 'artifacts'
    New-Item -ItemType Directory -Path $artifacts -Force | Out-Null
    $staging = Join-Path $artifacts ('bundle-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $staging | Out-Null
    try {
        foreach ($target in $architectures) {
            & (Join-Path $PSScriptRoot 'setup-video.ps1') -Architecture $target
            $videoDirectory = Join-Path $PSScriptRoot 'tools\ffmpeg'
            if ($target -eq 'arm64') {
                $videoDirectory = Join-Path $PSScriptRoot 'tools\ffmpeg-arm64'
            }
            $runtime = "win-$target"
            $publishDirectory = Join-Path $staging "SeaClear-$runtime"
            Write-Host "Publishing self-contained SeaClear for $runtime..."
            & dotnet publish $appProject --configuration Release --runtime $runtime --self-contained true --nologo `
                --artifacts-path (Join-Path $staging 'build') `
                --output $publishDirectory "-p:PlatformTarget=$target" "-p:VideoToolsDirectory=$videoDirectory" `
                -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PublishAot=false -p:PublishReadyToRun=true `
                -p:DebugType=None -p:DebugSymbols=false -p:Optimize=true
            if ($LASTEXITCODE -ne 0) {
                throw "SeaClear $runtime publish failed with exit code $LASTEXITCODE."
            }
            foreach ($file in @('SeaClear.exe', 'SeaClear.runtimeconfig.json', 'coreclr.dll', 'hostfxr.dll',
                    'hostpolicy.dll', 'PresentationFramework.dll', 'PresentationNative_cor3.dll',
                    'LlmPrompt.md', 'MarineLifePrompt.md', 'PhotoRebalancePrompt.md', 'tools\ffmpeg\ffmpeg.exe', 'tools\ffmpeg\ffprobe.exe')) {
                if (-not (Test-Path -LiteralPath (Join-Path $publishDirectory $file) -PathType Leaf)) {
                    throw "SeaClear $runtime bundle is missing $file."
                }
            }
            $expectedMachine = if ($target -eq 'x64') { 0x8664 } else { 0xaa64 }
            foreach ($file in @('SeaClear.exe', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll',
                    'PresentationNative_cor3.dll', 'tools\ffmpeg\ffmpeg.exe', 'tools\ffmpeg\ffprobe.exe')) {
                $reader = [System.IO.BinaryReader]::new([System.IO.File]::OpenRead((Join-Path $publishDirectory $file)))
                try {
                    $reader.BaseStream.Position = 0x3c
                    $header = $reader.ReadInt32()
                    $reader.BaseStream.Position = $header
                    if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $expectedMachine) {
                        throw "SeaClear $runtime bundle contains an invalid or wrong-architecture binary: $file."
                    }
                }
                finally {
                    $reader.Dispose()
                }
            }
            @"
SeaClear for Windows 11 ($target)

Extract this entire ZIP to a folder, then double-click SeaClear.exe.
Keep all extracted files and folders together. Do not run inside the ZIP.

The .NET desktop runtime and native $target FFmpeg/ffprobe tools are included.
No SDK, runtime installation, administrator access, PATH changes, or setup script is needed.
Editing runs locally and does not require an internet connection.

Third-party licenses and notices are included alongside the runtime and in tools\ffmpeg.
"@ | Set-Content -LiteralPath (Join-Path $publishDirectory 'START-HERE.txt') -Encoding UTF8
            $archive = Join-Path $staging "SeaClear-$runtime.zip"
            Compress-Archive -Path (Join-Path $publishDirectory '*') -DestinationPath $archive -CompressionLevel Optimal
        }
        foreach ($target in $architectures) {
            $name = "SeaClear-win-$target.zip"
            Move-Item -LiteralPath (Join-Path $staging $name) -Destination (Join-Path $artifacts $name) -Force
            Write-Host "Bundle created: $(Join-Path $artifacts $name)"
        }
    }
    finally {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}

if ($Run) {
    Write-Host "SeaClear launched (PID $($appProcess.Id)). Build script finished; the editor remains open."
}

Write-Host "Build started: $buildStarted | Total elapsed: $($buildTimer.Elapsed.ToString('hh\:mm\:ss'))"
