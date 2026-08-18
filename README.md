# PdfImageHelper

An OutSystems Developer Cloud (ODC) External Library for reliable text and
image extraction from PDFs and standalone images — built as a drop-in
replacement for the parts of [TEXTractor](https://www.outsystems.com/forge/component-overview/22656/textractor-odc)
that were crashing.

Not tied to any specific app or flow. Usable from any ODC app or library
that needs to read text out of a document, or pull images out of a PDF.

## The bug this fixes

TEXTractor's `GetText2` action crashes with:

```
System.IO.IOException: Failed to load image from memory
(wrapped in OutSystems.Application.ErrorHandling.ExtensionException)
```

on PDFs whose embedded JPEGs were re-saved by tools like iLovePDF, which
chain two filters on the image stream:

```
/Filter [/FlateDecode /DCTDecode]
```

The raw stream bytes then start with a zlib header (`78 9C`), not the JPEG
SOI marker (`FF D8`) — a JPEG decoder handed those bytes directly crashes
immediately. TEXTractor is closed-source (built on a modified fork of
[Toxy](https://github.com/nissl-lab/toxy)), so the bug can't be patched
directly.

**Root-cause fix**, in `PdfImageHelper.TryGetImageBytes`: every embedded
image is checked for a zlib header before being treated as JPEG data, and
inflated first if needed. Confirmed against 10 real documents from the
affected flow, including every file that crashed TEXTractor.

## What it does

| Action | Input | Output |
|---|---|---|
| `ReadTextFromPdf` | PDF bytes, password, OCR language | Text — native text layer where available, OCR (Tesseract) fallback per page otherwise |
| `ReadTextFromPdfFromUrl` | Same, but downloads the PDF from a URL first | Same |
| `ReadTextFromImage` | Standalone image bytes (JPEG/PNG/TIFF/BMP/GIF/WEBP) | OCR text — same OCR path used internally for image-only PDF pages |
| `ExtractImagesFromPdf` | PDF bytes, password | Every embedded image, decoded correctly regardless of filter chain |
| `ExtractImagesFromPdfFromUrl` | Same, but downloads the PDF from a URL first | Same |

All actions accept a `fileName` (used only to make error messages
traceable) and return `(bool Success, ..., string ErrorMessage)` — nothing
throws out to the caller; failures are always reported via `ErrorMessage`.

The `*FromUrl` variants exist because ODC External Library actions have a
5.5MB inline payload limit; TEXTractor documents the same pattern as
`_FromREST`/`_WithREST` action suffixes.

### Password-protected PDFs

Fully supported and tested (encrypt/decrypt round-tripped with a real
password-protected PDF): pass the password in the `password` parameter.
Wrong or missing password on an encrypted PDF returns a clear
`ErrorMessage` instead of throwing.

### OCR quality

Before OCR, images are upscaled (if their long edge is under ~2200px) and
converted to grayscale — this measurably improves results on photographed
documents (e.g. a phone photo of a payslip), where the actual document
content is often much smaller in pixel terms than the full image once
background is accounted for. On one of the test documents this took OCR
output from 0 characters to full field-level extraction (name, surname,
sex, nationality on a South African ID card).

**Known limitation**: `payslip.pdf` in the test set is a blurry, low-
resolution phone photo of a payslip on a table. No reasonable
preprocessing recovers clean text from it — this is a source-image-quality
problem, not a code bug. If this matters, the capture flow that produces
these images should enforce a minimum resolution / encourage a flatter,
closer photo, or documents should be scanned rather than photographed.

## Project layout

```
src/PdfImageHelper/            The ODC External Library itself
  IPdfImageHelper.cs           Interface — the ODC-facing contract
  PdfImageHelper.cs            Implementation
  Structures/ExtractedImage.cs Output structure for extracted images
  tessdata/                    Local-testing-only trained data (eng, por)

test/PdfImageHelper.TestHarness/  Console harness — runs both text and
                                    image extraction against every PDF in
                                    Files/ and reports pass/fail per file

Files/                          Real-world test documents (not committed to
                                 the repo — see .gitignore; these are the
                                 actual documents used to validate the fix)
```

## Building and testing locally

Requires the .NET 8 SDK.

```bash
cd test/PdfImageHelper.TestHarness
dotnet build
dotnet run --no-build
```

### macOS-only: getting OCR to actually run locally

The `Tesseract` NuGet package only bundles **Windows** native binaries. Its
loader looks for two specific, version-pinned file names
(`libleptonica-1.82.0.dylib`, `libtesseract50.dylib`) that don't exist on
macOS or Linux by default. This is a local-testing convenience problem
only — it has no bearing on the real deployment target.

The test harness's `.csproj` has a post-build step
(`StageMacOsTesseractNatives`) that copies a real Homebrew-installed
Tesseract under those exact expected names, so `dotnet run` just works:

```bash
brew install tesseract
```

Then always run with:

```bash
DYLD_LIBRARY_PATH=/opt/homebrew/lib dotnet run --no-build
```

**This step is not needed for ODC deployment.** TEXTractor's own
documentation confirms Tesseract 5 runs "entirely in-memory within the
server context" on ODC's Linux runtime without any special native binary
setup — the container already has what it needs.

### Test results (last full run, 10/10 documents)

All 10 real documents from the affected flow pass both text and image
extraction, including every file that used to crash TEXTractor:

- `3 month bank statement A/B/.pdf` — previously crashed on image load;
  now extracts 16 images per copy + ~9,100 characters of OCR'd bank
  statement text
- `ID  A.pdf`, `ID.pdf` — previously crashed; now OCR extracts real ID
  field data (surname, names, sex, nationality, ID number)
- `payslip.pdf` — previously crashed; image now extracts cleanly, OCR
  recovers partial text (source photo is low quality — see above)
- `account_statement_*.pdf`, `Bejane pay *.pdf`, `payslips.pdf` — already
  worked before, still work, confirming no regression

## Deploying to ODC

1. **Build the release DLL**:
   ```bash
   cd src/PdfImageHelper
   dotnet build -c Release
   ```

2. **Package as a ZIP** per the [ODC External Libraries SDK](https://success.outsystems.com/documentation/outsystems_developer_cloud/building_apps/extend_your_apps_with_custom_code/)
   convention (the built DLL + its dependencies).

3. **Trained data for OCR** — this is the one piece that doesn't carry over
   automatically from local testing. ODC External Libraries can't ship
   arbitrary content files the way a local build can. Instead, follow the
   same pattern TEXTractor documents for its own OCR trained data:
   - Add `eng.traineddata` and `por.traineddata` (from
     [tessdata_fast](https://github.com/tesseract-ocr/tessdata_fast)) as
     ODC App resources.
   - Set their **Deploy Action** to "Deploy to Target Directory".
   - Rename them with a `.bin` extension appended (e.g.
     `eng.traineddata.bin`) — this bypasses ODC's restriction on
     non-whitelisted file extensions.
   - Update `PdfImageHelper.TessDataPath` to point at wherever those
     resources land at runtime (or download them to a local temp path on
     first use and cache it — same idea, just at a different layer).

4. **Upload and publish** the external library via the ODC Portal
   (*Integrate → External Logic → Create library*), or via the
   [ODC REST API](https://success.outsystems.com/documentation/outsystems_developer_cloud/odc_rest_api_use_cases/external_library_management/)
   if you want to automate this.

5. **Test in an app** before releasing the first stable version (the ODC
   Portal has a "Try library in an app" option on the library's version
   history).

## Deployment status

**Published to a real ODC tenant's Development environment**, library
`PdfImageHelper`, all actions + `ExtractedImage` structure confirmed live
via the ODC Portal and cross-checked through the ODC REST API.

Before publishing, the native library loading approach (see "Linux native
libraries" below) was validated end-to-end against a real linux-x64
container (Docker, `mcr.microsoft.com/dotnet/runtime:8.0`), not just
inferred from TEXTractor's documented behavior — including the fixed-point
preload workaround for `LD_LIBRARY_PATH` having no effect when set from
managed code after process start. See
`docs/ODC-EXTERNAL-LIBRARY-NOTES.md` for the full story, reusable for the
next ODC component with native dependencies.

The published package intentionally excludes `tessdata/` (see step 3 of
"Deploying to ODC" above) — until those `.traineddata` resources are added
to the consuming app, `ExtractImagesFromPdf` and the native-text-layer path
of `ReadTextFromPdf` work fully; OCR (`ReadTextFromImage`, and
`ReadTextFromPdf`/`ReadTextFromPdfFromUrl` on image-only pages) will report
a clean `ErrorMessage` instead of crashing until that step is done.

### Linux native libraries (Tesseract/Leptonica)

The `Tesseract` NuGet package only bundles Windows binaries. Getting OCR
working on ODC's real runtime required:

1. Confirming what that runtime actually *is* — ODC External Libraries
   run as AWS Lambda functions on **Amazon Linux 2023**, not a generic
   Linux/Debian image. Found via a small diagnostic action
   (`DiagnoseEnvironment`) called directly against the live environment
   rather than assumed. An earlier attempt built against a Debian
   bookworm container, which looked identical locally but crashed in
   production (native ABI mismatch) — see `docs/ODC-EXTERNAL-LIBRARY-NOTES.md`
   for the full story.
2. Compiling `libtesseract`/`liblept` `.so` (and their transitive
   dependency closure — libjpeg, libpng, libtiff, giflib, libwebp,
   openjpeg2) from source inside a real `amazonlinux:2023` container,
   since neither NuGet nor that distro's package repos provide them.
3. Discovering that `LD_LIBRARY_PATH` set from C# code has no effect —
   Linux's dynamic linker only reads it once, very early at process
   startup, before any of our code runs.
4. Working around that by explicitly pre-loading every dependency `.so` by
   absolute path via `NativeLibrary.Load()` in a fixed-point loop
   (`PdfImageHelper.EnsureLinuxNativeLibrariesLoaded`), so each library is
   already resident in the process by the time Tesseract's own loader
   tries to `dlopen` it.

This is bundled in `src/PdfImageHelper/native/linux-x64/` (~15MB
uncompressed after stripping debug symbols, ~21MB inside the full
compressed upload zip — well under ODC Portal's 90MB upload limit).

## Known follow-ups

- **.NET runtime version**: ODC flagged that .NET 8 will be discontinued
  Nov 10, 2026 (expected — that's .NET 8's normal LTS end-of-support date)
  and recommends `net10.0`. `OutSystems.ExternalLibraries.SDK` already
  supports `net10.0`; this just needs a rebuild with
  `<TargetFramework>net10.0</TargetFramework>` and a republish once
  convenient, well before the deadline.
- `Structures.ExtractedImage` doesn't include OCR'd text per image — if a
  caller wants both the raw image and its OCR text in one call, that would
  need a small addition.
- The occasional segfault seen while testing large/complex PDFs under
  Docker's x86_64 emulation on Apple Silicon (see notes doc) is believed
  to be a QEMU emulation artifact, not a real bug — it moved to a
  different, smaller file when JIT settings changed, which a genuine data-
  dependent bug wouldn't do. Worth keeping an eye on with real multi-page
  bank-statement-style documents on the actual tenant, just in case.
