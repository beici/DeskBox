
# Round 19 整改方案

- 作者：Lead
- 依据：`docs/quality/rounds/round-19/ROUND-19-总报告.md`（115 条立案，复核后 P0 0 / P1 2 / P2 33 / P3 80）
- 原则：最小侵入；每批可独立构建与验证；不新增第三方依赖；保持 Native AOT 与 x64/ARM64 双平台可编译；不改动与本批无关的用户改动
- 状态：**待独立复核**（复核通过后再落地）

---

## 0 分批总览

| 批 | 主题 | 条目数 | 风险 | 验证方式 |
|---|---|---|---|---|
| B1 | P1：关闭期写盘屏障 + 云备份保留安全 | 2 | 中（涉及退出序列与远端删除） | build + 全量测试 + 重启验证 |
| B2 | 持久化恢复语义（"异常即损坏"边界） | 6 | 中（触及设置/布局/Todo 三条加载链） | build + 存储相关测试 + 手工构造损坏文件 |
| B3 | 更新/备份/归档/监视 | 5 | 低-中 | build + 备份/更新相关测试 |
| B4 | 窗口、会话、ViewModels | 8 | 中（UI 线程与关闭路径） | build + 全量测试 + 重启验证 |
| B5 | WidgetContents | 6 | 中（内容层生命周期） | build + 全量测试 |
| B6 | 原生层与 Helpers | 6 | 低（多为防御性） | build + AOT 冒烟脚本（若环境允许） |
| — | 记录不修（架构级，单独立项） | 3 | — | — |

**不修/延后**：`R19-S6-01`（内容层 `Dispose` 期 flush 契约）、`R19-S2-01` 的根治形态（`IWidgetContent.OnDeactivated` 异步化）、`R19-S3-01`（`Handled = true` 全局吞异常）—— 三者都需要接口/全局策略变更，本批只做**最小可行缓解**并记录债务（见 §4）。

---

## B1 P1 批（先做）

### B1.1 `R19-S2-01` 删除路径的写盘失败收口（复核后 P2，仍按最高优先级修）

- 位点：`src/DeskBox/Services/WidgetManager.cs:2237-2285`（`DeleteWidgetAsync` 持久化尾部）
- 复核更正：`:2274` 是 `await _settingsService.SaveAsync()`，写盘是被等待的；但 `SaveAsync` 的签名是 `Task SaveAsync(bool notifySubscribers = true)`（`SettingsService.cs:1104-1116`），**失败被内部吞掉**（只有 `SaveToFileOnlyAsync()` 返回 bool，且仅用于清 `_hasPendingSave`）。真实缺陷 = 写盘失败对调用方不可见 + Glance/Todo store 删除（`:2246`/`:2260`）先于写盘 + `finally`（`:2277-2284`）无条件释放墓碑。
- 修法：
  1. 该路径改用 `await _settingsService.SaveToFileOnlyAsync()`（返回 `bool`）并检查结果；失败时 `App.Log` + 保留墓碑（不删除）+ UI 反馈"删除未保存"。
  2. 把 `GlanceWidgetStore.DeleteForWidgetAsync`/`TodoWidgetStore.DeleteForWidgetAsync` 移到写盘成功**之后**（写盘失败则 store 不删，避免"配置在、数据没了"）。
  3. 可选：失败时重试一次（短退避）。
- 风险：调整顺序后若 store 删除失败，会出现"配置已删、store 残留"（比丢数据轻，且可加清理任务）。
- 不做：不改 `IWidgetContent` 契约（属 §4 债务）。### B1.2 `R19-S10-01` 云备份保留安全

- 位点：`src/DeskBox/Services/CloudBackupService.cs:346-371`、`:596-616`、`:720-747`
- 修法：
  1. `:604` 的判定拆成三态：`Verified` / `Unverified`（`entry.Length is null`）/ `Mismatch`；只有 `Verified` 才算通过，`Unverified` 保留"存在但未校验"语义。
  2. `:356-369` 保留清理加守卫：`uploadVerified == false` 时**跳过**删除。`CloudBackupRemoteEntry` 只有 `(name, length, lastModified, isCollection)`（`ICloudBackupTransport.cs:41`），没有"已验证"标记，因此"保护最后一个好快照"必须用**上传前清单**实现：上传前取一次 `ListAsync`，把其中最旧的… 改为保留该清单中最新一项的名字，作为 `ApplyRetentionAsync` 的 `protectedName` 参数，永不删除。
  3. `ApplyRetentionAsync` 增加保护：永不删除"最近一次已验证快照"（按 `LastModified` 排序后保留末尾一个已验证项）。
  4. `MarkSuccessAsync(options, uploadVerified)` 维持现状（不阻断成功标记），但 `CloudBackupRunCompletedInfo` 增加 `Degraded` 语义供 UI 提示（最小改动：复用现有 `UploadUnverified` 字段并在 UI 文案区分）。
- 风险：保留策略变保守 → 远端快照可能短暂多于 `RetentionCount`；可接受（宁多删少）。

---

## B2 持久化恢复语义（6 条）

| 条目 | 位点 | 修法 | 风险 |
|---|---|---|---|
| `R19-S8-01` | `WidgetGroupSettings.cs:97-102`、`:167`；`SettingsService.cs:2779`、`:2785`；`WidgetLayoutStore.cs:273-308` | 在归一化入口统一剔除 `null` 元素（`Where(w => w is not null)`），并在 `NormalizeStructure` 中修复 `null` **元素**（当前只修 `null` 列表）；`SettingsService.cs:2785` 的 `foreach` 加空判 | 低 |
| `R19-S8-02` | `TodoWidgetStore.cs:195-204`、`:446-456`、`:504-510` | 把 `Normalize` 移出反序列化回调（改为 load 后显式调用，回调只做 `Deserialize`）；`NormalizeSortOrders`/`NormalizeRecurrenceSeriesIds` 对 `null` 元素过滤、对重复 `Id` 去重（保留首个并记录日志） | 中（改变加载顺序，需覆盖"旧文件 + 迁移"路径） |
| `R19-S8-03` | `ResilientJsonStore.cs:104-115`、`:120-127`、`:154-166`、`:526-547` | 回调边界区分异常类型：`JsonException`/`NotSupportedException`（形状问题）→ 归一化修复通道；其余异常仍隔离。隔离保留份数从 2 提到可配置（默认 3） | 中 |
| `R19-S8-04` | 枚举反序列化点（`WidgetKind`/`ScreenBindingMode` 已有降级；`ViewMode`/`SortMode` 直接抛） | 统一用 `JsonStringEnumConverter` 的容错子类或显式 `TryParse` 降级到默认值 + 日志；禁止在持久化文档里因未知枚举抛异常 | 低 |
| `R19-S8-05` | `SettingsService.cs:983-989` | **不撤销 DEF-075 的盖章决定**（防迁移重放是刻意的），改为：覆盖原文件前把原文件复制到 `settings.json.recovery-<ts>.bak`，让用户可救回；同时把 `LastLoadRecoveryState` 透出到诊断面 | 低 |
| `R19-S10-02` | `SettingsMigrationService.cs:600` | `settings.WidgetTopologyLayouts?.Count ?? 0`，并把整条迁移链的空值读取统一加 `?.` | 低 |

---

## B3 更新/备份/归档/监视（5 条）

| 条目 | 位点 | 修法 | 风险 |
|---|---|---|---|
| `R19-S1-02` | `DeskBoxDataBackupService.cs:2988`、`:3017` | `SingleOrDefault` → `FirstOrDefault` + 重复条目日志；与解包侧 DEF-104 的修法对齐 | 低 |
| `R19-S1-03` | `FolderWatcherService.cs:954-955`、`:245`、`:623-633` | `StartAsync` 内部 `Stop()` 不再清零 `_reconnectAttempt`（拆出 `ResetReconnectState()` 只给显式启动用）；退避真正递增到 `ReconnectPlateauSeconds` | 低-中（重连语义变化，需测监视恢复） |
| `R19-S1-04` | `FolderWatcherService.cs:980-1003` | `_pendingChanges` 设上限（如 4,096）并合并同路径变更；超限记一条聚合日志而非每事件一条 | 低 |
| `R19-S1-05` | `ArchiveZipService.cs:86-94` | 改为 tmp 文件写入 + 成功后 rename 到最终名（复用 `PersistenceFileMutations` 已有原子移动）；失败清理 tmp | 低 |
| `R19-S1-06` | `CloudBackupService.cs:720-747` | **命名规则已确认**：`BuildRemoteSnapshotName()`（`:646-650`）产出 `DeskBox-CloudBackup-<UTC>-<device8>.zip`（`DeviceIdentity.Id[..8]`，无身份时为 `nodevice`）。保留清理只删"带本机 8 位后缀"的快照，其余（他设备/legacy 无后缀/`nodevice`）**永不删除**，只记一条聚合日志提示远端条目数 | 低（legacy 快照会长期保留，属可接受的保守策略） |

---

## B4 窗口、会话、ViewModels（8 条）

| 条目 | 位点 | 修法 | 风险 |
|---|---|---|---|
| `R19-S2-02` | `SettingsService.cs:1320-1384` | 序列化前在锁内做浅拷贝快照（`Widgets`/`WidgetGroups` 列表复制），写盘用快照 | 低-中（分配略增） |
| `R19-S5-01` | `WidgetShellContentHost.cs:226-244` | catch 内 `outgoing is null` 分支补 `_clearContent()`（与成功路径 `:202-213` 对齐） | 低 |
| `R19-S3-02` | `ShowInfoDialogAsync` 调用点 | 等待语义改为可重入安全（重复调用返回同一任务/忽略），并补取消 | 中（对话框交互） |
| `R19-S3-03` | `RestoreDefaultPreferencesAsync` | 失败路径补日志 + UI 反馈，不回滚已写入的部分 | 低 |
| `R19-S4-01` | Todo 分日边界 | 跨 00:00 时按"当前本地日期"重算分组键，并在计时器触发时刷新（不重建整表） | 中 |
| `R19-S4-02` | `TodoWidgetViewModel.cs:773-783`、`:810-829` | 早退分支补"下一次重复项插入"，与主路径共用插入块 | 中 |
| `R19-S4-03` | `RefreshAsync`/`InitializeAsync` | 抽公共实现，`RefreshAsync` 不再重复一次性初始化（订阅/缓存） | 中 |
| `R19-S4-04` | `EditingAndUndo.cs:261-297` | 撤销从"整表快照"改为"按条目差异恢复"（仅恢复被该操作改动的条目） | 中-高（撤销语义变化，需测） |

---

## B5 WidgetContents（6 条）

| 条目 | 位点 | 修法 | 风险 |
|---|---|---|---|
| `R19-S6-01` | 内容层生命周期 | **最小缓解**：`WidgetShellContentHost.DisposeContent` 前对当前内容调用 `TryFlushPendingSaves()`（新增可选接口 `IPendingSaveFlusher`，实现者：QuickCapture/Todo/Music）；接口异步化留待 §4 债务 | 中 |
| `R19-S6-02` | 笔记保存失败 | catch 中补 `RaiseFeedback`（本地化文案），避免静默 | 低 |
| `R19-S6-03` | 保存闸门 | 加取消令牌 + 超时（如 5 秒），超时记录并提示 | 低 |
| `R19-S6-04` | 缩略图 `async void` | 改为 `async Task` + 调用点 `_ = ...` 前包 try/catch 日志；或沿用现有 `RunGuardedAsync` 模式 | 低 |
| `R19-S6-05` | 原始异常文本直推 toast | 改本地化通用文案 + 日志保留原文 | 低 |
| `R19-S6-06` | 剪切态失效 | 在粘贴/取消/焦点变化/内容变更处失效剪切态；或改为"粘贴时校验源仍存在" | 低-中 |

---

## B6 原生层与 Helpers（6 条）

| 条目 | 位点 | 修法 | 风险 |
|---|---|---|---|
| `R19-S7-01` | `ShellContextMenuProxy.cs:249-278` | `DisposeServer` 移入 gate 内（与取用同一临界区），或 gate 释放后重新获取再释放句柄 | 低 |
| `R19-S7-10` | `Win32Helper.cs:2631-2658` | `DEVMODE` 按系统布局补 `dmDriverExtra` 之后的 union 尺寸（188 字节）或改用 `Marshal.SizeOf` 校验；**需与 R18 同条合并处理** | 低（仅 `EnumDisplaySettingsW` 消费） |
| `R19-S9-01` | `JumpListNativeMethods.cs:12-15`、`JumpListService.cs:28-29` | `bool` 返回改为 `int`（HRESULT）+ `Marshal.GetHRForLastWin32Error` 语义；调用点检查 `>= 0` | 低 |
| `R19-S9-02` | `deskbox-thumbnail-proxy/src/main.rs:1630-1633` | `lpDirectory` 用 ACP（`WideCharToMultiByte(CP_ACP)`）或改调 `*W` 变体 | 低 |
| `R19-S10-03` | `NativeDropTarget.cs:1087-1099` | 导入忙判定提前到写回执之前；已在回执后失败则回写"取消/失败"回执 | 低-中 |
| `R19-S10-04` | `ShellClipboardHelper.cs:26-91` | 第二次 `SetClipboardData` 失败时回退为"仅复制"并提示（不宣称剪切成功） | 低 |

---

## 4 记录不修（架构债务，单独立项）

1. **`IWidgetContent.OnDeactivated` 异步化**（R18 C-1 / R19-S6-01 根治）：影响 8 个实现与宿主提交/回滚路径，需单独设计与回归计划。
2. **`Handled = true` 全局吞异常策略**（R19-S3-01 / R18 C-3）：改为"分类处理 + 上报"，涉及全局错误面与遥测，需单独设计。
3. **`ResilientJsonStore` 隔离份数与语义通道**（R19-S8-03 的完整形态）：本批只做最小语义区分与份数可配，完整"可修复/不可修复"双通道留待后续。

---

## 5 验证门禁（每批完成后）

1. `dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug -p:Platform=x64`（用 `C:\Users\scrip\.dotnet\dotnet.exe`，`DOTNET_ROOT` 指向该目录）。
2. `dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore --verbosity:minimal -p:Platform=x64`，`TEMP`/`TMP` 指向 `E:\DeskBox\.artifacts\test-temp`；**通过数必须等于总数**。
3. 涉及启动/关闭路径的批次（B1、B4、B5）：停掉仓库内 `DeskBox.exe` → 重新构建 → 启动 Debug 实例验证（`dev-restart.ps1` 门禁）。
4. 每批改动后更新本方案 §6 的"实施记录"，并在台账对应行把状态从「待修」改为「已修（批次）」。

---

## 6 实施记录

### 6.1 第一批（2026-10-27，11 条已落地）

构建门禁：`dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug -p:Platform=x64` → **0 错误 / 22 警告（均为既有）**；原生层 `cargo check -p deskbox-thumbnail-proxy --offline` → **通过（仅既有 `AlphaThreshold` 命名警告）**。全量测试结果见 6.3。

| 条目 | 改动文件 | 做法 |
| --- | --- | --- |
| R19-S2-01 | `src/DeskBox/Services/WidgetManager.cs`（`DeleteWidgetAsync`） | 改用既有 `SettingsService.SaveCheckedAsync()` 先落盘，失败即 `App.Log` 并 `return`（不再先删 store）；`persistFailed` 局部量在 `try` **之前**声明，失败时 `finally` 保留 `_deletedWidgetIds` 墓碑，避免下次启动复活已删组件 |
| R19-S10-01 | `src/DeskBox/Services/CloudBackupService.cs` | 上传前 `TryCaptureNewestSnapshotNameAsync` 取最新快照名作 `protectedName`；`uploadVerified == false` 或运行被取消时**整体跳过**保留清理；`ApplyRetentionAsync` 增加 `protectedName` 跳过 + 只删 `IsOwnedSnapshotName`（本机 8 位设备后缀）快照，他设备/legacy/`nodevice` 永不删 |
| R19-S8-01 | `src/DeskBox/Services/SettingsService.cs` | 新增 `PreserveSettingsFileBeforeDefaults()`：加载失败回默认前把 `settings.json` 复制为 `settings.recovered-{yyyyMMdd-HHmmss}.json`（已存在则跳过），异常只捕 `IOException`/`UnauthorizedAccessException` |
| R19-S1-02 | `src/DeskBox/Services/DeskBoxDataBackupService.cs` | `SingleOrDefault` → `Where(...).ToList()`，重复 `manifest.json` 记日志后取第一条，不再抛 `InvalidOperationException` 拖垮整页备份库存 |
| R19-S1-03 | `src/DeskBox/Services/FolderWatcherService.cs` | 新增 `_preserveReconnectAttempt`；`Stop()` 复位退避改为条件复位；重连走 `StartAsync` 时置位、`finally` 清零 → 指数退避不再停在 2 秒 |
| R19-S1-04 | `src/DeskBox/Services/FolderWatcherService.cs` | 变更缓冲超过 `MaxBufferedChangesBeforeReload`（64）时先 `Clear()` 再置 `_requiresFullReload`，避免无限增长 |
| R19-S1-05 | `src/DeskBox/Services/ArchiveZipService.cs` | 归档先写 `*.tmp-<8位guid>`，成功后 `File.Move` 到最终名，失败删临时文件再 `throw` |
| R19-S5-01 | `src/DeskBox/Controls/WidgetShellContentHost.cs` | `CommitPreparedContent` catch 中 `outgoingContent is null` 时补 `_clearContent()`，避免壳继续持有已释放内容的 View |
| R19-S7-10 | `src/DeskBox/Platform/Win32Helper.cs` | `DEVMODE` 补齐尾部 8 个 `int`（`dmICMMethod`…`dmPanningHeight`）→ 188 → **220 字节**，`dmSize` 随之正确 |
| R19-S9-01 | `src/DeskBox/Platform/JumpListNativeMethods.cs`、`src/DeskBox/Services/JumpListService.cs` | 去掉 `[return: MarshalAs(UnmanagedType.Bool)]`，改 `int` 返回 HRESULT；调用方按 `hr < 0` 记失败日志 |
| R19-S9-02 | `native/deskbox-thumbnail-proxy/src/main.rs`、同 crate `Cargo.toml` | 新增 `encode_ansi_path()`（`WideCharToMultiByte(CP_ACP, …)`），`lpDirectory` 不再塞 UTF-8 字节；`windows` crate 增开 `Win32_Globalization` feature |

### 6.2 复核后改判（本轮复核记录见 `docs/quality/rounds/round-19/LEAD-VERIFICATION.md`）

| 条目 | 原级 | 结论 | 依据 |
| --- | --- | --- | --- |
| R19-S2-01 | P1 | **P2** | `SettingsService.SaveAsync` 返回 `Task` 无 bool（`:1104-1116`），"丢弃返回值"表述不成立；真实缺陷是写盘失败对调用方不可见 + 先删 store |
| R19-S8-01 | P1 | **P2** | `ResilientJsonStore` 对可重试读失败保留原文件、对反序列化失败隔离（`:84-94`/`:99`/`:114`），"覆盖原文件"只对 store 之外的失败成立 |
| R19-S8-02 | P1 | **撤销** | `TodoWidgetStore.cs:314-326` 已过滤 null 并 GroupBy 去重 |
| R19-S3-03 | P2 | **P3** | `App.xaml.cs:501` 订阅 `SettingsService.PersistenceFailed`，写盘失败已有 5 分钟节流的用户可见警告（`:4215-4238`） |
| R19-S7-10 | P2 | **维持，但机理更正** | 手算偏移证明 `dmDisplayFrequency` 本就在 184..188（自然对齐正确）；真实缺陷是结构在 188 截断、`dmSize` 少报 32 字节，`EnumDisplaySettingsW` 的缓冲区契约不满足 |
| R19-S1-03 | P2 | **维持，与复核员分歧** | 复核员认为退避本就封顶；实测 `Stop()` 在 `:631` 无条件 `_reconnectAttempt = 0`，且 `StartAsync` 在 `:245` 调用 `Stop()` → 退避确实被永久清零 |

### 6.3 待办（第二批，未开工）

`R19-S2-02`（`AppSettings` 活对象跨线程共享）、`R19-S3-02`（6 处 `ShowAsync` 在 try 外 + `StorageAndUpdates.cs:299` 的 `_ =`）、`R19-S4-01/02/03/04`（Todo 跨日边界、提前返回吞下一次重复、`RefreshAsync` 等同初始化、撤销整表恢复）、`R19-S6-01…06`（含 `_isDisposed` 守卫 + `Unloaded` await 的正确修法，避免打破 `AotPersistenceSmoke.cs:147` 的 `CurrentCount == 1` 断言）、`R19-S8-03/04/05`、`R19-S10-02/03/04`。

原因：这批都涉及状态机或用户可见交互契约（撤销语义、跨日重算、拖放回执协议、`Dispose` 异步化），需要逐条设计与回归用例，不宜在第一批里搭车。


### 6.4 门禁结果（2026-10-27）

- 构建：`dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug -p:Platform=x64` → **0 错误 / 22 警告（全部既有）**。
- 原生：`cargo check -p deskbox-thumbnail-proxy --offline` → **通过**（仅既有 `AlphaThreshold` 命名警告）。
- 全量测试：`dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore -p:Platform=x64` → **6204 通过 / 11 失败 / 1 跳过 / 6216**，与 R18 收尾基线**逐条一致**：11 条失败全部是沙箱令牌写 `%LOCALAPPDATA%`/`HKCU`（`StartupRegistryAccessTests`、`FileDragSafetyTests`、`QuickCaptureServiceTests`、`DesktopOrganizationTests`）与未跟踪文件 `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs` 的 P/Invoke 契约基线噪声，与本次修复无关。
- 因语义变更同步更新的测试契约：
  1. `CloudBackupTransportTests.RunBackupNow_PrunesRemoteBeyondRetention` — 种子改用真实设备后缀、新增"他设备快照必须保留"断言，期望 3 → 4 个远端文件。
  2. `TodoOrphanCleanupContractTests` 首条用例更名 `RemoveWidgetAsync_PersistsRemovalBeforeDeletingTodoStore` — 契约改为"先落盘再删 store"，保留"禁用 feature 前检查剩余 Todo"的断言。
  3. `ModuleBoundaryContractTests` 破坏性文件变更清单 — 新增 `ArchiveZipService.cs = 2`、`SettingsService.cs` 2 → 3。
- 过程中被门禁拦下的两个真实回归（已修）：
  1. 云备份原实现**在上传前**额外调一次 `ListAsync` 取保护名，导致 `CancellationAfterUploadAcceptance_*` 与 `RetentionCancellation_*` 的调用序契约失效（前者提前取消、导出阶段抛 `TaskCanceledException`）。改为在 `ApplyRetentionAsync` 的同一次列举里推导"上一次已验证可用"快照，**不再增加列举次数**。
  2. `TodoOrphanCleanupContractTests` 的文本序断言暴露 S2-01 改动把 store 删除移到了 feature 禁用判定之后，已同步更新契约而不是回退修复。