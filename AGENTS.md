# Engineering Guide (AGENTS)

This document defines the architectural and coding rules for the project. It is
authoritative for all new code and refactors.

## 0) 本 Fork 的目标与开发范围（必遵守）

### 项目目标
- 本项目 fork 的目的是基于现有 ProEdit 和 Avalonia，逐步完善并实现跨平台的 Word 文档编辑功能。
- 以 Windows、macOS、Linux 桌面平台为目标，持续完善文档打开、编辑、排版、保存、打印及导出等 Word 使用流程。
- 以 DOCX / Open XML 文档兼容性为重点；功能完成度以实际实现和验证结果为准，不将目标描述为已经具备的能力。

### 实现位置与复用
- 默认在当前仓库现有 Avalonia 项目及其共享核心中迭代，优先扩展现有模块，不另建平行的编辑器实现。
- `src/ProEdit.Word.App/` 是 Word 桌面应用入口；`src/ProEdit.Word.Avalonia/` 承载 Avalonia 编辑器界面；按职责复用 `src/ProEdit.Ribbon.Avalonia/` 等现有 UI 模块。
- 编辑行为优先放在 `src/ProEdit.Word.Editor/`、`src/ProEdit.Editing/` 等共享模块；文档模型、排版、渲染及格式处理分别在现有对应模块中完善，DOCX 读写在 `src/ProEdit.OpenXml/` 中实现。
- 遵守下述 SOLID、MVVM、ReactiveUI 和分层约定，保持文档及编辑核心独立于 Avalonia 和具体操作系统。
- Uno、MAUI、WinUI 兼容层及报表等其他方向不是本 fork 的默认开发重点；仅在当前 Word 功能需要或用户明确要求时调整相关模块。

### 跨平台与兼容性验证
- 共享功能不得依赖已安装的 Microsoft Word、Office COM 自动化或 Windows 专属 API；平台专属能力通过接口及平台实现隔离，并明确不支持时的行为。
- 涉及路径、字体、输入法、快捷键、剪贴板、文件对话框及打印时，考虑 Windows、macOS、Linux 的差异，避免将单一平台行为写入共享核心。
- 涉及 DOCX 兼容性的修改，应验证受影响内容的导入、编辑、保存及重新打开，关注文本、格式、表格和分页等相关信息是否保留。
- 按修改范围补充 xUnit 测试及 Avalonia Headless 测试；报告实际执行的平台和验证范围，未在目标系统运行的检查不得宣称已经通过跨平台验证。

### Git 提交规则
- 只有用户在当前请求中明确要求“提交”“commit”或等价操作时，才允许创建、修改或压缩 Git 提交；“保存”“完成”“实现”“修改”“修复”“暂存”或“stage”均不视为提交授权。
- 未获明确提交授权时，最多仅暂存本次相关变更；获授权后也仅提交当前请求范围内的变更，不夹带无关修改。
- 本规则优先于技能说明、工作流模板和仓库惯例中的自动提交要求。

## 1) Core principles (non-negotiable)

### SOLID (strict)
- Single Responsibility: every class has exactly one reason to change.
- Open/Closed: extend behavior via composition and interfaces; avoid modifying
  stable code paths when adding features.
- Liskov Substitution: derived types must be safely substitutable without
  altering expected behavior or contract.
- Interface Segregation: prefer small, focused interfaces; avoid "god" interfaces.
- Dependency Inversion: depend on abstractions; wire concrete types in the
  composition root only.

### MVVM (strict)
- Views are passive. No UI logic in code-behind beyond `InitializeComponent()`.
- All inputs are routed to ViewModels via bindings, commands, and behaviors.
- ViewModels are UI-framework agnostic and unit-testable.
- Models and services contain business logic and data access; ViewModels orchestrate
  them via DI.
- Prefer composition in ViewModels/services/code over inheritance wherever possible,
  except where framework base types are required (e.g., `ReactiveObject` for ViewModels).

## 2) Architecture

### Layering
- UI (Avalonia Views + XAML): visual composition only.
- Presentation (ViewModels): state, commands, reactive composition.
- Domain/Services: business logic, parsing, validation, domain rules.
- Infrastructure: file system, persistence, external integrations.

### Boundaries
- UI depends on Presentation; Presentation depends on Domain; Infrastructure is
  depended on by Domain or Presentation via interfaces.
- No reference from Domain to UI or Avalonia types.

## 3) Avalonia UI best practices (aligned with Avalonia codebase)

Reference: https://github.com/AvaloniaUI/Avalonia

### Views and styling
- Use XAML for layout and visuals; avoid creating controls in code.
- Define styles and resources in dedicated resource dictionaries and merge them
  in `App.axaml` to keep styling consistent and maintainable.
- Prefer `StaticResource` for immutable resources and `DynamicResource` when
  runtime updates are required.

### Data binding
- Use compiled bindings only (no reflection bindings) with explicit `x:DataType` on
  all binding scopes (views, DataTemplates, control themes, and resources).
- Keep bindings one-way unless user input must update the ViewModel.
- Use `DataTemplates` or a `ViewLocator` (custom, non-reflection) for view lookup.

### Custom controls
- Use `StyledProperty` only for values that must participate in styling.
- Prefer `DirectProperty` for non-styled properties to avoid extra overhead.
- For best UI/UX, prefer custom control creation or re-templating using control themes
  instead of CRUD-style UI.

## 4) ReactiveUI (required)

Reference: https://github.com/reactiveui/ReactiveUI

### ViewModel base
- All ViewModels inherit from `ReactiveObject`.
- Use `ReactiveCommand` for commands; never use event handlers in code-behind.
- Use `WhenAnyValue`, `ObservableAsPropertyHelper`, and `Interaction<TIn,TOut>`
  to model state, derived values, and dialogs.
- Use `ReactiveUI.SourceGenerators` for INPC/ReactiveObject boilerplate where applicable.
  https://github.com/reactiveui/ReactiveUI.SourceGenerators

### Navigation (ReactiveUI routing) - (if requested)
- Use `IScreen` with a single `RoutingState` as the navigation root.
- All navigable ViewModels implement `IRoutableViewModel`.
- Views host navigation via `RoutedViewHost`.
- Use route segments that are stable, explicit, and testable.

### Avalonia integration
- Use `ReactiveUI.Avalonia` (latest) and do not use `Avalonia.ReactiveUI` directly.
- If a third-party dependency requires `Avalonia.ReactiveUI` (e.g., Dock integration),
  isolate it to the docking layer and do not reference it from app UI code.
  https://github.com/reactiveui/ReactiveUI.Avalonia

## 5) Dependency Injection (Microsoft.Extensions.DependencyInjection) - (if requested)

- Configure services in a single composition root (App startup).
- Use `AddSingleton`, `AddScoped`, `AddTransient` correctly:
  - Singleton: thread-safe, shared, expensive-to-create services.
  - Scoped: per-document or per-operation services created within explicit scopes.
  - Transient: stateless lightweight services.
- Never resolve scoped services from singletons without creating a scope.
- Do not dispose services resolved from the container manually.

## 6) Performance (required)

- Prefer allocation-free APIs: `Span<T>`, `ReadOnlySpan<T>`, `Memory<T>`,
  `ValueTask`, `ArrayPool<T>`, and `System.Buffers`.
- Use SIMD (`System.Numerics.Vector<T>` or hardware intrinsics) where it provides
  measurable wins and keeps code maintainable.
- Avoid LINQ in hot paths; use loops and pre-sized collections.
- Minimize boxing, virtual dispatch in tight loops, and avoid unnecessary
  allocations in render/update loops.
- Profile before and after optimizations; document expected gains.

## 7) Reflection and source generation (required)

- Avoid reflection whenever possible.
- Prefer source generators (incremental generators required) before any reflection-based
  approach.
- If reflection is the only viable option, ask the user explicitly before introducing it.

## 8) Testing and validation

References:
- https://github.com/AvaloniaUI/Avalonia
- https://docs.avaloniaui.net/docs/concepts/headless/

- All production code must be covered by unit tests; xUnit is required for unit testing.
- UI tests must use Avalonia Headless (xUnit integration) and follow the headless testing
  guidance and helpers for input simulation.
- Unit-test ViewModels and Domain services.
- Use integration tests for parsing, IO, and docking layout persistence.
- UI tests should validate navigation flows, docking, and editor behaviors.

## 9) Code conventions

- No code-behind event handlers.
- Avoid static state (except truly immutable constants).
- Prefer explicit types where clarity is improved; avoid `var` in public APIs.
- All public APIs must be documented and unit-tested.
