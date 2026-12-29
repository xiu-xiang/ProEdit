using Avalonia.Controls;

namespace ProEdit.Word.Avalonia;

/// <summary>密码输入对话框：视图仅负责组合，输入校验与关闭由视图模型命令驱动。</summary>
public partial class PasswordPromptDialog : Window
{
    public PasswordPromptDialog()
    {
        InitializeComponent();
    }

    public PasswordPromptDialogViewModel? ViewModel
    {
        get => DataContext as PasswordPromptDialogViewModel;
        set => DataContext = value;
    }
}
