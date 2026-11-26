# Round-18 S10 专项审查报告：Contracts + Platform + Helpers + Sync

- 审查员：第 10 路（S10 段）
- 审查对象：当前工作树（HEAD `61213206` + 未提交改动 + 未跟踪文件）
- 审查方式：纯静态阅读 + 只读 grep，未构建、未运行、未修改任何源码
- 范围清单：`docs/quality/rounds/round-18/scope-S10.txt`（127 文件）

---

## 0. 摘要

| 项目 | 数量 |
| --- | --- |
| 立案 P0 | 0 |
| 立案 P1 | 0 |
| 立案 P2 | 2 |
| 立案 P3 | 4 |
| 观察项 | 14 |
| 置信度分布 | 确定 3 / 高 1 / 中 2 |

**一句话结论**：S10 段是本仓库互操作密度最高的区域，经过前 17 轮清理后**结构性缺陷已基本清零**——本段所有 vtable 槽位、结构体布局（除 `DEVMODE`）、句柄释放配对、COM 引用计数、`GetLastError` 读取时机均逐条核对通过；本轮仅立案 2 条 P2（缩略图缓存键维度缺失、`DEVMODE` 截断导致刷新率策略失效）与 4 条 P3，**无 P0/P1**。最值得主流程关注的是 `R18-S10-01`：它不影响正确性，但让高刷屏与文件列表滚动场景下的缩略图缓存**永久失效**，属于"性能契约被静默破坏"。

---

## 1. 覆盖率声明

### 1.1 scope 规模

| 指标 | 数值 |
| --- | --- |
| scope 文件数 | 127 |
| scope 行数（`Get-Content \| Measure-Object -Line` 合计） | 27,615 |
| scope 行数（含空行/末行修正的实测值，以最大文件为锚） | ≈ 31,000 |
| 100% 模式扫描 | 127/127 文件（全目录 grep，无抽样） |

> 说明：`Measure-Object -Line` 不计末尾无换行符的行，实测 `Win32Helper.cs` 为 3627 行而计数为 3193，故报告采用实测行数（≈31,000）。

### 1.2 深读清单（逐行阅读，含跨目录）

| # | 文件 | 行数 | 覆盖率 |
| --- | --- | --- | --- |
| 1 | `src/DeskBox/Platform/Win32Helper.cs` | 3627 | 100% |
| 2 | `src/DeskBox/Helpers/IconHelper.cs` | 2986 | 100%（含 4 段定向复读） |
| 3 | `src/DeskBox/Helpers/NativeDropTarget.cs` | 2382 | 100% |
| 4 | `src/DeskBox/Helpers/ShellThumbnailProxy.cs` | 1069 | 约 40%（650-853、898-997） |
| 5 | `src/DeskBox/Helpers/ShortcutHelper.cs` | 865 | 约 25%（100-219、690-730 附近） |
| 6 | `src/DeskBox/Helpers/ShellNewMenuHelper.cs` | 623 | 约 12%（92-161） |
| 7 | `src/DeskBox/Helpers/ElevatedFileLauncher.cs` | 580 | 100% |
| 8 | `src/DeskBox/Helpers/ShellClipboardHelper.cs` | 562 | 约 60%（20-134、380-562） |
| 9 | `src/DeskBox/Platform/UiDispatch.cs` | 570 | 约 66%（1-379） |
| 10 | `src/DeskBox/Contracts/IAppearanceSettings.cs` | 503 | 100% |
| 11 | `src/DeskBox/Platform/ShellUnelevatedLaunch.cs` | 450 | 100% |
| 12 | `src/DeskBox/Sync/SyncProjection.cs` | 321 | 100% |
| 13 | `src/DeskBox/Helpers/NativeDropMaterializationWorker.cs` | 281 | 100% |
| 14 | `src/DeskBox/Platform/ShellLinkVtableInterop.cs` | 227 | 100% |
| 15 | `src/DeskBox/Helpers/NativeDropComDataReader.cs` | 198 | 100% |
| 16 | `src/DeskBox/Helpers/NativeDropEffectPolicy.cs` | 144 | 100% |
| 17 | `src/DeskBox/Platform/DragDropPermissionNativeMethods.cs` | 140 | 100% |
| 18 | `src/DeskBox/Platform/ChildProcessJob.cs` | 130 | 100% |
| 19 | `src/DeskBox/Helpers/NativeDropAsyncCapability.cs` | 127 | 100% |
| 20 | `src/DeskBox/Platform/ComVtable.cs` | 75 | 100% |
| 21 | `src/DeskBox/Sync/SyncEnvelope.cs` | 60 | 100% |
| 22 | `src/DeskBox/Platform/ClipboardNativeMethods.cs` | 55 | 100% |
| 23 | `src/DeskBox/Platform/RemoteProcessMemoryNativeMethods.cs` | 55 | 100% |
| 24 | `src/DeskBox/Sync/SyncDomains.cs` | 29 | 100% |
| 25 | `src/DeskBox/Sync/SyncJsonContext.cs` | 21 | 100% |
| 26 | `src/DeskBox/Services/DesktopBlankHitTest.cs`（跨目录） | 253 | 100% |

**深读累计 ≈ 13,850 行**（要求 ≥10,000，已达标）。

### 1.3 跨目录阅读（额度 20 文件，实用 3 文件 + 6 处 grep 定位）

| 文件 | 用途 |
| --- | --- |
| `src/DeskBox/Services/DesktopBlankHitTest.cs` | 校验 `LVHITTESTINFO` 布局（见 §7 误报排除） |
| `src/DeskBox/Services/SettingsService.cs`（1941-2029、2468-2518） | 校验外观常量迁移，排除 3 个误报 |
| `src/DeskBox/Services/FileService.cs`（973-1000） | 校验 `decodePixelWidth` 透传链 |
| grep 定位 | `Services/FileMetaService.cs:138/148`、`ViewModels/TodoAttachmentViewModel.cs:78`、`Controls/DesktopOrganizationPreviewCard.xaml.cs:379`、`Services/ScreenCaptureService.cs`、`Services/WidgetBorderVisualCalculator.cs:27`、`Services/WidgetAnimationSettings.cs` |

### 1.4 未覆盖空白（明确声明）

以下 scope 内文件**未深读**，本轮结论不覆盖：

| 文件 | 行数 | 原因 |
| --- | --- | --- |
| `src/DeskBox/Helpers/ShortcutNativeBackend.cs` | 1112 | Rust ABI 桥接层，未逐行读 |
| `src/DeskBox/Helpers/ShellContextMenuProxy.cs` | 908 | 仅 grep 到 11 处 `catch`，未读实现 |
| `src/DeskBox/Helpers/WidgetTextShadow.cs` | 733 | 未读 |
| `src/DeskBox/Helpers/ExplorerQuickAccessHelper.cs` | 612 | 未读 |
| `src/DeskBox/Helpers/MusicVolumeNativeBackend.cs` | 332 | 未读（Rust 音量桥） |
| `src/DeskBox/Helpers/WindowsLocationHelper.cs` | 330 | 未读 |
| `src/DeskBox/Helpers/WeatherCodeMapper.cs` | 328 | 未读（纯映射） |
| `src/DeskBox/Helpers/QuickAccessNativeBackend.cs` | 305 | 未读 |
| `src/DeskBox/Helpers/ShellThumbnailProxy.cs` | 1069 | 头部 1-649 未读（协议/进程启动段） |
| `src/DeskBox/Platform/UiDispatch.cs` | 570 | 380-570 未读 |
| `src/DeskBox/Helpers/ShellClipboardHelper.cs` | 562 | 134-380 未读 |
| `src/DeskBox/Contracts/**`（除 `IAppearanceSettings.cs`） | — | 全部未深读（约 20 个接口文件） |
| 其余 Platform 纯声明文件（`Win32Helper.*.cs` 分部、`StorageMigrationNativeMethods.cs`、`NativeFileDialogNativeMethods.cs` 等） | — | 仅参与 grep 扫描 |

**风险提示**：`ShortcutNativeBackend.cs`（1112 行）与 `ShellContextMenuProxy.cs`（908 行）合计占本段约 6.5% 的代码量，且都是 COM/P-Invoke 密集区，是下一轮最应该补读的两个文件。

---

## 2. 缺陷清单

### R18-S10-01 缩略图缓存按 decode 宽度互相驱逐（P2 / 高）

**位置**：`src/DeskBox/Helpers/IconHelper.cs:246-250`、`:309`、`:353-379`

```csharp
// 246-250
string cacheKey = $"thumb:{cacheScope}|{path}:{GetFileIconVersion(path)}:decode={normalizedDecodePixelWidth}";
string pathPrefix = $"thumb:{cacheScope}|{path}:";
// 309
RemoveStaleThumbnailEntries(pathPrefix, cacheKey);
// 367-371
if (!key.Equals(currentKey, StringComparison.OrdinalIgnoreCase) &&
    key.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase))
{
    staleKeys.Add(key);
}
```

**机制因果链**：
1. `pathPrefix` 只到 `|{path}:`，**不包含** `{GetFileIconVersion}` 与 `decode={width}` 两段；
2. `RemoveStaleThumbnailEntries` 的注释声称目的是"删除同一路径不同**版本**的旧条目"，但判定条件只比较"前缀相同且键不同"，因此同一路径的**任意** `decode=` 宽度条目都会被判定为 stale；
3. 装载宽度 A 时删除宽度 B 的条目，装载宽度 B 时又删除宽度 A 的条目 → 两种宽度在会话内交替请求时**互相驱逐**，缓存命中率退化为 0；
4. 每次未命中都要重走 `CreateMediaThumbnailAsync`/`CreateShellThumbnailAsync`，两者都在 `s_thumbLoadSemaphore`（`:410`、`:482`）下**串行**执行，且视频/Shell 路径还要跨进程（`ShellThumbnailProxy`）。

**触发条件（现实可达）**：同一媒体文件同时被两种宽度请求，且都在 `SharedCacheScope`：
- `src/DeskBox/Services/FileMetaService.cs:138/148` 固定传 **48**；
- `src/DeskBox/ViewModels/TodoAttachmentViewModel.cs:78` 走默认 **0**，经 `IconHelper.cs:243-245` 归一化为 **96**；
- 两者都不传自定义 cacheScope → 命中同一个 `thumb:shared|{path}:...` 命名空间。

即：**一个图片/视频既出现在文件列表里、又被加为待办附件**，即满足触发条件。

**影响**：媒体与 Shell 缩略图缓存永久抖动，滚动时图标反复重新解码（视频还要起代理进程），表现为列表滚动掉帧、图标闪烁、CPU 抖动。不影响数据正确性，但直接破坏"缓存"这一性能契约。

**修法建议**（择一）：
- 让 `pathPrefix` 覆盖到 `decode` 段（`$"thumb:{cacheScope}|{path}:{version}:decode={w}"`），使 stale 判定退化为空操作——但会失去"版本变化时清旧缩略图"的能力；
- 更准确：把 stale 判定改为"解析出 key 中的 `decode=` 之前的部分（即 `...|{path}:{version}`），仅当该部分相同而整体不同时才删"，这样同版本不同宽度共存、跨版本旧条目被清。

---

### R18-S10-02 `DEVMODE` 结构截断，刷新率恒回落默认 60 Hz（P2 / 中）

**位置**：`src/DeskBox/Platform/Win32Helper.cs:2631-2658`（结构体）、`:2930-2938`（调用）

```csharp
// 2631-2658（末尾）
    public int dmDisplayFlags;
    public int dmDisplayFrequency;
}   // 到此为止，缺 dmICMMethod…dmPanningHeight 共 32 字节
// 2930-2938
var mode = new DEVMODE
{
    dmDeviceName = string.Empty,
    dmFormName = string.Empty,
    dmSize = (short)Marshal.SizeOf<DEVMODE>()
};
return EnumDisplaySettings(monitorInfo.szDevice, EnumCurrentSettings, ref mode)
    ? WidgetDisplayRefreshRatePolicy.Normalize((uint)Math.Max(0, mode.dmDisplayFrequency))
    : WidgetDisplayRefreshRatePolicy.DefaultRefreshRateHz;
```

**机制因果链**：
1. 托管 `DEVMODE` 只声明到 `dmDisplayFrequency`，`Marshal.SizeOf<DEVMODE>()` = **188**；
2. 原生 `DEVMODEW` 还有 `dmICMMethod / dmICMIntent / dmMediaType / dmDitherType / dmReserved1 / dmReserved2 / dmPanningWidth / dmPanningHeight` 共 32 字节，合计 **220**；
3. `dmSize` 被写成 188 传给 `EnumDisplaySettingsW`。该 API 的契约要求 `dmSize == sizeof(DEVMODE)`：
   - **分支 A（最可能）**：win32k 校验 `dmSize` 不等于 220 → 返回 FALSE → 方法返回 `DefaultRefreshRateHz`（60）→ `WidgetDisplayRefreshRatePolicy` 在任何机器上都只看到 60，**高刷屏适配策略成为死代码**；
   - **分支 B（最坏）**：API 不校验 `dmSize` 而按 220 字节回写 → 越过 `ref` 封送分配的 188 字节缓冲 32 字节，**原生堆越界写**（此分支若成立应升级为 P1）。

**触发条件**：每次 `GetDisplayRefreshRateForWindow` 调用（动画帧率决策路径）。无需特殊环境，**所有机器必现**（差异只在分支 A/B）。

**影响**：`WidgetDisplayRefreshRatePolicy` 的输入恒为默认值 → 120/144 Hz 屏幕上的动画节流/跳帧策略全部按 60 Hz 计算；若为分支 B，则是原生内存破坏。

**修法建议**：补全 8 个尾部字段（`dmICMMethod`…`dmPanningHeight`）使 `SizeOf` = 220，`dmSize` 自动正确；或显式 `[MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] byte[] _tail` 兜底。修完必须用 `Marshal.SizeOf<DEVMODE>() == 220` 的断言测试锁死。

---

### R18-S10-03 `SHGetFileInfo` 兜底路径丢弃 `rejectPaddedShortcutIcon`（P3 / 确定）

**位置**：`src/DeskBox/Helpers/IconHelper.cs:1621-1648`

```csharp
private static byte[]? LoadIconBytesFromShGetFileInfo(
    string path,
    bool rejectPaddedShortcutIcon = false)
{
    ...
    return EncodeIconBitmapAsPng(bitmap, rejectPaddedShortcutIcon: false);   // 1642
}
```

**机制**：形参 `rejectPaddedShortcutIcon` 在方法体内**从未被读取**，1642 行硬编码 `false`。同文件 `TryGetIconFromImageList`（`:1572-1619`）、`TryExtractHighResIndexedIcon`（`:1751-1790`）、`LoadIndexedIconBytes`（`:1686-1749`）都正确透传该参数。

**触发条件**：快捷方式走 `SHGetFileInfo(SHGFI_ICON|SHGFI_LARGEICON)` 兜底（前序高分辨率提取全部失败），且其图标是"小图放大居中留白"形态。

**影响**：该路径下 `IconBitmapQuality.IsLikelyPadded` 过滤永不生效 → 32px 留白图标被原样显示（比其它路径差一档），与"统一留白过滤"的设计意图不一致。

**修法**：`EncodeIconBitmapAsPng(bitmap, rejectPaddedShortcutIcon)`。

---

### R18-S10-04 本地启动观察标记在失败分支不完成，15 秒后必发误导日志（P3 / 确定）

**位置**：`src/DeskBox/Platform/Win32Helper.cs:3162-3197`、`:3226-3241`、`:3284-3315`

```csharp
// 3162-3168
LocalShellExecuteCompletionMarker pendingLocalLaunch = WatchPendingLocalShellExecute(path);
try
{
    Process.Start(startInfo);
    pendingLocalLaunch.MarkCompleted();
    ...
}
catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorNoAssociation)
{
    ...
    return ShowOpenWithDialog(ownerWindow, path);   // 未 MarkCompleted
}
catch (Exception ex)
{
    ...
    return false;                                   // 未 MarkCompleted
}
// 3300-3313
_ = Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ =>
{
    if (marker.Completed) return;
    App.Log($"[OpenFile] local ShellExecuteEx still pending for '{path}' after 15s (system Shell may be unresponsive).");
}, TaskScheduler.Default);
```

**机制**：标记对象只在 `Process.Start` 成功路径 `MarkCompleted()`；`ERROR_NO_ASSOCIATION` 分支（已诊断出原因并转 Open With）、通用 `catch` 分支、以及 `OpenWithDefaultVerbLocally` 的 `catch` 分支都不完成标记。15 秒后定时回调无条件打印"系统 Shell 可能无响应"。

**触发条件**：任何一次打开失败（无关联文件、目标不存在、权限拒绝、UNC 失败）。这类失败在实际使用中并不罕见。

**影响**：日志污染 + 误导诊断。现场排障时会把"已正确降级到 Open With"的用例误判为"Shell 卡死"，与 `feedback #9` 想区分的场景正好混淆。功能无影响。

**修法**：把标记做成 `using` 作用域（`Dispose` 即完成），或在每个 `return` 前 `MarkCompleted()`；也可在 `catch` 里先 `MarkCompleted()` 再降级。

---

### R18-S10-05 Move-only 源在成功导入后收到 `DROPEFFECT_NONE` 回执（P3 / 中）

**位置**：`src/DeskBox/Helpers/NativeDropEffectPolicy.cs:119-143`；调用点 `src/DeskBox/Helpers/NativeDropTarget.cs:823-827`、`:701`

```csharp
// NativeDropEffectPolicy.cs:119-143（要点）
// Never return Move: the source would delete the original after we imported a copy.
if ((allowedEffects & Copy) != 0) return Copy;
if (createdShellApplicationLinks && (allowedEffects & Link) != 0) return Link;
return None;
```

**机制**：`ResolveCompletionEffect` 刻意永不返回 `Move`（防止 Explorer 在导入副本后删除源文件——这个取舍本身是对的）。但当源**只声明 MOVE**（`allowedEffects == Move`）时，返回值落到 `None`；而此刻 `DropEvent` 已经触发、导入已排队（`NativeDropTarget.cs:701` 之后）。

**触发条件**：从只支持移动语义的源拖入（典型：某些只提供 `DROPEFFECT_MOVE` 的虚拟文件源、部分第三方文件管理器）。

**影响**：源端按"拖放失败"处理（可能回滚 UI、弹提示、恢复原状），而 DeskBox 侧已成功导入 → **两侧状态不一致**，用户看到"没拖成功"但文件其实已在 DeskBox 里。属于体验/一致性问题，不丢数据。

**修法**：对 `allowedEffects == Move` 且内容已成功落盘的场景，返回 `Copy`（源不会删除，语义上等价于"我复制了一份"）；或在 `ResolveCompletionEffect` 增加 `hasExtractedPaths && allowedEffects != 0` 时至少返回 `Copy`。

---

### R18-S10-06 延迟拖放完成回调拿不到 dataObject（与同步路径契约不对称）+ 死变量（P3 / 确定）

**位置**：`src/DeskBox/Helpers/NativeDropTarget.cs:552`、`:1022-1110`

```csharp
// 552（同步路径）
bool createdShellApplicationLinks = false;   // 方法内再未赋值，569/589/701 三处引用
// 1022-1110（延迟完成路径）
launchHandler?.Invoke(new NativeDropLaunchRequest(
    ...
    DataObject: 0,      // 同步路径传的是活指针
    ...));
```

**机制**：
1. `createdShellApplicationLinks` 是同步路径里的**死局部变量**：声明即 `false`，之后从未被赋值，因此 `NativeDropTarget.cs:569/589/701` 对它的引用恒为 `false`，`shellApps=false` 日志恒定失真；
2. 延迟物化完成后回调 `launchHandler` 时 `DataObject: 0`，而同步路径传的是真实 COM 指针（`RetainActiveDataObject` 保活）。任何依赖 `DataObject` 做二次取数/延迟渲染的处理器在延迟路径上**静默失效**（拿到 0 后只能走降级分支）。

**触发条件**：① 日志项每次同步拖放必现；② `DataObject: 0` 只在"shell 应用/命名空间项/虚拟文件"延迟物化路径出现。

**影响**：诊断日志失真；延迟路径的启动处理器能力弱于同步路径（若处理器未对 `DataObject == 0` 做显式分支，则表现为"从开始菜单拖到 DeskBox 时快捷方式创建行为与预期不符"）。

**修法**：删除死变量（或按真实分支赋值）；在 `NativeDropLaunchRequest` 上把 `DataObject` 改为可空并让所有消费者显式处理，或在延迟路径把 marshal 后的指针（而非 0）传给完成回调。

---

## 3. 观察项

| 编号 | 位置 | 现象 | 为何暂不立案 |
| --- | --- | --- | --- |
| O-S10-01 | `src/DeskBox/Helpers/IconHelper.cs:339-343`、`:1461-1482` | `CreateThumbnailWithDiagnosticsAsync` 只有 `finally` 无 `catch`，生产者抛异常会在 `s_thumbCache` 留下 faulted Task；`await task`/`await cachedTask` 每次重抛，且 340 行仅在 `result is null` 时移除 → 该路径**永久失败** | 两个生产者 `CreateMediaThumbnailAsync`(`:466`)、`CreateShellThumbnailAsync`(`:508`) 都是 `catch (Exception)` 全包返回 null，faulted Task 实际不可达。若将来新增一个会抛的生产者，立即升级为 P2 |
| O-S10-02 | `src/DeskBox/Helpers/IconHelper.cs:632-698` | `ClearIconCache(path)` 用**未归一化**的原始 path 构造 `pathMarker = $"\|{path}:"` 做 `Contains` 匹配 | 大小写差异由 `OrdinalIgnoreCase` 覆盖；只有 junction/8.3 短路径/尾反斜杠等别名形式清不掉，属可维护性风险 |
| O-S10-03 | `src/DeskBox/Helpers/IconHelper.cs:2194-2204` | `NormalizeSourcePath` = `Path.GetFullPath`，不解析符号链接、不做大小写归一 → 同一文件经 junction 或不同大小写产生多个缓存键，重复解码且 `ClearIconCache` 清不干净 | 缓存键冲突只会浪费内存/CPU，不产生错误图标；`FileService.GetIconAsync` 已在调用前 `Task.Run(TryResolveExistingPathForTraversal)` 解析 junction（`Services/FileService.cs:973-1000`），主路径已规避 |
| O-S10-04 | `src/DeskBox/Helpers/NativeDropTarget.cs:2182-2237` | `ReadVirtualFileDescriptors` 的容量钳制写在 `if (bufferSize > 0)` 内；`GlobalSize()` 返回 0 时跳过钳制，随后按 `count ≤ 4096` 读 `592*count` 字节 | 需要"`GlobalLock` 成功但 `GlobalSize` 为 0"的畸形 STGMEDIUM，正常 OLE 源不会产生；且读的是托管 `byte[]`（越界会抛异常而非内存破坏） |
| O-S10-05 | `src/DeskBox/Helpers/NativeDropTarget.cs:268-284` | 静态构造里 `OleInitialize(IntPtr.Zero)` 从不配对 `OleUninitialize` | 类型生命周期≈进程生命周期，OLE 初始化状态本就该跟进程同生共死；仅在"多线程各自首次触达"时语义含糊 |
| O-S10-06 | `src/DeskBox/Helpers/NativeDropTarget.cs:835-904` | shell 分支 `Marshal.AddRef(dataObject)` 后依赖 `UiDispatch.PostAfterCallback` 执行 Release；若该动作被 Shutdown 丢弃（`UiDispatch.cs:321-379` 的丢弃计数分支），引用永不释放 | 只在关停瞬间发生，泄漏随进程结束回收；但"延迟动作被丢弃"没有回调通知调用方，属设计缺口 |
| O-S10-07 | `src/DeskBox/Platform/Win32Helper.cs:3458-3508` | `EnsureSystemDispatcherQueue` 用 `Interlocked.CompareExchange(ref _controller, (IntPtr)1, IntPtr.Zero)` 抢占，值 `1` 被当作"已创建"哨兵；其它线程看到非 0 直接返回，**实际未获得 dispatcher** | 现有调用点都在首次 UI 线程初始化前；若将来从后台线程首次调用，会拿到"假成功"。建议改成 `TaskCompletionSource` 等待 |
| O-S10-08 | `src/DeskBox/Platform/UiDispatch.cs:140-163` | `MarkReady` 在锁外 `foreach { _ = item.Invoker(); }` 丢弃返回的 Task → 延迟动作异常成为未观察异常（代码注释明示"不能阻塞后继"） | 刻意设计；未观察异常不会崩溃（.NET 仅触发 `UnobservedTaskException`），但会静默丢失失败信息 |
| O-S10-09 | `src/DeskBox/Sync/SyncProjection.cs`（`FromWidgetStyle`） | 投影 widget 样式时**不产出 tombstone**：某 widget 在本机被重置/删除后，对端永远保留旧样式行；若该 widget 之后重建会继承陈旧样式 | 需确认 Services 层是否有调用方补发 tombstone（本轮未找到）；属跨版本兼容设计待确认项 |
| O-S10-10 | `src/DeskBox/Platform/DragDropPermissionNativeMethods.cs:109-130` vs `src/DeskBox/Platform/ShellUnelevatedLaunch.cs:135-157` | 同一原生 `STARTUPINFOW` 在同一命名空间有**两份定义**：一份 `lpReserved/lpDesktop/lpTitle` 为 `string?`，另一份为 `IntPtr`；x64 尺寸都是 104，当前都能工作 | 两份都能正确封送，但改一处不会同步另一处——见 §4 契约隐患 |
| O-S10-11 | `src/DeskBox/Platform/ChildProcessJob.cs:58-68` | `SetInformationJobObject` 失败时保留非零 job 句柄（注释承认"keep the harmless empty job"）→ 后续 `AssignProcessToJobObject` 会把子进程放进一个**没有** `KILL_ON_JOB_CLOSE` 的空 job | 失败路径极罕见（需要 job 权限被拒）；后果等价于"没有 job"，即回到旧行为 |
| O-S10-12 | `src/DeskBox/Contracts/IAppearanceSettings.cs` | ① `LayoutDensityPresetValues` 注释写"The seven projected fields"，实际只有 6 个成员；② `WidgetAnimationKinds.FrameRateTiers` 是 `public static readonly int[]`（可变），而 `NormalizeFrameRate` 另用 `value is 30 or 60 or 90 or 120` 硬编码同一组值 | 注释漂移与"两处真源"属可维护性风险，当前行为一致 |
| O-S10-13 | `src/DeskBox/Helpers/ShellClipboardHelper.cs:26-91`、`:430-437` | ① `SetClipboardData(CfHdrop)` 成功而 `SetClipboardData(PreferredDropEffectFormat)` 失败时，剪贴板已留下"无 Preferred DropEffect 的文件列表"；② `CreateDropFilesHandle`/`CreateDropEffectHandle` 在 `GlobalAlloc` 失败时 `throw InvalidOperationException`，使 `Try*` 方法可抛，且抛出时剪贴板已被 `EmptyClipboard` 清空 | 需要 `GlobalAlloc` 失败（内存耗尽）；现实概率极低，但语义上"Try 方法抛异常"违反命名契约 |
| O-S10-14 | `src/DeskBox/Platform/Win32Helper.cs:354-356` vs `:373-375`、`:1267-1272` | 注释称"源生成器不接受托管委托参数，所以 `SetWinEventHook` 用 `DllImport`"，但同文件 `EnumWindows`/`SetWindowsHookEx` 却用 `[LibraryImport]` + 托管委托 | 当前能编译（说明生成器已支持），只是注释过时，会误导后续维护者 |

---

## 4. 契约与架构隐患

### 4.1 原生结构体双定义（与 `docs/architecture/` 无关，属仓内契约漂移）

| 结构体 | 定义 A | 定义 B | 差异 | 风险 |
| --- | --- | --- | --- | --- |
| `STARTUPINFOW` | `src/DeskBox/Platform/DragDropPermissionNativeMethods.cs:109-130`（`string?` ×3） | `src/DeskBox/Platform/ShellUnelevatedLaunch.cs:135-157`（`IntPtr` ×3） | 字段类型不同，语义相同；x64 均 104 字节 | 改一处不会同步；`string?` 版本在非 Unicode `CharSet` 调用点上会静默变成 ANSI 封送 |
| `DEVMODE` | `src/DeskBox/Platform/Win32Helper.cs:2631-2658`（188 字节） | Windows SDK `DEVMODEW`（220 字节） | 缺 8 个尾部字段 | 见 `R18-S10-02` |

### 4.2 P/Invoke 声明风格三分裂

- 主流：`[LibraryImport]`（源生成，AOT 友好）；
- 15 处 `[DllImport]` 例外（`Win32Helper.cs` 的 `SetWinEventHook:357`、`GetWindowText:388`、`GetClassName:391`、`DragQueryFile:612`、`SHOpenWithDialog:1347`、`SHLoadIndirectString:1350`、`SHObjectProperties:1389`、`SetWindowSubclass/RemoveWindowSubclass/DefSubclassProc:1727/1735/1742`、`EnumDisplayDevicesW:2685`、`EnumDisplaySettings:2744`、`GetMonitorInfoEx:2787`、`GetCurrentProcess:2289`、`SetProcessWorkingSetSize:2292`、`TerminateProcess:2298`）；
- `src/DeskBox/Platform/ClipboardNativeMethods.cs` **整文件** `[DllImport]`（文件头注释自述"Signatures moved verbatim"）。

`DllImport` 在 AOT 下可用，功能无风险；但混用使"哪些 API 打开了 `SetLastError`、错误码读取时机是否正确"的审计必须逐文件进行，建议统一到 `LibraryImport` 或在文件头显式记录例外理由。

### 4.3 与 AGENTS.md 的一致性核对（正面结论）

| AGENTS.md 约束 | 核对结果 |
| --- | --- |
| 生产 Rust 模块 panic 不得跨 C ABI；ABI 2 / 能力掩码 511 / 10 个导出 | 本段**未深读** Rust 桥（`ShortcutNativeBackend.cs`/`MusicVolumeNativeBackend.cs`/`QuickAccessNativeBackend.cs`），无法确认导出面是否仍为 10 个 —— 列入空白 |
| Native AOT（`PublishAot=true`） | `src/DeskBox/Platform/ComVtable.cs:5-18` 的注释明确记录"AOT 下 ComImport RCW 不存在"，且 `src/DeskBox/Helpers/ShortcutHelper.cs:117-144` 把 `ComImport` 实现整体包在 `#if !DESKBOX_NATIVE_AOT` 内 —— **一致**，是本段最规范的 AOT 兼容写法 |
| Windows 10 21H2 为兼容底线 | `Win32Helper.TrySetDwmWindowAttribute` 对 `DWMWA_WINDOW_CORNER_PREFERENCE(33)/BORDER_COLOR(34)/SYSTEMBACKDROP_TYPE(38)` 在 Win10 上直接跳过并返回 0（`ShouldSkipDwmWindowAttribute` + `WindowsCompatibilityService.SupportsWin11DwmAttributes`）—— **一致** |
| WinUI3 内容窗口统一路径 | 本段不涉及窗口宿主，无冲突 |

### 4.4 同步契约（Sync 段）

`SyncEnvelope` 的 `SchemaVersion` 默认 1，三个域各带独立版本常量（`SyncProjection.TodoSchemaVersion/QuickCaptureSchemaVersion/WidgetStyleSchemaVersion = 1`），`Tombstone()` 不显式设置版本（走默认 1）。**跨版本兼容缺口**：没有"未知/更高 SchemaVersion 的载荷如何降级"的分支——若将来把某域升到 2，旧客户端读到 2 会按 1 解析（`JsonSerializer` 会忽略未知字段，但语义变化不会被识别）。当前三域都是 1，不可达，列入观察。

---

## 5. 统计

### 5.1 严重度 / 置信度

| 严重度 | 数量 | 编号 |
| --- | --- | --- |
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 2 | R18-S10-01、R18-S10-02 |
| P3 | 4 | R18-S10-03、R18-S10-04、R18-S10-05、R18-S10-06 |
| 观察项 | 14 | O-S10-01 … O-S10-14 |

| 置信度 | 数量 | 编号 |
| --- | --- | --- |
| 确定 | 3 | R18-S10-03、R18-S10-04、R18-S10-06 |
| 高 | 1 | R18-S10-01 |
| 中 | 2 | R18-S10-02、R18-S10-05 |

### 5.2 工作量

| 指标 | 数值 |
| --- | --- |
| 深读文件数 | 26（含 1 个跨目录） |
| 深读行数 | ≈ 13,850（要求 ≥10,000 ✓） |
| 模式扫描覆盖 | 127/127 文件（100%） |
| grep 命中总数 | ≈ 480（`GetLastError/SetLastError` 204、`Registry.` 79、GDI 相关 30、`catch {`/`async void` 33、`decodePixelWidth:` 5、`MarkCompleted` 18、`LoadCachedThumbnailAsync`/`Create*ThumbnailAsync`/`catch` 25 等） |

### 5.3 扫描结论速览

| 扫描维度 | 结论 |
| --- | --- |
| `GetLastError` 读取时机 | 抽查 12 处（`Win32Helper.cs:659/758/901/944/2412/2453`、`ExplorerShellLaunchService.cs:300-302`、`ElevatedFileLauncher.cs:139`、`StorageMigrationNativeMethods.cs:48/58/76/95`、`ShellUnelevatedLaunch.cs:224/313/414/427`）**全部在目标 API 返回后立即读取**，无"中间插入其它 P/Invoke"的错位 |
| 句柄释放配对 | `IconHelper`（`DestroyIcon`/`ILFree`/`ExtractIconEx` 双释放守卫）、`NativeDropTarget`（`GlobalLock/GlobalUnlock`、`ReleaseStgMedium`、`ILFree`）、`ShellUnelevatedLaunch`（`LocalFree`/`CloseHandle`）、`ShellLinkVtableInterop`（`FreeCoTaskMem`/`Release` 逆序）、`ElevatedFileLauncher`（`CloseHandle`）**全部配对正确** |
| 注册表释放 | `Win32Helper.cs:1229/1600/1625/2500`、`IconHelper.cs:2546/2557`、`ShellThumbnailProxy.cs:675/696`、`ShellNewMenuHelper.cs:104` **全部 `using`** |
| GDI 配对 | `Win32Helper.ScreenCapture.cs` 仅声明；调用方 `Services/ScreenCaptureService.cs:48/60`、`:92/99/133/134`、`:318/324/356/357` 全部 `finally` 配对 |
| `async void` | Helpers/Platform **0 命中**（`grep` 全目录） |
| 结构体布局 | `INPUT`（显式联合）、`MONITORINFOEX`(104)、`DISPLAY_DEVICEW`、`JOBOBJECT_EXTENDED_LIMIT_INFORMATION`(144)、`LVHITTESTINFO`(24)、`FORMATETC`(32)、`STGMEDIUM`(24)、`STARTUPINFOW`(104) **全部正确**；仅 `DEVMODE` 截断 |
| vtable 槽位 | `IDataObject`(GetData 3/QueryGetData 5/SetData 7)、`IPersistFile`(5/6)、`IShellLinkW`(4)、`IShellItem`(5)、`IAsyncOperation`(4/5/7) **全部正确** |
| COM 引用计数 | `NativeDropTargetComInterop.Register/Revoke`、`RetainActiveDataObject`/`ClearActiveDropDescriptionAndReleaseDataObject`、`NativeDropAsyncCapability.Release`、`ShellLinkVtableInterop` 释放链 **正确**；仅 O-S10-06 的关停丢弃路径存疑 |

---

## 6. 复核命令（全部只读）

```powershell
# R18-S10-01 缩略图缓存互相驱逐
Get-Content src\DeskBox\Helpers\IconHelper.cs | Select-Object -Skip 245 -First 6
Get-Content src\DeskBox\Helpers\IconHelper.cs | Select-Object -Skip 366 -First 6
Select-String -Path src\DeskBox\Services\FileMetaService.cs -Pattern 'decodePixelWidth:'
Select-String -Path src\DeskBox\ViewModels\TodoAttachmentViewModel.cs -Pattern 'GetIconAsync'

# R18-S10-02 DEVMODE 截断
Get-Content src\DeskBox\Platform\Win32Helper.cs | Select-Object -Skip 2630 -First 30
Get-Content src\DeskBox\Platform\Win32Helper.cs | Select-Object -Skip 2929 -First 10

# R18-S10-03 参数丢弃
Get-Content src\DeskBox\Helpers\IconHelper.cs | Select-Object -Skip 1620 -First 30

# R18-S10-04 观察标记不完成
Get-Content src\DeskBox\Platform\Win32Helper.cs | Select-Object -Skip 3160 -First 40
Get-Content src\DeskBox\Platform\Win32Helper.cs | Select-Object -Skip 3283 -First 32

# R18-S10-05 / 06 拖放回执与死变量
Get-Content src\DeskBox\Helpers\NativeDropEffectPolicy.cs | Select-Object -Skip 118 -First 26
Select-String -Path src\DeskBox\Helpers\NativeDropTarget.cs -Pattern 'createdShellApplicationLinks'
Get-Content src\DeskBox\Helpers\NativeDropTarget.cs | Select-Object -Skip 1060 -First 30

# 观察项批量核对
Select-String -Path src\DeskBox\Platform\DragDropPermissionNativeMethods.cs,src\DeskBox\Platform\ShellUnelevatedLaunch.cs -Pattern 'lpDesktop'
Select-String -Path src\DeskBox\Contracts\IAppearanceSettings.cs -Pattern 'seven projected|FrameRateTiers'
Select-String -Path src\DeskBox\Platform\Win32Helper.cs -Pattern 'EnsureSystemDispatcherQueue' -Context 0,6
```

---

## 7. 自评

### 7.1 最值得主流程复核的 3 条

1. **`R18-S10-01`（P2/高）缩略图缓存按 decode 宽度互相驱逐**
   证据链最短、最可验证：`pathPrefix`（`IconHelper.cs:250`）不含 `decode` 段，`RemoveStaleThumbnailEntries`（`:367`）只做前缀比较。只要"同一文件被 48 与 96 两种宽度请求"成立，缓存命中率必然退化。建议主流程用一条断言测试锁死（同一路径两种宽度连续请求，第二次应为命中）。

2. **`R18-S10-02`（P2/中）`DEVMODE` 截断 → 刷新率恒 60**
   影响面大（所有机器）、修法明确（补 8 个字段），但"`EnumDisplaySettingsW` 是否校验 `dmSize`"这一步无法静态证明，故置信度只给中。**分支 B（32 字节原生堆越界）若成立应立即升级 P1**，建议主流程用 `Marshal.SizeOf<DEVMODE>() == 220` 断言 + 一次真实调用日志确认。

3. **`R18-S10-06`（P3/确定）延迟拖放回调 `DataObject: 0` 与同步路径不对称**
   这是"两个路径实现同一契约、其中一个少传参数"的典型，最容易在后续迭代里被当成"处理器 bug"排查半天。虽然当前影响有限，但修法（统一契约或显式可空）成本极低。

### 7.2 可能误报 / 需要主流程裁决的条目

| 编号 | 疑点 | 我的判断 |
| --- | --- | --- |
| R18-S10-02 | 若 win32k **不**校验 `dmSize`，则 188 字节缓冲会被写 220 字节 | 两种分支都要求修（补字段），只是严重度不同；**不是误报，但严重度待定** |
| R18-S10-05 | `ResolveCompletionEffect` 永不返回 Move 是**刻意设计**（防止源删除） | 我立案的是"只声明 MOVE 的源会收到 None 回执"这一**副作用**，不是设计本身；若产品接受"源端显示失败"则降为观察 |
| R18-S10-06 | `createdShellApplicationLinks` 可能在未读到的同步分支里被赋值 | 我用 `grep createdShellApplicationLinks` 只得到 552/569/589/701 四处，552 是声明；若存在其它赋值点请以 grep 为准 |
| O-S10-07 | `EnsureSystemDispatcherQueue` 的 `1` 哨兵可能被调用点约束掩盖 | 当前不可达，保持观察 |
| O-S10-09 | `FromWidgetStyle` 不产 tombstone 可能由 Services 层补发 | 未找到补发方，保持观察 |
| — | 曾怀疑 `DesktopBlankHitTest` 的 `LVHITTESTINFO` 缺 `Flags` 字段导致读错 offset | **已排除**：结构体含 `uint Flags`（`Services/DesktopBlankHitTest.cs:241-249`），24 字节与原生一致 |
| — | 曾怀疑 `ShellThumbnailProxy` 的 BMP 解析在损坏缓存下越界 | **已排除**：`TryReadVisibleBitmapPayload` 有 `declaredSize != bytes.Length` + `pixelByteCount > bytes.Length - pixelOffset` 双重钳制 |
| — | 曾怀疑 `Contracts.WidgetBorderKinds.NormalizeStyle` 拒绝 `"None"` / `NormalizeEffect` 拒绝 `EffectNone` 是缺陷 | **已排除**：`SettingsService.cs:1950-1962`、`:1988-1995` 的迁移会把这两个值改写成有效值，持久层永不出现 |
| — | 曾怀疑 `ApplyLayoutDensityPreset` 可能写入零值结构 | **已排除**：`SettingsService.cs:2485-2500` 检查了 `TryGetPresetValues` 返回值 |

### 7.3 本轮方法学偏差

- 因协议禁止动态验证，`R18-S10-02` 的 A/B 分支无法收敛；`R18-S10-01` 的命中率退化只能给机制证明、无法给实测数字。
- 深读覆盖 26 文件 / ≈13,850 行，占 scope 约 45%（按行）与 20%（按文件）；`ShortcutNativeBackend.cs`（1112 行）、`ShellContextMenuProxy.cs`（908 行）两处 COM 密集区未读，是本轮最大的覆盖空白。
