# S5 原生 / AOT / 应用生命周期 / 平台封装 / 构建契约与横切专项审查报告

- **审查 Agent**：S5（Native / AOT / 应用生命周期 / 平台封装 / 构建契约与横切面）
- **时间**：2026-10-27
- **基线**：工作树 HEAD `61213206`（`fix(review): §9 round-3 upgrades approved by the user`），工作树含未提交改动 215 文件（+9734 / −2064）
- **scope 清单**：`docs/quality/rounds/round-17/scope-S5.txt`，183 文件 / 63,791 非空行（物理行 70,062）
- **深读**：34 文件 / 约 12,000 行；**扫描**：183 文件 / 70,062 行（覆盖率 100%）
- **方法**：纯静态审查。禁止修改源码/配置、禁止运行 dotnet/cargo/脚本/应用；所有结论基于源码阅读、`git diff -w` 逐 hunk 核对、正则普查与调用链回读。

---

## 0 结论摘要

1. **本维度未发现 P0，也未发现 P1**。Rust 生产模块（ABI 2 / capability 511 / 十个导出）的 unsafe、句柄所有权、COM 配对、宽字符串与错误码映射经逐条核对未发现未定义行为；`panic = "abort"` 使「panic 跨 C ABI」在物理上不成立，导出函数体内可达 panic 的两处切片边界均已自证安全。头文件、`lib.rs`、C# 三处 ABI（结构体尺寸 96/112/80/104、字段顺序、导出名、capability 位）完全一致。
2. 最严重的一条（P2/确定）是**关闭序列的自相矛盾**：`ShutdownCoreAsync` 的 `single-instance` 步骤在托盘关闭、截图钉窗关闭、二次日志落盘与 `Exit()` **之前**就释放了单实例互斥体（`App.xaml.cs:6975-6981`），而 `finally` 里紧邻的注释（`6767-6774`）恰好论证了「提前释放会让新实例在本进程仍写盘时启动」。关闭期存在第二个实例抢锁的窗口。之所以判 P2 而非 P1：`settings-flush` 步骤在放锁之前已完成，窗口内只剩托盘/截图窗拆除与日志落盘，未找到数据丢失路径（详见 S5-01 的「为何不是 P1」）。
3. `ChildProcessJob` 的失败路径留下**粘性哨兵**：`SetInformationJobObject` 失败后既不关句柄也不复位，后续调用跳过配置直接把子进程挂进无 `KILL_ON_JOB_CLOSE` 的作业，并返回 `true`，孤儿保护静默失效且日志无痕（S5-03）。
4. 质量门禁是本次最集中的问题簇（3 条 P2）：`replay_contract_assertions()` 的 docstring 承诺 `DoesNotContain` 命中即硬失败，`main()` 只打印警告从不入 `failures`（S5-04）；基线文件里留着 `"failures": ["async void 257 > 基线 254"]`，证明基线是在门禁失败态下被重写的（S5-05）；计数依赖 `rg` 是否存在，而 CI 明确不安装 `rg`，同一份基线在不同机器上语义不同（S5-16）。
5. AOT 契约测试有**空过**样本：`Arm64NativeRuntimeGateTests` 在非 opt-in 环境直接 `return`，默认 x64 CI 上计为 passed（S5-06）；`DeskBox.Updater` 的 SHA256 二次校验在缺 `--installer-sha256` 时**完全跳过**（fail-open，S5-07）。
6. `ExitApplication` 是 `async void`，而 `MarkCleanExit()` 与 `ArmShutdownExitBackstop()` 位于 `try` **之外**（`App.xaml.cs:6726/6736`）；一次逃逸异常会被 `OnUnhandledException` 的 `e.Handled = true` 吞掉，导致「退出」请求静默失效。当前触发条件被 `StartupSessionLedger.TryWrite` 的内部 `catch` 挡住，故按 P3（潜在）记录（S5-02）。
7. 零售离线保证成立：`publish-aot-retail.ps1` 传 `PublishAot/DeskBoxRustNative/SelfContained=true` + `DeskBoxRetailBundle=true`，csproj 据此项目级置 `WindowsAppSDKSelfContained=true`，ISCC 恒带 `/DDeskBoxNativeAot=1 /DDeskBoxBundledRuntime=1`；13 个本地化文件的 3220 个键与占位符完全一致。

---

## 1 覆盖率与限制

### 1.1 深读清单（全读或大段读，34 文件）

| # | 文件 | 行数 | 读取范围 |
|---|---|---|---|
| 1 | `native/deskbox-native/src/lib.rs` | 3,075 | 1–1800（导出/校验/结构体），1801+ 为 `#[cfg(test)]` |
| 2 | `native/deskbox-native/src/com_scaffold.rs` | 170 | 全读 |
| 3 | `native/deskbox-native/src/quick_access.rs` | 495 | 全读 |
| 4 | `native/deskbox-native/src/recycle_bin.rs` | 265 | 全读 |
| 5 | `native/deskbox-native/src/shortcut.rs` | 901 | 全读 |
| 6 | `native/deskbox-native/src/music_volume.rs` | 703 | 全读 |
| 7 | `native/deskbox-native/src/explorer_shell_launch.rs` | 276 | 全读 |
| 8 | `native/deskbox-thumbnail-proxy/src/main.rs` | 2,882 | 清单解析 1369–1459、unsafe/panic 普查 102 处、`git diff -w` 全量 |
| 9 | `native/include/deskbox_native.h` | 528 | 1–60、160–170、495–528 |
| 10 | `native/README.md` | 294 | 1–30 + 全文关键字定位 |
| 11 | `src/DeskBox/App.xaml.cs` | 7,473 | 180–549、1161–1960、6660–7039、6718–6827、6955–7014 + 218 成员索引 |
| 12 | `src/DeskBox/Platform/UiDispatch.cs` | 570 | 全读 |
| 13 | `src/DeskBox/Platform/ChildProcessJob.cs` | 130 | 全读 |
| 14 | `src/DeskBox/Platform/Win32Helper.cs` | 3,627 | 3452–3531 + `git diff` 全量 |
| 15 | `src/DeskBox/Helpers/ShortcutNativeBackend.cs` | 1,220 | 1–660 |
| 16 | `src/DeskBox/Helpers/QuickAccessNativeBackend.cs` | 332 | 全读 |
| 17 | `src/DeskBox/Helpers/RecycleBinNativeBackend.cs` | 284 | 全读 |
| 18 | `src/DeskBox/Helpers/ExplorerQuickAccessHelper.cs` | 681 | 结构 + `git diff` 全量 |
| 19 | `src/DeskBox/Helpers/IconHelper.cs` | 2,986 | 缓存锁纪律普查（60 处访问点）+ 1429–1459 |
| 20 | `src/DeskBox/Helpers/NativeDropTarget.cs` | 2,382 | 2180–2299 + 指针/结构体普查 |
| 21 | `src/DeskBox/Helpers/ShellThumbnailProxy.cs` | 1,069 | `git diff` 全量 |
| 22 | `src/DeskBox/Helpers/ElevatedFileLauncher.cs` | 528 | `git diff` 全量 |
| 23 | `src/DeskBox.Updater/Program.cs` | 758 | 全读 |
| 24 | `scripts/quality/static_gate.py` | ~420 | 全读 |
| 25 | `scripts/quality/static-baseline.json` | — | 工作树 vs HEAD 全量对比 |
| 26 | `scripts/publish-aot-retail.ps1` | 571 | 255–334 + 全文关键字 |
| 27 | `scripts/publish-aot-audit.ps1` | 11k+ | `git diff` 全量 + 关键常量定位 |
| 28 | `installer/DeskBox.Uninstall.iss` | 974 | 700–830 + 路径常量全文 |
| 29 | `installer/DeskBox.iss` / `DeskBox.arm64.iss` | — | 产品身份/权限/输出名 |
| 30 | `.github/workflows/ci.yml` / `arm64-runtime.yml` | — | `git diff` 全量 |
| 31 | `tests/DeskBox.Tests/AotInteropShapeContractTests.cs` | 181 | 全读 |
| 32 | `tests/DeskBox.Tests/Arm64NativeRuntimeGateTests.cs` | 36 | 全读 |
| 33 | `tests/DeskBox.Tests/ShutdownSequenceTests.cs` + `StartupElevationGateTests.cs` + `NonAdminExecutionContractTests.cs` | 177 | 全读 |
| 34 | `src/DeskBox/DeskBox.csproj` | — | AOT 属性组 + Target 全量 |

### 1.2 扫描覆盖

- **行数普查**：183 文件 / 70,062 物理行（`scope-S5.txt` 的 63,791 为非空行口径）。
- **正则普查**（§2.1 要求的全类目）：`Marshal.GetLastWin32Error/GetLastPInvokeError`（39 命中，抽检 10 处核对调用时机，见 O-7）、`GCHandle/KeepAlive/GetFunctionPointerForDelegate/ReleaseComObject/CoInitialize*`（14）、`PtrToStructure/AllocHGlobal/stackalloc/Marshal.Copy`（14）、`CreateCompatibleDC/DeleteDC/SelectObject/DeleteObject`（34）、Rust `unwrap/expect/panic/transmute/from_raw`（102）、`.iss` 删除类 API（15）、`DllImport/LibraryImport`、`async void`、空 `catch`、`Task.Result/.Wait(`、定时器、静态可变状态。
- **契约比对**：`native/README.md` ↔ `lib.rs` ↔ `include/deskbox_native.h` ↔ 5 个 C# native backend 的结构体尺寸/字段序/导出名/capability 位；`AGENTS.md` ↔ `DeskBox.csproj` ↔ `publish-aot-retail.ps1` ↔ `build-stage-7c1-distribution.ps1`。
- **本地化**：13 个 `src/DeskBox/Strings/*.json` 逐文件键集与 `{0}` 类占位符比对（脚本只读，未改文件）：3220 键 × 13 文件，缺失/多余/占位符不一致 **0**。

### 1.3 未覆盖与限制

- `App.Aot*Smoke.cs`（27 个 / 约 6,000 行）只做了断言风格普查（`Failures++/throw` 计数），未逐文件深读；这些 partial 只在 `DESKBOX_AOT_SMOKE_HARNESS` 下编译，不进零售包。
- `App.Tray.cs`(1,745)、`App.DesktopOrganization*.cs`、`Helpers/ShellContextMenuProxy.cs`(908)、`Helpers/ShellNewMenuHelper.cs`、`Helpers/ShortcutHelper.cs`、`Platform/Win32Helper.ScreenCapture.cs` 只做了 diff/声明层核对——这些文件的调用方多在 `Services/**`（scope 外），缺陷根因若在其内按 §5 需标注。
- **静态审查的固有边界**：`SetInformationJobObject` 失败频率、`MarkCleanExit` 抛异常概率、`GlobalSize()==0` 的真实可达性均无法在纯静态条件下量化，相关条目置信度按 §1 分级标注。
- 未运行 `static_gate.py`、`publish-aot-*.ps1`、任何 `dotnet`/`cargo` 命令（用户明令禁止），因此「AOT 发布是否真的失败」只能以 csproj Target 的静态条件判定，不能以实测佐证。

---

## 2 缺陷清单

### S5-01 关闭序列在托盘/截图/日志尾部之前释放单实例互斥体（P2 / 确定）

- **类别**：应用生命周期 / 单实例并发
- **位置**：`src/DeskBox/App.xaml.cs:6975-6981`（释放点）、`src/DeskBox/App.xaml.cs:6767-6784`（自述不变量与其兜底释放）、`src/DeskBox/App.xaml.cs:6760-6819`（尾部）
- **代码证据**：

`ShutdownCoreAsync` 的步骤序列末尾（第 6973–6981 行）：

```csharp
ShutdownStep.Sync("service-container", () => Services.Dispose()),
ShutdownStep.Sync("log-drain", DrainLogQueue),
ShutdownStep.Sync("single-instance", () =>
{
    try { _singleInstanceMutex?.ReleaseMutex(); }
    catch (ApplicationException) { }
    _singleInstanceMutex?.Dispose();
    _singleInstanceMutex = null;
}));
```

`ShutdownApplicationAsync` 的 `finally`（第 6767–6784 行）：

```csharp
// The watchdog path guarantees process death within seconds;
// releasing the mutex there would open a window where a new
// instance starts while this process may still be writing.
// Let process death release it instead. The throw path
// finishes its writes before Exit(), so the manual release
// must remain unconditional there to never leave a pumping
// process holding the mutex.
if (dependentTeardownCompleted)
{
    try
    {
        try { _singleInstanceMutex?.ReleaseMutex(); }
        catch (ApplicationException) { }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }
    catch (Exception ex) { Log($"[Shutdown] Mutex release failed: {ex}"); }
}
try { DrainLogQueue(); }
finally
{
    ArmShutdownExitBackstop(TimeSpan.FromSeconds(dependentTeardownCompleted ? 5 : 3));
    ...
    Exit();
}
```

- **触发条件**：任意一次**正常**关闭（托盘菜单退出、`ShutdownForUpdateAsync`、`ShutdownForRestartAsync`、Store 重启）。`ShutdownCoreAsync` 顺序执行到 `single-instance` 步骤即释放互斥体，此时 `ShutdownCoreAsync` 尚未返回。
- **后果**：从 `App.xaml.cs:6977` 到进程真正死亡之间，单实例互斥体处于**无人持有**状态，而这段时间还在做：`_trayWindow?.Close()`（6760，触发托盘/WinUI 窗口拆除）、`ShutdownScreenshotServices()`（6762，遍历关闭所有截图钉窗）、`DrainLogQueue()`（6785，写盘）、`ArmShutdownExitBackstop`（6798）、`Exit()`（6819）。新的 `DeskBox.exe` 在此期间启动会 `createdNew == true`（`App.xaml.cs:332`），被当作主实例走完整启动流程（`BeginPrimaryLaunch()`、启动快照、`RecoverPendingCaseOnlyRenames`、`SweepStaleInstallerDirectories`），与仍在收尾的旧进程并发写同一批文件。用户可见表现：退出瞬间双击图标可能同时看到两个进程的托盘/窗口，或出现「刚退出又自动弹回」的错觉。
- **根因机制**：释放动作被**同时**写在两处——一处是步骤序列尾部（无条件执行），一处是 `finally` 的 `dependentTeardownCompleted` 守卫分支。后者是为此前「teardown 超时中止」路径保留的兜底，但前者把「正常路径」也提前释放了，使 6767–6773 的不变量注释失效；`finally` 里的 `_singleInstanceMutex` 在正常路径上已是 `null`，整段退化为 no-op。
- **为何不是 P1**：`settings-flush`（含 `FlushPendingSaveAsync` 与四个 store 的 `WaitForAllPendingPersists`）在步骤序列中位于 `single-instance` **之前**，因此放锁时设置已落盘；窗口内剩余的写操作只有 `DrainLogQueue()`（日志）与托盘/截图窗的拆除，两者都不构成「数据丢失」。新实例虽会重跑启动快照与恢复扫描，但这些动作幂等。故按「竞态偶发/状态不一致」判 P2 而非「数据丢失」判 P1。若将来有写盘步骤被移到 `single-instance` 之后，本条应立即升级为 P1。
- **修复方向**：删除 `single-instance` 步骤（或把它改成「仅记录」），让 `finally` 的守卫分支成为唯一释放点；`dependentTeardownCompleted == true` 时把释放放到 `DrainLogQueue()` **之后**、`ArmShutdownExitBackstop` 之前，保证「最后一次写盘」先于「放锁」。
- **关联**：S5-02（同一方法的 `try` 边界问题）；`tests/DeskBox.Tests/ShutdownSequenceTests.cs:52` 的 mock 序列以 `single-instance` 收尾，与生产顺序同构，因此现有测试无法发现该顺序缺陷。

### S5-02 退出请求的前置段在 try 之外，异常会让「退出」静默失效（P3 / 中）

- **类别**：应用生命周期 / 异常边界
- **位置**：`src/DeskBox/App.xaml.cs:6682`（`async void`）、`6722-6738`（前置段）、`6984-6998`（吞异常处理器）
- **代码证据**：

```csharp
private async void ExitApplication()          // 6682
{
    ...
    await ShutdownApplicationAsync();
}

private async Task ShutdownApplicationAsync()  // 6722
{
    // Recorded first so a death anywhere inside teardown still reads as
    // an intentional exit on the next launch (storm-guard semantics).
    _startupSessionLedger?.MarkCleanExit();    // 6726 —— 在 try 之外
    ArmShutdownExitBackstop(TimeSpan.FromSeconds(150));  // 6736 —— 在 try 之外
    bool dependentTeardownCompleted = true;
    try { dependentTeardownCompleted = await ShutdownCoreAsync(); }   // 6738
    catch (Exception ex) { Log($"[Shutdown] Teardown failed: {ex}"); }
    finally { ... }
}
```

```csharp
private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
{
    Log($"Unhandled exception: {e.Exception}");
    e.Handled = true;                           // 6989 —— 无条件吞
    if (!IsStartupLifelineEstablished) { FailStartup(...); }
}
```

- **触发条件**：`StartupSessionLedger.MarkCleanExit()` 抛异常（`startup-ledger.json` 所在目录不可写、磁盘满、AV 独占文件），或 `ArmShutdownExitBackstop` 内的 `new Thread(...)`/`Thread.Start()` 抛异常（进程已耗尽线程/内存时）。
- **当前可达性（为何判 P3 而非 P1）**：`MarkCleanExit()` → `StartupSessionLedger.TryWrite()`（`src/DeskBox/Services/StartupSessionLedger.cs:122-133`、`:155-164`）内部是 `try { File.WriteAllText(...) } catch (Exception ex) { 记日志 }`，**不会向外抛**；`ArmShutdownExitBackstop` 的 `new Thread` 只在 `OutOfMemoryException` 下抛。因此这条目前是**潜在**缺陷：`try` 边界与实际失败面之间存在缺口，一旦 `TryWrite` 改为 rethrow（例如为了在磁盘故障时提示用户），本条立即升级为 P1。同时 `ArmShutdownExitBackstop` 的 `Task.Run` 分支若在 `Environment.Exit(0)` 之前抛异常，也会落到同一缺口。
- **后果**：异常从 `async void` 逃逸 → 由 UI 线程 `DispatcherQueue` 重新抛出 → `OnUnhandledException` 置 `e.Handled = true` 吞掉 → **`ShutdownCoreAsync` 从未执行**：没有 `settings-flush`、没有 `Services.Dispose()`、没有 `Exit()`，也没有任何 backstop 被武装。用户点「退出」后应用继续运行（托盘还在），只有再点一次才可能成功；若 `MarkCleanExit` 持续失败（磁盘满），退出功能**完全失效**，只能杀进程——而杀进程会跳过 `FlushPendingSaveAsync`，把待落盘设置丢掉。
- **根因机制**：`async void` 的异常边界与「把不可失败的记账动作放在 `try` 之前」组合，恰好把失败点暴露在最没有保护的位置；同时全局处理器「无条件 `Handled = true`」让失败彻底无声（只有日志）。
- **修复方向**：`MarkCleanExit()` 与 `ArmShutdownExitBackstop()` 移入 `try`（或各自包 `try/catch` 并降级为日志）；`ExitApplication` 改为 `Task` + `SafeFireAndForget` 风格显式观察异常。
- **关联**：S5-01 同方法；`App.xaml.cs:7008-7014` 的 `AppDomain.UnhandledException` 只记日志、不改变结局。

### S5-03 作业对象配置失败后留下粘性哨兵，孤儿保护静默失效（P2 / 高）

- **类别**：平台封装 / 进程生命周期
- **位置**：`src/DeskBox/Platform/ChildProcessJob.cs:40-71`
- **代码证据**：

```csharp
lock (Gate)
{
    try
    {
        if (s_jobHandle == IntPtr.Zero)
        {
            s_jobHandle = CreateJobObjectW(IntPtr.Zero, null);
            ...
            if (!SetInformationJobObject(
                    s_jobHandle,
                    JobObjectExtendedLimitInformation,
                    ref limits,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            {
                // Keep the harmless empty job rather than leaking a
                // fresh handle per call; assignment below still
                // isolates nothing extra, matching old behavior.
                return false;
            }
        }

        return AssignProcessToJobObject(s_jobHandle, process.Handle);
    }
    catch (Exception) { return false; }
}
```

- **触发条件**：`CreateJobObjectW` 成功但 `SetInformationJobObject` 失败一次（参数/访问权限异常、作业对象已被外部设置、沙箱或安全软件拦截）。此后**每一次** `TryAssignToAppLifetimeJob` 都走 `s_jobHandle != IntPtr.Zero` 分支。
- **后果**：`s_jobHandle` 保持非零且**没有** `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`。后续调用直接把子进程 `AssignProcessToJobObject` 进这个「空作业」并**返回 `true`**；调用方 `if (!Platform.ChildProcessJob.TryAssignToAppLifetimeJob(process)) App.Log("[ShellThumbnailProxy] Job assignment failed; child not orphan-protected")` 因此**不会**打印任何告警。DeskBox 崩溃/被强杀后，`deskbox-thumbnail-proxy.exe` 子进程成为孤儿，长期持有目标文件的句柄与 stdin 管道 → 后续覆盖安装、更新替换、卸载删除文件被占用而失败（「资源泄漏导致长时间后失效」）。注释所称「harmless empty job」不成立：空作业不提供任何生命周期绑定，只提供了一个「看起来已配置」的假象。
- **根因机制**：失败路径只 `return false`，未 `CloseHandle(s_jobHandle)` 也未 `Interlocked.Exchange(ref s_jobHandle, IntPtr.Zero)`；用「句柄非零」同时表达「已创建」和「已配置」两个状态，缺少独立的状态位。
- **修复方向**：失败时 `CloseHandle` + 复位为 `IntPtr.Zero`（下次重试创建），或增加 `s_jobConfigured` 布尔并在未配置时对每次分配都记日志并返回 `false`。
- **关联**：`Helpers/ShellThumbnailProxy.cs` 两处代理启动（失败日志语句）；`JOB_OBJECT_LIMIT_BREAKAWAY_OK` 与本条无关（是让被分配进程可脱离，不改变 KILL_ON_JOB_CLOSE 语义）。

### S5-04 静态门禁的 `DoesNotContain` 硬失败契约未接线（P2 / 确定）

- **类别**：构建/质量契约
- **位置**：`scripts/quality/static_gate.py:266-274`（承诺）、`scripts/quality/static_gate.py:381-386`（实际）
- **代码证据**：`replay_contract_assertions()` 的 docstring（`scripts/quality/static_gate.py:262-265`）：

```python
    DoesNotContain：生产源命中=违规（硬失败，不吃基线豁免）。
    搜索空间=全仓减 tests/（R2 ⑩：测试文件自身命中使重放恒真；
    但不能收窄到 src/DeskBox——有契约钉 scripts/*.ps1 与 installer/*.iss）。
    返回 (hits, new_misses, all_misses, doesnot_violations)。"""
```

`main()` 的消费点（`scripts/quality/static_gate.py:381-386`）：

```python
    # DoesNotContain 断言钉的是「某生产文件切片内不得出现 X」，其作用域是
    # 断言的第二个参数（切片变量），不是全仓。全仓定长重放必然在无关生产
    # 文件命中（实测 Windows10WidgetMotion/WindowShadow 系列 40+ 假阳性），
    # 因此这里只记录为可观察项，真裁决由 x64 全量测试中的断言本体执行。
    if doesnot_hits:
        print(f"    ⚠ DoesNotContain 全仓命中 {len(doesnot_hits)} 处（切片作用域断言，仅供参考）")
```

`failures` 仅由 strings（342）、async-void（350）、clipboard（357）、sync-wait/empty-catch/reflection（373）、contract-replay（380）五处填充；`doesnot_hits` 在 385-386 只打印，从不 `append` 到 `failures`，最终只被写进报告 JSON 的 `"doesnot_hits"` 字段（407）。
- **触发条件**：任何一次 CI 运行。
- **后果**：门禁对一个**类**的断言永久失效。仓库里大量契约测试依赖 `Assert.DoesNotContain`（如 `tests/DeskBox.Tests/NonAdminExecutionContractTests.cs` 对 `DirectStartupTaskBackend.cs` 的 `DoesNotContain("runas")`、`DoesNotContain("cmd.exe")`），门禁宣称会把这些断言重放到生产源并硬失败，实际只打印。`static-baseline.json` 里同时沉积了约 700 条 `"DoesNotContain violation :: tests/..."` 记录——这些记录既不被消费也不被清理，读者会误以为该类已被覆盖。
- **根因机制**：docstring 承诺与 `main()` 判定逻辑分两次演进，后者在发现「全仓重放假阳性」后选择降级为提示，但未同步修改 docstring、未建立白名单机制、也未把 `doesnot_violations` 纳入 `failures`。
- **修复方向**：要么实现定界（只重放 `src/**` 且命中即失败），要么把 docstring 与基线字段改为「仅诊断」，并把 700 条死数据从基线移除。
- **关联**：S5-05（基线漂移）、S5-16（`rg()` docstring 同类问题）。

### S5-05 基线在门禁失败态下被重写，且计数语义跨轮不可比（P2 / 高）

- **类别**：构建/质量契约
- **位置**：`scripts/quality/static-baseline.json`（工作树 vs HEAD `61213206`）
- **代码证据**（字段级 diff）：

| 字段 | HEAD | 工作树 |
|---|---|---|
| `async_void_count` | 249 | 257 |
| `sync_wait_count` | 147 | 193 |
| `empty_catch_count` | 245 | 116 |
| `reflection_count` | 6 | 3 |
| `contract_hits` | 5866 | 5837 |
| `clipboard_setcontent` / `clipboard_marks` | 8 / 14 | 10 / 16 |

同一文件内残留：

```json
"failures": ["async void 257 > 基线 254"]
```

写入路径（`scripts/quality/static_gate.py:397-411`）：

```python
    report = {
        ...
        "failures": failures,
    }
    if out_json:
        save_baseline(report) if "--update-baseline" in args else None
```

- **触发条件**：`python scripts/quality/static_gate.py --json <path> --update-baseline`（注意 `--update-baseline` 单独使用**不会**写基线：`save_baseline` 被嵌在 `if out_json:` 内）。
- **后果**：`--update-baseline` 是让门禁重新变绿的**唯一**手段，且不要求先清零。基线里写入了「failures 非空」的状态（`"async void 257 > 基线 254"` 正是 `main():350` 在计数超标时 append 的字符串），**证明该基线是在门禁红灯状态下刷出来的**——刷基线的同时把当次的失败清单也永久写进了基线文件。更麻烦的是计数方向互相矛盾：`sync_wait_count` +46 与 `empty_catch_count` −129 同时发生，说明这两类的计数口径（或扫描范围：rg 可用/不可用、`_FALLBACK_EXTS`）在本轮发生了变化。若 `empty_catch` 的 129 是**口径收缩**而非真修，那么最多 129 处真实空 catch 从此落在预算之外，永不再被检查。
- **根因机制**：门禁采用「与提交的基线比较」的棘轮模型，但基线更新无门槛、无审计轨迹；同时计数依赖外部 `rg` 是否存在，导致同一份基线在不同机器上语义不同。
- **修复方向**：`--update-baseline` 拒绝在 `failures` 非空时写入；记录每类计数的口径版本（或让无 `rg` 时直接失败而非回退）；对计数下降超过阈值（如 20%）的类别要求显式豁免说明。
- **关联**：S5-04、S5-16。

### S5-06 ARM64 ABI 契约测试默认空过（P2 / 高）

- **类别**：测试契约有效性
- **位置**：`tests/DeskBox.Tests/Arm64NativeRuntimeGateTests.cs:15-21`（门控）、`:32-33`（真正断言）
- **代码证据**：

```csharp
public sealed class Arm64NativeRuntimeGateTests
{
    private const string RequiredEnvironmentVariable =
        "DESKBOX_REQUIRE_ARM64_RUNTIME_GATE";

    [Fact]
    public void OptInGate_LoadsArm64ProductModuleAndExecutesAbiProbe()
    {
        if (!string.Equals(
                Environment.GetEnvironmentVariable(RequiredEnvironmentVariable),
                "1",
                StringComparison.Ordinal))
        {
            return;                       // ← 默认路径：零断言，但计为 passed
        }

        Assert.Equal(Architecture.Arm64, RuntimeInformation.OSArchitecture);
        ...
        Assert.True(native.Success, $"{native.Failure}: {native.Detail}");
        Assert.Equal(2U, native.Module.ProbeAbiVersion());
        Assert.Equal(511UL, native.Module.ProbeCapabilities());
    }
}
```

- **触发条件**：默认 CI 运行（`dotnet test -p:Platform=x64`，未设该环境变量）。
- **后果**：这个文件是「ARM64 生产模块可加载且 ABI 探测正确」的**唯一**自动化证据，而在常规 CI 上它以「无断言通过」的形式计入 passed。测试总数与通过数仍然相等，`AGENTS.md` 的「passed == total」绿灯规则无法识别这种空过。ARM64 产物损坏、ABI 版本漂移、capability mask 回退都可以全绿通过。
- **根因机制**：用「提前 `return`」代替 `Assert.Skip` / `[Fact(Skip=...)]` / trait 过滤，xUnit 把它当成功而非跳过；同时没有任何「门控未生效则失败」的哨兵断言（例如断言环境变量在 ARM64 作业里必须为 `1`）。
- **修复方向**：改用 `Assert.Skip`（xUnit v3）或 `[Trait]` + 过滤器，让报告里出现「跳过」而非「通过」；并在 `.github/workflows/arm64-runtime.yml` 中显式断言该变量为 `1`、断言探测用例数量 ≥1。
- **关联**：`.github/workflows/arm64-runtime.yml`（触发分支本轮改为 `main` + `tags: v*`）。

### S5-07 更新器安装包 SHA256 校验在缺参数时完全跳过（P2 / 高）

- **类别**：更新器 / 交付安全
- **位置**：`src/DeskBox.Updater/Program.cs:91-96`（判定）、`:145-175`（实现）
- **代码证据**：

```csharp
// R1-059 second stage: the app verified the installer hash just
// before starting this helper, but the bytes could still change
// while the app is shutting down. Refuse to run a file that no
// longer matches the digest captured at download time.
if (!string.IsNullOrWhiteSpace(options.InstallerSha256) &&
    !VerifyInstallerSha256(options.InstallerPath, options.InstallerSha256))
{
    Log($"Installer hash mismatch after handoff: '{options.InstallerPath}'.");
    RestartAfterIncompleteUpdate(options, "failed");
    return InstallerHashMismatchExitCode;
}
```

（`VerifyInstallerSha256` 定义在 `:145-175`，用 `IncrementalHash`（`:156`）分块计算。）

- **触发条件**：`DeskBox.Updater.exe` 被以**不带** `--installer-sha256` 的方式启动：手工双击、第三方脚本、或被 `AppUpdateService.PrepareDetachedUpdaterHelper`（`Services/AppUpdateService.cs:644`）复制到更新目录的**旧版本** helper。
- **后果**：校验被整体跳过，直接以 `UseShellExecute = true` 启动 `options.InstallerPath`（`Program.cs:235-240`）。该安装器带 `PrivilegesRequired=admin`，会弹 UAC 提权——即「未经校验的可执行文件 + 提权」。主路径（`AppUpdateService.cs:543` 恒传 `--installer-sha256`）不受影响，因此这是**纵深防御缺口**而非可直接利用的漏洞，但语义上应为 fail-closed。
- **根因机制**：用「参数可选」表达「校验可选」；空值被当作「无需校验」而不是「无法校验即拒绝」。
- **修复方向**：`--installer-sha256` 改为必需参数（缺失即 `InstallerHashMismatchExitCode`），或增加 `--allow-unverified` 显式豁免开关并在日志中大写标注。
- **关联**：S5-15（同一 `RunInstaller` 的超时强杀）。

### S5-08 Quick Access 查询在属性读取失败时仍上报「操作成功 + 状态未知」（P2 / 中）

- **类别**：Rust native / 错误码映射
- **位置**：`native/deskbox-native/src/quick_access.rs:166-172`（cast 失败）、`:178-182`（`ExtendedProperty` 失败）
- **代码证据**：

```rust
        result.enumerate_hresult = DESKBOX_NATIVE_S_OK;
        result.matched_item = 1;                                  // 164 —— 先宣布「匹配到了」
        result.attempted_phases |= DESKBOX_QUICK_ACCESS_PHASE_PROPERTY;
        let item2: FolderItem2 = match item.cast() {              // 166
            Ok(value) => value,
            Err(error) => {
                result.property_hresult = error.code().0;
                return finish(result, DESKBOX_NATIVE_STATUS_OK, DESKBOX_NATIVE_S_OK, true);
            }
        };

        let property_name = BSTR::from(IS_PINNED_PROPERTY);
        // SAFETY: The property BSTR remains alive for the synchronous COM call.
        let value = match unsafe { item2.ExtendedProperty(&property_name) } {   // 176
            Ok(value) => value,
            Err(error) => {
                result.property_hresult = error.code().0;
                return finish(result, DESKBOX_NATIVE_STATUS_OK, DESKBOX_NATIVE_S_OK, true);
            }
        };
```

- **触发条件**：目标文件夹在 Quick Access 命名空间中被枚举到，但其 `FolderItem2` 转换失败，或 `System.IsPinnedToNameSpaceTree` 属性读取失败（非 Shell 文件夹、属性提供程序缺失、第三方命名空间扩展）。
- **后果**：`status = OK`、`operation_succeeded = 1`、`pin_state = UNKNOWN(2)`。C# 侧 `QuickAccessNativeBackend` 的判定是 `(Status == StatusOk) != (OperationSucceeded == 1)` → 一致 → 视为 `Failure.None`；`ExplorerQuickAccessHelper.GetQuickAccessPinStateRust`（`:105-130`）随后只在失败时填 `error`，成功路径返回 `Unknown` 且 `error` 可能为空。上层（`SettingsViewModel.HotkeyAndStorage.cs:98-113`、`Views/OnboardingWindow.TaskFlow.cs:65`）拿到 `Unknown` 时无法区分「未固定」与「读不到」，UI 表现为「状态未知」且没有任何可展示的错误原因，诊断信息（`property_hresult`）只落在结构体里、不进入用户可见链路。
- **根因机制**：把「无法判定」编码成成功返回，把诊断信息放在 payload 而非 status 通道；C# 侧的 `(Status==Ok) != (Succeeded==1)` 一致性检查恰好放过了这一组合。
- **修复方向**：属性读取失败时返回 `STATUS_OPERATION_FAILED` + 对应 HRESULT（`pin_state` 保持 UNKNOWN），让 C# 走 `NativeFailure` 并把 `property_hresult` 写入 `error`；或在 C# 侧把 `Status==Ok && PinState==Unknown` 显式映射为「降级成功但附带 error 文本」。
- **关联**：`native/README.md` 的 QUICK_ACCESS 契约只要求「10 个 phase HRESULT」，未规定 `pin_state == UNKNOWN` 时的 status 语义，属契约空白。

### S5-09 快捷方式读取路径的 260 字符定长缓冲无重试，长路径直接判整体失败（P2 / 中）

- **类别**：AOT 契约 / 长路径
- **位置**：`native/deskbox-native/src/shortcut.rs`（`STORED_FIELD_CAPACITY = 260`、`capture_field` 824-874）、`src/DeskBox/Helpers/ShortcutNativeBackend.cs:518-659`（`Invoke` 固定 `char[260]`）
- **代码证据**：C# 侧按模式固定缓冲（`src/DeskBox/Helpers/ShortcutNativeBackend.cs:541-548`）：

```csharp
int argumentCapacity = mode == ModeEffectiveDiagnostic
    ? DiagnosticArgumentCapacity     // 512
    : StoredFieldCapacity;           // 260
char[] target = new char[StoredFieldCapacity];
char[] description = new char[StoredFieldCapacity];
char[] arguments = new char[argumentCapacity];
char[] workingDirectory = new char[StoredFieldCapacity];
char[] icon = new char[StoredFieldCapacity];
```

Rust 侧容量不足时**不写**该字段、只置 `caller_buffer_too_small_fields`，最终返回 `STATUS_BUFFER_TOO_SMALL` + `INSUFFICIENT_BUFFER`；C# 侧对该 status 无专门分支，落入通用失败（`ShortcutNativeBackend.cs:612-619`）：

```csharp
if (result.Status != StatusOk)
{
    return FromResult(
        null,                                            // ← metadata 整体为 null
        ShortcutNativeCallFailure.NativeFailure,
        $"Native shortcut operation failed: status={result.Status}, HRESULT=0x{result.OperationHResult:X8}.",
        result);
}
```
- **触发条件**：`.lnk` 的 target / description / arguments / workingDirectory 任一字段的存储长度 ≥ 260 WCHAR（长路径注册表项 `LongPathsEnabled=1` 且目标路径很深；或 description 被人为写长）。
- **后果**：该快捷方式在图块上表现为「读不出信息」——**所有**字段一起丢失，包括本来放得下的那些（Rust 只填能填的，但 C# 因 status 非 OK 而不解码）。用户可见：某些快捷方式图块长期空白/无标题，且无任何提示。属「特定文件类型下的功能失效」。
- **根因机制**：Rust 的 `capture_field` 采用「要么全成功、要么整条 BUFFER_TOO_SMALL」的语义（正确），C# 侧把它当成不可恢复错误而没有「先问所需长度、再按需扩容重试」的协议（ABI 里没有「查询所需长度」的通道，只有 `required_chars` 回填）。
- **修复方向**：C# 在收到 `BUFFER_TOO_SMALL` 时按 `required_chars` 扩容重试一次（上限如 32,767），或 Rust 改为「尽力填充 + 置位 `caller_buffer_too_small_fields` 但仍返回 OK」，由 C# 用 `truncated_fields` 呈现部分信息。
- **关联**：S5-11（同一文件的可选字段语义漂移）。

### S5-10 Recycle Bin 枚举失败码被无条件覆盖为 S_OK（P3 / 高）

- **类别**：Rust native / 诊断正确性
- **位置**：`native/deskbox-native/src/recycle_bin.rs:140`
- **代码证据**：

```rust
// 循环内可能已记录 items_hresult / property_hresult 的失败
...
result.enumerate_hresult = DESKBOX_NATIVE_S_OK;   // 140 —— 无条件覆盖
```

- **触发条件**：枚举过程中 `Items()` 或单项 `Item()` 返回失败（回收站被并发清理、第三方命名空间扩展异常）。
- **后果**：结构体里的 `enumerate_hresult` 恒为 `S_OK`，`item_name_hresult` 等单项错误也被后续成功项覆盖。C# 侧 `RecycleBinNativeBackend` 把 8 个 phase HRESULT 原样映射进结果记录，但上层只消费 `matched_count` / `restored_count`，因此用户看不到「枚举不完整」；在回收站内容极多、枚举中途失败时，`matched_count == 0` 会被当作「该文件已不在回收站」而不是「没查完」。**不会**导致误删（`restore` 要求 `matched_count == 1`），所以是诊断/状态正确性问题。
- **根因机制**：为满足「单条损坏项不得阻断整表」的容错要求，把「最后一条成功」写成常量，丢掉了「曾失败过」的信息。
- **修复方向**：改为「仅在从未失败时置 S_OK」，或新增 `enumerate_partial` 标志；把首次失败码保留下来。
- **关联**：`recycle_bin.rs:115-127` 的 `continue` 容错分支。

### S5-11 README 的「空可选字段显式应用」与实现不一致（P3 / 高）

- **类别**：契约文档 / 实现口径
- **位置**：`native/README.md:77`、`native/deskbox-native/src/shortcut.rs`（namespace 分支与空 icon 分支）
- **代码证据**：README 第 77 行：

```
`IPersistFile::Save(..., TRUE)`. Empty optional fields are applied explicitly so
```

实现：

```rust
// write_shortcut：namespace 目标跳过 arguments / workingDirectory / icon
if !shell_namespace_target {
    ...SetArguments / SetWorkingDirectory / if icon_path.len() > 1 { SetIconLocation }...
}
```

本轮测试改名 `write_overwrites_existing_shortcut_and_clears_optional_fields` → `write_overwrites_existing_shortcut_and_skips_icon_setter_when_empty`，并把断言从 `succeeded_fields == ALL_SHORTCUT_FIELDS` 改为 `ALL_SHORTCUT_FIELDS & !DESKBOX_SHORTCUT_FIELD_ICON_PATH`，即**把「跳过」固化成了期望行为**。
- **触发条件**：任何依赖 README 契约判断「写空值会清掉旧元数据」的读者/后续实现。
- **后果**：文档与实现给出相反的语义承诺。当前实现依赖「每次 `write_shortcut` 都新建 Shell Link 对象 + `Save(TRUE)` 覆盖整个文件」，所以行为上无残留；但一旦将来改成「Load 已有 .lnk 再改字段」，按 README 实现的调用方会以为空值已被清空，实际保留旧值。属**潜在语义陷阱**，非当前 bug。
- **根因机制**：README 的 Contract 段落描述的是「显式应用」的旧实现，重构为「跳过 + 新对象覆盖」后未同步。
- **修复方向**：README 第 77 行改为「每次写入基于全新 Shell Link 对象并以 `Save(..., TRUE)` 整体覆盖，因此空可选字段无需显式应用（icon 为空时跳过 `SetIconLocation`）」，并在 `shortcut-native-abi-v2.md` 同步。
- **关联**：S5-09。

### S5-12 启动失败通知的阶段名几乎恒为同一值（P3 / 中）

- **类别**：应用生命周期 / 诊断
- **位置**：`src/DeskBox/App.xaml.cs:1188`、`:1547`（唯一两处赋值）、`:1948-1959`（消费）
- **代码证据**：`startupPhase` 仅在两处被赋值（`"settings and services"`、`"widget restoration"`），而 `RunCriticalStartupStep` 的步骤名有 20 余个；`OnLaunched` 的 catch（`:1902`）把 `phase={startupPhase}` 写进日志，`ShowStartupFailureNotification(startupPhase, ex)` 用它拼用户可见文案。
- **触发条件**：在 `settings-load` 之后、`widget restoration` 之前失败的任一步骤（tray-icon、search-shell、display-startup-settling、hotkey 等）。
- **后果**：日志与失败通知把失败归到错误的阶段，用户看到的「启动在 X 阶段失败」与实际失败点不符，排障需人工重读步骤日志。
- **根因机制**：阶段名靠手工赋值而非由 `RunCriticalStartupStep` 内部在进入每个步骤时维护（步骤名已在 `StartupSummary` 里，却未回写到 `startupPhase`）。
- **修复方向**：在 `RunCriticalStartupStep` 入口统一 `startupPhase = name;`，删除两处手工赋值。

### S5-13 JumpList 待处理参数目录无上限、无孤儿回收（P3 / 中）

- **类别**：文件系统 / 生命周期
- **位置**：`src/DeskBox/App.xaml.cs`（本轮 diff：`PendingJumpListArgumentFileName` → 目录 `pending-jumplist-args` + 每激活一文件）
- **代码证据**（本轮改动形态）：

```csharp
// 每次激活写一个文件：{UtcTicks:D19}-{Guid:N}.arg
// 消费：Directory.EnumerateFiles(...).OrderBy(OrdinalIgnoreCase).FirstOrDefault()
```

- **触发条件**：任务栏/开始菜单 JumpList 高频激活（如批量「最近文件」），且进程在消费前退出/崩溃。
- **后果**：目录内文件只增不减（孤儿文件永不回收）。单文件很小，但长时间后可积累成百上千个条目，`EnumerateFiles` 的排序成本随之上升，且与「启动清理」职责缺失叠加。属「资源泄漏有限」。
- **根因机制**：从「单文件覆盖写」改为「每激活一文件」解决了并发丢失，但未配套「消费后删除 + 启动时按数量/年龄回收」。
- **修复方向**：消费时 `File.Delete`，启动时保留最新 N（如 32）条并删除其余。
- **关联**：`WaitForRelaunchParentExit` 超时 60s→120s 的同批改动。

### S5-14 音频会话匹配文本丢弃代理对字符（P3 / 中）

- **类别**：Rust native / 字符串归一化
- **位置**：`native/deskbox-native/src/music_volume.rs:450-458`（`normalize_match_text`）
- **代码证据**：

```rust
// 小写 + 仅保留 len_utf16() == 1 && is_alphanumeric()
```

- **触发条件**：音乐应用名/显示名含 emoji 或 BMP 外字符（如「🎵Player」「𝄞 Music」）。
- **后果**：这些字符在归一化时被整段丢弃，若两段文本仅靠这些字符区分（或名称几乎全为这类字符），`contains_meaningful_match` 的 ≥3 字符门槛与后续 7 级匹配会同时失配 → 会话找不到 → 音量控制落到 `SINGLE_FALLBACK` 或 `S_FALSE`。注释说明这是「对齐 C# char 语义」的有意取舍，故按 P3 记录。
- **根因机制**：用 `len_utf16() == 1` 近似「单个 UTF-16 code unit」，牺牲了非 BMP 字符。
- **修复方向**：改用 `char::is_alphanumeric()` 直接按标量值过滤（与 C# 侧改为按 Rune 或 `char.IsLetterOrDigit` 对齐），并在两侧同步测试。

### S5-15 更新器超时后强杀安装器进程树，可能留下半装状态（P3 / 中）

- **类别**：更新器 / 交付
- **位置**：`src/DeskBox.Updater/Program.cs:269-282`
- **代码证据**：

```csharp
if (!process.WaitForExit(30 * 60 * 1000))
{
    try { process.Kill(entireProcessTree: true); } catch { }
    return InstallerTimeoutExitCode;   // 8
}
```

- **触发条件**：安装耗时超过 30 分钟（大包 + 慢盘 + AV 全盘扫描）。
- **后果**：`Kill(entireProcessTree)` 打断 Inno Setup 的安装事务，可能停在「旧版本已删、新版本未落盘」的中间态；返回码 8 让 App 侧知道失败，但没有回滚/重试语义（`AppUpdateService` 只记录结果）。用户下次启动可能既没有旧版也没有完整新版。
- **根因机制**：用硬超时保护「更新器永不返回」的僵尸场景，代价是把「慢但会成功」的安装强杀。
- **修复方向**：超时后先尝试优雅终止（`CloseMainWindow`），并把超时阈值按包体积/磁盘类型放宽；返回码语义文档化，App 侧在收到 8 时提示「安装被中断，请重新运行安装包」。
- **关联**：S5-07。

### S5-16 门禁的计数域依赖外部 `rg`，CI 不安装 `rg`，基线因此不可复现（P2 / 中）

- **类别**：构建/质量契约
- **位置**：`scripts/quality/static_gate.py:40-44`（`_RG_AVAILABLE` / `_FALLBACK_EXTS`）、`:47-95`（两套回退）、`:98-109`（`rg()`）、`.github/workflows/ci.yml:50-57`
- **代码证据**：

```python
_RG_AVAILABLE = shutil.which("rg") is not None
...
# rg 缺失时的纯 Python 回退扫描扩展集（覆盖本脚本搜索的 src 与 tests 内容）
_FALLBACK_EXTS = {".cs", ".xaml", ".json", ".py", ".ps1", ".rs", ".iss"}
```

```python
def rg(pattern, path, extra_args=None):
    """返回 (count, lines) —— lines 为 '文件:行号:内容' 列表"""
    if not _RG_AVAILABLE:
        # 环境无 ripgrep（如 CI 最小镜像）：回退到纯 Python 扫描，语义等价，
        # 避免整门禁在第一个 rg 调用上裸 traceback 退出（R2-⑩ 过程缺陷）。
        return _fallback_scan(pattern, path)
    cmd = ["rg", "--no-heading", "-n", pattern, path]
    ...
    return lines
```

CI 侧（`.github/workflows/ci.yml:50-57`）：

```yaml
      # R2-P1-2: the static gate (l10n key parity, async-void / sync-wait /
      # clipboard-pairing budgets, contract-assertion replay) used to run only
      # on an ad-hoc Linux box; running it here catches drift on every PR.
      # It falls back to a pure-Python scanner when ripgrep is absent, so no
      # extra tool install is needed.
      - name: Static quality gate
        shell: pwsh
        run: python scripts/quality/static_gate.py
```

- **触发条件**：CI 运行（无 `rg` 安装步骤），或任意未装 `rg` 的开发机；以及**相反**情形——装了 `rg` 的机器用同一份基线比较。
- **后果**：同一份 `static-baseline.json` 在三种扫描配置下被比较，而三者的文件集并不相同：① `rg` 分支按 `.gitignore` 扫全类型；② `_fallback_scan`（`:47-69`）只扫 `_FALLBACK_EXTS` 且排除 `bin/obj` 与点目录；③ `_fallback_repo_files`（`:72-95`）在 `_FALLBACK_EXTS` 之上又加 `.md/.txt/.yml/.yaml/.toml/.csproj/.sln/.props`。于是 `async_void/sync_wait/empty_catch/reflection` 四类计数（走 ②）与 `contract_hits`（走 ③）在无 `rg` 环境下用的是**不同**文件集。配合 S5-05 的棘轮模型，结果是：基线在 A 机器刷、在 B 机器比，绿灯/红灯都可能与代码无关——红灯是噪声（阻塞 PR），绿灯则意味着预算实际更松。
- **根因机制**：用「回退到近似实现」代替「保证工具存在」，且没有把扫描域版本写进基线；`rg()` 的 docstring 还写着 `(count, lines)` 而实际只返回 `lines`，掩盖了「计数由调用方 `len()` 决定」这一事实。
- **修复方向**：CI 显式安装 `rg`（或把回退扩展集与 rg 的忽略规则对齐并纳入版本号）；基线文件写入 `scanner` 与 `scanner_version` 字段，不匹配即失败并提示重新生成；把 `_FALLBACK_EXTS` 与 `_fallback_repo_files` 的扩展集合并为一个常量。

---

## 3 观察项

以下条目**不计入统计**，供 Lead 判断是否需要升级为缺陷。

| ID | 位置 | 观察 |
|---|---|---|
| O-1 | `src/DeskBox/App.xaml.cs:6984-6998` | `OnUnhandledException` 无条件 `e.Handled = true`。评估为**有意设计**（桌面挂件应用宁可带伤运行也不崩），但缺少「同一处理器短时间反复抛异常」的熔断：若某事件处理器每次触发都抛，会形成「异常 → 记日志 → 继续 → 再抛」的循环，日志量由 `TryRotateLogFileIfNeeded`（`:956`）兜底。建议加按异常指纹计数的熔断阈值。 |
| O-2 | `src/DeskBox/Platform/Win32Helper.cs:3464-3508` | `EnsureSystemDispatcherQueue` 的 `DQTYPE_THREAD_CURRENT` 语义 + claim 哨兵 `(IntPtr)1`：并发调用者在**自己线程**上没有 dispatcher 时，看到句柄非零即直接返回，自身仍无 dispatcher。属既有设计（每线程只服务首个创建者），哨兵只是把窗口收窄。若未来有第二个线程需要 system dispatcher，此处需按线程维度缓存。 |
| O-3 | `src/DeskBox/App.xaml.cs:6698-6720` | `ArmShutdownExitBackstop` 每次调用新建一条后台 `Thread` + 一个 `Task.Delay` 任务，且从不取消；正常路径下 `Exit()` 先于定时器，故被进程退出吞掉。仅在「`Exit()` 后 XAML 泵仍存活」的设计目标场景下生效，符合注释意图，不判缺陷。 |
| O-4 | `src/DeskBox/Helpers/NativeDropTarget.cs:2184-2216` | `ReadVirtualFileDescriptors` 用 `GlobalSize()` 钳制声明 count（正确），但当 `GlobalSize` 返回 0 时**跳过钳制**，直接信任最大 4096 的 count。`GlobalSize==0` 且 `GlobalLock` 成功极罕见（非 GMEM 句柄），故列为观察。建议 `bufferSize <= 0` 时直接返回 `[]`。 |
| O-5 | `src/DeskBox/Helpers/ExplorerQuickAccessHelper.cs:105-130` | Rust 后端返回 `OK + PinState.Unknown` 时映射为 `Unknown` 且 `error` 可能为空（S5-08 的 C# 侧表现）。若上层按「Unknown 即未固定」处理，会得到错误结论；当前两处消费点（Settings、Onboarding）只做展示，未发现破坏性动作。 |
| O-6 | `src/DeskBox/DeskBox.csproj:46-55`、`76-79` | `PublishAot` 只在 `DeskBoxAotAudit=true` 时置 true，`*.Aot*Smoke.cs` 只在 `DeskBoxAotSmokeHarness=true` 时参与编译。`AGENTS.md`「The app project enforces PublishAot=true」是**措辞偏差**（实际由 audit profile 与发布脚本共同保证），不影响交付。 |
| O-7 | `src/DeskBox/Platform/Win32Helper.cs:659/758/901/944/2412/2453`、`Platform/ShellUnelevatedLaunch.cs:224/313/414/427` | 抽检 10 处 `Marshal.GetLastWin32Error()` 调用点，均在对应 P/Invoke 之后**立即**读取、中间无其他托管调用；`SetLastError=true` 声明齐备。未发现时机错误。 |
| O-8 | `src/DeskBox/Helpers/IconHelper.cs`（60 处缓存访问点） | 锁纪律抽检一致：`s_thumbCache/s_thumbEstimatedBytes/s_thumbLastAccess/s_thumbLru` 全部在 `s_thumbLock` 内访问（含 `EvictThumbnailCacheIfNeeded` 的两个调用点 325/989 与 `FindOldestEvictableThumbnailNode` 的 392/825），`s_bitmap*` 的在用路径全部在 `s_bitmapCacheLock` 内（2758/2809）。附带发现 `FindOldestEvictableDecodedBitmapNode`（`:2833-2865`）**无任何调用点**（死代码，且它访问 `s_bitmapLastAccess` 时不自持锁——若将来被无锁调用即构成并发缺陷）。未发现现存的锁外访问。 |
| O-9 | `native/deskbox-thumbnail-proxy/src/main.rs:1369-1423` | 批处理清单解析边界安全：`read_exact` 进定长数组、`path_len` 校验奇偶与上限、`size` 做 `clamp`、`count` 上限校验；`try_into().unwrap()` 作用在定长切片上不会失败。未发现越界或 panic 面。 |
| O-10 | `src/DeskBox/Strings/*.json`（13 文件） | 3220 键 × 13 文件，键集、嵌套结构、`{0}` 类占位符完全一致（只读比对，未改文件）。`scripts/quality/static_gate.py:124-136` 已把「目录语言集 ↔ `LANGS`」做成硬校验。 |
| O-11 | `native/deskbox-native/src/lib.rs`（10 个导出） | 每个导出均为「先校验结果信封 → 写空结果 → 校验请求 → 分发」的四段式；`validate_result_envelope` 失败时**不写** result，但 C# 侧先校验 size/version，因此不会把零初始化结构体误判为成功。评估无缺陷。 |
| O-12 | `installer/DeskBox.Uninstall.iss:763-826` | 用户数据清理（`{localappdata}\DeskBox`、`{localappdata}\DeskBox-Recovery`）仅在 `PurgeDeskBoxAppData`（显式参数或交互确认，`:541`/`:620-621`）为真时执行，且 `DeleteExpectedDirectory` 双重校验路径与叶名（`:769-776`）后才 `DelTree`；`{%TEMP}\DeskBox` 无条件清理属预期。x64/ARM64 共享同一 `AppId`，不构成并存互删。未发现删除范围过宽。 |

---

## 4 契约与架构隐患

1. **「谁负责放锁」在关闭序列里出现了两份实现**（S5-01）。这不是文档问题而是结构问题：`ShutdownCoreAsync` 是「步骤序列」的所有者，`ShutdownApplicationAsync` 是「尾部与兜底」的所有者，互斥体释放同时出现在两者中，且两处注释互相打脸。建议把「单实例所有权」收敛为 `App` 上的一个显式状态机（`Held → Releasing → Released`），只允许一个方法迁移状态。
2. **`async void` + 全局 `Handled = true` 的组合让「退出失败」不可观测**（S5-02）。`App.xaml.cs` 里 `ExitApplication` 是唯一一处 `async void` 的顶层入口，其前置段无保护；同时全局处理器把所有 UI 线程异常标记为已处理，一旦前置段抛异常，「点退出没反应」既无对话框也无重试。建议对关闭路径引入独立的「关闭失败」提示通道（tray balloon 或日志+下次启动告知），并把 `MarkCleanExit`/`ArmShutdownExitBackstop` 移入 `try`。
3. **质量门禁的「棘轮」缺少可信的计数口径**（S5-04/S5-05/S5-16）。三类问题同源：`rg` 可选 → 扫描域不一致；`--update-baseline` 无门槛 → 基线可在红灯下被重写；`DoesNotContain` 的承诺未接线 → 一类断言恒不生效。三者叠加后，`scripts/quality/static_gate.py` 的绿灯**不能**作为「无新增违规」的证据。
4. **ABI 契约有三处权威源**（`include/deskbox_native.h`、`lib.rs` 的 `_SIZE_64` 常量、5 个 C# backend 的 `Native*` 结构体），当前三者一致但**无自动校验**。`tests/DeskBox.Tests/Arm64NativeRuntimeGateTests` 只探测版本与 mask（且默认空过，S5-06），没有「C# 侧 `Marshal.SizeOf<T>()` == Rust 侧常量」的断言。建议补一个纯托管的结构体尺寸契约测试（不依赖 DLL 加载），把 96/112/80/104/144/136 等常量双向钉死。
5. **Rust 侧的「失败语义」有两种风格**：shortcut/music/explorer 走 `STATUS_OPERATION_FAILED` + 具体 HRESULT；quick_access 的 cast/属性失败走 `STATUS_OK` + `pin_state=UNKNOWN`（S5-08）。C# 侧的通用一致性检查 `(Status==Ok) != (OperationSucceeded==1)` 无法区分这两种风格。建议在 ABI 文档中明确「何时允许 OK + UNKNOWN」，或统一为前者。
6. **`native/README.md` 是编年史与契约的混合体**。当前态（第 7-25 行）正确（ABI 2 / 511 / ten exports），但第 179-282 行的大量历史条目写「255 / nine」，读者极易误读为契约漂移（本轮审查中我本人先误判、后经逐行核对推翻）。建议把历史段落移入 `docs/architecture/` 的变更记录，README 只保留当前态。

---

## 5 统计表

| 严重度 | 数量 | 条目 |
|---|---|---|
| **P0** | **0** | — |
| **P1** | **0** | — |
| **P2** | **9** | S5-01、S5-03、S5-04、S5-05、S5-06、S5-07、S5-08、S5-09、S5-16 |
| **P3** | **7** | S5-02、S5-10、S5-11、S5-12、S5-13、S5-14、S5-15 |
| 观察项 | 12 | O-1 … O-12 |

| 置信度 | 数量 | 条目 |
|---|---|---|
| 确定 | 3 | S5-01、S5-04、S5-11 |
| 高 | 5 | S5-03、S5-05、S5-06、S5-07、S5-10 |
| 中 | 8 | S5-02、S5-08、S5-09、S5-12、S5-13、S5-14、S5-15、S5-16 |

| 维度分布 | 条目 |
|---|---|
| Rust native 层 | S5-08、S5-10、S5-11、S5-14（+ O-9、O-11） |
| AOT / ABI 契约 | S5-06、S5-09（+ O-6） |
| 应用生命周期 | S5-01、S5-02、S5-12、S5-13 |
| 平台封装 | S5-03（+ O-2、O-7） |
| 构建 / 交付契约 | S5-04、S5-05、S5-07、S5-15、S5-16（+ O-12） |
| 本地化契约 | 无缺陷（O-10） |
| 测试契约有效性 | S5-06（+ O-6） |

**P0/P1 缺失说明**：本维度按协议逐条排查了「unsafe 裸指针/生命周期、`transmute`、导出路径 panic、`Box::from_raw` 双重释放、宽字符串 NUL、`CoInitialize` 配对、COM 引用计数、`HANDLE` 泄漏、字节 vs WCHAR 单位混用、错误码未检查、可变 STATIC、跨线程共享」，以及 C# 侧「`DllImport`/`LibraryImport` 混用、`SetLastError`、`CharSet`、`IntPtr` 截断、`SafeHandle`、委托被 GC、`GetLastWin32Error` 时机」。未发现符合 P0（常见路径必现的数据丢失/崩溃/启动失败/安全漏洞/native UB）或 P1（特定现实条件下的数据丢失/崩溃/功能完全失效/资源泄漏导致长时间后失效）的条目。两个最接近 P0 的候选及排除理由：
- *「`com_scaffold::input_slice` 在 `length_chars == 0` 时对空指针做 `from_raw_parts`」* → 代码在 `length_chars == 0` 时提前 `return &[]`（`com_scaffold.rs:102-109`），不构成 UB。
- *「导出函数体内无 `catch_unwind`，panic 跨 C ABI」* → 两个 Cargo profile 均为 `panic = "abort"`，panic 会直接 abort 宿主进程而不会 unwind 穿出 `extern "C"` 边界；且非测试代码中唯一两处切片边界（`com_scaffold.rs:167`、`music_volume.rs:494`）均有前置条件保证安全。

三条最接近 P1 的候选及降级理由：S5-01（关闭期双实例窗口——`settings-flush` 已在放锁前完成，窗口内无数据丢失路径）、S5-03（孤儿代理泄漏——仅在 `SetInformationJobObject` 失败后成立，该调用对刚创建的作业对象几乎不会失败）、S5-07（更新器 fail-open——需要非标准启动方式才会触发，主路径恒传摘要）。

---

## 6 复核用检索命令

```powershell
# 1. 关闭序列中互斥体的两处释放点（S5-01）
Select-String -Path src\DeskBox\App.xaml.cs -Pattern 'ReleaseMutex|single-instance' | ForEach-Object { "$($_.LineNumber): $($_.Line.Trim())" }

# 2. 退出请求的前置段是否在 try 之外（S5-02）
Select-String -Path src\DeskBox\App.xaml.cs -Pattern 'async void ExitApplication|MarkCleanExit|ArmShutdownExitBackstop' | ForEach-Object { "$($_.LineNumber): $($_.Line.Trim())" }

# 3. 作业对象失败路径是否复位句柄（S5-03）
Select-String -Path src\DeskBox\Platform\ChildProcessJob.cs -Pattern 'SetInformationJobObject|s_jobHandle' | ForEach-Object { "$($_.LineNumber): $($_.Line.Trim())" }

# 4. 门禁 DoesNotContain 是否进入 failures（S5-04）
Select-String -Path scripts\quality\static_gate.py -Pattern 'doesnot_hits|failures\.append|硬失败' | ForEach-Object { "$($_.LineNumber): $($_.Line.Trim())" }

# 5. 基线是否在失败态被重写（S5-05）
Select-String -Path scripts\quality\static-baseline.json -Pattern '"failures"|empty_catch_count|sync_wait_count'

# 6. ARM64 契约测试的空过门控（S5-06）
Select-String -Path tests\DeskBox.Tests\Arm64NativeRuntimeGateTests.cs -Pattern 'DESKBOX_REQUIRE_ARM64_RUNTIME_GATE|return;|Assert\.'

# 7. 更新器 SHA256 的 fail-open 判定（S5-07）
Select-String -Path src\DeskBox.Updater\Program.cs -Pattern 'InstallerSha256|VerifyInstallerSha256|InstallerHashMismatchExitCode'

# 8. Quick Access 属性失败仍报 OK（S5-08）
Select-String -Path native\deskbox-native\src\quick_access.rs -Pattern 'property_hresult|STATUS_OK' | ForEach-Object { "$($_.LineNumber): $($_.Line.Trim())" }

# 9. 快捷方式读缓冲定长 260 且无重试（S5-09）
Select-String -Path src\DeskBox\Helpers\ShortcutNativeBackend.cs,native\deskbox-native\src\shortcut.rs -Pattern 'StoredFieldCapacity|BUFFER_TOO_SMALL|caller_buffer_too_small'

# 10. 回收站枚举码被覆盖（S5-10）
Select-String -Path native\deskbox-native\src\recycle_bin.rs -Pattern 'enumerate_hresult'
```
