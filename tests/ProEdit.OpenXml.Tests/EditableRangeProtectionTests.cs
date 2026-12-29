using System;
using System.IO;
using System.Linq;
using ProEdit.Documents;
using ProEdit.OpenXml;
using Xunit;

namespace ProEdit.OpenXml.Tests;

public sealed class EditableRangeProtectionTests
{
    [Fact]
    public void RoundTrip_PreservesProtectionAndEditableRanges()
    {
        var path = Path.Combine(Path.GetTempPath(), $"proedit-editable-range-{Guid.NewGuid():N}.docx");
        try
        {
            var document = new Document();
            document.Blocks.Clear();
            document.Blocks.Add(new ParagraphBlock("Alpha"));
            document.Blocks.Add(new ParagraphBlock("Beta"));
            document.Protection.EditMode = "readOnly";
            document.Protection.Enforcement = true;
            document.EditableRanges[7] = new EditableRange
            {
                Id = 7,
                EditorGroup = "everyone",
                StartParagraphIndex = 0,
                StartOffset = 1,
                EndParagraphIndex = 1,
                EndOffset = 3
            };

            new DocxExporter().Save(document, path);

            using (var package = System.IO.Packaging.Package.Open(path, FileMode.Open, FileAccess.Read))
            {
                var part = package.GetPart(new Uri("/word/document.xml", UriKind.Relative));
                using var reader = new StreamReader(part.GetStream());
                var xml = reader.ReadToEnd();
                Assert.Contains("permStart", xml);
                Assert.Contains("permEnd", xml);
                Assert.Contains("edGrp=\"everyone\"", xml);
            }

            var reopened = new DocxImporter().Load(path);
            Assert.Equal(EditProtectionMode.ReadOnly, reopened.Protection.Mode);
            Assert.True(reopened.Protection.IsEnforced);
            var range = Assert.Single(reopened.EditableRanges.Values);
            Assert.Equal(7, range.Id);
            Assert.Equal("everyone", range.EditorGroup);
            Assert.Equal(0, range.StartParagraphIndex);
            Assert.Equal(1, range.StartOffset);
            Assert.Equal(1, range.EndParagraphIndex);
            Assert.Equal(3, range.EndOffset);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Importer_ReadsCustomEditorPermissionRange()
    {
        var path = Path.Combine(Path.GetTempPath(), $"proedit-custom-range-{Guid.NewGuid():N}.docx");
        try
        {
            var document = new Document();
            document.Blocks.Clear();
            document.Blocks.Add(new ParagraphBlock("Fill me"));
            document.Protection.EditMode = "forms";
            document.Protection.Enforcement = true;
            document.EditableRanges[3] = new EditableRange
            {
                Id = 3,
                EditorGroup = "custom",
                Editor = "alice",
                StartParagraphIndex = 0,
                StartOffset = 0,
                EndParagraphIndex = 0,
                EndOffset = 7
            };

            new DocxExporter().Save(document, path);
            var reopened = new DocxImporter().Load(path);
            var range = Assert.Single(reopened.EditableRanges.Values);
            Assert.Equal("custom", range.EditorGroup);
            Assert.Equal("alice", range.Editor);
            Assert.True(range.AllowsPrincipal("alice"));
            Assert.False(range.AllowsPrincipal("bob"));
            Assert.True(range.Contains(new TextRange(new TextPosition(0, 0), new TextPosition(0, 7))));
            Assert.False(range.Contains(new TextRange(new TextPosition(0, 0), new TextPosition(0, 8))));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
