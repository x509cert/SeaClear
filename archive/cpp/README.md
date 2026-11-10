# SeaClear native C++23

Independent native Windows photo/video editor. The existing C# application and
its edits are preserved; all native source, resources and build configuration
live in this directory. No .NET runtime or garbage collector is used.

## Build and run

Requires Windows 10/11, Visual Studio 2022 C++ desktop tools with MSVC C++23
support, the Windows SDK, and CMake 3.28 or later. Select the MSVC ARM64/ARM64EC
build-tools component as well as x64 tools when building both targets.
ARM32, Win32 and ARM64EC application targets are not supported.

Run from the repository root:

```powershell
.\cpp\build.ps1 -Test -Run
.\cpp\build.ps1 -Architecture x64 -Test
.\cpp\build.ps1 -Architecture arm64
.\cpp\build.ps1 -Architecture All
```

`Auto` selects the native OS architecture. Builds are optimized Release builds;
outputs are `cpp\out\x64\Release\SeaClearCpp.exe` and
`cpp\out\arm64\Release\SeaClearCpp.exe`. Testing/running uses the native target,
which must be included. Desktop tests require an interactive Windows session.
The run command waits for the application to close.

Video requires an FFmpeg/ffprobe pair on PATH, in `tools\ffmpeg` beside the
executable, or in the repository's existing `tools\ffmpeg` directory. No video
tools are downloaded by this build script. To copy an existing distribution
and its license into the output:

```powershell
.\cpp\build.ps1 -VideoTools .\tools\ffmpeg -Test -Run
```

Use native ARM64 FFmpeg where available; Windows ARM64 can also run compatible
x64 tools through emulation. Codec support depends on that distribution.
Pass a photo, video or folder as the executable's first argument.

## Implementation and performance

Win32 controls provide the compact editor and floating adjustments window.
GDI+ handles photo decoding, orientation, supported color profiles and encoding.
Direct3D 11, DXGI flip-discard swap chains, Direct2D and DirectWrite handle
GPU presentation and comparison views; WARP provides a software fallback.
DirectDraw is deliberately not used.

Color correction remains CPU-based and uses the same linear-light processing,
gain/luminosity order, robust highlight fitting and soft highlight protection
as the managed editor. A shared SIMD interface selects SSE2 on x64 or NEON on
ARM64. x64 additionally selects AVX2 only after CPU and OS vector-state checks;
scalar fallback remains available. The AVX2 translation unit is isolated from
whole-program optimization so unsupported instructions cannot enter baseline
startup paths. C++23 does not yet provide standardized `std::simd`.

The worker reuses bounded source/display pools and shares immutable source
ownership with the UI and one-shot Auto RGB. Live decoding reuses frame storage;
Direct2D bitmaps and upload scratch buffers are reused, and frame-version
caching avoids uploading an unchanged frame on repaint. Requests coalesce,
continuous FFmpeg playback avoids decoder restarts at loop boundaries, and
late frames are skipped. Hidden scopes stop processing; live scopes are
throttled to about 15 Hz. This is not a claim that the entire UI is
allocation-free.

Files, processes, pipes, COM interfaces, graphics resources and worker lifetimes
use RAII. Cancellation terminates only owned decoder/encoder processes.
Exports use temporary files and atomically refuse an existing destination.
Corrected review completes saving before recycling the original; there is no
permanent-delete fallback.

Release enables `/O2 /Ob3 /Oi /Ot /Gy /Gw`, LTCG, dead-code elimination and
identical-code folding. `/fp:precise` intentionally preserves pixel rounding
rather than enabling unsafe fast-math reassociation. ASLR, DEP, control-flow
guard and compiler security checks remain enabled. The MSVC runtime is static.
MSVC 19.44 spells its C++23 language mode `/std:c++23preview`.

## Feature coverage

| Workflow | Native implementation |
|---|---|
| Photos | JPEG, PNG, TIFF, BMP; first frame; EXIF orientation; full-resolution JPEG/PNG export; PNG alpha |
| Video | Open/drop, autoplay, muted preview, continuous loops, play/pause, timeline and image scrubbing |
| Video detail | Maximum 640-pixel/30-fps live preview; maximum 1600-pixel paused preview; full-resolution export |
| Correction | Depth, blue/green water, strength, distance, dive light, warmth, tint, saturation, exposure, contrast, dehaze |
| RGB | Independent gain/luminosity, live-video Auto RGB, opt-in highlight protection |
| Controls | Compact sliders, click-to-position, double-click thumb to zero, shared ft/m depth/distance selector |
| Comparison | Original/edited, horizontal/vertical split, 90-degree rotation, independent fullscreen original toggle |
| Scopes | Rotated RGB parade, histogram, logarithmic/linear counts, transparent-pixel exclusion |
| Folders | Sorted cached thumbnails, independent Photos/Videos filters, navigation, collapsible horizontal ribbon |
| Panels | Collapsible, floating and redockable adjustments; independently collapsible ribbon |
| Review | Delete to Recycle Bin, byte-preserving Keep as-is, uniquely named Keep corrected, advance/clear queue |
| Export | Full-resolution correction and rotation; H.264/AAC video with first audio track, progress/cancellation |
| Diagnostics | Alt+D: memory, handles, GDI/USER resources, preview rate, processing time and SIMD backend |
| Metadata | Size, dimensions/bit depth and available camera/capture/exposure/aperture/ISO/focal-length information |

Keyboard shortcuts follow the managed editor: Ctrl+O, Ctrl+Shift+O,
Ctrl+Shift+S, Left/Right for media navigation, P for playback, F12/Escape for
fullscreen, and Del/Space/Enter for review outside input controls.
Ctrl+drag on the preview or ribbon navigates; dragging the image without Ctrl
scrubs and pauses video. Timeline seeking preserves playback mode.

### Deliberate differences and limits

- The native appearance is not pixel-identical to WPF. Diagnostics expose native
  resource usage rather than managed GC counters.
- Exports refuse **all** existing destination paths, including after an
  overwrite confirmation in the Windows save dialog. Choose a new filename.
- ICC conversion depends on GDI+ codec/profile support. Processing is 8-bit
  sRGB; output does not retain source ICC/EXIF/GPS metadata or explicitly embed
  an sRGB profile.
- Photos/videos are limited to 100 megapixels. RAW/HEIC, zoom/pan, edit history
  and presets remain outside the original application's feature set.
- Video is finite-duration local SDR, first video/audio streams, constant-rate
  output and CPU encoding. HDR PQ/HLG is rejected. Extra tracks, subtitles,
  chapters and source metadata are not preserved. H.264 may add one padding
  pixel per odd axis.
- Cross-compilation verifies ARM64 code generation/linking, not ARM64 runtime
  behavior or performance; execution still requires an ARM64 Windows machine.

## Verification

```powershell
.\cpp\build.ps1 -Architecture x64 -Test
.\cpp\out\x64\Release\SeaClearNativeTests.exe --benchmark
```

Tests cover scalar/SIMD equivalence, grading/Auto RGB, alpha, scopes, rotation,
cancellation, GDI+ codecs/ICC/Unicode paths, destination safety, Recycle Bin
behavior, FFmpeg video/audio export, pooled engine updates, failed opens,
loop timing, live Auto RGB and rapid seek-then-pause. Missing FFmpeg explicitly
skips video checks; install it for complete verification.

`--core-only`, `--media-only` and `--engine-only` select focused subsets.
The optional benchmark compares scalar, portable SIMD and available AVX2 on
the same deterministic 1600x900 input, with reusable output, warmups, checksums
and byte-exact comparisons. It is not a universal speed guarantee or a
cross-language performance comparison.

`SeaClearCpp.exe --self-test` exercises DirectX rendering and desktop
interactions using isolated generated fixtures and writes
`native-ui-smoke.log` beside the executable. CTest registers the four subsets.
Tests never operate on users' original media.
