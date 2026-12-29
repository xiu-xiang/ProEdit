using ProEdit.Documents;

namespace ProEdit.Word.Editor.Comparison;

internal sealed partial class DocumentComparisonSession
{
    internal static bool AreBlocksEquivalent(Block left, Block right)
    {
        return (left, right) switch
        {
            (ParagraphBlock leftParagraph, ParagraphBlock rightParagraph) => AreParagraphsEquivalent(leftParagraph, rightParagraph),
            (TableBlock leftTable, TableBlock rightTable) => AreTablesEquivalent(leftTable, rightTable),
            (PageBreakBlock, PageBreakBlock) => true,
            (ColumnBreakBlock, ColumnBreakBlock) => true,
            _ => false
        };
    }

    internal static bool AreParagraphsEquivalent(ParagraphBlock left, ParagraphBlock right)
    {
        if (left.FloatingObjects.Count > 0 || right.FloatingObjects.Count > 0)
        {
            return false;
        }

        if (!AreParagraphFormattingEquivalent(left, right))
        {
            return false;
        }

        if (!TryBuildAtoms(left, out var leftAtoms) || !TryBuildAtoms(right, out var rightAtoms))
        {
            return false;
        }

        if (leftAtoms.Count != rightAtoms.Count)
        {
            return false;
        }

        for (var i = 0; i < leftAtoms.Count; i++)
        {
            if (!AreAtomsEquivalentIncludingFormatting(leftAtoms[i], rightAtoms[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool AreParagraphFormattingEquivalent(ParagraphBlock left, ParagraphBlock right)
    {
        if (!string.Equals(left.StyleId, right.StyleId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!AreListInfosEquivalent(left.ListInfo, right.ListInfo))
        {
            return false;
        }

        return AreParagraphPropertiesEquivalent(left.Properties, right.Properties);
    }

    internal static bool AreListInfosEquivalent(ListInfo? left, ListInfo? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return left.Kind == right.Kind
               && left.Level == right.Level
               && left.ListId == right.ListId
               && left.NumberFormat == right.NumberFormat
               && string.Equals(left.LevelText, right.LevelText, StringComparison.Ordinal)
               && string.Equals(left.BulletSymbol, right.BulletSymbol, StringComparison.Ordinal)
               && left.StartAt == right.StartAt
               && left.LeftIndent.Equals(right.LeftIndent)
               && left.HangingIndent.Equals(right.HangingIndent)
               && left.TabStop.Equals(right.TabStop);
    }

    internal static bool AreParagraphPropertiesEquivalent(ParagraphProperties left, ParagraphProperties right)
    {
        if (left.Alignment != right.Alignment
            || !left.SpacingBefore.Equals(right.SpacingBefore)
            || !left.SpacingAfter.Equals(right.SpacingAfter)
            || left.SpacingBeforeLines != right.SpacingBeforeLines
            || left.SpacingAfterLines != right.SpacingAfterLines
            || left.AutoSpacingBefore != right.AutoSpacingBefore
            || left.AutoSpacingAfter != right.AutoSpacingAfter
            || left.LineSpacing != right.LineSpacing
            || left.LineSpacingRule != right.LineSpacingRule
            || !left.IndentLeft.Equals(right.IndentLeft)
            || !left.IndentRight.Equals(right.IndentRight)
            || !left.FirstLineIndent.Equals(right.FirstLineIndent)
            || left.KeepWithNext != right.KeepWithNext
            || left.KeepLinesTogether != right.KeepLinesTogether
            || left.WidowControl != right.WidowControl
            || left.PageBreakBefore != right.PageBreakBefore
            || left.ContextualSpacing != right.ContextualSpacing
            || left.Bidi != right.Bidi
            || left.TextDirection != right.TextDirection
            || !left.ShadingColor.Equals(right.ShadingColor)
            || left.SuppressLineNumbers != right.SuppressLineNumbers)
        {
            return false;
        }

        if (!AreEastAsianLayoutsEquivalent(left.EastAsianLayout, right.EastAsianLayout)
            || !AreDropCapsEquivalent(left.DropCap, right.DropCap)
            || !AreParagraphFramesEquivalent(left.Frame, right.Frame)
            || !AreBordersEquivalent(left.Borders.Top, right.Borders.Top)
            || !AreBordersEquivalent(left.Borders.Bottom, right.Borders.Bottom)
            || !AreBordersEquivalent(left.Borders.Left, right.Borders.Left)
            || !AreBordersEquivalent(left.Borders.Right, right.Borders.Right))
        {
            return false;
        }

        if (left.TabStops.Count != right.TabStops.Count)
        {
            return false;
        }

        for (var i = 0; i < left.TabStops.Count; i++)
        {
            var leftTab = left.TabStops[i];
            var rightTab = right.TabStops[i];
            if (!leftTab.Position.Equals(rightTab.Position)
                || leftTab.Alignment != rightTab.Alignment
                || leftTab.Leader != rightTab.Leader)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool AreEastAsianLayoutsEquivalent(EastAsianLayoutProperties? left, EastAsianLayoutProperties? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Id == right.Id
               && left.Combine == right.Combine
               && string.Equals(left.CombineBrackets, right.CombineBrackets, StringComparison.Ordinal)
               && left.Vertical == right.Vertical
               && left.VerticalCompress == right.VerticalCompress;
    }

    internal static bool AreDropCapsEquivalent(DropCapSettings? left, DropCapSettings? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Kind == right.Kind
               && left.Lines == right.Lines
               && left.Distance.Equals(right.Distance);
    }

    internal static bool AreParagraphFramesEquivalent(ParagraphFrameProperties? left, ParagraphFrameProperties? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Width.Equals(right.Width)
               && left.Height.Equals(right.Height)
               && left.X.Equals(right.X)
               && left.Y.Equals(right.Y)
               && left.HorizontalSpace.Equals(right.HorizontalSpace)
               && left.VerticalSpace.Equals(right.VerticalSpace)
               && left.HorizontalReference == right.HorizontalReference
               && left.VerticalReference == right.VerticalReference
               && left.HorizontalAlignment == right.HorizontalAlignment
               && left.VerticalAlignment == right.VerticalAlignment
               && left.WrapStyle == right.WrapStyle
               && left.WrapSide == right.WrapSide
               && left.AnchorLock == right.AnchorLock;
    }

    internal static bool AreBordersEquivalent(BorderLine? left, BorderLine? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Style == right.Style
               && left.Thickness.Equals(right.Thickness)
               && left.Color.Equals(right.Color)
               && left.Spacing.Equals(right.Spacing)
               && left.LineCap == right.LineCap
               && left.LineJoin == right.LineJoin
               && left.MiterLimit.Equals(right.MiterLimit)
               && AreDashArraysEquivalent(left.DashArray, right.DashArray)
               && left.DashPhase.Equals(right.DashPhase)
               && left.Compound == right.Compound
               && left.CompoundSpacing.Equals(right.CompoundSpacing)
               && left.HeadArrow.Type == right.HeadArrow.Type
               && left.HeadArrow.Width == right.HeadArrow.Width
               && left.HeadArrow.Length == right.HeadArrow.Length
               && left.TailArrow.Type == right.TailArrow.Type
               && left.TailArrow.Width == right.TailArrow.Width
               && left.TailArrow.Length == right.TailArrow.Length;
    }

    internal static bool AreDashArraysEquivalent(float[]? left, float[]? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (!left[i].Equals(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool AreTablesEquivalent(TableBlock left, TableBlock right)
    {
        if (!string.Equals(left.StyleId, right.StyleId, StringComparison.OrdinalIgnoreCase)
            || !AreTablePropertiesEquivalent(left.Properties, right.Properties)
            || left.Rows.Count != right.Rows.Count)
        {
            return false;
        }

        for (var rowIndex = 0; rowIndex < left.Rows.Count; rowIndex++)
        {
            var leftRow = left.Rows[rowIndex];
            var rightRow = right.Rows[rowIndex];
            if (!AreRowPropertiesEquivalent(leftRow.Properties, rightRow.Properties)
                || leftRow.Cells.Count != rightRow.Cells.Count)
            {
                return false;
            }

            for (var cellIndex = 0; cellIndex < leftRow.Cells.Count; cellIndex++)
            {
                var leftCell = leftRow.Cells[cellIndex];
                var rightCell = rightRow.Cells[cellIndex];
                if (leftCell.ColumnSpan != rightCell.ColumnSpan
                    || leftCell.VerticalMerge != rightCell.VerticalMerge
                    || !AreCellPropertiesEquivalent(leftCell.Properties, rightCell.Properties)
                    || leftCell.Blocks.Count != rightCell.Blocks.Count)
                {
                    return false;
                }

                for (var blockIndex = 0; blockIndex < leftCell.Blocks.Count; blockIndex++)
                {
                    if (!AreBlocksEquivalent(leftCell.Blocks[blockIndex], rightCell.Blocks[blockIndex]))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    internal static bool AreTablePropertiesEquivalent(TableProperties left, TableProperties right)
    {
        if (left.ColumnWidths.Count != right.ColumnWidths.Count)
        {
            return false;
        }

        for (var i = 0; i < left.ColumnWidths.Count; i++)
        {
            if (!left.ColumnWidths[i].Equals(right.ColumnWidths[i]))
            {
                return false;
            }
        }

        if (!left.Width.Equals(right.Width)
            || left.WidthUnit != right.WidthUnit
            || !left.Indent.Equals(right.Indent)
            || left.IndentUnit != right.IndentUnit
            || left.Alignment != right.Alignment
            || left.LayoutMode != right.LayoutMode
            || !left.CellSpacing.Equals(right.CellSpacing)
            || left.CellSpacingUnit != right.CellSpacingUnit
            || !left.CellPadding.Equals(right.CellPadding)
            || !left.ShadingColor.Equals(right.ShadingColor)
            || !AreBordersEquivalent(left.Borders.Top, right.Borders.Top)
            || !AreBordersEquivalent(left.Borders.Bottom, right.Borders.Bottom)
            || !AreBordersEquivalent(left.Borders.Left, right.Borders.Left)
            || !AreBordersEquivalent(left.Borders.Right, right.Borders.Right)
            || !AreBordersEquivalent(left.Borders.InsideHorizontal, right.Borders.InsideHorizontal)
            || !AreBordersEquivalent(left.Borders.InsideVertical, right.Borders.InsideVertical))
        {
            return false;
        }

        if (left.Look is null || right.Look is null)
        {
            if (left.Look is not null || right.Look is not null)
            {
                return false;
            }
        }
        else if (left.Look.FirstRow != right.Look.FirstRow
                 || left.Look.LastRow != right.Look.LastRow
                 || left.Look.FirstColumn != right.Look.FirstColumn
                 || left.Look.LastColumn != right.Look.LastColumn
                 || left.Look.BandedRows != right.Look.BandedRows
                 || left.Look.BandedColumns != right.Look.BandedColumns)
        {
            return false;
        }

        return (left.FloatingAnchor is null) == (right.FloatingAnchor is null);
    }

    internal static bool AreRowPropertiesEquivalent(TableRowProperties left, TableRowProperties right)
    {
        return left.Height.Equals(right.Height)
               && left.HeightRule == right.HeightRule
               && left.CantSplit == right.CantSplit
               && left.RepeatOnEachPage == right.RepeatOnEachPage
               && left.ShadingColor.Equals(right.ShadingColor)
               && left.GridBefore == right.GridBefore
               && left.GridAfter == right.GridAfter;
    }

    internal static bool AreCellPropertiesEquivalent(TableCellProperties left, TableCellProperties right)
    {
        return left.Padding.Equals(right.Padding)
               && left.ShadingColor.Equals(right.ShadingColor)
               && left.VerticalAlignment == right.VerticalAlignment
               && left.TextDirection == right.TextDirection
               && left.PreferredWidth.Equals(right.PreferredWidth)
               && left.PreferredWidthUnit == right.PreferredWidthUnit
               && AreBordersEquivalent(left.Borders.Top, right.Borders.Top)
               && AreBordersEquivalent(left.Borders.Bottom, right.Borders.Bottom)
               && AreBordersEquivalent(left.Borders.Left, right.Borders.Left)
               && AreBordersEquivalent(left.Borders.Right, right.Borders.Right);
    }

    internal static bool AreSectionPropertiesEquivalent(SectionProperties left, SectionProperties right)
    {
        if (!left.PageWidth.Equals(right.PageWidth)
            || !left.PageHeight.Equals(right.PageHeight)
            || left.Orientation != right.Orientation
            || !left.MarginLeft.Equals(right.MarginLeft)
            || !left.MarginTop.Equals(right.MarginTop)
            || !left.MarginRight.Equals(right.MarginRight)
            || !left.MarginBottom.Equals(right.MarginBottom)
            || !left.HeaderOffset.Equals(right.HeaderOffset)
            || !left.FooterOffset.Equals(right.FooterOffset)
            || !left.Gutter.Equals(right.Gutter)
            || left.DifferentFirstPageHeaderFooter != right.DifferentFirstPageHeaderFooter
            || left.ColumnCount != right.ColumnCount
            || !left.ColumnGap.Equals(right.ColumnGap)
            || left.ColumnEqualWidth != right.ColumnEqualWidth
            || left.ColumnSeparator != right.ColumnSeparator
            || left.ColumnWidths.Count != right.ColumnWidths.Count
            || left.ColumnGaps.Count != right.ColumnGaps.Count
            || !left.PageBackgroundColor.Equals(right.PageBackgroundColor))
        {
            return false;
        }

        for (var i = 0; i < left.ColumnWidths.Count; i++)
        {
            if (!left.ColumnWidths[i].Equals(right.ColumnWidths[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < left.ColumnGaps.Count; i++)
        {
            if (!left.ColumnGaps[i].Equals(right.ColumnGaps[i]))
            {
                return false;
            }
        }

        return AreDocGridsEquivalent(left.DocGrid, right.DocGrid)
               && ArePageBordersEquivalent(left.PageBorders, right.PageBorders)
               && AreLineNumberingsEquivalent(left.LineNumbering, right.LineNumbering)
               && ArePageNumberingsEquivalent(left.PageNumbering, right.PageNumbering)
               && AreFootnoteSettingsEquivalent(left.Footnotes, right.Footnotes)
               && AreEndnoteSettingsEquivalent(left.Endnotes, right.Endnotes);
    }

    internal static bool AreDocGridsEquivalent(DocGridSettings? left, DocGridSettings? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Type == right.Type
               && left.LinePitch.Equals(right.LinePitch)
               && left.CharacterSpace.Equals(right.CharacterSpace);
    }

    internal static bool ArePageBordersEquivalent(PageBorders? left, PageBorders? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.OffsetFrom == right.OffsetFrom
               && left.Display == right.Display
               && left.ZOrder == right.ZOrder
               && AreBordersEquivalent(left.Top, right.Top)
               && AreBordersEquivalent(left.Bottom, right.Bottom)
               && AreBordersEquivalent(left.Left, right.Left)
               && AreBordersEquivalent(left.Right, right.Right);
    }

    internal static bool AreLineNumberingsEquivalent(LineNumberingSettings? left, LineNumberingSettings? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Start == right.Start
               && left.CountBy == right.CountBy
               && left.Distance.Equals(right.Distance)
               && left.Restart == right.Restart;
    }

    internal static bool ArePageNumberingsEquivalent(PageNumberingSettings? left, PageNumberingSettings? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Start == right.Start && left.Format == right.Format;
    }

    internal static bool AreFootnoteSettingsEquivalent(FootnoteSettings? left, FootnoteSettings? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Start == right.Start
               && left.Format == right.Format
               && left.Restart == right.Restart
               && left.Position == right.Position;
    }

    internal static bool AreEndnoteSettingsEquivalent(EndnoteSettings? left, EndnoteSettings? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.Start == right.Start
               && left.Format == right.Format
               && left.Restart == right.Restart
               && left.Position == right.Position;
    }

    internal static bool AreTextStylesEquivalent(
        TextStyleProperties? left,
        string? leftStyleId,
        TextStyleProperties? right,
        string? rightStyleId)
    {
        if (!string.Equals(leftStyleId, rightStyleId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (left is null)
        {
            return right is null || !right.HasValues;
        }

        if (right is null)
        {
            return !left.HasValues;
        }

        return left.IsEquivalentTo(right);
    }

    internal static bool AreImagesEquivalent(ImageInline left, ImageInline right)
    {
        if (!string.Equals(left.ContentType, right.ContentType, StringComparison.OrdinalIgnoreCase)
            || !left.Width.Equals(right.Width)
            || !left.Height.Equals(right.Height)
            || !left.Rotation.Equals(right.Rotation)
            || !Equals(left.Crop, right.Crop)
            || left.Data.Length != right.Data.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Data.Length; i++)
        {
            if (left.Data[i] != right.Data[i])
            {
                return false;
            }
        }

        return true;
    }
}
