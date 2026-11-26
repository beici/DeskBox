# Round 21 · S6 段专项审查报告 — WidgetContents

- 审查对象：`src/DeskBox/Controls/WidgetContents/`（73 文件 / 42,063 行）+ `src/DeskBox/Views/StackPopoverHostWindow.cs`、`src/DeskBox/Views/StackPopoverInlineRenameWindow.cs`、`src/DeskBox/Services/StackPopoverLayoutCalculator.cs`
- 审查方式：纯静态（`read` + `Select-String` / `Get-Content` / `Get-ChildItem`），未运行应用、未构建、未执行任何脚本或测试
- 基线：`git HEAD = 61213206`；工作树另有与 S6 无关的 docs/evidence 删除与 `AGENTS.md` 修改
- 代码基线与 R20 一致：R20 记录 42,049 行，本轮 `[System.IO.File]::ReadAllLines` 口径 42,063 行（差异为行尾统计口径，无重构漂移）

---

## §0 摘要

本轮 S6 段**未发现 P0 / P1**。这不是因为代码没有异常路径，而是因为两条全局兜底把"崩溃类"缺陷降级了：

1. `src/DeskBox/App.xaml.cs:7004-7018` 的 `OnUnhandledException` 第一句就是 `e.Handled = true;`，XAML 调度器上的未处理异常（含 `async void` 事件处理器的续体）**只记日志、不终止进程**；
2. `src/DeskBox/App.xaml.cs:7030-7034` 的 `TaskScheduler.UnobservedTaskException` 调 `e.SetObserved()`，fire-and-forget 的 `_ = SomeAsync()` 任务失败也不会在终结器线程抛出。

因此本段所有"缺 catch"位点的真实后果是**静默失败 / 半完成状态**，而不是崩溃——这一点直接决定了本报告不把 104 处 `async void` 里的无 `catch` 位点整体立为 P1（R20 曾在此处产生 4 个假阳性）。

真正有用户可见后果的问题集中在**"有界等待"改造只做了一半**：

- Todo 的笔记保存闸门已加 10 秒超时（`TodoWidgetContent.DetailNotesAndSteps.cs:277`），但 **QuickCapture 的明细保存闸门仍是无界 `WaitAsync()`**（`QuickCaptureSurfaceContent.xaml.cs:1536`）——R20-S6-06 的 QuickCapture 半边漏改；
- 而且 Todo 侧新加的超时分支**没有任何用户反馈**，`完成` 按钮会变成"点了没反应"（`DetailNotesAndSteps.cs:277-283` + `:188` 丢弃返回值）——修复引入的新缺陷；
- 弹层关闭按钮的交互租约在 `HideStackPopoverForReuse` 里补了释放（R20-S6-10 的修复），但 `ReleaseStackPopover` 路径仍未释放（`FileSurfaceContent.StackPopover.cs:1387` 唯一获取点 vs `:2033` 唯一释放点）。

立案 11 条：**P2 × 3、P3 × 8**。复核 R20 历史 19 条：仍在 9 条、半修 2 条、已修或应降级 2 条、范围外未复核 6 条。已排除候选 12 条（含 R20 已推翻的 4 个假阳性，本轮逐条反向求证后维持推翻）。

---

## §1 覆盖

### 1.1 规模统计

| 维度 | 数值 |
| --- | --- |
| 目录文件总数 | 73（`.cs` 63 / `.xaml` 10） |
| 目录总行数 | 42,063（`.cs` 36,005 / `.xaml` 6,058） |
| 最大 `.cs` | `FileSurfaceContent.xaml.cs` 6,396 / `QuickCaptureSurfaceContent.xaml.cs` 3,690 / `FileSurfaceContent.StackPopover.cs` 3,208 / `FileSurfaceContent.ItemVisuals.cs` 3,086 / `FileSurfaceContent.SelectionAndMenus.cs` 2,228 |
| 最大 `.xaml` | `MusicWidgetContent.xaml` 1,217 / `FileSurfaceContent.xaml` 1,081 / `TodoWidgetContent.xaml` 1,064 / `WeatherWidgetContent.xaml` 974 |
| Todo 十 partial | `DragDrop` 997 / `xaml.cs` 994 / `Menus` 627 / `EditingAndUndo` 591 / `DetailNotesAndSteps` 421 / `ClipboardSelection` 379 / `ListInteraction` 324 / `MasterDetail` 269 / `TitleEditorSizing` 127 / `Attachments` 100 / `MetadataLayout` 49 |

### 1.2 模式扫描（全目录）

| 模式 | 命中 | 分布要点 |
| --- | --- | --- |
| `async void` | 104 处 / 15 文件 | QuickCapture 30、`FileSurfaceContent.xaml.cs` 14、`Todo.DetailNotesAndSteps` 14、Music 8、`Todo.DragDrop` 8、`Todo.xaml.cs` 7、Glance 5、`Todo.EditingAndUndo` 5 |
| `_ = `（fire-and-forget） | 44 处 | SelectionAndMenus 9、`FileSurfaceContent.xaml.cs` 8、Music 6、StackPopover 4、`Todo.xaml.cs` 4 |
| `catch` | 全目录 300+ | Todo 侧唯一存盘出口 `SaveAsync` 自带 catch（见 §1.5） |
| `DispatcherQueue` | 约 90 处 | `FileSurfaceContent.xaml.cs` 18、QuickCapture 15、StackPopover 14 |
| `SemaphoreSlim` | 2 处 | `TodoWidgetContent.DetailNotesAndSteps.cs:17`、`QuickCaptureSurfaceContent.xaml.cs:42` |
| `DispatcherTimer` | 11 处 | 含 `_notesAutosaveTimer`（600ms）、`_detailAutoSaveTimer` |
| `Storyboard` | 54 处 | 揭示/过渡动画 |
| `VisualStateManager.GoToState` | 8 处 | 全部在 `FileSurfaceContent.ImportProgress.cs`（见 §1.3） |
| `DragStarting` | 13 处 | 内部拖拽导出 |
| `IDisposable` / `Dispose` | 2 个内容类 | `QuickCaptureSurfaceContent`（:3662）、`FileSurfaceContent`（:6351）；**`TodoWidgetContent` 无** |

### 1.3 `GoToState` ↔ `VisualState` 交叉校验（结论：无缺陷）

代码侧 8 处全部为 `VisualStateManager.GoToState(this, "<name>", true)`，目标名：`ImportPreparingState` / `ImportLoadingState`（×2）/ `ImportSuccessState` / `ImportCanceledState` / `ImportErrorState` / `ImportCancelingState`。

XAML 侧 `FileSurfaceContent.xaml:542` 定义 `VisualStateGroup x:Name="ImportOperationStates"`，挂在内层 `<Grid x:Name="Root">`（:531-540，同时承载 `DragEnter/DragOver/DragLeave/Drop/KeyDown/CharacterReceived`），六个 `VisualState` 依次在 `:543 / :549 / :555 / :564 / :570 / :576`，名称与代码逐字一致。

`GoToState(this, ...)` 搭配"状态组挂在内容根 Grid"是 WinUI `Page`/`UserControl` 的官方可用范式（同仓 `Controls/UpdateStatusBadgeControl.xaml.cs:50` 同型），**不立案**。唯一可改进点：8 处 `GoToState` 的 `bool` 返回值全部丢弃，若将来改名会静默失效——记 §3 观察项。

`FileSurfaceContent.xaml` 另有 `FocusStates` 组（`:55-73`、`:116-135`），位于控件模板内，与上述 `GoToState` 无关。

### 1.4 深读量与未覆盖声明

逐行深读合计 **约 10,070 行**（占目录 24%），达到任务书 ≥10,000 行的目标：

| 文件 | 深读范围 | 行数 |
| --- | --- | --- |
| `FileSurfaceContent.ItemVisuals.cs` | 1-3086 全文（分三段） | 3,086 |
| `TodoWidgetContent.DragDrop.cs` | 全文 | 997 |
| `TodoWidgetContent.xaml.cs` | 全文 | 994 |
| `TodoWidgetContent.Menus.cs` | 全文 | 627 |
| `TodoWidgetContent.EditingAndUndo.cs` | 全文 | 591 |
| `FileSurfaceContent.StackPopover.cs` | 400-640、1955-2174、2335-2464 | 590 |
| `QuickCaptureSurfaceContent.xaml.cs` | 505-614、655-729、1440-1769、3650-3690 | 555 |
| `FileSurfaceContent.ImportProgress.cs` | 全文 | 425 |
| `TodoWidgetContent.DetailNotesAndSteps.cs` | 全文 | 421 |
| `TodoWidgetContent.ClipboardSelection.cs` | 全文 | 379 |
| `TodoWidgetContent.ListInteraction.cs` | 全文 | 324 |
| `TodoWidgetContent.MasterDetail.cs` | 全文 | 269 |
| `FileSurfaceContent.xaml.cs` | 3715-3809、1030-1184 | 250 |
| `StackPopoverHostWindow.cs` | 180-359 | 180 |
| Todo VM 切片（`FilteringAndAppearance`/`ItemOperations`/`DetailAndAttachments`） | 约 150 | 150 |
| `TodoWidgetContent.Attachments.cs` | 全文 | 100 |
| `SelectionAndMenus.cs` | 2140-2219 | 80 |
| `App.xaml.cs` | 7000-7049 | 50 |

**未覆盖空白（诚实声明）**：

1. `QuickCaptureSurfaceContent.xaml.cs` 仍有约 3,135 行未逐行读（重点是粘贴/图片粘贴 `:2801-2804`、附件条 `:1889-2000`、拖放 `:2597-3170`、视图切换 `:3465-3520`）。该文件 30 处 `async void`，是本段最大残余风险面。
2. `FileSurfaceContent.xaml.cs` 仍有约 6,050 行未读（`Dispose` 区 6370+ 只按 R20 结论引用，未逐行复核）。
3. `FileSurfaceContent.SelectionAndMenus.cs` 约 2,140 行未读（只读了 2140-2219）。
4. `FileSurfaceContent.StackPopover.cs` 约 2,600 行未读（含重命名层 `StackPopoverRename.cs` 只做了 grep 级核对）。
5. `MusicWidgetContent`（1,613 + 1,217 行）、`GlanceWidgetContent`（1,195 行）、`WeatherWidgetContent`（523 行）、`SearchWidgetContent` 等只做了订阅/退订与 `async void` 的模式级核对，未逐行。
6. 全部结论均为静态推断，**未做任何实机验证**（本轮铁律禁止运行应用）。

### 1.5 关键契约事实（决定全段定级）

- Todo 唯一存盘出口 `private async Task<bool> SaveAsync()`（`src/DeskBox/ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:84-117`）内部 `catch (Exception ex) { App.Log(...); SaveFailed?.Invoke(this, EventArgs.Empty); return false; }` → **经 `SaveAsync` 的写路径不会向上抛**，Todo 的 `async void` 处理器不会因存盘异常进入全局兜底。
- `SaveFailed` 有可见提示：`TodoWidgetContent.EditingAndUndo.cs:581-590` 订阅后 `FeedbackRequested` 弹 `Common.OperationFailedRetry` toast；接线点在 `TodoWidgetContent.xaml.cs:183`（`Loaded`），注释明确"used to hang off ClearAllTodos, which is dead code"。
- `UpdateNotesAsync`（`DetailAndAttachments.cs:233-267`）失败时回滚 `Notes`/`UpdatedAt` 并返回 false → 笔记保存是**事务性**的。
- 全局异常兜底见 §0 第 1、2 条。

---

## §2 缺陷清单

### R21-S6-01 · P2 · 置信度：高

**QuickCapture 明细保存闸门仍是无界等待，R20-S6-06 只修了 Todo 一半**

- 位点：`src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:1536`
  ```csharp
  await _detailSaveGate.WaitAsync();   // 无超时、无 CancellationToken
  ```
  对照已修的同型位点：`TodoWidgetContent.DetailNotesAndSteps.cs:21` 定义 `NotesSaveGateTimeout = TimeSpan.FromSeconds(10)`，`:277` 用 `WaitAsync(NotesSaveGateTimeout)` 并在未获取时 `return false`。
- 触发条件：任一 `SaveDetailCoreAsync()` 下游挂起（`AddItemWithAttachmentsAsync` / `EditItemDetailsWithResultAsync` / `RefreshItemsAsync` 被磁盘、OneDrive 占位文件或 Shell 阻塞）。闸门由 `finally`（:1571）释放，但只有**拿到**闸门的调用才会走到 `finally`；第一个卡住的调用持锁不放。
- 影响：
  1. 之后每次自动保存（`DetailAutoSaveTimer_Tick` :1500-1509）、`完成`（:1450）、`CommitRequested`（:1461）、失活 flush（`OnDeactivated` :514-518）、隐藏 flush（`OnWindowVisibilityChanged` :520-529）**全部永久排队**；
  2. `_isSavingDetail` 恒为 true，`FlushPendingDetailSaveAsync`（:1523）永远走 `SaveDetailAsync` 分支再排队；
  3. 用户继续打字但正文永不落盘，且**没有任何反馈**（异常分支的 toast 在 :1562，永远到不了）；
  4. `Dispose()`（:3662-3689）未 `_detailSaveGate.Dispose()`，也 `Dispose` 不了排队者。
- 修法（与 Todo 同构，成本极低）：
  ```csharp
  private static readonly TimeSpan DetailSaveGateTimeout = TimeSpan.FromSeconds(10);
  ...
  if (!await _detailSaveGate.WaitAsync(DetailSaveGateTimeout))
  {
      App.Log($"[QuickCaptureSurface] Skipped detail save id={WidgetId}: previous save still running.");
      RaiseFeedback(T("Common.OperationFailedRetry"), WidgetFeedbackSeverity.Warning, "quick-detail-save-busy");
      return false;
  }
  ```
  并在 `Dispose()` 里 `_detailSaveGate.Dispose()`；获取后补 `if (_isDisposed) { _detailSaveGate.Release(); return false; }`。
- 同根位点：`:42`（字段声明）、`:1571`（唯一 Release）、`:3662`（Dispose 未覆盖）。Todo 侧同型已修，说明这是漏改而非设计取舍。

### R21-S6-02 · P2 · 置信度：高

**Todo 笔记闸门超时后「完成」按钮完全无响应（R20-S6-06 修复引入的新分支）**

- 位点：
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:277-283`
    ```csharp
    if (!await _notesSaveGate.WaitAsync(NotesSaveGateTimeout))
    {
        App.Log($"[Todo] Skipped the notes save for {itemId}: a previous save is still running after the wait budget.");
        return false;          // 既不 EndNotesEditing()，也不置失败横幅
    }
    ```
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:188`
    ```csharp
    private async void DetailNotesDoneButton_Click(object sender, RoutedEventArgs e) =>
        await SaveActiveNotesAsync(keepEditing: false);   // 返回值丢弃
    ```
- 触发条件：上一次笔记保存耗时 > 10 秒（大文档 + 慢盘 / 杀软扫描 / `TodoStore` 写锁竞争），用户此时点 `完成`。
- 影响：
  1. `_notesExitRequested = true` 已在 `:258` 置位，但超时分支直接返回，**编辑态不退出**（`EndNotesEditing()` 只在 `:265`、`:317` 两处调用）；
  2. 失败横幅 `DetailNotesSaveFailure` 只在 `:303-308` 的 `!saved` 分支设置，超时分支**完全无视觉反馈** → 用户看到"点了没反应"；
  3. 随后用户切走条目或控件卸载 → `_notesEditingItemId = null`（`TodoWidgetContent.xaml.cs:130`、`:225` 附近）→ 草稿随编辑态一起丢弃，磁盘上只有更早的自动保存版本。
- 修法：超时分支走与 `!saved` 相同的失败横幅（复用 `:303-308` 的 `DetailNotesSaveFailure` 赋值），或让 `SaveActiveNotesAsync` 返回三态（Saved / Failed / Busy）由 `DetailNotesDoneButton_Click` 分支提示。
- 同根位点：`:188`（丢返回值）、`:219-235`（自动保存路径同样丢弃，但自动保存有下一次机会，危害小）。

### R21-S6-03 · P2 · 置信度：高

**弹层关闭按钮的交互租约在 `ReleaseStackPopover` 路径不归还（R20-S6-10 半修）**

- 位点：
  - 获取：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.StackPopover.cs:1387`（`_stackPopoverCloseButtonInteractionLeased = true;` + `BeginWidgetInteraction("surface-stack-popover-close-button")`，全文唯一获取点）
  - 归还：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.StackPopover.cs:2033-2038`（`HideStackPopoverForReuse` 内，全文唯一归还点）
  - 不归还的路径：`CloseStackPopover(releaseImmediately: true)` → `:1993-1996` → `ReleaseStackPopover()`（`:2201-2367`）。该方法重置了 30 余个字段（`:2335-2364`，含 `_stackPopoverPopupOpen`/`_stackPopoverCleanupPending`/`_pendingStackPopoverKey`），**独漏 `_stackPopoverCloseButtonInteractionLeased`**。
- 触发条件（两条，都不需要构造）：
  1. 点弹层关闭按钮（租约 +1）→ 在弹层里双击某成员打开文件：`FileSurfaceContent.xaml.cs:1093-1098` 成功后 `CloseStackPopover(releaseImmediately: true)`；
  2. 弹层打开期间切换视图模式：`ShowStackPopoverCore` `:548-555` 里 `ReleaseStackPopover()`。
- 影响：`WidgetManager` 的交互深度永不为 0 → 所有以"交互深度归零"为前置的空闲内存清理路径长期被阻塞（与 R20-S6-10 描述的后果一致），直到托盘隐藏/显示强制重置。日志里可见 `surface-stack-popover-close-button` 的 Begin 无对应 End。
- 修法：把 `:2033-2038` 抽成幂等的 `ReleaseStackPopoverCloseButtonLease()`，在 `HideStackPopoverForReuse` 与 `ReleaseStackPopover` 两处都调用（`ReleaseStackPopover` 里放在 `:2360` 附近，与其他 flag 复位同组）。
- 同根位点：`:1387` / `:2033`。R20-S6-10 的结论"Release 路径不释放"在补了 Hide 路径之后**依然成立**。

### R21-S6-04 · P3 · 置信度：中

**`SelectStackMembers` 在弹层已打开时静默失效（R20-S6-03 同族）**

- 位点：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:2186-2210`
  ```csharp
  if (ViewModel.UsesStackPopover)
  {
      ShowStackPopover(stack);                     // :2191 弹层已打开时静默早退
      DispatcherQueue.TryEnqueue(() => { ... listView.SelectedItems.Add(member); });  // :2192-2208
  }
  ```
  `ShowStackPopover` → `ShowStackPopoverCore` 在 `_stackPopoverPopupOpen` 为真时走 `:520-529` 的 `ClearPendingStackPopoverShow` 早退，**不重绑** `_stackPopoverSurface.DataContext`，也不换 `_stackPopoverItemsView` 的数据源。
- 触发条件：弹层正为 A 栈打开（轻消失是异步的，宿主窗口 `DeactivatedByOutsideClick` → `HideStackPopoverForReuse` 之间有一帧窗口），此时在主表面右键 B 栈执行"选择全部成员"。
- 影响：`:2199-2206` 的 `listView.Items.Contains(member)` 对 B 栈成员全部为 false → 选中集被清空且一个都不选中，`UpdateSelectionCommandBar()` 后命令栏为空；无日志、无反馈。用户看到的是"菜单点了没效果"。
- 修法：`ShowStackPopover` 返回 bool；为 false 时不进入 enqueued 选择分支，改走 `ViewModel.SetStackExpanded(stack, true)` 或先 `CloseStackPopover(releaseImmediately: true)` 再重开。
- 同根位点：`:520-529`（早退不重放）、`FileSurfaceContent.StackPopover.cs:1986`（`CloseStackPopover` 把 `_pendingStackPopoverKey` 置 null，全仓无任何重放点，见 §4.2 R20-S6-03 复核）。

### R21-S6-05 · P3 · 置信度：高

**撤销按钮丢弃 `UndoLastActionAsync` 返回值，无条件提示「已撤销」**

- 位点：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.EditingAndUndo.cs:441-448`
  ```csharp
  private async void UndoButton_Click(object sender, RoutedEventArgs e)
  {
      await ViewModel.UndoLastActionAsync();        // :445 返回 Task<bool>，值丢弃
      ShowUndoToast(T("Common.Undone"));            // 无条件成功提示
  }
  ```
  同型第二处：`:462`（撤销 toast 的 action 回调）。
- 触发条件：撤销栈已空但按钮仍可点（`CanUndoLastAction` 与按钮 `IsEnabled` 之间有一帧延迟），或 `UndoLastActionAsync` 内部因目标条目已消失而返回 false。
- 影响：结果错误——界面提示"已撤销"，实际什么都没撤销；用户据此认为数据已回滚。
- 修法：`if (!await ViewModel.UndoLastActionAsync()) { ShowUndoToast(T("Common.OperationFailedRetry")); return; }`。
- 同根位点：`:445`、`:462`。

### R21-S6-06 · P3 · 置信度：高

**DimDiag 临时诊断探针留在生产热路径**

- 位点：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:2812-2943`（`ApplyItemSurfaceVisual` 尾部）、`:2945-3054`（`DimDiagShouldLog` / `DescribeDimAncestors`）
  - `:2812` 注释自述：`// TEMP DimDiag probe — remove once defect ④ is closed.`
  - `:2818-2820` 每次调用都构造签名串，**签名包含 `border.ActualOffset.Y` 与 `border.ActualHeight`** → 滚动时每帧变化，`DimDiagShouldLog` 的"同签名不重复"去重失效；
  - 签名变化后执行：`TransformToVisual(...).TransformPoint(...)`（`:2831`）、`LayoutInformation.GetLayoutSlot(border)`（`:2887`）、向上 12 层 `ElementCompositionPreview.GetElementVisual` + `GetElementChildVisual`（`:2991-3050`）、遍历 `_itemSurfaces` 找参照行（`:2902-2909`），最后 `App.LogVerbose`（`:2866`、`:2926`）。
- 触发条件：任何滚动/框选/多选导致的 `ApplyItemSurfaceVisual` 调用。
- 影响：滚动期间每可见行每帧一次 12 层组合器查询 + 多处字符串插值 + 日志写盘（每行上限 20 次，但 20 行 × 每行 20 次 = 400 次完整探针）；这是本段最明确的性能债务，且 `App.LogVerbose` 在生产构建同样编译进去。
- 修法：整段包 `#if DEBUG`，或前置 `if (!App.IsVerboseLoggingEnabled) return;`；签名只用离散量（`state|IsCut|isSelected`），不取浮点几何。
- 同根位点：`:2878`、`:2945`、`:2976` 三处 TEMP 注释；`DimDiagCounts`/`DimDiagSignatures`（`:2947-2952`，ConditionalWeakTable，不构成泄漏）。

### R21-S6-07 · P3 · 置信度：高

**`CreateMultiItemFlyout` 的 `anchor` 参数是死参数**

- 位点：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.Menus.cs:197-199`
  ```csharp
  private MenuFlyout CreateMultiItemFlyout(
      IReadOnlyList<TodoItemViewModel> selectedItems,
      FrameworkElement anchor)      // 方法体内零引用
  ```
  全文件 `anchor` 只出现在 `:35`（无关的 `_copySelectionAnchorId`）、`:44`（`CreateItemFlyout(TodoItemViewModel item, FrameworkElement anchor)`）、`:49`（透传 `CreateMultiItemFlyout(selectedItems, anchor)`）、`:199`（签名）。
- 触发条件：静态即可判定。
- 影响：维护性——调用方以为菜单按 anchor 定位，实际定位完全由 `MenuFlyout.ShowAt` 的调用点决定；后续想按 anchor 做边界收敛会以为参数已生效。
- 修法：删除该参数（`:44` 与 `:49` 同步），或真正使用它做锚点校正。
- 同根位点：`:44`、`:49`。

### R21-S6-08 · P3 · 置信度：高

**`PickCustomDueDateAsync` 是假异步，且缩进错误**

- 位点：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.ClipboardSelection.cs:359`
  ```csharp
          private Task PickCustomDueDateAsync(TodoItemViewModel? item)   // 8 空格多余缩进
  ```
  方法体两条路径都是 `return Task.CompletedTask;`（`:363`、`:377`），**无任何 `await`**。
- 触发条件：静态即可判定。
- 影响：签名承诺异步，实际同步执行完整 UI 逻辑；调用方 `await` 后以为让出了 UI 线程，若将来在此方法里加入 Shell 调用会直接卡 UI 线程（假异步是最容易被后来者误用的形态）。
- 修法：改成 `private void PickCustomDueDate(...)` 并同步调整调用点；或补齐真实异步。
- 同根位点：`:363`、`:377`。

### R21-S6-09 · P3 · 置信度：高

**`StackSurface_DragOver` 在校验 sender 之前就 `e.Handled = true`**

- 位点：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:2168-2174`
  ```csharp
  private void StackSurface_DragOver(object sender, DragEventArgs e)
  {
      e.Handled = true;                       // :2172 先吞事件
      ClearExternalDropPreviewPlacement();    // :2173 先清外部预览
      if (sender is not Border { DataContext: WidgetStackItem stack }) { ... return; }   // :2174
  ```
  对照同文件 `ItemSurface_DragOver`（`:481`）与 `StackSurface_Drop`（`:2308-2335`）都是先校验 sender/DataContext 再置 `Handled`。
- 触发条件：任何冒泡到该处理器的非 stack 拖拽（外层容器复用同一处理器、或未来把该处理器挂到别处）。
- 影响：非 stack 的拖拽被无条件吞掉，同时外部拖放预览已被清空 → 预览消失但没有任何目标接受，视觉与操作不一致；排查时表现为"拖到某处预览突然没了"。
- 修法：把 `e.Handled = true` 与 `ClearExternalDropPreviewPlacement()` 移到 sender/DataContext 校验之后。
- 同根位点：`:2172-2173`。

### R21-S6-10 · P3 · 置信度：中

**`TodoTab_Drop` 缺 catch，与同文件其它 Drop 处理器不一致**

- 位点：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DragDrop.cs:566`
  ```csharp
  private async void TodoTab_Drop(object sender, DragEventArgs e)
  {
      ...
      var deferral = e.GetDeferral();
      try { int changedCount = await ViewModel.ApplyTabDropAsync(...); ... }
      finally { deferral.Complete(); }        // 只有 finally，无 catch
  ```
  对照：`:249 TodoItem_Drop` 的色标分支（`:282-298`）与文件分支（`:310-328`）都有 catch；`:636 DropTodoItemAtRowAsync` 有 catch（`:675-679`）；`:828 RootGrid_Drop` 虽无 catch 但被调 `ImportExternalDropAsync` 自带全量 catch（`:909-916`）。
- 触发条件：目前**不可触发**——`ApplyTabDropAsync`（`TodoWidgetViewModel.ItemOperations.cs:228-266`）经 `SetDueDatePresetAsync`/`SetImportantAsync`/`SetCompletedAsync` 全部走 `SaveAsync`，后者内部 catch。属于"当前安全、结构脆弱"。
- 影响：一旦 VM 增加会抛的分支，异常会走全局兜底（`App.xaml.cs:7009`）被静默吞掉，而 `e.AcceptedOperation` 仍保持 DragOver 阶段承诺的 Move → 源方按"已移动"收尾，实际未改，形成半完成状态。
- 修法：补 `catch (Exception ex) { App.Log($"[Todo] Tab drop failed: {ex}"); e.AcceptedOperation = DataPackageOperation.None; }`。
- 同根位点：`:566`。

### R21-S6-11 · P3 · 置信度：高

**Glance / Weather 订阅 `ViewModel.PropertyChanged` 从不退订（R20-S6-13 仍在）**

- 位点：
  - `src/DeskBox/Controls/WidgetContents/GlanceWidgetContent.xaml.cs:75` — `_viewModel.PropertyChanged += ViewModel_PropertyChanged;`，全文件无 `-=`，也无 `Unloaded` 处理器；
  - `src/DeskBox/Controls/WidgetContents/WeatherWidgetContent.xaml.cs:38` — 同型；`:111-118` 的 `WeatherWidgetContent_Unloaded` 退了 `AppearanceChanged` 与 `TextScaleFactorChanged`，**独漏 `PropertyChanged`**。
- 触发条件：控件卸载（组内切换、隐藏到托盘）后 VM 仍存活并推送属性变化。
- 影响：VM → 控件的强引用使控件在卸载后仍被保活；组内切换期间已卸载的控件仍会执行完整 UI 更新（白跑，且可能摸到 `XamlRoot` 为 null 的元素）。因 VM 与控件同属一个 widget 生命周期，属**有界**泄漏（不是无界增长），故维持 P3。
- 修法：两处都补 `Unloaded`（Glance 需新建）或在现有 `Unloaded` 里 `_viewModel.PropertyChanged -= ViewModel_PropertyChanged;`，并在 `Loaded` 里 `-=` 后 `+=` 保持幂等。
- 同根位点：`GlanceWidgetContent.xaml.cs:75`、`WeatherWidgetContent.xaml.cs:38`。

---

## §3 观察项

以下不立案，但值得在后续轮次或重构时处理。

1. **`GoToState` 返回值全部丢弃**（`FileSurfaceContent.ImportProgress.cs` 8 处）：状态名一旦改名，导入进度条会静默停在旧状态，无日志。建议至少在一处失败时 `App.Log`。
2. **`ItemSurface_Drop` 顶部的两处分派在 try 之外**（`ItemVisuals.cs:624-634`）：`await HandleRecycleBinDropAsync(...)` 与 `await TryHandleLaunchTargetDropAsync(...)` 都在外层 `try`（`:670` 起）之前。本轮已确认两者下游自带 catch（见 §4.1 E-4），但结构上仍是"新增一行 await 就可能引入 async void 逃逸"的脆弱形态。
3. **`ShowNameExpansion` 每次 `new SolidColorBrush(...)` 两枚**（`ItemVisuals.cs:173-182`）：选中变化频繁时纯分配，可改用 `SharedBrushCache`（同文件 `:1960` 已在用）。
4. **`ApplyTodoSelectionPreview` 每帧 O(n) 属性写入**（`TodoWidgetContent.ClipboardSelection.cs:284-296`）：框选拖动时对全部 `ViewModel.Items` 写 `IsCopySelected`，大列表下每帧数千次属性通知。
5. **`TodoItem_PropertyChanged` 每次 O(n) 找容器**（`TodoWidgetContent.ListInteraction.cs:242-269`）：`foreach (var visibleItem in TodoListView.Items)` 线性匹配，批量勾选退化为 O(n²)。
6. **`SetTodoItemHoverState` 每次 hover 两次全树递归**（`TodoWidgetContent.EditingAndUndo.cs:268-293` + `:376-396`）：`FindVisualChild<T>` 递归两次 + `new SolidColorBrush`。
7. **`ApplyTodoReorderDropState` 每帧新建画刷**（`TodoWidgetContent.DragDrop.cs:690`）：`border.BorderBrush = new SolidColorBrush(NeutralInteractionBrush.Line(border))`。
8. **`VisibleItems_CollectionChanged` 无去重 enqueue**（`TodoWidgetContent.xaml.cs:539-545`）：双栏时每次集合变化都 `DispatcherQueue.TryEnqueue(EnsureWideDetailSelection)`，批量导入会排队 N 次（方法内有 `_isEnsuringWideDetailSelection` 重入门，故只是空转）。
9. **`Items_DoubleTapped` 无 catch**（`FileSurfaceContent.xaml.cs:1064-1099`）：`await ActivateItemAsync(item)` 抛异常时 `e.Handled` 已置位、弹层不会关闭，异常走全局兜底。
10. **`OpenAddEditor()` 公开入口 fire-and-forget**（`TodoWidgetContent.xaml.cs:587`）：`public void OpenAddEditor() => _ = OpenAddEditorAsync();`，异常只进 `UnobservedTaskException` 兜底。
11. **`ReleaseStackPopover` 与 `HideStackPopoverForReuse` 的字段复位清单不一致**（`StackPopover.cs:2022-2091` vs `:2335-2364`）：R21-S6-03 就是这种"两处清单漂移"的产物，建议合并成单一 `ResetPopoverTransientState()`。
12. **`PickCustomDueDateAsync` 与 `CustomDueDateSaveButton_Click` 的 8 空格错误缩进**（`ClipboardSelection.cs:359`、`EditingAndUndo.cs:71`）：纯格式，但会误导代码块边界。

---

## §4 架构与契约隐患

### 4.1 已排除候选（反向求证记录）

| 编号 | 初始假设 | 求证结果 | 依据 |
| --- | --- | --- | --- |
| E-1 | `_activeImportVisualState` 是死字段 | **推翻**（R20 假阳性之一，维持推翻） | 被 `FileSurfaceContent.xaml.cs:423` 读取；写入点 `ImportProgress.cs:31/:269/:402` |
| E-2 | `EnsureSaveFailedFeedbackWiring()` 只在死代码 `ClearAllTodos` 调用，Todo 保存失败无提示 | **推翻** | `TodoWidgetContent.xaml.cs:183`（`Loaded`）调用；注释 FEXC-03 明确写"used to hang off ClearAllTodos, which is dead code"。故 R20-S6-16 应降 P3 且不重复立案 |
| E-3 | 104 处 `async void` 里无 catch 的位点 = 崩溃风险 | **推翻（本轮最强初始假设）** | `App.xaml.cs:7009` `e.Handled = true`；`:7030-7034` `SetObserved()`。后果降级为静默失败 |
| E-4 | 回收站拖放是崩溃向量：`ItemSurface_Drop` 顶部在 try 之外 `await HandleRecycleBinDropAsync`，而后者只有 try/finally | **推翻** | `HandleRecycleBinDropAsync`（`ItemVisuals.cs:1396-1426`）调用的 `DeleteDroppedFilesForBinAsync`（`FileSurfaceContent.xaml.cs:3721-3770`）自带 `catch (Exception ex)` + 反馈；其内部 `RefreshRecycleBinItemIconsAsync`（`:3778-3794`）也自带 catch |
| E-5 | `ViewModel` setter 里的 `_ = SaveActiveNotesAsync(...)` 可能写到新 VM（跨 widget 写） | **推翻** | `DetailNotesAndSteps.cs:272` `TodoWidgetViewModel viewModel = ViewModel;` 在首个 await（`:277`）之前同步捕获；setter `xaml.cs:128` 调用时 `DataContext` 仍是旧值（`:135` 才赋值） |
| E-6 | 双击笔记区并发 `FinalizeDetailAsync` 会重复建条目 | **推翻** | 创建分支从入口到 `IsCreatingDetailItem = false`（`DetailAndAttachments.cs:135`）之间无 await，UI 线程原子；第二次调用走 `:95-109` 只多一次 `UpdateItemTextAsync` |
| E-7 | `_notesSaveGate` 未 Dispose 是资源泄漏 | **不立案** | `TodoWidgetContent` 每 widget 单实例，进程级 1 个 `SemaphoreSlim`；`QuickCapture` 同（但已并入 R21-S6-01 的修法） |
| E-8 | `TodoItem_PropertyChanged` 订阅泄漏 | **推翻** | `DragDrop.cs:620-621` `DataContextChanged` 里先 `-=` 再 `+=`，幂等 |
| E-9 | `_stackSurfacePropertyChangedHandlers` 泄漏 | **推翻** | `ItemVisuals.cs:2003-2032` `Unloaded` 退订 + `:2072 DisposeStackSurfacePropertyChanges` |
| E-10 | `GoToState` 目标名与 XAML 不匹配 | **推翻** | 见 §1.3，六个名称逐字一致 |
| E-11 | 从弹层打开条目后 `CloseStackPopover` 会误关新开的弹层 | **推翻** | `xaml.cs:1093-1095` 双校验：`stackPopoverGeneration == _stackPopoverShowGeneration` 且 `ReferenceEquals(sender, _stackPopoverItemsView)` |
| E-12 | `StackSurface_Drop` 的 deferral 可能不 Complete | **推翻** | 两条分支（`:2501-2505` finally、`:2548-2551` finally）都 Complete；早退路径也都经过 finally |

### 4.2 R20 历史条目复核（19 条）

| 条目 | R20 结论 | 本轮状态 | 依据 |
| --- | --- | --- | --- |
| R20-S6-01 | P1→改判 P2 缩略图三层无 catch | 未变，不重复立案 | `QuickCaptureSurfaceContent.xaml.cs:3271/:3277` 仍在；`_isDisposed`/`loadVersion` 守卫在 `:2140/:2154` |
| R20-S6-02 | P2 `PrepareForReuse` 空默认 | **仍在** | `src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:80` `void PrepareForReuse() { }`；仅 `FileWidgetContentAdapter.cs:224-226` 覆写（转调 `FileSurfaceContent.xaml.cs:447`）；宿主 `WidgetShellContentHost.cs:126` 调用 |
| R20-S6-03 | P2 延迟打开请求被静默丢弃 | **仍在** | `_pendingStackPopoverKey` 全量 45 处引用已核：唯一清零点 `StackPopover.cs:495/:796/:845/:1986/:2362`，**全仓无任何重放点**；`HideStackPopoverForReuse`（`:2022-2091`）不重放 |
| R20-S6-04 | P2 宿主窗口被系统关闭后内容层不知情 | **仍在** | `StackPopoverHostWindow.cs` 全文无 `Closed +=`；`_closed` 仅在 `Destroy()`（`:313`）置位；`IsVisible`（`:164`）只反映 `!_closed && !_parked` |
| R20-S6-05 | P2 原始异常文本直呈用户 | **仍在** | `ItemVisuals.cs:887`、`:1108` `$"{T("Widget.MoveToFolderFailed")}: {ex.Message}"`；同文件 `:2497` 已有正确范式 `DescribeImportFailure(ex, requestedCount: 0)` |
| R20-S6-06 | P2 保存闸无界等待 | **半修** | Todo 已加 10s 超时（`DetailNotesAndSteps.cs:21/:277`）；QuickCapture 未改（`:1536`）→ 见 R21-S6-01；超时分支无反馈 → 见 R21-S6-02 |
| R20-S6-07 | P2 弹层隐藏不归还前台 | **仍在** | `StackPopoverHostWindow.cs:247-260` `HidePopover()` 只 `MoveAndResize` 到 `-32000`，无 `Activate`；对照 `RevealPrepared`（`:236`）有 `Activate()` |
| R20-S6-08 | P3 笔记「取消」不取消在飞保存 | **仍在** | `DetailNotesAndSteps.cs:246-251` 只 `Timer.Stop()` + 回填原文 + `EndNotesEditing()`，无 CTS；在飞保存完成时 `:298` 早退 → 磁盘留自动保存文本、UI 显示原文 |
| R20-S6-09 | P3 `_stackPopoverPopupClosing` 恒 false | **仍在** | `:54` 声明；仅 `:594/:2085/:2357` 置 false；`:85/:425/:475/:523` 四处恒假使用 |
| R20-S6-10 | P3 close-button 租约不释放 | **半修** | Hide 路径已补（`:2033-2038`），Release 路径仍漏 → 见 R21-S6-03 |
| R20-S6-11 | P3 `BeginStackPopoverTitleRename` 无异常边界 | **未复核** | `StackPopoverRename.cs` 只做了 grep 级核对（`:119` 清 cleanup、`:406-427` 有 cleanup 判定），未逐行 |
| R20-S6-12 | P3 `_lifetimeCancellation.Dispose()` 后仍读 `.Token` | **仍在** | `FileSurfaceContent.xaml.cs:6374` `Dispose()`；`FileSurfaceContent.DragSafety.cs:15` `CancellationToken cancellationToken = _lifetimeCancellation.Token;`（R20 写的文件名缺 `FileSurfaceContent.` 前缀） |
| R20-S6-13 | P3 Glance/Weather 订阅不退订 | **仍在** | 见 R21-S6-11 |
| R20-S6-14 | P3 剪切态无剪贴板失效钩子 | **未复核** | 纯视觉，范围外延后 |
| R20-S6-15 | P3 `Math.Clamp` 上下界可倒置 | **未复核** | `FileSurfaceContent.xaml.cs:2212-2222` 本轮未读 |
| R20-S6-16 | P3 步骤写路径丢 `SaveAsync` 返回值 | **应降级/闭环** | `SaveAsync` 失败 → `SaveFailed` → toast（`EditingAndUndo.cs:581-590`），**不再静默**；仍有"内存已改、磁盘未写、无回滚"，建议 P3 且不重复立案 |
| R20-S6-17 | P3 硬编码 `"Attachment"` | **仍在** | `DragDrop.cs:995` `string.IsNullOrWhiteSpace(title) ? "Attachment" : title` |
| R20-S6-18 | P3 `ReleaseView()` 死代码 | **未复核** | `WidgetContentAdapterBase.cs:86-89` 本轮未读 |
| R20-S6-19 | P3 `SpacePreviewBroker` static readonly | **未复核** | `FileSurfaceContent.xaml.cs:40` 本轮未读 |

### 4.3 契约层隐患（沿用 R20 §4.1 / §4.2，本轮补充证据）

- **C-1′ 异步副作用挂在同步契约上**：`IWidgetContent.OnDeactivated` / `OnWindowVisibilityChanged` / `PrepareForReuse` 都是 `void`，但 QuickCapture 把它们实现成 `internal async void`（`QuickCaptureSurfaceContent.xaml.cs:514`、`:520`）并在里面 `await FlushPendingDetailSaveAsync()`。宿主无法知道 flush 是否完成，也无法在超时后接管——这正是 R21-S6-01 的放大器：闸门无界 + 宿主无法等待 = 隐藏窗口后草稿仍在排队。
- **C-2 `IWidgetContent` 无 `Dispose` 契约**：`QuickCaptureSurfaceContent` 自己实现了 `public void Dispose()`（`:3662`），`FileSurfaceContent` 也有（`FileSurfaceContent.xaml.cs:6351`），但 `TodoWidgetContent` 没有；`WidgetShellContentHost.CompleteTransition`（`WidgetShellContentHost.cs:391-432`）在 `TryRetainContent` 成功时直接 return，`DisposeContentOnce` 不可达（R20 §4.2 结论，本轮未推翻）。→ 谁调用 `Dispose`、何时调用，取决于适配器而非契约，`_detailSaveGate` 这类字段的清理就必然靠自觉。
- **C-3 两处"字段复位清单"手工维护且已漂移**：`HideStackPopoverForReuse`（`:2022-2091`）与 `ReleaseStackPopover`（`:2335-2364`）各维护一份 30+ 字段的复位列表，R21-S6-03 就是漏项产物。建议抽 `ResetPopoverTransientState()` 单一真源。
- **C-4 弹层"关闭路径矩阵"未闭合**（R20 §7.3 建议项）：现有 5 条关闭路径——`HideStackPopoverForReuse`（正常）、`CloseStackPopover(releaseImmediately:true)`（双击打开/视图切换）、`ReleaseStackPopover`（宿主重建）、`CommitStackPopoverItemRenameAsync` 完成后的 cleanup、`StackPopoverHost_DeactivatedByOutsideClick`——各自复位的字段集合不同，且 `_pendingStackPopoverKey` 在全部路径上都只被清空、从不重放。

---

## §5 统计

| 项目 | 数值 |
| --- | --- |
| 立案总数 | 11 |
| P0 | 0 |
| P1 | 0 |
| P2 | 3（R21-S6-01 / 02 / 03） |
| P3 | 8（R21-S6-04 / 05 / 06 / 07 / 08 / 09 / 10 / 11） |
| 置信度：高 | 9 |
| 置信度：中 | 2（R21-S6-04 / 10） |
| 观察项 | 12 |
| 已排除候选 | 12（含 R20 4 个假阳性的复核） |
| 复核历史条目 | 19（仍在 9 / 半修 2 / 应降级或闭环 2 / 未复核 6） |
| 深读行数 | 约 10,070（占目录 24%） |
| 覆盖文件（逐行） | 12 个整文件 + 6 个定向区段 |

---

## §6 复核命令

以下命令均为只读，可直接粘贴到 PowerShell 复核本报告的每一条立案。

```powershell
$w = 'E:\DeskBox\src\DeskBox\Controls\WidgetContents'

# R21-S6-01 QuickCapture 无界闸门（应输出 1536 的 WaitAsync() 无参 + 1571 Release；无 Dispose）
Select-String -Path "$w\QuickCaptureSurfaceContent.xaml.cs" -Pattern '_detailSaveGate\.(WaitAsync|Release|Dispose)'
# 对照：Todo 侧已修
Select-String -Path "$w\TodoWidgetContent.DetailNotesAndSteps.cs" -Pattern 'NotesSaveGateTimeout|WaitAsync\('

# R21-S6-02 超时分支无反馈 + 完成按钮丢返回值
Select-String -Path "$w\TodoWidgetContent.DetailNotesAndSteps.cs" -Pattern 'DetailNotesDoneButton_Click' -Context 0,2
Select-String -Path "$w\TodoWidgetContent.DetailNotesAndSteps.cs" -Pattern 'DetailNotesSaveFailure' -Context 1,1

# R21-S6-03 租约获取/释放点不对称
Select-String -Path "$w\FileSurfaceContent.StackPopover*.cs" -Pattern '_stackPopoverCloseButtonInteractionLeased'
Select-String -Path "$w\FileSurfaceContent.StackPopover.cs" -Pattern 'CloseStackPopover\(releaseImmediately: true\)|private void ReleaseStackPopover'

# R21-S6-04 弹层已开时 ShowStackPopover 静默早退
Select-String -Path "$w\FileSurfaceContent.SelectionAndMenus.cs" -Pattern 'ShowStackPopover\(stack\)' -Context 2,16
Select-String -Path "$w\FileSurfaceContent.StackPopover.cs" -Pattern 'ClearPendingStackPopoverShow' -Context 0,12

# R21-S6-05 撤销丢返回值
Select-String -Path "$w\TodoWidgetContent.EditingAndUndo.cs" -Pattern 'UndoLastActionAsync|Common.Undone' -Context 1,2

# R21-S6-06 DimDiag 探针
Select-String -Path "$w\FileSurfaceContent.ItemVisuals.cs" -Pattern 'TEMP DimDiag probe|DimDiagShouldLog\(border|DescribeDimAncestors'

# R21-S6-07 死参数 anchor
Select-String -Path "$w\TodoWidgetContent.Menus.cs" -Pattern 'anchor'

# R21-S6-08 假异步
Select-String -Path "$w\TodoWidgetContent.ClipboardSelection.cs" -Pattern 'PickCustomDueDateAsync|Task.CompletedTask'

# R21-S6-09 DragOver 先 Handled 后校验
Select-String -Path "$w\FileSurfaceContent.ItemVisuals.cs" -Pattern 'private void StackSurface_DragOver' -Context 0,8

# R21-S6-10 TodoTab_Drop 缺 catch
Select-String -Path "$w\TodoWidgetContent.DragDrop.cs" -Pattern 'TodoTab_Drop' -Context 0,40

# R21-S6-11 订阅无退订
Select-String -Path "$w\GlanceWidgetContent.xaml.cs" -Pattern 'PropertyChanged \+=|PropertyChanged -=|Unloaded'
Select-String -Path "$w\WeatherWidgetContent.xaml.cs" -Pattern 'PropertyChanged \+=|PropertyChanged -=|Unloaded' -Context 0,8

# 全局兜底（推翻"async void 无 catch = 崩溃"的依据）
Select-String -Path 'E:\DeskBox\src\DeskBox\App.xaml.cs' -Pattern 'e.Handled = true|SetObserved' -Context 2,2

# 历史条目：PrepareForReuse 空默认 / 弹层宿主无 Closed / 租约
Select-String -Path 'E:\DeskBox\src\DeskBox.Abstractions\Contracts\IWidgetContent.cs' -Pattern 'PrepareForReuse'
Select-String -Path 'E:\DeskBox\src\DeskBox\Views\StackPopoverHostWindow.cs' -Pattern 'Closed|_closed|Activate\('
```

---

## §7 自评

**做得好的地方**

- 深读量达标（约 10,070 行 / 24%），且刻意把预算压在 R20 明确点名未读的三块：`ItemVisuals.cs` 全文 3,086 行、`TodoWidgetContent` 六个 partial 全文、`QuickCaptureSurfaceContent` 的保存/生命周期区段。
- 每一条立案都用 `Select-String` 复核过行号与原文，§6 给出可直接粘贴的复核命令。
- 反向求证做得比 R20 更彻底：12 条已排除候选里有 5 条（E-1/E-2/E-4/E-5/E-6）是本轮新提出又自己推翻的，其中 E-3（全局兜底推翻"崩溃假设"）直接改变了全段定级口径，避免重演 R20 的 4 个假阳性。
- 历史 19 条逐条给了"仍在 / 半修 / 已修 / 未复核"的状态与依据，没有含糊带过。

**不足与风险**

- **没有 P0/P1 不代表代码健康**：R21-S6-01 的闸门在真实卡盘场景下就是"草稿永不落盘"，只是触发需要下游挂起，按口径只能 P2。若 lead 认为"用户可见的数据丢失"应优先于"触发概率"，建议把 -01 与 -02 合并成一条 P1 处理（同为"保存闸门"根因，且都在本轮"已修"清单里）。
- `QuickCaptureSurfaceContent.xaml.cs` 仍有约 3,135 行未逐行读（粘贴、附件、拖放、视图切换四大块），这是本段最大的残余风险面，且该文件占全部 `async void` 的 29%。§1.4 已如实声明。
- `FileSurfaceContent.xaml.cs`（6,396 行）只读了 250 行定向区段，`Dispose` 区完全依赖 R20 结论；`SelectionAndMenus.cs` 2,228 行只读了 80 行。这两处的漏检概率不低。
- 全部结论为静态推断，未做实机验证；R21-S6-04 的"可达性"因此只能标中置信度。
- 未复核的 6 条历史项（R20-S6-11/14/15/18/19 与 R19-S6-05 的现状）需要在下一轮补齐，否则"历史闭环率"不完整。
