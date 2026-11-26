# Round 20 复核记录（Lead 逐条核验）

复核口径：SubAgent 报告为初判，Lead 必须对 **P0/P1 全部**、**P2 抽样**、以及**结论有分歧或评级可疑**的条目独立取证后改判。改判必须写明证据行号与理由，并同步回写总报告与台账。

---

## §1 R20-S6-01（缩略图 `async void` 逃逸链）—— P1 降为 P2

**报告初判**：P1，理由「三层都无 catch → UI 线程未处理异常 → 进程终止」。

**复核证据（逃逸链成立）**
- `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3271-3282`：`private async void QuickCaptureAttachmentPreview_Loaded(...)` / `..._DataContextChanged(...)` 直接 `await EnsureQuickCaptureAttachmentThumbnailAsync(...)`，无 try。
- `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3284-3290`：`EnsureQuickCaptureAttachmentThumbnailAsync` 是 `static async Task`，只做 `await attachment.EnsureThumbnailAsync()`，无 try。
- `src/DeskBox/ViewModels/TodoAttachmentViewModel.cs:68-87`：`public async Task EnsureThumbnailAsync()` = `try { Thumbnail = await IconHelper.GetIconAsync(FilePath); } finally { _thumbnailLoadAttempted = Thumbnail is not null; }` —— **`finally` 不是 catch**，异常继续上传。
- `src/DeskBox/Helpers/IconHelper.cs:114-126`：`public static async Task<BitmapImage?> GetIconAsync(...)` 顶部无 try（`PerformanceLogger.Measure` 与 `App.UiDispatcherQueue` 之后直接进分支），方法体内的 `catch` 只包局部片段（`:474`、`:516`、`:609`、`:1573`、`:1886` 等），**不覆盖整条调用链**。

**改判依据（影响不成立）**
- `src/DeskBox/App.xaml.cs:6986-7000` 的 `OnUnhandledException` 在生命线建立后 **`e.Handled = true`**（R19 已逐行核实并记入台账 C-3 共性），async void 的逃逸异常经 Dispatcher 汇入该处理器后被吞掉，**不会终止进程**。
- 因此真实后果是：该附件的缩略图永久停在占位图、且 `_thumbnailLoadAttempted` 因 `finally` 中被置为 `Thumbnail is not null`（此处仍为 `false`）而**保持可重试**，用户侧表现为「缩略图不出现、无任何提示」，不崩溃、不丢数据。
- 归入跨段共性 C-3（`Handled = true` 把异常变成静默失败），级别 **P2**（静默功能失效）。

**结论**：`R20-S6-01` **P1 → P2**；报告正文的「进程终止」表述需改写为「异常被 `OnUnhandledException` 吞掉，缩略图静默不显示」。同时该条与 `R19-S6-04`（同一段同一链）合并计入同一台账行，不重复立案。

---

## §2 R20-S7-05（读失败 == 空存储 → 整文档覆写）—— 维持 P2

**复核证据**
- `src/DeskBox/Services/TodoWidgetStore.cs:195-204`：`LoadUnsafeAsync()` 调用的是**丢弃判定**的重载 `ResilientJsonStore.LoadAsync<T>(...)`。
- `src/DeskBox/Services/ResilientJsonStore.cs:51`（`LoadAsync<T>` 只返回 `T`）与 `:108`（`LoadWithResultAsync` 返回带 `ResilientJsonLoadSource Source` 的结果，`:16` 定义 `LoadSourceResult<T>`）并存 → 丢弃是**调用方选择**，不是能力缺失。
- 同库正例：`src/DeskBox/Services/QuickCaptureStore.cs:142` 的 `LastLoadSource` 与 `QuickCaptureService.cs:1559-1566` 的 `_dataTrusted` 证明该模式已在别处落地。
- 缓解存在：`src/DeskBox/Services/ResilientJsonStore.cs:228`/`:366` 的 `PreserveUnreadablePrimary` 会把不可读原件另存，`s_unreadablePrimaries` 防止二次覆盖 → 不升 P1 的关键。

**结论**：维持 **P2**，标注为 R19 共性 C-2′（`ResilientJsonStore`「异常即损坏」边界）的**下游残余**：R19 修的是 store 层，未修调用方。修法建议统一为「删除丢弃判定的重载或标 `[Obsolete]`」，避免逐处改。

---

## §3 R20-S7-01（`SettingsService` 锁序）—— 接受「结论修正」，按已结案处理

**报告结论**：不存在 ABBA 锁序倒置，真缺陷是「持锁时长无界」。

**复核证据（与报告一致）**
- `FileWriteLockFor` 全仓仅两个消费者：`src/DeskBox/Services/SettingsService.cs:468`、`src/DeskBox/Services/DeskBoxDataBackupService.cs:3086`；`SettingsService` 侧顺序恒为 `FileWriteLock`(`:1192`) → `_lock`(`:1362-1426`、`:1434-1451`)，**无任何路径在持 `_lock` 时取 `FileWriteLock`**。
- 无界持锁：`src/DeskBox/Services/SettingsService.cs:906` 在 `lock (_lock)` 内跑整条迁移链，其中 `Migration_9_To_10` 经 `src/DeskBox/Services/SettingsMigrationService.cs:828` 同步阻塞等待 `src/DeskBox/Services/MusicSettingsStore.cs:141` 的 `GetAwaiter().GetResult()`；而 `Settings` 取值器自身要 `lock (_lock)`（`SettingsService.cs:502-505`）→ UI 线程读设置 = 等磁盘写入。

**结论**：R19 §7 遗留项「SettingsService 反向锁序」**结案（结论修正）**，不以缺陷入账；启动期 UI 冻结作为 P3 观察项登记（与 `R19-S7-01`/`R20-S7-01` 同一族，不新开号）。

---

## §4 R20-S3-03（本地备份恢复无重入互斥 + 确认/应用无身份绑定）—— 维持 P2，建议优先修

**复核证据**
- 入口二选一，都汇到同一方法：`src/DeskBox/Views/SettingsWindow.Maintenance.cs:189`（`RestoreDataBackupButton_Click` → `:218` `RestoreDataBackupFromPathAsync`）与 `:478`（`RestoreSnapshotButton_Click` → `:484` 同一方法）。
- 互斥范围不足：`SettingsWindow.Maintenance.cs:228-229` 只置 `RestoreDataBackupButton` / `ExportDataBackupButton` 不可用；**快照行上的 Restore 按钮是逐行动态生成，不在禁用之列**，且类中无 `_isRestoring` 之类重入标志（`finally` `:308-315` 也只恢复这两个按钮）。
- 共享标记被无条件清除：`src/DeskBox/Services/DeskBoxDataBackupService.cs:545`（`PrepareRestoreAsync` 拿闸后第一句）调 `DeletePendingRestoreCore()`，随后才写自己的标记；`DeletePendingRestoreCore()` 共 7 个调用点（`:545`/`:641`/`:1260`/`:1302`/`:1314`/`:1375`/`:2650` 定义）。
- 确认与应用之间无身份绑定：`src/DeskBox/Services/DeskBoxDataBackupService.cs:1626` 的 `internal async Task<bool> ConfirmPendingFullRestoreAsync(` **不接收任何 archive 标识**；视图侧 `SettingsWindow.Maintenance.cs:273` 直接无参调用。

**成立路径（窄窗口，但后果不可逆）**
1. 用户点快照行 A 的 Restore → `PrepareRestoreAsync(A)` 写标记 A → 确认对话框 A 打开；
2. 对话框 A 未关闭时点快照行 B 的 Restore → `PrepareRestoreAsync(B)` 先 `DeletePendingRestoreCore()` 删掉标记 A，再写标记 B → 对话框 B 打开；
3. 用户回到对话框 A 点「确认」→ `ConfirmPendingFullRestoreAsync()` 无身份校验，确认的是**当前**标记（B）→ 重启后应用的是 B 的全量内容，而用户以为确认的是 A。

**结论**：维持 **P2**（触发需两次快速恢复操作，非必现；但一旦发生是用户数据被错误归档整体替换且不可逆）。修法须**视图 + 服务同修**：`ConfirmPendingFullRestoreAsync(string archivePath | markerId)` 增加身份参数并在不匹配时返回 false；快照行按钮纳入统一 `_isRestoring` 门。该条是 round-17 `DEF-144` 的视图层触发器，与台账 `DEF-144` 关联登记。

---

## §5 R20-S1-02（scoped 恢复「先删后拷」）—— 维持 P2

**复核证据（`src/DeskBox/Services/DeskBoxDataBackupService.cs`）**
- `:1480-1491`：按域枚举 live 文件并 `File.Delete(liveFile)`（`:1489`）——**先删**；
- `:1493-1504`：再从 staging 逐文件 `File.Copy(..., overwrite: true)`（`:1503`），取消检查 `:1495` 在拷贝循环内；
- `:1535-1537`：`catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }` —— 直接 rethrow，**不经过** `:1545` 的 `ApplyAttemptCount + 1` 记账；
- `:1546-1556`：非取消异常在达到 `MaxScopedRestoreApplyAttempts` 时连标记与 staging 一起删除并返回失败。

**结论**：维持 **P2**。取消点落在「域内 live 已删、staged 未拷完」之间时，用户数据在该域内是**部分缺失**状态；标记仍在（取消不记账）→ 下次启动会重试并补齐，因此是可恢复不一致而非永久丢失，故不升 P1。修法：先拷到同目录临时名再原子替换，或把删除延后到拷贝全部成功之后。
---

## §6 R20-S2-01（会话深度被清零却不通知订阅者）—— 维持 P2，但「永久关闭」表述需修正

**复核证据（`src/DeskBox/Services/WidgetSessionManager.cs`）**
- 通知点只有 4 处：`:76`（`ForceResetInteractions`）、`:117`（`BeginInteraction` 深度 0→1）、`:151`（`EndInteraction` 深度 1→0）、`:180`（复位后对账）。
- 清零却不通知：`MarkDesktopResting`（`:81-86`）与 `MarkHidden`（`:99-104`）都直接 `_interactionDepth = 0; ClearPostResetSwallowTracking(); SetState(...)`，**没有 `OnInteractionDepthChanged()`**。对照 `ForceResetInteractions`（`:73-78`）同样清零但**有**通知 → 是漏项而非设计。

**后果修正**：订阅者（`App.xaml.cs:1516-1532` 的 `DisplayTopologyGate` `UserInteraction` reason、`WidgetManager.ZOrder.cs:478-518` 的交互泄漏看门狗）会继续按「交互中」处理；但由于下一次 `BeginInteraction`→`EndInteraction` 会在 1→0 时补发通知（`:117`/`:151`），状态**会在下一次完整交互后自愈**，不是报告所述「永久关闭」。

**结论**：维持 **P2**（一次拓扑变化/看门狗窗口被静默跳过，可自愈），修法一行：两个方法在清零后补 `OnInteractionDepthChanged()`（并考虑只在清零前深度 > 0 时通知）。总报告正文需把「永久关闭」改为「持续到下一次完整交互结束」。
---

## §7 R20-S1-03（`restore-rollback/` 孤儿）—— 维持 P2，但触发机制需修正

**复核证据（`src/DeskBox/Services/DeskBoxDataBackupService.cs`）**
- 恢复入口在启动链**很早**的位置：`src/DeskBox/App.xaml.cs:1232-1235`（`RunOptionalStartupStepAsync("apply-pending-restore", ...)`），随后才在 `:1243-1245` 判定 `hadSettingsBeforeStartup`、`:1251` 读备份选项、之后才加载设置。
- `ApplyPendingRestoreAsync` 内 `:1282` `TryRecoverStrandedRollback()`、`:1283` `PruneStalePreRecoveryParkedDirectories()` **都先于** `:1285` 的 marker 存在性检查 → 即使上一轮失败时已把 marker 删掉（`:1375` `DeletePendingRestoreCore()`），下次启动仍会尝试恢复。
- 失败链：`:1338-1341` 把 live 目录 `Directory.Move` 到 `restore-rollback/<id>/data` → `:1343-1346` 把 staged 换进 live → 若抛异常，`:1349-1352` 反向搬回 → 再 `throw` → `:1372-1376` 记日志、`DeletePendingRestoreCore()`、返回失败。

**机制修正（报告原文说「默认回填的 settings.json 也算用户数据」，在正常时序下不成立）**
- 正常启动时 `:1282` 早于设置加载，因此**本会话尚未写出 `settings.json`**；只有当上一轮失败后用户/其他路径已把 live 目录重建出用户文档时，`HasUserDocuments` 才会为真。
- 真正的永久孤儿路径是：`TryRecoverStrandedRollback` 内部 `catch (IOException or UnauthorizedAccessException)`（`:2546-2550`）**只记日志就返回**，随后本会话正常启动并写出 `settings.json`/`widget-layout.json` → 之后每次启动 `HasUserDocuments(live)` 恒为真 → 恢复分支永远早退 → `restore-rollback/` 副本**再也不会被搬回**，而库存/UI 只枚举 `.zip`（`PruneStalePreRecoveryParkedDirectories` 只清 `<data>-pre-recovery-*`），用户无任何出口。

**结论**：维持 **P2**（需一次瞬时 IO 失败 + 用户重新使用应用才会成孤儿，非必现；但一旦成立即用户数据静默不可达）。修法建议：恢复失败时把 rollback 目录登记进"待恢复"清单并在 UI/诊断包暴露；或把恢复判定从"live 无用户文档"改为"rollback 存在且 marker 已消失"。
---

## §8 R20-S1-01（更新下载总超时逃逸）—— 维持 P2，但"必然抛出"需修正为"取决于取消落点"

**证据（`src/DeskBox/Services/AppUpdateService.cs`）**
- `:409-411` `using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); overallCts.CancelAfter(OverallDownloadTimeout); CancellationToken linkedToken = overallCts.Token;`
- 四个 catch 过滤器：`:464` `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)`、`:469` `catch (TimeoutException)`（注释：单次读取超过 `ReadChunkTimeout`）、`:479` `catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)`、`:484` `catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)`。

**机理修正**
- 若总超时在 `:413` 的 `_httpClient.GetAsync(...)` 期间触发，`HttpClient` 抛的是 `TaskCanceledException`（派生自 `OperationCanceledException`）→ 被 `:479` 的 `ex is TaskCanceledException` **接住**，不会逃逸。
- 只有当取消落在 `:427-442` 的**响应体读取**（`ReadAsStreamAsync` / 循环里的 `ReadAsync(...).WaitAsync(ReadChunkTimeout)`）期间，抛出的才是裸 `OperationCanceledException` → `:464` 的 `when` 为假、`:469`/`:479`/`:484` 都不匹配 → **逃逸**。
- 结论：缺陷成立（慢链路 + 大文件更易命中读取阶段），但"必然抛出"表述过强。**维持 P2**（静默失败、`.tmp` 残留），修法不变：在 `:320-333` 的 `try/finally` 补 `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)` → 记日志 + 返回 `Failed` + 清理临时文件；或在 `:464` 的过滤器改为无条件捕获并区分"用户取消"与"总超时"两种文案。

**对方案 B1 的影响**：修法不变，但验收标准改为"总超时落在读取阶段时必须得到可见失败"，而不是"任何超时都失败"。
---

## §9 R20-S10-02（更新器 fail-open）—— 维持 P2，修法按复核意见落到"检查点位置 + 结局白名单"

- 复核指出的两个约束都已满足：检查点位于 `src/DeskBox.Updater/Program.cs:91`，在 `--restart-only` 分支（`:61-71`）**之后**；失败路径走 `RestartAfterIncompleteUpdate(options, "failed")`，退出码 `InstallerHashMismatchExitCode = 9` 经 `GetIncompleteUpdateOutcome` 映射为 `"failed"`（在应用侧结局白名单内）。
- 复核称"服务侧 `:551-555` 是死守卫"成立：应用内安装路径恒有 `_lastDownloadedSha256`（`:337/:351-353`），`SettingsViewModel.AboutAndUpdates.cs:430` 也只从内存字段取路径，不存在"手动选安装包"的旁路。因此本次改动**不改变既有可用路径**，只把"摘要丢失时静默跳过校验"变成"拒绝安装"。
- 新增 `<installer>.sha256` 旁文件是防御性冗余：一旦将来把下载路径持久化（例如重启后仍可安装），摘要仍然存在。

## §10 R20-S3-03（本地备份恢复无互斥/无身份绑定）—— 维持 P2，服务层与视图层同修

- 视图层：`SettingsWindow.Maintenance.cs` 的 `RestoreDataBackupFromPathAsync` 加 `_isRestoring` 守卫（快照行 `:478-486` 与 picker 入口 `:189` 都走同一方法，只禁两个按钮不足以阻止重入）。
- 服务层：`DeskBoxRestorePreparation` 增加 `ArchivePath`/`PreparedAtUtc`（来自 `PendingRestoreMarker` 的两个字段），`ConfirmPendingFullRestoreAsync` 增两个可选参数并在不匹配时记日志 + 返回 false。`App.xaml.cs:4904` 的启动期确认与全部既有测试调用保持无参形式，行为不变。
- 未采纳"把 `:545 DeletePendingRestoreCore()` 改为拒绝覆盖"：两次连续 prepare 是合法用法（用户改选另一个快照），身份绑定已经覆盖了"确认 A 却应用 B"的不可逆面。

## §11 R20-S9-01 / R20-S9-10 —— 已修，均为机械改动

- `ShellUnelevatedLaunch.cs`：`ref int lpSize` → `ref IntPtr lpSize`（`PSIZE_T`），调用处 `IntPtr attributeListSize = IntPtr.Zero`，`Marshal.AllocHGlobal(IntPtr)` 重载自然匹配。
- `DragDropPermissionNativeMethods.cs:49` 的同名声明一并改正（全仓无调用点，但正是被拷进 `ShellUnelevatedLaunch.cs` 的错误样板）。
- `JumpListNativeMethods.cs`：`SetCurrentProcessExplicitAppUserModelID` 去掉 `SetLastError = true`（HRESULT 入口不设 last error，`SetLastError` 只会让未来调用者读到陈旧值）。
## 12. R20-S7-05（store 丢弃 load-source）→ **P3**（不修代码）

- 报告结论：`ResilientJsonStore.LoadAsync<T>`（`ResilientJsonStore.cs:51-63`）丢弃 `Source`，调用方无法区分「主文件正常」「来自 `.bak`」「读失败后默认值」，可能把整份文档覆盖成残缺副本。
- 复核发现**已有两层缓解**，覆盖全部 7 个调用点：
  1. **读失败已登记保留**：瞬时读失败（`IsTransientReadFailure`）在 `ResilientJsonStore.cs:92` 写入 `s_unreadablePrimaries[storePath]`，而保存路径 `:366` 调 `PreserveUnreadablePrimary`（`:228-247`）在覆盖前把主文件改名成 `<store>.unreadable-<ts>`，并 `PruneUnreadableAsides` 限 3 份；
  2. **反序列化失败已隔离**：`:114`、`:162` 走 `QuarantineCorruptFile`，不会静默覆盖。
- 因此「读失败 → 默认值 → 覆盖」的破坏链在 store 层已被截断；残余风险仅是调用方看不到来源、日志里无法区分，属可观测性问题。
- 结论：**P2 → P3**，不新增逐 store 写策略框架（那会为已缓解的风险引入 7 处行为分叉，违背务实原则）。台账 `R20-S7-05` 行状态改为「复核降级 P3」。

## 13. R20-S7-06（`SaveAsync` 无条件广播 `SettingsChanged`）→ **P3**（不修代码）

- 报告结论：`SettingsService.cs:1154-1157` 在写盘失败时仍广播 `SettingsChanged`，让订阅者以为磁盘已更新。
- 复核发现**失败有独立通道**：`PersistenceFailed`（`:483` 声明，`:1216`/`:1308`/`:1332` 触发）已把写盘失败上报给 `App`，后者按 5 分钟节流弹 `Settings.Persistence.SaveFailedTitle/Body`。
- 而 `SettingsChanged` 的 16 个订阅者（`WidgetManager`、`ContentWidgetWindow`、各 WidgetViewModel、`SettingsViewModel` 等）语义是「内存设置已变，请刷新界面」——失败时内存确实已变，抑制广播会让界面停留在旧值，比现状更糟。
- 结论：**P3，不修**；若要更精确，可后续拆成 `SettingsChanged` / `SettingsPersisted` 两个事件（记录为架构债，不列入本轮）。

## 14. R20-S4-01（Todo 命令一律 `return true`）→ **P3**（不修代码）

- 报告结论：12+ 个变更命令 `await SaveAsync(); return true;`，成功语义与落盘脱钩。
- 复核发现：`TodoWidgetViewModel.SaveAsync()` 已是 `Task<bool>`（`TodoWidgetViewModel.FilteringAndAppearance.cs:84-115`），且**失败时内部 catch → `App.Log` → 触发 `SaveFailed`**（用户可见横幅 + 重试按钮，R20-S6-02 的整改产物）；`DetailAndAttachments.cs:254-258` 已示范事务性调用点检查返回值。
- 若把 12 个命令改成返回 `false`：界面此时**已经**应用了内存变更，返回 false 只会让调用方困惑（回滚则与「内存权威、下次保存补齐」的设计冲突）。
- 结论：**P3，不修**；真实可改进点是给这些命令加 `SaveFailed` 已覆盖的提示，无需改返回值。

## 15. 第二批修复（2026-10-27，4 条）

| 编号 | 文件 | 修法 |
|---|---|---|
| `R20-S1-02` | `Services/DeskBoxDataBackupService.cs:1482-1522` | 域恢复改为「逐文件写 `<dest>.restore-tmp` → `File.Move(overwrite: true)`」，全部成功后才删除快照中不存在的 live 文件；取消/IO 失败不再留下「已删未拷」的空洞 |
| `R20-S5-02` | `Controls/WidgetShellContentHost.cs:399-419` | `_completeTransition()` 外包 try/catch 并记日志，异常不再让 `_activeTransition` 永久非空 |
| `R20-S8-01` | `Services/SettingsService.cs:2821-2831` | 归一化前 `settings.Widgets ??= []` + `RemoveAll(widget => widget is null)`，单个 null 元素不再让整份设置回默认 |
| `R20-S6-06` | `Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:17-21/274-285` | `_notesSaveGate.WaitAsync()` 改为 10 秒上限的 `WaitAsync(timeout)`，超时记日志并跳过本次保存（编辑框保留文本、定时器会重试） |

- 门禁：`DeskBox` 构建 **0 错误 / 20 警告**（与基线一致）；全量测试见 §16。
- 过程中被编译器拦下 1 次：`DetailNotesAndSteps` 的方法返回 `Task<bool>`，超时分支最初写 `return;` → CS0126，改 `return false;` 后通过（同时解释了随后那批 XAML 报错是 C# 编译中断导致的级联噪声）。
## 16. R20-S5-02（`_completeTransition` 抛异常致宿主卡死）→ **撤回，P3/伪缺陷**

- 报告结论：`WidgetShellContentHost.CompleteTransition` 在 `_completeTransition()` 抛异常时不会清 `_activeTransition`，此后 `PrepareContentAsync` 永久抛 `InvalidOperationException`。
- **反向求证（被既有契约测试直接推翻）**：`tests/DeskBox.Tests/WidgetShellContentHostTests.CompletePresenterFailure_RemainsRollbackCapable` 明确断言 `transition.Complete()` **必须抛** `InvalidOperationException`，且随后 `transition.Rollback()` 能恢复原内容——"抛出 + 回滚"是设计契约，不是缺陷。
- 两处调用点都已 catch 并回滚：`Views/ContentWidgetWindow.ContentSwitching.cs:347-388`（`CompleteAsync`）与 `:398-420`（`CompleteCore`），均在 catch 里调 `_hostTransition.Rollback()`；`RollbackTransition` 会把 `_activeTransition` 置空 → **不存在永久卡死路径**。
- 我最初按报告加了 try/catch 吞异常，结果当场被该契约测试拦下（`CompletePresenterFailure_RemainsRollbackCapable` 失败），已**完全回退**，仅保留一行说明性注释。
- 结论：**撤回该条立案**（台账记「复核撤回」）。教训：对"异常传播"类结论必须先看既有契约测试，它们往往就是设计意图的书面化。

## 17. 第二批修复引发的 3 个门禁回归（已修）

| 失败测试 | 原因 | 处置 |
|---|---|---|
| `WidgetShellContentHostTests.CompletePresenterFailure_RemainsRollbackCapable` | 我的 S5-02 改动吞掉了 presenter 异常，违反"抛出 + 回滚"契约 | 回退该改动（§16） |
| `ModuleBoundaryContractTests.DestructiveFileOperations_StayInsideOwnedDomains` | S1-02 新增 1 处 `File.Move`（原子替换），破坏性文件操作计数 12 → 13 | 显式上调清单并注明理由 |
| `SettingsSliceOwnershipContractTests.FacadePassthroughAccess_OnlyShrinks` | S8-01 新增 2 处 `settings.Widgets` 切片访问，门面直通计数 623 → 625 | 显式上调清单并注明理由 |

- 定向复跑（`~WidgetShellContentHost|~ModuleBoundary|~SettingsSliceOwnership|~DataBackup|~TodoWidget`）：**182 通过 / 1 失败 / 183**，唯一失败是既有的未跟踪文件基线（`ScreenshotAnnotationRasterizer.cs` 12 处 P/Invoke）。
## 18. 第二批门禁结果（全量）

- `dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore -p:Platform=x64` → **6204 通过 / 11 失败 / 1 跳过 / 6216**，与 R18/R19 收尾基线**逐条一致**（11 条均为沙箱令牌写 `%LOCALAPPDATA%`/`HKCU` 与未跟踪文件 `ScreenshotAnnotationRasterizer.cs` 的既有噪声）。
- 累计本批已修 **7 条**：`R20-S9-01`、`R20-S9-10`、`R20-S10-02`、`R20-S3-03`、`R20-S1-02`、`R20-S8-01`、`R20-S6-06`；复核改判 **3 条降 P3**（`S7-05`、`S7-06`、`S4-01`）、**1 条撤回**（`S5-02`）。
- 尚未实施（留待下一轮，均已写进 `R20-remediation-plan.md` §6.6）：`S1-01`、`S1-03`、`S1-04`、`S1-06`（已闭环待台账）、`S2-01..S5`、`S3-01/02`、`S4-02/03/04/06`、`S6-01..05/07`、`S7-01..04/07/08/11`、`S8-02..06`、`S9-02/03`、`S10-01/03/04`。
## 19. 第三批：`R20-S1-01` 修复 + `R20-S1-04` 修复

- **`R20-S1-01` 已修**（`src/DeskBox/Services/AppUpdateService.cs`）：`DownloadUpdateCoreAsync` 在 `HttpRequestException or TaskCanceledException` 过滤器之后新增 `catch (OperationCanceledException)`——`OverallDownloadTimeout` 取消的是 **linked token** 而非调用方 token，`FileStream.WriteAsync`/`ReadAsync` 会抛裸 `OperationCanceledException`，既不匹配 `when (cancellationToken.IsCancellationRequested)` 也不匹配 `TaskCanceledException` 过滤器 → 直接逃出方法（无结果、无 `.tmp` 清理），而调用方 `DownloadUpdateAsync:321-333` 只有 `try/finally`。新增分支归类为 `AppUpdateDownloadFailureKind.Network`（"The download timed out and was aborted."）并 `TryDelete(tempPath)`。
- **`R20-S1-04` 已修**（`src/DeskBox/Services/WebDavBackupTransport.cs:169-186`）：`ResolveUri` 先切分再逐段拒绝 `.` / `..`（抛 `ArgumentException`），再逐段 `EscapeDataString`。原实现直接 `new Uri(baseUri, escaped)`，点段会被 URI 归一化掉，`RemotePath` 或服务端回读的快照名若含 `..`，保留清理的 `Delete` 会落到配置目录之外。
- **`R20-S1-03` 复核后降级（P2 → P3，不作代码改动）**：`ApplyPendingRestoreAsync` 开头无条件调 `TryRecoverStrandedRollback()`（`DeskBoxDataBackupService.cs:1284`，`App.xaml.cs:1235` 经 `RunOptionalStartupStepAsync` 每次启动都调用），且该门控用的是 `HasUserDocuments(DataDirectory)`，而 `DataDirectory` 在失败场景下**不存在** → `HasUserDocuments` 在 `:2668-2671` 直接返回 `false` → 恢复路径照常执行。报告设想的"settings.json 默认回填导致门控 return"不成立：该步骤在设置加载之前。残余风险仅为「用户恢复后已在空目录产生新文件」这一保守跳过（会记日志），故降 P3。
- **`R20-S8-06` 复核后撤回（伪缺陷）**：声称的 `MsnWeatherResponse.Cap` 显式 null → `WeatherCodeMapper` `description.Trim()` NRE 不存在。全文件只有一处 `Trim()`（`Helpers/WeatherCodeMapper.cs:138`），其前置 `:132-135` 已有 `if (string.IsNullOrWhiteSpace(description)) return -1;`；`MsnDescriptionOrIconToWmoCode`（`:208`）先调 `DescriptionToWmoCode` 拿 -1 后回落到 icon 映射。null `Cap` 只会走图标回退，不会抛异常。
## §20 R20 第四批（S3-02 对话框协调器 + 第三批门禁）

- **R20-S3-02 落地**：`src/DeskBox/Views/SettingsWindow.DataTools.cs` 的 `ShowInfoDialogAsync` 改为 `return ShowDialogWhenFreeAsync(() => SettingsRoot.XamlRoot is null ? null : new ContentDialog { … })`；返回类型从 `async Task` 变为 `Task`（`Task<ContentDialogResult>` 协变），30+ 个调用点无需改动。协调器 `SettingsWindow.DialogCoordination.cs:18-64` 自带 XamlRoot 判空、最多 12 次 250ms 重试、`InvalidOperationException` 与 `COMException 0x80000019` 兜底。
- **门禁**：构建 0 错误 / 20 既有警告；全量 **6204 / 11 / 1 / 6216** 与 R18/R19/R20 前批基线逐条一致。11 条失败 = `DesktopOrganizationTests`×5（沙箱无法访问 `%LOCALAPPDATA%`）、`QuickCaptureServiceTests`×3、`FileDragSafetyTests`×1、`StartupRegistryAccessTests`×1（HKCU 拒绝）、`ModuleBoundaryContractTests.PlatformInterop`×1（未跟踪文件 `ScreenshotAnnotationRasterizer.cs` 的 12 处 P/Invoke）。
- **flaky 记录**：`FeatureWidgetsSettingsCoordinatorTests.MusicAndMiscWrites_PersistThroughTheEditorSeam_AndSkipUnchangedSaves` 在并行全量下单条失败，单跑 6/6 通过 → 与本次改动无关。
## §23 第五批：V5 复核结论落地（2026-10-27）

| 条目 | 处置 | 证据 |
|---|---|---|
| `V5-01`（P2，删除失败无反馈） | **已修** | `WidgetManager.RemoveWidgetAsync` 改为 `Task<bool>`（`src/DeskBox/Services/WidgetManager.cs:2176` 起，失败分支 `return false`、成功路径 `return true`，`finally` 仍按 `persistFailed` 保留墓碑）；`src/DeskBox/Views/ContentWidgetWindow.Commands.cs:1007-1030` 收到 `false` 时复位 `_isCloseWidgetPending` 并 `ContentWidgetShell.ShowFeedback(new WidgetFeedbackRequest(T("Widget.DeleteWidgetFailed"), Error, "widget-delete-error"))`；`RemoveGlanceWidgetAsync`（`WidgetManager.FeatureWidgets.cs:583`）显式丢弃结果并注明理由 |
| `V5-03`（P2，`nodevice` 互认自有） | **已修** | `src/DeskBox/Services/CloudBackupService.cs`：新增 `internal static string? OwnedDeviceSuffix`（身份缺失返回 null）、`private const string LegacyDeviceSuffixPlaceholder = "nodevice"`，`CurrentDeviceSuffix` 仅用于**命名**，`IsOwnedSnapshotName` 改用 `OwnedDeviceSuffix`——身份缺失时返回 false，即**不认领任何快照**，两台同类设备不会互删备份 |
| `V5-02`（P2，换机后旧快照永不删除） | **记录不修（设计取舍）** | 先实现了"180 天后清理非自有快照"，被既有契约测试 `CloudBackupTransportTests.RunBackupNow_PrunesRemoteBeyondRetention`（断言他设备快照永不删除）否决。复核该测试代表的产品意图后判定：**删除对端机器的唯一备份是比"云端增长"更坏的失败**，故撤回实现，在 `ApplyRetentionAsync` 的非自有分支写明取舍，并保留"仅删除本机快照"的 R19-S1-06 契约。缓解手段：用户可在远端手动清理；`App.Log` 每次运行都会记录 `Retention kept N snapshot(s) that this device does not own.`，异常增长可见 |

- 门禁：`DeskBox` 构建 0 错误 / 20 既有警告；定向 `~CloudBackup|~WidgetManager|~DataBackup` **234 通过 / 0 失败**。
- 影响面：`RemoveWidgetAsync` 签名变更仅 3 个调用点（`WidgetManager.cs:2397` 丢弃、`FeatureWidgets.cs:583` 显式丢弃、`ContentWidgetWindow.Commands.cs:1009` 使用结果），无测试直接断言其返回类型。