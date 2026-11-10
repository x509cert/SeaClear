# SeaClear

A C# / WPF underwater photo and video editor for Windows, built on .NET 10. Media stays on your machine, and the original file is never overwritten.

The C++ implementation is archived in `archive\cpp` for historical reference only. Active development, builds, and tests target the C# / WPF application; do not update the archived C++ code alongside it.

## Run

Install the .NET 10 SDK with Windows desktop support, then run from this directory:

```powershell
.\build.ps1 -Video -Run
```

`-Video` installs portable FFmpeg/ffprobe tools in `tools\ffmpeg` on the first run (approximately 110 MB download), verifies the publisher's SHA-256 checksum, and copies the tools and their license into the application output. No administrator access or PATH changes are needed. The download comes from Gyan's Windows builds, linked by the FFmpeg project. Internet access is needed only for this setup. Existing FFmpeg/ffprobe executables on PATH also work; installing the local tools is optional for photo-only use.

After building, open `src\DiveClear.App\bin\Release\net10.0-windows\win-x64\SeaClear.exe` on x64 or `src\DiveClear.App\bin\Release\net10.0-windows\win-arm64\SeaClear.exe` on ARM64, or use:

```powershell
.\build.ps1 -Run
```

The PowerShell script only builds optimized Release binaries. It detects the native Windows CPU architecture, supports x64 and ARM64, and keeps their output directories separate. `-Architecture x64` or `-Architecture arm64` selects a cross-build; `-Architecture All` builds both. `-Test` and `-Run` use the native architecture and require that it is included in the build. There is no `-Configuration` option. Dependencies restore as part of the build. Add `-Run` to launch the editor after a successful build (and tests, when requested):

```powershell
.\build.ps1 -Run
.\build.ps1 -Video -Architecture All -Test -Run
```

The script explicitly enables compiler optimization, tiered compilation, dynamic PGO, and loop tiering. The JIT selects instructions supported by the running CPU; binaries do not require AVX on machines without it. NativeAOT, trimming, forced inlining, and server-GC overrides are not enabled for this WPF application without evidence that they preserve behavior and improve its workload.

The script waits until the editor closes and reports an error if it exits unsuccessfully. It works from any current directory and stops if setup, build, or tests fail. The optional desktop tests require an interactive Windows session; video integration tests require the video tools. The bundled FFmpeg download is x64 and uses Windows x64 emulation on ARM64; a native ARM64 FFmpeg/ffprobe pair on PATH is also supported when no bundled tools are installed.

You can also pass a photo, video, or folder path as the application's first argument.

## Diagnostics

Press **Alt+D** to toggle a modeless diagnostics window while continuing to edit or play video. **Alt+D**, **Escape**, or **Close** closes it. It refreshes once per second and shows working set, private committed memory, managed heap estimate, allocation rate, memory pressure, heap fragmentation, large/pinned object heaps, generation collection counts, GC pause time, and thread-pool activity. The text can be selected and copied; closing the window stops sampling.

Live graphs retain a bounded five-minute history of working set, private committed memory, managed memory, GC committed memory, LOH/POH sizes, allocation rate, and per-generation GC collection events. Generation counters are inclusive: a Gen 2 collection also increments the Gen 0/1 counters. Markers count collections observed between samples, including automatic collections; they do not distinguish individual `GC.Collect` calls or show exact event timestamps. The current interval's collection counts and GC pause milliseconds appear above the GC graph. History uses actual elapsed time, resets when diagnostics is reopened, and does not grow beyond its fixed buffer. Sampling and rendering introduce a small amount of their own allocation, but never force a collection.

Process memory excludes FFmpeg subprocesses. Memory pressure and GC heap snapshots describe the **last completed collection**, not current system memory; before the first collection, they are unavailable. Sampling does not force garbage collection. Sampling delay indicates late UI-dispatcher updates, which can include delays unrelated to GC.

Canceling video work terminates the owned FFmpeg process directly instead of traversing the process tree. Expected termination failures are recorded in the panel's last cleanup warning rather than escaping a cancellation callback and crashing the editor.

## Editing

1. **Open folder** (`Ctrl+Shift+O`) or drop a folder onto the window to browse a thumbnail ribbon of its photos and videos, sorted by filename (subfolders are not included). The first item opens automatically with your current correction (defaults in a fresh session); videos play automatically from frame zero. Click a thumbnail, use the previous/next buttons, or press **Left / Right** to move between items. Unmodified Left / Right keys only navigate the media shuttle, even when an adjustment control or the video timeline has focus; they never change a control value. All correction sliders, water type, and depth units carry over between images, videos, and folders, including after review actions. **Reset** explicitly restores the starting correction. Source dimensions, format, file size, and available camera/capture/exposure metadata appear below the preview; videos show duration and frame rate. An unreadable item reports an error without replacing the current preview. **Open photo / video** (`Ctrl+O`) or dropping a file still opens a single item. Photos: JPEG, PNG, TIFF, BMP. Videos: MP4, MOV, M4V, MKV, AVI, WMV, WebM, MTS, M2TS (codec support depends on FFmpeg).
2. Set **Depth** using the feet/meters selector. Changing units preserves the physical depth.
3. Choose **blue/open ocean** or **green/coastal water**. The **RGB channel gain** sliders sit directly below **Water type**. Gain and luminosity use compact single rows with colored **R / G / B** labels and numeric readouts. Adjust recovery strength and camera-to-subject distance. Increase **Dive light / strobe** when artificial lighting already restored the subject's color.
4. Fine-tune warmth (blue to red-orange), tint (green to magenta), saturation, exposure, contrast, and haze reduction. **Red / Green / Blue (%)** independently adjust each channel from 0 to 200%; 100% is unchanged, and 0% removes that channel. These gains operate in linear light after grading, without rebalancing the other channels, and apply to both previews and exports. The **RGB parade** above the adjustments updates during editing and playback; its selector also provides the existing **Histogram**. The **horizontal-line icon** shows original above edited; the **vertical-line icon** shows original left of edited. The **slashed-circle icon** returns to a full-frame view and toggles original / edited, including the scopes. Split views use the edited scopes. **Reset** restores the starting adjustments, including 100% channel gains.
5. **Export photo** (`Ctrl+Shift+S`) saves a full-resolution, sRGB JPEG (quality 95) or lossless PNG. Export always uses the current adjustments, even when viewing the original. PNG preserves transparency.

The **Rotate left / Rotate right** buttons above the preview turn the current photo or video by 90 degrees per click. Both comparison panes and fullscreen use the same orientation. Export and **Keep corrected** include the rotation at full resolution, after source orientation; the original stays unchanged. Rotation is specific to the current media and resets on a successful media open or **Reset**. Failed opens retain the current orientation.

**RGB CHANNEL LUMINOSITY** provides separate **Red / Green / Blue luminosity (%)** sliders from -100 to +100, with 0 unchanged. Unlike gain, which multiplies a channel, luminosity adds a linear-light brightness offset after grading and gain. Positive values lift the channel, including black; negative values lower it. The other channels and alpha are unchanged. Values outside the displayable range clip to black or full intensity. These adjustments update the scopes and photo/video previews, apply to exports and **Keep corrected**, carry between media, and return to 0 with **Reset**. Viewing the original does not apply them.

## Fullscreen

Press **F12** or click the fullscreen button above the preview to show the current photo or video against a black background. Videos start playing if paused and continue looping. Use **P**, **Space**, or the onscreen Play/Pause button to pause or resume in fullscreen. **Escape** or **F12** returns to the editor without changing its comparison layout, corrections, rotation, or playback state.

The **crossed-circle button** in the fullscreen overlay switches between the original and edited image or video. It highlights while showing the original. Comparison uses the same live frame and does not pause, seek, or restart playback. Fullscreen starts with the editor's selected view; switching views in fullscreen leaves the main editor's comparison unchanged.

Fullscreen shares the existing preview pipeline and its resolution limits; it does not start a second decoder. Video preview audio remains muted.

## Reviewing a folder

The three buttons below the preview also work with a single opened file:

- **Delete** (`Del`) sends the selected original to the Windows Recycle Bin.
- **Keep as-is** (`Space`) leaves the original in its existing folder, without changing its bytes.
- **Keep corrected** (`Enter`) saves the current adjustments at full resolution in a `color_corrected` subfolder beside the original, then sends the original to the Recycle Bin. JPEG sources produce JPEG; other photos produce lossless PNG; videos produce H.264/AAC MP4 with audio. Existing outputs are never overwritten: filename collisions receive ` (1)`, ` (2)`, etc.

Each successful action removes the item from the current review ribbon and opens the next remaining item. Kept originals reappear when the folder is reopened; review decisions are not persisted. The last action clears the preview. Corrected saving is completed before recycling; failed or canceled saves keep the original. If recycling fails after a successful save, both copies remain and the status bar identifies the saved correction. There is no permanent-delete fallback. Recycled originals can be restored through Windows Recycle Bin.

Review shortcuts work outside text fields, dropdowns, sliders, and checkboxes. Holding a shortcut does not repeatedly act on subsequent items. Review controls are disabled during saving/recycling; **Cancel export** cancels a corrected save.

## Video workflow

Photos and videos open in vertical split, with the original on the left and edited preview on the right. Videos play automatically from their first frame, including when selected in the media shuttle or opened after a review action. Use **Play / Pause** below the preview, or **P** outside text fields and dropdowns. Playback starts at the selected position and loops back to the beginning at the end until paused; play at the end restarts the clip. Pausing keeps the displayed frame and does not restart playback automatically. Preview playback is muted; video export retains audio and exports the clip once, not a repeating loop. Original and edited panes stay synchronized in either split layout while adjustments apply live. Preview playback skips overdue frames to keep pace when color processing cannot keep up.

During playback, frames use a maximum 640-pixel edge and at most 30 fps; lower source frame rates are preserved. FFmpeg drops excess frames before transferring raw pixels, and pipe reads and bitmap creation stay off the UI thread. Pausing restores the selected frame at the normal maximum 1,600-pixel preview edge. This trades playback detail for responsiveness without reducing export resolution or changing the correction algorithm.

**Click and drag left/right across the image** to move backward/forward through the clip. A drag equal to the preview's width spans the clip's duration and pauses playback for frame inspection. Clicking or dragging the timeline below the image preserves Play/Pause mode: a playing video continues from the latest selected position, while a paused video stays paused. Pressing Pause during a pending timeline seek keeps the selected position paused. Shift+Arrow on the focused preview moves one second. Unmodified Left/Right only selects the previous/next media item in the shuttle, regardless of focused control; with no folder open, these keys do nothing. **Ctrl+drag horizontally** on the preview or thumbnail ribbon provides the same navigation: drag left for the previous item, right for the next. Release after moving at least 40 screen-independent pixels; each drag selects only one item. Ctrl+drag does not scrub the video. Pause playback before exporting.

The timestamp identifies the displayed frame. While a new frame is decoding, the previous original/corrected pair remains visible; the pair and histogram update together. Rapid seeks are coalesced so only the latest pending position is decoded next. All comparison modes show the same timestamp, not separately playing videos. Correction changes apply to the currently selected frame and to the entire video on export.

**Export video** writes a full-resolution H.264/AAC MP4 using the same C# color processing as the preview. It retains the first audio track, when present, re-encoded as AAC. Progress appears in the status bar; **Cancel export** stops processing and removes partial output without replacing the original or an existing destination file. Export processes one frame at a time rather than loading the full video into memory.

Current video scope: first video stream, 8-bit SDR processing, finite-duration local files, 0.1-240 fps, and frames up to 100 megapixels. Portrait rotation and pixel aspect ratio are normalized. Variable-frame-rate sources are converted to a constant rate using their average frame rate; this can duplicate/drop frames while retaining clip timing. Odd frame dimensions receive at most one padding pixel per axis for H.264 compatibility. Export does not preserve HDR, extra audio/subtitle/data tracks, chapters, or source metadata. HDR (PQ/HLG) input is explicitly rejected rather than silently graded as SDR. Export is CPU-based and can take time for long/high-resolution clips.

The preview fits the image and uses a maximum 1,600-pixel edge for responsive editing. Preview and histogram processing run off the UI thread; rapid edits are coalesced, and pending work is canceled when switching photos or closing the editor.

The default **RGB parade** shows three side-by-side channel waveforms. Within each panel, horizontal position follows the image from left to right, including rotation. Vertical position is sRGB signal level (black at 0%, white at 100%), not pixel frequency or calibrated broadcast IRE. Brighter traces indicate more samples at that position and level. The scope bins all visible pixels into 96 horizontal positions and 256 levels per channel. Sampling and rasterization run off the UI thread, coalesce frames at up to about 15 updates per second, and stop while the parade is hidden.

Select **Histogram** for 256 intensity bins per sRGB channel (0 = shadows, 255 = highlights). All channels share a logarithmic pixel-count scale by default so an isolated clipping spike does not flatten the rest of the distribution. Uncheck **Log scale** for linear counts. Height means pixel frequency, not brightness; a spike at zero in one channel does not mean the whole photo is dark. Changing the graph scale does not change pixel values or histogram counts. Both scopes measure the displayed preview, not the full-resolution export, and exclude fully transparent pixels.

Export reads the original at full resolution, normalizes EXIF orientation, and writes via a temporary file. Source ICC profiles are converted to sRGB; untagged images are assumed to be sRGB. Export does not copy source EXIF/GPS metadata.

## What the correction does

Depth and subject distance drive bounded, linear-light red-channel compensation. Green-water mode also reduces the green cast. Dive-light balance reduces the depth contribution while retaining the subject-distance contribution. The other controls provide manual color and tone adjustments.

This is an adjustable photographic approximation, not calibrated restoration or generative colorization. It cannot recover red/orange detail that was never captured, remove individual backscatter particles, or guarantee true scene colors. Strong corrections can reveal noise or clip saturated colors. Start gently, especially for photos already white-balanced in-camera.

**Photo scope:** first frame only for multi-frame image files, 8-bit sRGB processing, and images up to 100 megapixels. RAW/HEIC photo import, zoom/pan, and edit-history/preset storage are not implemented.

## Project layout and verification

The application ships as `SeaClear.exe`; existing source-folder, project, and namespace names remain `DiveClear`. The almond-shaped eye icon surrounds a wave/lens iris. It is embedded in the executable and windows and appears in the application header and as a large empty-state illustration; its PNG and multi-resolution ICO assets are in `src\DiveClear.App\Assets`.

- `src\DiveClear.App`: Windows UI, asynchronous preview/seeking, photo codecs, and FFmpeg video decoding/encoding.
- `src\DiveClear.Core`: UI-independent BGRA32 frame processor, immutable settings, and RGB histogram/parade calculation, shared by photos and video frames.
- `tests\DiveClear.Tests`: executable checks for color processing, units, cancellation, photo/video codecs, orientation, exports/audio, scrubbing, histograms, and the live WPF window/bindings. Video fixtures are generated locally, not downloaded.
- `tests\DiveClear.Benchmarks`: optional BenchmarkDotNet comparisons against the original scalar processor and histogram, including allocation measurements.

```powershell
.\build.ps1 -Video -Test
dotnet format DiveClear.slnx --verify-no-changes
```

To compare original and optimized frame-pipeline cost and measure live 1080p/30 playback on this machine:

```powershell
dotnet run --project tests\DiveClear.Tests\DiveClear.Tests.csproj -c Release -- --playback-benchmark
```

The desktop checks require a Windows interactive session. No third-party NuGet packages are needed by the application or verification suite; video checks use the portable FFmpeg tools.

## Processing performance

Color correction uses portable `Vector128<double>` arithmetic for larger rows, with scalar paths for small rows and CPUs without SIMD. The same algorithm and operation order are retained; no approximate gamma or reduced-precision math is used. Exact sRGB byte transitions are computed once and accessed through a small lookup table instead of evaluating a power function for every output channel. Neutral correction uses the framework's accelerated span copy. Large histograms count into worker-local bins and merge once per worker. Video export reuses its corrected-frame buffer rather than allocating a full-resolution array for every frame.

Run the optional benchmarks separately from the application build:

```powershell
dotnet run --project tests\DiveClear.Benchmarks\DiveClear.Benchmarks.csproj -c Release -- --filter '*' --artifacts artifacts\benchmarks
dotnet format tests\DiveClear.Benchmarks\DiveClear.Benchmarks.csproj --verify-no-changes
```

BenchmarkDotNet is a development-only dependency. Results vary with CPU, power state, memory bandwidth, and JIT warmup; the short benchmark job is suitable for checking large changes, not establishing a universal maximum speed. The core verification subset accepts `--core-only`. Run it in separate processes with `DOTNET_EnableHWIntrinsic=0` to check the scalar fallback and, on x64, `DOTNET_EnableAVX2=0` to check operation without AVX2.

On the available ARM64 machine with .NET 10, the 1600x900 color benchmark improved from 4.88 to 2.70 ms, histogram counting from 1.52 to 0.32 ms, and the combined preview pipeline from 16.28 to 3.60 ms. Reusing the export buffer reduced processing allocations from about 5.8 MB to 6 KB per frame. Both architectures passed the verification suite, but x64 execution was under Windows ARM64 emulation; native Intel/AMD performance has not been measured.
