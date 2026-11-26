# DeskBox Round 19 · S4 ViewModels 专项审查报告

- 审查对象：`E:\DeskBox\src\DeskBox\ViewModels/**`（70 个 `.cs`，约 28,000 行）
- 审查方式：**纯静态**。只读文件 + grep/Select-String；未运行应用、未 build、未执行测试、未修改任何源码或配置。
- 外部佐证（只读，用于反向求证，不属于 S4 范围）：`src/DeskBox/Controls/WidgetContents/*`、`src/DeskBox/Services/{SettingsService,TodoReminderService,MusicSessionService,MusicVolumeService,TodoWidgetStore}.cs`、`src/DeskBox/App.xaml.cs`。
- 结论独立性：**不采信任何既有结论**。本报告推翻了本次审查早期自身产生的 3 条假设（见 §4.1），也推翻了对若干"疑似缺陷"的初判（见 §4.2）。

---

## 0 摘要

S4 层（ViewModels）没有 P0。**没有发现必然触发、破坏数据/安全或导致崩溃的路径**——这一点本身是有价值的结论：ViewModels 层在跨线程修改 `ObservableCollection`、`async void`、空 `catch` 这三类最容易出 P0 的形状上都是干净的（§4.3 给出证据）。

真正的问题集中在**"状态新鲜度"**和**"整表重建 vs 增量维护"**两条主线上：

1. **Todo 的时钟派生状态完全没有刷新触发点**（R19-S4-01）。`IsOverdue` / `DueStatusText` / `TodayFilterCount` 都是 `DateTimeOffset.Now` 的纯 getter，只在 `DueDate`/`IsCompleted` setter 里被 raise；Todo 的 VM 和 view 里都**不存在任何日界/分钟级 timer**（grep 证明）。同仓库的 `GlanceWidgetViewModel` 有 `GlanceCalendarDayChangePolicy`、`WidgetViewModel.Stacks.cs` 有 `_stackDateBoundaryTimer`、`PomodoroWidgetViewModel` 有 1 秒 `DispatcherQueueTimer`——**机制现成，Todo 只是漏了**。
2. **Todo 的两条"重新物化"路径会静默丢弃内存态**（R19-S4-02、R19-S4-03）。`TodoWidgetContentAdapter.RefreshAsync()` 直接等于 `ViewModel.InitializeAsync()`，而 `InitializeAsync` 会 `SelectedDetailItem = null; IsCreatingDetailItem = false;` 并整表重载；`ApplyExternalStoreChange` 的一个早退 `return` 会把重复任务的"下一次出现"整块跳过，而该出现已经落盘，随后任意一次 `SaveAsync()` 用 `Items` 重写文档就把它从磁盘删掉。

级别分布：**P1 × 0，P2 × 4，P3 × 12**（明细见 §5）。最值得复核的三条：R19-S4-02、R19-S4-01、R19-S4-03。

---

## 1 覆盖率声明

### 1.1 模式扫描（100% 覆盖，70/70 文件）

以下形状在 `src/DeskBox/ViewModels/*.cs` 全域扫描完毕，计数为原始命中数：

| 模式 | 命中 | 结论 |
|---|---|---|
| `async void` | 1 | **0 个真实 `async void`**；唯一命中是 `TodoWidgetViewModel.FilteringAndAppearance.cs:112` 的注释文字 |
| `_ = ` 丢弃 Task | 114 | 逐条归类见 §3.1 |
| `catch` | 81 | **0 个空 `catch {}`**（正则 `catch\s*(\{\s*\}\|\(\s*\)\s*\{\s*\}\|\(Exception\s*\)\s*\{\s*\})` 零命中） |
| `lock` | 3 | 全部在 `SearchPopupViewModel.cs`（`_metadataTaskGate`），无嵌套加锁 |
| `Dispose(` | 30 | 配对性逐条核对见 §2/§4 |
| `Task.Run` | 7 | 逐条见 §3.2 |
| `ConfigureAwait` | **0** | 全层零使用（WinUI 惯例，非缺陷） |
| `DispatcherQueue` | 126 | 跨线程编排主体 |
| 事件 `+=` / `-=` | 76 / 48 | 差额 = 28，逐条落在"由父对象持有、生命周期不结束"或"多态订阅点"上，未发现泄漏（§4.4） |
| `OnPropertyChanged` | 840 | 抽查 `nameof(...)` 拼写，未发现字符串字面量拼写错误（全部走 `nameof`） |
| `ObservableCollection` 字段 | 18 | **0 处非 UI 线程直接修改**（§4.3） |

### 1.2 深读（目标 ≥10,000 行，实际约 13,700 行）

完整或近完整读过的文件（行数）：

| 文件 | 行数 | 备注 |
|---|---|---|
| `WidgetViewModel.cs` | 483 | 全文 |
| `WidgetViewModel.Operations.cs` | 1090 | 全文 |
| `WidgetViewModel.SortingAndWatchers.cs` | 1038 | 全文 |
| `WidgetViewModel.ItemMutationBatch.cs` | 159 | 全文 |
| `WidgetViewModel.Stacks.cs` | 700 / 2602 | 仅 1-700（栈投影/展开快路径/重排纯函数） |
| `TodoWidgetViewModel.cs` | 853 | 全文 |
| `TodoWidgetViewModel.FilteringAndAppearance.cs` | 767 | 全文 |
| `TodoWidgetViewModel.ItemOperations.cs` | 630 | 全文 |
| `TodoWidgetViewModel.EditingAndUndo.cs` | 319 | 全文 |
| `TodoWidgetViewModel.DetailAndAttachments.cs` | 495 | 全文 |
| `TodoItemViewModel.cs` | 731 | 全文 |
| `TodoStepViewModel.cs` | 69 | 全文 |
| `WeatherWidgetViewModel.cs` | 1044 | 全文 |
| `WeatherWidgetViewModel.DataProcessing.cs` | 817 | 全文 |
| `WeatherWidgetViewModel.RefreshAndLayout.cs` | 563 | 全文 |
| `QuickCaptureWidgetViewModel.cs` | 572 | 全文 |
| `QuickCaptureWidgetViewModel.ViewScheduling.cs` | 109 | 全文 |
| `QuickCaptureWidgetViewModel.SettingsAndRefresh.cs` | 242 | 全文 |
| `QuickCaptureWidgetViewModel.ItemSync.cs` | 293 | 全文 |
| `QuickCaptureWidgetViewModel.Operations.cs` | 140 / 599 | 1-140 |
| `MusicWidgetViewModel.cs` | 1152 | 全文 |
| `MusicWidgetViewModel.Lifecycle.cs` | 128 | 全文 |
| `SettingsViewModel.cs` | 453 | 全文 |
| `SettingsViewModel.SettingsSync.cs` | 220 | 全文 |
| `SettingsViewModel.{HoverActions,FeatureOptions,PreferenceCallbacks}.cs` | 部分 | 抑制标志区段 |
| `TodoWidgetContentAdapter.cs`（范围外佐证） | 269 | 全文 |

### 1.3 未深读的空白（**诚实声明**）

下列文件只做了模式扫描 + 定点 grep，**没有逐行读**，因此 §2 中不存在针对它们的具体立案：

- `SearchPopupViewModel.cs`（1350 行）——S4 内最大文件，完全未深读。
- `GlanceWidgetViewModel.cs`（1068 行）——只核对了日界机制（`RefreshIfObservedDateChanged` / `GlanceCalendarDayChangePolicy`，1068 行中的约 40 行）。
- `WidgetViewModel.Stacks.cs` 701-2602（1902 行未读，含 `_stackDateBoundaryTimer` 的启动/停止）。
- `WidgetViewModel.ItemHydration.cs`（981 行）、`WidgetViewModel.Windowing.cs`（353）、`WidgetViewModel.LayoutAndSettings.cs`（361）、`WidgetViewModel.AddedAt.cs`（128）、`WidgetViewModel.Navigation.cs`（465，只读 176-205）。
- `MusicWidgetViewModel.MediaInfo.cs`（333）、`MusicWidgetViewModel.Playback.cs`（320）。
- `SettingsViewModel.AboutAndUpdates.cs`（625）、`GroupNavigation.cs`（423）、`CapsuleOptions.cs`（272）、`AppearanceOptions.cs`（216）、`WeatherSearch.cs`（173）、`HotkeyAndStorage.cs`（123）、`PreferenceCommands.cs`（89）。
- `PomodoroWidgetViewModel.cs`（482）——grep 级。
- `QuickCaptureItemViewModel.cs`（387）、`QuickCaptureWidgetViewModel.Operations.cs` 141-599、`WidgetStackItem.cs`（159）。
- `SettingsViewModel.*` 依赖的 `src/DeskBox/Features/**`（16 个 section editor 的实现）——**不在 S4 范围**，但这直接限制了 R19-S4-08 的可达性判定（见该条）。

---

## 2 缺陷清单

> 编号规则 `R19-S4-nn`。每条含：级别 / 置信度 / 取证方式 / `文件:行` / 触发 / 影响 / 根因 / 修法 / 同根位点。
> 置信度指"该缺陷真实存在且按描述触发"的主观概率；**代码事实**（某行写了什么）与**可达性**分开标注。

---

### R19-S4-01 · P2 · Todo 的跨日/逾期派生状态没有任何刷新触发点

- **置信度**：代码事实 100%（grep 穷举）；现实触发 100%（窗口常开跨 00:00 必然发生）。
- **取证**：`grep -rn "DayChanged\|DateChanged\|Midnight\|AddDays(1)\|_dayTimer" src/DeskBox/ViewModels/` + 对 `src/DeskBox/Controls/WidgetContents/TodoWidgetContent*.cs` 扫 `DispatcherTimer|Tick \+=|DateTimeOffset\.Now`。
- **位点**：
  - `src/DeskBox/ViewModels/TodoItemViewModel.cs:415-417` — `public bool IsOverdue => DueDate is { } dueDate && dueDate.ToLocalTime() < DateTimeOffset.Now && !IsCompleted;`
  - `src/DeskBox/ViewModels/TodoItemViewModel.cs:432-475` — `DueStatusText`，第 442 行 `var today = DateTimeOffset.Now.Date;`
  - `src/DeskBox/ViewModels/TodoItemViewModel.cs:477-485` — `DueStatusVisibility` / `DueStatusNormalVisibility` / `DueStatusOverdueVisibility`
  - `src/DeskBox/ViewModels/TodoItemViewModel.cs:495-523` — `MetadataDueDateText`，第 505 行 `var today = DateTimeOffset.Now.Date;`
  - `src/DeskBox/ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:488-492` — `IsDueToday`：`dueDate.ToLocalTime().Date == DateTimeOffset.Now.Date`
  - `src/DeskBox/ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:494-507 / 509-519` — `IsDueThisWeek` / `IsDueThisMonth`
  - `src/DeskBox/ViewModels/TodoWidgetViewModel.cs:285` — `TodayFilterCount => Items.Count(item => IsDueToday(item) && ShouldCountInNonCompletedFilter(item));`（`ThisWeek`/`ThisMonth`/`Important` 同族）
  - 绑定证据：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml:401`、`:403`、`:410`、`:412`（`DueStatusText` + `DueStatus*Visibility`）、`:754`、`:757`（`MetadataDueDateText`）。
- **触发**：Todo 窗口保持打开并跨过本地 00:00；或某条任务的到期时刻在窗口打开期间过去（例如到期时间设为今天 14:00，窗口从 13:00 一直开着）。
- **影响**：逾期徽标不会出现、`TodayFilterCount` 与 `Today` 过滤下的列表内容陈旧、"今天/本周/本月"分区错误。用户看到的是"未逾期"，而实际已逾期——对提醒类功能是**功能静默失效**。因为 `TodayFilterCount` 参与 `TodayFilterText`（`TodoWidgetViewModel.cs:355`），过滤标签上的计数也会长期错。
- **根因**：这些属性是**纯时钟 getter**，`OnPropertyChanged` 只在 `DueDate` / `IsCompleted` / `CompletedAt` 等 setter 内 raise（`TodoItemViewModel.cs:208-229`、`:143-165`、`:255-265`）。Todo 侧既无"日界 timer"，也无任何周期性重投影点：
  - `TodoWidgetViewModel.Dispose()`（`TodoWidgetViewModel.cs:842-851`）只退订 `LanguageChanged`，**证明该 VM 生命周期内不存在需要停止的 timer**；
  - `TodoWidgetContent*.cs` 全域只有 `TodoWidgetContent.DetailNotesAndSteps.cs:12` 的 `_notesAutosaveTimer`，无时钟 timer。
  - 同一仓库已有三处正确范式：`GlanceWidgetViewModel.cs:308-309/327/974/1007/1012-1024`（`RefreshIfObservedDateChanged(DateOnly)` + `GlanceCalendarDayChangePolicy.Evaluate`）、`WidgetViewModel.Stacks.cs:2589`（`_stackDateBoundaryTimer.Interval = now.Date.AddDays(1).AddSeconds(1) - now;`）、`PomodoroWidgetViewModel.cs:78-81`（1 秒 `DispatcherQueueTimer`）。
- **修法**：在 `TodoWidgetViewModel` 增加一个 `DispatcherQueueTimer`，间隔 = 到下一个本地日界的距离 + 1 秒（照抄 `WidgetViewModel.Stacks.cs:2589` 的算式），`Tick` 时：`RefreshVisibleItems(); RefreshCountProperties();` 并对 `Items` 逐项 raise `IsOverdue`/`DueStatusText`/`DueStatusVisibility`/`DueStatusNormalVisibility`/`DueStatusOverdueVisibility`/`MetadataDueDateText`（建议在 `TodoItemViewModel` 上加 `RefreshClockDerivedProperties()`，与已有的 `RefreshLocalizedText()`（`:602-616`）/`RefreshDetailProperties()`（`:618-629`）同形）。另需一个分钟级 timer 处理"当天内到期时刻越过"的场景，或在 `DueStatusText` 中把"今天 14:00"降级为"已逾期"时就地重算——两者取其一，前者更简单。timer 必须在 `Dispose()` 中 `Stop()` + `Tick -=`，与 `PomodoroWidgetViewModel.Dispose():563-567` 对齐。
- **同根位点**：`TodoItemViewModel.cs:688-705 FormatSnoozeDateTime`（第 690 行 `DateTime today = DateTimeOffset.Now.Date;`）——"推迟到明天 9:00"的展示同样只在 setter 时算一次。

---

### R19-S4-02 · P2 · `ApplyExternalStoreChange` 的早退 `return` 吞掉重复任务的"下一次出现"

- **置信度**：控制流事实 100%（逐行读过）；可达性 **中**（要求 `changedItem` 已不在 `Items` 而 `insertedItem` 非空）。
- **取证**：`read src/DeskBox/ViewModels/TodoWidgetViewModel.cs`（758-840 全段）+ `src/DeskBox/Services/TodoReminderService.cs:677-716`（发布方）。
- **位点**：`src/DeskBox/ViewModels/TodoWidgetViewModel.cs:773-783`（早退）与 `:810-829`（被跳过的插入块）。
- **代码**（结构复述，非逐字）：

  ```csharp
  if (changedItem is not null)
  {
      TodoItemViewModel? match = Items.FirstOrDefault(...);
      if (match is null)
      {
          // user deleted it; in-memory list is authoritative for deletes
          return;                       // ← :782，直接结束整个方法
      }
      ... mirror ReminderLastNotifiedAt / SnoozeLastNotifiedAt / SnoozedUntil / UpdatedAt ...
      if (changedItem.IsCompleted && !match.Item.IsCompleted) { ... listChanged = true; }
  }

  if (insertedItem is not null && Items.All(...))   // ← :810，永远到不了
  {
      ... Items.Insert(anchorIndex + 1, new TodoItemViewModel(insertedItem, ...)); ...
  }
  ```

- **触发**：`TodoReminderService` 完成一条**重复任务**时，同时携带 `changedItem`（被完成的那条）与 `insertedItem`（`TodoRecurrenceService.TryCreateNextOccurrence` 生成的下一 occurrence）。如果被完成的那条此刻不在本 VM 的 `Items` 里（用户刚删除它、或该 VM 尚未 `IsInitialized` 完成列表同步、或它被 `SelectedFilter` 之外的状态持有），`match is null` 分支会 `return`，插入分支被跳过。
- **影响**：新 occurrence **已写入磁盘**（reminder service 自己保存），但不在内存 `Items` 中。下一次用户操作触发 `await SaveAsync()` 时，`SaveAsync` 用 `Items.Select(i => i.Item).Concat(persistedTombstones)` **整体重写**文档（`TodoWidgetViewModel.FilteringAndAppearance.cs:101-108`）——该 occurrence 被从磁盘抹掉，且不会以 tombstone 形式留痕。这是**数据丢失**，且静默（`SaveFailed` 不会触发，因为写盘成功）。
- **根因**：一个"changed 分支找不到目标就放弃"的早退，承担了**两个相互独立的分支**（changed 合并 / inserted 插入）的控制流。注释 `// user deleted it; in-memory list is authoritative for deletes` 本身是对的（删除以内存为准），但它不该取消 inserted 分支。
- **修法**：把 `:782` 的 `return;` 改为不退出——例如 `if (match is not null) { ...mirror...; if (completed...) {...} }`，或 `if (match is null) { goto inserted; }`（C# 里就是直接让 `match` 分支体变成 `if (match is not null)`）。最小改动：把 773-808 整块包进 `if (match is not null) { ... }`，删掉 `return`。
- **反向求证记录**：尝试过"`insertedItem` 只有在该 VM 已同步时才非空"这一推翻假设——不成立，`PublishStoreChanged`（`TodoReminderService.cs:677-716`）对 `changedItem` 与 `insertedItem` 的传递是无条件的，订阅方（`TodoWidgetContent.xaml.cs:156-167` → `ApplyExternalStoreChange`）不做前置过滤；方法自身只在入口处守 `_isDisposed || !IsInitialized`（`:767-770`），而 `IsInitialized` 为真**不保证** `Items` 与磁盘一致。
- **同根位点**：`TodoWidgetViewModel.cs:836-839` 的 `else { OnPropertyChanged(nameof(IsInitialized)); }`——同一方法内另一处"用错误手段兜底"（见 R19-S4-07）。

---

### R19-S4-03 · P2 · 通知动作后的 `RefreshAsync` 直接等于整表重载，静默清空详情页/创建草稿

- **置信度**：代码事实 100%；可达性 **高**（提醒通知与详情页同时打开是常态）。
- **取证**：`read src/DeskBox/Controls/WidgetContents/TodoWidgetContentAdapter.cs`（全文）+ `src/DeskBox/App.xaml.cs:3259-3288` + `src/DeskBox/ViewModels/TodoWidgetViewModel.ItemOperations.cs:11-35`。
- **位点**：
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContentAdapter.cs:80-83` — `public override Task RefreshAsync() { return ViewModel.InitializeAsync(); }`
  - `src/DeskBox/ViewModels/TodoWidgetViewModel.ItemOperations.cs:11-35` — `InitializeAsync` 内含 `SelectedDetailItem = null; IsCreatingDetailItem = false; Items.Clear(); _tombstones.Clear();` 然后整表重载
  - 调用方：`src/DeskBox/App.xaml.cs:3276` — `await adapter.RefreshAsync();`（`RefreshLoadedTodoWidgetAfterNotificationActionAsync`，由通知的"完成/推迟"动作触发）
- **触发**：Todo 提醒通知弹出时，用户正把该条任务的**详情页**开着（或正在"新建任务"详情里打字），然后点通知上的"完成"或"推迟"。
- **影响**：
  1. 详情页被强制关闭（`SelectedDetailItem = null`）；
  2. 若正在创建（`IsCreatingDetailItem == true`），刚打了一半的标题被销毁——**这正是 R8 B10 在 `TodoWidgetContentAdapter.cs:168-182` 的注释里声明已修复的同一类问题**（"a creation-mode draft (open new-detail editor with typed title) is part of the transient state too — dropping it silently lost the user's half-written task"），但该修复只覆盖了 group-cache 的 `CaptureTransientState`/`RestoreTransientState` 路径，**通知路径没有走这对方法**；
  3. 若上一次 `SaveAsync` 失败（`SaveFailed` 已弹过 toast），`InitializeAsync` 会用磁盘上的旧文档覆盖内存 —— 用户在 toast 之后看到的内容还在，随后被静默回滚。`TodoWidgetContent.EditingAndUndo.cs:557-559` 的注释承诺 "state: memory kept, disk not updated"，该承诺在 `RefreshAsync` 之后不成立。
- **根因**：`RefreshAsync` 被实现为"重新初始化"而不是"重新读取并就地合并"。`InitializeAsync` 同时承担首次装载与重载两个语义，且重载分支不做 transient 态保护。
- **修法**（按代价排序）：
  1. 最小：`RefreshAsync` 改为 `ViewModel.ReloadFromStorePreservingSelectionAsync()` —— 保存 `SelectedDetailItem?.Id` 与 `IsCreatingDetailItem`/草稿标题，重载后按 `TodoWidgetContentAdapter.RestoreTransientState` 的既有逻辑恢复（复用 `:185-211` 的实现，把 record 提取成可复用方法）。
  2. 根因：把 `InitializeAsync` 拆成 `LoadInitialAsync`（清空 + 装载）与 `MergeFromStoreAsync`（按 Id 合并，不 `Clear()`），`RefreshAsync` 走后者。
  3. 若确认通知路径不需要重载列表（只需合并 `changedItem`），则改为调用 `ApplyExternalStoreChange(changedItem, insertedItem)` —— 但当前 `RefreshLoadedTodoWidgetAfterNotificationActionAsync` 拿不到具体 item，需要改签名。
- **反向求证记录**：尝试用"通知动作后窗口本来就要重建，transient 态无所谓"推翻——不成立，`RefreshLoadedTodoWidgetAfterNotificationActionAsync` 的前提就是 `WidgetManager.ContentWidgets.TryGetValue(widgetId, out var window)` **窗口已存在**（`App.xaml.cs:3264`），且随后 `window.Visible` 参与成功判定（`:3279`），即目标是"已可见的窗口就地刷新"，不是重建。
- **同根位点**：`TodoWidgetContentAdapter.cs:75-78` 的 `InitializeAsync` 与 `:80-83` 的 `RefreshAsync` 完全相同——两者语义本应不同，这是同一个根因的静态形态。

---

### R19-S4-04 · P2 · `UndoLastActionAsync` 是整表还原而非逆操作，丢弃快照之后的新增项

- **置信度**：代码事实 100%；现实触发 **中**（撤销 toast 存活期内新增条目）。
- **取证**：`read src/DeskBox/ViewModels/TodoWidgetViewModel.EditingAndUndo.cs`（261-297）+ 撤销入口 `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.EditingAndUndo.cs:441-481, 518-540`。
- **位点**：`src/DeskBox/ViewModels/TodoWidgetViewModel.EditingAndUndo.cs:261-297`。
- **触发**：删除一条任务（`DeleteItemAsync:112-140` → `CaptureUndoSnapshot`），撤销 toast 尚未自动消失（`HideUndoToastAfterDelayAsync` 的 `durationMs` 窗口，`TodoWidgetContent.EditingAndUndo.cs:518-528`），用户在此期间新增了任务 B，然后点 toast 上的"撤销"。
- **影响**：`Items.Clear()` 后只从 `_undoSnapshot.Items` 重建，**B 不在快照里，因此被丢弃**；紧接着 `await SaveAsync()` 把丢弃结果写盘 → B 从内存与磁盘同时消失。这是撤销操作造成的**净数据丢失**（比"撤销不完整"严重一档）。
- **根因**：快照式撤销没有"快照之后新增了什么"的合并步骤，也没有在产生新变更时使快照失效。`CaptureUndoSnapshot` 的 4 个调用点（`EditingAndUndo.cs:138` 附近 `DeleteItemAsync`、`:169` `DeleteItemsAsync`、`:195` `ClearCompletedAsync`、`:223` `ClearAllAsync`）之外，**没有任何其它 mutator 调用 `DismissUndo()`**（`DismissUndo` 只被 view 的 `HideUndoToast` 调用，`TodoWidgetContent.EditingAndUndo.cs:538`）。
- **修法**：两条都要——
  1. 撤销时按 Id 差集把"快照之后新增"的条目并回去：`var restoredIds = new HashSet<string>(_undoSnapshot.Items.Select(i => i.Id)); var addedAfter = Items.Where(i => !restoredIds.Contains(i.Id)).ToList();` 然后 `Items.Clear(); foreach (clone in snapshot) Items.Add(clone); foreach (item in addedAfter) Items.Add(item);`；
  2. 在 `AddItemAsync` / `SetCompletedAsync` / 任何结构性 mutator 里调用 `DismissUndo()`（或 `_undoSnapshot = null`），让 toast 在数据已变时自动消失——这也是 `CanUndoLastAction => _undoSnapshot is not null`（`TodoWidgetViewModel.cs:604`）语义上该有的行为。
- **反向求证记录**：尝试用"`RefreshVisibleItems` 之后 `VisibleItems` 会兜住"推翻——不成立，`Items` 本身被 `Clear()`，`VisibleItems` 只是它的投影。
- **同根位点**：`_tombstones` 未被撤销路径恢复——但 `SaveAsync` 的 `liveIds` 过滤（`FilteringAndAppearance.cs:92-96`）会把已复活的 Id 从持久化列表中剔除，**因此这一支是安全的**（记入 §4.2 排除项）。

---

### R19-S4-05 · P3 · 抑制标志 `_isApplyingSettingsSnapshot` 复位不对称（当前被兄弟标志掩盖）

- **置信度**：代码事实 100%；当前可观测影响 **低**（被 `_isRestoringDefaults` 掩盖）；未来引入新守卫时必然暴露。
- **取证**：`read src/DeskBox/ViewModels/SettingsViewModel.SettingsSync.cs`（52-158）+ 同族对照文件。
- **位点**：`src/DeskBox/ViewModels/SettingsViewModel.SettingsSync.cs:66-69`（置位）与 `:146-150`（复位）。
- **代码**：

  ```csharp
  bool wasRestoringDefaults = _isRestoringDefaults;   // :66  保存旧值
  try
  {
      _isApplyingSettingsSnapshot = true;             // :68  无条件置 true
      _isRestoringDefaults = true;                    // :69  无条件置 true
      ...
  }
  finally
  {
      _isApplyingSettingsSnapshot = false;            // :148 无条件写 false ← 不对称
      _isRestoringDefaults = wasRestoringDefaults;    // :149 正确恢复
  }
  ```

- **对照（同族三处都写对了）**：
  - `SettingsViewModel.FeatureOptions.cs:215-216` → `:257`：`bool wasApplyingSnapshot = _isApplyingSettingsSnapshot; ... _isApplyingSettingsSnapshot = wasApplyingSnapshot;`
  - `SettingsViewModel.PreferenceCallbacks.cs:72-73` → `:82`：同形
  - `SettingsViewModel.HoverActions.cs:68-69` → `:80`、`:115-116` → `:140`：同形（`_isUpdatingHoverButtonActionSelection`）
- **触发**：`ApplySettingsSnapshot` 在其抑制窗口内被重入（`OnSettingsChanged` 由 `SettingsService.SettingsChanged` 同步触发；窗口内调用了 16 个 section editor 的 `SyncPresentation()`/`Refresh()`，`SettingsSync.cs:76-144`）。内层 `finally` 把 `_isApplyingSettingsSnapshot` 写成 `false`，外层剩余代码就在"未抑制"状态下继续。
- **影响**：外层剩余写入被当作**用户编辑**，进而触发 `Update*` / `SaveDebounced` 回写（设置抖动、潜在回写环）。
- **反向求证（降级理由）**：逐条检查了 `_isApplyingSettingsSnapshot` 的**全部读取点**——只有 `SettingsViewModel.HoverActions.cs:102`（`if (_isRestoringDefaults || _isApplyingSettingsSnapshot) return;`），而且是与 `_isRestoringDefaults` **取或**。其余读取点（`SettingsViewModel.AppearanceOptions.cs:54`、`FeatureOptions.cs:104`、`PreferenceCommands.cs:64/99`、`SettingsViewModel.cs:235/274`）只读 `_isRestoringDefaults`。而 `_isRestoringDefaults` 的恢复是正确的（`:149`），在外层作用域内始终为 `true` → **OR 守卫仍然成立，缺陷当前被掩盖**。故降级为 P3（潜在缺陷，不是当前可复现缺陷）。
- **修法**：`:66` 增 `bool wasApplyingSnapshot = _isApplyingSettingsSnapshot;`，`:148` 改为 `_isApplyingSettingsSnapshot = wasApplyingSnapshot;`。与同族三处对齐即可。
- **同根位点**：`SettingsViewModel.cs:109` 的字段声明处没有任何注释说明该标志的嵌套语义——这是不对称得以存在的土壤。

---

### R19-S4-06 · P3 · `MarkerGlyph` 两个分支返回同一个字形

- **置信度**：100%（一眼可见）。
- **取证**：`grep -n "MarkerGlyph" src/DeskBox/ViewModels/TodoItemViewModel.cs`。
- **位点**：`src/DeskBox/ViewModels/TodoItemViewModel.cs:391` — `public string MarkerGlyph => HasRedMarker ? "\uE915" : "\uE915";`
- **触发**：恒定。任何红色标记与无标记的条目拿到同一字形。
- **影响**：三元条件完全无效。若本意是"红色标记用 A 字形、无标记用 B 字形"，则红色标记**没有任何视觉区分**（`HasRedMarker` 的语义落空）；若本意就是同一字形，则该条件是误导性死代码，会让后续维护者以为存在区分逻辑而不敢改。
- **根因**：写三元时漏改其中一个分支的字形码（两个都是 `\uE915`）。
- **修法**：确认设计意图后二选一——改为 `HasRedMarker ? "<红色字形>" : "\uE915"`，或直接 `=> "\uE915";`。
- **同根位点**：`TodoItemViewModel.cs:377` 的 `ColorMarkerColor => RefreshColorMarkerColors()`——getter 调用名为 `Refresh*` 的方法（实际只做 hex 解析，`:707-722`），同属"命名/语义与实际不符"的可维护性问题。

---

### R19-S4-07 · P3 · 用 raise `IsInitialized` 当"重绘信号"

- **置信度**：100%（代码事实）。
- **位点**：`src/DeskBox/ViewModels/TodoWidgetViewModel.cs:836-839` — `else { OnPropertyChanged(nameof(IsInitialized)); }`
- **触发**：`ApplyExternalStoreChange` 中 `changedItem` 的提醒字段被镜像但 `listChanged` 仍为 false 时（例如只更新了 `ReminderLastNotifiedAt`）。
- **影响**：`IsInitialized` 的值**没有变化**，raise 一个值未变的属性是隐性契约——它依赖订阅方"对任意 `PropertyChanged` 做全量重绘"（`TodoWidgetContent.xaml.cs:135-150` 确实订阅了 `PropertyChanged`）。一旦订阅方改成按属性名分发（WinUI `x:Bind` 的默认优化方向），这条刷新会**静默失效**，表现为提醒时间在 UI 上不更新。
- **根因**：缺少一个语义正确的"通知已刷新"信号属性。
- **修法**：加一个显式的 `public long StoreRevision { get; private set; }`（或复用已有的 `ItemsViewTransitionToken` 模式），在需要重绘时自增并 raise 它；订阅方按该属性名重绘。
- **同根位点**：`QuickCaptureWidgetViewModel.ItemSync.cs:14-79` 的 `ItemsViewTransitionToken++` 是同一意图的**正确实现**，可作为范式。

---

### R19-S4-08 · P3 · `ApplyExternalStoreChange` 对 `IsCompleted` 的重复写入

- **置信度**：100%（代码事实）。
- **位点**：`src/DeskBox/ViewModels/TodoWidgetViewModel.cs:798-807`。
- **代码事实**：先 `match.Item.IsCompleted = true;`（`:800`，直写 model），随后 `match.CompletedAt = ...`、`match.Item.GeneratedNextItemId = ...`，再 `match.IsCompleted = true;`（`:805`，走 VM setter，setter 内部会再镜像一次 `_item.IsCompleted`）。
- **影响**：功能上幂等（setter 的 `SetProperty` 会因值未变而跳过 raise），但这是**两条并行写入路径**：一部分字段直写 `match.Item.X`（`ReminderLastNotifiedAt`/`SnoozeLastNotifiedAt`/`GeneratedNextItemId`/`IsCompleted`），另一部分走 VM setter（`SnoozedUntil`/`UpdatedAt`/`CompletedAt`/`IsCompleted`）。后者才是 `PropertyChanged` 的正确来源，前者会**绕过通知**。当前之所以没有症状，是因为 `:831-839` 最后无条件做了一次 `RefreshVisibleItems()+RefreshCountProperties()` 全量重投影。
- **根因**：提醒服务的合并逻辑被写成"补字段"而不是"用 setter 回放变更"。
- **修法**：把 `:800` 的直写删掉，只保留 `:805` 的 setter 路径；`GeneratedNextItemId` 若需要通知，在 `TodoItemViewModel` 上加对应 setter。
- **同根位点**：`TodoItemViewModel.cs:35-65` 构造函数里对 `ColorMarker`/`Recurrence`/`ReminderOffsetMinutes` 的"归一化回写 model"——同类直写，但发生在构造期（无订阅者），安全。

---

### R19-S4-09 · P3 · `DeleteDroppedPathsForBinAsync` 的失败项记录错位

- **置信度**：100%（代码事实）；影响面小。
- **位点**：`src/DeskBox/ViewModels/WidgetViewModel.Operations.cs:1022-1028`。
- **触发**：批量删除中**第 2 个及之后**的路径失败（例如被占用）。
- **影响**：catch 里只用 `targets[0]` 构造失败项，于是失败结果里报的是**第一个**路径（可能已成功删除），真正失败的路径既不在成功列表也不在失败列表。上层（拖入回收站的手势反馈）会显示错误的失败项。
- **根因**：`catch` 作用域在 `foreach` 之外（或没有按项 try），丢失了当前迭代变量。
- **修法**：把 `try` 收进 `foreach` 内，catch 里用当前 `target`；或按路径逐一记录。
- **同根位点**：`WidgetViewModel.Operations.cs:827-954` 的 `DeleteItemsAsync` 两条分支都做了"按项 probe 存在性"的补偿（`catch` 后逐个检查 `File.Exists`），是同一问题的正确解法，可作为范式。

---

### R19-S4-10 · P3 · QuickCapture 的 bounds/锁定落盘使用默认 `notifySubscribers: true`

- **置信度**：代码事实 100%；影响为性能与副作用，非功能失效。
- **位点**：
  - `src/DeskBox/ViewModels/QuickCaptureWidgetViewModel.cs:494-504` — `UpdateBounds(...)` 调 `_settingsService.UpdateWidget(Config)`（省略第二参 → `notifySubscribers: true`）
  - `:511-515` `SetPositionLocked`、`:517-521` `SetSizeLocked` 同样
  - 签名证据：`src/DeskBox/Services/SettingsService.cs:1602` — `public void UpdateWidget(WidgetConfig config, bool notifySubscribers = true)`
- **对照（正确写法）**：`src/DeskBox/ViewModels/WidgetViewModel.Operations.cs:1033-1044` — `_settingsService.UpdateWidget(Config, notifySubscribers: false)`。
- **触发**：拖动/缩放 QuickCapture 窗口（每次落盘）。
- **影响**：每次落盘广播 `SettingsChanged` → 本 VM 的 `OnSettingsChanged`（`QuickCaptureWidgetViewModel.SettingsAndRefresh.cs:93-113`）→ `RefreshAppearanceFromSettings()` 对**全部** `Items` 逐个 `UpdateAppearance`/`UpdateSearchText`（`:115-135`），以及 `ApplyTabVisibilityFromSettings()`（`:137-154`，其中**可能改写 `SelectedView`**，进而触发 `ScheduleCurrentViewSave`）。同时波及所有其它 `SettingsChanged` 订阅者（16 个 section editor 的 `Refresh()`）。
- **根因**：`WidgetViewModel` 显式传了 `false`，QuickCapture 三个方法没有对齐。
- **修法**：三处都补 `notifySubscribers: false`。
- **升级条件**：若确认 `ApplyTabVisibilityFromSettings` 在拖动过程中改写 `SelectedView` 可复现，则本条升 P2（用户拖动窗口时列表视图被切换 + 一次多余保存）。

---

### R19-S4-11 · P3 · 多处 `DispatcherQueue.TryEnqueue(...)` 返回值被忽略

- **置信度**：100%（代码事实）；后果为静默丢更新，可观测性弱。
- **位点**（`TryEnqueue` 后既不检查 bool 也不设"脏"标志）：
  - `src/DeskBox/ViewModels/WeatherWidgetViewModel.cs:930-934` — `OnSettingsChanged` 重入时 `_dispatcherQueue.TryEnqueue(OnSettingsChanged); return;`
  - `src/DeskBox/ViewModels/MusicWidgetViewModel.cs:722, 753, 773, 790` — 媒体事件 → 刷新
  - `src/DeskBox/ViewModels/QuickCaptureWidgetViewModel.cs:35, 207, 224`；`QuickCaptureWidgetViewModel.SettingsAndRefresh.cs:29, 102`
- **影响**：队列关闭/失败时更新被静默丢弃。对 Music 尤其明显：`ScheduleDebouncedMediaRefresh`（`MusicWidgetViewModel.cs:708-727`）在 `CanRunWindowMediaRefresh()` 为假时会**正确地**设 `_hiddenMediaStateDirty = 1`，但在 `TryEnqueue` 失败路径上**没有**同等兜底 → 该次媒体状态变化永久丢失，且下次 reveal 不会补刷（`ShouldRefreshAfterReveal` 依赖 `hasHiddenChanges`，`MusicWidgetViewModel.Lifecycle.cs:100-108`）。
- **根因**：把 `TryEnqueue` 当作"一定成功"的 API。
- **修法**：统一包一个 `private void EnqueueOrMarkDirty(Action action)` 辅助方法，失败时置脏标志；Music 侧复用已有的 `_hiddenMediaStateDirty`。
- **同根位点**：`TodoReminderService.cs:677-716` 也忽略 `TryEnqueue` 结果，但那里是"发布方尽力而为"，可接受。

---

### R19-S4-12 · P3 · Weather/Music VM 在 `Dispose()` 中处置**注入**的 service（所有权倒置）

- **置信度**：代码事实 100%；**当前不可达**（唯一构造点都走自建分支）。
- **位点**：
  - `src/DeskBox/ViewModels/WeatherWidgetViewModel.cs:803` — `_weatherService.Dispose();`
  - `src/DeskBox/ViewModels/MusicWidgetViewModel.cs:621` — `_musicSessionService.Dispose();`
  - 注入点：`src/DeskBox/Controls/WidgetContents/WeatherWidgetContentAdapter.cs:20-28`（`WeatherService? weatherService` 参数，`weatherService ?? new WeatherService()`）；`MusicWidgetContentAdapter.cs:18-26`（同形）
- **影响**：若将来有调用方注入共享实例（例如"多天气窗口共用一个 `WeatherService` 缓存"），VM 销毁时会把**别人拥有的**对象 Disposed，后续使用者抛 `ObjectDisposedException`。
- **反向求证**：`WeatherService` 构造点 grep 只有 `CitySearchService.cs:98`、`AotWeatherSurfaceFixture.cs:33`、`WeatherWidgetContentAdapter.cs:26`；`MusicSessionService` 构造点只有 `MusicWidgetContentAdapter.cs:24`。**所有现存路径都走 `?? new ...` 自建分支**，因此今天是安全的。故为 P3（契约隐患），非 P2。
- **修法**：VM 记录 `private readonly bool _ownsService;`（构造时 `service is null` 则为 true），`Dispose()` 里 `if (_ownsService) _service.Dispose();`。或者更简单：让 adapter 负责 dispose，VM 不 dispose。
- **同根位点**：`MusicWidgetViewModel.cs:114` 的 `_musicVolumeService = musicVolumeService ?? new MusicVolumeService()` 是**正确**的——`MusicVolumeService`（`src/DeskBox/Services/MusicVolumeService.cs:14`）不实现 `IDisposable`，所以无需区分所有权（记入 §4.2 排除项）。

---

### R19-S4-13 · P3 · `QuickCaptureWidgetViewModel.SyncVisibleItems` 增量插入分支未登记索引

- **置信度**：代码事实 100%；触发需 `visibleItems` 出现重复 Id（当前不可达）。
- **位点**：`src/DeskBox/ViewModels/QuickCaptureWidgetViewModel.ItemSync.cs:81-166`。
- **代码事实**：增量路径先 `RemoveAt` 尾部非可见项，再建 `currentIndexById`，随后按目标下标逐项 `Items.Insert(targetIndex, viewModel)` 或 `Items.Move(currentIndex, targetIndex)` 并重编 `[lo..hi]`；**`Insert` 分支没有写回 `currentIndexById[viewModel.Id]`**。
- **影响**：若同一 Id 在 `visibleItems` 中出现两次，第二次会走 `Insert` 再插一遍 → `Items` 里出现重复 VM，`ListView` 报重复项或渲染错乱。
- **反向求证**：检查了 `visibleItems` 的构造——搜索分支 `activeItems.Concat(recentItems)`（`:54-60`）是**两个互斥集合的拼接**（活跃 vs 已归档），正常不会重复；`shouldRebuildCollection` 的重建阈值（`existingVisibleOverlap < Math.Min(...) / 2`）也会在异常情况下走全量重建。因此当前不可达，P3。
- **修法**：`Insert` 分支后补 `currentIndexById[viewModel.Id] = targetIndex;` 并按需重编。这是零成本的加固。

---

### R19-S4-14 · P3 · `SetCompletedAsync` 插入下一 occurrence 前未归一化排序号

- **置信度**：代码事实 100%；影响为可见顺序瞬时不一致。
- **位点**：`src/DeskBox/ViewModels/TodoWidgetViewModel.ItemOperations.cs:146`（`Items.Insert(Math.Clamp(currentIndex + 1, 0, Items.Count), nextViewModel)`）与 `:164`（`RefreshVisibleItems(item)`）。
- **触发**：完成一条重复任务。
- **影响**：新 occurrence 继承 `TryCreateNextOccurrence` 给的 `SortOrder`，在 `:146` 插入与 `:164` 的 `RefreshVisibleItems` 之间没有 `NormalizeSortOrders()`（对比 `AddItemAsync` 在 `:82` 有）。`CompareVisibleItems`（`FilteringAndAppearance.cs:565-591`）按 `SortOrder` 排序，因此新 occurrence 可能出现在与插入位置不符的地方，直到下一次任何触发 `NormalizeSortOrders` 的操作。
- **修法**：`:146` 之后、`:164` 之前补 `NormalizeSortOrders();`（与 `AddItemAsync` 对齐）。
- **同根位点**：`SetCompletedAsync` 的 `Items.Insert` 用了 `Math.Clamp` 兜底，说明作者已意识到下标风险，但漏了排序号。

---

### R19-S4-15 · P3 · `CurrentViewSaveTimer_Tick` 用 `Task.Run` 做落盘

- **置信度**：100%（代码事实）。
- **位点**：`src/DeskBox/ViewModels/QuickCaptureWidgetViewModel.ViewScheduling.cs:88-108` — `_ = Task.Run(async () => { try { await _quickCaptureService.SetCurrentViewAsync(view); } catch (Exception ex) { App.Log($"[QuickCapture] Failed to save current view: {ex}"); } });`
- **影响**：① 保存顺序不受控（连续切换视图时，后发的保存可能先落盘）；② `SetCurrentViewAsync` 若在该线程 raise `Changed`，会以非 UI 线程进入 `OnQuickCaptureChanged`——目前被 `HasThreadAccess` 检查兜住（`SettingsAndRefresh.cs:14-34`），但这依赖服务实现细节而非契约；③ `Task.Run` 返回的 Task 被 `_ =` 丢弃，异常只靠内部 catch。
- **根因**：把"避免阻塞 UI 线程"误当作"必须换线程"；`SetCurrentViewAsync` 是 IO 型异步，本可直接 `await`。
- **修法**：改为 `private async void CurrentViewSaveTimer_Tick(...)` 之外的形状——即保留 `_ = SaveCurrentViewAsync(view)`，其中 `SaveCurrentViewAsync` 直接 `await _quickCaptureService.SetCurrentViewAsync(view)`（不加 `Task.Run`），并用现有的 `LogQuickCaptureFailure()` 扩展方法（`QuickCaptureWidgetViewModel.cs:557-571`）挂异常观察。若确实需要串行化，用 `SemaphoreSlim(1,1)`。
- **同根位点**：`QuickCaptureWidgetViewModel.cs:562` 的 `task.ContinueWith` 是同一"不 await、只挂日志"的模式，但它是纯观察器，可接受。

---

### R19-S4-16 · P3 · `*ItemsSource` 每次 get 返回新数组，使 `SynchronizeVisibleItems` 的增量同步白做

- **置信度**：代码事实 100%；影响为性能与滚动位置。
- **位点**：
  - `src/DeskBox/ViewModels/TodoWidgetViewModel.cs:117-120` — `VisibleItemsSource => VisibleItems.Cast<object>().ToArray()`（注释 117-119 声明这是 AOT/ABI 要求）
  - `src/DeskBox/ViewModels/TodoItemViewModel.cs:91` `StepItemsSource`、`:98` `AttachmentItemsSource`
  - `src/DeskBox/ViewModels/QuickCaptureWidgetViewModel.cs:62` `VisibleItemsSource`
  - raise 点：`TodoWidgetViewModel.FilteringAndAppearance.cs:138` — `RefreshVisibleItems` 末尾 `OnPropertyChanged(nameof(VisibleItemsSource));`
- **影响**：`RefreshVisibleItems` 内部精心做了最小变更 diff（`SynchronizeVisibleItems`，`FilteringAndAppearance.cs:142-186`：尾部 `RemoveAt` / `Move` / `Insert`，按引用比较），但紧接着 raise 一个**每次 get 都返回全新数组**的属性 → `ListView` 收到 `ItemsSource` 变更后**丢弃并重建全部容器**，滚动位置与选中态一并丢失。增量 diff 的收益被完全抵消。
- **反向求证**：`TodoWidgetContent.xaml:217` 确实绑定 `ItemsSource="{Binding VisibleItemsSource}"`，所以 raise 是必要的（否则列表不更新）。这不是"错误"，而是**设计意图冲突**：AOT 要求投影成 `object[]`，与"保留容器"不可兼得。因此定 P3（可维护性/性能），不是功能缺陷。
- **修法**（择一）：① 接受现状，在 `SynchronizeVisibleItems` 处加注释说明"增量 diff 仅对 `VisibleItems` 自身的 `CollectionChanged` 订阅者有效，`ListView` 走全量重建"，避免后续维护者误以为有收益；② 若可放宽 AOT 约束，改用 `IObservableVector<object>` 包装。
- **同根位点**：`QuickCaptureWidgetViewModel.ItemSync.cs:14-79` 的 `RefreshFromDataAsync` 里 raise `VisibleItemsSource` 与 `SyncVisibleItems` 并存——同一冲突。

---

## 3 观察项

> 不立案，但值得记录，供后续轮次参考。

### 3.1 `_ = ` 丢弃 Task 的 114 处的归类

逐条看过（文件:行清单见 §6 的 grep 命令输出）。分三类：

1. **纯 UI 编排**（约 70 处）：如 `WidgetViewModel.SortingAndWatchers.cs:338` 的 `_ = ProcessFolderChangedAsync(changeBatch);`——被调方法内部有完整 `try/catch` 并 `App.Log`（`:341-435`），且有 `_folderRefreshGate` 串行化。**安全**。
2. **已有异常观察器**（约 20 处）：`QuickCaptureWidgetViewModel` 的 `.LogQuickCaptureFailure()` 扩展（`QuickCaptureWidgetViewModel.cs:557-571`）。**安全**。
3. **无观察器、仅靠被调方法内部 catch**（约 24 处）：如 `WeatherWidgetViewModel.RefreshAndLayout.cs:33, 142, 204, 248`、`SettingsViewModel.FeatureOptions.cs:112, 178`、`SettingsViewModel.PreferenceCommands.cs:59`。被调方法都有 `catch (Exception)` + `App.Log`，**无未观察异常**，但**没有任何"失败可被上层感知"的通道**——失败对用户完全静默。这属于产品级可观测性问题，不是代码缺陷。

### 3.2 `Task.Run` 的 7 处

| 位点 | 判定 |
|---|---|
| `WidgetViewModel.Operations.cs:79`（`PartitionDisplayableImportPaths`） | 正确：纯 CPU/IO 分区，结果回到 UI 线程使用 |
| `WidgetViewModel.ItemHydration.cs:80, 91, 121` | 未深读（§1.3 空白） |
| `WidgetViewModel.Navigation.cs:191`（`FolderNavigationPathPolicy.TryResolve`） | **正确且是范式**：`await` 之后立刻重新校验 `_isDisposed`、`MappedFolderPath`、`_mappedFolderTraversalPath`（`:199-205`），避免 await 期间状态漂移 |
| `SearchPopupViewModel.cs:759, 771, 782, 1512` | 未深读（§1.3 空白） |
| `SettingsViewModel.FileStackOptions.cs:27` | 未深读 |
| `QuickCaptureWidgetViewModel.ViewScheduling.cs:97` | **立案 R19-S4-15** |

### 3.3 其它观察

- `TodoWidgetViewModel.InitializeAsync`（`ItemOperations.cs:11-35`）**无重入守卫、无 `_isDisposed` 守卫**。两次并发调用不会产生重复项（`await _store.LoadAsync()` 之后到方法结束全是同步代码，不存在 await 交错点），因此不立案；但缺少 `_isDisposed` 守卫意味着 Dispose 后仍可被 `RefreshAsync` 触发一次整表重载。
- `QuickCaptureWidgetViewModel.RefreshFromDataAsync`（`ItemSync.cs:14-79`）返回 `Task.CompletedTask` 却被 `await`——签名谎报异步，属可维护性。
- `MusicWidgetViewModel` 的 `_dispatcherQueue` 可能为 `null`（`TryGetCurrentDispatcherQueue()` 在 `COMException` 时返回 null，`:117`）。此时媒体事件处理器会**直接在线程池线程**上改 `ObservableCollection` 与属性。当前 `_progressTimer` 也因此不创建（`:128-136`），说明作者已把"无队列"视为降级态；但降级态下跨线程改 observable 是真实风险。未立案是因为无法证明 `TryGetCurrentDispatcherQueue()` 在真实启动路径上会返回 null（需要运行时取证，超出纯静态范围）。
- `TodoWidgetViewModel` **不订阅 `SettingsService.SettingsChanged`**（ctor `:86-107` 只订阅 `LanguageChanged`）。这不是缺陷：设置变更经 `TodoSettingsCoordinator`（`src/DeskBox/Services/TodoSettingsCoordinator.cs`）+ adapter 的 `ApplyAppearance()`（`TodoWidgetContentAdapter.cs:85-88`）下发。记入 §4.4 契约。
- `TodoWidgetViewModel.FilteringAndAppearance.cs:112` 附近的 `async void` 字样**只是注释**，全层无真实 `async void`。
- `SettingsViewModel.SaveAsync`（`SettingsViewModel.cs:351-355`）标注 `[RelayCommand]`，`AsyncRelayCommand` 默认 `AllowConcurrentExecutions = false`，因此该命令天然不可重入。**正确**。
- `WidgetViewModel.ItemMutationBatch.cs` 的批处理抑制标志（`_itemMutationBatchDepth`）配对完整：`EnterItemMutationScope` 返回 `IDisposable`，所有调用点都用 `using` 或 `try/finally`（`Operations.cs:214/273`、`:353`、`:681-711`、`SortingAndWatchers.cs:341-435`）。**未见漏配对**。

---

## 4 契约与架构隐患（含已排除候选）

### 4.1 本次审查中**被自己推翻**的 3 条假设（不计立案）

| 假设 | 推翻证据 |
|---|---|
| `TodoWidgetViewModel.SaveFailed` 事件**无任何订阅者**，保存失败完全静默 | 订阅方在 `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:183`（`EnsureSaveFailedFeedbackWiring();`，在 `TodoWidgetContent_Loaded` 内）与 `TodoWidgetContent.EditingAndUndo.cs:552`；实现 `:562-579`，处理器 `:581-590` 弹 `Common.OperationFailedRetry` 错误 toast。**误判来源**：早期用的是 PowerShell `src\DeskBox\**\*.cs` 通配，该写法在 `Select-String -Path` 下**只匹配一层目录**，漏掉了 `Controls\WidgetContents\**`。后续所有跨文件 grep 已改用 ripgrep。 |
| `UndoLastActionAsync` / `DismissUndo` **无调用者**，是死代码 | 调用方在 `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.EditingAndUndo.cs:445`（`UndoButton_Click`）、`:462`（toast action lambda）、`:538`（`HideUndoToast`）。同一误判来源。 |
| 提醒服务在**非 UI 线程**修改 `ObservableCollection` | `src/DeskBox/Services/TodoReminderService.cs:677-716` 的 `PublishStoreChanged` 已 `TryEnqueue` 到 UI 线程（`if (_dispatcherQueue is null \|\| _dispatcherQueue.HasThreadAccess) { Raise(); return; } _dispatcherQueue.TryEnqueue(Raise);`），且对每个订阅者单独 `try/catch`。 |

**教训（写入台账）**：`Select-String -Path` 的 `**` 不是递归。跨目录取证必须用 ripgrep 语义的工具。

### 4.2 已排除的候选（曾疑似缺陷，经反向求证不成立）

| 候选 | 排除理由 |
|---|---|
| `WidgetViewModel._folderRefreshGate`（`WidgetViewModel.cs:41`）在 `Dispose()` 中未 dispose | `SemaphoreSlim` 只有访问过 `AvailableWaitHandle` 才持有 OS 句柄；本处从未访问，`Dispose()` 无可释放资源。且 `WidgetViewModel.cs:454-456` 的注释明确说明"不 dispose 是为了不让已在等待 debounce 回调的 continuation 踩空"——**这是正确的取舍**，不是遗漏。 |
| `TodoWidgetViewModel._tombstones` 在撤销后残留 `IsDeleted = true` 的旧对象 | `SaveAsync` 用 `liveIds`（从 `Items` 取）过滤 tombstone（`FilteringAndAppearance.cs:92-96`），复活的 Id 会被自动剔除。**安全**。 |
| `SettingsViewModel.Dispose()` 未 dispose 16 个 section editor | grep 证明它们**都不实现 `IDisposable`**：`AppearanceSettingsViewModel`/`CapsuleSettingsViewModel`/`InteractionSettingsViewModel`/`FileDisplaySettingsViewModel`/`FileStackSettingsViewModel`/`GroupNavigationSettingsViewModel`/`FeatureWidgetsSettingsViewModel`/`MusicSettingsViewModel`/`ManagedStorageSettingsViewModel`/`PerformanceSettingsViewModel` 全部 `: ObservableObject`，`MaintenanceSettingsViewModel` 是普通类。`_todoSettings.Dispose()` 与 `_backupSettings.Dispose()` 被显式调用，说明作者是按 `IDisposable` 逐个处理的。**正确**。 |
| `MusicWidgetViewModel` 未 dispose `_musicVolumeService` | `src/DeskBox/Services/MusicVolumeService.cs:14` — `public sealed class MusicVolumeService`，**不实现 `IDisposable`**。无需 dispose。 |
| `TodoWidgetContentAdapter.Dispose(bool)`（`:256-268`）未调 `base.Dispose(disposing)` | `WidgetContentAdapterBase.cs:151` 的 `protected virtual void Dispose(bool disposing)` 是空实现，基类清理在 `Dispose()`（`:135-144`）里先置 `_isDisposed` 再调虚方法。子类不调 base 是设计。 |
| `TodoStepViewModel.SortOrder` 直写 `_step.SortOrder` 是否绕过 model 同步 | 直写的就是 model 本身（`get => _step.SortOrder;`），`DeleteStepAsync` 的重编号（`DetailAndAttachments.cs:211-231`）因此能落到 `TodoItem.Steps`。**正确**，且是必要的。 |
| `WeatherWidgetViewModel` 的 `DailyForecast`/`HourlyForecast` 元素（`WeatherDayViewModel`/`WeatherHourViewModel`，`:1005`/`:1026`）用普通自动属性、无 `INPC` | 两个集合每次刷新都 `Clear()` + 重新 `Add`（`DataProcessing.cs:451-505`、`:534-577`），从不就地修改元素。**安全**。 |
| `TodoWidgetViewModel.CompareVisibleItems` 的 tie-break 用 `right.UpdatedAt.CompareTo(left.UpdatedAt)`（降序）是否与 `SortDescending` 冲突 | Todo 的排序不暴露用户可切换的方向，`Config.SortDescending` 只属于 File widget（`WidgetViewModel.SortingAndWatchers.cs:1007-1037`）。**无冲突**。 |

### 4.3 线程亲和性：全层结论

**没有发现任何一处 `ObservableCollection` 在非 UI 线程被直接修改。** 证据链：

1. 18 个 `ObservableCollection` 字段的写点全部集中在 `RefreshVisibleItems`/`SyncVisibleItems`/`Populate*`/`Apply*` 这类同步方法内。
2. 这些方法的所有异步调用者都在 `await` 之后**重新回到 UI 线程**（WinUI 的 `DispatcherQueueSynchronizationContext` 默认捕获），且全层 `ConfigureAwait` 命中数为 **0**——这意味着**没有任何一处刻意逃回线程池**，这是本层线程安全的根本保障。
3. 唯一可能从后台线程进入的入口（提醒服务 → `ApplyExternalStoreChange`）已在发布方 `TryEnqueue`（`TodoReminderService.cs:677-716`）。
4. 音乐/天气的媒体/设置事件入口都有 `if (_dispatcherQueue is not null && !_dispatcherQueue.HasThreadAccess) { TryEnqueue(...); return; }` 前置（`WeatherWidgetViewModel.cs:930-934`、`MusicWidgetViewModel.cs:722/753/773/790`）。返回值忽略是 R19-S4-11，但**线程亲和性本身是守住的**。

`ConfigureAwait(0 处)` 这一点值得写进架构约束：**ViewModels 层禁止使用 `ConfigureAwait(false)`**，否则上述全部结论失效。建议在 `docs/architecture/` 里明文记录。

### 4.4 事件订阅/退订的配对账（76 `+=` vs 48 `-=`）

差额 28 处全部落在下列三类，**均无泄漏**：

1. **由父对象持有、生命周期与订阅者同长**：`SettingsViewModel` ctor（`:295-349`）对 16 个 section editor 的 `*UserChanged +=`；这些 editor 由 `SettingsViewModel` 自己 new 并持有，`Dispose()` 时整体不可达，无需退订。
2. **多态订阅点，按实例退订**：`TodoWidgetContent.xaml.cs:135-150` 的 `ViewModel` setter 会先对旧值退订再对新值订阅（`-=` 在 setter 的替换分支里，不在 `Dispose` 里），因此 `-=` 计数低于 `+=`。
3. **`_localizationService.LanguageChanged` / `_settingsService.SettingsChanged`**：每个 VM 各订阅一次、各退订一次，成对。

**唯一值得记录的契约隐患**：`TodoWidgetViewModel` 不订阅 `SettingsService.SettingsChanged`（见 §3.3），其设置同步完全依赖 `TodoSettingsCoordinator` + adapter 的 `ApplyAppearance()`。若将来有人删掉 coordinator 的转发，Todo 设置会静默失效，而 VM 层不会有任何编译期或运行期提示。

### 4.5 架构隐患：`InitializeAsync` 与 `RefreshAsync` 语义重叠

`TodoWidgetContentAdapter.cs:75-83` 让 `InitializeAsync` 与 `RefreshAsync` 完全相同；`WeatherWidgetContentAdapter`/`GlanceWidgetContentAdapter`/`PomodoroWidgetContentAdapter` 则把 `RefreshAsync` 映射到 VM 的 `RefreshAsync`（一个**轻量重取**）。Todo 是唯一把 `RefreshAsync` 映射成"整表重载"的适配器。

`IWidgetContent` 契约里 `RefreshAsync` 的语义应当是"重新取数并就地更新"，而不是"丢弃状态重新初始化"。这是 R19-S4-03 的架构级根因，建议在架构文档中把两个方法的语义差异写成硬约束，并在 `WidgetContentAdapterBase` 的 XML 注释里补上。

---

## 5 统计

### 5.1 立案分布

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 4 | R19-S4-01、02、03、04 |
| P3 | 12 | R19-S4-05、06、07、08、09、10、11、12、13、14、15、16 |
| **合计** | **16** | |

### 5.2 按主题分布

| 主题 | 条数 | 编号 |
|---|---|---|
| 派生状态/时钟新鲜度 | 2 | 01、14 |
| 重新物化/状态丢失 | 3 | 02、03、04 |
| 抑制标志/通知机制 | 2 | 05、07 |
| 生命周期/所有权 | 1 | 12 |
| 跨线程编排 | 2 | 11、15 |
| 集合投影/增量同步 | 1 | 16 |
| 错误处理/失败记录 | 1 | 09 |
| 设置持久化副作用 | 1 | 10 |
| 死代码/误导 | 2 | 06、08 |

### 5.3 按置信度

- 高（代码事实确定 + 现实可达）：10 条（01、02、03、04、06、07、08、09、11、14）
- 中（代码事实确定 + 可达性需运行时确认）：4 条（05、10、13、15）
- 低（代码事实确定 + 当前不可达，属契约隐患）：2 条（12、16）

### 5.4 反向求证产量

- 立案 16 条
- 推翻并写入 §4.1：3 条（其中 2 条是**工具误用**造成的假阳性，1 条是真实的正向证据）
- 排除并写入 §4.2：8 条
- 降级（P2 → P3）：1 条（R19-S4-05）
- **假阳性率教训**：本次 3 条被推翻的假设中有 2 条源于同一次 grep 工具误用。已在 §4.1 记录。

---

## 6 复核命令

> 全部为只读命令，可在 `E:\DeskBox` 下直接执行。`rg` 指 ripgrep；若环境只有 PowerShell，用等价 `Select-String`，但**不要**用 `-Path 'dir\**\*.cs'`（该写法不递归，见 §4.1）。

```powershell
# R19-S4-01：Todo 全域无日界/时钟 timer
rg -n "DayChanged|DateChanged|Midnight|AddDays\(1\)|_dayTimer|DispatcherTimer" src/DeskBox/ViewModels/TodoWidgetViewModel*.cs src/DeskBox/ViewModels/TodoItemViewModel.cs src/DeskBox/Controls/WidgetContents/TodoWidgetContent*.cs
# 预期：ViewModels 侧零命中；Controls 侧只命中 TodoWidgetContent.DetailNotesAndSteps.cs:12 的 _notesAutosaveTimer
# 对照：同仓库已有范式
rg -n "_stackDateBoundaryTimer|GlanceCalendarDayChangePolicy" src/DeskBox/ViewModels/
# 绑定证据
rg -n "DueStatusText|DueStatusNormalVisibility|DueStatusOverdueVisibility|MetadataDueDateText" src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml

# R19-S4-02：ApplyExternalStoreChange 的早退 return
#   人工阅读 src/DeskBox/ViewModels/TodoWidgetViewModel.cs 的 758-840 行，
#   确认 782 行的 return 位于 insertedItem 分支（810-829）之前且在同一方法体内。
rg -n "ApplyExternalStoreChange|insertedItem is not null" src/DeskBox/ViewModels/TodoWidgetViewModel.cs

# R19-S4-03：RefreshAsync == InitializeAsync
rg -n "public override Task (InitializeAsync|RefreshAsync)" src/DeskBox/Controls/WidgetContents/*.cs
rg -n "await adapter.RefreshAsync\(\)" src/DeskBox/App.xaml.cs
rg -n "SelectedDetailItem = null|IsCreatingDetailItem = false" src/DeskBox/ViewModels/TodoWidgetViewModel.ItemOperations.cs

# R19-S4-04：撤销整表还原 + 无 mutator 使快照失效
rg -n "UndoLastActionAsync|DismissUndo|_undoSnapshot" src/DeskBox/ViewModels/TodoWidgetViewModel*.cs src/DeskBox/Controls/WidgetContents/TodoWidgetContent*.cs

# R19-S4-05：抑制标志复位不对称
rg -n "_isApplyingSettingsSnapshot" src/DeskBox/ViewModels/
# 预期：SettingsSync.cs:68 置 true / :148 无条件 false；
#       FeatureOptions.cs:216/:257、PreferenceCallbacks.cs:73/:82、HoverActions.cs:69/:80/:116/:140 均为 was* 保存-恢复

# R19-S4-06：同一字形的两个分支
rg -n "MarkerGlyph" src/DeskBox/ViewModels/TodoItemViewModel.cs

# R19-S4-07：用 IsInitialized 当重绘信号
rg -n "OnPropertyChanged\(nameof\(IsInitialized\)\)" src/DeskBox/ViewModels/

# R19-S4-09：失败项错位
rg -n "DeleteDroppedPathsForBinAsync" src/DeskBox/ViewModels/WidgetViewModel.Operations.cs
#   人工阅读 964-1031，确认 catch 内只用 targets[0]

# R19-S4-10：默认 notifySubscribers: true
rg -n "UpdateWidget\(Config\)" src/DeskBox/ViewModels/QuickCaptureWidgetViewModel.cs
rg -n "UpdateWidget\(Config, notifySubscribers: false\)" src/DeskBox/ViewModels/WidgetViewModel.Operations.cs
rg -n "public void UpdateWidget" src/DeskBox/Services/SettingsService.cs

# R19-S4-11：TryEnqueue 返回值被忽略
rg -n "TryEnqueue" src/DeskBox/ViewModels/ | rg -v "if \("

# R19-S4-12：所有权倒置
rg -n "_weatherService.Dispose\(\)|_musicSessionService.Dispose\(\)" src/DeskBox/ViewModels/
rg -n "weatherService \?\? new WeatherService\(\)|musicSessionService \?\? new MusicSessionService\(\)" src/DeskBox/Controls/WidgetContents/

# R19-S4-13 / 16：集合投影与增量同步
rg -n "currentIndexById" src/DeskBox/ViewModels/QuickCaptureWidgetViewModel.ItemSync.cs
rg -n "Cast<object>\(\).ToArray\(\)" src/DeskBox/ViewModels/

# R19-S4-14：插入后未 NormalizeSortOrders
rg -n "NormalizeSortOrders\(\)|Items.Insert" src/DeskBox/ViewModels/TodoWidgetViewModel.ItemOperations.cs

# R19-S4-15：Task.Run 落盘
rg -n "Task.Run" src/DeskBox/ViewModels/

# §4.3 线程结论的复核
rg -n "ConfigureAwait" src/DeskBox/ViewModels/     # 预期 0 命中
rg -n "async void" src/DeskBox/ViewModels/          # 预期仅 1 条注释命中
```

---

## 7 自评

### 7.1 强项

- **反向求证真的执行了**。3 条早期假设被推翻（§4.1），其中 2 条是同一个 grep 工具误用导致的假阳性——把工具缺陷当成代码缺陷，是静态审查里最容易写进台账的脏数据。这次把它连同根因（`Select-String -Path` 的 `**` 不递归）一起记下来了。
- **没有为了凑数立案**。8 条候选被明确排除并给出排除理由（§4.2），包括最容易误报的 `SemaphoreSlim` 未 dispose、section editor 未 dispose、`base.Dispose` 未调用这三类。
- **每条立案都能被一条 grep 或一次定点阅读复核**，且给出了预期输出（§6）。
- **级别判定克制**：没有 P0/P1。本层确实没有"必然触发且破坏数据/安全/崩溃"的路径，这一点本身对台账有价值——它说明跨线程与 `async void` 这两个高危形状在本层是被守住的。

### 7.2 弱项与已知风险

1. **覆盖不均**。深读集中在 Todo（3,095 行）与 Weather（2,424 行）与 Widget 基类（2,770 行）与 Music（1,280 行），而 **`SearchPopupViewModel.cs`（1,350 行）完全未深读**，`GlanceWidgetViewModel.cs`（1,068 行）只读了日界机制那 40 行。这两个文件都含 `Task.Run` + `lock` + 大量 `_ =`，是 P1 级缺陷的合理藏身处。**S4 的结论不能外推到它们。**
2. **可达性判定有 4 条依赖运行时**（05、10、13、15）。纯静态审查无法证明"`SyncPresentation()` 是否会同步触发 `SettingsChanged`"（R19-S4-05）或"`ApplyTabVisibilityFromSettings` 是否真的会在拖动中改写 `SelectedView`"（R19-S4-10）。这两条的级别有升级空间，需要在允许运行的轮次里补证。
3. **R19-S4-02 的可达性我给了"中"而不是"高"**。它依赖"`changedItem` 不在 `Items` 而 `insertedItem` 非空"这个组合，我没有在 `TodoReminderService` 的调用链上找到**必然**制造该组合的路径（只找到了合理的可能性）。如果复核方能在 `TodoReminderService` 里找到"完成重复任务时 `changedItem` 已被用户删除"的真实路径，这条应升 P1（因为它最终导致磁盘数据丢失）。
4. **没有读 `src/DeskBox/Features/**`**（不在 S4 范围）。这直接限制了 R19-S4-05 的可达性判定，也让 `SettingsViewModel` 的 16 个 section editor 内部逻辑成为盲区。
5. **未做跨层归因**。例如 R19-S4-03 的根因一半在 `IWidgetContent` 契约（`RefreshAsync` 的语义），一半在 VM 实现。我按 S4 范围只在 VM 侧立案，但修法建议里指出了契约层。

### 7.3 给下一轮的建议

- 优先补 `SearchPopupViewModel.cs` 与 `GlanceWidgetViewModel.cs` 的深读（合计 2,418 行，是全层最大的两个空白）。
- 把 §4.3 的"ViewModels 层禁止 `ConfigureAwait(false)`"写成架构硬约束——它是本层线程安全结论的唯一支点，目前只靠"没人写过"来维持。
- 把 §4.5 的 `InitializeAsync` vs `RefreshAsync` 语义差异写进 `WidgetContentAdapterBase` 的 XML 注释，否则下一个适配器作者会重复 Todo 的错误。
