using System.Linq;
using ProEdit.Documents;
using ProEdit.Layout;
using Xunit;

namespace ProEdit.Layout.Tests;

public sealed class LineBreakingTests
{
    [Theory]
    [InlineData("证实已开发正在生产")]
    [InlineData("最终可采量")]
    public void Uax14LineBreaker_DoesNotIncludeOverflowingBoundary(string text)
    {
        // 首个超宽的合法断点和段末断点都必须先检查宽度。
        var options = new LineBreakOptions(new DocumentCompatibilitySettings());
        var lines = Uax14LineBreaker.BreakParagraph(text, 4f, 4f, options, (_, length) => length, (_, length) => length).ToArray();
        Assert.All(lines, line => Assert.InRange(line.Length, 1, 4));
        Assert.Equal(text, string.Concat(lines.Select(line => line.Text(text))));
    }

    [Fact]
    public void Uax14LineBreaker_BreaksOnHyphen()
    {
        var text = "alpha-beta";
        var options = new LineBreakOptions(new DocumentCompatibilitySettings());

        var lines = Uax14LineBreaker.BreakParagraph(
            text,
            6f,
            6f,
            options,
            (_, length) => length,
            (_, length) => length).ToList();

        Assert.Equal(new[] { "alpha-", "beta" }, lines.Select(line => line.Text(text)).ToArray());
    }

    [Fact]
    public void Uax14LineBreaker_BreaksOnCrLf()
    {
        var text = "alpha\r\nbeta";
        var options = new LineBreakOptions(new DocumentCompatibilitySettings());

        var lines = Uax14LineBreaker.BreakParagraph(
            text,
            20f,
            20f,
            options,
            (_, length) => length,
            (_, length) => length).ToList();

        Assert.Equal(new[] { "alpha", "beta" }, lines.Select(line => line.Text(text)).ToArray());
    }
}
