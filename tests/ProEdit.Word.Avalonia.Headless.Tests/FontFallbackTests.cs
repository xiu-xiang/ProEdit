using System.Linq;
using SkiaSharp;
using ProEdit.Documents;
using ProEdit.Rendering.Skia;
using ProEdit.Word.Editor;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F13 字体回退诊断：缺失字体被替代时记录请求/实际字体，混合脚本仍能排版。
/// </summary>
public sealed class FontFallbackTests
{
    private const string MissingFamily = "ProEditMissingFontXYZ";

    [Fact]
    public void MissingFamily_RecordsSubstitutionAndEvent()
    {
        using var resolver = new SkiaDocumentFontResolver(new DocumentFonts());
        var events = new List<FontSubstitutionInfo>();
        resolver.FontSubstituted += (_, info) => events.Add(info);

        var typeface = resolver.ResolveTypeface(new TextStyle { FontFamily = MissingFamily, FontSize = 12f });

        Assert.NotNull(typeface);
        var substitution = Assert.Single(resolver.FontSubstitutions);
        Assert.Equal(MissingFamily, substitution.RequestedFamily);
        Assert.False(string.IsNullOrWhiteSpace(substitution.ResolvedFamily));
        Assert.Single(events);
    }

    [Fact]
    public void RepeatedResolution_DoesNotDuplicateDiagnostics()
    {
        using var resolver = new SkiaDocumentFontResolver(new DocumentFonts());
        var style = new TextStyle { FontFamily = MissingFamily, FontSize = 12f };

        resolver.ResolveTypeface(style);
        resolver.ResolveTypeface(style);

        Assert.Single(resolver.FontSubstitutions);
    }

    [Fact]
    public void ExistingFamily_DoesNotRecordSubstitution()
    {
        using var resolver = new SkiaDocumentFontResolver(new DocumentFonts());
        var family = SKTypeface.Default.FamilyName;
        Assert.False(string.IsNullOrWhiteSpace(family));

        var typeface = resolver.ResolveTypeface(new TextStyle { FontFamily = family, FontSize = 12f });

        Assert.NotNull(typeface);
        Assert.Empty(resolver.FontSubstitutions);
    }

    [Fact]
    public void MixedScriptLayout_WithMissingPrimaryFont_StillProducesLines()
    {
        const string text = "Hello 世界 مرحبا 😀 e\u0301";
        using var resolver = new SkiaDocumentFontResolver(new DocumentFonts());
        var measurer = new SkiaTextMeasurer { TypefaceResolver = resolver };

        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline(text, new TextStyleProperties { FontFamily = MissingFamily }));
        document.Blocks.Add(paragraph);

        var session = new EditorController(measurer, document);
        session.UpdateLayout(600, 400);

        var lines = session.Layout.Lines.Where(line => line.ParagraphIndex == 0).ToArray();
        Assert.NotEmpty(lines);
        Assert.Equal(text, string.Concat(lines.Select(line => line.Text)));
        Assert.Contains(resolver.FontSubstitutions, item => item.RequestedFamily == MissingFamily);

        var metrics = measurer.MeasureText(text, new TextStyle { FontFamily = MissingFamily, FontSize = 14f });
        Assert.True(metrics.Width > 0f);
        Assert.True(float.IsFinite(metrics.Width));
        Assert.True(metrics.Height > 0f);
    }
}
