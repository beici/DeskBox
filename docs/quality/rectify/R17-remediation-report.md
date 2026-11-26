# R17 整改批执行报告（W1 + W2）

- 代码基线：`wip/fix-bug` @ `61213206` + 工作树未提交改动（审查对象同源）
- 执行时间：2026-10-27 04:31 → 05:20（本地）
- 方案：`docs/quality/rectify/R17-remediation-plan.md`（v2，含独立复核处置）
- 独立方案复核：`docs/quality/rectify/R17-remediation-plan-review.md`（NO-GO → 逐项处置后转 GO）
- 审查总报告：`docs/quality/rounds/round-17/总报告-全量代码缺陷审查.md`

## 0. 结论

本轮整改批（W1 + W2）**已完成并可交付**，四项门禁结果：

| 门禁 | 结果 | 证据 |
| --- | --- | --- |
| 构建 | **0 错误 / 20 警告**（全为存量） | `DeskBox.dll` 14,234,624 B，写入 `2026-10-27 04:54:27`，晚于构建开始 |
| 静态门禁 | **PASS（0 项失败）** | `async void 257 = 基线 257`、`empty catch 113 < 基线 116`、契约重放新增失联 0 |
| 定向回归 | **9/9 通过** | `ScreenshotAnnotationRasterizerTests`，含新增用例 |
| 全量回归 | **6202 通过 / 11 失败 / 1 跳过 / 6214** | 11 条失败逐条分类为**环境**（10）与**存量 WIP 契约漂移**（1），均与本轮改动无因果关系（§3.2） |

已修复：DEF-133（P1）、DEF-134（P3）、DEF-135（P2）、DEF-151（P2）。
按复核结论撤出：DEF-152（P2，需与 DEF-150 合并为「门禁有效性」议题，Round-18 立项）。

**启动验证**：已实际启动仓库 Debug 产物两次，进程可启动、服务初始化与本地备份快照均正常，但本宿主会话的 Explorer 运行在 High 完整性、而宿主启动的子进程被降为 Low 完整性 → `Shell_NotifyIcon` 恒被 UIPI 拒绝 → 启动生命线判定失败（详见 §4）。属**环境限制**，非本轮改动引入；运行期冒烟需在用户正常桌面会话补做。

## 1. 变更清单

### 1.1 DEF-133（P1）文本标注导出成实心块

- `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`
  - `:1245-1252` 覆盖度提取由 `coverage[i] = green > blue ? green : blue;` 改为 `coverage[i] = buffer[offset + 1];`（只取绿通道），并加 3 行注释说明「red/blue 在哨兵与字形色里都是 255，不携带覆盖信息」。
  - `:1116-1127` 类级 `<remarks>` 删掉自相矛盾的「green (and blue) channel is exactly 255 * coverage」，改为只陈述 green。
- `tests/DeskBox.Tests/ScreenshotAnnotationRasterizerTests.cs`
  - 新增 `Render_TextPaintsGlyphCoverageInsteadOfAFilledBox`：120×60 白底帧 + 黑色 "HH"（fontSize 18，scale 1.0），求非纯白像素的紧包围盒，断言
    - `right >= left && bottom >= top`（确实画了东西）；
    - `whiteInside > 0`（笔画之间仍能看到背景；缺陷实现下整块被填充 → 0）；
    - `darkInside * 2 < area`（字形覆盖 < 50%；实心块为 100%）。
  - 断言不依赖字体度量与具体字形宽度，只依赖「文字不是实心矩形」这一行为契约。

### 1.2 DEF-134（P3）退出前置段在 `try` 之外

- `src/DeskBox/App.xaml.cs` `ShutdownApplicationAsync()`
  - `MarkCleanExit()` 与 `ArmShutdownExitBackstop(150s)` 移入 `try`（`:6724-6744`），并补注释说明「本方法由 fire-and-forget 事件处理器调用，异常逃逸会被 `OnUnhandledException` 吞掉，整个 teardown 永不执行」。
  - 独立复核确认 `StartupSessionLedger.TryWrite` 自身全吞不抛，故该项只剩 OOM 触发面，定级 P3；本次仍做两行加固。

### 1.3 DEF-135（P2）关闭序列提前释放单实例互斥体

- `src/DeskBox/App.xaml.cs` `ShutdownCoreAsync()`
  - 删除末尾 `ShutdownStep.Sync("single-instance", …)`（原 `:6975-6981`），`log-drain` 成为最后一步（`:6979-6983` 注释说明互斥体由 `ShutdownApplicationAsync` 的 finally 在全部步骤之后释放）。
  - **释放块位置不动**：v1 曾计划后移、复核建议前移（C10），两者都不采纳——释放块整体位于 `try { … } catch (Exception ex) { Log(…) }` 内（`App.xaml.cs:6756-6783`），异常不可能逃逸，前移无收益；后移则会破坏「无条件退出」语义。
- 契约测试不受影响：`tests/DeskBox.Tests/StartupResilienceContractTests.cs:232-267` 的切片不含被删步骤，且其断言（`await ShutdownCoreAsync();`、`if (dependentTeardownCompleted)`、`ReleaseMutex`、`ArmShutdownExitBackstop(`、`Exit();`）全部继续成立。
- 文档同步：`docs/architecture/architecture-optimization-progress-20260922.md:527` 与 `:1866` 中「正常路径由 `single-instance` 步执行并置空」已改为「唯一释放点：`single-instance` 步已移除，改由本 finally 在完整清理返回后释放并置空……」。

### 1.4 DEF-151（P2）门禁 FAIL + 基线可在红灯态被刷写

- `src/DeskBox/Views/SettingsWindow.Maintenance.cs:399`
  - `private async void OpenBackupFolderButton_Click` → `private void`，方法体改为 `_ = RunGuardedAsync("open-backup-folder", async () => { …原 try/catch 整体… });`（仓内既有范式，见 `DesktopOrganizationSettingsSection.xaml.cs:736/744/823/831`）。
  - 语义不变：内层 try/catch 仍负责 `ShowInfoDialogAsync` 用户提示，外层 `RunGuardedAsync` 负责兜底日志。
- 三处新增空 catch 补「为什么可以吞」的注释（不改控制流）：
  - `src/DeskBox/Services/SettingsService.cs:1088`（`catch (IOException)`，临时文件清理 best-effort）；
  - `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1661`（窗口树拆除时 `Hide()` 可能失败）；
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:3005`（DimDiag 诊断探针不得干扰选择路径）。
- `scripts/quality/static_gate.py`（`main()` 尾部）
  - `--update-baseline` 加门闩：`blocking = [f for f in failures if not f.startswith("contract-replay:")]`，非空即拒绝写基线并打印原因；`new_misses` 非空且未传 `--accept-new-misses` 同样拒绝；写基线时剔除运行态 `failures` 键（`save_baseline({k: v for k, v in report.items() if k != "failures"})`）；`--json` 输出目录自动 `os.makedirs(..., exist_ok=True)`。
- `scripts/quality/static-baseline.json`
  - 删除尾部死键 `"failures": ["async void 257 > 基线 254"]`（原 `:899-901`）。该键从未被 `load_baseline()` 读取，CI 只跑裸脚本（`.github/workflows/ci.yml:55-57`），无消费者。

## 2. 未做项与理由

| 项 | 处置 | 理由 |
| --- | --- | --- |
| DEF-152（回退分支 `tests/` 排除失效） | **撤出本轮**，Round-18 立项 | 修好 `:296` 后 `contract_misses` 15→110（自指断言 + `_FALLBACK_EXTS` 缺 `.h` 的假失联 + 待核验真实失联），门禁必红；需先补扩展集、再分类、再扩基线 |
| DEF-150（`DoesNotContain` 未接线） | 不做 | 接线会让切片作用域假阳性立即 FAIL，需结构性改造；与 DEF-152 同批处理 |
| 下调 `empty_catch_count` 基线 | 不做 | 跨轮 245→116 的口径差异尚未解释，下调等于把未知差额固化为合法松弛；保留 116 作为已知 slack |
| 抬 `async_void_count` 基线到 258 | 不做 | 抬基线会让棘轮永久失去对该位点的约束；改 `void` 即回到 257 |

## 3. 验证证据

### 3.1 DEF-133 双向证明（红 → 绿）

1. 修复版：`dotnet test --filter "FullyQualifiedName~ScreenshotAnnotationRasterizerTests"` → **9/9 通过**。
2. 临时把覆盖度改回 `green > blue ? green : blue` 后单跑新用例 → **失败**，消息 `the text box must keep background pixels between the glyph strokes`（`ScreenshotAnnotationRasterizerTests.cs:287`）。
3. 恢复修复版，复跑 → 9/9 通过。

即：该用例在缺陷实现上必红、在修复实现上必绿，具备回归价值。

### 3.2 全量回归（6214 条）与 11 条失败分类

首次运行（默认 `%TEMP%`）出现 **1614 失败 / 4599 通过**，错误统一为：

```
System.UnauthorizedAccessException : Access to the path
'C:\Users\scrip\AppData\Local\Temp\DeskBox.Tests\<guid>\settings' is denied.
  at DeskBox.Tests.SettingsServiceTests..ctor()
```

把测试进程的 `TEMP`/`TMP` 指向仓库内目录（`.tmp-test\temp`）后重跑：

```
失败: 11，通过: 6202，已跳过: 1，总计: 6214，持续时间: 3 m 36 s
```

**结论：1614 条是环境问题（该沙箱对 `%TEMP%\DeskBox.Tests` 的写入被拒），不是代码回归。**

剩余 11 条逐条分类（日志 `.tmp-test/full-test-run3.log`）：

| 用例 | 失败信息 | 分类 |
| --- | --- | --- |
| `DesktopOrganizationTests.Transaction_*`（5 条） | `UnauthorizedAccessException` 写 `C:\Users\scrip\AppData\Local\DeskBox\data\desktop-organization-recovery.json.<guid>.tmp` | **环境**：测试直写真实 `%LOCALAPPDATA%\DeskBox`，沙箱拒绝 |
| `StartupRegistryAccessTests.DeferredAccessReadsAndRemovesTheSameUsersEntry` | `UnauthorizedAccessException` 创建 `HKEY_CURRENT_USER\Software\DeskBox.Tests\...` | **环境**：沙箱拒绝注册表写入 |
| `FileDragSafetyTests.ErroneousMoveCompletion_KeepsStorageItemsFallbackSources` | WinRT「该项目没有位于应用程序可以访问的位置」 | **环境**：打包上下文缺失 |
| `QuickCaptureServiceTests.GetOrCreateImageThumbnailPathAsync_*`（2 条）、`AddRecentClipboardImageAsync_PersistsImageAndReadyThumbnail` | 缩略图路径为 null（`Assert.False(string.IsNullOrWhiteSpace(...))` 失败） | **环境**：Shell 缩略图通道在无桌面会话下不可用 |
| `ModuleBoundaryContractTests.PlatformInterop_StaysInsideThePlatformDomain` | `New P/Invoke belongs in Platform: NEW src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs: 12` | **存量 WIP 契约漂移**（见 §5.1），非本轮引入 |

判定依据：
- 上述 11 条涉及的文件（`DesktopOrganizationTransaction`、`QuickCaptureService`、`StartupRegistryAccess`、`ModuleBoundaryContractTests`）与本轮改动的 5 个文件（`ScreenshotAnnotationRasterizer.cs`、`ScreenshotAnnotationRasterizerTests.cs`、`App.xaml.cs`、`SettingsWindow.Maintenance.cs`、`static_gate.py` / `static-baseline.json`）无调用关系；
- `PlatformInteropExpectedViolations` 清单（`tests/DeskBox.Tests/ModuleBoundaryContractTests.cs:463-484`）不含 `ScreenshotAnnotationRasterizer.cs`，而该文件是**未跟踪的新文件**，其 12 个 `[DllImport]` 来自截图功能本身，本轮只改了注释与一处覆盖度表达式。

### 3.3 构建

```
dotnet restore .\DeskBox.sln -p:Platform=x64                                  → exit 0
dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug --no-restore -p:Platform=x64
                                                                              → 0 错误 / 20 警告（130s）
```

产物：`src\DeskBox\bin\x64\Debug\net10.0-windows10.0.22621.0\DeskBox.dll`（14,234,624 B，`2026-10-27 04:54:27`）。

> 注意：`-p:Platform=x64` 会把输出放到 `bin\x64\Debug\...`；AGENTS.md 记的 `bin\Debug\...` 是**不带 Platform** 的旧产物（时间戳 2026-10-25），不能用作本轮构建证据。

### 3.4 静态门禁（前后对比）

| 指标 | 整改前 | 整改后 | 基线 |
| --- | --- | --- | --- |
| `async void` | 258 ✗ | **257** ✓ | 257 |
| 空 catch | 117 ✗ | **113** ✓ | 116 |
| 同步等待 | 193 | 193 | 193 |
| 反射 | 3 | 3 | 3 |
| 剪贴板 SetContent / MarkWrite / 未配对 | 12 / 18 / 0 | 12 / 18 / 0 | — |
| 契约重放 命中 / 失联 / 新增 | 5837 / 15 / 0 | 5837 / 15 / 0 | — |
| `DoesNotContain` 全仓命中 | 870（观察项） | 870（观察项） | — |

命令：

```powershell
$env:PYTHONIOENCODING='utf-8'
C:\Python314\python.exe scripts/quality/static_gate.py --json .tmp-test\static-gate-r17-after.json
```

> 陷阱记录：`check_async_void()` 是**字面量计数**（连注释一起数），新写注释里出现 `async void` 会把 257 顶回 258。整改过程中真实踩到一次，最终把注释改为「fire-and-forget event handler」后归零。

## 4. 启动验证：已尝试，被宿主环境阻断（非代码问题）

本轮**实际启动了仓库 Debug 产物**并取到了进程与日志证据，结论是「进程可启动、初始化可完成，但托盘/窗口生命线在本宿主环境必然失败」，因此不能作为通过证据，也不构成回归证据。

### 4.1 首次启动（生产数据根）

- 命令：`$env:DESKBOX_DEV_DATA_ROOT='E:\DeskBox\.tmp-test\devroot-r17'` 后启动 `src\DeskBox\bin\x64\Debug\net10.0-windows10.0.22621.0\DeskBox.exe`。
- 结果：进程存活（PID 28360，`MainWindowTitle=DeskBox`），日志 `E:\DeskBox\.tmp-test\devroot-r17\DeskBox.log` 记录到 `App() constructor start` → `OnLaunched start` → 服务初始化 → `[DataBackup] Created automatic snapshot …`（本地备份正常）→ `[DisplayAreaWatcher] Started`，**未出现任何与本轮改动相关的异常**。
- 但同日志出现环境阻断（三条互相印证）：
  1. `[Tray] Tray registration is blocked by User Interface Privilege Isolation (shell=0x3000 thisProcess=0x1000)` —— 本会话 Explorer 运行在 High 完整性，而由本宿主启动的子进程被降为 Low 完整性，`Shell_NotifyIcon` 恒返回 `ERROR_ACCESS_DENIED`；
  2. `[Startup] Fatal: no usable tray or widget surface was created` —— 托盘不可用后启动生命线判定失败；
  3. 日志中 `RegisterHotKey failed gesture=F7 error=1409`（`ERROR_HOTKEY_ALREADY_REGISTERED`）—— 用户正在运行的 `E:\DeskBox-dev\app5\DeskBox.exe`（PID 39108）已占用全局热键。
- 该环境与仓库既有约定冲突：`src/DeskBox/Services/DeskBoxDataPathService.cs:32-35` 在 DEBUG 下由 `DESKBOX_DEV_DATA_ROOT` 派生独立 `InstanceScope`，本可绕开用户实例的单实例锁（本轮正是这样做的），但无法绕开 UIPI 对托盘的限制。

### 4.2 关闭序列探针（`DESKBOX_DEV_SHUTDOWN_PROBE`）

- 尝试用仓库内置探针（`App.xaml.cs:1848-1857`，数据根需含 `architecture-shutdown-ownership-20260925`）触发真实 `ShutdownApplicationAsync()`，以在运行期验证 DEF-134/DEF-135。
- 结果：进程在 `[Startup] Fatal: no usable tray or widget surface was created` 后进入失败收尾并以退出码 1 结束，**未到达 `[ShutdownProbe] Starting stage=…`**（该探针位于 `OnLaunched` 成功路径末尾），因此关闭序列未能被运行期触发。
- 结论：DEF-134/DEF-135 的运行期证据在本宿主环境不可得；其正确性由 `StartupResilienceContractTests`（契约切片）与代码审阅承担，**建议在用户正常桌面会话中按 §7 第 5 步补一次启动/退出冒烟**。

### 4.3 未做的事

- 未杀用户正在运行的 `E:\DeskBox-dev\app5\DeskBox.exe`（PID 39108，非本仓库路径，AGENTS.md 不要求停止）。
- 未改注册表、未改用户数据根：两次启动都指向 `.tmp-test/` 下的临时数据根，验证后进程已退出。

## 5. 本轮新发现（不在 W1/W2 范围，建议 Round-18 立项）

### 5.1 DEF-189（P2）截图栅格化器把 12 个 P/Invoke 写在 `Controls/`，越过 Platform 域

- `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs:1337-1400` 自行声明 `CreateCompatibleDC`、`DeleteDC`、`CreateDIBSection`、`SelectObject`、`DeleteObject`、`GdiFlush`、`SetBkMode`、`SetBkColor`、`SetTextColor`、`CreateFontW`、`TextOutW`、`GetTextExtentPoint32W`，其中多个已存在于 `src/DeskBox/Platform/Win32Helper.ScreenCapture.cs`。
- 后果：`ModuleBoundaryContractTests.PlatformInterop_StaysInsideThePlatformDomain` 持续红灯（CI 会拦），且 GDI 句柄所有权/释放配对分散到两个域。
- 两种修法（需用户决策，本轮不动）：
  1. **根修**：把 12 个声明迁入 `Platform/Win32Helper.Text.cs`（或扩展 `Win32Helper.ScreenCapture.cs`），栅格化器只调用 `Win32Helper.*`；成本约 1 个文件 + 调用点改写，收益是边界恢复、句柄配对集中。
  2. **浅修**：在 `ModuleBoundaryContractTests.cs:463-484` 清单登记 `["src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs"] = 12`；成本 1 行，但把越界固化为「合法例外」。

### 5.2 测试非密闭（环境依赖）

- `DesktopOrganizationTests` 直写真实 `%LOCALAPPDATA%\DeskBox\data`；`StartupRegistryAccessTests` 直写 `HKCU\Software\DeskBox.Tests`；`QuickCaptureServiceTests` 依赖 Shell 缩略图通道。三者在本沙箱下必红，说明测试套件对「真实用户目录 + 桌面会话」有硬依赖。建议 Round-18 评估：这些用例是否需要显式环境守卫（`Skip` 或注入可重定向根）。

### 5.3 门禁域过滤用子串前缀

- `static_gate.py:248` 用 `file_path.startswith(SRC)`，`SRC = ROOT/src/DeskBox` 会把 `src/DeskBox.Updater/` 也算进 `src/DeskBox` 域（3 处空 catch 因此计入）。独立复核按 `src/DeskBox/` 统计得 114，与门禁 117 的差额即来源于此。修正会改变基线口径，需与 DEF-152 同批处理。

## 6. 回滚

备份：`.tmp-test/backup-r17/`（9 个文件，命名把路径分隔符替换为 `__`），SHA256 前 16 位记录在方案 §7。回滚步骤：

1. 逐文件 `Copy-Item .tmp-test\backup-r17\<mangled> <repo-relative-path> -Force`；
2. 重跑 `static_gate.py` 确认回到「FAIL 2 项」的初始状态；
3. 重跑 `dotnet build`（同 §3.3 命令）确认可编译。

不使用 `git checkout --`：目标文件多为未提交改动或未跟踪文件，`git checkout` 会破坏用户工作树。

## 7. 复核命令

```powershell
# 1) 门禁
$env:PYTHONIOENCODING='utf-8'
C:\Python314\python.exe scripts/quality/static_gate.py --json .tmp-test\static-gate-r17-after.json

# 2) 构建
$env:DOTNET_ROOT='C:\Users\scrip\.dotnet'; $env:DOTNET_MULTILEVEL_LOOKUP='0'
& 'C:\Users\scrip\.dotnet\dotnet.exe' build .\src\DeskBox\DeskBox.csproj --configuration Debug --no-restore -p:Platform=x64

# 3) 定向回归（含 DEF-133 新用例）
& 'C:\Users\scrip\.dotnet\dotnet.exe' test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore --verbosity:minimal -p:Platform=x64 --filter "FullyQualifiedName~ScreenshotAnnotationRasterizerTests"

# 4) 全量回归（沙箱内必须重定向 TEMP，否则 1614 条环境红）
New-Item -ItemType Directory -Force .tmp-test\temp | Out-Null
$env:TEMP=(Resolve-Path .tmp-test\temp).Path; $env:TMP=$env:TEMP
& 'C:\Users\scrip\.dotnet\dotnet.exe' test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore --no-build --verbosity:minimal -p:Platform=x64
```
