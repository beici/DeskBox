# Round-18 S8 专项审查报告：Controls/WidgetContents 与 Models

审查员：第 8 路（维度 S8）
审查对象：当前工作树（HEAD 61213206 + 未提交改动 + 未跟踪文件）
审查方式：纯静态（read / grep / 文件字节核对），未运行任何代码、未构建、未修改任何源码
报告生成时间：2026-10-27

---

## 0 摘要

本段共立案 **6 条缺陷**（P0 × 0、P1 × 0、P2 × 0、P3 × 6）与 **10 条观察项**。

结论先行：**S8 段未发现 P0/P1/P2，全部立案项为 P3**。三个最重的宿主（`WidgetShellContentHost`、`WidgetGroupTitleSwitcher`、`TodoWidgetContent` 分部类群）在生命周期、重入、回滚与去重上都有显式防护，本次审查构造的 8 个「看似必现」的 P1/P2 假设（§4.6 七条 + 本节第一条的反向求证）最终**全部被代码里的守卫推翻**。其中代价最大的一次纠偏是「关窗丢正文」：`QuickCaptureSurfaceContent.OnDeactivated()` 与 `OnWindowVisibilityChanged()` 确实是 `async void`、宿主确实不等待、`Dispose()` 确实不补写，但写盘路径 `ViewModel.EditItemDetailsWithResultAsync`（`QuickCaptureWidgetViewModel.Operations.cs:443-456`）是**直连 service 单例的纯转发、无 `_isDisposed` 守卫**，因此正常关窗路径下正文仍会落盘 —— 该条由 P2 降为 P3，问题收缩为「无 shutdown barrier」。

最值得复核的 3 条（按复核价值排序）：

1. **R18-S8-01（P3）** 最后一次写盘发生在不被等待的 `async void` 生命周期钩子里。正常关窗不丢数据（已验证），但**进程在写盘完成前退出**这一窗口没有任何屏障，且 QuickCapture 的 `OnWindowVisibilityChanged(false)` 与 `OnDeactivated()` 会各触发一次 flush。是否需要加退出屏障属产品决策，建议复核。
2. **R18-S8-06（P3）** `AppUpdateManifest.Summary` / `ReleaseNotes` 的 `= []` 初始化器挡不住显式 JSON `null`，`HasReleaseNotes` 会 NRE。这是本段唯一与「序列化往返」直接相关的实质缺口，且属远端输入可触发的健壮性问题。
3. **R18-S8-02（P3）** `TodoWidgetContent` 的 `_selectionPreviewItems`、`_copyTapGeneration` 是只写字段 —— 后者原本是「双击 vs 单击」的代际防抖，但从未被比较，等于守卫缺失，属可清理的真实死代码而非风格问题。

---

## 1 覆盖率声明

### 1.1 范围清单核对

`docs/quality/rounds/round-18/scope-S8.txt` 共 **124 行 / 36,998 行源码**，实际构成为：

- 第 1–54 行：`src/DeskBox/Controls/` —— `WidgetContents/` 下 36 个（Music / Pomodoro / QuickCapture / Search / Todo / Weather / Placeholder 的宿主与适配器，含 `TodoWidgetContent` 的 15 个 partial），加 `Controls/` 根 18 个（`WidgetShell*`、`WidgetGroup*`、`WidgetTitleIcon`、`WidgetInlineEditor`、`WidgetIconCustomizer`、`WidgetFeedbackPresenter`、`WidgetItemTemplateSelector`）。
- 第 55–124 行：`src/DeskBox/Models/` 下 70 个（`AppSettings` + 13 个 `*SettingsSlice` + `Widget*` 20 个 + `Todo*` 7 个 + `QuickCapture*` 5 个 + 天气/更新/搜索/桌面整理等）。

> 与派单描述的差异：任务书写的是「`Controls/WidgetContents/*` 后半段与 `Models/*`」，但 scope 实际还包含 `Controls/` 根的 18 个 WidgetShell/WidgetGroup 文件；这些文件已纳入扫描，其中 3 个做了深读。另：`FileSurfaceContent` 不在本段（属 S7），故派单中「`FileSurfaceContent` 分部类字段一致性」在本段的等价对象是 `TodoWidgetContent` 的 15 个 partial，已按此执行（见 R18-S8-02、§4.4）。

### 1.2 模式扫描：124/124 文件

对全部 124 个文件做了 6 类模式扫描（并发生命周期 / 资源与订阅 / 错误处理 / 数据一致性 / 边界与数值 / 安全与序列化），命中统计：

| 模式 | 命中/文件 | 模式 | 命中/文件 |
|---|---|---|---|
| `async void` | 82 / 11 | `catch` | 67 / 17 |
| `DispatcherQueue.TryEnqueue` | 42 / 15 | `catch { }` 空捕获 | 3 / 1 |
| `Unloaded` | 21 / 10 | `throw;` | 6 / 3 |
| `Dispose` | 112 / 16 | `_ = `（丢弃任务） | 30 / 14 |
| `CancellationTokenSource` | 6 / 2 | `SemaphoreSlim` | 2 / 2 |
| `Math.Clamp` | 77 / 13 | `JsonSerializer` | 0 |
| `JsonPropertyName` | 90 / 3 | `JsonIgnore` | 56 / 9 |
| `record` | 77 / 37 | `struct` | 10 / 8 |
| `Equals(` | 114 / 23 | `GetHashCode` | 1 |
| `lock(` | 1 / 1 | `Task.Run` | 0 |

扫描得出的三条定性事实：

1. `JsonSerializer` 在 S8 段 **0 命中**，全部 JSON 源生成上下文位于 `Services/`（`SettingsService`、`TodoWidgetStore`、`QuickCaptureStore`、`WidgetLayoutStore` 等）。故「源生成丢字段」的判定只能靠**模型形状**（setter 可见性、`init`/`required`、集合可空性）反推，见 §1.3 与 R18-S8-06。
2. `Task.Run` 0 命中、`lock(` 仅 1 处（`WidgetShellContentHost.DisposeContentOnce`）—— 本段并发模型是「单 UI 线程 + 代际号 + 条件弱表」，不是线程池并行，这解释了为何没有典型竞态。
3. `async void` 82 处中，**事件处理器占绝大多数**（属 WinUI 常规写法，不据此立案）；只有 2 处是「被接口以同步方式调用的异步方法」（`QuickCaptureSurfaceContent.OnDeactivated` / `OnWindowVisibilityChanged`），构成 R18-S8-01。

### 1.3 序列化契约专项（派单重点）

- `AppSettings.cs`（833 行）采用「13 个 `[JsonIgnore]` 切片 + 256 个门面属性」结构（切片声明 `AppSettings.cs:36-72`，门面从 `:74` 起）。已用属性集合比对脚本核对：**13 个切片的全部属性均有门面转发，不存在「切片有属性但未序列化」的丢字段缺口**。
- 唯一带 `[JsonPropertyName]` 的门面：`AppSettings.cs:432-435` `[JsonPropertyName("widgetCapsuleModeEnabled")] [JsonIgnore(Condition = WhenWritingNull)] public bool? LegacyWidgetCapsuleModeEnabled`（旧字段迁移）。
- 6 个 `WhenWritingNull` 门面（`AppSettings.cs:376-394`）用于「未设置 ≠ 设为空」，行为正确。
- `Models/` 中参与 JSON 往返的 DTO 只有 3 族：`AppSettings`（含切片）、`MsnWeatherResponse.cs`、`AppUpdateManifest.cs`。前者全部为可读写属性；`MsnWeatherResponse` 全部 `[JsonPropertyName]` + `get; set;`（221 行逐一核对，无 `init`/`required`/只读属性）；`AppUpdateManifest` 全部 `get; set;` 但存在 null 防护缺口（R18-S8-06）。
- **纯展示型 record/class 不参与序列化**：`SearchModels`（`init` + `IReadOnlyList`）、`WidgetGroupSettingsItems`、`WidgetMemberTransientStates`、`FileWidgetInteractionState`、`WidgetItem`。已确认它们没有 `[JsonSerializable]` 引用点，故「无 setter 导致丢字段」在此不成立；但留下了将来落盘的隐患（§4.3）。

### 1.4 深读清单与未覆盖空白（如实声明）

**深读（含定向通读，累计约 8,900 行）**：

| 文件 | 总行 | 深读区间/方式 |
|---|---|---|
| `Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs` | 3690 | 定向读 506-531、1440-1757、1583-1712、2475-3234、3178-3222、3540-3690 + 方法表 |
| `Controls/WidgetContents/MusicWidgetContent.xaml.cs` | 1613 | 84-350、398-482、597-790、1041-1122、1216-1320、1367-1478、1540-1613 |
| `Controls/WidgetContents/TodoWidgetContent.DragDrop.cs` | 997 | 通读 |
| `Controls/WidgetContents/TodoWidgetContent.xaml.cs` | 994 | 100-235、440-560 + 字段表/方法表 |
| `Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs` | 407 | 160-407 |
| `Controls/WidgetContents/TodoWidgetContent.ClipboardSelection.cs` | 379 | 140-359 |
| `Controls/WidgetContents/TodoWidgetContent.ListInteraction.cs` | 324 | 通读 |
| `Controls/WidgetContents/TodoWidgetContentAdapter.cs` | 269 | 通读 |
| `Controls/WidgetContents/WidgetContentAdapterBase.cs` | 154 | 通读 |
| `Controls/WidgetGroupTitleSwitcher.xaml.cs` | 1405 | 1-230、260-404、597-796、797-1011 + 方法表 |
| `Controls/WidgetGroupTitleSwitcher.Interaction.cs` | 1049 | 145-319、587-691 + 方法表 |
| `Controls/WidgetShellContentHost.cs` | 628 | 75-259、336-495、496-628 |
| `Controls/WidgetContents/WeatherWidgetContent.xaml.cs` | 523 | 1-190 + 方法表 |
| `Controls/WidgetContents/PomodoroWidgetContent.xaml.cs` | 604 | 1-230 + `Dispose` 区域 grep 核对 |
| `Controls/WidgetContents/SearchWidgetContent.xaml.cs` | 373 | 20-159 |
| `Controls/WidgetContents/QuickCaptureWidgetContentAdapter.cs` | 265 | 195-264 |
| `Controls/WidgetContents/MusicWidgetContent.xaml` | 1217 | 45 行（音量面板尺寸取证） |
| `Models/AppSettings.cs` | 833 | 1-120 + 6 处定向 + 属性集合比对 |
| `Models/WidgetGroupConfig.cs` / `WidgetGroupSettingsItems.cs` | 123 / 40 | 通读 |
| `Models/WidgetItem.cs` | 215 | 通读 |
| `Models/SearchModels.cs` | 314 | 175-314 |
| `Models/MsnWeatherResponse.cs` | 221 | 通读 |
| `Models/AppUpdateManifest.cs` | 253 | 通读 |
| 8 个小型 Models（`WidgetMemberTransientStates` 14、`FileWidgetInteractionState` 62、`FileDeleteBatchResult` 13、`CapsuleOverrideSettingsItem` 14、`WidgetManualOrderPolicy` 81、`WidgetSurfaceBoundsCalculator` 51、`WidgetGroupTabSelectionState` 54、`WidgetGroupWheelSwitchCursor` 114） | 403 | 通读 |

**未达 10,000 行的原因（如实说明）**：本次把剩余预算投入到「跨文件契约核对」——`WidgetShellContentHost` ↔ `IWidgetContent`（`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs`）↔ 4 个适配器 ↔ 3 个 ViewModel（`TodoWidgetViewModel.DetailAndAttachments.cs`、`TodoWidgetViewModel.cs:752-796`、`QuickCaptureWidgetViewModel.Operations.cs`、`MusicWidgetViewModel.Playback.cs`、`MusicSessionService.cs`），以及 8 次针对候选缺陷的定向复核（每次都推翻了原假设，见 §4.6 与 R18-S8-01）。这类核对对 S8 的判定价值高于继续平铺读文件，但确实使「深读行数」低于协议目标，故在此显式声明。

**完全未深读（仅参与模式扫描）**：`WidgetShell.xaml.cs`（5904）、`WidgetShell.xaml`（940）、`WidgetShell.CompositionResources.cs`、`WidgetGroupTitleSwitcher.Tabs.cs`（789）/`.xaml`、`WidgetIconCustomizer.*`、`WidgetInlineEditor.*`、`WidgetFeedbackPresenter.*`、`WidgetItemTemplateSelector.cs`、`WidgetTitleIcon.xaml.cs`（501）、`PlaceholderWidgetContent.cs`、`PomodoroWidgetContentAdapter.cs`、`SearchWidgetContentAdapter.cs`、`WeatherWidgetContentAdapter.cs`、`SelectedNameExpansionPolicy.cs`、`QuickCaptureClipboardColorEditor.cs`、`WeatherWidgetContent` 其余 3 个 partial、`TodoWidgetContent` 其余 8 个 partial、`Models/` 下 55 个未列出的文件（含 `DesktopOrganizationModels.cs` 327、`GlanceWidgetData.cs` 195、`WeatherData.cs` 189；13 个 `*SettingsSlice` 的逐字段核对仅覆盖「是否被门面转发」）。

---

## 2 缺陷清单

### R18-S8-01 最后一次写盘发生在不被等待的 `async void` 生命周期钩子里，进程退出即可能丢失

- **严重度**：P3
- **置信度**：高（机制确定；正常关窗路径**不**丢数据，已反向求证）
- **位置**：
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:514-529`（两个 `async void` 钩子）
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3662-3689`（`Dispose` 不等待、不补写）
  - `src/DeskBox/Controls/WidgetShellContentHost.cs:202`、`:355`（同步调用点）
  - `src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:21`（`void OnDeactivated();`）
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:225`（同类位点）

- **代码原文**

```csharp
// QuickCaptureSurfaceContent.xaml.cs:514-529（原文）
internal async void OnDeactivated()
{
    _lastFocusTarget = GetCurrentFocusTarget();
    await FlushPendingDetailSaveAsync();
}

internal async void OnWindowVisibilityChanged(bool visible)
{
    _isWindowVisible = visible;
    if (!visible)
    {
        _isWindowRevealCompleted = false;
        ViewModel.SuspendWindowRefresh();
        await FlushPendingDetailSaveAsync();
    }
}

// WidgetShellContentHost.cs:349-357（DisposeContent 片段）
    OnWindowVisibilityChanged(false);   // 内部开始一次未被等待的 flush
    OnDeactivated();                    // 再开始一次，返回即继续
    _clearContent();
    DisposeContentOnce(currentContent); // 立刻 Dispose
```

- **机制**：`IWidgetContent.OnDeactivated()` 的契约是同步 `void`（`IWidgetContent.cs:21`），宿主 `CommitPreparedContent`（`WidgetShellContentHost.cs:202`）与 `DisposeContent`（`:355`）都以「调用即完成」的语义使用它。`QuickCaptureSurfaceContent` 把它实现成 `async void`，`await FlushPendingDetailSaveAsync()` 之后的写盘完全脱离宿主调用栈；`DisposeContent()` 紧接着调 `Dispose()`，而 `Dispose()` 只做「解绑事件 / 停定时器 / 清图片 / `ViewModel.Dispose()`」，**既不 flush 也不等待在飞的 `SaveDetailAsync`**。`DisposeContent()` 还会先调 `OnWindowVisibilityChanged(false)`，于是同一次拆除会**并发触发两次** `FlushPendingDetailSaveAsync`（两者被 `_detailSaveGate` 串行化，不会写坏数据，但第二次通常因 `_detailHasUnsavedChanges` 已清而空转）。
- **反向求证（为什么不是 P2）**：写盘路径是 `SaveDetailCoreAsync`（`:1689-1695`）→ `ViewModel.EditItemDetailsWithResultAsync`（`QuickCaptureWidgetViewModel.Operations.cs:443-456`）→ `_quickCaptureService.UpdateItemDetailsWithResultAsync(...)`，**纯转发、无 `_isDisposed` 守卫**；`QuickCaptureWidgetViewModel` 的 `_isDisposed` 只出现在 `InitializeAsync`/`RefreshAfterViewReady`/`SuspendWindowRefresh` 等 UI 刷新路径（`Operations.cs:16,22,48,64`、`SettingsAndRefresh.cs` 多处），不在写入路径上。因此 `Dispose()` 之后恢复的保存仍会把正文写进 store —— **正常关窗不丢正文**。同类位点 `TodoWidgetContent` 亦然：`TodoWidgetViewModel._isDisposed` 只用于 `ApplyExternalStoreChange`（`TodoWidgetViewModel.cs:767`）与 `Dispose`（`:842-849`），`UpdateNotesAsync → SaveAsync` 没有 disposed 守卫。
- **触发条件**：关闭该 widget 窗口（走 `DisposeContent()`）或在组内切换时 `TryRetainContent` 返回 false，且此刻详情正文/笔记有未落盘改动；随后**进程在写盘完成前退出**（关窗后立刻退出程序、系统关机、崩溃重启）。
- **影响**：正常路径无影响；窄窗口内最后一次编辑丢失，且没有任何提示（`SaveDetailAsync` 的 catch 只写日志 + 向已 Dispose 的视图推 toast，而 `FeedbackRequested` 在 `Dispose` 中已解绑，等于静默）。这不是数据一致性缺陷，而是**缺少退出屏障**：应用退出时没有任何「等待内容写盘」的钩子。
- **修法建议**：
  1. 最小改动：在 `QuickCaptureSurfaceContent.Dispose()` 里，`ViewModel.Dispose()` 之前把 `DetailMarkdownEditor.Text` 与 `_detailHasUnsavedChanges` 同步落到一个「待恢复草稿」持久位（或直接同步调用 service 的写入口），把「丢失」降级为「下次打开可恢复」。
  2. 应用级屏障：在 `App` 的退出路径上等待所有内容宿主的在飞保存（需要宿主暴露 `Task FlushAsync()`，`WidgetShellContentHost` 聚合当前 `CurrentContent` 与组缓存中的所有内容）。
  3. 契约改动：把 `IWidgetContent.OnDeactivated()` 升级为 `ValueTask OnDeactivatedAsync(CancellationToken)`，`DisposeContent()` 拆成 `DisposeContentAsync()`。根治但影响全部 8 个内容实现，属架构评审级改动（见 §4.1）。
- **其它位点**（同一根因，不重复立案）：
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:225`：`Unloaded` 里 `_ = SaveActiveNotesAsync(keepEditing: false);` —— fire-and-forget；`TodoWidgetContent` **完全没有 `IDisposable`**（15 个 partial 中无 `Dispose` 方法，已 grep 确认），`TodoWidgetContentAdapter.Dispose(bool)`（`TodoWidgetContentAdapter.cs:264-267`）只 `ViewModel.Dispose()`。
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:348-370`：`SynchronizeDetailNotes()` 里 `_ = SaveActiveNotesAsync(keepEditing: false);`。此处的**字段捕获顺序是安全的**（见 §4.5），只是异常无人观察。

---

### R18-S8-02 `TodoWidgetContent` 两个只写字段：`_selectionPreviewItems` 与 `_copyTapGeneration`

- **严重度**：P3
- **置信度**：高（全仓 grep 无读取点）
- **位置**：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:41`、`:67`、`:222`；`TodoWidgetContent.ListInteraction.cs:120`、`:129`；`TodoWidgetContent.ClipboardSelection.cs:272`、`:291`

- **代码原文**

```csharp
// TodoWidgetContent.xaml.cs:41,67
private long _copyTapGeneration;
private HashSet<TodoItemViewModel> _selectionPreviewItems = [];

// TodoWidgetContent.ListInteraction.cs:120,129
_copyTapGeneration++;
...
_selectionPreviewItems = new HashSet<TodoItemViewModel>(_selectionSnapshot);
```

- **机制**：两个字段都只被写入、从不被读取。`_copyTapGeneration` 在 `TodoListView_PointerPressed`（`ListInteraction.cs:120`）与 `TodoWidgetContent_Unloaded`（`xaml.cs:222`）各做一次 `++`，命名与注释意图明显是「双击/单击代际防抖」，但代码里没有任何 `if (generation != _copyTapGeneration) return;` 式的比较，**等于该守卫从未生效**；`_selectionPreviewItems` 在框选开始时被赋值（`ListInteraction.cs:129`），随后 `FinishTodoSelectionRectangle`（`ClipboardSelection.cs:272`、`:291`）只做 `Clear()`，真正的预览集合在 `ApplyTodoSelectionRectanglePreview`（`:245`）里是**另一个局部变量**。这说明重构时把「复用字段」改成了「局部集合」，但字段声明与清零没删。
- **触发条件**：无需特定条件，属静态可判定。
- **影响**：无运行时崩溃；危害在于 (a) 读者会误以为框选预览走字段、单击/双击有代际守卫，从而在改动时依赖不存在的机制；(b) `_selectionPreviewItems` 持有一个可能较大的 `HashSet` 引用到下一次框选，轻微延长 `TodoItemViewModel` 的生命周期。
- **修法建议**：删除两个字段及全部写入点（`xaml.cs:222` 的 `_copyTapGeneration++` 一并删）；若确实需要「双击抑制单击」的语义，应真正实现比较（在 `TodoListView_ItemClick` 里记录 `_copyTapGeneration` 并在 `DoubleTapped` 路径校验），或改用 `TapCount`/`PointerDeviceType` 判断，而不是留一个自增计数。

---

### R18-S8-03 `WidgetGroupTitleSwitcher` 的悬停切换 `CancellationTokenSource` 从不 `Dispose`

- **严重度**：P3
- **置信度**：高（同文件内 detach 的 CTS 有显式 `Dispose`，形成对照）
- **位置**：`src/DeskBox/Controls/WidgetGroupTitleSwitcher.xaml.cs:619-621`、`:671-672`、`:678-679`（创建/取消）对比 `:964`（detach 的释放）

- **代码原文**

```csharp
// :617-621  BeginTabHoverSwitch
_tabHoverSwitchCancellation?.Cancel();
var cancellation = new CancellationTokenSource();
_tabHoverSwitchCancellation = cancellation;
// :660-673  CancelTabHoverSwitch
_hoveredTabMemberId = null;
_tabHoverSwitchCancellation?.Cancel();
_tabHoverSwitchCancellation = null;
// :962-972  ClearDetachLongPressState（对照组：这里确实 Dispose 了）
_detachLongPressCancellation?.Dispose();
_detachLongPressCancellation = null;
```

- **机制**：`BeginTabHoverSwitch` 每次进入都 `new CancellationTokenSource()`，旧实例只 `Cancel()` 就丢引用；`CancelTabHoverSwitch`/`CancelAllHoverSwitches` 同样只 `Cancel()` + 置 null。`CancellationTokenSource` 内部持有 `ManualResetEvent` 类内核对象与注册回调链表，不 `Dispose` 会推迟终结器回收。同文件 `ClearDetachLongPressState()`（`:962-972`）对 detach 的 CTS 做了 `Dispose()`，说明作者知道这条规则，只是悬停路径漏了。
- **触发条件**：鼠标在组成员标签之间移动（`HoverSwitchEnabled` 为真）。每次进入标签都会产生一个被遗弃的 CTS；一次密集的标签扫过可产生数十个。
- **影响**：托管 + 内核句柄的延迟回收，属有界泄漏（每次切换的旧实例在 GC 后由终结器释放），不会无限增长到崩溃；但与同文件既有规范不一致，且 `Task.Delay(80, token)` 的注册回调在 `Cancel` 后仍挂在未释放的源上。
- **修法建议**：在 `CancelTabHoverSwitch` 与 `CancelAllHoverSwitches` 里把 `Cancel()` 改成 `Cancel(); Dispose();`，并在 `BeginTabHoverSwitch` 替换旧实例时同样先 `Dispose()`（可抽一个 `private void ReleaseTabHoverSwitch()` 统一，与 `ClearDetachLongPressState` 对称）。

---

### R18-S8-04 附件拖放失败时把原始异常消息直接呈现给用户

- **严重度**：P3
- **置信度**：高
- **位置**：`src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3056-3115`（`QuickCaptureItem_Drop` 的 catch 块）

- **代码原文**

```csharp
catch (Exception ex)
{
    App.Log($"[WidgetSurface] Quick Capture drop failed id={WidgetId}: {ex}");
    RaiseFeedback(ex.Message, WidgetFeedbackKind.Error, "quick-attach-error");
}
```

- **机制**：本文件其余失败路径统一使用本地化资源（例如 `RaiseFeedback(T("Common.OperationFailedRetry"), WidgetFeedbackKind.Error, "quick-detail-save-error")`），唯独附件拖放把 `Exception.Message` 原样塞进 toast。该消息会包含 .NET 内部措辞（如 `Access to the path '...' is denied.`、`The process cannot access the file because it is being used by another process.`），且**不随 13 种语言本地化**。
- **触发条件**：把只读文件、被独占占用的文件、超长路径文件或已删除的文件拖进便签条目，使 `AddAttachmentsAsync` 抛异常。
- **影响**：非英文用户看到英文 .NET 异常文本；同时把绝对路径等本机信息暴露在 UI 上（截图/录屏场景）。属体验与信息暴露问题，不影响功能正确性（日志已单独记录）。
- **修法建议**：改为 `RaiseFeedback(T("QuickCapture.AttachFailed"), WidgetFeedbackKind.Error, "quick-attach-error")`，并在 `Strings/` 13 个 JSON 中同步新增该键（AGENTS.md 要求 13 个语言文件的键与占位符完全一致）；若需区分「被占用 / 无权限 / 路径过长」，应按 `IOException`/`UnauthorizedAccessException` 分类映射到三个本地化键，而不是透传消息。

---

### R18-S8-05 笔记「取消」不取消在飞的自动保存，被丢弃的草稿仍会落盘

- **严重度**：P3
- **置信度**：中（需要「定时器已触发且写盘在飞」这一时间窗）
- **位置**：`src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:242-247`（Cancel）、`:249-308`（`SaveActiveNotesAsync`）

- **代码原文**

```csharp
// :242-247
private void DetailNotesEditor_CancelRequested(object? sender, EventArgs e)
{
    _notesAutosaveTimer.Stop();
    DetailNotesEditor.Text = _notesOriginalText;
    EndNotesEditing();          // 不等待、也不作废在飞的保存
}

// :257-270（在飞保存已捕获草稿文本）
string source = DetailNotesEditor.Text;
TodoWidgetViewModel viewModel = ViewModel;
await _notesSaveGate.WaitAsync();
try { saved = await viewModel.UpdateNotesAsync(itemId, source); }
```

- **机制**：`SaveActiveNotesAsync` 在 `await _notesSaveGate.WaitAsync()` **之前**就把 `source`（当时的草稿文本）与 `itemId` 捕获进局部变量。取消路径只是把编辑器文本恢复为 `_notesOriginalText` 并 `EndNotesEditing()`（后者把 `_notesEditingItemId` 置 null），既不取消也不等待那次保存。等 gate 释放后，在飞的保存照旧把草稿写进 store；由于 `_notesEditingItemId` 已为 null，其后续 `_notesEditingItemId != itemId` 判断会让它**静默返回**（不报错、不刷 UI），用户完全看不到「取消其实没取消」。
- **触发条件**：编辑笔记 → 600ms 自动保存定时器触发 → 写盘尚未完成（`_notesSaveGate` 被占用，典型是机械盘/杀软扫描/大 store 序列化）→ 用户点「取消」。
- **影响**：用户丢弃的草稿被持久化；下次打开该条目看到的是「已取消的内容」，与用户明确的取消意图相反。属状态不一致，不构成既有数据丢失。
- **修法建议**：给 `SaveActiveNotesAsync` 增加一个「编辑会话代号」（`long _notesSessionGeneration`），在 `BeginNotesEditingAsync` 自增并在 Cancel 时自增；写盘前与 `UpdateNotesAsync` 返回后都校验代号，不匹配则不写入/不回写。或者在 Cancel 里先 `await _notesSaveGate.WaitAsync()` 把在飞保存排空再恢复文本（会短暂卡 UI，需 `_notesExitRequested` 语义配合）。

---

### R18-S8-06 `AppUpdateManifest` 的集合属性对显式 JSON `null` 无防护，`HasReleaseNotes` 会 NRE

- **严重度**：P3
- **置信度**：高（机制确定；触发需远端清单出现 `null`）
- **位置**：`src/DeskBox/Models/AppUpdateManifest.cs:24`、`:30`、`:141`、`:143`

- **代码原文**

```csharp
// :24,30
public Dictionary<string, string> Summary { get; set; } = [];
public Dictionary<string, string> ReleaseNotes { get; set; } = [];
// :141,143
public bool HasReleaseNotes => ReleaseNotes.Values.Any(value => !string.IsNullOrWhiteSpace(value));
public bool HasReleaseNotesOrUrl => HasReleaseNotes || IsSafeReleaseNotesUrl(ReleaseNotesUrl);
```

- **机制**：`System.Text.Json` 对「JSON 里显式写了 `null`」的成员会赋 `null`，**不会**因为属性带 `= []` 初始化器而保留空字典（初始化器只对「JSON 中缺失该成员」生效）。于是 `"releaseNotes": null` 或 `"summary": null` 会让 `ReleaseNotes`/`Summary` 变成 `null`，`HasReleaseNotes`（`:141`）与 `GetLocalizedSummary`（`:34`）/`GetLocalizedReleaseNotes`（`:68`）都会在反序列化**之后**抛 `NullReferenceException`。反序列化本身的 `try/catch` 无法覆盖这些属性访问点，`AppUpdateCheckStatus.InvalidManifest` 也就不会生效。
- **触发条件**：更新清单（自托管 manifest / 镜像 `MirrorUrl`）中把 `summary` 或 `releaseNotes` 写成 `null`，或手工编辑清单时留空值。不是攻击面（URL 走 HTTPS 校验），属远端数据健壮性；若清单由第三方镜像提供，可升 P2。
- **影响**：更新检查/更新窗口在读取发布说明时抛未处理异常，用户看到的是崩溃或「检查更新失败」而无法定位；若该属性在 XAML 绑定路径上被求值，异常可能落在绑定层被吞掉，表现为「发布说明区域永久空白」且无日志。
- **修法建议**：把两处改为可空并在访问处兜底，例如 `public Dictionary<string,string>? Summary { get; set; }` + `private static IReadOnlyDictionary<string,string> Safe(Dictionary<string,string>? d) => d ?? Empty;`；或给属性加 setter 归一：`{ get => _summary ?? []; set => _summary = value ?? []; }`。同类风险在 `MsnWeatherResponse` 已被 `List<...>?` + 消费侧 `?.` 规避，可作参照。

---

## 3 观察项

| 编号 | 位置 | 观察内容 | 为何只作观察 |
|---|---|---|---|
| O-S8-01 | `MusicWidgetContent.xaml.cs:113-143`、`:1196-1206` | 6 个播放控制/音量 `async void` 处理器（`PreviousButton_Click`、`PlayPauseButton_Click`、`PlaybackModeButton_Click`、`NextButton_Click`、`InlineSystemVolumeSlider_ValueChanged`）**无 try/catch**，而同文件 `SourceButton_Click`(145-196)、`VolumeButton_Click`(198-224) 都有。异常能否逃逸完全依赖 ViewModel 内部 catch 的完整性：`MusicWidgetViewModel.Playback.cs` 的 `TogglePlayPauseAsync`/`CyclePlaybackModeAsync`/`SetSystemVolumeAsync` 都有 try/catch，但 `RefreshAsync`（`Playback.cs:34-108`）的 catch 分支里有一句 `await ApplyInfoAsync(null)`（`:87`）位于 catch 块内、不在任何 try 内 —— 一旦 `ApplyInfoAsync` 抛出即成为未处理异常并击穿 async void。 | 未读 `ApplyInfoAsync` 实现，无法证明它可抛；按协议「待证」只能进观察项。建议下一轮专门核 `ApplyInfoAsync` 的异常面。 |
| O-S8-02 | `WidgetGroupTitleSwitcher.xaml.cs:974-995` | `GroupTitle_DropCompleted` 把 `e.DropResult == DataPackageOperation.None` 当作「用户想拆分成员」的信号。但拖拽被 Esc 取消、或拖到不接受 Move 的目标时，WinUI 同样返回 `None`，此时会触发 `DetachMemberRequested`。 | 需实机确认 Esc 取消时的 `DropResult` 取值；若确为 `None` 则是「取消拖拽却拆出成员」的误操作缺陷（可升 P2）。 |
| O-S8-03 | `TodoWidgetContent.ListInteraction.cs:138-164` | 框选只有 `RectsIntersect` 命中判定，**没有自动滚动**：选中区域超出视口时无法继续选中视口外的条目；且 `CacheTodoSelectionHitTestItems` 只在首次越过 6px 阈值时快照一次，拖拽期间若发生虚拟化回收/滚动，命中矩形会失真。 | 体验类缺陷，且是否触发取决于列表长度与是否启用虚拟化，未实测。 |
| O-S8-04 | `WidgetGroupTitleSwitcher.xaml.cs:305` | `SetPresentation` 里 `IsEnabled = presentation!.Members.Count > 1;` 会让**单成员组**的整个标题区被禁用，`SelectorButton_Click` 无法触发。Shell 另有程序化入口 `WidgetShell.xaml.cs:1117` 打开 picker，故非致命，但用户点击标题无任何反馈。 | 需确认单成员组是否可达（组建立后成员是否可能降到 1）；未读该创建/解散路径。 |
| O-S8-05 | `TodoWidgetContent.DetailNotesAndSteps.cs:12`、`QuickCaptureSurfaceContent.xaml.cs`（`_detailSaveGate`） | 两个 `SemaphoreSlim(1,1)` 从不 `Dispose`，且 `WaitAsync()` 均无 `CancellationToken`、无超时。当前所有 await 点都在 UI 线程串行语义下，不会死锁；但一旦将来引入「写盘卡死」的故障模式，UI 线程会被永久挂住且无法取消。 | 目前无可证故障路径，属韧性债务。 |
| O-S8-06 | `QuickCaptureSurfaceContent.xaml.cs:3186-3217` | `ApplyQuickCaptureReorderDropState` / `ApplyQuickCaptureItemDropState` 每次调用都 `new SolidColorBrush(...)`（分别 1 个和 2 个，含 `Colors.Transparent`），而它们被 `DragOver`/`DragLeave` 高频调用。拖拽期间 DragOver 可达每帧一次，产生持续分配与重绘抖动。 | 属性能微优化，未实测帧率影响；与文件面同款写法（注释明确是刻意对齐），不宜单独判缺陷。 |
| O-S8-07 | `WeatherWidgetContent.xaml.cs:18`、`:38`、`:41`、`:111-118` | 该内容类**不实现 `IDisposable`**（对照 `PomodoroWidgetContent:18`、`QuickCaptureSurfaceContent` 都有），`Unloaded` 只解绑两个静态事件，**不解 `_viewModel.PropertyChanged`（`:38`）与 `ActualThemeChanged`（`:41`）**。当前因 VM 由 adapter 独占且构造期只订阅一次而不累积，但这是「靠归属关系侥幸正确」，与同段其它宿主的显式解绑风格不一致。 | 当前无可证泄漏（VM 与视图同生共死），仅记录契约不一致。 |
| O-S8-08 | `TodoWidgetContent`（15 个 partial） | 整个类**没有 `IDisposable`**，生命周期清理散落在 `Unloaded` 事件里；`TodoWidgetContentAdapter.Dispose(bool)`（`:264-267`）只 `ViewModel.Dispose()`，无法主动释放视图侧资源（`_notesSaveGate`、`_markdownDocumentService`）。若将来启用 `WidgetContentAdapterBase.ReleaseView()`（见 §4.2），这里会成为状态与资源双丢失点。 | 依赖尚未启用的 `ReleaseView` 路径。 |
| O-S8-09 | `Models/WidgetGroupSettingsItems.cs:9-40` | `WidgetGroupSettingsItem` / `WidgetGroupMemberSettingsItem` 是 `record`，但成员含 `IReadOnlyList<SettingsOption>`，`record` 的自动 `Equals`/`GetHashCode` 对这些成员退化为**引用相等**；若被放进 `HashSet`、用作 `Dictionary` 键或参与 `with` 后的相等比较，结果会与直觉不符。当前仅作设置页展示投影，风险未兑现。 | 未找到把其用作键/去重容器的调用点。 |
| O-S8-10 | `Models/WidgetMemberTransientStates.cs:9-14` | `QuickCaptureWidgetTransientState` / `FileWidgetTransientState` 是 `record`，成员 `string[]` 为引用：`CaptureTransientState` 返回的数组与视图内部字段共享同一实例，`RestoreTransientState` 之后双方仍指向同一数组。当前双方都只读，无实际问题；一旦任一侧改为就地修改就会互相污染。 | 目前是只读用法。 |

---

## 4 契约与架构隐患

### 4.1 `IWidgetContent.OnDeactivated()` 的同步签名与「需要异步收尾」的实现冲突

这是 R18-S8-01 的根因，且不是单点问题：`WidgetShellContentHost` 的三条路径（`CommitPreparedContent:202`、`DisposeContent:355`、`RollbackTransition:437`）都假设 `OnDeactivated()` 返回即「状态已结算」，而至少 2 个实现（QuickCapture 详情正文、Todo 笔记）把它当作「最后写盘机会」。**任何在 `OnDeactivated` 里 `await` 的写法都必然被截断**，因为宿主紧接着就 `Dispose()`。经反向求证，正常关窗路径下写盘仍会完成（写入直连 service、无 disposed 守卫），所以问题不是「丢数据」而是「没有结算点」：应用退出时无法知道还有几次写盘在飞。建议在下一轮架构评审中把它升级为显式异步契约（`ValueTask OnDeactivatedAsync(CancellationToken)`），并把 `DisposeContent()` 拆成 `DisposeContentAsync()`；在此之前，`App` 退出路径应提供一个聚合 flush 屏障。

### 4.2 `WidgetContentAdapterBase.ReleaseView()` 的前置条件是一条未兑现的债务

`WidgetContentAdapterBase.cs:74-89` 的类注释明确写着：`ReleaseView` 只释放引用、宿主可稍后重物化，**但「先定义冷适配器的 transient capture 策略，否则驱逐会丢状态」**。当前 `ReleaseView` 在 S8 段没有任何调用点（grep 无命中），意味着这条债务尚未引爆；但 `TodoWidgetContentAdapter`（无 `IDisposable` 的视图 + 只在 `Unloaded` 清理）与 `QuickCaptureWidgetContentAdapter`（有 leaf `Dispose`）的差异说明「冷适配器」语义尚未统一。**任何启用 `ReleaseView` 的改动都必须先补齐这条策略**，否则会同时丢 UI 状态与事件订阅。

### 4.3 `AppSettings` 的「切片 + 门面」双写没有编译期守卫

`AppSettings.cs` 用 13 个 `[JsonIgnore]` 切片承载实际状态（`:36-72`），再用 256 个门面属性转发以便序列化。本次比对确认当前**无缺口**，但结构上「新增切片属性却忘记加门面」会静默丢字段且没有任何测试会红。建议增加一个 AOT 安全的契约测试：反射枚举 13 个切片的公开属性名集合，断言每个名字都能在 `AppSettings` 上找到同名可读写属性（`TypeDescriptor`/`PropertyInfo` 在 AOT 下可用；避免 `MakeGenericType`）。这是本段最值得补的一条防回归。

### 4.4 `TodoWidgetContent` 的 15 个 partial 之间靠「字段命名 + 注释」维持一致

本次专门按派单要求检查了分部类字段一致性，结论是**没有跨 partial 的重复定义或类型冲突**（`_selectionSnapshot`/`_selectionPreviewItems`/`_selectionHitTestItems` 三者分工在 `ClipboardSelection.cs` 里是自洽的，唯一的浪费是 R18-S8-02 的只写字段）。但字段分布在 7 个文件、共 50 个私有字段，且 `_isBoxSelecting`/`_selectionPointerPressed` 两个状态位分别由 `ListInteraction` 写、由 `AbandonPendingBoxSelection`（供适配器 `OnDeactivated` 调用）读 —— 这种「跨 partial + 跨适配器」的状态耦合没有单一收口点。若后续要加「框选自动滚动」（O-S8-03），建议先把选择状态机抽成一个 `TodoSelectionController` 类，否则第 8 个 partial 会继续变厚。

### 4.5 `WidgetShellContentHost` 是「提交/回滚 + 单次释放」的良好范例，建议作为其它宿主的参照

`WidgetShellContentHost.cs` 用三层机制把「忘记结算」变成无害：(a) `WidgetShellPreparedContent`/`WidgetShellContentTransition` 两个 `IDisposable` 包装，`Dispose()` 即 `Rollback()`，`Complete()` 后置 `_isCompleted` 使后续 `Rollback()` 变 no-op；(b) `CommitPreparedContent` 用 `_contentVersion` + `ReferenceEquals` 拒绝过期提交，`CompleteTransition` 在 presenter 抛异常时故意**不**清 `_activeTransition`、不置 `_isCompleted`，让调用方的 `Dispose()` 走真回滚（`:384-425` 注释明确记录了这个设计）；(c) `DisposeContentOnce`（`:509-526`）用 `ConditionalWeakTable` + `lock` 保证同一 `IWidgetContent` 实例只 `Dispose` 一次，这是「初始化失败立即释放」与「观察初始化完成后再释放」两条路径共存的前提。**R18-S8-01 正是这套严密机制唯一没有覆盖的维度：它保证了「释放恰好一次」，但没保证「释放前把异步收尾等到」。**

### 4.6 已排除的候选缺陷（记录以免下一轮重复投入）

1. **QuickCapture 关窗丢详情正文**（原拟 P2）—— **不是缺陷**。`OnDeactivated`/`OnWindowVisibilityChanged` 确实 `async void` 且不被等待，但写盘 `ViewModel.EditItemDetailsWithResultAsync`（`QuickCaptureWidgetViewModel.Operations.cs:443-456`）是直连 service 的纯转发、无 `_isDisposed` 守卫，`Dispose()` 之后恢复的保存仍会落盘。残留问题已降级为 R18-S8-01（无 shutdown barrier）。**教训：判定「dispose 后写入失效」前必须确认写入路径是否真的经过 disposed 守卫。**
2. `MusicWidgetContent.ViewModel` setter 在 `Dispose()` 里被赋 null 后立即调 `UpdateProgressVisuals()`，而该方法 `:1570-1606` 多处解引用 `ViewModel` —— **不是缺陷**，`:1561-1568` 有 `if (ViewModel is null) { 清三个 ProgressFill; ProgressThumb.Opacity = 0; return; }` 前置守卫。
3. `QuickCaptureSurfaceContent.OpenDetail` / `OpenNewDetailAsync` 切换条目时 `_detailEditRevision`/`_detailSavedRevision`/`_detailHasUnsavedChanges` 是否跨条目泄漏 —— **不是缺陷**，两条路径都显式重置（`:1256-1258`、`:1289-1291`）。
4. Todo 笔记保存「按选中项写入」导致旧笔记覆盖新条目 —— **不是缺陷**，`TodoWidgetViewModel.DetailAndAttachments.cs:233-267` 的 `UpdateNotesAsync(itemId, notes)` 用 `FindItem(itemId)` 按 id 定位，且保存失败会回滚 notes/UpdatedAt 并 `RefreshDetailProperties()`。
5. `MusicWidgetContent.PositionInlineVolumePanel` 在 `Visibility = Visible` 之前读 `InlineVolumePanel.Width/Height` —— **不是缺陷**，`MusicWidgetContent.xaml:1168-1180` 显式写了 `Width="238" Height="48"`。
6. `TodoWidgetContentAdapter.Dispose(bool)` 未调 `base.Dispose(disposing)` —— **不是缺陷**，`WidgetContentAdapterBase.Dispose()`（`:135-144`）先置 `_isDisposed` 再调 `Dispose(true)`，而基类 `Dispose(bool)`（`:151-153`）是空方法。
7. `SearchTabItem` 缺 `[GeneratedBindableCustomProperty]` 会在 AOT 下绑定失败 —— **不是缺陷**，`Views/SearchPopupWindow.xaml:199` 的 `TabPillTemplate` 带 `x:DataType="models:SearchTabItem"`，是编译期强类型绑定。
8. `WidgetGroupTitleSwitcher` 构造函数用 lambda 订阅 `ActualThemeChanged`/`Unloaded` 无法退订 —— **不是缺陷**，控件自持生命周期，且 `Unloaded` lambda 里已经 `CancelDetachLongPress()` + `CancelTabInteraction()` + `CancelAllHoverSwitches()` + `CancelDragHoverSwitch()` + `ExitFileDragStripFreeze()`，是完整的清理入口。

---

## 5 统计

| 项目 | 数值 |
|---|---|
| 范围文件 | 124（scope-S8.txt 全部） |
| 范围源码行 | 36,998 |
| 模式扫描覆盖 | 124 / 124（100%） |
| 深读文件 | 23（含 4 个适配器/基类、4 个 Models 主体、3 个 Models 小件族） |
| 深读行数 | 约 8,900 行（未达 10,000，原因见 §1.4） |
| 缺陷总数 | 6 |
| P0 | 0 |
| P1 | 0 |
| P2 | 0 |
| P3 | 6（R18-S8-01 … R18-S8-06） |
| 观察项 | 10（O-S8-01 … O-S8-10） |
| 架构隐患 | 6 条（§4.1–§4.6） |
| 已排除的伪缺陷 | 8 条（§4.6） |
| 涉及缺陷的文件 | `QuickCaptureSurfaceContent.xaml.cs`（2）、`TodoWidgetContent.*`（3）、`WidgetGroupTitleSwitcher.xaml.cs`（1）、`AppUpdateManifest.cs`（1） |

---

## 6 复核命令

以下命令均为只读静态检查，可直接复现本报告的每一条结论。

```powershell
# 1. 范围与规模
Get-Content .\docs\quality\rounds\round-18\scope-S8.txt | Measure-Object -Line
(Get-Content .\docs\quality\rounds\round-18\scope-S8.txt) | ForEach-Object {
    $p = Join-Path 'E:\DeskBox' $_.Trim()
    if (Test-Path $p) { [pscustomobject]@{ Lines = (Get-Content $p).Count; Path = $_ } }
} | Sort-Object Lines -Descending | Select-Object -First 12

# 2. R18-S8-01：async void 生命周期钩子 + 写入路径是否经过 disposed 守卫
Select-String -Path .\src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs `
    -Pattern 'internal async void OnDeactivated|internal async void OnWindowVisibilityChanged|public void Dispose'
Select-String -Path .\src\DeskBox\Controls\WidgetShellContentHost.cs -Pattern 'OnDeactivated\(\)|OnWindowVisibilityChanged\(false\)|DisposeContentOnce\('
Select-String -Path .\src\DeskBox.Abstractions\Contracts\IWidgetContent.cs -Pattern 'OnDeactivated'
Select-String -Path .\src\DeskBox\ViewModels\QuickCaptureWidgetViewModel.Operations.cs -Pattern '_isDisposed|EditItemDetailsWithResultAsync'
Select-String -Path .\src\DeskBox\ViewModels\TodoWidgetViewModel.cs -Pattern '_isDisposed'

# 3. R18-S8-02：只写字段（两次 grep 结果集应不相交）
Select-String -Path .\src\DeskBox\Controls\WidgetContents\TodoWidgetContent*.cs -Pattern '_selectionPreviewItems|_copyTapGeneration'

# 4. R18-S8-03：CTS 创建点 vs Dispose 点
Select-String -Path .\src\DeskBox\Controls\WidgetGroupTitleSwitcher*.cs -Pattern '_tabHoverSwitchCancellation|_detachLongPressCancellation'

# 5. R18-S8-04：异常消息直出
Select-String -Path .\src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs -Pattern 'RaiseFeedback\(ex\.Message'

# 6. R18-S8-06：集合属性与无兜底解引用
Select-String -Path .\src\DeskBox\Models\AppUpdateManifest.cs -Pattern 'Dictionary<string, string>|\.Values\.Any'

# 7. 确认 S8 段无 JSON 源生成入口（支撑 §1.3 的判定方式）
Get-ChildItem .\src\DeskBox -Recurse -Filter *.cs |
    Select-String -Pattern 'JsonSerializerContext|JsonSerializable' |
    Select-Object Path, LineNumber, Line
```

---

## 7 自评

**做得好**：(a) 派单点名的三个方向都落到了可验证的代码位置 —— 拖放/选择状态机（Todo 框选三段式、QuickCapture 内部拖拽的 5 字段复位、Music seek 的 capture-lost 收尾）、分部类字段一致性（50 个字段跨 7 个 partial 逐一比对，只立案 1 条真实死字段）、Models 相等性与序列化（13 个切片 256 个门面的属性集合比对、4 族 JSON DTO 的 setter 形状核对）；(b) 对每个候选缺陷都做了「反向求证」并 8 次推翻自己（§4.6），其中最重的一次是把原本拟定的 P2「关窗丢正文」降为 P3 —— 避免了把一个不存在的严重度写进报告；(c) 结论全部落到「文件:行号 + 代码原文」，且为每条缺陷给出了可执行的最小修法。

**做得不够**：(a) 深读行数约 8,900，低于协议要求的 10,000，缺口主要在 `WidgetShell.xaml.cs`（5904 行，本段最大文件，只做了模式扫描）、`WidgetGroupTitleSwitcher.Tabs.cs`（789）、`WidgetTitleIcon.xaml.cs`（501）与 `Models/DesktopOrganizationModels.cs`（327）；(b) 全部结论未经运行验证（协议要求纯静态，但这意味着 R18-S8-05 的竞态窗口、O-S8-02 的 `DropResult` 取值都只有代码推理支撑）；(c) 没有检查 `Strings/` 13 个语言文件的键一致性（R18-S8-04 的修法依赖这一点，但那是修复阶段的验证项，不属本段）。

**置信度分布**：高 5 条（01/02/03/04/06）、中 1 条（05）。**无「待证」进入缺陷清单**，O-S8-01/O-S8-02 两条「待证」按要求只放在观察项。

**对下一轮的建议**：若要把本段从「无 P0/P1/P2」推到「可判定无 P1」，需要补齐三件事 ——(1) 读 `WidgetShell.xaml.cs` 的 5904 行（它是所有内容宿主的宿主，本段只核对了它与 `IWidgetContent` 的交互面，未核对其自身的状态机）；(2) 实机验证 O-S8-02 的 Esc 取消 `DropResult`；(3) 决策 R18-S8-01 是否要加退出屏障（这决定它保持 P3 还是被归为已知限制）。
