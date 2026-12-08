using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class ContentControlEditingTests
{
    [Fact]
    public void CheckBoxContentControl_TogglesOnActivate()
    {
        var properties = new ContentControlProperties
        {
            Id = 1,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.CheckBox,
            IsChecked = false,
            ShowingPlaceholder = true
        };
        var session = CreateSessionWithContentControl(properties);
        Assert.True(session.TryGetContentControlAtCaret(out var hit));

        var updated = session.TryActivateContentControl(hit, ContentControlActivationSource.Keyboard, EditorModifiers.None, null);

        Assert.True(updated);
        Assert.True(properties.IsChecked);
        Assert.False(properties.ShowingPlaceholder ?? true);
    }

    [Fact]
    public void DropDownContentControl_CyclesSelection()
    {
        var properties = new ContentControlProperties
        {
            Id = 2,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.DropDownList,
            SelectedValue = "A"
        };
        properties.Items.Add(new ContentControlListItem { Value = "A" });
        properties.Items.Add(new ContentControlListItem { Value = "B" });

        var session = CreateSessionWithContentControl(properties);
        Assert.True(session.TryGetContentControlAtCaret(out var hit));

        var updated = session.TryActivateContentControl(hit, ContentControlActivationSource.Keyboard, EditorModifiers.None, null);

        Assert.True(updated);
        Assert.Equal("B", properties.SelectedValue);
    }

    [Fact]
    public void LockedContentControl_DoesNotActivate()
    {
        var properties = new ContentControlProperties
        {
            Id = 3,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.CheckBox,
            IsChecked = false,
            Lock = "contentLocked"
        };
        var session = CreateSessionWithContentControl(properties);
        Assert.True(session.TryGetContentControlAtCaret(out var hit));

        var updated = session.TryActivateContentControl(hit, ContentControlActivationSource.Keyboard, EditorModifiers.None, null);

        Assert.False(updated);
        Assert.False(properties.IsChecked);
    }

    [Fact]
    public void LockedContentControl_TextEditingAndFormattingAreBlocked()
    {
        var properties = new ContentControlProperties
        {
            Id = 4,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.None,
            Lock = "contentLocked"
        };
        var session = CreateSessionWithContentControl(properties);
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        session.InsertText("Y");
        session.DeleteForward();
        var formatter = new ProEdit.Word.Editor.Editing.EditorTextFormattingApplier(session);
        Assert.False(formatter.Apply(static style => style.FontWeight = DocFontWeight.Bold));

        var paragraph = session.Document.GetParagraph(0);
        Assert.Equal("X", DocumentEditHelpers.GetParagraphText(paragraph));
        var run = Assert.Single(paragraph.Inlines.OfType<RunInline>());
        Assert.NotEqual(DocFontWeight.Bold, run.Style?.FontWeight);
    }

    [Fact]
    public void SdtLockedControl_AllowsContentEditing()
    {
        var properties = new ContentControlProperties
        {
            Id = 5,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.None,
            Lock = "sdtLocked"
        };
        var session = CreateSessionWithContentControl(properties);
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        session.InsertText("Y");

        Assert.Equal("YX", DocumentEditHelpers.GetParagraphText(session.Document.GetParagraph(0)));
    }

    [Fact]
    public void DateContentControl_UsesDocumentLanguageForDisplay()
    {
        var document = new Document();
        document.DefaultTextStyle.Language = "de-DE";
        var properties = new ContentControlProperties
        {
            Id = 6,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.Date,
            FullDate = "2026-12-07T00:00:00+00:00"
        };

        var value = ContentControlValueResolver.ResolveContentControlValue(properties, document);

        Assert.Equal("07.12.2026", value);
    }

    [Fact]
    public void SdtLockedControl_DeletingWholeControlIsBlocked()
    {
        var properties = new ContentControlProperties
        {
            Id = 7,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.None,
            Lock = "sdtLocked"
        };
        var session = CreateSessionWithContentControl(properties, trailingText: "Y");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 2)));

        session.DeleteForward();

        var paragraph = session.Document.GetParagraph(0);
        Assert.Equal("XY", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Contains(paragraph.Inlines, inline => inline is ContentControlStartInline);
        Assert.Contains(paragraph.Inlines, inline => inline is ContentControlEndInline);
    }

    [Fact]
    public void SdtLockedControl_AllowsDeletingContentOnly()
    {
        var properties = new ContentControlProperties
        {
            Id = 8,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.None,
            Lock = "sdtLocked"
        };
        var session = CreateSessionWithContentControl(properties, trailingText: "Y");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 1)));

        session.DeleteForward();

        var paragraph = session.Document.GetParagraph(0);
        Assert.Equal("Y", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Contains(paragraph.Inlines, inline => inline is ContentControlStartInline);
        Assert.Contains(paragraph.Inlines, inline => inline is ContentControlEndInline);
    }

    [Fact]
    public void ContentControlWithMissingDataBinding_ActivationFails()
    {
        var properties = new ContentControlProperties
        {
            Id = 9,
            Kind = ContentControlKind.Run,
            DataType = ContentControlDataType.CheckBox,
            IsChecked = false,
            DataBinding = new ContentControlDataBinding
            {
                StoreItemId = "{missing-store}",
                XPath = "/root/value"
            }
        };
        var session = CreateSessionWithContentControl(properties);
        Assert.True(session.TryGetContentControlAtCaret(out var hit));

        var updated = session.TryActivateContentControl(
            hit,
            ContentControlActivationSource.Keyboard,
            EditorModifiers.None,
            null);

        Assert.False(updated);
        Assert.False(properties.IsChecked);
    }

    private static EditorController CreateSessionWithContentControl(
        ContentControlProperties properties,
        string trailingText = "")
    {
        var document = new Document();
        var paragraph = document.GetParagraph(0);
        paragraph.Text = string.Empty;
        paragraph.Inlines.Clear();
        paragraph.Inlines.Add(new ContentControlStartInline(properties));
        paragraph.Inlines.Add(new RunInline("X"));
        paragraph.Inlines.Add(new ContentControlEndInline(properties.Id));
        if (trailingText.Length > 0)
        {
            paragraph.Inlines.Add(new RunInline(trailingText));
        }

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.RefreshLayout();
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        return session;
    }
}
