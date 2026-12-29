namespace ProEdit.Word.Editor.Comparison;

internal enum ComparisonDiffOperationKind
{
    Equal,
    Delete,
    Insert
}

internal readonly record struct ComparisonDiffOperation(
    ComparisonDiffOperationKind Kind,
    int SourceIndex,
    int TargetIndex);

/// <summary>基于最长公共子序列的序列差异计算，带规模上限与粗粒度降级。</summary>
internal static class ComparisonSequenceDiff
{
    private const long MaxMatrixCells = 4_000_000;

    public static List<ComparisonDiffOperation> Diff<T>(
        IReadOnlyList<T> source,
        IReadOnlyList<T> target,
        Func<T, T, bool> equivalent)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(equivalent);

        var operations = new List<ComparisonDiffOperation>(source.Count + target.Count);
        var prefix = 0;
        var maxPrefix = Math.Min(source.Count, target.Count);
        while (prefix < maxPrefix && equivalent(source[prefix], target[prefix]))
        {
            operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Equal, prefix, prefix));
            prefix++;
        }

        var sourceEnd = source.Count;
        var targetEnd = target.Count;
        while (sourceEnd > prefix
               && targetEnd > prefix
               && equivalent(source[sourceEnd - 1], target[targetEnd - 1]))
        {
            sourceEnd--;
            targetEnd--;
        }

        var sourceLength = sourceEnd - prefix;
        var targetLength = targetEnd - prefix;
        if (sourceLength == 0)
        {
            for (var j = 0; j < targetLength; j++)
            {
                operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Insert, -1, prefix + j));
            }
        }
        else if (targetLength == 0)
        {
            for (var i = 0; i < sourceLength; i++)
            {
                operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Delete, prefix + i, -1));
            }
        }
        else if ((long)sourceLength * targetLength > MaxMatrixCells)
        {
            // 差异区域过大时退化为整段替换，避免构建超大 DP 矩阵。
            for (var i = 0; i < sourceLength; i++)
            {
                operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Delete, prefix + i, -1));
            }

            for (var j = 0; j < targetLength; j++)
            {
                operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Insert, -1, prefix + j));
            }
        }
        else
        {
            var lcs = BuildLcsTable(source, target, prefix, sourceLength, targetLength, equivalent);
            var i = 0;
            var j = 0;
            while (i < sourceLength && j < targetLength)
            {
                if (equivalent(source[prefix + i], target[prefix + j]))
                {
                    operations.Add(new ComparisonDiffOperation(
                        ComparisonDiffOperationKind.Equal,
                        prefix + i,
                        prefix + j));
                    i++;
                    j++;
                }
                else if (lcs[i + 1, j] >= lcs[i, j + 1])
                {
                    operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Delete, prefix + i, -1));
                    i++;
                }
                else
                {
                    operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Insert, -1, prefix + j));
                    j++;
                }
            }

            while (i < sourceLength)
            {
                operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Delete, prefix + i, -1));
                i++;
            }

            while (j < targetLength)
            {
                operations.Add(new ComparisonDiffOperation(ComparisonDiffOperationKind.Insert, -1, prefix + j));
                j++;
            }
        }

        var suffixSource = sourceEnd;
        var suffixTarget = targetEnd;
        while (suffixSource < source.Count && suffixTarget < target.Count)
        {
            operations.Add(new ComparisonDiffOperation(
                ComparisonDiffOperationKind.Equal,
                suffixSource,
                suffixTarget));
            suffixSource++;
            suffixTarget++;
        }

        return operations;
    }

    private static int[,] BuildLcsTable<T>(
        IReadOnlyList<T> source,
        IReadOnlyList<T> target,
        int prefix,
        int sourceLength,
        int targetLength,
        Func<T, T, bool> equivalent)
    {
        var lcs = new int[sourceLength + 1, targetLength + 1];
        for (var i = sourceLength - 1; i >= 0; i--)
        {
            for (var j = targetLength - 1; j >= 0; j--)
            {
                if (equivalent(source[prefix + i], target[prefix + j]))
                {
                    lcs[i, j] = lcs[i + 1, j + 1] + 1;
                }
                else
                {
                    var skipSource = lcs[i + 1, j];
                    var skipTarget = lcs[i, j + 1];
                    lcs[i, j] = skipSource >= skipTarget ? skipSource : skipTarget;
                }
            }
        }

        return lcs;
    }
}
