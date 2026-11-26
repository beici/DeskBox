# Round-18 第 3 路审查报告 — 服务层 Widget 编排与动画（Services W–W 段）

- 审查员：第 3 路（维度：服务层 widget 编排与动画）
- 审查对象：当前工作树（HEAD `61213206` + 未提交改动 + 未跟踪文件）
- 审查方式：纯静态阅读 + grep + 模式扫描；**未**执行 build / test / 运行 DeskBox / 运行 Rust / 运行任何 PowerShell 动态验证；**未**修改任何源码
- 范围清单：`docs/quality/rounds/round-18/scope-S3.txt`
- 依据协议：`docs/quality/rounds/round-18/REVIEW-PROTOCOL.md`

---

## 0. 摘要

本路在 126 个文件 / 35,936 行范围内完成 100% 六类模式扫描，并深读 10 个文件共 **11,329 行**（占范围 31.5%，超过 10,000 行下限）。深读集中在 `WidgetManager` 的 6 个 partial、z-order 状态机（`WidgetManager.ZOrder.cs` + `WidgetLayerService.cs`）、托盘动画、帧时钟与胶囊排布。

共立案 **15 条**：P0 0 条、P1 0 条、**P2 5 条**、P3 10 条；观察项 11 条。

本轮最值得注意的三点结构性判断：

1. **z-order 的"延迟调度"层整体建立在 async void 之上。** `App.UiDispatcherQueue.TryEnqueue(async () => …)` 与 `UiDispatch.RunOrDefer(async () => …)` 在本范围内共 6 处，其中 3 处既无 `try/catch`，也不检查 `TryEnqueue` 的返回值；而 `App.xaml.cs:6986-6991` 的 `OnUnhandledException` 无条件 `e.Handled = true`。结果是这些调度体失败时既不重试、也不回落、也不报错，只在日志里留一行——而它们承担的正是"把窗口从抬升带放回桌面带"和"把重叠的胶囊格子重新排开"这两件只能靠调度兜底的事（R18-S3-01、R18-S3-05）。
2. **`_widgetsRaisedFromTray` 存在一条绕过 setter 的直接赋值**（`WidgetManager.TrayAnimation.cs:115`），它使同一方法内 `:144` 的 `SetWidgetsRaisedFromTray(...)` 在正常路径上恒为早退分支，`TrayLayerStateChanged` 事件的 false→true 边沿永不触发；同时 `SetWidgetsRaisedFromTray` 的"值未变即返回"语义使 true→false 的静默翻转不写会话状态（R18-S3-02）。
3. **组变更回滚快照与布局投影不对称。** `WidgetGroupMutationSnapshot.MemberState` 捕获 18 个字段，唯独漏掉 `ScreenBindingMode` / `BoundScreenId` / `BoundScreenLabel`，而 `ApplyGroupLayoutToMember`（`WidgetManager.Groups.cs:2464-2466`）与 `PlaceDetachedMember` 都会改写这三个字段。组操作失败回滚后，成员的屏幕绑定会停留在"组的值"上（R18-S3-03）。

另有 1 处注释与实现相反的逻辑（`InvalidateBackdropSampleAfterMove` 用的是领先沿合并而非注释描述的尾沿合并，R18-S3-04），它恰好使该方法本想消除的"丙烯背板冻结"症状在动画 burst 中持续存在。

---

## 1. 覆盖率声明

### 1.1 范围统计

| 项 | 值 | 说明 |
| --- | --- | --- |
| scope 文件数 | **126** | `scope-S3.txt` 逐行计数 |
| scope 总行数 | **35,936** | `Get-Content` 行数（含空行与注释） |
| 本次深读文件数 | **10** | 见 1.2 |
| 本次深读行数 | **11,329** | 占范围 31.5% |
| 100% 模式扫描 | **126 / 126** | 六类模式，全量 |
| 读取的外部契约文件 | 5 | 见 1.3，均不计入覆盖率 |

### 1.2 深读清单（逐文件行数）

| 文件 | 行数 | 覆盖 | 深读原因 |
| --- | --- | --- | --- |
| `src/DeskBox/Services/WidgetManager.Groups.cs` | 3,744 | 全文 | 组创建/合并/切换/删除/解散/拖拽 + 事务快照，本路最高风险文件 |
| `src/DeskBox/Services/WidgetManager.cs` | 3,310 | 全文 | 主 partial：托盘可见性批处理、创建/删除/重命名、CloseAll |
| `src/DeskBox/Services/WidgetManager.ZOrder.cs` | 1,908 | 全文 | z-order 状态机、交互泄漏看门狗、托盘层恢复监视器 |
| `src/DeskBox/Services/WidgetCompactAnimationCoordinator.cs` | 792 | 全文 | 共享帧时钟、Win10 DwmFlush 线程、批量 DeferWindowPos |
| `src/DeskBox/Services/WidgetManager.TrayAnimation.cs` | 690 | 全文 | 唤起/隐藏动画编排、代际守卫、topmost 确认 |
| `src/DeskBox/Services/WidgetLayerService.cs` | 2,281 | 15–364（350 行）+ 方法签名全量索引 | z-order 基元与锁范围 |
| `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs` | 1,091 | 60–239（180 行）+ 签名全量索引 | 胶囊排布一致性自愈与重入闸 |
| `src/DeskBox/Services/WidgetGroupSwitchRequestCoordinator.cs` | 180 | 全文 | 组切换请求的取消/代际 |
| `src/DeskBox/Services/WidgetSurfaceSwitchGatePool.cs` | 95 | 全文 | 按 SurfaceId 的串行化闸门池 |
| `src/DeskBox/Services/WidgetAnimationDisplayTiming.cs` | 80 | 全文 | 每帧刷新率预算查询 |

### 1.3 外部文件（为理解契约而读，≤20 个，不计入覆盖率）

| 文件 | 用途 |
| --- | --- |
| `docs/architecture/[重要勿删]widget_zorder_lifecycle.md`（327 行） | z-order/生命周期契约（坑 #2/#4/#6/#7/#9、§10.1 #553、§10.2 T2/T3） |
| `src/DeskBox/Platform/UiDispatch.cs`（240–309） | 确认 `RunOrDefer` 只有 `Action` 重载 |
| `src/DeskBox/App.xaml.cs`（6986–7010 附近） | 确认 `OnUnhandledException` 置 `Handled = true`；`TrayLayerStateChanged` 订阅点 1486 |

### 1.4 未覆盖空白（诚实声明）

- `WidgetTopologyLayoutService.cs`（1,777 行）**仅做模式扫描，未深读**。该文件零锁零并发原语，判断为纯计算型，故降级。
- `WidgetManager.FeatureWidgets.cs`（1,328 行，4 个 `SemaphoreSlim`）、`WidgetManager.Storage.cs`（747 行）、`WidgetSurfaceRegistry.cs`（659 行，14 处 `lock`）、`WidgetManager.CapsuleArrangement.cs` 的 240–1091 段**未深读**；这些是本轮覆盖面最大的三处空白，其中 `WidgetSurfaceRegistry` 的 14 处 `lock` 与 `FeatureWidgets` 的 4 个信号量最可能藏有锁序/释放问题。
- 托盘拖拽命中测试（`WidgetGroupDropHitTestPolicy`）、胶囊排布计算器（`WidgetCapsuleArrangementCalculator`）、WebDAV 传输链、热键状态机**未深读**（scope 内但本轮精力集中在 `WidgetManager` 与 z-order）。
- 未对 `tests/DeskBox.Tests` 中相关契约测试做交叉核对（仅在 §6 列出可复核入口）。

---

## 2. 缺陷清单（按严重度降序）

> 编号规则：`R18-S3-NN`。每条给出「文件:行号 + 代码原文 + 触发条件 + 后果 + 置信度」。同一根因只立案一次，其它位点以「其它位点」列出。

### P2

---

#### R18-S3-01　z-order 延迟调度体是 async void，且忽略 `TryEnqueue` 返回值

**位置**：`src/DeskBox/Services/WidgetManager.ZOrder.cs:451-460`（主位点）

```csharp
        App.UiDispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(effectiveDelay);
            if (generation != _idlePeerOrderGeneration)
            {
                return;
            }

            NormalizeIdleWidgetZOrder(reason, cohesionExit);
        });
```

**其它位点**：

- `src/DeskBox/Services/WidgetManager.ZOrder.cs:851-859` —— 临时抬升的回落调度：
  ```csharp
      App.UiDispatcherQueue.TryEnqueue(async () =>
      {
          await Task.Delay(delay);
          RestoreTemporarilyRaisedWidgetsToDesktopLayerCore(
              reason, generation, retryWhenBusy: true, attempt);
      });
  ```
- `src/DeskBox/Services/WidgetManager.ZOrder.cs:650-654` —— `UiDispatch.RunOrDefer(async () => { await Task.Delay(delay); VerifyDesktopPinnedBedding(reason, requireConfirmation:false); })`
- `src/DeskBox/Services/WidgetManager.TrayAnimation.cs:647-682` —— `QueueTrayRaiseBandRecheck` 的 `UiDispatch.RunOrDefer(async () => …)`
- `src/DeskBox/Services/WidgetManager.cs:897-904` —— `RefreshVisibleWidgetDesktopLayers` 的 250ms 延迟重试

**机制**（三层都已逐行核实）：

1. `DispatcherQueue.TryEnqueue` 的参数类型是 `DispatcherQueueHandler`，即 `void ()`；`UiDispatch.RunOrDefer` 的参数类型是 `Action`（`src/DeskBox/Platform/UiDispatch.cs:262`，**没有 `Func<Task>` 重载**）。因此 `async () => { … }` 在这两处都编译成 **async void lambda**，异常不会回到任何调用方。
2. `App.xaml.cs:6986-6991` 的 `OnUnhandledException` 先记日志再 **`e.Handled = true;`**，进程不崩、异常不外传。
3. 两个位点都**没有检查 `TryEnqueue` 的返回值**。对照同一文件里的正确写法 `QueueQuickRevealDismiss`（`WidgetManager.ZOrder.cs:1569-1587`）：lambda 内 `try/catch/finally`，并在 `TryEnqueue` 返回 false 时回滚 `_quickRevealDismissQueued`。

**触发条件与后果**（两条路径，均为"现实可发生但低频"）：

- *入队失败*：`App.UiDispatcherQueue.TryEnqueue` 在 dispatcher 关闭或队列拒绝时返回 false。此时 `:441` 的 `long generation = ++_idlePeerOrderGeneration;` **已经自增**，先前排队的那次归一化在 `:454` 因代际不匹配而自我作废，新的一次又没入队 —— **本次及此前所有待执行的空闲 z-order 归一化一起丢失，且无重试**。表现为胶囊/格子之间的重叠顺序停在被破坏的状态，直到下一次有事件再次触发归一化（而 `IdleWidgetZOrderPolicy` 的阴影/布局条件不保证还会再次满足）。
- *调度体内抛异常*：`RestoreTemporarilyRaisedWidgetsToDesktopLayerCore`（`:877` 起）在 `:923-971` 段的 `GetLoadedDesktopWindows()` / `Win32Helper.GetForegroundWindow()` / `App.Log` / `QueueIdleWidgetZOrderNormalization` 都没有保护（只有 `:955-965` 逐窗 `ForceRestoreDesktopLayerFromManager` 包了 try/catch）。抛出后重试链（`MaxTemporaryRaiseRestoreAttempts = 25`，`:843`）直接断掉，`_temporaryRaiseLease` 永不清除 —— **窗口永久停留在抬升带**（压在其它应用之上），这正是契约 §4「坑 #4」用看门狗去防的那类失效，而看门狗只管交互深度、不管抬升租约。

**为什么是 P2 而不是 P1**：需要"入队被拒"或"调度体内 Win32/LINQ 抛出"这两个前置条件同时叠加当前状态，不是常见路径；一旦发生，影响是功能失效（z-order 不归一 / 窗口卡在抬升带）而非数据丢失或崩溃，且下一次托盘唤起/隐藏会重建状态。**置信度：机制高（三层均已核实），触发条件中。**

---

#### R18-S3-02　`_widgetsRaisedFromTray` 被直接赋值，绕过 `SetWidgetsRaisedFromTray` 的状态通知

**位置**：`src/DeskBox/Services/WidgetManager.TrayAnimation.cs:115`

```csharp
            _widgetsRaisedFromTray = windowsToRaise.Count > 0;
```

同方法稍后 `:144`：

```csharp
            SetWidgetsRaisedFromTray(shownWindows.Count > 0);
```

setter 语义（`src/DeskBox/Services/WidgetManager.ZOrder.cs:1848-1876`）：

```csharp
        if (_widgetsRaisedFromTray == raised)
        {
            if (raised)
            {
                _sessionManager.MarkRaisedSession("raised-state-kept");
            }

            return;
        }
        …
        TrayLayerStateChanged?.Invoke(raised);
```

**触发条件**：任意一次正常的托盘唤起（`windowsToRaise.Count > 0` 且 `shownWindows.Count > 0`，即最常见路径）。

**后果**：

1. `:115` 已把字段从 false 翻成 true，`:144` 的 `SetWidgetsRaisedFromTray(true)` 命中 `_widgetsRaisedFromTray == raised` 早退分支 → **`TrayLayerStateChanged?.Invoke(true)` 永不触发**（唯一订阅点是 `App.xaml.cs:1486` 的 `UpdateTrayLayerStateText`，因此表现为托盘层状态显示不更新）。
2. 反向：若字段此前为 true 而本次 `windowsToRaise.Count == 0`，`:115` 直接把它改成 false，`:144` 的 `SetWidgetsRaisedFromTray(false)` 同样早退，且**早退分支在 `raised == false` 时什么也不做** —— `_sessionManager` 不会收到 `MarkDesktopResting`/`MarkHidden`，会话状态与字段永久不一致（会话停在 Raised，而 `_widgetsRaisedFromTray` 已是 false）。
3. `:115` 的赋值发生在窗口真正显示（`:117-136`）**之前**，于是 `:141-143` 期间（写 `_foregroundAtRaiseTime`、写 `_suppressTrayLayerRestoreUntilUtc`、播放入场动画）任何读取 `_widgetsRaisedFromTray` 的代码都会看到"已抬升"，而窗口可能仍在屏幕外。

**根因**：`RaiseWidgetsFromTrayCoreAsync` 需要"先设状态再逐窗显示"，却用字段赋值代替了 setter，使 setter 的相等性守卫从"幂等保护"变成了"吞掉通知"。

**置信度：确定**（代码路径可静态走通）。

---

#### R18-S3-03　组变更回滚快照漏捕屏幕绑定三字段，回滚后成员屏幕绑定停留在组的值

**位置**：`src/DeskBox/Services/WidgetManager.Groups.cs:3661-3736`（`MemberState`）

捕获字段列表（`:3664-3682`）与恢复体（`:3710-3735`）都不含 `ScreenBindingMode` / `BoundScreenId` / `BoundScreenLabel`：

```csharp
            private readonly string? _positionMonitorKey;
            private readonly string? _positionMonitorDeviceName;
            private readonly string? _positionMonitorStableId;
            private readonly bool? _positionMonitorWasPrimary;
            private readonly int _boundsCoordinateVersion;
```

而 `ApplyGroupLayoutToMember`（`WidgetManager.Groups.cs:2464-2466`）会改写它们：

```csharp
        member.ScreenBindingMode = group.ScreenBindingMode;
        member.BoundScreenId = group.BoundScreenId;
        member.BoundScreenLabel = group.BoundScreenLabel;
```

`PlaceDetachedMember`（`WidgetManager.Groups.cs:2504-2534`）同样写这三者（继承 group 的 `ScreenBindingMode` / `BoundScreenId` / `BoundScreenLabel`）。

**触发条件**：拖出（detach）或合并（merge）过程中的持久化失败 —— `RemoveWidgetFromGroupAsync:1796-1804`：

```csharp
            try
            {
                await _settingsService.SaveCheckedAsync(…);
            }
            catch
            {
                rollbackSnapshot.Restore(this);
                throw;
            }
```

以及 `:1807-1816` 的 `!persisted` 分支、`TryCompleteDetachedActiveSurfaceReuseAsync` 的 catch 分支（`:2647-2744`）里的 `rollbackSnapshot.Restore(this)`。

**后果**：磁盘写入失败（磁盘满、文件被占用、AV 拦截）时，回滚把 X/Y、Anchor、Margin、Monitor*、宽高、锁定位、折叠位、Metadata 全部还原，**唯独 `ScreenBindingMode` / `BoundScreenId` / `BoundScreenLabel` 保持被 `PlaceDetachedMember` 改写成"组的值"**。于是被拖出的那个 widget 在界面上回到原位，但它的屏幕绑定已经悄悄变成"跟随原组所在屏"，后续任何一次拓扑恢复/重启都会把它放到错误的显示器上。随后 `SaveDebounced` 会把这份被污染的绑定落盘，**从"一次失败的回滚"变成持久的配置错误**。

**同类位点**：`WidgetGroupMutationSnapshot.Restore`（`:3552-3737`）只恢复成员配置与 `MemberIds`/`ActiveMemberId`，**不恢复 group 对象自身的布局投影字段**（`CaptureGroupLayout` 会写 `group.X/Y/…/ScreenBindingMode/…`）。当前路径下 group 自身的布局在快照期内未被改写（`MergeWidgetsAsync` 走 `groupSnapshot` 克隆），因此暂未构成第二条独立缺陷，但快照契约的完整性缺口是同一个根因。

**置信度：高**（字段清单与写入点均已逐行核对；触发条件依赖持久化失败）。

---

#### R18-S3-04　`InvalidateBackdropSampleAfterMove` 是领先沿合并，注释描述的却是尾沿合并

**位置**：`src/DeskBox/Services/WidgetLayerService.cs:48-59`

```csharp
    private static void InvalidateBackdropSampleAfterMove()
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref s_lastBackdropInvalidationTicks);
        if (now - last < BackdropInvalidationCoalesceMilliseconds ||
            Interlocked.CompareExchange(ref s_lastBackdropInvalidationTicks, now, last) != last)
        {
            return;
        }

        BackdropSampleInvalidationRequested?.Invoke();
    }
```

注释（`:23-27`）声明的意图是"一次 burst 之后跑一趟失效就够"：

> Coalescing window for the backdrop-sample invalidation that follows a real move. A group restore moves twelve windows in a few milliseconds; **one invalidation pass after the burst is enough**…

**实现与注释相反**：失效在**第一次移动时立即执行**（领先沿），而 `BackdropInvalidationCoalesceMilliseconds = 250` 的窗口内所有**后续**移动被直接丢弃（`:52-56` 直接 `return`）。因此一次"12 个窗口在几毫秒内移动"的组恢复，只有第 1 个窗口移动后的那次失效生效，**其余 11 个窗口的背板样本仍处于冻结状态**。

**触发条件**：任何一次 `RestoreGroupPreservingForeground` / `MoveToDesktopBottom` / `ApplyPeerOrderHighestToLowest` 的批量移动 —— 即每次组还原、每次托盘回落、每次胶囊折叠结束。

**后果**：注释里描述的正是要修的症状（"capsules come back from Show Desktop with a darker backdrop until the first hover"）。因为合并策略取错了边沿，该症状在批量移动场景下依然存在，只是从"每次都暗"变成"第一个窗口之外的都暗"。这是**逻辑与文档不符**、且用户可见的表现缺陷。

**置信度：高**（代码语义确定；"是否被其它路径补发失效"未能完全排除，故不评 P1）。

---

#### R18-S3-05　`RaiseVisibleWidgetsTemporarily` / `ActivateAllVisibleWidgetsFromTitle` 的抬升循环无保护，租约与回落定时器在循环之后

**位置**：`src/DeskBox/Services/WidgetManager.ZOrder.cs:1289-1320`（`RaiseVisibleWidgetsTemporarily`）

结构：

```csharp
        foreach (… window …)
        {
            window.RaiseTemporarilyFromManager();   // 无 try/catch
        }

        TrackTemporarilyRaisedWidgets(…);            // :1305
        …
        QueueTemporaryRaisedWidgetRestore(…);        // :1311
```

`ActivateAllVisibleWidgetsFromTitle`（`:1322-1370`）同构：`TrackTemporarilyRaisedWidgets` 在 `BringTitleActivatedGroupToFront` 之前，但 `QueueTemporaryRaisedWidgetRestore` 在其后。

**触发条件**：任一 `RaiseTemporarilyFromManager()` 抛出（窗口在枚举与调用之间被销毁是最现实的路径——`GetLoadedDesktopWindows()` 的列表与后续 Win32 调用之间存在时间窗）。

**后果**：异常从 `RaiseVisibleWidgetsTemporarily` 冒出后：

- 已抬升的窗口**既没有 `_temporaryRaiseLease`，也没有回落定时器**（两者都在循环之后），因此永远不会被放回桌面带 —— 它们会一直压在其它应用窗口之上，直到用户手动点一下托盘或某个无关事件顺手清理；
- 循环中断，后续窗口未被抬升，出现"同一组里一半抬升一半没抬升"的撕裂状态，违反契约 §10.1「坑 #6」要求的"组内三连必须同帧"。

**置信度：中**（抛出概率取决于 Win32 层；结构性缺陷确定）。

---

### P3

---

#### R18-S3-06　`ApplyTrayAnimationGroupOffset` 的逐窗偏移设置无 try/catch，失败会留下屏幕外的残留偏移

**位置**：`src/DeskBox/Services/WidgetManager.TrayAnimation.cs:468-478`（清除侧）与 `:536-539`（设置侧）

对比同一文件里其它逐窗操作都有保护：`PrepareTrayShowAnimations` 的 `:349-360`、`PrepareTrayHideAnimations` 的 `:380-394` 都是逐窗 `try/catch`。而 `ApplyTrayAnimationGroupOffset` 内的 `window.SetTrayAnimationOffsetOverride(null, null)` 循环没有。

**后果**：若第 k 个窗口抛错，前 k-1 个窗口的偏移已被清空、第 k 个及之后仍带着 `OffscreenAnimationPadding = 16.0` 的屏幕外偏移；调用方 `PlayPreparedTrayShowAnimations` 的外层 try/catch（`:340-343`）只记日志，不会补清 —— 窗口可能停在屏幕外不可见。**置信度：中。**

---

#### R18-S3-07　`WidgetGroupTransientState.IsEmpty` 恒为 false，空状态清理分支不可达

**位置**：`src/DeskBox/Services/WidgetManager.Groups.cs:3739-3743`

```csharp
    private sealed record WidgetGroupTransientState(
        object OpaqueContentState)
    {
        public bool IsEmpty => false;
    }
```

消费点 `CaptureWidgetGroupTransientState`（`:3369-3398`）里的判断 `if (state is null || state.IsEmpty) { _widgetGroupTransientStates.Remove(widgetId); }` 因此只可能走 `state is null` 一支。

**后果**：`IsEmpty` 是死代码，掩盖了"内容层返回空状态时应当清理字典"的设计意图；`_widgetGroupTransientStates` 会保留一个持有内容对象的条目直到 `RestoreWidgetGroupTransientState` 或 `ClearWidgetGroupTransientState` 被调用。**置信度：确定**（纯代码语义）。

---

#### R18-S3-08　`SwitchContentWidgetGroupMemberInPlaceAsync` 在 `finally` 里 `await loadingDelay`，非 OCE 异常会顶替原始异常

**位置**：`src/DeskBox/Services/WidgetManager.Groups.cs:1454-1476`

```csharp
            try
            {
                preparedContent = await persistentWindow.PrepareContentSwitchAsync(…);
            }
            finally
            {
                loadingDelayCancellation.Cancel();
                SetGroupMemberLoading(false);
                try
                {
                    await loadingDelay;
                }
                catch (OperationCanceledException)
                {
                }
            }
```

`loadingDelay` 来自 `ShowGroupMemberLoadingAfterDelayAsync`（`:1660-1668`）：`Task.Delay(150, ct)` → `ThrowIfCancellationRequested` → `SetGroupMemberLoading(true)`。取消路径只产生 OCE，**但 `SetGroupMemberLoading(true)` 本身若因窗口已关闭而抛出非 OCE 异常**（`ObjectDisposedException` / `InvalidOperationException`），该异常会从 `finally` 冒出并**替换** `PrepareContentSwitchAsync` 的原始异常。

**后果**：上层 `SwitchWidgetGroupMemberAsync:1382-1401` 的 `catch (OperationCanceledException) when (…)` 不再匹配，异常继续上抛到调用方，组切换的真实失败原因（内容准备失败）被丢弃，日志与回滚路径都拿到错误的异常。**置信度：中。**

---

#### R18-S3-09　`RegisterBoundsTransition` 的容量闸门是死代码

**位置**：`src/DeskBox/Services/WidgetCompactAnimationCoordinator.cs:25` 与 `:141-149`

```csharp
    internal const int MaximumConcurrentBoundsTransitions = int.MaxValue;
…
    public static IDisposable RegisterBoundsTransition(Action frameCallback, IntPtr windowHandle = default)
    {
        if (!HasBoundsTransitionCapacity)
        {
            throw new InvalidOperationException("No compact bounds-transition animation slot is available.");
        }
```

`WidgetCompactAnimationConcurrencyPolicy.ShouldAnimate(count, int.MaxValue)`（`:786-791`）在 `count >= 0` 时恒为 true，因此 `HasBoundsTransitionCapacity` 恒 true、`:145` 的抛出不可达。注释（`:19-24`）明确说"允许并发过渡，用扩容预热吸收首帧压力"，与残留的闸门语义矛盾。

**后果**：无运行时影响，但留下"这里可能拒绝注册"的错误契约，误导后续调用方写防御代码。**置信度：确定。**

---

#### R18-S3-10　`TryCommitBatch` 失败时放弃 `HDWP` 事务块，逐帧泄漏

**位置**：`src/DeskBox/Services/WidgetCompactAnimationCoordinator.cs:677-709`

```csharp
            if (next == IntPtr.Zero)
            {
                // DeferWindowPos destroys the transaction on failure.
                // Submitting the previous, now-invalid handle to End is a
                // use-after-free; a small leak is preferred, and the
                // caller retries every real bounds update per window.
                return false;
            }
```

**后果**：`DeferWindowPos` 返回 0 时该 `BeginDeferWindowPos` 分配的事务块被丢弃。注释承认"small leak is preferred"，但调用方 `FlushPendingBoundsMoves` 是**每帧执行**（`:604-675`），且失败后会对每个 move 单独 `SetWindowPos` 再下一帧重来。若某个窗口句柄在动画期间失效（拖动中关闭），每次动画帧都会泄漏一个事务块 —— 60 次/秒 × 动画时长。**置信度：中**（泄漏量与句柄失效持续时间成正比）。

---

#### R18-S3-11　`CloseAll` 未清 `WidgetLayerService.BackdropSampleInvalidationRequested` 静态回调

**位置**：构造函数赋值 `src/DeskBox/Services/WidgetManager.cs:646-647`：

```csharp
        WidgetLayerService.BackdropSampleInvalidationRequested =
            ReconcileFrozenBackdropSampleAfterBoundsTransition;
```

`CloseAll`（`:2736-2785`）退订了 `InteractionActiveChanged` / `SettingsChanged` / `AppearancePreviewChanged` / `AppearanceChanged` 四个实例事件，但**没有清掉这个静态字段**。

**后果**：静态字段持有指向已关闭 `WidgetManager` 实例的方法组委托，把整个 manager 对象图（含 `_contentWidgets`、`_widgetSurfaces`、`_fileWidgets`）钉在内存里；更实际的是，`CloseAll` 之后若仍有任何 z-order 移动（`WidgetLayerService` 是静态类，其它窗口/辅助窗仍可能触发 `InvalidateBackdropSampleAfterMove`），会在已关闭的 manager 上执行 `ReconcileFrozenBackdropSampleAfterBoundsTransition`，遍历已 Dispose 的窗口。**置信度：高。**

---

#### R18-S3-12　组拖拽驻留计时器从未 Dispose，`CloseAll` 也不停

**位置**：`src/DeskBox/Services/WidgetManager.Groups.cs:3320-3338`（`CreateGroupDragDwellTimer`）

```csharp
        DispatcherQueue? dispatcher = DispatcherQueue.GetForCurrentThread();
        …
        _groupDragDwellTimer ??= dispatcher.CreateTimer();
        _groupDragDwellTimer.IsRepeating = false;
        _groupDragDwellTimer.Interval = TimeSpan.FromMilliseconds(360);
        _groupDragDwellTimer.Tick += …
```

全类没有 `Dispose`/`Tick -=`；`CloseAll`（`WidgetManager.cs:2736-2785`）也没停它。

**后果**：`DispatcherQueueTimer` 由 dispatcher 持有，`Tick` 委托反向持有 manager，使 manager 无法被回收；`CloseAll` 之后若计时器仍在等待，其 Tick 会调用 `ClearGroupDragPreview()` / `SetGroupDropPreview(...)` 打到一个已关闭的 manager 上。**置信度：高**（单例应用下内存影响小，故 P3）。

---

#### R18-S3-13　`RefreshVisibleWidgetDesktopLayers` 在 `_isTogglingWidgetsDesktopLayer` 期间用无上限、无取消的 250ms 自续轮询

**位置**：`src/DeskBox/Services/WidgetManager.cs:888-906`

```csharp
            UiDispatch.RunOrDefer(async () =>
            {
                await Task.Delay(LayerRefreshDuringToggleRetryDelayMs);
                if (!App.IsShuttingDown)
                {
                    RefreshVisibleWidgetDesktopLayers(reason, absoluteDesktopBottom);
                }
            });
```

契约 §10.2 T3 要求"延迟重试而非内联执行"，方向正确，但实现**没有重试上限、没有 `CancellationToken`、也没有日志**。`_isTogglingWidgetsDesktopLayer` 的唯一写入方是 `RaiseWidgetsFromTrayCoreAsync`（`WidgetManager.TrayAnimation.cs:75-81` 置 true、`:210-213` finally 置 false），只要该 async 方法因任何原因永不完成（例如在 `await _trayBatchAnimationDriver.WaitForIdleAsync()` 处死锁），该标志就永久为 true，于是这个 lambda 每 250ms 自我续命、无限轮询，且每次都会重新跑一遍 `InvalidateDesktopIconViewCache()` 之前的路径。

**后果**：稳态 CPU/日志噪声；无自愈。**置信度：中**（依赖标志泄漏这一前置条件）。

---

#### R18-S3-14　`ApplyCapsuleArrangementIfChanged` 在重入或拖拽会话期间静默丢弃请求，一致性自愈的票据被消耗

**位置**：`src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs:132-135`

```csharp
        if (_isApplyingCapsuleArrangement || _capsuleBarDragSession is not null)
        {
            return;
        }
```

**后果**：`ApplyCapsuleArrangementConsistencyCheck`（`:96-122`）在 `:121` 调用的正是 `ApplyCapsuleArrangementIfChanged(force: true)`，而它自己的票据已在 `:106-109` 判定通过、`:119` 计数自增。若此刻恰好有一次胶囊条拖拽会话在进行，这次"强制自愈"被丢弃且**不会重新排队**——两个 bar 成员叠在同一槽位的症状（注释 `:60-67` 描述的 diagnostics #9/#11）会一直保留到下一次用户拖拽。

需要说明的是：`_last*` 六个字段的更新发生在守卫**之后**（`:168-173`），所以普通（非 force）调用在下次仍会检测到差异并重试；只有 force 路径的票据被真正消耗掉。**置信度：高**（代码语义），影响面窄故 P3。

---

#### R18-S3-15　组解散路径不清 `_widgetGroupMemberInactiveSince` / `_widgetGroupTransientStates`

**位置**：

- `src/DeskBox/Services/WidgetManager.Groups.cs:1941-2086`（`DissolveWidgetGroupContainingAsync`）—— 全流程无 `_widgetGroupMemberInactiveSince.Remove` / `ClearWidgetGroupTransientState`
- `src/DeskBox/Services/WidgetManager.Groups.cs:3226-3318`（`NormalizeWidgetGroupsForRuntime`）—— `MemberIds.Count < 2` 的解散分支同样只 `WidgetGroups.Remove(group)` + `ApplyGroupLayoutToMember`，不清两张字典

对比：`RemoveWidgetFromGroupAsync:1734-1737` 明确做了 `_widgetGroupMemberInactiveSince.Remove(widgetId)`。

**后果**：解散后成员变成独立窗，其"上次活跃时间戳"与瞬态内容快照仍留在 manager 的两个字典里。`_widgetGroupMemberInactiveSince` 只影响切换耗时统计（无害但错误）；`_widgetGroupTransientStates` 持有内容层对象（`object OpaqueContentState`），若该成员之后再没进入组，条目永不清理。**置信度：高**（内存量级小，故 P3）。

---

## 3. 观察项

> 规则：待证结论只进此表。列为「编号 | 位置 | 现象 | 为什么暂不立案」。

| 编号 | 位置 | 现象 | 为什么暂不立案 |
| --- | --- | --- | --- |
| O-S3-01 | `WidgetSurfaceSwitchGatePool.cs:56-67` 的 `Remove` + `:17-23` 的 `Get` | `Remove` 故意不 Dispose 旧 `SemaphoreSlim`，而 `Get` 会为同一 `SurfaceId` 新建一个。若一个仍持有**旧**信号量的 `AcquireManyAsync` 调用方与一个拿到**新**信号量的调用方并存，同一 Surface 的互斥就失效了。`SwitchWidgetGroupMemberAsync` 只拿 per-surface 闸门、**不**拿 `_widgetGroupGate`，因此它与 Merge/Dissolve 的闸门池存在交叉窗口 | 需要确认 `_widgetGroupSwitchRequests.Cancel(...)`（`Groups.cs:772-780`、`1692-1693`、`1957-1958`）是否在所有 `Remove` 之前把在飞切换全部排干；静态阅读无法确定时序，且注释已声明"只在组变更闸门下移除"这一前提 |
| O-S3-02 | `WidgetCompactAnimationCoordinator.cs:537` + `WidgetAnimationDisplayTiming.cs:29-44` | 每帧 `RefreshFrameBudgets()` 对每个动画目标调用 `GetFrameBudgetMilliseconds` → `lock (s_gate)` + 字典查找，缓存未命中时在 UI 线程的合成回调里同步跑 `GetMonitorInfoEx`/`EnumDisplaySettings`。`WidgetAnimationDisplayTiming.Clear()` 在每次帧时钟拆除时被调用（`Coordinator.cs:226`、`:732`），因此每次动画的第一个帧必然重新付这笔查询 | 注释（`WidgetAnimationDisplayTiming.cs:11-16`）声称持锁时间是微秒级，且 `QueryDisplayConfig` 已挪进 `Task.Run`；实测成本无法静态判定 |
| O-S3-03 | `WidgetAnimationDisplayTiming.cs:46-54` 的 `Clear()` | `Clear()` 重置 `s_lastRefresh = 0` 并清空 `s_timings`/`Monitors`，但**不清 `s_refreshTask`**。若清理时正有一次刷新在飞，其（清理前采集的）结果仍会在下一次 `RefreshIfNeeded` 里被写回 `s_timings` 并 `Monitors.Clear()` | 结果只是"最多 250ms 的过期刷新率预算"，无功能破坏；需要显示模式切换的时序才能证伪 |
| O-S3-04 | `WidgetCompactAnimationCoordinator.cs:158-205`（`PreArmFrameClock`） | 预置时钟会 `CompositorClockBoostCoordinator.Acquire()` 拿一个合成器时钟提升租约并最多持有 `PreArmLingerSeconds = 5` 秒；而 `WidgetManager.HasActiveVisualWork`（`WidgetManager.cs:238-243`）依赖 `HasActiveAnimations => FrameCallbacks.Count > 0`，预置期间为 0，即"manager 认为空闲、但合成器时钟被提升"。后台内存清理/降级策略可能在这段时间被调度 | 未核实 `CompositorClockBoostCoordinator` 与内存清理策略的实际交互；且预置是有意的性能优化 |
| O-S3-05 | `WidgetManager.ZOrder.cs:1132-1141`、`:1179` | `NormalizeIdleWidgetZOrder` 在"DeskBox 拥有前台"与"tear 未解决"两条分支里 `return true`，而正常路径 `:1188-1201` 返回 `applied`。`true` 在语义上是"已应用"，实际含义是"已处理"。当前所有调用方（`RestoreTemporarilyRaisedWidgetsToDesktopLayerCore` 等）都忽略返回值 | 返回值当前无人消费，属契约污染而非缺陷；一旦有调用方按布尔判断"是否已归一"就会误判 |
| O-S3-06 | `WidgetManager.ZOrder.cs:1430-1523`（`TryRestoreRaisedWidgetsAfterInteraction`） | 该方法带 `generation` 参数并与 `_trayRaiseBatchGeneration` 比对，但其调用方 `TrayLayerRestoreTimer_Tick`（`:1707`）传入的就是**当前**代际，比对恒成立。真正需要代际守卫的是延迟回调（`QueueTrayRaiseBandRecheck`），那里确实做了 | 参数冗余但不产生错误行为；无法排除未来调用方依赖它 |
| O-S3-07 | `WidgetManager.cs:1587-1592` + `:1594-1745`（`SetAllWidgetsVisibleCoreAsync` 的 show 分支） | show 分支在 `:1665` 的 `await _trayBatchAnimationDriver.WaitForIdleAsync()` **没有** try/catch（hide 分支 `:1719-1740` 有）。异常会穿过 `ExecuteTrayVisibilityOperationAsync` 的 `finally { Release() }` 冒泡到 `RunOnUiThreadAsync` 的 Task | 调用方多为 `_ = SetAllWidgetsVisibleAsync(...)`（`WidgetManager.cs:864`、`870`、`911`），Task 被丢弃 → 未观察异常。`TaskScheduler.UnobservedTaskException` 只记日志（`App.xaml.cs:7010`），故无崩溃。是否真有调用方 await 它、await 后如何处理，未逐一核实 |
| O-S3-08 | `WidgetManager.CapsuleArrangement.cs:68-78`、`:80-94` | `ScheduleCapsuleArrangementConsistencyCheck` 用 `_ = RunCapsuleArrangementConsistencyCheckAsync(...)` 丢弃 Task（内部有 try/catch，写法正确），但 `_capsuleArrangementConsistencyTicket` 是 `int` 且**无溢出保护**；`++` 到 `int.MaxValue` 后回绕，理论上可让一次陈旧票据误判为"最新" | 需要 ~21 亿次调度，物理上不可达 |
| O-S3-09 | `WidgetManager.TrayAnimation.cs:579-588`（`QueueTrayRaiseTopMostConfirmation`） | 方法名以 `Queue` 开头，实现却是**同步**调用 `ConfirmTrayRaiseTopMost(...)`（`:586-587`）。契约 §10.1 #553 记录过 `BringGroupTemporarilyToFront` 尾部同步 `SetForegroundWindow` 死锁 UI 线程的事故，该守卫已加在 `WidgetLayerService.BringGroupTemporarilyToFront` 内 | 命名误导但行为本身有守卫保护；无法确认是否曾计划过异步版本 |
| O-S3-10 | `WidgetManager.Groups.cs:2248-2299`（`UpdateWidgetGroupDragPreview`） | `:2262` 在"目标未变即提前返回"的分支**之前**就把 `_groupDragSourceId = sourceWidgetId` 写进去了；若调用方在换源时先 `CancelWidgetGroupDrag(old)` 再调本方法则无碍，否则可能出现 source 已换、target 仍是旧值的一次错配 | `CancelWidgetGroupDrag`（`:2346-2352`）的存在表明调用方按顺序成对使用；未核实所有调用点 |
| O-S3-11 | `WidgetManager.Groups.cs:2118-2136`（`ReorderWidgetGroupMemberAsync`） | `finally { RaiseWidgetGroupsChanged(); }` 无条件触发（`MoveAndSaveAsync` 失败也会广播 `WidgetGroupsChanged` + `SynchronizeLoadedSurfaceDefinitions()`），而 `MergeWidgetsAsync` 等路径只在成功后广播 | 多余一次广播的代价只是重绘；"失败也广播"可能是有意让 UI 回到真实状态 |

---

## 4. 契约与架构隐患

以下四点不属于"某一行写错"，而是**层面的契约缺口**，建议在架构文档中固化或修正。

### 4.1 `RunOrDefer(Action)` 这个 API 形状本身在邀请 async void

`src/DeskBox/Platform/UiDispatch.cs:262` 只有 `public static void RunOrDefer(Action action)`，而同文件 `:248` 的 `public static Task RunAsync(Func<Task> action)` 才是异步入口。调用方写 `UiDispatch.RunOrDefer(async () => { await Task.Delay(...); … })` 时**编译器不会报警**，因为 `async () => { }` 可以隐式转成 `Action`（async void）。本范围内 4 处这样用（`WidgetManager.ZOrder.cs:650`、`WidgetManager.TrayAnimation.cs:647`、`WidgetManager.cs:897`、以及 `WidgetManager.CapsuleArrangement.cs:72/100/128` 这三处虽是同步 lambda 但形式相同）。

叠加 `App.xaml.cs:6986-6991` 的 `e.Handled = true`，这条链的净效果是：**任何走 `RunOrDefer` / `TryEnqueue` 的异步工作失败时，唯一的痕迹是一行日志，没有任何重试、降级或用户可见提示**。契约文档 §10.2 T3 说"该路径是 QR→动态切换下已可见窗唯一即时铺层者，故延迟永不丢弃"——但代码里丢弃是可能的（入队失败 + 代际作废），文档与实现不一致。

**建议**：给 `UiDispatch` 增加 `RunOrDefer(Func<Task>)` 重载（内部 `RunAsync` + 统一 try/catch + 日志），并把 `QueueQuickRevealDismiss`（`WidgetManager.ZOrder.cs:1569-1587`）确立为"延迟调度"的标准范式（lambda 内 try/catch/finally + 检查 `TryEnqueue` 返回值 + 失败回滚排队标记）。

### 4.2 `WidgetLayerService` 与 `WidgetCompactAnimationCoordinator` 是进程级静态可变状态

`WidgetLayerService.s_desktopLayerAttachments` / `s_cachedDesktopIconView` / `BackdropSampleInvalidationRequested`（静态 `Action?`），以及 `WidgetCompactAnimationCoordinator` 的全部帧状态（`FrameCallbacks`、`FrameTargets`、`s_isRenderingSubscribed`、`s_windows10ClockRun`、`s_clockBoostLease`…）都是**静态**的，而 `WidgetManager` 是实例。

- `BackdropSampleInvalidationRequested` 在 `WidgetManager` 构造函数里**按实例覆写**（`WidgetManager.cs:646-647`），`CloseAll` 不清（R18-S3-11）。若将来出现第二个 manager 实例（会话重置、多窗口、测试夹具），后构造的那个会静默劫持前一个的背板失效回调。
- 帧时钟的静态状态使"两个 manager 共享一个帧时钟"成为隐含前提；`Registration.Dispose` 是幂等的（`Coordinator.cs:773-780`），但 `Unregister` 在计数归零时会**无条件**拆掉整条时钟（`:719-734`），即最后一个动画结束会把所有调用方的时钟一起停掉。

契约文档没有描述这层"静态层 vs 实例层"的所有权边界，建议补一节。

### 4.3 z-order 契约文档与实际"延迟层"的失配（两处）

1. §10.2 T3 说"延迟永不丢弃"；实际存在"入队失败 + 代际自增"导致的整批丢弃（R18-S3-01）。文档应改成"延迟会重试直到成功"或明确列出丢弃条件。
2. §4「坑 #7」说 `_trayRaiseBatchGeneration` "每次唤起/确认/回落自增，延迟回调须捕获代际并比对"。实际自增点只有三处：`WidgetManager.TrayAnimation.cs:586`（确认）、`WidgetManager.cs:1716`（`SetAllWidgetsVisibleCoreAsync` hide）、`WidgetManager.cs:2633`（`RestoreRaisedWidgetsToDesktopLayer`）。**"唤起"本身（`RaiseWidgetsFromTrayCoreAsync` 的 `:75-150` 段）不自增**，代际在唤起期间保持不变，因此唤起期间排队的旧代际回调不会被新唤起作废。文档与实现需要对齐（是否遗漏了唤起处的自增，需要设计确认）。

### 4.4 事务快照的字段完整性没有编译期保障

`WidgetGroupMutationSnapshot.MemberState`（`Groups.cs:3661-3736`）手写枚举 18 个字段，`ApplyGroupLayoutToMember`（`:2453-2483`）手写枚举 21 个赋值，两者**没有任何机制保证集合一致** —— R18-S3-03 就是这种漂移的产物（布局投影写了 `ScreenBindingMode`/`BoundScreenId`/`BoundScreenLabel`，快照没跟上）。

建议把"组成员可回滚状态"抽成一个 record，`CaptureGroupLayout` / `ApplyGroupLayoutToMember` / `MemberState.Capture` / `MemberState.Restore` 全部基于同一个 record 的字段做 `with` 投影，这样新增字段时四处同步由类型系统保证。

---

## 5. 统计

### 5.1 立案统计

| 严重度 | 条数 | 编号 |
| --- | --- | --- |
| P0 | 0 | — |
| P1 | 0 | — |
| **P2** | **5** | R18-S3-01 ~ 05 |
| **P3** | **10** | R18-S3-06 ~ 15 |
| 合计 | **15** | |
| 观察项 | 11 | O-S3-01 ~ 11 |

### 5.2 置信度分布

| 置信度 | P2 | P3 | 合计 |
| --- | --- | --- | --- |
| 确定 | 1（R18-S3-02） | 3（07、09、12） | 4 |
| 高 | 3（03、04、05→中/高见条目） | 5（08→中、11、14、15 等） | 见下 |
| 中 | 1（01、05） | 6 | — |

（逐条置信度已在 §2 每条末尾标注；此表仅为汇总，不替代条目内的判断。）

### 5.3 按维度分布

| 维度 | 条数 | 编号 |
| --- | --- | --- |
| 并发 / 生命周期 | 6 | 01、05、08、11、12、13 |
| 状态机一致性（跨 partial） | 4 | 02、03、15、14 |
| 动画 / 帧时钟 | 4 | 04、06、09、10 |
| 资源 | 2 | 11、12（与生命周期重叠计一次） |
| 数据一致性 | 1 | 03 |
| 错误处理 / 静默吞掉 | 2 | 01、08 |

### 5.4 模式扫描命中（126 文件全量，六类）

| 模式 | 命中 | 说明 |
| --- | --- | --- |
| `async void`（显式声明） | 0 | scope 内为 0；**隐式 async void（async lambda 传给 `Action`/`DispatcherQueueHandler`）另有 6 处**，见 R18-S3-01 |
| `Task.Run` | 5 | `WidgetManager.FeatureWidgets.cs`、`WidgetManager.ShowDesktop.cs`、`WidgetManager.Storage.cs`、`WidgetAnimationDisplayTiming.cs`×2 |
| `ConfigureAwait` | 1 | `WidgetManager.ShowDesktop.cs` |
| `lock (` | 35 | `WidgetSurfaceRegistry.cs` 14、`WidgetLayerService.cs` 6、`WidgetGroupSwitchRequestCoordinator.cs` 6、`WidgetSurfaceActivityTracker.cs` 4、`WindowsCompatibilityService.cs` 3、`WidgetAnimationDisplayTiming.cs` 2 |
| `SemaphoreSlim` | 21 | `WidgetSurfaceSwitchGatePool.cs` 9、`WidgetManager.FeatureWidgets.cs` 4、`WidgetManager.cs` 2、`WidgetManager.Groups.cs` 2 等 |
| `CancellationTokenSource` | 6 | `WidgetManager.Groups.cs` 4、`WidgetGroupSwitchRequestCoordinator.cs` 1、`WidgetManager.SurfaceContent.cs` 1 |
| `Interlocked` | 8 | `WidgetCompactAnimationCoordinator.cs` 3、`WidgetLayerService.cs` 2、`WidgetManager.CapsuleArrangement.cs` 1 等 |
| `DispatcherQueue.TryEnqueue` | 5 | 其中 **3 处未检查返回值** |
| `DispatcherQueueTimer` | 23 | 其中 **1 处（组拖拽驻留计时器）从未 Dispose** |
| `Dispose(` | 32 | |
| `Closed` / `Unloaded` | 43 / 0 | 窗口生命周期只挂 `Closed` |
| 裸 `catch {}` | 0 | 但 `catch (Exception)` 143 处，其中多处仅 `App.Log` 后继续 |
| `throw;` | 16 | 重抛点集中在 `Groups.cs` 的事务回滚 |
| `File.Write/Move/Replace/Delete/Copy/ReadAll` | 22 | 与 `Groups.cs` 的持久化回滚相关 |
| `DllImport` / `LibraryImport` | 0 | scope 内无 native interop，Win32 全部经 `Win32Helper` |

### 5.5 未完成事项

- 深读 11,329 行（≥10,000 行下限已满足），但仅覆盖 10 / 126 个文件（7.9%）。
- `WidgetSurfaceRegistry.cs`（14 处 `lock`）、`WidgetManager.FeatureWidgets.cs`（4 个 `SemaphoreSlim`）、`WidgetTopologyLayoutService.cs`（1,777 行）为本轮最大空白，建议后续单独派一路。

---

## 6. 复核命令

> 以下均为**只读**静态命令，可在不构建、不运行的前提下复核本报告的每一条结论。

```powershell
# R18-S3-01：定位所有隐式 async void 调度点
Select-String -Path 'src\DeskBox\Services\WidgetManager*.cs' -Pattern 'TryEnqueue\(async|RunOrDefer\(async' -Context 1,6
# 确认 RunOrDefer 只有 Action 重载
Select-String -Path 'src\DeskBox\Platform\UiDispatch.cs' -Pattern 'public static .*RunOrDefer|public static .*RunAsync'
# 确认全局异常被吞
Select-String -Path 'src\DeskBox\App.xaml.cs' -Pattern 'OnUnhandledException|e\.Handled = true'

# R18-S3-02：直接赋值 vs setter
Select-String -Path 'src\DeskBox\Services\WidgetManager*.cs' -Pattern '_widgetsRaisedFromTray\s*=' -Context 2,2
Select-String -Path 'src\DeskBox\Services\WidgetManager.ZOrder.cs' -Pattern 'private void SetWidgetsRaisedFromTray' -Context 0,30
Select-String -Path 'src\DeskBox\App.xaml.cs' -Pattern 'TrayLayerStateChanged'

# R18-S3-03：快照字段 vs 布局投影字段
Select-String -Path 'src\DeskBox\Services\WidgetManager.Groups.cs' -Pattern 'ScreenBindingMode|BoundScreenId|BoundScreenLabel'
Select-String -Path 'src\DeskBox\Services\WidgetManager.Groups.cs' -Pattern 'private sealed class MemberState' -Context 0,80

# R18-S3-04：领先沿合并
Select-String -Path 'src\DeskBox\Services\WidgetLayerService.cs' -Pattern 'InvalidateBackdropSampleAfterMove|BackdropInvalidationCoalesceMilliseconds' -Context 0,14

# R18-S3-05：抬升循环与租约顺序
Select-String -Path 'src\DeskBox\Services\WidgetManager.ZOrder.cs' -Pattern 'RaiseVisibleWidgetsTemporarily|ActivateAllVisibleWidgetsFromTitle' -Context 0,36

# R18-S3-06 / 09 / 10：动画层
Select-String -Path 'src\DeskBox\Services\WidgetManager.TrayAnimation.cs' -Pattern 'ApplyTrayAnimationGroupOffset' -Context 0,14
Select-String -Path 'src\DeskBox\Services\WidgetCompactAnimationCoordinator.cs' -Pattern 'MaximumConcurrentBoundsTransitions|HasBoundsTransitionCapacity|BeginDeferWindowPos|a small leak is preferred'

# R18-S3-11 / 12：静态回调与计时器
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'BackdropSampleInvalidationRequested|void CloseAll' -Context 2,4
Select-String -Path 'src\DeskBox\Services\WidgetManager.Groups.cs' -Pattern '_groupDragDwellTimer'

# R18-S3-13 / 14 / 15：重试、胶囊、解散
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'LayerRefreshDuringToggleRetryDelayMs' -Context 4,10
Select-String -Path 'src\DeskBox\Services\WidgetManager.CapsuleArrangement.cs' -Pattern '_isApplyingCapsuleArrangement \|\| _capsuleBarDragSession' -Context 2,4
Select-String -Path 'src\DeskBox\Services\WidgetManager.Groups.cs' -Pattern '_widgetGroupMemberInactiveSince'

# 契约测试入口（供交叉核对，本轮未执行）
Get-ChildItem tests\DeskBox.Tests -Filter 'Widget*ContractTests.cs' | Select-Object Name
```

---

## 7. 自评

### 7.1 最值得复核的 3 条

1. **R18-S3-02（`_widgetsRaisedFromTray` 直接赋值）** —— 这是本报告里唯一"**正常路径必现**"的状态不一致：每一次成功的托盘唤起都会让 `TrayLayerStateChanged` 的 false→true 边沿消失。复核成本极低（读 `WidgetManager.TrayAnimation.cs:110-150` 与 `WidgetManager.ZOrder.cs:1848-1876` 两段即可），但需要设计确认：`TrayLayerStateChanged` 的语义到底是"状态改变通知"还是"状态声明通知"？如果订阅方只做显示、且容忍丢失边沿，这条应降级为 P3。
2. **R18-S3-03（快照漏捕屏幕绑定三字段）** —— 影响是"一次失败的拖出/合并之后，widget 的屏幕绑定被悄悄改写并落盘"，属于会持久化的配置污染。复核重点是**确认 `PlaceDetachedMember` 是否真的会在快照存活期内改写这三个字段**（本报告依据 `Groups.cs:2504-2534` 的阅读），以及是否存在我未发现的反向恢复路径。
3. **R18-S3-04（背板失效合并取错边沿）** —— 代码与注释直接矛盾，且注释描述的症状正是该方法存在的理由。复核只需读 `WidgetLayerService.cs:23-59` 四十行。若确认无其它补发路径，这条可以从 P2 升到"用户可见的动画瑕疵"并考虑与 R18-S3-06 合并成一条"托盘动画视觉残留"缺陷。

### 7.2 可能误报 / 需要设计确认的条目

| 编号 | 风险 | 需要确认什么 |
| --- | --- | --- |
| R18-S3-01 | 触发条件（入队被拒 / 调度体内抛出）在真实使用中是否可达，我无法静态证明 | `App.UiDispatcherQueue` 在什么情况下 `TryEnqueue` 返回 false；`NormalizeIdleWidgetZOrder` / `RestoreTemporarilyRaisedWidgetsToDesktopLayerCore` 是否有已知的抛出路径 |
| R18-S3-04 | 可能被其它路径补发失效（例如窗口 `Activated` 或 DWM 自身的重采样） | 是否存在我未读到的 `BackdropSampleInvalidationRequested` 第二触发源（grep 显示该静态属性只有 `WidgetManager.cs:646` 一处赋值、`WidgetLayerService.cs:58` 一处调用，但仍需确认 `ReconcileFrozenBackdropSampleAfterBoundsTransition` 是否也被别的入口调用） |
| R18-S3-05 | 抛出概率取决于 Win32 层，可能永远不触发 | `RaiseTemporarilyFromManager()` 的实现是否有内部 try/catch（本轮未读该实现所在文件） |
| R18-S3-08 | 需要 `SetGroupMemberLoading` 在窗口关闭后抛出非 OCE 异常 | 该方法的实现是否对已关闭窗口做了静默返回 |
| R18-S3-10 | "小泄漏"是否是团队已知并接受的取舍 | 注释已显式承认，可能属于有意设计，此时应降级为观察项 |
| R18-S3-12 | 单例应用下内存影响可忽略 | 是否有其它路径 Dispose 该计时器（本轮 grep `_groupDragDwellTimer` 只见 3 处引用） |
| R18-S3-13 | 依赖 `_isTogglingWidgetsDesktopLayer` 泄漏，而它由 try/finally 保护 | 是否存在 `RaiseWidgetsFromTrayCoreAsync` 永不完成的现实路径 |
| R18-S3-14 | 只有 force 票据被消耗，普通路径可重试 | 胶囊条拖拽会话的典型持续时长与 500ms 一致性延迟的重叠概率 |
| O-S3-01 | 闸门池的 `Remove`/`Get` 身份分裂是否真的可达 | `_widgetGroupSwitchRequests.Cancel(...)` 与 `AcquireManyAsync` 的先后是否在所有路径上排干了在飞切换 |

### 7.3 本轮方法的局限

- 全部结论来自静态阅读，**没有任何运行时证据**（协议禁止）。凡涉及"某条 Win32 调用是否会失败""某个 await 是否会死锁"的判断，都只能给到"机制成立 + 触发条件现实"这一档，无法给到"必然复现"。
- 深读集中在 `WidgetManager` 与 z-order 两层，覆盖了本路最高风险的编排路径，但只占范围的 7.9%（按文件数）。`WidgetSurfaceRegistry`（14 处 `lock`）与 `WidgetManager.FeatureWidgets`（4 个信号量）的锁序问题很可能仍有遗漏。
- 本报告刻意**没有**引用任何既有缺陷编号或历史审查结论（协议要求从零独立判断），因此无法判断上述条目中哪些是已知问题、哪些已被裁定为"有意设计"。
