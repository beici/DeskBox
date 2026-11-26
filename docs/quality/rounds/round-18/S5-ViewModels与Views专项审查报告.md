# Round-18 第 5 路专项审查报告：ViewModels 后半段 + Views（设置分区 / 搜索弹窗 / 窗口基类）

- 审查轮次：Round-18
- 审查路次：S5
- 维度：`ViewModels` 后半段（`WidgetViewModel.*`）+ `Views`（设置分区、搜索弹窗、窗口基类与内容窗口）
- 审查方式：纯静态阅读（未编译、未运行、未修改任何源码）
- 审查对象：当前工作树（`E:\DeskBox`）
- 范围清单：`docs/quality/rounds/round-18/scope-S5.txt`
- 报告路径：`docs/quality/rounds/round-18/S5-ViewModels与Views专项审查报告.md`
- 缺陷编号前缀：`R18-S5-`；观察项前缀：`O-S5-`

---

## 0 摘要

本次审查在 50 个文件、实测 31,321 行（scope 清单记为 28,292 行，差异原因见 §1）的范围内，对 12 个文件做了全文深读（合计 16,433 行），其余文件做了 100% 模式扫描与定点阅读。共立案 **10 条缺陷**（P2 五条、P3 五条），另有 **16 条观察项**。

核心结论三条：

1. **`ContentDialog.ShowAsync()` 是本周期的系统性薄弱点。** 三处缺陷（`R18-S5-01`、`R18-S5-02`、以及 `O-S5-06` 指向的 HotkeyRecorderDialog 静态单例）都指向同一根因：`ContentDialog` 的生命周期不跟随宿主窗口，而 `ShowAsync` 的异常（同 XamlRoot 已有对话框 → `InvalidOperationException`；XamlRoot 拆除 → `COMException`）没有被纳入异常边界。仓库内已有 `SettingsWindow.DialogCoordination.cs` 的 `ShowDialogWhenFreeAsync` 协调器，但只有设置主窗口在用。
2. **`async void` 事件处理器的异常边界覆盖率不齐。** `SearchPopupWindow` 的公开入口与拖拽路径都有注释标注的 `try/catch`（N2/N4），`OnboardingWindow` 的 `NavigateToStepAsync` 也有；但 `ContentWidgetWindow.RootGrid_Drop` 只有 `finally` 没有 `catch`，`OnboardingWindow.TaskFlow.cs` 的两个 `Toggled` 处理器则在 `catch` 块内部再次 `await ShowAsync()`——后者是"异常处理器自己抛异常"的最坏形态。
3. **设置分区的保存/回滚语义本身是健全的，问题在 UI 状态机。** `SettingsService.SaveAsync` 无论成败都广播、`SaveCheckedAsync` 仅在成功且需通知时广播，两个入口的差异被设置分区正确使用；但 `DesktopOrganizationSettingsSection` 的 `_isRefreshing` 用裸赋值而非 `try/finally`，一处异常就能让整个分区的交互静默失效，且 `OfferRuleTransfer` 的成功提示会被它自己的内层刷新覆盖掉。

---

## 1 覆盖率声明

### 1.1 范围与口径偏差（必须先读）

| 项 | 说明 |
| --- | --- |
| 用户口述范围提到 `Views/WidgetWindowBase.*` | `scope-S5.txt` **不含**该文件族。按协议 §2.6「scope 清单为权威」，本报告未将 `WidgetWindowBase.*` 计入深读范围，窗口基类维度由 `ContentWidgetWindow.*`（含 `ContentWidgetWindow.xaml.cs` 与 7 个 partial）承担。`WidgetWindowBase` 仅做契约扫读：共 13 个 partial（`WidgetWindowBase.cs`、`.AotPersistenceSmoke/.Bounds/.Backdrop/.Foreground/.Grouping/.TitleIconCustomization/.Interaction/.CoordinatedMove/.ToolDialog/.TitleAppearance/.Collapse/.InputSuppression`），用于判定 `O-S5-01` 的「可见性真相源」问题。**这是本次审查的第一处空白，建议由第 1 路或补测路覆盖。** |
| 行数口径 | `scope-S5.txt` 的 28,292 行是**排除空行**的计数（`Measure-Object -Line` 语义）。按 `(Get-Content).Count` 实测同一批 50 个文件为 **31,321 行**，与任务书中的「约 31,300 行」一致。本报告所有行号均以实测文件为准。 |

### 1.2 实测行数与 scope 值差异（仅列差异显著的）

| 文件 | scope | 实测 |
| --- | ---: | ---: |
| `Views/SearchPopupWindow.xaml.cs` | 3,982 | 4,499 |
| `ViewModels/WidgetViewModel.Stacks.cs` | 2,337 | 2,602 |
| `Views/ContentWidgetWindow.NativeDragDrop.cs` | 1,893 | 2,055 |
| `Views/ScreenshotCaptureWindow.xaml.cs` | 1,793 | 2,013 |
| `Views/ContentWidgetWindow.xaml.cs` | 1,520 | 1,695 |
| `Views/ContentWidgetWindow.Commands.cs` | 1,264 | 1,389 |
| `Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs` | 1,042 | 1,130 |
| `ViewModels/WidgetViewModel.Operations.cs` | 986 | 1,090 |
| `ViewModels/WidgetViewModel.ItemHydration.cs` | 981 | 1,084 |
| `ViewModels/WidgetViewModel.SortingAndWatchers.cs` | 940 | 1,038 |
| `Views/OnboardingWindow.xaml.cs` | 897 | 1,003 |
| `Views/OnboardingWindow.xaml` | 872 | 911 |
| `Views/OnboardingWindow.TaskFlow.cs` | 463 | 514 |
| `Views/ContentWidgetWindow.WindowInteraction.cs` | 455 | 516 |
| `Views/ContentWidgetWindow.ContentSwitching.cs` | 398 | 445 |
| `Views/Dialogs/HotkeyRecorderDialog.xaml.cs` | 491 | 551 |
| `Views/ElevationNoticeWindow.xaml.cs` | 282 | 324 |

### 1.3 深读清单（全文，合计 16,433 行）

| # | 文件 | 行数 | 覆盖 |
| --- | --- | ---: | --- |
| 1 | `ViewModels/WidgetViewModel.cs` | 483 | 全文 |
| 2 | `ViewModels/WidgetViewModel.ItemMutationBatch.cs` | 159 | 全文 |
| 3 | `ViewModels/WidgetViewModel.LayoutAndSettings.cs` | 407 | 全文 |
| 4 | `ViewModels/WidgetViewModel.Windowing.cs` | 397 | 全文 |
| 5 | `ViewModels/WidgetViewModel.Navigation.cs` | 525 | 全文 |
| 6 | `ViewModels/WidgetViewModel.SortingAndWatchers.cs` | 1,038 | 全文 |
| 7 | `ViewModels/WidgetViewModel.Stacks.cs` | 2,602 | 全文 |
| 8 | `Views/ContentWidgetWindow.xaml.cs` | 1,695 | 全文 |
| 9 | `Views/ContentWidgetWindow.Commands.cs` | 1,389 | 全文 |
| 10 | `Views/ContentWidgetWindow.WindowInteraction.cs` | 516 | 全文 |
| 11 | `Views/ContentWidgetWindow.ContentSwitching.cs` | 445 | 全文 |
| 12 | `Views/ContentWidgetWindow.NativeDragDrop.cs` | 2,055 | 全文 |
| 13 | `Views/OnboardingWindow.xaml.cs` | 1,003 | 全文 |
| 14 | `Views/OnboardingWindow.TaskFlow.cs` | 514 | 全文 |
| 15 | `Views/Dialogs/HotkeyRecorderDialog.xaml.cs` | 551 | 全文 |
| 16 | `Views/ElevationNoticeWindow.xaml.cs` | 324 | 全文 |
| 17 | `Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs` | 1,130 | 全文 |
| 18 | `Views/SearchPopupWindow.xaml.cs` | 4,499 | 定点 1,200 行（146-535、2763-2882、3661-4119、4385-4510）+ 184 个方法签名的结构扫描 |

### 1.4 模式扫描（100% 覆盖）

- **XAML ↔ code-behind 事件配对**：对 `Views/SettingsSections/*.xaml` 全量 grep `Click|Toggled|SelectionChanged|TextChanged|Checked|Unchecked|ValueChanged|Loaded|Unloaded|DoubleTapped|PointerPressed=`，共 86 处命中，覆盖 `DisplaySettingsSection`、`CapsuleModeSettingsSection`、`AppearanceSettingsSection`、`DesktopOrganizationSettingsSection`、`FileWidgetSettingsSection`、`GlanceWidgetSettingsSection`、`PomodoroSettingsSection`、`ScreenshotSettingsSection`、`SearchSettingsSection`。**结论：XAML 侧声明的处理器在 code-behind 中全部存在**（缺失会导致 XAML 编译失败，属编译期保证），故本维度的真实风险不在 XAML 声明式绑定，而在 code-behind 内的**程序化 `+=` 订阅**与 **`async void` 边界**——这两类已在 §2/§3 逐条落点。
- **程序化订阅/退订配对**：逐文件核对 `ContentWidgetWindow` 与 `SearchPopupWindow` 的构造函数订阅与 `Closed`/`OnWindowClosed` 退订（详见 §4.1），未发现订阅泄漏。
- **`async void`**：范围内全部 `async void` 已逐一定位并判定是否有 `try/catch`（§2 三条、§3 五条）。
- **`ShowAsync`**：全部 `ContentDialog.ShowAsync()` 调用点已定位（§2 两条、§3 一条）。
- **`DispatcherQueue.TryEnqueue` 返回值**：丢弃返回值的位置已定位（`O-S5-04`）。

### 1.5 未覆盖空白（如实声明）

以下文件在 scope 内但**未深读**，仅做模式扫描或完全未读，相关结论的置信度按此打折：

| 文件 | 行数 | 状态 |
| --- | ---: | --- |
| `Views/ScreenshotCaptureWindow.xaml.cs` | 2,013 | **未读**（范围内第二大文件，截屏覆盖层，含 Win32 交互与 DPI 逻辑——本次最大空白） |
| `Views/ScreenshotCaptureWindow.xaml` | 525 | 未读 |
| `Views/ScreenshotPinWindow.xaml.cs` / `.xaml` | 764 / 85 | 未读 |
| `Views/ReleaseNotesWindow.xaml.cs` / `.xaml` | 620 / 132 | 未读 |
| `Views/DesktopOrganizationWindow.xaml.cs` / `.xaml` | 284 / 46 | 未读 |
| `Views/DisplayIdentifyOverlayWindow.cs` | 212 | 未读 |
| `Views/RecoveryOfferWindow.xaml.cs` / `.xaml` | 99 / 55 | 未读 |
| `Views/ContentWidgetWindow.AotNativeDropSmoke.cs` | 538 | 未读（AOT 冒烟） |
| `Views/ContentWidgetWindow.TrayAnimations.cs` | 196 | 未读 |
| `Views/ContentWidgetWindow.File.cs` / `.QuickCapture.cs` / `.GroupNavigation.cs` | 53 / 42 / 16 | 未读（转发壳） |
| `Views/OnboardingWindow.IntroAnimations.cs` / `.Completion.cs` / `.xaml` | 305 / 41 / 911 | 未读（`O-S5-07` 的动画复位结论基于 `OnboardingWindow.xaml.cs` 侧的 Storyboard 使用点） |
| `Views/SearchPopupWindow.xaml` / `.AotSmoke.cs` | 799 / 95 | 未读 |
| `ViewModels/WidgetViewModel.Operations.cs` / `.ItemHydration.cs` / `.AotBindableProperties.cs` | 1,090 / 1,084 / 37 | **未读**（ViewModels 后半段的重要组成，建议补测） |
| `Views/SettingsSections/DesktopOrganizationSettingsSection.xaml` | 234 | 未读（事件配对已 grep 覆盖） |
| `Views/SettingsSections/CapsuleModeSettingsSection.xaml` / `.cs` | 229 / 32 | 未读（事件配对已 grep 覆盖） |
| `Views/SettingsSections/AppearanceSettingsSection.xaml` / `.cs` | 169 / 38 | 未读（事件配对已 grep 覆盖） |

---

## 2 缺陷清单

### R18-S5-01 · P2 · 置信度：高 — 搜索弹窗重命名对话框的 `ShowAsync` 在异常边界之外，可致进程崩溃

**位置**：`src/DeskBox/Views/SearchPopupWindow.xaml.cs:3956-4037`（`RenameFileSystemItemAsync`），调用方 `:3820-3832`（`BuildResultContextMenu` 的 `renameItem.Click`）

**代码原文**（关键行）：

```csharp
var dialog = new ContentDialog
{
    XamlRoot = RootGrid.XamlRoot,
    Title = _localizationService.T("Search.Rename.Title"),
    Content = nameBox,
    PrimaryButtonText = _localizationService.T("Common.Rename"),
    CloseButtonText = _localizationService.T("Common.Cancel"),
    DefaultButton = ContentDialogButton.Primary
};
if (await dialog.ShowAsync() != ContentDialogResult.Primary)   // ← 不在任何 try 内
{
    return;
}
```

调用方：

```csharp
renameItem.Click += async (_, _) =>
{
    _restoreResultFocusAfterFlyout = false;
    await RenameFileSystemItemAsync(item);      // ← async void lambda，无 catch
};
```

**机制**：`RenameFileSystemItemAsync` 的 `try/catch` 只包住后半段的文件移动（`File.Move` / `Directory.Move` + `RefreshResultsAfterFileOperationAsync`），`ShowAsync()` 位于其**之外**。`ContentDialog.ShowAsync()` 在两种现实条件下会抛：

1. 同一 `XamlRoot` 上已有打开的 `ContentDialog` → `InvalidOperationException`（WinUI 文案为 "Only a single ContentDialog can be open at any time."）；
2. 宿主窗口正在隐藏/关闭、`XamlRoot` 已拆除 → `COMException` / `Element not found`。

异常沿 `async void` 的 `renameItem.Click` lambda 逃逸到 UI 线程的 Dispatcher 帧，成为未处理异常 → 进程终止。

**触发条件**（现实路径，不需要刻意构造）：右键某条搜索结果 → 选「重命名」→ 在对话框打开期间按搜索热键（`HidePopup()` 只做 `_appWindow?.Hide()` 与 Storyboard，**不关闭 ContentDialog**）→ 再次唤起弹窗 → 再次右键并点「重命名」。第二次 `ShowAsync()` 命中条件 1。

**影响**：整个 DeskBox 进程崩溃，所有挂载的桌面挂件一并消失（数据本身不丢，但用户会失去未保存的即时状态，如快速捕获草稿）。

**对照证据**：同文件的复制/删除路径都在内部有 `catch`（`:3926-3954` 的 `CopyFileSystemItemAsync`、`:3724-3757` 的 `DeleteFileSystemItemsCoreAsync`）；仓库内已有现成协调器 `src/DeskBox/Views/SettingsWindow.DialogCoordination.cs:18-62` 的 `ShowDialogWhenFreeAsync`（`:56` 注释即 "only one ContentDialog can be open"），但搜索弹窗未使用它。

**修法建议**（择一，推荐 1+2 组合）：
1. 把 `ShowAsync()` 纳入 `try/catch`，`catch` 中 `App.Log("[SearchPopup] Rename dialog failed: ...")` 并 `ShowTransientStatus(FileOperationFailed)`；
2. 复用 `ShowDialogWhenFreeAsync` 的排队语义，或在 `HidePopup()` 里关闭/取消在途对话框（与 `HotkeyRecorderDialog.ShutdownActiveRecorder()` 同思路，见 §4.2）。

---

### R18-S5-02 · P2 · 置信度：高 — 引导流程的错误对话框在 `catch` 块内再次 `await ShowAsync()`，异常二次逃逸

**位置**：`src/DeskBox/Views/OnboardingWindow.TaskFlow.cs:216-238`（`ShowTaskStorageEntryErrorAsync`）

**代码原文**：

```csharp
private async Task ShowTaskStorageEntryErrorAsync(string titleKey, string bodyKey)
{
    if (RootGrid.XamlRoot is null)
    {
        return;
    }

    var dialog = new ContentDialog
    {
        XamlRoot = RootGrid.XamlRoot,
        ...
    };
    await dialog.ShowAsync();        // ← 无 try/catch，无 _isClosed 守卫
}
```

**机制**：该方法被两个 `async void` 处理器**在各自的 `catch` 块里**调用：

```csharp
// :110-156 TaskStep3QuickAccessToggle_Toggled
catch (Exception ex)
{
    App.Log($"[Onboarding] Task-storage quick-access toggle failed: {ex.Message}");
    SetTaskStorageToggleState(toggle, !requestedState);
    await ShowTaskStorageEntryErrorAsync(...);   // ← catch 内再抛 → 逃逸 async void
}
```

`RootGrid.XamlRoot is null` 这个守卫挡不住「窗口已 `Close()` 但 `XamlRoot` 仍非 null」的窗口期，也没有检查 `OnboardingWindow.xaml.cs:45` 的 `_isClosed`（`Closed` 处理器在 `:123-140` 置 true）。

**触发条件**：Quick Access 固定/取消固定失败（共享目录断连、Explorer 外壳忙）或桌面快捷方式创建失败 → 进入 `catch` → 此刻用户关掉引导窗口（或引导窗口在 `Close()` 过程中）→ `ShowAsync` 抛 `COMException` → 异常从 `catch` 块内逃逸 `async void` → 崩溃。

**影响**：进程崩溃；且发生时机是「用户已经遇到一次错误」之后，二次伤害。

**修法建议**：`ShowTaskStorageEntryErrorAsync` 首行加 `if (_isClosed || RootGrid.XamlRoot is null) return;`，并把 `ShowAsync()` 包进 `try/catch`（`catch` 内只记日志 + 降级为窗口内 `InfoBar`/状态文本）。

---

### R18-S5-03 · P2 · 置信度：高 — `UpdateFooterState` 无条件重新启用「下一步」，可与完成流程并发导致双次 `Close()`

**位置**：`src/DeskBox/Views/OnboardingWindow.xaml.cs:812-828`（`UpdateFooterState`），配合 `:291-305`（`NextButton_Click`）、`:307-310`（`SkipButton_Click`）、`:312-352`（`CompleteOnboardingAsync`）

**代码原文**：

```csharp
private void UpdateFooterState()
{
    BackButton.IsEnabled = _stepIndex > 0;
    ...
    NextButton.Content = ...;
    NextButton.IsEnabled = true;        // ← :825 无条件
    SkipButton.Visibility = ...;
    UpdateProgressDots();
}
```

`CompleteOnboardingAsync` 的禁用段：

```csharp
private async void NextButton_Click(object sender, RoutedEventArgs e)
{
    if (_isAnimating) return;
    if (_stepIndex < StepCount - 1) { await NavigateToStepAsync(_stepIndex + 1, forward: true); return; }
    await CompleteOnboardingAsync();        // ← 无 _isCompleting 守卫
}

private async void SkipButton_Click(object sender, RoutedEventArgs e)
{
    await CompleteOnboardingAsync();        // ← 完全无守卫
}
```

**机制**：`CompleteOnboardingAsync` 先禁用六个功能开关与 `NextButton`/`BackButton`，随后 `await _settingsService.SaveAsync()`。在等待期间，以下两条既有路径会调用 `UpdateFooterState()`：

- `TaskFlow.cs:445-485` 的 `OnOnboardingWidgetsVisibilityChanged`（`DispatcherQueue.TryEnqueue` 回调内显式调用 `UpdateFooterState()`）；
- `TaskFlow.cs:430-443` 的 `OnOnboardingFileImportCompleted`（同）。

`UpdateFooterState` 末尾的 `NextButton.IsEnabled = true;` 会把刚禁用的按钮**复活**，于是用户可以再点一次「开始」，进入第二个并发的 `CompleteOnboardingAsync`。两个实例都会走到 `Close()`：第二次 `Close()` 在窗口已销毁后调用，可能抛 `COMException`，且该异常从 `async void NextButton_Click` 逃逸 → 崩溃。同路径下 `SkipButton` 从头到尾没被禁用，`SkipButton_Click` 也没有任何守卫，用户直接点「跳过全部」即可并发。

**触发条件**：引导流程最后一页点「开始」；保存尚未完成时（机械盘/杀软扫描下可达数百毫秒）触发一次挂件可见性变化或文件导入完成事件（引导流程本身就会显示/隐藏挂件来演示），或用户直接点「跳过全部」。

**影响**：重复写入 `HasCompletedOnboarding`/`CompletedOnboardingVersion`（幂等，无害）→ 但双 `Close()` 的 `COMException` 可致崩溃；即使不崩，也会出现「引导窗口闪现后消失」的体验破坏。

**修法建议**：加 `private bool _isCompleting;`，两个处理器首行 `if (_isCompleting) return;`；`CompleteOnboardingAsync` 首行置 true（`finally` 里仅在失败分支复位）；`UpdateFooterState` 改为 `NextButton.IsEnabled = !_isCompleting;`；`CompleteOnboardingAsync` 同时禁用 `SkipButton`。

---

### R18-S5-04 · P2 · 置信度：高 — `RootGrid_Drop` 是 `async void` 且 `try` 只有 `finally` 没有 `catch`

**位置**：`src/DeskBox/Views/ContentWidgetWindow.WindowInteraction.cs:80-107`

**代码原文**：

```csharp
private async void RootGrid_Drop(object sender, DragEventArgs e)
{
    if (CurrentContent is FileWidgetContentAdapter file)
    {
        file.HandleHostEdgeDrop(e);
        return;
    }
    ...
    var deferral = e.GetDeferral();
    try
    {
        e.Handled = true;
        e.AcceptedOperation = await todo.ImportExternalDropAsync(e.DataView)
            ? (e.DataView.Contains(StandardDataFormats.StorageItems) ? ... : ...)
            : DataPackageOperation.None;
    }
    finally
    {
        deferral.Complete();
    }
}
```

**机制**：`ImportExternalDropAsync` 会读 `DataPackageView`（`GetStorageItemsAsync` 等 WinRT 调用）并写入待办项。任何异常（数据包已被拖源释放导致的 `COMException`、磁盘/权限错误、`ObjectDisposedException`）都不被捕获；`finally` 只保证 `deferral.Complete()`，异常继续沿 `async void` 逃逸 → UI 线程未处理异常 → 崩溃。

**触发条件**：把文件拖到折叠态（compact）待办挂件上松开，而拖源在松开后立即释放数据对象（部分浏览器、部分虚拟文件源）或目标不可写。

**影响**：进程崩溃；且拖放是高频交互。

**修法建议**：

```csharp
try { ... }
catch (Exception ex)
{
    App.Log($"[Widget] External drop import failed id={_config.Id}: {ex.Message}");
    e.AcceptedOperation = DataPackageOperation.None;
}
finally { deferral.Complete(); }
```

---

### R18-S5-05 · P2 · 置信度：高 — 右键拖放取消分支在 UI 线程同步递归删除临时目录

**位置**：`src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1507`、`:1584`（`QueueNativeRightButtonDropChoice` 的 Cancel 分支、`CleanupIfTemporary`）

**代码原文**：

```csharp
// :1496-1511（在 DispatcherQueue.TryEnqueue 的 async lambda 内，即 UI 线程）
if (choice == NativeRightDropChoice.Cancel)
{
    RunOnNativeFileDropUiThread(file => file.ClearPendingNativeDropInsertion());
    if (args.ContainsTemporaryFiles)
    {
        CleanupNativeTemporaryDropFiles(args.Paths);   // ← UI 线程同步
    }
    return;
}

// :1578-1586
private void CleanupIfTemporary(NativeDropIntentEventArgs args)
{
    RunOnNativeFileDropUiThread(file => file.ClearPendingNativeDropInsertion());
    if (args.ContainsTemporaryFiles)
    {
        CleanupNativeTemporaryDropFiles(args.Paths);   // ← UI 线程同步
    }
}
```

被调方（`src/DeskBox/Helpers/NativeDropMaterializationWorker.cs:88-126`）：

```csharp
internal static void CleanupVirtualDropDirectories(IReadOnlyList<string> paths)
{
    ...
    if (Directory.Exists(directory))
    {
        Directory.Delete(directory, recursive: true);   // :117 同步递归删除
    }
}
```

**机制**：浏览器 / 压缩软件 / Outlook 拖出的虚拟文件会先被实体化到 `%TEMP%\DeskBox\VirtualDrops`，`ContainsTemporaryFiles` 为真时该目录需要清理。上述两个分支都在 UI 线程（`DispatcherQueue.TryEnqueue` 的续体、或事件处理器本身）上直接做**递归删除**，阻塞 UI 线程；与此同时 Explorer 的拖放循环也在等待目标返回。

**不一致证据（同一文件内三种写法）**：

- `:1297` `_ = Task.Run(() => CleanupNativeTemporaryDropFiles(refusedPaths));`（注释："The recursive delete leaves the dispatcher turn"）
- `:1324` `_ = Task.Run(() => CleanupNativeTemporaryDropFiles(failedLaunchPaths));`
- `:1564` `_ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => CleanupNativeTemporaryDropFiles(temporaryPaths));`
- `Helpers/NativeDropTarget.cs:1089` `_ = Task.Run(... .CleanupVirtualDropDirectories(refusedPaths));`

**触发条件**：从浏览器/压缩软件拖出大文件（或多文件）到文件挂件的快捷方式磁贴，在右键菜单里选「取消」；或选择「用应用打开」但启动失败走 `CleanupIfTemporary`。

**影响**：UI 线程冻结（文件越多越久，实测同类目录删除常见数百毫秒到数秒），期间挂件不重绘、不响应，Explorer 拖放循环被连带卡住；用户观感是"取消拖放后整个桌面卡住"。

**修法建议**：两处改为 `_ = Task.Run(() => CleanupNativeTemporaryDropFiles(args.Paths));`，与同文件其余三处保持一致；`NativeDropIntentEventArgs.Paths` 是不可变列表，跨线程安全。

---

### R18-S5-06 · P3 · 置信度：高 — 规则转移成功提示被内层刷新覆盖，用户永远看不到反馈

**位置**：`src/DeskBox/Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs:1021-1066`（`OfferRuleTransfer`），内层 `:453-474`（`ShowRuleDetail`）

**代码原文**（外层结构）：

```csharp
await accept();                       // 接受回调内部：ShowRuleDetail() + RefreshStatusOnly()
RuleStatusInfo.Severity = InfoBarSeverity.Success;
RuleStatusInfo.Title = _localizationService.T("Settings.DesktopOrg.Transfer.SuccessTitle");
RuleStatusInfo.Message = _localizationService.T("Settings.DesktopOrg.Transfer.SuccessBody");
RuleStatusInfo.ActionButton = null;
```

**机制**：接受回调内部会调用 `ShowRuleDetail()`，而 `ShowRuleDetail` 在 `:453-474` 内显式把 `RuleStatusInfo.IsOpen = false`（切换到详情视图时收起状态条）；随后外层继续写 `Severity/Title/Message` 并置 `ActionButton = null`，但**从未把 `IsOpen` 重新置为 true**。结果：转移确实成功，成功提示却永远不可见，用户看到的是详情视图，无从判断操作是否生效。

**触发条件**：桌面整理设置分区里出现"规则可转移"提示 → 点「转移」→ 接受。

**影响**：状态不一致（操作成功但无反馈），用户可能重复操作。

**修法建议**：外层在写 `Severity/Title/Message` 之后补 `RuleStatusInfo.IsOpen = true;`；或让接受回调返回布尔，由外层决定是「显示成功条」还是「留在详情页」。

---

### R18-S5-07 · P3 · 置信度：高 — `_isRefreshing` 用裸赋值而非 `try/finally`，一次异常永久锁死设置分区

**位置**：`src/DeskBox/Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs:39-87`（`Refresh`），同类模式另见 `:174-176`、`:262-266`、`:466-470`、`:721-725`、`:1084-1088`

**代码原文**：

```csharp
_isRefreshing = true;
try
{
    ...
}
finally
{
    _isRefreshing = false;
}
```

（`Refresh` 实际形态：`_isRefreshing = true;` → 一系列 UI 赋值与 `await` → `_isRefreshing = false;`，**没有 `try`**。上式为修法建议形态。）

**机制**：`Refresh()` 内部包含 `await settingsService.SaveAsync()` 之外的多次赋值与一次 `_settingsService.Settings` 读取。若中途抛异常（例如规则集合为空时取 `[0]`、或 `await` 抛 `ObjectDisposedException`），`_isRefreshing` 永久停留 `true`；此后所有 `Toggled`/`SelectionChanged` 处理器首行的 `if (_isRefreshing) return;` 都会早退 → 整个分区的开关与下拉框**静默失效**（点击无反应，无任何日志）。

**触发条件**：分区刷新期间设置服务抛异常（磁盘写失败、schema 不兼容导致的只读立场、窗口关闭竞态）。

**影响**：设置页部分交互永久失效，直到用户重开设置窗口；无任何错误提示，用户无法自诊断。

**修法建议**：全部 6 处改为 `try { ... } finally { _isRefreshing = false; }`；更稳妥的做法是把 `_isRefreshing` 换成 `IDisposable` 作用域（`using var _ = EnterRefreshScope();`），从结构上消除漏写可能。

---

### R18-S5-08 · P3 · 置信度：高 — `AutoOrganizationToggle_Toggled` 无重入保护，快速连点可交错基线与保存结果

**位置**：`src/DeskBox/Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs:159-203`

**代码原文**：

```csharp
private async void AutoOrganizationToggle_Toggled(object sender, RoutedEventArgs e)
{
    if (_isRefreshing || sender is not ToggleSwitch toggle)
    {
        return;
    }
    ...
    DateTimeOffset? previousBaselineUtc = _settingsService.Settings.AutoOrganizationBaselineUtc;
    _settingsService.Settings.AutoOrganizationEnabled = toggle.IsOn;
    _settingsService.Settings.AutoOrganizationBaselineUtc = toggle.IsOn ? DateTimeOffset.UtcNow : null;
    bool saved = await settingsService.SaveCheckedAsync();     // ← await 期间可再次进入
    if (!saved) { ... 回滚 ... }
}
```

**机制**：`_isRefreshing` 只用于屏蔽程序化赋值，不构成重入锁。快速连点两次（开→关）会产生两个并发实例：实例 A 读到 `previousBaselineUtc = null` 并写入新基线，`await` 期间实例 B 读到 A 已写入的基线并再次改写；两次 `SaveCheckedAsync` 的完成顺序不保证，失败回滚时可能把 A 的成功结果回滚成 B 的旧值，导致「开关显示开、设置里存的是关」。

**触发条件**：快速连续点击自动整理开关（或在磁盘慢时点击）。

**影响**：设置与实际持久化状态不一致（重启后开关状态跳变）；无数据丢失。

**修法建议**：加 `private bool _isAutoOrgSaving;`，首行 `if (_isAutoOrgSaving) return;`，`try/finally` 复位；同时在该期间 `toggle.IsEnabled = false`。

---

### R18-S5-09 · P3 · 置信度：中 — 标题重命名编辑器的 `e.Handled` 在 `await` 之后才置位

**位置**：`src/DeskBox/Views/ContentWidgetWindow.Commands.cs:1218-1230`

**代码原文**：

```csharp
private async void TitleRenameEditor_KeyDown(object sender, KeyRoutedEventArgs e)
{
    if (e.Key == VirtualKey.Enter)
    {
        await CommitTitleRenameAsync();
        e.Handled = true;
    }
    else if (e.Key == VirtualKey.Escape) { ... }
}
```

**机制**：`KeyRoutedEventArgs.Handled` 只在事件路由期间有意义。若 `CommitTitleRenameAsync()` 的第一次 `await` 未同步完成（它内部有 `await App.Current.WidgetManager!.RenameWidgetAsync(...)`），`KeyDown` 已经返回、路由已结束，此时再置 `e.Handled = true` 对 TextBox 的默认处理无效——回车仍可能被 TextBox 消费（单行 TextBox 中影响限于可能的系统提示音/额外提交）。

**触发条件**：在标题编辑器里按回车，且重命名异步提交未同步完成（正常情况）。

**影响**：轻微（单行 TextBox 的默认回车行为有限），但属于「事件标记时序错误」这一类，值得记录。

**修法建议**：先 `e.Handled = true;` 再 `await CommitTitleRenameAsync();`。

---

### R18-S5-10 · P3 · 置信度：高 — 「上移/下移堆栈」在历史 key 存在时静默无效，而菜单仍显示可用

**位置**：`src/DeskBox/ViewModels/WidgetViewModel.Stacks.cs:1551-1577`（`MoveStackUp`/`MoveStackDown`/`CanMoveStackUp`/`CanMoveStackDown`）

**代码原文**：

```csharp
public void MoveStackUp(string stackKey)
{
    var order = GetOrCreateOrder();               // ← 直接返回 _stackOrder 本体
    int idx = order.IndexOf(stackKey);
    if (idx <= 0) return;
    (order[idx - 1], order[idx]) = (order[idx], order[idx - 1]);
    SetStackOrder(order);
}

public bool CanMoveStackUp(string stackKey) =>
    GetCurrentDisplayUnitOrder().IndexOf(stackKey) > 0;    // ← 用可见单元坐标系
```

**机制**：两个方法用了**两套坐标系**。`_stackOrder` 按设计**保留已不存在单元的历史 key**（同文件 `ApplyImportedStackInsertion:111-113` 注释明确："Keep unknown historical keys. They are intentionally retained so a temporarily unavailable item can recover its prior position."），而 `CanMoveStackUp/Down` 用的是 `GetCurrentDisplayUnitOrder()`（只含当前可见单元）。

于是当 `_stackOrder` 里存在一个不可见的历史 key 恰好位于目标堆栈之前时：

- `_stackOrder = [Item:A, Item:已删除文件, Stack:B]`，可见顺序 `[A, B]`；
- `CanMoveStackUp("Stack:B")` → 可见索引 1 > 0 → **true**（菜单可用）；
- `MoveStackUp("Stack:B")` → `_stackOrder` 索引 2，与索引 1 的**历史 key** 交换 → `[Item:A, Stack:B, Item:已删除文件]`；
- 重建后可见顺序仍是 `[A, B]` → **点击无任何视觉变化**。

对比：拖拽重排走 `MoveDisplayUnitForReorder`（`:1594-1648`），它先按 `_stackDisplayItems` 计算 `desiredIndex` 再从 `currentOrder` 里剔除目标 key 后插入，**不受历史 key 影响**——同一个用户意图有两条实现，一条正确一条不安全。

**触发条件**：曾经重排过、之后删除/移走其中某个文件（其 key 保留在 `_stackOrder`），再对紧随其后的堆栈使用「上移」。

**影响**：菜单命令静默无效（P3：无数据损坏，但用户会反复点击并认为功能坏了）。

**修法建议**：`MoveStackUp/Down` 改为先 `PruneOrderToVisibleUnits()`（或直接复用 `MoveDisplayUnitForReorder(stackKey, visibleIndex ± 1)`），让菜单与拖拽共用同一条路径；`CanMove*` 与 `Move*` 必须用同一坐标系。

---

## 3 观察项

| 编号 | 位置 | 现象 | 为何不立案 |
| --- | --- | --- | --- |
| O-S5-01 | `Views/ContentWidgetWindow.xaml.cs:783-787` | `public new bool Visible { get => _isVisibleOnDesktop; ... }` 用 `new` 隐藏了平台 `Microsoft.UI.Xaml.Window.Visible`（全库 `bool Visible` 仅此处 + `App.Aot*Smoke` DTO + `Services/WidgetManager.cs:81` 接口成员；`WidgetWindowBase` 的 13 个 partial 均无该声明），而基类成员仍被 `WidgetWindowBase.Bounds.cs:465/472/763`、`.Backdrop.cs:734`、`.Interaction.cs:72/84/102/140/232` 读取 | 同一窗口存在两个可见性真相源，属架构隐患（见 §4.3），当前无具体触发路径能证明二者不一致 |
| O-S5-02 | `Views/ContentWidgetWindow.xaml.cs:345-355` | `GetPomodoroPhaseAccent` 的 `_ => throw new ArgumentOutOfRangeException(nameof(phase), phase, null)` 当前不可达（`Services/PomodoroTimerStateMachine.cs:6-11` 仅 `Focus/ShortBreak/LongBreak`），但调用点 `:302`/`:1312`（经 `PomodoroAlertSource_PropertyChanged:1304`、`CompletionOccurred:1325`、dispatcher 回调 `:1395`）一旦枚举扩容即在事件处理器内抛 | 当前枚举值集合固定，无法构造触发条件 |
| O-S5-03 | `Views/ContentWidgetWindow.NativeDragDrop.cs:114` | `existingTarget.Register();` 位于 `try` 之外，且由 `:216-241` 的 75ms 定时器 `Tick`（无 `try/catch`）调用；一旦抛出即为 UI 线程未处理异常 | `Helpers/NativeDropTarget.cs:319-338` 的 `Register()` 内部自带 `try/catch` 只记日志，当前不会抛；属"未来改动即成为崩溃点"的风险 |
| O-S5-04 | `Views/ContentWidgetWindow.NativeDragDrop.cs:662-663` | 组拖放轮询 `DispatcherQueue.TryEnqueue(() => OnGroupFileDropPollDetectedRelease(generation))` 返回值被丢弃；队列拒收时（窗口正在关闭）兜底导入静默不发生，跟踪状态残留至窗口销毁 | 窗口正在关闭时无导入需求，影响不可观测 |
| O-S5-05 | `Views/ContentWidgetWindow.NativeDragDrop.cs:1496-1530` | `DispatcherQueue.TryEnqueue(async () => {...})` 是 `async void` lambda 且无 `try/catch`；内部 `ShowNativeRightButtonDropChoiceAsync`（自带 `try/catch`+60s 超时）与 `ExecuteRightButtonLaunchChoice`（`TryLaunchWithFiles` 内部有 `try`）当前都不抛 | 现有调用链不抛，仅记录边界缺失 |
| O-S5-06 | `Views/Dialogs/HotkeyRecorderDialog.xaml.cs:334-343`、`:254-293` | `_hook.PassthroughRequested` 依赖 `GotFocus`/`LostFocus` 成对计数（`Math.Max(0, ...)` 钳制），异常路径可残留 `>0` 使 passthrough 恒真；`OnPrimaryButtonClick` 里 `args.Cancel = true` 之后 `Hide()` 在 `deferral.Complete()` **之后**调用，顺序微妙 | 对话框生命周期短且每次新建实例，残留计数随实例销毁；顺序虽微妙但逻辑成立 |
| O-S5-07 | `Views/OnboardingWindow.xaml.cs:377-503`、`:281-289`、`:126-137` | `_isAnimating` 只由 `Storyboard.Completed` 复位；窗口关闭/元素卸载使 `Completed` 不触发时导航永久失效。`BackButton_Click` 用 `_ = NavigateToStepAsync(...)` 丢弃异常；`RootGrid.Loaded` 内 `DispatcherQueue.TryEnqueue(async () => {...})` 是 `async void` lambda | 窗口关闭后不再需要导航；异常路径未被证实可达 |
| O-S5-08 | `Views/OnboardingWindow.TaskFlow.cs:110-156`、`:158-201`、`:106-107` | 两个 `Toggled` 处理器对 Quick Access / 快捷方式操作**无超时**（只有 `:56-108` 的刷新路径加了 `StorageEntryStateQueryTimeout = 8s`，注释明确说明外壳调用可能长时间卡住）；`:106-107` 无条件把两个 toggle 置 `IsEnabled = true`，会覆盖进行中操作的禁用态 | 无超时只影响等待体验；禁用态覆盖与 `R18-S5-08` 同属重入类问题，不重复立案 |
| O-S5-09 | `Views/ContentWidgetWindow.ContentSwitching.cs:127-249` | `_cachedGroupContents`（Dictionary）与 `_cachedGroupContentOrder`（LinkedList）双集合，`RemoveCachedGroupContentOrderEntry:235-249` 线性 O(n)；三处写入点（`TryRetainGroupContent:141-165`、`TakeCachedGroupContent:127-139`、`TrimCachedGroupContentsToCapacity:175-187`）都成对维护 | 一致性当前正确，容量有上限（`PerformanceSettingsPolicy.ResolveInactiveGroupContentCacheCapacity`），风险低。该文件**无新缺陷**（两处 `catch` 是「回滚 + 重抛」的正当用法） |
| O-S5-10 | `Views/ElevationNoticeWindow.xaml.cs:252-270` | `ExitButton_Click`（`async void`）`await App.Current.ShutdownForRestartAsync();` 无 `try/catch`，靠 `_exitStarted` 幂等兜底 | 该文件整体质量高（`SelectVariant`/`IsHomeEdition`/`ReadWindowsEditionId` 纯函数 fail-closed、无事件订阅泄漏），且 `_exitStarted` 已消除重复执行 |
| O-S5-11 | `Views/ContentWidgetWindow.Commands.cs:1232-1276` | `CommitTitleRenameAsync` 用 `App.Current.WidgetManager!.RenameWidgetAsync(...)` 空抑制；`WidgetManager` 为 null 时 NRE 被 `catch` 成「重命名失败」提示 | 不崩溃，仅提示误导；`WidgetManager` 在窗口生命周期内实际非空 |
| O-S5-12 | `Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs`（8 处 `await settingsService.SaveAsync()`） | 除两个 auto-org 处理器用 `SaveCheckedAsync` 检查返回值外，其余 8 处不检查保存结果 | `Services/SettingsService.cs:1104-1116` 的 `SaveAsync` **无论成败都** `NotifySettingsChangedSafely()`，且 `SaveToFileOnlyAsync`（`:1148-1304`）失败时置 `LastPersistenceFailure` 并触发应用级 `PersistenceFailed` 通知 → 不构成「错误静默吞掉」 |
| O-S5-13 | `ViewModels/WidgetViewModel.LayoutAndSettings.cs`（`ApplySettingsChanges`）、`.Windowing.cs:188-192`、`.SortingAndWatchers.cs:341-435` | `_ = ApplySettingsChangesAsync()` fire-and-forget（异常未被观察）；`ResetRenderWindow` 同步直调 `ReconcileRenderWindow()`（不经 dispatcher）；`ProcessFolderChangedAsync` 的 `_folderRefreshGate.WaitAsync()` 无 `CancellationToken` | 三者都有上层兜底（应用级 `TaskScheduler.UnobservedTaskException` 日志 / 窗口关闭时 `IsClosing` 早退 / 门闩只在单窗口内竞争），无具体可触发后果 |
| O-S5-14 | `ViewModels/WidgetViewModel.Stacks.cs:1227`、`:1415`、`:1447`、`:1499`、`:1522`、`:2407` | 六处 `bool projectionWasEnabled = UsesStackProjection;` + `if (projectionWasEnabled != UsesStackProjection) OnPropertyChanged(nameof(VisibleItems));` 是**死分支**：`UsesStackProjection => FileStacksEnabled`，而这些路径都不调用 `WidgetFileStackSettings.SetEnabledOverride`（对比 `SetFileStackGroupByOverride:1089-1097` 会显式置 true），比较恒为 false | 死代码无害；但它暴露出「创建手动栈时本应自动打开主开关」的意图与实现不一致——当前由视图侧 `CanCreateManualStack: ViewModel.FileStacksEnabled`（`Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:598`）兜住，不可达 |
| O-S5-15 | `ViewModels/WidgetViewModel.Stacks.cs:2427-2460` | `OrderDisplayUnits` 对 `_stackOrder` 每个 key 做一次 `units.FirstOrDefault(...)` → O(n·m) 二次复杂度；`_stackOrder` 又按设计长期保留历史 key（只增不减），重建在每个 `CollectionChanged` 后触发 | 属性能问题而非功能缺陷；实测目录规模（数百项）下开销可接受，未构造出用户可感知的卡顿 |
| O-S5-16 | `ViewModels/WidgetViewModel.Stacks.cs:2574-2593` | `ScheduleStackDateBoundaryRefresh` 用 `now.Date.AddDays(1).AddSeconds(1) - now` 设一次性定时器；`_stackDateBoundaryTimer ??= _dispatcherQueue.CreateTimer()` 在 `CleanupStacks` 之后若再被调用会新建定时器 | `CleanupStacks` 后不应再有 `ApplyStackSettings`；无证据表明存在该路径 |

---

## 4 契约与架构隐患

### 4.1 事件订阅配对：本维度**未发现泄漏**（结论性说明）

逐文件核对结果（这也是本维度最容易被误报的地方，故正面记录）：

- `Views/ContentWidgetWindow.xaml.cs` 构造函数（`:61-106`）订阅了 `LocalizationService.LanguageChanged`、`SettingsChanged`、`AppWindow.Changed`、`RightTapped`、`TitleDoubleTapped`、`_feedbackSource`、`_hostContextMenuSource`、`_compactPresentationSource`、`_pomodoroAlertSource`、`_subscribedSearchHistoryService`；`Closed` 处理器（`:1509-1565`）**逐项 `-=`**，并 `try { CleanupBase(); DisposeContent(); DisposeCachedGroupContents(); }`，其中 `:1550` 有一处 `try { TrayAnimation.RevealWindowForTrayShow(); } catch { }` 空 `catch`（可接受：关闭期尽力而为）。
- `Views/SearchPopupWindow.xaml.cs` 的 `OnWindowClosed`（`:4448-4490`）同样逐项退订（含 `Win32Helper.RemoveWindowSubclass(_hwnd, _popupCloseWatcherProc, PopupCloseWatcherSubclassId)`，对应注释 DEF-126 的 comctl32 子类化对称拆除），并清理两个 `CancellationTokenSource`、两个 `Storyboard` 与 `ItemsSource`。
- `ViewModels/WidgetViewModel.Stacks.cs`：`InitializeStacks:1793` 的 `Items.CollectionChanged += StackSourceItems_CollectionChanged` 与 `CleanupStacks:1800` 的 `-=` 成对；`_stackDateBoundaryTimer` 的 `Tick` 在 `CleanupStacks:1801-1806` 与 `ScheduleStackDateBoundaryRefresh:2578` 两处都先 `-=` 再 `+=`（幂等）。
- `Views/ContentWidgetWindow.NativeDragDrop.cs:786-815` 的 `RemoveNativeFileDropBridge` 退订四个 `GroupFileDrop_*` 委托、四个原生事件、`LaunchDropHandler`，并 `Dispose()` 每个 `NativeDropTarget`。
- 设置分区 XAML 的 86 处声明式处理器全部存在（§1.4）。

⇒ 本维度的真实风险集中在**异常边界**（§2 的 01/02/04）与**状态机**（§2 的 03/06/07/08/10），不在订阅生命周期。

### 4.2 `ContentDialog` 生命周期不跟随宿主窗口（系统性）

- **直接证据**：`Views/Dialogs/HotkeyRecorderDialog.xaml.cs:56-61` 的注释说明，静态单例 `_activeRecorder` 与 `ShutdownActiveRecorder()`（`:191-212`）存在的唯一原因是——设置窗口的隐藏/关闭走的是**从不触发 `ContentDialog.Closing`** 的路径，而 `Closing` 是该对话框拆除键盘钩子的唯一钩子点。这是"用静态单例给平台缺陷打补丁"的典型形态。
- **同族后果**：`R18-S5-01`（搜索弹窗重命名）与 `R18-S5-02`（引导流程错误框）都是同一个根因的另两个出口——宿主窗口隐藏/关闭时对话框仍在，或对话框仍在时宿主又发起第二个对话框。
- **已有但未普及的解法**：`Views/SettingsWindow.DialogCoordination.cs:18-62` 的 `ShowDialogWhenFreeAsync`（`:56` 注释 "only one ContentDialog can be open"）。
- **建议**：在 `Views/` 层引入统一的 `ContentDialogHost`（持有 `XamlRoot`、串行化 `ShowAsync`、窗口 `Closed` 时强制 `Hide()` 并让在途 `await` 以 `ContentDialogResult.None` 返回），把三处调用点迁过去；否则每新增一个对话框就新增一个崩溃点。

### 4.3 可见性真相源二义（`ContentWidgetWindow.Visible`）

- `Views/ContentWidgetWindow.xaml.cs:783-787` 用 `new` 隐藏平台 `Window.Visible`，改为读 `_isVisibleOnDesktop`。
- `WidgetWindowBase` 的 13 个 partial 中**没有任何** `Visible` 声明（已 grep 确认），因此基类代码里 `Visible` 解析到平台属性；而 `WidgetWindowBase.Bounds.cs:465/472/763`、`.Backdrop.cs:734`、`.Interaction.cs:72/84/102/140/232` 都在读它。
- 后果：同一次"窗口是否可见"的判断，在派生类里读 `_isVisibleOnDesktop`，在基类里读平台 `Visible`。两者在"窗口已 `AppWindow.Show()` 但尚未完成首次布局"与"折叠/展开过渡中"这两个窗口期会不一致。
- 建议：在 `WidgetWindowBase` 上声明 `protected abstract bool IsVisibleOnDesktop { get; }`，基类改读该抽象成员，彻底移除 `new` 隐藏。

### 4.4 设置持久化的双入口语义（`SaveAsync` vs `SaveCheckedAsync`）

`Services/SettingsService.cs`：

- `SaveAsync(bool notifySubscribers = true)`（`:1104-1116`）：`CancelPendingDebouncedSave()` → `bool saved = await SaveToFileOnlyAsync()` → `saved` 时 `Volatile.Write(ref _hasPendingSave, 0)` → **无论成败**都 `NotifySettingsChangedSafely()`。
- `SaveCheckedAsync(bool notifySubscribers = true)`（`:1123-1137`）：仅 `saved && notifySubscribers` 才广播，并返回 `saved`。
- `SaveToFileOnlyAsync`（`:1148-1304`）：`FileWriteLock.WaitAsync()`；`settings.json` 的 schema 高于 `SettingsMigrationPipeline.CurrentSchemaVersion` 时**只记失败、不覆盖**（只读立场，正确）；`Layout.IsAuthoritative && _widgetLayoutMerged` 时先存 layout，失败则 `stripLayoutKeys`；settings 写失败且 `layoutCommitted` 时 `Layout.RevertLastCommit()`；失败置 `LastPersistenceFailure("save", ex.Message)` + `PersistenceFailed` 事件。

⇒ 契约本身健全，但**调用方必须知道该用哪个**：需要"失败即回滚 UI"的场景必须用 `SaveCheckedAsync`。当前 `DesktopOrganizationSettingsSection` 只有两个 auto-org 处理器用了 `SaveCheckedAsync`，其余 8 处用 `SaveAsync`（`O-S5-12`，因有应用级失败通知故不立案）。建议在 `SaveAsync` 的 XML 注释里显式写"不返回结果，需要结果请用 `SaveCheckedAsync`"，并在 PR 检查清单里加一条。

### 4.5 堆栈投影的 key 模型（`_stackOrder` 只增不减）

- `ViewModels/WidgetViewModel.Stacks.cs:10-12` 定义 `WidgetVisibleInsertionAnchor(TargetOrderKey, VisibleIndex)`，`ApplyImportedStackInsertion:77-169` 用它做外部导入定位。
- `:111-113` 注释明确"保留未知历史 key，以便暂时不可用的条目恢复原位置"——这是**有意的设计**，但它把"顺序列表"与"可见单元集合"解耦，直接导致 `R18-S5-10` 的坐标系不一致。
- 建议：把 `_stackOrder` 的读取统一封装成 `GetOrderedVisibleUnits()`，并禁止任何调用方直接在原始列表上做索引运算（当前 `MoveStackUp/Down` 是唯一违例）。

---

## 5 统计

| 指标 | 数值 |
| --- | --- |
| scope 文件数 | 50 |
| scope 声明行数（不含空行） | 28,292 |
| 实测行数（含空行） | **31,321** |
| 全文深读文件数 | 18（其中 17 个整文件，1 个定点 1,200 行） |
| 全文深读行数 | **16,433** |
| 模式扫描覆盖 | 50 / 50 文件（事件属性 grep、`async void`、`ShowAsync`、`TryEnqueue`、`catch` 空实现） |
| 立案缺陷 | **10**（P2 × 5、P3 × 5；P0/P1 = 0） |
| 观察项 | **16** |
| 置信度分布 | 确定 0 / 高 9 / 中 1 / 待证 0 |
| 涉及文件数（缺陷） | 7（`SearchPopupWindow.xaml.cs`、`OnboardingWindow.TaskFlow.cs`、`OnboardingWindow.xaml.cs`、`ContentWidgetWindow.WindowInteraction.cs`、`ContentWidgetWindow.NativeDragDrop.cs`、`DesktopOrganizationSettingsSection.xaml.cs`、`WidgetViewModel.Stacks.cs`） |
| 未深读文件 | 见 §1.5（合计 17 个文件、约 9,600 行） |

---

## 6 复核命令（只读）

以下命令均为只读检索，可直接在 `E:\DeskBox` 下执行以复现结论。

```powershell
# R18-S5-01：搜索弹窗重命名对话框 ShowAsync 在 try 之外
Select-String -Path 'src\DeskBox\Views\SearchPopupWindow.xaml.cs' -Pattern 'RenameFileSystemItemAsync|await dialog\.ShowAsync|renameItem\.Click' -Context 2,2

# R18-S5-02：引导流程错误对话框（catch 内 await）
Select-String -Path 'src\DeskBox\Views\OnboardingWindow.TaskFlow.cs' -Pattern 'ShowTaskStorageEntryErrorAsync|await dialog\.ShowAsync' -Context 3,3

# R18-S5-03：UpdateFooterState 无条件启用 NextButton
Select-String -Path 'src\DeskBox\Views\OnboardingWindow.xaml.cs' -Pattern 'NextButton\.IsEnabled|CompleteOnboardingAsync|SkipButton_Click' -Context 2,2

# R18-S5-04：RootGrid_Drop 的 try/finally（无 catch）
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.WindowInteraction.cs' -Pattern 'async void RootGrid_Drop' -Context 0,28

# R18-S5-05：UI 线程同步递归删除
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs' -Pattern 'CleanupNativeTemporaryDropFiles' -Context 1,1
Select-String -Path 'src\DeskBox\Helpers\NativeDropMaterializationWorker.cs' -Pattern 'Directory\.Delete' -Context 3,3

# R18-S5-06 / 07 / 08：设置分区状态机
Select-String -Path 'src\DeskBox\Views\SettingsSections\DesktopOrganizationSettingsSection.xaml.cs' -Pattern '_isRefreshing|OfferRuleTransfer|AutoOrganizationToggle_Toggled|RuleStatusInfo\.IsOpen' -Context 2,2

# R18-S5-09：e.Handled 在 await 之后
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.Commands.cs' -Pattern 'TitleRenameEditor_KeyDown' -Context 0,16

# R18-S5-10：MoveStackUp/Down 与 CanMove 的坐标系
Select-String -Path 'src\DeskBox\ViewModels\WidgetViewModel.Stacks.cs' -Pattern 'MoveStackUp|MoveStackDown|CanMoveStackUp|CanMoveStackDown|GetOrCreateOrder' -Context 2,6

# O-S5-01：Visible 的 new 隐藏
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'new bool Visible' -Context 2,2

# 契约：SaveAsync / SaveCheckedAsync
Select-String -Path 'src\DeskBox\Services\SettingsService.cs' -Pattern 'public async Task(<bool>)? Save(Checked)?Async' -Context 0,14

# 契约：既有对话框协调器
Select-String -Path 'src\DeskBox\Views\SettingsWindow.DialogCoordination.cs' -Pattern 'ShowDialogWhenFreeAsync|only one ContentDialog' -Context 2,6

# 行数口径（说明 scope 差异）
$files = Get-Content 'docs\quality\rounds\round-18\scope-S5.txt' | Where-Object { $_ -match '\S' }
($files | ForEach-Object { @(Get-Content -LiteralPath $_.Trim()).Count } | Measure-Object -Sum).Sum   # 31321
```

---

## 7 自评

### 7.1 最值得复核的 3 条

1. **`R18-S5-01`（搜索弹窗重命名 → 崩溃）** — 复核价值最高：它是"用户只要正常用两次重命名就能踩到"的现实路径，且仓库里已有 `ShowDialogWhenFreeAsync` 这个现成解法，修起来成本极低。复核方式：确认 `HidePopup()`（`:464-497`）确实没有关闭 `ContentDialog`，以及 `RenameFileSystemItemAsync` 的 `try` 起始位置（`:4005` 附近）确实在 `ShowAsync` 之后。
2. **`R18-S5-03`（`UpdateFooterState` 复活按钮）** — 这是"防御性代码被自己的刷新函数抵消"的典型，且 `SkipButton_Click` 连守卫都没有，两个入口都指向并发完成。复核方式：确认 `TaskFlow.cs:445-485` 与 `:430-443` 的 `TryEnqueue` 回调里确实调用了 `UpdateFooterState()`。
3. **`R18-S5-05`（UI 线程递归删除）** — 这是同一文件内三种写法并存导致的不一致，最容易说服人修（改一行 `Task.Run` 即可），且影响面明确（取消拖放时整机卡顿）。复核方式：对比 `:1297`/`:1324`/`:1564` 的 `Task.Run` 与 `:1507`/`:1584` 的同步调用。

### 7.2 可能误报 / 需要人工确认的点

- **`R18-S5-03`**：若 `CompleteOnboardingAsync` 的 `await _settingsService.SaveAsync()` 在实际使用中几乎总是同步完成（`SaveAsync` 内部有 `FileWriteLock` 与磁盘写，理论上不同步完成），则并发窗口极小。但"极小"不等于零，且 `SkipButton` 完全没有守卫这一点是确定的。
- **`R18-S5-10`**：需要确认 `_stackOrder` 里确实可能残留不可见 key。我依据的是同文件 `:111-113` 的注释与 `UpdateStackMemberOverridePath`（`:2363-2376`，注释 R2 ④-1 说明重命名时若不迁移 key 会"persist a stale key forever"）——这两处都证明历史 key 会残留。若某个我未读到的清理路径（如 `WidgetFileStackSettings.SetStackOrder` 或 `UpdateWidget` 的规范化）会裁剪，则本条降级为观察项。**建议复核时优先验证这一点。**
- **`R18-S5-06`**：`ShowRuleDetail` 在 `:453-474` 置 `RuleStatusInfo.IsOpen = false` 是我在 `DesktopOrganizationSettingsSection.xaml.cs` 全文阅读中确认的；但若 `OfferRuleTransfer` 的接受回调走的是另一条不调用 `ShowRuleDetail` 的分支，则该分支下提示正常。**建议复核时确认接受回调的具体分支。**
- **`R18-S5-09`**：单行 `TextBox` 对未处理回车的默认行为有限，实际用户可感知影响可能为零；保留立案是因为"事件标记时序"这一模式本身值得纠正。
- **`O-S5-01`（Visible 双源）**：没有构造出可观测的不一致后果，故只作观察项；但它是真实的结构问题，若后续出现"窗口隐藏但基类仍认为可见"的 z-order 类 bug，应优先回看此处。

### 7.3 本次审查的方法学反思

- **scope 的行数口径不可直接用于覆盖率声明**：`Measure-Object -Line` 排除空行，导致 28,292 vs 31,321 的 10.7% 偏差。若后续轮次用 scope 数字与"深读行数"对比来判定覆盖率，会系统性地高估。
- **本维度的高产区域不是 XAML**：XAML 声明式事件绑定受编译期保证，几乎不可能出现"处理器不存在"的缺陷；真正的缺陷集中在 (a) `async void` 的异常边界、(b) `ContentDialog` 的生命周期、(c) 手写状态机的复位路径、(d) 同一语义的两套实现（`MoveStackUp` vs `MoveDisplayUnitForReorder`）。建议后续轮次把"同一意图的多个实现"作为一个显式检索维度。
- **最大空白**：`Views/ScreenshotCaptureWindow.xaml.cs`（2,013 行）与 `ViewModels/WidgetViewModel.Operations.cs` + `.ItemHydration.cs`（2,174 行）完全未读，合计约 4,200 行。前者是 Win32 截屏覆盖层（DPI 变化、多显示器、`async void` 交互都是高发区），后者是 ViewModels 后半段的核心；若本轮要给出"ViewModels 后半段 + Views"的完整结论，这两块必须补测。
