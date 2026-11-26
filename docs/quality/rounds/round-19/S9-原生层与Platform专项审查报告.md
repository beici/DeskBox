# Round 19 · S9 原生层与 Platform 专项审查报告

- 审查对象：`native/**`（Rust 原生层）+ `src/DeskBox/Platform/**`（Win32/Shell/COM 互操作）+ C#↔Rust ABI 一致性
- 审查方式：**纯静态**。未执行 `cargo build`、未运行应用/测试、未执行任何被测代码；仅读取源码 + `Select-String`/`Get-Content` 检索。
- 未修改任何源码或配置，仅新增本报告。
- 未读取 `docs/quality/**`（除写入本文件外）。
- 结论自洽性：所有判定均可由 §6 的命令复现。

---

## 0 摘要

本轮对 S9 范围（9 个 Rust 源文件 9,001 行 + 1 个头文件 532 行 + Platform 38 个 C# 文件 8,118 行 + 5 个 C# ABI 后端 2,499 行）做了逐行深读与模式扫描，并对 C#↔Rust 的 16 个 `#[repr(C)]` 结构体做了逐字段（类型/顺序/偏移/总大小/对齐）核对。

**总体结论：本层没有 P0、没有 P1。**

- **ABI 一致性核对全部通过**：16 个结构体逐字段一致、总大小与全部 `*_SIZE_64` 常量及 C# `sizeof()` 一致、`struct_version` 期望值一致、能力位掩码一致（511）、各操作 `attempted_phases` 掩码与 Rust 相位常量一致、空串约定（长度 0 必须配空指针）在两侧都被遵守。
- **"panic 不得跨越 C ABI" 契约成立**，但成立的原因是**进程级 abort 语义**而非捕获：`native/Cargo.toml` 的 `[profile.dev]` 与 `[profile.release]` 均为 `panic = "abort"`，全仓库 `catch_unwind` 计数为 0，构建脚本 `scripts/build-rust-native.ps1:109-122` 只注入 `-C target-feature=±crt-static`、不覆盖 `-C panic`。因此任何 Rust panic 会杀掉整个 `DeskBox.exe`，而不会退栈进 C#。这是"契约被满足"的正确读法，必须在台账里按此描述，不能写成"已用 catch_unwind 兜底"。
- 立案 11 条：**P2 × 2、P3 × 9**。两条 P2 都不是数据损坏，而是"静默失败 + 误导日志"与"边界编码错误"。
- 另有 8 条经反向求证被**排除**的候选（§4.2），其中 3 条是外部/历史结论里常见的误判，建议台账一并记录以免重复立案。

最值得复核的 3 条：
1. **R19-S9-01**（P2）：`SetCurrentProcessExplicitAppUserModelID` 被声明为 `bool`，但它返回 `HRESULT`；调用方还无条件打印"注册成功"。失败会被读成成功、且日志说谎。
2. **R19-S9-02**（P2）：右键菜单 `CMINVOKECOMMANDINFOEX.lpDirectory` 用 **UTF-8** 字节填充，而该字段是 **ANSI（系统 ACP）**。非 ASCII 目录下，只读 ANSI 字段的第三方处理器会拿到乱码目录。
3. **R19-S9-03**（P3）：`read_stored_raw` 五个字段串行 `capture_field(...)?`，任一字段失败即整次读取作废——单点瞬时 COM 失败会丢掉全部元数据。

---

## 1 覆盖率声明

### 1.1 范围核对

**Rust 原生层（`native/`，排除 `target/`）—— 9 个 `.rs` 文件，9,001 行**

| 文件 | 行数 | 生产/测试分界 | 覆盖 |
|---|---|---|---|
| `native/deskbox-native/src/lib.rs` | 3075 | 生产 1–1445，`#[cfg(test)]` 1446–3075 | 全读 |
| `native/deskbox-native/src/shortcut.rs` | 901 | 无测试模块 | 全读 |
| `native/deskbox-native/src/music_volume.rs` | 703 | 生产 1–545，测试 546–703 | 全读 |
| `native/deskbox-native/src/quick_access.rs` | 495 | 生产 1–451，测试 452–495 | 全读 |
| `native/deskbox-native/src/recycle_bin.rs` | 265 | 无测试模块 | 全读 |
| `native/deskbox-native/src/explorer_shell_launch.rs` | 276 | 无测试模块 | 全读 |
| `native/deskbox-native/src/com_scaffold.rs` | 170 | 无测试模块 | 全读 |
| `native/deskbox-thumbnail-proxy/src/main.rs` | 2882 | 生产 1–2433，测试 2434–2882 | 全读（含此前未读的尾部） |
| `native/deskbox-audio-session-fixture/src/main.rs` | 235 | 测试夹具 | **未深读（空白，见 §1.4）** |

**其它原生资产**

- `native/include/deskbox_native.h` 532 行 —— 全读，逐条与 Rust 侧比对。
- `native/Cargo.toml`(16)、`native/deskbox-native/Cargo.toml`(26)、`native/deskbox-thumbnail-proxy/Cargo.toml`(22)、`native/deskbox-audio-session-fixture/Cargo.toml`(13) —— 全读。
- `build.rs`：**递归检索确认 `native/` 下不存在任何 `build.rs`**，故 10 个导出完全由 `#[unsafe(no_mangle)]` 产生，无自定义链接/导出脚本。
- `native/README.md`、`docs/architecture/*-native-abi-*.md` 允许读取，本报告结论不依赖其内容（全部从代码重新推导）。

**Platform 互操作层（`src/DeskBox/Platform/`）—— 38 个 `.cs` 文件，8,118 行，无子目录**

| 文件 | 行数 | 文件 | 行数 |
|---|---|---|---|
| Win32Helper.cs | 3627 | Win32Helper.DisplayTiming.cs | 214 |
| UiDispatch.cs | 570 | Win32Helper.ScreenCapture.cs | 142 |
| ShellUnelevatedLaunch.cs | 450 | DragDropPermissionNativeMethods.cs | 140 |
| ShellOpenWithInterop.cs | 271 | ShellIconNativeMethods.cs | 138 |
| NativeDropDescriptionWriter.cs | 247 | StorageBusTypeHelper.cs | 145 |
| ShellLinkVtableInterop.cs | 227 | EverythingNativeMethods.cs | 122 |
| NativeFileOpenDialog.cs | 213 | Win32Helper.SessionDisplayFont.cs | 119 |
| StorageMigrationNativeMethods.cs | 115 | CallbackDepth.cs | 113 |
| FileTransferNativeMethods.cs | 111 | ChildProcessJob.cs | 129 |
| ProcessDiagnosticsNativeMethods.cs | 92 | ElevatedLaunchNativeMethods.cs | 82 |
| ShellRecycleBinInterop.cs | 81 | ComVtable.cs | 75 |
| ChineseTextConverter.cs | 72 | Kernel32NativeMethods.cs | 68 |
| Win32Helper.AotHotkeySmoke.cs | 66 | ClipboardNativeMethods.cs | 55 |
| RemoteProcessMemoryNativeMethods.cs | 55 | OleDropTargetNativeMethods.cs | 52 |
| NaturalStringComparer.cs | 47 | QuickLookElevationNativeMethods.cs | 40 |
| ShellItemDragNativeMethods.cs | 37 | Ole32NativeMethods.cs | 34 |
| HdropDataObjectNativeMethods.cs | 33 | AotNativeDropWin32.cs | 30 |
| AdvApi32NativeMethods.cs | 28 | FileOperationNativeMethods.cs | 26 |
| Shell32NativeMethods.cs | 26 | JumpListNativeMethods.cs | 26 |

**ABI 交叉核对的 C# 侧声明位置（不在 Platform/，但属于本专项范围）**

| 文件 | 行数 | 覆盖 |
|---|---|---|
| `src/DeskBox/Helpers/ShortcutNativeBackend.cs` | 1220 | 全读 |
| `src/DeskBox/Helpers/MusicVolumeNativeBackend.cs` | 366 | 全读 |
| `src/DeskBox/Helpers/QuickAccessNativeBackend.cs` | 332 | 全读 |
| `src/DeskBox/Helpers/ExplorerShellLaunchNativeBackend.cs` | 297 | 全读 |
| `src/DeskBox/Helpers/RecycleBinNativeBackend.cs` | 284 | 全读 |

**跨层参照（为判定"Rust 与 C# 是否等价"而读）**：`src/DeskBox/Helpers/ShortcutHelper.cs`(写路径 492–739)、`src/DeskBox/Helpers/MusicVolumeService.cs`(28–130)、`src/DeskBox/Helpers/NativeDropComDataReader.cs`(198)、`src/DeskBox/Helpers/ShellOpenWithHelper.cs`(267)、`src/DeskBox/Helpers/ShellThumbnailProxy.cs`(协议常量)、`src/DeskBox/Services/JumpListService.cs`(15–59)、`scripts/build-rust-native.ps1`(60–139)。

### 1.2 模式扫描（N/N 全覆盖）

**Rust（9 个 `.rs`，9,001 行，排除 `target/`）**

| 模式 | 命中 | 处置 |
|---|---|---|
| `unsafe` | 446 | 逐块检查：均为 Win32/COM 调用或已由校验器保证的裸指针解引用；无未加 SAFETY 注释的裸写 |
| `as u32` / `as usize` / `as u16` / `as i32` | 64 / 55 / 26 / 22 | 逐条检查截断方向：全部为"小到大"或值域已被前置校验约束（如 `clamp(24,512)`、`length <= 32767`） |
| `.expect(` | 62 | 39 在 `main.rs`、23 在 `lib.rs`；均为 `Option`/`Result` 上不可达分支或测试代码 |
| `panic!` | 8 | **全部在测试模块**（`main.rs` 2460/2475/2487/2504/2512/2609/2622/2832，均 ≥ 2434） |
| `.unwrap()` | 8 | 6 处生产（`main.rs` 1374/1375/1376/1393/1394/1395）+ 2 处测试（2853/2857）。6 处生产均为定长数组切片 `try_into()`，编译期可证不会失败 → 见 §4.2 排除项 |
| `transmute` | 4 | 均在 `main.rs` 409/418/428/438，为 uxtheme 未文档化序号的函数指针转换，已用 `LoadLibraryExW(LOAD_LIBRARY_SEARCH_SYSTEM32)` 固定来源 |
| `from_raw_parts` | 14 | `com_scaffold.rs:107`、`explorer_shell_launch.rs:262`、`lib.rs:637/655/862/934/1002`、`music_volume.rs:522`、`shortcut.rs:460/510`、`main.rs` 4 处；全部前置校验长度与空指针 |
| `static mut` | 0 | — |
| `Box::into_raw` / `Box::from_raw` | 0 / 0 | 无手工所有权转移 |
| `catch_unwind` | **0** | 与 `panic="abort"` 一致：即使写了也捕获不到 → §4.1 |
| `abort()` | 0 | 依赖 profile 的 abort 语义 |
| `RwLock` | 0 | 仅 `Mutex` |
| `Mutex` | 3 | `main.rs:1240` `directory_gate`、1330 参数、16 导入；**无中毒传播**（见 §3） |
| `std::thread::spawn` / `spawn_scoped` | 1 / 2 | `main.rs:338`（鼠标钩子线程）、1252/1277（批量 worker，`spawn_scoped` 绑定 scope） |
| `unreachable!` / `todo!` / `unimplemented!` | 0 / 0 / 0 | — |
| `GetLastError` | 0 | 全层改用 HRESULT 返回码 |
| `Release` | 0 | COM 释放交给 windows-rs `Interface` 的 `Drop` |

**Platform（38 个 `.cs`，8,118 行）**

| 模式 | 命中 | 说明 |
|---|---|---|
| `unsafe` | 21 | 均在 `fixed`/函数指针/裸 vtable 调用处 |
| `[DllImport(` | 190 | 见下"返回类型专项" |
| `[LibraryImport(` | 133 | 源生成器路径（AOT 安全） |
| `[StructLayout(` | 63 | 逐条核对 `LayoutKind.Sequential` + 无意外 `Pack` |
| `[MarshalAs(` | 40 | `UnmanagedType.Bool` 用于 BOOL、`ByValTStr SizeConst=260` 用于 `WCHAR[MAX_PATH]`，均正确 |
| `GetLastWin32Error` / `GetLastPInvokeError` | 15 | **跨仓库 342 条 P/Invoke 声明做了"调用点→声明"回溯，0 处读取未标 `SetLastError=true` 的声明** → §4.2 |
| `SetLastError = true` | 149 | 覆盖全部会读错误的 API |
| `== IntPtr.Zero` | 25 | 句柄/指针判空，方向正确 |
| `Marshal.Release` | 12 | 逐条配对检查，见 §4.1 |
| `fixed (` | 6 | 均包住调用 |
| `delegate*` | 8 | 函数指针（AOT 兼容），`Stdcall` 在 x64/ARM64 为 no-op |
| `PtrToStructure` | 1 | `ShellUnelevatedLaunch.cs` 的 `TOKEN_ELEVATION`，长度已由 `GetTokenInformation` 回填 |
| `AllocHGlobal` / `FreeHGlobal` | 5 / 5 | 配对 |
| `CoTaskMemFree` | 7 | 配对 |
| `CloseHandle` | 17 | 全部在 `finally` 或成功路径 |
| `throw new` | 3 | — |
| `catch` | 48 | 逐条检查是否吞掉了必须上报的失败（结论见 §3） |
| `GetWindowLong` / `SetWindowLongPtr` | 5 / 5 | — |
| `as uint` / `as int` / `as ushort` / `as byte` | 0 | 无 C# 侧截断转换 |

**返回类型专项（`bool` vs `BOOL` vs `HRESULT`）**：对 Platform + Helpers 下全部 342 条声明逐一比对真实签名，**仅发现 1 处错误**（R19-S9-01）。其余 `bool` 返回者（`SHObjectProperties`、`OpenProcessToken`、`GetTokenInformation`、`InitializeProcThreadAttributeList`、`CreateProcess`、`PrintWindow`、`BitBlt`、`SetWindowSubclass`、`EnumDisplayDevicesW`、`GetMonitorInfoEx` 等）确为 `BOOL`；所有 `HRESULT` 返回者（`SHQueryUserNotificationState`、`SHOpenWithDialog`、`SHLoadIndirectString`、`SHParseDisplayName`、`SHGetImageList`、`DwmGetWindowAttribute`、`PropVariantFromString`、`SHGetPropertyStoreFromParsingName` 等）均声明为 `int`。

### 1.3 ABI 专项

逐字段核对结论见 **§4.1**（16/16 通过）。此处只列核对维度与结论：

| 维度 | 结论 |
|---|---|
| 字段类型 | 16/16 一致（`*mut u16`↔`char*`、`u32`↔`uint`、`i32`↔`int`、`f64`↔`double`、`u64`↔`ulong`） |
| 字段顺序 | 16/16 一致 |
| 偏移与总大小 | 16/16 一致，且与头文件 `*_SIZE_64` 宏、Rust `*_SIZE_64` 常量、C# `sizeof()` 三方吻合 |
| 对齐 | 全部结构体为 8 字节对齐；`ShortcutUiResolveResultV2` 的 `reserved[3]` 落在偏移 40（8 对齐）→ 总长 64，与 `_SIZE_64 64` 一致 |
| `struct_version` | shortcut 系列 = 2（`DESKBOX_NATIVE_STRUCT_VERSION_2`），其余 4 类 = 1；C# 侧逐一对齐 |
| 能力位掩码 | bit0–bit8 = 511，头文件累积别名链终点亦为 511 |
| 导出函数签名 | 10/10 一致：`u32` 返回 + `(const T*, T*)` 双指针 + `extern "C"`↔`__cdecl` |
| 空指针/空串约定 | Rust 要求 `length_chars == 0 ⇒ data.is_null()`；C# `NativeUtf16String` 构造函数 `Data = lengthChars == 0 ? null : data` 严格满足 |
| panic 跨 ABI | 不可能（`panic="abort"` 双 profile + 0 处 `catch_unwind` + 构建脚本不覆盖 `-C panic`） |
| 结果信封先验 | 10/10 导出先校验 `result` 信封再写任何字节，size/version 不符时 `result` 保持调用方原值 |

### 1.4 深读清单与空白

**深读总量 ≈ 12,960 行**（Rust 生产 4,053 + proxy 生产 2,433 + 头文件 532 + C# ABI 后端 2,499 + Platform 2,760 + Helpers/脚本参照 ≈683），达到 ≥10,000 行要求。

**明确空白（未深读，不参与立案）**

1. `native/deskbox-audio-session-fixture/src/main.rs`（235 行）—— 测试夹具，不进入产品二进制；仅按 `Cargo.toml` 成员关系确认其在 workspace 内、受同一 `panic="abort"` profile 约束。
2. `src/DeskBox/Platform/Win32Helper.cs`（3,627 行）—— **仅做模式扫描 + 26 条 `extern` 声明逐条比对 + 关键区段抽读**，未逐行深读。这是本报告最大的覆盖空白；其风险集中在窗口子类化（`SetWindowSubclass`/`DefSubclassProc`）与显示器枚举（`EnumDisplayDevicesW`/`GetMonitorInfoEx`）。已核对的 26 条声明返回类型全部正确。
3. `Win32Helper.DisplayTiming.cs`(214)、`Win32Helper.ScreenCapture.cs`(142)、`Win32Helper.SessionDisplayFont.cs`(119)、`StorageMigrationNativeMethods.cs`(115)、`StorageBusTypeHelper.cs`(145)、`EverythingNativeMethods.cs`(122)、`ProcessDiagnosticsNativeMethods.cs`(92)、`DragDropPermissionNativeMethods.cs`(140)、`ShellIconNativeMethods.cs`(138) —— 做了签名级核对（返回类型/结构体字段/常量值），未逐行深读逻辑。
4. Rust 测试模块（`lib.rs` 1446–3075、`music_volume.rs` 546–703、`quick_access.rs` 452–495、`main.rs` 2434–2882）—— 只用于确认"生产代码中无 panic 入口"，未审查测试本身的正确性。

---

## 2 缺陷清单

### R19-S9-01 · P2 · 置信度：高 · `SetCurrentProcessExplicitAppUserModelID` 被声明为 `bool`，实为 `HRESULT`；调用方还无条件打印成功

- **位点**：`src/DeskBox/Platform/JumpListNativeMethods.cs:12-15`；消费方 `src/DeskBox/Services/JumpListService.cs:28-29`
- **代码**：
  ```csharp
  [DllImport("shell32.dll", EntryPoint = "SetCurrentProcessExplicitAppUserModelID",
      CharSet = CharSet.Unicode, SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static extern bool SetCurrentProcessExplicitAppUserModelID(string appId);
  ```
  ```csharp
  JumpListNativeMethods.SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
  App.LogVerbose($"[JumpList] AUMID registered: {AppUserModelId}");
  ```
- **触发条件**：`RegisterAppUserModelId()` 在启动早期无条件调用。只要该 API 返回失败 `HRESULT`（例如 MSIX 包已由清单固定身份、AUMID 字符串非法、或进程此前已显式设置过不同 AUMID），即触发。
- **影响**：
  1. **语义反转**：真实导出返回 `HRESULT`。`S_OK (0)` 被 `UnmanagedType.Bool` 读成 **false（失败）**，而任意失败 `HRESULT`（非零，如 `0x80070057`）被读成 **true（成功）**。任何未来按返回值分支的调用方都会得到完全颠倒的判断。
  2. **日志说谎**：当前调用方直接丢弃返回值并无条件记录 `"[JumpList] AUMID registered"`，所以 AUMID 注册失败时日志仍报成功。任务栏分组 / Jump List 绑定失效将没有任何可观测线索。
- **根因**：把 `HRESULT` 当成 `BOOL` 声明。`[return: MarshalAs(UnmanagedType.Bool)]` 只是把 `bool` 的默认编组写显式，掩盖了真正的问题——返回类型本身错了。
- **修法**：
  ```csharp
  [DllImport("shell32.dll", EntryPoint = "SetCurrentProcessExplicitAppUserModelID",
      CharSet = CharSet.Unicode, PreserveSig = true)]
  internal static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
  ```
  调用方改为 `int hr = ...; if (hr < 0) App.Log($"[JumpList] AUMID registration failed: HRESULT=0x{hr:X8}");`，成功时才记录成功。注意 `SetLastError = true` 对 `HRESULT` 型 API 无意义，可一并去掉。
- **同根位点**：全 Platform + Helpers 342 条声明中仅此 1 处（已逐条比对，见 §1.2）。`EverythingNativeMethods`、`ShellIconNativeMethods`、`Kernel32NativeMethods` 中的 `bool` 声明均为真 `BOOL`，不属同根。

### R19-S9-02 · P2 · 置信度：中 · 右键菜单 `lpDirectory` 用 UTF-8 字节填充，而该字段是 ANSI（系统 ACP）

- **位点**：`native/deskbox-thumbnail-proxy/src/main.rs:1630-1633`（构造），使用于 `:1652-1656`
- **代码**：
  ```rust
  let mut parent_ansi: Vec<u8> = parent_path
      .map(|parent| parent.to_string_lossy().into_owned().into_bytes())
      .unwrap_or_default();
  parent_ansi.push(0);
  ...
  lpDirectory: if parent_ansi.len() > 1 { PCSTR(parent_ansi.as_ptr()) } else { PCSTR::null() },
  ```
- **触发条件**：在**含非 ASCII 字符的目录**（中文/日文/俄文等）中对文件打开右键菜单，并选中一个**读取 `lpDirectory`（ANSI 字段）而非 `lpDirectoryW`** 的第三方 Shell 扩展菜单项（"Git Bash Here"、"在此处打开命令行"、各类压缩/编辑器扩展的常见写法）。
- **影响**：`lpDirectory` 的文档类型是 `LPCSTR`，按**系统 ANSI 代码页**解释。代码塞进去的是 UTF-8 字节，在 ACP≠65001 的系统上必然乱码。处理器据此定位工作目录 → 打开错误目录、报错，或把操作落到意料之外的路径。
- **反向求证（已做）**：`invoke_mask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE`（`main.rs:1639`），同时填了 `lpDirectoryW`（`:1663-1667`）。**符合规范的处理器会读 W 字段，不受影响**；受影响的只是忽略 `CMIC_MASK_UNICODE` 的处理器。因此定级 P2 而非 P1：错误是确定的，但爆炸半径受限于不规范处理器。若复核者判定现实中所有目标处理器都读 W 字段，可降为 P3。
- **根因**：`OsStr → String → UTF-8 bytes` 的便捷转换被当成了"ANSI 转换"。Windows 上没有任何隐式路径能从 UTF-16 得到 ACP 字节串。
- **修法**：`WideCharToMultiByte(CP_ACP, 0, wide_ptr, len, ...)` 转换，失败时退回 `PCSTR::null()`；或直接不填 `lpDirectory`（在 `CMIC_MASK_UNICODE` 下合法），把工作目录责任交给 `lpDirectoryW`。
- **同根位点**：同文件 `:1754` 与 `:1841` 的 `label.len()`（UTF-8 字节数当字符数用，见 R19-S9-07）；`main.rs:1717` 的 `GetCommandString` 中 `cchMax` 传 `buffer.len()`（此处**正确**，因为缓冲区是 `[u16; 64]`，长度单位就是字符）。全文件仅 `:1630` 一处真正跨编码。

### R19-S9-03 · P3 · 置信度：高 · `read_stored_raw` 任一字段失败即整次读取作废

- **位点**：`native/deskbox-native/src/shortcut.rs:637-760`（五个 `capture_field(...)?` 串行）
- **触发条件**：`IShellLinkW` 的五个 getter 中任意一个返回失败 HRESULT。现实中最常见的是 `GetIconLocation` 对某些特殊 `.lnk` 返回非零，或 `GetDescription` 在描述字段损坏时失败。
- **影响**：本可读出 4 个字段的请求整体返回 `STATUS_OPERATION_FAILED`，调用方拿到 `ShortcutInfo` 全空。C# 侧 `ShortcutNativeBackend.Invoke` 在 `Status != StatusOk` 时直接 `NativeFailure`，不会退回逐字段结果。用户体验：一个"图标读不出来"的快捷方式，连名字和目标都读不到。
- **反向求证（已做）**：C# oracle `ShortcutHelper.cs:334-348` 对每个 getter 单独处理，单个失败不影响其余字段 → **Rust 与 oracle 行为不等价**。这是真实的等价性缺口，不是设计取舍（`read_effective_diagnostic` 也是逐字段独立处理，说明作者知道该模式）。
- **根因**：把"五个独立可选字段"写成了"五步必需流水线"。
- **修法**：`capture_field` 失败时只记 `*_hresult` 并 `continue`，让 `present_fields`/`succeeded_fields` 自然表达"哪些字段可用"；仅当**全部**字段失败时才返回 `OPERATION_FAILED`。
- **同根位点**：`shortcut.rs:761-823` `read_effective_diagnostic` 已采用独立处理，可作为改法参照。

### R19-S9-04 · P3 · 置信度：确定 · `read_effective_diagnostic` 用成功码 `S_FALSE` 表示失败，该码被原样上报为失败原因

- **位点**：`native/deskbox-native/src/shortcut.rs:761-823`（`return Err(DESKBOX_NATIVE_S_FALSE)`）；消费于 `:503-626` `execute_shortcut` 的 `Err(hresult) => finish(result, STATUS_OPERATION_FAILED, hresult)`
- **代码**：`if result.present_fields & DESKBOX_SHORTCUT_FIELD_TARGET_PATH == 0 { return Err(DESKBOX_NATIVE_S_FALSE); }`
- **触发条件**：有效目标模式下 `GetPath` 成功但返回空串（目标已不存在 / 链接仅有 IDList 无路径）。
- **影响**：`result.operation_hresult` 被写成 `0x00000001`。按 HRESULT 约定 `>= 0` 即成功，诊断日志会出现"失败原因 = 成功码"的自相矛盾记录，排障时被误读为"没有错误却失败了"。
- **根因**：`Err(i32)` 这个返回类型被同时用来表达"失败"和"成功但无结果"，语义过载。
- **修法**：改用专用哨兵（如 `Err(DESKBOX_NATIVE_HRESULT_NOT_ATTEMPTED)` 或新增 `STATUS_EMPTY_RESULT`），或把该情形建模为 `Ok(())` + `present_fields == 0`，由 C# 侧按"目标缺失"处理。
- **同根位点**：`shortcut.rs:444` 的 `!= S_OK` 判断（R19-S9-05）是同一类"HRESULT 语义不统一"。

### R19-S9-05 · P3 · 置信度：确定 · `IPersistFile::Save` 用 `!= S_OK` 判定成功，把 `S_FALSE` 当失败

- **位点**：`native/deskbox-native/src/shortcut.rs:444`
- **代码**：`if save_hresult.0 != DESKBOX_NATIVE_S_OK { ... }`
- **触发条件**：`Save` 返回 `S_FALSE (1)`。同文件其余所有成功判定都用 `hresult_succeeded(h) = h >= 0`（`:876`），`Save` 是唯一例外。
- **影响**：写快捷方式被判定失败并上报 `OPERATION_FAILED`，但文件实际已写出 → 调用方可能提示失败而磁盘上已产生/更新了 `.lnk`，形成"报错但已生效"的不一致状态。
- **反向求证（已做）**：`IPersistFile::Save` 文档化为 `S_OK` 或错误码，`S_FALSE` 不是常规返回，故实际触发概率低 → P3 而非 P2。
- **根因**：局部手写判定未复用同文件的 `hresult_succeeded` 助手。
- **修法**：`if !hresult_succeeded(save_hresult.0) { ... }`。
- **同根位点**：`com_scaffold.rs` 的 `should_uninitialize = (com_hresult.0 == S_OK || com_hresult.0 == S_FALSE)` 是同一问题的另一种写法（此处行为正确，因为刻意把 S_FALSE 计入"需要 CoUninitialize"）。

### R19-S9-06 · P3 · 置信度：确定 · 截断判定启发式在"恰好 capacity−1 个字符"时误报

- **位点**：`native/deskbox-native/src/shortcut.rs:839`
- **代码**：`if first_nul.is_none() || source_length >= source.len().saturating_sub(1) { result.source_truncated_fields |= field.mask(); }`
- **触发条件**：字段值长度恰为 259（`source.len() == 260`，`source.len()-1 == 259`）。
- **影响**：一个完整无截断的 259 字符值被标记为"已截断"。目前该位只进诊断字段、不改变控制流（`caller_buffer_too_small_fields` 才是驱动状态码的那个），因此仅污染诊断可信度。
- **反向求证（已做）**：`read_stored_raw` 的缓冲区是 `[0u16; 260]`，`GetPath(...,260,...)` 在值长 259 时写入 259 字符 + NUL，`first_nul` 存在于下标 259，`source_length = 259 >= 259` → 置位。确认误报成立。同时确认该位不影响 `result.status`（`execute_shortcut` 只看 `caller_buffer_too_small_fields`）→ P3。
- **根因**：用 `>= len-1` 近似"缓冲区被填满且无终止符"，但终止符存在时该条件仍可成立。
- **修法**：`source_length >= source.len()`（即 `first_nul.is_none()`）才是真正的"无终止符"信号；若要检测"刚好写满"，需比较 getter 的写入长度而非 NUL 位置。
- **同根位点**：无。

### R19-S9-07 · P3 · 置信度：确定 · 宿主"重命名"菜单项用 UTF-8 字节长度做 256 上限判断，长 CJK 标签被静默丢弃

- **位点**：`native/deskbox-thumbnail-proxy/src/main.rs:1754`、`:1841`
- **代码**：`if label.is_empty() || label.len() > CONTEXT_MENU_CUSTOM_LABEL_MAX_LEN { return Ok(()); }`（`label: &str`，`len()` 为 UTF-8 字节数，常量为 256）
- **触发条件**：本地化标签在 UTF-8 下超过 256 字节，即约 85 个 CJK 字符 / 128 个两字节字符。
- **影响**：重命名菜单项**静默消失**（返回 `Ok(())`，无日志）。当前 13 个语言包的标签远短于此，故现实中不触发 → P3。但这是"按语言环境改变功能可用性"的一类隐患。
- **反向求证（已做）**：紧邻的 `cch: (label_buffer.len().saturating_sub(1)) as u32`（`:1774`）用的是 `Vec<u16>` 长度，**单位正确**；只有两处守卫用错了 `label.len()`。故不是系统性错误。
- **根因**：`str::len()` 返回字节数，与 `CONTEXT_MENU_CUSTOM_LABEL_MAX_LEN` 的字符语义不符。
- **修法**：`label.chars().count() > CONTEXT_MENU_CUSTOM_LABEL_MAX_LEN`（或 `encode_utf16().count()`，与 `InsertMenuItemW` 的字符单位一致）。
- **同根位点**：R19-S9-02 是同一文件里"UTF-8 与平台编码单位混用"的另一处。

### R19-S9-08 · P3 · 置信度：中 · ABI 与 C# 包装层都接受空音乐身份串；空身份会落到"唯一会话"回退，可能命中无关应用

- **位点**：`native/deskbox-native/src/lib.rs:640-657`（`is_valid_music_input_string` 允许 `length_chars == 0` + 空指针）、`:812-843`（`validate_music_volume_request` 不做非空要求）；`native/deskbox-native/src/music_volume.rs:317-410`（`find_session` 的 `SINGLE_FALLBACK` 分支）；`src/DeskBox/Helpers/MusicVolumeNativeBackend.cs:217-222`（`IsValidMusicVolumeInput` 同样接受空串）
- **触发条件**：调用方在尚未获得媒体会话信息时以 `""`/`""` 调用 `GET_SNAPSHOT` 或 `SET_SESSION`。
- **影响**：`contains_meaningful_match` 要求 needle ≥ 3 个 UTF-16 单元（`music_volume.rs` 中 `encode_utf16().count() >= 3`），空 needle 使全部 7 条匹配规则失效 → 进入 `SINGLE_FALLBACK`：**当系统上恰好只有一个非系统音频会话时，把那个（无关）应用的音量当作本应用的会话音量读出或写入**。这是"改错应用的音量"。
- **反向求证（已做，故降为 P3）**：`MusicVolumeService.GetVolumeAsync`（`MusicVolumeService.cs:28`）与 `TrySetSessionVolumeAsync`（`:43`）**在当前仓库中没有生产调用方**——全仓检索只命中定义本身、`MusicVolumeService.cs:129` 的内部调用，以及 `App.AotMusicVolume*` 冒烟分部。因此该路径现实不可达。但 `MusicWidgetViewModel.cs:44` 与 `MusicWidgetViewModel.MediaInfo.cs:58` 把 `_sourceAppUserModelId` 初始化为 `string.Empty`，证明空身份在运行时**确实会出现**；一旦有人接上生产调用方，本条立即升级为 P2。
- **根因**：ABI 把"身份"建模为可空字符串，而匹配算法在身份为空时没有"拒绝"分支，只有"尽力猜测"分支。
- **修法**：`SET_SESSION`/`GET_SNAPSHOT` 在 `source_app_user_model_id.length_chars == 0 && source_display_name.length_chars == 0` 时返回 `STATUS_INVALID_ARGUMENT`；或在 `find_session` 中当两个 needle 都短于 3 个 UTF-16 单元时禁用 `SINGLE_FALLBACK`，只报 `S_FALSE`。
- **同根位点**：`quick_access.rs` 的 `item_matches_path` 用未归一化的 `target_path` 与已归一化的 `item.Path` 比较（见 §3 观察 3），同属"输入未规范化就进入匹配"。

### R19-S9-09 · P3 · 置信度：中 · `matching_kind` 的优先级只在单个会话内生效，首个命中即返回，弱匹配可压过强匹配

- **位点**：`native/deskbox-native/src/music_volume.rs:413-448`（`matching_kind` 的规则优先级）与 `find_session` 中的 `return Ok(Some(...))`（首个非 `NONE` 命中立即返回）
- **触发条件**：会话 A 只命中第 6 优先级规则（`IDENTIFIER_DISPLAY_NAME`），会话 B 命中第 1 优先级规则（`IDENTIFIER_APP_ID`），且 A 在枚举顺序中先出现。
- **影响**：选中弱匹配的会话，音量读写落到错误的播放器实例。`match_kind` 字段会把这次弱匹配如实上报（C# 侧只校验 `<= 7`，不按等级复核），因此问题不会自我暴露。
- **反向求证（已做）**：代码注释把 7 条规则描述为"优先级"，说明作者意图是**全局最优**；实现却是**首个非空**。二者在单会话场景等价，多会话场景不等价。由于需要"同一台机器同时有多个会话且强弱规则交叉命中"，概率不高 → P3。
- **根因**：优先级表被实现成"短路求值"而非"打分取最大"。
- **修法**：遍历全部会话，记录 `(match_kind, candidate)` 并取 `match_kind` 最小者；`SINGLE_FALLBACK` 仅在无任何非 `NONE` 命中时使用。
- **同根位点**：`find_session` 中的三处 `Err => continue`（`GetSession`/`cast::<IAudioSessionControl2>`/`cast::<ISimpleAudioVolume>`）本身正确，不属同根。

### R19-S9-10 · P3 · 置信度：低 · 鼠标钩子线程在 2 秒握手超时后被遗弃，可能留下永久 WH_MOUSE_LL 钩子

- **位点**：`native/deskbox-thumbnail-proxy/src/main.rs:333`（`install_menu_mouse_hook`），`MouseHookGuard` 的 `Drop`（`PostThreadMessageW(WM_QUIT)` + `done.recv_timeout(2s)`）
- **触发条件**：`SetWindowsHookExW(WH_MOUSE_LL, ...)` 后线程 id 回传通道在 2 秒内没有数据（系统高负载 / 线程调度饥饿）。
- **影响**：`install_menu_mouse_hook` 返回 `None` → `MENU_HOOK_INSTALLED` 为 false → `MouseHookGuard` 不存在 → 无人向该线程发 `WM_QUIT`。若该线程随后成功装上了钩子并进入消息泵，它会一直存活到进程退出。低层鼠标钩子会让系统把每个鼠标事件同步派发到该线程，理论上可拖慢全桌面输入。
- **反向求证（已做）**：进程是短命的独立代理（`DeskBox.ThumbnailProxy.exe`），随每次右键菜单用完即退，因此泄漏寿命受限于一次菜单调用 → P3/低。另：`main.rs:1603-1607` 的注释明确说明"钩子必须在 InvokeCommand 之前消失，否则阻塞的钩子线程会拖停整个桌面输入管线"，说明作者已识别该风险，只是没覆盖握手超时这条路径。
- **根因**：`recv_timeout` 失败分支只丢弃句柄，没有向已创建的线程补发退出信号。
- **修法**：超时后在返回 `None` 前对已捕获的 `thread_id`（若能拿到）`PostThreadMessageW(WM_QUIT)`；或让钩子线程在装钩子前先检查一个"已放弃"原子标志，若已放弃则直接退出。
- **同根位点**：无。

### R19-S9-11 · P3 · 置信度：确定 · `ComVtable.Slot<T>` 每次调用都新建委托，COM 热路径上产生持续分配

- **位点**：`src/DeskBox/Platform/ComVtable.cs`（`Slot<T>` 实现）
- **代码**：`Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(comObject), slot * IntPtr.Size))`
- **触发条件**：任何走裸 vtable 的 COM 调用（`QueryInterface`、`IPersistFile::Load/Save`、`IShellLinkW::GetIDList`、`IShellItem::GetDisplayName`、`IEnumAssocHandlers::Next`、`IAssocHandler::Invoke` 等）。
- **影响**：每次调用分配一个委托对象 + 一次 `GetDelegateForFunctionPointer`（该 API 内部有缓存但仍有查找与委托分配开销）。在拖放/图标枚举这类高频路径上累积 GC 压力。
- **反向求证（已做）**：`ComVtable` 的存在理由已在注释中记录（NativeAOT 上 `ComImport` RCW 编组不存在，1.5.9 零售验收实证），所以不能简单换回 `ComImport`；且所有调用点的委托类型都是静态已知的，AOT 安全。故仅是性能项 → P3。
- **根因**：无委托缓存。
- **修法**：按 `(Type, slot)` 缓存委托（`static readonly ConcurrentDictionary<(Type,int), Delegate>` 或每类型一组 `static readonly` 字段），`Slot<T>` 改为查表。
- **同根位点**：无。

---

## 3 观察项（不立案，但应记录）

1. **`Win32Helper.cs` 覆盖不足**：3,627 行仅做模式扫描 + 26 条 `extern` 声明核对。若后续轮次需要，应优先深读其中的窗口子类化与显示器枚举路径（`SetWindowSubclass`/`RemoveWindowSubclass`/`DefSubclassProc`、`EnumDisplayDevicesW`/`EnumDisplaySettings`/`GetMonitorInfoEx`）。
2. **`MusicVolumeService` 的会话音量路径无生产调用方**：`GetVolumeAsync`/`TrySetSessionVolumeAsync` 只有定义与 `App.AotMusicVolume*` 冒烟分部引用。这使 R19-S9-08 降级为 P3，同时也意味着该服务的会话逻辑只被冒烟测试覆盖。
3. **`quick_access.rs` 的路径比较不对称**：`item_matches_path` 把 `item.Path` 归一化后与**未归一化**的 `target_path` 比较（`normalize_full_path(&normalized)` vs 原始输入）。若调用方传入相对路径、带 `.`/`..` 的路径或 8.3 短名，比较会失败并静默落到 `NOT_PINNED` / `fallback_used = 1`。C# 侧目前传入的是已 `Path.GetFullPath` 的路径，故现实不触发；但这是 ABI 契约上的隐含要求，未在头文件或 README 中声明。
4. **`quick_access.rs` 的 `query_pin_state` 在属性读取失败时仍返回"成功"**：`FolderItem2` 转换失败或 `ExtendedProperty` 失败时执行 `property_hresult = err; return finish(STATUS_OK, S_OK, true)`，`pin_state` 停留在 `UNKNOWN(0)` 且 `operation_succeeded = 1`。C# 侧接受 `UNKNOWN`（只校验 `> Pinned`），因此"查询失败"与"未知"在协议层不可区分。这是有意的降级设计，但下游无法据 `operation_succeeded` 判断结果有效性。
5. **`recycle_bin.rs` 的 `matched_count` 语义**：QUERY 返回全部匹配数，RESTORE 要求恰好 1 个匹配，`> 1` 时返回 `E_UNEXPECTED` 且不恢复。行为正确，但"同名同源目录多个回收站项"时用户会看到一次通用失败而非可理解的提示。
6. **`music_volume.rs` 的 `process_name` 每会话分配 `vec![0u16; 32_768]`**（64 KiB）。会话数通常 < 20，可接受；若枚举在 UI 线程同步调用则单次快照可达 ~1 MiB 临时分配。
7. **`explorer_shell_launch.rs` 无 `arguments` 字段**：`ShellExecute` 的 `lpParameters` 恒为空 BSTR。若未来需要"用 X 打开并传参"，ABI 需升版（当前 `ExplorerShellLaunchRequestV1` 只有 path/working_directory/verb）。
8. **头文件独有常量**：`DESKBOX_SHORTCUT_DEFAULT_RESOLVE_TIMEOUT_MS 3000u` 与 `DESKBOX_SHORTCUT_MAX_RESOLVE_TIMEOUT_MS 65535u`（`include/deskbox_native.h:137-138`）在 Rust 侧没有对应常量，实际取值分别硬编码在 C# 默认参数与 `lib.rs:1148-1208` 的 `timeout_ms > u16::MAX` 校验里。三方一致，但"常量只在头文件存在"意味着改一处不会触发另一处的编译错误。
9. **`transmute` 依赖未文档化 uxtheme 序号**：`main.rs:409/418/428/438` 按序号 135/133/136/104 解析。序号随 Windows 版本可能变化；当前实现用 `LoadLibraryExW(LOAD_LIBRARY_SEARCH_SYSTEM32)` 固定来源并在失败时降级为浅色主题，风险可控，但这是全层唯一的"版本脆弱"点。
10. **`Cargo.toml` 未设 `overflow-checks`**：dev profile 默认开启（`panic="abort"` 下算术溢出会杀进程），release 关闭（静默回绕）。两侧行为不一致，调试构建暴露的溢出在零售版不可见。`main.rs:2348` 的 `debug_assert_eq!(output.len(), BITMAP_PIXEL_OFFSET)` 同理——dev 下断言失败会 abort 整个代理进程且无日志。

---

## 4 契约与架构隐患

### 4.1 ABI 逐字段核对结论（16/16 通过）

核对基准三方：`native/deskbox-native/src/lib.rs` 的 `#[repr(C)]` 定义（`:163-447`）、`native/include/deskbox_native.h` 的 typedef 与 `*_SIZE_64` 宏（`:145-161`）、C# `[StructLayout(LayoutKind.Sequential)]`（`ShortcutNativeBackend.cs:838-1012`、`QuickAccessNativeBackend.cs:252-295`、`RecycleBinNativeBackend.cs:208-248`、`MusicVolumeNativeBackend.cs:267-306`、`ExplorerShellLaunchNativeBackend.cs:230-267`）。

| 结构体 | Rust 大小 | 头文件宏 | C# `sizeof` | 结论 |
|---|---|---|---|---|
| `DeskBoxNativeUtf16BufferV1` | 16 | 16 | 16 | 一致（`ptr` + `u32 capacity_chars` + `u32 reserved0`） |
| `DeskBoxNativeUtf16StringV1` | 16 | 16 | 16 | 一致（`ptr` + `u32 length_chars` + `u32 reserved0`） |
| `DeskBoxShortcutReadRequestV2` | 144 | 144 | 144 | 一致（4×u32 + ptr + 2×u32 + 5×Buffer + 4×u64） |
| `DeskBoxShortcutReadResultV2` | 136 | 136 | 136 | 一致（19×4B + i32 icon_index + 5×u32 required_chars + u32 reserved0 + 4×u64） |
| `DeskBoxShortcutResolveRequestV2` | 192 | 192 | 192 | 一致（4×u32 + ReadRequest + 4×u64） |
| `DeskBoxShortcutWriteRequestV2` | 144 | 144 | 144 | 一致（3×u32 + i32 icon_index + 6×String + 4×u64） |
| `DeskBoxShortcutWriteResultV2` | 96 | 96 | 96 | 一致（16×4B + 4×u64） |
| `DeskBoxShortcutUiResolveRequestV2` | 64 | 64 | 64 | 一致（4×u32 + String + u64 owner_hwnd + 3×u64） |
| `DeskBoxShortcutUiResolveResultV2` | 64 | 64 | 64 | 一致（9×4B + u32 resolve_flags，`reserved[3]` 在偏移 40 → 64） |
| `DeskBoxMusicVolumeRequestV1` | 88 | 88 | 88 | 一致（4×u32 + 2×String + f64 volume@48 + 4×u64） |
| `DeskBoxMusicVolumeResultV1` | 104 | 104 | 104 | 一致（14×4B + 2×f64 + 4×u64） |
| `DeskBoxExplorerShellLaunchRequestV1` | 96 | 96 | 96 | 一致（4×u32 + 3×String + 4×u64） |
| `DeskBoxExplorerShellLaunchResultV1` | 88 | 88 | 88 | 一致（12×4B + u32 operation_succeeded + u32 reserved0 + 4×u64） |
| `DeskBoxQuickAccessRequestV1` | 96 | 96 | 96 | 一致（4×u32 + 3×String + 4×u64） |
| `DeskBoxQuickAccessResultV1` | 112 | 112 | 112 | 一致（14×4B + pin_state/matched_item/fallback_used/reserved0 + 4×u64@80） |
| `DeskBoxRecycleBinRequestV1` | 80 | 80 | 80 | 一致（4×u32 + 2×String + 4×u64） |
| `DeskBoxRecycleBinResultV1` | 104 | 104 | 104 | 一致（13×4B + matched/restored/succeeded/reserved0/reserved1 + 4×u64） |

**其余 ABI 维度**

- **导出面**：10/10 一致，`#[unsafe(no_mangle)] pub unsafe extern "C"` ↔ `DESKBOX_NATIVE_CALL`（`__cdecl`）。x64/ARM64 上 `extern "C"` 即 C 默认调用约定，`__cdecl` 与之一致。
- **能力位**：bit0 StoredRaw / bit1 EffectiveDiagnostic / bit2 ResolveNoUi / bit3 Write / bit4 ResolveWithUi / bit5 MusicVolume / bit6 ExplorerShellLaunch / bit7 QuickAccess / bit8 RecycleBin ⇒ 511。头文件累积别名链（STAGE_3C2 → 4C → 4D4A → 4D4B → 5B4C1B1）终点同为 511。
- **相位掩码**：music 6 位 ⇒ C# `0x3F`；explorer 7 位 ⇒ `0x7F`；quick-access 10 位 ⇒ `0x3FF`；recycle-bin 8 位 ⇒ `0xFF`。Rust 侧相位常量集合与掩码位宽逐一对应（`lib.rs:72-143`）。**shortcut 的 C# 侧不校验 `attempted_phases`**（Rust 有 5 个相位 bit0–4），属一致性缺口但非缺陷。
- **状态码/HRESULT**：0–9 状态码、`S_OK=0`、`S_FALSE=1`、`E_NOTIMPL`、`E_INVALIDARG`、`INSUFFICIENT_BUFFER`、`NOT_ATTEMPTED=0x8000000A` 两侧一致。
- **结果信封先验**：10/10 导出先校验 `result` 信封（空指针 ⇒ `INVALID_ARGUMENT`；size/version 不符 ⇒ `INCOMPATIBLE_STRUCT`，此路径**不写 `result`**），再 `result.write(empty_*_result())`，再校验请求。`finish`/`finish_write`/`finish_ui_resolve` 始终 `result.status = status` 并返回同一值，因此 C# 的 `returnedStatus == result.Status` 不变式在所有路径上成立。
- **缓冲区安全**：`capture_field` 在 `output.capacity_chars < required_chars` 时只置 `caller_buffer_too_small_fields` 并返回，**不写任何字节**；写入路径 `copy_nonoverlapping(value.as_ptr(), output.data, value.len())` + 终止符，`value.len() + 1 <= capacity` 已成立，无越界。
- **panic 跨 ABI**：见 §0。`native/Cargo.toml:9-10`（dev）与 `:12-16`（release）双 profile `panic="abort"`；`scripts/build-rust-native.ps1:109-122` 仅注入 `-C target-feature=±crt-static` 并清空 `RUSTFLAGS`，**不覆盖 `-C panic`**；全仓 `catch_unwind` = 0。结论：契约成立，但机制是"进程 abort"而非"捕获降级"——台账必须这样记，否则后人会去找不存在的 `catch_unwind`。

### 4.2 已排除候选（不计立案）

| # | 假设 | 排除依据 |
|---|---|---|
| E1 | "Rust 拒绝长快捷方式值（>259 字符）而 C# oracle 静默截断 ⇒ 等价性回退/数据丢失" | **不成立**。`ShortcutHelper.cs:18` `private const int MAX_PATH = 260;`，`:334-348` 用 `new StringBuilder(MAX_PATH)` + 各 getter 传 `MAX_PATH`。oracle 有完全相同的 260 上限。Rust 以 `BUFFER_TOO_SMALL` 显式失败，比 oracle 的静默截断**更安全**。 |
| E2 | "`Marshal.GetLastPInvokeError()` 在 `Load` 中读到陈旧错误，因为 `LoadLibraryEx` 未声明 `SetLastError`" | **不成立**。`Kernel32NativeMethods.cs:31-33` 明确 `[LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", SetLastError = true)]`。 |
| E3 | "`GlobalUnlock` 成功时返回 FALSE，15 处调用若按 bool 分支会误判" | **不成立**。15 处全部丢弃返回值（`_ = GlobalUnlock(...)` 或裸语句）：`NativeDropDescriptionWriter.cs:142/:230`、`Win32Helper.cs:844`、`NativeDropTarget.cs:1838/:2244/:2388`、`ShellClipboardHelper.cs:218/:356/:403/:446`、`FileDragSourceGuardDataObject.cs:188/:291`、`ContentWidgetWindow.AotNativeDropSmoke.cs:573`。 |
| E4 | "`BUFFER_TOO_SMALL` 是一条真实的数据丢失路径" | **不成立**。`read_stored_raw` 用 `[0u16; 260]`，C# 调用方 capacity 也是 260，故 `required_chars = value.len()+1 <= 260 == capacity`，`caller_buffer_too_small_fields` 通过已发布的包装层**不可达**。仅当调用方传更小缓冲区时才可能触发；此时无任何 C# 重试路径（记为 §3 观察）。 |
| E5 | "生产代码里的 6 处 `.unwrap()` 会在 `panic="abort"` 下杀掉代理进程" | **不成立**。`main.rs:1374/1375/1376/1393/1394/1395` 全部是 `u32::from_le_bytes(header[0..4].try_into().unwrap())` 形式，对定长数组的定长子切片做 `try_into()`，编译期可证不会失败。 |
| E6 | "`read_effective_diagnostic` 不填 description/working_directory/icon 是漏实现" | **不成立**。该模式的设计意图是"有效目标诊断"只回答目标与参数；C# `ShortcutNativeBackend.Invoke` 也只在 `mode == ModeStoredRaw` 时解码其余三个字段，两侧契约一致。 |
| E7 | "`recycle_bin.rs` 单个枚举项失败会中断整个扫描" | **不成立**。`items.Item(...)` 失败是 `enumerate_hresult = err; continue`（注释明确"R2 ⑦-2"），且循环后无条件 `enumerate_hresult = S_OK`。 |
| E8 | "`DeferCore` 中抛异常的被延迟动作会阻塞后续重放" | **不成立**。`PendingItem.Invoker` 是 `async` lambda，同步抛出会被捕获进返回的 Task，不会从 `_ = item.Invoker()` 逸出。 |
| E9 | "`ShellOpenWithInterop.TryShowOpenAsDialog` 的 `PreserveSig=false` 会把非取消类 `COMException` 抛给上层" | **不成立**。唯一调用方 `ShellOpenWithHelper.ShowChooseAppDialog` 用 `try/catch (Exception)` 包裹并返回 false。 |
| E10 | "`ShellOpenWithHelper` 在 `TryCreateEntry` 失败时泄漏 handler 指针" | **不成立**。`GetRecommendedApps` 在 `TryCreateEntry` 返回 null 时显式 `Marshal.Release(handlerPtr)`。 |
| E11 | "Rust `write_shortcut` 无法清空已有图标，而 C# oracle 可以" | **不成立**。C# oracle 全文**从未调用** `SetIconLocation`（`ShortcutHelper.cs` 只有 `IShellLinkW` 声明与一个 `[Out] StringBuilder pszIconPath` 参数）。Rust 每次写都新建 `ShellLink`，图标路径为空时跳过 `SetIconLocation`（`shortcut.rs:419` `if icon_path.len() > 1`），`Save` 写出无图标的链接——"清空"由省略达成，两侧等价。 |
| E12 | "`install_menu_mouse_hook` 的 `recv_timeout` 超时会留下钩子线程" | **部分成立但已单独立案**（R19-S9-10，P3/低）。此处仅记录：`MouseHookGuard::drop` 的 `done.recv_timeout(2s)` 是另一条路径，正常关闭时不会泄漏。 |

---

## 5 统计

| 项目 | 数值 |
|---|---|
| 深读行数（≈） | 12,960 |
| Rust 源文件 | 9（9,001 行；生产 6,721） |
| 头文件 | 1（532 行） |
| Platform C# 文件 | 38（8,118 行） |
| C# ABI 后端文件 | 5（2,499 行） |
| 模式扫描项 | Rust 21 类、Platform 22 类，全部 100% 覆盖 |
| P/Invoke 声明逐条核对 | 342 条（返回类型 + `SetLastError` 配对） |
| ABI 结构体核对 | 16/16 通过 |
| ABI 导出核对 | 10/10 通过 |
| 立案总数 | **11** |
| P0 | 0 |
| P1 | 0 |
| P2 | 2（R19-S9-01、R19-S9-02） |
| P3 | 9（R19-S9-03 … R19-S9-11） |
| 排除候选 | 12（§4.2，其中 E12 部分成立并已立案） |
| 观察项 | 10（§3） |

**级别分布理由**：本层在 R1–R18 已被反复硬化（RAII 守卫齐全、信封先验一致、C# 侧逐字段防御性校验、ABI 常量三方对齐）。本轮未发现任何"必然触发且破坏数据/安全/崩溃"的路径（无 P0），也未发现"现实条件下功能完全失效"的路径（无 P1）。两条 P2 分别是"静默失败 + 误导日志"（R19-S9-01）与"确定的编码错误但爆炸半径受限于不规范处理器"（R19-S9-02）。

---

## 6 复核命令

以下命令均在 `E:\DeskBox` 下执行，PowerShell 5.1+ 可用。

**R19-S9-01 —— AUMID 返回类型**
```powershell
Select-String -Path src\DeskBox\Platform\JumpListNativeMethods.cs -Pattern 'SetCurrentProcessExplicitAppUserModelID' -Context 2,1
Select-String -Path src\DeskBox\Services\JumpListService.cs -Pattern 'SetCurrentProcessExplicitAppUserModelID' -Context 1,2
# 对照：真实签名返回 HRESULT（见 shellapi.h / shobjidl_core.h）
```

**R19-S9-02 —— lpDirectory 编码**
```powershell
Select-String -Path native\deskbox-thumbnail-proxy\src\main.rs -Pattern 'parent_ansi' -Context 2,3
# 期望看到 into_bytes()（UTF-8）被赋给 PCSTR(lpDirectory)
```

**R19-S9-03 —— 五字段串行 ?**
```powershell
Select-String -Path native\deskbox-native\src\shortcut.rs -Pattern 'capture_field\(' | Select-Object LineNumber,Line
```

**R19-S9-04 —— Err(S_FALSE)**
```powershell
Select-String -Path native\deskbox-native\src\shortcut.rs -Pattern 'return Err\(DESKBOX_NATIVE_S_FALSE\)' -Context 3,1
```

**R19-S9-05 —— Save 用 != S_OK**
```powershell
Select-String -Path native\deskbox-native\src\shortcut.rs -Pattern 'save_hresult\.0 !=' -Context 1,2
Select-String -Path native\deskbox-native\src\shortcut.rs -Pattern 'fn hresult_succeeded'
```

**R19-S9-06 —— 截断启发式**
```powershell
Select-String -Path native\deskbox-native\src\shortcut.rs -Pattern 'saturating_sub\(1\)' -Context 3,3
```

**R19-S9-07 —— label.len() 字节长度**
```powershell
Select-String -Path native\deskbox-thumbnail-proxy\src\main.rs -Pattern 'label\.len\(\) > CONTEXT_MENU_CUSTOM_LABEL_MAX_LEN'
# 对照同一函数的 cch: 计算（用 Vec<u16> 长度，单位正确）
Select-String -Path native\deskbox-thumbnail-proxy\src\main.rs -Pattern 'cch: \(label_buffer'
```

**R19-S9-08 —— 空身份被接受**
```powershell
Select-String -Path native\deskbox-native\src\lib.rs -Pattern 'fn is_valid_music_input_string' -Context 0,18
Select-String -Path native\deskbox-native\src\lib.rs -Pattern 'fn validate_music_volume_request' -Context 0,32
Select-String -Path src\DeskBox\Helpers\MusicVolumeNativeBackend.cs -Pattern 'IsValidMusicVolumeInput' -Context 0,6
# 可达性：应只命中定义与 App.AotMusicVolume*
Select-String -Path src\DeskBox\**\*.cs -Pattern 'GetVolumeAsync|TrySetSessionVolumeAsync' -Recurse
```

**R19-S9-09 —— 首个命中即返回**
```powershell
Select-String -Path native\deskbox-native\src\music_volume.rs -Pattern 'fn matching_kind' -Context 0,40
Select-String -Path native\deskbox-native\src\music_volume.rs -Pattern 'return Ok\(Some\(' -Context 3,1
```

**R19-S9-10 —— 钩子线程超时**
```powershell
Select-String -Path native\deskbox-thumbnail-proxy\src\main.rs -Pattern 'recv_timeout' -Context 6,4
Select-String -Path native\deskbox-thumbnail-proxy\src\main.rs -Pattern 'fn install_menu_mouse_hook' -Context 0,40
```

**R19-S9-11 —— 每次新建委托**
```powershell
Get-Content src\DeskBox\Platform\ComVtable.cs
```

**§1.2 模式扫描复现（Rust）**
```powershell
$rs = Get-ChildItem -Recurse -Path native -Filter *.rs | Where-Object { $_.FullName -notmatch '\\target\\' }
"files=$($rs.Count) lines=$(($rs | ForEach-Object { (Get-Content $_.FullName).Count } | Measure-Object -Sum).Sum)"
foreach ($p in @('unsafe','\.unwrap\(\)','\.expect\(','panic!','transmute','from_raw_parts','static mut','catch_unwind','\bas u32\b','\bas usize\b','Mutex')) {
  $n = ($rs | Select-String -Pattern $p -AllMatches | ForEach-Object { $_.Matches.Count } | Measure-Object -Sum).Sum
  "{0,-18} {1}" -f $p, $n
}
# panic! 与 unwrap() 行号（用于确认是否在测试模块）
$rs | Select-String -Pattern 'panic!|\.unwrap\(\)' | ForEach-Object { "{0}:{1}" -f $_.Filename, $_.LineNumber } | Sort-Object
```

**§1.2 模式扫描复现（Platform）**
```powershell
$p = Get-ChildItem -Recurse -Path src\DeskBox\Platform -Filter *.cs
"files=$($p.Count) lines=$(($p | ForEach-Object { (Get-Content $_.FullName).Count } | Measure-Object -Sum).Sum)"
foreach ($pat in @('\[DllImport\(','\[LibraryImport\(','\[StructLayout\(','SetLastError\s*=\s*true','GetLastWin32Error|GetLastPInvokeError','Marshal\.Release\(','\bunsafe\b','delegate\*','CoTaskMemFree','CloseHandle')) {
  $n = ($p | Select-String -Pattern $pat -AllMatches | ForEach-Object { $_.Matches.Count } | Measure-Object -Sum).Sum
  "{0,-40} {1}" -f $pat, $n
}
```

**§4.1 panic 策略复现**
```powershell
Get-Content native\Cargo.toml
Select-String -Path scripts\build-rust-native.ps1 -Pattern 'encodedRustFlags|crtTargetFeature|panic'
Get-ChildItem -Recurse -Path native -Filter *.rs | Select-String -Pattern 'catch_unwind'   # 期望 0 命中
```

**§4.1 ABI 大小三方对照**
```powershell
Select-String -Path native\include\deskbox_native.h -Pattern '_SIZE_64'
Select-String -Path native\deskbox-native\src\lib.rs -Pattern 'SIZE_64|DESKBOX_NATIVE_STRUCT_VERSION'
Select-String -Path src\DeskBox\Helpers\ShortcutNativeBackend.cs -Pattern 'StructVersion|sizeof\('
```

---

## 7 自评

**做得扎实的部分**

- ABI 是本专项的核心交付，我按"类型 / 顺序 / 偏移 / 总大小 / 对齐 / 版本 / 能力位 / 相位掩码 / 空串约定 / 导出签名"十个维度逐项核对，并做了三方（Rust 常量、头文件宏、C# `sizeof`）交叉验证，16/16 全部通过。这部分结论可以直接进台账，不会因后续轮次重复劳动。
- `panic="abort"` 这条我没有停在"grep 到 profile 就下结论"，而是顺着 `scripts/build-rust-native.ps1` 确认了 `CARGO_ENCODED_RUSTFLAGS` 只注入 `crt-static`、不覆盖 `-C panic`，并确认全仓 `catch_unwind` 为 0。这决定了报告里"契约成立但机制是进程 abort"的措辞——如果只写"panic 不会跨 ABI"而不写机制，后人会去找不存在的兜底代码。
- 反向求证执行到位：12 条候选被排除（§4.2），其中 E1/E3/E5/E11 是很容易被误立案的。特别是 E11（"Rust 无法清空图标"）——若不追到 C# oracle 从不调用 `SetIconLocation`，就会写出一条假缺陷。
- 模式扫描的数字全部由 §6 的命令可复现，不依赖我的记忆。

**局限与风险**

1. **`Win32Helper.cs`（3,627 行）只做了模式扫描与 26 条 `extern` 声明核对，未逐行深读。** 这是本报告最大的空白。该文件承载窗口子类化、显示器枚举、`SetWindowSubclass` 链路，是本层剩余风险最集中的地方。若本轮台账需要"原生层已 100% 覆盖"的结论，这一块必须补读。
2. 若干小文件（`Win32Helper.DisplayTiming`、`Win32Helper.ScreenCapture`、`StorageMigrationNativeMethods`、`StorageBusTypeHelper`、`EverythingNativeMethods`、`ProcessDiagnosticsNativeMethods`、`DragDropPermissionNativeMethods`、`ShellIconNativeMethods`）只做了签名级核对，未审逻辑。我把它们列进 §1.4 的空白而不是含糊地说"已覆盖"。
3. `deskbox-audio-session-fixture`（235 行）完全未读。它是测试夹具，不进产品二进制，但严格说属于我声明的范围。
4. **级别判定上我刻意保守。** R19-S9-02 我给了 P2/中而非 P1，因为 `CMIC_MASK_UNICODE` 让规范处理器不受影响；R19-S9-08 我给了 P3 而非 P2，因为没有生产调用方。如果复核者认为"非 ASCII 路径下的右键菜单"属于必然场景，R19-S9-02 应升为 P1；如果认为会话音量路径即将接线，R19-S9-08 应升为 P2。这两条的升降级判据我都写在了条目里，便于复核者直接改判而不必重新推导。
5. **没有 P0/P1 这个结论本身需要被质疑。** 我的信心来源是"ABI 全对 + panic 策略成立 + 缓冲区写入有前置容量校验 + COM 释放靠 RAII"，但这四条都建立在"我读到的就是全部"之上；`Win32Helper.cs` 的空白意味着我不能排除那里藏着 P1。因此本报告的正确用法是：**原生 Rust 层与 ABI 一致性可以按"已收敛"记账，Platform 层应按"高覆盖但非全覆盖"记账。**
