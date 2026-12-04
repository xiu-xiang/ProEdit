# F08 任务清单

规格：[spec.md](./spec.md)　状态：已批准并完成（2026-11-25）

## 实施顺序

| ID | 任务 | 涉及文件 | 完成判定 |
|---|---|---|---|
| T1 | 服务注入文档状态并暴露 `CurrentRevision` | `src/ProEdit.Word.Editor/Editing/EditorFindReplaceService.cs` | 构造参数与属性编译通过，现有调用不受影响 |
| T2 | 实现快照收集 + 逆序 ReplaceAll | 同上 | 新 `ReplaceAll(query, expectedRevision)` 按契约工作 |
| T3 | 增加查找/单次替换的 Revision 重载 | 同上 | 过期版本不移动选区、不写文档 |
| T4 | 注册表传入 `undoRedoService` | `src/ProEdit.Word.Editor/Editing/EditorHomeServiceRegistry.cs` | 正式入口使用带版本守卫的服务实例 |
| T5 | 新增 `FindReplaceTransactionTests`（14 项） | `tests/ProEdit.Word.Editor.Tests/FindReplaceTransactionTests.cs` | 全部通过，覆盖 spec §4.6 |
| T6 | 新增 `FindReplaceDialogViewModel` | `src/ProEdit.Word.Avalonia/Dialogs/FindReplaceDialogViewModel.cs` | ReactiveUI 命令可单测，无 Avalonia 类型 |
| T7 | 对话框改编译绑定、删除 code-behind 事件 | `src/ProEdit.Word.Avalonia/Dialogs/FindReplaceDialog.axaml(.cs)` | 无 `Click=`、无事件、无 `SetMode` |
| T8 | 宿主改为注入 ViewModel + 命令转发 + 焦点保持 | `src/ProEdit.Word.Avalonia/MainWindow/WordEditorControl.axaml.cs` | 对话框仍走 `edit.find/replace/replace.all` |
| T9 | 正式入口示例测试 | `samples/ProEdit.Word.Avalonia.Verification.Sample/WordFindReplaceTests.cs` | 命令路由 + 一次撤销 + 焦点断言通过 |
| T10 | 全量回归 | 见 spec §6 | 5 条命令全部成功，记录计数 |
| T11 | 更新基线第 19 节 | `docs/word-implementation/baselines/2026-11-24-win-x64.md` | 含修改文件、命令、结果、限制、平台范围 |

## 验收执行记录（实施后填写）

- [x] T1–T4 源码改动
- [x] T5 单元测试 14/14
- [x] T6–T8 面板改造
- [x] T9 示例测试 3/3
- [x] T10 回归命令全部通过
- [x] T11 基线更新
- [x] 未创建 Git 提交（无用户授权）

## 已知限制（需在基线中记录）

- 正则表达式不支持，元字符按字面匹配。
- 不跨段落、单元格、页眉拼接匹配。
- 替换文本含 `\r`/`\n` 时行为为拒绝（返回 0）。
- 滚动到匹配的视觉验证依赖宿主既有选区可见逻辑；自动化仅断言选区与焦点，视觉滚动列为手测项。
- 本轮仅在 Windows 实跑，macOS/Linux 待验收。
