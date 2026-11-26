# R21 整改方案（v1）复核报告

- 复核对象：`docs/quality/rectify/R21-remediation-plan.md`（105 行，mtime 2026-10-27 11:07:46）
- 复核依据：`docs/quality/rounds/round-21/` 下 S1–S10 报告、`docs/quality/defect-ledger.md` 的 round-21 段（`### round-21` 起于 :1232，追加段起于 :1325）、以及**代码现状**
- 复核方式：纯静态。逐条把方案写的位点回到代码核对，不运行、不构建、不改源码
- 复核人：独立复核员（第 6 次整改方案复核）

## §0 复核结论

**需修订后实施：阻断项 8 条。** 方案的分批骨架、定级口径、门禁设计都可以用，但有 8 处必须先改：2 处修法本身修不掉根因（`R21-S2-01` 的 try/finally、`R21-S3-01` 的 null 复位），1 处对缺陷的定性与改动边界都不准（`R21-S1-01`），1 处设计在当前契约下无法直接落地（`R21-S8-01` 方案 B），1 条 P2 完全没有归属（`R21-S4-02`），1 条内容与真实缺陷对不上（`R21-S3-06`），1 条与 §1 自相矛盾（§3 不修清单第 3 条），以及**7 条已在工作区落地的条目仍被列为待修**。

需要单独说明的一点：抽查的 5 条 P2 **没有发现伪缺陷**——问题不在「无中生有」，而在「方案状态陈旧」与「修法精度不足」。

## §1 阻断项

### 阻断 1 · 方案声称「已修 3 条」，工作区实际已落地 10 条（7 条仍被列为待修）

**方案原文**
- :5 「前置：本轮汇总期间已修 3 条（`R21-S4-01` P1、`R21-S8-02` P2、`R21-S3-02` P2），已过构建与定向测试，不在本方案重复」

**实际问题**
工作区已有 17 处 `R21-S*-**` 修复标记，覆盖 10 个条目；方案只承认 3 个，其余 7 条仍在 B1/B2/B4/B6 里作为待办列出。实施者按方案执行会重复改一遍，并与 271 项 WIP 中同名文件的未提交改动直接冲突。

**证据**

| 条目 | 已落地位点 | 方案中的位置 |
| --- | --- | --- |
| `R21-S7-01` | `src/DeskBox/Services/SettingsMigrationService.cs:394-397`（`settings.Widgets ??= [];` 在 :397） | B1 :22「`:397` 前补」 |
| `R21-S7-02` | `MusicSettingsStore.cs:49/:139`、`SettingsMigrationService.cs:832-840`（失败即 throw，检查点停在 v9） | B1 :23 |
| `R21-S7-03` | `SettingsService.cs:1425-1428`、`:1453-1454`（两处 `Flush(flushToDisk: true)`） | B1 :24 |
| `R21-S1-02` | `DeskBoxDataBackupService.cs:584-588`、`:736`（先 `ValidateRestoreData` 再 `DeletePendingRestoreCore`） | B1 :20 |
| `R21-S6-01` | `QuickCaptureSurfaceContent.xaml.cs:37`、`:1539` | B4 :53 |
| `R21-S6-02` | `TodoWidgetContent.DetailNotesAndSteps.cs:277-291` | B2 :38 |
| `R21-S9-01` | `NativeDropTarget.cs:2213-2225`（`bufferSize < sizeof(uint) + descriptorSize` 提前 return） | B6 :63 |

文件 mtime 显示这些改动早于方案（`SettingsService.cs` 11:04:21、`MusicSettingsStore.cs` 11:05:25、`SettingsMigrationService.cs` 11:05:31、`NativeDropTarget.cs` 11:09:07，方案 11:07:46）——不是「方案写完代码又变了」，是方案漏了核对。

**建议**
B1/B2/B4/B6 增加「实施状态」列（`待修` / `已修（文件:行）` / `已修待验`），先做一次全仓 `grep R21-S` 对账再开工。已落地条目降级为「验证项」：只补回归测试与复审，不再改代码。

### 阻断 2 · `R21-S4-02`（P2）不在任何批次

**方案原文**
无——B1 到 B6 均无此 ID。

**实际问题**
`R21-S4-02` 是 S1–S8 中**唯一没有被任何批次收口的 P2**（19 条未修 P2 覆盖 18 条）。它也是本轮最贴近用户数据的 P2 之一。

**证据**
- `docs/quality/defect-ledger.md` round-21 段：`R21-S4-02` = P2「开始一次拖拽（即使随即取消）即永久把控件切到『手动排序』并落盘」，状态待修
- 批次覆盖核算：B1 含 5 条 P2（S1-01、S7-01、S7-02、S7-03、S8-01），B2 含 8 条（S2-01…04、S5-01、S3-01、S3-03、S6-02），B3 含 2 条（S6-03、S7-05），B4 含 3 条（S6-01、S7-04、S7-06）= 18；S4 的 16 条里只有 S4-01（已修）与 14 条 P3（B5）+ S4-05（B3）

**建议**
补进 B2（同为「一次手势永久改变状态」类）或单列 B7。修法方向：把「切换手动排序」从拖拽起点移到「首次真正移动元素」时，或取消路径回滚 `SortMode` 并抑制落盘。

### 阻断 3 · `R21-S1-01` 的定性与边界都不准：数据完整性已被守住，方案却在改一个不影响数据的点

**方案原文**
- :19 「改为抛不带结果集的 `FileTransferCanceledException`……**优先做前者**：语义最直白、改动面最小（1 处抛出 + 3 处消费者判空分支）」，风险列「中：3 个消费者需同步处理空结果集」
- :84 「现状：取消在传输层是『立刻抛』，在业务层却是『已完成的子集』」
- :86-87 「方案 B：给 `FileTransferResult` 加 `IsCompleted` 字段……改动面更大但语义更显式。Lead 建议 **A**」

**实际问题**
1. **数据完整性路径已经守住了。** 任何「目标已写、源未删」的结果在进入持久化记账前都会被 `FileService.IsCompletedShellMove` 拦下：`DesktopOrganizationTransaction.cs:115`（`RecordCompleted` 第一行）、`DesktopOrganizationTransaction.Restore.cs:414`、`FileService.ShellTransfer.cs:264`/`:276`/`:796` 都在用它。所以 §2.2 把它当「结构性缺陷、需裁决」偏重；按代码现状，取消语义剩下的后果只有两处 UI 记账。
2. **真正未守住的是两处，方案一处都没点。** `FileSurfaceContent.xaml.cs:4475` `importedItemCount += ex.CompletedResults.Count;` 把「源仍在」的条目计入导入数；`WidgetViewModel.Operations.cs:535-552` 用 `ex.CompletedResults` 构造 `canceledMovedPaths` 后从列表移除，未按源存在性过滤。方案列的「3 处消费者」里 `OrganizerService.cs:200-208`（`Count > 0` + `All(...)`）与 `FileSurfaceContent.xaml.cs:4478-4482` 本来就过滤，`WidgetViewModel` 才是真缺口。
3. **携带结果集的异常是 4 个，不是 1 个。** 实现 `IFileTransferWithCompletedResults` 的有：`FileTransferSourceCleanupException`（`FileService.cs:124-144`）、`FileTransferSourceChangedException`（`:178-196`）、`FileTransferCanceledException`（`:198-214`）、`FileTransferPartialFailureException`（`:307-322`）。只改 Canceled，另外三类的 `CompletedResults` 仍可能装「源未删」的结果，语义在四类之间不一致。
4. **方案 A 必须先加 ctor，且加了也不改行为。** `FileTransferCanceledException` 只有一个带结果集的 ctor；抛空集后三处 UI 消费者都不会进入任何分支（`when (...Count > 0)` / `Count > 0`），所以「改动面最小」成立——但也等于只改「异常里带不带那个元素」，两处真缺口照旧。

**证据**
- `FileService.TransferProgress.cs:1041` 判取消、`:1046-1050` 抛携带单元素结果集的异常、`:1052-1059` 用 `CancellationToken.None` 删源
- `FileService.cs:1624-1628` `internal static bool IsCompletedShellMove(string sourcePath, string destinationPath)` = `(File.Exists(dst) || Directory.Exists(dst)) && !File.Exists(src) && !Directory.Exists(src)`
- `FileService.cs:198-214`：`FileTransferCanceledException` 只有 `(IReadOnlyList<FileTransferResult> completedResults, CancellationToken cancellationToken)`
- S1 报告 :191 把 `FileTransferSourceCleanupException` 列为同根位点要求一并处理

**建议**
把 S1-01 从「结构性缺陷、需裁决」降为「语义一致性 + 计数修正」，方案 A 保留但改写：
- 新增无参 ctor `FileTransferCanceledException(CancellationToken)`，`CompletedResults` 返回空数组；
- 明确「`CompletedResults` 只承载源已删除的结果」这一契约，本轮让 Canceled 与 PartialFailure 一致，另两类记债务；
- 真正动数据的只有两行：`FileSurfaceContent.xaml.cs:4475` 的计数改为按 `IsCompletedShellMove` 过滤后计数；`WidgetViewModel.Operations.cs:535-552` 的集合构建加同样过滤（直接复用 `FileService.IsCompletedShellMove`）。
- 方案 B 的成本评估需要重算：一个 `IsCompleted` 字段能一次覆盖四类异常，反而比「四类各加空集语义 + 两处 UI 过滤」更省，建议重新比较后再定，不要以「改动面更大」为由直接排除。

### 阻断 4 · `R21-S8-01` 方案 B 在当前契约下无法落地；方案 A 判据过宽

**方案原文**
- :79 「把只读判据从『绑定成功』改为『文件 `schemaVersion` > 支持版本』这一**独立于反序列化的判据**（读文件头或用宽松模型解析出 `schemaVersion`）。**代价**：需要一次额外的宽松解析」

**实际问题**
`ResilientJsonStore` 对外的加载结果**不携带原始 JSON**，`SettingsService` 层拿不到任何可以做「宽松解析」的输入。方案把这一步写成「需要一次额外的宽松解析」，但没有指出它必须改动 store 的返回契约——这是 1 处契约改动 + 3 个 store 的连带影响，不是「额外一次解析」。

方案 A 另有一个判据缺陷：`DefaultAfterFailure` 同时覆盖「文件存在但内容损坏」和「瞬时 IO 失败」（`ResilientJsonStore.cs:92` 的 `s_unreadablePrimaries[storePath] = 0` 分支），走 A 会让一次瞬时 IO 失败把整个会话变成只读。

**证据**
- `ResilientJsonStore.cs:14-16`：`internal sealed record ResilientJsonLoadResult<T>(T Value, ResilientJsonLoadSource Source);` —— 只有 `Value` + `Source`，无 raw 文本、无 `schemaVersion` 探测
- `ResilientJsonStore.cs:79-126`：`primaryJson` 是方法内局部变量，反序列化失败即丢弃，返回 `(默认值, DefaultAfterFailure)`
- `SettingsService.cs:856-858` 只读判据来自 `loadResult.Value.SchemaVersion`；`:840-842` `loadedFromDisk = loadResult.Source is Primary or Backup`
- `WidgetLayoutStore.cs:158-161` + `:98 CanWrite` 同根（失败时 `_loadedSchemaVersion` 保持 0 → 可写）

**建议**
方案 B 改写为两步，并写明契约改动：
1. `ResilientJsonLoadResult<T>` 增加 `int? RawSchemaVersion`（在 store 内用 `JsonDocument` 只读顶层 `schemaVersion` 整数，不反序列化整个对象），失败路径也填；`SettingsService` 与 `WidgetLayoutStore` 改用 `RawSchemaVersion > CurrentSchemaVersion` 判定只读。
2. 瞬时 IO 失败与内容损坏要区分：`RawSchemaVersion` 为 null 时**不**置只读（沿用现有可写），仅当读到的版本号确实更大时置只读。
这样方案 A 可以作为「`RawSchemaVersion` 读取本身失败」的兜底保留，但不再是主判据。测试要覆盖三种输入：版本更大但字段未知、内容损坏、瞬时 IO 失败。

### 阻断 5 · `R21-S3-01` 的修法既修不掉根因，又会引入 NRE

**方案原文**
- :36 「引导页持久化链失败时把 `_featureWidgetSelectionUpdateTask` 复位为 `null`，允许重试」

**实际问题**
1. **复位为 `null` 会 NRE。** 字段是非空 `Task`，且 `OnboardingWindow.xaml.cs:324` 直接 `await _featureWidgetSelectionUpdateTask;`——`await null` 抛 `NullReferenceException`，等于把一个「完成/跳过双失效」换成「引导页直接崩」。
2. **复位不是根因。** 根因是 `catch` 块里的第二次 `SaveAsync()` 没有保护：它抛出后新 Task 又是 Faulted，复位字段后下一次仍会被同一条 catch 路径毒化。报告的核心修法（catch 内自吞）在方案里完全没有出现。

**证据**
- `OnboardingWindow.TaskFlow.cs:300` `_featureWidgetSelectionUpdateTask = PersistFeatureWidgetSelectionAfterAsync(_featureWidgetSelectionUpdateTask, kind, toggle.IsOn);`
- `OnboardingWindow.TaskFlow.cs:331`（catch 块内）`await _settingsService.SaveAsync();` 无 try 保护
- `OnboardingWindow.xaml.cs:50` 字段声明为非空 `Task ... = Task.CompletedTask;`；`:324` `await _featureWidgetSelectionUpdateTask;`
- S3 报告 :168-218 修法：catch 内二次 SaveAsync 必须自吞（try/catch + `App.Log`），外加「赋值前若 `IsFaulted || IsCanceled` 则复位为 `Task.CompletedTask`」

**建议**
按报告原样写：「catch 内二次 `SaveAsync` 包 try/catch 自吞并记日志；`PersistFeatureWidgetSelectionAfterAsync` 入口处若 `previousUpdate.IsFaulted || IsCanceled` 则 `previousUpdate = Task.CompletedTask`」——**不复位为 null**。回归测试：注入一个会抛的 SaveAsync，断言「完成」按钮仍能推进 `HasCompletedOnboarding`。

### 阻断 6 · `R21-S2-01` 的修法是无效动作（try/finally 不吞异常）

**方案原文**
- :31 「`PersistCompletedWidgetResize` 用 `try/finally` 保证缩放清理链执行，交互深度必定归零」

**实际问题**
`CommitInteractiveResizeBounds` **已经**是 try/finally（`:721-728`，finally 只复位 `_deferInteractiveResizeConfigUpdates`）。finally 不会吞异常，`PersistCompletedWidgetResize` 在 `:723` 抛出后仍会向上展开，`:739-747` 的八项清理（含 `:742 EndWidgetBoundsInteraction()`）照旧全部跳过——`_compactInteractionDepth` 依然不会归零，缺陷一条不少。按字面实施等于提交一个空改动。

**证据**
- `WidgetWindowBase.Interaction.cs:707-729` `CommitInteractiveResizeBounds()`：`:723 PersistCompletedWidgetResize(finalBounds);` 在 `try` 内，`:725-728` `finally { _deferInteractiveResizeConfigUpdates = false; }`，**无 catch**
- `WidgetWindowBase.Interaction.cs:731-749` `ResizeBorder_PointerReleasedCore`：`:738 CommitInteractiveResizeBounds();` 之后 `:739-747` 八项清理、`:748 e.Handled = true;`

**建议**
二选一，明确写进方案：
- (a) 在 `CommitInteractiveResizeBounds` 内把 `try/finally` 改成 `try/catch`（`App.Log` 后吞掉），保留 finally；
- (b) 在调用方改成 `try { CommitInteractiveResizeBounds(); } finally { …:739-747 全部清理… }`。
推荐 (a)：语义更清楚（持久化失败不应阻断手势收尾），且不需要动 8 行调用序列。回归测试：让 `PersistCompletedWidgetResize` 抛异常，断言 `_compactInteractionDepth` 回到 0 且窗口仍可折叠。

### 阻断 7 · B5 的 `R21-S3-06` 与真实缺陷内容不符

**方案原文**
- :57 「其中『`R21-S3-06` 13 处 `ex.Message` 拼进本地化正文』不逐处改，改为**加一条静态检查**（`Format(` 键名匹配 `*Failed*` 且第二参数是 `ex.Message` 即报），与 `R19-S6-05`、`R18-S8-04` 同源问题一次收敛」

**实际问题**
`R21-S3-06` 是「6 处 `DispatcherQueue.TryEnqueue(async () => …)` 的 async-void lambda 无 try」，与「`ex.Message` 拼进本地化正文」毫无关系。方案给的静态检查规则（`Format(` + `*Failed*` + `ex.Message`）**一条都命不中这 6 个位点**，等于把缺陷挂起来还标成「已用门禁收敛」。

顺带一处交叉：6 处里的 `ContentWidgetWindow.NativeDragDrop.cs:1496` 与 B2 的 `R21-S5-01` 是**同一行**，两条方案分在不同批次，容易漏改或改两次。

**证据**
- S3 报告 :379-409：6 处 = `NativeDragDrop.cs:1496`、`Commands.cs:144`、`Commands.cs:421`、`WindowInteraction.cs:392`、`WindowInteraction.cs:467`、`OnboardingWindow.xaml.cs:101`；正面对照 `Commands.cs:746`、`WidgetWindowBase.Interaction.cs:921`；修法为抽 `UiDispatch.QueueGuarded(string tag, Func<Task> work)` 统一替换，门禁建议 `Select-String -Pattern 'TryEnqueue\(async'` 每处命中 3 行内须有 `try`
- `docs/quality/defect-ledger.md` round-21 段：`R21-S3-06` = 「6 处 `TryEnqueue(async …)` 无 try」

**建议**
把 B5 的 S3-06 描述改为真实内容，并把它与 `R21-S5-01` 合并成一条 `UiDispatch.QueueGuarded` 收敛（6 处替换 + 1 个门禁 grep）。若本轮不做，则明确写入 §3 并说明理由，不要用一条不相干的静态检查冒充「已收敛」。

### 阻断 8 · §3 不修清单第 3 条与 B2 直接矛盾，第 1 条定性错误

**方案原文**
- :93 「`R21-S2-*` 中依赖实机窗口行为的条目（如胶囊排列在多显示器下的退化路径）：静态无法证伪，需实机复现后再定」
- :91 「`R21-S5-02`/`R21-S5-03` 等纯风格与命名类：不影响行为，避免噪声改动」

**实际问题**
1. §3 第 3 条所举的「胶囊排列退化路径」就是 `R21-S2-04`，它**已经**在 B2 :34 给了「`TryGetValue` + 跳过缺失 id」的具体修法，而 S2 的另外三条（S2-01/02/03）也全在 B2。同一批 ID 既在 §1 要修、又在 §3 说不修——实施者无法判断以哪个为准。§3 第 3 条必须整条删除。
2. `R21-S5-02` 不是「风格与命名」：`_suppressNextTitleBarClickCollapse` 在双击第二击转拖拽、`PointerCaptureLost` 等路径不清除，会导致**下一次合法标题栏单击被吞**（报告自评「功能失效但可自愈」）。把它归为「纯风格」是定性错误。

**证据**
- 方案 :34（B2 的 S2-04）与 :93 同一 ID 冲突
- S5 报告 S5-02 段：位点 `WidgetShell.xaml.cs:368/5545/5549/5610-5612/5589-5598`，影响「功能失效但可自愈」
- S5 报告 S5-03 段：`animateButtons` 参数默认 true 时完全无效，6 个调用点 5 个传默认值——这条才偏「契约误导/可维护性」

**建议**
删除 §3 第 3 条。第 1 条拆开：`R21-S5-03` 保留「可维护性，排 R22」；`R21-S5-02` 要么本轮修（在 `PointerCaptureLost` 与非单击分支清标志，约 3 行），要么把理由改写成真实定性——「P3、单次点击丢失、可自愈、修复需跨手势状态机验证，排 R22」。

## §2 建议项（不阻断）

1. **B3/B4 的级别与标题错标。** B3 标题写「P3 批量」，但其中 `R21-S6-03`（弹层关闭按钮的交互租约在 `ReleaseStackPopover` 路径不归还，R20-S6-10 半修）与 `R21-S7-05`（`QuickCaptureSettingsCoordinator` 裸广播）在台账里都是 **P2**；B4 标题写「契约与文档」，但 4 条里只有 `R21-S8-03` 是纯文档，`S6-01`/`S7-04`/`S7-06` 都是代码修复。建议改标题或按级别重排，避免 P2 被当 P3 排到批尾。
2. **`R21-S3-03` 的 26 处不宜一批做完。** 26 处里有 3 处不在 `SettingsWindow` 类内（`OnboardingWindow.TaskFlow.cs:237`、`OnboardingWindow.xaml.cs:374`、`SearchPopupWindow.xaml.cs:3996`），`ShowDialogWhenFreeAsync` 是 `SettingsWindow` 的 private 方法，**跨类无法复用**——方案没写「抽共享静态助手」这一步，实施到那 3 处会卡住。另：该方法已是 `private`（`DialogCoordination.cs:18`），同类的全部 `*.cs` partial 都能直接调用，方案说的「提升为可复用入口」对类内 23 处并非必需。建议本批只做报告排位 #1–#5（`DataTools.cs:415` 删除/移动闸门、`DataTools.cs:286` async-void 入口、`Maintenance.cs:527/:600`、`HotkeyAndAppearance.cs:130` 热键录制），其余 21 处登记 R22 并给出「抽 `ContentDialogCoordinator` 静态助手」的前置条件。
3. **`R21-S5-08` 的「`CreateTrackedTimer` 已有则复用」是空的。** 全仓没有 `CreateTrackedTimer`，只有 `PerformanceLogger.RecordTransientUiTimerCreated()`（`PerformanceLogger.cs:223`）与 10 个调用点。该条实为「新建计时器助手 + 33 处替换」，与方案 :4 的「最小侵入」原则冲突。建议本批只修两个确实不解绑 `Tick` 的位点（`WidgetShell.xaml.cs:5627`、`WidgetGroupTitleSwitcher.Tabs.cs:616`），记账助手单列。
4. **`R21-S4-05` 只补 2 条退订，VM 仍会被泄漏。** `SettingsViewModel.Dispose()`（`:357-385`）只退订 8 个事件，构造函数订阅了 19 个：`_interactionSettings.*` 6 条（`:319-324`）、`_appearanceSettings.*` 4 条（`:335-338`）、`_groupNavigationSettings.PresentationUserChanged` 1 条（`:346`）共 11 条仍未退订，VM 仍被这些 App 级单例强引用——「每次开设置窗口泄漏一个 VM」的症状不会消失。S4 报告已明确要求「修 R21-S4-05 时应一并处理（见 §3.2）」，方案只做了两事件。建议一并补 11 条 `-=`（机械改动，无风险）。
5. **`R21-S7-02` 的位点写成构造函数了。** 方案 :23 写「`SettingsMigrationService.cs:828` 仅在成功时推进检查点」，`:828` 是 `var store = new MusicSettingsStore(musicDataDirectory);`；实际判定在 `:836-840`（`if (!store.WaitForPendingPersist()) throw new IOException(...)`），推进点在 `:115-135` 的 `catch { break; }` + `:140`。另：三个 store 中 `PomodoroSettingsStore` 用静态 `s_writeChain`（跨实例聚合），改返回 bool 时 `_persistFailed` 需 volatile/Interlocked，否则多实例下读到过期值——方案未提。
6. **台账 S10 的 8 行仍是占位符。** `docs/quality/defect-ledger.md:1338-1345` 的位点列是 `(见报告)`、结论列是 `**位置**`。B6 因此无法与台账对齐。建议先落台账再实施 B6。
7. **方案头部条目数与台账不一致。** :3 写「82 条」，台账 round-21 追加段（:1325-1329）已记 **95 条：P0 0 / P1 1 / P2 23 / P3 69 / P4 2**；§0 :11 的定级口径只有 P1/P2/P3 三档，而 B6 里出现 P4（`S9-04`/`S9-05`）。建议同步条目数与 P4 定义（P4 = 纯文档/注释/死键）。
8. **§4 门禁缺一条构建判据。** `AGENTS.md` 规定「构建成功只由 `DeskBox.dll` 写时间戳新于构建开始来证明」。建议把这条写进 §4 第 2 条，避免「0 错误但没写出产物」被当成通过。

## §3 位点核对表

| 条目 | 方案位点 | 实际位点（代码现状） | 是否一致 |
| --- | --- | --- | --- |
| `R21-S1-01` | `FileService.TransferProgress.cs:1041-1051` | `:1041` 判取消、`:1046-1050` 抛异常、`:1052-1059` 删源 | 一致（范围略窄，未含删源） |
| `R21-S1-01` 异常族 | 未写 | `FileService.cs:198-214` 仅一个带结果集的 ctor；同族共 4 个实现（`:124`/`:178`/`:198`/`:307`） | 方案未覆盖契约改动 |
| `R21-S1-02`（行内容） | `PrepareRestoreAsync`/`PrepareScopedRestoreAsync` 先校验后删 | `DeskBoxDataBackupService.cs:571-588`、`:736` | 位点对，但**ID 应为 S1-03**（S1-02 是 `DeleteEntriesWithShell`，`FileService.cs:1841-1859`） |
| `R21-S1-05` | `ArchiveZipService.ExtractAllAsync` | `ArchiveZipService.cs:227-270`、`:325-370` | 一致 |
| `R21-S7-01` | `SettingsMigrationService.cs:397` 前补 | 已在 `:397` | 不一致（已实现） |
| `R21-S7-02` | `SettingsMigrationService.cs:828` 推进检查点 | `:828` 是构造函数；判定 `:836-840`，推进 `:115-135`/`:140` | 不一致（行号指错） |
| `R21-S7-03` | `SettingsService.cs:1425`/`:1450` | `:1425-1428`、`:1453-1454` | 基本一致（`:1450` → `:1453`） |
| `R21-S8-01` | `SettingsService.cs:856-858`/`:863-869`/`:1203`/`:1030` | `:856-858`、`:868-869`、`:1203`、`:1030` | 一致 |
| `R21-S8-01` 同根 | `WidgetLayoutStore.cs:161`+`:98` | `:158-161`、`:98 CanWrite` | 一致 |
| `R21-S2-01` | `PersistCompletedWidgetResize` 用 try/finally | 调用点 `Interaction.cs:738`，清理链 `:739-747`，`CommitInteractiveResizeBounds` `:707-729` 已是 try/finally 无 catch | 位点对，**修法无效** |
| `R21-S2-02` | `ResolveCompactWorkArea` 包 try/catch | `Collapse.cs:3103-3111`，`:3108-3110` 无 try | 一致 |
| `R21-S2-03` | `RenameWidgetCoreAsync` 回滚 | `WidgetManager.cs:2348-2388`（`:2358` 先改名、`:2374` flush、`:2376-2382` 仅日志） | 一致 |
| `R21-S2-04` | `TryGetValue` + 跳过缺失 id | `WidgetManager.CapsuleArrangement.cs:734`、`WidgetCapsuleArrangementCalculator.cs:24` | 一致（与 §3 冲突） |
| `R21-S5-01` | `NativeDragDrop.cs:1496`，对齐 `:678` | `:1496` async lambda 无 try；`:678` 是 `async void OnGroupFileDropPollDetectedRelease`，`:720-743` 有 try/catch/finally | 一致 |
| `R21-S3-01` | 复位 `_featureWidgetSelectionUpdateTask` | `OnboardingWindow.TaskFlow.cs:300`/`:331`（catch 内 SaveAsync）、`OnboardingWindow.xaml.cs:50`/`:324` | 位点对，**修法错**（null → NRE） |
| `R21-S3-03` | 26 处裸 `ShowAsync` 走 `DialogCoordination` | 报告 :296 清单 26 处；其中 3 处在 `SettingsWindow` 之外 | 部分一致（跨类不可复用） |
| `R21-S3-06` | 「13 处 `ex.Message` 拼进本地化正文」 | 真实为 6 处 `TryEnqueue(async …)` 无 try（含 `NativeDragDrop.cs:1496`） | 不一致（内容错配） |
| `R21-S4-05` | `SettingsViewModel.Dispose()` 退订 App 级单例两事件 | `:225-226` 订阅、`:357-385` 无对应 `-=` | 一致 |
| `R21-S5-08` | `CreateTrackedTimer` 已有则复用 | 全仓不存在；只有 `PerformanceLogger.RecordTransientUiTimerCreated()`（`:223`） | 不一致（前提不存在） |
| `R21-S6-01` | QuickCapture 明细保存闸门有界等待 | `QuickCaptureSurfaceContent.xaml.cs:37`、`:1539` | 已实现 |
| `R21-S6-02` | Todo 笔记闸门超时反馈 | `TodoWidgetContent.DetailNotesAndSteps.cs:277-291` | 已实现 |
| `R21-S7-04` | `s_unreadablePrimaries` 粘滞 | `ResilientJsonStore.cs:44-45`、`:92`、`:228-246` | 一致 |
| `R21-S7-06` | JumpList AUMID 两处路径 | `JumpListService.cs:12`、`:239-295`（只写 Start Menu 快捷方式） | 一致 |
| `R21-S8-03` | `shortcut-native-abi-v2.md:12`/`:37-45` | `:12` 写「掩码为 63」，`:13` 提历史值 31 | 一致 |
| `R21-S9-01` | `NativeDropTarget.cs:2213` | `:2213-2225` 已含提前 return | 已实现 |
| `R21-S10-*` | 8 条 | 台账 `:1338-1345` 全为 `(见报告)` 占位 | 无法核对（需 S10 报告原文） |

## §4 伪缺陷核查结论

抽查的 5 条 P2 **全部为真缺陷，未发现伪缺陷**。但其中 2 条已在工作区修好，这正是阻断 1 的来源。

| 条目 | 结论 | 依据 |
| --- | --- | --- |
| `R21-S1-01` | 真实，但影响被高估 | `FileService.TransferProgress.cs:1041-1050` 确实先复制整树再抛携带「目标已写、源未删」结果集的取消异常；但该形状在进入记账前已被 `FileService.IsCompletedShellMove`（`FileService.cs:1624-1628`）拦下（`DesktopOrganizationTransaction.cs:115`、`.Restore.cs:414`、`ShellTransfer.cs:264/276/796`），剩下的真实后果只有 `FileSurfaceContent.xaml.cs:4475` 的计数偏大与 `WidgetViewModel.Operations.cs:535-552` 的列表移除未过滤 |
| `R21-S2-03` | 真实，位点准确 | `WidgetManager.cs:2358` 先改磁盘名、`:2374-2375` flush、`:2376-2382` 失败仅 `App.Log`；`:2368-2373` 的注释自己写明了「显示名与磁盘不一致」的后果 |
| `R21-S5-01` | 真实 | `NativeDragDrop.cs:1496` 的 `TryEnqueue(async () => …)` lambda 体内无 try；WinUI3 UI 线程未处理异常会终止进程；同文件 `:678` 的正确写法可对照 |
| `R21-S6-02` | 真实但**已修** | `TodoWidgetContent.DetailNotesAndSteps.cs:277-291` 已有「R21-S6-02」注释 + 显示失败横幅 + 恢复编辑态 |
| `R21-S7-01` | 真实但**已修** | `SettingsMigrationService.cs:394-397` 已有 `settings.Widgets ??= [];` |

补充抽查（同为 P2）：`R21-S2-01`（`Interaction.cs:721-728` 只有 finally 无 catch，真实）、`R21-S2-02`（`Collapse.cs:3108-3110` 无 try，真实）、`R21-S3-01`（`TaskFlow.cs:331` catch 内二次 SaveAsync，真实）、`R21-S6-01`（已修）、`R21-S9-01`（已修）、`R21-S4-02`（真实且被遗漏，见阻断 2）。

结论：本轮报告质量在「是否存在伪缺陷」这一维度上没有可指摘之处；风险集中在**方案与代码现状的同步**。

## §5 遗漏项

1. **`R21-S4-02`（P2）无批次归属** —— 唯一被漏掉的 P2（详见阻断 2）。
2. **`R21-S1-01` 的异常族边界没划清** —— 实现 `IFileTransferWithCompletedResults` 的有 4 个类型（`FileTransferSourceCleanupException` `FileService.cs:124-144`、`FileTransferSourceChangedException` `:178-196`、`FileTransferCanceledException` `:198-214`、`FileTransferPartialFailureException` `:307-322`），方案只谈了 Canceled；S1 报告 :191 还明确要求把 SourceCleanup 一并处理。另有两处真缺口（`FileSurfaceContent.xaml.cs:4475`、`WidgetViewModel.Operations.cs:535-552`）方案未列（详见阻断 3）。
3. **`R21-S3-03` 的跨类 3 处无法按方案修** —— 方案缺「抽共享静态助手」这一步（详见 §2 建议 2）。
4. **`R21-S4-05` 的 11 条分区编辑器事件未纳入** —— 报告已要求一并处理（详见 §2 建议 4）。
5. **台账 S10 的 8 行位点未落** —— B6 的 8 条无法与台账双向对齐（详见 §2 建议 6）。
6. **S1-02 / S1-03 的 ID 错位未纠正** —— 总报告 :48 把「恢复排队」标成 `R21-S1-02`，方案 :20 沿用；台账（:1243）与 S1 报告里 S1-02 是 `DeleteEntriesWithShell`（`FileService.cs:1841-1859`）。建议本轮一并更正台账、总报告与方案三处，否则 R22 会继续传错。
7. **与 R19/R20 同根条目的收口关系未标** —— `R21-S5-04` 与 `R19-S5-13`、`R21-S6-03` 与 `R20-S6-10`（半修）、`R21-S7-04` 与 R20 的 unreadable 粘滞问题。方案只在 S5-04 提了「合并处理」。建议每条加一列「同时关闭的旧条目」，避免下一轮重复立案。

## §6 不修清单评估

| 条目 | 方案理由 | 评估 |
| --- | --- | --- |
| `R21-S5-03` | 「纯风格与命名类」 | **成立**。`animateButtons` 默认 true 时无效属契约误导/可维护性，无行为后果，排 R22 合理 |
| `R21-S5-02` | 「纯风格与命名类」 | **不成立**。这是行为缺陷：`_suppressNextTitleBarClickCollapse` 残留会吞掉下一次合法标题栏单击。定性必须改；建议要么本轮修（约 3 行），要么改写为「P3、单次点击丢失、可自愈、需跨手势状态机验证」 |
| `R21-S3-09` | 「涉及 OLE `OnDrop` 帧内同步删除的既有设计，改动风险大于收益」 | **偏弱**。报告的核心正是「同文件自己写明的『递归删除必须离开 dispatcher turn』契约」，且同文件已有两处 `Task.Run` 正例（`NativeDragDrop.cs:1294-1297`、`:1321-1324`）。其中 2 处 `ContinueWith`（`:1318-1319`、`:1564-1565`）只需补 `TaskScheduler.Default` 一个参数，风险极低。建议至少把这 2 处纳入本轮，其余 5 处留专项 |
| `R21-S2-*` 依赖实机行为 | 「静态无法证伪，需实机复现」 | **不成立且自相矛盾**。S2-01/02/03/04 全在 B2 且都有静态可验证的修法；所举的「胶囊排列退化路径」就是 B2 :34 的 `R21-S2-04`。整条删除 |

另：§3 未列 S9/S10 的「不修」条目，B6 已全收——这一点是干净的。

## §7 给实施者的注意事项

1. **先对账再动手。** 全仓 `grep R21-S` 已能定位 17 处修复标记；B1/B2/B4/B6 里 7 条已落地。开工前先改一次方案（加「实施状态」列），否则会与 271 项 WIP 撞车。改任何文件前先 `git diff -- <path>` 看已有改动。
2. **基线要重测。** 工作区已改 12 个源文件，方案 §0 的「6204 通过 / 11 失败」是改动前的数字，实施前必须重跑一次确认，否则 §4 的门禁判据无效。
3. **构建成功的判据是时间戳。** 按 `AGENTS.md`：`DeskBox.dll` 的写时间必须新于构建开始——只看「0 错误」不足以证明产物被写出（运行中的实例会让构建静默跳过写入）。
4. **`R21-S8-01` 若走 B，属契约改动。** 需同步 `SettingsService`、`WidgetLayoutStore`（`:98`/`:158-161`）与 `ResilientJsonStore` 的加载结果类型，并检查 AOT 下的 `JsonDocument` 使用是否进反射上下文；测试必须覆盖「版本更大但字段未知」「内容损坏」「瞬时 IO 失败不得整会话只读」三种输入。
5. **`R21-S1-01` 改异常契约前先盘清消费方。** 读 `CompletedResults` 的有 5 处：`DesktopOrganizationTransaction.cs:179-182`（内部 `RecordCompleted` 已用 `IsCompletedShellMove` 过滤）、`DesktopOrganizationTransaction.Restore.cs:431-432`、`OrganizerService.cs:200`、`WidgetViewModel.Operations.cs:535`、`FileSurfaceContent.xaml.cs:4466`。新增无参 ctor 时要把「空集 = 未完成」写进 XML 注释，并顺手补上 `WidgetViewModel` 与 `FileSurfaceContent.cs:4475` 两处缺失的过滤——否则这次改动只是换了个异常形状。
6. **`R21-S3-03` 的 `DataTools.cs:415` 是删除/移动托管存储的唯一确认闸门。** 报告明写「必须把 `None` 当取消」；改错会直接丢用户数据，这条必须单独写测试，不能和其他 25 处混在一批里验证。
7. **`R21-S7-02` 的 Pomodoro store 是静态链。** 改返回 bool 时 `_persistFailed` 要保证跨实例可见性（volatile 或 Interlocked），否则多实例下读到过期值，检查点会在失败时照旧推进。
8. **不要顺手格式化。** 271 项 WIP 里包含用户未提交改动；每条修复保持最小上下文、可单独回退，不触碰无关行。
