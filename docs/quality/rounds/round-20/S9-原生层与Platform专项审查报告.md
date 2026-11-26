# Round 20 · S9 原生层（Rust）与 Platform/Win32 专项审查报告

- 审查对象：`native/` 全部 Rust crate、`src/DeskBox/Platform/`、`src/DeskBox/Helpers/*NativeBackend.cs`、`src/DeskBox/Helpers/ShellContextMenuProxy.cs`、`App.Aot*.cs` 冒烟面
- 审查方式：**纯静态**。未运行应用、未执行 `cargo build/check/test`、未修改任何源码/配置/脚本/测试
- 审查时间：2026-10-27
- 基线：工作树 HEAD 附近 `61213206 / 1ca0ef62 / 9ace3978`（`fix(review)` 系列），含 R19 整改批未提交改动

---

## 0 摘要

R20-S9 立案 **18 条**：**P0 = 0，P1 = 0，P2 = 3，P3 = 15**。

- **3 条 P2 全部为本轮新发现**，且都是"签名/协议/结果投递"层面的结构性问题，不是既有台账条目的复述：
  1. `R20-S9-01` — `InitializeProcThreadAttributeList` 的第 4 参 `PSIZE_T` 被声明成 `ref int`，原生侧向 4 字节局部变量写入 8 字节（`src/DeskBox/Platform/ShellUnelevatedLaunch.cs:86-92`、`:319-321`；同族死声明 `src/DeskBox/Platform/DragDropPermissionNativeMethods.cs:47-53`）。这正是任务书重点问题 ①「系统性复查其余结构体/签名，不只 DEVMODE」的命中项。
  2. `R20-S9-02` — 上下文菜单服务器路径用 TAB 做带内字段分隔、用 LF 做行终止，而代码注释断言"TAB 不能出现在 Windows 路径中"；该前提错误。一次性路径用 `ArgumentList` 逐参传递因而免疫 ⇒ AOT 常驻路径与兜底路径行为不一致（`src/DeskBox/Helpers/ShellContextMenuProxy.cs:331-343` 对 `native/deskbox-thumbnail-proxy/src/main.rs:2141-2168`）。
  3. `R20-S9-03` — `ShowAsync` 的 pending-request 接力把**新**菜单的 `MenuResult` 返回给**旧**调用的调用方，`MenuResult.CustomRename` 因此落到错误 item 上（`src/DeskBox/Helpers/ShellContextMenuProxy.cs:135-173` 对 `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:1052-1066`）。

- **15 条 P3** 中，**8 条是对 R19-S9 未整改条目的复核确认**（`R19-S9-03..11` 除 `R19-S9-01` 外全部在位，逐条给了当前行号），**7 条为本轮新增**（AOT 冒烟覆盖缺口、`ComVtable` 空指针面、`GlobalFree` 返回值类型漂移、剪贴板格式 ID 截断、Prewarm 门锁次序、`\\?\` 前缀对相对路径、AUMID 整改残留）。

- **R19 三处整改逐一核对结论**：
  - `DEVMODE` 补齐 → **已修且正确**（手算 220 字节，与 `DEVMODEW` 一致；`src/DeskBox/Platform/Win32Helper.cs:2631-2670`）。同族位点全量复查：本轮手算了 Platform 层 **31 个** 结构体，全部与 Win32 定义一致，未发现第二个布局缺陷。
  - JumpList AUMID 改 `int` HRESULT → **已修**，但 `SetLastError = true` 残留（`src/DeskBox/Platform/JumpListNativeMethods.cs:16-18`），HRESULT 型 API 不设 last-error，见 `R20-S9-10`。
  - 缩略图代理 `lpDirectory` 改 ANSI → **已修且实现正确**（`native/deskbox-thumbnail-proxy/src/main.rs:1634-1660`、`encode_ansi_path` `:2181-2205`）。

- **ABI 契约面**：`native/deskbox-native/src/lib.rs` 恰好 **10** 个 `#[unsafe(no_mangle)] extern "C"` 导出（`:1091/1097/1110/1147/1217/1256/1292/1331/1373/1415`），`DESKBOX_NATIVE_ABI_VERSION = 2`（`:16`），`DESKBOX_NATIVE_CAPABILITIES = 511`（`:34-42`）；`native/include/deskbox_native.h` `:501-524` 恰好 10 条声明、`:6` ABI 2、`:41` 能力掩码 511 —— **三方无漂移**。全仓 `catch_unwind` 计数 = 0，`native/Cargo.toml` dev/release 双 profile `panic = "abort"` ⇒ Rust panic 直接终止 `DeskBox.exe`，该契约靠"不 panic"维持而非兜底。

- **最值得复核的 3 条**（供 lead 排序）：`R20-S9-03`（错误 item 被重命名，用户可见的数据错改）、`R20-S9-01`（栈越界写，安全相关路径）、`R20-S9-02`（AOT 常驻路径与兜底路径行为不一致）。

---

## 1 覆盖率

### 1.1 Rust 原生层

| 文件 | 行数 | 覆盖方式 | 覆盖度 |
|---|---|---|---|
| `native/deskbox-native/src/lib.rs` | 3075 | 导出表逐条核对 + 输入校验面全量 grep（`is_valid_*`/`validate_*`/`capacity_chars`/`timeout_ms`）+ 单测索引 | 导出/校验/常量 100%，业务函数体 40% |
| `native/deskbox-native/src/shortcut.rs` | 901 | `:629-901` 全读（`resolve_flags`/`read_stored_raw`/`read_effective_diagnostic`/`capture_field`/`hresult_succeeded`/`is_dotnet_whitespace`）；写路径 `:419-444` 定向 | 95% |
| `native/deskbox-native/src/com_scaffold.rs` | 170 | 全读 | 100% |
| `native/deskbox-native/src/recycle_bin.rs` | 264 | 全读 | 100% |
| `native/deskbox-native/src/explorer_shell_launch.rs` | 276 | 全读 | 100% |
| `native/deskbox-native/src/quick_access.rs` | 495 | `:86-210`、`:300-455` 全读 + 全文结构 grep | 85% |
| `native/deskbox-native/src/music_volume.rs` | 703 | 仅沿用 R19 结论 + 常量/相位 grep | **25%（空白）** |
| `native/deskbox-thumbnail-proxy/src/main.rs` | 2916 | 协议侧 `:641-732`、`:1912-2205` 全读；`encode_wide/ansi_path` 全读；单测索引 | 协议/编码 100%，渲染/菜单构建 15% |
| `native/deskbox-audio-session-fixture/src/main.rs` | 8394B | 未读（测试夹具，不参与生产 ABI） | 0%（有意跳过） |
| `native/include/deskbox_native.h` | 23150B | 版本/能力宏、10 条导出声明、`*_SIZE_64` 常量 | 100%（契约面） |

### 1.2 `src/DeskBox/Platform/`（38 文件）

**全读 33 个**：`Win32Helper.ScreenCapture.cs`、`Win32Helper.SessionDisplayFont.cs`、`Win32Helper.DisplayTiming.cs`、`ShellUnelevatedLaunch.cs`、`ComVtable.cs`、`NativeDropDescriptionWriter.cs`、`ShellLinkVtableInterop.cs`、`ShellIconNativeMethods.cs`、`EverythingNativeMethods.cs`、`DragDropPermissionNativeMethods.cs`、`StorageMigrationNativeMethods.cs`、`StorageBusTypeHelper.cs`、`ShellRecycleBinInterop.cs`、`ChildProcessJob.cs`、`ChineseTextConverter.cs`、`JumpListNativeMethods.cs`、`Shell32NativeMethods.cs`、`AdvApi32NativeMethods.cs`、`Kernel32NativeMethods.cs`、`ClipboardNativeMethods.cs`、`HdropDataObjectNativeMethods.cs`、`ShellItemDragNativeMethods.cs`、`Ole32NativeMethods.cs`、`OleDropTargetNativeMethods.cs`、`FileOperationNativeMethods.cs`、`AotNativeDropWin32.cs`、`FileTransferNativeMethods.cs`、`ProcessDiagnosticsNativeMethods.cs`、`RemoteProcessMemoryNativeMethods.cs`、`QuickLookElevationNativeMethods.cs`、`ElevatedLaunchNativeMethods.cs`、`Win32Helper.AotHotkeySmoke.cs`（`sizeof(INPUT)` 调用点）、`Win32Helper.cs`（3639 行：声明面 + 结构体区 `:1060-2700` + 调用点全量 grep，**非逐行**）。

**未读 5 个**：`UiDispatch.cs`(19 KB)、`ShellOpenWithInterop.cs`(9.5 KB)、`NativeFileOpenDialog.cs`(7.2 KB)、`CallbackDepth.cs`(4.1 KB)、`NaturalStringComparer.cs`(1.1 KB)。

### 1.3 `src/DeskBox/Helpers/` 原生互操作面

**全读**：`ShortcutNativeBackend.cs`(1112)、`ShellContextMenuProxy.cs`(982)、`RecycleBinNativeBackend.cs`(284)、`MusicVolumeNativeBackend.cs`、`QuickAccessNativeBackend.cs`、`ExplorerShellLaunchNativeBackend.cs`。
**定向**：`ShortcutHelper.cs`（方法表 + `:594-657` 全读）、`ExplorerQuickAccessHelper.cs:1-160`、`DragDropPermissionService.cs:1040-1200`、`ExplorerShellLaunchService.cs:18-22/202-207`。
**未读**：`IconHelper.cs`(2705)、`ShellThumbnailProxy.cs`(977)、`NativeDropTarget.cs`(1909+)、`ShellClipboardHelper.cs`（均属 R19 其他段或本轮范围外）。

### 1.4 `App.Aot*.cs` 冒烟面（27 个 partial）

**抽查 5 个的入口点**：`App.AotShortcutSmoke.cs`、`App.AotRecycleBinSmoke.cs`、`App.AotShellSmoke.cs`、`App.AotMusicVolumeReadSmoke.cs`、`App.AotQuickAccessMutationSmoke.cs`。逐个核对它们调用的是**生产门面**（`ShortcutHelper.*`、`RecycleBinNativeBackend.Invoke`、`ExplorerQuickAccessHelper.*`、`MusicVolumeNativeBackend.*`）而非裸后端，见 §4.3。

**合计深读 ≈ 9,700 行**（Rust 2,400 + Platform 4,600 + Helpers 2,700）。

---

## 2 缺陷清单

### P2

#### R20-S9-01 · `InitializeProcThreadAttributeList` 的 `PSIZE_T` 被声明为 `ref int`（栈越界写）

- **位点**：`src/DeskBox/Platform/ShellUnelevatedLaunch.cs:86-92`（声明）、`:319-321`（调用）；同族 `src/DeskBox/Platform/DragDropPermissionNativeMethods.cs:47-53`
- **证据**：

  ```
  src/DeskBox/Platform/ShellUnelevatedLaunch.cs:88-92
      private static extern bool InitializeProcThreadAttributeList(
          IntPtr lpAttributeList,
          int dwAttributeCount,
          int dwFlags,
          ref int lpSize);          // ← 真实类型 PSIZE_T（x64 = 8 字节）

  src/DeskBox/Platform/ShellUnelevatedLaunch.cs:319-321
      int attributeListSize = 0;
      _ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeListSize);
      IntPtr attributeList = Marshal.AllocHGlobal(attributeListSize);
  ```

- **机理**：`InitializeProcThreadAttributeList` 的文档签名是 `BOOL InitializeProcThreadAttributeList(LPPROC_THREAD_ATTRIBUTE_LIST, DWORD, DWORD, PSIZE_T lpSize)`。首次以 `lpAttributeList = NULL` 调用时，原生侧把所需字节数写进 `*lpSize`（x64 上 8 字节）。`ref int` 让 P/Invoke 传一个指向 4 字节局部的指针，原生写 8 字节 ⇒ 越界 4 字节落在相邻栈槽。
- **影响**：`attributeListSize` 之后的 4 字节被覆盖。若该槽是活跃引用（`explorerHandle`、`attributeList` 的低/高半），后续 `CreateProcess` 的父进程属性会指向错误句柄或 `Marshal.AllocHGlobal` 尺寸失真。**实际是否显形取决于 JIT 的栈槽排布**：`int` 局部后常跟 4 字节对齐填充，故大概率"幸运无害"——这正是它至今未被发现的原因。**本条按"未定义行为位于启动非提权进程的安全相关路径上"定 P2，而非按"已观测到故障"定级**（推断，置信度中）。
- **同族位点**：`src/DeskBox/Platform/DragDropPermissionNativeMethods.cs:47-53` 是一份逐字相同的 `ref int lpSize` 声明；该文件内 `CreateProcess`/`StartupInfo` 无任何调用点（死声明），但修 `R20-S9-01` 时应一并改，避免下次被复用。
- **反向核对（确认不是误判）**：`UpdateProcThreadAttribute` 的 `cbSize` 在 `ShellUnelevatedLaunch.cs:101` 与 `DragDropPermissionNativeMethods.cs:62` 均为 `IntPtr`（= `DWORD_PTR`）✓；`StartupInfo.cb = Marshal.SizeOf<StartupInfo>()`（`:391-395`）配 `ExtendedStartupInfoPresent = 0x00080000`（`:407`）用的是 STARTUPINFOEXW 形状 ✓。缺陷只在第 4 参。
- **修复方向**：改 `ref IntPtr lpSize`（或 `out UIntPtr`），调用点用 `IntPtr attributeListSize = IntPtr.Zero` + `(int)attributeListSize`；两处同改。
- **来源**：本轮新发现（R19 与 R18 均未提及；R19 §6 曾断言"DEVMODE 是 R19 唯一结构体布局不一致"，本条是**签名**层面的同类问题，不在该断言的统计口径内）。

---

#### R20-S9-02 · 上下文菜单服务器路径以 TAB/LF 作带内分隔符，注释前提错误

- **位点**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:331-343`（构造命令）对 `native/deskbox-thumbnail-proxy/src/main.rs:2141-2168`（解析命令）、`:1933`（读行）
- **证据**：

  ```
  src/DeskBox/Helpers/ShellContextMenuProxy.cs:331-343
      // The trailing rename-label field is optional on the native side;
      // it is only sent when the caller localized one, and tabs cannot
      // appear in a Windows path so the field boundaries are stable.
      string command =
          "menu\t" +
          $"{screenX.ToString(CultureInfo.InvariantCulture)}\t" +
          $"{screenY.ToString(CultureInfo.InvariantCulture)}\t" +
          $"{MenuThemeToken()}\t" +
          normalizedPath;
      if (renameLabel is not null) { command += "\t" + renameLabel; }

  native/deskbox-thumbnail-proxy/src/main.rs:2144-2145
      // Tabs are invalid in Windows paths, so splitting on the next tab
      // cannot truncate a real path.
      let mut fields = payload.splitn(5, '\t');
  ```

- **机理**：`CreateFileW` 只拒绝 `\ / : * ? " < > |` 与 NUL；**0x01–0x1F 控制字符（含 TAB 0x09、LF 0x0A）在 NTFS 上合法且可创建**。因此：
  - 路径含 TAB ⇒ `splitn(5, '\t')` 在第一个 TAB 处把路径截断，余下片段被当成 `rename_label`；菜单对**不存在的截断路径**构建 ⇒ 构建失败或对错误目标弹菜单。
  - 路径含 LF ⇒ C# 写入的一整行在原生侧 `:1933` `read_line` 处被劈成两行；前半行成为一条被截断的 `menu` 命令，后半行命中 `:1971` 的 `else` 分支记 `ignored unexpected command line` 后丢弃。
- **双路径不一致（本条的核心）**：一次性兜底路径把每个参数作为独立 argv 元素传递，**不受任何分隔符影响** ——
  ```
  src/DeskBox/Helpers/ShellContextMenuProxy.cs:453-479（TryShowOneShotAsync）
      startInfo.ArgumentList.Add(path); ... startInfo.ArgumentList.Add(renameLabel);
  native/deskbox-thumbnail-proxy/src/main.rs:674-700（--context-menu 解析）
      顺序 path → screen_x → screen_y → [dark] → [rename_label]，逐参消费
  ```
  且 `:641` 用 `std::env::args_os()` ⇒ 非 ASCII / 特殊字符无损。故同一文件在常驻服务器路径下菜单失效、在一次性路径下正常。
- **可达性**：TAB/LF 文件名无法经 Explorer UI 创建，需脚本或其他工具创建；DeskBox 的 widget 展示的是用户目录内容，故"特定条件"成立但不常见。**定 P2（特定条件下功能受损 + 双路径静默不一致），非 P3，理由是代码注释把错误前提写成了契约，后续维护者会据此拒绝修**。
- **附带问题**：`renameLabel` 直接内插（`:342`）且只经过 `:126-128` 的 `Trim()`（只去首尾空白，不去内部换行）。当前唯一调用方传 `T("Common.Rename")`（`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:1059`），是本地化资源串，故现实不触发；但协议层没有转义/拒绝机制，翻译文件里出现换行即破坏协议。观察项（见 §3-O3）。
- **修复方向**：服务器协议改为长度前缀（如 `menu\t<x>\t<y>\t<theme>\t<pathLen>\t<path>[\t<labelLen>\t<label>]`），或改用 `std::env::args_os` 之外的独立 IPC 通道（命名管道 + 长度前缀帧）；无论哪种，都要在 C# 侧拒绝含 `\t`/`\n`/`\r` 的路径并直接走一次性路径。
- **来源**：本轮新发现。

---

#### R20-S9-03 · `ShowAsync` 的 pending-request 接力把新菜单的结果返回给旧调用的调用方

- **位点**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:135-173`；消费方 `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:1052-1066`
- **证据**：

  ```
  src/DeskBox/Helpers/ShellContextMenuProxy.cs:135-152
      if (Interlocked.CompareExchange(ref s_menuInFlight, 1, 0) != 0)
      {
          lock (s_pendingGate) { s_pendingRequest = new PendingRequest(normalizedPath, screenX, screenY, normalizedLabel); }
          CancelOpenMenu();
          return MenuResult.Cancelled;
      }
  src/DeskBox/Helpers/ShellContextMenuProxy.cs:156-173
      var current = new PendingRequest(normalizedPath, screenX, screenY, normalizedLabel);
      while (true)
      {
          MenuResult result = await ShowOneRequestAsync(current);
          ... next = s_pendingRequest; s_pendingRequest = null;
          if (next is null) { return result; }
          current = next.Value;          // ← 接力：继续显示 B 的菜单
      }
  ```
  ```
  src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:1052-1066
      ShellContextMenuProxy.MenuResult result = await ShellContextMenuProxy.ShowAsync(item.Path, screenX, screenY, T("Common.Rename"));
      if (result == ShellContextMenuProxy.MenuResult.CustomRename)
      {
          await RenameItemAsync(item);      // ← item 是调用方 A 的 item
      }
  ```

- **机理**：右击 item A 弹出菜单 A（调用方 A 持有 `s_menuInFlight` 并在 `while` 循环里 await）。此时右击 item B：调用方 B 的 CAS 失败 → 存 `s_pendingRequest = B` → `CancelOpenMenu()` → 立即返回 `Cancelled`（调用方 B 什么都不做）。菜单 A 因 cancel 返回 `Cancelled` → 调用方 A 的循环取到 `next = B` → 继续显示**菜单 B** → 用户在菜单 B 里点"重命名" → `ShowOneRequestAsync` 返回 `CustomRename` → `next is null` → **调用方 A 拿到 `CustomRename`** → `RenameItemAsync(item_A)` 执行。
- **影响**：用户对 item B 选择"重命名"，被重命名的却是 **item A**。重命名可逆（用户可改回），但属"对错误目标执行了用户操作"，且界面不显示任何提示（`Cancelled` 分支被当作"用户取消"，见 `:1067-1068`）。
- **可达性**：需要"菜单 A 仍开着时再次右击另一 item"，且随后在菜单 B 中选中重命名条目。代码注释 `:137-140` 明确把这一场景写成设计预期（"remember the request, so the new menu opens as soon as the old one is gone"），说明它不是异常路径。**前提是 widget 在原生菜单持有鼠标捕获期间仍能收到第二次右击** —— 该前提由 `:137-140` 的注释断言，我未能静态证明（推断，置信度中）。若该前提不成立，本条降为不可达的设计隐患。
- **同类第二个面**：若菜单 A 返回的是 `Invoked`（用户执行了 A 的某个 Shell 动词）而同时 `s_pendingRequest = B` 已就位，则 `result` 被 `while` 循环丢弃，调用方 A 拿到的是 B 的结果 —— 用户执行的操作结果被完全吞掉。
- **修复方向**：`PendingRequest` 携带一个"结果投递通道"（`TaskCompletionSource<MenuResult>`），让每个调用方拿到**自己那次请求**的结果；或让 B 的调用直接等待接力完成而不是返回 `Cancelled`。
- **来源**：本轮新发现。

---

### P3

#### R20-S9-04 · AOT 冒烟未覆盖 `WriteShellNamespaceShortcut` 与 `ReadEffectiveDiagnostic`

- **位点**：`src/DeskBox/Helpers/ShortcutNativeBackend.cs`（`WriteShellNamespaceShortcut`、`ReadEffectiveDiagnostic` 两个门面）；生产调用点 `src/DeskBox/Helpers/ShortcutHelper.cs:622`、`:636`、`src/DeskBox/Helpers/ShortcutHelper.cs:581`、`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:920`、`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ShortcutDrop.cs:187`、`src/DeskBox/Helpers/NativeDropTarget.cs:2032`、`src/DeskBox/Services/DragDropPermissionService.cs:1070`、`:1085`
- **证据**：把 `App.Aot*.cs` 全部 27 个 partial 与 6 个 `ShortcutNativeBackend` 门面逐一比对：

  | 门面 | 生产调用点 | `App.Aot*` 覆盖 |
  |---|---|---|
  | `ReadStoredRaw` | `ShortcutHelper.cs:288/298` | ✅ `App.AotShortcutSmoke.cs:165/178/205/214` |
  | `ResolveNoUi` | `ShortcutHelper.cs:94/104` | ✅ `App.AotShortcutSmoke.cs:186/193` |
  | `WriteShortcut` | `ShortcutHelper.cs:516/534`、`DragDropPermissionService.cs:1171/1191` | ✅ `App.AotShortcutSmoke.cs:160/173/204/213/257` |
  | `ResolveWithUi` | `ShortcutHelper.cs:441/450` | ✅ `App.AotShortcutSmoke.cs:283` |
  | **`WriteShellNamespaceShortcut`** | `ShortcutHelper.cs:622/636` | ❌ **零覆盖** |
  | **`ReadEffectiveDiagnostic`**（`Mode = 2`） | `DragDropPermissionService.cs:1070/1085` | ❌ **零覆盖** |

- **影响**：`deskbox_shortcut_read_v2` 的 `ModeEffectiveDiagnostic = 2` 分支与 `deskbox_shortcut_write_v2` 的 `WriteShellNamespaceTargetFlag = 1U<<0` 分支在 AOT 下**从未被任何冒烟脚本执行**。这两条恰是"两条 ABI 语义分支"（前者 `GetPath` 不带 `SLGP_RAWPATH` + `trim_whitespace = true`，后者把 `parsingName` 塞进 `target_path` 并置 flag）。R19 §6 的"出参写入与错误码路径逐条核对通过"结论对这两条分支只是**代码阅读级**结论，无运行时证据。
- **加重情节**：`ReadEffectiveDiagnostic` 是 `DragDropPermissionService.TryReadShortcut` 的 **AOT-only** 路径（`:1067-1079`），即"拖放权限"设置页的健康检查；该检查在 AOT 下的任何 ABI 漂移都会以"静默报告快捷方式有问题"的形式呈现，而不会崩溃。
- **修复方向**：在 `App.AotShortcutSmoke.cs` 增加两段：①`ShortcutHelper.CreateShellNamespaceShortcut` 建一个 `shell:::{CLSID}` 目标链接并回读；②`DragDropPermissionService.TryReadShortcut`（或直接 `ShortcutNativeBackend.ReadEffectiveDiagnostic`）对同一链接读 target/arguments 并断言 `AttemptedFields`/`SucceededFields` 位。
- **来源**：本轮新发现（任务书重点问题 ⑤ 的直接命中项）。

---

#### R20-S9-05 · `ComVtable.Slot<T>` 无空指针校验，且每次调用新建委托

- **位点**：`src/DeskBox/Platform/ComVtable.cs:25-30`
- **证据**：
  ```
  src/DeskBox/Platform/ComVtable.cs:25-30
      internal static T Slot<T>(IntPtr comObject, int slot) where T : Delegate
      {
          IntPtr vtable = Marshal.ReadIntPtr(comObject);
          IntPtr proc = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
          return Marshal.GetDelegateForFunctionPointer<T>(proc);
      }
  ```
- **机理与影响**：
  1. `comObject == IntPtr.Zero` 或 `proc == IntPtr.Zero` 时无任何校验，`Marshal.GetDelegateForFunctionPointer` 会接受 0 并生成一个调用即 AV 的委托 —— 后续调用触发 `0xC0000005`，**.NET 无法 catch**（与文件头注释描述的 1.5.9 retail 事故同类）。
  2. 每次 `Slot<T>` 调用都新建一个委托对象（`Marshal.GetDelegateForFunctionPointer` 不缓存）⇒ 高频调用路径持续分配；且委托的生命周期只有单次调用，无泄漏但无复用。
- **定级说明**：`Slot<T>` 的所有调用点都在 `ShellLinkVtableInterop.cs`，而那里每次使用前都先做 `TryCreateEmptyShortcut` / QI 成功判定，故现实不触发空指针分支 ⇒ P3（健壮性）。第 2 点是 **R19-S9-11 的复核确认**。
- **来源**：**复核确认（延续 R19-S9-11）** + 本轮新增的空指针面。

---

#### R20-S9-06 · `HdropDataObjectNativeMethods.GlobalFree` 声明为 `void`，丢弃真实返回类型

- **位点**：`src/DeskBox/Platform/HdropDataObjectNativeMethods.cs:32`
- **证据**：`internal static extern void GlobalFree(IntPtr hMem);` —— 真实签名 `HGLOBAL GlobalFree(HGLOBAL hMem)`，失败返回非 NULL。
- **影响**：调用方无法得知释放失败（`GlobalFree` 失败时内存仍被占用）。当前调用方也不检查，故实际行为等价；属签名漂移 + 错误码丢弃，与 `ClipboardNativeMethods.cs:47`、`AotNativeDropWin32.cs:28`（均声明为返回 `IntPtr`）**不一致**，同一 API 在三个文件里三种签名。
- **来源**：本轮新发现。

---

#### R20-S9-07 · 拖放描述写入器把剪贴板格式 ID 截断到 `ushort` 且不校验 0

- **位点**：`src/DeskBox/Platform/NativeDropDescriptionWriter.cs:35-38`
- **证据**：
  ```
  src/DeskBox/Platform/NativeDropDescriptionWriter.cs:35-38
      private static readonly ushort s_dropDescriptionFormat =
          (ushort)RegisterClipboardFormatW("DropDescription");
      private static readonly ushort s_dragWindowFormat =
          (ushort)RegisterClipboardFormatW("DragWindow");
  ```
- **机理**：`RegisterClipboardFormatW` 返回 `UINT`，失败返回 0。注册格式的 ID 起点是 `0xC000`（49152），系统会持续递增，**可以越过 `0xFFFF`**（65535）—— 一旦越界，`(ushort)` 强转回绕成低位值，`SetData`/`GetData` 会操作一个**无关的剪贴板格式**。同时返回 0（注册失败）也未校验，格式 0 同样会被当成有效 ID 传入。
- **可达性**：需要在一次会话内注册超过约 16,000 个自定义剪贴板格式（`0xFFFF - 0xC000 + 1`）。DeskBox 自身只注册 2 个，但剪贴板格式表是**进程级**且由所有加载的 Shell 扩展共享；加载大量第三方 Shell 扩展的机器上并非不可能。**推断，置信度低**。
- **对比**：同仓 `ClipboardNativeMethods.cs`、`OleDropTargetNativeMethods.cs`、`ShellClipboardHelper.cs` 等处如何持有该 ID 未逐一核对 —— 若普遍用 `ushort`，本条应升级为跨段共性条目。
- **来源**：本轮新发现。

---

#### R20-S9-08 · `Prewarm` 在释放门锁之后才 `DisposeServer()`，可误杀并发菜单轮

- **位点**：`src/DeskBox/Helpers/ShellContextMenuProxy.cs:249-278`
- **证据**：
  ```
  src/DeskBox/Helpers/ShellContextMenuProxy.cs:251-277
      _ = Task.Run(async () =>
      {
          try
          {
              await s_serverGate.WaitAsync();
              try { ProxyServer server = await EnsureServerAsync(); ... }
              finally { s_serverGate.Release(); }        // ← 先放锁
          }
          catch (Exception ex)
          {
              DisposeServer();                           // ← 再杀 server
          }
      });
  ```
- **机理**：`finally` 先释放 `s_serverGate`，`catch` 随后才执行 `DisposeServer()`。在两者之间，另一轮 `TryShowServerRoundAsync`（`:313` `await s_serverGate.WaitAsync()`）可以取得门锁、`EnsureServerAsync()` 返回**同一个卡死的 server**、并开始 `SendCommandAsync`；紧接着 `DisposeServer()` 把它杀掉 ⇒ 该轮菜单必然以 `TransportFailure` 结束。
- **影响**：`TryShowWithRetryAsync`（`:280-304`）会把 `TransportFailure` 换新 server 重试一次，失败再退一次性路径，故最终用户仍能看到菜单，只是多一次进程启动（约 100–300 ms）。P3。
- **修复方向**：把 `DisposeServer()` 移入内层 `catch`（在 `finally` 释放门锁之前），或改为 `catch { lock(s_gateHeld) ... }` 结构。
- **来源**：本轮新发现。

---

#### R20-S9-09 · `StorageMigrationNativeMethods.Extended()` 对相对路径产出非法 `\\?\relative`

- **位点**：`src/DeskBox/Platform/StorageMigrationNativeMethods.cs:113-114`
- **证据**：
  ```
  src/DeskBox/Platform/StorageMigrationNativeMethods.cs:113-114
      if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) { return path; }
      if (path.StartsWith(@"\\", StringComparison.Ordinal)) { return @"\\?\UNC\" + path[2..]; }
      return @"\\?\" + path;      // ← 未先 Path.GetFullPath
  ```
- **机理**：`\\?\` 前缀的语义是"绕过 Win32 路径规范化"，因此 `\\?\_relative\file` 不会被解析为当前目录下的路径，`CreateFileW` 直接失败（`ERROR_INVALID_NAME`）。相对路径必须在加前缀**之前** `Path.GetFullPath`。
- **影响**：`ReadStreams` / `Copy` 传相对路径时全部失败。当前调用方（`StorageMigrationService`）传的是已规范化路径，故现实不触发 ⇒ P3，但契约未声明"必须传绝对路径"。
- **来源**：本轮新发现。

---

#### R20-S9-10 · AUMID 整改残留：HRESULT 型 API 仍带 `SetLastError = true`

- **位点**：`src/DeskBox/Platform/JumpListNativeMethods.cs:16-18`
- **证据**：
  ```
  src/DeskBox/Platform/JumpListNativeMethods.cs:16-18
      [DllImport("shell32.dll", EntryPoint = "SetCurrentProcessExplicitAppUserModelID",
          CharSet = CharSet.Unicode, SetLastError = true)]
      internal static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
  ```
- **机理**：`SetCurrentProcessExplicitAppUserModelID` 通过**返回 HRESULT** 报错，不设 last-error。`SetLastError = true` 让运行时在调用后保存/清零 last-error，反而**污染**调用方随后的 `Marshal.GetLastPInvokeError()`（若调用方用 HRESULT 判失败后仍去打日志取 last-error，会读到无关值）。R19 整改把返回类型改成了 `int`（正确），但 R19 报告同时建议去掉 `SetLastError` —— 该建议未落地。
- **影响**：无功能影响（调用方 `JumpListService.cs:28-29` 已按 `hr < 0` 判失败）。P3。
- **来源**：R19-S9-01 整改残留（新增观察，非新缺陷）。

---

#### R20-S9-11 · `read_stored_raw` 五字段串行 `?`，任一失败整次读取作废（第二个生产消费者已确认）

- **位点**：`native/deskbox-native/src/shortcut.rs:637-759`（五处 `capture_field(...)?` 在 `:657-665`、`:679-687`、`:701-709`、`:723-731`、`:747-755`）；第二个消费者 `src/DeskBox/Services/DragDropPermissionService.cs:1065-1099`
- **证据（R19 已记录的等价性缺口）**：C# oracle `src/DeskBox/Helpers/ShortcutHelper.cs:332-358`（`ReadShellLinkMetadata`）逐字段独立读取、单字段失败只丢该字段；Rust 侧 `capture_field` 在 `!hresult_succeeded(hresult)` 时 `Err(hresult)`（`:833-835`），串行 `?` 使整次读取失败。
- **本轮新增证据（AOT/JIT 语义分歧）**：
  ```
  src/DeskBox/Services/DragDropPermissionService.cs:1112-1131（JIT oracle）
      var shellLink = (IShellLinkW)(object)new ShellLink();
      persistFile.Load(shortcutPath, 0);
      shellLink.GetPath(pathBuffer, pathBuffer.Capacity, data, 0);   // ← 返回值丢弃
      shellLink.GetArguments(argumentBuffer, argumentBuffer.Capacity); // ← 返回值丢弃
      targetPath = pathBuffer.ToString().Trim();
      arguments = argumentBuffer.ToString().Trim();
      return !string.IsNullOrWhiteSpace(targetPath);
  ```
  C# oracle **完全忽略** `GetPath`/`GetArguments` 的 HRESULT，只按"target 是否非空"判定；Rust 侧任一字段返回负 HRESULT 即整次失败。于是"`GetArguments` 失败但 `GetPath` 成功"这一类情形：JIT 返回 `true` 且 target 正确；AOT 返回 `false`，`DragDropPermissionService` 因此判定快捷方式有问题（`:1072-1079` 记日志并返回 `false`）⇒ 设置页误报"请检查路径"。
- **影响**：特定条件（单字段 COM 调用失败）下 AOT 静默误报，JIT 正常。可恢复（用户重开设置页即恢复，若失败是瞬时的）。P3。
- **来源**：**复核确认（延续 R19-S9-03）** + 本轮新增的第二个消费者证据。

---

#### R20-S9-12 · `read_effective_diagnostic` 用成功码 `S_FALSE` 表示失败

- **位点**：`native/deskbox-native/src/shortcut.rs:813-815`
- **证据**：`if result.present_fields & DESKBOX_SHORTCUT_FIELD_TARGET_PATH == 0 { return Err(DESKBOX_NATIVE_S_FALSE); }`（`S_FALSE = 1`，成功族）
- **影响**：该 `Err` 由 `lib.rs` 的调用点映射为 `finish(result, STATUS_..., S_FALSE)`；C# 侧 `ShortcutNativeCallResult.Success` 依赖 `Status == StatusOk`，故判定仍正确，但 `OperationHResult` 字段记录的是**成功码**，诊断日志（`ShortcutNativeBackend` 的 `Detail`）会显示一个"看起来成功"的 HRESULT。P3（诊断可读性）。
- **来源**：**复核确认（延续 R19-S9-04）**。

---

#### R20-S9-13 · `IPersistFile::Save` 用 `== S_OK` 而非 `>= 0` 判定

- **位点**：`native/deskbox-native/src/shortcut.rs:444`
- **证据**：`if save_hresult.0 != DESKBOX_NATIVE_S_OK { ... }`；同文件助手 `:876-878` `const fn hresult_succeeded(hresult: i32) -> bool { hresult >= 0 }`。
- **影响**：`Save` 若返回其他成功码（`S_FALSE` 等）会被判成失败并进错误分支。`IPersistFile::Save` 文档只承诺 `S_OK`，故现实几乎不触发；但它是全文件唯一不遵循 `hresult_succeeded` 约定的位点，属一致性缺陷。P3。
- **来源**：**复核确认（延续 R19-S9-05）**。

---

#### R20-S9-14 · `capture_field` 的截断判定在"恰好 259 字符"时误报

- **位点**：`native/deskbox-native/src/shortcut.rs:837-841`
- **证据**：
  ```
  let first_nul = source.iter().position(|value| *value == 0);
  let source_length = first_nul.unwrap_or(source.len());
  if first_nul.is_none() || source_length >= source.len().saturating_sub(1) {
      result.source_truncated_fields |= field.mask();
  }
  ```
- **机理**：`source.len() = STORED_FIELD_CAPACITY = 260`，阈值是 `259`。值为 259 字符时 `GetPath` 写入 259 字符 + 终止符于下标 259，`source_length = 259 >= 259` ⇒ 误标 `source_truncated_fields`。258 字符时不触发。
- **影响**：只污染诊断位（`SourceTruncatedFields`），不影响 `RequiredChars` 与数据拷贝（`:854-873` 用的是 `value = &source[start..end]`，长度正确）。P3。
- **来源**：**复核确认（延续 R19-S9-06）**。

---

#### R20-S9-15 · 自定义菜单标签长度上限按 UTF-8 字节数校验

- **位点**：`native/deskbox-thumbnail-proxy/src/main.rs:1758`、`:1845`（`label.len() > CONTEXT_MENU_CUSTOM_LABEL_MAX_LEN`，常量 `:96` = 256）；实际写入用字符数 `:1774` `cch: (label_buffer.len().saturating_sub(1)) as u32`
- **证据**：`label: &str` 的 `.len()` 是 UTF-8 字节数。中文标签每字 3 字节 ⇒ 86 个汉字即超限；日语/韩语同理。超限时 `return Ok(())` —— 静默不注入自定义项。
- **影响**：非拉丁语系用户的自定义菜单项在长标签时静默消失。相邻的 `cch` 计算用 `label_buffer.len()`（`Vec<u16>` 元素数 = UTF-16 码元数），单位正确 ⇒ 说明这里只是把"字节数"和"字符数"混用了，不是刻意的字节预算。P3。
- **来源**：**复核确认（延续 R19-S9-07）**。

---

#### R20-S9-16 · 音乐音量空身份字符串落到"唯一会话"回退

- **位点**：`native/deskbox-native/src/lib.rs:640-657`（`is_valid_music_input_string` 允许空串）、`:812-837`（`validate_music_volume_request` 无非空要求）、`native/deskbox-native/src/music_volume.rs:317-410`（`SINGLE_FALLBACK`）、`src/DeskBox/Helpers/MusicVolumeNativeBackend.cs:217-222`
- **影响**：空的 `source_app_user_model_id` / `source_display_name` 不报错，而是回退到"若只有一个音频会话就用它"。这会让"按 AUMID 精确设置某会话音量"在身份为空时静默作用于任意单一会话。无生产调用方（`MusicVolumeService` 的会话级设置路径未接线），故 P3。
- **来源**：**复核确认（延续 R19-S9-08）**。

---

#### R20-S9-17 · `find_session` 弱匹配可压过强匹配

- **位点**：`native/deskbox-native/src/music_volume.rs:413-448`（`matching_kind` 优先级 + `find_session` 首个 `Ok(Some(...))` 即返回）
- **影响**：遍历顺序决定命中，弱匹配（显示名）可能先于强匹配（AUMID）返回。同上，无生产调用方 ⇒ P3。
- **来源**：**复核确认（延续 R19-S9-09）**。

---

#### R20-S9-18 · `MouseHookGuard::Drop` 超时后遗弃线程，可能残留低级鼠标钩子

- **位点**：`native/deskbox-thumbnail-proxy/src/main.rs:333`（`install_menu_mouse_hook`）及 `MouseHookGuard::Drop` 内 `recv_timeout(2s)`
- **影响**：钩子线程若在 2 s 内未退出，`Drop` 放弃等待，线程与 `WH_MOUSE_LL` 钩子被遗弃；服务器进程随后的退出会连带清理，但若该 server 被判"卡死"而只是被 `Kill(entireProcessTree:false)`，钩子可能存活到进程真正退出。P3/低。
- **来源**：**复核确认（延续 R19-S9-10）**。

---

## 3 观察项

- **O1 · `music_volume.rs` 正文未读（本轮最大空白）**。703 行只做了常量/相位/校验面 grep。R19-S9-08/09 的两条结论沿用而非复核。若 lead 需要该模块的独立结论，建议 Round 21 单列。
- **O2 · `Win32Helper.cs` 仍未逐行深读**。3639 行按"声明面 + 结构体区 + 调用点 grep"覆盖。R19 把这里列为最大空白，本轮改善有限。已手算 31 个结构体全部正确，但 `:1060-2700` 之外的**方法体**逻辑（窗口子类化、DPI、hook 生命周期、会话通知）只做了模式扫描。
- **O3 · 上下文菜单协议无转义机制**（`ShellContextMenuProxy.cs:342` + `main.rs:2141`）。当前 `renameLabel` 唯一来源是本地化串，现实安全；但协议层没有"拒绝/转义含 `\t\n\r` 的标签"的防线，翻译文件写入换行即破坏行协议。属 `R20-S9-02` 的同族面，因当前不可达而列观察。
- **O4 · `query_pin_state` 属性读取失败仍报成功**（`native/deskbox-native/src/quick_access.rs:166-182`）。`item.cast::<FolderItem2>()` 与 `ExtendedProperty` 失败都走 `finish(result, STATUS_OK, S_OK, true)`，`pin_state` 停留 `UNKNOWN(0)`。C# 侧 `QuickAccessNativeBackend.cs:155` 用 `result.PinState > (uint)QuickAccessPinState.Pinned` 校验（枚举 `Unknown=0, NotPinned=1, Pinned=2` 与 Rust `lib.rs:117-119` 完全一致 ⇒ 校验正确），三个消费方（`SettingsViewModel.HotkeyAndStorage.cs:98-102`、`OnboardingWindow.TaskFlow.cs:73`、`ExplorerQuickAccessHelper.cs:134-148`）都把 `Unknown` 当"未知"处理而非"未固定" ⇒ **不立案**。但"`status = OK` + `operation_succeeded = 1` + `pin_state = UNKNOWN`"的组合与 ABI 契约（成功即结果可信）语义冲突，建议契约文档显式声明 `pin_state` 可能为 `UNKNOWN` 而 `status` 仍为 `OK`。
- **O5 · `com_scaffold` 的 `RPC_E_CHANGED_MODE` 容忍会留下矛盾的诊断字段**（`native/deskbox-native/src/com_scaffold.rs:41-98`）。`com_hresult` 记 `0x80010106` 但流程继续，最终可能 `status = OK` + `operation_succeeded = 1`。C# 侧不读 `com_hresult`，不影响判定。
- **O6 · `recycle_bin.rs` 循环后无条件覆盖 `enumerate_hresult`**（`native/deskbox-native/src/recycle_bin.rs:139`）。单项枚举失败的 HRESULT（`:117`）被丢弃。R19 §4.2 E7 已排除为"非缺陷"（单项失败继续是设计意图），但诊断信息确实丢失。
- **O7 · `recycle_bin.rs` 多匹配返回 `E_UNEXPECTED` 不恢复**（`:140-156`）。同名同父目录的两个回收站项无法用当前 ABI 恢复；C# 侧收到失败并回退到 `ShellRecycleBinInterop` 手工路径。R19 已记录，维持。
- **O8 · `paths_equal` 不做 `\`↔`/` 归一化、不去 `\\?\` 前缀**（`native/deskbox-native/src/com_scaffold.rs:155-160`）。`quick_access.rs:399` 用 `paths_equal(&normalized, target_path)` 而 `target_path` 来自 `input_slice(&request.folder_path)` **未归一化** —— 依赖 C# 侧传 `Path.GetFullPath`（`ExplorerQuickAccessHelper.cs:110` `TryNormalizeFolderPath` 已做）。ABI 契约未声明该前置条件。
- **O9 · `StorageBusTypeHelper` 的卷句柄未加 `FileShareDelete`**（`src/DeskBox/Platform/StorageBusTypeHelper.cs:88-95`）。与 `fsutil` 等工具并发时会因共享冲突失败。
- **O10 · `StorageMigrationNativeMethods.Extended` 之外，`NativeDropDescriptionWriter` 的 260 字符上限**（`:23` `MaxPath = 260`）与 `DROPDESCRIPTION` 结构本身一致（该结构就是 `MAX_PATH` 固定数组），非缺陷；但 259 字符以上的文件名会被截断且无提示。
- **O11 · `PowerBroadcastSetting` 只捕获 1 字节负载**（`src/DeskBox/Platform/Win32Helper.cs:1160-1166`，`byte Data`）。`GUID_CONSOLE_DISPLAY_STATE` 的 `DataLength = 4`，取值 0/1/2 时低字节足够 ⇒ 当前无害；若将来处理多字节 GUID 需改 `fixed byte Data[N]`。
- **O12 · 源文件中文注释的 GBK 乱码**：`src/DeskBox/Platform/ShellRecycleBinInterop.cs:22`、`:66`（`鈥?`），同类在 `src/DeskBox/Platform/Win32Helper.cs:1814`、`src/DeskBox/Platform/ChildProcessJob.cs:27`、`src/DeskBox/Platform/Kernel32NativeMethods.cs:37`。非功能缺陷，属编码一致性；建议 Round 21 统一修复（UTF-8 无 BOM 重存）。
- **O13 · `ShowFileInExplorer` 的 `/select,"<path>"` 引号转义**（`src/DeskBox/Platform/Win32Helper.cs:3445-3455`）。目标为根路径（如 `C:\`）时尾部反斜杠会转义收尾引号；`explorer.exe` 对此有一定容错，属极窄边界。
- **O14 · `music_volume.rs` 每会话分配 `vec![0u16; 32_768]`（64 KiB）**（R19 §3 观察项延续）。枚举 N 个会话即 N 次 64 KiB 分配。
- **O15 · `main.rs:409/418/428/438` 按 uxtheme 序号 135/133/136/104 `transmute`**（R19 §3 观察项延续）。全层唯一版本脆弱点：`uxtheme.dll` 序号在 Windows 版本间重排会静默调用错误函数。

---

## 4 契约与架构隐患

### 4.1 ABI 契约（正面结论，三方一致）

- **导出数量**：`native/deskbox-native/src/lib.rs` 恰好 10 个 `#[unsafe(no_mangle)] pub unsafe extern "C" fn`：`deskbox_native_abi_version`(`:1091`)、`deskbox_native_capabilities`(`:1097`)、`deskbox_shortcut_read_v2`(`:1110`)、`deskbox_shortcut_resolve_no_ui_v2`(`:1147`)、`deskbox_shortcut_write_v2`(`:1217`)、`deskbox_shortcut_resolve_with_ui_v2`(`:1256`)、`deskbox_music_volume_v1`(`:1292`)、`deskbox_explorer_shell_launch_v1`(`:1331`)、`deskbox_quick_access_v1`(`:1373`)、`deskbox_recycle_bin_v1`(`:1415`)。头文件 `native/include/deskbox_native.h:501-524` 恰好 10 条 `DESKBOX_NATIVE_API` 声明，逐一对应。**无漂移**。
- **版本与能力**：`lib.rs:16` `DESKBOX_NATIVE_ABI_VERSION: u32 = 2` = 头文件 `:6` `2u` = C# `ShortcutNativeModule.AbiVersion = 2`。`lib.rs:23-31` 九个 `1<<0..8` 相或 = `:34-42` `511` = 头文件 `:41` `DESKBOX_NATIVE_CAPABILITIES` = C# `ShortcutNativeBackend` 的 9 个能力常量。Rust 单测 `:1914-1915` 断言 `(2, 511)`。
- **panic 契约**：`native/Cargo.toml` 的 `[profile.dev]` 与 `[profile.release]` 均 `panic = "abort"`；全仓 `catch_unwind` 计数 = 0（grep 全 `native/` 无命中）；`scripts/build-rust-native.ps1:109-122` 只注入 `-C target-feature=±crt-static` 并清空 `RUSTFLAGS`，**不覆盖 `-C panic`**。故"panic 不跨 C ABI"的机制实质是"任何 panic 直接 `abort()` 整个 `DeskBox.exe`"，而非隔离。台账与文档必须按此描述，不得写成"有兜底"。
- **信封先验**：10/10 导出在写 `result` 前校验 `struct_size` / `struct_version`；不符则返回 `INCOMPATIBLE_STRUCT` 且**不写** result。`finish` / `finish_write` / `finish_ui_resolve` 一律 `result.status = status` 并返回同一 `status` ⇒ C# 侧 `returnedStatus == result.Status` 不变式全路径成立（`ShortcutNativeBackend.cs` 三重校验、`ExplorerShellLaunchNativeBackend.cs:138-152`、`QuickAccessNativeBackend.cs:164`、`RecycleBinNativeBackend.cs:130-132` 逐条核对通过）。
- **输入校验面**：五个 `validate_*` 函数（`lib.rs:675/726/772/812/884/954/1022`）与 C# 侧的前置检查一一对应；`is_valid_output_buffer`（`:611-615`）要求 `capacity == 0 ⇔ data == null`，与 C# `NativeUtf16Buffer` 构造一致；`is_valid_input_string`（`:617`）在 `length_chars == 0` 时**不触碰 `data`**，与 C# `NativeUtf16String` 的 `Data = lengthChars == 0 ? null : data` 精确对齐 —— 这一对是 ABI 最容易错的地方，两侧都写对了。
- **`TryDecode` 的 `requiredChars == 0 ⇒ false` 分支不可达**：`capture_field` 的 `required_chars = (value.len() + 1) as u32`（`shortcut.rs:855`）恒 ≥ 1，故 C# 侧该分支在已发布包装层永不进入。**非缺陷**（R19 §4.2 E4 的推论在此得到源码级确认）。

### 4.2 AOT / JIT 双路径等价性

- **正面**：`ExplorerShellLaunchNativeBackend` 的 `arguments` 恒空**不是** AOT/JIT 分歧 —— C# oracle `src/DeskBox/Helpers/ExplorerShellLaunchService.cs:202-207` 同样传 `string.Empty`，且 `TryOpen` 的公开签名只有 `(path, workingDirectory, verb, out error)`（`:18-22`），ABI 请求结构无 arguments 字段是两侧一致的契约。**推翻 R19 §3 观察项的"AOT/JIT 差异"读法**。
- **分歧 1（已立案）**：`R20-S9-11` — `DragDropPermissionService.TryReadShortcut` 的 C# oracle 忽略 HRESULT、Rust 侧串行 `?` 整次作废。
- **分歧 2（已立案）**：`R20-S9-02` — 常驻服务器路径（AOT 首选）与一次性路径（兜底）对特殊字符的容忍度不同。
- **分歧 3（观察）**：`QuickAccessNativeBackend.cs:194` 的 `MusicVolumeNativeBackend` 用 `Status != StatusOk || OperationSucceeded != 1`，而 `ExplorerShellLaunchNativeBackend.cs:152` / `QuickAccessNativeBackend.cs:164` / `RecycleBinNativeBackend.cs:130` 用 `(Status == StatusOk) != (OperationSucceeded == 1)` 双向一致性校验。功能等价（前者只在"成功但 `OperationSucceeded != 1`"时更宽松地接受），属风格不一致，不立案。
- **`ShortcutNativeModule` 是单一 `internal sealed unsafe partial class`**，四个额外 `*NativeBackend` 全部作为它的 partial 扩展 ⇒ 共享同一份 `Load` 的 ABI/能力探测，**不存在四份独立的版本校验**。这是好设计，值得在架构文档中固化。

### 4.3 AOT 冒烟与生产调用点的等价性

- **正面**：抽查的 5 个冒烟全部调用**生产门面**而非裸后端 —— `App.AotShortcutSmoke.cs` 用 `ShortcutHelper.ReadStoredMetadata`(`:165/178`)、`ShortcutHelper.Resolve`(`:186/193`)、`ShortcutHelper.CreateOrUpdateFolderShortcut`(`:204/213`)、`ShortcutHelper.ResolveBrokenShortcutWithShellUi`(`:283`)、`DragDropPermissionService.CreateOrUpdateShortcut`(`:160/173/257`)；`App.AotRecycleBinSmoke.cs` 走真实的菜单删除流程 + `RecycleBinNativeBackend.Invoke`(`:255/276/328/378`)；`App.AotShellSmoke.cs` 用 `ExplorerQuickAccessHelper.GetQuickAccessPinStateAsync`(`:164/257`)；`App.AotMusicVolumeReadSmoke.cs` 用 `MusicVolumeNativeBackend.GetSystemVolume/GetSnapshot`(`:166/201/262`) 与 `MusicVolumeService` 的产品路径(`:179/185`)。**这是 R20 应保留的正面结论**。
- **缺口（已立案）**：`R20-S9-04` — `WriteShellNamespaceShortcut` 与 `ReadEffectiveDiagnostic` 零覆盖，而两者都在生产路径上。
- **缺口（观察）**：`ShortcutNativeBackend.CaptureDiagnosticState()` 在 7 个冒烟文件里被调用（`App.AotShortcutSmoke.cs:338`、`App.AotShellSmoke.cs:270`、`App.AotQuickAccessMutationSmoke.cs:419`、`App.AotMusicVolume*Smoke.cs:487/325/767`、`src/DeskBox/App.DiagnosticsBundle.cs:34`），但它只做 PE 头读取与 SHA-256，不验证 ABI 探测路径（`AbiMismatch` / `MissingExport` / `UnsupportedArchitecture` 三个失败分支在冒烟中不可达）。这些分支的错误信息是用户报障时唯一的诊断线索，建议加一个"用错误 DLL 路径调用 `Load`"的单测。

### 4.4 已排除候选（附推翻依据）

- **E1 · `GetMessagePos` 返回 `uint` 但调用方未符号扩展**（`src/DeskBox/Platform/Win32Helper.cs:2522-2545`）。**推翻**：`:2533-2545` 的注释明确记录"坐标可能是负值，必须按 `short` 符号扩展"，且调用点按该注释实现。非缺陷。
- **E2 · `MSG` 结构缺 `lPrivate`**（`src/DeskBox/Platform/Win32Helper.cs:1245-1255`）。**推翻**：该结构**已含** `uint lPrivate`，手算 48 字节与现代 SDK 的 `MSG` 一致。非缺陷。
- **E3 · `MonitorInfoPrimary = 0x00000001` 用错常量**（`src/DeskBox/Platform/Win32Helper.cs:2672`）。**推翻**：`MONITORINFOEX` 的 `dwFlags` 只有 `MONITORINFOF_PRIMARY = 0x1`。非缺陷。
- **E4 · `JOBOBJECT_EXTENDED_LIMIT_INFORMATION` 布局错误**（`src/DeskBox/Platform/ChildProcessJob.cs:94-128`）。**推翻**：`JOBOBJECT_BASIC_LIMIT_INFORMATION` 手算 64（2×long + uint + pad4 + 2×UIntPtr + uint + pad4 + UIntPtr + 2×uint = 64）、`IO_COUNTERS` 48、合计 64+48+8+8+8+8 = 144，与 x64 原生一致。非缺陷。
- **E5 · `SHQUERYRBINFO` 的 `cbSize` 未初始化**（`src/DeskBox/Platform/ShellRecycleBinInterop.cs:14-20`）。**推翻**：`:42-63` / `:70-80` 两处调用前均显式 `cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>()`，且手算 24 字节与原生一致。非缺陷。
- **E6 · `SHFILEINFO` 的 `szTypeName` 长度错误**（`src/DeskBox/Platform/ShellIconNativeMethods.cs:13-25`）。**推翻**：`SHFILEINFOW` 是 `DWORD dwAttributes; WCHAR szDisplayName[MAX_PATH]; WCHAR szTypeName[80]` ⇒ 8+4+4+520+160 = 696，与声明一致。非缺陷。
- **E7 · `IImageList::GetIcon` 槽位错误**（`src/DeskBox/Platform/ShellIconNativeMethods.cs:101-124`）。**推翻**：槽位 10 正确，且 `:101-108` 的注释记录了旧 ComImport 声明错排在前三槽导致 JIT 也静默失败的历史。非缺陷。
- **E8 · `StorageMigrationNativeMethods` 的 `WIN32_FIND_STREAM_DATA` 长度错误**（`:23-29`）。**推翻**：`LARGE_INTEGER`(8) + `WCHAR cStreamName[MAX_PATH+36]`(296×2=592) = 600，与声明一致。非缺陷。
- **E9 · `NativeDropDescriptionWriter` 的 `DROPDESCRIPTION` 偏移错误**（`:29-33`）。**推翻**：`DROPIMAGETYPE`(4) + `szMessage[MAX_PATH]`(520) + `szInsert[MAX_PATH]`(520) = 1044；`InsertOffset = 524` 正确。非缺陷。
- **E10 · `ShellLinkVtableInterop` 的 `IPersistFile::Load/Save` 槽位错误**（`:36-39`）。**推翻**：`IPersistFile` 继承 `IPersist`（GetClassID=3），故 `Load=5`、`Save=6`；`IShellLinkW` 继承 `IUnknown`，`GetIDList=4` 正确；`IShellItem::GetDisplayName=5` 正确。非缺陷。
- **E11 · `FileTransferNativeMethods.ShFileOperation` 的 `fAnyOperationsAborted` 偏移错误**（`:…`）。**推翻**：`SHFILEOPSTRUCTW` 手算 56 字节（8+4+pad4+8+8+2+pad2+4+pad4+8+8），与声明一致；`FILE_DISPOSITION_INFO` 的 1 字节 `BOOLEAN` 也已用 `[MarshalAs(UnmanagedType.U1)]` 正确标注。非缺陷。
- **E12 · `ProcessEntry32` 的 `dwSize` 未初始化**。**推翻**：`src/DeskBox/Platform/ProcessDiagnosticsNativeMethods.cs` 内所有 `Process32First/Next` 调用前均设 `dwSize = (uint)Marshal.SizeOf<ProcessEntry32>()`，且手算 568 字节与 `PROCESSENTRY32W` 一致。非缺陷。
- **E13 · `Win32Helper.DisplayTiming` 的 `DisplayPathTarget`/`DisplayTargetName` 布局错误**。**推翻**：逐字段手算 48 / 420 字节，与 `DISPLAYCONFIG_PATH_TARGET_INFO` / `DISPLAYCONFIG_TARGET_DEVICE_NAME` 一致；`:65-67` 的注释解释了 `Size` 字段必须用 `uint` 而非 `short`（用 `short` 会被 `DisplayConfigGetDeviceInfo` 拒绝）。非缺陷。
- **E14 · `DisplayTiming` 的位掩码用错（`0x08` / `0x10` / `0x40`）**。**推翻**：`0x08` = `DISPLAYCONFIG_PATH_SUPPORT_VIRTUAL_MODE`，`0x10` = `DISPLAYCONFIG_PATH_BOOST_REFRESH_RATE`，`0x02|0x10` = `QDC_ONLY_ACTIVE_PATHS|QDC_VIRTUAL_MODE_AWARE`，Win11 追加 `0x40` = `QDC_VIRTUAL_REFRESH_RATE_AWARE`。全部正确。非缺陷。
- **E15 · `resolve_flags(timeout_ms)` 的 `<< 16` 溢出**。**推翻**：`lib.rs:1180` 在进入 COM 前即拒绝 `timeout_ms > u16::MAX`，单测 `lib.rs:2659-2664` 覆盖该拒绝路径。非缺陷。
- **E16 · `explorer_shell_launch.rs` 的 `arguments` 恒空是 AOT/JIT 分歧**。**推翻**：见 §4.2，C# oracle 同样传空串且公开签名无 arguments 参数。非缺陷。
- **E17 · `recycle_bin.rs` 单项枚举失败仍返回 `S_OK`**。**推翻**：R19 §4.2 E7 已论证"单项失败继续"是设计意图（与 C# oracle 一致）；本轮补充：`enumerate_hresult` 被无条件覆盖确实丢失诊断信息，已降级为观察项 O6。非缺陷。
- **E18 · `quick_access.rs` 的 `pin_state` 枚举值与 C# 枚举错位**。**推翻**：Rust `lib.rs:117-119` `UNKNOWN=0 / NOT_PINNED=1 / PINNED=2` 与 C# `ExplorerQuickAccessHelper.cs:8-13` `Unknown, NotPinned, Pinned` 完全一致；`QuickAccessNativeBackend.cs:155` 的 `> (uint)Pinned` 校验因此正确。非缺陷（`status=OK` + `UNKNOWN` 的语义张力见 O4）。
- **E19 · `capture_field` 的 `requiredChars == 0` 与 C# `TryDecode` 冲突**。**推翻**：`required_chars` 恒 ≥ 1（`shortcut.rs:855`），C# 的 0 分支不可达。非缺陷。
- **E20 · `initialize_com` 的 `RPC_E_CHANGED_MODE` 容忍导致 COM 未初始化**。**推翻**：该错误码恰好表示"已在此线程以其他 apartment 初始化"，COM 可用，故容忍正确；`should_uninitialize` 只在 `S_OK`/`S_FALSE` 时为真，避免误 `CoUninitialize`。非缺陷。
- **E21 · `encode_ansi_path` 的 `truncate(written)` 越界**。**推翻**：`WideCharToMultiByte` 两次调用（先量长后转换），`written <= needed` 恒成立；任一 ≤ 0 返回空 `Vec`，调用方转 `PCSTR::null()`。非缺陷（R19-S9-02 的修复实现正确）。
- **E22 · `Win32Helper.ScreenCapture` 的 `BitmapInfo` 缺 `bmiColors`**。**推翻**：32bpp `BI_RGB` 下 `CreateDIBSection` 只读 `BITMAPINFOHEADER`，`bmiColors` 无意义。非缺陷。
- **E23 · `ChineseTextConverter` 的 `LCMapStringEx` 缓冲长度**。**推翻**：`:21-30` 先以 `destination = null, cchDest = 0` 量长（返回值含终止符），`:52` `written > 0 && written <= result.Length` 判界 ⇒ 无越界。非缺陷。
- **E24 · `EverythingNativeMethods` 的 `LARGE_INTEGER*` / `FILETIME*` 出参类型**。**推翻**：`GetResultSize(uint, out long)` / `GetResultDateModified(uint, out long)` 与 SDK 的 8 字节出参一致。非缺陷。
- **E25 · `JumpListNativeMethods` 的 `SHGetPropertyStoreFromParsingName` 缺 `PreserveSig`**。**推翻**：该函数返回 HRESULT，声明为 `int` 且未设 `PreserveSig = false` ⇒ 默认 `PreserveSig = true`，返回原始 HRESULT 正确。非缺陷。

### 4.5 系统性复查记录（结构体/签名，任务书重点问题 ①）

本轮手算 **31 个** 结构体，全部与 Win32 定义一致（列表见 §1.2 覆盖文件对应的 `*_SIZE`/字段注释）。除 `R20-S9-01` 的**签名**缺陷外，未发现第二个**布局**缺陷。具体：`INPUT`=40、`KBDLLHOOKSTRUCT`=24、`MSLLHOOKSTRUCT`=32、`MSG`=48、`LASTINPUTINFO`=8、`NOTIFYICONIDENTIFIER`=36、`MONITORINFO`=40、`MONITORINFOEX`=104、`DEVMODEW`=220、`DISPLAY_DEVICEW`=840、`LOGFONTW`=92、`BITMAPINFOHEADER`=40、`SHFILEINFO`=696、`SHQUERYRBINFO`=24、`JOBOBJECT_EXTENDED_LIMIT_INFORMATION`=144、`SHFILEOPSTRUCTW`=56、`FILE_BASIC_INFO`=40、`FILE_ID_INFO`=24、`PROCESSENTRY32W`=568、`SHELLEXECUTEINFOW`=112、`STARTUPINFOEXW`=112、`BY_HANDLE_FILE_INFORMATION`=52、`WIN32_FIND_STREAM_DATA`=600、`DROPDESCRIPTION`=1044、`OpenAsInfo`=24、`DispatcherQueueOptions`=12、`DROPFILES` 族（`NativeDropDescriptionWriter`）、`DisplayPathTarget`=48、`DisplayPath`=72、`DisplayTargetName`=420、`DisplaySourceName`=84。

---

## 5 统计

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 3 | `R20-S9-01`、`R20-S9-02`、`R20-S9-03` |
| P3 | 15 | `R20-S9-04` … `R20-S9-18` |
| **合计** | **18** | |

**来源分布**：

| 来源 | 数量 | 编号 |
|---|---|---|
| 本轮新发现 | 10 | `R20-S9-01`…`R20-S9-10` |
| 复核确认（延续 R19-S9-nn） | 8 | `R20-S9-11`←`R19-S9-03`、`12`←`04`、`13`←`05`、`14`←`06`、`15`←`07`、`16`←`08`、`17`←`09`、`18`←`10` |
| 疑似回归 | 0 | — |
| R19 整改残留 | 1（计入新发现） | `R20-S9-10` |

**R19 整改核对**：

| R19 条目 | 整改声明 | 本轮核实 |
|---|---|---|
| `R19-S7-10`（DEVMODE） | 已修 | ✅ 已修且正确（220 字节） |
| `R19-S9-01`（AUMID HRESULT） | 已修 | ⚠️ 已修，`SetLastError` 残留 → `R20-S9-10` |
| `R19-S9-02`（`lpDirectory` ANSI） | 已修 | ✅ 已修且实现正确 |
| `R19-S9-03..11` | 未修 | ✅ 全部在位，逐条复核确认（`R20-S9-11`…`18`） |

**覆盖面积**：深读 ≈ 9,700 行（Rust 2,400 + Platform 4,600 + Helpers 2,700）。Platform 38 文件中全读 33、未读 5。Rust 7 个源文件中全读 4、深读 1、部分 1、未读 1。

---

## 6 复核命令

以下命令全部为**只读静态检查**，不构建、不运行。

```powershell
cd E:\DeskBox

# R20-S9-01：PSIZE_T 被声明为 ref int（应输出 2 处命中）
Select-String -Path 'src\DeskBox\Platform\ShellUnelevatedLaunch.cs','src\DeskBox\Platform\DragDropPermissionNativeMethods.cs' `
  -Pattern 'InitializeProcThreadAttributeList' -Context 0,6

# R20-S9-02：协议分隔符 + 错误注释前提（C# 侧）
Select-String -Path 'src\DeskBox\Helpers\ShellContextMenuProxy.cs' -Pattern 'tabs cannot|"menu\\t"|ArgumentList\.Add'
# R20-S9-02：协议分隔符 + 错误注释前提（Rust 侧）
Select-String -Path 'native\deskbox-thumbnail-proxy\src\main.rs' -Pattern 'splitn\(5|Tabs are invalid|strip_prefix\("menu'

# R20-S9-03：pending-request 接力
Select-String -Path 'src\DeskBox\Helpers\ShellContextMenuProxy.cs' -Pattern 's_pendingRequest|s_menuInFlight|return result' -Context 2,2
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.SelectionAndMenus.cs' -Pattern 'MenuResult.CustomRename|RenameItemAsync' -Context 1,2

# R20-S9-04：AOT 冒烟覆盖缺口（两条命令都应为空）
Get-ChildItem -Path 'src\DeskBox' -Include 'App.Aot*.cs' -Recurse | Select-String 'WriteShellNamespaceShortcut'
Get-ChildItem -Path 'src\DeskBox' -Include 'App.Aot*.cs' -Recurse | Select-String 'ReadEffectiveDiagnostic'
# 对照：生产调用点（应各有多条命中）
Get-ChildItem -Path 'src\DeskBox' -Include *.cs -Recurse | Where-Object { $_.FullName -notmatch '\\obj\\' } |
  Select-String 'ShortcutNativeBackend\.(WriteShellNamespaceShortcut|ReadEffectiveDiagnostic)'

# R20-S9-05：ComVtable 无 null 校验 + 每次新建委托
Select-String -Path 'src\DeskBox\Platform\ComVtable.cs' -Pattern 'Marshal.ReadIntPtr|GetDelegateForFunctionPointer'

# R20-S9-06：GlobalFree 三种签名（应看到 void / IntPtr 两种）
Get-ChildItem -Path 'src\DeskBox' -Include *.cs -Recurse | Where-Object { $_.FullName -notmatch '\\obj\\' } |
  Select-String 'extern .*GlobalFree'

# R20-S9-07：剪贴板格式 ID 截断
Select-String -Path 'src\DeskBox\Platform\NativeDropDescriptionWriter.cs' -Pattern '\(ushort\)RegisterClipboardFormatW'

# R20-S9-08：Prewarm 门锁次序
Select-String -Path 'src\DeskBox\Helpers\ShellContextMenuProxy.cs' -Pattern 'public static void Prewarm' -Context 0,30

# R20-S9-09：\\?\ 前缀未规范化
Select-String -Path 'src\DeskBox\Platform\StorageMigrationNativeMethods.cs' -Pattern 'GetFullPath|\\\\\?\\' -Context 1,1

# R20-S9-10：AUMID 的 SetLastError 残留
Select-String -Path 'src\DeskBox\Platform\JumpListNativeMethods.cs' -Pattern 'SetCurrentProcessExplicitAppUserModelID' -Context 2,2

# R20-S9-11..14：shortcut.rs 的四处未整改位点
Select-String -Path 'native\deskbox-native\src\shortcut.rs' `
  -Pattern 'capture_field\(|save_hresult\.0 !=|first_nul\.is_none\(\)|return Err\(DESKBOX_NATIVE_S_FALSE\)'

# R20-S9-15：自定义菜单标签的字节数校验
Select-String -Path 'native\deskbox-thumbnail-proxy\src\main.rs' `
  -Pattern 'CONTEXT_MENU_CUSTOM_LABEL_MAX_LEN|label\.len\(\) >|label_buffer\.len\(\)'

# ABI 契约三方一致性（导出数应为 10、版本应为 2、能力掩码应为 511）
(Select-String -Path 'native\deskbox-native\src\lib.rs' -Pattern 'pub unsafe extern "C" fn deskbox_').Count
(Select-String -Path 'native\include\deskbox_native.h' -Pattern 'DESKBOX_NATIVE_API .* DESKBOX_NATIVE_CALL').Count
Select-String -Path 'native\deskbox-native\src\lib.rs','native\include\deskbox_native.h' `
  -Pattern 'DESKBOX_NATIVE_ABI_VERSION|DESKBOX_NATIVE_CAPABILITIES'
Select-String -Path 'native\deskbox-native\src\lib.rs' -Pattern 'fn deskbox_native_abi_version|fn deskbox_native_capabilities' -Context 0,8

# panic 契约（catch_unwind 应为 0 命中；panic = "abort" 应 2 命中）
(Get-ChildItem -Path 'native' -Include *.rs -Recurse | Where-Object { $_.FullName -notmatch '\\target\\' } | Select-String 'catch_unwind').Count
Select-String -Path 'native\Cargo.toml' -Pattern 'panic'

# 结构体尺寸抽样（DEVMODE 220 / DISPLAY_DEVICEW 840）
Select-String -Path 'src\DeskBox\Platform\Win32Helper.cs' -Pattern 'dmPanningHeight|dmPanningWidth|struct DEVMODE|struct DISPLAY_DEVICEW' -Context 0,2
```

---

## 7 自评

**本轮做对的**：

1. **R19 未读的两个大文件本轮深读完毕**：`ShortcutNativeBackend.cs`（1112 行，`Measure-Object -Line` 口径；任务书写的 1112 与实测一致，此前用 `Get-Content` 得到的 1220 是行尾计数差异）与 `ShellContextMenuProxy.cs`（982 行）全文读完，并因此产出了 `R20-S9-02` / `R20-S9-03` 两条 P2。
2. **系统性结构体复查真的做了**：手算 31 个结构体，全部记录在 §4.5。这是任务书重点问题 ① 的正面回答 —— 除 DEVMODE（已修）外没有第二个布局缺陷。
3. **ABI 契约面做到了三方逐条比对**（Rust 导出 ↔ 头文件 ↔ C# 声明），并核实了 `panic = "abort"` 的真实机制（不是"有兜底"）。
4. **AOT 冒烟与生产调用点的等价性做了表格式核对**，发现了两个零覆盖门面（`R20-S9-04`），这是任务书重点问题 ⑤ 的直接命中。
5. **每条结论都给了 `文件路径:行号`**，并在 §4.4 用 25 条推翻依据把"看起来像缺陷但实际正确"的候选挡在立案之外，避免污染台账。

**本轮做得不够的**：

1. **`music_volume.rs`（703 行）正文完全未读**。`R20-S9-16` / `R20-S9-17` 是沿用 R19 结论的复核确认，没有独立证据链。这是本轮最大的空白，若 lead 认为该模块重要，应单列 Round 21。
2. **`Win32Helper.cs`（3639 行）仍未逐行**。结构体与声明面覆盖完整，但方法体逻辑（窗口子类化、DPI 感知切换、hook 生命周期、`SetWinEventHook` 回调）只做了模式扫描。R19 已把这里列为最大空白，本轮改善有限。
3. **`R20-S9-01` 的实际危害是推断而非证明**。我无法在纯静态条件下证明 4 字节越界写一定落在活跃栈槽上；报告里明确写了"大概率幸运无害"和"置信度中"。定 P2 而非 P3 的理由是"UB 位于启动非提权进程的安全相关路径"，这个判断带主观性，**lead 可下调为 P3**。
4. **`R20-S9-03` 的可达性依赖一个未验证的前提**：原生菜单持有鼠标捕获期间，widget 是否仍能收到第二次右击。我在报告里标注了"推断，置信度中"，并说明若前提不成立则降为设计隐患。**这条需要 lead 用实际交互复核**。
5. **`R20-S9-07` 的可达性置信度低**（需要进程内注册超过 16,000 个剪贴板格式）。若 lead 认为该场景不可达，可降为观察项。
6. **未做的验证**：按铁律没有运行 `cargo check` / `cargo clippy` / `cargo test`，故 `R20-S9-16`…`R20-S9-18` 无法用现有 75 个 Rust 单测的覆盖情况来佐证。也未运行 `dotnet build`，故 `R20-S9-01` 的 `ref int` 声明是否有编译期告警（`SYSLIB` 系列只对 `LibraryImport` 生效，`DllImport` 不报）未确认。

**与 R19 的对比**：R19-S9 立案 11 条（P2×2、P3×9），深读 ≈12,960 行；R20-S9 立案 18 条（P2×3、P3×15），深读 ≈9,700 行。立案数上升而深读行数下降，主要因为本轮把精力集中在 R19 明确指出的两个未读大文件 + 系统性结构体复查，而非铺开更多文件；代价是 `music_volume.rs` 与 `Win32Helper.cs` 方法体的空白仍未填上。
