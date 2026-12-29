using System.Text;
using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>
/// 单次文档比较会话。源文档与目标文档均只读，结果写入源文档的深拷贝。
/// </summary>
internal sealed partial class DocumentComparisonSession
{
    private const float BlockSimilarityThreshold = 0.4f;

    private readonly Document _source;
    private readonly Document _target;
    private readonly DocumentComparisonOptions _options;
    private readonly Document _result;
    private readonly DateTimeOffset _timestamp;
    private readonly List<DocumentComparisonDiagnostic> _diagnostics = new();
    private readonly DocumentComparisonStatistics _statistics = new();
    private readonly HashSet<Block> _protectedBlocks = new(ReferenceEqualityComparer.Instance);
    private int _nextRevisionId;

    public DocumentComparisonSession(
        Document source,
        Document target,
        DocumentComparisonOptions options)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timestamp = options.Timestamp ?? DateTimeOffset.UtcNow;
        _result = DocumentClone.Clone(source);
        _nextRevisionId = ComputeNextRevisionId(_result, target);
    }

    public DocumentComparisonResult Run()
    {
        if (HasRevisionMarkers(_source) || HasRevisionMarkers(_target))
        {
            AddDiagnostic(
                DocumentComparisonDiagnosticKind.InputHasExistingRevisions,
                "Input documents contain existing revision markers; existing revisions are kept in the result and may affect comparison.");
        }

        DiagnoseUnsupportedStories();

        var sourceSlices = SplitSections(_source.Blocks);
        var targetSlices = SplitSections(_target.Blocks);
        var pendingSectionChanges = PrepareSections(sourceSlices.Count, targetSlices.Count);

        _result.Blocks.Clear();
        BuildBody(sourceSlices, targetSlices, pendingSectionChanges);

        return new DocumentComparisonResult(_result, _diagnostics, _statistics);
    }

    private static int ComputeNextRevisionId(Document result, Document target)
    {
        var max = 0;
        foreach (var revision in result.Revisions.Timeline)
        {
            if (revision.Id.HasValue && revision.Id.Value > max)
            {
                max = revision.Id.Value;
            }
        }

        foreach (var revision in target.Revisions.Timeline)
        {
            if (revision.Id.HasValue && revision.Id.Value > max)
            {
                max = revision.Id.Value;
            }
        }

        return max + 1;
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

    private Dictionary<int, RevisionSectionSnapshot> PrepareSections(int sourceCount, int targetCount)
    {
        var pending = new Dictionary<int, RevisionSectionSnapshot>();

        while (_result.Sections.Count > sourceCount)
        {
            _result.Sections.RemoveAt(_result.Sections.Count - 1);
        }

        while (_result.Sections.Count < sourceCount)
        {
            _result.Sections.Add(DocumentClone.CloneSection(_source.GetSection(_result.Sections.Count)));
        }

        for (var i = sourceCount; i < targetCount; i++)
        {
            _result.Sections.Add(DocumentClone.CloneSection(_target.GetSection(i)));
        }

        var commonCount = Math.Min(sourceCount, targetCount);
        for (var i = 0; i < commonCount; i++)
        {
            var sourceSection = _source.GetSection(i);
            var targetSection = _target.GetSection(i);
            if (AreSectionPropertiesEquivalent(sourceSection.Properties, targetSection.Properties))
            {
                continue;
            }

            DocumentClone.CopySectionProperties(targetSection.Properties, _result.GetSection(i).Properties);
            if (_options.RecordSectionChanges)
            {
                pending[i] = new RevisionSectionSnapshot
                {
                    SectionIndex = i,
                    Properties = sourceSection.Properties.Clone()
                };
            }
        }

        return pending;
    }

    private void BuildBody(
        List<SectionSlice> sourceSlices,
        List<SectionSlice> targetSlices,
        Dictionary<int, RevisionSectionSnapshot> pendingSectionChanges)
    {
        var sourceCount = sourceSlices.Count;
        var targetCount = targetSlices.Count;
        var maxCount = Math.Max(sourceCount, targetCount);
        var sectionBlocks = new List<Block>?[maxCount];
        var index = 0;

        while (index < maxCount)
        {
            if (index < sourceCount && index < targetCount)
            {
                var startCount = _result.Blocks.Count;
                DiffSectionContent(index, sourceSlices[index].Content, targetSlices[index].Content);
                if (index + 1 < sourceCount && index + 1 < targetCount)
                {
                    EmitCommonSectionBreak(
                        index,
                        sourceSlices[index].TerminatingBreak!,
                        targetSlices[index].TerminatingBreak!,
                        pendingSectionChanges);
                }

                sectionBlocks[index] = _result.Blocks.GetRange(startCount, _result.Blocks.Count - startCount);
                index++;
                continue;
            }

            if (index >= sourceCount)
            {
                // 目标文档多出的分节：整段作为插入修订（含起始分节符与内容）。
                var startCount = _result.Blocks.Count;
                var revision = CreateRevision(RevisionKind.Insert);
                _result.Blocks.Add(new RevisionStartBlock(revision));
                for (var j = index; j < targetCount; j++)
                {
                    var precedingBreak = j > 0 ? targetSlices[j - 1].TerminatingBreak : null;
                    if (precedingBreak is not null)
                    {
                        var breakClone = (SectionBreakBlock)DocumentClone.CloneBlock(precedingBreak);
                        _protectedBlocks.Add(breakClone);
                        _result.Blocks.Add(breakClone);
                    }

                    foreach (var block in targetSlices[j].Content)
                    {
                        var clone = DocumentClone.CloneBlock(block);
                        _protectedBlocks.Add(clone);
                        _result.Blocks.Add(clone);
                        _statistics.InsertedBlocks++;
                    }
                }

                _result.Blocks.Add(new RevisionEndBlock(revision.Kind, revision.Id));
                sectionBlocks[index] = _result.Blocks.GetRange(startCount, _result.Blocks.Count - startCount);
                break;
            }

            // 源文档多出的分节：整段作为删除修订。
            {
                var startCount = _result.Blocks.Count;
                var revision = CreateRevision(RevisionKind.Delete);
                _result.Blocks.Add(new RevisionStartBlock(revision));
                for (var j = index; j < sourceCount; j++)
                {
                    var precedingBreak = j > 0 ? sourceSlices[j - 1].TerminatingBreak : null;
                    if (precedingBreak is not null)
                    {
                        var breakClone = (SectionBreakBlock)DocumentClone.CloneBlock(precedingBreak);
                        _protectedBlocks.Add(breakClone);
                        _result.Blocks.Add(breakClone);
                    }

                    foreach (var block in sourceSlices[j].Content)
                    {
                        var clone = DocumentClone.CloneBlock(block);
                        _protectedBlocks.Add(clone);
                        _result.Blocks.Add(clone);
                        _statistics.DeletedBlocks++;
                    }
                }

                _result.Blocks.Add(new RevisionEndBlock(revision.Kind, revision.Id));
                sectionBlocks[index] = _result.Blocks.GetRange(startCount, _result.Blocks.Count - startCount);
                break;
            }
        }

        RenumberSectionBreaks();
        ApplySectionChangeMarkers(sectionBlocks, pendingSectionChanges);
    }

    private void EmitCommonSectionBreak(
        int sectionIndex,
        SectionBreakBlock sourceBreak,
        SectionBreakBlock targetBreak,
        Dictionary<int, RevisionSectionSnapshot> pendingSectionChanges)
    {
        var breakBlock = (SectionBreakBlock)DocumentClone.CloneBlock(targetBreak);
        breakBlock.SectionIndex = sectionIndex + 1;
        _result.Blocks.Add(breakBlock);

        if (!_options.RecordSectionChanges)
        {
            return;
        }

        var breakChanged = sourceBreak.BreakType != targetBreak.BreakType
                           || !AreSectionPropertiesEquivalent(sourceBreak.Properties, targetBreak.Properties);
        if (!breakChanged)
        {
            return;
        }

        if (!pendingSectionChanges.TryGetValue(sectionIndex, out var snapshot))
        {
            snapshot = new RevisionSectionSnapshot { SectionIndex = sectionIndex };
            pendingSectionChanges[sectionIndex] = snapshot;
        }

        snapshot.BreakSectionIndex = sectionIndex + 1;
        snapshot.BreakType = sourceBreak.BreakType;
        snapshot.BreakProperties = sourceBreak.Properties.Clone();
    }

    private void RenumberSectionBreaks()
    {
        var ordinal = 0;
        foreach (var block in _result.Blocks)
        {
            if (block is SectionBreakBlock sectionBreak)
            {
                sectionBreak.SectionIndex = ++ordinal;
            }
        }
    }

    private void ApplySectionChangeMarkers(
        List<Block>?[] sectionBlocks,
        Dictionary<int, RevisionSectionSnapshot> pendingSectionChanges)
    {
        if (pendingSectionChanges.Count == 0)
        {
            return;
        }

        var sectionIndices = new List<int>(pendingSectionChanges.Keys);
        sectionIndices.Sort();
        foreach (var sectionIndex in sectionIndices)
        {
            var snapshot = pendingSectionChanges[sectionIndex];
            Block? candidate = null;
            var blocks = sectionIndex < sectionBlocks.Length ? sectionBlocks[sectionIndex] : null;
            if (blocks is not null)
            {
                // 优先把修订标记挂在分节符上；末节没有分节符时挂在节内首个非受保护块。
                foreach (var block in blocks)
                {
                    if (block is SectionBreakBlock sectionBreak
                        && sectionBreak.SectionIndex == sectionIndex + 1
                        && !_protectedBlocks.Contains(block))
                    {
                        candidate = block;
                        break;
                    }
                }

                if (candidate is null)
                {
                    foreach (var block in blocks)
                    {
                        if (block is not RevisionStartBlock and not RevisionEndBlock
                            && !_protectedBlocks.Contains(block))
                        {
                            candidate = block;
                            break;
                        }
                    }
                }
            }

            if (candidate is null)
            {
                AddDiagnostic(
                    DocumentComparisonDiagnosticKind.UnsupportedBlock,
                    "Section property change could not be anchored to a block in the result document.",
                    sectionIndex);
                continue;
            }

            var blockIndex = IndexOfBlock(candidate);
            if (blockIndex < 0)
            {
                continue;
            }

            var revision = CreateRevision(RevisionKind.SectionChange);
            revision.SectionSnapshots.Add(snapshot);
            _result.Blocks.Insert(blockIndex, new RevisionStartBlock(revision));
            _result.Blocks.Insert(blockIndex + 2, new RevisionEndBlock(revision.Kind, revision.Id));
            _statistics.SectionChanges++;
        }
    }

    private int IndexOfBlock(Block block)
    {
        for (var i = 0; i < _result.Blocks.Count; i++)
        {
            if (ReferenceEquals(_result.Blocks[i], block))
            {
                return i;
            }
        }

        return -1;
    }

    private void DiffSectionContent(int sectionIndex, List<Block> sourceBlocks, List<Block> targetBlocks)
    {
        if (sourceBlocks.Count == 0 && targetBlocks.Count == 0)
        {
            return;
        }

        var operations = ComparisonSequenceDiff.Diff(sourceBlocks, targetBlocks, AreBlocksEquivalent);
        var sourceGap = new List<Block>();
        var targetGap = new List<Block>();
        foreach (var operation in operations)
        {
            switch (operation.Kind)
            {
                case ComparisonDiffOperationKind.Equal:
                    FlushGap(sectionIndex, sourceGap, targetGap);
                    sourceGap.Clear();
                    targetGap.Clear();
                    _result.Blocks.Add(DocumentClone.CloneBlock(sourceBlocks[operation.SourceIndex]));
                    break;
                case ComparisonDiffOperationKind.Delete:
                    sourceGap.Add(sourceBlocks[operation.SourceIndex]);
                    break;
                case ComparisonDiffOperationKind.Insert:
                    targetGap.Add(targetBlocks[operation.TargetIndex]);
                    break;
            }
        }

        FlushGap(sectionIndex, sourceGap, targetGap);
    }

    private void FlushGap(int sectionIndex, List<Block> sourceGap, List<Block> targetGap)
    {
        if (sourceGap.Count == 0)
        {
            if (targetGap.Count > 0)
            {
                EmitInsertBlocks(targetGap);
            }

            return;
        }

        if (targetGap.Count == 0)
        {
            EmitDeleteBlocks(sourceGap);
            return;
        }

        AlignGap(sectionIndex, sourceGap, targetGap);
    }

    private void EmitInsertBlocks(IReadOnlyList<Block> blocks)
    {
        if (blocks.Count == 0)
        {
            return;
        }

        var revision = CreateRevision(RevisionKind.Insert);
        _result.Blocks.Add(new RevisionStartBlock(revision));
        foreach (var block in blocks)
        {
            var clone = DocumentClone.CloneBlock(block);
            _protectedBlocks.Add(clone);
            _result.Blocks.Add(clone);
            _statistics.InsertedBlocks++;
        }

        _result.Blocks.Add(new RevisionEndBlock(revision.Kind, revision.Id));
    }

    private void EmitDeleteBlocks(IReadOnlyList<Block> blocks)
    {
        if (blocks.Count == 0)
        {
            return;
        }

        var revision = CreateRevision(RevisionKind.Delete);
        _result.Blocks.Add(new RevisionStartBlock(revision));
        foreach (var block in blocks)
        {
            var clone = DocumentClone.CloneBlock(block);
            _protectedBlocks.Add(clone);
            _result.Blocks.Add(clone);
            _statistics.DeletedBlocks++;
        }

        _result.Blocks.Add(new RevisionEndBlock(revision.Kind, revision.Id));
    }

    private void AlignGap(int sectionIndex, List<Block> sourceGap, List<Block> targetGap)
    {
        var sourceCount = sourceGap.Count;
        var targetCount = targetGap.Count;
        var similarity = new float[sourceCount, targetCount];
        for (var i = 0; i < sourceCount; i++)
        {
            for (var j = 0; j < targetCount; j++)
            {
                similarity[i, j] = BlockSimilarity(sourceGap[i], targetGap[j]);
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
                    var matched = similarity[i, j] + dp[i + 1, j + 1];
                    if (matched >= best)
                    {
                        best = matched;
                    }
                }

                dp[i, j] = best;
            }
        }

        var gapOperations = new List<(int Kind, int SourceIndex, int TargetIndex)>();
        var sourceIndex = 0;
        var targetIndex = 0;
        while (sourceIndex < sourceCount || targetIndex < targetCount)
        {
            if (sourceIndex < sourceCount && targetIndex < targetCount
                && similarity[sourceIndex, targetIndex] >= BlockSimilarityThreshold
                && Math.Abs(dp[sourceIndex, targetIndex]
                            - (similarity[sourceIndex, targetIndex] + dp[sourceIndex + 1, targetIndex + 1])) < 0.0001f)
            {
                gapOperations.Add((0, sourceIndex, targetIndex));
                sourceIndex++;
                targetIndex++;
                continue;
            }

            if (sourceIndex < sourceCount
                && (targetIndex >= targetCount || dp[sourceIndex + 1, targetIndex] >= dp[sourceIndex, targetIndex + 1]))
            {
                gapOperations.Add((1, sourceIndex, -1));
                sourceIndex++;
                continue;
            }

            gapOperations.Add((2, -1, targetIndex));
            targetIndex++;
        }

        var operationIndex = 0;
        while (operationIndex < gapOperations.Count)
        {
            var operation = gapOperations[operationIndex];
            if (operation.Kind == 0)
            {
                CompareMatchedBlocks(sectionIndex, sourceGap[operation.SourceIndex], targetGap[operation.TargetIndex]);
                operationIndex++;
                continue;
            }

            if (operation.Kind == 1)
            {
                var deleteBlocks = new List<Block>();
                while (operationIndex < gapOperations.Count && gapOperations[operationIndex].Kind == 1)
                {
                    deleteBlocks.Add(sourceGap[gapOperations[operationIndex].SourceIndex]);
                    operationIndex++;
                }

                EmitDeleteBlocks(deleteBlocks);
                continue;
            }

            var insertBlocks = new List<Block>();
            while (operationIndex < gapOperations.Count && gapOperations[operationIndex].Kind == 2)
            {
                insertBlocks.Add(targetGap[gapOperations[operationIndex].TargetIndex]);
                operationIndex++;
            }

            EmitInsertBlocks(insertBlocks);
        }
    }

    internal static float BlockSimilarity(Block left, Block right)
    {
        if (left is ParagraphBlock leftParagraph && right is ParagraphBlock rightParagraph)
        {
            return TextSimilarity(
                DocumentEditHelpers.GetParagraphText(leftParagraph),
                DocumentEditHelpers.GetParagraphText(rightParagraph));
        }

        if (left is TableBlock leftTable && right is TableBlock rightTable)
        {
            if (leftTable.Rows.Count != rightTable.Rows.Count)
            {
                return 0f;
            }

            var leftText = new StringBuilder();
            var rightText = new StringBuilder();
            for (var rowIndex = 0; rowIndex < leftTable.Rows.Count; rowIndex++)
            {
                var leftRow = leftTable.Rows[rowIndex];
                var rightRow = rightTable.Rows[rowIndex];
                if (leftRow.Cells.Count != rightRow.Cells.Count)
                {
                    return 0f;
                }

                for (var cellIndex = 0; cellIndex < leftRow.Cells.Count; cellIndex++)
                {
                    AppendCellText(leftRow.Cells[cellIndex], leftText);
                    AppendCellText(rightRow.Cells[cellIndex], rightText);
                    leftText.Append('\n');
                    rightText.Append('\n');
                }
            }

            return TextSimilarity(leftText.ToString(), rightText.ToString());
        }

        if (left.GetType() == right.GetType())
        {
            return left is PageBreakBlock or ColumnBreakBlock ? 1f : 0.5f;
        }

        return 0f;
    }

    private static void AppendCellText(TableCell cell, StringBuilder builder)
    {
        foreach (var paragraph in cell.Paragraphs)
        {
            builder.Append(DocumentEditHelpers.GetParagraphText(paragraph));
        }
    }

    private static float TextSimilarity(string left, string right)
    {
        if (left.Length == 0 && right.Length == 0)
        {
            return 1f;
        }

        if (left.Length == 0 || right.Length == 0)
        {
            return 0.5f;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return 1f;
        }

        // 短文本（无法构成二元组）或包含关系按修改配对，避免把整段替换误判为删除+新增。
        if ((left.Length <= right.Length
                ? right.Contains(left, StringComparison.Ordinal)
                : left.Contains(right, StringComparison.Ordinal)))
        {
            return 0.5f;
        }

        var leftBigrams = left.Length - 1;
        var rightBigrams = right.Length - 1;
        if (leftBigrams <= 0 || rightBigrams <= 0)
        {
            return 0f;
        }

        var counts = new Dictionary<int, int>(leftBigrams);
        for (var i = 0; i < leftBigrams; i++)
        {
            var key = (left[i] << 16) | left[i + 1];
            counts.TryGetValue(key, out var count);
            counts[key] = count + 1;
        }

        var matches = 0;
        for (var i = 0; i < rightBigrams; i++)
        {
            var key = (right[i] << 16) | right[i + 1];
            if (!counts.TryGetValue(key, out var count) || count == 0)
            {
                continue;
            }

            counts[key] = count - 1;
            matches++;
        }

        return 2f * matches / (leftBigrams + rightBigrams);
    }

    private void CompareMatchedBlocks(int sectionIndex, Block source, Block target)
    {
        _statistics.ModifiedBlocks++;

        if (source is ParagraphBlock sourceParagraph && target is ParagraphBlock targetParagraph)
        {
            if (!TryBuildAtoms(sourceParagraph, out _) || !TryBuildAtoms(targetParagraph, out _))
            {
                var hasFloating = sourceParagraph.FloatingObjects.Count > 0 || targetParagraph.FloatingObjects.Count > 0;
                EmitReplacement(
                    sectionIndex,
                    source,
                    target,
                    hasFloating
                        ? DocumentComparisonDiagnosticKind.UnsupportedFloatingObject
                        : DocumentComparisonDiagnosticKind.UnsupportedComplexInline,
                    hasFloating
                        ? "Paragraph with floating objects replaced as a whole."
                        : "Paragraph with complex inline content replaced as a whole.");
                return;
            }

            var paragraph = BuildDiffParagraph(sourceParagraph, targetParagraph);
            var formattingChanged = !AreParagraphFormattingEquivalent(sourceParagraph, targetParagraph);
            if (formattingChanged && _options.RecordParagraphFormatChanges)
            {
                var revision = CreateRevision(RevisionKind.ParagraphChange);
                revision.ParagraphSnapshots.Add(new RevisionParagraphSnapshot
                {
                    StyleId = sourceParagraph.StyleId,
                    Properties = DocumentClone.CloneParagraphProperties(sourceParagraph.Properties),
                    ListInfo = sourceParagraph.ListInfo?.Clone()
                });
                _result.Blocks.Add(new RevisionStartBlock(revision));
                _result.Blocks.Add(paragraph);
                _result.Blocks.Add(new RevisionEndBlock(revision.Kind, revision.Id));
                _statistics.ParagraphChanges++;
                return;
            }

            _result.Blocks.Add(paragraph);
            return;
        }

        if (source is TableBlock sourceTable && target is TableBlock targetTable)
        {
            if (CanDiffTableCells(sourceTable, targetTable))
            {
                _result.Blocks.Add(BuildDiffTable(sourceTable, targetTable));
                return;
            }

            EmitReplacement(
                sectionIndex,
                source,
                target,
                DocumentComparisonDiagnosticKind.TableReplaced,
                "Table structure or formatting changed; table replaced as a whole.");
            return;
        }

        EmitReplacement(
            sectionIndex,
            source,
            target,
            DocumentComparisonDiagnosticKind.UnsupportedBlock,
            "Block type changed or is not supported for fine-grained comparison; replaced as a whole.");
    }

    private void EmitReplacement(
        int sectionIndex,
        Block source,
        Block target,
        DocumentComparisonDiagnosticKind kind,
        string message)
    {
        AddDiagnostic(kind, message, sectionIndex);
        EmitDeleteBlocks(new[] { source });
        EmitInsertBlocks(new[] { target });
    }

    private bool CanDiffTableCells(TableBlock source, TableBlock target)
    {
        if (!string.Equals(source.StyleId, target.StyleId, StringComparison.OrdinalIgnoreCase)
            || !AreTablePropertiesEquivalent(source.Properties, target.Properties)
            || source.Rows.Count != target.Rows.Count)
        {
            return false;
        }

        for (var rowIndex = 0; rowIndex < source.Rows.Count; rowIndex++)
        {
            var sourceRow = source.Rows[rowIndex];
            var targetRow = target.Rows[rowIndex];
            if (!AreRowPropertiesEquivalent(sourceRow.Properties, targetRow.Properties)
                || sourceRow.Cells.Count != targetRow.Cells.Count)
            {
                return false;
            }

            for (var cellIndex = 0; cellIndex < sourceRow.Cells.Count; cellIndex++)
            {
                var sourceCell = sourceRow.Cells[cellIndex];
                var targetCell = targetRow.Cells[cellIndex];
                if (sourceCell.ColumnSpan != targetCell.ColumnSpan
                    || sourceCell.VerticalMerge != targetCell.VerticalMerge
                    || !AreCellPropertiesEquivalent(sourceCell.Properties, targetCell.Properties)
                    || sourceCell.Blocks.Count != targetCell.Blocks.Count)
                {
                    return false;
                }

                for (var blockIndex = 0; blockIndex < sourceCell.Blocks.Count; blockIndex++)
                {
                    if (sourceCell.Blocks[blockIndex] is not ParagraphBlock sourceParagraph
                        || targetCell.Blocks[blockIndex] is not ParagraphBlock targetParagraph
                        || !TryBuildAtoms(sourceParagraph, out _)
                        || !TryBuildAtoms(targetParagraph, out _)
                        || !AreParagraphFormattingEquivalent(sourceParagraph, targetParagraph))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private TableBlock BuildDiffTable(TableBlock source, TableBlock target)
    {
        var result = (TableBlock)DocumentClone.CloneBlock(source);
        for (var rowIndex = 0; rowIndex < source.Rows.Count; rowIndex++)
        {
            var sourceRow = source.Rows[rowIndex];
            var targetRow = target.Rows[rowIndex];
            var resultRow = result.Rows[rowIndex];
            for (var cellIndex = 0; cellIndex < sourceRow.Cells.Count; cellIndex++)
            {
                var sourceCell = sourceRow.Cells[cellIndex];
                var targetCell = targetRow.Cells[cellIndex];
                var resultCell = resultRow.Cells[cellIndex];
                resultCell.Paragraphs.Clear();
                for (var blockIndex = 0; blockIndex < sourceCell.Blocks.Count; blockIndex++)
                {
                    var sourceParagraph = (ParagraphBlock)sourceCell.Blocks[blockIndex];
                    var targetParagraph = (ParagraphBlock)targetCell.Blocks[blockIndex];
                    resultCell.Paragraphs.Add(BuildDiffParagraph(sourceParagraph, targetParagraph));
                }
            }
        }

        return result;
    }

    private RevisionInfo CreateRevision(RevisionKind kind)
    {
        var info = new RevisionInfo
        {
            Id = _nextRevisionId++,
            Kind = kind,
            Author = string.IsNullOrWhiteSpace(_options.Author) ? "ProEdit Compare" : _options.Author,
            Date = _timestamp
        };
        return _result.Revisions.AddOrUpdate(info);
    }

    private void AddDiagnostic(
        DocumentComparisonDiagnosticKind kind,
        string message,
        int? sectionIndex = null)
    {
        _diagnostics.Add(new DocumentComparisonDiagnostic(kind, message, sectionIndex));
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

    private void DiagnoseUnsupportedStories()
    {
        if (!string.Equals(StoryText(_source.Header), StoryText(_target.Header), StringComparison.Ordinal)
            || !string.Equals(StoryText(_source.Footer), StoryText(_target.Footer), StringComparison.Ordinal)
            || !string.Equals(StoryText(_source.FirstHeader), StoryText(_target.FirstHeader), StringComparison.Ordinal)
            || !string.Equals(StoryText(_source.FirstFooter), StoryText(_target.FirstFooter), StringComparison.Ordinal)
            || !string.Equals(StoryText(_source.EvenHeader), StoryText(_target.EvenHeader), StringComparison.Ordinal)
            || !string.Equals(StoryText(_source.EvenFooter), StoryText(_target.EvenFooter), StringComparison.Ordinal))
        {
            AddDiagnostic(
                DocumentComparisonDiagnosticKind.UnsupportedHeaderFooterDifference,
                "Header/footer content differs; header and footer differences are not merged in this slice.");
        }

        if (_source.Footnotes.Count != _target.Footnotes.Count
            || _source.Endnotes.Count != _target.Endnotes.Count
            || _source.Comments.Count != _target.Comments.Count)
        {
            AddDiagnostic(
                DocumentComparisonDiagnosticKind.UnsupportedStoryDifference,
                "Footnotes, endnotes or comments differ; those stories are not merged in this slice.");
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
}
