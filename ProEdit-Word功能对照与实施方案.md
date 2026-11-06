# ProEdit 对照 DevExpress Word 编辑功能的设计方案与实施流程

日期：2026-11-06

## 1. 目标与评估边界

以 DevExpress WinForms/WPF RichEdit 的功能组织、文档操作方式和交互习惯为参照，在现有 ProEdit Avalonia Word 应用中迭代跨平台编辑器。优先支持 DOCX 打开、编辑、保存、重新打开、打印和 PDF 导出。

本报告基于当前工作区源码的静态抽查、命令注册和测试文件盘点；未启动应用，未执行构建或测试，不能将“存在实现/测试”解释为“本次验证通过”。工作区存在尚未提交的编辑、表格和剪贴板变更，本报告将其视为当前实现快照，不视为稳定发布能力。没有统计功能完成百分比，因为菜单数量和实际兼容程度不能等同。

DevExpress 参考采用官方 RichEdit 文档的功能分类，并不承诺 WinForms 与 WPF 每项细节一致，也不将 Office File API 的独立能力默认为编辑控件内置能力。以下为面向本项目的主要功能对照，不是 DevExpress 全部 API 的逐项清单。

## 2. 功能对照与缺口

状态定义：**实现基础**表示存在实现入口；**实现与测试基础**表示同时发现相关测试文件，但未运行；**明确占位**表示代码直接提示未实现；**待核实**表示本次证据不足。

表内源码路径均相对于仓库根目录。

| 功能组 | 当前 ProEdit 证据与判断 | 设计及验收重点 | 阶段 |
|---|---|---|---|
| 文档打开、保存 | `src/ProEdit.OpenXml/DocxImporter.cs`、`DocxExporter.cs`；导出提供路径与流入口，属实现基础 | 验证真实 DOCX 往返；增加诊断和原子保存，失败不覆盖原文件 | P1 |
| 字体、字号、颜色、段落、列表 | `src/ProEdit.Word.Editor/Editing/EditorHomeCommandMap.cs`、`EditorTextFormattingApplier.cs`、`EditorParagraphApplier.cs` | 验证跨段选区、混合格式状态、空选区后续输入格式、列表编号连续性 | P1 |
| 样式、格式刷 | `EditorStyleServiceAdapter.cs`、`EditorFormatPainter.cs`，Avalonia `Styles/` 对话框 | 统一样式继承与直接格式优先级；撤销后格式和菜单状态同步 | P2 |
| 选择、键盘、剪贴板、撤销 | `src/ProEdit.Editing/EditorSelectionService.cs`、`EditorClipboardController.cs`、`EditorCommandHistory.cs`；存在样例操作测试 | 将样例验证迁入/补入正式 Word 路径，覆盖矩形表格粘贴和失败回滚 | P1 |
| 查找与替换 | `EditorFindReplaceService.cs`、`EditorFindReplaceServiceAdapter.cs`、`WordVbaHostFindTests.cs` | 补正式查找面板到核心闭环；全局替换按一个事务撤销 | P1 |
| 表格 | `EditorTableCommandMap.cs`、`EditorTableSelectionSnapshotProvider.cs`；样例中存在合并单元格及矩形选区测试 | 合并拆分、插删行列、宽度调整、跨页重复表头、DOCX 往返 | P2 |
| 图片、形状 | `EditorInsertCommandMap.cs`；共享层 `ResizeImageCommand.cs`；布局层 `LayoutImage.cs`、`LayoutShape.cs` | 区分嵌入/浮动；统一锚点、环绕、尺寸与命中坐标；先保证图片 | P2 |
| 页面布局、分页 | `src/ProEdit.Layout/DocumentLayouter.cs`、`DocumentLayout.cs`、`LineBreaking/` | 节属性、页边距、分页符、表格跨页与增量重排；逐样本验证 | P2 |
| 页眉页脚、脚注尾注 | `HeaderFooterEditService.cs`；`HeaderFooterTableLayoutTests.cs`、`FootnoteTableLayoutTests.cs`；布局含尾注类型 | 检查正文外子文档编辑、节关联、奇偶页/首页差异及保存 | P2 |
| 超链接、书签、域、目录 | `EditorReferencesCommandMap.cs`、`HyperlinkDialog.axaml.cs`、`src/ProEdit.Editing/DocumentFieldUpdater.cs` | 建立域支持白名单，验证目录页码更新；不能把类存在视为所有域已支持 | P3 |
| 批注 | `EditorReviewCommandMap.cs` 注册新增、回复、删除、解决和导航；`CommentEditingTests.cs` | 编辑后锚点随文本变化，撤销恢复线程和范围，保存重开 | P3 |
| 修订 | 同上注册修订开关、接受/拒绝及全部处理；`TrackChangesEditingTests.cs` | 分别验收插入、删除、格式和表格修订，明确尚不支持类型 | P3 |
| 内容控件 | `ContentControlEditingTests.cs`、`WordEditorContentControlInteractionService.cs` | 按控件类型验证编辑、锁定、占位符及序列化，避免泛化支持声明 | P3 |
| 邮件合并 | `EditorMailingsCommandMap.cs` 已注册收件人、合并域、预览等命令；`MailMergeSourceManager.cs` | 验证数据映射、空值、记录切换、批量输出与取消；注册不代表全流程完成 | P3 |
| 拼写、语法、自动更正 | `ProofingServiceTests.cs`、`GrammarProofingTests.cs`、`AutoCorrectServiceTests.cs` | 核实词典和服务依赖、语言覆盖及离线行为；中文能力单独验收 | P4 |
| 单一文档菜单入口、标尺、审阅面板 | 现有 Ribbon 为历史实现；复用 `Editor/Rulers/`、`Review/` 及共享命令 | 新增独立菜单项，统一菜单与快捷键状态，不使用 Ribbon | P1–P3 |
| PDF 导出、打印 | 有 `PdfExportDialogViewModel.cs`、`ProEdit.Pdf.*`、`ProEdit.Printing.*` 模块 | 当前端到端行为待核实；确认屏幕、PDF、打印使用一致分页结果 | P2 |
| 文档比较、合并修订 | `EditorReviewCommandMap.cs` 的 CompareDocuments、Combine 直接调用 ShowNotImplemented | 明确占位；后续实现结构差异及修订生成，不只做纯文本 diff | P4 |
| 限制编辑 | 同文件 RestrictEditing 直接调用 ShowNotImplemented | 明确占位；核心层统一权限检查，避免仅禁用按钮 | P4 |
| 密码加密、数字签名 | 本次未获得完整实现证据 | 待核实；独立于只读和限制编辑评估格式、密钥及签名生命周期 | P4 |
| 图表、OLE、ActiveX | 有 `LayoutChart.cs`，导出器包含嵌入对象写入辅助类型 | 仅能确认局部基础；优先保留和静态展示，交互执行不列入首期 | P4/后续 |
| 朗读、翻译、无障碍检查 | Review 命令中明确显示未实现提示 | 属现有产品扩展项；不能因为 DevExpress 分类类似就推定两者等价 | 后续 |

## 3. 总体架构

```mermaid
flowchart TD
    A[Word.App 组合根] --> B[Avalonia 视图与平台适配]
    B --> C[ReactiveUI ViewModel]
    C --> D[现有编辑会话与命令服务]
    D --> E[Documents 文档模型]
    D --> F[Layout 排版]
    F --> G[Rendering 绘制数据]
    B --> G
    H[OpenXml 导入导出] --> E
    I[打印及 PDF 适配] --> F
```

沿用 `ProEdit.Word.App`、`ProEdit.Word.Avalonia`、`ProEdit.Word.Editor`、`ProEdit.Editing` 和对应共享模块。不另建平行编辑器，不要求移植 DevExpress 二进制控件。对照的是用户任务和接口思想，接口命名遵循现有项目。

### 3.1 文档会话与命令

以现有 `IEditorSession`、可变会话、命令路由和历史记录为中心。先确认各入口实际使用的会话与模型，尤其是样例 Skia 控件与正式 Word 应用之间的差异；通过适配复用，禁止为了统一名称直接替换成熟路径。

建议补齐以下契约，名称为设计建议，落地前优先检查现有等价接口：

- 文档生命周期：打开、保存、另存为、关闭、脏状态、取消和错误诊断。
- 编辑事务：一个用户操作对应一个撤销单元，事务失败恢复文档与选区。
- 命令状态：可执行、不可用原因、选中状态和混合格式状态。
- 文档变化：携带修改范围和版本号，驱动菜单状态更新与局部重排。
- 能力查询：分别标记可导入、可编辑、可导出、可保留、未支持。

操作链路：输入/菜单项 → ReactiveCommand → 现有命令路由 → 权限及上下文检查 → 编辑事务 → 更新模型和历史 → 失效范围 → 排版 → 呈现 → 更新格式状态。对话框通过 Interaction 与平台服务协作，ViewModel 不引用 Avalonia 类型。

### 3.2 排版与渲染

文档模型独立于视觉坐标；排版生成可查询的页、行、文本位置和对象边界。命中测试、光标、选区、标尺、图片拖动使用同一坐标转换，包括缩放、滚动、页间距和 DPI。

先建立基准样本，再逐步引入段落/节级失效和视口绘制缓存。异步排版必须带文档版本，过期结果不得覆盖新输入。是否采用后台排版取决于现有模型线程安全性，不能直接并行读取可变文档。

优先通过减少全量重排和对象分配改善性能。测量后再考虑池化与 SIMD；给出输入延迟、分页耗时和内存的前后对比。

### 3.3 DOCX 保真

导入时记录支持级别和诊断，不支持的内容不得无提示丢弃。对未知 Open XML 部件、关系和元素，先设计保留策略及冲突规则，再扩展写回；不能简单复制整个旧包，因为关系 ID、媒体引用和已编辑 XML 可能冲突。

保存流程：获取一致文档快照 → 写临时文件 → 验证包可打开及关键关系 → 原子替换目标 → 更新已保存版本。若保存期间又有编辑，保留脏状态。取消或失败时清理临时结果并保留原文档。

兼容样本覆盖字体/段落、列表、嵌套及合并表格、分页、图片、页眉页脚、批注修订、内容控件。采用“导入 → 编辑指定位置 → 保存 → 重新导入 → 语义断言”，补充渲染对比。ZIP 二进制一致不是验收标准。

### 3.4 UI 和跨平台边界

仅向宿主菜单栏提供一个顶层“文档”菜单项，下设文件、编辑、格式、插入、表格、布局、引用、审阅和视图子菜单。独立应用使用同一菜单项。表格和图片操作按当前选区启用对应子菜单，不创建 Ribbon、上下文页签或快速访问工具栏。暂未支持的功能禁用并说明原因。

使用编译绑定及明确 x:DataType；ViewModel 继承 ReactiveObject，命令采用 ReactiveCommand。对现有 code-behind 先逐文件审计，再按功能迁移，不能因为已有历史实现而继续新增事件式业务逻辑。

剪贴板、字体发现、文件对话框、快捷键、输入法和打印通过平台适配。macOS 使用相应主修饰键；中文组合输入只在提交时进入撤销历史。Headless 可测逻辑与路由，真实 IME、打印驱动和字体替代必须真机验证。共享层不得依赖 Word、Office COM 或 Windows 专属 API。

## 4. 实施流程与交付顺序

### P0：建立可信基线

1. 记录工作区版本和已有未提交变更，避免混入新功能。
2. 追踪 Word.App 到编辑会话、文档视图、命令服务的实际装配；列明与样例应用的差异。
3. 扫描菜单与命令注册，逐项标记可执行、占位、平台依赖和测试入口。
4. 执行现有构建及相关测试，保存失败基线；建立 DOCX 样本清单与预期。

交付：功能台账、装配图、基线报告、兼容样本索引。退出条件：每个首期功能有实现入口、负责人任务及可重复验收步骤。

### P1：完成日常文字编辑闭环

顺序：生命周期和命令状态 → 打开/保存 → 输入及选区 → 格式与剪贴板 → 查找替换 → 撤销重做 → 菜单状态同步。

验收：打开多页 DOCX，修改跨段文字和格式，复制粘贴，撤销/重做，保存重开后语义一致；保存失败不破坏原文件；正式 Word 应用覆盖操作链路。先修复已有实现，再补缺失能力。

### P2：完善版式、表格、图片和输出

顺序：字体与单位规则 → 段落/节分页 → 表格合并及跨页 → 图片定位和环绕 → 页眉页脚/注释区 → PDF → 平台打印。

验收：合并表格编辑后不破坏网格；重复表头与跨页边界正确；图片尺寸和锚点往返保留；屏幕与 PDF 的页数、纸张及主要元素位置按样本容差一致。打印以各平台实际输出验收。

### P3：完善结构化内容和审阅

顺序：样式继承及编号 → 域与目录 → 批注锚点 → 修订接受/拒绝 → 内容控件 → 邮件合并。

验收：逐类定义支持范围；不能仅以按钮可用验收。修订应能恢复预期原文或最终文本；批注在前方插删后仍定位正确；邮件合并记录间无状态污染，取消后不产生不完整正式文件。

### P4：高级兼容与发布质量

实现文档比较、限制编辑等明确缺口；按实际需求决定加密、签名、复杂对象和其他格式优先级。完善可访问性、长文档性能及跨平台安装包。

退出条件：发布功能台账全部达到声明的支持级别；失败模式可解释；平台矩阵有实际记录。复杂对象等未完成项写入限制说明，不宣传全面兼容 Microsoft Word 或 DevExpress。

不在完成 P0 前承诺精确工期。每阶段按可独立验收的纵向切片估算；文档模型或排版缺陷会影响多个上层功能，应先消除这些依赖。

## 5. 每个功能任务的标准实现步骤

1. 编写用户场景和支持边界，例如“跨两个合并单元格粘贴后可一次撤销”。
2. 标明现有命令、模型、UI 和导入导出落点，确认是否已有实现。
3. 补核心契约和 xUnit 行为测试；明确位置、范围、事务和失败语义。
4. 在共享层完成编辑行为，复用现有路由及历史记录。
5. 接入 ViewModel、绑定、快捷键和菜单，统一可执行状态。
6. 补 DOCX 往返测试及 Avalonia Headless 用户操作测试。
7. 在受影响平台真机验证输入、字体、剪贴板或打印。
8. 运行针对性构建与回归；更新功能台账和限制说明。

完成定义：行为正确、撤销正确、状态同步、保存保留、失败可恢复、相关检查通过。只有 UI 或只有序列化不算功能完成。

## 6. 验证计划

可从仓库根目录按修改范围执行以下命令；这是后续实施步骤，本报告未执行：

```powershell
dotnet build src/ProEdit.Word.App/ProEdit.Word.App.csproj
dotnet test tests/ProEdit.Word.Editor.Tests/ProEdit.Word.Editor.Tests.csproj
dotnet test tests/ProEdit.OpenXml.Tests/ProEdit.OpenXml.Tests.csproj
dotnet test tests/ProEdit.Layout.Tests/ProEdit.Layout.Tests.csproj
dotnet test tests/ProEdit.Word.Avalonia.Headless.Tests/ProEdit.Word.Avalonia.Headless.Tests.csproj
```

涉及 Skia 控件或打印时再增加对应测试项目；菜单行为纳入正式 Word Headless 测试。测试失败必须区分基线失败和本次回归，不以历史日志替代当前验证。

| 验证层 | 内容 | 输出 |
|---|---|---|
| 核心单元测试 | 文档编辑、选区、事务、历史、格式优先级 | xUnit 结果 |
| 格式集成测试 | 导入、编辑、保存、重开、未知内容保留 | 语义断言与诊断 |
| 布局测试 | 行断点、页数、表格边界、图片与脚注位置 | 可复现布局断言 |
| UI 测试 | 快捷键、焦点、菜单状态、对话框和操作链 | Avalonia Headless 结果 |
| 真机测试 | Windows/macOS/Linux 的 IME、字体、剪贴板、打印 | 平台版本及操作记录 |
| 性能测试 | 固定规模文档的打开、输入、分页、保存、内存 | 指定硬件下的基线与增量 |

性能阈值在 P0 用真实文档和目标硬件确定。图像比较允许字体渲染差异，语义比较不允许文字和结构静默丢失。

## 7. 风险与决策

- 实现入口广但成熟度不一：先做功能台账和正式应用闭环，避免重复建设已有模块。
- 样例能力不等于产品能力：必须证明正式 Word.App 使用相同实现或完成适配集成。
- 大型控制器和 code-behind 的维护压力：沿任务逐步拆分职责，避免一次性重写全编辑器。
- DOCX 中未知元素可能在保存时丢失：先报告支持边界，再实现受控保留及关系重映射。
- 字体差异导致跨平台分页变化：明确字体策略与替代诊断，不承诺像素级统一。
- 高级能力依赖基础布局和事务：比较、保护等放在稳定基础之后。

## 8. 官方参考与本次结论

- [DevExpress WPF Rich Text Editor 功能总览](https://docs.devexpress.com/WPF/8651/controls-and-libraries/rich-text-editor)：本报告参考的文档元素、格式、布局、审阅、保护、邮件合并、输出和界面分类。
- [DevExpress RichEditControl.Document](https://docs.devexpress.com/WPF/DevExpress.Xpf.RichEdit.RichEditControl.Document)：参考统一文档 API 的入口思想。
- [DevExpress WPF 导入导出](https://docs.devexpress.com/WPF/9114/controls-and-libraries/rich-text-editor/import-and-export)：格式能力应按实际支持范围声明。

本次直接核实了 WPF 功能总览；WinForms 总览页面访问未成功，实施具体对齐任务时还需核实对应 WinForms/WPF 版本的功能差异。本方案不依赖采购或调用 DevExpress。

当前 ProEdit 已具备值得复用的文档、编辑、排版和 UI 基础。推荐路线是先建立可信功能基线，再依次完成文字编辑闭环、复杂版式和输出、结构化内容与审阅，最后补齐高级功能。本文新增设计文档，不修改产品代码，不创建 Git 提交。
