using System;
using System.IO;
using System.Linq;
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
        /// Folder containing the PP-OCRv6 detector/recognizer/dictionary
        /// files (PP-OCRv6_det_small.onnx, PP-OCRv6_rec_small.onnx,
        /// ppocrv6_dict.txt). Defaults to a "rapidocr-models" folder next
        /// to this assembly, same convention as DocLens.TessDataPath. For
        /// ODC deployment these ship bundled directly inside the library's
        /// own zip (via the .csproj's CopyToOutputDirectory item, same as
        /// tessdata) — not as ODC App Resources, which is an app-side
        /// mechanism never confirmed to work for an External Library
        /// running as its own isolated Lambda function. See
        /// docs/ODC-EXTERNAL-LIBRARY-NOTES.md section 11.
        ///
        /// Deliberately the "small" PP-OCRv6 preset (~31MB), not "medium"
        /// (~138MB): the ODC Portal's real external-library upload limit is
        /// 90MB per docs/ODC-EXTERNAL-LIBRARY-NOTES.md, and medium alone
        /// would blow that budget before tessdata/native libs are even
        /// added. Small is also the Python `rapidocr` library's own
        /// default, so it's a well-exercised configuration, not an
        /// untested corner case.
        /// </summary>
        public static string ModelPath { get; set; } =
            Path.Combine(AppContext.BaseDirectory, "rapidocr-models");

        /// <summary>
        /// The line-orientation classifier (0°/180°) that PP-OCRv6 reuses
        /// from PP-OCRv5 — the RapidOcrNet NuGet's own build target copies
        /// it here automatically (models\v5\*.* -> $(TargetDir)models\v5\).
        /// </summary>
        public static string ClsModelPath { get; set; } =
            Path.Combine(AppContext.BaseDirectory, "models", "v5", "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx");

        private static readonly object InitLock = new();
        private static RapidOcr? engine;
        private static bool initFailed;

        private static RapidOcr? GetEngine()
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
                    var candidate = new RapidOcr();
                    candidate.InitModels(
                        detPath: Path.Combine(ModelPath, "PP-OCRv6_det_small.onnx"),
                        clsPath: ClsModelPath,
                        recPath: Path.Combine(ModelPath, "PP-OCRv6_rec_small.onnx"),
                        keysPath: Path.Combine(ModelPath, "ppocrv6_dict.txt"));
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

                // PPOCRv6 preset matches the short-side-adaptive resize / no
                // border preprocessing these models were exported for.
                // RapidOcrOptions.Default (tuned for the bundled v5 model's
                // 1024px long-side cap) starves the v6 detector and misses
                // boxes on smaller scans — see RapidOcrNet's own README.
                OcrResult result = ocr.Detect(bitmap, RapidOcrOptions.PPOCRv6);
                var blocks = result.TextBlocks;
                if (blocks is null || !blocks.Any())
                {
                    return null;
                }

                // TextBlocks come back in the detector's own order, not
                // necessarily top-to-bottom. Sort by the top-left corner of
                // each box so multi-field forms (like the handwritten
                // sample this engine was built for) read in the same order
                // a person would.
                var ordered = blocks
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
