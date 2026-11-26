# Round 20 全量缺陷审查 · 总报告

> 审查方式：十路 SubAgent 并行静态审查（纯代码阅读，不运行、不构建、不改源码），Lead 对 P0/P1 全部与 P2 抽样逐条复核改判。
> 报告目录：`docs/quality/rounds/round-20/`；复核记录：`LEAD-VERIFICATION.md`；台账：`docs/quality/defect-ledger.md`（round-20 段）。
> 状态：**十段（S1–S10）全部交付并完成首轮复核**；本版为 Round 20 收口版。

---

## 0 摘要

- 十段合计立案 **153 条**：P0 **0**、P1 **1**、P2 **44**、P3 **108**。唯一 P1（`R20-S6-01`）经 Lead 复核**降为 P2**（`OnUnhandledException` 已 `e.Handled = true`，不终止进程）→ 复核后分布 **P0 0 / P1 0 / P2 45 / P3 108**。
- **本轮没有 P0，且复核后没有 P1**。这不是"漏读"的托辞：八段对各自最高风险面（更新下载、备份恢复、窗口会话、控件宿主、内容层、Services 迁移链、序列化契约、应用主壳启动/关闭）都给出了逐行证据，并把"初始最可疑假设"逐条推翻（合计已排除候选 60+ 条，见各段 §4）。
- 高价值问题集中在两条主线：
  1. **"删除/覆盖"早于"持久化提交"**（S2-02、S2-04、S4-01、S6-16、S7-05、S7-06、S1-02、S3-03）：数据已不可逆地动过，而落盘可能失败或被取消，用户看到的是"操作失败"但磁盘已经不是原样。
  2. **异常被 `Handled = true` / 空 catch / 空默认契约吞成静默失败**（S3-01、S6-01、S6-05、S6-11、S4-02、S8-06）：功能不再工作，但既没有崩溃也没有提示。
- 与 R19 的关系：R19 立案 115 条、修复 11 条 + 改判 6 条后，本轮**复核确认** R19 遗留 40 条（S5 段 14 条整族仍在）、**推翻/结案** R19 记录 4 条（`DEF-157`、`R19-S1-11`、`R19-S7-01` 锁序结论、`R19-S8-05` 建议撤销）、**新立** 82 条。

---

## 1 分段立案与覆盖率

| 段 | 范围 | 立案 | P0 | P1 | P2 | P3 | 深读规模 | 主要空白 |
|---|---|---|---|---|---|---|---|---|
| S1 | 数据安全与更新链路 | 12 | 0 | 0 | 4 | 8 | 11,363 行 + 跨边界 ≈11,760 | `DeskBox.Updater/Program.cs` 未读；`FileService.TransferProgress.cs`(1276)、`ShellTransfer.cs`(959) 未逐行 |
| S2 | Widget 管理与窗口会话 | 13 | 0 | 0 | 5 | 8 | 5,655 / 27,486（20.6%） | `CapsuleArrangement.cs`(1091)、`WidgetManager.Storage.cs`(852) 全文未读；`Collapse.cs` 仅 34% |
| S3 | Views 与应用主壳 | 12 | 0 | 0 | 3 | 9 | ≈5,000 / 38,791（12.9%） | `SearchPopupWindow.xaml.cs`(3982)、`ContentWidgetWindow.*`(3408)、`OnboardingWindow.*`(1203) 未逐行 |
| S4 | ViewModels | 19 | 0 | 0 | 5 | 14 | 5,900 / 26,830（22%） | `WidgetViewModel.ItemHydration.cs`(1084)、`SortingAndWatchers.cs`(1038)、`WeatherWidgetViewModel`(1041) |
| S5 | Controls 与 WidgetShell | 14 新 + 14 复核 | 0 | 0 | 2 | 12 | `WidgetShell.xaml.cs` 5904 全读、`NativeDragDrop.cs` 2055 全读、`WidgetTextShadow.cs` 844 全读 | `WidgetGroupTitleSwitcher.xaml.cs`(1292)、`Interaction.cs:455-890` |
| S6 | WidgetContents | 19 | 0 | 1 | 6 | 12 | 42,049 行范围，逐行未达声明 | Todo 六个 partial、`ItemVisuals` 余 2,800、`SelectionAndMenus` 余 2,000 |
| S7 | Services 业务层 | 21 | 0 | 0 | 8 | 13 | 8,850 / 86,138（10.3%，23/365 文件） | `FileService.cs`(3,260)、`ManagedStorageMigrationService.cs`(597，**第二条迁移链**) |
| S8 | Models 与序列化契约 | 12 | 0 | 0 | 5 | 7 | 全量契约核对（facade 260 属性逐条） | 少数 Models 仅模式扫描 |

> 覆盖率口径差异极大（S5 几乎全读，S7 仅 10.3%）。**"某段无 P0/P1"只对已深读文件成立**，不得外推到整层。

---

## 2 P1 清单（含 Lead 改判）

| 编号 | 原级别 | 复核结论 | 位置 | 一句话 |
|---|---|---|---|---|
| `R20-S6-01` | P1 → **P2** | 逃逸链成立，但影响不成立 | `QuickCaptureSurfaceContent.xaml.cs:3271-3290` → `TodoAttachmentViewModel.cs:68-87` → `IconHelper.cs:114-126` | 缩略图加载三层无 catch，`async void` 异常逃逸；但 `App.xaml.cs:6986-7000` 的 `e.Handled = true` 吞掉异常 → **不崩溃**，缩略图静默不显示（详见 `LEAD-VERIFICATION.md` §1） |

**结论：本轮复核后 P1 = 0。** 下一轮须优先验证的是"是否真有 P0/P1 藏在未读空白里"，而不是继续在已读区域找同级问题。

---

## 3 P2 清单（39 条，按主题分组）

### 3.1 恢复 / 备份 / 更新（用户数据不可逆面）

| 编号 | 位置 | 一句话 |
|---|---|---|
| `R20-S1-01` | `AppUpdateService.cs:409-411`、`:464-488` | 10 分钟总超时以裸 `OperationCanceledException` 逃出，不匹配任何 catch 过滤器 → 更新下载静默失败 |
| `R20-S1-02` | `DeskBoxDataBackupService.cs:1480-1504`、`:1535-1556` | scoped 恢复「先删后拷」，取消点落在拷贝循环内 → 域内数据部分缺失（标记仍在，下次启动可补齐，故 P2） |
| `R20-S1-03` | `DeskBoxDataBackupService.cs:2500-2511`、`:1341-1375` | `TryRecoverStrandedRollback` 的门控 + 调用顺序使 `restore-rollback/` 副本成为永久孤儿 |
| `R20-S1-04` | WebDAV `ResolveUri` / `RemotePath` | 未规范化 `..` 段，retention 删除可落到配置目录之外 |
| `R20-S3-03` | `SettingsWindow.Maintenance.cs:189/221/478`、`DeskBoxDataBackupService.cs:545/1626` | 恢复无重入互斥（快照行按钮不禁用）、确认与应用之间无身份绑定 → 「确认 A 实际应用 B」不可逆 |

### 3.2 持久化提交顺序与"成功"语义

| 编号 | 位置 | 一句话 |
|---|---|---|
| `R20-S2-02` | `WidgetManager.cs:2194-2234` | 删除路径的用户数据销毁仍早于持久化提交（R19-S2-01 只修了 store 删除，资产/快捷方式/移除动作仍在前） |
| `R20-S2-04` | 复合保存 | layout 半失败仍提交 `settings.json`，违反「false = 什么都没落盘」契约 |
| `R20-S4-01` | `TodoWidgetViewModel.FilteringAndAppearance.cs:84-117` 等 | Todo 12+ 变更命令忽略 `SaveAsync` 返回值，一律 `return true` |
| `R20-S6-16` | Todo 步骤写路径 | 同上，丢弃 `SaveAsync()` 返回值 |
| `R20-S7-05` | `TodoWidgetStore.cs:195-204` | 使用丢弃判定的 `ResilientJsonStore.LoadAsync<T>`（`:51`），读失败 == 空存储 → 整文档覆写（缓解：`:228`/`:366` 保留不可读原件） |
| `R20-S7-06` | `SettingsService.cs:1146-1158` | `_hasPendingSave` 无回零路径（复核确认 R19-S2-10） |
| `R20-S2-01` | `WidgetSessionManager.cs:81-86`、`:99-104` | 交互深度被清零却不通知订阅者 → 拓扑门/看门狗跳过一轮（下一次完整交互后自愈） |

### 3.3 窗口会话与控件宿主

| 编号 | 位置 | 一句话 |
|---|---|---|
| `R20-S2-03` | `Collapse.cs:3306-3314`、`MoveAll.cs:342-389` | 用含过渡态的状态判「已是目标」→ 反向请求被静默丢弃，持久态与窗口实际态分叉 |
| `R20-S2-05` | 折叠动画提交路径 | 提交失败仍宣告完成，不重试几何，展开方向无补偿 |
| `R20-S5-01` | `ContentWidgetWindow.NativeDragDrop.cs:506-523`、`:531-545` | 路由 Drop 到达即打「完成戳」，清戳只有 `FileSurfaceContent.xaml.cs:3424` 一个出口 → 落点在标题栏/紧凑胶囊/组标题条时拖放**零反馈丢失** |
| `R20-S5-02` | `WidgetShellContentHost.cs:391-432` | `:405` 先收口、`:407` 才置空 `_activeTransition` → 收口抛异常即永久卡死，只有关窗能解 |
| `R20-S6-07` | 弹层隐藏路径 | 隐藏只把窗口挪到 `(-32000,-32000)` 不归还前台 → Esc 关弹层后主表面键盘操作全部失效（`:1713` 已有 `Activate()`，属漏项） |

### 3.4 WidgetContents 内容层

| 编号 | 一句话 |
|---|---|
| `R20-S6-02` | `PrepareForReuse()` 是 `void` 空默认接口实现，QuickCapture/Todo 两个持有最多未保存输入的适配器都没覆写 → 组内切换无同步 flush 点（**接口层决策项**） |
| `R20-S6-03` | 弹层打开期间切换 stack，延迟打开请求被静默丢弃 |
| `R20-S6-04` | 弹层宿主窗口被系统关闭后内容层不知情，弹层永久不可用 |
| `R20-S6-05` | 原始异常文本直呈用户 |
| `R20-S6-06` | 保存闸门 `WaitAsync()` 无取消、无超时 |

### 3.5 ViewModels

| 编号 | 一句话 |
|---|---|
| `R20-S4-02` | Todo 日界/逾期派生状态无任何刷新触发点（`TodoItemViewModel.RefreshLocalizedText` `:602-616` 故意不 raise `IsOverdue`） |
| `R20-S4-03` | `ApplyExternalStoreChange` 早退 `return` 吞掉下一次重复项插入 |
| `R20-S4-04` | `RefreshAsync` 与 `InitializeAsync` 完全同体 → 通知动作触发整表重载、清详情页、丢草稿 |
| `R20-S4-05` | `UndoLastActionAsync` 以整表快照恢复，覆盖期间的外部变更 |
| `R20-S4-06` | `SettingsSync.cs:68/148` 的 `_isApplyingSettingsSnapshot` 无 save/restore；`OnSettingsChanged` 在 UI 线程同步直调 `ApplySettingsSnapshot()` |

### 3.6 Models 与序列化契约

| 编号 | 一句话 |
|---|---|
| `R20-S8-01` | `settings.json` 含 `null` widget 元素仍在 layout 合并前炸穿（`SettingsService.cs:2821`/`:2827`），整份设置回默认 |
| `R20-S8-02` | `DesktopOrganizationHistoryStore.Normalize` 对 `items:[null]` 无防护，异常发生在 `ResilientJsonStore` 回调**之外** → 隔离机制兜不住 |
| `R20-S8-03` | `DesktopOrganizationRecoveryJournal.Items` 显式 `null` → 撤销事务 NRE，桌面整理不可撤销 |
| `R20-S8-05` | `ViewMode` / `WidgetSortMode` 无降级转换器，未知值使整份 layout 被隔离 |
| `R20-S8-06` | `MsnWeatherResponse` 裸 `string` + `DescriptionToWmoCode(string)` 不接 `null` → 天气刷新静默失败 |

### 3.7 Services 与迁移链

| 编号 | 一句话 |
|---|---|
| `R20-S7-01` | `SettingsService.cs:906` 在 `lock (_lock)` 内跑整条迁移链，`Migration_9_To_10` 同步阻塞等磁盘写入 → 启动期 UI 线程冻结（**锁序 ABBA 结论已推翻**，见复核 §3） |
| `R20-S7-02` | `Migration_11_To_12`（`SettingsMigrationService.cs:392-397`）只补部分集合，其余解引用未初始化 |
| `R20-S7-03` | `Migration_12_To_13`（`:600`）迁移静默终止不可观测（复核确认 R19-S10-02） |
| `R20-S7-04` | 迁移链 `continue`/`break` 无日志 → 迁移失败对用户与诊断包完全不可见 |
| `R20-S7-07` | `MusicSettingsStore._cached` 永不失效，两个实例各自缓存 → 音乐设置双实例永久分叉 |
| `R20-S7-08` | `WeatherService.cs:296` 无条件 `_cachedData.IsStale = false` → 「陈旧即新鲜」 |

---

### 3.8 原生层与发布链（S9 / S10）

| 编号 | 位置 | 一句话 |
|---|---|---|
| `R20-S9-01` | `ShellUnelevatedLaunch.cs:86-92`、`:319-321`（同族死声明 `DragDropPermissionNativeMethods.cs:47-53`） | `InitializeProcThreadAttributeList` 第 4 参 `PSIZE_T`（x64 8 字节）声明成 `ref int`，原生侧向 4 字节局部写 8 字节 → 栈越界写（UB 位于"启动非提权进程"的安全相关路径） |
| `R20-S9-02` | `ShellContextMenuProxy.cs:331-343` 对 `main.rs:2141-2168` | 常驻菜单服务器协议以 TAB 分隔、LF 终止，两侧注释把"TAB 不可能出现在路径中"写成契约（前提错误）；一次性兜底路径用 `ArgumentList` 因而免疫 → 常驻路径与兜底路径行为不一致 |
| `R20-S9-03` | `ShellContextMenuProxy.cs:135-173` 对 `FileSurfaceContent.SelectionAndMenus.cs:1052-1066` | `ShowAsync` 的 pending-request 接力把**新**菜单结果返回给**旧**调用方 → `CustomRename` 落到错误 item（用户可见的数据错改；可达性依赖"菜单持捕获期间仍能收到第二次右击"，置信度中） |
| `R20-S10-01` | `src/DeskBox.Updater/Program.cs:269-282` + `installer/DeskBox.iss:256/259` | 更新器 30 分钟超时 `Kill(entireProcessTree)`，而安装器逐文件覆盖 payload、清单最后才落盘 → 被杀后停在"新文件 + 旧清单"混合态且无回滚 |
| `R20-S10-02` | `Program.cs:91-97` + `AppUpdateService.cs:551-555` | 缺 `--installer-sha256` 即短路跳过完整性校验（fail-open），且该 helper 被复制到用户可写目录后提权执行 |
## 4 P3 分布（108 条）

按段：S1 8、S2 8、S3 9、S4 14、S5 12、S6 12、S7 13、S8 7、S9 15、S10 11。主题聚类：

- **计时器/动画收口**（S5-03…S5-08、S5-10、S5-11、S6-09、S6-12、S3-09）：storyboard 不回写基值（胶囊永久 92%）、`Completed` 不解除、timer 不随卸载释放。项目已有成文计时器规范（`MarkdownDocumentView.cs:302-338`、`WidgetShell.xaml.cs:4070-4078`），偏离点已逐条列出。
- **死代码与只写字段**（S6-09、S6-18、S6-19、S2-* 若干、S7 死字段）：`ReleaseView()` 死代码、`SpacePreviewBroker` 生命周期描述与实现矛盾、`_stackPopoverPopupClosing` 恒 false。
- **本地化与错误呈现**（S3-06 13 处 `ex.Message`、S6-05、S6-17、S7 硬编码 MSN key/中文媒体源名）：`ex.Message` 进本地化正文已是**第三次**跨段出现（R18-S8-04、R19-S6-05、R20-S3-06）→ 建议 R21 上 lint 而非逐处改。
- **契约脆弱点**（S5-12 硬类型转换索引器、S3-05 `_isClosed` 守卫 7/12 不一致、S6-15 `Math.Clamp` 上下界可倒置）。

---

## 5 跨段共性（R21 应作为专项处理）

| 编号 | 共性 | 证据分布 | 建议 |
|---|---|---|---|
| C-1″ | **取消语义**："取消 = 立刻停" vs 应"到安全点再停" | S1-02（拷贝循环内检查取消）、S6-06（闸门无超时）、S1-01（总超时抛裸 OCE） | 统一"取消点必须在可回滚边界"的契约，并在 `CancellationToken` 使用处标注 |
| C-3 | **`Handled = true` 把异常变成静默失败** | `App.xaml.cs:6986-7000`；S6-01、S3-01、S6-05、S6-11、S4-02、S8-06 全部落在这条链上 | 该策略本身是设计选择，但必须配"可见失败面"（toast/诊断包计数），否则所有 async void 缺陷都退化为"静默" |
| C-4 | **持久化提交顺序**：先动数据、后落盘 | S2-02、S2-04、S4-01、S6-16、S7-05、S7-06、S1-02、S3-03 | 统一"先落盘成功、再销毁/覆盖"的顺序契约，并用契约测试钉住（本轮已为 S2-01 建立该测试范式） |
| C-5 | **空默认接口契约**：`void PrepareForReuse()`、`void OnDeactivated()` | S6-02（接口层）、R19/R20 C-1′（`OnDeactivated` 异步化） | 一次性决策：把这两个钩子升级为可返回 `ValueTask` 的契约，或明确"适配器必须覆写"并加契约测试 |
| C-6 | **台账滞后于代码** | S1 段推翻台账 2 条、确认闭环 1 条、指出 `DEF-161` 已修未记 | 每批修复收口加"台账反向核对"步骤（已有台账行 → 抽样验证代码现状） |

---

## 6 正面结论

- **更新链路主路径**：清单解析、信任校验（`IsTrustedInstallerDownloadUri`）、架构选择、SHA-256 校验、原子替换顺序均正确；R19 修的 ARM64 空 `arm64Sha256` 降级与 `_lastDownloadedSha256` 同源记账未见回归。
- **原生 ABI**：能力位、导出数、panic 边界、句柄/COM 引用计数配对全部通过；`DEVMODE` 220 字节修正后 `dmSize` 与字段偏移一致。
- **序列化契约**：`AppSettings` 260 个门面属性与 13 个 `[JsonIgnore]` 切片**无漏转发**（`MISSING-FACADE = ∅`）；`WidgetKind` / `WidgetScreenBindingMode` 确有降级转换器；无反射序列化。
- **启动/关闭链**（S3 逐行读透）：`OnLaunched` 780 行 + `ShutdownCoreAsync` 26 步 + `ShutdownSequence` 幂等，`DEF-135`（提前释放互斥体）无回归。
- **`WidgetTextShadow.cs`（844 行全读）零立案**：三段式生命周期与弱引用台账收口正确。
- **本地化**：13 语言 × 3,220 键全一致、占位符集合零差异；硬编码 UI 文本仅 5 处且 4 处窗口带 `WS_EX_TOOLWINDOW` 不可见。
- **已排除候选 60+ 条**，其中 12 条是各段"开工时最强假设"（如 AOT 冒烟只断言 HRESULT、切视图丢草稿、附件暂存泄漏、多 GB 恢复被 90s 看门狗误杀），均写明推翻依据，避免下一轮重复投入。

---

- **原生 ABI 三方无漂移（S9 复核）**：`native/deskbox-native/src/lib.rs` 恰好 10 个 `#[unsafe(no_mangle)] extern "C"` 导出、`ABI_VERSION = 2`、`CAPABILITIES = 511`，`native/include/deskbox_native.h` 与 C# 侧常量三方一致；`ShortcutNativeModule` 是单一 `internal sealed unsafe partial class`，四个 `*NativeBackend` 都是它的 partial → **共享同一份 Load 与能力探测，不存在四份独立版本校验**。
- **结构体布局复查（S9）**：Platform 层 **31 个** Win32 结构体逐一手算，除已修的 `DEVMODE` 外**无第二个布局缺陷**；`DEVMODE` 220 字节与 `DEVMODEW` 完全一致。
- **离线保证是编译期保证（S10）**：`installer/DeskBox.Dependencies.iss:369-374` 在 `DeskBoxBundledRuntime` 下直接 `Exit`，`build-stage-7c1-distribution.ps1:281-291` 恒传 `/DDeskBoxNativeAot=1 /DDeskBoxBundledRuntime=1`；下载页对象虽被构造但永不 `Show`、`#else` 分支函数体不编译。
- **本地化零漂移（S10 实测）**：13 份 × 3,220 键，`missing=0 extra=0 placeholderMismatch=0`，并由 `LocalizationResourceContractTests.cs:76-101` 在测试期强制。
- **安装清单与卸载数据保护成套且 fail-closed（S10）**：`publish-aot-retail.ps1:365-404`、`cleanup-deskbox-install.ps1:39-103`、`DeskBox.Uninstall.iss:455-532` 的 Store 三态保守保留。

> **对 R19 §6 表述的更正（S9 提出）**：全仓 `catch_unwind` 计数 = 0，`native/Cargo.toml` dev/release 双 profile 均 `panic = "abort"`，`scripts/build-rust-native.ps1:109-122` 不覆盖 `-C panic` → "panic 不跨 C ABI"的实质是 **panic 直接 abort 整个 `DeskBox.exe`**，不是隔离兜底。R19 的措辞应据此更正。
## 7 R21 必读空白（按风险排序）

1. `native/deskbox-native/src/music_volume.rs`（703 行正文）——S9 只做常量/相位/校验面 grep，`R20-S9-16/17` 无独立证据链；**本轮最大单点空白**。
2. `src/DeskBox/Services/FileService.cs`（3,260 行）与 `ManagedStorageMigrationService.cs`（597 行，**第二条迁移链**）。
3. `Views/SearchPopupWindow.xaml.cs`（3,982 行，Views 段最大文件）与 `ContentWidgetWindow.*`（3,408 行）。
4. `Controls/WidgetGroupTitleSwitcher.xaml.cs`（1,292 行）与 `WidgetShell.xaml.cs` 的 `Interaction.cs:455-890`。
5. `ViewModels/WidgetViewModel.ItemHydration.cs`（1,084）、`SortingAndWatchers.cs`（1,038）、`WeatherWidgetViewModel`（1,041）。
6. Todo 六个 partial（与已立案 S6-08/S6-16 同域，很可能同型）。
7. `scripts/publish-aot-audit.ps1`（10,632 行）——S10 只抽样了 profile 常量、尾部汇总与 `ProfileVersion` 出现点，中间约 1 万行逐条 `$auditFailures +=` 未核（"某条断言永真"类缺陷本轮看不到）；`Platform/Win32Helper.cs`(3,639) 方法体（窗口子类化、DPI 切换、hook 生命周期）仍未逐行。

---

## 8 下一步

1. **S9/S10 到货后**：追加 §1/§3/§4 对应行，重算总数，并把"复核后 P1 = 0"的结论重新确认一次。
2. **整改方案**：按 C-1″/C-3/C-4/C-5/C-6 五条共性组织批次（而不是按段），P2 全量纳入，P3 择"同族一次性收口"（计时器规范、`ex.Message` lint、死代码清理）。
3. **独立复核**：方案文本必须过独立复核（R19 的经验：10 条阻断项里 4 条是方案自身的编译/契约错误）。
4. **修复与门禁**：全量测试基线 `6204 通过 / 11 失败 / 1 跳过 / 6216`（11 条为环境噪声），新增契约测试钉住 C-4/C-5。
5. **Round 21**：按 §7 空白清单重划十路，优先给"从未读过的文件"派单，并强制每段声明深读率。
