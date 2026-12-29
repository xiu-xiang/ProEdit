using Avalonia.Controls;

namespace ProEdit.Word.Avalonia;

/// <summary>合并冲突选择对话框：视图仅负责组合，全部输入经视图模型命令处理。</summary>
public partial class DocumentMergeConflictDialog : Window
{
    public DocumentMergeConflictDialog()
    {
        InitializeComponent();
    }
}
