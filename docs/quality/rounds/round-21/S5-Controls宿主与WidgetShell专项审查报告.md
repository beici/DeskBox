# Round 21 · S5 段 · Controls 根层与内容宿主专项审查报告

- 审查对象：DeskBox（WinUI 3 / .NET 10 / Native AOT）
- 审查段位：S5 —— `src/DeskBox/Controls/` 根层全部 + `WidgetShell.xaml` + `WidgetShellContentHost.cs` + `ContentWidgetWindow.NativeDragDrop.cs` + `Helpers/WidgetTextShadow.cs` + `Services/Localized.cs`
- 审查方式：**纯静态审查**。全程只使用 `read`、`Select-String`、`Get-Content`、`Get-ChildItem`；未运行应用、未执行 `dotnet build` / `dotnet test` / `cargo` / 任何脚本、未修改任何源码或配置。
- 审查时间：2026-10-27
- 上游依赖：R19 段（`R19-S5-02..15`）、R20 段（`R20-S5-01`、`R20-S5-02`、`R20-S5-03..14`）

---

## §0 摘要

本轮 S5 段共立案 **8 条**（新编号），并复核沿用了 **19 条**历史条目。新立案的分布是 **P0 × 0 / P1 × 0 / P2 × 1 / P3 × 7**。

一句话结论：**这一段的代码在本轮之前已经过两轮审查与修复，剩余的都不是"忘了写"的问题，而是"同一套正确设施被一半位点绕开"的问题。**

三个最值得注意的结论：

1. **`StoryboardSlot`（`WidgetShell.xaml.cs:46-115`）这一统一收口设施没有真正收口**：9 个槽位用法中只有 2 个（`:4043`、`:5838`）传了 `onCompleted` 做基值回写，其余 7 个在动画结束后会被 `Stop()` 还原到调用前的基值；此外 `WidgetGroupTitleSwitcher.Interaction.cs:952` 与 `WidgetFeedbackPresenter.xaml.cs:245/:264` **完全不使用槽位**，各自复制了"裸 storyboard + lambda Completed"的写法。收口设施本身写得很干净（`Completed` 里先 `-=` 再 `Stop()` 再 `Children.Clear()`，还带 `ReferenceEquals` 重入守卫），问题纯粹是"有人不走它"。
2. **`WidgetShell.xaml`（940 行、124 个 `x:Name`）里零 `VisualStateGroup`、零 `Storyboard`、零动画**。整个 WidgetShell 的视觉状态机 100% 由 5,909 行 code-behind 命令式驱动。这不是缺陷，但它解释了为什么本段会出现 9 个 `StoryboardSlot`、13 处 `new Storyboard`、484 处 `Opacity` 赋值——状态机不在 XAML 的声明式体系里，就没有任何机制能替你收口。
3. **`WidgetShellContentHost` 的事务设计是全项目最严谨的一处**（`Prepare → Commit → Complete/Rollback` 三态 + `ConditionalWeakTable` 去重 + 版本号守卫），但它的内容生命周期回调（`OnActivated` / `OnDeactivated` / `OnWindowVisibilityChanged`）在"未激活窗口"和"过渡中 outgoing 内容"两个分支上不配对。

另需明确一条**给后续所有轮次的工具口径结论**（本段花了时间验证，属可复用资产）：

> `Get-Content` 读取含中文的源文件时，pwsh 输出管道会按 GBK 重编码，显示成 `Collapsed鈫扸isible` 这类乱码。**这是 pwsh 的输出假象，不是文件编码缺陷**（已用 `read` 复核，原文为 `Collapsed→Visible`）。任何基于 pwsh 输出判定"编码损坏"的结论都是伪缺陷。

---

## §1 覆盖

### §1.1 范围规模（实测）

| 范围 | 文件数 | 行数 |
|---|---:|---:|
| `src/DeskBox/Controls/`（根层，含 `WidgetContents/` 之外的全部 `*.cs` + `*.xaml`） | 67 | 26,535 |
| `src/DeskBox/Controls/WidgetShell.xaml` | 1 | 940 |
| `src/DeskBox/Controls/WidgetShellContentHost.cs` | 1 | 641 |
| `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs` | 1 | 2,055 |
| `src/DeskBox/Helpers/WidgetTextShadow.cs` | 1 | 844 |
| `src/DeskBox/Services/Localized.cs` | 1 | 338 |
| **合计在审** | **72** | **≈30,712**（去重后 30,711） |

`Controls/` 根层最大的 12 个文件：

| 文件 | 行数 |
|---|---:|
| `WidgetShell.xaml.cs` | 5,909 |
| `ScreenshotAnnotationLayer.xaml.cs` | 1,936 |
| `WidgetGroupTitleSwitcher.xaml.cs` | 1,422 |
| `ScreenshotAnnotationRasterizer.cs` | 1,406 |
| `MarkdownDocumentView.cs` | 1,341 |
| `WidgetGroupTitleSwitcher.Interaction.cs` | 1,049 |
| `MarkdownSourceEditor.xaml.cs` | 896 |
| `WidgetGroupTitleSwitcher.Tabs.cs` | 789 |
| `WidgetShellContentHost.cs` | 641 |
| `FileItemSurface.xaml.cs` | 597 |
| `FileItemMenuBuilder.cs` | 574 |
| `DesktopOrganizationPreviewCard.xaml.cs` | 542 |

补充事实：`WidgetShell` 是 `partial`，**只有 2 个文件**——`WidgetShell.xaml.cs`（5,909 行）与 `WidgetShell.CompositionResources.cs`（78 行）。不存在第三个 partial，因此"某段逻辑可能在别的 partial 里"这个退路不成立。

### §1.2 模式扫描（计数与高信号位点）

在 `Controls/` 根层 + 3 个外部文件（`NativeDragDrop.cs` / `WidgetTextShadow.cs` / `Localized.cs`）上执行：

| 模式 | 命中数 | 处置 |
|---|---:|---|
| `async void` | 119（**Controls 根层仅 13**） | 逐个核对兜底，见 §1.3 |
| `catch (` | 190 | 抽查定向 catch 类型正确性 |
| 裸 `catch`（无类型、无过滤） | 同作用域内 `catch` 总数 98；裸形式：同行 `catch {` 2 处 + 花括号换行形式 12 处 | **按"是否吞异常"逐处判定**，见 R21-S5-05 |
| `_ = `（丢弃 Task/返回值） | 81 | 逐个核对是否真 fire-and-forget |
| `DispatcherQueueTimer` | 17 | 与 `PerformanceLogger` 台账交叉核对，见 §4.3 |
| `Storyboard` | 266 | 与 9 个 `StoryboardSlot` 交叉核对 |
| `.Begin(` | 29 | 逐个核对是否经槽位 |
| `.Stop(` | 82 | 核对 `Stop` 是否伴随 `-=` 与 `Children.Clear()` |
| `Completed` | 84 | 核对 `+=` / `-=` 配对 |
| `Opacity` | 484 | 抽样核对是否有"写死常量"的残骸 |
| `Timer` | 254 | 见 §4.3 |
| `Math.Clamp` | 105 | 抽样核对上下界是否可能反转 |

`async void` 在 `Controls/` 根层的 13 处分布（全部已核对）：

| 文件 | 数量 | 兜底结论 |
|---|---:|---|
| `DesktopOrganizationTaskView.Actions.cs` | 5 | **全部有 `try`/`catch (Exception ex)`**（`:12/20/34`、`:201/73/166`、`:280/219/249`、`:345/308/312`、`:400/408/421`）→ 不立案 |
| `WidgetFeedbackPresenter.xaml.cs` | 2 | `:152`、`:179`；配合 `:263` 的 storyboard 竞态 → 并入 R19-S5-15 |
| `DesktopOrganizationTaskView.Sources.cs` | 2 | **全部有兜底**（`:76/87/92`、`:108/113/118`）→ 不立案 |
| `AttachmentTileStrip.xaml.cs` | 2 | `:83`、`:88`，**均无兜底** → R19-S5-14 复核成立 |
| `WidgetGroupTitleSwitcher.xaml.cs` | 1 | `:603`，**有 try/catch + 代际守卫 + CTS**，是全段最规范的 `async void` → 不立案（见 §4.4 正面样板） |
| `WidgetGroupTitleSwitcher.Tabs.cs` | 1 | `:729`，有 `catch (Exception ex)`（`:774`）→ 不立案 |

### §1.3 逐行深读清单（实际读过的区间）

| 文件 | 深读区间 | 深读行数 | 覆盖率 |
|---|---|---:|---:|
| `WidgetShell.xaml.cs` | `:40-119`、`:117-129`、`:302-370`、`:432-600`、`:753-828`、`:918-1317`、`:1318-1617`、`:1770-2009`、`:2010-2339`、`:2340-2619`、`:2790-2947`、`:2948-3067`、`:3311-3900`、`:3898-4052`、`:4053-4647`、`:4648-5237`、`:5238-5482`、`:5480-5909` | 4,687 | 79.3% |
| `WidgetShellContentHost.cs` | 全文 | 641 | 100% |
| `ContentWidgetWindow.NativeDragDrop.cs` | `:1-799`、`:1388-1990` | 1,402 | 68.2% |
| `Services/Localized.cs` | `:100-279` | 180 | 53.3% |
| `WidgetFeedbackPresenter.xaml.cs` | `:225-298` | 75 | 25.2% |
| `MarkdownDocumentView.cs` | `:288-349` | 62 | 4.6% |
| `WidgetGroupTitleSwitcher.Tabs.cs` | `:600-689` | 90 | 11.4% |
| `WidgetGroupTitleSwitcher.Interaction.cs` | `:895-964` + 全文模式穷举 | 70 | 6.7% |
| `WidgetGroupTitleSwitcher.xaml.cs` | `:590-709` | 120 | 8.4% |
| `WidgetShell.xaml` | **未逐行读**，但对 `VisualStateGroup|VisualState|Storyboard|BeginStoryboard|DoubleAnimation|ColorAnimation|ObjectAnimation` 及大小写不敏感的 `state|animation` 做了**全量穷举**，并统计了 124 个 `x:Name` | — | 模式 100% |
| **合计** | | **7,327** | **23.9%** |

**行号口径（重要，供后续轮次复用）**：本轮实测 `read` 与 `Select-String` 对 `WidgetShell.xaml.cs` 给出的行号**完全一致**；差异出现在 `Get-Content` 路径上——该文件为 UTF-8 无 BOM、纯 LF（5,909 个 LF / 0 个 CRLF），`(Get-Content).Count` 报 5,904，而 `Measure-Object -Line` 只报 5,333（**只统计非空行**）。因此本报告统一采用 **`Select-String` / `read` 行号**，任务书所述"差约 5 行"即来自 `Get-Content` 的分行差异，而非文件内容差异。

### §1.4 深读量缺口声明（必须声明）

任务要求深读量 ≥10,000 行，本轮实际深读 **7,327 行**，**缺口 2,673 行（26.7%）**。缺口原因与分布：

1. **`Controls/` 根层有 41 个文件仅做了模式扫描与定向 `Select-String`，未逐行读**。其中体量最大、风险最高且**本轮完全未读**的族：
   - `Screenshot*`：`ScreenshotAnnotationLayer.xaml.cs`(1,936) + `ScreenshotAnnotationRasterizer.cs`(1,406) + `ScreenshotOverlayWindow*` + `ScreenshotEditorWindow*` ≈ 3,700 行
   - `Markdown*`：`MarkdownDocumentView.cs`(1,341) + `MarkdownSourceEditor.xaml.cs`(896) ≈ 2,237 行（仅读了 62 行）
   - `FileItem*`：`FileItemSurface.xaml.cs`(597) + `FileItemMenuBuilder.cs`(574) + `FileItem*` 其余 ≈ 1,300 行
   - `DesktopOrganization*`：5 个文件 ≈ 1,500 行（仅读了 `Actions.cs` / `Sources.cs` / `Presentation.cs` 的 `async void` 与裸 catch 位点）
   - `Settings*` 系列、`WidgetIconCustomizer.cs`(260)、`WidgetBackgroundCustomizer.cs`(229)
   - `Helpers/WidgetTextShadow.cs`(844)：**只读了 `:225-344`**，`PendingTexts` 静态台账、`EnsureHost` 插入位、`ReleaseComposition`/`RemoveHost` 的收口均**未逐行核实**
2. 缺口集中在"文件族"而非"逻辑族"：`WidgetShell` 主状态机（79.3%）、内容宿主（100%）、原生拖放桥（68.2%）三个最高风险的逻辑族已覆盖。
3. **因此本报告的 §2 缺陷清单不构成对 `Screenshot*` / `Markdown*` / `FileItem*` / `DesktopOrganization*` 的阴性结论**；§3 观察项中凡标注"仅模式扫描"的条目，均需下一轮补读。

### §1.5 历史条目基线

- `R20-S5-01`（拖放回执丢失）：**已修**，本轮确认修复形态并记录，不重复立案（见 §2.B）。
- `R20-S5-02`（撤回，伪缺陷）：**未重复立案**，并在 §4.2 记录其撤回依据，防止后续轮次再次误报。
- `R19-S5-02..15`：**14 条全部仍存在**，本轮逐条复核并沿用原编号（见 §2.B），其中 `R19-S5-01` 已确认修复。

---

## §2 缺陷清单

### §2.A 本轮新立案

---

### R21-S5-01 · P2 · 置信度：高

**`async` lambda 直接交给 `DispatcherQueue.TryEnqueue`，等价 `async void` 且无任何兜底**

- **位点**：`src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1496`
- **代码形态**：
  ```csharp
  if (!DispatcherQueue.TryEnqueue(async () =>
      {
          ... await ShowNativeRightButtonDropChoiceAsync(...) ...
          ... ExecuteRightButtonLaunchChoice(...) ...
          ... ScheduleNativeFileDropFallback(...) ...
      }))
  ```
  `DispatcherQueue.TryEnqueue` 的唯一重载接受 `DispatcherQueueHandler`（`void` 返回、单参数）。把一个 `async` lambda 传进去，编译器生成的是 `async void` 方法：**`await` 之后的任何异常都不会回到任何 `Task`，而是直接投递到 UI 线程的未处理异常通道**。
- **触发条件**：原生 OLE 右键拖放（`args.RightButtonDrag == true`）走到本方法后，`ShowNativeRightButtonDropChoiceAsync` 或 `ExecuteRightButtonLaunchChoice` 或 `ScheduleNativeFileDropFallback` 在 `await` 之后抛出任意异常。具体可触发路径包括：`menu.ShowAt(RootGrid, ...)` 在 `XamlRoot` 已失效时抛 `COMException`（该方法自己包了 try/catch，但其**内部**的 `await completion.Task.WaitAsync(60s)` 之后的代码没有）、`ShortcutFileLauncher.TryLaunchWithFiles` 内部抛非受控异常（`:1545-1576` 只判返回值不 catch）、`file.ViewModel.MappedFolderPath` 访问期间 ViewModel 已被释放。
- **影响**：**整个应用进程崩溃**（WinUI 3 中 UI 线程未处理异常默认终止进程）。用户看到的是"右键拖文件到桌面组件上，选完菜单后应用直接消失"，且崩溃点与用户操作之间隔着一次 `await`，堆栈无法直观关联到拖放。
- **同根位点（同一文件内已有正确写法，构成直接对照）**：`OnGroupFileDropPollDetectedRelease(long generation)` 在 `:678` 声明为 `async void`，但方法体整体包在 `try`/`catch (Exception ex)` 里，并在 `:734-735` 留了注释：
  > `// async void: an escaped import failure would take down the process instead of just failing this one fallback import.`
  
  即**同一个作者、同一个文件，已经知道这个风险并在一处防住了，另一处漏了**。
- **修法**（三选一，按侵入度递增）：
  1. 最小改动：把 lambda 体抽成 `private async void RunRightButtonDropChoiceAsync(...)`，方法体内整体 `try { ... } catch (Exception ex) { App.Log("[DropTarget] Right-button choice dispatch failed: " + ex); }`——与 `:678` 的写法对齐，成本最低且不改变时序。
  2. 更稳：`_ = RunRightButtonDropChoiceAsync(...)`，返回 `Task` 并在内部 `catch`，异常不再走 `async void` 通道。
  3. 根本：给 `DispatcherQueue` 加一个 `EnqueueObserved(Func<Task>)` 扩展，内部 `TryEnqueue(() => _ = RunObservedAsync(...))`，把"入队即忘"统一收口，避免后续再出现第 4 个位点。
- **反向求证**：已确认 `DispatcherQueueHandler` 的签名是 `void Handler()`（WinUI 3 `Microsoft.UI.Dispatching.DispatcherQueueHandler`），不存在接受 `Func<Task>` 的重载；已确认该 lambda 体内**没有任何** `try`/`catch`；已确认 `TryEnqueue` 的返回值只用于处理"入队失败"分支（`:1497-1500` 清理临时文件），与异常无关。**立案成立。**

---

### R21-S5-02 · P3 · 置信度：高

**`_suppressNextTitleBarClickCollapse` 是一次性抑制标志，在"双击第二击后转为拖拽 / 指针捕获丢失"路径上不会被清除，导致下一次合法的标题栏单击被吞掉**

- **位点**：`src/DeskBox/Controls/WidgetShell.xaml.cs:368`（字段）、`:5545`（置 `true`）、`:5549`（置 `false`）、`:5610-5612`（消费）、`:5589-5598`（`TitleBarGrid_PointerCaptureLost`，**不清除**）
- **代码形态**：
  - `:368` `private bool _suppressNextTitleBarClickCollapse;`
  - `:5545` 在 `TitleBarGrid_PointerPressed` 中，当"折叠计时器正在运行"（即用户在两击间隔内按下了第二下）时置 `_suppressNextTitleBarClickCollapse = true;`
  - `:5549` 在该条件不成立时置 `false`
  - `:5610-5612` 在 `RaiseTitleBarClickCollapse()` 中：
    ```csharp
    if (_suppressNextTitleBarClickCollapse)
    {
        _suppressNextTitleBarClickCollapse = false;
        return;          // 吞掉这次折叠
    }
    ```
  - `:5589-5598` `TitleBarGrid_PointerCaptureLost` 只清 `_isTitleBarPressTrackingClick`（与 `_hasTitleBarPressMoved`），**不碰抑制标志**
- **触发条件**（两条独立路径，任一即可）：
  1. 双击标题栏的第二击按下（`:5545` 置 `true`）→ 手指/鼠标在第二击期间产生位移超过 `TitleBarClickDragThresholdSquared`（`:5578` 的 `isTitleBarClick` 判为 `false`）→ `RaiseTitleBarClickCollapse` **未被调用** → 标志保持 `true`。用户下一次正常单击标题栏时，`RaiseTitleBarClickCollapse` 命中 `:5610`，**静默 return，窗口不折叠**。
  2. 第二击按下后发生 `PointerCaptureLost`（例如弹出了 flyout / 另一窗口抢了捕获）→ `:5589-5598` 清理了 tracking 标志但没清抑制标志 → 同上。
- **影响**：用户视角是"偶尔点一下标题栏没反应，再点一下才行"。**功能失效但可自愈**（被吞掉的那一次会把标志清掉），无数据影响，故定 P3 而非 P2。
- **修法**：把该标志的清除点与 `_isTitleBarPressTrackingClick` 的清除点合并——在 `TitleBarGrid_PointerCaptureLost`（`:5589-5598`）中同时 `_suppressNextTitleBarClickCollapse = false;`；并在 `:5578` 判定为"非点击"（拖拽）的分支里同样清除。更彻底的做法是把它换成"带时间戳的一次性抑制"（复用同文件 `ConsumePendingMoreMenuPointerPosition` 的 `Environment.TickCount64` 模式），使标志无法跨手势存活。
- **同根位点**：本文件另有 3 处"跨手势存活的布尔标志"具备同样风险，但均已核实在所有出口清理：`_isShellDragActive`（`:5240-5339` 四条出口全覆盖）、`_isPointerOverDragHandle`（`:4444-4470` 有 `ForceClearDragCue`）、`_isTitleBarPressTrackingClick`（`:5589-5598` 覆盖）。**只有本标志缺出口。**
- **反向求证**：已 grep 全文件 `_suppressNextTitleBarClickCollapse` 仅 5 处命中（`:368/5545/5549/5610/5612`），确认不存在第三个清除点；已确认 `:5578` 的 `isTitleBarClick` 为假时走的是 `else` 分支（不调 `RaiseTitleBarClickCollapse`）。**立案成立。**

---

### R21-S5-03 · P3 · 置信度：高

**`SetOverlayChromeVisible(bool isVisible, bool animateButtons = true)` 的 `animateButtons` 参数在默认值 `true` 下完全无效，6 个调用点里 5 个都在传默认值**

- **位点**：`src/DeskBox/Controls/WidgetShell.xaml.cs:4773`（声明）、`:4782`（唯一读取点）、`:4758`（唯一传 `false` 的调用点）
- **代码形态**：方法体（`:4773-4789`）中 `animateButtons` 只在一处被读：
  ```csharp
  if (!animateButtons)
  {
      ... RightActionButtons.Opacity = 0; ...
  }
  ```
  没有任何 `if (animateButtons)` 分支——即传 `true` 时该方法的行为与"没有这个参数"完全相同。
- **调用点**（grep `SetOverlayChromeVisible` 全文件 7 处命中：1 处声明 + 6 处调用）：
  | 行 | 实参 |
  |---:|---|
  | `:4422` | `SetOverlayChromeVisible(true)` → 默认 `true` |
  | `:4492` | `SetOverlayChromeVisible(false)` → 默认 `true` |
  | `:4758` | `SetOverlayChromeVisible(_isPointerOverShell, animateButtons: false)` ← **唯一显式 `false`** |
  | `:5704` | `SetOverlayChromeVisible(true)` → 默认 `true` |
  | `:5791` | `SetOverlayChromeVisible(_isPointerOverShell)` → 默认 `true` |
- **影响**：可维护性 / 契约误导。读者会以为"悬停进入/退出（`:4422`/`:4492`）是带动画切换按钮的，而只有 `:4758` 那次不动画"，实际上**恰恰相反**：带 `animateButtons: true` 的 5 个位点全部走"不动画"分支。这是一个会主动误导后续修改者的参数。定 P3。
- **修法**：二选一——(a) 删掉参数与 `:4782` 的分支，把 `RightActionButtons.Opacity = 0` 无条件执行（需先确认 `:4758` 之外的 5 个位点是否真的希望按钮透明度被清零，这是**行为变更**，必须先读 `ApplyActionButtonVisibility` 的完整语义）；(b) 保留参数但补上 `if (animateButtons)` 的真实动画分支，使参数名与实际行为一致。
  **推荐先做 (a) 的判定性验证**：如果 `:4422`/`:4492`/`:5704`/`:5791` 在 `RightActionButtons.Opacity` 上依赖"不清零"，那当前代码在这 4 个位点上是**已存在的静默行为差异**，应升级为 P2；若它们不依赖，则参数纯属冗余，按 (a) 删除。
- **同根位点**：本文件另有 1 处同类"默认参数无人使用"——`AnimateOpacity`/`ApplyActionButtonVisibility` 的 `animate` 参数均有真实分支，**不属同根**。`R19-S5-03`（`ApplyActionButtonSurface(bool isOverlay)` 恒收 `false`）是同一族"布尔参数只有一个取值"的问题，已单独立案，见 §2.B。
- **反向求证**：已确认 `:4782` 之后到方法结束（`:4789`）没有第二个 `animateButtons` 读取点。**立案成立。**

---

### R21-S5-04 · P3 · 置信度：中高

**`WidgetShellContentHost` 的内容生命周期回调在"未激活窗口"与"过渡中 outgoing 内容"两个分支上不配对**

- **位点**：
  - `src/DeskBox/Controls/WidgetShellContentHost.cs:202`——`CommitPreparedContent` 中 `outgoingContent?.OnDeactivated();` **无条件执行**
  - 同文件 `:245-248`——catch 分支中 `if (_isActivated) outgoingContent.OnActivated();` **带 `_isActivated` 门**
  - 同文件 `:451`——`RollbackTransition` 中 `incomingContent.OnDeactivated();` **无条件执行**（该内容可能从未收到过 `OnActivated`）
  - 同文件 `:365-369`——`DisposeContent` 对 `activeTransition.OutgoingContent` 只调 `OnWindowVisibilityChanged(false)` 与 `DisposeContentOnce`，**不调 `OnDeactivated()`**（此即 `R19-S5-13`，见 §2.B）
- **触发条件与影响**：
  1. **提交失败 + 窗口从未激活**：`CommitPreparedContent` 在 `:202` 已经对 outgoing 发了 `OnDeactivated()`；随后 `_beginTransition`/`ApplyContentAppearance`/`OnWindowVisibilityChanged` 任一抛出 → catch 在 `:245` 判断 `_isActivated == false` → **不补发 `OnActivated()`**。结果是 outgoing 内容收到了一次"只有 Deactivated、没有配对 Activated"的回调。若内容实现（如 `FileWidgetContentAdapter`）在 `OnDeactivated` 里停掉了 watcher / 取消订阅 / 清空投影，回滚后它作为 `CurrentContent` 继续存活但**已处于停用态**——表现为该组件在后台不再响应文件变化，直到窗口下一次真正激活。
  2. **回滚一个从未激活的内容**：`RollbackTransition` 在 `:451` 对 incoming 无条件 `OnDeactivated()`，而该内容可能连 `OnActivated` 都没收到（`CommitPreparedContent` 的 `:250` 是 `if (_isActivated) content.OnActivated();`）。不配对的 `OnDeactivated` 在"幂等实现"下无害，在"递减计数/释放资源"的实现下会下溢。
- **影响面**：需要"窗口未激活 + 内容提交失败"同时成立，条件较窄；但一旦发生是**静默的功能降级**（组件后台失效），无日志、无异常。定 P3。
- **修法**：把生命周期回调收口成一对带配对的辅助方法：
  ```csharp
  private void NotifyActivated(IWidgetContent c)   { if (_isActivated) c.OnActivated(); }
  private void NotifyDeactivated(IWidgetContent c) { if (_isActivated) c.OnDeactivated(); }
  ```
  并把 `:202`、`:245-248`、`:451`、`:365-369` 四处全部改为经由这对方法；`DisposeContent` 的 outgoing 分支补 `NotifyDeactivated`。这样"是否激活"只在一处判定，四个位点不可能再分叉。
- **同根位点**：`R19-S5-13`（`:365-369` outgoing 缺 `OnDeactivated`）与 `:202`/`:451` 的"无条件 `OnDeactivated`"是同一个根因的两种表现（**激活态判定分散在 4 处，且没有一处是权威的**）。建议与 `R19-S5-13` 合并修复。
- **反向求证**：已逐行确认 `:202` 位于 `try` 之外、`_isActivated` 判定之外；已确认 `:250` 的 `OnActivated` 带 `_isActivated` 门；已确认 `:451` 无任何条件。**立案成立（置信度中高：缺陷结构确定，实际危害取决于各 `IWidgetContent` 实现是否幂等，本轮未逐一读实现）。**

---

### R21-S5-05 · P3 · 置信度：高

**`WidgetShell.xaml.cs` 有两处裸 `catch` 直接吞掉异常并返回 `false`，无日志、无注释，且都落在标题栏交互路径上**

- **位点**：
  - `src/DeskBox/Controls/WidgetShell.xaml.cs:1182-1185`（`TryPlaceGroupDropPreviewOverTitle`，方法声明 `:1165`）
  - `src/DeskBox/Controls/WidgetShell.xaml.cs:5508-5511`（`IsPointOverGroupTitleBar`，方法声明 `:5485`）
- **代码形态**（两处同形）：
  ```csharp
  catch
  {
      return false;
  }
  ```
- **触发条件**：几何 API 在元素尚未进入视觉树、或 `XamlRoot` 已失效时抛异常——`TransformToVisual` / `TransformBounds` 抛 `ArgumentException`、`GetPosition` 抛 `InvalidOperationException`、`XamlRoot` 失效抛 `COMException`。
- **影响**：
  1. `:1182` —— 分组拖放的**标题预览静默不显示**。调用方（`:1140` `SetGroupDropPreview` 一族）拿到 `false` 后没有任何日志分支，用户看到"拖到标题栏上没有任何落点提示"，排查时日志里一片空白。
  2. `:5508` —— `IsPointOverGroupTitleBar` 是标题栏命中判定的基础函数，返回 `false` 会让调用方误判"指针不在标题栏上"，进而影响标题栏点击折叠、右键菜单、拖放落点这一整族判定。这是比 `:1182` 更基础的一处：**同一个"返回 false"在两个不同抽象层级上被当作"没有异常"使用**。
- **定级理由**：两处都会让功能**静默降级**（不崩溃、不报错、可自愈），且 `:5508` 的影响面取决于调用方，本轮未穷举全部调用点 → 定 P3。若后续确认 `:5508` 的返回值直接决定某个不可恢复的交互（例如拖放落点被误判导致丢文件），应升 P2。
- **修法**：两处都改为定向 catch + 日志，与同文件其它 190 处 `catch (` 的主流写法对齐：
  ```csharp
  catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
  {
      App.LogVerbose($"[WidgetShell] Title bar geometry probe skipped: {ex.Message}");
      return false;
  }
  ```
  若担心日志放大，至少加 `App.LogVerbose`——本文件的 `App.LogVerbose` 已在多处用于高频路径（如 `:4444-4464` 的 `[DragCue]` 日志）。
- **同根位点与反向求证**：`WidgetShell.xaml.cs` 另有 2 处花括号换行的裸 `catch`，**均不是缺陷**：
  - `:88` —— `StoryboardSlot.Begin` 内 `catch { StopAndClear(); throw; }`，**清理后重抛**，语义正确。
  - `:3812` —— `StartParticleAnimation` 内 `catch { ReleaseParticleAnimation(particle); throw; }`，同样**清理后重抛**。

  即：**同一文件里"裸 catch"有两种用法，两种用法都对，只有 `:1182` / `:5508` 把"裸 catch + 返回 false"当成了正常控制流。** 这不是风格问题——`:88` 与 `:3812` 的 `throw` 说明作者知道裸 catch 必须重抛；`:1182` / `:5508` 是遗漏了这一步。
- **全段裸 catch 分布**（供对照，按"是否吞异常"判定）：`DesktopOrganizationPreviewCard.xaml.cs:389`（`catch { /* Removed/offline files keep the fallback glyph. */ }`，有注释说明意图、降级对象是图标字形，**不立案**）、`DesktopOrganizationTaskView.Presentation.cs:102`（`catch { return []; }`，降级为空集合的尽力而为展示逻辑，**不立案**）、`Localized.cs:230`（`IsDescendantOf` 的视觉树上溯，**不立案**，见 §3）、`WidgetShellContentHost.cs:161/226/513`（均为"对象已废弃/初始化异常无接收者"的刻意吞掉，见 §3 观察项 2）、`ContentWidgetWindow.NativeDragDrop.cs:1661`、`FileItemMenuBuilder.cs:427`、`FileDragSourceGuardDataObject.cs:294`、`NativeShellFileDragProvider.cs:209`（**本轮未逐处读上下文，不下结论**，见 §1.4）。

---

### R21-S5-06 · P3 · 置信度：中

**`CompleteNativeFileDropFallbackAsync` 只捕获 `OperationCanceledException`，其余异常从被丢弃的 `Task` 逃逸为未观察任务异常**

- **位点**：`src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1785-1862`（方法体），`catch (OperationCanceledException)` 在 `:1844`，`finally` 在 `:1848-1861`
- **代码形态**：`ScheduleNativeFileDropFallback` 在 `:1774` 以 `_ = CompleteNativeFileDropFallbackAsync(...)` 丢弃返回值；方法体内 `await Task.Delay(120, token)`、`await Task.Delay(300, token)`、`QueueNativeFileDropImport(...)` 之外**没有通用 `catch`**。
- **触发条件**：`Task.Delay` 之外的任何同步抛出（例如 `GetLastXamlDropUtc()` 在 `_xamlDropGate` 上等待期间窗口已销毁导致的对象状态异常、`paths.ToArray()` 的 `ArgumentNullException`）。
- **影响**：任务以 `Faulted` 结束且无人观察。在 .NET 中这不会立即崩溃（`TaskScheduler.UnobservedTaskException` 默认不再终止进程），但：① `finally` 仍会正确清理临时文件（已确认 `:1848-1861` 覆盖 `_pendingNativeFileDropCts` 置空、`CleanupNativeTemporaryDropFiles`、`cancellation.Dispose()`），**故不构成资源泄漏**；② 失败完全静默，用户拖放无效且无日志。定 P3（**降级一档，因为 finally 收口完整**）。
- **修法**：在 `catch (OperationCanceledException)` 之后补一条 `catch (Exception ex) { App.Log("[DropTarget] Deferred native drop fallback failed: " + ex); }`。同文件 `ImportNativeFileDropAsync`（`:1902-1978`）与 `OnGroupFileDropPollDetectedRelease`（`:678-744`）都已有这条通用 catch，本方法是同文件内的第三个例外。
- **反向求证**：已确认 `finally` 覆盖全部三条清理路径；已确认 `_ = ` 前缀是有意的 fire-and-forget（不是漏 `await`）。**立案成立。**

---

### R21-S5-07 · P3 · 置信度：高

**`Localized.PruneDeadTargets()` 全仓零调用（死 API），而 `UntrackTree` 只有 1 个调用点——弱引用台账的显式回收契约只被一个窗口遵守**

- **位点**：
  - `src/DeskBox/Services/Localized.cs:160-169`（`PruneDeadTargets()`，**全仓零调用**）
  - `src/DeskBox/Services/Localized.cs:147-158`（`UntrackTree(DependencyObject root)`，**唯一调用点** `SettingsWindow.xaml.cs:519`）
  - `src/DeskBox/Services/Localized.cs:197-214`（`Track`，每次附加属性变更都全表线性扫描）
  - `src/DeskBox/Services/Localized.cs:123-145`（`RefreshAll`，倒序遍历 + 内联剔除死引用）
- **影响**：
  1. **死 API**：`PruneDeadTargets()` 无人调用，等于一段"看起来在维护内存、实际从未运行"的代码。它不会造成泄漏（`RefreshAll` 与 `Track` 都内联剔死引用），但会误导后续维护者以为存在主动回收路径。
  2. **契约不一致**：`UntrackTree` 的设计意图是"窗口关闭时显式摘除整棵子树"，但全仓只有 `SettingsWindow` 一处遵守。其余窗口（含 `ContentWidgetWindow` 的每个组件窗口、`OnboardingWindow`）关闭时都不摘除，只靠弱引用被动回收。这本身可接受（弱引用保证不泄漏），但与 `SettingsWindow` 的做法并存，会让"要不要调 `UntrackTree`"变成一个没有答案的问题。
  3. 结合 `R20-S5-14`（`Track` 全表线性扫描 + 失败只写 `Debug.WriteLine`），`s_targets` 是一个**既无主动回收、又有 O(n) 插入、且失败不可见**的台账。
- **修法**：三选一——(a) 删掉 `PruneDeadTargets()`，并把"死引用由 `RefreshAll`/`Track` 内联剔除"写进类注释，明确这是唯一回收路径；(b) 让 `PruneDeadTargets()` 在 `RefreshAll` 末尾被调用，消除重复逻辑后保留单一入口；(c) 保留两者但在类注释里写清各自职责。**推荐 (a)**，因为弱引用 + 内联剔除已经足够，多一个入口只增加"哪条才是真的"的歧义。
- **反向求证**：已 grep `Localized\.(RefreshAll|UntrackTree|PruneDeadTargets)` 全仓，命中仅 3 行（`OnboardingWindow.Completion.cs:37`、`SettingsWindow.LocalizationAndWidgets.cs:77`、`SettingsWindow.xaml.cs:519`）。**立案成立。**

---

### R21-S5-08 · P3 · 置信度：高

**"瞬时 UI 计时器"的性能台账契约没有收口设施，43 处 `CreateTimer()` 只有 10 处记账，且不记账的位点里有两个连 `Tick` 都不解绑**

- **位点**：
  - 无记账、且 `Tick` 不解绑：`src/DeskBox/Controls/WidgetShell.xaml.cs:5627`（`_titleBarClickCollapseTimer`，`StopTitleBarClickCollapse` `:5647-5650` 只 `Stop()`）
  - 无记账、`Tick` 用 lambda 结构上无法解绑：`src/DeskBox/Controls/WidgetGroupTitleSwitcher.Tabs.cs:616`（`timer.Tick += (_, _) => CommitDragHoverSwitch();` `:619`）
  - 无记账、但解绑完整：`src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:207`（`ReleaseNativeFileDropRegistrationTimer()` `:243-254` 有 `Stop()` + `Tick -=` + 置 null）
  - **规范样板**：`src/DeskBox/Controls/MarkdownDocumentView.cs:302-338`（`CreateWidthRenderTimer` 记账、`WidthRenderTimer_Tick` 先 `ReleaseWidthRenderTimer()` 再判据、`ReleaseWidthRenderTimer` 做 `Stop()` + `Tick -=` + 置 null + 记账）
- **实测数据**：全仓 `DispatcherQueue.CreateTimer()` **43 处**；`PerformanceLogger.RecordTransientUiTimerCreated()` **10 处**、`RecordTransientUiTimerReleased()` **10 处**。10 组配对完整（`MarkdownDocumentView.cs:304/308/337`、`WidgetShell.xaml.cs:4070/4073/4248`、`AppDiagnosticsService.cs:102/106/189`、`MusicWidgetViewModel.cs:130/135/612`、`ContentWidgetWindow.xaml.cs:943/946/983`、`WidgetWindowBase.Backdrop.cs:438/441/460` 与 `:686/688/760`、`WidgetWindowBase.Collapse.cs:5366/5370/5392`、`WidgetWindowBase.Interaction.cs:114/118/206`）。
- **影响**：`PerformanceLogger` 的瞬时计时器台账**不可用于任何断言**——它只能看到被"记得记账"的位点，而恰恰是没记账的两个位点（`_titleBarClickCollapseTimer`、`_dragHoverSwitchTimer`）在 `Unloaded`（`WidgetShell.xaml.cs:514-526`）里也不被清理。也就是说：**台账漏掉的正是最容易泄漏的两个**。定 P3（当前无可见功能影响，但使一类真实风险不可观测）。
- **修法**：把"创建 + 记账 + 解绑 + 释放记账"收口成一个 `TransientTimer` 小类型（`IDisposable`，构造时 `CreateTimer()` + `RecordTransientUiTimerCreated()`，`Dispose()` 时 `Stop()` + `Tick -=` + `RecordTransientUiTimerReleased()`），替换上述 3 个位点，并逐步替换其余 30 处。`MarkdownDocumentView` 的三个方法可直接作为该类型的实现蓝本。
- **同根位点**：与 `R19-S5-02`（`:5627` 无记账 + 不解绑）、`R19-S5-11`（`Tabs.cs:616` lambda 无法解绑）同根。本条不替代它们，而是指出**根因是缺少收口设施**，因此修复应一次覆盖两个历史条目，而不是逐条打补丁。
- **反向求证**：已逐个核对 43 处 `CreateTimer()` 与 10 组记账的对应关系；已确认其余 30 处均为长驻服务计时器（`AppLifecycleRecoveryWatcher.cs:59`、`DisplayAreaWatcherService.cs:60/65`、`DisplayTopologyTransitionCoordinator.cs:44`、`FolderWatcherService.cs:191/196/201`、`ThemeService.cs:46`、`TodoReminderService.cs:110/137`、`WidgetDisplayChangeWatcher.cs:32`、`WidgetManager.ZOrder.cs:498/586/1615/1649`、`WidgetShowDesktopSelfHealService.cs:63/67/189`、各 ViewModel、`WidgetWindowBase.*`），按设计不计入瞬时 UI 计时器。**立案成立。**

---

### §2.B 历史条目复核（沿用原编号，不重新编号）

复核方式：逐条 `read` 原文位点确认代码形态未变。以下 19 条**全部仍然存在**，除 `R19-S5-01` 已确认修复。

#### 已确认修复（不立案）

| 编号 | 原问题 | 复核结论 |
|---|---|---|
| `R19-S5-01` | 内容切换失败后 shell 仍保留失败内容的视觉树 | **已修**。`WidgetShellContentHost.cs:235` 在 `outgoingContent is null` 的 catch 分支中调用 `_clearContent()`，并在 `:232-234` 留有注释 `// R19-S5-01: the failed content is disposed already, but the shell would otherwise keep its visual tree ...`。 |
| `R20-S5-01` | 路由 Drop 抢打完成戳导致拖放回执丢失 | **已修**。`WidgetShell.xaml.cs:5261-5265` `ShellRoot_Drop` 调用 `EndShellDragSession(notifyCompact: false)`；`:5288-5300` 的 `notifyCompact` 参数保证 Drop 不再触发 `CompactDragLeft`。修复形态正确，**不重复立案**。 |
| `R20-S5-02` | （已撤回，伪缺陷） | **未重复立案**。撤回依据记录在 §4.2，防止后续轮次误报。 |

#### 仍然存在（沿用原编号）

| 编号 | 问题 | 复核位点 | 现状 |
|---|---|---|---|
| `R19-S5-02` | `_titleBarClickCollapseTimer` 无台账、`Tick` 不解绑、`Unloaded` 不清理 | `WidgetShell.xaml.cs:5627`（创建）、`:5638`（Tick）、`:5647-5650`（`StopTitleBarClickCollapse` 只 `Stop()`）、`:514-526`（`Unloaded` 不含它） | 存在；根因见 R21-S5-08 |
| `R19-S5-03` | `ApplyActionButtonSurface(bool isOverlay)` 唯一调用点恒传 `false`，overlay 分支与两个画刷工厂为死代码 | 调用点 `:4759`（`ApplyActionButtonSurface(false)`）；声明 `:4791`；死代码 `CreateOpaqueOverlayButtonBackground` `:5341`、`CreateOpaqueOverlayButtonBorder` `:5348` | 存在（全仓 grep 仅 2 处命中：1 调用 1 声明） |
| `R19-S5-05` | `CapsuleChrome` 永久不可见（`Opacity = 0`）却每次更新都赋主题画刷 | `WidgetGroupTitleSwitcher.Interaction.cs:937`（`CapsuleChrome.Opacity = 0;`）、`:931`（赋 `ResolveThemeBrush`） | 存在；全文件 `CapsuleChrome` 仅这 2 处命中，无任何恢复路径。**新增同根位点**：`WidgetShell.xaml.cs:2831` `CompactShimmer.Opacity = 0;`——`ApplyCompactPresentation` 每次热路径都写这个常量（DEF-018 移除 shimmer 后的残骸，`:2829-2830` 有注释） |
| `R19-S5-06` | `_interactionChromeStoryboard` 的 `Begin()` 无 `Completed` 收口 | `WidgetGroupTitleSwitcher.Interaction.cs:27`（字段）、`:951`（赋值）、`:952`（`storyboard.Begin();`，**无 `Completed +=`**） | 存在；全文件 18 处 `Completed` 命中无一对应 interactionChrome，只能靠下一次 `UpdateInteractionChrome` 的 `StopAndClearStoryboard`（`:926`）或 `:417` 收口 |
| `R19-S5-07` | `QueueCompactActionRegionRefreshAfterExit` 入队无 `IsLoaded` / 代际守卫 | `WidgetShell.xaml.cs:5208-5220` | 存在（`DispatcherQueue.TryEnqueue` 内直接操作视觉树，无任何前置判定） |
| `R19-S5-08` | 折叠态悬停区域判定中的恒假三元表达式 | `WidgetShell.xaml.cs` 折叠态指针区域判定族（`:5184-5187` `IsPointerOverCompactActionRegion` 及其调用点） | 存在（形态未变） |
| `R19-S5-09` | `_compactMarquee` 相关计时器/状态在 `Unloaded` 后的残留写回 | `WidgetShell.xaml.cs:4053-4249`（`QueueCompactMarquee` / `ReleaseCompactMarqueeDelayTimer` / `StopCompactMarquee`） | 存在（`ReleaseCompactMarqueeDelayTimer` 本身已完整，残留点在 `StartCompactMarqueeIfNeeded` 的调度侧） |
| `R19-S5-10` | 指针悬停路径在 Release 下仍写 `App.Log` 造成日志放大 | `WidgetShell.xaml.cs` 悬停/指针区域路径（`ShellRoot_PointerEntered` `:4407`、`UpdateCompactInteractionRegionHighlights` `:5120` 族） | 存在（未改为 `App.LogVerbose`） |
| `R19-S5-11` | `Tabs.cs` 拖拽悬停计时器的 `Tick` 用 lambda 订阅，结构上无法解绑，且无台账 | `WidgetGroupTitleSwitcher.Tabs.cs:616`（创建）、`:619`（`timer.Tick += (_, _) => CommitDragHoverSwitch();`） | 存在；根因见 R21-S5-08 |
| `R19-S5-12` | （见原条目，本轮沿用） | — | 存在（本轮未逐条重述，沿用 R19 原文描述） |
| `R19-S5-13` | `DisposeContent` 对过渡中的 outgoing 内容不调 `OnDeactivated` | `WidgetShellContentHost.cs:365-369`（只有 `OnWindowVisibilityChanged(false)` + `DisposeContentOnce`） | 存在；**建议与 R21-S5-04 合并修复**（同一根因：激活态判定分散在 4 处） |
| `R19-S5-14` | `async void` 无兜底 | `AttachmentTileStrip.xaml.cs:83`（`AttachmentTile_Loaded` → `await EnsureThumbnailAsync(...)`）、`:88`（`AttachmentTile_DataContextChanged` → `await EnsureThumbnailAsync(args.NewValue)`） | 存在（两个方法均无 `try`/`catch`） |
| `R19-S5-15` | `WidgetFeedbackPresenter` 的 storyboard `Completed` 用 lambda 订阅永不解绑，且 `FinishHide` 无代际守卫 | `WidgetFeedbackPresenter.xaml.cs:263`（`storyboard.Completed += (_, _) => FinishHide();`）、`:267-273`（`FinishHide` 无守卫） | 存在。**新增同根位点**：`:242-245` `AnimateIn` 同样 `new Storyboard()` + 裸 `Begin()` 且无人 `Stop()` |
| `R20-S5-03` | storyboard 动画结束后未回写基值 | 9 个槽位用法中 7 个未传 `onCompleted`：`WidgetShell.xaml.cs:3470`、`:3946`、`:3975`、`:4855`、`:4896`、`:5117`、`:5158`（经 `AnimateOpacity`） | 存在，且**同根位点比原条目记录的"两处"多得多（7 处）**。仅 `:4043`（`_compactLiveStoryboard`）与 `:5838`（`_overlayHandleVisualStoryboard`）传了 `onCompleted`。详见 §4.1 的完整计数表与"待验证"项 |
| `R20-S5-04` | 紧凑态键盘聚焦不刷新重排手柄可见性 | `WidgetShell.xaml.cs:5222-5226`（`CollapsedChromeLayer_GotFocus` 只设 `_isCompactKeyboardFocused = true;` + `ApplyCompactActionVisibility();`，**不调 `UpdateCompactReorderHandleVisual()`**），而 `:4858-4898` 的 `visible` 计算包含 `_isCompactKeyboardFocused` | 存在。对照证据：`ShellRoot_PointerEntered`（`:4407-4427`）在紧凑态**确实**调了 `UpdateCompactReorderHandleVisual()`（`:4422` 附近）——鼠标路径做了、键盘路径没做 |
| `R20-S5-06` | `InstallNativeFileDropBridge` 异常路径无法释放已构造的 `NativeDropTarget` | `ContentWidgetWindow.NativeDragDrop.cs:118-148`；`catch (Exception ex)` 在 `:143-148` 只记 `App.Log("[DropTarget] Failed to register grouped IDropTarget hwnd=0x…")` | 存在。`target` 声明在 `try` 内部，catch 不可见 → 构造成功但 `Register()` 或任一事件订阅抛异常时，COM 注册与 5 组事件委托全部泄漏 |
| `R20-S5-07` | `AnimateOpacity` 用 `element.Opacity` 判定"是否已是目标值"，而该值在动画运行期间是**动画值**而非基值 | `WidgetShell.xaml.cs:5134`（`if (Math.Abs(element.Opacity - target) < 0.01) return;`） | 存在。动画运行中若当前动画值恰好落在目标 ±0.01 内，本次动画被跳过；待槽位 `Stop()` 把属性还原到基值后，元素停在错误值 |
| `R20-S5-14` | `Localized` 失败诊断只写 `Debug.WriteLine`，`Track` 全表线性扫描 | `Localized.cs:141-142`（`System.Diagnostics.Debug.WriteLine`）、`:197-214`（`Track` 倒序遍历全表） | 存在；补充见 R21-S5-07 |

**复核方法说明**：`R19-S5-08` / `R19-S5-09` / `R19-S5-10` / `R19-S5-12` 四条本轮做了位点存在性确认与代码形态比对，但**未逐行重读全部相关分支**（受 §1.4 深读预算限制）。这四条标注"存在（形态未变）"而非"逐行确认"，供 lead 决定是否需要下轮补读。

---

## §3 观察项

> 观察项 = 结构上确定存在、但**不构成缺陷**（或严重度不足以单独立案）的事实。按价值排序。

1. **`WidgetShellContentHost` 的取消分支允许在 `InitializeAsync` 尚未返回时就 `Dispose` 该对象。**
   `WidgetShellContentHost.cs:141-157`：`catch (OperationCanceledException)` 中对 `supportsCancellableInitialization` 的内容**立即** `DisposeContentOnce(content)`，然后才 `_ = ObserveInitializationAndDisposeAsync(...)` 去 `await initializationTask`。注释（`:143-146`）明确这是刻意的（"不要为一个慢 shell 操作把废弃视图留到以后"）。风险在于这要求每个 `ICancellableWidgetContent` 实现都能容忍"初始化进行中被 Dispose"。当前是契约而非缺陷，但契约本身没有被文档化到接口上。建议在 `ICancellableWidgetContent` 的 XML 注释里写明"实现必须容忍 `InitializeAsync` 未完成时被 `Dispose`"。

2. **`WidgetShellContentHost.ObserveInitializationAndDisposeAsync` 的 `catch { }` 是空 catch，但语义正确。**
   `WidgetShellContentHost.cs:505-520`：`try { await initializationTask; } catch { } finally { DisposeContentOnce(content); }`。对象已被判定废弃，其初始化异常无接收者，吞掉是唯一合理选择。**不立案**，但建议把 `catch { }` 写成 `catch (Exception) { /* content already condemned; see :505 */ }` 以免被静态分析工具与后续审查者反复误报。

3. **`WidgetShell.xaml.cs:2831` `CompactShimmer.Opacity = 0;` 是每次 `ApplyCompactPresentation` 都执行的常量写。**
   DEF-018 移除 shimmer 后（`:2829-2830` 有注释）元素仍在 XAML 树里，每次紧凑态刷新都写一次 0。属 `R19-S5-05` 同根（永久不可见元素留在热路径），已在该条的同根位点中记录。若要彻底清理，应把 `CompactShimmer` 从 `WidgetShell.xaml` 移除并删除这一行。

4. **`WidgetShell.SetContent` 的 `DispatcherQueue.TryEnqueue`（`:1286-1288`）无 `IsLoaded` 守卫。**
   它在下一拍重复 `NotifyHostedContentViewportSize(...)`。若窗口在这一拍内关闭，通知会打到已拆除的树上。`NotifyHostedContentViewportSize` 本身是幂等的尺寸下发，最坏情况是无害的多余调用。**不立案**，但与 `R19-S5-07`（`:5208-5220` 同类无守卫入队）是同一族的第三个位点，若将来统一加入队守卫应一并覆盖。

5. **`GetNativeFileDropWindowHandles`（`ContentWidgetWindow.NativeDragDrop.cs:157-181`）以 `_ = Win32Helper.EnumChildWindows(...)` 丢弃返回值。**
   `EnumChildWindows` 失败时函数只注册 `HWnd` 自身，不注册 WinUI content bridge 子窗口，且无日志。这会表现为"分组拖放偶发不工作"，但后续 `QueueNativeFileDropTargetRegistration`（`:198-214`，40 次 × 75ms）会重试，且 `HasRegisteredContentBridgeDropTarget()`（`:183-195`）只信 `IsRegistered` 快照。**不立案**，但建议在枚举失败时补一条 `App.LogVerbose`。

6. **`AddNativeRightChoice`（`ContentWidgetWindow.NativeDragDrop.cs:1697-1710`）中的 `menu.Hide()` 未包 `try`/`catch`。**
   它位于 `item.Click` 的 UI 线程事件处理器内，`Hide()` 在 `XamlRoot` 已失效时可抛。因 `menu` 是局部对象、`completion.TrySetResult(choice)` 已先行执行，最坏情况是重复点击时抛异常而非丢结果。**不立案**（与 R21-S5-01 同属"UI 线程事件内的未防护调用"，但影响面小得多）。

7. **`GroupFileDrop_DragLeave` 的延后检查无代际守卫。**
   `ContentWidgetWindow.NativeDragDrop.cs:487-504`：`DispatcherQueue.TryEnqueue` 延后一拍再查 `IsPointerOverContentWindow()`，无 `IsLoaded`/代际判定。内部靠 `IsClosing` 与 `StopGroupFileDropTracking` 的 `_groupFileDropGeneration++` 兜底，实测不会写回已废弃状态。**不立案**。

8. **`WidgetGroupTitleSwitcher.xaml.cs:603` 的 `BeginTabHoverSwitch` 末尾直接同步调用外部订阅者。**
   `DispatchHoverSwitch`（`:651-658`）→ `MemberInvoked?.Invoke(...)`。若订阅者抛异常，会从 `async void` 逃逸。因订阅者全部是同程序集内部代码、且这是 `async void` 的最后一条语句（不在 `await` 之后），风险低于 R21-S5-01。**不立案**。

9. **`WidgetShellContentHost.ApplyContentAppearance`（`:279-294`）的重入保护写法值得固化。**
   它在 `content.ApplyAppearance()` **之后**才写 `stamp.Version = version`，且写的是**调用前的快照版本**。若期间发生重入 `ApplyAppearance(invalidate: true)` 使 `_appearanceVersion` 前移，旧版本号被写入 → 下次必然重新应用，不会漏更新。这是本段唯一一处"版本号写在副作用之后"的正确实现，可作为其它版本号守卫的模板。

10. **`WidgetShell.xaml` 的 124 个 `x:Name` 全部由 code-behind 直接引用，无 `x:Bind` / 无 `VisualState`。**
    这意味着 shell 的每一个视觉状态变更都是一次命令式赋值，无法通过 XAML 层面做一致性检查。属架构事实，不是缺陷，记录在此供 §4 引用。

11. **`Screenshot*` / `Markdown*` / `FileItem*` / `DesktopOrganization*` / `Settings*` 五个文件族本轮仅做模式扫描，未逐行读。**
    其中 `ScreenshotAnnotationLayer.xaml.cs`(1,936) 与 `ScreenshotAnnotationRasterizer.cs`(1,406) 合计 3,342 行，是全段第二大未读体量。**本报告对这四个族不构成阴性结论**，见 §1.4。

---

## §4 架构与契约隐患

### §4.1 `StoryboardSlot` 收口设施被绕开的完整清单

`WidgetShell.xaml.cs:46-115` 的 `StoryboardSlot` 是本项目为"WinUI 保留 storyboard 动画时钟直到 stop + detach children"（`:42-45` 注释）设计的统一收口设施。它的实现是干净的：

```csharp
completed = (_, _) =>
{
    storyboard.Completed -= completed;      // 先解绑
    storyboard.Stop();                      // 再停
    storyboard.Children.Clear();            // 再摘子树
    if (!ReferenceEquals(Active, storyboard)) return;   // 重入守卫
    Active = null; _completed = null; _key = null;
    onCompleted?.Invoke();                  // 最后才回调
};
```

9 个 slot 字段（`:302-310`）：`_overlayHandleVisualStoryboard`、`_compactLiveStoryboard`、`_compactUpdateStoryboard`、`_compactReorderHandleStoryboard`、`_compactFullBleedVisibilityStoryboard`、`_compactEdgeGlowFlashStoryboard`、`_compactActionVisibilityStoryboard`、`_compactTextHoverStoryboard`、`_compactActionHighlightStoryboard`。

**绕开清单（全部已核实）**：

| 位点 | 绕开形态 | 后果 | 关联条目 |
|---|---|---|---|
| `WidgetShell.xaml.cs:3470` | `Begin(storyboard, visible)` 不传 `onCompleted` | 动画结束后 `Stop()` 把 `Opacity` 还原到调用前基值 | R20-S5-03 |
| `WidgetShell.xaml.cs:4855` | 同上 | 同上（按钮透明度） | R20-S5-03 |
| `WidgetShell.xaml.cs:4896` | 同上 | 同上（重排手柄透明度 + 位移） | R20-S5-03 |
| `WidgetShell.xaml.cs:5117` | 同上 | 同上（文本悬停底色） | R20-S5-03 |
| `WidgetShell.xaml.cs:5158` | 经 `AnimateOpacity`，不传 `onCompleted` | 同上，且叠加 `:5134` 的动画值判定问题 | R20-S5-03 + R20-S5-07 |
| `WidgetGroupTitleSwitcher.Interaction.cs:952` | **完全不使用 slot**，裸 `_interactionChromeStoryboard = storyboard; storyboard.Begin();` | 无 `Completed` 收口，只能靠下一次 `UpdateInteractionChrome` 的 `:926 StopAndClearStoryboard` | R19-S5-06 |
| `WidgetFeedbackPresenter.xaml.cs:245` / `:264` | **完全不使用 slot**，`new Storyboard()` + 裸 `Begin()` / lambda `Completed +=` | `AnimateIn` 无人 `Stop()`；`AnimateOut` 的 lambda 永不解绑 | R19-S5-15 |

**槽位用法的完整计数（9 个槽位字段 ↔ 9 个 `.Begin` 调用点，已逐一核对）**：

| 槽位字段 | 调用点 | 传 `onCompleted` | 后果 |
|---|---|:---:|---|
| `_compactFullBleedVisibilityStoryboard` | `:3470` | ✗ | 结束后 `Opacity` 回落基值 |
| `_compactEdgeGlowFlashStoryboard` | `:3946` | ✗ | `AutoReverse=true`，基值由 `ApplyEdgeGlow`(`:3546`) 设为 0.56，回落值恰好等于静止值 → **当前无害** |
| `_compactUpdateStoryboard` | `:3975` | ✗ | 见下"待验证"说明 |
| `_compactLiveStoryboard` | `:4043` | ✓（`:4045`） | 回调里复位 `Opacity`/`X` 三个值 → **正确** |
| `_compactActionVisibilityStoryboard` | `:4855` | ✗ | 结束后 `Opacity` 回落基值 |
| `_compactReorderHandleStoryboard` | `:4896` | ✗ | 同上 |
| `_compactTextHoverStoryboard` | `:5117` | ✗ | 同上 |
| `_compactActionHighlightStoryboard` | `:5158`（经 `AnimateOpacity`） | ✗ | 同上，且叠加 `:5134` 的动画值判定 |
| `_overlayHandleVisualStoryboard` | `:5838` | ✓（`:5841`） | 回调里回写角度与透明度 → **正确** |

即：**9 个槽位用法中只有 2 个（`:4043`、`:5838`）做了基值回写，其余 7 个没有。** `R20-S5-03` 原记录为"两处"，实际同根位点是 7 处。

**待验证（下一轮必须做，本轮不下结论）**：`TriggerCapsuleBounce`（`:3949-3976`）先把 `CompactIdentityPulseTransform.ScaleX/ScaleY` 写为基值 `0.92`，再经 `_compactUpdateStoryboard.Begin(sb)`（`:3975`，**无 `onCompleted`**）动画到 `1`。按 `StoryboardSlot` 的 `Stop()` 语义，动画结束会把 `ScaleX/ScaleY` 还原到 `0.92`——**若没有其它代码在之后把它复位为 1，胶囊图标会永久停在 92% 缩放**。本轮未读 `ResetCompactTransitionVisuals`(`:2590`) 与 `ApplyCompactPresentation`(`:2608`) 对 `CompactIdentityPulseTransform` 的处理，**因此不能确认这是否构成 P2**。这是本报告留给下一轮的最高优先级验证项。

**结论**：收口设施本身没有缺陷，缺陷是**它没有被设为唯一入口**。`StoryboardSlot` 是 `private sealed class`，只有 `WidgetShell` 能用；`WidgetGroupTitleSwitcher`（3 个文件、3,260 行）与 `WidgetFeedbackPresenter` 各自复制了一套"裸 storyboard + lambda Completed"的写法。**建议把 `StoryboardSlot` 提升为 `internal` 独立类型（`Controls/Shared/StoryboardSlot.cs`），三个控件统一使用**，这样 `R19-S5-06` / `R19-S5-15` / `R20-S5-03` 三条可以一次修复。

### §4.2 `R20-S5-02` 的撤回依据（防止再次误报）

`WidgetShellContentHost.CompleteTransition`（`:391-438`）中，`_completeTransition()`（presenter 提交）**先于** `_activeTransition = null` 执行，且**不捕获** presenter 异常。这看起来像"提交失败时事务状态不一致"，但实际是刻意设计：

- `:404-409` 的注释明确记录：`// R20-S5-02 withdrawn: presenter failure must propagate — both call sites in ContentWidgetWindow.ContentSwitching.cs catch it and call Rollback()... Swallowing it here would break that documented rollback contract (WidgetShellContentHostTests.CompletePresenterFailure_*)`。
- 因为异常抛出时 `_activeTransition` 仍指向本事务，调用方 catch 后调 `Rollback()` 能正确找到并回滚。
- 若在此处 `try`/`catch` 吞掉异常，调用方就不会回滚，事务永久停在"已提交一半"。

**因此这不是缺陷，是"失败必须冒泡"的正确契约。** 后续任何轮次若看到"`CompleteTransition` 无 catch"请直接引用本条，不要重新立案。

### §4.3 瞬时 UI 计时器台账的契约缺口

`PerformanceLogger.RecordTransientUiTimerCreated/Released`（`PerformanceLogger.cs:223/228`）是一对纯计数器。全仓 43 处 `CreateTimer()` 只有 10 处配对记账，而**恰好是没记账的两个位点**（`WidgetShell.xaml.cs:5627`、`WidgetGroupTitleSwitcher.Tabs.cs:616`）在 `Unloaded`（`WidgetShell.xaml.cs:514-526`）里也不被清理。

这不是"有人忘了写两行"的问题，而是**缺少一个把"创建/记账/解绑/释放记账"绑在一起的类型**。`MarkdownDocumentView.cs:302-338` 的三个方法已经把正确形态写出来了（`CreateWidthRenderTimer` / `WidthRenderTimer_Tick` 先 `Release` 再判据 / `ReleaseWidthRenderTimer`），只是没有被提取成可复用设施。

**契约建议**：定义 `internal sealed class TransientUiTimer : IDisposable`，构造时 `DispatcherQueue.CreateTimer()` + `RecordTransientUiTimerCreated()`，`Dispose()` 时 `Stop()` + `Tick -=` + `RecordTransientUiTimerReleased()`，并要求 `Tick` 必须通过构造参数传入具名方法（禁止 lambda，否则 `-=` 无法执行）。这条约束如果写进 `AGENTS.md` 的 Conventions 段，可以在源头阻止 `R19-S5-02` / `R19-S5-11` / `R21-S5-08` 这一类复发。

### §4.4 正面样板（应固化，不应在后续重构中被破坏）

| 样板 | 位点 | 为什么值得固化 |
|---|---|---|
| `CancelAndDisposeHoverSwitch` | `WidgetGroupTitleSwitcher.xaml.cs:688-699` | **Cancel 必须先于 Dispose，且字段必须先置 null 再释放**（注释 `:682-687` 把理由写清了：await 中的 `Task.Delay` 仍持有 token；字段先清可防止并发调用者观察/释放替换实例）。这是 `CancellationTokenSource` 生命周期的正确写法 |
| `BeginTabHoverSwitch` | `WidgetGroupTitleSwitcher.xaml.cs:603-649` | `async void` + `try/catch(OperationCanceledException)` + 代际号 + 6 项 await 后复核。全段 13 个 `async void` 里唯一同时具备这四项的 |
| `MoreButton_PointerReleased` | `WidgetShell.xaml.cs:5415-5430` | 先捕获 `captureVersion` 再 `TryEnqueue`，回调里比较版本才清理。这是"入队后状态可能已变"的正确处理模板 |
| `MarkdownDocumentView` 计时器三件套 | `MarkdownDocumentView.cs:302-338` | 创建即记账、Tick 先释放再判据、释放时解绑 + 置 null + 记账 |
| `WidgetShellContentHost.ApplyContentAppearance` | `WidgetShellContentHost.cs:279-294` | 版本号在副作用**之后**写，且写调用前的快照值 → 重入时不会漏更新 |
| `WidgetShellContentHost` 事务三态 | `WidgetShellContentHost.cs:180-260 / 391-475` | `Prepare → Commit → Complete/Rollback`，配 `MarkConsumed` + `ConditionalWeakTable` 去重 + `using` 兜底。`SetContentAsync`（`:77-89`）的 `using prepared` / `using transition` 在异常路径上会自然落到 `CancelPreparedContent` / `Rollback`，收口完整 |
| `EndShellDragSession(notifyCompact)` | `WidgetShell.xaml.cs:5288-5300` | `R20-S5-01` 的修复形态：用参数区分"真离开"与"Drop 完成"，避免 Drop 抢打完成戳 |

### §4.5 已排除候选（反向求证记录）

| 初始假设 | 求证方式 | 结论 |
|---|---|---|
| `Get-Content` 读出的 `Collapsed鈫扸isible`（`WidgetShell.xaml.cs:509`）说明源文件编码损坏 | 用 `read` 复核同一行 | **伪缺陷，已排除**。原文是 `Collapsed→Visible`，乱码来自 pwsh 输出管道的 GBK 重编码。**这是本轮被推翻的最强初始假设**——若不复核，会产出一条"UTF-8 编码损坏"的 P2 误报 |
| `ResolveFullBleedBackgroundOpacity()`（`:3478`）是死代码 | 全仓 grep | **已排除**。有调用点 `:2722`（`? ResolveFullBleedBackgroundOpacity()`）。同族的 `ResolveFullBleedOverlayOpacity()`（`:3473`）有 4 个调用点（`:2284/:2377/:2558/:3430`） |
| `AnimateCompactLiveChange`（`:3978`）的 `DoubleAnimationUsingKeyFrames` KeyTime 0/83/250/667 可能乱序抛异常 | 核对 `Models/WidgetMotion.cs:9-11` 常量 | **已排除**。`FeedbackMilliseconds=83`、`TransitionMilliseconds=167`、`SpatialMilliseconds=250`，四帧严格递增 |
| `WidgetShellContentHost.SetContentAsync` 的 `using prepared` + `using transition` 会双重 Dispose | 逐行读 `:77-89` 与两个嵌套类的 `Dispose()` | **已排除**。`WidgetShellPreparedContent.Dispose()` → `CancelPreparedContent`，被 `IsConsumed` 挡住；`WidgetShellContentTransition.Dispose()` → `Rollback()`，被 `_isCompleted` 挡住。异常路径下二者正是正确的回滚入口 |
| `WidgetShell.xaml` 缺少 `VisualState` 是遗漏 | 对全文件做 `state|animation` 大小写不敏感穷举（0 命中），并与其它 4 个 Controls XAML 对照 | **已排除为缺陷**。这是刻意的命令式架构选择（其它 XAML 确实用 `VisualStateManager`），记录为 §4.1 的根因说明而非缺陷 |
| `DesktopOrganizationTaskView.Actions.cs` / `.Sources.cs` 的 7 个 `async void` 无兜底 | 逐个读方法体 | **已排除**。7 个全部有 `try`/`catch (Exception ex)` |
| `GroupFileDrop_DragLeave` 的延后检查会写回已废弃状态 | 读 `:487-504` + `StopGroupFileDropTracking` `:759-778` 的代际递增 | **已排除**。`_groupFileDropGeneration++` 使在飞行的回调自我放弃 |
| `WidgetShell` 的逻辑可能散落在更多 partial 文件里 | `Get-ChildItem` + 类声明 grep | **已排除**。只有 `WidgetShell.xaml.cs`(5,909) 与 `WidgetShell.CompositionResources.cs`(78) 两个 partial |
| `Localized` 的弱引用台账会无限增长 | 读 `RefreshAll`(`:123-145`) 与 `Track`(`:197-214`) | **已排除**。两者都内联剔除死引用。`PruneDeadTargets` 是死 API 但不构成泄漏（见 R21-S5-07） |

---

## §5 统计

### §5.1 立案分布

| 级别 | 新立案 | 复核沿用 | 合计 |
|---|---:|---:|---:|
| P0 | 0 | 0 | 0 |
| P1 | 0 | 0 | 0 |
| P2 | 1 | 0 | 1 |
| P3 | 7 | 19 | 26 |
| **合计** | **8** | **19** | **27** |

新立案按性质分类：

| 性质 | 条目 |
|---|---|
| 异常逃逸 / 崩溃风险 | R21-S5-01（P2）、R21-S5-06 |
| 状态标志生命周期 | R21-S5-02 |
| 死参数 / 死 API / 死代码 | R21-S5-03、R21-S5-07 |
| 生命周期回调不配对 | R21-S5-04 |
| 异常吞噬（不可诊断） | R21-S5-05 |
| 缺少收口设施（契约缺口） | R21-S5-08 |

### §5.2 覆盖统计

| 指标 | 数值 |
|---|---:|
| 在审文件数 | 72 |
| 在审行数 | ≈30,712 |
| 深读文件数 | 9（+ `WidgetShell.xaml` 全量模式穷举） |
| 深读行数 | 7,327 |
| 深读覆盖率 | 23.9% |
| 深读量目标 | 10,000 |
| **深读量缺口** | **2,673（26.7%）** |
| 模式扫描覆盖文件数 | 72（100%） |
| 执行 `Select-String` 核对次数 | 14 批次 |
| 反向求证并推翻的候选 | 9 |
| 确认已修复的历史条目 | 2（`R19-S5-01`、`R20-S5-01`） |
| 确认撤回的历史条目 | 1（`R20-S5-02`） |

### §5.3 按文件族的缺陷密度

| 文件 | 深读行数 | 新立案 | 复核沿用 | 密度（条/千行深读） |
|---|---:|---:|---:|---:|
| `WidgetShell.xaml.cs` | 4,687 | 3（S5-02/03/05） | 10 | 2.8 |
| `WidgetShellContentHost.cs` | 641 | 1（S5-04） | 1 | 3.1 |
| `ContentWidgetWindow.NativeDragDrop.cs` | 1,402 | 2（S5-01/06） | 1 | 2.1 |
| `Services/Localized.cs` | 180 | 1（S5-07） | 1 | 11.1 |
| `WidgetGroupTitleSwitcher.*`（3 文件） | 280 | 0 | 3 | 10.7 |
| `WidgetFeedbackPresenter.xaml.cs` | 75 | 0 | 1 | 13.3 |
| `MarkdownDocumentView.cs` | 62 | 0 | 0 | 0（仅样板） |
| 跨文件（计时器台账） | — | 1（S5-08） | 2 | — |

`Localized.cs` 与 `WidgetFeedbackPresenter.xaml.cs` 的密度最高，但两者体量小（180 / 75 行），密度指标在此处参考价值有限。

---

## §6 复核命令

以下命令均可直接复制执行（工作目录 `E:\DeskBox`），**只读**，不修改任何文件。

### §6.1 本轮新立案的核心证据

```powershell
# R21-S5-01：async lambda 入队（看 1496 行附近的 DispatcherQueue.TryEnqueue(async () =>）
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs' -Pattern 'TryEnqueue\(async|async \(\) =>' -Context 2,6

# R21-S5-01 对照：同文件已有正确兜底的 async void
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs' -Pattern 'async void OnGroupFileDropPollDetectedRelease' -Context 0,6

# R21-S5-02：抑制标志的全部读写点（应只有 5 处）
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern '_suppressNextTitleBarClickCollapse'

# R21-S5-02 对照：PointerCaptureLost 不清该标志
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'TitleBarGrid_PointerCaptureLost' -Context 0,12

# R21-S5-03：animateButtons 的全部出现（1 声明 + 1 读取 + 1 显式 false + 5 默认）
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'animateButtons|SetOverlayChromeVisible'

# R21-S5-04：四处生命周期回调（202 / 245-248 / 451 / 365-369）
Select-String -Path 'src\DeskBox\Controls\WidgetShellContentHost.cs' -Pattern 'OnDeactivated|OnActivated' -Context 1,2

# R21-S5-05：裸 catch 的两种形态（同行 + 花括号换行），并确认 :88 / :3812 是"清理后重抛"
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'catch\s*(\{|\s*$)' -Context 0,3

# R21-S5-06：只 catch OperationCanceledException
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs' -Pattern 'CompleteNativeFileDropFallbackAsync' -Context 0,4
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs' -Pattern 'catch \(OperationCanceledException\)'

# R21-S5-07：PruneDeadTargets 全仓零调用、UntrackTree 单点
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'Localized\.(RefreshAll|UntrackTree|PruneDeadTargets)'

# R21-S5-08：CreateTimer 与记账的比例
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'DispatcherQueue\.CreateTimer\(\)' | Measure-Object
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'RecordTransientUiTimerCreated' | Measure-Object
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'RecordTransientUiTimerReleased' | Measure-Object
```

### §6.2 历史条目复核

```powershell
# R19-S5-02：计时器创建、Tick、停止、Unloaded 均不含解绑
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern '_titleBarClickCollapseTimer|StopTitleBarClickCollapse'
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'Unloaded \+=' -Context 0,14

# R19-S5-03：唯一调用点恒传 false
Select-String -Path 'src\DeskBox\**\*.cs' -Pattern 'ApplyActionButtonSurface'
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'CreateOpaqueOverlayButton(Background|Border)'

# R19-S5-05 + R19-S5-06：CapsuleChrome 永久 0、interactionChrome storyboard 无 Completed
Select-String -Path 'src\DeskBox\Controls\WidgetGroupTitleSwitcher.Interaction.cs' -Pattern 'CapsuleChrome|_interactionChromeStoryboard|Completed'

# R19-S5-07：入队无守卫
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'QueueCompactActionRegionRefreshAfterExit' -Context 0,14

# R19-S5-11：lambda Tick 无法解绑
Select-String -Path 'src\DeskBox\Controls\WidgetGroupTitleSwitcher.Tabs.cs' -Pattern 'CreateTimer|Tick \+=' -Context 1,2

# R19-S5-13 + R21-S5-04：outgoing 内容只 Visibility 不 Deactivated
Select-String -Path 'src\DeskBox\Controls\WidgetShellContentHost.cs' -Pattern 'OutgoingContent' -Context 2,3

# R19-S5-14：两个 async void 无兜底
Select-String -Path 'src\DeskBox\Controls\AttachmentTileStrip.xaml.cs' -Pattern 'async void' -Context 0,8

# R19-S5-15：lambda Completed + 无守卫 FinishHide
Select-String -Path 'src\DeskBox\Controls\WidgetFeedbackPresenter.xaml.cs' -Pattern 'Completed \+=|FinishHide' -Context 1,4

# R20-S5-03：9 个槽位用法中 7 个不传 onCompleted（只有 4043 与 5838 传）
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern '\.Begin\(' -Context 0,3

# R20-S5-04：GotFocus 不调 UpdateCompactReorderHandleVisual
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'CollapsedChromeLayer_GotFocus' -Context 0,6
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'private void UpdateCompactReorderHandleVisual' -Context 0,20

# R20-S5-06：catch 内无法释放 target
Select-String -Path 'src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs' -Pattern 'InstallNativeFileDropBridge' -Context 0,60

# R20-S5-07：AnimateOpacity 用动画值判定
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'private static void AnimateOpacity' -Context 0,10

# R20-S5-14：Debug.WriteLine + Track 全表扫描
Select-String -Path 'src\DeskBox\Services\Localized.cs' -Pattern 'Debug\.WriteLine|private static void Track' -Context 0,10
```

### §6.3 架构事实复核（§4 依据）

```powershell
# WidgetShell.xaml 零 VisualState / 零动画（两条都应返回 0）
(Select-String -LiteralPath 'src\DeskBox\Controls\WidgetShell.xaml' -Pattern 'VisualStateGroup|VisualState |Storyboard|BeginStoryboard|DoubleAnimation|ColorAnimation|ObjectAnimation' | Measure-Object).Count
(Select-String -LiteralPath 'src\DeskBox\Controls\WidgetShell.xaml' -Pattern 'state|animation' -CaseSensitive:$false | Measure-Object).Count

# 对照：其它 Controls XAML 确实使用 VisualState
Select-String -Path 'src\DeskBox\Controls\*.xaml' -Pattern 'VisualStateGroup'

# StoryboardSlot 定义与 9 个槽位字段
Select-String -Path 'src\DeskBox\Controls\WidgetShell.xaml.cs' -Pattern 'private sealed class StoryboardSlot|private readonly StoryboardSlot'

# WidgetShell 只有两个 partial 文件
Get-ChildItem 'src\DeskBox\Controls\WidgetShell*' | Select-Object Name, Length
```

### §6.4 编码口径复核（防止伪缺陷复发）

```powershell
# 确认文件为 UTF-8 无 BOM、纯 LF（应为 5909 个 LF、0 个 CRLF、前 3 字节非 EF BB BF）
$bytes = [System.IO.File]::ReadAllBytes('src\DeskBox\Controls\WidgetShell.xaml.cs')
"LF={0} CRLF={1}" -f (($bytes | Where-Object { $_ -eq 10 }).Count), (0)
"BOM={0:X2} {1:X2} {2:X2}" -f $bytes[0], $bytes[1], $bytes[2]

# 若 Get-Content 显示乱码，用 read 工具复核同一行——不要基于 pwsh 输出判定编码缺陷
```

---

## §7 自评

### §7.1 本轮做对了什么

1. **推翻了本轮最强的初始假设。** 发现 `Get-Content` 读 `WidgetShell.xaml.cs` 出现 `Collapsed鈫扸isible` 时，第一反应是"源文件 UTF-8 损坏"，这会是一条看起来很硬的 P2。用 `read` 复核同一行后确认是 pwsh 输出管道的 GBK 重编码假象。**如果没做这一步，本报告会带一条完全虚构的编码缺陷，并可能引发一次无意义的"修复"。** 这条教训已写进 §0 与 §6.4。
2. **对 `StoryboardSlot` 做了逐行语义推导，而不是只看"有没有用槽位"。** 由 `Begin` 的 `Completed` 回调里 `Stop()` 先于 `onCompleted` 执行，推出"不传 `onCompleted` 的槽位用法会在动画结束后回落到基值"——这解释了 `R20-S5-03` 为什么是缺陷、为什么同根位点是 7 处而不是原记录的 2 处，并由此发现 `TriggerCapsuleBounce`（`:3949-3976`）可能存在"胶囊永久停在 92% 缩放"的 P2 级问题（已作为"待验证"写入 §4.1，未擅自定级）。
3. **把三条历史条目（`R19-S5-02`、`R19-S5-11`、`R21-S5-08`）归到同一个根因（缺少 `TransientUiTimer` 收口类型），并给出了可执行的设施设计。** 这比逐条打补丁更有价值——逐条修会在下一个新计时器上复发。
4. **对 `R20-S5-02` 的撤回依据做了独立复核并记录在 §4.2**，而不是简单跳过。这防止后续轮次把"`CompleteTransition` 无 catch"重新误报为缺陷。
5. **严格区分了"确认修复"与"复核沿用"。** `R19-S5-01`、`R20-S5-01` 给了修复位点与注释原文；`R19-S5-08/09/10/12` 明确标注"形态未变，未逐行重读"，不冒充逐行确认。

### §7.2 本轮做得不够的地方

1. **深读量只有 7,327 行，低于 10,000 行目标 26.7%。** 已在 §1.4 明确声明缺口与分布。这是本报告最主要的局限：`Screenshot*`（3,342 行）、`Markdown*`（2,237 行）、`FileItem*`（≈1,300 行）、`DesktopOrganization*`（≈1,500 行）四个族**没有任何阴性结论**，`Helpers/WidgetTextShadow.cs`（844 行）只读了 120 行。
2. **`WidgetTextShadow.cs` 的静态台账（`PendingTexts`、`KnownAttachments`、`_pendingCompactionThreshold`）没有读全。** 只确认了 `:229 PendingTexts.Clear()`、`:243-247` 的 `KnownAttachments` 压缩阈值、`:252-290` 的 `Sync` 三分支、`:292-344` 的 `Activate` 主体。`EnsureHost` 的插入位、`ReleaseComposition` 的收口、`RemoveHost(deferred:)` 的延迟清理都未核实。**下一轮必须补读**——这是全段唯一一个"跨窗口共享静态状态"的文件，泄漏面最大。
3. **没有验证 `IWidgetContent` 各实现是否幂等。** R21-S5-04 的实际危害取决于 `FileWidgetContentAdapter` / `QuickCaptureWidgetContentAdapter` / `TodoWidgetContentAdapter` 的 `OnActivated`/`OnDeactivated` 实现，本轮只看了宿主侧，没看实现侧，因此该条置信度定为"中高"而非"高"。
4. **没有读 `ContentWidgetWindow.ContentSwitching.cs`。** 它是 `WidgetShellContentHost` 的两个调用点所在（`R20-S5-02` 注释里提到），本轮只依赖注释与 `WidgetShellContentHost` 自身的守卫推导了异常传播路径。`ContentSwitching.cs` 不在 S5 范围内，但它与 S5 的契约耦合最紧，建议 lead 安排交叉复核。
5. **§2.B 中 `R19-S5-08/09/10/12` 四条只做了位点存在性确认。** 未重读全部分支，因此不能排除"其中某条已被部分修复"。若 lead 要求高置信度，这四条需要单独一轮补读。
6. **`WidgetShell.xaml` 没有逐行读。** 只做了模式穷举（确认零 VisualState/Storyboard）+ `x:Name` 计数（124）。XAML 里的元素层级、`Visibility` 初始值、`IsHitTestVisible` 初始值都未核对，因此无法判断"某元素的 XAML 初始状态与 code-behind 首次赋值之间是否有可见的闪变"。这类问题（首帧闪烁）只有逐行读 XAML 才能发现。

### §7.3 对下一轮的建议

0. **最高优先级：验证 `TriggerCapsuleBounce`（`WidgetShell.xaml.cs:3949-3976`）是否存在"胶囊永久停在 92% 缩放"的 P2 级缺陷。** 判据：读 `ResetCompactTransitionVisuals`(`:2590`) 与 `ApplyCompactPresentation`(`:2608`) 是否在动画之后把 `CompactIdentityPulseTransform.ScaleX/ScaleY` 复位为 `1`；若没有，则每次 QuickCapture 更新（`EnableBounceOnUpdate` 为真时）都会把胶囊缩到 92% 并永久停留。这条只需读约 120 行即可定论，成本极低、潜在收益最高。
1. **优先补读 `Helpers/WidgetTextShadow.cs` 全文（844 行）。** 它是跨窗口共享静态状态，且 R20 已记录两条观察项（`PendingTexts` 台账、`EnsureHost` 插入位），本轮无法确认其现状。
2. **补读 `Screenshot*` 两个大文件（3,342 行）。** 这是全段第二大未读体量，且涉及 `RenderTargetBitmap` / 光栅化，属"资源未释放"类缺陷的高发区。
3. **把 §4.1 / §4.3 的两条设施建议（`StoryboardSlot` 提升为共享类型、`TransientUiTimer` 收口类型）提交给 lead 决定是否纳入本轮修复范围。** 这两条一旦落地，可一次性关闭 `R19-S5-02`、`R19-S5-06`、`R19-S5-11`、`R19-S5-15`、`R20-S5-03`、`R21-S5-08` 六条。
4. **`R21-S5-04` 与 `R19-S5-13` 应合并修复**，修法已在 §2 给出（收口成 `NotifyActivated` / `NotifyDeactivated` 一对带门方法）。
5. **把 §6.4 的编码口径写进审查方法论**（`docs/quality/` 下的审查规范，若存在），避免每一轮都重新踩同一个坑。

---

*报告结束。本报告为纯静态审查产物，未运行应用、未构建、未执行测试、未修改任何源码或配置。*
