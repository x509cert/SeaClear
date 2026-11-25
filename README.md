# SeaClear

**Spend less time correcting dive footage and more time enjoying what you captured.**

## Why I built it

I developed SeaClear to work through a dive's photos and videos quickly, without turning every image or clip into a long editing project. Underwater footage often needs color correction, but getting a useful result should not require starting from scratch on every asset.

The workflow is simple: open your dive folder, review the automatic correction, tweak it if needed, save or keep the original, and move on. Photos and videos live in the same review queue, so you can work through the whole dive rather than switching tools for each type of media.

Basic color correction is deliberately easy. SeaClear analyzes each asset when it opens and applies **Auto RGB** to establish a baseline that is usually a good starting point. For video, that initial analysis uses the first frame; **Analyze clip** can adapt the correction across the rest of the footage.

You stay in control: adjust the red, green, and blue channels when the baseline needs a little help, or use the dive-specific controls for more difficult shots. The goal is to get a bunch of pictures and videos looking good quickly, not to make every edit complicated.

## A workflow built around a dive

Open a folder or drop it onto SeaClear, then use the thumbnail ribbon or **Left / Right** to move through its photos and videos. Check the original beside the corrected image, make only the changes the shot needs, and use **Save edited**, **Keep original**, or **Delete** to finish reviewing it and advance.

Use the mouse wheel or two-finger trackpad scrolling over the ribbon to browse thumbnails without opening files. Click a thumbnail to open it; **Left / Right** opens the previous or next file and keeps its thumbnail visible. Scrolling works with the ribbon docked or floating.

**Save edited** can archive the unchanged source after saving successfully, or leave you editing the same asset. **Keep original** moves an already-good shot into its own folder, and **Delete** sends an unwanted source to the Windows Recycle Bin. This keeps the remaining review queue focused on what still needs attention.

## Top 19 features

- **One folder, photos and videos together.** Browse a dive's supported images and clips in a thumbnail ribbon, with keyboard navigation and drag-and-drop opening. Hover over another photo for a larger preview without disturbing your current edit. This is great for seeing which image is the best out of, say, 4 similar shots of the same shark!

- **Automatic baseline correction.** Auto RGB analyzes the asset and fits each channel's gain and luminosity when it opens, giving you a useful starting point without automatically applying extra underwater effects. Run it again after changing other controls, or on a different video frame.

- **Direct red, green, and blue control.** Fine-tune channel gains and luminosities independently when the automatic result needs adjustment. Use sliders, exact numeric entry, or Shift for smaller changes.

- **Linked RGB adjustments.** Link the gain or luminosity sliders to move all three channels together while preserving their offsets. This makes broad changes quicker without throwing away your channel balance.

- **Pick neutral white balance.** Click something that should be white or gray, such as sand, a tank, or a slate, to rebalance the RGB gains. It is a quick alternative to adjusting all three channels by eye.

- **Dive-aware recovery controls.** Use depth, blue or green water, subject distance, and dive-light or strobe contribution to guide optional underwater color recovery. Depth can be displayed in meters or feet. This is a useful starting point.

- **Help for weak or missing red.** Apply Red Filter can estimate missing red from green and blue detail, with a choice of which channel contributes more. It is an adjustable approximation, not recovery of color information the camera never captured.

- **Everyday color and tone tools.** Adjust warmth, tint, saturation, exposure, contrast, haze reduction, and highlight protection. Rotate photos and videos in 90-degree steps without changing the source pixels.

- **Live original-versus-edited comparison.** Check the untouched source beside the correction, or switch between original and edited full-frame views. Video comparisons stay on the same frame so you judge the correction rather than a change in the scene.

- **RGB parade, histogram, and clipping warnings.** Inspect channel balance, shadows, and highlights while editing or playing footage. White exclamation marks identify sustained clipping or overexposure in individual channels and fade after the condition clears.

- **Pixel-level inspection.** Hover over a photo or video to compare original and corrected RGB values and luminosity at the same point. Hold Shift to average a small area instead of sampling one pixel.

- **Correction keyframes for changing conditions.** Depth, lighting, and camera white balance can change during a single clip, so a correction that works at the start may be wrong later. Keyframes save corrections at chosen moments and blend numeric settings between them, letting the color follow the dive instead of forcing one setting onto the whole video.

- **Analyze clip for automatic video keyframes.** Analyze clip samples the retained footage, fits Auto RGB over time, and creates correction keyframes where they are needed. It helps handle changing conditions without manually correcting every frame, and you can fine-tune its result afterward.

- **Non-destructive video trimming.** Cut unwanted material from the beginning or end on the timeline and review the retained section before saving. Export includes only that range, with its matching audio, while the source stays unmodified.

- **Save, sort, and move on.** Save edited versions into `Corrected`, optionally archive unchanged sources into `Original`, or move already-good files into `Unchanged`. Versioned output names avoid replacing earlier edits, and unwanted originals go to the Recycle Bin.

- **Session file activity.** **Activity** lists every file saved, moved, or recycled since SeaClear started, newest first, with a thumbnail. View any of them in a small window, reload one for further editing, recycle it, or show it in File Explorer.

- **Fullscreen review.** Inspect photos or play video against a distraction-free black background, with original/edited switching. Fullscreen photos support Left/Right navigation and Delete-to-Recycle-Bin, with protection against deleting multiple files by holding the key.

- **Photo and video export choices.** Export full-resolution JPEG or PNG photos and videos in H.264, HEVC, or lossless RGB, with source-size and smaller video presets. Video exports retain matching audio, can fade in and out from black and silence, and offer verification options; available hardware acceleration can help with processing and encoding.

- **Restoration outlook before you spend time editing.** See an estimated restoration likelihood and the channel findings behind it, colored green for 75-100%, yellow for 34-74%, and red for 33% or less. This is a statistical guide, not a guarantee or a judgment of focus, composition, or subject quality.

- **AI-ready advice with your actual settings.** Generate a prompt containing the original preview, RGB parade, measured statistics, and SeaClear controls, then copy it into your chosen image-capable AI tool. The instructions live in an editable `LlmPrompt.md` beside the application, so you can customize them without rebuilding.

## Get started

SeaClear is a **Windows desktop application** (tested on Windows 11). For a portable download, choose `SeaClear-win-x64.zip` for Intel/AMD PCs or `SeaClear-win-arm64.zip` for ARM64 PCs, extract the **entire ZIP**, and double-click `SeaClear.exe`. Keep the extracted files together. These bundles include the .NET desktop runtime and native FFmpeg video tools: no installer, administrator access, separate downloads, or internet connection is needed to run them.

### Build from source

Install the .NET 10 SDK with Windows desktop support, then run this from the repository folder:

```powershell
.\build.ps1 -Setup -Run
```

The first `-Setup` run downloads portable FFmpeg tools for video support. For photo-only use, or once the video tools are available:

```powershell
.\build.ps1 -Run
```

To create **both** portable ZIPs in `artifacts`:

```powershell
.\build.ps1 -Bundle
```

Bundling downloads missing video tools automatically and publishes a self-contained app for each CPU architecture. Internet access is required on the build machine to restore dependencies and download missing tools, not on the recipient's PC.

## Keep expectations realistic

SeaClear processes media locally and does not upload it to an AI service; copying a prompt into an external tool is your choice. Edits do not overwrite source pixels, but review actions can move originals or send them to the Recycle Bin.

Underwater correction cannot recover color or detail that was never recorded. SeaClear currently processes 8-bit SDR imagery, not HDR, and it does not provide RAW/HEIC photo import, local masks, backscatter removal, or saved editing projects. Video keyframes are session edits, so export your result before moving on.

Detailed controls, build instructions, implementation notes, and verification guidance are preserved in [TechnicalDetails.md](TechnicalDetails.md). The historical C++ implementation remains archived in `archive\cpp`; active development targets the C# / WPF application.
