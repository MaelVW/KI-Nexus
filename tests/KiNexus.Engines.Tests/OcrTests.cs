using KiNexus.Engines.Ocr;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace KiNexus.Engines.Tests;

/// <summary>Echte Windows-Texterkennung: PDF-Seite rendern und lesen. Läuft nur mit KINEXUS_OCR_TEST=1.</summary>
public sealed class OcrTests
{
    [Fact]
    public async Task RealRun_ReadsTextFromRenderedPdfPage()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KINEXUS_OCR_TEST") == "1", "Nur mit KINEXUS_OCR_TEST=1.");
        var ocr = new WindowsOcrService();
        Assert.Null(ocr.Problem());

        var path = Path.Combine(Path.GetTempPath(), $"kinexus-ocr-{Guid.NewGuid():N}.pdf");
        try
        {
            var builder = new PdfDocumentBuilder();
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            builder.AddPage(PageSize.A4);
            var page = builder.AddPage(PageSize.A4);
            page.AddText("Quittung Baeckerei Mueller", 24, new UglyToad.PdfPig.Core.PdfPoint(60, 700), font);
            page.AddText("Total CHF 12.50", 24, new UglyToad.PdfPig.Core.PdfPoint(60, 640), font);
            await File.WriteAllBytesAsync(path, builder.Build(), TestContext.Current.CancellationToken);

            var pages = await ocr.RecognizePdfAsync(path, null, TestContext.Current.CancellationToken);

            var only = Assert.Single(pages); // Seite 1 ist leer
            Assert.Equal(2, only.Page);
            Assert.Contains("Baeckerei", only.Text, StringComparison.Ordinal);
            Assert.Contains("12.50", only.Text, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
