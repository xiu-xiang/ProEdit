using System.Globalization;

namespace ProEdit.Editing;

/// <summary>域求值的外部依赖：时钟与文档语言区域，便于测试与宿主替换。</summary>
public sealed record FieldEvaluationOptions
{
    /// <summary>未指定时使用本机当前时间。</summary>
    public DateTimeOffset? Now { get; init; }

    /// <summary>未指定时使用文档默认语言，再回退到当前区域。</summary>
    public CultureInfo? Culture { get; init; }
}

public enum FieldUpdateDiagnosticKind
{
    /// <summary>域不在通用求值范围内，缓存结果保持不变。</summary>
    UnsupportedField,
    /// <summary>域被锁定，缓存结果保持不变。</summary>
    LockedField,
    /// <summary>引用类域的目标不存在。</summary>
    MissingReference,
    /// <summary>已知域无法生成结果。</summary>
    EvaluationFailed
}

/// <summary>一次域求值中未被更新或需要关注的位置。</summary>
public readonly record struct FieldUpdateDiagnostic(
    FieldUpdateDiagnosticKind Kind,
    string Instruction,
    int ParagraphIndex,
    int Offset,
    string Message);

/// <summary>域求值结果：成功更新的域数量与诊断集合。</summary>
public sealed class FieldUpdateResult
{
    public static FieldUpdateResult Empty { get; } = new(0, Array.Empty<FieldUpdateDiagnostic>());

    public FieldUpdateResult(int updatedCount, IReadOnlyList<FieldUpdateDiagnostic> diagnostics)
    {
        UpdatedCount = updatedCount;
        Diagnostics = diagnostics ?? Array.Empty<FieldUpdateDiagnostic>();
    }

    public int UpdatedCount { get; }

    public bool Updated => UpdatedCount > 0;

    public IReadOnlyList<FieldUpdateDiagnostic> Diagnostics { get; }
}
