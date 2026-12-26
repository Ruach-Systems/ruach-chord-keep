# Scan handwritten chord sheets

In ChordKeep on Windows or Android, open **Add a song → Scan sheet**. Choose **Take photo** or **Choose image**. Use a local JPEG or PNG, dark writing and light paper. Fill the frame with one upright column and leave a little space between lines. A small section often works better than an entire notebook page. The scanner runs without a login, connection, first-use download, subscription or calibration. The development browser preview has no camera or scanner service.

## Check the result

- Compare the text with the page. Zoom for small marks. **Check** jumps to an uncertain source row and selects the matching text while the line count is unchanged. **Personal** identifies a suggestion from earlier corrections.
- Review every line. The scanner estimates spaces, indentation and blank rows from the positions of the marks. A handwritten gap has no exact character count. It may confuse `b` and `6`, merge connected characters or miss faint symbols. It can make confident mistakes. The preview keeps the grayscale paper visible even where background filtering removed ink.
- Edit any text, including `Bb`, `F#`, `D/F#`, `[C]`, `(G)`, `|`, `-` and `.`. **Use text** transfers the reviewed text to the draft. **Append text** adds to an existing draft on a new line. Repeat for another page. Add a title and select **Add song** when ready to save.
- If the photo is unclear, use **Scan again**. Repeat the action to discard unsent edits. Cancelling, switching libraries or closing the scanner drops the review.

## Personal examples and privacy

**Use personal examples** is off by default. When enabled, a scan can consult previous corrections on this device. To teach a correction, separately check **Remember my corrections on this device** before using the text. This saves matching corrections when you transfer the text, even if you later cancel the song. Changed line counts, ambiguous word alignment and long replacements are skipped. Press **Clear learning** twice to delete the selected writer's examples, usage counts and review history. Saved songs are unaffected.

The native app selects the current account by project and profile. A guest must enter a distinct local writer name each time personal examples are enabled. Names are case sensitive after trimming. The same name in the local library accesses the same examples and dashboard. Names select a profile without authenticating the writer. Keep personalization off on a shared device if that is unsuitable.

The scanner uses local CPU inference. It makes no uploads or external API calls, and it disables ONNX Runtime telemetry. The Android manifest removes the runtime's telemetry startup provider. The rest of the app retains its existing network features. A song you explicitly save follows the library's normal backup and sync rules.

| Data | Handling |
| --- | --- |
| Imported file | Read into memory. The original remains untouched. Choose files already on the device to avoid downloads by external storage providers. |
| Camera | ChordKeep removes its temporary capture after reading or cancellation. Android grants temporary access to the capture URI and clears interrupted captures in its dedicated cache at startup. External camera apps and OS settings control any copies they make. |
| Review | The WebView receives text, flags, line positions and a freshly encoded grayscale preview without source metadata. No image or profile examples go into the library, history, export or sync queue. |
| Learning | The newest 256 examples per writer are kept under the app's local `handwriting-v1` directory. Files use a hash of the writer scope as the name. A record contains the original reading, correction, aspect ratio and a 32 × 12 representation of the mark. Treat these local files as private. They rely on OS file access controls. |
| Review statistics | With personal examples on, the native scanner compares your reviewed text in memory. It saves per-example usage counts and dates, plus dates and totals for up to 30 transferred scans. The review log contains no photos or sheet text. Saving a new example still requires **Remember my corrections on this device**. |
| Future scans | A local suggestion requires the same original reading, similar aspect ratio and high visual similarity. It is always flagged for review. The bundled models remain unchanged. |

## Learning dashboard

Go to **Add a song → Scan sheet → Use personal examples → Learning dashboard**. In the local library, enter the same writer name you used when teaching the scanner. Examples saved in v1.0.19 still work. That version had no usage history, so their counts start at zero.

- **Learned corrections** shows the original reading and what the scanner learned. Different shapes with the same text change share a row. Sort by most used, newest or last used. Counts cover the recorded lifetime of currently saved examples.
- **Applied** counts occurrences of personal suggestions in scans you transfer using **Use text** or **Append text**. Viewing, cancelling or retaking a scan adds nothing. **Kept** shows how many comparable suggestions you left unchanged. Recent totals include up to 30 scans, even if you later replace an example.
- **Estimated accuracy** compares each recognized group with your final text before any new correction is learned. The solid line includes personal suggestions. The dashed line shows what the original recognizer read on those same pages. Open **Review history** for dates and individual scan results.
- The headline compares the latest scored scans with an equally sized preceding set, up to five scans per set. With six scored scans it compares the last three against the first three. Each score is total matches divided by total comparable groups. The change is in percentage points. The chart plots individual scored scans in order.
- Spaces are ignored. A changed group count excludes the affected line. A changed line count excludes the entire page from scoring. Unscorable suggestions still count as applied. An unchanged error counts as a match, so review carefully and try different pages to gauge improvement.

To check a correction, remember a change such as **B6 → Bb**, then scan that image again with the same writer. If the personal reading appears, use it without editing that group. Reopen the dashboard and look for a new use and a kept suggestion. You can measure results without teaching new examples by leaving **Remember my corrections on this device** unchecked.

## Recognition and limits

[ChordLibrary.Scanner](../src/ChordLibrary.Scanner) embeds both ONNX models and their dictionaries. SkiaSharp decodes and orients the photo. Local thresholding, deskew up to about 12 degrees and connected components find rows and group boundaries. A convolutional network recognizes handwritten chord characters across writers. A general English text recognizer handles headings, connected groups and uncertain marks. The chord grammar helps choose between readings. It does not limit what a user can type.

The input limit is 24 MiB, 52 megapixels and 16,000 pixels per side. The decoder must be able to fit the scaled decode in 16 megapixels. Recognition uses at most 2,300 pixels on the long edge before deskew. Busy backgrounds, tiny writing, severe perspective, multiple columns, heavy cursive, musical staves and non-English annotations can produce omissions or poor layout. Crop or retake as needed.

## Model sources and redistribution

Keep [the scanner notices](../src/ChordLibrary.Native/Resources/Raw/ScannerNotices/NOTICE.txt), license text and dependency notices in the MAUI assets when distributing. The repository includes the weights. Building and running the app requires no training tools, training data or paid services.

| Component | Source and terms |
| --- | --- |
| English recognition | [PaddlePaddle en_PP-OCRv5_mobile_rec_onnx](https://huggingface.co/PaddlePaddle/en_PP-OCRv5_mobile_rec_onnx) at revision `3fafbc3b5dcf93dd72add9f48368be8a3a2cd33b`. [Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0) permits use and redistribution with its conditions. The model bytes are unchanged. The dictionary is extracted as described below. |
| Chord characters | Trained for ChordKeep using selected pen traces from Prat, F., Castro, M., Llorens, D., Marzal, A., & Vilar, J. (2008). [UJI Pen Characters (Version 2)](https://doi.org/10.24432/C5FG8S). UCI Machine Learning Repository. The [dataset](https://archive.ics.uci.edu/dataset/177/uji+pen+characters+version+2) permits adaptation and redistribution under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The notices credit the authors and describe changes. |
| Inference and image processing | [Microsoft.ML.OnnxRuntime 1.31.1](https://github.com/microsoft/onnxruntime/blob/v1.31.1/LICENSE) and [SkiaSharp 4.151.1](https://github.com/dotnet/SkiaSharp/blob/main/LICENSE.md) use the MIT license. Their license and third-party notices are included alongside the model notices. |

### Reproduce or audit the assets

- Compare `Model/english.onnx` with the [pinned inference.onnx](https://huggingface.co/PaddlePaddle/en_PP-OCRv5_mobile_rec_onnx/resolve/3fafbc3b5dcf93dd72add9f48368be8a3a2cd33b/inference.onnx). Its SHA-256 is `b5f833dfc5d0eb71da397b4efa06ebeee9b431b690a47d6af40d77d8eabc557f`. The corresponding [inference.yml](https://huggingface.co/PaddlePaddle/en_PP-OCRv5_mobile_rec_onnx/resolve/3fafbc3b5dcf93dd72add9f48368be8a3a2cd33b/inference.yml) has SHA-256 `27e91d0582f40168aa218303c76e184bc78fa7a5d105aad0cfbad8458b441067`. Concatenate the entries of `PostProcess.character_dict` in order into UTF-8 `alphabet.txt` without a BOM or final newline. The decoder adds the blank and space.
- The optional [training script](../scripts/scanner/train_glyphs.py) checks the [UCI ZIP](https://archive.ics.uci.edu/static/public/177/uji+pen+characters+version+2.zip) by SHA-256. Run `python scripts/scanner/train_glyphs.py path/to/uji.zip` from the repository root to recreate the 20 test images. Add `--train` to **replace** the chord model and labels. The build used Python 3.12, NumPy 2.3.5, Pillow 13.0.0, PyTorch 2.8.0 CPU and ONNX 1.19.1. The script uses the 40 training writers, varies geometry and stroke widths, and adds generated sharps, bars, slashes, brackets and plus signs. CPU builds can differ. Audit intentional changes before updating the embedded-resource checksums.
- Run `dotnet test tests/ChordLibrary.Native.Tests --filter FullyQualifiedName~HandwritingTests` after restoring packages. The tests run both embedded models, check the four asset hashes and listen for managed HTTP, DNS and socket activity. Run `dotnet test tests/ChordLibrary.Shared.Tests` for cancellation and account changes. [The browser fixture](../tests/ui-scanner.html) uses the app UI and a simulated native bridge when served locally. It exercises review, consent, append, clearing, cancellation and library changes.
- The [writer images](../tests/ChordLibrary.Native.Tests/Handwriting) use the 20 writers excluded from chord model training. Their individual traces are placed in common rows with generated punctuation. These are regression fixtures used to refine layout and punctuation rules. They do not measure accuracy on independent notebook photos.
- For device acceptance, start offline before first use on Windows and Android. Take and import a local page in portrait and landscape, deny camera access, cancel and retake, test low light, verify a new writer starts without suggestions, then restart and clear examples. Inspect the final text, exported backup and any queued song change. Check temporary file cleanup and traffic during recognition. Include real pages from several writers.
