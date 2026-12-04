# F08 查找与替换 —— 正式入口实施规格

状态：已批准并完成（2026-11-25）
范围依据：[02-基础编辑与界面.md](../../02-基础编辑与界面.md#L45-L53)、[AGENTS.md](../../../../AGENTS.md)
本轮性质：对既有 F08 代码做契约补齐、正式入口测试与修正；不新增 DOCX/排版能力。

## 1. 现状结论（已核实）

| 位置 | 现状 | 与契约差距 |
|---|---|---|
| [EditorFindReplaceService.cs](../../../../src/ProEdit.Word.Editor/Editing/EditorFindReplaceService.cs#L52-L73) | `ReplaceAll` 正向边找边替换，替换后按 `Replacement.Length` 推进起点 | 非快照；替换文本会被再次命中；偏移随文本长度漂移；无 Revision 守卫；直接调用时非原子 |
| 同上 | `TryFindNext/TryReplaceNext` 无版本参数 | 过期查询仍会改写选区/文档 |
| [EditorHomeServiceRegistry.cs](../../../../src/ProEdit.Word.Editor/Editing/EditorHomeServiceRegistry.cs#L36-L38) | `new EditorFindReplaceService(session)` | 未注入 `IEditorDocumentState`（`EditorCommandHistory` 已实现该接口） |
| [EditorHomeCommandMap.cs](../../../../src/ProEdit.Word.Editor/Editing/EditorHomeCommandMap.cs#L269-L271) | `edit.find/edit.replace/edit.replace.all` 均以 `RegisterAction` 接入；命令历史把每次动作包成一次事务 | 入口正确，但 ReplaceAll 语义错误会写坏快照；异常回滚依赖命令历史（正式入口已具备） |
| [FindReplaceDialog.axaml.cs](../../../../src/ProEdit.Word.Avalonia/Dialogs/FindReplaceDialog.axaml.cs#L25-L70) | 公开 3 个事件，按钮用 `Click` 事件 + code-behind 处理 | 违反 AGENTS“View 被动、禁止 code-behind 事件”；文档要求 `FindReplaceViewModel` + 命令/Interaction |
| [WordEditorControl.axaml.cs](../../../../src/ProEdit.Word.Avalonia/MainWindow/WordEditorControl.axaml.cs#L2196-L2219) | 打开对话框并订阅上述事件，转发到 `ExecuteEditorCommandAsync` | 入口正确；改为绑定 ViewModel 后保留同一命令转发路径 |

已确认可复用事实：

- 段落文本由 `DocumentEditHelpers.GetParagraphText` 拼接全部 inline，跨 run 可直接匹配；表格单元格段落由 `Document.GetParagraph` 展平，单段匹配天然不跨单元格。
- 正式命令已走 `EditorCommandRouterAdapter.ExecuteAsync` → `EditorCommandDispatcher.Dispatch` → `EditorCommandHistory.ExecuteWithHistory`，异常时恢复快照且不入历史，成功时只产生一条撤销记录。
- `IEditorDocumentState.Revision`（`EditorCommandHistory.Version`）每次状态变化递增，可用于过期守卫。
- 查询为字面量匹配（`StringComparison.CurrentCulture[IgnoreCase]`），没有正则引擎。

## 2. 目标与非目标

### 目标（本轮必须完成）

1. `ReplaceAll` 改为“快照收集匹配 → 校验 Revision → 容器（段落）内逆序替换 → 由正式命令入口形成一次事务”。
2. 为查找/替换增加 Revision 守卫：过期查询返回失败/0，且不修改选区与文档。
3. 正式命令入口 `edit.find`、`edit.replace`、`edit.replace.all` 具备可重复的自动化验收。
4. 查找替换对话框改为 ViewModel + 编译绑定，移除全部 code-behind 事件；执行仍经正式命令入口。
5. 记录测试结果与已知限制到基线。

### 非目标（本轮不做）

- 不引入正则引擎；`^`、`$`、`.*` 等按普通字符处理（对应验收中的“零宽正则”按字面验证）。
- 不支持跨段落、跨单元格、正文与页眉拼接的匹配或替换。
- 不支持替换文本包含换行符（见 §4.3 的显式拒绝）。
- 不新增 DOCX 文件格式行为。

## 3. 行为契约（决策完成）

### 3.1 匹配

- 查询非空时按字面量查找；`MatchCase=false` 用 `CurrentCultureIgnoreCase`。
- `WholeWord=true` 时边界按 `char.IsLetterOrDigit` 或 `'` 判定（沿用现状，中文汉字视为词字符）。
- 匹配单位为单个段落；段落内可跨 run。
- 空查询：`TryFindNext` 保留现有回退顺序（选区文本 → 上次查询）；`ReplaceAll` 在没有上次查询时返回 0 且不改文档；有上次查询时沿用上次查询（与 Word 记忆行为一致）。
- “零宽正则”不做特殊处理：`^` 只在文档存在字面 `^` 时命中。

### 3.2 ReplaceAll 算法

1. 解析查询（`TryResolveReplaceQuery`），若 `Text.Length == 0` → 返回 0。
2. 若 `Replacement` 含 `\r` 或 `\n` → 返回 0，不修改文档（跨段落替换被明确禁止）。
3. 若调用方提供 `expectedRevision`：
   - 服务未注入 `IEditorDocumentState` → 返回 0（失败关闭）。
   - `state.Revision != expectedRevision` → 返回 0，不收集、不修改。
4. 快照收集：遍历 `0..ParagraphCount-1`，对每段从偏移 0 开始用 `TryFindInParagraph` 查找，命中后以 `needle.Length` 步进继续（不重叠，避免零宽死循环），得到升序 `(ParagraphIndex, Offset)` 列表。
5. 收集完成后再次读取 `state.Revision`；与收集前不同则返回 0（快照期间被外部修改）。
6. 逆序应用：从列表末尾到开头，`SetSelection(range)` → `InsertText(Replacement)`，成功一项计数一次。
7. 返回成功写入数量；不移动最终选区到第一个匹配（保留最后一次替换后的插入点，符合 Word 行为）。正式入口由命令历史形成单条撤销记录；若中途抛异常，命令历史恢复替换前快照。

> 说明：逆序 + 段内偏移只减不增，保证替换不会让尚未处理的匹配失效；`Replacement` 含查询文本（如 cat→cats）也不会被再次替换。

### 3.3 查找/单次替换的版本守卫

- 新增 `ReplaceAll(EditorReplaceQuery query, long expectedRevision)`。
- 新增 `TryFindNext(EditorFindQuery query, long expectedRevision, out EditorFindResult result)`。
- 新增 `TryReplaceNext(EditorReplaceQuery query, long expectedRevision, out EditorFindResult result)`。
- 三者版本不匹配时：返回 `false`/`0`，不调用 `SetSelection`、不调用 `InsertText`。
- 原接口方法保持签名与行为不变（等价于不传版本），避免破坏现有调用方。

### 3.4 替换格式

- 替换文本由 `IEditorMutableSession.InsertText` 写入，继承匹配起点的有效格式（沿用会话既有行为）。
- 测试至少覆盖：跨 run 匹配且起点加粗时，替换后的新 run 仍带起点格式；若模型层不便断言，则用格式快照服务断言起点格式未丢失（实现阶段二选一，测试必须存在）。

### 3.5 对话框（正式面板）

- 新增 `FindReplaceDialogViewModel`（`ReactiveObject`，不引用 Avalonia 类型），属性：`FindText`、`ReplaceText`、`MatchCase`、`WholeWord`、`Wrap`、`IsReplaceMode`。
- 命令：`FindNextCommand`、`ReplaceCommand`、`ReplaceAllCommand`、`CloseCommand`；均校验空查询，空查询时不执行。
- 通过构造注入 `Func<string, object?, ValueTask>`（命令执行委托）与 `Interaction<Unit, Unit> CloseRequested`；不直接依赖控件。
- `FindReplaceDialog.axaml` 使用 `x:DataType="vm:FindReplaceDialogViewModel"` 编译绑定，按钮改 `Command`；`FindReplaceDialog.axaml.cs` 只保留 `InitializeComponent()` 与 `ViewModel` 赋值，删除 `Click` 处理、事件与 `SetMode`。
- `WordEditorControl` 构造对话框时注入 ViewModel 与既有 `ExecuteEditorCommandAsync` 转发；打开时聚焦查找框，执行查找/替换后对话框保持焦点（不把焦点抢回编辑器）。
- 模式切换由 `IsReplaceMode` 绑定可见性，不再在 code-behind 设置。

## 4. 精确改动清单

### 4.1 `src/ProEdit.Word.Editor/Editing/EditorFindReplaceService.cs`

- 构造函数增加可选参数：`IEditorDocumentState? documentState = null`。
- 新增：`public long? CurrentRevision => _documentState?.Revision;`
- 重写 `ReplaceAll(EditorReplaceQuery)` → 委托 `ReplaceAll(query, null)`。
- 新增：`public int ReplaceAll(EditorReplaceQuery query, long? expectedRevision)`，按 §3.2 实现；私有 `CollectMatches` 返回 `List<MatchSpan>`；私有 `ApplyReplacement` 逆序写入。
- 新增 §3.3 的版本重载；原方法委托到无版本重载。
- 保留 `TryResolveFindQuery/TryResolveReplaceQuery/TryFindForward/TryFindInParagraph/IsWholeWord`，仅在必要处增加空值与版本分支。
- 私有 `readonly record struct MatchSpan(int ParagraphIndex, int Offset)`（文件内私有，不扩大公共 API）。

### 4.2 `src/ProEdit.Word.Editor/Editing/EditorHomeServiceRegistry.cs`

- 第 38 行改为 `new EditorFindReplaceService(session, undoRedoService)`；`undoRedoService` 在第 36 行已创建并随后注册为 `IEditorDocumentState`，顺序不变。

### 4.3 `src/ProEdit.Word.Avalonia/Dialogs/FindReplaceDialogViewModel.cs`（新增）

- 命名空间 `ProEdit.Word.Avalonia`，`internal sealed class FindReplaceDialogViewModel : ReactiveObject`（或按项目现有 VM 可见性约定）。
- 构造函数：`FindReplaceDialogViewModel(Func<string, object?, ValueTask> executeCommand)`。
- 命令内部把 `IsReplaceMode` 与输入组合为 `EditorFindQuery`/`EditorReplaceQuery`，分别调用：
  - `EditorHomeCommandIds.Editing.Find`
  - `EditorHomeCommandIds.Editing.Replace`
  - `EditorHomeCommandIds.Editing.ReplaceAll`
- 空查询：不调用委托，命令直接完成。

### 4.4 `src/ProEdit.Word.Avalonia/Dialogs/FindReplaceDialog.axaml` / `.axaml.cs`

- XAML 增加 `xmlns:vm` 与 `x:DataType`，控件双向绑定；按钮改 `Command`；替换区可见性绑定 `IsReplaceMode`。
- code-behind 删除 `FindReplaceDialogMode` 枚举、3 个事件、5 个 Click 处理方法与 `BuildFindQuery/BuildReplaceQuery`；保留 `InitializeComponent()`，新增 `public FindReplaceDialogViewModel? ViewModel { get; set; }` 并设置 `DataContext`（由宿主在构造后注入；`SetMode` 删除）。
- 若 `FindReplaceDialogMode` 仍被宿主引用，改为在宿主侧用 `IsReplaceMode` 布尔值设置。

### 4.5 `src/ProEdit.Word.Avalonia/MainWindow/WordEditorControl.axaml.cs`

- `ShowFindReplaceDialogAsync(bool replaceMode)`：
  - 首次创建：`var vm = new FindReplaceDialogViewModel((id, payload) => ExecuteEditorCommandAsync(id, payload));`
  - `_findReplaceDialog = new FindReplaceDialog { ViewModel = vm };`
  - `vm.CloseRequested.RegisterHandler(ctx => { ctx.SetOutput(Unit.Default); _findReplaceDialog?.Close(); });`（保留 `Closed` 清理引用）。
  - 打开前设置 `vm.IsReplaceMode = replaceMode`；`ShowOwnedWindow` 后 `Activate()` 并聚焦查找框。
- 删除对三个对话框事件的订阅。

### 4.6 测试

新增 `tests/ProEdit.Word.Editor.Tests/FindReplaceTransactionTests.cs`（xUnit），使用 `EditorController + EditorTestTextMeasurer`，至少包含：

1. `ReplaceAll_CrossRunMatch_ReplacesWholeMatch`
2. `ReplaceAll_ChineseText_ReplacesAllOccurrences`
3. `ReplaceAll_EmptyQuery_ReturnsZeroWithoutChanges`
4. `ReplaceAll_RegexMetacharacters_TreatedLiterally`
5. `ReplaceAll_TableCells_ReplaceWithinCellsOnly`（同表两单元格各命中一次；“跨单元格拼接串”不命中）
6. `ReplaceAll_MatchCase_RespectsCase`
7. `ReplaceAll_WholeWord_SkipsEmbeddedMatches`
8. `ReplaceAll_ReplacementContainingSearchText_DoesNotReReplace`
9. `ReplaceAll_ReplacementContainsLineBreak_ReturnsZero`
10. `ReplaceAll_StaleRevision_ReturnsZeroAndLeavesDocument`
11. `TryFindNext_StaleRevision_DoesNotMoveSelection`
12. `TryReplaceNext_StaleRevision_DoesNotModifyDocument`
13. `ReplaceAll_ThroughCommandRoute_UndoRestoresAllInOneStep`（`EditorCommandRouterAdapter` + `EditorHomeCommandMap` + `EditorCommandHistory`，`edit.replace.all` 后一次 `UndoAsync`）
14. `ReplaceAll_ReplacementInheritsMatchStartFormatting`

新增 `samples/ProEdit.Word.Avalonia.Verification.Sample/WordFindReplaceTests.cs`（headless 风格沿用 `WordClipboardTests`）：

1. `CommandRoute_ReplaceAll_UndoRestoresAll`
2. `CommandRoute_FindSelectsMatchWithoutStealingEditorFocus`
3. `DialogViewModel_BuildsQueriesAndDispatchesCommands`（若示例项目不能直接引用 Word.Avalonia，则前移到 `tests/ProEdit.Word.Avalonia.Headless.Tests`；不得降低为只测服务）

### 4.7 基线

更新 `docs/word-implementation/baselines/2026-11-24-win-x64.md`：新增第 19 节 F08，记录修改文件、测试命令与计数、已知限制（无正则、不跨结构、换行替换被拒绝、滚动为手测项）、平台范围（仅 Windows 实跑）。

## 5. 验收标准

| 验收项 | 判定 |
|---|---|
| 跨 run | 同一段落内跨 run 命中并被整体替换 |
| 中文 | 中文查询全部替换，计数正确 |
| 空串 | 无上次查询时返回 0 且文档逐字不变 |
| 零宽正则 | `^`、`.*` 仅按字面匹配，不产生零宽展开或死循环 |
| 表格 | 单元格内可替换；跨单元格拼接串不命中 |
| 大小写/整词 | 选项生效 |
| 失效版本 | 过期 Revision 下不修改选区与文档 |
| 一次撤销 | 正式命令入口执行 ReplaceAll 后，一次 Undo 完整还原 |
| 统计 | 返回值等于实际成功替换数 |
| 面板 | 对话框无 code-behind 事件；执行后焦点留在对话框，选区更新到匹配 |
| 回归 | 下列命令全部通过 |

## 6. 验证命令（Windows / win-x64 实跑）

```powershell
dotnet test tests/ProEdit.Word.Editor.Tests/ProEdit.Word.Editor.Tests.csproj -c Release -m:1
dotnet test tests/ProEdit.OpenXml.Tests/ProEdit.OpenXml.Tests.csproj -c Release -m:1
dotnet test tests/ProEdit.Word.Avalonia.Headless.Tests/ProEdit.Word.Avalonia.Headless.Tests.csproj -c Release -m:1
dotnet test samples/ProEdit.Word.Avalonia.Verification.Sample/ProEdit.Word.Avalonia.Verification.Sample.csproj -c Release -m:1
dotnet build src/ProEdit.Word.App/ProEdit.Word.App.csproj -c Release -m:1
```

未在 macOS/Linux 实跑的检查不得表述为跨平台通过。

## 7. 风险与回退

- 逆序替换依赖“段内偏移只减不增”；换行替换已在入口拒绝，避免段落索引漂移。
- 版本守卫失败关闭（无 `IEditorDocumentState` 且传了 expectedRevision 时返回 0），不产生部分修改。
- 对话框改造触达宿主代码；若编译失败，保留服务层与测试改动，单独回退 UI 改动，不改变正式命令语义。

## 8. 审批

需要用户确认本规格（尤其是：换行替换拒绝、正则按字面、对话框 ViewModel 改造纳入本轮）后方可实施。未确认前不修改任何源码，不创建 Git 提交。
