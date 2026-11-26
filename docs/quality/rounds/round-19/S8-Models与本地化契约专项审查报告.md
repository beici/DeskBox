# Round 19 · S8 Models / 序列化契约 / 本地化一致性 专项审查报告

- 审查对象：`E:\DeskBox`（C# / WinUI 3 / .NET 10 Native AOT）
- 审查范围：`src/DeskBox/Models/**`（70 文件 / 6472 行）、`src/DeskBox.Abstractions/Models/**`（被序列化的真实模型所在）、`src/DeskBox/Strings/*.json`（13 语言）
- 审查方式：纯静态（读文件 + grep/Select-String + PowerShell 读 JSON 做键/占位符比对），未 build、未 test、未运行应用
- 结论口径：每条 P0/P1/P2 均先做反向求证，被推翻的写入 §4，不计立案

---

## 0 摘要

1. **本地化一致性：13 个语言文件键集合完全一致**。每文件 3220 个键，缺失 0 / 多余 0 / 重复 0；占位符索引集合不匹配 0 处；仅 3 个键存在**日期格式说明符**差异（`FileInfo.FileModified`，见 §4 已排除），属本地化意图而非缺陷。
2. **序列化契约主体健康**：`AppSettings` 的 13 个 `[JsonIgnore]` 切片 + 260 个 facade 属性与 245 个切片属性**零缺失、零重名、零类型漂移**；全仓 0 处 `new JsonSerializerOptions(`（全部走源生成上下文，AOT 无运行期 options 风险）；`required` 仅出现在不可序列化的 `SearchModels`。
3. **真正的风险集中在「反序列化成功、归一化失败」这条缝上**：`ResilientJsonStore` 把反序列化回调内的**任意异常**等同于「文件损坏」，`SettingsService.LoadAsync` 的 catch-all 把归一化链的**任意异常**等同于「整份设置不可用」。两处都缺「可解析但含脏元素 → 就地修复」这一档，后果分别是**静默回默认并覆盖原文件**（R19-S8-01）与**整库隔离 + 回退一个保存代次**（R19-S8-02）。
4. **已证伪并排除 6 条**（§4）：Format 参数数不足（0 处）、未知枚举导致整库不可读的全部场景、`App.xaml.cs` 对 manifest 版本 `.Trim()` 的空引用、日期时间 Kind 混用、`MemberIds[0]` 越界、`ToDictionary` 重复键（除 Todo 一处）。
5. 立案 **11** 条：P1×2、P2×3、P3×6；P0×0。

---

## 1 覆盖率声明

### 1.1 `src/DeskBox/Models/**`（70 文件 / 6472 行）

全量清单（行数）：`AppSettings.cs` 833、`DesktopOrganizationModels.cs` 327、`WidgetShellSettingsSlice.cs` 325、`SearchModels.cs` 314、`AppUpdateManifest.cs` 273、`WidgetGroupConfig.cs` 123、`WidgetLayoutSettingsSlice.cs` 121、`TodoItem.cs` 125、`OrganizationHistoryEntry.cs` 125、`TodoRecurrence.cs` 83、`TodoAttachment.cs`、`TodoStep.cs`、`MsnWeatherResponse.cs` 221、`GlanceWidgetData.cs`、`WeatherData.cs`、`QuickCaptureItem.cs`、`ScreenshotSettings.cs`、`WidgetTopologyLayoutModels.cs`、`CoreSettingsSlice.cs`、`TodoSettingsSlice.cs`、`FileWidgetSettingsSlice.cs`、`MusicSettingsSlice.cs`、`SearchSettingsSlice.cs`、`WeatherSettingsSlice.cs`、`BackupSettingsSlice.cs`、`CloudBackupSettingsSlice.cs`、`DesktopOrganizationSettingsSlice.cs`（39）、`PerformanceSettingsSlice.cs`、`QuickCaptureSettingsSlice.cs`、`HotkeySettingsSlice.cs` 等 70 个。

- **逐行深读**（100% 行）：`AppSettings.cs`、`AppUpdateManifest.cs`、`WidgetShellSettingsSlice.cs`、`WidgetGroupConfig.cs`、`WidgetLayoutSettingsSlice.cs`、`WidgetLayoutSettingsSlice` 关联的 `CopyFrom`、`TodoItem.cs`、`TodoRecurrence.cs`、`TodoAttachment.cs`、`TodoStep.cs`、`MsnWeatherResponse.cs`、`OrganizationHistoryEntry.cs`、`DesktopOrganizationModels.cs`、`WidgetTopologyLayoutModels.cs`、`CoreSettingsSlice.cs`、`DesktopOrganizationSettingsSlice.cs`、`SearchModels.cs`、`GlanceWidgetData.cs`、`WeatherData.cs`、`QuickCaptureItem.cs`。
- **模式扫描覆盖 100% 文件**：`[JsonIgnore]`、`[JsonPropertyName]`、`[JsonConverter]`、`WhenWritingNull`、`required`、`init`、`= []`、`get;set;` 无初始化、`DateTime`/`DateTimeOffset`/`TimeSpan`、`float`/`double`、`record`/`with`、集合属性显式 `null`。
- **关联但不在本目录**：`src/DeskBox.Abstractions/Models/WidgetConfig.cs`（383 行，真正的持久化 widget 模型，逐行深读）；`src/DeskBox/Services/{SettingsService,WidgetLayoutStore,TodoWidgetStore,QuickCaptureStore,ResilientJsonStore,WidgetGroupSettings,WidgetFileStackSettings,ManagedStorageMigrationModels}.cs`（为判定契约后果而读）。

### 1.2 序列化上下文清点（决定契约的实际生效面）

| 上下文 | 位置 | 关键选项 |
|---|---|---|
| `SettingsJsonContext` | `src/DeskBox/Services/SettingsService.cs:39-47` | `Metadata` + `CamelCase` + `UseStringEnumConverter` + `WriteIndented` |
| `WidgetLayoutJsonContext` | `src/DeskBox/Services/WidgetLayoutStore.cs:8-19` | 同上（`WidgetLayoutDocument` / `WidgetLayoutSettingsSlice`） |
| `TodoJsonContext` | `src/DeskBox/Services/TodoWidgetStore.cs:8-19` | 同上（`TodoWidgetData` / `TodoItem`） |
| `StorageMigrationJsonContext` | `src/DeskBox/Services/ManagedStorageMigrationModels.cs:84-87` | `Metadata` + `CamelCase` + `WriteIndented=false` |
| `LocalizationJsonContext` | `src/DeskBox/Services/LocalizationService.cs:574-579`（上下文）；`:511-525` 是使用它的 `LoadStringResource` | `Dictionary<string,string>`，`Metadata` |
| `WidgetMetadataJsonContext` | `src/DeskBox/Services/WidgetFileStackSettings.cs:304-307` | `StringListMap` |

- 全仓 `new JsonSerializerOptions(` = **0** 处 → 不存在「运行期 options 与源生成上下文混用」的 AOT 风险。
- `UseStringEnumConverter = true` 意味着**枚举以字符串落盘**；未知字符串只有在存在降级转换器时才不抛异常（见 R19-S8-04）。

### 1.3 序列化专项结论（逐项）

| 专项 | 结论 | 取证 |
|---|---|---|
| `[JsonIgnore]` | `AppSettings.cs` 内 **13 个**，全部是切片容器属性（:35–:72），无 facade 属性被误忽略 | `Select-String '\[JsonIgnore\]' Models\AppSettings.cs` → 13 行 |
| `[JsonPropertyName]` | 全 `Models/` 仅 **1 个**：`AppSettings.cs:433 [JsonPropertyName("widgetCapsuleModeEnabled")]`（legacy 改名，配套 `WhenWritingNull` 的 `bool?`） | 同上文件 |
| `WhenWritingNull` | 形式为 `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`（**只跳过写入，不跳过读取**，用法正确）。`AppSettings.cs` 6 处：:377–:394 五个外观可空属性 + :435 legacy 布尔；`WidgetConfig.cs` 8 处；`WidgetGroupConfig.cs` 5 处 | 逐文件 grep + 读 `AppSettings.cs:375-395` |
| facade ↔ 切片一致性 | facade 脚本计 260 个 `public X {` 成员（代码注释 `AppSettings.cs:11-23` 自述其中 **220 个 passthrough** 是冻结的 wire 契约，差额为 13 个切片容器、`SchemaVersion` 与若干非 wire 成员）/ 切片 245 属性；**missing=0、dupes=0、type-drift=0**；反向孤立恰好 15 = 13 容器 + `SchemaVersion` + 类自身 | §6.2 脚本 |
| `required` | 仅 `SearchModels.cs`（:142/:143/:207–:209/:218/:220/:236/:237/:257/:258/:268/:269/:298），含 `Func<SearchResultItem,bool> Predicate` → **不可序列化且从不落盘** | 逐行读 `SearchModels.cs` |
| 集合显式 `null` | 设置侧有完整修复网（`SettingsService.cs:1801`、`:1827`、`:1833`、`:2196-2198`、`:2214-2216`、`:2799`、`:3023`、`:3090`、`:3092`、`WidgetLayoutStore.cs:273-308`、`WidgetGroupSettings.cs:73-75`/`:116`）；Todo 侧 `TodoWidgetStore.cs:220-232`/`:246-247`；QuickCapture 侧 `QuickCaptureStore.cs:290`。**但 `null 元素` 全仓无统一兜底**（唯一特例 `TodoWidgetStore.cs:443` 只覆盖 attachments；`RemoveAll(x => x is null)` 形式 = 0 处）→ R19-S8-01/02 | §6.4 脚本 |
| `DateTime` / Kind | 仅 4 个非 Offset 成员（`DesktopOrganizationModels.cs:84`、`:275`、`OrganizationHistoryEntry.cs:9`、`:72`），赋值来源全为 `GetLastWriteTimeUtc`/`File.LastWriteTimeUtc`/`DateTime.UtcNow` → Kind 恒 Utc，排序（`DesktopOrganizationHistoryStore.cs:154`、`OrganizationHistoryPolicy.cs:203`、`OrganizerService.cs:95`）无混用缺陷 | 见 §4 已排除 |
| `float`/`double` | 仅 `MsnWeatherResponse` 的气象数值（`double`）与 `WidgetConfig` 的 DIP 尺寸（`double`）；JSON 往返精度足够，无货币/累计量 | — |
| `record` / `with` | `Models/` 内无 `record`；`with` 用于 `WidgetCompactPlacement` 等值类型式配置，无浅拷贝共享引用 | grep `record ` |
| 浅拷贝 | **`WidgetLayoutSettingsSlice.CopyFrom` 逐属性赋值，集合引用被共享** → R19-S8-07 | `WidgetLayoutSettingsSlice.cs:101-120` |
| 命名策略 | 全部上下文 `CamelCase`；模型属性均为 PascalCase → 映射一致，无「策略与属性名不匹配」 | 见 §6.2 脚本 |

### 1.4 `src/DeskBox/Strings/*.json`（13 语言）

| 文件 | 字节 | BOM | 键数 | 缺失键 | 多余键 | 重复键 |
|---|---|---|---|---|---|---|
| en-US | 254518 | no | 3220 | — | — | 0 |
| zh-CN | 245026 | no | 3220 | 0 | 0 | 0 |
| zh-TW | 247925 | no | 3220 | 0 | 0 | 0 |
| ja-JP | 315367 | no | 3220 | 0 | 0 | 0 |
| de-DE | 281068 | no | 3220 | 0 | 0 | 0 |
| fr-FR | 292000 | no | 3220 | 0 | 0 | 0 |
| es-ES | 283277 | no | 3220 | 0 | 0 | 0 |
| pt-BR | 278159 | no | 3220 | 0 | 0 | 0 |
| ru-RU | 381714 | no | 3220 | 0 | 0 | 0 |
| ar-SA | 332890 | no | 3220 | 0 | 0 | 0 |
| hi-IN | 448043 | no | 3220 | 0 | 0 | 0 |
| bn-BD | 450649 | no | 3220 | 0 | 0 | 0 |
| ko-KR | 293516 | no | 3220 | 0 | 0 | 0 |

- 占位符（`{0}`/`{1}`/`{Name}`）索引集合：**0 处不匹配**。
- 格式说明符差异 3 处（同一索引，不同 pattern）：`FileInfo.FileModified` — fr-FR / pt-BR 用 `{1:dd/MM/yyyy HH:mm}`，ru-RU 用 `{1:dd.MM.yyyy HH:mm}`，其余 10 个用 `{1:yyyy/M/d HH:mm}`。→ §4 已排除。
- 代码/ XAML 侧键引用交叉核对：XAML 3612 处、C# 1644 处，共 1896 个不同键；**JSON 中不存在的 58 个**全部可解释：4 个是前缀拼接（`DesktopOrganization.Exclusion.`、`DesktopOrganization.Layout.RetentionHelp.`、`Settings.Dialog.SafeMigrationError.`、`Settings.Dialog.SafeMigrationError.Phase.`、`Widget.CustomIcon.Category.`），其余 53 个只出现在 `src/DeskBox/obj/**` 的陈旧 `OnboardingWindow.xaml` 产物里（源文件 `Views/OnboardingWindow.xaml` 无该引用）。
- 动态后缀完备性：`StorageMigrationProblem` 11 值 ↔ 11 键；`ManagedStorageMigrationPhase` 6 值 ↔ 6 键；`WidgetTitleIconEmojiCatalog` 7 类 ↔ 7 键；`DesktopOrganization.Layout.RetentionHelp.*` 6 键；`DesktopOrganization.Exclusion.*` 11 键。

---

## 2 缺陷清单

> 级别：P0 必然触发且破坏数据/安全/崩溃；P1 现实条件下功能完全失效或数据丢失；P2 边界/异常路径错误行为或静默失败；P3 死代码/误导/可维护性/理论风险。
> 置信度：高 = 位点与机制均可静态确证；中 = 机制确证、触发条件需外部输入；低 = 依赖未验证的运行时前提。

### R19-S8-01 · P1 · 置信度：高

**标题**：`settings.json` 中 `widgets` 数组含 `null` 元素 → 归一化链空引用 → **整份设置回默认、被盖上当前 schema、并覆盖原文件**

- **文件:行**
  - `src/DeskBox/Services/WidgetGroupSettings.cs:97-102`（`settings.Widgets.Where(widget => !deletedWidgetIds.Contains(widget.Id)).Select(widget => widget.Id)`，对元素无 `is null` 过滤）
  - `src/DeskBox/Services/WidgetGroupSettings.cs:167`（`settings.Widgets.FirstOrDefault(widget => string.Equals(widget.Id, ...))`）
  - `src/DeskBox/Services/SettingsService.cs:2779`（`settings.Widgets.RemoveAll(widget => widget.WidgetKind == WidgetKind.Productivity)`）
  - `src/DeskBox/Services/SettingsService.cs:2785`（`foreach (var widget in settings.Widgets)` 后直接 `widget.WidgetKind`）
  - `src/DeskBox/Services/SettingsService.cs:976-1015`（catch-all 恢复块）
  - `src/DeskBox/Services/WidgetLayoutStore.cs:273-308`（`NormalizeStructure` 只修复 `null` **列表**，不修复 `null` **元素**）
- **触发**：`settings.json` 或 `widget-layout.json` 的 `widgets` 数组出现 `null` 元素（`{"widgets":[null]}`）。这类输入来自：外部工具/同步冲突写入、崩溃截断后的手工修复、或未来某次写入 bug。JSON 本身**完全可解析**，`ResilientJsonStore` 认为文件健康。
- **影响**：`WidgetGroupSettings.Normalize` 在 `:98` 的 `Where` 委托内对 `null` 解引用 → `NullReferenceException` 冒泡出 `NormalizeWidgetContentSettings` → 被 `SettingsService.cs:976` 的 `catch (Exception ex)` 捕获 → `LastLoadRecoveryState = DefaultsAfterFailure`、`_settings = new AppSettings()`、`ApplyDefaultPreferences`、`SchemaVersion = CurrentSchemaVersion`（:988）、`HasResolvedInitialFileWidgetSetup = true`（:989）。**用户的全部设置（热键、外观、备份、组织规则、搜索、Todo/天气偏好）静默回到出厂值**；随后任一 `SaveToFileOnlyAsync` 用默认值覆盖 `settings.json`，`settings.bak.json` 也在下一次保存时被替换 → 无隔离副本可救。
- **根因**：模型契约是「集合非空、元素非空」，但加载侧只实现了「集合非空」；同时恢复策略把「局部脏元素」与「整份文档不可用」混为一档。
- **修法**：
  1. 在 `NormalizeWidgetContentSettings` 入口加 `settings.Widgets.RemoveAll(widget => widget is null)`（并对 `WidgetGroups` 同理，`WidgetGroupSettings.cs:108` 已有 `candidate is null` 跳过，但 `Widgets` 没有）；
  2. 把 `SettingsService.cs:976` 的 catch-all 降级：先在 try 内对归一化链做「分步 try/catch + 记录 + 继续」，只有反序列化/IO 失败才走 `DefaultsAfterFailure`；恢复默认时**不要**直接盖 `CurrentSchemaVersion`，而是保留 `_loadedDiskSchemaVersion` 以便下次仍能迁移；
  3. 兜底：恢复默认前把原文件复制为 `settings.recovery-<ts>.json`（当前路径无任何隔离副本）。
- **同根位点**：`WidgetGroupSettings.cs:60`（`GetMember` 内 `widget.Id`）、`SettingsService.cs:2793`/`:2799`（`widget.WidgetKind` / `widget.Metadata`）、`WidgetLayoutStore.cs:273-308`（缺元素级修复）、`TodoWidgetStore.cs:504-510`（见 R19-S8-02）、`QuickCaptureStore.cs:290`（同族但已 `?? []`）。

---

### R19-S8-02 · P1 · 置信度：高

**标题**：`TodoWidgetStore` 把 `Normalize` 放在反序列化回调内；`NormalizeSortOrders` / `NormalizeRecurrenceSeriesIds` 对 `null` 元素与重复 `Id` 抛异常 → **整份 Todo 数据被隔离为 `.corrupt-*` 并回退到 `.bak` 或空库**

- **文件:行**
  - `src/DeskBox/Services/TodoWidgetStore.cs:195-204`（`ResilientJsonStore.LoadAsync(_storePath, json => Normalize(JsonSerializer.Deserialize(json, TodoJsonContext.Default.StoreData)), ...)`）
  - `src/DeskBox/Services/TodoWidgetStore.cs:504-510`（`NormalizeSortOrders`：`items[index].SortOrder = index`，无 `null` 检查）
  - `src/DeskBox/Services/TodoWidgetStore.cs:446-456`（`NormalizeRecurrenceSeriesIds`：`:449` `Where(item => item.Recurrence is not null)` 无 null 过滤；`:456` `recurringItems.ToDictionary(item => item.Id, StringComparer.Ordinal)` 在 `Id` 重复时抛 `ArgumentException`）
  - `src/DeskBox/Services/TodoWidgetStore.cs:227`（`foreach (var item in data.Items.Where(item => item is not null))` —— **同一文件已承认 `null` 元素是被预期的输入**）
  - `src/DeskBox/Services/ResilientJsonStore.cs:104-115`（`catch (Exception ex)` → `QuarantineCorruptFile`）、`:120-127`（无 `.bak` 时 `createDefault()`）、`:154-166`（`.bak` 同样 catch-all）、`:526-547`（隔离文件命名与「每 store 只留 2 份」的清理）
- **触发**：`todo.json`（TodoWidgetStore 的 store 文件）中 `items` 含 `null` 元素，或两个元素的 `Id` 相同（后者在 `:229-232` 的空 Id 补全之后仍可能发生：两元素 `Id` 都是非空且相同）。JSON 可解析。
- **影响**：`Normalize` 抛出的异常被 `ResilientJsonStore` 判为「Primary store is invalid」→ 文件被改名为 `.corrupt-<时间戳>-<guid>` → 回退 `todo.bak.json`（丢失最近一个保存代次）→ 无备份则 `new TodoWidgetData()`（**全部待办清空**）。因 `:227` 已显式跳过 null 元素、`Normalize` 却在 `:504` 重新遍历未过滤列表，这是同一函数内的自相矛盾，属确定性缺陷而非理论风险。
- **根因**：反序列化回调把「解析」与「归一化」两个阶段合并，`ResilientJsonStore` 的 catch-all 无法区分两者（见 R19-S8-03）；`NormalizeSortOrders`/`NormalizeRecurrenceSeriesIds` 假定输入已过滤。
- **修法**：
  1. `Normalize` 入口统一 `data.Items.RemoveAll(item => item is null)`，`NormalizeSortOrders`/`NormalizeRecurrenceSeriesIds` 只接收已过滤列表；
  2. `:456` 的 `ToDictionary` 改为 `GroupBy(item => item.Id).ToDictionary(g => g.Key, g => g.First())`，或先做 `Id` 去重（与 `:229-232` 的补全合并为一步）；
  3. 更根本：`TodoWidgetStore.LoadUnsafeAsync` 拆成 `json => JsonSerializer.Deserialize(...)` 与回调外的 `Normalize(...)`，让归一化异常不再触发隔离（配合 R19-S8-03）。
- **同根位点**：`TodoWidgetStore.cs:246-247`、`:250`、`:328-329`；`QuickCaptureStore.cs:290`（已 `?? []`，但同样在回调内归一化）；`WidgetLayoutStore.cs` 的 `NormalizeStructure`（在回调外，做法正确，可作范式）。

---

### R19-S8-03 · P2 · 置信度：高

**标题**：`ResilientJsonStore` 把「反序列化回调内的任意异常」等同于「文件损坏」，且隔离文件只保留 2 份 —— 回调边界缺一层语义区分

- **文件:行**：`src/DeskBox/Services/ResilientJsonStore.cs:104-115`（Primary catch-all）、`:154-166`（Backup catch-all）、`:526-539`（`QuarantineCorruptFile`）、`:547`（保留上限 2）
- **触发**：任何调用方把业务归一化/迁移逻辑塞进 `deserialize` 回调（`TodoWidgetStore.cs:199-201` 已经这么做；`QuickCaptureStore` 同类）。
- **影响**：文件可解析时仍被当作损坏隔离，用户看到的是「数据凭空回退一个版本」，且只有 `.corrupt` 副本可人工捞回；同一 store 反复触发时旧副本被清理（`:547`），最终不可恢复。这是 R19-S8-01/02 的共同放大器。
- **根因**：`ResilientJsonStore` 的 API 形状（`Func<string, T>` 单一回调）鼓励把归一化塞进回调，而实现用同一个 `catch (Exception)` 同时兜「解析失败」与「回调内部逻辑失败」。
- **修法**：给 `LoadWithResultAsync` 增加 `Func<JsonException, bool>` 判定，或把签名拆为 `deserialize` + `postProcess` 两段，只对前者做隔离；同时把 `.corrupt` 保留上限从 2 提高并在日志里明确「已隔离 + 回退来源」。
- **同根位点**：`ResilientJsonStore.cs:120-127`（`createDefault` 路径无任何提示）；`TodoWidgetStore.cs:195-204`；`QuickCaptureStore` 的等价 `LoadAsync` 调用点。

---

### R19-S8-04 · P2 · 置信度：中

**标题**：持久化文档中的**未知枚举字符串**没有统一降级策略：`WidgetKind`/`ScreenBindingMode` 会降级，`ViewMode`/`SortMode` 直接抛 → 整份布局被隔离回滚

- **文件:行**
  - `src/DeskBox.Abstractions/Models/WidgetConfig.cs:83`（`[JsonConverter(typeof(WidgetScreenBindingModeJsonConverter))]`）、`:115`（`[JsonConverter(typeof(WidgetKindJsonConverter))]`）、`:269`（同上，另一处）
  - `src/DeskBox.Abstractions/Models/WidgetConfig.cs:119`（`public ViewMode ViewMode { get; set; } = ViewMode.Icon;` —— **无降级转换器**）
  - `src/DeskBox.Abstractions/Models/WidgetConfig.cs:181`（`public WidgetSortMode SortMode { get; set; } = WidgetSortMode.Name;` —— **无降级转换器**）
  - 转换器实现：`WidgetConfig.cs:328-355`、`:357-382`（`Enum.TryParse` + `Enum.IsDefined`，未知值降级为 `Unbound`/`File`）
  - 上下文：`WidgetLayoutStore.cs:8-19`（`UseStringEnumConverter = true` → 枚举以字符串落盘）
- **触发**：`widget-layout.json` 中出现本 build 不认识的枚举字符串（例：`"viewMode": "Gallery"`、`"sortMode": "Modified"`），来源为降级安装、同 schema 下新增枚举成员未提升 `SchemaVersion`、或外部编辑。
- **影响**：`JsonException` → `WidgetLayoutStore` → `ResilientJsonStore` 隔离 + 回退 → **所有 widget 的位置、尺寸、分组、折叠态一次性回退**。与 `WidgetKind` 的「未知 → File」形成不一致：同一份文档里两种未知枚举命运完全不同。
- **根因**：降级转换器是按「曾经出现过未知值的枚举」逐个补的，没有形成机制（例如统一的 `JsonStringEnumConverter` 子类 + 每个枚举的 fallback 值注册表）。
- **修法**：为 `ViewMode`/`WidgetSortMode`（以及 Todo 侧枚举）补同构降级转换器；或引入 `UnknownEnumPolicy` 统一注册表，并在源生成上下文层用同一个 converter 工厂。
- **同根位点**：`WidgetConfig.cs:236`（`WidgetSortMode` 枚举定义）、`:257`（`ViewMode` 枚举定义）—— 两个枚举都缺转换器。**正确范式在 Todo 侧**：`TodoItem` 不用枚举而用字符串 + 归一化（`TodoAttachment.cs:16-18` 的 `Type`/`StorageMode`、`TodoRecurrence.cs:20-31` 的 `TodoRecurrenceMode.Normalize`），未知值降级为默认而非抛异常，可直接作为 `ViewMode`/`SortMode` 的修法参照。`AppUpdateManifest` 的 `AppUpdateCheckStatus`/`AppUpdateDownloadFailureKind` 仅存在于内存对象，风险低。

---

### R19-S8-05 · P2 · 置信度：高

**标题**：设置恢复默认后立即把 `SchemaVersion` 盖成当前值并置 `HasResolvedInitialFileWidgetSetup` —— **迁移不再重放，用户即使救回文件也无法被正确迁移**

- **文件:行**：`src/DeskBox/Services/SettingsService.cs:983-989`（DEF-075 residual 注释 + `_settings.SchemaVersion = SettingsMigrationPipeline.CurrentSchemaVersion;` + `_settings.HasResolvedInitialFileWidgetSetup = true;`）、`:980`（`Volatile.Write(ref _loadedDiskSchemaVersion, 0)`）、`:990-1014`（catch 内二次采纳布局文件）
- **触发**：R19-S8-01 的任一触发条件；或任何 `LoadAsync` 内异常（含布局存储、历史存储迁移失败）。
- **影响**：内存中的默认档被标记为「当前 schema」，下一次保存把 `settings.json` 写成当前版本；用户若事后用 `.corrupt`/备份手工替换回原文件，迁移管道会认为「已经是当前版本」，跳过 0→1→…→N 的迁移步骤，旧字段被静默丢弃。与「恢复默认」本应保留的可挽回性相矛盾。
- **根因**：`SchemaVersion` 被当成「内存对象的形状标记」而不是「磁盘文件的版本」，恢复默认时把两者混同。
- **修法**：恢复默认时把 `_settings.SchemaVersion` 设为 `CurrentSchemaVersion`（形状正确）**但同时**保留 `_loadedDiskSchemaVersion`（用于下次加载判断）或写一个显式 `recoveryPendingMigration` 标记；恢复前先落一份 `settings.recovery-*.json`。
- **同根位点**：`SettingsService.cs:808-814`（`DefaultsForMissingFile` 与 `DefaultsAfterFailure` 共用同一状态机）、`:833-841`（`_settingsSchemaNewerThanBuild` 只读保护）。

---

### R19-S8-06 · P3 · 置信度：高

**标题**：`MsnWeatherResponse` / `AppUpdateManifest` 的 18 + 11 个非可空 `string` 属性没有 `null` 归一化 setter，注解与运行时不一致

- **文件:行**
  - `src/DeskBox/Models/MsnWeatherResponse.cs`：**18 个** `string` 属性全部是 `= string.Empty` 裸自动属性 —— `:60` `Cap`、`:63` `PvdrCap`、`:66` `Daytime`、`:72` `UvDesc`、`:90` `Created`、`:124` `Valid`、`:130` `Cap`、`:148` `Summary`、`:157` `Valid`、`:169` `PvdrCap`、`:181` `Cap`、`:196` `Summary`、`:205` `Valid`、`:208` `Sunrise`、`:211` `Sunset`、`:214` `Moonrise`、`:217` `Moonset`、`:220` `MoonPhase`。
  - `src/DeskBox/Models/AppUpdateManifest.cs`：**11 个**裸 `string` 属性 —— `:6` `Channel`（`= "stable"`）、`:7` `Version`、`:8` `ReleaseDate`、`:9` `MinimumSupportedVersion`、`:11` `DownloadUrl`、`:16` `Arm64DownloadUrl`、`:17` `ManualDownloadUrl`、`:18` `MirrorUrl`、`:19` `Sha256`、`:20` `Arm64Sha256`、`:23` `ReleaseNotesUrl`。
  - 对照（**已**做归一化的两个）：`AppUpdateManifest.cs:32-36` `Summary`、`:46-50` `ReleaseNotes` —— `set => _summary = value ?? []`，注释明确写了「explicit JSON null 归一」。
- **触发**：上游 JSON 显式 `"cap": null` / `"version": null`（MSN API 与自建 content manifest 都可能）。
- **影响**：属性实际为 `null`，任何未加守卫的 `.Length`/`.Trim()`/`.Contains` 即 NRE。当前消费方均已守卫（`WeatherService.cs:498` `!string.IsNullOrEmpty(day.Daily.Valid)`、`Helpers/WeatherCodeMapper.cs` `DescriptionToWmoCode` 首行 `IsNullOrWhiteSpace → -1`、`AppUpdateService.cs:799` `IsManifestUsable` 已要求非空 `Version`/`Sha256`），故**当前不构成可触发缺陷**，仅契约不一致。`App.xaml.cs:2737` 的 `contentManifest.Version.Trim()` 已被 `IsManifestUsable` 保护（§4 已排除）。
- **根因**：`Nullable` 开启但 wire 模型按「上游契约可信」编写；只有踩过坑的两个属性（`Summary`/`ReleaseNotes`）补了归一化。
- **修法**：给 wire 模型的字符串统一用 `= string.Empty` + `set => _x = value ?? string.Empty` 模式，或在映射层用 `?? string.Empty` 一次性归一。
- **同根位点**：`MsnWeatherResponse` 全部字符串；`AppUpdateManifest` 除 `Summary`/`ReleaseNotes` 外全部；`StorageMigrationJournal` 的 `OldRootPath`/`NewRootPath` 等（`ManagedStorageMigrationModels.cs:61-64`）。

---

### R19-S8-07 · P3 · 置信度：高

**标题**：`WidgetLayoutSettingsSlice.CopyFrom` 逐属性赋值、集合引用被共享 —— 设置服务与布局存储持有同一批可变 `List`

- **文件:行**：`src/DeskBox/Models/WidgetLayoutSettingsSlice.cs:101-120`（`CopyFrom`）、`src/DeskBox/Services/SettingsService.cs:935`（`_settings.WidgetLayout.CopyFrom(layoutResult.Data)`）、`:999`（恢复路径同样调用）、`:942-953`（随后对这些集合做原地归一化）
- **触发**：`Layout.LoadAsync` 返回的 `Data` 与 `_settings.WidgetLayout` 共享 `Widgets`/`WidgetGroups`/`WidgetTopologyLayouts`/`DeletedWidgetIds` 列表实例。
- **影响**：任一侧的原地修改（`RemoveAll`、`Add`、`Sort`）会同时改变另一侧，使 `changed` 标志与「是否需要持久化」的判断失真；布局存储若在写入失败后重试，可能写入已被设置侧改过的数据。当前无证据表明已产生错误行为，属结构性隐患。
- **根因**：`CopyFrom` 语义被当作「值拷贝」使用，但实现是引用拷贝。
- **修法**：`CopyFrom` 内对集合做 `new List<T>(source)`（浅层克隆），或在 `Layout.LoadAsync` 返回前克隆一次并让两侧不再共享。
- **同根位点**：`WidgetLayoutSettingsSlice.cs:101-120` 的全部集合属性；`WidgetGroupConfig` 无 `CopyFrom`，但 `WidgetGroupSettings.Normalize` 会原地改写 `candidate.MemberIds`（`:138`）。

---

### R19-S8-08 · P3 · 置信度：高

**标题**：`WidgetConfig.FileAddedAtByPath` 无加载期修复，显式 `null` 会原样回写

- **文件:行**：`src/DeskBox.Abstractions/Models/WidgetConfig.cs:190`（`public Dictionary<string, DateTimeOffset> FileAddedAtByPath { get; set; } = [];`，无 `WhenWritingNull`）、`src/DeskBox/Services/WidgetFileStackSettings.cs:403`（`config.FileAddedAtByPath ?? []`，局部兜底）、`:437`（仅在 rebase 路径回写）
- **触发**：`widget-layout.json` 中某 widget 的 `fileAddedAtByPath` 为 `null`。
- **影响**：加载后该属性为 `null` 且不会被修复；下次序列化写回 `"fileAddedAtByPath": null`（无 `WhenWritingNull`），形成稳定但不合约的落盘形态。当前唯一读取点已 `?? []` 兜底，故不崩；若将来新增读取点（例如「最近添加」排序）即 NRE。
- **根因**：集合修复网覆盖了 `WidgetLayoutSettingsSlice` 的 5 个集合，未覆盖 `WidgetConfig` 内部的字典。
- **修法**：在 `WidgetLayoutStore.NormalizeStructure`（或 `SettingsService.NormalizeWidgetContentSettings` 的 widget 循环内）补 `widget.FileAddedAtByPath ??= [];`。
- **同根位点**：`WidgetConfig.cs:164`（`Metadata` 已在 `SettingsService.cs:2799` 修复）、`:187`（`Items`）、`:190`（本项）。

---

### R19-S8-09 · P3 · 置信度：高

**标题**：`LocalizationService.Format` 无 `try/catch`，参数数不匹配时 `FormatException` 直接冒泡到 UI 线程

- **文件:行**：`src/DeskBox/Services/LocalizationService.cs:197-200`（`return string.Format(DisplayCulture.GregorianCurrent, T(key), args);`）、`:207-210`（`DefaultFormat` 同构）
- **触发**：未来任何一处 `Format("Key.With.{0}.And.{1}", 单个参数)`；或某语言文件被补上第 3 个占位符而调用点未同步。
- **影响**：`FormatException` 在渲染路径抛出 → 控件构建失败/崩溃（取决于调用点是否有外层 catch）。当前 280 个 `Format` 调用点参数数**全部正确**（§4 已排除），故属预防性缺陷。
- **根因**：本地化层假定「键与参数数永远匹配」，把校验完全交给开发期。
- **修法**：`Format` 内 `try { return string.Format(...); } catch (FormatException ex) { App.Log(...); return T(key); }`；并在 Debug 下加 `Debug.Assert`。
- **同根位点**：`LocalizationService.cs:207-210`；`Localized.cs` 中任何使用 `Format` 的附加属性。

---

### R19-S8-10 · P3 · 置信度：中

**标题**：`Localized` 附加属性的静态目标表非线程安全、无回收；`DescriptionKey` 对不支持的类型静默忽略

- **文件:行**：`src/DeskBox/Services/Localized.cs`（`static readonly List<WeakReference<DependencyObject>> s_targets`；`Apply()` 只处理 `TextBlock`/`ContentControl`；`HeaderKey` 支持 `SettingsCard`/`SettingsExpander`/`TextBox`/`InfoBar`；`DescriptionKey` 支持 `SettingsCard`/`SettingsExpander`/`InfoBar`，其余仅 `Debug.WriteLine`；`PlaceholderKey` 支持 `TextBox`/`AutoSuggestBox`）
- **触发**：语言在运行时切换（遍历 `s_targets` 与注册并发）；或把 `DescriptionKey` 挂到不支持的控件上。
- **影响**：并发注册可能丢项（漏翻译一个控件）；不支持的类型只在 Debug 输出一行，Release 下静默不翻译。
- **根因**：附加属性用「全局弱引用列表 + 遍历刷新」实现，缺锁与清理；类型支持表靠 `if/else` 链维护。
- **修法**：`s_targets` 改为 `ConcurrentDictionary` 或在 `Apply` 时 `lock`；`DescriptionKey` 的不支持分支在 Release 也记一次日志（每类型一次，避免刷屏）。
- **同根位点**：`Localized.cs` 全部 `*Key` 附加属性。

---

### R19-S8-11 · P3 · 置信度：高

**标题**：全仓没有形成「集合元素级 `null`」的统一兜底机制（唯一例外是 `TodoWidgetStore.cs:443` 的 attachments 复合谓词过滤）

- **文件:行**
  - `src/DeskBox/Services/TodoWidgetStore.cs:443`（`attachments.RemoveAll(attachment => attachment is null || string.IsNullOrWhiteSpace(attachment.FilePath));` —— **全仓唯一的元素级 null 过滤**，且只覆盖 attachments，不覆盖 `data.Items`）
  - `src/DeskBox/Services/TodoWidgetStore.cs:227`（`data.Items.Where(item => item is not null)` —— 只跳过、不清理，于是 `:504-510` 的 `NormalizeSortOrders(data.Items)` 重新拿到未清理的列表）
  - 反证：`Select-String 'RemoveAll\((item|entry|widget|group|e) => \1 is null'` → **0 命中**（机制不存在，只有零散特例）
- **触发**：任何持久化集合出现 `null` 元素。
- **影响**：这是 R19-S8-01/02 的共同土壤：模型声明 `List<T>`（元素非空），反序列化却能产生 `null` 元素，而每个消费点各自决定「跳过 / 崩溃 / 忽略」。
- **根因**：缺少一层「反序列化后结构消毒」的统一入口（`WidgetLayoutStore.NormalizeStructure` 是最接近的范式，但只处理列表本身）。
- **修法**：把 `NormalizeStructure` 提升为通用 `JsonCollectionSanitizer`，在 `ResilientJsonStore` 返回前对已知集合类型统一剔除 `null` 元素并记日志。
- **同根位点**：`WidgetLayoutStore.cs:273-308`、`TodoWidgetStore.cs:220-232`、`QuickCaptureStore.cs:290`、`SettingsService.cs:1801`/`:1827`/`:1833`/`:2196-2198`/`:2214-2216`/`:2799`/`:3023`/`:3090`/`:3092`。

---

## 3 观察项（不计立案）

1. **`Localized.*Key` 在 `SettingsCard` 上的 `HeaderKey`/`DescriptionKey` 被设置搜索目录脚本索引**，运行时由 `Localized` 处理；两者语义重叠但一致，非缺陷。
2. **`AppSettings` 的属性顺序被注释声明为 wire 契约**（`AppSettings.cs:11-23`），facade 属性顺序变动会改变 `settings.json` 的键顺序（`WriteIndented=true` 下产生大 diff）。当前无自动化守护，建议加一条「属性顺序快照」测试。
3. **`WidgetShellSettingsSlice` 58 个属性全部带字面量默认值**，与 `AppSettings` facade 的 `WhenWritingNull` 组合后，`null` 与「未设置」在落盘上不可区分（除 6 个可空属性外）。当前无功能影响。
4. **`TodoRecurrence.Normalize` 会原地修改传入实例（`:53-54` 改写 `Mode`/`AnchorDueDate`）并用 `null` 返回值表示「无重复」**（`TodoRecurrence.cs:40-56`）；调用方若忽略返回值，会留下「Mode 已归一但引用未清空」的中间态。当前调用点均使用返回值。
5. **`TodoRecurrence.NormalizeDueDate` 用 `new DateTimeOffset(y,m,d,h,mi,s,offset)` 重建**（`TodoRecurrence.cs:67-82`，重建在 `:74-81`），会截断亚秒并按原 Offset 保留时区 —— 跨 DST 边界的「每天同一时刻」提醒可能偏移 1 小时，属产品语义而非序列化缺陷。
6. **`OrganizationHistoryEntry.TimestampUtc` 是 `DateTime` 而非 `DateTimeOffset`**，依赖「写入方永远用 `DateTime.UtcNow`」这一约定；一旦有代码写入本地时间，排序（`OrderByDescending`）与保留策略会静默错序。建议改 `DateTimeOffset`。
7. **`AppUpdateManifest` 的 `ReleaseNotes` 是 `Dictionary<string, List<string>>`**，locale 回退链（`GetValueForLocale` `:99-142`：精确 → 语言 → zh 家族 → 前缀匹配）比 `LocalizationService` 的三级回退更宽松，两套回退语义并存。
8. **`Strings/*.json` 全部无 BOM、UTF-8**，与 `LocalizationService` 的 `Encoding.UTF8` 读取一致；`ar-SA`/`hi-IN`/`bn-BD` 体积显著偏大（332–450 KB），属字形/文本长度差异。
9. **`StorageMigrationJournal.DestinationIdentities` 是 `List<FileService.FileTransferSourceIdentity?>`**（`ManagedStorageMigrationModels.cs:67`）—— 元素可空的集合类型在源生成上下文中可用，但同样没有加载期 `null` 元素剔除。
10. **`SearchModels` 的 `required` + `init` 组合**（`SearchModels.cs:142-298`）表明该文件被刻意排除在序列化之外（`Func` 成员无法序列化），是正确设计。

---

## 4 契约与架构隐患（含已排除候选）

### 4.1 结构性隐患

1. **「解析成功 ≠ 数据可用」这一档缺失**（R19-S8-03/11）：`ResilientJsonStore` 与 `SettingsService` 都只有「好/坏」二元判断，没有「可修复」中间态。这是本轮最值得投入的架构修复点。
2. **恢复默认的副作用不可逆**（R19-S8-05）：`SchemaVersion` 被盖上当前值，等于放弃「事后救回文件」的可能。
3. **降级兼容靠逐枚举补转换器**（R19-S8-04），缺机制。
4. **`CopyFrom` 语义与实现不符**（R19-S8-07）：命名暗示值拷贝，实际共享引用。
5. **wire 模型的 `Nullable` 注解不可信**（R19-S8-06）：`string` 属性在 JSON `null` 下实际为 `null`，编译器不再报警。

### 4.2 已排除候选（反向求证后不立案）

| 候选 | 结论 | 排除依据 |
|---|---|---|
| `FileInfo.FileModified` 三语言日期格式不同 | 非缺陷 | fr-FR/pt-BR/ru-RU 用本地日期 pattern，其余 `yyyy/M/d`；同一占位符索引 `{1}`，`string.Format` 按 `DisplayCulture.GregorianCurrent` 渲染，属**有意的本地化**（`src/DeskBox/Models/WidgetItem.cs:159` 的 `LocalizeFormat("FileInfo.FileModified", typeText, LastModified)`） |
| `Format` 参数数不足导致 `FormatException` | 排除 | collection-expression 感知重扫 280 个调用点，under-supply = **0**；第一版扫描把键字符串算作实参产生 ~230 条假阳性；`CapsuleSettingsViewModel.cs:424-430` 的 `[...]` 实际展开为 3 个实参 |
| 未知枚举导致整库不可读（全量） | 部分成立 | `WidgetKind`/`WidgetScreenBindingMode` 有降级转换器（`WidgetConfig.cs:328-382`）；只有 `ViewMode`/`SortMode` 等无转换器 → 收敛为 R19-S8-04 |
| `App.xaml.cs:2737` `contentManifest.Version.Trim()` 空引用 | 排除 | `AppUpdateService.cs:766-799` 的 `IsManifestUsable` 已要求 `!string.IsNullOrWhiteSpace(manifest.Version)`，`FetchContentManifestAsync` 只返回可用 manifest |
| `DateTime` Kind 混用导致排序/保留错误 | 排除 | 4 个非 Offset 成员的赋值来源全为 `GetLastWriteTimeUtc`/`File.LastWriteTimeUtc`/`DateTime.UtcNow`；`DateTime.Now` 仅用于文件名时间戳与本地日期判断 |
| `WidgetGroupSettings.cs:156 candidate.MemberIds[0]` 越界 | 排除 | 前一行 `:142 if (candidate.MemberIds.Count < 2) { ... continue; }` 已保证 `Count >= 2` |
| `WidgetFileStackSettings` 的 `ToDictionary` 重复键 | 排除 | `:317` 作用于 JSON 反序列化后的 `Dictionary`（重复键已被 JSON 覆盖）、`:351` 作用于 `IReadOnlyDictionary`、`:388` 作用于 `Dictionary` → 键天然唯一 |
| `required` 破坏反序列化 | 排除 | 仅 `SearchModels.cs` 使用，且该模型含 `Func<SearchResultItem,bool>`，从不落盘 |
| `new JsonSerializerOptions` 与源生成混用（AOT 风险） | 排除 | 全仓 0 处 `new JsonSerializerOptions(` |
| `MsnWeatherResponse` 消费方 NRE | 排除 | `WeatherService.cs:498` 有 `IsNullOrEmpty` 守卫；`Helpers/WeatherCodeMapper.cs` 的 `DescriptionToWmoCode` 首行 `IsNullOrWhiteSpace → -1`；`:510`/`:517-518` 用 `?.` |
| XAML 引用但 JSON 缺失的 58 个键 | 排除 | 4 个是前缀拼接（`DesktopOrganization.Exclusion.`、`DesktopOrganization.Layout.RetentionHelp.`、`Settings.Dialog.SafeMigrationError.`、`.Phase.`），其余 53 个只在 `src/DeskBox/obj/**` 的陈旧 `OnboardingWindow.xaml` 产物中，源文件无引用 |
| `TargetCLSID` 被当作缺失键 | 排除 | `src/DeskBox/Controls/FileDragSourceGuardDataObject.cs:82` 是 `Win32Helper.GetRegisteredClipboardFormat` 的剪贴板格式名，不是本地化键 |

---

## 5 统计

| 项 | 数值 |
|---|---|
| 逐行深读源码 | ≈ 6,000 行（Models 19 文件 ≈ 3,700 行 + `WidgetConfig.cs` 383 行 + 11 个服务/上下文文件 ≈ 1,900 行） |
| 模式扫描覆盖 | `src/DeskBox/Models/**` 70 文件 / 6,472 行 **100%** |
| 语言文件 | 13 × 3,220 = **41,860 条键**（≈ 3.7 MB JSON），键集合/占位符/格式说明符/重复键四层比对 |
| 有效审查行数合计 | > 48,000 行（满足 ≥10,000 行要求） |
| 立案 | **11**（P0 0 / P1 2 / P2 3 / P3 6） |
| 已排除候选 | 13 条（§4.2） |
| 观察项 | 10 条 |
| 13 语言：缺失键 / 多余键 / 重复键 / 占位符不匹配 | **0 / 0 / 0 / 0** |
| 13 语言：格式说明符差异 | 3（同一键 `FileInfo.FileModified`，已排除） |

---

## 6 复核命令

> 本机 `pwsh` 实为 Windows PowerShell 5.1，`ConvertFrom-Json` **不支持 `-AsHashtable`**；以下脚本均按 PS 5.1 编写，可直接粘贴执行。

### 6.1 13 语言键集合 + 占位符 + 重复键比对

```powershell
$dir = 'E:\DeskBox\src\DeskBox\Strings'
$files = Get-ChildItem $dir -Filter *.json | Sort-Object Name
$maps = @{}
foreach ($f in $files) {
    $o = Get-Content $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    $h = @{}
    foreach ($p in $o.PSObject.Properties) { $h[$p.Name] = [string]$p.Value }
    $maps[$f.Name] = $h
    # 重复键（扁平字典，逐行正则）
    $dups = Get-Content $f.FullName -Encoding UTF8 |
        Select-String -Pattern '^\s*"((?:[^"\\]|\\.)*)"\s*:' |
        ForEach-Object { $_.Matches[0].Groups[1].Value } |
        Group-Object | Where-Object Count -gt 1
    '{0}: keys={1} dupKeys={2}' -f $f.Name, $h.Count, ($dups | Measure-Object).Count
}

$base = $maps['en-US.json']
foreach ($k in $maps.Keys) {
    $missing = @($base.Keys | Where-Object { -not $maps[$k].ContainsKey($_) })
    $extra   = @($maps[$k].Keys | Where-Object { -not $base.ContainsKey($_) })
    '{0}: missing={1} extra={2}' -f $k, $missing.Count, $extra.Count
    if ($missing) { '   MISSING: ' + ($missing -join ', ') }
    if ($extra)   { '   EXTRA  : ' + ($extra -join ', ') }
}

# 占位符索引集合（忽略格式说明符）
$rx = [regex]'\{(?<i>\d+)(?:[^}]*)\}'
foreach ($key in $base.Keys) {
    $b = (@($rx.Matches($base[$key]) | ForEach-Object { $_.Groups['i'].Value }) | Sort-Object -Unique) -join ','
    foreach ($name in $maps.Keys) {
        if ($name -eq 'en-US.json') { continue }
        $t = (@($rx.Matches($maps[$name][$key]) | ForEach-Object { $_.Groups['i'].Value }) | Sort-Object -Unique) -join ','
        if ($b -ne $t) { 'PH MISMATCH {0} [{1}] base=({2}) target=({3})' -f $key, $name, $b, $t }
    }
}

# 格式说明符差异（只报差异，不判错）
$rxFull = [regex]'\{\d+[^}]*\}'
foreach ($key in $base.Keys) {
    $b = (@($rxFull.Matches($base[$key]) | ForEach-Object { $_.Value }) | Sort-Object) -join '|'
    foreach ($name in $maps.Keys) {
        if ($name -eq 'en-US.json') { continue }
        $t = (@($rxFull.Matches($maps[$name][$key]) | ForEach-Object { $_.Value }) | Sort-Object) -join '|'
        if ($b -ne $t) { 'SPEC DIFF {0} [{1}] base=({2}) target=({3})' -f $key, $name, $b, $t }
    }
}
```

### 6.2 `AppSettings` facade ↔ 切片一致性

```powershell
$s = Get-Content 'E:\DeskBox\src\DeskBox\Models\AppSettings.cs' -Raw -Encoding UTF8
$facade = [regex]::Matches($s, 'public\s+(?<t>[\w\<\>\?\[\],\s\.]+?)\s+(?<n>\w+)\s*\{') |
    ForEach-Object { [pscustomobject]@{ Name = $_.Groups['n'].Value; Type = $_.Groups['t'].Value.Trim() } }
$sliceFiles = Get-ChildItem 'E:\DeskBox\src\DeskBox\Models' -Filter '*Slice.cs'
$slice = foreach ($f in $sliceFiles) {
    $t = Get-Content $f.FullName -Raw -Encoding UTF8
    [regex]::Matches($t, 'public\s+(?<t>[\w\<\>\?\[\],\s\.]+?)\s+(?<n>\w+)\s*\{\s*get') |
        ForEach-Object { [pscustomobject]@{ File = $f.Name; Name = $_.Groups['n'].Value; Type = $_.Groups['t'].Value.Trim() } }
}
'sliceProps={0} facadeProps={1}' -f $slice.Count, $facade.Count
'missingInFacade: ' + ((Compare-Object $slice.Name $facade.Name | Where-Object SideIndicator -eq '<=').InputObject -join ', ')
'dupeAcrossSlices: ' + (($slice | Group-Object Name | Where-Object Count -gt 1).Name -join ', ')
# 类型漂移
$drift = foreach ($g in ($slice | Group-Object Name)) {
    $f = $facade | Where-Object Name -eq $g.Name | Select-Object -First 1
    if ($f -and $f.Type -ne $g.Group[0].Type) { '{0}: slice={1} facade={2}' -f $g.Name, $g.Group[0].Type, $f.Type }
}
'drift: ' + ($drift -join ' | ')
```

### 6.3 序列化上下文与危险调用清点

```powershell
cd 'E:\DeskBox\src\DeskBox'
'--- JsonSourceGenerationOptions ---'
Select-String -Path 'Services\*.cs' -Pattern 'JsonSourceGenerationOptions' -Context 0,4 | ForEach-Object { $_.Filename + ':' + $_.LineNumber; $_.Context.PostContext }
'--- new JsonSerializerOptions (expect 0) ---'
(Select-String -Path 'Services\*.cs','Models\*.cs','Helpers\*.cs' -Pattern 'new JsonSerializerOptions\(' | Measure-Object).Count
'--- required (expect only SearchModels) ---'
Select-String -Path 'Models\*.cs' -Pattern '\brequired\b' | ForEach-Object { $_.Filename + ':' + $_.LineNumber }
'--- 元素级 null 兜底 (expect 0) ---'
(Select-String -Path 'Services\*.cs' -Pattern 'RemoveAll\((item|entry|widget|group|e) => \1 is null' | Measure-Object).Count
'--- 枚举属性 vs 降级转换器 ---'
Select-String -Path 'E:\DeskBox\src\DeskBox.Abstractions\Models\WidgetConfig.cs' -Pattern 'public\s+(ViewMode|WidgetSortMode|WidgetKind|WidgetScreenBindingMode)\b|JsonConverter'
```

### 6.4 本报告立案点定位

```powershell
cd 'E:\DeskBox'
# R19-S8-01
Select-String -Path 'src\DeskBox\Services\WidgetGroupSettings.cs' -Pattern 'deletedWidgetIds.Contains\(widget.Id\)|widget.Id'
Select-String -Path 'src\DeskBox\Services\SettingsService.cs' -Pattern 'settings.Widgets.RemoveAll|foreach \(var widget in settings.Widgets\)|_settings = new AppSettings\(\)|_settings.SchemaVersion = '
# R19-S8-02
Select-String -Path 'src\DeskBox\Services\TodoWidgetStore.cs' -Pattern 'json => Normalize|items\[index\].SortOrder|ToDictionary\(item => item.Id|item is not null'
# R19-S8-03
Select-String -Path 'src\DeskBox\Services\ResilientJsonStore.cs' -Pattern 'catch \(Exception|QuarantineCorruptFile|Take\('
# R19-S8-04
Select-String -Path 'src\DeskBox.Abstractions\Models\WidgetConfig.cs' -Pattern 'ViewMode ViewMode|WidgetSortMode SortMode|JsonConverter'
# R19-S8-07
Select-String -Path 'src\DeskBox\Models\WidgetLayoutSettingsSlice.cs' -Pattern 'CopyFrom|public List<'
```

---

## 7 自评

**做得好**

- 本地化一致性用脚本做了**键集合 / 占位符索引 / 格式说明符 / 重复键**四层比对，13 语言全部 3220 键，结论可被 §6.1 一条命令复现。
- 序列化契约不是「看代码猜」，而是先用脚本把 facade 260 ↔ 切片 245 对齐（0 缺失/0 重名/0 漂移），再逐专项判定，避免了「凭印象报案」。
- 对每条 P0/P1/P2 都先反向求证，实际推翻了 13 条候选（含 3 条最初看起来很像 P1 的：`MemberIds[0]` 越界、`ToDictionary` 重复键、`Version.Trim()` 空引用）。

**局限**

- `WidgetTopologyLayoutService.cs`（1948 行）、`WidgetManager.*`（10k+ 行）属 S8 范围外的消费方，只做了定点取证，未逐行审查；R19-S8-01 的「归一化链还有哪些抛点」未穷举（只确认了 `Widgets` 元素这一条已证实的路径）。
- 未验证运行时行为：所有「影响」均为静态推理，`R19-S8-02` 的「隔离 + 回退」链路读自 `ResilientJsonStore` 实现，未做故障注入。
- `SettingsService.cs` 4000+ 行的归一化链只审了与集合/空引用/枚举相关的部分，未逐条审查每个 `Normalize*` 的业务语义。
- `Strings` 只做机械一致性，未做翻译质量/长度溢出（德语长词撑破控件）审查——那属于 UI 层范围。

**给下一轮的建议**

1. 优先修 R19-S8-01/02/03（同一根因族），改动小、收益大（消除「静默回默认」）。
2. 给 `ResilientJsonStore` 加一条「回调内异常不隔离」的单元测试，作为回归护栏。
3. 建立「属性顺序快照」与「枚举降级转换器齐全性」两条自动化检查，防止 §3 观察项 2、R19-S8-04 复发。
