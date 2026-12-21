# SeaClear

**Spend less time correcting dive footage and more time enjoying what you captured.**

## Why I built it

I developed SeaClear to work through a dive's photos and videos quickly, without turning every image or clip into a long editing project. Underwater footage often needs color correction, but getting a useful result should not require starting from scratch on every asset.

The workflow is simple: open your dive folder, review the automatic correction, tweak it if needed, save or keep the original, and move on. Photos and videos live in the same review queue, so you can work through the whole dive rather than switching tools for each type of media.

Basic color correction is deliberately easy. SeaClear analyzes each asset when it opens and applies **Auto RGB** to establish a baseline that is usually a good starting point. For video, that initial analysis uses the first frame; correction keyframes let you adjust the color as conditions change.

You stay in control: adjust the red, green, and blue channels when the baseline needs a little help, or use the dive-specific controls for more difficult shots. The goal is to get a bunch of pictures and videos looking good quickly, not to make every edit complicated.

## A workflow built around a dive

New to SeaClear? Click **See how it works** on the start screen, or press **F1**, for a short illustrated guide to the whole flow.

Open a folder or drop it onto SeaClear, then use the thumbnail ribbon or **Left / Right** to move through its photos and videos. Check the original beside the corrected image, make only the changes the shot needs, and use **Save edited**, **Keep original**, or **Delete** to finish reviewing it and advance.

Use the mouse wheel or two-finger trackpad scrolling over the ribbon to browse thumbnails without opening files. Click a thumbnail to open it; **Left / Right** opens the previous or next file and keeps its thumbnail visible. Scrolling works with the ribbon docked or floating.

Click **?** at the left of the ribbon for a quick guide to color controls, video trims, and what each file action keeps. Press **Esc** to close it.

**Save edited** writes `Reef.corrected.jpg` beside the source. **Mark as processed and move on** renames the unchanged source `Reef.original.jpg` after the save succeeds. **Continue editing** leaves the source name and adjustments alone. **Keep original** renames an already-good shot `Reef.approved.jpg` without changing its contents. Video names include the actual resolution, for example `Reef.1080p.corrected.mp4` or `Reef.2160p.approved.mov`. If a name is taken, SeaClear adds a number, such as `Reef (1).corrected.jpg`.

The bottom ribbon hides processed files by default. Select **Show processed** beside **Photos** and **Videos** to include corrected copies, their originals, and approved shots. **Delete** sends the selected file to the Windows Recycle Bin. **Undo** (**Ctrl+Shift+Z**) reverses the last review action and reopens the item.

For a video, click **Save still...** at the frame you want. Choose **Original** for `Reef.original.png` or **Color corrected** for `Reef.corrected.png` with the displayed corrections and rotation. Both save a full-resolution PNG beside the video. The video stays open and unchanged. The dialog shows the source frame's resolution, color depth, and pixel format, plus each PNG's resolution and color depth (8 bits per channel RGBA, 32-bit). SeaClear reads video frames at 8 bits per channel, so the dialog warns when a deeper source, such as 10-bit video, will be saved at 8 bits.

To get through a large folder faster:

- **Copy** (**Ctrl+Shift+C**) and **Paste** (**Ctrl+Shift+V**), above Adjustments, apply one item's correction to another. Tick **Use for next items** to open each following item with the current correction instead of Auto RGB.
- SeaClear prepares the next item in the ribbon while you review the current one, so it usually opens at once.
- Saving a video with **Mark as processed and move on** encodes it in the background. The next item opens immediately, and the status bar shows progress with a **Cancel background** button. **Export queue** in the status bar opens or closes a list of each pending job with its opening frame, file name, duration, and progress. Closing SeaClear while exports are pending shows the same list and asks before canceling them.
- Photos taken up to 5 seconds apart form a **burst**. Burst thumbnails share an amber or purple border and a **BURST i/n** badge. **View burst** shows the whole burst side by side with the current correction and can save them all in one step.
- Press **S**, or click the star above the preview, to star the best shots as you go. Starred thumbnails show a gold ★. **★ View Starred** in the header (**Ctrl+Shift+F**) lists every starred photo and video in the folder and its subfolders, so you can come back to them after a dive. A star follows the file when you save or keep it. Stars are stored in a small hidden file in each folder, and your photos and videos are never changed.

## Top 20 features

- **One folder, photos and videos together.** Browse a dive's supported images and clips in a thumbnail ribbon, with keyboard navigation and drag-and-drop opening. Hover over another item of the same type (a photo while editing a photo, or a video while editing a video) for a larger preview without disturbing your current edit. This is great for seeing which image is the best out of, say, 4 similar shots of the same shark!

- **Automatic baseline correction.** Auto RGB analyzes the asset and fits each channel's gain and luminosity when it opens, giving you a useful starting point without automatically applying extra underwater effects. Run it again after changing other controls, or on a different video frame. For a stronger start, click a **Scene** preset (Deep blue, Blue water, Reef, Close-up / night, Green water, or Shallow / hazy): it sets the underwater controls for that kind of dive and then runs Auto RGB, as one edit that **Ctrl+Z** reverts. SeaClear highlights the preset its color measurements suggest and labels ribbon thumbnails with it, but never applies one by itself. If a result looks overdone, lower **Correction amount (%)** to blend the whole correction back toward the original.

- **Direct red, green, and blue control.** Fine-tune channel gains and luminosities independently when the automatic result needs adjustment. Use sliders, exact numeric entry, or Shift for smaller changes.

- **Linked RGB adjustments.** Link the gain or luminosity sliders to move all three channels together while preserving their offsets. This makes broad changes quicker without throwing away your channel balance.

- **Pick neutral white balance.** Click something that should be white or gray, such as sand, a tank, or a slate, to rebalance the RGB gains. It is a quick alternative to adjusting all three channels by eye.

- **Dive-aware recovery controls.** Use depth and blue or green water to guide optional underwater color recovery; the **Close-up / night** scene accounts for a dive light or strobe. Depth can be displayed in meters or feet. This is a useful starting point.

- **Help for weak or missing red.** Apply Red Filter can estimate missing red from green and blue detail, weighted by water type. It is an adjustable approximation, not recovery of color information the camera never captured. **Keep water blue** fades the estimate out in open water, so the background stays blue instead of turning purple while subjects still gain red.

- **Compare recovery options.** Click the **almost no red** warning to see Auto RGB, Gentle red, Stronger red with Keep water blue, and Black and white. For video, SeaClear pauses on the current frame. Click a preview to replace the current correction, or cancel to keep it. **Ctrl+Z** undoes the choice.

- **Everyday color and tone tools.** Adjust warmth, tint, saturation, exposure, contrast, haze reduction, and highlight protection. For a dark foreground against bright water, try **Advanced > Quick adjustments > Lift shadows (%)**. It brightens dark areas and reduces color speckles there. Rotate photos and videos in 90-degree steps without changing the source pixels.

- **Live original-versus-edited comparison.** Check the untouched source beside the correction, or switch between original and edited full-frame views. Video comparisons stay on the same frame so you judge the correction rather than a change in the scene.

- **RGB parade, histogram, and clipping warnings.** A band above each affected channel identifies sustained highlight problems without covering the trace. **CLIP** means the channel has reached 255; **HIGH** means Protect highlights is compressing overexposed values. The band fades when the condition clears.

- **Check what the edit clips.** Click **Show clipping** beside **View** above the preview. Amber warns of high exposure, even when **Protect highlights** keeps the image below pure white. Red marks newly clipped highlights and blue marks newly clipped shadows. Click again to hide it. For a quick check, hold **J** in the editor or fullscreen. The overlay never appears in saved files.

- **Pixel-level inspection.** Hover over a photo or video to compare original and corrected RGB values and luminosity at the same point. Hold Shift to average a small area instead of sampling one pixel. To hide the popup in both the editor and fullscreen, clear **Configure > General > Show pixel inspector on hover** and select **Save general preferences**.

- **Correction keyframes for changing conditions.** Depth, lighting, and camera white balance can change during a single clip, so a correction that works at the start may be wrong later. Keyframes save corrections at chosen moments and blend numeric settings between them, letting the color follow the dive instead of forcing one setting onto the whole video. Manual controls are hidden by default. To show them, select **Configure > General > Show keyframe options**, then **Save general preferences**. Hiding the controls does not hide timeline markers or disable corrections created by Match color or other tools.

- **Match video color to a reference frame.** For a clip that shifts from green to blue, pause on a blue frame you like and open the small **Match color...** action beside the main save/keep commands. Choose **Use this frame as reference**, then **Match clip**. SeaClear creates editable correction keyframes automatically. Adjust **Strength** to compare without reanalyzing; 0% restores your pre-match edits.

- **Non-destructive video trimming.** Pause on a frame and click **Set start** or **Set end** beside the timeline (or press **[** / **]**). The range summary shows the start, end, and duration you are keeping. Export includes only that range, with its matching audio, while the source stays unmodified.

- **Save, sort, and move on.** Keep edits, originals, and approved files together in one folder. Show or hide processed files in the ribbon without moving them.

- **Session file activity.** **Activity** lists every file saved, moved, or recycled since SeaClear started, newest first, with a thumbnail. View any of them in a small window, reload one for further editing, recycle it, or show it in File Explorer.

- **Fullscreen review.** Inspect photos or play video against a distraction-free black background, with original/edited switching. Fullscreen photos support Left/Right navigation and Delete-to-Recycle-Bin, with protection against deleting multiple files by holding the key.

- **Photo and video export choices.** Export full-resolution JPEG or PNG photos and videos in H.264, HEVC, or lossless RGB, with source-size and smaller video presets. Video exports retain matching audio, can fade in and out from black and silence, and check stream metadata before saving; available hardware acceleration can help with processing and encoding.

- **AI-ready advice with your actual settings.** Open **AI > Restore > Restoration Advice** in the header to see the original preview and its RGB parade immediately. Enter optional details, then choose **Build prompt** to gather and copy the original preview, RGB parade, measured statistics, and SeaClear controls without an API call. **Get Restoration Advice** builds and sends them to your configured LLM, relying on the LLM itself to judge recovery potential and recommend steps. No prompt is built, copied, or sent just by opening the dialog. The instructions live in an editable `LlmPrompt.md` beside the application, so you can customize them without rebuilding.

- **AI photo balance (photos only).** Choose **AI > Restore > AI photo balance**. Set the depth and ocean conditions or leave them unknown. Choose a provider and image model, then send. Compare the result with **Original** and **Current SeaClear edit**; AI can change details as well as colors. To try another model, select it and click **Retry with selected model**. The previous result stays on screen until another succeeds. **Save AI copy & next** saves an `.ai.corrected.png` beside the source and advances to the next source photo. **Save AI copy & open** opens the approved PNG without another correction. The original stays untouched. Click **AI ✓** on a source thumbnail to open one of its saved versions. To customize the prompt, edit [PhotoRebalancePrompt.md](src/DiveClear.App/PhotoRebalancePrompt.md) beside `SeaClear.exe` and click **Reload prompt**.

- **Identify Marine Life.** **Identify Marine Life** in the **AI** box (**Ctrl+Shift+I**) asks where you took the shot, then sends the full prompt and corrected photo or displayed video still to your chosen AI provider. The reply identifies visible organisms and gives their positions and approximate bounding boxes. Without a configured LLM, or if you opt out, copy the prompt and image into an AI chat instead. Edit `MarineLifePrompt.md` beside the application to change the wording.

- **All the metadata in one place.** The page icon above the preview (**Ctrl+Shift+M**) lists every EXIF, GPS, XMP, and IPTC field of a photo, or every container, stream, and tag of a video, in collapsible sections with a filter and copy.

## Get started

For an ARM64 phone running Android 11 or newer, see [SeaClear Pocket: install the test APK](Mobile/Android/README.md). Pocket reviews one folder offline; it does not require the Windows editor.

SeaClear is a **Windows desktop application** (tested on Windows 11). For a portable download, choose `SeaClear-win-x64.zip` for Intel/AMD PCs or `SeaClear-win-arm64.zip` for ARM64 PCs, extract the **entire ZIP**, and double-click `SeaClear.exe`. Keep the extracted files together. These bundles include the .NET desktop runtime and native FFmpeg video tools: no installer, administrator access, separate downloads, or internet connection is needed to run them.

### Optional LLM connection setup

The **Scene** section at the top of the adjustment pane is always visible. It holds the six scene presets, the suggested scene for the open item, and **Correction amount (%)**. **Channel controls: gain (%)** and **Advanced** start collapsed in a new workspace. **Pick neutral** and **Auto RGB** remain visible above the hidden gain sliders. Click **Advanced** to show or hide **Quick adjustments**, **Underwater recovery**, and **RGB channel luminosity (%)**. Closing it keeps your edits and remembers which sections were open. Gain fields always display editable percentages; original-to-edited channel averages are available under **Measured changes** in **Diagnostics** (Alt+D), not in the adjustment pane. Section expansion and the collapsible scopes are remembered between sessions, except **Advanced**, which always starts collapsed.

For a larger preview, choose **Panels > Controls > Hide**. For video, a small playback bar appears centered just above the preview. Drag its left grip to move it. The triangle plays the clip; the square stops it on the current frame. Choose **Show** to restore the full controls, or **Float** to move the timeline and review buttons into a separate window. **Dock** or closing that window returns them below the preview.

Drag across a video, or along its timeline, to scrub. The picture follows the pointer, using small frames that SeaClear decodes in the background after the video opens. When you stop, the exact full-quality frame replaces them.

**Find the cut.** Use **comma** or **period** to step one source frame back or forward, then **[** and **]** to keep the first and last frames you want.

Click the folder path beneath the filename to open it in File Explorer with the current photo or video selected.

Click the **View** button above the preview to switch views. Each click moves to the next view: **Side by side** (both full images), **Split slider** (a draggable divider across the same photo or video frame), **Original**, **Color corrected**, and then back to **Side by side**. The button shows the current view, and media opens in **Side by side**. In **Split slider**, the pointer changes to a double-bar cursor with arrows and the divider brightens when you can grab it, so dragging it never scrubs the video. The toggle above the scope switches between **RGB parade** and **Histogram**.

**Undo edit** (**Ctrl+Z**) and **Redo** (**Ctrl+Y**) recover correction, rotation, trim, and keyframe edits; one adjustment slider drag is one action. Moving the comparison divider does not change an edit or export. **Restore starting correction** reapplies the opening correction without changing rotation or trims. **Reset all edits** asks before clearing everything. **Undo file action** (**Ctrl+Shift+Z**) remains separate.

If you exit or switch files with unsaved edits, SeaClear lists what would be lost, including adjustment values, rotation, video trims, and correction keyframes. Choose **Keep editing** to stay on the current item. Playing or scrubbing a clip, changing the preview, and the automatic opening correction do not count as edits. To turn the warning off, clear **Warn before leaving a photo or video with unsaved edits** in **Configure > General** and select **Save general preferences**.

To choose how SeaClear encodes exported videos, open **Configure > General > Video export encoder** and select **Save general preferences** after choosing. **Hardware** is the default and usually finishes faster. **Software** takes longer but can retain more detail in compressed footage. This choice does not change the preview or color correction.

After opening a folder, SeaClear remembers up to five **Recent folders** and scans photos in the background for possible blur. Findings appear as a **Review blurry photos** count without interrupting editing. Click to open the review dialog, adjust **Sensitivity**, and deliberately select photos before recycling them; none start checked.

During folder review, click **Save & next** or press **Ctrl+Enter** to quick-save with default naming, mark the source as processed, and move on without opening the Save dialog. **Save edited** still offers naming and export options. The screen confirms completed actions. A starting-state label identifies Auto RGB or a carried correction, and an amber notice highlights carry-forward mode. After the last item, a **Folder complete!** card shows counts and actions for YouTube, the media folder, Activity, or another folder.

Open **Configure > AI Provider** (**Ctrl+Shift+K**) and select a provider. You can always paste an API key. The browser options work as follows:

| Provider | How to connect |
| --- | --- |
| OpenAI | **Continue with ChatGPT** authorizes an eligible ChatGPT plan for requests from SeaClear. If OpenAI says a required permission is unavailable, cancel sign-in and select another workspace. For a Business workspace, ask your admin whether the app may use the plan. Alternatively, enter an OpenAI Platform API key under **Access key**. API billing is separate. |
| Anthropic | Choose **Sign in with browser**, then select your Claude Console workspace in your default browser. On first use SeaClear downloads and verifies [Anthropic's Windows sign-in helper](https://github.com/anthropics/anthropic-cli/releases). Choose **Save settings** to keep the connection. This uses API billing, not a Claude.ai subscription. You can also enter an API key. |
| Google Gemini | **Choose OAuth file and sign in...** opens a file picker for your Google Cloud project's [Desktop OAuth client JSON](https://ai.google.dev/gemini-api/docs/oauth), then opens your browser. Enable the Generative Language API and configure the consent screen first. To skip this setup, enter a Gemini API key instead. YouTube sign-in is separate. |
| xAI | **Open xAI API keys** opens the developer console. Create a key, then paste it into SeaClear. Signing in to the console alone does not authorize Grok requests. |

Signing in does not send a photo. **Save settings** keeps your connection choice without changing the default provider. **Make Default** also selects this provider for Critique, Restoration and Marine Life. **Disconnect** removes the selected browser connection from SeaClear and makes the API-key field available again. For Google, revoke access in your Google account if you also want to invalidate the grant.

Open **Model ID** to fetch the model list for a saved connection on first use. In **AI photo balance**, open **Image model** to see that provider's recognized photo-editing models, or type an image model ID for this photo. Both pickers use the same local cache. **Update Models** at the top of **Configure > AI Provider** refreshes all saved connections without changing your settings or sending a photo. This shared control applies to every provider, not just the selected one. If a provider is offline, its previous list remains available. A listing does not guarantee access to image editing.

The shared status names each provider as loading begins and reports any providers skipped because they are not configured. **Model ID** keeps the full returned catalog, including text and other models, and places known image-generation/editing families first with an **Image model** badge. Provider ordering is preserved within each group. This badge does not mean every other model lacks image input support.

Each model also shows its provider-supplied creation/release date, image-input support, input/context limit, and retirement warning when available. Hover for output limits, version, supported methods, catalog refresh time, and provider-listed text-token prices where supplied. **Model date not supplied** means the provider omitted it; the catalog refresh date is separate and neither is a training-data cutoff. **Update Models** also refreshes this cached metadata without changing your selection.

Choose **AI > Critique** for an underwater photographer's advice on composition, light, editing and your next dive. Preview the edited photo or choose **Frames to send** for a video (1–20, default 20 or all available if fewer). The frame selected when you opened Critique is highlighted and counts toward the total. Frames are sent in chronological order. Add an optional goal or question, then choose **Get critique**. The progress bar tracks upload and shows when SeaClear is waiting for the reply. **Copy prompt** works without an API call. Critique never changes your edits. Customize the advice in `UnderwaterCritique.md` beside `SeaClear.exe`.

When **Restoration Advice** returns valid SeaClear settings, click **Apply** to review the numbered steps and the values for the photo or each video keyframe. **OK** applies them as one edit. **Cancel** leaves the editor unchanged, and **Ctrl+Z** undoes the whole restoration.

While SeaClear is identifying marine life, requesting restoration advice, or recoloring a photo, the action button changes to **Cancel**. Click it or press **Esc** to stop waiting and keep the dialog open. SeaClear ignores late replies and saves nothing. Canceling cannot recall an image already sent to a provider.

The provider names are disabled while SeaClear waits for browser sign-in. If you close the browser tab or want to switch providers, click **Cancel sign-in** in SeaClear or press **Esc**. To erase a provider's API key and all its local sign-ins, choose **Remove credentials** and confirm. Removal takes effect immediately and leaves the model, default provider, other providers, and YouTube settings unchanged. It does not revoke keys or grants at the provider.

The **YouTube** tab holds your Google OAuth Desktop App Client ID and Secret, Google sign-in/sign-out, and trip defaults for description, tags, and visibility. **Save YouTube settings** saves these independently of LLM edits; secrets and refresh tokens remain encrypted. Export and queue dialogs contain no account configuration.

After a video finishes exporting (foreground or background) or you click **Keep original** on a video, **YouTube queue** appears in the bottom status bar and on each exported/kept video card in **Activity** (`Ctrl+Shift+A`). **Keep & YouTube (Shift+Space)** appears only for videos when your Google OAuth Client ID and Secret are configured; it renames the unchanged video `.approved` and adds a local draft without uploading. **Add to YouTube queue after export** in **Save edited** also creates a draft, not an upload.

Open **YouTube queue**, pick a video from the dropdown, and fill in its title, description, tags, visibility, and made-for-kids setting. **Trip defaults** saved in **Configure > YouTube** pre-fill new drafts; **Save details** keeps an individual draft for later in this SeaClear session. Nothing is sent to YouTube until you sign in and click **Upload selected video** for that item. Approved uploads continue if you close the queue window, warn before exiting SeaClear while unfinished, and mark uploaded clips with **YouTube ✓** in **Activity**. Drafts and their saved details are session-only and are not retained after closing SeaClear.

After each successful upload, SeaClear copies its submitted heading (title), description, and YouTube URL to the clipboard and confirms the copy in the queue and status bar, even if the queue window was closed. For multiple uploads, the clipboard contains the most recently completed video's details. Use **Copy Link and Description** or **Copy Heading, Link and Description** on an uploaded item to copy it again; if the clipboard is busy, the upload remains successful and SeaClear reports that copying needs to be retried.

**Test connection** sends a short message and displays the reply. It includes the 512x512 SeaClear PNG icon by default; uncheck **Use Image** for a text-only test. Connection tests never send your photos or videos. **Identify Marine Life** and **Restoration Advice** use your saved default provider, model and credentials. Both offer **Copy/paste details instead** without making an API call. Opening either dialog does not send an API request. Click **Get Restoration Advice** to send Restoration's complete prompt and labeled images A + B. Its preview omits the labels. Both dialogs have collapsible prompt details and readable/raw response views. No editing settings are applied automatically.

**Record a Windows editing session:** Press **Ctrl+Shift+F9** to open setup at the top left of the current monitor. Choose silent video, the Windows default microphone, or a specific microphone. **Smooth** targets 30 fps at up to 720p. Choose **Balanced** (up to 1080p at 24 fps) for sharper text, or **Full detail** (screen resolution at 15 fps) for fine detail. Press **Ctrl+Shift+F9** again or click **Start recording**. For a voice-over, start speaking when **REC + MIC** appears.

Once recording starts, a single red **REC** badge stays pinned at the top left, even if you switch apps or minimize SeaClear. Press **Ctrl+Shift+F9** or click the badge to stop. The badge shows **Stopping...** while the MP4 finishes, then closes. Choose the filename and folder, or cancel to discard. SeaClear keeps the editor in frame behind dialogs. The badge, Configure, other apps, and Windows file pickers stay out of the video. In voice-over mode, the microphone stays on when you switch windows.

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

SeaClear's manual corrections and Auto RGB stay local. **Critique** sends the prompt and edited photo or sampled frames only when you select **Get critique**. It does not send the video file or audio. **AI photo balance** sends the original preview and displayed prompt only when you select **Send for color balance**. **Marine Life** uploads the current edited image and identification prompt only when you request identification with **Use configured LLM** enabled. The prompt includes the filename, typed location, capture date, and video still time, but not GPS tags or the source folder. You can use the clipboard instead. Edits do not overwrite source pixels, but review actions can move originals or send them to the Recycle Bin.

Underwater correction cannot recover color or detail that was never recorded. SeaClear currently processes 8-bit SDR imagery, not HDR, and it does not provide RAW/HEIC photo import, local masks, backscatter removal, or saved editing projects. Video keyframes are session edits, so export your result before moving on.

Detailed controls, build instructions, implementation notes, and verification guidance are preserved in [TechnicalDetails.md](TechnicalDetails.md). The historical C++ implementation remains archived in `archive\cpp`; active development targets the C# / WPF application.
