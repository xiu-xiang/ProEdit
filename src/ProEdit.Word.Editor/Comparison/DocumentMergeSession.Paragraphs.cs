using System.Text;
using ProEdit.Documents;
using ProEdit.Editing;
using ParagraphAtom = ProEdit.Word.Editor.Comparison.DocumentComparisonSession.ParagraphAtom;

namespace ProEdit.Word.Editor.Comparison;

internal sealed partial class DocumentMergeSession
{
    private readonly record struct ParagraphMergeContext(int SectionIndex, int BaselineBlockIndex, string? Location)
    {
        public string Describe(string message)
        {
            return Location is null ? message : $"Table {Location}: {message}";
        }
    }

    private sealed class AtomDiffSide
    {
        public bool[] Kept { get; private init; } = Array.Empty<bool>();
        public ParagraphAtom?[] AtomAt { get; private init; } = Array.Empty<ParagraphAtom?>();
        public List<ParagraphAtom>?[] InsertionsBefore { get; private init; } = Array.Empty<List<ParagraphAtom>?>();

        public static AtomDiffSide Compute(List<ParagraphAtom> baseline, List<ParagraphAtom> side)
        {
            var result = new AtomDiffSide
            {
                Kept = new bool[baseline.Count],
                AtomAt = new ParagraphAtom?[baseline.Count],
                InsertionsBefore = new List<ParagraphAtom>?[baseline.Count + 1]
            };
            var operations = ComparisonSequenceDiff.Diff(
                baseline,
                side,
                DocumentComparisonSession.AreAtomsEquivalentForDiff);
            var basePosition = 0;
            foreach (var operation in operations)
            {
                switch (operation.Kind)
                {
                    case ComparisonDiffOperationKind.Equal:
                        result.Kept[operation.SourceIndex] = true;
                        result.AtomAt[operation.SourceIndex] = side[operation.TargetIndex];
                        basePosition = operation.SourceIndex + 1;
                        break;
                    case ComparisonDiffOperationKind.Delete:
                        basePosition = operation.SourceIndex + 1;
                        break;
                    case ComparisonDiffOperationKind.Insert:
                        (result.InsertionsBefore[basePosition] ??= new List<ParagraphAtom>())
                            .Add(side[operation.TargetIndex]);
                        break;
                }
            }

            return result;
        }
    }

    private List<Block> MergeParagraphs(
        ParagraphBlock baseline,
        ParagraphBlock local,
        ParagraphBlock remote,
        ParagraphMergeContext context)
    {
        if (!DocumentComparisonSession.TryBuildAtoms(baseline, out var baselineAtoms)
            || !DocumentComparisonSession.TryBuildAtoms(local, out var localAtoms)
            || !DocumentComparisonSession.TryBuildAtoms(remote, out var remoteAtoms))
        {
            _diagnostics.Add(new DocumentMergeDiagnostic(
                DocumentMergeDiagnosticKind.UnsupportedComplexInline,
                "Paragraph contains complex inline content or floating objects; merged as a block conflict."));
            return ResolveWholeBlockConflict(
                DocumentMergeConflictKind.Block,
                context,
                "Paragraph contains complex inline content or floating objects.",
                baseline,
                local,
                remote);
        }

        var localFormattingSame = DocumentComparisonSession.AreParagraphFormattingEquivalent(baseline, local);
        var remoteFormattingSame = DocumentComparisonSession.AreParagraphFormattingEquivalent(baseline, remote);
        ParagraphBlock formattingSource;
        if (localFormattingSame && remoteFormattingSame)
        {
            formattingSource = baseline;
        }
        else if (localFormattingSame)
        {
            formattingSource = remote;
            _statistics.AppliedRemoteChanges++;
        }
        else if (remoteFormattingSame)
        {
            formattingSource = local;
            _statistics.AppliedLocalChanges++;
        }
        else if (DocumentComparisonSession.AreParagraphFormattingEquivalent(local, remote))
        {
            formattingSource = local;
            _statistics.AutoMergedBlocks++;
        }
        else
        {
            return ResolveWholeBlockConflict(
                DocumentMergeConflictKind.ParagraphFormatting,
                context,
                "Paragraph formatting changed differently on both sides.",
                baseline,
                local,
                remote);
        }

        var localSide = AtomDiffSide.Compute(baselineAtoms, localAtoms);
        var remoteSide = AtomDiffSide.Compute(baselineAtoms, remoteAtoms);

        // 先扫描同一字符位置双方格式改动不一致的情况，整体段落交由用户选择。
        for (var position = 0; position < baselineAtoms.Count; position++)
        {
            if (!localSide.Kept[position] || !remoteSide.Kept[position] || baselineAtoms[position].IsImage)
            {
                continue;
            }

            var baseAtom = baselineAtoms[position];
            var localAtom = localSide.AtomAt[position]!;
            var remoteAtom = remoteSide.AtomAt[position]!;
            var localSame = AreAtomFormatsEquivalent(baseAtom, localAtom);
            var remoteSame = AreAtomFormatsEquivalent(baseAtom, remoteAtom);
            if (!localSame && !remoteSame && !AreAtomFormatsEquivalent(localAtom, remoteAtom))
            {
                return ResolveWholeBlockConflict(
                    DocumentMergeConflictKind.ParagraphFormatting,
                    context,
                    "Text formatting changed differently on both sides.",
                    baseline,
                    local,
                    remote);
            }
        }

        // 删除与相邻插入/替换视为重叠修改，避免静默丢失一方内容。
        for (var position = 0; position < baselineAtoms.Count; position++)
        {
            var localDeleted = !localSide.Kept[position];
            var remoteDeleted = !remoteSide.Kept[position];
            if (!localDeleted && !remoteDeleted)
            {
                continue;
            }

            if (localDeleted && !remoteDeleted && HasInsertionsNearby(remoteSide, position))
            {
                return ResolveWholeBlockConflict(
                    DocumentMergeConflictKind.DeleteModify,
                    context,
                    "Local deleted text that remote modified.",
                    baseline,
                    local,
                    remote);
            }

            if (remoteDeleted && !localDeleted && HasInsertionsNearby(localSide, position))
            {
                return ResolveWholeBlockConflict(
                    DocumentMergeConflictKind.DeleteModify,
                    context,
                    "Remote deleted text that local modified.",
                    baseline,
                    local,
                    remote);
            }

            if (localDeleted && remoteDeleted)
            {
                var localInsertedAfter = HasInsertionsAt(localSide, position + 1);
                var remoteInsertedAfter = HasInsertionsAt(remoteSide, position + 1);
                if (localInsertedAfter != remoteInsertedAfter)
                {
                    return ResolveWholeBlockConflict(
                        DocumentMergeConflictKind.DeleteModify,
                        context,
                        localInsertedAfter
                            ? "Remote deleted text that local replaced."
                            : "Local deleted text that remote replaced.",
                        baseline,
                        local,
                        remote);
                }
            }
        }

        var mergedAtoms = new List<ParagraphAtom>();
        for (var position = 0; position <= baselineAtoms.Count; position++)
        {
            MergeAtomInsertions(
                context,
                position,
                localSide.InsertionsBefore[position],
                remoteSide.InsertionsBefore[position],
                mergedAtoms);
            if (position == baselineAtoms.Count)
            {
                break;
            }

            var baseAtom = baselineAtoms[position];
            var localKept = localSide.Kept[position];
            var remoteKept = remoteSide.Kept[position];
            if (localKept && remoteKept)
            {
                if (baseAtom.IsImage)
                {
                    mergedAtoms.Add(baseAtom);
                    continue;
                }

                var localAtom = localSide.AtomAt[position]!;
                var remoteAtom = remoteSide.AtomAt[position]!;
                var localSame = AreAtomFormatsEquivalent(baseAtom, localAtom);
                var remoteSame = AreAtomFormatsEquivalent(baseAtom, remoteAtom);
                if (localSame && remoteSame)
                {
                    mergedAtoms.Add(baseAtom);
                }
                else if (localSame)
                {
                    mergedAtoms.Add(remoteAtom);
                }
                else
                {
                    mergedAtoms.Add(localAtom);
                }
            }
            else if (localKept)
            {
                var localAtom = localSide.AtomAt[position]!;
                if (baseAtom.IsImage || AreAtomFormatsEquivalent(baseAtom, localAtom))
                {
                    continue;
                }

                var resolution = ResolveConflict(
                    DocumentMergeConflictKind.DeleteModify,
                    context.SectionIndex,
                    context.BaselineBlockIndex,
                    context.Describe("Remote deleted text that local formatted."),
                    baseAtom.Text,
                    localAtom.Text,
                    "(deleted)");
                if (resolution is DocumentMergeResolutionKind.Local or DocumentMergeResolutionKind.KeepBoth)
                {
                    mergedAtoms.Add(localAtom);
                }
            }
            else if (remoteKept)
            {
                var remoteAtom = remoteSide.AtomAt[position]!;
                if (baseAtom.IsImage || AreAtomFormatsEquivalent(baseAtom, remoteAtom))
                {
                    continue;
                }

                var resolution = ResolveConflict(
                    DocumentMergeConflictKind.DeleteModify,
                    context.SectionIndex,
                    context.BaselineBlockIndex,
                    context.Describe("Local deleted text that remote formatted."),
                    baseAtom.Text,
                    "(deleted)",
                    remoteAtom.Text);
                if (resolution is DocumentMergeResolutionKind.Remote or DocumentMergeResolutionKind.KeepBoth)
                {
                    mergedAtoms.Add(remoteAtom);
                }
            }
        }

        var paragraph = new ParagraphBlock();
        DocumentComparisonSession.CopyParagraphFormatting(formattingSource, paragraph);
        foreach (var atom in mergedAtoms)
        {
            if (atom.IsImage)
            {
                paragraph.Inlines.Add(DocumentClone.CloneInline(atom.Image!));
            }
            else
            {
                DocumentComparisonSession.AppendRun(
                    paragraph.Inlines,
                    atom.Text,
                    atom.Style,
                    atom.StyleId,
                    atom.Hyperlink);
            }
        }

        paragraph.Text = DocumentEditHelpers.GetParagraphText(paragraph);
        _statistics.AutoMergedBlocks++;
        return new List<Block> { paragraph };
    }

    private void MergeAtomInsertions(
        ParagraphMergeContext context,
        int position,
        List<ParagraphAtom>? localAtoms,
        List<ParagraphAtom>? remoteAtoms,
        List<ParagraphAtom> output)
    {
        var hasLocal = localAtoms is { Count: > 0 };
        var hasRemote = remoteAtoms is { Count: > 0 };
        if (!hasLocal && !hasRemote)
        {
            return;
        }

        if (!hasRemote)
        {
            output.AddRange(localAtoms!);
            return;
        }

        if (!hasLocal)
        {
            output.AddRange(remoteAtoms!);
            return;
        }

        if (AreAtomListsEquivalent(localAtoms!, remoteAtoms!))
        {
            output.AddRange(localAtoms!);
            return;
        }

        var resolution = ResolveConflict(
            DocumentMergeConflictKind.ParagraphText,
            context.SectionIndex,
            context.BaselineBlockIndex,
            context.Describe($"Both sides inserted different text at character position {position}."),
            string.Empty,
            JoinAtoms(localAtoms!),
            JoinAtoms(remoteAtoms!));
        switch (resolution)
        {
            case DocumentMergeResolutionKind.Remote:
                output.AddRange(remoteAtoms!);
                break;
            case DocumentMergeResolutionKind.KeepBoth:
                output.AddRange(localAtoms!);
                output.Add(new ParagraphAtom { Text = " " });
                output.AddRange(remoteAtoms!);
                break;
            default:
                output.AddRange(localAtoms!);
                break;
        }
    }

    private List<Block> ResolveWholeBlockConflict(
        DocumentMergeConflictKind kind,
        ParagraphMergeContext context,
        string description,
        ParagraphBlock baseline,
        ParagraphBlock local,
        ParagraphBlock remote)
    {
        var resolution = ResolveConflict(
            kind,
            context.SectionIndex,
            context.BaselineBlockIndex,
            context.Describe(description),
            DescribeParagraph(baseline),
            DescribeParagraph(local),
            DescribeParagraph(remote));
        return resolution switch
        {
            DocumentMergeResolutionKind.Remote => new List<Block> { CloneParagraph(remote) },
            DocumentMergeResolutionKind.KeepBoth => new List<Block> { CloneParagraph(local), CloneParagraph(remote) },
            _ => new List<Block> { CloneParagraph(local) }
        };
    }

    private void MergeTables(
        TableBlock baseline,
        TableBlock local,
        TableBlock remote,
        int sectionIndex,
        int baselineBlockIndex)
    {
        if (!CanMergeTableCells(baseline, local, remote))
        {
            var resolution = ResolveConflict(
                DocumentMergeConflictKind.Table,
                sectionIndex,
                baselineBlockIndex,
                "Table structure or formatting changed incompatibly; cannot merge cell by cell.",
                DescribeTable(baseline),
                DescribeTable(local),
                DescribeTable(remote));
            if (resolution == DocumentMergeResolutionKind.Remote)
            {
                AddClonedBlock(remote);
            }
            else if (resolution == DocumentMergeResolutionKind.KeepBoth)
            {
                AddClonedBlock(local);
                AddClonedBlock(remote);
            }
            else
            {
                AddClonedBlock(local);
            }

            return;
        }

        var mergedTable = (TableBlock)DocumentClone.CloneBlock(baseline);
        for (var rowIndex = 0; rowIndex < baseline.Rows.Count; rowIndex++)
        {
            var baselineRow = baseline.Rows[rowIndex];
            var localRow = local.Rows[rowIndex];
            var remoteRow = remote.Rows[rowIndex];
            var mergedRow = mergedTable.Rows[rowIndex];
            for (var cellIndex = 0; cellIndex < baselineRow.Cells.Count; cellIndex++)
            {
                var baselineCell = baselineRow.Cells[cellIndex];
                var localCell = localRow.Cells[cellIndex];
                var remoteCell = remoteRow.Cells[cellIndex];
                var mergedCell = mergedRow.Cells[cellIndex];
                var outputParagraphs = new List<ParagraphBlock>();
                for (var blockIndex = 0; blockIndex < baselineCell.Blocks.Count; blockIndex++)
                {
                    var baselineParagraph = (ParagraphBlock)baselineCell.Blocks[blockIndex];
                    var localParagraph = (ParagraphBlock)localCell.Blocks[blockIndex];
                    var remoteParagraph = (ParagraphBlock)remoteCell.Blocks[blockIndex];
                    if (DocumentComparisonSession.AreParagraphsEquivalent(baselineParagraph, localParagraph)
                        && DocumentComparisonSession.AreParagraphsEquivalent(baselineParagraph, remoteParagraph))
                    {
                        outputParagraphs.Add(CloneParagraph(baselineParagraph));
                    }
                    else if (DocumentComparisonSession.AreParagraphsEquivalent(baselineParagraph, localParagraph))
                    {
                        outputParagraphs.Add(CloneParagraph(remoteParagraph));
                        _statistics.AppliedRemoteChanges++;
                    }
                    else if (DocumentComparisonSession.AreParagraphsEquivalent(baselineParagraph, remoteParagraph))
                    {
                        outputParagraphs.Add(CloneParagraph(localParagraph));
                        _statistics.AppliedLocalChanges++;
                    }
                    else if (DocumentComparisonSession.AreParagraphsEquivalent(localParagraph, remoteParagraph))
                    {
                        outputParagraphs.Add(CloneParagraph(localParagraph));
                        _statistics.AutoMergedBlocks++;
                    }
                    else
                    {
                        var merged = MergeParagraphs(
                            baselineParagraph,
                            localParagraph,
                            remoteParagraph,
                            new ParagraphMergeContext(
                                sectionIndex,
                                baselineBlockIndex,
                                $"row {rowIndex + 1} cell {cellIndex + 1} paragraph {blockIndex + 1}"));
                        foreach (var block in merged)
                        {
                            if (block is ParagraphBlock paragraph)
                            {
                                outputParagraphs.Add(paragraph);
                            }
                        }
                    }
                }

                mergedCell.Paragraphs.Clear();
                foreach (var paragraph in outputParagraphs)
                {
                    mergedCell.Paragraphs.Add(paragraph);
                }
            }
        }

        _result.Blocks.Add(mergedTable);
    }

    private static bool CanMergeTableCells(TableBlock baseline, TableBlock local, TableBlock remote)
    {
        if (!string.Equals(baseline.StyleId, local.StyleId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(baseline.StyleId, remote.StyleId, StringComparison.OrdinalIgnoreCase)
            || !DocumentComparisonSession.AreTablePropertiesEquivalent(baseline.Properties, local.Properties)
            || !DocumentComparisonSession.AreTablePropertiesEquivalent(baseline.Properties, remote.Properties)
            || baseline.Rows.Count != local.Rows.Count
            || baseline.Rows.Count != remote.Rows.Count)
        {
            return false;
        }

        for (var rowIndex = 0; rowIndex < baseline.Rows.Count; rowIndex++)
        {
            var baselineRow = baseline.Rows[rowIndex];
            var localRow = local.Rows[rowIndex];
            var remoteRow = remote.Rows[rowIndex];
            if (!DocumentComparisonSession.AreRowPropertiesEquivalent(baselineRow.Properties, localRow.Properties)
                || !DocumentComparisonSession.AreRowPropertiesEquivalent(baselineRow.Properties, remoteRow.Properties)
                || baselineRow.Cells.Count != localRow.Cells.Count
                || baselineRow.Cells.Count != remoteRow.Cells.Count)
            {
                return false;
            }

            for (var cellIndex = 0; cellIndex < baselineRow.Cells.Count; cellIndex++)
            {
                var baselineCell = baselineRow.Cells[cellIndex];
                var localCell = localRow.Cells[cellIndex];
                var remoteCell = remoteRow.Cells[cellIndex];
                if (baselineCell.ColumnSpan != localCell.ColumnSpan
                    || baselineCell.ColumnSpan != remoteCell.ColumnSpan
                    || baselineCell.VerticalMerge != localCell.VerticalMerge
                    || baselineCell.VerticalMerge != remoteCell.VerticalMerge
                    || !DocumentComparisonSession.AreCellPropertiesEquivalent(baselineCell.Properties, localCell.Properties)
                    || !DocumentComparisonSession.AreCellPropertiesEquivalent(baselineCell.Properties, remoteCell.Properties)
                    || baselineCell.Blocks.Count != localCell.Blocks.Count
                    || baselineCell.Blocks.Count != remoteCell.Blocks.Count)
                {
                    return false;
                }

                for (var blockIndex = 0; blockIndex < baselineCell.Blocks.Count; blockIndex++)
                {
                    if (baselineCell.Blocks[blockIndex] is not ParagraphBlock baselineParagraph
                        || localCell.Blocks[blockIndex] is not ParagraphBlock localParagraph
                        || remoteCell.Blocks[blockIndex] is not ParagraphBlock remoteParagraph
                        || !DocumentComparisonSession.TryBuildAtoms(baselineParagraph, out _)
                        || !DocumentComparisonSession.TryBuildAtoms(localParagraph, out _)
                        || !DocumentComparisonSession.TryBuildAtoms(remoteParagraph, out _))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool AreAtomFormatsEquivalent(ParagraphAtom left, ParagraphAtom right)
    {
        if (left.IsImage || right.IsImage)
        {
            return left.IsImage && right.IsImage
                   && DocumentComparisonSession.AreImagesEquivalent(left.Image!, right.Image!);
        }

        return DocumentComparisonSession.AreTextStylesEquivalent(
                   left.Style,
                   left.StyleId,
                   right.Style,
                   right.StyleId)
               && Equals(left.Hyperlink, right.Hyperlink);
    }

    private static bool HasInsertionsNearby(AtomDiffSide side, int position)
    {
        return HasInsertionsAt(side, position) || HasInsertionsAt(side, position + 1);
    }

    private static bool HasInsertionsAt(AtomDiffSide side, int position)
    {
        return position >= 0
               && position < side.InsertionsBefore.Length
               && side.InsertionsBefore[position] is { Count: > 0 };
    }

    private static bool AreAtomListsEquivalent(List<ParagraphAtom> left, List<ParagraphAtom> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!AreAtomFormatsEquivalent(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string JoinAtoms(IReadOnlyList<ParagraphAtom> atoms)
    {
        var builder = new StringBuilder();
        foreach (var atom in atoms)
        {
            builder.Append(atom.IsImage ? DocumentConstants.ObjectReplacementChar.ToString() : atom.Text);
        }

        return Truncate(builder.ToString(), 200);
    }

    private static string DescribeParagraph(ParagraphBlock paragraph)
    {
        return Truncate(DocumentEditHelpers.GetParagraphText(paragraph), 200);
    }

    private static ParagraphBlock CloneParagraph(ParagraphBlock paragraph)
    {
        return (ParagraphBlock)DocumentClone.CloneBlock(paragraph);
    }
}
