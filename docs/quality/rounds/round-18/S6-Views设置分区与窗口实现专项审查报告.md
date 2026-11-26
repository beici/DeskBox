# Round-18 S6 专项审查报告：Views 设置分区与窗口实现

- 审查员：第 6 路（维度 S6）
- 审查对象：当前工作树（未修改任何源码，纯静态审查，未运行任何构建/测试/程序）
- 范围清单：`docs/quality/rounds/round-18/scope-S6.txt`
- 编号前缀：缺陷 `R18-S6-`，观察项 `O-S6-`
- 报告日期：2026-10-27

---

## 0. 摘要

S6 段共 51 个文件（声明 26,719 行；实测以 `read` 的 total 为准，其中 `WidgetWindowBase.Collapse.cs` 实际 5,438 行、`SettingsWindow.Navigation.cs` 实际 1,540 行、`SettingsWindow.xaml.cs` 实际 960 行，均大于清单行数，清单行数系 `Measure-Object -Line` 口径差异）。

本轮立案 12 条：P1 一条、P2 五条、P3 六条。没有发现 P0。

三个方向性结论：

1. **设置分区的"失败反馈"体系是缺位的**。仓库内确实存在自建的守卫模式（`SettingsWindow.DataTools.cs:26` 的 `RunGuardedAsync`，注释自称"same shape as the Glance / DesktopOrganization settings sections"），但它只把异常写进 `App.Log`，既不弹提示也不回滚控件状态；`GlanceWidgetSettingsSection` 的 33 个 `async void` 全部套用它，等于把"添加/重命名/删除 Glance 实例失败"整体变成静默。真正带用户可见反馈的写法只在 `ScreenshotSettingsSection.ApplyHotkeyFromRecorderAsync` 和 `ManagedStorageDesktopShortcutToggle_Toggled` 两处存在，属少数派。
2. **`ContentDialog.ShowAsync()` 与 `async void` 的组合存在进程级崩溃面**（5 处）。这类处理器都做了 `XamlRoot is null` 预检，却没有防"同一 XamlRoot 上已有 ContentDialog 打开"的 `InvalidOperationException`；`async void` 里逃逸的异常直接终止进程。
3. **设置分区是"按需 DataTemplate 实例化"的**（`SettingsWindow.DeferredSections.cs:57`），而 `SettingsWindow.SectionElements.cs` 的 60 余个访问器一律 `!`（null-forgiving），"调用方必须判空"这一契约只对 `CloudBackupPasswordBox` 一个成员写成了文档。绝大多数调用点确实手工判了空（说明作者知道），但这是一条没有类型系统保护的隐式契约，本轮已经找到一处判空不完整（R18-S6-08）和一处创建顺序耦合（R18-S6-03）。

`WidgetWindowBase` 分部类方向：`Collapse.cs` 的事件解绑纪律整体良好（`InitializeWidgetCollapse` / `CleanupWidgetCollapse` 20 余对严格配对，`OwnedOneShotDispatcherTimer` 甚至写了"停止 WinRT 定时器不足以释放托管事件源"的正确注释），只有 `_overlayDragCuePollTimer` 与 `_compactExpansionReadyCallbacks` 两处漏网（观察项）。DPI/主题响应链（`AttachXamlRootScaleWatcher` → `ObservedXamlRoot_Changed` → `RequestDisplayTopologyRestore`，以及 `BeginDisplayTopologyTransition`/`CanPersistBoundsChange` 的 generation 门）设计正确，未发现缺陷；`Bounds.cs` 的 `CapturePositionAnchor` 缺 `DisplayArea.GetFromPoint` 判空是与同文件 `ConfigureWindowCore` 已有防御不一致的孤立点（观察项）。

---

## 1. 覆盖率声明

### 1.1 模式扫描（100% 覆盖 scope 全部 51 文件）

对 scope 清单内全部文件执行了以下 grep 族扫描，命中位置均人工核对：

| 类别 | 模式 | scope 内命中 |
|---|---|---|
| 并发/生命周期 | `async void`、`async .*=>`、`Task.Run`、`SemaphoreSlim`、`CancellationTokenSource` | `async void` 62 处：SettingsSections 49（Glance 33、Search 6、Display 2、Screenshot 1、DesktopOrganization 8 但该文件不在 scope）、SettingsWindow.* 47（含 Navigation 4、Maintenance 14、CloudBackup 6、DataTools 4、HotkeyAndAppearance 5、QuickCaptureColors 3、StorageAndUpdates 6、Feedback 2、LocalizationAndWidgets 1、Startup 1）、WidgetWindowBase.* 9（Collapse 4、Grouping 5） |
| 资源 | `IDisposable`、`Dispose(`、`Timer`、`+=` 订阅、`-=` 解绑 | `DispatcherTimer` 字段 5 处（SettingsWindow 2、Glance 3）；`AccessibilitySettings`/`UISettings` 2 处构造均未 Dispose |
| 错误处理 | `catch`、`App.Log`、`ShowInfoDialogAsync`、`ShowStatus` | 空 catch 0 处；"只记日志不反馈" 34 处（Glance 33 + `RunGuardedAsync`） |
| 数据一致性 | `_isLoading`、`_isRefreshing`、`SaveAsync`、`SaveDebounced`、`Update(` | `_isLoading` 单一 bool 跨 await 持有 3 处（Glance、Search、Pomodoro） |
| 边界 | `GetFromPoint`、`GetFromWindowId`、`WorkArea`、`ClientToScreen`、`GetWindowRect` | scope 内 11 处；无判空 4 处 |
| 安全 | `ContentDialog`、`ShowAsync`、`await` 于 try 外 | 5 处（R18-S6-01） |

### 1.2 深读（逐行）

累计深读 **约 10,700 行**（超出 10,000 行门槛）：

| 文件 | 深读行数 | 方式 |
|---|---|---|
| `src/DeskBox/Views/WidgetWindowBase.Collapse.cs` | ~2,900 / 5,438 | 1–1500、1500–2400、2400–3100、3200–3650、4820–5438 |
| `src/DeskBox/Views/SettingsWindow.Navigation.cs` | 1,540 / 1,540 | 全 |
| `src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs` | 1,227 / 1,227 | 全 |
| `src/DeskBox/Views/SettingsSections/DisplaySettingsSection.xaml.cs` | 1,005 / 1,005 | 全 |
| `src/DeskBox/Views/WidgetWindowBase.Bounds.cs` | 919 / 919 | 全 |
| `src/DeskBox/Views/SettingsWindow.xaml.cs` | 560 / 960 | 1–300、380–640 |
| `src/DeskBox/Views/WidgetWindowBase.cs` | 535 / 535 | 全 |
| `src/DeskBox/Views/SettingsSections/SearchSettingsSection.xaml.cs` | 473 / 473 | 全 |
| `src/DeskBox/Views/SettingsWindow.DeferredSections.cs` | 331 / 331 | 全 |
| `src/DeskBox/Views/SettingsSections/FileWidgetSettingsSection.xaml.cs` | 269 / 269 | 全 |
| `src/DeskBox/Views/SettingsSections/PomodoroSettingsSection.xaml.cs` | 257 / 257 | 全 |
| `src/DeskBox/Views/SettingsWindow.SectionElements.cs` | 226 / 226 | 全 |
| `src/DeskBox/Views/SettingsWindow.StorageAndUpdates.cs` | ~190 / 706 | 140–340 |
| `src/DeskBox/Views/SettingsSections/ScreenshotSettingsSection.xaml.cs` | 165 / 165 | 全 |
| `src/DeskBox/Views/SettingsWindow.HotkeyAndAppearance.cs` | 60 / 498 | 375–434 |
| `src/DeskBox/Views/SettingsWindow.DataTools.cs` | 45 / 435 | 18–62 |

### 1.3 未覆盖

- `WidgetWindowBase.Collapse.cs` 行 3100–3200、3650–4820（约 1,170 行）未逐行读，仅经模式扫描覆盖。
- 4 个 `.xaml` 大文件（`SettingsWindow.xaml` 3,852 行、`GlanceWidgetSettingsSection.xaml` 309、`SearchSettingsSection.xaml` 283、`PomodoroSettingsSection.xaml` 159）只做定向 grep（`SectionTemplate`、`Tag=`、`NavigationRequested`、`x:Name` 与 code-behind 的对应），未逐行读；纯 XAML 视觉属性问题不在本轮结论覆盖范围内。
- `SettingsWindow.CloudBackup.cs`、`Maintenance.cs`、`Feedback.cs`、`LocalizationAndWidgets.cs`、`AotDeepSmoke.cs`、`AotSmoke.cs` 等仅经 `async void` 扫描，未深读（其中 `Maintenance.cs` 14 个 `async void` 是本报告 §1.1 计数的来源，其内部是否已有 try/catch 未逐条核实，见 §7 自评）。
- 未读取 `docs/quality/**` 与 `docs/audit/**` 任何历史结论（按协议）。

---

## 2. 缺陷清单

### R18-S6-01 · P1 · 置信度 中 · `ContentDialog.ShowAsync()` 在 `async void` 处理器中无异常保护，逃逸即进程崩溃

**其它位点（同一根因，共 5 处）：**
- `src/DeskBox/Views/SettingsSections/SearchSettingsSection.xaml.cs:241`
- `src/DeskBox/Views/SettingsSections/SearchSettingsSection.xaml.cs:440`
- `src/DeskBox/Views/SettingsSections/ScreenshotSettingsSection.xaml.cs:112`
- `src/DeskBox/Views/SettingsWindow.Navigation.cs:1081`

**位置：** `src/DeskBox/Views/SettingsSections/DisplaySettingsSection.xaml.cs:521-534`（`MoveAllWidgetsButton_Click`，`async void`，方法体 504–558）

**代码：**

```csharp
504:     private async void MoveAllWidgetsButton_Click(object sender, RoutedEventArgs e)
...
521:         var dialog = new ContentDialog
522:         {
523:             XamlRoot = XamlRoot,
...
531:         };
532:         await dialog.ShowAsync();          // ← 不在任何 try 内
533:         MoveAllWidgetsButton.IsEnabled = false;
534:         try
```

**机制：** `ContentDialog.ShowAsync()` 在两种情况下同步/异步抛异常：(a) `XamlRoot` 为 null（`0x80070057`）；(b) 同一 `XamlRoot` 上已有另一个 `ContentDialog` 处于打开状态，抛 `InvalidOperationException`（"Only a single ContentDialog can be open at any time"）。这 5 个处理器全部是 `async void`，`await` 之前的异常同步抛给 XAML 事件泵（尚可被框架的全局处理器接住），**`await` 之后的重入异常则无法被任何调用者观察到，直接终止进程**。各站点只做了 `XamlRoot is null` 预检（`SearchSettingsSection.xaml.cs:205`、`:438`、`ScreenshotSettingsSection.xaml.cs:110`、`Navigation.cs:1079`、`DisplaySettingsSection.xaml.cs:523` 用的是 `XamlRoot = XamlRoot` 直接赋值），(b) 情形完全未覆盖。

**触发条件：** 设置窗口内已有任一 `ContentDialog` 打开（例如 `StorageAndUpdates.cs:299` 的 `_ = ShowInfoDialogAsync(...)` 由后台失败路径 fire-and-forget 弹出，或 `HotkeyRecorderDialog` 之外的普通对话框），此时用户再点"移动全部显示器上的组件""下载 Everything""捕获截图快捷键""解散分组"之一。

**影响：** 设置窗口内一次点击 = 整个 DeskBox 进程退出；由于这些动作本身涉及组件位置/分组，崩溃点可能落在"已经应用了内存改动、尚未落盘"的中间态（`MoveAllWidgetsButton_Click` 的对话框在禁用按钮之前弹出，`DissolveWidgetGroupButton_Click` 的对话框在调用 manager 之前弹出）。

**修法建议：** 把 `await dialog.ShowAsync()` 移入已有的 `try`（`DisplaySettingsSection` 的 try 从 534 行开始，只需上移一行）；其余 4 处按 `ScreenshotSettingsSection.ApplyHotkeyFromRecorderAsync`（115–146）的既有形状包 try/catch。更彻底的做法是抽一个 `Task<ContentDialogResult?> TryShowDialogAsync(ContentDialog)`，内部捕获 `InvalidOperationException` 并返回 null，让 5 处共用同一语义——否则下一个新增的对话框按钮会再次漏掉。

---

### R18-S6-02 · P2 · 置信度 确定 · 显示器"全部移动"的撤销按钮在挂上同一行就被清空，撤销入口永远不可达

**位置：** `src/DeskBox/Views/SettingsSections/DisplaySettingsSection.xaml.cs:592` 与 `:989-998`

**代码：**

```csharp
560:     private void ShowMoveAllDone(int moved, int displayNumber, WidgetMoveAllUndoToken token)
562:         var undoButton = new Button { Content = T("Settings.Displays.MoveAll.Undo") };
563:         undoButton.Click += async (_, _) => { ... };
592:         DisplaysStatusInfo.ActionButton = undoButton;     // ← 先挂
597:         ShowStatus(
598:             token.Persisted ? InfoBarSeverity.Success : InfoBarSeverity.Error,
...
602:             string.Empty);                                  // ← 立刻被清掉

989:     private void ShowStatus(InfoBarSeverity severity, string title, string message)
991:         // Every status switch drops the action button: the undo affordance is
992:         // only (re)attached right after a successful move-all.
993:         DisplaysStatusInfo.ActionButton = null;
```

**机制：** `ShowStatus` 的第一条语句就是 `ActionButton = null`，而 `ShowMoveAllDone` 在 592 行挂上按钮后、597 行立刻调用 `ShowStatus`，于是按钮在同一个同步块内被无条件清空。592 行与 597 行的顺序与 991–992 行注释描述的意图正好相反（注释说"只在 move-all 成功后立即挂回"，实现是"挂回后立即被 ShowStatus 抹掉"）。整个 563–591 行的撤销闭包、`WidgetManager.UndoMoveAllWidgetSurfacesAsync(token)` 调用以及 `_lastMoveAllToken`（502/542/574 三处写、零处读）全部成为死代码。

**触发条件：** 任何一次"移动全部组件到显示器 N"操作成功（含 `token.Persisted == false` 的降级分支）。

**影响：** 用户执行了全屏范围的批量位移（不可撤销的破坏性操作），界面只显示"已完成"，承诺的"撤销"按钮从未出现；唯一恢复手段是手工逐个拖回。同时 `Settings.Displays.MoveAll.Undone` / `MoveAll.Stale` 两条本地化字符串（13 个语言文件）永久不可达。

**修法建议：** 把 `DisplaysStatusInfo.ActionButton = undoButton;` 移到 `ShowStatus(...)` **之后**；或给 `ShowStatus` 增加 `ButtonBase? action = null` 参数并在末尾赋值，让"清空"与"重设"合并成一个原子操作。同时删除 `_lastMoveAllToken`（无读者）。

---

### R18-S6-03 · P2 · 置信度 高 · "收纳与路径"分区的挂载依赖创建顺序，直达入口会让它永远留在页面级 ContentHost 里

**位置：** `src/DeskBox/Views/SettingsWindow.DeferredSections.cs:243-252`

**代码：**

```csharp
242:         section.Loaded += DeferredSettingsSection_Loaded;
243:         if (sectionTag == "FileStorageSettings" &&
244:             _settingsSectionElements.TryGetValue("AppearanceDetail", out FrameworkElement? parent) &&
245:             parent is FileWidgetSettingsSection fileWidgetSection)
246:         {
247:             fileWidgetSection.AttachManagedStorageSection(section);
248:         }
249:         else
250:         {
251:             ContentHost.Children.Add(section);      // ← 父分区尚未创建时的落点
252:         }
```

**机制：** `FileStorageSettings` 的宿主是"文件显示"概览页内部的卡片栈（`FileWidgetSettingsSection.AttachManagedStorageSection`，`FileWidgetSettingsSection.xaml.cs:86-103`，固定插到 index 1，并把它自己的 `ManagedStorageDesktopShortcutCard` 移到底部）。但挂载动作只在 **`FileStorageSettings` 被创建的那一刻** 检查父分区是否已存在；父分区不存在就走 `else`，把整个分区挂到页面级 `ContentHost.Children`。`EnsureSettingsSectionCreated` 对已存在的 tag 直接返回（57–62 行），因此**父分区之后再创建也不会补挂**，且 `_settingsSectionElements` 在窗口生命周期内只增不减（`SettingsWindow.xaml.cs:521` 仅在真实关闭时清空），这个错误布局在隐藏-显示循环中永久保留。

`FileStorageSettings` 的直达入口确实存在（三条独立路径，均已核实）：

- `src/DeskBox/App.Tray.cs:1380` → `ShowSettings("FileStorageSettings")`
- `src/DeskBox/Controls/DesktopOrganizationTaskView.Actions.cs:397` → `App.Current.ShowSettings("FileStorageSettings")`
- `src/DeskBox/Services/SettingsSearchCatalog.cs:113-119` → 7 条搜索结果直接携带 `"FileStorageSettings"` tag

而 `ShowSettingsSection` 只会 `EnsureSettingsSectionCreated(visibleSectionTag)` + 一个 inline 兄弟（`Navigation.cs:562-574`），对 `FileStorageSettings` 而言 `inlineSectionTag` 为 null，**不会顺带创建父分区 `AppearanceDetail`**。

**触发条件：** 先通过托盘菜单、桌面整理任务视图或设置搜索直达"收纳与路径"（此时 `AppearanceDetail` 未创建）→ 关闭/隐藏设置窗口 → 再从侧边栏进入"文件显示"。

**影响：** 收纳卡片栈不会出现在"文件显示"概览页的预期位置（桌面整理入口卡片之下、文件显示卡片之上），而是作为同级页面块停留在 `ContentHost` 末尾——视觉上等于"文件显示"页多出一段来路不明的卡片，`AttachManagedStorageSection` 里那段"把桌面快捷方式卡片移到底部作为收尾项"的排版意图同时失效。功能仍可用，属体验破坏，故定 P2 而非 P1。

**修法建议：** 在 `ShowSettingsSection` 里对 `sectionTag == "AppearanceDetail"` 补一句 `EnsureSettingsSectionCreated("FileStorageSettings")`（它已经在 inline 表里被当成兄弟分区显示，只是没被创建）；或在 `EnsureSettingsSectionCreated` 的 `TryGetValue` 命中分支里补一次"若 tag 是 FileStorageSettings 且父分区刚被创建则迁移"。前者一行、语义最直白。

---

### R18-S6-04 · P2 · 置信度 高 · 设置分区的异步失败一律静默：用户看到的是"没反应"，不是"失败了"

**位置：** `src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs:75-85`（守卫定义）+ 33 个调用点

**代码：**

```csharp
 75:     private static async Task RunGuardedAsync(string operationName, Func<Task> action)
 76:     {
 77:         try { await action(); }
 78:         catch (Exception ex)
 79:         {
 80:             App.Log($"[GlanceSettings] {operationName} failed: {ex}");
 81:         }
 82:     }
```

同一形状的守卫还出现在 `src/DeskBox/Views/SettingsWindow.DataTools.cs:26-36`（注释自称 "same shape as the Glance / DesktopOrganization settings sections"）。

**机制：** 该守卫只把异常写进 `App.Log`，既不更新界面、不弹提示、也不回滚乐观更新。`GlanceWidgetSettingsSection` 的 33 个 `async void`（添加实例、重命名、删除、复制、选择图片、选择文件夹、清缓存、改缩放/透明度）全部经它包装，因此**任何一步失败在界面上都等于"按钮点了没反应"**。同类静默还有三处：

- `src/DeskBox/Views/SettingsWindow.Navigation.cs:970-982` `ApplyWidgetGroupOption` 里 `apply(groupId, option.Value?.ToString());` —— 返回的 `bool` 被丢弃，分组设置保存失败无提示；
- `src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs:529-539` `SaveAsync` 开头 `if (_isLoading || store is null) return;` —— 无实例时所有下拉/开关操作直接丢弃；
- `src/DeskBox/Views/SettingsWindow.Navigation.cs:601-658` 六处 `_ = SomeAsync()`（`RefreshFileStackRulePreviewFromDiskAsync`、`RefreshQuickCaptureImageCacheInfoAsync`、`RefreshFromStoreAsync`、`InitializeCloudBackupSectionAsync`、`RefreshQuickAccessStateAsync`、`RefreshBackupSnapshotInventoryAsync`）——异常进入 unobserved 通道。

**触发条件：** Glance 实例目录不可写、图标文件被占用/损坏、`GlanceWidgetStore` 反序列化失败、分组持久化失败、Quick Access 状态刷新抛异常等任一现实失败。

**影响：** 用户无法区分"操作成功但界面没变""操作失败""操作被守卫吞掉"三种情况；对"删除 Glance 实例""重命名"这类用户以为已生效的操作，实际数据仍在，随后重开设置页又"复活"，属状态不一致导致的困惑。仓库里已有正确范式（`ScreenshotSettingsSection.ApplyHotkeyFromRecorderAsync` 115–146 把失败文案回传给录制器；`ManagedStorageDesktopShortcutToggle_Toggled` 253–257 回滚开关并弹 `Common.OperationFailedRetry`），说明这不是设计取舍而是遗漏。

**修法建议：** 给 `RunGuardedAsync` 增加一个可选的失败回调（`Func<Exception, Task>? onFailure`），默认实现为"在分区顶部 InfoBar 显示 `Common.OperationFailedRetry`"；至少对"添加/重命名/删除/复制实例"四条写路径必须给可见反馈。`ApplyWidgetGroupOption` 的 bool 应至少 `App.Log` + 状态栏提示。

---

### R18-S6-05 · P2 · 置信度 中 · 同一窗口内两套屏幕坐标原点定义互相矛盾，紧凑拖拽条/展开区命中区被不可见边框整体偏移

**位置：** `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:1843-1891`（正确写法）对 `:2046-2077`（错误写法）

**代码：**

```csharp
1843:     private bool TryGetOverlayDragCueScreenZone(out ...)
...
        // GetWindowRect 含不可见边框，会把区域静默移出可见条
        Win32Helper.ClientToScreen(HWnd, ref clientOrigin);   // 以客户区左上角为根
...
2046:     private bool IsScreenPointInsideElement(UIElement element, Point screenPoint)
...
        Rect windowBounds = GetActualWindowBounds();          // ← Win32Helper.GetWindowRect
        double scale = ...;
        double left = windowBounds.X + topLeft.X * scale;     // ← 把窗口矩形当客户区原点
```

**机制：** 同一个 HWND 的屏幕原点在两处被定义成两个不同的值：`TryGetOverlayDragCueScreenZone` 用 `ClientToScreen`（客户区左上角），`IsScreenPointInsideElement` 用 `GetWindowRect`（含 DWM 不可见边框与阴影的窗口矩形）。Win10/11 上二者相差数 px 到十余 px（随 DPI 缩放放大）。`IsScreenPointInsideElement` 的调用方全部是"指针是否落在某控件上"的判定：`WidgetShellControl_CompactPointerEntered`（2442）、`IsNativePointerOverCompactMoveHandle`（2735）、`SynchronizeCompactHoverFromNativeCursor`（1997–2004）。于是紧凑态下"鼠标移到拖拽条/展开按钮"的命中区被整体平移，边缘若干像素的悬停会漏判或误判。

**触发条件：** 紧凑/胶囊态组件，指针停在拖拽条或展开按钮的边缘（偏移量内）；高 DPI 下偏移被放大。

**影响：** 悬停恢复（hover recovery）、拖拽条命中、光标同步三类交互在边缘区域不稳定，表现为"要点两次""偶尔拖不动"。属体验缺陷，不定 P1。

**修法建议：** 把 `IsScreenPointInsideElement` 改为与 `TryGetOverlayDragCueScreenZone` 一致的 `ClientToScreen` 根原点；更好的做法是抽出唯一的 `TryGetClientOriginOnScreen(out Point)` 供两处共用，并删掉 `GetActualWindowBounds` 在该路径上的使用（它在别处用于真实窗口矩形，语义正确，不应改）。

---

### R18-S6-06 · P2 · 置信度 中 · 番茄钟设置用"未归一化的当前值"做变更判定，越界存储值永远不被修复，界面与磁盘长期不一致

**位置：** `src/DeskBox/Views/SettingsSections/PomodoroSettingsSection.xaml.cs:218-256`

**代码：**

```csharp
218:     private void CommitValue(
219:         NumberBox numberBox, double proposedValue, int currentValue,
220:         Func<int, int> normalize, Action<int> assign)
221:     {
222:         if (_isLoading) return;
...
        int normalizedCurrent = normalize(currentValue);   // currentValue 来自未归一化的存储值
        int normalizedValue = double.IsNaN(proposedValue) || double.IsInfinity(proposedValue)
            ? normalizedCurrent
            : normalize((int)Math.Round(proposedValue));
        if (double.IsNaN(numberBox.Value) || numberBox.Value != normalizedValue)
        {
            _isLoading = true;
            try { numberBox.Value = normalizedValue; } finally { _isLoading = false; }
        }
        if (currentValue != normalizedValue) { assign(normalizedValue); }
```

**机制：** 比较用的是 `currentValue`（磁盘上的原始值），而不是 `normalizedCurrent`。当磁盘值本身越界（`settings.json` 被手工编辑、旧版本写入过不同范围、或 `SettingsService` 的钳制被绕过）时，`normalize(currentValue)` 会落到边界值，而用户触发的 `normalizedValue` 恰好也是同一边界值 → `currentValue != normalizedValue` 判定为"未变化" → **不写回**。控件显示已被钳制的边界值，磁盘仍是越界值，两者永久不一致；此后每次 `RefreshFromSettings` 都重复同一段"显示钳制值、不修存储"的过程。

**触发条件：** 存储中 `RoundCount`/`FocusMinutes`/`ShortBreakMinutes`/`LongBreakMinutes`/`LongBreakInterval`/`DailyGoal` 任一越界（含 0、负数、超大值）。

**影响：** 番茄钟组件按越界值运行（若下游未再钳制则行为异常），设置页显示"正常值"，用户无法通过界面把状态纠正回来。属数据一致性缺陷。

**修法建议：** 改成 `if (normalizedCurrent != normalizedValue) { assign(normalizedValue); }`，让"磁盘值越界"这件事在第一次交互时被顺带修复；或在 `RefreshFromSettings` 末尾做一次"归一化后与原文不等则写回"的收敛。

---

### R18-S6-07 · P3 · 置信度 高 · Glance 设置的三个防抖定时器在分区卸载后继续运行

**位置：** `src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs:29-31`（构造）、`:48-50`（订阅）、`:95-99`（`OnUnloaded`）

**代码：**

```csharp
 29:     private readonly DispatcherTimer _scaleSaveTimer = new() { Interval = ... };
 30:     private readonly DispatcherTimer _imageTransparencySaveTimer = new() { Interval = ... };
 31:     private readonly DispatcherTimer _calendarTransparencySaveTimer = new() { Interval = ... };
...
 48:         _scaleSaveTimer.Tick += ScaleSaveTimer_Tick;
...
 95:     private void OnUnloaded(object sender, RoutedEventArgs e)
 96:     {
 97:         App.Current.SettingsService.SettingsChanged -= OnAppSettingsChanged;
 98:         // 没有 Stop()，也没有清 _ownerWindow
 99:     }
```

**机制：** `DispatcherTimer.Tick` 持有强引用到分区实例；`OnUnloaded` 只解绑 `SettingsChanged`，三个定时器仍在排队并可能在分区已不可见时触发 `SaveAsync`。`_ownerWindow` 也不清空。

**触发条件：** 拖动 Glance 缩放滑杆后 200ms 内切换分区（`Unloaded` 先于 `Tick`）。

**影响：** 卸载后仍写一次 store（幂等，无数据破坏）；长期反复切换会累积少量无意义写盘与日志。当前分区实例随窗口长期存活，故不构成真正的泄漏，定 P3。

**修法建议：** `OnUnloaded` 里对三个定时器 `Stop()`，并把 `_ownerWindow` 置 0；`OnLoaded` 时再恢复（当前 `OnLoaded` 未重新订阅 `SettingsChanged`，说明该分区本就假设"加载一次"，需一并确认）。

---

### R18-S6-08 · P3 · 置信度 高 · `RefreshGlobalHotkeyControls` 的判空只覆盖了一个控件，却解引用两个

**位置：** `src/DeskBox/Views/SettingsWindow.HotkeyAndAppearance.cs:380-398`

**代码：**

```csharp
380:     private void RefreshGlobalHotkeyControls()
381:     {
382:         if (GlobalHotkeyCaptureButton is null) { return; }
...
391:             DesktopDoubleClickToggle.IsOn =
392:                 _settingsService.Settings.DesktopDoubleClickEnabled;
```

**机制：** `GlobalHotkeyCaptureButton` 与 `DesktopDoubleClickToggle` 都通过 `FindCreatedSectionElement<T>(...)!` 取（`SettingsWindow.SectionElements.cs:101-108`，tag 均为 `InteractionWindowSettings`），实际返回类型是 `T?`——未创建时返回 null。判空只覆盖前者，后者被直接解引用。二者同属一个 DataTemplate 的 namescope，正常情况下同时存在或同时为 null，因此当前不可达；但这是"隐式契约只做了一半"的典型，任何让二者生命周期分离的重构（拆分模板、延迟实例化部分控件）都会立刻变成 NRE。

**触发条件：** 目前不可达；需 `GlobalHotkeyCaptureButton` 存在而 `DesktopDoubleClickToggle` 缺失。

**影响：** 潜在 NRE，落在设置窗口的事件路径上（`OnGlobalHotkeyRegistrationChanged`，`SettingsWindow.xaml.cs:540`）。定 P3。

**修法建议：** 改为模式匹配并同时判空：`if (GlobalHotkeyCaptureButton is not { } capture || DesktopDoubleClickToggle is not { } toggle) return;`，让契约在代码里显式成立。

---

### R18-S6-09 · P3 · 置信度 中 · `_pinnedNoticeInfoBars` 永不清理，主题回调无解绑，且每次主题切换新建未释放的 WinRT 无障碍对象

**位置：** `src/DeskBox/Views/SettingsWindow.Navigation.cs:39`、`:1387-1401`、`:1413-1428`

**代码：**

```csharp
1387:     private void PinInformationalSeverityBrushes(InfoBar? infoBar)
1388:     {
1389:         if (infoBar is null) return;
1394:         ApplyInformationalSeverityBrushes(infoBar);
1395:         if (_pinnedNoticeInfoBars.Add(infoBar))
1396:         {
1399:             infoBar.ActualThemeChanged += (_, _) => ApplyInformationalSeverityBrushes(infoBar);
1400:         }
1401:     }
1421:         Windows.UI.Color background = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast
1422:             ? new Windows.UI.ViewManagement.UISettings().GetColorValue(...)
```

**机制：** 三件事叠在一起：(a) `_pinnedNoticeInfoBars` 是强引用 `HashSet<InfoBar>`，`SettingsWindow_Closed`（`SettingsWindow.xaml.cs:453-527`）清理了 `_settingsSectionElements`/`_settingRows`/`_metricRows`/`_pressedAppearanceSliders`，**唯独没有清它**，也没有对应的"解除主题回调"方法（对比 `ClearFeatureSettingsExpanderCallbacks` 存在）；(b) 1399 行是匿名 lambda，没有解绑路径，`InfoBar` 通过它反向持有闭包；(c) `ApplyInformationalSeverityBrushes` 每次调用都 `new AccessibilitySettings()` 与 `new UISettings()`，两者都是 `IDisposable` 的 WinRT 运行时类，代码未 `using`/`Dispose`，靠终结器回收。

**触发条件：** 反复切换系统浅色/深色主题（每次对最多 4 个 InfoBar 各触发一次）；或分区被销毁重建（当前架构下分区不重建，故集合不会无限增长）。

**影响：** 每次主题切换产生 4–8 个待终结的 WinRT 对象与 COM 包装，属有限且可回收的抖动；集合不清空在"窗口隐藏-显示"模型下无实际泄漏（窗口本身常驻）。综合定 P3。

**修法建议：** `ApplyInformationalSeverityBrushes` 内用 `using var accessibility = new AccessibilitySettings();`（`UISettings` 同理），并把 `AccessibilitySettings.HighContrast` 的读取改为缓存或走已有的 `WindowsCompatibilityService.IsHighContrast`（`Services/WindowsCompatibilityService.cs:257`，那里已经封装了同一读取）；`SettingsWindow_Closed` 补 `_pinnedNoticeInfoBars.Clear();`。

---

### R18-S6-10 · P3 · 置信度 中 · Glance"添加/复制实例"按钮无重入保护，双击可创建两个实例

**位置：** `src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs:611-624`、`:638-652`

**代码：**

```csharp
611:     private async void AddInstanceButton_Click(object sender, RoutedEventArgs e) =>
612:         await RunGuardedAsync("add-instance", async () =>
613:         {
614:             var manager = ...;
616:             await manager.CreateGlanceWidgetAsync();
...
624:         });
```

**机制：** 处理器既不禁用按钮，也没有 `_isCreating` 门；`CreateGlanceWidgetAsync()` 的 await 期间按钮保持可点。第二次点击会再创建一个 Glance 实例（`DuplicateInstanceMenuItem_Click` 同理，会生成两个同名副本）。

**触发条件：** 用户在创建耗时超过一次点击间隔（磁盘慢、首次创建需初始化目录）时连点两下。

**影响：** 多出用户不想要的组件窗口，需手工删除；不损坏数据。定 P3。

**修法建议：** 进入时 `AddInstanceButton.IsEnabled = false;` 并在 `finally` 恢复（与 `ManagedStorageDesktopShortcutToggle_Toggled` 240/271 的既有写法一致）。

---

### R18-S6-11 · P3 · 置信度 高 · 60 余个设置分区访问器用 `null!` 返回"可能不存在"的元素，"调用方必须判空"的契约只有一个成员成文

**位置：** `src/DeskBox/Views/SettingsWindow.SectionElements.cs:11-41`（机制）、`:222-225`（唯一的成文契约）

**代码：**

```csharp
 11:     private FrameworkElement? FindCreatedSectionElement(string tag, string name)
 12:     {
 13:         if (!_settingsSectionElements.TryGetValue(tag, out FrameworkElement? root)) return null;
 17:         return root.Name == name ? root : root.FindName(name) as FrameworkElement;
 18:     }
...
222:     // Nullable by contract: the section is created on demand (DeferredSections),
 223:     // so a consumer can run before creation or against a torn-down window.
 224:     // Callers must null-guard; a visible section's lookup is typed-correct.
 225:     private ... PasswordBox? CloudBackupPasswordBox => FindCloudBackupPasswordBox();
...
 63:     private ... DisplaySettingsSection DisplaysSection =>
 64:         FindCreatedSectionElement<...DisplaySettingsSection>("Displays", "DisplaysSection")!;
```

**机制：** 分区是按需 `DataTemplate.LoadContent()` 创建的（`DeferredSections.cs:57-71`），因此上述访问器在分区未创建时返回 null。除 `CloudBackupPasswordBox`（225 行）声明为可空并写了契约注释外，其余全部写成 `T` + `!`，把"可能为 null"这件事从类型系统里抹掉。调用点绝大多数确实手工判了空（`StorageAndUpdates.cs:155`、`:219`、`HotkeyAndAppearance.cs:382`、`Navigation.cs:1389`），说明作者知道；但编译器不再提供任何保护，R18-S6-08 就是漏判的直接后果。

**触发条件：** 任何新增调用点在分区创建前执行。

**影响：** 维护性风险 + 已实现的一处不完整判空；当前其余路径不可达。定 P3。

**修法建议：** 把访问器统一改为 `T?`（与 `CloudBackupPasswordBox` 一致），把 `!` 收敛到确实"刚 Ensure 过"的少数调用点，让编译器替人守契约。

---

### R18-S6-12 · P3 · 置信度 中 · 文件组件逐组件管理下拉框在每次设置变更时清空重建，会强制关闭用户正在展开的下拉

**位置：** `src/DeskBox/Views/SettingsSections/FileWidgetSettingsSection.xaml.cs:160-201`（重建）、`:123-129`（订阅）

**代码：**

```csharp
123:     private void OnSectionLoaded(object sender, RoutedEventArgs e)
124:     {
126:         app.SettingsService.SettingsChanged += OnSettingsChangedForPerWidget;
...
172:             PerWidgetPicker.Items.Clear();
173:             foreach (WidgetConfig widget in fileWidgets)
175:                 PerWidgetPicker.Items.Add(new ComboBoxItem { ... });
190:             PerWidgetPicker.SelectedIndex = selectedIndex;
```

**机制：** `SettingsChanged` 在应用任何一次 `SaveDebounced()` 落盘后触发（包括用户在其他分区拖动滑杆、切换开关）。该分区作为 `AppearanceDetail` 的固定成员常驻可视树，因此**全应用范围的每次设置写入都会执行一次"清空 + 重建 ComboBox.Items"**。`Items.Clear()` 会让已展开的下拉立即收起。选中项靠 `_selectedPerWidgetId` 按 Id 找回，所以不会选错组件，但交互被打断。

**触发条件：** 用户展开"逐组件图标标签"下拉的同时，任何设置保存落盘（例如另一只手刚拖完某个滑杆，防抖 300ms 后写入）。

**影响：** 下拉被强制关闭，需重新展开；无数据错误。定 P3。

**修法建议：** 比较"组件 Id 序列"是否变化，未变化时只更新 `IsEnabled` 与 `SelectedIndex`，不重建 `Items`；或把重建降到 `Widgets` 集合真正增删时。

---

## 3. 观察项

| 编号 | 位置 | 现象 | 为什么暂不立案 |
|---|---|---|---|
| O-S6-01 | `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:1745-1786`、`:1816-1820` | `_overlayDragCuePollTimer.Tick += (_, _) => OverlayDragCuePollTimer_Tick();` 用捕获 `this` 的 lambda 订阅，`StopOverlayDragCuePoll` 只 `Stop()`，不解绑、不置 null、不 Dispose；`CleanupWidgetCollapse`（981）也只调 Stop | 与本文件 `OwnedOneShotDispatcherTimer`（5348–5401）自述的规则（"停止 WinRT 定时器不足以释放托管事件源，必须解绑 Tick"）相冲突，但该 timer 是 per-window 实例，不成静态根，窗口回收时一并释放，无实际泄漏；且 `Stop()` 后不再排队 |
| O-S6-02 | `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:954-1003` | `CleanupWidgetCollapse` 未清空 `_compactExpansionReadyCallbacks`，闭包残留至窗口回收；只有 `NotifyCompactHostVisibilityChanged(false)`（1652–1662）会清 | 回调集合只被窗口自身引用，窗口销毁即释放；未观察到功能影响 |
| O-S6-03 | `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:2199-2210` | `CollapseSettingsChanged` 在非 UI 线程先读 `SettingsService.LastNotifiedChangeKind`（全局可变状态）再 `TryEnqueue`，读取与执行之间存在窗口期 | 需要两次设置变更在同一窗口期内竞争；后果是"用旧 kind 决定是否重建紧凑态"，最坏多刷新一次 |
| O-S6-04 | `src/DeskBox/Views/WidgetWindowBase.Bounds.cs:688-722` | `CapturePositionAnchor` 第 709 行 `DisplayArea.GetFromPoint(center, DisplayAreaFallback.Nearest).WorkArea` 无判空，而同文件 `ConfigureWindowCore`（86–94）对同类调用做了 `?.WorkArea` + 回落并注释"拓扑抖动时查空" | 需要"捕获锚点瞬间拓扑刚好抖动"，窗口期极窄；但同文件两处防御不一致，值得主流程确认 `WidgetPositioningService.CaptureAnchor` 是否容忍 null |
| O-S6-05 | `src/DeskBox/Views/SettingsWindow.xaml.cs:385-393`、`:299-300` | `SettingsRoot.Loaded` 事件处理器 `SettingsRoot_Loaded`（262 行 `+=`）在构造期订阅、`Closed` 时解绑；`FileNameLayoutPanel_Loaded` 每次加载都把 `panel.DataContext` 重设为外观编辑器 | 当前窗口只隐藏不关闭，`Loaded` 只触发一次；若将来改为真实关闭-重建，需确认订阅不成倍增长 |
| O-S6-06 | `src/DeskBox/Views/SettingsWindow.Navigation.cs:271-330`（`FindSettingsSearchTarget`） | 递归里对 `Panel` 先遍历 `Children` 再遍历 `VisualTreeHelper` 子节点，同一批子元素被访问两次（`visited` 只防环不防重复）；且在搜索过程中会 `expander.IsExpanded = true` 永久改变折叠状态 | 仅搜索时的一次性开销与状态改变，功能符合注释意图 |
| O-S6-07 | `src/DeskBox/Views/SettingsWindow.Navigation.cs:1441-1504` | `SetNoticeMessageTypography` 的 `LayoutUpdated` 重试闭包在元素始终不再布局时不会被移除（有 `retryLimit = 3` 上限，但不是按时间/卸载解除） | 上限 3 次后自行解绑，且 InfoBar 与窗口同生命周期 |
| O-S6-08 | `src/DeskBox/Views/SettingsSections/SearchSettingsSection.xaml.cs:386-406` | `RefreshSearchHotkeyControls` 在热键不可用时把 `SearchHotkeyToggle.IsOn` 强制置 false，而持久化的 `hotkey.Enabled` 仍为 true | 属有意的可用性门控（不可用的热键不应显示为开启），重新可用后由同一方法按持久值恢复，非状态丢失 |

---

## 4. 契约与架构隐患

1. **"分区按需创建"与"访问器非空"的隐式契约**（`SettingsWindow.DeferredSections.cs:57` 对 `SettingsWindow.SectionElements.cs:43-204`）。架构上分区由 `DataTemplate.LoadContent()` 延迟实例化、`_settingsSectionElements` 是唯一真相源，但 60 余个访问器把它包装成非空属性。契约只对 `CloudBackupPasswordBox`（`SectionElements.cs:222-225`）成文。建议把该注释提升为文件级/类型级契约，并用可空返回类型强制它（对应 R18-S6-11）。

2. **"停止定时器"不等于"解除事件源"这条规则没有形成机制**。`WidgetWindowBase.Collapse.cs:5348-5401` 的 `OwnedOneShotDispatcherTimer` 把规则写进了注释并正确实现，但同文件的 `_overlayDragCuePollTimer`（1745/1816）与 `GlanceWidgetSettingsSection` 的三个 `DispatcherTimer`（29–31/95–99）都没遵守。建议把 `OwnedOneShotDispatcherTimer` 提升为共享工具类型（放到 `Controls/` 或 `Helpers/`），让"订阅-解绑"成为类型行为而不是每处自觉。

3. **失败反馈没有统一出口**。仓库内并存四种语义：`RunGuardedAsync`（只记日志）、`App.Log` + 弹窗（`ManagedStorageDesktopShortcutToggle_Toggled`）、返回值回传（`ApplyHotkeyFromRecorderAsync`）、完全无保护（R18-S6-01 的 5 处）。`SettingsWindow.DataTools.cs:24-25` 的注释声称这是"crash guard"，实际只解决"不崩溃"，没解决"用户知情"。建议定义单一 `ISettingsFeedback`（InfoBar 承载）并在所有写路径复用（对应 R18-S6-04）。

4. **主题资源的"延迟创建失效"是已知坑但靠手工 pin 兜**。`SettingsWindow.Navigation.cs:1368-1374` 注释说明 `DataTemplate.LoadContent` 出来的 `InfoBar` 的 `ThemeResource` severity brush 解析失败，因此在每次导航时手工 `PinInformationalSeverityBrushes`。这是对同一根因（延迟创建 + ThemeResource）的第二次打补丁（注释自称"the same delayed-creation pitfall as the card brushes"）。若还有第三类控件出现同样症状，应考虑在 `EnsureSettingsSectionCreated` 里做统一的"创建后重新解析主题资源"步骤，而不是逐控件 pin。

5. **窗口生命周期被"隐藏而非关闭"改写后，清理路径出现两条**。`SettingsWindow_AppWindowClosing`（`SettingsWindow.xaml.cs:427-448`）取消关闭并 `Hide()`；真正的清理只在 `CloseForShutdown` 走 `SettingsWindow_Closed`（453–527）。隐藏路径只做了 `ReleaseRaisedBandGuest` + `ScheduleBackgroundMemoryCleanup`，没有停 `_resizeSettleTimer`/`_sectionLayoutSettleTimer`、没有 `UpdateSearchSettingsActivity` 之外的分区停用（实际上做了）、也没有清理 `_pinnedNoticeInfoBars`。这与 `docs/architecture/current_architecture.md` 描述的窗口生命周期模型是否一致，建议由主流程核对；本轮未读该文档，仅指出代码内两条路径的清理项不对齐。

6. **`WidgetWindowBase` 分部类的字段所有权分散在 20 余个分部文件中**，`CleanupBase()`（`WidgetWindowBase.cs:354-386`）集中解绑，但各分部自己持有的 timer/集合（`_overlayDragCuePollTimer`、`_compactExpansionReadyCallbacks`）不在其中。建议给每个分部一个 `Cleanup<Feature>()` 并在 `CleanupBase` 里逐一调用，形成"分部负责自己的清理"的对称结构——当前 `CleanupWidgetCollapse`/`CleanupWidgetGrouping` 已是这个形状，只需补齐遗漏项。

---

## 5. 统计

**严重度分布：**

| 严重度 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 1 | R18-S6-01 |
| P2 | 5 | R18-S6-02、03、04、05、06 |
| P3 | 6 | R18-S6-07、08、09、10、11、12 |
| 合计 | 12 | |

**置信度分布：** 确定 1（R18-S6-02）／高 5（R18-S6-01 之外为 03、04、07、08、11）／中 6（R18-S6-01、05、06、09、10、12）。

> 注：R18-S6-01 记为"中"，机制（`async void` 逃逸必崩）是确定的，不确定性在于"同一 XamlRoot 已有对话框"这一并发前提的现实频率。

**深读行数：** 约 10,700 行（明细见 §1.2），覆盖 scope 51 个文件中的 16 个。

**扫描命中数：**

| 模式 | 命中 | 立案/观察 |
|---|---|---|
| `async void`（scope 内） | 62 | R18-S6-01、04、10 |
| `ContentDialog`/`ShowAsync`（scope 内） | 9 处构造 / 5 处无保护 await | R18-S6-01 |
| `DisplayArea.GetFromPoint`/`GetFromWindowId`（scope 内） | 11 | O-S6-04 |
| `ClientToScreen` vs `GetWindowRect` 原点混用 | 2（同一文件） | R18-S6-05 |
| `DispatcherTimer` 字段（scope 内） | 5 | R18-S6-07 |
| "只记日志不反馈" 的 catch | 34 | R18-S6-04 |
| `FindCreatedSectionElement(...)!` 访问器 | 60+ | R18-S6-08、11 |
| 丢弃 `Task`（`_ = XxxAsync()`） | 6（`Navigation.cs:601-658`） | R18-S6-04 |

---

## 6. 复核命令（只读）

```bash
# R18-S6-01：5 处无保护的 ContentDialog await
rg -n "await dialog\.ShowAsync\(\)" src/DeskBox/Views/SettingsSections src/DeskBox/Views/SettingsWindow.Navigation.cs
rg -n -B2 -A2 "await dialog\.ShowAsync\(\)" src/DeskBox/Views/SettingsSections/DisplaySettingsSection.xaml.cs

# R18-S6-02：撤销按钮挂上即被清空
rg -n "ActionButton" src/DeskBox/Views/SettingsSections/DisplaySettingsSection.xaml.cs

# R18-S6-03：收纳分区的顺序耦合
rg -n "AttachManagedStorageSection|ContentHost.Children.Add" src/DeskBox/Views/SettingsWindow.DeferredSections.cs src/DeskBox/Views/SettingsSections/FileWidgetSettingsSection.xaml.cs
rg -n "ShowSettings\(\"FileStorageSettings\"\)" src/DeskBox

# R18-S6-04：静默失败
rg -n -A6 "private static async Task RunGuardedAsync" src/DeskBox/Views
rg -n "apply\(groupId" src/DeskBox/Views/SettingsWindow.Navigation.cs

# R18-S6-05：两套屏幕原点
rg -n -A6 "private bool IsScreenPointInsideElement" src/DeskBox/Views/WidgetWindowBase.Collapse.cs
rg -n -A6 "ClientToScreen" src/DeskBox/Views/WidgetWindowBase.Collapse.cs

# R18-S6-06：未归一化比较
rg -n -A16 "private void CommitValue" src/DeskBox/Views/SettingsSections/PomodoroSettingsSection.xaml.cs

# R18-S6-07 / 10：Glance 定时器与重入
rg -n "_scaleSaveTimer|_imageTransparencySaveTimer|_calendarTransparencySaveTimer" src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs
rg -n -A8 "AddInstanceButton_Click" src/DeskBox/Views/SettingsSections/GlanceWidgetSettingsSection.xaml.cs

# R18-S6-08 / 11：访问器契约
rg -n "DesktopDoubleClickToggle" src/DeskBox/Views/SettingsWindow.HotkeyAndAppearance.cs src/DeskBox/Views/SettingsWindow.SectionElements.cs
rg -n "FindCreatedSectionElement<" src/DeskBox/Views/SettingsWindow.SectionElements.cs | wc -l

# R18-S6-09：InfoBar pin 与 WinRT 对象
rg -n "_pinnedNoticeInfoBars|AccessibilitySettings|UISettings" src/DeskBox/Views/SettingsWindow.Navigation.cs

# R18-S6-12：下拉重建
rg -n -A6 "PerWidgetPicker.Items.Clear" src/DeskBox/Views/SettingsSections/FileWidgetSettingsSection.xaml.cs
```

---

## 7. 自评

### 7.1 最值得主流程复核的 3 条

1. **R18-S6-03（收纳分区顺序耦合）** —— 这是本轮唯一"用三条独立入口就能复现"的体验缺陷，且一旦发生就在窗口生命周期内不可恢复。复核方式：确认 `ShowSettings("FileStorageSettings")` 在 `AppearanceDetail` 之前执行时，`FileWidgetSettingsSection.SectionCardsPanel` 里确实没有该分区；再看是否需要"父分区未创建时延迟挂载"。若主流程认为 `SettingsSearchCatalog` 的 7 条 `"FileStorageSettings"` 条目本就应当先创建父分区，那修法就落在 `EnsureSettingsSectionCreated` 的父链补齐上，属架构决定，不宜由审查员单方定。

2. **R18-S6-01（ContentDialog + async void）** —— 唯一一条 P1。需要主流程判断"同一 XamlRoot 上并发两个 ContentDialog"的现实频率：若 `_ = ShowInfoDialogAsync(...)` 这类 fire-and-forget 弹窗在设置页里已经出现过（`StorageAndUpdates.cs:299`、`Maintenance.cs` 多处），则可达性成立，应提级处理并统一收敛到一个 `TryShowDialogAsync`。

3. **R18-S6-02（撤销按钮被清空）** —— 置信度"确定"，代价最低（一行顺序调整）而收益明确（找回一个已写好、已本地化十三种语言、却被一行赋值抹掉的功能）。建议连同 `_lastMoveAllToken` 死字段一起处理。

### 7.2 可能误报 / 需主流程裁定的条目

- **R18-S6-05（屏幕原点）**：我据 `GetActualWindowBounds()` 的实现（`Win32Helper.GetWindowRect`）推断 `IsScreenPointInsideElement` 的原点含不可见边框。若该控件实际铺满窗口客户区且 XAML 布局本身已吃掉边框差（例如 `element` 的 `topLeft` 是相对客户区的，而窗口矩形与客户区矩形在本应用的无边框窗口上恰好重合），则偏移为零、本条不成立。需核对本应用的 `ExtendsContentIntoTitleBar` / 自定义边框设置下 `GetWindowRect` 与客户区是否重合。
- **R18-S6-01 的 P1 定级**：若主流程认为"同一 XamlRoot 并发对话框"在当前代码里已被 `ShowInfoDialogAsync` 的调用纪律排除，则可降为 P2（仍然是 `async void` 逃逸崩溃面）。
- **§1.1 中 47 个 `SettingsWindow.*` 的 `async void`**：我只逐条核对了 `Navigation.cs` 的 4 个与 `DataTools.cs` 的范式，`Maintenance.cs`（14 个）、`CloudBackup.cs`（6 个）、`Feedback.cs`（2 个）等**未逐条确认是否已有 try/catch**。若其中也有裸 `await dialog.ShowAsync()`，R18-S6-01 的位点数会大于 5，请以复核命令的结果为准。
- **R18-S6-06（番茄钟）**：需要存储侧确实存在越界值的产生路径（旧版本范围不同、手工编辑、或 `SettingsService` 的钳制只在下游）。若 `PomodoroSettingsStore.Load()` 内部已做归一化，则本条退化为观察项。
- **未深读区域**：`WidgetWindowBase.Collapse.cs:3650-4820` 是本轮唯一跳过的密集区（约 1,170 行，含紧凑态几何与拖拽条判定）。R18-S6-05 的结论不受影响（两处代码均在已读区间），但该区间可能存在本轮未覆盖的缺陷，建议下一轮或由主流程补读。
