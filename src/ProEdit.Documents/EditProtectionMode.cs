namespace ProEdit.Documents;

/// <summary>文档保护模式，对应 OOXML w:documentProtection@w:edit。</summary>
public enum EditProtectionMode
{
    /// <summary>未启用保护。</summary>
    None,
    /// <summary>只读（readOnly）。</summary>
    ReadOnly,
    /// <summary>仅允许批注（comments）。</summary>
    Comments,
    /// <summary>仅允许填写窗体/内容控件（forms）。</summary>
    Forms,
    /// <summary>允许编辑但强制记录修订（trackedChanges）。</summary>
    TrackedChanges
}

/// <summary>保护模式与 OOXML 字符串值之间的转换。</summary>
public static class EditProtectionModeMapper
{
    /// <summary>解析 OOXML w:edit 值；未知值视为未保护。</summary>
    public static EditProtectionMode Parse(string? editMode)
    {
        if (string.Equals(editMode, "readOnly", StringComparison.OrdinalIgnoreCase))
        {
            return EditProtectionMode.ReadOnly;
        }

        if (string.Equals(editMode, "comments", StringComparison.OrdinalIgnoreCase))
        {
            return EditProtectionMode.Comments;
        }

        if (string.Equals(editMode, "forms", StringComparison.OrdinalIgnoreCase))
        {
            return EditProtectionMode.Forms;
        }

        if (string.Equals(editMode, "trackedChanges", StringComparison.OrdinalIgnoreCase))
        {
            return EditProtectionMode.TrackedChanges;
        }

        return EditProtectionMode.None;
    }

    /// <summary>转换为 OOXML w:edit 值；None 返回空。</summary>
    public static string? ToOpenXmlValue(EditProtectionMode mode) => mode switch
    {
        EditProtectionMode.ReadOnly => "readOnly",
        EditProtectionMode.Comments => "comments",
        EditProtectionMode.Forms => "forms",
        EditProtectionMode.TrackedChanges => "trackedChanges",
        _ => null
    };
}
