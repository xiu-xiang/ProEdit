using Avalonia.Controls;

namespace ProEdit.Word.Avalonia;

/// <summary>设置文档密码对话框：视图仅负责组合，校验与关闭由视图模型命令驱动。</summary>
public partial class DocumentPasswordDialog : Window
{
    public DocumentPasswordDialog()
    {
        InitializeComponent();
    }

    public DocumentPasswordDialogViewModel? ViewModel
    {
        get => DataContext as DocumentPasswordDialogViewModel;
        set => DataContext = value;
    }
}
