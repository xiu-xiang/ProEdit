using Avalonia.Controls;

namespace ProEdit.Word.Avalonia;

/// <summary>限制编辑对话框：视图仅负责组合，全部输入经视图模型命令处理。</summary>
public partial class RestrictEditingDialog : Window
{
    public RestrictEditingDialog()
    {
        InitializeComponent();
    }

    public RestrictEditingDialogViewModel? ViewModel
    {
        get => DataContext as RestrictEditingDialogViewModel;
        set => DataContext = value;
    }
}
