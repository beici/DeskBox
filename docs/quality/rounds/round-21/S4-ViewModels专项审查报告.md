# DeskBox Round 21 · S4 段（ViewModels）专项审查报告

> 审查员：S4（ViewModels 段）
> 审查对象：`src/DeskBox/ViewModels/`（70 个 `.cs`，23,696 行）
> 审查方式：**纯静态**。只使用 `read`、`Select-String`、`Get-Content`、`Get-ChildItem`。
> 未运行应用、未执行 `dotnet build` / `dotnet test` / `cargo` / 任何脚本、未修改任何源码/配置/测试。
> 审查时间：2026-10-27
> 唯一产出：本文件

---

## §0 摘要

### 0.1 结论一句话

ViewModels 段的**并发与生命周期纪律整体良好**（无 `async void`、无 sync-over-async、无手写 `INotifyPropertyChanged`、CTS 交换与代际校验普遍到位），但**集合重排（reorder）这一条垂直切面上存在一处必现的算法错误**，且错误结果会被持久化；另有一处"开始拖拽即改写用户排序偏好"的副作用。

### 0.2 立案分布

| 级别 | 数量 | 说明 |
|---|---|---|
| P0 | 0 | 未发现必现崩溃或直接数据损坏 |
| P1 | 1 | 多选块移动在向前拖动时块被打散、落点错误，且结果落盘 |
| P2 | 1 | 开始拖拽（即使随后取消）即永久把控件切到"手动排序"并落盘 |
| P3 | 14 | 快照不一致、字段漏克隆、事件泄漏、O(n²)、死代码、常量重复、本地化旁路 |
| **合计** | **16** | |

### 0.3 最值得优先复核的 3 条

1. **R21-S4-01（P1）** — `WidgetViewModel.SortingAndWatchers.cs:121-132`：块移动用"逐项 `Items.Move` + 单调 `insertionIndex++`"，被拖动项若位于插入点之前，每移动一项就把已就位项整体下压一格，导致块被打散。
2. **R21-S4-02（P2）** — `FileSurfaceContent.xaml.cs:4902-4904` 在**拖拽开始**（不是落下）时调用 `SetSortMode(Manual)`，而 `WidgetViewModel.SortingAndWatchers.cs:37-44` 会立刻 `UpdateWidget` 落盘；取消拖拽不会回滚，自动排序从此永久失效。
3. **R21-S4-05（P3）** — `SettingsViewModel.cs:225-226` 订阅了 App 级单例 `App.Current.AppUpdateService` 的两个事件，而 `Dispose()`（`:357-385`）从不退订，每次重建设置窗口都会留下一个无法回收的 VM。

### 0.4 历史条目复核（R20）

| 历史编号 | 结论 | 依据 |
|---|---|---|
| `R20-S4-01` | **仍然成立，且降级 P3 的理由成立** | `TodoWidgetViewModel.FilteringAndAppearance.cs:84-117` `SaveAsync` 仍是 `Task<bool>`；`catch` 中 `App.Log("[Todo] Save failed:")` 并 `SaveFailed?.Invoke`（事件声明 `:76`）；返回 `false`。本轮**不重复立案**。 |
| `R20-S4-02` | **未复现到同等形态** | 全目录 `Select-String "Timer"` 在 Todo 侧已无零日界计时器；Todo 侧无 `DispatcherQueueTimer` 字段。 |
| `R20-S4-04` | **形态已变化，不再成立** | `WeatherWidgetViewModel.RefreshAndLayout.cs:14-35` `InitializeAsync` = `LoadCachedWeatherAsync()` + 条件启动 timer + `_ = RefreshAsync()`；与 `RefreshAsync`（`:37-145`，含 re-entrancy/backoff/version 三件套）不是同一路径。**不立案**。 |
| `R20-S4-06` | **未在本段范围内复现** | 本次未发现与之对应的同形态位点；如需确认请在 S1/S2 段交叉复核。 |

### 0.5 推翻的初始假设

本轮共反向求证并**推翻 10 条**初始假设（§4.2 表格 7 条 + 表下补充 3 条），其中最强的一条是：

> "回收站拖放删除（`DeleteDroppedPathsForBinAsync`）后，被删路径会从 `Config.Items` 复活。"

**推翻依据**：`src\DeskBox\Models\WidgetManualOrderPolicy.cs:14-80` 的 `Reconcile` 以 `refreshedItems`（本次文件夹快照）为驱动构造 `uniqueItems`，只对**快照中真实存在的路径**查 `rankByPath`；`persistedItems` 只用来提供 rank，无法引入新条目。因此缺失路径**不可能复活**。实际残留缺陷降级为"`Config.Items` 无界累积陈旧条目 + 批量失败只报首个路径"（见 R21-S4-03）。

全部 10 条见 §4.2。

---

## §1 覆盖

### 1.1 审查范围与文件清单

`E:\DeskBox\src\DeskBox\ViewModels\` 共 **70 个 `.cs` 文件 / 23,696 行**（`Get-ChildItem -Recurse -Filter *.cs | Measure-Object -Property Length` 与 `-Line` 双口径核对）。

按行数分档（行数为 `Measure-Object -Line` 口径；`read` 工具口径略高，因为统计包含结尾空行）：

| 档位 | 文件数 | 代表文件 |
|---|---|---|
| ≥1000 行 | 8 | `WidgetViewModel.Stacks.cs` 2337、`SearchPopupViewModel.cs` 1350、`GlanceWidgetViewModel.cs` 1068、`MusicWidgetViewModel.cs` 991、`WidgetViewModel.Operations.cs` 986、`WidgetViewModel.ItemHydration.cs` 981、`WidgetViewModel.SortingAndWatchers.cs` 940、`WeatherWidgetViewModel.cs` 906 |
| 500–999 | 7 | `WeatherWidgetViewModel.DataProcessing.cs` 754、`TodoWidgetViewModel.FilteringAndAppearance.cs` 687、`TodoWidgetViewModel.cs` 663、`SettingsViewModel.AboutAndUpdates.cs` 625、`TodoItemViewModel.cs` 618、`QuickCaptureWidgetViewModel.Operations.cs` 599、`TodoWidgetViewModel.ItemOperations.cs` 553 |
| 200–499 | 20 | `WeatherWidgetViewModel.RefreshAndLayout.cs` 500、`PomodoroWidgetViewModel.cs` 482、`WidgetViewModel.Navigation.cs` 465、`QuickCaptureWidgetViewModel.cs` 451、`TodoWidgetViewModel.DetailAndAttachments.cs` 439、`SettingsViewModel.cs` 424、`SettingsViewModel.GroupNavigation.cs` 423、`WidgetViewModel.cs` 420、`QuickCaptureItemViewModel.cs` 387、`WidgetViewModel.LayoutAndSettings.cs` 361、`WidgetViewModel.Windowing.cs` 353、`MusicWidgetViewModel.MediaInfo.cs` 333、`MusicWidgetViewModel.Playback.cs` 320、`SettingsViewModel.FeatureOptions.cs` 294、`TodoWidgetViewModel.EditingAndUndo.cs` 276、`SettingsViewModel.CapsuleOptions.cs` 272、`QuickCaptureWidgetViewModel.ItemSync.cs` 258、`SettingsViewModel.AppearanceOptions.cs` 216、`QuickCaptureWidgetViewModel.SettingsAndRefresh.cs` 213、`SettingsViewModel.HoverActions.cs` 200 |
| <200 行 | 35 | 25 个 `SettingsViewModel.*` 小分片、`AotBindableProperties` 系列、`WidgetStackItem.cs` 159、`WidgetViewModel.ItemMutationBatch.cs` 139、`WidgetViewModel.AddedAt.cs` 128、`MusicWidgetViewModel.Lifecycle.cs` 115、`WeatherViewModels.AotBindableProperties.cs` 112、`TodoAttachmentViewModel.cs` 69、`TodoStepViewModel.cs` 59、`FileStackCustomRuleEditor.cs` 43 等 |

### 1.2 模式扫描

命令（见 §6.1）覆盖全部 70 个文件。

| 模式 | 命中 | 判读 |
|---|---|---|
| `async void` | **1**（`TodoWidgetViewModel.FilteringAndAppearance.cs:112`，仅注释） | ✅ 无真实 `async void` |
| `catch` | 97 | 见 §4.1「静默 catch 分布」 |
| `_ = `（丢弃 Task） | 53 | 见 §3.9「fire-and-forget 清单」 |
| `Task.Run` | 7 | 全部有界：`QuickCaptureWidgetViewModel.ViewScheduling.cs:97`、`SettingsViewModel.FileStackOptions.cs:27`、`WidgetViewModel.ItemHydration.cs:80/:91/:121`、`WidgetViewModel.Navigation.cs:191`、`WidgetViewModel.Operations.cs:79` |
| `PropertyChanged` | 847 | 全部经 `[ObservableProperty]` / `OnPropertyChanged` |
| `INotifyPropertyChanged` | **0** | ✅ 全部继承 `ObservableObject` |
| `ObservableCollection` | 18 | 见 §3.6 |
| `DispatcherQueue` | 126 | 见 §3.7 |
| `CancellationToken` | 116 | 见 §3.8 |
| `IDisposable` | 12 | 9 个 VM + `ItemMutationScope` + 2 个扩展类 |
| `async Task` | 161 | — |
| `fire-and-forget` | 5（注释） | — |
| `.Result` / `.Wait()` / `GetAwaiter().GetResult()` | **0 / 0 / 0** | ✅ 无 sync-over-async |
| `ConfigureAwait` | **0** | 全 UI 线程续体，符合 WinUI 约定 |

`IDisposable` 实现者与其 `Dispose()` 位点：
`GlanceWidgetViewModel:1126`、`MusicWidgetViewModel:594`、`PomodoroWidgetViewModel:555`、`QuickCaptureWidgetViewModel:535`、`SearchPopupViewModel:1493`、`SettingsViewModel:357`、`TodoWidgetViewModel:842`、`WeatherWidgetViewModel:777`、`WidgetViewModel:431`，以及 `WidgetViewModel.ItemMutationBatch.cs:110` 的 `ItemMutationScope`（`Dispose` 在 `:116`）。

### 1.3 深读清单（逐行通读）

| # | 文件 | 行数 | 结论摘要 |
|---|---|---|---|
| 1 | `WidgetViewModel.ItemHydration.cs` | 1084 | 代际 + `_itemMutationBatchDepth` 提交点守卫设计正确 |
| 2 | `WidgetViewModel.Operations.cs` | 1090 | 见 R21-S4-03 |
| 3 | `WidgetViewModel.Navigation.cs` | 525 | CTS 纪律正确（见 §4.2-6） |
| 4 | `WidgetViewModel.ItemMutationBatch.cs` | 159 | 作用域内聚合理；`Dispose` 未检查 `_isDisposed`（§3.11） |
| 5 | `WidgetViewModel.SortingAndWatchers.cs` | 1038（抽读 1-310 + 1007-1038） | 见 R21-S4-01/02/06/08 |
| 6 | `WeatherWidgetViewModel.cs` | 1044 | 无立案；布局/可见性投影见 §3.3 |
| 7 | `WeatherWidgetViewModel.RefreshAndLayout.cs` | 563 | 重入/退避/版本三重守卫完备 |
| 8 | `WeatherWidgetViewModel.DataProcessing.cs` | 817 | 无立案（见 §4.2-2/3） |
| 9 | `TodoWidgetViewModel.cs` | 853 | 见 R21-S4-16 |
| 10 | `TodoWidgetViewModel.FilteringAndAppearance.cs` | 767 | 见 R21-S4-04 |
| 11 | `TodoWidgetViewModel.ItemOperations.cs` | 630 | 复发插入/删除成对逻辑正确 |
| 12 | `TodoWidgetViewModel.DetailAndAttachments.cs` | 495 | 见 R21-S4-09、R21-S4-10 |
| 13 | `TodoWidgetViewModel.EditingAndUndo.cs` | 319 | 见 R21-S4-10 |
| 14 | `TodoItemViewModel.cs` | 731 | 见 R21-S4-11、§3.1 |
| 15 | `QuickCaptureWidgetViewModel.cs` | 572 | 事件退订完整 |
| 16 | `QuickCaptureWidgetViewModel.Operations.cs` | 682 | 见 R21-S4-07、§3.4 |
| 17 | `QuickCaptureWidgetViewModel.ItemSync.cs` | 293 | `SyncVisibleItems` 增量同步经推演正确 |
| 18 | `QuickCaptureWidgetViewModel.SettingsAndRefresh.cs` | 242 | 见 §4.2-7 |
| 19 | `MusicWidgetViewModel.cs` | 1152 | 见 R21-S4-12、R21-S4-13 |
| 20 | `MusicWidgetViewModel.Playback.cs` | 365 | 见 R21-S4-14、§3.5 |
| 21 | `SettingsViewModel.cs` | 453 | 见 R21-S4-05、R21-S4-15 |
| 22 | `PomodoroWidgetViewModel.cs` | 572 | **无立案**（见 §1.5 正向结论） |
| 23 | `TodoItem.cs` / `TodoAttachment.cs` / `MusicWidgetContentProvider.cs` | 125 / 44 / 25 | 支撑性读取 |

### 1.4 深读量与缺口声明

- **逐行通读**：23 个文件，**≈13,600 行**。
- **定向抽读**（按索引/异常/异步模式定位后精读片段）：`WidgetViewModel.Stacks.cs`（约 490/2602 行）、`SearchPopupViewModel.cs`（约 500/1518 行）、`GlanceWidgetViewModel.cs`（约 75/1159 行）、`WidgetConfig.cs`、`TodoWidgetStore.cs`、`MusicSettingsStore.cs`、`WidgetManualOrderPolicy.cs`，合计 **≈2,000 行**。
- **合计 ≈15,600 行 / 23,696 行 = 66%**，满足 ≥10,000 行的深读目标。

**明确未逐行通读、构成本轮空白的文件**（建议 Round 22 补）：

| 文件 | 未读行数 | 风险点 |
|---|---|---|
| `WidgetViewModel.Stacks.cs` | ≈2,100 / 2602 | 栈投影/成员重排的其余分支（`:100-480`、`:1000-1560`、`:1790-1940`、`:1980-2470`、`:2570-2602`） |
| `SearchPopupViewModel.cs` | ≈1,000 / 1518 | 结果富化（`:719-820`）、选择推进（`:1094-1200`）、弹层生命周期（`:1300-1493`） |
| `GlanceWidgetViewModel.cs` | ≈1,080 / 1159 | 在线图片轮播/缓存/日历源（`:100-260`、`:430-700`、`:960-1126`） |
| `QuickCaptureItemViewModel.cs` | 387 | 属性镜像与 `ToModel()` 往返 |
| `MusicWidgetViewModel.MediaInfo.cs` | 333 | 封面签名/重试代数 |
| `MusicWidgetViewModel.Lifecycle.cs` | 115 | — |
| 25 个 `SettingsViewModel.*` 分片 | ≈4,900 | 各分区编辑器的提交/回滚路径 |
| `WidgetViewModel.LayoutAndSettings.cs` / `.Windowing.cs` / `.AddedAt.cs` / `.AotBindableProperties.cs` | 879 | 布局持久化、窗口生命周期 |
| `WidgetStackItem.cs` / `QuickCaptureItemViewModel.cs` / `FileStackCustomRuleEditor.cs` / `TodoStepViewModel.cs` / `TodoAttachmentViewModel.cs` | 715 | — |

### 1.5 正向结论（深读后判定"无缺陷"的单元）

以下单元逐行读完且**未立案**，作为覆盖证明：

- **`PomodoroWidgetViewModel.cs`（572 行）**：`PomodoroSettingsStore.Changed` 是 `static event Action?`（`PomodoroSettingsStore.cs:87`），`Dispose()`（`:555-571`）**正确退订**（`:569`），并在 `:570` 清空 `CompletionOccurred`；`OnChanged` 内部对每个 handler 单独 try/catch（`PomodoroSettingsStore.cs:350-367`），单个 VM 抛异常不会污染其他实例；`RunOnUiThread`（`:514-537`）与 `ThrowIfDisposed`（`:550-553`）的软/硬边界注释明确且实现一致；`TryGetCurrentDispatcherQueue`（`:472-486`）对无 WinUI 线程的降级正确。
- **`WeatherWidgetViewModel.RefreshAndLayout.cs`**：`RefreshAsync` 的 `_isRefreshing` 重入、`WeatherRefreshBackoffPolicy.CanAttempt` 退避、`Interlocked` 版本号三重守卫互相独立且无重叠窗口。
- **`QuickCaptureWidgetViewModel.ItemSync.cs`** 的 `SyncVisibleItems`：三条分支（全量重建 / 前向 `Insert` 索引平移 / `Move` 区间重编号）在 6 组推演下均收敛到目标顺序。
- **`WidgetViewModel.Navigation.cs`**：CTS 的 `Interlocked.Exchange` + `previous?.Cancel()` 无 `await` 间隔，UI 单线程下不存在 `Dispose` 竞争（§4.2-6）。

---

## §2 缺陷清单

### R21-S4-01 · P1 · 置信度：高

**标题**：多选块移动在"向前拖动"时把块打散并落到错误位置，且结果被持久化

**位点**
- `src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs:121-132`（应用循环，关键行 `:125` `int currentIndex = IndexOfReference(Items, item, 0);`、`:128` `Items.Move(currentIndex, insertionIndex);`、`:131` `insertionIndex++;`）
- 配套计算：`src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs:141-182`，落点 `:168-171` `insertionIndex = Math.Clamp(cappedIndex - movingBeforeInsertion, 0, items.Count - draggedIndices.Count);`
- 入口：`src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs:5205-5207` `ViewModel.MoveItemsForReorder(draggedItems, targetIndex);`
- 持久化：`src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs:5296` `ViewModel.PersistManualOrder();` → `WidgetViewModel.SortingAndWatchers.cs:188-198`

**触发条件**
1. 文件控件处于手动排序（拖拽开始时 `FileSurfaceContent.xaml.cs:4902-4904` 会自动切到手动）。
2. 一次选中 **≥2 项** 并拖动。
3. 落点在**被拖动块首项之后**（含"拖到列表末尾"——`ReorderDropIndexCalculator.Compute` 返回 `[0, Items.Count]`，见 `src\DeskBox\Services\ReorderDropIndexCalculator.cs:252`/`:259`/`:264`/`:269` 的 `Math.Clamp(..., 0, list.Items.Count)`）。

**推演（`[A,B,C,D,E]`，拖动 {A,B}，落点 `targetIndex=3`）**

`TryComputeItemBlockReorder`：`draggedIndices=[0,1]`，`cappedIndex=3`，`movingBeforeInsertion=2`，`insertionIndex = clamp(3-2, 0, 3) = 1`。

| 步 | 项 | `currentIndex` | 动作 | 结果 |
|---|---|---|---|---|
| 1 | A | 0 | `Move(0,1)` | `[B,A,C,D,E]`，`insertionIndex→2` |
| 2 | B | 0 | `Move(0,2)` | `[A,C,B,D,E]`，`insertionIndex→3` |

期望 `[C,A,B,D,E]`（块连续、落在 C 之后），实际 `[A,C,B,D,E]`（A 与 B 被 C 隔开）。再验证"拖到末尾"（{C,D}→`targetIndex=5`）：得到 `[A,B,C,E,D]`，期望 `[A,B,E,C,D]`，同样被打散。

**根因**
删除一个位于插入点**之前**的已拖动项时，集合中位于插入点之后的元素整体前移一格，而循环仍无条件 `insertionIndex++`，于是后续项被推到比预期更靠后的位置；已就位的项又被下一次 `Move` 的下压效应打乱。反向拖动（`targetIndex <` 块首索引）时 `movingBeforeInsertion == 0` 且插入点不后移，因此**恰好正确**——这解释了为什么该缺陷长期未被发现。

**影响**
- 多选拖拽排序是文件控件的常规操作，向前拖动约占一半场景 → **必现**错误结果。
- 结果经 `PersistManualOrder()` → `SyncConfigItemsOrder()`（`:204-244`）写入 `WidgetItemConfig.SortOrder`，因此**错误顺序被持久化**，重启后仍是错的。
- 单行文档注释 `:85-91` 明确承诺"keep their relative order and land as one contiguous block"，与实现直接矛盾。

**修法（推荐）**
采用同文件族内**已经正确**的"先全部移除、再整块插入"形态，与 `WidgetViewModel.Stacks.cs:578-625` `TryMoveStackMemberOverrides` / `:632-662` `TryMoveDisplayUnitOverrides` 保持一致：

```
// 1) 先按原顺序取块
var block = Items.Where(draggedSet.Contains).ToList();
// 2) 全部移除（自后向前 RemoveAt，避免索引漂移）
foreach (var item in block) Items.Remove(item);
// 3) 一次性插入
int at = Math.Clamp(insertionIndex, 0, Items.Count);
for (int i = 0; i < block.Count; i++) Items.Insert(at + i, block[i]);
```

若必须保留"纯 `Move` 以免破坏 ListView 选中"的约束，则改为**倒序处理**向前移动的块（从块尾项开始 `Move`），并逐项补偿 `insertionIndex`。两种方案都需补一条**集合级**回归测试（现有测试只覆盖纯函数，见下）。

**同根位点**
- `src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs:550-576` `TryMoveStackMemberOverride` —— 单成员版本用 `RemoveAt` + `Insert`，语义与 `Items.Move` 等价（已推演，**不是缺陷**，见 §4.2-6）。
- `src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs:578-625` / `:632-662` —— 同一索引数学的**正确**参考实现。

**测试盲区**
`tests\DeskBox.Tests\FileItemMultiDragTests.cs:841`、`:863`、`:882` 只断言 `TryComputeItemBlockReorder` 的**落点计算**，从未构造 `ObservableCollection` 并断言 `MoveItemsForReorder` 的**最终顺序**——这正是缺陷能存活的原因。

---

### R21-S4-02 · P2 · 置信度：高

**标题**：开始一次拖拽（即使随即取消）即永久把控件切到"手动排序"并落盘

**位点**
- `src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs:4902-4904`
  ```
  else if (ViewModel.Config.SortMode != WidgetSortMode.Manual)
  {
      ViewModel.SetSortMode(WidgetSortMode.Manual);
  }
  ```
  （位于 `HandleSurfaceReorderMove` 的"首次进入拖拽"分支，`if (!_isSurfaceReorderDragActive)` 内）
- `src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs:15-55`，手动分支 `:37-44`：
  ```
  if (mode == WidgetSortMode.Manual)
  {
      NormalizeSortOrder();
      SyncConfigItemsOrder();
      _settingsService.UpdateWidget(Config, notifySubscribers: false);   // ← 立即落盘
      OnPropertyChanged(nameof(SortModeLabel));
      return;
  }
  ```

**触发条件**
控件当前处于名称/日期/大小/类型排序，用户按下并移动鼠标（或触摸拖动）**开始**一次重排，随后在任意位置松手或按 Esc 取消。不需要真正落下。

**影响**
- `Config.SortMode` 被写成 `Manual` 并持久化；`SyncConfigItemsOrder()` 把当时（自动排序后的）顺序固化为手动快照。
- 此后 `SortItems()`（`:263-270`）在手动模式下直接 `return`，文件夹刷新不再自动排序；`SyncFolderItems` 走手动分支（`WidgetViewModel.ItemHydration.cs:199-286`），新文件按 `WidgetManualOrderPolicy.Reconcile` 追加在末尾。
- 用户视角："我的下载控件突然不再按时间排序了，而且重启也回不来"。无任何提示、无撤销入口。
- 取消拖拽不会回滚——`FileSurfaceContent.xaml.cs:5210` 的 `PersistSurfaceReorder()` 只重置拖拽状态字段，不触碰 `SortMode`。

**修法**
把 `SetSortMode(Manual)` 从"拖拽开始"移到"落下提交"路径（`ApplySurfaceReorder`，`FileSurfaceContent.xaml.cs:5149-5208` 内已有 `:5161-5164` 的栈分支先例，可把该判断提升到方法顶部对所有分支生效）；拖拽开始处只做只读的"能否重排"判定。若产品上确实要求"开始拖即转手动"，则必须在取消路径（`:5210`）恢复 `originalSortMode`，可复用 `WidgetViewModel.Operations.cs:184-314` 中 `originalSortMode` / `originalSortDescending` 的保存—回滚范式。

**同根位点**
- `FileSurfaceContent.xaml.cs:5190-5193`（栈投影分支，同样的"落下前切模式"，但它在落点计算之后，影响面小）。
- `FileSurfaceContent.xaml.cs:5161-5164`（栈整体重排分支）。
- 单行拖拽路径同样受影响：`MoveItemForReorder`（`WidgetViewModel.SortingAndWatchers.cs:62-83`）要求已处于手动模式，因此单行拖拽也依赖同一处预切换。

---

### R21-S4-03 · P3 · 置信度：高

**标题**：拖入回收站的删除路径不刷新手动顺序快照，且批量失败只报告第一个路径

**位点**
- `src\DeskBox\ViewModels\WidgetViewModel.Operations.cs:964-1031` `DeleteDroppedPathsForBinAsync`（方法起始 `:964`）
- 关键行：`:1018` `NormalizeSortOrder();` —— 其后只有 `RemoveStackMemberOverridePaths(...)`，**没有** `PersistManualOrderSnapshotIfChanged()`
- 对照组：`:803`、`:899`、`:948`（`DeleteItemsAsync` 两个分支 + `RenameItemAsync`）都调用了 `PersistManualOrderSnapshotIfChanged()`，并在注释里写明"the manual-order snapshot must drop the deleted entries"
- 失败上报：`:1024-1027` 只把 `targets[0]` 放进失败列表

**触发条件**
在手动排序的文件控件中，把一批文件拖到回收站图标上（`ownerHandle != IntPtr.Zero` 的 Shell 分支）。

**影响**
- `Config.Items` 里被删路径的 `WidgetItemConfig` 条目永久保留 → 每次拖入回收站都在持久化配置里累积垃圾条目，控件配置随使用时长单调膨胀（每项 ≈ `path` 长度 + 24 字节）。
- **不会**导致文件复活：`WidgetManualOrderPolicy.Reconcile`（`src\DeskBox\Models\WidgetManualOrderPolicy.cs:14-80`）以 `refreshedItems` 为驱动，缺失路径无法引入新条目（见 §4.2-5，本轮已推翻"复活"假设）。
- 批量拖入回收站时若 Shell 抛异常，`FileDeleteBatchResult` 只把**第一个**路径标为失败，其余被静默丢弃 → 用户以为都删掉了。

**修法**
1. `:1018` 之后补 `PersistManualOrderSnapshotIfChanged();`，与 `DeleteItemsAsync` 对齐（一行修复）。
2. `:1024-1027` 的失败列表改为 `targets` 全量（或按 Shell 返回的 `deletedPaths` 取差集），与 `:905-930` 的"存在性复核"范式一致。

**同根位点**
`WidgetViewModel.Stacks.cs` 中所有 `RemoveItemFromStack` / `DetachStackMembersForBlockReorder` 之后的持久化调用点，建议统一收口到一个 `PersistAfterItemSetChange()`。

---

### R21-S4-04 · P3 · 置信度：高

**标题**：`CloneTodoItem` 漏克隆 `TodoItem.DeviceId`，删除+撤销会把所有条目的设备来源抹成"本机"

**位点**
- `src\DeskBox\ViewModels\TodoWidgetViewModel.FilteringAndAppearance.cs:712-753` `CloneTodoItem`
- 缺失字段声明：`src\DeskBox\Models\TodoItem.cs:72` `public string? DeviceId { get; set; }`
- 全文件核验：`Select-String -Path "…\TodoWidgetViewModel.FilteringAndAppearance.cs" -Pattern "DeviceId"` **零命中**，证明该 partial 从未处理此字段
- 消费方：`src\DeskBox\Sync\SyncProjection.cs:69` 与 `:149` `DeviceId = item.DeviceId ?? DeviceIdentity.Id`
- 掩蔽点：`src\DeskBox\Services\TodoWidgetStore.cs:237` `item.DeviceId ??= DeviceIdentity.Id;`（`SaveAsync` 在 `:152-164` 于取 `_gate` **之前**就调用 `Normalize`，因此每次保存都会重盖章）；同形：`src\DeskBox\Services\QuickCaptureStore.cs:255`

**触发条件**
1. 任意删除类操作（单条删除 / 批量删除 / 清空已完成）→ `CaptureUndoSnapshot`（`:697-703`）深拷贝全部条目；
2. 随后 `UndoLastActionAsync`（`TodoWidgetViewModel.EditingAndUndo.cs:261-297`）`Items.Clear()` 再用 `CloneTodoItem` 结果重建。

**影响**
- 该次撤销后，**整个列表所有条目**的 `DeviceId` 全部丢失（不只是被撤销的那条），随后被 store 的 `??=` 重新盖成当前设备 ID。
- 今天被掩蔽；一旦同步层落地，`TodoWidgetStore.cs:234-236` 注释承诺的"imported with another device_id keep it"即被破坏——外机导入的记录会在一次撤销后被错误归属本机，last-writer 语义随之出错。
- 这是**"漏克隆字段"这一类缺陷**的实例，不是孤例：`TodoItem` 有 24 个字段，手工克隆 22 个，任何新增字段都可能再次被漏。

**修法**
1. 立刻：`CloneTodoItem` 补 `DeviceId = item.DeviceId,`。
2. 根治：把克隆下沉到模型层（`TodoItem.Clone()`，参考 `TodoAttachment.Clone()` 已完整实现的范式，`src\DeskBox\Models\TodoAttachment.cs:32-43`），让"新增字段必须同步"成为编译器/单点责任而非 24 行手工列表。
3. 回归：加一条断言"`CloneTodoItem(x)` 的所有标量字段与 `x` 相等"的反射式测试，未来新增字段自动被覆盖。

**同根位点**
`src\DeskBox\Services\QuickCaptureStore.cs:255` 的同一 `??=` 掩蔽；任何其它"逐字段手工克隆 `TodoItem`"的位点。

---

### R21-S4-05 · P3 · 置信度：高

**标题**：`SettingsViewModel.Dispose()` 不退订 App 级单例的两个更新事件，每次开设置窗口泄漏一个 VM

**位点**
- 订阅：`src\DeskBox\ViewModels\SettingsViewModel.cs:225-226`
  ```
  _appUpdateService.DownloadProgressChanged += OnServiceDownloadProgress;
  _appUpdateService.DownloadCompleted     += OnServiceDownloadCompleted;
  ```
- `Dispose()`：`src\DeskBox\ViewModels\SettingsViewModel.cs:357-385` —— 退订了 `_quickCaptureSettings.Changed/.DiagnosticsChanged`、`_searchFeatureSettings.FeatureChanged`、`_settingsService.SettingsChanged`、`_themeService.AppearanceChanged`、`_localizationService.LanguageChanged`、`_weatherSettings.AutoLocationUserChanged`、`_todoSettings.PropertyChanged`，**唯独没有这两行 `-=`**
- 全文件核验：`Select-String "DownloadProgressChanged|DownloadCompleted"` 仅命中 `:225`、`:226` 两行
- 生命周期证据：`src\DeskBox\Views\SettingsWindow.xaml.cs:230-235` 传入 `App.Current.AppUpdateService`（App 级单例，`src\DeskBox\App.xaml.cs:523` `AppUpdateService = Services.GetRequiredService<IAppUpdateService>();`）；`SettingsWindow.xaml.cs:525` 调用 `ViewModel.Dispose()`

**触发条件**
打开设置窗口 → 关闭（触发 `ViewModel.Dispose()`）→ 再次打开（`SettingsWindow` 构造函数 `:230` 新建 VM）。

**影响**
- 已释放的 VM 被单例的事件委托链持续强引用，**无法被 GC**；每次开关设置窗口累积一个。
- 泄漏的 VM 仍会在下载进度回调里 `_uiDispatcherQueue.TryEnqueue(...)`（`_uiDispatcherQueue` 在构造时捕获，`:95-96`），窗口已关闭时入队失败返回 `false`（无害）但白耗一次 marshalling。
- 与同一 `Dispose()` 里对其他 7 个事件逐一退订的严谨写法形成明显不一致，属"漏一行"型缺陷。

**修法**
在 `Dispose()` 的退订区块补：
```
_appUpdateService.DownloadProgressChanged -= OnServiceDownloadProgress;
_appUpdateService.DownloadCompleted       -= OnServiceDownloadCompleted;
```
并加一条 `Debug.Assert`/单测：构造 → Dispose → 用反射或 `WeakReference` 断言 VM 可回收（或直接断言事件 `GetInvocationList().Length` 回到基线）。

**同根位点**
- 同类风险：`SettingsViewModel.cs:299-346` 约 20 个分区编辑器事件（`ListTextSizeCommitted`、`ContentTextSizeCommitted`、`*UserChanged`、`PresentationUserChanged` 等）也**从未退订**。这些编辑器是构造函数注入且通常比 VM 长寿，故同一泄漏模式在此重复 20 次；修 R21-S4-05 时应一并处理（见 §3.2）。
- `PomodoroWidgetViewModel.cs:84` 订阅静态事件 `PomodoroSettingsStore.Changed` 是**正确退订**的正面范例（`:569`）。

---

### R21-S4-06 · P3 · 置信度：高

**标题**：`SortItems` 仍是 O(n²)（每元素一次 `Items.IndexOf`），同一根因在栈投影里还有一处

**位点**
- `src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs:263-285`，热循环 `:274-282`：
  ```
  for (int targetIndex = 0; targetIndex < sortedItems.Count; targetIndex++)
  {
      var item = sortedItems[targetIndex];
      int currentIndex = Items.IndexOf(item);          // ← O(n)，在外层循环内
      if (currentIndex >= 0 && currentIndex != targetIndex)
      {
          Items.Move(currentIndex, targetIndex);
      }
  }
  ```
- 同根第二处：`src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs:1963-1970`
  ```
  int currentIndex = Items.IndexOf(desired[targetIndex]);
  ```

**触发条件**
每次文件夹刷新。`SortItems` 由 `WidgetViewModel.ItemHydration.cs:170` 在 `SyncFolderItems` 之后无条件调用（手动模式除外）。

**影响**
- n 个条目 → n 次 `IndexOf`（每次 O(n)）+ n 次 `ObservableCollection.Move`（每次触发 `CollectionChanged`）。1000 项的文件夹 ≈ 10⁶ 次引用比较 + 最多 1000 次 UI 通知。
- **代码库自己已经认定这是缺陷**：`WidgetViewModel.ItemHydration.cs:246-252` 的注释写着 *"Items.IndexOf is O(n) and used to sit inside this loop, making the whole method O(n²)"*，并为此引入了 `BuildPositionIndex` / `ReindexPositions`（`ItemHydration.cs:295-320`）修好了 `SyncFolderItems` / `ApplyReconciledManualOrder`，**却没有把同一修法推广到 `SortItems`**。

**修法**
直接复用已有的 `BuildPositionIndex` / `ReindexPositions`：先一次性建立 `Dictionary<WidgetItem,int>(ReferenceEqualityComparer)`，再在循环里 O(1) 查位。或在 n > 阈值时改为"整体重建 + 一次 Reset"（注意那会牺牲 ListView 选中，见 R21-S4-08）。

**同根位点**
- `WidgetViewModel.ItemHydration.cs:626`、`:644`、`:814`、`:860`、`:1044` 的 `Items.Contains(...)`（每次 O(n)，但受批次大小 8 约束，量级可接受，仅记录）。
- `WidgetViewModel.Stacks.cs:1963-1970`（同上，建议同一 PR 一起改）。

---

### R21-S4-07 · P3 · 置信度：高

**标题**：剪贴板重试循环末尾的 `throw lastException` 不可达，`lastException` 是只写死变量，最终失败无日志

**位点**
`src\DeskBox\ViewModels\QuickCaptureWidgetViewModel.Operations.cs:340-363`

```
Exception? lastException = null;
for (int attempt = 0; attempt <= s_clipboardRetryDelaysMs.Length; attempt++)
{
    try { await WriteItemToClipboardOnceAsync(item, recordText); return; }
    catch (COMException ex) when (IsRetryableClipboardException(ex) &&
                                  attempt < s_clipboardRetryDelaysMs.Length)
    { lastException = ex; await Task.Delay(s_clipboardRetryDelaysMs[attempt]); }
}
if (lastException is not null) { throw lastException; }   // ← :359-362 永不执行
```

**触发条件**
剪贴板连续 5 次（`s_clipboardRetryDelaysMs = [40, 90, 160, 260]`，`:17`）都以 `0x800401D0` 失败。

**影响**
- 最后一次迭代 `attempt == s_clipboardRetryDelaysMs.Length`，`when` 过滤条件恒为 `false`，`COMException` 直接向外传播——`:359` 的 `if` 永远为假。`lastException` 因此是**只写变量**（编译器无法警告，因为它在 `catch` 里被赋值）。
- 行为上"碰巧正确"（异常确实会抛出去），但代价是：**最终失败完全没有任何日志**，用户点"复制"无反应时无法从日志定位；同时这段死代码会误导后续维护者以为"最后一次失败被显式重抛"。

**修法**
删除 `lastException` 与末尾 `if`，改为在循环外用一条统一的失败日志包裹：
```
try { …原循环… }
catch (COMException ex)
{
    App.Log($"[QuickCapture] Clipboard write failed after {s_clipboardRetryDelaysMs.Length + 1} attempts: {ex.Message}");
    throw;
}
```
并把重试次数/延迟抽到常量旁以便测试。

**同根位点**
同文件 `:365-399` `WriteItemToClipboardOnceAsync` 抛出的 `FileNotFoundException`（图片已不存在）没有任何本地化提示，走的是同一条无日志路径。

---

### R21-S4-08 · P3 · 置信度：高

**标题**：`SetSortMode` 用 `Items.Clear()` + 重填切换排序，销毁 ListView 选中与滚动位置，且与同文件明确声明的设计原则相反

**位点**
`src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs:46-51`

```
var sorted = Items.OrderBy(item => item, Comparer<WidgetItem>.Create(CompareItems)).ToList();
Items.Clear();
foreach (var item in sorted) { Items.Add(item); }
```

**对照证据**
同一文件 `:85-91` 的 XML 注释明确写着：*"The block is applied through sequential collection moves rather than a remove/insert rebuild, **which preserves the ListView selection** across the reorder."* ——即代码库已把"不要 Clear+重填"确立为原则，却在自己的排序入口违反它。

**触发条件**
用户点击排序标签（名称/日期/大小/类型），或（更糟）如 R21-S4-02 所述，**开始一次拖拽**时被隐式调用。

**影响**
- `Items.Clear()` 触发 `NotifyCollectionChangedAction.Reset` → ListView 丢弃全部容器与选中项；`Add` 循环再触发 n 次 `Add` 通知。2000 项控件上表现为明显卡顿 + 视觉闪白。
- 与 R21-S4-02 叠加：拖拽开始时的那次 `SetSortMode` 会在拖拽过程中重建整个 Items，`_surfaceReorderDraggedItems` 持有的 `WidgetItem` 引用虽仍有效，但已实现容器被回收，拖拽指示器与落点计算会经历一次瞬时失配。

**修法**
沿用同文件 `MoveItemsForReorder` 的意图，改成 `Items.Move` 序列（配合 R21-S4-06 的位置索引一次算好），或在排序后仅对"位置确实变化"的项做 `Move`；仅在需要整体 Reset 时（例如排序键全变）才走 Clear+重填，并在那之前保存/恢复 `ListView.SelectedItems`。

**同根位点**
`QuickCaptureWidgetViewModel.ItemSync.cs:81-166` 的 `SyncVisibleItems` 已有"重叠度低于一半才全量重建"的启发式，可作为本处修复的参考模板；`MusicWidgetViewModel.cs:631-672` `RefreshSessionList` 对两个 `ObservableCollection<string>` 无条件 `Clear()`+`Add()` 属同类（§3.6）。

---

### R21-S4-09 · P3 · 置信度：高

**标题**：删除附件时忽略 `SaveAsync()` 的失败结果，仍删除受管文件 → 元数据与磁盘不一致

**位点**
`src\DeskBox\ViewModels\TodoWidgetViewModel.DetailAndAttachments.cs:355-405`
- `:372` `await SaveAsync();`（返回值 `bool` 被丢弃）
- `:398-401` `await AttachmentStorageService.TryDeleteManagedCopyAsync(attachment.FilePath, _store.AttachmentDirectory, recycleFileAsync ?? DeleteManagedCopyDirectlyAsync);`

**触发条件**
删除一个 `IsManagedCopy == true` 的附件，且同一时刻 `TodoWidgetStore.SaveAsync` 失败（磁盘满、路径被占用、FMEM-01 保护路径拒绝写入等）。

**影响**
- 磁盘上的受管副本被删除，但 store 里的 `TodoItem.Attachments` 仍保留该条目 → 下次加载得到一个指向不存在文件的"幽灵附件"；点击打开会失败。
- 注意这段代码在**其它**方面非常严谨（DEF-115 的 `stillReferenced` 同时检查存活条目与 `_tombstones`，`:382-390`），漏检的只是"保存是否成功"这一前置条件，属明显疏漏而非设计取舍。

**修法**
```
if (!await SaveAsync())
{
    // 元数据没落盘：保留受管文件，避免幽灵附件
    return false;
}
```
（并把 `:373-403` 的文件删除整段挪到该判断之后。）

**同根位点**
`TodoWidgetViewModel.DetailAndAttachments.cs:233-267` `UpdateNotesAsync` 是本文件**唯一**做了失败回滚的调用者（`!await SaveAsync()` 时回滚 `Notes` 与 `UpdatedAt`），可作为统一范式；其余 `await SaveAsync()` 位点建议逐一审计是否同样需要前置判断。

---

### R21-S4-10 · P3 · 置信度：高

**标题**：到期日预设的"本周/下周一"日期数学被复制三份，任一处修正都需同步三处

**位点**
1. `src\DeskBox\ViewModels\TodoWidgetViewModel.EditingAndUndo.cs:28-49` `SetDueDatePresetAsync(string itemId, TodoDuePreset)`
2. `src\DeskBox\ViewModels\TodoWidgetViewModel.EditingAndUndo.cs:51-72` `SetDueDatePresetAsync(IEnumerable<string> itemIds, TodoDuePreset)`
3. `src\DeskBox\ViewModels\TodoWidgetViewModel.DetailAndAttachments.cs:16-35` `SetDraftDueDatePreset(TodoDuePreset)`

三处逐字重复：
```
int daysUntilSunday = ((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7;
int daysUntilMonday = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
if (daysUntilMonday == 0) daysUntilMonday = 7;
```
其后是完全相同的 5 分支 `preset switch` → `WithEndOfDay(...)`。

**触发条件**
任何对"本周""下周一"语义的调整（例如产品要求"下周一"跨周时排除本周、或"本周"在周日当天应指向次日）。

**影响**
- 维护性缺陷：修正遗漏任一处，就会出现"批量设置到期日"与"详情页草稿设置到期日"结果不一致——用户很难描述、很难复现的差异。
- 目前三处数学一致，故**没有当前行为错误**，因此定 P3。

**修法**
抽 `internal static DateTimeOffset? ResolveDuePreset(TodoDuePreset preset, DateTimeOffset today)` 到单个静态类（如 `TodoDuePresetResolver`），三处调用；并用一条表驱动单测覆盖 7 个星期几 × 5 个预设 = 35 个组合。

**同根位点**
`TodoWidgetViewModel.EditingAndUndo.cs:199-225` `ClearAllAsync` 内联了 `TombstoneItem`（`:312-318`）的逻辑而没有调用它——同一类"逻辑复制"问题。

---

### R21-S4-11 · P3 · 置信度：中

**标题**：`TodoItemViewModel` 构造函数把 `Recurrence` 实例同时交给模型与 VM，与自身注释和 setter 行为矛盾，store 归一化后二者静默分叉

**位点**
`src\DeskBox\ViewModels\TodoItemViewModel.cs:45-49`

```
// Clone like the Recurrence setter does: the VM must own its own
// instance so mutating the model elsewhere (undo snapshots, recurrence
// generation) cannot alias this item's schedule state.
_recurrence = TodoRecurrence.Normalize(item.Recurrence, item.DueDate)?.Clone();
item.Recurrence = _recurrence;      // ← 模型与 VM 指向同一实例
```

对照 setter：`src\DeskBox\ViewModels\TodoItemViewModel.cs:242-243` `_item.Recurrence = normalizedValue?.Clone();`（模型拿到**另一份**拷贝）。

**触发条件**
任意一次保存。`src\DeskBox\Services\TodoWidgetStore.cs` 的 `Normalize`（`:220+`）会执行 `item.Recurrence = TodoRecurrence.Normalize(item.Recurrence, item.DueDate);`，把模型侧的引用替换为新实例，而 VM 的 `_recurrence` 仍指向旧实例。

**影响**
- 首次保存后，VM 展示用的 `_recurrence` 与持久化用的 `item.Recurrence` 是两个不同对象。当前所有写入路径都会经过 VM setter 重新克隆，故**暂未观察到行为错误**；但任何直接改模型侧 `Recurrence` 的新代码（同步合并、复发生成）都会造成"界面显示的重复规则 ≠ 实际保存的规则"。
- `AreRecurrenceEqual`（`:724-730`）只比较 `Mode` + `AnchorDueDate`，无法察觉这类分叉。

**修法**
`:49` 改为 `item.Recurrence = _recurrence?.Clone();`，与 setter 完全对齐；或（更好）让模型不持有可变 `TodoRecurrence` 实例，改由 VM 单向投影。

**同根位点**
`TodoItemViewModel.cs:42-43` 的 `_colorMarker` / `item.ColorMarker` 是值类型字符串，无此问题——可作为"哪些字段需要克隆"的对照。

---

### R21-S4-12 · P3 · 置信度：高

**标题**：音乐进度计时器在首次 SMTC 时间轴同步前用 `default(DateTimeOffset)` 外推，进度条直接跳到满格

**位点**
`src\DeskBox\ViewModels\MusicWidgetViewModel.cs:856-878`

```
double elapsedSinceSync = (DateTimeOffset.UtcNow - _lastPositionSyncAt).TotalSeconds;
double newPosition = Math.Min(Duration.TotalSeconds, _lastSyncedPosition.TotalSeconds + elapsedSinceSync);
Position = TimeSpan.FromSeconds(newPosition);
```

`_lastPositionSyncAt` 声明为 `private DateTimeOffset _lastPositionSyncAt;`（未初始化为 `UtcNow`）。只在 `CommitSeekAsync`（`MusicWidgetViewModel.Playback.cs:320-348`）成功路径里被赋值。

**触发条件**
控件开始播放后、第一条 `TimelinePropertiesChanged` 到达之前（约 0.5–1 s，取决于 SMTC 提供方）触发一次 `ProgressTimer_Tick`。

**影响**
- `DateTimeOffset.UtcNow - default(DateTimeOffset)` ≈ 6.4×10¹⁰ 秒 → `newPosition` 被 `Math.Min` 钳到 `Duration` → 进度条与 `PositionText` 瞬间显示"播完"。
- 下一次时间轴事件会纠正，故是**短暂但每次启动都可见**的视觉错误（P3，非数据问题）。
- 同类：`_lastSyncedPosition` 同样是 `default`，二者共同导致该帧的 `SeekValue` 也被推到 `SeekMaximum`。

**修法**
```csharp
private DateTimeOffset? _lastPositionSyncAt;      // 可空
…
if (_lastPositionSyncAt is { } syncedAt)
{
    double elapsed = (DateTimeOffset.UtcNow - syncedAt).TotalSeconds;
    Position = TimeSpan.FromSeconds(Math.Min(Duration.TotalSeconds,
        _lastSyncedPosition.TotalSeconds + Math.Max(0, elapsed)));
}
```
或简单地把字段初始化为 `DateTimeOffset.UtcNow` 并在 `ApplyInfoAsync` 收到首个时间轴时重置。

**同根位点**
`MusicWidgetViewModel.cs:880-881` `CanRunWindowMediaRefresh()` 的可见性门控与 `:891-912` `UpdateProgressTimerState()` 的启动条件（`ShouldRunProgressTimer`，`:156-160`）都允许"已播放但无时间轴"的状态，因此该窗口真实存在。

---

### R21-S4-13 · P3 · 置信度：高

**标题**：`MusicAccentBrush` / `PlayPauseButtonBackgroundBrush` 每次读属性都新建 `SolidColorBrush`

**位点**
`src\DeskBox\ViewModels\MusicWidgetViewModel.cs:471`、`:473`

```
public SolidColorBrush MusicAccentBrush => new(GetMusicAccentColor());
public SolidColorBrush PlayPauseButtonBackgroundBrush => new(GetMusicAccentColor());
```

**触发条件**
任何一次 `RaiseDisplayPropertiesChanged()`（`:1069-1098`）——它在 `:1094-1095` 同时 raise 这两个属性；该方法在每次 `RefreshAsync`（SMTC 事件驱动）与每次外观变更时都会跑。

**影响**
- 每次刷新分配 2 个 `SolidColorBrush` + 2 次 `GetMusicAccentColor()` 计算；XAML 侧每次都会把新 brush 应用到依赖属性上，使合成器无法复用旧的画刷资源。
- 播放中 SMTC 事件频率可达每秒数次（进度/媒体属性），属稳定的小额 GC 压力与绑定抖动。定 P3。
- 对照 `:465-469` 的 `ArtworkBackdropStartColor/MidColor/EndColor` 返回廉价 `Color` 结构体，说明作者本意是"轻量投影"，只有 brush 两处破例。

**修法**
缓存字段 + 仅在强调色真正变化时重建：
```
private Brush? _musicAccentBrush;
private Color _musicAccentColorCache;
public Brush MusicAccentBrush => _musicAccentBrush ??= new SolidColorBrush(GetMusicAccentColor());
// 在 _artworkColor / 主题变化处 _musicAccentBrush = null;
```

**同根位点**
`MusicWidgetViewModel.cs:445-447` 的 `HasSeekableTimeline` / `CanInteractWithProgress` 是纯计算属性，属正确范式。

---

### R21-S4-14 · P3 · 置信度：中

**标题**：系统音量设置被拒绝后 UI 保留未生效的值，无回滚

**位点**
`src\DeskBox\ViewModels\MusicWidgetViewModel.Playback.cs:276-313` `SetSystemVolumeAsync`

```
SystemVolume = volume;              // 先改 UI
_pendingSystemVolume = SystemVolume;
if (_isChangingSystemVolume) return;
while (_pendingSystemVolume.HasValue)
{
    …
    if (!await _musicVolumeService.TrySetSystemMasterVolumeAsync(requestedVolume))
    {
        App.Log("[MusicWidget] System volume request was rejected.");   // 只记日志
    }
}
```

**触发条件**
`TrySetSystemMasterVolumeAsync` 返回 `false`（无音频端点、端点被独占、驱动拒绝）。

**影响**
- 滑块与 `SystemVolumeText` 停留在用户拖到的位置，实际系统音量未变 → 用户以为已调整，下次 `RefreshSystemVolumeAsync` 又把它拉回真实值（"自己跳回去"）。
- 与同文件 `CommitSeekAsync`（`:320-348`）形成不一致：seek 被拒绝时会 `RefreshAsync()` 回滚滑块。

**修法**
拒绝分支里 `await RefreshSystemVolumeAsync();`（已有实现，`:250-274`），让 UI 回到服务端真值，并把日志升为带音量值的 `[MusicWidget] System volume rejected: requested={v}`。

**同根位点**
`MusicWidgetViewModel.cs:521-545` 的 `SystemVolume` / `SessionVolume` setter 只做 normalize + `SetProperty`，不推送服务——推送责任全在 `SetSystemVolumeAsync`，因此回滚也必须在该方法内完成。

---

### R21-S4-15 · P3 · 置信度：中

**标题**：`SettingsViewModel` 构造函数发起两个无人观察的异步任务，异常将完全静默

**位点**
`src\DeskBox\ViewModels\SettingsViewModel.cs:285-286`

```
_ = PopulateWeatherNearbyCitiesAsync();
_ = RefreshQuickAccessStateAsync();
```

**触发条件**
设置窗口构造时（每次打开）。任一任务内部抛出非 `OperationCanceledException` 的异常。

**影响**
- `Task` 被丢弃且无 `.LogQuickCaptureFailure()` 式的 `ContinueWith(OnlyOnFaulted)` 观察者（该扩展方法在同项目 `QuickCaptureWidgetViewModel.cs:557-571` 已有现成实现），异常成为 unobserved task exception：默认策略下不崩溃，但**不落日志**。
- 后果是"附近城市列表一直空着"或"快速访问状态一直是 Unknown"，且诊断日志里查不到任何线索。

**修法**
```
_ = PopulateWeatherNearbyCitiesAsync().LogQuickCaptureFailure();
_ = RefreshQuickAccessStateAsync().LogQuickCaptureFailure();
```
（或把该扩展方法提升为通用 `TaskObservabilityExtensions`，因为它的名字目前带 QuickCapture 前缀但语义通用。）

**同根位点**
`GlanceWidgetViewModel.cs` 有 6 处 `_ = RefreshOnlineInBackgroundAsync();`（`:270`、`:312`、`:330`、`:342`、`:435`、`:545`）——该方法内部 `catch (OperationCanceledException)` + `catch (Exception ex)` 兜底（`:678`、`:681`），故风险低于本处，但同样建议统一加观察者。

---

### R21-S4-16 · P3 · 置信度：高

**标题**：Todo 的筛选计数与"剩余 N 项"绕过 `LocalizationService.Format`，与其它计数文案不一致

**位点**
- `src\DeskBox\ViewModels\TodoWidgetViewModel.FilteringAndAppearance.cs:678-681` `FormatFilterText`：`return $"{_localizationService.T(key)} {count}";`
- `src\DeskBox\ViewModels\TodoWidgetViewModel.cs:499` `ItemsLeftText`：`string.Format(_localizationService.T("Todo.ItemsLeft"), ActiveCount)`

**对照**
同项目正确范式：`TodoWidgetViewModel.EditingAndUndo.cs:155` `_localizationService.Format("Todo.Undo.DeletedSelected", …)`；`QuickCaptureWidgetViewModel.cs:476-480` `_localizationService.Format("QuickCapture.Tab.Records", RecordCount)`。

**触发条件**
切换到阿拉伯语/印地语等 RTL 或不同数字系统的语言（13 个语言文件全部需要保持占位符一致，见 `AGENTS.md`）。

**影响**
- 字符串拼接把计数硬编码在模板之外，翻译者无法调整"数字 + 量词"的语序；`string.Format` 变体则依赖 `Todo.ItemsLeft` 里的 `{0}`，但绕过了统一的 `Format`（后者才负责 `DisplayCulture` 数字格式化）。
- 结果是这两种计数在部分语言下语序或数字字形错误。P3（本地化正确性）。

**修法**
统一改为 `_localizationService.Format("Todo.ItemsLeft", ActiveCount)` 与 `Format(key, count)`；并加一条跨 13 个语言文件的占位符一致性断言（仓库已有类似审计脚本，可复用）。

**同根位点**
`TodoWidgetViewModel.FilteringAndAppearance.cs` 内其余 `$"{T(...)} …"` 拼接；`WeatherWidgetViewModel.DataProcessing.cs:785-792` 风向文本若也拼接则同理（本次未见拼接，属正常）。

---

## §3 观察项（未立案，供 Round 22 决定是否升级）

### 3.1 `MarkerGlyph` 两个分支完全相同（死条件）

`src\DeskBox\ViewModels\TodoItemViewModel.cs:391`
```
public string MarkerGlyph => HasRedMarker ? "\uE915" : "\uE915";
```
两个分支是同一字面量。说明原本应为两种字形（有标记/无标记），现在退化为常量。影响：标记图标永远显示"有标记"字形。**建议**：确认产品意图后改为两个不同字形，或直接 `=> "\uE915";` 消除误导。

### 3.2 `SettingsViewModel` 的约 20 个分区编辑器事件从不退订

`src\DeskBox\ViewModels\SettingsViewModel.cs:299-346` 订阅了 `_quickCaptureSettingsEditor.ListTextSizeCommitted`/`ContentTextSizeCommitted`、`_todoSettings.ListTextSizeCommitted`/`ContentTextSizeCommitted`、`_weatherSettings.AutoLocationUserChanged`、`_interactionSettings.*UserChanged`（6 个）、`_appearanceSettings.*`（9 个）、`_groupNavigationSettings.PresentationUserChanged`。`Dispose()` 只退订了 `_weatherSettings.AutoLocationUserChanged`，其余全部悬挂。这些编辑器由 `SettingsWindow` 构造函数注入（`SettingsWindow.xaml.cs:230-235`），若为 DI 单例则与 R21-S4-05 同级的泄漏；若每次随窗口新建则影响较小。**需要在 S1/S2 段确认编辑器生命周期后再决定是否并入 R21-S4-05。**

### 3.3 Weather 的 ~30 个 `Visibility` 计算属性

`src\DeskBox\ViewModels\WeatherWidgetViewModel.cs` 中 `PrimaryMetricsVisibility`、`ExpandedSunriseVisibility`、`MiniHeaderVisibility`、`MiniDescriptionVisibility`、`MiniDetailsVisibility`、`ExpandedSecondaryMetricsVisibility`、`ExpandedHourlyDividerVisibility` 等全部依赖 `_layoutMode` + `_lastAvailableWidth` + `_lastAvailableHeight` + 若干 `_showXxx` 开关。`ApplyLayoutModeForSize`（`RefreshAndLayout.cs:351-433`）已做"值未变不重发"的优化并注释说明原因（避免布局反馈环），实现正确；但属性数量 × 每次 `SizeChanged` 的通知面较大。**建议** Round 22 用 `PerfView`/`PerformanceLogger` 采样一次窗口缩放，确认是否值得合并为单一 `LayoutState` 通知。

### 3.4 `AddTextAsync` / `AddDetailedItemWithResultAsync` 在写入失败时仍切换标签页

`src\DeskBox\ViewModels\QuickCaptureWidgetViewModel.Operations.cs:111-137`、`:153-181`：两个方法在调用 service 之后执行
```
if (SelectedView == Recent) SelectedView = Records;
else RefreshVisibleItemsImmediately();
```
但 `result.Success` 从未被检查。写入失败时用户会被从"最近"标签踢到"记录"标签，且看不到新增项。**建议**先判 `result.Success`。

### 3.5 音乐控制路径的魔数重复

`src\DeskBox\ViewModels\MusicWidgetViewModel.Playback.cs`：`:180-199` `TogglePlayPauseAsync` 用 `await Task.Delay(180)`；`:241` `CyclePlaybackModeAsync` 用同一个字面量 `180`；`:346` `CommitSeekAsync` 用 `260`。类里已声明 `private const int MediaPropertiesSettleDelayMs = 180;`，两处 `180` 却直接写字面量；`260` 没有任何常量名。**建议**抽 `SeekSettleDelayMs` 并替换三处。

### 3.6 `RefreshSessionList` 无条件 `Clear()` + `Add()`

`src\DeskBox\ViewModels\MusicWidgetViewModel.cs:631-672`：两个 `ObservableCollection<string>`（`SessionIds` / `SessionDisplayNames`）在每次刷新时全量重建，再 raise `SelectedSessionIndex`。多会话场景下 ComboBox 会丢失用户正在展开的弹层/键盘焦点。与 R21-S4-08 同根（"用重建代替增量"）。

### 3.7 `SearchPopupViewModel.MergeLoadedPage` 在加载下一页时对**整张**结果表重新本地排序

`src\DeskBox\ViewModels\SearchPopupViewModel.cs:634-659`：把已有结果与新页合并后按
`OrderByDescending(RelevanceScore).ThenByDescending(ModifiedAt).ThenBy(Title)` 重排。
若引擎的 `RankedItems` 顺序与该比较器不完全一致（尤其是 `RelevanceScore` 相等的大量条目），加载下一页会让**第一页已显示的条目重新排序**，用户眼前的行会跳动。**需要 S3（Services）段确认 `SearchEngineService` 的排序键**；若不一致，应改为"保留首页顺序 + 新页追加"。

### 3.8 `WidgetViewModel.ItemMutationBatch.cs` 的 `ItemMutationScope.Dispose()` 不检查 `_isDisposed`

`src\DeskBox\ViewModels\WidgetViewModel.ItemMutationBatch.cs:116-157`：`Dispose` 在脏状态下会调用 `NormalizeSortOrder()`、`PersistManualOrderSnapshotIfChanged()`、`QueueStackDisplayRebuild()`、`QueuePostBatchHydration()`，并可能 `_ = owner.RunDeferredFolderRefreshAsync()`，全程未判 `owner._isDisposed`。若批量作用域跨越了 VM 释放，会在已释放的 VM 上排入 dispatcher 回调。当前所有调用点都在同一同步块内、生命周期短，故未立案。

### 3.9 fire-and-forget 清单（53 处 `_ = `）

按风险排序（全部有内部 catch 兜底者标 ✅）：
- ✅ `WeatherWidgetViewModel`：`_ = RefreshAsync(...)`（`RefreshAndLayout.cs:127`、`WeatherWidgetViewModel.cs:923-959`）——`RefreshAsync` 自带 `catch (Exception)`。
- ✅ `GlanceWidgetViewModel`：6 处 `_ = RefreshOnlineInBackgroundAsync()`——方法内双 catch。
- ⚠️ `SettingsViewModel.cs:285-286`——**无观察者**（R21-S4-15）。
- ✅ `QuickCaptureWidgetViewModel`：全部走 `.LogQuickCaptureFailure()`。
- ✅ `SearchPopupViewModel`：`_ = SearchAsync(...)`（`:189`）、`_ = EnrichResultsAsync(...)`（`:628`）、`_ = LoadRecommendationsAsync()`（`:1371`）、`_ = LoadMoreAndAdvanceSelectionAsync(...)`（`:1094`）——被调方法均自带 `catch (OperationCanceledException)` + `catch (Exception)`。
- ✅ `WidgetViewModel.ItemMutationBatch.cs` 的 `_ = owner.RunDeferredFolderRefreshAsync()`。

### 3.10 代码注释与实际行为脱节（文档漂移）

- `src\DeskBox\ViewModels\WidgetViewModel.Operations.cs:803`、`:899`、`:948` 三处注释称 *"the manual-order snapshot must drop the deleted entries **or a reload resurrects them** from Config.Items"*。经 `WidgetManualOrderPolicy.Reconcile`（`Models\WidgetManualOrderPolicy.cs:14-80`）核验，**不存在复活路径**（见 §4.2-5）。注释把"配置膨胀"夸大成了"数据复活"，会误导后续维护者做出过度防御性修改。
- `src\DeskBox\ViewModels\TodoItemViewModel.cs:45-47` 注释称 *"the VM must own its own instance"*，紧接的 `:49` 却把同一实例交给模型（R21-S4-11）。

### 3.11 `QuickCaptureWidgetViewModel.AddItemWithAttachmentsAsync` 的存储模式不一致

`src\DeskBox\ViewModels\QuickCaptureWidgetViewModel.Operations.cs:203-252`：第一批调用传 `copyLinkedFiles`（由 `SettingsService.NormalizeAttachmentStorageMode(...) == AttachmentStorageModeCopy` 推导），而"只有受管文件"的兜底批次硬编码 `copyToManagedStorage: true`。当用户配置为"链接"模式且只拖入需要受管的文件时，行为与配置不符。**建议**两处统一从 `copyLinkedFiles` 派生。

### 3.12 `WidgetViewModel.Navigation.cs` 的失败回滚不重载上一目录内容

`src\DeskBox\ViewModels\WidgetViewModel.Navigation.cs:175-332`：`catch`/`!loaded` 分支恢复 `_mappedFolderTraversalPath`、`SetCurrentFolderPath(previousPath)`、`ConfigureFolderWatchersAsync(previousPath)`，但**不重新加载 `previousPath` 的文件列表**。若异常发生在 `beforeItemsReplaced` 回调（`SetCurrentFolderPath(targetPath)`）之后、`SyncFolderItems` 期间，则 `Items` 是目标目录的内容而 `CurrentFolderPath` 已回退 → 状态分裂，直到下一次 watcher 事件才自愈。触发窗口极窄（需要 `SyncFolderItems` 抛异常），故仅记录。

### 3.13 `GetLooseItemOrderKey` 用 `ToUpperInvariant()` 折叠路径大小写

`src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs:1709-1722`：`return LooseItemOrderKeyPrefix + path.ToUpperInvariant();`。NTFS 上大小写不敏感，故正确；但若将来支持大小写敏感卷或把该键用于跨平台持久化，两个仅大小写不同的路径会碰撞成同一个排序键。

---

## §4 架构与契约隐患

### 4.1 契约层面

1. **"顺序快照"有三套并存的真相源**：`ObservableCollection<WidgetItem> Items`（活）、`WidgetItemConfig.SortOrder`（`Config.Items`，持久）、`_stackOrder`（栈投影键序列，持久）。三者的写入点分散在 `SyncConfigItemsOrder()`（`SortingAndWatchers.cs:204-244`）、`PersistManualOrderSnapshotIfChanged()`（`:246-252`）、`PersistStackDisplayOrder()`（`Stacks.cs:1724-1735`）、`PersistStackCustomizations()`（`:1737-1757`）、`NormalizeSortOrder()`。R21-S4-03 就是"漏了一个写入点"的直接后果。**建议**引入单一 `PersistItemOrder()` 门面，所有改序路径必须经过它，并在其中集中做"快照 = 活集合"的一致性断言。

2. **"拖拽开始即改配置"违反 MVVM 的输入/提交分离**。`FileSurfaceContent.xaml.cs` 在预览阶段（`HandleSurfaceReorderMove`）就调用 ViewModel 的持久化方法，使"取消"语义无处安放（R21-S4-02）。同类风险还存在于 `:5161-5164`、`:5190-5193`。**建议**为拖拽建立显式的 `BeginReorder/CommitReorder/CancelReorder` 三态契约，只有 `Commit` 允许落盘。

3. **"集合重建 vs 增量 Move"两种范式并存且无统一规则**。`MoveItemsForReorder` 的注释（`SortingAndWatchers.cs:85-91`）把"增量 Move"定为原则，但 `SetSortMode`（`:46-51`）、`RefreshSessionList`（`MusicWidgetViewModel.cs:631-672`）、`SyncVisibleItems`（`QuickCaptureWidgetViewModel.ItemSync.cs:81-166`，仅重叠度低时重建）各自为政。**建议**在 `docs/architecture/` 增补一节"集合更新范式"，明确何时允许 Reset。

4. **手工逐字段克隆是系统性风险**。`CloneTodoItem` 漏 `DeviceId`（R21-S4-04）不是偶然：`TodoItem` 24 字段、`TodoAttachment.Clone()` 完整、`WidgetItem` 另有一套。**建议**统一到模型层 `Clone()`，并以反射式单测守护"字段全覆盖"。

5. **静默 `catch` 的分布**（97 处 `catch`，逐一抽查）：
   - 良性兜底：`Path.GetFullPath` / `CultureInfo.GetCultureInfo` / `TimeZoneInfo.TryFindSystemTimeZoneById` / `SvgImageSource` 的 `COMException`（`WeatherWidgetViewModel.DataProcessing.cs:514-532`）——均为"失败即可降级"。
   - 需关注：`GlanceWidgetViewModel.cs:947` 的裸 `catch { return CultureInfo.CurrentCulture; }`（无日志，但语义明确）；`WidgetViewModel.Stacks.cs:1716`、`:2421` 的 `catch (Exception)`（无日志，见 §3.13）。
   - 未发现"吞掉异常后继续用非法状态"的模式。

6. **fire-and-forget 无统一观察者**（§3.9）：`LogQuickCaptureFailure` 已存在于 `QuickCaptureWidgetViewModel.cs:557-571`，但命名带 QuickCapture 前缀导致其它 VM 不复用，直接催生了 R21-S4-15。

### 4.2 已排除候选（反向求证记录）

> 每条都记录了"初始假设 → 求证动作 → 推翻依据"，避免下一轮重复投入。

| # | 初始假设 | 求证 | 结论 |
|---|---|---|---|
| 1 | `WeatherWidgetViewModel.Dispose()` 释放了**共享**的 `WeatherService` | 读 `Services\WeatherWidgetContentProvider.cs:20-28`（`weatherService = null`，仅 AOT smoke 下构造）与 `Controls\WidgetContents\WeatherWidgetContentAdapter.cs:26`（`weatherService ?? new WeatherService()`） | **推翻**。1:1 所有权，Dispose 正确。 |
| 2 | `GetWindDirectionText` 的 8 元素数组可被越界索引 → `IndexOutOfRangeException` | 读 `Helpers\WeatherWindDirectionMapper.cs:9-30`：`DirectionCount = 8`，`!double.IsFinite` 返回 0，索引折叠 `(i % 8 + 8) % 8` | **推翻**。不可能越界。 |
| 3 | `PopulateHourlyForecast` 的 `Math.Min(24, hourly.Time.Count - startIndex)` 可能为负 | 读 `FindFirstHourAtOrAfter`（`DataProcessing.cs:593-605`）无匹配时返回 `0`（不是 `Count`）；`FindCurrentHourIndex`（`:579-591`）返回 `-1` 或合法索引 | **推翻**。`startIndex ∈ [0, Count-1]`，`count ≥ 0`。 |
| 4 | `SyncConfigItemsOrder` 重建 `WidgetItemConfig` 时丢弃了其它持久字段 | 读 `src\DeskBox.Abstractions\Models\WidgetConfig.cs:224-231`：`WidgetItemConfig` **只有** `Path`（`:227`）与 `SortOrder`（`:230`） | **推翻**。重建即完整形状。 |
| 5 | 拖入回收站删除后，被删路径会从 `Config.Items` 复活 | 读 `src\DeskBox\Models\WidgetManualOrderPolicy.cs:14-80`：`Reconcile` 以 `refreshedItems` 构造 `uniqueItems`，`persistedItems` 仅提供 rank，无法引入新条目 | **推翻**。"复活"不可能；真实缺陷降级为 R21-S4-03（配置膨胀 + 失败误报）。 |
| 6 | `TryMoveStackMemberOverride` 缺少 `if (sourceIndex < targetIndex) targetIndex--` 补偿，向下移动会落错一格 | 推演 `paths=[P0,P1,P2,P3]`，移 P0 到 P2：`RemoveAt(0)`→`[P1,P2,P3]`，`Insert(2,P0)`→`[P1,P2,P0,P3]`，P0 落在索引 2 = 目标原索引；向上移 P2 到 P0 同样落在索引 0。与 `Items.Move(i,j)` 语义（"移除后插入到 j"）一致 | **推翻**。语义自洽，且与 `MoveItemForReorder` 同构。 |
| 7 | `MoveVisibleItemsForReorder` 在 `membershipChanged` 为真时跳过 `PersistStackDisplayOrder()`，导致栈顺序不落盘 | 读 `Stacks.cs:945-952` 与 `PersistStackCustomizations()`（`:1737-1757`）：后者在 `:1748-1750` 也调用 `WidgetFileStackSettings.SetStackOrder(Config, _stackOrder)` | **推翻**。两条持久化路径都写栈顺序。 |

补充：另有 3 条在过程内被推翻但未列入上表（`DensityMetric` 除零、`MusicSettingsStore.Load()` 阻塞读、`RestoreSelectedViewImmediately` 陈旧 `_cachedData`），依据分别见 `SettingsService.cs:302-304`/`:2387`、`MusicSettingsStore.cs:78-82`、`QuickCaptureWidgetViewModel.SettingsAndRefresh.cs:194`。合计推翻 **10 条**。

---

## §5 统计

### 5.1 覆盖统计

| 指标 | 数值 |
|---|---|
| 目录内 `.cs` 文件 | 70 |
| 目录总行数 | 23,696 |
| 模式扫描覆盖 | 70 / 70（100%） |
| 逐行通读文件 | 23 |
| 逐行通读行数 | ≈13,600 |
| 定向抽读行数 | ≈2,000 |
| 深读合计 | ≈15,600（66%） |
| 深读目标 10,000 行 | ✅ 达成（超出 56%） |
| 交叉核验的目录外文件 | 8（`WidgetManualOrderPolicy.cs`、`WidgetConfig.cs`、`TodoWidgetStore.cs`、`MusicSettingsStore.cs`、`WeatherWidgetContentProvider.cs`、`MusicWidgetContentProvider.cs`、`WeatherWindDirectionMapper.cs`、`PomodoroSettingsStore.cs`） |
| 交叉核验的 View/Control/Service 位点 | 6（`FileSurfaceContent.xaml.cs`、`SettingsWindow.xaml.cs`、`App.xaml.cs`、`ReorderDropIndexCalculator.cs`、`WeatherWidgetContentAdapter.cs`、`MusicWidgetContentAdapter.cs`） |

### 5.2 缺陷统计

| 维度 | 分布 |
|---|---|
| 按级别 | P0: 0 / P1: 1 / P2: 1 / P3: 14 |
| 按主题 | 集合重排与顺序持久化 3（01/03/08）、生命周期与事件泄漏 2（05/15）、数据一致性 2（04/09）、性能 1（06）、死代码与不可达分支 1（07）、可维护性重复 2（10/11）、UI 呈现 2（12/13）、交互回滚 1（14）、本地化 1（16） |
| 按置信度 | 高: 12 / 中: 4 / 低: 0 |
| 有单元测试覆盖 | 0（R21-S4-01 的**纯函数部分**有测试，但集合应用层无） |
| 一行可修 | 3（R21-S4-03、R21-S4-05、R21-S4-15） |
| 需设计调整 | 2（R21-S4-02 的拖拽三态契约、R21-S4-04 的模型层克隆） |

### 5.3 与 R20 的对比

| 指标 | R20 | R21（本轮） |
|---|---|---|
| 重复立案的历史条目 | — | 0（4 条历史条目全部复核，见 §0.4） |
| 新立案 | — | 16 |
| 反向求证后推翻的假设 | — | 10 |
| P0/P1 数量 | — | 0 / 1 |

---

## §6 复核命令

> 全部为只读命令，可直接在仓库根目录 `E:\DeskBox` 执行。逐条对应本报告的立案。

### 6.1 覆盖与模式扫描

```powershell
# 文件数与行数
Get-ChildItem "E:\DeskBox\src\DeskBox\ViewModels" -Filter *.cs |
  Measure-Object -Property Length -Sum -Line

# 模式计数
$p = "E:\DeskBox\src\DeskBox\ViewModels\*.cs"
foreach ($pat in 'async void','catch','_ = ','Task\.Run','PropertyChanged','INotifyPropertyChanged',
                 'ObservableCollection','DispatcherQueue','CancellationToken','IDisposable',
                 'async Task','\.Result','\.Wait\(\)','GetAwaiter','ConfigureAwait') {
  $n = (Select-String -Path $p -Pattern $pat -AllMatches |
        Measure-Object).Count
  "{0,-26} {1}" -f $pat, $n
}
```

### 6.2 R21-S4-01（P1，块移动）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs" `
  -Pattern "insertionIndex\+\+|Items\.Move\(currentIndex, insertionIndex\)|movingBeforeInsertion"

Select-String -Path "E:\DeskBox\src\DeskBox\Services\ReorderDropIndexCalculator.cs" `
  -Pattern "Math\.Clamp\(.*list\.Items\.Count"      # 证明落点可达 Items.Count

Select-String -Path "E:\DeskBox\src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs" `
  -Pattern "MoveItemsForReorder|PersistManualOrder"

Select-String -Path "E:\DeskBox\tests\DeskBox.Tests\FileItemMultiDragTests.cs" `
  -Pattern "TryComputeItemBlockReorder|MoveItemsForReorder"   # 只有纯函数测试
```

**最小复现（人工，非脚本）**：手动排序下建 5 个文件 A–E，框选 A+B，拖到 C 与 D 之间松手；观察结果是否为 `[A,C,B,D,E]`（错误）而非 `[C,A,B,D,E]`（期望）。

### 6.3 R21-S4-02（P2，拖拽开始即改排序模式）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs" `
  -Pattern "SetSortMode" -Context 3,3
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs" `
  -Pattern "mode == WidgetSortMode.Manual" -Context 0,8
```

**复现**：控件设为"按修改日期"排序 → 按住某个文件拖动几像素 → 按 Esc → 观察排序标签是否已变为"手动"，重启后是否仍为手动。

### 6.4 R21-S4-03（P3，回收站删除不刷快照）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.Operations.cs" `
  -Pattern "PersistManualOrderSnapshotIfChanged|DeleteDroppedPathsForBinAsync|NormalizeSortOrder\(\)"
# 期望：964 之后无 PersistManualOrderSnapshotIfChanged
```

### 6.5 R21-S4-04（P3，DeviceId 漏克隆）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\TodoWidgetViewModel.FilteringAndAppearance.cs" -Pattern "DeviceId"
# 期望：零命中
Select-String -Path "E:\DeskBox\src\DeskBox\Models\TodoItem.cs" -Pattern "DeviceId"
Select-String -Path "E:\DeskBox\src\DeskBox\Services\TodoWidgetStore.cs" -Pattern "DeviceId \?\?="
Select-String -Path "E:\DeskBox\src\DeskBox\Sync\SyncProjection.cs" -Pattern "DeviceId"
```

### 6.6 R21-S4-05（P3，更新事件不退订）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\SettingsViewModel.cs" `
  -Pattern "DownloadProgressChanged|DownloadCompleted"
# 期望：只有 += (225/226)，无 -=
Select-String -Path "E:\DeskBox\src\DeskBox\Views\SettingsWindow.xaml.cs" `
  -Pattern "App\.Current\.AppUpdateService|ViewModel\.Dispose\(\)"
```

### 6.7 R21-S4-06 / 08（P3，O(n²) 与 Clear+重填）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.SortingAndWatchers.cs" `
  -Pattern "Items\.IndexOf|Items\.Clear\(\)"
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs" `
  -Pattern "Items\.IndexOf"
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.ItemHydration.cs" `
  -Pattern "O\(n²\)|BuildPositionIndex|ReindexPositions"
```

### 6.8 R21-S4-07（P3，不可达 throw）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\QuickCaptureWidgetViewModel.Operations.cs" `
  -Pattern "lastException|s_clipboardRetryDelaysMs|attempt <" -Context 1,1
```

### 6.9 R21-S4-09 / 10（P3，附件删除与预设重复）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\TodoWidgetViewModel.DetailAndAttachments.cs" `
  -Pattern "await SaveAsync\(\)|TryDeleteManagedCopyAsync" -Context 2,2
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\TodoWidgetViewModel.*.cs" `
  -Pattern "daysUntilMonday"
# 期望：三处（EditingAndUndo 两次 + DetailAndAttachments 一次）
```

### 6.10 R21-S4-11 / 12 / 13（P3，别名、默认时间、画刷分配）

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\TodoItemViewModel.cs" `
  -Pattern "item\.Recurrence = " -Context 3,1
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\MusicWidgetViewModel.cs" `
  -Pattern "_lastPositionSyncAt|new SolidColorBrush"
```

### 6.11 R21-S4-14 / 15 / 16

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\MusicWidgetViewModel.Playback.cs" `
  -Pattern "was rejected" -Context 4,2
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\SettingsViewModel.cs" `
  -Pattern "_ = .*Async\(\);"
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\TodoWidgetViewModel*.cs" `
  -Pattern "FormatFilterText|ItemsLeftText|Todo\.ItemsLeft"
```

### 6.12 §4.2 已排除候选的复核锚点

```powershell
Select-String -Path "E:\DeskBox\src\DeskBox\Models\WidgetManualOrderPolicy.cs" -Pattern "refreshedItems|persistedItems"
Select-String -Path "E:\DeskBox\src\DeskBox\Abstractions\Models\WidgetConfig.cs" -Pattern "class WidgetItemConfig" -Context 0,8
Select-String -Path "E:\DeskBox\src\DeskBox\Helpers\WeatherWindDirectionMapper.cs" -Pattern "DirectionCount|%"
Select-String -Path "E:\DeskBox\src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs" -Pattern "SetStackOrder" -Context 2,2
Select-String -Path "E:\DeskBox\src\DeskBox\Services\WeatherWidgetContentProvider.cs" -Pattern "weatherService"
Select-String -Path "E:\DeskBox\src\DeskBox\Controls\WidgetContents\WeatherWidgetContentAdapter.cs" -Pattern "new WeatherService"
```

---

## §7 自评

### 7.1 本次审查的可信度

- **高置信度的部分（P1/P2 及 12 条 P3）**：每条都有可指认的 `file:line`、完整代码引用、以及可复算的推演或对照实现。R21-S4-01 的推演在"落点居中"与"落点末尾"两种输入下都得到错误结果，且与同文件族内两处**正确**实现形成直接对照，判定为必现。
- **中置信度的部分（4 条 P3）**：R21-S4-11（需要某个未来路径去改模型侧 `Recurrence` 才会显形）、R21-S4-14（依赖音频端点拒绝的外部条件）、R21-S4-15（异常发生概率低）、§3.7 的搜索重排（需要 Services 段确认引擎排序键）。

### 7.2 本次审查的局限

1. **纯静态、零运行**：所有结论来自代码阅读与推演，未做任何运行时验证。R21-S4-01 建议 Round 22 用一条集合级单测（或人工复现）确认后再修复，以免修法引入新的索引偏移。
2. **深读 66%**：`WidgetViewModel.Stacks.cs`（2602 行，仅读 ≈490）、`SearchPopupViewModel.cs`（1518，仅读 ≈500）、`GlanceWidgetViewModel.cs`（1159，仅读 ≈75）、25 个 `SettingsViewModel.*` 分片（≈4900 行未读）构成本轮最大空白，已在 §1.4 逐项列明。这三处的规模足以各自独立成一个审查单元。
3. **跨段依赖**：`WidgetItemConfig` 的持久化形状依赖 `src\DeskBox.Abstractions`（已交叉核验）；搜索排序键依赖 `src\DeskBox\Services`（未核验）；分区编辑器生命周期依赖 `SettingsWindow` 的 DI 注册（已核验构造点，未核验注册生命周期）。这三处需 S1/S2/S3 段补齐。
4. **历史条目的完整性**：R20-S4-02 与 R20-S4-06 我只能确认"在本段范围内未复现到同形态"，无法断言其已被彻底修复——历史立案可能落在 Views/Controls 段。

### 7.3 给 Round 22 的建议优先级

1. **R21-S4-01**（P1）——先补一条集合级回归测试，再改算法；改法与 `Stacks.cs:578-625` 对齐。
2. **R21-S4-02**（P2）——把 `SetSortMode(Manual)` 移到落下提交路径，建立 `Begin/Commit/Cancel` 三态。
3. **R21-S4-03 + R21-S4-05**（各一行）——成本极低，建议顺手合入。
4. **R21-S4-04**（模型层 `Clone()`）——与"顺序快照单点化"一并作为架构债处理。
5. 其余 P3 可按主题打包（"集合更新范式"、"本地化 Format 统一"、"音乐控制常量"）分批处理。

### 7.4 声明

本报告仅基于静态阅读，未执行任何构建、测试、脚本或应用运行；未修改仓库内除本文件之外的任何内容。所有 `file:line` 均已用 `Select-String` 核对（核对命令见 §6）。
