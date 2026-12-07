using System.Globalization;
using System.Text;
using ProEdit.Documents;
using ProEdit.Layout;

namespace ProEdit.Editing;

/// <summary>按节起始值与编号格式生成每页显示文本，供 PAGE 域和目录共用。</summary>
public static class PageNumberTextFormatter
{
    /// <summary>按节边界计算每页显示的页码文本。</summary>
    public static string[] BuildPageNumberTexts(
        IReadOnlyList<PageLayout> pages,
        IReadOnlyList<PageSectionSettings> pageSections)
    {
        if (pages.Count == 0)
        {
            return Array.Empty<string>();
        }

        var result = new string[pages.Count];
        var currentNumber = 1;
        var currentSectionIndex = -1;
        var currentFormat = PageNumberFormat.Decimal;

        for (var i = 0; i < pages.Count; i++)
        {
            var section = pageSections[Math.Clamp(i, 0, pageSections.Count - 1)];
            var isFirstPageOfSection = currentSectionIndex != section.SectionIndex;
            if (isFirstPageOfSection)
            {
                currentSectionIndex = section.SectionIndex;
                var numbering = section.PageNumbering;
                if (numbering?.Start.HasValue == true)
                {
                    currentNumber = Math.Max(1, numbering.Start.Value);
                }

                if (numbering?.Format.HasValue == true)
                {
                    currentFormat = numbering.Format.Value;
                }
            }

            result[i] = FormatPageNumber(currentNumber, currentFormat);
            currentNumber++;
        }

        return result;
    }

    /// <summary>把页码数值格式化为十进制、罗马或字母形式。</summary>
    public static string FormatPageNumber(int value, PageNumberFormat format)
    {
        if (value <= 0)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        return format switch
        {
            PageNumberFormat.UpperRoman => ToRoman(value, true),
            PageNumberFormat.LowerRoman => ToRoman(value, false),
            PageNumberFormat.UpperLetter => ToAlpha(value, true),
            PageNumberFormat.LowerLetter => ToAlpha(value, false),
            _ => value.ToString(CultureInfo.InvariantCulture)
        };
    }

    private static string ToAlpha(int value, bool upper)
    {
        if (value <= 0)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        var builder = new StringBuilder();
        var remaining = value - 1;
        while (remaining >= 0)
        {
            var rem = remaining % 26;
            var ch = (char)('A' + rem);
            builder.Insert(0, ch);
            remaining = remaining / 26 - 1;
        }

        var result = builder.ToString();
        return upper ? result : result.ToLowerInvariant();
    }

    private static string ToRoman(int value, bool upper)
    {
        if (value <= 0)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        var map = new (int Value, string Symbol)[]
        {
            (1000, "M"),
            (900, "CM"),
            (500, "D"),
            (400, "CD"),
            (100, "C"),
            (90, "XC"),
            (50, "L"),
            (40, "XL"),
            (10, "X"),
            (9, "IX"),
            (5, "V"),
            (4, "IV"),
            (1, "I")
        };

        var remaining = value;
        var builder = new StringBuilder();
        foreach (var (mapValue, mapSymbol) in map)
        {
            while (remaining >= mapValue)
            {
                builder.Append(mapSymbol);
                remaining -= mapValue;
            }
        }

        var result = builder.ToString();
        return upper ? result : result.ToLowerInvariant();
    }
}
