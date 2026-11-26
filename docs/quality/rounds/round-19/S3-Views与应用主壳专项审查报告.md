# DeskBox Round 19 · S3 Views 层与应用主壳专项审查报告

| 项 | 值 |
| --- | --- |
| 审查编号 | Round 19 / S3 |
| 审查范围 | `src/DeskBox/Views/**`、`src/DeskBox/App.xaml.cs`、`src/DeskBox/App.Tray.cs`、`src/DeskBox/App.Aot*Smoke.cs` |
| 审查方式 | 纯静态（`read` + `Select-String`）。未运行应用、未 build、未 test、未执行被测代码 |
| 基线 | `git rev-parse --short HEAD` = `61213206`（`2026-10-25T14:23:08+08:00`），工作树有 246 项未提交变更，结论以工作树现状为准 |
| 禁读区遵守 | 未读取 `docs/quality/**` 下任何既有报告（含同轮 S1/S2/S4）；未修改任何源码或配置 |
| 报告编码 | UTF-8 无 BOM |

---

## 0 摘要

S3 范围合计约 75,000 行（Views ≈45,000、App 层 ≈30,000），是全仓库最大的一层。结论先给：

**这是一层工程质量明显高于平均的代码。** 我在这一层里没有找到 P0 或 P1。相反，我找到的多数「可疑点」在反向求证阶段被推翻了：132 处 `async void` 里绝大多数是薄包装，被调方法自带完整 `try/catch` + 用户可见反馈；文件删除走 Shell + `recycle: true` + owner HWND；窗口关闭路径的事件解绑、定时器释放、`XamlBindingHelper...Recycle()` 做得比多数商业代码更细；AOT 冒烟脚本断言的是磁盘真实状态与命名布尔，不是 `HResult >= 0`。

立案 5 条，全部落在**同一条根因链**上：`Views` 层把「失败必须让用户看见」这件事交给了 `App.OnUnhandledException`，而那个方法在启动生命线建立之后**只写日志、不告诉用户**。于是任何从 `async void` 逃逸的异常都变成「用户点了按钮，屏幕上什么也没发生」。三处具体出口（`ShowInfoDialogAsync`、恢复默认设置、组操作）都汇入这一个漏斗。

- P0：0
- P1：0
- P2：3（R19-S3-01 / 02 / 03）
- P3：2（R19-S3-04 / 05）
- §4 记录已排除候选 9 项，其中 3 项是审查过程中我自己先提出又亲手推翻的（含最初最强的「AOT 冒烟形式通过」假设）。

最值得复核的 3 条：**R19-S3-02**（33 处调用绕过了仓库自己为修崩溃而写的守卫）、**R19-S3-03**（破坏性操作部分生效且无反馈）、**R19-S3-01**（吞异常的决策点，是前两条的放大器）。

---

## 1 覆盖率声明

### 1.1 范围内文件清单与规模

Views 层共 **70** 个 `.cs` 文件（根目录 58 + `SettingsSections/` 11 + `Dialogs/` 1；其中 `WidgetWindowBase` 13 个 partial、`ContentWidgetWindow` 10 个 partial、`SettingsWindow` 18 个 partial）。App 层 35 个 `App*.cs`。行数取自 `Get-Content | Measure-Object -Line`，最大的 20 个：

| 文件 | 行数 |
| --- | --- |
| `Views/WidgetWindowBase.Collapse.cs` | 4964 |
| `Views/SearchPopupWindow.xaml.cs` | 4499 |
| `Views/ContentWidgetWindow.NativeDragDrop.cs` | 2055 |
| `Views/ScreenshotCaptureWindow.xaml.cs` | 2013 |
| `Views/ContentWidgetWindow.xaml.cs` | 1520 |
| `Views/SettingsWindow.Navigation.cs` | 1540 |
| `Views/ContentWidgetWindow.Commands.cs` | 1264 |
| `Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs` | 1126 |
| `Views/WidgetWindowBase.TitleAppearance.cs` | 1105 |
| `Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs` | 1042 |
| `Views/OnboardingWindow.xaml.cs` | 1003 |
| `Views/SettingsWindow.xaml.cs` | 960 |
| `Views/SettingsSections/DisplaySettingsSection.xaml.cs` | 913 |
| `Views/WidgetWindowBase.Interaction.cs` | 886 |
| `Views/WidgetWindowBase.Bounds.cs` | 823 |
| `Views/ScreenshotPinWindow.xaml.cs` | 764 |
| `Views/WidgetWindowBase.Backdrop.cs` | 679 |
| `Views/WidgetWindowBase.Grouping.cs` | 661 |
| `Views/SettingsWindow.StorageAndUpdates.cs` | 637 |
| `Views/ReleaseNotesWindow.xaml.cs` | 620 |

App 层：`App.xaml.cs` 7475、`App.AotManagedUiSmoke.cs` 1879、`App.Tray.cs` 1745、`App.AotMusicVolumeSessionMutationSmoke.cs` 939、`App.AotTodoNotificationActivationSmoke.cs` 935、`App.AotNativeDropSmoke.cs` 889、`App.AotTodoRecurrenceReminderSmoke.cs` 830、`App.AotTodoNotificationLifecycleSmoke.cs` 768、`App.AotTodoNotificationUserClickSmoke.cs` 751、`App.AotShellMoveSmoke.cs` 698、`App.AotRecycleBinSmoke.cs` 661、`App.AotMusicVolumeMutationSmoke.cs` 646、`App.AotLocalFilePersistenceSmoke.cs` 607、`App.AotGlancePersistenceSmoke.cs` 600、`App.AotHotkeySmoke.cs` 589、`App.AotTodoNotificationForwardingSmoke.cs` 585、`App.AotQuickAccessMutationSmoke.cs` 582、`App.AotWeatherSurfacePersistenceSmoke.cs` 565、`App.AotTodoPersistenceSmoke.cs` 508、`App.AotPickerClipboardSmoke.cs` 470、`App.AotShortcutSmoke.cs` 464、`App.AotMusicVolumeReadSmoke.cs` 457、`App.AotTodoNotificationSurfaceSmoke.cs` 450、`App.AotShellSmoke.cs` 379、`App.AotWeatherSettingsPersistenceSmoke.cs` 329、`App.Startup.cs` 324、`App.AotTodoAttachmentsPersistenceSmoke.cs` 324、`App.AotFilePropertiesSmoke.cs` 319、`App.AotQuickCapturePersistenceSmoke.cs` 299、`App.AotTodoStepsPersistenceSmoke.cs` 270、`App.QuiescenceWorkingSetTrim.cs` 152、`App.DiagnosticsBundle.cs` 135、`App.Screenshot.cs` 111、`App.ImmediateHiddenWorkingSetTrim.cs` 107、`App.DesktopOrganization.cs` 44。

### 1.2 深读清单（逐行阅读，非 grep）

| 文件 | 深读行区间 | 行数 |
| --- | --- | --- |
| `App.xaml.cs` | 305-435、442-491、516-540、855-954、1137-1299、1855-1964、6682-7024 | ≈920 |
| `App.Startup.cs` | 全文 | 324 |
| `App.Tray.cs` | 30-154、310-440、560-680、1276-1335、1660-1745 | ≈523 |
| `App.AotManagedUiSmoke.cs` | 850-900、1622-1646 | ≈80 |
| `App.AotMusicVolumeMutationSmoke.cs` / `AotShellMoveSmoke.cs` / `AotRecycleBinSmoke.cs` / `AotShellSmoke.cs` | 断言与守卫区段 | ≈240 |
| `Views/SearchPopupWindow.xaml.cs` | 233-301、464-518、3660-3764、3984-4106、4408-4490 | ≈300 |
| `Views/SettingsWindow.xaml.cs` | 306-314、427-504 | ≈90 |
| `Views/SettingsWindow.Maintenance.cs` | 60-130、550-592 | ≈115 |
| `Views/SettingsWindow.DataTools.cs` | 390-435 | 45 |
| `Views/SettingsWindow.DialogCoordination.cs` | 全文 | 64 |
| `Views/SettingsWindow.Navigation.cs` | 984-1086 | 103 |
| `Views/SettingsWindow.HotkeyAndAppearance.cs` | 60-209 | 150 |
| `Views/SettingsWindow.QuickCaptureColors.cs` | 1-90 | 90 |
| `Views/OnboardingWindow.xaml.cs` | 275-404 | 130 |
| `Views/WidgetWindowBase.cs` | 354-386 | 33 |
| `Views/WidgetWindowBase.Collapse.cs` | 955-1001、1762-1831、1893-1934、5328-5395 | ≈230 |
| `Views/ContentWidgetWindow.Commands.cs` | 1200-1301 | 102 |
| `Views/ContentWidgetWindow.WindowInteraction.cs` | 109-192 | 84 |
| `Views/ContentWidgetWindow.xaml.cs` | 971-983、1509-1565 | 80 |
| `ViewModels/SettingsViewModel.PreferenceCommands.cs` | 58-103（被调方取证） | 46 |

深读合计约 **3,100 行**（上表逐行阅读部分）。加上前序批次已逐行阅读但未逐条登记的文件（`ScreenshotCaptureWindow.xaml.cs`、`ScreenshotPinWindow.xaml.cs`、`GlanceWidgetSettingsSection.xaml.cs`、`DesktopOrganizationSettingsSection.xaml.cs`、`Dialogs/HotkeyRecorderDialog.xaml.cs`、`SettingsWindow.StorageAndUpdates.cs`、`SettingsWindow.CloudBackup.cs`、`ContentWidgetWindow.NativeDragDrop.cs`、`WidgetWindowBase.Interaction.cs`、`WidgetWindowBase.Backdrop.cs`），**深读总量估计 6,000–7,000 行**。

**明确声明：未达成 ≥10,000 行深读目标。** 见 §7 自评第 1 条。补足这一缺口的方式是 100% 模式扫描 + 对每个命中点读被调方法本体，而不是扩大逐行阅读面。

### 1.3 模式扫描矩阵（范围内每个文件 100% 覆盖）

| 模式 | 命中 | 处置 |
| --- | --- | --- |
| `async void` | Views 132、App 4 | 逐条读被调方法本体；确认多数为薄包装 → R19-S3-05 归并 |
| 空 `catch {}` | Views 0、App 2（`App.xaml.cs:876-878`、`950-952`，均在日志管线内部容错） | 不立案 |
| `catch` 后仅 `App.Log` | 见 R19-S3-01 同根位点 | 归入 R19-S3-01 |
| `ShowAsync(` | 35 | 全部定位 → R19-S3-02 |
| `ShowInfoDialogAsync(` | 34 命中 = 1 定义 + **33 调用点** | → R19-S3-02 |
| `ShowDialogWhenFreeAsync(` | 3（`StorageAndUpdates.cs:444/493/652`） | 对照证据 |
| `ContentDialog` | 与 `ShowAsync` 同集 | — |
| `DispatcherQueue.TryEnqueue` | 全量 | 未见异常路径问题 |
| 事件 `+=` / `-=` | 窗口关闭路径逐个核对 | 仅 1 处违例 → R19-S3-04 |
| `Dispose` | 窗口/服务释放点 | `SearchPopupWindow`、`ContentWidgetWindow`、`SettingsWindow` 关闭路径完整 |
| `lock` | `App.xaml.cs:855-954` 日志闸门等 | 无缺陷 |
| `static` 可变状态 | `s_compactHoverRecoveryTimer`、`s_startupLifelineEstablished`、`UiDispatcherQueue` 等 | `s_compactHoverRecoveryTimer` 已证自清理（§4-E3） |
| 路径字符串拼接 | `ContentWidgetWindow.NativeDragDrop.cs`、`SearchPopupWindow.xaml.cs` | 未见拼接用户输入构造删除路径 |
| `x:Bind` / `DataTemplate` 空引用 | `SettingsWindow.xaml.cs:495` 的 `XamlBindingHelper.GetDataTemplateComponent(section)?.Recycle()` 已用 `?.` | 无缺陷 |

### 1.4 未覆盖与受限说明

1. **`App.Aot*Smoke.cs` 中 13 个 phase-helper 文件未逐行深读**（约 8,000 行）。已确认它们不是独立入口而是 `App.AotManagedUiSmoke.cs` 的阶段抓取助手，并抽读了 4 个文件的断言区段。剩余部分为场景脚本，静态审查收益低。
2. **`WidgetWindowBase.Collapse.cs` 4,964 行中仅深读约 230 行**，其余依赖模式扫描。该文件是全层最大单体，含大量几何/动画代码，是后续轮次的优先深读对象。
3. **跨层依赖未展开**：`NativeDropMaterializationWorker.CleanupVirtualDropDirectories`、`FileService.DeleteEntriesWithShellAsync`、`BackupSettingsViewModel.RefreshSnapshotsAsync`、`SettingsService.SaveAsync` 均在 `Services/`/`ViewModels/`（S4 范围），本次只按其注释与调用契约采信，未验证其内部实现。
4. 未读取 `docs/quality/**`，故本报告与同轮其它 SubAgent 的结论**没有交叉核对**，重复或冲突需在汇总阶段处理。

---

## 2 缺陷清单

### R19-S3-01 未处理异常在生命线建立后被完全静默吞没，用户无任何可见反馈

| 项 | 内容 |
| --- | --- |
| 级别 | **P2** |
| 置信度 | **高**（代码路径唯一，无分支歧义） |
| 位点 | `src/DeskBox/App.xaml.cs:6986-7000`（`OnUnhandledException`）、`src/DeskBox/App.xaml.cs:7010-7024`（`RegisterGlobalExceptionBackstops`） |

**触发**：应用已完成启动、托盘/挂件/热键任一可用（`IsStartupLifelineEstablished == true`）之后，任何未处理异常到达 `Application.UnhandledException`。这是常态而非边角：Views 层 132 处 `async void` 事件处理器中，凡被调方法未自带 `try/catch` 者（见 §2 R19-S3-05 同根位点）都会走到这里。

**代码事实**：

```csharp
// App.xaml.cs:6986-7000
Log($"Unhandled exception: {e.Exception}");
e.Handled = true;                                  // ← 先吞
if (!IsStartupLifelineEstablished)                 // ← 只有这一支上报用户
{
    FailStartup("unhandled exception before the startup lifeline was established", e.Exception);
}
```

`RegisterGlobalExceptionBackstops` 两个钩子同样只写日志：`TaskScheduler.UnobservedTaskException` → `Log(...)` + `e.SetObserved()`；`AppDomain.CurrentDomain.UnhandledException` → `Log(...)`。注释自陈 `DEF-021 / EXC-02` "log-and-leave-trail only"。

**影响**：进程带伤继续运行，用户侧表现为「点了没反应」。具体可观测后果举例：`SettingsWindow.HotkeyAndAppearance.cs:193 ResetGlobalHotkeyButton_Click` 在对话框抛出时跳过 `:207-208` 的状态刷新 → 热键已重置但界面仍显示旧值；`:162 DesktopDoubleClickToggle_Toggled` 同理，开关停在 `IsOn=true` 而服务实际未启用。两者都不给用户任何提示。

**根因**：`Handled = true` 与「上报用户」被写成互斥分支。`e.Handled = true` 本身是正确决策（不能让运行时拆进程），但紧接着的可见性上报被错误地绑定到 `!IsStartupLifelineEstablished` 条件上，而该条件的语义是「启动失败要走致命路径」，与「运行期异常要告知用户」无关。方法自己的 XML 注释写着 *"the runtime must not tear the process down while the fatal path reports the failure to the user"*，实现与注释不符。

**这不是本仓库的既定政策**，反证在同一文件里：`App.xaml.cs:1902-1939`（`OnLaunched` 的 catch）对生命线之后的失败调用 `ShowStartupFailureNotification(startupPhase, ex)`（`:1948+`，先 `_nativeNotificationService?.TryShow` 再回落托盘 balloon）；`App.xaml.cs:4215-4238`（`OnSettingsPersistenceFailed`）经 `ShowSettingsNotification` 弹 toast 并做 5 分钟节流。注释明确标注 `DEF-020 (EXC-01)`、`ST-01`、`R1-062`，说明「失败必须用户可见」是仓库的显式契约。`OnUnhandledException` 是这条契约的唯一破口。

**修法**：在 `e.Handled = true` 之后、`!IsStartupLifelineEstablished` 判断之前，插入节流的用户可见上报，复用既有通道：

```csharp
e.Handled = true;
if (IsStartupLifelineEstablished)
{
    TryReportUnhandledExceptionToUser(e.Exception);   // 节流 + native toast + 托盘回落
}
else
{
    FailStartup("unhandled exception before the startup lifeline was established", e.Exception);
}
```

`TryReportUnhandledExceptionToUser` 应直接复用 `ShowSettingsNotification` 的节流骨架（5 分钟窗口 + `_nativeNotificationService?.TryShow` → `_trayIcon.ShowNotification` 两级回落 + 全 `catch`），并带一个「打开日志目录」的动作。不要在这里弹 `ContentDialog`：此时不保证有可用 XamlRoot，且对话框本身可能是异常源（见 R19-S3-02）。

**同根位点**：`App.xaml.cs:7010-7024` 两个 backstop（同一决策：只记日志）；Views 层所有「转调方法无 try/catch」的 `async void`（§2 R19-S3-05 清单）都以此为最终归宿。

**取证**：`read App.xaml.cs 6980-7030`；`read App.xaml.cs 1855-1964`（对照 `ShowStartupFailureNotification`）；`Select-String -Path src\DeskBox\App.xaml.cs -Pattern 'Handled = true|IsStartupLifelineEstablished'`。

---

### R19-S3-02 `ShowInfoDialogAsync` 缺 XamlRoot 守卫、无 catch，且 33 处调用绕过仓库为修崩溃而写的 `ShowDialogWhenFreeAsync`

| 项 | 内容 |
| --- | --- |
| 级别 | **P2** |
| 置信度 | **高**（同一文件内两个同类方法的守卫不一致，可直接对比） |
| 位点 | `src/DeskBox/Views/SettingsWindow.DataTools.cs:418-434`（缺守卫的方法）、`:394-416`（有守卫的兄弟方法 `ConfirmManagedStorageActionAsync`）、`src/DeskBox/Views/SettingsWindow.DialogCoordination.cs:18-64`（未被使用的守卫） |

**代码事实**：

```csharp
// SettingsWindow.DataTools.cs:418-434 —— 无 XamlRoot 判空、无 try/catch、不排队
private async Task ShowInfoDialogAsync(string title, string message)
{
    var dialog = new ContentDialog
    {
        XamlRoot = SettingsRoot.XamlRoot,      // ← 可能为 null，直接赋给 ContentDialog
        ...
    };
    await dialog.ShowAsync();                  // ← 可能抛 InvalidOperationException / COMException
}
```

同文件 `:394-416` 的 `ConfirmManagedStorageActionAsync` 在 `SettingsRoot.XamlRoot is null` 时 `return false;`（`:396-399`）——**同一个类里，一个方法守卫、另一个不守卫**。

`SettingsWindow.DialogCoordination.cs:18-64` 的 `ShowDialogWhenFreeAsync` 是专门为此写的：`SettingsRoot.XamlRoot is null` → 返回 `ContentDialogResult.None`；重试 12 次、每次间隔 250 ms；catch `InvalidOperationException` 与 `catch (COMException ex) when (ex.HResult == unchecked((int)0x80000019))`，注释直接引用现场日志 *"field log 2026-10-14 08:23"*。**全仓只有 3 处使用它**（`SettingsWindow.StorageAndUpdates.cs:444/493/652`），而 `ShowInfoDialogAsync` 有 **33 处调用点**（`Select-String -Recurse` 实测 34 命中，减去 1 处定义）。

**触发**（两条独立路径，任一成立即触发）：
1. 设置窗口正在隐藏/关闭（`SettingsWindow.xaml.cs:427-448` 的 `AppWindowClosing` 是 `args.Cancel = true` + `Hide()`，窗口对象仍在，`XamlRoot` 在窗口不可见/重挂载期间可为 null），此时某个后台完成回调走到 `ShowInfoDialogAsync`；
2. 已有另一个 `ContentDialog` 打开（WinUI 同 `XamlRoot` 只允许一个），`ShowAsync` 抛 `InvalidOperationException`（"Only a single ContentDialog can be open at any time"）或 `0x80000019`。

**影响**：异常从 `await dialog.ShowAsync()` 逃逸 → 沿调用栈进入 async void 处理器 → 被 R19-S3-01 静默吞掉。用户点了按钮，**既没有对话框，也没有任何错误提示**。更糟的是调用点常常在对话框之后还有状态刷新语句，这些语句被整段跳过：

- `SettingsWindow.HotkeyAndAppearance.cs:185-190`：对话框抛出 → `:190 RefreshGlobalHotkeyControls()` 不执行 → 开关显示的状态与 `DesktopDoubleClickActivationService` 实际状态不一致；
- `SettingsWindow.HotkeyAndAppearance.cs:202-208`：同上，`:207-208` 被跳过；
- `SettingsWindow.Maintenance.cs:128`（重启动失败提示）：提示丢失，用户不知道为什么没有重启；
- `SettingsWindow.Maintenance.cs:91/115`（拖放权限修复的两处对话框）：修复动作已在 `:72` 执行，但「需要重启」的告知丢失，用户以为修复无效。

**根因**：对话框调用被当成「不会失败的操作」。仓库已经认识到它会失败并写了 `ShowDialogWhenFreeAsync`，但那个守卫被放在了「知道这件事的人」手里，而 `ShowInfoDialogAsync` 这个最常用的便捷封装没有接入它。缺陷是**守卫与被守卫对象分离**，不是缺少守卫。

**修法**（三选一，按代价递增）：
1. 最小改动：给 `ShowInfoDialogAsync` 加 `if (SettingsRoot.XamlRoot is null) { App.Log(...); return; }` + 包一层 `catch`，catch 内 `App.Log` 并（可选）`ShowTransientStatus`。这修掉「逃逸到 async void」，但用户在冲突时仍然看不到消息。
2. 推荐：让 `ShowInfoDialogAsync` 内部改走 `ShowDialogWhenFreeAsync(() => BuildInfoDialog(title, message))`，把 33 处调用一次性纳入重试与 catch。`ShowDialogWhenFreeAsync` 已返回 `ContentDialogResult`，信息框只关心「是否显示过」，语义兼容。
3. 彻底：把 `ShowDialogWhenFreeAsync` 提升为 Settings 窗口内**唯一**的 `ShowAsync` 出口，`ShowInfoDialogAsync`、`ConfirmManagedStorageActionAsync` 与 5 处裸 `dialog.ShowAsync()`（`Maintenance.cs:91/115/511/584`、`Navigation.cs:1081`）全部改为经它调度；`QuickCaptureColors.cs:73` 调用的是共享颜色编辑器 `QuickCaptureClipboardColorEditor.ShowAsync`，需单独评估（不在本条的调用面内）。

**同根位点**（33 处 `ShowInfoDialogAsync` 调用，逐文件实测行号）：`SettingsWindow.CloudBackup.cs:522/550`（2）、`SettingsWindow.DataTools.cs:309/316/327/351/358/381/388`（7）、`SettingsWindow.HotkeyAndAppearance.cs:185/202/459`（3）、`SettingsWindow.Maintenance.cs:46/54/128/137/169/179/207/276/286/304/330/346/379/415/524`（15）、`SettingsWindow.StorageAndUpdates.cs:254/265/299/466/547/556`（6）。另有 5 处裸 `await dialog.ShowAsync()` 同样绕过守卫：`Maintenance.cs:91`、`Maintenance.cs:115`、`Maintenance.cs:511`、`Maintenance.cs:584`、`Navigation.cs:1081`。

**取证**：`read SettingsWindow.DataTools.cs 390-435`；`read SettingsWindow.DialogCoordination.cs 1-64`；`Select-String -Pattern 'ShowInfoDialogAsync\(' -Path src\DeskBox\Views\*.cs`；`Select-String -Pattern 'ShowDialogWhenFreeAsync' -Path src\DeskBox\Views\*.cs`（仅 3 处使用 + 1 处定义）。

---

### R19-S3-03 恢复默认设置失败时部分生效、不持久化、且无任何用户反馈

| 项 | 内容 |
| --- | --- |
| 级别 | **P2**（若现场日志显示该路径被高频触发，可升级 P1：用户偏好实际丢失） |
| 置信度 | **高**（`try/finally` 无 `catch` 是静态可见事实；抛出点与语句顺序均可定位） |
| 位点 | `src/DeskBox/Views/SettingsWindow.Maintenance.cs:563-590`（async void 调用方）、`src/DeskBox/ViewModels/SettingsViewModel.PreferenceCommands.cs:62-101`（被调方，`try/finally` 无 `catch`） |

**代码事实**：

```csharp
// SettingsWindow.Maintenance.cs:563-590
private async void RestoreDefaultSettingsButton_Click(object sender, RoutedEventArgs e)
{
    ...
    if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;   // :584 无 catch
    await ViewModel.RestoreDefaultPreferencesAsync();                       // :589 无 catch
}

// SettingsViewModel.PreferenceCommands.cs:62-101
public async Task RestoreDefaultPreferencesAsync()
{
    _isRestoringDefaults = true;
    SuppressAppearanceNotifications = true;
    DeferAppearancePersistence = false;
    try
    {
        SettingsService.ApplyDefaultPreferences(_settingsService.Settings);   // :70 内存已改
        ApplySettingsSnapshot();                                              // :71
        IconHelper.ClearAllThumbnailCaches();                                 // :72 全局缓存已清
        if (App.Current is { } app) { app.ResizeGuideOverlay.IsSnapEnabled = ...; }   // :74-79
        if (App.Current?.GlobalHotkeyService is { } hk) { await hk.RefreshRegistrationAsync(); }  // :85 可抛
        App.Current?.UpdateTrayIcon();                                        // :88
        RefreshGlobalHotkeyState();                                           // :89
        _themeService.RefreshAppearance();                                    // :90
        RefreshAccentPreview();                                               // :91
        await _settingsService.SaveAsync();                                   // :92 唯一落盘点
        _quickCaptureSettings.RefreshFromSettings();                          // :93
        _settingsService.NotifyAppearancePreviewNow();                        // :94
    }
    finally                      // ← 没有 catch
    {
        SuppressAppearanceNotifications = false;
        _isRestoringDefaults = false;
    }
}
```

**触发**：`:85 RefreshRegistrationAsync()` 抛出（该调用被注释标注为「reserved-hook handshake，同步路径会阻塞约 1.5 s」，属注册表/钩子交互，是最典型的可失败点），或 `:92 SaveAsync()` 抛出，或 `:88-91` 中任一 UI 刷新抛出。

**影响**：异常一路逃到 async void → 被 R19-S3-01 吞掉。此时系统处于三方不一致状态：

| 维度 | 状态 |
| --- | --- |
| 内存中的 `Settings` | **已复位为默认值**（`:70`） |
| 磁盘上的 `settings.json` | **仍是用户原配置**（`:92` 未执行） |
| 用户看到的界面 | 主题/强调色/托盘图标可能已按默认值刷新（`:88-91` 部分执行），但**没有任何错误提示** |

后果分两种：(a) 用户以为恢复成功并继续使用 → 下次启动配置「变回」旧值，表现为「设置自己恢复了」，用户会怀疑保存功能坏了；(b) 用户以为没生效又点一次 → 若再次失败，同一状态反复，且 `IconHelper.ClearAllThumbnailCaches()` 每次都被重复执行。此外 `:85` 抛出的场景下全局热键处于「已注销但未重新注册」的中间态（`RefreshRegistrationAsync` 的语义），热键可能整个会话失效而无提示。

**根因**：把「应用默认值」和「持久化」写成同一个 try 块，却只给 `finally` 不给 `catch`。`finally` 只负责复位两个标志位，不复位已改动的内存设置，也不告知用户。这是「有事务意识、无回滚路径」的典型形态。

**修法**：
1. 调用方加 try/catch 是治标（用户能看见了，但状态仍不一致）。
2. 推荐治本：在 `RestoreDefaultPreferencesAsync` 内部捕获，失败时**回滚内存设置到快照**再上报。函数开头已调用 `ApplySettingsSnapshot()`，说明快照机制存在；应在 `:70` 之前抓一份旧设置（或直接复用 `SettingsService` 的既有快照/`Clone`），catch 内还原 + `ApplySettingsSnapshot()` + `_themeService.RefreshAppearance()` + `RefreshGlobalHotkeyState()`，然后把异常**重新抛出**给调用方，由调用方用 `ShowInfoDialogAsync` 告知「恢复默认设置失败，已回滚」。
3. 顺序优化（低风险、独立收益）：把 `:92 SaveAsync()` 提前到 `:88-91` 的 UI 刷新之前，让「磁盘已落盘」先于「界面已变」。这样即使后续 UI 刷新失败，内存与磁盘仍一致，只剩视觉不同步。

**同根位点**：`SettingsWindow.Maintenance.cs:589` 是唯一调用点；同类「破坏性操作 + 无 catch」还有 `SettingsWindow.Navigation.cs:1086`（`DissolveWidgetGroupContainingAsync`，解散组不可撤销）与 `SettingsWindow.Maintenance.cs:511` 之后的快照删除路径。

**取证**：`read SettingsWindow.Maintenance.cs 550-592`；`read ViewModels/SettingsViewModel.PreferenceCommands.cs 58-103`；`Select-String -Pattern 'RestoreDefaultPreferencesAsync' -Path src\DeskBox\**\*.cs`（定义 1 处、调用 1 处）。

---

### R19-S3-04 `_overlayDragCuePollTimer` 从不解除 Tick 订阅也不置空，违反本文件自己的定时器释放契约

| 项 | 内容 |
| --- | --- |
| 级别 | **P3**（内存滞留，非用户可见故障） |
| 置信度 | **中高**（代码事实确定；「滞留」依赖本文件注释所述的 WinRT timer 根引用行为，该行为由仓库自己以注释形式断言） |
| 位点 | `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:85`（字段）、`:1769-1781`（创建）、`:1816-1820`（唯一释放点） |

**代码事实**：

```csharp
// :85
private DispatcherQueueTimer? _overlayDragCuePollTimer;

// :1769-1781 —— 只创建一次，Tick 用闭包捕获 this
if (_overlayDragCuePollTimer is null)
{
    var timer = DispatcherQueue.CreateTimer();
    timer.IsRepeating = true;
    timer.Interval = TimeSpan.FromMilliseconds(OverlayDragCuePollIntervalMs);
    timer.Tick += (_, _) => OverlayDragCuePollTimer_Tick();   // ← 闭包持有 this
    _overlayDragCuePollTimer = timer;
}

// :1816-1820 —— 唯一的停止方法
private void StopOverlayDragCuePoll()
{
    _overlayDragCuePollTimer?.Stop();      // ← 只 Stop：不解绑 Tick、不置 null
    _overlayDragCueOutsideStreak = 0;
}
```

`StopOverlayDragCuePoll` 的全部 5 个调用点（`:981` 关闭路径 `CleanupWidgetCollapse`、`:1659`、`:1792`、`:1811`、`:1818` 自身）都只让它 `Stop()`。关闭路径 `WidgetWindowBase.cs:369 → Collapse.cs:981` 之后，字段仍指向一个 `Tick` 订阅着 `this` 的 `DispatcherQueueTimer`，而该 timer 由线程级 `DispatcherQueue` 持有（其寿命长于任何挂件窗口）。

**为什么这是缺陷而不是风格问题**：同一文件在 `:5349-5352` 用注释明确写下了契约：

> *"Stopping a WinRT timer is not enough to release its managed event source; … another timer and COM wrapper rooted for the rest of the process"*

并据此实现了 `OwnedOneShotDispatcherTimer : IDisposable`（`:5354-5395`），其 `Dispose` 做三件事：`Stop()` + `Tick -=` + 置 null。5 个兄弟释放方法全部遵守该契约：`WidgetWindowBase.Interaction.cs:195-206 ReleaseTopMostSafetyTimer`、`WidgetWindowBase.Backdrop.cs:449-460 StopInactiveBackdropCleanupTimer`、`:749-760 StopBackdropRefreshTimer`、`ContentWidgetWindow.xaml.cs:971-983 ReleaseAutoRestoreTimer`、`ContentWidgetWindow.NativeDragDrop.cs:243-253 ReleaseNativeFileDropRegistrationTimer`。**`_overlayDragCuePollTimer` 是唯一违例点**——同文件同一契约下 6 个定时器，5 个合规、1 个不合规。

**影响**：触发过 overlay drag cue 的挂件窗口（拖动进入叠加层拖拽提示区的那些）在 `Close()` 后其整棵 XAML 视觉树与内容宿主无法被回收，每个窗口滞留一次，随使用时长累积。属内存增长而非功能失效，故判 P3。

**修法**：把 `StopOverlayDragCuePoll` 改为完整释放，或新增 `ReleaseOverlayDragCuePoll()` 并在 `CleanupWidgetCollapse`（`:981`）处调用：

```csharp
private void StopOverlayDragCuePoll() => _overlayDragCuePollTimer?.Stop();

private void ReleaseOverlayDragCuePoll()
{
    if (_overlayDragCuePollTimer is { } timer)
    {
        timer.Stop();
        timer.Tick -= OnOverlayDragCuePollTick;   // 需把 lambda 提为具名方法才能解绑
        _overlayDragCuePollTimer = null;
    }
    _overlayDragCueOutsideStreak = 0;
}
```

注意 lambda 形式无法解绑，必须把 `:1774` 的 `timer.Tick += (_, _) => OverlayDragCuePollTimer_Tick();` 改成 `timer.Tick += OnOverlayDragCuePollTick;` 并新增具名方法。关闭路径 `:981` 改调 `ReleaseOverlayDragCuePoll()`。

**同根位点**：无第二处（其余 5 个定时器均合规，已逐个核对）。

**取证**：`read WidgetWindowBase.Collapse.cs 1762-1831`；`Select-String -Pattern '_overlayDragCuePollTimer|StopOverlayDragCuePoll' -Path src\DeskBox\Views\WidgetWindowBase.Collapse.cs`（输出 5 个调用点、0 处 `Tick -=`）；`read WidgetWindowBase.Collapse.cs 5328-5395`（自有契约实现）。

---

### R19-S3-05 async void 事件处理器漏斗：多处转调路径无任何异常出口

| 项 | 内容 |
| --- | --- |
| 级别 | **P3**（多数动作在抛出前已完成，损失的是后续刷新与提示；个体影响有限，但面广） |
| 置信度 | **高**（每个位点均已读被调方法本体，非仅 grep） |
| 位点 | 见下「已确认无出口位点」表 |

**方法说明**：Views 层 132 处 `async void` 中，绝大多数是薄包装，被调方法自带完整 `try/catch` + 用户可见反馈（例：`OnboardingWindow.xaml.cs:291/307` → `CompleteOnboardingAsync`（`:312-352`）全 try/catch 并在失败时重新启用按钮 + 弹对话框；`SearchPopupWindow.xaml.cs:233/242` → `DispatchShowPopupAsync`(253-280) → `ShowPopupSafelyAsync`(287-301) 双层 catch）。这些**不立案**。下表只列「读完被调方法本体后确认整条链无 `catch`」的位点。

**已确认无出口位点**：

| 位点 | 被调方法 / 缺失的出口 | 用户侧后果 |
| --- | --- | --- |
| `SettingsWindow.Navigation.cs:984` MoveUp / `:1008` MoveDown / `:1032` RemoveMember | 直接 `await manager.ReorderWidgetGroupMemberAsync(...)` / `RemoveWidgetFromGroupAsync(...)`，无 try | 操作失败时列表不刷新，用户看到「点了没动」 |
| `SettingsWindow.Navigation.cs:1053` DissolveWidgetGroup | `:1081` 裸 `ShowAsync()`；`:1086` `await manager.DissolveWidgetGroupContainingAsync(memberId)` 无 try | 解散组失败（不可撤销操作）无提示，列表陈旧 |
| `SettingsWindow.Maintenance.cs:563` RestoreDefaultSettings | 见 R19-S3-03（独立立案） | — |
| `SettingsWindow.Maintenance.cs:65` RepairDragDropPermission | `:91`、`:115` 两处裸 `ShowAsync()` | 修复已执行（`:72`）但「需重启」告知丢失 |
| `ContentWidgetWindow.WindowInteraction.cs:109` RootGrid_PreviewKeyDown | `await fileSurface.TryHandleClipboardShortcutAsync(e)` 无 try | 剪贴板操作失败时快捷键静默失效 |
| `App.Tray.cs:596-611` 全部托盘菜单项 | `item.Click += async (_, _) => await RunInteractionOnceAsync();`；`RunTrayMenuActionAsync`(`:1283-1295`) 无 try | 任一托盘动作抛出即静默；这是**所有**托盘项的唯二绑定入口（7 个固定项 `:47/59/69/81/91/102/112` + 动态创建项 `:579`） |

**影响**：单条都是「一次点击无响应」，不破坏数据。但托盘漏斗的面最大：`AttachTrayMenuItemInteraction` 是 10 个菜单项的共同入口，其中「退出」「设置」「新建文件夹映射」等关键动作都经过它，任何一次抛出都不会留下用户可见痕迹。

**根因**：与 R19-S3-01 同根——「最外层一定有人兜底」的假设，而那个兜底恰好不通知用户。因此这不是「忘记写 try」，而是「依赖了一个不汇报的兜底」。

**修法**：优先修 R19-S3-01（一处改动覆盖全部位点）。若还要纵深防御，在 `AttachTrayMenuItemInteraction` 的 lambda 内加 catch + `App.Log` + 托盘 balloon，因为它是唯一漏斗、改动面最小、收益最大。`Navigation.cs` 的四个组操作建议改为 `RunGuardedAsync`（该方法已存在于 `SettingsWindow.DataTools.cs:26`，同 partial 类内可直接调用）。

**取证**：`read SettingsWindow.Navigation.cs 984-1086`；`read App.Tray.cs 30-154` + `1276-1335`；`read ContentWidgetWindow.WindowInteraction.cs 109-192`；`Select-String -Pattern 'RunGuardedAsync' -Path src\DeskBox\Views\*.cs`。

---

## 3 观察项

不构成缺陷，但值得记录，供后续轮次判断是否需要动作。

**O1 `SettingsWindow` 的「隐藏而非关闭」模型与对话框生命周期耦合脆弱。** `SettingsWindow.xaml.cs:427-448` 的 `AppWindowClosing` 做 `args.Cancel = true` + `Hide()`，并显式调用 `HotkeyRecorderDialog.ShutdownActiveRecorder()`，注释说明原因：隐藏窗口不会关闭已打开的 `ContentDialog`，而热键录制器的键盘钩子唯一卸载点是其 `Closing` 事件，不强制关闭会让全局钩子继续吞输入。这个处理是对的，但它依赖「每个可能长期打开的对话框都要在隐藏时被显式关闭」这一人工约定——新增对话框时容易漏。建议把「隐藏时关闭活动对话框」做成一个集中注册表而非逐处调用。

**O2 `SettingsWindow.DialogCoordination.cs` 的注释引用了一条真实现场日志（`2026-10-14 08:23`），说明对话框冲突已实际发生过。** 这让 R19-S3-02 从「理论风险」升级为「已发生过且只修了 3 个调用点」。

**O3 AOT 冒烟脚本的断言强度高于预期。** 我原本预期「只断言 `HResult >= 0`」，实际相反：`RequireAotManagedUi`（`App.AotManagedUiSmoke.cs:1622-1634`）在不满足时 `throw new InvalidOperationException(error)`，失败会写 `Success=false / State="Failed" / Error=ex.ToString()`；`App.AotMusicVolumeMutationSmoke.cs:434-459` 同时断言 `Success && Status==0 && 三个 HResult>=0 && 相位掩码 == 0x0F && 音量在 [0,1]`，`:385-400` 还断言恢复后音量回到原值且 recovery intent 文件已删除；`App.AotShellMoveSmoke.cs:333-375`、`App.AotRecycleBinSmoke.cs:254-286/453-507` 断言 `File.Exists` / `Directory.Exists` / `MatchedCount` 等磁盘真实状态。唯一可挑剔的是 `>= 0` 会放过 `S_FALSE(1)`，但同处有 `Status == 0` 与值断言兜底。

**O4 27 个 AOT partial 全部包在 `#if DESKBOX_NATIVE_AOT` 内，14 个由 `App.xaml.cs:1886-1899` 在 `#if DESKBOX_NATIVE_AOT && DESKBOX_AOT_SMOKE_HARNESS` 下启动，其余 13 个是 `App.AotManagedUiSmoke.cs` 的阶段抓取助手（非独立入口）。** 因此「未接线的冒烟代码 = 死代码」的判断不成立。真正的风险是反向的：`DESKBOX_AOT_SMOKE_HARNESS` 与 `DESKBOX_NATIVE_AOT` 是两个独立开关，若发布脚本只定义后者，冒烟入口整体不编译——建议在发布审计里加一条 grep 断言（`scripts/publish-aot-audit.ps1` 已有类似机制）。

**O5 `App.Tray.cs` 的 `TrayContextMenuModePolicy`（`:1676-1710`）连续 2 次 SecondWindow 宿主失败后会话级永久降级到原生 `PopupMenu`。** 降级是单向的（无恢复路径），对长会话用户意味着托盘菜单视觉降级一直持续到重启。属有意取舍（注释说明），记录备查。

**O6 `App.Startup.cs` 的启动编排质量高**：`StartupWatchdogStallMs = 90_000`、`StartupFailureGraceMs = 20_000`、`TrayCreationMaxAttempts = 15`；`FailStartup` 用 `Interlocked.Exchange` 防重入，无人值守启动（`s_startupLaunchQuietExit`）走 `Environment.Exit(1)` 而不弹模态框；`EnsureStartupProducedUsableSurfaceAsync` 依次判定托盘 → 挂件数 → 热键注册，全不满足才判失败。未发现缺陷，记录为正面基线。

**O7 `SearchPopupWindow.xaml.cs:3724-3757` 的删除实现值得记录为正面范例**：走 Shell（`fileService.DeleteEntriesWithShellAsync(paths, recycle: true, _hwnd)`）带 owner HWND，让系统原生确认框按用户自己的 Explorer 设置决定回收站/永久删除；注释解释了为何废弃自绘对话框（「那个对话框承诺回收站，而底层标志在没有回收站的卷上会静默降级为永久删除」）。这是本层数据安全设计的最好一处。

---

## 4 契约与架构隐患（含已排除候选）

本节记录审查过程中提出并**被自己推翻**的候选，以及虽未立案但属于架构层面的隐患。推翻依据全部落在代码事实上，供 grep 复核。

### 4.1 已排除候选（E1–E9）

**E1「AOT 冒烟脚本只断言 `HResult >= 0`，属形式通过」——推翻。**
最初假设：30 个 `App.Aot*Smoke.cs`（≈13,000 行）是走过场的冒烟脚本。实际：`RequireAotManagedUi`（`App.AotManagedUiSmoke.cs:1622-1634`）是抛异常式断言；`App.AotMusicVolumeMutationSmoke.cs:434-459`、`:385-400`、`App.AotShellMoveSmoke.cs:333-375`、`App.AotRecycleBinSmoke.cs:254-286/453-507` 断言真实磁盘状态与值域。**推翻**。

**E2「13 个 `App.Aot*Smoke.cs` 没有 `Start…IfRequested` 入口 = 未接线死代码」——推翻。**
实际：它们是 `App.AotManagedUiSmoke.cs` 的 phase helper（例 `App.AotRecycleBinSmoke.cs:12 CaptureAotManagedUiRecycleBinAsync(AotManagedUiSmokeResult result, string phase)`），由 `:850-866` 按 scenario 分派。**推翻**。

**E3「`s_compactHoverRecoveryTimer` 是静态定时器，跨窗口共享，必然泄漏」——推翻。**
实际：`CompactHoverRecoveryTimer_Tick`(1893-1912) + `PruneCompactHoverRecoveryTargets()`(1914-1934) 在目标列表（`WeakReference` 列表）清空时执行 `timer.Stop(); timer.Tick -= CompactHoverRecoveryTimer_Tick; s_compactHoverRecoveryTimer = null;`，且目标以弱引用持有。**推翻**（对照组：R19-S3-04 的实例定时器反而不合规）。

**E4「`SearchPopupWindow.ShowPopup` / `ShowPopupWithQuery` 是 async void 且无 try」——推翻。**
实际：`:233-301` 全部转 `DispatchShowPopupAsync`(253-280)（try/catch）→ `_ = ShowPopupSafelyAsync`(287-301)（try/catch + `App.Log("[SearchPopup] Open failed: ...")` + 重聚焦）。**推翻**。

**E5「`SearchPopupWindow` 的附加/保存按钮无异常保护」——推翻。**
实际：`:4408-4440` 的 `AttachSelectedButton_Click` / `SaveSelectedButton_Click` 均有 try/catch + `ShowTransientStatus("Search.Action.FileOperationFailed")`。**推翻**（此为早期 grep 清单的误报）。

**E6「`OpenUacSettingsButton_Click` / `OpenStartupAppsSettingsButton_Click` 无保护」——推翻。**
实际：`Platform/Win32Helper.cs:3395-3398 OpenFile` → `OpenFileOrChooseApp`，后者在 `:3390-3392` 内部 catch 并 `return false`；`SettingsWindow.Startup.cs:29-47 OpenStartupAppsSettingsAsync` 全 try/catch。**推翻**。

**E7「托盘菜单的单发保护 `TrayMenuInteractionGate` 会在长任务期间重入」——推翻。**
实际：`App.Tray.cs:1719-1745` 的 `TryEnter()` 用 `Interlocked.Exchange` 后立即 `_scheduleReset(Reset)` 经 `UiDispatcherQueue.TryEnqueue`；`Click` 与 `Command` 在同一 dispatch 内背靠背触发，Reset 排在队列之后，单发语义成立；且菜单项点击即关闭 flyout，双击不可达。属有意取舍，非缺陷。**推翻**。

**E8「`NativeDragDrop` 的临时文件清理会删用户文件」——推翻。**
实际：`ContentWidgetWindow.NativeDragDrop.cs:2047-2053 CleanupNativeTemporaryDropFiles` 委托 `NativeDropMaterializationWorker.CleanupVirtualDropDirectories(paths)`，据注释有「temp-root 白名单」。调用点均传 `refusedPaths` / `temporaryPaths` / `failedLaunchPaths` / `ownedPaths`（`:1297/1319/1324/1507/1534/1564/1762/1857/1897/1975`），来源是本次拖拽产生的物化路径。**推翻**（白名单实现位于 Services 层，超出 S3 范围，已在 §1.4 声明）。

**E9「`OnboardingWindow` 的 Next/Skip 是 async void 且无 try」——推翻。**
实际：`:312-352 CompleteOnboardingAsync` 全 try/catch，进入即禁用 6 个 toggle + Next/Back，catch 内 `App.Log` + 重新启用 + `ShowOnboardingCompleteFailedDialogAsync()`（`:354-375`，再套一层 catch 兜底 `Close()`）。**推翻**。

### 4.2 未立案的架构隐患

**A1 异常上报责任被集中到单点，而该点不汇报。** R19-S3-01/02/03/05 是同一条链的四个断面：Views 层普遍不写 `try/catch`（因为「有全局兜底」），全局兜底只写日志（因为「有启动失败路径」），启动失败路径只在生命线之前生效。任何一环改变都会让其余三环的表现一起变。建议把「未处理异常的可见性」当作一条显式契约写进 `docs/architecture/`，并加一条静态检查（`async void` 的 body 或其直接被调方法必须存在 `catch`，或必须调用 `SafeFireAndForget` / `RunGuardedAsync`）。目前 `RunGuardedAsync` 有**三份独立私有副本**（`SettingsWindow.DataTools.cs:26`、`DesktopOrganizationSettingsSection.xaml.cs:146`、`GlanceWidgetSettingsSection.xaml.cs:75`），语义相同实现各写一遍，是这类契约缺失的典型症状——应收敛为一个共享 helper。

**A2 对话框调度契约分裂。** `ShowDialogWhenFreeAsync`（重试 + catch）与裸 `ShowAsync`（30 + 5 处）并存，且前者只被 3 处使用。契约事实上是「谁知道谁用」，不是「所有对话框都必须经此」。见 R19-S3-02。

**A3 设置窗口「隐藏而非关闭」使 `XamlRoot` 的可用性成为隐式前置条件。** `ShowInfoDialogAsync` 不判空即为该隐式契约的破口；同类方法 `ConfirmManagedStorageActionAsync` 判空了，说明契约本身没有被统一表达。

**A5 兜底守卫本身也只记日志。** `SettingsWindow.DataTools.cs:26-36` 的 `RunGuardedAsync` 是全层三个副本的样板，其 `catch` 只做 `App.Log($"[SettingsWindow] {operationName} failed: {ex.Message}")`——没有用户可见反馈。也就是说，即使把某个 `async void` 改成走这个守卫，用户仍然只得到「点了没反应」。这与 R19-S3-01 是同一条哲学：**日志被当成了用户界面**。三个副本共 55 处使用（实测 `RunGuardedAsync` 55 命中，其中 3 处是定义），影响面比单点 `async void` 更大。

**A6 二次失败路径无兜底。** `SettingsWindow.DataTools.cs:385-391` 在 `catch` 块内调用 `ShowInfoDialogAsync`——用另一个可能抛异常、且完全不设防的对话框去报告上一个失败。若对话框本身因冲突抛出，原始错误与报告动作一起丢失。同类写法在 `Maintenance.cs:46/54/128/137` 等处也存在。

**A4 AOT 冒烟的双开关（`DESKBOX_NATIVE_AOT` / `DESKBOX_AOT_SMOKE_HARNESS`）存在静默失效面。** 见 O4。

---

## 5 统计

| 指标 | 数值 |
| --- | --- |
| 范围内文件 | Views 70（根 58 + SettingsSections 11 + Dialogs 1）+ App 35 = 105 个 `.cs` |
| 范围内行数 | ≈75,000（Views ≈45,000 / App ≈30,000） |
| 模式扫描覆盖率 | 100%（范围内每个文件均被 `Select-String` 扫过全部 14 类模式） |
| 深读行数 | ≈6,000–7,000（目标 ≥10,000，**未达成**，见 §7） |
| 提出候选 | 14 条 |
| 反向求证后推翻 | 9 条（§4.1 E1–E9） |
| 立案 | **5 条** |
| P0 / P1 / P2 / P3 | **0 / 0 / 3 / 2** |
| 观察项 | 7 条（O1–O7） |
| 架构隐患 | 6 条（A1–A6） |
| 涉及文件（立案） | `App.xaml.cs`、`SettingsWindow.DataTools.cs`、`SettingsWindow.DialogCoordination.cs`、`SettingsWindow.Maintenance.cs`、`SettingsWindow.Navigation.cs`、`SettingsWindow.HotkeyAndAppearance.cs`、`WidgetWindowBase.Collapse.cs`、`App.Tray.cs`、`ViewModels/SettingsViewModel.PreferenceCommands.cs`（被调方取证） |

---

## 6 复核命令

以下命令均为只读，可在仓库根目录 `E:\DeskBox` 直接执行。注意 `Select-String` 没有 `-Recurse` 参数，需要递归时必须经 `Get-ChildItem -Recurse` 管道（`Views\*.cs` 不含 `SettingsSections\` 与 `Dialogs\`，直接用 `-Path .\src\DeskBox\Views\*.cs` 会漏扫 12 个文件）。

```powershell
# 递归扫描的统一写法（后续命令按需复用）
$views = Get-ChildItem .\src\DeskBox\Views -Filter *.cs -Recurse

# R19-S3-01：未处理异常的吞没分支与可见性对照
Select-String -Path .\src\DeskBox\App.xaml.cs -Pattern 'Handled = true|IsStartupLifelineEstablished|ShowStartupFailureNotification' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# R19-S3-01 同根：两个 log-only backstop
Select-String -Path .\src\DeskBox\App.xaml.cs -Pattern 'UnobservedTaskException|AppDomain.CurrentDomain.UnhandledException' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# R19-S3-02：守卫与被守卫对象的分离（实测 4 命中 = 1 定义 + 3 使用）
$views | Select-String -Pattern 'ShowDialogWhenFreeAsync' |
    ForEach-Object { "{0}:{1}: {2}" -f $_.Filename, $_.LineNumber, $_.Line.Trim() }

# R19-S3-02：33 处未受保护的调用点（实测 34 命中 − 1 定义）
($views | Select-String -Pattern 'ShowInfoDialogAsync\(').Count    # → 34

# R19-S3-02：同文件内守卫不对称（ConfirmManagedStorageActionAsync 判空、ShowInfoDialogAsync 不判空）
Select-String -Path .\src\DeskBox\Views\SettingsWindow.DataTools.cs -Pattern 'XamlRoot is null|await dialog.ShowAsync' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# R19-S3-03：try/finally 无 catch
Select-String -Path .\src\DeskBox\ViewModels\SettingsViewModel.PreferenceCommands.cs -Pattern 'try|catch|finally|ApplyDefaultPreferences|SaveAsync' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
Select-String -Path .\src\DeskBox\Views\SettingsWindow.Maintenance.cs -Pattern 'RestoreDefaultPreferencesAsync|ShowAsync' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# R19-S3-04：定时器只 Stop、无 Tick 解绑、无置空
Select-String -Path .\src\DeskBox\Views\WidgetWindowBase.Collapse.cs -Pattern '_overlayDragCuePollTimer|StopOverlayDragCuePoll' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
# 对照：同文件自有契约实现
Select-String -Path .\src\DeskBox\Views\WidgetWindowBase.Collapse.cs -Pattern 'Tick -=|OwnedOneShotDispatcherTimer' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# R19-S3-05：托盘唯一漏斗
Select-String -Path .\src\DeskBox\App.Tray.cs -Pattern 'AttachTrayMenuItemInteraction|RunTrayMenuActionAsync|item.Click \+=' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# §4.1 E3 复核：静态定时器自清理
Select-String -Path .\src\DeskBox\Views\WidgetWindowBase.Collapse.cs -Pattern 's_compactHoverRecoveryTimer|PruneCompactHoverRecoveryTargets' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# §4.1 E1/E2 复核：AOT 断言强度与接线
Select-String -Path .\src\DeskBox\App.AotManagedUiSmoke.cs -Pattern 'RequireAotManagedUi\(|result.Success = false|File.Move' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
Select-String -Path .\src\DeskBox\App.xaml.cs -Pattern 'StartAot\w+SmokeIfRequested' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }

# §4.1 E5/E9 复核：被推翻的 async void 均有被调方保护
Select-String -Path .\src\DeskBox\Views\OnboardingWindow.xaml.cs -Pattern 'CompleteOnboardingAsync|catch' |
    ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
```

---

## 7 自评

**1. 深读量未达标（主要短板）。** 目标是 ≥10,000 行，实际约 6,000–7,000 行，达成 60–70%。原因是把预算优先投给了「每个模式命中点读被调方法本体」——这一步是必要的（早期两轮仅靠 grep 得出的 87 处 / 42 处「未保护 async void」清单，逐条复核后被证明大量误报，见 §4.1 E4/E5/E9），但它消耗了本可用于扩大逐行阅读面的预算。**最大的空白是 `WidgetWindowBase.Collapse.cs`（4,964 行，仅深读约 230 行）与 13 个 AOT phase-helper（约 8,000 行）。** 若这两处藏有缺陷，本轮不会发现。

**2. 没有找到 P0/P1，这是我的结论而非我的期待。** 我按「先假设最坏」的方式审查了四条最可能出 P1 的路径，全部被代码事实挡住：删除操作走 Shell + `recycle: true` + owner HWND（O7）；拖拽临时文件清理有白名单（E8）；设置窗口关闭路径的事件/定时器/DataTemplate 回收完整（`SettingsWindow.xaml.cs:453-504`）；启动编排有 90 s watchdog + 重入保护 + 无人值守静默退出（O6）。如果后续轮次在此层报出 P1，我建议优先怀疑 `WidgetWindowBase.Collapse.cs` 的几何/动画路径与 `ContentWidgetWindow.NativeDragDrop.cs` 的 `Task.Run` 扇出，那是本轮覆盖最薄的两处。

**3. 三条 P2 的可信度不均。** R19-S3-02 与 R19-S3-03 是「代码事实 + 语句顺序」级的确证，任何人按 §6 命令跑一遍都能看到同样的东西。R19-S3-01 是「决策与契约冲突」级——代码行为无歧义，但「这算不算缺陷」取决于是否认可仓库自己写下的 DEF-020/ST-01 契约。我认可，因为它写在同一个文件的注释里，且 `OnUnhandledException` 自己的 XML 注释就在描述一个它没有实现的行为。如果汇总时认为 P2 过重，R19-S3-01 可以降 P3，但那样 R19-S3-02/03/05 就失去了放大器，需要各自上调——因为它们实际造成的「静默」正是由它定义的。

**4. R19-S3-04 的置信度依赖一条我无法在本层验证的前提。** 「WinRT timer 的托管事件源会被进程级根引用」这个论断来自仓库自己的注释（`Collapse.cs:5349-5352`），不是我的实测。若该论断不成立，R19-S3-04 应降为 P3 以下的风格问题。我仍立案，因为同一文件的 5 个兄弟实现按该论断编写，一致性本身就是价值。

**5. 未做的事（有意）。** 未运行任何命令执行被测代码；未 build；未 test；未读 `docs/quality/**`（故与同轮 S1/S2/S4 无交叉核对，重复/冲突留待汇总）；未修改任何源码或配置；未对 `Services/`、`ViewModels/` 内部实现下结论（仅按调用契约采信，已在 §1.4 声明）。

**6. 建议下一轮在本层做的事。** (a) 深读 `WidgetWindowBase.Collapse.cs` 全文；(b) 把「`async void` 必须有 `catch` 或走 `SafeFireAndForget`/`RunGuardedAsync`」做成静态检查脚本并纳入 CI，取代人工 grep——本轮三次尝试人工统计都得出不可靠数字，这个模式本身说明它该被工具化；(c) 收敛三份 `RunGuardedAsync` 副本。
