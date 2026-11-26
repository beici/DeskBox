# Round 20 · S7 — Services 业务层专项审查报告

- 审查对象：`src/DeskBox/Services/**` 业务层（排除 S1 的更新/备份/数据安全与 S2 的 WidgetManager 家族），范围内 **365 个 `.cs`，86,138 行**
- 审查方式：纯静态（只读文件 + `Select-String` 模式扫描）；**未运行应用、未 build/test、未执行任何被测代码、未修改任何源码/配置/脚本/测试**，仅写入本报告
- 审查时间：2026-10-27
- 立案口径：编号 `R20-S7-nn`，每条可被 `Select-String` 逐条复核（复核命令见 §6）
- 去重口径：对照 `docs/quality/defect-ledger.md` round-19/18/17 段。已修仍存在 → 标「疑似回归」；未修且本轮认同 → 标「复核确认（延续 R19-Sx-nn）」

---

## 0 摘要

**结论：本层未发现 P0 / P1。** 立案 **21 条：P2 × 8、P3 × 13**。

任务点名的三个重点问题，结论如下：

1. **`SettingsService` 的「反向锁序」（R19 §7 明确留给我段的空白）—— 结论修正：不存在锁序倒置，存在的是「持锁时长无界」。** 全仓只有两条获取 `SettingsService.FileWriteLock` 的路径（`SettingsService.cs:1192`、`DeskBoxDataBackupService.cs:3086`），两者拿到锁之后才进 `lock (_lock)`（`SettingsService.cs:1362-1426`、`:1434-1451`）；**没有任何路径在持有 `_lock` 时再去取 `FileWriteLock`**，因此经典的 ABBA 死锁不成立（推翻依据见 §4.2-1）。真正的缺陷是另一半：`LoadAsync` 在 **`lock (_lock)` 内部**跑完整条迁移链（`SettingsService.cs:906`），而迁移链中的 `Migration_9_To_10` 会**同步阻塞**等待另一个子系统（音乐设置）的文件写入链落盘（`SettingsMigrationService.cs:828` → `MusicSettingsStore.cs:141` `chain.GetAwaiter().GetResult()`）；`Settings` 取值器本身要 `lock (_lock)`（`SettingsService.cs:502-505`），于是「UI 线程读一次设置」= 「等一次磁盘写入完成」。见 **R20-S7-01**（P2）。
2. **迁移链 —— 幂等性基本成立，但「半初始化状态」是一族真实缺陷，且失败后永久卡死。** 迁移步骤直接解引用只有**更早**步骤才会初始化的集合：`Migration_11_To_12` 补了 `WidgetGroups`/`WidgetTopologyLayouts` 的 `??=`（`:392-393`）却漏了 `Widgets`，随后 `:397` 直接 `foreach`；`Migration_13_To_14` 在 `:709-710` 直接解引用 `settings.FileWidget`。加上 R19-S10-02 的 `WidgetTopologyLayouts`（`:600`），三者构成同一族：JSON 里对应字段为 `null` 且 `schemaVersion` 恰好落在该步 → NRE → `break` → **版本永久停在原处，每次启动重试重失败**。见 **R20-S7-02**（P2，新位点）与 **R20-S7-03**（P2，复核确认 R19-S10-02）。
3. **外部输入健壮性 —— 解析层普遍靠调用方 catch 兜底，最严重的是「陈旧即新鲜」。** `WeatherService` 从磁盘水合缓存时**无条件**把 `_cachedData.IsStale` 置 `false`（`:296`），而 `WeatherCachedForecast.IsValid` 完全没有年龄上界（`WeatherCacheStore.cs:66-73`）→ 一份 30 天前的预报会被当作当前天气展示。见 **R20-S7-08**（P2）。

另外三条最值得上层关注的结构性问题：

- **存储层「读失败 == 空存储」在 Todo 与天气两处仍然成立**：`ResilientJsonStore.LoadAsync` 把 `ResilientJsonLoadSource` 判定丢弃（`:62`），`TodoWidgetStore.LoadUnsafeAsync`（`:195-204`）与 `WeatherCacheStore.LoadCoreAsync`（`:172-188`）都用这个丢判定的重载，于是「读失败」与「新装为空」不可区分，紧接着的整文档覆写把用户数据换成了几乎空的一份。`QuickCaptureStore` 已经实现了正确范式（`LastLoadSource`，`:142`）——**同一代码库里既有正例也有反例**，这是本轮最值得推广的一条修法。见 **R20-S7-05**（P2）。
- **静默失败面**：迁移失败只有一行 `App.Log`（`SettingsMigrationService.cs:119-129`），且 `LastLoadRecoveryState` 只反映**加载**结果不反映**迁移**结果（`SettingsService.cs:843-…`），诊断包看不出一条卡住的迁移；`_hasPendingSave` 在写失败/被拒后**没有任何回零路径**（`SettingsService.cs:1150-1153`、`:1499-1513`、`:1539-1554`），`HasPendingSave` 会永久为 `true`。
- **本地化一致性**：`MusicSessionService.GetSourceDisplayName` 把「QQ音乐」「网易云音乐」硬编码为中文字面量（`:624-678`），其余品牌一律英文；这违反 AGENTS.md「13 个 locale 必须键位一致」的精神（该串根本不进资源文件）。

**已排除候选 16 项**（含 5 项任务点名的高危假设），推翻依据逐条写在 §4.2，避免下一轮重复投入。

---

## 1 覆盖率声明

### 1.1 逐行深读（100% 覆盖）

| 文件 | 行数 | 覆盖 |
|---|---|---|
| `src/DeskBox/Services/SettingsMigrationService.cs` | 854 | 全文（`:1-142` 管道、`:180-829` 全部 16 个迁移步骤、`:816-829` 同步阻塞点） |
| `src/DeskBox/Services/MusicSessionService.cs` | 763 | 全文（初始化闸门 `:91-123`、SMTC 读取 `:148-350`、播放模式 `:352-404`、会话 id/显示名 `:595-704`） |
| `src/DeskBox/Services/SearchEngineService.cs` | 797 | 全文（`:46-74` 变更通知、`:86-215` 并行 provider、`:424-511` 单飞刷新、`:513-610` 快照构建、`:782-796` Dispose） |
| `src/DeskBox/Services/EverythingSearchService.cs` | 682 | 全文（`:72-180` 探测、`:182-318` 查询+超时、`:473-570` 原生查询、`:637-676` Dispose） |
| `src/DeskBox/Services/WeatherService.cs` | 631 | 全文（`:103-232` 取数与缓存、`:288-310` 磁盘水合、`:434-607` MSN 转换） |
| `src/DeskBox/Services/LocalizationService.cs` | 580 | 全文（`:164-210` T/DefaultText、`:289-322` 默认语言、`:342-525` 13 张资源表） |
| `src/DeskBox/Services/QuickCaptureStore.cs` | 425 | 全文 |
| `src/DeskBox/Services/SearchSettingsCoordinator.cs` | 385 | 全文 |
| `src/DeskBox/Services/SearchHistoryService.cs` | 383 | 全文 |
| `src/DeskBox/Services/ThemeService.cs` | 311 | 全文 |
| `src/DeskBox/Services/MusicSettingsStore.cs` | 296 | 全文 |
| `src/DeskBox/Services/WeatherCacheStore.cs` | 211 | 全文 |
| `src/DeskBox/Services/StartupSessionLedger.cs` | 178 | 全文 |
| `src/DeskBox/Services/DeviceIdentity.cs` | 82 | 全文 |
| `src/DeskBox/Services/ShutdownSequence.cs` | 74 | 全文 |

小计 **15 个文件 / 6,652 行**逐行通读。

### 1.2 关键路径精读 + 全量结构映射

| 文件 | 行数 | 方式 |
|---|---|---|
| `src/DeskBox/Services/SettingsService.cs` | 3,827 | 字段区 `:433-505`、`LoadAsync` `:828-1058`、`Deserialize`/`MigrateLegacy` `:1070-1141`、`SaveAsync`/`SaveCheckedAsync`/`FlushPendingSaveAsync` `:1140-1199`、`SaveToFileOnlyAsync` `:1190-1346`、`WriteSettingsTempFileAsync` `:1362-1426`、`SaveDebounced` `:1455-1515`、`CancelPendingDebouncedSave` `:1539-1554`、各 `Update*` `:1625-1779` —— 约 950 行逐行，其余按方法签名 + 调用关系映射 |
| `src/DeskBox/Services/QuickCaptureService.cs` | 2,377 | 全部方法边界 + 每个 gated 方法的 `WaitAsync`/`Release` 配对行全量映射；`GetDataAsync`/`AddDetailedItemWithResultAsync`/`UpdateItemWithResultAsync` 调用链、`EnsureLoadedCoreAsync` `:1551-1587`、`SaveCoreAsync` `:1615-1627` 逐行 |
| `src/DeskBox/Services/TodoWidgetStore.cs` | 704 | `:30-239` 逐行（gate/path 闸门/`LoadUnsafeAsync`/`SaveUnsafeAsync`/`Normalize`），其余按方法边界映射 |
| `src/DeskBox/Services/TodoReminderService.cs` | 770 | `Timer_Tick` `:511-514` + `CheckNowAsync`/`CheckCoreAsync` `:161-264` 逐行 |
| `src/DeskBox/Services/GlobalHotkeyService.cs` | 848 | `:80-159` 逐行（`Attach`/`Detach`/`RefreshRegistration`/`RefreshRegistrationCore` 头段） |
| `src/DeskBox/Services/MusicVolumeService.cs` | 787 | 公开 API、原生/COM 分支、`IAudioSessionControl`/`IAudioSessionControl2` 声明区 `:688-767` 逐行 |
| `src/DeskBox/Services/DisplayTopologyTransitionCoordinator.cs` | 359 | `Timer_Tick` `:101-178`、`CaptureSignature` `:182-190`、`Dispose` `:219-229` 逐行 |
| `src/DeskBox/Services/ResilientJsonStore.cs` | 556 | 加载契约 `:60-173` 逐行（S2 属主，仅作契约引用） |

小计约 **2,200 行逐行 + 约 5,700 行按方法边界/调用关系映射**。

**深读合计约 8,850 行**（6,652 全读 + 2,200 定点逐行），占范围内 86,138 行的 **10.3%**。

### 1.3 模式扫描（100% 覆盖，365 个文件）

对范围内全部 365 个 `.cs` 执行了下列模式扫描，并对命中逐条人工分类：

- 同步等待 / 阻塞：`GetAwaiter().GetResult()`、`.Result`、`.Wait(`、`SemaphoreSlim.Wait(` —— 命中 22 处
- fire-and-forget：`_ = `、`async void` —— 命中 `async void` 2 处、`_ = ` 41 处
- 信号量：`new SemaphoreSlim`、`.WaitAsync(`（区分「带 token」/「带超时」/「裸等」）—— 命中裸等 **34 处**
- 外部输入：`JsonSerializer.Deserialize`、`HttpClient`、`Registry`、`File.ReadAllText`
- 静默失败：空 `catch { }`、仅 `Log` 不重抛的 `catch`
- 持久化路径：`Path.Combine(... ".json"/".id")`

**扫描的关键量化事实**：

- 范围内 **裸 `WaitAsync()`（无 token、无超时）≥45 处**（本轮扫描的文件集内计数），其中 `QuickCaptureService.cs` 独占 29 处 —— 但该文件的 gate 纪律是正确的（全部 `try/finally`，且 gated 方法只调用不带 gate 的 `*CoreAsync`），裸等只意味着「不可取消」，不构成泄漏或自锁（§4.2-2、§4.2-3）。
- **`async void` 仅 2 处**，且都是 `DispatcherQueueTimer.Tick` 处理器；两处均已核到内层 catch（§4.2-9、§4.2-10）。
- **`FileWriteLockFor` 全仓仅 2 个消费者**（`SettingsService.cs:468`、`DeskBoxDataBackupService.cs:3086`）—— 这是推翻「反向锁序」的决定性事实。
- 空 `catch { }` 集中在 `DeviceIdentity.cs:64-67`/`:75-79`、`MusicVolumeService.cs:456` —— 前者已立案（R20-S7-14），后者为 COM 尽力而为语义，列观察项。

### 1.4 未覆盖 / 未深读（诚实声明）+ 范围事实偏差

**未深读（仅模式扫描或按签名映射）**，约 342 个文件 / 约 68,000 行，其中体量较大、风险相对较高的：

`FileService.cs`(3,260)、`QuickCaptureService.cs`(2,377，已做全量结构映射但非逐行)、`MarkdownEditCommandEngine.cs`(608)、`ManagedStorageMigrationService.cs`(597)、`NativeNotificationActivationEnvelopeStore.cs`(581)、`PerformanceLogger.cs`(576)、`DirectStartupService.cs`(566)、`DirectStartupTaskBackend.cs`(749)、`HookHealthWatchdog.cs`(557)、`SearchHotkeyService.cs`(530)、`PomodoroTimerStateMachine.cs`(530)、`CitySearchService.cs`(491)、`FeedbackService.cs`(483)、`QuickCaptureSettingsCoordinator.cs`(712)、`TodoSettingsCoordinator.cs`(503)、`GlanceImageService.cs`(802)、`StoreStartupService.cs`(317)、`TodoRecurrenceService.cs`(240)、`ThumbnailDiskCache.cs`(243)。

**覆盖率诚实口径**：按行约 **10.3%**（8,850 / 86,138），按文件约 **6.3%**（23 / 365）。深读集中在「任务点名的三个重点问题 + 五类重点」覆盖的文件上，**不代表本层其余部分已被审查**。

**范围事实偏差（需上层确认，5 项）**：

| 任务点名 | 实际状态 |
|---|---|
| `ShellIntegration*` | **不存在**。全仓无 `ShellIntegration` 类名（`Select-String -Pattern 'ShellIntegration'` 零命中）。等价能力在 `src/DeskBox/Helpers/ShellContextMenuProxy.cs` 等（属 R19-S7 的 Helpers/Win32 边界，非 Services） |
| `StartupRegistry*` | **不存在**。全仓无 `StartupRegistry` 类名。等价物是 `DirectStartupService.cs`/`DirectStartupTaskBackend.cs`/`StoreStartupService.cs`/`StartupPipeline.cs`/`StartupService.cs`/`StartupSessionLedger.cs` 家族，已纳入扫描 |
| `SingleInstance*` | **不存在**。`SingleInstance` 仅作为注释/字符串出现在 `DeskBoxDataPathService.cs`、`DragDropPermissionService.cs`、`WidgetManager.FeatureWidgets.cs`、`Views/ElevationNoticeWindow.xaml.cs`；单实例互斥体不在 Services 层 |
| `docs/quality/rounds/round-19/S7-Services专项审查报告.md` | **不存在**。R19 的 S7 实为 `S7-Helpers与Win32边界专项审查报告.md`（Services 与 Helpers 合并为一段）。本轮 Services 业务层是**首次独立成段**，因此「延续 R19-S7-nn」只可能指向该 Helpers 报告，R19 中真正属于 Services 的立案分散在 S1/S2/S10 段 |
| `CloudBackupSettingsPolicy.cs`(129)、`WeatherSettingsPolicy.cs`(124)、`WeatherWidgetViewModeSettings.cs`(42) 等纯策略类 | 归入本层扫描范围（无状态、无 IO），未逐行读，不产生立案 |

---

## 2 缺陷清单

### R20-S7-01 · P2 · 置信度：高 · 去重：新立案（对应 R19 §7 遗留「`SettingsService` 的反向锁序」，**结论修正**见下）

- **位置**：`src/DeskBox/Services/SettingsService.cs:906`（`lock (_lock)` 块 `:880-958` 内构造 `SettingsMigrationPipeline` 并 `RunMigrationsOnCopy(_settings)`）；`src/DeskBox/Services/SettingsMigrationService.cs:816-829`（`Migration_9_To_10.Migrate`）；`src/DeskBox/Services/MusicSettingsStore.cs:133-142`（`WaitForPendingPersist` → `:141` `chain.GetAwaiter().GetResult()`）；`src/DeskBox/Services/SettingsService.cs:1192`（`await FileWriteLock.WaitAsync()`，无 token、无超时）。
- **机理**：`LoadAsync` 在 `lock (_lock)` 内跑迁移链 → `Migration_9_To_10` 是**同步** `void Migrate`，它 `new MusicSettingsStore(musicDataDirectory)`（`:824`）、`store.Update(...)`（`:825`）、再 `store.WaitForPendingPersist()`（`:828`）→ 后者 `chain.GetAwaiter().GetResult()` **阻塞当前线程直到音乐设置文件真正落盘**。也就是说：**持有 `SettingsService._lock` 的线程，在等另一个子系统的磁盘写入完成**。
- **放大因素**：`ResilientJsonStore` 的读路径带重试（`ReadAllTextRetryingAsync`），一次被外部占用的 `settings.json`（杀软扫描、同步盘、另一个 DeskBox 实例）会让这条链等待到重试耗尽；而 `SaveToFileOnlyAsync` 的 `FileWriteLock.WaitAsync()`（`:1192`）**没有超时也没有 token**，一旦某个写入方卡住，后续所有保存永久排队。
- **影响**：`Settings` 取值器本身 `lock (_lock)`（`:502-505`）。该锁被占用期间，**任何线程读一次设置都会被阻塞**（Monitor 是内核等待，不参与协作式调度）。启动路径上 `LoadAsync` 是 `await` 的，但 UI 线程随后密集读 `Settings`（每个控件、每个 ViewModel），因此症状是**启动期 UI 冻结**，时长为「音乐设置落盘耗时 × 重试次数」。不会崩、不会丢数据，故 P2 而非 P1。
- **根因**：把「同步阻塞等待」写进了「被同步原语保护的临界区」。`SettingsMigrationService.cs:812-815` 的文档注释称「链跑在线程池线程上，因此在此阻塞不会在调用方同步上下文上死锁」——这句话对**同步上下文**成立，但它回避了 `_lock` 是**跨线程共享**的事实：阻塞发生在持锁线程上，受害者是锁的其它争用者，不是调用方的上下文。
- **修法（两条，取舍留给上层）**：
  - 浅修：把 `Migration_9_To_10` 改成 `async`（或把音乐设置迁移移出链，作为 `LoadAsync` 里独立的一步在 `_lock` 之外 `await`），使 `_lock` 内不再出现 `GetResult()`；同时给 `FileWriteLock.WaitAsync()` 加超时（如 5 s）并在超时后走 `PersistenceFailed`。
  - 根修：把迁移链整体移出 `_lock`（在副本上跑完再一次性 `_settings = migrated`），使 `_lock` 只保护「发布」这一瞬间。代价是 `LoadAsync` 期间 `Settings` 可能返回旧/默认对象，需要给「加载中」一个显式状态（`LastLoadRecoveryState` 已有枚举，可扩展）。
- **同根位点**：`SettingsService.cs:906` 的整个 `lock` 块（`:880-958`）都受影响，不只是 `Migration_9_To_10`；`Migration_12_To_13` 的 SHA256 + 字典合并（`:594-694`）也是纯 CPU 长任务，同样在锁内。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'RunMigrationsOnCopy|lock \(_lock\)|FileWriteLock\.WaitAsync'`；`Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'WaitForPendingPersist'`；`Select-String -Path src\DeskBox\Services\MusicSettingsStore.cs -Pattern 'GetAwaiter\(\)\.GetResult'`。

---

### R20-S7-02 · P2 · 置信度：高 · 去重：新立案（与 R19-S10-02 同族、不同位点）

- **位置**：`src/DeskBox/Services/SettingsMigrationService.cs:386-519`（`Migration_11_To_12`）—— `:392-393` 只补了 `WidgetGroups` 与 `WidgetTopologyLayouts` 的 `??=`，**漏了 `Widgets`**，随后 `:397` `foreach (WidgetConfig widget in settings.Widgets)`；`src/DeskBox/Services/SettingsMigrationService.cs:703-717`（`Migration_13_To_14`）—— `:709` `FileWidgetSettingsSlice fileWidget = settings.FileWidget;`、`:710` `if (!fileWidget.FileStacksEnabled)`。
- **触发**：`settings.json` 中 `widgets`（或 `fileWidget`）为显式 `null`，且 `schemaVersion` 恰好是 11（或 13）。来源有三类：① 用户手改/第三方工具改写；② 旧版本写入时字段缺失后被 `System.Text.Json` 保留为 `null`（若模型属性可空）；③ 其它写入方（如 `DeskBoxDataBackupService` 的恢复流程）产出的部分文档。
- **影响**：`RunMigrationsOnCopy` 的 per-step `try/catch`（`:119-129`）捕获 NRE → 记一行日志 → `break`。`working.SchemaVersion` 保持为 `version`（`:140`），于是**版本永久停在该步**：每次启动都重试、每次都失败，**后续所有迁移（含 v13/v14/v15 的默认值与修复）永不生效**，且用户界面没有任何提示（详见 R20-S7-04）。
- **为何 P2 而非 P1**：需要「字段为 null 且版本恰好落点」两个条件同时成立，正常升级路径不会产生（`Migration_0_To_1` 已对 `Widgets` 做 `??=`，`:180-216`）。可恢复（补上字段即可），但用户无从得知。
- **根因**：迁移步骤假设「进入本步时，前序步骤已经把所有集合初始化完毕」。这个假设在**顺序执行**下成立，但迁移链允许从任意版本进入（`schemaVersion` 由磁盘决定），而各步的 `??=` 是**分散**的、不是统一前置的。
- **修法**：在 `RunMigrationsOnCopy` 循环**之前**做一次统一的「集合兜底」（把 `Widgets`/`WidgetGroups`/`WidgetTopologyLayouts`/`DeletedWidgetIds`/`RecentOrganizationHistory`/`FeatureWidgetEnabledStates`/`FileWidget` 全部 `??=`），使任何一步都不依赖「前序步骤已经跑过」；或在 `TryDeserializeSettings` 之后立即做同样的兜底（`deserialize` 是唯一的入口，一次兜底覆盖全部路径）。
- **同根位点**：`Migration_12_To_13`（`:600`，见 R20-S7-03）、`Migration_11_To_12` 的 `settings.Widgets`（`:397`）、`Migration_13_To_14` 的 `settings.FileWidget`（`:709`）。三处是同一根因的三个观测点，**建议一并修**。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern '\?\?=|foreach \(WidgetConfig|settings\.FileWidget'`。

---

### R20-S7-03 · P2 · 置信度：高 · 去重：**复核确认（延续 R19-S10-02）**

- **位置**：`src/DeskBox/Services/SettingsMigrationService.cs:600` —— `Migration_12_To_13` 内 `if (settings.WidgetTopologyLayouts.Count == 0)`，该步内**没有** `WidgetTopologyLayouts ??= []`（`??=` 只存在于 `Migration_11_To_12` 的 `:393` 与 `Migration_5_To_6`）。
- **复核结论**：**R19-S10-02 描述的现象仍然存在，未被修复。** 行号未漂移（仍为 `:600`）。
- **触发/影响/根因**：与 R20-S7-02 完全同族。特别之处是它的后果比另两处更重：`Migration_12_To_13` 负责 **v4 拓扑键重算 + 冲突 profile 合并 + 空 Monitors profile 丢弃**（`:653-678`），一旦卡住，多屏用户的挂件落点数据会永远停留在 v12 的旧键上。
- **为何本轮仍立 P2**：与 R19 定级一致（可恢复、条件性、无用户可见提示）。
- **修法**：见 R20-S7-02 的统一兜底。若只做最小改动，在本步开头加 `settings.WidgetTopologyLayouts ??= [];`。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'WidgetTopologyLayouts' -Context 1,1`。

---

### R20-S7-04 · P2 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/SettingsMigrationService.cs:88-96`（`if (migration.FromVersion != version) continue;` 与 `if (migration.FromVersion >= CurrentSchemaVersion) break;` —— **两处都没有日志**）、`:119-129`（异常分支只 `App.Log` 一行）；`src/DeskBox/Services/SettingsService.cs:843-…`（`LastLoadRecoveryState` 只由 `loadResult.Source` 决定，**与迁移结果无关**）。
- **现象**：迁移失败或步骤缺失时，链条静默终止；`LoadAsync` 继续走完（`:1006-1009` 若 `changed` 则回写），把**未完成迁移的文档**按旧 `schemaVersion` 存回磁盘。
- **「假成功」的具体形态**：设置界面上的开关绑定的是**内存图**，用户改动会被 `SaveDebounced` 正常写入磁盘（版本号不变），重启后再次跑同一条失败迁移。于是用户看到的是「改了就生效、重启也在」，但实际上：
  - 该版本之后引入的所有默认值与修复**永不应用**；
  - 新版本新增的字段在旧文档里缺失，读出来是 C# 默认值，UI 可能显示成「关」，而设计默认是「开」；
  - 诊断包与日志里**没有任何「迁移卡住」的痕迹**（`LastLoadRecoveryState` 只反映加载来源），排障只能靠 `App.Log` 里一行 `"[SettingsMigration] Migration from version {n} failed"`。
- **影响**：功能性静默降级 + 不可诊断。可恢复（修好失败步骤后自然推进），故 P2。
- **根因**：迁移结果没有作为一等状态向外暴露；`RunMigrationsOnCopy` 返回 `(Settings, bool AnyApplied)`，但**没有返回「停在哪一步、为什么」**，调用方无法上报。
- **修法**：把 `(Settings, bool)` 扩为 `(Settings, bool, int ReachedVersion, string? StopReason)`，`SettingsService` 据此设置一个新的 `LastMigrationState`（或复用 `LastPersistenceFailure` 的通道）并在设置界面「关于/诊断」处显示一行；`continue`/`break` 两处补 `App.Log`。
- **同根位点**：`Migration_7_To_8` 的提前 `return`（见 R20-S7-18）也属于「静默改变迁移结果」。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'continue;|break;|AnyApplied'`。

---

### R20-S7-05 · P2 · 置信度：中 · 去重：新立案（关联 R19 C-2′ 共性问题）

- **位置**：
  - `src/DeskBox/Services/ResilientJsonStore.cs:62` —— `LoadAsync` **丢弃** `ResilientJsonLoadSource` 判定，只返回 `result.Value`；
  - `src/DeskBox/Services/TodoWidgetStore.cs:195-204`（`LoadUnsafeAsync` 用丢弃判定的重载）+ `:152-164`（`SaveAsync` 无读比较的整文档覆写）+ `:212-218`；
  - `src/DeskBox/Services/WeatherCacheStore.cs:172-188`（`LoadCoreAsync` 同样丢弃判定，且外层 `catch` 直接 `return new WeatherCacheState()`）+ `:148-170`（`UpdateAsync` 把空状态写回）；
  - 对照正例：`src/DeskBox/Services/QuickCaptureStore.cs:142`（`LastLoadSource`）+ `src/DeskBox/Services/QuickCaptureService.cs:1559-1566`（`_dataTrusted`）。
- **触发**：`todo.json`（或天气缓存）在读取瞬间被外部占用（杀软/同步盘），或 JSON 损坏到反序列化失败。`ResilientJsonStore` 此时返回 `createDefault()` + `Source = DefaultAfterFailure`（`:119-127`、`:134-140`、`:141-152`、`:159-166`）。
- **机理**：两个 store 用丢判定的重载 → 得到「空文档」且**无法区分它与新装为空** → 用户随后任何一次正常操作（加一条待办 / 刷新天气）触发整文档 `SaveAsync` → 磁盘上的 `todo.json` 被替换成「只含这一条」的文档。
- **缓解（为何是 P2 不是 P1）**：`ResilientJsonStore` 对**瞬时读失败**会登记 `s_unreadablePrimaries`（`:84-94`）并在保存时 `PreserveUnreadablePrimary(storePath)`（`:228`、`:366`）把原文件另存；对**损坏 JSON** 会 `QuarantineCorruptFile`。所以用户数据「还在」，但需要人工从旁路文件恢复，应用内没有任何入口。
- **补充同根位点**：`QuickCaptureService` 虽然正确读了判定，但 `_dataTrusted` **只关掉清理**（`:1629-1637`、`:1915`），**不关写入**（`:1615-1627`、调用点 `:183`）——即读失败后加一条剪贴板条目同样会把整份文档写成「只有这一条」。它的正例价值在「能识别」，缺陷在「识别了但只用于清理」。
- **根因**：`ResilientJsonStore` 提供了两种重载，其中「丢判定」的那种更顺手，导致调用方在**需要区分**的场景也用了它；而判定信息（`DefaultAfterFailure`）是唯一能安全阻止覆写的信号。
- **修法**：`TodoWidgetStore` / `WeatherCacheStore` 改用 `LoadWithResultAsync` 并像 `QuickCaptureStore` 一样暴露 `LastLoadSource`；在 `DefaultAfterFailure` 时**禁止**整文档覆写（或先 `PreserveUnreadablePrimary` 再写），至少要把 `SaveAsync` 的返回值/失败通道接到 UI。`QuickCaptureService.SaveCoreAsync` 同理：`_dataTrusted == false` 时应拒绝「缩减型」写入。
- **取证方式**：`Select-String -Path src\DeskBox\Services\*.cs -Pattern 'ResilientJsonStore\.LoadAsync|LoadWithResultAsync|LastLoadSource'`。

---

### R20-S7-06 · P2 · 置信度：高 · 去重：**复核确认（延续 R19-S2-10）**

- **位置**：`src/DeskBox/Services/SettingsService.cs:1146-1158`（`SaveAsync`：`:1149` 取 `saved`，`:1150-1153` 只在 `saved` 时清 pending，**`:1154-1157` 的 `NotifySettingsChangedSafely()` 与 `saved` 无关**）；对照 `:1165-1179`（`SaveCheckedAsync` 的 `:1173` 是 `if (saved && notifySubscribers)`）。
- **复核结论**：**R19-S2-10 描述的现象仍存在**。行号已漂移：R19 记录为 `:1104-1116`，当前为 `:1146-1158`（同族第二处 `SaveDebounced` 记为 `:1415-1473`，当前 `:1455-1515`）。
- **机理**：`SaveAsync` 在磁盘写入失败（`SaveToFileOnlyAsync` 返回 `false`，例如 schema-newer 守卫 `:1202-1225`、文件被占用、磁盘满）后**仍然广播 `SettingsChanged`**。订阅方据此认为「设置已持久化」，会做后续动作：关闭预览窗口、释放撤销缓冲、更新「已保存」提示、甚至（在 `WidgetManager` 侧）允许销毁挂件。
- **影响**：一次失败的保存被呈现为成功 → 用户在重启后发现设置回退，而应用当时明确表示已保存。属于典型的「假成功」。可恢复（数据未损坏，只是没写进去），故 P2。
- **根因**：两个 API 的通知语义不一致，且没有强制调用方使用「会返回结果」的那个。`SaveAsync` 的签名（返回 `Task`）本身就是丢结果的形状——R19-S2-01 修的是**调用方**（`WidgetManager.DeleteWidgetAsync` 改用 `SaveCheckedAsync`），**没修 API 形状**，所以新调用方仍会踩。
- **修法**：`SaveAsync` 改为只在 `saved` 时通知（与 `SaveCheckedAsync` 对齐），并 `[Obsolete]` 提示改用 `SaveCheckedAsync`；或让 `SaveAsync` 直接委托 `SaveCheckedAsync(notifySubscribers)` 并丢弃 bool（语义就一致了）。
- **同根位点**：`FlushPendingSaveAsync`（`:1185-1188`）直接转调 `SaveCheckedAsync`，**本身不检查 `_hasPendingSave`**——名字承诺「冲刷待写」，实际是「强制立即写一遍」。这不构成缺陷（多写一次无害），但**返回值同样容易被调用方丢弃**，关停路径上的失败会完全静默。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'public async Task SaveAsync|if \(saved && notifySubscribers\)'`。

---

### R20-S7-07 · P2 · 置信度：中 · 去重：新立案

- **位置**：`src/DeskBox/Services/MusicSettingsStore.cs:78-85`（`Load()` = `lock (_lock) { _cached ??= LoadFromDisk(); return Clone(_cached); }` —— **`_cached` 一旦填充永不失效**）；实例化点 `src/DeskBox/Services/FeatureWidgetsSettingsCoordinator.cs:41`（设置页侧）与 `src/DeskBox/ViewModels/MusicWidgetViewModel.cs:101`（`private readonly MusicSettingsStore _musicSettingsStore = new();`，读取点 `:955`）。
- **机理**：两个长期存活、互不知情的实例各自缓存同一份 `data/music/settings.json`。`Update()`（`:96-124`）只更新**自己实例**的 `_cached`。于是设置页改了「显示模式 / 封面背景 / 悬停动效」并落盘，**已加载的音乐挂件仍返回首次读到的旧快照**，直到进程重启。
- **影响**：设置项看起来能改、能保存（文件确实变了），但挂件表现不变 → 用户反复操作后认为「这个开关是坏的」。重启后突然生效，进一步加深困惑。可恢复、非损坏，故 P2。
- **为何置信度是中**：需要确认 `MusicWidgetViewModel` 没有别的刷新通道（例如订阅 `SettingsChanged` 后重建 store 或强制重读）。已确认 `Load()` 无论如何调用都返回同一份 `_cached`（`??=` 语义），因此**即使 VM 重新调用 `Load()` 也不会拿到新值**——这一点是确定的；不确定的只是「VM 是否另有独立读文件的路径」。
- **根因**：`MusicSettingsStore` 同时扮演「文件访问层」与「进程内缓存」，但没有失效机制，也没有跨实例通知。`PomodoroSettingsStore` / `ScreenshotSettingsStore` 结构相同（`:99`、`:80` 各自的 `settings.json`），**可能是同族问题**（未逐一验证）。
- **修法**：把 `_cached` 降级为「按需读、短 TTL」，或引入文件时间戳校验（`Load()` 时比较 `LastWriteTimeUtc`，变了就重读）；更彻底的做法是让 store 成为单例（`ServiceRegistry` 已注册 `QuickCaptureService` 等，`MusicSettingsStore` 却是 `new` 出来的），由单一实例 + `Changed` 事件向 VM 广播。
- **取证方式**：`Select-String -Path src\DeskBox\Services\MusicSettingsStore.cs -Pattern '_cached \?\?='`；`Select-String -Path src\DeskBox\**\*.cs -Pattern 'new MusicSettingsStore'`。

---

### R20-S7-08 · P2 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/WeatherService.cs:296`（`LoadAndHydrateCacheAsync` 中 `_cachedData.IsStale = false;` **无条件执行**，只要 `forecast.IsValid == true`）；`:288-310` 全段；`src/DeskBox/Services/WeatherCacheStore.cs:66-73`（`WeatherCachedForecast.IsValid` 只校验坐标/`FetchedAtUtc != default`/`Data?.Current is not null`，**没有年龄上界**）；`src/DeskBox/Services/WeatherService.cs:194-197`（成功取数后写 `_cachedData`/`_cacheTimestamp`/`_cacheLocationKey`/`_cacheSourceKey` **四个字段无任何锁**）。
- **触发 A（陈旧即新鲜）**：应用离线超过 `DefaultCacheDuration`（30 min，`:27`）后重启。`LoadAndHydrateCacheAsync` 从磁盘读到 30 天前的预报 → `IsValid` 为真（无年龄上界）→ `IsStale` 被强制置 `false` → 界面把 30 天前的天气当作当前天气渲染，**没有任何「已过期」标记**。
- **触发 B（撕裂读）**：`GetWeatherAsync` 的缓存命中判定读 `_cacheLocationKey` 与 `_cacheTimestamp`（`:146-150`），而写入侧（`:194-197`）是四条独立赋值。若两次 `GetWeatherAsync` 并发（VM 刷新 + 用户切换城市），可能出现「新 `_cacheLocationKey` + 旧 `_cachedData`」的组合 → 命中判定成立 → **返回另一个城市的天气**。（此条为推断，置信度中；取决于 VM 是否串行化调用。）
- **影响**：展示错误信息而非崩溃；触发 A 是**确定性**的（只要离线重启就发生），触发 B 条件性。可恢复（一次成功取数即修正），故 P2。
- **根因**：`IsStale` 被当成「水合成功」的同义词，而它本应是「数据年龄超限」的判定；`IsValid` 只做形状校验，把「是否过期」的责任推给了上层，上层却用错了。
- **修法**：`LoadAndHydrateCacheAsync` 里改为 `_cachedData.IsStale = DateTimeOffset.UtcNow - forecast.FetchedAtUtc > DefaultCacheDuration;`；`WeatherCachedForecast.IsValid` 增加 `FetchedAtUtc` 年龄上界（如 7 天，超过直接视为无缓存）；缓存三元组改为单次 `Volatile.Write` 到一个不可变 record（`_cache = new CacheEntry(data, timestamp, locationKey, sourceKey)`），消除撕裂。
- **同根位点**：`WeatherService.cs:198-207` 的 `await _cacheStore.SaveForecastAsync(...)` **返回值被丢弃** —— 缓存写失败静默（列观察项）。
- **取证方式**：`Select-String -Path src\DeskBox\Services\WeatherService.cs -Pattern 'IsStale|_cachedData =|_cacheLocationKey ='`。

---

### R20-S7-09 · P3 · 置信度：高 · 去重：**复核确认（延续 R19-S2-02）**

- **位置**：`src/DeskBox/Services/SettingsService.cs:1362-1426`（`WriteSettingsTempFileAsync`：`Task.Run(() => { using FileStream; lock (_lock) { 10 轮归一化 + JsonObject/Utf8JsonWriter 或 JsonSerializer.Serialize } stream.Flush(); })`）；`:1434-1451`（`WriteLayoutTempFileAsync` 同形状）。
- **复核结论**：**R19-S2-02 描述的现象仍存在**。行号已漂移：R19 记录 `:1320-1384`，当前 `:1362-1426`。
- **机理**：整个「归一化 + 序列化 + 写流」都在 `lock (_lock)` 内。`Settings` 取值器（`:502-505`）与之争用同一把锁，因此**每次保存期间的所有设置读取都被阻塞**，阻塞时长 = 10 轮归一化 + 整个文档序列化 + `stream.Flush()`。设置文档随挂件数量增长（`Widgets` 列表），单次可达数十毫秒。
- **影响**：拖动/缩放挂件时（`SaveDebounced` 每秒一次）可出现可感知的 UI 卡顿。无数据风险，故 P3（与 R19 定级一致）。
- **根因**：归一化必须访问 `_settings`（共享图），作者选择「锁住整个写盘」而不是「锁住快照」。正确做法是先在锁内**深拷贝**一份快照，再在锁外序列化。
- **修法**：`lock (_lock) { var snapshot = CloneSettings(_settings); }` → 锁外 `JsonSerializer.Serialize(stream, snapshot)`。`WriteLayoutTempFileAsync` 同理。
- **同根位点**：`:1434-1451`；以及 `LoadAsync` 的 `:906`（见 R20-S7-01，同一「锁内做重活」模式）。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'WriteSettingsTempFileAsync|WriteLayoutTempFileAsync' -Context 0,12`。

---

### R20-S7-10 · P3 · 置信度：高 · 去重：**复核确认（延续 R19-S2-09）**

- **位置**：`src/DeskBox/Services/SearchEngineService.cs:46-54`（`OnQuickCaptureChanged` 内 `_ = EnsureDeskBoxContentSnapshotAsync(forceRefresh: true, _deskBoxContentLifetimeCts.Token)`）；`:424-462`（`EnsureDeskBoxContentSnapshotAsync`）；`:782-796`（`Dispose` 取消并 `Dispose()` 该 CTS）。
- **复核结论**：**R19-S2-09 描述的现象仍存在**，行号未漂移。
- **机理与残留风险**：fire-and-forget 本身可接受（快照刷新是幂等单飞），真正的窗口是：`Dispose()` 在 `:792` `Cancel()` + `Dispose()` 了 `_deskBoxContentLifetimeCts`，而 `OnQuickCaptureChanged` 在 `:50` **先读 `_isDisposed`、再读 `.Token`**。两步之间若 `Dispose` 完成，`.Token` 抛 `ObjectDisposedException` —— 这个异常发生在 `_ = ` 丢弃的任务之外（`.Token` 在参数求值时就抛，在调用者线程上），而 `OnQuickCaptureChanged` 是 `Changed` 事件的处理器，异常会沿事件调用链抛给 `QuickCaptureService`。
- **影响**：一次 `ObjectDisposedException`，被 `QuickCaptureService` 的事件广播处（若存在 try/catch）或上层捕获；最坏情况是关停期日志噪声。无崩溃证据，故 P3。
- **修法**：把 token 获取放进 `try { token = _deskBoxContentLifetimeCts.Token; } catch (ObjectDisposedException) { return; }`；或在 `Dispose` 里先置 `_isDisposed = true` 再 `Cancel()`，并把 token 缓存在一个 `volatile` 字段里（`Dispose` 后读旧 token 无害，因为 `Task.Delay`/`WaitAsync` 对已释放源的 token 只会立即取消）。
- **同根位点**：`:65`（`SetDeskBoxContentSearchEnabled` 内的同类 fire-and-forget）、`:412`（`SearchDeskBoxContentAsync` 的后台刷新）。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SearchEngineService.cs -Pattern '_deskBoxContentLifetimeCts'`。

---

### R20-S7-11 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/SettingsService.cs:500`（`public bool HasPendingSave => Volatile.Read(ref _hasPendingSave) != 0;`）、`:1150-1153`、`:1169-1172`（只有 `saved == true` 才写 0）、`:1499-1513`（去抖链的 `finally`：仅当 `ReferenceEquals(_debounceCts, debounceCts) && saved && generation == _debounceGeneration` 才写 0）、`:1539-1554`（`CancelPendingDebouncedSave` 把 `_debounceCts = null` 并 `++_debounceGeneration`）、`:1202-1225`（schema-newer 守卫：**设计内**的拒绝路径，返回 `false`）。
- **机理**：三条路径都会让 `_hasPendingSave` **永久停在 1**：
  1. `SaveDebounced` → 去抖任务里 `SaveToFileOnlyAsync()` 返回 `false`（schema-newer、文件被占用、磁盘满）→ `finally` 里 `saved == false` → 不清零；且 `_debounceCts` 被置 `null`，**没有下一个链路会再清它**。
  2. `SaveAsync`/`SaveCheckedAsync` 失败 → `saved == false` → 不清零；同时 `CancelPendingDebouncedSave` 已把 `_debounceCts` 置 `null`，原去抖链的引用比对失败 → 也不清。
  3. 磁盘上存在**更高 schema** 的 `settings.json`（降级运行）时，**每一次**保存都被 `:1202-1225` 拒绝 → 从第一次改动起 `HasPendingSave` 恒为 `true`，直到进程退出。
- **影响**：`HasPendingSave` 变成永久谎言。已知消费者：`Services/BackupBackend.cs:33`、`Services/DeskBoxDiagnosticsBundleService.cs:91`、`Services/WidgetManager.cs:2361`（**具体用法未读，属推断**）。若其中任一以「有待写设置」为**拒绝备份 / 延迟关停**的条件，则影响升级为 P2；若只是打日志，则为 P3。**建议 S1 段复核 `BackupBackend.cs:33` 的用法**。
- **根因**：`_hasPendingSave` 是「意图」标志（有改动待落盘），却被实现成「结果」标志（只有成功才清）。正确语义应是：**意图在 `SaveDebounced` 置位，在「已尝试且不再重试」时清除**，与成败无关。
- **修法**：在 `SaveToFileOnlyAsync` 返回后**无条件**清 `_hasPendingSave`（失败时改由 `LastPersistenceFailure`/`PersistenceFailed` 事件承载「没写成功」这个事实）；或在 `SaveDebounced` 的 `finally` 里把条件从 `saved && ...` 改为 `...`（只保留代际比对）。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern '_hasPendingSave'`。

---

### R20-S7-12 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/SearchSettingsCoordinator.cs:352`（`public Task StopAsync() => _stopTask ??= StopCoreAsync();`）、`:354-372`（`StopCoreAsync`）、`:361`（`await _enableGate.WaitAsync();` —— **无超时、无 token**）、`:364`（`await DrainRequestsAsync(forShutdown: true)`）、`:167-181`（`DrainRequestsAsync`：`forShutdown == true` 时走 `await drain;` **无界**，非关停路径才用 `WaitAsync(TimeSpan.FromSeconds(5))`）。
- **机理 A（关停无界）**：`StopCoreAsync` 在 `:361` 无限等 `_enableGate`。若此时有 `SetEnabledAsync` 正在 `:109` `await _applyWidget(enabled, reveal)`（要创建/销毁真实窗口，可耗时数百毫秒甚至更久），关停就得排队；`DrainRequestsAsync(forShutdown: true)` 再无限等所有在途连接请求（Everything IPC 探测最长 3 s，见 `EverythingSearchService.cs:37`）。
- **机理 B（惰性初始化竞态）**：`_stopTask ??= StopCoreAsync()` 不是线程安全的。两个并发调用者可能**都**执行 `StopCoreAsync`，于是 `_enableGate.WaitAsync()` 被调用两次而 `Release()` 只在 `finally` 里各一次——`SemaphoreSlim(1,1)` 的 `Release()` 超出 `CurrentCount` 上限会抛 `SemaphoreFullException`，且第二次执行会重复 `Dispose()` `_enableGate`/`_lifetime`（`:365-371`）。
- **影响**：关停路径可能挂住（`ShutdownSequence.Bounded` 有宽限期可兜底，但 `Sync` 步骤没有，见 §3 观察项）或抛 `SemaphoreFullException`/`ObjectDisposedException` 到关停链。无数据风险，故 P3。
- **修法**：`StopAsync` 用 `Interlocked.CompareExchange` 或 `Lazy<Task>` 保证单次；`_enableGate.WaitAsync()` 加超时；`forShutdown: true` 也应有上限（关停不该无限等，宁可记一条「未能排空」的日志）。
- **同根位点**：`SearchSettingsCoordinator.cs:97` 的 `ObjectDisposedException.ThrowIf(_stopping || _disposed, this)` 与 `:361` 的无超时等待构成「关停期间新调用会被拒、关停本身却可能无限等」的不对称。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SearchSettingsCoordinator.cs -Pattern '_stopTask|_enableGate|DrainRequestsAsync'`。

---

### R20-S7-13 · P3 · 置信度：中 · 去重：新立案

- **位置**：`src/DeskBox/Services/SearchEngineService.cs:56-74`（`SetDeskBoxContentSearchEnabled`：禁用时清零 `_deskBoxContentSnapshot`/`_deskBoxContentInitialized`/`_deskBoxContentLastRefreshMs`，启用时 fire-and-forget 强制刷新）、`:488-491`（`RefreshDeskBoxContentSnapshotAsync` 中 `if (wasInitialized && changed) ResultsChanged?.Invoke(...)`）。
- **机理**：禁用时 `_deskBoxContentInitialized = false`。重新启用后的第一次刷新，`wasInitialized` 读到 `false` → **不发 `ResultsChanged`**。于是「结果集已变但没有任何通知」，订阅方（搜索弹窗 VM）保持旧列表，直到用户下一次主动输入触发重新查询。
- **影响**：用户关掉再打开「包含 DeskBox 内容」后，可见结果列表与实际快照不一致；表现是「开关没反应」。下一次搜索即自愈，故 P3。
- **根因**：`wasInitialized` 的语义是「首次初始化」还是「此前已初始化过」没有被区分；把它当「是否需要通知」的门槛，与「快照是否变化」耦合错了。
- **修法**：通知条件改为 `if (changed) ResultsChanged?.Invoke(...)`；首轮初始化不通知的理由（避免启动期噪声）应由调用方在订阅时跳过首轮，而不是在发布侧按 `wasInitialized` 压制。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SearchEngineService.cs -Pattern 'wasInitialized|_deskBoxContentInitialized'`。

---

### R20-S7-14 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/DeviceIdentity.cs:58`（`if (text.Length >= 8) return text;` —— **任意 ≥8 字符的字符串都被接受为设备 id**，写入侧是 32 字符 `Guid.NewGuid().ToString("N")`）、`:64-67`（读取的**裸 `catch { }`，无任何日志**）、`:69`（落到新 GUID）、`:75-79`（写入的 `catch { }` 只有注释，无日志）。
- **机理**：① `device.id` 被截断/改写（同步工具、手工编辑、磁盘错误）但长度仍 ≥8 → 应用**静默采用一个伪造 id**，此后所有带 `DeviceId` 的记录（`QuickCaptureStore.Normalize` `:255`、`TodoWidgetStore.Normalize` `:237`）都盖上一个与历史不一致的身份；② 数据目录不可写 → 本次进程的 id 在内存里，写入失败无人知道，下次启动再生成一个新的 → **每次启动都是新设备**。
- **影响**：设备作用域的数据（同步修订、墓碑、冲突判定）永久错配；且**日志里连一行都没有**，现场无法诊断。属一致性问题，故 P3。
- **根因**：把「身份」当成「尽力而为的缓存」，用裸 `catch` 吞掉了所有失败；同时缺少格式校验（应为 32 位 hex）。
- **修法**：读取时校验 `Length == 32 && 全 hex`，不合法则记 `App.Log` 并重建（重建也要记）；写入失败必须 `App.Log`（身份漂移是用户可感知的后果，不能静默）；考虑把 id 落到 `settings.json`（已有 schema 迁移机制保护）而不是独立文件。
- **同根位点**：`MusicVolumeService.cs:456` 的裸 `catch`（`GetProcessName`）—— 同一「尽力而为无日志」模式，但后果仅为音量控制目标缺失，列观察项。
- **取证方式**：`Select-String -Path src\DeskBox\Services\DeviceIdentity.cs -Pattern 'catch|Length >= 8'`。

---

### R20-S7-15 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/LocalizationService.cs:511-525`（`LoadStringResource`：`GetManifestResourceStream` → null 时仅 `Debug.WriteLine` 并返回 `[]`；否则 `JsonSerializer.Deserialize(...) ?? []`，**无 try/catch**）；`:342-509`（13 个属性的 `_x ??= LoadStringResource(...)` 双检）；`:202-210`（`static string DefaultText(string key)` / `DefaultFormat` **恒定解析 `ZhCn`**）。
- **机理 A（无负缓存）**：资源 JSON 损坏时 `JsonException` 从属性 getter 抛出；因为 `_x ??=` 没有赋值，**下一次 `T()` 会再次尝试并再次抛出**——异常不是一次性的，而是每次本地化查表都复现。虽然资源是嵌入的（只可能因构建问题损坏），但一旦发生，表现为「整个 UI 每渲染一个字符串抛一次异常」。
- **机理 B（静态路径恒中文）**：`DefaultText`/`DefaultFormat` 走 `ZhCn` 表，与当前 UI 语言无关。任何用它们的代码（设计期/兜底文案）在英文、日文、阿拉伯语环境下都会显示简体中文。
- **影响**：A 是构建期问题的放大器（P3，低概率高噪声）；B 是可见的本地化错乱（P3）。
- **修法**：`LoadStringResource` 包 try/catch，失败时返回 `[]` 并 `App.Log`，**同时把空字典赋给字段**（负缓存，避免重复抛）；`DefaultText`/`DefaultFormat` 改为按当前语言解析，或改名为 `ZhCnText` 明确其语义。
- **取证方式**：`Select-String -Path src\DeskBox\Services\LocalizationService.cs -Pattern 'LoadStringResource|DefaultText|ZhCn'`。

---

### R20-S7-16 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/ThemeService.cs:304-310`（`EnsureUiThread` **只写日志**：`App.Log("[Theme] {operation} invoked off the UI thread")`，既不 marshal 也不 throw）；`:234-252`（`RefreshAppearance` 中 `_ = dispatcherQueue.TryEnqueue(RefreshAppearance);` —— **丢弃 bool 返回值**）；`:112-122`（`SetTheme(string)` **不做规范化**，只有 `CurrentTheme` 的 `:60-65` 把 `"Light"`/`"Dark"` 之外的一切映射为 `ElementTheme.Default`）。
- **机理**：三处独立的静默降级。
  1. `TrackWindow`（`:160-174`）在非 UI 线程调用时，`EnsureUiThread` 只留一行日志，随后 `window.Closed += OnTrackedWindowClosed` 与 `WindowNative.GetWindowHandle` 仍在错误线程执行 —— 跨线程订阅窗口事件是未定义行为，日志说明作者知道这一点却没纠正。
  2. `RefreshAppearance` 的 `TryEnqueue` 在 dispatcher 已关闭（关停期）时返回 `false`，被 `_ =` 丢弃 → 主题刷新静默不发生，无日志。
  3. `SetTheme("dark")`（小写）或任何拼写变体被原样持久化，`CurrentTheme` 读回时落到 `ElementTheme.Default` → **用户选了深色但界面跟随系统**，且下次打开设置页显示「跟随系统」而非「深色」——状态与用户操作不符。
- **影响**：主题/强调色偶发不生效，且没有日志线索。P3。
- **修法**：`EnsureUiThread` 改为 `if (!hasThreadAccess) throw new InvalidOperationException(...)` 或在内部 `TryEnqueue` 后 return bool 由调用方决定；`TryEnqueue` 的返回值必须检查并 `App.Log` 失败；`SetTheme` 先做 `NormalizeTheme(string)`（大小写不敏感 + 未知值拒绝并回退到当前值而非静默改语义）。
- **同根位点**：`:31-55`（`OnColorValuesChanged` 在 `App.UiDispatcherQueue is null` 时丢弃事件——这一处**有日志**，是本文件里唯一做对的静默分支，可作为修法范式）。
- **取证方式**：`Select-String -Path src\DeskBox\Services\ThemeService.cs -Pattern 'EnsureUiThread|TryEnqueue|SetTheme'`。

---

### R20-S7-17 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/SettingsService.cs:450`（`private bool _settingsSchemaNewerThanBuild;`）、`:445-449`（注释声称该字段驱动「只读上报」）、`:868`（写入）、`:870`（**唯一读取点，且就在同一语句内**）、`:479`（真正被 `SaveToFileOnlyAsync` 使用的外部状态是 `_loadedDiskSchemaVersion`）、`:1202-1225`（守卫实际读 `_loadedDiskSchemaVersion`）。
- **机理**：`_settingsSchemaNewerThanBuild` 是**死字段**——写入后只在紧邻的一行被读一次，之后永不使用。注释描述的机制（「比本 build 新的 profile 会保持只读并上报」）实际由 `_loadedDiskSchemaVersion` 承担。后来的维护者若按注释去改这个字段，会得到一个「改了没反应」的困惑。
- **影响**：可维护性/误导。P3。
- **修法**：删除字段与注释，或把注释改指向 `_loadedDiskSchemaVersion`。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern '_settingsSchemaNewerThanBuild|_loadedDiskSchemaVersion'`。

---

### R20-S7-18 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/SettingsMigrationService.cs:734-773`（`Migration_7_To_8`）—— `:754-760` 在 `ModeBestVisual` 分支里先映射为 `ModeBalanced` 然后**直接 `return`**，跳过紧随其后的三项延迟归一化。
- **机理**：同一个 `FromVersion => 7` 的迁移，因输入值不同走两条路径，产出两种状态：非 `ModeBestVisual` 的文档会得到三项延迟归一化，`ModeBestVisual` 的文档不会。若这三项归一化对 `ModeBalanced` 是必需的（注释未说明），则该分支产出**未完成迁移**的文档，却照样被标记为 `SchemaVersion = 8`（由 `RunMigrationsOnCopy:140` 统一盖章）。
- **影响**：特定历史配置的用户拿到半迁移结果；因为版本号已推进，后续不会再修。P3（影响面取决于那三项归一化的语义，未深究到默认值差异）。
- **修法**：把 `return` 改成 `break`/去掉早退，让三项归一化对所有分支生效；若确实不该对 `ModeBestVisual` 生效，应写成显式条件而不是控制流早退。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'ModeBestVisual' -Context 3,12`。

---

### R20-S7-19 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/WeatherService.cs:25`（`private const string MsnApiKey = "UhJ4…BB";`，43 字符硬编码常量）、`:24`（`MsnWeatherUrl`）、`:439`（把 key 拼进请求 URL）、`:434-453`（`FetchMsnWeatherAsync`）。
- **机理**：第三方 API key 以源码常量形式存在，并随二进制分发。三个后果：① key 一旦轮换/吊销，`FetchMsnWeatherAsync` 返回 `null`（`:446-450` 只记 `"MSN response structure unexpected: no weather data found"`），而**日志不会指出这是鉴权失败**——URL 里带 key，响应可能是 401/403 的 HTML，`DeserializeMsnResponse` 抛异常后被 `:400` 的 catch 吞成 `null`；② key 出现在进程命令行/网络抓包/崩溃转储中，无法单独撤销；③ 任何人从仓库即可取得该 key。
- **影响**：MSN 数据源静默失效 + 凭据管理问题。不涉及用户数据，P3。
- **修法**：把 key 移到构建期注入（`Directory.Build.props` 的 `AssemblyMetadata` 或嵌入式资源 + 构建变量），并对 401/403 单独分类记录（`"[WeatherService] MSN auth rejected (401/403); source disabled"`），使「鉴权失败」与「响应结构异常」在日志里可区分。
- **取证方式**：`Select-String -Path src\DeskBox\Services\WeatherService.cs -Pattern 'MsnApiKey|MsnWeatherUrl'`。

---

### R20-S7-20 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/MusicSessionService.cs:624-678`（`GetSourceDisplayName`）—— 其中 QQ 音乐与网易云音乐返回**中文字面量**（`"QQ音乐"`、`"网易云音乐"`），其余品牌（Spotify、Apple Music 等）返回英文品牌名；`:680-704`（`DisambiguateSourceDisplayNames` 在其结果上追加序号）。
- **机理**：媒体源显示名不进 `src/DeskBox/Strings/*.json`（13 个 locale 的资源文件），而是代码内字面量。后果：① 阿拉伯语/日语/俄语界面下，两个中国音乐应用显示中文、其余显示英文，同一列表内语言混杂；② AGENTS.md 要求「13 个 locale 键位与占位符完全一致」，这类字符串**根本不在键位体系内**，本地化审计工具看不到它们；③ 若品牌方要求显示官方英文名（`QQMusic`/`NetEase Cloud Music`），当前实现无法通过资源覆盖。
- **影响**：本地化一致性问题，用户可见但不影响功能。P3。
- **修法**：把品牌名移入资源键（如 `Music.Source.QQMusic`），代码只保留 `SourceAppUserModelId → 资源键` 的映射；对未知品牌继续回退到 AUMID 派生名。
- **同根位点**：`LocalizationService.cs:95-114`（`GetLanguageDisplayName` 也混用本地化串与硬编码母语名——语言选择器显示母语名是**有意设计**，不算缺陷，但应与 `GetSourceDisplayName` 的处置方式区分开，避免一并「修坏」）。
- **取证方式**：`Select-String -Path src\DeskBox\Services\MusicSessionService.cs -Pattern 'QQ音乐|网易云音乐|GetSourceDisplayName'`。

---

### R20-S7-21 · P3 · 置信度：高 · 去重：新立案

- **位置**：`src/DeskBox/Services/SearchHistoryService.cs:293-308`（`Save()` 里 `Task.Run(async () => { try { await predecessor; await ResilientJsonStore.SaveAsync(_storePath, json); } catch (Exception ex) { App.Log($"[SearchHistory] Failed to save history: {ex.Message}"); } })`）；`:269-309` 全段。
- **机理**：写链的每个链路**自己吞掉异常**，因此链永不 fault（这保证了后续写入不会被前一次失败永久阻塞，是有意设计），但代价是：**写失败只留一行日志**，调用方（`RecordQuery`/`ToggleFavorite` 等）拿到的是「已成功」的假象——内存里的 `_data` 已更新，磁盘上没有。用户在下次启动发现「收藏没了」。
- **影响**：搜索历史/收藏丢失（低价值数据，且只影响历史记录），可恢复（重新收藏），P3。
- **附带**：`:95` `RecordQuery` 在插入后**无条件** `changed = true`，因此 `:98` 的 `if (changed)` 是死代码（永远为真）——同一个方法里既有「假成功」又有「死判断」，建议一并清理。
- **修法**：链路内部保留「不中断链」的设计，但把失败**外传**：让 `Save()` 返回一个可观测的 `Task`（或记 `LastSaveFailed` 标志 + 事件），由调用方或诊断面板读取；`if (changed)` 要么删掉，要么真的按「是否命中已有条目」置位。
- **同根位点**：`MusicSettingsStore.cs:203-219`（`PersistAsync` 记日志后**重抛**——这是另一种取舍，会让链 fault，需要调用方 `await` 才看得到）；`PomodoroSettingsStore`/`ScreenshotSettingsStore` 结构相同（未逐一验证）。**四个 store 的写链失败语义互不一致，建议统一**。
- **取证方式**：`Select-String -Path src\DeskBox\Services\SearchHistoryService.cs -Pattern 's_writeChain|catch \(Exception ex\)|changed = true'`。

---

## 3 观察项（不立案，供后续轮次参考）

1. **`TodoReminderService.cs:176-195` 的窄窗口**：`CheckCoreAsync` 的内层 `catch`（`:249-258`）从 `:196` 起才覆盖，而 `:176-195` 的 `_settingsService.Settings` / `.Where(...)` / `DeletedWidgetIds.Contains` 只在外层 `try/finally`（无 catch）内。`async void Timer_Tick`（`:511-514`）若在此段抛 NRE，异常会进 `DispatcherQueueTimer` 的 Tick 回调 → 进程级未处理异常。当前设置图已被归一化，实际概率极低，故不立案。
2. **`ShutdownSequence.Sync`（`:6-10`）没有截止时间**：`Bounded` 有宽限期，`Sync` 完全没有。任何被注册为 `Sync` 的步骤若阻塞，关停序列就永久挂住（`ExecuteAsync` 是 fire-and-forget，`RunAsync` 的 `completion` 永不完成）。建议给 `Sync` 也套一层 `Task.Run` + 宽限期。
3. **`ShutdownSequence.Bounded`（`:12-26`）超时后不取消 operation**：`deadline` 触发即抛 `ShutdownStepDeadlineExceededException`，但 `operation` 继续与后续 teardown 步骤并发运行（`:33-35` 注释明确这是有意设计）。风险是「后续步骤拆掉上一步还在用的资源」，属于设计取舍而非缺陷。
4. **`WeatherService.cs:198-207` 丢弃 `SaveForecastAsync` 的返回值**：缓存写失败静默，用户下次启动仍看到旧缓存。与 R20-S7-08 同源，建议一并处理。
5. **`WeatherService.ConvertMsnToWeatherData`（`:497-508`、`:588-591`）**：解析失败的日期被写成 `string.Empty`（daily）或原始字符串（hourly），同一数组内可能混排 `yyyy-MM-ddTHH:mm` 与任意字符串；`:560-573` 用 `DateTimeOffset.MaxValue` 兜底排序，把坏数据排到最后而不是丢弃。下游按日期格式化时会得到空条目。建议改为丢弃 + 计数日志。
6. **`WeatherCacheStore.cs:84` 的 `public static WeatherCacheStore Current { get; } = new();`** 是进程级单例，且**没有** `TrimPathGates`（对比 `QuickCaptureStore.cs:94-115`、`TodoWidgetStore.cs:74-118`）。当前只服务一个固定路径，问题不显现；若将来支持多数据目录会积累闸门。
7. **`SearchHistoryService.Load()`（`:240-255`）在构造函数里 `Task.Run(...).GetAwaiter().GetResult()`**：文档说明是有意为之（避免异步构造函数），但该实例若在 UI 线程构造，会同步阻塞一次磁盘读。列观察项。
8. **`LocalizationService.SetLanguage`（`:124`）直接改 `_settingsService.Settings.Language` 且无 `_lock`**：与 `ThemeService` 三个 setter、`SearchSettingsCoordinator.UpdatePreferences`、`EverythingSearchService.SetExecutablePathAsync` 同属「绕过 `_lock` 直接改共享图」的模式。因为写入侧 `WriteSettingsTempFileAsync` 会在 `_lock` 内重新归一化并序列化，**不产生崩溃**，但会在极窄窗口内被序列化到「改了一半」的状态（如 `Language` 已改、`Appearance` 未改）。这是全仓一致的模式，建议单独立项而不是逐点立案。
9. **`SearchEngineService.cs:182` 的 `IsComplete = true` 无条件置位**：已确认**不是**假成功（`FileProviderState` 是独立通道，`ViewModels/SearchPopupViewModel.cs:663` 消费它），见 §4.2-6。但语义上「部分失败 + `IsComplete=true`」仍不直观，建议加注释或改为 `IsComplete = failures.Count == 0`。
10. **`MusicSessionService.MapPlaybackMode`（`:752-762`）**：`IsShuffleActive == true` 时恒返回 `Shuffle`，即使同时开了循环；`AutoRepeatMode != None` 一律视为 `Repeat`（不区分单曲/列表）。UI 上「随机 + 列表循环」会显示成「随机」。属产品语义取舍，列观察项。

---

## 4 契约与架构隐患

### 4.1 架构级隐患（与 `docs/architecture/current_architecture.md` 的一致性）

1. **`Data Storage` 段（`:531-551`）不完整**。文档只列了 `settings.json`、`data/widgets/{id}/...`、`todo.json`、`quick-capture/quick-capture.json`（+ images/thumbnails）。实际服务层还会写：
   - `data/music/settings.json`（`MusicSettingsStore.cs:67`）、`data/pomodoro/settings.json`（`PomodoroSettingsStore.cs:99`）、`data/screenshot/settings.json`（`ScreenshotSettingsStore.cs:80`）
   - `desktop-organization-history.json`、`widget-layout.json`（`SettingsService.cs:749`/`:751`）
   - `device.id`（`DeviceIdentity.cs:52`）
   - `glance.json`（`GlanceWidgetStore.cs:80`）、`catalog.json`（`GlanceImageService.cs:70`）、`recent-title-icons.json`（`WidgetTitleIconAssetStore.cs:364`）
   - 天气缓存（`WeatherCacheStore.cs:91`）、搜索历史（`SearchHistoryService.cs:30`）、启动会话账本（`StartupSessionLedger`）、`restore-pending.json`（`DeskBoxDataBackupService.cs:254`）

   建议：把上述路径补进文档（或改为「见 `DeskBoxDataPathService` + 各 store 的 `_storePath`」并列出清单）。**这是文档滞后，不是代码缺陷**，故列在此处而非 §2。
2. **「谁是设置的唯一写入者」在代码里没有强制**。`Settings` 属性返回**可变图**（`SettingsService.cs:502-505`），调用方拿到后可以任意改字段；`SaveDebounced` 只是把「已经改了」这件事记下来。至少 5 个服务（`ThemeService`、`LocalizationService`、`SearchSettingsCoordinator`、`EverythingSearchService`、`SearchSettingsCoordinator.UpdatePreferences`）直接改图绕过 `_lock`。当前靠「写入时在 `_lock` 内重新归一化」兜底，但这不是契约，是巧合。建议在架构文档里明确「`Settings` 的写入口只有 `Update*` 系列」，或给 `AppSettings` 加 `IReadOnly` 视图 + 显式 `Mutate(Action<AppSettings>)`。
3. **存储层缺少统一的「可信度」契约**。`ResilientJsonStore` 已经产出 `ResilientJsonLoadSource`，但 5 个调用方里只有 1 个（`QuickCaptureStore`）消费它（见 R20-S7-05）。建议在 `ResilientJsonStore` 里**删除**丢判定的 `LoadAsync` 重载（或标 `[Obsolete]`），强制每个 store 显式决定「读失败时怎么办」。这是一次 API 层面的收口，能一次性消掉 R20-S7-05 这一族。
4. **迁移链缺少「可观测状态」契约**（R20-S7-04 的架构面）：`RunMigrationsOnCopy` 的返回值不足以让上层上报「停在哪一步」。建议把迁移结果纳入 `SettingsLoadRecoveryState`（已有枚举，扩展 `MigrationStalled(version)` 成员），使诊断包自动携带。

### 4.2 已排除候选（附推翻依据）

| # | 候选结论 | 推翻依据 |
|---|---|---|
| 1 | **`_lock` 与 `FileWriteLock` 存在反向锁序（R19 §7 遗留项）** | 全仓仅 2 个 `FileWriteLock` 消费者：`SettingsService.cs:468`（内部）与 `DeskBoxDataBackupService.cs:3086`。`SettingsService` 侧的获取顺序恒为 `FileWriteLock`（`:1192`）→ `_lock`（`:1362-1426`、`:1434-1451`）；所有 `lock (_lock)` 的公共方法（`:1625-1639`、`:1644-1660`、`:1671-1677`、`:1687-1693`、`:1704-1710`、`:1712-1749`、`:1754-1766`、`:1768-1779`）都在**锁外**调用 `SaveDebounced`。**不存在 `_lock` → `FileWriteLock` 的路径**，ABBA 不成立。真实缺陷是持锁时长（R20-S7-01/R20-S7-09）。 |
| 2 | `QuickCaptureService` 的 `SemaphoreSlim(1,1)` 自死锁 | 所有 gated 方法内部只调用**不带 gate** 的 `*CoreAsync`（`EnsureLoadedCoreAsync` `:1551`、`SaveCoreAsync` `:1615`、`CleanupUnusedImageCacheCore` `:1634`、`TrimRecentItemsCore` `:2087` 等）。唯一需要 gate 的 `EnsureLoadedAsync`（`:1538-1549`）只被 `GetDataAsync`（`:96-100`）在 gate 之外调用。`RegisterAttachmentImportRetentionAsync` 的两个调用点（`:139`、`:573`）都在各自方法的 `_gate.WaitAsync()` **之前**。 |
| 3 | `QuickCaptureService` 在异常路径泄漏 gate | 34 个 gated 方法的 `WaitAsync`/`Release` 全部成对出现在 `try/finally` 中（逐方法核对：`:148/188`、`:205/236`、`:248/286`、`:299/340`、`:353/394`、`:405/455`、`:466/498`、`:512/553`、`:592/632`、`:654/695`、`:727/760`、`:773/816`、`:840/874`、`:918/950`、`:966/1009`、`:1020/1047`、`:1058/1106`、`:1112/1145`、`:1151/1164`、`:1171/1186`、`:1192/1206`、`:1212/1220`、`:1226/1234`、`:1277/1309`、`:1323/1362`、`:1373/1398`、`:1430/1476`、`:1493/1519`、`:1540/1547`、`:1816/1823`）。无泄漏。 |
| 4 | `EverythingSearchService` 取消 `WaitAsync` 导致信号量过释放 | `RefreshConnectionAsync` 的 `try/finally` 从 `:119` 开始，即在 `:118` 的 `await _nativeGate.WaitAsync(cancellationToken)` **成功之后**；取消发生在等待期间时不会进入 try，因此不会 `Release`。`SearchPageAsync` 的 `:229` 同理（`:307-317` 只在 `inFlightQuery is null` 时释放）。 |
| 5 | `EverythingSearchService` 查询超时后 gate 双重释放 | `:242-259` 的 `Task.Run` 委托内 `try { QueryNative } finally { _nativeGate.Release(); }` 是唯一释放点；调用方在 `inFlightQuery` 非 `null` 时**不**释放（`:307-317`）。超时路径（`:260-273`）只是放弃等待，委托仍会在原生查询返回后释放一次。 |
| 6 | `SearchEngineService` 的 `IsComplete = true` 是静默假成功 | `:182` 无条件置位，但 `:183` 同时把 `FileProviderState = _everythingSearchService.CurrentSnapshot.State` 放进响应；`ViewModels/SearchPopupViewModel.cs:663` 把 `FileProviderState` 映射为状态文案，`:567` 另用 `!response.IsComplete`。**UI 有独立的 provider 状态通道**，部分失败对用户可见。 |
| 7 | `EnsureDeskBoxContentSnapshotAsync` 的共享刷新任务会被调用方取消 | `:453-454` 的刷新任务恒用 `_deskBoxContentLifetimeCts.Token`（进程生命周期），调用方的 `cancellationToken` 只作用于 `:459-461` 的 `refreshTask.WaitAsync(cancellationToken)`。取消一个等待者不影响共享工作。`finally`（`:506-509`）置空 `_deskBoxContentRefreshTask` 也不会清掉更新的任务（新任务只可能在旧任务完成后创建）。 |
| 8 | `IAudioSessionControl2` 扁平声明（不继承 `IAudioSessionControl`）导致 vtable 错位 | `MusicVolumeService.cs:721-767` 的声明**先重列全部 9 个基接口方法（`:726-751`）再列 5 个扩展方法（`:753-766`）**，方法顺序与 `IAudioSessionControl` 的声明顺序（`:688-719`）完全一致。这是 C# COM interop 处理「不继承」接口的**正确**写法；vtable 槽位与原生 `IAudioSessionControl2` 一致。全部成员带 `[PreserveSig]`。 |
| 9 | `TodoReminderService.Timer_Tick`（`async void`）会崩进程 | `CheckCoreAsync`（`:171-264`）在 `:174` 开 `try`，`:249-258` 有 `catch (Exception ex)`（记 `"[TodoReminder] Check failed: {ex}"` 并 `return 0`），`finally` 复位 `_isChecking`。异常不会逃逸到 `async void`。残留窄窗口见 §3-1。 |
| 10 | `DisplayTopologyTransitionCoordinator.Timer_Tick`（`async void`）会崩进程 | `:137-149` 把 `_restoreAction` 包在 try/catch（记 `"[DisplayTopology] Restore generation={generation} failed: {ex}"`），`CaptureSignature` 自带 catch（`:182-190`），`:151-177` 全是不可抛的状态赋值。 |
| 11 | `GlobalHotkeyService.RefreshRegistration` 的 `GetAwaiter().GetResult()` 会死锁 | `:117-124` 的文档给出结构性理由：`RefreshRegistrationCore(useAsyncHandshake: false)` 的唯一 `await` 在同步完成路径上，返回的是已完成 Task；且 DEF-087 已提供 `RefreshRegistrationAsync()`（`:135-138`）作为非阻塞双胞胎，供真正需要握手的路径使用。`SearchHotkeyService.cs:92`/`:418` 同构。 |
| 12 | `SearchSettingsCoordinator` 在非 UI 线程触发 `StateChanged` | 类文档 `:8-9` 明确声明「通知可能来自工作线程，由设置编辑器 marshal」，`ObserveConnection` 的处理器（`:322-325`）只是转发。**契约已声明**，订阅方负责 marshal。 |
| 13 | `MusicSettingsStore.WaitForPendingPersist` 与 `Update` 的锁序倒置 | `WaitForPendingPersist`（`:133-142`）只在 `lock (_lock)` 内**读取** `_writeChain` 引用，随即释放锁，再在锁外 `GetAwaiter().GetResult()`。阻塞期间不持锁，与 `Update` 的 `_lock → s_globalChainLock`（`:96-124` → `:162-168`）不构成环。`WaitForAllPendingPersists`（`:151-160`）同构。 |
| 14 | `TodoWidgetStore` / `WeatherCacheStore` 的 gate 泄漏 | 两个文件的每个 gated 方法都是 `try/finally { _gate.Release(); }`（`TodoWidgetStore.cs:139-150`、`:152-164`、`:173-193`；`WeatherCacheStore.cs:99-110`、`:148-170`）。无泄漏。 |
| 15 | R19-S8-02（`TodoWidgetStore` 未过滤 null 项）应恢复立案 | **维持 R19 的撤销结论**。`Normalize`（`:220-…`）先 `data.Items ??= []`，再逐项处理并 `item.DeviceId ??= DeviceIdentity.Id`（`:237`），随后按 Id 分组去重；R19 记录的 `:314-326` 位置已包含 null 过滤。 |
| 16 | R19 C-2′「`ResilientJsonStore` 把一切异常当作损坏」仍成立 | **在 `ResilientJsonStore` 层已修复**：`:84-94` 用 `IsTransientReadFailure` 分流，瞬时失败**不隔离**且登记 `s_unreadablePrimaries`，保存时 `PreserveUnreadablePrimary`（`:228`/`:366`）另存原件；`:141-152` 对损坏 `.bak` 也做对称隔离。该共性问题在本层**不再成立**。但它的**下游**仍成立——调用方丢弃了 `Source` 判定，见 R20-S7-05。 |

---

## 5 统计

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 8 | R20-S7-01 ~ 08 |
| P3 | 13 | R20-S7-09 ~ 21 |
| **合计** | **21** | |

**去重构成**：

| 类别 | 数量 | 编号 |
|---|---|---|
| 复核确认（延续 R19） | 4 | -03（S10-02）、-06（S2-10）、-09（S2-02）、-10（S2-09） |
| 新立案 | 17 | 其余 |
| 疑似回归 | 0 | — |
| 撤销/推翻 | 16 项 | §4.2 |

**按主题分布**：

| 主题（任务重点） | 条目 | 数量 |
|---|---|---|
| 1 锁序与死锁 / 同步等待 | -01、-09、-12 | 3 |
| 2 迁移链（幂等/卡死/回滚） | -02、-03、-04、-18 | 4 |
| 3 外部输入健壮性 | -08、-15、-19 | 3 |
| 4 缓存与失效 | -07、-08、-13、-05 | 4（-08 跨 3/4） |
| 5 静默失败 / 假成功 / 日志充分性 | -04、-06、-11、-14、-16、-21 | 6 |
| 其他（一致性/本地化/可维护性） | -17、-20 | 2 |

**与 Round 19 的对比**：R19 全仓 115 条（P0 0 / P1 1 / P2 34 / P3 80），其中 Services 相关分散在 S1/S2/S10 段。本轮 S7 首次独立覆盖 Services 业务层，21 条的密度（8,330 行深读 → 21 条）高于 R19 的 Helpers 段（3,800 行 → 10 条），主要因为本层集中了**跨子系统协作**（设置 ↔ 音乐 ↔ 搜索 ↔ 天气）的接缝，而 Helpers 段是单文件内的边界正确性问题。

---

## 6 复核命令

全部为只读命令，可在仓库根目录直接执行。

```powershell
# R20-S7-01 迁移链在 _lock 内同步阻塞 + FileWriteLock 无超时
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'RunMigrationsOnCopy|FileWriteLock\.WaitAsync'
Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'WaitForPendingPersist'
Select-String -Path src\DeskBox\Services\MusicSettingsStore.cs -Pattern 'GetAwaiter\(\)\.GetResult'
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'public AppSettings Settings' -Context 0,4

# R20-S7-02 / -03 迁移步骤解引用未初始化集合
Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'WidgetTopologyLayouts|foreach \(WidgetConfig|settings\.FileWidget' -Context 1,1

# R20-S7-04 迁移静默终止
Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'continue;|break;|AnyApplied'
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'LastLoadRecoveryState =' -Context 0,3

# R20-S7-05 存储层丢弃 load-source
Select-String -Path src\DeskBox\Services\*.cs -Pattern 'ResilientJsonStore\.LoadAsync|LoadWithResultAsync|LastLoadSource'
Select-String -Path src\DeskBox\Services\ResilientJsonStore.cs -Pattern 'return result\.Value|PreserveUnreadablePrimary|DefaultAfterFailure'

# R20-S7-06 SaveAsync 失败仍广播
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'public async Task SaveAsync|public async Task<bool> SaveCheckedAsync|if \(saved && notifySubscribers\)' -Context 0,12

# R20-S7-07 音乐设置双实例
Select-String -Path src\DeskBox\Services\MusicSettingsStore.cs -Pattern '_cached \?\?='
Select-String -Path src\DeskBox\**\*.cs -Pattern 'new MusicSettingsStore'

# R20-S7-08 天气缓存陈旧即新鲜
Select-String -Path src\DeskBox\Services\WeatherService.cs -Pattern 'IsStale|_cachedData =|_cacheLocationKey =|_cacheTimestamp ='
Select-String -Path src\DeskBox\Services\WeatherCacheStore.cs -Pattern 'IsValid' -Context 0,8

# R20-S7-09 锁内序列化
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'WriteSettingsTempFileAsync|WriteLayoutTempFileAsync' -Context 0,14

# R20-S7-10 CTS 释放竞态
Select-String -Path src\DeskBox\Services\SearchEngineService.cs -Pattern '_deskBoxContentLifetimeCts' -Context 1,2

# R20-S7-11 _hasPendingSave 无回零路径
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern '_hasPendingSave'

# R20-S7-12 关停无界等待
Select-String -Path src\DeskBox\Services\SearchSettingsCoordinator.cs -Pattern '_stopTask|_enableGate|DrainRequestsAsync' -Context 1,3

# R20-S7-13 重新启用后不发 ResultsChanged
Select-String -Path src\DeskBox\Services\SearchEngineService.cs -Pattern 'wasInitialized|_deskBoxContentInitialized'

# R20-S7-14 DeviceIdentity 静默漂移
Select-String -Path src\DeskBox\Services\DeviceIdentity.cs -Pattern 'catch|Length >= 8' -Context 1,2

# R20-S7-15 本地化无负缓存 / DefaultText 恒 ZhCn
Select-String -Path src\DeskBox\Services\LocalizationService.cs -Pattern 'LoadStringResource|DefaultText|DefaultFormat' -Context 0,10

# R20-S7-16 ThemeService 三处静默降级
Select-String -Path src\DeskBox\Services\ThemeService.cs -Pattern 'EnsureUiThread|_ = dispatcherQueue\.TryEnqueue|public void SetTheme' -Context 0,6

# R20-S7-17 死字段
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern '_settingsSchemaNewerThanBuild|_loadedDiskSchemaVersion'

# R20-S7-18 迁移提前 return
Select-String -Path src\DeskBox\Services\SettingsMigrationService.cs -Pattern 'ModeBestVisual' -Context 3,14

# R20-S7-19 硬编码 API key
Select-String -Path src\DeskBox\Services\WeatherService.cs -Pattern 'MsnApiKey|MsnWeatherUrl'

# R20-S7-20 硬编码中文媒体源名
Select-String -Path src\DeskBox\Services\MusicSessionService.cs -Pattern 'QQ音乐|网易云音乐|GetSourceDisplayName'

# R20-S7-21 写链自吞异常
Select-String -Path src\DeskBox\Services\SearchHistoryService.cs -Pattern 's_writeChain|catch \(Exception ex\)|changed = true' -Context 1,3

# §4.2-1 反向锁序推翻（决定性事实）
Select-String -Path src\DeskBox\Services\*.cs,src\DeskBox\**\*.cs -Pattern 'FileWriteLockFor'

# §1.4 范围事实偏差复核
Select-String -Path src\DeskBox\**\*.cs -Pattern 'SingleInstance|StartupRegistry|ShellIntegration' -List
```

---

## 7 自评

**做对的**：

- 三个任务点名重点问题都给出了**可复核的结论**，其中「`SettingsService` 反向锁序」给出了**结论修正**（无倒置、有长持锁），并附决定性证据（全仓仅 2 个 `FileWriteLock` 消费者）。这类「推翻上一轮假设」的产出比再立一条同义缺陷更有价值。
- §4.2 列了 **16 项已排除候选**，每项都有具体行号级推翻依据。R19 报告的经验表明「已排除候选」能显著降低下一轮的重复投入。
- 4 条「复核确认」都标注了**行号漂移**（R19 → 当前），便于 ledger 更新时对齐。
- 对同一根因做了合并（R20-S7-02 三个位点、R20-S7-05 三个 store），避免把一个根因拆成多条虚增立案数。

**不足（诚实声明）**：

1. **覆盖率是本次最大的短板**：按行约 **10.3%**（8,850 / 86,138）。范围内 `FileService.cs`(3,260)、`QuickCaptureService.cs`(2,377，仅结构映射)、`DirectStartupTaskBackend.cs`(749)、`QuickCaptureSettingsCoordinator.cs`(712)、`MarkdownEditCommandEngine.cs`(608)、`ManagedStorageMigrationService.cs`(597) 等大文件**未逐行通读**。因此「本层无 P0/P1」这一结论**只对已深读的 23 个文件成立**，不能外推到整个 Services 层。
2. **R20-S7-05 的置信度只是「中」**：`TodoWidgetStore`/`WeatherCacheStore` 丢弃 `Source` 是确定的（代码就在那里），但「整文档覆写实际造成用户可见数据丢失」需要一次真实的读失败来触发，我没有运行验证。缓解路径（`PreserveUnreadablePrimary`）我已读到，但未验证它在 `DefaultAfterFailure` + 损坏 JSON 组合下是否一定保留原件。
3. **R20-S7-07 的置信度只是「中」**：`MusicSettingsStore._cached` 永不失效是确定的，但「VM 没有其它刷新通道」未穷尽验证（只看了一个读取点 `:955`）。
4. **R20-S7-11 的影响评估依赖未读文件**：`BackupBackend.cs:33` / `DeskBoxDiagnosticsBundleService.cs:91` / `WidgetManager.cs:2361` 三处消费 `HasPendingSave` 的方式**未读**，因此 P3 的定级建立在「只打日志」的假设上。若其中一处以它为拒绝条件，应升为 P2 —— **建议 S1 段顺手复核**。
5. **两个 `async void` 定时器**只核到「内层有 catch」，没有验证 `DispatcherQueueTimer` 在窗口关闭后是否仍会 Tick（那会让 §3-1 的窄窗口变大）。
6. **未做跨段交叉**：`WidgetManager`（S2）如何消费 `Settings` 与 `SaveCheckedAsync`、`BackupBackend`（S1）如何消费 `HasPendingSave`，都可能把本轮某条 P3 抬成 P2。这类跨段影响我在每条里标了「推断」并指明归属段，但没有去读那些文件（越界且会挤压本段预算）。

**下一轮建议优先补的空白**（按风险/成本排序）：

1. `FileService.cs` 全文（3,260 行）—— 体量最大且与文件安全直接相关，R19 §7 已点名两次仍未覆盖。
2. `QuickCaptureService.cs` 逐行（2,377 行）—— 本轮只做了结构映射；它是全仓裸 `WaitAsync` 最密集的文件（30/34）。
3. `TodoSettingsCoordinator.cs` + `QuickCaptureSettingsCoordinator.cs`（503 + 712 行）—— 与 `SearchSettingsCoordinator` 同族，本轮只在后者上立案，前两者的 `_enableGate`/`_widgetGate` 未审查。
4. `DirectStartupTaskBackend.cs`(749) + `StoreStartupService.cs`(317) + `StartupPipeline.cs`(188) —— 启动链，`DirectStartupTaskBackend.cs:794-795` 已有 `outputTask.Result`/`errorTask.Result` 同步等待命中，值得深读。
5. `ManagedStorageMigrationService.cs`(597) —— 第二条「迁移链」，与 `SettingsMigrationService` 同族风险，本轮完全未读。
