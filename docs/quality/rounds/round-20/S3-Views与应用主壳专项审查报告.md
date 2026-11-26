# Round 20 · S3 段专项审查报告：Views 与应用主壳

- 审查对象：`src/DeskBox/App.xaml.cs`（7475 行）及应用主壳相关 partial（`App.Startup.cs`、`App.Tray.cs`、`Services/StartupPipeline.cs`、`Services/ShutdownSequence.cs`）；`src/DeskBox/Views/` 下除 `WidgetWindowBase*` 外的全部 57 个文件（28,965 行，按 `Measure-Object -Line` 计，不含空行）
- 审查方式：**纯静态**（未运行应用、未 build、未 test、未修改任何源码/配置/脚本/测试）
- 基线提交：工作区当前状态（含 R19 整改批：`FailStartup` 防重入、`MarkCleanExit` 移入 try、`settings-flush` 步骤、`AppWindow.Closing` 隐藏复用）
- 审查日期：2026-10-27
- 关联文档：`AGENTS.md`、`docs/quality/rounds/round-19/ROUND-19-总报告.md`（§3.3/§7）、`docs/quality/rounds/round-19/S3-Views与应用主壳专项审查报告.md`、`docs/quality/defect-ledger.md`（round-17/18/19）、`docs/quality/rounds/round-20/S2-Widget管理与窗口会话专项审查报告.md`

---

## 0 摘要

本段以「启动/关闭序列的顺序与资源释放」「`async void` 与对话框并发」「页面状态与 ViewModel 生命周期」「用户可见错误处理」「本地化来源」五条主线复核 R19-S3 的 5 条立案，并按 R19 §7 的要求把注意力放在 `App.xaml.cs` 的启动致命路径与关闭编排上（这两段 R19 只做了结论级引用，未逐行读）。本轮补上了 `App.Startup.cs` / `Services/StartupPipeline.cs` / `Services/ShutdownSequence.cs` 三个此前无人读过的编排文件，以及 `SettingsWindow.*` 十三个 partial 中 R19 未展开的装载/导航/维护三条链。

**立案 12 条：P0 0 / P1 0 / P2 3 / P3 9。** 其中新立案 7 条、复核确认 5 条（2 条延续 R19-S3、3 条延续 round-17 的 DEF）。

三条最值得复核的结论：

1. **本地备份恢复路径没有任何重入互斥，而「确认」与「实际应用」之间没有身份绑定**（R20-S3-03，新立案，P2）——`RestoreDataBackupFromPathAsync`（`Views/SettingsWindow.Maintenance.cs:221-316`）只禁用 `RestoreDataBackupButton` / `ExportDataBackupButton` 两个按钮（`:228-229`），而快照行的 Restore 按钮（`:478-486`）**始终可用**。`PrepareRestoreAsync` 虽然用 `_gate` 串行化（`Services/DeskBoxDataBackupService.cs:541`），但它在拿到闸门后的第一件事就是 `DeletePendingRestoreCore()` 无条件删掉共享 marker（`:545`），随后写入自己的 marker（`:576-588`）；`ConfirmPendingFullRestoreAsync`（`:1626`）**不接受任何身份参数**，确认的是「磁盘上此刻的那个 marker」。于是在一次准备（数秒到数十秒）期间点第二个快照的 Restore，第二个准备会删掉第一个的 marker 并换成自己的，第一个对话框的 Confirm 随后读到的是**别人的 marker**。高概率后果是「用户确认的恢复被静默取消、只看到一句泛化的失败」；窄窗口后果是「确认 A、实际全量替换成 B」——后者不可逆。这是 round-17 `DEF-144`（服务层缺 identity）在视图层的**触发器**，两者必须一起修。
2. **`ShowInfoDialogAsync` 的缺陷不是孤立的一处，而是 35 处 `ShowAsync` 里只有 3 处走了仓库自己写的协调器**（R20-S3-02，复核确认 R19-S3-02，P2）——本轮把 R19 的结论复核到行：定义仍在 `Views/SettingsWindow.DataTools.cs:418-434`（无 `XamlRoot` 判空、无 `try/catch`、不排队），调用点仍是 33 处；而 `Views/SettingsWindow.DialogCoordination.cs:18-64` 的 `ShowDialogWhenFreeAsync`（12 次重试 × 250ms，专门 catch `COMException 0x80000019`）全仓只有 `Views/SettingsWindow.StorageAndUpdates.cs:444/493/652` 三处在用。R19 之后的整改没有触及这条链。
3. **`SettingsSections/` 目录里的对话框守卫是「多数有、两处没有」，而 R19 的位点清单一个都没覆盖**（R20-S3-04，新立案，P3）——`Views/SettingsSections/SearchSettingsSection.xaml.cs:203-242` 的 `EverythingAboutButton_Click` 是 `async void`，`:205` 构造 `ContentDialog` 时直接 `XamlRoot = XamlRoot`（UserControl 自身，**无判空**），`:241` 裸 `await dialog.ShowAsync()`；同文件 `:418-441` 的 `SearchHotkeyCaptureButton_Click` 却在 `:420` 写了 `if (XamlRoot is null || ...) return;`——同文件内的不一致证明 `:205` 是遗漏而非设计。`Views/SettingsSections/DisplaySettingsSection.xaml.cs:504-558` 更直接：`:521` 构造对话框（无判空），`:532` 的 `await dialog.ShowAsync()` **整句在 `try` 之外**（`try` 从 `:538` 才开始），异常必然逃出 `async void`。对照组说明这不是目录级习惯：`GlanceWidgetSettingsSection.xaml.cs:668`、`:714` 与 `ScreenshotSettingsSection.xaml.cs:88` 都写了 `XamlRoot is null` 守卫。

其余 P3 集中在四条结构性债务上：`SettingsWindow` 十三个 partial 之间的 **post-await `_isClosed` 守卫不一致**（R20-S3-05）、**13 处把原始 `ex.Message` 拼进本地化对话框正文**（R20-S3-06，同类约定第三次被违反）、**导航早退导致 Glance 设置列表不刷新**（R20-S3-07）、以及启动收尾与关闭竞态上的两处 fire-and-forget（R20-S3-08 / R20-S3-09）。

正面结论也写清楚：`SettingsWindow_Closed` 的释放面（`Views/SettingsWindow.xaml.cs:453-527`）与 `ShutdownCoreAsync` 的 26 步关闭序列（`App.xaml.cs:6829-6985`）质量都高，`DEF-135`（关闭序列提前释放单实例互斥体）的修复**未见回归**；`Services/StartupPipeline.cs` 的「长恢复被 90s 看门狗误杀」这一原本最可疑的假设，被备份服务自己埋的逐文件心跳**推翻**（见 §4.2 E1）。

---

## 1 覆盖率

### 1.1 范围清单与实测行数

| 文件 | 行数 | 本轮读取 |
| --- | ---: | --- |
| `src/DeskBox/App.xaml.cs` | 7475 | 305-542（构造函数全量）、861-1004（日志管线）、1060-1139、1161-1940（`OnLaunched` 全量）、2294-2326、2544-2567、4560-4789、6670-7024（关闭序列 + 异常钩子全量）+ 全文件方法索引 grep |
| `src/DeskBox/App.Startup.cs` | 324 | **全文** |
| `src/DeskBox/App.Tray.cs` | 1745 | 300-419（托盘创建重试 + 生命线建立）+ 定点 grep |
| `src/DeskBox/Services/StartupPipeline.cs` | 208 | **全文** |
| `src/DeskBox/Services/ShutdownSequence.cs` | 74 | **全文** |
| `src/DeskBox/Services/DeskBoxDataBackupService.cs`（范围外交叉） | 3895 | 524-593（`PrepareRestoreAsync` 全量）+ marker 生命周期 grep |
| `src/DeskBox/Views/SettingsWindow.xaml.cs` | 960 | 200-539 |
| `src/DeskBox/Views/SettingsWindow.Maintenance.cs` | 592 | 180-360、440-560 |
| `src/DeskBox/Views/SettingsWindow.Navigation.cs` | 1540 | 71-96、457-534、536-705 |
| `src/DeskBox/Views/SettingsWindow.DeferredSections.cs` | 331 | 14-330 |
| `src/DeskBox/Views/SettingsWindow.DataTools.cs` | 435 | **全文** |
| `src/DeskBox/Views/SettingsWindow.DialogCoordination.cs` | 64 | **全文** |
| `src/DeskBox/Views/SettingsWindow.StorageAndUpdates.cs` | 637 | 597-670 + 定点 grep |
| `src/DeskBox/Views/SettingsWindow.QuickCaptureColors.cs` | 178 | 18-97 |
| `src/DeskBox/Views/SettingsWindow.CloudBackup.cs` | 519 | 110-130、175-190、268-282 + 定点 grep |
| `src/DeskBox/Views/SettingsSections/SearchSettingsSection.xaml.cs` | 473 | 203-473 |
| `src/DeskBox/Views/SettingsSections/DisplaySettingsSection.xaml.cs` | 1005 | 504-603 + 定点 grep |
| `src/DeskBox/Views/SearchPopupWindow.xaml.cs` | 3982 | 3792-3839 + 定点 grep（`async void` 11 处已定位） |
| `src/DeskBox/Views/{DisplayIdentifyOverlayWindow,StackPopoverHostWindow,StackPopoverInlineRenameWindow,WidgetDetachPlacementPreviewWindow}.cs` | 212/335/207/416 | 窗口样式与 Title 定点 |
| `src/DeskBox/Views/ScreenshotCaptureWindow.xaml.cs` | 1793 | 250-266、477 + 定点 grep |
| **本段范围合计** | **38,791** | **约 5,000 行（12.9%）** |

> 说明：本段文件量本身极大（57 个 Views 文件 28,965 行 + 7475 行主壳 + 4 个编排文件 2,351 行），12.9% 的逐行覆盖率**不能**按 S2 段那种「状态机文件读透」的标准衡量。本段的覆盖策略是「主壳编排链逐行读透 + Views 全量结构性扫描（`async void` / `ShowAsync` / 事件订阅 / `_isClosed` / `ex.Message` 五张全量清单）+ 高密度 partial 逐行」，见 §1.2/§1.3。

### 1.2 结构性全量扫描（覆盖 100% 文件，非逐行）

五张清单均对 `src/DeskBox/Views/` 全 70 个 `.cs`（含 `SettingsSections/`、`Dialogs/` 子目录）与 App 核心 partial 全量生成，**无抽样**；下列计数均为**递归**结果：

| 清单 | 全仓计数 | 用途 |
| --- | ---: | --- |
| `async void` 事件处理器（Views，排除 `WidgetWindowBase*`） | **123**（含 `WidgetWindowBase*` 则 132） | 异常漏斗面 |
| `async void`（App 核心 partial，排除 `App.Aot*Smoke`） | **4** | 同上 |
| `new ContentDialog` | **31** | 对话框并发面 |
| `.ShowAsync(` | **35** | 排队协调器采纳率 = 3/35 |
| 丢弃式 `_ = ...Async(` | **61** | 未观察 Task |
| 单行空 `catch {}` | **2**（Views 1 + App 核心 1） | 容错面（均为日志管线，属设计，见 §4.2 E4） |
| `ex.Message` 出现在 Views | **93**（其中 13 处进入用户可见文案） | 见 R20-S3-06 |
| `_isClosed` 出现次数（`SettingsWindow*.cs`） | **30**，分布在 7 个 partial；另 5 个含异步续体的 partial 为 **0** | 见 R20-S3-05 |

### 1.3 方法级覆盖（本段核心编排链）

- **启动链**：`App.xaml.cs` 构造函数 `:305-542` 逐行；`OnLaunched` `:1161-1940` 全 780 行逐行；`App.Startup.cs` 的 `MarkStartupProgress`（`:46`）、`StartStartupWatchdog`（`:57`）、`FailStartup`（`:110`）、`BuildFatalStartupMessage`（`:170`）、`EnsureStartupProducedUsableSurfaceAsync`（`:210-268`）、`WatchShellAboveAppTrayFailure`（`:276`）全读；`Services/StartupPipeline.cs` 全文。
- **关闭链**：`ShutdownForUpdateAsync`（`:6670`）、`ShutdownForRestartAsync`（`:6676`）、`ExitApplication`（`:6682`）、`ArmShutdownExitBackstop`（`:6698`）、`ShutdownApplicationAsync`（`:6722`）、`ShutdownCoreAsync`（`:6829-6985`）逐行；`Services/ShutdownSequence.cs` 全文；`FlushSettingsForEndSession`（`:2544-2567`）。
- **异常钩子**：`OnUnhandledException`（`:6986-7000`）、`RegisterGlobalExceptionBackstops`（`:7010-7024`）逐行。
- **设置窗口生命周期**：构造 `:200-317`、`ShowWindow` `:319-352`、`IsVisibleToUser` `:358`、`CloseForShutdown` `:360-364`、`RefreshOnReopen` `:366-377`、`SettingsRoot_Loaded` `:395-411`、`SettingsWindow_AppWindowClosing` `:427-448`、`SettingsWindow_Closed` `:453-527` 逐行。
- **设置窗口装载/导航**：`EnsureSettingsSectionCreated`（`DeferredSections.cs:57-257`）、`InitializeSettingsSectionElements`（`Navigation.cs:71-83`）、`ShowSettingsSection`（`Navigation.cs:536-671`）、`PlaySettingsSectionEnterTransition`（`:673-705`）、`ShowSection`/`ShowGlanceSection`（`:457-467`）、`NavigateToSettingsSection`（`:509-534`）逐行。
- **对话框链**：`ShowInfoDialogAsync`（`DataTools.cs:418-434`）、`ShowDialogWhenFreeAsync`（`DialogCoordination.cs:18-64`）、`ConfirmManagedStorageActionAsync`（`DataTools.cs:394-416`）、`QueueUpdateInstallResultDialog` + `ShowUpdateInstallResultDialogAsync`（`StorageAndUpdates.cs:606-670`）逐行。
- **备份/恢复链**：`RestoreDataBackupFromPathAsync`（`Maintenance.cs:221-316`）、`RestoreDataBackupButton_Click`（`:189-219`）、`RestoreSnapshotButton_Click`（`:478-486`）、`DeleteSnapshotButton_Click`（`:488-511`）、`RefreshBackupSnapshotInventoryAsync`（`:440-475`）、`CreateBackupSnapshotButton_Click`（`:318-360`）、`PrepareRestoreAsync`（`DeskBoxDataBackupService.cs:530-593`）逐行。

### 1.4 未覆盖空白（诚实声明）

以下文件**只做了结构性 grep，未逐行读**，本段对其内部逻辑不作任何断言：

| 文件 | 行数 | 空白原因 |
| --- | ---: | --- |
| `Views/SearchPopupWindow.xaml.cs` | 3982 | 本段最大单文件。已定位 11 处 `async void`（`:231/233/242/284/2763/2855/3759/3764/3769/4408/4425`）与 `DEF-174` 位点，但键盘处理、结果激活、`Closed` 收尾链未读 |
| `Views/ContentWidgetWindow.*`（6 个 partial） | 3408 | 宿主行为属 R18/S2 已覆盖区，本段仅扫 `async void`（`WindowInteraction.cs:80/109`） |
| `Views/OnboardingWindow.*`（3 个 partial） | 1203 | 未读。仅知 `OnboardingWindow.xaml.cs:291/307` 有 2 处 `async void` |
| `Views/ScreenshotCaptureWindow.xaml.cs` | 1793 | 截图特性属 S6/S2，本段只复核了 2 处局部 |
| `Views/ReleaseNotesWindow.xaml.cs` | 620 | 未读（已确认**无** `async void`，事件订阅 `:82-85` → `:659-661` 成对） |
| `Views/ScreenshotPinWindow.xaml.cs` | 764 | 未读（已确认**无** `async void`） |
| `Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs` | 1126 | 未读。已知 `:90-91` 先 `-=` 再 `+=`（正面范式）；已定位 2 处 `ContentDialog`（`:688`、`:727`）与 2 处 `XamlRoot is null` 守卫（`:668`、`:714`），但未评估两处 `ShowAsync`（`:697`、`:740`）的 `try` 覆盖 |
| `Views/SettingsSections/ScreenshotSettingsSection.xaml.cs` | 144 | 未读。已知 `:88` 有 `XamlRoot is null` 守卫、`:112` 有 `ShowAsync`，未评估 `try` 覆盖 |
| `Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs` | 1042 | 未读 |
| `Views/SettingsWindow.Feedback.cs` | 519 | 未读。已知 `:21/373` 两处 `async void`，`_isClosed` 出现 **0** 次 |
| `Views/SettingsWindow.HotkeyAndAppearance.cs` | 444 | 未读。已知 5 处 `async void`（`:78/162/193/269/436`），`_isClosed` **0** 次 |
| `App.AotManagedUiSmoke.cs` 等 31 个 `App.Aot*Smoke` partial | 约 9,000 | 明确排除（smoke 断言层，R19 §3 观察项 O3 已结论） |

未复核的 R19 遗留条目：`R19-S3-03`（`SettingsViewModel.PreferenceCommands.cs:62-101` + `Maintenance.cs:563-590`）与 `R19-S3-05` 的具体位点（`Navigation.cs:984/1008/1032/1053`、`Maintenance.cs:65`）——本轮**行号已漂移，未重新定位**，故不宣称复核结论，保留台账原状态。

---

## 2 缺陷清单

### R20-S3-01 P2 · 未处理异常在启动生命线建立后被完全静默吞没

- **位点**：`src/DeskBox/App.xaml.cs:6986-7000`（`OnUnhandledException`）、`src/DeskBox/App.xaml.cs:7010-7024`（`RegisterGlobalExceptionBackstops`）
- **状态**：**复核确认（延续 R19-S3-01）**，未修
- **现象**：`OnUnhandledException` 先 `Log($"Unhandled exception: {e.Exception}")` 再无条件 `e.Handled = true`（`:6991`），只有 `!IsStartupLifelineEstablished`（`:6993`）才转 `FailStartup`。生命线一旦建立（托盘创建成功即建立，`App.Tray.cs:370`），此后任何 UI 线程异常都只留一行日志。`RegisterGlobalExceptionBackstops` 的两个钩子同理：`TaskScheduler.UnobservedTaskException` → `Log` + `SetObserved()`（`:7012`），`AppDomain.CurrentDomain.UnhandledException` → 只 `Log`（`:7018`）。
- **影响**：任一 `async void` 处理器逃逸的异常（本轮清单 123 处 `async void`）都变成「点了没反应」。用户侧表现是按钮无响应、对话框不出现、列表不刷新，且没有任何可上报的界面。
- **证据（仓库自身的契约）**：`App.xaml.cs:1902-1939`（`OnLaunched` catch 分三档，最后一档 `ShowStartupFailureNotification`）、`:4215-4238`（`OnSettingsPersistenceFailed` → toast + 5 分钟节流）证明「失败必须用户可见」是本仓的显式契约（台账 `DEF-020`/`EXC-01`/`ST-01`/`R1-062`）。
- **与 R19 的差异**：结论一致，本轮补上一条 R19 未写的事实——`UnhandledException += OnUnhandledException` 与 `RegisterGlobalExceptionBackstops()` 都在**构造函数最末尾**（`:539`/`:540`），因此 `:493-538`（`InitializeComponent`、`ServiceCollection` 构建、12 个服务解析、`StartupService.Configure`）的任何异常**不在这两个钩子覆盖范围内**（会走默认的崩溃对话框，反而是可见的）。这条对修复方向有影响：不要为了「统一」把钩子提前。
- **修复方向**：`e.Handled = true` 之后按节流（复用 `:4215-4238` 的 5 分钟窗口）给一次托盘通知或非模态提示条；`async void` 漏斗层改为统一 `SafeFireAndForget`（`App.xaml.cs:895` 已有实现）。

### R20-S3-02 P2 · `ShowInfoDialogAsync` 缺 `XamlRoot` 守卫、无 catch、不排队，35 处 `ShowAsync` 只有 3 处走协调器

- **位点**：定义 `src/DeskBox/Views/SettingsWindow.DataTools.cs:418-434`；协调器 `src/DeskBox/Views/SettingsWindow.DialogCoordination.cs:18-64`
- **状态**：**复核确认（延续 R19-S3-02）**，未修
- **现象**：`ShowInfoDialogAsync` 直接 `XamlRoot = SettingsRoot.XamlRoot` + `await dialog.ShowAsync()`，无判空、无 `try/catch`、无重试。同文件 `:394-416 ConfirmManagedStorageActionAsync` 在 `:396-399` 有判空，`DialogCoordination.cs:18-64` 的 `ShowDialogWhenFreeAsync` 有判空 + 12 次重试（catch `InvalidOperationException` 与 `COMException HResult 0x80000019`，注释引现场日志 `2026-10-14 08:23`）。
- **本轮实测**：`ShowInfoDialogAsync(` 调用点 **33 处**（`CloudBackup.cs:522/550`；`DataTools.cs:309/316/327/351/358/381/388`；`HotkeyAndAppearance.cs:185/202/459`；`Maintenance.cs:46/54/128/137/169/179/207/276/286/304/330/346/379/415/524`；`StorageAndUpdates.cs:254/265/299/466/547/556`）；`ShowDialogWhenFreeAsync` 使用点仍只有 `StorageAndUpdates.cs:444/493/652` 三处。全仓 `.ShowAsync(` 共 35 处 → **协调器采纳率 3/35 ≈ 8.6%**。
- **影响**：两级后果。(a) 已有对话框打开时再触发 → `ShowAsync` 抛 `InvalidOperationException` → 逃进 `async void` → 被 R20-S3-01 吞掉；(b) 调用点后续的状态刷新语句整段跳过（`HotkeyAndAppearance.cs:185-190`、`:202-208`、`Maintenance.cs:91/115/128`），使「操作成功但界面仍显示旧值」。
- **修复方向**：把 `ShowInfoDialogAsync` 的实现体换成 `ShowDialogWhenFreeAsync`（签名可保持不变，33 个调用点无需改动），这是本段成本最低、收益最高的一处整改。

### R20-S3-03 P2 · 本地备份恢复无重入互斥，且「确认」与「实际应用」之间无身份绑定

- **位点**：`src/DeskBox/Views/SettingsWindow.Maintenance.cs:221-316`（恢复主流程）、`:478-486`（快照行 Restore 入口）、`:189-219`（picker 入口）；交叉 `src/DeskBox/Services/DeskBoxDataBackupService.cs:530-593`（`PrepareRestoreAsync`）、`:1626`（`ConfirmPendingFullRestoreAsync`）、`:254`（`PendingRestoreMarkerPath`）
- **状态**：**新立案**（服务层根因即 round-17 `DEF-144`，仍未修；本条是它在视图层的**触发器**，两者必须一起修）
- **现象链**（逐行可验证）：
  1. `RestoreDataBackupFromPathAsync` 是唯一入口，进入后只禁用两个按钮：`:228 RestoreDataBackupButton.IsEnabled = false;`、`:229 ExportDataBackupButton.IsEnabled = false;`。**没有** `_isRestoring` 之类的互斥字段（全文件 grep 无此符号）。
  2. 第二个入口 `RestoreSnapshotButton_Click`（`:478-486`）走 `RunGuardedAsync("restore-snapshot", () => RestoreDataBackupFromPathAsync(item.Path))`，快照行上的 Restore 按钮**从不禁用**，因此 `PrepareRestoreAsync` 执行期间（解压 + 校验 + rebase 路径，大包可达数十秒）用户仍可点另一个快照的 Restore。
  3. `PrepareRestoreAsync` 确实有闸门：`DeskBoxDataBackupService.cs:541 await _gate.WaitAsync(cancellationToken);`——但**拿到闸门后的第一句**是 `:545 DeletePendingRestoreCore();`，即**无条件删掉磁盘上共享的 `restore-pending.json`**（路径定义在 `:254`），随后在 `:576-588` 写入自己的 marker。
  4. `ConfirmPendingFullRestoreAsync`（`:1626`）**不接受任何 identity 参数**，确认的是「磁盘上此刻那个 marker」。`CloudBackup.cs` 的同族方法注释已写明契约 "Confirmed must equal applied"。
- **后果**：
  - **高概率（静默失败）**：A 的准备返回、A 的模态对话框弹出（`:263`）；B 的准备在 `_gate` 上排队后拿到闸门，删掉 A 的 marker 写入 B 的 marker；B 在 `:263` 的 `ShowAsync` 因已有对话框而抛 `InvalidOperationException` → 落到 `:297` catch → `:302 CancelPendingRestoreAsync()` **把 B 的 marker 也删了** → `:304 ShowInfoDialogAsync` 再抛一次 → 逃出 `RunGuardedAsync` 只留日志。A 的对话框仍在屏上，用户点「恢复」→ `ConfirmPendingFullRestoreAsync()` 返回 false → `:276-279` 显示泛化的 `RestoreFailedBody`。用户看到的是「确认后失败」，日志里没有任何一条能定位到「是另一次点击取消了它」。
  - **窄窗口（不可逆）**：若用户在 B 写完 marker（`:588`）之后、B 的 catch 执行 cancel 之前确认了 A 的对话框，则 A 的确认读到 B 的 marker → **全量替换成 B 的备份**。全量恢复会整体 swap 数据目录，这一步不可逆。
- **为何是 P2 而非 P1**：触发需要用户在数十秒的准备窗口内点第二个 Restore，属「特定条件」；后果的严重分支是窄窗口。若后续确认「双击是常见操作」（触屏/触控板双击列表行很容易触发），应升 P1。
- **修复方向**（需与服务层一起改，任一条单独都不够）：(a) 视图层加 `_isRestoring` 门控并禁用快照行按钮；(b) `ConfirmPendingFullRestoreAsync` 接受 `expectedArchivePath`/`expectedStagingRoot`，与 marker 比对不符即拒绝；(c) `PrepareRestoreAsync` 在覆盖已有 marker 前先检查并拒绝（而不是 `:545` 的无条件删除）。

### R20-S3-04 P3 · `SettingsSections/` 内两处裸 `ShowAsync`（一处无 `XamlRoot` 判空、一处整句在 `try` 外）

- **位点**：`src/DeskBox/Views/SettingsSections/SearchSettingsSection.xaml.cs:203-242`、`src/DeskBox/Views/SettingsSections/DisplaySettingsSection.xaml.cs:504-558`
- **状态**：**新立案**（与 R19-S3-02 / `DEF-148` 同类，但 `SettingsSections/` 目录整体不在那两条的位点清单内）
- **现象**：
  - `SearchSettingsSection.EverythingAboutButton_Click`（`:203-242`）是 `private async void`；`:205` `var dialog = new ContentDialog`，`XamlRoot = XamlRoot`（UserControl 自身，**未判空**）；`:241 await dialog.ShowAsync()`，全程无 `try/catch`、不走协调器。**同文件** `:418-441 SearchHotkeyCaptureButton_Click` 在 `:420` 有 `if (XamlRoot is null || _viewModel is not { IsActive: true } editor) return;`——同文件内不一致，说明 `:205` 是遗漏。
  - `DisplaySettingsSection.MoveAllWidgetsButton_Click`（`:504-558`）是 `private async void`；`:521` `var dialog = new ContentDialog`（`XamlRoot = XamlRoot` 未判空）；**`:532 if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;` 位于 `try` 之外**（`try` 从 `:538` 开始）→ 对话框异常必然逃出 `async void`，且 `:537 MoveAllWidgetsButton.IsEnabled = false` 尚未执行、`:553-557` 的 finally 也不会覆盖到。
  - **对照组（证明不是目录级习惯）**：`GlanceWidgetSettingsSection.xaml.cs:668`、`:714` 与 `ScreenshotSettingsSection.xaml.cs:88` 都写了 `XamlRoot is null` 守卫。5 个使用 `ContentDialog` 的 `SettingsSections` 文件里 3 个有守卫、2 个没有。
- **影响**：设置页「关于 Everything」帮助框与「移动全部组件」确认框在已有对话框打开时静默无响应；`MoveAll` 的失败还会连带后续 `MoveAllWidgetSurfacesToDisplayAsync` 整段不执行。
- **正面参照（同文件内）**：`SearchSettingsSection.EverythingBrowseButton_Click`（`:356-373`）用了 `editor.VisitToken` 取消检查 + `try/catch` + `editor.ReportViewError(ex)`；`DisplaySettingsSection.ShowMoveAllDone` 的 undo 按钮（`:563-591`）有完整 `try/catch`。可见范式在同一文件里就有，缺的只是这两处。

### R20-S3-05 P3 · post-await 生命周期守卫 `_isClosed` 在 `SettingsWindow` 各 partial 间系统性不一致

- **位点**：反例 `src/DeskBox/Views/SettingsWindow.QuickCaptureColors.cs:63-85`（`await` 之后 `:83-84` 直接触碰 XAML 与 WidgetManager，无 `_isClosed`）；正例 `src/DeskBox/Views/SettingsWindow.Maintenance.cs:183-186`、`:308-315`、`src/DeskBox/Views/SettingsWindow.CloudBackup.cs:125`、`:279`、`src/DeskBox/Views/SettingsWindow.StorageAndUpdates.cs:597-603`
- **状态**：**新立案**
- **现象**：`SettingsWindow` 采用「隐藏复用」而非关闭（`SettingsWindow_AppWindowClosing :427-448` 里 `args.Cancel = true` + `_appWindow.Hide()`，注释 `:419-426` 说明这是为了不泄漏整棵 XAML 树），代价是**真正的销毁路径 `SettingsWindow_Closed :453-527` 会 `Content = null`、`ViewModel.Dispose()`、清空 5 个集合**。任何 `await` 之后的续体若不加 `_isClosed` 守卫，都可能落在已拆解的树上。
- **量化**：`_isClosed` 在 `SettingsWindow*.cs` 共出现 30 次，但只分布在 7 个 partial（`xaml.cs` 7、`Maintenance.cs` 8、`CloudBackup.cs` 4、`StorageAndUpdates.cs` 4、`DeferredSections.cs` 3、`Navigation.cs` 3、`LocalizationAndWidgets.cs` 1）；而 `QuickCaptureColors.cs`、`DataTools.cs`、`HotkeyAndAppearance.cs`、`Feedback.cs`、`SectionElements.cs` 这 5 个**含异步续体**的 partial 为 **0 次**。
- **具体可触发点**：`QuickCaptureColors.cs:26/31/36` 三个 `async void` → `:73-82 await QuickCaptureClipboardColorEditor.ShowAsync(...)` → `:84 RefreshQuickCaptureRecordColorButtonText()`。设置窗口在取色对话框打开期间被 `CloseForShutdown()`（`:360-364`）真关闭时，续体在已拆解的树上取控件。异常逃进 `async void` 后被 R20-S3-01 吞掉。
- **置信度**：机制与守卫缺失为**高**（逐行可证）；「实际必然 NRE」为**中**——取决于 `RefreshQuickCaptureRecordColorButtonText` 是否对控件做 `null` 判断（未读该实现）。

### R20-S3-06 P3 · 13 处把原始 `ex.Message` 拼进本地化对话框正文

- **位点**（全部已核对模板末尾确为 `{0}`）：
  - `Views/SettingsWindow.DataTools.cs:318`、`:360`、`:390` → `Settings.ManagedStorage.ActionFailedBody`
  - `Views/SettingsWindow.Maintenance.cs:56` → `Settings.Diagnostics.FailedBody`；`:181`、`:348`、`:417`、`:469`、`:526` → `Settings.DataBackup.FailedBody`；`:555` → `Settings.AttachmentHealth.Failed`
  - `Views/SettingsWindow.StorageAndUpdates.cs:301` → `Settings.Dialog.OpenStorageFailedBody`；`:558` → `Settings.Update.PreUpdateBackupFailedBodyWithError`
  - `Views/SettingsWindow.CloudBackup.cs:121` → `Settings.CloudBackup.BackupNow.Failed`；`:182 return ex.Message;`（`DescribeRestoreFailure` 的兜底分支，返回值被 `:209`/`:306` 拼进 `RestoreFailedBody` 展示）；`:274` → `Settings.CloudBackup.DeleteSnapshot.Failed`
- **状态**：**新立案**（同类约定的第三次违反，非重复立案）
- **现象**：模板本身是本地化的（`src/DeskBox/Strings/en-US.json:836/1156/1430/2449/2470/2859`），但 `{0}` 填入的是 .NET 原始异常消息。13 语言的用户会看到「本地化的引导语 + 未翻译的英文异常串 + 绝对路径」，例如 `DeskBox could not complete the app data backup.\n\nSystem.UnauthorizedAccessException: Access to the path 'C:\Users\...' is denied.`。
- **台账依据（说明这是「约定」而非「个人偏好」）**：`docs/quality/defect-ledger.md:745` `R18-S8-04`（P3，附件拖放失败把原始异常消息直接呈现给用户）、`:904` `R19-S6-05`（P2，"违反本层既有的『异常文本只进日志』约定"）。本段是该约定的**第三次**违反，且是规模最大的一次（13 处 / 涉及 9 个本地化键）。
- **与 R19 §6 的关系**：R19 §6 的「硬编码 UI 文本全仓仅 2 处」结论**不受影响**——本条是「文本来源正确但参数不合规」，不是硬编码。两件事不冲突。

### R20-S3-07 P3 · `ShowGlanceSection` 命中导航早退，切换 glance widget 后设置列表不刷新

- **位点**：`src/DeskBox/Views/SettingsWindow.Navigation.cs:462-467`（`ShowGlanceSection`）、`:551-555`（早退条件）、`:628-631`（被跳过的刷新）
- **状态**：**新立案**
- **现象**：`ShowGlanceSection(string widgetId)` 的顺序是 `EnsureSettingsSectionCreated("GlanceSettings")` → `GlanceSettingsSection.SelectWidget(widgetId)` → `NavigateToSettingsSection("GlanceSettings")`。而 `ShowSettingsSection` 在 `:551-555` 有 `if (SettingsRoot.IsLoaded && sectionTag == _currentSettingsSection) return;`。当用户已经停在 Glance 设置页、从另一个 glance widget 的菜单再次进入设置时，`_currentSettingsSection` 仍是 `"GlanceSettings"` → 早退 → `:630 _ = GlanceSettingsSection.RefreshFromStoreAsync()` 不执行，只有 `SelectWidget` 生效。
- **影响**：选中的 widget 变了，但下方设置项仍显示上一个 widget 的值。属「可恢复不一致」（用户切走再切回即恢复），且要求用户已在该页，故 P3。
- **修复方向**：`ShowGlanceSection` 在早退分支上显式调用一次 `RefreshFromStoreAsync()`；或给 `ShowSettingsSection` 加 `forceRefresh` 参数。

### R20-S3-08 P3 · 启动收尾 `_ = Task.Run(...)` 无 `try/catch`，四步收尾失败只经 GC 记一行

- **位点**：`src/DeskBox/App.xaml.cs:1860-1884`
- **状态**：**新立案**
- **现象**：`OnLaunched` 尾部 `_ = Task.Run(() => { TryMigrateLegacyRegistration(); ApplyDefaultAutoStartOnce(); SweepStaleInstallerDirectories(...); FileService.RecoverPendingCaseOnlyRenames(...); });`——四步共用一个无 `catch` 的 lambda，Task 被丢弃。
- **影响**：任一步抛异常（注册表迁移、自启动项、安装目录清扫、大小写重命名恢复）都会**中断后续三步**，且异常要等 GC 终结时才由 `TaskScheduler.UnobservedTaskException`（`App.xaml.cs:7012`）记一行日志——时序不可预测，日志里也看不出是哪一步。`RecoverPendingCaseOnlyRenames` 被跳过意味着用户文件的重命名恢复静默失败。
- **补充事实**：`TryMigrateLegacyRegistration()` 在构造函数 `:530` 已经同步执行过一次，此处是第二次（推断为幂等设计，**未验证**，置信度中）。
- **修复方向**：改用已有的 `SafeFireAndForget`（`App.xaml.cs:895`，自带 `try/catch` + `Log`），或拆成四个独立的有名 `SafeFireAndForget`，使日志能定位到步骤。

### R20-S3-09 P3 · storm-guard 延迟启动 timer 不入字段、匿名 Tick 永不解绑，关闭竞态下对已 Dispose 的 watcher 调 `Start()`

- **位点**：`src/DeskBox/App.xaml.cs:1724-1753`
- **状态**：**新立案**
- **现象**：桌面自动整理 watcher 的 storm guard 分支创建 `var deferredStart = UiDispatcherQueue.CreateTimer();`，设 `Interval = StartupStormPolicy.SuppressionWindow`，`deferredStart.Tick += (_, _) => { deferredStart.Stop(); DesktopAutoOrganizationWatcher?.Start(); };`。timer **不存入任何字段**，匿名 lambda **从不解绑**。
- **影响**：(a) 若进程在抑制窗口内开始关闭，`ShutdownCoreAsync` 的 desktop-organization-watcher 步骤已执行后，Tick 仍可能触发并对着已 Dispose 的 watcher 调 `Start()`（`?.` 只防 null，不防已释放）；(b) 违反 S2 段记录的本仓定时器范式（`WidgetWindowBase.Collapse.cs:5349-5352` 注释契约 + `OwnedOneShotDispatcherTimer`），也与 R19-S3-04 属同一类「定时器只 `Stop()` 不解 Tick」的债务。
- **置信度**：机制为高；「关闭与抑制窗口重叠」的实际概率为**中低**（抑制窗口是 storm guard，仅在短时间内多次启动时进入）。

### R20-S3-10 P3 · 备份快照列表把 `FailedBody` 当摘要 + finally 无条件解禁按钮

- **位点**：`src/DeskBox/Views/SettingsWindow.Maintenance.cs:463-475`
- **状态**：**复核确认（延续 `DEF-144` 之外的 `DEF-172`）**，未修
- **现象**：`RefreshBackupSnapshotInventoryAsync` 的 catch 用 `Format("Settings.DataBackup.FailedBody", ex.Message)`（`:467-469`）——该键的语义是「备份失败正文」，被拿来当列表摘要；finally `:471-475` 无条件 `RefreshBackupSnapshotsButton.IsEnabled = true` + `_isRefreshingBackupSnapshots = false`。
- **影响**：与 `ExportDataBackupButton` 的 finally（`:183-186`，有 `!_isClosed && !_backupCommands.IsStopping` 守卫）形成同文件内的不一致；窗口已关闭或备份正在停止时仍会解禁按钮。

### R20-S3-11 P3 · 搜索结果右键菜单在 UI 线程同步做 `File.Exists` 与 PE 探测

- **位点**：`src/DeskBox/Views/SearchPopupWindow.xaml.cs:3798`（`BuildResultContextMenu`）、`:3813-3815`（`File.Exists`/`Directory.Exists`）、`:3823`（`ElevatedFileLauncher.CanRunAsAdministrator` → PE 头探测）
- **状态**：**复核确认（延续 `DEF-174`）**，未修（行号已从台账的 `3813-3815/3823` 漂移到 `3798/3813-3815/3823`，位点未变）
- **影响**：每次右键打开结果菜单都在 UI 线程做 1 次 `File.Exists` + 1 次 `Directory.Exists` + 至多 1 次 PE 头读取。搜索结果常指向网络路径/可移动盘/已断开的映射盘，此时弹菜单会卡住整个弹出层（`File.Exists` 在 UNC 路径上可阻塞数秒）。
- **正面参照**：同文件其它位点（`:2802`、`:3618`、`:3959`）同属该模式，说明是系统性写法而非单点疏漏。

### R20-S3-12 P3 · 启动失败通知的阶段名几乎恒为同一值

- **位点**：`src/DeskBox/App.xaml.cs:1948-1960`（`ShowStartupFailureNotification`）、赋值点 `:1188`、`:1547`
- **状态**：**复核确认（延续 `DEF-181`）**，未修
- **现象**：`phaseKey = startupPhase == "widget restoration" ? "Startup.Failure.Phase.Widgets" : "Startup.Failure.Phase.Core"`，而 `startupPhase` 在整个 `OnLaunched`（780 行）里只在 `:1188`（`"settings and services"`）与 `:1547`（`"widget restoration"`）赋值两次。
- **影响**：用户在启动失败时看到的是「核心启动阶段」，无法区分是设置加载、服务解析、托盘创建还是显示器拓扑失败。`StartupStepResults`（`App.Startup.cs`）里其实已有逐步结果，`WriteSummary()` 也只用它写日志——信息存在但没接到用户界面。

---

## 3 观察项

**O1 · `SettingsWindow` 的「隐藏复用」是正确的取舍，但把守卫成本转移给了每个 partial。** `SettingsWindow_AppWindowClosing`（`:427-448`）用 `AppWindow.Closing` 取消 + `Hide()`，注释 `:419-426` 明确说明「XAML 树被原生引用持有，open/close 每轮泄漏一棵设置树」，因此 `Window.Closed` 只保留真关闭语义。这个设计在 R19 §3 O1 已被认可，本轮确认它**确实**避免了泄漏；代价是每个 `await` 续体都要手工判 `_isClosed`，而实际只做到 7/12 个 partial（R20-S3-05）。

**O2 · `QueueUpdateInstallResultDialog` 是「对话框延迟排队」的现成正面范式。** `Views/SettingsWindow.StorageAndUpdates.cs:606-621`：`SettingsRoot.XamlRoot is not null` 则立即 `_ = ShowUpdateInstallResultDialogAsync(outcome)`，否则挂一次性 `SettingsRoot.Loaded` handler 延迟调用；`:623-670` 再判一次 null，最终走 `ShowDialogWhenFreeAsync`（`:652`）。注释 `:649-651` 写明动机（"Queued from the updater process exit path, so it can land while a user dialog is open"）。修 R20-S3-02 时可直接复用这三级结构。

**O3 · 协调器采纳率 3/35 是本段最值得记的单一数字。** `ShowDialogWhenFreeAsync` 是为修一次真实崩溃（`COMException 0x80000019`，注释引 `2026-10-14 08:23` 现场日志）而写的，但此后新增的 32 处 `ShowAsync` 都没走它。这是「修了机制但没改调用点」的典型形态，比单点缺守卫更值得在 R21 定一条静态检查（禁止直接 `new ContentDialog{...}.ShowAsync()`）。

**O4 · 关闭编排质量高，`Bounded` 的「超时不取消 operation」是有意取舍。** `Services/ShutdownSequence.cs` 用 `lock (_gate)` + `Task<bool>? _completion` 实现幂等（重复调用返回同一 Task），`Bounded` 超时抛 `ShutdownStepDeadlineExceededException`，消息里明写 "its operation may still be running"；`App.xaml.cs:6722-6770` 用 `ArmShutdownExitBackstop(150s)` 覆盖整段、再用 `ArmShutdownExitBackstop(5s/3s)` 收尾，`ShutdownHardTerminateGrace = 3s`（`:193`）。三层超时叠加且各自有明确用途，不是冗余。

**O5 · `StartupPipeline` 的类注释与实现不符（文档债）。** `Services/StartupPipeline.cs:41-43` 声称 "legitimately long phases (multi-gigabyte data restore) are covered by the stall watchdog, not per-step timeouts"，但 `RunOptional`/`RunOptionalAsync`/`RunCritical`/`RunCriticalAsync` 都只在**进入时**调一次 `_markProgress()`，步骤执行期间不再心跳（`SlowStepWarnMs = 20_000` 只记一行日志、从不中止）。实际保证来自备份服务**自己**埋的心跳（见 §4.2 E1），而不是这段注释所说的机制。建议把注释改成指向 `DeskBoxDataBackupService` 的心跳点，否则下一个读这段代码的人会误以为看门狗有逐步保护。

**O6 · 4 处硬编码窗口 `Title` 全部落在 `WS_EX_TOOLWINDOW` 窗口上，不构成可见缺陷。** 见 §4.2 E6。

**O7 · R19-S3-03 与 R19-S3-05 本轮未复核。** 两者位点行号已漂移（`Navigation.cs` 现 1540 行、`Maintenance.cs` 现 592 行），本轮未重新定位，故不宣称结论。台账原状态（待修）应保持。

---

## 4 契约与架构隐患

### 4.1 四条跨段共性

**C-1（延续 R18 C-1）异步副作用挂在同步生命周期上。** 本段的实例是 R20-S3-08（`OnLaunched` 尾部的 `Task.Run`）、R20-S3-09（storm guard timer）、以及 61 处丢弃式 `_ = ...Async(`。共同点是「发起方没有任何人持有完成信号」，于是失败只能靠 GC 兜底（`UnobservedTaskException`）或被 `Handled = true` 吞掉。

**C-2「对话框必须排队」是已写下但未推广的契约。** `DialogCoordination.cs` 的存在本身就是契约的证据（它连 `COMException 0x80000019` 这种具体 HResult 都处理了）。采纳率 3/35 说明契约只在一个局部被遵守。R20-S3-02 / R20-S3-04 都是它的直接后果。

**C-3「异常文本只进日志」第三次被违反。** `R18-S8-04` → `R19-S6-05` → 本轮 R20-S3-06（13 处 / 9 个键）。三次都发生在不同层，说明这不是某一层的疏忽，而是缺少一条可执行检查（例如静态扫描 `Format("...FailedBody", ex.Message)`）。

**C-4「隐藏复用窗口」把生命周期守卫成本摊派到每个 `await` 续体。** 本段量化到 7/12 个 partial 有 `_isClosed`。这条与 C-1 叠加时会放大：`async void` + 无 `_isClosed` + `Handled = true` 三者组合 = 完全静默的失效（R20-S3-05 的具体形态）。

### 4.2 已排除候选（含推翻依据）

**E1 · 「多 GB 备份恢复会被 90s 启动看门狗误杀」——推翻。** `Services/StartupPipeline.cs` 的 `Run*` 确实只在进入时心跳，但备份/恢复代码自己埋了 `App.MarkStartupProgress()`：`Services/DeskBoxDataBackupService.cs:521`（逐文件快照循环）、`:3115`（逐文件复制循环，注释 "A multi-gigabyte snapshot legitimately runs longer than the startup watchdog's stall window; each file proves progress."）、`:3594`（分块复制，`bytesSinceProgressMark >= progressMarkIntervalBytes` 时标记，注释 "A single multi-gigabyte file can outlast the startup watchdog's stall window on slow storage"）、`Services/WidgetManager.cs:1037`。看门狗（`App.Startup.cs:57`，500ms 轮询 / `StartupWatchdogStallMs = 90_000`）因此不会误杀。**不立案**，但注释与实现不符记为 O5。

**E2 · 「关闭序列提前释放单实例互斥体」（`DEF-135`）——未见回归。** `ShutdownApplicationAsync`（`App.xaml.cs:6722`）的互斥体释放被 `if (dependentTeardownCompleted)` 门控（依赖 `ShutdownCoreAsync` 的返回值），`ReleaseMutex` 外有 `catch (ApplicationException)`、随后 `Dispose()` + 置 null。与台账 round-17 的修复描述一致。

**E3 · 「关闭时设置未 flush」——推翻。** `ShutdownCoreAsync` 的 `settings-flush` 步骤是 `Bounded`，`Task.Run` 内 `SettingsService.FlushPendingSaveAsync(notifySubscribers: false)` 失败即 `throw new IOException("Final settings flush failed.")`，随后 `PomodoroSettingsStore.WaitForAllPendingPersists()` / `ScreenshotSettingsStore` / `SearchHistoryService` / `MusicSettingsStore` 逐个等待；退订 `PersistenceFailed` 在 `:6969`（flush 之后），顺序正确。另有 `FlushSettingsForEndSession`（`:2544-2567`）作为会话结束的第二道，`flushTask.Wait(3s)` 有界。**唯一遗留**：这条路径失败时只写日志（`:2556/2560/2565`），不弹提示——考虑到这是关闭路径、且 `PersistenceFailed` 订阅在此期间仍有效，判定为可接受，**不单独立案**。

**E4 · 「日志管线两个空 `catch {}`」——设计容错。** `App.xaml.cs:876-878`（`Log` 入队整体 catch）与 `:950-952`（`DrainLogQueue` 写盘内层 catch）都在「日志系统不能因为日志失败而崩溃」的前提下正确；`Log` 有 `MaxQueuedLogLines` 上限（`Interlocked.Increment` 超限即丢弃）避免队列无界。**不立案**（与 R19 一致）。

**E5 · 「`WaitForRelaunchParentExit` 的 pid 复用」——防护完整。** `App.xaml.cs:1073-1121`：`Process.GetProcessById` 后快照 `parent.StartTime`，`WaitForExit(AwaitParentExitTimeoutMs)` 超时后重取进程比对 `StartTime` 判 pid 复用，另有 `catch (ArgumentException)`（父已退出）与兜底 `catch (Exception ex)`。**不立案**。

**E6 · 「4 处硬编码窗口 Title 是本地化缺陷」——推翻。** `Views/DisplayIdentifyOverlayWindow.cs:73 Title = "DeskBox Display Identify"`、`Views/StackPopoverHostWindow.cs:40 Title = "DeskBox Stack Popover"`、`Views/StackPopoverInlineRenameWindow.cs:36 Title = "DeskBox Inline Rename"`、`Views/WidgetDetachPlacementPreviewWindow.cs:93 Title = "DeskBox Detach Preview"`——四处均在设置 Title 后立即加 `WS_EX_TOOLWINDOW`（`DisplayIdentifyOverlayWindow.cs:84-88`、`StackPopoverHostWindow.cs:60`、`StackPopoverInlineRenameWindow.cs:91`、`WidgetDetachPlacementPreviewWindow.cs:107-112`），**不出现在 Alt+Tab 与任务栏**，用户看不到。对照正面例子 `Views/ScreenshotCaptureWindow.xaml.cs:477 Title = _localization.T("Screenshot.Title")`（该窗口参与任务栏）。**不立案**；若将来某窗口去掉 `WS_EX_TOOLWINDOW`，这四处会立即变成可见缺陷。

**E7 · `Views/ScreenshotCaptureWindow.xaml.cs:259 string frameText = "none";`——非 UI 文本。** 该变量在 `:262 App.Log("[Screenshot] Frozen monitor snapshot failed; selection is disabled.")` 的日志分支中被使用，属诊断字符串。**不立案**。

**E8 · 「`EnsureSettingsSectionCreated` 的 `throw` 可在运行期命中」——推翻。** `DeferredSections.cs:66` 会 `throw new InvalidOperationException($"Settings section '{sectionTag}' is not registered.")`，但 `Navigation.cs:71-83 InitializeSettingsSectionElements()` 在构造期已遍历 `SectionRoutes.Keys` 校验每个 `ContentHost.Resources[tag + "SectionTemplate"]` 存在，缺失则在 `:80-81` 抛出并中止构造。运行期不可达。**不立案**（属防御性代码）。

**E9 · 「启动阶段创建的资源在关闭时未清理」——推翻。** `ShutdownCoreAsync`（`App.xaml.cs:6829-6985`）的 26 步覆盖了 `OnLaunched` 里创建的全部长生命周期对象：backup 三个订阅与 runtime、todo-settings、memory-maintenance、display-watcher/transition、lifecycle-watcher、showdesktop-self-heal、hook-watchdog、diagnostics、quick-capture、desktop-organization-watcher、desktop-activation、todo-reminders、notifications、search 三件套、feature-runtimes、global-hotkey、widgets、6 个窗口、settings-flush、app-subscriptions、tray-icon、activation、`Services.Dispose()`、`DrainLogQueue`。**不立案**。

**E10 · 「`WaitForStartupDisplaySettlingAsync` 无界」——推翻。** `App.xaml.cs:2294-2326`：`deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5)`，循环 500ms 检查 `IsTrueSubset`，整体 `try/catch` 记 `[DisplayTopology] Startup settling failed: {ex.Message}`。**有界，不立案。**

---

## 5 统计

| 项 | 数值 |
| --- | ---: |
| 立案总数 | **12** |
| P0 | 0 |
| P1 | 0 |
| P2 | 3（R20-S3-01、-02、-03） |
| P3 | 9（R20-S3-04 ~ -12） |
| 新立案 | 7（R20-S3-03 ~ -09） |
| 复核确认 | 5（R20-S3-01 ← R19-S3-01、-02 ← R19-S3-02、-10 ← DEF-172、-11 ← DEF-174、-12 ← DEF-181） |
| 疑似回归 | 0 |
| 已排除候选（写有推翻依据） | 10（E1 ~ E10） |
| 观察项 | 7（O1 ~ O7） |
| 跨段共性 | 4（C-1 ~ C-4） |
| 逐行读取 | 约 5,000 行 / 38,791 行（12.9%） |
| 结构性扫描覆盖 | 100%（57 个 Views 文件 + App 核心 partial，5 张全量清单） |

**级别分布解读**：本段没有 P0/P1，这是结论而不是遗漏。启动链（`OnLaunched` 780 行 + `App.Startup.cs` + `StartupPipeline`）与关闭链（`ShutdownCoreAsync` 26 步 + `ShutdownSequence` 幂等）是本段唯一可能产生 P0/P1 的地方，两者逐行读完后判定为**结构健全**：致命路径有 `FailStartup` 三重防重入 + 90s 看门狗 + 20s 宽限 + 硬终止兜底，关闭路径有三层超时 + 幂等 + 条件化互斥体释放。P2 集中在「用户操作序列」层（对话框并发、恢复重入），P3 集中在「守卫与文案一致性」层。

---

## 6 复核命令

以下命令均为**只读**，可在仓库根 `E:\DeskBox` 直接执行。

```powershell
# 说明：Views 的清单必须递归（含 SettingsSections\、Dialogs\），否则会漏 6 处 ShowAsync 与 51 处 async void。
$views = (Get-ChildItem -Path .\src\DeskBox\Views -Filter *.cs -Recurse -File).FullName

# 1. 复核 R20-S3-01：全局异常钩子仍然只写日志
Select-String -Path .\src\DeskBox\App.xaml.cs -Pattern 'e\.Handled = true|IsStartupLifelineEstablished|UnobservedTaskException|UnhandledException \+=' |
  ForEach-Object { '{0}: {1}' -f $_.LineNumber, $_.Line.Trim() }

# 2. 复核 R20-S3-02：ShowInfoDialogAsync 调用点数量 与 协调器采纳率
(Select-String -Path .\src\DeskBox\Views\SettingsWindow*.cs -Pattern 'ShowInfoDialogAsync\(').Count          # 期望 34（33 调用 + 1 定义）
(Select-String -Path $views -Pattern '\.ShowAsync\(').Count                                                # 期望 35
Select-String -Path $views -Pattern 'ShowDialogWhenFreeAsync' | ForEach-Object { '{0}:{1}' -f $_.Filename, $_.LineNumber }   # 期望 定义1 + 使用3 = 4

# 3. 复核 R20-S3-03：恢复入口无互斥 / Confirm 无 identity
Select-String -Path .\src\DeskBox\Views\SettingsWindow.Maintenance.cs -Pattern 'RestoreDataBackupFromPathAsync|IsEnabled = false|_isRestoring'
Select-String -Path .\src\DeskBox\Services\DeskBoxDataBackupService.cs -Pattern 'DeletePendingRestoreCore\(\);|ConfirmPendingFullRestoreAsync|await _gate\.WaitAsync' |
  ForEach-Object { '{0}: {1}' -f $_.LineNumber, $_.Line.Trim() }

# 4. 复核 R20-S3-04：SettingsSections 内的裸 ShowAsync
Select-String -Path .\src\DeskBox\Views\SettingsSections\*.cs -Pattern 'new ContentDialog|\.ShowAsync\(|XamlRoot is null'

# 5. 复核 R20-S3-05：_isClosed 在 partial 间的分布
Select-String -Path .\src\DeskBox\Views\SettingsWindow*.cs -Pattern '_isClosed' | Group-Object Filename | ForEach-Object { '{0}: {1}' -f $_.Name, $_.Count }

# 6. 复核 R20-S3-06：原始异常文本进入本地化正文（行内匹配，跨行 Format 调用会漏 → 实测 10/13，以 §2 逐处清单为准）
Select-String -Path $views -Pattern 'Format\(\s*"Settings\.[A-Za-z.]*(Failed|FailedBody|WithError|ActionFailedBody)[A-Za-z.]*",\s*ex\.Message' -AllMatches |
  ForEach-Object { '{0}:{1}' -f $_.Filename, $_.LineNumber }
# 补齐跨行调用：直接列出 13 处位点，逐处肉眼确认第二参数是 ex.Message
Select-String -Path $views -Pattern 'ex\.Message' | Where-Object { $_.Filename -like 'SettingsWindow.*' } |
  ForEach-Object { '{0}:{1}: {2}' -f $_.Filename, $_.LineNumber, $_.Line.Trim() }
Select-String -Path .\src\DeskBox\Strings\en-US.json -Pattern 'ActionFailedBody|DataBackup.FailedBody|OpenStorageFailedBody|Diagnostics.FailedBody|PreUpdateBackupFailedBodyWithError|BackupNow.Failed"'

# 7. 复核 R20-S3-07：Glance 导航早退
Select-String -Path .\src\DeskBox\Views\SettingsWindow.Navigation.cs -Pattern 'ShowGlanceSection|_currentSettingsSection = sectionTag|sectionTag == _currentSettingsSection|RefreshFromStoreAsync'

# 8. 复核 R20-S3-08 / -09：启动尾部 fire-and-forget 与延迟 timer
Select-String -Path .\src\DeskBox\App.xaml.cs -Pattern '_ = Task\.Run|CreateTimer\(\)|deferredStart' | ForEach-Object { '{0}: {1}' -f $_.LineNumber, $_.Line.Trim() }

# 9. 复核 R20-S3-11：右键菜单同步 IO
Select-String -Path .\src\DeskBox\Views\SearchPopupWindow.xaml.cs -Pattern 'BuildResultContextMenu|File\.Exists\(item\.DetailPath\)|CanRunAsAdministrator'

# 10. 复核 R20-S3-12：startupPhase 赋值次数
Select-String -Path .\src\DeskBox\App.xaml.cs -Pattern 'startupPhase = ' | ForEach-Object { '{0}: {1}' -f $_.LineNumber, $_.Line.Trim() }   # 期望 2 行

# 11. 结构性基线（与 §1.2 表格对齐；必须递归）
(Select-String -Path $views -Pattern 'async void' | Where-Object { $_.Filename -notlike 'WidgetWindowBase*' }).Count   # 期望 123
(Select-String -Path $views -Pattern 'new ContentDialog').Count                                                        # 期望 31
(Select-String -Path $views -Pattern '_ = .*Async\(').Count                                                            # 期望 61
(Select-String -Path $views -Pattern 'ex\.Message').Count                                                              # 期望 93
```

---

## 7 自评

**做得好的部分**

- **启动链与关闭链是逐行读透的**，不是结论级引用。这两段合计约 1,400 行（`OnLaunched` 780 + 关闭 315 + `App.Startup.cs` 324），是本段唯一可能藏 P0/P1 的地方，读透之后能给出「结构健全」的判断而不是「未发现问题」的含糊结论。`DEF-135` 的回归检查、`FailStartup` 的三重防重入、`ShutdownSequence` 的幂等语义都是逐行确认的。
- **E1 是一次真正被推翻的假设**。开工时最可疑的就是「90s 看门狗会杀掉多 GB 恢复」，因为 `StartupPipeline` 的注释看起来在自我矛盾。追到 `DeskBoxDataBackupService.cs:3115/3594` 的心跳才确认保护在别处——这类「追到实现层再下结论」的动作，比再列一条 P3 有价值。
- **量化代替形容**。`_isClosed` 的 7/12 partial 分布、协调器 3/35 的采纳率、13 处 `ex.Message` 的全量清单，都可以被下一位审查者用 §6 的命令复现，而不是靠信任本报告。

**做得不够的部分**

- **逐行覆盖率只有 12.9%**，且空白集中在几个大文件：`SearchPopupWindow.xaml.cs`（3982 行，本段最大）、`ContentWidgetWindow.*`（3408 行）、`OnboardingWindow.*`（1203 行）、`GlanceWidgetSettingsSection`（1126 行）、`DesktopOrganizationSettingsSection`（1042 行）。这些文件我只做了结构性 grep，**不能**排除其中存在 P1/P2。§1.4 已逐项列出，请勿把本段的「无 P0/P1」理解为「Views 全段无 P0/P1」。
- **R19-S3-03 与 R19-S3-05 未复核**。两条都是行号已漂移的存量条目，本轮没有重新定位。这意味着台账里这两条的状态仍然是 R19 时的判断，未经 R20 校验。
- **两处结论的置信度不是满分**：R20-S3-05 的「实际会 NRE」依赖 `RefreshQuickCaptureRecordColorButtonText` 的实现（未读），R20-S3-09 的「关闭竞态」依赖抑制窗口与关闭重叠的概率（未测）。两处都已在条目里标注置信度，请按标注打折。
- **没有做任何运行时验证**，这是铁律要求，但也意味着 R20-S3-03 的「确认 A 应用 B」窗口宽度只能从代码推理，无法给出实测概率。若 R21 有实机验证额度，这是最该拿去验的一条。

**给 R21 的两条建议**

1. **把「禁止裸 `ShowAsync`」做成静态检查**（C-2）。35 处里 32 处违规，靠人工逐处改会在下一轮重新退化；一条 grep 级规则（`new ContentDialog` 后必须经 `ShowDialogWhenFreeAsync`/`QueueUpdateInstallResultDialog` 之一）能把这条契约钉住。
2. **给「异常文本进 UI」加一条 lint**（C-3）。三次违反、三个不同层，说明约定靠记忆守不住。规则很简单：`Format(` 的键名匹配 `*Failed*`/`*WithError*` 且第二参数是 `ex.Message` 即报。
