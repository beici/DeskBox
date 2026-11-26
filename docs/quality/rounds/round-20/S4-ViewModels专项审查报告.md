# Round 20 · S4 ViewModels 专项审查报告

- 审查段：S4（`src/DeskBox/ViewModels/`）
- 审查方式：**纯静态**（只读源码 + grep，未运行应用、未 build/test、未修改任何源码/配置/脚本/测试）
- 审查基线：`git HEAD = 61213206 fix(review): §9 round-3 upgrades approved by the user (flush chains, diagnostics throttle, off-thread freeze capture)`（2026-10-25）
- **基线声明（重要）**：工作区存在 **20 个未提交改动的 ViewModels 文件（合计 +271 / −35）**：`MusicWidgetViewModel.MediaInfo.cs`、`MusicWidgetViewModel.Playback.cs`、`MusicWidgetViewModel.cs`、`PomodoroWidgetViewModel.cs`、`QuickCaptureItemViewModel.cs`、`QuickCaptureWidgetViewModel.SettingsAndRefresh.cs`、`SettingsViewModel.AboutAndUpdates.cs`、`SettingsViewModel.AppearanceOptions.cs`、`SettingsViewModel.FeatureOptions.cs`、`SettingsViewModel.PreferenceCommands.cs`、`TodoItemViewModel.cs`、`TodoWidgetViewModel.DetailAndAttachments.cs`、`TodoWidgetViewModel.EditingAndUndo.cs`、`TodoWidgetViewModel.FilteringAndAppearance.cs`、`WeatherWidgetViewModel.DataProcessing.cs`、`WeatherWidgetViewModel.cs`、`WidgetStackItem.cs`、`WidgetViewModel.LayoutAndSettings.cs`、`WidgetViewModel.Operations.cs`、`WidgetViewModel.Stacks.cs`。本报告所有行号均基于**含未提交改动的工作区**。
- 去重依据：`docs/quality/defect-ledger.md` round-17/18/19 段 + `round-19/S4-ViewModels专项审查报告.md`。**R19 整改批（ledger:974-1007）已修的 11 条全部不在 S4**，故 R19-S4-01…16 若仍存在一律记"复核确认"。

---

## 0 摘要

本轮对 S4 立案 **19 条**：**P0 = 0，P1 = 0，P2 = 5，P3 = 14**。

- R19-S4-01…16 的处置结论：**11 条复核确认仍在**（01、02、03、04、05、06、07、08、09、14、15、16 中的对应项，见 §1.4 逐条表）、**1 条部分推翻**（S4-13 影响面缩小）、**4 条本轮未复核**（S4-10、S4-11、S4-12 及 S4-13 的剩余部分，见 §1.4）。
- 新发现 6 条，全部集中在 **SearchPopupViewModel**（R19 完全未深读的最大空白）与 **Settings 快照应用链**。
- 四条主线判断：
  1. **日界（focus ④）**：Todo 侧**依旧没有任何日界/分钟级刷新触发点**（R19-S4-01 未修）；本轮新增证据——`RefreshLocalizedText()` 甚至不 raise `IsOverdue`，所以连"切语言"这条唯一的批量刷新路径也留不下逾期样式。Glance 与文件栈**有**日界计时器，但都用 wall-clock tick 差算间隔，DST 春季跳变日会晚 1 小时（新立案 P3）。
  2. **乐观更新/失败回滚（focus ③）**：Todo 侧 **12 个以上变更命令全部忽略 `SaveAsync()` 的 bool 返回值**，一律 `return true`/返回计数；"成功"语义与实际落盘脱钩，只能靠旁路的 `SaveFailed` toast 提示，而成功文案已在同一次调用里发出（新立案 P2）。
  3. **异步命令重入（focus ②）**：QuickCapture 的 `_visibleItemsRefreshGeneration`、SearchPopup 的 `_searchGeneration`/`_recommendationGeneration`、Music 的 `_playbackRefreshGeneration` 是同一套**代数守卫**范本；反例是 Todo（全层无守卫）与 `CurrentViewSaveTimer_Tick` 的 `Task.Run`（无序落盘，R19-S4-15 复核确认）。
  4. **跨线程（focus ①）**：全层 `ConfigureAwait` 仍为 **0 处**；本层存在**三套并存的线程封送约定**（守卫/无守卫/发布方封送），当前唯一 `SetLanguage` 调用点在 UI 线程，故"语言变更 handler 无守卫"是潜伏项而非现网缺陷（见 §4 已排除候选 7）。
- 撤销语义（focus ⑤）：`UndoLastActionAsync` 仍是**整表快照恢复**（R19-S4-04 未修），且新增观察——它不恢复 `_expandedRecurringHistoryGroupKeys`，撤销后重复任务历史展开态丢失。

---

## 1 覆盖率

### 1.1 目录规模（本轮实测）

- `src/DeskBox/ViewModels/` = **68 个 `.cs` 文件，合计 26,830 行**（行数用 `(Get-Content <file>).Count` 逐文件统计；`Measure-Object -Line` 会漏计空行，不可用于行数）。
- **不存在 `FileWidgetViewModel.cs`**：File 组件由共享的 `WidgetViewModel.*`（8 个 partial，合计约 6,000 行）承担，R19 §7 提到的 "`FileService`/`OrganizerService`" 属 Services 段，不在 S4 范围。
- 行数 Top-10：`WidgetViewModel.Stacks.cs` 2602、`SearchPopupViewModel.cs` 1518、`GlanceWidgetViewModel.cs` 1159、`MusicWidgetViewModel.cs` 1152、`WidgetViewModel.Operations.cs` 1090、`WidgetViewModel.ItemHydration.cs` 1084、`WeatherWidgetViewModel.cs` 1044、`WidgetViewModel.SortingAndWatchers.cs` 1038、`TodoWidgetViewModel.cs` 853、`WeatherWidgetViewModel.DataProcessing.cs` 817。

### 1.2 本轮精读（逐行，可引用行号）

| 文件 | 行数 | 覆盖 |
|---|---|---|
| `ViewModels/TodoWidgetViewModel.cs` | 853 | 全文 |
| `ViewModels/TodoWidgetViewModel.EditingAndUndo.cs` | 319 | 全文 |
| `ViewModels/TodoWidgetViewModel.ItemOperations.cs` | 630 | 全文 |
| `ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs` | 767 | 全文 |
| `ViewModels/TodoItemViewModel.cs` | 731 | 全文 |
| `ViewModels/PomodoroWidgetViewModel.cs` | 572 | 全文 |
| `ViewModels/QuickCaptureWidgetViewModel.ViewScheduling.cs` | 109 | 全文 |
| `ViewModels/QuickCaptureWidgetViewModel.SettingsAndRefresh.cs` | 242 | 全文 |
| `ViewModels/SearchPopupViewModel.cs` | 1518 | :55-84、:180-379、:440-712、:955-1024、:1279-1518（约 46%） |
| `ViewModels/SettingsViewModel.cs` | 453 | :180-287（构造函数体） |
| `ViewModels/SettingsViewModel.SettingsSync.cs` | 220 | :20-164 |
| `ViewModels/SettingsViewModel.FileStackOptions.cs` | 119 | :1-70 |
| `ViewModels/QuickCaptureWidgetViewModel.Operations.cs` | 682 | :1-120 |
| `ViewModels/QuickCaptureWidgetViewModel.ItemSync.cs` | 293 | :112-181 |
| `ViewModels/GlanceWidgetViewModel.cs` | 1159 | :940-1069（时钟/日界/计时器） |
| `ViewModels/MusicWidgetViewModel.cs` | 1152 | :20-119、:820-909 |
| `ViewModels/WidgetViewModel.cs` | 483 | :431-483（Dispose） |
| `ViewModels/WidgetViewModel.Stacks.cs` | 2602 | :1794-1811、:2525-2602 |
| `ViewModels/WidgetViewModel.Operations.cs` | 1090 | :960-1054 |

跨段取证（只为确认契约，不计入 S4 覆盖）：`Controls/WidgetContents/TodoWidgetContentAdapter.cs:75-83`、`Controls/WidgetContents/TodoWidgetContent.EditingAndUndo.cs:520-591`、`Controls/WidgetContents/TodoWidgetContent.xaml.cs:179-183`、`App.xaml.cs:3259-3288`、`App.xaml.cs:7285-7344`、`Services/LocalizationService.cs:30/143-161`。

**精读合计约 5,900 行 / 26,830 行 ≈ 22%**；其余文件做了**结构级 grep 扫描**（100% 覆盖文件清单、类型声明、`IDisposable`、计时器、`ConfigureAwait`、`Task.Run`、`async void`、事件订阅）。

### 1.3 未覆盖空白（明确列出，供 Round 21 接力）

1. `WidgetViewModel.ItemHydration.cs`（1084）、`Windowing.cs`、`SortingAndWatchers.cs`（1038）、`LayoutAndSettings.cs`、`AddedAt.cs`、`Navigation.cs`、`ItemMutationBatch.cs` —— File 组件的批量/水合/排序链完全未读。**这是本层最大空白。**
2. `WeatherWidgetViewModel.cs`（1044）+ `DataProcessing.cs`（817）+ `RefreshAndLayout.cs` —— 只做了 timer 定位（`:26 _refreshTimer`、`:713 _refreshStatusTimer`、`:769 RefreshStatusTimer_Tick`、`:913 RefreshTimer_Tick`、`DataProcessing.cs:630` 的"今天"比较），正文未读。
3. `SettingsViewModel` 其余约 20 个 partial（`AboutAndUpdates.cs` 690、`GroupNavigation.cs`、`CapsuleOptions.cs`、`AppearanceOptions.cs`、`WeatherSearch.cs`、`HotkeyAndStorage.cs`、`PreferenceCommands.cs`、`HoverActions.cs`、`SelectionOptions.cs`、`QuickCapture*.cs`、`SearchFeature.cs`、`DesktopOrganization.cs`、`DisplayNames.cs`、`RuntimeDiagnostics.cs`、`DragDropDiagnostics.cs`、`TodoSettings.cs`、`AotBindableProperties.cs`）。
4. `MusicWidgetViewModel.Playback.cs`、`MediaInfo.cs`、`Lifecycle.cs` —— 只读了 `MusicWidgetViewModel.cs` 的字段区与播放/进度刷新区。
5. `QuickCaptureWidgetViewModel.cs`（572，仅靠 grep 取字段）、`QuickCaptureItemViewModel.cs`（475，含未提交 +19）、`WidgetStackItem.cs`、`GlanceWidgetViewModel.cs` :1-939 / :1070-1159。
6. `TodoWidgetViewModel.DetailAndAttachments.cs`（含未提交 +22）、`TodoStepViewModel.cs`、`TodoAttachmentViewModel.cs`、`FileStackCustomRuleEditor.cs`、全部 `*.AotBindableProperties.cs`。
7. 本层所有 `ObservableCollection` 的**绑定时线程模型**未在运行时验证（静态无法确证 `DispatcherQueue` 归属）。

### 1.4 R19-S4-01…16 逐条处置（去重表）

| R19 编号 | R19 级别 | 本轮处置 | 依据/新址 |
|---|---|---|---|
| S4-01 Todo 跨日派生状态无刷新触发点 | P2 | **复核确认（延续）→ R20-S4-02** | 全层 grep 无 Todo 日界 timer；`TodoItemViewModel.cs:415-417/442/505` 全部即时读 `DateTimeOffset.Now` |
| S4-02 `ApplyExternalStoreChange` 早退吞插入 | P2 | **复核确认（延续）→ R20-S4-03** | `TodoWidgetViewModel.cs:782` 仍是裸 `return;` |
| S4-03 `RefreshAsync`≡`InitializeAsync` | P2 | **复核确认（延续）→ R20-S4-04** | `TodoWidgetContentAdapter.cs:82` 仍是 `ViewModel.InitializeAsync()` |
| S4-04 `UndoLastActionAsync` 整表恢复 | P2 | **复核确认（延续）→ R20-S4-05** | `EditingAndUndo.cs:279-283` `Items.Clear()` + 全量重建 |
| S4-05 `_isApplyingSettingsSnapshot` 复位不对称 | P3 | **复核确认（延续）→ R20-S4-06** | 位置已迁移：`SettingsSync.cs:68` 置位、`:148` 无条件清零，无保存/恢复 |
| S4-06 `MarkerGlyph` 两分支同字形 | P3 | **复核确认（延续）→ R20-S4-07** | `TodoItemViewModel.cs:391` |
| S4-07 raise `IsInitialized` 当重绘信号 | P3 | **复核确认（延续）→ R20-S4-08** | `TodoWidgetViewModel.cs:838` |
| S4-08 `IsCompleted` 重复写入 | P3 | **复核确认（延续）→ R20-S4-09** | `TodoWidgetViewModel.cs:800` 与 `:805` |
| S4-09 `DeleteDroppedPathsForBinAsync` 失败项错位 | P3 | **复核确认（延续）→ R20-S4-10** | `WidgetViewModel.Operations.cs:1025-1026` catch 只用 `targets[0]` |
| S4-10 QuickCapture bounds/锁定落盘用默认 `notifySubscribers` | P3 | **本轮未复核** | 未读 QuickCapture 的 bounds 落盘点；对照：`WidgetViewModel.Operations.cs:1042` 用 `notifySubscribers: false`（**不是**同一处） |
| S4-11 `TryEnqueue` 返回值被忽略 | P3 | **本轮未复核（类级仍成立）** | 全层 `TryEnqueue(...)` 均不检查 bool；未逐处枚举 |
| S4-12 Weather/Music VM 处置注入 service（所有权倒置） | P3 | **本轮部分复核** | `MusicWidgetViewModel.cs:114` `_musicVolumeService = musicVolumeService ?? new MusicVolumeService();` —— 注入实例不被 VM 拥有，Dispose（`:594-601`）未见释放；Weather 侧未复核 |
| S4-13 `SyncVisibleItems` 插入分支未登记 `currentIndexById` | P3 | **部分推翻（降级）** | 现址 `QuickCaptureWidgetViewModel.ItemSync.cs:144-154`：插入分支**已**维护既有键位移（:147-153），仅未登记新插入项自身键；因 `visibleItems` 的 Id 唯一，该缺口单次循环内不可观测 |
| S4-14 `SetCompletedAsync` 插入前未 `NormalizeSortOrders` | P3 | **复核确认（延续）→ R20-S4-13** | `ItemOperations.cs:146`；同族新址 `TodoWidgetViewModel.cs:827` |
| S4-15 `CurrentViewSaveTimer_Tick` 用 `Task.Run` 落盘 | P3 | **复核确认（延续，含升级证据）→ R20-S4-11** | `ViewScheduling.cs:97` |
| S4-16 `*ItemsSource` 每次 get 新数组 | P3 | **复核确认（延续）→ R20-S4-12** | `TodoWidgetViewModel.cs:120` + `TodoWidgetContent.xaml:217` + `QuickCaptureSurfaceContent.xaml:179` |

---

## 2 缺陷清单

### R20-S4-01 [P2] Todo 变更命令忽略 `SaveAsync` 返回值，"成功"语义与实际落盘脱钩

- **位置**：`ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:84-117`（`SaveAsync` 返回 `bool`）、`:107-116`（失败分支：`App.Log` + `SaveFailed?.Invoke` + `return false`）；消费侧 `ViewModels/TodoWidgetViewModel.EditingAndUndo.cs:138-139`（`await SaveAsync(); return true;`）、`ViewModels/TodoWidgetViewModel.ItemOperations.cs:50-629`（12 个以上单条/批量 API 一律 `return true`/返回计数）。
- **现象**：`SaveAsync()` 是唯一落盘入口，也是唯一能判定"是否落盘成功"的地方；但**全层没有一个调用方检查它的返回值**。`DeleteItemAsync` 在磁盘写入失败后仍 `return true`；`DeleteItemsAsync`/`ClearCompletedAsync` 仍返回 `removedCount`；`SetCompletedAsync`/`SetImportantAsync`/`SetDueDateAsync`/`SetRecurrenceAsync`/`SetReminderOffsetAsync`/`SnoozeReminder*` 一律返回成功。
- **机理**：设计注释（`FilteringAndAppearance.cs:108-110`）声明"内存态即权威，下次成功保存会落盘"，因此失败被当作可延后状态而非错误返回。后果是**返回值语义退化**：调用方无法区分"已落盘"与"仅在内存"。`TodoWidgetContent.EditingAndUndo.cs:552/581-590` 的 `SaveFailed → FeedbackRequested("Common.OperationFailedRetry")` toast 是唯一的用户可见信号，但它与"已删除 N 项"的成功文案**由同一次命令发出**——用户会同时看到成功与失败两条提示，且成功文案在前。
- **触发条件**：磁盘满、文件被占用/只读、`%LOCALAPPDATA%` 权限异常、JSON 序列化异常（含 `TodoItem` 中出现不可序列化成员）。任何一次 Todo 编辑都可能命中。
- **影响**：静默不一致（可恢复——下一次成功保存会补写），但"显示成功却未落盘"期间若进程被杀/断电，本次改动丢失且用户已被明确告知成功。
- **建议**：`SaveAsync` 的 `bool` 至少透传到 UI 命令层（`DeleteItemAsync`/`SetCompletedAsync` 返回 `bool`），由调用方在 `false` 时**抑制成功文案**并改用失败文案；或把 `SaveAsync` 改为抛异常 + 顶层统一重试队列。
- **去重**：R19 未在 S4 立案（R19 §5 C-4 只记了"成功语义被传输层污染"的跨段共性，未落到 Todo VM 的返回值链）。**本轮首次立案。**

### R20-S4-02 [P2] 复核确认（延续 R19-S4-01）：Todo 日界/逾期派生状态无任何刷新触发点

- **位置**：`ViewModels/TodoItemViewModel.cs:415-417`（`IsOverdue => DueDate is { } d && d.ToLocalTime() < DateTimeOffset.Now && !IsCompleted`）、`:442`（`var today = DateTimeOffset.Now.Date;`，`DueStatusText` 内）、`:505`（`MetadataDueDateText` 内）、`:690`（`FormatSnoozeDateTime` 内）；刷新入口 `ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:119-140`（`RefreshVisibleItems` 只 raise `VisibleItemsSource`）、`:348-355`（`RefreshVisibleStateProperties`）、`:488-519`（`IsDueToday/ThisWeek/ThisMonth` 即时读钟）。
- **现象**：所有"今天/明天/逾期"判定都是**属性 getter 里的即时取钟**，没有任何缓存失效点。全层 grep 证实 Todo 侧**零计时器**：`DispatcherQueueTimer|DispatcherTimer|DayChanged|DateChanged|Midnight` 在 Todo 相关文件中只命中 `TodoItemViewModel.cs:452/513/697`（`AddDays(1)` 文本比较）、`TodoWidgetViewModel.cs:179`（草稿日期默认值）、`DetailAndAttachments.cs:29`、`EditingAndUndo.cs:41/64`（`AddDays` 计算）。
- **新增证据（本轮）**：`RefreshLocalizedText()`（`TodoItemViewModel.cs:602-616`）raise 了 `DueStatusText`/`DueStatusNormalVisibility`/`DueStatusOverdueVisibility`/`MetadataDueDateText`，但**刻意不含 `IsOverdue`**。也就是说，即便走"切语言"这条全表批量刷新路径，逾期判定也不会重算；而 `IsOverdue` 只在 `IsCompleted` setter（`:143-165`）和 `DueDate` setter（`:208-229`）里被 raise。
- **触发条件**：跨 00:00（挂机过夜、次日恢复）、系统时间被调整、时区/夏令时切换、`Snooze` 到期。
- **影响**：昨日"今天"的任务次日仍显示"今天"且不转逾期样式；`TodayFilterCount` 等计数（`TodoWidgetViewModel.cs:277-309`）同样不刷新，筛选"今天"看不到本应出现的项。用户看到的是**过期一整天**的派生状态，直到任何一次 setter 触发。
- **建议**：在 VM 内挂一个日界计时器（Glance/Stacks 已有实现可复用，见 R20-S4-16 的 DST 修正），Tick 时 `foreach (var item in Items) item.RefreshLocalizedText();` + `RefreshCountProperties(); RefreshVisibleItems();`，并把 `IsOverdue` 补进 `RefreshLocalizedText` 的 raise 列表。
- **去重**：**复核确认（延续 R19-S4-01）**，R19 后未修；本轮补充"`RefreshLocalizedText` 不含 `IsOverdue`"与"计数属性同样无失效点"两条新证据。

### R20-S4-03 [P2] 复核确认（延续 R19-S4-02）：`ApplyExternalStoreChange` 早退 `return` 吞掉下一次重复项插入

- **位置**：`ViewModels/TodoWidgetViewModel.cs:765-840`。关键：`:775-783` 按 Id 找 `match`，`match is null` 时 `:782 return;`；插入逻辑在 `:810-829`，位于同一个方法体的**后续**。
- **现象**：外部变更（toast 上"标记完成"/"稍后提醒"、多窗口同步）经 App relay 进来时，若 `changedItem` 的 Id 不在 `Items` 里（典型场景：本地已删、或本地尚未收到该 Id），方法在 `:782` 直接返回，**连带跳过 `insertedItem`（下一次重复项）的插入**。
- **机理**：一个方法承担两件事（更新已存在项 + 插入新生成项），却用同一个早退出口控制两段互不相干的逻辑。
- **触发条件**：重复任务在通知/toast 上被标记完成，而该任务在本窗口的 `Items` 中已不可见（被另一窗口删除、或 `_isInitialized` 与 relay 时序错开）。R19 已确认可达。
- **影响**：下一次 occurrence 不出现，直到下一次整表重载（`InitializeAsync`）——而重载又会清空详情/草稿（见 R20-S4-04），用户感知为"重复任务丢了"。
- **建议**：把插入逻辑从早退路径中解耦（`match is null` 时只 `return` 更新段，仍执行 `:810-829`）。
- **去重**：**复核确认（延续 R19-S4-02）**，`:782` 原样未动。

### R20-S4-04 [P2] 复核确认（延续 R19-S4-03）：`RefreshAsync` 与 `InitializeAsync` 完全同体，通知动作触发整表重载

- **位置**：`Controls/WidgetContents/TodoWidgetContentAdapter.cs:75-83`（`InitializeAsync() => ViewModel.InitializeAsync();`、`RefreshAsync() => ViewModel.InitializeAsync();`）；被重载的方法 `ViewModels/TodoWidgetViewModel.ItemOperations.cs:11-35`（`:15-16` 清 `SelectedDetailItem`/`IsCreatingDetailItem`、`:17-18` `Items.Clear()`、`:31` `ApplySettings(updateFilter: true)`）；调用方 `App.xaml.cs:3259-3288`（`:3276 await adapter.RefreshAsync();`）。
- **现象**：从通知（toast）执行"标记完成/稍后提醒"后，App 会 `await adapter.RefreshAsync()`，而它就是 `InitializeAsync`：清详情页、丢 `IsCreatingDetailItem` 草稿、把 `SelectedFilter` 重置为用户默认筛选、`Items.Clear()` 后全量重建所有 `TodoItemViewModel`（丢失每项 `IsEditing`/`IsCopySelected`/`IsExpanded`/重复历史展开态）。
- **机理**：`IWidgetContent` 契约把 `InitializeAsync`（一次）与 `RefreshAsync`（可多次、应增量）压成同一个实现。
- **触发条件**：任何一次通知动作（每完成一个番茄/提醒到期都会发生）。
- **影响**：用户正在编辑的草稿被丢弃、滚动与选中态丢失、筛选跳回默认。属"常见条件下功能受损"，但数据不丢（草稿内容在 `_inputText`，见下）。
- **补充**：`InitializeAsync` 对 `_store.LoadAsync()`（`:13`）**无 try/catch、无 `_isDisposed` 前置检查**，异常会直接冒到 adapter；对照 QuickCapture 的 `InitializeAsync`（`QuickCaptureWidgetViewModel.Operations.cs:16-25`）有 `_isDisposed` 前置 + 二次守卫。同层契约不一致。
- **建议**：`RefreshAsync` 改为"重读 store → 差异合并进 `Items`"（保留 VM 实例与 UI 状态），或至少在 `RefreshAsync` 前保存/恢复 `SelectedDetailItem`/`IsCreatingDetailItem`/`SelectedFilter`。
- **去重**：**复核确认（延续 R19-S4-03）**。

### R20-S4-05 [P2] 复核确认（延续 R19-S4-04）：`UndoLastActionAsync` 以整表快照恢复

- **位置**：`ViewModels/TodoWidgetViewModel.EditingAndUndo.cs:261-297`（`:274-277` 存 `selectedId`/`wasCreating` 后清空、`:279-283` `Items.Clear()` + `_undoSnapshot.Items.Select(CloneTodoItem)` 全量重建、`:285-288` 按 Id 重选、`:289` `_undoSnapshot = null`）；快照采集 `ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:697-703`（`Items.Select(item => CloneTodoItem(item.Item)).ToList()`）、`:712-753`（`CloneTodoItem` 全字段克隆）。
- **现象**：撤销 = "把 `Items` 整体替换成快照时刻的克隆"。快照之后发生的**任何**改动（新增任务、改文案、改期、勾选）都会被回滚，而不只是被撤销的那一次操作。
- **本轮新增观察**：`:279-283` 重建 VM 时不恢复 `_expandedRecurringHistoryGroupKeys`（字段在 `TodoWidgetViewModel.cs` 字段区），故重复任务历史分组的展开态在撤销后丢失；`_tombstones` 也不回滚（但见 §4 已排除候选 5，落盘时被 `liveIds` 过滤，不构成数据错误）。
- **触发条件**：删除 A → 新增 B → 撤销删除 A。期望 B 保留，实际 B 消失。
- **影响**：**可恢复**（B 仍在磁盘？不——B 已被 `SaveAsync` 写盘，撤销后的 `SaveAsync` 会把不含 B 的表覆盖写回）→ 严格说这是**数据丢失**，只是需要"撤销跨操作"这个特定序列。定级维持 R19 的 P2（不是"必现"，需两步以上操作）。
- **建议**：改为**差异撤销**——快照记录"被删除的条目 + 插入位置"而非整表；`UndoLastActionAsync` 只把这些条目按原位置插回。
- **去重**：**复核确认（延续 R19-S4-04）**。

### R20-S4-06 [P3] 复核确认（延续 R19-S4-05）：`_isApplyingSettingsSnapshot` 无保存/恢复，且快照应用可同步递归

- **位置**：`ViewModels/SettingsViewModel.SettingsSync.cs:63-158`。`:66` 只保存 `_isRestoringDefaults`、`:68` `_isApplyingSettingsSnapshot = true;`（**不保存旧值**）、`:148` `_isApplyingSettingsSnapshot = false;`（无条件清零）、`:149` `_isRestoringDefaults = wasRestoringDefaults;`（有恢复）。对比同族两处**已改为 save/restore**：`SettingsViewModel.PreferenceCallbacks.cs:72-82`（`wasApplyingSettingsSnapshot` 存/还）、`SettingsViewModel.FeatureOptions.cs:215-257`。
- **现象**：两个标志的复位策略不一致；`_isApplyingSettingsSnapshot` 在外层作用域仍生效时被内层清零。
- **机理（推断，置信度中）**：`OnSettingsChanged`（`:52-61`）在 UI 线程**直接同步**调 `ApplySettingsSnapshot()`（非 UI 线程才 `RunOrDefer`）。`:72-144` 的 `SyncPresentation()`/`Refresh()` 若写回 settings，会同步再进 `ApplySettingsSnapshot`（嵌套）。内层 `finally` 把 `_isApplyingSettingsSnapshot` 置 false，外层剩余 setter 因此被当成"用户编辑"写回 settings，可能形成 `SettingsChanged → ApplySettingsSnapshot → …` 循环。
- **触发条件**：任一 section editor 的 `SyncPresentation()` 在快照应用期间写 settings。
- **影响**：多余写盘、设置页抖动；极端情况栈溢出（未证实）。
- **建议**：`bool wasApplying = _isApplyingSettingsSnapshot;` + `finally { _isApplyingSettingsSnapshot = wasApplying; }`，与同族两处对齐；`OnSettingsChanged` 增加"已在应用中则直接 return"的重入闸。
- **去重**：**复核确认（延续 R19-S4-05）**，缺陷模式已被识别（同族已修两处）但本处漏改。

### R20-S4-07 [P3] 复核确认（延续 R19-S4-06）：`MarkerGlyph` 两个分支返回同一字形

- **位置**：`ViewModels/TodoItemViewModel.cs:391`：`public string MarkerGlyph => HasRedMarker ? "\uE915" : "\uE915";`
- **现象/影响**：三色标记（红/蓝/绿…）在列表里视觉无差别，用户只能靠 `MarkerBrush` 颜色区分；若某皮肤/高对比模式下颜色被压缩，标记语义完全丢失。
- **建议**：按 `_colorMarker` 映射到不同 Segoe Fluent 字形，或直接暴露 `ColorMarker` 由 XAML 选择字形。
- **去重**：**复核确认（延续 R19-S4-06）**。

### R20-S4-08 [P3] 复核确认（延续 R19-S4-07）：用 raise `IsInitialized` 当作"重绘信号"

- **位置**：`ViewModels/TodoWidgetViewModel.cs:831-839`，具体 `:838` `else { OnPropertyChanged(nameof(IsInitialized)); }`。
- **现象**：外部变更未导致列表变化时，用 `IsInitialized` 的变更通知充当"请重绘"信号；订阅方（XAML/适配层）无法从属性名推断意图，任何对 `IsInitialized` 的绑定或日志都会被无意义地触发一次。
- **影响**：语义污染 + 潜在多余重绘；`IsInitialized` 的 setter 若将来带副作用（如启动/停止刷新），这里会误触发。
- **建议**：改用显式事件（`ItemVisualStateChanged`）或 raise 真正的目标属性。
- **去重**：**复核确认（延续 R19-S4-07）**。

### R20-S4-09 [P3] 复核确认（延续 R19-S4-08）：`ApplyExternalStoreChange` 对完成态重复写入

- **位置**：`ViewModels/TodoWidgetViewModel.cs:798-807`：`:800` 直写 `match.Item.IsCompleted = true;`（绕过 VM setter），`:805` 再 `match.IsCompleted = true;`（经 setter，setter 内 `:143-165` 又写一次 `_item.IsCompleted`）。
- **现象**：同一个逻辑状态被写两遍：一次直写 model，一次经 VM setter。直写那一次**不会 raise** 任何派生属性，所以 `:805` 那次 setter 才是真正让 UI 更新的；若将来有人删掉 `:805`（看着像冗余），UI 就不再更新且**没有编译期错误**。
- **影响**：可维护性陷阱 + 冗余 raise（`IsCompleted` setter 一次 raise 12 个属性）。
- **建议**：删掉 `:800` 的直写，只保留 setter；或加注释说明两者关系。
- **去重**：**复核确认（延续 R19-S4-08）**。

### R20-S4-10 [P3] 复核确认（延续 R19-S4-09）：`DeleteDroppedPathsForBinAsync` 把整批失败都记在 `targets[0]` 上

- **位置**：`ViewModels/WidgetViewModel.Operations.cs:1009-1028`，具体 `:1025-1026` `failures.Add(new FileDeleteFailure(targets[0], Path.GetFileName(targets[0]), ex.Message));`；同段 `:1011` `deletedPaths.Contains(Path.GetFullPath(item.Path))`。
- **现象**：`try` 块同时包含"Shell 批量删除"和"同步 model 列表"两件事。任一环节抛异常（包括 `:1011` 的 `Path.GetFullPath` 对畸形路径抛 `ArgumentException`/`NotSupportedException`），catch 只记一条失败且**归因到 `targets[0]`**，即便 `targets[0]` 已被成功删除、真正出问题的是 `targets[3]` 或某个 `item.Path`。
- **影响**：`FileDeleteBatchResult` 的失败清单误导上层 toast（"删除失败：A"而 A 其实删掉了）；`deletedCount`（`:1004`）已计入成功数，与失败清单自相矛盾。
- **建议**：把 model 同步循环移出 Shell 删除的 try，逐项 try/catch 记录真实失败项。
- **去重**：**复核确认（延续 R19-S4-09）**。

### R20-S4-11 [P3] 复核确认（延续 R19-S4-15）：`CurrentViewSaveTimer_Tick` 用 `Task.Run` 落盘且无写入序号

- **位置**：`ViewModels/QuickCaptureWidgetViewModel.ViewScheduling.cs:88-108`，具体 `:97` `_ = Task.Run(async () => { try { await _quickCaptureService.SetCurrentViewAsync(view); } catch (Exception ex) { App.Log(...); } });`；`ScheduleCurrentViewSave()`（`:77-86`）只做 `Stop()/Start()`，**无 `HasThreadAccess` 守卫**（同文件 `ScheduleViewSwitchRefresh`（`:26-43`）有）。
- **现象**：视图切换后延迟落盘，落盘跑在线程池上。连续快速切换（记录→固定→最近）会启动多个互不知晓的 `Task.Run`；它们的完成顺序不受调度保证，`SetCurrentViewAsync` 是"最后写者胜"，因此**最终持久化的 current view 可能不是用户最后选中的那个**。
- **影响**：重启后 QuickCapture 回到错误 tab（可恢复不一致）。
- **建议**：与同层范本对齐——用 `Interlocked.Increment` 的写入代数（参考 `QuickCaptureWidgetViewModel.SettingsAndRefresh.cs:180-196` 的 `_visibleItemsRefreshGeneration`），或在 `_currentViewSaveTimer` 的 Tick 里串行 `await`（`LogQuickCaptureFailure()` 模式），并对 `ScheduleCurrentViewSave` 补线程守卫。
- **去重**：**复核确认（延续 R19-S4-15）**；本轮新增"无序落盘"证据。

### R20-S4-12 [P3] 复核确认（延续 R19-S4-16）：`*ItemsSource` 每次 get 返回新数组，增量同步白做

- **位置**：`ViewModels/TodoWidgetViewModel.cs:120`（`VisibleItemsSource => VisibleItems.Cast<object>().ToArray()`）、`TodoItemViewModel.cs:91`（`StepItemsSource`）、`:98`（`AttachmentItemsSource`）、`QuickCaptureItemViewModel` 同类属性；绑定侧 `Controls/WidgetContents/TodoWidgetContent.xaml:217`、`Controls/WidgetContents/QuickCaptureSurfaceContent.xaml:179`（均 `ItemsSource="{Binding VisibleItemsSource}"`）。
- **现象**：`RefreshVisibleItems`（`FilteringAndAppearance.cs:119-140`）先用 `SynchronizeVisibleItems`（`:142-186`）对 `VisibleItems` 做**精确到 Move/Insert 的增量更新**，然后 `:138` raise `VisibleItemsSource`——而 getter 返回一个**全新数组**，ItemsRepeater/ListView 因此整体重绑：所有行被回收重建、滚动位置与容器复用全部失效。
- **影响**：增量同步的性能收益被抵消；列表滚动位置抖动、入场动画重放（R19 已记录）。
- **建议**：让 XAML 直接绑 `VisibleItems`（`ObservableCollection` 本身已支持增量通知），或把 `VisibleItemsSource` 缓存成字段并只在集合真变化时替换。
- **去重**：**复核确认（延续 R19-S4-16）**，两处 XAML 绑定均未改。

### R20-S4-13 [P3] 复核确认（延续 R19-S4-14）：插入下一 occurrence / 外部插入后不 `NormalizeSortOrders`

- **位置**：`ViewModels/TodoWidgetViewModel.ItemOperations.cs:146`（`SetCompletedAsync` 里 `Items.Insert(Math.Clamp(currentIndex + 1, 0, Items.Count), nextViewModel);`，之后只 `:164 RefreshVisibleItems(item)`，**无 `NormalizeSortOrders`**）；同族新址 `ViewModels/TodoWidgetViewModel.cs:827`（`ApplyExternalStoreChange` 的插入分支，同样无归一化）。
- **现象**：`NormalizeSortOrders()`（`FilteringAndAppearance.cs:300-306`）按数组下标重写 `SortOrder`。插入后不调用，新项的 `SortOrder` 与邻居重复或落在区间外，`CompareVisibleItems`（`:565-591`）在 `SortOrder` 相等时退化到 `UpdatedAt` 排序 → 下一次 `RefreshVisibleItems` 时新项可能"跳"到意料之外的位置。
- **影响**：完成一个重复任务后，新生成项出现在错误行位；随后任意一次刷新又会移动它（视觉跳变）。可恢复（下次 `SaveAsync` 会归一化）。
- **建议**：两处插入后统一补 `NormalizeSortOrders()`。
- **去重**：**复核确认（延续 R19-S4-14）**，并新增 `TodoWidgetViewModel.cs:827` 为同根第二处。

### R20-S4-14 [P3] 新发现：SearchPopup 失败分支缺代数守卫，过期失败会覆盖新结果的状态文本

- **位置**：`ViewModels/SearchPopupViewModel.cs:524-528`（`catch (Exception ex) { App.Log(...); StatusText = _localizationService.T("Search.Status.Error"); }`）对照同方法内 `:512-516`（成功路径：`if (token.IsCancellationRequested || generation != Volatile.Read(ref _searchGeneration)) return;`）与 `:531-534`（`finally`：`if (generation == Volatile.Read(ref _searchGeneration)) IsSearching = false;`）。
- **现象**：成功路径与 `finally` 都有代数守卫，**唯独 catch 没有**。搜索 A 在飞 → 用户继续输入触发 B（A 的 CTS 被 cancel）→ 若 A 抛出的不是 `OperationCanceledException`（`:520` 只捕 OCE），A 的 catch 会把 `StatusText` 改成"搜索失败"，而此刻 B 可能已经成功并把 `StatusText` 写成"找到 N 项"。
- **触发条件**：搜索引擎在取消竞态下抛非 OCE 异常（`ObjectDisposedException`、IPC 层 `InvalidOperationException`、provider 重连时的 `COMException`）。
- **影响**：结果列表正确但状态栏显示"搜索失败"，用户误判。静默不一致、可恢复（下一次输入即修正）。
- **建议**：catch 内加 `if (generation != Volatile.Read(ref _searchGeneration)) return;`，与成功路径同构。
- **去重**：R19 从未深读 `SearchPopupViewModel.cs`，**本轮首次立案**。

### R20-S4-15 [P3] 新发现：`CancelCurrentSearch` 立即 `Dispose()` CTS，而在飞操作仍持有其 token

- **位置**：`ViewModels/SearchPopupViewModel.cs:696-712`（`previous.Cancel();` → `finally { previous.Dispose(); }`）；token 的消费者：`:507-511` `_searchEngine.SearchPageAsync(query, offset, size, token)`、`:628-630` `_ = EnrichResultsAsync(_allResults.Take(MaxEnrichedSearchResults).ToList(), token)`（fire-and-forget）、`:726` `_fileMetaService.EnrichAsync(items, token, ...)`。
- **现象**：`Cancel()` 后**立即** `Dispose()`，但被取消的异步操作并不保证此刻已经返回。`CancellationTokenSource.Dispose()` 与在飞操作对同一 token 的 `Register`/`Unregister` 并发不是线程安全的；`CancellationToken.Register` 在源已释放后抛 `ObjectDisposedException`。
- **触发条件（推断，置信度中）**：`SearchPageAsync`/`FileMetaService.EnrichAsync` 内部对 token 调用 `Register`（超时、链接源、进度回调都很常见）。命中后异常落入 `:524-528`，与 R20-S4-14 叠加成"搜索失败"文案。
- **影响**：偶发虚假错误状态 + 元数据补全静默中断（图标/尺寸/日期不出现）。
- **建议**：取消与释放分离——`Cancel()` 后把 CTS 交给完成回调/`finally` 释放，或直接依赖 `CancellationTokenSource` 的延迟释放语义（不显式 Dispose，交给 GC）。
- **去重**：R19 未覆盖此文件，**本轮首次立案**。

### R20-S4-16 [P3] 新发现：日界计时器用 wall-clock tick 差算间隔，DST 春季跳变日会晚 1 小时

- **位置**：`ViewModels/GlanceWidgetViewModel.cs:971-975`（`:974 _clockTimer.Interval = now.Date.AddDays(1).AddMilliseconds(100) - now;`）、`ViewModels/WidgetViewModel.Stacks.cs:2588-2592`（`:2589 _stackDateBoundaryTimer.Interval = now.Date.AddDays(1).AddSeconds(1) - now;`）。
- **现象**：`DateTime.AddDays` 是**日历日**加法（保持墙钟 00:00），但两个 `DateTime`（`Kind = Local`）相减得到的是**tick 差**，不是真实经过时间。`DispatcherQueueTimer.Interval` 是真实时长。在春季跳变日（当地 02:00→03:00，一天只有 23 小时）上，"到明天 00:00"的真实时长比 tick 差少 1 小时 → 计时器在**次日 01:00** 才触发。
- **触发条件**：系统时区有 DST 且当天为春季跳变日（13 个本地化语言覆盖的多数地区都有）。
- **影响**：`GlanceCalendarDayChangePolicy`（`:1024-1041`）的日历高亮与"今天"底色、文件栈的 `DateAdded/DateModified` 分组在 00:00-01:00 这一小时内保持**前一天**的状态。秋季跳变日会提前 1 小时触发，但 `currentDate == _lastObservedDate` 早退（`:1019-1022`）后 `UpdateClockTimer()` 重算，自愈。
- **建议**：改用 `TimeZoneInfo.Local` 求下一个本地午夜的真实 `DateTimeOffset`，或用 `DateTimeOffset` + `TimeZoneInfo.GetUtcOffset` 计算；也可退化为"每分钟 tick 一次 + 判 `DateOnly` 变化"（Glance 在 `ShowTime = true` 时已是这个行为，`ShowTime = false` 时才是纯日界）。
- **去重**：R19 只记了 Todo 侧无计时器，未审 DST 语义。**本轮首次立案。**

### R20-S4-17 [P3] 新发现：`ClearSearch()` 与 `OnPopupHidden()` 的选择态清理不对称

- **位置**：`ViewModels/SearchPopupViewModel.cs:1306-1319`（`ClearSearch`：清 `_allResults`/标志位/`StatusText`，调 `RebuildEmptyStateItems()`，**不清 `SelectedItem`/`SelectedIndex`**）对照 `:1325-1341`（`OnPopupHidden`：同批清理 + `SelectedItem = null`）。`ClearSearch` 被 `OnPopupOpenedAsync`（`:1353-1376`，`:1358`）调用。
- **现象**：隐藏弹窗走 `OnPopupHidden`（清选中），打开弹窗走 `ClearSearch`（不清选中）。`RebuildCurrentResults`（`:961-988`）在非 preserve 分支会把 `SelectedIndex` 重置为 0 并选中首项，因此"清不清"在多数路径下被掩盖；但当空态列表为空时 `SelectedIndex = -1` 与 `SelectedItem = null` 的组合取决于上一次是谁清空的。
- **影响**：键盘导航起点不一致（有时高亮首项、有时无高亮），属可维护性/一致性。
- **建议**：把两者共有的清理抽成一个 `ResetResultsState(bool clearSelection)`。
- **去重**：**本轮首次立案**（R19 未读此文件）。

### R20-S4-18 [P3] 新发现：文件栈预览扫描在线程池上枚举"活的"设置图，且取消路径不重置 loading

- **位置**：`ViewModels/SettingsViewModel.FileStackOptions.cs:20-43`：`:22` 代数自增 → `:23 _fileStackSettings.MarkPreviewLoading();` → `:27-29 await Task.Run(() => BuildFileStackPreviewEntries(includeMappedFolders: true), _lifetimeCts.Token);` → `:31-34 catch (OperationCanceledException) { return; }` → `:36-39` 代数/`_isDisposed` 校验。`BuildFileStackPreviewEntries`（`:45-70+`）在线程池线程上读 `_settingsService.Settings.Widgets`（`:49-52`）与 `widget.Items`。
- **现象（两处）**：
  1. **跨线程读活对象**：`_settingsService.Settings` 是全局可变对象；UI 线程同时增删 widget 或改 `widget.Items` 时，后台线程的 `foreach` 可能抛 `InvalidOperationException`（集合已修改）。该异常**不在** `catch (OperationCanceledException)` 范围内，会逸出 `RefreshFileStackRulePreviewFromDiskAsync` 抛给调用方。
  2. **loading 不复位**：`MarkPreviewLoading()` 在 await 之前调用；取消路径（`:31-34`）与 `OperationCanceledException` 之后的直接 `return` 都没有配套的"结束 loading"，编辑器会一直显示加载态。
- **影响**：设置页偶发未处理异常（是否崩溃取决于调用方是否 `SafeFireAndForget`）+ 预览区卡在 loading。
- **建议**：`Task.Run` 前把需要的数据**快照**成不可变列表再传入；`finally` 中统一结束 loading 态。
- **去重**：**本轮首次立案**（R19 未深读 Settings partial）。**注意**：`FileStackOptions.cs` **不在**本轮 20 个未提交改动文件之列。

### R20-S4-19 [P3] 新发现：线程封送约定在同一层内存在三套，语言变更 handler 缺守卫

- **位置**：
  - **有守卫（范本）**：`ViewModels/PomodoroWidgetViewModel.cs:429-436`（`_dispatcherQueue is null || HasThreadAccess ? 直接 : TryEnqueue`）、`ViewModels/GlanceWidgetViewModel.cs:1055-1062`（`Store_Changed` 同构）、`ViewModels/QuickCaptureWidgetViewModel.SettingsAndRefresh.cs:100`（`OnSettingsChanged` 同构）、`ViewModels/QuickCaptureWidgetViewModel.ViewScheduling.cs:26-43`。
  - **无守卫**：`ViewModels/QuickCaptureWidgetViewModel.SettingsAndRefresh.cs:36-91`（`OnLanguageChanged`：raise 34 个属性 + `foreach (_itemViewModelCache.Values) item.RefreshLocalizedDisplay()`）、`ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:357-409`（`OnLanguageChanged`：raise 约 48 个属性 + `foreach (Items) item.RefreshLocalizedText()`）。
  - **发布方封送**：`ViewModels/SearchPopupViewModel.cs:19/72/236-243`（`_uiContext.Post`）。
- **现象**：三个 handler 承担同一类工作（本地化文本全量刷新），两个没有线程守卫。`LocalizationService.LanguageChanged` 是同步 `Action` 事件（`Services/LocalizationService.cs:30`、`:143-161`，逐 handler 吞异常、**零封送**），所以是否安全完全取决于调用线程。
- **当前可发性：否（已排除为潜伏项）**：全仓唯一实例调用点是 `ViewModels/SettingsViewModel.AppearanceOptions.cs:59 _localizationService.SetLanguage(normalizedValue);`（`SelectedLanguage` setter，UI 线程）。因此现网不发作。
- **影响**：一旦将来在后台线程（启动期语言同步、命令行/协议激活、导入配置）调用 `SetLanguage`，这两个 handler 会在非 UI 线程 raise `PropertyChanged` 并触碰绑定集合 → `RPC_E_WRONG_THREAD`/跨线程集合修改。属健壮性隐患。
- **建议**：把"语言变更 → 全量刷新"统一收敛到一个带 `HasThreadAccess` 守卫的基类方法。
- **去重**：**本轮首次立案**（R19 §4.3 只统计了 `ConfigureAwait` 数量，未审 handler 间的不一致）。

---

## 3 观察项（不立案，供后续批量治理）

1. **`PomodoroWidgetViewModel.PublishPresentation()`（`:488-512`）每秒 raise 22 个属性**，其中 `PhaseText`/`DescriptionText`/`ResetActionText`/`SkipActionText`/`RoundSummaryText` 是静态本地化文本，与倒计时无关。`_refreshTimer` 间隔 1 秒（`:79`），即每实例每秒 22 次 `PropertyChanged`。建议拆成"每秒"与"状态转换"两组。
2. **`MusicWidgetViewModel.ProgressTimer_Tick`（`:856-878`）**：`Math.Min(Duration, ...)` 把位置夹在时长上，但**不判定播放结束**；SMTC 未及时报 `Stopped` 时进度条停在 100% 而状态仍是 Playing。`_isSeeking` 期间跳过位置更新（`:868`）是对的，但 `_lastPositionSyncAt`/`_lastSyncedPosition` 持续老化，seek 结束后下一 tick 会按旧基准外推——需 `Playback.cs` 确认 seek 是否触发一次同步（本轮未读）。
3. **`SettingsViewModel` 构造函数体（`SettingsViewModel.cs:235-274`）** 内做注册表/COM 探测（`:243 StartupService.IsEnabled()`、`:247-248 StartupService.Current`）与磁盘枚举（`:262 BuildFileStackPreviewEntries(includeMappedFolders: false)`）。构造期 I/O 会拉长设置窗首次打开延迟；`_isRestoringDefaults = true/false`（`:235`/`:274`）无 try/finally，但因位于构造函数内，异常时对象不存在，**不构成"标志永久卡死"**（见 §4 已排除候选 4）。
4. **`TodoWidgetViewModel.SaveAsync`（`FilteringAndAppearance.cs:92-98`）在 try 之外重建 `_tombstones`**：先 `Clear()` 再 `AddRange(截断后)`。截断本身幂等（输入就是自身），但"截断发生在落盘之前"意味着落盘失败时内存里已丢掉超过 500 条的旧 tombstone（磁盘上仍在，直到下次成功保存）。当前不可观测，属顺序洁癖。
5. **`TodoWidgetViewModel.cs:838` / `TodoItemViewModel.cs:159` 附近存在缩进错位与多余行首缩进**（`:489`、`:604`）：纯格式，不影响语义。
6. **`SearchPopupViewModel.LoadRecommendationsAsync`（`:272-377`）的 `catch (Exception)` 只 `App.Log`**（`:316-319`），不改 `StatusText`、不提示用户——推荐区静默变空。同时 `:338-350` 的"首次无缓存"早退路径**不写 `_lastRecommendationLoadUtc`**，若 `CompletePublishedRecommendationEnrichmentAsync`（`:379-396`，本轮未读）也不写，则 `HasFreshRecommendationCache`（`:1383-1385`）首次打开后恒为 false，每次开弹窗都会重跑完整推荐加载。
7. **`SearchPopupViewModel.ApplySearchResponse` 的 `backgroundResultUnchanged` 早退（`:592-601`）** 只更新三个计数属性，**不更新 `StatusText`**：后台结果未变时状态栏保留上一次文案（可能是"部分结果"），与 `TotalResultCount` 已更新的事实不一致。

---

## 4 契约与架构隐患 + 已排除候选

### 4.1 契约隐患

- **C-1′（延续 R19 §5）异步副作用挂在同步生命周期契约上**：`TodoWidgetViewModel.Dispose()`（`TodoWidgetViewModel.cs:842-851`）只做 `_isDisposed = true` + 退订语言事件，**不清 `_undoSnapshot`/`_tombstones`/`Items`、不落盘**。本层唯一"有在飞异步"的 VM（`SearchPopupViewModel`）在 `Dispose()`（`:1493-1517`）里也不等待 `_metadataTasks`（`:25-26`，只在 `:1512-1516` 清字典）。`IWidgetContent` 没有 Dispose 期 flush 契约，所以"最后一次未落盘的改动"只能寄望于下一次成功保存。
- **C-4′（本轮新增）"成功"语义在 VM 层再次失真**：见 R20-S4-01。`SaveAsync` 有 bool 返回、调用方全不查；`DeleteItemsAsync`/`ClearCompletedAsync` 返回的是"操作了多少项"而非"落盘成功"。
- **C-5（本轮新增）线程封送约定三套并存**：见 R20-S4-19。同一个 `LocalizationService.LanguageChanged` 事件，本层三种处理（守卫 / 无守卫 / 发布方 Post）。这比"某处缺守卫"更值得治理——缺的守卫无法靠 code review 稳定发现。
- **C-6（本轮新增）代数守卫是事实标准但未成文**：`_visibleItemsRefreshGeneration`（`QuickCaptureWidgetViewModel.SettingsAndRefresh.cs:180-196`）、`_searchGeneration`（`SearchPopupViewModel.cs:450/512/531`）、`_recommendationGeneration`（`:278/366`）、`_playbackRefreshGeneration`（`MusicWidgetViewModel.cs:831/835`）、`_fileStackPreviewRefreshGeneration`（`SettingsViewModel.FileStackOptions.cs:22/36`）五处同构。缺守卫的地方恰好是本轮立案的 R20-S4-14（catch 分支）与 R20-S4-11（`Task.Run` 落盘）。建议把这套模式写进 `docs/architecture/` 并在 code review 清单里固化。

### 4.2 已排除候选（含推翻依据）

1. **`SearchPopup` 在 `ClearSearch()`/`OnPopupHidden()` 里写 `Query = string.Empty` 会经 `OnQueryChanged` 再启一次搜索，导致"弹窗隐藏后结果回填"** —— **推翻**。`OnQueryChanged`（`:184-190`）确实 fire-and-forget 调 `SearchAsync(value, UserQuery)`，但 `SearchAsync`（`:447-465`）**先** `CancelCurrentSearch()` + `Interlocked.Increment(ref _searchGeneration)`（`:449-450`），再对空查询直接 `_allResults = []` … `return`（`:452-465`）。因此这个副作用实际是**取消机制**（令在飞搜索的代数失效），不是回填路径。
2. **`WidgetViewModel` 的栈日界计时器没有 Dispose 守卫，会向已释放 VM 回调** —— **推翻**。`WidgetViewModel.Dispose()`（`WidgetViewModel.cs:447`）调 `CleanupStacks()`，后者（`WidgetViewModel.Stacks.cs:1798-1807`）`Stop()` + `Tick -= StackDateBoundaryTimer_Tick` + 置 null。计时器生命周期是闭合的。
3. **`TodoViewModel.SaveFailed` 的 toast 接线只在 `ClearAllTodos()` 路径建立，其它命令失败无提示** —— **推翻**。除 `Controls/WidgetContents/TodoWidgetContent.EditingAndUndo.cs:552` 外，`Controls/WidgetContents/TodoWidgetContent.xaml.cs:183` 在内容初始化时也调 `EnsureSaveFailedFeedbackWiring()`（注释明确记 "FEXC-03 / R2 ⑥-1: SaveFailed feedback wiring used to hang off …"）。两处接线，覆盖所有后续命令。
4. **`SettingsViewModel` 构造函数里 `_isRestoringDefaults = true`（`:235`）/ `= false`（`:274`）无 try/finally，异常会让标志永久为 true 使设置页变只读** —— **推翻**。`SettingsViewModel.cs:180-198` 是构造函数参数表，`:235-274` 在该构造函数体内；构造抛异常时对象不存在，不存在"标志卡死"。降级为观察项 3（构造期 I/O）。
5. **`_tombstones` 在撤销后残留已复活项的墓碑，会被重复落盘** —— **沿用 R19 §4.2 结论，本轮复核仍成立**。`SaveAsync`（`FilteringAndAppearance.cs:87-96`）用 `liveIds`（live `Items` 的 Id 集合）过滤 `_tombstones`，复活的 Id 会被剔除。
6. **`SearchPopup` 的 `CurrentResults`/`Tabs` 存在跨线程修改（`ResultsChanged` 来自 Everything IPC 线程）** —— **推翻**。`_uiContext = SynchronizationContext.Current`（`:72`，构造在 UI 线程：`App.xaml.cs:7301 CreateSearchPopupWindow`），`OnResultsChanged`（`:221-244`）在 `:236-243` 用 `_uiContext.Post(_ => ScheduleRefresh(), null)` 封送；`SearchAsync` 全层无 `ConfigureAwait(false)`，续体回到 UI 上下文。
7. **`TodoWidgetViewModel.OnLanguageChanged` / `QuickCaptureWidgetViewModel.OnLanguageChanged` 会在非 UI 线程 raise 属性** —— **当前不可达，降为潜伏项（R20-S4-19）**。全仓唯一 `SetLanguage` 实例调用点 `SettingsViewModel.AppearanceOptions.cs:59` 在 UI 线程；`LanguageChanged` 是同步事件、发布方零封送，故安全性完全依赖这个唯一调用点。
8. **`QuickCaptureWidgetViewModel.ItemSync` 的插入分支不登记 `currentIndexById` 会导致索引错位（R19-S4-13）** —— **部分推翻**。`ItemSync.cs:147-153` 已对既有键做 `>= targetIndex` 的位移维护；未登记的只有**新插入项自身**的键，而 `visibleItems` 的 Id 唯一，该键在本次循环内不会被再次 `TryGetValue`。维持 P3 仅为"补一行更安全"。
9. **`MusicWidgetViewModel` 在 Dispose 后进度计时器仍会跑** —— **推翻**。`ProgressTimer_Tick`（`:856-866`）首行即判 `_isDisposed` 并 `sender.Stop()`。
10. **`WeatherWidgetViewModel`/`MusicWidgetViewModel` 把注入的 service 当自有资源释放（R19-S4-12）** —— **本轮部分复核**：`MusicWidgetViewModel.cs:114` 确有 `?? new` 的"注入或自建"混用，但 `Dispose()`（`:594-601`）未见释放 `_musicVolumeService`，故当前**不构成误释放**；风险在于"谁负责释放"未定义。未升级、未立案。

---

## 5 统计

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 5 | R20-S4-01、02、03、04、05 |
| P3 | 14 | R20-S4-06 … 19 |
| **合计** | **19** | |

- **来源分布**：**复核确认（延续 R19-S4）= 12 条**（R20-S4-02、03、04、05、06、07、08、09、10、11、12、13）；**本轮新发现 = 7 条**（R20-S4-01、14、15、16、17、18、19，其中 19 为潜伏项、当前不可达）。12 + 7 = 19。
- **文件分布（立案数）**：`TodoWidgetViewModel*` 7、`TodoItemViewModel.cs` 2、`SearchPopupViewModel.cs` 3、`SettingsViewModel*` 2、`WidgetViewModel.Operations.cs` 1、`WidgetViewModel.Stacks.cs` 1、`GlanceWidgetViewModel.cs` 1、`QuickCaptureWidgetViewModel*` 2。
- **与 R19 对比**：R19 S4 段 16 条（P2×4 + P3×12）；R20 立案 19 条（P2×5 + P3×14），其中 12 条是未修延续、7 条是新发现。R19-S4-01…04 四条 P2 **全部未修**。
- **未复核遗留**：R19-S4-10、S4-11（见 §1.4）。

---

## 6 复核命令（只读，可直接粘贴执行）

> 环境注意：本机**没有 `rg`**；PowerShell 的 `Select-String -Path 'dir\**\*.cs'` 中 `**` **不递归**，跨目录取证必须用 `Get-ChildItem -Recurse` 管道。

```powershell
# 0) 确认基线（应看到 20 个 ViewModels 文件有改动）
git -C E:\DeskBox rev-parse --short HEAD
git -C E:\DeskBox status --porcelain -- src/DeskBox/ViewModels/

# 1) R20-S4-02：Todo 侧是否仍无日界/分钟级计时器（期望：0 命中于 Todo 文件）
Get-ChildItem E:\DeskBox\src\DeskBox\ViewModels -Filter *.cs |
  Select-String -Pattern 'DispatcherQueueTimer|DispatcherTimer|DayChanged|Midnight|_dayTimer' |
  Select-Object Path,LineNumber,Line

# 2) R20-S4-02：IsOverdue 是否仍不在 RefreshLocalizedText 的 raise 列表里
Select-String -Path E:\DeskBox\src\DeskBox\ViewModels\TodoItemViewModel.cs -Pattern 'nameof\(IsOverdue\)' -Context 3,3

# 3) R20-S4-01：SaveAsync 返回值的消费情况（期望：只有定义处 + 无人检查）
Get-ChildItem E:\DeskBox\src\DeskBox\ViewModels -Filter Todo*.cs |
  Select-String -Pattern 'await SaveAsync\(\)|Task<bool> SaveAsync|SaveFailed'

# 4) R20-S4-03：早退吞插入（期望：:782 仍是裸 return）
Select-String -Path E:\DeskBox\src\DeskBox\ViewModels\TodoWidgetViewModel.cs -Pattern 'ApplyExternalStoreChange' -Context 0,75

# 5) R20-S4-04：RefreshAsync 是否仍等价 InitializeAsync
Select-String -Path E:\DeskBox\src\DeskBox\Controls\WidgetContents\TodoWidgetContentAdapter.cs -Pattern 'RefreshAsync|InitializeAsync'

# 6) R20-S4-06：两个标志的复位策略是否已对齐（期望：ApplySettingsSnapshot 仍只存 _isRestoringDefaults）
Get-ChildItem E:\DeskBox\src\DeskBox\ViewModels -Filter SettingsViewModel*.cs |
  Select-String -Pattern '_isApplyingSettingsSnapshot|wasApplyingSettingsSnapshot|_isRestoringDefaults'

# 7) R20-S4-11：Task.Run 落盘是否仍在（期望：ViewScheduling.cs:97 命中）
Get-ChildItem E:\DeskBox\src\DeskBox\ViewModels -Filter *.cs |
  Select-String -Pattern 'Task\.Run\(' | Select-Object Path,LineNumber,Line

# 8) R20-S4-14/15：SearchPopup 的 catch 是否仍无代数守卫 / CTS 是否仍立即 Dispose
Select-String -Path E:\DeskBox\src\DeskBox\ViewModels\SearchPopupViewModel.cs -Pattern 'Volatile.Read\(ref _searchGeneration\)|previous.Dispose\(\)' -Context 2,2

# 9) R20-S4-16：日界计时器间隔算式（期望：两处均为 now.Date.AddDays(1) - now）
Select-String -Path E:\DeskBox\src\DeskBox\ViewModels\GlanceWidgetViewModel.cs,E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs -Pattern 'AddDays\(1\).*now'

# 10) R20-S4-12：XAML 是否仍绑 VisibleItemsSource（期望：2 处）
Get-ChildItem E:\DeskBox\src\DeskBox -Recurse -Filter *.xaml |
  Select-String -Pattern 'VisibleItemsSource'

# 11) R20-S4-19：SetLanguage 是否仍只有 UI 线程一个调用点
Get-ChildItem E:\DeskBox\src\DeskBox -Recurse -Filter *.cs |
  Select-String -Pattern '\.SetLanguage\('

# 12) 通用：本层 ConfigureAwait 仍应为 0
Get-ChildItem E:\DeskBox\src\DeskBox\ViewModels -Filter *.cs |
  Select-String -Pattern 'ConfigureAwait'
```

---

## 7 自评

- **方法**：严格纯静态。所有结论都带 `文件路径:行号`；推断处显式标注"推断，置信度中"（R20-S4-06 的递归前提、R20-S4-15 的 `Register` 前提、R20-S4-18 的活对象前提）。级别按"P0 必现崩溃/数据丢失、P1 常见条件下完全失效、P2 特定条件受损/静默失败/可恢复不一致、P3 健壮性/一致性/可维护性"口径收敛，**没有为了凑数升级**：R19-S4-04（整表撤销）本轮虽发现"撤销后新增项被覆盖写盘"，仍维持 P2 而非升 P1，因为它需要"删除→新增→撤销"三步特定序列。
- **置信度**：复核确认的 12 条为**高**（逐行核对原址，多数原样未动）。新立案 7 条中：R20-S4-01/14/16/17 为**高**（纯代码事实）；R20-S4-11/19 为**中高**（模式与调用点均已取证）；R20-S4-15/18 为**中**（依赖未读的服务实现细节）。
- **最大不确定**：`WeatherWidgetViewModel`（1044 行）+ `DataProcessing.cs`（817 行）与 `WidgetViewModel` 的 File 批量链（约 3,000 行）**完全未读**，因此本报告**不能**声称"ViewModels 层已审完"。若 Round 21 继续 S4，优先补这两块。
- **本轮自证的限制**：① 无法运行应用，故所有"跨线程"结论只能是静态推断（`DispatcherQueue` 归属、`SynchronizationContext` 是否非 null）；② 未读 `ResilientJsonStore`，故 `InitializeAsync` 无 try/catch 是否真会冒到 adapter 未确证（未立案，仅记为 R20-S4-04 的补充）；③ 工作区含 20 个未提交改动，行号可能随提交漂移，复核请以 grep 内容为准而非行号。
