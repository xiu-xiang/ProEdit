using Avalonia.Controls;

namespace ProEdit.Word.Avalonia;

/// <summary>
/// 查找替换对话框：视图只负责展示与初始焦点，所有操作由
/// <see cref="FindReplaceDialogViewModel"/> 的命令经正式编辑命令入口执行。
/// </summary>
public partial class FindReplaceDialog : Window
{
    public FindReplaceDialog()
    {
        InitializeComponent();
    }

    public FindReplaceDialogViewModel? ViewModel
    {
        get => DataContext as FindReplaceDialogViewModel;
        set => DataContext = value;
    }

    /// <summary>把输入焦点放到查找框，避免打开后焦点落到窗口容器。</summary>
    public void FocusFindBox()
    {
        this.FindControl<TextBox>("FindTextBox")?.Focus();
    }
}
