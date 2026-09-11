# RapidOCR Handwriting Support Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make `ReadTextFromImage`/`ReadTextFromPdf` correctly read handwritten text mixed with printed text on the same page, in the same call, with no interface change and no new native-dependency compilation work.

**Architecture:** Add a second OCR engine (RapidOcrNet, a .NET wrapper around ONNX-exported PP-OCRv6 detection + recognition models) that reads a whole page — printed and handwritten — in one pass. Wire it into the existing `RunOcr()` choke point inside `DocLens.cs` so every existing action (`ReadTextFromImage`, `ReadTextFromPdf` and their `*FromUrl` variants) gains handwriting support automatically, with Tesseract kept as an automatic fallback if RapidOcrNet fails to load or produces no text at all (e.g. a language/script it can't cover).

**Tech Stack:** RapidOcrNet 4.2.0 NuGet (Apache-2.0, wraps `Microsoft.ML.OnnxRuntime`), PP-OCRv6 "medium" ONNX detection + recognition models (multilingual, includes Latin script), existing Tesseract path untouched as fallback.

**Spec:** This plan *is* the spec — captures the design decided in conversation after live-testing Tesseract vs. PaddleOCR vs. TrOCR against a real handwritten medical certificate image (`Files/handwritten-sample.png` after Task 1). PaddleOCR (same model family as RapidOcrNet's ONNX exports) won clearly: it read the printed header at 98–100% confidence (better than Tesseract) and got most handwritten fields right (name, most dates), while TrOCR produced near-garbage on this document type (its training data is isolated clean handwriting lines, not printed-form fields with dotted underlines).

## Global Constraints

- No breaking changes to `IDocLens` — the four existing action signatures stay exactly as they are. This is a published Forge-track asset; already-integrated OutSystems apps must keep working unmodified.
- No new native library compilation. RapidOcrNet ships as a pure NuGet package on top of `Microsoft.ML.OnnxRuntime`, which publishes its own official `linux-x64` native binaries — this is precisely the pain (`docs/ODC-EXTERNAL-LIBRARY-NOTES.md`) we are trying to avoid repeating.
- Target frameworks stay `net10.0` (matches `DocLens.csproj` today; RapidOcrNet 4.2.0 supports both net8.0 and net10.0).
- Follow the existing `tessdata`/native-library bundling pattern (`None Include="..." CopyToOutputDirectory="PreserveNewest"` for local testing; ODC App resources renamed `.bin` for real deployment) rather than inventing a new resource mechanism.
- Follow the existing test convention: a manual `DocLens.TestHarness` console app against real files in `Files/`, not a new unit-test framework.

---

### Task 1: Add the sample handwritten image and PP-OCRv6 ONNX models to the repo

**Files:**
- Create: `Files/handwritten-sample.png` (the sick-note image already tested in conversation)
- Create: `src/DocLens/rapidocr-models/PP-OCRv6_det_medium.onnx`
- Create: `src/DocLens/rapidocr-models/PP-OCRv6_rec_medium.onnx`
- Create: `src/DocLens/rapidocr-models/ppocrv6_dict.txt`
- Create: `src/DocLens/rapidocr-models/ch_ppocr_mobile_v2.0_cls_mobile.onnx`
- Modify: `src/DocLens/DocLens.csproj`

**Interfaces:**
- Produces: a `rapidocr-models/` folder next to the built assembly, containing `det.onnx`, `rec.onnx`, `dict.txt`, `cls.onnx` — the four paths `RapidOcrEngine` (Task 2) reads from `AppContext.BaseDirectory`.

- [ ] **Step 1: Copy the test image into the repo**

The image is at `/Users/bruno.rendeiro/Downloads/imagem (2).png` (already used in this conversation). Copy it in:

```bash
cp "/Users/bruno.rendeiro/Downloads/imagem (2).png" "Files/handwritten-sample.png"
```

- [ ] **Step 2: Download the PP-OCRv6 ONNX models and dictionary**

```bash
mkdir -p src/DocLens/rapidocr-models
curl -L -o src/DocLens/rapidocr-models/PP-OCRv6_det_medium.onnx \
  https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv6/det/PP-OCRv6_det_medium.onnx
curl -L -o src/DocLens/rapidocr-models/PP-OCRv6_rec_medium.onnx \
  https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv6/rec/PP-OCRv6_rec_medium.onnx
curl -L -o src/DocLens/rapidocr-models/ppocrv6_dict.txt \
  https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/paddle/PP-OCRv6/rec/PP-OCRv6_rec_medium/ppocrv6_dict.txt
curl -L -o src/DocLens/rapidocr-models/ch_ppocr_mobile_v2.0_cls_mobile.onnx \
  https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv4/cls/ch_ppocr_mobile_v2.0_cls_mobile.onnx
```

Verify all four downloaded and are non-trivial in size (det/rec should be several MB each, not an HTML error page):

```bash
ls -la src/DocLens/rapidocr-models/
file src/DocLens/rapidocr-models/*.onnx
```

Expected: `file` reports each `.onnx` as "data" (binary), not "ASCII text"/"HTML" — if it prints HTML, the download URL redirected to an error page and needs fixing before continuing.

- [ ] **Step 3: Add the NuGet package reference**

In `src/DocLens/DocLens.csproj`, add to the existing `<ItemGroup>` with `OutSystems.ExternalLibraries.SDK`, `PdfPig`, etc.:

```xml
<PackageReference Include="RapidOcrNet" Version="4.2.0" />
```

- [ ] **Step 4: Wire the model files to copy to the output directory**

Add a new `<ItemGroup>` in `src/DocLens/DocLens.csproj`, right after the existing `tessdata` one:

```xml
<ItemGroup>
  <!-- PP-OCRv6 ONNX models (detection, recognition, dictionary) and a
       PP-OCRv4 text-line orientation classifier, used by RapidOcrEngine.
       Local testing only — for ODC deployment these must be added as ODC
       App resources (renamed .bin, "Deploy to Target Directory"), same as
       tessdata. See docs/ODC-EXTERNAL-LIBRARY-NOTES.md. -->
  <None Include="rapidocr-models\**" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

- [ ] **Step 5: Restore and confirm the package resolves**

```bash
cd src/DocLens && dotnet restore
```

Expected: restores cleanly, no version conflicts with the existing `Microsoft.ML.OnnxRuntime` transitive dependency tree (there isn't one yet — this is the first ONNX-consuming package in the project).

- [ ] **Step 6: Commit**

```bash
git add Files/handwritten-sample.png src/DocLens/rapidocr-models src/DocLens/DocLens.csproj
git commit -m "Add PP-OCRv6 ONNX models and sample handwritten image for RapidOcrNet integration"
```

---

### Task 2: Implement `RapidOcrEngine` — a thin wrapper producing plain reading-order text

**Files:**
- Create: `src/DocLens/RapidOcrEngine.cs`

**Interfaces:**
- Consumes: `RapidOcrNet.OcrLite` and its `OcrResult` type from the `RapidOcrNet` package (Task 1); model paths from `AppContext.BaseDirectory` + `rapidocr-models`.
- Produces: `internal static class RapidOcrEngine { static string? ReadText(byte[] imageBytes); }` — returns `null` (never throws past this boundary) if the engine isn't initialized or the image can't be read, so `DocLens.RunOcr` (Task 3) can treat "no result" as "fall back to Tesseract" with a single null-check.

- [ ] **Step 1: Write `RapidOcrEngine.cs`**

```csharp
using System;
using System.IO;
using RapidOcrNet;

namespace DocLens
{
    /// <summary>
    /// Wraps RapidOcrNet (PP-OCRv6 ONNX models via Microsoft.ML.OnnxRuntime)
    /// to read a whole page — printed and handwritten text together — in a
    /// single pass. This is the primary OCR engine; DocLens.RunOcr falls
    /// back to Tesseract only if this returns null (engine failed to
    /// initialize, or produced no text at all).
    ///
    /// Unlike Tesseract, this needs no native library compilation step:
    /// Microsoft.ML.OnnxRuntime ships its own official linux-x64 binaries,
    /// which is the whole reason this engine exists alongside Tesseract
    /// rather than replacing it outright — see
    /// docs/ODC-EXTERNAL-LIBRARY-NOTES.md for the native-dependency pain
    /// this sidesteps.
    /// </summary>
    internal static class RapidOcrEngine
    {
        /// <summary>
        /// Folder containing the PP-OCRv6 ONNX models and dictionary.
        /// Defaults to a "rapidocr-models" folder next to this assembly,
        /// same convention as DocLens.TessDataPath. For ODC deployment,
        /// these ship as ODC App resources (renamed .bin, "Deploy to
        /// Target Directory") and this path must be pointed at wherever
        /// they're downloaded to at runtime — see README.md.
        /// </summary>
        public static string ModelPath { get; set; } =
            Path.Combine(AppContext.BaseDirectory, "rapidocr-models");

        private static readonly object InitLock = new();
        private static OcrLite? engine;
        private static bool initFailed;

        private static OcrLite? GetEngine()
        {
            if (engine is not null || initFailed)
            {
                return engine;
            }

            lock (InitLock)
            {
                if (engine is not null || initFailed)
                {
                    return engine;
                }

                try
                {
                    var candidate = new OcrLite();
                    candidate.InitModels(
                        detPath: Path.Combine(ModelPath, "PP-OCRv6_det_medium.onnx"),
                        clsPath: Path.Combine(ModelPath, "ch_ppocr_mobile_v2.0_cls_mobile.onnx"),
                        recPath: Path.Combine(ModelPath, "PP-OCRv6_rec_medium.onnx"),
                        keysPath: Path.Combine(ModelPath, "ppocrv6_dict.txt"),
                        numThread: 1);
                    engine = candidate;
                }
                catch
                {
                    // Model files missing/corrupt, or ONNX Runtime failed to
                    // load on this platform — RunOcr falls back to
                    // Tesseract, so this must never throw past here.
                    initFailed = true;
                }

                return engine;
            }
        }

        /// <summary>
        /// Reads all text from an image, printed and handwritten together,
        /// in top-to-bottom reading order. Returns null (never throws) if
        /// the engine isn't available or the image produced no detections
        /// at all, so the caller can fall back to Tesseract.
        /// </summary>
        public static string? ReadText(byte[] imageBytes)
        {
            var ocr = GetEngine();
            if (ocr is null)
            {
                return null;
            }

            try
            {
                using var stream = new MemoryStream(imageBytes);
                using var bitmap = SkiaSharp.SKBitmap.Decode(stream);
                if (bitmap is null)
                {
                    return null;
                }

                OcrResult result = ocr.Detect(bitmap, padding: 50, maxSideLen: 2000);
                var lines = result.TextBlocks;
                if (lines is null || lines.Count == 0)
                {
                    return null;
                }

                // TextBlocks come back in the detector's own order, not
                // necessarily top-to-bottom. Sort by the top-left corner of
                // each box's text region so multi-field forms (like the
                // handwritten sample this engine was built for) read in
                // the same order a person would.
                var ordered = lines
                    .OrderBy(b => b.BoxPoints[0].Y)
                    .ThenBy(b => b.BoxPoints[0].X)
                    .Select(b => b.Text)
                    .Where(t => !string.IsNullOrWhiteSpace(t));

                var text = string.Join("\n", ordered);
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
            catch
            {
                return null;
            }
        }
    }
}
```

- [ ] **Step 2: Add the `System.Linq` using**

`RapidOcrEngine.cs` uses `.OrderBy`/`.ThenBy`/`.Select`/`.Where` — add `using System.Linq;` at the top alongside the other usings (the project has `ImplicitUsings` enabled, but LINQ still needs an explicit using in this SDK style — confirm by building in Step 3; add it if the build complains).

- [ ] **Step 3: Build to catch API mismatches against the real RapidOcrNet package**

```bash
cd src/DocLens && dotnet build
```

The exact method names above (`InitModels`, `Detect`, `OcrResult.TextBlocks`, `BoxPoints`) are RapidOcrNet's public API as of 4.2.0 per its NuGet listing — if the build reports different member names, open the installed package's reference assembly (`~/.nuget/packages/rapidocrnet/4.2.0/lib/net10.0/RapidOcrNet.dll`) or its GitHub README (https://github.com/RapidAI/RapidOCRCSharp) to get the exact current signatures, and fix `RapidOcrEngine.cs` accordingly. This step exists specifically to catch that mismatch — do not skip it.

Expected: builds with 0 errors.

- [ ] **Step 4: Commit**

```bash
git add src/DocLens/RapidOcrEngine.cs
git commit -m "Add RapidOcrEngine wrapper around RapidOcrNet/PP-OCRv6"
```

---

### Task 3: Wire `RapidOcrEngine` into `RunOcr`, Tesseract as fallback

**Files:**
- Modify: `src/DocLens/DocLens.cs:441-449` (the `RunOcr` method)

**Interfaces:**
- Consumes: `RapidOcrEngine.ReadText(byte[]) : string?` (Task 2)
- Produces: no change to `RunOcr`'s own signature (`private static string RunOcr(byte[] imageBytes, string language)`) — every caller (`ReadTextFromImageCore`, `OcrPage`) keeps working unmodified.

- [ ] **Step 1: Replace the body of `RunOcr`**

Current code (`src/DocLens/DocLens.cs:441-449`):

```csharp
        private static string RunOcr(byte[] imageBytes, string language)
        {
            EnsureLinuxNativeLibrariesLoaded();
            using var engine = new Tess.TesseractEngine(TessDataPath, language, Tess.EngineMode.Default);
            using var pix = Tess.Pix.LoadFromMemory(imageBytes);
            using var prepared = PrepareForOcr(pix);
            using var ocrPage = engine.Process(prepared);
            return ocrPage.GetText();
        }
```

Replace with:

```csharp
        private static string RunOcr(byte[] imageBytes, string language)
        {
            // RapidOcrEngine (PP-OCRv6) reads printed and handwritten text
            // in one pass and is tried first — see
            // docs/superpowers/plans/2026-09-11-rapidocr-handwriting.md for
            // why (it beat both Tesseract and TrOCR on a real handwritten
            // form in side-by-side testing). Tesseract remains as a
            // fallback for the case RapidOcrEngine can't handle: model
            // files missing at the configured ModelPath, or a script/
            // language its dictionary doesn't cover.
            var rapidOcrText = RapidOcrEngine.ReadText(imageBytes);
            if (rapidOcrText is not null)
            {
                return rapidOcrText;
            }

            EnsureLinuxNativeLibrariesLoaded();
            using var engine = new Tess.TesseractEngine(TessDataPath, language, Tess.EngineMode.Default);
            using var pix = Tess.Pix.LoadFromMemory(imageBytes);
            using var prepared = PrepareForOcr(pix);
            using var ocrPage = engine.Process(prepared);
            return ocrPage.GetText();
        }
```

- [ ] **Step 2: Build**

```bash
cd src/DocLens && dotnet build
```

Expected: 0 errors.

- [ ] **Step 3: Commit**

```bash
git add src/DocLens/DocLens.cs
git commit -m "Try RapidOcrEngine before Tesseract in RunOcr, for handwriting support"
```

---

### Task 4: Prove it end-to-end against the real handwritten sample

**Files:**
- Modify: `test/DocLens.TestHarness/Program.cs`

**Interfaces:**
- Consumes: `DocLens.DocLens.ReadTextFromImage` (unchanged signature) against `Files/handwritten-sample.png` (Task 1).

- [ ] **Step 1: Add a handwritten-sample check to the test harness**

In `test/DocLens.TestHarness/Program.cs`, right after the existing "Standalone image OCR" block (currently lines 91–103, the `unnamed.png` check), add:

```csharp
// --- Handwritten + printed mixed-content image ---
var handwrittenSamplePath = Path.Combine(filesDir, "handwritten-sample.png");
if (File.Exists(handwrittenSamplePath))
{
    Console.WriteLine("=== ReadTextFromImage (handwritten + printed form) ===");
    var handwrittenBytes = File.ReadAllBytes(handwrittenSamplePath);
    bool handwrittenOk = helper.ReadTextFromImage(handwrittenBytes, "handwritten-sample.png", string.Empty, out var handwrittenText, out var handwrittenErr);
    if (handwrittenOk)
    {
        Console.WriteLine($"  [HANDWRITTEN OK] {handwrittenText.Length} chars");
        Console.WriteLine("  --- extracted text ---");
        foreach (var line in handwrittenText.Split('\n'))
        {
            Console.WriteLine($"  {line}");
        }
        Console.WriteLine("  ----------------------");
    }
    else
    {
        Console.WriteLine($"  [HANDWRITTEN FAIL] {handwrittenErr}");
    }
    if (!handwrittenOk) failCount++;
    Console.WriteLine();
}
```

- [ ] **Step 2: Run the test harness and read the output**

```bash
cd test/DocLens.TestHarness && dotnet run
```

Expected: `[HANDWRITTEN OK]` followed by extracted text lines that include the printed header ("Dr Nkuna S.K", "General Practitioner", ...) and readable versions of the handwritten fields (patient name, the three dates, "medical condition"/similar). This is a judgment call, not an exact-string assertion — compare visually against `Files/handwritten-sample.png` and confirm it's clearly better than what Tesseract alone produced (which was unreadable garbage on every handwritten field, per the conversation this plan originated from).

If `[HANDWRITTEN FAIL]` appears instead, or the output looks like it silently fell back to Tesseract (garbled handwriting), go back to Task 2 Step 3 — the RapidOcrNet API call is the most likely place a mismatch would silently swallow into the `catch` block and return null.

- [ ] **Step 3: Run the full harness to confirm no regression on existing PDFs**

```bash
cd test/DocLens.TestHarness && dotnet run
```

Expected: the `===== SUMMARY: N passed, 0 failed =====` line at the end still shows 0 failures on the pre-existing PDF fixtures — this confirms swapping the OCR engine didn't break the image-only-PDF-page fallback path (`OcrPage`), which shares the same `RunOcr`.

- [ ] **Step 4: Commit**

```bash
git add test/DocLens.TestHarness/Program.cs
git commit -m "Add handwritten-sample end-to-end check to DocLens.TestHarness"
```

---

### Task 5: Document the new engine for future ODC deployment

**Files:**
- Modify: `README.md`
- Modify: `docs/ODC-EXTERNAL-LIBRARY-NOTES.md`

**Interfaces:**
- None (documentation only).

- [ ] **Step 1: Add a section to `docs/ODC-EXTERNAL-LIBRARY-NOTES.md`**

Append a new section describing: RapidOcrNet requires no native compilation (unlike Tesseract/Leptonica) because `Microsoft.ML.OnnxRuntime` ships official `linux-x64` binaries; the four model files (`rapidocr-models/*.onnx`, `*.txt`) must be added as ODC App resources (renamed `.bin`, "Deploy to Target Directory") exactly like `tessdata`, and `RapidOcrEngine.ModelPath` must be pointed at wherever they're downloaded to at runtime, mirroring how `DocLens.TessDataPath` is documented.

- [ ] **Step 2: Update `README.md`'s OCR description**

Find the section describing OCR behavior (mentions Tesseract) and add a note that `ReadTextFromImage`/`ReadTextFromPdf` now read handwritten text too via RapidOcrNet/PP-OCRv6, with Tesseract as an automatic fallback — no action signature changed.

- [ ] **Step 3: Commit**

```bash
git add README.md docs/ODC-EXTERNAL-LIBRARY-NOTES.md
git commit -m "Document RapidOcrNet handwriting support for ODC deployment"
```
