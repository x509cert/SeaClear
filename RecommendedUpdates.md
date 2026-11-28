# Recommended updates: faster review of large folders

These ideas would make it quicker to work through dozens or hundreds of dive photos and videos. They are ranked by how much time they are likely to save compared with the work needed to build them. Time saved and build effort are rough estimates.

| Rank | Idea | What it does | Time saved | Build effort |
|---|---|---|---|---|
| 1 | Copy/paste correction | `Ctrl+Shift+C` and `Ctrl+Shift+V` copy one item's correction onto another | High | Low |
| 2 | Carry corrections forward | The next item opens with the previous correction instead of Auto RGB only | High | Low |
| 3 | Background video export | **Save edited** adds a video to a queue and the next item opens immediately | High (videos) | Medium |
| 4 | Preload the next item | The next item is decoded, and its Auto RGB is ready, before you click Next | Medium | Medium |
| 5 | Undo last review action | Brings back the last item you deleted or moved | Medium (fewer mistakes) | Low |
| 6 | Quick cull pass | A first pass where one key keeps or rejects each item; then you edit only the keepers | Medium–High | Medium |
| 7 | Multi-select in the file ribbon | Delete, keep, or apply a correction and save across several items at once | High | Medium–High |
| 8 | Group bursts | Shots taken seconds apart are grouped so one correction covers them | Medium | Medium–High |
| — | Dive-site presets | Save and reuse corrections for each dive site | Low–Medium | Low |
| — | Resume folder progress | Reopening a partly reviewed folder starts where you stopped | Low–Medium | Low |

Suggested first set: 1, 3, and 4.

**Status:** items 1–5 and 8 are implemented. See "Faster folder review" in `TechnicalDetails.md`. Differences from the plans below:

- Carry forward is the **Use for next items** checkbox above Adjustments.
- Background export applies to videos saved with **Archive and move on**. Photos and **Continue editing** saves stay in the foreground.
- Undo covers up to 50 review actions in the session, not just the last one.
- Bursts are photos with EXIF capture times at most 5 seconds apart. They have colored ribbon borders, a **BURST i/n** badge, and a **View burst** window. The window shows the whole burst with the current correction and saves it in one step. Deleting a whole burst at once is not implemented.

## Details

### 1. Copy/paste correction

Photos from the same dive, depth, and light usually need nearly the same correction. Copy takes the current `CorrectionSettings`. Paste applies them to the current item, replacing its Auto RGB result. Rotation, trims, and keyframes are not copied. A paste should be undoable by the existing `Ctrl+Z`, which restores the loaded Auto RGB correction.

### 2. Carry corrections forward

This is an opt-in setting, for example **Keep correction for next item**. When it is on, a successful open applies the previous item's correction instead of neutral plus Auto RGB. When it is off, current behavior stays the same: a successful open starts neutral and applies Auto RGB only.

### 3. Background video export

Video exports take the longest. **Save edited** would queue the export and immediately open the next item. The source moves to `Original` only after its export succeeds. The activity log shows queued, running, finished, and failed exports. Closing the app with unfinished exports asks for confirmation.

### 4. Preload the next item

While you review one item, the next one in the folder is decoded at preview size and its Auto RGB is calculated. Opening it then shows the preview immediately. Preloading must be cancelled when you choose a different item, and its result must be discarded if that item changed.

### 5. Undo last review action

The shortcut could be `Ctrl+Shift+Z`, because `Ctrl+Z` already restores the loaded Auto RGB correction. Undo moves a file back from `Corrected`, `Unchanged`, or `Original`, or restores it from the Recycle Bin, and reopens it.

### 6. Quick cull pass

A review mode that shows each item full size. One key keeps an item and another rejects it, with no correction work. Rejected items go to the Recycle Bin, or to a review list for confirmation first. Afterwards, the folder contains only the keepers to edit.

### 7. Multi-select in the file ribbon

`Ctrl`+click and `Shift`+click select several items. Actions apply to the whole selection: **Delete**, **Keep original**, or **Apply current correction and save**. Saves use the existing versioned, non-overwriting file names and archive each source only after it saves successfully.

### 8. Group bursts

Items whose capture times are within a few seconds of each other are grouped in the ribbon. One correction can then apply to the whole group, and the group can be saved or deleted together.

### Dive-site presets

Save named corrections such as "Blue Hole, 20 m" and apply them with one click or a number key.

### Resume folder progress

Remember the last item reviewed in each folder. When you reopen a folder, SeaClear selects that item instead of the first one.
