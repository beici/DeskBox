# Round 21 · S8 段：Models 与序列化契约专项审查报告

- 审查范围：`src/DeskBox/Models/`（全量）、`src/DeskBox/Contracts/`、`src/DeskBox.Abstractions/`、`Services/*JsonContext*.cs` 源生成上下文、`docs/architecture/*native-abi*.md` 与代码一致性
- 审查方式：**纯静态**（`read` / `Select-String` / `Get-Content` / `Get-ChildItem`），未构建、未运行、未修改任何源码
- 审查日期：2026-10-27
- 历史基线：R20-S8（12 条，其中 R20-S8-01/02/03/06 已修或撤回，R20-S8-05 记录不修）

---

## §0 摘要

本轮 S8 段新立案 **3 条**：P2 × 2、P3 × 1，无 P0/P1。

核心结论有两条，都属于「**版本降级时的数据保全契约**」而不是「单个字段写错」：

1. **`settings.json` 的新版本只读不变量，恰好在最需要它的那条路径上不可达。** 只读判定（`_settingsSchemaNewerThanBuild` / `_loadedDiskSchemaVersion`）依赖「模型成功绑定」；一旦新版本文档反序列化抛异常，`loadedFromDisk` 变成 `false`，只读位被置 0，随后默认值直接覆盖磁盘上更新版本的 profile —— 而这正是 `SettingsService.cs:863-867` 注释里声明要防的事。
2. **`quick-capture.json` 与 glance preferences 无条件把 `Version` 回写成当前值**，与 `todo.json` 的 `Math.Max` 保全写法相反。降级（或从新版本云备份恢复）后，本构建不认识的字段会在下一次保存时被静默抹掉，且版本号被改小，新版本再也无法检测到需要重新迁移。

第 3 条是文档漂移：`shortcut-native-abi-v2.md` 仍把「当前」能力掩码写成 63、导出列 7 个，与 `lib.rs`（511）和 `deskbox_native.h`（10 个导出）不一致。

**最有价值的是反向求证的结果**：本轮最自然的初始假设「显式 JSON `null` 会让 `= []` / `= "..."` 初始化器失效，导致整份文档被打回默认」**已被推翻** —— R20-S8-01 的修复把 `??=` 下沉到 `WidgetGroupSettings.Normalize`，恰好也覆盖了「整个数组为 null」这一向量；字符串侧则普遍经过 `string?` 容错归一化。详见 §4 已排除候选 1。

---

## §1 覆盖

### 1.1 计数

| 目录 | 文件数 | 行数 |
| --- | --- | --- |
| `src/DeskBox/Models/` | 70 | 6 468 |
| `src/DeskBox/Contracts/` | 26 | 2 557 |
| `src/DeskBox.Abstractions/` | 11 | 812 |
| `docs/architecture/` | 93 | 16 045 |
| 源生成序列化上下文（`*JsonContext`） | 36（+ 9 个 `App.Aot*` 冒烟专用） | — |

> `docs/architecture/` 下有两个文件名以 `[` 开头（`[重要勿删]widget_zorder_lifecycle.md`、`[重要勿删]file_drag_stack_contract.md`），`Get-Content`/`Get-ChildItem -Path` 会把 `[...]` 当通配符而报「路径不存在」，必须用 `-LiteralPath`。这是工具链陷阱，不是产品缺陷，记录于 §3-6。

### 1.2 逐文件通读

重点深读（本轮逐行）：

- `Models/AppSettings.cs`（833 行）—— 门面结构 + 切片委托，全量核对属性覆盖（245 个门面属性 ↔ 245 个切片属性，0 缺口）
- `Models/CoreSettingsSlice.cs`、`FileWidgetSettingsSlice.cs`、`PerformanceSettingsSlice.cs`、`QuickCaptureSettingsSlice.cs`、`WidgetLayoutSettingsSlice.cs`、`CloudBackupSettingsSlice.cs`、`MusicSettingsSlice.cs`、`PomodoroWidgetSettings.cs`、`ScreenshotSettings.cs`、`DesktopOrganizationSettingsSlice.cs`、`TodoWidgetSettingsSlice.cs`、`WeatherSettingsSlice.cs`
- `Models/AppUpdateManifest.cs`、`MsnWeatherResponse.cs`、`WeatherData.cs`、`DesktopOrganizationModels.cs`（327 行）、`WidgetConfig.cs`、`WidgetTopologyLayoutModels.cs`、`WidgetGroupConfig.cs`、`TodoItem.cs` / `TodoRecurrence.cs` / `TodoAttachment.cs` / `TodoStep.cs`、`QuickCaptureStoreData.cs`、`RecoveryJournal`、`GlobalHotkeyGesture.cs` / `StartupMode`
- `Services/SettingsService.cs`（3 831 行）的加载/迁移/归一化/保存链路（:780–:1250、:2800–:3270、:3760–:3803）
- `Services/WidgetLayoutStore.cs`、`Services/WidgetGroupSettings.cs`、`Services/FeatureWidgetSettings.cs`、`Services/WidgetTopologyLayoutService.cs`、`Services/ResilientJsonStore.cs`、`Services/QuickCaptureStore.cs`、`Services/GlanceWidgetStore.cs`、`Services/TodoWidgetStore.cs`
- 36 个 `JsonSerializerContext` 的 `JsonSourceGenerationOptions` 全量比对（命名策略 / 枚举策略 / IgnoreCondition）

### 1.3 模式扫描（Models + Contracts + Abstractions）

| 模式 | 命中 | 备注 |
| --- | --- | --- |
| `[JsonIgnore]` | 21 | 含 1 处切片门面（`AppSettings.Core` 等） |
| `[JsonIgnore(Condition` | 46 | 全部为 `WhenWritingNull` |
| `[JsonPropertyName` | 89 | 与 camelCase 策略并存 |
| `[JsonRequired]` | 0 | **无一处 required 强制绑定** |
| `required ` | 15 | 均在运行时结果/记录类型，不在持久化模型 |
| `init;` | 71 | 均为不可变结果对象 |
| `{ get; set; }` | 696 | 可写持久化属性主体 |
| `= []` | 59 | 集合初始化器（null 覆盖风险面） |
| `= new()` | 15 | 同上 |
| `??` | 15 | 归一化空合并 |
| `JsonSerializer.` | 0 | 模型层不直接调用序列化器（全走 context） |

---

## §2 缺陷清单

### R21-S8-01 · P2 · 置信度：高

**标题**：新版本 `settings.json` 反序列化失败时，「新版本只读」不变量不可达，旧构建以默认值覆盖更新版本的 profile

**位点**

- `src/DeskBox/Services/SettingsService.cs:856-858` —— 只读基线的唯一写入点：
  ```csharp
  Volatile.Write(
      ref _loadedDiskSchemaVersion,
      loadedFromDisk ? loadResult.Value.SchemaVersion : 0);
  ```
- `src/DeskBox/Services/SettingsService.cs:863-869` —— 不变量声明与判定：
  ```csharp
  // A settings.json stamped by a NEWER build must never be
  // overwritten by this one: the typed model silently drops its
  // unknown fields, so a save would strip them irreversibly
  // (and the stripped file would never re-migrate). Same stance
  // the widget-layout store takes via Layout.CanWrite.
  _settingsSchemaNewerThanBuild = loadedFromDisk &&
      _settings.SchemaVersion > SettingsMigrationPipeline.CurrentSchemaVersion;
  ```
- `src/DeskBox/Services/SettingsService.cs:1202-1203` —— 保存侧唯一的拒绝闸门：
  ```csharp
  int loadedSchemaVersion = Volatile.Read(ref _loadedDiskSchemaVersion);
  if (loadedSchemaVersion > SettingsMigrationPipeline.CurrentSchemaVersion)
  ```
- `src/DeskBox/Services/SettingsService.cs:1030` —— 失败分支把 schema 盖成当前版本（使其可写）：
  ```csharp
  _settings.SchemaVersion = SettingsMigrationPipeline.CurrentSchemaVersion;
  ```
- `src/DeskBox/Services/SettingsService.cs:840-842` —— `loadedFromDisk` 的判定：
  ```csharp
  bool loadedFromDisk = loadResult.Source is
      ResilientJsonLoadSource.Primary or
      ResilientJsonLoadSource.Backup;
  ```
  `.bak` 成功恢复时**仍会带上备份文件的版本号**，因此 `DefaultsAfterFailure` 只在「主文件与 `.bak` 双双无法绑定」时出现 —— 而这恰好就是 R21-S8-01 的触发组合，两者精确重合，不是两个独立的小概率事件的交集。
- 反序列化本身无版本前置探测：`SettingsService.cs:1070-1075`（`DeserializeSettingsDocument` 直接 `JsonSerializer.Deserialize(...SettingsJsonContext.Default.AppSettings)`）
- 隔离路径：`src/DeskBox/Services/ResilientJsonStore.cs:99`、`:114`、`:148`、`:162` → `QuarantineCorruptFile`（`:526`）
- 版本常量：`src/DeskBox/Services/SettingsMigrationService.cs:23` `CurrentSchemaVersion = 15`

**触发条件**

磁盘上的 `settings.json` 被更新版本（schema ≥ 16）写入，且该文档**无法被本构建的强类型模型绑定**。两条现实路径：

1. **字符串枚举新增成员**。`SettingsJsonContext` 声明了 `UseStringEnumConverter = true`（`SettingsService.cs:39-43`），settings 图中的落盘枚举为字符串：`GlobalHotkeyActivationKind`（`HotkeyActivationKind`）、`AutoStartMode`（`StartupMode`）。新版本给任一枚举加一个成员（例如 `"globalHotkeyActivationKind": "TripleControl"`），本构建 `JsonException: The JSON value could not be converted to ...`，整份文档绑定失败。
2. **`schemaVersion` 本身类型不符**：`"schemaVersion": null` 或 `"schemaVersion": "16"`（R20-S8-03 已记录，未修）。

**影响**

`ResilientJsonStore.LoadAsync` 把 `settings.json` **与其 `.bak` 一并隔离**（`:99`/`:114`/`:148`/`:162`），返回 `DefaultAfterFailure`：

- `loadedFromDisk == false` → `_loadedDiskSchemaVersion = 0`（`:858`）、`_settingsSchemaNewerThanBuild = false`（`:868`）；
- 走到 `:1024-1031` 失败分支：`ApplyDefaultPreferences` + `SchemaVersion = 15`；
- 之后任何一次保存都通过 `:1203` 的闸门，**把默认值写回 `settings.json`**。

净效果：磁盘上更新版本的 profile 被本构建的默认值取代，且由于隔离文件是 `.corrupt-<ts>-<guid>` 而非可识别的「更新版本」后缀，用户/诊断路径无法把它当成「需要升级」处理。不变量声明（`:863-867`）在最需要它的场景下失效。

**修法**

把版本判定从「模型绑定成功」中解耦：在 `LoadAsync` 里先用 `JsonDocument`/`Utf8JsonReader` 只读 `schemaVersion` 一个属性（大小写不敏感，兼容 R20-S8-09 的 PascalCase 旧文件），得到 `probedSchemaVersion`；随后：

- `_loadedDiskSchemaVersion = probedSchemaVersion`（无论强类型绑定是否成功）；
- 若 `probedSchemaVersion > CurrentSchemaVersion` 且绑定失败 → 走「只读 + 保留原文件」分支，**不得** `QuarantineCorruptFile` 主文件、**不得** `:1030` 盖版本号；
- `:868` 的 `_settingsSchemaNewerThanBuild` 改用 `probedSchemaVersion`，去掉 `loadedFromDisk` 前置条件。

**同根位点**

- `src/DeskBox/Services/WidgetLayoutStore.cs:161` —— `_loadedSchemaVersion = result.Value.SchemaVersion;` 同样只在绑定成功后赋值；`:98` `CanWrite => _loadedSchemaVersion <= CurrentSchemaVersion` 因此同样在「更新版本文件绑定失败」时退化为可写。与 `SettingsService.cs:868` 是同一个根（只读姿态依赖绑定成功），修一处应同时修两处。
- `src/DeskBox/Services/SettingsService.cs:1030` —— 「失败即盖当前版本」的策略本身要求「已确认不是新版本」，当前缺少这个前提。

**置信度**：高（链路逐行贯通）。**可达性**：中 —— 需要「更新版本 + 枚举加成员或 schemaVersion 类型错」的组合，属于降级/回滚与云备份跨版本恢复场景，不是日常路径，故定 P2 而非 P1。

---

### R21-S8-02 · P2 · 置信度：高

**标题**：`quick-capture.json` 与 glance preferences 无条件把 `Version` 回写为当前值，降级后静默丢弃更新版本的字段

**位点**

- `src/DeskBox/Services/QuickCaptureStore.cs:199-207`（`Normalize`，加载即执行）：
  ```csharp
  private static QuickCaptureStoreData Normalize(QuickCaptureStoreData? data)
  {
      data ??= new QuickCaptureStoreData();
      data.Version = CurrentVersion;      // :202 —— 无条件回写，无 Math.Max、无只读判断
      data.Items ??= [];
      data.RecentItems ??= [];
  ```
  版本常量：`QuickCaptureStore.cs:25` `private const int CurrentVersion = 4;`；模型 `Models/QuickCaptureStoreData.cs:5` `public int Version { get; set; } = 4;`
- `src/DeskBox/Services/GlanceWidgetStore.cs:218-221`：
  ```csharp
  private static GlanceWidgetData Normalize(GlanceWidgetData? data)
  {
      data ??= new GlanceWidgetData();
      data.Version = GlanceWidgetData.CurrentVersion;   // :221 —— 同上
  ```
  保存侧 `:210-215` 直接把 `_cached` 序列化落盘。
- **正确写法的同仓先例**：`src/DeskBox/Services/TodoWidgetStore.cs:223` `data.Version = Math.Max(3, data.Version);` —— 保留更高的版本号，使新版本仍能识别「这份文件来自未来」并重新迁移。

**触发条件**

任一即可：

1. 用户从更新版本降级/回滚到本构建（安装包回退、绿色版替换、双机共用数据目录）；
2. 从**更新版本**产生的云备份恢复数据 —— 这是产品内的正式路径：`Models/CloudBackupSettingsSlice.cs:24-30` 的 `CloudBackupTodoDataEnabled` / `CloudBackupQuickCaptureDataEnabled` 明确把 todo 与 quick-capture 数据（含附件）纳入备份集，恢复端不校验写入方版本；
3. 便携/漫游 profile 在两台机器上被不同版本打开。

**影响**

`Normalize` 在加载时把 `Version` 改小，随后第一次保存（用户随手记一条、切换 glance 布局、改任一 glance 偏好）就把整份文档按本构建的模型重写：

- 本构建不认识的字段被静默丢弃（STJ 只写模型里有的属性）；
- `Version` 已被改成 4 / 当前值，**新版本再也看不到「这份文件需要迁移」的信号**，无法自愈；
- 与 `settings.json` / `widget-layout.json` 的既有姿态（`SettingsService.cs:863-867` 注释、`WidgetLayoutStore.cs:98` `CanWrite`）**完全相反**：后两者宁可整会话只读也不覆盖未来版本，前两者却主动把未来版本改写成当前版本。

`quick-capture.json` 承载用户记事正文与附件引用，属于用户数据而非纯偏好，因此定 P2（数据丢失，条件明确但不常见）。

**修法**

两处 `Normalize` 改为与 `TodoWidgetStore.cs:223` 同构：

```csharp
data.Version = Math.Max(CurrentVersion, data.Version);
```

并在 store 上加与 `WidgetLayoutStore.CanWrite` 同款的只读姿态：`_loadedVersion > CurrentVersion` 时拒绝写盘（或至少拒绝降低 `Version`），只读期间 UI 侧走「只读/需升级」提示。`quick-capture.json` 尤其应当只读 —— 它是用户数据文档。

**同根位点**

- `src/DeskBox/Services/PomodoroSettingsStore.cs`、`src/DeskBox/Services/ScreenshotSettingsStore.cs` —— 模型 `Models/PomodoroWidgetSettings.cs` / `Models/ScreenshotSettings.cs` 根本没有版本字段，`ScreenshotSettings.cs:9-10` 的注释把「无版本标记」当作设计优点（「future fields migrate by absence alone」）。该论证只对**新增字段**成立，对**降级**不成立：旧构建保存一次即抹掉新字段。当前这两个图很小（3–6 个标量），实际损失面低，故不单独立案，作为同根一并修。
- `src/DeskBox/Services/QuickCaptureStore.cs:19` 的 `QuickCaptureJsonContext` 与 `GlanceWidgetStore.cs:16` 的 `GlancePreferencesJsonContext` 均开启 `UseStringEnumConverter`，未知枚举名会让绑定直接抛异常 —— 与 R21-S8-01 同一触发面，见 §4 已排除 4。

**置信度**：高。

---

### R21-S8-03 · P3 · 置信度：高

**标题**：`shortcut-native-abi-v2.md` 的「当前」能力掩码与导出清单仍停在阶段 3C 早期，与代码/头文件不一致

**位点**

- `docs/architecture/shortcut-native-abi-v2.md:12` —— 「当前完整模块能力掩码为 **63**」（应 511）
- `docs/architecture/shortcut-native-abi-v2.md:37-45` —— §2 导出清单只列 7 个导出，缺 `deskbox_native_explorer_shell_launch_v1`、`deskbox_native_quick_access_v1`、`deskbox_native_recycle_bin_v1`
- 代码事实：`native/deskbox-native/src/lib.rs:34-42` 能力掩码 = 511；`native/include/deskbox_native.h:501-524` 共 10 个导出
- 旁证一致：`docs/architecture/recycle-bin-native-abi-v1.md:49` 写 511；`AGENTS.md` 明确「capability mask 511, ten exports」
- **不算缺陷的部分**：同文件 `:13`、`:335`、`:356` 的「63 / 7 exports / 31」是阶段 3C-3 的验收记录，属于历史快照，应保持原样

**触发条件**：任何按 `shortcut-native-abi-v2.md`（该 ABI 的主文档）实现调用方或做能力门控的读者。

**影响**：调用方按 63 掩码做位测试，会漏掉 `CAP_*` 高 3 位对应能力（quick access / recycle bin / explorer shell launch 相关），进而误判「不支持」并退回 JIT 路径；导出清单缺 3 个函数会让新接入方以为需要额外声明或走 P/Invoke 反射。文档与 `AGENTS.md` 的契约描述互相矛盾，且主文档是最可能被优先阅读的那一份。

**修法**：`:12` 改为 511；`:37-45` 补齐 10 个导出，或直接改为「以 `native/include/deskbox_native.h` 为唯一权威清单，本节仅列 v1 初始集」并保留历史注记。`:13`/`:335`/`:356` 不动。

**同根位点**：`docs/architecture/` 下其余 ABI 文档本轮抽查 `recycle-bin-native-abi-v1.md`、`shortcut-*` 系列未见同类漂移；建议把「掩码/导出数以头文件为准」写进 `native/README.md` 的维护约定，避免下次再漂。

**置信度**：高。

---

## §3 观察项

1. **`AppSettings` 门面规模与注释基线漂移**：`Models/AppSettings.cs:12` 的类注释仍称「220 个直通属性」，实测门面属性 245 个、切片属性 245 个（0 缺口）。仅文档漂移，与 R20-S8-11 同类，不重复立案。
2. **`IgnoreCondition` 全库为 `Never`**：36 个 context 中 `DefaultIgnoreCondition` 命中 0 次；`AppSettings` 仅 6 个成员用 `[JsonIgnore(Condition = WhenWritingNull)]`（5 个 `WidgetBackground*` + `LegacyWidgetCapsuleModeEnabled`）。含义是：任何进入内存的 `null` 字符串会被永久落盘并往返。已核对的主要消费者均经 null 容错归一化（§4 已排除 1），故不立案；但这是一个「一次 null、永久 null」的放大器，若将来新增裸解引用站点会立刻升级为 P2。
3. **枚举策略在 36 个 context 间不统一**：仅 7 个开启 `UseStringEnumConverter`（`DiagnosticsJsonContext`、`GlancePreferencesJsonContext`、`MusicSettingsJsonContext`、`QuickCaptureJsonContext`、`SettingsJsonContext`、`TodoJsonContext`、`WidgetLayoutJsonContext`），其余 29 个把枚举落为整数。整数落盘对「新增成员」安全、对「重排成员」不安全；字符串落盘相反。R20-S8-04 已记录，本轮仅确认未变。
4. **`AppUpdateManifest` 契约健壮**：全部 `set;` + 默认值，无 `required`/`init`，服务端增删字段不会导致整份清单绑定失败；`AppUpdateCheckResult` / `AppUpdateDownloadResult` 等为 get-only 结果对象，不参与反序列化。无缺陷。
5. **`WidgetTopologyLayouts` / `FeatureWidgetEnabledStates` 字典值 null**：`Dictionary<string, WidgetTopologyLayoutProfile>`（`Models/WidgetLayoutSettingsSlice.cs:29`）与 `Dictionary<string, bool>`（`:12`）若出现 `"k": null` 会让 STJ 抛异常并导致整份文档隔离；但 STJ 不会为 `bool` 值写 `null`、也不会为引用类型值写 `null`（除非源数据如此），触发面仅限手改文件，属观察项。
6. **工具链陷阱**：`docs/architecture/[重要勿删]*.md` 两个文件必须用 `-LiteralPath`，否则 PowerShell 把 `[...]` 当通配符。复核脚本已按此处理（§6）。
7. **`ScreenshotSettings` 的「无版本标记」设计论证不完整**：`Models/ScreenshotSettings.cs:9-10` 声称「future fields migrate by absence alone and no schema version marker is required」。对新增字段成立，对降级不成立（旧构建保存即抹新字段）。当前图仅 3 个标量，风险低，并入 R21-S8-02 的同根清单。

---

## §4 架构与契约隐患（含已排除候选）

### 4.1 架构隐患

1. **「只读姿态」被实现为「派生自绑定成功」的布尔位**（R21-S8-01）。`settings.json`（`SettingsService.cs:858/868/1203`）与 `widget-layout.json`（`WidgetLayoutStore.cs:161/98`）用的是同一形状：绑定成功 → 读版本 → 决定可写。但「文档来自未来」这件事恰好可以由「绑定失败」来表达。**建议把 schema 探测提升为独立的、先于绑定的原始读取步骤**，并让它成为唯一的只读判据 —— 这样两处可以共用一份实现，也不必再依赖「失败分支盖当前版本」这种补丁。
2. **同一仓库内并存三种降级姿态**（R21-S8-02）：`Math.Max` 保全（todo）/ 版本闸门 + 只读（settings、layout）/ 无条件回写当前版本（quick-capture、glance）。第三种是唯一会主动销毁未来数据的一种。建议在 `Models/` 或 `Services/` 层收一个统一的 `StoreSchemaPolicy`（探测 + `Math.Max` + `CanWrite`），让「有版本字段的 store」一律走它。
3. **数据文档与偏好文档没有区分对待**：`quick-capture.json` 是用户数据（记事正文 + 附件引用），`glance` 偏好是配置。前者本应套用比后者更严格的保全策略，当前两者都比 `settings.json` 松。
4. **`ResilientJsonStore` 的隔离后缀不携带版本语义**：`QuarantineCorruptFile`（`ResilientJsonStore.cs:526`）产生的 `.corrupt-*` 无法与「更新版本导致的不兼容」区分，诊断与自愈路径因此无从判断该不该恢复。

### 4.2 已排除候选（反向求证）

1. **【最强初始假设，已推翻】显式 JSON `null` 使 `= []` / `= "..."` 初始化器失效 → 整份设置被打回默认。**
   - 集合侧：`Services/WidgetGroupSettings.cs:70-75` 的 `Normalize` 同时做 `settings.Widgets ??= []`、`settings.WidgetGroups ??= []`、`settings.DeletedWidgetIds ??= []`，且它在 `SettingsService.cs:2811` 由 `NormalizeFeatureWidgetSettings`（`:934`）调用，**早于** `:2825` 的 `settings.Widgets.RemoveAll(...)` 与 `:948` 的 `NormalizeDeletionSettings`（`:3782` 直接读 `DeletedWidgetIds.Count`）。因此 `"widgets": null` / `"widgetGroups": null` / `"deletedWidgetIds": null` 三种向量全部被吸收。R20-S8-01 的修复不仅覆盖了 `[null]` 元素，也顺带覆盖了「整个数组为 null」。
   - 字典侧：`FeatureWidgetEnabledStates` 由 `Services/FeatureWidgetSettings.cs:95` 守卫，`WidgetTopologyLayouts` 由 `Services/WidgetTopologyLayoutService.cs:164` 守卫。
   - 字符串侧：`"defaultManagedStorageRootPath": null` 会经 `SettingsService.cs:2973-2987` `NormalizeManagedStorageRootPath(string? path)`（`string.IsNullOrWhiteSpace` 分支 → 默认路径）修复；`ManagedStorageDesktopShortcutService.cs:47-48`、`DesktopOrganizationCoordinator.cs:47` 等 7 处消费者全部走该归一化器，未发现裸 `Path.Combine`/`.Trim()`。`AttachmentStorageMode` 走 `NormalizeAttachmentStorageMode(string?)`（`:3271`），同样 null 安全。
   - 结论：该假设在本代码库已被系统性防御，**不立案**。
2. **【已推翻】`[JsonIgnore]` 的切片门面（`AppSettings.Core` / `WidgetLayout` / …）在反序列化后会丢失。** 切片属性为 get-only + `[JsonIgnore]`，STJ 完全跳过反序列化，切片在对象构造期由字段初始化器建立，语义正确。
3. **【已复核】R20-S8-01（过滤下沉）**：修复仍在 `WidgetGroupSettings.cs:73-75` 生效，未回退；见上条，覆盖面还扩大了。
4. **【已复核，仍存在但根不同】R20-S8-03（`"schemaVersion": null`）**：`null` 无法绑定 `int` → `JsonException` → 隔离 → 默认值。它与 R21-S8-01 共享触发面，但根因不同（R21-S8-01 是只读判据的推导方式，R20-S8-03 是属性类型容错），故不重复立案，仅作为 R21-S8-01 的触发条件 2 引用。
5. **【已复核】R20-S8-05（`ViewMode`/`WidgetSortMode` 无降级转换器）**：仍存在，且 `WidgetLayoutJsonContext` 仍开启 `UseStringEnumConverter`。按 R20 结论「记录不修」，本轮不重复立案；其数据侧变体（quick-capture / glance）已在 R21-S8-02 以「版本回写」而非「缺转换器」的角度立案，两者根因不同。
6. **【已推翻】`MsnWeatherResponse` 契约脆弱。** `WeatherCode` 为非空字符串 + 已知 fallback，派生属性 get-only + `[JsonIgnore]`，R20-S8-06 的撤回结论仍然成立。
7. **【已推翻】`AppUpdateManifest` 缺字段导致整份更新清单失败。** 无 `required`/`init`，全属性带默认值，见 §3-4。
8. **【已推翻】`GenerationMode = JsonSourceGenerationMode.Metadata` 在 Native AOT 下不可用。** `Metadata` 模式生成完整类型元数据（含属性访问器），支持反序列化；只有 `Serialization` 模式才不支持。36 个 context 全部为 `Metadata`（或未显式声明即默认 `Metadata`），AOT 安全。
9. **【已排除】`DesktopOrganizationRule` 的集合元素为 null。** `SettingsService.cs:3152-3178` 对规则做了 `Where(rule => rule is not null)`、`Id` 修复、`TargetWidgetId` 空值安全、`CategoryIds`/`SubtypeIds`/`Extensions`/`ExcludedExtensions` 全部经 `NormalizeDesktopOrganizationValues` / `NormalizeDesktopOrganizationExtensions` 清洗，并按 `Id` 去重、剔除空目标。无缺陷。
10. **【已排除】`DesktopOrganizationDestinationMode` 枚举扩展导致设置重置。** 该枚举挂在 `DesktopOrganizationTargetSelection`（`Models/DesktopOrganizationModels.cs:168-175`）上，属运行时计划对象，**不进入 settings 持久化图**；`DesktopOrganizationRule` 本身只有字符串与字符串列表，无枚举。settings 图中的落盘枚举仅 `HotkeyActivationKind` 与 `StartupMode` 两个（已计入 R21-S8-01）。
11. **【已排除】`CloudBackupSettingsSlice` / `MusicSettingsSlice` / `PomodoroWidgetSettings` / `ScreenshotSettings` 的绑定健壮性。** 四者全属性带默认值，无 `required`/`init`/枚举，字段增删不会导致整份文档失败。`CloudBackupSettingsSlice` 仅存非密配置（密码在凭据库），符合其注释声明。
12. **【已排除】`Sync/` 同步层的序列化风险。** `SyncOutboxStore` / `SyncRevisionsStore` / `SyncStateStore` / `SyncJsonContext` 在本仓库**无任何生产引用**（仅自引用），当前为未接线的脚手架；其缺陷不可达，故不计入缺陷面（若将来接线，需按 R21-S8-02 的版本姿态重新审）。

---

## §5 统计

| 项 | 数值 |
| --- | --- |
| 覆盖文件（Models + Contracts + Abstractions） | 107 个 `.cs`，9 837 行 |
| 覆盖序列化上下文 | 36（另 9 个 AOT 冒烟专用） |
| 覆盖架构文档 | 93 个 `.md`，16 045 行（重点核对 6 个 native-abi 文档） |
| 新立案 | **3** |
| — P0 | 0 |
| — P1 | 0 |
| — P2 | 2（R21-S8-01、R21-S8-02） |
| — P3 | 1（R21-S8-03） |
| 观察项 | 7 |
| 已排除候选 | 12 |
| 复核历史条目 | 6（R20-S8-01/02/03/05/06、R18-S8-06） |
| 推翻的初始假设 | 4（§4.2 第 1、2、7、8 条） |
| 需跨段协作 | 1（R21-S8-01 的 `WidgetLayoutStore.cs:161` 同根位点在 Services 段，但与本段同根，建议合并修） |

---

## §6 复核命令

以下命令均为只读，可直接粘贴执行（PowerShell，工作目录 `E:\DeskBox`）。

```powershell
# R21-S8-01：只读判据依赖绑定成功
Select-String -Path 'src\DeskBox\Services\SettingsService.cs' -Pattern '_loadedDiskSchemaVersion|_settingsSchemaNewerThanBuild' |
    ForEach-Object { "{0}:{1}: {2}" -f $_.LineNumber, $_.Line.Trim() }
# 期望看到 :856-858 与 :868 均以 loadedFromDisk 为前提；:1203 是唯一保存闸门

Select-String -Path 'src\DeskBox\Services\SettingsService.cs' -Pattern 'UseStringEnumConverter'   # :42
Select-String -Path 'src\DeskBox\Services\SettingsMigrationService.cs' -Pattern 'CurrentSchemaVersion'  # :23 => 15

# R21-S8-01 同根：layout store 同样的派生方式
Select-String -Path 'src\DeskBox\Services\WidgetLayoutStore.cs' -Pattern 'CanWrite|_loadedSchemaVersion'

# R21-S8-02：版本无条件回写 vs Math.Max 保全
Select-String -Path 'src\DeskBox\Services\QuickCaptureStore.cs'  -Pattern 'data\.Version'
Select-String -Path 'src\DeskBox\Services\GlanceWidgetStore.cs'  -Pattern 'data\.Version'
Select-String -Path 'src\DeskBox\Services\TodoWidgetStore.cs'    -Pattern 'data\.Version'   # 期望 Math.Max(3, data.Version)

# R21-S8-03：文档 vs 代码/头文件
Select-String -Path 'docs\architecture\shortcut-native-abi-v2.md' -Pattern '能力掩码|exports|导出'
Select-String -Path 'native\deskbox-native\src\lib.rs' -Pattern 'CAP_|capabilit' | Select-Object -First 12
Select-String -Path 'native\include\deskbox_native.h' -Pattern 'deskbox_native_\w+_v1\('

# 集合 null 守卫（R20-S8-01 覆盖面，用于确认 §4.2-1）
Select-String -Path 'src\DeskBox\Services\WidgetGroupSettings.cs' -Pattern '\?\?= \[\]'

# 上下文枚举策略矩阵（§3-3）
Get-ChildItem 'src\DeskBox' -Recurse -Filter '*.cs' |
  Where-Object { (Get-Content $_.FullName -Raw) -match 'class \w*JsonContext : JsonSerializerContext' } |
  ForEach-Object { "{0,-45} enum={1}" -f $_.Name, [bool]((Get-Content $_.FullName -Raw) -match 'UseStringEnumConverter') }

# 注意：docs\architecture 下 [重要勿删]*.md 必须用 -LiteralPath
Select-String -LiteralPath 'docs\architecture\[重要勿删]widget_zorder_lifecycle.md' -Pattern 'z-order' | Select-Object -First 3
```

---

## §7 自评

**做得好**

- 把「序列化契约」从「字段级检查」提升到「**文档级不变量**」：本轮两条 P2 都不是某个字段写错，而是「未来版本的数据在这台机器上会被谁覆盖」这一契约在三条 store 上被实现成了三种不一致的姿态。这类问题单看任何一个模型都看不出来，必须跨 `Models` → `Services` → `Store` 追链路。
- 反向求证有实际产出：推翻了本轮最自然的初始假设（显式 null 打穿初始化器），并给出了为什么推不翻的证据链（`WidgetGroupSettings.Normalize` 的调用时序 + 7 处消费者全部走 `string?` 归一化）。这条结论可以直接省掉下一轮同类误报。
- 对历史条目做了「是否仍存在 / 是否已变」的逐条复核，而不是简单跳过；R20-S8-01 的覆盖面比 R20 记录时更大（顺带覆盖了整数组为 null），这是新增信息。

**不足**

- `Models/` 70 个文件中，约 18 个纯 DTO（`WidgetItem`、`WeatherData` 子结构、`GlanceImage` 等）只做了模式扫描与结构阅读，未逐个追消费者；它们的 `init;` 不可变结果对象形态风险本来就低，但严格说不是「逐行」。
- R21-S8-01 的**可达性**没有跑测试实证（纯静态审查不允许）。但静态推断是闭合的：`SettingsService.cs:840-842` 把 `.bak` 恢复也算作 `loadedFromDisk`，`DefaultsAfterFailure` 只在主文件与 `.bak` 双双无法绑定时出现，与「更新版本文件 + 枚举新增成员」的触发条件精确重合（见 §2 R21-S8-01 位点第 5 条），因此不存在「被 `.bak` 静默救回所以不可达」的反例。仍然建议 lead 在修之前确认 `ResilientJsonStore.LoadWithResultAsync` 在「主文件解析抛异常 + `.bak` 解析也抛异常」时确实返回 `DefaultsAfterFailure` 而非抛出。
- R21-S8-03 只抽查了 6 个 native-abi 文档，其余 87 个 `docs/architecture/*.md` 未做与代码的一致性核对，属本段外的空白。
- 未审查 `tests/DeskBox.Tests` 中与序列化契约相关的断言（是否有「更新版本文件」的回归测试）；若存在，R21-S8-01/02 的定级可以更确定。
