using System.Collections.Generic;
using OutSystems.ExternalLibraries.SDK;

namespace PdfImageHelper
{
    /// <summary>
    /// General-purpose, reliable text and image extraction from PDF files.
    /// Not tied to any specific app or flow — usable from any ODC app or
    /// library that needs to read text or pull images out of a PDF.
    ///
    /// Built to fix a specific bug: PDFs re-saved by tools like iLovePDF
    /// chain filters on embedded JPEG images (/Filter [/FlateDecode
    /// /DCTDecode]). Some extractors hand the still-zlib-compressed bytes
    /// straight to a JPEG decoder and crash ("Failed to load image from
    /// memory"). This library always inflates the outer filter first.
    ///
    /// Supports password-protected PDFs and falls back to OCR (Tesseract)
    /// for pages that are scanned images with no text layer, so the text
    /// output contract matches what a "read this document" action should
    /// always return, regardless of whether the source PDF has real text.
    /// </summary>
    [OSInterface(
        Name = "PdfImageHelper",
        Description = "Reliable text and image extraction from PDF files, including scanned/image-only PDFs (via OCR) and password-protected PDFs.")]
    public interface IPdfImageHelper
    {
        /// <summary>
        /// Extracts text from a PDF. Uses the PDF's native text layer where
        /// available, and falls back to OCR for pages that are scanned
        /// images without a text layer, so the result is always usable
        /// text regardless of how the PDF was produced.
        /// </summary>
        [OSAction(
            Description = "Extracts text from a PDF. Uses the PDF's native text layer where available, and falls back to OCR (Tesseract) for pages that are scanned images without a text layer.",
            ReturnName = "Success",
            ReturnType = OSDataType.Boolean)]
        bool ReadTextFromPdf(
            [OSParameter(DataType = OSDataType.BinaryData, Description = "The PDF file content.")]
            byte[] pdf,
            [OSParameter(DataType = OSDataType.Text, Description = "Password for encrypted PDFs. Leave empty if the PDF is not password-protected.")]
            string password,
            [OSParameter(DataType = OSDataType.Text, Description = "Original file name, used only to make error messages easier to trace back to a specific document.")]
            string fileName,
            [OSParameter(DataType = OSDataType.Text, Description = "Tesseract OCR language code(s) to use for pages without a text layer, e.g. \"eng\", \"por\" or \"eng+por\". Leave empty to use the default (eng+por). Only matters when a page needs OCR; ignored for pages with a native text layer.")]
            string ocrLanguage,
            [OSParameter(DataType = OSDataType.Text, Description = "The extracted text, one page per block, in reading order as stored in the PDF.")]
            out string text,
            [OSParameter(DataType = OSDataType.Text, Description = "Error message if extraction failed; empty on success.")]
            out string errorMessage);

        /// <summary>
        /// Same as <see cref="ReadTextFromPdf"/>, but downloads the PDF
        /// from a URL instead of receiving it inline. Use this when the
        /// file is already stored externally, or when it may exceed the
        /// External Library input payload limit (5.5MB) for inline binary
        /// data.
        /// </summary>
        [OSAction(
            Description = "Same as ReadTextFromPdf, but downloads the PDF from a URL instead of receiving it inline. Use this for files already stored externally or that may exceed the 5.5MB inline payload limit.",
            ReturnName = "Success",
            ReturnType = OSDataType.Boolean)]
        bool ReadTextFromPdfFromUrl(
            [OSParameter(DataType = OSDataType.Text, Description = "URL to download the PDF file content from.")]
            string fileUrl,
            [OSParameter(DataType = OSDataType.Text, Description = "Password for encrypted PDFs. Leave empty if the PDF is not password-protected.")]
            string password,
            [OSParameter(DataType = OSDataType.Text, Description = "Original file name, used only to make error messages easier to trace back to a specific document.")]
            string fileName,
            [OSParameter(DataType = OSDataType.Text, Description = "Tesseract OCR language code(s) to use for pages without a text layer, e.g. \"eng\", \"por\" or \"eng+por\". Leave empty to use the default (eng+por). Only matters when a page needs OCR; ignored for pages with a native text layer.")]
            string ocrLanguage,
            [OSParameter(DataType = OSDataType.Text, Description = "The extracted text, one page per block, in reading order as stored in the PDF.")]
            out string text,
            [OSParameter(DataType = OSDataType.Text, Description = "Error message if extraction or download failed; empty on success.")]
            out string errorMessage);

        /// <summary>
        /// Extracts text from a standalone image via OCR. Use this when the
        /// input is already an image (e.g. a photo of a document) rather
        /// than a PDF — it's the same OCR path used internally for
        /// image-only PDF pages in <see cref="ReadTextFromPdf"/>, exposed
        /// directly so callers don't need to wrap a single image in a PDF
        /// first.
        /// </summary>
        [OSAction(
            Description = "Extracts text from a standalone image (JPEG, PNG, TIFF, BMP, GIF, WEBP) via OCR (Tesseract). Use this when the input is already an image rather than a PDF.",
            ReturnName = "Success",
            ReturnType = OSDataType.Boolean)]
        bool ReadTextFromImage(
            [OSParameter(DataType = OSDataType.BinaryData, Description = "The image content (JPEG, PNG, TIFF, BMP, GIF or WEBP).")]
            byte[] image,
            [OSParameter(DataType = OSDataType.Text, Description = "Original file name, used only to make error messages easier to trace back to a specific document.")]
            string fileName,
            [OSParameter(DataType = OSDataType.Text, Description = "Tesseract OCR language code(s), e.g. \"eng\", \"por\" or \"eng+por\". Leave empty to use the default (eng+por).")]
            string ocrLanguage,
            [OSParameter(DataType = OSDataType.Text, Description = "The extracted text.")]
            out string text,
            [OSParameter(DataType = OSDataType.Text, Description = "Error message if extraction failed; empty on success.")]
            out string errorMessage);

        /// <summary>
        /// Extracts every embedded image from a PDF, correctly handling
        /// chained filters (e.g. FlateDecode + DCTDecode) that some
        /// extractors fail to decode.
        /// </summary>
        [OSAction(
            Description = "Extracts every embedded image from a PDF, correctly handling chained filters (e.g. FlateDecode + DCTDecode) that some extractors fail to decode.",
            ReturnName = "Success",
            ReturnType = OSDataType.Boolean)]
        bool ExtractImagesFromPdf(
            [OSParameter(DataType = OSDataType.BinaryData, Description = "The PDF file content.")]
            byte[] pdf,
            [OSParameter(DataType = OSDataType.Text, Description = "Password for encrypted PDFs. Leave empty if the PDF is not password-protected.")]
            string password,
            [OSParameter(DataType = OSDataType.Text, Description = "Original file name, used only to make error messages easier to trace back to a specific document.")]
            string fileName,
            [OSParameter(Description = "The images extracted from the PDF, one entry per embedded image.")]
            out List<Structures.ExtractedImage> images,
            [OSParameter(DataType = OSDataType.Text, Description = "Error message if extraction failed; empty on success.")]
            out string errorMessage);

        /// <summary>
        /// Same as <see cref="ExtractImagesFromPdf"/>, but downloads the
        /// PDF from a URL instead of receiving it inline. Use this when the
        /// file is already stored externally, or when it may exceed the
        /// External Library input payload limit (5.5MB) for inline binary
        /// data.
        /// </summary>
        [OSAction(
            Description = "Same as ExtractImagesFromPdf, but downloads the PDF from a URL instead of receiving it inline. Use this for files already stored externally or that may exceed the 5.5MB inline payload limit.",
            ReturnName = "Success",
            ReturnType = OSDataType.Boolean)]
        bool ExtractImagesFromPdfFromUrl(
            [OSParameter(DataType = OSDataType.Text, Description = "URL to download the PDF file content from.")]
            string fileUrl,
            [OSParameter(DataType = OSDataType.Text, Description = "Password for encrypted PDFs. Leave empty if the PDF is not password-protected.")]
            string password,
            [OSParameter(DataType = OSDataType.Text, Description = "Original file name, used only to make error messages easier to trace back to a specific document.")]
            string fileName,
            [OSParameter(Description = "The images extracted from the PDF, one entry per embedded image.")]
            out List<Structures.ExtractedImage> images,
            [OSParameter(DataType = OSDataType.Text, Description = "Error message if extraction or download failed; empty on success.")]
            out string errorMessage);

        /// <summary>
        /// Diagnostic-only action: reports OS/runtime details and checks
        /// for the presence of the Linux native library bundle, without
        /// touching Tesseract at all. Used to find out exactly what OS ODC
        /// External Libraries actually run on, instead of guessing —
        /// production crashes in the OCR path (uncatchable at the C#
        /// level, ~2s into processing) suggest a native ABI mismatch
        /// between the bundled Debian-extracted .so files and ODC's real
        /// container, but that needs confirming, not assuming.
        /// </summary>
        [OSAction(
            Description = "Diagnostic-only action: reports OS/runtime details and native library bundle presence, for troubleshooting the OCR crash. Does not touch Tesseract.",
            ReturnName = "Report",
            ReturnType = OSDataType.Text)]
        string DiagnoseEnvironment();
    }
}
