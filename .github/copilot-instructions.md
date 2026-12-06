# SeaClear repository instructions

## Build, test, and format

SeaClear is a Windows desktop application using C# / WPF and the .NET 10 SDK with Windows desktop support. Run these commands from the repository root in PowerShell:

```powershell
.\build.ps1                         # Optimized Release build for the native CPU
.\build.ps1 -Run                    # Build and launch; returns while the editor stays open
.\build.ps1 -Setup -Test            # Install video tools, build, and run the full suite
.\build.ps1 -Test                   # Full suite when video tools are already available
.\build.ps1 -Architecture All       # Build separate win-x64 and win-arm64 outputs
dotnet format DiveClear.slnx --verify-no-changes
```

`build.ps1` builds the test project and its application/core references. It supports `Auto`, `x64`, `arm64`, and `All`; `-Test` and `-Run` require a native-architecture build. It has no `-Configuration` parameter. Restore happens during the build.

`-Setup` invokes `setup-video.ps1` to download checksum-verified portable FFmpeg/ffprobe into `tools\ffmpeg`, which the app project copies to its output. Tools on PATH are also supported. Video tests generate their fixtures locally. Desktop tests require an interactive Windows session.

Tests use a custom executable, not `dotnet test`. After building, run a focused group without rebuilding:

```powershell
$arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$tests = ".\tests\DiveClear.Tests\bin\Release\net10.0-windows\win-$arch\DiveClear.Tests.exe"
& $tests --core-only
& $tests --linked-rgb-only
& $tests --correction-keyframes-only
& $tests --export-pipeline-only
```

There is no individual-test-name filter. Use the smallest applicable `--*-only` group; selector dispatch is in `tests\DiveClear.Tests\Program.cs`. Selectors return early, so run them separately rather than combining them. The runner prints `N passed; M failed.` and returns exit code 1 on failure.

Run the full suite after `MainWindow.xaml` layout changes: `RunEditorTests` includes adjustment layout and binding checks and is not reached by any focused selector. Tests reuse the startup `Application.Current.MainWindow`, which is maximized with adjustment sections collapsed; use the existing `RestoreNormalLayout(window)` helper before checks that expect expanded controls.

Optional performance commands:

```powershell
dotnet run --project tests\DiveClear.Tests\DiveClear.Tests.csproj -c Release -- --playback-benchmark
dotnet run --project tests\DiveClear.Benchmarks\DiveClear.Benchmarks.csproj -c Release -- --filter '*' --artifacts artifacts\benchmarks
dotnet format tests\DiveClear.Benchmarks\DiveClear.Benchmarks.csproj --verify-no-changes
```

BenchmarkDotNet is isolated to the benchmark project and compares optimized processing with scalar reference implementations shared from the test project. For correction changes, also run `--core-only` in a separate process with `DOTNET_EnableHWIntrinsic=0`; on x64, test with `DOTNET_EnableAVX2=0` as well.

## Architecture

The product and executable are named SeaClear (`SeaClear.exe`), but source projects and namespaces retain `DiveClear`. Active development targets the C# / WPF application; `archive\cpp` is historical reference.

`DiveClear.Core` is UI-independent and operates on BGRA32 byte buffers. It owns immutable `CorrectionSettings`, color correction, Auto RGB/statistics, histogram/parade calculations, clip analysis, and correction-timeline interpolation. Photos and decoded video frames share this processing contract.

`DiveClear.App` supplies WPF presentation and media I/O. `EditorViewModel` owns the editing session, folder review queue, correction state, keyframes, preview/seeking/playback, and cancellable exports. XAML binds to its notifying properties; window code-behind handles input, layout, floating panels, and fullscreen coordination. `PhotoService` normalizes orientation and color profiles, creates previews, and exports full-resolution images. Partial `VideoService` files collectively handle FFmpeg probing, decoding, playback, encoding, verification, and the frame pipeline.

Preview work uses a maximum 1,600-pixel edge; exports reread full-resolution sources. Correction and scope calculations run off the UI thread, while reusable `WriteableBitmap` instances are updated on the UI thread. Rapid edits and seeks coalesce; cancellation and stale-result checks prevent old work from replacing current media. Playback and export reuse bounded frame buffers. `RunFramePipelineAsync` overlaps decoding, correction, and writing while preserving frame order and propagating the first failure after all stages stop.

CPU correction is the reference for previews and exports. Video export can use DirectX FP64 correction through `ExportFrameProcessor`, independently of FFmpeg hardware decoding/encoding. `CorrectionTimeline` evaluates settings at source-media times for both preview and export; trim offsets must preserve that shared time base.

## Cross-file conventions

- Use `CorrectionSettings.Neutral` for neutral editing state; `new CorrectionSettings()` has non-neutral recovery/tone defaults. Successful media loads begin neutral and apply Auto RGB only. Reset returns to neutral without rerunning Auto RGB. Failed opens retain the previous media and edits. Per-media corrections/rotation reset on successful opens; units, RGB linking, and export preferences carry between media.
- Core settings use meters, gain multipliers (1 = 100%), and luminosity offsets (0 = neutral); the UI exposes feet/meters and percentages. Manual RGB gain and luminosity apply in linear light after grading. A 100% gain is neutral for that stage, not a promise that corrected pixels equal the source.
- A new correction setting must stay consistent across validation/neutral detection, view-model bindings/reset, Auto RGB where applicable, `CorrectionTimeline` interpolation, scalar/SIMD correction, and GPU export. Timeline numeric values interpolate; discrete values remain from the left keyframe until the right keyframe is reached.
- Preserve byte-for-byte equivalence of scalar, SIMD, and GPU correction, including alpha and exact sRGB rounding. Keep `ColorProcessor.CreateExportConstants`, `SrgbEncoding`, `DirectXColorProcessor`, and `Shaders\ColorCorrection.hlsl` synchronized in layout and operation order. `ExportFrameProcessor` verifies the first frame of each `ExportBranches` combination against CPU output and falls back to CPU on mismatch or GPU failure; retain this safeguard.
- `AdjustmentControl.NeutralValue` controls double-click reset. Set it explicitly when zero is not neutral. Adding an interactive slider also requires updating the count in Program.cs's `"XAML bindings resolve without errors"` test. Linked RGB moves preserve channel offsets and stop the whole group at a limit; a channel's double-click reset affects only that channel.
- FFmpeg cleanup must await `StopAsync(process)` in `finally`, and exit checks must receive the cancellation token. Killing a process can report exit before Windows releases source-file handles. Cancellation callbacks terminate only the owned process and must not throw; preserve cleanup before moving or recycling media.
- Exports use temporary files and publish only after successful processing/verification. Review saves use versioned, non-overwriting names through the existing file helpers. Archive the unchanged source only after a successful save; Keep original moves it unchanged, and Delete uses `RecycleBinService`. Preserve activity logging for completed file actions.
- Fully transparent pixels are excluded from statistics and scopes, while correction preserves alpha. Histogram/parade display options do not change corrections or export pixels. Skip hidden scope work rather than introducing extra frame decoding.

`README.md` describes the user workflow; `TechnicalDetails.md` contains detailed behavior, processing contracts, video limitations, and verification guidance. The editable `src\DiveClear.App\LlmPrompt.md` (color-advice AI prompt) and `src\DiveClear.App\MarineLifePrompt.md` (Marine Life) are copied beside the executable. Prompt generation is local. Restoration can send its complete prompt and labeled original/parade composite only on an explicit request; its displayed preview omits A/B labels. Marine Life sends its complete prompt and corrected, rotated still only on explicit identification. Preserve clipboard mode, cancellation, stale-response protection, and unchanged editing settings after AI advice.
