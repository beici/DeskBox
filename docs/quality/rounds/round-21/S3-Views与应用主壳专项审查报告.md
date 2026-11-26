# S3 · Views 与应用主壳专项审查报告（Round 21）

> 审查员：S3 段（Views 与应用主壳）
> 基线：`E:\DeskBox` 工作树（`src/DeskBox/Views/` + `src/DeskBox/App.*.cs`）
> 方式：**纯静态**。仅使用 `read` / `Select-String` / `Get-Content` / `Get-ChildItem`；未运行应用、未执行 `dotnet build|test`、未执行 `cargo`、未修改任何源码/配置/脚本/测试。全程只写本文件。
> 范围排除：`src/DeskBox/App.Aot*Smoke.cs`（31 个 partial）按派单要求排除，不计入覆盖率。

---

## §0 摘要

**一句话结论**：Views 层的**异常安全基本面良好**——`async void` 入口 82 处、其中 77 个可解析方法体里 43 个自身无 try，但几乎全部经由 `RunGuardedAsync` / 自带 try-catch 的 `*Async` 助手收口；`App.Current.*` 事件订阅 100% 有对称退订；Views 内**不存在**未审计的删除/覆盖落盘面（破坏性 IO 全部下沉到 Services）。真正的缺陷集中在**"失败之后"的收尾路径**：`catch` 块内部的二次失败无人接住、失败态被写回字段后永不复位、**确认类对话框绕过 `ShowDialogWhenFreeAsync` 协调器**导致"按钮点了没反应"、以及**递归删除散落在 11 个同步调用点**（其中 2 处 `ContinueWith` 隐式回到 UI 线程）。

| 项 | 数值 |
|---|---|
| 立案总数 | **9** |
| P0 / P1 / P2 / P3 | **0 / 0 / 3 / 6** |
| 已排除候选（反向求证推翻） | **7** |
| 观察项（不立案） | **9** |
| 深读规模 | 约 **7,600** 行（目标 10,000，缺口见 §1.4） |
| R20 条目复核 | `R20-S3-01` 不重复立案；`R20-S3-02` 确认已修；`R20-S3-03` 确认已修但**同根位点未清干净**（见 R21-S3-03） |

**最值得复核的 3 条**：

1. **R21-S3-01（P2）** — 引导页功能开关的持久化链一旦失败会**永久毒化**，`完成` 与 `跳过` 双双永久失败，引导页每次启动都重现。位点 `src/DeskBox/Views/OnboardingWindow.TaskFlow.cs:300,306-333` + `src/DeskBox/Views/OnboardingWindow.xaml.cs:324`。
2. **R21-S3-02（P2）** — "恢复默认设置"在 `SaveAsync` 失败时**静默无反馈**，内存已是默认值、磁盘仍是旧值，下次启动悄悄回滚。位点 `src/DeskBox/Views/SettingsWindow.Maintenance.cs:605` + `src/DeskBox/ViewModels/SettingsViewModel.PreferenceCommands.cs:62-101`。
3. **R21-S3-03（P2）** — 破坏性操作的确认对话框**不走协调器**，`XamlRoot` 被占用时确认框抛 `InvalidOperationException`，被全局 `Handled = true` 吞掉，用户看到的是"按钮坏了"。位点 `src/DeskBox/Views/SettingsWindow.DataTools.cs:415` + `:286`。

---

## §1 覆盖

### §1.1 盘点

`src/DeskBox/Views/` 共 **91 个文件**（其中 `*.cs` **70 个**，合计 **39,590 行**）。

按行数排序的头部文件（`*.cs`）：

| 文件 | 行数 | 本轮 |
|---|---|---|
| `WidgetWindowBase.Collapse.cs` | 4964 | 抽样 |
| `SearchPopupWindow.xaml.cs` | 4499（物理行；声明 3982） | **深读 1,090 行** |
| `ContentWidgetWindow.NativeDragDrop.cs` | 1893 | 模式扫描 |
| `ScreenshotCaptureWindow.xaml.cs` | 2013（物理行；声明 1793） | 定点深读 95 行 |
| `ContentWidgetWindow.xaml.cs` | 1520 | 模式扫描 |
| `SettingsWindow.Navigation.cs` | 1380 | 模式扫描 |
| `ContentWidgetWindow.Commands.cs` | 1399（声明 1274） | **深读 250 行** |
| `GlanceWidgetSettingsSection.xaml.cs` | 1126 | 模式扫描 |
| `WidgetWindowBase.TitleAppearance.cs` | 1105 | 模式扫描 |
| `DesktopOrganizationSettingsSection.xaml.cs` | 1042 | 模式扫描 |
| `SettingsWindow.xaml.cs` | 966（声明 875） | **深读 120 行** |
| `OnboardingWindow.xaml.cs` | 1003（声明 897） | **深读 470 行** |
| `SettingsWindow.StorageAndUpdates.cs` | 637 | **深读 ~150 行** |
| `ReleaseNotesWindow.xaml.cs` | 620 | 模式扫描 |
| `SettingsWindow.Maintenance.cs` | 556 | **深读 209 行** |
| `SettingsWindow.CloudBackup.cs` | 519 | 模式扫描 |
| `SettingsWindow.Feedback.cs` | 570（声明 519） | **全文** |
| `OnboardingWindow.TaskFlow.cs` | 514（声明 463） | **深读 250 行** |
| `SettingsWindow.HotkeyAndAppearance.cs` | 444 | **深读 250 行** |
| `SettingsWindow.DataTools.cs` | 440 | **全文** |

应用主壳（`App.*.cs`，排除 31 个 `App.Aot*Smoke.cs`）：

| 文件 | 行数 | 本轮 |
|---|---|---|
| `App.xaml.cs` | 7493（声明 6887） | **深读 1,386 行**（ctor / `OnLaunched` / 关闭链） |
| `App.Tray.cs` | 1545 | 模式扫描 |
| `App.Startup.cs` | 324 | **全文** |
| `App.DiagnosticsBundle.cs` | 135 | 模式扫描 |
| `App.QuiescenceWorkingSetTrim.cs` | 152 | 模式扫描 |
| `App.Screenshot.cs` | 111 | 模式扫描 |
| `App.ImmediateHiddenWorkingSetTrim.cs` | 107 | 模式扫描 |
| `App.DesktopOrganization.cs` | 44 | 模式扫描 |
| `Services/ShutdownSequence.cs` | 74 | **全文** |
| `Services/StartupPipeline.cs` | 208 | **全文** |

### §1.2 模式扫描（全量，非抽样）

对 `src/DeskBox/Views/*.cs` 全量执行以下正则扫描：

| 模式 | 命中 | 处置 |
|---|---|---|
| `async void` | **82**（括号走查可解析 77 个方法体） | 逐条做括号走查，判定是否有 try 包裹 → §1.3 |
| `.ShowAsync(` | **28** | 逐条判定是否走 `ShowDialogWhenFreeAsync` → R21-S3-03 |
| `TryEnqueue(async` | **8** | 逐条判定 lambda 内是否有 try → R21-S3-06 |
| `catch` | 140（其中 `catch (Exception ex)` **120**） | 空体扫描 → §4 已排除候选 E-3 |
| `catch { }` 空体（三行连排） | **9** | 全部为 COM/动画取消，良性 → E-3 |
| `Task.Run` | **12** | 逐条确认无 UI 线程越界 |
| `_isClosed` / `IsClosed` | **49** | 关闭态守卫覆盖检查 |
| `XamlRoot is null` | **44** | 空根守卫覆盖检查 |
| `+=` / `-=`（原始计数，含算术自增） | 235 / 142 | 事件配对分析另做，见 §1.3、E-2 |
| `TryEnqueue` | **82** | 关闭后回调风险抽查 |
| `Directory.Delete|File.Delete|Directory.Move|File.Move|File.Copy|Directory.CreateDirectory|File.WriteAll|File.ReadAll` | **5** | 全部人工确认 → §4 已排除候选 E-1 |

### §1.3 走查结论（可复现方法）

**`async void` 无 try 包裹**：括号走查可解析出 77 个方法体，其中 **43 处**方法体内不含 `try`。逐条追踪其被调助手后确认：绝大多数（`RunGuardedAsync`、`ChangeManagedStoragePathAsync`、`OpenStartupAppsSettingsAsync`、`RunOneClickUpdateFlowAsync`、`CopySelectedItemsAsync`、`DeleteFileSystemItemsCoreAsync`、`CommitTitleRenameAsync`、`PersistFeatureWidgetSelectionAfterAsync` 等）**自身含 catch**，异常有落点。仅 2 处存在"助手 catch 内部再失败"的漏口（R21-S3-01、R21-S3-02）与 1 处 async lambda 无 catch（R21-S3-03）。

**`TryEnqueue(async () => …)` 共 8 处**，其中只有 2 处（`ContentWidgetWindow.Commands.cs:746`、`WidgetWindowBase.Interaction.cs:921`）在 lambda 内自带 try/catch/finally，其余 **6 处**把异常交给 DispatcherQueue 泵 → `App.OnUnhandledException`（`Handled = true`）静默吞掉：

```
ContentWidgetWindow.Commands.cs:144          ← IWidgetAddActionContent.AddFromTitleButtonAsync()
ContentWidgetWindow.Commands.cs:421          ← ShowClipboardItemColorPickerAsync(...)
ContentWidgetWindow.NativeDragDrop.cs:1496   ← ShowNativeRightButtonDropChoiceAsync(...) + 后续拖放落地
ContentWidgetWindow.WindowInteraction.cs:392 ← Task.Delay(80) 后的桌面层恢复
ContentWidgetWindow.WindowInteraction.cs:467 ← Task.Delay(RevealCompletedBackgroundDelayMs) 后的 OnWindowRevealCompleted
OnboardingWindow.xaml.cs:101                 ← 首帧兜底 DismissIntro()
```

`NativeDragDrop.cs:1496` 危害最大：它承载右键拖放的"选择动作 → 落地"整段流程，异常会让拖放停在中途（临时文件已复制但未清理、`ClearPendingNativeDropInsertion` 未执行）。见 R21-S3-06。

**事件订阅对称性**：用 PowerShell 对每个文件抽取 `^\s*(\w+)\s*\+=\s*On\w+` 与对应 `-=` 求差集，结果仅剩 2 条：

```
SearchPopupWindow.xaml.cs|Activated += OnWindowActivated;   line 178
SearchPopupWindow.xaml.cs|Closed += OnWindowClosed;         line 179
```

二者是 `Window` 实例自身上的事件，随窗口实例一同回收，不构成泄漏 → E-2。`App.Current.<event> +=` 形式的订阅差集为**空**。

**破坏性落盘面**：Views 内仅 5 处文件系统写操作，全部为建目录/删自身临时文件/重命名，无递归删除、无覆盖写、无 `File.WriteAll*` → E-1。

### §1.4 深读规模与未读清单（诚实声明）

**本轮深读约 7,600 行，未达 10,000 行目标，缺口约 2,400 行。** 时间/上下文预算内优先保证了派单点名的"R20 未读"文件中风险最高的 5 个、`ContentWidgetWindow.NativeDragDrop.cs` 的线程/拖放管线（产出 R21-S3-09）与整条启动/关闭链；以下文件**只做了模式扫描，未逐行深读**，其结论强度弱于 §2 立案项：

**完全未深读（按行数降序，共约 20,200 行）**：

1. `src/DeskBox/Views/WidgetWindowBase.Collapse.cs`（4964，仅读 2870-2964）
2. `src/DeskBox/Views/ScreenshotCaptureWindow.xaml.cs`（2013，仅读 1755-1849）
3. `src/DeskBox/Views/ContentWidgetWindow.xaml.cs`（1520）
4. `src/DeskBox/Views/SettingsWindow.Navigation.cs`（1380）
5. `src/DeskBox/Views/GlanceWidgetSettingsSection.xaml.cs`（1126）
6. `src/DeskBox/Views/WidgetWindowBase.TitleAppearance.cs`（1105）
7. `src/DeskBox/Views/DesktopOrganizationSettingsSection.xaml.cs`（1042）
8. `src/DeskBox/Views/DisplaySettingsSection.xaml.cs`（913）
9. `src/DeskBox/Views/WidgetWindowBase.Interaction.cs`（886）
10. `src/DeskBox/Views/WidgetWindowBase.Bounds.cs`（823）
11. `src/DeskBox/Views/ScreenshotPinWindow.xaml.cs`（764，15 处 `catch (Exception ex)`，**最值得下一轮补读**）
12. `src/DeskBox/Views/WidgetWindowBase.Backdrop.cs`（679）
13. `src/DeskBox/Views/WidgetWindowBase.Grouping.cs`（661）
14. `src/DeskBox/Views/SettingsWindow.CloudBackup.cs`（519，7 处 `catch (Exception ex)`，**次优先**）
15. `src/DeskBox/Views/HotkeyRecorderDialog.xaml.cs`（491）
16. `src/DeskBox/Views/WidgetWindowBase.cs`（460）
17. `src/DeskBox/Views/ContentWidgetWindow.WindowInteraction.cs`（455）
18. `src/DeskBox/Views/WidgetWindowBase.TitleIconCustomization.cs`（448）
19. `src/DeskBox/Views/SearchSettingsSection.xaml.cs`（424）
20. `src/DeskBox/Views/WidgetDetachPlacementPreviewWindow.cs`（416）
21. `src/DeskBox/Views/ContentWidgetWindow.ContentSwitching.cs`（398）
22. `src/DeskBox/Views/SettingsWindow.LocalizationAndWidgets.cs`（358）
23. `src/DeskBox/Views/StackPopoverHostWindow.cs`（335）
24. `src/DeskBox/Views/SettingsWindow.DeferredSections.cs`（306）
25. `src/DeskBox/Views/OnboardingWindow.IntroAnimations.cs`（305）
26. `src/DeskBox/Views/DesktopOrganizationWindow.xaml.cs`（284）
27. `src/DeskBox/Views/ElevationNoticeWindow.xaml.cs`（282）
28. `src/DeskBox/Views/WidgetWindowBase.Foreground.cs`（245）
29. 其余 ≤235 行的 25 个文件
30. `src/DeskBox/App.Tray.cs`（1545，仅模式扫描）

**部分深读**：`src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs`（2055 行，读了 L1-240、L560-860、L1200-1640、L2040-2055 共约 900 行，未读 L240-560、L860-1200、L1640-2040 三段）。

**覆盖盲区提示**：`ContentWidgetWindow.*`（合计 6,939 行）与 `WidgetWindowBase.*`（合计约 9,800 行）是 Views 中体量最大、状态机最复杂的两个族，本轮仅覆盖了 `Commands.cs` 的标题重命名子路径与 `NativeDragDrop.cs` 的线程/清理面。R22 建议把这两族拆成独立段。

---

## §2 缺陷清单

### R21-S3-01 · P2 · 置信度：高

**标题**：引导页功能开关的持久化链可被永久毒化，"完成"与"跳过"双双永久失效

**位点**

- `src/DeskBox/Views/OnboardingWindow.TaskFlow.cs:300` — `_featureWidgetSelectionUpdateTask = PersistFeatureWidgetSelectionAfterAsync(_featureWidgetSelectionUpdateTask, kind, toggle.IsOn);`
- `src/DeskBox/Views/OnboardingWindow.TaskFlow.cs:306-333` — `PersistFeatureWidgetSelectionAfterAsync(Task previousUpdate, WidgetKind kind, bool enabled)`
- `src/DeskBox/Views/OnboardingWindow.TaskFlow.cs:331` — `await _settingsService.SaveAsync();`（位于 **catch 块内部**）
- `src/DeskBox/Views/OnboardingWindow.xaml.cs:324` — `await _featureWidgetSelectionUpdateTask;`（位于 `CompleteOnboardingAsync` 的 try 内）

**触发条件**：设置持久化在短时间内连续失败两次（磁盘满、`settings.json` 被安全软件独占、配置文件只读、漫游目录配额耗尽）。第一次失败进入 catch，catch 内的 `FeatureWidgetSettings.SetEnabled(...)` 已改动内存态，紧随其后的 `await _settingsService.SaveAsync()`（L331）**没有任何 try 保护**，同一原因使其再次抛出。

**影响链（三条，缺一不可）**

1. **异常逃出 catch**：L331 抛出后，`PersistFeatureWidgetSelectionAfterAsync` 返回的 `Task` 处于 Faulted 状态。
2. **失败态被写回字段且永不复位**：L300 把该 Faulted Task 存入 `_featureWidgetSelectionUpdateTask`，全文件无任何重置点（`Select-String` 仅 4 处引用：`TaskFlow.cs:300,301`、`xaml.cs:50,324`）。此后每次拨动开关，L313 `await previousUpdate;` 立刻重抛，再次进入 catch、再次在 L331 抛出 → 新 Task 同样 Faulted → **链条对窗口生命周期内永久中毒**。
3. **完成/跳过双双失败**：`CompleteOnboardingAsync`（`OnboardingWindow.xaml.cs:312-352`）L324 `await _featureWidgetSelectionUpdateTask;` 立即重抛 → 进入 L330 catch → 重新启用 Next/Back → 弹"操作失败，请重试"→ `return;`。**`HasCompletedOnboarding` / `CompletedOnboardingVersion` 从未被写入，窗口也未 `Close()`**。`NextButton_Click`（`xaml.cs:291`）与 `SkipButton_Click`（`xaml.cs:307`）都路由到同一方法。

**结果**：用户被卡死在引导页——点"完成"报错、点"跳过"报错，两者都不可能成功；即使关闭窗口，`HasCompletedOnboarding` 仍为 `false`，下次启动引导页重现。因为失败态是**内存里的 Task 字段**，只有重启进程才可能恢复，而重启后又会在下一次拨开关时重新中毒。

**修法**

```csharp
catch (Exception ex)
{
    App.Log($"[Onboarding] Failed to persist feature selection kind={kind} enabled={enabled}: {ex}");
    FeatureWidgetSettings.SetEnabled(_settingsService.Settings, kind, enabled);
    try
    {
        await _settingsService.SaveAsync();
    }
    catch (Exception saveEx)
    {
        // 二次失败必须自吞：本方法的契约是"永不抛出"，调用方靠
        // _featureWidgetSelectionUpdateTask 串行化，不能让它变成毒丸。
        App.Log($"[Onboarding] Fallback save failed kind={kind}: {saveEx}");
    }
}
```

并在 L300 后追加 `_featureWidgetSelectionUpdateTask = _featureWidgetSelectionUpdateTask.ContinueWith(...)` 式复位，或改为在赋值前判断：

```csharp
if (_featureWidgetSelectionUpdateTask.IsFaulted || _featureWidgetSelectionUpdateTask.IsCanceled)
{
    _featureWidgetSelectionUpdateTask = Task.CompletedTask;
}
```

**同根位点**：`src/DeskBox/Views/OnboardingWindow.xaml.cs:324`（唯一消费者）、`OnboardingWindow.TaskFlow.cs:300-303`（唯一赋值点）。R22 建议顺带加一条契约测试：`PersistFeatureWidgetSelectionAfterAsync` 在 `SaveAsync` 持续抛异常时仍须返回 `RanToCompletion`。

---

### R21-S3-02 · P2 · 置信度：高

**标题**："恢复默认设置"失败后静默无反馈，内存与磁盘分叉，下次启动悄悄回滚

**位点**

- `src/DeskBox/Views/SettingsWindow.Maintenance.cs:605` — `await ViewModel.RestoreDefaultPreferencesAsync();`（**该 `async void` 处理器全程无 try/catch**）
- `src/DeskBox/ViewModels/SettingsViewModel.PreferenceCommands.cs:62-101` — `RestoreDefaultPreferencesAsync()` 只有 `try { … } finally { … }`，**没有 catch**

**触发条件**：用户点击"恢复默认设置"并确认后，`RestoreDefaultPreferencesAsync` 在 L92 `await _settingsService.SaveAsync()` 处失败（磁盘满 / 设置文件被占用 / 目录只读），或在其之前的 `await globalHotkeyService.RefreshRegistrationAsync()`（L85）抛出。

**影响**：异常沿 `await` 上抛到 `SettingsWindow.Maintenance.cs:605` 的 `async void` 处理器，最终落到 `App.OnUnhandledException`，被 `e.Handled = true` 吞掉。此时：

- `SettingsService.ApplyDefaultPreferences(_settingsService.Settings)`（L70）**已经改写了内存中的实时设置对象**；
- `ApplySettingsSnapshot()`、`IconHelper.ClearAllThumbnailCaches()`、`UpdateTrayIcon()`、`RefreshAppearance()` 等副作用**已经生效**——用户看到主题、图标、托盘都变了；
- 但 `SaveAsync` 失败 → **磁盘上仍是旧配置**。

用户视角：对话框关掉了、界面看起来"恢复默认"了、没有任何错误提示。下次启动 DeskBox 时配置**全部变回原样**——表现为"设置莫名其妙丢了"，且没有任何日志入口告诉用户发生了什么（仅 `App.Log` 一行）。

对比同文件相邻处理器：`SettingsWindow.Maintenance.cs` 内其余 9 个 `catch (Exception ex)` 站点普遍使用 `RunGuardedAsync`（会向用户显示失败原因），本处理器是**唯一遗漏**的一个。

**修法**：`SettingsWindow.Maintenance.cs:605` 改为

```csharp
await RunGuardedAsync(
    () => ViewModel.RestoreDefaultPreferencesAsync(),
    "Settings.RestoreDefaultsFailed");
```

并让 `RestoreDefaultPreferencesAsync` 增加 `catch (Exception ex) { App.Log(...); throw; }` 以保留语义，或在 ViewModel 内改造成"先落盘、后应用"的顺序（`SaveAsync` 成功后再 `ApplySettingsSnapshot()`），使失败时内存态不脏。

**同根位点**：`SettingsWindow.Maintenance.cs:579-606`（整个 `RestoreDefaultSettingsButton_Click`）。建议同时排查 `SettingsWindow.*.cs` 中其余直接 `await ViewModel.*Async()` 而无 `RunGuardedAsync` 的处理器。

---

### R21-S3-03 · P2 · 置信度：中高

**标题**：确认类/破坏性对话框绕过 `ShowDialogWhenFreeAsync`，`XamlRoot` 被占用时按钮表现为"点了没反应"

**背景（R20-S3-02 复核结论）**：`ShowInfoDialogAsync`（`SettingsWindow.DataTools.cs:418-439`）已确认改走协调器，**R20-S3-02 已修**。但"未走协调器的 `ShowAsync`"这一**同根位点并未清干净**：全量 **28** 个 `.ShowAsync(` 中只有 2 处位于协调器内部（`SettingsWindow.DialogCoordination.cs:44` 的定义本体，以及 `SettingsWindow.DataTools.cs:425` 的 `ShowInfoDialogAsync` 包装），`ShowDialogWhenFreeAsync` 的全部调用点为 5 处（`DialogCoordination.cs:18` 定义 + `DataTools.cs:425`、`StorageAndUpdates.cs:444`、`:493`、`:652`）。**其余 26 处仍是裸 `ShowAsync()`。**

**位点（按危害排序）**

| # | 位点 | 用途 | 是否有 try |
|---|---|---|---|
| 1 | `src/DeskBox/Views/SettingsWindow.DataTools.cs:415` — `return await dialog.ShowAsync() == ContentDialogResult.Primary;` | **受管存储删除/移到桌面**的确认闸门 | ❌ |
| 2 | `src/DeskBox/Views/SettingsWindow.DataTools.cs:286` — `button.Click += async (_, _) => await action();` | 上述动作的 async-void 入口 | ❌ |
| 3 | `src/DeskBox/Views/SettingsWindow.Maintenance.cs:527` | 删除快照确认（对话框在 L532 的 try **之前**弹出） | ❌ |
| 4 | `src/DeskBox/Views/SettingsWindow.Maintenance.cs:600` | 恢复默认设置确认 | ❌ |
| 5 | `src/DeskBox/Views/SettingsWindow.HotkeyAndAppearance.cs:130` | 全局热键录制对话框 | ❌ |
| 6 | `src/DeskBox/Views/SettingsWindow.StorageAndUpdates.cs:398` — `SupportDeskBoxDialog.ShowAsync()` | **共享 x:Name 实例**，无 `_showing` 守卫 | ❌ |
| 7 | `src/DeskBox/Views/SettingsWindow.DataTools.cs:163` — `AboutMeDialog.ShowAsync()` | **共享 x:Name 实例**，无 `_showing` 守卫 | ❌ |
| 8 | `src/DeskBox/Views/SettingsWindow.Feedback.cs:474` | 我的反馈 | 仅 try/finally |
| 9 | `src/DeskBox/Views/SearchPopupWindow.xaml.cs:3996` | 搜索结果重命名对话框 | ❌ |

**触发条件**：设置窗口内已有另一个 `ContentDialog` 处于 `ShowAsync` 未完成状态（例如更新下载完成提示、云备份进度提示、反馈提交中的网络等待），此时用户点击上表任一按钮。WinUI 3 对同一 `XamlRoot` 上的第二个 `ContentDialog` 抛 `InvalidOperationException`（"Only a single ContentDialog can be open at any time"）或 `COMException 0x80000019`。

**影响**：

- 位点 1/2 最严重——`DeleteManagedStorageFolderAsync`（`DataTools.cs:364-392`）与 `MoveManagedStorageFolderToDesktopAsync`（`:336-362`）的 `await ConfirmManagedStorageActionAsync(...)` 写在各自 try **之外**（L339 / L367），异常直接逃出 `action()`，落进 L286 的 async-void lambda → 全局 `Handled = true` 吞掉。**用户点"删除受管存储文件夹"，没有任何对话框弹出、没有任何提示、什么也没发生**，且日志里只有一行 `Exception in ...`。
- 位点 3/4 同理：确认框不弹，用户以为按钮坏了；位点 3 的对话框还在 try 之外，异常不会被本地 catch 捕获。
- 位点 5 尤其值得注意：`HotkeyRecorderDialog` 持有**全局键盘钩子**，若 `ShowAsync` 抛异常而钩子已在构造函数中安装，则钩子可能泄漏并吞掉全系统输入（该对话框的钩子拆除依赖 `Closing` 事件）。
- 位点 6 是**共享单例** `ContentDialog`，即使没有并发，同一实例二次 `ShowAsync` 也会抛；目前没有任何 `_showing` 布尔守卫。

**修法**：把 `ShowDialogWhenFreeAsync` 从 `private`（`DialogCoordination.cs`）提升为 `SettingsWindow` 内部可复用的唯一入口，逐点替换：

```csharp
// DataTools.cs:415
var result = await ShowDialogWhenFreeAsync(() => BuildManagedStorageConfirmDialog(...));
return result == ContentDialogResult.Primary;
```

对需要 `ContentDialogResult` 的破坏性确认，**必须显式把 `None`（协调器放弃）当作"取消"处理**，绝不可当作"确认"——现有 `StorageAndUpdates.cs:444/493/652` 三处已是这个正确写法（`if (choice != ContentDialogResult.Primary) return;`），可照抄。同时给位点 6 的共享对话框加 `_supportDialogShowing` 守卫，或改为每次新建实例。

**同根位点（完整清单，供 R22 一次性收敛）**：`OnboardingWindow.TaskFlow.cs:237`、`OnboardingWindow.xaml.cs:374`、`SearchPopupWindow.xaml.cs:3996`、`SettingsWindow.CloudBackup.cs:246,351,503`、`SettingsWindow.DataTools.cs:67,107,145,163,415`、`SettingsWindow.Feedback.cs:341,474`、`SettingsWindow.HotkeyAndAppearance.cs:130`、`SettingsWindow.LocalizationAndWidgets.cs:383`、`SettingsWindow.Maintenance.cs:91,115,271,527,600`、`SettingsWindow.Navigation.cs:1081`、`SettingsWindow.QuickCaptureColors.cs:73`、`SettingsWindow.StorageAndUpdates.cs:66,150,351,373,398`。（共 26 处；`DisplaySettingsSection.xaml.cs:532`、`GlanceWidgetSettingsSection.xaml.cs:697,740`、`ScreenshotSettingsSection.xaml.cs:112`、`SearchSettingsSection.xaml.cs:241,440` 是 SettingsSection 内的对话框，同属该类，因不在 `Views\*.cs` 顶层 glob 内，未计入 28 的全量统计。）

> 说明：本条目**不**重复 `R20-S3-01`（`Handled = true` 策略属记录不修），也不重复 `R20-S3-02`（已修的 `ShowInfoDialogAsync`）。它针对的是"**其余 26 个裸 `ShowAsync` 调用点**"这一未被 R20 覆盖的残留面。

---

### R21-S3-04 · P3 · 置信度：高

**标题**：仅修改大小写的重命名被静默跳过

**位点**：`src/DeskBox/Views/SearchPopupWindow.xaml.cs:4011`

```csharp
if (string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
{
    return;
}
```

（位于 `RenameFileSystemItemAsync`，`SearchPopupWindow.xaml.cs:3956-4037`）

**触发条件**：用户在搜索结果里把 `report.txt` 重命名为 `Report.txt`（仅字母大小写不同，NTFS 大小写不敏感但保留大小写）。

**影响**：函数直接 `return`，**不执行重命名、不显示任何状态消息、不刷新结果列表**。用户看到输入框收起、文件名毫无变化，误以为是自己没按回车。后续 `File.Move` / `Directory.Move`（L4022 / L4026）完全能处理纯大小写重命名，此处的 `OrdinalIgnoreCase` 早退是唯一的阻断点。

**修法**：把等值判断改为序数比较，只在**完全一致**时早退；纯大小写变化走 `File.Move` 的两段式（先改临时名再改目标名，规避 Windows 大小写不敏感的 "源与目标相同" 报错）：

```csharp
if (string.Equals(path, targetPath, StringComparison.Ordinal))
{
    return; // 真的没变
}

if (string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
{
    // 纯大小写重命名：NTFS 上必须中转一次
    string tempPath = path + ".deskbox-rename-" + Guid.NewGuid().ToString("N")[..8];
    File.Move(path, tempPath);
    File.Move(tempPath, targetPath);
}
```

**同根位点**：`SearchPopupWindow.xaml.cs:4001-4014`（整个早退分支）；`ContentWidgetWindow.Commands.cs:1254-1258`（`CommitTitleRenameAsync` 走的是 `WidgetManager.RenameWidgetAsync`，不受影响，已排除）。

---

### R21-S3-05 · P3 · 置信度：中高

**标题**：保存的弹窗边界只要与工作区"有交集"就原样应用，可开出几乎不可见的窗口

**位点**：`src/DeskBox/Views/SearchPopupWindow.xaml.cs:1344-1351`

```csharp
bool intersects = x < work.X + work.Width && x + width > work.X &&
                  y < work.Y + work.Height && y + height > work.Y;
if (!intersects)
{
    return false;
}

_appWindow.MoveAndResize(new RectInt32(x, y, width, height));
```

**触发条件**：用户在拖动/缩放弹窗时把绝大部分推到屏幕外后释放（`PersistCustomBounds`，L643-658，会把物理像素矩形写盘），或显示器拓扑变化后残留一个边角。

**影响**：只要矩形与工作区**有 1 像素交集**就判定为"可用"并原样应用。结果是搜索弹窗以近乎不可见的状态打开（只有几像素在屏内），用户按全局热键后"什么都没出现"。唯一恢复路径是双击 `TopDragHotZone` 触发 `ResetToDefaultBounds()`（L660-670），但该热区本身也大概率在屏外——**用户被锁死在无弹窗状态**，只能去改配置文件。

**修法**：在 `MoveAndResize` 前把矩形夹取进 `work`：

```csharp
int clampedX = Math.Clamp(x, work.X, Math.Max(work.X, work.X + work.Width - width));
int clampedY = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Y + work.Height - height));
int clampedWidth = Math.Min(width, work.Width);
int clampedHeight = Math.Min(height, work.Height);
_appWindow.MoveAndResize(new RectInt32(clampedX, clampedY, clampedWidth, clampedHeight));
```

**同根位点**：`SearchPopupWindow.xaml.cs:1314-1353`（`TryApplyCustomBounds` 全函数）。同类"保存几何直接复用"的面还有 `WidgetWindowBase.Bounds.cs`（823 行，本轮未深读），R22 建议一并核查。

**已确认不是缺陷**：持久化边界用**物理像素**是有意设计——L1330-1332 注释明确 "Persisted bounds are physical pixels; the minimum is logical DIP and must be converted before comparing (same conversion as ApplyResizeDelta's resize floor)"，且 `GetDefaultPopupPhysicalSize()`（L680-686）也做了同样的逻辑→物理换算。不要把它当成 DPI 缺陷重复立案。

---

### R21-S3-06 · P3 · 置信度：中高

**标题**：6 处 `DispatcherQueue.TryEnqueue(async () => …)` 的 async-void lambda 无 try，异常直达全局吞异常，其中右键拖放落地流程会停在中途

**位点（全量 8 处中的 6 处无保护者）**

| 位点 | lambda 内容 | 内层 try |
|---|---|---|
| `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1496` | `await ShowNativeRightButtonDropChoiceAsync(args, launchTarget)` **及后续落地逻辑** | ❌ |
| `src/DeskBox/Views/ContentWidgetWindow.Commands.cs:144` | `await addActionContent.AddFromTitleButtonAsync()` | ❌ |
| `src/DeskBox/Views/ContentWidgetWindow.Commands.cs:421` | `await quickCaptureSurface.ShowClipboardItemColorPickerAsync(...)` | ❌ |
| `src/DeskBox/Views/ContentWidgetWindow.WindowInteraction.cs:392` | `await Task.Delay(80)` 后的桌面层恢复（`GetForegroundWindow` 判定 + 提升） | ❌ |
| `src/DeskBox/Views/ContentWidgetWindow.WindowInteraction.cs:467` | `await Task.Delay(RevealCompletedBackgroundDelayMs)` 后 `OnWindowRevealCompleted()` | ❌ |
| `src/DeskBox/Views/OnboardingWindow.xaml.cs:101` | `await Task.Delay(...)` 后 `DismissIntro()`（首帧兜底） | ❌ |

对照的 2 处**正确写法**：`ContentWidgetWindow.Commands.cs:746` 与 `WidgetWindowBase.Interaction.cs:921`，二者都在 lambda 内写了 `try { await showAsync(); } catch (Exception ex) { App.Log(...); } finally { … }`，注释也点明了原因（"The show delegate acquires its own interaction … so a grouped Smart capsule cannot collapse between the two MenuFlyouts"）。

**触发条件与影响（分三档）**

- **最重：`NativeDragDrop.cs:1496`**。该 lambda 承载"右键拖放 → 弹选择菜单 → 按选择落地"整段流程，异常发生在 `await ShowNativeRightButtonDropChoiceAsync(...)` 之后时，后续的 `ClearPendingNativeDropInsertion()`、`CleanupNativeTemporaryDropFiles(args.Paths)`、`RunOnNativeFileDropUiThread(...)` 全部跳过。结果：**临时拖放文件残留在磁盘上、窗口的 `pendingNativeDropInsertion` 状态不复位**，下一次拖放会带着脏状态进入，表现为"拖一次之后拖放就再也不对了"，直到重启进程。
- **中：`Commands.cs:144`**。标题栏"+"按钮的添加动作失败后静默无提示，用户点按钮"没反应"（与 R21-S3-03 同一症状，但根因不同）。
- **中：`WindowInteraction.cs:392/467`**。桌面层恢复/内容恢复回调失败后，窗口可能停在"已提升但未恢复桌面层"的中间态，`_contentVisibilityGeneration` 已递增而恢复逻辑未执行。
- **轻：`OnboardingWindow.xaml.cs:101`**。首帧兜底失效 → `IntroOverlay` 停在可见而主内容透明度为 0，用户看到空白引导页——**正是这段代码本来要修的那个故障**（日志文案 "First paint fallback restored hidden main content."）。注意该 lambda 只比对了 `_introGeneration`，**没有显式检查 `_isClosed`**，依赖 `Closed` 处理器（L126）里的 `_introGeneration++` 间接生效，属隐式耦合。

**为什么这不是"`Handled = true` 已经兜住了所以无害"**：`TryEnqueue` 的参数是 `DispatcherQueueHandler`（`void` 返回），`async` lambda 被编译为 `async void`，其异常不会被任何 `Task` 捕获，只能落到 `App.OnUnhandledException`。该处理器只做两件事——写日志、`e.Handled = true`。**异常被记录，但流程被截断**，而被截断的恰恰是清理与状态复位代码。

**修法**：统一抽一个 `UiDispatch.QueueGuarded(string tag, Func<Task> work)` 助手（内部 `try/catch (Exception ex) { App.Log($"[{tag}] {ex}"); }`），把 6 处 `TryEnqueue(async () => …)` 全部改为 `UiDispatch.QueueGuarded("…", async () => …)`。对照 `Commands.cs:746` 与 `Interaction.cs:921` 的写法即可。

对 `OnboardingWindow.xaml.cs:101` 另需显式加 `_isClosed` 早退（见 §7 建议）。

**同根位点**：全仓 82 处 `TryEnqueue` 中，参数为 `async` lambda 的共 8 处（已全量列出）；其余 74 处为同步 lambda 或方法组，不在本条范围。R22 建议加一条门禁：`Select-String -Pattern 'TryEnqueue\(async'` 的每一处命中，其下 3 行内必须出现 `try`。

---

### R21-S3-07 · P3 · 置信度：中

**标题**：截图导出在 `Close()` 之后仍由 `finally` 操作已关闭窗口的控件

**位点**：`src/DeskBox/Views/ScreenshotCaptureWindow.xaml.cs:1826-1832`

```csharp
finally
{
    _isCapturing = false;
    CopyButton.IsEnabled = true;
    SaveButton.IsEnabled = true;
    PinButton.IsEnabled = true;
}
```

在复制分支（L1799）与保存分支（L1819）里，`Close()` 是在 try 内、`finally` 之前调用的。

**触发条件**：任何一次成功导出（复制到剪贴板或保存到文件）。

**影响**：`Close()` 之后紧接着访问 `CopyButton` / `SaveButton` / `PinButton` 三个 XAML 元素。WinUI 3 的 `Window.Close()` 会同步触发 `Closed`（`ScreenshotCaptureWindow_Closed`，L432）并开始拆解原生窗口；随后在同一个栈帧里设置控件属性，行为取决于关闭是否已推进到内容树拆解——最坏情况抛 `COMException` / `ObjectDisposedException`，被 L1821 的 `catch (Exception ex)` 接住并写成 `"[Screenshot] Export failed: …"`，**在导出已经成功的情况下打出一条误导性的失败日志**，且 `SelectionHintText.Text = SaveFailed` 会被执行（若控件仍可用）。功能上不致命（截图已落盘/已进剪贴板），但日志与 UI 提示会撒谎，干扰现场排障。

**修法**：把 `Close()` 移出 try，放到 `finally` 之后，或用早退标志跳过 finally：

```csharp
bool closing = false;
try
{
    …
    _closeReason = "copy";
    closing = true;
    return;
}
finally
{
    _isCapturing = false;
    if (!closing)
    {
        CopyButton.IsEnabled = true;
        SaveButton.IsEnabled = true;
        PinButton.IsEnabled = true;
    }
}
// 调用点：if (closing) Close();
```

**同根位点**：`ScreenshotCaptureWindow.xaml.cs:1757-1833`（`ExportSelectionAsync` 全函数）；`ScreenshotCaptureWindow.xaml.cs:1482-1525`（`PinSelectionAsync`）有同构的"关闭后置位"风险，本轮未逐行确认，列为 R22 待验。

---

### R21-S3-08 · P3 · 置信度：中

**标题**：协调器 3 秒放弃 + 设置窗"隐藏而非关闭"策略，使更新安装确认可能永远等不到空闲 `XamlRoot`

**位点**

- `src/DeskBox/Views/SettingsWindow.DialogCoordination.cs:20` — `int maxAttempts = 12`（配合 L22 附近的 `await Task.Delay(250)` → 最长等待 ≈ 11×250ms = **2.75 秒**）
- `src/DeskBox/Views/SettingsWindow.xaml.cs:433-454` — `SettingsWindow_AppWindowClosing`：`args.Cancel = true; … _appWindow.Hide();`

**触发条件**：用户在设置窗口开着某个 `ContentDialog` 的情况下点击标题栏关闭按钮。`Closing` 被取消、窗口被 `Hide()`，但**已打开的 `ContentDialog` 不会关闭**（L443-445 的注释自己承认："Hiding the window does not close an open ContentDialog"）。

**影响**：此后任何经由协调器的确认（`StorageAndUpdates.cs:444` 更新安装确认、`:493` 下载失败重试、`:652` 更新回退提示）都会：`SettingsRoot.XamlRoot` 非 null（树还活着）→ `ShowAsync()` 抛 `InvalidOperationException` → 重试 12 次 / 2.75 秒 → 返回 `ContentDialogResult.None`。而这三处都把 `None` 当作"取消"（这是正确写法）。**净效果：用户点"安装更新"，什么都没发生，也没有任何提示**。窗口重新显示后旧对话框仍在，仍然占用 XamlRoot，问题持续存在。

**修法**：二选一（推荐前者）：

1. 在 `SettingsWindow_AppWindowClosing` 里，`_appWindow.Hide()` 之前**主动关闭所有打开的 ContentDialog**（或调用与 `HotkeyRecorderDialog.ShutdownActiveRecorder()` 同构的全局"关闭本窗口所有对话框"helper），保证隐藏后的 XamlRoot 是干净的；
2. 或让协调器在放弃时**至少写一条日志并返回一个可区分的"放弃"结果**，由调用方决定是否用托盘气泡兜底告知。

**同根位点**：`SettingsWindow.DialogCoordination.cs:1-64`（协调器整体契约）、`SettingsWindow.xaml.cs:433-454`（隐藏策略）。本条与 R21-S3-03 是同一根因（"对话框生命周期没有统一所有权"）的两个表现面，修 R21-S3-03 时应一并考虑。

---

### R21-S3-09 · P3 · 置信度：中高

**标题**：虚拟拖放临时目录的递归删除有 7 处在 UI 线程同步执行（其中 2 处经 `ContinueWith` 默认调度器绕回 UI 线程），与同文件自己写明的"递归删除必须离开 dispatcher turn"契约冲突

**位点（`src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs`）**

同文件两处**正确**写法（L1294-1297、L1321-1324）明确注释了纪律并落到线程池：

```csharp
// L1294-1297
// The recursive delete leaves the dispatcher turn; this unit
// only landed here to stay off the OLE callback frame.
IReadOnlyList<string> refusedPaths = droppedPaths;
_ = Task.Run(() => CleanupNativeTemporaryDropFiles(refusedPaths));

// L1321-1324
else if (containsTemporaryFiles)
{
    IReadOnlyList<string> failedLaunchPaths = droppedPaths;
    _ = Task.Run(() => CleanupNativeTemporaryDropFiles(failedLaunchPaths));
}
```

同一文件内另有 **7 处**违反该纪律：

| 位点 | 形态 | 实际执行线程 |
|---|---|---|
| `:1318-1319` | `_ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => CleanupNativeTemporaryDropFiles(droppedPaths));` | **UI**（`ContinueWith` 无调度器参数 → `TaskScheduler.Current` = UI 调度器） |
| `:1564-1565` | `_ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => CleanupNativeTemporaryDropFiles(temporaryPaths));` | **UI**（同上） |
| `:1507` | `CleanupNativeTemporaryDropFiles(args.Paths);`（在 `TryEnqueue(async …)` lambda 的 Cancel 分支内） | **UI** |
| `:1584` | `CleanupIfTemporary` → `CleanupNativeTemporaryDropFiles(args.Paths)`（仅被 `ExecuteRightButtonLaunchChoice` 的 L1551/L1575 调用） | **UI** |
| `:1534` | `CleanupNativeTemporaryDropFiles(args.Paths);`（`TryEnqueue` 入队失败分支） | 调用方线程 = OLE 回调线程 |
| `:1762`、`:1857`、`:1897` | 直接调用，紧跟在 `RunOnNativeFileDropUiThread(...)` 之后 | 调用方线程 = **OLE 回调线程**（`RunOnNativeFileDropUiThread` 在非 UI 线程时只入队、不切换本线程，见 L1035-1042），即在 `OnDrop` 回调帧内做递归删除 |
| `:1975` | `ImportNativeFileDropAsync` 的 `finally` | await 续体所在线程（UI 调用方 → UI） |

**被调方确实是递归删除**：`src/DeskBox/Helpers/NativeDropMaterializationWorker.cs:88-126` `CleanupVirtualDropDirectories` 在通过 VirtualDrops 白名单校验后执行 `Directory.Delete(directory, recursive: true)`（L117）。该方法自身对每个目录 `try/catch`（L113-124），所以**不会抛异常**——本条不是异常安全，而是**线程与响应性**问题。

**触发条件**：浏览器/邮件客户端把一个较大的虚拟文件（数百 MB ~ 数 GB 的下载或附件）拖到文件组件上，用户选择"打开方式"（走 L1565）或该快捷方式启动成功（走 L1319）。20 秒后 `Directory.Delete(recursive: true)` 在 **UI 线程**上执行。

**影响**：分两种：

- 落在 UI 线程的（`:1319`、`:1565`、`:1507`、`:1584`、`:1975`）：删除期间整个进程的 UI 消息泵停摆——所有组件窗口、搜索弹窗、设置窗一起卡住，时长与临时目录体积成正比（机械盘上数 GB 可达数秒）。因为发生在"拖放已经成功、用户已经切回别的应用"之后，用户只会感到"DeskBox 莫名其妙卡了一下"，几乎不可能联想到拖放，也难以复现定位。
- 落在 OLE 回调帧的（`:1762`、`:1857`、`:1897`）：在 `IDropTarget::Drop` 的调用栈内做递归删除。这违反同文件反复强调的契约（L1366-1368 "the zero-result notification can fire from the OLE continuation, and the feedback surface must not be touched inside a callback frame (contract §23)"、L1380-1381 "the busy refusal fires inside the OLE Drop callback frame, so the toast leaves the frame"）。阻塞 OLE 回调会让拖放源（Explorer / 浏览器）的拖放事务一起卡住，Explorer 侧通常表现为拖放"卡住不结束"甚至超时放弃，是比 UI 卡顿更难诊断的形态。

**修法**：把 11 处统一收敛到一个私有助手，删除一律进线程池：

```csharp
private static void ScheduleNativeTemporaryDropCleanup(IReadOnlyList<string> paths)
{
    _ = Task.Run(() => CleanupNativeTemporaryDropFiles(paths));
}
```

对两处需要"延迟 20 秒等被启动的应用惰性读取"的场景，改为显式指定调度器，避免 `TaskScheduler.Current` 的隐式捕获：

```csharp
_ = Task.Delay(TimeSpan.FromSeconds(20))
        .ContinueWith(
            _ => CleanupNativeTemporaryDropFiles(droppedPaths),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
```

**为什么 `ContinueWith` 会回到 UI 线程**：`ContinueWith(Action)` 无调度器参数时使用 `TaskScheduler.Current`。这两个调用点都在 UI 线程上（`LaunchDroppedFilesResolved` 由 `DispatcherQueue.TryEnqueue` 进入，L1264；`ExecuteRightButtonLaunchChoice` 由 `TryEnqueue(async …)` 的 lambda 进入，L1515），而 WinUI 3 的 DispatcherQueue 在 UI 线程上安装了 `SynchronizationContext`，故 `TaskScheduler.Current` 即 UI 调度器。本仓自己依赖这一事实：`src/DeskBox/ViewModels/SearchPopupViewModel.cs:72` `_uiContext = SynchronizationContext.Current;` 就是在 UI 线程构造时捕获的。

**同根位点**：`ContentWidgetWindow.NativeDragDrop.cs` 全部 11 处 `CleanupNativeTemporaryDropFiles` 调用（L1297、1319、1324、1507、1534、1584、1762、1857、1897、1975 及定义 L2047）。另需注意：本仓 `Controls/WidgetShell.xaml.cs:1698`、`Helpers/UiDispatch.cs:515`、`Services/BoundedBackgroundWorkScheduler.cs:70`、`Services/DesktopAutoOrganizationSuppressionRegistry.cs:518` 也有无调度器参数的 `ContinueWith`，**不在 S3 范围**，建议 R22 交给对应段复查是否同样隐式回到 UI 线程。

---

## §3 观察项（不立案，供 R22 决策）

1. **`SearchPopupWindow.OnWindowClosed` 未释放 `_spacePreviewService`**：`SearchPopupWindow.xaml.cs:4448-4490` 的收尾非常完整（移除子类化、11 个 `-=`、故事板/计时器停止、CTS 释放、`ItemsSource = null`、两个 backdrop 控制器释放、`_viewModel.Dispose()`），但字段 `_spacePreviewService`（`SpacePreviewBroker`，声明于 L44）没有任何 `Dispose`/`Shutdown` 调用。若该类持有原生句柄或订阅，会在窗口关闭后残留。**本轮未读该类源码，不立案**，列为 R22 待验。

2. **`SearchPopupWindow.OnWindowClosed` 不复位 `IsPopupVisible`**：窗口关闭时该字段保持原值。由于 `HidePopup()`（L464）以它为早退条件，若关闭发生在弹窗可见期间，任何残留的 `TogglePopup()` 调用会走"隐藏"分支而非"显示"分支。窗口对象本身会被丢弃，影响面窄，故不立案。

3. **`SettingsWindow.Feedback.cs` 的 fire-and-forget 加载**：`ShowMyFeedbackDialogAsync:473` 的 `_ = LoadAsync();` 与 `:435` 的 `retryButton.Click += (_, _) => _ = LoadAsync();`。`LoadAsync` 内部网络调用已有 catch，但若它在 `await` 之后访问已关闭的对话框控件，仍可能抛。当前 UI 上表现为"加载后列表为空"。**P3 候选**，因未读到 `LoadAsync` 全文而暂不立案。

4. **`ShowInfoDialogAsync` 返回 `Task` 而非 `Task<ContentDialogResult>`**（`SettingsWindow.DataTools.cs:418-439`）：这使调用方无法区分"用户关闭了信息框"与"协调器放弃"，也让"用信息框做确认"的写法在类型层面不可能。若 R21-S3-03 要统一收敛，建议同时补一个 `ShowConfirmWhenFreeAsync` 返回 `Task<ContentDialogResult>`。

5. **`ContentWidgetWindow.Commands.cs` 的 flyout 交互租约回滚写得很到位**（L1327-1366）：`ShowAt` 抛异常时主动 `EndCompactInteraction()` + `EndWidgetInteraction("content-flyout-show-failed")`，注释准确指出"a failed show never raises Closed"。这是本段读到的**正面范例**，建议作为 R22 修复其他"租约泄漏"类问题的模板。

6. **`CloseWidgetFlyoutHandoff`（`ContentWidgetWindow.Commands.cs:1368-1396`）用 `Interlocked.Exchange` 保证 `Dispose` 幂等**，是本段第二个正面范例。

7. **`OnboardingWindow` 的 `StepCount = 4` 与 `GetStepPanel` 映射顺序不直观**（`xaml.cs:270-279`：index 0→`TaskStep3Panel`、1→`TaskStep4Panel`、2→`TaskStep2Panel`、3→`TaskStep5Panel`）。`ApplyTaskFlowResponsiveLayout`（L199-242）也按同样顺序显式列了 2/3/4，两边一致，**当前无缺陷**；但这是极易在后续加步骤时错位的隐式契约，建议改为具名枚举数组。

8. **`WidgetWindowBase.Collapse.cs:2889-2939` 的四个 compact 媒体按钮处理器**都是 `async void` + try/catch + `App.Log`，注释明确说明这是"same guard shape as the Grouping.cs handlers"，避免异常"vanishing into the global swallow"。**正面范例**，无需修改。

9. **启动/关闭链整体健壮，但 `ShutdownHardTerminateGrace = 3s` 与 `ArmShutdownExitBackstop(150s)` 之间存在数量级差**（`App.xaml.cs:193` / `:6740` 附近）。当前 `ShutdownSequence` 的每步都有 `Bounded` 上限、`ExecuteAsync` 逐步 catch，未发现可触发 150 秒挂死的路径；仅记录该兜底窗口偏长（异常情况下用户会看到进程"卡"两分半才被强杀）。**观察项**，不建议改。

---

## §4 架构与契约隐患（含已排除候选）

### §4.1 架构隐患

**A-1（对应 R21-S3-03 / S3-08）：对话框生命周期没有单一所有权。**

现状是三套并存的对话框打开方式：

1. `ShowDialogWhenFreeAsync` 协调器（`SettingsWindow.DialogCoordination.cs`，私有，仅 3 个外部调用点：`StorageAndUpdates.cs:444,493,652`）；
2. `ShowInfoDialogAsync` 便捷包装（`SettingsWindow.DataTools.cs:418`，已走协调器，本身即协调器的第 4 个调用点）；
3. 裸 `dialog.ShowAsync()`（**26 处**）。

外加"设置窗隐藏而非关闭"策略（`SettingsWindow.xaml.cs:433-454`）使 `XamlRoot` 的"是否可用"与"是否可见"脱钩。三者叠加的结果是：**同一个 `InvalidOperationException` 在 26 个地方各自决定要不要接**，而 `App.OnUnhandledException` 的 `Handled = true` 策略（R20-S3-01，记录不修）把这些失败统一变成静默。建议 R22 定一条硬契约：*任何 `ContentDialog.ShowAsync` 只允许出现在 `SettingsWindow.DialogCoordination.cs` 内部*，并用一条 Roslyn 分析器或至少一条 grep 门禁脚本守住（可复用 §6 的命令）。

**A-2（对应 R21-S3-01）："catch 块内做补偿动作"的补偿动作本身无保护。**

`PersistFeatureWidgetSelectionAfterAsync` 的 catch 里既有状态改写（`SetEnabled`）又有 IO（`SaveAsync`），二者都可能失败。这与 R20 的共性 C-3（`Handled = true` 吞异常）不同——这里是"补偿路径把异常重新放出来"。建议在 R22 的整改规范里加一条：*catch 块内的补偿必须自身可失败而不外抛*，并在 review checklist 里单列。

**A-3：`WidgetWindowBase.*`（约 9,800 行）与 `ContentWidgetWindow.*`（6,939 行）缺乏可独立审查的边界。**

两个族合计约 16,700 行，占 Views 的 42%，且共享 `WidgetShell`/`WidgetShellContentHost` 状态机。本轮只覆盖了其中 250 行。这是 R22 最大的结构性空白，建议按 `Collapse` / `Interaction` / `Bounds` / `NativeDragDrop` 四个主题拆段。

### §4.2 已排除候选（反向求证后推翻，附依据）

**E-1 · "Views 层存在未审计的递归删除/覆盖写"** — **推翻**。全量扫描 `Directory.Delete|File.Delete|Directory.Move|File.Move|File.Copy|Directory.CreateDirectory|File.WriteAll|File.ReadAll` 于 `src/DeskBox/Views/*.cs`，仅 5 处命中，且全部无害：

```
SearchPopupWindow.xaml.cs:4022: File.Move(path, targetPath);                    ← 单文件重命名，已校验目标存在性
SearchPopupWindow.xaml.cs:4026: Directory.Move(path, targetPath);               ← 单目录重命名
SettingsWindow.Feedback.cs:363: try { File.Delete(archivePath); } catch …       ← 删自身临时诊断包，有 catch
SettingsWindow.Maintenance.cs:425: Directory.CreateDirectory(directory);       ← 幂等建目录
SettingsWindow.StorageAndUpdates.cs:293: Directory.CreateDirectory(path);       ← 幂等建目录
```

**无 `Directory.Delete(..., recursive: true)`、无 `File.WriteAll*` 覆盖写**。破坏性删除全部经由 `IFileService.DeleteEntriesWithShellAsync(..., recycle: true, hwnd)` 下沉到 Services + 系统回收站。**Views 层不存在数据损坏面。**

**E-2 · "窗口/视图存在事件订阅泄漏（`+=` 无 `-=`）"** — **推翻**。对 `src/DeskBox/Views/*.cs` 全量抽取 `^\s*(\w+)\s*\+=\s*On\w+` 与 `^\s*(\w+)\s*-=\s*On\w+` 求差集，仅剩 `SearchPopupWindow.xaml.cs:178 Activated += OnWindowActivated` 与 `:179 Closed += OnWindowClosed` 两条——都是 `Window` 实例自身的事件，随实例回收。`App.Current.<event> +=` 形式的差集为**空**。`SearchPopupWindow.OnWindowClosed`（L4448-4490）与 `OnboardingWindow` 的 `Closed` 处理器（L123-140）都做了逐项对称退订。**订阅生命周期管理是本段的强项。**

**E-3 · "空 `catch { }` 在吞真实故障"** — **推翻**。9 处空体 catch 全部位于 COM/动画拆除路径：

```
SearchPopupWindow.xaml.cs:1173,1194,1215,1236   ← DisposeMicaController / DetachMicaControllerTarget / DisposeAcrylicController / DetachAcrylicControllerTarget
WidgetWindowBase.Backdrop.cs:542,563,641,662     ← 桌面背景层 detach
ReleaseNotesWindow.xaml.cs:373                   ← catch (OperationCanceledException)
WidgetWindowBase.Grouping.cs:558                 ← catch (OperationCanceledException)
```

`Select-String` 全量确认**不存在**裸 `catch { }` 吞掉业务失败的情形。

**E-4 · "长时间备份/还原会触发 90 秒启动看门狗误杀"** — **推翻**。`App.MarkStartupProgress()` 在长循环内被逐文件/逐块调用：`Services/DeskBoxDataBackupService.cs:521`（快照复制循环）、`:3168`（还原复制循环，注释明写 "A multi-gigabyte snapshot legitimately runs longer than the startup watchdog's stall window; each file proves progress"）、`:3647`（分块哈希/复制循环的 `progressMarkIntervalBytes`），另有 `WidgetManager.cs:1037`。`StartStartupWatchdog`（`App.Startup.cs`）仅在 `TickCount64 - s_lastStartupProgressTicks >= 90_000` 且 lifeline 未建立时才 `FailStartup`。**看门狗有真实的心跳覆盖。**

**E-5 · "并发关闭（`ShutdownForUpdateAsync` + `ExitApplication` + 系统关闭）会导致重复拆解/崩溃"** — **推翻**。`Services/ShutdownSequence.cs` 的 `RunAsync` 是重入保护的：

```csharp
lock (_gate)
{
    if (_completion is not null) return _completion;
    …
}
```

并发请求共享同一个 `_completion`，`ExecuteAsync` 逐步 catch（`ShutdownStepDeadlineExceededException` 且 `AbortFollowingStepsOnTimeout` 时 `TrySetResult(false)` 并停止；其他异常记日志后继续）。**双重关闭不是缺陷。**

**E-6 · "设置以 `SaveDebounced` 落盘，关闭时可能丢最后一次修改"** — **推翻**。关闭链 `settings-flush` 步骤（`App.xaml.cs:6970`）显式 `if (!await SettingsService.FlushPendingSaveAsync(notifySubscribers: false))`，另有 `App.xaml.cs:2571` 的注册路径。`SettingsService.SaveDebounced`（`SettingsService.cs:1457`）维护 `_debounceCts` / `_debounceGeneration` 并在 `FlushPendingSaveAsync`（`:1185`）中等待。Views 内 13 处 `SaveDebounced` 调用**全部**受此覆盖。同时确认 Views 内**没有**未 await 的 `SaveAsync` 调用。

**E-7 · "`TryApplyCustomBounds` 把逻辑 DIP 当物理像素混用"** — **推翻**。`SearchPopupWindow.xaml.cs:1330-1332` 注释明确持久化边界是物理像素，且 `TryApplyCustomBounds`（L1334-1335）用 `ToPhysicalPixels(MinPopupWidth, scale)` 把逻辑下限换算后再比较；`GetDefaultPopupPhysicalSize()`（L680-686）走同一换算。**设计自洽**。（该函数另有一个"交集即通过"的独立缺陷，已单列为 R21-S3-05，勿混淆。）

---

## §5 统计

### §5.1 立案分布

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 3 | R21-S3-01、R21-S3-02、R21-S3-03 |
| P3 | 6 | R21-S3-04、R21-S3-05、R21-S3-06、R21-S3-07、R21-S3-08、R21-S3-09 |
| **合计** | **9** | |

### §5.2 置信度分布

| 置信度 | 数量 | 编号 |
|---|---|---|
| 高 | 3 | R21-S3-01、R21-S3-02、R21-S3-04 |
| 中高 | 4 | R21-S3-03、R21-S3-05、R21-S3-06、R21-S3-09 |
| 中 | 2 | R21-S3-07、R21-S3-08 |

### §5.3 按文件分布

| 文件 | 立案 | 编号 |
|---|---|---|
| `OnboardingWindow.TaskFlow.cs` + `OnboardingWindow.xaml.cs` | 2 | R21-S3-01、R21-S3-06（其一） |
| `SettingsWindow.DataTools.cs` / `Maintenance.cs` / `HotkeyAndAppearance.cs` / `StorageAndUpdates.cs` / `Feedback.cs` | 2 | R21-S3-02、R21-S3-03 |
| `SearchPopupWindow.xaml.cs` | 2 | R21-S3-04、R21-S3-05 |
| `ContentWidgetWindow.Commands.cs` / `.NativeDragDrop.cs` / `.WindowInteraction.cs` | 2 | R21-S3-06（其中 5 处）、R21-S3-09 |
| `ScreenshotCaptureWindow.xaml.cs` | 1 | R21-S3-07 |
| `SettingsWindow.DialogCoordination.cs` + `SettingsWindow.xaml.cs` | 1 | R21-S3-08 |
| `App.xaml.cs` / `App.Startup.cs` / `ShutdownSequence.cs` / `StartupPipeline.cs` | **0** | 主壳未发现可立案缺陷（见 §4.2 E-4/E-5/E-6） |

### §5.4 与 R20 的对照

| R20 编号 | 状态 | 本轮结论 |
|---|---|---|
| `R20-S3-01`（`Handled = true` 策略） | 记录不修 | **不重复立案**；但其后果在 R21-S3-03 中被具体化为"确认框异常 → 按钮静默失效" |
| `R20-S3-02`（`ShowInfoDialogAsync` 走协调器） | 已修 | **确认无回归**：`SettingsWindow.DataTools.cs:418-439` 确实经 `ShowDialogWhenFreeAsync`；协调器 `InvalidOperationException` + `COMException 0x80000019` 双 catch 完好 |
| `R20-S3-03`（恢复重入互斥 + 确认/应用身份绑定） | 已修 | **确认无回归**；但同根位点未清干净 → **R21-S3-03**（26 个裸 `ShowAsync`） |

---

## §6 复核命令

以下命令均为**只读**，可直接复制执行（PowerShell，工作目录 `E:\DeskBox`）。

**R21-S3-01 — 引导页持久化链**

```powershell
Select-String -Path "src\DeskBox\Views\OnboardingWindow*.cs" -Pattern '_featureWidgetSelectionUpdateTask'
# 期望（缺陷态）：4 处命中，TaskFlow.cs:300,301 / xaml.cs:50,324；字段从无复位点
Select-String -Path "src\DeskBox\Views\OnboardingWindow.TaskFlow.cs" -Pattern 'await _settingsService.SaveAsync\(\)' -Context 2,1
# 期望（缺陷态）：L331 的 SaveAsync 处于 catch 块内且无 try 保护
```

**R21-S3-02 — 恢复默认设置**

```powershell
Select-String -Path "src\DeskBox\Views\SettingsWindow.Maintenance.cs" -Pattern 'RestoreDefaultSettingsButton_Click' -Context 0,30
# 期望（缺陷态）：末尾 await ViewModel.RestoreDefaultPreferencesAsync(); 无 try/catch
Select-String -Path "src\DeskBox\ViewModels\SettingsViewModel.PreferenceCommands.cs" -Pattern 'RestoreDefaultPreferencesAsync' -Context 0,45
# 期望（缺陷态）：try { … } finally { … }，无 catch
```

**R21-S3-03 — 未走协调器的 ShowAsync 清单**

```powershell
# 全部 ShowAsync 调用点
(Select-String -Path "src\DeskBox\Views\*.cs" -Pattern '\.ShowAsync\(').Count
# 期望：28
# 走协调器的调用点
Select-String -Path "src\DeskBox\Views\*.cs" -Pattern 'ShowDialogWhenFreeAsync'
# 期望：5（定义 2：DialogCoordination.cs:18 与 :44 所在类；调用 3：StorageAndUpdates.cs:444,493,652）
# 差集即残留面（26 处）
Select-String -Path "src\DeskBox\Views\*.cs" -Pattern '\.ShowAsync\(' | Where-Object { $_.Filename -ne 'SettingsWindow.DialogCoordination.cs' } |
  ForEach-Object { "{0}:{1}: {2}" -f $_.Filename,$_.LineNumber,$_.Line.Trim() }
```

**R21-S3-04 — 纯大小写重命名**

```powershell
Select-String -Path "src\DeskBox\Views\SearchPopupWindow.xaml.cs" -Pattern 'StringComparison.OrdinalIgnoreCase' -Context 3,3
# 期望（缺陷态）：L4011 用 OrdinalIgnoreCase 做"路径未变"判断后直接 return
```

**R21-S3-05 — 弹窗边界交集校验**

```powershell
Select-String -Path "src\DeskBox\Views\SearchPopupWindow.xaml.cs" -Pattern 'bool intersects' -Context 2,6
# 期望（缺陷态）：仅 intersects 判定，无 Math.Clamp 夹取
```

**R21-S3-06 — async lambda 进 TryEnqueue**

```powershell
Select-String -Path "src\DeskBox\Views\*.cs" -Pattern 'TryEnqueue\(async' -Context 0,6
# 期望：8 处命中，其中仅 Commands.cs:746 与 WidgetWindowBase.Interaction.cs:921 的上下文含 try
# 无保护者：NativeDragDrop.cs:1496、Commands.cs:144、Commands.cs:421、
#           WindowInteraction.cs:392、WindowInteraction.cs:467、OnboardingWindow.xaml.cs:101
```

**R21-S3-07 — Close 后的 finally 置位**

```powershell
Select-String -Path "src\DeskBox\Views\ScreenshotCaptureWindow.xaml.cs" -Pattern 'Close\(\);' -Context 3,10
# 期望（缺陷态）：L1799 / L1819 的 Close() 在 try 内，L1826 起的 finally 仍操作三按钮
```

**R21-S3-08 — 协调器重试窗口 + 隐藏而非关闭**

```powershell
Select-String -Path "src\DeskBox\Views\SettingsWindow.DialogCoordination.cs" -Pattern 'maxAttempts|Task.Delay'
# 期望：maxAttempts = 12；Task.Delay(250) → 上限 ≈ 2.75s
Select-String -Path "src\DeskBox\Views\SettingsWindow.xaml.cs" -Pattern 'args.Cancel = true' -Context 3,8
# 期望：L442 取消关闭 + _appWindow.Hide()，未关闭已打开的 ContentDialog
```

**R21-S3-09 — 递归删除的线程归属**

```powershell
Select-String -Path "src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs" -Pattern 'CleanupNativeTemporaryDropFiles'
# 期望：11 处；其中 L1297 / L1324 用 Task.Run（正确），
#       L1319 / L1565 用 ContinueWith 无调度器参数（隐式回 UI 线程），
#       其余 7 处同步调用
Select-String -Path "src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs" -Pattern 'ContinueWith' -Context 2,2
# 期望（缺陷态）：两处均为 Task.Delay(...).ContinueWith(_ => …)，无 TaskScheduler.Default
Select-String -Path "src\DeskBox\Helpers\NativeDropMaterializationWorker.cs" -Pattern 'Directory.Delete' -Context 3,2
# 期望：L117 Directory.Delete(directory, recursive: true)（逐目录 try/catch，不抛但会阻塞调用线程）
```

**回归护栏（建议加入 R22 门禁）**

```powershell
# 契约门禁：ContentDialog.ShowAsync 只允许出现在协调器内
$violations = Select-String -Path "src\DeskBox\Views\*.cs" -Pattern '\.ShowAsync\(' |
  Where-Object { $_.Filename -ne 'SettingsWindow.DialogCoordination.cs' }
if ($violations.Count -gt 0) {
  $violations | ForEach-Object { "VIOLATION {0}:{1}" -f $_.Filename,$_.LineNumber }
  exit 1
}
```

---

## §7 自评

### §7.1 本轮做得好的地方

1. **反向求证贯彻到位**：7 条已排除候选（E-1…E-7）全部有可复现的扫描命令与命中数，其中 E-1（破坏性 IO 全在 Services）、E-2（事件订阅零泄漏）、E-5（关闭重入保护）、E-6（`SaveDebounced` 有关闭期 flush）四条是**推翻了我自己的初始假设**——开审时我预期"Views 里一定有裸删除/一定有订阅泄漏/关闭链一定有并发漏洞"，实测代码质量明显高于预期。E-4（长还原触发看门狗）也是我一开始最想立案的一条，被 `MarkStartupProgress` 的逐文件心跳直接推翻。
2. **立案项全部有 `file:line` 与 `Select-String` 复核**，且给出了可直接执行的 §6 复核命令与 §6 末尾的门禁脚本。
3. **区分了"真缺陷"与"已记录不修"**：`R20-S3-01` 未重复立案，而是把它的后果在 R21-S3-03 里具体化；`R20-S3-02`/`R20-S3-03` 做了独立回归确认。
4. **每条立案都给了同根位点清单**，其中 R21-S3-03 列出了完整 26 处待收敛位点（含 2 处共享 x:Name 实例）、R21-S3-09 列出了 11 处清理调用点，可直接作为 R22 的工作项。
5. **明确标注了"已确认不是缺陷"的设计**（物理像素边界、`ContentWidgetWindow` 的 flyout 租约回滚、`CloseWidgetFlyoutHandoff` 的幂等 Dispose），避免后续复审重复劳动。
6. **对已写下的数字做了二次核对**：初稿引用的多处模式扫描计数（`async void` 133、`.ShowAsync(` 41、`TryEnqueue` 85 等）在复核阶段用 `Select-String` 实测后全部改正为 82 / 28 / 82，并据此把 R21-S3-03 的残留面从 37 处修正为 26 处、把 R21-S3-06 从单点 P3 升级为覆盖 6 处的系统性 P3。**初稿的扫描数字不可信这一点，本身值得记入流程教训**（压缩摘要传递的计数未经复核）。

### §7.2 本轮的不足（诚实）

1. **深读量不足**：约 7,600 行 vs 目标 10,000 行，缺口约 24%。`WidgetWindowBase.Collapse.cs`（4964 行）只读了 95 行；`ScreenshotPinWindow.xaml.cs`（764 行，15 处 `catch (Exception ex)`）**完全未读**；`ContentWidgetWindow.NativeDragDrop.cs` 读了约 900/2055 行。§1.4 已给出完整未读清单与部分深读的区段。
2. **`GlanceWidgetSettingsSection`（1126）与 `DesktopOrganizationSettingsSection`（1042）** 是派单点名要补齐的两个文件，本轮**只做了模式扫描，未逐行深读**。这是最直接的覆盖缺口。
3. **R21-S3-07 与 R21-S3-08 的置信度只有"中"**：前者依赖 WinUI 3 `Close()` 与内容树拆解的时序假设，静态无法证伪"其实不会抛"；后者依赖"用户会在对话框打开时点 X"这一交互路径，实际可复现性未验证。
4. **`TryEnqueue` 只覆盖了 async lambda 形态**：全量 8 处 `TryEnqueue(async …)` 已逐条读完并判定（6 处无保护 → R21-S3-06），但其余 74 处同步 lambda / 方法组形态未逐条核查其内部是否有 try。
5. **`SettingsWindow.QuickCaptureColors.cs:73` 的 `QuickCaptureClipboardColorEditor.ShowAsync(...)`** 是一个自定义（非 `ContentDialog`）对话框，其并发/重入语义本轮未读源码确认，仅按"非协调器"归类进 R21-S3-03 的同根清单。
6. **P1/P0 为 0 可能是"读得不够"而非"确实没有"**：`ScreenshotPinWindow.xaml.cs`（15 处 catch、GDI/位图句柄生命周期）与 `WidgetWindowBase.Collapse.cs`（4964 行、12 处 catch）是最可能藏 P1 的两个文件，本轮均未深读。
7. **R21-S3-09 的"隐式回 UI 线程"依赖 WinUI 3 安装 `SynchronizationContext` 这一运行时事实**，静态审查只能通过本仓自己的用法（`SearchPopupViewModel.cs:72`）间接佐证，未做运行时验证。若该前提不成立，本条降级为"调度器归属不明确，靠巧合正确"的 P3。

### §7.3 给 R22 的优先级建议

1. **先修 R21-S3-01**（唯一"用户被永久卡死"的缺陷，且修法只有 10 行）。
2. **再做 R21-S3-03 的收敛**（26 处 → 0 处，一次性消除整类"按钮没反应"投诉），顺带解决 R21-S3-08。
3. **补读 `ScreenshotPinWindow.xaml.cs` + `WidgetWindowBase.Collapse.cs` + `ContentWidgetWindow.NativeDragDrop.cs` 未读区段**，这三处是 P0/P1 最可能的藏身处。
4. R21-S3-02 / 04 / 05 / 06 / 07 / 09 可随常规批次修复；其中 06 与 09 修法相同（都建议抽一个统一的"线程池 + try"助手），可合并为一个 PR。

---

*报告结束。全程纯静态审查，未运行应用、未执行构建/测试、未修改任何源码/配置/脚本/测试。*
