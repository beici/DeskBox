# Round 20 · S8 — Models 与序列化契约专项审查报告

- 审查对象：`E:\DeskBox`（DeskBox / WinUI 3 / .NET 10 Native AOT）
- 审查段位：Round 20 十路静态缺陷审查 · S8（Models 与序列化契约）
- 审查方式：**纯静态**。未运行应用、未 build、未 test、未修改任何源码/配置/脚本/测试；仅新增本报告。
- 审查时间：2026-10-27
- 上游输入：`AGENTS.md`、`docs/quality/rounds/round-19/ROUND-19-总报告.md` §7、`docs/quality/rounds/round-19/S8-Models与本地化契约专项审查报告.md`、`docs/quality/defect-ledger.md`（round-19/18/17 段）
- 去重口径：已修仍存在 → 标注「疑似回归」；未修且认同 → 标注「复核确认（延续 R19-S8-nn）」

---

## 0. 摘要

本轮 S8 在 Models / Contracts / Abstractions 与 `System.Text.Json` 源生成契约上**立案 12 条**：**P0 = 0，P1 = 0，P2 = 5，P3 = 7**。

**结论性判断（三条主线）**

1. **`settings.json` 的"坏元素 → 整份回默认"链路仍未闭合。** R19-S8-01 的整改只加了取证副本（`SettingsService.cs:1020` `PreserveSettingsFileBeforeDefaults()`），崩溃点本身一个都没修，而且本轮证明它比 R19 描述的**更早、触发面更宽**：`SettingsService.cs:2821` / `:2827` 在 **widget-layout.json 合并之前**（`:935`，合并发生在 `:966-992`）就会解引用 `settings.Widgets` 的元素。也就是说：即使 `widget-layout.json` 完好且权威，只要 `settings.json` 里那段**已被 layout 接管的遗留 `widgets` 键**含一个 `null` 元素，加载仍然炸穿到 `:1011` catch-all。同时新发现同族位点 `DesktopOrganizationHistoryStore.cs:175`（异常发生在 `ResilientJsonStore` 回调**之外**，隔离机制兜不住）。
2. **"落盘枚举用字符串"没有统一。** 全仓 40 处 `JsonSerializerContext` 中，`DesktopOrganizationRecoveryStore` / `DesktopOrganizationHistoryStore` / `ManagedStorageMigrationModels` / `PomodoroSettingsStore` / `ScreenshotSettingsStore` / `SyncJsonContext` / `WeatherService` 等 32 处未设 `UseStringEnumConverter`，而这些上下文里有真实落盘的枚举（`DesktopOrganizationSourceScope` 等）。枚举一重排即**静默变义**，且同一份数据在不同 store 里的 wire 形态不一致。
3. **契约不变量（范围/长度/null）在 DTO 层缺失，靠消费侧兜。** `WeatherData.WeatherDaily` 的 8 个并行数组、`WidgetConfig` 的 3 个集合、`MsnWeatherResponse` 的 18 个裸 `string` 都没有 DTO 级归一；消费侧大多兜住了（`WeatherWidgetViewModel.DataProcessing.cs` 逐项 `Count` 守卫、`AppUpdateService.cs:745-755` 用 `IsNullOrWhiteSpace`/`Uri.TryCreate`），但 `WeatherCodeMapper.cs:130` 的 `DescriptionToWmoCode(string description)` 没有兜 → `MsnWeatherResponse.Cap == null` 时 NRE，被 `WeatherService.cs:398-402` catch-all 吞成"天气无数据"。

**同时推翻了 5 条候选**（见 §4.2），其中最重要的是：13 个 `[JsonIgnore]` 切片**没有**漏转发（260 个门面属性、MISSING-FACADE = 0），`AppUpdateManifest` 的集合 null 防护（R18-S8-06）**确实已修**，`WidgetKind`/`WidgetScreenBindingMode` **确实有降级转换器**，全仓**无反射序列化残留**。

---

## 1. 覆盖率

### 1.1 范围与规模

| 目录 | 文件数 | 行数 | 本轮处置 |
|---|---|---|---|
| `src/DeskBox/Models/` | 70 | 6468 | 精读 12 个（全文 9 + 关键区段 3，含 R19 未读的 `DesktopOrganizationModels.cs` 327 行）、定点精读 16 个、签名/成员清单抽样其余 |
| `src/DeskBox/Contracts/` | 26 | — | 契约常量/归一化器抽样；确认**不含可序列化 DTO** |
| `src/DeskBox.Abstractions/` | 6 | `WidgetConfig.cs` 383 / `WidgetFeedback.cs` 55 / `GlanceCalendarModels.cs` 37 / `IWidgetContent.cs` 130 / `WidgetChromeMode.cs` 81 / `WidgetContentDescriptor.cs` 46 | `WidgetConfig.cs` 全文精读（落盘主力模型）；其余抽样 |
| 序列化上下文（`JsonSerializerContext`） | 40 处（28 个业务 + 12 个 `App.Aot*Smoke.cs`） | — | 逐个核对 `JsonSourceGenerationOptions`（命名策略 / 枚举策略 / Metadata 模式） |

### 1.2 逐文件覆盖

**A. 精读（全文或覆盖全部成员的区段；结论直接引用行号）**

| 文件 | 行数 | 覆盖 | 关注点 |
|---|---|---|---|
| `src/DeskBox/Models/AppSettings.cs` | 833 | 全文 | 13 个 `[JsonIgnore]` 切片、260 个门面、6 个 `WhenWritingNull`、1 个 `[JsonPropertyName]`、`SchemaVersion` 默认值 |
| `src/DeskBox/Models/CoreSettingsSlice.cs` | 123 | 全文 | 全部 `{ get; set; } = 字面量`，无 setter 归一 |
| `src/DeskBox/Models/WidgetLayoutSettingsSlice.cs` | 121 | 全文 | 15 个 wire 属性、`CopyFrom` 引用共享 |
| `src/DeskBox/Models/AppUpdateManifest.cs` | 273 | 全文 | 11 个裸 string、R18-S8-06 修复位点、`HasReleaseNotes` |
| `src/DeskBox/Models/DesktopOrganizationModels.cs` | 327 | 全文 | **R19 未读**；`RecoveryJournal`/`RecoveryItem` 落盘形态 |
| `src/DeskBox/Models/OrganizationHistoryEntry.cs` | 125 | 全文 | `Items`/`Targets` 无 null 防护；`WhenWritingDefault` 组合 |
| `src/DeskBox/Models/WeatherData.cs` | 189 | 全部成员 | 8 + 4 个并行 `List` 无 null/长度校验 |
| `src/DeskBox.Abstractions/Models/WidgetConfig.cs` | 383 | 全文 | 3 处 `[JsonConverter]` 属性 + 2 个转换器类、3 个集合、`ViewMode`/`WidgetSortMode` 缺口 |
| `src/DeskBox/Services/WidgetLayoutStore.cs` | 309 | 全文 | `WidgetLayoutJsonContext`、`ParseLayoutDocument`、`NormalizeStructure`、`SettingsWireKeys` |
| `src/DeskBox/Services/SettingsMigrationService.cs` | 854 | 1-200 | `CurrentSchemaVersion = 15`、`RunMigrationsOnCopy` 检查点语义 |
| `src/DeskBox/Services/DesktopOrganizationRecoveryStore.cs` | — | 上下文区段 | `DesktopRecoveryJsonContext` 缺 `UseStringEnumConverter` |
| `src/DeskBox/Services/DesktopOrganizationHistoryStore.cs` | — | 加载/Normalize 区段 | `Normalize` 的元素级 null 缺口 + `changed` 标志 |

**B. 定点精读（只读与结论相关的区段）**

`src/DeskBox/Services/SettingsService.cs`（3827 行；读 855-1004、1005-1064、1362-1426、2795-2900、2952、2985-3249 等）、`SettingsService.cs:1070-1094` `DeserializeSettingsDocument`、`WidgetGroupSettings.cs:29-190`、`FeatureWidgetSettings.cs:47-106`、`DesktopOrganizationTransaction.Restore.cs`、`RecoverySnapshotPeek.cs:40-100`、`DeskBoxDataBackupService.cs`（manifest / schema 闸）、`AppUpdateService.cs:740-860` + `:1250-1258`、`WeatherService.cs:380-565` + `:621-632`、`Helpers/WeatherCodeMapper.cs:130-215`、`MsnWeatherResponse.cs:9-84`、`ViewModels/WeatherWidgetViewModel.DataProcessing.cs:454-651`、`ManagedStorageMigrationModels.cs:5-87`、`PomodoroSettingsStore.cs:7-14`、`ScreenshotSettingsStore.cs:7-14`、`WidgetFileStackSettings.cs:7-15`、`Sync/SyncJsonContext.cs:19`、`WidgetTopologyLayoutModels.cs:68`、`WidgetGroupConfig.cs:53`、`WidgetManager.StorageMigration.cs:123`。

**C. 抽样（仅核对注解/签名，未逐行读）**

`WidgetShellSettingsSlice.cs`(325)、`SearchModels.cs`(314)、`WidgetGroupNavigationInteractionPolicy.cs`(223)、`WidgetItem.cs`(215)、`GlanceWidgetData.cs`(195)、`QuickLookNavigationPolicy.cs`(156)、`FileWidgetSettingsSlice.cs`(154)、`WidgetTopologyLayoutModels.cs`(150)、`WidgetCompactTransitionVisualProfile.cs`(135)、`TodoItem.cs`(125)、`WidgetGroupConfig.cs`(123)、`WidgetGroupWheelSwitchCursor.cs`(114)、`WeatherSettingsSlice.cs`(100) 及其余 ~45 个 <100 行文件；`Contracts/*.cs` 全部 26 个（`IAppearanceSettings.cs` 503、`CapsuleOptionKinds.cs` 287、`FileStackOptionKinds.cs` 190、`IFeatureWidgetsSettings.cs` 169、`IInteractionSettings.cs` 133、`QuickCaptureOptionKinds.cs` 115、`WeatherOptionKinds.cs` 100、`ISearchSettings.cs` 92、`IManagedStorageSettings.cs` 91、`IQuickCaptureSettings.cs` 87、`PerformanceOptionKinds.cs` 84、`TodoOptionKinds.cs` 79、`ITodoSettings.cs` 78 等）。

### 1.3 序列化上下文覆盖（40 处，逐处核对枚举策略）

**带 `UseStringEnumConverter`（8 处业务）**：`SettingsService.cs:45`、`WidgetLayoutStore.cs:19`、`TodoWidgetStore.cs:19`、`QuickCaptureStore.cs:19`、`MusicSettingsStore.cs:14`、`GlanceWidgetStore.cs:16`、`LocalizationService.cs:578`、`WidgetTitleIconAssetStore.cs:11`。

**不带 `UseStringEnumConverter`（20 处业务 + 12 处 AOT smoke）**：`AppUpdateService.cs:1256`、`DeskBoxDataBackupService.cs:3779`、**`DesktopOrganizationHistoryStore.cs:15`**、**`DesktopOrganizationRecoveryStore.cs:17`**、`FeedbackService.cs:539`、`GlanceImageService.cs:20`、**`ManagedStorageMigrationModels.cs:87`**、`NativeNotificationActivationEnvelopeStore.cs:15`、**`PomodoroSettingsStore.cs:14`**、`RecoveryOfferStore.cs:33`、**`ScreenshotSettingsStore.cs:14`**、`SearchHistoryService.cs:380`、`StartupSessionLedger.cs:176`、`SyncRevisionsStore.cs:14`、`SyncStateStore.cs:14`、**`WeatherService.cs:629`**、**`WidgetFileStackSettings.cs:15`**、`WindowsCrashEventCollector.cs:333`、`Sync/SyncJsonContext.cs:19`。

**其中含真实落盘枚举的（构成 R20-S8-04）**：`DesktopOrganizationRecoveryStore`（`DesktopOrganizationSourceScope`）、`DesktopOrganizationHistoryStore`（`OrganizationHistoryEntry.SourceScope`）、`ManagedStorageMigrationModels`（`ManagedStorageMigrationPhase`，若 journal 记录 phase）、`PomodoroSettingsStore`/`ScreenshotSettingsStore`/`SyncJsonContext`（未逐一确认是否含枚举字段，置信度中）。

**AOT 友好性核对结果**：全仓 `new JsonSerializerOptions(` = 0 处；`[JsonConverter(...)]` 仅 **5** 处（`WidgetGroupConfig.cs:53`、`WidgetTopologyLayoutModels.cs:68`、`WidgetConfig.cs:83`/`:115`/`:269`；另有 2 处为转换器类定义 `WidgetConfig.cs:328`/`:357`）；全部 `JsonSerializer.Serialize/Deserialize` 调用点都显式传入 `XxxJsonContext.Default.*`。**未发现反射序列化残留**。

### 1.4 未覆盖空白（诚实声明）

1. `WidgetShellSettingsSlice.cs`(325)、`SearchModels.cs`(314)、`GlanceWidgetData.cs`(195)、`WidgetItem.cs`(215) 等 **8 个最大切片/模型未逐行读**，仅核对了属性名与注解。若这些切片内存在 `[JsonIgnore]` 与 wire 属性同名的语义冲突，本轮不会发现（R19 的 260 属性比对脚本已覆盖"缺门面/重名/类型漂移"三类，但覆盖不了语义）。
2. **`GlanceWidgetData` 的 8 个枚举**（`GlanceWidgetStore` 上下文带 `UseStringEnumConverter`）—— 落盘为字符串，但**无降级转换器**。未知值（旧版写入、或用户手改）会抛 `JsonException`。未验证 `GlanceWidgetStore` 的异常兜底路径，故本轮不立案，仅记入 §3 观察项。
3. **`TodoWidgetStore` / `QuickCaptureStore` / `MusicSettingsStore` 的完整模型未读**，只核对了上下文选项。`QuickCaptureItem.Type`、`TodoItem` 的枚举/集合形态未确认。
4. **`DeskBoxDataBackupService` 的归档读路径未全文读**（3827 行级文件），只核对了 schema 闸（`:1937-1941`）与 3 个 `[JsonSerializable]`。旧归档（schema 1）逐字段兼容性未逐项验证。
5. **`WidgetFeedback.cs` / `GlanceCalendarModels.cs` / `IWidgetContent.cs`** 未读（Abstractions 剩余 5 文件）。
6. 未运行任何测试，因此本报告**不提供**"某缺陷已被现有单测覆盖/未被覆盖"的判断。

---

## 2. 缺陷清单

> 级别口径：P0 = 崩溃/数据丢失必现；P1 = 常见条件下功能完全失效或不可逆损坏；P2 = 特定条件受损/静默失败/可恢复不一致；P3 = 健壮性/一致性/可维护性。

### R20-S8-01 · P2 · `settings.json` 含 `null` widget 元素仍在 layout 合并前炸穿，整份设置回默认（复核确认，延续 R19-S8-01；证据升级）

**位置**

- `src/DeskBox/Services/SettingsService.cs:2821` — `int removedProductivityWidgets = settings.Widgets.RemoveAll(widget => widget.WidgetKind == WidgetKind.Productivity);`
- `src/DeskBox/Services/SettingsService.cs:2827` — `foreach (var widget in settings.Widgets)`（`:2829`/`:2835` 读 `widget.WidgetKind`、`:2841` `widget.Metadata ??= []`）
- `src/DeskBox/Services/SettingsService.cs:935` — `changed |= NormalizeWidgetContentSettings(_settings);`（调用点）
- `src/DeskBox/Services/WidgetGroupSettings.cs:98` / `:167` — `settings.Widgets.FirstOrDefault(widget => widget.Id == ...)` 的 lambda 内解引用元素
- 落点：`src/DeskBox/Services/SettingsService.cs:1011` catch-all → `:1020` `PreserveSettingsFileBeforeDefaults()` → `:1023` `_settings = new AppSettings()` → 下一次 save 覆盖 `settings.json`

**链路（静态）**

`"widgets": [null, {...}]` → `SettingsJsonContext` 反序列化（`List<WidgetConfig>` 元素为 `null`）→ `WidgetGroupSettings.Normalize` 在 `:2811` 只修 **列表本身**（`WidgetGroupSettings.cs:73-75` `settings.Widgets ??= []` / `WidgetGroups ??= []` / `DeletedWidgetIds ??= []`），**不修元素** → `:98` 或 `:2821`/`:2827` NRE → `:1011` catch-all → 全部用户设置回默认。

**为什么比 R19 更严重**

R19 记录的位点是 `WidgetGroupSettings.cs:97-102`/`:167` 与 `SettingsService.cs:2779`/`:2785`（当时行号）。本轮确认 `:935` 的调用发生在 **widget-layout.json 合并（`:966-992`）之前**，因此：

- 即使 `widget-layout.json` 权威且完好（`layoutResult.Authoritative == true`），`settings.json` 里那段**已被 layout 接管、按设计应被剥离的遗留 `widgets` 键**依然会先把加载路径炸掉；
- `SettingsService.cs:1391-1408` 的 `stripLayoutKeys` 只在 `Layout.IsAuthoritative && _widgetLayoutMerged && layoutSaved` 成立时剥离（`:1268`），而 `_widgetLayoutMerged` 在 `:957` 被置 `false`、直到 `:971` 才可能变 `true` —— 崩溃发生在 `:935`，所以**遗留键永远不会被清理**，形成"炸 → 回默认 → 再炸"的稳定循环面（前提是该文件被恢复或用户保留）。

**为什么定 P2 而非 P1**

- 触发需要文件内容异常（`widgets` 数组含 `null`），不是常规操作可达；
- `:1020` 的 `PreserveSettingsFileBeforeDefaults()` 会在覆盖前把原始字节复制为 `settings.recovered-{时间戳}.json`，属**可恢复**不一致；
- 与 Lead 在 R19 复核时的降级口径（P1 → P2）保持一致。

**建议修法**（不改代码，仅记录）：在 `NormalizeWidgetContentSettings` 开头补 `settings.Widgets.RemoveAll(widget => widget is null);`（与 `WidgetGroupSettings.Normalize` 的 `candidate is null` 过滤同构），并在 `WidgetGroupSettings.cs:98`/`:167` 的 lambda 内加 `widget is not null &&` 守卫。

---

### R20-S8-02 · P2 · `DesktopOrganizationHistoryStore.Normalize` 对 `items:[null]` 无防护，异常发生在 `ResilientJsonStore` 回调之外 → 整份设置回默认（新）

**位置**

- `src/DeskBox/Services/DesktopOrganizationHistoryStore.cs:175` — `foreach (OrganizationHistoryItem item in entry.Items)`（`item.TargetWidgetId` 等成员解引用）
- `src/DeskBox/Services/DesktopOrganizationHistoryStore.cs:173-174` — 仅 `entry.Items ??= []; entry.Targets ??= [];`（修列表，不修元素）
- `src/DeskBox/Services/DesktopOrganizationHistoryStore.cs:85` — `Normalize` 的调用点在**反序列化回调之外**
- 冒泡路径：`src/DeskBox/Services/SettingsService.cs:998` `await OrganizationHistory.LoadAsync(...)` → `:1011` catch-all

**说明**

`ResilientJsonStore` 的隔离机制只覆盖**回调内部**抛出的异常（回调签名 `Func<string, T>`）。`Normalize` 在回调返回之后运行，异常直接冒泡到 `SettingsService` 的加载 `try`，因此该文件不会被隔离，而是**整份 settings 回默认**。这与 R19-S8-01 是同一族根因（元素级 null 无统一兜底，R19-S8-11），但位点在另一条 store 上，R19 未记录。

**附带的机制缺陷（并入 §3 观察项 O-2）**：`:162` 的 `changed` 标志只在 `Id` 缺失时置 `true`；`:165-174` 的 `??=` 修复**不置 `changed`**，所以 `:86 if (normalized) SaveCheckedAsync()` 不会把修复写回，落盘形态长期停在非合约状态。

---

### R20-S8-03 · P2 · `DesktopOrganizationRecoveryJournal.Items` 显式 `null` → 撤销事务 NRE，桌面整理不可撤销（新；R19-S8-06 同族）

**位置**

- `src/DeskBox/Models/DesktopOrganizationModels.cs:247` — `public List<DesktopOrganizationRecoveryItem> Items { get; set; } = [];`（`= []` 初始化器会被 JSON 显式 `null` 覆盖）
- `src/DeskBox/Models/DesktopOrganizationModels.cs:249` — `public List<string> CreatedWidgetIds { get; set; } = [];`（同）
- 消费侧：`src/DeskBox/Services/DesktopOrganizationTransaction.Restore.cs:122`、`:127`、`:139`、`:146`、`:151`（`journal.Items.RemoveAll(...)`）、`:155`

**触发条件与后果**

`desktop-organization-recovery.json`（由 `DesktopOrganizationRecoveryStore` 写入）中出现 `"items": null` —— 例如写盘中断、外部工具改写、或未来某次重构把空集合序列化成 `null`。下次"撤销桌面整理"时 `journal.Items.RemoveAll` 抛 `NullReferenceException`，撤销流程中断；已移动的文件可能停在半恢复状态。

**说明**

`DesktopOrganizationModels.cs:242-243` 对 `IsAbandoned` 用了 `[JsonIgnore(Condition = WhenWritingDefault)]`，说明作者对"默认值 vs 显式值"有意识，但集合属性没有对应的 `set => _x = value ?? [];` 归一。这与 R18-S8-06 在 `AppUpdateManifest.cs:32-36` 采用的修法**完全同构**，属于同一模式未推广。

---

### R20-S8-04 · P3 · 多个 `JsonSerializerContext` 缺 `UseStringEnumConverter`，落盘枚举为整数（新）

**位置**

- `src/DeskBox/Services/DesktopOrganizationRecoveryStore.cs:7-19` — `DesktopRecoveryJsonContext`（`Metadata` + `CamelCase` + `WriteIndented`，**无** `UseStringEnumConverter`）
- 受影响成员：`src/DeskBox/Models/DesktopOrganizationModels.cs:271` `DesktopOrganizationSourceScope SourceScope { get; set; }`（`enum { Personal, Public }`，定义在 `:57-61`）
- 同类上下文：`src/DeskBox/Services/DesktopOrganizationHistoryStore.cs:15`（`OrganizationHistoryEntry.SourceScope`）、`src/DeskBox/Services/ManagedStorageMigrationModels.cs:84-87`、`src/DeskBox/Services/PomodoroSettingsStore.cs:7-14`、`src/DeskBox/Services/ScreenshotSettingsStore.cs:7-14`、`src/DeskBox/Services/WeatherService.cs:621-629`、`src/DeskBox/Sync/SyncJsonContext.cs:19`、`src/DeskBox/Services/WidgetFileStackSettings.cs:7-15`

**影响**

1. **枚举重排即静默变义**：`SourceScope` 以 `0`/`1` 落盘，若将来在 `Personal` 之前插入新成员（或调整顺序），旧文件的 `0` 会被读成新含义，无任何报错。字符串形态则至少会在值消失时暴露。
2. **wire 形态不一致**：同一份用户数据，`settings.json`/`widget-layout.json`/`todo.json` 用字符串枚举，`desktop-organization-recovery.json`/`history` 用整数。任何跨文件比对、迁移脚本、人工排障都要先判断该文件属于哪一族。
3. **`WidgetFileStackSettings.cs:7-15` 额外缺命名策略**：`WidgetMetadataJsonContext` 只有 `GenerationMode = Metadata`，落盘为 **PascalCase**，是全仓唯一的例外（其余 store 均为 camelCase）。本身自洽，但一旦有代码用另一套 options 读同一文件就会全字段丢失。

**定级理由**：当前无功能失效、无数据丢失，仅在枚举演化时静默变义 → P3（一致性/可维护性）。若未来新增枚举成员，应升级为 P2。

---

### R20-S8-05 · P2 · `ViewMode` / `WidgetSortMode` 无降级转换器，未知值使整份 layout 被隔离（复核确认，延续 R19-S8-04）

**位置**

- `src/DeskBox.Abstractions/Models/WidgetConfig.cs:119` — `public ViewMode ViewMode { get; set; } = ViewMode.Icon;`（无 `[JsonConverter]`）
- `src/DeskBox.Abstractions/Models/WidgetConfig.cs:181` — `public WidgetSortMode SortMode { get; set; } = WidgetSortMode.Name;`（无 `[JsonConverter]`）
- 对照（**正确形态**）：`src/DeskBox.Abstractions/Models/WidgetConfig.cs:328-355` `WidgetScreenBindingModeJsonConverter`、`:357-382` `WidgetKindJsonConverter`，读取侧对未知字符串/未知整数**降级回退而不抛**

**链路**

`widget-layout.json` 中某个 widget 的 `"viewMode": "SomeFutureMode"`（例如降级安装、或从更新版本回滚）→ `WidgetLayoutJsonContext` 反序列化抛 `JsonException` → `WidgetLayoutStore.cs:111-120` `ParseLayoutDocument` 失败 → `ResilientJsonStore` 判为损坏并隔离 → `WidgetLayoutStore.cs:174-187` `DefaultAfterFailure` 返回 `Authoritative = false` → **整份桌面布局（所有 widget 位置/尺寸/分组/拓扑）回退为 legacy seed**，且 `:98 CanWrite` 仍允许写 → 隔离后的默认布局会覆盖用户布局。

**为什么不是 P1**：需要未知枚举值才触发；隔离文件保留（可手工恢复）；且 `Authoritative=false` 会阻止 organizer 规则做删除决策（`:984-986` 的注释）。仍是 P2：一次静默的"全部桌面布局丢失"。

**注意**：本轮确认全仓 `[JsonConverter(...)]` **仅这 5 处**（全部指向 `WidgetScreenBindingMode`/`WidgetKind` 两个转换器），即除这两个枚举外的**所有**落盘枚举（含 `GlanceWidgetData` 的 8 个、`QuickCaptureItem.Type`、`StartupMode`、`HotkeyActivationKind`）都缺降级层。本条的严重性排序（`ViewMode`/`WidgetSortMode` 最高）依据是：它们是**每个 widget 必有**的字段，触发面最宽。

---

### R20-S8-06 · P2 · `MsnWeatherResponse` 裸 `string` + `DescriptionToWmoCode(string)` 不接 `null` → 天气刷新静默失败（复核确认 R19-S8-06 的 MSN 部分，附可达链）

**位置**

- `src/DeskBox/Models/MsnWeatherResponse.cs:60` — `[JsonPropertyName("cap")] public string Cap { get; set; } = string.Empty;`
- 同型：`:63` `PvdrCap`、`:72` `UvDesc`，以及 `Daily`/`Almanac` 子模型中的裸 string（R19 记 18 个）
- `src/DeskBox/Services/WeatherService.cs:463` — `WeatherCodeMapper.MsnDescriptionOrIconToWmoCode(current.Cap, current.Icon)`
- `src/DeskBox/Helpers/WeatherCodeMapper.cs:208` — `public static int MsnDescriptionOrIconToWmoCode(string description, int msnIcon)`
- `src/DeskBox/Helpers/WeatherCodeMapper.cs:130` — `public static int DescriptionToWmoCode(string description)`
- `src/DeskBox/Helpers/WeatherCodeMapper.cs:138` — `string d = description.Trim();` ← **NRE 点**
- 同族第二位点：`src/DeskBox/Services/WeatherService.cs:509-510` `MsnDescriptionOrIconToWmoCode(day.Daily.PvdrCap, ...)`

**可达链（静态）**

MSN 返回 `"cap": null` → `Cap` 的 `= string.Empty` 初始化器被显式 `null` 覆盖 → `WeatherService.cs:462` 的 `current is not null` 守卫**只护 `current` 本身，不护 `Cap`** → `:463` 进入 `MsnDescriptionOrIconToWmoCode` → `:208` → `DescriptionToWmoCode(null)` → `:138` `description.Trim()` → `NullReferenceException` → `WeatherService.cs:398-402` catch-all 记日志并 `return null`。

**后果**：天气组件无数据（静默失败）。`WeatherService.cs:445` 对嵌套集合用了 `?.` 链 + `:446` null 检查，`:461`/`:471` 对 `current` 做了 null 判断，`:494`/`:527` 对 `day.Daily`/`day.Almanac` 做了 null 判断 —— **唯独裸 `string` 成员没有**，说明 R19-S8-06 指出的"wire 模型 string 无 null 归一"仍是活缺陷。

**为什么是 P2**：需要第三方 API 返回 `null` 字段（非本地可控），后果是降级（无天气）而非崩溃（`FetchFromSourceAsync` 兜住）。若 `ConvertMsnToWeatherData` 被别处直接调用且无 catch，则为 P1 —— 本轮只找到 `:452` 一个调用点，故定 P2。

**同族但已排除**：`AppUpdateManifest` 的 11 个裸 string 已被消费侧 `AppUpdateService.cs:745-755` / `:795-801` 用 `IsNullOrWhiteSpace` + `Uri.TryCreate` 兜住（仅 `Sha256` 未校验），见 §4.2。

---

### R20-S8-07 · P3 · `WidgetLayoutSettingsSlice.CopyFrom` 逐属性赋值导致集合引用共享（复核确认，延续 R19-S8-07）

**位置**

- `src/DeskBox/Models/WidgetLayoutSettingsSlice.cs:101-120` — `internal void CopyFrom(WidgetLayoutSettingsSlice other)` 逐属性赋值
- 典型行：`src/DeskBox/Models/WidgetLayoutSettingsSlice.cs:105` — `FeatureWidgetEnabledStates = other.FeatureWidgetEnabledStates;`（同理 `:12` Widgets、`:22` WidgetGroups、`:29` WidgetTopologyLayouts、`:73` DeletedWidgetIds）
- 调用点：`src/DeskBox/Services/SettingsService.cs:970`（加载合并 `_settings.WidgetLayout.CopyFrom(layoutResult.Data)`）、`src/DeskBox/Services/SettingsService.cs:1041`（catch-all 恢复路径）

**影响**

`CopyFrom` 之后，`AppSettings.WidgetLayout` 与 `WidgetLayoutLoadResult.Data` **共享同一批 List/Dictionary 实例**。任何在 settings 侧做的原地修改（`WidgetGroupSettings.cs:73-75` 的 `??=`、`:138` `candidate.MemberIds = normalizedMembers`、`:86` `Remove(key)`）都会同时改动 `layoutResult.Data`；而 `WidgetLayoutStore.SaveCheckedAsync` 的 `RevertLastCommit`（`:246-255`）语义依赖"已提交快照 vs 当前状态"的独立性。当前未观测到具体故障路径，但这是**可写共享状态**，属典型隐性耦合。

**定级**：P3（无已证故障，架构隐患）。

---

### R20-S8-08 · P3 · `WidgetConfig` 的三个集合属性对显式 `null` 无归一，且 `NormalizeStructure` 不覆盖（复核确认，延续 R19-S8-08 的 `FileAddedAtByPath` 部分）

**位置**

- `src/DeskBox.Abstractions/Models/WidgetConfig.cs:164` — `public Dictionary<string, string> Metadata { get; set; } = [];`
- `src/DeskBox.Abstractions/Models/WidgetConfig.cs:187` — `public List<WidgetItemConfig> Items { get; set; } = [];`
- `src/DeskBox.Abstractions/Models/WidgetConfig.cs:190` — `public Dictionary<string, DateTimeOffset> FileAddedAtByPath { get; set; } = [];`
- 已有防护（只覆盖 `Metadata`）：`src/DeskBox/Services/SettingsService.cs:2841` — `widget.Metadata ??= [];`（在 `NormalizeWidgetContentSettings` 内）
- 缺口：`src/DeskBox/Services/WidgetLayoutStore.cs:279-308` `NormalizeStructure` **只修 5 个顶层列表**（`FeatureWidgetEnabledStates`、`Widgets`、`WidgetGroups`、`WidgetTopologyLayouts`、`DeletedWidgetIds`），不进入 widget 元素，也不修 `Items`/`FileAddedAtByPath`

**影响**

`widget-layout.json` 中某 widget 的 `"items": null` 或 `"fileAddedAtByPath": null` → 该集合为 `null` → 任何 `foreach`/`TryGetValue`/索引访问抛 NRE。因为 `NormalizeStructure` 不做元素级修复，这个 null 会被**原样带进内存**并可能被下一次 save 写回（`NeedsPersist` 为 false 时甚至不修）。

**定级**：P3。理由：`Metadata` 已有 `??=`（说明主路径被覆盖），`Items`/`FileAddedAtByPath` 的实际消费点未逐一验证（本轮未读 `FileWidgetContent` 全链），故按"健壮性缺口"而非"已证失效"定级。

---

### R20-S8-09 · P3 · `schemaVersion` 探测硬编码 camelCase 且大小写敏感，PascalCase 文件会被当作 v0 重放全部 15 步迁移（新）

**位置**

- `src/DeskBox/Services/SettingsService.cs:1070-1094` — `DeserializeSettingsDocument`：`JsonDocument.Parse(json)` 后 `TryGetProperty("schemaVersion", out _)`，未命中则 `settings.SchemaVersion = 0`
- `src/DeskBox/Models/AppSettings.cs:31` — `public int SchemaVersion { get; set; } = 1;`（构造函数默认 1）
- `src/DeskBox/Services/SettingsMigrationService.cs:23` — `public const int CurrentSchemaVersion = 15;`
- `src/DeskBox/Services/SettingsMigrationService.cs:77` — `if (settings.SchemaVersion >= CurrentSchemaVersion) return (settings, false);`

**影响**

`SettingsJsonContext`（`SettingsService.cs:39-47`）用 `JsonNamingPolicy.CamelCase` 写出，正常路径下文件里一定是 `"schemaVersion"`。但以下情形会让探测失败并**把已迁移的文件当 v0 重放 15 步**：

- 用户/外部工具手改或重新序列化（PascalCase、或写成 `"SchemaVersion"`）；
- 未来某次重构改动命名策略（此时写入端与探测端会同时不一致，属自伤）；
- 第三方备份工具重排 JSON 键名大小写。

由于迁移链被设计为 copy-on-write 且每步失败即整体丢弃（`SettingsMigrationService.cs:98-135`），最坏后果是**迁移重复执行**（若某步不幂等，例如 `Migration_0_To_1` 的 `WidgetCompactSettingsVersion` 钳制，则可能把用户已调整的值再改一次）。本轮未逐条验证 15 个迁移的幂等性。

**定级**：P3（需非正常文件形态；后果可能不可逆但概率低）。

**建议**：改为大小写不敏感探测（`TryGetProperty` 逐项 `Equals(..., OrdinalIgnoreCase)`），或直接依赖"反序列化后 `SchemaVersion == 1` 且文件中不存在任何 schemaVersion 键"的双条件。

---

### R20-S8-10 · P3 · settings 写盘 `stream.Flush()` 缺 `flushToDisk: true`，与 layout 写入不一致（复核确认 DEF-139 同族，settings 侧位点）

**位置**

- `src/DeskBox/Services/SettingsService.cs:1425` — `stream.Flush();`（`WriteSettingsTempFileAsync` 结尾，无 `flushToDisk` 参数）
- 对照（**正确形态**）：`src/DeskBox/Services/WidgetLayoutStore.cs:262-271` `WriteSeedTempFileAsync` 用 `stream.Flush(flushToDisk: true)`

**影响**

`Flush()` 只把托管缓冲刷到 OS 缓存，不保证落盘。断电/蓝屏窗口内，`settings.json` 的临时文件可能为 0 字节或截断，随后被 `ResilientJsonStore` 提升为 primary → 下次启动反序列化失败 → 隔离 + 回默认。同一份代码库里的 layout 写入已经用 `flushToDisk: true`，说明这是**遗漏而非设计选择**。

**定级**：P3（需要断电级事件；且 `ResilientJsonStore` 会保留 backup 副本）。

---

### R20-S8-11 · P3 · `WriteSettingsTempFileAsync` 注释"11 wire keys"与实际 15 个 layout 属性不符（新，可维护性）

**位置**

- `src/DeskBox/Services/SettingsService.cs:1394` — 注释声明剥离 "11 wire keys"
- `src/DeskBox/Models/WidgetLayoutSettingsSlice.cs` — 实有 **15** 个属性（`:12`/`:15`/`:22`/`:29`/`:32`/`:38`/`:44`/`:49-50`/`:56`/`:62`/`:69-70`/`:73`/`:80`/`:87`/`:93`）
- 实际键集来源：`src/DeskBox/Services/WidgetLayoutStore.cs:128-134` `SettingsWireKeys`（运行时反射式取自序列化结果，**不会**因注释过时而漏删）

**影响**

剥离逻辑本身是**正确的**（键集从 `JsonSerializer.SerializeToNode(new WidgetLayoutSettingsSlice(), ...)` 动态求得，天然跟随属性增减）。风险在于注释与实现不符会误导后续维护者：若有人据注释手写 11 个键名做白名单，就会漏删 4 个 layout 键，导致 layout 数据同时存在于两个文件、且 `settings.json` 的副本永不更新（脏读面）。

**定级**：P3（可维护性）。

---

### R20-S8-12 · P3 · `MsnWeatherResponse`/`WeatherData` 的并行数组契约无长度/一致性校验（新，契约不变量）

**位置**

- `src/DeskBox/Models/WeatherData.cs:75`/`:78`/`:81`/`:84`/`:87`/`:90`/`:93`/`:96` — `WeatherDaily` 的 8 个并行 `List`（`Time`/`WeatherCode`/`TemperatureMax`/`TemperatureMin`/`PrecipitationProbabilityMax`/`Sunrise`/`Sunset`/`UvIndexMax`），全部 `= []` 无 null 防护
- `src/DeskBox/Models/WeatherData.cs:102`/`:105`/`:108`/`:111` — `WeatherHourly` 的 4 个并行 `List`
- 生产侧写入：`src/DeskBox/Services/WeatherService.cs:508-548`（MSN 路径，逐项 `Add`，`day.Daily is null` 时 `continue` —— 若 `continue` 发生在部分 `Add` 之后即破坏等长性，当前顺序保证 `:494` 的 `continue` 在所有 `Add` 之前，故实际等长）
- 消费侧守卫：`src/DeskBox/ViewModels/WeatherWidgetViewModel.DataProcessing.cs:454`（`Math.Min(daily.Time.Count, 7)`）、`:460`/`:472-474`（逐项 `i < X.Count`）、`:551`/`:559`（hourly）、`:649`（`for (i < daily.Time.Count)`）

**影响**

1. **等长性无契约**：8 个数组靠"约定"等长，没有任何 `Debug.Assert`/归一化/校验。任何未来在 `:494` 之后插入 `Add` 的分支（例如"跳过无 UV 的日"）都会静默产生错位数据 —— 温度显示成前一天的。
2. **`daily.Time` 为 null 时 NRE**：`DataProcessing.cs:454` `daily.Time.Count` 与 `:649` `daily.Time.Count` 没有 null 守卫（其余访问都有 `i < X.Count`，但 `X` 本身为 null 仍炸）。缓存文件（`WeatherCacheState` → `WeatherJsonContext`）中 `"time": null` 即可触发。

**定级**：P3。理由：消费侧已有逐项长度守卫，实际错位面很窄；null 列表需要缓存文件被破坏。

---

## 3. 观察项（不立案，但值得记录）

- **O-1 · `FeatureWidgetEnabledStates` 三处独立修复，语义分散。** `WidgetLayoutStore.cs:282-284`（layout 文件侧 `is null` → `[]`）、`FeatureWidgetSettings.cs:95`（`??= []`）、`SettingsMigrationService.cs:201`（`??= []`）。三处都在修同一个属性，说明没有单一 owner；新增读取路径容易漏掉。
- **O-2 · `DesktopOrganizationHistoryStore.Normalize` 的 `changed` 标志不覆盖 `??=` 修复。** `DesktopOrganizationHistoryStore.cs:162` 只在 `Id` 缺失时置 `true`，`:165-174` 的 `??=` 不置 → `:86 if (normalized) SaveCheckedAsync()` 不写回，落盘形态长期非合约。属 R20-S8-02 的同文件机制缺陷。
- **O-3 · R19-S8-05（恢复默认时盖 `SchemaVersion` 为当前值）本轮判定为「设计意图」而非缺陷。** `SettingsService.cs:1025-1029` 的注释明确写明：恢复默认档"already contains current-shaped defaults, so it must be stamped current exactly like the missing-file path is — leaving it at version 1 would replay historical migrations over the user's redone choices"。且 `:1020` 的 `.recovered-` 副本保留了原始 `schemaVersion`，用户手工回滚后仍会正确迁移。故**不再立案**，仅保留此说明以免下一轮重复提出。
- **O-4 · `WidgetMetadataJsonContext` 是全仓唯一 PascalCase 落盘的上下文。** `WidgetFileStackSettings.cs:7-15` 只有 `GenerationMode = Metadata`，无 `PropertyNamingPolicy`。自洽，但破坏"全仓 camelCase"的一致性预期（已并入 R20-S8-04 的影响描述）。
- **O-5 · `AppSettings` 的 260 个门面属性全部是 `get => Slice.X; set => Slice.X = value;`，无任何归一。** 这本身**不是缺陷**（归一集中在 `SettingsService` 的 11 个 `Normalize*`），但它把"null 归一"的全部责任压到加载/保存两条路径上 —— 任何绕过 `Normalize*` 的新入口（例如未来的导入功能、测试 seam）都会直接把 `null` 灌进非可空属性。`CoreSettingsSlice.cs` 全 123 行无一 setter 归一，`"theme": null` 会把 `Theme` 置 `null`，下游 `string.Equals(Theme, ...)` 系列全部静默走默认分支。
- **O-6 · `WidgetLayoutSettingsSlice` 的 15 个属性全部有字面量默认值，但 `WidgetLayoutStore.NormalizeStructure` 只修 5 个集合。** `ActiveWidgetTopologyKey`/`WidgetDefaultBoundScreenId` 是 `string?`，为 null 合法；`WidgetGroupDefaultNavigationStyle`/`WidgetNewPlacementTarget`/`WidgetDisplayDisconnectBehavior` 是**非可空 string**，显式 `null` 后不会被 `NormalizeStructure` 修复 —— 是否有下游 NRE 取决于各 `Normalize*`（`WidgetGroupSettings.cs:76-94` 会归一 style/titleDisplayMode）。置信度中。
- **O-7 · `DeserializeSettingsDocument` 的 `catch (JsonException)` 只包住二次 `JsonDocument.Parse`。** `SettingsService.cs:1070-1094`：若第一次 `JsonSerializer.Deserialize` 抛 `NotSupportedException`（源生成缺类型）或 `InvalidOperationException`，不会被这个方法捕获，而是冒泡到 `:1011` catch-all → 回默认。当前 40 个上下文覆盖完整，实际不可达。

---

## 4. 契约与架构隐患 + 已排除候选

### 4.1 架构隐患（非缺陷，供 Round 21 参考）

- **H-1 · "wire 模型 + 归一化服务"两段式没有不变量归属。** DTO 层只声明 `= []` / `= ""` 的默认值，真正的契约（元素非 null、集合非 null、枚举可降级、并行数组等长）全部由 `SettingsService` 的 11 个 `Normalize*` + 各 store 的 `Normalize` 承担。结果是：**同一个不变量在不同 store 里有不同实现**（`WidgetGroupSettings.cs:73-75` 修列表、`TodoWidgetStore.cs:227` 修元素、`DesktopOrganizationHistoryStore.cs:173` 修列表但 `:175` 不修元素）。本轮 3 条 P2 全部源于此。
  - 建议方向（不在本段实施）：给落盘 DTO 加一个统一的 `IValidatableWireModel`（`Normalize()` 幂等），由 `ResilientJsonStore` 在回调**内部**调用，使异常仍能被隔离机制兜住。
- **H-2 · `ResilientJsonStore` 的隔离边界与"回调外归一"错配。** 隔离机制保护的是"回调抛异常"，但 `DesktopOrganizationHistoryStore.cs:85`、`WidgetLayoutStore.cs:158-172` 等把 `Normalize` 放在回调外。凡放在外面的校验，失败后果从"该文件隔离"升级为"整份 settings 回默认"。
- **H-3 · `AppSettings.SchemaVersion` 是全局单点，但落盘被拆成两个文件。** `settings.json` 有 `schemaVersion`（0-15），`widget-layout.json` 有自己的 `SchemaVersion`（1），两者独立演进且**没有交叉校验**。`WidgetLayoutStore.cs:98` 的 `CanWrite` 只保护 layout 侧；`SettingsService.cs:868-876` 只保护 settings 侧。若 layout 降级而 settings 升级，会出现"一半可写一半不可写"的混合态（`:1268` 的 `stripLayoutKeys` 条件正是为这个混合态写的）。

### 4.2 已排除候选（附推翻依据）

| # | 候选（来自 R19 或本轮初判） | 结论 | 推翻依据 |
|---|---|---|---|
| X-1 | 13 个 `[JsonIgnore]` 切片存在"永不落盘"的属性（门面漏转发） | **推翻** | 脚本比对 `src/DeskBox/Models/*SettingsSlice.cs` 的 public 属性名与 `AppSettings.cs` 属性名：`facade count = 260`，`MISSING-FACADE` 为空集。13 个切片 + `SchemaVersion` 之外的 246 个 wire 属性全部有门面转发。 |
| X-2 | `AppUpdateManifest.Summary`/`ReleaseNotes` 对显式 JSON `null` 无防护（R18-S8-06） | **推翻（已修，确认彻底）** | `src/DeskBox/Models/AppUpdateManifest.cs:32-36` `Summary { get => _summary; set => _summary = value ?? []; }`、`:46-50` `ReleaseNotes` 同构，`:24`/`:38` 后备字段 `= []`。注释显式写明 "explicit JSON null normalizes to an empty dictionary"。`HasReleaseNotes`（`:161`）因此不可能 NRE。 |
| X-3 | `AppUpdateManifest` 的 11 个裸 `string` 会 NRE | **大部分推翻** | 消费侧 `src/DeskBox/Services/AppUpdateService.cs:745-755` `IsManifestUsable` 用 `IsNullOrWhiteSpace(Version)` + `Uri.TryCreate(DownloadUrl)` + `IsTrustedInstallerDownloadUri`；`:795-801` `IsContentManifestUsable` 用 `IsNullOrWhiteSpace(Version) && manifest.HasReleaseNotesOrUrl`。**残余**：`Sha256`/`Arm64Sha256` 在该路径未被 null 校验（若下游做 `Sha256.StartsWith` 则仍可 NRE）—— 已降为 R20-S8-06 的附注，不单独立案。 |
| X-4 | `WidgetKind`/`WidgetScreenBindingMode` 未知值会抛异常 | **推翻** | `src/DeskBox.Abstractions/Models/WidgetConfig.cs:328-355`/`:357-382` 两个转换器在读取侧对未知字符串/未知整数**降级回退**。全仓 `[JsonConverter(...)]` 仅 5 处（`WidgetGroupConfig.cs:53`、`WidgetTopologyLayoutModels.cs:68`、`WidgetConfig.cs:83`/`:115`/`:269`），均指向这两个转换器。 |
| X-5 | 反射序列化残留 / AOT 不友好 | **推翻** | 全仓 `new JsonSerializerOptions(` = 0 处；40 处 `JsonSerializerContext` 覆盖所有 `Serialize`/`Deserialize` 调用点；`AppUpdateService.cs:1250-1258`、`WeatherService.cs:621-632`、`WidgetLayoutStore.cs:8-21`、`SettingsService.cs:39-47` 全部 `GenerationMode = Metadata` 源生成。 |
| X-6 | 备份归档的 schema 版本闸缺失（旧/新归档混读） | **推翻** | `src/DeskBox/Services/DeskBoxDataBackupService.cs:18` `BackupSchemaVersion = 2`、`:22` `MinimumSupportedBackupSchemaVersion = 1`、`:1937-1941` `if (manifest.SchemaVersion < MinimumSupportedBackupSchemaVersion \|\| manifest.SchemaVersion > BackupSchemaVersion) throw ...("Unsupported DeskBox backup schema version")`；`src/DeskBox/Services/RecoverySnapshotPeek.cs:61-73` 对 `SettingsSchemaVersion`/`BackupSchemaVersion` 双向边界拒绝（`RejectUnreadable`/`RejectSchemaNewer`）。版本闸是**严格 fail-closed**。 |
| X-7 | `settings.json` 的 `"widgets": null`（整列表 null）会导致 NRE | **推翻（但 `[null]` 仍炸，见 R20-S8-01）** | `src/DeskBox/Services/WidgetGroupSettings.cs:73` `settings.Widgets ??= [];` 在 `:2811` 先于 `:2821` 执行；同处 `:74`/`:75` 也修 `WidgetGroups`/`DeletedWidgetIds`。因此**列表为 null 安全，元素为 null 不安全** —— 这个区分必须写清楚，否则下一轮会把 null 列表误报为 P1。 |
| X-8 | `FeatureWidgetEnabledStates` 为 null 会导致 NRE | **推翻** | 三处独立修复：`WidgetLayoutStore.cs:282-284`、`FeatureWidgetSettings.cs:95`、`SettingsMigrationService.cs:201`。 |
| X-9 | R19-S8-05（恢复默认盖 `SchemaVersion`）是缺陷 | **推翻（设计意图）** | `SettingsService.cs:1025-1029` 注释给出理由（见 O-3）；`:1020` 的 `.recovered-` 副本保留原版本号，手工回滚后可正确重放迁移。 |
| X-10 | `WidgetLayoutDocument.Layout` 为 `null` 会导致 NRE | **推翻** | `WidgetLayoutStore.cs:111-120` `ParseLayoutDocument` 对 `document?.Layout is { }` 不成立即 `throw new InvalidDataException("widget-layout.json is structurally empty.")`，属 fail-closed 的**正确**形态。 |

---

## 5. 统计

### 5.1 立案分布

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 5 | R20-S8-01、02、03、05、06 |
| P3 | 7 | R20-S8-04、07、08、09、10、11、12 |
| **合计** | **12** | |

### 5.2 按性质分类

| 性质 | 数量 | 编号 |
|---|---|---|
| 集合/元素级 null 无防护（含集合归一缺失） | 4 | 01、02、03、08 |
| 枚举 wire 契约（无降级转换器 / 整数落盘） | 2 | 04、05 |
| 裸 `string` 无 null 归一（含下游 NRE） | 1 | 06 |
| 契约不变量缺失（并行数组等长/null） | 1 | 12 |
| 版本与迁移字段语义 | 1 | 09 |
| 持久化耐久性（flush） | 1 | 10 |
| 引用共享 / 可写共享状态 | 1 | 07 |
| 注释与实现不一致（可维护性） | 1 | 11 |

### 5.3 与历史轮次的关系

| 关系 | 数量 | 编号 |
|---|---|---|
| 复核确认（延续 R19，未修且认同） | 5 | 01（R19-S8-01）、05（R19-S8-04）、06（R19-S8-06）、07（R19-S8-07）、08（R19-S8-08） |
| 同族新位点（R19-S8-11 元素级 null 未统一） | 2 | 02、03 |
| 全新发现 | 5 | 04、09、10（DEF-139 同族新位点）、11、12 |
| 疑似回归 | **0** | 本轮未发现"已修仍存在"的项 |
| 撤销/推翻 | 1 | R19-S8-05（→ O-3 + X-9） |

### 5.4 缺陷密度参考

- Models + Contracts + Abstractions 合计约 **8100 行**（Models 6468 + WidgetConfig 383 + Contracts 抽样），立案 12 条 ≈ **1.5 条 / 1000 行**。
- 12 条中 **0 条**落在 `Contracts/`（该目录只有常量与归一化器，无可序列化 DTO，且归一化器形态正确：`CapsuleOptionKinds.cs:154-160` 等 `Normalize*` 均为"未知值 → 安全默认"）。
- 12 条中 **7 条**落在 `Services/`（序列化上下文与归一化服务），说明本段的真实风险面**不在 Models 定义，而在 Models 与 Services 的交接处**。

---

## 6. 复核命令（全部静态，只读）

```powershell
# 6.1 复核 R20-S8-01：settings.Widgets 元素级 null 的三个解引用点
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\SettingsService.cs' -Pattern 'settings\.Widgets\.RemoveAll|foreach \(var widget in settings\.Widgets\)'
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\WidgetGroupSettings.cs' -Pattern 'settings\.Widgets \?\?=|settings\.Widgets\.FirstOrDefault'
# 期望：SettingsService.cs:2821 / :2827 存在；WidgetGroupSettings.cs:73 只修列表

# 6.2 复核 R20-S8-02：Normalize 在反序列化回调之外
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\DesktopOrganizationHistoryStore.cs' -Pattern 'Normalize|foreach \(OrganizationHistoryItem'

# 6.3 复核 R20-S8-03：RecoveryJournal 集合属性无 setter 归一
Select-String -Path 'E:\DeskBox\src\DeskBox\Models\DesktopOrganizationModels.cs' -Pattern 'List<DesktopOrganizationRecoveryItem>|List<string> CreatedWidgetIds'
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\DesktopOrganizationTransaction.Restore.cs' -Pattern 'journal\.Items'

# 6.4 复核 R20-S8-04：缺 UseStringEnumConverter 的上下文
Get-ChildItem -Recurse 'E:\DeskBox\src\DeskBox' -Filter *.cs |
  ForEach-Object { $t = Get-Content $_.FullName -Raw
    if ($t -match 'JsonSerializerContext' -and $t -notmatch 'UseStringEnumConverter') { $_.FullName } }

# 6.5 复核 R20-S8-05：无降级转换器的落盘枚举
Select-String -Path 'E:\DeskBox\src\DeskBox.Abstractions\Models\WidgetConfig.cs' -Pattern 'ViewMode ViewMode|WidgetSortMode SortMode|JsonConverter'

# 6.6 复核 R20-S8-06：裸 string → DescriptionToWmoCode 的 NRE 链
Select-String -Path 'E:\DeskBox\src\DeskBox\Models\MsnWeatherResponse.cs' -Pattern 'public string'
Select-String -Path 'E:\DeskBox\src\DeskBox\Helpers\WeatherCodeMapper.cs' -Pattern 'DescriptionToWmoCode|description\.Trim'
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\WeatherService.cs' -Pattern 'MsnDescriptionOrIconToWmoCode'

# 6.7 复核 R20-S8-07：CopyFrom 引用共享
Select-String -Path 'E:\DeskBox\src\DeskBox\Models\WidgetLayoutSettingsSlice.cs' -Pattern '= other\.'
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\SettingsService.cs' -Pattern 'WidgetLayout\.CopyFrom'

# 6.8 复核 R20-S8-09：schemaVersion 探测
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\SettingsService.cs' -Pattern 'TryGetProperty\("schemaVersion"'

# 6.9 复核 R20-S8-10：flush 语义差异
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\SettingsService.cs' -Pattern 'stream\.Flush'
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\WidgetLayoutStore.cs' -Pattern 'Flush\(flushToDisk'

# 6.10 复核 R20-S8-11：注释 11 vs 实际 15
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\SettingsService.cs' -Pattern '11 wire keys'
(Select-String -Path 'E:\DeskBox\src\DeskBox\Models\WidgetLayoutSettingsSlice.cs' -Pattern 'public .* \{ get; set; \}').Count   # 期望 15

# 6.11 复核 §4.2 X-1：门面覆盖（无 MISSING-FACADE）
$facade = (Select-String -Path 'E:\DeskBox\src\DeskBox\Models\AppSettings.cs' -Pattern 'public .* \{ get =>|public .* \{ get;').Count
$facade   # 期望 260

# 6.12 复核 §4.2 X-2：AppUpdateManifest 集合 null 归一
Select-String -Path 'E:\DeskBox\src\DeskBox\Models\AppUpdateManifest.cs' -Pattern 'value \?\? \[\]'

# 6.13 复核 §4.2 X-6：备份归档 schema 闸
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\DeskBoxDataBackupService.cs' -Pattern 'MinimumSupportedBackupSchemaVersion|Unsupported DeskBox backup schema version'
```

---

## 7. 自评

### 7.1 置信度

| 条目 | 置信度 | 依据 |
|---|---|---|
| R20-S8-01 | **高** | 三个解引用点全部逐行读过（`SettingsService.cs:2821`/`:2827`、`WidgetGroupSettings.cs:98`/`:167`）；`:935` 早于 `:966-992` 的调用顺序逐行确认；`WidgetGroupSettings.cs:73` 的列表修复也逐行确认，因此"null 列表安全 / null 元素不安全"的边界是实证的。 |
| R20-S8-02 | **高** | `Normalize` 的调用位置（`:85`）与 `foreach`（`:175`）逐行读过；`SettingsService.cs:998` 在 `try` 内、`:1011` catch-all 逐行确认。 |
| R20-S8-03 | **中高** | 模型属性（`:247`/`:249`）与消费侧 `journal.Items.*` 由 R19 同族取证 + 本轮定点 grep 确认；未逐行读 `DesktopOrganizationTransaction.Restore.cs` 全文，"半恢复状态"的具体表现是推断（已标注）。 |
| R20-S8-04 | **高（现象）/ 中（影响面）** | 上下文选项逐字读过；受影响枚举成员 `SourceScope` 确认。`PomodoroSettingsStore`/`ScreenshotSettingsStore`/`SyncJsonContext` 是否真的含枚举字段**未逐一确认**（已在 §1.4 声明）。 |
| R20-S8-05 | **高** | `WidgetConfig.cs` 全文 383 行精读；转换器实现与"降级回退"行为逐行确认；`ParseLayoutDocument` 的 fail-closed 与 `DefaultAfterFailure` 的 `Authoritative=false` 逐行确认。 |
| R20-S8-06 | **高** | NRE 链 4 个环节（`MsnWeatherResponse.cs:60` → `WeatherService.cs:463` → `WeatherCodeMapper.cs:208` → `:130`/`:138`）全部逐行读过；`:398-402` 的 catch-all 逐行确认；`:452` 是唯一调用点（grep 全仓）。 |
| R20-S8-07 | **中高** | `CopyFrom` 逐行读过、两个调用点确认；"具体故障路径"未找到（诚实标注为架构隐患）。 |
| R20-S8-08 | **中** | `WidgetConfig.cs` 三个属性确认；`Metadata ??= []` 确认；`Items`/`FileAddedAtByPath` 的实际消费点**未读**（`FileWidgetContent` 全链未覆盖），故定 P3。 |
| R20-S8-09 | **高（机制）/ 低（后果）** | 探测逻辑逐行读过；"15 步迁移幂等性"未验证（已在 §1.4 声明）。 |
| R20-S8-10 | **高** | 两处 `Flush` 调用逐行对照。 |
| R20-S8-11 | **高** | 注释与 15 个属性直接对照；`SettingsWireKeys` 的动态求值方式逐行确认。 |
| R20-S8-12 | **高（形态）/ 中（可达性）** | 并行数组与消费侧守卫逐行读过；"未来插入 `Add` 会错位"是推断（已标注）。 |

### 7.2 本段的局限

1. **未运行任何东西**。所有"会抛 NRE""会回默认"的结论都是**静态链路推断**，未用构造的坏 JSON 实测。铁律禁止运行，故这一层验证留给 Lead 的复核批。
2. **Models 有 58 个文件只做了签名/注解抽样**（`WidgetShellSettingsSlice` 325 行、`SearchModels` 314 行等）。若这些切片内部存在 `[JsonIgnore]` 与 wire 属性同名冲突、或 `init`-only 集合与 `required` 的组合问题，本轮不会发现。R19 的 260 属性比对脚本覆盖了"缺门面/重名/类型漂移"，但覆盖不了**语义**（例如某属性名为 `Foo` 而实际 wire 键被 `[JsonPropertyName]` 改成别的）。
3. **`DeskBoxDataBackupService.cs`（3800+ 行）与 `SettingsService.cs`（3827 行）只读了关键区段**。归档逐字段兼容性、settings 保存链的锁序问题（ROUND-19 §7 列为待补空白）本轮**未覆盖**。
4. **`Contracts/` 的 26 个文件只抽样**，但抽样结论一致：该目录只有 `const`/`Normalize*` 静态方法，无可序列化 DTO，且归一化器形态正确（未知值 → 安全默认）。因此"契约不变量缺失"在本目录**不成立**，风险全部在 Models/Services 交接处。
5. **级别校准对齐 Lead**：R19-S8-01 被 Lead 从 P1 降为 P2，本轮 R20-S8-01 沿用 P2 而非按"崩溃必现"升 P1 —— 因为触发需文件内容异常、且有 `.recovered-` 取证副本兜底。若 Lead 认为"遗留 layout 键仍能炸加载"应升 P1，我接受上调。

### 7.3 给 Lead 的三条优先复核建议

1. **R20-S8-01** —— 唯一一条"证据比 R19 更强"的复核确认项。建议重点看 `SettingsService.cs:935` 与 `:966-992` 的先后顺序：如果这条成立，R19-S8-01 的整改（只加取证副本）实际上**没有降低任何触发面**，而且新证了"遗留 `widgets` 键永久无法被剥离"的循环面。
2. **R20-S8-06** —— 唯一一条"完整可达 NRE 链"的新证据（4 环节全部逐行）。建议重点看 `WeatherCodeMapper.cs:130` 的签名：只要它仍是 `string` 而非 `string?`，`MsnWeatherResponse` 的 18 个裸 string 就至少有一个是活的。
3. **R20-S8-02** —— 新位点，且揭示了 `ResilientJsonStore` 隔离边界与"回调外归一"的系统性错配（H-2）。这条不修，Round 21 大概率还会在别的 store 上发现同族位点。
