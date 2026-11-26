# Round 21 · S9 专项：原生层与 Platform 互操作审查报告

- 审查范围：`src/DeskBox/Platform/**`、`native/deskbox-native/src/**` 与 `native/deskbox-native/Cargo.toml`、`native/deskbox-thumbnail-proxy/src/main.rs`、`src/DeskBox/Helpers/{ShellContextMenuProxy,ShellThumbnailProxy,NativeDropTarget,IconHelper,ElevatedFileLauncher,ExplorerQuickAccessHelper}.cs`、`docs/architecture/*-native-abi-*.md`、`native/README.md`
- 审查方式：**纯静态**（`read` / `Select-String` / `Get-Content` / `Get-ChildItem`）；未构建、未运行、未执行任何 Rust/PowerShell 状态变更脚本，未修改任何源码/配置/脚本/测试
- 审查日期：2026-10-27
- 历史基线：R17–R20 的 S9 结论与台账只作线索，**每一条都回到代码重新验证**；被推翻或确认的结果见 §4、§7

---

## §0 摘要

**一句话结论：Rust 原生层（ABI 2 / 能力 511 / 十个导出）本轮未发现可触发的内存安全或 ABI 错位缺陷；5 条立案全部落在"托管侧 ↔ 原生壳"的边界上——拖放数据对象与 HGLOBAL 解析、explorer 命令行引号、进程创建属性探测、契约文档漂移。**

立案 **5 条**：P2 × 1、P3 × 2、P4 × 2，无 P0/P1。

最值得关注的一条是 **R21-S9-01**：拖放源可控的 `FileGroupDescriptorW` 声明计数在 `GlobalSize` 返回 0 时**完全绕过**容量夹紧（`NativeDropTarget.cs:2213`），可造成最多约 2.42 MB 的越界读。置信度只给"中"，因为静态无法证明 `GlobalLock` 对 0 字节 GMEM_MOVEABLE 块返回非空——但同文件的 Shell IDList 读取路径（`:1696`）恰恰用的是"无条件拒绝过小缓冲区"的写法，两条路径的不一致本身就说明这里的守卫写漏了。

其余四条：拖放延迟分支的 `AddRef` 与 `Release` 被放进一个**有四条丢弃路径**的 `PostAfterCallback`（S9-02，COM 引用泄漏 + 异步操作无回执）；`explorer.exe /select,"…"` 对尾反斜杠路径的引号转义（S9-03，静默打开错位置）；`InitializeProcThreadAttributeList` 探测返回值被丢弃后仍 `AllocHGlobal(0)`（S9-04）；`shortcut-native-abi-v2.md` 仍把"当前能力掩码"写成 63（S9-05，实际 511）。

覆盖声明：Platform/ 38 文件 8 144 行、native/deskbox-native 7 文件 5 884 行、缩略图代理 2 916 行、指定 Helpers 6 文件 8 697 行、五个 NativeBackend + `NativeDropComDataReader` 6 文件 2 697 行，逐字段核对 18 项互操作结构声明（16 个结构，其中 2 个各有一份重复声明），模式扫描 328 处 `DllImport`/`LibraryImport`。未深读清单与原因见 §1.3。

---

## §1 覆盖率

### 1.1 计数

| 范围 | 文件数 | 行数 |
| --- | --- | --- |
| `src/DeskBox/Platform/` | 38 | 8 144 |
| `native/deskbox-native/src/` | 7 | 5 884 |
| `native/deskbox-thumbnail-proxy/src/main.rs` | 1 | 2 916 |
| 指定 `Helpers/` 六文件 | 6 | 8 697 |
| `Helpers/*NativeBackend.cs` + `NativeDropComDataReader.cs` | 6 | 2 697 |
| 契约文档（8 个 `*-native-abi-*.md` + `native/README.md` + `rust-native-aot-roadmap.md`） | 10 | — |

### 1.2 深读清单（逐行）

**原生（Rust）**

- `native/deskbox-native/src/lib.rs`：`1-180`（常量/状态码/结构）、`180-519`（`repr(C)` 结构全量）、`590-929`（校验器）、`926-1085`（校验器尾 + 导出表头）、`1085-1464`（十个导出体）、`1920-2106`（编译期尺寸/偏移断言）
- `native/deskbox-native/src/shortcut.rs`：`1-901`（全文）
- `native/deskbox-native/src/quick_access.rs`：`1-452`（生产段；`#[cfg(test)]` 起于 452）
- `native/deskbox-native/src/recycle_bin.rs`：`1-265`（全文）
- `native/deskbox-native/src/explorer_shell_launch.rs`：`1-276`（全文）
- `native/deskbox-native/src/music_volume.rs`：`1-546`（生产段）
- `native/deskbox-native/src/com_scaffold.rs`：`1-170`（全文）
- `native/deskbox-native/Cargo.toml`、`native/Cargo.toml`（profile 段）
- `native/deskbox-thumbnail-proxy/src/main.rs`：菜单服务器 `1912-2047`、命令解析 `2111-2168`、ANSI/宽字符编码 `2170-2205`、`InvokeCommand` 组装与调用 `1560-1695`、帧协议常量段

**托管（C#）**

- `Platform/ShellUnelevatedLaunch.cs`（455 行，全文关键段 `90-460`）、`Platform/UiDispatch.cs`（570 行，`1-570` 全覆盖）
- `Platform/Win32Helper.cs`：`2632-2696`（DEVMODE/DISPLAY_DEVICEW）、`2619-2630`（MONITORINFOEXW）、`3445-3520`（ShowInExplorer + DispatcherQueue 引导）、`640-680`（AllowWindowMessage）
- `Platform/ElevatedLaunchNativeMethods.cs`、`JumpListNativeMethods.cs`、`ShellIconNativeMethods.cs`、`OleDropTargetNativeMethods.cs`、`DragDropPermissionNativeMethods.cs`、`ProcessDiagnosticsNativeMethods.cs`、`FileTransferNativeMethods.cs`、`StorageMigrationNativeMethods.cs`（结构 + 导入全量）
- `Helpers/NativeDropTarget.cs`：`30-149`（结构/常量）、`340-500`（DragEnter/DragLeave/Drop 入口）、`700-1000`（Drop 主体与延迟分支）、`1300-1420`（数据对象保留/释放）、`1692-1840`（Shell IDList 读取）、`2191-2300`（虚拟文件描述符/内容）
- `Helpers/IconHelper.cs`：图标句柄所有权与 8 处 `DestroyIcon`
- `Helpers/ShellContextMenuProxy.cs`（982 行，协议与进程生命周期全覆盖）
- `Helpers/ShortcutNativeBackend.cs`：`160-250`（导出解析与 `delegate* unmanaged[Cdecl]` 声明）
- `Helpers/ShortcutHelper.cs`：`818-841`（`WIN32_FIND_DATAW`，按清单核对）
- `Platform/NativeDropComDataReader.cs`（`FORMATETC`/`STGMEDIUM` 与 vtable 槽位）

### 1.3 未覆盖与原因

| 未覆盖项 | 原因 |
| --- | --- |
| `Platform/Win32Helper.cs` 的 `700-2600`（窗口/DPI/托盘/截图辅助） | 3 639 行文件，本轮按"互操作边界"选题只深读结构声明与 P/Invoke 密集段；窗口行为归 S3/S5 |
| `Win32Helper.ScreenCapture.cs`、`Win32Helper.DisplayTiming.cs`、`Win32Helper.SessionDisplayFont.cs`（475 行） | 仅模式扫描（`DllImport` 宽度/`SetLastError`/`StructLayout`），未逐行深读 |
| `Helpers/ShortcutHelper.cs` 其余 800 行 | 不在本次指定的 Helpers 清单内，仅为核对清单项 `WIN32_FIND_DATAW` 而读 |
| `Helpers/ShellThumbnailProxy.cs` 缩略图帧协议端到端字节对齐 | 只核对了 `523-544` 写帧与 `560-650` 读帧的边界/`finally`/失败载荷 drain，未做字节级对拍（需运行证据） |
| 缩略图代理的菜单宿主 UI（owner-draw、DPI、低层鼠标钩子，`main.rs:1300-1600`） | 属 UI 渲染维度；本轮只审协议与 `InvokeCommand` ABI |
| `UiDispatch.MarkReady` 的调用线程 | `App.xaml.cs:1201` 是唯一调用点，静态无法证明它总在 UI 线程；`MarkReady` 在非 UI 线程会就地重放（`UiDispatch.cs:140-163`） |
| Rust COM vtable 手写槽位全量核对 | 只抽查 `IDataObject` 的 `GetData=3`/`QueryGetData=5`/`SetData=7` 与 `IImageList::GetIcon=10`，20+ 槽位未逐个对 SDK 头 |
| `StorageMigrationNativeMethods.OnProgress` 的托管侧状态机 | 只核对 `[UnmanagedCallersOnly]` 声明与 `PROGRESS_STOP` 语义，未追调用方 |

### 1.4 模式扫描统计

| 模式 | 命中 | 说明 |
| --- | --- | --- |
| `DllImport` / `LibraryImport`（Platform + Helpers） | 328 | 全部逐个看宽度/符号/`SetLastError` |
| `CharSet = CharSet.Unicode` | 50 | 其余 278 处无 `CharSet`，其中带字符串参数的 11 处全部是 `LibraryImport(Utf16)` |
| `StringMarshalling = Utf16` | 14 | 覆盖上述 11 处 + 3 处无字符串参数者 |
| `SetLastError = true` | 143 | 与 185 处未设置者对照：未设置者均不读错误码 |
| `ExactSpelling = true` | 38 | 无 `EntryPoint` 冲突 |
| `[StructLayout]` | 67 | 仅 4 处带 `Pack`（`NativeDropTarget.cs` 的 `POINT`/`SIZEL`/`POINTL`/`FILEDESCRIPTORW`，`Pack=4`） |
| `PtrToStringAnsi` / `Encoding.Default` / `CP_ACP`（C# 侧） | 0 | 唯一的 ACP 转换在 Rust 代理 `main.rs:2181-2205` |
| `PtrToStringUni` | 3 | `NativeFileOpenDialog.cs:133`、`ShellLinkVtableInterop.cs:191`、`NativeDropTarget.cs:1905` |
| `catch_unwind`（native 全树） | 0 | 见 §3-2 |
| `unwrap/expect/panic!/unreachable!/todo!`（生产段） | 0 | 全部命中都在 `#[cfg(test)]` 之后 |
| `Marshal.AddRef` / `Marshal.Release`（Helpers） | 2 / 8 | 配对情况见 §2 R21-S9-02 |

---

## §2 缺陷清单

### R21-S9-01 · P2 · 置信度：中

**位点**：`src/DeskBox/Helpers/NativeDropTarget.cs:2213-2225`（`ReadVirtualFileDescriptors` 的容量夹紧）；越界读发生在 `:2234-2238`。

**触发**：拖放源提供 `FileGroupDescriptorW`（`CFSTR_FILEDESCRIPTORW`）时用 **0 字节 HGLOBAL**：`GlobalSize`（`OleDropTargetNativeMethods.cs` 的 `GlobalSize`）返回 0，而 `GlobalLock` 对 0 字节 GMEM_MOVEABLE 块仍可能返回非空指针。此时：

```csharp
int descriptorSize = Marshal.SizeOf<FILEDESCRIPTORW>();   // 592
if (bufferSize > 0)                                        // ← bufferSize == 0，整段被跳过
{
    int capacity = (int)Math.Max(0, (bufferSize - sizeof(uint)) / descriptorSize);
    if (capacity < count) { count = capacity; }
}
```

`count` 保持拖放源声明的值（上限 4096，`:2204` 附近），随后循环以 592 字节步长 `Marshal.PtrToStructure<FILEDESCRIPTORW>`，最多读 `4096 × 592 ≈ 2.42 MB`。

**影响**：越界读。跨越未提交页时是进程内 AV（`DeskBox.exe` 直接终止，`App.xaml.cs` 的 `OnUnhandledException` 接不住 AV）；不跨越时会把相邻堆内存当成文件描述符解析，得到伪造的文件名/大小，进而影响后续"虚拟文件落盘"路径。攻击面是"用户从恶意或异常应用拖入文件"。

**为何置信度只是"中"**：`GlobalLock` 对 0 字节可移动块返回非空**未被 MSDN 明确规定**，静态无法证明。若它返回 NULL，`:2200` 附近的 `pointer == 0` 分支已兜住。但同文件 Shell IDList 读取路径（`:1696`）用 `bufferSize < 12` 无条件拒绝，说明作者本意就是"过小缓冲区直接判废"，此处是漏写而非有意放宽。

**修法**：改为无条件判定，并把"容不下一个描述符"直接判废：

```csharp
if (bufferSize < (long)sizeof(uint) + descriptorSize) { return []; }
int capacity = (int)((bufferSize - sizeof(uint)) / descriptorSize);
if (capacity < count) { count = capacity; }
```

顺带让 `:2208-2211` 注释里"exactly like the Shell IDList reader above"这句话变成事实。

### R21-S9-02 · P3 · 置信度：高

**位点**：`src/DeskBox/Helpers/NativeDropTarget.cs:856`（`Marshal.AddRef`）↔ `:894`（`finally` 中的 `Marshal.Release`）；丢弃点在 `src/DeskBox/Platform/UiDispatch.cs:342-346`、`:355-360`、`:374-376`、`:378-381`。

**触发**：shell 命名空间 / AppsFolder 拖放（`shellApplicationDrop || shellNamespaceDrop`）走 `:844-912` 的延迟分支。`:856` 先 `AddRef`，然后把"提取 → `WritePerformedDropEffect` → `EndAsyncOperationIfStarted` → `Release`"整体交给 `UiDispatch.PostAfterCallback`。而该 API 有**四条不执行动作**的路径：

| 路径 | 位点 | 行为 |
| --- | --- | --- |
| `Decision.Skip`（headless 且非 origin 线程） | `UiDispatch.cs:374-376` | 只 `_headlessSkipCount++`，**无日志** |
| `Decision.Shutdown` | `UiDispatch.cs:378-381` | `_postAfterCallbackDroppedCount++` |
| `TryEnqueue` 被拒 | `UiDispatch.cs:342-346`、`:355-360` | 计数 + 日志 |
| `Decision.Defer` 的 `DeferCore` 队列溢出 | `UiDispatch.cs:364-372` → `DeferCore` | 任务置异常 + 日志 |

**影响**：①`IDataObject` 引用计数永久 +1，拖放源进程持有的对象无法释放；②`EndAsyncOperationIfStarted` 不执行，源方 `IDataObject::EndOperation` 收不到回执——按 OLE 拖放异步协议，源在收到 `EndOperation` 前会认为操作未完成，可能挂住自己的进度 UI 直到超时。无崩溃。`:844-855` 的注释明确把"AddRef 保住对象、receipt/EndOperation 在同一次投递里跑完"写成不变量，丢弃路径直接破坏该不变量。

**修法**：给 `UiDispatch` 增加 `bool TryPostAfterCallback(Action)`（或让现有方法返回 `bool`），在返回 `false` 时同步补偿：`Release` + `EndAsyncOperationIfStarted(dataObject, asyncStarted)` + 至少一条 `App.Log`。`Skip` 分支也应记日志（当前静默）。

### R21-S9-03 · P3 · 置信度：中

**位点**：`src/DeskBox/Platform/Win32Helper.cs:3445-3455`，拼串在 `:3447`：`"/select,\"{path}\""`。

**触发**：`path` 以目录分隔符结尾。可达路径之一：用户把备份目录配成 `D:\DeskBoxBackup\`，`src/DeskBox/Views/SettingsWindow.Maintenance.cs:424-426` 把它原样交给 `ShowInExplorer`。生成 `/select,"D:\DeskBoxBackup\"`；`CommandLineToArgvW` 把 `\"` 当作转义引号，explorer 实际收到 `/select,D:\DeskBoxBackup"`，选择参数失效。

**影响**：静默打开错误位置（通常回落到默认文件夹）。`ShellExecute` 仍返回 > 32，`:3451` 的失败日志不触发，用户侧没有任何错误提示。

**修法**：先规范化再拼串——`TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)`（根路径 `D:\` 除外），或把尾部单个 `\` 写成 `\\`。

### R21-S9-04 · P4 · 置信度：高

**位点**：`src/DeskBox/Platform/ShellUnelevatedLaunch.cs:325-333`。

**触发**：第一次探测调用的返回值被丢弃：

```csharp
IntPtr attributeListSize = IntPtr.Zero;
_ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeListSize);  // :325 返回值被丢
IntPtr attributeList = Marshal.AllocHGlobal(attributeListSize);                    // :326 可能为 0
```

若探测失败，`attributeListSize` 保持 0，`AllocHGlobal(0)` 仍返回非空指针，`:329` 的第二次调用必然失败 → `return false`，只留一行 `InitializeProcThreadAttributeList failed`。

**影响**：功能降级（"以 explorer 权限重启"路径返回 false）但**可诊断性差**：无法区分"探测失败"与"属性列表初始化失败"；同时依赖 `AllocHGlobal(0)` 的未定义行为。`FreeHGlobal` 在 finally（`:446-447`）配对，无泄漏。

**修法**：校验探测结果并区分错误码——只有 `ERROR_INSUFFICIENT_BUFFER (122)` 才继续，否则记录 `Marshal.GetLastWin32Error()` 并返回；`attributeListSize <= 0` 直接返回 false。

### R21-S9-05 · P4 · 置信度：高（契约文档漂移；与 S8 报告重叠，独立复核后成立）

**位点**：`docs/architecture/shortcut-native-abi-v2.md:11-13`。

**触发**：文档写"当前完整模块能力掩码为 63"，而实际模块是**能力 511、十个导出**：`native/README.md:7-8`、`:21-22`；`native/deskbox-native/src/lib.rs:1092-1416` 的十个导出；`docs/architecture/recycle-bin-native-abi-v1.md:48-51` 已同步到 511/10。该文档 `:14` 把表格里的 31 标为"阶段 3C-3 的历史值"，却漏掉了自己 `:12` 的"当前"值。

**影响**：按该文档做后端选择或审计断言的人会以 63（缺 quick-access `1<<7`、recycle-bin `1<<8`）为基线，得出"模块能力不足"的错误结论；也会让 AOT 审计脚本的期望值与其文档依据互相矛盾。

**修法**：把 63 改为 511 并把导出数写全，或直接指向 `native/README.md` 的单一事实源。

---

## §3 观察项

1. **`RetainActiveDataObject` 不检查既有值**（`NativeDropTarget.cs:1313-1332`）：`DragEnter`（`:413-417`）在有文件数据时无条件调用它，函数内 `AddRef` 后直接覆盖 `_activeDataObject`，不释放旧值。当前**不可达**（OLE 保证 `DragEnter`/`DragLeave` 成对，且 `EndNativeDragVisual` 在 `:342`/`:394`/`:475` 释放），故不立案；但该不变量完全依赖外部协议，建议加 `if (_activeDataObject != 0) return;` 或先释放。

2. **原生层零 `catch_unwind` + `panic = "abort"`**（`native/Cargo.toml:10`、`:15`）：在 abort 策略下 `catch_unwind` 本身是死代码，因此 `native/README.md:35` 的"panic must never cross the C ABI"只能靠"代码里不 panic"实现。本轮扫描确认生产段 0 处 `unwrap/expect/panic!/unreachable!/todo!`，两处看似可 panic 的点都由 API 契约保证有界（`music_volume.rs:487` 的 `buffer[..length]`——`QueryFullProcessImageNameW` 保证 `length ≤ buffer.len()`；`com_scaffold.rs:122` 的 `vec![0; required]`——`required` 来自 `GetFullPathNameW` 且受 32 767 输入上限约束）。结论：当前无触发点，但这是"以编码纪律代替边界守卫"，任何后续新增的 `unwrap` 都会直接 abort 整个 `DeskBox.exe`。

3. **死声明 + 潜在错编码**：`DragDropPermissionNativeMethods.cs:74-84` 的 `CreateProcess` 全仓零调用（该类的成员引用只有 `CloseHandle`/`GetCurrentProcess`/`GetSid*`/`GetTokenInformation`/`OpenProcess`/`OpenProcessToken`/`TokenElevation`/`TokenInformationClass`/`TokenMandatoryLabel`）；其 `StartupInfo`（`:111-133`）的 `lpReserved/lpDesktop/lpTitle` 用 `string?`，而 `[StructLayout(LayoutKind.Sequential)]` 未带 `CharSet = CharSet.Unicode`，默认按 **ANSI** 封送，与 `CreateProcessW` 的 LPWSTR 不符。当前因无调用方而无害，建议删除该声明，或改 `IntPtr`（`ShellUnelevatedLaunch.cs:138-160` 就是正确写法）。

4. **`ChangeWindowMessageFilterEx` 失败仅记 Verbose**（`Win32Helper.cs:656-662`）：跨完整性拖放会静默失效，用户侧表现为"拖不进去"，日志里只有 Verbose 级痕迹。

5. **`CreateDispatcherQueueController` 的 HRESULT 被丢弃**（`Win32Helper.cs:3505`），但 `:3497-3510` 用 `controller == IntPtr.Zero` 判失败并回滚 CAS 声明，覆盖完整——不立案。

6. **缩略图代理的 ANSI 兜底不构成缺陷**：`encode_ansi_path`（`main.rs:2181-2205`）用 `CP_ACP`，不可表示字符会被替换为 `?`；但 `invoke_mask` 恒含 `CMIC_MASK_UNICODE`（`:1643`）且 `lpDirectoryW` 同时给出（`:1667-1671`），Shell 走宽字符字段，ANSI 字段只作兼容。`cbSize` 用 `size_of::<CMINVOKECOMMANDINFOEX>()`（`:1651`）而非硬编码，避免了 ANISIZE 前缀长度坑。

7. **菜单服务器对 TAB 的假设成立**：Windows 文件名不允许 `0x00-0x1F` 控制字符，故路径不可能含 TAB；`parse_menu_command`（`main.rs:2141-2168`）用 `splitn(5, '\t')` 正好覆盖 `x/y/dark/path/rename` 五段，`path` 只做空值过滤、保留尾部空格。`\r\n` 由 `normalize_command_line`（`:2111-2114`）裁掉，C# 侧用 `UTF8Encoding(false)` 写（`ShellContextMenuProxy.cs:81-82`、`:577-579`），两端一致。

8. **同一结构两套声明**：`FileTransferNativeMethods.cs:29-45` 与 `Kernel32NativeMethods.cs:54-67` 各有一份 `ByHandleFileInformation`，前者用 6 个 `uint Low/High`，后者用 3 个 `FILETIME`；尺寸都是 52、语义等价，但未来改一处易漂移。

9. **`UiDispatch.MarkReady` 的就地重放**（`UiDispatch.cs:140-163`）：若在非 UI 线程调用会同步执行已排队动作。本轮只能确认 `App.xaml.cs:1201` 是唯一调用点，未静态证明其线程归属（见 §1.3）。

---

## §4 契约与架构隐患（含"已排除候选"及推翻依据）

| 编号 | 候选假设 | 结论 | 推翻/确认依据 |
| --- | --- | --- | --- |
| E1 | 仍有 `HRESULT` 被声明成 `bool`（R19-S9-01 类问题残留） | **排除** | 全 Platform/ 扫描：所有 `bool` 返回型导入都是 BOOL API；所有 `SH*`/`Co*`/`Ole*`/`PropVariant*`/`IImageList` 的 HRESULT 导入都声明为 `int`（`JumpListNativeMethods.cs:19-21`、`ShellOpenWithInterop.cs:90`/`:190`、`ComVtable.cs:71`、`NativeFileOpenDialog.cs:71`/`:116`/`:126`） |
| E2 | 编码边界仍有 ANSI/UTF-16 混用 | **排除** | 11 处带字符串参数却无 `CharSet` 的导入全部是 `[LibraryImport(StringMarshalling = StringMarshalling.Utf16)]`（`ChineseTextConverter.cs:57`、`FileOperationNativeMethods.cs:21`、`Kernel32NativeMethods.cs:31`/`:41`、`NativeDropDescriptionWriter.cs:40`、`ShellItemDragNativeMethods.cs:12`、`Win32Helper.cs:501`/`:510`/`:801`/`:1337`/`:1430`）；C# 侧 0 处 `PtrToStringAnsi`/`Encoding.Default`/`CP_ACP` |
| E3 | `DEVMODEW` 尺寸不是 220 | **排除** | 逐字段核对 `Win32Helper.cs:2632-2670`（含 `dmSize = 220` 与 R19-S7-10 注释）；同类核对 `MONITORINFOEXW` 104（`:2620-2630`）、`DISPLAY_DEVICEW` 840（`:2683-2696`） |
| E4 | `SHELLEXECUTEINFOW`/`STARTUPINFOEXW` 宽度错位 | **排除** | `ElevatedLaunchNativeMethods.cs:57-75`（`Size = uint`、6 个显式 `LPWStr`）合计 112；`ShellUnelevatedLaunch.cs:138-160` 合计 112；`PROCESS_INFORMATION` 24（`:162-169`） |
| E5 | `PSIZE_T` 仍用 `ref int`/`ref uint`（R20 回归） | **排除** | `ShellUnelevatedLaunch.cs:95` 为 `ref IntPtr lpSize`、`:324` 为 `IntPtr attributeListSize`；R20-S9-01 注释在位 |
| E6 | `WIN32_FIND_DATAW` 不是 592 | **排除** | `ShortcutHelper.cs:823-840`：`CharSet=Unicode`、`ByValTStr` 260/14，合计 592；该结构位于 `#if` JIT-only 块内（`:841` 的 `#endif`），AOT 不参与 |
| E7 | `MENUITEMINFOW`（80 字节）布局错误 | **不适用** | `src/` 与 `native/` 当前树中 0 处出现该结构/该 API，清单断言无对应代码 |
| E8 | `CompareStringOrdinal` 收到非 NUL 终止切片会越界 | **排除** | windows-rs 0.62.2 生成的包装显式传 `cchCount`：`windows-0.62.2/src/Windows/Win32/Globalization/mod.rs:20-23` 把 `lpstring.len()` 传给 `cchcount1/2`，不依赖 NUL 终止，故 `quick_access.rs` 的 `paths_equal` 对 `input_slice` 切片安全 |
| E9 | `GetLastError` 读取时机错（先读后调） | **排除** | 所有 `Marshal.GetLastWin32Error()` 调用点的前一个导入均带 `SetLastError = true`；不带 SLE 的导入（`GetWindowRect`、`DwmSetWindowAttribute`、`GlobalLock`/`GlobalSize`、部分 `CloseHandle`）均不读错误码 |
| E10 | `AllocHGlobal`/`FreeHGlobal`/`CoTaskMemFree`/`DestroyIcon`/`CloseHandle` 未配对 | **排除**（除已立案的 S9-02） | `AllocHGlobal`↔`FreeHGlobal` 全在 `finally`（`ShellUnelevatedLaunch.cs:326`/`:446-447`、`ElevatedFileLauncher.cs:550`/`:569`）；`DestroyIcon` 8 处全在 `finally`（`IconHelper.cs:1619`/`:1654`/`:1690`/`:1749`/`:1754`/`:1790`/`:1795`/`:1883`）；`CloseHandle` 3 处全在 `finally`（`ElevatedFileLauncher.cs:201`/`:506`/`:574`）；`DestroyMenu` 由 `ActiveMenuReset`（`main.rs:1570-1578`）与代理退出保证 |
| E11 | JumpList 的 `SetCurrentProcessExplicitAppUserModelID` 仍按 `bool` 声明 | **排除** | `JumpListNativeMethods.cs:19-21` 返回 `int`，R19-S9-01 修复到位；R20-S9-10 去掉多余 `SetLastError` 亦正确（该 API 不设 last error） |
| E12 | 菜单服务器 `\t`/`\n` 协议两端不一致 | **排除** | 见 §3-7：C# 用 `UTF8Encoding(false)` 且无 BOM，Rust `splitn(5,'\t')` + `normalize_command_line` 裁 `\r\n`；路径不可能含 TAB |
| E13 | 回调委托被 GC 回收导致回调悬空 | **排除** | `SetWindowSubclass`/`SetWindowsHookEx` 的委托都保存在调用方实例字段；`EnumWindows` 用局部 lambda 且调用期间同步执行；Platform/ 无 `Marshal.GetFunctionPointerForDelegate` |
| E14 | `RetainActiveDataObject` 存在可达 COM 泄漏 | **降级为观察**（§3-1） | 反向求证：`EndNativeDragVisual` 在 `DragEnter` 之外的每条出口（`:342`/`:394`/`:475`）都会释放，OLE 保证 `DragEnter`/`DragLeave` 成对，找不到"两次 `DragEnter` 之间无释放"的可达序列 |

---

## §5 统计

**结构逐字段核对（16 项）**

| 结构 | 声明位点 | 计算尺寸 | 期望 | 结论 |
| --- | --- | --- | --- | --- |
| `DEVMODEW` | `Win32Helper.cs:2632` | 220 | 220 | ✔ |
| `MONITORINFOEXW` | `Win32Helper.cs:2620` | 104 | 104 | ✔ |
| `DISPLAY_DEVICEW` | `Win32Helper.cs:2683` | 840 | 840 | ✔ |
| `DISPLAY_DEVICE`（SessionDisplayFont） | `Win32Helper.SessionDisplayFont.cs:34` | 840 | 840 | ✔ |
| `SHELLEXECUTEINFOW` | `ElevatedLaunchNativeMethods.cs:58` | 112 | 112 | ✔ |
| `STARTUPINFOEXW` | `ShellUnelevatedLaunch.cs:139` | 112 | 112 | ✔ |
| `STARTUPINFOEXW`（另一份） | `DragDropPermissionNativeMethods.cs:112` | 112 | 112 | ✔（但字符串字段缺 `CharSet`，见 §3-3） |
| `PROCESS_INFORMATION` | `ShellUnelevatedLaunch.cs:163` | 24 | 24 | ✔ |
| `PROCESS_INFORMATION`（另一份） | `DragDropPermissionNativeMethods.cs:136` | 24 | 24 | ✔ |
| `WIN32_FIND_DATAW` | `ShortcutHelper.cs:824` | 592 | 592 | ✔ |
| `SHFILEINFO` | `ShellIconNativeMethods.cs:14` | 696 | 696 | ✔ |
| `PROCESSENTRY32W` | `ProcessDiagnosticsNativeMethods.cs:78` | 568 | 568 | ✔ |
| `FILEDESCRIPTORW`（`Pack=4`） | `NativeDropTarget.cs:69` | 592 | 592 | ✔ |
| `FORMATETC` | `NativeDropComDataReader.cs:6` | 32 | 32 | ✔ |
| `STGMEDIUM` | `NativeDropComDataReader.cs:16` | 24 | 24 | ✔ |
| `STREAMDATA`（存储迁移） | `StorageMigrationNativeMethods.cs:24` | 600 | 600 | ✔ |
| `BY_HANDLE_FILE_INFORMATION` | `FileTransferNativeMethods.cs:30` | 52 | 52 | ✔ |
| `DISPATCHERQUEUEOPTIONS` | `Win32Helper.cs:3458` | 12 | 12 | ✔ |

（表格 18 行，含两份重复声明；Rust 侧 `lib.rs:180-519` 的 15 个 `repr(C)` 结构另由编译期断言 `lib.rs:1920-2106` 覆盖，与本表逐一对照后尺寸/偏移一致。）

| 指标 | 数值 |
| --- | --- |
| 立案 | 5（P2 × 1、P3 × 2、P4 × 2） |
| 已排除候选 | 14（E1–E14，其中 E14 降级为观察） |
| 观察项 | 9 |
| 逐字段核对结构 | 18（含 2 份重复声明） |
| 审计 P/Invoke 导入 | 328 |
| 审计 Rust 导出 | 10（`lib.rs:1092`/`:1098`/`:1111`/`:1148`/`:1218`/`:1257`/`:1293`/`:1332`/`:1374`/`:1416`） |

---

## §6 复核命令（只读）

```powershell
Set-Location 'E:\DeskBox'

# S9-01 容量夹紧被 bufferSize>0 绕过
rg -n -A 14 "int descriptorSize = Marshal.SizeOf<FILEDESCRIPTORW>" src/DeskBox/Helpers/NativeDropTarget.cs
rg -n "if \(bufferSize < 12\)" src/DeskBox/Helpers/NativeDropTarget.cs      # 对照：Cida 路径的无条件拒绝

# S9-02 AddRef 与有四条丢弃路径的 PostAfterCallback
rg -n "Marshal.AddRef|Marshal.Release" src/DeskBox/Helpers/NativeDropTarget.cs
rg -n "PostAfterCallback" src/DeskBox
rg -n -A 60 "public static void PostAfterCallback" src/DeskBox/Platform/UiDispatch.cs

# S9-03 explorer 命令行引号
rg -n -A 10 "public static void ShowInExplorer" src/DeskBox/Platform/Win32Helper.cs
rg -n "ShowInExplorer\(" src/DeskBox

# S9-04 探测返回值被丢弃
rg -n -B 2 -A 6 "InitializeProcThreadAttributeList" src/DeskBox/Platform/ShellUnelevatedLaunch.cs

# S9-05 能力掩码漂移
rg -n "能力掩码|能力 511|能力 63|capability mask" docs/architecture native/README.md
rg -n "DESKBOX_NATIVE_CAPABILITY_" native/deskbox-native/src/lib.rs

# §3 观察项
rg -n "string\?" src/DeskBox/Platform/DragDropPermissionNativeMethods.cs
rg -n "CreateProcess" src/DeskBox
rg -n "catch_unwind|panic" native/deskbox-native/src
rg -n "\.unwrap\(\)|\.expect\(" native/deskbox-native/src
rg -n "ChangeWindowMessageFilterEx" src/DeskBox/Platform/Win32Helper.cs
rg -n "splitn\(5" native/deskbox-thumbnail-proxy/src/main.rs
rg -n "UTF8Encoding\(false\)|StandardInputEncoding" src/DeskBox/Helpers/ShellContextMenuProxy.cs

# §4 已排除候选的复核锚点
rg -n "SetLastError = true" src/DeskBox/Platform | Measure-Object -Line
rg -n "StringMarshalling = StringMarshalling.Utf16" src/DeskBox/Platform
rg -n "PtrToStringAnsi|Encoding\.Default" src/DeskBox
rg -n "psize_t|PSIZE_T|lpSize" src/DeskBox/Platform/ShellUnelevatedLaunch.cs
rg -n -A 3 "pub unsafe fn CompareStringOrdinal" "C:\Users\scrip\.cargo\registry\src\index.crates.io-1949cf8c6b5b557f\windows-0.62.2\src\Windows\Win32\Globalization\mod.rs"
```

---

## §7 自评

**可信度**

- 高：§5 的 18 项结构尺寸、§4 的 E1–E13 排除结论、S9-02/S9-04/S9-05 三条立案——全部有"声明位点 + 字段清单 + 尺寸推导"或"调用点 + 分支枚举"的直接证据。
- 中：S9-01 依赖 `GlobalLock(0 字节块)` 的未文档化行为；S9-03 依赖"用户配置的目录可能带尾分隔符"这一可达性假设（`SettingsWindow.Maintenance.cs:424-426` 未做 `TrimEnd`，但上游 `LocalOpenDirectory` 是否规范化未追到写入点）。
- 低：无。本轮没有"靠印象立案"的条目。

**方法说明**

先做模式扫描（328 处导入、67 处结构、143 处 `SetLastError`）建立可疑点清单，再对每个可疑点做**反向求证**：优先找守卫、兜底、既有断言或协议保证。E8（`CompareStringOrdinal`）与 E14（`RetainActiveDataObject`）就是被这一步推翻的两个初始假设——前者被 windows-rs 的生成代码推翻，后者被 OLE 的 `DragEnter`/`DragLeave` 成对性与 `EndNativeDragVisual` 的三处出口推翻。S9-01 之所以保留，恰恰因为反向求证**只找到一条不一致的兄弟路径**（Cida 读取的 `bufferSize < 12` 无条件拒绝），没有找到能兜住 0 字节 HGLOBAL 的守卫。

**对历史结论的处理**

- **确认**（独立复核后成立）：R20 的 `PSIZE_T` 修复（E5）、R20 的 `DEVMODE` 220 修复（E3）、R20 的缩略图代理 `lpDirectory` ANSI 修复（§3-6）、R20 的 JumpList `int` HRESULT（E11）、R20 的菜单服务器 `\t`/`\n` 协议（E12）。五项全部在位，无回归。
- **推翻**：①"R19-S9-01 类 `HRESULT`/`bool` 问题可能仍有残留"——本轮全量扫描为零，该问题族已系统性清除；②"非 NUL 终止切片传给 `CompareStringOrdinal` 会越界"——不成立（E8）；③"拖放数据对象保留存在可达泄漏"——不可达（E14，降级为观察）。
- **独立确认他人结论**：S8 报告提到的 `shortcut-native-abi-v2.md` 能力掩码漂移，本轮从 `lib.rs`/`native/README.md`/`recycle-bin` 文档三处交叉验证后确认成立，按 P4 立案（S9-05）并标注重叠。

**盲区与建议**

1. 本轮所有"线程归属"结论都停在静态可证范围；`UiDispatch.MarkReady` 的实际调用线程需要运行时证据（一条 `Environment.CurrentManagedThreadId` 断言即可闭合）。
2. Rust COM vtable 手写槽位只抽查了 4 个；建议下一轮用一份"槽位→SDK 头行号"的对照表一次性结清。
3. 缩略图代理的二进制帧协议建议补一个端到端对拍（C# 写帧 ↔ Rust 读帧的字节级断言），当前只审了边界与 `finally`。
4. S9-01 若修，建议同时把 `ReadVirtualFileDescriptors` 与 Shell IDList 读取的两套边界策略合并成一个 helper——两条路径各自演化正是这次漏写的成因。
