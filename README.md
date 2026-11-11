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

Playback also keeps stage maxima and the last ten slow observations for the current media, even when diagnostics is closed. After a pause, open **Alt+D** and copy the **PLAYBACK STAGE TIMINGS** section. It separates decoded-frame readiness from UI continuation delay, pacing timer overrun, worker scheduling, color/histogram processing, both bitmap uploads, UI updates/bindings, and the render/input queue. Entries mark startup/resume and loop starts; intentional pacing and time spent paused are excluded. GC pause is overlapping time, not an additional stage. These measurements identify where playback waited, not GPU-present timing or the underlying cause of an FFmpeg/readiness delay. Opening new media resets playback measurements.

Process memory excludes FFmpeg subprocesses. Memory pressure and GC heap snapshots describe the **last completed collection**, not current system memory; before the first collection, they are unavailable. Sampling does not force garbage collection. Sampling delay indicates late UI-dispatcher updates, which can include delays unrelated to GC.

Canceling video work terminates the owned FFmpeg process directly instead of traversing the process tree. Expected termination failures are recorded in the panel's last cleanup warning rather than escaping a cancellation callback and crashing the editor.

## Editing

1. **Open folder** (`Ctrl+Shift+O`) or drop a folder onto the window to browse a thumbnail ribbon of its photos and videos, sorted by filename (subfolders are not included). The first item opens automatically with your current correction (defaults in a fresh session); videos play automatically from frame zero. Click a thumbnail, use the previous/next buttons, or press **Left / Right** to move between items. Unmodified Left / Right keys only navigate the media shuttle, even when an adjustment control or the video timeline has focus; they never change a control value. All correction sliders, water type, and depth units carry over between images, videos, and folders, including after review actions. **Reset** explicitly restores the starting correction. Source dimensions, format, file size, and available camera/capture/exposure metadata appear below the preview; videos show duration and frame rate. An unreadable item reports an error without replacing the current preview. **Open photo / video** (`Ctrl+O`) or dropping a file still opens a single item. Photos: JPEG, PNG, TIFF, BMP. Videos: MP4, MOV, M4V, MKV, AVI, WMV, WebM, MTS, M2TS (codec support depends on FFmpeg).
2. Set **Depth** using the feet/meters selector. Changing units preserves the physical depth.
3. Choose **blue/open ocean** or **green/coastal water**. The **RGB channel gain** sliders sit directly below **Water type**. Gain and luminosity use compact single rows with colored **R / G / B** labels and numeric readouts. Adjust recovery strength and camera-to-subject distance. Increase **Dive light / strobe** when artificial lighting already restored the subject's color.
4. Fine-tune warmth (blue to red-orange), tint (green to magenta), saturation, exposure, contrast, and haze reduction. **Red / Green / Blue (%)** independently adjust each channel from 0 to 200%; 100% is unchanged, and 0% removes that channel. These gains operate in linear light after grading, without rebalancing the other channels, and apply to both previews and exports. The **RGB parade** above the adjustments updates during editing and playback; its selector also provides the existing **Histogram**. The **horizontal-line icon** shows original above edited; the **vertical-line icon** shows original left of edited. The **slashed-circle icon** returns to a full-frame view and toggles original / edited, including the scopes. Split views use the edited scopes. **Reset** restores the starting adjustments, including 100% channel gains.
5. **Export photo** (`Ctrl+Shift+S`) saves a full-resolution, sRGB JPEG (quality 95) or lossless PNG. Export always uses the current adjustments, even when viewing the original. PNG preserves transparency.

Corrected JPEG, PNG, and MP4 files, including **Save edited** saves and selected video clips, embed an **Edited by SeaClear** metadata comment with the application version and UTC export time. Photos also carry a standard Software/application tag. This is invisible attribution, not a watermark or verified proof of origin; other tools can remove or replace it. The timestamp records export time, not the original capture date. Original files and **Keep original** items are never tagged or rewritten.

Opening a file with SeaClear attribution shows a **Previously edited by SeaClear** badge above its source metadata. It reflects the opened file's embedded tags, not unsaved adjustments in the current session. It disappears for untagged files or an empty editor; a failed open retains the previous file's indicator. Missing or unsupported optional attribution does not prevent opening media, and a filename alone never triggers the badge. This identifies SeaClear tags only, not edits made by every other application.

The **Rotate left / Rotate right** buttons above the preview turn the current photo or video by 90 degrees per click. Both comparison panes and fullscreen use the same orientation. Export and **Save edited** include the rotation at full resolution, after source orientation; the original's bytes stay unchanged. Rotation is specific to the current media and resets on a successful media open or **Reset**. Failed opens retain the current orientation.

**RGB CHANNEL LUMINOSITY** provides separate **Red / Green / Blue luminosity (%)** sliders from -100 to +100, with 0 unchanged. Unlike gain, which multiplies a channel, luminosity adds a linear-light brightness offset after grading and gain. Positive values lift the channel, including black; negative values lower it. The other channels and alpha are unchanged. Values outside the displayable range clip to black or full intensity. These adjustments update the scopes and photo/video previews, apply to exports and **Save edited**, carry between media, and return to 0 with **Reset**. Viewing the original does not apply them.

## Fullscreen

Press **F12** or click the fullscreen button above the preview to show the current photo or video against a black background. Videos start playing if paused and continue looping. Use **P**, **Space**, or the onscreen Play/Pause button to pause or resume in fullscreen. **Escape** or **F12** returns to the editor without changing its comparison layout, corrections, rotation, or playback state.

The **crossed-circle button** in the fullscreen overlay switches between the original and edited image or video. It highlights while showing the original. Comparison uses the same live frame and does not pause, seek, or restart playback. Fullscreen starts with the editor's selected view; switching views in fullscreen leaves the main editor's comparison unchanged.

Fullscreen shares the existing preview pipeline and its resolution limits; it does not start a second decoder. Video preview audio remains muted.

## Reviewing a folder

The three buttons below the preview also work with a single opened file:

- **Delete** (`Del`) sends the selected original to the Windows Recycle Bin.
- **Save edited** (`Enter`) saves the current color corrections, video cuts, and rotation at full resolution in a `color_corrected` subfolder beside the source, then moves the unchanged source into an `original` subfolder. JPEG sources produce JPEG; other photos produce lossless PNG; videos produce lossless RGB H.264/PCM MP4 with matching audio from the retained range.
- **Keep original** (`Space`) moves the unchanged source into a `color_correction_not_needed` subfolder. It does not create an edited version or a copy in `original`.

Each successful action removes the item from the current review ribbon and opens the next remaining item. Reviewed files stay out of the source folder when it is reopened because folder browsing does not include subfolders. The last action clears the preview. Destination folders are created as needed, and existing files are never overwritten: filename collisions receive ` (1)`, ` (2)`, etc. Edited saving is completed before moving the source; failed or canceled saves leave it in place. If moving the source fails after a successful save, both the saved edit and the source remain, the current item stays selected, and the status bar identifies the saved edit. Failed moves for **Keep original** or **Delete** also retain the current item. Only **Delete** uses the Recycle Bin, with no permanent-delete fallback.

Review shortcuts work outside text fields, dropdowns, sliders, and checkboxes. Holding a shortcut does not repeatedly act on subsequent items. Review controls are disabled during saving/moving/recycling; **Cancel export** cancels an edited save.

## Video workflow

Photos and videos open in vertical split, with the original on the left and edited preview on the right. Videos play automatically from their first frame, including when selected in the media shuttle or opened after a review action. Use **Play / Pause** below the preview, or **P** outside text fields and dropdowns. Playback starts at the selected position and loops back to the beginning at the end until paused; play at the end restarts the clip. Pausing keeps the displayed frame and does not restart playback automatically. Preview playback is muted; video export retains audio and exports the clip once, not a repeating loop. Original and edited panes stay synchronized in either split layout while adjustments apply live. Preview frames stay in order: a decode/render stall pauses the preview clock instead of skipping ahead through the video.

**Right-click the video timeline at a split point** and choose **Cut off left (edited video)** or **Cut off right (edited video)**. The menu shows the frame-aligned source timestamp under the cursor, independently of the playhead. The timeline keeps its full-source scale after cutting; two amber endpoint markers and a single thin dashed line above the existing track show the retained clip. Clicking outside that range snaps to its start and begins playback, even when paused. Cuts are non-destructive in/out points: they never overwrite or modify the source file or original frame pixels. The edited preview seeks and loops within the retained range, with synchronized original comparison frames; video exports and **Save edited** save only that range, including matching audio and the current color corrections/rotation. **Save edited** moves the full unchanged source into `original` only after saving successfully. Use **Restore full edited video** in the same menu to undo both cuts without resetting color adjustments. **Reset** also restores the full range. Cuts are specific to the current media and reset on a successful media open; failed opens retain them. At least one frame must remain.

During playback, frames use a maximum 640-pixel edge and at most 30 fps; lower source frame rates are preserved. FFmpeg drops excess frames before transferring raw pixels, and pipe reads and bitmap creation stay off the UI thread. Pausing restores the selected frame at the normal maximum 1,600-pixel preview edge. This trades playback detail for responsiveness without reducing export resolution or changing the correction algorithm.

Playback decodes ahead into a bounded four-frame queue of reusable buffers and prewarms the next loop with at most two decoder processes. Rendering and input run before the next presentation is scheduled. Neither whole clips nor an unbounded frame backlog are held in memory. Under sustained CPU or rendering load the muted preview can run slower rather than skipping footage; exported timing is unchanged.

**Click and drag left/right across the image** to move backward/forward through the clip. A drag equal to the preview's width spans the clip's duration and pauses playback for frame inspection within the retained range. Clicking or dragging the timeline below the image preserves Play/Pause mode within the retained range: a playing video continues from the latest selected position, while a paused video stays paused. Seeking outside a trimmed clip instead starts playing from its beginning. Pressing Pause during a pending timeline seek keeps the selected position paused. Shift+Arrow on the focused preview moves one second. Unmodified Left/Right only selects the previous/next media item in the shuttle, regardless of focused control; with no folder open, these keys do nothing. **Ctrl+drag horizontally** on the preview or thumbnail ribbon provides the same navigation: drag left for the previous item, right for the next. Release after moving at least 40 screen-independent pixels; each drag selects only one item. Ctrl+drag does not scrub the video. Pause playback before exporting.

The timestamp identifies the displayed frame in the original source and keeps the full-source duration after cutting; the edited-range label shows the source in/out timestamps. While a new frame is decoding, the previous original/corrected pair remains visible; the pair and histogram update together. Rapid seeks are coalesced so only the latest pending position is decoded next. All comparison modes show the same timestamp, not separately playing videos. Correction changes apply to the currently selected frame and to the retained edited range on export (the full video when uncut).

**Export video** writes a full-resolution, lossless RGB H.264/PCM MP4. This preserves the corrected 8-bit RGB pixels without RGB-to-YUV conversion or chroma subsampling. The first audio track, when present, is decoded to lossless PCM at its original sample rate and channel layout, not re-encoded as AAC. Floating-point samples retain their decoded precision (32 or 64 bits); integer samples use an exact integer PCM representation. This prevents another lossy encode but cannot restore detail already lost in the source or the existing 8-bit processing pipeline. MP4 PCM requires a recent FFmpeg build.

**DirectX FP64 correction** and **Lossless NVIDIA encoding** are enabled by default under **VIDEO EXPORT**. Large, non-neutral video frames can use Direct3D 11 compute only when the GPU supports double precision and extended FP64 division. The shader uses the CPU's exact constants, sRGB tables, operation order, and rounding thresholds; the first corrected frame must match the CPU byte-for-byte or the entire export uses CPU correction. Small frames and neutral copies stay on CPU. Preview, scopes, and photo export are unchanged.

NVIDIA NVENC uses planar RGB, lossless H.264 4:4:4, and the fast p1 preset. Hardware failure or verification failure retries the export with software `libx264rgb` lossless; it never falls back to lossy encoding. Unchecking the NVIDIA option selects that same software lossless encoder. Acceleration preferences are snapshotted for both **Export video** and **Save edited**. Backend/fallback details appear below the export options.

Faster individual stages do not guarantee a faster complete export: GPU transfers, RGB packing, verification, and emulated FFmpeg can dominate. Use the independent checkboxes to compare performance on your clips without changing encoding fidelity.

Before accepting any video, the exporter decodes the complete output and compares SHA-256 hashes against the supplied corrected BGRA frames and selected source audio samples. Rotation is reversed for pixel verification. Verification adds a decode pass and can limit total speedup. A mismatch fails safely without publishing the output or archiving the source. RGB 4:4:4 and PCM files are substantially larger than the previous lossy H.264/AAC exports and have more limited external-player/device support; playback through SeaClear's FFmpeg pipeline is supported. Lossless video alpha is not supported.

The status bar shows **Rendering** with a frame-processing percentage, then **Finalizing** while the encoder finishes the MP4, and **Verifying** while the complete output is checked. It reports the actual correction and encoding backends separately as **HW** or **SW**, including software fallback, because an export can use both. An **Elapsed HH:MM:SS** timer updates throughout all three phases and hardware retries, then stops at completion, cancellation, or failure and retains the final time. It measures elapsed export time, not estimated time remaining. The finishing phases do not show a misleading percentage. This applies to both **Export video** and **Save edited**. **Cancel export** stops processing and verification and removes partial output without replacing the original or an existing destination file. Export uses reusable frame buffers, asynchronous current-user-only named pipes with 1 MiB buffers, and bounded GPU resources rather than loading the full video into memory. Unsupported lossless audio formats or channel layouts fail safely instead of silently changing precision or speaker positions. In particular, 64-bit integer audio is rejected rather than narrowed or converted to floating point because the MP4 muxer does not support that codec.

Current video scope: first video stream, 8-bit SDR processing, finite-duration local files, 0.1-240 fps, and frames up to 100 megapixels. Portrait rotation and pixel aspect ratio are normalized. Variable-frame-rate sources are converted to a constant rate using their average frame rate; this can duplicate/drop frames while retaining clip timing. Odd dimensions are preserved; hardware that cannot encode them falls back to software. Export does not preserve HDR, extra audio/subtitle/data tracks, chapters, or source metadata. HDR (PQ/HLG) input is explicitly rejected rather than silently graded as SDR.

The preview fits the image and uses a maximum 1,600-pixel edge for responsive editing. Preview and histogram processing run off the UI thread; rapid edits are coalesced, and pending work is canceled when switching photos or closing the editor.

The default **RGB parade** shows three side-by-side channel waveforms. Within each panel, horizontal position follows the image from left to right, including rotation. Vertical position is sRGB signal level (black at 0%, white at 100%), not pixel frequency or calibrated broadcast IRE. Brighter traces indicate more samples at that position and level. The scope bins all visible pixels into 96 horizontal positions and 256 levels per channel. Sampling and rasterization run off the UI thread, coalesce frames at up to about 15 updates per second, and stop while the parade is hidden.

Select **Histogram** for 256 intensity bins per sRGB channel (0 = shadows, 255 = highlights). All channels share a logarithmic pixel-count scale by default so an isolated clipping spike does not flatten the rest of the distribution. Uncheck **Log scale** for linear counts. **Smooth** is enabled by default and applies a five-bin weighted average to the displayed curves; uncheck it to see exact counts. Clipping endpoints at 0 and 255 remain unchanged. Height means pixel frequency, not brightness; a spike at zero in one channel does not mean the whole photo is dark. Changing the graph scale or smoothing does not change pixel values, histogram counts, or exports. Both scopes measure the displayed preview, not the full-resolution export, and exclude fully transparent pixels.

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

Use `--playback-investigation` instead to measure generated 1080p60 H.264 and 4K30 HEVC playback with twelve folder thumbnails, maximized split previews, RGB parade/histogram, and repeated loops. It prints frame gaps and stage timings without injecting stalls; HEVC fixture generation requires an FFmpeg build with `libx265`.

For a worker-starvation comparison, add `--expanded-worker-pool`: this raises the minimum worker count to 32 **only in the test process**, not in the application. In a four-core-affinity run, 4K HEVC plus thumbnail loading produced a 198 ms maximum frame gap, including 169 ms of pacing-timer overrun while decoded frames were already ready. Expanding the worker pool reduced those maxima to 57 ms and 24 ms; bitmap uploads stayed below 1 ms. This supports worker-pool starvation as a reproducible contributor: redirected FFmpeg streams use synchronous Windows handles despite asynchronous read calls. It does not establish the cause of an uncaptured multi-second pause on other footage or hardware; use the live stage history to attribute that pause.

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
