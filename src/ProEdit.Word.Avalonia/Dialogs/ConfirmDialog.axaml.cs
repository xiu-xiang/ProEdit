using Avalonia.Controls;

namespace ProEdit.Word.Avalonia;

/// <summary>确认对话框：视图仅负责组合，所有输入经 <see cref="ConfirmDialogViewModel"/> 命令处理。</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public ConfirmDialogViewModel? ViewModel
    {
        get => DataContext as ConfirmDialogViewModel;
        set => DataContext = value;
    }
}
