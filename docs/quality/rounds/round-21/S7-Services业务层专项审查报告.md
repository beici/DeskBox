# Round 21 · S7 Services 业务层专项审查报告

> 审查段：S7（`src/DeskBox/Services/` 业务层，剔除 S1 归属的数据安全/更新/备份链路）
> 审查方式：**纯静态**（`read` + `Select-String`/`Get-Content`/`Get-ChildItem`；未运行应用、未 `dotnet build`/`test`、未 `cargo`、未执行任何脚本、未修改任何源码/配置/测试）
> 基线：`E:\DeskBox` 工作树，Round 21 派单时状态
> 上一轮同段：`docs/quality/rounds/round-20/S7-Services业务层专项审查报告.md`（21 条，P0 0 / P1 0 / P2 8 / P3 13，覆盖率 10.3%）

---

## §0 摘要

**一句话结论**：Services 业务层的**正常路径**工程质量明显高于 R20 的判断（事务提交/回滚线性化、路径闸门、世代号状态机、事件隔离的"样板实现"都存在且写法正确），本轮新增缺陷**几乎全部落在"跨进程/掉电持久性"与"约定只在一处生效"这两个面上**：写入端普遍缺少 `flushToDisk`、迁移流水线把"链已排空"误当成"已落盘"、`ResilientJsonStore` 的一次瞬时失败会永久降级备份冗余、同一类事件广播在 10 个文件里做了隔离而在另外 91 处没做。

**立案 12 条**：P0 **0** / P1 **0** / P2 **6** / P3 **6**。
**另**：观察项 15 条（§3），已排除候选 10 条（§4.2），历史条目复核 8 条（§6.2）。

**最值得复核的 3 条**：

1. **R21-S7-02**（P2）`Migration_9_To_10` 的"durable checkpoint"承诺在实现上不成立 —— `SettingsMigrationService.cs:828` 依赖 `MusicSettingsStore.WaitForPendingPersist()`，而该方法的链路 `catch` 吞掉一切异常（`MusicSettingsStore.cs:106-120`），于是**写入失败也会推进 schema 检查点**，三条音乐旧字段永久丢失且永不重试。
2. **R21-S7-01**（P2）`Migration_11_To_12` 只守卫了 `WidgetGroups`/`WidgetTopologyLayouts` 而漏掉 `Widgets` —— `SettingsMigrationService.cs:397` 首次裸用，`"widgets": null` 的 v11 文件会 NRE，流水线 `catch` 后**迁移链永久停在 v11**，v12→v15 全部不再执行。
3. **R21-S7-03**（P2）`settings.json`/`widget-layout.json` 的临时文件只 `stream.Flush()`、从不 `flushToDisk` —— `SettingsService.cs:1425`、`:1450`；同仓 `WidgetLayoutStore.cs:270` 已经写对，说明这是遗漏而非设计，掉电后可能得到零长度/截断的正式文件。

---

## §1 覆盖

### §1.1 范围与规模

| 项 | 值 |
|---|---|
| `src/DeskBox/Services/` 文件数 | **404** 个 `.cs`（扁平结构，无子目录） |
| 总行数（`(Get-Content $f).Count` 累加） | **122,265** |
| S1 归属剔除 | **19** 个文件 / **15,863** 行 |
| **S7 实审范围** | **385** 个文件 / **106,402** 行 |

> 口径说明：`Measure-Object -Line` 会跳过空行，本轮全程使用 `(Get-Content $f).Count`；早期草稿中的 "95,387 行" 是错误口径，已废弃。

**S1 剔除清单（本报告不评）**：`AppUpdateService.cs`、`AppUpdateServiceFactory.cs`、`StoreAppUpdateService.cs`、`IAppUpdateService.cs`、`ArchiveZipService.cs`、`CloudBackupService.cs`、`DeskBoxDataBackupService.cs`、`DeviceIdentity.cs`、`FolderWatcherService.cs`、`ICloudBackupTransport.cs`、`ManagedStorageMigrationService.cs`、`WebDavBackupTransport.cs`、`FileService.cs`、`FileService.CaseOnlyRename.cs`、`FileService.OpenItem.cs`、`FileService.PathResolution.cs`、`FileService.ShellTransfer.cs`、`FileService.StorageCopy.cs`、`FileService.TransferProgress.cs`。

### §1.2 深读清单（逐行/整文件读）

| 文件 | 行数 | 读法 |
|---|---|---|
| `SettingsService.cs` | 3,831 | 精读 736-995、1140-1197、1190-1990、2160-2279、433-522（合计 ≈1,250 行） |
| `SettingsMigrationService.cs` | 854 | **全文** |
| `DesktopOrganizationTransaction.cs` | 849 | **全文** |
| `QuickCaptureSettingsCoordinator.cs` | 780 | **全文** |
| `MusicSessionService.cs` | 763 | 结构扫描 + 关键方法 |
| `TodoWidgetStore.cs` | 704 | **全文** |
| `WeatherService.cs` | 631 | **全文** |
| `ResilientJsonStore.cs` | 604 | **全文** |
| `LocalizationService.cs` | 580 | **全文** |
| `TodoSettingsCoordinator.cs` | 553 | **全文** |
| `QuickCaptureStore.cs` | 425 | **全文** |
| `PomodoroSettingsStore.cs` | 380 | **全文** |
| `DesktopAutoOrganizationStateMachine.cs` | 359 | **全文** |
| `JumpListService.cs` | 332 | **全文** |
| `ScreenshotSettingsStore.cs` | 332 | 结构扫描（与 Pomodoro 同构） |
| `ThemeService.cs` | 311 | **全文** |
| `WidgetLayoutStore.cs` | 309 | **全文** |
| `MusicSettingsStore.cs` | 296 | **全文** |
| `WeatherCacheStore.cs` | 211 | **全文** |
| `TrayToggleRequestQueue.cs` | 188 | **全文** |
| `QuickCaptureService.cs` | 2,377 | 头部 1-150（`_gate`/`_dataTrusted`/`_loadTrustedSource` 契约） |
| `WidgetManager.cs` | 3,357 | 定点 495-574、1580-1607（tray 状态机入口） |
| `Models/AppSettings.cs` | 833 | 1-80（`[JsonIgnore]` 切片 + facade 契约） |
| `Services/PerformanceSettingsPolicy.cs` | — | 265-312（`ApplyPreset` 归一性验证） |
| `Contracts/CapsuleOptionKinds.cs` | — | 72-161（capsule 归一化验证） |

**深读合计 ≈ 10,060 行**（S7 范围的 **9.5%**，较 R20 的 10.3% 绝对量提升约 3.5 倍：R20 ≈ 2,900 行 → R21 ≈ 10,060 行）。

### §1.3 模式扫描结果

| 模式 | 命中 | 结论 |
|---|---|---|
| `async void` | **3**（`TodoReminderService.cs`×1、`FolderWatcherService.cs`×1(S1)、`DisplayTopologyTransitionCoordinator.cs`×1） | 三处均有内层 `try/catch`（R20 §4.2 第 9/10 条已排除） |
| `Task.Run` | `FileService.cs` 25、`EverythingSearchService.cs` 7、`OrganizerService.cs` 6、`DesktopOrganizationTransaction.cs` 4、`SettingsService.cs` 4、`StoreStartupService.cs` 4、`MusicVolumeService.cs` 4、其余 ≤3 | 未见"`Task.Run` 包裹同步锁导致线程池饥饿"的成串位点 |
| `lock (` | `FolderWatcherService.cs` 32、`ReservedHotkeyHookService.cs` 20、`SettingsService.cs` 20、`DesktopDoubleClickActivationService.cs` 17、`WidgetSurfaceRegistry.cs` 14、`HotkeyRecorderHookService.cs` 14、`SearchHistoryService.cs` 13、`LocalizationService.cs` 13、`DesktopAutoOrganizationStateMachine.cs` 12、`SimpleMarkdownRenderer.cs` 11、`PomodoroSettingsStore.cs` 10、`ScreenshotSettingsStore.cs` 10 | 全部为短临界区内存操作，无 `await` 内持 `lock` |
| `.WaitAsync()` **无取消令牌** | **66 处 / 17 个文件** | 见 §3-13（可观测但不单独立案） |
| `?.Invoke(` **无逐订阅者隔离** | **91 处** | 见 §2-R21-S7-05 / §4.1(a) |
| `GetInvocationList`（正确隔离） | **10 个文件**（`CloudBackupService.cs:866`、`FileTransferSessionRegistry.cs:311`、`GlanceWidgetStore.cs:326`、`LocalizationService.cs:150`、`PomodoroSettingsStore.cs:358`、`ScreenshotSettingsStore.cs:314`、`SettingsService.cs:1525`/`:1604`、`ThemeService.cs:289`、`TodoReminderService.cs:685`） | 对照面 |
| `public event` | **50** | 隔离率 10/50 文件 |
| `static` 可变状态 | `CitySearchService.cs:53-54`、`DesktopIconGeometryService.cs:51-57`、`DeskBoxClipboardWriteScope.cs:5-11`、`ActiveDeskBoxDragRegistry.cs:13-19`、`CompositorClockBoostCoordinator.cs:77`、`ResilientJsonStore.cs`（`s_unreadablePrimaries`） | `ResilientJsonStore` 的粘滞问题见 R21-S7-04 |

### §1.4 覆盖声明与空白

- 深读量 **10,060 行 ≥ 10,000 行目标**，已达成，无不足声明。
- **仍未逐行覆盖（下轮必读）**：
  1. `QuickCaptureService.cs`（2,377 行，本段最大单文件）—— 仅读头 150 行，`_gate` 的 28 处 `WaitAsync` 与 `_dataTrusted` 语义只做了契约级确认。
  2. `OrganizerService.cs`（746）、`DesktopOrganizationRecoveryStore`、`DesktopOrganizationBaseline`（152）—— 只通过 `DesktopOrganizationTransaction` 的调用点间接确认。
  3. `SearchEngineService.cs`（797）、`EverythingSearchService.cs`（682）、`SearchHistoryService.cs`（383）—— 沿用 R20 结论，未复读正文。
  4. `MusicSessionService.cs`（763）、`MusicVolumeService.cs`（787）—— 只做结构扫描。
  5. `WidgetSurfaceRegistry.cs`（659）、`SimpleMarkdownRenderer.cs`（386）、`StoreStartupService.cs`（343）、`DirectStartupTaskBackend.cs`（815）—— 仅模式扫描。
  6. `TrayService` **在本仓不存在**；`ShellContextMenuProxy` 位于 `src/DeskBox/Helpers/ShellContextMenuProxy.cs:21`（属 Helpers，归 R19-S7 段），二者均为派单范围与实际代码不符之处，见 §7-3。

---

## §2 缺陷清单

### R21-S7-01 · P2 · 置信度：高

**`Migration_11_To_12` 未守卫 `settings.Widgets`，`null` 值使迁移链永久停在 v11**

- **位点**：`src/DeskBox/Services/SettingsMigrationService.cs:397`（首次裸用）；守卫缺失位置 `:392-393`。
- **证据**：
  - `:392` `settings.WidgetGroups ??= [];`
  - `:393` `settings.WidgetTopologyLayouts ??= [];`
  - `:397` `foreach (WidgetConfig widget in settings.Widgets)` ← **无 `??=`**
  - 同方法内其余裸用：`:459`、`:502`、`:523`（均为 `foreach (WidgetConfig widget in settings.Widgets)`）；另有 `group.MemberIds`（`:435`、`:447`）与 `profile.Surfaces`（`:470`、`:557`）同样无守卫。
  - "字段可为 null"由 `Migration_0_To_1:207` `settings.WidgetGroups ??= [];` 与 `:204` 对 `settings.Widgets` 的同类守卫反证——流水线作者自己承认这些集合可能以 `null` 出现在磁盘文档里。
- **触发条件**：v11 的 `settings.json` 显式写出 `"widgets": null`（手改、外部工具生成、或某次历史写入把 `null` 序列化下来）。
- **影响**：`RunMigrationsOnCopy` 的 `catch`（`:119-129`）记录 `"[SettingsMigration] Migration from version 11 failed: … state untouched, stopping at schema version 11 (will retry on next launch)"` 并 `break`。于是**迁移链永久停在 v11**：v12→v13（拓扑档案合并）、v13→v14、v14→v15 全部永不执行；每次启动重试一次并再次失败。用户不会看到任何 UI 报错，只是"设置再也不会被升级"。
- **置信度**：高（纯静态可判定：无任何路径在 `:397` 之前把 `Widgets` 置为非 null）。
- **修法**：在 `:392` 之前补 `settings.Widgets ??= [];`，并对 `:435`/`:447`/`:470`/`:557` 的成员集合同样补 `??= []`。更稳的做法是把"切片集合非空化"提到 `RunMigrationsOnCopy` 的每步之前（`:107` 反序列化成功后统一执行），这样任何未来新增步骤都不会再踩。
- **同根位点**：`Migration_12_To_13:600`（`settings.WidgetTopologyLayouts.Count`，即历史 R19-S10-02，复核仍存在，见 §6.2）；`Migration_12_To_13:607`、`:656`。

### R21-S7-02 · P2 · 置信度：高

**`Migration_9_To_10` 的"durable checkpoint"承诺不成立：`WaitForPendingPersist()` 在写入失败时也正常返回，旧音乐字段永久丢失**

- **位点**：`src/DeskBox/Services/SettingsMigrationService.cs:828`；根因在 `src/DeskBox/Services/MusicSettingsStore.cs:106-120` 与 `:133-142`。
- **证据**：
  - 文档承诺 `SettingsMigrationService.cs:807-815`：「the checkpoint may only advance once the migrated file is durable, or a crash in the window between the background write and the schema-version stamping would lose the store entirely.」
  - 实现 `:816-829`：
    ```csharp
    var store = new MusicSettingsStore(musicDataDirectory);
    store.Update(target => ApplyLegacyFields(target, settings));
    store.WaitForPendingPersist();
    ```
  - `MusicSettingsStore.Update` 的链路节点（`:106-120`）形如 `try { await predecessor; await PersistAsync(snapshot); } catch (Exception ex) { App.Log(...); }` —— **异常在链内被吃掉**。
  - `WaitForPendingPersist`（`:133-142`）只是 `chain.GetAwaiter().GetResult()`，因此**永不抛出**。
  - `PersistAsync`（`:203-219`）确实 `throw`，但它的调用者（链节点）把异常吞了。
- **触发条件**：升级后首次启动时 `%LOCALAPPDATA%\DeskBox\music\settings.json` 不可写（ACL 拒绝、被同步盘/杀软短暂独占、磁盘满、目录只读）。
- **影响**：`ApplyLegacyFields`（`:831-836`）迁移的三条字段 —— `MusicUseArtworkBackdrop`、`MusicEnableCoverHoverMotion`、`MusicDisplayMode` —— 从未落盘，但流水线照常把 `SchemaVersion` 推到 10 并 `SaveToFileOnlyAsync()`。由于 `:819` 的守卫是 `if (File.Exists(Path.Combine(musicDataDirectory, "settings.json"))) return;`，而文件不存在，**下次启动会再跑一次**；可一旦某次写入"部分成功"（文件被创建但内容为默认值），守卫就会永久跳过，用户的封面背景/悬停动效/显示模式偏好**静默丢失且不可恢复**。
- **置信度**：高（吞异常与"永不抛出"均为直接可读事实）。
- **修法**：让 `MusicSettingsStore.Update` / `SaveAsync` 把链路结果暴露出来（例如链节点捕获后 `Interlocked.Exchange(ref _lastPersistError, ex)`，`WaitForPendingPersist` 在排空后 `throw`/返回 `bool`），迁移侧改为"只有 `WaitForPendingPersist()` 返回成功才允许推进检查点"；或者最简版——迁移后在 `:829` 之后校验 `File.Exists(musicSettingsPath)`，不存在则 `throw` 让流水线停在 v9 重试。
- **同根位点**：`PomodoroSettingsStore.cs:150-158`、`ScreenshotSettingsStore.cs:111-125`（同一"链内吞异常"模式）；`Migration_9_To_10.MigrateAsync:838-853`（`await store.SaveAsync(migrated)`，同样的吞）。

### R21-S7-03 · P2 · 置信度：中高

**`settings.json` / `widget-layout.json` 的临时文件从不 `flushToDisk`，掉电后可能得到零长度或截断的正式文件**

- **位点**：`src/DeskBox/Services/SettingsService.cs:1425`（`WriteSettingsTempFileAsync`）、`:1450`（`WriteLayoutTempFileAsync`）。
- **证据**：
  - `:1425` `stream.Flush();`（无参 → 只刷 OS 缓存）
  - `:1450` `stream.Flush();`（同上）
  - 对照正确实现：`WidgetLayoutStore.cs:270` `stream.Flush(flushToDisk: true);`；`ResilientJsonStore.cs:501-511` 的兜底路径也用了 `FileOptions.WriteThrough` + `stream.Flush(flushToDisk: true)`。
  - 提交路径 `ResilientJsonStore.SaveCoreAsync` 首选 `File.Replace(tempPath, storePath, backupPath, true)`（`:353-400`）——**`File.Replace` 只保证元数据原子替换，不保证被替换文件的数据已落盘**。
  - 同族遗漏：`QuickCaptureStore.cs:165-197` 的 `SaveAsync` 同样只做流写入，未 `flushToDisk`。
- **触发条件**：写入完成、`File.Replace` 返回成功，但在 OS 把脏页写回磁盘之前掉电/硬复位/蓝屏。
- **影响**：NTFS 已提交"新文件就位"的元数据，但文件内容仍是未初始化簇 —— 重启后 `settings.json` 可能为零长度或半截 JSON。此时 `ResilientJsonStore` 会走 `QuarantineCorruptFile`（`:99`/`:114`）→ 回退 `.bak`。**但 `.bak` 是上一次保存的版本**，因此用户丢失的是"最后一次保存的全部设置"；若 `.bak` 也因同样原因损坏，则 `LoadAsync` 落入 `catch`（`:1011-1057`）→ `PreserveSettingsFileBeforeDefaults()` + **全部设置重置为默认值**。这属于"数据丢失"，且触发条件（掉电）在桌面小工具这种常驻程序上并非罕见。
- **置信度**：中高（代码事实确定；"实际掉电概率/影响面"无法静态量化，故不升 P1）。
- **修法**：两处 `stream.Flush()` 改为 `stream.Flush(flushToDisk: true)`（与 `WidgetLayoutStore.cs:270` 对齐）；`QuickCaptureStore.SaveAsync` 同步补齐。
- **同根位点**：`QuickCaptureStore.cs:165-197`；`ResilientJsonStore` 的 `SaveInPlaceWithVerifiedBackupAsync` 已正确，无需改。

### R21-S7-04 · P2 · 置信度：高

**`ResilientJsonStore.s_unreadablePrimaries` 只在"保存时"清除，一次瞬时读失败会让该存储**永久**失去 `.bak` 冗余**

- **位点**：`src/DeskBox/Services/ResilientJsonStore.cs:92`（置位）、`:230`（唯一的清除点）、`:393`（后果分支）。
- **证据**：
  - `:92` 瞬时读失败时 `s_unreadablePrimaries[storePath] = 0;`（注释说明"下一次保存前先把旧文件挪开，避免覆盖可能仍有救的内容"）。
  - 全文件唯一清除点是 `:230` `if (!s_unreadablePrimaries.TryRemove(storePath, out _) || !File.Exists(storePath))` —— 在 `PreserveUnreadablePrimary` 内部。
  - **成功读取路径**（`:102-117` 命中 Primary 并直接返回）**不触碰该字典**，因此一次 `IOException`/`UnauthorizedAccessException` 之后，即使后续每次读取都成功，标记也一直留着。
  - 后果链：下一次保存 → `SaveCoreAsync:366` 调 `PreserveUnreadablePrimary` → `TryRemove` 成功 → `MoveFile(storePath, $"{storePath}.unreadable-…")` 把**当前健康的主文件**改名挪走 → `File.Exists(storePath)` 变 false → 走 `:393` 的 `File.Move(tempPath, storePath)` 分支（**不是 `File.Replace`**）→ **不产生 `.bak`**。
- **触发条件**：任一存储（`settings.json`、`todo` 各 widget 存储、`quick-capture.json`、`weather-cache.json`…）在程序生命周期内出现过**一次**瞬时读失败（同步盘/OneDrive 占位符、杀软扫描、短暂 ACL 抖动都会触发），随后正常保存。
- **影响**：该存储的"主 + 备份"双保险退化为单点。之后任何一次主文件损坏（含 R21-S7-03 的掉电场景）都**没有 `.bak` 可回退**，`LoadWithResultAsync` 只能返回默认值。数据丢失面 = 该存储的全部内容。注意 `.unreadable-*` 旁路文件最多保留 3 份（`MaxUnreadableAsides = 3`），无法充当长期备份。
- **置信度**：高（`TryRemove` 全仓仅此一处，已 `Select-String` 确认）。
- **修法**：在 `LoadWithResultAsync` 成功读取 Primary 的分支里 `s_unreadablePrimaries.TryRemove(storePath, out _)`（即"读成功就撤销不可读判定"）；或把该字典改为"带 TTL 的软标记"。
- **同根位点**：无（单点）；但同一字典的 `PruneUnreadableAsides` 上限 3 也建议在修法里一并复核。

### R21-S7-05 · P2 · 置信度：高

**`QuickCaptureSettingsCoordinator` 的 `Changed`/`DiagnosticsChanged` 裸广播：一个订阅者抛异常会截断其后所有订阅者，并把异常抛回设置写入方**

- **位点**：`src/DeskBox/Services/QuickCaptureSettingsCoordinator.cs:182`、`:247`、`:296`、`:448`、`:464`、`:586`、`:661`、`:736`、`:757`。
- **证据**：
  - 九处全部形如 `Changed?.Invoke();` / `if (before != current) Changed?.Invoke();` / `private void OnDiagnosticsChanged() => DiagnosticsChanged?.Invoke();`。
  - 同仓**已确立的正确写法**：`ThemeService.cs:282-302`（`RaiseAppearanceChanged`，含 DEF-019 注释解释为什么要逐订阅者隔离）、`LocalizationService.cs:143-162`（`RaiseLanguageChanged`，日志 `"[LocalizationService] LanguageChanged handler '...' threw: {ex.Message}"`）、`SettingsService.cs:1517-1537`、`:1602-1616`、`PomodoroSettingsStore.cs:350-369`、`ScreenshotSettingsStore.cs:306-322`。
  - 全段统计：Services 内 **91 处**裸 `?.Invoke(`，仅 **10 个文件**用 `GetInvocationList`。
- **触发条件**：任一订阅者（Widget/ViewModel 侧的刷新回调）抛异常。最现实的场景是订阅者在窗口已关闭后访问已释放的 UI 对象。
- **影响**：`MulticastDelegate.Invoke` 在第一个订阅者抛异常时**立即中止**，后续订阅者**收不到通知** —— 表现为"剪贴板开关点了，但最近列表/标签页/诊断面板里有一部分不刷新"，且下一次操作可能又正常，极难复现。更严重的是异常会从 `PublishIfChanged` 一路抛回调用它的 setter（`SetClipboardEnabledAsync`/`SetRecentLimit`…），使 `SaveRecordingAsync` 的 `finally`（`:604-612`）之外的后续逻辑被跳过。
- **置信度**：高。
- **修法**：抽一个 `EventBroadcast.RaiseSafely(Delegate? handler, string owner, string eventName)` 工具（内部 `GetInvocationList()` + 逐项 try/catch + `App.Log`），把 `QuickCaptureSettingsCoordinator` 的九处替换掉；并作为棘轮逐步收编其余 81 处（建议在 §4.1(a) 单独立项）。
- **同根位点**：`QuickCaptureService.cs:86`（`public event Action? Changed;`，同类裸广播）；其余 81 处见 §4.1(a) 清单口径（`Select-String -Pattern '\?\s*\.\s*Invoke\('`）。

### R21-S7-06 · P2 · 置信度：中高

**Jump List 的 AUMID 只写到 `{userprograms}` 快捷方式；机器级安装下 Jump List 永不出现，且日志显示"成功"**

- **位点**：`src/DeskBox/Services/JumpListService.cs:243-249`（`EnsureShortcutAumid`）；对照 `installer/DeskBox.Installation.iss:185-186`。
- **证据**：
  - `JumpListService.cs:243-245`：
    ```csharp
    string shortcutPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "DeskBox.lnk");
    ```
    `SpecialFolder.Programs` 是**当前用户**的开始菜单程序组（`{userprograms}`）。
  - `:246-249` 文件不存在时**静默 `return`**（无日志）。
  - `installer/DeskBox.Installation.iss:185` `{userprograms}\DeskBox.lnk`、`:186` `{commonprograms}\DeskBox.lnk` —— 安装器把两处都列为候选快捷方式位置。
  - `RegisterAppUserModelId()` `:24-48` 在 `EnsureShortcutAumid()` 之前已成功 `SetCurrentProcessExplicitAppUserModelID`（`:28`），因此 `:31` 的失败分支不会命中，`:35` 的日志（如 "AUMID registered"）照常输出。
- **触发条件**：以机器级（`PrivilegesRequired=admin` / all-users）安装，快捷方式只落在 `{commonprograms}`。
- **影响**：快捷方式的 `System.AppUserModelID` 属性从未被写入 → 任务栏把 DeskBox 当作"未声明 AUMID 的进程"，Jump List 无法绑定 → `ConfigureAsync`（`:54-83`）写的四项快捷动作（切换 Widget / 新建文件夹 Widget / 打开设置 / 打开存储目录）**在任务栏右键菜单里永远看不到**。由于 `ConfigureAsync` 的 `SaveAsync()` 本身成功，日志无任何异常，属于典型"静默失效"。
- **置信度**：中高（代码事实确定；"机器级安装是否为受支持配置"需 Lead 确认 —— 若产品只支持 per-user 安装，可降 P3）。
- **修法**：`EnsureShortcutAumid` 遍历候选路径（`{userprograms}`、`{commonprograms}`、`{commondesktop}`、任务栏固定项 `%APPDATA%\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\DeskBox.lnk`），对**所有存在**的快捷方式写 AUMID；全都不存在时输出一条 `App.Log` 便于诊断。
- **同根位点**：无。

### R21-S7-07 · P3 · 置信度：高

**`TodoWidgetStore.SanitizeWidgetId` 放过 `..`，且空结果回退到随机 Guid 会让删除目标与写入目标错位**

- **位点**：`src/DeskBox/Services/TodoWidgetStore.cs:512-519`。
- **证据**：实现为"把 `Path.GetInvalidFileNameChars()` 中的字符替换成 `_`，若结果空白则返回 `Guid.NewGuid()`"。`..` 不含任何非法文件名字符，因此原样通过；随后 `Path.Combine(widgetsRoot, "..")` 指向父目录。
- **触发条件**：`WidgetConfig.Id` 为 `..`（只可能来自手改 `settings.json` 或异常构造），或为纯空白字符串（走随机 Guid 分支）。
- **影响**：
  - `..` 分支：todo 存储的读写与 `DeleteForWidgetAsync` 的目录删除都会落到 `widgets/` 的父目录上，存在误删相邻数据的风险。
  - 随机 Guid 分支：`SanitizeWidgetId` 每次调用都返回**不同的** Guid，于是"写入时的目录名"与"删除时的目录名"不一致，`DeleteForWidgetAsync` 删不到真正的目录，残留数据。
- **置信度**：高（逻辑确定）。
- **修法**：拒绝 `"."`/`".."`/含分隔符/以空格或点结尾的 id；空白或非法时返回**确定性**回退（例如 `"_invalid_" + SHA256(id)[..16]`），保证同一 id 永远映射到同一目录。
- **同根位点**：`QuickCaptureStore` 的 `s_pathGates` 键同样直接用 `_storePath`，但路径来源不同，暂不并案。

### R21-S7-08 · P3 · 置信度：高

**`QuickCaptureStore.Normalize` 无条件把 `Version` 压回 4，高版本文档被静默降级覆盖**

- **位点**：`src/DeskBox/Services/QuickCaptureStore.cs:202`。
- **证据**：`:202` `data.Version = CurrentVersion;`（`CurrentVersion = 4`，`:25`），**没有任何版本条件判断**，也没有"读到更高版本就拒写"的分支。对比同段其他存储：`WidgetLayoutStore.cs:98` 有 `CanWrite => _loadedSchemaVersion <= CurrentSchemaVersion`，`SettingsService.cs:1202-1225` 有"磁盘 schema 更新则拒绝保存"的守卫。
- **触发条件**：用户从新版本回滚到旧版本（或并存两个版本的安装），`quick-capture.json` 是 v5+。
- **影响**：v5 的未知字段在反序列化时被丢弃，随后 `SaveAsync` 把 v4 文档写回 —— **新版本新增的数据被旧版本永久抹掉**。无日志、无备份差异提示（`.bak` 也会被下一次保存覆盖）。
- **置信度**：高。
- **修法**：仿 `WidgetLayoutStore` 增加 `_loadedVersion` 与 `CanWrite`；`Normalize` 只在 `data.Version < CurrentVersion` 时升级，读到更高版本时置只读标志并跳过保存。
- **同根位点**：`WeatherCacheStore.cs:192-196` + `:155`（见 R21-S7-09）。

### R21-S7-09 · P3 · 置信度：高

**`WeatherCacheStore.Normalize` 丢弃高版本缓存后，`UpdateAsync` 立即以 v1 覆盖**

- **位点**：`src/DeskBox/Services/WeatherCacheStore.cs:192-196`（丢弃）、`:155`（盖章写回）。
- **证据**：
  - `:192-196`：`if (state.SchemaVersion <= 0 || state.SchemaVersion > WeatherCacheState.CurrentSchemaVersion) { return new WeatherCacheState(); }` —— 读到更高版本时**整份丢弃**，返回空状态。
  - `:148-170` `UpdateAsync`：`state = await LoadCoreAsync()` → `update(state)` → `:155` `state.SchemaVersion = WeatherCacheState.CurrentSchemaVersion;` → `ResilientJsonStore.SaveAsync` → `return true`。
- **触发条件**：`weather-cache.json` 由更高版本写入。
- **影响**：高版本文档被 v1 空文档覆盖，`LastLocation` 与 `LastForecast` 丢失 → 下次启动天气 Widget 需要重新定位/重新拉取。因为是纯缓存，影响有限，故 P3。
- **置信度**：高。
- **修法**：与 R21-S7-08 同一修法（读到高版本则只读），或至少在丢弃时 `App.Log` 一条可诊断记录。
- **同根位点**：`WeatherCacheStore.cs:183-187`（`LoadCoreAsync` 任何读失败都返回空状态，随后 `UpdateAsync` 会把空状态 + 单次更新写回 —— `SaveForecastAsync` 会静默丢掉 `LastLocation`，`SaveLocationAsync` 会静默丢掉 `LastForecast`；同一修法域）。

### R21-S7-10 · P3 · 置信度：中高

**Jump List 的"切换 Widget"入口绕过 `ToggleWidgetsFromTrayAsync` 的串行状态机：TOCTOU + 无 parity 折叠**

- **位点**：`src/DeskBox/Services/JumpListService.cs:131-132`；契约在 `src/DeskBox/Services/WidgetManager.cs:507-510`。
- **证据**：
  - `JumpListService.cs:131-132`：
    ```csharp
    bool anyVisible = wm.HasVisibleWidgets;
    await wm.SetAllWidgetsVisibleAsync(!anyVisible);
    ```
  - `WidgetManager.SetAllWidgetsVisibleAsync`（`:1587-1592`）经 `ExecuteTrayVisibilityOperationAsync` 拿到 `_trayVisibilityOperationGate`（`:556`），因此**操作本身是串行的**；但它**不经过 `TrayToggleRequestQueue`**，即没有奇偶折叠（`TrayToggleRequestQueue.cs:157`）也没有 350 ms 双击抑制（`:34-35`、`:72-87`）。
  - `WidgetManager.cs:507-510` 的文档明确要求「Hotkeys and tray clicks must use this entry point so they share one serialized state machine.」—— Jump List 这条路径从未迁移。
- **触发条件**：托盘单击/hotkey 触发的切换正在队列中（尚未执行），用户同时点击 Jump List 的"切换 Widget"。
- **影响**：`HasVisibleWidgets` 在 `await` **之前**采样，读到的是**尚未生效**的状态 → Jump List 请求的方向与用户看到的结果相反（本该显示却隐藏）。另外"托盘单击 + 350 ms 内 Jump List 点击"本应折叠为无操作，实际会执行两次独立操作。
- **置信度**：中高（时序窗口窄，但代码事实与契约冲突确定）。
- **修法**：`JumpListService` 的 `ArgToggleWidgets` 分支改为 `await wm.ToggleWidgetsFromTrayAsync("jumplist")`，把方向判定交给队列内部的 `ShouldHideWidgetsForTrayToggle()`。
- **同根位点**：`WidgetManager.cs:1587-1592` 自身也是第三个切换入口（被 `SettingsViewModel`/命令调用），同样绕过队列 —— 建议一并收编。

### R21-S7-11 · P3 · 置信度：中高

**`QuickCaptureSettingsCoordinator.StopCoreAsync` 的 wait-then-release 屏障后立即 `Dispose()`，排队中的 waiter 会在已释放的信号量上 `Release()`**

- **位点**：`src/DeskBox/Services/QuickCaptureSettingsCoordinator.cs:775-778`。
- **证据**：
  ```csharp
  await _widgetGate.WaitAsync();   // :775  屏障：等当前 widget 操作结束
  _widgetGate.Release();           // :776  立刻归还
  _lifetime.Dispose();             // :777
  _widgetGate.Dispose();           // :778
  ```
  `ApplyWidgetAsync`（`:670-687`）的 `finally { _widgetOperationActive = false; _widgetGate.Release(); }`（`:684-685`）是唯一的归还点。若在 `:775` 之前已有 waiter 排队（另一个 `SetEnabledAsync` 正在 `:675` 等待），`:776` 的 `Release()` 会把它唤醒，随后 `:778` 释放信号量；该 waiter 进入 `try` 后在其 `finally` 里对**已释放**的 `SemaphoreSlim` 调用 `Release()` → `ObjectDisposedException`，并且该异常会**替换掉 `finally` 里原本要抛出的异常**。
- **触发条件**：关闭流程与一次进行中的 widget 开关操作重叠（例如用户在设置页连点开关后立刻关窗）。
- **影响**：`ObjectDisposedException` 从 `SetEnabledAsync`（`:544`）抛给调用方；若调用方是 UI 事件处理器，表现为关闭阶段的未处理异常（是否导致崩溃取决于上层是否有兜底 `try`）。同时 `_widgetOperationActive` 可能停在 `true`，影响 `CommitEnabledState`（`:622-630`）。
- **置信度**：中高（时序窗口窄；`SemaphoreSlim.Release()` 在 `Dispose()` 后的行为在 .NET 上确定抛 `ObjectDisposedException`）。
- **修法**：`:775-776` 的屏障改为"取消 + 等待"：先 `_lifetime.Cancel()`（已在 `:772` 做过），再 `await _widgetGate.WaitAsync()` 后**不再 Release**（把 `Dispose()` 交给 `ApplyWidgetAsync` 的 `finally` 兜底判断，或用 `_stopping` 标志让 `finally` 跳过 `Release()`）；更简单的是**不 Dispose `_widgetGate`**（`SemaphoreSlim` 无未托管句柄时 `Dispose` 收益极低）。
- **同根位点**：`TodoSettingsCoordinator.cs:549-551` 是同一模式的正确版本（先 `WaitAsync()` 再 `Dispose()`，但那里没有 `Release()` 屏障，故无此问题）。

### R21-S7-12 · P3 · 置信度：高

**`JumpListService.ConfigureAsync` 先 `Clear()` 再逐项 `AddItem`（异常被逐项吞掉），全部失败时仍 `SaveAsync()` 一个空 Jump List**

- **位点**：`src/DeskBox/Services/JumpListService.cs:67`、`:74`、`:181-184`。
- **证据**：`:67` `jumpList.Items.Clear();` → `:69-72` 四次 `AddItem(...)` → `:74` `await jumpList.SaveAsync();`。而 `AddItem`（`:166-185`）在 `CreateWithArguments` 或 `Items.Add` 失败时 `catch` 后仅 `App.LogVerbose`（`:181-184`），**不向调用方报告**。
- **触发条件**：`JumpListItem.CreateWithArguments` 在语言资源缺失（`displayName` 为空/超长）或 Jump List 已达系统上限时抛异常。
- **影响**：四个动作全部添加失败时，`:74` 仍会把"空列表"保存下去，**摧毁用户此前已配置的 Jump List 内容**（包括系统/其他渠道添加的项，因为 `:67` 已 `Clear()`）。日志只有 Verbose 级别。
- **置信度**：高。
- **修法**：`AddItem` 返回 `bool`，`ConfigureAsync` 统计成功数；成功数为 0 时**跳过 `Clear()`/`SaveAsync()`**（或至少跳过 `SaveAsync`），并输出 `App.Log`。
- **同根位点**：无。

---

## §3 观察项

> 未单独立案，但值得记录/复核。

1. **`LocalizationService.T()` 在 1,200+ 调用点上取全局设置锁** —— `LocalizationService.cs:37`、`:164-195` → `SettingsService.cs:502-505`（`get { lock (_lock) return _settings; }`）。而 `_lock` 在 `WriteSettingsTempFileAsync`（`:1372-1421`）里被持有跨越 12 遍归一化 + 整个 JSON DOM 构建。任何一次防抖保存期间，UI 线程上的每次字符串查找都会阻塞。修法：在 `LocalizationService` 缓存解析后的 culture 名，订阅 `SettingsChanged` 失效。
2. **`WeatherService.cs:198-207` 丢弃 `SaveForecastAsync` 的 `Task<bool>` 返回值**（R20 §3 条目，仍存在）。缓存写入失败无任何迹象。
3. **`ConvertMsnToWeatherData` 写入空日期字符串** —— `WeatherService.cs:497` `string dateStr = string.Empty;` → `:508` `daily.Time.Add(dateStr)`；`:525-548` 的日出/日落同样默认空串。R20 §3 条目，仍存在。
4. **`WeatherCacheStore.Current` 静态单例没有 `TrimPathGates`** —— `WeatherCacheStore.cs:84`，而 `TodoWidgetStore.cs:67`/`QuickCaptureStore.cs` 都有。`s_pathGates`（`:79-80`）无上限增长（生产只有一条路径，影响有限）。
5. **`SettingsService.NotifyAppearancePreviewNow` 缺少 `ObjectDisposedException` 守卫** —— `:1592` `_appearancePreviewCts?.Cancel();` 裸调用，而 `RequestAppearancePreview` 在 `:1560-1565` 对同一字段的 `Cancel/Dispose` 做了 try/catch。两线程交错时 `:1592` 会抛。
6. **`TrayToggleRequestQueue` 无超时/取消/关闭路径** —— `:60-105`、`:123-187`。一旦 `_toggleAsync`（即 `WidgetManager.ExecuteQueuedTrayToggleAsync`）永久挂起，`_workerRunning` 永远为 `true`，此后每次 `EnqueueAsync` 返回的 Task **永不完成**。建议给 `_toggleAsync` 套 `WaitAsync(timeout)` 或提供 `StopAsync`。
7. **跨线程读写的裸 `bool` 标志** —— `TodoSettingsCoordinator._updatingPreferences`（`:17`，`SavePreference:495-507` 写、`OnSettingsChanged:509-535` 读）、`QuickCaptureSettingsCoordinator._widgetOperationActive`（`:32`，`ApplyWidgetAsync:679/:684` 写、`CommitEnabledState:622-630` 读）。同一线程上的重入语义是对的，跨线程时可能读到陈旧值。
8. **`QuickCaptureSettingsCoordinator._requestGeneration` 的 `++` 非原子** —— `:543`、`:745`。两个并发 setter 可能拿到同一个 generation，使 `:678` 的陈旧请求判定失效。
9. **`SettingsService.SaveAsync` 在保存失败时仍广播 `SettingsChanged`** —— `:1146-1158`（`saved` 为 false 也走 `:1154-1157`）；对照 `SaveCheckedAsync` `:1173` 的 `if (saved && notifySubscribers)`。即 R20-S7-06（已裁 P3），复核**仍存在**，不重复立案。
10. **`_hasPendingSave` 在保存失败后永不清零** —— `:1150-1153`、`:1169-1172`、`:1499-1513`、`:1539-1554`，加上 schema-newer 守卫的早退（`:1202-1225`）。即 R20-S7-11，复核**仍存在**，不重复立案。
11. **`LocalizationService.SetLanguage` 在 `_lock` 外改共享设置图** —— `:124` `_settingsService.Settings.Language = normalizedLanguage;`。R19-S2-02 同根，复核**仍存在**。
12. **`DesktopOrganizationTransaction` 的 `ToDictionary` 重复键会整体失败** —— `:105-109` `plan.Targets.SelectMany(t => t.Items).ToDictionary(item => item.SourcePath, StringComparer.OrdinalIgnoreCase)`。同一源路径出现两次（大小写不同）会抛 `ArgumentException`，且发生在任何移动之前，用户看到的是"整理失败"而非"部分成功"。
13. **`DesktopOrganizationTransaction.ValidateAvailableSpace` 的 `new DriveInfo(...)` 会抛** —— `:428`。未就绪的光驱盘符、已断开的网络驱动器会抛 `DriveNotFoundException`/`IOException`（`:456-459` 只跳过了 UNC 目标，没跳过"有盘符但不可用"）。
14. **66 处无取消令牌的 `WaitAsync()`** —— 分布在 17 个 Services 文件（`QuickCaptureService.cs` 占 28 处）。单点均无死锁证据，但构成"关窗必须等后台操作"的系统性延迟来源。
15. **`GetLanguageDisplayName` 的混排** —— `LocalizationService.cs:95-114`：一部分走 `T("Language.English")`（`:101-102`），一部分硬编码母语名（`:99-100` 的 `"简体中文"`、`:105-111` 的 `"Español"`/`"Français"`/`"العربية"`）。语言选择器会出现"部分被翻译、部分不被翻译"的不一致。

---

## §4 架构与契约隐患

### §4.1 五个结构性隐患

**(a) 事件广播隔离是"局部正确"而非"全局约定"**
`ThemeService`（DEF-019）、`LocalizationService`、`SettingsService`、`PomodoroSettingsStore`、`ScreenshotSettingsStore`、`TodoReminderService` 六处写了逐订阅者 try/catch 并带注释解释原因；另外 **91 处**裸 `?.Invoke(`。这意味着"某个订阅者抛异常"在不同事件上的后果完全不同：有的被隔离，有的截断后续订阅者。R21-S7-05 是这条裂缝上最容易命中的一个点。**建议**：新增 `EventBroadcast.RaiseSafely` 并作为棘轮（可用测试断言"Services 内不得出现裸 `?.Invoke(`"）。

**(b) `SettingsService.Settings` 是全局单锁，却被 1,200+ 个读取点共享**
`Settings` 的 getter 取 `_lock`（`:502-505`），而 `_lock` 在保存路径上被持有跨越归一化 + 序列化。读取点的数量级（本地化字符串查找）使其成为"保存期间的全局 UI 停顿"。R20-S7-01 已被裁决为"持锁时长无界"，本条是**同一根因的读取侧**，建议 R22 单独立项：把 `AppSettings` 的不可变快照（或 `Volatile.Read` 的引用发布）作为读取路径。

**(c) 三套 per-kind 存储在链节点里吞异常，导致"排空 ≠ 已落盘"**
`MusicSettingsStore`、`PomodoroSettingsStore`、`ScreenshotSettingsStore` 的 `WaitForPendingPersist`/`WaitForAllPendingPersists` 在写入失败时**正常返回**。任何把它当"落盘屏障"的调用者（`Migration_9_To_10` 是最典型的一个）都会得到错误的持久性保证。R21-S7-02 是直接受害者。

**(d) "切换 Widget"有三个入口，只有一个走串行状态机**
`WidgetManager.ToggleWidgetsFromTrayAsync`（`WidgetManager.cs:511-514`，经 `TrayToggleRequestQueue`，带奇偶折叠 + 350 ms 抑制）、`WidgetManager.SetAllWidgetsVisibleAsync`（`:1587-1592`，只过操作闸门）、`JumpListService.cs:131-132`（同前者）。文档 `WidgetManager.cs:507-510` 明确要求统一入口，但实际有三个。R21-S7-10 是其中一条。

**(e) 版本戳缺少统一的"只读降级"约定**
`WidgetLayoutStore` 与 `SettingsService` 有 `CanWrite`/schema-newer 守卫；`QuickCaptureStore`（R21-S7-08）与 `WeatherCacheStore`（R21-S7-09）没有，读到高版本就降级覆盖。**建议**：把"读到更高版本 ⇒ 该存储只读 + 记一条日志"抽成 `ResilientJsonStore` 层的通用能力，而不是每个存储自己实现。

### §4.2 已排除候选（反向求证结果）

> 以下均为本轮**认真怀疑过、随后被代码推翻**的候选，记录以免后续重复立案。

| # | 初始假设 | 结论 | 推翻依据 |
|---|---|---|---|
| 1 | capsule 排列的 legacy 迁移分支（`SettingsService.cs:2181-2198`）会在**每次保存**都清空 `WidgetCapsuleBarOrder`，导致用户自定义顺序反复丢失（初始判为 P1） | **推翻** | `CapsuleOptionKinds.NormalizeArrangementMode`（`Contracts/CapsuleOptionKinds.cs:154-161`）把 `"Horizontal"`/`"Vertical"` 映射为 `"Bar"`，且 `:2177` 会把归一化结果写回 `WidgetCapsuleArrangementMode`；因此第二次归一化起 `legacyCapsuleArrangement` 已是 `"Bar"`，守卫不再命中。**这是一次性迁移，写法正确**。 |
| 2 | `settings.json` 里会同时存在嵌套的 `widgetLayout` 对象，`stripLayoutKeys` 删不干净 | **推翻** | `Models/AppSettings.cs:65` 的 `WidgetLayout` 带 `[JsonIgnore]`，从不参与序列化；15 个扁平 facade 键（`:170`、`:633`、`:636`、`:643`、`:650`、`:657`、`:660`、`:663`、`:666`、`:669`、`:672`、`:675`、`:678`、`:681`、`:687`）与 `WidgetLayoutStore.SettingsWireKeys`（`:128-134`）完全一致。仅 `SettingsService.cs:1249` 注释里的"11 个键"是过期数字。 |
| 3 | R20-S7-18：`Migration_7_To_8` 的 `ModeBestVisual` 早退（`:750-760`）会跳过三个延迟字段的归一化 | **推翻** | `PerformanceSettingsPolicy.ApplyPreset`（`:265-312`）在非 Custom 分支用 `ResolvePreset` 覆盖全部三个延迟（`:299-304`），在 Custom 分支逐个归一化（`:275-283`）。两条路径都保证字段合法。 |
| 4 | `WeatherService._cacheLoadTask` 是单次赋值，一旦 faulted 会永久砖掉天气 Widget | **推翻** | `LoadCacheStateAsync` 只调 `WeatherCacheStore.LoadAsync`，而 `LoadCoreAsync`（`WeatherCacheStore.cs:172-188`）捕获一切异常返回默认状态，任务不可能 fault。 |
| 5 | 两个天气 Widget 共享一个 `WeatherService`，会互相污染 `_cachedLocationKey`/`_cachedData` | **推翻** | `WeatherService` 按消费者构造：`CitySearchService.cs:98`、`WeatherWidgetContentProvider.cs:20-28`（每个天气内容各一份）、`AotWeatherSurfaceFixture.cs:33`。无跨 Widget 共享实例。 |
| 6 | `ResilientJsonStore.PruneQuarantinedCopies(quarantinedPath, …)` 的形参名与实参不符，可能删错文件 | **推翻** | `:533` 传的是原始 `storePath`，但 `:549-574` 拼的 `prefix` 与 `:528` 生成的 `.corrupt-` 文件名匹配；行为正确，仅命名误导。 |
| 7 | `DesktopAutoOrganizationStateMachine.GetNextRetryAt`（`:273-284`）在没有 Deferred 项时对空序列 `Min()` 会抛 | **推翻** | 序列类型是 `DateTimeOffset?`，`Enumerable.Min` 对空源返回 `null` 而非抛异常。 |
| 8 | `TrayToggleRequestQueue.EnqueueAsync` 与 `ProcessAsync` 的 `_workerRunning` 握手存在丢唤醒 | **推翻** | 逐交错验证：入队与"启动 worker"在同一 `lock` 内完成，worker 在"队列空 → `_workerRunning = false` → return"也在同一 `lock` 内完成，无窗口。 |
| 9 | `DesktopAutoOrganizationStateMachine` 的世代号会在 `SuspendRecoverableItems` 与 `TakeDueDeferred` 之间丢失条目 | **推翻** | 所有状态迁移都在 `_gate` 下，且 `TryTransition` 同时校验世代号与期望状态；`Processing` 被有意保留（`:216-217` 注释说明移动可能仍在飞行）。 |
| 10 | `MusicSettingsStore.WaitForPendingPersist` 持锁阻塞造成锁序问题（R20 §4.2 第 13 条） | **推翻（复核确认）** | `:133-142` 在 `_lock` 内只复制 `_writeChain` 引用，`GetAwaiter().GetResult()` 在锁外执行。 |

### §4.3 值得肯定的设计（避免下轮误伤）

- `DesktopOrganizationTransaction` 的提交线性化：设置先落盘、回执最后落盘、失败保留 recovery journal、`committed` 闩锁（`:272-294`）。这是本段工程质量最高的部分。
- `TodoWidgetStore`/`QuickCaptureStore` 的 `s_pathGates` + `TrimPathGates`（`:97-118`，只回收 `CurrentCount == 1` 且不在受保护根下的条目）。
- `ResilientJsonStore` 的"瞬时读失败 vs 真损坏"区分（`:84-94`）、`PreserveUnreadablePrimary`（`:228-248`）、`SaveInPlaceWithVerifiedBackupAsync` 的写后校验（`:481-511`）。
- `QuickCaptureService` 的 `_dataTrusted`/`_loadTrustedSource` 双标志（`:44-60` 注释）：明确区分"读到默认值"与"读到空"，避免把不可读文档当成空文档做破坏性清理。
- `DesktopAutoOrganizationStateMachine` 的世代号 + 期望状态双重校验。
- `JumpListService` 在 NativeAOT 下用裸 vtable 委托替代 `ComImport` RCW（`:211-233` 注释），槽位 5/6/7 正确。

---

## §5 统计

| 维度 | 数值 |
|---|---|
| 立案总数 | **12** |
| P0 | **0** |
| P1 | **0** |
| P2 | **6**（R21-S7-01…06） |
| P3 | **6**（R21-S7-07…12） |
| 观察项 | 15 |
| 已排除候选 | 10 |
| 历史条目复核 | 8（§6.2） |
| 深读行数 | ≈ **10,060**（S7 范围 106,402 行的 **9.5%**） |
| 深读文件数 | 25（其中 20 个整文件） |
| 模式扫描覆盖 | 404/404 文件（`lock(`、`Task.Run`、`async void`、`?.Invoke(`、`WaitAsync()`、`static` 可变状态） |

**按文件分布**

| 文件 | 立案 |
|---|---|
| `SettingsMigrationService.cs` | 2（01、02） |
| `SettingsService.cs` | 1（03） |
| `ResilientJsonStore.cs` | 1（04） |
| `QuickCaptureSettingsCoordinator.cs` | 2（05、11） |
| `JumpListService.cs` | 3（06、10、12） |
| `TodoWidgetStore.cs` | 1（07） |
| `QuickCaptureStore.cs` | 1（08） |
| `WeatherCacheStore.cs` | 1（09） |

**按主题分布**：持久性/掉电 3（02、03、04）· 迁移链健壮性 1（01）· 版本兼容/降级 2（08、09）· 事件契约 1（05）· 入口不统一 2（06、10）· 路径与生命周期 2（07、11）· 破坏性写入 1（12）。

---

## §6 复核命令

### §6.1 逐条复核命令

```powershell
# R21-S7-01  Migration_11_To_12 缺 Widgets 守卫
Select-String -Path "E:\DeskBox\src\DeskBox\Services\SettingsMigrationService.cs" -Pattern 'settings\.Widgets \?\?= \[\]|foreach \(WidgetConfig widget in settings\.Widgets\)'
#   期望：只有 :397/:459/:502/:523 四处 foreach，且全文无 "settings.Widgets ??= []"

# R21-S7-02  Migration_9_To_10 的 durable checkpoint
Select-String -Path "E:\DeskBox\src\DeskBox\Services\SettingsMigrationService.cs" -Pattern 'WaitForPendingPersist\(\)'
Select-String -Path "E:\DeskBox\src\DeskBox\Services\MusicSettingsStore.cs" -Pattern 'catch \(Exception' -Context 2,2
#   期望：:828 调用；MusicSettingsStore 链节点 catch 后不再抛出

# R21-S7-03  缺少 flushToDisk
Select-String -Path "E:\DeskBox\src\DeskBox\Services\SettingsService.cs" -Pattern 'stream\.Flush\(' 
Select-String -Path "E:\DeskBox\src\DeskBox\Services\WidgetLayoutStore.cs" -Pattern 'Flush\(flushToDisk'
#   期望：SettingsService 两处为无参 Flush()；WidgetLayoutStore:270 为 Flush(flushToDisk: true)

# R21-S7-04  s_unreadablePrimaries 粘滞
Select-String -Path "E:\DeskBox\src\DeskBox\Services\ResilientJsonStore.cs" -Pattern 's_unreadablePrimaries'
#   期望：仅 :92 置位、:230 一处 TryRemove

# R21-S7-05  裸广播
Select-String -Path "E:\DeskBox\src\DeskBox\Services\QuickCaptureSettingsCoordinator.cs" -Pattern 'Changed\?\.Invoke\(\)'
Select-String -Path "E:\DeskBox\src\DeskBox\Services\*.cs" -Pattern '\?\s*\.\s*Invoke\(' | Measure-Object
#   期望：9 处；全 Services 91 处

# R21-S7-06  AUMID 只写 per-user 快捷方式
Select-String -Path "E:\DeskBox\src\DeskBox\Services\JumpListService.cs" -Pattern 'SpecialFolder\.Programs'
Select-String -Path "E:\DeskBox\installer\DeskBox.Installation.iss" -Pattern 'userprograms|commonprograms'
#   期望：:244 只取 Programs；iss :185/:186 两处候选

# R21-S7-07  SanitizeWidgetId
Select-String -Path "E:\DeskBox\src\DeskBox\Services\TodoWidgetStore.cs" -Pattern 'SanitizeWidgetId' -Context 0,10

# R21-S7-08  QuickCaptureStore 版本降级
Select-String -Path "E:\DeskBox\src\DeskBox\Services\QuickCaptureStore.cs" -Pattern 'data\.Version = CurrentVersion'

# R21-S7-09  WeatherCacheStore 版本降级
Select-String -Path "E:\DeskBox\src\DeskBox\Services\WeatherCacheStore.cs" -Pattern 'CurrentSchemaVersion'

# R21-S7-10  JumpList 绕过串行状态机
Select-String -Path "E:\DeskBox\src\DeskBox\Services\JumpListService.cs" -Pattern 'SetAllWidgetsVisibleAsync|HasVisibleWidgets'
Select-String -Path "E:\DeskBox\src\DeskBox\Services\WidgetManager.cs" -Pattern 'ToggleWidgetsFromTrayAsync|SetAllWidgetsVisibleAsync|_trayVisibilityOperationGate'

# R21-S7-11  Stop 后 Dispose 信号量
Select-String -Path "E:\DeskBox\src\DeskBox\Services\QuickCaptureSettingsCoordinator.cs" -Pattern '_widgetGate\.(WaitAsync|Release|Dispose)'

# R21-S7-12  Clear 后仍 Save
Select-String -Path "E:\DeskBox\src\DeskBox\Services\JumpListService.cs" -Pattern 'Items\.Clear|SaveAsync|LogVerbose'
```

### §6.2 历史条目复核

| 历史条目 | 本轮结论 | 依据 |
|---|---|---|
| **R20-S7-01**（锁序，已裁决为"持锁时长无界"） | **仍存在**；本轮新增同根位点：`SettingsService.cs:905-906` 在 `lock (_lock)` 内跑整条迁移流水线，其中 `Migration_9_To_10` 阻塞在 `WaitForPendingPersist()`（文件 I/O + 无界等待） | 不重复立案 |
| **R20-S7-05**（降 P3） | **仍存在**：`TodoWidgetStore.LoadUnsafeAsync:195-204` 仍用 `ResilientJsonStore.LoadAsync` 丢弃 `Source` | 不重复立案 |
| **R20-S7-06**（降 P3） | **仍存在**：`SaveAsync:1146-1158` 保存失败仍广播 | 见 §3-9 |
| **R20-S7-07**（音乐设置双实例缓存） | **仍存在**：`MusicSettingsStore.LoadFromDisk:227-259` 仍是同步直读，绕过 `ResilientJsonStore` | 不重复立案 |
| **R19-S2-02** | **仍存在**：`LocalizationService.cs:124`、`DesktopOrganizationTransaction.cs:328-330`、`SettingsService.cs:1000-1004` 均直接改共享图 | 见 §3-11 |
| **R19-S2-09 / R19-S2-10** | **未复现**：本轮在 `QuickCaptureService`（1-150 行）、`DesktopOrganizationTransaction`（全文）、`QuickCaptureSettingsCoordinator`（全文）中均未找到对应位点 | — |
| **R19-S10-02** | **仍存在**：`SettingsMigrationService.cs:600` `settings.WidgetTopologyLayouts.Count` 无 null 守卫，另 `:607`、`:656` 同类 | 见 R21-S7-01 同根位点 |
| **R20-S7-18** | **推翻**：见 §4.2 第 3 条 | — |

---

## §7 自评

1. **本轮相对 R20 的实质进步**：深读量从 ≈2,900 行提升到 ≈10,060 行（3.5×），并且**首次**完整读完了 `SettingsMigrationService`（854）、`DesktopOrganizationTransaction`（849）、`QuickCaptureSettingsCoordinator`（780）、`TodoWidgetStore`（704）、`WeatherService`（631）、`ResilientJsonStore`（604）、`LocalizationService`（580）、`TodoSettingsCoordinator`（553）、`JumpListService`（332）、`DesktopAutoOrganizationStateMachine`（359）、`TrayToggleRequestQueue`（188）—— 这些正是 R20 §7 点名的空白。R20 的 21 条里有 6 条本轮判定为"仍然存在但无需重复立案"，3 条被推翻。

2. **最强的一次自我推翻**：开工时最有信心的假设是「capsule 排列的 legacy 迁移分支会在每次保存时清空 `WidgetCapsuleBarOrder`，属于 P1 级用户数据反复丢失」。为了确认，专门读了 `Contracts/CapsuleOptionKinds.cs:154-161`，发现 `NormalizeArrangementMode` 把 `"Horizontal"`/`"Vertical"` 映射到 `"Bar"`，而 `SettingsService.cs:2177` 会把结果写回 —— 迁移只发生一次，写法正确。该假设**完全推翻**（§4.2 第 1 条）。这次经验说明：本段很多"看起来会反复破坏数据"的代码其实是深思熟虑的，判定前必须读完整条归一化链。

3. **范围与派单不符之处**（供 Lead 校正派单表）：
   - `TrayService.cs` **在 `src/DeskBox/Services/` 不存在**。Tray 家族实际是 `TrayToggleRequestQueue.cs`、`TrayToggleDecisionPolicy.cs`、`QuickRevealTrayRaisePolicy.cs`、`TrayAnimationInterruptionCoordinator.cs`、`WidgetTrayAnimationController.cs`(1,412)、`WidgetTrayAnimationFrameTracker.cs`、`WidgetTrayAnimationPreparation.cs`、`WidgetTrayBatchAnimationDriver.cs`、`WidgetManager.TrayAnimation.cs`。本轮只精读了 `TrayToggleRequestQueue.cs`。
   - `ShellContextMenuProxy` 位于 `src/DeskBox/Helpers/ShellContextMenuProxy.cs:21`，属 Helpers 段（R19-S7 已覆盖），不在 Services。
   - `SettingsMigrationPipeline.cs` **不作为独立文件存在**（类型定义在 `SettingsMigrationService.cs` 内），派单表若列了该文件需修正。

4. **置信度分布**：高 8 / 中高 4 / 中 0。**没有一条 P0/P1** —— 这与"业务层正常路径质量较高"的整体判断一致：本段的缺陷集中在掉电持久性、迁移链健壮性、版本兼容与"约定只在一处生效"，这些都需要特定条件才显形，因此不宜拔高定级。

5. **遗留风险（下轮必查）**：
   - `QuickCaptureService.cs`（2,377 行）只读了头 150 行。它的 28 处 `_gate.WaitAsync()` 无取消令牌，`Changed`（`:86`）是裸广播，`_dataTrusted`/`_loadTrustedSource` 的双标志逻辑（`:44-60`）值得逐行验证 —— 这是本段最大的单点风险。
   - `OrganizerService.cs`（746）与 `DesktopOrganization*` 其余成员未精读；`DesktopOrganizationTransaction` 虽读全，但它依赖的 `DesktopOrganizationRecoveryStore`/`DesktopOrganizationTransfer` 只做了调用点确认。
   - `DirectStartupTaskBackend.cs:794-795` 的 `outputTask.Result`/`errorTask.Result`（R20 §7 点名的空白）本轮仍未覆盖。
   - `StoreStartupService.cs`（343）、`SearchEngineService.cs`（797）、`EverythingSearchService.cs`（682）沿用 R20 结论，未复读。

6. **方法学自评**：全部立案的 `file:line` 均经 `Select-String` 逐一核对（见 §6.1 可直接重跑）；10 条已排除候选全部给出了推翻依据的具体行号；未运行任何构建/测试/脚本，未修改任何源码。唯一写入的文件是本报告。
