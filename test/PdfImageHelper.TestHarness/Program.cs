using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

var filesDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Files"));

if (!Directory.Exists(filesDir))
{
    Console.WriteLine($"Files folder not found at: {filesDir}");
    return 1;
}

var pdfFiles = Directory.GetFiles(filesDir, "*.pdf").OrderBy(f => f).ToArray();
if (pdfFiles.Length == 0)
{
    Console.WriteLine($"No PDF files found in: {filesDir}");
    return 1;
}

Console.WriteLine($"Found {pdfFiles.Length} PDF file(s) in {filesDir}\n");

// Password-protected test files need their password supplied; everything
// else is unprotected. Loaded from Files/password.txt ("filename.pdf:
// password" per line) so newly added encrypted test files don't need a
// code change here.
var passwords = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["payslips_encrypted.pdf"] = "test1234",
};
var passwordFile = Path.Combine(filesDir, "password.txt");
if (File.Exists(passwordFile))
{
    foreach (var line in File.ReadAllLines(passwordFile))
    {
        var idx = line.IndexOf(':');
        if (idx <= 0) continue;
        var name = line[..idx].Trim();
        var pw = line[(idx + 1)..].Trim();
        if (name.Length > 0 && pw.Length > 0) passwords[name] = pw;
    }
}

var helper = new PdfImageHelper.PdfImageHelper();
int passCount = 0;
int failCount = 0;

foreach (var path in pdfFiles)
{
    var fileName = Path.GetFileName(path);
    var bytes = File.ReadAllBytes(path);
    var password = passwords.TryGetValue(fileName, out var pw) ? pw : string.Empty;
    Console.WriteLine($"=== {fileName} ({bytes.Length:N0} bytes){(password.Length > 0 ? " [password-protected]" : "")} ===");

    // --- Text extraction ---
    var textStopwatch = Stopwatch.StartNew();
    bool textOk = helper.ReadTextFromPdf(bytes, password, fileName, string.Empty, out var text, out var textError);
    textStopwatch.Stop();

    if (textOk)
    {
        var preview = text.Replace("\n", " ").Replace("\r", " ");
        preview = preview.Length > 120 ? preview[..120] + "..." : preview;
        Console.WriteLine($"  [TEXT OK]    {text.Length,6} chars in {textStopwatch.ElapsedMilliseconds,5} ms — \"{preview}\"");
    }
    else
    {
        Console.WriteLine($"  [TEXT FAIL]  {textError}");
    }

    // --- Image extraction ---
    var imageStopwatch = Stopwatch.StartNew();
    bool imagesOk = helper.ExtractImagesFromPdf(bytes, password, fileName, out var images, out var imagesError);
    imageStopwatch.Stop();

    if (imagesOk)
    {
        Console.WriteLine($"  [IMAGES OK]  {images.Count,3} image(s) in {imageStopwatch.ElapsedMilliseconds,5} ms" +
            (images.Count > 0
                ? " — " + string.Join(", ", images.Select(i => $"p{i.PageNumber}:{i.Width}x{i.Height}:{i.MimeType}"))
                : string.Empty));
    }
    else
    {
        Console.WriteLine($"  [IMAGES FAIL] {imagesError}");
    }

    bool overallOk = textOk && imagesOk;
    if (overallOk) passCount++; else failCount++;

    Console.WriteLine();
}

// --- Negative test: wrong password on an encrypted PDF must fail cleanly, not throw ---
var encryptedPath = pdfFiles.FirstOrDefault(f => passwords.ContainsKey(Path.GetFileName(f)));
if (encryptedPath is not null)
{
    var fileName = Path.GetFileName(encryptedPath);
    var bytes = File.ReadAllBytes(encryptedPath);
    Console.WriteLine($"=== {fileName} with WRONG password (negative test) ===");
    bool wrongOk = helper.ReadTextFromPdf(bytes, "not-the-real-password", fileName, string.Empty, out _, out var wrongErr);
    Console.WriteLine(!wrongOk
        ? $"  [EXPECTED FAIL OK] {wrongErr}"
        : "  [UNEXPECTED] wrong password was accepted — this is a bug");
    if (wrongOk) failCount++;
    Console.WriteLine();
}

// --- Standalone image OCR: same image, extracted once, fed straight to ReadTextFromImage ---
var imageSourcePath = Path.Combine(filesDir, "payslip.pdf");
if (File.Exists(imageSourcePath))
{
    Console.WriteLine("=== ReadTextFromImage (standalone image, not wrapped in a PDF) ===");
    var pdfBytes = File.ReadAllBytes(imageSourcePath);
    if (helper.ExtractImagesFromPdf(pdfBytes, string.Empty, "payslip.pdf", out var extracted, out _) && extracted.Count > 0)
    {
        bool imgTextOk = helper.ReadTextFromImage(extracted[0].ImageBytes, "payslip_page1.jpg", string.Empty, out var imgText, out var imgErr);
        Console.WriteLine(imgTextOk
            ? $"  [STANDALONE IMAGE OK] {imgText.Length} chars"
            : $"  [STANDALONE IMAGE FAIL] {imgErr}");
        if (!imgTextOk) failCount++;
    }
    Console.WriteLine();
}

Console.WriteLine($"===== SUMMARY: {passCount} passed, {failCount} failed (out of {pdfFiles.Length}) =====");

return failCount == 0 ? 0 : 1;
