using Avalonia.Controls;

namespace ProEdit.Word.Avalonia;

/// <summary>数字签名对话框：视图仅负责组合，状态展示与按钮命令由视图模型提供。</summary>
public partial class DigitalSignatureDialog : Window
{
    public DigitalSignatureDialog()
    {
        InitializeComponent();
    }

    public DigitalSignatureDialogViewModel? ViewModel
    {
        get => DataContext as DigitalSignatureDialogViewModel;
        set => DataContext = value;
    }
}
