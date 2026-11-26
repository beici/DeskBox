# Round 21 全量代码缺陷审查总报告

- 审查轮次：Round 21（第 21 轮全量循环审查）
- 审查方式：10 个独立 SubAgent 并行、纯静态审查（不运行应用、不构建、不改源码）
- 汇总人：Lead（含逐条复核与定级裁决）
- 基线：`git status --porcelain` 271 项未提交改动（R17–R20 历史整改，属用户工作，未回退）；测试基线 6204 通过 / 11 失败 / 1 跳过 / 6216
- 报告目录：`docs/quality/rounds/round-21/`

---

## §0 摘要

- **立案总数：95 条（十段齐）——P0 0 / P1 1 / P2 23 / P3 69 / P4 2。**
- **唯一 P1（`R21-S4-01`）已在汇总过程中修复并补回归测试**：多选块拖拽向前移动时块被打散、落点错误且结果落盘（`[A,B,C,D,E]` 拖 {A,B} 到 C 之后得 `[A,C,B,D,E]`），根因是逐项 `Items.Move` + 单调 `insertionIndex++`；反向拖动恰好正确，故长期未被发现。
- 本轮的结构性结论与 R20 一致：**没有发现必现崩溃或直接数据损坏**。两条全局兜底（`App.xaml.cs` 的 `OnUnhandledException` 置 `Handled = true`、`ResilientJsonStore` 的隔离-回默认）把绝大多数异常路径从「崩溃」降级为「静默失败 / 半完成状态」，这也是本轮多数缺陷的定级上限停在 P2 的原因（跨段共性 C-3）。
- 本轮新出现的共性主题：**「成功」语义被下层污染**（C-4，取消/失败路径仍上报为已完成）与**记账漏项**（C-5：计时器、事件订阅、租约、版本号等「有创建无释放/有写入无回读」）。
- 三段（S4/S5/S6）在自查中推翻了自己的最强假设并写进报告（R20 曾在此处产生假阳性），说明「反向求证」已进入方法论：S6 用「两条全局兜底」解释了为何不把 104 处 `async void` 无 catch 位点整体立 P1；S5 纠正了「pwsh 输出 GBK 重编码导致的中文乱码 = 文件编码缺陷」的误判。

## §1 分段立案与覆盖率

| 段 | 范围 | 立案 | P0 | P1 | P2 | P3 | 深读规模 / 覆盖率 | 备注 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| S1 | 数据安全与更新链路 | 7 | 0 | 0 | 1 | 6 | ≈11,450 行（77.6%） | 四条链路事务骨架成立 |
| S2 | Widget 管理与窗口会话 | 16 | 0 | 0 | 4 | 12 | 未声明百分比 | 含 4 条 R20 残留（沿用原编号） |
| S3 | Views 与应用主壳 | 9 | 0 | 0 | 3 | 6 | ≈7,600 行 | 观察 9、排除候选 7 |
| S4 | ViewModels | 16 | 0 | **1** | 1 | 14 | ≈15,600/23,696（66%） | 唯一 P1，已修 |
| S5 | Controls 宿主与 WidgetShell | 8 | 0 | 0 | 1 | 7 | ≈9,800 行 | 另复核 19 条历史条目 |
| S6 | WidgetContents | 11 | 0 | 0 | 3 | 8 | 未达声明量（见 §1.4） | 复核 R20 19 条：仍在 9 / 半修 2 / 已修或应降级 2 |
| S7 | Services 业务层 | 12 | 0 | 0 | 6 | 6 | ≈10,060 行（9.5%） | 范围 385 文件/106,402 行 |
| S8 | Models 与序列化契约 | 3 | 0 | 0 | 2 | 1 | 未声明 | 排除候选 12 |
| S9 | 原生层与 Platform | 5 | 0 | 0 | 1 | 2（+P4 2） | ≈9,700 行 | Rust 层无可触发内存/ABI 缺陷 |
| S10 | 构建发布与本地化 | 8 | 0 | 0 | 1 | 7 | 脚本/安装器/13 语言 | 四条硬契约复核通过 |

## §2 P1 清单（1 条，已修复）

### R21-S4-01 · P1 · 多选块拖拽向前移动时块被打散、落点错误并落盘（已修）

- 位点：`src/DeskBox/ViewModels/WidgetViewModel.SortingAndWatchers.cs:121-132`（`MoveItemsForReorder`）
- 机制：逐项 `Items.Move(currentIndex, insertionIndex)` 且 `insertionIndex++` 单调递增；被拖动块位于插入点之前时，每移一项就把已就位项下压一格 → `[A,B,C,D,E]` 拖 {A,B} 到 C 之后得 `[A,C,B,D,E]`（期望 `[C,A,B,D,E]`），「拖到末尾」同样错；结果经 `PersistManualOrder()` 落盘，重启后仍是错的。
- 为何长期未被发现：反向拖动恰好正确；现有测试 `tests/DeskBox.Tests/FileItemMultiDragTests.cs:841/863/882` 只覆盖纯函数 `TryComputeItemBlockReorder`，不构造集合并断言最终顺序。
- 修复：抽出 `internal static void ApplyBlockReorder(...)` 两阶段落位（先把块整体停到尾部保持块内顺序，再从 `blockStart = Count - block.Count` 起用 `Math.Clamp(insertionIndex, 0, blockStart)` 逐个 `Move` 到位），仍用 `Move` 以保住 ListView 选择；新增 2 个回归测试，`FileItemMultiDragTests` **106 通过 / 0 失败**。

## §3 P2 清单（21 条，按主题分组）

### 3.1 数据安全与更新（4 条）

- **R21-S1-01** 跨卷目录移动被取消时把「未完成移动」当已完成结果上报：`src/DeskBox/Services/FileService.TransferProgress.cs:1041-1051` 抛 `FileTransferCanceledException([new FileTransferResult(sourceDirectory, destinationDirectory)], ct)`，三个消费者不复核 `IsCompletedShellMove`（`OrganizerService.cs:196-232`、`WidgetViewModel.Operations.cs:535-542`、`FileSurfaceContent.xaml.cs:4466-4478`）→ 导入计数、撤销收据、列表移除三处错误。
- **R21-S1-02**（R20 遗留）`PrepareRestoreAsync` 先 `DeletePendingRestoreCore()` 后校验新归档（`DeskBoxDataBackupService.cs:545`/`:643`）。
- **R21-S8-01** 「新版本只读」不变量在最需要它的路径上不可达：只读判据派生自「模型成功绑定」（`SettingsService.cs:856-858`/`:863-869`/`:1203`/`:1030`；同根 `WidgetLayoutStore.cs:161`+`:98`），新版本 `settings.json` 反序列化失败即退化为可写 → 默认值覆盖更新版本 profile。触发面：`SettingsJsonContext` 开 `UseStringEnumConverter`，新版本加枚举成员即整份绑定失败。
- **R21-S8-02 · 已修** `quick-capture.json` 与 glance preferences 无条件把 `Version` 回写当前值（`QuickCaptureStore.cs:202`、`GlanceWidgetStore.cs:221`）→ 降级/跨版本云恢复后静默丢字段且版本号被改小。修法：`Math.Max(CurrentVersion, data.Version)`，与 `TodoWidgetStore.cs:223` 的先例一致。

### 3.2 窗口会话与控件宿主（5 条）

- **R21-S2-01** `PersistCompletedWidgetResize` 抛异常后缩放清理链跳过 → `_compactInteractionDepth` 永不清零（`Views/WidgetWindowBase.Interaction.cs:731-749`）。
- **R21-S2-02** `ResolveCompactWorkArea` 的 `DisplayArea.GetFromPoint` 无异常兜底（`Collapse.cs:3103-3111`）。
- **R21-S2-03** `RenameWidgetCoreAsync` 改名成功但落盘失败只记日志（`WidgetManager.cs:2374-2382`）。
- **R21-S2-04** 胶囊排列退化工作区下 `arranged[id]` KeyNotFound。
- **R21-S5-01** `Views/ContentWidgetWindow.NativeDragDrop.cs:1496` 把 `async` lambda 交给 `DispatcherQueue.TryEnqueue`（等价 `async void` 无 try/catch）；同文件 `:678` 对同模式有显式 try/catch 与注释 → 漏项。

### 3.3 Views 与应用主壳（3 条，其中 1 条已修）

- **R21-S3-01** 引导页功能开关持久化链失败后 `_featureWidgetSelectionUpdateTask` 写入 faulted task 永不复位（`OnboardingWindow.TaskFlow.cs:300`/`:306-333` + `OnboardingWindow.xaml.cs:324`）→「完成」与「跳过」双双永久失败。
- **R21-S3-02 · 已修**「恢复默认设置」无 try/catch（`SettingsWindow.Maintenance.cs:605` + `SettingsViewModel.PreferenceCommands.cs:62-101`）→ 异常被 `Handled = true` 吞、内存已默认值而磁盘未写。修法：VM 改 `Task<bool>` + `SaveCheckedAsync()`，视图 try/catch 并弹 `Settings.Persistence.SaveFailedTitle/Body`。
- **R21-S3-03** 26 处裸 `ShowAsync`（全量 28 处，仅 2 处在协调器内），其中 `SettingsWindow.DataTools.cs:415` 是删除/移动托管存储的确认闸门、其 async-void 入口 `:286` 无 catch。

### 3.4 WidgetContents（3 条）

- **R21-S6-01** QuickCapture 明细保存闸门仍无界等待（R20-S6-06 只修了 Todo 一半）。
- **R21-S6-02** Todo 笔记闸门超时后「完成」按钮无响应（R20-S6-06 修复引入的新分支）。
- **R21-S6-03** 弹层关闭按钮交互租约在 `ReleaseStackPopover` 不归还。

### 3.5 Services 业务层（6 条）

- **R21-S7-01** `SettingsMigrationService.cs:397` 裸用 `settings.Widgets`（`:392-393` 只守卫 `WidgetGroups`/`WidgetTopologyLayouts`）→ `"widgets": null` 的 v11 文件使迁移链永久停在 v11。
- **R21-S7-02** `Migration_9_To_10` 的「durable checkpoint」不成立：`SettingsMigrationService.cs:828` 依赖 `MusicSettingsStore.WaitForPendingPersist()`，而该链 `catch` 吞掉一切异常（`MusicSettingsStore.cs:106-120`）→ 写入失败也推进检查点，三条音乐旧字段永久丢失（同型 `PomodoroSettingsStore.cs:150-158`、`ScreenshotSettingsStore.cs:111-125`）。
- **R21-S7-03** `SettingsService.cs:1425`/`:1450` 只 `stream.Flush()` 不 flush-to-disk（正例 `WidgetLayoutStore.cs:270`），掉电可致零长度文件。
- **R21-S7-04** `ResilientJsonStore.s_unreadablePrimaries` 粘滞。
- **R21-S7-05** `QuickCaptureSettingsCoordinator` 事件裸广播。
- **R21-S7-06** JumpList AUMID 只写 `{userprograms}`。

### 3.6 原生壳边界与发布门禁（2 条）

- **R21-S9-01**（P2，置信度中）`src/DeskBox/Helpers/NativeDropTarget.cs:2213` 的容量夹紧被 `if (bufferSize > 0)` 整体包住：拖放源用 0 字节 HGLOBAL 提供 `FileGroupDescriptorW` 时（`GlobalSize`=0 而 `GlobalLock` 可能仍非空），声明计数完全不夹紧，`:2234-2238` 以 592 字节步长最多读 4096×592≈2.42 MB 越界。同文件 Cida 读取路径 `:1696` 用 `bufferSize < 12` 无条件拒绝，两条路径策略不一致正是漏写成因。
- **R21-S10-01**（P2，确定）本地零售发布不做 locked restore：`scripts/publish-aot-retail.ps1:294-305` 的 restore 循环只有 `--artifacts-path`/`-v:minimal`，全仓 `scripts/*.ps1` 对 `locked-mode|LockedMode|RestorePackagesWithLockFile|packages.aot.lock` 零命中；CI 靠 job 级 `RestoreLockedMode: true`（`ci.yml:15`、`arm64-runtime.yml:27`、`distribution-audit.yml:45`）间接兜住，缺口只在 AGENTS.md 指定的本地入口——`packages.aot.lock.json` 可被静默改写并继续发布，「双锁必须同时提交」在本地路径无任何机制保障。

## §4 P3 分布（69 条，按主题）

- 计时器/动画记账漏项（S5 为主）：`R21-S5-08` 43 处 `DispatcherQueue.CreateTimer()` 仅 10 处记账；`WidgetShell.xaml.cs:5627`、`WidgetGroupTitleSwitcher.Tabs.cs:616` 既无记账也无 `Tick` 解绑；`StoryboardSlot` 9 个用法中 7 个未传 `onCompleted`。
- 生命周期回调不配对（S5/S6）：`R21-S5-04` `WidgetShellContentHost` 四个位点 `OnActivated`/`OnDeactivated` 不配对（建议与 `R19-S5-13` 合并）。
- 序列化/版本契约（S8/S2）：`R21-S8-03` `docs/architecture/shortcut-native-abi-v2.md:12`/`:37-45` 仍写掩码 63/7 导出（实际 511/10）。
- 事件订阅泄漏与 VM 生命周期（S4）：`R21-S4-05` `SettingsViewModel.cs:225-226` 订阅 App 级单例两事件、`Dispose()` 漏退订。
- 异步清理与线程调度（S3）：`R21-S3-09` 递归删除 11 处调用仅 2 处 `Task.Run`，`ContentWidgetWindow.NativeDragDrop.cs:1318-1319`/`:1564-1565` 的 `ContinueWith` 无调度器参数、`:1762/:1857/:1897` 在 OLE `OnDrop` 帧内同步删。
- 其余按段散见（S1 6 / S2 12 / S3 6 / S4 14 / S5 7 / S6 8 / S7 6 / S8 1）。

## §5 跨段共性

- **C-1″「取消」语义分层未贯通**：取消在传输层是「立刻抛」，在业务层却是「已完成的子集」，二者没有共享的中间语义（`R21-S1-01` 是本轮最直接的表现）。
- **C-3 `Handled = true` 吞异常**：`App.xaml.cs:6986-7000`/`:7010-7024` 让绝大多数 async 逃逸异常不崩进程，代价是「静默失败」（`R21-S3-02`、`R21-S5-01`、`R21-S6-01/02` 的定级都因此停在 P2/P3）。
- **C-4「成功」语义被下层污染**：上层用「没有异常」当作「已完成」，下层在取消/失败时仍构造「成功形状」的结果对象（`R21-S1-01`、`R20-S10-01` 同类）。
- **C-5 记账漏项**：创建与释放不成对——计时器（`R21-S5-08`）、事件订阅（`R21-S4-05`、`R21-S7-05`）、交互租约（`R21-S6-03`）、版本号（`R21-S8-02`，已修）。
- **C-6 只读/只写不变量依赖「绑定成功」**：`R21-S8-01`（`settings.json`）与同根 `WidgetLayoutStore.cs:161`+`:98` 都从「反序列化成功」推导「可安全写回」，一旦绑定失败不变量消失。

## §6 正面结论

- 更新、备份/恢复、受管存储迁移、文件传输四条链路的**事务骨架与原子性设计成立**（S1 逐条复核 R20 修复，3 条已修项均无回归）。
- 启动链与关闭链结构健全（S3：`OnLaunched` 780 行 + `StartupPipeline`、`ShutdownCoreAsync` 26 步 + `ShutdownSequence` 幂等，无 P0/P1）。
- 序列化契约：`[JsonIgnore]` 切片无漏转发、`AppUpdateManifest` 无 required 字段、`GenerationMode=Metadata` 在 AOT 下可用——三条初始强假设全部被推翻（S8）。
- 原生层 ABI：掩码 511 / 10 导出 / ABI 2 三方一致，`panic = "abort"` 且 `catch_unwind` 计数 0（S9 段 R20 结论沿用）。
- 排除候选累计 90+ 条，每轮都写明推翻依据，避免下一轮重复投入。
- 发布链四条硬契约复核通过：离线自足（`SelfContained=true` + `WindowsAppSDKSelfContained` + ISCC 恒带两 define）、清单安全（pdb 在生成清单前已移出发布目录）、锁文件与 csproj 一致（12 份齐全，多出的仅 SDK 隐式注入的 ILCompiler/ILLink）、13 语言键/占位符一致（13×3220 键、0 重复、0 空值，且 `static_gate.py:124-135` 已是 CI 门禁）。
- 原生壳边界：R20 五项已修项（`PSIZE_T`、`DEVMODE` 220、`lpDirectory` ANSI、JumpList `int` HRESULT、菜单服务器 `\t`/`\n` 协议）全部在位无回归；18 项结构声明尺寸逐一核对正确。

## §7 Round 22 必读空白

1. `Helpers/WidgetTextShadow.cs`（844 行，跨窗口共享静态状态）——连续两轮未全文深读。
2. `WidgetGroupTitleSwitcher.xaml.cs`（1,292 行）+ `Interaction.cs:455-890`。
3. `FileService.cs`（3,260 行）与 `ManagedStorageMigrationService.cs`（597 行，**第二条迁移链**）。
4. `ScreenshotAnnotationLayer.xaml.cs`(1,936) + `ScreenshotAnnotationRasterizer.cs`(1,406，未跟踪)。
5. `SearchPopupWindow.xaml.cs`(3,982) 与 `ContentWidgetWindow.*`(3,408)。
6. `.xaml` 的 `GoToState` ↔ `VisualState` 交叉校验（全仓未做）。
7. `WidgetShell.xaml.cs:3949-3976` `TriggerCapsuleBounce` 疑似永久停在 92% 缩放（S5 待验证，读约 120 行可定论）。
8. `scripts/publish-aot-audit.ps1`（444 KB）除 WMC1510 外的 30+ 阶段断言强度未评估；22 个 `run-aot-*.ps1` 只做模式扫描。
9. `Platform/Win32Helper.cs:700-2600`（窗口/DPI/托盘/截图辅助）与 `Win32Helper.ScreenCapture/DisplayTiming/SessionDisplayFont.cs`（475 行）仅模式扫描；缩略图帧协议未做字节级对拍；Rust COM vtable 20+ 槽位未逐个对 SDK 头。

## §8 下一步

1. ~~收齐 S9/S10~~ 已完成：十段齐，总数回填为 95 条（§1）。
2. 台账 `docs/quality/defect-ledger.md` 追加 round-21 段；`docs/quality/全量任务TODO清单.md` 追加第 43 次循环核验。
3. `docs/quality/rectify/R21-remediation-plan.md`（v1 已出，B1–B5）需按 S9/S10 追加 B6（发布门禁）并吸收独立复核意见。
4. 独立复核 → 分批修复 → 门禁 → 修复效果复审 5 路 → Round 22。

## §9 整改与修复效果复审结果（本轮收口）

### §9.1 整改实施

- 方案：`docs/quality/rectify/R21-remediation-plan.md`（v2，218 行）。独立复核（`R21-remediation-plan-review.md`，263 行）给出 8 条阻断，全部在 v2 中逐条回应；复核同时抽查 5 条 P2 确认为真缺陷，未发现伪缺陷。
- 五批落地（R21-B/C/D/E + 复审驱动批次二/三）：方案 §1 条目全部落地，另修复审新发现。修复面覆盖数据与更新链路（S1-01/S1-02）、排序与宿主（S4-01/S4-02/S8-02）、设置与迁移（S7-01/S7-02/S7-03/S8-01）、交互与窗口（S2-01/S3-01/S3-02/S5-01/S3-06）、发布与原生壳（S10-01/S9-01）。
- 修法取舍的两次关键纠偏：①`R21-S8-01` 复核指出方案 B 不可落地（`ResilientJsonLoadResult` 无宽松解析能力），改 A′（`Utf8JsonReader` 单读 `schemaVersion`，不动契约）；②`R21-S2-01` 的 `try/finally` 修法被 `Windows10WidgetMotionContractTests` 的源码形状断言拦下，改为在 `CommitInteractiveResizeBounds()` 内部兜底——契约测试按源码文本断言缩进与出现次数，同类修法应优先改被调方内部行为。

### §9.2 修复效果复审（V1–V10，五路静态复核）

| 判定 | 条目 |
|---|---|
| 真修好 | `R21-S4-01`、`R21-S3-01`、`R21-S3-02`、`R21-S2-01`、`R21-S7-02`、`R21-S7-03`、`R21-S10-01`、`R21-S8-02` |
| 部分修好 → 已补修 | `R21-S1-01`（`OrganizerService.cs` 撤销收据未过滤 → V6-02）、`R21-S1-02`（`DeletePendingRestoreCore` 仍整体清空 → V6-04）、`R21-S9-01`（count 读取早于尺寸守卫 → V6-03）、`R21-S7-01`（`MemberIds`/`Surfaces` 显式 null → V7-01）、`R21-S8-01`（`_loadedDiskSchemaVersion` 复位解除保护 → V7-03）、`R21-S4-02`（整叠拖拽误设 Manual → V8-01，降序丢失 → V8-05） |
| 误修未落地 → 已补修 | `R21-S5-01`/`R21-S3-06`（6 处 `TryEnqueue(async …)` 仍无 try → V9-02）、`R21-S2-02`（台账虚标，`Collapse.cs:3108` 几何无兜底 → V9-03） |
| 契约影响 | V10 复核：R21 的 20 条修复**未移动任何一条冻结契约数值**（序列化 44 文件/105 调用、切片 `SettingsMigrationService.cs`=58、形状断言、13 语言 3220 键、双锁 miss=0） |

### §9.3 门禁结果

- 构建：**0 错误 / 20 既有警告**。
- 全量测试：**11 失败 / 6207 通过 / 0 跳过 / 6219**；11 条与 R18/R19/R20 基线逐条同源（沙箱 ACL 5、`StorageItems` 1、`HKCU` 只读 1、`BitmapDecoder` 受限令牌 3、`static-baseline.json` 漂移 1），非回归。
- 静态质量门禁（`scripts/quality/static_gate.py`）：**PASS**。`async void` 257 = 基线 257（曾因 `GlanceWidgetSettingsSection.OnUnloaded` 改为 `async void` 及注释字面量超 1，已改为非 async 处理器 + `RunGuardedAsync` 守卫）；同步等待 193 = 193（零余量，`V10-01` 的 `GetAwaiter().GetResult()` 已消耗最后 1 单位）；空 catch 113 ≤ 116；反射 3 = 3；契约断言重放命中 5837 / 失联 15 / 新增 0。

### §9.4 结转 Round 22 的事项

1. `V6-01` 台账 ID 复用已拆分为 `R21-S1-04`（`FileService.cs:1856-1859` 的 P3 仍存活）。
2. `V7-02` `_settingsSchemaNewerThanBuild` 死字段、`V7-06` `_persistFailed` last-write-wins + 零测试、`V6-06` 四条修复缺行为回归测试、`V9-05` 注释措辞、`V9-06` 子文件夹重排不落盘（既有设计边界）—— 均记录不修理由。
3. **发布阻塞 R-1**：`src/DeskBox/packages.aot.lock.json` 仍记 `[2.4.0, )` 而 `DeskBox.csproj:181` 已 2.5.1，干净检出零售发布 `NU1004`；两份 AOT 锁需在提交时一并纳入。
4. **环境漂移**：未跟踪的 `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`（12 处 P/Invoke）使 `PlatformInterop_StaysInsideThePlatformDomain` 红、`scripts/quality/static-baseline.json` 待更新。

