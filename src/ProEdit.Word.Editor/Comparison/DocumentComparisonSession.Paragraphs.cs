using System.Globalization;
using System.Text;
using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Comparison;

internal sealed partial class DocumentComparisonSession
{
    internal sealed class ParagraphAtom
    {
        public bool IsImage { get; init; }
        public string Text { get; init; } = string.Empty;
        public TextStyleProperties? Style { get; init; }
        public string? StyleId { get; init; }
        public HyperlinkInfo? Hyperlink { get; init; }
        public ImageInline? Image { get; init; }
    }

    internal static bool TryBuildAtoms(ParagraphBlock paragraph, out List<ParagraphAtom> atoms)
    {
        atoms = new List<ParagraphAtom>();
        if (paragraph.FloatingObjects.Count > 0)
        {
            return false;
        }

        if (paragraph.Inlines.Count == 0)
        {
            AppendTextAtoms(paragraph.Text ?? string.Empty, null, null, null, atoms);
            return true;
        }

        foreach (var inline in paragraph.Inlines)
        {
            switch (inline)
            {
                case RunInline run:
                    AppendTextAtoms(run.Text.GetText(), run.Style, run.StyleId, run.Hyperlink, atoms);
                    break;
                case ImageInline image:
                    atoms.Add(new ParagraphAtom
                    {
                        IsImage = true,
                        Text = DocumentConstants.ObjectReplacementChar.ToString(),
                        Image = image
                    });
                    break;
                default:
                    // 形状、图表、公式、域、内容控件等复杂内联首版按整块替换处理。
                    return false;
            }
        }

        return true;
    }

    internal static void AppendTextAtoms(
        string text,
        TextStyleProperties? style,
        string? styleId,
        HyperlinkInfo? hyperlink,
        List<ParagraphAtom> atoms)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            atoms.Add(new ParagraphAtom
            {
                Text = enumerator.GetTextElement(),
                Style = style,
                StyleId = styleId,
                Hyperlink = hyperlink
            });
        }
    }

    internal static bool AreAtomsEquivalentForDiff(ParagraphAtom left, ParagraphAtom right)
    {
        if (left.IsImage || right.IsImage)
        {
            return left.IsImage && right.IsImage && AreImagesEquivalent(left.Image!, right.Image!);
        }

        return string.Equals(left.Text, right.Text, StringComparison.Ordinal);
    }

    internal static bool AreAtomsEquivalentIncludingFormatting(ParagraphAtom left, ParagraphAtom right)
    {
        if (left.IsImage || right.IsImage)
        {
            return left.IsImage && right.IsImage && AreImagesEquivalent(left.Image!, right.Image!);
        }

        return string.Equals(left.Text, right.Text, StringComparison.Ordinal)
               && AreTextStylesEquivalent(left.Style, left.StyleId, right.Style, right.StyleId)
               && Equals(left.Hyperlink, right.Hyperlink);
    }

    internal static void CopyParagraphFormatting(ParagraphBlock source, ParagraphBlock target)
    {
        target.StyleId = source.StyleId;
        target.ListInfo = source.ListInfo?.Clone();
        DocumentClone.CopyParagraphProperties(source.Properties, target.Properties);
    }

    private ParagraphBlock BuildDiffParagraph(ParagraphBlock source, ParagraphBlock target)
    {
        TryBuildAtoms(source, out var sourceAtoms);
        TryBuildAtoms(target, out var targetAtoms);
        var operations = ComparisonSequenceDiff.Diff(sourceAtoms, targetAtoms, AreAtomsEquivalentForDiff);

        var paragraph = new ParagraphBlock();
        CopyParagraphFormatting(target, paragraph);
        var inlines = paragraph.Inlines;
        var offset = 0;
        var index = 0;
        while (index < operations.Count)
        {
            var operation = operations[index];
            switch (operation.Kind)
            {
                case ComparisonDiffOperationKind.Equal:
                {
                    var sourceAtom = sourceAtoms[operation.SourceIndex];
                    var targetAtom = targetAtoms[operation.TargetIndex];
                    if (sourceAtom.IsImage)
                    {
                        inlines.Add(DocumentClone.CloneInline(sourceAtom.Image!));
                        offset += 1;
                        index++;
                        break;
                    }

                    var sameFormatting = AreTextStylesEquivalent(
                        sourceAtom.Style,
                        sourceAtom.StyleId,
                        targetAtom.Style,
                        targetAtom.StyleId);
                    if (sameFormatting || !_options.RecordFormatChanges)
                    {
                        var atom = sameFormatting ? sourceAtom : targetAtom;
                        AppendRun(inlines, atom.Text, atom.Style, atom.StyleId, atom.Hyperlink);
                        offset += atom.Text.Length;
                        index++;
                        break;
                    }

                    EmitFormatChangeGroup(operations, ref index, sourceAtoms, targetAtoms, inlines, ref offset);
                    break;
                }
                case ComparisonDiffOperationKind.Delete:
                {
                    var revision = CreateRevision(RevisionKind.Delete);
                    inlines.Add(new RevisionStartInline(revision));
                    while (index < operations.Count && operations[index].Kind == ComparisonDiffOperationKind.Delete)
                    {
                        var atom = sourceAtoms[operations[index].SourceIndex];
                        if (atom.IsImage)
                        {
                            inlines.Add(DocumentClone.CloneInline(atom.Image!));
                            offset += 1;
                        }
                        else
                        {
                            AppendRun(inlines, atom.Text, atom.Style, atom.StyleId, atom.Hyperlink);
                            offset += atom.Text.Length;
                        }

                        index++;
                    }

                    inlines.Add(new RevisionEndInline(revision.Kind, revision.Id));
                    break;
                }
                case ComparisonDiffOperationKind.Insert:
                {
                    var revision = CreateRevision(RevisionKind.Insert);
                    inlines.Add(new RevisionStartInline(revision));
                    while (index < operations.Count && operations[index].Kind == ComparisonDiffOperationKind.Insert)
                    {
                        var atom = targetAtoms[operations[index].TargetIndex];
                        if (atom.IsImage)
                        {
                            inlines.Add(DocumentClone.CloneInline(atom.Image!));
                            offset += 1;
                        }
                        else
                        {
                            AppendRun(inlines, atom.Text, atom.Style, atom.StyleId, atom.Hyperlink);
                            offset += atom.Text.Length;
                        }

                        index++;
                    }

                    inlines.Add(new RevisionEndInline(revision.Kind, revision.Id));
                    break;
                }
            }
        }

        paragraph.Text = DocumentEditHelpers.GetParagraphText(paragraph);
        return paragraph;
    }

    private void EmitFormatChangeGroup(
        List<ComparisonDiffOperation> operations,
        ref int index,
        List<ParagraphAtom> sourceAtoms,
        List<ParagraphAtom> targetAtoms,
        List<Inline> inlines,
        ref int offset)
    {
        var revision = CreateRevision(RevisionKind.FormatChange);
        _statistics.FormatChanges++;
        inlines.Add(new RevisionStartInline(revision));

        while (index < operations.Count)
        {
            var operation = operations[index];
            if (operation.Kind != ComparisonDiffOperationKind.Equal)
            {
                break;
            }

            var firstSource = sourceAtoms[operation.SourceIndex];
            var firstTarget = targetAtoms[operation.TargetIndex];
            if (firstSource.IsImage || firstTarget.IsImage
                || AreTextStylesEquivalent(firstSource.Style, firstSource.StyleId, firstTarget.Style, firstTarget.StyleId))
            {
                break;
            }

            var builder = new StringBuilder();
            var groupSourceStyle = firstSource.Style;
            var groupSourceStyleId = firstSource.StyleId;
            var groupTargetStyle = firstTarget.Style;
            var groupTargetStyleId = firstTarget.StyleId;
            while (index < operations.Count)
            {
                var candidate = operations[index];
                if (candidate.Kind != ComparisonDiffOperationKind.Equal)
                {
                    break;
                }

                var sourceAtom = sourceAtoms[candidate.SourceIndex];
                var targetAtom = targetAtoms[candidate.TargetIndex];
                if (sourceAtom.IsImage || targetAtom.IsImage
                    || AreTextStylesEquivalent(sourceAtom.Style, sourceAtom.StyleId, targetAtom.Style, targetAtom.StyleId)
                    || !AreTextStylesEquivalent(groupSourceStyle, groupSourceStyleId, sourceAtom.Style, sourceAtom.StyleId)
                    || !AreTextStylesEquivalent(groupTargetStyle, groupTargetStyleId, targetAtom.Style, targetAtom.StyleId))
                {
                    break;
                }

                builder.Append(targetAtom.Text);
                index++;
            }

            var text = builder.ToString();
            revision.FormatSnapshots.Add(new RevisionFormatSnapshot
            {
                StartOffset = offset,
                Length = text.Length,
                Style = groupSourceStyle?.Clone(),
                StyleId = groupSourceStyleId
            });
            inlines.Add(new RunInline(text, groupTargetStyle?.Clone())
            {
                StyleId = groupTargetStyleId,
                Hyperlink = CloneHyperlink(firstTarget.Hyperlink)
            });
            offset += text.Length;
        }

        inlines.Add(new RevisionEndInline(revision.Kind, revision.Id));
    }

    internal static HyperlinkInfo? CloneHyperlink(HyperlinkInfo? hyperlink)
    {
        return hyperlink is null
            ? null
            : new HyperlinkInfo(hyperlink.Uri, hyperlink.Anchor, hyperlink.Tooltip);
    }

    internal static void AppendRun(
        List<Inline> inlines,
        string text,
        TextStyleProperties? style,
        string? styleId,
        HyperlinkInfo? hyperlink)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (inlines.Count > 0
            && inlines[^1] is RunInline last
            && AreTextStylesEquivalent(last.Style, last.StyleId, style, styleId)
            && Equals(last.Hyperlink, hyperlink))
        {
            last.Text.Append(new TextBuffer(text));
            return;
        }

        inlines.Add(new RunInline(text, style?.Clone())
        {
            StyleId = styleId,
            Hyperlink = CloneHyperlink(hyperlink)
        });
    }
}
