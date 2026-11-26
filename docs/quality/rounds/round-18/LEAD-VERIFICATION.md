# Round 18 主流程复核记录（Lead 亲自取证）

> 本文件只记录 **Lead 亲自读过代码/抓过线上数据** 的复核结论，用于总报告的定级依据。
> 未在此列出的条目沿用分段报告的定级（分段报告自带证据链，但未经 Lead 二次取证）。
> 全部为静态核对：未运行应用、未执行测试、未修改源码。

## 复核 1：R18-S1-001（ARM64「检查更新」恒定失败）— **维持 P1，已实证**

代码侧：

- `src/DeskBox/Services/AppUpdateService.cs:897-898`：ARM64 分支把 `Arm64Sha256` 直接赋给选中安装器的 `Sha256`，**没有空值回退**（x64 分支用的是 `manifest.Sha256`）。
- `src/DeskBox/Services/AppUpdateService.cs:249-261`：检查路径在 `string.IsNullOrWhiteSpace(selected.Sha256)` 时返回 `AppUpdateCheckStatus.InvalidManifest`。
- `public static bool IsManifestUsable(AppUpdateManifest? manifest)` **不校验** `Sha256`/`Size`，只校验 `SchemaVersion == 1`、`Version` 非空、`DownloadUrl` 绝对且受信、`Arm64DownloadUrl` 为空或受信。因此失败点确实是上面的显式空串判断，而非 manifest 可用性门。
- 全仓 grep `Arm64Sha256`：**没有任何回填/推导点**，只有读取。

线上数据侧（2026-10-27 05:2x 抓取 `https://deskbox.fun/update/stable.json`，version 1.5.9）：

- 有 `arm64DownloadUrl`（`https://deskbox.fun/download/DeskBox-1.5.9-arm64-setup.exe`）；
- **没有 `arm64Sha256`**（也没有 `arm64Size`）。

结论：ARM64 发行版上「检查更新」必然走到 `InvalidManifest`，功能整体不可用；x64 不受影响。**P1 成立**（影响面 = 一个已发布的受支持平台；性质 = 功能完全失效，非数据破坏）。修法方向：①发布侧补 `arm64Sha256`（运维，非代码）；②代码侧在 `Arm64Sha256` 缺失时回退到 `Sha256` 并记一条显式日志（防御，避免清单漏字段把整个更新链路打死）。二者都要做。

## 复核 2：R18-S2-01（保留热键钩子启动超时分支）— **由 P1 降为 P2**

- `src/DeskBox/Services/ReservedHotkeyHookService.cs:281`：`await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(StartupTimeoutMilliseconds))` 返回 `Task<bool>`；`WaitAsync(TimeSpan)` 超时时**抛 `TimeoutException`**，不会返回 `false`。故 `if (!await …)` 的 false 分支确实是死代码，且超时路径跳过了紧随其后的 `Stop()`（`:285`）。
- 但两个调用方都包了兜底：`src/DeskBox/Services/GlobalHotkeyService.cs:210-234`（`catch (Exception ex)` → `hookStarted = false; hookError = Marshal.GetHRForException(ex);` + 日志）、`src/DeskBox/Services/SearchHotkeyService.cs:183` 同构。
- 因此异常不会逃逸、进程不崩；`_lifecycleGeneration` 在下一次 `TryStartAsync` 开头的 `Stop()`（`:246`）里自增，迟到线程会被作废。可观察后果收缩为「该次注册显示为不可用 + 钩子可能短暂残留」。

结论：**P2**（功能降级 + 静默），不是 P1。报告里「全局钩子留在装了但不路由状态」的表述成立但持续时间受下一次重试约束，需在修复说明里写清，避免夸大。

## 复核 3：R18-S6-01 / R18-S5-01 / R18-S5-02（`ContentDialog.ShowAsync` 在 `async void` 中逃逸）— **统一降为 P2**

- `src/DeskBox/App.xaml.cs:6986-6991`：`OnUnhandledException` 无条件 `e.Handled = true`（先置位再判断 `IsStartupLifelineEstablished`，只有启动早期才会 `FailStartup`）。
- 因此 UI 线程上从 `async void` 逃逸的 `InvalidOperationException` **不会终止进程**，只会写一行 `Unhandled exception:` 日志；用户看到的是「点了没反应」。

结论：这三条的真实性质是 **静默失败**（P2），不是「进程崩溃」（P1）。S5/S6 报告中「可致进程崩溃」的措辞需在总报告里更正。

## 复核 4：R18-S1-003（`HasUserDocuments` 漏判）— **维持 P2，但收紧触发面**

- `src/DeskBox/Services/DeskBoxDataBackupService.cs:2500-2551` `TryRecoverStrandedRollback()`：仅在 `restore-rollback/` 存在、且 `HasUserDocuments(DataDirectory)` 为 false 时，把 live 目录 **park** 成 `<data>-pre-recovery-<ts>`（不是删除）。
- `:2561-2595` `PruneStalePreRecoveryParkedDirectories()`：只删 **>7 天且 `HasUserDocuments` 仍为 false** 的 parked 目录。
- `:2602-2626` `HasUserDocuments`：只认 `settings.json`、`widget-layout.json`、`widgets/**` 任意文件、`quick-capture/attachments/**` 任意文件；**不认 `quick-capture.json`（便签正文本体）与 `desktop-organization-history.json`**。
- 调用点只有一处：`:1282`（`ApplyPendingRestoreAsync` 开头）。

结论：触发链 = 一次恢复被打断 → live 目录恰好只剩便签正文/收纳历史（settings.json 与 widget-layout.json 都不在）→ 7 天后清理。链条长、条件窄，**P2 成立但不升 P1**；修复只需把这两个文件加进 `HasUserDocuments`，属低风险一行改动。

## 复核 5：R18-S2-07（`SanitizeWidgetId` 放行 `..`）— **降为 P3**

- `src/DeskBox/Services/TodoWidgetStore.cs:512-519`：只把 `Path.GetInvalidFileNameChars()` 换成 `_`；Windows 下该集合不含 `.`，故 `".."` 原样保留，`Path.Combine(widgetsRoot, "..")` 会退到 `data/`。
- 但该集合**含 `\` 与 `/`**，widgetId 里的分隔符会被替换，无法构造多级回溯；且 `widgets/../todo.json` 落在数据根，全仓无同名消费者。

结论：**P3**（防御性加固，非可利用路径穿越）。

## 复核 6：R18-S8-01（`async void` 生命周期钩子里的最后一次写盘）— **同意分段自降为 P3**

- 分段报告作者已反向求证：写盘走 `QuickCaptureWidgetViewModel.Operations.cs:443-456` 的纯转发、无 `_isDisposed` 守卫 → 正常关窗仍会落盘；残留问题只是「进程退出无屏障」。
- 结论：**P3**，且对外表述禁止使用「关窗丢数据」。

## 未复核、按分段报告采信的条目

其余 P2/P3 条目（S1-002/004/005/006/007、S2-02…S2-12、S3-01…S3-15、S4-01…S4-09、S5-03…S5-10、S6-02…S6-12、S7-01…S7-04、S8-02…S8-06）未逐条二次取证，沿用分段定级，并在总报告「复核状态」列标注 `分段`。
