using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace ProEdit.Word.Avalonia;

/// <summary>宿主可挂载的文档菜单，菜单项由活动编辑器提供。</summary>
public sealed partial class WordDocumentMenu : Menu
{
    public WordDocumentMenu()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
