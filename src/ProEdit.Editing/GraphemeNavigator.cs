using System.Globalization;

namespace ProEdit.Editing;

/// <summary>
/// 文本位置的字素边界计算。模型仍使用 UTF-16 偏移，
/// 仅在移动与删除边界处保证不落入代理对、组合附加符或 ZWJ 序列内部。
/// </summary>
public static class GraphemeNavigator
{
    /// <summary>返回从 <paramref name="offset"/> 向左一个文本元素后的偏移。</summary>
    public static int PreviousBoundary(ReadOnlySpan<char> text, int offset)
    {
        var index = Math.Clamp(offset, 0, text.Length);
        if (index == 0)
        {
            return 0;
        }

        index--;
        while (index > 0 && IsContinuation(text, index))
        {
            index--;
        }

        return index;
    }

    /// <summary>返回从 <paramref name="offset"/> 向右一个文本元素后的偏移。</summary>
    public static int NextBoundary(ReadOnlySpan<char> text, int offset)
    {
        var index = Math.Clamp(offset, 0, text.Length);
        if (index >= text.Length)
        {
            return text.Length;
        }

        index++;
        while (index < text.Length && IsContinuation(text, index))
        {
            index++;
        }

        return index;
    }

    private static bool IsContinuation(ReadOnlySpan<char> text, int index)
    {
        var ch = text[index];
        if (char.IsLowSurrogate(ch))
        {
            // 代理对的后半个必须与前半一起处理。
            return true;
        }

        if (ch == '\u200D')
        {
            // 零宽连接符属于 emoji ZWJ 序列。
            return true;
        }

        if (index > 0 && text[index - 1] == '\u200D')
        {
            return true;
        }

        var category = CharUnicodeInfo.GetUnicodeCategory(ch);
        return category is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark;
    }
}
