# Round 22 — Lead 复核记录

> 复核对象：本轮各段报告中的 P1/P2 与高影响 P3。
> 方法：Lead 直接读源码取证（只读），记录「维持 / 改判 / 误报」及理由；改判以本文件为准，台账按本文件回填。
> 说明：本轮审查为纯静态，未运行产品代码；本文件中的行号以复核当时的 `E:\DeskBox` 工作区为准（分支 `wip/fix-bug`，含用户未提交 WIP）。

## R22-S1（应用主壳与托盘）

### R22-S1-01 语言切换后托盘文字停留在旧语言 —— **改判 P3（原 P2）**

- 报告依据：`src/DeskBox/App.xaml.cs:4576-4582` 的 `OnLanguageChanged` 直接做 UI 工作（`Localized.RefreshAll` / `RefreshTrayMenuText` / `RefreshTrayToolTipText`），未做 `HasThreadAccess` 重投；同文件 `:4263`/`:4277`/`:2962` 等处都有重投。
- 复核结论：**缺陷本身成立**（缺少线程亲和守卫，与同文件其它订阅者的写法不一致），但**当前不可达**，因此降级：
  1. `LocalizationService.LanguageChanged` 的唯一触发点是 `src/DeskBox/Services/LocalizationService.cs:135` 的 `RaiseLanguageChanged()`，它只被 `SetLanguage`（`:116-136`）调用。
  2. `SetLanguage` 全仓唯一调用点是 `src/DeskBox/ViewModels/SettingsViewModel.AppearanceOptions.cs:59`，位于设置页语言下拉的属性 setter，只在 UI 线程执行。
  3. `LocalizationService.cs:143-160` 的 `RaiseLanguageChanged` 逐订阅者 try/catch，即使跨线程调用也不会崩溃，只会记 `[LocalizationService] LanguageChanged handler '...' threw:`。
- 因此现状下不会出现「托盘文字停留旧语言」，也不会出现异常逃逸；风险是**将来**若新增后台触发路径（例如云备份恢复后重放语言、开机自检修正语言）会立刻显形，且届时表现为静默不刷新。
- 建议：作为防御性一致性修复，与 `R22-S1-02` 一起在 `RunInteractionOnceAsync` 同层处理；不单独占用 P2 名额。

### R22-S1-02 托盘菜单项失败无任何用户可见反馈 —— **维持 P2**

- 复核证据链：
  1. `src/DeskBox/App.Tray.cs:1516-1521` `OpenManagedStorageFromTray()` 无 try/catch，`Directory.CreateDirectory(path)` 与 `Win32Helper.OpenFile(path)` 均可抛（无权限、非法字符、离线网络路径）。
  2. `src/DeskBox/App.Tray.cs:1283-1294` `RunTrayMenuActionAsync` 只 `Hide()` + `await Task.Yield()` + `action()`，不捕获。
  3. `src/DeskBox/App.Tray.cs:596-611` `AttachTrayMenuItemInteraction` 的 `RunInteractionOnceAsync` 同样不捕获，且由 `:609`/`:610` 的 `async (_, _) => await ...` 与 `RelayCommand(async () => await ...)` 调用 —— 异常从 `async void` 逃逸。
  4. `src/DeskBox/App.xaml.cs:7004-7018` `OnUnhandledException` 先 `Log("Unhandled exception: ...")` 再 `e.Handled = true`，托盘已建立时不 `FailStartup` → 进程存活、用户零反馈。
- 缓解事实（不足以降级）：`src/DeskBox/App.Tray.cs:1719-1745` 的 `TrayMenuInteractionGate.TryEnter` 在 `_scheduleReset(Reset)` 里排队复位，所以抛异常不会永久锁死该菜单项（`R22-S1-05` 的 `TryEnqueue` 失败场景除外）。
- 结论：维持 P2。修法一次覆盖 8 个菜单项 —— 把 `RunInteractionOnceAsync` 包 try/catch + `App.Log` + 失败时给出本地化提示，优于逐项补 catch。

### R22-S1-03 关闭链把「超时未完成」当作「已完成」，提前释放单实例互斥体 —— **维持 P2，修法建议最小化**

- 复核证据链：
  1. `src/DeskBox/Services/ShutdownSequence.cs:12-27` `Bounded` 在超过宽限期时**无条件**抛 `ShutdownStepDeadlineExceededException`（`shutdownGrace` 到期即抛）。
  2. 同文件 `:56-72` `ExecuteAsync` 只在 `step.AbortFollowingStepsOnTimeout` 为真时把该异常当作致命（`TrySetResult(false)` 后 return）；否则落入通用 `catch` 记日志并继续，循环结束后 `TrySetResult(true)`。
  3. `src/DeskBox/App.xaml.cs:6967-6984` 的 `settings-flush` 步骤是 `ShutdownStep.Bounded("settings-flush", ..., shutdownGrace)`，**未传** `abortFollowingStepsOnTimeout: true`（对比 `:6895`/`:6927`/`:6936` 三处传了 true）。
  4. `:6762` `dependentTeardownCompleted = await ShutdownCoreAsync();` → `:6796-6806` 只有它为真才释放并 Dispose `_singleInstanceMutex`。
- 代码自身的不变式：`:6789-6795` 注释明确「看门狗路径释放互斥体会开出一个新实例启动、旧进程仍在写盘」的窗口，故只在依赖拆卸完成时释放；`:6997-7000` 再次强调「单实例互斥体在本方法 finally 里、所有拆卸步骤（含这次 drain）完成后才释放」。当前实现与该注释矛盾。
- 影响范围（维持 P2 的理由，同时说明为何不升 P1）：设置写入是「临时文件 + `File.Move` 原子替换」（`src/DeskBox/Services/SettingsService.cs:1193-1197`），不会产生半写文件；最坏结果是新实例读到略旧的设置，或旧进程的 flush 在新实例启动后覆盖一次设置。**不产生文件损坏**，故不升 P1。
- 修法建议（与代码注释一致、最小侵入）：给 `settings-flush` 补 `abortFollowingStepsOnTimeout: true` —— 超时即 `TrySetResult(false)`，互斥体交给进程退出释放（注释已声明这是可接受路径）；不要改 `Bounded` 的全局语义（其余 5 处 `Bounded` 步骤超时继续是刻意的）。
- 已复核：`src/DeskBox/App.xaml.cs:6856` `TimeSpan shutdownGrace = TimeSpan.FromSeconds(10);`，即该步骤的宽限期为 10 秒。`FlushPendingSaveAsync` 的正常耗时在毫秒级（`SettingsService.cs` 的写入为内存快照 + 原子替换），因此超时只在写链真的被卡死时发生 —— 属极端路径，维持 P2 而不升 P1；但也意味着**一旦发生，`dependentTeardownCompleted` 的失真就是必然的**（没有任何其它信号能纠正它）。

## R22-S2（文件面全簇）

### R22-S2-01 待显示栈键滞留 → 该栈浮层无法再打开 —— **维持 P2（不升 P1）**

- 机制复核（`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.StackPopover.cs`）：
  1. `:454-497` `QueueStackPopoverShow` 先写 `_pendingStackPopoverKey = stackKey`（`:458`），再 `DispatcherQueue.TryEnqueue` 一次性回调；回调内 `:473-481` 若 `_isDisposed || _stackPopoverPopupOpen || _stackPopoverPopupClosing` 为真则**直接 return，不重排**，而 `_pendingStackPopoverKey` 保持为本次 key。
  2. `:441-447` `ToggleStackPopover` 在 `_pendingStackPopoverKey == stackKey` 时**提前 return** —— 于是同一个栈再次点击没有任何动作。
  3. `HideStackPopoverForReuse()`（`:2022-2091`）复位 `_stackPopoverKey`、`_stackPopoverPopupOpen`、`_stackPopoverPopupClosing` 等字段，**确实没有复位 `_pendingStackPopoverKey`**；能清它的只有 `CloseStackPopover()`（`:1986`）、整表复位（`:2362`）、`TryEnqueue` 失败分支（`:495`）以及下一次 `QueueStackPopoverShow`（`:458` 覆盖）。
- 影响判定：被丢弃的请求让该栈"点不动"，但**点击另一个栈**会覆盖 `_pendingStackPopoverKey`（`:458`）从而恢复，所以不是进程级永久失效，也不是数据问题 —— 维持 P2；S2 建议的 P1 不采纳，理由写在这里以免下一轮重复讨论。
- 修法方向确认：在 `HideStackPopoverForReuse()` 的复位列表里补 `_pendingStackPopoverKey = null;`（与 `CloseStackPopover` 一致），或把 `:473-481` 的丢弃改成「记下并重排一次」。

### R22-S2-03 OLE deferral 之后、`try` 之前的 `Path.GetFullPath` —— **维持 P2，但影响描述需更正**

- 代码复核（`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:2388-2391`）：`var deferral = e.GetDeferral();` 之后、`try`（`:2393`）之前执行 `ViewModel.Items.Select(item => Path.GetFullPath(item.Path)).ToHashSet(...)`。同方法 `:2435-2438` 的同类调用在 `try` 内 —— 保护区确实画错了位置。
- **更正报告的「进程崩溃」表述**：该处理器是 `async void`，异常逃逸后由 `App.xaml.cs:7004-7018` `OnUnhandledException` 捕获（`Log` + `e.Handled = true`），托盘已建立时不会终止进程。真实影响是「deferral 永不 `Complete()` → OLE 拖放事务悬挂（Explorer 侧等待/超时）」+ 只留一行日志。
- 触发前提：`ViewModel.Items` 中存在 `Path` 为空或非法的条目。当前代码里条目均来自真实文件路径，构造这种条目需要异常状态（如外部删除后未刷新、虚拟条目），因此置信度按「中」而非「确定」；等级维持 P2（副作用明确、可复现路径窄）。


## 结转项复核（来自 R21 §9.4）

### R-1「`packages.aot.lock.json` 仍记 2.4.0 → 干净检出零售发布 NU1004」—— **已不成立（陈旧结论）**

- 实测（`E:\DeskBox` 当前工作区）：`src/DeskBox/packages.lock.json` 与 `src/DeskBox/packages.aot.lock.json` 的 `net10.0-windows10.0.22621` 段均为 `"requested": "[2.5.1, )"`、`"resolved": "2.5.1"`，与 `src/DeskBox/DeskBox.csproj:181` 的 `Version="2.5.1"` 一致；`win-x64`/`win-arm64` 两个 RID 段无 WindowsAppSDK 直接项。
- 锁文件里多处出现的 `"Microsoft.WindowsAppSDK": "1.6.250108002"` 是 `CommunityToolkit.WinUI.*` 包**声明的传递依赖**（位于其 `dependencies` 块内），不是直接 pin；NuGet 按直接依赖 2.5.1 统一。
- 结论：V6 的 R-1 不成立（可能观察的是更早的工作区状态）。仍成立的相关事实：**两份 AOT 锁必须与改动一起提交**，否则干净检出会因锁与 csproj 不匹配而 `NU1004`。

## R22-S7（窗口管理与拓扑）

### R22-S7-01 标题激活路径缺少「前台已属本带」跳过 —— **维持 P1**

- 兄弟方法已有守卫：`src/DeskBox/Services/WidgetLayerService.cs:899-905`（`BringGroupTemporarilyToFront` 尾部）先 `Win32Helper.GetForegroundWindow()`，若前台窗口或其根属于本带（`handles.Contains(foregroundAtRaise) || handles.Contains(GetForegroundRoot(foregroundAtRaise))`）则直接 `return`；`:892-898` 注释记录该守卫正是为 #553（拖放/导入后输入队列仍在排空时的同步激活内核调用死锁 UI 线程）而加，`:907-909` 注明紧随其后的 `Win32Helper.SetForegroundWindow(activeHandle)` 被 `WidgetZOrderRestoreContractTests.GroupRaise_TrailingActivationSkipsWhenBandOwnsForeground` 钉住。
- 标题激活路径无对应判定：`src/DeskBox/Services/WidgetLayerService.cs:955` 为 `Win32Helper.TrySetForegroundWindow(activeHandle, "title-activated-group");`，前置无任何「前台已属本带」检查；`src/DeskBox/Platform/Win32Helper.cs:447-458` 的 `TrySetForegroundWindow` 实现只是 `SetForegroundWindow(hWnd)` + 失败日志，**没有任何非阻塞或超时保护**（不是 `SendMessageTimeout` 类封装）。
- 定级理由（维持 P1）：标题点击是 #553 记录的三条热路径之一，默认 `Dynamic` 模式下必然经过；该调用是同步内核调用，命中「输入队列排空」窗口即 UI 线程挂死 = 应用整体不可用。虽然需要条件命中，但它是**已知、已修复过一次的死锁在同族路径上的重现**，与 `R22-S1-03`（只影响关闭顺序记账，P2）不同。
- 修法方向（最小侵入、与既有契约测试对齐）：把 `:899-905` 抽成 `private static bool BandOwnsForeground(IReadOnlyList<IntPtr> handles)`，两处共用；`BringTitleActivatedGroupToFront` 在 `:955` 之前调用它，命中则跳过；`WidgetZOrderRestoreContractTests` 增加对称断言（标题路径在带内已持前台时不得调用 `TrySetForegroundWindow`）。

## R22-S8（文件操作与拖放权限）

### R22-S8-01 无窗口句柄时删除退化为「静默永久删除」 —— **维持 P2**

- 代码复核（`src/DeskBox/Services/FileService.cs:1803-1841`）：`DeleteEntriesWithShell` 先算 `bool interactive = ownerHandle != IntPtr.Zero;`（`:1831`），基础旗标恒为 `FofNoErrorUi | FofSilent`（`:1832`），`allowUndo` 时加 `FofAllowUndo`（`:1833-1836`），**非交互时才补 `FofNoConfirmation`**（`:1838-1841`）。于是 `ownerHandle == IntPtr.Zero` 的调用同时拿到 `FofSilent | FofNoErrorUi | FofNoConfirmation | FofAllowUndo`：回收站被关闭、配额已满或目标在可移动介质上时，`SHFileOperationW` 对 `FOF_ALLOWUNDO` 的降级就是**永久删除且无确认无报错**，而 `:1858-1865` 只按「路径是否已消失」记账，调用方据此认为成功。
- 定级理由（维持 P2）：需要 `ownerHandle == 0` 且回收站不可用两个条件同时成立，不是必现；但一旦发生是不可逆的数据丢失，且调用方无法察觉（记账按「消失即成功」）。
- 补充取证（Rust 层不能兜底）：`native/deskbox-native/src/lib.rs:133-144` 的回收站导出只有 `DESKBOX_RECYCLE_BIN_OPERATION_QUERY` 与 `RESTORE`，没有删除导出；`native/deskbox-native/src/com_scaffold.rs:2` 注释亦只提到回收站恢复。**删除路径在零售 AOT 包里仍走 C# 的 `SHFileOperationW`**，因此 S8 段「Rust 层可能规避降级」的悬置疑问不成立——该缺陷对零售包同样适用。
- 修法方向（最小侵入）：把 `interactive` 的判据从「有无窗口句柄」改为「调用方是否需要用户可见确认」（新增显式参数或按调用点传入 `confirmWhenNonInteractive`），并对 `ownerHandle == 0` 的删除路径要么强制 `FofAllowUndo` + 检查操作后是否真的进入回收站，要么在 `FofAllowUndo` 被降级时向调用方返回「永久删除」标记。

## R22-S10（ViewModel 层）

### R22-S10-01 计数水合循环用 `return` 代替 `continue` —— **维持 P2**

- 代码复核（`src/DeskBox/ViewModels/WidgetViewModel.ItemHydration.cs:743-751`）：`foreach (var item in folders)` 循环体内第一个判断就是 `if (generation != Volatile.Read(ref _itemHydrationGeneration) || !Items.Contains(item) || !Directory.Exists(item.Path)) { return; }` —— 任一文件夹被外部删除、或在 UNC/网络盘离线时 `Directory.Exists` 为 false，就会**终止整代**对剩余全部文件夹的计数水合。
- 兄弟方法对照：同文件 `HydrateIconsAsync` / `HydrateShortcutTargetsAsync` 都是先按批 `Where` 过滤再处理，形态对立即为证据。
- 定级理由（维持 P2）：只影响文件夹角标计数（显示层），不丢数据、不崩溃；但没有独立重试通道（`HealReleasedItemIconsIfIdle` 只看 Icon），所以该代未水合的文件夹要等到下一次代际递增才会重试。
- 修法方向：把 `return` 改为 `continue`（代际不匹配时仍应 `return`，需拆成两个判断）；`!Directory.Exists` 的条目记日志后跳过。
