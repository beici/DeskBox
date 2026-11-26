# Round 21 整改方案（v2，已吸收独立复核意见）

- 制定人：Lead；依据：`docs/quality/rounds/round-21/` 十份分段报告（立案 95 条：P0 0 / P1 1 / P2 23 / P3 69 / P4 2）+ `docs/quality/defect-ledger.md` 的 round-21 段
- 独立复核：`docs/quality/rectify/R21-remediation-plan-review.md`（结论「需修订后实施」，8 条阻断项，已全部吸收，见 §6）
- 原则：**最小侵入**；每条修复必须能说明「改前如何错、改后如何对」，并尽量补一条能失败的回归测试；**不碰工作区既有的 271 项未提交改动**

## §0 已落地（9 条，均过构建；备份类已过 45 条定向测试）

| 条目 | 级别 | 落点 | 验证 |
| --- | --- | --- | --- |
| `R21-S4-01` | P1 | `WidgetViewModel.SortingAndWatchers.cs:121` 抽出 `ApplyBlockReorder`（两阶段落位） | `FileItemMultiDragTests` 106 通过，含 2 条新增 |
| `R21-S8-02` | P2 | `QuickCaptureStore.cs:202`、`GlanceWidgetStore.cs:221` 改 `Math.Max` 保序 | 构建通过 |
| `R21-S3-02` | P2 | `SettingsViewModel.PreferenceCommands.cs:64` 改 `Task<bool>`；`SettingsWindow.Maintenance.cs:605` try/catch + 失败弹窗 | 构建通过 |
| `R21-S7-01` | P2 | `SettingsMigrationService.cs:394` 补 `settings.Widgets ??= []` | 构建通过 |
| `R21-S7-02` | P2 | `MusicSettingsStore.cs:49/139` 增 `_persistFailed` + `WaitForPendingPersist()` 返回 bool；`SettingsMigrationService.cs:832` 失败即抛（不推进检查点） | 构建通过 |
| `R21-S7-03` | P2 | `SettingsService.cs:1425/1453` 改 `Flush(flushToDisk: true)` | 构建通过 |
| `R21-S1-02` | P3 | `DeskBoxDataBackupService.cs:584/736` 改为「先校验新归档、再删旧 pending」，新增 `DeletePreviousPendingRestore(keepStagingRoot)`（旧 `DeletePendingRestoreCore` 会连新 staging 一起删） | `~DataBackup` 45/45 通过 |
| `R21-S9-01` | P2 | `NativeDropTarget.cs:2213` 容量夹紧移出 `if (bufferSize > 0)`，不可用缓冲直接判空 | 构建通过 |
| `R21-S10-01` | P2 | `scripts/publish-aot-retail.ps1:295` restore 补 `-p:RestoreLockedMode=true` | 未执行发布（静态改动） |

## §1 批次划分（剩余 86 条）

### B1 数据安全与「成功」语义

| 条目 | 级别 | 修法 | 风险 |
| --- | --- | --- | --- |
| `R21-S1-01` | P2 | **范围已按复核收窄**：数据完整性已被 `FileService.IsCompletedShellMove`（`FileService.cs:1624`）在记账前守住，真正的缺口只有两处——`FileSurfaceContent.xaml.cs:4475` 的导入计数、`WidgetViewModel.Operations.cs:535` 的集合移除。修法：这两处改为「结果集为空或未完成则不计入、不移除」，并给 `FileTransferCanceledException` 增加无参构造（现有 4 个携带结果集的异常类型中只改 Canceled，其余按原语义） | 中 |
| `R21-S1-05` | P3 | `ArchiveZipService.ExtractAllAsync` 增加条目数与解压总字节上限；失败清理半成品目录 | 低 |
| `R21-S8-01` | P2 | **见 §2.1（方案已按复核重写）** | 高 |

### B2 窗口会话、交互状态与控件宿主

| 条目 | 级别 | 修法 | 复核修正 |
| --- | --- | --- | --- |
| `R21-S2-01` | P2 | 真正原因不是「缺 try/finally」（`CommitInteractiveResizeBounds` 已是 try/finally 且不吞异常），而是 `Interaction.cs:739-747` 的清理链在 commit 之后被整段跳过。修法：把缩放清理（`_compactInteractionDepth` 递减、事件解绑）提到 commit 之外，用 `try/finally` 包住「commit + 后续清理」 | 已按复核改写 |
| `R21-S2-02` | P2 | `ResolveCompactWorkArea` 的 `DisplayArea.GetFromPoint` 包 try/catch 并回退主显示器工作区 | — |
| `R21-S2-03` | P2 | `RenameWidgetCoreAsync` 落盘失败回滚显示名并反馈 | — |
| `R21-S2-04` | P2 | 胶囊排列退化路径 `TryGetValue` + 跳过缺失 id | — |
| `R21-S3-01` | P2 | **按复核修正**：字段非空（不能复位 null，`OnboardingWindow.xaml.cs:324` 直接 await 会 NRE）→ 改为在失败分支把 `_featureWidgetSelectionUpdateTask` 置为 `Task.CompletedTask` 哨兵；同时补报告指出的核心修法——catch 内的二次 `SaveAsync` 自身异常要向外抛而不是自吞 | 已按复核改写 |
| `R21-S3-03` | P2 | 26 处裸 `ShowAsync` 走 `DialogCoordination`；至少先覆盖删除/移动托管存储的确认闸门（`SettingsWindow.DataTools.cs:415`） | — |
| `R21-S4-02` | P2 | **复核补漏**：`FileSurfaceContent.xaml.cs:4902-4904` 在拖拽**开始**就 `SetSortMode(Manual)` 并立即落盘（`WidgetViewModel.SortingAndWatchers.cs:37-44`），取消拖拽不回滚 → 自动排序永久失效。修法：把排序模式切换推迟到落下完成，或在取消分支恢复原模式且不落盘 | 已补入 |
| `R21-S5-01` + `R21-S3-06` | P2 | **合并**：`ContentWidgetWindow.NativeDragDrop.cs:1496` 与另外 6 处 `DispatcherQueue.TryEnqueue(async …)` 均无 try（等价 `async void`）。修法：统一包 `try/catch` 并记日志（对齐同文件 `:678` 的既有写法） | 内容已更正 |
| `R21-S6-01` | P2 | QuickCapture 明细保存闸门补有界等待（对齐 R20-S6-06 在 Todo 的修法） | — |
| `R21-S6-02` | P2 | Todo 笔记闸门超时后「完成」按钮给明确反馈 | — |

### B3 记账与生命周期（P3 批量）

- `R21-S4-05`：`SettingsViewModel.Dispose()` 退订 App 级单例的两事件。
- `R21-S5-08`：计时器创建统一走记账助手；`WidgetShell.xaml.cs:5627`、`WidgetGroupTitleSwitcher.Tabs.cs:616` 补 `Tick` 解绑。
- `R21-S6-03`：`ReleaseStackPopover` 归还交互租约。
- `R21-S5-04`：`WidgetShellContentHost` 四个位点 `OnActivated`/`OnDeactivated` 配对（与 `R19-S5-13` 合并）。
- `R21-S7-05`：`QuickCaptureSettingsCoordinator` 事件广播逐个订阅者 try/catch。

### B4 契约与文档（4 条）

- `R21-S8-03` + `R21-S9-05`：`docs/architecture/shortcut-native-abi-v2.md:11-13`/`:12`/`:37-45` 掩码 63→511、导出数 7→10（两条同源，一次改完）。
- `R21-S7-04`：`ResilientJsonStore.s_unreadablePrimaries` 由粘滞改为写回成功后移除。
- `R21-S7-06`：JumpList AUMID 同时写 `{userprograms}` 与 `{userappdata}`（统一来源）。
- `R21-S9-03`：`Win32Helper.cs:3447` `/select,"<path>"` 尾反斜杠加倍转义。

### B5 P3 低风险清理（按段批量，逐条在实施记录留痕）

S1 剩余、S2 剩余、S3 剩余、S4 13 条、S5 剩余、S6 剩余、S7 剩余、S8 剩余、S9-02/-04。其中「`ex.Message` 拼进本地化正文」不逐处改，改为**加一条静态检查**（`Format(` 键名匹配 `*Failed*` 且第二参数是 `ex.Message` 即报），与 `R19-S6-05`、`R18-S8-04` 同源问题一次收敛。

### B6 原生壳边界与发布门禁

| 条目 | 级别 | 修法 |
| --- | --- | --- |
| `R21-S9-02` | P3 | `UiDispatch.PostAfterCallback` 返回 `bool`；`NativeDropTarget.cs:894` 在 false 时同步补偿 `Release` + `EndAsyncOperationIfStarted` |
| `R21-S9-04` | P4 | 探测失败不再 `AllocHGlobal(0)` |
| `R21-S10-02` | P3 | x64 `DeskBox.iss` 的 `deskbox_native.dll` 拷贝补 `#if DeskBoxNativeAot`（对齐 `DeskBox.arm64.iss:242-244/249-251`）；`InstallerUninstallContractTests.cs:250` 断言扩到 x64 |
| `R21-S10-03` | P3 | `cleanup-deskbox-install.ps1:72` 的 `Get-Content` 补 `-Encoding UTF8` |
| `R21-S10-04` | P3 | `publish-aot-audit.ps1` 4 处 `-gt` 天花板断言改 `-ne`；零售管线加一条 WMC1510 断言 |
| `R21-S10-05`~`08` | P3 | `--restart-only` 退出码 3 增消费者；卸载器 `DeleteExpectedDirectory` 守卫改实；`Test-DeskBoxDirectReleaseConsistency.ps1` 接入 CI 或明确标注手动；13 个语言文件同步删 4 个 `Window.*` 死键 |

## §2 需裁决的结构性缺陷（复核后重写）

### 2.1 `R21-S8-01`「新版本只读」不变量不可达（P2）

- 现状：只读判据派生自「模型成功绑定」（`SettingsService.cs:856-858`/`:863-869`/`:1203`/`:1030`；同根 `WidgetLayoutStore.cs:161`+`:98`）。新版本 `settings.json` 反序列化失败 → 模型为空 → 退化为可写 → 默认值覆盖更新版本 profile。
- **复核指出的硬约束**：`ResilientJsonLoadResult` 只暴露 `Value` + `Source`，当前**没有**「宽松解析出 `schemaVersion`」的能力，v1 的「方案 B」按字面无法落地。
- 修订后的三个选项：
  - **A′（推荐，最小侵入）**：在 `SettingsService` 的加载路径上，反序列化失败时用一个**极简的 `Utf8JsonReader` 只读 `schemaVersion`**（几行代码，不引入新类型、不改 `ResilientJsonLoadResult` 契约）；若 `schemaVersion` > 支持版本 → 置「本进程只读」标志，保存直接拒绝并记日志。代价：只读期间用户修改不落盘（但不覆盖）。
  - **B′（根治）**：扩展 `ResilientJsonLoadResult` 增加 `RawSchemaVersion`（或 `PeekSchemaVersion()` 静态方法），让只读判据完全独立于绑定；`WidgetLayoutStore.cs:161`+`:98` 同根一并修。代价：改一个共享契约 + 两处调用方。
  - **C（记录不修）**：维持现状，仅在台账标注风险与触发条件（降级/回滚 + 新版本字段）。
- Lead 建议：**A′**。它满足「不覆盖用户数据」的核心目标，且不触碰共享契约；B′ 留作后续专项（可在台账开一条架构债务）。

### 2.2 `R21-S1-01`「取消」语义（P2）

- 复核后范围收窄（见 B1）：数据完整性已守住，只剩两处展示/集合状态。
- 修法：`FileSurfaceContent.xaml.cs:4475` 与 `WidgetViewModel.Operations.cs:535` 显式区分「结果集为空 / 未完成」与「结果集不完整」，前者不计入、不移除。**不改** `FileTransferResult` 契约。

## §3 不修清单（已按复核修正）

- `R21-S5-02`：**不是命名类**——复核指出它是行为缺陷（面板状态与模型不同步）。改为「列入 B5 待评估，若静态无法定论则记观察项」。
- `R21-S3-09` 递归删除调度：涉及 OLE `OnDrop` 帧内同步删除的既有设计，改动风险大于收益，留待专项。
- `R21-S2-04` 已进 B2，**不再**列在「不修」里（v1 自相矛盾已消除）。
- 依赖实机窗口行为的条目（多显示器胶囊排列退化路径等）：静态无法证伪，实机复现后再定。

## §4 验证与门禁

1. 每条修复后跑定向过滤测试，失败即回退该条。
2. 每批结束跑构建（0 错误，警告数不增加）与全量测试：通过数不得低于 6204，失败数不得高于 11（沙箱基线）。
3. 补回归测试优先级：`R21-S1-01`（两处消费者）、`R21-S7-02`（写入失败不推进检查点）、`R21-S7-03`（flush-to-disk 无法直接测，改为契约断言）、`R21-S8-01`（若走 A′：新版本 profile 只读）、`R21-S4-02`（取消拖拽不改排序模式）。
4. 修复效果复审：5 路只读复核，重点「修法是否引入新缺陷」与「是否真的修掉根因」。

## §5 风险与回滚

- 风险最高：`R21-S8-01`（设置加载主路径）、`R21-S1-01`（两处消费者）、`R21-S2-01`（交互清理链）。三者都要求先加测试、再改代码、保持可单独回退。
- 所有改动保持最小上下文，不触碰 `git status` 中既有的 271 项用户改动。

## §6 对独立复核 8 条阻断项的回应

| # | 阻断项 | 处理 |
| --- | --- | --- |
| 1 | 状态陈旧（已落地 10 条仍列待修） | §0 逐条列出已落地的 9 条（含落点与验证），B1–B6 只保留未落地项 |
| 2 | `R21-S4-02` 无批次归属 | 已补入 B2 |
| 3 | `R21-S1-01` 定性与边界不准 | B1 与 §2.2 已按复核收窄到两处消费者 |
| 4 | `R21-S8-01` 方案 B 无法落地 | §2.1 改为 A′/B′/C 三案，推荐 A′ |
| 5 | `R21-S3-01` 修法会 NRE | B2 改为「置 `Task.CompletedTask` 哨兵 + catch 内二次 SaveAsync 不外吞」 |
| 6 | `R21-S2-01` 修法等于空改动 | B2 改为「清理链提到 commit 之外」 |
| 7 | `R21-S3-06` 内容错配 | B2 已更正为「6 处 `TryEnqueue(async …)` 无 try」，与 `R21-S5-01` 合并 |
| 8 | §3 不修清单自相矛盾 | §3 已重写：`S5-02` 不再称命名类，`S2-04` 移出 |

## §7 实施记录（2026-10-27，第二批：B1/B6 六条 + 三条契约测试修复）

### 7.1 本轮落地（构建 0 错误 / 20 既有警告）

| 条目 | 落点 | 关键代码 |
| --- | --- | --- |
| R21-S7-01 | `src/DeskBox/Services/SettingsMigrationService.cs:397` | `List<WidgetConfig> widgets = settings.Widgets ??= [];` 并把紧随的 `foreach` 改用局部 `widgets`（**同时压住切片访问计数，见 7.2**） |
| R21-S7-03 | `src/DeskBox/Services/SettingsService.cs:1425`、`:1453` | `stream.Flush(flushToDisk: true);` |
| R21-S7-02 | `src/DeskBox/Services/MusicSettingsStore.cs:49`、`WaitForPendingPersist()`；`SettingsMigrationService.cs:832` | `private volatile bool _persistFailed;`；`internal bool WaitForPendingPersist() => !_persistFailed;`；迁移检查点失败时 `throw new IOException(...)` 让 v9 检查点保留以便重试 |
| R21-S1-02 | `src/DeskBox/Services/DeskBoxDataBackupService.cs:2741` | 新增 `DeletePreviousPendingRestore(keepStagingRoot)`：只删旧 marker 指向的 staging 根 + 清扫孤儿目录，**不再删整个 `RestoreStagingDirectory`**（旧实现会把刚解压的新 payload 一起删掉） |
| R21-S9-01 | `src/DeskBox/Helpers/NativeDropTarget.cs:2213` | 先 `if (bufferSize < sizeof(uint) + descriptorSize) { App.Log(...); return []; }`，再无条件下调 `Math.Max(0, (bufferSize - sizeof(uint)) / descriptorSize)` |
| R21-S10-01 | `scripts/publish-aot-retail.ps1:295` | restore 参数数组插入 `"-p:RestoreLockedMode=true"` |

### 7.2 三条冻结契约测试的修复（不是改基线，是改代码）

全量首跑出现 3 条**新增**失败（14 失败 vs 基线 11）：

1. `JsonSerializationBaselineContractTests.PhaseThreeCBackupControlCalls_UseSourceGeneratedTypeInfoAndPreserveOptionProfile`：`Expected: 3, Actual: 4`
2. `JsonSerializationBaselineContractTests.ProductionInventory_IsFrozenAtFortyFourFilesAndHundredFiveCalls`：`Expected: 12, Actual: 13`
3. `SettingsSliceOwnershipContractTests.FacadePassthroughAccess_OnlyShrinks`：`GREW src/DeskBox/Services/SettingsMigrationService.cs: 59 (manifest 58)`

根因与修法（**均改代码、未改基线**）：

- 1/2 同源：`DeletePreviousPendingRestore` 引入了第二个 `JsonSerializer.Deserialize` 调用点。抽出 `private PendingRestoreMarker? TryReadPendingRestoreMarker()`（单点读取 + 单点 catch），`DeletePendingRestoreCore` 与 `DeletePreviousPendingRestore` 共用 → 调用点数回到 12/3。
- 3：`settings.Widgets ??= [];` 让 `SettingsMigrationService` 多了一次切片访问（58→59）。改为 `List<WidgetConfig> widgets = settings.Widgets ??= [];` 并在紧随的 `foreach` 复用局部变量，访问数回到 58。

### 7.3 门禁

- `~DataBackup` 定向：45/45 通过。
- 契约+备份定向：`JsonSerializationBaselineContractTests` + `SettingsSliceOwnershipContractTests` + `DeskBoxDataBackupServiceTests` → **56/56 通过**。
- 全量（`--logger trx`，`E:\DeskBox\.artifacts\trx\r21b.trx`）：**失败 11 / 通过 6206 / 跳过 0 / 总计 6218**，与 R19/R20 基线（11 失败）逐条一致（5×DesktopOrganization 沙箱临时目录、1×FileDragSafety `StorageItems`、1×ModuleBoundary（工作区未跟踪的 `ScreenshotAnnotationRasterizer.cs` 使既有基线漂移）、3×QuickCapture 缩略图（受限令牌下 `BitmapDecoder` 返回空）、1×StartupRegistry HKCU）。新增 2 条单测使总数 6216→6218。

### 7.4 未落地（下一批）

B1 的 `R21-S1-01`（两处消费者：`FileSurfaceContent.xaml.cs:4475` 计数、`WidgetViewModel.Operations.cs:535` 集合）、`R21-S4-02`（排序模式在拖拽开始时立即持久化，取消不回滚）、`R21-S3-01`（引导完成哨兵复位 NRE + catch 内二次 `SaveAsync` 自吞）、`R21-S2-01`（`Interaction.cs:739-747` 清理链被整段跳过）；`R21-S8-01` 待 §2.1 裁决（推荐 A′）。
### 7.5 第三批（2026-10-27）：B1/B2 剩余四条落地

| 条目 | 落点 | 关键改动 |
| --- | --- | --- |
| R21-S1-01 | `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs`（`FileTransferCanceledException` 分支）、`src/DeskBox/ViewModels/WidgetViewModel.Operations.cs:542` | 两处消费者改为只认 `FileService.IsCompletedShellMove(source, destination)` 为真的条目：取消的 shell 传输不再虚增「已移动 N」，也不再移除仍存在于源目录的条目 |
| R21-S4-02 | `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs`（`_surfaceReorderPreviousSortMode` / `_surfaceReorderMovedItems`、拖拽开始 `:4902`、`PersistSurfaceReorder`） | 拖拽开始切到 Manual 前记住原模式；手势结束若**一条都没移动**则恢复原排序模式，取消拖拽不再永久关闭自动排序 |
| R21-S3-01 | `src/DeskBox/Views/OnboardingWindow.TaskFlow.cs`（`PersistFeatureWidgetSelectionAfterAsync` catch） | 兜底 `SaveAsync` 加独立 try/catch：二次失败只记日志、不再让任务链进入 faulted（否则关窗时 `await _featureWidgetSelectionUpdateTask` 会从 `async void` 抛出） |
| R21-S2-01 | `src/DeskBox/Views/WidgetWindowBase.Interaction.cs`（`CommitInteractiveResizeBounds`） | **修法二次修正**：首版把两个指针处理器改成 `try { commit } finally { cleanup }`，被 `Windows10WidgetMotionContractTests.CompactResize_CommitsFinalHwndWidthBeforeReleaseCanSettleOldBounds` 拦下（该契约测试按源码文本断言 `\n        CommitInteractiveResizeBounds();` 恰好出现 2 次、且缩进固定）。最终改为在 `CommitInteractiveResizeBounds` 内部 catch `PersistCompletedWidgetResize` 的异常并记日志，保持调用点形状不变、清理链必然执行 |

### 7.6 门禁（第三批后）

- 构建：0 错误 / 20 既有警告。
- 定向：`Windows10WidgetMotionContractTests|FileService|WidgetViewModel` 231/231；`SortMode|Onboarding|FileSurface|WidgetViewModel` 165/165。
- 全量（`E:\DeskBox\.artifacts\trx\r21c.trx`）：**失败 11 / 通过 6206 / 跳过 0 / 总计 6218**，11 条与基线逐条同源。

### 7.7 剩余

- `R21-S8-01`（设置加载 schemaVersion 只读）待 §2.1 裁决，推荐 A′（极简 `Utf8JsonReader`）。
- 之后进入修复效果复审 5 路（V6–V10）与 Round 22 十路审查。
### 7.8 第四批（2026-10-27）：`R21-S8-01` 按 A′ 落地

**裁决**：采用 A′（极简 `Utf8JsonReader` 只读 `schemaVersion`），不改 `ResilientJsonLoadResult` 契约、不动 `SettingsJsonContext` 源生成类型、不新增 `JsonSerializer` 调用点（避免撞冻结的序列化清单）。

**落点**：
- `src/DeskBox/Services/SettingsService.cs` 新增 `private static int? TryReadRawSchemaVersion(string path)`：`Utf8JsonReader`（`CommentHandling.Skip`、`AllowTrailingCommas`）在深度 1 找 `schemaVersion`，失败/非数字返回 `null` 并记日志。
- `LoadAsync` 在 `ResilientJsonStore.LoadWithResultAsync(...)` **之前**读取原始版本（关键：该加载器会把无法反序列化的文档移走，事后读取只会看到「文件不存在」——首版就踩了这个坑，测试直接 `FileNotFoundException`）。
- `_loadedDiskSchemaVersion` 改为 `loadedFromDisk ? loadResult.Value.SchemaVersion : rawDiskSchemaVersion ?? 0`；`_settingsSchemaNewerThanBuild` 同时覆盖「内存默认值不新但磁盘原文更新」的情形，日志里取两者最大值。

**回归测试**：`tests/DeskBox.Tests/SettingsServiceTests.cs` 新增 `LoadAsync_NewerSchemaThatFailsToDeserializeStillStaysReadOnly`（`schemaVersion: 999` + `"searchMaxResults": "not-a-number"` 触发类型绑定失败）：断言 `DefaultsAfterFailure`、`SaveCheckedAsync()` 返回 false、失败消息含 `schema 999 is newer than this build understands`，且磁盘上若仍存在 settings.json 则必须仍是 999（加载器隔离后原路径可能已不存在）。

**门禁**：构建 0 错误 / 20 警告；`SettingsServiceTests` 143/143；全量 **11 失败 / 6207 通过 / 0 跳过 / 6219**（11 条与基线逐条同源，总数因新增 1 条测试由 6218→6219）。
### 7.9 第五批（2026-10-27）：修复效果复审（V6–V10）驱动的 13 条修正

复审报告：`docs/quality/rounds/round-21/verification/V6..V10-*.md`。V6/V7/V8/V9 判定的「部分修好」与「误修未落地」全部在本批处理；V10 的契约面复核结论是 R21 未移动任何冻结数值。

| 来源 | 落点 | 关键改动 |
| --- | --- | --- |
| V8-01 | `FileSurfaceContent.xaml.cs`（整叠分支） | 删除无条件 `SetSortMode(Manual)`：`MoveDisplayUnitForReorder` 只改 `_stackOrder` 并重建显示项，不读 `Config.SortMode`，切 Manual 属多余副作用 |
| V8-02 | `FileSurfaceContent.xaml.cs`（`CommitSurfaceReorder`） | `try { ApplySurfaceReorder; PersistManualOrder } finally { PersistSurfaceReorder(); }`，提交抛异常也会恢复排序模式 |
| V8-05 | `FileSurfaceContent.xaml.cs` + `WidgetViewModel.SortingAndWatchers.cs` | 新增 `_surfaceReorderPreviousSortDescending`；恢复改调新方法 `RestoreSortModeAfterCancelledReorder(mode, descending)`（只写 `Config.SortMode`/`SortDescending` + `UpdateWidget` + `OnPropertyChanged(SortModeLabel)`，**不重排**，避免丢降序/选择/滚动） |
| V8-04 | `OnboardingWindow.TaskFlow.cs` | `FeatureWidgetSettings.SetEnabled` 移入内层 try，「任务链永不 faulted」不再依赖它不抛 |
| V7-01 | `SettingsMigrationService.cs` | 三处补 `group.MemberIds ??= [];`（两处循环）与 `profile.Surfaces ??= [];`（模型 `= []` 挡不住显式 JSON null，且加载期 normalize 在管线之后） |
| V7-03 | `SettingsService.cs` | 加载异常分支只在 `_loadedDiskSchemaVersion <= CurrentSchemaVersion` 时清零，避免解除已建立的「新版本只读」保护 |
| V6-02 | `OrganizerService.cs` | 撤销收据只收 `FileService.IsCompletedShellMove` 为真的条目（原先无条件 `canUndo: true`，撤销会删掉仍存在的源文件） |
| V6-03 | `NativeDropTarget.cs` | 尺寸守卫提到 `Marshal.ReadInt32(pointer)` 之前，0 字节 HGLOBAL 不再先读 count |
| V6-04 | `DeskBoxDataBackupService.cs` | 先读旧 marker 记 `previousStagingRoot` → 写新 marker → `DeletePreviousPendingRestore(stagingRoot, previousStagingRoot)`；助手不再删 marker 文件，只删旧 staging 根 + 扫孤儿，消除「旧 marker 已删、新 marker 未写」的崩溃窗口 |
| V6-05 | `FileService.cs` + `FileSurfaceContent.xaml.cs` | 新增 `internal static bool IsCompletedShellTransfer(source, destination, movedSource)`（move 走 `IsCompletedShellMove`，copy 只看目标存在）；取消分支不再把成功的 shell 复制整批丢弃 |
| V9-01 | `WidgetViewModel.SortingAndWatchers.cs` | `MoveItemForReorder` 改为插入索引语义：`targetIndex` clamp 到 `[0, Count]`、`finalIndex = targetIndex > currentIndex ? targetIndex - 1 : targetIndex` 再 clamp，修掉单条前向拖拽 off-by-one |
| V9-02 | `ContentWidgetWindow.Commands.cs:144/:421`、`ContentWidgetWindow.NativeDragDrop.cs:1496`、`ContentWidgetWindow.WindowInteraction.cs:392/:467`、`OnboardingWindow.xaml.cs:101` | 6 处 `DispatcherQueue.TryEnqueue(async …)` 全部包 try/catch + `App.Log`；右键拖放分支失败时额外 `ClearPendingNativeDropInsertion()` + `CleanupNativeTemporaryDropFiles(args.Paths)`（原行为会泄漏临时文件并留下挂起的插入状态），延迟恢复/可见内容恢复失败重置 `_queuedContentRevealGeneration` |
| V9-03 | `WidgetWindowBase.Collapse.cs`（`ResolveCompactWorkArea`） | `DisplayArea.GetFromPoint(Nearest)` 包 try/catch → 回退 `Primary` → 再失败回退 `1920x1080`；7 个折叠/展开几何调用点全部经此方法，显示器热插拔不再让窗口几何计算抛异常 |
| V10-02 | `OnboardingWindow.TaskFlow.cs:333`、`SettingsWindow.DataTools.cs:424` | 两处注释里的字面 `async void` 改词，避免被 `rg '\basync void\b'` 计入静态门禁（原样会让 CI `Static quality gate` 直接失败） |

**门禁（第五批后）**：构建 **0 错误 / 20 既有警告**；定向 `DataBackup|Organizer|FileService|DropTarget|WidgetViewModel|FileItemMultiDrag|Windows10WidgetMotion` **422/422**；`SortMode|Onboarding|FileSurface|WidgetViewModel|Windows10WidgetMotion` **177/177**；`SettingsService|SettingsMigration|MusicSettings|SettingsSlice` **208/208**。

**仍待裁决（不属本轮修复，需用户决策）**：
1. 静态门禁 `async_void_count`：工作区实测 **258**，`scripts/quality/static-baseline.json`（用户 WIP 已从 249 改到 257）仍差 1 —— 需要用户决定「重构真实处理器」还是「把基线抬到 258」。
2. `sync_wait_count` 193/193 零余量：V10-01 的 `MusicSettingsStore.cs:149` `GetAwaiter().GetResult()` 已吃掉最后 1 单位，后续任何同步等待都会红。
3. `src/DeskBox/packages.aot.lock.json` 仍记 `[2.4.0, )` 而 `DeskBox.csproj:181` 是 2.5.1 → 干净检出零售发布 NU1004（属发布阻塞，需重生成 AOT 锁并提交）。
4. V7-02 死字段 `_settingsSchemaNewerThanBuild`（仅日志用）、V7-06 `_persistFailed` last-write-wins + 零测试、V6-06 四条修复零行为回归测试：低风险，建议随 Round 22 整改批补齐。
