﻿﻿﻿﻿using System.Buffers;
using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.Primitives;

namespace ProEdit.Word.Editor.Editing;

public sealed class EditorTableCommandMap
{
    private readonly EditorCommandRouterAdapter _router;
    private readonly IEditorMutableSession _session;

    public EditorTableCommandMap(EditorCommandRouterAdapter router, IEditorMutableSession session)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public void Register()
    {
        _router.RegisterAction(EditorTableCommandIds.Rows.InsertAbove, (_, __) => InsertRow(insertAbove: true), CanEditTableStructure);
        _router.RegisterAction(EditorTableCommandIds.Rows.InsertBelow, (_, __) => InsertRow(insertAbove: false), CanEditTableStructure);
        _router.RegisterAction(EditorTableCommandIds.Rows.Delete, (_, __) => DeleteRow(),
            (context, payload) => CanEditTableStructure(context, payload) && _session.TableSelectionKind != TableSelectionKind.Columns);

        _router.RegisterAction(EditorTableCommandIds.Columns.InsertLeft, (_, __) => InsertColumn(insertLeft: true), CanEditTableStructure);
        _router.RegisterAction(EditorTableCommandIds.Columns.InsertRight, (_, __) => InsertColumn(insertLeft: false), CanEditTableStructure);
        _router.RegisterAction(EditorTableCommandIds.Columns.Delete, (_, __) => DeleteColumn(),
            (context, payload) => CanEditTableStructure(context, payload) && _session.TableSelectionKind != TableSelectionKind.Rows);

        _router.RegisterAction(EditorTableCommandIds.Delete.Table, (_, __) => DeleteTable(), CanEditTableStructure);

        _router.RegisterAction(EditorTableCommandIds.Merge.Cells, (_, __) => MergeCells(), CanEditTableStructure);
        _router.RegisterAction(EditorTableCommandIds.Merge.Split, (_, __) => SplitCells(), CanEditTableStructure);

        _router.RegisterAction(EditorTableCommandIds.Layout.AutoFitContents, (_, __) => AutoFitContents(), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.AutoFitWindow, (_, __) => AutoFitWindow(), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.FixedColumnWidth, (_, __) => FixedColumnWidth(), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.DistributeColumns, (_, __) => DistributeColumns(), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.DistributeRows, (_, __) => DistributeRows(), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.ColumnWidthsSet, (_, payload) => SetColumnWidths(payload), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.RowHeightSet, (_, payload) => SetRowHeight(payload), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.RepeatHeaderRows, (_, __) => ToggleRepeatHeaderRows(), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Layout.PropertiesApply, (_, payload) => ApplyTableProperties(payload), CanEditTable);

        _router.RegisterAction(EditorTableCommandIds.Alignment.AlignTop, (_, __) => ApplyVerticalAlignment(TableCellVerticalAlignment.Top), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Alignment.AlignMiddle, (_, __) => ApplyVerticalAlignment(TableCellVerticalAlignment.Center), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Alignment.AlignBottom, (_, __) => ApplyVerticalAlignment(TableCellVerticalAlignment.Bottom), CanEditTable);

        _router.RegisterAction(EditorTableCommandIds.Design.ApplyStyle, (_, payload) => ApplyTableStyle(payload), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Design.ToggleHeaderRow, (_, payload) => ToggleTableLook(payload, look => look.FirstRow, (look, value) => look.FirstRow = value), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Design.ToggleTotalRow, (_, payload) => ToggleTableLook(payload, look => look.LastRow, (look, value) => look.LastRow = value), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Design.ToggleFirstColumn, (_, payload) => ToggleTableLook(payload, look => look.FirstColumn, (look, value) => look.FirstColumn = value), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Design.ToggleLastColumn, (_, payload) => ToggleTableLook(payload, look => look.LastColumn, (look, value) => look.LastColumn = value), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Design.ToggleBandedRows, (_, payload) => ToggleTableLook(payload, look => look.BandedRows, (look, value) => look.BandedRows = value), CanEditTable);
        _router.RegisterAction(EditorTableCommandIds.Design.ToggleBandedColumns, (_, payload) => ToggleTableLook(payload, look => look.BandedColumns, (look, value) => look.BandedColumns = value), CanEditTable);
    }

    private bool CanEditTable(RibbonContextSnapshot? context, object? payload)
    {
        if (context.HasValue)
        {
            return context.Value.Selection.IsInTable;
        }

        return TryGetTableContext(out _);
    }

    /// <summary>
    /// 跟踪修订模式下表格结构变更尚不能记录为修订，禁用而非静默修改结构。
    /// 单元格内文字编辑不受此限制，仍按插入/删除修订跟踪。
    /// </summary>
    private bool CanEditTableStructure(RibbonContextSnapshot? context, object? payload)
    {
        return !_session.Document.TrackChangesEnabled && CanEditTable(context, payload);
    }

    private bool TryGetTableContext(out TableContext context)
    {
        context = default;
        if (_session.Document.ParagraphCount == 0)
        {
            return false;
        }

        var paragraphIndex = Math.Clamp(_session.Caret.ParagraphIndex, 0, _session.Document.ParagraphCount - 1);
        var location = _session.Document.GetParagraphLocation(paragraphIndex);
        if (!location.IsInTable || location.Table is null)
        {
            return false;
        }

        context = new TableContext(location.Table, location.BlockIndex, location.RowIndex, location.ColumnIndex);
        return true;
    }

    private bool TryGetSelectionRange(out TableSelectionRange range)
    {
        range = default;
        if (_session.Document.ParagraphCount == 0)
        {
            return false;
        }
        var selections = _session.TableSelections;
        if (_session.SelectedTableCells.Count > 0 && selections.Count > 0)
        {
            var selected = ResolvePrimarySelection(selections).Normalize();
            range = new TableSelectionGeometry(selected.Table).Expand(selected);
            return true;
        }

        var selection = _session.Selection.Normalize();
        var startIndex = Math.Clamp(selection.Start.ParagraphIndex, 0, _session.Document.ParagraphCount - 1);
        var endIndex = Math.Clamp(selection.End.ParagraphIndex, 0, _session.Document.ParagraphCount - 1);
        var startLocation = _session.Document.GetParagraphLocation(startIndex);
        var endLocation = _session.Document.GetParagraphLocation(endIndex);
        if (!startLocation.IsInTable || !endLocation.IsInTable || startLocation.Table is null || endLocation.Table is null)
        {
            return false;
        }

        if (!ReferenceEquals(startLocation.Table, endLocation.Table))
        {
            return false;
        }

        // 段落位置中的列号是 Cells 下标，不能直接作为含横向合并的网格列号。
        var geometry = new TableSelectionGeometry(startLocation.Table);
        var startArea = geometry.GetCellRange(startLocation.Cell!);
        var endArea = geometry.GetCellRange(endLocation.Cell!);
        range = geometry.Expand(new TableSelectionRange(startLocation.Table,
            Math.Min(startArea.RowStart, endArea.RowStart), Math.Max(startArea.RowEnd, endArea.RowEnd),
            Math.Min(startArea.ColumnStart, endArea.ColumnStart), Math.Max(startArea.ColumnEnd, endArea.ColumnEnd)));
        return true;
    }

    private TableSelectionRange ResolvePrimarySelection(IReadOnlyList<TableSelectionRange> selections)
    {
        if (TryGetTableContext(out var context))
        {
            for (var i = 0; i < selections.Count; i++)
            {
                if (ReferenceEquals(selections[i].Table, context.Table))
                {
                    return selections[i];
                }
            }
        }

        return selections[0];
    }

    /// <summary>
    /// 行/列结构操作的范围：单个（含纵向合并）单元格以光标所在行和该格横向跨度为准，
    /// 避免整块合并区域被当成“全部行/列已选中”而误删整表或插到合并区外。
    /// </summary>
    private bool TryGetStructuralRange(out TableSelectionRange range)
    {
        range = default;
        if (!TryGetTableContext(out var context))
        {
            return TryGetSelectionRange(out range);
        }

        var table = context.Table;
        if (table.Rows.Count == 0)
        {
            return false;
        }

        var rowIndex = Math.Clamp(context.RowIndex, 0, table.Rows.Count - 1);
        var row = table.Rows[rowIndex];
        if (row.Cells.Count == 0)
        {
            return false;
        }

        var cellIndex = Math.Clamp(context.ColumnIndex, 0, row.Cells.Count - 1);
        // 段落位置中的列号是 Cells 下标，需要经共享网格映射得到实际列跨度。
        var geometry = new TableSelectionGeometry(table);
        var area = geometry.GetCellRange(row.Cells[cellIndex]);

        // 所选单元格全部属于同一合并区域时（单个合并格被整体选中），
        // 行列结构操作仍以光标所在行为准，不能把合并跨度当成多行/多列选择。
        var selected = _session.SelectedTableCells;
        foreach (var cell in selected)
        {
            if (geometry.GetCellRange(cell) != area)
            {
                return TryGetSelectionRange(out range);
            }
        }

        range = new TableSelectionRange(table, rowIndex, rowIndex, area.ColumnStart, area.ColumnEnd);
        return true;
    }

    private void InsertRow(bool insertAbove)
    {
        if (!TryGetStructuralRange(out var range))
        {
            return;
        }

        var table = range.Table;
        if (table.Rows.Count == 0)
        {
            var emptyRow = BuildEmptyRow(GetColumnCount(table));
            table.Rows.Add(emptyRow);
            PublishInsertedRow(emptyRow);
            _session.RefreshLayout();
            return;
        }

        var rowStart = Math.Clamp(range.RowStart, 0, table.Rows.Count - 1);
        var rowEnd = Math.Clamp(range.RowEnd, 0, table.Rows.Count - 1);
        if (rowEnd < rowStart)
        {
            (rowStart, rowEnd) = (rowEnd, rowStart);
        }

        var insertIndex = insertAbove ? rowStart : rowEnd + 1;
        insertIndex = Math.Clamp(insertIndex, 0, table.Rows.Count);
        var templateIndex = insertAbove ? rowStart : Math.Clamp(rowEnd, 0, table.Rows.Count - 1);
        var templateRow = table.Rows[templateIndex];
        var insertParagraph = FindRowStartParagraph(templateRow, insertAbove ? 0 : CountParagraphs(templateRow));
        // 合并范围只决定插入边界，一次命令始终新增一行，避免将合并跨度当作数量。
        var newRow = BuildRowFromTemplate(table, templateRow, insertIndex);
        table.Rows.Insert(insertIndex, newRow);
        PublishParagraphReplacement(insertParagraph, 0, CountParagraphs(newRow));

        _session.RefreshLayout();
    }

    private void PublishInsertedRow(TableRow row)
    {
        var start = FindRowStartParagraph(row, 0);
        PublishParagraphReplacement(start, 0, CountParagraphs(row));
    }

    private int FindRowStartParagraph(TableRow row, int skippedParagraphs)
    {
        // 插入点取该行首段的展平段落索引，跳过行内已有段落即可定位行尾。
        var first = FindFirstParagraph(row);
        if (first is null)
        {
            return -1;
        }

        var index = FindParagraphIndex(_session.Document, first);
        return index < 0 ? index : index + skippedParagraphs;
    }

    private void InsertColumn(bool insertLeft)
    {
        if (!TryGetStructuralRange(out var range))
        {
            return;
        }

        var table = range.Table;
        if (table.Rows.Count == 0)
        {
            var emptyRow = BuildEmptyRow(GetColumnCount(table));
            table.Rows.Add(emptyRow);
            PublishInsertedRow(emptyRow);
            _session.RefreshLayout();
            return;
        }

        var columnCount = GetColumnCount(table);
        if (columnCount <= 0)
        {
            return;
        }

        var columnStart = Math.Clamp(range.ColumnStart, 0, columnCount - 1);
        var columnEnd = Math.Clamp(range.ColumnEnd, 0, columnCount - 1);
        if (columnEnd < columnStart)
        {
            (columnStart, columnEnd) = (columnEnd, columnStart);
        }

        var insertIndex = insertLeft ? columnStart : columnEnd + 1;
        // 选区跨度不代表插入数量，左右插入操作均只增加一列。
        InsertColumnAt(table, insertIndex, PublishInsertedCell);

        SynchronizeColumnMetrics(table);
        _session.RefreshLayout();
    }

    private void DeleteRow()
    {
        if (!TryGetStructuralRange(out var range)) return;
        var table = range.Table;
        if (range.RowStart == 0 && range.RowEnd >= table.Rows.Count - 1) { RemoveTable(table); return; }
        var startParagraph = FindRowStartParagraph(table.Rows[Math.Clamp(range.RowStart, 0, table.Rows.Count - 1)], 0);
        var removedParagraphs = CountParagraphs(table, range.RowStart, range.RowEnd);
        var migratesContent = DeleteRowMigratesContent(table, range.RowStart, range.RowEnd);
        // 删除纵向合并起始行前，先把锚格内容迁移到首个存活的延续行，避免丢文本。
        MigrateVerticalMergeContentBeforeDelete(table, range.RowStart, range.RowEnd);
        for (var row = Math.Min(range.RowEnd, table.Rows.Count - 1); row >= range.RowStart; row--) table.Rows.RemoveAt(row);
        NormalizeVerticalMerges(table);
        RestoreCaretAfterStructureChange(table, range.RowStart);
        if (migratesContent)
        {
            // 内容跨行移动后位置不是线性平移，交由锚点按稳定身份重新定位。
            InvalidatePositionMaps();
        }
        else
        {
            PublishParagraphReplacement(startParagraph, removedParagraphs, 0);
        }
    }

    private void DeleteColumn()
    {
        if (!TryGetStructuralRange(out var range)) return;
        var table = range.Table;
        if (range.ColumnStart == 0 && range.ColumnEnd >= GetColumnCount(table) - 1) { RemoveTable(table); return; }
        for (var column = range.ColumnEnd; column >= range.ColumnStart; column--) RemoveColumnAt(table, column);
        SynchronizeColumnMetrics(table);
        RestoreCaretAfterStructureChange(table, range.RowStart);
    }

    private void DeleteTable()
    {
        if (_session.SelectedTableCells.Count > 0 && _session.TableSelections.Count > 0)
            RemoveTable(ResolvePrimarySelection(_session.TableSelections).Table);
        else if (TryGetTableContext(out var context)) RemoveTable(context.Table);
    }

    private void RemoveTable(TableBlock table)
    {
        // 按实际父容器删除；嵌套表格不会误删外层表格。
        var replacement = new ParagraphBlock();
        if (!ReplaceTable(_session.Document.Blocks, table, replacement)) return;
        // 整个表格被替换为一段正文，表格内外的原位置不能线性换算。
        InvalidatePositionMaps();
        _session.RefreshLayout();
        for (var index = 0; index < _session.Document.ParagraphCount; index++)
            if (ReferenceEquals(_session.Document.GetParagraph(index), replacement))
            { var point = new TextPosition(index, 0); _session.SetSelection(new TextRange(point, point)); return; }
    }

    private static bool ReplaceTable(List<Block> blocks, TableBlock table, ParagraphBlock replacement)
    {
        for (var index = 0; index < blocks.Count; index++)
        {
            if (ReferenceEquals(blocks[index], table)) { blocks[index] = replacement; return true; }
            if (blocks[index] is not TableBlock parent) continue;
            foreach (var row in parent.Rows)
            foreach (var cell in row.Cells) if (ReplaceTable(cell.Blocks, table, replacement)) return true;
        }
        return false;
    }

    private void RestoreCaretAfterStructureChange(TableBlock table, int preferredRow)
    {
        // 清除已删除单元格的引用，并将插入点放回剩余表格中有效的段落。
        var row = Math.Clamp(preferredRow, 0, table.Rows.Count - 1);
        var target = table.Rows[row].Cells[0];
        _session.RefreshLayout();
        for (var index = 0; index < _session.Document.ParagraphCount; index++)
            if (ReferenceEquals(_session.Document.GetParagraphLocation(index).Cell, target))
            { var point = new TextPosition(index, 0); _session.SetSelection(new TextRange(point, point)); return; }
    }

    private void ApplyTableStyle(object? payload)
    {
        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var styleId = payload as string;
        context.Table.StyleId = string.IsNullOrWhiteSpace(styleId) ? null : styleId.Trim();
        _session.RefreshLayout();
    }

    private void ToggleTableLook(object? payload, Func<TableLook, bool> selector, Action<TableLook, bool> setter)
    {
        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var properties = context.Table.Properties;
        var look = properties.Look ?? new TableLook();
        var current = selector(look);
        var next = payload is bool requested ? requested : !current;
        setter(look, next);
        properties.Look = look;
        _session.RefreshLayout();
    }

    private void ToggleRepeatHeaderRows()
    {
        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var table = context.Table;
        if (table.Rows.Count == 0)
        {
            return;
        }

        var headerEnd = context.RowIndex;
        if (TryGetSelectionRange(out var range))
        {
            headerEnd = range.RowEnd;
        }

        headerEnd = Math.Clamp(headerEnd, 0, table.Rows.Count - 1);
        var shouldClear = true;
        for (var i = 0; i <= headerEnd; i++)
        {
            if (table.Rows[i].Properties.RepeatOnEachPage != true)
            {
                shouldClear = false;
                break;
            }
        }

        if (shouldClear)
        {
            for (var i = 0; i < table.Rows.Count; i++)
            {
                table.Rows[i].Properties.RepeatOnEachPage = false;
            }

            _session.RefreshLayout();
            return;
        }

        for (var i = 0; i < table.Rows.Count; i++)
        {
            table.Rows[i].Properties.RepeatOnEachPage = i <= headerEnd;
        }

        _session.RefreshLayout();
    }

    private void ApplyTableProperties(object? payload)
    {
        if (payload is not EditorTablePropertiesDialogOptions options)
        {
            return;
        }

        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var table = context.Table;
        var updated = false;

        if (options.Alignment.HasValue)
        {
            table.Properties.Alignment = options.Alignment;
            updated = true;
        }

        if (options.LayoutMode.HasValue)
        {
            table.Properties.LayoutMode = options.LayoutMode;
            updated = true;
        }

        if (options.PreferredWidthUnit == TableWidthUnit.Auto)
        {
            table.Properties.Width = null;
            table.Properties.WidthUnit = TableWidthUnit.Auto;
            updated = true;
        }
        else if (options.PreferredWidth.HasValue)
        {
            table.Properties.Width = MathF.Max(0f, options.PreferredWidth.Value);
            table.Properties.WidthUnit = options.PreferredWidthUnit ?? TableWidthUnit.Dxa;
            updated = true;
        }

        if (options.Indent.HasValue)
        {
            table.Properties.Indent = MathF.Max(0f, options.Indent.Value);
            table.Properties.IndentUnit = options.IndentUnit ?? TableWidthUnit.Dxa;
            updated = true;
        }

        if (options.CellSpacing.HasValue)
        {
            table.Properties.CellSpacing = MathF.Max(0f, options.CellSpacing.Value);
            table.Properties.CellSpacingUnit = options.CellSpacingUnit ?? TableWidthUnit.Dxa;
            updated = true;
        }

        if (options.CellPadding.HasValue)
        {
            table.Properties.CellPadding = options.CellPadding;
            updated = true;
        }

        var selectionRange = GetSelectionRangeOrCurrent(context);
        if (options.RowHeight.HasValue
            || options.RowHeightRule.HasValue
            || options.CantSplit.HasValue
            || options.RepeatHeaderRows.HasValue)
        {
            ApplyRowProperties(selectionRange, options);
            updated = true;
        }

        if (options.ColumnWidth.HasValue)
        {
            ApplyColumnWidth(selectionRange, options.ColumnWidth.Value);
            updated = true;
        }

        if (options.CellVerticalAlignment.HasValue)
        {
            ApplyCellVerticalAlignment(selectionRange, options.CellVerticalAlignment.Value);
            updated = true;
        }

        if (updated)
        {
            _session.RefreshLayout();
        }
    }

    private void MergeCells()
    {
        if (!TryGetSelectionRange(out var range))
        {
            return;
        }

        range = ClampSelectionRange(range);
        if (range.RowStart == range.RowEnd && range.ColumnStart == range.ColumnEnd)
        {
            return;
        }

        var mergeWidth = range.ColumnEnd - range.ColumnStart + 1;
        var mergeHeight = range.RowEnd - range.RowStart + 1;
        TableCell? mergedOriginCell = null;
        for (var rowIndex = range.RowStart; rowIndex <= range.RowEnd; rowIndex++)
        {
            var row = range.Table.Rows[rowIndex];
            var originCell = MergeRowCells(row, range.ColumnStart, range.ColumnEnd);
            if (originCell is null)
            {
                continue;
            }

            if (mergeHeight > 1)
            {
                if (rowIndex == range.RowStart)
                {
                    mergedOriginCell = originCell;
                    originCell.VerticalMerge = TableCellVerticalMerge.Restart;
                }
                else
                {
                    // 纵向合并按行优先保留内容：后续行内容并入起始格，延续格只留空段落。
                    if (mergedOriginCell is not null && !ReferenceEquals(mergedOriginCell, originCell))
                    {
                        AppendCellContent(mergedOriginCell, originCell);
                        ClearCellContent(originCell);
                    }

                    originCell.VerticalMerge = TableCellVerticalMerge.Continue;
                }
            }
            else
            {
                originCell.VerticalMerge = TableCellVerticalMerge.None;
            }

            originCell.ColumnSpan = mergeWidth;
        }

        // 合并把多个单元格内容移到起始格，原位置无法线性换算。
        InvalidatePositionMaps();
        _session.RefreshLayout();
    }

    private void SplitCells()
    {
        if (!TryGetSelectionRange(out var range))
        {
            return;
        }

        range = ClampSelectionRange(range);
        var table = range.Table;

        for (var rowIndex = range.RowStart; rowIndex <= range.RowEnd; rowIndex++)
        {
            if (rowIndex < 0 || rowIndex >= table.Rows.Count)
            {
                continue;
            }

            var row = table.Rows[rowIndex];
            var placements = GetRowPlacements(row);
            for (var placementIndex = placements.Count - 1; placementIndex >= 0; placementIndex--)
            {
                var placement = placements[placementIndex];
                if (!IntersectsColumns(placement, range.ColumnStart, range.ColumnEnd))
                {
                    continue;
                }

                var cell = placement.Cell;
                var originalSpan = Math.Max(1, cell.ColumnSpan);
                if (cell.VerticalMerge != TableCellVerticalMerge.None)
                {
                    ClearVerticalMerge(table, rowIndex, placement.Start, originalSpan);
                }

                if (originalSpan > 1)
                {
                    cell.ColumnSpan = 1;
                    for (var i = 1; i < originalSpan; i++)
                    {
                        row.Cells.Insert(placement.Index + i, CreateCellFromTemplate(cell));
                    }
                }
            }
        }

        // 拆分把起始格内容留在首格并为其余格新建段落，锚点按稳定身份重新定位。
        InvalidatePositionMaps();
        _session.RefreshLayout();
    }

    private void AutoFitContents()
    {
        if (!TryGetSelectionRange(out var range))
        {
            return;
        }

        var properties = range.Table.Properties;
        properties.LayoutMode = TableLayoutMode.Auto;
        properties.ColumnWidths.Clear();
        properties.Width = null;
        properties.WidthUnit = null;
        _session.RefreshLayout();
    }

    private void AutoFitWindow()
    {
        if (!TryGetSelectionRange(out var range))
        {
            return;
        }

        var properties = range.Table.Properties;
        properties.LayoutMode = TableLayoutMode.Auto;
        properties.ColumnWidths.Clear();
        properties.Width = 100f;
        properties.WidthUnit = TableWidthUnit.Pct;
        _session.RefreshLayout();
    }

    private void FixedColumnWidth()
    {
        if (!TryGetSelectionRange(out var range))
        {
            return;
        }

        if (!TryGetTableLayout(range.Table, out var layout))
        {
            return;
        }

        var properties = range.Table.Properties;
        properties.LayoutMode = TableLayoutMode.Fixed;
        properties.ColumnWidths.Clear();
        properties.ColumnWidths.AddRange(layout.ColumnWidths);
        _session.RefreshLayout();
    }

    private void SetColumnWidths(object? payload)
    {
        if (payload is not EditorTableColumnWidthsRequest request)
        {
            return;
        }

        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var widths = request.ColumnWidths.Span;
        if (widths.IsEmpty)
        {
            return;
        }

        var table = context.Table;
        var columnCount = GetColumnCount(table);
        if (columnCount <= 0)
        {
            return;
        }

        var properties = table.Properties;
        properties.LayoutMode = TableLayoutMode.Fixed;
        properties.ColumnWidths.Clear();

        var count = Math.Min(columnCount, widths.Length);
        for (var i = 0; i < count; i++)
        {
            properties.ColumnWidths.Add(MathF.Max(0f, widths[i]));
        }

        if (properties.ColumnWidths.Count == 0)
        {
            return;
        }

        if (properties.ColumnWidths.Count < columnCount)
        {
            var fillWidth = properties.ColumnWidths[^1];
            for (var i = properties.ColumnWidths.Count; i < columnCount; i++)
            {
                properties.ColumnWidths.Add(fillWidth);
            }
        }

        SynchronizeColumnMetrics(table);

        _session.RefreshLayout();
    }

    private static void SynchronizeColumnMetrics(TableBlock table)
    {
        var properties = table.Properties;
        if (properties.ColumnWidths.Count == 0) return;
        // DOCX 的 tcW 也是排版约束，拖动网格后同步每格（含合并格）的首选宽度。
        // 否则导入表格中的旧宽度会把缩小的列重新撑开，保存重开后也无法保留拖动结果。
        foreach (var row in table.Rows)
        {
            var column = Math.Max(0, row.Properties.GridBefore ?? 0);
            foreach (var cell in row.Cells)
            {
                var span = Math.Max(1, cell.ColumnSpan);
                var cellWidth = 0f;
                for (var offset = 0; offset < span && column + offset < properties.ColumnWidths.Count; offset++)
                    cellWidth += properties.ColumnWidths[column + offset];
                cell.Properties.PreferredWidth = cellWidth;
                cell.Properties.PreferredWidthUnit = TableWidthUnit.Dxa;
                column += span;
            }
        }
        var tableWidth = 0f;
        foreach (var width in properties.ColumnWidths) tableWidth += width;
        properties.Width = tableWidth;
        properties.WidthUnit = TableWidthUnit.Dxa;

    }

    private void SetRowHeight(object? payload)
    {
        if (payload is not EditorTableRowHeightRequest request)
        {
            return;
        }

        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var table = context.Table;
        if (table.Rows.Count == 0)
        {
            return;
        }

        var rowIndex = Math.Clamp(request.RowIndex, 0, table.Rows.Count - 1);
        var rowProperties = table.Rows[rowIndex].Properties;
        rowProperties.Height = MathF.Max(0f, request.Height);
        rowProperties.HeightRule = request.Rule;
        _session.RefreshLayout();
    }

    private void DistributeColumns()
    {
        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var table = context.Table;
        var columnCount = GetColumnCount(table);
        if (columnCount <= 0)
        {
            return;
        }

        float width;
        if (TryGetTableLayout(table, out var layout))
        {
            width = layout.ColumnWidths.Sum() / columnCount;
        }
        else if (table.Properties.ColumnWidths.Count > 0)
        {
            width = table.Properties.ColumnWidths.Sum() / columnCount;
        }
        else
        {
            width = 80f;
        }

        table.Properties.LayoutMode = TableLayoutMode.Fixed;
        table.Properties.ColumnWidths.Clear();
        for (var i = 0; i < columnCount; i++)
        {
            table.Properties.ColumnWidths.Add(width);
        }

        _session.RefreshLayout();
    }

    private void DistributeRows()
    {
        if (!TryGetTableContext(out var context))
        {
            return;
        }

        var table = context.Table;
        if (table.Rows.Count == 0)
        {
            return;
        }

        float height;
        if (TryGetTableLayout(table, out var layout) && layout.RowHeights.Count > 0)
        {
            height = layout.RowHeights.Sum() / layout.RowHeights.Count;
        }
        else
        {
            height = MathF.Max(_session.Layout.LineHeight * 1.2f, 12f);
        }

        foreach (var row in table.Rows)
        {
            row.Properties.Height = height;
            row.Properties.HeightRule = TableRowHeightRule.Exact;
        }

        _session.RefreshLayout();
    }

    private void ApplyVerticalAlignment(TableCellVerticalAlignment alignment)
    {
        if (!TryGetSelectionRange(out var range))
        {
            return;
        }

        range = ClampSelectionRange(range);
        ApplyCellVerticalAlignment(range, alignment);
        _session.RefreshLayout();
    }

    private static void ApplyCellVerticalAlignment(TableSelectionRange range, TableCellVerticalAlignment alignment)
    {
        for (var rowIndex = range.RowStart; rowIndex <= range.RowEnd; rowIndex++)
        {
            var row = range.Table.Rows[rowIndex];
            foreach (var placement in GetRowPlacements(row))
            {
                if (placement.Start > range.ColumnEnd || placement.Start + placement.Span - 1 < range.ColumnStart)
                {
                    continue;
                }

                placement.Cell.Properties.VerticalAlignment = alignment;
            }
        }
    }

    private TableSelectionRange GetSelectionRangeOrCurrent(TableContext context)
    {
        if (TryGetSelectionRange(out var range))
        {
            return ClampSelectionRange(range);
        }

        var rowIndex = Math.Clamp(context.RowIndex, 0, Math.Max(0, context.Table.Rows.Count - 1));
        var columnCount = GetColumnCount(context.Table);
        var columnIndex = Math.Clamp(context.ColumnIndex, 0, Math.Max(0, columnCount - 1));
        return new TableSelectionRange(context.Table, rowIndex, rowIndex, columnIndex, columnIndex);
    }

    private static TableSelectionRange ClampSelectionRange(TableSelectionRange range)
    {
        var rowCount = Math.Max(1, range.Table.Rows.Count);
        var columnCount = Math.Max(1, GetColumnCount(range.Table));
        var rowStart = Math.Clamp(range.RowStart, 0, rowCount - 1);
        var rowEnd = Math.Clamp(range.RowEnd, 0, rowCount - 1);
        if (rowEnd < rowStart)
        {
            (rowStart, rowEnd) = (rowEnd, rowStart);
        }

        var columnStart = Math.Clamp(range.ColumnStart, 0, columnCount - 1);
        var columnEnd = Math.Clamp(range.ColumnEnd, 0, columnCount - 1);
        if (columnEnd < columnStart)
        {
            (columnStart, columnEnd) = (columnEnd, columnStart);
        }

        return range with
        {
            RowStart = rowStart,
            RowEnd = rowEnd,
            ColumnStart = columnStart,
            ColumnEnd = columnEnd
        };
    }

    private static void ApplyRowProperties(TableSelectionRange range, EditorTablePropertiesDialogOptions options)
    {
        var rowStart = Math.Clamp(range.RowStart, 0, Math.Max(0, range.Table.Rows.Count - 1));
        var rowEnd = Math.Clamp(range.RowEnd, 0, Math.Max(0, range.Table.Rows.Count - 1));
        if (rowEnd < rowStart)
        {
            (rowStart, rowEnd) = (rowEnd, rowStart);
        }

        for (var rowIndex = rowStart; rowIndex <= rowEnd; rowIndex++)
        {
            var rowProperties = range.Table.Rows[rowIndex].Properties;
            if (options.RowHeight.HasValue)
            {
                rowProperties.Height = MathF.Max(0f, options.RowHeight.Value);
            }

            if (options.RowHeightRule.HasValue)
            {
                rowProperties.HeightRule = options.RowHeightRule.Value;
            }

            if (options.CantSplit.HasValue)
            {
                rowProperties.CantSplit = options.CantSplit.Value;
            }

            if (options.RepeatHeaderRows.HasValue)
            {
                rowProperties.RepeatOnEachPage = options.RepeatHeaderRows.Value;
            }
        }
    }

    private void ApplyColumnWidth(TableSelectionRange range, float width)
    {
        var columnCount = GetColumnCount(range.Table);
        if (columnCount <= 0)
        {
            return;
        }

        var columnStart = Math.Clamp(range.ColumnStart, 0, columnCount - 1);
        var columnEnd = Math.Clamp(range.ColumnEnd, 0, columnCount - 1);
        if (columnEnd < columnStart)
        {
            (columnStart, columnEnd) = (columnEnd, columnStart);
        }

        var normalizedWidth = MathF.Max(0f, width);
        if (normalizedWidth <= 0f)
        {
            return;
        }

        var buffer = ArrayPool<float>.Shared.Rent(columnCount);
        var span = buffer.AsSpan(0, columnCount);
        try
        {
            if (TryGetTableLayout(range.Table, out var layout) && layout.ColumnWidths.Count > 0)
            {
                for (var i = 0; i < columnCount; i++)
                {
                    span[i] = i < layout.ColumnWidths.Count ? layout.ColumnWidths[i] : normalizedWidth;
                }
            }
            else if (range.Table.Properties.ColumnWidths.Count > 0)
            {
                var fallback = range.Table.Properties.ColumnWidths[^1];
                for (var i = 0; i < columnCount; i++)
                {
                    span[i] = i < range.Table.Properties.ColumnWidths.Count
                        ? range.Table.Properties.ColumnWidths[i]
                        : fallback;
                }
            }
            else
            {
                span.Fill(normalizedWidth);
            }

            for (var i = columnStart; i <= columnEnd; i++)
            {
                span[i] = normalizedWidth;
            }

            range.Table.Properties.LayoutMode = TableLayoutMode.Fixed;
            range.Table.Properties.ColumnWidths.Clear();
            for (var i = 0; i < columnCount; i++)
            {
                range.Table.Properties.ColumnWidths.Add(MathF.Max(0f, span[i]));
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(buffer);
        }
    }

    private static TableRow BuildRowFromTemplate(TableBlock table, TableRow templateRow, int insertIndex)
    {
        var newRow = new TableRow();
        CopyTableRowProperties(templateRow.Properties, newRow.Properties);

        var columnIndex = Math.Max(0, newRow.Properties.GridBefore ?? 0);
        foreach (var cell in templateRow.Cells)
        {
            var span = Math.Max(1, cell.ColumnSpan);
            var newCell = CreateCellFromTemplate(cell);
            newCell.ColumnSpan = span;
            newCell.VerticalMerge = ResolveVerticalMergeForInsert(table, insertIndex, columnIndex, span);
            newRow.Cells.Add(newCell);
            columnIndex += span;
        }

        if (newRow.Cells.Count == 0)
        {
            newRow.Cells.Add(CreateCellFromTemplate(null));
        }

        return newRow;
    }

    private static TableRow BuildEmptyRow(int columnCount)
    {
        var row = new TableRow();
        for (var i = 0; i < columnCount; i++)
        {
            row.Cells.Add(CreateCellFromTemplate(null));
        }

        return row;
    }

    private static void InsertColumnAt(TableBlock table, int insertIndex, Action<TableCell>? insertedCell = null)
    {
        var columnCount = Math.Max(1, GetColumnCount(table));
        insertIndex = Math.Clamp(insertIndex, 0, columnCount);
        foreach (var row in table.Rows)
        {
            var inserted = false;
            var gridBefore = Math.Max(0, row.Properties.GridBefore ?? 0);
            var gridAfter = Math.Max(0, row.Properties.GridAfter ?? 0);
            var totalSpan = 0;
            foreach (var rowCell in row.Cells)
            {
                totalSpan += Math.Max(1, rowCell.ColumnSpan);
            }

            var cellRegionStart = gridBefore;
            var cellRegionEnd = gridBefore + totalSpan;
            // 在首尾单元格边界插入真实单元格；只有落在省略网格内才扩展 GridBefore/After。
            if (insertIndex < cellRegionStart)
            {
                row.Properties.GridBefore = gridBefore + 1;
                continue;
            }

            if (insertIndex > cellRegionEnd)
            {
                row.Properties.GridAfter = gridAfter + 1;
                continue;
            }

            var columnCursor = gridBefore;
            for (var cellIndex = 0; cellIndex < row.Cells.Count; cellIndex++)
            {
                var cell = row.Cells[cellIndex];
                var span = Math.Max(1, cell.ColumnSpan);
                var cellStart = columnCursor;
                var cellEnd = columnCursor + span;

                if (insertIndex > cellStart && insertIndex < cellEnd)
                {
                    cell.ColumnSpan = span + 1;
                    inserted = true;
                    break;
                }

                if (insertIndex == cellStart)
                {
                    var newCell = CreateCellFromTemplate(cell);
                    row.Cells.Insert(cellIndex, newCell);
                    insertedCell?.Invoke(newCell);
                    inserted = true;
                    break;
                }

                if (insertIndex == cellEnd)
                {
                    var newCell = CreateCellFromTemplate(cell);
                    row.Cells.Insert(cellIndex + 1, newCell);
                    insertedCell?.Invoke(newCell);
                    inserted = true;
                    break;
                }

                columnCursor = cellEnd;
            }

            if (!inserted)
            {
                row.Properties.GridAfter = gridAfter + 1;
            }
        }

        if (table.Properties.ColumnWidths.Count > 0)
        {
            var widthIndex = Math.Clamp(insertIndex, 0, table.Properties.ColumnWidths.Count);
            var sampleIndex = Math.Clamp(widthIndex - 1, 0, table.Properties.ColumnWidths.Count - 1);
            var width = table.Properties.ColumnWidths.Count == 0 ? 0f : table.Properties.ColumnWidths[sampleIndex];
            table.Properties.ColumnWidths.Insert(widthIndex, width);
        }
    }

    private void RemoveColumnAt(TableBlock table, int columnIndex)
    {
        var columnCount = GetColumnCount(table);
        if (columnCount <= 1)
        {
            return;
        }

        columnIndex = Math.Clamp(columnIndex, 0, columnCount - 1);
        foreach (var row in table.Rows)
        {
            var gridBefore = Math.Max(0, row.Properties.GridBefore ?? 0);
            var gridAfter = Math.Max(0, row.Properties.GridAfter ?? 0);
            var totalSpan = 0;
            foreach (var rowCell in row.Cells)
            {
                totalSpan += Math.Max(1, rowCell.ColumnSpan);
            }

            var cellRegionStart = gridBefore;
            var cellRegionEnd = gridBefore + totalSpan;
            if (columnIndex < cellRegionStart)
            {
                row.Properties.GridBefore = Math.Max(0, gridBefore - 1);
                continue;
            }

            if (columnIndex >= cellRegionEnd)
            {
                row.Properties.GridAfter = Math.Max(0, gridAfter - 1);
                continue;
            }

            if (!TryGetCellAtColumn(row, columnIndex, out var cell, out var cellIndex, out _))
            {
                continue;
            }

            if (cell.ColumnSpan > 1)
            {
                cell.ColumnSpan = Math.Max(1, cell.ColumnSpan - 1);
            }
            else
            {
                // 删除真实单元格会移除其段落，发布旧范围到新范围的映射。
                var startParagraph = FindParagraphIndex(_session.Document, FindFirstParagraph(cell.Blocks));
                var removedParagraphs = CountParagraphs(cell.Blocks);
                row.Cells.RemoveAt(cellIndex);
                var replacementParagraphs = 0;
                if (row.Cells.Count == 0)
                {
                    var replacement = CreateCellFromTemplate(null);
                    row.Cells.Add(replacement);
                    replacementParagraphs = CountParagraphs(replacement.Blocks);
                }

                PublishParagraphReplacement(startParagraph, removedParagraphs, replacementParagraphs);
            }
        }

        if (table.Properties.ColumnWidths.Count > columnIndex)
        {
            table.Properties.ColumnWidths.RemoveAt(columnIndex);
        }
    }

    private static TableCell? MergeRowCells(TableRow row, int columnStart, int columnEnd)
    {
        var placements = GetRowPlacements(row);
        if (placements.Count == 0)
        {
            return null;
        }

        var originIndex = placements.FindIndex(p => columnStart >= p.Start && columnStart < p.Start + p.Span);
        if (originIndex < 0)
        {
            return null;
        }

        var origin = placements[originIndex];
        for (var i = placements.Count - 1; i >= 0; i--)
        {
            var placement = placements[i];
            if (placement.Index == origin.Index)
            {
                continue;
            }

            if (placement.Start >= columnStart && placement.Start <= columnEnd)
            {
                AppendCellContent(origin.Cell, placement.Cell);
                row.Cells.RemoveAt(placement.Index);
            }
        }

        return origin.Cell;
    }

    private static void AppendCellContent(TableCell target, TableCell source)
    {
        if (source.Paragraphs.Count == 0)
        {
            return;
        }

        if (target.Paragraphs.Count > 0)
        {
            target.Paragraphs.Add(new ParagraphBlock());
        }

        target.Paragraphs.AddRange(source.Paragraphs);
    }

    /// <summary>删除纵向合并起始行前，把锚格内容迁移到首个存活的延续行。</summary>
    private static void MigrateVerticalMergeContentBeforeDelete(TableBlock table, int rowStart, int rowEnd)
    {
        var lastRemoved = Math.Min(rowEnd, table.Rows.Count - 1);
        var firstSurvivor = lastRemoved + 1;
        if (lastRemoved < 0 || firstSurvivor >= table.Rows.Count)
        {
            return;
        }

        for (var rowIndex = Math.Max(0, rowStart); rowIndex <= lastRemoved; rowIndex++)
        {
            foreach (var placement in GetRowPlacements(table.Rows[rowIndex]))
            {
                if (placement.Cell.VerticalMerge != TableCellVerticalMerge.Restart)
                {
                    continue;
                }

                if (!TryGetCellAtColumn(table.Rows[firstSurvivor], placement.Start, out var target, out _, out var targetStart))
                {
                    continue;
                }

                if (targetStart != placement.Start
                    || target.ColumnSpan != placement.Span
                    || target.VerticalMerge != TableCellVerticalMerge.Continue)
                {
                    continue;
                }

                PrependCellContent(target, placement.Cell);
                target.VerticalMerge = TableCellVerticalMerge.Restart;
            }
        }
    }

    private static void PrependCellContent(TableCell target, TableCell source)
    {
        if (source.Paragraphs.Count == 0)
        {
            return;
        }

        if (IsCellContentEmpty(target))
        {
            target.Paragraphs.Clear();
            target.Paragraphs.AddRange(source.Paragraphs);
            return;
        }

        var existing = target.Paragraphs.ToArray();
        target.Paragraphs.Clear();
        target.Paragraphs.AddRange(source.Paragraphs);
        target.Paragraphs.Add(new ParagraphBlock());
        target.Paragraphs.AddRange(existing);
    }

    private static void ClearCellContent(TableCell cell)
    {
        cell.Paragraphs.Clear();
        cell.Paragraphs.Add(new ParagraphBlock());
    }

    private static bool IsCellContentEmpty(TableCell cell)
    {
        if (cell.Paragraphs.Count == 0)
        {
            return true;
        }

        if (cell.Paragraphs.Count > 1)
        {
            return false;
        }

        return DocumentEditHelpers.GetParagraphText(cell.Paragraphs[0]).Length == 0;
    }

    private static void ClearVerticalMerge(TableBlock table, int rowIndex, int columnStart, int columnSpan)
    {
        var topRow = rowIndex;
        while (topRow > 0 && TryGetCellAtColumn(table.Rows[topRow], columnStart, out var above, out _, out _)
               && above.VerticalMerge == TableCellVerticalMerge.Continue
               && above.ColumnSpan == columnSpan)
        {
            topRow--;
        }

        for (var row = topRow; row < table.Rows.Count; row++)
        {
            if (!TryGetCellAtColumn(table.Rows[row], columnStart, out var cell, out _, out _))
            {
                break;
            }

            if (cell.ColumnSpan != columnSpan)
            {
                break;
            }

            if (cell.VerticalMerge == TableCellVerticalMerge.None)
            {
                break;
            }

            cell.VerticalMerge = TableCellVerticalMerge.None;
        }
    }

    private static void NormalizeVerticalMerges(TableBlock table)
    {
        for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            var row = table.Rows[rowIndex];
            foreach (var placement in GetRowPlacements(row))
            {
                if (placement.Cell.VerticalMerge != TableCellVerticalMerge.Continue)
                {
                    continue;
                }

                if (rowIndex == 0)
                {
                    placement.Cell.VerticalMerge = TableCellVerticalMerge.Restart;
                    continue;
                }

                if (!TryGetCellAtColumn(table.Rows[rowIndex - 1], placement.Start, out var above, out _, out _)
                    || above.VerticalMerge == TableCellVerticalMerge.None
                    || above.ColumnSpan != placement.Span)
                {
                    placement.Cell.VerticalMerge = TableCellVerticalMerge.Restart;
                }
            }
        }
    }

    private static bool TryGetCellAtColumn(
        TableRow row,
        int columnIndex,
        out TableCell cell,
        out int cellIndex,
        out int cellStart)
    {
        var cursor = Math.Max(0, row.Properties.GridBefore ?? 0);
        for (var i = 0; i < row.Cells.Count; i++)
        {
            var current = row.Cells[i];
            var span = Math.Max(1, current.ColumnSpan);
            if (columnIndex >= cursor && columnIndex < cursor + span)
            {
                cell = current;
                cellIndex = i;
                cellStart = cursor;
                return true;
            }

            cursor += span;
        }

        cell = null!;
        cellIndex = -1;
        cellStart = -1;
        return false;
    }

    private static int GetColumnCount(TableBlock table)
    {
        var max = 0;
        foreach (var row in table.Rows)
        {
            var count = Math.Max(0, row.Properties.GridBefore ?? 0);
            foreach (var cell in row.Cells)
            {
                count += Math.Max(1, cell.ColumnSpan);
            }

            count += Math.Max(0, row.Properties.GridAfter ?? 0);
            max = Math.Max(max, count);
        }

        return Math.Max(max, 1);
    }

    private static List<CellPlacement> GetRowPlacements(TableRow row)
    {
        var placements = new List<CellPlacement>();
        var cursor = Math.Max(0, row.Properties.GridBefore ?? 0);
        for (var i = 0; i < row.Cells.Count; i++)
        {
            var cell = row.Cells[i];
            var span = Math.Max(1, cell.ColumnSpan);
            placements.Add(new CellPlacement(cell, i, cursor, span));
            cursor += span;
        }

        return placements;
    }

    private static bool IntersectsColumns(CellPlacement placement, int columnStart, int columnEnd)
    {
        var start = placement.Start;
        var end = placement.Start + placement.Span - 1;
        return end >= columnStart && start <= columnEnd;
    }

    private static TableCell CreateCellFromTemplate(TableCell? template)
    {
        var cell = new TableCell();
        cell.Paragraphs.Add(new ParagraphBlock());
        if (template is null)
        {
            return cell;
        }

        CopyTableCellProperties(template.Properties, cell.Properties);
        return cell;
    }

    private static TableCellVerticalMerge ResolveVerticalMergeForInsert(TableBlock table, int insertIndex, int columnIndex, int columnSpan)
    {
        if (insertIndex < 0 || insertIndex >= table.Rows.Count)
        {
            return TableCellVerticalMerge.None;
        }

        if (!TryGetCellAtColumn(table.Rows[insertIndex], columnIndex, out var below, out _, out _))
        {
            return TableCellVerticalMerge.None;
        }

        if (below.ColumnSpan != columnSpan)
        {
            return TableCellVerticalMerge.None;
        }

        return below.VerticalMerge == TableCellVerticalMerge.Continue
            ? TableCellVerticalMerge.Continue
            : TableCellVerticalMerge.None;
    }

    private static void CopyTableRowProperties(TableRowProperties source, TableRowProperties target)
    {
        target.Height = source.Height;
        target.HeightRule = source.HeightRule;
        target.CantSplit = source.CantSplit;
        target.RepeatOnEachPage = source.RepeatOnEachPage;
        target.ShadingColor = source.ShadingColor;
        target.GridBefore = source.GridBefore;
        target.GridAfter = source.GridAfter;
    }

    private static void CopyTableCellProperties(TableCellProperties source, TableCellProperties target)
    {
        target.Padding = source.Padding;
        target.ShadingColor = source.ShadingColor;
        target.VerticalAlignment = source.VerticalAlignment;
        target.TextDirection = source.TextDirection;
        target.Borders.Top = source.Borders.Top?.Clone();
        target.Borders.Bottom = source.Borders.Bottom?.Clone();
        target.Borders.Left = source.Borders.Left?.Clone();
        target.Borders.Right = source.Borders.Right?.Clone();
    }

    private static int FindParagraphIndexForBlock(Document document, int blockIndex)
    {
        var paragraphIndex = 0;
        for (var i = 0; i < document.Blocks.Count && i < blockIndex; i++)
        {
            switch (document.Blocks[i])
            {
                case ParagraphBlock:
                    paragraphIndex++;
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            paragraphIndex += cell.Paragraphs.Count;
                        }
                    }

                    break;
            }
        }

        return paragraphIndex;
    }

    private void PublishInsertedCell(TableCell cell)
    {
        var start = FindParagraphIndex(_session.Document, FindFirstParagraph(cell.Blocks));
        PublishParagraphReplacement(start, 0, CountParagraphs(cell.Blocks));
    }

    private void PublishParagraphReplacement(int startParagraph, int oldParagraphs, int newParagraphs)
    {
        if (oldParagraphs == 0 && newParagraphs == 0)
        {
            return;
        }

        if (startParagraph < 0)
        {
            // 无法定位展平段落起点时不能给出错误映射，转为失效让锚点重新定位。
            InvalidatePositionMaps();
            return;
        }

        if (_session is IEditorPositionMapPublisher publisher)
        {
            publisher.PublishPositionMap(
                new TextPosition(startParagraph, 0),
                new TextPosition(startParagraph + Math.Max(0, oldParagraphs), 0),
                new TextPosition(startParagraph + Math.Max(0, newParagraphs), 0));
        }
    }

    private void InvalidatePositionMaps()
    {
        if (_session is IEditorPositionMapPublisher publisher)
        {
            publisher.InvalidatePositions();
        }
    }

    private static ParagraphBlock? FindFirstParagraph(TableRow row)
    {
        foreach (var cell in row.Cells)
        {
            if (FindFirstParagraph(cell.Blocks) is { } paragraph)
            {
                return paragraph;
            }
        }

        return null;
    }

    private static ParagraphBlock? FindFirstParagraph(IReadOnlyList<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    return paragraph;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        if (FindFirstParagraph(row) is { } nested)
                        {
                            return nested;
                        }
                    }

                    break;
            }
        }

        return null;
    }

    private static int FindParagraphIndex(Document document, ParagraphBlock? paragraph)
    {
        if (paragraph is null)
        {
            return -1;
        }

        var count = document.ParagraphCount;
        for (var index = 0; index < count; index++)
        {
            if (ReferenceEquals(document.GetParagraph(index), paragraph))
            {
                return index;
            }
        }

        return -1;
    }

    private static int CountParagraphs(TableBlock table, int rowStart, int rowEnd)
    {
        rowStart = Math.Max(0, rowStart);
        rowEnd = Math.Min(rowEnd, table.Rows.Count - 1);
        var count = 0;
        for (var rowIndex = rowStart; rowIndex <= rowEnd; rowIndex++)
        {
            count += CountParagraphs(table.Rows[rowIndex]);
        }

        return count;
    }

    private static int CountParagraphs(TableRow row)
    {
        var count = 0;
        foreach (var cell in row.Cells)
        {
            count += CountParagraphs(cell.Blocks);
        }

        return count;
    }

    private static int CountParagraphs(IReadOnlyList<Block> blocks)
    {
        var count = 0;
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock:
                    count++;
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        count += CountParagraphs(row);
                    }

                    break;
            }
        }

        return count;
    }

    private static bool DeleteRowMigratesContent(TableBlock table, int rowStart, int rowEnd)
    {
        var lastRemoved = Math.Min(rowEnd, table.Rows.Count - 1);
        if (lastRemoved < 0 || lastRemoved + 1 >= table.Rows.Count)
        {
            return false;
        }

        for (var rowIndex = Math.Max(0, rowStart); rowIndex <= lastRemoved; rowIndex++)
        {
            foreach (var cell in table.Rows[rowIndex].Cells)
            {
                if (cell.VerticalMerge == TableCellVerticalMerge.Restart)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool TryGetTableLayout(TableBlock table, out TableLayout layout)
    {
        layout = null!;
        var tableIndex = 0;
        foreach (var block in _session.Document.Blocks)
        {
            if (block is not TableBlock candidate)
            {
                continue;
            }

            if (ReferenceEquals(candidate, table))
            {
                if (_session.Layout.Tables.Count > tableIndex)
                {
                    layout = _session.Layout.Tables[tableIndex];
                    return true;
                }

                return false;
            }

            tableIndex++;
        }

        return false;
    }

    private readonly record struct TableContext(TableBlock Table, int BlockIndex, int RowIndex, int ColumnIndex);

    private readonly record struct CellPlacement(TableCell Cell, int Index, int Start, int Span);
}
