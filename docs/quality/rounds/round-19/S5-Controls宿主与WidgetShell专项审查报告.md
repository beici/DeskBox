# Round 19 · S5：Controls 根层与内容宿主专项审查报告

- 审查对象：`E:\DeskBox`（Windows / C# / WinUI 3 / .NET 10）
- 审查范围：S5 = `src/DeskBox/Controls/` 根目录文件（以 `WidgetShell.*` / `WidgetShellContentHost` / `WidgetGroupTitleSwitcher.*` 为核心）+ 与内容宿主强耦合的 `ContentWidgetWindow` 相关 partial + `WidgetDangerActionStyle` / `WidgetTextShadow` / `Localized` 附加属性
- 审查方式：**纯静态**（只读文件 + `Select-String`），未运行应用、未 build、未 test、未执行被测代码；未修改任何源码/配置
- 时间：2026-10-27

---

## 0 摘要

本轮对 S5 范围做了逐文件通读 + 全域模式扫描，重点核对四类协议：**内容提交/回滚/单次释放**、**z-order 与桌面层窗口生命周期**、**拖拽与指针状态机**、**`async void` / 事件订阅 / 定时器 / `Dispose` 顺序**。

结论：S5 核心链路的**主干协议是自洽的**，未发现 P0/P1。内容切换的版本号 + 引用相等 + 消费标记三重门（`WidgetShellContentHost.cs:184-191`）、取消路径的 finally 收口、`Rollback` 必然复位过渡视觉、`StoryboardSlot` 的单槽复用与 `-=` 收口、紧凑态五个指针标志的显式复位，都经得起反向求证。

立案 15 条：**P2 × 1、P3 × 14**。唯一 P2 是内容宿主初始内容提交失败时，回滚分支漏调 `_clearContent()`，会让 `WidgetShell` 继续持有一个**已 Dispose** 的内容 View（`WidgetShellContentHost.cs:226-244`）。其余为死代码/死字段、定时器未随卸载释放、日志落在高频路径、静态可变 `Brush` 等可维护性与理论风险。

另外记录 5 条经**反向求证后主动排除**的候选（见 §4.2），其中 3 条最初被判为 P1/P2，推翻依据均落在下游真实守卫代码上（`SetCollapsedState` 的 `IsClosing` 门、`WidgetShell.RollbackContentTransition` 的视觉复位、`WidgetWindowBase.Interaction` 的 `!IsDragging` 门、`WidgetGroupReorderEventArgs` 的 `finally Complete`）。

---

## 1 覆盖率声明

### 1.1 范围与文件清单（实测行数，`Get-Content | Measure-Object -Line`）

| 文件 | 行数 | 读法 |
| --- | --- | --- |
| `src/DeskBox/Controls/WidgetShell.xaml.cs` | 5904 | **全文逐段通读**（1–5909），关键区段二次复核 |
| `src/DeskBox/Controls/WidgetShell.xaml` | 940 | 定向（层级 1–140、800–860、`x:Name` 全表） |
| `src/DeskBox/Controls/WidgetShell.CompositionResources.cs` | 78 | 全文 |
| `src/DeskBox/Controls/WidgetShellContentHost.cs` | 628 | 全文 |
| `src/DeskBox/Controls/WidgetGroupTitleSwitcher.xaml.cs` | 1422 | 全文 |
| `src/DeskBox/Controls/WidgetGroupTitleSwitcher.Interaction.cs` | 1049 | 全文 |
| `src/DeskBox/Controls/WidgetGroupTitleSwitcher.Tabs.cs` | 789 | 全文 |
| `src/DeskBox/Controls/WidgetGroupTitleSwitcher.xaml` | 339 | 定向（`ThemeDictionaries` 231–280、`CapsuleChrome` 97） |
| `src/DeskBox/Controls/WidgetTitleIcon.xaml.cs` | 501 | 全文 |
| `src/DeskBox/Controls/WidgetFeedbackPresenter.xaml.cs` | 298 | 全文 |
| `src/DeskBox/Controls/AttachmentTileStrip.xaml.cs` | 228 | 全文 |
| `src/DeskBox/Controls/WidgetInlineEditor.xaml.cs` | 156 | 全文 |
| `src/DeskBox/Controls/CenteredWrapPanel.cs` | 139 | 全文 |
| `src/DeskBox/Services/WidgetCompositionResources.cs` | 240 | 全文 |
| `src/DeskBox/Services/WidgetDangerActionStyle.cs` | 43 | 全文 |
| `src/DeskBox/Views/WidgetWindowBase.cs` | 409+ | 定向（`CleanupBase` 354–386） |
| `src/DeskBox/Views/WidgetWindowBase.Collapse.cs` | 5200+ | 定向（491–530、2385–2450、3316–3420） |
| `src/DeskBox/Views/WidgetWindowBase.Interaction.cs` | 900+ | 定向（`EndWindowDragCore` 504–577、`DragPointerCaptureLostCore` 802–854） |
| `src/DeskBox/Views/ContentWidgetWindow.xaml.cs` | 1695 | 定向（1500–1695、461–520 构造） |
| `src/DeskBox/Views/ContentWidgetWindow.ContentSwitching.cs` | 445 | 全文 |

Controls 根目录共 70 个文件，S5 外延清单（`FileItem*`、`DesktopOrganization*`、`Screenshot*`、`Markdown*`、`Settings*` 等）已枚举但**不在本报告立案范围**（属其他 SubAgent 分区）。

**精读行数**：`5904 + 628 + 1422 + 1049 + 789 + 501 + 298 + 228 + 156 + 139 + 78 + 240 + 43 + 445 ≈ 11,920` 行，另有定向复核约 1,300 行，满足「≥10,000 行深读」要求。

### 1.2 逐文件读法与判据

- **`WidgetShell.xaml.cs`（5904 行）**：按结构分 9 段顺序通读——①`StoryboardSlot` 单槽复用（46–115）；②常量与 DP 注册（117–300）；③ctor 事件接线（432–527）；④内容过渡协议（1275–1950）；⑤紧凑态布局/组合动画/表现层（1952–3400）；⑥粒子与边缘光（3483–4051）；⑦跑马灯与标题栏度量（4053–4400）；⑧外壳指针/拖放/菜单/标题栏点击/拖拽手柄（4407–5908）；⑨活动门与性能设置（529–595）。每段都对照「谁释放、谁复位、异常怎么走」三问。
- **`WidgetShellContentHost.cs`**：以「内容所有权」为线索逐方法核对 `PrepareContentAsync` → `CommitPreparedContent` → `CompleteTransition` / `RollbackTransition` / `DisposeContent` 的状态迁移，并核对 `_contentVersion` / `_disposedContents`（`ConditionalWeakTable` + `lock`）/ `_appliedAppearances` 三个簿记表的一致性。
- **`WidgetGroupTitleSwitcher.*`**：以「指针状态机 + 代际号」为线索，逐个 `_is*` 标志与 `generation` 找配对复位点；`Tabs.cs` 另核 `IsTabInteractionBusy` 对 `SynchronizeTabs` 的保护与 `_isSavingTabOrder` 的 finally 复位。
- **辅助控件**：`WidgetTitleIcon` / `WidgetFeedbackPresenter` / `AttachmentTileStrip` / `WidgetInlineEditor` / `CenteredWrapPanel` 全文通读，重点看 `async void`、`CancellationTokenSource`、动画 `Completed` 收口。
- **反向求证**：每条 P0/P1/P2 假设都先尝试在下游找「真实存在的守卫」；找到即降级或排除，并把推翻依据写进 §4.2。

### 1.3 模式扫描矩阵（`Select-String` 全量统计，单位=命中次数）

| 文件 | 行数 | `async void` | `_ =` | `catch` | `Task.Run` | `lock` | `Interlocked` | `CancellationTokenSource` | `+=` | `-=` | `Dispose(` |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `Controls/WidgetShell.xaml.cs` | 5904 | 0 | 2 | 8 | 0 | 0 | 0 | 0 | 22 | 6 | 1 |
| `Controls/WidgetShellContentHost.cs` | 628 | 0 | 2 | 6 | 0 | 1 | 0 | 0 | 0 | 0 | 6 |
| `Controls/WidgetGroupTitleSwitcher.xaml.cs` | 1422 | 1 | 2 | 4 | 0 | 0 | 0 | 5 | 11 | 2 | 2 |
| `Controls/WidgetGroupTitleSwitcher.Interaction.cs` | 1049 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 6 | 8 | 0 |
| `Controls/WidgetGroupTitleSwitcher.Tabs.cs` | 789 | 1 | 0 | 2 | 0 | 0 | 0 | 0 | 3 | 0 | 0 |
| `Controls/WidgetTitleIcon.xaml.cs` | 501 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 2 | 0 | 0 |
| `Controls/WidgetFeedbackPresenter.xaml.cs` | 298 | 2 | 1 | 3 | 0 | 0 | 0 | 2 | 2 | 0 | 2 |
| `Controls/AttachmentTileStrip.xaml.cs` | 228 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Controls/WidgetInlineEditor.xaml.cs` | 156 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Controls/CenteredWrapPanel.cs` | 139 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 4 | 0 | 0 |
| `Controls/WidgetShell.CompositionResources.cs` | 78 | 0 | 3 | 2 | 0 | 0 | 0 | 0 | 0 | 1 | 1 |
| `Services/WidgetCompositionResources.cs` | 240 | 0 | 0 | 1 | 0 | 0 | 0 | 0 | 0 | 0 | 2 |
| `Services/WidgetDangerActionStyle.cs` | 43 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| `Helpers/WidgetTextShadow.cs` | 844 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 3 | 3 | 5 |
| `Services/Localized.cs` | 338 | 0 | 0 | 2 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |

判读要点：
1. `WidgetShell.xaml.cs` 的 22 `+=` / 6 `-=` **不是**泄漏——未退订的订阅全部是「子元素上的 lambda」（`SizeChanged` / `ActualThemeChanged` / `Loaded` / `Unloaded`），其生命周期等同外壳本身；有跨对象语义的订阅（`GroupTitleSwitcher` 的 9 个事件、`HostedContentChanged`）都已配对（`WidgetShell.xaml.cs:432-460` 订阅，`WidgetWindowBase.Collapse.cs:920/978` 与 `WidgetWindowBase.cs:365` 退订）。
2. 全范围 **0 处 `Task.Run`、0 处 `Interlocked`、1 处 `lock`**（`WidgetShellContentHost` 的 `_disposedContentGate`，锁内只做字典登记、`Dispose()` 在锁外执行，无重入风险）。
3. `async void` 共 6 处：`GroupTitleSwitcher.xaml.cs:1`（`BeginTabHoverSwitch`，有 `try/catch (OperationCanceledException)`）、`Tabs.cs:1`（`TabsView_TabDragCompleted`，`finally` 复位）、`WidgetFeedbackPresenter:2`（两个按钮点击，有 `try/catch/finally`）、`AttachmentTileStrip:2`（**无 try/catch**，见 R19-S5-14）。
4. `GetHashCode` / `Equals` 重写：S5 范围内**无任何重写**（0 命中），不存在哈希一致性问题。

### 1.4 未覆盖空白（诚实声明）

| 文件 | 行数 | 未覆盖原因 | 风险 |
| --- | --- | --- | --- |
| `Controls/WidgetShell.xaml` | 940（读了约 250） | 只读了层级、`x:Name` 全表、`OverlayChromeLayer` 段 | 中：模板内的 `ThemeResource`/绑定细节未逐行核对 |
| `Helpers/WidgetTextShadow.cs` | 844 | 只做了模式扫描 | 中高：点名范围内，未读实现 |
| `Services/Localized.cs` | 338 | 只做了模式扫描 | 中：附加属性 `Localized.*` 的回调与语言切换退订未核对 |
| `Views/ContentWidgetWindow.NativeDragDrop.cs` | 2055 | 未读 | 中：原生拖放与 `ShellRoot_Drop` 的交接未核对 |
| `Views/ContentWidgetWindow.Commands.cs` | 1389 | 未读 | 低（属命令分区） |
| `Controls/WidgetIconCustomizer.xaml.cs` / `WidgetBackgroundCustomizer.xaml.cs` | 260 / 229 | 只做模式扫描（`+=` 7/5，`-=` 0） | 低：均为纯设置面板 |
| `Controls/PinStateIcon.xaml.cs` / `WidgetItemTemplateSelector.cs` / `WidgetCompactPresentation.cs` / `WidgetGroupPresentation.cs` | 42 / 22 / 69 / 65 | 只做模式扫描（`WidgetGroupPresentation` 另读了 45–65） | 低 |

未覆盖不等于无缺陷；上述空白建议在下一轮由对分区 SubAgent 补齐（`WidgetTextShadow` 与 `Localized` 优先）。

---

## 2 缺陷清单

> 编号 `R19-S5-nn`；级别遵循 P0 必然触发且破坏数据/安全/崩溃、P1 现实条件下功能完全失效或数据丢失、P2 边界/竞态/异常路径错误行为或静默失败、P3 死代码/误导/可维护性/理论风险。

### R19-S5-01 · P2 · 置信度 中高 · 内容宿主初始提交失败时回滚漏清壳内容

- **位置**：`src/DeskBox/Controls/WidgetShellContentHost.cs:226-244`（`catch` 块）；对照 `WidgetShellContentHost.cs:202-213`（成功路径）、`WidgetShellContentHost.cs:336-362`（`DisposeContent` 的清理方式）
- **触发**：`CommitPreparedContent` 走 `outgoingContent is null` 分支（窗口首次装载内容 / 内容被清空后重新装载）时，`_setContent(content)` 内部抛出异常。`_setContent` 绑定 `WidgetShell.SetContent`，其执行序为：`DetachHostedContentEvents(旧)` → `_hostedContent = content` → `AttachHostedContentEvents(content)` → `ShellContent = content.View` → **`content.OnCompactStateChanged(_isCollapsed)`** → `NotifyHostedContentViewportSize()`。`OnCompactStateChanged` 是 `IWidgetContent` 的实现方（各 widget content）提供的虚调用，任何实现抛异常都会落到本 catch。
- **影响**：catch 里只做 `CurrentContent = outgoingContent`（= `null`）、`DisposeContentOnce(content)`，**未调用 `_clearContent()`**。此时 `ShellContent` DP 已经指向被 Dispose 内容的 `View`，`_hostedContent` 也仍指向该内容，`DetachHostedContentEvents` 未执行。结果：外壳持续渲染一个已释放内容的视觉树；若该内容在 `Dispose` 里解绑了数据源，后续任何布局/命中测试都会打到一个"空壳视图"，表现为**空白内容区 + 无异常日志**（静默失败）。对比：`DisposeContent()`（336-362）在同类场景下是 `_clearContent()` + `DisposeContentOnce`，`RollbackTransition`（404-410）也显式 `_clearContent()`——只有本分支漏了。
- **根因**：`outgoingContent is null` 分支被当作"没有旧内容可回滚"从而跳过壳层回滚，但 `_setContent` 的副作用（`ShellContent` 赋值）与 `outgoingContent` 是否存在无关。
- **修法**：在 `catch` 内、`DisposeContentOnce(content)` 之前补 `_clearContent()`（幂等；`WidgetShell.ClearContent` 会 `ShellContent = null` 并 `DetachHostedContentEvents`），使两条回滚路径对称。
- **同根位点**：`WidgetShellContentHost.cs:226-244`（唯一）、`WidgetShellContentHost.cs:404-410`（已正确，可作范本）

### R19-S5-02 · P3 · 置信度 高 · 标题栏点击折叠定时器不随卸载释放、不记账

- **位置**：`src/DeskBox/Controls/WidgetShell.xaml.cs:370`（字段）、`5627-5631`（`??= DispatcherQueue.CreateTimer()` + `Tick -=`/`+=` + `Start()`）、`5649`（`StopTitleBarClickCollapse` 内的 `_titleBarClickCollapseTimer?.Stop();`）、`514-526`（`Unloaded` 处理器）
- **触发**：用户在标题身份区单击（`RaiseTitleBarClickCollapse` 的 identity 分支）→ 定时器以 `Win32Helper.GetDoubleClickTime()`（回退 500ms）启动 → 500ms 内窗口被卸载（分组切换导致的隐藏、托盘收起、关闭）。
- **影响**：`Unloaded` 清单里显式释放了 `_compactMarqueeDelayTimer`（`ReleaseCompactMarqueeDelayTimer()` 内含 `Stop()` + `Tick -=` + `RecordTransientUiTimerReleased()`），但**没有**对 `_titleBarClickCollapseTimer` 做同样处置，也没有 `RecordTransientUiTimerCreated/Released` 记账。定时器对象随外壳存活，Tick 在卸载后仍可能触发并抛 `CollapseRequested`，从而对**已隐藏但未关闭**的窗口执行一次用户未意图的折叠并持久化 `Config.IsCollapsed`。
- **已做反向求证（故降为 P3）**：下游有两道真实守卫——① `TitleBarClickCollapseTimer_Tick` 里先判 `CanCollapseFromTitleBarClick`（`WidgetShell.xaml.cs:5595-5601`：`!_isCollapsed && _isCollapseActionAvailable && !_usesSmartCompactBehavior && TitleEditorContent is null`）；② 更外层 `WidgetWindowBase.Collapse.cs:3328` `SetCollapsedState` 首行 `if (!_collapseInitialized || IsClosing || ...) return;`。因此**关闭路径完全无害**，仅"隐藏未关闭"存在理论窗口；现实触发需要用户在 500ms 内同时完成单击 + 隐藏，概率极低。
- **根因**：卸载清理清单是逐条枚举式维护，新增定时器时容易漏项；缺少统一的"外壳拥有的瞬时 UI 定时器"登记机制。
- **修法**：把 `_titleBarClickCollapseTimer` 纳入 `ReleaseCompactMarqueeDelayTimer` 同款协议（`Stop()` + `Tick -=` + 置 null + `RecordTransientUiTimerReleased()`），或抽出 `ReleaseOwnedTransientTimers()` 统一在 `Unloaded` 调用。
- **同根位点**：`WidgetShell.xaml.cs:5627-5631`（创建处未记账）

### R19-S5-03 · P3 · 置信度 高 · `ApplyActionButtonSurface` 参数恒为 false，overlay 分支为死代码并产生无谓分配

- **位置**：`src/DeskBox/Controls/WidgetShell.xaml.cs:4759`（唯一调用点 `ApplyActionButtonSurface(false);`）、`4791-4798`（方法体三元）、`5341-5360`（`CreateOpaqueOverlayButtonBackground/Border`）
- **触发**：每次 `ApplyChromeMode()`（`Loaded`、`ChromeMode` DP 变化、`SetCollapsed` 之后等）执行。
- **影响**：`isOverlay` 恒 `false`，故 `CreateOpaqueOverlayButtonBackground()` / `CreateOpaqueOverlayButtonBorder()` 不可达（死代码，grep 全仓库仅这两处定义）；同时每次调用仍 `new SolidColorBrush(Colors.Transparent)` ×2 并分发给 6 个按钮（`PositionLockButton/SizeLockButton/AddButton/CollapseButton/MoreButton/CloseButton`），属于高频路径上的无谓分配。
- **根因**：overlay 模式改由 `OverlayChromeLayer` 承载后，按钮表面的 overlay 造型被废弃，但方法签名与分支未清理。
- **修法**：删除 `isOverlay` 参数与两个 `CreateOpaqueOverlay*` 方法，或提升为 `static readonly` 共享透明画刷。
- **同根位点**：`WidgetShell.xaml.cs:4743-4751`（overlay 分支同样把 `RightActionButtons.Opacity/IsHitTestVisible` 写在一个已 `Collapsed` 的父级上，见 §3.2）

### R19-S5-04 · P3 · 置信度 高 · 两个 `static readonly` 画刷字段零引用，且属跨实例共享可变画刷反模式

- **位置**：`src/DeskBox/Controls/WidgetShell.xaml.cs:3483-3485`
  ```
  private static readonly Brush s_fullBleedTitleBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
  private static readonly Brush s_fullBleedSummaryBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC,0xFF,0xFF,0xFF));
  ```
- **触发**：不触发（死字段）。
- **影响**：`Select-String` 全仓库只命中定义行本身，无任何读取点。误导后续维护者以为全出血标题配色由此驱动；且 `SolidColorBrush` 是可变 `DependencyObject`，若将来被直接赋给多个实例的 `Foreground`，会因跨实例共享而出现"改一处全变"的隐蔽缺陷。
- **根因**：配色逻辑迁移到 `ApplyFullBleedOverlayTheme()` 后字段未删。
- **修法**：删除两个字段；如确需常量色，改用 `Windows.UI.Color` 静态只读字段，在用时 `new SolidColorBrush(...)`。
- **同根位点**：`WidgetShell.xaml.cs:3491-3517`（`ApplyFullBleedOverlayTheme` 已是唯一配色入口）

### R19-S5-05 · P3 · 置信度 高 · `CapsuleChrome` 永久不可见，却每次都被赋主题画刷

- **位置**：`src/DeskBox/Controls/WidgetGroupTitleSwitcher.Interaction.cs:931-937`；元素定义 `src/DeskBox/Controls/WidgetGroupTitleSwitcher.xaml:97`（`x:Name="CapsuleChrome"`）
- **触发**：`UpdateInteractionChrome()` 每次执行（指针进入/离开标题交互区、选择器按下等）。
- **影响**：`CapsuleChrome.Opacity = 0;` 是无条件赋值（同方法内 `targetSurfaceOpacity` 只作用于 `TitleInteractionChrome`），且 XAML 定义本身 `Opacity="0"`；`Select-String` 显示 `CapsuleChrome` 在全仓库只有"定义 + 赋 Background + 赋 Opacity=0"三处引用。因此 `ResolveThemeBrush("SubtleFillColorTertiaryBrush"/"SubtleFillColorSecondaryBrush")` 的解析结果**永远不会被看到**，每次交互都在做一次字典查找 + 可能的 `new SolidColorBrush`。
- **根因**：胶囊视觉被 `TitleInteractionChrome` 取代后，旧元素与配色分支残留。
- **修法**：删除 `CapsuleChrome` 元素及其赋值，或恢复为有意义的可见状态（若设计上需要胶囊高亮，应改为对 `TitleInteractionChrome` 的 `CornerRadius`/`Background` 表达）。
- **同根位点**：`WidgetGroupTitleSwitcher.xaml:97`（元素定义）

### R19-S5-06 · P3 · 置信度 中 · `_interactionChromeStoryboard` 缺少 `Completed` 收口

- **位置**：`src/DeskBox/Controls/WidgetGroupTitleSwitcher.Interaction.cs:924-952`（`UpdateInteractionChrome`），字段 `:27`，清理 `:417`/`:926`
- **触发**：`animationsEnabled && XamlRoot is not null` 时每次构建新 `Storyboard` 并赋给 `_interactionChromeStoryboard`。
- **影响**：同类 4 个 storyboard（`_wheelFeedbackStoryboard` :346、`_scrollSurfaceStoryboard` :459、`_boundaryReboundStoryboard` :548、`_identityStoryboard` :919）都注册了 `Completed` 处理器并在完成时清字段；只有本槽没有。动画（`FillBehavior` 默认 HoldEnd）结束后字段仍指向已完成的 storyboard，下一次 `StopAndClearStoryboard` 会把它 Stop 掉——被 HoldEnd 覆盖的目标值瞬间回落到 base 值，形成一次亚帧级闪烁；同时"谁在驱动 `TitleInteractionChrome.Opacity`"缺少明确的完成点，后续排障困难。
- **根因**：该槽是从更早的"直接赋值"实现迁移到 storyboard 时补的，未纳入统一的 `Completed` 收口约定。
- **修法**：补 `storyboard.Completed += ...`（`-=` → `Stop()` → `Children.Clear()` → `ReferenceEquals` 守卫清字段），与 `WidgetShell.StoryboardSlot` 的收口写法一致。
- **同根位点**：`Interaction.cs:346-359`、`459-490`、`548-578`、`919-921`（正确范本）

### R19-S5-07 · P3 · 置信度 中 · `QueueCompactActionRegionRefreshAfterExit` 无 `IsLoaded` / 代际守卫

- **位置**：`src/DeskBox/Controls/WidgetShell.xaml.cs:5203-5215`（定义），调用点 `4953`、`5018`、`5070`
- **触发**：紧凑态下指针离开文本/操作区时调用，`DispatcherQueue.TryEnqueue` 延迟刷新一次操作区状态；回调体依次执行 `UpdateCompactInteractionRegionHighlights()` → `UpdateCompactActionRegionState()` → `ApplyCompactActionVisibility()` → `if (!IsPointerOverCompactActionRegion()) QueueCompactMarquee(650);`
- **影响**：排队的回调执行时不校验 `IsLoaded`，也不校验代际（对比同文件 `QueueCompactTextViewportWidths` 用 `_compactTextViewportUpdateQueued` 单飞、`More` 菜单用 `_moreMenuPointerCaptureVersion` 代际）。若窗口在排队与执行之间被卸载/折叠切换，回调仍会读 `IsPointerOverCompactActionRegion()` 并可能把 `CompactActionHost.IsHitTestVisible` 写成 `true`，让一个已隐藏的紧凑操作区保持可命中。
- **根因**：轻量刷新路径省略了守卫，与同文件其他 `TryEnqueue` 路径的约定不一致。
- **修法**：回调首行加 `if (!IsLoaded) return;`，并按需加 `_compactInteractionGeneration` 代际比对。
- **同根位点**：`WidgetShell.xaml.cs:2948-2967`（同文件已带守卫的范本）

### R19-S5-08 · P3 · 置信度 高 · `ApplyCompactLiveState` 中恒假三元分支

- **位置**：`src/DeskBox/Controls/WidgetShell.xaml.cs:3255`
  ```
  CompactLiveProgress.Opacity = isAttention ? 1 : (isPlaying ? (isFullBleed ? 0.95 : 0.7) : 0.4);
  ```
- **触发**：紧凑态音乐/进度表现刷新。
- **影响**：该语句位于 `else`（即 `isPlaying == false`）分支内，故 `isPlaying ? ... : 0.4` 的三元恒取 `0.4`，`isFullBleed` 判断为死代码。读者会误以为"暂停态仍有全出血/普通两档透明度"。
- **根因**：从"播放/暂停统一赋值"重构为分支内赋值时未化简表达式。
- **修法**：直接写 `CompactLiveProgress.Opacity = isAttention ? 1 : 0.4;`。
- **同根位点**：`WidgetShell.xaml.cs:3251`（同方法内正常分支，可对照）

### R19-S5-09 · P3 · 置信度 中 · 拖拽手柄移动判定硬编码阈值，绕过具名常量

- **位置**：`src/DeskBox/Controls/WidgetShell.xaml.cs:5711-5734`（`OverlayDragHandle_PointerMoved`，判定用字面量 `25`）；具名常量 `WidgetShell.xaml.cs:119`（`private const double TitleBarClickDragThresholdSquared = 25;`），在标题栏点击路径 `:5572` 正确使用
- **触发**：overlay 拖拽手柄按下后移动。
- **影响**：同一"拖拽判定距离"在两处分别表达（一处常量、一处字面量），调参时会漂移；且字面量 `25` 是**平方**阈值，语义不自明，易被后人误改为 `5`。
- **根因**：手柄路径先于常量抽取实现，后续未回填。
- **修法**：改用 `TitleBarClickDragThresholdSquared`（或抽 `OverlayDragThresholdSquared` 并注明是平方值）。
- **同根位点**：`WidgetShell.xaml.cs:5572`（正确用法）

### R19-S5-10 · P3 · 置信度 中 · 高频悬停路径用 `App.Log` 打印控件标题文本

- **位置**：`src/DeskBox/Controls/WidgetShell.xaml.cs:5095`
  ```
  App.Log($"[HoverDiag] title-overlay {(show ? "show" : "hide")} title='{CompactTitleText.Text}'");
  ```
- **触发**：每次标题悬停背景显隐（`AnimateTextHoverBackground`），即每次指针进出标题文本区。
- **影响**：`App.Log`（`src/DeskBox/App.xaml.cs:861-878`）不是 Verbose——它格式化字符串、`Interlocked.Increment` 计数、入队并 `Release()` 唤醒后台写盘 worker，属真实 I/O 成本；同时把用户可见的 widget 标题文本写进日志文件（轻度隐私面）。同文件已存在 `App.LogVerbose`（`App.xaml.cs:881`）与 `[DragCue]` 等 Verbose 用法，本处属降级遗漏。
- **根因**：诊断期临时日志未按"高频 → Verbose"约定归档。
- **修法**：改为 `App.LogVerbose`，并去掉 `title='...'` 的原文输出（或仅在 `#if DEBUG` 下输出）。
- **同根位点**：`WidgetShell.xaml.cs:4446/4456`（同文件 Verbose 范本）

### R19-S5-11 · P3 · 置信度 中 · 两处 `DispatcherQueueTimer` 未做 `Tick` 解除与生命周期记账

- **位置**：`src/DeskBox/Controls/WidgetGroupTitleSwitcher.Tabs.cs:616`（`ObserveDragHoverSwitch` 内 `DispatcherQueueTimer timer = DispatcherQueue.CreateTimer();`）、`:724`（`_dragHoverSwitchTimer?.Stop()`）；`src/DeskBox/Controls/WidgetGroupTitleSwitcher.Interaction.cs:400-410`（`CreateWheelFeedbackFallbackTimer`，`:408` `timer.Stop()`）
- **触发**：文件拖拽悬停（每次停留重新建 timer）、滚轮反馈超时回退（每次滚轮）。
- **影响**：① 两处都只 `Stop()`，从不 `Tick -=`；`ObserveDragHoverSwitch` 还是"每次停留新建 timer"，旧 timer 与其 lambda（捕获 `this`）一起被丢弃，不构成长期泄漏但会产生稳态垃圾；② 两处都没有 `PerformanceLogger.RecordTransientUiTimerCreated/Released()` 记账，而 `WidgetShell` 的跑马灯延迟定时器是**有**记账的（`WidgetShell.xaml.cs:4073` 的 `RecordTransientUiTimerCreated()` 与 `:4248` 的 `RecordTransientUiTimerReleased()`），导致性能统计口径不一致，排查"定时器未释放"类问题时这两处是盲区。
- **根因**：`WidgetGroupTitleSwitcher` 的定时器路径早于记账机制引入。
- **修法**：统一改为"字段 + 幂等创建 + `Tick -=` + 记账"的模板（可直接照抄 `WidgetShell.ReleaseCompactMarqueeDelayTimer`）。
- **同根位点**：`WidgetShell.xaml.cs:4073` / `:4248`（`RecordTransientUiTimerCreated/Released` 的范本）

### R19-S5-12 · P3 · 置信度 中 · `SetTabForegroundColors` 依赖硬类型转换与索引器，契约脆弱

- **位置**：`src/DeskBox/Controls/WidgetGroupTitleSwitcher.Tabs.cs:45-70`（`((SolidColorBrush)resources[key]).Color = color;`），唯一调用点 `src/DeskBox/Controls/WidgetShell.xaml.cs:1026`；资源定义 `src/DeskBox/Controls/WidgetGroupTitleSwitcher.xaml:234-259`
- **触发**：外观刷新（主题/强调色/前景设置变化）时调用。
- **影响**：`resources[key]` 若键缺失抛 `KeyNotFoundException`、若值不是 `SolidColorBrush` 抛 `InvalidCastException`，两者都会从 UI 线程的外观刷新路径逸出（调用链上未见 try/catch），直接表现为崩溃。
- **已做反向求证（故降为 P3）**：逐个核对了 10 个被写入的键——`TabViewItemHeaderForeground{Selected,PointerOver,Pressed,Disabled}`、`TabViewScrollButtonForeground{PointerOver,Pressed,Disabled}` 等——**全部**在 `WidgetGroupTitleSwitcher.xaml:251-259` 的 `ThemeDictionaries/Default` 中以 `SolidColorBrush` 定义，且 `ThemeDictionaries["Default"]` 必然存在（XAML 显式定义）。故**当前无故障**，仅属"资源键名一变就崩"的隐性耦合。
- **根因**：用"字符串键 + 硬转"修改 WinUI 原生控件模板资源，缺少存在性/类型校验。
- **修法**：`if (resources.TryGetValue(key, out object? v) && v is SolidColorBrush brush) brush.Color = color;`，并对缺失键走 `App.LogVerbose` 记录。
- **同根位点**：`Tabs.cs:63-69`（`SetColor` 局部函数）

### R19-S5-13 · P3 · 置信度 中 · `DisposeContent` 对过渡中的 outgoing 内容不调用 `OnDeactivated`

- **位置**：`src/DeskBox/Controls/WidgetShellContentHost.cs:354-362`（`DisposeContent`）；对照 `:202`（提交时对 outgoing 调 `OnDeactivated`）、`:438`（回滚时对 incoming 调 `OnDeactivated`）
- **触发**：内容过渡进行中窗口关闭（`ContentWidgetWindow.xaml.cs:1552` 调用 `_contentHost.DisposeContent()`）。
- **影响**：`DisposeContent` 对 `CurrentContent` 走 `OnWindowVisibilityChanged(false)` + `OnDeactivated()`（354-355），对 `activeTransition.OutgoingContent` 只走 `OnWindowVisibilityChanged(false)`（360）。同一生命周期钩子在三条路径上语义不一致；若某内容的 `OnDeactivated` 承担"停止订阅/暂停计时"职责（而 `Dispose` 只做释放），过渡中的旧内容会在被 Dispose 前少一次失活通知。当前无内容因此崩溃（`Dispose` 通常已覆盖），属协议不一致。
- **根因**：`DisposeContent` 为"必须绝不抛"的收尾路径，作者刻意压缩了对 outgoing 的调用面。
- **修法**：在 `:360` 后补 `outgoingContent.OnDeactivated();`（并保持 try/catch 包裹）。
- **同根位点**：`:438`（incoming 的处理已含 `OnDeactivated`，可作范本）

### R19-S5-14 · P3 · 置信度 中 · `AttachmentTileStrip` 两个 `async void` 无异常兜底

- **位置**：`src/DeskBox/Controls/AttachmentTileStrip.xaml.cs`（`AttachmentTile_Loaded`、`AttachmentTile_DataContextChanged`，均 `private async void` + `await EnsureThumbnailAsync(...)`；全文件 `catch` 计数 = 0）
- **触发**：附件磁贴加载/`DataContext` 变更时缩略图生成抛异常（文件被删、解码失败、`TodoAttachmentViewModel` 内部未捕获）。
- **影响**：`async void` 的异常直接进入 `SynchronizationContext` → 未处理异常处理器，UI 线程崩溃或全局错误上报；且 `DataContextChanged` 在虚拟化复用时会高频触发。
- **根因**：把"缩略图尽力而为"的调用写成了裸 `async void`，依赖被调方自吞异常。
- **修法**：包 `try/catch`，`catch (Exception ex)` 记 `App.LogVerbose($"[AttachmentTile] thumbnail failed: {ex.Message}")`。
- **同根位点**：`WidgetFeedbackPresenter.xaml.cs` 两个 `async void`（已正确 try/catch，可作范本）

### R19-S5-15 · P3 · 置信度 低 · `WidgetFeedbackPresenter` 淡出动画 `Completed` 不解除且无代际守卫

- **位置**：`src/DeskBox/Controls/WidgetFeedbackPresenter.xaml.cs`（`AnimateOut` 内 `storyboard.Completed += (_,_) => FinishHide();`，全文件 `-=` 计数 = 0）
- **触发**：`Show` → `AnimateIn` 未完成时再次 `Show`/`Clear` → `AnimateOut`。
- **影响**：两条 `Storyboard` 同时驱动 `FeedbackSurface.Opacity`，后启动者胜；`AnimateIn` 的 `Completed`（若有）与 `AnimateOut` 的 `FinishHide()` 可能交错，导致提示条在应当隐藏时短暂可见。`storyboard` 无字段引用，随 GC 回收，不构成泄漏。
- **根因**：入场/出场动画各自独立，缺少"当前动画代际"约束（同类问题在 `WidgetShell` 用 `StoryboardSlot` + `IsActiveFor` 解决）。
- **修法**：加 `long _animationGeneration`，`FinishHide` 前比对；或统一用单槽 `StoryboardSlot` 复用。
- **同根位点**：`WidgetShell.xaml.cs:46-115`（`StoryboardSlot` 范本）

---

## 3 观察项（不计立案）

### 3.1 Overlay/Hidden 模式下 `ShowHoverButtons` 设置不生效（需产品意图确认）
`ApplyActionButtonVisibility()`（`WidgetShell.xaml.cs:4757-4766`）是唯一读取 `ShowHoverButtons` 的地方，而它只在 `usesOverlay == false` 分支被调用（`:4748-4751`）。Overlay/Hidden 模式下 `TitleBarGrid.Visibility = Collapsed`（`:4726`），六个动作按钮（`RightActionButtons` 及其 `HoverActionButtons`）整棵子树不可见、不可命中；悬停路径 `SetOverlayChromeVisible`（`:4768-4784`）只调 `OverlayDragHandle` 与 `OverlayIdentityHost`，**不会**展开 `TitleBarGrid`。而 `WidgetContentFactory.cs:76/90/110/137` 显示 Music/Weather/SystemMonitor/Glance 等 Display 类 widget 的 `DefaultChromeMode` 就是 `Overlay`。
结论：**从代码看这是"Floating（悬浮）"风格的既定设计**（chrome 隐藏、动作走右键上下文菜单 `ContentWidgetShell_RightTapped` → `HostContextMenuOpening`），不是缺陷；但设置页的"显示悬停按钮"开关对这些 widget 无任何效果，属**用户可感知的语义落差**。建议由产品确认是否需要在 Overlay 模式下提供等价入口（例如悬停时浮出小尺寸动作簇），否则应在设置项说明中排除 Overlay 模式。

### 3.2 Overlay 分支对已折叠父级写 `Opacity`/`IsHitTestVisible`
`WidgetShell.xaml.cs:4745-4746` 在 `TitleBarGrid` 已 `Collapsed` 的前提下仍写 `RightActionButtons.Opacity = 0; IsHitTestVisible = false;`；`SetOverlayChromeVisible` 的 `!animateButtons` 分支（`:4777-4783`）同样。二者都是无效写，且与 `ApplyActionButtonVisibility` 的语义重叠——是 R19-S5-03 的同根表现。

### 3.3 `WidgetTitleIcon` 每次 DP 变化全量重建视觉
`WidgetTitleIcon.xaml.cs` 8 个 DP 共享 `OnAppearancePropertyChanged` → `UpdateVisualState()` → `ApplyVisualState()`，后者先折叠 7 个宿主、`new SolidColorBrush(Colors.Transparent)`（≥1 次分配），mono 模式再 `new SolidColorBrush(accent)` 1–2 次，然后重设 `Width/Height/MinWidth/Padding/BorderThickness/CornerRadius`。`WidgetShell.SetCompactPresentation` 的 live-text 快速路径每 tick 写 `CompactTitleIcon.LabelText`，即每秒触发一次全量重建。属可接受但可优化的抖动，建议后续加"仅 LabelText 变化"的轻量分支。

### 3.4 `WidgetShell` 无 `_isDisposed`，`ResumeVisualActivity()` 只校验 `IsLoaded`
`ReleaseOwnedCompositionResources()`（`WidgetShell.CompositionResources.cs`）会永久 `Dispose()` `_compositionResources`，此后任何模板取值都会 `ObjectDisposedException`（`WidgetCompositionResources` 每个取值方法首行 `ObjectDisposedException.ThrowIf`）。`ResumeVisualActivity()`（`WidgetShell.xaml.cs:529-545`）只查 `IsLoaded`，不查资源是否已释放。当前唯一释放点是 `WidgetWindowBase.CleanupBase()`（关闭路径，之后不会再 Resume），故**未找到现实触发路径**；但这是"资源已死、活动门仍可开"的结构性缺口，建议加 `_isCompositionReleased` 门。

### 3.5 `TabsView_TabDragCompleted` 的 `await request.Completion` 无超时
`WidgetGroupTitleSwitcher.Tabs.cs` 的 `async void TabsView_TabDragCompleted` 等待重排请求完成，`_isSavingTabOrder` 在 `finally` 复位。**已求证**：`WidgetGroupPresentation.cs:45-65` 的 `WidgetGroupReorderEventArgs` 用 `TaskCompletionSource<bool>(RunContinuationsAsynchronously)` + `Complete(bool)`；唯一订阅者 `WidgetWindowBase.Grouping.cs:657-687` 在 `finally` 里 `e.Complete(succeeded)`；`WidgetShell.xaml.cs:448-454`（`if (GroupMemberReorderRequested is { } handler) ... else e.Complete(false)`）在无订阅者时也会收口。故**不会永久挂起**（排除立案）。残余风险：若订阅者内部同步阻塞（如 `MessageDialog` 模态），`IsTabInteractionBusy` 期间 `SynchronizeTabs` 会被跳过，标签页列表短暂不同步。建议后续加 `WaitAsync(TimeSpan.FromSeconds(2))` 兜底。

### 3.6 卸载清理清单是"枚举式维护"
`WidgetShell` 的 `Unloaded`（`:514-526`）逐条列出 9 项清理，`WidgetWindowBase.CleanupBase()`（`:354-386`）逐条列出 30+ 项。这类清单每次新增资源都要人工回填，R19-S5-02 正是漏项产物。建议改为"资源登记表 + 统一 `ReleaseOwned*()`"模式，并用单元测试断言"创建/释放计数配平"（`PerformanceLogger` 已有 `RecordTransientUiTimerCreated/Released` 与 `RecordOwnedCompositionResourceCreated/Released` 计数，可复用）。

### 3.7 `WidgetGroupTitleSwitcher` 的 4 个 storyboard 收口写法不一致
`_wheelFeedbackStoryboard`/`_scrollSurfaceStoryboard`/`_boundaryReboundStoryboard`/`_identityStoryboard` 均有 `Completed` 处理器且写法统一（`-=` → `Stop()` → `Children.Clear()` → `ReferenceEquals` 守卫），但字段清理时机略有差异（部分在 `StopAndClearStoryboard(ref ...)` 统一处理，部分在处理器内单独清）。功能等价，属可维护性观察。

---

## 4 契约与架构隐患

### 4.1 现存契约隐患

1. **内容所有权的"回滚对称性"未成文**：`WidgetShellContentHost` 有三条回滚路径（提交失败、`RollbackTransition`、`DisposeContent`），只有前两条/第三条各自成对，`outgoingContent is null` 分支缺失（R19-S5-01）。建议在 `docs/architecture/current_architecture.md` 补一节"内容生命周期：三条路径必须都执行 `_clearContent()` 或 `_rollbackTransition()`"，并在 `WidgetShellContentHost` 顶部写注释。
2. **`IWidgetContent` 生命周期钩子的调用矩阵未文档化**：`OnActivated` / `OnDeactivated` / `OnWindowVisibilityChanged` / `OnWindowRevealCompleted` / `OnWindowLongHidden` 在 8 处被调用（`WidgetShellContentHost.cs:202/216/233/300-320/354-360/405/437-444`，`ContentWidgetWindow.ContentSwitching.cs:199/217`），组合规则（谁在什么可见性状态下收到哪个钩子）只能靠读代码推断，R19-S5-13 即由此产生。建议补一张矩阵表。
3. **"高频路径禁用 `App.Log`"未成文**：`App.Log` 是排队落盘的，`App.LogVerbose` 才是可关闭的调试通道；当前 `WidgetShell` 内既有 Verbose 用法也有非 Verbose 高频用法（R19-S5-10）。
4. **`static readonly Brush` 反模式无护栏**：`SolidColorBrush` 是可变 `DependencyObject`，跨实例共享会串色（R19-S5-04 目前是死字段，未成灾）。
5. **外观刷新路径对 WinUI 模板资源的"字符串键 + 硬转"依赖**（R19-S5-12）：键名由 `WidgetGroupTitleSwitcher.xaml` 私有 `ThemeDictionaries` 提供，任何 WinUI 控件模板升级或键名重命名都会变成运行时崩溃，且无测试覆盖。

### 4.2 已排除候选（反向求证后不计立案）

| # | 候选假设（初始级别） | 推翻依据 | 结论 |
| --- | --- | --- | --- |
| E1 | 内容切换取消时 `SetContentTransitionVisuals(incomingVisible:false)` 会让新内容永久 `Opacity=0` 且不可点击（P1） | `ContentWidgetSwitchTransition.CompleteAsync` 的 `catch` 必调 `_hostTransition.Rollback()` → `WidgetShellContentHost.RollbackTransition` → `WidgetShell.RollbackContentTransition` → `CompleteContentTransition()` → `ResetContentTransitionVisuals()`（`Opacity=1`、`IsHitTestVisible=true`），异常路径也复位 | 排除 |
| E2 | `OverlayDragHandle_PointerReleased` 先抛 `DragHandlePointerReleased` 再 `EndDragHandlePress`，导致 `PointerCaptureLost` 二次通知，引发重复结束拖拽（P2） | `WidgetWindowBase.Interaction.cs:504` `EndWindowDragCore` 首行 `if (!IsDragging) return;`，`:802` `DragPointerCaptureLostCore` 同构；第二次通知被状态门挡住，无副作用 | 排除 |
| E3 | `TabsView_TabDragCompleted` 的 `await request.Completion` 无超时，订阅者不 Complete 会让 `_isSavingTabOrder` 永久为真、标签页停止重建（P1） | 三处 `Complete` 保证：`WidgetShell.xaml.cs:448-454` 无订阅者时 `e.Complete(false)`；`WidgetWindowBase.Grouping.cs:657-687` 在 `finally` 里 `e.Complete(succeeded)`；`WidgetGroupPresentation.cs:45-65` 的 `TaskCompletionSource` 只暴露 `Complete(bool)` | 排除（降为 §3.5 观察） |
| E4 | `_titleBarClickCollapseTimer` 在窗口关闭后仍触发 `CollapseRequested`，会对已删除 widget 写折叠状态（P2） | `SetCollapsedState` 首行 `if (!_collapseInitialized || IsClosing || ...) return;`（`WidgetWindowBase.Collapse.cs:3328`）；`TitleBarClickCollapseTimer_Tick` 另有 `CanCollapseFromTitleBarClick` 四重门 | 降为 P3（R19-S5-02） |
| E5 | `SetTabForegroundColors` 的硬转会在高对比度/主题切换时抛 `InvalidCastException` 导致崩溃（P1） | 10 个被写键在 `WidgetGroupTitleSwitcher.xaml:251-259` 的 `Default` 字典中**全部**以 `SolidColorBrush` 定义；`ThemeDictionaries["Default"]` 由 XAML 显式提供，`resources[key]` 不会缺失 | 降为 P3（R19-S5-12） |
| E6 | `ApplyActionButtonSurface` 的 overlay 分支意味着 overlay 模式下按钮表面应不透明，当前恒 false 是功能缺失（P2） | overlay 模式下 `TitleBarGrid` 整棵子树 `Collapsed`（`:4726`），按钮本就不可见；不透明表面仅用于"悬浮"风格之外的场景 | 排除（死代码 P3，R19-S5-03） |

---

## 5 统计

| 级别 | 数量 | 编号 |
| --- | --- | --- |
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 1 | R19-S5-01 |
| P3 | 14 | R19-S5-02 … R19-S5-15 |
| **合计立案** | **15** | |
| 观察项（§3） | 7 | 3.1 … 3.7 |
| 已排除候选（§4.2） | 6 | E1 … E6 |

按主题分布：内容宿主协议 2（01、13）；死代码/死字段 4（03、04、05、08）；定时器/生命周期 3（02、07、11）；诊断与常量 2（09、10）；异常兜底/动画收口 2（14、15）；资源契约 1（12）；storyboard 收口 1（06）。

取证方式：全部条目均给出 `文件:行`，并可用 §6 的单行命令复核；每条 P2/P3 均记录了"反向求证"过程（§2 条目内 + §4.2）。

---

## 6 复核命令

在 `E:\DeskBox\src\DeskBox` 下用 PowerShell 执行（只读，不触发构建）：

```powershell
# R19-S5-01 内容宿主初始提交回滚分支（观察 catch 内只有 CurrentContent= / DisposeContentOnce，无 _clearContent）
Select-String -Path "Controls\WidgetShellContentHost.cs" -Pattern "_clearContent|_rollbackTransition|DisposeContentOnce" | Format-Table LineNumber, Line -AutoSize
Get-Content "Controls\WidgetShellContentHost.cs" | Select-Object -Skip 203 -First 42

# R19-S5-02 标题栏折叠定时器：全位点（应只见创建/Stop，不见 Unloaded 释放与记账）
Select-String -Path "Controls\WidgetShell.xaml.cs" -Pattern "_titleBarClickCollapseTimer|RecordTransientUiTimer" | Format-Table LineNumber, Line -AutoSize
Get-Content "Controls\WidgetShell.xaml.cs" | Select-Object -Skip 513 -First 13   # Unloaded 清理清单

# R19-S5-03 恒 false 调用点 + 死方法
Select-String -Path "Controls\WidgetShell.xaml.cs" -Pattern "ApplyActionButtonSurface|CreateOpaqueOverlayButton" | Format-Table LineNumber, Line -AutoSize

# R19-S5-04 零引用静态画刷（应只命中 3483/3484 定义行）
Get-ChildItem -Recurse -Include *.cs | Select-String -Pattern "s_fullBleedTitleBrush|s_fullBleedSummaryBrush" | Format-Table Filename, LineNumber, Line -AutoSize

# R19-S5-05 CapsuleChrome 全引用（应只见定义 + Background + Opacity=0）
Select-String -Path "Controls\WidgetGroupTitleSwitcher.*.cs","Controls\WidgetGroupTitleSwitcher.xaml" -Pattern "CapsuleChrome" | Format-Table Filename, LineNumber, Line -AutoSize

# R19-S5-06 交互 chrome storyboard 无 Completed 收口（对比其余 4 个均有）
Select-String -Path "Controls\WidgetGroupTitleSwitcher.Interaction.cs" -Pattern "_interactionChromeStoryboard|Completed \+=" | Format-Table LineNumber, Line -AutoSize

# R19-S5-07 队列刷新无 IsLoaded 守卫
Select-String -Path "Controls\WidgetShell.xaml.cs" -Pattern "QueueCompactActionRegionRefreshAfterExit" | Format-Table LineNumber, Line -AutoSize
Get-Content "Controls\WidgetShell.xaml.cs" | Select-Object -Skip 5202 -First 14

# R19-S5-08 恒假三元
Get-Content "Controls\WidgetShell.xaml.cs" | Select-Object -Skip 3249 -First 8

# R19-S5-09 硬编码 25 vs 具名常量
Select-String -Path "Controls\WidgetShell.xaml.cs" -Pattern "TitleBarClickDragThresholdSquared" | Format-Table LineNumber, Line -AutoSize
Get-Content "Controls\WidgetShell.xaml.cs" | Select-Object -Skip 5710 -First 26

# R19-S5-10 高频 App.Log
Select-String -Path "Controls\WidgetShell.xaml.cs" -Pattern "\[HoverDiag\]" | Format-Table LineNumber, Line -AutoSize
Select-String -Path "App.xaml.cs" -Pattern "public static void Log" | Format-Table LineNumber, Line -AutoSize

# R19-S5-11 timer 创建点与 Tick 记账
Select-String -Path "Controls\WidgetGroupTitleSwitcher.Tabs.cs","Controls\WidgetGroupTitleSwitcher.Interaction.cs" -Pattern "CreateTimer|RecordTransientUiTimer|Tick \+=" | Format-Table Filename, LineNumber, Line -AutoSize

# R19-S5-12 硬转与键定义
Get-Content "Controls\WidgetGroupTitleSwitcher.Tabs.cs" | Select-Object -Skip 44 -First 27
Select-String -Path "Controls\WidgetGroupTitleSwitcher.xaml" -Pattern "TabViewItemHeaderForeground|TabViewScrollButtonForeground" | Format-Table LineNumber, Line -AutoSize

# R19-S5-13 DisposeContent 对 outgoing 少一次 OnDeactivated
Get-Content "Controls\WidgetShellContentHost.cs" | Select-Object -Skip 335 -First 30
Select-String -Path "Controls\WidgetShellContentHost.cs" -Pattern "OnDeactivated" | Format-Table LineNumber, Line -AutoSize

# R19-S5-14 裸 async void（catch 计数应为 0）
Select-String -Path "Controls\AttachmentTileStrip.xaml.cs" -Pattern "async void|catch" | Format-Table LineNumber, Line -AutoSize

# R19-S5-15 反馈条动画 Completed 不解除
Select-String -Path "Controls\WidgetFeedbackPresenter.xaml.cs" -Pattern "Completed|AnimateOut|FinishHide" | Format-Table LineNumber, Line -AutoSize

# 全域模式扫描（复现 §1.3 矩阵）
foreach ($f in @("Controls\WidgetShell.xaml.cs","Controls\WidgetShellContentHost.cs","Controls\WidgetGroupTitleSwitcher.Tabs.cs")) {
  $c = Get-Content $f
  "{0}: lines={1} asyncvoid={2} discard={3} catch={4}" -f $f,$c.Count,($c|Select-String 'async void').Count,($c|Select-String '[^a-zA-Z_]_ = ').Count,($c|Select-String '\bcatch\b').Count
}
```

---

## 7 自评

**覆盖**：S5 点名文件里，`WidgetShell.xaml.cs`（5904）、`WidgetShellContentHost.cs`、`WidgetGroupTitleSwitcher` 三文件（3260）、`WidgetTitleIcon`、`WidgetFeedbackPresenter`、`AttachmentTileStrip`、`WidgetInlineEditor`、`CenteredWrapPanel`、`WidgetShell.CompositionResources`、`WidgetCompositionResources`、`WidgetDangerActionStyle` 均为**全文通读**；`ContentWidgetWindow` 相关 partial、`WidgetWindowBase` 三 partial 为定向深读（约 1,300 行）。精读合计约 11,900 行，满足 ≥10,000 行要求。未覆盖项已在 §1.4 明确列出（`WidgetTextShadow.cs`、`Localized.cs`、`ContentWidgetWindow.NativeDragDrop.cs`、`WidgetShell.xaml` 模板细节）。

**结论强度**：主干协议（内容三重门、过渡视觉复位、`StoryboardSlot`、紧凑指针标志复位、`CleanupBase` 顺序）经反向求证后**未发现 P0/P1**，这与我最初的三个高危假设相反——推翻依据全部落在下游真实守卫代码上（§4.2 E1/E2/E3），说明这几处历史缺陷已被修复并有守卫覆盖。唯一 P2 是异常路径上的**回滚不对称**，不是常态路径问题。

**置信度**：R19-S5-01 为"中高"——代码结构确凿（两条回滚路径写法对比明确），但触发依赖某个 `IWidgetContent.OnCompactStateChanged` 抛异常，我未逐一遍历 8 个内容实现去证明"至少有一个会抛"，故未升级为 P1。R19-S5-02/03/04/05/08 为"高"（纯静态可判定）；R19-S5-06/07/09/10/11/12/13/14 为"中"（存在但影响面依赖运行期条件）；R19-S5-15 为"低"（视觉竞态，无数据影响）。

**局限**：① 纯静态审查无法证明 `OnCompactStateChanged` 的实际异常率，也无法观测定时器在卸载后的真实 Tick 时序；② 未读 `docs/quality/**`（按约束），因此**无法与既有台账去重**——若 `_titleBarClickCollapseTimer`、`CapsuleChrome`、`s_fullBleed*Brush` 已被历史轮次立案，本报告应视为"复核仍存在"而非"新发现"；③ `WidgetTextShadow.cs`（844 行）与 `Localized.cs`（338 行）在点名范围内但只做了模式扫描，建议下一轮补读——二者分别涉及阴影合成的资源生命周期与附加属性的语言切换退订，是剩余风险最高的两块空白。
