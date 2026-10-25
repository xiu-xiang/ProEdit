using System.Reactive;
using System.Reactive.Linq;
using ReactiveUI;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Controls;
using ProEdit.Editing;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ProEdit.Controls.Skia.Avalonia.Sample;

/// <summary>通过附加属性连接示例状态和编辑控件，保持窗口后台代码被动。</summary>
public sealed class SampleEditorBehavior : AvaloniaObject
{
    /// <summary>编辑控件对应的示例状态。</summary>
    public static readonly AttachedProperty<SampleEditorViewModel?> ModelProperty =
        AvaloniaProperty.RegisterAttached<SampleEditorBehavior, ProEditDocumentEditor, SampleEditorViewModel?>("Model");

    /// <summary>在窗口范围处理保存和打开，文本框中的复制粘贴仍由文本框负责。</summary>
    public static readonly AttachedProperty<SampleEditorViewModel?> WindowModelProperty =
        AvaloniaProperty.RegisterAttached<SampleEditorBehavior, Window, SampleEditorViewModel?>("WindowModel");

    static SampleEditorBehavior()
    {
        WindowModelProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            window.RemoveHandler(InputElement.KeyDownEvent, OnWindowKeyDown);
            window.AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        });
        // 编辑器 Document 绑定完成后再连接，避免覆盖初始示例文档。
        ModelProperty.Changed.AddClassHandler<ProEditDocumentEditor>((editor, _) =>
        {
            editor.AttachedToVisualTree -= OnAttached;
            editor.AttachedToVisualTree += OnAttached;
            editor.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            editor.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            if (editor.IsAttachedToVisualTree()) GetModel(editor)?.Connect(editor.DocumentHost);
        });
    }

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (sender is ProEditDocumentEditor editor) GetModel(editor)?.Connect(editor.DocumentHost);
    }

    private static void OnKeyDown(object? sender, KeyEventArgs args)
    {
        // 使编辑区的系统剪贴板快捷键与工具栏使用同一异步流程。
        if (sender is not ProEditDocumentEditor editor || GetModel(editor) is not { } model) return;
        if (editor.IsInputMethodComposing) return;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.Key == Key.Enter && args.KeyModifiers == primary)
        {
            args.Handled = true;
            ExecuteWithFocus(model.InsertCommand, "pageBreak", editor);
            return;
        }
        var shortcut = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((args.KeyModifiers & ~KeyModifiers.Shift) != shortcut) return;
        if ((args.KeyModifiers & KeyModifiers.Shift) != 0) return; // 核心处理 Shift+Z 重做。
        var action = args.Key switch { Key.C => "copy", Key.X => "cut", Key.V => "paste", _ => null };
        if (action is not null)
        {
            args.Handled = true;
            ExecuteWithFocus(model.ClipboardCommand, action, editor);
            return;
        }
        var command = args.Key switch
        {
            Key.B => EditorHomeCommandIds.Font.BoldToggle,
            Key.I => EditorHomeCommandIds.Font.ItalicToggle,
            Key.U => EditorHomeCommandIds.Font.UnderlineToggle,
            _ => null
        };
        if (command is null) return;
        args.Handled = true;
        ExecuteWithFocus(model.ExecuteCommand, command, editor);
    }

    private static void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Handled || sender is not Window window || GetWindowModel(window) is not { } model) return;
        if (window.FocusManager?.GetFocusedElement() is ProEditDocumentEditor editor && editor.IsInputMethodComposing) return;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if ((args.KeyModifiers & ~KeyModifiers.Shift) != primary) return;
        ReactiveCommand<Unit, Unit>? command = args.Key switch
        {
            Key.S => (args.KeyModifiers & KeyModifiers.Shift) != 0 ? model.SaveAsCommand : model.SaveCommand,
            Key.O when args.KeyModifiers == primary => model.ImportCommand,
            _ => null
        };
        if (command is null) return;
        args.Handled = true;
        ExecuteWithFocus(command, Unit.Default, window.FocusManager?.GetFocusedElement() as InputElement);
    }

    private static void ExecuteWithFocus<T>(ReactiveCommand<T, Unit> command, T parameter, InputElement? focused)
    {
        // 异步操作会短暂禁用功能区；完成后恢复原焦点，连续快捷键无需重新点击编辑区。
        command.Execute(parameter).Subscribe(_ => Dispatcher.UIThread.Post(() =>
        {
            if (focused is not null && focused.IsAttachedToVisualTree()) focused.Focus();
        }));
    }

    /// <summary>读取窗口文件命令状态。</summary>
    public static SampleEditorViewModel? GetWindowModel(Window window) => window.GetValue(WindowModelProperty);
    /// <summary>设置窗口文件命令状态。</summary>
    public static void SetWindowModel(Window window, SampleEditorViewModel? value) => window.SetValue(WindowModelProperty, value);

    /// <summary>读取编辑状态。</summary>
    public static SampleEditorViewModel? GetModel(ProEditDocumentEditor editor) => editor.GetValue(ModelProperty);
    /// <summary>设置编辑状态。</summary>
    public static void SetModel(ProEditDocumentEditor editor, SampleEditorViewModel? value) => editor.SetValue(ModelProperty, value);
}
