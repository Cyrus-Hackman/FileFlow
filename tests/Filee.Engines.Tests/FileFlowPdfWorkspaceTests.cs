using Filee.Engines.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class FileFlowPdfWorkspaceTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static string CreatePdf(string folder, string name, int pageCount, string? title = null, string? author = null)
    {
        var path = Path.Combine(folder, name);
        using var doc = new PdfDocument();
        if (title is not null)
            doc.Info.Title = title;
        if (author is not null)
            doc.Info.Author = author;
        for (var i = 0; i < pageCount; i++)
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(400);
            page.Height = XUnit.FromPoint(600);
        }
        doc.Save(path);
        return path;
    }

    [Fact]
    public void ReadMetadata_returns_title_author_page_count_and_size()
    {
        var dir = fx.NewFolder();
        var pdf = CreatePdf(dir, "sample.pdf", 3, title: "FileFlow Spec", author: "FileFlow Team");

        var meta = PdfPageTools.ReadMetadata(pdf, TestContext.Current.CancellationToken);

        Assert.Equal("FileFlow Spec", meta.Title);
        Assert.Equal("FileFlow Team", meta.Author);
        Assert.Equal(3, meta.PageCount);
        Assert.True(meta.FileSizeBytes > 0);
        Assert.False(string.IsNullOrWhiteSpace(meta.PdfVersion));
    }

    [Fact]
    public void Merge_combines_multiple_pdfs_with_bookmarks()
    {
        var dir = fx.NewFolder();
        var a = CreatePdf(dir, "partA.pdf", 2);
        var b = CreatePdf(dir, "partB.pdf", 3);
        var merged = Path.Combine(dir, "merged.pdf");

        PdfPageTools.Merge([a, b], merged, sourceBookmarks: true, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(merged));
        using var doc = PdfReader.Open(merged, PdfDocumentOpenMode.Import);
        Assert.Equal(5, doc.PageCount);
        Assert.Equal(2, doc.Outlines.Count);
    }

    [Fact]
    public void Split_divides_pdf_into_requested_chunks()
    {
        var dir = fx.NewFolder();
        var src = CreatePdf(dir, "book.pdf", 5);
        var outDir = Path.Combine(dir, "split_out");

        var parts = PdfPageTools.Split(src, outDir, splitEvery: 2, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(3, parts.Count);
        Assert.Equal(2, PdfPageTools.PageCount(parts[0]));
        Assert.Equal(2, PdfPageTools.PageCount(parts[1]));
        Assert.Equal(1, PdfPageTools.PageCount(parts[2]));
    }

    [Fact]
    public void AddPageNumbers_produces_valid_numbered_pdf()
    {
        var dir = fx.NewFolder();
        var src = CreatePdf(dir, "plain.pdf", 2);
        var numbered = Path.Combine(dir, "numbered.pdf");

        PdfPageTools.AddPageNumbers(src, numbered, TestContext.Current.CancellationToken);

        Assert.True(File.Exists(numbered));
        Assert.True(new FileInfo(numbered).Length > 0);
        Assert.Equal(2, PdfPageTools.PageCount(numbered));
    }
}
