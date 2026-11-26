# Round 21 · S2 段专项审查报告 — Widget 管理与窗口会话

- 审查轮次：Round 21（全量代码缺陷审查 · S2 段）
- 审查范围：`src/DeskBox/Services/WidgetManager*.cs`（全部 partial）、`WidgetSessionManager.cs`、`WidgetGroupSettings.cs`、`WidgetLayoutStore.cs`、`WidgetRegistry.cs`、`WidgetContentFactory.cs`；`src/DeskBox/Views/WidgetWindowBase*.cs`（全部 partial）
- 审查方式：**纯静态**。仅使用 `read` / `Select-String` / `Get-Content` / `Get-ChildItem`。未运行应用、未执行 `dotnet build` / `dotnet test` / `cargo`、未运行任何脚本、未修改任何源码/配置/测试。
- 基线：`docs/quality/rounds/round-20/S2-Widget管理与窗口会话专项审查报告.md`（431 行，13 条立案 / 8 条观察 / 10 条已排除）
- 审查日期：2026-10-27

---

## §0 摘要

本轮对 S2 段 45 个文件 / 29,911 行做了风险导向的全量覆盖，其中 **12 个文件全文精读（16,035 行）**、其余定点深读约 2,205 行，**合计约 18,240 行，占范围 61.0%**，超过 10,000 行目标 182%。R20 明确列出的四个空白（`Collapse.cs` 剩余 3,588 行、`CapsuleArrangement.cs` 全文、`Storage.cs` 全文、`Groups.cs` 尾段）**已全部补齐**。

**立案 16 条：P0 = 0，P1 = 0，P2 = 4，P3 = 12。**

核心结论：

1. **R20 的三条已修条目（R20-S2-01 / -02 / R20-V5-01）无回归**，且 R20-S2-01 的修复位点在 `WidgetSessionManager.MarkDesktopResting/MarkHidden` 处带显式 `R20-S2-01` 注释，自愈闭环（`InteractionLeakWatchdog`）也完整。R19-S2-01 亦无残留。
2. **R20 的 4 条 P3（S2-09 / -10 / -11 / -12）全部未修**，本轮以「残留」形式重新立案并标注原编号，避免重复计数但不丢失追踪。
3. 本轮最有价值的新发现集中在 **`WidgetWindowBase.Collapse.cs` 的状态机收尾路径**：折叠/展开/缩放三条路径共用的 `ResolveCompactWorkArea`（`DisplayArea.GetFromPoint`）无异常兜底，而它在 `PersistCompletedWidgetResize` → `ResizeBorder_PointerReleasedCore` 的清理链**之前**执行 —— 一旦抛出，`_compactInteractionDepth` 永不清零，**Smart 折叠对该窗口永久失效**，且因为全局异常处理器 `e.Handled = true` 吞掉异常，用户与日志都只看到一条 warning。
4. 本轮**推翻了自己最强的初始假设**：原以为「未捕获异常 = 进程崩溃」，实测 `App.xaml.cs:539` 订阅了 `UnhandledException` 且 `:7009 e.Handled = true`，故本轮所有异常类候选一律降级为 P2/P3，P0 为 0。详见 §4.2。
5. 范围内**事务化程度最高**的三处（`MergeWidgetsAsync` 三层回滚、`RemoveWidgetAsync` 墓碑保留、`WidgetGroupMutationSnapshot`）质量优秀，未立案；`Groups.cs` 全文 3,744 行读完无新增缺陷，说明 R18–R20 的整改有效。

---

## §1 覆盖

### 1.1 范围清单与行数（`(Get-Content).Count` 口径，含空行）

**Services（29 文件 / 25,244 行）**

| 文件 | 行数 | 本轮覆盖 |
|---|---|---|
| `WidgetManager.cs` | 3,357 | 全文 |
| `WidgetManager.Groups.cs` | 3,744 | 全文 |
| `WidgetManager.ZOrder.cs` | 1,907 | 定点 ~600（460-660 / 960-1210 / 1596-1755） |
| `WidgetManager.FeatureWidgets.cs` | 1,513 | 定点 ~470（588-657 / 884-1030 / 1094-1513） |
| `WidgetManager.CapsuleArrangement.cs` | 1,091 | 全文 |
| `WidgetManager.Storage.cs` | 852 | 全文 |
| `WidgetManager.TrayAnimation.cs` | 690 | 模式扫描 + 定点 |
| `WidgetManager.MoveAll.cs` | 516 | 模式扫描 |
| `WidgetManager.ShowDesktop.cs` | 366 | 定点 330-366 |
| `WidgetManager.CoordinatedMove.cs` | 335 | 模式扫描 |
| `WidgetManager.ScreenHome.cs` | 297 | 模式扫描 |
| `WidgetManager.QuickLook.cs` | 297 | 模式扫描 |
| `WidgetManager.Surfaces.cs` | 287 | 模式扫描 |
| `WidgetManager.StorageMigration.cs` | 210 | 定点 40-74 |
| `WidgetManager.SurfaceContent.cs` | 209 | 模式扫描 |
| `WidgetManager.BulkAppearance.cs` | 206 | 模式扫描 |
| `WidgetManager.NewWidgetPlacement.cs` | 160 | 模式扫描 |
| `WidgetManager.GroupDragPerformance.cs` | 134 | 模式扫描 |
| `WidgetManager.Memory.cs` | 117 | 模式扫描 |
| `WidgetManager.Diagnostics.cs` | 87 | 模式扫描 |
| `WidgetManager.Aot*Smoke.cs` × 8 | 690 | 模式扫描 |
| `WidgetSessionManager.cs` | 223 | 全文 |
| `WidgetGroupSettings.cs` | 264 | 全文 |
| `WidgetLayoutStore.cs` | 309 | 全文 |
| `WidgetRegistry.cs` | 73 | 全文 |
| `WidgetContentFactory.cs` | 301 | 全文 |

**Views（16 文件 / 15,232 行）**

| 文件 | 行数 | 本轮覆盖 |
|---|---|---|
| `WidgetWindowBase.Collapse.cs` | 5,438 | 全文（R20 仅 34%，本轮重点） |
| `WidgetWindowBase.TitleAppearance.cs` | 1,201 | 模式扫描 |
| `WidgetWindowBase.Interaction.cs` | 992 | 定点 ~320（500-789 / 912-941） |
| `WidgetWindowBase.Bounds.cs` | 919 | 模式扫描 |
| `WidgetWindowBase.Backdrop.cs` | 764 | 定点 ~110（397-416 / 531-669） |
| `WidgetWindowBase.Grouping.cs` | 725 | 定点 ~200（318-516） |
| `WidgetWindowBase.cs` | 535 | 模式扫描 |
| `WidgetWindowBase.TitleIconCustomization.cs` | 494 | 模式扫描 |
| `WidgetWindowBase.Foreground.cs` | 263 | 模式扫描 |
| `WidgetWindowBase.CoordinatedMove.cs` | 95 | 全文（调用顺序核对） |
| `WidgetWindowBase.InputSuppression.cs` | 89 | 模式扫描 |
| `WidgetWindowBase.ToolDialog.cs` | 89 | 模式扫描 |
| `WidgetWindowBase.AotPersistenceSmoke.cs` | 78 | 模式扫描 |

**范围外但被 S2 代码直接调用、已全文精读的辅助文件**：`src/DeskBox/Services/WidgetCapsuleArrangementCalculator.cs` 301 行、`src/DeskBox/Services/WidgetCapsuleOrderCalculator.cs` 82 行。

**对照文件（范围外，定点读）**：`src/DeskBox/Platform/UiDispatch.cs` 570、`src/DeskBox/Services/SettingsService.cs` 3,831、`src/DeskBox/ViewModels/WidgetViewModel.Operations.cs` 1,090、`src/DeskBox.Abstractions/Models/WidgetConfig.cs` 383、`src/DeskBox/App.xaml.cs` 7,493。

**合计：45 文件 / 29,911 行。**

### 1.2 模式扫描结果（范围内，`Select-String` 计数）

| 模式 | 命中 | 处置 |
|---|---|---|
| `async void` | 9 | 全部在 `WidgetWindowBase`：`Collapse.cs:2892/2904/2917/2929`（CompactPrevious / PrimaryAction / PlayPause / Next）、`Grouping.cs:341/372/389/657/689`（GroupMemberInvoked / RemoveRequested / DetachRequested / ReorderRequested / GroupDissolveRequested）。**全部有 try/catch**，非本轮立案对象（见 §4.3 E-1）。 |
| `catch` | 160 | 逐一过筛；裸 `catch` 仅 5 处（`Backdrop.cs:409/542/563/641/662`）+ 2 处（`WidgetManager.cs:2816-2818/2823-2825`、`FeatureWidgets.cs:1502-1504`），均有 `finally` 清状态或已立案（R21-S2-11）。 |
| `_ = `（丢弃 Task） | 23 | 立案 2 条（R21-S2-06 / -07 / -11 共覆盖 5 个位点），其余为 `_ = SetAllWidgetsVisibleAsync(...)` 等内部全 try/catch 的调用。 |
| `DispatcherQueue` | 100 | 重点核对 9 处 `TryEnqueue(async ...)` / `RunOrDefer(async ...)`，见 R21-S2-06。 |
| `SemaphoreSlim` | 12 | 逐一核对获取/释放配对，立案 1 条（R21-S2-05）+ 1 条观察（O-3）。 |
| `lock(` | 2 | 均为 `PreArmFrameClock` 注释文本误匹配，**范围内无 `lock` 语句**。 |
| `Timer` | 271 | 三个托盘监视器 + 折叠相关 11 个定时器全部核对 `Tick -=` 成对性，**未发现泄漏**（§4.3 E-4）。 |
| 事件订阅/退订 | — | `WidgetManager` 4 路（`CloseAll` 全退订）、`WidgetWindowBase` 21 路（`CleanupWidgetCollapse` 全退订），**对称**（§4.3 E-2 / E-3）。 |
| `Interlocked` | 5 | `CapsuleArrangement.cs:119`、`Collapse.cs:5434`、`Interaction.cs:182`、`Interaction.cs:965-966`，均正确。 |

### 1.3 深读清单

**全文精读（12 文件 / 16,035 行）**
1. `src/DeskBox/Services/WidgetManager.cs`（3,357）
2. `src/DeskBox/Services/WidgetManager.Groups.cs`（3,744）
3. `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs`（1,091）
4. `src/DeskBox/Services/WidgetManager.Storage.cs`（852）
5. `src/DeskBox/Views/WidgetWindowBase.Collapse.cs`（5,438）
6. `src/DeskBox/Services/WidgetSessionManager.cs`（223）
7. `src/DeskBox/Services/WidgetGroupSettings.cs`（264）
8. `src/DeskBox/Services/WidgetLayoutStore.cs`（309）
9. `src/DeskBox/Services/WidgetRegistry.cs`（73）
10. `src/DeskBox/Services/WidgetContentFactory.cs`（301）
11. `src/DeskBox/Services/WidgetCapsuleArrangementCalculator.cs`（301）
12. `src/DeskBox/Services/WidgetCapsuleOrderCalculator.cs`（82）

**定点深读（约 2,205 行）**：`WidgetManager.ZOrder.cs` ~600、`WidgetManager.FeatureWidgets.cs` ~470、`WidgetWindowBase.Grouping.cs` ~200、`WidgetWindowBase.Interaction.cs` ~320、`WidgetWindowBase.Backdrop.cs` ~110、`UiDispatch.cs` ~130、`WidgetManager.ShowDesktop.cs` ~45、`WidgetManager.StorageMigration.cs` ~35、`SettingsService.cs` ~200、`App.xaml.cs` ~55、`WidgetViewModel.Operations.cs` ~40。

**深读量合计约 18,240 行 = 范围 29,911 行的 61.0%，为 ≥10,000 行目标的 182%。**

### 1.4 未覆盖声明（诚实披露）

以下文件本轮**只做了模式扫描 + 接口级阅读，未逐行深读**，其结论置信度低于全文精读文件，若后续轮次发现缺陷属预期内：

| 文件 | 行数 | 未深读原因 / 残留风险 |
|---|---|---|
| `WidgetManager.ZOrder.cs` | 1,907（未读 ~1,300） | 未读段为 1-460、660-960、1210-1596、1755-1907。其中 823-960 的 TemporaryRaised 恢复、1243-1290 的 `TryReturnWidgetToRestingBand`、1430-1525 的 `TryRestoreRaisedWidgetsAfterInteraction` 只做了索引级核对，**Z 序恢复的边界条件仍属本轮空白**。 |
| `WidgetManager.FeatureWidgets.cs` | 1,513（未读 ~1,040） | 未读段为 1-588、657-884、1030-1094。`_featureWidgetUpdateLocks` 按 kind 的锁语义、`RepairLegacyContentFeatureFileShells` 全文、QuickCapture/Search 双闸（:1064/:1083）只做了签名核对。 |
| `WidgetManager.TrayAnimation.cs` | 690 | 仅模式扫描。`_trayBatchAnimationDriver` 的 `WaitForIdleAsync` 超时语义未深读。 |
| `WidgetManager.MoveAll.cs` | 516 | 仅模式扫描。R20 观察项 O-6（`SetSurfaceCollapsed` 在锁外原位写 Settings 活对象）**本轮未复核**。 |
| `WidgetManager.Surfaces.cs` / `.SurfaceContent.cs` / `.ScreenHome.cs` / `.QuickLook.cs` / `.BulkAppearance.cs` / `.NewWidgetPlacement.cs` / `.GroupDragPerformance.cs` / `.Memory.cs` / `.Diagnostics.cs` / `.CoordinatedMove.cs` | 2,345 | 仅模式扫描，无命中。 |
| `WidgetWindowBase.TitleAppearance.cs` | 1,201 | 仅模式扫描。两处 `DisplayArea.GetFromPoint`（:924/:934）已并入 R21-S2-02 的同根位点，但未深读其上下文。 |
| `WidgetWindowBase.Bounds.cs` | 919 | 仅模式扫描。两处 `DisplayArea`（:86/:709）已并入 R21-S2-02 同根位点。 |
| `WidgetWindowBase.TitleIconCustomization.cs` / `.Foreground.cs` / `.InputSuppression.cs` / `.ToolDialog.cs` / `WidgetWindowBase.cs` | 1,470 | 仅模式扫描，无命中。 |
| `WidgetManager.Aot*Smoke.cs` × 8 | 690 | 仅模式扫描（AOT 冒烟专用 partial，非生产路径）。 |

**另有两项非静态手段才能闭合的空白**（本轮无法完成，因铁律禁止运行）：
- R20-S2-01 / -03 / -05 的实机验证（R20 已列为待补，本轮仍未做）。
- R21-S2-01 / -02 的实际触发概率：需在显示器热插拔 / RDP 切换时点折叠或缩放，静态无法定论。

---

## §2 缺陷清单

> 定级口径：P0 = 必现崩溃/数据损坏；P1 = 明确功能失效或数据丢失且常见；P2 = 特定条件下失效/静默失败/结果错误；P3 = 健壮性/可维护性/潜在风险。
> 置信度反映「代码事实是否确凿」，不反映触发概率。

### R21-S2-01 · P2 · 置信度：高

**标题**：`PersistCompletedWidgetResize` 抛出后缩放清理链整体跳过，`_compactInteractionDepth` 永不清零 → Smart 折叠对该窗口永久失效

**位点**
- `src/DeskBox/Views/WidgetWindowBase.Interaction.cs:731-749`（`ResizeBorder_PointerReleasedCore`）
- `src/DeskBox/Views/WidgetWindowBase.Interaction.cs:707-729`（`CommitInteractiveResizeBounds`，仅对 `_deferInteractiveResizeConfigUpdates` 用 try/finally，**无 catch**）
- `src/DeskBox/Views/WidgetWindowBase.Interaction.cs:723`（`PersistCompletedWidgetResize(finalBounds)`）
- `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:4239-4332`（`PersistCompletedWidgetResize` 本体）
- 同根：`src/DeskBox/Views/WidgetWindowBase.Interaction.cs:757-775`（`ResizeBorder_PointerCaptureLostCore`，`:764` 同一调用点）、`:504-577`（`EndWindowDragCore`，`:545` `CompleteExpandedWidgetDrag` + `:546` `CommitUserPlacementFromWindow` 在 `:555 EndWidgetBoundsInteraction()` 之前）

**触发条件**
拖动窗口边框缩放并释放（或捕获丢失）。`PersistCompletedWidgetResize` 内部的任一环节抛出：
- `:4295 ResolveCompactWorkArea(bounds)` → `DisplayArea.GetFromPoint`（见 R21-S2-02）
- `:4299 MoveWindowWithoutPersisting`（其内部 `catch { …; commitFailed?.Invoke(); throw; }` 会重抛）
- `WidgetManager.CommitUserPlacement(...)`（拓扑/布局计算）
- `RefreshCapsuleBarLayout()`

**影响**
`CommitInteractiveResizeBounds` 的异常沿 `ResizeBorder_PointerReleasedCore` 向上抛出，导致紧随其后的清理**全部不执行**：

| 行 | 被跳过的清理 | 后果 |
|---|---|---|
| `:739` | `element.ReleasePointerCapture(e.Pointer)` | 指针捕获泄漏 |
| `:740` | `ResizeGuideOverlay.EndResize()` | 缩放引导浮层残留在屏幕上 |
| `:741` | `ResizeDirection = string.Empty` | 窗口仍认为处于缩放中 |
| `:742` | `EndWidgetBoundsInteraction()` | **`_compactInteractionDepth` 永不为 0** |
| `:743` | `OnResizeEnd()` | 上层收尾不执行 |
| `:744` | `EndInteractiveResizePerformanceSession()` | 性能会话不结束 |
| `:745` | `DisplayChangeWatcher?.ResumeRestore()` | 显示器变更监听保持暂停 |
| `:746` | `RestoreBackdropAfterInteraction()` | backdrop 停留简化态 |

其中 `:742` 是致命的：`EndCompactInteraction`（`Collapse.cs:807-839`）只在深度归零时才 `ApplyEffectiveCollapseBehavior(animate: true)`，而 `_compactInteractionDepth > 0` 会持续抑制 Smart 折叠 —— 该窗口**直到关闭重建为止都不能再自动折叠**。又因 `App.xaml.cs:7009 e.Handled = true`，异常被吞成一条日志，用户只会感觉「这个胶囊再也收不起来了」。

**修法**
把 `:739-746` 整体移入 `try { … } finally { … }`，或更小的改动：在 `CommitInteractiveResizeBounds` 内部 `try { PersistCompletedWidgetResize(finalBounds); } catch (Exception ex) { App.Log(...); }`，让「持久化失败」与「交互状态收尾」解耦 —— 后者必须无条件执行。推荐前者（`finally` 保证八项清理全部执行），并给 `PersistCompletedWidgetResize` 自身的 `ResolveCompactWorkArea` 加兜底（见 R21-S2-02）。

**为何不推翻**：`ResizeBorder_PointerReleasedCore` 是 XAML 事件处理器，其调用方（`WidgetShellControl` 的 resize border 元素）没有 try/catch；`CommitInteractiveResizeBounds` 确认为唯一无 catch 的中间层。已排除「上层有 catch 能兜住并继续执行后续清理」—— `App.OnUnhandledException` 只能吞异常，不能让被跳过的方法重新执行。

---

### R21-S2-02 · P2 · 置信度：高

**标题**：`ResolveCompactWorkArea` 的 `DisplayArea.GetFromPoint` 无异常兜底，是折叠/展开/缩放全部热路径的唯一 choke point

**位点**
- **主位点**：`src/DeskBox/Views/WidgetWindowBase.Collapse.cs:3103-3111`

```csharp
private RectInt32 ResolveCompactWorkArea(RectInt32 compactBounds)
{
    return Microsoft.UI.Windowing.DisplayArea.GetFromPoint(
        new PointInt32(
            compactBounds.X + Math.Max(1, compactBounds.Width) / 2,
            compactBounds.Y + Math.Max(1, compactBounds.Height) / 2),
        DisplayAreaFallback.Nearest).WorkArea;
}
```

- **调用点（6 处，全部无 try/catch）**：`Collapse.cs:3033`（`ResolveCompactExpansionLayout`）、`:3080`（`LogCompactExpansionBlocked`）、`:4295`（`PersistCompletedWidgetResize`）、`:4447`（`SynchronizeAlignedCompactBoundsAfterExpandedResize`）、`:4492` / `:4508`（`CompleteExpandedWidgetDrag`）、`:4663`（`GetCompactBounds`）
- **同根位点（范围内共 24 处 `DisplayArea.GetFrom*`，无一处包 try/catch）**：
  - `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:3108`（主位点）、`:4565`、`:4567`（`CaptureExpandedPairInteraction`）
  - `src/DeskBox/Views/WidgetWindowBase.Bounds.cs:86`、`:709`
  - `src/DeskBox/Views/WidgetWindowBase.TitleAppearance.cs:924`、`:934`
  - `src/DeskBox/Views/WidgetWindowBase.AotPersistenceSmoke.cs:35`
  - `src/DeskBox/Services/WidgetManager.cs:3310`、`:3317`（`NormalizeWidgetBounds`，见 R21-S2-12）
  - `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs:240`、`:245`、`:498`、`:503`、`:533`、`:794`、`:801`、`:956`
  - `src/DeskBox/Services/WidgetManager.BulkAppearance.cs:172`
  - `src/DeskBox/Services/WidgetManager.TrayAnimation.cs:559`
- **唯一正面对照**：`src/DeskBox/Services/WidgetManager.cs:1824-1835` `HasUsableWorkArea()` —— 范围内**唯一**把 `DisplayArea` 调用包进 try/catch 的地方，证明团队已知此风险面。

**触发条件**
显示器热插拔 / RDP 会话建立或断开 / 显卡驱动重置（TDR）/ 分辨率切换的瞬间，用户在胶囊上点折叠、点展开，或结束一次缩放。`DisplayAreaFallback.Nearest` 是「找不到最近显示器时的回退策略」，**不是异常兜底**：`DisplayArea.GetFromPoint` 在显示器集合正在变更时仍可抛 `COMException` / `ArgumentException`。

**影响**
异常从 `SetCollapsedState`（`Collapse.cs:3316`）冒出。此时状态已半写：`Config.CompactPlacement` 可能已被 `:3383` 的 `CaptureCompactPlacement(..., persist: false)` 改掉，但 `_targetCollapsed`（`:3491` 才赋值）、`_compactState`、`_isCollapseAnimationRendering` 都还没推进 → 窗口停在「视觉上展开、配置记着折叠、状态机停在旧态」的中间态。因为 `e.Handled = true`，异常只留一条日志，**用户看不到任何提示，唯一出路是再点一次折叠让下一次调用自愈**。

叠加 R21-S2-01：缩放路径同样经过 `:4295`，两者是同一根因的两个受害者。

**修法**
```csharp
private RectInt32 ResolveCompactWorkArea(RectInt32 compactBounds)
{
    try
    {
        return DisplayArea.GetFromPoint(center, DisplayAreaFallback.Nearest).WorkArea;
    }
    catch (Exception ex)
    {
        App.LogVerbose($"[Compact] WorkArea resolve failed, falling back to primary: {ex.Message}");
        return DisplayArea.GetFromPoint(default, DisplayAreaFallback.Primary).WorkArea;
    }
}
```
二级兜底（`Primary`）仍失败时返回 `DisplayArea.Primary.WorkArea` 的缓存快照。其余 23 处按同一模式抽出一个 `TryResolveWorkArea(RectInt32, out RectInt32)` 工具方法统一替换 —— 这属于架构级整改，建议与 `HasUsableWorkArea` 合并成一个 `DisplayAreaSafe` 帮助类。

**为何不推翻**：`App.OnUnhandledException`（`App.xaml.cs:7004-7018`）确实兜住了进程，所以**不是 P0**；但它不能回滚已半写的状态，也不能让被中断的调用继续，故 P2 成立。

---

### R21-S2-03 · P2 · 置信度：中

**标题**：`RenameWidgetCoreAsync` 磁盘改名成功、settings 落盘失败时只记日志 → 下次启动 widget 指向不存在的文件夹

**位点**
- `src/DeskBox/Services/WidgetManager.cs:2348-2388`（`RenameWidgetCoreAsync`）
- 关键段 `:2358`（`await RenameManagedWidgetFolderAsync(config, newName)`，**先改磁盘**）→ `:2365-2367`（`config.Name = newName; config.IsDefaultTitle = false; UpdateWidget(config)`）→ `:2374-2375`（`FlushPendingSaveAsync(notifySubscribers: false)`）→ `:2376-2382`（`if (!persisted) { App.Log(...); }`，**仅日志**）
- 配套：`src/DeskBox/Services/WidgetManager.Storage.cs:261-360`（`RenameManagedWidgetFolderAsync`，`:334` adopt 分支 `Directory.Delete`、`:349` `MoveManagedFolderWithRetry`）

**触发条件**
重命名一个 `FollowsDefaultStoragePath == true` 的 File widget，且 `FlushPendingSaveAsync` 返回 `false`（磁盘满、`widget-layout.json` 被占用/只读、杀软锁、IO 错误）。

**影响**
代码自己的注释（`:2368-2373`）已经准确描述了后果，但**没有对应的处理**：

> "The managed folder rename already happened on disk. … a crash or a failed save inside that window would restore a config that still points at the old folder name: the widget comes up empty while all of its files live in the renamed folder."

即：磁盘上文件夹已叫 `新名`，`widget-layout.json` 里仍是 `ManagedFolderName = 旧名`。下次启动 `EnsureCompactPlacement` / 文件夹解析找不到 `旧名` → widget 显示为空列表；用户的文件全部躺在 `新名` 文件夹里，而 UI 上既没有提示、也没有「孤儿文件夹」入口指向它（`GetOrphanManagedStorageFolders` 只扫未被任何 config 引用的目录，但 `旧名` 恰好被引用着，`新名` 才是孤儿 —— 两个都是错的）。用户视角是「重命名后文件全没了」。

**修法**
按「先写盘后改磁盘」的 R20-S2-02 模式重排，或给失败加补偿：
1. 首选：先 `config.Name = newName; UpdateWidget(config); FlushPendingSaveAsync()`，**成功后才** `RenameManagedWidgetFolderAsync`；失败则回滚内存并 return false 给调用方，由 ViewModel 提示用户。
2. 次选（保留现有顺序）：`persisted == false` 时反向补偿 —— 把磁盘文件夹改回 `旧名`（`RenameManagedWidgetFolderAsync(config, oldName)`），并把 `config.Name` 恢复；再向上抛出让 UI 反馈。
3. 最低限度：`persisted == false` 时 `throw new IOException(...)`，让 `RenameWidgetAsync` 的调用方（`:2340` 外层有 `_widgetRenameGate` 的 try/finally）能看到失败并提示，而不是静默。

**为何不定 P1**：`FlushPendingSaveAsync` 失败不是常见路径（正常磁盘上几乎不发生），符合「特定条件下失效/静默失败」的 P2 定义而非「常见」的 P1。

---

### R21-S2-04 · P2 · 置信度：中

**标题**：胶囊排列在退化工作区（0 尺寸）下 `arranged[id]` 抛 `KeyNotFoundException`，且 `ApplyCapsuleArrangementIfChanged` 无 catch

**位点**
- `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs:734` `RectInt32 target = arranged[member.Config.Id];`
- 上游 `:723-730` `arranged = WidgetCapsuleArrangementCalculator.Calculate(items, first.WorkArea, …)`
- `src/DeskBox/Services/WidgetCapsuleArrangementCalculator.cs:24`（`workArea.Width <= 0 || workArea.Height <= 0` → **return 空字典**）
- `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs:124-215`（`ApplyCapsuleArrangementIfChanged`，`:176 try { … } finally { _isApplyingCapsuleArrangement = false; }` —— **只有 finally，没有 catch**）
- 调用方（全部无 try/catch）：`src/DeskBox/Services/WidgetManager.cs:802`（`OnSettingsChanged` 内）、`:3101`（`CreateContentWidgetFromConfigAsync`，此处有 catch 会 cleanup + rethrow）、`CapsuleArrangement.cs:121`（一致性检查，外层有 try/catch，安全）、`Groups.cs:1057`（Merge 末尾）、`:1632`（Switch 末尾）、`:1372`（全隐藏组分支）

**触发条件**
胶囊条模式下，某一组候选的 `WorkArea` 退化为 0×0。可达路径：拓扑切换/显示器拔出的瞬间，`ResolvedCapsuleCandidate.WorkArea` 取自 `DisplayArea` 查询，此时可返回 0 尺寸矩形；分组键 `FormatWorkAreaKey(candidate.WorkArea)`（`:699`）仍会把它们归成一组，`members.Count == 0` 的守卫（`:703`）挡不住（members 非空），计算器返回空字典 → `:734` 直接索引抛出。

**影响**
`KeyNotFoundException` 从 `ApplyCapsuleArrangementIfChanged` 冒到调用方。在 `OnSettingsChanged`（`WidgetManager.cs:802`）路径上，它会中断 `SettingsChanged` 事件订阅者链后续的所有处理（`ApplyFeatureWidgetEnabledState`、`RefreshWidgetGroupPresentationDefaultsIfChanged`、`ApplyPerformanceSettingsIfChanged` 都在 `:802` 之后）；在 `CreateContentWidgetFromConfigAsync:3101` 路径上会导致**新建 widget 创建失败**（catch 里 cleanup 后 rethrow）。

**修法**
`WidgetManager.CapsuleArrangement.cs:734` 改为 TryGetValue：
```csharp
if (!arranged.TryGetValue(member.Config.Id, out RectInt32 target))
{
    continue;   // 退化工作区：本组本轮不排列，等下一次一致性检查
}
```
并在 `ApplyCapsuleArrangementIfChanged` 的 `try` 上加 `catch (Exception ex) { App.Log(...); }` —— 胶囊排列是纯装饰性布局，任何失败都不应中断设置变更处理链。同时给 `WidgetCapsuleArrangementCalculator.Calculate` 的 0 尺寸早退加 `App.LogVerbose`，让退化可见。

**为何不定 P1**：需要工作区退化为 0 尺寸这一特定前提，正常桌面不可达（`FitPrimarySizes` 的尾部截断需 `count > workArea 长度` 像素，实际不可能）。故 P2 · 置信度中（代码事实确凿，触发概率低）。

---

### R21-S2-05 · P3 · 置信度：高

**标题**：`WaitForCompactExpansionWarmupGateAsync` 的 `SemaphoreSlim` 取消竞态可泄漏**进程级静态闸**许可，导致全进程胶囊预热退化

**位点**
- `src/DeskBox/Views/WidgetWindowBase.Collapse.cs:1203-1208`
```csharp
private static async Task<bool> WaitForCompactExpansionWarmupGateAsync(
    CancellationToken cancellationToken)
{
    await CompactExpansionWarmupGate.WaitAsync(cancellationToken);
    return true;
}
```
- 调用点 `:1108-1148`：`bool gateEntered = false;` → `:1116-1117 gateEntered = urgent ? await WaitForCompactExpansionWarmupGateAsync(token) : await CompactExpansionWarmupGate.WaitAsync(0, token);` → `:1148 if (gateEntered) CompactExpansionWarmupGate.Release();`
- 闸声明：`Collapse.cs:72 static readonly SemaphoreSlim CompactExpansionWarmupGate = new(1, 1);` —— **static，全进程所有 widget 共享**

**触发条件**
`SemaphoreSlim.WaitAsync(CancellationToken)` 在「许可已授予、但 `await` 尚未返回」的窗口内观察到取消，抛 `OperationCanceledException`。此时许可已被扣减，而调用点的 `gateEntered` 仍为 `false`（赋值语句未完成），`finally` 不 Release。

**影响**
进程级静态闸永久少 1 个许可（初值 1 → 0）。此后：
- 所有 widget 的 **urgent** 预热永久阻塞在 `WaitAsync(token)` 直到该 widget 的 CTS 取消；
- 所有 widget 的 **非 urgent** 预热 `WaitAsync(0, token)` 永久返回 `false` → `WidgetCompactWarmupPolicy` 判定 `Blocked` 并反复重试（`Collapse.cs:1177-1200` 的 finally 会无限重排队）。

最终表现：胶囊展开退化为 `ExpandWithLiveLayoutFallback`（可用，但每次首帧抖动），且日志里持续出现 warmup Blocked 重试。因为 `ExpandPending` 有 320ms 上限与 deadline extension 兜底，**不会卡死 UI**，所以是 P3 而非 P2。

**修法**
```csharp
private static async Task<bool> WaitForCompactExpansionWarmupGateAsync(
    CancellationToken cancellationToken)
{
    try
    {
        await CompactExpansionWarmupGate.WaitAsync(cancellationToken);
        return true;
    }
    catch (OperationCanceledException)
    {
        // WaitAsync 在许可已授予后才观察到取消时会抛 OCE 而不返回 true；
        // 无法区分，保守释放一个许可（多释放会抛 SemaphoreFullException，
        // 故用 try/catch 包住）。
        try { CompactExpansionWarmupGate.Release(); } catch (SemaphoreFullException) { }
        throw;
    }
}
```
更稳妥的做法是把闸改成 `SemaphoreSlim(1, 1)` + `WaitAsync(0)` 轮询（不传 CT），或用 `AsyncAutoResetEvent` 语义的自定义闸。同时复核范围内其余 11 个 `SemaphoreSlim` 的 `WaitAsync(CancellationToken)` 用法（`WidgetManager.cs:207/208`、`FeatureWidgets.cs:37-40/1064/1083`、`Groups.cs:21/1284`、`QuickLook.cs:13`、`StorageMigration.cs:7`、`Surfaces.cs:148`），确认是否同样把返回值/异常当作「是否持有」的唯一依据。

**为何不推翻**：`:1148` 的 `if (gateEntered) Release()` 依赖 `gateEntered` 精确反映持有状态，而 `:1116` 的赋值在 `await` 完成后才发生 —— 这是 `SemaphoreSlim` 取消语义的经典缺口，不是误读。

---

### R21-S2-06 · P3 · 置信度：高

**标题**：`UiDispatch.RunOrDefer(Action)` 被传入 `async` lambda，形成无 try/catch 的 `async void` 派发（2 处），破坏「延迟动作按序重放」契约

**位点**
- `src/DeskBox/Services/WidgetManager.cs:897-904`
```csharp
UiDispatch.RunOrDefer(async () =>
{
    await Task.Delay(LayerRefreshDuringToggleRetryDelayMs);
    if (!App.IsShuttingDown)
    {
        RefreshVisibleWidgetDesktopLayers(reason, absoluteDesktopBottom);
    }
});
```
- `src/DeskBox/Services/WidgetManager.ZOrder.cs:650-654`
```csharp
UiDispatch.RunOrDefer(async () =>
{
    await Task.Delay(delay);
    VerifyDesktopPinnedBedding(reason, requireConfirmation: false);
});
```
- 根因 API：`src/DeskBox/Platform/UiDispatch.cs:262 public static void RunOrDefer(Action action)` —— 收 `Action`，**不是** `Func<Task>`；同一类里 `:248 public static Task RunAsync(Func<Task> action)` 才是正确入口。

**触发条件**
- `:897`：托盘抬升/隐藏动画进行中时触发一次层刷新（`RefreshVisibleWidgetDesktopLayers` 在 toggle 动画期间被调用）。
- `:650`：`QueueDesktopPinnedBeddingRecheck(reason, delay)` 被调用（已知泄漏点：派发文件打开后、拓扑恢复后）。

**影响**
1. **异常不可观测**：两处 lambda 体都没有 try/catch。`RefreshVisibleWidgetDesktopLayers` 会走 `SetAllWidgetsVisibleAsync`、`WidgetLayerService`、`DisplayArea` 等易抛路径；`VerifyDesktopPinnedBedding` 会走 Win32 窗口枚举与 z 序修复。抛出后只落到 `TaskScheduler.UnobservedTaskException`（`App.xaml.cs:7036` 的 backstop 记日志后 `SetObserved()`），调用方永远不知道这次刷新/修复失败了。
2. **破坏 `RunOrDefer` 的排序契约**：`UiDispatch` 的类注释明确承诺 "Deferred actions must be idempotent: they replay after dispatcher-init, and state they read may have changed while the app was headless"，并在 Headless 阶段用 `MaxDeferredActions = 256` 的有界 FIFO **按序**重放。`async void` lambda 在第一个 `await` 处就返回，后续动作与队列中的其它延迟动作失去相对顺序。
3. **Headless 期间的重放语义错乱**：`Task.Delay` 在有界 FIFO 重放时才开始计时，`RunOrDefer` 已经「完成」了它 —— 重放序列的语义与设计意图不一致。

**修法**
改用 `UiDispatch.RunAsync(async () => { … })`（`:248`），并在 lambda 体内加 try/catch + 日志。若必须保持 fire-and-forget，则至少：
```csharp
UiDispatch.RunOrDefer(() => _ = RunGuardedAsync());
// 或
UiDispatch.RunAsync(async () =>
{
    try { await Task.Delay(delay); VerifyDesktopPinnedBedding(reason, requireConfirmation: false); }
    catch (Exception ex) { App.Log($"[ZOrder] Deferred bedding recheck failed: {ex}"); }
});
```
**同根位点**：范围内共 9 处 `async` lambda 交给 `Action` 型 API。其余 7 处（`WidgetManager.cs:2538`、`:2562`、`:3257`；`WidgetManager.ZOrder.cs:451`、`:1568`；`WidgetManager.TrayAnimation.cs:647`；`WidgetWindowBase.Interaction.cs:921`）**全部在 lambda 体内自带 try/catch**，是本条的正面对照 —— 只有这 2 处漏了。

**为何不定 P2**：两处失败都是「本次刷新/修复未生效」，下一次触发（watchdog 2s tick / 下一次 toggle）会重试，功能不永久失效。

---

### R21-S2-07 · P3 · 置信度：高

**标题**：`RemoveWidget(string)` 丢弃 `RemoveWidgetAsync` 的 Task，删除失败（含不可逆的回收站/移出桌面动作）完全静默

**位点**
- `src/DeskBox/Services/WidgetManager.cs:2400-2403`
```csharp
public void RemoveWidget(string widgetId)
{
    _ = RemoveWidgetAsync(widgetId);
}
```
- 被丢弃的方法：`src/DeskBox/Services/WidgetManager.cs:2180-2327`（`RemoveWidgetAsync` → `Task<bool>`）
- 其中会 throw 的调用：`src/DeskBox/Services/WidgetManager.Storage.cs:539-596`（`ApplyWidgetRemovalActionAsync`，回收站 / 移回桌面 / 保留原位的不可逆用户数据操作）

**触发条件**
任何调用 `RemoveWidget(widgetId)` 的入口（UI 删除按钮路径），且 `ApplyWidgetRemovalActionAsync` 抛出（`Widget.Error.ManagedFolderDeleteFailed`、`Widget.Error.ManagedFolderMoveFailed` 等）或 `SaveCheckedAsync` 返回 false。

**影响**
- 异常变成 unobserved task exception，只落到 `App.xaml.cs:7036` 的 backstop 日志。
- 更严重的是 `RemoveWidgetAsync` 的**返回值被丢弃**：`Task<bool>` 的 `false`（持久化失败、墓碑保留）与成功无法区分，UI 没有任何反馈 —— 用户点了删除，widget 可能还在、可能文件夹已被移入回收站但配置没删。这正是 R20-V5-01 当初给 `RemoveWidgetAsync` 加 `Task<bool>` 返回值的初衷，但这条 `void` 包装把它架空了。

**修法**
删除该 `void` 重载，或在包装里显式处理失败：
```csharp
public void RemoveWidget(string widgetId)
{
    _ = RemoveWidgetCoreAsync();

    async Task RemoveWidgetCoreAsync()
    {
        try
        {
            if (!await RemoveWidgetAsync(widgetId))
            {
                App.Log($"[WidgetManager] RemoveWidget failed widget={widgetId}");
            }
        }
        catch (Exception ex)
        {
            App.Log($"[WidgetManager] RemoveWidget threw widget={widgetId}: {ex}");
        }
    }
}
```
更彻底的做法是让调用方 `await` 并用返回值驱动 UI 反馈（R20-V5-01 的完整形态）。

---

### R21-S2-08 · P3 · 置信度：高

**标题**：`GetOrphanManagedStorageFolders` 的目录枚举无 try/catch，卷掉线时异常直抛设置页

**位点**
- `src/DeskBox/Services/WidgetManager.Storage.cs:85-111`（`GetOrphanManagedStorageFolders`）
- 关键行 `:100` `return Directory.EnumerateDirectories(rootPath)`

**触发条件**
设置页打开「孤儿文件夹清理」时，受管存储根目录所在的卷在 `Directory.Exists(rootPath)` 检查与 `EnumerateDirectories` 枚举之间掉线（U 盘拔出、网络驱动器断开、BitLocker 锁盘）。`Directory.Exists` 返回 false 而不抛，所以前置检查挡不住竞态。

**影响**
`DirectoryNotFoundException` / `IOException` / `UnauthorizedAccessException` 从 `GetOrphanManagedStorageFolders` 冒出。该方法是 `public` 且直接服务于设置页的候选列表构建，异常会导致整个存储设置页加载失败（或清理按钮点击后无响应并留下错误日志），用户无法操作存储设置。

**修法**
```csharp
IEnumerable<string> directories;
try
{
    directories = Directory.EnumerateDirectories(rootPath).ToList();
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    App.Log($"[WidgetManager] Orphan scan skipped root='{rootPath}': {ex.Message}");
    return Array.Empty<ManagedStorageFolderCleanupCandidate>();
}
```
（先 `ToList()` 再返回，避免惰性枚举在调用方 foreach 时才抛出。）同文件 `:470-503 BuildAvailableMappedShortcutPath`、`:787-819 CreateManagedFolderName` 的 `while (true)` 循环均有实际终止条件，本轮不立案。

---

### R21-S2-09 · P3 · 置信度：高

**标题**：`WidgetLayoutStore.SaveAsync` 仍是 `public` 且不检查 `CanWrite`（**R20-S2-09 未修，残留**）

**位点**
- `src/DeskBox/Services/WidgetLayoutStore.cs:206`
```csharp
public Task SaveAsync(Func<string, Task> writeTempFileAsync) =>
    SaveCoreAsync(writeTempFileAsync, requireWritable: false);
```
- 对照 `:214-239` `SaveCheckedAsync`：`:216 if (!CanWrite) { … return false; }`
- `:98 internal bool CanWrite => _loadedSchemaVersion <= CurrentSchemaVersion;`

**触发条件**
`widget-layout.json` 由更新版本的 DeskBox 写入（`_loadedSchemaVersion > CurrentSchemaVersion`，即用户降级安装）后，任何仍走 `SaveAsync` 而非 `SaveCheckedAsync` 的写入路径。

**影响**
`CanWrite == false` 的语义是「本版本不理解这份文档，禁止覆盖」。`SaveAsync` 绕过该守卫会把高版本 schema 的布局文件用低版本结构覆盖 —— **跨版本数据降级丢失**（高版本才有的 `WidgetTopologyLayouts` 字段等被抹掉）。降级后再升级回去，用户的分组/拓扑布局已丢。

**修法**
R20 已给出方案，本轮重申：把 `SaveAsync` 改为 `internal`（或直接删除），全部调用点迁移到 `SaveCheckedAsync` 并处理 `false` 返回值；若确需无守卫写入，显式命名为 `SaveUncheckedAsync` 并在调用点写明理由。

**为何是「残留」而非新立案**：`R20-S2-09` 已记录同一事实；本轮复核确认**未修复**，故以残留形式登记以保持追踪连续性，不计入 R20 已修条目。

---

### R21-S2-10 · P3 · 置信度：高

**标题**：`RepairLegacyContentFeatureFileShells` / `DeduplicateFeatureWidgets` 在组闸外改 `Settings.Widgets` / `DeletedWidgetIds`，且不删 per-widget store（**R20-S2-10 未修，残留**）

**位点**
- `src/DeskBox/Services/WidgetManager.FeatureWidgets.cs:884`（`internal int RepairLegacyContentFeatureFileShells()`）
- `src/DeskBox/Services/WidgetManager.FeatureWidgets.cs:940`（`private void DeduplicateFeatureWidgets()`）
- 调用方：`src/DeskBox/Services/WidgetManager.cs:966-1099`（`RestoreWidgetsAsync`，两者在 `NormalizeWidgetGroupsForRuntime` **之前**串行调用，未持有 `_widgetGroupGate`）

**触发条件**
启动恢复时检测到旧版遗留的 content-feature File shell，或同一 kind 存在多个 feature widget 配置。

**影响**
（沿用 R20 记录，本轮复核确认未变）
1. 两个方法在 `_widgetGroupGate` 之外直接增删 `Settings.Widgets` 与 `Settings.DeletedWidgetIds`，与 `Groups.cs` 的组拓扑不变量（成员必须是现存 widget）之间没有同步 —— 若某个被删的 widget 仍是某 group 的 member，会留下悬空 `MemberIds`，只能靠随后的 `NormalizeWidgetGroupsForRuntime`（`Groups.cs:3226`）事后修剪。
2. 删除重复 config 时**不删对应的 per-widget store**（`data/widgets/{id}/`），造成孤儿目录（DEF-070 家族）。对比 `ResetFeatureWidgetAsync:1154-1175` 已正确处理（`:1159` Glance、`:1166` Todo 都调了 `DeleteForWidgetAsync`），说明修复模式已在同文件内存在，只是这两处未套用。

**修法**
两处都改为在 `_widgetGroupGate` 内执行，并在删除 config 前先调对应 store 的 `DeleteForWidgetAsync`；或更彻底地把它们改写成 `ResetFeatureWidgetAsync` 的复用形态（后者已具备完整的 store 清理 + 墓碑 + 去重三段式）。

---

### R21-S2-11 · P3 · 置信度：高

**标题**：`HideAndCloseFeatureWidgetAsync` 名 Async 实 void；`CloseFeatureWidgetInstance` 丢弃 Task + 空 catch（**R20-S2-11 / -12 未修，残留**）

**位点**
- `src/DeskBox/Services/WidgetManager.FeatureWidgets.cs:1470-1477`
```csharp
public void HideAndCloseFeatureWidgetAsync(WidgetKind kind)
{
    var existing = GetFeatureWidget(kind);
    if (existing is not null) { CloseFeatureWidgetInstance(existing); }
}
```
- `src/DeskBox/Services/WidgetManager.FeatureWidgets.cs:1479-1511`
  - `:1481-1489` `if (!HasUiThreadAccess()) { _ = RunOnUiThreadAsync(() => { CloseFeatureWidgetInstance(window); return Task.CompletedTask; }); return; }` —— **丢弃 Task**
  - `:1498-1504` `try { window.CloseWindow(); } catch { }` —— **空 catch**
  - `:1506` `_settingsService.SaveDebounced();`（在 CloseWindow 之后，若 CloseWindow 抛出仍会执行）

**触发条件**
任何调用 `HideAndCloseFeatureWidgetAsync` 的入口（`SetTodoEnabledAsync:1321`、`SetContentFeatureWidgetEnabledAsync:1359` 等），且调用线程非 UI 线程。

**影响**
1. **命名谎言**：方法名带 `Async` 但返回 `void`，调用方无法 `await` —— `SetTodoEnabledAsync` 在 `:1321` 调用它后紧接着 `:1322 await _settingsService.SaveAsync()`，此时窗口关闭可能还没发生（跨线程 marshal 场景），保存的可见性状态与窗口实际状态可能错序。
2. **丢弃 Task**：`RunOnUiThreadAsync` 的异常（`CloseWindow` 内部、`RemoveFileWidgetSessionsForHost`）变成 unobserved。
3. **空 catch**：`CloseWindow()` 失败被完全吞掉，`_contentWindowRegistration.Unregister`（`:1496`）已执行但窗口没关 —— 注册表与真实窗口状态脱钩，后续 `_contentWidgets` 查询会拿到已「注销」但仍存活的窗口。

**修法**
```csharp
public async Task HideAndCloseFeatureWidgetAsync(WidgetKind kind)
{
    var existing = GetFeatureWidget(kind);
    if (existing is not null) { await CloseFeatureWidgetInstanceAsync(existing); }
}

private async Task CloseFeatureWidgetInstanceAsync(IDesktopWidgetWindow window)
{
    if (!HasUiThreadAccess()) { await RunOnUiThreadAsync(() => CloseFeatureWidgetInstanceAsync(window)); return; }
    …
    try { window.CloseWindow(); }
    catch (Exception ex) { App.Log($"[WidgetManager] CloseWindow failed id={window.Config.Id}: {ex}"); }
    …
}
```
并把 `:1496` 的 `Unregister` 移到 `CloseWindow()` **之后**（关闭成功才注销），或在 catch 里回滚注销。调用方 `SetTodoEnabledAsync:1321` / `SetContentFeatureWidgetEnabledAsync:1359` 改为 `await`。

---

### R21-S2-12 · P3 · 置信度：中

**标题**：`NormalizeWidgetBounds` 的 `DisplayArea.GetFromRect` 无 try/catch，且被 `CreateContentWidgetFromConfigAsync` 在 try 块之外调用

**位点**
- `src/DeskBox/Services/WidgetManager.cs:3288-3355`（`NormalizeWidgetBounds`）
- `:3310` `var area = DisplayArea.GetFromRect(`、`:3317` `var selectedWorkArea = DisplayArea.GetFromRect(safeBounds, DisplayAreaFallback.Nearest).WorkArea;`
- 调用方 `src/DeskBox/Services/WidgetManager.cs:3085`（在 `CreateContentWidgetFromConfigAsync` 的 `try` 之外，`try` 从 `:3092` 之后才开始覆盖注册段）

**触发条件**
创建 widget 时无显示器可用 / 拓扑切换瞬间（与 R21-S2-02 同源）。

**影响**
异常从 `CreateContentWidgetFromConfigAsync` 冒出，窗口创建流程中断在 `factory.CreateContentWindow` 与 `_contentWindowRegistration.Register` 之间 —— 此时窗口对象已创建但未注册，`catch` 块（`:3171-3185`）的 cleanup 覆盖不到（`window` 变量在 try 外定义但在 catch 里被引用，取决于实际作用域；本轮只确认 `:3310/:3317` 在 try 外被调用这一事实）。

**修法**
把 `NormalizeWidgetBounds(config)` 调用移入 `try` 块内，或给 `:3310/:3317` 加与 R21-S2-02 相同的兜底。与 R21-S2-02 合并整改更经济（统一抽 `TryResolveWorkArea`）。

---

### R21-S2-13 · P3 · 置信度：中

**标题**：`PinAllWidgetSurfacesToScreenAsync` 直接遍历含墓碑的 `Settings.Widgets` / `Settings.WidgetGroups`，给已删除 widget 写屏幕绑定

**位点**
- `src/DeskBox/Services/WidgetManager.cs:1976-2050`
- `:1987` `foreach (WidgetConfig widget in settings.Widgets)` —— **无 `IsDeleted(widget.Id)` 过滤**
- 同方法内 `foreach (WidgetGroupConfig group in settings.WidgetGroups)` —— **无墓碑/成员有效性过滤**

**触发条件**
用户执行「把所有 widget 固定到显示器 X」，且 `Settings.Widgets` 中存在墓碑（`DeletedWidgetIds` 里记录的 id 对应的 config 仍留在列表中 —— 这是本项目的既有设计：删除保留墓碑以防 id 复用）。

**影响**
墓碑 config 也被写入 `ScreenBindingMode = Pinned` + `BoundScreenId`，`changed` 计数（`:1986`）被虚增，导致：
1. 返回给 UI 的「已固定 N 个 widget」数字偏大；
2. 每次固定都会无谓地改写墓碑记录并触发一次 `SaveDebounced`；
3. 若墓碑 id 未来被复用（本项目墓碑机制正是为此），新 widget 会继承一个用户从未设置的屏幕绑定。

**修法**
两处 foreach 都加 `!IsDeleted(widget.Id)` / `WidgetGroupSettings.IsActiveMember` 或至少 `group.MemberIds.Count >= 2` 过滤，与 `GetCapsuleArrangementCandidates`（`CapsuleArrangement.cs:579-590`）的过滤口径保持一致 —— 后者已经正确排除了 `!config.IsVisible || config.IsDisabled || !IsActiveMember(...)`。

---

### R21-S2-14 · P3 · 置信度：中

**标题**：`ExecuteTrayVisibilityOperationAsync` 的 `_trayVisibilityOperationGate.WaitAsync()` 无 CancellationToken、无超时

**位点**
- `src/DeskBox/Services/WidgetManager.cs:552-567`
```csharp
private async Task ExecuteTrayVisibilityOperationAsync(...)
{
    await _trayVisibilityOperationGate.WaitAsync();      // :556
    try { … operation() … }
    finally { _trayVisibilityOperationGate.Release(); }   // :565
}
```
- 闸声明 `:208 private readonly SemaphoreSlim _trayVisibilityOperationGate = new(1, 1);`
- 调用点：`:518`、`:1589`（均经 `RunOnUiThreadAsync`）

**触发条件**
`operation()` 内的某次托盘显示/隐藏操作永不完成（例如等待 `_trayBatchAnimationDriver.WaitForIdleAsync()` 的动画帧，而该动画因窗口被外部销毁而再也不会产生帧）。

**影响**
闸被永久持有，后续所有托盘点击（显示/隐藏 widget）都排在 `WaitAsync` 上永不返回 —— **托盘开关功能整体失效，且无任何日志**（`WaitAsync` 不超时不记日志）。`RunOnUiThreadAsync` 的返回 Task 也永不完成，若调用方 `await` 它，其后续逻辑同样挂起。

**修法**
```csharp
if (!await _trayVisibilityOperationGate.WaitAsync(TimeSpan.FromSeconds(10)))
{
    App.Log("[WidgetManager] Tray visibility operation gate timed out; skipping");
    return;
}
```
或传入一个由 `App.IsShuttingDown` 与窗口生命周期驱动的 CancellationToken，并在 `CloseAll()` 里 `Cancel()`。

---

### R21-S2-15 · P3 · 置信度：中

**标题**：`TryReorderCapsuleBarMember` 重排后不刷新 `session.MemberSlots`，槽位几何与 `MemberOrder` 索引脱钩

**位点**
- `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs:368-447`（`TryReorderCapsuleBarMember`）
  - `:388` `session.MemberSlots,`（传给 `MoveToNearestSlot`）
  - `:394` 只更新 `session.MemberOrder`
  - `:419` 只更新 `_lastCapsuleBarBounds`
- `session.MemberSlots` 的**唯一写入点**：`src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs:1020-1022`（`ReanchorCapsuleBarToWorkArea` 内）
- 消费者：`src/DeskBox/Services/WidgetCapsuleOrderCalculator.cs:7-46`（`MoveToNearestSlot`），`:25 int slotCount = Math.Min(orderedIds.Count, slotBounds.Count);`、`:26-35` 按 `GetPrimaryCenter(slot, vertical)` 找 `nearestIndex`、`:42-45` 用 `nearestIndex` 作为**索引**插入

**触发条件**
胶囊条成员宽度不等（例如一个 Todo 胶囊 + 一个 Weather 胶囊），用户在条内拖动某个胶囊完成一次重排，然后再次拖动。

**影响**
`MoveToNearestSlot` 把 `slotBounds[index]` 的几何位置直接当作 `orderedIds[index]` 的槽位。重排后 `MemberOrder` 已变但 `MemberSlots` 仍是重排前的几何 → 第二次拖动的「最近槽位」判定与实际槽位错位。表现为胶囊重排后落位偏移一格、或需要拖更远才能换位（P3 抖动，不丢数据）。

**修法**
`TryReorderCapsuleBarMember` 在写完 `session.MemberOrder`（`:394`）后，同步按新顺序重排 `session.MemberSlots`（把被移动元素的 slot 一起移动，或用 `_lastCapsuleBarBounds` 按新 order 重建 slots 列表）。或者在 `MoveToNearestSlot` 里改为「按 id 查槽位」而不是「按下标对齐」，从根上解除几何与索引的耦合。

---

### R21-S2-16 · P3 · 置信度：中

**标题**：`FindConfig` 不过滤 `IsDeleted`，被 40+ 处调用，构成墓碑泄漏的长期陷阱

**位点**
- `src/DeskBox/Services/WidgetManager.cs:2898-2901`
```csharp
private WidgetConfig? FindConfig(string widgetId)
{
    return _settingsService.Settings.Widgets.FirstOrDefault(widget => widget.Id == widgetId);
}
```
- 对照 `src/DeskBox/Services/WidgetManager.cs:2942-2946`（`IsDeleted` = `_deletedWidgetIds.Contains(id) || Settings.DeletedWidgetIds.Contains(id)`）
- 正确用法示例：`:2350-2351`（`RenameWidgetCoreAsync` 用 `config is null || IsDeleted(widgetId)` 组合）、`ShowWidgetAsync`（先查 `IsDeleted` 再 `FindConfig`）

**触发条件**
新增调用点只写 `FindConfig(id) is { } config` 而不追加 `IsDeleted(id)` 检查，就可能在墓碑 config 上执行写操作（正是 R21-S2-13 的成因）。

**影响**
不是当前必现缺陷（现有 40+ 调用点多数已自行补 `IsDeleted`），而是一个**默认不安全的 API 形状**：名字暗示「找到这个 widget」，实际会返回已删除的墓碑。任何新增调用点都可能重演 R21-S2-13。

**修法**
把 `FindConfig` 改为默认过滤墓碑（`FirstOrDefault(w => w.Id == widgetId && !IsDeleted(w.Id))`），并新增显式的 `FindConfigIncludingDeleted` 给确实需要墓碑的少数调用点（如 `ResetFeatureWidgetAsync` 的复活路径）。这是一次性消除整类隐患的改动。

---

## §3 观察项

> 不立案（证据不足以定性为缺陷，或影响面在 S2 范围之外），但值得后续轮次跟踪。

- **O-1 · `WidgetManager.ZOrder.cs:1140` 的 `return true` 语义**：DeskBox 拥有 foreground 时，band-tear 自愈分支在**未做任何修复**的情况下 `return true`。调用方若把 `true` 理解为「已规范化」，会误判本次 idle 归一化成功。建议改为 `return false` 或加注释说明「已判定为无需处理」。
- **O-2 · `WidgetGroupMutationSnapshot.Restore` 不恢复 `_widgetGroupTransientStates`**（`WidgetManager.Groups.cs:3552-3737`）：回滚后 transient 内容状态（如 File widget 的滚动位置）与 group 拓扑不匹配。影响仅为视觉，且下次 `CaptureWidgetGroupTransientState` 会覆盖。
- **O-3 · `_widgetRenameGate`（`WidgetManager.cs:207`）无超时**：与 R21-S2-14 同族，但重命名是用户主动的短操作，风险显著更低，故只作观察。
- **O-4 · `ResetFeatureWidgetAsync` 的 `configs.Count == 0` 分支未显式 SaveAsync**（`WidgetManager.FeatureWidgets.cs:618-622`）：`CreateGlanceWidgetAsync` 内部是否落盘未逐行确认；若未落盘，`SetFeatureWidgetEnabledState(Glance, true)` 只改了内存。
- **O-5 · `CompleteExpandedWidgetDrag` 的零位移早退不 clamp 进工作区**（`Collapse.cs:4471-4474`）：`deltaX == 0 && deltaY == 0` 时直接 `return finalBounds`，绕过 `ClampBoundsIntoWorkArea`。若展开面板本来就在工作区外（拓扑切换后），拖一下再原地松手不会把它拉回来。
- **O-6 · `ProbeCompactDragSessionState` 的探针链可能静默终止**（`Collapse.cs:2972-3015`）：`TryClearStaleShellDragSessionAfterPointerRelease()` 返回 false 时 `return` 且不重排探针，drag session 残留只能等下一次 `CompactDragEntered` 才恢复。
- **O-7 · `MoveCapsuleBarFromExpandedWidget` 写 `CompactPlacement` 时无 `IsDeleted` 过滤**（`WidgetManager.CapsuleArrangement.cs:557-564`）：与 R21-S2-13 同源，影响面更小（仅胶囊条成员）。
- **O-8 · `WidgetSessionManager` 的 post-force-reset 吞并窗口**（`WidgetSessionManager.cs:17-18`）：`StaleEndGraceAfterForceReset = 2s` 内连续 Begin/End 会被二次吞并（`_beginSinceLastSwallow` 被重置为 false）。属边缘时序，本轮未构造出用户可见后果。
- **O-9 · `WidgetGroupSettings.Normalize` 仍不做 `DeletedWidgetIds` 墓碑剪枝**（R20 O-2 持续成立）：`WidgetGroupSettings.cs:70-251` 全文核对确认。墓碑只增不减，长期会缓慢膨胀 `widget-layout.json`。
- **O-10 · R20 观察项 O-6 未复核**：`WidgetManager.MoveAll.cs` 的 `SetSurfaceCollapsed` 在锁外原位写 Settings 活对象，本轮仅模式扫描未深读，**状态：未复核**。

---

## §4 架构与契约隐患

### 4.1 系统性隐患

**H-1 · `DisplayArea` 调用缺统一兜底层（23 处无 try/catch vs 1 处有）**
范围内 24 处 `DisplayArea.GetFrom*` 中，只有 `WidgetManager.cs:1824-1835 HasUsableWorkArea()` 包了 try/catch。这不是个别遗漏，而是缺少一个 `DisplayAreaSafe` 帮助类：`DisplayAreaFallback.Nearest/Primary` 是**回退策略**，与**异常兜底**是两件不同的事，代码库把前者当成了后者。建议新增 `TryResolveWorkArea(RectInt32, out RectInt32)` / `TryResolveWorkArea(PointInt32, out RectInt32)`，全量替换并删除直接调用。这是本轮 R21-S2-02 / -04 / -12 三条立案的共同根。

**H-2 · 「异常即静默」的全局契约**
`App.xaml.cs:539` + `:7009 e.Handled = true` 让所有 UI 线程异常变成一条日志。这个设计的收益是「不因单个 widget 的 bug 杀进程」，代价是**任何依赖「异常会中止程序」的隐含假设都失效**，且**半写状态会存活到下次启动**。R21-S2-01 的 `_compactInteractionDepth` 泄漏就是典型。建议给状态机类字段（`_compactInteractionDepth`、`_isCollapseAnimationRendering`、`_isShellTransitionActive`、`_isApplyingCapsuleArrangement`）引入「外部观测者自愈」——`InteractionLeakWatchdog`（`ZOrder.cs:520`）已是正确范式，应推广到 collapse 状态机（例如 `_compactInteractionDepth > 0` 且无指针按下超过 N 秒时强制清零）。

**H-3 · 「Async 后缀但返回 void」的命名债**
`HideAndCloseFeatureWidgetAsync`（`FeatureWidgets.cs:1470`）是范围内唯一的实例，但它出现在 `public` API 面上，会持续误导调用方（R20-S2-11 已记，本轮确认未修）。同族问题以 `_ = SomeAsync()` 的形式分布在 5 处（R21-S2-06 / -07 / -11）。建议在 `Directory.Build.props` 或分析器层面启用一条规则：`public` 方法名以 `Async` 结尾必须返回 `Task`/`Task<T>`/`ValueTask`。

**H-4 · 事务边界与磁盘副作用的分层不彻底**
`MergeWidgetsAsync`（三层回滚）、`RemoveWidgetFromGroupAsync`（`WidgetGroupMutationSnapshot` + `SaveCheckedAsync` 双检）、`RemoveWidgetAsync`（墓碑保留 + `persistFailed` 标志）三处的持久化事务质量很高，说明 R18–R20 的整改有效。但**磁盘副作用类**的操作仍未纳入同一套模式：`RenameWidgetCoreAsync`（R21-S2-03，改磁盘后落盘失败无补偿）、`ResetFeatureWidgetAsync`（清 store 后 `SaveAsync` 失败无补偿）。建议为「磁盘 + 配置」双写抽一个 `CommitDiskThenSettingsAsync` 模式，与 group 流的 `SaveCheckedAsync` 对齐。

### 4.2 本轮被推翻的最强初始假设

**假设**：`WidgetManager.CapsuleArrangement.cs:734` 的 `arranged[id]` 与 23 处 `DisplayArea` 调用在无显示器时会抛出未捕获异常 → **P0 崩溃**。

**推翻依据**：
- `src/DeskBox/App.xaml.cs:539` `UnhandledException += OnUnhandledException;`
- `src/DeskBox/App.xaml.cs:7004-7018`：`OnUnhandledException` 记日志后 **`:7009 e.Handled = true;`**，仅当 `!IsStartupLifelineEstablished` 才 `FailStartup(...)`。
- `src/DeskBox/App.xaml.cs:7028-7042` `RegisterGlobalExceptionBackstops()` 另订阅 `TaskScheduler.UnobservedTaskException`（`SetObserved()`）与 `AppDomain.CurrentDomain.UnhandledException`（仅日志）。

**结论**：UI 线程异常不杀进程，本段**P0 = 0**；真实危害从「崩溃」重定义为「操作半途中断 + 状态半写存活」。这条重定义直接决定了 R21-S2-01 / -02 / -04 的定级（P2 而非 P0）。

### 4.3 已排除候选

> 每条都是本轮**实际怀疑过、经反向求证后推翻**的候选，记录在此以避免后续轮次重复劳动。

- **E-1 · `async void` 事件处理器（9 处）是缺陷** —— **排除**。9 处全部有 try/catch；`Grouping.cs:363-369` 的 `finally` 保证 `NotifyGroupMemberInvocationCompleted` 必达，`:442-452` 的 `finally` 复位 `_groupDetachCommitInProgress`。唯一残留是 `:450 finally` 内 `await preview.FadeOutAndHideAsync()` 若抛出会替换原异常（P3 级，未立案）。
- **E-2 · `WidgetManager` 构造函数订阅 4 路事件永不退订（内存泄漏）** —— **排除**。`CloseAll()`（`WidgetManager.cs:2778-2832`）在 `:2789` / `:2791` / `:2792` / `:2793` 逐条退订 `InteractionActiveChanged` / `SettingsChanged` / `AppearancePreviewChanged` / `ThemeService.AppearanceChanged`；唯一调用方 `App.xaml.cs:6950 ShutdownStep.Sync("widgets", () => WidgetManager?.CloseAll())`。残留风险仅在「前序 ShutdownStep 抛异常导致 widgets 步骤被跳过」，属 `App.xaml.cs` 范围。
- **E-3 · `WidgetWindowBase` 的 21 个 `WidgetShellControl` 事件订阅泄漏** —— **排除**。`InitializeWidgetCollapse`（`Collapse.cs:912-952`）订阅，`CleanupWidgetCollapse`（`:954-1003`）逐条退订，并额外 `StopOverlayDragCuePoll()` + `WidgetShellControl.CancelResponsiveLayoutTransition()`。
- **E-4 · 托盘三个监视器 Timer 泄漏** —— **排除**。`_trayLayerRestoreTimer`（`ZOrder.cs:1602-1638`）、`_trayMouseSamplerTimer`（`:1642-1668`）、`_interactionLeakWatchdog`（`:496-518`）全部 `Tick -= / Tick +=` 成对，Stop 路径退订。
- **E-5 · `CompleteExpandedWidgetDrag` / `PersistCompletedWidgetResize` 在 `EndWidgetBoundsInteraction` 之后调用导致 `_expandedInteractionStartBounds` 已清空** —— **排除**。`Select-String` 核对全部调用点：`CoordinatedMove.cs:68→:76`、`Interaction.cs:545→:555`、`:723→:742`、`:841→:848`，**顺序全部正确**。
- **E-6 · `CompleteBoundsTransition` 的 generation 早退会永久留下 `_isShellTransitionActive = true`** —— **排除**。`StartBoundsTransition:3753` 先调 `StopCollapseAnimation()`（默认 `cancelShellTransition: true`，`Collapse.cs:4848-4875`），该路径在所有分支都把 `_isShellTransitionActive` 清零；随后 `:3834` 重新 `PrepareCompactTransition`。
- **E-7 · `ShowDesktop.cs:349` 的 `Task.Run` 跨线程访问 UI** —— **排除**。`ReconcileFrozenBackdropSampleAfterBoundsTransition`（`WidgetManager.cs:320-344`）开头 `:322-326` 有 `if (!HasUiThreadAccess()) { UiDispatch.RunOrDefer(...); return; }`，从线程池调用是安全的。只剩「`_ = Task.Run` 丢 Task + 首轮抛异常则 1100ms 第二轮不执行」的 P3（并入 R21-S2-06 的同族，未单独立案）。
- **E-8 · 启用 Glance 不落盘 master 开关** —— **排除**。`CreateOrShowGlanceWidgetsAsync`（`FeatureWidgets.cs:612-638`）首行 `:614 SetFeatureWidgetEnabledState(WidgetKind.Glance, true);`。残留仅 O-4（`configs.Count == 0` 分支未显式 SaveAsync）。
- **E-9 · `SetWidgetPositionLocked` / `SetWidgetSizeLocked` 的持久化依赖 widget 是否已加载（b3 曾列为 P3 候选）** —— **排除**。已加载路径经 `WidgetViewModel.SetPositionLocked`（`src/DeskBox/ViewModels/WidgetViewModel.Operations.cs:1067-1077`）**自己就写 `Config.IsPositionLocked = value; _settingsService.UpdateWidget(Config);`**，不依赖 `SynchronizeGroupLayoutFromMember`；`SynchronizeGroupLayoutFromMember`（`Groups.cs:2144-2158`）确实只对 active member 生效，但 active member 的 config 已被 ViewModel 写入，非 active member 无窗口走未加载路径写全组。唯一残留是「`ViewModel.IsPositionLocked` 与 `Config.IsPositionLocked` 失配时早退跳过修正」，P3 观察级。
- **E-10 · `WidgetConfig.Name` 可为 null 导致 `IsManagedWidgetNameInUse` NRE** —— **排除**。`src/DeskBox.Abstractions/Models/WidgetConfig.cs:17 public string Name { get; set; } = "Deskbox";` 非可空 + 默认值；且 `SettingsService` 加载时会跑 `NormalizeWidgetContentSettings`（`SettingsService.cs:935`，layout 权威时 `:977` 再跑一次），手改 JSON 写入 `null` 会在归一化阶段被处理。
- **E-11 · `Settings.Widgets` 可能含 null 元素导致 `FindConfig` / 各 foreach NRE** —— **排除**。`WidgetGroupSettings.Normalize`（`WidgetGroupSettings.cs:80`）有 `RemoveAll(widget => widget is null)`（R20-S8-01 / V2-02 整改），且该 Normalize 在 `SettingsService` 加载链（`:935`、`:977`）与 `WidgetManager` 启动链（`RestoreWidgetsAsync` 内的 `NormalizeWidgetGroupsForRuntime`）都会执行。
- **E-12 · `CreateContentWidgetFromConfigAsync` 创建失败后窗口泄漏** —— **排除**。`catch`（`WidgetManager.cs:3171-3185`）里 `_contentWindowRegistration.Unregister(window)` + `RemoveFileWidgetSessionsForHost` + `UnregisterSurfaceHost` + `CloseFailedCreatedWindow(preserveVisibility: cancellationToken.CanBeCanceled)`，四件齐备后 `throw;`。
- **E-13 · `TransferCapsuleIdentity` 的 `Math.Clamp(previousIndex, 0, Count - 1)` 可能 `min > max` 抛 ArgumentException** —— **排除**。`Groups.cs:3514-3544`：`:3516` 早退保证 `previousWidgetId != targetWidgetId`，`RemoveAll` 只删 `targetWidgetId`，故 `Count >= 1`。
- **E-14 · `MergeWidgetsAsync` 缺回滚 / 未取消在飞 switch（DEF-131）** —— **排除**。三层回滚齐备（`Groups.cs:916-948` / `:950-987` / `:993-1004`），`:774/:779` 的 `_widgetGroupSwitchRequests.Cancel` 已实现。
- **E-15 · `SwitchWidgetGroupMemberAsync` 首帧无超时 / 预算固定** —— **排除**。`WidgetGroupFirstFrameBudgetPolicy.ResolveBudget(projectedItemCount)`（`Groups.cs:1524-1537`）已替代旧 900ms 固定预算（feedback 497）。
- **E-16 · `RemoveWidgetFromGroupAsync` 未回滚** —— **排除**。`WidgetGroupMutationSnapshot.Capture`（`:1726-1727`）+ `SaveCheckedAsync` 失败 `rollbackSnapshot.Restore(this)`（`:1807-1816`）+ 抛异常 Restore + rethrow（`:1800-1804`）。
- **E-17 · `Backdrop.cs` 的 5 处裸 `catch` 吞掉关键错误** —— **排除**。`:409` 有无障碍 API 回退注释，`:542/:563`（Mica）与 `:641/:662`（Acrylic）全部配 `finally` 清 `MicaController`/`AcrylicController` 与 attached 标志。
- **E-18 · `StorageMigration.cs:59` 的裸 `catch`** —— **排除**。是正确回滚模式：恢复旧 root/`ManagedFolderName`/`MappedFolderPath` → `SaveCheckedAsync(notifySubscribers: false)` → `throw;`。
- **E-19 · `NormalizeWidgetGroupsForRuntime` 会因 session 不可用而删组员（会话恢复时丢拓扑）** —— **排除**。`Groups.cs:3226-3318` 注释明确「Session availability is transient … must never mutate the persisted group topology」，只在 `MemberIds.Count < 2` 时移除 group。
- **E-20 · `CleanupWidgetCollapse` 漏取消 `_compactLayerRestoreFallbackTimer`（R20 O-4）** —— **排除**。`:954-1003` 调 `CancelDeferredExpandedLayerRestore()`，该方法是 `_compactLayerRestoreFallbackTimer` 的唯一取消入口（`Collapse.cs:5157`）。

---

## §5 统计

### 5.1 立案分布

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 4 | R21-S2-01、-02、-03、-04 |
| P3 | 12 | R21-S2-05 ～ -16 |
| **合计** | **16** | |

### 5.2 置信度分布

| 置信度 | 数量 | 编号 |
|---|---|---|
| 高 | 9 | -01、-02、-05、-06、-07、-08、-09、-10、-11 |
| 中 | 7 | -03、-04、-12、-13、-14、-15、-16 |
| 低 | 0 | — |

### 5.3 按文件分布

| 文件 | 立案数 | 编号 |
|---|---|---|
| `src/DeskBox/Views/WidgetWindowBase.Collapse.cs` | 3 | -02、-05（+ -01 的 `PersistCompletedWidgetResize` 侧） |
| `src/DeskBox/Views/WidgetWindowBase.Interaction.cs` | 1 | -01 |
| `src/DeskBox/Services/WidgetManager.cs` | 6 | -03、-06、-07、-12、-13、-14 |
| `src/DeskBox/Services/WidgetManager.CapsuleArrangement.cs` | 2 | -04、-15 |
| `src/DeskBox/Services/WidgetManager.Storage.cs` | 1 | -08 |
| `src/DeskBox/Services/WidgetManager.FeatureWidgets.cs` | 2 | -10、-11 |
| `src/DeskBox/Services/WidgetLayoutStore.cs` | 1 | -09 |
| `src/DeskBox/Services/WidgetManager.ZOrder.cs` | （并入 -06） | — |
| **跨文件合计（含 -01 双位点、-06 双位点）** | **16** | |

### 5.4 历史条目复核结果

| 条目 | R20 状态 | R21 复核结果 |
|---|---|---|
| R20-S2-01（交互深度清零未通知） | 已修 | **无回归**。`WidgetSessionManager.cs:81-96` / `:109-122` 的 `hadInteraction` + `OnInteractionDepthChanged()` 在位，注释带 `R20-S2-01`；`InteractionLeakWatchdog`（`ZOrder.cs:520-569`）自愈闭环完整。 |
| R20-S2-02（写盘前删 store/快捷方式已后移） | 已修 | **无回归**。`RemoveWidgetAsync` 中 `ApplyWidgetRemovalActionAsync` 在 `SaveCheckedAsync` 之前（用户明确选择的 removalAction），`RemoveMappedWidgetShortcut` + `DeleteWidgetAssets` 在 `:2306-2310`（保存成功之后）。 |
| R20-V5-01（`RemoveWidgetAsync` 返回 `Task<bool>` + 视图反馈） | 已修 | **部分被架空**。方法本身已是 `Task<bool>` 且墓碑保留正确（`:2285-2291` / `:2322-2325`），但 `void RemoveWidget`（`:2400-2403`）丢弃了返回值 → 新立 R21-S2-07。 |
| R19-S2-01 | 已修 | **无回归**（本轮未发现同族残留）。 |
| R20-S2-09（`SaveAsync` 无 CanWrite 守卫） | 未修 | **仍未修** → R21-S2-09（残留登记）。 |
| R20-S2-10（Repair/Dedup 锁外改 Settings） | 未修 | **仍未修** → R21-S2-10（残留登记）。 |
| R20-S2-11（`HideAndCloseFeatureWidgetAsync` 名 Async 实 void） | 未修 | **仍未修** → R21-S2-11（残留登记）。 |
| R20-S2-12（`CloseFeatureWidgetInstance` 丢 Task + 空 catch） | 未修 | **仍未修** → R21-S2-11（残留登记）。 |
| R20-S2-13（`App.xaml.cs` 匿名订阅 `InteractionActiveChanged` 不退订） | 未修 | 属 `App.xaml.cs` 范围，本轮未复核。 |
| R20 O-2（`Normalize` 不做墓碑剪枝） | 观察 | **仍成立** → O-9。 |
| R20 O-4（`_compactLayerRestoreFallbackTimer` 取消路径未验证） | 观察 | **已闭合**（E-20）。 |
| R20 O-6（`MoveAll.cs SetSurfaceCollapsed` 锁外原位写） | 观察 | **未复核** → O-10。 |

### 5.5 R20 待补空白闭合情况

| R20 列出的 Round 21 空白 | 状态 |
|---|---|
| ① `Collapse.cs` 剩余 3,588 行 | **已闭合**：5,438 行全文读完，新增 R21-S2-01 / -02 / -05。 |
| ② `CapsuleArrangement.cs` 全文（连续两轮空白） | **已闭合**：1,091 行全文读完，新增 R21-S2-04 / -15。 |
| ③ `Storage.cs` 全文 | **已闭合**：852 行全文读完，新增 R21-S2-08。 |
| ④ `WidgetCompactAnimationCoordinator` 合并语义 | **部分闭合**：`StartBoundsTransition` 的瞬时/动画双分支、`HasBoundsTransitionCapacity` 门控、watchdog 超时、`CommitCollapseAnimationBounds` 的 generation 校验均已核对；`WidgetCompactAnimationCoordinator` 本体在范围外，未读。 |
| ⑤ 实机验证 R20-S2-01 / -03 / -05 | **未闭合**（铁律禁止运行，见 §1.4）。 |

---

## §6 复核命令

> 以下命令均为只读，可在任意 Windows PowerShell 中直接执行以复核本报告结论。

```powershell
# ── 6.1 行数与文件数（§1.1） ─────────────────────────────
cd E:\DeskBox
$svc = Get-ChildItem 'src\DeskBox\Services\WidgetManager*.cs','src\DeskBox\Services\WidgetSessionManager.cs','src\DeskBox\Services\WidgetGroupSettings.cs','src\DeskBox\Services\WidgetLayoutStore.cs','src\DeskBox\Services\WidgetRegistry.cs','src\DeskBox\Services\WidgetContentFactory.cs'
$vw  = Get-ChildItem 'src\DeskBox\Views\WidgetWindowBase*.cs'
($svc + $vw).Count                                    # 期望 45
($svc + $vw | ForEach-Object { (Get-Content $_.FullName).Count } | Measure-Object -Sum).Sum   # 期望 29911

# ── 6.2 模式扫描（§1.2） ────────────────────────────────
$all = ($svc + $vw).FullName
Select-String -Path $all -Pattern 'async void'                    | Measure-Object   # 9
Select-String -Path $all -Pattern '\bcatch\b'                     | Measure-Object   # 160
Select-String -Path $all -Pattern '_ = '                          | Measure-Object   # 23
Select-String -Path $all -Pattern 'DispatcherQueue'               | Measure-Object   # 100
Select-String -Path $all -Pattern 'SemaphoreSlim'                 | Measure-Object   # 12
Select-String -Path $all -Pattern 'Interlocked'                   | Measure-Object   # 5

# ── 6.3 R21-S2-01 缩放清理链无 try/finally ──────────────
Select-String -Path 'src\DeskBox\Views\WidgetWindowBase.Interaction.cs' `
  -Pattern 'ResizeBorder_PointerReleasedCore|CommitInteractiveResizeBounds|EndWidgetBoundsInteraction' |
  ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
# 期望：738 CommitInteractiveResizeBounds(); 742 EndWidgetBoundsInteraction();
#      707 private void CommitInteractiveResizeBounds()（无 catch）

# ── 6.4 R21-S2-02 DisplayArea 无兜底（24 处 vs 1 处 HasUsableWorkArea） ──
Select-String -Path $all -Pattern 'DisplayArea\.GetFrom' | ForEach-Object { "{0}:{1}" -f $_.Filename, $_.LineNumber }
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'HasUsableWorkArea'

# ── 6.5 R21-S2-03 磁盘改名后落盘失败仅记日志 ────────────
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'FlushPendingSaveAsync' -Context 4,8
# 期望：2374-2382 命中 if (!persisted) { App.Log(...); }

# ── 6.6 R21-S2-04 arranged[id] 直接索引 + 无 catch ──────
Select-String -Path 'src\DeskBox\Services\WidgetManager.CapsuleArrangement.cs' -Pattern 'arranged\[' -Context 0,1
Select-String -Path 'src\DeskBox\Services\WidgetManager.CapsuleArrangement.cs' -Pattern 'finally \{|catch' |
  Where-Object { $_.LineNumber -ge 124 -and $_.LineNumber -le 215 }
# 期望：只有 finally，无 catch
Select-String -Path 'src\DeskBox\Services\WidgetCapsuleArrangementCalculator.cs' -Pattern 'Width <= 0|Height <= 0'

# ── 6.7 R21-S2-05 静态闸取消竞态 ────────────────────────
Select-String -Path 'src\DeskBox\Views\WidgetWindowBase.Collapse.cs' `
  -Pattern 'CompactExpansionWarmupGate|WaitForCompactExpansionWarmupGateAsync|gateEntered' |
  ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
# 期望：72 声明 static readonly；1203-1208 WaitAsync(ct) 后直接 return true

# ── 6.8 R21-S2-06 async lambda 交给 Action 型 API ───────
Select-String -Path $all -Pattern 'RunOrDefer\(async|TryEnqueue\(async' |
  ForEach-Object { "{0}:{1}: {2}" -f $_.Filename, $_.LineNumber, $_.Line.Trim() }
Select-String -Path 'src\DeskBox\Platform\UiDispatch.cs' -Pattern 'public static (void|Task) '
# 期望：:262 RunOrDefer(Action)；:248 RunAsync(Func<Task>)
# 逐条检查 9 个命中点，只有 WidgetManager.cs:897 与 ZOrder.cs:650 无 try/catch

# ── 6.9 R21-S2-07 / -11 丢弃 Task ───────────────────────
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'public void RemoveWidget\(string' -Context 0,4
Select-String -Path 'src\DeskBox\Services\WidgetManager.FeatureWidgets.cs' -Pattern '_ = RunOnUiThreadAsync|catch\s*$' -Context 0,3

# ── 6.10 R21-S2-08 枚举无兜底 ───────────────────────────
Select-String -Path 'src\DeskBox\Services\WidgetManager.Storage.cs' -Pattern 'EnumerateDirectories' -Context 6,4

# ── 6.11 R21-S2-09 SaveAsync 无 CanWrite 守卫（R20-S2-09 残留） ──
Select-String -Path 'src\DeskBox\Services\WidgetLayoutStore.cs' -Pattern 'CanWrite|SaveAsync|SaveCheckedAsync' |
  ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
# 期望：:98 CanWrite 定义；:206 SaveAsync 无守卫；:214-216 SaveCheckedAsync 有守卫

# ── 6.12 R21-S2-13 墓碑未过滤 ───────────────────────────
Get-Content 'src\DeskBox\Services\WidgetManager.cs' | Select-Object -Skip 1985 -First 40 |
  Select-String -Pattern 'foreach|IsDeleted'
# 期望：:1987 foreach (WidgetConfig widget in settings.Widgets) 且附近无 IsDeleted

# ── 6.13 R21-S2-15 MemberSlots 唯一写入点 ───────────────
Select-String -Path 'src\DeskBox\Services\*.cs' -Pattern 'MemberSlots' |
  ForEach-Object { "{0}:{1}: {2}" -f $_.Filename, $_.LineNumber, $_.Line.Trim() }
# 期望：只有 CapsuleArrangement.cs:388 读、:1020 写、:1083 声明

# ── 6.14 R21-S2-16 FindConfig 不过滤墓碑 ────────────────
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'private WidgetConfig\? FindConfig' -Context 0,4

# ── 6.15 §4.2 全局异常处理（定级依据） ─────────────────
Select-String -Path 'src\DeskBox\App.xaml.cs' -Pattern 'UnhandledException|e\.Handled' |
  ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }
# 期望：539 订阅；7009 e.Handled = true

# ── 6.16 §4.3 已排除候选的反向求证点 ────────────────────
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'CloseAll|SettingsChanged -=|InteractionActiveChanged -=' |
  ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }          # E-2
Select-String -Path 'src\DeskBox\Views\WidgetWindowBase.Collapse.cs' -Pattern 'CleanupWidgetCollapse|CancelDeferredExpandedLayerRestore' |
  ForEach-Object { "{0}: {1}" -f $_.LineNumber, $_.Line.Trim() }          # E-3 / E-20
Select-String -Path 'src\DeskBox\Services\WidgetManager.cs' -Pattern 'internal void ReconcileFrozenBackdropSampleAfterBoundsTransition' -Context 0,8  # E-7
Select-String -Path 'src\DeskBox\ViewModels\WidgetViewModel.Operations.cs' -Pattern 'SetPositionLocked' -Context 0,12   # E-9
Select-String -Path 'src\DeskBox.Abstractions\Models\WidgetConfig.cs' -Pattern 'public string Name'                    # E-10
Select-String -Path 'src\DeskBox\Services\WidgetGroupSettings.cs' -Pattern 'RemoveAll\(widget => widget is null\)'      # E-11
```

---

## §7 自评

### 7.1 本轮做对了什么

1. **补齐了 R20 的全部四个结构性空白**：`Collapse.cs`（5,438 行全文）、`CapsuleArrangement.cs`（1,091 行全文）、`Storage.cs`（852 行全文）、`Groups.cs` 尾段（1,964-3,744）。其中 `Collapse.cs` 与 `CapsuleArrangement.cs` 各贡献了本轮最高价值的立案（R21-S2-02 / -05 与 -04 / -15）。
2. **主动推翻了自己的最强假设**（§4.2）。这是本轮质量的关键分水岭：若不做 `App.xaml.cs` 的全局异常处理核实，我会把 3 条 P2 误报成 P0，整份报告的可信度会被 lead 一次性否决。
3. **严格区分「新立案」与「残留」**。R20 的 4 条未修 P3 以残留形式登记并标注原编号，既不重复计数（避免虚报工作量），也不丢失追踪链。
4. **20 条已排除候选（E-1 ～ E-20）逐条给出反向求证依据**，全部可被 §6 的命令复核。这比立案本身更能节省后续轮次的成本。
5. **深读量 18,240 行 / 61.0% 覆盖率**，远超 10,000 行目标，且 12 个全文精读文件覆盖了本段全部高复杂度状态机。

### 7.2 本轮的不足

1. **未做任何动态验证**。R21-S2-01 / -02 / -04 的触发概率、R20-S2-01 / -03 / -05 的实机行为，全部只能给静态推断。尤其 R21-S2-04 定为 P2 · 置信度中，其「工作区退化为 0×0」的可达性我只有代码推理（`DisplayArea` 在拓扑切换期的行为），没有实证。**建议 lead 安排一次显示器热插拔 + 折叠的实机验证**，若不可达则应降为 P3。
2. **`ZOrder.cs` 仍有约 1,300 行未深读**（1-460、660-960、1210-1596、1755-1907），其中包括 `TemporaryRaise` 的完整生命周期与 `TryRestoreRaisedWidgetsAfterInteraction`。Z 序恢复是本项目历史上缺陷最密集的领域（文档里 R8/R18 的大量 feedback 编号），这块空白是本轮最大的风险敞口。
3. **`FeatureWidgets.cs` 约 1,040 行未深读**（1-588、657-884、1030-1094），`_featureWidgetUpdateLocks` 的按 kind 锁语义只做了签名核对。R21-S2-10 的「锁外改 Settings」结论是从 `RestoreWidgetsAsync` 的调用顺序推断的，未逐行验证 `RepairLegacyContentFeatureFileShells` 内部。
4. **范围外的关键协作者未读**：`WidgetCompactAnimationCoordinator`（帧预算合并语义）、`WidgetLayerService`（z 序与 band 的权威实现）、`WidgetGroupChromePolicy`、`WidgetGroupFirstFrameBudgetPolicy`。本报告对这四者的行为描述全部来自调用点注释，属二手证据。
5. **`MoveAll.cs` 的 R20 O-6 未复核**（O-10），是明确的已知缺口而非疏漏。

### 7.3 对 lead 的建议

- **优先复核 R21-S2-01 与 R21-S2-02**：这两条是同一根因（`DisplayArea` 无兜底）的两个受害者，且 R21-S2-01 的后果（Smart 折叠永久失效 + 缩放引导浮层残留）用户可感知。修法成本低（一个 try/catch + 一个 finally 重排），收益高。
- **R21-S2-03 建议与 R20-S2-02 的整改模式对齐**：项目已经建立了「先写盘、后改磁盘」的正确范式（`RemoveWidgetAsync`），`RenameWidgetCoreAsync` 是唯一没跟上的写路径，属明显遗漏而非设计选择。
- **H-1（`DisplayAreaSafe` 帮助类）值得单独立项**：它不是 24 个独立 bug，而是一个缺失的抽象层。一次性引入可以把 R21-S2-02 / -04 / -12 三条一并消掉，并防止后续新增调用点重蹈覆辙。
- **Round 22 应补 `ZOrder.cs` 剩余 1,300 行与 `FeatureWidgets.cs` 剩余 1,040 行**，这两块是 S2 段仅剩的结构性空白。
- **本报告的 P0 = 0 结论依赖 `App.xaml.cs` 的全局异常处理器存在**。若后续有人为了「让崩溃可见」而移除 `e.Handled = true`，R21-S2-01 / -02 / -04 会立刻升级为 P0 —— 建议在 `OnUnhandledException` 处加注释说明这个定级耦合。

---

*报告结束。全部结论均为静态阅读所得，未执行任何构建、测试或运行。*
