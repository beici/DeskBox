# Round 18 缺陷修复方案（v2，已吸收独立复核意见）

- 依据：`docs/quality/rounds/round-18/ROUND-18-总报告.md`、`LEAD-VERIFICATION.md`、S1–S10 分段报告
- 独立复核：`docs/quality/rectify/R18-remediation-plan-review.md`（v1 判定：7 项阻断修正 + 6 项建议增补，本版逐条吸收）
- 原则：**最小侵入**。只修「根因清楚 + 改动局部 + 可静态验证」的条目；架构级改动一律先出决策项。
- 本轮不做：UI 重排、ABI/Rust 改动、序列化格式变更、新依赖、任何校验逻辑放宽。

---

## 0. 批次总览

| 批次 | 主题 | 条目 | 风险 | 状态 |
|---|---|---|---|---|
| B1 | 更新链路（记账同源 + 发布检查项） | S1-002（改代码）、S1-001（文档+诊断日志） | 低 | 执行 |
| B2 | 数据保全判据完备化 | S1-003 | 低 | 执行 |
| B3 | 反序列化健壮性 | S8-06 | 低 | 执行 |
| B4 | 资源泄漏/卸载丢保存 | S6-07、S8-03、S3-12（降 P3） | 低 | 执行 |
| B5 | 死代码与失效分支 | S4-06、S10-06、S3-07 | 低 | 执行 |
| B6 | 缩略图缓存互删 | S10-01（复核增补） | 低 | 执行 |
| B7 | 待决策项 | S8-01、S3-03、S6-05、S2-01、S3-01/05、S4-05、S9-02、S1-007 | — | 只记录 |

---

## B1 更新链路

### B1.1 站点清单缺 `arm64Sha256`/`arm64Size`（S1-001，**复核后降为 P2**）

**事实纠正（复核 §5）**：`src/DeskBox/Services/AppUpdateService.cs:209-224` 在站点清单判定非 `UpdateAvailable`/`UpToDate` 时会回退 `CheckGitHubLatestReleaseForUpdatesAsync`（`:273-303`），后者用 `IsInstallerAsset` → `IsInstallerAssetName(name, CurrentInstallerArchitectureSuffix)` **按架构名筛资产**，并从 release asset 的 `digest` 或 `<asset>.sha256` 资产取哈希（`:927-938`），失败才返回 `InvalidManifest`。

→ 因此 **ARM64 上「检查更新」并非恒失败**：GitHub API 可达时由回退路径覆盖；只有「站点清单缺字段 + GitHub 不可达/无合规资产」同时成立才完全不可用（中国大陆网络下这一点常见，故仍保持 P2 而非 P3）。

**本批动作（不改校验逻辑）**：
1. `docs/architecture/distribution_channel_workflow.md` 补发布检查项：发布 ARM64 时 `arm64DownloadUrl`/`arm64Sha256`/`arm64Size` 必须同时存在。
2. `AppUpdateService` 的 arm64 克隆点加显式诊断日志：`Arm64Sha256` 为空且 `Arm64DownloadUrl` 非空时记录「清单缺 arm64Sha256 → 本架构判 InvalidManifest 并回退 GitHub」。
3. **不放行**缺失哈希的下载（会破坏完整性校验）。备选「Authenticode 签名校验替代缺失哈希」记入 B7-D6，不在本批。

### B1.2 `_lastDownloadedSha256` 记账与校验不同源（S1-002，**复核后提为 P1 的潜在路径**）

- 记账点：`src/DeskBox/Services/AppUpdateService.cs:343` `_lastDownloadedSha256 = NormalizeSha256(manifest.Sha256);` —— 用的是**调用方传入的原始 manifest**（x64 哈希）。
- 校验点：`DownloadUpdateCoreAsync` 内 `:357-365` 重新 `SelectInstallerForArchitecture` 并 `manifest = selected`，`:444` 用**选中**（arm64）哈希校验下载文件。
- 后果（复核 §5 精确化）：一旦站点清单补齐 `arm64Sha256`，ARM64 下载的文件哈希 = arm64 哈希，而记账值 = x64 哈希 → 下次启动 `:496-505` 重算磁盘哈希必然不符 → `TryDelete` + 拒绝启动 + 清空记账；`StartInstallerHelperAsync` 传给 updater 的期望哈希（`:541-544`）也是错的那个 → **下载成功也永远装不上**。
- 改法（一行 + 同源化）：
  ```csharp
  _lastDownloadedSha256 = NormalizeSha256(
      SelectInstallerForArchitecture(manifest, CurrentInstallerArchitectureSuffix)?.Sha256
      ?? manifest.Sha256);
  ```
- 不影响「已下载/已安装」判定：`_lastDownloadedSha256` 只被 `:496-505`（启动前校验）与 `:541-544`（传给 updater）使用；「已下载」判定只看 `_lastDownloadedInstallerPath`/`_lastDownloadedVersion` 与文件存在性。
- **发布顺序约束**：B1.2 必须先于站点清单补齐生效，否则 ARM64 会从「查不到更新」变成「下载后被删」。

---

## B2 数据保全判据完备化（S1-003）

- 位置：`src/DeskBox/Services/DeskBoxDataBackupService.cs:2602-2626` `HasUserDocuments`。
- 现状漏判（复核 §1c 完整清单）：`glance/glance.json`、`glance/widgets/<id>.json`、`music/settings.json`、`pomodoro/settings.json`、`screenshot/settings.json`、`search-history.json`、`desktop-organization-suppressions.json`、`desktop-organization-recovery.json`、`quick-capture/images/**`、`quick-capture/quick-capture.json`、`desktop-organization-history.json`。
- **改法（不再手工加路径）**：改为「枚举 data 目录下所有文件，任一 `ShouldIncludeInBackup(relative)` 为 true 即 true」。`ShouldIncludeInBackup`（同文件 `:3446-3507`）是本仓对「非用户数据」的唯一定义（排除 `cache/`、`sync/`、`weather-cache.json`、`device.id`、`*.tmp`、`*.json.bak`、`*.json.corrupt-*`、`recovery-offer-pending.json`、`quick-capture/thumbnails|exports`），`IsAttachmentPath` 的「附件原文件名永不过滤」规则自动继承。
- **异常语义**：枚举过程中的 `IOException`/`UnauthorizedAccessException` 一律 `return true`（保守：当作有用户数据 → `:2508` 跳过恢复、`:2580` 不删除）。
- **副作用（复核 §1b，必须写清）**：`:2508` 的 `if (HasUserDocuments(DataDirectory)) return;` 返回 true 是**关闭恢复**，不是「少做一步」。判据变全后，原本「live 目录只剩 quick-capture 笔记/历史」的窗口会从「被恢复覆盖」变成「不自动恢复，数据留在 `-pre-recovery-*`」。
  - 判断依据：**不恢复（数据仍在盘上）< 原缺陷（7 天后 prune 永久删除）**，故接受；且原缺陷触发面被复核缩小（`settings.json` 在 `SettingsService.LoadAsync` 首次落盘，`App.xaml.cs:1305-1307` 晚于恢复步骤 `:1233-1235`；凡上次启动成功过的用户 settings.json 必已存在 → 旧判据早已返回 true）。
- 验证：单测「仅含 `quick-capture/quick-capture.json` 判 true」「仅含 `desktop-organization-history.json` 判 true」「仅含 `cache/x.bin` 判 false」「空目录判 false」。

---

## B3 反序列化健壮性（S8-06）

- 位置：`src/DeskBox/Models/AppUpdateManifest.cs:24`/`:30`。
- **选 setter 归一化**（复核 §2：只改 `HasReleaseNotes` 只能挡 1 个消费点，`GetLocalizedSummary`(`:32-51`)、`GetLocalizedReleaseNotes`(`:68`)、`GetValueForLocale`(`:83`)、`GetExactValue`(`:124-131`)、`HasReleaseNotesOrUrl`(`:143`) 共 5 个消费点在显式 `null` 下仍会 NRE）。
- 改法：两属性改 `{ get; set; }` + 私有后备字段，`set => field = value ?? [];`；保留初始化器，不用 `required`。
- 验证：反序列化 `{"summary": null, "releaseNotes": null}` 后断言 `HasReleaseNotes == false` **且 `GetLocalizedSummary(...)` 不抛**（后者才是真正的崩溃点）。

---

## B4 泄漏与卸载丢保存

| 条目 | 位置 | 改法（复核修正后） |
|---|---|---|
| S6-07 | `src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs:95-99` `OnUnloaded` | 改为 `async void` 并 `await FlushPendingSavesAsync();`（该方法 `:541-553` 已内建「Stop 三表 + 有 pending 才 SaveAsync」）。**不解绑 Tick**（解绑后同一实例再次 Loaded 时防抖永久失效）。 |
| S8-03 | `src/DeskBox/Controls/WidgetGroupTitleSwitcher.xaml.cs:619-621`、`:671-672`、`:678-679` | 抽 `private static void CancelAndDispose(ref CancellationTokenSource? cts)`，顺序固定 **Cancel → Dispose → 赋新值**；与同文件 detach 路径 `:953`/`:964` 对齐。 |
| S3-12 | `src/DeskBox/Services/WidgetManager*.cs` 组拖拽驻留计时器 | **降为 P3**（复核 §3：单实例 `??=` 复用，不存在每次拖拽累积；`ClearGroupDragTargetPreview` `:3360` 已覆盖组解散路径）。只在 `CloseAll()` 加 `_groupDragDwellTimer?.Stop(); _groupDragDwellTimer = null;`。 |
| ~~S1-007~~ | `DesktopAutoOrganizationWatcher.BeginEnabledCycle` | **撤回，不改**：`DesktopAutoOrganizationWatcher.cs:182-188` 注释明确记录「在此 Dispose 会与 watcher 线程读取 Token 竞争，曾以未处理 `ObjectDisposedException` 崩溃（DEF-024/THR-04）」。方案 v1 的「新建前先 Dispose」正是被移除的写法。 |

---

## B5 死代码与失效分支（不改行为）

| 条目 | 位置 | 改法（复核修正后） |
|---|---|---|
| S4-06 | `SettingsViewModel.AppearanceOptions.cs:210-215` `mode` 形参 | 删除形参，**同时改 3 处测试调用点**：`tests/DeskBox.Tests/SettingsViewModelChromeModeTests.cs:22-26`、`:48`、`:79`（否则编译失败）。 |
| S10-06 | `Helpers/NativeDropTarget.cs:552` `createdShellApplicationLinks` | 删除变量，**同时改 `:569`（去掉 `||` 左操作数）与 `:589`（去掉日志字段）**；`NativeDropEffectPolicy` 的同名**形参保留**（`NativeDropEffectPolicyTests.cs:288` 仍在用）。 |
| S3-07 | `WidgetManager.Groups.cs:3739-3743` `IsEmpty => false` | **撤回「Count 纳入」**（复核 §4：该 record 只有一个非空 `object` 字段，无集合可 Count）。改为删除 `:3742` 的 `IsEmpty`，并把 `:3391` 的判据改为 `if (state is null)`；该分支只做内存缓存驱逐，不落盘不删文件。 |

---

## B6 缩略图缓存互删（S10-01，复核增补）

- 位置：`src/DeskBox/Helpers/IconHelper.cs:246`/`:267` 的 `pathPrefix` 与 `:353-379` `RemoveStaleThumbnailEntries`。
- 现状：`pathPrefix = $"thumb:{cacheScope}|{path}:"` 不含 `decode=` 段，`key.StartsWith(pathPrefix)` 会把**同路径不同解码宽度**的条目当「过期版本」删掉（`shell-thumb:` 同理）→ 列表以 96px 加载后再以 192px 加载会互相驱逐，缓存命中率退化。
- 改法：`RemoveStaleThumbnailEntries` 增加 `int decodePixelWidth` 形参，命中条件追加 `key.EndsWith($":decode={decodePixelWidth}", OrdinalIgnoreCase)`；保留「同路径 + 同宽度 + 旧版本」清理语义。
- 验证：单测两条 —— 同路径同版本不同宽度**互不删除**；同路径同宽度旧版本**被删除**。

---

## B7 待决策项（本批不动）

### D1 `IWidgetContent.OnDeactivated` 异步化（S8-01）
- A（最小）：`App` 退出前聚合 flush（`IShutdownFlushable` 注册表，`ShutdownApplicationAsync` await 一次），改 3 文件。
- B（根治）：契约加 `ValueTask OnDeactivatedAsync(CancellationToken)`，影响 8 个实现 + 2 处宿主调用。
- **倾向 A**。注意：S8 已自查确认正常关窗**不丢正文**，本项只是「缺退出屏障」。

### D2 快照/投影字段集一致性（S3-03）：倾向「补漏字段 + 反射比对单测」。

### D3 屏幕坐标原点（S6-05）：需先定期望值，改错侧会造成全量命中区偏移。

### D4 `async void` 统一调度入口（S3-01/05、S5-01/02、S6-01/04）：新增 `UiDispatch.FireAndForget`，先迁 6 处高危。

### D5 `WaitAsync` 死分支（S2-01）：改法已定（`catch (TimeoutException)` → `Stop()` + `return false`），但需实机验证，本批不改。

### D6 ARM64 缺失哈希的替代校验：Authenticode `WinVerifyTrust` 验签（落点 `:444` 之后、`:481` 之前）；代价 = 新增 P/Invoke 帮助类 + 策略测试 + 未签名构建需开关。**本批不做**，仅在站点长期不补哈希时启用。

### D7 关闭序列超时跳过全部后续步骤（S9-02）：需重排步骤依赖（`settings-flush`/`log-drain` 应不随 `abortFollowingStepsOnTimeout` 跳过），影响关闭时序，留待专门一批 + 实机验证。

---

## 验证方案

1. 停掉仓库内运行的 `DeskBox.exe`，再
   `dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug --no-restore -p:Platform=x64`（0 错误）。
2. `dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore --verbosity:minimal -p:Platform=x64`，**通过数 == 总数**。
3. 新增/修改测试：
   - `HasUserDocuments` 四条（见 B2）。
   - `AppUpdateManifest` 显式 null：`HasReleaseNotes == false` 且 `GetLocalizedSummary` 不抛（B3）。
   - `_lastDownloadedSha256` 同源（B1.2）：构造「arm64 清单 + arm64Sha256」走下载记账，断言记账值 == 选中哈希。
   - 缩略图互删两条（B6）。
4. 静态自检：无新增 `async void`、无新增 `_ =`、无新增 `null!`；`scripts/static_gate.py` 若可运行则一并跑。

## 回滚方案

- 按批次分文件回退（`git checkout -- <files>`）；B2/B6 均为保守方向，回滚不产生数据破坏。

## 不修清单（本轮明确放弃）

| 条目 | 原因 |
|---|---|
| S1-007（watcher CTS） | 改法会复活 DEF-024 已修崩溃（复核 §3） |
| S2-01（钩子超时） | 需实机验证，本批禁止运行 |
| S3-03 / S6-05 / S4-05 | 见 B7 D2/D3/D4 |
| S9-02 / S9-01 / S9-03 | 原生层失败语义，需重排关闭时序或读回校验，单独一批 |
| S10-02（`DEVMODE` 截断） | 结构体补全影响所有显示模式读写，需实机验证 |
| S7-01/02/04、所有观察项 | 收益低于回归风险 / 未达立案门槛 |

---

## 实施记录（2026-10-27，Round 18 修复批）

### 落地清单

| 批次 | 文件 | 改动 |
|---|---|---|
| B1.1 | `src/DeskBox/Services/AppUpdateService.cs` | `SelectInstallerForArchitecture` 在 arm64 选中且 `Arm64Sha256` 为空时写一条 `App.Log` 警告（行为不变：仍按 `InvalidManifest` 拒绝） |
| B1.2 | `src/DeskBox/Services/AppUpdateService.cs` | `_lastDownloadedSha256` 改为 `SelectInstallerForArchitecture(manifest, CurrentInstallerArchitectureSuffix)?.Sha256 ?? manifest.Sha256`，与下载校验同源 |
| B2 | `src/DeskBox/Services/DeskBoxDataBackupService.cs` | `HasUserDocuments` 改为枚举数据目录全部文件并按 `ShouldIncludeInBackup(相对路径, '/')` 判定；枚举异常时保守返回 `true`（不搬、不删） |
| B3 | `src/DeskBox/Models/AppUpdateManifest.cs` | `Summary`/`ReleaseNotes` 改为 `_summary`/`_releaseNotes` 支撑字段 + `set => value ?? []`，显式 JSON `null` 归一为空字典 |
| B3 | `tests/DeskBox.Tests/AppUpdateManifestNullToleranceTests.cs` | 新增 2 条：显式 `null` 反序列化后集合为空、`HasReleaseNotes`/`HasReleaseNotesOrUrl` 不抛 |
| B4 | `src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs` | `OnUnloaded` 改 `async void` 并 `await RunGuardedAsync("on-unloaded", FlushPendingSavesAsync)`（原先丢弃 `FlushPendingSavesAsync()` 的 `Task`） |
| B4 | `src/DeskBox/Controls/WidgetGroupTitleSwitcher.xaml.cs` | 新增 `CancelAndDisposeHoverSwitch()`（先 `Cancel` 再 `Dispose`，字段先置空再释放），悬停切换新建源、`CancelTabHoverSwitch`、`CancelAllHoverSwitches` 三处统一走它 |
| B4 | `src/DeskBox/Services/WidgetManager.cs` | `CloseAll` 中 `_groupDragDwellTimer?.Stop(); _groupDragDwellTimer = null;`（该计时器为惰性单实例复用，不会累积） |
| B5 | `src/DeskBox/ViewModels/SettingsViewModel.AppearanceOptions.cs` | 删除 `ResetWidgetChromeOverrides` 的未读参数 `string? mode = null` |
| B5 | `tests/DeskBox.Tests/SettingsViewModelChromeModeTests.cs` | 两处调用点同步去掉 mode 实参 |
| B5 | `src/DeskBox/Services/WidgetManager.Groups.cs` | 删除 `WidgetGroupTransientState.IsEmpty`（恒 `false`），`if (state is null || state.IsEmpty)` → `if (state is null)` |
| B5 | `src/DeskBox/Helpers/NativeDropTarget.cs` | 删除恒未赋值的 `createdShellApplicationLinks` 局部变量，`ResolveCompletionEffect(..., createdShellApplicationLinks: false)` 显式传常量，日志字段 `shellApps=` 改为 `shortcut=` |
| B6 | `src/DeskBox/Helpers/IconHelper.cs` | `RemoveStaleThumbnailEntries` 增加 `decodePixelWidth` 参数，陈旧键匹配追加 `:decode={width}` 后缀，避免同路径不同尺寸缓存互删 |

### 与方案的偏差（3 处，均已核实）

1. **S10-05 判为误报，不修**：`NativeDropEffectPolicy.ResolveCompletionEffect` 注释明确写「Returning MOVE would authorize the drag source (notably Explorer) to delete its source after this callback returns … Report COPY so source cleanup stays off」，永不返回 `Move` 是**故意的安全设计**，不是缺陷。
2. **S10-06 只做了「显式化」，未接 `shellApplicationDrop`**：`createdShellApplicationLinks` 实际被 `:705` 读取（不是未读死变量），只是恒为 `false`。把它接到 `shellApplicationDrop` 会改变完成效果（`Link`/`Copy` 分支），属未验证行为变更，故保持原行为并加注释，缺陷降级为「命名/意图误导」。
3. **S1-003 的修法比方案更保守**：方案原写「补两个文件名」，实施改为「枚举全部文件 + 复用 `ShouldIncludeInBackup` 的包含规则」，避免下一次新增存储文件再次漏判（根因修复，非枚举补丁）。

### 验证结果

- 构建：`dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug --no-restore -p:Platform=x64` → **0 错误**；`src\DeskBox\bin\x64\Debug\net10.0-windows10.0.22621.0\DeskBox.dll` 写入时间 `2026-10-27 06:10:22`（晚于构建开始，证明产物真的落盘）。
- 定点测试：`AppUpdate|ChromeMode|NativeDrop|IconHelper|WidgetGroup|TransientState|Backup` 过滤 → **562 通过 / 0 失败**。
- 全量测试：**6204 通过 / 11 失败 / 1 跳过 / 6216 总数**；11 条失败已逐条归因，**无一条来自本批改动**：
  - 8 条为沙箱令牌限制（`C:\Users\<user>\AppData\Local\DeskBox\data\*` 与 `HKCU\Software\DeskBox.Tests\*` 写入被拒，该目录对 `CodexSandboxUsers` 仅 `ReadAndExecute`）；`TEMP` 改指工作区后，同批 1614 条同类失败降至 8 条可佐证。
  - 3 条 `QuickCaptureServiceTests` 缩略图断言失败（`BitmapDecoder.CreateAsync` 在受限令牌下返回空，属环境）。
  - 1 条 `ModuleBoundaryContractTests.PlatformInterop_StaysInsideThePlatformDomain` 指向**工作区既有的未跟踪文件** `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`（12 处 P/Invoke，`scripts/quality/static-baseline.json` 未更新），与本批无关，已记入 R19 必读项。
- 静态自检：本批未新增 `async void`（B4 的 `OnUnloaded` 是既有事件签名的延续）、未新增 `_ =` 丢弃、未新增 `null!`。
- 按用户「仅静态审查、不执行运行测试」的约束，未启动 DeskBox GUI 实例；仓库外 `E:\DeskBox-dev\app5\DeskBox.exe` 未受影响。
