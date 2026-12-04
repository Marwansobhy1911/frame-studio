# Frame Studio

Frame Studio prepares a batch of workshop or event photos for publication. Give it one frame, a set of photos and optional logos. It proposes a crop for each photo, shows the framed results together and lets you correct a single image before exporting the batch.

## Run the web edition

1. Download the repository ZIP and extract it, or clone the repository.
2. Open `FrameStudio.html` from the extracted folder in desktop Microsoft Edge. Keep `SubjectDetector.js` and `DetectorAssets.js` beside it. The subject detector loads on the first photo import.
3. Choose a frame and add photos. The app processes the images on your device and works offline. You can select photos while analysis runs. Batch review and export become available when analysis finishes.

Bring your own frame and photos. A transparent PNG with one enclosed opening gives the most predictable result. A frame with a solid center can also work. Use **Pick opening color** or **Draw rectangle** if automatic detection chooses the wrong area.

To open the current web edition in a dedicated app window on Windows, run these commands in PowerShell from the extracted folder.

```powershell
$edge = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe').'(default)'
$appUrl = ([Uri](Resolve-Path '.\FrameStudio.html').Path).AbsoluteUri
& $edge "--app=$appUrl"
```

## Review a batch

- **Photo fit → Auto** evaluates crops around detected people, faces and presentation screens. It allows extra room around subjects and can keep the whole photo when a safe trim is unclear. **Match each photo** adapts the frame to the result. Choose **Keep original orientation** for uniform canvas dimensions.
- **Review batch** shows the framed thumbnails. **Needs review only** filters for uncertain person detections, people close to an edge and enlarged crops. Faces in profile, raised hands and partly hidden people deserve a visual check.
- Select a thumbnail in the review grid, or choose **Edit crop on original** in the Photo inspector. Drag an edge to trim, drag the interior to move the crop, or use the arrow keys on a focused edge. **Apply crop** saves it for that photo. **Use Auto** returns that photo to automatic framing.
- Select **×** on a tray thumbnail to exclude it from export. **Undo remove** restores the most recently removed photo. Export before closing or refreshing the tab. The editing session lives in memory.

## Frame lettering, logos and badges

**Keep frame lettering upright** preserves the reading direction as the frame adapts to portrait or landscape photos. For a high camera angle, select the photo and use **Restore auto correction** when an estimate is available, or adjust rotation and perspective manually.

In **Logos**, use **All photos** to set up the batch and **This photo** for an exception. Drag an uploaded logo on the canvas or enter its coordinates. Set its size and choose a light, dark, transparent or automatic contrast background. To remove a local exception, select **Restore batch overlays on this photo**.

When Frame Studio detects a separate badge in the frame artwork, **Frame badge** lets you move it, change its scale, replace the text in English or Arabic, hide it or restore the original lettering. Expand **Badge at export size** to inspect readability. Captions fused into complex frame artwork may need editing in the source frame.

## Export

| Control | Result |
| --- | --- |
| **Export photos** | A single PNG or JPG downloads directly. A multi-photo batch downloads as `FrameStudio.zip`. |
| **Export to folder** | In browsers that offer folder access, pick a writable folder. Each completed image is written immediately, reducing memory use for large batches. |
| **Stop after current file** | Finishes the current image and keeps the completed portion of the batch. |

Output names use the photo name plus `_framed` and a numeric suffix for collisions. The canvas dimensions are displayed above the preview. PNG keeps transparency. JPG uses a white background for transparent pixels and 95% encoder quality. ZIP export uses memory for the batch and has a 4 GB archive limit.

## Windows desktop source

The repository also contains an earlier native Windows edition built with C#, WPF and GDI+. It supports frame opening detection, face-based framing, geometry adjustments, logo placement and batch export. Use the web edition for subject-aware crop suggestions, the batch review grid, draggable crop edges and per-photo overlay editing.

On x64 Windows with the .NET Framework 4.x compiler and WPF assemblies installed, run the following from the project folder in PowerShell.

```powershell
.\build.ps1
```

The script produces `FrameStudio.exe` in the project folder. Local builds are unsigned. On a machine that restricts unsigned applications, the offline web edition runs from its HTML entry point.

## Test the web edition

The [browser smoke test](tests/smoke.cjs) generates two photos, edits one crop and compares the PNGs inside the exported ZIP with their respective previews. This checks that an edit stays with the selected photo through export. The test can run from a fresh clone. Install Node.js and run the following from the project root.

```sh
npm install --no-save --package-lock=false playwright
npx playwright install chromium
node tests/smoke.cjs
```

Set `FRAME_STUDIO_BROWSER` to the absolute path of an existing compatible browser executable to use that browser for the test.

## License and bundled dependencies

Frame Studio's own code is available under the [MIT license](LICENSE). The offline detector assets carry their respective upstream licenses.

- Face detection uses the [pico.js library](https://github.com/nenadmarkus/picojs) and the [pico cascade](https://github.com/nenadmarkus/pico). The embedded cascade carries its MIT notice in `FrameStudio.html`.
- Subject detection uses [YOLOX Nano](https://github.com/Megvii-BaseDetection/YOLOX) and [ONNX Runtime Web 1.17.3](https://www.npmjs.com/package/onnxruntime-web/v/1.17.3). The bundled file includes the Apache 2.0 and MIT notices. [Microsoft's upstream third-party notices](ONNX-Runtime-ThirdPartyNotices.txt) accompany the runtime.
