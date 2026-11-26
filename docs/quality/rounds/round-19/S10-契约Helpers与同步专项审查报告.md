# Round 19 · S10 契约层 / Helpers / 同步·云备份·迁移 / 本地化资源一致性 专项审查报告

- 审查对象：DeskBox（`E:\DeskBox`），Windows / C# / WinUI 3 / .NET 10 Native AOT
- 审查轮次：Round 19，编号 S10
- 审查方式：**纯静态**。未运行应用、未运行测试、未执行被测代码；只做文件读取 + `Select-String` / `rg` 集合运算。
- 未读取 `docs/quality/**` 下任何既有结论（含同轮 S1–S4 报告与 `LEAD-VERIFICATION.md`）；本报告全部结论从源码重新推导。
- 未修改任何源码 / 配置；本文件是本 SubAgent 唯一写入物。

---

## 0 摘要

本轮在 S10 范围内共立案 **11 条**：**P1 × 1、P2 × 3、P3 × 7**，无 P0。

三条最值得复核的结论：

1. **R19-S10-01（P1）** 云备份把"上传成功"当成"上传可用"：`VerifyUploadAsync` 失败或服务端不返回长度时仍走 `ApplyRetentionAsync`，而保留策略的排序准则是"服务器 `LastModified` 最新"，于是被删掉的恰好是唯一完好的旧快照。连续 `RetentionCount` 次未校验成功的上传会把远端清成全是坏快照，而 UI 只报成功。
2. **R19-S10-02（P2）** `SettingsMigrationService.Migration_12_To_13`（`:600`）对 `WidgetTopologyLayouts` 裸取 `.Count`。`schemaVersion = 12` 且该字段为 `null` 的文件会让迁移链**永久停在 v12**（每启动一次重试一次、失败一次），v13–v15 的语义修正永不生效。
3. **R19-S10-03（P2）** 延迟物化拖放在**写完成功回执之后**才发现导入忙，于是删掉刚物化的文件却不回写回执——app-link / shell-namespace 分支上源端已被告知"已创建链接"。

本地化专项（§1.3）结论是**基本健康**：13 个语言文件键集合 100% 一致（各 3,220 键，缺失 0 / 多出 0 / 重复 0），**格式化占位符集合 0 处不一致**，**代码引用了但 en-US 缺失的键 0 个**，全仓仅 2 处硬编码 UI 文本（都是按键帽标签）。唯一系统性问题是 **279 个键（8.7%）在代码中无任何引用**，×13 语言 = 3,627 条陈旧字符串（R19-S10-06，P3）。

序列化契约（§4.1）同样基本健康：范围内 14 处 `JsonSerializer.*` 调用全部显式传入 `JsonTypeInfo` / `JsonSerializerContext`，**未发现无上下文的反射序列化**；全仓仅 2 处 `new JsonSerializerOptions { … }`，都在 `WidgetStyleBackupProjection.cs`，且该路径**没有任何 AOT 冒烟覆盖**（R19-S10-09，覆盖空白，非已证缺陷）。

---

## 1 覆盖率声明

### 1.1 范围核对

| 范围 | 实际文件数 | 状态 |
|---|---|---|
| `src/DeskBox/Contracts/**` | 26 个 `.cs` | 全部枚举存在；2 个通读（`BackupOptionKinds.cs` 61、`IAppearanceSettings.cs` 504），其余按接口签名 + 交叉引用抽查 |
| `src/DeskBox.Abstractions/**` | 11 个 `.cs` + `README.md` + 2 个 lock | 文件清单核对完成；**未通读**（见 §1.4 空白） |
| `src/DeskBox/Helpers/**` | 55 个 `.cs` | 8 个通读（约 3,500 行），`NativeDropTarget.cs` 读 482–1120 / 2085–2392，其余模式扫描 100% 覆盖 |
| 同步 / 云备份 / 迁移 | 23 个指定文件（全部存在，无 MISSING） | 19 个通读，`DeskBoxDataBackupService.cs` 读成员索引 + 恢复核心（约 1,400 / 3,885 行） |
| `src/DeskBox/Strings/*.json` | 13 个文件 × 3,222 行 / 3,220 键 | **100% 程序化比对**（键集合、占位符集合、占位符多重集、空值、重复键、代码→键反向核对） |

范围外但为完成取证而读的支撑文件：`src/DeskBox/Services/LocalizationService.cs`(581)、`Localized.cs`(338)、`ResilientJsonStore.cs`(605)、`SettingsService.cs`(部分)、`RecoverySnapshotPeek.cs`(部分)、`App.xaml.cs`(1180–1290)、`Platform/Win32Helper.cs`(3112–3147)、`Sync/SyncProjection.cs`(160–203)、`Services/DeviceIdentity.cs`(82)、`Views/SettingsWindow.CloudBackup.cs`(380–386)。

### 1.2 模式扫描 N/N

扫描脚本 `C:\Users\simon\AppData\Local\Temp\dbx-s10-scan.ps1`（30 个模式），作用域 = `src\DeskBox\Contracts/**` + `src\DeskBox\Helpers/**` + `src\DeskBox.Abstractions/**` 全部 `.cs` + 上述 23 个 Services 文件 = **117 个文件，100% 覆盖**。命中明细 dump 于 `C:\Users\simon\AppData\Local\Temp\dbx-s10-sites.txt`。

| # | 模式 | 命中数（文件数） | 处置 |
|---|---|---|---|
| P01 | `async void` | 0 (0) | — |
| P02 | `Task.Run` | 11 (7) | 逐条核对，均在 `Bounded*` / MTA 物化 / STA 代理内，有界 |
| P03 | `ConfigureAwait` | 16 (5) | 均在 Helpers 库式代码，正确 |
| P04 | `catch (Exception` | 120 (36) | 逐条分类：日志+降级为主；见 R19-S10-03/11 相关路径 |
| P05 | 裸 `catch` | 8 (3) | 全为 best-effort 临时文件删除（`NativeDropTarget` :2045/:2054/:2185/:2322/:2328、`BackupRestoreActions:148`、`ManagedStorageMigrationService:537/:581`），接受 |
| P06 | `?.Invoke` | 25 (8) | 事件在 `LocalizationService:143-162`、`CloudBackupService:749-756` 已按 `GetInvocationList()` 隔离；其余为单订阅者回调 |
| P07 | `+=` 事件订阅 | 29 (12) | 配对性抽查通过（`BackupSettingsCoordinator` ctor/Dispose 对称） |
| P08 | `IDisposable` | 13 (11) | 见 §3.4 |
| P09 | `GC.SuppressFinalize` | 0 (0) | — |
| P10 | `static` 可变状态 | 38 (14) | 见 §3.1 / R19-S10-10 |
| P11 | `DateTime.Now` | 5 (1) | 全在 `DeskBoxDataBackupService.cs`，见 R19-S10-07 |
| P12 | `DateTimeOffset.UtcNow` | 1 (1) | `CloudBackupService`（正确） |
| P13 | `ToLower()`/`ToUpper()` 无文化 | 0 (0) | — |
| P14 | `string.Format` 文化敏感 | 0 (0) | `LocalizationService.Format` 显式传 `DisplayCulture.GregorianCurrent` |
| P15 | `Path.Combine` | 115 (18) | 抽查无「`Path.Combine` 后接绝对路径」陷阱 |
| P16 | 路径字符串 `+` | 14 (6) | 除 `ShellClipboardHelper:364`（NUL 分隔列表，正确）外全为**注册表键路径**，`Path.Combine` 反而不适用 → 非缺陷（§4.2） |
| P17 | `File.Exists`/`Directory.Exists` | 121 (23) | TOCTOU 逐条评估：均为「先判后操作且操作本身幂等/有异常兜底」 |
| P18 | `lock (this)` | 0 (0) | — |
| P19 | `Thread.Sleep` | 1 (1) | `ShellClipboardHelper:418`，5×5ms 重试，可接受 |
| P20 | `.Result` / `.Wait()` | 5 (1) | **假阳性**：`ShellContextMenuProxy` 的 record 属性 `Result` 与枚举值 `ProtocolKind.Result`（§4.2） |
| P21 | 火忘 `_ =` | 25 (10) | 逐条核对，均有内部 try/catch 或日志 |
| P22 | `JsonSerializer` | 14 (6) | 全部显式传 context（§4.1） |
| P23 | `JsonIgnore`/`JsonPropertyName` | 14 (1) | 单一文件，一致 |
| P24 | `JsonSerializerContext` | 4 (4) | 另有 2 个在 Services 内（`LocalizationService:574`、`DeskBoxDataBackupService:3768`） |
| P25 | `ObservableCollection` | 0 (0) | — |
| P26 | `GetAwaiter().GetResult()` | 0 (0) | — |
| P27 | `Environment.CurrentDirectory` | 0 (0) | — |
| P28 | `Encoding.Default`/`ASCII` | 0 (0) | — |
| P29 | `int.Parse`/`long.Parse` | 5 (4) | 4 处 `TryParse`（图标索引等，宽松可接受）；`WebDavBackupTransport:291` 显式 `NumberStyles.Integer, CultureInfo.InvariantCulture`（正确） |
| P30 | 无格式 `ToString()` | 24 (12) | 抽查均为日志/诊断文本 |

**扫描结论：30/30 模式已覆盖，无 `async void`、无 `GC.SuppressFinalize`、无 `lock(this)`、无 `GetAwaiter().GetResult()`、无 `Environment.CurrentDirectory`、无 `Encoding.Default/ASCII`。**

### 1.3 本地化资源一致性差异表

脚本：`C:\Users\simon\AppData\Local\Temp\dbx-s10-loc.ps1`（键集合/占位符/空值/重复键）、`dbx-s10-dead.ps1` + `dbx-s10-dyn.ps1`（引用度）。

**(a) 键集合比对（基准 en-US，3,220 键）**

| 语言 | 键数 | 缺失 | 多出 | 重复键 | 空/空白值 | 占位符键数 |
|---|---|---|---|---|---|---|
| en-US | 3220 | — | — | 0 | 0 | 354 |
| zh-CN | 3220 | 0 | 0 | 0 | 0 | 354 |
| zh-TW | 3220 | 0 | 0 | 0 | 0 | 354 |
| ja-JP | 3220 | 0 | 0 | 0 | 0 | 354 |
| de-DE | 3220 | 0 | 0 | 0 | 0 | 354 |
| es-ES | 3220 | 0 | 0 | 0 | 0 | 354 |
| fr-FR | 3220 | 0 | 0 | 0 | 0 | 354 |
| pt-BR | 3220 | 0 | 0 | 0 | 0 | 354 |
| ru-RU | 3220 | 0 | 0 | 0 | 0 | 354 |
| ar-SA | 3220 | 0 | 0 | 0 | 0 | 354 |
| hi-IN | 3220 | 0 | 0 | 0 | 0 | 354 |
| bn-BD | 3220 | 0 | 0 | 0 | 0 | 354 |
| ko-KR | 3220 | 0 | 0 | 0 | 0 | 354 |

**缺失合计 0 / 多出合计 0。** 每个文件的行首键正则计数 == 反序列化后键数（证明无重复键被 JSON 解析静默吞掉）。

**(b) 格式化占位符比对（12 个非英文语言 vs en-US）**

- **占位符集合不一致：0 处。** 不存在「en-US 有 `{0}{1}`、某语言只有 `{0}`」这类会抛 `FormatException` 的缺陷。
- **占位符多重集/顺序不一致：44 处**，全部是自然语序差异，**判定为非缺陷**（明细见 §4.2 已排除候选 E9）。示例：
  - `Widget.MovedToFolder`：en-US `"Moved {1} item(s) to {0}"`（`{0}`=文件夹、`{1}`=数量），zh-CN/zh-TW/ru-RU/ko-KR 用 `"{0} … {1} 项"`，两边语义都正确；
  - `Widget.CopiedToFolder`：同上 4 语言；
  - `Widget.Error.FileWidgetPathConflictContainsOther` / `.Unresolvable` / `.InsideOther`：bn-BD、hi-IN、ja-JP、ko-KR、zh-CN、zh-TW 用 `{0}|{1}`；
  - `Widget.Group.MemberPosition` / `Widget.Group.Position`：bn-BD、hi-IN、ja-JP、ko-KR 用 `{0}|{2}|{1}`（ja-JP 实际值 `"{0}、{2} 件中 {1} 件目"`，日语语序正确）；
  - `Widget.ImportPartialFailure`（bn-BD、hi-IN、ja-JP、ko-KR）、`Widget.Empty.ManagedText`（bn-BD、de-DE、hi-IN、ja-JP、ko-KR）、`DesktopOrganization.Result.SuccessBody`（bn-BD）。
  - 反例核对：`Settings.Dialog.SafeMigrationProgress` 在**全部 13 个文件**里都是 `{2}|{3}|{0}|{1}`，说明作者对占位符顺序是有意识控制的。

**(c) 代码 → 键 反向核对**

- 扫描 984 个 `.cs`/`.xaml`（排除 `obj`/`bin`/`AppPackages`），349,847 行，提取 **1,798 个被引用的键**。
- 提取正则：`(?:\bT|\bFormat|\bDefaultText|\bDefaultFormat)\s*\(\s*"([^"\\]+)"`，加 XAML `\b(?:Localized\.)?(?:Key|HeaderKey|DescriptionKey|ToolTipKey|PlaceholderKey|AutomationNameKey)\s*=\s*"([^"\\]+)"`，再以 `^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$` 过滤。
- **引用了但 en-US 中不存在的键：0 个。**
- 硬编码 UI 文本扫描（`.Text|.Content|.Title|.Header|.Description|.Message|.PlaceholderText|.ToolTipText|.Subtitle|.Name = "…"` 及 `new TextBlock/MenuFlyoutItem{Text=…}`）：全仓**仅 2 处**，均为按键帽标签（`src\DeskBox\Views\Dialogs\HotkeyRecorderDialog.xaml.cs:409` `Ctrl`、`:419` `Shift`），非缺陷。**结论：应用未硬编码面向用户的英文文案，本地化纪律成立。**

**(d) 键 → 代码 引用度**

- 3,220 键中 2,558 键以字面量形式出现；347 键由动态点前缀字面量解释（如 `"Weather.Condition."`）；再加 25 键由插值/拼接前缀解释（`DesktopOrganization.Category.`、`DesktopOrganization.Subtype.`、`Widget.Stack.Category.` 等）。
- **最终 279 键（8.7%）在 `src\` 全语料（`.cs`/`.xaml`/`.md`/`.json`，排除 `Strings`）中无任何出现** → R19-S10-06。清单：`C:\Users\simon\AppData\Local\Temp\dead_final.txt`。
- 13 个候选被二次核对排除（作为更长键的子串或出现在注释中）：`Clipboard.ContentLabel`、`Clipboard.Path`、`Todo.Due.Overdue`、`Todo.Reminder.SnoozedUntil`、`Widget.MoveToFolderFailed`、`Widget.DeleteWidgetFailed`、`Widget.Error.FileWidgetPathConflict`、`QuickCapture.ClearDataDescription`、`QuickCapture.ClearRecentDescription`、`Search.Todo.Due`、`Size.Unit.Bytes`、`Glance.Instances.MasterOff`、`Widget.Stack.Enable`。
- 抽样人工确认死键（ripgrep 确认只出现在 `src\DeskBox\Strings\*.json`）：`Widget.MovedToDesktop`、`Widget.ItemCount`、`Todo.ClearAll`、`Todo.OpenSettings`、`Music.OpenSettings`、`Todo.Menu.MarkRed`、`Tray.HideAll`、`Tray.UpdateOpenSettings`、`Onboarding.Step1.Title`、`Widget.Group.MemberPosition`、`Language.Chinese`、`Pomodoro.Phase.Break`、`Common.Continue`、`Common.Items`、`Common.Failed`。对照：`Tray.ShowAll` **在用**（`src\DeskBox\Views\OnboardingWindow.TaskFlow.cs:271`、`:477`），而 `Tray.HideAll` 不用；实际托盘项使用 `Tray.OrganizeDesktop/Settings/OpenManagedStorage/UpdateAvailable/Exit/Tooltip*/UpdateAvailable*/UpdateDownloadedMessage/UpdateInstallNow/UpdateViewNotes/FullyElevatedNotice.*`（`src\DeskBox\App.Tray.cs:42,77,87,97,108,166,1215,1236,1242-1243,1249,1254,1267,1272-1273`；`src\DeskBox\App.xaml.cs:3706-3707,3724,3727,3756-3757,3785,3788,5150-5151`）。

> 扫描纪律提醒：仓库根目录存在非 `src` 的源码副本（`.workbuddy-ai\tmp\backup-20260924-003607\`、`.tmp-test\backup-r17\`）。所有统计均严格限定 `src\`，否则数字会虚高。

### 1.4 深读清单与空白

**通读（逐行读完）—— 合计约 11,700 行**

| 文件 | 行数 |
|---|---|
| `src\DeskBox\Services\LocalizationService.cs` | 581 |
| `src\DeskBox\Services\Localized.cs` | 338 |
| `src\DeskBox\Services\CloudBackupService.cs` | 853 |
| `src\DeskBox\Services\WebDavBackupTransport.cs` | 312 |
| `src\DeskBox\Services\ICloudBackupTransport.cs` | 50 |
| `src\DeskBox\Services\CloudBackupSettingsPolicy.cs` | 147 |
| `src\DeskBox\Services\CloudBackupDomains.cs` | 188 |
| `src\DeskBox\Services\DataBackupSettingsPolicy.cs` | 139 |
| `src\DeskBox\Services\ResilientJsonStore.cs` | 605 |
| `src\DeskBox\Services\SyncOutboxStore.cs` | 170 |
| `src\DeskBox\Services\SyncRevisionsStore.cs` | 138 |
| `src\DeskBox\Services\SyncStateStore.cs` | 169 |
| `src\DeskBox\Services\SettingsMigrationService.cs` | 855 |
| `src\DeskBox\Services\ManagedStorageMigrationService.cs` | 629 |
| `src\DeskBox\Services\WidgetStyleBackupProjection.cs` | 506 |
| `src\DeskBox\Services\BackupRestoreActions.cs` | 219 |
| `src\DeskBox\Services\BackupSettingsCoordinator.cs` | 169 |
| `src\DeskBox\Services\RestoreMachineLocalPathRebase.cs` | 186 |
| `src\DeskBox\Services\PostRestoreRecoverySummary.cs` | 44 |
| `src\DeskBox\Services\BackupBackend.cs` | 48 |
| `src\DeskBox\Services\DispatcherBackupTimer.cs` | 33 |
| `src\DeskBox\Helpers\BoundedStaOperationRunner.cs` | 250 |
| `src\DeskBox\Helpers\NativeDropMaterializationWorker.cs` | 281 |
| `src\DeskBox\Helpers\BoundedBackgroundWorkScheduler.cs` | 104 |
| `src\DeskBox\Helpers\ShellUiForegroundMonitor.cs` | 142 |
| `src\DeskBox\Helpers\ExplorerLaunchCircuitBreaker.cs` | 234 |
| `src\DeskBox\Helpers\ElevatedFileLauncher.cs` | 581 |
| `src\DeskBox\Helpers\ShellClipboardHelper.cs` | 563 |
| `src\DeskBox\Contracts\BackupOptionKinds.cs` | 61 |
| `src\DeskBox\Contracts\IAppearanceSettings.cs` | 504 |

**分段深读**：`src\DeskBox\Helpers\NativeDropTarget.cs` 482–1120、2085–2392（约 1,200 / 2,392 行）；`src\DeskBox\Services\DeskBoxDataBackupService.cs` 成员索引全量 + `ApplyPendingRestoreAsync`(1268–1389)、`ApplyScopedRestoreCoreAsync`(1399–1578)、`TryRecoverStrandedRollback`(2500–2551)、`PruneStalePreRecoveryParkedDirectories`(2561–2595)、`HasUserDocuments`(2617+) 等约 1,400 / 3,885 行。

**程序化全量覆盖**：13 个本地化 JSON（41,886 行 / 3,220 键 × 13）；30 个模式 × 117 个文件；984 个 `.cs`/`.xaml` 的键引用度（349,847 行）。

**未覆盖空白（诚实声明，均不影响已立案结论）**

1. `src\DeskBox.Abstractions\**`（11 个 `.cs`，合计约 700 行）**未通读**——只做了文件清单与交叉引用核对。该目录是纯契约（接口 / 记录 / 枚举），无 I/O、无并发、无序列化，风险面低。
2. `src\DeskBox\Contracts\**` 26 个文件中 24 个未通读（`CapsuleOptionKinds.cs` 248、`FileStackOptionKinds.cs` 160、`IFeatureWidgetsSettings.cs` 141、`IInteractionSettings.cs` 119、`QuickCaptureOptionKinds.cs` 95、`ISearchSettings.cs` 81、`IManagedStorageSettings.cs` 81、`WeatherOptionKinds.cs` 82、`TodoOptionKinds.cs` 67、`PerformanceOptionKinds.cs` 74、`IQuickCaptureSettings.cs` 79、`ITodoSettings.cs` 71 等）。仅按「是否为纯常量/纯接口」抽查。
3. 以下 Helpers 未通读（仅模式扫描覆盖）：`IconHelper.cs` 2,705、`ShortcutNativeBackend.cs` 1,112、`ShellThumbnailProxy.cs` 977、`ShellContextMenuProxy.cs` 908、`ShortcutHelper.cs` 769、`WidgetTextShadow.cs` 733、`ExplorerQuickAccessHelper.cs` 612、`ShellNewMenuHelper.cs` 569、`WindowsLocationHelper.cs` 330、`MusicVolumeNativeBackend.cs` 332、`WeatherCodeMapper.cs` 328、`QuickAccessNativeBackend.cs` 305、`ExplorerShellLaunchService.cs` 289、`RecycleBinNativeBackend.cs` 263、`WicBuiltInThumbnailDecoder.cs` 264、`ShellOpenWithHelper.cs` 239 及其余约 33 个小组件。
4. `src\DeskBox\Helpers\NativeDropTarget.cs` 的 1–481 与 1121–2084 未读（拖放初始化 / 拖拽视觉 / 路径提取辅助）。
5. `src\DeskBox\Services\DeskBoxDataBackupService.cs` 的清单/快照/归档构造段（约 2,400 行）仅按成员签名与调用点核对，未逐行读。

---

## 2 缺陷清单

### R19-S10-01 · P1 · 置信度 中 — 未通过校验的上传仍被标记成功，并立即按"服务器时间最新"执行远端保留删除

- **文件:行**：`src\DeskBox\Services\CloudBackupService.cs:346-371`（判定 + 无条件继续）、`:720-747`（保留删除）、`:596-616`（`VerifyUploadAsync`，判定在 `:604`）
- **触发条件**：远端 PUT 返回 2xx 但落盘内容被截断 / 被同名旧对象顶替（配额超限、反向代理缓存、WebDAV 服务器 bug、`Content-Length` 未生效）。判定是 `if (found is { } entry && (entry.Length is null || entry.Length == expectedBytes)) return true;`（`:604-607`），并且 `:601-603` 的注释**明确把这个取舍写下来了**："A server that reports no length can't be size-checked — presence alone still catches the 'never landed' case and never flags the run as unverified." 也就是说：**服务端只要不返回 `getcontentlength`，校验就永远是"通过"，一次也不会被标成 unverified**。返回长度不符时则重试 3 次（`VerificationRetryDelayMs = [800,2000,4000]`）后 `uploadVerified = false`。
- **影响**：`:356-369` 的保留清理**与 `uploadVerified` 无关**，只在 `cancellationToken.IsCancellationRequested` 时跳过。`ApplyRetentionAsync` 按 `LastModified ?? ParseSnapshotTimestamp` 降序排序后 `Skip(Math.Max(1, RetentionCount))` 删除尾部（`:739`）——刚上传的坏快照 `LastModified` 最新因而被保留，**被删的是唯一完好的旧快照**。连续 `RetentionCount` 次未校验成功的上传后，远端只剩 `RetentionCount` 个坏快照，全部好快照由本机自己删除。UI 侧只看到"上传成功"（`CloudBackupRunCompletedInfo.UploadUnverified` 仅用于提示/日志，`MarkSuccessAsync` 照常刷新 `LastSuccessUtc`，因此调度器认为一切正常，不会更早重试）。
- **根因**：把"HTTP 传输成功"当成"备份可用"，并且保留策略的作用域是"全部远端快照"而没有排除"本次未校验通过"的那一个；`entry.Length is null` 被当作正向证据而非未知。
- **修法**：
  1. `uploadVerified == false` 时跳过 `ApplyRetentionAsync`（至少不得删除本次上传之前的最后一个完好快照）；
  2. 把 `entry.Length is null` 归类为"未校验"而不是"校验通过"；
  3. 在 `CloudBackupRunCompletedInfo` 之外，让 `MarkSuccessAsync(options, uploadVerified:false)` 记录一个"降级成功"状态，供 UI 明确提示"备份可能不完整"。
- **同根位点**：`:739` 的 `Skip(Math.Max(1, options.RetentionCount))`（只防"全删"，不防"删好的"）；`:731-733` 的排序准则；`:477-498` `ListRemoteSnapshotsAsync` 使用**相反**的排序准则（R19-S10-05）。

---

### R19-S10-02 · P2 · 置信度 高 — `Migration_12_To_13` 对 `WidgetTopologyLayouts` 无空值防护，设置迁移链永久停在 v12

- **文件:行**：`src\DeskBox\Services\SettingsMigrationService.cs:600`（`if (settings.WidgetTopologyLayouts.Count == 0)`）
- **触发条件**：`settings.json` 的 `schemaVersion` 为 12，且 `widgetTopologyLayouts` 显式为 `null`。可达路径：(a) 用户/外部工具手改；(b) 更现实的一条——`RunMigrationsOnCopy` 在 `:140` 把 `working.SchemaVersion` 设为"最后成功版本"，而 11→12 步骤在 `:393` 用 `??= []` 初始化该集合，若 11→12 中途抛异常（例如 `IsDegenerateId` 之后的某次字典操作），`SchemaVersion` 停留在 12 而集合可能仍为 `null`；(c) 反序列化旧版导出的设置片段。
- **影响**：`NullReferenceException` → `:75-142` 的 per-step `catch` 记日志并 `break`，`AnyApplied` 保持。本次启动后 SettingsService 以 v12 回写文件。**下一次启动重跑同一迁移、同一异常**，于是 v13（拓扑键 v4 重写）、v13→14（FileStacks 语义修正）、14→15 永不执行，且每次启动多一条错误日志。用户侧表现为"某些设置项改了不生效 / 重启后回退"，且无任何可见错误提示。
- **根因**：迁移步骤假设 `settings.WidgetTopologyLayouts` 非空。11→12 的 `??= []` 只覆盖了它自己的入口，没有建立"进入 12→13 时该集合非空"的不变式；而 `catch → break` 的策略把"某一步永久失败"放大成"整条链永久停摆"。
- **修法**：`:600` 改为 `if ((settings.WidgetTopologyLayouts ??= []).Count == 0)`。更根本的：把 `catch → break` 改成"记录失败步骤并持久化一个 skipped 标记"，避免确定性失败变成无限重试（若采纳此改动，需同时在设置 UI 暴露"迁移未完成"状态）。
- **同根位点**：其余 14 个步骤对集合字段的裸访问（0→1 有 null 初始化，5→6 有 `??= []`，11→12 有 `??= []`，其余未见防护）；`RunMigrationsOnCopy` `:126-136` 的 catch-break 语义。

---

### R19-S10-03 · P2 · 置信度 中 — 延迟物化拖放在写完成功回执之后才发现导入忙：删掉刚物化的文件却不回写回执

- **文件:行**：`src\DeskBox\Helpers\NativeDropTarget.cs:1087-1099`（拒绝分支）；关联 `:832-836`（乐观 `completionEffect`）、`:911`（`effect = completionEffect`）、`:1002-1022`（`EndAsyncOperationIfStarted`）
- **触发条件**：虚拟文件拖放（浏览器 / 压缩包 / Outlook 附件）走 `HandleDeferredDropMaterialization`。拖放前的 `IsImportBusy()` 检查（`:759`）通过，`NativeDropMaterializationWorker` 在 MTA 线程完成物化并**写入 performed-effect 回执**（可能是 `Move`），回 UI 线程进入 `OnDeferredMaterializationCompleted`；此时另一个导入已经开始（例如用户连拖两次，或首次拖放触发的整理任务已启动），`IsImportBusy()` 为真。
- **影响**：`NotifyImportBusyRefused()` 提示用户，随后 `_ = Task.Run(() => NativeDropMaterializationWorker.CleanupVirtualDropDirectories(refusedPaths))` 删除已物化文件。**但回执已经写成成功效果且 `EndOperation` 已调用**，没有任何补偿写入。`NativeDropTarget.cs:1093-1095` 的注释表明作者**知道**这一点并选择了它："The worker already receipted optimistically; the least-bad recovery is deleting the materialized files so they do not linger forever in the temp root." 因此这不是未被发现的疏漏，而是被接受的债——但它对两条分支的代价并不相同：
  - 纯虚拟文件（浏览器拖图）：源端是 copy 语义，源文件不丢；但用户看到"拖入成功"的视觉反馈却什么都没留下，属静默丢弃。
  - app-link / shell-namespace 分支（`:832-836` 传 `createdShellApplicationLinks: shellApplicationDrop || shellNamespaceDrop`）：`completionEffect` 会告知源端"已创建链接 / 已移动"，而实际文件被删除，源端可能据此清理自己的数据。
- **根因**：回执写入时机早于"最终能否接收"的判定。物化线程按"能收到"乐观回执，UI 线程的最终准入检查没有回退路径。作者接受这个债的前提是"最坏情况只是临时目录里留下文件"，但该前提只在 `completionEffect == Copy` 时成立；一旦 `completionEffect` 是 `Move` 或"已创建链接"（app-link / shell-namespace 分支），源端会按回执行动，代价就不再是"多留文件"。
- **修法**：在 `:1087-1099` 的拒绝分支里补 `WritePerformedDropEffect(None)` + `EndAsyncOperation(E_UNEXPECTED, NativeDropEffectPolicy.None)`；或者把回执写入从 worker 移到 `OnDeferredMaterializationCompleted` 的成功分支（代价是回执延迟到 UI 线程，需要重新评估 `DropEffect` 的时序要求）。
- **同根位点**：`:1002-1022` `EndAsyncOperationIfStarted` 固定传 `0x80004005` + `None`（同样只在"未开始"路径生效）；`:960-971` `TryEnqueue` 返回 false 时"按设计放弃 marshal 包"——该路径连回执都没有，属同一族的"回执与真实结果脱钩"。

---

### R19-S10-04 · P2 · 置信度 中 — 剪贴板已写入 `CF_HDROP` 后 `PreferredDropEffect` 失败：方法返回 false，但剪贴板已被改动

- **文件:行**：`src\DeskBox\Helpers\ShellClipboardHelper.cs:26-91`（第二次 `SetClipboardData(PreferredDropEffectFormat, effectHandle)` 位于 `dropHandle = IntPtr.Zero` 之后）
- **触发条件**：第一次 `SetClipboardData(CfHdrop)` 成功（所有权已转移给系统，`dropHandle` 被置零以避免 `finally` 里 `GlobalFree`），第二次 `SetClipboardData(PreferredDropEffectFormat, effectHandle)` 返回 null。可达原因：剪贴板在 `EmptyClipboard` 之后被其它进程短暂占用、句柄/内存压力、`OpenClipboard` 期间 owner 变更。
- **影响**：方法返回 `false`，调用方据此提示"复制到剪贴板失败"或回滚 UI 状态；但系统剪贴板**已经被 `EmptyClipboard` 清空并写入 CF_HDROP**。两个后果：(a) 用户原有的剪贴板内容已被销毁；(b) 新内容缺少 `PreferredDropEffect`，落为**复制**语义——一次"剪切"被静默降级成"复制"，而 UI 报的是失败。三者互相矛盾。
- **根因**：两段式写入没有事务性；失败路径只清理"未交付"的句柄，不清理"已交付"的格式。
- **修法**：任一 `SetClipboardData` 失败时调用 `EmptyClipboard()` 再返回 false（把失败变成明确的"剪贴板已清空"而不是"半成功"）；或调整顺序为先写 `PreferredDropEffect` 再写 CF_HDROP（后者是主数据，成功即视为整体成功）。
- **同根位点**：`:26-91` 的 `finally`（只 `GlobalFree` 剩余句柄）；`:181-235` `TryGetShellIdListItems` 的读路径已在 `CloseClipboard` 之后再解析名称，属正确处理，可作对照。

---

### R19-S10-05 · P3 · 置信度 高 — 远端快照"最新"的定义在列表与保留策略里相反

- **文件:行**：`src\DeskBox\Services\CloudBackupService.cs:731-733`（保留：`OrderByDescending(e => e.LastModified ?? ParseSnapshotTimestamp(e.Name) ?? MinValue)`）vs `:477-498` `ListRemoteSnapshotsAsync`（列表：`ParseSnapshotTimestamp(e.Name) ?? e.LastModified ?? MinValue`）
- **触发条件**：服务器返回的 `LastModified` 与文件名内嵌时间戳不一致——时钟漂移、WebDAV 服务器在 `COPY`/`MOVE`/恢复备份后重置 mtime、或旧版本地时间命名的快照。
- **影响**：UI 里排第一的"最新备份"不一定是保留策略认定的"最新"，因此用户看到的"最新备份"可能正是被删掉的那个。故障排查时这两个排序给出的证据互相矛盾，误导定位。两处注释各自都给出了合理理由（`:723-730` 说"never raw name order, which legacy local-time names skew across devices"；`:479-483` 说"embedded timestamp is authoritative"），说明这是两次独立决策的产物，而非疏忽。
- **根因**：缺少一个共享的 `SnapshotOrderKey(CloudBackupRemoteEntry)`。
- **修法**：抽出统一的排序键函数供两处调用，并在注释里写清"为什么是这个优先级"。
- **同根位点**：R19-S10-01 的 `:739` 删除逻辑依赖该排序。

---

### R19-S10-06 · P3 · 置信度 高 — 279 个本地化键（8.7%）在代码中无任何引用

- **文件:行**：`src\DeskBox\Strings\*.json`（13 个文件，各 3,220 键）；清单 `C:\Users\simon\AppData\Local\Temp\dead_final.txt`
- **触发条件**：常量性缺陷，无触发条件。
- **影响**：3,220 键中 279 键无引用，×13 语言 = 3,627 条陈旧字符串需要同步维护。具体代价：(a) 翻译者工作量与审校面被高估约 9%；(b) 死键是"假安全感"来源——`LocalizationService.CaptureAotSmokeResourceDiagnostics`（`:527-562`）只断言 `Settings.WindowTitle` 与 `Search.Action.OpenSettings` 两个键存在于全部语言，其余 3,218 键无人校验，而死键里正藏着"看起来该被用却没人用"的功能残留（如 `Tray.HideAll`、`Todo.ClearAll`、`Pomodoro.Phase.Break`）；(c) 与 R19-S10-08 叠加时，死键让"默认语言回退"问题更难被发现。
- **根因**：没有"键 → 引用"的自动化门禁，新增/删除 UI 时只加不减。
- **修法**：在 CI 里跑一次 §6 的引用度脚本，维护一份显式死键白名单（动态拼接无法静态解析的部分），新出现的死键即告警；然后分批删除确认无用的键（13 个文件同步删）。
- **同根位点**：`Language.Chinese`（`LocalizationService.GetLanguageDisplayName` `:95-114` 只对 en-US/ja-JP/de-DE/pt-BR 走 `T()`，zh-CN/zh-TW/hi-IN/es-ES/fr-FR/ar-SA/bn-BD/ru-RU/ko-KR 用硬编码本地文字，因此 `Language.Chinese` 成为死键）。

---

### R19-S10-07 · P3 · 置信度 高 — 本地备份快照名使用 `DateTime.Now`（本地时间），与云备份的 UTC 命名并存

- **文件:行**：`src\DeskBox\Services\DeskBoxDataBackupService.cs:316`（`DeskBox-Auto-{DateTime.Now:yyyyMMdd-HHmmss}.zip`）、`:375`（`DeskBox-Backup-…`）、`:436`（`DeskBox-CloudBackup-…`）、`:2533`（`{DataDirectory}-pre-recovery-…`）、`:3344`（`DeskBox-PreRestore-…`）
- **触发条件**：常量性缺陷；在夏令时回退的那一小时内、或跨时区变更/系统时钟调整时显现。
- **影响**：5 处全部用 `string.Create(CultureInfo.InvariantCulture, …)` 包裹，**因此不存在文化敏感（数字格式）缺陷**——这一点已核实并排除。真正的问题是：(a) DST 回退那一小时会生成重复名（`GetAvailableArchivePath` `:3381` 兜底，故不会覆盖，但名字与内容不再一一对应）；(b) 跨 DST 变更后按文件名排序不再等价于按时间排序，任何依赖名字序取"最新"的逻辑（`GetLatestRecoverySnapshotAsync` / `GetLatestValidRecoverySnapshotAsync` / `PruneAutomaticSnapshots` 若按名排序）会取错；(c) 云备份用 `DateTimeOffset.UtcNow`（`CloudBackupService.cs:649`），两套命名方案并存，`ParseSnapshotTimestamp` 需要同时兼容 UTC 新格式、legacy 带后缀格式和无后缀格式三种（`:674-718`），维护成本与解析歧义都来自这里。
- **根因**：本地备份与云备份的命名由两处独立实现，没有共享的时间戳格式决策。
- **修法**：统一改为 UTC（读侧已能解析本地时间旧名，向后兼容成立）；或在文件名里加时区偏移量。
- **同根位点**：`:3381` `GetAvailableArchivePath`（唯一防覆盖机制）；`CloudBackupService.cs:674-718` `ParseSnapshotTimestamp` 的三分支兼容。

---

### R19-S10-08 · P3 · 置信度 中 — `DefaultText` / `DefaultFormat` 以中文为默认语言

- **文件:行**：`src\DeskBox\Services\LocalizationService.cs:202`（`DefaultText`）、`:207`（`DefaultFormat`）
- **触发条件**：任何"`LocalizationService` 实例不可用 / 资源未加载 / 键在目标语言缺失"的路径。`T()`（`:164-196`）的回退链是 `当前语言 → EnUs → ZhCn → 键名本身`，而 `DefaultText` 直接跳过 EnUs 落到 ZhCn。
- **影响**：非中文用户在兜底路径上看到中文而非英文或键名。作为"设计时 / 无实例"场景的默认值，语义上应为 en-US（也是 13 个文件里唯一被约定为"基准"的语言）。
- **根因**：`DefaultText` 的默认值与 `T()` 的回退顺序不一致——两处对"默认语言"的定义不同。
- **修法**：`DefaultText`/`DefaultFormat` 改用 EnUs 表；保留 ZhCn 作为 `T()` 回退链中的第二级（或直接去掉 ZhCn 这一级，改为"缺键即返回键名"，便于发现漏译）。
- **同根位点**：`:164-196` `T()` 的 EnUs → ZhCn 回退；`GetLanguageDisplayName` `:95-114` 的硬编码/`T()` 混用（同一类"默认语言定义分散"问题）。

---

### R19-S10-09 · P3 · 置信度 高 — `WidgetStyleBackupProjection.Serialize` 没有任何 Native AOT 冒烟覆盖

- **文件:行**：`src\DeskBox\Services\WidgetStyleBackupProjection.cs:92-157`；唯一 AOT 相关冒烟是 `src\DeskBox\Services\LocalizationService.cs:527-562`（只查两个本地化键）
- **触发条件**：常量性覆盖空白，无触发条件。
- **影响**：该方法是云备份上传（`src\DeskBox\Services\CloudBackupService.cs:323`）与同步投影（`src\DeskBox\Sync\SyncProjection.cs:165`）的唯一入口，并且是全仓**仅有**的两处 `new JsonSerializerOptions { WriteIndented = true }` 使用者（`:329`、`:356`）——即唯一没有走源生成上下文选项的位置。JIT 测试（`tests\DeskBox.Tests\CloudBackupScopedTests.cs` 等 4 个文件、20+ 处调用）全绿**不能**证明 AOT 下 `JsonNode.ToJsonString(JsonSerializerOptions)` 与 `["createdAtUtc"] = DateTimeOffset.UtcNow`（`:147`，`JsonValue.Create(DateTimeOffset)` 走 customized converter）无反射回退。`App.Aot*Smoke.cs` 各 partial 中没有任何 widget-style / backup 引用。
- **根因**：AOT 冒烟只覆盖了本地化资源加载这一条路径。
- **修法**：在 `App.Aot*Smoke.cs` 里加一条断言：`WidgetStyleBackupProjection.Serialize(SettingsService.Settings)` 产出非空 JSON 且含 `schemaVersion`/`kind`，再 `ApplyAsync` 往返一次。这样一旦 AOT 下出现反射回退（`RequiresDynamicCode` 抛 `NotSupportedException` 或 trimming 掉 converter），冒烟即失败。
- **同根位点**：`:329`/`:356` 的 `ToJsonString(new JsonSerializerOptions{WriteIndented=true})`；`WidgetStyleBackupProjection` 的两文件事务日志（`.style-restore.pending/.committed/.orig`）同样无 AOT 冒烟。

---

### R19-S10-10 · P3 · 置信度 中 — `Localized.s_targets` 静态可变注册表 + 线性 `Track`

- **文件:行**：`src\DeskBox\Services\Localized.cs:61`（`private static readonly List<WeakReference<DependencyObject>> s_targets = []`）、`:197-214`（`Track` 线性扫描 + `ReferenceEquals` 去重）、`:123-145`（`RefreshAll` 反向遍历就地 `RemoveAt`）
- **触发条件**：常量性设计问题；在启动期大量本地化元素挂载、或语言切换时集中体现。
- **影响**：(a) 每个本地化附加属性的 `PropertyChanged` 都会触发一次 O(n) 的 `ReferenceEquals` 扫描，启动期数百个元素 → O(n²)；`RefreshAll`（语言切换）同样是 UI 线程上的全量重扫。(b) 静态 `List<WeakReference<DependencyObject>>` 是进程级可变状态，测试之间不隔离（若未来有并行 UI 测试会互相污染）。(c) `Track` 的去重依赖 `ReferenceEquals`，若同一个 `DependencyObject` 被多次 `Track` 会走线性扫描才能发现，成本随规模上升。逻辑本身是正确的（`RefreshAll` 反向遍历 + 就地删除、`IsDescendantOf` 有 try/catch），所以只是可维护性/性能隐患，不是缺陷行为。
- **根因**：用 `List<WeakReference<>>` 承担"弱引用集合"职责，缺少 O(1) 成员判定。
- **修法**：改用 `ConditionalWeakTable<DependencyObject, object>`（引用相等、自动回收）或 `HashSet<DependencyObject>` + 显式 `PruneDeadTargets` 时机；`RefreshAll` 可保留反向遍历。
- **同根位点**：`:147-158` `UntrackTree`、`:160-169` `PruneDeadTargets`。

---

### R19-S10-11 · P3 · 置信度 中 — 看门狗放弃后 STA 线程仍存活，只计数不回收

- **文件:行**：`src\DeskBox\Helpers\BoundedStaOperationRunner.cs:137-185`（`RunOnStaWithWatchdogAsync`）、`:63`（`s_abandonedOperations`）
- **触发条件**：Shell / COM 调用长时间挂起（网络位置、失效的 shell 扩展、被占用的 `.lnk` 目标），超过 `StaOperationWatchdog` 阈值。
- **影响**：抛 `StaOperationAbandonedException` 后，`RunAsync` 的 `finally` 仍归还 `_workers` 槽位（正确，调用方不会永久阻塞），但**被放弃的 STA 线程仍在跑那个 Shell 调用**，`s_abandonedOperations` 只是递增计数。若 Shell 长期挂起，反复放弃会累积常驻 STA 线程（每个都已 `CoInitializeEx` 并持有 COM 单元）。缓解因素是 `StartOnSta`（`:194-248`）设了 `IsBackground = true`，进程退出不会被阻塞，所以这是资源泄漏的**理论**风险而非现实故障。
- **根因**：放弃语义只对调用方生效，对被放弃的工作线程没有任何隔离或上限。
- **修法**：放弃后不归还槽位（把"泄漏"限制在 `maxConcurrency` 之内，超额即拒绝新请求并记录诊断），或把放弃的线程与 `s_abandonedOperations` 一起纳入可观测告警。
- **同根位点**：`:92-135` 的 `_admission`/`_workers` 双信号量释放顺序（正确，但与放弃语义不匹配）。

---

## 3 观察项

### 3.1 静态可变状态盘点（38 处 / 14 文件）
`IconHelper.cs:25,26,68,77,108`（缓存预算百分比、预算档位字符串、总字节计数、上次 shell 失效毫秒）；`ShellContextMenuProxy.cs:87,88`（`s_menuInFlight`、`s_serverGeneration`）；`ShellThumbnailProxy.cs:82,87`（`s_batchDispatchScheduled`、`s_missingExecutableLogged`）；`ShellNewMenuHelper.cs:57`（`_cacheReadAt`）；`WidgetTextShadow.cs:75-78`；`WindowsLocationHelper.cs:24,25`（`s_cachedLocationAtUtc`、`s_lastFailureAtUtc`）；`BoundedStaOperationRunner.cs:63`；`NativeDropMaterializationWorker.cs:54`。全部为"进程级缓存/计数器"，用 `Interlocked` 或 `lock` 保护，未发现未同步的可变静态字段直接参与正确性判定。`NativeDropMaterializationWorker.CanAcceptJob`（`:54`）是 check-then-act，仅因 UI 线程是唯一入队者而安全——已在代码注释中声明，属可接受的设计约束。

### 3.2 `ResilientJsonStore` 是范围内质量最高的组件
`src\DeskBox\Services\ResilientJsonStore.cs`（605 行）把"原子写 + 校验 + 隔离 + 回滚"做完整了：`File.Replace` 带 `ERROR_UNABLE_TO_REMOVE_REPLACED`(0x80070497) 重试 → 退化为"写 .bak + 校验 + 写 primary + 校验"；瞬态读失败（`IOException`/`UnauthorizedAccessException`）**不**当损坏处理（`:203-204`），真损坏才 `QuarantineCorruptFile`（保留最新 2 份）并回退 `.bak`；`RevertLastCommit` 提供显式回滚。所有同步存储（`SyncOutboxStore`/`SyncRevisionsStore`/`SyncStateStore`）、`ManagedStorageMigrationService`、`WidgetStyleBackupProjection` 都复用它。建议把它作为"持久化写入"的唯一入口在架构文档里固化。

### 3.3 `SyncOutboxStore` 的 fail-closed 校验值得推广
`ListAsync`（`:66-121`）发现"文件路径里的 domain/operationId 与内容不符"时直接抛 `InvalidDataException("Sync outbox entry does not match its storage location.")` 并隔离，而不是"尽力而为"地信任内容。`SanitizeOperationId`（`:163-169`）拒绝任何非 `[A-Za-z0-9_-]` 的 id 并抛异常（不做静默剥离）。`SyncStoreSchemaGate` 在磁盘 schema 更新时拒绝覆盖（`"… schema {n} is newer than this build understands (1); refusing to overwrite it."`）。这三处共同构成"宁可拒绝也不写坏"的边界，与 `SettingsService.cs:834,839,851-856,988,1161` 的新版 schema 拒载、`RecoverySnapshotPeek.cs:65,70` 的新版备份拒恢复一致。

### 3.4 `IDisposable` / 事件订阅配对性
抽查 11 个实现 `IDisposable` 的类型：`BackupSettingsCoordinator`（ctor `:24` 订阅 / `Dispose` `:161-167` 退订，对称）、`DispatcherBackupTimer`（`Dispose() => Stop()`，`Stop` 内部退订+停止+置空）、`BoundedStaOperationRunner`、`ShellUiForegroundMonitor.MonitorScope`（cancel 后等监控任务完成再 dispose CTS）、`BackupRestoreActions`（`StopAsync` 里 cancel + `Task.WhenAll(pending)` + dispose `_lifetime`）。未发现"订阅不退订"或"dispose 后仍可调用"的路径。

### 3.5 `WidgetStyleBackupProjection` 的两文件事务设计完整但易被误读
`ApplyAsync`（`:169-371`）先 `RecoverPendingRestoreAsync`（`:212`）修复上一次撕裂的两文件事务，再校验 `schemaVersion`/`kind`，再对 `widget-layout.json` 走 `ResilientJsonStore.LoadWithResultAsync` 做隔离（**先隔离损坏的主文件再打补丁**，`:251-258`），拒绝比本版本更新的 live layout schema（`:276-284`），最后用 `.style-restore.pending/.committed/.orig` 三态日志提交两个文件（`:343-369`）。**注意**：`RecoverPendingRestoreAsync`（`:413-415`）在"有 pending 但没有两份原始快照"时抛 `InvalidDataException` 且不清理，于是每次 widget-style 恢复都失败，直到人工清理日志文件；而 `ApplyScopedRestoreCoreAsync`（`DeskBoxDataBackupService.cs:1562-1574`）会在 `MaxScopedRestoreApplyAttempts` 次后**放弃整个 scoped restore 并删除 marker+staging**。这是"fail-closed + 有上限放弃"的合理组合，但用户侧表现为"恢复功能坏了，且重启几次后连重试入口都没了"，建议在 UI 上明确告知需要人工清理的路径。

### 3.6 `ManagedStorageMigrationService` 的"只复制"边界
类头注释明确写着"Source deletion, recursive destination cleanup, conflict merging and automatic move-back are deliberately absent"。实现与注释一致：`RequireExactDestinationInventory`（`:540-566`）拒绝目标目录里出现任何非预期内容、`Scan`（`:419-420`）拒绝带备用数据流的目录（"Directory data streams require manual copying"）、`RequireSupportedVolume`（`:584-600`）只接受本地 NTFS、`CheckSpace`（`:568-576`）留 `max(64 MiB, 1%)` 余量、`RequireUnchangedSources`（`:444-460`）在验证阶段重扫源端。**这是全范围内最保守的数据移动实现**，值得作为其他迁移代码的模板。

### 3.7 恢复路径的启动顺序是正确的（已核实）
`src\DeskBox\App.xaml.cs:1228-1235`：`apply-pending-restore` 是启动早期的一个"可选步骤"，且注释明确写"a prepared restore is applied before any service reads or normalizes app data"。`ApplyPendingRestoreAsync` 之前先跑 `TryRecoverStrandedRollback` + `PruneStalePreRecoveryParkedDirectories`（`DeskBoxDataBackupService.cs:1276-1278`）。这解释了为什么 `WidgetStyleBackupProjection.ApplyAsync` 可以绕过 `SettingsService` 直接写 `settings.json`/`widget-layout.json`（§4.2 E1）。

### 3.8 `HasUserDocuments` 的历史教训已被吸收
`DeskBoxDataBackupService.cs:2617+` 的文档注释记录了 **R18-S1-003**：旧的手写"用户数据"清单漏掉了 `quick-capture.json`、桌面整理历史/抑制/恢复日志、`glance|music|pomodoro|screenshot` 设置与 `search-history.json`，导致这样的数据目录被判为"空"，被 `TryRecoverStrandedRollback` 挪走并在 7 天后由 `PruneStalePreRecoveryParkedDirectories` 删除。现在的实现复用 `ShouldIncludeInBackup`（"用户数据"的单一定义），且枚举失败时答"是"。这是正确的修法方向。

### 3.9 `ElevatedFileLauncher` 的 cmd.exe 引用防护
`.bat/.cmd` 路径先过 `IsSafeForCmdQuoting`（拒绝 `"`、`%`、控制字符）与 `IsSafeForRawCmdArgument`（额外拒绝 `& | < > ^ ( ) @`），不安全时记 `"[ElevatedLaunch] refused unsafe cmd.exe quoting for '{candidate}'"` 并回退到普通启动——**拒绝而不是"尽力转义"**，这是正确的选择。`.msi` 分支（`:348-353`）把用户 `arguments` 原样拼在 `/i "<path>"` 之后，未做引号/元字符校验；因为 `msiexec` 不接受 cmd 元字符解释，风险面显著低于 `.bat`，故不立案，仅记录。

### 3.10 `WebDavBackupTransport` 的 XML 与路径处理
`ParseMultistatus`（`:213-310`）用 `DtdProcessing.Prohibit`（`:223`）、只信任 200 `propstat` 内的属性（`:273-281`）、用 `Uri.TryCreate` 守卫畸形 href（`:252-260`，DEF-105）、**故意不使用 `displayname` 做寻址**（`:284-289`，防路径穿越）。`ResolveUri`（`:169-183`）逐段 `Uri.EscapeDataString`。`href` 解析出的 `name` 在 `/` 或尾斜杠路径下会是空串（`:290`），但下游 `IsSafeSnapshotBasename`（`:661-666`）要求非空且含前缀与 `.zip` 且不含 `/`、`\`、`..`，因此空名无法到达 `DeleteAsync`/`DownloadAsync`——已核实为**不可达**（§4.2 E2）。

---

## 4 契约与架构隐患

### 4.1 序列化契约核对

**结论：范围内未发现 AOT 反射序列化风险，但有一处覆盖空白。**

| 检查项 | 结果 |
|---|---|
| `JsonSerializer.Serialize/Deserialize` 调用点 | 范围内 14 处，**全部**显式传入 `JsonTypeInfo` 或 `JsonSerializerContext`（`typeInfo`、`jsonTypeInfo`、`SyncJsonContext.Default.SyncEnvelope`、`SettingsJsonContext.Default.AppSettings`、`BackupJsonContext.Default.PendingRestoreMarker`、`StorageMigrationJsonContext.Default.StorageMigrationJournal`、`LocalizationJsonContext.Default.LocalizedStrings`、`s_quickCaptureDataJsonContext.StoreData`、`s_todoDataJsonContext.StoreData`） |
| 无上下文的 `JsonSerializer.Serialize(object)` | **0 处** |
| 声明的源生成上下文 | 5 个：`LocalizationService.cs:574-580`、`DeskBoxDataBackupService.cs:3768`（`BackupJsonContext`）、`ManagedStorageMigrationModels.cs:87`（`StorageMigrationJsonContext`）、`SyncRevisionsStore.cs:14`、`SyncStateStore.cs:14` |
| `JsonSerializerOptions` 手工构造 | 全仓仅 **2 处**，都在 `WidgetStyleBackupProjection.cs:329`、`:356`（`new JsonSerializerOptions { WriteIndented = true }`），且只用于 `JsonNode.ToJsonString(...)` |
| `ToJsonString(` 调用点 | 3 处：`WidgetStyleBackupProjection.cs:156`（无参重载）、`:329`、`:356` |
| `JsonDocument.Parse`（读路径） | `DataBackupSettingsPolicy.cs:65-109`、`SyncStoreSchemaGate:145-167` — 均 AOT 安全 |
| `[JsonIgnore]` / `[JsonPropertyName]` | 14 处，集中在 1 个文件，命名策略一致（其余上下文用 `PropertyNamingPolicy = CamelCase`） |
| AOT 冒烟覆盖 | 仅 `LocalizationService.CaptureAotSmokeResourceDiagnostics`（`:527-562`，两个键存在性）。**`WidgetStyleBackupProjection.Serialize` 零覆盖** → R19-S10-09 |

**残留风险（未立案，需 AOT 实跑验证）**：`WidgetStyleBackupProjection.Serialize` 在 `:147` 写 `["createdAtUtc"] = DateTimeOffset.UtcNow`（`JsonValue.Create(DateTimeOffset)` 走 customized converter），随后 `:156` 用无参 `document.ToJsonString()` 输出。`:152-155` 的注释说明作者**已经**为 AOT 审计绕开了泛型 `SerializeToUtf8Bytes<JsonObject>` 重载——说明这条路径是被审计过的。但 `JsonNode` 的 customized-value 写出在 trimming 后是否保留 converter 只能靠 AOT 实跑证明，而目前没有任何冒烟覆盖它。因此定性为"覆盖空白"而非缺陷。

### 4.2 已排除候选（反向求证后被推翻，不计立案）

| # | 候选 | 推翻依据 |
|---|---|---|
| E1 | `WidgetStyleBackupProjection.ApplyAsync` 绕过 `SettingsService` 直接写 `settings.json`/`widget-layout.json`，可能与内存中的设置对象冲突 | `src\DeskBox\App.xaml.cs:1228-1235` 把 `apply-pending-restore` 放在**任何设置读取之前**，注释明写 "a prepared restore is applied before any service reads or normalizes app data"；`UpdateAutomaticBackupOptions(DataBackupSettingsPolicy.ReadStartupOptions(...))` 也在其后（`:1251-1254`）。顺序正确，不是缺陷 |
| E2 | `WebDavBackupTransport.ParseMultistatus:290` 在 `href` 为 `/` 或尾斜杠路径时产出空 `name`，可能被拿去 `DeleteAsync`/`DownloadAsync` | `CloudBackupService.IsSafeSnapshotBasename`（`:661-666`）要求非空 + 前缀 + `.zip` + 无 `/`、`\`、`..`；`ListRemoteSnapshotsAsync`（`:481-484`）与 `DownloadSnapshotAsync`（`:509-520`）都先过这道闸。空名不可达 |
| E3 | `ShellContextMenuProxy` 的 5 处 `.Result` / `.Wait()` 是同步阻塞死锁风险 | 是 record 属性 `Result` 与枚举值 `ProtocolKind.Result`（`:227`、`:241`、`:383`、`:403`、`:964`），**不是 `Task.Result`**。模式假阳性 |
| E4 | `ShellNewMenuHelper.cs:376,399,417`、`ShellContextMenuProxy.cs:335-338,342` 用 `+` 拼路径，应改 `Path.Combine` | 这些是**注册表键路径**（`extensionKeyName + "\\ShellNew"` 等），`Path.Combine` 语义不适用（会把 `\\` 规范化、把 `HKEY_...` 当相对路径）。正确写法 |
| E5 | `ExplorerLaunchCircuitBreaker` 的半开探针可能永不被消费，导致永久绕过 Explorer 托管启动 | 唯一消费点 `src\DeskBox\Platform\Win32Helper.cs:3112-3147`：`if (ShouldBypassExplorerHostedLaunch()) … else if (TryOpen(...)) { RecordSuccess(); return true; } else { RecordFailure(hresult); … }` —— **两个分支都记录**，探针必然被消费 |
| E6 | `BackupRestoreActions._temporaryDownloads` 在 `StopAsync` 里递归删除，可能删掉用户目录 | 唯一调用方 `src\DeskBox\Views\SettingsWindow.CloudBackup.cs:380-386` 用 `Path.Combine(Path.GetTempPath(), $"deskbox-cloud-restore-{Guid.NewGuid():N}")`，永远是新建临时目录 |
| E7 | `BackupSettingsCoordinator.OnUploadCompleted:155-159` 直接 `UploadCompleted?.Invoke(...)`，无订阅者隔离 | 该回调由 `CloudBackupService.NotifyRunCompleted`（`:749-756`）在 `GetInvocationList()` 循环内逐观察者 try/catch 调用，隔离在上游 |
| E8 | `Migration_9_To_10` 同步阻塞 `store.WaitForPendingPersist()` 会卡启动 | 迁移在启动线程一次性执行，且 9→10 只搬 3 个 Music 字段；`MigrateAsync`（`:838-853`）是对应的异步孪生，已被启动路径选用 |
| E9 | 44 处占位符顺序/多重集差异是本地化缺陷 | 逐个打印原值核对：`Widget.MovedToFolder` en-US `"Moved {1} item(s) to {0}"` vs zh-CN `"已移动到 {0} {1} 项"` 两边都正确；ja-JP `Widget.Group.MemberPosition` `"{0}、{2} 件中 {1} 件目"` 是正确日语语序。**占位符集合 0 差异**，不存在 `FormatException` 风险 |
| E10 | `CloudBackupService.BuildRemoteSnapshotName:648` 的 `DeviceIdentity.Id[..8]` 在短 ID 上越界 | `DeviceIdentity.Id is { Length: >= 8 } id ? id[..8] : "nodevice"` 已守卫；`DeviceIdentity.GetOrCreate`（`:50-80`）只会返回 `Guid.NewGuid().ToString("N")`（32 字符）或已校验 `existing.Length >= 8` 的磁盘值 |
| E11 | `Localized.RefreshAll` 正向遍历时 `RemoveAt` 会跳元素 | 实际是**反向**遍历（`:123-145`），就地删除安全；`IsDescendantOf` 有 try/catch，`UntrackTree` 与 `PruneDeadTargets` 配对完整 |
| E12 | `DeskBoxDataBackupService` 的 5 处 `DateTime.Now` 是文化敏感格式缺陷 | 全部包在 `string.Create(CultureInfo.InvariantCulture, …)` 内，数字格式不随 `CurrentCulture` 变化。真实问题是本地时间语义（→ R19-S10-07，P3 而非 P2） |

### 4.3 架构隐患（观察，不立案）

1. **"上传成功"与"备份可用"缺少状态机**。`CloudBackupOptions` 只有 `LastSuccessUtc`/`LastFailureUtc`/`LastUnverifiedUtc` 三个时间戳（`CloudBackupSettingsPolicy.cs:11-51`），没有"上次上传是否完整校验通过"的持久化状态。R19-S10-01 的修法需要一个显式状态，否则"未校验成功"只在本次运行的局部变量里存在。
2. **本地备份与云备份是两套独立的命名/时间/保留语义**。`DeskBoxDataBackupService`（本地时间名、`PruneAutomaticSnapshots`/`PrunePreRestoreBackups`）与 `CloudBackupService`（UTC 名、`ApplyRetentionAsync`）没有任何共享抽象。`BackupBackend.cs` 只做了"手动备份前先 flush 设置"，没有统一两条链路。R19-S10-07 与 R19-S10-05 都是这个分裂的症状。
3. **迁移链缺少"不可恢复"的终态**。`RunMigrationsOnCopy` 的 `catch → break` 让"某步确定性失败"表现为"永远重试"。`SyncStoreSchemaGate` 与 `SettingsService` 对"更新版本"有明确拒载，但"迁移失败"没有对应的用户可见状态。
4. **`WidgetStyleBackupProjection` 是唯一未走源生成选项的序列化点**（`new JsonSerializerOptions`），且无 AOT 冒烟。它同时被云备份与同步两条链路依赖，属于单点。
5. **`Localized.s_targets` 是进程级静态注册表**，与 `LocalizationService` 的静态语言表一起构成"全局本地化状态"。语言切换 `RefreshAll` 的全量重扫是 UI 线程同步操作，元素规模增长后需要改成增量。

---

## 5 统计

| 项 | 数值 |
|---|---|
| 立案总数 | **11** |
| P0 / P1 / P2 / P3 | 0 / **1** / **3** / **7** |
| 置信度分布 | 确定 0 · 高 5 · 中 5 · 低 0（R19-S10-05/06/07/09 高；R19-S10-01/02/03/04/08/10/11 见各条） |
| 取证方式分布 | 通读源码 11 条（100%）；程序化集合运算 1 条（R19-S10-06）；AOT 覆盖交叉核对 1 条（R19-S10-09） |
| 反向求证后排除的候选 | **12**（§4.2 E1–E12） |
| 深读行数 | 约 **11,700** 行（通读 9,099 + 分段 2,600） |
| 程序化扫描行数 | 349,847 行 / 984 个 `.cs`+`.xaml`（键引用度）；41,886 行 / 13 个 JSON（本地化一致性） |
| 模式扫描 | 30 / 30 模式，117 / 117 文件 |
| 本地化键集合差异 | 缺失 0 · 多出 0 · 重复 0 · 空值 0（13 × 3,220） |
| 本地化占位符差异 | 集合不一致 **0**；多重集/顺序差异 44（全部判为非缺陷） |
| 代码引用但 en-US 缺失的键 | **0** |
| 无引用的键 | **279 / 3,220（8.7%）** |
| 硬编码 UI 文本 | 2 处（均为按键帽标签，非缺陷） |

---

## 6 复核命令

以下命令可在 `E:\DeskBox` 下直接执行（Windows PowerShell 5.1；注意 PS 5.1 无 `System.Text.Json`，用 `ConvertFrom-Json`）。

**(1) 本地化键集合与占位符一致性（13 文件）**

```powershell
$dir='E:\DeskBox\src\DeskBox\Strings'
$maps=@{}
foreach ($f in Get-ChildItem $dir -Filter *.json) {
  $txt=[System.IO.File]::ReadAllText($f.FullName,[System.Text.Encoding]::UTF8)
  $obj=$txt|ConvertFrom-Json; $h=[ordered]@{}
  foreach($p in $obj.PSObject.Properties){$h[$p.Name]=[string]$p.Value}
  $maps[$f.Name]=$h
}
$base=$maps['en-US.json']
foreach($n in $maps.Keys){
  if($n -eq 'en-US.json'){continue}
  $k=$maps[$n].Keys
  $miss=@($base.Keys|Where-Object{-not $k.Contains($_)})
  $extra=@($k|Where-Object{-not $base.Contains($_)})
  "{0}`tmissing={1}`textra={2}" -f $n,$miss.Count,$extra.Count
}
# 占位符集合比对
$rx=[regex]'\{(\d+)(?:[,:][^}]*)?\}'
foreach($key in $base.Keys){
  $bs=@($rx.Matches($base[$key])|ForEach-Object{$_.Groups[1].Value}|Sort-Object -Unique)
  if($bs.Count -eq 0){continue}
  foreach($n in $maps.Keys){
    if($n -eq 'en-US.json'){continue}
    $v=$maps[$n][$key]; if($null -eq $v){continue}
    $ls=@($rx.Matches([string]$v)|ForEach-Object{$_.Groups[1].Value}|Sort-Object -Unique)
    if(($bs -join ',') -ne ($ls -join ',')){ "PLACEHOLDER-SET-DIFF {0} {1} en=[{2}] loc=[{3}]" -f $n,$key,($bs -join ','),($ls -join ',') }
  }
}
```

**(2) 无引用的本地化键（279 个）**

```powershell
$keys=(Get-Content 'E:\DeskBox\src\DeskBox\Strings\en-US.json' -Raw | ConvertFrom-Json).PSObject.Properties.Name
$files=Get-ChildItem 'E:\DeskBox\src' -Recurse -Include *.cs,*.xaml,*.md,*.json -File |
  Where-Object { $_.FullName -notmatch '\\(obj|bin|AppPackages)\\' -and $_.FullName -notmatch '\\Strings\\' }
$corpus=($files | ForEach-Object { [System.IO.File]::ReadAllText($_.FullName,[System.Text.Encoding]::UTF8) }) -join "`n"
$dead=$keys | Where-Object { -not $corpus.Contains($_) }
"unreferenced=$($dead.Count) of $($keys.Count)"
$dead | Sort-Object | Set-Content "$env:TEMP\dead_final.txt" -Encoding UTF8
```

**(3) 序列化调用是否都带上下文**

```powershell
Get-ChildItem 'E:\DeskBox\src' -Recurse -Include *.cs -File |
  Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' } |
  Select-String -Pattern 'JsonSerializer\.(Serialize|Deserialize)' |
  ForEach-Object { "{0}:{1}: {2}" -f $_.Path.Replace('E:\DeskBox\',''), $_.LineNumber, $_.Line.Trim() }
# 期望：每行都能看到 JsonTypeInfo / JsonSerializerContext 参数
Get-ChildItem 'E:\DeskBox\src' -Recurse -Include *.cs -File |
  Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' } |
  Select-String -Pattern 'new JsonSerializerOptions'
# 期望：仅 WidgetStyleBackupProjection.cs:329 / :356
```

**(4) R19-S10-02 迁移空引用**

```powershell
Select-String -Path 'E:\DeskBox\src\DeskBox\Services\SettingsMigrationService.cs' -Pattern 'WidgetTopologyLayouts' -Context 1,1
# :600 期望看到裸 `settings.WidgetTopologyLayouts.Count`（无 ??= [] 防护）
```

**(5) R19-S10-01 保留策略与校验脱钩**

```powershell
$f='E:\DeskBox\src\DeskBox\Services\CloudBackupService.cs'
Select-String -Path $f -Pattern 'uploadVerified|ApplyRetentionAsync|OrderByDescending' -Context 2,2
# 期望看到 :356-369 的保留清理不以 uploadVerified 为条件；:731-733 与 :477-498 排序准则相反
```

**(6) R19-S10-03 回执与拒绝分支**

```powershell
Select-String -Path 'E:\DeskBox\src\DeskBox\Helpers\NativeDropTarget.cs' -Pattern 'IsImportBusy|CleanupVirtualDropDirectories|WritePerformedDropEffect|EndAsyncOperationIfStarted' -Context 1,1
```

**(7) R19-S10-09 AOT 冒烟覆盖空白**

```powershell
Select-String -Path 'E:\DeskBox\src\DeskBox\App.Aot*.cs' -Pattern 'WidgetStyle|Backup|Serialize' -List
# 期望：无输出（AOT 冒烟里没有 widget-style / backup 引用）
```

---

## 7 自评

**本报告的强项**

1. **本地化专项是机器可复核的**：13 个文件的键集合、占位符集合、占位符多重集、空值、重复键、代码→键反向核对全部用脚本做了全集运算，数字精确到个位，任何人用 §6(1)(2) 都能复现。这是本报告最硬的部分。
2. **反向求证执行得彻底**：12 条候选被逐条推翻并写进 §4.2（含三条"看起来很像 P1/P2"的：E1 绕过 SettingsService 写设置、E5 半开探针泄漏、E2 空 name 到达 Delete）。P1 只有 1 条，没有为了凑数把 P3 抬成 P2。
3. **P1 的推理链完整**：从 `VerifyUploadAsync` 的 `entry.Length is null` 判定 → `uploadVerified=false` → 保留清理无条件下执行 → `LastModified` 排序 → 删掉完好旧快照，每一步都有 `文件:行` 支撑。

**本报告的弱项（请复核者优先质疑）**

1. **R19-S10-01 定为 P1 依赖"服务器会返回 2xx 但内容不完整"这个前提**。如果结论是"WebDAV 服务器不会这样"，则应降为 P2。我倾向 P1 的理由有两条：(a) `entry.Length is null` 被判为通过这一点是**本机代码的显式决策**（`:601-607` 注释已写明 "never flags the run as unverified"），不需要服务器出错——只要服务器不返回 `getcontentlength`，校验就永远"通过"，而部分 NAS 内置 WebDAV 与某些代理确实不返回该属性；(b) 保留删除与该决策**正交组合**，两者单独看都能自辩，合起来才会删掉完好备份。建议复核者重点确认 (a) 的服务器行为假设。
2. **`DeskBoxDataBackupService.cs`（3,885 行）只读了约 1,400 行**（成员索引全量 + 恢复核心）。归档构造、清单校验、快照修剪的具体实现是按签名与调用点推断的，未逐行核对。若该文件藏有 P0/P1，本报告会漏掉。
3. **`src\DeskBox.Abstractions\**` 与 24 个 Contracts 文件未通读**。我的判断是纯契约层无 I/O 无并发，风险面低；但这是判断而非证据。
4. **`IconHelper.cs`(2,705)、`ShortcutNativeBackend.cs`(1,112)、`ShellThumbnailProxy.cs`(977)、`ShellContextMenuProxy.cs`(908)` 等大文件只做了模式扫描**。这些是 Native 互操作与缓存密集区，正是容易出 P2 的地方，属于本报告最大的覆盖空白。
5. **R19-S10-09 只是覆盖空白，不是已证缺陷**。我把它列进缺陷清单（P3）是因为"唯一未走源生成选项的序列化点 + 零 AOT 覆盖"这个组合值得进台账；如果台账只收"已证错误行为"，它应移到 §4.3。

**取证纪律**：全程未运行应用/测试/被测代码，未修改任何源码或配置，未读取 `docs/quality/**` 下任何既有文件。所有结论均可用 §6 命令独立复核。

**置信度自评**：R19-S10-02/05/06/07/09 我有高置信（代码事实可直接 grep 验证）；R19-S10-01/03/04/08/10/11 为中（涉及"现实触发概率"判断或性能/资源推断）。
