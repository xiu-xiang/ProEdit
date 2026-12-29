using System.Text;
using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>
/// 单次三方合并会话：以基线为共同祖先，合并本地与对方修改；重叠修改形成冲突由解析器选择。
/// 输入文档只读，结果写入基线文档的深拷贝。
/// </summary>
internal sealed partial class DocumentMergeSession
{
    private const float BlockSimilarityThreshold = 0.4f;

    private readonly DocumentMergeRequest _request;
    private readonly Document _baseline;
    private readonly Document _local;
    private readonly Document _remote;
    private readonly string _fingerprint;
    private readonly Document _result;
    private readonly List<DocumentMergeConflict> _conflicts = new();
    private readonly List<DocumentMergeDiagnostic> _diagnostics = new();
    private readonly DocumentMergeStatistics _statistics = new();
    private bool _hasUnresolved;

    public DocumentMergeSession(
        DocumentMergeRequest request,
        string fingerprint,
        IEnumerable<DocumentMergeDiagnostic> diagnostics)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _baseline = request.Baseline;
        _local = request.Local;
        _remote = request.Remote;
        _fingerprint = fingerprint ?? throw new ArgumentNullException(nameof(fingerprint));
        _diagnostics.AddRange(diagnostics);
        _result = DocumentClone.Clone(_baseline);
    }

    public DocumentMergeResult Run()
    {
        if (HasRevisionMarkers(_baseline) || HasRevisionMarkers(_local) || HasRevisionMarkers(_remote))
        {
            _diagnostics.Add(new DocumentMergeDiagnostic(
                DocumentMergeDiagnosticKind.InputHasExistingRevisions,
                "Input documents contain existing revision markers; merge operates on their current content."));
        }

        DiagnoseStories();

        var baselineSlices = SplitSections(_baseline.Blocks);
        var localSlices = SplitSections(_local.Blocks);
        var remoteSlices = SplitSections(_remote.Blocks);
        if (baselineSlices.Count != localSlices.Count || baselineSlices.Count != remoteSlices.Count)
        {
            _diagnostics.Add(new DocumentMergeDiagnostic(
                DocumentMergeDiagnosticKind.UnsupportedSectionStructure,
                "Baseline, local and remote documents have different section counts; section structure changes are not merged in this slice."));
            return BuildResult(null);
        }

        _result.Blocks.Clear();
        for (var sectionIndex = 0; sectionIndex < baselineSlices.Count; sectionIndex++)
        {
            MergeSectionProperties(sectionIndex);
            MergeSectionContent(
                sectionIndex,
                baselineSlices[sectionIndex].Content,
                localSlices[sectionIndex].Content,
                remoteSlices[sectionIndex].Content);
            if (sectionIndex + 1 < baselineSlices.Count)
            {
                EmitMergedSectionBreak(
                    sectionIndex,
                    baselineSlices[sectionIndex].TerminatingBreak!,
                    localSlices[sectionIndex].TerminatingBreak!,
                    remoteSlices[sectionIndex].TerminatingBreak!);
            }
        }

        return BuildResult(_hasUnresolved ? null : _result);
    }

    private DocumentMergeResult BuildResult(Document? mergedDocument)
    {
        return new DocumentMergeResult(
            mergedDocument,
            _fingerprint,
            _conflicts,
            _diagnostics,
            _hasUnresolved,
            _statistics);
    }

    private sealed class SectionSlice
    {
        public List<Block> Content { get; } = new();
        public SectionBreakBlock? TerminatingBreak { get; set; }
    }

    private static List<SectionSlice> SplitSections(IReadOnlyList<Block> blocks)
    {
        var slices = new List<SectionSlice>();
        var current = new SectionSlice();
        foreach (var block in blocks)
        {
            if (block is SectionBreakBlock sectionBreak)
            {
                current.TerminatingBreak = sectionBreak;
                slices.Add(current);
                current = new SectionSlice();
                continue;
            }

            current.Content.Add(block);
        }

        slices.Add(current);
        return slices;
    }

    private void MergeSectionProperties(int sectionIndex)
    {
        var baseProperties = _baseline.GetSection(sectionIndex).Properties;
        var localProperties = _local.GetSection(sectionIndex).Properties;
        var remoteProperties = _remote.GetSection(sectionIndex).Properties;
        SectionProperties chosen;
        if (DocumentComparisonSession.AreSectionPropertiesEquivalent(baseProperties, localProperties)
            && DocumentComparisonSession.AreSectionPropertiesEquivalent(baseProperties, remoteProperties))
        {
            chosen = baseProperties;
        }
        else if (DocumentComparisonSession.AreSectionPropertiesEquivalent(baseProperties, localProperties))
        {
            chosen = remoteProperties;
            _statistics.AppliedRemoteChanges++;
        }
        else if (DocumentComparisonSession.AreSectionPropertiesEquivalent(baseProperties, remoteProperties))
        {
            chosen = localProperties;
            _statistics.AppliedLocalChanges++;
        }
        else if (DocumentComparisonSession.AreSectionPropertiesEquivalent(localProperties, remoteProperties))
        {
            chosen = localProperties;
            _statistics.AutoMergedBlocks++;
        }
        else
        {
            var resolution = ResolveConflict(
                DocumentMergeConflictKind.SectionFormatting,
                sectionIndex,
                null,
                "Section properties changed differently on both sides.",
                DescribeSectionProperties(baseProperties),
                DescribeSectionProperties(localProperties),
                DescribeSectionProperties(remoteProperties));
            chosen = resolution == DocumentMergeResolutionKind.Remote ? remoteProperties : localProperties;
        }

        DocumentClone.CopySectionProperties(chosen, _result.GetSection(sectionIndex).Properties);
    }

    private void EmitMergedSectionBreak(
        int sectionIndex,
        SectionBreakBlock baseBreak,
        SectionBreakBlock localBreak,
        SectionBreakBlock remoteBreak)
    {
        var baseType = baseBreak.BreakType;
        var localType = localBreak.BreakType;
        var remoteType = remoteBreak.BreakType;
        SectionBreakType merged;
        if (localType == baseType && remoteType == baseType)
        {
            merged = baseType;
        }
        else if (localType == baseType)
        {
            merged = remoteType;
            _statistics.AppliedRemoteChanges++;
        }
        else if (remoteType == baseType)
        {
            merged = localType;
            _statistics.AppliedLocalChanges++;
        }
        else if (localType == remoteType)
        {
            merged = localType;
            _statistics.AutoMergedBlocks++;
        }
        else
        {
            var resolution = ResolveConflict(
                DocumentMergeConflictKind.SectionBreak,
                sectionIndex,
                null,
                "Section break type changed differently on both sides.",
                baseType.ToString(),
                localType.ToString(),
                remoteType.ToString());
            merged = resolution == DocumentMergeResolutionKind.Remote ? remoteType : localType;
        }

        var block = (SectionBreakBlock)DocumentClone.CloneBlock(baseBreak);
        block.BreakType = merged;
        block.SectionIndex = sectionIndex + 1;
        _result.Blocks.Add(block);
    }

    private void MergeSectionContent(
        int sectionIndex,
        List<Block> baselineBlocks,
        List<Block> localBlocks,
        List<Block> remoteBlocks)
    {
        var localAlignment = BuildBlockAlignment(baselineBlocks, localBlocks);
        var remoteAlignment = BuildBlockAlignment(baselineBlocks, remoteBlocks);
        for (var position = 0; position <= baselineBlocks.Count; position++)
        {
            MergeInsertions(
                sectionIndex,
                position,
                localAlignment.InsertionsBefore[position],
                remoteAlignment.InsertionsBefore[position]);
            if (position == baselineBlocks.Count)
            {
                break;
            }

            MergeBaselineBlock(sectionIndex, position, baselineBlocks[position], localAlignment, remoteAlignment);
        }
    }

    private sealed class BlockAlignment
    {
        public Block?[] Counterpart { get; }
        public bool[] IsModified { get; }
        public List<Block>?[] InsertionsBefore { get; }

        public BlockAlignment(int baselineCount)
        {
            Counterpart = new Block?[baselineCount];
            IsModified = new bool[baselineCount];
            InsertionsBefore = new List<Block>?[baselineCount + 1];
        }

        public void AddInsertion(int position, Block block)
        {
            (InsertionsBefore[position] ??= new List<Block>()).Add(block);
        }
    }

    private static BlockAlignment BuildBlockAlignment(List<Block> baselineBlocks, List<Block> sideBlocks)
    {
        var alignment = new BlockAlignment(baselineBlocks.Count);
        var operations = ComparisonSequenceDiff.Diff(
            baselineBlocks,
            sideBlocks,
            DocumentComparisonSession.AreBlocksEquivalent);
        var sourceGapIndices = new List<int>();
        var sourceGapBlocks = new List<Block>();
        var targetGapBlocks = new List<Block>();
        var consumedBaseline = 0;

        void FlushGap()
        {
            if (sourceGapBlocks.Count == 0 && targetGapBlocks.Count == 0)
            {
                return;
            }

            AlignGapMapping(sourceGapIndices, sourceGapBlocks, targetGapBlocks, consumedBaseline, alignment);
            sourceGapIndices.Clear();
            sourceGapBlocks.Clear();
            targetGapBlocks.Clear();
        }

        foreach (var operation in operations)
        {
            switch (operation.Kind)
            {
                case ComparisonDiffOperationKind.Equal:
                    FlushGap();
                    alignment.Counterpart[operation.SourceIndex] = sideBlocks[operation.TargetIndex];
                    alignment.IsModified[operation.SourceIndex] = false;
                    consumedBaseline = operation.SourceIndex + 1;
                    break;
                case ComparisonDiffOperationKind.Delete:
                    sourceGapIndices.Add(operation.SourceIndex);
                    sourceGapBlocks.Add(baselineBlocks[operation.SourceIndex]);
                    break;
                case ComparisonDiffOperationKind.Insert:
                    targetGapBlocks.Add(sideBlocks[operation.TargetIndex]);
                    break;
            }
        }

        FlushGap();
        return alignment;
    }

    private static void AlignGapMapping(
        List<int> sourceIndices,
        List<Block> sourceBlocks,
        List<Block> targetBlocks,
        int anchorPosition,
        BlockAlignment alignment)
    {
        var sourceCount = sourceBlocks.Count;
        var targetCount = targetBlocks.Count;
        if (sourceCount == 0)
        {
            foreach (var block in targetBlocks)
            {
                alignment.AddInsertion(anchorPosition, block);
            }

            return;
        }

        if (targetCount == 0)
        {
            return;
        }

        var similarity = new float[sourceCount, targetCount];
        for (var i = 0; i < sourceCount; i++)
        {
            for (var j = 0; j < targetCount; j++)
            {
                similarity[i, j] = DocumentComparisonSession.BlockSimilarity(sourceBlocks[i], targetBlocks[j]);
            }
        }

        var dp = new float[sourceCount + 1, targetCount + 1];
        for (var i = sourceCount - 1; i >= 0; i--)
        {
            for (var j = targetCount - 1; j >= 0; j--)
            {
                var best = Math.Max(dp[i + 1, j], dp[i, j + 1]);
                if (similarity[i, j] >= BlockSimilarityThreshold)
                {
                    var matchedScore = similarity[i, j] + dp[i + 1, j + 1];
                    if (matchedScore >= best)
                    {
                        best = matchedScore;
                    }
                }

                dp[i, j] = best;
            }
        }

        var sourceIndex = 0;
        var targetIndex = 0;
        var currentBaselinePosition = anchorPosition;
        var matchedPairs = new List<(int Source, int Target)>();
        var unmatchedSources = new List<int>();
        var unmatchedTargets = new List<(int Target, int Anchor)>();
        while (sourceIndex < sourceCount || targetIndex < targetCount)
        {
            if (sourceIndex < sourceCount && targetIndex < targetCount
                && similarity[sourceIndex, targetIndex] >= BlockSimilarityThreshold
                && Math.Abs(dp[sourceIndex, targetIndex]
                            - (similarity[sourceIndex, targetIndex] + dp[sourceIndex + 1, targetIndex + 1])) < 0.0001f)
            {
                matchedPairs.Add((sourceIndex, targetIndex));
                currentBaselinePosition = sourceIndices[sourceIndex] + 1;
                sourceIndex++;
                targetIndex++;
                continue;
            }

            if (sourceIndex < sourceCount
                && (targetIndex >= targetCount || dp[sourceIndex + 1, targetIndex] >= dp[sourceIndex, targetIndex + 1]))
            {
                unmatchedSources.Add(sourceIndex);
                currentBaselinePosition = sourceIndices[sourceIndex] + 1;
                sourceIndex++;
                continue;
            }

            unmatchedTargets.Add((targetIndex, currentBaselinePosition));
            targetIndex++;
        }

        foreach (var (source, target) in matchedPairs)
        {
            var baselineIndex = sourceIndices[source];
            alignment.Counterpart[baselineIndex] = targetBlocks[target];
            alignment.IsModified[baselineIndex] = !DocumentComparisonSession.AreBlocksEquivalent(
                sourceBlocks[source],
                targetBlocks[target]);
        }

        // 同一差异区域内未配对成功的源块与目标块按顺序视为修改，避免把“整块替换”误判为
        // 双方各自删除与新增，从而漏报删除/修改冲突。
        var pairCount = Math.Min(unmatchedSources.Count, unmatchedTargets.Count);
        for (var i = 0; i < pairCount; i++)
        {
            var baselineIndex = sourceIndices[unmatchedSources[i]];
            var targetIndexForPair = unmatchedTargets[i].Target;
            alignment.Counterpart[baselineIndex] = targetBlocks[targetIndexForPair];
            alignment.IsModified[baselineIndex] = !DocumentComparisonSession.AreBlocksEquivalent(
                sourceBlocks[unmatchedSources[i]],
                targetBlocks[targetIndexForPair]);
        }

        for (var i = pairCount; i < unmatchedTargets.Count; i++)
        {
            alignment.AddInsertion(unmatchedTargets[i].Anchor, targetBlocks[unmatchedTargets[i].Target]);
        }
    }

    private void MergeInsertions(
        int sectionIndex,
        int baselinePosition,
        List<Block>? localBlocks,
        List<Block>? remoteBlocks)
    {
        var hasLocal = localBlocks is { Count: > 0 };
        var hasRemote = remoteBlocks is { Count: > 0 };
        if (!hasLocal && !hasRemote)
        {
            return;
        }

        if (!hasRemote)
        {
            foreach (var block in localBlocks!)
            {
                AddClonedBlock(block);
            }

            _statistics.AppliedLocalChanges++;
            return;
        }

        if (!hasLocal)
        {
            foreach (var block in remoteBlocks!)
            {
                AddClonedBlock(block);
            }

            _statistics.AppliedRemoteChanges++;
            return;
        }

        if (AreBlockListsEquivalent(localBlocks!, remoteBlocks!))
        {
            foreach (var block in localBlocks!)
            {
                AddClonedBlock(block);
            }

            _statistics.AutoMergedBlocks++;
            return;
        }

        var resolution = ResolveConflict(
            DocumentMergeConflictKind.InsertedBlocks,
            sectionIndex,
            baselinePosition,
            "Both sides inserted different content at the same position.",
            string.Empty,
            DescribeBlocks(localBlocks!),
            DescribeBlocks(remoteBlocks!));
        switch (resolution)
        {
            case DocumentMergeResolutionKind.Remote:
                foreach (var block in remoteBlocks!)
                {
                    AddClonedBlock(block);
                }

                break;
            case DocumentMergeResolutionKind.KeepBoth:
                foreach (var block in localBlocks!)
                {
                    AddClonedBlock(block);
                }

                foreach (var block in remoteBlocks!)
                {
                    AddClonedBlock(block);
                }

                break;
            default:
                foreach (var block in localBlocks!)
                {
                    AddClonedBlock(block);
                }

                break;
        }
    }

    private void MergeBaselineBlock(
        int sectionIndex,
        int baselineIndex,
        Block baselineBlock,
        BlockAlignment localAlignment,
        BlockAlignment remoteAlignment)
    {
        var localBlock = localAlignment.Counterpart[baselineIndex];
        var remoteBlock = remoteAlignment.Counterpart[baselineIndex];
        var localUnchanged = localBlock is not null && !localAlignment.IsModified[baselineIndex];
        var remoteUnchanged = remoteBlock is not null && !remoteAlignment.IsModified[baselineIndex];

        if (localUnchanged && remoteUnchanged)
        {
            AddClonedBlock(baselineBlock);
            _statistics.AutoMergedBlocks++;
            return;
        }

        if (localUnchanged)
        {
            if (remoteBlock is not null)
            {
                AddClonedBlock(remoteBlock);
            }

            _statistics.AppliedRemoteChanges++;
            return;
        }

        if (remoteUnchanged)
        {
            if (localBlock is not null)
            {
                AddClonedBlock(localBlock);
            }

            _statistics.AppliedLocalChanges++;
            return;
        }

        if (localBlock is null && remoteBlock is null)
        {
            return;
        }

        if (localBlock is null)
        {
            var resolution = ResolveConflict(
                DocumentMergeConflictKind.DeleteModify,
                sectionIndex,
                baselineIndex,
                "Local deleted content that remote modified.",
                DescribeBlock(baselineBlock),
                "(deleted)",
                DescribeBlock(remoteBlock!));
            if (resolution is DocumentMergeResolutionKind.Remote or DocumentMergeResolutionKind.KeepBoth)
            {
                AddClonedBlock(remoteBlock!);
            }

            return;
        }

        if (remoteBlock is null)
        {
            var resolution = ResolveConflict(
                DocumentMergeConflictKind.DeleteModify,
                sectionIndex,
                baselineIndex,
                "Remote deleted content that local modified.",
                DescribeBlock(baselineBlock),
                DescribeBlock(localBlock),
                "(deleted)");
            if (resolution is DocumentMergeResolutionKind.Local or DocumentMergeResolutionKind.KeepBoth)
            {
                AddClonedBlock(localBlock);
            }

            return;
        }

        if (DocumentComparisonSession.AreBlocksEquivalent(localBlock, remoteBlock))
        {
            AddClonedBlock(localBlock);
            _statistics.AutoMergedBlocks++;
            return;
        }

        if (baselineBlock is ParagraphBlock baseParagraph
            && localBlock is ParagraphBlock localParagraph
            && remoteBlock is ParagraphBlock remoteParagraph)
        {
            var merged = MergeParagraphs(
                baseParagraph,
                localParagraph,
                remoteParagraph,
                new ParagraphMergeContext(sectionIndex, baselineIndex, null));
            foreach (var block in merged)
            {
                _result.Blocks.Add(block);
            }

            return;
        }

        if (baselineBlock is TableBlock baseTable
            && localBlock is TableBlock localTable
            && remoteBlock is TableBlock remoteTable)
        {
            MergeTables(baseTable, localTable, remoteTable, sectionIndex, baselineIndex);
            return;
        }

        var blockResolution = ResolveConflict(
            DocumentMergeConflictKind.Block,
            sectionIndex,
            baselineIndex,
            "Both sides changed the same block differently.",
            DescribeBlock(baselineBlock),
            DescribeBlock(localBlock),
            DescribeBlock(remoteBlock));
        if (blockResolution == DocumentMergeResolutionKind.Remote)
        {
            AddClonedBlock(remoteBlock);
        }
        else if (blockResolution == DocumentMergeResolutionKind.KeepBoth)
        {
            AddClonedBlock(localBlock);
            AddClonedBlock(remoteBlock);
        }
        else
        {
            AddClonedBlock(localBlock);
        }
    }

    private void AddClonedBlock(Block block)
    {
        _result.Blocks.Add(DocumentClone.CloneBlock(block));
    }

    private static bool AreBlockListsEquivalent(List<Block> left, List<Block> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            if (!DocumentComparisonSession.AreBlocksEquivalent(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private DocumentMergeResolutionKind ResolveConflict(
        DocumentMergeConflictKind kind,
        int sectionIndex,
        int? baselineBlockIndex,
        string description,
        string baselineText,
        string localText,
        string remoteText)
    {
        var conflict = new DocumentMergeConflict(
            $"M{_conflicts.Count + 1}",
            kind,
            sectionIndex,
            baselineBlockIndex,
            description,
            baselineText,
            localText,
            remoteText);
        var resolution = Resolve(conflict);
        conflict.Resolution = resolution;
        _conflicts.Add(conflict);
        _statistics.ConflictCount++;
        if (resolution == DocumentMergeResolutionKind.Unresolved)
        {
            _hasUnresolved = true;
        }

        return resolution;
    }

    private DocumentMergeResolutionKind Resolve(DocumentMergeConflict conflict)
    {
        if (_request.Resolutions is not null
            && _request.Resolutions.TryGetValue(conflict.Id, out var mapped)
            && mapped != DocumentMergeResolutionKind.Unresolved)
        {
            return mapped;
        }

        if (_request.ConflictResolver is not null)
        {
            var resolved = _request.ConflictResolver(conflict);
            if (resolved is DocumentMergeResolutionKind.Local
                or DocumentMergeResolutionKind.Remote
                or DocumentMergeResolutionKind.KeepBoth)
            {
                return resolved;
            }
        }

        return DocumentMergeResolutionKind.Unresolved;
    }

    private static string DescribeBlock(Block block)
    {
        return block switch
        {
            ParagraphBlock paragraph => Truncate(DocumentEditHelpers.GetParagraphText(paragraph), 200),
            TableBlock table => Truncate(DescribeTable(table), 200),
            _ => block.GetType().Name
        };
    }

    private static string DescribeBlocks(IReadOnlyList<Block> blocks)
    {
        var builder = new StringBuilder();
        foreach (var block in blocks)
        {
            if (builder.Length > 0)
            {
                builder.Append(" / ");
            }

            builder.Append(DescribeBlock(block));
        }

        return Truncate(builder.ToString(), 200);
    }

    private static string DescribeTable(TableBlock table)
    {
        var builder = new StringBuilder();
        foreach (var row in table.Rows)
        {
            foreach (var cell in row.Cells)
            {
                foreach (var paragraph in cell.Paragraphs)
                {
                    if (builder.Length > 0)
                    {
                        builder.Append(" | ");
                    }

                    builder.Append(DocumentEditHelpers.GetParagraphText(paragraph));
                }
            }
        }

        return builder.ToString();
    }

    private static string DescribeSectionProperties(SectionProperties properties)
    {
        return string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            "Page {0}x{1}, margins {2}/{3}/{4}/{5}, orientation {6}, columns {7}",
            properties.PageWidth,
            properties.PageHeight,
            properties.MarginLeft,
            properties.MarginTop,
            properties.MarginRight,
            properties.MarginBottom,
            properties.Orientation,
            properties.ColumnCount);
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        return value[..maxLength] + "…";
    }

    private void DiagnoseStories()
    {
        if (!string.Equals(StoryText(_baseline.Header), StoryText(_local.Header), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.Header), StoryText(_remote.Header), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.Footer), StoryText(_local.Footer), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.Footer), StoryText(_remote.Footer), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.FirstHeader), StoryText(_local.FirstHeader), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.FirstHeader), StoryText(_remote.FirstHeader), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.FirstFooter), StoryText(_local.FirstFooter), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.FirstFooter), StoryText(_remote.FirstFooter), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.EvenHeader), StoryText(_local.EvenHeader), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.EvenHeader), StoryText(_remote.EvenHeader), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.EvenFooter), StoryText(_local.EvenFooter), StringComparison.Ordinal)
            || !string.Equals(StoryText(_baseline.EvenFooter), StoryText(_remote.EvenFooter), StringComparison.Ordinal))
        {
            _diagnostics.Add(new DocumentMergeDiagnostic(
                DocumentMergeDiagnosticKind.UnsupportedStoryDifference,
                "Header/footer content differs; header and footer changes are not merged in this slice."));
        }

        if (_baseline.Footnotes.Count != _local.Footnotes.Count
            || _baseline.Footnotes.Count != _remote.Footnotes.Count
            || _baseline.Endnotes.Count != _local.Endnotes.Count
            || _baseline.Endnotes.Count != _remote.Endnotes.Count
            || _baseline.Comments.Count != _local.Comments.Count
            || _baseline.Comments.Count != _remote.Comments.Count)
        {
            _diagnostics.Add(new DocumentMergeDiagnostic(
                DocumentMergeDiagnosticKind.UnsupportedStoryDifference,
                "Footnotes, endnotes or comments differ; those stories are not merged in this slice."));
        }
    }

    private static string StoryText(HeaderFooter story)
    {
        var builder = new StringBuilder();
        AppendStoryBlocks(story.Blocks, builder);
        return builder.ToString();
    }

    private static void AppendStoryBlocks(IReadOnlyList<Block> blocks, StringBuilder builder)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    builder.Append(DocumentEditHelpers.GetParagraphText(paragraph)).Append('\n');
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            foreach (var paragraph in cell.Paragraphs)
                            {
                                builder.Append(DocumentEditHelpers.GetParagraphText(paragraph)).Append('\n');
                            }
                        }
                    }

                    break;
            }
        }
    }

    private static bool HasRevisionMarkers(Document document)
    {
        foreach (var block in document.Blocks)
        {
            if (block is RevisionStartBlock or RevisionEndBlock)
            {
                return true;
            }
        }

        foreach (var paragraph in DocumentEditHelpers.BuildParagraphList(document))
        {
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is RevisionStartInline or RevisionEndInline
                    or RevisionRangeStartInline or RevisionRangeEndInline)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
