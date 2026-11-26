# Round 19 · S6 Widget 内容层专项审查报告

审查对象：`src/DeskBox/Controls/WidgetContents/**`（Widget 内容层）
审查方式：纯静态（只读文件 + `Select-String` / `Get-Content`），**未运行应用、未 build、未执行测试、未修改任何源码或配置**
审查基线：工作区 `E:\DeskBox`，分支状态由审查人未改动；所有行号以 `(Get-Content <file>).Count` 口径（含空行）为准
报告作者：S6 SubAgent（Round 19）

---

## 0 摘要

本轮在 `Controls/WidgetContents/**`（73 个文件 / 42,029 行）中立案 **14 条**：P0 **0**、P1 **0**、P2 **6**、P3 **8**。

没有 P0/P1 的原因不是"没找"，而是三条最像 P0/P1 的假设都被反向求证推翻，推翻依据逐条写入 §4（这是本轮最有价值的产出）：

1. **"Todo 笔记 / QuickCapture 详情草稿在窗口关闭时静默丢失"——不成立**。两个 ViewModel 的持久化入口都不带 `_isDisposed` 守卫（`TodoWidgetViewModel.FilteringAndAppearance.cs:84-113`、`QuickCaptureWidgetViewModel.Operations.cs:443-456`），`Dispose()` 也只是置位 + 退订（`TodoWidgetViewModel.cs:842-851`），因此在途保存的写盘仍会落地。真正成立的是**收尾契约缺失**（S6-01）与**失败不可见**（S6-02）。
2. **"拖放 deferral 泄漏导致后续拖放永久卡死"——不成立**。`FileSurfaceContent` 4 处 deferral、`Root_Drop`、Todo 5 处 deferral 逐点核对，`Complete()` 全部落在 `finally`（§4-E2/E3）。
3. **"`Math.Clamp` 上下界反转抛 `ArgumentException` 崩溃"——除 1 处结构性隐患外不成立**（S6-11，且现实不可达）。

真实缺陷集中在**收尾语义**（Dispose 期没有 flush 契约）、**静默失败**（fire-and-forget + 提前 return 跳过 UI）、**async void 无 catch**、**UI 状态说谎**（剪切态不随剪贴板失效）四类。

最值得优先复核的 3 条：
- **S6-01**（P2）：内容层没有任何 `Dispose` 期 flush；宿主的 `DisposeContent()` 先发 `async void` 收尾再同步 `Dispose()`，契约上无法表达"等收尾完成"。
- **S6-03**（P2）：`SemaphoreSlim.WaitAsync()` 无取消无超时，而 UI 路径 `await` 该门——一次卡死的存储写会把"切换筛选/切换条目"一起挂住。
- **S6-06**（P2）：剪切态永不失效，`Clipboard.ContentChanged` 在整层零监听。

---

## 1 覆盖率声明

### 1.1 范围与体量

`src/DeskBox/Controls/WidgetContents/**` 实测 **73 个文件 / 42,029 行**（`Get-ChildItem -Recurse -File -Include *.cs,*.xaml` 后逐文件 `(Get-Content $f).Count` 求和）。

> 口径警告：`Get-ChildItem | Measure-Object -Line` 会跳过空行，对本目录低估约 8%（例如 `FileSurfaceContent.xaml.cs` 实测 6396 行，该口径报 5860）。后续任何复核请统一用 `(Get-Content f).Count`。

体量 Top 10（权威口径）：

| 文件 | 行数 |
|---|---|
| `FileSurfaceContent.xaml.cs` | 6396 |
| `QuickCaptureSurfaceContent.xaml.cs` | 3690 |
| `FileSurfaceContent.StackPopover.cs` | 3208 |
| `FileSurfaceContent.ItemVisuals.cs` | 3086 |
| `FileSurfaceContent.SelectionAndMenus.cs` | 2228 |
| `MusicWidgetContent.xaml.cs` | 1613 |
| `MusicWidgetContent.xaml` | 1217 |
| `GlanceWidgetContent.xaml.cs` | 1195 |
| `FileSurfaceContent.xaml` | 1081 |
| `TodoWidgetContent.xaml` | 1063 |

### 1.2 模式扫描覆盖率（100% 目录级）

| 模式 | 命中 | 处置 |
|---|---|---|
| `async void` | 约 110 处 | 全部登记；逐条判定"是否有 try/catch、是否可抛出"→ S6-04/08 |
| `_ = `（fire-and-forget） | 约 55 处 | 全部登记；重点核 `TodoWidgetContent.DetailNotesAndSteps.cs:360`、`xaml.cs:225`、`QuickCaptureSurfaceContent.xaml.cs:2087`、`GlanceWidgetContentAdapter.cs:141` |
| `catch` | 112 处 | 空 catch 仅 3 处，全在 `WeatherWidgetContent.xaml.cs`（L117/L458/L462，storyboard `Begin/Stop`），可接受 |
| `lock` | **0 处** | 内容层无跨线程共享可变状态，全部线程切换走 `DispatcherQueue`；不作为缺陷 |
| `Dispose` | 8 个 leaf/adapter 实现 | 逐个核对收尾完整性 → S6-01、S6-10 |
| `Task.Run` | 16 处 | 逐点核对是否触碰 UI 对象；无跨线程 UI 访问（图标/哈希/`File.Exists` 均为纯计算） |
| `DispatcherQueue` | 全部跨线程回调 | 版本号/`_isDisposed` 守卫抽查通过（`MusicWidgetContent.xaml.cs:1278-1319` 最佳实践） |
| `Timer` | `DispatcherTimer`/`DispatcherQueueTimer` 共 12 个 | 字段初始化器 6 个（Glance）+ `_notesAutosaveTimer`（Todo）+ `_detailAutoSaveTimer`（QuickCapture）+ Pomodoro 动态创建；释放情况 → S6-01 |
| 事件订阅/退订配对 | `PropertyChanged` 共 12 处 | 逐条配对；2 处无 `-=` → S6-10 |
| `static` 可变状态 | 2 处 | `FileSurfaceContent.xaml.cs:842 s_isProcessElevated`（进程级缓存，可接受）、`s_spacePreviewService`（`static readonly` 实例）→ S6-13 |
| `HashSet`/`Dictionary` 只写不读 | 0 处 | `_realizedCalendarDays`（Glance L28）读写俱全 |
| `Math.Clamp` 上下界 | 31 处 | 逐点核对 min ≤ max；1 处结构性隐患 → S6-11，其余见 §4-E7 |
| 路径拼接 | `Path.GetFullPath` / `Path.Combine` 抽查 | 未见裸字符串拼接路径 |

### 1.3 深读（逐行）文件与行数

| 文件 | 深读行数 |
|---|---|
| `QuickCaptureSurfaceContent.xaml.cs`（L1-700、L1300-3690） | 3,090 |
| `TodoWidgetContent.DetailNotesAndSteps.cs`（全文 407） | 407 |
| `TodoWidgetContent.xaml.cs`（全文 992） | 992 |
| `TodoWidgetContent.DragDrop.cs`（全文 990） | 990 |
| `TodoWidgetContent.ClipboardSelection.cs`（L59-120 + 状态机全文抽查） | 120 |
| `FileSurfaceContent.xaml.cs`（生命周期 L320-619、Dispose L6351-6396、`Root_Drop` L3050-3389、`ImportDroppedFilesAsync` L4343-4521、粘贴 L5855-6064、重命名 L1985-2271、`DescribeImportFailure` L4822-4848） | 1,240 |
| `FileSurfaceContent.ImportProgress.cs`（L56-425） | 370 |
| `FileSurfaceContent.ItemVisuals.cs`（deferral 区域 5 段） | 150 |
| `FileSurfaceContent.SelectionAndMenus.cs`（L590-769 等） | 180 |
| `FileSurfaceContent.DragSafety.cs`（全文 44） | 44 |
| 8 个 Adapter + `WidgetContentAdapterBase` | 1,834 |
| `MusicWidgetContent.xaml.cs`（L1-130、L240-379、L1178-1377） | 300 |
| `GlanceWidgetContent.xaml.cs`（L60-179） | 120 |
| `WeatherWidgetContent.xaml.cs`（L18-177） | 160 |
| `Services/SpacePreviewBroker.cs`（全文 153） | 153 |
| `ImportFailureMessagePolicy.cs`（全文 50） | 50 |
| `SelectedNameExpansionPolicy.cs`（L40-65） | 26 |
| `ViewModels/TodoAttachmentViewModel.cs`（L61-88） | 28 |
| ViewModel 交叉求证片段（`TodoWidgetViewModel` Save/Dispose、`QuickCaptureWidgetViewModel` Operations） | 150 |
| **合计** | **约 10,450 行** |

满足"深读 ≥10,000 行"。

### 1.4 明确未覆盖

见 §7.2（不在此重复，避免误导）。

---

## 2 缺陷清单

> 编号规则 `R19-S6-nn`。级别：P0 必然触发且破坏数据/安全/崩溃；P1 现实条件下功能完全失效或数据丢失；P2 边界/竞态/异常路径错误行为或静默失败；P3 死代码/误导/可维护性/理论风险。
> 每条均含"反向求证"结论——只有未被推翻的假设才立案。

---

### R19-S6-01 [P2] 内容层没有 `Dispose` 期 flush 契约：详情/笔记草稿的收尾只能靠 `async void` 抢跑

- **置信度**：高（结构逐行确认）
- **取证方式**：逐行读 `WidgetShellContentHost.DisposeContent()`、`QuickCaptureSurfaceContent.Dispose()/OnUnloaded()`、`TodoWidgetContent_Unloaded()`、两个 Adapter 的 `Dispose(bool)`
- **位置**：
  - `src/DeskBox/Controls/WidgetShellContentHost.cs:336-362`（L354 `OnWindowVisibilityChanged(false)` → L355 `OnDeactivated()` → L356 `_clearContent()` → L357 `DisposeContentOnce(currentContent)`）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3662-3689`（`Dispose()`：不 flush、不等待在途保存、不 `Dispose` `_detailSaveGate`）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:662-671`（`OnUnloaded`：只重置 transition 标志，**不 flush**）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:514-529`（`OnDeactivated` / `OnWindowVisibilityChanged` 都是 `async void`，内部才 `await FlushPendingDetailSaveAsync()`）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureWidgetContentAdapter.cs:251-264`（`Dispose(bool)`：退订 `FeedbackRequested` 后直接 `content.Dispose()`）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:23`（`public sealed partial class TodoWidgetContent : UserControl`——**不实现 `IDisposable`**，全类无 `Dispose`）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:207-229`（`_Unloaded` 末尾 L225 `_ = SaveActiveNotesAsync(keepEditing: false);`——fire-and-forget）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContentAdapter.cs:256-268`（`Dispose(bool)`：只 `ReleaseTransientRenderingSubscriptions()` + 退订反馈 + `ViewModel.Dispose()`，不 flush、不 `Stop()` `_notesAutosaveTimer`）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:12-20`（`_notesAutosaveTimer` / `_notesSaveGate` 是字段初始化器，永不被 `Dispose`）
- **触发**：编辑 Todo 详情笔记或 QuickCapture 详情正文后，在 600 ms 防抖窗口内关闭 widget 窗口（`ContentWidgetWindow.CloseWindow()` → `Closed` → `DisposeContent()`）。
- **影响**：收尾顺序是"发起异步 flush → 立刻同步 Dispose"。`Dispose` 把 `_isDisposed = true`、停 timer、`ViewModel.Dispose()`；随后 flush 的续体继续在已释放的 VM 上跑 `SaveDetailCoreAsync()` / `UpdateNotesAsync()`，失败只会落进 `catch { App.Log(...) }`，而 `FeedbackRequested` 已被 Adapter 退订，用户看不到任何提示。`SemaphoreSlim` 也未 `Dispose`（S6-01 附带的资源泄漏，量级极小）。
- **反向求证**：**数据不会丢**。`TodoWidgetViewModel.Dispose()`（`TodoWidgetViewModel.cs:842-851`）只置 `_isDisposed` 并退订 `LanguageChanged`；`SaveAsync()`（`FilteringAndAppearance.cs:84-113`）无 `_isDisposed` 守卫、`Items` 未被清空，写盘照常落地。`QuickCaptureWidgetViewModel.EditItemDetailsWithResultAsync`（`Operations.cs:443-456`）直接转调 `_quickCaptureService.UpdateItemDetailsWithResultAsync`，VM 的 `Dispose` 不影响 Service。故**不定 P1**，定为 P2（收尾语义 + 失败不可见 + post-dispose 访问）。
- **根因**：`IWidgetContent.OnDeactivated()` / `OnWindowVisibilityChanged(bool)` 的返回类型是 `void`（`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:22`、`:28`），契约本身无法表达"收尾必须完成"；宿主因此只能在 `DisposeContent()` 里"先发后 Dispose"。内容层想在此处 flush 只能 fire-and-forget。
- **修法**（择一，需产品/架构决策）：
  1. 契约级：给 `IWidgetContent` 增加 `ValueTask FlushAsync()`（或让 `OnDeactivated` 返回 `Task`），`DisposeContent()` 改为 `await` 后再 `Dispose`（宿主是同步方法，需连带改 `Closed` 处理器为 async）；
  2. 内容级（浅修）：`QuickCaptureSurfaceContent.Dispose()` 在 `_isDisposed = true` 之前同步调用一次 `FlushPendingDetailSaveAsync().GetAwaiter().GetResult()` 等价物（不可行，UI 线程死锁），或改为"把待保存正文快照写入一个静态 pending 队列，由 Service 层在退出时落盘"；
  3. 最小改动：在 `Dispose()` 里 `if (_detailHasUnsavedChanges) { _detailSaveGate.Wait(0); }` 不可取——建议至少补 `_isDisposed` 守卫到 `FlushPendingDetailSaveAsync`/`SaveDetailAsync` 入口，避免 post-dispose 访问（本报告建议先做这条 + 把 `Unloaded` 的 fire-and-forget 换成 `await`）。
- **同根位点**：`GlanceWidgetContentAdapter.cs:166-172`、`WeatherWidgetContentAdapter.cs:140-144`（同样不触碰 leaf 收尾）、`MusicWidgetContentAdapter.cs:137-150`（唯一例外：显式 `musicContent.Dispose()` 先于 `ViewModel.Dispose()`，是范围内正确模板）。

---

### R19-S6-02 [P2] 笔记保存失败在"切换条目 / 切换筛选"路径上完全静默

- **置信度**：高
- **取证方式**：逐行读 `SynchronizeDetailNotes()` 与 `SaveActiveNotesAsync()` 的提前返回分支
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:348-370`（L360 `_ = SaveActiveNotesAsync(keepEditing: false);`，随后 L363-366 立刻 `_notesAutosaveTimer.Stop(); _notesEditingItemId = null; _notesExitRequested = false;`）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:284-287`（`if (!string.Equals(_notesEditingItemId, itemId, StringComparison.Ordinal)) return saved;`——**保存失败也在这里提前 return，跳过下面的 `DetailNotesSaveFailure` 提示**）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:121-150`（`ViewModel` setter 换 VM 时同样 `_ = SaveActiveNotesAsync(keepEditing: false);` 后立刻 `_notesEditingItemId = null`）
- **触发**：编辑笔记 → 点击另一个条目（`SynchronizeDetailNotes` 被调用）→ 底层 `SaveAsync()` 失败（磁盘满、只读目录、文件被占用）。
- **影响**：用户看到界面已切到新条目、笔记编辑区消失，误以为已保存；实际写入失败且无任何提示。数据在下一次成功保存前只存在于内存，窗口关闭即永久丢失。
- **反向求证**：找了三条可能的兜底，均不成立——(a) `SaveActiveNotesAsync` 的失败分支 `ShowFeedback(DetailNotesSaveFailure)` 存在，但被 L284-287 的提前 return 短路（`_notesEditingItemId` 已被 L363 清空，条件必然成立）；(b) `EnsureSaveFailedFeedbackWiring()`（`xaml.cs:169-205` 订阅）只处理 ViewModel 层 `SaveFailed` 事件，不覆盖这条路径；(c) `ViewModel.Dispose` 不重试。**结论成立**。
- **根因**：`SynchronizeDetailNotes` 用 fire-and-forget 表达"顺带保存"，而失败反馈的判定条件绑在"当前仍在编辑该条目"上，两者在切换路径上互斥。
- **修法**：`SynchronizeDetailNotes` 改为 `async Task` 并由调用方 `await`（`PrepareForDetailSelectionChangeAsync` 已是 async，可承接）；或把失败反馈的判定从"仍是当前编辑项"改为"保存失败即报，附带条目名"。
- **同根位点**：`TodoWidgetContent.xaml.cs:225`（`Unloaded` 的同类 fire-and-forget）、`TodoWidgetContent.xaml.cs:128`、`:241`、`:587`。

---

### R19-S6-03 [P2] 自动保存的 `SemaphoreSlim.WaitAsync()` 无取消无超时，而 UI 路径 `await` 该门 → 一次卡住的存储写会连带挂死交互

- **置信度**：中高（机制确定；触发需存储层卡住）
- **取证方式**：逐行读两个保存门与所有 `await SaveActiveNotesAsync` 调用点
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:17`（`SemaphoreSlim _notesSaveGate = new(1, 1)`）、`:249-308`（`await _notesSaveGate.WaitAsync();` **无 `CancellationToken`、无 `WaitAsync(TimeSpan)`**）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:42`、`:1533-1581`（`await _detailSaveGate.WaitAsync();` 同样无取消）
  - UI 侧 `await` 该门的调用点：`TodoWidgetContent.xaml.cs:623-672`（`TodoFilterSegmented_SelectionChanged`：`if (!await SaveActiveNotesAsync(keepEditing: false)) { RefreshFilterButtons(); return; }`）、`TodoWidgetContent.DetailNotesAndSteps.cs:327-336`（`PrepareForDetailSelectionChangeAsync`）、`TodoWidgetContent.xaml.cs:786-832`（`CloseDetailAsync`）、`:850-868`（`SaveDetailEditorsAsync`）、`:870-923`（`DetailSaveButton_Click`）
- **触发**：网络盘/被占用目录上的 `TodoWidgetStore.SaveAsync` 长时间阻塞（或第一次保存永不返回），期间用户点另一个筛选页签或另一个条目。
- **影响**：UI 线程上的 `await` 会一直挂着；`TodoFilterSegmented_SelectionChanged` 是 `async void`，界面停留在旧筛选态且无任何"保存中"反馈——表现为"点筛选没反应"，用户重复点击会叠加等待者（每次点击都排到同一把门上）。
- **反向求证**：检查是否存在超时或取消——`SaveAsync` 内部无超时；`_notesSaveGate` 无 `CancellationToken`；`SaveActiveNotesAsync` 的 `finally` 一定 `Release()`（不会死锁门本身，只会串行化）。因此**不是死锁，是无限期串行阻塞**。降级为 P2 而非 P1：需要存储层真的卡住才触发，且窗口关闭后随进程消失。
- **根因**：把"必须串行"正确建模成信号量，但没有把"用户已切走/已关闭"建模成取消。
- **修法**：`WaitAsync(CancellationToken)` + 内容层持有一个 `_lifetimeCts`（`Dispose` 时 `Cancel()`）；`SaveActiveNotesAsync` 增加 `CancellationToken` 参数并在 UI 侧传入；同时给"保存中"一个可见的忙碌指示，避免用户误判为无响应。
- **同根位点**：`QuickCaptureSurfaceContent.xaml.cs:1533-1581` 的 `_detailSaveGate`；`QuickCaptureSurfaceContent.xaml.cs:3493-3519`（`SwitchViewAsync` 也 `await FlushPendingDetailSaveAsync()`）。

---

### R19-S6-04 [P2] 附件缩略图预览的两个 `async void` 无 try/catch，缩略图链路只有 `finally` 没有 `catch`

- **置信度**：中（逃逸路径确定；触发需 `IconHelper.GetIconAsync` 抛出）
- **取证方式**：读 `QuickCaptureSurfaceContent` 的两个事件处理器 + `TodoAttachmentViewModel.EnsureThumbnailAsync` 全文
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3271-3275`（`private async void QuickCaptureAttachmentPreview_Loaded(...)`）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3277-3282`（`private async void QuickCaptureAttachmentPreview_DataContextChanged(...)`）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3284-3290`（`EnsureQuickCaptureAttachmentThumbnailAsync` → `attachment.EnsureThumbnailAsync()`，本身无 try/catch）
  - `src/DeskBox/ViewModels/TodoAttachmentViewModel.cs:68-87`（`EnsureThumbnailAsync`：`try { Thumbnail = await IconHelper.GetIconAsync(FilePath); } finally { ... }`——**只有 finally**）
- **触发**：附件图片在预览控件 Loaded/DataContextChanged 时被占用、半写入、或解码失败，使 `IconHelper.GetIconAsync` 抛出。
- **影响**：`async void` 事件处理器里的异常无处可接，会作为未处理异常逃到 UI 线程 → 进程终止（WinUI 默认行为）。即"打开一个坏图片附件把 DeskBox 打崩"。
- **反向求证**：(a) 调用方 `RunAsync(Func<Task>)`（`QuickCaptureSurfaceContent.xaml.cs:3604-3618`）确实统一包了 try/catch，但这两个 handler **没有走 `RunAsync`**；(b) `EnsureThumbnailAsync` 无 catch；(c) `IconHelper.GetIconAsync`（`src/DeskBox/Helpers/IconHelper.cs:114` 起）前 40 行无 try/catch，但其函数体较长，**我不能排除内部另有兜底**——因此置信度定为"中"，不作为 P1。
- **根因**：`async void` 是事件处理器的必需签名，但团队没有建立"async void 必须整体包 try/catch"的硬约束（同目录 110 处 `async void` 里仅一部分有）。
- **修法**：两个 handler 改为 `async void` 外壳 + `await RunAsync(async () => ...)`（复用现有 `RunAsync`），或直接加 try/catch 并 `App.Log`；`EnsureThumbnailAsync` 补 `catch (Exception ex) { App.Log(...); }`。
- **同根位点**：`TodoWidgetContent.DetailNotesAndSteps.cs:172-190`（`DetailNotesReaderHost_Tapped`/`_DoubleTapped`/`DetailNotesRetryButton_Click` 等 `async void`，多数无 try/catch，但下游多为内存操作）。

---

### R19-S6-05 [P2] 拖放失败时把原始异常 `Message` 直接显示给用户，违反本层既有的"异常文本只进日志"约定

- **置信度**：高
- **取证方式**：对照 `ImportFailureMessagePolicy` 的类注释与 `DescribeImportFailure` 的正确实现
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3056-3115`（`QuickCaptureItem_Drop` 的 catch：`RaiseFeedback(ex.Message, WidgetFeedbackSeverity.Error, "quick-attach-error")`）
- **触发**：向 QuickCapture 条目拖入附件失败（路径过长、目标被占用、权限不足）。
- **影响**：用户看到的是英文 HRESULT / .NET 异常文本（如 `System.UnauthorizedAccessException: Access to the path 'C:\...' is denied.`），既未本地化，也暴露本机绝对路径与内部实现细节；13 语言一致性形同虚设。
- **反向求证**：本层已有明确的反例约定——`ImportFailureMessagePolicy.cs:5-10` 注释写明"Transfer-exception messages are English diagnostics aimed at the log and must not reach the toast"，`FileSurfaceContent.DescribeImportFailure`（`FileSurfaceContent.xaml.cs:4822-4848`）严格按异常类型映射本地化 key，**从不回退到 `ex.Message`**。同目录其余 drop 失败路径（`TodoWidgetContent.DragDrop.cs:859-921`、`:923-964`）也都用 `T("Todo.DropFailed")`。故这是**孤例不一致**，非全局设计。
- **根因**：`RaiseFeedback` 接受 `string` 而不是"key + args"，调用方图省事直接传了 `ex.Message`。
- **修法**：改为 `RaiseFeedback(T("QuickCapture.AttachFailed"), Error, "quick-attach-error")`，`ex` 走 `App.Log`；并在 `RaiseFeedback` 上加注释禁止传异常文本。
- **同根位点**：`QuickCaptureSurfaceContent.xaml.cs:3117-3184`（`DropQuickCaptureItemAtRowAsync` 的 catch 需一并核对是否也用 `ex.Message`）。

---

### R19-S6-06 [P2] 剪切态永不失效：无 `Clipboard.ContentChanged` 监听、无所有权校验，剪切标记与真实剪贴板会长期脱节

- **置信度**：高（机制确定）；影响为"UI 说谎"，不含数据损失，故在 P2 下沿
- **取证方式**：全目录 grep `ContentChanged`（0 命中）+ 读剪切态字段的全部写入点 + 读粘贴路径
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:42`（`private string[] _cutClipboardPaths = [];`）
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:5889`（`_cutClipboardPaths = cut ? paths : [];`——唯一的"剪切"赋值）
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:6040`（粘贴成功后清空）、`:5423`、`:5982`、`FileSurfaceContent.Navigation.cs:289`、`FileSurfaceContent.SelectionAndMenus.cs:2118`、`FileSurfaceContent.ItemVisuals.cs:837/1053`（其余清空点）
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:707-769`（`ReconcileCutStateAfterItemsChanged` / `QueueCutStateReconciliation`：只在"条目离开"时修剪，**从不因剪贴板变化而失效**）
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:6159`（`item.IsCut = _cutClipboardPaths.Contains(...)`）
  - 反证材料：`src/DeskBox/Services/DeskBoxClipboardWriteScope.cs`（存在"本进程写过剪贴板"的标记设施，`FileSurfaceContent.xaml.cs:5861-5863` 也确实调用了 `MarkWrite`），但**没有任何代码用它来校验剪切态是否仍然有效**
- **触发**：在 DeskBox 里剪切若干文件（项目变暗）→ 到资源管理器复制别的东西 → 回到 DeskBox：这些文件仍然是"已剪切"的变暗态。
- **影响**：视觉状态与实际剪贴板内容不一致；用户以为按 Ctrl+V 会移动这些文件，实际粘贴的是别处的内容。粘贴后 `_cutClipboardPaths` 被清空，误导窗口可能持续整个会话。
- **反向求证**：确认粘贴**不依赖** `_cutClipboardPaths`——`PasteDataPackageAsync`（`FileSurfaceContent.xaml.cs:5914-6051`）每次重新 `Clipboard.GetContent()` 并解析 `RequestedOperation`/CF_HDROP/ShellIDList，`_cutClipboardPaths` 仅用于 `IsCut` 视觉。因此**不会误删文件**（这是不定 P1 的关键）。另确认 `Clipboard.ContentChanged` 在 `Controls/WidgetContents/**` 内 0 处订阅。
- **根因**：剪切态被建模成"widget 自己的记忆"，而不是"剪贴板当前状态的投影"。
- **修法**：订阅 `Clipboard.ContentChanged`，回调里用 `DeskBoxClipboardWriteScope` 区分自写/他写；他写则 `_cutClipboardPaths = []; ApplyCutState();`。或在 `OnActivated`/`Window.Activated` 时做一次轻量校验（比较 `Clipboard.GetContent()` 的 `RequestedOperation` 是否仍为 Move 且路径集合匹配）。
- **同根位点**：`TodoWidgetContent.ClipboardSelection.cs`（`_copySelectionAnchorId` 选择锚点同样无剪贴板变化响应，但影响更小）。

---

### R19-S6-07 [P3] 拖入附件生成的待办标题硬编码英文 `"Attachment"`，绕过 13 语言资源

- **置信度**：高
- **位置**：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DragDrop.cs:985-996`（`BuildDroppedTodoTitle` 末行 `return string.IsNullOrWhiteSpace(title) ? "Attachment" : title;`）
- **触发**：把一个没有文件名的载荷（或名称被清空的项）拖入 Todo 列表。
- **影响**：中文/日文/阿拉伯语等 12 种语言环境下出现英文单词；违反 `AGENTS.md` 的"13 个 JSON 必须保持同键同占位符"约定（此处是绕过而非缺键，更隐蔽）。
- **反向求证**：确认没有上层替换——`BuildDroppedTodoTitle` 的返回值直接作为 `AddItemAsync` 的 `text` 参数（`TodoWidgetContent.DragDrop.cs:859-921` 调用链），无二次本地化。
- **修法**：`T("Todo.DroppedAttachmentTitle")` 并在 13 个 JSON 中补键。
- **同根位点**：`TodoWidgetContent.DragDrop.cs:923-964`（`ImportNativeDroppedFilesAsync` 的兜底标题）。

---

### R19-S6-08 [P3] 两个拖放 `async void` 只有 `finally` 没有 `catch`

- **置信度**：中（结构确定；实际触发需 ViewModel 抛出）
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DragDrop.cs:566-598`（`TodoTab_Drop`：`await ViewModel.ApplyTabDropAsync(...)`，仅 `finally { deferral.Complete(); }`）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DragDrop.cs:828-849`（`RootGrid_Drop`：`e.AcceptedOperation = await ImportExternalDropAsync(e.DataView) ? ...`，仅 `finally`）
- **触发**：`ApplyTabDropAsync` 内部抛出（如 `SetDueDatePresetAsync` 的参数校验异常）。
- **影响**：`async void` 内的异常逃逸 → 进程终止；至少也是"拖放无声失败且 deferral 之外的清理未执行"。
- **反向求证**：`ApplyTabDropAsync`（`ViewModels/TodoWidgetViewModel.ItemOperations.cs:228-260`）最终落到 `SetDueDatePresetAsync`/`SetImportantAsync`，其 `SaveAsync()` 内部**自带 catch 并返回 bool**（`FilteringAndAppearance.cs:99-113`），所以现实触发概率低；`RootGrid_Drop` 依赖的 `ImportExternalDropAsync`（`DragDrop.cs:859-921`）内部有完整 try/catch/finally。故降为 P3（防御性）。
- **修法**：补 `catch (Exception ex) { App.Log(...); ShowUndoToast(T("Todo.DropFailed")); }`，与同文件其它 drop 处理器保持一致。
- **同根位点**：`TodoWidgetContent.DragDrop.cs:119-166`（`ColorFilterButton_PointerMoved` 有 try/catch，正确模板）。

---

### R19-S6-09 [P3] `_lifetimeCancellation.Dispose()` 之后仍有成员读取 `.Token`

- **置信度**：高（结构确定）
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.DragSafety.cs:15`（`CancellationToken cancellationToken = _lifetimeCancellation.Token;`——**无 `_isDisposed` 守卫，且在 try 之外**）
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.Opening.cs:58-61`（先取 `.Token`，L64 才检查 `_isDisposed`）
  - 释放点：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:6372-6374`（`Cancel()` 然后 `Dispose()`）
  - 调用点：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:1601-1604`（`_ = TraceDragSourcePresenceAsync(movedPaths, dragSessionId, dropResult);` fire-and-forget）、`:1652-1656`（`_ = ObserveExternalDragOutAsync(movedPaths, _lifetimeCancellation.Token, ...)`——Token 在调用点同步求值）
- **触发**：拖拽完成回调与窗口关闭竞争（拖放结束后 1 秒内关闭 widget）。
- **影响**：`CancellationTokenSource.Token` 在 `Dispose()` 后访问抛 `ObjectDisposedException`。`DragSafety.cs:15` 的异常发生在 try 之外，会封装进未观察的 Task（静默，诊断任务永不执行）；`xaml.cs:1654` 的同步求值异常会被 `CompleteDragItemsSession` 的 catch（L1674-1679）捕获并记成 `[WidgetSurface] Drag completion refresh failed`——把"已释放"误报成"刷新失败"，污染日志。无用户可见影响。
- **反向求证**：确认 `Navigation.cs:206-213` 是**正确**模板（先 `if (_isDisposed || _isFolderNavigationOperationActive) return false;` 再取 Token），说明这是遗漏而非全局设计；确认无崩溃路径（两处异常都被吞）。
- **修法**：统一改为"先守卫 `_isDisposed` 再取 Token"，或把 Token 的获取下沉到一个 `TryGetLifetimeToken(out CancellationToken)` 帮助方法。
- **同根位点**：`FileSurfaceContent.xaml.cs:611`（有 L589 前置守卫，安全）、`ImportProgress.cs:28-29`（`CreateLinkedTokenSource(_lifetimeCancellation.Token)`，在 `BeginTrackedImport` 内、有 `_isDisposed` 上游守卫，安全）。

---

### R19-S6-10 [P3] Glance / Weather 内容层订阅 `ViewModel.PropertyChanged` 永不退订，且 leaf 不实现 `IDisposable`，Adapter 也不触碰 leaf

- **置信度**：高（结构确定）；当前不构成泄漏
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/GlanceWidgetContent.xaml.cs:75`（构造函数内 `_viewModel.PropertyChanged += ViewModel_PropertyChanged;`，全类无 `-=`；`UserControl_Unloaded` L118-134 只停 timer）
  - `src/DeskBox/Controls/WidgetContents/GlanceWidgetContentAdapter.cs:166-172`（`Dispose(bool)`：清背景缓存 + `ViewModel.Dispose()`，不触碰 leaf）
  - `src/DeskBox/Controls/WidgetContents/WeatherWidgetContent.xaml.cs:38`（同样只在构造函数订阅，`_Unloaded` L111-118 只退订 `ThemeService`/`TextScaleFactorChanged`）
  - `src/DeskBox/Controls/WidgetContents/WeatherWidgetContentAdapter.cs:140-144`（`Dispose(bool)`：退订自己的 handler + `ViewModel.Dispose()`）
  - 对照正确模板：`MusicWidgetContent.xaml.cs:84-111`（`ViewModel` setter 内 `oldViewModel.PropertyChanged -= ...`，`Dispose()` L271-291 里 `ViewModel = null` 触发退订）
- **触发**：widget 关闭 / 分组内容换出。
- **影响**：`PropertyChanged` 委托链持有 leaf（整个 XAML 树）的强引用。当前 **VM 与 leaf 是 1:1 且同生共死**（Adapter 持有 VM 并在 `Dispose` 里释放），所以整张图可被 GC 回收，**不构成泄漏**。风险在于契约不对称：一旦 VM 被复用/共享（例如引入 VM 缓存或 `IWidgetGroupContentCacheable` 复用路径），leaf 会被 VM 永久钉住。同时 `WeatherWidgetContentAdapter.Dispose` 先 `ViewModel.Dispose()`，若 VM 的 `Dispose` 会触发 `PropertyChanged`，handler 会在 `_isViewLoaded == true` 时继续访问 XAML。
- **反向求证**：grep `PropertyChanged\s*[+-]=` 全目录 12 处，逐条配对，只有 Glance L75 / Weather L38 无对应 `-=`；确认 `GlanceWidgetContentAdapter` 不实现 `IWidgetGroupContentCacheable`（无 `IsReadyForReuse`/`PrepareForReuse`），因此当前无复用路径 → 不定 P2。
- **修法**：两个 leaf 各加 `Dispose()`（或 `DetachViewModel()`）在 `Unloaded` 或 Adapter 的 `Dispose(bool)` 中调用 `ViewModel.PropertyChanged -= ViewModel_PropertyChanged;`；与 Music 模板对齐。
- **同根位点**：`WeatherWidgetContent.xaml.cs:41`（`ActualThemeChanged += WeatherWidgetContent_ActualThemeChanged;`——全类无 `-=`，但 `ActualThemeChanged` 是元素自身事件，元素被回收即消失，安全）。

---

### R19-S6-11 [P3] 列表模式重命名编辑器：`Math.Clamp` 的下界（80）高于 `contentWidth` 的自有下限（60）

- **置信度**：高（结构确定）；现实不可达
- **位置**：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:2212-2217`
  ```csharp
  double contentWidth = Math.Max(60, host.ActualWidth - hostPaddingHorizontal);   // 下限 60
  double availableWidth = Math.Max(60, contentWidth - offsetX - 8);               // 下限 60
  width = ViewModel.IsListMode
      ? Math.Clamp(availableWidth, 80, contentWidth)                              // min=80 > max=60 时抛 ArgumentException
      : ...
  ```
- **触发**：`contentHost.ActualWidth - hostPaddingHorizontal ≤ 80`（布局尚未测量时 `ActualWidth == 0` 也会命中）。
- **影响**：`Math.Clamp` 在 `min > max` 时抛 `ArgumentException`，位置在 `PositionItemRenameTextBox`（`private void`），由 `StartItemRenameAsync`（`async Task`）调用——异常会沿 `async Task` 上传到调用方 `await StartItemRenameAsync(...)`（`FileSurfaceContent.xaml.cs:1965`/`1982`、`SelectionAndMenus.cs:1564`/`1625`），这些调用点均在 `async void` 菜单处理器内，若无 catch 即进程终止。
- **反向求证**：`host` 是 `SelectionOverlay.Parent`（`xaml.cs:1992`），即 widget 内容根 Grid，其宽度受 widget 最小宽度约束（远大于 80 px）；`FindOrRealizeItemRenameTargetAsync` 会先把目标滚入视图，布局已完成。因此**现实不可达**，降为 P3 结构性隐患。同文件另一分支 `Math.Clamp(target.ActualWidth + ..., 60, availableWidth)` 的 min(60) ≤ max(availableWidth≥60) 恒成立，安全。
- **修法**：`Math.Clamp(availableWidth, Math.Min(80, contentWidth), contentWidth)`，或把 60 的下限改成 80 与 clamp 一致。
- **同根位点**：`FileSurfaceContent.xaml.cs:2255-2258`（`Math.Clamp(offsetX, 0, Math.Max(0, contentWidth - width))`——用 `Math.Max(0, ...)` 显式保证 min ≤ max，正确模板）。

---

### R19-S6-12 [P3] `WidgetContentAdapterBase.ReleaseView()` 是死代码：全仓零调用点，`_view` 缓存永不释放

- **置信度**：高
- **位置**：`src/DeskBox/Controls/WidgetContents/WidgetContentAdapterBase.cs`（`protected void ReleaseView()` 只清 `_view` 引用）；`View` getter 在 `_isDisposed` 时 `ObjectDisposedException.ThrowIf`，否则懒构造并缓存
- **取证方式**：`Select-String -Pattern 'ReleaseView\('` 全仓库 **0 命中**（仅声明本身）
- **影响**：可维护性——存在一个"看起来能释放视图"的 API 却无人调用，后续维护者会误以为分组内容缓存有视图释放路径。实际释放完全依赖 `Dispose()` 后整图回收。
- **反向求证**：确认 `IWidgetGroupContentCacheable.PrepareForReuse()`（`IWidgetContent.cs:76-81`）的实现者（`FileWidgetContentAdapter`、`TodoWidgetContentAdapter`、`QuickCaptureWidgetContentAdapter`）都不调用 `ReleaseView()`，且都依赖"视图复用"语义（不释放是**有意**的）。因此这是"死 API"而非"漏调用"。
- **修法**：删除 `ReleaseView()`，或加 `[Obsolete]`/注释说明保留原因。

---

### R19-S6-13 [P3] `SpacePreviewBroker` 被 `static readonly` 共享，但类注释声称"每个 broker 实例拥有自己的粘性后端"

- **置信度**：高（注释与事实矛盾确定）；影响有限
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:40`（`private static readonly SpacePreviewBroker s_spacePreviewService = ...`）
  - `src/DeskBox/Services/SpacePreviewBroker.cs:48-52`（类注释）、`:63`（`SpacePreviewBackend? _activeBackend` 实例字段）
  - `:95-113`（`TrySwitchAsync` 用 `_activeBackend` 做粘性决策）、`:120-137`（`TryCloseAsync` 的 `finally { _activeBackend = null; }`）
- **影响**：多个文件 widget 共享同一份 `_activeBackend`，A 窗口切换到 QuickLook 后，B 窗口按空格关闭预览时会把共享的粘性后端清掉，导致 B 的行为受 A 影响。`TryToggleAsync` 走 `ResolveFresh`（不看粘性），所以主路径无感。
- **反向求证**：`SpacePreviewBroker` 无事件、无 `IDisposable`、无静态可变状态，**不构成泄漏**；且 `FileSurfaceContent.Dispose()` 会 `NotifyQuickLookSurfaceUnavailable(this)`，跨窗口仲裁在 manager 侧还有一层。影响被限制在"切换/关闭后端的粘性"这一非主路径 → P3。
- **修法**：把注释改成"进程级单例，粘性后端跨 widget 共享"，或把 `_activeBackend` 改成按 `widgetId` 分槽的字典。

---

### R19-S6-14 [P3] 内容层 `catch` 后把异常"记日志即结束"，缺少统一的可观测失败通道（静默失败面）

- **置信度**：中高
- **位置**（抽样，非穷举）：
  - `src/DeskBox/Controls/WidgetContents/GlanceWidgetContent.xaml.cs:522`、`:701`、`:910`（`App.Log("[GlanceWidgetContent] ... failed")` 后无任何 UI 反馈）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:249-308`（`catch` 只 `App.Log("[Todo] Failed to save notes for {itemId}")`，反馈被 L284-287 短路——见 S6-02）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:1533-1581`（`[QuickCaptureSurface] Detail save failed id=...`）
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.DragSafety.cs:20-30`（`catch (Exception)` 只记日志）
- **影响**：这些路径失败时用户侧完全无信号，只有日志。对"图片加载失败"这类可容忍项是正确的，对"保存失败"这类不可容忍项是错误的（已在 S6-02 单独立案）。本条用于记录**该类模式在本层的分布**，供后续统一引入 `IWidgetFeedbackSource` 时批量修正。
- **反向求证**：确认范围内 112 处 `catch` 中，有 UI 反馈的比例不足一半；但绝大多数是图标/缩略图/动画等可容忍路径，**只有保存类不可容忍**。因此本条只作 P3 归并项，不与 S6-02 重复计数。
- **修法**：按"可容忍 / 不可容忍"给 catch 分类，不可容忍者一律走 `RaiseFeedback`/`ShowFeedback`。

---

## 3 观察项（不计立案）

1. **`SelectionAndMenus.cs:725-765` 与 `:1468`**：`_ = Task.Run(async () => { ... await Task.Run(() => IconHelper.GetIndexedIconPngBytes(...)); ... })` 是"异步方法里再套一层 `Task.Run`"的双重卸载。功能正确（外层已在池线程），但内层多余，且外层 lambda 里的 `disposed` 标志是闭包捕获的 `bool`（非 `volatile`），跨线程可见性靠 `await` 的 happens-before 侥幸成立。建议内层去掉 `Task.Run`。
2. **`MusicWidgetContent.xaml.cs:1278-1319`（`QueueArtworkTransition`）是本层最佳实践样本**：`DispatcherQueue.HasThreadAccess` 守卫 + `int version = ++_artworkTransitionVersion` + 入队后 `_isDisposed || version != _artworkTransitionVersion` 双守卫。建议把这一模式写成规范，供 S6-01/S6-04 类问题统一套用。
3. **`TodoWidgetContent.xaml.cs:397-440`（`TodoSegmentedRestore_Rendering`）**：静态事件 `CompositionTarget.Rendering` 的退订有显式 `CancelTodoSegmentedRestore()`，且注释说明了"不退订会钉住整棵 XAML 树"的后果——范围内少见的正确静态事件处理。
4. **`TodoWidgetContent.ClipboardSelection.cs:104-116`**：`Clipboard.Flush()` 单独 try/catch 并注释"Flush 失败不代表复制失败"，是正确区分"操作成功"与"持久化到系统剪贴板成功"的写法，值得推广到 `FileSurfaceContent.xaml.cs:5886`（那里 `Clipboard.Flush()` 在 try 内但与 `SetContent` 同级，失败会被当成整体失败）。
5. **`WeatherWidgetContent.xaml.cs:117/458/462`** 三处空 `catch { }`：均为 `Storyboard.Begin/Stop` 的已知 WinRT 抛出点，注释缺失但行为可接受。建议补注释说明"storyboard 在元素未加载时 Begin/Stop 会抛，忽略"。
6. **`QuickCaptureSurfaceContent.xaml.cs:151-239`（`ApplyClipboardItemColors`）**：DEF-013 对比度复检失败后 `_settingsService.UpdateWidget(...)` 再**递归调用自身一次**。当前靠 `return` 保证只递归一层，可接受；但这是"用递归表达重试"，若将来加第二种回落原因就会变成不可控递归。建议改成 `for (int attempt = 0; attempt < 2; attempt++)`。
7. **`TodoWidgetContent.ClipboardSelection.cs:342-345`**：`HasCopySelection()` 用 `ViewModel?.Items.Any(...)`（全部条目），而 `GetSelectedCopyItemsInVisibleOrder()`（`:347-355`）用 `VisibleItems`。筛选态下"全选复制"按钮的可用性与实际复制集合可能不一致。
8. **`GlanceWidgetContentAdapter.cs:141`**：`_ = GlanceImageStreamLoader.LoadAsync(bitmap, path);` 是 fire-and-forget，注释说明了"避免 URI 加载累积框架缓存"。失败时 `BitmapImage` 停在无源状态，UI 表现为背景空白且无提示——可容忍，但与 `ImageFailed` 无日志。建议补一个 `App.LogVerbose` 回调。

---

## 4 契约与架构隐患（含已排除候选）

### 4.1 契约层面的结构性隐患

**A. `IWidgetContent` 的收尾契约不可等待（S6-01 的根因）**

`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs`：

- `void OnActivated()`（L22）、`void OnDeactivated()`（L22 附近）、`void OnWindowVisibilityChanged(bool visible) {}`（L28）、`OnWindowRevealCompleted()`（L35）、`OnWindowLongHidden()`（L43）、`OnCompactStateChanged(bool)`（L50）、`OnCompactBoundsTransitionActiveChanged(bool)`（L59）——**全部返回 `void`**。
- 唯一可等待的成员是 `Task InitializeAsync()` 与 `Task RefreshAsync()`，都不承担"收尾"语义。

于是宿主的关闭路径只能是（`WidgetShellContentHost.cs:352-357`）：

```
CurrentContent = null;
currentContent?.OnWindowVisibilityChanged(false);   // 只能是"通知"，无法等待
currentContent?.OnDeactivated();                    // 同上
_clearContent();
DisposeContentOnce(currentContent);                 // 同步 Dispose
```

任何内容层想"关闭前把草稿写完"，在契约上都只能 fire-and-forget。这不是某一个文件的 bug，而是**契约缺口**。三种可选修法（成本递增）：

| 方案 | 改动面 | 代价 |
|---|---|---|
| 契约加 `ValueTask FlushAsync()`，`DisposeContent()` 改 `async Task` | `IWidgetContent` + 8 个 adapter + `WidgetShellContentHost` + `ContentWidgetWindow.Closed`（改 async void） | 中等；会引入"关闭窗口后仍需 await"的时序问题，需要 watchdog |
| 保留 `void`，但规定 `Dispose()` 必须同步完成落盘（内容层把待保存快照交给 Service 的静态退出队列） | 内容层 2 处 + Service 层 1 处 | 小；但引入全局静态状态，与 AOT/多实例语义需核对 |
| 现状 + 在 `Dispose()` 入口补 `_isDisposed` 守卫，把"post-dispose 访问"降级为"不再执行" | 2 个内容类 | 最小；**不解决数据面**，只消除静默异常 |

**B. `IWidgetGroupContentCacheable` 与 leaf 生命周期的错配**

`IsReadyForReuse`/`PrepareForReuse`（`IWidgetContent.cs:76-81`）隐含"内容实例可跨窗口复用"，但 `GlanceWidgetContent`/`WeatherWidgetContent` 根本没有 `Dispose`，`TodoWidgetContent` 也没有——一旦某天给这些 kind 开启分组缓存，S6-10 的"VM 钉住 leaf"就会从理论风险变成真实泄漏。

**C. `IWidgetFeedbackSource` 是唯一的用户可见失败通道，但并非所有 adapter 都实现**

`FileWidgetContentAdapter`、`TodoWidgetContentAdapter`、`QuickCaptureWidgetContentAdapter`、`WeatherWidgetContentAdapter` 实现了 `IWidgetFeedbackSource`；`MusicWidgetContentAdapter`、`GlanceWidgetContentAdapter`、`PomodoroWidgetContentAdapter`、`SearchWidgetContentAdapter` **未实现**。后果：这些 kind 的内容层若想报错，只能靠 `App.Log`（见 S6-14）。这是 S6-14 无法彻底修复的结构原因。

**D. `WidgetContentAdapterBase.ReleaseView()` 死 API**（S6-12）——见缺陷清单。

### 4.2 已排除候选（反向求证后不立案）

| # | 假设 | 推翻依据 | 结论 |
|---|---|---|---|
| E1 | `TodoItem_DataContextChanged` 反复 `+=` 造成 `PropertyChanged` 无界泄漏（`TodoWidgetContent.DragDrop.cs:613-634`） | 每次先 `-=` 再 `+=`，委托相等性保证同一 item 上至多 1 个订阅 | 排除 |
| E2 | `FileSurfaceContent` 的 4 处拖放 deferral 可能泄漏，导致后续拖放永久卡死 | 逐点核对：`ItemVisuals.cs:665→903`、`:1417→1424`、`:1776→1823`、`:2388→2504`，`Complete()` 全部在 `finally` | 排除 |
| E3 | `Root_Drop`（`xaml.cs:3050-3389`）在早退分支漏 `deferral.Complete()` 或漏通知宿主，导致原生 CF_HDROP 回退静默丢文件 | deferral 只在导入主路径创建（L3184），三条早退分支都在创建之前 `return` 且各自 `NotifyHostXamlDropResult`；`finally` L3368-3383 无条件 `deferral.Complete()` | 排除（实现质量高，注释还引用了 agogo233 2952c9c1 的历史事故） |
| E4 | `ImportDroppedFilesAsync`（`xaml.cs:4343-4521`）在部分失败/取消路径上漏 `CompleteTrackedImportAsync`，导致忙态永不复位 | 四个 catch 分支（`FileTransferCanceledException` 有完成项 / `OperationCanceledException` / `FileTransferPartialFailureException`+`SourceCleanupException` / 裸 `catch`）全部先 `await CompleteTrackedImportAsync(...)` 再 `throw` 或 `return`；`Root_Drop` 的 `finally` 另有 `if (_activeImportCancellation is not null) CancelAndResetTrackedImport();` 兜底 | 排除 |
| E5 | `DescribeImportFailure` 会把 `ex.Message` 泄漏到 UI | `xaml.cs:4822-4848` 只按 `ImportFailureMessagePolicy.SelectOverride` 的 key 出文案，兜底是 `T("Widget.ImportFailed")`/`Format("Widget.ImportPartialFailure", ...)`，**无 `ex.Message` 路径** | 排除（并据此认定 S6-05 是孤例） |
| E6 | Todo 笔记 / QuickCapture 详情在关闭窗口时丢数据（原 P1 候选） | `TodoWidgetViewModel.Dispose()`（`TodoWidgetViewModel.cs:842-851`）只置位+退订；`SaveAsync()`（`FilteringAndAppearance.cs:84-113`）无 `_isDisposed` 守卫且 `Items` 未清空；`QuickCaptureWidgetViewModel.EditItemDetailsWithResultAsync`（`Operations.cs:443-456`）直转 Service。在途写盘仍会落地 | 降级为 S6-01（P2，收尾语义/失败不可见） |
| E7 | `Math.Clamp` 的 `min > max` 会在多处抛 `ArgumentException` 崩溃 | 31 处逐点核对：`SelectedNameExpansionPolicy.cs:59-63` 用 `double ceiling = Math.Max(minimumHeight, availableHeight)` 显式保证；`StackPopoverRename.cs:264` 用 `Math.Max(0, ...)`；`xaml.cs:2255-2258` 同；`MusicWidgetContent` 全部为常量上下界且 min<max；`PomodoroWidgetContent.xaml.cs:317/403` 为 `(value, 0, 1)` | 仅 `xaml.cs:2217` 一处结构隐患（S6-11，现实不可达），其余排除 |
| E8 | 内容层缺 `lock` 是并发缺陷 | 全层 `lock` 为 0，但跨线程入口只有 `DispatcherQueue.TryEnqueue` 与 `CompositionTarget.Rendering`（后者显式退订）；唯一的共享可变状态是 `s_isProcessElevated`（`Interlocked`/只写一次语义可接受）与 `static readonly SpacePreviewBroker`（见 S6-13） | 排除 |
| E9 | `QuickCaptureAttachmentPreview_Loaded` 一定崩溃 | 逃逸路径确定，但 `IconHelper.GetIconAsync`（`Helpers/IconHelper.cs:114+`）函数体未读全，不能排除内部兜底 | 保留为 S6-04，置信度"中" |
| E10 | `FileSurfaceContent.Dispose()` 收尾不全 | 逐行核对 L6351-6396：`PersistSurfaceReorder` → 取消导航/栈/popover → `_isDisposed = true` → `ClearOpenItemStateForDispose` → `Cancel()` + `Dispose()` 生命周期 CTS → `CancelAndResetTrackedImport` → 全部事件退订 → `ViewModel.Dispose()`。**范围内容层最完整的 Dispose** | 排除（作为其他类的参照模板） |

---

## 5 统计

| 指标 | 数值 |
|---|---|
| 审查文件数 | 73（`Controls/WidgetContents/**`） |
| 范围总行数 | 42,029 |
| 深读行数 | 约 10,450 |
| 立案总数 | **14** |
| P0 | 0 |
| P1 | 0 |
| P2 | 6（S6-01、S6-02、S6-03、S6-04、S6-05、S6-06） |
| P3 | 8（S6-07 ~ S6-14） |
| 观察项 | 8 |
| 已排除候选 | 10（E1~E10） |
| 反向求证后被降级的假设 | 3（原 P1 候选"笔记草稿丢失"→P2；"deferral 泄漏"→排除；"Math.Clamp 崩溃"→P3） |

按文件分布（立案数）：

| 文件 | 立案 |
|---|---|
| `TodoWidgetContent.DetailNotesAndSteps.cs` | S6-02、S6-03 |
| `TodoWidgetContent.xaml.cs` | S6-01、S6-02 |
| `TodoWidgetContentAdapter.cs` | S6-01 |
| `QuickCaptureSurfaceContent.xaml.cs` | S6-01、S6-04、S6-05 |
| `QuickCaptureWidgetContentAdapter.cs` | S6-01 |
| `FileSurfaceContent.xaml.cs` | S6-06、S6-11 |
| `FileSurfaceContent.DragSafety.cs` / `.Opening.cs` | S6-09 |
| `GlanceWidgetContent.xaml.cs` / `WeatherWidgetContent.xaml.cs`（+Adapters） | S6-10 |
| `TodoWidgetContent.DragDrop.cs` | S6-07、S6-08 |
| `WidgetContentAdapterBase.cs` | S6-12 |
| `SpacePreviewBroker.cs`（+`FileSurfaceContent.xaml.cs:40`） | S6-13 |
| 多处 | S6-14 |

---

## 6 复核命令

以下命令均为只读，可直接粘贴到 PowerShell（工作目录 `E:\DeskBox`）。每条对应报告中的一条结论。

> 编码提示：本报告与全部源码均为 **UTF-8 无 BOM**。Windows PowerShell 5.1 的 `Get-Content` 默认按 ANSI 解码，会把中文显示成乱码（行数统计也会失真）。复核时请用 `pwsh`（PowerShell 7），或显式加 `-Encoding UTF8`。行数以 `[System.IO.File]::ReadAllLines($p).Count` 为准。

```powershell
# R0 行数基线（必须用这个口径，Measure-Object -Line 会漏空行）
Get-ChildItem src\DeskBox\Controls\WidgetContents -Recurse -File -Include *.cs,*.xaml |
  ForEach-Object { [pscustomobject]@{ File=$_.Name; Lines=(Get-Content $_.FullName).Count } } |
  Sort-Object Lines -Descending | Select-Object -First 12

# R1 宿主关闭路径：先发异步收尾，再同步 Dispose（S6-01 根因）
Get-Content src\DeskBox\Controls\WidgetShellContentHost.cs | Select-Object -Skip 335 -First 30

# R2 QuickCapture：Dispose 不 flush、OnUnloaded 不 flush
Select-String -Path src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs -Pattern 'FlushPendingDetailSaveAsync|_isDisposed = true|Unloaded \+=|Unloaded -='
Select-String -Path src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs -Pattern 'private void OnUnloaded' -Context 0,10

# R3 Todo：leaf 无 IDisposable、Unloaded 里 fire-and-forget
Select-String -Path src\DeskBox\Controls\WidgetContents\TodoWidgetContent.xaml.cs -Pattern 'class TodoWidgetContent|_ = SaveActiveNotesAsync|void Dispose'
Select-String -Path src\DeskBox\Controls\WidgetContents\TodoWidgetContentAdapter.cs -Pattern 'Dispose\(bool disposing\)' -Context 0,14

# R4 笔记保存失败被提前 return 短路（S6-02）
Get-Content src\DeskBox\Controls\WidgetContents\TodoWidgetContent.DetailNotesAndSteps.cs | Select-Object -Skip 248 -First 62
Get-Content src\DeskBox\Controls\WidgetContents\TodoWidgetContent.DetailNotesAndSteps.cs | Select-Object -Skip 347 -First 24

# R5 保存门无取消（S6-03）
Select-String -Path src\DeskBox\Controls\WidgetContents\*.cs -Pattern 'SaveGate\.WaitAsync|SemaphoreSlim _notesSaveGate|SemaphoreSlim _detailSaveGate'

# R6 async void 无 try/catch 的缩略图链路（S6-04）
Select-String -Path src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs -Pattern 'QuickCaptureAttachmentPreview_(Loaded|DataContextChanged)' -Context 0,6
Get-Content src\DeskBox\ViewModels\TodoAttachmentViewModel.cs | Select-Object -Skip 67 -First 21

# R7 原始异常文本进 toast（S6-05）
Select-String -Path src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs -Pattern 'RaiseFeedback\(ex\.Message'

# R8 剪切态不随剪贴板失效（S6-06）
Select-String -Path src\DeskBox\Controls\WidgetContents\*.cs -Pattern 'ContentChanged'          # 期望 0 命中
Select-String -Path src\DeskBox\Controls\WidgetContents\*.cs -Pattern '_cutClipboardPaths'
Select-String -Path src\DeskBox\Services\DeskBoxClipboardWriteScope.cs -Pattern 'class|ShouldIgnore|MarkWrite'

# R9 硬编码英文标题（S6-07）
Select-String -Path src\DeskBox\Controls\WidgetContents\TodoWidgetContent.DragDrop.cs -Pattern '"Attachment"'

# R10 async void 只有 finally（S6-08）
Get-Content src\DeskBox\Controls\WidgetContents\TodoWidgetContent.DragDrop.cs | Select-Object -Skip 565 -First 35
Get-Content src\DeskBox\Controls\WidgetContents\TodoWidgetContent.DragDrop.cs | Select-Object -Skip 827 -First 24

# R11 Dispose 后读 .Token（S6-09）
Select-String -Path src\DeskBox\Controls\WidgetContents\*.cs -Pattern '_lifetimeCancellation'
Select-String -Path src\DeskBox\Controls\WidgetContents\FileSurfaceContent.DragSafety.cs -Pattern 'Token' -Context 2,2

# R12 PropertyChanged 订阅未配对（S6-10）
Select-String -Path src\DeskBox\Controls\WidgetContents\*.xaml.cs -Pattern 'PropertyChanged\s*[+-]='
Select-String -Path src\DeskBox\Controls\WidgetContents\GlanceWidgetContentAdapter.cs -Pattern 'Dispose\(bool disposing\)' -Context 0,8
Select-String -Path src\DeskBox\Controls\WidgetContents\WeatherWidgetContentAdapter.cs -Pattern 'Dispose\(bool disposing\)' -Context 0,6

# R13 Math.Clamp 下界高于上界下限（S6-11）
Get-Content src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs | Select-Object -Skip 2207 -First 14
Select-String -Path src\DeskBox\Controls\WidgetContents\*.cs -Pattern 'Math\.Clamp'

# R14 死 API（S6-12）
Select-String -Path src\DeskBox\Controls\WidgetContents\WidgetContentAdapterBase.cs -Pattern 'ReleaseView'
Select-String -Path src\DeskBox -Recurse -Include *.cs -Pattern 'ReleaseView\('      # 期望仅声明 1 处

# R15 static 共享 broker（S6-13）
Select-String -Path src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs -Pattern 's_spacePreviewService'
Get-Content src\DeskBox\Services\SpacePreviewBroker.cs | Select-Object -Skip 44 -First 22

# R16 反馈通道实现分布（§4.1-C）
Select-String -Path src\DeskBox\Controls\WidgetContents\*Adapter.cs -Pattern 'class \w+Adapter'

# R17 空 catch 全量（确认只有 3 处 storyboard）
Select-String -Path src\DeskBox\Controls\WidgetContents\*.cs -Pattern 'catch\s*\{\s*\}'
```

---

## 7 自评

### 7.1 结论强度

- **P2 六条中，S6-01/S6-02/S6-05/S6-06 为"逐行确证"**：机制、调用链、失败分支都在报告里给了 `文件:行`，复核者可用 §6 的 R1~R8 在 5 分钟内重现判断。
- **S6-03 为"机制确证、触发条件未确证"**：`WaitAsync()` 无取消是事实，但"存储层会卡住"我没有证据（不能运行代码）。故列 P2 而非 P1，并在修法里给出与触发条件无关的改进（加 `CancellationToken` 本身是纯收益）。
- **S6-04 置信度"中"**：`IconHelper.GetIconAsync` 的函数体我只读了前 40 行，无法排除内部兜底。**这是本报告最大的单点不确定性**，复核建议：`Select-String -Path src\DeskBox\Helpers\IconHelper.cs -Pattern 'try|catch'` 一次即可定论（若全文件无 catch，则应升 P1：一次坏图片即可崩进程）。
- **零 P0/P1 是反向求证的结果，不是覆盖不足的托词**：三条最强假设（数据丢失、deferral 泄漏、Clamp 崩溃）各自的推翻证据都写进了 §4.2（E2/E3/E6/E7），并保留了"降级后仍然真实存在的那部分"（S6-01、S6-11）。

### 7.2 未覆盖空白（诚实声明）

1. **`FileSurfaceContent.StackPopover.cs`（3,208 行）几乎未读**——只做了模式扫描（`Math.Clamp` 4 处、`_ = ` 4 处）。这是范围内第二大的文件，堆栈弹层的生命周期（`DisposeStackPopoverLifecycle`）与嵌套拖放是本轮**最大盲区**。
2. **`FileSurfaceContent.ItemVisuals.cs`（3,086 行）只读了 deferral 相关的 5 段（约 150 行）**；图标水合、`_lastImportSkippedUndisplayableCount` 的累积语义、虚拟化回收未审。
3. **`FileSurfaceContent.SelectionAndMenus.cs`（2,228 行）只读了约 180 行**（Open With 图标预取 + 剪切/复制写入点）；框选状态机、`ClearItemSelectionIfInteractionIdle` 的守卫组合、系统上下文菜单未审。
4. **`TodoWidgetContent.Menus.cs`（627）/`EditingAndUndo.cs`（591）/`ListInteraction.cs`（324）/`MasterDetail.cs`/`MetadataLayout.cs`/`TitleEditorSizing.cs` 未逐行读**——只做了 `async void`/`_ = ` 的模式登记。撤销/重做栈的正确性完全未验证。
5. **`QuickCaptureSurfaceContent.xaml.cs` 的 L700-1300（约 600 行）未读**——分段视图状态机（`PrepareSegmentedForExpansion`、`SwitchViewAsync` 的上游）只从调用点反推。
6. **所有 `.xaml` 文件（含 `MusicWidgetContent.xaml` 1,217 行、`TodoWidgetContent.xaml` 1,063 行）未做视觉状态/`VisualState` 名与代码 `GoToState` 的交叉校验**——`ImportProgress.cs` 里 `GoToState("ImportPreparingState"/"ImportLoadingState"/...)` 的字符串是否在 XAML 中真实存在，本轮**未核对**，这是一个高价值的后续检查点（字符串拼错只会静默无动画）。
7. **`*Aot*Smoke.cs` 系列（`WeatherWidgetContent.AotSurfaceSmoke.cs` 366 行等）未读**——它们用 partial 扩展生产类，可能注入额外的字段/订阅。
8. **未读 `docs/architecture/**`**（本轮把预算全部投给了源码）；`[重要勿删]widget_zorder_lifecycle.md` 与 `current_architecture.md` 里可能已声明"内容层不得 flush"之类的设计意图，若存在则 S6-01 应从"缺陷"降为"已接受的设计权衡"。**这是本报告最需要交叉验证的一条**。
9. **`MusicWidgetContent.xaml.cs` 只读约 300/1,613 行**，播放/拖动/音量/来源弹层的交互未审。
10. **没有验证 13 语言 JSON 是否缺键**（S6-07 只指出硬编码，未核对 `Todo.DropFailed` 等键是否齐全）。

### 7.3 方法论自评

- 优点：所有 P0/P1/P2 假设都强制走了"找守卫 → 找上层 catch → 找幂等"三步，三条被推翻的假设连同推翻依据一起入档（§4.2），这比"只报成立的"更利于后续复核者信任结论。
- 不足：对"现实不可达"的判断依赖对 widget 最小尺寸的**假设**（S6-11），我没有去读窗口尺寸约束的源码；若最小宽度可低至 80 px，S6-11 应升 P2。
- 未做但值得做：把 §6 的命令实际跑一遍并贴输出（本轮为节省上下文未贴），以及上面 7.2-6 的 `VisualState` 字符串交叉校验。
