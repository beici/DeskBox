# R20 整改方案独立复核报告

- 复核对象：`docs/quality/rectify/R20-remediation-plan.md`（v1，143 行，mtime 2026-10-27T08:31:13）
- 复核方式：只读静态复核。逐条打开源码核对 file:line，不采信方案行号；未 build / 未 test / 未运行应用。
- 基线台账：`docs/quality/defect-ledger.md` round-20 段（起 `:1009`，153 条唯一 ID，P2=45 / P3=108）
- 复核者：独立复核员（非方案作者、非 LEAD）

---

## 0 结论摘要

**总体判定：方案 v1 不可直接执行，需修订后重审。** 方案的分批逻辑（B1–B6 按跨段共性组织）和"记录不修"的取舍方向是对的，但**具体修法有 10 条会让实施者写出错误代码或无效代码**，其中 3 条会造成数据丢失/编译失败/契约断裂。

| 判定 | 数量 | 编号 |
| --- | --- | --- |
| **阻断**（照做会出错） | **10** | S1-02、S4-01、S10-01、S10-02、S7-05、S7-06、S6-06、S8-01、S5-02、S9-02 |
| 建议（可改进，不改也能做但会留债） | 12 | S1-01、S1-03、S1-04、S3-03、S2-02、S5-01、S9-03、S6-02、S10-02（服务侧）、§0 计数、§4 门禁、§1 数量表述 |
| 无需修改（已修/已正确/决定合理） | 3 | S9-01（工作区已实现）、S2-01（沿用 LEAD §6 证据）、§1 五项不修决定 |

**最严重 3 条**

1. **S1-02（方案 `:46`）**：把 `ApplyAttemptCount` 自增移到 rethrow 之前 → 用户**取消**也被记一次失败尝试，3 次取消即触发 `DeskBoxDataBackupService.cs:1550-1551` 删除 marker + staging，而 live 域内文件已在 `:1489` 被删 → **不可逆数据丢失**。当前代码刻意让取消不记账（`:1535-1538`）正是为了避免这条路径。
2. **S10-01（方案 `:44`）**："更新器检测哨兵"的检测点**不存在**——更新器只在安装时和 `--restart-only` 被拉起，不在应用启动链上（`src/DeskBox.Updater/Program.cs:61-71`、`AppUpdateService.cs:531`）；且漏了 ARM64 同构脚本 `installer/DeskBox.arm64.iss:241/245/246`，照做会让 ARM64 包完全不写哨兵。
3. **S4-01（方案 `:59`）**：`if (!await SaveAsync()) return false;` 在 **8 个位点直接编译失败**（6 个 `Task<int>` + 2 个 `Task<TodoItemViewModel?>`），且方案给的备选 `SaveCheckedAsync` 在 Todo VM 里**根本不存在**。

**另有两项结构性缺口**（不单列阻断，但影响"整改完成"的判定）

- 方案 §0 表合计 37 条 ≠ 台账 45 条 P2，其中 `R20-S4-06` 实为 P3、`R20-S6-16` 为"P2（待确认）"，**实际覆盖 P2 仅 36 条，9 条 P2 无任何归属**（`R20-S3-01`、`R20-S3-02`、`R20-S6-01`、`R20-S7-01/02/03/04/07/08`），详见 §6。
- §4 门禁**不含 AOT 冒烟脚本**，而 S6-06 的改动恰好会被 `TodoWidgetContent.AotPersistenceSmoke.cs:147/224` 的 `CurrentCount == 1` 断言抓到 → 门禁绿而缺陷已引入，详见 §5。

**工作区状态提醒**：`S9-01` 的两处声明**已在工作区改好但未提交**（`git show HEAD:src/DeskBox/Platform/ShellUnelevatedLaunch.cs` 仍是 `ref int`），方案 `:107` 把它写成"待修"。同批未提交改动还涉及 docs/scripts/native。实施前必须先确认基线，否则会出现"改了一个已经改过的文件"。

---

## 1 逐批复核（B1–B6）

判定标签：**阻断** = 照做会出错；**建议** = 可改进；**无需修改** = 已正确/已实现；**未复核** = 本轮未打开源码（见 §7）。

### B1（7 条）

#### R20-S10-02 · 更新器 fail-open → **阻断**（插入点与收尾调用缺失）

方案 `:43` 原文：

> 缺 `--installer-sha256` 时**拒绝执行**（fail-closed），并把原因写进更新器日志；`AppUpdateService.cs:551-555` 在 `_lastDownloadedSha256` 为空时**不启动**更新器（改为提示重新下载）

**证据（行号与方案一致）**：`src/DeskBox.Updater/Program.cs:91-97`

```csharp
if (!string.IsNullOrWhiteSpace(options.InstallerSha256) && !VerifyInstallerSha256(...))
{ Log(...); RestartAfterIncompleteUpdate(options, "failed"); return InstallerHashMismatchExitCode; }
```

缺陷成立：`IsNullOrWhiteSpace` 为真时整段跳过 → 无摘要也照样安装。但方案的修法**缺三个必要约束**：

1. **插入点必须在 `--restart-only` 早退之后**。`Program.cs:61-71` 是 `--restart-only` 分支（`WaitForParentExit` + `RestartApp`，返回 0/2/3），它根本不碰 installer；而 `src/DeskBox/Services/AppRelaunchService.cs:45-50` 正是用 `--restart-only` 做语言切换/重启。若把 fail-closed 校验加在 `Main` 顶部，**应用重启会直接失败**。方案没写插入点，实施者最自然的落点（`Main` 开头解析参数后）恰好是错的。
2. **必须复用 `RestartAfterIncompleteUpdate`**。现有全部失败分支都先调它（`:83/:95/:108/:113/:123/:133`），否则应用不重启、也不会带 `--update-install-result` 回传结局。方案只写"把原因写进更新器日志"，漏了这一步 → 用户看到更新器窗口消失、应用不回来。
3. **返回码要能落进白名单**。`GetIncompleteUpdateOutcome`（`Program.cs:508-518`）把 `2 or 5` 映射为 `cancelled`、`20` 映射为 `path-mismatch`、其余 `failed`；应用侧白名单在 `src/DeskBox/App.xaml.cs:1027-1046`（`TryGetUpdateInstallOutcome`）+ `:1830-1837`（`RunOptionalStartupStep("update-install-result", ...)` → `QueueUpdateInstallResultDialog`）。新增 fail-closed 分支若返回一个新码（如 21），必须同步这两个白名单，否则结局被静默丢弃。

**服务侧 `:551-555` 的改动是死守卫（无害但无效）**：

- `_lastDownloadedInstallerPath` / `_lastDownloadedSha256` 只在 `AppUpdateService.cs:337` / `:351-353` **同时**赋值，在 `ClearLastDownloadedInstaller()`（`:93-98`）**同时**清空；`DownloadUpdateCoreAsync` 在 `:377-380` 已拒绝空 `Sha256`（`HashMissing`）。→ "路径非空但 sha 为空"这个状态不可达。
- 用户问的"手动选择已下载安装包"路径**不存在**：`StartInstallerHelperAsync` 的生产调用点唯一 = `src/DeskBox/ViewModels/SettingsViewModel.AboutAndUpdates.cs:436`，入参是 `_appUpdateService.LastDownloadedInstallerPath`（`:430`），且 `:431` 已在空路径时返回 `Failed`；该字段是进程内字段（`:78`），重启即 null。手动兜底 `_showManualUpdateFallback` 只打开下载页（`SettingsViewModel.AboutAndUpdates.cs:175/200/222`），不经更新器。→ **不会误伤任何真实路径**。

**正确修法**：把校验放在 `Program.cs:71` 之后、`:91` 之前，写成

```csharp
if (string.IsNullOrWhiteSpace(options.InstallerSha256))
{
    Log("installer hash missing; refusing to run an unverified installer");
    RestartAfterIncompleteUpdate(options, "failed");
    return InstallerHashMissingExitCode; // 新码，需登记进 :508-518 与 App.xaml.cs:1027-1046
}
```

服务侧 `:551-555` 可保留（纵深防御），但要在方案里注明"当前不可达，仅为防御"。

#### R20-S10-01 · 安装器哨兵 → **阻断**（检测点不存在 + 漏 ARM64 + 未指定目录）

方案 `:44` 原文：

> 安装器写 `InstallInProgress` 哨兵（payload 覆盖前创建、清单落盘后删除）；更新器检测到哨兵即视为"上次安装被中断"，下次启动优先补装而非直接启动应用

**成立的部分**：钩子点确实存在。`installer/DeskBox.iss` 的 `[Files]` 顺序为 `:255`（新清单先落 `{tmp}`，`deleteafterinstall`）→ `:256`（主 payload `*`→`{app}`）→ `:257`（`deskbox_native.dll`）→ `:258`（`DeskBox.Updater.*`）→ `:259`（`DeskBox.InstallManifest.txt`→`{app}`，带 `BeforeInstall: CleanupDeskBoxInstall`，即旧文件清理发生在新 payload 之后、清单之前）。"payload 覆盖前写、清单落盘后删"这个窗口在 `CurStepChanged(ssInstall)` / `ssPostInstall` 上可以实现。

**三处错误**：

1. **漏 ARM64 脚本**。`installer/DeskBox.arm64.iss:241`（payload）→ `:245`（updater）→ `:246`（清单 + `BeforeInstall: CleanupDeskBoxInstall`），`#else` 分支在 `:248/:252`。方案只写 `DeskBox.iss:256/259`，照做则 ARM64 包不写哨兵 → ARM64 的"安装中断"完全检测不到。
2. **"更新器检测哨兵"是错的检测点**。更新器只在两种时机被拉起：`AppUpdateService.cs:531`（`StartInstallerHelperAsync`，安装时）与 `AppRelaunchService.cs:45-50`（`--restart-only`）。**它不在应用启动链上**——正常启动根本不跑更新器。S10 报告原文的建议是"app 启动时若发现哨兵，直接进入修复安装引导"（`docs/quality/rounds/round-20/S10-构建发布脚本与本地化专项审查报告.md:105`），方案把它改写成"更新器检测…下次启动优先补装"，而**应用侧没有持久化的 installer 路径**（`AppUpdateService.cs:78` 内存字段），无法"补装"——这个修法不可实现。
3. **未指定哨兵目录**。`InstallInProgress` 在全仓不存在（grep 无命中，无命名冲突）。可行位置只有 `{app}`：提权安装器可写、非提权应用可读。放 `%LOCALAPPDATA%\DeskBox` 会在"跨账户提权（over-the-shoulder）"下落到管理员配置文件里，非提权应用读不到；而 `{app}` 下的残留哨兵非提权应用**删不掉**（Program Files 需提权）→ 一旦写失败没删干净，每次启动都进"修复安装"。

**正确修法**：

- 两个 iss 同改：`CurStepChanged(ssInstall)` 写 `{app}\install-in-progress.json`（含 `{app}` 版本号 + 时间戳），`CurStepChanged(ssPostInstall)` 删除。
- 检测点放在**应用启动链**，紧邻现有更新结局消费处（`App.xaml.cs:1830-1837` 的 `RunOptionalStartupStep`），而不是更新器。
- 哨兵内容要能表达"上次安装目标版本"，否则"修复安装"没有可执行的下一步；若做不到，就只做"检测到即提示用户重新运行安装包"，不要承诺"补装"。
- 删除失败要有兜底：启动时读取哨兵 → 若当前 `{app}` 版本 ≥ 哨兵版本，视为安装已完成并**尝试删除**（失败只记日志，不阻塞），避免永久卡在修复引导。

#### R20-S1-01 · 总超时裸 OCE → **建议**（修法位置错误，分类逻辑正确）

方案 `:45` 原文：

> 总超时改抛 `UpdateTimedOutException`（自定义），或在 `:320-333` 的 `try/finally` 补 `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)` → 记日志 + 返回 `Failed`；同时清理 `.tmp` 残留

**缺陷成立**：`AppUpdateService.cs:409-411` 用 `overallCts.CancelAfter(OverallDownloadTimeout)` + `linkedToken`；catch 链只覆盖 `:464-468`（用户取消，filter `cancellationToken.IsCancellationRequested`）、`:469-478`（`TimeoutException`，来自 `.WaitAsync(ReadChunkTimeout)`，见 `:439-442`）、`:479-483`（`HttpRequestException or TaskCanceledException`）、`:484-488`（`IOException or UnauthorizedAccessException`）。**裸 `OperationCanceledException` 从 `remoteStream.ReadAsync` / `WriteAsync` 逃出无 catch**。

**但方案的两个选项都有问题**：

- 选项 B（在 `:320-333` 补 catch）：位置在 `DownloadUpdateAsync`（`:305-358`），而 `tempPath` 是 `DownloadUpdateCoreAsync` 的**局部变量**（`:399`）→ 外层拿不到，**"同时清理 .tmp 残留"做不到**。分类逻辑本身是对的（filter 能区分总超时与用户取消）。
- 选项 A（自定义 `UpdateTimedOutException`）：**没有可抛点**。`overallCts` 的回调跑在别的线程，不能向调用栈抛异常；要抛只能改造成 `Task.WaitAsync(OverallDownloadTimeout)` 包一层，或每个 await 后显式检查——方案没写。

**正确修法**：在 `DownloadUpdateCoreAsync` 的 catch 链（`:464` 之前）加

```csharp
catch (OperationCanceledException) when (overallCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
{ Log(...); return Failed(UpdateFailure.Network, "download timed out"); }
```

并在该方法自己的 `finally` 里清理 `tempPath`（`File.Delete` 包 try/catch）。不需要自定义异常类型。

#### R20-S1-02 · scoped 恢复先删后拷 → **阻断**（自增位置会造成不可逆丢失；前半句描述的是现状）

方案 `:46` 原文：

> 拷贝阶段先写 `staging/`，全部成功后再逐文件替换；取消/失败时保留 marker 与 staging（已如此），并把 `ApplyAttemptCount` 自增**移到 rethrow 之前**

**问题一：前半句是现状，照做不消除窗口。** `DeskBoxDataBackupService.cs:1493-1504` 本来就是"从 staging `File.Copy(..., overwrite: true)` 到 live"（`:1503`），staging 早在 `:1472-1478` 就准备好了。真正的窗口在**它之前**：`:1480-1491` 先枚举 live 并 `File.Delete(liveFile)`（`:1489`）——**先把 live 删光，再从 staging 拷**。方案没有改这一段，所以"先写 staging 再替换"这句话落空。

**问题二：把 `ApplyAttemptCount` 移到 rethrow 之前 = 危险。** 当前结构：

- `:1535-1538` `catch (OperationCanceledException) { throw; }` —— **取消不记账**（`:1530-1533` 成功才删 marker+staging）
- `:1539-1557` 非取消异常 → `int attempts = marker.ApplyAttemptCount + 1;`（`:1545`）→ `attempts >= 3` 时删 marker + `TryDeleteDirectory(stagingRoot)`（`:1550-1551`）并返回失败
- `:1562-1574` 用 `CancellationToken.None` 原子回写（注释 `:1564-1565` 明说"即使 apply token 已取消也必须持久化计数"）

若把自增移到 rethrow 之前：用户连点 3 次取消 → `attempts` 到 3 → `:1550-1551` **删掉 marker 和 staging**，而 live 域内文件已在 `:1489` 被删 → **用户既没有 live 数据，也没有 staging 可恢复**。当前"取消不记账"的设计恰恰是唯一的安全阀。

**正确修法**（两段都要改）：

1. 逐文件原子替换：`File.Copy(staged, dest + ".restoring-tmp")` → `File.Move(dest + ".restoring-tmp", dest, overwrite: true)`；**"删除 live 中不在快照内的文件"延后到全部拷贝成功之后**（当前是提前删，这是窗口的根因）。
2. `ApplyAttemptCount` 只在**非取消异常**时自增（保持现状），取消仍然 rethrow 不记账；同时给取消路径加"已替换文件数"的进度记录，让下一次 apply 能续做。

#### R20-S1-03 · rollback 孤儿 → **建议**（方向正确，缺清理/曝光出口）

方案 `:47` 原文：

> 恢复判定从"live 无用户文档"改为"`restore-rollback/*/data` 存在且 marker 不存在"；恢复失败时把 rollback 路径登记进诊断包与 UI 提示

**缺陷成立且方案方向正确**：`ApplyPendingRestoreAsync` 在 `:1282` 先跑 `TryRecoverStrandedRollback()`、`:1283` 再跑 `PruneStalePreRecoveryParkedDirectories()`，`:`1285` 才检查 marker。`TryRecoverStrandedRollback`（`:2500-2551`）在 `HasUserDocuments(DataDirectory)` 为真时直接 return（`:2508-2511`），而失败路径 `:1372-1376` **先 `DeletePendingRestoreCore()` 再留 rollback** → 下次启动时 live 里已有用户文档 → 永久孤儿。方案的判定（`restore-rollback/*/data` 存在 + marker 不存在）能覆盖这条路径。

**两个补充**：

- `PruneStalePreRecoveryParkedDirectories`（`:2561+`）只清 `<data>-pre-recovery-*`，**不清 `restore-rollback`** → 方案必须同时给出清理/保留策略（建议：保留最近 1 份 + 登记诊断包），否则 rollback 目录会无限增长。
- `TryRecoverStrandedRollback` 的 `catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)`（`:2546-2550`）只记日志就返回 → 搬迁失败后 live 仍然有文档，下一轮又跳过。判定改成"rollback 存在且 marker 不存在"后，这条 catch 必须**返回明确的失败状态**，否则"检测到但恢复不了"会被静默吞掉。

#### R20-S1-04 · WebDAV 路径逃逸 → **建议**（上游已校验，方案是死守卫 + 工具用错）

方案 `:48` 原文：

> 对 `RemotePath` 与解析结果做 `Path.GetFullPath` 归一 + 前缀校验，拒绝含 `..` 段的输入

**缺陷形式成立**：`src/DeskBox/Services/WebDavBackupTransport.cs:169-183` `ResolveUri` 用 `remotePath.Split('/', RemoveEmptyEntries).Select(Uri.EscapeDataString)` 后 `new Uri(baseUri, escaped)`；`Uri.EscapeDataString("..") == ".."` → `..` 段原样参与相对解析。调用点 `:89/:109/:123/:133/:143`。

**但两个前提都不成立**：

1. **上游已拒绝 `..`**。`src/DeskBox/Services/CloudBackupSettingsPolicy.cs:131-145` 的 `NormalizeRemotePath` 在 `:141-144` 明确 `trimmed.Split('/').Any(segment => segment is ".." or ".") ? "DeskBox/backups" : trimmed`，注释 `:139-140` 写着 "a ".." segment would escape the configured folder"；且 `new CloudBackupOptions(` 全仓**唯一构造点** = 同文件 `:94` → 设置驱动的 `RemotePath` 不可能含 `..`。S1 报告引用的"只修剪首尾斜杠"证据已过期。
2. **另一路输入也过不了**。服务器 PROPFIND href 经 `WebDavBackupTransport.cs:290` `decodedPath.TrimEnd('/').Split('/').Last()` 后 `Name` 永远单段；retention 删除前有 `CloudBackupService.cs:796` `if (!IsOwnedSnapshotName(entry.Name)) continue;`，而 `IsOwnedSnapshotName`（`:682-688`）要求 `DeskBox-CloudBackup-` 前缀 + `.zip` + `-<device8>` 后缀 → 单段 `..` 通不过。另有 `IsSafeSnapshotBasename`（`:694-699`，拒 `/` `\` `..`）但只用于下载（`:534`）。
3. **`Path.GetFullPath` 是错误工具**：它是文件系统 API，会把 `DeskBox/backups` 按进程 CWD 解析、改写分隔符，与 URL 语义无关。

**正确修法**（仍值得做，属纵深防御）：在 `ResolveUri` 内

```csharp
var segments = remotePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
if (segments.Any(s => s is "." or "..")) throw new InvalidOperationException(...);
var resolved = new Uri(baseUri, string.Join('/', segments.Select(Uri.EscapeDataString)) + "/");
if (!resolved.AbsolutePath.StartsWith(baseUri.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal))
    throw new InvalidOperationException(...);
```

并把 `IsSafeSnapshotBasename` 也用到 `DeleteAsync` 分支（`:824`）。

#### R20-S3-03 · 恢复流程互斥 → **建议**（①②可行但缺字段/调用点；③是另一条缺陷）

方案 `:49` 原文三条。逐条：

**① 进入恢复流程即禁用全部恢复入口（含快照行）并置 `_isRestoring`** —— **成立**。`SettingsWindow.Maintenance.cs:228-229` 只置 `RestoreDataBackupButton.IsEnabled = false; ExportDataBackupButton.IsEnabled = false;`，`finally :308-315` 只恢复这两个；快照行（`CreateBackupSnapshotButton_Click:318`、`RestoreSnapshot*`）**完全未禁用**。LEAD §4 的结论一致。

**② `ConfirmPendingFullRestoreAsync` 增加 `expectedMarkerId` 参数** —— **可行但缺三样东西**：

- `PendingRestoreMarker` 定义在 `DeskBoxDataBackupService.cs:3707`，字段为 `StagingRoot`/`ArchivePath`/`PreparedAtUtc`/`BackupCreatedAtUtc`/`AppVersion`/`Domains`/`AllowMissingSettings`/`SafetyBackupPath`/`ReplaceItemData`/`ApplyAttemptCount` —— **没有任何 Id 字段**。方案必须先给 marker 加 `MarkerId`，并定义"旧 marker 无 Id 时"的兼容语义（建议：无 Id 时允许确认，只在有 Id 时校验）。
- **调用点 5 处必须同改**：生产 1 处 `SettingsWindow.Maintenance.cs:273`（无参）；测试 4 处 `tests/DeskBox.Tests/DeskBoxDataBackupServiceTests.cs:640`、`:1094`、`:1118`、`:1247`。做成必填参数 → 5 处全要改；做成 `= null` 可选 → 编译通过但校验被静默跳过（等于没修）。
- **视图层拿不到 marker id**：`DeskBoxRestorePreparation`（`:3812`）不含 marker 标识，`SettingsWindow.Maintenance.cs:273` 手里只有 preparation。方案需要把它透出到 preparation，或加一个 `GetPendingRestoreMarkerId()` 查询。

**③ `DeletePendingRestoreCore()` 只在"新 marker 即将写入"前调用** —— 这**不是 S3-03 的修法**，而是 S1-06 的。`DeletePendingRestoreCore()` 的定义在 `:2650`，调用点 6 处：`:545`（`PrepareRestoreAsync` 内，在 `ExtractAndValidateRestoreArchiveAsync:549` **之前**）、`:641`（`PrepareScopedRestoreAsync` 内，在 `:645` 解包之前）、`:1260`（`CancelPendingRestoreAsync:1255-1266`）、`:1302`、`:1314`（apply 时丢弃未确认 marker）。"早于解包删除"确实会破坏"上一份待确认恢复"，但这属于 S1-06，**而 S1-06 没有出现在 B1 的 7 条清单里** → 覆盖缺口（见 §6）。

### B2（7 条）

#### R20-S2-02 · 删除链顺序 → **建议**（可行，但必须 try/catch 包裹）

方案 `:57` 原文：

> 把 `RemoveMappedWidgetShortcut` / `DeleteWidgetAssets` / `ApplyWidgetRemovalActionAsync` 全部移到 `SaveCheckedAsync()` 成功之后（`RemoveWidgetImmediate`/`RemoveSurface` 保留在前，它们只动内存）

**现状（方案给的行号 `:2194-2234` 只覆盖中间一段）**：`WidgetManager.cs`

- `:2190-2193` 计算 `folderCleanupApplicable`
- `:2194-2197` `await ApplyWidgetRemovalActionAsync(...)` ← **落盘前**
- `:2198` `RemoveWidgetFromGroupAsync`；`:2200` `_deletedWidgetIds.Add`
- `:2202-2227` 注销会话 + 关闭内容窗口（有 try/catch）
- `:2229-2235` `RemoveMappedWidgetShortcut(config)` + `WidgetTitleIconAssetStore.Current.DeleteWidgetAssets(config.Id)` ← **落盘前**
- `:2237` `persistFailed = false` → `:2240-2242` 内存移除 → `:2245-2276` feature 状态
- `:2278-2289` **落盘点** `if (!await _settingsService.SaveCheckedAsync()) { ...; persistFailed = true; return; }`（`:2283`）
- `:2291-2298` 落盘成功后才删 Glance/Todo store 数据（这是 R19-S2-01 已建立的范式）
- `:2302-2313` `finally { if (!persistFailed) _deletedWidgetIds.Remove(widgetId); }`

**判定：可行，但方案缺一条硬约束。** `RemoveMappedWidgetShortcut`（`WidgetManager.Storage.cs:397`）和 `DeleteWidgetAssets`（`WidgetTitleIconAssetStore.cs:263`）都是 `void`，`ApplyWidgetRemovalActionAsync` 也可能抛（文件系统/回收站）。移到落盘之后若不包 try/catch：

- 落盘已成功 → 三者之一抛异常 → `finally:2309` 因 `persistFailed == false` **释放墓碑**、异常继续外抛
- 调用方看到"删除失败"，实际配置已删 → **半途而废**（用户重试会找不到 widget），并留下孤儿快捷方式/资产（这部分可接受）

所以正确写法是"移到 `:2289` 之后 + 每个调用点独立 try/catch + 失败只记日志（不设 `persistFailed`）"。方案要补这句，否则实施者很可能直接搬三行过去。

#### R20-S4-01 · Todo 命令保存失败 → **阻断**（8 处编译错误 + 备选 API 不存在）

方案 `:59` 原文：

> Todo 12+ 命令｜统一改为 `if (!await SaveAsync()) return false;`（或复用 `SaveCheckedAsync`），由调用方决定是否提示

**证据**：

- `SaveAsync` 定义 `TodoWidgetViewModel.FilteringAndAppearance.cs:84 private async Task<bool> SaveAsync()`；失败路径 `:113` 记日志 + `:114 SaveFailed?.Invoke` + `:115 return false`；`:81-83` 注释明说除 `UpdateNotesAsync` 外都是 fire-and-forget。
- **Todo VM 内不存在 `SaveCheckedAsync`**（递归 grep 无命中）→ 方案括号里的备选是**编译错误**。
- `ItemOperations.cs` 共 15 个 `await SaveAsync();`：`:83/:109/:166/:187/:209/:286/:319/:367/:424/:462/:509/:541/:582/:606/:627`。
- 承载这些调用点的方法签名（决定 `return false` 能否编译）：
  - `Task<bool>`（9 个，可直接改）：`UpdateItemTextAsync:87`、`SetCompletedAsync:113`、`SetImportantAsync(string,bool):170`、`SetColorMarkerAsync(string,string?):268`、`SetDueDateAsync(string,DateTimeOffset?):325`、`SetRecurrenceAsync(string,string?):430`、`SetReminderOffsetAsync(string,int?):515`、`SnoozeReminderAsync:588`、`SnoozeReminderUntilAsync:610`
  - `Task<int>`（6 个，**`return false` 编译失败**）：`SetImportantAsync(IEnumerable<string>,bool):191`、`ApplyTabDropAsync:228`、`SetColorMarkerAsync(IEnumerable<string>,string?):290`、`SetDueDateAsync(IEnumerable<string>,DateTimeOffset?):371`、`SetRecurrenceAsync(IEnumerable<string>,string?):466`、`SetReminderOffsetAsync(IEnumerable<string>,int?):545`
  - `Task<TodoItemViewModel?>`（2 个，**`return false` 编译失败**）：`AddInputAsync:37`、`AddItemAsync:50`
  - `Task`（`InitializeAsync:11`，**`return false` 编译失败**）

**结论：15 个位点里 9 个能按方案改，6+2+1 = 9 个不能**（方案说"12+ 命令统一改"是错的）。批量命令的语义应该是"部分失败 → 返回失败计数"（`Task<int>` 已天然支持），`AddItemAsync` 应该返回 `null`。

**正确修法**：

- `Task<bool>` 的 9 个：`if (!await SaveAsync()) return false;` ✓
- `Task<int>` 的 6 个：`if (!await SaveAsync()) return 0;`（或返回已成功的条数，语义更准）
- `AddItemAsync`/`AddInputAsync`：`if (!await SaveAsync()) return null;`
- `InitializeAsync`：`await SaveAsync();` 不变，但要显式丢弃结果（`_ = `）
- **调用方**：生产侧唯一外部调用是 `src/DeskBox/Views/ContentWidgetWindow.xaml.cs:617 await todo.ViewModel.SetCompletedAsync(item.Id, true);`（未检查 bool）→ 至少这一处要处理。其余调用方都在 VM 内的 command，方案需要明确"command 层如何把 false 变成可见提示"（现成的 `SaveFailed` 事件 `FilteringAndAppearance.cs:114` 已经存在，可以复用，不必新增 UI 通道）。

#### R20-S7-05 · Todo/天气 store 丢弃加载来源 → **阻断**（按 Source 决定"空 vs 保留"会让 store 变只读）

方案 `:61` 原文：

> 改用 `LoadWithResultAsync` 并按 `Source` 决定"空 vs 保留原件"；`LoadAsync` 重载标 `[Obsolete]`

**现状**：`ResilientJsonStore.cs:6-12` 的 `ResilientJsonLoadSource` = `Primary, Backup, DefaultMissing, DefaultAfterFailure`；`:14-16` `LoadSourceResult<T>(T Value, Source)`；`:51-63` `LoadAsync<T>` 转调后 `:62 return result.Value;`（丢弃 Source）。`TodoWidgetStore.cs:139` → `:144/:180 LoadUnsafeAsync()` → `:197 ResilientJsonStore.LoadAsync(` 是误用。正例 `QuickCaptureStore.cs:142/149/156`（`LastLoadSource`）。

**方案的危险点**：`PreserveUnreadablePrimary`（`:228-248`）与"空 vs 保留原件"**不重复也不冲突**——它是保存侧把不可读 primary 挪成 `{store}.unreadable-{ts}`（`:47` `MaxUnreadableAsides = 3`），在 `SaveCoreAsync:366` 落盘前调用，防止把不可读字节轮转进 `.bak`。真正的冲突在**加载侧的 Source 语义**：

- `:84-92` 瞬态读失败 → `primaryUnreadable = true` + 登记（**不隔离**）
- `:168-176` 若 `primaryUnreadable` → 返回 `Backup` **且不覆盖 primary**
- `:178-190` `.bak` 恢复成功 → `RestorePrimaryAsync` → `:192-194` 返回 `Backup`

如果按方案字面"`Source != Primary` 就保留原件/不落盘"，那么：

- `Backup` 且数据已恢复（`:192-194`）→ store 变只读，**用户新编辑永不落盘**
- `primaryUnreadable`（字节已被 `PreserveUnreadablePrimary` 保护）→ 同样变只读

**正确修法**：逐源定义，而不是"非 Primary 即保留"：

| Source | 写入策略 |
| --- | --- |
| `Primary` | 正常读写 |
| `Backup` | 正常读写（数据已恢复；`RestorePrimaryAsync` 已把 primary 重写） |
| `DefaultMissing` | 正常读写（首次创建） |
| `DefaultAfterFailure` | **降级**：保留原件不覆盖 + 可见提示 + 只读模式，等用户处置 |

另外 `:31` 的"波及 12 个 store"实际是 **8 个**（`LoadAsync` 调用点：`GlanceWidgetStore.cs:93`、`:132`、`ManagedStorageMigrationService.cs:398`、`SearchHistoryService.cs:248`、`SyncRevisionsStore.cs:73`、`SyncStateStore.cs:69`、`TodoWidgetStore.cs:197`、`WeatherCacheStore.cs:176`）。且 §1 `:31` 说"只把 Todo/天气两个已知误用改到带 source 版本"，但 B2 `:61` **只列了 Todo，天气没进 B2** —— §1 与 §2 自相矛盾。

#### R20-S7-06 · `_hasPendingSave` 回零 → **阻断**（修的不是这个缺陷，且回零已存在）

方案 `:62` 原文：

> `_hasPendingSave` 增加回零路径（保存成功后清零；失败时保留并让 `FlushPendingSaveAsync` 可重入）

**证据**：回零路径**已经存在 3 处**——`SettingsService.cs:1150-1153`（`SaveAsync` 里 `if (saved) Volatile.Write(ref _hasPendingSave, 0)`）、`:1169-1172`（`SaveCheckedAsync` 同型）、`:1507-1510`（`SaveDebounced` 的延迟任务 `if (saved && generation == _debounceGeneration)`）；置位唯一处 `:1482`；`HasPendingSave` 属性 `:500`；`FlushPendingSaveAsync :1185-1188` 直接 `return SaveCheckedAsync(notifySubscribers);`（**已经可重入**，靠 `FileWriteLock` 串行）。

→ 方案这一行**是无效改动**：三件事都已经做了。

**真实缺陷在别处**（S7 报告原文点名）：`SaveAsync` 的 `:1154-1157` 调用 `NotifySettingsChangedSafely()` **与 `saved` 无关**——对照 `SaveCheckedAsync:1173` 的 `if (saved && notifySubscribers)`。结果是**写盘失败仍广播 `SettingsChanged`**，订阅方以为已持久化（假成功）。方案没有覆盖这一条。

**门禁约束**：`tests/DeskBox.Tests/SettingsServiceTests.cs:461-469` 断言 `HasPendingSave` 从 true → flush → false，`:484` 又断言 flush 返回 true。任何改 `_hasPendingSave` 语义的改动必须保这两条绿。

**正确修法**：`SaveAsync` 改为 `return SaveCheckedAsync(notifySubscribers: true);`（或至少把 `:1154-1157` 包进 `if (saved)`），并把 `SaveAsync` 标 `[Obsolete("use SaveCheckedAsync")]`。方案 `:62` 应整条重写。

#### R20-S2-01 · 未复核

LEAD §6 已确认"通知点仅 `WidgetSessionManager.cs:76/117/151/180`，`MarkDesktopResting`(`:81-86`)/`MarkHidden`(`:99-104`) 清零不通知"。本轮未独立打开源码，沿用 LEAD 结论。方案 `:63` 的修法（补齐这两处通知）与证据一致，**倾向无需修改**，但需实施者自行核对。

#### R20-S2-04 / R20-S6-16 · 未复核

本轮未打开源码（见 §7 覆盖率）。方案 `:58`、`:60` 的文本未发现明显编译/契约错误，但 `R20-S6-16` 在台账里是"P2（待确认）"，实施前应先定级。

### B3（6 条）

#### R20-S5-01 · XAML drop 回执丢戳 → **建议**（①需代际，②是现状不可行，真丢点在别处）

方案 `:71` 原文：

> 把"完成戳"的清除从 `FileSurfaceContent` 单点改为宿主兜底：路由 Drop 后启动一次性定时器，超时未见回执即自行 `NotifyXamlDropResult` 并走兜底逻辑；或在 `RootGrid` 的 `Drop` 后同步判定"落点是否在文件区"

**现状**：

- `ContentWidgetWindow.NativeDragDrop.cs:57` `_isXamlDropPending`、`:62` `_groupFileDropGeneration`（两套独立机制）
- `GroupFileDrop_Drop :506-523` 置 `_isXamlDropPending = true`（`:517`）+ 刷 `_lastXamlFileDropUtc`（`:520`）+ `StopGroupFileDropTracking`（`:522`）；注释 `:508-516` 明确戳是 provisional、由 surface 报真实结局、**刻意不 Cancel**
- 清除点仅 3 处：`NotifyXamlDropResult :533`、`BeginGroupFileDropTracking :560`、`NativeFileDropTarget_DragEnterEvent :902`
- 回执唯一来源：`FileSurfaceContent.xaml.cs:3424 host?.NotifyXamlDropResult(success, WidgetId);`（包在 `NotifyHostXamlDropResult :3398-3431`，有 try/catch，按 WindowHandle 找 host、按 WidgetId 兜底）
- 原生兜底：`CompleteNativeFileDropFallbackAsync :1785-1818` —— `:1798` 等 120ms → `:1805` 若仍 pending → `:1812` 再等 300ms → `:1813-1817` 仍 pending 就 **return（静默丢掉这次 drop）**

**三个问题**：

1. **备选②是现状，不可行**。`InstallGroupFileDropFallbackHandlers`（`:422-449`）已经把 `GroupFileDrop_Drop` 挂在 `RootGrid` 上（`:445-448`，`handledEventsToo: true`）——这就是"RootGrid 的 Drop"。它无法"同步判定落点"，因为 surface 的回执发生在**异步 payload 读取之后**。
2. **定时器兜底必须带代际**。若宿主定时器直接调 `NotifyXamlDropResult`，一个迟到的旧回执会清掉新手势的戳 → 原生兜底提前放行 → **双重投递**（XAML 导入一次 + 原生 CF_HDROP 再一次）。必须给回执加 generation（复用 `_groupFileDropGeneration`，在 `:587 ++` 处递增），`NotifyXamlDropResult(success, widgetId, generation)` 只在代际匹配时清戳。
3. **真正丢 drop 的位置方案没提**：`:1813-1817` "等 300ms 仍 pending 就 return"。宿主兜底定时器应该**替代**这段（超时后由宿主判定并主动导入），而不是在它之外再加一层。

**连带影响**：`tests/DeskBox.Tests/DropResponseMaskContractTests.cs:57-63` 断言源码文本 `"    internal void NotifyXamlDropResult(bool success, string widgetId)"`，`:173` 断言调用文本 `"NotifyXamlDropResult(success, WidgetId)"` → 加 generation 参数会**打破这两条断言**，方案必须把"更新该测试"写进 B3 的改动清单。方案 §4 新增的 `DragDropReceiptContractTests` 不能替代它（旧测试仍在跑）。

#### R20-S5-02 · 过渡收口顺序 → **阻断**（交换顺序会让调用方 Rollback 变 no-op）

方案 `:72` 原文：

> 交换顺序：先 `_activeTransition = null` 再 `_completeTransition()`，并对 `CompleteContentTransition` 加 try/catch（失败仅记日志，不阻断后续 `PrepareContentAsync`）

**现状**（`WidgetShellContentHost.cs`）：

- `CompleteTransition :391-432`：`:402-405` 先调 `_completeTransition()`（presenter 收口）→ `:407 _activeTransition = null` → `:408 MarkCompleted()` → `:410-431` 对 outgoing 做可见性/`TryRetainContent`/`DisposeContentOnce`
- `:399-401` 的注释明确写着："Keep the transition active until the UI presenter has accepted the commit. **If presenter cleanup fails, the caller can still roll back to the outgoing content.**" —— 这就是"先收口再清 `_activeTransition`"的理由
- `RollbackTransition :434-469`：`:436-440` 非当前过渡直接 return；`:442 _activeTransition = null` 在回滚之前
- `PrepareContentAsync :108-113`：`_activeTransition is not null` → 抛 `InvalidOperationException`（"永久卡住"的抛点）

**交换顺序的后果**：`_completeTransition()` 抛异常 → `_activeTransition` 已被置 null → 调用方 catch 后调 `transition.Rollback()`（`WidgetManager.Groups.cs:1499/:1534`、`ContentWidgetWindow.ContentSwitching.cs:373/:411/:436` 都是这个形状）→ 命中 `:436-440` **直接 `MarkCompleted()` 返回** → outgoing 永不恢复、incoming 停在已提交态。这正好**破坏**了 `:399-401` 注释承诺的语义。

**第二个问题**：把 catch 加进 `WidgetShell.xaml.cs:1405-1418 CompleteContentTransition` 会同时影响 `RollbackContentTransition:1786` 与 `ClearContent:1798`（两者都调它）→ 吞掉 presenter 收口失败，`OutgoingContentPresenter.Content` 残留。

**正确修法**（不交换顺序）：

```csharp
// CompleteTransition 内
bool presenterFailed = false;
try { if (transition.OutgoingContent is not null) _completeTransition(); }
catch (Exception ex) { presenterFailed = true; App.Log(...); }
_activeTransition = null;
transition.MarkCompleted();
if (presenterFailed) { /* 兜底：强制清 OutgoingContentPresenter + 记诊断 */ }
```

catch 只包 `_completeTransition()` 这一句，不动 `WidgetShell.xaml.cs`（那里被三个路径复用）。

#### R20-S9-03 · 菜单结果接力 → **建议**（不需要改 `MenuResult`/协议；"旧请求 Cancelled"是现状不是修法）

方案 `:76` 原文：

> pending 接力改为按 request id 匹配：新请求到达时，旧请求以 `Cancelled` 结束并**不**接收新结果；`MenuResult` 只回给发起它的请求

**用户问的"是否要给 `MenuResult` 加字段/是否触碰跨进程协议"——答案：不需要，不触碰。**

- `MenuResult`（`ShellContextMenuProxy.cs:23-41`）= `Invoked, Cancelled, Failed, CustomRename, FailedUnsupported, FailedCancelled, FailedAccessDenied`，**纯 C# 枚举**
- 跨进程协议是 `ProtocolKind`（`:43-51`）+ `ProtocolLine(Kind, ResultCode, Detail)`（`:53`）+ 退出码常量（`:63-71`），**一次菜单一个 ResultCode 的单次往返，没有 request id**
- 进程内接力：`s_menuInFlight` CAS 失败时把新请求写入单槽 `s_pendingRequest`（`:141-148`）后**立即 `return MenuResult.Cancelled`（`:151`）**；持锁的旧调用在 `:157-173` 循环里 `await ShowOneRequestAsync(current)` 后取 `next = s_pendingRequest` 继续循环 → **B 的菜单结果被返回给 A 的 Task**（`FileSurfaceContent.SelectionAndMenus.cs:1052-1071` 会拿这个结果对 A 的路径做重命名/后续动作）

**所以"旧请求以 Cancelled 结束"就是现状 `:151`**，方案把它当成修法写了。真正要改的是：给 `PendingRequest`（`:57-61`）加 `TaskCompletionSource<MenuResult>`，服务循环回填**它自己**的 TCS，A 的 Task 只等 A 的 TCS。协议层不用动。

#### R20-S2-03 / S2-05 / S6-07 · 未复核

本轮未打开源码（见 §7）。

### B4（10 条）

#### R20-S6-02 · 适配器显式 flush → **建议**（可行，与 `DisposeContentOnce` 不冲突；"覆写率 2/2"表述需修正）

方案 `:82` 原文：

> 不升级接口（见 §1），改为在 `WidgetShellContentHost` 组内切换路径上**显式调用**两个适配器的 flush（QuickCapture/Todo 各实现一个 `FlushBeforeReuseAsync`），并加契约测试断言"适配器覆写率 2/2"

**证据**：

- `IWidgetGroupContentCacheable`（`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:76-80`）= `{ bool IsReadyForReuse { get; } void PrepareForReuse() { } }`（空默认实现 = C-5 契约债）
- 唯一复用点 `WidgetShellContentHost.cs:121-128`：`if (content is IWidgetGroupContentCacheable { IsReadyForReuse: true } reusableContent) { reusableContent.PrepareForReuse(); initializationTask = Task.CompletedTask; }`
- **现状覆写率 1/3**：`FileWidgetContentAdapter.cs:224-226` 覆写（`=> Surface?.PrepareForReuse();` → `FileSurfaceContent.xaml.cs:447`）；`QuickCaptureWidgetContentAdapter.cs:23`、`TodoWidgetContentAdapter.cs:21` **只声明实现、未覆写**
- `DisposeContentOnce :516-533` 按引用去重（`_disposedContents` + `_disposedContentGate`），同一 content 只 Dispose 一次

**判定**：**与 `DisposeContentOnce` 的生命周期不冲突**。方案要加的 `FlushBeforeReuseAsync` 应该落在 `:121-128` 的复用分支（该路径**不 Dispose**，只是复用），而不是 `CompleteTransition:410-431` 的 outgoing 收口处（那里 outgoing 可能已被 `TryRetainContent` 保留，flush 会落在被缓存对象上，语义混乱）。

**两点修正**：

- "覆写率 2/2"应写成"两个目标适配器（QuickCapture/Todo）均覆写 `FlushBeforeReuseAsync`"，因为全仓现状是 1/3 覆写 `PrepareForReuse`，写成 2/2 会让人以为已经达标。
- 契约测试可以复用现成范式：`FileSurfaceParityContractTests.cs:1253` 就是断言源码文本 `"public void PrepareForReuse()"` 的写法。新增测试若也断言文本，注意不要和它冲突。

#### R20-S6-06 · 保存闸门加超时 → **阻断**（会让 AOT 冒烟的 `CurrentCount == 1` 断言失败）

方案 `:86` 原文：

> 保存闸门 `WaitAsync(ct)` + 超时（如 5s），超时走"保存失败可见提示"

**证据**：

- 闸门：`TodoWidgetContent.DetailNotesAndSteps.cs:17` `private readonly SemaphoreSlim _notesSaveGate = new(1, 1);`，`:270 await _notesSaveGate.WaitAsync();`（**无 token**），`:271-282` `try { saved = await viewModel.UpdateNotesAsync(...); } catch { App.Log } finally { _notesSaveGate.Release(); }`
- `QuickCaptureSurfaceContent.xaml.cs:42` `_detailSaveGate`、`:1536 WaitAsync()`、`:1571 Release()`（S6 报告写的 `:1541` 已漂移 5 行）
- **`TodoWidgetContent.AotPersistenceSmoke.cs` 有 4 处 `_notesSaveGate.CurrentCount` 断言**：`:30`（诊断串）、`:102`（`$"SaveGateCount={_notesSaveGate.CurrentCount}; "`）、`:147`（`&& _notesSaveGate.CurrentCount == 1;`，属于 `explicitNotesSaved` 布尔链，失败抛 `InvalidOperationException("The real Todo explicit notes save did not complete.")` `:150-151`）、`:224`

**为什么这是阻断**：方案说"`WaitAsync(ct)` + 超时"。最自然的写法是

```csharp
try { await _notesSaveGate.WaitAsync(timeout, ct); ... }
finally { _notesSaveGate.Release(); }
```

超时/取消抛 `OperationCanceledException` 时**尚未获得信号量却执行 Release()** → `CurrentCount` 变 2 → `:147`/`:224` 冒烟断言失败（R19 已在同类改动上踩过这个坑）。

**正确形状**：

```csharp
if (!await _notesSaveGate.WaitAsync(TimeSpan.FromSeconds(5), ct))
{
    ShowSaveFailureHint();   // 可见提示
    return false;
}
try { ... } finally { _notesSaveGate.Release(); }
```

或 `try { await WaitAsync(...); } catch (OperationCanceledException) { return false; }` 且 Release 只在"已获取"分支。**方案必须把这个形状写出来**，否则实施者极可能写成第一种。

**另一个约束**：`_notesSaveGate.CurrentCount == 1` 的语义是"闸门空闲"，任何改动都不能让闸门在成功路径上留下计数偏差。

#### R20-S4-04 · 拆分 `RefreshAsync`/`InitializeAsync` → **建议**（影响面明确，但需先读 `InitializeAsync` 的重置副作用）

方案 `:89` 原文：

> `RefreshAsync` 与 `InitializeAsync` 分离：`RefreshAsync` 只重建集合、不动详情页与筛选

**证据**：`TodoWidgetContentAdapter.cs:75-83`

```csharp
public override Task InitializeAsync() => ViewModel.InitializeAsync();
public override Task RefreshAsync()    => ViewModel.InitializeAsync();   // 完全等于 Initialize
```

**调用点**：

- `src/DeskBox/App.xaml.cs:3259-3288 RefreshLoadedTodoWidgetAfterNotificationActionAsync(string? widgetId)`：`:3269 await window.ContentReadyTask;` → `:3270-3274` 取 adapter/content → `:3276 await adapter.RefreshAsync();` → `:3277-3278 await WidgetManager.WaitForTodoReminderSurfaceCommitAsync(todoContent);` → 返回 `window.Visible && surfaceCommitted`
- 上游 `src/DeskBox/Services/TodoNotificationActivationRouter.cs:123`、`:189`（`bool refreshCompleted = await refreshAsync(widgetId);`）
- 基类 `WidgetContentAdapterBase.cs:101 public virtual Task RefreshAsync() => Task.CompletedTask;`；`WidgetShellContentHost.cs:262-265`；`WidgetManager.cs:2610 await fileSurface.RefreshAsync();`（文件面，不受影响）
- 其余适配器的 `RefreshAsync` 都是 no-op 或轻量实现（`GlanceWidgetContentAdapter.cs:64`、`MusicWidgetContentAdapter.cs:54-56`、`PomodoroWidgetContentAdapter.cs:57`、`QuickCaptureWidgetContentAdapter.cs:95`、`SearchWidgetContentAdapter.cs:35`、`WeatherWidgetContentAdapter.cs:87-89`）

**判定**：影响面只有 Todo 适配器 + 通知激活链，可控。**但有一个未验证的前提**：通知链（`:3277` 之后要 `WaitForTodoReminderSurfaceCommitAsync`）可能依赖 `InitializeAsync` 的重置副作用（比如重新绑定 surface、清空编辑态）。**若 `TodoWidgetViewModel.InitializeAsync` 会重置详情页/筛选，那么"只重建集合"的 `RefreshAsync` 会让通知跳转后详情页不刷新** —— 需要读 `TodoWidgetViewModel.InitializeAsync` 的实现才能定论，本轮未读（见 §7）。实施前必须先读，并把"通知跳转要展示目标项"作为验收条件。

#### R20-S6-03/04/05、S4-02/03/05/06 · 未复核

本轮未打开源码（见 §7）。注意 `R20-S4-06` 在台账里是 **P3**（`| R20-S4-06 | P3 | 4 | [P3] 复核确认（延续 R19-S4-05）：_isApplyingSettingsSnapshot 无保存/恢复，且快照应用可同步递归`），把它放进 B4 会虚增 P2 覆盖数。

### B5（5 条）

#### R20-S8-01 · 归一顺序 → **阻断**（"移到之后"会破坏合并前归一）

方案 `:97` 原文：

> `NormalizeWidgetContentSettings` 移到 layout 合并**之后**；`RemoveAll` 前过滤 `null` 元素

**现状是"前后各一次"**（`SettingsService.cs`）：

- `:931-957` 加载早期归一链，`:935 changed |= NormalizeWidgetContentSettings(_settings);` —— **合并前**，归一 `settings.json` 里的 legacy 切片
- `:960-967` 注释："Device-layer migration: widget-layout.json either loads its own data ... or **adopts the migrated, normalized legacy slice**. While adoption is pending the settings writer keeps the layout keys..."；`:966-967 await Layout.LoadAsync(_settings.WidgetLayout)`
- `:968-979` `lock (_lock) { _settings.WidgetLayout.CopyFrom(layoutResult.Data); _widgetLayoutMerged = layoutResult.Authoritative; if (layoutResult.Authoritative) { // File-won data has not seen this session's normalize passes — re-run the ones that own layout members (idempotent on an adopted seed, safe unconditionally). changed |= NormalizeWidgetContentSettings(_settings); ... } }` —— **合并后重跑已经存在**（`:977`）

**判定：方案理解错了现状。** "移到合并之后"如果意味着删掉 `:935`，那么 `!Authoritative` 分支（layout 文件没赢，settings 里的 legacy 切片被采纳）拿到的就是**未归一**的数据——而 `:960-965` 的注释明确说采纳的是 "migrated, **normalized** legacy slice"。所以 `:935` 不能删，`:977` 已经存在。**这一条实际无需改动**（或者只需补一条"合并后重跑也必须覆盖 `NormalizeWidgetTopologyLayouts`"的检查，而 `:978` 已经调了）。

**`RemoveAll` 前过滤 `null` 元素这一半是对的**：`:2821 int removedProductivityWidgets = settings.Widgets.RemoveAll(widget => widget.WidgetKind == WidgetKind.Productivity);` 若 `Widgets` 里有 `null`（JSON `[null]`），这里和 `:2827 foreach (var widget in settings.Widgets)` 都会 NRE。但要注意：

- 过滤必须放在 `:2821` **之前**，且要同时保护 `:2827` 的 foreach（`RemoveAll` 之后 null 已经没了，但若 `RemoveAll` 前就 NRE 则没意义）
- 这与"移动 `NormalizeWidgetContentSettings`"是**两件独立的事**，方案把它们写在一行里容易让人以为是一个改动

#### R20-S8-05 · 降级转换器 → **无需修改**（不会掩盖损坏，但建议降级时记一次日志）

方案 `:100` 原文：

> 为 `ViewMode` / `WidgetSortMode` 补降级转换器（未知值 → 默认）

**回答用户的问题**："未知值静默变成默认"**不会掩盖用户数据损坏**，因为：

- JSON **语法**损坏走 `ResilientJsonStore.QuarantineCorruptFile`（`:95/:114` → `:526` `File.Move` 到 `.corrupt-{ts}-{guid}`，保留最新 2 份）→ 用户数据会被隔离并留档
- 而**枚举越界**（如 `"viewMode": 7`）是**语法合法**的 JSON，`System.Text.Json` 默认按数字反序列化 → 得到 `(ViewMode)7`，不报错。当前没有任何地方校验 → `WidgetViewModel.LayoutAndSettings.cs:59-62` 的四个比较全 false → `IconViewVisibility` 和 `ListViewVisibility` 都是 `Collapsed` → **空白 surface**。这才是 S8-05 的真实表现，转换器正是修它。

**建议**：转换器在降级时**记一次日志**（`App.Log($"[Settings] coerced unknown ViewMode {raw} to Icon")`），这样"版本降级/手改配置"可追溯；`DefaultAfterFailure` 的 store 降级提示（S7-05）可以复用同一个诊断通道。无需阻断。

#### R20-S8-02/03/06 · 未复核

本轮未打开源码（见 §7）。

### B6（2 条）

#### R20-S9-01 · `PSIZE_T` 签名 → **无需修改（工作区已实现，方案已过期）**

方案 `:107` 原文：

> `ShellUnelevatedLaunch.cs:86-92` 第 4 参改 `ref IntPtr`（或 `out IntPtr`），调用点 `:319-321` 用 `IntPtr` 局部 + `Marshal.AllocHGlobal((int)size)`；**同族死声明 `DragDropPermissionNativeMethods.cs:47-53` 一并修**

**回答用户的问题"两次调用都要改吗"——是的，而且工作区已经都改好了：**

- `src/DeskBox/Platform/ShellUnelevatedLaunch.cs:86-95` 现在是
  `// R20-S9-01: the native signature takes PSIZE_T (pointer-sized), not int.`
  `private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);`
- 调用点 `:322-326` 现在是
  `IntPtr attributeListSize = IntPtr.Zero;`
  `_ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeListSize);` ← **探长那次**
  `IntPtr attributeList = Marshal.AllocHGlobal(attributeListSize);`
  `:329` 真实分配后再 `InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize)` ← **第二次**
  → 两次都用同一个 `IntPtr attributeListSize` 局部，正确。
- `src/DeskBox/Platform/DragDropPermissionNativeMethods.cs:47-56` 也已改成 `ref IntPtr lpSize`，注释写着 "This declaration has no call sites today"；`DragDropPermissionService.cs:1245/1273/1285/1393/1400/1404/1409/1420/1427/1434/1443/1448/1449/1461/1473` 调用的都是 `GetCurrentProcess/OpenProcess/CloseHandle/OpenProcessToken/GetTokenInformation/GetSidSubAuthority*`，**没有** `InitializeProcThreadAttributeList/UpdateProcThreadAttribute/DeleteProcThreadAttributeList` 的调用 → 死声明成立。

**重要**：`git show HEAD:src/DeskBox/Platform/ShellUnelevatedLaunch.cs` 仍然是 `ref int lpSize`（HEAD `:92`），说明这是**工作区未提交改动**。方案把它写成"待修"= 与工作区状态脱节。实施前必须先 `git diff` 确认基线，否则会重复劳动或覆盖掉别人的改动。

#### R20-S9-02 · 协议分隔符 → **阻断**（漏了一个 Rust 编辑点和 5 条单测；且 `\0` 方案不解决行框定）

方案 `:108` 原文：

> 协议分隔符改为长度前缀（`<len>:<field>`）或改用 `\0` 分隔；两侧注释同步更正；一次性兜底路径与常驻路径共用同一编解码器

**两侧确切行号**：

| 侧 | 位置 | 内容 |
| --- | --- | --- |
| C# 编码 | `src/DeskBox/Helpers/ShellContextMenuProxy.cs:331-343` | 注释 `:331-333` 断言 "tabs cannot appear in a Windows path so the field boundaries are stable"（**前提错误**）；`string command = "menu\t" + $"{screenX}\t" + $"{screenY}\t" + $"{MenuThemeToken()}\t" + normalizedPath;`；`:340-343 if (renameLabel is not null) command += "\t" + renameLabel;` |
| C# 发送 | 同文件 `:845-857 SendCommandAsync` | `_process.StandardInput.WriteLineAsync(...)` + `FlushAsync`，`_writeGate` 串行化；`ProtocolEncoding` 定义 `:81` |
| Rust 前缀匹配 | `native/deskbox-thumbnail-proxy/src/main.rs:1971` | `let Some(payload) = command.strip_prefix("menu\t") else { ... eprintln!("ignored unexpected command line: {command}"); continue; }` ← **方案完全没提这个编辑点** |
| Rust 字段解析 | 同文件 `:2141-2168 parse_menu_command` | `:2146 let mut fields = payload.splitn(5, '\t');`（方案提到了） |
| Rust 行读取 | 同文件 `:1929-1933` | `io::stdin()` + `lines.read_line(&mut line)` ← **按 LF 框定** |
| Rust 单测 | 同文件 `:2563-2564`、`:2572`、`:2588`（含中文 label `重命名 (&R)`）、`:2601`、`:2608-2610`（三条 `is_err`） | **方案未提，格式变更必改** |

**为什么是阻断**：只改 `splitn(5, '\t')` 而不改 `:1971` 的 `strip_prefix("menu\t")`，新格式（`<len>:menu...` 或 `menu\0...`）会在 `:1971` 匹配失败 → `continue` 静默丢命令 → **每次右键都要等 15s 超时**（`ShellContextMenuProxy` 的等待逻辑）→ 功能完全不可用。

**版本协商：不需要。** 判据：

- proxy 是 app 自己拉起的子进程（`EnsureServerAsync :555-613`，`ProcessStartInfo{ FileName = ResolveProxyExecutablePath(), RedirectStandardInput/Output/Error = true, ArgumentList.Add(ServerArgument) }`，`:569-583`）
- `s_server` 只在**同进程内**复用（`:556 if (s_server is { } alive && !alive.HasExited) return alive;`）
- `AppDomain.CurrentDomain.ProcessExit += (_, _) => DisposeServer();`（`:95`）→ app 退出即杀
- **不是命名管道常驻服务** → 新旧版本不会同时在线，两侧同版本同改即可

**但 `\0` 方案不完整**：Win32 路径确实永不含 NUL（所以 `\0` 对"路径"成立），可 `read_line` 仍按 LF 框定——若路径含 LF（`\\?\` 前缀下 NTFS 允许），`\0` 分隔后的字段仍会被行读取截断。**长度前缀必须按字节计**（不是字符），并且要么换成 `read_until(b'\0')` 的帧协议，要么在编码时拒绝含 `\r`/`\n` 的字段。方案需要明确这一点。

---

## 2 阻断项清单

> 每条给：方案原文 → 证据 file:line → 正确修法。

### 阻断-1 · R20-S1-02（方案 `:46`）—— 取消也记一次失败 → 不可逆数据丢失

**方案原文**："拷贝阶段先写 `staging/`，全部成功后再逐文件替换；取消/失败时保留 marker 与 staging（已如此），并把 `ApplyAttemptCount` 自增**移到 rethrow 之前**"

**证据**：

- `src/DeskBox/Services/DeskBoxDataBackupService.cs:31` `private const int MaxScopedRestoreApplyAttempts = 3;`
- `:1480-1491` 枚举 live 并 `File.Delete(liveFile)`（`:1489`）← 先删
- `:1493-1504` 从 staging `File.Copy(..., overwrite: true)`（`:1503`）← 后拷
- `:1495` `cancellationToken.ThrowIfCancellationRequested()` 在拷贝循环内
- `:1535-1538` `catch (OperationCanceledException) { throw; }` ← **取消不记账**
- `:1545` `int attempts = marker.ApplyAttemptCount + 1;`；`:1550-1551` `attempts >= 3` → 删 marker + `TryDeleteDirectory(stagingRoot)`
- `:1562-1574` `CancellationToken.None` 原子回写（注释 `:1564-1565`："即使 apply token 已取消也必须持久化计数"）

**正确修法**：

1. 逐文件原子替换：`File.Copy(staged, dest + ".restoring-tmp")` → `File.Move(dest + ".restoring-tmp", dest, overwrite: true)`；把"删除 live 中不在快照内的文件"延后到全部拷贝成功之后。
2. `ApplyAttemptCount` 保持"只在非取消异常时自增"（现状），取消仍然 rethrow 不记账；取消路径改为记录"已替换文件数"以便续做。

### 阻断-2 · R20-S4-01（方案 `:59`）—— 8 处编译错误 + 备选 API 不存在

**方案原文**："Todo 12+ 命令｜统一改为 `if (!await SaveAsync()) return false;`（或复用 `SaveCheckedAsync`），由调用方决定是否提示"

**证据**：

- `src/DeskBox/ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:84` `private async Task<bool> SaveAsync()`；`:105 return true`；`:113-115` 失败记日志 + `SaveFailed` + `return false`
- **Todo VM 无 `SaveCheckedAsync`**（递归 grep 无命中）
- `ItemOperations.cs` 15 个 `await SaveAsync();`：`:83/:109/:166/:187/:209/:286/:319/:367/:424/:462/:509/:541/:582/:606/:627`
- 签名：`Task<int>` 6 个（`:191/:228/:290/:371/:466/:545`）、`Task<TodoItemViewModel?>` 2 个（`:37/:50`）、`Task` 1 个（`:11`）→ **这 9 个位点 `return false` 编译失败**

**正确修法**：按返回类型分派——`Task<bool>` 9 个用 `return false`；`Task<int>` 6 个用 `return 0`（或返回成功条数）；`AddItemAsync`/`AddInputAsync` 用 `return null`；`InitializeAsync` 用 `_ = await SaveAsync()`。调用方：`ContentWidgetWindow.xaml.cs:617` 要检查 bool；VM 内 command 复用现成的 `SaveFailed` 事件（`FilteringAndAppearance.cs:114`）做可见提示。

### 阻断-3 · R20-S10-01（方案 `:44`）—— 检测点不存在 + 漏 ARM64 + 未指定目录

**方案原文**："安装器写 `InstallInProgress` 哨兵（payload 覆盖前创建、清单落盘后删除）；更新器检测到哨兵即视为"上次安装被中断"，下次启动优先补装而非直接启动应用"

**证据**：

- 钩子点成立：`installer/DeskBox.iss:255`（清单→`{tmp}`）→`:256`（payload）→`:259`（清单→`{app}`，`BeforeInstall: CleanupDeskBoxInstall`）
- **漏 ARM64**：`installer/DeskBox.arm64.iss:241`（payload）→`:245`（updater）→`:246`（清单 + `BeforeInstall`），`#else` 在 `:248/:252`
- **检测点错**：更新器只在 `AppUpdateService.cs:531`（安装时）与 `AppRelaunchService.cs:45-50`（`--restart-only`）被拉起，**不在应用启动链上**
- **无法"补装"**：`AppUpdateService.cs:78` 的 `_lastDownloadedInstallerPath` 是内存字段，重启即丢；S10 报告原文建议的是 app 启动时进"修复安装引导"（`S10-构建发布脚本与本地化专项审查报告.md:105`）
- `InstallInProgress` 全仓不存在（无命名冲突）

**正确修法**：两个 iss 同改（`ssInstall` 写 `{app}\install-in-progress.json`，`ssPostInstall` 删）；检测点放应用启动链（`App.xaml.cs:1830-1837` 的 `RunOptionalStartupStep` 附近）；哨兵要含目标版本，只承诺"提示重新运行安装包"而非"补装"；版本已达标时尝试删除残留哨兵（失败只记日志）。

### 阻断-4 · R20-S10-02（方案 `:43`）—— 插入点缺失会炸 `--restart-only`；缺收尾调用

**方案原文**："缺 `--installer-sha256` 时**拒绝执行**（fail-closed），并把原因写进更新器日志；`AppUpdateService.cs:551-555` 在 `_lastDownloadedSha256` 为空时**不启动**更新器（改为提示重新下载）"

**证据**：

- `src/DeskBox.Updater/Program.cs:91-97` 的 `!string.IsNullOrWhiteSpace(options.InstallerSha256) &&` 短路
- `:61-71` `--restart-only` 早退（`WaitForParentExit` + `RestartApp`）；`AppRelaunchService.cs:45-50` 用它做重启
- 现有失败分支都先 `RestartAfterIncompleteUpdate(options, outcome)`：`:83/:95/:108/:113/:123/:133`
- 结局白名单：`Program.cs:508-518` + `App.xaml.cs:1027-1046` + `:1830-1837`
- 服务侧 `:551-555` 是死守卫（`:337`/`:351-353` 同时赋值、`:93-98` 同时清空、`:377-380` 已拒空 sha）

**正确修法**：校验放在 `Program.cs:71` 之后、`:91` 之前；新增 `InstallerHashMissingExitCode` 并登记进 `:508-518` 与 `App.xaml.cs:1027-1046`；分支内必须调 `RestartAfterIncompleteUpdate(options, "failed")`。服务侧改动保留但注明"当前不可达"。

### 阻断-5 · R20-S7-05（方案 `:61`）—— "非 Primary 即保留"会让 store 变只读

**方案原文**："改用 `LoadWithResultAsync` 并按 `Source` 决定"空 vs 保留原件"；`LoadAsync` 重载标 `[Obsolete]`"

**证据**：

- `ResilientJsonStore.cs:6-12` 四源枚举；`:51-63` `LoadAsync` 丢 Source；`:84-92` 瞬态失败登记 `s_unreadablePrimaries`；`:168-176` `primaryUnreadable` → 返回 `Backup` 不覆盖 primary；`:178-194` `.bak` 恢复 → `RestorePrimaryAsync` → 返回 `Backup`
- `PreserveUnreadablePrimary :228-248`（`MaxUnreadableAsides = 3`，`:47`）+ `SaveCoreAsync:366` 调用 ← 保存侧缓解，与加载侧正交
- 误用点 `TodoWidgetStore.cs:139/197`；正例 `QuickCaptureStore.cs:142/149/156`

**正确修法**：逐源定义（`Primary`/`Backup`/`DefaultMissing` 可写；只有 `DefaultAfterFailure` 才降级只读 + 可见提示）。同时把天气 `WeatherCacheStore.cs:176` 补进 B2（§1 `:31` 说要改两个，§2 只列了 Todo）。

### 阻断-6 · R20-S7-06（方案 `:62`）—— 修错对象，回零已存在

**方案原文**："`_hasPendingSave` 增加回零路径（保存成功后清零；失败时保留并让 `FlushPendingSaveAsync` 可重入）"

**证据**：`SettingsService.cs:473`（字段）、`:500`（属性）、`:1150-1153`/`:1169-1172`/`:1507-1510`（**三处回零**）、`:1482`（唯一置位）、`:1185-1188`（`FlushPendingSaveAsync` 已可重入）；真缺陷是 `:1154-1157` 无条件 `NotifySettingsChangedSafely()`（对照 `:1173` 的 `if (saved && notifySubscribers)`）；门禁 `SettingsServiceTests.cs:461-469`/`:484`。

**正确修法**：`SaveAsync` 改成"只在 saved 时通知"或直接委托 `SaveCheckedAsync`，并标 `[Obsolete]`。方案 `:62` 整条重写。

### 阻断-7 · R20-S6-06（方案 `:86`）—— 超时 Release 会让 AOT 冒烟断言失败

**方案原文**："保存闸门 `WaitAsync(ct)` + 超时（如 5s），超时走"保存失败可见提示""

**证据**：`TodoWidgetContent.DetailNotesAndSteps.cs:17/270/271-282`；`TodoWidgetContent.AotPersistenceSmoke.cs:30/102/147/224`（`_notesSaveGate.CurrentCount == 1`，失败抛 `InvalidOperationException("The real Todo explicit notes save did not complete.")` `:150-151`）；`QuickCaptureSurfaceContent.xaml.cs:42/1536/1571`。

**正确修法**：先 `if (!await _notesSaveGate.WaitAsync(timeout, ct)) { 可见提示; return false; }` 再 `try/finally Release()`；禁止"try 里 WaitAsync、finally 里无条件 Release"。

### 阻断-8 · R20-S8-01（方案 `:97`）—— "移到合并之后"会破坏合并前归一

**方案原文**："`NormalizeWidgetContentSettings` 移到 layout 合并**之后**；`RemoveAll` 前过滤 `null` 元素"

**证据**：`SettingsService.cs:935`（合并前归一）、`:960-965`（注释：采纳的是 "migrated, normalized legacy slice"）、`:966-967`（`Layout.LoadAsync`）、`:968-979`（`if (layoutResult.Authoritative)` 内**已经重跑** `NormalizeWidgetContentSettings`，`:977`）；`:2821` `RemoveAll(widget => widget.WidgetKind == WidgetKind.Productivity)` + `:2827` foreach 都会 NRE。

**正确修法**：**不移动**（`:935` 保留、`:977` 已有）；只做"`RemoveAll` 前过滤 null"这一半，且过滤要覆盖 `:2821` 与 `:2827` 两处。

### 阻断-9 · R20-S5-02（方案 `:72`）—— 交换顺序会让调用方 Rollback 变 no-op

**方案原文**："交换顺序：先 `_activeTransition = null` 再 `_completeTransition()`，并对 `CompleteContentTransition` 加 try/catch（失败仅记日志，不阻断后续 `PrepareContentAsync`）"

**证据**：`WidgetShellContentHost.cs:399-401`（注释承诺"presenter cleanup fails → caller can still roll back"）、`:402-405`（先收口）、`:407`（后清）、`:436-440`（Rollback 对非当前过渡直接 `MarkCompleted()` 返回）、`:108-113`（`PrepareContentAsync` 抛点）；调用方 `WidgetManager.Groups.cs:1499/:1534`、`ContentWidgetWindow.ContentSwitching.cs:373/:411/:436`；`WidgetShell.xaml.cs:1405-1418`（`try/finally`，无 catch，被 `RollbackContentTransition:1786` 与 `ClearContent:1798` 复用）。

**正确修法**：不交换顺序；catch 只包 `_completeTransition()` 一句，`_activeTransition = null` 与 `MarkCompleted()` 保持在收口之后；presenter 收口失败时走"强制清 `OutgoingContentPresenter` + 记诊断"的兜底，不改 `WidgetShell.xaml.cs`。

### 阻断-10 · R20-S9-02（方案 `:108`）—— 漏 `strip_prefix` 编辑点 + 5 条 Rust 单测

**方案原文**："协议分隔符改为长度前缀（`<len>:<field>`）或改用 `\0` 分隔；两侧注释同步更正；一次性兜底路径与常驻路径共用同一编解码器"

**证据**：`ShellContextMenuProxy.cs:331-343`（编码）、`:845-857`（发送）；`native/deskbox-thumbnail-proxy/src/main.rs:1971`（`strip_prefix("menu\t")`，**方案未提**）、`:2146`（`splitn(5, '\t')`）、`:1929-1933`（`read_line`，LF 框定）、`:2563-2610`（5 处单测，**方案未提**）；版本协商不需要（`ShellContextMenuProxy.cs:555-613`、`:556`、`:95`）。

**正确修法**：两侧 4 个编辑点（C# 编码、Rust 前缀匹配、Rust 字段解析、Rust 单测）同改；长度前缀按**字节**计；同时解决行框定（`read_until(b'\0')` 或编码时拒绝 `\r`/`\n`）。

---

## 3 建议项

| # | 条目 | 现状证据 | 建议 |
| --- | --- | --- | --- |
| 1 | S1-01（`:45`） | `AppUpdateService.cs:409-411`、`:399`（`tempPath` 局部）、`:464-488`（catch 链） | catch 加在 `DownloadUpdateCoreAsync` 的 catch 链里，用 `overallCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested` 区分；`.tmp` 在该方法自己的 `finally` 里清。不需要自定义异常 |
| 2 | S1-03（`:47`） | `:1282-1285`、`:1372-1376`、`:2500-2551`、`:2561+` | 判定方向对；补 rollback 目录的清理策略（保留最近 1 份 + 诊断包），并让 `:2546-2550` 的 catch 返回失败状态而不是静默返回 |
| 3 | S1-04（`:48`） | `WebDavBackupTransport.cs:169-183`；`CloudBackupSettingsPolicy.cs:141-144`、`:94`；`CloudBackupService.cs:682-688/694-699/796/824`；`WebDavBackupTransport.cs:290` | 上游已拒绝 `..` → 方案是死守卫；`Path.GetFullPath` 用于 URL 是错误工具。改成 `ResolveUri` 内拒 `.`/`..` 段 + `AbsolutePath` 前缀断言，并把 `IsSafeSnapshotBasename` 用到 `:824` |
| 4 | S3-03②（`:49`） | `DeskBoxDataBackupService.cs:3707`（marker 无 Id）、`:3812`（preparation 无 marker id）、`:1626`（定义）；调用点 `SettingsWindow.Maintenance.cs:273` + 测试 `DeskBoxDataBackupServiceTests.cs:640/1094/1118/1247` | 给 marker 加 `MarkerId`；`expectedMarkerId` 必填（5 处同改）；preparation 透出 marker id；定义"旧 marker 无 Id"的兼容语义 |
| 5 | S3-03③（`:49`） | `DeletePendingRestoreCore` 调用点 `:545/:641/:1260/:1302/:1314`，定义 `:2650` | 这是 S1-06 的修法，**S1-06 未进 B1**；要么并入 B1 补一条，要么从 S3-03 拆出单独立项 |
| 6 | S2-02（`:57`） | `WidgetManager.cs:2194-2197/2229-2235/2283/2302-2313`；`WidgetManager.Storage.cs:397`；`WidgetTitleIconAssetStore.cs:263` | 移到 `:2289` 之后可行，但**必须每个调用点独立 try/catch + 失败只记日志**，否则落盘成功后抛异常会让调用方看到"删除失败" |
| 7 | S5-01（`:71`） | `NativeDragDrop.cs:57/62/422-449/506-523/531-545/560/902/1785-1818`；`FileSurfaceContent.xaml.cs:3398-3431/3424`；`DropResponseMaskContractTests.cs:57-63/173` | ①定时器必须带 generation（复用 `_groupFileDropGeneration`，`:587` 处递增）；②"RootGrid Drop 同步判定"是现状（`:445-448` 已挂），不可行；真正丢 drop 在 `:1813-1817`；④必须同改 `DropResponseMaskContractTests` |
| 8 | S9-03（`:76`） | `ShellContextMenuProxy.cs:23-41/43-71/57-61/135-183/151/157-173`；`FileSurfaceContent.SelectionAndMenus.cs:1052-1071` | 不需要改 `MenuResult`、不触碰跨进程协议；"旧请求以 Cancelled 结束"是现状 `:151`。给 `PendingRequest` 加 TCS，服务循环回填自己的 TCS |
| 9 | S6-02（`:82`） | `IWidgetContent.cs:76-80`；`WidgetShellContentHost.cs:121-128/516-533`；`FileWidgetContentAdapter.cs:224-226`；`QuickCaptureWidgetContentAdapter.cs:23`；`TodoWidgetContentAdapter.cs:21` | 与 `DisposeContentOnce` 不冲突（复用分支不 Dispose）；flush 落 `:121-128`。"覆写率 2/2"改成"两个目标适配器均覆写"（现状 1/3） |
| 10 | S10-02 服务侧（`:43`） | `AppUpdateService.cs:337/351-353/93-98/377-380/551-555` | 死守卫，可保留但注明"当前不可达"；不要把它当成主修法 |
| 11 | §0 计数（`:11-19`） | 台账 `defect-ledger.md:1009` 起 153 条、P2 45；方案覆盖 37 条，其中 `S4-06` 是 P3、`S6-16` 是"P2（待确认）" | 实际覆盖 P2 = 36，缺口 9 条（§6）。方案必须补一张"未覆盖清单 + 归属"表 |
| 12 | §4 门禁（`:123-130`） | `AotPersistenceSmoke.cs:147/224`；`AGENTS.md` 的 `-p:Platform=x64` 约定 | 门禁缺 AOT 冒烟脚本（见 §5）；`dotnet test` 建议加 `-p:RuntimeIdentifier=win-x64` |

---

## 4 §1 不修项评审

方案 §1 `:27-33` 列了 5 项"记录不修"。逐项判断：

### C-5 `IWidgetContent.PrepareForReuse`/`OnDeactivated` 空默认契约 —— **同意不修，但量级表述要改**

- 证据：`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:76-80`（空默认实现）；直接实现 `IWidgetContent` 的只有 `ExistingWidgetContent.cs:10`、`PlaceholderWidgetContent.cs:13`、`WidgetContentAdapterBase.cs:15`（抽象基类）；`IWidgetGroupContentCacheable` 实现者 3 个（`FileWidgetContentAdapter.cs:24`、`QuickCaptureWidgetContentAdapter.cs:23`、`TodoWidgetContentAdapter.cs:21`）
- 判断：**不修合理**。改接口为必填会波及所有适配器子类（约 9 个），而当前只有一个覆写者——收益低、风险高。B4 的 S6-02（显式 flush）正是这个决定的合理替代。
- **但方案"11 个实现者 + 宿主 4 处调用"的数字没有出处**（实际直接实现 3 个 + 适配器子类约 9 个）。建议改成"3 个直接实现者 + 约 9 个适配器子类"，否则会让人误判改动面。

### C-3 `App.OnUnhandledException` 的 `e.Handled = true` —— **同意不修，但要补一条诊断计数**

- 证据：`src/DeskBox/App.xaml.cs:6986-7000`：`:6988 Log(...)` → `:6991 e.Handled = true;`（**无条件**）→ `:6993 if (!IsStartupLifelineEstablished) FailStartup(...)`；`RegisterGlobalExceptionBackstops :7010-7024`（`TaskScheduler.UnobservedTaskException` → `SetObserved()`；`AppDomain.UnhandledException` 只记日志）
- 判断：**不修合理**（托盘常驻应用不该因单点异常整进程退出；LEAD §1 已确认 S6-01 退化为"缩略图静默不显示"而非崩溃）。
- **但方案的理由不完整**：注释 `:6989-6990` 只为"失败上报路径"辩护（"the runtime must not tear the process down **while the fatal path reports the failure**"），而 `Handled = true` 是**无条件**的——lifeline 建立之后的所有 UI 线程异常也被静默。所以"这是刻意设计"这个说法只在启动失败路径上成立。
- **建议**：既然不修，就必须补一个可观测出口——`OnUnhandledException` 里对 `IsStartupLifelineEstablished` 之后的情况累加计数器（如 `Interlocked.Increment(ref _postStartupUnhandledCount)`）并在诊断包/关于页暴露。否则 `R20-S3-01`（"启动生命线建立后被完全静默吞没"）会永久失去证据。这属于"不修但要有替代观测"，不是"什么都不做"。

### `ResilientJsonStore` 双通道 —— **同意不修，但数字错了，且与 B2 不一致**

- 证据：`LoadAsync` 调用点 **8 个 store**（`GlanceWidgetStore.cs:93/:132`、`ManagedStorageMigrationService.cs:398`、`SearchHistoryService.cs:248`、`SyncRevisionsStore.cs:73`、`SyncStateStore.cs:69`、`TodoWidgetStore.cs:197`、`WeatherCacheStore.cs:176`）；`LoadWithResultAsync` 调用点 8 个（`DesktopAutoOrganizationSuppressionRegistry.cs:428`、`DesktopOrganizationHistoryStore.cs:73`、`DesktopOrganizationRecoveryStore.cs:45`、`QuickCaptureStore.cs:149`、`SettingsService.cs:835`、`SyncOutboxStore.cs:85`、`WidgetLayoutStore.cs:152`、`WidgetStyleBackupProjection.cs:251`）
- 判断：**不修合理**（删掉丢弃重载要改 8 个 store，收益不足以抵消风险；`[Obsolete]` 会让 8 处产生警告）。
- **两处要改**：①"波及 12 个 store"实际是 **8 个**；②§1 说"只把 Todo/天气两个已知误用改到带 source 版本"，但 B2 `:61` **只列了 Todo** —— 天气 `WeatherCacheStore.cs:176` 没进 B2。要么把天气补进 B2，要么把 §1 改成"只改 Todo"。

### `native/deskbox-native/src/music_volume.rs`（703 行）—— **同意不修**

- 该文件属于 ABI 2 冻结的原生层（`native/README.md` 与 `docs/architecture/*-native-abi-*.md` 有契约），改动需要 AOT 重跑与 ABI 复核。静态审查提出的问题若只是风格/健壮性，记录不修合理。**本轮未独立复核该文件的具体条目**（见 §7）。

### `scripts/publish-aot-audit.ps1`（10,632 行）—— **同意不修**

- 这是发布流水线的审计脚本，改动风险高于收益；且 `AGENTS.md` 明确"XAML/csproj 改动后要重跑它"。记录不修合理。

### 有没有"应修而被列为不修"的？

- **`R20-S3-02`（`ShowInfoDialogAsync` 缺 `XamlRoot` 守卫、无 catch、不排队，35 处 `ShowAsync` 只有 3 处走协调器）** 没有被列入 §1 不修，也没有进任何批次 → 这是**遗漏**，不是"决定不修"。它属于"能修且值得修"（加 `XamlRoot` 守卫 + catch 是低风险的），建议补进 B5 或单独立项。
- **`R20-S7-01`（持 `_lock` 跑整条迁移链，`SettingsService.cs:906`、`:502-505`）** 同样既没进批次也没进 §1。LEAD §3 已经把结论从"ABBA"重定性为"持锁跑整条迁移链"，这个重定性后的修法（缩小锁范围）风险可控，**建议进 B5**。

---

## 5 §4 门禁可行性

### 5.1 基线数字 —— **一致**

方案 `:127` 的 `6204 通过 / 11 失败 / 1 跳过 / 6216` 与台账 `docs/quality/defect-ledger.md:972` 完全一致（"本轮未运行 build/test，基线沿用 R18 收尾值"）。11 条失败的性质见 `:828` 明细：8 条沙箱令牌写 `%LOCALAPPDATA%`/`HKCU` 被拒 + 3 条 `QuickCaptureServiceTests` 缩略图断言（含未跟踪文件 `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs` 引起的 `ModuleBoundaryContractTests.PlatformInterop_StaysInsideThePlatformDomain` 契约噪声）。

**但要注意两个台账簿记问题**：

- 台账 round-20 段标题（`:1009`）写"S1–S8 已到货，S9/S10 待补"，而内容已含 S9/S10 全量（尾行 `R20-S10-13`）→ 标题滞后。
- `R20-S6-01` 在台账里**仍写 P1**（`| R20-S6-01 | P1 | 6 | 缩略图加载三层均无异常边界…`），与 LEAD §1 的 P1→P2 不一致 → **台账未回写**。门禁"失败数不增"的口径依赖基线，而基线依赖台账，所以这条要在开工前修掉。

### 5.2 5 个新增契约测试 —— **可行，但有两个前提**

| 测试 | 可行性 | 依据 / 前提 |
| --- | --- | --- |
| `PersistenceOrderContractTests`（B2/S2-02） | 可行 | `ModuleBoundaryContractTests.cs:362-366` 已有 `IndexOf` 文本序断言范式（`factory` → `try` → `registered` 三段顺序）；断言 `SaveCheckedAsync` 早于 `DeleteWidgetAssets` 同型 |
| `DragDropReceiptContractTests`（B3/S5-01） | 可行，但**必须先改旧测试** | `DropResponseMaskContractTests.cs:57-63` 断言 `"    internal void NotifyXamlDropResult(bool success, string widgetId)"`、`:173` 断言 `"NotifyXamlDropResult(success, WidgetId)"`；加 generation 参数会打破它们 |
| `WidgetContentReuseContractTests`（B4/S6-02） | 可行 | 断言两个适配器都出现 `FlushBeforeReuseAsync` 覆写；注意不要与 `FileSurfaceParityContractTests.cs:1253`（断言 `"public void PrepareForReuse()"`）冲突 |
| `SerializationFallbackContractTests`（B5/S8-05） | 可行 | 纯单测（喂 `7` 给 `ViewMode` 转换器，断言得到 `Icon` 且日志被调用） |
| `NativeInteropSignatureContractTests`（B6/S9-01） | 可行但**价值低** | 工作区已改好 → 测试会直接通过，只防回归；且"全仓 `PSIZE_T` 类声明为 `IntPtr`"会误伤 `out int length` 这类 DWORD 参数，必须限定到 `InitializeProcThreadAttributeList` 的 `lpSize` 与 `DragDropPermissionNativeMethods` 的同名声明；**建议同时断言调用点用 `IntPtr` 局部 + `AllocHGlobal`**，否则只断言声明会漏掉调用点回归 |

测试基础设施：`tests/DeskBox.Tests` 共 **565** 个 `.cs`，`*ContractTests.cs` 是主流命名（`AotInteropShapeContractTests.cs` 等），5 个新文件**均不存在**（无命名冲突）。

### 5.3 cargo 门禁 —— 语法有效

`cargo check -p deskbox-native -p deskbox-thumbnail-proxy --offline`：`native/Cargo.toml:1-6` 的 workspace members 正是 `deskbox-native`、`deskbox-audio-session-fixture`、`deskbox-thumbnail-proxy`（`resolver = "3"`，`[profile.dev]/[profile.release] panic = "abort"`）。**`--offline` 要求 registry 缓存已预热**——若在干净环境跑会因"no matching package"失败。这是环境问题不是代码问题，建议门禁里注明"首次需先 `cargo fetch`"。

### 5.4 **门禁缺口（重要）**：不含 AOT 冒烟

`TodoWidgetContent.AotPersistenceSmoke.cs` 的 `_notesSaveGate.CurrentCount == 1` 断言（`:147`/`:224`）**不在 `dotnet test` 里**——它由 AOT 冒烟脚本驱动（`App.AotManagedUiSmoke.cs:130` 的 `"todo-persistence-restart"`、`WidgetManager.AotTodoPersistenceSmoke.cs:9/16/52`、`App.AotTodoPersistenceSmoke.cs:30-31`，契约测试 `AotStage5B4B2B2AContractTests.cs:10/18` 只断言文件与字符串存在）。

后果：**S6-06 的闸门改动如果写成"try/finally 无条件 Release"，`dotnet test` 全绿，AOT 冒烟才会炸**——而方案 §4 门禁没有这一项。必须补：

- `scripts/run-aot-managed-ui-smoke.ps1`（或实际驱动 `todo-persistence-restart` 的脚本）纳入门禁，至少覆盖 B4 涉及的 Todo 笔记保存路径。
- 同时 `AGENTS.md` 要求"XAML/csproj 改动后重跑 `scripts/publish-aot-audit.ps1`"——B4/B5 若碰 XAML（S6-06 可能碰 `TodoWidgetContent.xaml`），这条已在方案 `:129`，✓。

### 5.5 门禁命令细节

- 方案 `:125` 的 `dotnet build` 缺 `-p:Platform=x64`（`AGENTS.md` 明确 `AnyCPU` 会被 MSIX 打包拒绝）。
- 方案 `:127` 的 `dotnet test` 缺 `-p:RuntimeIdentifier=win-x64`（`AGENTS.md`：使用架构相关还原资产时需要）。建议补上，或明确"沿用 R18 的同一命令行"。
- 方案 `:130` 的"重启 Debug 实例"符合 `AGENTS.md` 的 dev-restart 流程，✓。

---

## 6 方案未覆盖的 P2

台账 round-20 段 153 条唯一 ID，P2 = 45。方案 §0 表合计 **37** 条（B1 7 + B2 7 + B3 6 + B4 10 + B5 5 + B6 2），其中：

- `R20-S4-06` 在台账是 **P3**（`| R20-S4-06 | P3 | 4 | [P3] 复核确认（延续 R19-S4-05）：_isApplyingSettingsSnapshot 无保存/恢复，且快照应用可同步递归`）
- `R20-S6-16` 行级是"P2（待确认）"

→ **实际覆盖 P2 = 36，缺口 9 条**：

| ID | 台账定性 | 是否应修 | 归属建议 |
| --- | --- | --- | --- |
| `R20-S3-01` | P2：未处理异常在启动生命线建立后被完全静默吞没 | 与 C-3 同源 | 由 §1 C-3 决策隐含延后，**但需补诊断计数**（见 §4） |
| `R20-S3-02` | P2：`ShowInfoDialogAsync` 缺 `XamlRoot` 守卫、无 catch、不排队（35 处 `ShowAsync` 只有 3 处走协调器） | **应修** | 补进 B5 或单独立项（低风险高收益） |
| `R20-S6-01` | 台账写 **P1**（LEAD 已改判 P2）：缩略图加载三层无异常边界 | 与 C-3 同源 | 台账回写 P2；修法可并入 C-3 的诊断计数 |
| `R20-S7-01` | P2（LEAD §3 重定性）：持 `_lock` 跑整条迁移链（`SettingsService.cs:906`、`:502-505`） | **应修** | 补进 B5（缩小锁范围） |
| `R20-S7-02` | P2 | 未复核 | 需 LEAD 补归属 |
| `R20-S7-03` | P2 | 未复核 | 需 LEAD 补归属 |
| `R20-S7-04` | P2 | 未复核 | 需 LEAD 补归属 |
| `R20-S7-07` | P2 | 未复核 | 需 LEAD 补归属 |
| `R20-S7-08` | P2 | 未复核 | 需 LEAD 补归属 |

另有 `R20-S1-06`（`DeletePendingRestoreCore` 早于解包）被方案 S3-03③ 隐式引用但**未在 B1 立条**，应显式补入。

**建议**：方案 §0 增加一张"未覆盖 P2 + 归属（本批/延后/不修）"表，否则"整改完成"无法与台账对齐。

---

## 7 复核方法与覆盖率

### 方法

1. 逐行读 `R20-remediation-plan.md`（143 行）与 `LEAD-VERIFICATION.md`，提取每条的方案原文与 file:line 断言。
2. 对每条**打开源码核对**（`Get-Content` 带行号切片 + 递归 `Select-String`），以实读行号为准；方案行号漂移处标注。
3. 对"新增参数/改签名"类修法，**grep 全部调用点**（含 `tests/`），判断编译影响。
4. 对"移动/交换顺序"类修法，读**前后文与注释**，判断是否破坏既有不变量（注释里的设计意图是重要证据）。
5. 对门禁类断言，核对台账数字与测试基础设施是否存在同类范式。

**工具教训（供后续复核者）**：PowerShell 的 `Select-String -Path 'src\DeskBox\**\*.cs'` 里 `**` 只等价单层通配，**搜不到 `Controls\WidgetContents\` 这类二级目录**。正确写法是先 `Get-ChildItem -Recurse -File -Filter *.cs src,tests` 再管道给 `Select-String`。本轮曾因这个伪影得出"`NotifyXamlDropResult` 零调用方"的错误结论，递归重查后纠正为 `FileSurfaceContent.xaml.cs:3424`。

### 覆盖率

| 批次 | 条数 | 本轮独立核对源码 | 未复核 |
| --- | --- | --- | --- |
| B1 | 7 | **7**（S1-01/02/03/04、S3-03、S10-01、S10-02） | 0 |
| B2 | 7 | 4（S2-02、S4-01、S7-05、S7-06） | S2-01（沿用 LEAD §6）、S2-04、S6-16 |
| B3 | 6 | 3（S5-01、S5-02、S9-03） | S2-03、S2-05、S6-07 |
| B4 | 10 | 3（S6-02、S6-06、S4-04） | S6-03/04/05、S4-02/03/05/06 |
| B5 | 5 | 2（S8-01、S8-05） | S8-02/03/06 |
| B6 | 2 | **2**（S9-01、S9-02） | 0 |
| 合计 | 37 | **21（57%）** | 15 + 1（沿用 LEAD） |

**用户点名的 21 项 100% 覆盖**（B1 全 7 条 + B2 的 S2-02/S4-01/S7-05/S7-06 + B3 的 S5-01/S5-02/S9-03 + B4 的 S6-02/S6-06/S4-04 + B5 的 S8-01/S8-05 + B6 两条）。

**未覆盖的 15 条**：本轮只做了方案文本与台账的一致性检查，**未打开源码**。它们当中若也有"改签名/移顺序"类修法，同样可能有阻断项——这是本报告的已知盲区，建议补一轮聚焦复核（尤其 `S4-02/03/05` 与 `S6-03/04/05`，它们都在 B4，而 B4 已经是阻断最密集的一批）。

**无法静态判定的项**：

| 项 | 需要的证据 |
| --- | --- |
| S4-04 拆分是否破坏通知链 | `TodoWidgetViewModel.InitializeAsync` 的实现（是否重置详情页/筛选）；以及 `WaitForTodoReminderSurfaceCommitAsync` 的语义 |
| §4 门禁 `--offline` 是否可跑 | 目标机的 cargo registry 缓存状态 |
| S6-06 5s 超时是否够 | AOT 冒烟里 `UpdateNotesAsync` 的实际耗时（需运行冒烟脚本采样） |
| §1 music_volume.rs 的 703 行条目 | 该文件的 S9 报告明细 |

---

## 8 结论

1. **方案的分批与取舍方向正确，但不能按当前文本执行。** B1–B6 的组织方式、§1 的"记录不修"、§4 的"新增契约测试 + 基线不增失败"都是合理框架；问题集中在**具体修法的落地细节**——这正是 R19 复核发现的同一类问题（10 条阻断里 4 条是方案自己的编译/契约错误），本轮 10 条阻断里有 **3 条是编译/契约错误**（S4-01、S9-02、S10-01）、**4 条是"修错对象/修法无效"**（S7-06、S8-01、S1-02 前半、S10-02 服务侧）、**3 条是"照做会破坏既有不变量"**（S5-02、S7-05、S6-06）。

2. **必须先修的 10 条阻断**：S1-02、S4-01、S10-01、S10-02、S7-05、S7-06、S6-06、S8-01、S5-02、S9-02。建议按"数据安全（S1-02、S7-05）→ 编译/契约（S4-01、S9-02、S10-01、S10-02）→ 不变量（S5-02、S6-06、S8-01、S7-06）"的顺序改方案，改完再开工。

3. **三项结构性工作要在开工前完成**：
   - 台账回写：`R20-S6-01` 仍是 P1、round-20 标题仍写"S9/S10 待补"；
   - 覆盖表：§0 补"未覆盖 9 条 P2 + 归属"，并把 S1-06 显式立项；
   - 门禁：补 AOT 冒烟脚本，否则 S6-06 这类改动会"测试全绿、冒烟才炸"。

4. **工作区已与方案 v1 脱节**：S9-01 已修未提交、S8-01 现状已是"前后各一次归一"、S7-06 的回零已存在。开工前必须 `git diff` 对一遍，否则会出现重复劳动或覆盖他人改动。

5. **§1 的不修决定基本合理**，但 C-3 必须补"诊断计数"作为不修的代价，`ResilientJsonStore` 的"12 个 store"要改成 8 个，天气要补进 B2。**有两条"应修而未列"**：`R20-S3-02`、`R20-S7-01`。

6. **建议的下一步**：修订方案 v2（补 10 条阻断的正确修法）→ 再一轮聚焦复核（覆盖本报告 §7 的 15 条未复核项，优先 B4）→ 开工。
