# R20-S6 WidgetContents 内容层专项审查报告

- 审查轮次：Round 20（十路静态缺陷审查 · S6 段）
- 审查对象：`src/DeskBox/Controls/WidgetContents/` 全部 + 内容契约实现/适配器/工厂 + 内容层↔宿主 `WidgetShellContentHost` 边界
- 审查方式：**纯静态**（未运行应用、未 build、未 test、未改动任何源码/配置/脚本/测试）
- 审查时间：2026-10-27
- 报告口径：每条结论给 `文件路径:行号`；推断项显式标注置信度

---

## 0. 摘要

本轮 S6 段共 **立案 19 条**：**P1 × 1、P2 × 6、P3 × 12**，无 P0。

与 R19 相比最实质的变化有三点：

1. **R19 的最大盲区已补齐**。R19 标注"几乎未读"的 `FileSurfaceContent.StackPopover.cs`（3208 行）本轮逐段读完，并连带读完 `FileSurfaceContent.StackPopoverRename.cs`（457 行）与内容层依赖的宿主窗口 `src/DeskBox/Views/StackPopoverHostWindow.cs`（371 行）。弹层子系统的构造/释放对称性总体良好（每个 `+=`/`AddHandler` 在 `ReleaseStackPopover()` 都有对应解绑），但**打开请求的丢弃、宿主窗口被系统关闭后的失联、关闭后不归还前台**三条是真实缺陷。

2. **R19 的 6 条 P2 中 1 条已修复、1 条需升级、1 条应降级**：
   - **已修复**：R19-S6-02「笔记保存失败静默」——`TodoWidgetViewModel` 新增 `SaveFailed` 事件 + `UpdateNotesAsync` 失败回滚 + 内容层新增 `DetailNotesSaveFailure` 可见横幅与重试按钮。判定为**真修复**，本轮不再立案。
   - **升级**：R19-S6-04「缩略图 `async void` 逃逸」——R19 停在"待实机验证"，本轮把三层调用链读完，发现 `TodoAttachmentViewModel.EnsureThumbnailAsync` 是 `try/finally`（**无 catch**）、`IconHelper.GetIconAsync` 同样无 catch，异常会从 `async void` 直接逃到 UI 线程 → **未处理异常 = 进程终止**。升级为 **P1**。
   - **降级**：R19-S6-06「剪切态从不失效」——本轮确认 `PasteFromClipboardAsync` 读的是**真实剪贴板**（`RequestedOperation` / `ShellClipboardHelper.TryGetFileDropList`），`_cutClipboardPaths` 只驱动视觉暗化，且已新增 `FileCutStatePolicy.RemoveDepartedPaths` 剪除离场路径；另确认 `CaptureTransientState`/`RestoreTransientState` 是**会话内瞬态**而非持久化，不会跨重启残留。故由 P2 降为 **P3（纯视觉陈旧）**。

3. **flush 契约（R19-S6-01）本轮定位到了可直接落刀的根因**：`IWidgetGroupContentCacheable.PrepareForReuse()` 是 **`void` 且带空默认实现**（`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:80`）。`FileWidgetContentAdapter` 覆写了它并在里面同步落盘；而**持有最多未保存用户输入的 `QuickCaptureWidgetContentAdapter` 与 `TodoWidgetContentAdapter` 都声明了该接口却没有覆写**，直接吃空默认。叠加宿主 `WidgetShellContentHost.CompleteTransition` 对被缓存成员**永不 Dispose**（`:391-432`），组内切换时用户输入的最后落盘点只剩一个 `async void`。这不是"逐点加 await"能治的，必须改接口签名。

---

## 1. 覆盖率

### 1.1 范围与行数口径

| 项 | 值 |
|---|---|
| 目录文件数 | 73 |
| 目录总行数 | **42,049** |
| 口径 | `[System.IO.File]::ReadAllLines($f).Count`（`Measure-Object -Line` 会漏空行，低估约 8%，R19 已踩过） |
| 与 R19 对比 | R19 记录 73 文件 / 42,029 行；本轮 +20 行（无新增文件） |
| 额外纳入 | `src/DeskBox/Views/StackPopoverHostWindow.cs`（371）、`src/DeskBox/Services/WidgetContentFactory.cs`（301）、`src/DeskBox/Services/ContentWidgetWindowFactory.cs`、`src/DeskBox/Services/IWidgetContentProvider.cs`（19）、`src/DeskBox/Controls/WidgetShellContentHost.cs`（635）、`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs`（130）、`src/DeskBox/Services/WidgetSessionManager.cs`、`src/DeskBox/Services/DeskBoxClipboardWriteScope.cs`、`src/DeskBox/ViewModels/TodoAttachmentViewModel.cs`、`src/DeskBox/Helpers/IconHelper.cs`（局部） |

### 1.2 逐文件覆盖矩阵

**A. 全文逐行读完（28 文件 / 约 17,900 行）**

| 文件 | 行数 | 备注 |
|---|---|---|
| `FileSurfaceContent.StackPopover.cs` | 3208 | **R19 最大盲区，本轮逐段读完**（18 个功能簇，方法行号见 §4.3） |
| `FileSurfaceContent.StackPopoverRename.cs` | 457 | 全文 |
| `WidgetShellContentHost.cs`（宿主） | 635 | 全文，含 `DisposeContent`/`CompleteTransition`/`TryRetainContent` 全部顺序 |
| `Views/StackPopoverHostWindow.cs` | 371 | 全文，含 Win32 样式、subclass、`Destroy` |
| `IWidgetContent.cs`（契约） | 130 | 全文，含 6 个可选接口 |
| `WidgetContentAdapterBase.cs` | 154 | 全文 |
| `TodoWidgetContentAdapter.cs` | 269 | 全文 |
| `MusicWidgetContentAdapter.cs` | 151 | 全文 |
| `QuickCaptureWidgetContentAdapter.cs` | 265 | 全文 |
| `WidgetContentFactory.cs` | 301 | 全文 |
| `ContentWidgetWindowFactory.cs` | — | 全文（`CreateContentWindowPlan` 分支） |
| `IWidgetContentProvider.cs` | 19 | 全文 |
| `TodoWidgetContent.DetailNotesAndSteps.cs` | 407 | 全文（笔记保存/自动保存/取消/切换） |
| `FileSurfaceContent.DragSafety.cs` | 44 | 全文 |
| `DeskBoxClipboardWriteScope.cs` | 151 | 全文 |
| `TodoAttachmentViewModel.cs`（局部） | — | `EnsureThumbnailAsync` 全文 |
| `IQuickCaptureClipboardReader` 相关 | — | 接口面（`Clipboard.ContentChanged +=/-=`） |
| 其余适配器（Glance/Weather/Search/Pomodoro/Placeholder/Existing） | 约 900 | 逐个读接口面与 Dispose |

**B. 定点深读关键区域（未逐行但覆盖全部生命周期与写盘路径）**

| 文件 | 行数 | 已读区域 |
|---|---|---|
| `FileSurfaceContent.xaml.cs` | 6396 | `:40`、`:119-120`、`:326-338`、`:441-464`（`PrepareForReuse`）、`:520-574`（瞬态状态 + 可见性）、`:600-660`（`_lifetimeCancellation.Token` + catch）、`:680-770`（cut 态重整）、`:2200-2265`（`Math.Clamp`）、`:5880-5995`（复制/剪切/粘贴）、`:6155-6165`（`ApplyCutState`）、`:6340-6396`（`Dispose`） |
| `QuickCaptureSurfaceContent.xaml.cs` | 3690 | `:100-120`、`:457`、`:514-529`（`async void` 生命周期钩子）、`:662-671`（`OnUnloaded`）、`:1202-1234`、`:1241-1300`（建/开 detail）、`:1450-1570`（保存闸门与核心写）、`:1905-1935`（附件暂存）、`:3095-3115`（`ex.Message` 直呈）、`:3260-3350`（缩略图 `async void`）、`:3465-3545`（视图切换）、`:3662-3689`（`Dispose`） |
| `TodoWidgetContent.xaml.cs` | 994 | `:80-227`（ctor/ViewModel setter/Loaded/Unloaded） |
| `GlanceWidgetContent.xaml.cs` | 1195 | `:60-111`（ctor 订阅）、`:509`、`:690`、`:1165` |
| `MusicWidgetContent.xaml.cs` | 1613 | `:73-74`、`:91-98`、`:113-198`、`:255-345`（`Unloaded`/`Dispose`/`OnWindowVisibilityChanged`）、`:1196` |
| `SearchWidgetContent.xaml.cs` | 373 | 生命周期扫描（`Loaded`/`Unloaded`/`Dispose`/`_isDisposed`） |
| `FileSurfaceContent.ItemVisuals.cs` | 3086 | `:870-905`、`:1095-1116`（`ex.Message` 直呈 + deferral `finally`）、`:2058-2068`（订阅对称） |
| `FileSurfaceContent.SelectionAndMenus.cs` | 2228 | `:2060-2100`（复制路径/剪贴板写入） |

**C. 机制级扫描（全量 grep，非逐行）**

- `async void` 全量清单：**14 个文件共 102 处**（`QuickCaptureSurfaceContent` 30、`FileSurfaceContent.xaml.cs` 14、`TodoWidgetContent.DetailNotesAndSteps` 14、`MusicWidgetContent` 8、`TodoWidgetContent.DragDrop` 8、`TodoWidgetContent.xaml.cs` 7、`GlanceWidgetContent` 5、`TodoWidgetContent.EditingAndUndo` 5、`TodoWidgetContent.ListInteraction` 3、`TodoWidgetContent.Attachments` 3、`FileSurfaceContent.ItemVisuals` 2、`FileSurfaceContent.Navigation` 2、`FileSurfaceContent.StackPopoverRename` 2、`FileSurfaceContent.ImportProgress` 1）。
- `PropertyChanged +=/-=` 全量配对扫描。
- `Math.Clamp` 全量 28 处，逐个判定上下界。
- `ex.Message` / `exception.Message` 全量 21 处，区分"日志"与"用户可见"。
- `_lifetimeCancellation` 全量 8 处。
- `_cutClipboardPaths` / `IsCut` / `ApplyCutState` 全量。
- `EnsureThumbnailAsync` / `AttachmentPreview_*` 全量。
- `CreateDetachedContent` / `CanCreateDetachedContent` 全量调用方。

### 1.3 相对 R19 的覆盖增量

| R19 空白 | 本轮状态 |
|---|---|
| ① `FileSurfaceContent.StackPopover.cs`（3208）几乎未读 | **已补齐**（全文 + 依赖的 `StackPopoverRename.cs` + `StackPopoverHostWindow.cs`） |
| ② `ItemVisuals.cs`（3086）只读 150 | 部分补齐：拖放/反馈/订阅对称区域已读，缩略图与视觉状态机未逐行 |
| ③ `SelectionAndMenus.cs`（2228）只读 180 | 部分补齐：剪贴板/复制路径区域已读，菜单构建未逐行 |
| ④ Todo `Menus/EditingAndUndo/ListInteraction/MasterDetail/MetadataLayout/TitleEditorSizing` 未逐行 | **仍未逐行**（仅 `DetailNotesAndSteps` 全文） |
| ⑤ `QuickCaptureSurfaceContent` L700-1300 未读 | **已补**（含建/开 detail、点击路径） |
| ⑥ `.xaml` 未做 `GoToState` 交叉校验 | **仍未做**（超出 S6 静态可达范围，留 §7） |
| ⑦ `*Aot*Smoke.cs` 未读 | **仍未读**（12 个文件，非生产路径） |
| ⑧ `docs/architecture/**` 未读 | 部分：`[重要勿删]widget_zorder_lifecycle.md` 未读，`current_architecture.md` 未读 |
| ⑨ `MusicWidgetContent` 只读 300/1613 | **已补至约 700 行**（生命周期 + 全部 `async void` 入口） |
| ⑩ 13 语言 JSON 缺键未验证 | **未验证**（超出 S6） |

### 1.4 未覆盖清单（诚实边界）

1. `TodoWidgetContent.Menus.cs`(627) / `EditingAndUndo.cs`(591) / `ListInteraction.cs`(324) / `MasterDetail.cs`(269) / `MetadataLayout.cs`(49) / `TitleEditorSizing.cs`(127) 未逐行。
2. `FileSurfaceContent.ItemVisuals.cs` 剩余约 2,800 行（视觉状态机、dim 诊断）未逐行。
3. `FileSurfaceContent.SelectionAndMenus.cs` 剩余约 2,000 行（上下文菜单构建、批量操作）未逐行。
4. `QuickCaptureSurfaceContent.xaml.cs` 剩余约 1,900 行（拖放重排、附件条、响应式布局）未逐行。
5. `MusicWidgetContent.xaml.cs` 剩余约 900 行（唱片动画、响应式比例）未逐行。
6. 全部 `.xaml` 的 `GoToState` 字符串 ↔ `VisualState` 名称交叉校验未做。
7. 12 个 `*Aot*Smoke.cs` 未读。
8. `docs/architecture/[重要勿删]widget_zorder_lifecycle.md`、`docs/architecture/current_architecture.md` 未读（z-order 归 S5 段域，本轮只在弹层 host 层面引用）。
9. 13 语言 JSON 键一致性未验证（归 S7/S8 域）。

---

## 2. 缺陷清单

### P1

#### R20-S6-01 缩略图加载三层均无异常边界，`async void` 逃逸到 UI 线程 → 进程终止

- **级别**：P1（条件性崩溃；一旦触发即整体失效）
- **状态**：**复核确认（延续 R19-S6-04），级别由 P2 升级为 P1**
- **证据链**（三层，任一层补 catch 即可阻断）：
  1. `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3271-3275` — `private async void QuickCaptureAttachmentPreview_Loaded(object sender, RoutedEventArgs e) { await EnsureQuickCaptureAttachmentThumbnailAsync(...); }`，**无 try/catch**。
  2. 同文件 `:3277-3282` — `private async void QuickCaptureAttachmentPreview_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) { await EnsureQuickCaptureAttachmentThumbnailAsync(args.NewValue); }`，**无 try/catch**。
  3. 同文件 `:3284-3290` — `EnsureQuickCaptureAttachmentThumbnailAsync` 只是 `await attachment.EnsureThumbnailAsync();`，无 catch。
  4. `src/DeskBox/ViewModels/TodoAttachmentViewModel.cs:68-87` — `EnsureThumbnailAsync()` 的结构是 `try { Thumbnail = await IconHelper.GetIconAsync(FilePath); } finally { _thumbnailLoadAttempted = Thumbnail is not null; }` —— **`try/finally`，没有 catch**。
  5. `src/DeskBox/Helpers/IconHelper.cs:114-173+` — `GetIconAsync` 自身无 try/catch，直接 `await LoadMediaThumbnailAsync(...)`（`:134`）、`await ShellThumbnailProxy.HasRegisteredThumbnailProviderAsync(path)`（`:147`）、`await LoadShellThumbnailAsync(...)`（`:149`）、`await ResolveIconSourceWithCacheKeyAsync(...)`（`:161`）。
- **失效机制**：`DataContextChanged` 由容器回收（virtualization）高频触发；只要上述任一 await 抛出（文件被占用/网络路径掉线/Shell 缩略图代理 COM 失败/解码失败），异常沿 `async void` 逃出，WinUI 3 无 `UnhandledException` 兜底时直接终止进程。用户看到的是"DeskBox 突然消失"，无任何日志关联到具体 widget。
- **为何升级**：R19 的结论停在"待实机验证"，未追到 `EnsureThumbnailAsync` 是 `try/finally` 而非 `try/catch`。这一层决定了"是否会逃逸"——**逃逸是确定的**，唯一未确定的是"上游抛不抛"。
- **置信度**：逃逸路径 **高**；上游抛出概率 **中**（需一次实机确认：把一张被独占锁定的图片作为附件加入 QuickCapture，观察是否崩溃）。
- **修复方向（三选一，成本递增）**：
  - 最小：在 `EnsureThumbnailAsync` 的 `try` 后补 `catch (Exception ex) { App.Log(...); }`（1 行，风险最低）。
  - 中等：把两个 `async void` 处理器改成 `async void` + 外层 try/catch（2 处，各 3 行）。
  - 根因：内容层不应存在无边界 `async void` 事件处理器——见 §4.1。
- **修复风险**：低。`EnsureThumbnailAsync` 的 `finally` 语义（失败时允许重试）在加 catch 后保持不变，因为 `_thumbnailLoadAttempted = Thumbnail is not null` 已经处理了失败重试。

---

### P2

#### R20-S6-02 缓存复用钩子 `PrepareForReuse()` 是 `void` 空默认，QuickCapture/Todo 未覆写 → 组内切换无同步 flush 点

- **级别**：P2
- **状态**：**复核确认（延续 R19-S6-01），并定位到可直接落刀的根因**
- **证据**：
  - `src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:76-81`：
    ```csharp
    public interface IWidgetGroupContentCacheable : IDisposable
    {
        bool IsReadyForReuse { get; }

        void PrepareForReuse() { }   // 默认接口实现，空体，且返回 void
    }
    ```
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureWidgetContentAdapter.cs:15-23` 声明 `IWidgetGroupContentCacheable`，**全类无 `PrepareForReuse` 覆写**（全仓 grep：`PrepareForReuse` 仅出现在 `FileWidgetContentAdapter.cs:224`、`FileSurfaceContent.xaml.cs:447`）。
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContentAdapter.cs:14-21` 同样声明接口、同样无覆写。
  - `src/DeskBox/Controls/WidgetContents/FileWidgetContentAdapter.cs:224-227` 覆写了：`public void PrepareForReuse() { Surface?.PrepareForReuse(); }`，而 `FileSurfaceContent.xaml.cs:447-463` 里 `:456 PersistSurfaceReorder();` 是**同步落盘**。
  - 宿主侧 `src/DeskBox/Controls/WidgetShellContentHost.cs:391-432`（`CompleteTransition`）：`outgoingContent.OnWindowVisibilityChanged(false)` → `TryRetainContent(outgoingContent)` → **成功即 `return`，永不 `DisposeContentOnce`**。
- **失效机制**：组内切换成员（`WidgetShellContentHost.PrepareContentAsync` L121-128 命中 `IWidgetGroupContentCacheable{IsReadyForReuse:true}`）时，被换出的成员收到的**全部**通知是 `OnWindowVisibilityChanged(false)` +（Commit 阶段已调过的）`OnDeactivated()`。它不会 `Dispose`，`PrepareForReuse()` 也不会做事。于是：
  - QuickCapture 的草稿落盘只剩 `QuickCaptureSurfaceContent.xaml.cs:520-529` 的 `internal async void OnWindowVisibilityChanged(bool visible)` → `await FlushPendingDetailSaveAsync()`，**宿主无法等待**（宿主 `:202`/`:360` 是同步调用）。
  - Todo 的笔记落盘只剩 `TodoWidgetContent.xaml.cs:223` 的 `_ = SaveActiveNotesAsync(keepEditing: false);`（`Unloaded` 里 fire-and-forget，且 `Unloaded` 是否触发取决于视觉树是否真的卸载，缓存复用路径下未必触发）。
- **用户可见后果**：在 QuickCapture 里输入一段长文 → 立即点另一个 widget 成员 → 应用崩溃/被托盘隐藏/进程退出 → 该段文字从未落盘。窗口期 = 自动保存间隔（`_detailAutoSaveTimer` 600ms 级）或更长的保存耗时。
- **为何 R19 的结论不足以指导修复**：R19 只说"内容层无 Dispose 期 flush 契约"。真正的结构性事实是**已经存在一个专门为此设计的钩子，但它的签名是 `void`，导致任何异步落盘都无法在此完成；而且两个最需要它的适配器没有覆写**。这意味着修复不能靠"在 Dispose 里加 await"，只能改接口（`Task PrepareForReuseAsync(CancellationToken)`）或在宿主 `CommitPreparedContent` 里引入 await 点。
- **置信度**：高（接口签名与覆写缺失均为直接证据）。
- **修复风险（评估）**：
  - 改接口为 `Task PrepareForReuseAsync()` → 波及 `WidgetShellContentHost.PrepareContentAsync`（已是 async，可 await）+ 3 个适配器 + `IWidgetGroupContentCacheable` 的 4 处实现点。**中等风险**，但这是唯一能真正闭合 C-1′ 的路径；逐点给 `OnWindowVisibilityChanged` 加 try/await 治不住（宿主同步契约不变）。
  - 折中：保留 `void PrepareForReuse()`，在其中**同步**触发保存并把 `Task` 存到适配器字段，由宿主在 `CommitPreparedContent` 的 reveal 阶段 await。**低风险但有债务**（仍是 fire-and-forget 的变体，退出时仍可能丢）。
  - 按 AGENTS.md 的"根因 vs 浅修"条款，此项应**提交用户决策**，不宜由实施者自行选择浅修。

#### R20-S6-03 弹层打开期间切换 stack，延迟打开请求被静默丢弃

- **级别**：P2
- **证据**：
  - `FileSurfaceContent.StackPopover.cs:454-497`（`QueueStackPopoverShow`）：入队回调 `:473-481` 在 `_isDisposed || _stackPopoverPopupOpen || _stackPopoverPopupClosing` 时 **`return`**。注释声称"保留请求直到 Popup.Closed 完成释放"，但**全函数没有任何重试或重入队**；`_pendingStackPopoverKey` 被保留却无人再消费。
  - `:422-439`（`ToggleStackPopover`）：弹层已开时点另一个 stack → `CloseStackPopover()` → `QueueStackPopoverShow(stackKey)`。
  - `:1982-2015`（`CloseStackPopover`）：`:1999-2004`（item 重命名在飞）与 `:2006-2012`（`_stackPopoverContextMenuOpen` / `_stackPopoverDragActive` / `_stackPopoverTitleEditing`）两条分支只 `_stackPopoverCleanupPending = true; return;`，**没有同步把 `_stackPopoverPopupOpen` 置 false**。而 `:1984` 的 `_stackPopoverShowGeneration++` 已先行自增，故 `ShowStackPopoverCore` 的 generation 校验（`:511-518`）也救不回该请求。
  - `:2022-2091`（`HideStackPopoverForReuse`）：`_stackPopoverPopupOpen = false` 在 `:2084-2089`，且**不重放 `_pendingStackPopoverKey`**。
- **失效机制**：用户在一个 stack 的弹层里双击标题进入重命名（或打开右键菜单/开始拖拽），此时点另一个 stack 图标 → `CloseStackPopover()` 走早退分支 → 入队回调看到 `_stackPopoverPopupOpen == true` 立即返回 → 清理完成后 `HideStackPopoverForReuse` 清空 `_pendingStackPopoverKey` 但不重开。**用户点击另一个 stack 完全没有反应**，需要再点一次。
- **置信度**：高（分支条件与赋值顺序均为直接证据）。
- **修复风险**：低。在 `HideStackPopoverForReuse` 末尾（`:2090` 之后）补一次 `if (_pendingStackPopoverKey is { } pending) { _pendingStackPopoverKey = null; QueueStackPopoverShow(pending); }` 即可；风险点是需保证 `_stackPopoverShowGeneration` 不被误增（`CloseStackPopover` 已在 `:1988` 增过一次）。

#### R20-S6-04 弹层宿主窗口被系统关闭后内容层不知情，弹层永久不可用

- **级别**：P2（中置信）
- **证据**：
  - `src/DeskBox/Views/StackPopoverHostWindow.cs:306-335`（`Destroy()`）是**全文件唯一把 `_closed` 置 true 的地方**；`:164` `internal bool IsVisible => !_closed && !_parked;`。
  - 同文件 **`Window.Closed` 事件全文件未订阅**（`:140-147` 只订阅了 `Activated`）。
  - `:207-237`（`RevealPrepared`）末尾 `Activate()`（`:236`）——弹层是前台窗口。
  - `FileSurfaceContent.StackPopover.cs:575-578`：复用分支 `host = _stackPopoverHostWindow;`，**没有任何存活校验**。
  - 同文件 `:784-822`（`CompleteStackPopoverReveal`）：`:800` 前后无条件 `_stackPopoverPopupOpen = true;`，**先置位再调 `host.RevealPrepared(...)`**；而 `RevealPrepared` 在 `_closed` 时 `:210-213` 直接 `return`（无返回值、无异常）。
- **失效机制**：弹层获得前台焦点后用户按 **Alt+F4**（`DefWindowProc` 对 Alt+F4 走 `WM_SYSCOMMAND/SC_CLOSE`，与是否有 caption 无关）→ 窗口被系统销毁，但 `FileSurfaceContent._stackPopoverHostWindow` 仍非 null、`_stackPopoverIsListMode` 未变 → 下次打开走复用分支 → `PrepareForShow`/`RevealPrepared` 全部 `_closed` 早退 → 内容层仍认为"已打开" → **`EscapeRequested`/`DeactivatedByOutsideClick` 永不触发，该 widget 的堆叠弹层从此打不开也关不掉**，只有切换 list/icon 模式或成员清空触发 `ReleaseStackPopover()` 才能恢复。
- **置信度**：中（Alt+F4 是否真能关闭 `WS_EX_TOOLWINDOW` + 无 caption 窗口需实机确认；逻辑链本身是确定的）。
- **修复风险**：低。两条互补：①`StackPopoverHostWindow` 订阅 `Closed` 并转成事件回传，内容层在处理器里 `ReleaseStackPopover()`；②`CompleteStackPopoverReveal` 改为先 `RevealPrepared` 再置 `_stackPopoverPopupOpen = true`，或在 `:575` 复用前加 `host.IsVisible || !host.IsClosed` 校验。建议两条都做（②成本 1 行，能兜住所有"宿主静默失效"的场景）。

#### R20-S6-05 原始异常文本直呈用户

- **级别**：P2
- **状态**：**复核确认（延续 R19-S6-05，与 R18-S8-04 同源）**
- **证据**（全部是 `ShowFeedback`/`RaiseFeedback` 的用户可见路径，非日志）：
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:886-889`：
    ```csharp
    ShowFeedback(new(
        $"{T("Widget.MoveToFolderFailed")}: {ex.Message}",
        WidgetFeedbackSeverity.Error,
        "folder-drop-error"));
    ```
  - 同文件 `:1107-1110`（native 拖放路径，同样拼接 `ex.Message`）。
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:3105-3108`：
    ```csharp
    RaiseFeedback(
        ex.Message,
        WidgetFeedbackSeverity.Error,
        "quick-attach-error");
    ```
    **这条连本地化前缀都没有**，toast 正文就是 `ex.Message`。
- **失效机制**：用户看到的是 `System.Runtime.InteropServices.COMException (0x80070005): 拒绝访问。` 之类的内部文本，既不可操作也未本地化；在 13 语言环境下只有这几条是英文/CLR 文本。
- **置信度**：高。
- **修复风险**：低。`ImportFailureMessagePolicy.cs`（50 行，已存在）与本轮新发现的 `Widget.ImportBlockedBusy` 用法（`FileSurfaceContent.xaml.cs:6345-6348`，只给本地化文案不给异常）都是现成的正确范式，直接照抄即可。注意：**不要**把 `ex.Message` 降级为纯日志后丢掉可操作性——建议保留一个"详情"入口（如 `Widget.ErrorDetails` 折叠区）或至少把 `HResult` 附在 `App.Log` 里。

#### R20-S6-06 保存闸门 `WaitAsync()` 无取消、无超时

- **级别**：P2
- **状态**：**复核确认（延续 R19-S6-03）**
- **证据**：
  - `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:270` — `await _notesSaveGate.WaitAsync();`（无 token、无超时；`_notesSaveGate` 声明在 `:16`，`SemaphoreSlim(1,1)`）。
  - `src/DeskBox/Controls/WidgetContents/QuickCaptureSurfaceContent.xaml.cs:1541` — `await _detailSaveGate.WaitAsync();`（同型；`_detailSaveGate` 声明在 `:42`）。
  - 两处 `Release()` 都在 `finally` 内，正常路径不泄漏；但**没有任何路径能把等待者从队列里取消**。
- **失效机制**：若某次 `UpdateNotesAsync` / `SaveDetailCoreAsync` 卡在 `ResilientJsonStore.SaveAsync`（磁盘满、被杀软锁定、网络盘掉线），后续所有保存（含 `DetailNotesRetryButton_Click` 的重试、`SwitchViewAsync` 的 `FlushPendingDetailSaveAsync`、`OpenDetailAfterSavingAsync` 的前置 flush）全部排在同一闸门后**无限等待**。用户看到的是"保存中"永不结束、切换详情页无反应、视图切换被 `UpdateSelectedViewVisual()` 回弹。
- **额外证据**：`QuickCaptureSurfaceContent.Dispose()`（`:3662-3689`）**不 Dispose `_detailSaveGate`**，所以排队者不会因 `ObjectDisposedException` 立即失败，而是继续挂着——这既是"不会崩"的好事，也是"永远挂着"的坏事。
- **置信度**：高。
- **修复风险**：低—中。加 `WaitAsync(TimeSpan.FromSeconds(5))` + 超时后 `ShowFeedback(T("Common.OperationFailedRetry"))` 是最小改动；风险是需确认超时分支不会与 `finally { Release(); }` 重复释放（用 `bool acquired` 标志即可）。

#### R20-S6-07 弹层隐藏不归还前台，关闭后主表面键盘导航失效

- **级别**：P2（高置信，用户可见）
- **证据**：
  - `src/DeskBox/Views/StackPopoverHostWindow.cs:247-260`（`HidePopover()`）：**只** `MoveAndResize(BuildParkedBounds(当前宽高))` + `_parked = true`；不 `Deactivate()`、不 `SetForegroundWindow(owner)`、不 `Activate()` owner。
  - `FileSurfaceContent.StackPopover.cs:2022-2091`（`HideStackPopoverForReuse`）：全文无任何 `Activate()`/`Focus()` 归还。
  - 对照：`StackPopover.cs` 内 `Activate()`/`Focus()` 全量只有 4 处——`:813`（弹层列表获焦）、`:1460`（重命名编辑器 `ShowAndFocus`）、`:1650`（失败后 `editor.Focus`）、`:1713`（`CompleteStackPopoverTitleRename` 里 `host.Activate()` 交还激活）。**隐藏/关闭路径一条都没有**。
- **失效机制**：`RevealPrepared`（`:236`）调了 `Activate()`，弹层窗口成为前台。用户按 Esc 或点关闭按钮 → `HidePopover()` 把窗口挪到 `(-32000,-32000)`，但**前台窗口仍是它**。此时主表面的 `Root_KeyDown`/`ItemsView_PreviewKeyDown`（`FileSurfaceContent.xaml.cs:5324`、`:5497`）收不到按键——方向键、Delete、Ctrl+C、F2 全部失效，直到用户用鼠标点一下主窗口。
- **为何 P2 而非 P3**：`CompleteStackPopoverTitleRename` 已经显式 `host.Activate()`（`:1710-1714`），说明作者清楚"必须还激活"，只是隐藏路径漏了。这是**每次用键盘关弹层都会命中**的确定性缺陷，不是边角条件。
- **置信度**：高（代码路径确定；唯一不确定是 WinUI 是否在窗口移出屏幕后自动重定向焦点，实测通常不会）。
- **修复风险**：低。`HidePopover()` 末尾补 `_ownerWindowHandle != 0 ? SetForegroundWindow(_ownerWindowHandle) : Activate()`；或在 `HideStackPopoverForReuse` 的 `host.HidePopover()` 之后调用主窗口的激活方法。风险点是可能与 `SuppressRaisedGroupReassertBriefly()`（`:2052`）的防闪烁逻辑相互影响，需一次视觉验证。

---

### P3

#### R20-S6-08 Todo 笔记「取消」不取消在飞保存，被丢弃的草稿仍会落盘

- **状态**：**复核确认（延续 R18-S8-05）**
- **证据**：`TodoWidgetContent.DetailNotesAndSteps.cs:242-247`
  ```csharp
  private void DetailNotesEditor_CancelRequested(...)
  {
      _notesAutosaveTimer.Stop();
      DetailNotesEditor.Text = _notesOriginalText;
      EndNotesEditing();
  }
  ```
  既不取消在飞的 `UpdateNotesAsync`，也不等它。而 `TodoWidgetViewModel.DetailAndAttachments.cs:233-267` 的 `UpdateNotesAsync` 在 `await SaveAsync()` **之前**就已改写 `item.Item.Notes`，失败才回滚。
- **失效机制**：用户编辑笔记 → 自动保存触发（600ms）→ 保存已在飞 → 用户立刻点「取消」→ 界面显示原文，但内存里 `Notes` 是新值且会被写盘。下次打开该条看到的是"已取消"的内容。属"用户明确表达放弃但系统仍提交"的语义违约。
- **修复风险**：中。需要给 `SaveActiveNotesAsync` 传 `CancellationToken`，并在 `UpdateNotesAsync` 里把"内存改写"推迟到 `SaveAsync` 成功之后（或取消时显式回滚内存）。改动落在 VM 层，需同步检查 `AddStepAsync/SetStepCompletedAsync/...` 等 5 条同构写路径。

#### R20-S6-09 `_stackPopoverPopupClosing` 恒为 false 的死判据

- **证据**：`FileSurfaceContent.StackPopover.cs:55` 声明；全仓 `= true` **零处**，仅 `:594`、`:2085`、`:2357` 三处 `= false`。使用点 `:85`、`:425`、`:475`、`:523` 四个守卫恒假。
- **影响**：无功能后果，但与 R18-B5「恒 false 判据」同型，属"注释描述了一个不存在的状态机"。建议删除字段或补上真正的 closing 状态。
- **修复风险**：低（删除或补齐均局部）。

#### R20-S6-10 close-button 交互租约在 `ReleaseStackPopover()` 路径上不释放

- **证据**：`FileSurfaceContent.StackPopover.cs:1381-1389`（`StackPopoverCloseButton_Click`）唯一 `BeginWidgetInteraction("surface-stack-popover-close-button")` + `_stackPopoverCloseButtonInteractionLeased = true`；唯一 `EndWidgetInteraction` 在 `:2033-2038`（`HideStackPopoverForReuse`，注释已明说"否则 depth 永不归零"）。`ReleaseStackPopover()`（`:2201-2367`）**全程不触碰该字段**。
- **可达路径**：点关闭按钮 → `CloseStackPopover()` 因 item 重命名在飞/右键菜单/拖拽/title editing 走早退（`:1999-2012`，只置 `_stackPopoverCleanupPending`）→ 此时 widget 被 Dispose → `DisposeStackPopoverLifecycle()`（`:96-100`）→ `CloseStackPopover(releaseImmediately: true)` → `ReleaseStackPopover()` → 租约永久为 true。
- **影响**：`_interactionDepth` 永久 ≥ 1 → `IsWidgetInteractionActive` 恒真 → 抑制 idle z-order 归一化、`RestoreTemporarilyRaisedWidgetsToDesktopLayer`、内存清理。**兜底存在**：`WidgetSessionManager.MarkDesktopResting`/`MarkHidden` 会把 `_interactionDepth = 0` 硬清零（`WidgetSessionManager.cs:83`/`:101`），所以实际影响是"直到下一次桌面重置/托盘隐藏之前，内存清理被挡住"。
- **修复风险**：低。在 `ReleaseStackPopover()` 开头补与 `:2033-2038` 相同的释放块（幂等判断用字段本身）。
- **附带更正**：R19 与本轮初判曾怀疑 `BeginWidgetInteraction("-opened")` / `EndWidgetInteraction("-closed")` 的 reason 字符串不对称（`:1458` vs `:1703`；`:165` vs `:394`）是漏配——**经查 `WidgetSessionManager.EndInteraction` 只做计数递减，`reason` 仅用于日志/状态文本，不参与配对**（`WidgetSessionManager.cs:123-155`），故该不对称只是命名不一致，不构成功能缺陷。

#### R20-S6-11 `BeginStackPopoverTitleRename` 无异常边界

- **证据**：`FileSurfaceContent.StackPopover.cs:1391-1463` 全文无 try/catch，内部 `new StackPopoverInlineRenameWindow(...)`（`:1438`）、`ShowAndFocus(...)`（`:1460`）、`BeginWidgetInteraction(...)`（`:1458`）；调用方 `StackPopoverTitle_DoubleTapped`（`:1367-1379`）同样无 try/catch。
- **对照**：同文件 `ShowStackPopoverCore`（`:539-660`）有完整 try/catch 兜底并把异常写进 `App.Log` + `ReleaseStackPopover()`。
- **影响**：窗口创建/激活失败（Win32 句柄耗尽、owner 窗口已销毁）会把异常抛进 XAML 事件处理器 → 未处理异常。与 R20-S6-01 同型但触发面窄得多。
- **修复风险**：低。包 try/catch + `ShowFeedback(T("Widget.RenameFailed"), Error, ...)`（与 `CommitStackPopoverTitleRename` `:1597-1657` 的既有范式一致）。

#### R20-S6-12 `_lifetimeCancellation.Dispose()` 之后仍可能读 `.Token`

- **状态**：**复核确认（延续 R19-S6-09）**
- **证据**：`FileSurfaceContent.xaml.cs:6372` `_lifetimeCancellation.Cancel();` → `:6374` `_lifetimeCancellation.Dispose();`。而 `:611` `await WaitForPointerSequenceToFinishAsync(_lifetimeCancellation.Token);` 在 `:601` 的 try 内（catch `OperationCanceledException` / `Exception` 覆盖），**会被吞并记日志**；`FileSurfaceContent.DragSafety.cs:15` 的 `CancellationToken cancellationToken = _lifetimeCancellation.Token;` 在 `:16` 的 `try {` **之外**，Dispose 后调用会抛 `ObjectDisposedException` 且无人捕获。
- **实际风险**：低——widget Dispose 后其拖放处理器不应再触发；`DragSafety` 的调用方是拖放完成回执路径，窗口已销毁时不可达。属"契约不严"而非可复现缺陷。
- **修复风险**：极低。把 `.Token` 读取移入 try，或在 Dispose 时先 `Cancel()` 再延迟到下一个 dispatcher tick 才 `Dispose()`。

#### R20-S6-13 Glance / Weather 内容层订阅 `ViewModel.PropertyChanged` 永不退订

- **状态**：**复核确认（延续 R19-S6-10）**
- **证据**：
  - `src/DeskBox/Controls/WidgetContents/GlanceWidgetContent.xaml.cs:75` — ctor 内 `_viewModel.PropertyChanged += ViewModel_PropertyChanged;`；**全文件无 `-=`**（全目录 grep 只命中 `:75` 一处）。
  - `src/DeskBox/Controls/WidgetContents/WeatherWidgetContent.xaml.cs:38` — `_viewModel.PropertyChanged += ViewModel_PropertyChanged;`；**全文件无 `-=`**（`WeatherWidgetContentAdapter.cs:142` 的 `-=` 解的是适配器自己的处理器，与内容层这一对无关）。
- **影响**：VM 生命周期长于内容视图时（适配器 `Dispose` 只解自己的订阅，内容层这一对留在 VM 的事件表里），VM 会持有已废弃的 `UserControl` 引用直到 VM 自身被 GC。因为 `WidgetContentAdapterBase` 注释（`:43-49`）明确"故意保留 materialized view 引用"，实际泄漏窗口被压缩，属"资源滞留"而非"无限增长"。
- **修复风险**：低。给两个内容类加 `Unloaded` 里 `-=`（注意 `Loaded` 里要幂等重订，参照 `TodoWidgetContent.xaml.cs:167-203` 的既有范式），或实现 `IDisposable` 并在适配器 `Dispose(bool)` 里调用。

#### R20-S6-14 剪切态无剪贴板失效钩子（纯视觉陈旧）

- **状态**：**复核确认（延续 R19-S6-06），级别由 P2 降为 P3**
- **证据**：
  - `FileSurfaceContent.xaml.cs:6155-6165`（`ApplyCutState`）：只按 `_cutClipboardPaths` 给 `item.IsCut` 赋值，**从不查询真实剪贴板**。
  - `:5889-5890`：`_cutClipboardPaths = cut ? paths : [];` 只在用户主动 Cut/Copy 时更新。
  - **全仓无 `Clipboard.ContentChanged` 订阅于 File 表面**（grep 仅命中 `IQuickCaptureClipboardReader.cs:38-39` 的接口转发、`QuickCaptureWidgetViewModel.Operations.cs` 的 QuickCapture 用途）。
  - 已新增的缓解：`:707-745` `ReconcileCutStateAfterItemsChanged` + `Models/FileCutStatePolicy.cs`（`RemoveDepartedPaths`）+ `:753-769` `QueueCutStateReconciliation` 合并派发（注释引 2026-09-17 hang dump，属正当性能修复）。
- **为何降级**：`PasteFromClipboardAsync`（`:5899-5912`）→ `PasteDataPackageAsync`（`:5914-5942`）读的是**真实剪贴板**（`clipboard.RequestedOperation.HasFlag(DataPackageOperation.Move)` + `ShellClipboardHelper.TryGetFileDropList(out paths, out shellCut)`），**不依赖 `_cutClipboardPaths`**。所以陈旧状态**只影响视觉暗化**，不会误移动文件。另确认 `CaptureTransientState`（`:533-542`）/`RestoreTransientState`（`:544-559`）是会话内瞬态（`FileWidgetTransientState` 不落盘），不会跨重启残留。
- **残余影响**：用户在资源管理器里复制了别的文件后，DeskBox 里那批旧"已剪切"条目仍然半透明——直到成员切换或路径离场。
- **修复风险**：低。复用现成机制：`IQuickCaptureClipboardReader`（`Clipboard.ContentChanged +=/-=`）已在仓内，抽成通用 `IClipboardChangeNotifier` 注入 File 表面即可；或在 `OnActivated()` 里对 `_cutClipboardPaths` 做一次真实剪贴板比对。

#### R20-S6-15 `Math.Clamp(availableWidth, 80, contentWidth)` 上下界可倒置

- **状态**：**复核确认（延续 R19-S6-11，与 R18-S7-03 同型）**
- **证据**：`FileSurfaceContent.xaml.cs:2212-2222`
  ```csharp
  double contentWidth = Math.Max(60, host.ActualWidth - hostPaddingHorizontal);   // ≥ 60
  double availableWidth = Math.Max(60, contentWidth - offsetX - 8);               // ≥ 60
  width = ViewModel.IsListMode
      ? Math.Clamp(availableWidth, 80, contentWidth)                              // min=80, max=contentWidth
      : Math.Clamp(target.ActualWidth + ..., 60, availableWidth);                  // min=60, max=availableWidth
  ```
- **失效机制**：`contentWidth ∈ [60, 80)` 时 `min(80) > max(contentWidth)` → `Math.Clamp` 抛 `ArgumentException`（"min must be less than or equal to max"）。可达时机：窗口 reveal/折叠动画中 `host.ActualWidth` 尚未布局完成、或极窄成员宽度。
- **对照**：`FileSurfaceContent.StackPopoverRename.cs:230-237` 的同型代码是对的（`availableWidth = Math.Max(60, ...)`，`Math.Clamp(x, 60, Math.Min(hostWidth, availableWidth))`，下界 60 与上界下界一致）。**R19 已排除"31 处 Math.Clamp 仅 1 处隐患"，本轮复核仍只有这一处**。
- **修复风险**：极低。改成 `Math.Clamp(availableWidth, Math.Min(80, contentWidth), contentWidth)`。

#### R20-S6-16 Todo 步骤写路径丢弃 `SaveAsync()` 返回值

- **证据**：`src/DeskBox/ViewModels/TodoWidgetViewModel.DetailAndAttachments.cs` 中 `FinalizeDetailAsync:144`、`AddStepAsync:175`、`SetStepCompletedAsync:191`、`UpdateStepTextAsync:207`、`DeleteStepAsync:229` 全部 `await SaveAsync();` **丢弃返回值**。而 `SaveAsync`（`FilteringAndAppearance.cs:84-117`）在失败时 `return false` 并触发 `SaveFailed` 事件，不抛异常。
- **对照**：同文件 `UpdateNotesAsync:233-267` 已正确检查返回值并回滚（这是 R19-S6-02 修复的产物）。
- **影响**：步骤的新增/勾选/改文本/删除在保存失败时**内存已改、磁盘未改、UI 无提示**（内容层 `SaveFailed` 处理器是否会弹提示需看 `TodoWidgetContent.xaml.cs:167-203` 的订阅——本轮未读到该处理器体，标注**待确认**）。下次重启后步骤回退，用户会认为"勾了又变回没勾"。
- **置信度**：中（丢弃返回值是确定的；用户可见程度取决于 `SaveFailed` 处理器）。
- **修复风险**：低。照抄 `UpdateNotesAsync` 的回滚范式，或在内容层统一由 `SaveFailed` 弹 `T("Common.OperationFailedRetry")`。

#### R20-S6-17 附件名回退硬编码英文 `"Attachment"`

- **状态**：**复核确认（延续 R19-S6-07）**
- **证据**：`TodoWidgetContent.DragDrop.cs:995` — `return string.IsNullOrWhiteSpace(title) ? "Attachment" : title;`
- **影响**：13 语言环境下，无标题附件的显示名为英文。违反 AGENTS.md 的本地化一致性约定。
- **修复风险**：极低（加一个 `Widget.Attachment` 资源键 × 13 文件）。

#### R20-S6-18 `WidgetContentAdapterBase.ReleaseView()` 死代码

- **状态**：**复核确认（延续 R19-S6-12）**
- **证据**：`WidgetContentAdapterBase.cs:86-89` `protected void ReleaseView() { _view = null; }`；全目录适配器无一处调用。
- **影响**：与同文件 `:43-49` 的注释"Dispose 故意保留 materialized view 引用"直接冲突——存在一个能破坏该不变式的受保护方法却无人使用，后续维护者容易误用。
- **修复风险**：极低（删除，或加 `[Obsolete]` 说明为何不可用）。

#### R20-S6-19 `SpacePreviewBroker` 为 `static readonly`，与类注释的生命周期描述矛盾

- **状态**：**复核确认（延续 R19-S6-13）**
- **证据**：`FileSurfaceContent.xaml.cs:40` — `private static readonly SpacePreviewBroker s_spacePreviewService = ...`（每 widget 实例共享同一个 broker，而非随实例创建/销毁）。
- **影响**：静态单例意味着"某个 widget 的预览状态"可能被另一个 widget 观察到；且静态实例永不释放（进程级）。需确认 `SpacePreviewBroker` 内部是否按 widget 分区（本轮未读该类，标注**待确认**）。
- **修复风险**：中（改实例字段需确认跨 widget 共享是否为刻意设计——若 `SpacePreviewBroker` 内部有 per-widget 字典则当前写法无害，仅注释需修正）。

---

## 3. 观察项（不立案，但值得记录）

| # | 观察 | 位置 | 说明 |
|---|---|---|---|
| O-1 | `StackPopover.cs:2317` 两条语句挤在同一行 | `FileSurfaceContent.StackPopover.cs:2317` | `ResetBoxSelectionState();        if (_stackPopoverHostWindow is { } releasingHost)`，纯格式问题，建议随下次改动顺手拆行 |
| O-2 | `TodoWidgetContent` 完全没有 `Dispose` / `IDisposable` | `TodoWidgetContent.xaml.cs`（全文件） | 最后一次 flush 挂在 `Unloaded` 的 fire-and-forget（`:223`）；`_notesAutosaveTimer.Tick` 只 `+=`（`DetailNotesAndSteps.cs:24`）从不 `-=`。因为控件随视觉树回收，不构成泄漏，但"无显式收尾点"是 flush 契约缺失的一部分 |
| O-3 | `WidgetContentFactory.CreateContentProviders()` 不含 QuickCapture / File | `WidgetContentFactory.cs:285-300` | 二者走 `ContentWidgetWindowFactory` 的专用工厂委托（`:40-41`、`:72-73`），`CanCreateContentWindow` 已正确分流（`:36-44`），**不是缺陷**；但 `GetFeatureWidgetEntryDescriptors()`（`:239-247`）会返回 QuickCapture，若有调用方拿它去 `CreateDetachedContent` 会抛 `NotSupportedException`。当前无此调用方 |
| O-4 | `WidgetShellContentHost` 的两张 `ConditionalWeakTable` 不是泄漏 | `WidgetShellContentHost.cs:18-23` | `_disposedContents` / `_appliedAppearances` 都是弱表，随 key 回收。**列入已排除** |
| O-5 | `PrepareForDetailSelectionChangeAsync` 与 `SynchronizeDetailNotes` 的 flush 策略不一致 | `TodoWidgetContent.DetailNotesAndSteps.cs:327-336` vs `:348-370` | 前者 `await SaveActiveNotesAsync(...)`（正确）；后者 `_ = SaveActiveNotesAsync(...)` 后**立即** `_notesEditingItemId = null`（`:364`），保存完成时 `:284` 的 `string.Equals(_notesEditingItemId, itemId)` 已必假 → 成功也不会 `EndNotesEditing()`，失败也不会显示横幅。属"fire-and-forget 的副作用被后续状态清空抵消" |
| O-6 | `StackPopover` 的 `CompositionTarget.Rendering` 揭示动画需连续 2 帧 | `FileSurfaceContent.StackPopover.cs:747-768` | 取消路径 `CancelStackPopoverReveal`（`:824-833`）覆盖完整；`DisposeStackPopoverLifecycle`（`:96-100`）→ `CloseStackPopover(releaseImmediately: true)` → `CancelStackPopoverReveal()`，无泄漏。**列入已排除** |
| O-7 | 弹层外观刷新用 `HashCode` 签名跳过 | `FileSurfaceContent.StackPopover.cs:1861`、`:1889-1893` | 笔刷全部走 `SharedBrushCache.GetOrCreate`（非每调用新建），符合 R18-S7-02 的收敛决定。**列入已排除** |
| O-8 | `_stackPopoverShowGeneration` 的 generation 校验覆盖完整 | `FileSurfaceContent.StackPopover.cs:511-518`、`:1984` | 每次 `CloseStackPopover` 自增（`:1984`），`ShowStackPopoverCore` 入口校验。R20-S6-03 的丢弃**不是** generation 竞态，而是 `_stackPopoverPopupOpen` 未同步清除，两者需分开修 |
| O-9 | `QuickCapture` 的 `_pendingDetailAttachments` 持原始路径不复制 | `QuickCaptureSurfaceContent.xaml.cs:1905-1927`（`ForceManagedCopy: false`） | 因此 `ClearDetailForViewChange`（`:3536`）清空列表**不会泄漏暂存文件**。曾疑为"临时文件泄漏"，**已排除** |
| O-10 | `SwitchViewAsync` 的"保存失败则回弹分段控件"范式 | `QuickCaptureSurfaceContent.xaml.cs:3493-3512` | `await FlushPendingDetailSaveAsync()` → 若 `_detailHasUnsavedChanges` 仍真则 `UpdateSelectedViewVisual()` 回弹并 return。这是**正确范式**，建议 Todo 的 `SynchronizeDetailNotes` 照抄 |
| O-11 | `OpenDetailAfterSavingAsync` 保存失败时静默不打开 | `QuickCaptureSurfaceContent.xaml.cs:1329-1335` | `if (_detailHasUnsavedChanges) return;` 无额外提示；但 `SaveDetailAsync` 的 catch 已 `RaiseFeedback(T("Common.OperationFailedRetry"))`（`:1559-1566`，reason `quick-detail-save-error`），用户有反馈。**可接受** |
| O-12 | `TodoWidgetContentAdapter.RefreshAsync()` 实为重新 `Initialize` | `TodoWidgetContentAdapter.cs:80-83` | `RefreshAsync() => ViewModel.InitializeAsync()`。语义可疑但未观察到后果；若 `InitializeAsync` 非幂等则为缺陷，**待确认** |

---

## 4. 契约与架构隐患

### 4.1 C-1′ 复核：异步副作用挂在同步生命周期契约上——本轮定位到具体可改点

R19 的跨段共性 C-1′ 在本段的表现，本轮可以精确到**三个签名**：

| 契约 | 声明 | 问题 |
|---|---|---|
| `IWidgetContent.OnDeactivated()` | `void`（`IWidgetContent.cs`） | QuickCapture 用 `internal async void OnDeactivated()` 实现它（`QuickCaptureSurfaceContent.xaml.cs:514-518`），flush 变成不可等待的侧效应 |
| `IWidgetContent.OnWindowVisibilityChanged(bool)` | `void`（默认实现） | 同上（`:520-529`）。宿主 `WidgetShellContentHost.cs:202`/`:360` 是同步调用点 |
| `IWidgetGroupContentCacheable.PrepareForReuse()` | **`void`，且带空默认实现**（`IWidgetContent.cs:80`） | 这是**唯一**为"缓存出组"设计的钩子。File 适配器覆写并在其中同步落盘（`FileWidgetContentAdapter.cs:224-227` → `FileSurfaceContent.xaml.cs:456 PersistSurfaceReorder()`）；**QuickCapture / Todo 未覆写，吃空默认**。即使覆写，`void` 也无法 await 异步落盘 |
| `IWidgetContent` 本身 | **无 `Dispose`、无 flush、无异步停用** | `WidgetShellContentHost.DisposeContent`（`:343-389`）全程同步，无任何 await 点 |

**结论**：C-1′ 不是"某几处忘了 await"，而是**接口层没有提供任何可等待的收尾点**。三个可选修法：

1. **改 `IWidgetGroupContentCacheable.PrepareForReuse()` → `Task PrepareForReuseAsync(CancellationToken)`**（推荐）。宿主 `PrepareContentAsync`（`WidgetShellContentHost.cs:121-128`）已经是 async，改一行 `await` 即可；波及 3 个适配器 + 4 个实现点。这是唯一能让"缓存出组"真正 flush 的路径，且不动 `IWidgetContent` 主体契约。
2. 给 `IWidgetContent` 加 `ValueTask FlushAsync(CancellationToken)` 默认空实现，宿主在 `DisposeContent`（同步）里**不能** await，只能 `.GetAwaiter().GetResult()`（有死锁风险）或改为 `DisposeContentAsync`（波及全部调用点，含 `ContentWidgetWindow` 关闭路径）。
3. 浅修：在 `OnWindowVisibilityChanged(false)` 里继续 fire-and-forget + 在进程退出钩子（`App` 的 `UnhandledException`/托盘退出路径）加一次全局 flush 等待。**治不住崩溃/强杀**，且与 AGENTS.md 的"根因 vs 浅修"条款冲突。

按 AGENTS.md「当根因需要更深修复时，停下来呈现权衡让用户决策」的要求，**此项应作为决策项上报，不应由实施者自行选择浅修**。

### 4.2 缓存复用路径上 `Dispose` 永不可达——所有"靠 Dispose 收尾"的清理都是死代码

`WidgetShellContentHost.CompleteTransition`（`:391-432`）：

```
outgoingContent.OnWindowVisibilityChanged(false)
  → TryRetainContent(outgoingContent)     // _retainContent 委托，被缓存则 true
      → true:  return                       // ← 永不 DisposeContentOnce
      → false: DisposeContentOnce(...)
```

`DisposeContentOnce`（`:516-533`）还有一道 `content is IDisposable` 过滤——而 `IWidgetContent` 接口本身**不要求** `IDisposable`（只有 `IWidgetGroupContentCacheable : IDisposable` 要求）。

**推论**：对任何被缓存复用的成员（QuickCapture / Todo / File 都实现 `IWidgetGroupContentCacheable`），`Dispose()` 只在**真正销毁**（成员被删除、kind 切换、窗口关闭、应用退出）时发生，组内切换**永不**触发。因此凡是"写在 Dispose 里的 flush/退订/落盘"在组内切换场景下都是死路径。这与 §4.1 是同一条根因的两面。

### 4.3 StackPopover 子系统结构（R19 盲区，本轮首次给出）

`FileSurfaceContent.StackPopover.cs`（3208 行）+ `FileSurfaceContent.StackPopoverRename.cs`（457 行）+ `Views/StackPopoverHostWindow.cs`（371 行）构成三层：

| 层 | 职责 | 关键方法（行号） |
|---|---|---|
| 内容层 | 状态机、成员投影、拖放重排、外观 | `ToggleStackPopover:422` / `QueueStackPopoverShow:454` / `ShowStackPopoverCore:507` / `CompleteStackPopoverReveal:784` / `CloseStackPopover:1982` / `HideStackPopoverForReuse:2022` / `ReleaseStackPopover:2201` |
| 重命名层 | 弹层内条目重命名 + 标题重命名 | `StartStackPopoverItemRenameAsync:55` / `CommitStackPopoverItemRenameAsync:309` / `BeginStackPopoverTitleRename:1391` / `CommitStackPopoverTitleRename:1597` |
| 宿主层 | 独立顶层窗口（替代旧 XAML Popup） | `PrepareForShow:186` / `RevealPrepared:207` / `HidePopover:247` / `Destroy:306` |

**构造/释放对称性结论**：`ReleaseStackPopover()`（`:2201-2367`）对 12 个事件（`StackPopoverTitle_DoubleTapped`、编辑器 3 个、`StackPopoverTitleEditorWindow_Closed`、view 的 `Loaded/ItemClick/ContainerContentChanging/DragStarting/DropCompleted/DragOver/DragLeave/Drop/DoubleTapped/KeyDown/RightTapped/SelectionChanged/CharacterReceived`）+ 4 个 `RemoveHandler`（selection host）+ 3 个 surface 拖放事件 + content 的 `PointerPressed` 全部解绑，**无遗漏**。唯一漏项是交互租约（R20-S6-10）。

**宿主层设计意图（值得保留的注释）**：`StackPopoverHostWindow.cs:16-23` 明确记录"unconstrained XAML Popup 的顶层 hwnd island 每次开关都泄漏原生内存（已验证：constrained popup 回到基线，unconstrained 永不回）"，因此改为"每 surface 一个顶层窗口 + 隐藏时停屏外 + 内容树保持 realize"。`:137-138` 记录"停放而非 cloaking：cloaked 窗口停止呈现帧，会闪上一叠的陈旧帧"。这些是**已付学费的设计约束**，任何后续改动不应回退到 XAML Popup。

### 4.4 已排除候选（附推翻依据）

| # | 候选 | 推翻依据 |
|---|---|---|
| E-1 | `WidgetShellContentHost` 的 `_disposedContents` / `_appliedAppearances` 是泄漏 | 两者都是 `ConditionalWeakTable`（`WidgetShellContentHost.cs:18-23`），随 key 回收 |
| E-2 | `StackPopoverHostWindow` 的 `Activated += lambda`（`:140-147`）未解绑是泄漏 | lambda 捕获 `this`（窗口自身），随窗口回收；`Destroy()` 后 `_closed` 守卫使回调变空操作 |
| E-3 | `ShowStackPopoverCore` 的复用分支会造成重复订阅 | `ReleaseStackPopover()` 已完整解绑（见 §4.3），复用分支 `:575-578` 不新增订阅，事件绑定在 `:586-649` 内是幂等赋值 |
| E-4 | `StackPopover` 揭示动画 `CompositionTarget.Rendering` 泄漏 | `CancelStackPopoverReveal`（`:824-833`）覆盖全部取消入口：`QueueStackPopoverShow:456`、`ShowStackPopover:501`、`ShowStackPopoverHost:745/751`、`CompleteStackPopoverReveal:791/795`、`CloseStackPopover:1985`、`ReleaseStackPopover:2216` |
| E-5 | `UpdateStackPopoverAppearance` 每帧新建笔刷 | 全部走 `SharedBrushCache.GetOrCreate`（`:1801-1947`），且用 `HashCode` 签名跳过无变化刷新（`:1889-1893`） |
| E-6 | QuickCapture 切换视图会丢弃草稿 | `SwitchViewAsync`（`:3493-3512`）先 `await FlushPendingDetailSaveAsync()`，失败则回弹分段控件并 return，`ClearDetailForViewChange`（`:3521`）只在保存成功后可达 |
| E-7 | QuickCapture 点击列表项会丢弃在编辑的草稿 | `ItemsList_ItemClick`（`:1202-1228`）→ `OpenDetailAfterSavingAsync`（`:1329-1335`）先 flush，未保存成功则不切换 |
| E-8 | `_pendingDetailAttachments` 清空会泄漏暂存文件 | 暂存项是 `DroppedFilePath(ForceManagedCopy: false)`（`:1905-1910`），持原始路径，复制发生在 `AddItemWithAttachmentsAsync` 内部；清列表不产生孤儿文件 |
| E-9 | `WidgetContentFactory.CreateContentProviders()` 漏注册 QuickCapture/File 会导致创建失败 | `ContentWidgetWindowFactory.CanCreateContentWindow`（`:36-44`）与 `CreateContentWindowPlan`（`:70-78`）已为这两个 kind 分流到专用工厂委托 |
| E-10 | `CreateContentWindowPlan` 内容不匹配时会泄漏 content | `:80-86` 已 `(content as IDisposable)?.Dispose()` 后再抛 |
| E-11 | `FileSurfaceContent.Dispose()` 缺少 `_isReadyForReuse = false` 之外的清理 | `:6351-6395` 是最完整模板：先 `PersistSurfaceReorder()`（同步落盘）再拆订阅再 `Cancel/Dispose` CTS 再 `ViewModel.Dispose()`，顺序正确（**R19 的 E10 结论本轮复核成立**） |
| E-12 | `StackPopoverItemRenameEditor_KeyDown/LostFocus` 的 `async void` 会逃逸 | 两者内部调用的 `CommitStackPopoverItemRenameAsync`（`:309-359`）自带 try/catch + `finally`，异常不外泄 |
| E-13 | `StackPopoverItems_Drop` 不置 `Handled` 会重复处理 | `:2710-2716` 是有意让事件冒泡到 `StackSurface_Drop`，且 `:2702` 已先 `e.AcceptedOperation = DataPackageOperation.None` 防止误接收 |
| E-14 | `BeginWidgetInteraction`/`EndWidgetInteraction` 的 reason 字符串不对称 = 租约漏配 | `WidgetSessionManager.EndInteraction`（`:123-155`）只做计数递减，`reason` 仅用于日志/状态文本，不参与配对（详见 R20-S6-10 的"附带更正"） |
| E-15 | `_stackPopoverShowGeneration` 存在竞态导致打开丢失 | generation 校验完整（`:511-518` + `:1984` 自增）；R20-S6-03 的根因是 `_stackPopoverPopupOpen` 未同步清除，与 generation 无关 |
| E-16 | Todo 笔记保存失败静默（R19-S6-02）仍存在 | **已修复**：`TodoWidgetViewModel.FilteringAndAppearance.cs:76` `SaveFailed` 事件 + `:84-117` 返回 bool + `DetailAndAttachments.cs:233-267` 失败回滚 + `TodoWidgetContent.DetailNotesAndSteps.cs:291` 失败横幅 `DetailNotesSaveFailure.Visibility = Visible` + `:187` 重试按钮 |

---

## 5. 统计

### 5.1 立案分布

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 1 | R20-S6-01 |
| P2 | 6 | R20-S6-02 … R20-S6-07 |
| P3 | 12 | R20-S6-08 … R20-S6-19 |
| **合计** | **19** | |

### 5.2 与 R19 的对应关系

| R19 编号 | R19 级别 | R20 处理 | R20 编号 |
|---|---|---|---|
| R19-S6-01 无 Dispose 期 flush 契约 | P2 | 复核确认 + 根因定位 | R20-S6-02（P2） |
| R19-S6-02 笔记保存静默失败 | P2 | **已修复**（排除） | E-16 |
| R19-S6-03 保存闸门无取消/超时 | P2 | 复核确认 | R20-S6-06（P2） |
| R19-S6-04 缩略图 `async void` 逃逸 | P2 | 复核确认 + **升级** | R20-S6-01（**P1**） |
| R19-S6-05 原始异常文本 | P2 | 复核确认 | R20-S6-05（P2） |
| R19-S6-06 剪切态从不失效 | P2 | 复核确认 + **降级** | R20-S6-14（**P3**） |
| R19-S6-07 硬编码 `"Attachment"` | P3 | 复核确认 | R20-S6-17 |
| R19-S6-08 两个拖放 `async void` 只有 finally | P3 | 复核确认（同类并入） | R20-S6-01 的证据链覆盖同型；无独立编号 |
| R19-S6-09 `.Token` after Dispose | P3 | 复核确认 | R20-S6-12 |
| R19-S6-10 `PropertyChanged` 不退订 | P3 | 复核确认 | R20-S6-13 |
| R19-S6-11 `Math.Clamp` 上下界倒置 | P3 | 复核确认 | R20-S6-15 |
| R19-S6-12 `ReleaseView()` 死代码 | P3 | 复核确认 | R20-S6-18 |
| R19-S6-13 `SpacePreviewBroker` static | P3 | 复核确认 | R20-S6-19 |
| R19-S6-14 catch 后只记日志 | P3 | 复核确认（多处仍存在，作为 §3 观察项） | — |
| — | — | **新增** | R20-S6-03、-04、-07、-08、-10、-11、-16 |

- **复核确认 13 条**，其中 **升级 1 条**（P2→P1）、**降级 1 条**（P2→P3）、**已修复 1 条**。
- **新增 7 条**，全部集中在 R19 未读的弹层子系统（-03/-04/-07/-10/-11）与 Todo 写路径（-08/-16）。

### 5.3 缺陷密度

| 指标 | 值 |
|---|---|
| 立案 / 千行 | 19 / 42.0 ≈ **0.45 条/千行**（R19：14 / 42.0 ≈ 0.33） |
| 弹层子系统（3 文件 4,036 行） | 6 条（R20-S6-03、-04、-07、-09、-10、-11）≈ 1.49 条/千行 |
| Todo 内容层（15 partial 约 5,900 行） | 3 条（-08、-16、-17）≈ 0.51 条/千行 |
| QuickCapture（约 4,300 行） | 2 条（-01、-02 的主证据）≈ 0.47 条/千行 |
| File 其余（不含弹层） | 4 条（-05、-14、-15、-19）≈ 0.14 条/千行 |

**解读**：缺陷密度与"本轮首次深读"强相关——弹层子系统的密度是目录均值的 3.3 倍，且 6 条全部是新增。这说明 R19 的"未读区域"确实藏着缺陷，而非噪声。

---

## 6. 复核命令

以下命令均为**只读**，供下一轮复核使用（PowerShell，工作目录 `E:\DeskBox`）。

```powershell
# 6.1 行数口径（勿用 Measure-Object -Line，会漏空行）
Get-ChildItem -Recurse -File -Include *.cs,*.xaml 'src\DeskBox\Controls\WidgetContents' |
  ForEach-Object { [pscustomobject]@{ File=$_.Name; Lines=([System.IO.File]::ReadAllLines($_.FullName)).Count } } |
  Sort-Object Lines -Descending | Select-Object -First 10

# 6.2 R20-S6-01 缩略图三层无 catch（应命中 3 处 async void + try/finally）
Select-String -Path 'src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs' -Pattern 'QuickCaptureAttachmentPreview_(Loaded|DataContextChanged)'
Select-String -Path 'src\DeskBox\ViewModels\TodoAttachmentViewModel.cs' -Pattern 'EnsureThumbnailAsync' -Context 0,20

# 6.3 R20-S6-02 缓存复用钩子是否仍为 void 空默认
Select-String -Path 'src\DeskBox.Abstractions\Contracts\IWidgetContent.cs' -Pattern 'PrepareForReuse'
Get-ChildItem -Recurse -File -Include *.cs 'src\DeskBox\Controls\WidgetContents' |
  Select-String -Pattern 'PrepareForReuse'

# 6.4 R20-S6-03/-09/-10 弹层状态机
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.StackPopover.cs' -Pattern '_stackPopoverPopupClosing'
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.StackPopover.cs' -Pattern '_stackPopoverCloseButtonInteractionLeased|surface-stack-popover-close-button'

# 6.5 R20-S6-04 宿主窗口存活信号
Select-String -Path 'src\DeskBox\Views\StackPopoverHostWindow.cs' -Pattern '_closed\s*=|Closed \+=|Window\.Closed'

# 6.6 R20-S6-05 原始异常文本是否仍直呈用户（区分 ShowFeedback/RaiseFeedback 与 App.Log）
Get-ChildItem -Recurse -File -Include *.cs 'src\DeskBox\Controls\WidgetContents' |
  Select-String -Pattern 'ShowFeedback|RaiseFeedback' -Context 0,3 |
  Select-String -Pattern 'ex\.Message'

# 6.7 R20-S6-06 保存闸门
Select-String -Path 'src\DeskBox\Controls\WidgetContents\TodoWidgetContent.DetailNotesAndSteps.cs' -Pattern '_notesSaveGate'
Select-String -Path 'src\DeskBox\Controls\WidgetContents\QuickCaptureSurfaceContent.xaml.cs' -Pattern '_detailSaveGate'

# 6.8 R20-S6-07 隐藏路径是否归还前台
Select-String -Path 'src\DeskBox\Views\StackPopoverHostWindow.cs' -Pattern 'HidePopover' -Context 0,14
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.StackPopover.cs' -Pattern 'Activate\(\)|Focus\('

# 6.9 R20-S6-14 剪贴板失效钩子是否存在
Get-ChildItem -Recurse -File -Include *.cs 'src\DeskBox' | Select-String -Pattern 'Clipboard\.ContentChanged'

# 6.10 R20-S6-15 Math.Clamp 上下界
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs' -Pattern 'Math\.Clamp' -Context 2,1

# 6.11 R20-S6-16 Todo 写路径丢弃返回值
Select-String -Path 'src\DeskBox\ViewModels\TodoWidgetViewModel.DetailAndAttachments.cs' -Pattern 'await SaveAsync\(\)'

# 6.12 全量 async void 清单（回归护栏）
Get-ChildItem -Recurse -File -Include *.cs 'src\DeskBox\Controls\WidgetContents' |
  ForEach-Object { $c=(Select-String -Path $_.FullName -Pattern 'async void' -AllMatches).Count; if($c -gt 0){ '{0,-52} {1}' -f $_.Name,$c } }
```

---

## 7. 自评

### 7.1 本轮改进

1. **补齐了 R19 明确标注的最大盲区**（`StackPopover.cs` 3208 行 + 其重命名 partial + 其宿主窗口），并因此产出 6 条新增立案。这是本轮 S6 段的主要增量。
2. **对 6 条 R19 P2 全部给出"现状 + 级别变化 + 修复风险"**，而非重复描述：1 条判定已修复（并给出 E-16 推翻依据）、1 条升级 P1（给出三层无 catch 的完整证据链）、1 条降级 P3（给出"粘贴读真实剪贴板"的推翻依据）、3 条维持 P2 并补充根因与成本评估。
3. **把 flush 契约从"现象"推进到"可改点"**：定位到 `IWidgetGroupContentCacheable.PrepareForReuse()` 的 `void` 空默认，并给出三个修法及其波及面。这直接回应了 R19 总报告 §5 的 C-1′ 结论。
4. **避免了至少 4 个假阳性**：QuickCapture 视图切换丢草稿（E-6）、点击列表项丢草稿（E-7）、附件暂存文件泄漏（E-8）、弹层重命名 `async void` 逃逸（E-12）——都是在读完整条链后被推翻，已写入 §4.4。

### 7.2 局限与不确定性

| 项 | 说明 |
|---|---|
| **需实机确认 2 项** | ①R20-S6-01 上游是否真会抛（用被独占锁定的图片作附件）；②R20-S6-04 Alt+F4 是否能关闭 `WS_EX_TOOLWINDOW` 无 caption 窗口。两项均已标注置信度并给出验证方法 |
| **待确认 3 项** | ①`SaveFailed` 在内容层是否有可见提示（`TodoWidgetContent.xaml.cs:167-203` 的处理器体未读）→ 影响 R20-S6-16 的级别；②`SpacePreviewBroker` 内部是否按 widget 分区 → 影响 R20-S6-19 的级别；③`TodoWidgetContentAdapter.RefreshAsync()` 重新 `Initialize` 是否幂等（O-12） |
| **未覆盖** | 见 §1.4：Todo 六个 partial 未逐行、`ItemVisuals`/`SelectionAndMenus` 各约 2,000-2,800 行未逐行、全部 `.xaml` 的 `GoToState` 交叉校验、12 个 `*Aot*Smoke.cs`、13 语言 JSON 键一致性 |
| **静态审查的固有边界** | 本报告无法证明"某条路径在运行时不可达"。所有"可达路径"均基于代码分支与调用点的静态推演，标注了置信度；凡标注"中"的条目建议实机确认后再定级 |
| **未读的架构文档** | `docs/architecture/[重要勿删]widget_zorder_lifecycle.md`、`current_architecture.md` 未读，故弹层的 z-order 断言（`RevealPrepared` 的 TOPMOST 重挂、`SuppressRaisedGroupReassertBriefly`）只按代码注释采信，未与设计文档交叉验证 |

### 7.3 对下一轮（R21）S6 的建议

1. **优先补 §1.4 的 5 个未覆盖区域**，特别是 Todo 的 `Menus.cs`/`EditingAndUndo.cs`（写路径 + 撤销栈，与 R20-S6-08/-16 同域，很可能有同型缺陷）。
2. **实机验证 R20-S6-01 与 R20-S6-04**，两项都是一次操作即可定级。
3. **把 R20-S6-02 作为决策项提交用户**，不要在下游审查里反复重述——它是接口层决策，不是缺陷清单里的可独立修复项。
4. **对弹层子系统做一次专门的"关闭路径矩阵"审查**：`CloseStackPopover` 的 5 条分支 × 4 种在飞交互 × 3 种关闭原因（Esc/外点/关闭按钮），本轮只覆盖了其中 7 个组合。
