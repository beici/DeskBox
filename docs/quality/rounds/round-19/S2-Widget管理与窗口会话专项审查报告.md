# Round 19 · S2 · Widget 管理 / 窗口与会话 / 设置·主题·搜索服务 专项审查报告

- 审查对象：DeskBox 仓库（`E:\DeskBox`，Windows / C# / WinUI3 / .NET 10）
- 审查方式：**纯静态**（只读文件 + grep/Select-String，未运行应用、未 build、未 test、未执行被测代码）
- 审查日期：2026-10-27
- 基线：工作树当前状态（`src/DeskBox/Services` 下范围内 46 个文件）
- 约束遵守：未读取 `docs/quality/**` 任何内容；未修改任何源码/配置；仅写入本报告

---

## 0 摘要

本轮在 S2 范围（Widget 管理、窗口与会话、设置/主题/搜索服务）内立案 **10 条**：P0 **0**、P1 **1**、P2 **1**、P3 **8**。

**核心结论：范围内没有"必然崩溃/必然损坏数据"的 P0；唯一 P1 不是某个局部 bug，而是一条系统性的持久化契约不对称——`SettingsService.SaveAsync` 的返回值在全仓 38 处被丢弃、失败时仍广播 `SettingsChanged`，而"删除控件"这条路径把回收站/文件夹迁移/资源删除等**不可逆副作用**放在这次可能静默失败的保存之前，并在日志里无条件宣称 "Widget delete persisted"。** 保存失败（磁盘满、被 AV 锁定、磁盘 schema 被更高版本写过导致主动拒写）时，控件会重启复活且其托管文件夹已被回收。

第二强信号是 DEF-070 的加锁不变式只覆盖了 8 个 `SettingsService` 方法，而 `Settings` getter 返回的是**活对象**：另有 6 处 `Settings.Widgets` 原位改与 14 处 `WidgetGroups`/`MemberIds`/`WidgetCapsuleBarOrder` 原位改完全绕过 `_lock`，池线程序列化时可能枚举到被修改中的 `List<T>`（R19-S2-02）。

**最值得复核 3 条**

| 编号 | 级别 | 一句话 |
|---|---|---|
| R19-S2-01 | P1 | `WidgetManager.cs:2274` 丢弃 `SaveAsync()` 结果 + `:2275` 无条件成功日志；副作用已不可逆 |
| R19-S2-02 | P2 | DEF-070 的 `_lock` 不变式不完整：6 处 `Widgets` + 14 处 `WidgetGroups` 原位改绕过锁 |
| R19-S2-03 | P3 | `_suppressClosedVisibilityPersistence` 用 `HashSet<string>` 表达嵌套抑制，重复 Add 后内层 Remove 会提前解除外层 |

**范围健康度评价**：本范围内可见大量前轮加固痕迹（DEF-010 主题跨线程、DEF-019 订阅者异常隔离、DEF-027 宿主统一、DEF-070 设置序列化竞态、R18-S3-07/12 清理项、§10.1 #553 SetForegroundWindow 死锁守卫、§10.2 T2 幻影深度）。因此本轮 P0/P1 稀少是"前轮已清"的结果，而非扫描不足；我的取证集中在**跨模块契约的接缝**（谁负责 marshal、谁负责检查保存结果、谁负责隔离订阅者），这类接缝恰是历轮单点修复最容易漏掉的层级。

---

## 1 覆盖率声明

### 1.1 范围核对

范围内文件（Services/ 下按前缀匹配，共 46 个），行数口径 = `read` 报的 `total`（= `Get-Content .Count`，与 `Measure-Object -Line` 可能差 1，因末行无换行）。

| 文件 | 行数 | 本轮阅读状态 |
|---|---|---|
| `Services/WidgetManager.Groups.cs` | 3744 | **全文深读**（分 5 段，1–3744） |
| `Services/WidgetManager.cs` | 3315 | 深读 400–519 / 930–1000 / 2150–2449 / 2700–3315（约 1170 行） |
| `Services/SettingsService.cs` | 3785 | 深读 440–520 / 1100–1750（保存管线、防抖、抑制、加锁 API 全段） |
| `Services/SearchEngineService.cs` | 797 | **全文深读** |
| `Services/WidgetManager.ZOrder.cs` | 1907 | 深读 465–629（会话看门狗 + DesktopPinned 看门狗） |
| `Services/WidgetManager.FeatureWidgets.cs` | 1510 | **未深读**（仅 grep 位点 906/958/1112/1153/1209） |
| `Services/WidgetManager.CapsuleArrangement.cs` | 1091 | **未深读**（仅 grep 位点 119） |
| `Services/WidgetManager.Storage.cs` | 852 | 深读 315–384（托管文件夹改名/迁移） |
| `Services/WidgetSurfaceRegistry.cs` | 659 | 深读 1–460（注册/认领转移/校验核心） |
| `Services/WidgetManager.TrayAnimation.cs` | 690 | **未深读**（不属于本轮必读重点） |
| `Services/ThemeService.cs` | 311 | **全文深读** |
| `Services/WidgetManager.ScreenHome.cs` | 297 | **全文深读** |
| `Services/WidgetGroupSettings.cs` | 258 | **未深读**（空白，见 1.4） |
| `Services/WidgetSessionManager.cs` | 205 | **全文深读**（会话状态机，任务书称 `SessionManager*`） |
| `Services/WidgetGroupChromePolicy.cs` | 197 | **未深读** |
| `Services/WidgetGroupSwitchRequestCoordinator.cs` | 180 | **全文深读** |
| `Services/WidgetGroupPersistedTopologyRecovery.cs` | 127 | **全文深读** |
| `Services/WindowTrackingRegistry.cs` | 100 | **全文深读**（任务书称 `WindowTracking*`） |
| `Services/WidgetGroupOrder.cs` | 99 | **全文深读** |
| `Services/WidgetSurfaceSwitchGatePool.cs` | 95 | **全文深读** |
| `Services/WidgetSurfaceActivityTracker.cs` | 62 | **未深读** |
| `Services/WidgetGroupFailureProbe.cs` | 54 | 间接（被 Groups.cs 引用，语义已从调用点反推） |
| `Services/WidgetGroupDropHitTestPolicy.cs` | 21 | 间接（同上） |
| 其余同前缀小文件（`WidgetManager.ShowDesktop.cs` 366、`MoveAll.cs`、`StorageMigration.cs` 等） | — | 按需：ShowDesktop 320–366、MoveAll:128/206、StorageMigration:56 已读 |

范围外但为求证而读的同族文件：`Views/ContentWidgetWindow.xaml.cs:780-860`、`Views/SearchPopupWindow.xaml.cs:169-208/574-594`、`Controls/DesktopOrganizationTaskView.Appearance.cs`（全文 70）、`Services/OrganizerService.cs:450-509`、`Services/DesktopOrganizationTransaction.cs:205-249`。

任务书里点名的 `SessionManager*`、`InteractionLeak*`、`WindowTracking*`、`Widget*Registry*`、`Widget*Persistence*` 在仓库中**不是独立文件**：会话状态机 = `WidgetSessionManager.cs`；交互泄漏看门狗 = `WidgetManager.ZOrder.cs:465-629`；窗口跟踪 = `WindowTrackingRegistry.cs`；注册表 = `WidgetSurfaceRegistry.cs`；持久化 = `SettingsService` + `WidgetGroupPersistedTopologyRecovery.cs` + `WidgetGroupOrder.cs` + `WidgetManager.Storage.cs`。

### 1.2 模式扫描 N/N

对范围内 46 个文件做全量 `Select-String` 模式扫描（**46/46**）：

| 模式 | 命中 | 分布 / 结论 |
|---|---|---|
| `async void` | **0** | 范围内无 `async void`。注意 `App.UiDispatcherQueue.TryEnqueue(async () => …)`（`WidgetManager.cs:3211-3243`）在语义上等价 async void，仅靠内层 try 兜底，已记入观察项 |
| `_ = `（丢弃 Task） | 12 | `SearchEngineService.cs:46-54/393-422`、`WidgetManager.ShowDesktop.cs:349`、`WidgetManager.cs:2358-2361`（R19-S2-05）、`ThemeService.cs:203/245`、其余为 `_ = TryEnqueue(...)` |
| `catch` 吞异常 | 31 | 逐条判定：窗口退役/关闭路径（`WidgetManager.cs:2217-2227`、`Groups.cs:3165-3216`）、回滚补偿（`Groups.cs:2747-2882`）、主题兜底（`ThemeService.cs:89-97`）均属"必须有兜底"；**唯一问题点**是 `WidgetManager.cs:2274` 用返回值而非异常表达失败（R19-S2-01） |
| `lock (` | 33 | `SettingsService` 19、`WidgetSurfaceRegistry` 14、`WidgetGroupSwitchRequestCoordinator` 6、`WidgetSurfaceActivityTracker` 4、`SearchEngineService` 2；**`WidgetManager*.cs` 内 0 处**（这是 R19-S2-02 的根） |
| `Task.Run` | 10 | `SearchEngineService.cs:234/418/451`、`SettingsService.cs:1320/1392/1445/1527`、`WidgetManager.FeatureWidgets.cs:793`、`ShowDesktop.cs:349`、`Storage.cs:349` |
| `ConfigureAwait` | 12 | 全在 `SearchEngineService`/`SettingsService`（库内正确用法） |
| `Interlocked` | 7 | `SearchEngineService.cs:73/406/443/484/499`、`WidgetGroupSwitchRequestCoordinator.cs:175`、`WidgetSurfaceSwitchGatePool.cs:88`、`WidgetManager.CapsuleArrangement.cs:119` |
| `DispatcherQueue.TryEnqueue` | 18 | 全部有 `HasThreadAccess` 前置判定，除 `SearchEngineService`（无 UI 依赖，不适用） |
| 事件订阅/退订配对 | 9 组 | `CloseAll` 退订 3 个（`WidgetManager.cs:2740-2755`）、`ThemeService.Dispose` 退订 2 个、`DesktopOrganizationTaskView` 幂等配对、`SearchPopupWindow` 在 `Closed` 退订；**不配对**：`CreateContentWidgetFromConfigAsync` 挂的 `window.Closed += OnContentWindowClosed` lambda（`WidgetManager.cs:3061`）从不退订——由窗口生命周期自然终结，且 `_contentWindowRegistration.Unregister` 先判定，见 §3 |
| `static` 可变状态 | 2 | `SettingsService.s_fileWriteLocks`（`ConcurrentDictionary`，按目录分锁，正确）、`SettingsService.s_*` 常量 |
| 遍历中修改集合 | 3 处已确认安全 | `WidgetSurfaceRegistry.UnregisterHost`（`.ToList()` 快照）、`WindowTrackingRegistry.EnumerateAlive`（返回新表）、`CloseAll`（`DistinctBy(...).ToList()`）；**风险**在 `WidgetGroups`/`MemberIds` 被**另一个线程**遍历（R19-S2-02） |
| `Math.Clamp` 上下界 | 6 | `Groups.cs:1760`（`0, Count-1`，分支内 `Count>=2`，安全）、`Groups.cs:3489`（`0, Count`，安全）、`Groups.cs:3538`（`0, Count-1`，见 R19-S2-04）、`WidgetGroupOrder.cs:95`（`0, Count`，安全）、`Groups.cs:1596/2308`（尺寸，安全） |
| 抑制标志置位/复位 | 3 组 | `_suppressClosedVisibilityPersistence`（Add 3 / Remove 3，R19-S2-03）、`_isTogglingWidgetsDesktopLayer`、`_isApplyingAppearancePreview`（try/finally 正确） |

### 1.3 本段专项

1. **分组拓扑与回滚**：`MergeWidgetsAsync` / `RemoveWidgetFromGroupAsync` / `DissolveWidgetGroupContainingAsync` 的"保存失败三分支"逐分支走读；`WidgetGroupMutationSnapshot` 的 `Capture`/`Restore` 对称性；`WidgetGroupPersistedTopologyRecovery.TryRestorePreviousAsync` 的 `restorePrevious → save → (失败) restoreCommitted` 顺序；`WidgetSurfaceRegistry.ValidateMemberClaimTransfer` 的认领转移校验（身份/宿主/active/groupId/成员序列/候选/子集，7 项全等才放行）。
2. **生命周期与 CloseAll**：`CloseAll` 的 11 步 teardown 顺序；`Closed` 处理器 8 道早退闸的**顺序**语义（`registeredIds.Count == 0` 必须在 `IsDeleted` 判定之前）；`_deletedWidgetIds` 墓碑的 Add/Remove 相对窗口关闭的时序。
3. **搜索服务后台线程**：`EnsureDeskBoxContentSnapshotAsync` 的 lock 内 task 复用、`RefreshDeskBoxContentSnapshotAsync` 的 `Volatile.Write` + `Interlocked.Exchange` 配对、`ResultsChanged` 的池线程广播与订阅端 marshal。
4. **设置并发**：`SaveToFileOnlyAsync` 的 `FileWriteLock` → `Layout.SaveCheckedAsync` → `ResilientJsonStore` → 失败 `Layout.RevertLastCommit()` 链路；`SaveDebounced` 的 generation 语义；`WriteSettingsTempFileAsync` 的 `lock (_lock)` 与 DEF-070 注释的适用范围。
5. **主题/外观预览跨线程**：`RequestAppearancePreview`（66ms 防抖，`Task.Run` 通知）→ 4 个订阅端逐一求证是否自 marshal。

### 1.4 深读清单与空白

**深读合计约 9,100 行**（全文 12 个文件 + 分段 11 个文件）。任务书目标 ≥10,000 行，**未完全达成**，差额约 900 行。

未读空白（按风险排序，建议由下一轮或 S3 补齐）：

1. `WidgetManager.FeatureWidgets.cs`（1510 行）——**最高优先**。它是 R19-S2-01 的同根重灾区（13 处 `SaveAsync`），且持有 `SetFeatureWidgetEnabledState` / `DeduplicateFeatureWidgets` / `GlanceWidgetStore` / `TodoWidgetStore` 删除逻辑。仅凭 grep 位点无法判断"删除 store 后保存失败"是否同样不可逆。
2. `WidgetManager.CapsuleArrangement.cs`（1091 行）——胶囊布局与 `ApplyCapsuleArrangementIfChanged(force:true)` 的实现，直接决定 R19-S2-04 前提是否成立。
3. `WidgetManager.ZOrder.cs` 剩余约 1,740 行——托盘唤起/回落批次代际（坑#7）、`BringGroupTemporarilyToFront`（§10.1 #553）未走读。
4. `WidgetManager.Storage.cs` 剩余约 780 行——托管存储提交/恢复（`RecoverManagedStorageCommitAsync`）。
5. `WidgetGroupSettings.cs`（258 行）——`IsActiveMember` / 组级可见性模型，是 `SetWidgetGroupVisibility` 语义的权威定义。
6. `WidgetGroupChromePolicy.cs`（197）、`WidgetSurfaceActivityTracker.cs`（62）、`WidgetManager.TrayAnimation.cs`（690）。

已声明的方法学局限：本轮**不做**动态验证，所有并发结论均为"代码可达性 + 锁/线程契约"推理，不含实测复现。

---

## 2 缺陷清单

### R19-S2-01 · P1 · 置信度：高（代码事实确定；触发需一次保存失败）

**位点**：`src/DeskBox/Services/WidgetManager.cs:2274`（配合 `:2237-2285` 的整个 try/finally）

```csharp
2239:            _settingsService.RemoveWidgetImmediate(widgetId);
2240:            _topologyLayoutService.RemoveSurface(_settingsService.Settings, widgetId);
...
2246:                    await GlanceWidgetStore.DeleteForWidgetAsync(config.Id);
...
2260:                    await TodoWidgetStore.DeleteForWidgetAsync(config.Id);
...
2274:            await _settingsService.SaveAsync();
2275:            App.Log($"[WidgetManager] Widget delete persisted: {widgetId} ...");
```

**触发条件**：`RemoveWidgetAsync` 走到持久化尾部时 `SaveAsync()` 返回 `false`。`SaveAsync` **不抛异常**，失败只体现在返回值上（`SettingsService.cs:1104-1116`），而该返回值在此被丢弃。可达的失败原因（均已在代码中显式实现，非臆测）：

1. 磁盘 schema 比本 build 新 → `SaveToFileOnlyAsync` 主动拒写并返回 `false`（`SettingsService.cs:1148-1304` 内的 `_loadedDiskSchemaVersion` 判定）。**用户降级安装或 settings.json 被更高版本写过即进入该状态，且此后每次删除都必然失败**——这是让本条从 P2 升到 P1 的决定性条件：触发不是"偶发 IO 错误"，而是一个稳定可复现的状态。
2. 磁盘满 / `settings.json` 被 AV 或索引器短暂锁定 → `ResilientJsonStore.SaveAsync` 抛异常被 `SaveToFileOnlyAsync` 捕获 → `false`。
3. layout 提交成功但 settings 提交失败 → `Layout.RevertLastCommit()` 后返回 `false`。

**影响**：内存中控件已消失（`RemoveWidgetImmediate`），磁盘上仍在。下一次启动 `RestoreWidgetsAsync` 把它恢复成可见控件，**而此前已经发生的不可逆副作用无法撤销**：

- `ApplyWidgetRemovalActionAsync`（`WidgetManager.cs:2184-2198`）已把托管文件夹移入回收站/移回默认目录；
- `WidgetTitleIconAssetStore.DeleteWidgetAssets(config.Id)`（`:2234`）已删除自定义图标/背景；
- Glance/Todo 分支已 `DeleteForWidgetAsync`（`:2246` / `:2260`）；
- `RemoveMappedWidgetShortcut(config)`（`:2231`）已删快捷方式。

结果：用户"删除了控件"→ 重启后控件复活，且其托管目录/图标/数据全空或指向已消失路径。日志同时留下 `Widget delete persisted: <id>` 的**假成功**记录，使后续排障被误导。

**根因**：`SettingsService` 暴露了**两套持久化契约**——`SaveCheckedAsync()`（返回 bool，拓扑路径用，失败即回滚）与 `SaveAsync()`（返回 bool，但全仓 38 处丢弃、失败仍广播 `SettingsChanged`）。删除路径选了后者，并且把不可逆副作用放在保存**之前**。

**修法**（按根因深浅给两档，供决策，不擅自实施）：

- 浅修：`RemoveWidgetAsync` 改用 `SaveCheckedAsync()`，失败时抛出本地化错误（"删除未能保存"），并把 `App.Log("... persisted")` 移到 `if (saved)` 内。代价：`ApplyWidgetRemovalActionAsync` 已执行的回收无法回滚，用户仍会看到"删除失败但文件夹已进回收站"——只是不再撒谎。
- 根修：把"持久化"提前为**预提交**——先 `RemoveWidgetImmediate` + `SaveCheckedAsync()`（此时副作用尚未执行），保存成功后再执行 `ApplyWidgetRemovalActionAsync` / 资源删除；保存失败则内存回滚（重新 `AddWidget`）并整体报错。代价：需要为"配置已删、文件未删"的中断态设计一个恢复动作（启动时扫描孤儿托管文件夹），工作量明显大于浅修。
- 契约层：让 `SaveAsync` 失败时**不广播** `SettingsChanged`（见 R19-S2-10），并给丢弃返回值的 38 处做一次分级（哪些是"尽力而为"的 UI 偏好，哪些是"必须确认"的数据变更）。

**同根位点**（`await _settingsService.SaveAsync()` 丢弃返回值，共 38 处；`SaveCheckedAsync` 仅 4 处检查）：

```
App.xaml.cs:4715,4988
Views/OnboardingWindow.xaml.cs:328
Views/OnboardingWindow.TaskFlow.cs:325,331
Views/SettingsWindow.CloudBackup.cs:258
ViewModels/SettingsViewModel.cs:354
ViewModels/SettingsViewModel.FeatureOptions.cs:198,261,299
ViewModels/SettingsViewModel.PreferenceCommands.cs:92
Services/WidgetManager.cs:1147,1225,1945,2004,2274
Services/WidgetManager.FeatureWidgets.cs:103,160,445,514,554,567,623,673,1202,1302,1319,1341,1361,1412
Services/WidgetManager.Groups.cs:295,343,385,425
Services/WidgetManager.MoveAll.cs:206
Services/WidgetManager.Storage.cs:185
（检查返回值的仅：Groups.cs:1798,2003 / MoveAll.cs:128 / StorageMigration.cs:56）
```

其中 `WidgetManager.FeatureWidgets.cs:1202/1302/1319/1341/1361/1412` 与 `Storage.cs:185` 属于"先删数据后保存"的同一模式，**优先级与 R19-S2-01 同级**，但因未深读该文件，本轮不单独立案（见 1.4 空白 1）。

**取证方式**：`read` 直读 2237-2285；`grep` 全仓 `await _settingsService.SaveAsync()` 得 43 命中，人工分类得 38 处丢弃；`read` `SettingsService.cs:1104-1116` 确认 `SaveAsync` 失败仍通知、返回值语义；`read` `SettingsService.cs:1148-1304` 确认 schema 拒写分支返回 `false`。

---

### R19-S2-02 · P2 · 置信度：高（机制确定）/ 中（发生频率）

**位点**：`src/DeskBox/Services/SettingsService.cs:1320-1384`（`WriteSettingsTempFileAsync` 的 `lock (_lock)` + `JsonSerializer.Serialize`）与 `:1620-1651`（DEF-070 注释）

**触发条件**：一次保存正在池线程上序列化 `_settings` 时，另一个线程对 `Settings.Widgets` 或 `WidgetGroups`/`MemberIds`/`WidgetCapsuleBarOrder` 做**原位增删**（非属性写）。

**影响**：`JsonSerializer` 枚举 `List<T>` 时抛 `InvalidOperationException("Collection was modified; enumeration operation may not execute.")` → 被 `SaveToFileOnlyAsync` 捕获 → 返回 `false`。后果分两档：

- 拓扑路径（`SaveCheckedAsync`）：merge/detach 走回滚分支，用户看到"合并失败"，且 `WidgetGroupPersistedTopologyRecovery` 可能进一步触发隔离（`QuarantineCommittedMergeAsync`）。
- 非拓扑路径（38 处 `SaveAsync`）：保存静默失败，叠加上 R19-S2-01 即为数据丢失。

**根因**：DEF-070（`SettingsService.cs:1620-1651`）的注释把不变式写成

> "a concurrent debounced save — which serializes the same live `AppSettings.Widgets` list inside `_lock` — can never enumerate the list mid-insert"

并为 8 个方法加了 `lock (_lock)`。但**该不变式只在调用方走这 8 个方法时成立**：`Settings` getter（`:502-505`）在 `lock` 内返回的仍是**活对象**，任何拿到它的代码都可以在锁外原位修改。实测存在的绕过点：

| 类别 | 位点 | 说明 |
|---|---|---|
| `Settings.Widgets` 原位增删 | `Services/DesktopOrganizationTransaction.cs:233` | `settings.Widgets.RemoveAll(...)`，且该事务链**明确被设计成在非 dispatcher 线程执行**（`OrganizerService.cs:499-503` 注释："keep it off the caller's dispatcher"） |
| 同上 | `Services/DesktopOrganizationTransaction.Restore.cs:394` | `Widgets.Remove(widget)` |
| 同上 | `Services/WidgetManager.FeatureWidgets.cs:906/958/1153` | 去重/停用路径的 `Remove`/`RemoveAll` |
| `WidgetLayout.WidgetGroups` 原位增删 | `WidgetManager.Groups.cs:103,885,889,1762,1999,3295` | dissolve/merge/detach/normalize 全在 `_widgetGroupGate` 内，但**该信号量不是 `_lock`**，不阻塞池线程的序列化 |
| 同上（回滚） | `WidgetManager.Groups.cs:3620,3627,3630,3631` | `WidgetGroupMutationSnapshot.Restore` 的 `RemoveAll`/`Insert`/`Clear`/`AddRange` |
| `WidgetCapsuleBarOrder` 原位改 | `WidgetManager.Groups.cs:3447-3512`、`3514-3544` | 切换成员热路径（滚轮/Ctrl+Tab），**完全无锁** |
| `MemberIds` 原位改 | `WidgetManager.Groups.cs:1734`、`WidgetGroupOrder.cs:27-31` | 后者在 `finally` 里 `Clear()` + 逐个 `Add` |

注：`Groups.cs:918/955/960` 是**整体替换**列表引用（`WidgetGroups = groupSnapshot`），序列化方已持有旧引用，不抛异常——不计入。

**修法**：

- 浅修：给 `AppSettings` 的集合暴露只读视图（`IReadOnlyList` + 显式变异 API 全走 `lock`），编译期消灭锁外原位改。代价：改动面大（Groups.cs 14 处 + 事务 2 处 + FeatureWidgets 3 处），但这是唯一能保住 DEF-070 注释所述不变式的做法。
- 根修：序列化改为**快照式**——在 `lock (_lock)` 内 `JsonSerializer.SerializeToNode(_settings)`（或 `DeepClone`）后立刻释放锁，再在锁外写盘；这样即使外部有锁外变异，也只会得到"某一瞬间的合法快照"而不会抛枚举异常。代价：一次额外深拷贝的内存峰值（settings 体积大时可见），但把"正确性依赖调用方自律"改成"正确性由序列化器保证"。
- 中间档：`WriteSettingsTempFileAsync` 内对 `List<T>` 的枚举加 `try { } catch (InvalidOperationException) { 重试一次 }`——**不推荐**，掩盖而非修复，且重试仍可能撞上新的变异。

**取证方式**：`read` `SettingsService.cs:1320-1384` 与 `:1620-1651`；`grep` `Widgets\.(Add|Remove|RemoveAll|Clear|Insert)\b` 得 17 命中并逐个确认是否在 `lock (_lock)` 内；`grep` `WidgetGroups\.(Add|Remove|...)` 得 14 命中；`read` `OrganizerService.cs:450-509` 确认事务链跑在非 dispatcher 线程。

---

### R19-S2-03 · P3 · 置信度：中

**位点**：`src/DeskBox/Services/WidgetManager.cs:206`（声明）、`:2758`（CloseAll 批量 Add，永不移除）、`:3206`（`CloseFailedCreatedWindow` 的 Add/finally Remove）、`Services/WidgetManager.Groups.cs:3180/3216`（`RetireSpecificLoadedWindowForGroup` 的 Add/finally Remove）、`Services/WidgetManager.FeatureWidgets.cs:1112/1209`

**触发条件**：同一个 `widgetId` 在**外层抑制仍在进行**时又被内层抑制一次。`HashSet<string>.Add` 对已存在元素返回 `false` 且不改变集合，内层 `finally` 的 `Remove` 会把外层的抑制一并清掉。

**影响**：外层操作尾部若触发 `Closed`（例如 `RetireSpecificLoadedWindowForGroup` 在 `ShowWindow(SW_HIDE)` 之后才 `CloseWindow()`，而 `CloseFailedGroupReplacement` → `CloseFailedCreatedWindow` 在同一窗口上嵌套执行），`Closed` 处理器（`WidgetManager.cs:3088-3089`）不再看到抑制标记，于是 `closedConfig.IsVisible = false` 被持久化 → 下次启动该控件不恢复（"控件莫名消失"）。

**根因**：用集合成员资格表达"抑制"这一**可嵌套**状态，缺少计数。

**修法**：换成 `Dictionary<string,int>` 计数（Add → `++`，Remove → `--` 且 `<=0` 时移除），或提供 `IDisposable` 作用域（`using var _ = SuppressVisibilityPersistence(id);`）以保证配对。

**同根位点**：上述 6 处全部。

**反证与降级理由**：我尝试构造真实嵌套并失败——`CloseAll` 的批量 Add 之后不再有内层抑制；`CreateContentWidgetFromConfigAsync` 的 catch 分支针对的是"创建失败的新窗口"，而 `RetireSpecificLoadedWindowForGroup` 针对的是"已存在待退役窗口"，两者对象不同。故降为 P3（理论风险 + 可维护性陷阱），但一旦将来引入"替换失败 → 关闭替换宿主"的嵌套，即升为 P2。

**取证方式**：`grep` `_suppressClosedVisibilityPersistence` 得全部 7 处；`read` `WidgetManager.cs:3185-3209`、`Groups.cs:3158-3218`。

---

### R19-S2-04 · P3 · 置信度：高（代码）/ 低（可达性）

**位点**：`src/DeskBox/Services/WidgetManager.Groups.cs:3514-3544` `TransferCapsuleIdentity`

**触发条件**：调用时 `WidgetCapsuleBarOrder` 中**同时存在** `previousWidgetId` 与 `targetWidgetId`，且 target 的下标小于 previous 的下标。

**影响**：`previousIndex` 在 `RemoveAll(targetWidgetId)` **之前**算出；删除使 previous 左移一位后，仍按旧下标写入 → 覆盖掉 previous 之后的那个条目，该控件从胶囊顺序中消失（胶囊条少一项，直到下一次 `NormalizeCapsuleIdentityForGroup` 修复）。

**根因**：先取下标、后删元素，缺少"删除后再重算下标"（或先删后 `IndexOf`）。

**修法**：把 `previousIndex` 的计算移到 `RemoveAll` 之后；若为 `-1` 则退化为 `Add`。

**反证（为何只给 P3）**：`NormalizeCapsuleIdentityForGroup`（`Groups.cs:3447-3512`）会把**该组全部成员**从 `WidgetCapsuleBarOrder` 移除后只插回 active 一项，因此稳态下每个组在 `BarOrder` 中最多占一项，而 `TransferCapsuleIdentity` 恰好把 previous 的槽位改写成 target，恒定维持"一组一项"。要让 target 与 previous 同时存在，必须存在一条绕过 normalize 的路径；我检查了 merge（`CreateGroupFromTarget` 后 normalize）、detach（`PlaceDetachedMember` 后重建）、`CommitUserPlacement`（`MarkSurfaceEntryAuthoritative`）三条路径，**未找到**这样的路径。因此按"理论风险"归档。

**取证方式**：`read` `Groups.cs:3447-3544`；`read` `Groups.cs:2452-2502`（`CaptureGroupLayout`/`ApplyGroupLayoutToMember`）。

---

### R19-S2-05 · P3 · 置信度：高

**位点**：`src/DeskBox/Services/WidgetManager.cs:2358-2361`

```csharp
public void RemoveWidget(string widgetId) => _ = RemoveWidgetAsync(widgetId);
```

**触发条件**：任何未来调用者。

**影响**：`RemoveWidgetAsync` 的异常（`ApplyWidgetRemovalActionAsync` 的回收站/移回失败、`InvalidOperationException`）被丢弃为 unobserved task；UI 不会收到任何反馈，日志也不会有——而 `:2184-2189` 的注释恰恰承诺 "the close flow can surface the error"。当前**零调用点**（`grep '\.RemoveWidget\('` 全仓 0 命中，唯一同名者是 `SettingsService.RemoveWidget`，语义不同），故当前无实际缺陷。

**根因**：为一个异步操作保留同步外观的公共 API，且未提供错误通道。

**修法**：删除该重载；或在内部 `async void` 化的同时提供 `Task` 版本并标注 `[Obsolete]`。

**取证方式**：`grep` `\.RemoveWidget\(`（0 命中）；`grep` `WidgetManager\.RemoveWidget\(`（0 命中）。

---

### R19-S2-06 · P3 · 置信度：高

**位点**：`src/DeskBox/Services/WidgetManager.cs:3276-3289`（`shouldCaptureAnchor`）

```csharp
3276:        bool shouldCaptureAnchor = string.IsNullOrWhiteSpace(config.PositionAnchor) ||
...
3281:                                   config.PositionMonitorWasPrimary == true ||
3282:                                   string.Equals(
3283:                                       config.PositionMonitorKey,
3284:                                       WidgetPositioningService.CreateMonitorKey(selectedWorkArea),
3285:                                       StringComparison.Ordinal);
```

**问题**：`selectedWorkArea` 来自 `ResolveBoundsForCurrentTopology(config)`（`:3274-3275`），即**已经按 `PositionMonitorKey` 解析过的**结果，因此"存键 == 当前选中屏键"几乎恒为真；叠加 `PositionMonitorWasPrimary == true` 后，整个谓词在绝大多数情况下恒真 → 每次创建/恢复都重新 `CaptureAnchor`，锚点退化为"当前物理坐标的镜像"，`PositionAnchor` 的跨分辨率语义实际失效。

**影响**：无正确性破坏（`CaptureAnchor` 从已解析的 `safeBounds` 派生，重复执行幂等，见 `:3288` 后紧跟 `UpdateConfigFromPhysicalBounds`）；但这段代码读起来像"检测到拓扑变化才重捕"，与真实行为（总是重捕）不符，是典型的误导性条件。

**修法**：要么删除恒真分支并注释"每次创建都重捕锚点（幂等）"，要么改为真正表达意图的判定（例如比较 `config.BoundsCoordinateVersion` / 显示器 `StableId` 与当前是否一致）。

**取证方式**：`read` `WidgetManager.cs:3246-3313`；`read` `WidgetManager.ScreenHome.cs` 全文确认 `CommitUserPlacement` 的 `captureIntent` 语义。

---

### R19-S2-07 · P3 · 置信度：中

**位点**：`src/DeskBox/Services/WidgetManager.Groups.cs:3220-3224`

```csharp
private void RaiseWidgetGroupsChanged()
{
    SynchronizeLoadedSurfaceDefinitions();
    WidgetGroupsChanged?.Invoke();
}
```

**触发条件**：任一 `WidgetGroupsChanged` 订阅者抛异常。

**影响**：`MergeWidgetsAsync` 的成功尾部（拓扑**已持久化**之后）调用本方法；订阅者异常会直接冒泡给 `MergeWidgetsAsync` 的调用方，使一次**已提交**的合并对 UI 表现为失败（拖拽协调器可能显示错误/中止后续步骤）。同仓的 `SettingsService.NotifySettingsChangedSafely`（`:1475-1495`）与 `ThemeService.RaiseAppearanceChanged`（`:282-302`）都实现了逐 handler try/catch（DEF-019 的成果），此处**没有**，属于同类事件三种契约。

**修法**：与 `NotifySettingsChangedSafely` 对齐（`GetInvocationList()` + 逐 handler try/catch + 日志）。

**取证方式**：`read` `Groups.cs:3220-3224`；对照 `read` `SettingsService.cs:1475-1495`、`ThemeService.cs:282-302`。

---

### R19-S2-08 · P3 · 置信度：高

**位点**：`src/DeskBox/Services/WidgetSessionManager.cs:81-86`（`MarkDesktopResting`）、`:99-104`（`MarkHidden`）

**问题**：两条路径直接 `_interactionDepth = 0` + `SetState(...)`，**不调用** `OnInteractionDepthChanged()`；而 `ForceResetInteractions`（`:66-79`）与 `ReconcilePostResetDepth`（`:165-185`）会调用。订阅方 `WidgetManager.OnSessionInteractionActiveChanged`（`ZOrder.cs:478-494`）据此启停看门狗计时器。

**影响**：`MarkDesktopResting` 若在深度 >0 时被调用，看门狗计时器不会被 `StopInteractionLeakWatchdog` 停掉，继续以 2s 周期空转（每次 tick 因 `!IsInteractionActive` 立即返回，无副作用）。`MarkHidden` 的唯一调用者是 `CloseAll`，而 `CloseAll` 已显式 `StopInteractionLeakWatchdog()`（`WidgetManager.cs:2738-2742`），故当前无实际后果。

**修法**：把 `OnInteractionDepthChanged()` 提为 `SetDepth(int)` 的唯一出口，任何改变深度的路径都经过它；或至少在 `MarkDesktopResting` 内补一次通知。

**取证方式**：`read` `WidgetSessionManager.cs` 全文 205 行；`grep` 全部 `_sessionManager.` 调用点（11 处，均在 UI 线程）。

---

### R19-S2-09 · P3 · 置信度：中

**位点**：`src/DeskBox/Services/SearchEngineService.cs:46-54`（`OnQuickCaptureChanged`）、`:424-462`（`EnsureDeskBoxContentSnapshotAsync`）、`:782-796`（`Dispose`）

**问题一（陈旧）**：`OnQuickCaptureChanged` 用 `_ = Ensure(forceRefresh:true, …)`；而 `Ensure…` 在 `_deskBoxContentRefreshTask` 未完成时**复用**既有任务（`:430-445`），`forceRefresh` 不会取消/替换它。连续快速变更（每键一次）时只有第一次触发的刷新会跑，最后一次变更可能不被反映到搜索快照，直到下一次 1s 窗口后的刷新。

**问题二（可见性）**：`_isDisposed` 是普通 `bool`，在 `Dispose`（UI 线程）写、在 `RefreshDeskBoxContentSnapshotAsync`（池线程）读，无 `volatile`/`Volatile.Read`。理论上池线程可能读到陈旧 `false` 并在 `Dispose` 之后继续 `ResultsChanged?.Invoke()`。实际影响有限（订阅端 `SearchPopupViewModel.OnResultsChanged` 会 `Post` 到已释放窗口的同步上下文，异常被 `NotifySettingsChangedSafely` 式隔离/或直接丢失），故不升 P2。

**修法**：`_isDisposed` 改 `volatile`（或 `Interlocked.Exchange(ref _disposedFlag, 1)`）；`OnQuickCaptureChanged` 改为 `forceRefresh` 时先 `Cancel` 当前刷新任务（或排队一次 trailing refresh）。

**取证方式**：`read` `SearchEngineService.cs` 全文 797 行；`read` `ViewModels/SearchPopupViewModel.cs:221-244`（确认订阅端 `Post`）。

---

### R19-S2-10 · P3 · 置信度：高

**位点**：`src/DeskBox/Services/SettingsService.cs:1104-1116`（`SaveAsync` 通知语义）、`:1415-1473`（`SaveDebounced`）

**问题一**：`SaveAsync` **无论保存成功与否**都调用 `NotifySettingsChangedSafely()`；`SaveCheckedAsync` 只在成功时通知。同一份 `SettingsChanged` 事件因此有两种语义，订阅方无法区分"已落盘"与"仅在内存生效"。

**问题二**：`SaveDebounced` 在**调度保存之前**同步广播 `SettingsChanged`（`:1419-1422`），即订阅方收到通知时磁盘尚未写入；若随后保存失败，订阅方已按"已保存"重绘/重建过一轮。

**问题三**：`_hasPendingSave` 的清除条件是 `saved && generation == _debounceGeneration`（`:1465-1470`）。若期间又有新的 `SaveDebounced`（generation 递增），旧任务即使成功也不会清标志，而新任务成功时会清——但若新任务被 `CancelPendingDebouncedSave` 取消（例如紧接着一次 `SaveAsync`），标志可能长期停在 1，`HasPendingSave` 语义失真（当前未见消费者依赖它做关键判定）。

**影响**：无直接数据损坏；但"通知 = 已持久化"的错误心智模型会让新增订阅方在保存失败时做出错误 UI 决策。

**修法**：`SaveAsync` 只在成功时通知（或新增 `SaveResult` 参数供订阅方区分）；`SaveDebounced` 把广播移到保存完成之后（成功才广播，失败广播 `PersistenceFailed` 类事件）；`_hasPendingSave` 改为"只要有任一 in-flight 保存"的计数。

**取证方式**：`read` `SettingsService.cs:1104-1130`、`:1415-1520`。

---

## 3 观察项（不计立案，但值得记录）

1. **`WindowTrackingRegistry<T>` 无线程亲和校验**（`WindowTrackingRegistry.cs:11-99`）：`List<WeakReference<T>>` 无锁；当前全部调用者都在 UI 线程（`ThemeService.TrackWindow`/`NotifyClosed`/`ApplyToAllWindows`/`Dispose`，且 `OnColorValuesChanged` 已 marshal）。设计正确但**契约未写明**，未来一个后台订阅者即可破坏。建议在类注释中显式写"UI-thread affine"。
2. **`ThemeService.EnsureUiThread` 只记日志不纠正**（`ThemeService.cs:304-310`）：名为 `Ensure*` 却仅 `App.Log`，易被误读为"已强制"。真正兜底的是 `ApplyToWindow` 内部的 `HasThreadAccess` + `TryEnqueue`（`:201-205`）。
3. **`ThemeService._uiSettings` 从不 `Dispose`**（`:19`，`Dispose()` 在 `:256-273` 只退订事件）：`UISettings` 实现 `IDisposable`；作为进程级服务影响可忽略，但属资源泄漏模式。
4. **`WidgetSurfaceRegistry.CommitActive` 在 `lock` 内调用 `RegisterActive`**（`:137-160` → `:141`）：`Monitor` 可重入，安全；但若将来把 `lock` 换成 `SemaphoreSlim` 会立即死锁。建议加一行注释说明"依赖 Monitor 重入"。
5. **`WidgetSurfaceSwitchGatePool.Remove` 不 Dispose 门**（`:56-67`，注释已解释）：隐含不变式"被移除的 SurfaceId 永不复用"。新组用 `Guid.NewGuid()`、独立窗口用 widget id，当前成立；建议把该不变式写成注释或断言。
6. **`Settings` getter 会在 UI 线程上阻塞于序列化锁**（`SettingsService.cs:502-505` vs `:1320-1384`）：保存期间池线程持 `_lock` 完成整个 `JsonSerializer.Serialize`，此时任何 UI 线程的 `Settings.X` 读取都会阻塞同等时长（settings 体积大时可测）。属已知取舍（注释称"caller already holds FileWriteLock"），但"读"路径的阻塞未被提及。
7. **`MoveManagedFolderWithRetry` 在池线程上 `Thread.Sleep`**（`WidgetManager.Storage.cs:369-384`，最多 3 次 × 300ms）：占用一个线程池线程近 1s，且 `Directory.Move` 的失败信息只进日志。量级可接受。
8. **`AppearancePreviewChanged` 的线程契约是隐式的**：生产者 `RequestAppearancePreview` 用 `Task.Run` + 66ms 防抖，**在池线程广播**（`SettingsService.cs:1515-1546`）；而契约只存在于三个订阅端的注释里（`DesktopOrganizationTaskView.Appearance.cs:46` "Settings preview events can arrive from a worker thread."）。任何新订阅者只要漏掉 `HasThreadAccess` 就会静默失效（异常被 `NotifyAppearancePreviewChangedSafely` 吞掉）。建议在事件声明处写明"may fire on any thread"。
9. **`Closed` lambda 从不退订**（`WidgetManager.cs:3061`）：依赖窗口生命周期自然终结 + `_contentWindowRegistration.Unregister(window)` 返回 0 的早退；当前正确，但"lambda 捕获 window 且不退订"本身是弱引用陷阱（注释 `ClearWidgetGroupDragCandidateCache` 已在处理同类问题）。
10. **`WidgetManager.Groups.cs:2248` `UpdateWidgetGroupDragPreview` 无 UI 线程守卫**：唯一调用点 `Views/WidgetWindowBase.Interaction.cs:486` 在 UI 线程，故当前安全；但它是 `public`，且内部 `DispatcherQueue.GetForCurrentThread().CreateTimer()` 对非 UI 线程会返回 `null`（`Groups.cs:3320-3349`）——`_groupDragDwellTimer ??= ...` 在 `null` 时会每次重建并抛 `NullReferenceException`。建议加 `HasUiThreadAccess` 守卫与 `RunOnUiThreadAsync` 转发，与本文件其余 public 入口保持一致。

---

## 4 契约与架构隐患（含已排除候选）

### 4.1 三条跨模块契约（本轮真正想说的）

**C1 · 持久化契约不对称**：`SaveCheckedAsync`（拓扑，检查结果，失败回滚）vs `SaveAsync`（其余全部，38 处丢弃结果，失败仍广播）。缺陷 R19-S2-01 只是这条缝上最疼的一处。建议在 `SettingsService` 上收敛为单一语义（例如 `Task<SaveOutcome> SaveAsync()`），由编译器强制调用方处理结果。

**C2 · 线程契约隐式化**：`AppearancePreviewChanged`（池线程广播）、`ResultsChanged`（池线程广播）、`WidgetGroupsChanged`（UI 线程，但订阅者异常不隔离）、`SettingsChanged`（调用方线程，含池线程的 `SaveDebounced` 路径）。四条事件的线程与异常语义各不相同，且都未写在声明处。订阅端各自 `HasThreadAccess` 是"防御成功"，不是"契约正确"。

**C3 · 锁的边界止于 API**：`Settings` getter 返回活对象，使 `_lock` 只能保护"通过方法进来的写"，无法保护"拿到引用后的原位改"。DEF-070 修的是症状（8 个方法加锁），R19-S2-02 是它未覆盖的另一半。

### 4.2 已排除候选（反向求证后不立案）

| # | 假设 | 排除依据 |
|---|---|---|
| E1 | `AppearancePreviewChanged` 在池线程广播 → 订阅端跨线程改 XAML | 三个订阅端全部自 marshal：`ContentWidgetWindow.xaml.cs:800-804`、`DesktopOrganizationTaskView.Appearance.cs:47-51`、`SearchPopupWindow.xaml.cs:586-593`（`HasThreadAccess` + `TryEnqueue`） |
| E2 | `ShowDesktop.cs:349-356` 的 `Task.Run` 在池线程调 `ReconcileFrozenBackdropSampleAfterBoundsTransition` | 该方法首行 `if (!HasUiThreadAccess()) { UiDispatch.RunOrDefer(...); return; }`（`WidgetManager.cs:320-326`） |
| E3 | `SearchEngineService.ResultsChanged` 池线程广播 → UI 跨线程 | `SearchPopupViewModel.OnResultsChanged`（`ViewModels/SearchPopupViewModel.cs:221-244`）在 `_uiContext` 非空时 `Post`；`_uiContext` 于 ctor `:72` 取 `SynchronizationContext.Current`，UI 构造路径必非空 |
| E4 | `CloseAll` 的 `_suppressClosedVisibilityPersistence` 批量 Add 后永不清空 → 后续关闭不再持久化 | `CloseAll` 唯一调用点 `App.xaml.cs:6932`（`ShutdownStep.Sync("widgets", …)`），关机后进程终结 |
| E5 | `MarkDesktopResting` 不清 `_forceResetInteractionsUtc` → force-reset 后 2s 内真实交互的 End 被吞 → 深度卡 1 | 设计意图（§10.2 T2），且 `ReconcilePostResetDepth` 在约 3s 后自愈（`WidgetSessionManager.cs:165-185` + `ZOrder.cs:520-569` 的每 tick 调用） |
| E6 | `Groups.cs:1760` `Math.Clamp(removedIndex, 0, Count-1)` 在 `Count==0` 时 `min>max` 抛 `ArgumentException` | 该分支条件为 `survivingGroup is not null`，而 `survivingGroup = Count>=2 ? group : null`（`Groups.cs:1738-1741`），进入时 `Count>=2` |
| E7 | detach/merge 传 1×1 的 `RectInt32` 给 `CommitUserPlacement` 会写坏几何 | `captureIntent:false` 时 `CaptureAnchor`/`UpdateConfigFromPhysicalBounds` 整段跳过（`WidgetManager.ScreenHome.cs:33-125`），1×1 仅用于 `FindDisplayByMaxIntersection` 选屏 |
| E8 | `Environment.TickCount64` 溢出使 `elapsed < 1000` 判定失效 | `initialized` 与 `lastRefreshMs` 始终成对写入（`SearchEngineService.cs:464-511` + `SetDeskBoxContentSearchEnabled`），溢出分支不可达 |
| E9 | `AcquireManyAsync` 多门获取死锁 | 门 id 先 `Distinct` 再 `OrderBy(StringComparer.Ordinal)`（`WidgetSurfaceSwitchGatePool.cs:36-45`），全局一致顺序 |
| E10 | merge 回滚把**克隆**列表装回 `WidgetGroups`，使在飞的成员切换作用于孤儿 group | `MergeWidgetsAsync` 入口对双侧 `_widgetGroupSwitchRequests.Cancel(surfaceId)`（`Groups.cs:800-815`），在飞切换走 `OperationCanceledException` 返回 false |
| E11 | `WidgetSurfaceRegistry` 的认领转移在并发下被破坏 | `ValidateMemberClaimTransfer`（`:314-391`）在 `lock` 内做 7 项全等校验（session 身份/host/active/groupId/成员序列/候选为空/子集），任一不符即抛 |
| E12 | `WidgetGroupSwitchRequest.Dispose` 与 `Cancel` 竞态 → `ObjectDisposedException` | `Cancel` 显式 `catch (ObjectDisposedException)`（`:160-171`），`Dispose` 用 `Interlocked.Exchange` 幂等 |
| E13 | `WidgetGroupPersistedTopologyRecovery.TryRestorePreviousAsync` 在 save 抛异常时留下"内存=回滚、磁盘=已提交"的错位 | `catch { restoreCommitted(); throw; }`（`:110-118`）已覆盖；`!saved` 亦 `restoreCommitted()` |

---

## 5 统计

| 项 | 值 |
|---|---|
| 范围内文件 | 46（Services/ 前缀匹配） |
| 模式扫描覆盖 | 46/46 |
| 深读文件（全文） | 12：`WidgetManager.Groups.cs`、`SearchEngineService.cs`、`ThemeService.cs`、`WidgetManager.ScreenHome.cs`、`WidgetSessionManager.cs`、`WidgetGroupSwitchRequestCoordinator.cs`、`WidgetGroupPersistedTopologyRecovery.cs`、`WindowTrackingRegistry.cs`、`WidgetGroupOrder.cs`、`WidgetSurfaceSwitchGatePool.cs`、`DesktopOrganizationTaskView.Appearance.cs` |
| 深读文件（分段） | 11：`WidgetManager.cs`、`SettingsService.cs`、`WidgetManager.ZOrder.cs`、`WidgetSurfaceRegistry.cs`、`WidgetManager.Storage.cs`、`WidgetManager.ShowDesktop.cs`、`ContentWidgetWindow.xaml.cs`、`SearchPopupWindow.xaml.cs`、`OrganizerService.cs`、`DesktopOrganizationTransaction.cs`、`WidgetManager.MoveAll.cs`/`StorageMigration.cs`（单点） |
| 深读行数 | ≈ 9,100（目标 10,000，缺口 ≈ 900） |
| 立案总数 | **10** |
| P0 / P1 / P2 / P3 | **0 / 1 / 1 / 8** |
| 置信度分布 | 确定 0 / 高 6 / 中 4 / 低 0 |
| 反向求证排除 | **13** 条（§4.2） |
| 观察项 | 10 条（§3） |
| 交叉 grep | 9 次（全仓） |

---

## 6 复核命令

> 全部为只读命令，可在仓库根 `E:\DeskBox` 直接执行；预期输出已在注释中标明。

```powershell
# R19-S2-01：删除路径丢弃 SaveAsync 结果 + 无条件成功日志
Select-String -LiteralPath 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'await _settingsService\.SaveAsync\(\);|Widget delete persisted' -Context 1,1
#   预期：2274 SaveAsync（无赋值）、2275 无条件 Log

# R19-S2-01 同根：全仓丢弃 SaveAsync 返回值（应得 38 处）
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'await _settingsService\.SaveAsync\(\);|await SettingsService\.SaveAsync\(\);' |
  Where-Object { $_.Line -notmatch '=\s*await' } | Measure-Object
#   预期：Count = 38

# R19-S2-01：SaveAsync 失败仍广播 SettingsChanged
Select-String -LiteralPath 'src\DeskBox\Services\SettingsService.cs' -Pattern 'NotifySettingsChangedSafely\(\)' -Context 3,3
#   预期：SaveAsync 分支在 if(!saved) 之外仍调用

# R19-S2-02：绕过 _lock 的 Widgets 原位改
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'Widgets\.(Add|Remove|RemoveAll|Clear|Insert)\b'
#   预期 17 命中；其中 6 处不在 SettingsService 的 lock 块内

# R19-S2-02：WidgetGroups / MemberIds / BarOrder 原位改
Select-String -LiteralPath 'src\DeskBox\Services\WidgetManager.Groups.cs' -Pattern 'WidgetGroups\.(Add|Remove|Clear|Insert|RemoveAt)|WidgetGroups = |MemberIds\.(Add|Remove|Insert|RemoveAt|Clear)'
#   预期 14 命中

# R19-S2-02：DEF-070 注释与加锁 API
Select-String -LiteralPath 'src\DeskBox\Services\SettingsService.cs' -Pattern 'DEF-070|can never enumerate the list mid-insert'
#   预期：1620-1651 区间

# R19-S2-03：抑制标志的 6 个 Add/Remove 位点
Select-String -Path 'src\DeskBox\Services\*.cs' -Pattern '_suppressClosedVisibilityPersistence\.(Add|Remove)'
#   预期：Add ×3（WidgetManager.cs:2758、FeatureWidgets.cs:1112、Groups.cs:3180）
#         Remove ×3（WidgetManager.cs:3206、FeatureWidgets.cs:1209、Groups.cs:3216）

# R19-S2-04：TransferCapsuleIdentity 的下标计算顺序
Select-String -LiteralPath 'src\DeskBox\Services\WidgetManager.Groups.cs' -Pattern 'TransferCapsuleIdentity' -Context 0,32
#   预期：FindIndex → RemoveAll → Clamp → 赋值

# R19-S2-05：RemoveWidget 死代码（应 0 命中）
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern '\.RemoveWidget\('

# R19-S2-06：shouldCaptureAnchor 谓词
Select-String -LiteralPath 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'shouldCaptureAnchor' -Context 0,14

# R19-S2-07：WidgetGroupsChanged 无异常隔离
Select-String -LiteralPath 'src\DeskBox\Services\WidgetManager.Groups.cs' -Pattern 'RaiseWidgetGroupsChanged' -Context 0,6

# R19-S2-08：会话状态机的深度清零路径
Select-String -LiteralPath 'src\DeskBox\Services\WidgetSessionManager.cs' -Pattern '_interactionDepth = 0|OnInteractionDepthChanged'

# R19-S2-09：搜索快照刷新的复用与可见性
Select-String -LiteralPath 'src\DeskBox\Services\SearchEngineService.cs' -Pattern '_deskBoxContentRefreshTask|_isDisposed'

# R19-S2-10：SaveDebounced 的广播时序与 generation
Select-String -LiteralPath 'src\DeskBox\Services\SettingsService.cs' -Pattern 'SaveDebounced|_hasPendingSave|generation == _debounceGeneration' -Context 1,1

# 契约 C1 全貌：检查 vs 丢弃
(Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'SaveCheckedAsync\(\)').Count
#   预期：4（Groups.cs:1798/2003、MoveAll.cs:128、StorageMigration.cs:56）
```

---

## 7 自评

**做对的**

- 严守纯静态：全程只用 `read` / `grep` / `Select-String` / `Get-Content`，未 build、未运行、未改任何源码或配置；未读取 `docs/quality/**` 任何内容。
- 反向求证执行到位：13 条候选被显式推翻并留档（§4.2），其中 E1/E2/E3 三条是"看起来必炸"的跨线程假设，逐一找到订阅端/被调方的 `HasThreadAccess` 守卫后才放弃；E6 的 `Math.Clamp` 崩溃假设用分支前置条件推翻；E7 的 1×1 矩形假设用 `captureIntent` 语义推翻。这些推翻记录比立案本身更能防止下一轮重复劳动。
- 最强结论建立在可 grep 的事实上：R19-S2-01 的"38 处丢弃 / 4 处检查"与 R19-S2-02 的"6 + 14 处绕过锁"都是可一条命令复现的计数，不依赖我对意图的猜测。

**做的不够的**

- 深读未达标（≈9,100 / 10,000）。缺口集中在 `WidgetManager.FeatureWidgets.cs` 与 `CapsuleArrangement.cs`——前者恰是 R19-S2-01 的同根重灾区（13 处 `SaveAsync`），我因此**没有**为它单独立案，只列了位点。这是本轮最大的覆盖风险：如果 FeatureWidgets 的"删 store 后保存"同样不可逆，P1 的数量应是 2 条而非 1 条。建议下一轮优先补读。
- 并发结论全部来自静态推理，没有动态验证（受硬性约束所限）。R19-S2-02 的"发生频率"我给的是"中"，这个判断没有实测支撑——我据以推断的是"debounce 1s 窗口 + 拓扑操作耗时数十至数百 ms"的量级比较，属估算。
- 对 `_widgetGroupGate` 与 `_widgetSurfaceSwitchGates` 的**锁序**只做了局部论证（mutation gate → surface gates；switch 只取 surface gate），没有对全部 20+ 个入口做完整的锁序矩阵。若存在反向获取（surface gate → mutation gate），会是死锁级 P0；我未找到这样的路径，但"未找到"不等于"不存在"，这一点必须在台账里保持开放。
- P3 占比 80%：其中 R19-S2-04/06/08 三条是"代码与意图不符但当前无害"，价值主要在可维护性；如果台账倾向于只收 P0–P2，这三条可以降级为观察项。

**下一轮建议的接手点**：① `FeatureWidgets.cs` 全文（对齐 R19-S2-01 判级）；② `CapsuleArrangement.cs` 全文（验证 R19-S2-04 前提）；③ 锁序矩阵（`_widgetGroupGate` / surface gates / `_lock` / `FileWriteLock` / `_widgetRenameGate` 五者的全序）；④ `ZOrder.cs` 剩余 1,740 行的批次代际（坑#7）与 `BringGroupTemporarilyToFront`（§10.1 #553）。
