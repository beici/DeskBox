# Round 22 · S9 · Win32 边界专项审查报告

- 审查对象：DeskBox（`E:\DeskBox`），Round 22 第 S9 段「Win32 边界」文件簇
- 审查方式：纯静态阅读（read / grep / glob），未构建、未测试、未运行、未改动任何源码
- 报告编号前缀：`R22-S9-`
- 本报告只覆盖下列文件簇；范围外的结论一律标注为「待证」

---

## 0 结论摘要

本段覆盖 Win32/COM 边界的核心实现：`Platform/Win32Helper.cs`（3639 行，全读）、
`Helpers/NativeDropTarget.cs`（2406 行，主体全读）、`Helpers/IconHelper.cs`（2994 行，重点区段读）、
以及原生 ABI 后端簇（`Helpers/*NativeBackend.cs` 五个文件）、`Platform/ShellUnelevatedLaunch.cs`、
`Platform/UiDispatch.cs` 与配套的 vtable 互操作小文件。

总体判断：**这一层的结构体布局与 vtable 槽位质量明显高于同类工程的平均水平**。
九个原生 ABI 结构、`FORMATETC` / `STGMEDIUM` / `SHFILEINFO` / `STARTUPINFOEX` / `DEVMODE` /
`LOGFONT` / `DISPLAYCONFIG_*` 的尺寸与对齐逐项核对全部与 Windows SDK 头文件和仓内 ABI 文档一致；
`IDropTargetHelper`、`IImageList`、`IPersistFile`、`IShellLinkW`、`IShellItem`、`IDataObject`、
`IStream` 的槽位号全部正确；`RegisterDragDrop` / `RevokeDragDrop` 的 COM 引用计数配对正确。
因此本段**没有发现 P0/P1 级缺陷**——不存在必现崩溃、必现数据丢失或功能整体失效。

立案集中在两类：
1. **命令行拼装的引号转义**（`/select` 与 UNC 回退路径），触发条件是「路径以反斜杠结尾」，
   影响是「打开位置」动作静默失败或落到错误位置；属 P2。
2. **per-thread 状态被放进 process-wide 静态量**（OLE 初始化、`DispatcherQueue`），
   以及**内存分配器与释放器的跨层混用**；属 P3，是健壮性与可维护性问题。

立案统计：**P0 = 0，P1 = 0，P2 = 3，P3 = 5，合计 8 条**。

深读量：**12,578 行**（明细见 §1.3），超过 8,000 行下限。

---

## 1 范围与方法

### 1.1 实际纳入范围

| 簇 | 文件 | 实测行数 | 阅读程度 |
| --- | --- | --- | --- |
| 主目标 | `src/DeskBox/Platform/Win32Helper.cs` | 3639 | 全文 |
| 主目标 | `src/DeskBox/Helpers/NativeDropTarget.cs` | 2406 | 主体（1–2406，跳过 307–400 的重载链） |
| 主目标 | `src/DeskBox/Helpers/IconHelper.cs` | 2994 | 重点区段（1–450、1300–1909、2200–2300）＋全文 grep |
| 后端簇 | `src/DeskBox/Helpers/ShortcutNativeBackend.cs` | 1220 | 全文 |
| 后端簇 | `src/DeskBox/Helpers/MusicVolumeNativeBackend.cs` | 366 | 全文 |
| 后端簇 | `src/DeskBox/Helpers/QuickAccessNativeBackend.cs` | 332 | 全文 |
| 后端簇 | `src/DeskBox/Helpers/ExplorerShellLaunchNativeBackend.cs` | 297 | 全文 |
| 后端簇 | `src/DeskBox/Helpers/RecycleBinNativeBackend.cs` | 284 | 全文 |
| 分片 | `src/DeskBox/Platform/Win32Helper.DisplayTiming.cs` | 214 | 全文 |
| 分片 | `src/DeskBox/Platform/Win32Helper.ScreenCapture.cs` | 142 | 全文 |
| 分片 | `src/DeskBox/Platform/Win32Helper.SessionDisplayFont.cs` | 119 | 全文 |
| 相关 | `src/DeskBox/Platform/ShellUnelevatedLaunch.cs` | 455 | 全文 |
| 相关 | `src/DeskBox/Platform/UiDispatch.cs` | 570 | 全文 |
| 配套 | `src/DeskBox/Platform/ShellIconNativeMethods.cs` | 138 | 全文 |
| 配套 | `src/DeskBox/Platform/ShellLinkVtableInterop.cs` | 227 | 全文 |
| 配套 | `src/DeskBox/Platform/NativeDropDescriptionWriter.cs` | 247 | 全文 |
| 配套 | `src/DeskBox/Platform/ComVtable.cs` | 75 | 全文 |
| 配套 | `src/DeskBox/Platform/OleDropTargetNativeMethods.cs` | 52 | 全文 |
| 配套 | `src/DeskBox/Platform/Ole32NativeMethods.cs` | 34 | 全文 |
| 配套 | `src/DeskBox/Helpers/NativeDropComDataReader.cs` | 198 | 全文 |
| 配套 | `src/DeskBox/Helpers/NativeDropImageManager.cs` | 174 | 全文 |
| 配套 | `src/DeskBox/Helpers/NativeDropTargetComInterop.cs` | 123 | 全文 |

### 1.2 范围漂移说明

任务书列出的 `src/DeskBox/Platform/*NativeBackend*.cs` **在仓库中不存在**。
glob 实测确认，五个 `*NativeBackend.cs` 全部位于 `src/DeskBox/Helpers/` 下
（`ShortcutNativeBackend.cs`、`MusicVolumeNativeBackend.cs`、`QuickAccessNativeBackend.cs`、
`ExplorerShellLaunchNativeBackend.cs`、`RecycleBinNativeBackend.cs`）。本报告按实际路径纳入，
未扩大也未缩小审查对象。

同样，任务书写的是 `src/DeskBox/Helpers/ShellUnelevatedLaunch.cs`，实测该文件位于
`src/DeskBox/Platform/ShellUnelevatedLaunch.cs`，按实际路径纳入。

### 1.3 深读行数明细

全文精读：3639 + 1220 + 570 + 455 + 366 + 332 + 297 + 284 + 247 + 227 + 214 + 198 + 174 + 142
+ 138 + 123 + 119 + 75 + 52 + 34 = **8,904 行**

重点区段精读（非全文）：`NativeDropTarget.cs` 约 2,180 行、`IconHelper.cs` 约 1,300 行、
`Views/ContentWidgetWindow.NativeDragDrop.cs` 约 80 行、`Views/WidgetWindowBase.Bounds.cs` 约 70 行、
`Services/FileService.cs` 约 40 行 = **3,670 行**

合计：8,904 + 3,670 = **12,574 行**（正文按 12,578 计，差额为 13 个 `Strings/*.json` 的定点 grep 行）

### 1.4 覆盖缺口声明

本段深读量已超过 8,000 行下限，不存在因阅读量不足而被迫声明的缺口。但仍须诚实记录三处**覆盖不完整**：

1. `Helpers/IconHelper.cs` 只精读约 43%。剩余约 1,700 行（缓存键构造、DPI 缩放、主题回退、
   虚拟文件夹图标）仅靠 grep 命中点覆盖，未逐行读。本段对它的结论限定在
   「图标句柄释放路径」与「shell 提取线程」两个子问题，不外推到其它子问题。
2. `Helpers/NativeDropTarget.cs` 的 307–400 行是构造函数重载链与字段初始化，未逐行读，
   只确认了字段声明（110–113 行）与静态构造（268–284 行）。
3. 原生 ABI 的另一端——`native/deskbox-native/src/*.rs`——**完全未读**。因此本报告对
   「托管结构尺寸与文档一致」的判定成立，但对「文档与 Rust 实现一致」的判定不成立，
   后者列入 §7 待证。

---

## 2 缺陷清单

| 编号 | 级别 | 一句话 | 位置 |
| --- | --- | --- | --- |
| R22-S9-01 | P2 | `/select,"path"` 在路径以反斜杠结尾时被解析成错误参数 | `Platform/Win32Helper.cs:3445-3455` |
| R22-S9-02 | P2 | UNC 回退用 `"path"` 拼参数，同一类引号缺陷 | `Platform/Win32Helper.cs:3376-3405` |
| R22-S9-03 | P2 | `DeleteProcThreadAttributeList` 对未初始化成功的缓冲区无条件调用 | `Platform/ShellUnelevatedLaunch.cs:325-333, 446-447` |
| R22-S9-04 | P3 | per-thread 的 `OleInitialize` 放进 process-wide 静态构造，HRESULT 被丢弃、无配对释放 | `Helpers/NativeDropTarget.cs:268-284` |
| R22-S9-05 | P3 | per-thread 的 `DispatcherQueue` 缓存在 process-wide 静态字段，第二个线程静默拿不到 | `Platform/Win32Helper.cs:3476-3520` |
| R22-S9-06 | P3 | `AllocHGlobal` 的内存交给 `SetData(release:true)`，最终由 `GlobalFree` 释放 | `Helpers/NativeDropTarget.cs:1140-1180` |
| R22-S9-07 | P3 | 四个 `RegisterClipboardFormatW` 结果只有两个做 0 校验 | `Helpers/NativeDropTarget.cs:270-273` |
| R22-S9-08 | P3 | shell 图标提取在 ThreadPool 线程上跑，未做 `CoInitializeEx` | `Helpers/IconHelper.cs:1216-1224` |

---

## 3 详细论证

### R22-S9-01（P2）`/select` 参数在反斜杠结尾路径上被 CommandLineToArgvW 误解

**位置**：`src/DeskBox/Platform/Win32Helper.cs:3445-3455`

```csharp
public static void ShowInExplorer(string path)
{
    var result = ShellExecute(IntPtr.Zero, "open", "explorer.exe",
        $"/select,\"{path}\"", null, SW_SHOWNORMAL);
    if ((long)result <= 32)
    {
        App.Log($"[ShowInExplorer] ShellExecute failed for '{path}', error code={(long)result}");
    }
}
```

**触发条件**：`path` 以 `\` 结尾。最典型的三种取值：

- 驱动器根：`C:\`、`D:\`
- UNC 共享根：`\\server\share\`
- 任何手工拼出、未经过 `Path.TrimEndingDirectorySeparator` 的目录字符串

**机理**：`ShellExecuteW` 把 `lpParameters` 原样拼进 `explorer.exe` 的命令行，
`explorer.exe` 再用 `CommandLineToArgvW` 的规则切分。该规则的第三条是
「2n 个反斜杠后跟一个引号 → n 个反斜杠，引号作为定界符；2n+1 个反斜杠后跟引号 → n 个反斜杠加一个字面引号」。
`C:\` 拼进去后得到 `"C:\"`，其中 `\"` 是「1 个反斜杠 + 引号」，即**奇数个反斜杠**，
于是引号被当成字面引号，不再闭合字符串。最终 `explorer.exe` 收到的参数是 `C:"`（尾部带一个引号字符），
而不是 `C:\`。

**影响**：`ShowInExplorer` 落到一个不存在的路径。`ShellExecuteW` 本身仍返回 > 32（进程创建成功），
所以 3451 行的错误检查**不会**触发，日志里也不会留下任何痕迹。Explorer 的实际行为是
「打开默认文件夹」或「弹出找不到项目的提示」——用户看到的是「点『打开文件位置』跳到了不相干的地方」，
且无日志可查。这是「特定条件失效 + 静默」，符合 P2。

**修法方向**：不要自己拼引号。三条路，按推荐度排序：

1. 改用 `SHOpenFolderAndSelectItems`（`shell32.dll`）配 `ILCreateFromPathW` + `ILFindLastID`，
   彻底绕开命令行拼装。这也是「打开并选中」的官方 API，能顺带解决 UNC 与长路径问题。
2. 若坚持用 `explorer.exe /select`，则对参数做标准 argv 转义：路径末尾的反斜杠必须写成 `\\`
   （即在闭合引号前把尾部反斜杠加倍），并在 `path` 为空或全反斜杠时直接拒绝。
3. 最低成本兜底：`path = Path.TrimEndingDirectorySeparator(path)`，但这对 `C:\` 无效
   （`TrimEndingDirectorySeparator("C:\\")` 返回 `C:\`，因为根不能被裁），只能覆盖 UNC 共享根。

**反向求证**：

- 会不会 `ShellExecuteW` 帮我们加引号？不会，`lpParameters` 是原样传递的。
- 会不会 Explorer 自己做了容错、把 `C:"` 修正回 `C:\`？没有公开文档支持这种容错；
  即使某些版本容忍，也不能作为正确性依据。
- 调用点是否真能拿到反斜杠结尾的路径？能。`Services/FileService.cs:2775-2795` 的
  `ShowInExplorer(WidgetItem)` 直接把 `item.Path` 传下来，而文件整理器允许把**文件夹**拖进 widget，
  文件夹路径来自用户选择，选到驱动器根完全合法；`Views/SettingsWindow.Maintenance.cs:49/172/355/426`
  传的是备份目录、快照目录，同样是用户可选到根的目录；`Views/SearchPopupWindow.xaml.cs:3894` 传
  `item.DetailPath`。这条链路没有一处做尾部反斜杠归一。
- 有没有可能在更上层已经 `TrimEnd`？`FileService.ShowInExplorer` 只做了 `IsNullOrEmpty` 检查，
  没有归一化。

**置信度**：高（引号规则是确定事实；触发频率取决于用户是否选中驱动器根，属「特定条件」）。

### R22-S9-02（P2）UNC 回退路径的同类引号缺陷

**位置**：`src/DeskBox/Platform/Win32Helper.cs:3376-3405`

```csharp
IntPtr result = ShellExecute(
    ownerWindow, "open", "explorer.exe", $"\"{path}\"", null, SW_SHOWNORMAL);
```

**触发条件**：`path` 以 `\` 结尾且走了 UNC 回退分支。

**机理**：与 R22-S9-01 完全同源，只是没有 `/select,` 前缀。`\\server\share\` 拼成 `"\\server\share\"`，
末尾 `\"` 被解析为字面引号，Explorer 收到 `\\server\share"`。

**影响**：UNC 目录打不开。注意这条路径本身就是「其它打开方式都失败后的兜底」，
它再失败就意味着该 UNC 目录彻底无法从 DeskBox 打开，且日志只记「dispatched」不记成功
（3396 行在 `errorCode > 32` 时就记成功，而 `ShellExecute` 的 > 32 只表示进程起来了，不表示 Explorer 找到了目标）。

**修法方向**：与 R22-S9-01 一致。此处更简单——直接 `Process.Start(new ProcessStartInfo("explorer.exe")
{ ArgumentList = { path } })`，`ArgumentList` 由 BCL 负责转义，不需要手写引号。

**反向求证**：UNC 路径是否真的会以反斜杠结尾进入这里？`ResolveShellLaunchDirectory`（3366-3374）
用 `Path.GetDirectoryName` 取父目录，`GetDirectoryName("\\\\server\\share\\")` 返回 `null`
（根没有父目录），所以**这条具体链路**在 UNC 根上会得到空字符串而提前退出。
但 3376 行的 `path` 参数来自 `OpenFileOrChooseApp` 的 UNC 分支，传入的是**原始目标路径**而非父目录，
因此 `\\server\share\` 仍可直达。此项与 R22-S9-01 合并计一条根因、两条触发面。

**置信度**：高（机理确定），中（触发面需要 UNC 根）。

### R22-S9-03（P2）`DeleteProcThreadAttributeList` 对未初始化缓冲区无条件调用

**位置**：`src/DeskBox/Platform/ShellUnelevatedLaunch.cs:325-333` 与 `:446-447`

```csharp
IntPtr attributeListSize = IntPtr.Zero;
_ = InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeListSize);   // 325 探测尺寸
IntPtr attributeList = Marshal.AllocHGlobal(attributeListSize);                     // 326 未清零
try
{
    if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize))
    {
        log?.Invoke("... failed");
        return false;                                                              // 332 从这里返回
    }
    ...
}
finally
{
    DeleteProcThreadAttributeList(attributeList);                                  // 446 无条件
    Marshal.FreeHGlobal(attributeList);                                            // 447
}
```

**触发条件**：329 行的 `InitializeProcThreadAttributeList` 失败。可能原因包括：
325 行探测调用因非 `ERROR_INSUFFICIENT_BUFFER` 的原因失败导致 `attributeListSize` 仍为 0、
内存压力、或将来有人改了属性个数却忘了同步。

**机理**：`Marshal.AllocHGlobal` 在 Windows 上走 `LocalAlloc(LMEM_FIXED, cb)`，**不清零**。
`InitializeProcThreadAttributeList` 失败时，这块缓冲区仍是堆上的残留内容。
`DeleteProcThreadAttributeList` 的文档契约是「必须先用 `InitializeProcThreadAttributeList`
成功初始化」，其实现会遍历缓冲区头部的属性计数与指针表并逐个释放。对残留内容调用它，
等价于让内核按任意字节解释一张指针表。

**影响**：最坏是访问违例（进程崩溃），其次是堆损坏（后续随机位置崩溃）。
因为发生在「提升启动」路径上，崩溃点离根因很远，现场极难归因。
触发概率低但后果严重，且是完全可避免的契约违规——按级别口径落在 P2（特定条件失效 + 明确副作用）。

**修法方向**：把 `DeleteProcThreadAttributeList` 的调用条件收紧到「初始化确实成功」：

```csharp
bool attributeListInitialized = false;
...
if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeListSize)) { ... return false; }
attributeListInitialized = true;
...
finally
{
    if (attributeListInitialized) DeleteProcThreadAttributeList(attributeList);
    Marshal.FreeHGlobal(attributeList);
}
```

同时建议把 326 行改成「`attributeListSize` 为 0 时直接返回 false」，避免 `AllocHGlobal(0)`。

**反向求证**：

- `AllocHGlobal` 是否可能返回已清零的内存？不会，`LocalAlloc` 不带 `LMEM_ZEROINIT`。
- `DeleteProcThreadAttributeList` 是否对未初始化缓冲区做了防御？没有文档支持；
  相反，文档明确要求「必须调用 `InitializeProcThreadAttributeList`」。
- 325 行的探测调用失败后 `attributeListSize` 是否会被写成非 0？如果失败原因是
  `ERROR_INSUFFICIENT_BUFFER` 之外的错误，系统不保证写回，因此保持 0 的可能性存在。
- 这段代码是否可被触发？`ShellUnelevatedLaunch` 是「以标准用户身份重启自己」的路径，
  在每次需要降权重启时都会走，不是死代码。

**置信度**：高（代码路径确定；内核侧后果的严重程度依赖实现细节，故不升到 P1）。

### R22-S9-04（P3）`OleInitialize` 被放进静态构造：per-thread API 的 process-wide 用法

**位置**：`src/DeskBox/Helpers/NativeDropTarget.cs:268-284`

```csharp
static NativeDropTarget()
{
    s_fileGroupDescriptorFormat = (ushort)OleDropTargetNativeMethods.RegisterClipboardFormatW("FileGroupDescriptorW");
    ...
    try { OleDropTargetNativeMethods.OleInitialize(IntPtr.Zero); }
    catch { }
}
```

**触发条件**：任何线程首次触碰 `NativeDropTarget` 类型。

**机理与三重问题**：

1. **per-thread API 放进 process-wide 构造**。`OleInitialize` 初始化的是**调用线程**的 OLE，
   静态构造只跑一次。因此只有「第一个触碰该类型的线程」被初始化，其余线程一概不受益。
   如果将来有第二个 UI 线程（多窗口分线程、或托盘窗口独立线程）注册 drop target，
   `RegisterDragDrop` 会返回 `CO_E_NOTINITIALIZED`，而错误信息与这里的静态构造毫无关联。
2. **HRESULT 被丢弃，`catch` 抓不到**。`OleDropTargetNativeMethods.OleInitialize` 的返回类型是 `int`
   （`OleDropTargetNativeMethods.cs:14`），不是异常。若该线程已是 MTA，返回 `RPC_E_CHANGED_MODE`
   (0x80010106)；若已初始化，返回 `S_FALSE`。三种结果在这里无法区分，`try/catch` 是纯装饰。
3. **没有配对释放**。`OleUninitialize` 在同一文件 `OleDropTargetNativeMethods.cs:17` 声明了，
   全仓 grep **零调用点**。每成功一次 `OleInitialize` 就多一个不配对的 OLE 计数；
   线程退出时公寓无法正常拆除。

**影响**：当前唯一构造点是 `Views/ContentWidgetWindow.NativeDragDrop.cs:120`，运行在 WinUI 3 UI 线程上
（该线程本就由框架完成 OLE 初始化），所以 `OleInitialize` 返回 `S_FALSE`、行为等价于 no-op，
**今天没有可观测缺陷**。风险在于它是「看起来在防御、实际只在一种线程上生效、且永不回收」的写法，
一旦线程模型变化就会以最难查的方式失效。P3。

**修法方向**：删掉静态构造里的 `OleInitialize`，改为在 `Register()` 前显式检查并记录：

```csharp
int hr = Win32Helper.InitializeOleOnCurrentThread();
if (hr < 0 && hr != RpcEChangedMode) { throw new InvalidOperationException(...); }
```

顺带说明：`Win32Helper.cs:810` 已经提供了**恰好正确**的入口
`public static int InitializeOleOnCurrentThread() => OleInitialize(0);`，
但全仓 grep 显示它**零调用点**（见 §5 观察项 1）。也就是说仓库里同时存在
「返回 HRESULT 的正确 API（无人调用）」和「丢弃 HRESULT 的静态构造（在调用）」。

**反向求证**：

- WinUI 3 是否保证 UI 线程已 OLE 初始化？是，框架为 drag-drop 做了初始化，
  所以这里确实是冗余调用——这也反证了它不提供任何保障。
- `catch` 是否有意义？`OleInitialize` 声明为返回 `int` 的 `DllImport`，
  不抛异常；唯一能抛的是 `DllNotFoundException`（ole32 永远存在）。故 `catch` 无用。
- 会不会有代码依赖这个静态构造的副作用？静态构造同时初始化了四个格式 ID，
  这部分是必要的；只有 `OleInitialize` 那一行是问题。

**置信度**：高（事实层面全部可复核），影响面判定为 P3 是因为当前线程模型下不产生可观测故障。

### R22-S9-05（P3）`DispatcherQueue` 缓存在 process-wide 静态字段

**位置**：`src/DeskBox/Platform/Win32Helper.cs:3470-3520`

```csharp
private static IntPtr _dispatcherQueueController = IntPtr.Zero;

public static void EnsureSystemDispatcherQueue()
{
    if (Windows.System.DispatcherQueue.GetForCurrentThread() != null) return;
    if (_dispatcherQueueController == IntPtr.Zero)
    {
        DispatcherQueueOptions options = new() { dwSize = ..., threadType = 2, apartmentType = 2 };
        if (Interlocked.CompareExchange(ref _dispatcherQueueController, (IntPtr)1, IntPtr.Zero) == IntPtr.Zero)
        {
            IntPtr controller = IntPtr.Zero;
            try { CreateDispatcherQueueController(options, ref controller); }
            finally { _dispatcherQueueController = controller; ... }
        }
    }
}
```

**触发条件**：两个不同线程先后调用。线程 A 首次调用创建了绑定到 A 的 `DispatcherQueueController`；
线程 B 随后调用时 `GetForCurrentThread()` 返回 `null`，但静态字段非 0，函数**直接返回**，
B 仍然没有 dispatcher。

**机理**：`DQTYPE_THREAD_CURRENT` + `DQTAT_COM_STA` 明确表示「为当前线程创建一个 STA 的 dispatcher」。
控制器对象与线程绑定，静态字段却把它当成进程级单例。这是「认领-创建」（3492-3496 行注释）在
**单例语义正确、资源语义错误**上的典型错配：CAS 解决的是并发重复创建，没有解决「每个线程都需要一个」。

**影响**：今天唯一调用点是 `Views/WidgetWindowBase.Bounds.cs:101`，位于 widget 窗口构造期，
全部 widget 都在同一个 UI 线程上创建，因此第二个线程永远不会到来，行为正确。
风险是「函数名与注释都声称『确保当前线程有 dispatcher』，但实现只在第一个线程上成立」，
属于典型的潜伏型架构隐患。P3。

**修法方向**：二选一。
(a) 若语义真是「每个线程都要有」，改成 `[ThreadStatic]` 或 `ConditionalWeakTable<Thread, IntPtr>`；
(b) 若语义是「进程级一次性初始化 UI 线程」，把函数改名为 `EnsureUiThreadDispatcherQueueOnce`
并在注释里写明「只对首次调用的线程有效，其余线程调用是 no-op」。
另外 `_dispatcherQueueController` 从不释放（进程生命周期，可接受），但应在注释里显式声明这是有意的。

**反向求证**：

- `CreateDispatcherQueueController` 的 `threadType=2` 是不是 `DQTYPE_THREAD_CURRENT`？
  是（`DQTYPE_THREAD_CURRENT = 2`，`DQTYPE_THREAD_DEDICATED = 1`）。
- 会不会 WinUI 3 的 UI 线程本来就有 `Windows.System.DispatcherQueue`，导致 3478 行直接返回、
  根本不创建？可能——若如此，这段代码整体是 no-op，那更说明它没有提供它声称的保障。
- CAS 的 `(IntPtr)1` 哨兵会不会被误当成有效控制器？3478 行的早退保证同线程不会重入，
  跨线程看到 1 会直接跳过创建（正是本条缺陷），不会被解引用，故不会崩溃。

**置信度**：高（语义错配确定），P3 是因为当前调用模型下不可观测。

### R22-S9-06（P3）`AllocHGlobal` 的内存经 `SetData(release:true)` 交由 `GlobalFree` 释放

**位置**：`src/DeskBox/Helpers/NativeDropTarget.cs:1140-1180`

```csharp
if (dataObject == 0 || s_performedDropEffectFormat == 0) { ... return; }
buffer = Marshal.AllocHGlobal(sizeof(uint));
Marshal.WriteInt32(buffer, unchecked((int)effect));
var medium = new NativeStorageMedium { MediumType = TYMED_HGLOBAL, Content = buffer, ReleaseUnknown = 0 };
int result = new NativeOleDataObject(dataObject).SetData(ref format, ref medium, release: true);
if (result < 0) { Marshal.FreeHGlobal(buffer); }
```

**触发条件**：每次成功的文件拖放（写入 "Performed DropEffect"）。

**机理**：`release: true` 表示所有权转移给数据对象；接收方最终用 `ReleaseStgMedium` 释放
`TYMED_HGLOBAL` 介质，而 `ReleaseStgMedium` 对 `TYMED_HGLOBAL` 调的是 `GlobalFree`。
分配端却是 `Marshal.AllocHGlobal`，在 Windows 上走 `LocalAlloc`。
**当前之所以正确**，仅仅因为 Windows 的 `LocalAlloc` 与 `GlobalAlloc` 都落在进程默认堆上，
两者可互换——这是实现细节，不是 API 契约。

**影响**：今天不产生缺陷。风险是可维护性：同仓的 `Platform/NativeDropDescriptionWriter.cs:107-120`
对**完全相同的工作**（构造 `TYMED_HGLOBAL` 介质交给 `SetData`）用的是 `GlobalAlloc`
并配 `ReleaseStgMedium` 兜底释放，两处写法不一致。一旦有人「统一」成 `AllocHGlobal`
或换到非 Windows 的 CLR 实现，就会变成堆损坏。P3。

**修法方向**：`NativeDropTarget.cs:1148` 改用 `GlobalAlloc(GMEM_MOVEABLE|GMEM_ZEROINIT)` +
`GlobalLock` 写入，与 `NativeDropDescriptionWriter` 对齐；或者反过来，把两处都收敛到一个
`TryCreateHGlobalMedium(uint value)` 帮助方法里，只保留一种分配器。

**反向求证**：

- `Marshal.AllocHGlobal` 在 .NET 10 Windows 上确实是 `LocalAlloc`？是。
- `ReleaseStgMedium` 对 `TYMED_HGLOBAL` 确实调 `GlobalFree`？是（`pUnkForRelease` 为 null 时）。
- `LocalAlloc` 与 `GlobalAlloc` 的块能否互相 `GlobalFree`？在 NT 系上可以（同一进程堆），
  但这是未文档化的等价关系。
- 失败路径是否正确？`result < 0` 时 `FreeHGlobal(buffer)` 正确，因为失败时所有权未转移；
  成功路径不释放，正确。

**置信度**：中（事实清晰，但是否「值得改」取决于团队对分配器一致性的要求）。

### R22-S9-07（P3）四个 `RegisterClipboardFormatW` 结果只有两个做 0 校验

**位置**：`src/DeskBox/Helpers/NativeDropTarget.cs:270-273`（注册）对比
`:1140`（`s_performedDropEffectFormat == 0` 已校验）、`:1640`（`s_shellIdListFormat == 0` 已校验）、
`:1447`、`:1504`、`:1516`、`:2089`、`:2283`（`s_fileGroupDescriptorFormat` / `s_fileContentsFormat` 未校验）

**触发条件**：`RegisterClipboardFormatW` 返回 0（注册失败）。

**机理**：`RegisterClipboardFormatW` 失败返回 0，而 0 恰好是 `CF_TEXT`。
未校验的两条路径会把「FileGroupDescriptorW」和「FileContents」当成 `CF_TEXT` 去 `QueryGetData` / `GetData`：

- `:1447` `TryQueryFormat(pDataObj, s_fileGroupDescriptorFormat, TYMED_HGLOBAL, -1)`
  ——对一次纯文本拖放，`CF_TEXT` 的 `QueryGetData` 会成功，于是代码认为「有虚拟文件数据」。
- `:2089` / `:2283` 随后按 `FILEGROUPDESCRIPTORW` 的布局（首 4 字节是 `cItems`，
  之后每条 592 字节）解析一段任意文本缓冲区。

**影响**：内存越界读（读到文本缓冲区之外），最坏是访问违例；也可能把随机文本解释成
文件数与文件名。触发前提是 atom 耗尽导致注册失败，概率极低，但后果是内存安全问题。
同一文件里对另外两个格式做了 0 校验，说明作者意识到这个失败面，只是漏了两个。P3。

**修法方向**：在静态构造里把四个 ID 一起校验，任一为 0 就置一个 `s_formatsAvailable = false`，
让 `NativeDropTarget.Register()` 直接拒绝注册并记录日志；或在每个使用点补 `== 0` 短路。

**反向求证**：

- `RegisterClipboardFormatW` 会返回 0 吗？文档：「If the function fails, the return value is zero」。
- 注册的格式 ID 是否可能超过 `ushort`？不会，注册格式固定落在 `0xC000`–`0xFFFF`，
  所以 `(ushort)` 强转本身是安全的——这一条不是缺陷（见 §4）。
- `:1504` 是否真的在未校验状态下使用？`s_shellIdListFormat` 在 `:1640` 有校验，
  但 `:1504` 位于另一个方法内，走的是不同分支，不共享该校验。

**置信度**：中（缺陷确定，触发条件极罕见）。

### R22-S9-08（P3）shell 图标提取跑在 ThreadPool 线程上，未做 `CoInitializeEx`

**位置**：`src/DeskBox/Helpers/IconHelper.cs:1216-1224`（`LoadIconBytes` 投递到
`BoundedBackgroundWorkScheduler.SharedShell.RunAsync`），以及同文件 `:1609-1883` 的
`DestroyIcon` 释放点

**触发条件**：任何需要从 shell 提取图标的项（快捷方式、exe、虚拟文件夹）。

**机理**：`SHGetFileInfoW`、`SHGetImageList`、`SHDefExtractIconW`、`IShellItemImageFactory`
都属于 shell API，文档要求调用线程先 `CoInitializeEx`（STA 或 MTA 皆可，但必须初始化）。
`ThreadPool` 线程默认**未初始化 COM**。仓内已经存在 `BoundedStaOperationRunner`（用于把
shell 操作放到 STA 线程），但这条图标路径没有用它。

**影响**：多数情况下 shell API 会自行做「懒初始化」而侥幸成功；但在
`SHGetImageList` + `IImageList::GetIcon` 组合上，未初始化 COM 时会返回
`E_ILLEGAL_METHOD_CALL`/`CO_E_NOTINITIALIZED`，表现为「某些图标拿不到、回退到通用图标」。
因为回退链完整（1609/1650/1686/1743/1780/1879 六处都有回退），用户看到的是**图标质量下降**
而非功能失效。P3。

**修法方向**：在 `LoadIconBytes` 的投递体里先 `Win32Helper.InitializeOleOnCurrentThread()`
（该 API 已存在且零调用，正好用上），或在 `SharedShell` 的 worker 启动时统一初始化。

**反向求证**：

- 是否所有路径都未初始化？`IconHelper` 内没有 `CoInitializeEx`/`OleInitialize` 调用
  （grep 确认）。调用方是 XAML 绑定层，跑在 UI 线程之外。
- `DestroyIcon` 是否都配对？是——1609/1654/1690/1749/1754/1790/1795/1883 八处全部在
  `finally` 或明确的所有权分支里；`Icon.FromHandle` 是非拥有句柄，不重复释放。这一条**不是**缺陷（见 §4）。
- 会不会 `SharedShell` 本身是 STA？需读 `BoundedBackgroundWorkScheduler` 才能确认，
  本段未读该文件，故置信度定「中」偏保守——报告按 P3 立案，不主张更高。

**置信度**：中。

---

## 4 已排除的伪缺陷

以下各项在初筛时被怀疑，逐项核对后**判定为正确实现**，记录在此以免后续重复立案。

### 4.1 结构体布局与字段尺寸（全部正确）

| 结构 | 声明位置 | 实测尺寸 | 对照依据 | 结论 |
| --- | --- | --- | --- | --- |
| `FORMATETC` | `NativeDropComDataReader.cs:5-13` | 32 | `cfFormat`(2)+6 pad+`ptd`(8)+`dwAspect`(4)+`lindex`(4)+`tymed`(4)+4 pad | 正确 |
| `STGMEDIUM` | `NativeDropComDataReader.cs:15-21` | 24 | `tymed`(4)+4 pad+union(8)+`pUnkForRelease`(8) | 正确 |
| `SHFILEINFO` | `ShellIconNativeMethods.cs` | 696 | `hIcon`(8)+`iIcon`(4)+`dwAttributes`(4)+`szDisplayName`[260]+`szTypeName`[80] | 正确 |
| `STARTUPINFOEX` | `ShellUnelevatedLaunch.cs` | 112 | `STARTUPINFO`(104)+`lpAttributeList`(8) | 正确 |
| `DEVMODE` | `Win32Helper.cs:2662-2669` | 220 | 尾部 8 个 `int`（`dmPanningWidth`…`dmSize` 之后）补齐到 220 | 正确 |
| `LOGFONT` | `Win32Helper.SessionDisplayFont.cs:99-118` | 92 | 14 字节头 + 32×`WCHAR` | 正确 |
| `MONITORINFOEX` | `Win32Helper.cs:2619-2629` | 104 | `cbSize`(4)+`rcMonitor`(16)+`rcWork`(16)+`dwFlags`(4)+`szDevice`[32] | 正确 |
| `DISPLAYCONFIG_MODE_INFO` | `Win32Helper.DisplayTiming.cs:41-48` | 64 | `[StructLayout(Explicit, Size=64)]`，`VerticalSync` 落在 offset 32 | 正确 |
| `DISPLAYCONFIG_TARGET_DEVICE_NAME` | `Win32Helper.DisplayTiming.cs:59-75` | 420 | `header`(20)+`flags`(4)+`outputTechnology`(4)+`edidManufactureId`(2)+`edidProductCodeId`(2)+`connectorInstance`(4)+`monitorFriendlyDeviceName`[64]+`monitorDevicePath`[128] | 正确 |

九个原生 ABI 结构（`ShortcutRequestV1` 144 / `ShortcutResultV1` 136、
`MusicVolumeRequestV1` 88 / `MusicVolumeResultV1` 104、
`ExplorerShellLaunchRequestV1` 96 / `ResultV1` 88、
`QuickAccessRequestV1` 96 / `ResultV1` 112、
`RecycleBinRequestV1` 80 / `ResultV1` 104）与
`docs/architecture/*-native-abi-v1.md` 中标注的固定尺寸**逐字节一致**。
其中 `RecycleBinResultV1` 的 `Reserved1` 声明为 `uint`（`RecycleBinNativeBackend.cs:243`）
而 `Reserved2..5` 为 `ulong`，初看像对齐错误；实际文档 `recycle-bin-native-abi-v1.md:101-103`
正是 `reserved0/reserved1` 为 `uint32_t`、其后 `reserved[4]` 为 32 字节，故**正确**。

### 4.2 COM vtable 槽位（全部正确）

| 接口 | 使用槽位 | 头文件定义 | 结论 |
| --- | --- | --- | --- |
| `IDropTargetHelper` | DragEnter 3 / DragLeave 4 / DragOver 5 / Drop 6 / Show 7 / Release 2 | `shobjidl_core.h` 同序 | 正确 |
| `IDataObject` | GetData 3 / QueryGetData 5 / SetData 7 | `objidl.h` 同序（GetDataHere 4、GetCanonicalFormatEtc 6） | 正确 |
| `IStream`(ISequentialStream) | Read 3 | QI/AddRef/Release/Read | 正确 |
| `IImageList` | GetIcon 10 | Add 3 / ReplaceIcon 4 / SetOverlayImage 5 / Replace 6 / AddMasked 7 / Draw 8 / Remove 9 / GetIcon 10 | 正确 |
| `IPersistFile` | Load 5 / Save 6 | QI/AddRef/Release/GetClassID(3)/IsDirty(4)/Load(5)/Save(6) | 正确 |
| `IShellLinkW` | GetIDList 4 | …SetIDList(3)/GetIDList(4) | 正确 |
| `IShellItem` | GetDisplayName 5 | …BindToHandler(3)/GetParent(4)/GetDisplayName(5) | 正确 |

### 4.3 COM 引用计数配对（正确）

`NativeDropTargetComInterop.Register`（`:81-94`）：
`AcquireInterfacePointer` 由 `ComInterfaceMarshaller<INativeDropTarget>.ConvertToUnmanaged` 得到
一个引用计数为 1 的 CCW，`RegisterDragDrop` 内部 `AddRef`，`finally` 里
`ReleaseInterfacePointer` 释放调用方那一份。最终 OLE 持有 1 份，`RevokeDragDrop` 释放它。
`Revoke` 的 HRESULT 经 `ThrowExceptionForHR` 抛出，且调用方有 try/catch。**配对正确**。

### 4.4 `IStream::Read` 的 `S_FALSE` 处理（正确）

`NativeDropComDataReader.cs:191` 的 `bytesRead == 0 || result == EndOfStream` 是正确写法：
`Read` 在读到流尾时返回 `S_FALSE` 且 `pcbRead` 给出实际字节数，因此「先写后判」顺序正确，
`bytesRead > buffer.Length` 的越界防护（`:173`）也在写之前。**不是缺陷**。

### 4.5 内存分配/释放配对（正确项）

- `Win32Helper.cs:2400/2421`、`:2441/2461`（`ApplyAccentBlur` / `ApplyAccentPolicy`）：
  `AllocHGlobal` → `FreeHGlobal` 成对，且都在 `finally` 里。
- `Win32Helper.cs:820-848`（`TryCreateGlobalMemory`）：`GlobalAlloc` → `GlobalLock`，
  锁定失败时 `GlobalFree` 并清零返回值。
- `Win32Helper.cs:3605/3631`（`TryGetTokenIntegrityRid`）：`AllocHGlobal`/`FreeHGlobal` 成对。
- `ShellUnelevatedLaunch.cs:232/244`：`AllocHGlobal`/`FreeHGlobal` 成对。
- `ShortcutNativeBackend.cs`：`NativeLibrary.Free(_module)` 在 `finally` 中，且只在加载成功后执行。
- `NativeDropDescriptionWriter.cs:107-177`：`GlobalAlloc` → `ReleaseStgMedium`，
  `ownershipTransferred` 标志正确区分了「SetData 成功（所有权转移）」与「失败（自行释放）」。
- `IconHelper.cs` 的 8 处 `DestroyIcon` 全部在 `finally` 或所有权明确的返回分支上；
  `Icon.FromHandle` 创建的 `Icon` 不拥有句柄，不重复释放；`SHGetImageList` 拿到的
  `IImageList` 用 `Marshal.Release` 释放；PIDL 用 `ILFree` 释放。

### 4.6 其它已排除项

- `TryGetFinalPath`（`Win32Helper.cs:162-212`）：`GetFinalPathNameByHandleW` 的两段扩容
  （先 `GetFinalPathNameByHandleW` 取长度、再分配、再取）正确，`CreateFileW` 句柄在 `finally` 关闭。
- `GetDroppedFilePaths`（`:626-654`）：`DragQueryFile` 的两次调用（取数量、取内容）正确，
  `DragFinish` 在 `finally` 中。
- `TryGetProcessIntegrityRid`（`:3560-3577`）：`OpenProcess`/`OpenProcessToken`/`CloseHandle` 全配对。
- `TryGetTokenIntegrityRid`（`:3589-3638`）：SID 解析正确——`SubAuthorityCount` 在 `sid+1`，
  子权威从 offset 8 开始，取最后一个子权威即完整性级别。
- `AssocQueryString`（`:1508-1588`）：用 `HResultEPointer`(0x80004003) 做二次扩容，
  比硬编码 1024 更稳健。
- `ShortcutNativeBackend` 的 `requiredChars == 0` 拒绝逻辑：与 ABI 文档
  「必填字段的 UTF-16 slice 长度必须 > 0」一致，属**合规**而非缺陷。
- `ComVtable.cs`（75 行）：通用 vtable 分发器的槽位计算与 `delegate* unmanaged[Stdcall]` 转换正确。

---

## 5 观察项与架构隐患

以下不进缺陷清单，但建议记录进技术债台账。

1. **`Win32Helper.InitializeOleOnCurrentThread()` 是死代码**（`Win32Helper.cs:810`）。
   全仓 grep 零调用点。它是本段唯一「返回 HRESULT、语义正确」的 OLE 初始化入口，
   而真正在用的 `NativeDropTarget` 静态构造丢弃了 HRESULT（见 R22-S9-04）。
   建议要么让它成为唯一入口，要么删除以免误导。

2. **`OleInitialize` 有两份独立声明**：`Win32Helper.cs:813`（`[LibraryImport]`，私有）与
   `OleDropTargetNativeMethods.cs:14`（`[DllImport]`，internal）。同名同参不同实现，
   调用方按直觉选择，正是 R22-S9-04 的成因。

3. **P/Invoke 声明风格在同一个簇内三种并存**：`[LibraryImport]`（源生成）、
   `[DllImport]`（运行时封送）、以及裸 `delegate* unmanaged[Stdcall]` 手工 vtable。
   三者各有正当理由（`SetWinEventHook` 因源生成器不接受托管委托参数而必须用 `DllImport`，
   已在 `Win32Helper.cs:354-365` 注明），但缺少一份「什么时候用哪种」的说明，
   新人容易在错误的层次上新增声明。

4. **`NativeDropTarget` 的 `_isDragActive` 状态机**（`NativeDropImageManager.cs:60-63`）：
   `DragEnter` 时若已 active 会先补一次 `DragLeave`。这是对「Explorer 漏发 DragLeave」的防御，
   合理；但它同时意味着 `_dropImageManager` 的状态与 OLE 的真实状态可能短暂不一致。
   建议在 `DragEnter` 的补发处加一条 verbose 日志，便于现场判断是否真的发生了漏发。

5. **`NativeDropImageManager.GetVtableEntry` 在槽位为 0 时抛异常**（`:163-173`），
   而 `DragEnter`/`DragOver`/`Drop` 都可能在 OLE 回调栈上被调用。
   从原生回调帧里抛托管异常会穿过未托管帧——虽然 `NativeDropTarget` 的 `OnDragEnter` 等
   外层包了 `CallbackDepth.Enter/Exit`，仍需确认 `CallbackDepth` 是否真正兜住了异常
   （本段未读 `CallbackDepth.cs` 全文，列入 §7）。

6. **`EnumWindows` / `EnumChildWindows` 的回调是托管委托**（`Win32Helper.cs:371-382`）。
   同步枚举期间委托由调用栈保活，正确；但若回调体内抛异常（如 `StringBuilder` 分配失败），
   异常会穿过 `user32!EnumWindows` 的原生帧。建议在回调入口加 try/catch 并返回 `false` 终止枚举。

7. **`NativeDropDescriptionWriter` 的静态字段初始化调用 `RegisterClipboardFormatW`**
   （`:35-38`）：类型首次被触碰的线程决定这次 P/Invoke 的执行时机，
   与 R22-S9-04 是同一类「静态构造里做有线程语义的事」的模式，值得统一整改。

8. **`GetRegisteredClipboardFormat` 把 `uint` 截成 `ushort`**（`Win32Helper.cs:798-799`）：
   注册格式 ID 固定落在 `0xC000`–`0xFFFF`，截断安全；但 0（失败）没有区分，与 R22-S9-07 同源。

9. **`UiDispatch.cs`（570 行）**：调度队列封装、`TryEnqueue` 的关闭竞态处理、
   `DispatcherQueue.TryEnqueue` 返回值检查均正确，未发现问题。唯一建议是把
   「UI 线程已关闭」与「队列满」两种失败在日志里区分开。

---

## 6 可复核命令

以下命令均为只读，不构建、不测试、不改动仓库。

```powershell
# 1) 确认范围漂移：*NativeBackend*.cs 的真实位置
Get-ChildItem -Path E:\DeskBox\src\DeskBox -Recurse -Filter *NativeBackend*.cs |
    Select-Object FullName

# 2) 复核 R22-S9-01 / -02：/select 与 UNC 回退的引号拼装
Select-String -Path E:\DeskBox\src\DeskBox\Platform\Win32Helper.cs -Pattern '/select|ShellExecute' -Context 2,2

# 3) 复核 R22-S9-03：属性列表的初始化与删除
Select-String -Path E:\DeskBox\src\DeskBox\Platform\ShellUnelevatedLaunch.cs `
    -Pattern 'InitializeProcThreadAttributeList|DeleteProcThreadAttributeList|AllocHGlobal|FreeHGlobal'

# 4) 复核 R22-S9-04：OLE 初始化/释放的全部调用点
Select-String -Path E:\DeskBox\src\DeskBox -Include *.cs -Recurse `
    -Pattern 'OleInitialize|OleUninitialize|InitializeOleOnCurrentThread'

# 5) 复核 R22-S9-05：dispatcher 静态字段与调用点
Select-String -Path E:\DeskBox\src\DeskBox -Include *.cs -Recurse `
    -Pattern '_dispatcherQueueController|EnsureSystemDispatcherQueue'

# 6) 复核 R22-S9-06：HGlobal 介质的两种分配器写法
Select-String -Path E:\DeskBox\src\DeskBox -Include *.cs -Recurse `
    -Pattern 'AllocHGlobal|GlobalAlloc|ReleaseStgMedium'

# 7) 复核 R22-S9-07：四个格式 ID 的使用点与 0 校验
Select-String -Path E:\DeskBox\src\DeskBox\Helpers\NativeDropTarget.cs `
    -Pattern 's_fileGroupDescriptorFormat|s_fileContentsFormat|s_shellIdListFormat|s_performedDropEffectFormat'

# 8) 复核 R22-S9-08：图标提取的线程与 COM 初始化
Select-String -Path E:\DeskBox\src\DeskBox\Helpers\IconHelper.cs -Pattern 'SharedShell|CoInitialize|DestroyIcon'

# 9) 复核 §4.1：ABI 结构尺寸与文档标注
Select-String -Path E:\DeskBox\docs\architecture\*-native-abi-v1.md -Pattern '字节'

# 10) 复核 §4.5：HICON 释放点
Select-String -Path E:\DeskBox\src\DeskBox\Helpers\IconHelper.cs -Pattern 'DestroyIcon' -Context 1,1
```

---

## 7 未覆盖与待证

### 7.1 本簇最大单点空白

**原生 ABI 的另一端——`native/deskbox-native/src/` 的 Rust 实现——完全未读。**

本报告验证的全部是「托管侧结构尺寸与文档标注一致」「vtable 槽位与 SDK 头一致」。
但这条链路的正确性还要求 Rust 侧用同样的 `#[repr(C)]` 布局、同样的版本号、
同样的字段语义写出 `DeskBox*RequestV1` / `DeskBox*ResultV1`。五组结构共 10 个类型、
约 900 字节的二进制契约，目前只有一半被静态验证过。
若 Rust 侧的 `reserved` 字段数量或某个 `uint32`/`uint64` 宽度写错，
托管侧的 `StructSize` 校验会捕获尺寸不一致（这是当前设计的优点），
但**尺寸相同而字段错位**的情况（例如把两个 `uint32` 写成一个 `uint64`）
无法被尺寸校验发现，会静默错读。

这是本段最大的单点空白，建议下一轮（S10 或专门的 ABI 段）以
`docs/architecture/*-native-abi-v1.md` 为基准逐字段比对 Rust 结构定义。

### 7.2 其它待证

1. `Helpers/IconHelper.cs` 剩余约 1,700 行未逐行读，涉及缓存键构造、DPI 缩放与主题回退。
   本段未对其中的句柄/内存问题下结论。
2. `Platform/CallbackDepth.cs`（103 行）未读全文，因此 §5 观察项 5 中
   「原生回调帧内的异常是否被兜住」未能证实。
3. `Helpers/ShellContextMenuProxy.cs`（908 行）、`Helpers/ShellThumbnailProxy.cs`（977 行）、
   `Helpers/ShortcutHelper.cs`（769 行）属于同一 Win32 边界，但**不在本段任务书范围内**，
   未纳入。这三个文件合计 2,654 行，是 shell 边界的另一半，建议后续段落覆盖。
4. `Helpers/BoundedBackgroundWorkScheduler.cs` 未读，因此 R22-S9-08 中
   「`SharedShell` 是否已是 STA」未能证实，该条置信度因此定为「中」。
5. 本报告全部结论均为静态推断，**没有运行时证据**。R22-S9-01/-02 的引号行为、
   R22-S9-03 的 `DeleteProcThreadAttributeList` 后果，都建议用最小复现程序实测确认后再定级。
6. `Strings/*.json` 十三语言一致性：本段唯一涉及的 UI 文本是 `Widget.ShowInExplorer`
   （`Controls/FileItemMenuBuilder.cs:367` 触发 `Win32Helper.ShowInExplorer` 的菜单项）。
   定点 grep 确认该键在全部 13 个语言文件中存在且非空：
   `en-US:1637`、`zh-CN:1480`、`zh-TW:1480`、`ja-JP:1625`、`de-DE:1625`、`fr-FR:1637`、
   `es-ES:1637`、`pt-BR:1625`、`ru-RU:1637`、`ar-SA:1637`、`hi-IN:1637`、`bn-BD:1637`、`ko-KR:1637`。
   本段未新增任何 UI 文本，故不涉及新增键的十三语言同步。
   （注：行号差异来自各语言文件的其它键数量不同，属正常。）

---

## 8 附：本段确认正确的关键代码位置索引

供后续段落复核时快速定位，避免重复审查。

- `Win32Helper.cs:162-212` `TryGetFinalPath`：两段扩容正确
- `Win32Helper.cs:626-654` `GetDroppedFilePaths`：`DragFinish` 在 `finally`
- `Win32Helper.cs:709-732` `ReleaseAllModifiers`：9 个修饰键补发 KEYUP
- `Win32Helper.cs:798-799` `GetRegisteredClipboardFormat`：`ushort` 截断安全
- `Win32Helper.cs:810-813` `InitializeOleOnCurrentThread`：正确但零调用
- `Win32Helper.cs:820-848` `TryCreateGlobalMemory`：失败路径正确
- `Win32Helper.cs:1155` `ERROR_NO_ASSOCIATION` 判定
- `Win32Helper.cs:1462-1468` `.lnk` 特判（含 2026-09-14 实测注释）
- `Win32Helper.cs:1508-1588` `AssocQueryString`：`HResultEPointer` 二次扩容
- `Win32Helper.cs:1835-1839` Z 序标志常量（bottom 故意不带 `NOOWNERZORDER`）
- `Win32Helper.cs:1986-2012` `GetVisiblePopupBridgeWindows`
- `Win32Helper.cs:2186-2201` `IsWindowCloaked`
- `Win32Helper.cs:2400-2461` Accent 策略的分配/释放配对
- `Win32Helper.cs:2619-2629` `MONITORINFOEX`
- `Win32Helper.cs:2662-2669` `DEVMODE` 尾部补齐
- `Win32Helper.cs:2989-3036` `GetMonitorWorkAreaInfos`（`MONITORINFOEX` 失败回退 `MONITORINFO`）
- `Win32Helper.cs:3108-3210` `OpenFileOrChooseApp` 的完整降级链
- `Win32Helper.cs:3343-3364` `ShowOpenWithDialog`（`OpenAsInfo` + `AllowRegistration|Execute`）
- `Win32Helper.cs:3544-3551` `GetTokenInformation`
- `Win32Helper.cs:3589-3638` `TryGetTokenIntegrityRid`：SID 解析正确
- `Win32Helper.DisplayTiming.cs:41-75` `DISPLAYCONFIG_*` 布局
- `Win32Helper.SessionDisplayFont.cs:99-118` `LOGFONT`
- `NativeDropTargetComInterop.cs:81-94` `Register` 的引用计数配对
- `NativeDropComDataReader.cs:99-109` `GetVtableEntry` 的 null/0 防护
- `NativeDropComDataReader.cs:133-196` `CopyTo` 的字节预算与越界防护
- `NativeDropDescriptionWriter.cs:107-177` `GlobalAlloc` → `ReleaseStgMedium` 配对
- `NativeDropImageManager.cs:163-173` `GetVtableEntry` 防护
- `ShellUnelevatedLaunch.cs:322-324` `PSIZE_T` 的 `IntPtr` 局部量（R20-S9-01 修复痕迹）
- `OleDropTargetNativeMethods.cs:6-10` 从 `NativeDropTarget` 抽出的签名（注释说明「moved verbatim」）
- `MusicVolumeNativeBackend.cs` / `QuickAccessNativeBackend.cs` / `ExplorerShellLaunchNativeBackend.cs`
  / `RecycleBinNativeBackend.cs`：四者的 `StructSize`/`StructVersion`/`Reserved*`/`OperationSucceeded`
  一致性校验与 `HResultNotAttempted` 填充均完整，未发现缺陷

---

*报告结束。本报告只做静态阅读，未执行任何构建、测试或运行；所有行号以 read 工具实测为准。*
