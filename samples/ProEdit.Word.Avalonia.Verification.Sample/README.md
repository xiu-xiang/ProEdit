# ProEdit Word Avalonia 验证示例

本示例提供 Avalonia 桌面窗口和 Headless 测试，两者均使用正式 Word 编辑器组件。Headless 测试覆盖：

- `DocumentView` 输入、撤销与重做
- DOCX 原子保存后重新打开文本保留
- 外部改写后过期版本写入被拒绝
- `WordEditorControl` 在宿主窗口中的装配与输入

示例引用正式组件 `ProEdit.Word.Avalonia` 与 `ProEdit.Word.Editor`，不引用 `ProEdit.Word.App`，可作为宿主接入的最小参考。

## 桌面验证

从仓库根目录启动：

```powershell
dotnet run --project samples/ProEdit.Word.Avalonia.Verification.Sample -c Release
```

也可以在启动时指定验证文档：

```powershell
dotnet run --project samples/ProEdit.Word.Avalonia.Verification.Sample -c Release -- "ProEdit功能验证文档.docx"
```

可通过“文档”菜单打开文件、编辑文字和表格、验证撤销重做，以及另存为副本后重新打开检查内容与版式。

## Headless 测试

```powershell
dotnet test samples/ProEdit.Word.Avalonia.Verification.Sample/ProEdit.Word.Avalonia.Verification.Sample.csproj -c Release -m:1
```

如果 VSTest 无法连接示例的测试进程，可直接通过 xUnit 运行同一组用例：

```powershell
dotnet build samples/ProEdit.Word.Avalonia.Verification.Sample -c Release -m:1
dotnet samples/ProEdit.Word.Avalonia.Verification.Sample/bin/Release/net10.0/ProEdit.Word.Avalonia.Verification.Sample.dll -automated
```

## 说明

- Headless 验证不代表真机 IME、剪贴板、打印或屏幕阅读器已验证。
- 测试输出目录中的 `ProEdit.Word.Avalonia.dll` 若为 0 字节（例如先前的构建被中断），请使用 `dotnet build -t:Rebuild` 重新生成后再运行。
