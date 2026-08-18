using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PdfPig = UglyToad.PdfPig;
using PdfPigContent = UglyToad.PdfPig.Content;
using PdfPigTextExtractor = UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor;
using Tess = Tesseract;

namespace PdfImageHelper
{
    /// <summary>
    /// Implements <see cref="IPdfImageHelper"/> using PdfPig for PDF
    /// parsing/text/image extraction, Tesseract for OCR of scanned pages,
    /// and PDFtoImage (PDFium) as a last-resort full-page rasterizer when
    /// no usable embedded image can be found on a textless page.
    /// </summary>
    public class PdfImageHelper : IPdfImageHelper
    {
        /// <summary>
        /// Folder containing the Tesseract .traineddata files (eng.traineddata,
        /// por.traineddata, ...). Defaults to a "tessdata" folder next to this
        /// assembly, which is how the local test harness ships them.
        ///
        /// When packaged as an ODC External Library, .traineddata files can't
        /// be shipped as plain assembly content the way they are here locally
        /// — they need to be added as ODC App resources (renamed with a .bin
        /// extension and set to "Deploy to Target Directory", same as
        /// TEXTractor documents), then downloaded to a local path at runtime
        /// before constructing this engine. Point TessDataPath at that local
        /// path once you wire that up.
        /// </summary>
        public static string TessDataPath { get; set; } =
            Path.Combine(AppContext.BaseDirectory, "tessdata");

        /// <summary>
        /// Languages passed to Tesseract, in the order tried. Defaults to
        /// English + Portuguese; add more codes (matching the .traineddata
        /// files available in <see cref="TessDataPath"/>) as needed, e.g.
        /// "eng+por+spa+deu" to match what TEXTractor ships by default.
        /// </summary>
        public static string TesseractLanguages { get; set; } = "eng+por";

        /// <summary>
        /// Kill switch for the OCR path. Re-enabled after diagnosing the
        /// production crash: ODC External Libraries actually run on AWS
        /// Lambda over Amazon Linux 2023 (confirmed via a diagnostic action
        /// called directly against the live environment), not the Debian
        /// container this was first tested against. The bundled
        /// Tesseract/Leptonica native libraries are now compiled from
        /// source inside a real amazonlinux:2023 container, matching the
        /// actual runtime. Leave this settable (rather than a hardcoded
        /// constant) so it can be switched off again quickly if needed
        /// without a code change.
        /// </summary>
        public static bool OcrEnabled { get; set; } = true;

        /// <summary>
        /// Folder containing Tesseract/Leptonica's native Linux shared
        /// libraries and their full transitive dependency closure (libjpeg,
        /// libpng, libtiff, libcurl, ...). Defaults to a "native/linux-x64"
        /// folder next to this assembly. Only used on Linux; ignored on
        /// Windows/macOS where the Tesseract package's own bundled natives
        /// (or the local Homebrew workaround for Mac testing) apply instead.
        /// </summary>
        public static string LinuxNativeLibraryPath { get; set; } =
            Path.Combine(AppContext.BaseDirectory, "native", "linux-x64");

        private static readonly System.Net.Http.HttpClient HttpClient = new();
        private static readonly object NativePreloadLock = new();
        private static bool nativePreloadDone;

        /// <summary>
        /// Reflection-based invocations (e.g. inside Tesseract's own native
        /// loader) wrap the real failure in a TargetInvocationException,
        /// whose own Message is a useless generic string. Walk down to the
        /// innermost exception so error messages are actually diagnosable.
        /// </summary>
        private static string DescribeException(Exception ex)
        {
            var inner = ex;
            while (inner.InnerException is not null)
            {
                inner = inner.InnerException;
            }
            return inner == ex ? ex.Message : $"{ex.Message} -> {inner.GetType().Name}: {inner.Message}";
        }

        /// <summary>
        /// The Tesseract package's own native library loader (InteropDotNet)
        /// dlopen()s leptonica/tesseract by exact file name, whose own
        /// transitive dependencies (libjpeg, libpng, libcurl, ...) the OS
        /// then needs to resolve itself. On Linux this fails even when every
        /// required .so file is physically present, because setting
        /// LD_LIBRARY_PATH from managed code has no effect — the dynamic
        /// linker only reads it once, very early at process startup, before
        /// this code ever runs. Explicitly pre-loading every dependency by
        /// absolute path makes each one already-resident in the process by
        /// the time anything tries to dlopen it, which sidesteps search-path
        /// resolution entirely. A fixed-point loop avoids having to hardcode
        /// the correct dependency order for ~50 files by hand: keep retrying
        /// whatever hasn't loaded yet until a full pass makes no progress.
        /// Confirmed necessary and sufficient against a real linux-x64
        /// container with no tesseract/leptonica pre-installed.
        /// </summary>
        private static void EnsureLinuxNativeLibrariesLoaded()
        {
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux))
            {
                return;
            }

            lock (NativePreloadLock)
            {
                if (nativePreloadDone)
                {
                    return;
                }

                // glibc >= 2.34 (Amazon Linux 2023 ships 2.34) merged libdl's
                // symbols (dlopen/dlsym/dlclose/...) directly into libc.so.6
                // and no longer ships a separate libdl.so/libdl.so.2 file at
                // all. Tesseract's own InteropDotNet loader still does
                // [DllImport("libdl")], which .NET's default resolver can
                // never satisfy on a system with no such file — no amount of
                // pre-loading fixes that, since there's nothing to preload.
                // Intercepting the resolution and redirecting it to libc.so.6
                // (which now actually contains those symbols) is the correct
                // fix for this specific glibc version, not a workaround.
                System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(
                    typeof(Tess.TesseractEngine).Assembly,
                    (libraryName, assembly, searchPath) =>
                    {
                        if (libraryName.Equals("libdl", StringComparison.OrdinalIgnoreCase) ||
                            libraryName.Equals("dl", StringComparison.OrdinalIgnoreCase))
                        {
                            return System.Runtime.InteropServices.NativeLibrary.Load("libc.so.6");
                        }
                        return IntPtr.Zero;
                    });

                if (Directory.Exists(LinuxNativeLibraryPath))
                {
                    var remaining = Directory.GetFiles(LinuxNativeLibraryPath, "*.so*").ToList();
                    bool progress = true;
                    while (progress && remaining.Count > 0)
                    {
                        progress = false;
                        var stillFailing = new List<string>();
                        foreach (var path in remaining)
                        {
                            try
                            {
                                System.Runtime.InteropServices.NativeLibrary.Load(path);
                                progress = true;
                            }
                            catch
                            {
                                stillFailing.Add(path);
                            }
                        }

                        remaining = stillFailing;
                    }
                }

                nativePreloadDone = true;
            }
        }

        public bool ReadTextFromPdf(byte[] pdf, string password, string fileName, string ocrLanguage, out string text, out string errorMessage) =>
            ReadTextCore(pdf, password, fileName, ocrLanguage, out text, out errorMessage);

        public bool ReadTextFromPdfFromUrl(string fileUrl, string password, string fileName, string ocrLanguage, out string text, out string errorMessage)
        {
            text = string.Empty;
            if (!TryDownload(fileUrl, fileName, out var pdf, out errorMessage))
            {
                return false;
            }

            return ReadTextCore(pdf, password, fileName, ocrLanguage, out text, out errorMessage);
        }

        public bool ReadTextFromImage(byte[] image, string fileName, string ocrLanguage, out string text, out string errorMessage)
        {
            text = string.Empty;
            errorMessage = string.Empty;
            string label = string.IsNullOrEmpty(fileName) ? "the image" : fileName;
            string language = string.IsNullOrWhiteSpace(ocrLanguage) ? TesseractLanguages : ocrLanguage;

            if (image is null || image.Length == 0)
            {
                errorMessage = $"The content of {label} is empty.";
                return false;
            }

            if (!OcrEnabled)
            {
                errorMessage = "OCR is temporarily disabled.";
                return false;
            }

            try
            {
                text = RunOcr(image, language);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"Failed to run OCR on {label}: {DescribeException(ex)}";
                return false;
            }
        }

        public string DiagnoseEnvironment()
        {
            var sb = new StringBuilder();

            void Line(string label, string value) => sb.Append(label).Append(": ").Append(value).Append('\n');

            Line("OSDescription", System.Runtime.InteropServices.RuntimeInformation.OSDescription);
            Line("OSArchitecture", System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString());
            Line("ProcessArchitecture", System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString());
            Line("FrameworkDescription", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
            Line("IsLinux", System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux).ToString());
            Line("BaseDirectory", AppContext.BaseDirectory);

            try
            {
                Line("os-release.exists", File.Exists("/etc/os-release").ToString());
                if (File.Exists("/etc/os-release"))
                {
                    Line("os-release.content", File.ReadAllText("/etc/os-release").Replace("\n", " | "));
                }
            }
            catch (Exception ex)
            {
                Line("os-release.error", ex.Message);
            }

            try
            {
                var glibcCandidates = new[] { "/lib/x86_64-linux-gnu/libc.so.6", "/usr/lib/x86_64-linux-gnu/libc.so.6", "/lib64/libc.so.6" };
                foreach (var candidate in glibcCandidates)
                {
                    if (File.Exists(candidate))
                    {
                        var info = new FileInfo(candidate);
                        Line("libc.found", $"{candidate} ({info.Length} bytes, resolved: {(IsSymlink(candidate) ? ResolveSymlink(candidate) : "not a symlink")})");
                    }
                }
            }
            catch (Exception ex)
            {
                Line("libc.error", ex.Message);
            }

            Line("LinuxNativeLibraryPath", LinuxNativeLibraryPath);
            try
            {
                bool exists = Directory.Exists(LinuxNativeLibraryPath);
                Line("LinuxNativeLibraryPath.exists", exists.ToString());
                if (exists)
                {
                    var files = Directory.GetFiles(LinuxNativeLibraryPath, "*.so*");
                    Line("LinuxNativeLibraryPath.fileCount", files.Length.ToString());
                    Line("LinuxNativeLibraryPath.sample", string.Join(", ", files.Take(10).Select(Path.GetFileName)));
                }
            }
            catch (Exception ex)
            {
                Line("LinuxNativeLibraryPath.error", ex.Message);
            }

            try
            {
                Line("x64Dir.exists", Directory.Exists(Path.Combine(AppContext.BaseDirectory, "x64")).ToString());
                if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "x64")))
                {
                    var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "x64"));
                    Line("x64Dir.contents", string.Join(", ", files.Select(Path.GetFileName)));
                }
            }
            catch (Exception ex)
            {
                Line("x64Dir.error", ex.Message);
            }

            try
            {
                Line("BaseDirectory.contents", string.Join(", ", Directory.GetFileSystemEntries(AppContext.BaseDirectory).Select(Path.GetFileName)));
            }
            catch (Exception ex)
            {
                Line("BaseDirectory.error", ex.Message);
            }

            return sb.ToString();
        }

        private static bool IsSymlink(string path) => new FileInfo(path).LinkTarget is not null;

        private static string ResolveSymlink(string path)
        {
            try
            {
                return new FileInfo(path).ResolveLinkTarget(true)?.FullName ?? "unresolved";
            }
            catch (Exception ex)
            {
                return "error: " + ex.Message;
            }
        }

        public bool ExtractImagesFromPdf(byte[] pdf, string password, string fileName, out List<Structures.ExtractedImage> images, out string errorMessage) =>
            ExtractImagesCore(pdf, password, fileName, out images, out errorMessage);

        public bool ExtractImagesFromPdfFromUrl(string fileUrl, string password, string fileName, out List<Structures.ExtractedImage> images, out string errorMessage)
        {
            images = new List<Structures.ExtractedImage>();
            if (!TryDownload(fileUrl, fileName, out var pdf, out errorMessage))
            {
                return false;
            }

            return ExtractImagesCore(pdf, password, fileName, out images, out errorMessage);
        }

        private static bool ReadTextCore(byte[] pdf, string password, string fileName, string ocrLanguage, out string text, out string errorMessage)
        {
            text = string.Empty;
            errorMessage = string.Empty;
            string label = string.IsNullOrEmpty(fileName) ? "the PDF" : fileName;
            string language = string.IsNullOrWhiteSpace(ocrLanguage) ? TesseractLanguages : ocrLanguage;

            if (pdf is null || pdf.Length == 0)
            {
                errorMessage = $"The content of {label} is empty.";
                return false;
            }

            try
            {
                var parsingOptions = new PdfPig.ParsingOptions
                {
                    Password = password ?? string.Empty,
                    UseLenientParsing = true
                };

                using var document = PdfPig.PdfDocument.Open(pdf, parsingOptions);

                var pageTexts = new List<string>();
                foreach (var page in document.GetPages())
                {
                    // page.Text preserves the PDF's internal content stream
                    // order, which is rarely reading order — it comes back
                    // as one run-on block with no line breaks. ContentOrderTextExtractor
                    // reconstructs real lines/paragraphs instead.
                    string pageText;
                    if (page.Letters.Count > 0)
                    {
                        pageText = PdfPigTextExtractor.GetText(page, addDoubleNewline: false);
                    }
                    else if (OcrEnabled)
                    {
                        pageText = OcrPage(pdf, password ?? string.Empty, language, page);
                    }
                    else
                    {
                        pageText = $"[Page {page.Number} has no text layer — OCR is temporarily disabled]";
                    }

                    pageTexts.Add(pageText ?? string.Empty);
                }

                text = string.Join("\n\n", pageTexts);
                return true;
            }
            catch (PdfPig.Exceptions.PdfDocumentEncryptedException)
            {
                errorMessage = $"{label} is password-protected and the supplied password is missing or incorrect.";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"Failed to read text from {label}: {DescribeException(ex)}";
                return false;
            }
        }

        private static bool ExtractImagesCore(byte[] pdf, string password, string fileName, out List<Structures.ExtractedImage> images, out string errorMessage)
        {
            images = new List<Structures.ExtractedImage>();
            errorMessage = string.Empty;
            string label = string.IsNullOrEmpty(fileName) ? "the PDF" : fileName;

            if (pdf is null || pdf.Length == 0)
            {
                errorMessage = $"The content of {label} is empty.";
                return false;
            }

            try
            {
                var parsingOptions = new PdfPig.ParsingOptions
                {
                    Password = password ?? string.Empty,
                    UseLenientParsing = true
                };

                using var document = PdfPig.PdfDocument.Open(pdf, parsingOptions);

                foreach (var page in document.GetPages())
                {
                    foreach (var pdfImage in page.GetImages())
                    {
                        if (!TryGetImageBytes(pdfImage, out var bytes, out var mimeType))
                        {
                            // Skip images we genuinely can't decode instead of
                            // failing the whole document — one bad image (e.g.
                            // an unsupported color space) shouldn't block every
                            // other page from being processed.
                            continue;
                        }

                        images.Add(new Structures.ExtractedImage
                        {
                            PageNumber = page.Number,
                            MimeType = mimeType,
                            ImageBytes = bytes,
                            Width = pdfImage.WidthInSamples,
                            Height = pdfImage.HeightInSamples
                        });
                    }
                }

                return true;
            }
            catch (PdfPig.Exceptions.PdfDocumentEncryptedException)
            {
                errorMessage = $"{label} is password-protected and the supplied password is missing or incorrect.";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"Failed to extract images from {label}: {ex.Message}";
                return false;
            }
        }

        private static bool TryDownload(string fileUrl, string fileName, out byte[] bytes, out string errorMessage)
        {
            bytes = Array.Empty<byte>();
            errorMessage = string.Empty;
            string label = string.IsNullOrEmpty(fileName) ? fileUrl : fileName;

            if (string.IsNullOrWhiteSpace(fileUrl))
            {
                errorMessage = "No file URL was provided.";
                return false;
            }

            try
            {
                bytes = HttpClient.GetByteArrayAsync(fileUrl).GetAwaiter().GetResult();
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"Failed to download {label} from {fileUrl}: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// OCRs a page that has no native text layer. Prefers the largest
        /// embedded image on the page (cheap, no rendering needed); if none
        /// can be decoded, rasterizes the whole page via PDFium instead,
        /// which sidesteps embedded-image edge cases entirely.
        /// </summary>
        private static string OcrPage(byte[] pdf, string password, string language, PdfPigContent.Page page)
        {
            byte[]? imageBytes = null;

            var pageImages = page.GetImages().ToList();
            if (pageImages.Count > 0)
            {
                var largest = pageImages
                    .OrderByDescending(i => (long)i.WidthInSamples * i.HeightInSamples)
                    .First();

                if (TryGetImageBytes(largest, out var bytes, out _))
                {
                    imageBytes = bytes;
                }
            }

            if (imageBytes is null)
            {
                using var bitmap = PDFtoImage.Conversion.ToImage(pdf, page.Number - 1, string.IsNullOrEmpty(password) ? null : password);
                using var encoded = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                imageBytes = encoded.ToArray();
            }

            return RunOcr(imageBytes, language);
        }

        private static string RunOcr(byte[] imageBytes, string language)
        {
            EnsureLinuxNativeLibrariesLoaded();
            using var engine = new Tess.TesseractEngine(TessDataPath, language, Tess.EngineMode.Default);
            using var pix = Tess.Pix.LoadFromMemory(imageBytes);
            using var prepared = PrepareForOcr(pix);
            using var ocrPage = engine.Process(prepared);
            return ocrPage.GetText();
        }

        /// <summary>
        /// Upscales and grayscales an image before OCR. Photographed
        /// documents (a phone photo of a payslip on a table, as opposed to
        /// a flatbed scan) often have a low effective character resolution
        /// once the surrounding background is accounted for — Tesseract
        /// then silently returns empty text instead of an error. Upscaling
        /// small images measurably recovers text that would otherwise be
        /// missed entirely; it's a no-op for images that are already large.
        /// </summary>
        private static Tess.Pix PrepareForOcr(Tess.Pix pix)
        {
            const int targetLongEdge = 2200;
            int longEdge = Math.Max(pix.Width, pix.Height);

            Tess.Pix scaled = pix;
            if (longEdge > 0 && longEdge < targetLongEdge)
            {
                float scale = (float)targetLongEdge / longEdge;
                scaled = pix.Scale(scale, scale);
            }

            if (scaled.Depth <= 8)
            {
                return scaled;
            }

            var gray = scaled.ConvertRGBToGray();
            if (!ReferenceEquals(scaled, pix))
            {
                scaled.Dispose();
            }

            return gray;
        }

        /// <summary>
        /// Decodes a PdfPig <see cref="PdfPigContent.IPdfImage"/> into
        /// ready-to-use image bytes.
        ///
        /// Root-cause fix: PDFs re-saved by tools like iLovePDF chain
        /// filters on embedded JPEGs (/Filter [/FlateDecode /DCTDecode]).
        /// The raw stream then starts with a zlib header (0x78 ..), not the
        /// JPEG SOI marker (0xFF 0xD8), and must be inflated once before
        /// it's valid JPEG data. Extractors that skip this check and hand
        /// the still-compressed bytes straight to a JPEG decoder crash with
        /// "Failed to load image from memory" — this is exactly that bug.
        /// </summary>
        private static bool TryGetImageBytes(PdfPigContent.IPdfImage pdfImage, out byte[] bytes, out string mimeType)
        {
            if (pdfImage.TryGetPng(out var png))
            {
                bytes = png!;
                mimeType = "image/png";
                return true;
            }

            var raw = pdfImage.RawBytes.ToArray();

            if (LooksLikeJpeg(raw))
            {
                bytes = raw;
                mimeType = "image/jpeg";
                return true;
            }

            if (LooksLikeZlib(raw))
            {
                var inflated = TryInflateZlib(raw);
                if (inflated is not null && LooksLikeJpeg(inflated))
                {
                    bytes = inflated;
                    mimeType = "image/jpeg";
                    return true;
                }
            }

            bytes = Array.Empty<byte>();
            mimeType = string.Empty;
            return false;
        }

        private static bool LooksLikeJpeg(byte[] b) => b.Length >= 2 && b[0] == 0xFF && b[1] == 0xD8;

        private static bool LooksLikeZlib(byte[] b) =>
            b.Length >= 2 && b[0] == 0x78 && (b[1] == 0x01 || b[1] == 0x9C || b[1] == 0xDA || b[1] == 0x5E);

        private static byte[]? TryInflateZlib(byte[] compressed)
        {
            try
            {
                using var input = new MemoryStream(compressed);
                using var zlib = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                zlib.CopyTo(output);
                return output.ToArray();
            }
            catch
            {
                return null;
            }
        }
    }
}
