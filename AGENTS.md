# AGENTS.md — working notes for an AI agent picking up this repo

This file exists so a model with zero prior context on this project (a
fresh Claude/other-agent session, or you three months from now) can get
oriented in a few minutes instead of re-deriving everything from the
code. It complements, not replaces, `README.md` (the user-facing
description of what the library does).

## What this project is

**DocLens** (repo folder name: `pdf-image-helper`, historical name —
the project was renamed from `PdfImageHelper` to `DocLens` in commit
`0ea517d`, but the local folder and GitHub repo (`brunorendeiro/DocLens`)
weren't both renamed to match, so don't be surprised the folder name and
the library name differ) is a .NET External Library for OutSystems
Developer Cloud (ODC). It extracts text from PDFs and images, with OCR
fallback for scanned/photographed content, including handwriting.

It's a replacement for a Forge component called TEXTractor whose
`GetText2` action crashed on PDFs re-saved by tools like iLovePDF. See
`README.md`'s "The bug this fixes" section for the technical detail
(chained JPEG filters, zlib-prefixed stream bytes).

**Status: published and confirmed working end-to-end on a real ODC
tenant** — all 4 actions live, OCR verified with real extracted text
against the production runtime (not just local testing). See README's
"Deployment status" and "Known follow-ups" sections for exactly what's
solid vs. what still needs real-tenant verification (mainly: RapidOcrNet
latency under real Lambda hardware, not just QEMU-emulated Docker).

## Where to look for what

| Question | File |
|---|---|
| What does the library do, what are its 4 actions, how is OCR quality tuned | `README.md` (English) |
| How to build .NET External Libraries for ODC in general — native binary packaging, AWS Lambda/Amazon Linux 2023 quirks, the `libdl` glibc issue, App Resources vs. bundling, sync OCR timeout limits | `docs/ODC-EXTERNAL-LIBRARY-NOTES.md` (**Portuguese** — generic lessons reusable for other ODC components, not DocLens-specific) |
| Why RapidOcrNet was added, how it was decided over Tesseract/TrOCR, the original step-by-step implementation plan | `docs/superpowers/plans/2026-09-11-rapidocr-handwriting.md` (English — a point-in-time plan; describes the *original* design, e.g. it says "medium" models — the actual shipped code uses "small", see commit `c3433a8`. Treat it as historical record of the decision, not as current-state documentation.) |
| The actual code | `src/DocLens/*.cs` — see below |

**Language convention in this repo**: technical "lessons learned" notes
(`ODC-EXTERNAL-LIBRARY-NOTES.md`) are in Portuguese; everything else
(README, code, code comments, this file) is in English. Keep it that
way — don't unify languages across files unless asked.

## Source layout

```
src/DocLens/
  IDocLens.cs          The ODC-facing interface — 4 actions, all documented
                        with XML doc comments + [OSAction]/[OSParameter]
                        Description strings (the latter is what ODC app
                        builders see in the Portal, so keep both in sync
                        when behavior changes).
  DocLens.cs            Implementation. Key methods:
                          - ReadTextCore / ReadTextFromImageCore: the two
                            entry points, everything else is downloading
                            or OCR support.
                          - RunOcr: the OCR choke point — tries
                            RapidOcrEngine first, Tesseract as fallback.
                            Both existing action pairs (Pdf/Image) funnel
                            through this.
                          - TryGetImageBytes: the actual root-cause fix
                            for the TEXTractor bug (zlib-wrapped JPEG
                            detection).
                          - EnsureLinuxNativeLibrariesLoaded: the fixed-
                            point native-library preloader (see
                            ODC-EXTERNAL-LIBRARY-NOTES.md sections 6-12
                            for why this exists).
                          - CreateSafeHttpClient / IsBlockedAddress: SSRF
                            guard for the *FromUrl actions — don't relax
                            this without understanding why it's there.
  RapidOcrEngine.cs     Primary OCR engine wrapper (RapidOcrNet/PP-OCRv6,
                        ONNX via Microsoft.ML.OnnxRuntime). Self-contained,
                        never throws past its public ReadText() — returns
                        null on any failure so DocLens.RunOcr can fall
                        back to Tesseract with a single null-check.
  DocLens.csproj        Build config. Note the TrimUnusedRapidOcrV5Models
                        target — non-obvious MSBuild target-ordering fix,
                        read its comment before touching model bundling.

test/DocLens.TestHarness/
  Program.cs            Manual console harness — runs every PDF in
                        Files/ through ReadTextFromPdf, plus a wrong-
                        password negative test and two image OCR checks
                        (unnamed.png, handwritten-sample.png). This is
                        the project's only test mechanism — no unit test
                        framework. Run it after any change to DocLens.cs
                        or the OCR engines.

Files/                  Real-world test documents (gitignored — see
                        .gitignore — except password.txt which maps
                        encrypted test files to their passwords).
```

## Things that look wrong but aren't (read before "fixing")

- **`ocrLanguage` parameter looks unused for the primary OCR path.**
  That's correct: RapidOcrNet is multilingual and takes no language
  parameter; `ocrLanguage` only affects the Tesseract fallback. The
  `IDocLens.cs` parameter descriptions say this explicitly — don't
  "fix" `RunOcr` to force a language into RapidOcrNet, there's no such
  API on it.
- **Tesseract native libraries are checked into `src/DocLens/x64/` and
  `native/linux-x64/`** rather than restored via a build step. This is
  deliberate — see `ODC-EXTERNAL-LIBRARY-NOTES.md` section 10: they're
  compiled from source inside a real `amazonlinux:2023` container, not
  something `dotnet restore` can produce.
- **`TargetFramework` is `net10.0` only, even though ODC flagged .NET 8
  end-of-support for Nov 2026.** That migration is already done (see
  README's "Known follow-ups"), just not yet re-published to the tenant.
  Don't downgrade back to net8.0.
- **The interface only has 4 text-extraction actions, no image
  extraction**, even though the library uses PdfPig's image APIs
  internally. This is deliberate — see README's "Known follow-ups": raw
  image extraction was removed from the public surface after finding an
  unfixed crash on one complex real-world PDF. Don't re-add an
  `ExtractImagesFromPdf`-style action without reading that note first.

## Before making a change

1. Read the relevant section of `README.md` first — it's kept current
   and is the source of truth for behavior and deployment steps.
2. If it's a native-dependency or ODC-deployment-mechanics question,
   check `docs/ODC-EXTERNAL-LIBRARY-NOTES.md` — many things that look
   like reasonable first attempts (LD_LIBRARY_PATH, ODC App Resources
   for content files, Debian as a Linux test proxy) were already tried
   and documented as not working, with the reason why.
3. Build and run the test harness before committing:
   ```bash
   cd test/DocLens.TestHarness
   dotnet build
   DYLD_LIBRARY_PATH=/opt/homebrew/lib dotnet run --no-build   # macOS only, see README
   ```
4. If the change touches anything OCR/native-library related, also test
   a real `linux-x64` publish under Docker before assuming it works —
   local macOS behavior has repeatedly diverged from the real ODC
   runtime (Amazon Linux 2023, not Debian). See
   `ODC-EXTERNAL-LIBRARY-NOTES.md` sections 5 and 10.
5. Keep `IDocLens.cs`'s `[OSAction]`/`[OSParameter]` `Description`
   strings in sync with actual behavior — they're user-facing in the
   ODC Portal for any app builder consuming this library, not just code
   comments.
