# Round 20 · S2 段专项审查报告：Widget 管理与窗口会话

- 审查对象：`src/DeskBox/Services/WidgetManager*.cs`（全部 partial）、`WidgetSession*`、`WidgetGroup*`、`WidgetLayoutStore*`、`src/DeskBox/Views/WidgetWindowBase.cs` 及 partial（重点 `WidgetWindowBase.Collapse.cs`）
- 审查方式：**纯静态**（未运行应用、未 build、未 test、未修改任何源码/配置/脚本/测试）
- 基线提交：工作区当前状态（含 R19 整改批：`SaveCheckedAsync` 删除路径、`CloseAll` 停表等）
- 审查日期：2026-10-27
- 关联文档：`AGENTS.md`、`docs/quality/rounds/round-19/ROUND-19-总报告.md`（§3.3/§7）、`docs/quality/rounds/round-19/S2-Widget管理与窗口会话专项审查报告.md`、`docs/quality/defect-ledger.md`（round-17/18/19）、`docs/architecture/[重要勿删]widget_zorder_lifecycle.md`、`docs/architecture/current_architecture.md`

---

## 0 摘要

本段以「状态机不变量 / 异步与订阅生命周期 / 跨显示器与 DPI / 删除与分组的数据原子性」四条主线复核 R19-S2 的 10 条立案与 13 条已排除候选，并按 R19 §7 的空白清单深读 `WidgetManager.FeatureWidgets.cs`（1510 行，R19 未读）与 `WidgetWindowBase.Collapse.cs` 的状态机核心（R19 仅读约 10%）。

**立案 13 条：P0 0 / P1 0 / P2 5 / P3 8。**

三条最值得复核的结论：

1. **`WidgetSessionManager.MarkDesktopResting` / `MarkHidden` 静默清零交互深度**（R19-S2-08，原 P3）——本轮找到了完整的**功能后果链**，因此升为 P2：这两个方法把 `_interactionDepth` 归零却不触发 `InteractionActiveChanged`，而该事件是**显示拓扑门**（`DisplayTopologyGateReason.UserInteraction`）与**交互泄漏看门狗**唯一的状态来源。前者没有任何超时自动开启机制，于是「拖拽中按全局热键隐藏全部格子」这一条常见路径就能让拓扑门永久关闭（后续显示器/DPI/任务栏变化一律不再重排格子）；后者则因 epoch 不复位，可能在下一次真实交互的首个 tick 就把它误判为泄漏并强制清零。
2. **删除路径的用户数据销毁仍早于持久化提交**（R19-S2-01 的部分修复残留）——`RemoveWidgetAsync` 已把 per-widget store 的删除挪到 `SaveCheckedAsync()` 之后（整改已落地、无回归），但 `ApplyWidgetRemovalActionAsync`（回收站 / 移回默认目录）、`DeleteWidgetAssets`、`RemoveMappedWidgetShortcut` 依旧在写盘之前执行。写盘失败时墓碑被保留、store 数据被保留，唯独**用户文件夹已被移进回收站**、图标资产与快捷方式已不可恢复。
3. **`RequestCompactState` 的过渡态比较把反向请求静默丢弃**——它用含过渡态的 `IsCompactBoundsStateActive` 而非 `_targetCollapsed` 做「已是目标」判断，而调用方 `SetSurfaceCollapsed` 已经**先持久化** `IsCollapsed=true` 再去请求窗口状态。于是在「展开动画进行中显示器断开」或「有 flyout 打开 / 交互深度 > 0」时，持久态写的是折叠、窗口实际保持展开，且没有任何重试路径。

其余 P2 两条分别落在**复合保存契约**（`SaveToFileOnlyAsync` 在 layout 半失败时仍提交 settings.json 却返回 `false`，违反其自述的「false = 什么都没落盘」契约）与**折叠动画提交失败路径**（`bounds-failed` 直接宣告状态机完成、不重试几何，展开方向无任何补偿，窗口会永久停在胶囊尺寸）。

---

## 1 覆盖率

### 1.1 范围清单与实测行数

| 文件 | 行数 | 本轮读取 |
| --- | ---: | --- |
| `src/DeskBox/Services/WidgetManager.cs` | 3344 | 1640-1769、2730-2859（260 行）+ 定点 grep |
| `src/DeskBox/Services/WidgetManager.FeatureWidgets.cs` | 1510 | **全文** |
| `src/DeskBox/Services/WidgetManager.Groups.cs` | 3744 | 仅定点（R19 已全文） |
| `src/DeskBox/Services/WidgetManager.ZOrder.cs` | 1907 | 460-579（看门狗）+ 定点 |
| `src/DeskBox/Services/WidgetManager.Storage.cs` | 852 | 未读 |
| `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs` | 1091 | 未读 |
| `src/DeskBox/Services/WidgetManager.MoveAll.cs` | 516 | 252-401 |
| `src/DeskBox/Services/WidgetManager.TrayAnimation.cs` | 690 | 未读（契约见手册 §3.3） |
| `src/DeskBox/Services/WidgetManager.{Surfaces,SurfaceContent,NewWidgetPlacement,CoordinatedMove,ShowDesktop,ScreenHome,QuickLook,Diagnostics,Memory,BulkAppearance,GroupDragPerformance}.cs` | 2066 | 未读 |
| `src/DeskBox/Services/WidgetSessionManager.cs` | 205 | **全文** |
| `src/DeskBox/Services/WidgetLayoutStore.cs` | 309 | **全文** |
| `src/DeskBox/Services/WidgetGroupSettings.cs` | 258 | **全文** |
| `src/DeskBox/Services/WidgetGroupChromePolicy.cs` | 197 | 未读 |
| `src/DeskBox/Services/WidgetGroupOrder.cs` | 99 | **全文** |
| `src/DeskBox/Services/WidgetGroupPersistedTopologyRecovery.cs` | 127 | 未读（R19 已全文） |
| `src/DeskBox/Services/WidgetGroupSwitchRequestCoordinator.cs` | 180 | 未读（R19 已全文） |
| `src/DeskBox/Services/WidgetGroup{FailureProbe,DropHitTestPolicy,SwitchTimeline}.cs` | 142 | 未读 |
| `src/DeskBox/Views/WidgetWindowBase.cs` | 535 | 未读 |
| `src/DeskBox/Views/WidgetWindowBase.Collapse.cs` | 5438 | 1-280、905-1024、3195-3614、3615-4014、4015-4344、4760-5059（1850 行 ≈ 34%） |
| `src/DeskBox/Views/WidgetWindowBase.Grouping.cs` | 725 | 330-449、650-725 |
| `src/DeskBox/Views/WidgetWindowBase.{Bounds,Interaction,Foreground,InputSuppression,CoordinatedMove,Backdrop}.cs` | 3062 | 未读 |
| **本段范围合计** | **27486** | **约 5655 行（20.6%）** |
| 范围外但必需的交叉文件 | | `DisplayTopologyGate.cs`（157，全文）、`WidgetLayoutSettingsSlice.cs`（121，全文）、`SettingsService.cs`（1190-1314、1370-1549）、`App.xaml.cs`（1505-1549）、`DesktopOrganizationTransaction.cs`（262-331）、`WidgetManager.MoveAll.cs`（252-401） |

### 1.2 深读覆盖率（按「状态机文件是否读透」判定）

| 判定 | 文件 | 依据 |
| --- | --- | --- |
| **读透（100%）** | `WidgetSessionManager.cs`、`WidgetLayoutStore.cs`、`WidgetGroupSettings.cs`、`WidgetGroupOrder.cs`、`WidgetManager.FeatureWidgets.cs`、`WidgetLayoutSettingsSlice.cs`、`DisplayTopologyGate.cs` | 全文逐行 |
| **读透状态机主干（≈34%）** | `WidgetWindowBase.Collapse.cs` | 字段区、`SetCollapsedState` 全量、`StartBoundsTransition`、`CollapseAnimationRendering`、`CommitCollapseAnimationBounds`、`CompleteBoundsTransition`、`MoveWindowWithoutPersisting`、`StopCollapseAnimation`、`RaiseForExpandedState` + 三个 lease 方法、`Initialize/CleanupWidgetCollapse`、沉降三档 |
| **未读透** | `WidgetManager.cs`（8%）、`WidgetManager.ZOrder.cs`（6%）、`SettingsService.cs`（8%） | 只读与立案直接相关的函数体；其余依赖 R19 结论与台账 |

### 1.3 方法级覆盖（本段核心状态机）

- `WidgetCompactState` 全枚举（`Collapse.cs:19-31`）与 10 个 `OwnedOneShotDispatcherTimer` 字段（`Collapse.cs:76-84`）已逐一核对生命周期。
- `SetCollapsedState`（`Collapse.cs:3316-3590`）全 275 行逐行读；`DeferCompactExpansionUntilReady` / `HandlePendingCompactExpansionDeadline` / `ResumePendingCompactExpansion` / `CancelPendingCompactExpansion`（`Collapse.cs:3609-3742`）全读。
- `StartBoundsTransition`（`3744-3893`）、`CompleteBoundsTransitionAfterTimeout`（`3895-3911`）、`CollapseAnimationRendering`（`3923-4017`）、`RecordCollapseAnimationTickCadence`（`4023-4063`）、`CommitCollapseAnimationBounds`（`4065-4117`）、`CompleteBoundsTransition`（`4125-4200`）全读。
- `MoveWindowWithoutPersisting`（`4773-4846`）、`StopCollapseAnimation`（`4848-4875`）、`RaiseForExpandedState`（`4919-5002`）、`Acquire/ReleaseExpandedWidgetLayerLease`（`5004-5019`）、`ReconcileStaleExpandedWidgetLayerLease`（`5028-5043`）、`HoldExpandedPeerLayerLease`（`5045-5057`）全读。
- `InitializeWidgetCollapse`（`912-952`）/ `CleanupWidgetCollapse`（`954-1003`）全读并做订阅对称性比对（24 个订阅 = 21 个 `WidgetShellControl` 事件 + 3 个服务事件，**完全对称退订**）。
- `WidgetSessionManager` 全部 12 个成员、`DisplayTopologyGate` 全部 13 个成员、`WidgetLayoutStore` 全部 9 个成员全读。

### 1.4 未覆盖空白（明确声明）

1. **`WidgetManager.CapsuleArrangement.cs`（1091 行）全文未读**——胶囊栏排列一致性、`ApplyCapsuleArrangementIfChanged` 的静默丢弃（R18-S3-14）未做独立复核，仅沿用台账。
2. **`WidgetManager.Storage.cs`（852 行）全文未读**——拓扑快照/迁移路径的墓碑与 `WidgetTopologyLayouts` 一致性未复核。
3. **`WidgetWindowBase.Collapse.cs` 剩余 66%**：`RunCompactExpansionWarmupAsync`/`TryRunCompactExpansionWarmupSlice`（1052-1426）、悬停恢复探针（1682-2127）、指针/拖拽会话（2431-3016）、展开锚点解算（3017-3198）、`PersistCompletedWidgetResize`/`CompleteExpandedWidgetDrag`（4239-4760）、`ScheduleExpandedLayerRestoreAfterFrameCommit` 与 `CancelDeferredExpandedLayerRestore`（5059-5438）**未逐行读**。其中 `_compactLayerRestoreFallbackTimer` 的取消路径本轮**未验证**（假设由 `CancelDeferredExpandedLayerRestore()` 覆盖，见 §3 观察项 O-4）。
4. **多显示器/DPI 专项**：`WidgetPositioningService.ResolveBoundsForCurrentTopology`、`WidgetTopologyLayoutService`（1500+ 行）属 S3/S4 段，本段只核对了调用契约，未复核解算数学。
5. **`WidgetWindowBase.cs`（535 行）与 `Bounds.cs`/`Interaction.cs`/`Foreground.cs` 未读**——`IsApplyingBounds`、`RestsCollapsed`、`Begin/ReleaseInteractionLayer` 的实现体未验证，本段对它们的判断均基于调用点契约。
6. **实机验证缺口**：R20-S2-01 的两个触发器（拓扑门永久关闭、看门狗 epoch 失效）需要「拖拽中触发隐藏全部」实机复现；R20-S2-03 需要「展开动画中拔掉显示器」实机复现。本轮为纯静态，**未实机验证**。

---

## 2 缺陷清单

### R20-S2-01 · P2 · 交互深度被静默清零，导致显示拓扑门永久关闭与看门狗 epoch 失效

**复核确认（延续 R19-S2-08，级别 P3 → P2）**

- 位点：
  - `src/DeskBox/Services/WidgetSessionManager.cs:81-86`（`MarkDesktopResting`）、`:99-104`（`MarkHidden`）——只做 `_interactionDepth = 0; ClearPostResetSwallowTracking(); SetState(...)`，**不调用 `OnInteractionDepthChanged()`**；对照 `ForceResetInteractions`（`:66-79`）与 `ReconcilePostResetDepth`（`:165-185`）都调用了。
  - `src/DeskBox/App.xaml.cs:1516-1532`——`InteractionActiveChanged` 的订阅者，`IsInteractionActive` 为真 `Gate.Close(DisplayTopologyGateReason.UserInteraction)`，为假 `Gate.Open(...)`；这是全仓**唯一**开关该 reason 的位置（`grep -n "UserInteraction" src/DeskBox` 仅此 2 处）。
  - `src/DeskBox/Services/DisplayTopologyGate.cs:51-69`（`Close`/`Open` 只增删 `HashSet`）、`:40`（`IsClosed => _closedReasons.Count > 0`）——**除 `RemovalGrace` 外没有任何超时自动开启**；门关闭期间 coordinator 只记录签名、不执行 restore、不消耗重试预算（类注释 `:3-6`）。
  - `src/DeskBox/Services/WidgetManager.ZOrder.cs:496-507`（`EnsureInteractionLeakWatchdogArmed`：`if (!IsRunning) { _interactionLeakObservedUtc = DateTime.UtcNow; Start(); }`——**已运行时不复位 epoch**）、`:509-518`（`StopInteractionLeakWatchdog`，全仓唯一停止点）、`:520-525`（tick 首行 `!IsInteractionActive` 直接 return，**不刷新 epoch**）。
  - 触发点：`src/DeskBox/Services/WidgetManager.cs:1714`（`MarkHidden("set-all-hidden")`，位于托盘隐藏批处理内，可由全局热键/托盘点击在拖拽进行中触发）；另 `:1095`、`:1662`、`:2818`、`WidgetManager.ZOrder.cs:1868`、`:1872`。

**机理（两条后果，均已逐行验证）**

1. **拓扑门永久关闭**：拖拽/胶囊排列进行中（`_interactionDepth > 0`）触发「隐藏全部格子」→ `MarkHidden` 把深度静默归零 → `Open(UserInteraction)` 永不发生 → 之后任何显示器热插拔、分辨率/DPI/任务栏变化的 `RestoreWidgetPositionsAsync` 都被门挡住（`WidgetManager.cs:1759-1764` 还有第二道 `IsInteractionActive` 早退，但此处深度已为 0，第二道不生效，真正挡住的是门）。恢复只能靠下一次 `Begin/EndInteraction` 配对，而用户完全不知道发生了什么。
2. **看门狗 epoch 失效**：`StopInteractionLeakWatchdog` 不被调用 → `_interactionLeakWatchdog` 每 2 s 空转，且 `_interactionLeakObservedUtc` 停在旧值。下一次真实交互 `BeginInteraction` → `EnsureInteractionLeakWatchdogArmed` 因 `IsRunning == true` **不复位 epoch** → 若首个 tick 时前台不是 DeskBox/任务栏/原生菜单回合（非激活窗口上的胶囊拖拽完全符合），`elapsed` 立刻超过 10 s（固定层 20 s）阈值 → `ForceResetInteractions("interaction-leak-watchdog")` 把**真实**交互深度清零 → 拖拽中途层级回落被放行（手册 §6 坑#4 描述的反向故障）。

**为何不是 R19-S2-08 的重复**：R19 只记录「不调 `OnInteractionDepthChanged()`」这一事实，未追踪订阅者；本轮补齐了两个订阅者的实现，并证明「静默清零」在拓扑门（无超时）与看门狗（epoch 不复位）两处各产生一个功能性后果。R19 已排除候选 E5 只声明「`MarkDesktopResting` 不清 `_forceResetInteractionsUtc` 是设计意图 + `ReconcilePostResetDepth` 自愈」，与本文的两条后果无关，故不构成推翻。

**建议**：`MarkDesktopResting`/`MarkHidden` 在清零前判断 `_interactionDepth > 0` 并调用 `OnInteractionDepthChanged()`（等价于复用 `ForceResetInteractions` 的清理段）；或给 `DisplayTopologyGateReason.UserInteraction` 加一个与 `RemovalGrace` 同构的兜底超时。

---

### R20-S2-02 · P2 · 删除路径的用户数据销毁仍早于持久化提交

**复核确认（延续 R19-S2-01 的部分修复）**

- 位点：`src/DeskBox/Services/WidgetManager.cs`
  - `:2194-2197` `await ApplyWidgetRemovalActionAsync(config, folderCleanupApplicable ? removalAction : WidgetRemovalAction.RemoveWidgetOnly, ownerWindowHandle)`——**回收站 / 移回默认目录**，不可逆的用户数据操作；
  - `:2231` `RemoveMappedWidgetShortcut(config)`、`:2234` `WidgetTitleIconAssetStore.Current.DeleteWidgetAssets(config.Id)`；
  - `:2283-2289` `if (!await _settingsService.SaveCheckedAsync()) { Log("...could not be persisted (settings write failed); keeping per-widget data"); persistFailed = true; return; }`；
  - `:2309-2312` `finally { if (!persistFailed) _deletedWidgetIds.Remove(widgetId); }`。

**已验证的整改部分（无回归）**：per-widget store 的删除（Glance `:2293` / Todo `:2297`）确实被挪到 `SaveCheckedAsync()` 成功之后，`persistFailed` 在 `try` 之前声明、失败时保留内存墓碑——R19-S2-01 的主诉求已落地。

**残留缺陷**：写盘失败时，函数按设计「保留 per-widget 数据」，但**此前已经完成的副作用无法回滚**：用户文件夹在回收站里、图标资产文件已删、映射快捷方式已删。而磁盘上的 `widget-layout.json`/`settings.json` 仍是**未删除**状态（`RemoveWidgetImmediate` 只改内存），因此下次启动该 config 会复活为一个「图标丢失 + 快捷方式消失 + 目标文件夹不存在」的裸格；用户看到的不是「删除失败」，而是一个坏掉的格子。若用户随后清空回收站，文件夹即永久丢失。

**定级理由**：触发需要写盘失败（磁盘满 / AV 占用 / 布局文件 schema 更新导致的 `CanWrite == false`，见 R20-S2-04），属特定条件；后果为可恢复不一致（可从回收站还原）+ 静默失败。故 P2 而非 P1。

**建议**：把 `ApplyWidgetRemovalActionAsync` 与资产/快捷方式删除整体后移到 `SaveCheckedAsync()` 成功之后；或在失败时补一条显式的「已移入回收站」用户提示。

---

### R20-S2-03 · P2 · `RequestCompactState` 用过渡态比较丢弃反向请求，持久态与窗口实际态分叉

- 位点：
  - `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:3306-3314`
    ```csharp
    public void RequestCompactState(bool collapsed, bool animate)
    {
        if (collapsed == IsCompactBoundsStateActive) { return; }   // ← 用含过渡态的属性
        SetCollapsedState(collapsed, persistManualState: false, animate: animate);
    }
    ```
    `IsCompactBoundsStateActive => IsWidgetCollapsedBoundsActive || _targetCollapsed`（`:255-256`）。
  - `src/DeskBox/Services/WidgetManager.MoveAll.cs:342-367`（`SetSurfaceCollapsed` 先写 `group.IsCollapsed` / `config.IsCollapsed` / 全组成员 `IsCollapsed` 并 `UpdateWidget`）、`:389`（`window.RequestCompactState(collapsed, animate: false)`）、`:282-292`（标记仍在且主屏仍离线时 `continue`，**不重试**）。
  - `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:3328-3333`（`SetCollapsedState` 的守卫：`collapsed && !allowDuringInteraction && (_isBoundsInteractionActive || _compactInteractionDepth > 0 || HasBlockingFlyoutOpen())` → 直接 return；`RequestCompactState` 未传 `allowDuringInteraction`）。

**两条独立的丢弃路径**

1. **过渡态误判**：展开动画进行中 `_targetCollapsed == false` 而 `IsWidgetCollapsedBoundsActive == true`；此时请求 `collapsed: true` → `true == IsCompactBoundsStateActive(true)` → 提前返回，折叠请求被**静默丢弃**，窗口最终停在展开态。
2. **交互守卫**：拖拽/缩放进行中（`_isBoundsInteractionActive`）或组选择 flyout 打开（`HasBlockingFlyoutOpen()`）或 `_compactInteractionDepth > 0` 时，`SetCollapsedState` 直接 return。

两条路径都发生在 `SetSurfaceCollapsed` **已经持久化** `IsCollapsed = true` 之后，因此持久层说「折叠」、窗口说「展开」。`ApplyDisconnectCollapsePolicy`（`MoveAll.cs:254-300`）在后续每次拓扑激活时，因 `marker` 仍非空且主屏仍离线而 `continue`（`:282-292`），**没有任何补做折叠的路径**；只有用户手动折叠/展开才会经 `ClearDisconnectCollapseMarker`（`Collapse.cs:3425`）收敛。

**用户可见症状**：「显示器断开时 = 收起为胶囊」设置下，若断开瞬间正在拖动某个格子、或组选择器 flyout 处于打开状态，该格子/组不会被收成胶囊，而是保持展开并被搬到剩余显示器，长期占据屏幕。

**建议**：`RequestCompactState` 改用 `_targetCollapsed` 比较；并在 `SetCollapsedState` 被守卫拒绝时登记一个「待补做」请求（或在 `ApplyDisconnectCollapsePolicy` 里对 marker 非空且仍离线的 surface 重新下发一次窗口状态）。

---

### R20-S2-04 · P2 · 复合保存在 layout 半失败时仍提交 settings.json，违反「false = 什么都没落盘」契约

- 位点：`src/DeskBox/Services/SettingsService.cs:1190-1320`
  - `:1240-1263` 仅当 `Layout.IsAuthoritative && _widgetLayoutMerged` 时写 layout；`!Layout.CanWrite` 分支置 `layoutSaved = false`（`:1255-1262`）。
  - `:1268` `bool stripLayoutKeys = Layout.IsAuthoritative && _widgetLayoutMerged && layoutSaved;`
  - `:1271-1274` **无条件**执行 `ResilientJsonStore.SaveAsync(_settingsPath, ...)`——即 layout 失败后 settings.json 仍然被提交（保留 layout 键）。
  - `:1277-1279` 自述契约：「The two stores cannot commit atomically, so callers treat a false result as "nothing persisted".」
  - `:1299-1310` `if (!layoutSaved)` → 构造 `SettingsPersistenceFailure("save", layoutFailureReason, ...)` 并返回 false。

**缺陷**：该路径下 settings.json **已经成功提交**，方法却返回 `false`，且注释明确把 `false` 定义为「什么都没落盘」。所有按该契约回滚的调用方都会与磁盘分叉。

**已定位的具体受害点**：`src/DeskBox/Services/WidgetManager.cs:2283-2289`（R20-S2-02 的同一函数）——`SaveCheckedAsync()` 返回 false 时保留内存墓碑、跳过 `GlanceWidgetStore.DeleteForWidgetAsync` / `TodoWidgetStore.DeleteForWidgetAsync`，但磁盘上的 settings.json 已包含 `Widgets.RemoveAll` 的结果与持久墓碑（`SettingsService.cs:1754-1779` 的 `RemoveWidgetImmediate` 会写入 `DeletedWidgetIds`）→ 重启后 widget 已消失，而它的 Todo/Glance 数据文件成为**永久孤儿**，再无任何清理入口。

**触发条件**：`WidgetLayoutStore.CanWrite == false`（`widget-layout.json` 被更新版本的构建写过，用户降级）或 layout 临时文件写入异常。前者是**可稳定复现**的降级场景。

**建议**：在 `layoutSaved == false` 但 settings 已提交时，把 `SettingsPersistenceFailure` 的语义从「save 失败」细化为「layout 未持久化」，并让 `SaveCheckedAsync` 的布尔契约只表达「settings.json 是否提交」；或者把 layout 写入失败做成硬失败（连 settings 一起不提交）。

---

### R20-S2-05 · P2 · 折叠动画提交失败后宣告完成且不重试几何，展开方向无补偿

- 位点：`src/DeskBox/Views/WidgetWindowBase.Collapse.cs`
  - `:4092-4104` `OnCommitFailed()`：`StopCollapseAnimation(cancelShellTransition: false, completeMetrics: false); App.Log("[Compact] Bounds submission failed generation="); FinishBoundsTransition(_targetCollapsed, generation, "bounds-failed");`
  - `:4125-4200` `CompleteBoundsTransition`：代际与方向检查通过后无条件 `IsWidgetCollapsedBoundsActive = collapsed; _compactState = ...; WidgetShellControl.CompleteCompactTransition(collapsed, ...)`。
  - `:3275-3286` `EnsureCurrentCompactBounds` 的守卫首行即 `! _targetCollapsed` → **只在折叠方向生效**。
  - `:4788-4814` / `:4822-4833`：`SetWindowPos` 失败时回退 `AppWindow.MoveAndResize(bounds)`；若两者都失败，`committed` 不被调用而 `commitFailed` 被调用（`:4835-4840` 的 catch 分支），`MoveWindowWithoutPersisting` 还会**重新抛出**。

**缺陷**：提交失败时窗口停在动画中途的几何，但状态机立刻切到终态（`IsWidgetCollapsedBoundsActive = collapsed`、`_compactState` = `Collapsed`/`Expanded*`），shell 也按终态完成过渡。此后：

- 折叠方向：`EnsureCurrentCompactBounds` 与三档沉降（`:3252-3273`）会把窗口拉回胶囊尺寸，**自愈**；
- 展开方向：`_targetCollapsed == false` → 沉降守卫直接返回，**没有任何补偿路径**。窗口会永久停在「胶囊大小 + 已展开的视觉状态」的撕裂态，直到用户手动拖拽/缩放或再次折叠-展开。

此外 `catch` 分支里 `commitFailed?.Invoke()` 之后 `throw;`，异常会沿 `CommitCollapseAnimationBounds` → `CollapseAnimationRendering`（协调器的每帧回调）逃逸；`CollapseAnimationRendering` 本身没有 try/catch，异常将落到 `WidgetCompactAnimationCoordinator` 的注册回调上（该协调器实现属范围外，本轮未验证是否有兜底）。

**置信度**：机理为**高**（代码路径确定）；触发概率为**中低**（需要 `SetWindowPos` 与 `AppWindow.MoveAndResize` 双双失败，通常是窗口句柄已失效或桌面切换瞬间）。故定 P2 而非 P1。

---

### R20-S2-06 · P3 · `OnCompactVisualStateChanged` 早于 `_compactState` 赋值，同态分支重复回调

- 位点：`src/DeskBox/Views/WidgetWindowBase.Collapse.cs:3491-3494`
  ```csharp
  _targetCollapsed = collapsed;
  OnCompactVisualStateChanged(collapsed);                     // ← 回调时 _compactState 仍是旧值
  _compactState = collapsed ? WidgetCompactState.Collapsing : WidgetCompactState.Expanding;
  UpdateCompactViewState();
  ```
  对照 `ApplyCollapsedStateImmediately`（`:3204-3209`）与 `CompleteBoundsTransition`（`:4140-4153`）都是**先置状态再回调**。
- 影响：派生窗口/内容面在回调里读 `CurrentCompactViewState`（`:260`）会拿到 `Expanded`/`Collapsed` 而非 `Collapsing`/`Expanding`，与另外两条路径的语义不一致。
- 附带：同态分支 `:3439-3489` 在 `collapsed == _targetCollapsed && !_isCollapseAnimationRendering` 时会重复执行 `WidgetShellControl.SetCollapsed(...)`（`:3466`）与 `OnCompactVisualStateChanged(collapsed)`（`:3467`），而此前的 `:3419-3429` 可能刚刚写过 `Config.IsCollapsed` 并 `SaveDebounced`——即「无状态变化的请求」会触发一次完整的视觉回调与一次持久化。

---

### R20-S2-07 · P3 · `MoveWindowWithoutPersisting` 用单槽位字段承载逐帧回调，排队路径可丢弃先前回调

- 位点：`src/DeskBox/Views/WidgetWindowBase.Collapse.cs:4793-4814`
  ```csharp
  _pendingBoundsMoveFallbackBounds = bounds;
  _pendingBoundsCommitCallbacks = (committed, commitFailed);
  if (WidgetCompactAnimationCoordinator.TryQueueBoundsMove(HWnd, bounds, flags,
          beforeCommit: _beginApplyingBoundsCallback ??= () => IsApplyingBounds = true,
          afterCommit: _endApplyingBoundsCallback ??= success => { ... _pendingBoundsCommitCallbacks ... },
          fallback: _pendingBoundsMoveFallbackCallback ??= () => AppWindow.MoveAndResize(_pendingBoundsMoveFallbackBounds)))
  { return; }
  ```
- 缺陷：协调器把多次请求合并成一次提交时，字段只保留**最后一次**写入的回调对；先前那次调用的 `committed`/`commitFailed` 被静默丢弃。对 `CommitCollapseAnimationBounds` 而言，被丢弃的可能正是带 `completed = () => FinishBoundsTransition(...)` 的那一次（看门狗路径 `:3906-3910` 与最后一帧路径 `:4012-4016` 都带 `completed`），结果是过渡完成回调不执行、`CompleteBoundsTransition` 永不运行，只能等看门狗超时兜底（而看门狗在 `StopCollapseAnimation` 时已被取消，`:4850`）。
- 置信度：**中**（取决于 `WidgetCompactAnimationCoordinator.TryQueueBoundsMove` 是否合并排队请求，该实现属范围外未读）。按「推断」标注，降为 P3。

---

### R20-S2-08 · P3 · `CleanupWidgetCollapse` 不清 `_compactExpansionReadyCallbacks`

- 位点：`src/DeskBox/Views/WidgetWindowBase.Collapse.cs:954-1003`（清理序列）对照 `:90` `private readonly List<Action> _compactExpansionReadyCallbacks = [];` 与 `:1445-1465`（`RunAfterCompactExpansionReady`）。
- 缺陷：窗口关闭后列表仍持有调用方闭包（通常捕获内容面/视图模型），直到对象整体被回收；`CleanupWidgetCollapse` 同时取消了 `_compactExpansionReadyCallbackDeadlineTimer`（`:971`），因此这些回调**永远不会被执行也不会被释放**，属纯泄漏。
- 其余 9 个定时器与 24 个事件订阅的清理是**对称**的（`:964-999` 与 `:920-943` 逐项对应），已核对无遗漏——故仅此一条。

---

### R20-S2-09 · P3 · `WidgetLayoutStore.SaveAsync` 公开且不检查 `CanWrite`

- 位点：`src/DeskBox/Services/WidgetLayoutStore.cs:206-207`（`public Task SaveAsync(Func<string, Task> writeTempFileAsync) => ResilientJsonStore.SaveAsync(...)`）对照 `:214-239`（`SaveCheckedAsync` 首行即 `if (!CanWrite) { ...; return false; }`）。
- 现状：全仓唯一调用点是 `SaveCheckedAsync`（`grep -n "SaveAsync(Func<string, Task>" src/DeskBox/Services/WidgetLayoutStore.cs`），故**当前无误用**；但 `public` 的未守护变体一旦被新调用点使用，就会把「更新 schema 的 `widget-layout.json` 永不被旧构建覆盖」这条不可逆保护旁路掉。同族的 `SyncStateStore` / `SyncRevisionsStore` 以注释引用了同一立场（`SyncStateStore.cs:94`、`SyncRevisionsStore.cs:97`）。
- 建议：把 `SaveAsync` 降为 `private`，或在其首行复用 `CanWrite` 守卫。

---

### R20-S2-10 · P3 · FeatureWidgets 两处清理路径在锁外改 `Settings.Widgets` 且不删 per-widget store

- 位点：`src/DeskBox/Services/WidgetManager.FeatureWidgets.cs`
  - `:881-917` `RepairLegacyContentFeatureFileShells`：`:906` `Settings.Widgets.Remove(shell)`、`:907-910` `Settings.DeletedWidgetIds.Add(shell.Id)`，全部在 `SettingsService._lock` 之外，且**不更新内存 `_deletedWidgetIds`**，末尾 `:915` `SaveDebounced()`。
  - `:937-963` `DeduplicateFeatureWidgets`：`:958` `Settings.Widgets.RemoveAll(w => w.Id == id)`、`:959` `Settings.DeletedWidgetIds.Add(id)`，同样锁外；且**不删除对应的 per-widget store、不关闭已打开的窗口**——对照 `ResetFeatureWidgetAsync` 的 duplicate 分支（`:1153-1170`）会显式 `Glance/Todo DeleteForWidgetAsync`。
- 归属：DEF-070 家族的已知残留（台账已挂账 `FeatureWidgets.cs:707,709,759-760,890`），本段新增 `:906-910`、`:958-959` 两个位点。
- 后果：`DeduplicateFeatureWidgets` 删掉的重复 FeatureWidget 若曾打开过窗口，窗口仍在 `_contentWidgets` 里且其 `Config` 已不在 `Widgets` 列表（`UpdateWidget` 会因持久墓碑 `:1648-1651` 早退，任何后续写回被静默丢弃）→ 该窗口成为不可持久化、不可被管理面发现的孤儿，直到进程退出；其 Todo/Glance 数据文件永久残留。

---

### R20-S2-11 · P3 · `HideAndCloseFeatureWidgetAsync` 名为 Async 实为 void 且只关第一个窗口；三条启停路径绕过更新锁

- 位点：`src/DeskBox/Services/WidgetManager.FeatureWidgets.cs`
  - `:1467-1474` `private void HideAndCloseFeatureWidgetAsync(WidgetKind kind)` —— 名称带 `Async` 但返回 `void`，内部只关 `GetFeatureWidget(kind)` 返回的**第一个**窗口（`:971-975` 为 `_contentWidgets.Values.FirstOrDefault(...)`）。对 Glance 这类多实例 kind（`:450-460`）会漏关其余实例。
  - `:1010-1051` `SetFeatureWidgetEnabledAsync`：QuickCapture / Search / Todo 三条分支直接调各自 settings 对象的 `SetEnabledAsync`，**绕过 `_featureWidgetUpdateLocks`**（`:37-40`），而 `ApplyQuickCaptureWindowStateAsync` / `ApplySearchWindowStateAsync`（`:1053-1089`）依赖该 gate 的 latest-wins 语义。

---

### R20-S2-12 · P3 · `CloseFeatureWidgetInstance` 非 UI 线程丢弃 Task 并空 catch

- 位点：`src/DeskBox/Services/WidgetManager.FeatureWidgets.cs:1476-1508`
  - `:1478-1481` 非 UI 线程时 `_ = RunOnUiThreadAsync(...)` 丢弃 Task（fault 不可观测）；
  - `:1500-1506` `try { window.CloseWindow(); } catch { }` 空 catch；
  - `:1497` `window.Config.IsVisible = false` 在关闭失败时也会留在内存里，与磁盘状态分叉。

---

### R20-S2-13 · P3 · `InteractionActiveChanged` 的匿名订阅永不退订

- 位点：`src/DeskBox/App.xaml.cs:1516-1532` 使用匿名 lambda 订阅 `WidgetManager.SessionManager.InteractionActiveChanged`，无保存委托引用、无退订点；`WidgetManager.CloseAll`（`:2765-2819`）只退订自己的 `OnSessionInteractionActiveChanged`（`:2776`）。
- 后果：关机后若事件再触发，lambda 会访问 `_displayTopologyTransitionCoordinator?.Gate`（有 null 守卫，故不崩），但订阅关系本身永不解绑——与 R19-S2 观察项「Closed lambda 从不退订」同族。
- 定级：P3（当前无害，属一致性/可维护性）。

---

## 3 观察项

- **O-1 组选择器 flyout 的交互租约依赖 `Closed` 事件**：`WidgetWindowBase.Grouping.cs:704-724` 用 `_groupPickerInteractionOpen` + `BeginInteractionLayer("widget-group-picker")` / `ReleaseInteractionLayer(...)` 配对。若 flyout 打开时窗口被隐藏或销毁而 `Closed` 未派发，租约将泄漏，只能靠看门狗（`WidgetManager.ZOrder.cs:520-569`）在 10 s（固定层 20 s）后强制复位。未找到隐藏路径上的显式 `ReleaseInteractionLayer` 兜底。
- **O-2 `WidgetGroupSettings.Normalize` 不做墓碑剪枝**：`:97-102` 只把墓碑用于过滤 `validWidgetIds`，不清理 `DeletedWidgetIds` 自身。设计上由 SettingsService 的语义规范化负责（`WidgetLayoutStore.cs:273-278` 注释亦如此声明），但两处职责边界未在代码里强约束。
- **O-3 `_suppressClosedVisibilityPersistence` 只增不减**：`WidgetManager.cs:2785-2788` 在 `CloseAll` 里对每个 widget 执行 `Add`，无任何移除点（R19-S2-03 复核确认）。R19 已排除候选 E4 论证「唯一调用点是关机」，故维持 P3 语义债而非立案。
- **O-4 `_compactLayerRestoreFallbackTimer` 的取消路径未验证**：`CleanupWidgetCollapse`（`Collapse.cs:954-1003`）显式取消了 6 个定时器、经 `CancelPendingCompactExpansion()` 覆盖第 7 个、经 `CancelTimer(ref _compactExpansionReadyCallbackDeadlineTimer)` 覆盖第 8 个，第 9 个（`_compactLayerRestoreFallbackTimer`，`:84`）**假定**由 `CancelDeferredExpandedLayerRestore()`（`:972`）覆盖。该方法位于本轮未读的文件尾部区间，**未验证**。
- **O-5 同态 `SetCollapsedState` 会重写持久态**：`Collapse.cs:3419-3429` 在 `Config.IsCollapsed != collapsed` 时写盘并 `SynchronizeWidgetGroupLayout()`，即使后续走同态分支（`:3439-3489`）不做任何几何变化——会产生一次无意义的 debounce 保存。
- **O-6 `Settings` 活对象锁外原位写（R19-S2-02 复核确认）**：本段新增位点 `WidgetManager.MoveAll.cs:348-367`（`SetSurfaceCollapsed` 直接写 `group.IsCollapsed` / `member.IsCollapsed` / `DisconnectCollapsedForScreenId`）、`:309-340`（`ClearDisconnectCollapseMarker`）；与 `SettingsService.WriteSettingsTempFileAsync`（`:1370-1423`）的 `lock (_lock)` 序列化快照并发。台账已挂账，本段不重复立案。
- **O-7 `WidgetGroupOrder.MoveAndSaveAsync` 的失败回滚不重发保存**：`WidgetGroupOrder.cs:23-33` 在 `save()` 返回 false 时原位恢复 `MemberIds` 但不落盘；若此前已有一次成功的 debounce 排队，恢复后的顺序可能被随后写盘覆盖。属「回滚不彻底」的弱一致问题。
- **O-8 `WidgetGroupSettings.Normalize` 的 O(N×M) 成员查找**：`:165-174` 与 `:167-168` 对每个成员做一次 `settings.Widgets.FirstOrDefault`；8 组 × 8 成员 × N widgets，在 N 较大时是启动路径上的可观开销（纯性能观察，非缺陷）。

---

## 4 契约与架构隐患 + 已排除候选

### 4.1 与 `[重要勿删]widget_zorder_lifecycle.md` 的一致性

| 手册条款 | 代码现状 | 判定 |
| --- | --- | --- |
| §1 三层级模式；`UsesDesktopPinnedMode()` 分支遍布所有 Z-order 原语 | `Collapse.cs:4957-4994`（`RaiseForExpandedState` 的 pinned 浮起/rebed 分支）与手册一致 | 一致 |
| §2 组抬升从不访问 topmost 带 | 本段读到的 `RaiseForExpandedState` 只调 `TryBringAbovePeerWidgetsAtDesktopLayer` / `BringAbovePeerWidgets` / `TryBringAbovePeerWidgetsBehindForeground`，未触碰 topmost | 一致 |
| §6 坑#3 `SetForegroundWindow` 静默失败必须检查返回值 | `Collapse.cs:4936-4994` 的所有层级调用都检查了布尔返回值并分别记不同日志标记 | 一致 |
| §6 坑#4 交互深度泄漏 → 看门狗兜底 | **不一致**：`MarkHidden`/`MarkDesktopResting` 清零深度但不通知，看门狗的 arm/disarm 与 epoch 都挂在该通知上（R20-S2-01） | **失同步（立案）** |
| §10.1 看门狗 epoch 语义 | `EnsureInteractionLeakWatchdogArmed` 在 `IsRunning` 时不复位 `_interactionLeakObservedUtc`（`ZOrder.cs:502-506`），与「每次新交互重新计时」的隐含前提冲突 | **失同步（R20-S2-01 后果 2）** |
| §4.4 `NormalizeIdleWidgetZOrder` 只能 peer-only | 本段未涉及该函数体（`WidgetManager.ZOrder.cs` 仅读 460-579） | 未验证 |
| §7.2 关键日志标记 | 本轮新增发现的日志点：`[WidgetSession] stale end swallowed post force-reset`、`[TrayBatch] Interaction watchdog reset`、`[Compact] Bounds submission failed`、`[WidgetLayout] Refusing to overwrite a schema` 均已在手册或代码中存在 | 一致 |

### 4.2 与 `current_architecture.md` 的一致性

本轮未全文读 `current_architecture.md`（655 行，R19 已读）。仅按 `AGENTS.md` 的边界条款核对：FeatureWidget 走 `WidgetKind -> WidgetRegistry -> WidgetContentDescriptor -> WidgetContentFactory -> IWidgetContent -> ContentWidgetWindow -> WidgetManager` 的统一宿主路径——`WidgetManager.FeatureWidgets.cs:396-448`（`CreateSingletonContentFeatureWidgetAsync`）确实只经 `CreateContentWidgetFromConfigAsync` 建窗，未出现 legacy `WidgetWindow`/`QuickCaptureWidgetWindow`，**边界合规**。

### 4.3 跨段共性

- **C-1′（异步副作用挂同步生命周期契约）**：本段新增两例——`RequestCompactState`（同步 API 承载异步动画状态机，R20-S2-03）与 `HideAndCloseFeatureWidgetAsync`（`void` 签名承载窗口关闭，R20-S2-11）。
- **C-4（「成功」语义被传输层污染）**：R20-S2-04 是 C-4 在复合保存层的新实例（`false` 同时表示「settings 未提交」和「layout 未提交」，调用方无法区分）。

### 4.4 已排除候选（含推翻依据）

| # | 候选 | 推翻依据 |
| --- | --- | --- |
| E-1 | `WidgetWindowBase.Grouping.cs` 的 5 个 `async void` 处理器会把异常逃逸到全局 | `:341-370`、`:372-387`、`:389-449`、`:657-687`、`:689-702` 全部包在 `try/catch`（`finally` 里还有 `NotifyGroupMemberInvocationCompleted` / `e.Complete(succeeded)`）——**不成立** |
| E-2 | `WidgetLayoutSettingsSlice.CopyFrom` 采纳时漏复制字段 | `WidgetLayoutSettingsSlice.cs:101-120` 逐字段复制全部 15 个成员（对照 `:12-119` 的成员清单）——**不成立** |
| E-3 | `WidgetLayoutStore.NormalizeStructure` 漏补某些集合成员 | `WidgetLayoutSettingsSlice` 只有 5 个集合成员（`:12`/`:15`/`:22`/`:29`/`:73`），`NormalizeStructure`（`WidgetLayoutStore.cs:279-308`）恰好覆盖这 5 个——**不成立** |
| E-4 | `WidgetLayoutStore.SaveAsync` 绕过 `CanWrite` 导致更新 schema 的文件被覆盖 | 全仓唯一调用点是 `SaveCheckedAsync`（`WidgetLayoutStore.cs:230`）；`SettingsService.cs:1250-1252` 先判 `Layout.CanWrite` 再调 `SaveCheckedAsync`。**当前不可达**，仅保留 R20-S2-09 的可误用面——**候选撤销** |
| E-5 | `WidgetGroupSettings.Normalize` 的成员认领/释放顺序会丢成员或留下重复归属 | `:130-151`：`Where(claimedMemberIds.Add)` 单趟去重；组被丢弃时（`< 2` 成员）才释放认领，且释放发生在后续组之前——顺序正确。`Take(8)` 截断后由 `:153-158` 修正 `ActiveMemberId`，无悬空 active——**不成立** |
| E-6 | `WidgetGroupOrder.MoveToTargetSlot` 的 `targetIndex` 在 `RemoveAt` 后失效 | `:93-96` `RemoveAt(sourceIndex)` 后 `Insert(Math.Clamp(targetIndex, 0, memberIds.Count), ...)`：源在目标前则落在目标之后、源在目标后则落在目标之前，正是 target-slot 语义；`Math.Clamp` 保证越界安全——**不成立** |
| E-7 | R19-S2-01 的整改未落地 | `WidgetManager.cs:2237`（`persistFailed` 在 try 前声明）、`:2283-2289`（`SaveCheckedAsync` 失败即 return，per-widget store 删除后置 `:2293`/`:2297`）、`:2309-2312`（失败时保留墓碑）——**整改已落地，无回归** |
| E-8 | R19-S2-01 的 per-widget store 删除仍在写盘之前 | 同上，`:2293`/`:2297` 均在 `:2283-2289` 的早退之后——**不成立**（但资产/快捷方式/回收站仍在写盘前，已另立 R20-S2-02） |
| E-9 | `CleanupWidgetCollapse` 漏取消定时器或漏退订事件 | `:964-971` 显式取消 6 个 + `CancelPendingCompactExpansion()` 覆盖 1 个 + `:971` 覆盖 1 个；`:978-1002` 与 `:920-943` 的 24 个订阅逐项对称——**除 `_compactExpansionReadyCallbacks`（R20-S2-08）与待验证的 `_compactLayerRestoreFallbackTimer`（O-4）外不成立** |
| E-10 | `MarkHidden` 静默清零属 R19 已排除候选 E5 覆盖范围 | E5 原文只声明「`MarkDesktopResting` 不清 `_forceResetInteractionsUtc` 是设计意图 + `ReconcilePostResetDepth` 自愈」，未涉及 `InteractionActiveChanged` 的两个订阅者；且 `ReconcilePostResetDepth` 只在看门狗 tick 里被调用，而看门狗本身依赖同一通知来 arm——**E5 不覆盖本段结论** |

---

## 5 统计

| 维度 | 数量 |
| --- | ---: |
| 立案总数 | **13** |
| P0 | 0 |
| P1 | 0 |
| P2 | 5（R20-S2-01…05） |
| P3 | 8（R20-S2-06…13） |
| 观察项 | 8（O-1…O-8） |
| 已排除候选 | 10（E-1…E-10） |
| 复核确认（延续 R19-S2-xx） | 3（R20-S2-01 ← R19-S2-08；R20-S2-02 ← R19-S2-01；观察项 O-3 ← R19-S2-03、O-6 ← R19-S2-02） |
| 疑似回归 | 0 |
| 撤销 R19 结论 | 0 |

**与 R19-S2 对照**

- R19-S2 立案 10 条（P1×1 / P2×1 / P3×8）；本轮：**升级 1 条**（R19-S2-08 P3→P2，机理补全）、**确认已修 1 条**（R19-S2-01，另立残留 R20-S2-02）、**复核确认未修 3 条**（R19-S2-02 / 03 / 07 归入观察项与 R20-S2-10 的家族挂账）、**撤销 0 条**。
- 本轮新增（R19 未立案）12 条：R20-S2-02…13。

---

## 6 复核命令

以下均为**只读静态**命令（`rg` / `git grep`），不运行应用、不 build、不 test。

```powershell
# R20-S2-01：交互深度静默清零 + 两个订阅者 + 门无超时
rg -n "MarkDesktopResting|MarkHidden|OnInteractionDepthChanged|_interactionDepth = 0" src/DeskBox/Services/WidgetSessionManager.cs
rg -n "DisplayTopologyGateReason.UserInteraction" src/DeskBox
rg -n "IsClosed|public void Close|public void Open|RemovalGraceDuration" src/DeskBox/Services/DisplayTopologyGate.cs
rg -n "_interactionLeakObservedUtc|EnsureInteractionLeakWatchdogArmed|StopInteractionLeakWatchdog|IsInteractionActive" src/DeskBox/Services/WidgetManager.ZOrder.cs
rg -n "MarkHidden|MarkDesktopResting" src/DeskBox/Services/WidgetManager.cs src/DeskBox/Services/WidgetManager.ZOrder.cs

# R20-S2-02：删除路径的副作用顺序
rg -n "ApplyWidgetRemovalActionAsync|RemoveMappedWidgetShortcut|DeleteWidgetAssets|RemoveWidgetImmediate|SaveCheckedAsync|persistFailed|DeleteForWidgetAsync" src/DeskBox/Services/WidgetManager.cs

# R20-S2-03：RequestCompactState 的过渡态比较与调用方先持久化
rg -n "RequestCompactState|IsCompactBoundsStateActive|IsWidgetCollapsedBoundsActive" src/DeskBox/Views/WidgetWindowBase.Collapse.cs src/DeskBox/Services/WidgetManager.MoveAll.cs src/DeskBox/Services/WidgetManager.cs
rg -n "SetSurfaceCollapsed|DisconnectCollapsedForScreenId" src/DeskBox/Services/WidgetManager.MoveAll.cs

# R20-S2-04：复合保存的 false 契约
rg -n "stripLayoutKeys|layoutSaved|layoutCommitted|RevertLastCommit|nothing persisted|SaveToFileOnlyAsync" src/DeskBox/Services/SettingsService.cs

# R20-S2-05：提交失败路径不重试几何
rg -n "bounds-failed|OnCommitFailed|FinishBoundsTransition|CompleteBoundsTransition|EnsureCurrentCompactBounds" src/DeskBox/Views/WidgetWindowBase.Collapse.cs

# R20-S2-06：回调早于状态赋值
rg -n "OnCompactVisualStateChanged|_compactState = " src/DeskBox/Views/WidgetWindowBase.Collapse.cs

# R20-S2-07：单槽位回调字段
rg -n "_pendingBoundsCommitCallbacks|_pendingBoundsMoveFallbackBounds|TryQueueBoundsMove" src/DeskBox/Views/WidgetWindowBase.Collapse.cs

# R20-S2-08：就绪回调列表未清
rg -n "_compactExpansionReadyCallbacks|RunAfterCompactExpansionReady|FlushCompactExpansionReadyCallbacks" src/DeskBox/Views/WidgetWindowBase.Collapse.cs

# R20-S2-09：未守护的 SaveAsync
rg -n "public Task SaveAsync|CanWrite|SaveCheckedAsync" src/DeskBox/Services/WidgetLayoutStore.cs
rg -n "Layout\.SaveCheckedAsync|Layout\.SaveAsync|Layout\.CanWrite" src/DeskBox/Services/SettingsService.cs

# R20-S2-10 / 11 / 12：FeatureWidgets 锁外写、void Async、丢弃 Task
rg -n "Settings\.Widgets\.Remove|DeletedWidgetIds\.Add|HideAndCloseFeatureWidgetAsync|_featureWidgetUpdateLocks|_ = RunOnUiThreadAsync" src/DeskBox/Services/WidgetManager.FeatureWidgets.cs

# R20-S2-13：匿名订阅无退订
rg -n "InteractionActiveChanged" src/DeskBox/App.xaml.cs src/DeskBox/Services/WidgetManager.cs

# 已排除候选复核
rg -n "async void" src/DeskBox/Views/WidgetWindowBase.Grouping.cs
rg -n "CopyFrom|WidgetTopologyLayouts|DeletedWidgetIds" src/DeskBox/Models/WidgetLayoutSettingsSlice.cs
rg -n "NormalizeStructure" -A 30 src/DeskBox/Services/WidgetLayoutStore.cs
rg -n "claimedMemberIds|Take\(MaximumMemberCount\)" src/DeskBox/Services/WidgetGroupSettings.cs
rg -n "MoveToTargetSlot|Math.Clamp" src/DeskBox/Services/WidgetGroupOrder.cs
```

---

## 7 自评

**做得好的部分**

- R19 §7 点名的两块空白中，`WidgetManager.FeatureWidgets.cs`（1510 行）做到**全文逐行**，`WidgetWindowBase.Collapse.cs` 做到**状态机主干全覆盖**（`SetCollapsedState` / `StartBoundsTransition` / `CollapseAnimationRendering` / `CommitCollapseAnimationBounds` / `CompleteBoundsTransition` / 三个 layer lease / 初始化与清理），并完成了 24 个事件订阅的对称性比对。
- 全部 13 条立案都给出了 `文件:行号` 与可执行的静态复核命令；P2 五条都有完整的「触发条件 → 机理 → 用户可见症状」链条，其中 R20-S2-01 与 R20-S2-03 追到了跨文件的两个订阅者/两个调用方，不是孤立位点判断。
- 对 R19-S2-01 做了整改落地核验（确认已修、无回归），并把「部分修复的残留」单独立案，避免与已修条目混淆。
- 明确撤销/推翻了 10 个候选（含自己先前怀疑的 `Layout.SaveAsync` 绕过 `CanWrite`），每个都给了反证位置。

**不足与风险**

1. **深读率偏低（20.6%）**。`Collapse.cs` 只读 34%，剩余 66% 包含悬停恢复探针、指针/拖拽会话、展开锚点解算、resize/drag 提交、以及 `ScheduleExpandedLayerRestoreAfterFrameCommit` / `CancelDeferredExpandedLayerRestore` 的实现体。O-4 的「未验证」是这条空白的直接产物。
2. **`WidgetManager.CapsuleArrangement.cs`（1091）与 `WidgetManager.Storage.cs`（852）全文未读**——胶囊栏排列一致性与拓扑快照的墓碑一致性完全依赖台账，本段没有独立证据。
3. **`WidgetManager.Groups.cs` 依赖 R19 结论**（本轮只做定点复核），若 R19 在该文件上有误判，本段不会发现。
4. **两条 P2 的触发概率未能量化**：R20-S2-01 需要「交互进行中触发隐藏全部」，R20-S2-05 需要 `SetWindowPos` + `AppWindow.MoveAndResize` 双双失败。纯静态无法给出频度，建议列入实机验证清单。
5. **R20-S2-07 的置信度只有「中」**：`WidgetCompactAnimationCoordinator.TryQueueBoundsMove` 的合并语义属范围外未读，若它不合并排队请求，该条应撤销。
6. 本轮**未运行**任何 build / test，因此不提供「新增缺陷是否已被现有测试覆盖」的判断；台账环境基线沿用 R18 收尾值（6204 通过 / 11 失败 / 1 跳过 / 6216，11 条失败为沙箱令牌与未跟踪文件的契约基线噪声）。

**建议 Round 21 优先补齐的空白**

1. `WidgetWindowBase.Collapse.cs` 剩余 3588 行（重点：`RunCompactExpansionWarmupAsync` 的取消令牌生命周期、`ProbeCompactDragSessionState`、`CompleteExpandedWidgetDrag`/`PersistCompletedWidgetResize` 的原子性、`ScheduleExpandedLayerRestoreAfterFrameCommit`）。
2. `WidgetManager.CapsuleArrangement.cs` 全文（R19 起连续两轮空白）。
3. `WidgetManager.Storage.cs` 全文（墓碑与 `WidgetTopologyLayouts` 的双写一致性）。
4. `WidgetCompactAnimationCoordinator`（合并语义，直接决定 R20-S2-07 的成立与否）。
5. 实机验证 R20-S2-01 / R20-S2-03 / R20-S2-05 三条 P2 的复现路径。
