using OutSystems.ExternalLibraries.SDK;

namespace PdfImageHelper.Structures
{
    /// <summary>
    /// A single image extracted from a PDF page. Exposed as a structure to
    /// ODC apps and libraries.
    /// </summary>
    [OSStructure(Description = "An image extracted from a PDF page.")]
    public struct ExtractedImage
    {
        [OSStructureField(DataType = OSDataType.Integer, Description = "The 1-based page number the image was extracted from.", IsMandatory = true)]
        public int PageNumber;

        [OSStructureField(DataType = OSDataType.Text, Description = "The MIME type of ImageBytes, e.g. image/jpeg or image/png.", IsMandatory = true)]
        public string MimeType;

        [OSStructureField(DataType = OSDataType.BinaryData, Description = "The raw image bytes, ready to save or display as-is.", IsMandatory = true)]
        public byte[] ImageBytes;

        [OSStructureField(DataType = OSDataType.Integer, Description = "Image width in pixels.", IsMandatory = true)]
        public int Width;

        [OSStructureField(DataType = OSDataType.Integer, Description = "Image height in pixels.", IsMandatory = true)]
        public int Height;
    }
}
