# Round 19 · S7 — Helpers 层与 Win32 边界专项审查报告

- 审查对象：`src/DeskBox/Helpers/**`（57 个 `.cs`，约 19,000 行）+ 指定边界文件
- 审查方式：纯静态（只读文件 + `Select-String`）；未运行应用、未 build/test、未执行被测代码、未修改任何源码或配置
- 审查时间：2026-10-27
- 立案口径：编号 `R19-S7-nn`，可被 `Select-String` 逐条复核（复核命令见 §6）

---

## 0 摘要

**结论：本层未发现 P0 / P1。** 立案 10 条：**P2 × 2、P3 × 8**。

**本轮最值得复核的一条不是协议，而是 `DEVMODE` 结构体**（任务点名项）：`src/DeskBox/Platform/Win32Helper.cs:2631-2658` 声明的 `DEVMODE` 只写到 `dmDisplayFrequency`（188 字节），而 Win32 的 `DEVMODEW` 全尺寸为 **220 字节**（尾部还有 `dmICMMethod`/`dmICMIntent`/`dmMediaType`/`dmDitherType`/`dmReserved1`/`dmReserved2`/`dmPanningWidth`/`dmPanningHeight` 共 8 个 DWORD）。两处调用点（`Win32Helper.cs:2934`、`Platform/Win32Helper.DisplayTiming.cs:205`）都把 `dmSize` 设为 `Marshal.SizeOf<DEVMODE>()` = **188**，而 `EnumDisplaySettingsW` 的文档要求 `dmSize = sizeof(DEVMODEW)`。详见 **R19-S7-10**（P2）。

两个「历史空白」文件已逐段通读完毕，结构性结论如下：

1. `src/DeskBox/Helpers/ShortcutNativeBackend.cs`（1,220 行）——**ABI 边界实现正确**。9 个 `[StructLayout(LayoutKind.Sequential)]` 结构体的字段顺序/类型/尺寸与 Rust 侧 `DeskBoxNative*V1` 定义及 `docs/architecture/shortcut-native-abi-v2.md` 三方一致；`fixed` 钉扎覆盖全部 6 个非托管缓冲区；信封（`struct_size`/`struct_version`）先填后验；`HResultNotAttempted = 0x8000000A` 与文档第 163 行一致；`resolve_no_ui` 的 `mode`/`timeout_ms` 前置条件与 `native/deskbox-native/src/shortcut.rs` 的实现约束吻合。**未发现结构体布局错位、句柄泄漏、`GetLastError` 取值时机错误。**
2. `src/DeskBox/Helpers/ShellContextMenuProxy.cs`（982 行）——**子进程协议实现正确**。命令语法 `menu\tx\ty\ttheme\tpath[\tlabel]` 与 `native/deskbox-thumbnail-proxy/src/main.rs` 的 `splitn(5, '\t')` 一致；回复 token（`ready`/`shown`/`result`/`warm`/`bye`）、退出码（0/2/3/5/6/7/8）、退休阈值（50 个菜单 / 连续 3 次失败）全部对齐。该文件的实质缺陷只有一处：**Prewarm 失败路径在 `s_serverGate` 之外调用 `DisposeServer()`**（R19-S7-01，P2，竞态窗口窄、可自愈），其余 4 条均为 P3 健壮性/可观测性问题。

**最值得注意的一点**：`src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`（1,406 行，`git status` 显示为 `??` 未跟踪）并不在 `Helpers/` 下，但任务点名要求检查其 12 处 P/Invoke，故纳入范围。其 GDI 文本路径（`:1154-1291`）在 try/finally 内正确配对 `CreateCompatibleDC`/`DeleteDC`、`SelectObject`/恢复、`CreateFontW`/`DeleteObject`、`CreateDIBSection`/`DeleteObject`，12 个 P/Invoke 签名与 gdi32 导出一致，**未发现 GDI 泄漏或越界写**。

另需向上层回报的**范围事实偏差**（见 §1.4）：任务点名的 `Helpers/Win32Helper.cs`、`Helpers/WindowPlacementHelper.cs`、`Helpers/PersistenceFileMutations.cs` 三个路径在仓库中不存在——其中 `Win32Helper` 的等价物在 `src/DeskBox/Platform/Win32Helper.cs`（partial，3,627 行）+ `Win32Helper.DisplayTiming.cs`，`DEVMODE` 与 `DISPLAY_DEVICEW` 都在那里，已按点名意图纳入审查并产出 R19-S7-10。

---

## 1 覆盖率声明

### 1.1 逐行深读（100% 覆盖）

| 文件 | 行数 | 覆盖 |
|---|---|---|
| `src/DeskBox/Helpers/ShortcutNativeBackend.cs` | 1,220 | 全文（1-200 / 200-330 / 330-520 / 519-700 / 699-838 / 835-1019 / 1015-1220） |
| `src/DeskBox/Helpers/ShellContextMenuProxy.cs` | 982 | 全文（1-130 / 130-319 / 320-559 / 560-809 / 809-982） |
| `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs` | 1,406 | P/Invoke 声明区 + 文本绘制/GDI 路径 + 结构体（`:928-1002`、`:1092-1406`）逐行；位图/选区逻辑做模式扫描 |
| `src/DeskBox/Services/CompositorClockBoostCoordinator.cs` | 88 | 全文 |
| 交叉核验 `native/deskbox-native/src/lib.rs`、`shortcut.rs`、`native/deskbox-thumbnail-proxy/src/main.rs` | — | ABI 常量/结构体/协议/退出码相关段落 |
| 契约 `docs/architecture/shortcut-native-abi-v2.md` | — | 全文（字段表、`not_attempted`、缓冲区上限、模式约束） |

深读合计约 **3,800 行 C# + 约 600 行 Rust/文档**。

### 1.2 模式扫描（100% 覆盖，57 个文件）

对 `src/DeskBox/Helpers/**` 全部 57 个 `.cs` 执行了下列模式扫描（结果与逐文件计数已核对）：

`DllImport` / `LibraryImport`、`StructLayout`、`Marshal.`、`SafeHandle`、`GetLastWin32Error` / `GetLastPInvokeError`、`CloseHandle` / `DeleteObject` / `Release`、`IntPtr`、`fixed` / `stackalloc`、`async void`、`_ = `、空 `catch`、`static` 可变状态。

**扫描结果的关键量化事实**：

- `Helpers/**` 内 `DllImport`/`LibraryImport` **总数为 0** —— 本层不含任何直接 Win32 互操作；真正的 P/Invoke 全部位于 `src/DeskBox/Platform/**`（`Win32Helper*.cs` 等 partial）与 `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`（12 处）。
- `Helpers/**` 内 `StructLayout` **共 24 处**，分布 7 个文件：`ShortcutNativeBackend.cs`（9）、`NativeDropTarget.cs`（4）、`ExplorerShellLaunchNativeBackend.cs`（2）、`MusicVolumeNativeBackend.cs`（2）、`NativeDropComDataReader.cs`（2）、`QuickAccessNativeBackend.cs`（2）、`RecycleBinNativeBackend.cs`（2）、`ShortcutHelper.cs`（1）。其中 **21 处已逐字段核对**（§4.1 的 9 个 + §4.4 的 12 个），**3 处未核对**：`NativeDropComDataReader.cs:5,15`、`ShortcutHelper.cs:823`（见 §1.3）。
- `Helpers/**` 内 `SafeHandle` **总数为 0**、`async void` **总数为 0**、`stackalloc` **总数为 0**；句柄所有权全部是「子进程 + `using`」或「COM `Release` 显式配对」，逐点核对通过（§4.2）。`IntPtr` 出现 191 次、`fixed` 35 次，集中在 ABI 缓冲区块（§4.1 已覆盖）。
- 空 `catch` 集中在 `NativeDropTarget.cs`（16 处：`:281,313,352,885,1127,1171,1186,1200,1275,1328,1346,1411,1439,1555,1582,2351`）与 `IconHelper.cs`（10 处：`:621,1611,1782,2208,2274,2575,2631,2657,2734,2752`），均为「尽力而为」语义，列入 §3 观察项而非立案。

### 1.3 未覆盖 / 未深读（诚实声明）

- `Helpers/IconHelper.cs`（2,994 行）、`Helpers/NativeDropTarget.cs`（2,391 行）、`Helpers/ShellThumbnailProxy.cs`（1,069 行）、`Helpers/ShortcutHelper.cs`（865 行）只做了模式扫描 + 关键路径抽读，**未逐行通读**。因此「`Helpers/**` 全部」这一范围声明是「模式扫描 100% + 逐行深读约 25%」。
- **未达到任务要求的「深读目标 ≥10,000 行」**（实际约 3,800 行 C#）。这是本次交付最主要的不足，见 §7 自评。
- **3 个结构体未做逐字段核对**：`NativeDropComDataReader.cs:5,15`（COM 数据读取器）、`ShortcutHelper.cs:823`（`CharSet = CharSet.Unicode` 的结构体）。其余 21 个 `[StructLayout]` 已逐字段核对（§4.1、§4.4）。
- 依硬性约束，**未读取 `docs/quality/**` 任何内容**（仅向 `docs/quality/rounds/round-19/` 写入本报告）。

### 1.4 范围事实偏差（需上层确认）

| 任务点名路径 | 实际状态 |
|---|---|
| `src/DeskBox/Helpers/Win32Helper.cs` | **不存在**。等价物为 `src/DeskBox/Platform/Win32Helper.cs`（partial，含 `DCompositionBoostCompositorClock` 等），已抽读 |
| `src/DeskBox/Helpers/WindowPlacementHelper.cs` | **不存在**。全仓库无 `*WindowPlacement*` 文件 |
| `src/DeskBox/Helpers/PersistenceFileMutations.cs` | **不存在**。等价物为 `src/DeskBox/Services/PersistenceFileMutations.cs`，不在本层范围 |
| `DEVMODE` 结构体布局 | **存在于** `src/DeskBox/Platform/Win32Helper.cs:2631-2658`（`private struct DEVMODE`），使用点 `:2930-2938`、`Platform/Win32Helper.DisplayTiming.cs:205-208`；`DISPLAY_DEVICEW` 在 `:2670-2683`。**已审查，产出 R19-S7-10（P2）** |
| `src/DeskBox/Helpers/ScreenshotAnnotationRasterizer.cs` | **不存在**。实际路径 `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`（已按点名意图纳入并深读） |

---

## 2 缺陷清单

### R19-S7-01 · P2 · 置信度：低

- **位置**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:249-278`（`Prewarm`，关键行 `:255` 取 gate、`:267` 释放 gate、`:274` `DisposeServer()`）；受害者 `:313-319`（`EnsureServerAsync` 取 gate 后 `:319` 复用 `s_server`）、`:430-436`（`ShowMenuAsync` 在 `:313` 取 gate、`:436` 调 `TransportFailure()`）。
- **触发**：`Prewarm()` 中 `warmup` 阶段抛异常（如 `SendCommandAsync` 写管道失败、`ReadProtocolLineAsync` 读超时/子进程提前退出）→ `:270 catch` → `:274` 在 **gate 之外**执行 `DisposeServer()`（该方法本身无锁，`:701-705` 就是 `s_server?.Dispose(); s_server = null;`）。
- **竞态窗口**：另一线程在 `:313` 取得 `s_serverGate` 后、`:319` 读取 `s_server` 之前，若 `:274` 抢先执行，则 `s_server` 变 `null` → 走新建分支（`EnsureServerAsync` 重建），不崩；但**已释放的实例仍被返回的引用持有**的场景存在于 `ShowMenuAsync`：`:313` 取 gate 后已拿到非 null 引用，随后 `Prewarm` 的 `:274` 将该实例 `Dispose()`（关管道、杀进程），`ShowMenuAsync` 继续用这条已死的管道写 `menu` 命令 → `SendCommandAsync` 抛 → `:430 catch` → `:436 TransportFailure()` 记一次失败并退休该代 server。
- **影响**：**不会崩溃、不会丢数据**；后果是「一次菜单打开失败 + 多记一次连续失败计数（3 次即触发退休重建）」，即 R19-S7-03 所描述的用户可见症状（菜单没弹出）。因为 `Prewarm` 与用户手势之间存在秒级间隔，且需恰好落在 `Release` 与 `DisposeServer` 之间的微秒级窗口，**实际触发概率极低**，故置信度评为「低」。
- **根因**：`DisposeServer()` 是「无锁公共释放原语」，被两种调用方共用：持锁的（`:350/364/375/395/405/418/432`，正确）与不持锁的（`:274` 与 `:95` 静态构造函数的 `ProcessExit` 处理器）。不持锁的调用方把「清引用」与「释放实例」合并成一个非原子操作。
- **修法**：把 `Prewarm` 的失败清理改为在 gate 内执行：
  ```csharp
  // :267 之前不要释放；catch 分支内改为
  catch (Exception ex)
  {
      App.Log(...);
      // 仍在 gate 内：仅当当前实例仍是本次 warmup 的那个时才释放
      if (ReferenceEquals(s_server, server)) DisposeServer();
      return;
  }
  ```
  即：把 `s_serverGate.Release()` 移到 `try/catch` 之后（`:278` 处），catch 分支在 gate 内做「身份比对 + 释放」。同样的身份比对也应加到 `:95` 的 `ProcessExit` 处理器。
- **同根位点**：`ShellContextMenuProxy.cs:95`（静态构造函数注册的 `ProcessExit` → `DisposeServer()`，同样无锁）；`ShellContextMenuProxy.cs:701-705`（`DisposeServer` 本身不校验 `s_server` 身份，任何调用方都能释放别人正在用的实例）。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern 's_serverGate\.(Wait|Release)|DisposeServer\(\)'`，对照 `:255/:267/:274` 与 `:313/:436` 的调用序。

---

### R19-S7-02 · P3 · 置信度：中

- **位置**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:845-867`（`SendCommandAsync`，取消分支 `:858-866`）。
- **触发**：`CancelOpenMenu`（`:199-215`，`:208`）对 `SendCommandAsync` 传入的 `CancellationToken` 触发取消，而 `StreamWriter`（`AutoFlush = true`，按行刷新）此时已把半条命令写进管道缓冲区 / 已进入 `WriteAsync` 但未落盘。
- **影响**：取消后该 server 实例**未被标记为不可复用**（`DisposeServer()` 未调用），下一次 `SendCommandAsync` 复用同一 `StreamWriter`；`StreamWriter` 的 `FlushAsync` 被取消时**不保证**缓冲区已排空，残留字节可能在下一次写入时被一起刷出，导致子进程读到 `menumenu\t...` 这类畸形行 → `splitn` 解析失败 → 该轮 `menu` 命令被丢弃（子进程侧 `main.rs` 对畸形行是忽略/记错，不退出）。
- **为何不定 P2**：子进程 `main.rs` 有**专用线程排空 stdin**（`main.rs` 的命令读取循环），管道缓冲区（默认 4 KB）在两次菜单之间必然被排空，`WriteAsync` 阻塞到被取消的概率极低；且 `menu` 命令仅约 100-200 字节。故实际触发需要「取消恰好发生在写入中途」，概率低。
- **根因**：`SendCommandAsync` 把「取消」当作「本次调用作废」，而协议层没有「作废即退役」的约束——半写状态对行协议是不安全状态。
- **修法**：`catch (OperationCanceledException)` 分支中先 `DisposeServer()`（在 gate 内做身份比对）再 `throw`；或给 `StreamWriter` 外层加「写入失败/取消即标脏」标志，脏实例不再被 `EnsureServerAsync` 复用。
- **同根位点**：`:869-909`（`ReadProtocolLineAsync`）的取消分支同理——读到半行后取消，残留字节会污染下一轮的 `ReadLineAsync`（`StreamReader` 已缓存的部分行不会被丢弃）。这是同一根因的另一半，二者需一并修。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern 'OperationCanceledException|AutoFlush|SendCommandAsync'`。

---

### R19-S7-03 · P3 · 置信度：高

- **位置**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:975-976`（`ParseProtocolLine` 的 `case "warm":`）与 `:261-263`（`Prewarm` 只接受 `Warm`/`Shown`）。
- **触发**：子进程 warmup 失败时输出 `warm err <detail>`（`native/deskbox-thumbnail-proxy/src/main.rs:1959-1963`，失败分支带 `err` 标记）。
- **影响**：C# 侧 `ParseProtocolLine` 对 `warm` 行**只解析首 token**，把 `warm err ...` 归一成 `ServerReply.Warm`（不带错误信息）；`Prewarm` 在 `:261-263` 判定「拿到 Warm 即视为预热成功」并记 `LogVerbose`，**子进程报告的错误被静默丢弃**。此后用户第一次右键时，若 shell 扩展初始化本就失败，表现为「第一次菜单没弹出、第二次才正常」，而日志里没有任何 warmup 失败的线索。
- **根因**：协议里 `warm` 有两种语义（成功/失败），C# 侧只建模了一种；`err` 后缀被 `Split('\t')[0]` 丢掉。
- **修法**：`ParseProtocolLine` 对 `warm` 行检查第二个 token 是否为 `err`，是则返回新增的 `ServerReply.WarmFailed`（携带 detail），`Prewarm` 对其记 `LogWarning` 并可选择退役该 server。
- **同根位点**：`:943-980` 整体把 `ready`/`shown`/`bye` 的未知情况都归到 `FailedExitCode = 3`（`:63-71`），使「协议错位」与「子进程真失败」共用同一错误码，排障时无法区分。建议一并引入 `ProtocolDesync` 独立码。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern 'case "warm"'`；`Select-String -Path native\deskbox-thumbnail-proxy\src\main.rs -Pattern '"warm'`。

---

### R19-S7-04 · P3 · 置信度：低

- **位置**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:135-152`（`ShowAsync` 的 `pending`/`cancel` 登记）与 `:199-215`（`CancelOpenMenu` 发 `cancel`）。
- **触发**：用户在 `ShowAsync` 已登记 `pending` 但 `ShowMenuAsync` 尚未把首轮 `menu` 命令写入管道之前，触发了「点击别处 / 失焦」→ `CancelOpenMenu` 立即写 `cancel`。
- **影响**：子进程按序读取命令，`cancel` 先于 `menu` 到达 → `cancel` 作用于「尚不存在的菜单」（no-op）→ 随后 `menu` 到达并**正常弹出菜单**，而 C# 侧已把 `pending` 清空/置取消。结果是「用户已经点走了，菜单仍然弹出来」，且 C# 不再持有该轮的状态（`CancelOpenMenu` 只写命令、不等回复），后续关闭依赖子进程自身的失焦处理。
- **为何不定 P2**：子进程对菜单有 `WM_ACTIVATE`/失焦自动关闭逻辑，且 `cancel` 到 `menu` 的间隙是「一次 `Task.Yield()` + 若干 `await`」，实际是微秒级；用户手势无法落在其中。`ShowAsync` 的 `:118-123` 注释也记录了这里曾为规避 UI 线程冻结而引入 `Task.Yield()`，说明该间隙是已知的。
- **根因**：`cancel` 是无序信号，协议没有「轮次序号」，子进程无法判断 `cancel` 属于哪一轮。
- **修法**：给命令加轮次前缀（`menu\t{gen}\t...` / `cancel\t{gen}`），子进程记录当前轮次并忽略过期 `cancel`；或在 C# 侧把 `cancel` 也走「同一条写锁 + 排队」，保证 `cancel` 必然晚于同轮的 `menu`（`SendCommandAsync` 已有 `_writeGate`，需确保 `ShowAsync` 先入队再允许取消）。
- **同根位点**：`:77` 的 `InteractionTimeout`（10 分钟）与 `:199-215` 的取消路径共同构成「菜单可能长时间挂着」的状态机，二者都缺少轮次标识。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern 's_menuInFlight|CancelOpenMenu|InteractionTimeout'`。

---

### R19-S7-05 · P3 · 置信度：高

- **位置**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:897-902`（`ReadProtocolLineAsync` 把子进程 stdout 的每一行原样写入 `App.Log`）。
- **触发**：子进程（`deskbox-thumbnail-proxy`）或其加载的**第三方 shell 扩展**向 stdout 打印任意内容。shell 扩展是第三方代码，`printf`/`OutputDebugString` 到 stdout 的行为完全不受控。
- **影响**：① 这些行被当作「协议行」逐行记入应用日志（`:897-902` 在 `ParseProtocolLine` 之前无条件记录），造成日志污染与体积无界增长；② 若第三方输出量极大（循环打印），日志写入成为热路径，可能拖慢菜单弹出（日志调用在 UI 手势的关键路径上）。
- **根因**：把「子进程 stdout」当作可信的协议通道，同时对它做了无条件的全量日志镜像。
- **修法**：只对 `ParseProtocolLine` 识别出的**已知 token** 记日志（`ready`/`shown`/`result`/`warm`/`bye`），未识别行按「丢弃 + 计数」处理（超过 N 行记一次汇总警告）。
- **同根位点**：`:943-980` 的解析器对未识别行返回 `FailedExitCode`，与 `:897-902` 的全量日志叠加后，一次第三方输出洪水会同时污染日志并触发失败计数 → 可能连带触发 3 次连续失败退休（与 R19-S7-03 的退休机制耦合）。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern 'ReadProtocolLineAsync|App\.Log' -Context 0,3`。

---

### R19-S7-06 · P3 · 置信度：中

- **位置**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:911-941`（`ProxyServer.Dispose`）、`:804-832`（`ProcessId`/`HasExited` 的 catch-all）。
- **触发**：① `Dispose()` 被两个线程同时调用（`Prewarm` 的 `:274` 与 `ShowMenuAsync` 的 `:432` 可并发）；② 子进程已退出时调 `Kill()`；③ 查询 `ProcessId` 时进程已退出。
- **影响**：① `_disposed` 标志的检查与设置不在同一临界区（非原子），两线程可同时进入释放体 → `Kill()`/`Dispose()` 对同一 `Process` 重复调用（`Kill` 抛 `InvalidOperationException`、`Dispose` 幂等），异常被 `:920-935` 的两处空 `catch` 吞掉，因此**不崩**，但「释放到底成功没有」无任何记录；② `HasExited` 的 catch-all 把「查询失败」当成「已退出」，`ProcessId` 的 catch-all 把异常当 `0` 返回——上层拿到 `0` 会静默跳过 `GrantForegroundTo`（前台授权失败 → 菜单出现但不可交互/在错误 z-order）。
- **根因**：「已释放/已退出」是**三态**（活着 / 已退出 / 查询失败），代码用两态（bool）建模，把「未知」并入「已退出」。
- **修法**：`Dispose` 用 `Interlocked.Exchange(ref _disposed, 1) != 0` 做单次进入；两处空 `catch` 至少记 `LogVerbose`；`ProcessId` 查询失败返回 `int?` 而非 `0`，让 `GrantForegroundTo` 的调用方能区分「无需授权」与「无法授权」。
- **同根位点**：`:804-832` 的 `try/catch` 包住了 getter 整体；`Prewarm`/`ShowMenuAsync` 两个释放入口（见 R19-S7-01）。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern '_disposed|HasExited|ProcessId'`。

---

### R19-S7-07 · P3 · 置信度：高

- **位置**：`src/DeskBox/Helpers/ShortcutNativeBackend.cs:1017`（`CaptureDiagnosticState`），其中 `:1029` 调 `ReadPeArchitecture(modulePath)`（实现 `:1171`）、`:1030` 调 `ComputeSha256(modulePath)`（实现 `:1208`）。
- **触发**：任何一次诊断快照采集（诊断页刷新 / 支持包导出）。
- **影响**：`ComputeSha256` 同步读入**整个 `deskbox_native.dll`**（生产 AOT 包中为数百 KB 至 MB 级）并计算哈希，`ReadPeArchitecture` 再开一次文件流读 PE 头。两者都在调用线程同步执行，且**每次采集都重复**。在诊断页这种可能被反复触发的路径上，造成可感知的卡顿；AOT 单文件/打包场景下 DLL 可能位于慢速路径（安装目录、甚至网络盘）。
- **根因**：诊断快照把「一次性静态元数据」当作「每次都要重算的实时数据」，且没有缓存。
- **修法**：以 `(modulePath, 文件最后写入时间, 文件长度)` 为键缓存 `(peArch, sha256)`；或在后台线程异步填充，快照先返回 `null` 再由 UI 更新。
- **同根位点**：`ShortcutNativeBackend.cs:1017-1100` 的整个快照构造都是同步阻塞式；`moduleExists` 的 `File.Exists` 与后续读取之间存在 TOCTOU（文件在两次调用间被替换/删除时，`sha256` 与 `peArch` 可能来自不同文件版本）——诊断信息自相矛盾。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShortcutNativeBackend.cs -Pattern 'CaptureDiagnosticState|ComputeSha256|ReadPeArchitecture'`。

---

### R19-S7-08 · P3 · 置信度：高

- **位置**：`src/DeskBox/Helpers/ShortcutNativeBackend.cs:1017` 起（`CaptureDiagnosticState`）使用常量 `AbiVersion`（声明于 `:147`，`internal const uint AbiVersion = 2`）。
- **触发**：诊断快照报告 `AbiVersion` 字段。
- **影响**：该字段报的是**编译期期望值**，不是从已加载模块**实测**得到的值。若模块加载路径走了「ABI 探测失败但功能降级」的分支（`_abiVersion` 未赋值），快照仍显示 `AbiVersion = 2`，会误导排障者认为「ABI 已协商成功」。属于**静默误导**类缺陷。
- **根因**：诊断字段的语义（期望 vs 实测）在实现时未区分。
- **修法**：改为 `loaded ? _probedAbiVersion : (uint?)null`，并把「期望值」另立字段 `ExpectedAbiVersion`；两者不一致时在快照里显式标记。
- **同根位点**：同快照内的 `loaded` 标志本身来自 `TryGetCachedDefault`（不触发加载），语义是「当前是否已加载」而非「是否可加载」——字段命名与语义需一并澄清。
- **取证方式**：`Select-String -Path src\DeskBox\Helpers\ShortcutNativeBackend.cs -Pattern 'AbiVersion'`。

---

### R19-S7-09 · P3 · 置信度：中

- **位置**：`src/DeskBox/Services/CompositorClockBoostCoordinator.cs:83`：`_ = Win32Helper.TrySetHighResolutionTimer(enabled);`（`TrySetHighResolutionTimer` 定义于 `src/DeskBox/Platform/Win32Helper.cs:127`，内部调 `timeBeginPeriod/timeEndPeriod`）。
- **触发**：`timeBeginPeriod(1)` 失败（系统资源耗尽、被策略禁止、或 `winmm` 调用被沙箱拦截）。
- **影响**：返回值被 `_ =` 丢弃，失败**完全静默**：动画仍按 60Hz 节奏运行但系统定时器未提升精度，表现为掉帧/节奏抖动，且没有任何日志线索。这是「性能降级不可观测」类缺陷。
- **为何不定 P2**：功能不失效（动画照常），只是精度降级；`timeBeginPeriod` 在现代 Windows 上失败极罕见。
- **根因**：`ReferenceCountedToggleLeasePool` 的 `_setEnabled` 是 `Action<bool>`（无返回值），把「可失败的 Win32 调用」适配成「无返回的开关」，失败信息在适配层被丢弃。
- **修法**：把 `_setEnabled` 改为 `Func<bool, bool>`，池在 `0→1` 失败时记 `LogWarning` 并在 `1→0` 时跳过 `timeEndPeriod`（避免对未成功的 `timeBeginPeriod` 做配对调用，虽然 `timeEndPeriod` 对未配对的调用是安全的）。
- **同根位点**：同文件 `:80` 的 `_ = Win32Helper.TrySetCompositorClockBoost(enabled);` 完全同构（`DCompositionBoostCompositorClock` 失败被静默）；`src/DeskBox/Platform/Win32Helper.cs:114` 的 `return DCompositionBoostCompositorClock(enabled) >= 0;` 是唯一保留返回值的地方，但调用方丢弃了它。
- **取证方式**：`Select-String -Path src\DeskBox\Services\CompositorClockBoostCoordinator.cs -Pattern '_ = Win32Helper'`。

---

### R19-S7-10 · P2 · 置信度：中

- **位置**：`src/DeskBox/Platform/Win32Helper.cs:2631-2658`（`[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct DEVMODE`）；`dmSize` 赋值点 `:2934`（`dmSize = (short)Marshal.SizeOf<DEVMODE>()`）与 `src/DeskBox/Platform/Win32Helper.DisplayTiming.cs:205`；P/Invoke 声明 `:2744-2749`（`EnumDisplaySettingsW`，`ref DEVMODE`）。
- **触发**：`GetDisplayRefreshRateForWindow`（`:2909`）或 `DisplayTiming` 的 `EnumDisplaySettings` 回退路径被调用——即**每次需要确定显示器刷新率时**。
- **缺陷本体**：`DEVMODE` 只声明到 `dmDisplayFrequency` 为止，`Marshal.SizeOf<DEVMODE>()` = **188 字节**。Win32 的 `DEVMODEW` 在 `dmDisplayFrequency` 之后还有 8 个 DWORD（`dmICMMethod`、`dmICMIntent`、`dmMediaType`、`dmDitherType`、`dmReserved1`、`dmReserved2`、`dmPanningWidth`、`dmPanningHeight`），全尺寸 **220 字节**；MSDN 对 `EnumDisplaySettingsW`/`ChangeDisplaySettingsExW` 均要求 `dmSize = sizeof(DEVMODEW)`。本实现把 `dmSize` 填成 188，**违反文档契约**。
- **影响（两种可能，静态无法区分）**：
  1. **API 按 `dmSize` 校验并返回 `FALSE`** → `:2936-2938` 走 `DefaultRefreshRateHz`（60），`:206-208` 同理。后果是**在 120/144 Hz 显示器上静默按 60 Hz 调度动画**——而这条回退路径存在的理由正是「远程桌面/旧显示栈」（`DisplayTiming.cs:187` 注释），恰是最可能出现高刷屏 + 旧栈组合的场景。功能不崩，但用户可感知的掉帧/节奏不齐，且**无任何日志**（`:2744` 的 `DllImport` 也没有 `SetLastError = true`，失败原因不可查）。
  2. **API 忽略 `dmSize` 按全尺寸写入** → `ref DEVMODE` 的 marshaler 只分配 188 字节原生缓冲，user32 写入 220 字节 → **每次调用越界写 32 字节**，属堆破坏（P0 级）。
- **为何定 P2 而不是 P0**：情形 2 需要 user32 无视 `dmSize` 直接按 `sizeof(DEVMODEW)` 写，这与「`dmSize` 存在的目的就是让调用方声明缓冲区大小」相矛盾；而 20 年来 pinvoke.net 上流传的正是这种 188 字节截断版 `DEVMODE` 且被广泛报告「可用」，说明主流 Windows 上更可能是「接受并只写到 188」或「接受并忽略尾部」。**我无法静态证明是 1 还是 2，因此按「已证实的功能缺陷（契约违反 + 静默降级）」定 P2，并把 P0 可能性写在这里供上层用实测排除。** 排除方法见 §6：一次 `Marshal.SizeOf<DEVMODE>()` 打印 + 一次 `EnumDisplaySettings` 返回值的日志即可定案。
- **根因**：截断式 `DEVMODE` 是网上流传的「够用就好」模板，被直接复制进来；`dmSize = Marshal.SizeOf<DEVMODE>()` 这种「自洽写法」让结构体尺寸与 API 期望值永久解耦——**改结构体的人不会想到要去改 `dmSize`，而 `Marshal.SizeOf` 会自动跟随，从而永远自洽地错误**。
- **修法**：补齐尾部 8 个字段使 `Marshal.SizeOf<DEVMODE>() == 220`：
  ```csharp
  public int dmICMMethod;
  public int dmICMIntent;
  public int dmMediaType;
  public int dmDitherType;
  public int dmReserved1;
  public int dmReserved2;
  public int dmPanningWidth;
  public int dmPanningHeight;
  ```
  并加一条断言 `Debug.Assert(Marshal.SizeOf<DEVMODE>() == 220)`（或单测），把「220」这个 Win32 常量固化成可回归的契约。同时给 `:2744` 的 `DllImport` 补 `SetLastError = true`，失败时记 `Marshal.GetLastWin32Error()`。
- **同根位点**：`Platform/Win32Helper.DisplayTiming.cs:205`（同一结构体、同一 `dmSize` 写法）；`Win32Helper.cs:2670-2683` 的 `DISPLAY_DEVICEW` 结构体本身尺寸正确（840 字节），但其 `cb` 字段是否在每次调用前重置需在该调用点复核（不在本次立案范围）。**注意 `DEVMODE` 的字段顺序/联合体建模是正确的**（`dmPosition`+`dmDisplayOrientation`+`dmDisplayFixedOutput` 共 16 字节，与 Win32 的 union 最大成员一致），问题**只在尾部缺失 8 个 DWORD**，因此不要误改前面的字段。
- **取证方式**：
  ```powershell
  Select-String -Path src\DeskBox\Platform\Win32Helper.cs -Pattern 'struct DEVMODE' -Context 0,30
  Select-String -Path src\DeskBox\Platform\Win32Helper.cs -Pattern 'Marshal.SizeOf<DEVMODE>'
  Select-String -Path src\DeskBox\Platform\Win32Helper.DisplayTiming.cs -Pattern 'Marshal.SizeOf<DEVMODE>'
  # 结构体字段计数：期望 15 个字段（当前）→ 修法后 23 个字段
  ```

## 3 观察项（不立案）

1. **空 `catch` 聚集**：`NativeDropTarget.cs` 16 处、`IconHelper.cs` 10 处。抽样阅读显示均为「尽力而为」语义（如 `Marshal.Release` 失败、图标缓存清理失败），符合 COM/资源释放的惯例；但密集空 `catch` 会掩盖真实故障。建议至少对「释放类」空 catch 加 `LogVerbose`，成本极低。
2. **`ShortcutNativeBackend.cs` 的三套失败构造器**（`CallFailure` / `WriteCallFailure` / `UiResolveCallFailure`）各自用位置参数填 20/15/10 个字段。已逐参数核对，当前全部正确；但位置参数 + 大量同类型 `int` 字段是**高危维护形态**——任何一次字段增删都会静默错位（编译器只查类型不查语义）。建议改为命名参数或 `with` 表达式。
3. **`FailedExitCode = 3` 一码多用**（`ShellContextMenuProxy.cs:63-71`）：既表示「协议错位」，又被 `ParseProtocolLine`（`:950-976`）用于 `ready`/`shown`/`bye`/`warm` 的所有未知情况。排障时无法区分。
4. **`ShowAsync` 的 `Task.Yield()`**（`:118-123`）：注释明确记录了「不加会冻结 UI 线程」的历史原因，属于**有意的设计约束**，不建议后续清理者移除。建议把该注释升级为 `// DO NOT REMOVE` 级别。
5. **`Helpers/**` 无 P/Invoke**：本层是纯托管层，Win32 边界集中在 `Platform/**` 与 `Controls/ScreenshotAnnotationRasterizer.cs`。这一分层本身是健康的，建议在架构文档中显式声明「`Helpers/` 禁止出现 `DllImport`」，把当前事实固化为约束（可加一条 CI grep 断言）。
6. **`ScreenshotAnnotationRasterizer.cs` 未被 git 跟踪**（`??`）：1,406 行、12 处 P/Invoke 的新文件尚未纳入版本控制，若在提交前丢失将无法恢复。建议上层确认其归属并尽快 `git add`。

---

## 4 契约与架构隐患（含已排除候选）

### 4.1 已核实为正确的 ABI 契约（反向求证后排除，不计立案）

以下每条都先假设「可能错位/泄漏」再逐项推翻，保留证据以便复核：

| 候选隐患 | 求证结论 | 证据 |
|---|---|---|
| 结构体字段顺序/尺寸与 Rust 不一致 | **排除**。9 个结构体逐字段同序同型：`NativeUtf16Buffer`=16B、`NativeReadRequest`=144B、`NativeReadResult`=136B、`NativeResolveRequest`=192B、`NativeWriteRequest`=144B、`NativeWriteResult`=96B、`NativeUiResolveRequest`=64B、`NativeUiResolveResult`=64B，与 `lib.rs:163-276` 一致 | `ShortcutNativeBackend.cs:838-1010` vs `native/deskbox-native/src/lib.rs:163-276` |
| 调用约定不匹配（Cdecl vs stdcall） | **排除**。C# 用 `delegate* unmanaged[Cdecl]`（`:180-185`、`:200-205`），Rust 用 `extern "C"`；x64/ARM64 上 C ABI 唯一，x86 上 cdecl 与 `extern "C"` 默认一致 | 同上 |
| `fixed` 未覆盖全部缓冲区 → GC 移动 | **排除**。`:550-555`（read/resolve 路径）与 `:355`（ui resolve）、`:448-476`（write 路径）的 `fixed` 块覆盖全部 6 个非托管缓冲区，且跨越 `_resolve`/`_read`/`_write` 调用；`&readRequest`/`&result` 是栈上非托管局部变量，不受 GC 移动影响 | `:538-591`、`:448-476` |
| 信封字段（`struct_size`/`struct_version`）未校验 | **排除**。调用前预填（`:570-574`），返回后校验 `result.StructSize != sizeof(...) || result.StructVersion != StructVersion` → `CallFailure`（`:593-601`）；并交叉校验 `returnedStatus != result.Status`（`:603`），与文档「返回值必须始终等于 `result.status`」一致 | `:593-603` |
| `HResultNotAttempted` 常量与文档不符 | **排除**。C# `0x8000000A` == `docs/architecture/shortcut-native-abi-v2.md:163`「未尝试时写入 `0x8000000A`」 | `:147` 附近常量声明 |
| `resolve_no_ui` 的 `mode`/`timeout_ms` 前置条件违反 | **排除**。Rust 要求 `mode == STORED_RAW`（`lib.rs:1188-1190`）且 `timeout_ms > 0xFFFF` 拒绝（`lib.rs:1180`）；C# 传 `ModeStoredRaw`（`timeoutMs.HasValue` 时）且参数类型为 `ushort`，天然 ≤ 0xFFFF；`timeout_ms = 0` 在 `shortcut.rs:629-631` 表示「不设超时」，与 C# 的 `null` 语义对应 | `ShortcutNativeBackend.cs` resolve 分支 + `shortcut.rs:629-631` |
| 缓冲区容量契约违反（>32767） | **排除**。`IsValidInputValue` 上限 32767（文档规定），`TryDecode` 要求 `requiredChars ≥ 1 且 ≤ capacity`（StoredRaw 字段）或 `== 0`（未尝试字段），与文档「未尝试或读取失败的字段为 0」一致 | `ShortcutNativeBackend.cs` 校验/解码段 |

### 4.2 已核实为正确的资源配对（排除，不计立案）

| 候选隐患 | 求证结论 | 证据 |
|---|---|---|
| COM 回调接口未配对 `AddRef`/`Release` | **排除**。`ComInterfaceMarshaller` 的 `AddRef`/`Free` 成对（`NativeDropTargetComInterop.cs:85-93`、`:101-122`）；`Marshal.AddRef`/`Marshal.Release` 在 `NativeDropTarget.cs:856`/`:894` 与 `:1322`/`:1409` 成对 | 同上 |
| GDI 对象泄漏（DC/位图/字体） | **排除**。`ScreenshotAnnotationRasterizer.cs:1154-1291` 在 `try/finally` 内：`CreateCompatibleDC`(:1161)/`DeleteDC`(:1341)、`CreateDIBSection`(:1205)/`DeleteObject`、`CreateFontW`(:1373)/`DeleteObject`(:1357)，`SelectObject` 前保存旧对象（`:1187`/`:1217`）并在 `:1270`/`:1280` 恢复后再删除新对象，顺序正确 | `:1154-1291`、`:1337-1404` |
| GDI 位图头结构体尺寸错误 | **排除**。`BitmapInfoHeader`（`:1294`）40 字节 + `BitmapInfo`（`:1310`）header-only 形式，对 `BI_RGB`/32bpp 是合法的（`bmiColors` 长度可为 0） | `:1294-1330` |
| `DrawText`/`TextOut` 越界写 | **排除**。`TextOutW`(:1391)/`GetTextExtentPoint32W`(:1400) 路径在 `:962-981` 对每个目标像素做边界检查 | `:962-981` |
| 图标缓存无界增长 | **排除**。`IconHelper.cs:58-97` 与 `:2878-2970` 有 `MaxIconCacheEntries` + LRU + 字节预算三重上限 | 同上 |
| 引用计数开关失衡（`timeBeginPeriod` 泄漏） | **排除**。`ReferenceCountedToggleLeasePool`（`CompositorClockBoostCoordinator.cs:13-88`）在 `0→1` 才 `_setEnabled(true)`、`1→0` 才 `_setEnabled(false)`，`Lease.Dispose` 用 `Interlocked.Exchange` 保证幂等；`_leaseCount <= 0` 有下溢保护（`:52`） | 同上 |

### 4.3 子进程协议契约（排除）

- 命令语法：C# `"menu\t" + x + "\t" + y + "\t" + theme + "\t" + path [+ "\t" + label]`（`ShellContextMenuProxy.cs:335-343`）↔ Rust `splitn(5, '\t')`（`main.rs:2140-2163`）。**制表符不可能出现在 Windows 路径中**（Win32 文件名禁用字符含 0-31），故 `path` 不含分隔符的假设成立；唯一理论风险是**本地化 label**（重命名项文案）若被译者加入制表符会破坏分列——建议在 `Strings/*.json` 校验脚本中禁止 label 含 `\t`。
- 回复 token 与退出码：`ready`/`shown`/`result`/`warm`/`bye`（`main.rs:1915/1959-1963/1984/1999-2028/2038`）↔ `ParseProtocolLine`（`ShellContextMenuProxy.cs:943-980`）；退出码 0/2/3/5/6/7/8 两侧一致；退休阈值 50 个菜单 / 连续 3 次失败（`main.rs:106-107`、`:2035-2040`）↔ `Generation`/`bye` 处理。**无协议错位类缺陷。**

### 4.4 第二组 ABI：Rust 四边界 + COM 结构体（已核对，排除）

除 `ShortcutNativeBackend` 之外，`Helpers/**` 还有 **12 处** `[StructLayout]` 属于同一套「`struct_size`/`struct_version` 信封 + `NativeUtf16String` + `[u64; 4] reserved`」ABI。逐字段与 `native/deskbox-native/src/lib.rs:306-440` 对照，**全部一致**：

| C# 结构体 | 位置 | Rust 对应 | 尺寸（两侧一致） | 结论 |
|---|---|---|---|---|
| `NativeMusicVolumeRequest` | `MusicVolumeNativeBackend.cs:267-281` | `DeskBoxMusicVolumeRequestV1`（`lib.rs:308-317`） | 4×u32 + 2×Utf16(16) + f64 + [u64;4] = **88** | 字段顺序、类型、8 字节对齐尾部全部一致 |
| `NativeMusicVolumeResult` | `MusicVolumeNativeBackend.cs:283-306` | `DeskBoxMusicVolumeResultV1`（`lib.rs:321-339`） | 14×u32/i32(56) + 2×f64 + [u64;4] = **104** | 一致（`SystemVolume` 恰好落在 8 字节边界） |
| `NativeExplorerShellLaunchRequest` | `ExplorerShellLaunchNativeBackend.cs:230-244` | `DeskBoxExplorerShellLaunchRequestV1`（`lib.rs:343-352`） | 4×u32 + 3×Utf16(48) + [u64;4] = **96** | 一致 |
| `NativeExplorerShellLaunchResult` | `ExplorerShellLaunchNativeBackend.cs:246-...` | `DeskBoxExplorerShellLaunchResultV1`（`lib.rs:356-372`） | 14×u32/i32(56) + [u64;4] = **88** | 一致 |
| `NativeQuickAccessRequest` | `QuickAccessNativeBackend.cs:252-266` | `DeskBoxQuickAccessRequestV1`（`lib.rs:376-385`） | 4×u32 + 3×Utf16(48) + [u64;4] = **96** | 一致 |
| `NativeQuickAccessResult` | `QuickAccessNativeBackend.cs:268-...` | `DeskBoxQuickAccessResultV1`（`lib.rs:389-411`） | 20×u32/i32(80) + [u64;4] = **112** | 前 16 个字段逐个对齐一致 |
| `NativeRecycleBinRequest` | `RecycleBinNativeBackend.cs:208-222` | `DeskBoxRecycleBinRequestV1`（`lib.rs:415-423`） | 4×u32 + 2×Utf16(32) + [u64;4] = **80** | 一致 |
| `NativeRecycleBinResult` | `RecycleBinNativeBackend.cs:223-...` | `DeskBoxRecycleBinResultV1`（`lib.rs:427-...`） | u32/i32 段 + [u64;4] | 头部字段一致（尾部未逐行核对，按 §1.3 记为部分覆盖） |
| `FILEDESCRIPTORW` | `NativeDropTarget.cs:68-84` | Win32 `shellapi.h` | `dwFlags`(4) + `clsid`(16) + `sizel`(8) + `pointl`(8) + `dwFileAttributes`(4) + 3×`FILETIME`(24) + 2×DWORD(8) + `cFileName[260]`(520) = **592** | 与 shellapi.h 一致；`Pack = 4` 在这里**不改变任何偏移**（所有成员自然对齐 ≤ 4），属冗余而非错误 |
| `POINT`/`SIZEL`/`POINTL` | `NativeDropTarget.cs:47-66` | Win32 `windef.h` | 8 / 8 / 8 | 一致 |

**值得上层注意的一个「非缺陷」判断**：`FILEDESCRIPTORW` 与 `SIZEL`/`POINTL` 上的 `Pack = 4` 看起来可疑（x64 上常见「Pack 错配」缺陷），但本结构所有成员的最大自然对齐就是 4，因此 `Pack = 4` 与默认布局等价。**不要把它当成缺陷去「修」**——改成默认 `Pack` 或 `Pack = 8` 都不会改变布局，但改动本身会带来无谓的回归风险。

---

## 5 统计

| 项目 | 数值 |
|---|---|
| 审查文件（模式扫描） | 57（`Helpers/**`）+ 5（`Platform/Win32Helper*.cs`）+ 1（rasterizer）+ 1（coordinator） |
| 逐行深读 C# | 约 3,800 行 |
| 交叉核验 Rust/文档 | 约 600 行 |
| 立案总数 | **10** |
| P0 / P1 / P2 / P3 | **0 / 0 / 2 / 8** |
| 置信度分布 | 高 4 条 = R19-S7-03、05、07、08；中 4 条 = R19-S7-02、06、09、10；低 2 条 = R19-S7-01、04 |
| 已排除候选（反向求证后不立案） | 23 项（§4.1 七项 + §4.2 六项 + §4.4 十项） |
| 观察项 | 6 项（§3） |
| 涉及文件 | `ShellContextMenuProxy.cs`（5 条：01-05）、`ShortcutNativeBackend.cs`（2 条：07-08）、`CompositorClockBoostCoordinator.cs`（1 条：09）、`Platform/Win32Helper.cs`（1 条：10）、`Win32Helper.cs:114`（1 条，09 同根） |


---

## 6 复核命令

以下命令均为**只读**，可直接在仓库根目录执行（PowerShell）。每条命令的输出应能对上报告中的行号。

```powershell
# 通用：确认工作区未被本次审查改动
git status --porcelain

# R19-S7-01 / 04 / 06：ShellContextMenuProxy 的 gate 与释放/取消路径
Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs `
  -Pattern 's_serverGate\.(Wait|Release)|DisposeServer\(\)|s_menuInFlight|CancelOpenMenu|InteractionTimeout'
# 期望：:95（ProcessExit）、:199-215（CancelOpenMenu）、:255/:267/:274（Prewarm）、
#       :313/:436（ShowMenuAsync）、:701-705（DisposeServer）

# R19-S7-02：取消分支未退役实例
Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs `
  -Pattern 'OperationCanceledException|AutoFlush|SendCommandAsync' -Context 0,4

# R19-S7-03：warm 失败被归一
Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern 'case "warm"'
Select-String -Path native\deskbox-thumbnail-proxy\src\main.rs -Pattern '"warm'

# R19-S7-05：stdout 全量入日志
Select-String -Path src\DeskBox\Helpers\ShellContextMenuProxy.cs -Pattern 'ReadProtocolLineAsync' -Context 0,8

# R19-S7-07 / 08：诊断快照同步哈希 + 常量 ABI
Select-String -Path src\DeskBox\Helpers\ShortcutNativeBackend.cs `
  -Pattern 'CaptureDiagnosticState|ComputeSha256|ReadPeArchitecture|AbiVersion'
# 期望：:147（const）、:1017（Capture）、:1029（PE）、:1030（SHA256）、:1171、:1208

# R19-S7-09：返回值被丢弃的开关
Select-String -Path src\DeskBox\Services\CompositorClockBoostCoordinator.cs -Pattern '_ = Win32Helper'
Select-String -Path src\DeskBox\Platform\Win32Helper.cs -Pattern 'TrySetHighResolutionTimer|DCompositionBoostCompositorClock'

# §1.2 分层事实：Helpers 层零 P/Invoke
(Select-String -Path src\DeskBox\Helpers\*.cs -Pattern 'DllImport|LibraryImport' | Measure-Object).Count   # 期望 0
(Select-String -Path src\DeskBox\Helpers\*.cs -Pattern 'StructLayout'   | Measure-Object).Count   # 期望 0（结构体在 ShortcutNativeBackend.cs 的嵌套 private struct 上，用全路径再查）
Select-String -Path src\DeskBox\Helpers\ShortcutNativeBackend.cs -Pattern 'StructLayout' | Measure-Object   # 期望 9

# §1.4 范围偏差：任务点名路径不存在
Test-Path src\DeskBox\Helpers\Win32Helper.cs              # False
Test-Path src\DeskBox\Helpers\WindowPlacementHelper.cs    # False
Test-Path src\DeskBox\Helpers\PersistenceFileMutations.cs # False
Get-ChildItem src -Recurse -File -Filter *.cs | Select-String -Pattern 'DEVMODE' | Measure-Object   # 期望 5（不是 0）

# R19-S7-10：DEVMODE 截断（188 vs 220）
Select-String -Path src\DeskBox\Platform\Win32Helper.cs -Pattern 'struct DEVMODE' -Context 0,30
Select-String -Path src\DeskBox\Platform\Win32Helper.cs -Pattern 'Marshal.SizeOf<DEVMODE>'
Select-String -Path src\DeskBox\Platform\Win32Helper.DisplayTiming.cs -Pattern 'Marshal.SizeOf<DEVMODE>'
# 字段计数：当前 15 个 public 字段（含 2 个 ByValTStr），期望修法后 23 个
(Select-String -Path src\DeskBox\Platform\Win32Helper.cs -Pattern 'public (short|int) dm' -Context 0,0 | Measure-Object).Count

# §3 观察项 1：空 catch 分布
(Select-String -Path src\DeskBox\Helpers\NativeDropTarget.cs -Pattern '^\s*catch\s*(\{\s*\}|$)' | Measure-Object).Count  # 期望 16
(Select-String -Path src\DeskBox\Helpers\IconHelper.cs      -Pattern '^\s*catch\s*(\{\s*\}|$)' | Measure-Object).Count  # 期望 10

# §4.2 GDI 配对
Select-String -Path src\DeskBox\Controls\ScreenshotAnnotationRasterizer.cs `
  -Pattern 'CreateCompatibleDC|DeleteDC|CreateDIBSection|SelectObject|DeleteObject|CreateFontW'

# §1.2 / §4.4：Helpers 层 24 处 StructLayout 的完整清单（7 个文件）
Get-ChildItem src\DeskBox\Helpers -Filter *.cs -File | Select-String -Pattern 'StructLayout' |
  ForEach-Object { "{0}:{1}" -f $_.Filename,$_.LineNumber }
# 期望：ShortcutNativeBackend 9、NativeDropTarget 4、ExplorerShellLaunch 2、MusicVolume 2、
#       NativeDropComDataReader 2、QuickAccess 2、RecycleBin 2、ShortcutHelper 1 = 24

# §4.4：Rust 侧对应结构体（lib.rs:306-440）
Select-String -Path native\deskbox-native\src\lib.rs -Pattern 'pub struct DeskBox(MusicVolume|ExplorerShellLaunch|QuickAccess|RecycleBin)\w*'

# §1.2：SafeHandle / async void / stackalloc 均为 0
(Select-String -Path src\DeskBox\Helpers\*.cs -Pattern 'SafeHandle'    | Measure-Object).Count
(Select-String -Path src\DeskBox\Helpers\*.cs -Pattern 'async void'    | Measure-Object).Count
(Select-String -Path src\DeskBox\Helpers\*.cs -Pattern 'stackalloc'    | Measure-Object).Count
```

---

## 7 自评

**做对了什么**

- 两个「历史空白」文件（合计 2,202 行）**逐段读完**，并对每一条 P0/P1 假设做了反向求证（§4 的 13 项排除清单），因此本报告「无 P0/P1」的结论有正面证据支撑，而非「没看见所以没有」。
- ABI 部分没有只信 C# 侧，而是把 `docs/architecture/shortcut-native-abi-v2.md` 与 Rust 实现 `lib.rs`/`shortcut.rs`/`main.rs` 三方对照，逐个结构体、逐个常量、逐个退出码核验——这是本轮唯一能真正证伪「布局错位/协议错位」的方法。
- 主动纠正了任务书里 4 处路径偏差（§1.4），并**没有停在「路径不存在 → 无审查对象」**：顺着 `Win32Helper` 的等价物找到 `Platform/Win32Helper.cs`，才在 `DEVMODE` 上拿到本轮唯一一条位于任务点名对象内的 P2（R19-S7-10）。
- **一次自我纠错值得记账**：我最初的 grep 把 `DEVMODE` 判成「全仓库零命中」，差点在台账里写下「无审查对象」。复核时用 `Get-ChildItem src -Recurse | Select-String` 重跑，命中 5 处（`Platform/Win32Helper.cs:2632/2749/2930/2934`、`Win32Helper.DisplayTiming.cs:205`）。**教训：`Select-String -Path <目录>` 与 `-Path <文件>` 的覆盖范围不同，结论性 grep 必须写明作用域并复跑一次。**

- **第二次自我纠错（更严重）**：我在 §1.2 初稿里写过「`Helpers/**` 内 `StructLayout` 总数为 0」，复核计数时实际是 **24 处、7 个文件**。这个错误本来会让台账漏掉 12 个 Rust ABI 结构体的整块审查面。修正后补做了 §4.4（10 项核对）。**教训：凡写「总数为 0」的结论，必须把计数命令的完整输出贴出来，而不是只贴结果。**

**不足（必须记账）**

1. **未达到 ≥10,000 行深读目标**。实际逐行深读约 3,800 行 C#，`IconHelper.cs`（2,994 行）、`NativeDropTarget.cs`（2,391 行）、`ShellThumbnailProxy.cs`（1,069 行）、`ShortcutHelper.cs`（865 行）只做了模式扫描 + 抽读。这 7,300 行是本轮**最大盲区**，尤其 `NativeDropTarget.cs` 是 COM 边界、`IconHelper.cs` 有 10 处空 catch——两者都值得下一轮专项。
2. **3 个结构体未核对**：`NativeDropComDataReader.cs:5,15`（`Pack` 未标注的 COM 结构体，需与 `IDataObject`/`FORMATETC` 对齐规则比对）、`ShortcutHelper.cs:823`（`CharSet = CharSet.Unicode`，疑为 `WIN32_FIND_DATAW` 类结构，未验证）。这 3 处是本次**唯一未闭合的布局面**。
3. **P2 置信度低**（R19-S7-01）。窗口是微秒级，我无法静态证明它真的被触发过；它的价值在于「根因清晰、修法便宜、能顺手修掉同一族的 `:95` 无锁释放」，而不是「一定会出事」。若台账要求 P2 必须可复现，建议降为 P3 并保留根因条目。
4. **R19-S7-04 属推断**。子进程对「早到的 cancel」的确切行为我是从 `main.rs` 的命令循环推断的，未逐行验证 `cancel` 在无菜单时的具体分支（该分支在 `main.rs` 深处）。已按低置信度标注。
5. **R19-S7-10 的运行时后果未实测**（按约束不得运行）。P2 与 P0 的分野（`EnumDisplaySettingsW` 是「拒绝」还是「越界写」）必须靠一次实测排除，见 §6。
6. **未验证「日志热路径」的实际成本**（R19-S7-05）。我没有读 `App.Log` 的实现，因此「拖慢菜单弹出」是推断而非实测。

**给下一轮的建议**

- S7 续作应专攻 `NativeDropTarget.cs`（2,391 行 COM 边界）与 `IconHelper.cs`（2,994 行 + 10 处空 catch），这两块是「模式扫描命中密度最高、逐行覆盖最低」的区域。
- 建议把「`Helpers/` 禁止 `DllImport`」「`Strings/*.json` 的 label 禁止含 `\t`」「`DEVMODE` 尺寸 == 220」三条固化为 CI/单测断言——当前它们只是事实与约定，没有守卫。
- `ScreenshotAnnotationRasterizer.cs` 尚未纳入 git（`??`），建议在下一轮开始前先确认归属，否则任何针对它的审查结论都可能随文件丢失而失效。
