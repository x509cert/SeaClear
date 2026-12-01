# How it works screenshots

The **How SeaClear works** guide (the link on the start screen, or **F1**) shows these images. Until a file exists, its slot shows a placeholder describing it. Save the images here as PNG (JPEG also works) with exactly these names. The build copies them beside `SeaClear.exe` in `Help\`. You can also drop them straight into that folder and reopen the guide without rebuilding.

| File | Where it appears | What to capture | Size |
| --- | --- | --- | --- |
| `workflow.png` | Workflow at a glance, above the annotated overview | End-to-end workflow diagram covering folder opening, culling, editing, review actions, and optional YouTube uploads. Hidden when the image is unavailable. | Keep the original resolution |
| `00-overview-annotated.png` | Banner at the top | Annotated overview with arrows identifying comparison, RGB balance, timeline, review actions, and the queue. Keep `00-overview.png` as the unannotated source. | Keep the original resolution |
| `01-auto-correction.png` | Step 1, Check the automatic correction | A typical blue-green photo in Split view: the original on the left, the Auto RGB result on the right. | 1600 × 900 px or larger (16:9) |
| `02-rgb-balance.png` | Step 2, Balance the RGB channels gently | A close crop of the corrected RGB parade, original outline, and RGB gain sliders. | Portrait crop; keep the original resolution |
| `03-fine-tune.png` | Step 3, Fine-tune only if it needs it | The Adjustments pane with RGB gain expanded beside part of the preview, ideally mid-adjustment. | 1600 × 900 px or larger (16:9) |
| `04-decide.png` | Step 4, Decide and move on | Video information, timeline, trim buttons, playback, correction keyframes, and review actions. Shown full-width below the explanation. | Wide toolbar crop; keep the original resolution |
| `05-starred.png` | Step 5, Come back to the best shots | The View Starred window showing several starred photos and videos. | 1600 × 900 px or larger (16:9) |

For the sharpest result, capture at a display scale of 150% or more and don't resize the images yourself. The guide decodes each file at full resolution and scales it down with high-quality filtering. Images keep their aspect ratio, so other shapes still work, but the sizes above fit the layout best.
