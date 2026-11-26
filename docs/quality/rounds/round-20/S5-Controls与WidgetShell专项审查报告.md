# Round 20 · S5 段：Controls 根层与 WidgetShell 专项审查报告

- 审查对象：`src/DeskBox/Controls/` 根层（70 个文件）+ `Controls/WidgetShell.xaml(.cs)` + `Controls/WidgetShellContentHost.cs` + `Views/ContentWidgetWindow.NativeDragDrop.cs` + `Helpers/WidgetTextShadow.cs` + `Services/Localized.cs`
- 审查方式：**纯静态**（未运行应用、未 build/test、未修改任何源码/配置/脚本/测试）
- 审查轮次：Round 20（承接 R19-S5，去重基线 round-17/18/19 台账）
- 报告路径：`docs/quality/rounds/round-20/S5-Controls与WidgetShell专项审查报告.md`
- 编码：UTF-8 无 BOM

---

## 0 摘要

R19-S5 只对 `WidgetShell.xaml.cs`（5904 行）做了模式扫描，对 `ContentWidgetWindow.NativeDragDrop.cs`（2055 行）只做了抽样，`Helpers/WidgetTextShadow.cs`（844 行）与 `Services/Localized.cs`（338 行）完全空白 —— 这是 R19 §7 自述的**最大空白**。本轮对该四项全部做了分段深读，并把 R19-S5 的 15 条立案逐条复核。

**结论概览：**

1. **新立案 14 条**：P0 0 / P1 0 / **P2 2** / P3 12。
2. **R19-S5 复核**：R19-S5-01 确认**已修且无回归**；R19-S5-02 ~ S5-15 共 **14 条全部仍然存在**，级别不变，本轮补充了更精确的机制证据（见 §2.15）。
3. 最值得先看的两条 P2 都与"**异步副作用挂在同步生命周期契约上**"（R19 跨段共性 C-1′）同源：
   - **R20-S5-01**：路由 Drop 到达即无条件打"完成戳"，但回执只有 `FileSurfaceContent` 一处会发 → 落点在标题栏/胶囊区/组标题条时原生回退会静默放弃，用户拖进来的文件**没有任何反馈地消失**（且紧凑模式下这就是整个控件表面）。
   - **R20-S5-02**：`WidgetShellContentHost.CompleteTransition` 里 `_activeTransition = null` 写在 `_completeTransition()` **之后**，一旦 shell 侧收口抛异常，host 永久卡在"有活动过渡"，此后每次 `PrepareContentAsync` 都抛 `InvalidOperationException`，只有关窗口才能恢复；回滚路径 `RollbackTransition` 的顺序恰好相反（先置空再回滚），两条路径不对称。
4. `WidgetTextShadow.cs` 深读后**未立案**：附件/宿主/表达式动画/回调令牌的生命周期收口（`ReleaseComposition` → `UnwatchText` → `RemoveHost` 的固定顺序、`ConditionalWeakTable` + 弱引用台账、`MaxAttachRetries` 上界）是本次审查里质量最高的一段，仅有 2 条观察（§3.7/§3.8）。
5. 视觉状态机"未收口"在本轮拿到**实证**：同一文件内存在**三种** storyboard 收口写法（`onCompleted` 回写 / `Begin` 不传 onCompleted / 直接写基值后 `Begin`），其中两处（`TriggerEdgeGlowFlash`、`TriggerCapsuleBounce`）会产生可复现的视觉残留（R20-S5-03）。

---

## 1 覆盖率

### 1.1 文件级覆盖

| 文件 | 实测行数 | 覆盖方式 | 覆盖度 |
|---|---|---|---|
| `src/DeskBox/Controls/WidgetShell.xaml.cs` | 5904 | **全量分段深读**（1-600 / 601-1300 / 1301-2100 / 2101-2610 / 2611-3210 / 3211-3910 / 3911-4610 / 4611-5310 / 5311-5909） | 100% |
| `src/DeskBox/Controls/WidgetShell.xaml` | 940 | 结构 + 定点（140-269 / 776-940）+ 全量元素名扫描 | ~75% |
| `src/DeskBox/Controls/WidgetShellContentHost.cs` | 635 | 全量深读 | 100% |
| `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs` | 2055 | **全量分段深读**（1-700 / 701-1400 / 1401-2055） | 100% |
| `src/DeskBox/Helpers/WidgetTextShadow.cs` | 844 | 全量深读（1-240 / 241-570 / 571-844） | 100% |
| `src/DeskBox/Services/Localized.cs` | 338 | 全量深读 | 100% |
| `src/DeskBox/Controls/WidgetFeedbackPresenter.xaml.cs` | 298 | 全量深读 | 100% |
| `src/DeskBox/Controls/WidgetGroupTitleSwitcher.Tabs.cs` | 789 | 定点深读（30-119 / 590-739 / 730-789）+ 全文模式扫描 | ~55% |
| `src/DeskBox/Controls/WidgetGroupTitleSwitcher.Interaction.cs` | 1049 | 定点深读（280-349 / 395-454 / 890-1049） | ~30% |
| `src/DeskBox/Controls/MarkdownDocumentView.cs` | 1341 | 定点（280-359，计时器规范样板） | ~8% |
| `src/DeskBox/Platform/Win32Helper.cs` | — | 定点（608-657，HDROP 生命周期） | 该域 100% |
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs` | — | 定点（3360-3449，回执唯一出口） | 该域 100% |
| `src/DeskBox/Controls/DesktopOrganizationTaskView.Actions.cs` | 415 | 异常结构扫描（27 处 try/catch/finally 交错） | 该域 100% |
| `src/DeskBox/Controls/` 根下其余 60 文件 | — | 全文模式扫描（`async void` / `DispatcherQueue.CreateTimer` / `Storyboard.Completed +=` / 硬类型转换 / 裸 catch） | 模式级 |

### 1.2 方法级覆盖（`WidgetShell.xaml.cs`）

242 个成员逐一过目，其中下列状态机方法做了逐行深读（这些是 R19 完全没进入的区域）：

- 折叠/展开过渡：`SetCollapsed`(1952) / `PrepareCompactTransition`(2102) / `StartCompactTransitionFades`(2175) / `ResyncCompactTransitionFades`(2195) / `SetCompactTransitionProgress`(2211) / `StartCompactCompositionTransition`(2298) / `StopCompactCompositionTransitionAnimations`(2486) / `CompleteCompactTransition`(2568) / `CancelCompactTransition`(2580) / `ResetCompactTransitionVisuals`(2590) / `WarmCompactExpansionLayout`(2011)
- 内容切换过渡：`BeginContentSnapshotTransitionAsync`(1304) / `BeginContentTransition`(1370) / `CompleteContentTransition`(1407) / `AnimateContentTransitionAsync`(1564) / `RollbackContentTransition`(1784) / `BeginResponsiveLayoutTransition`(1831) / `FreezeTransitionContentLayout`(1885)
- chrome 模式：`ApplyChromeMode`(4663) / `ApplyActionButtonVisibility`(4762) / `SetOverlayChromeVisible`(4773) / `ApplyActionButtonSurface`(4791) / `UpdateTitleBarContentVisibility`(4648)
- 悬停/键盘路由：`ShellRoot_PointerEntered/Exited`(4407/4472) / `ResetTransientCompactPointerState`(918) / `ResetCompactInteractionRegions`(5161) / `UpdateCompactInteractionRegionHighlights`(5120) / `AnimateOpacity`(5129) / `CollapsedChromeLayer_GotFocus/LostFocus`(5222/5234) / `QueueCompactActionRegionRefreshAfterExit`(5208)
- 拖拽手柄：`OverlayDragHandle_PointerPressed/Moved/Released/CaptureLost`(5652/5711/5736/5762) / `EndDragHandlePress`(5777) / `UpdateOverlayDragHandleVisual`(5803)
- 标题栏点击折叠：`TitleBarGrid_PointerPressed/Moved/Released/CaptureLost`(5535/5564/5578/5589) / `RaiseTitleBarClickCollapse`(5608) / `TitleBarClickCollapseTimer_Tick`(5638) / `StopTitleBarClickCollapse`(5647)
- 走马灯/环境动画：`QueueCompactMarquee`(4053) / `StartCompactMarqueeIfNeeded`(4088) / `MeasureCompactTextWidth`(4205) / `StopCompactMarquee`(4222) / `ReleaseCompactMarqueeDelayTimer`(4238) / `ApplyParticles`(3647) / `StartParticleAnimation`(3730) / `ParticleAnimationBatch_Completed`(3847)
- 自动化属性：`SetAccessibleLabel`(3118) / `ApplyCompactActionLabels`(3103) / `ApplyCompactLiveState`(3192)

### 1.3 未覆盖 / 部分覆盖（诚实声明）

| 区域 | 状态 | 原因 |
|---|---|---|
| `WidgetGroupTitleSwitcher.xaml.cs`（1292 行） | **未读**，仅经 Tabs/Interaction 分部与调用点推断 | 预算；其分部已被 Tabs.cs/Interaction.cs 覆盖到交互主干 |
| `WidgetGroupTitleSwitcher.Interaction.cs` 455-890（约 435 行） | 未读 | 同上；该段是身份切换 storyboard 的构造细节 |
| `WidgetIconCustomizer.xaml.cs`(226) / `WidgetBackgroundCustomizer.xaml.cs`(203) | **未读** | 预算；两者仅通过 `WidgetShell` 的 DP 回调间接可见 |
| `WidgetTitleIcon.xaml.cs`(437) | 仅读调用契约（`Mode`/`Glyph`/`LabelText`/`IconSize`/`SetSurfaceCornerRadiusOverride`），未读实现 | R19 §3.3 已观察"每次 DP 变化全量重建视觉"，本轮未取得新证据，故不重复立案 |
| `FileItem*`（8 文件 ~1930 行） | 模式扫描 | 其拖放数据对象部分已由 R19/DEF-177 覆盖，未发现新增模式偏差 |
| `ScreenshotAnnotationLayer.xaml.cs`(1721) / `ScreenshotAnnotationRasterizer.cs` | 模式扫描 | DEF-189（GDI P/Invoke 越 Platform 边界）仍开放，不重复立案 |
| `MarkdownDocumentView.cs` / `MarkdownSourceEditor.xaml.cs` | 定点（计时器样板） | 剩余未读 |
| `DesktopOrganizationTaskView.*`（6 分部 ~1300 行） | 异常结构扫描 + `Actions.cs` 全量 | `async void` 全部有 try/catch/finally，未发现缺口 |
| `SettingsComboBox` / `SettingsMultiSelectMenu` / `SettingsBindingConverters` | 未读 | 预算 |

### 1.4 方法与判定口径

- **去重**：先查 `docs/quality/defect-ledger.md` round-17/18/19 段与 `round-19/S5-*` 报告；已修仍存在 → 标"疑似回归"；未修且认同 → 标"复核确认（延续 R19-S5-nn）"并沿用原级别，不另开 R20 号。
- **级别**：P0 崩溃/数据丢失必现；P1 常见条件下功能完全失效或不可逆损坏；P2 特定条件受损/静默失败/可恢复不一致；P3 健壮性/一致性/可维护性。
- **置信度**：凡未取到运行时证据、仅由静态调用链推断者，正文标「推断」并降一级置信度；已排除项必须写推翻依据（§4.2）。
- **计时器/订阅台账**：以 `Controls/MarkdownDocumentView.cs:302-338` 与 `WidgetShell.xaml.cs:4070-4078 + 4238-4249` 作为项目内"规范样板"（`??=` 懒建 + `PerformanceLogger.RecordTransientUiTimerCreated/Released` + `Tick -=`），偏离即记账。

---

## 2 缺陷清单

> 编号规则：`R20-S5-nn` 为本轮新立案。R19 已立案且仍存在者列于 §2.15，沿用 R19 编号，不重复占用 R20 号。

### R20-S5-01　P2　路由 Drop 抢打"完成戳"，回执只有一处出口 → 落点在非文件表面时拖放静默丢失

**位置**

- `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:506-523`（`GroupFileDrop_Drop`）
- 同文件 `:531-545`（`NotifyXamlDropResult`）
- 同文件 `:1785-1862`，关键 `:1805-1818`（`CompleteNativeFileDropFallbackAsync` 静默放弃分支）
- 同文件 `:678-744`，关键 `:702-706`（轮询回退的代际判定）
- 同文件 `:555-599`（`BeginGroupFileDropTracking`）
- 回执唯一出口：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:3424`（`NotifyHostXamlDropResult`，定义在 `:3400-3431`）

**现象**

`InstallGroupFileDropFallbackHandlers`（`:422-449`）把 `DragEnter/DragOver/DragLeave/Drop` 以 `handledEventsToo: true` 挂在 `RootGrid`（整个窗口根）上。任何一次 Drop 到达都会执行：

```csharp
// :517-522
_isXamlDropPending = true;
lock (_xamlDropGate) { _lastXamlFileDropUtc = DateTimeOffset.UtcNow; }
StopGroupFileDropTracking(disposeCachedBatch: true);
```

而 `_isXamlDropPending` 的**唯一**清除入口是 `NotifyXamlDropResult`（`:531-545`），它的**唯一**调用点是 `FileSurfaceContent.xaml.cs:3424`。

于是当 Drop 落点在 `RootGrid` 之内、但**不在 `FileSurfaceContent` 自己的 Drop 面上**时（`WidgetShell` 标题栏、`CollapsedChromeLayer` 紧凑胶囊、`WidgetGroupTitleSwitcher` 的 Tab 条、组内非文件成员的内容区、控件内边距），没有任何代码会回执：

1. `_isXamlDropPending` 保持 `true`；
2. 同一手势的原生回退 `CompleteNativeFileDropFallbackAsync` 在 `:1805-1818` 等到 `120 + 300 ms` 后仍见 pending → `return`（只有 `App.LogVerbose`）；
3. 轮询回退已因 `StopGroupFileDropTracking` 里的 `_groupFileDropGeneration++` 在 `:702-706` 代际失配而退出；
4. 预缓存批次已被 `disposeCachedBatch: true` 释放，临时物化目录被 `finally` 清理。

**触发条件**：文件资源管理器 → 拖入一个紧凑（collapsed）文件控件，或拖到展开控件的标题栏/组标题条上。紧凑模式下 `CollapsedChromeLayer` 就是控件的全部可见表面，因此这不是边缘场景。

**影响**：拖放光标一路显示"可放下"，松手后**没有任何导入、没有任何提示、没有 toast**；`WidgetShell.ShellRoot_Drop`（`WidgetShell.xaml.cs:5261-5265`）只做 `EndShellDragSession(false)` 与 `CompactDropCompleted`，不涉及导入也不回执。用户感知为"文件被吞掉了"。

**为什么不是 P1**：源文件是否被 shell 删除取决于 OLE `IDropTarget::Drop` 同步返回的 effect，该链路已由 **R19-S10-03（P2，待修）** 单独覆盖（"延迟拖放先写完成回执、再发现导入忙，删文件后不回写回执"）。本条的独立缺陷是**回执协议只有一个出口**，不与 R19-S10-03 重复。

**建议**：`GroupFileDrop_Drop` 不应在"到达"时无条件置 pending；应改为"由实际接手的处理器回执，超时未回执则视为未接手并放行原生回退"，或把 pending 改为带手势 id 的票据（只有同一手势的回执才能清票）。最低成本修法：在 `WidgetShell.ShellRoot_Drop` 与组标题条 Drop 路径补 `NotifyXamlDropResult(false, ...)`。

**置信度**：高（静态调用链完整，唯一出口经全仓 grep 确认）。

---

### R20-S5-02　P2　`CompleteTransition` 抛异常后 host 永久卡在"有活动过渡"，只有关窗口能恢复

**位置**

- `src/DeskBox/Controls/WidgetShellContentHost.cs:391-432`（`CompleteTransition`），关键 `:405-408`
- 对照 `:434-469`（`RollbackTransition`），关键 `:442` 与 `:448`
- 抛出源：`src/DeskBox/Controls/WidgetShell.xaml.cs:1407-1420`（`CompleteContentTransition`）
- 卡死后每次调用都会抛：`:108-113`

**现象**

```csharp
// WidgetShellContentHost.cs:403-410（结构）
_completeTransition();      // = WidgetShell.CompleteContentTransition
_activeTransition = null;   // ← 只有上一行成功才会执行
_activeTransition.MarkCompleted();
```

`_completeTransition` 是 `WidgetShell.CompleteContentTransition` 的委托，其函数体为：

```csharp
// WidgetShell.xaml.cs:1407-1420
try {
    ResetContentTransitionVisuals();       // 内含 GetElementVisual / StopAnimation
    _isContentSnapshotTransitionActive = false;
    OutgoingContentPresenter.Content = null;
    ...
} finally { ResumeFileSurfaceItemTransitions(); }
```

`ResetContentTransitionVisuals()`（`:1729-1732`）→ `SetContentTransitionVisuals`（`:1734-1743`）会调用 `ElementCompositionPreview.GetElementVisual(...)` 与 `visual.StopAnimation(...)`；在元素已脱离视觉树/正在关闭的窗口上，这两个 API 会抛 `ArgumentException` / `ElementNotAvailableException`。一旦抛出，`_activeTransition` 保持非 null，`MarkCompleted()` 未执行。

之后**任何**内容切换都会在 `PrepareContentAsync:108-113` 命中：

```csharp
if (_activeTransition is not null) {
    DisposeContentOnce(content);
    throw new InvalidOperationException(
        "A content transition must be completed or rolled back before preparing another content.");
}
```

唯一解锁路径是 `DisposeContent()`（`:343-389`）或重建窗口。

**对照证据（顺序不对称）**：`RollbackTransition`（`:434-469`）在 `:442` 就先把 `_activeTransition = null`，再在 `:448` 调 `_rollbackTransition(...)`，因此回滚路径即使委托抛异常也不会卡死。两条路径对"先置空还是先执行"的选择相反，说明这不是刻意的设计约定。

**触发条件**：`CompleteContentTransition` 抛异常（组切换 / 成员切换收口时元素已卸载）。属"特定条件"，但后果是**会话级不可逆**（换 widget 内容永久失效，只能关窗）。

**建议**：与 `RollbackTransition` 对齐 —— 先 `var transition = _activeTransition; _activeTransition = null;` 再执行委托，异常照旧向上抛但不再污染状态机；`MarkCompleted()` 放到 `try` 前或 `finally`。

**置信度**：中高（顺序不对称是硬证据；抛异常的具体概率未实测，故不升 P1）。

---

### R20-S5-03　P3　两处 storyboard 未回写基值，`Stop()` 后视觉跳变/永久残留

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:3931-3947`（`TriggerEdgeGlowFlash`）
- 同文件 `:3949-3976`（`TriggerCapsuleBounce`）
- 基值写入点：`:3546-3560`（`ApplyEdgeGlow`，`Opacity = 0.56`）、`:3952-3953`（`ScaleX/Y = 0.92`）
- 停止点：`:583-594`（`StopTransientCompactStoryboards`）、`:2486-2566`（`StopCompactCompositionTransitionAnimations`）、`:2590-2606`（`ResetCompactTransitionVisuals`，**不碰** `CompactIdentityPulseTransform`）

**现象**

同一文件内存在三种互不相同的 storyboard 收口写法：

| 写法 | 代表 | 后果 |
|---|---|---|
| A. `Begin(sb, key, onCompleted)` 回写静止值 | `AnimateCompactLiveChange` `:4043-4050`；`UpdateOverlayDragHandleVisual` `:5838-5852` | 正确 |
| B. `Begin(sb)` 不传 onCompleted，动画终值 = 期望静止值 | `ApplyFullBleedVisibility` `:3427-3471`（`StoryboardSlot` 自会收口） | 正确 |
| C. **先写基值，再 `Begin(sb)` 不传 onCompleted** | `TriggerCapsuleBounce` `:3952-3976` | 错误 |

C 类具体后果：

- **`TriggerCapsuleBounce`**：`:3952-3953` 把 `CompactIdentityPulseTransform.ScaleX/Y` 写成 `0.92`（作为动画起点），随后动画把值带到 `1` 并 hold。此时**基值仍是 0.92**。任何 `Storyboard.Stop()` 都会把属性打回基值 —— 即胶囊瞬间缩到 92% 并停在那里。`StopTransientCompactStoryboards` 由 `SetCollapsed`（`:1952-2000` 首行）与 `Unloaded`（`:514-526`）调用，所以**每次折叠/展开都会让胶囊永久停在 92%**，直到下一次 bounce 动画重新把值带到 1。`ResetCompactTransitionVisuals`（`:2590-2606`）复位了 7 个元素的 Opacity 与 `FullBleedScaleTransform`，但**没有** `CompactIdentityPulseTransform`。
- **`TriggerEdgeGlowFlash`**：`:3931-3947` 的 `Begin(sb)` 未传 `onCompleted`，动画 `From = 0.9, To = 0.45, AutoReverse = true` 结束后 hold 在 `0.9`，而 `ApplyEdgeGlow` 写入的基值是 `0.56`（`:3549-3551`）。不折叠时绿光边缘**永久停在 0.9**（比设计亮 60%）；折叠时 `Stop()` 又让它突然跳到 0.56。

**影响**：纯视觉，可恢复（下一次同类动画会覆盖），但残留是**持续可见**的，且 `ApplyEdgeGlow` 之后不会再被调用（只在 `SetCompactPresentation` 全量路径里），所以残留会一直存在到下一次 presentation 全量刷新。

**建议**：统一采用 A 写法 —— 在 `onCompleted` 里写回 `CompactIdentityPulseTransform.ScaleX/Y = 1` 与 `CompactEdgeGlowBrush` 的目标不透明度；或改用 `StoryboardSlot.Begin(sb, key, onCompleted)` 让槽统一收口。

**置信度**：高（三种写法的差异是文件内可直接对照的硬证据；具体残留值取决于 WinUI 的 hold/Stop 语义，属标准行为）。

---

### R20-S5-04　P3　紧凑层键盘焦点只刷新操作按钮，不刷新重排手柄；且每次 Tab 触发一次淡出淡入

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:5222-5226`（`CollapsedChromeLayer_GotFocus`）
- 同文件 `:5234-5238`（`CollapsedChromeLayer_LostFocus`）
- 同文件 `:4805-4856`（`ApplyCompactActionVisibility`，用 `IsActiveFor(visible)` 做幂等）
- 同文件 `:4858-4897`（`UpdateCompactReorderHandleVisual`，同样 `IsActiveFor`）
- 对照（指针路径两者都调）：`:4407-4427`、`:4472-4497`

**现象**

```csharp
// :5222-5226
private void CollapsedChromeLayer_GotFocus(object sender, RoutedEventArgs e)
    => ApplyCompactActionVisibility();
// :5234-5238
private void CollapsedChromeLayer_LostFocus(object sender, RoutedEventArgs e)
    => ApplyCompactActionVisibility();
```

两个处理器**只**调 `ApplyCompactActionVisibility()`，从不调 `UpdateCompactReorderHandleVisual()`。而指针路径（`ShellRoot_PointerEntered/Exited`）两者都调。

两个后果：

1. **功能不一致**：只用键盘（Tab / 方向键）进入紧凑控件时，操作按钮会出现，但**重排手柄永远不出现**，键盘用户无法发现"可拖动重排"这一能力。
2. **闪烁**：`GotFocus`/`LostFocus` 是路由事件，焦点在 `CollapsedChromeLayer` 内的兄弟元素间移动时，会先 `LostFocus`（`visible → false`）再 `GotFocus`（`visible → true`）。`ApplyCompactActionVisibility` 内部以 `visible` 作为 `StoryboardSlot` 的 key 并调 `IsActiveFor(visible)`，key 变化即重启 → **每次 Tab 切换都播放一次淡出+淡入**。

**建议**：两个处理器改为调用与指针路径相同的组合（`ApplyCompactActionVisibility()` + `UpdateCompactReorderHandleVisual()`），并把"是否可见"从"是否聚焦"改为"聚焦元素是否仍在层内"（用 `FocusManager.GetFocusedElement` 判断，而不是靠 `LostFocus` 的瞬时事件）。

**置信度**：高（第 1 点直接可读；第 2 点的闪烁依赖 WinUI 路由事件顺序，属标准行为）。

---

### R20-S5-05　P3　`OverlayDragHandle_PointerPressed` 丢弃 `CapturePointer` 返回值，捕获失败即状态机卡死

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:5652-5709`，关键 `:5701`
- 唯一出口：`:5777-5792`（`EndDragHandlePress`）
- 对照（说明设计上依赖 CaptureLost 收口）：`:5589-5598`（`TitleBarGrid_PointerCaptureLost`）、`:5762-5775`（`OverlayDragHandle_PointerCaptureLost`）

**现象**

```csharp
// :5701（返回值被丢弃）
DragHandleElement.CapturePointer(e.Pointer);
```

同一方法在 `:5695` 前后置 `_isDragHandlePressed = true`、在 `:5679-5683` 置 `_pendingDragHandleClickAction`。若 `CapturePointer` 返回 `false`（指针已被别的元素捕获、元素不在树上、触摸/笔已被系统接管），后续的 `PointerMoved` / `PointerReleased` / `PointerCaptureLost` **一个都不会到达**：

- `_isDragHandlePressed` 永久为 `true`；
- `_pendingDragHandleClickAction` 永久残留；
- `UpdateOverlayDragHandleVisual`（`:5803-5853`）里 `showCollapseCue = ... && !_isDragHandlePressed` 恒为 false → **折叠提示永久消失**；
- 窗口拖拽再也起不来（`_isDragHandlePressed` 是 `EndDragHandlePress` 的唯一前置）。

同文件的 `TitleBarGrid_PointerPressed` 路径对同一问题的处理是"靠 `PointerCaptureLost` 兜底"，而捕获失败时 `PointerCaptureLost` 根本不会触发 —— 兜底假设不成立。

**建议**：`if (!DragHandleElement.CapturePointer(e.Pointer)) { _isDragHandlePressed = false; _pendingDragHandleClickAction = DragHandleClickAction.None; return; }`。

**置信度**：高（`CapturePointer` 可返回 false 是 WinUI 公开契约；触发概率未实测）。

---

### R20-S5-06　P3　`InstallNativeFileDropBridge` 异常路径无法释放已挂满回调的 `NativeDropTarget`

**位置**

- `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:85-155`，关键 `:143-148`
- 关联（同族，见 §3.4）：`:183-195`（`HasRegisteredContentBridgeDropTarget`）

**现象**

`InstallNativeFileDropBridge` 在 `try` 块内 `new NativeDropTarget(...)`，挂 11 个回调/探针（DragEnter / DragOver / DragLeave / DropIntent / Drop / `LaunchDropHandler` / 三个 Blocked 探针 / `Undecorated` 探针等）后调 `Register()`。`catch` 只写日志：

```csharp
// :143-148
catch (Exception ex) {
    App.Log("[DropTarget] Failed to register grouped IDropTarget hwnd=0x{...}: {ex.Message}");
}
```

`target` 是 `try` 内的局部变量，`catch` 里拿不到它 → 已创建的 `NativeDropTarget`（持有 COM `IDropTarget` 实现、HWND 引用与 11 个订阅）**永远不会被 `Dispose()`**。`NativeFileDropRegistrationTimer_Tick`（`:216-241`）最多重试 40 次（`>= 40` 才停），因此最坏情况下每次窗口生命周期累积 **40 个**未释放对象。

对照：`RemoveNativeFileDropBridge`（`:786-815`）明确对每个 target 解订阅 + `Dispose()`，说明"必须 Dispose"是本文件的既定契约，只有异常路径漏了。

**建议**：把 `NativeDropTarget? target = null;` 提到 `try` 外，`catch` 里 `target?.Dispose()`。

**置信度**：高（作用域是硬证据）。

---

### R20-S5-07　P3　`AnimateOpacity` 用动画进行中的当前值判等，中途改目标会被误判"已到位"

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:5129-5159`，关键 `:5134`
- 调用方：`:5120-5127`（`UpdateCompactInteractionRegionHighlights`）

**现象**

```csharp
// :5134
if (Math.Abs(element.Opacity - target) < 0.01) return;
```

`element.Opacity` 在动画运行期间读的是**动画当前值**（composition/DP 动画的 `GetValue` 返回生效值，不是基值）。若上一次动画正朝 0.26 走、走到 0.259 时用户快速切到"目标 0.26"的分支，判等成立 → 直接 `return`，动画被跳过，元素停在 0.259 而非精确 0.26（影响很小）；更实际的问题是**反向切换**：动画从 0.4 往 0 走、走到 0.005 时目标改为 0.4 → 判等 `|0.005 - 0.4| = 0.395` 不成立，正常。真正危险的是"目标与当前值恰好接近但方向相反"的时刻，此时 `return` 会让**上一次动画继续跑向旧目标**，与新的语义状态背离。

由于该方法是 `StoryboardSlot` 的唯一写入口，且紧凑控件的高亮/悬停区域由 5 个指针进入/退出处理器高频驱动（`:4941-5084`），这一时刻并不罕见。

**建议**：比较对象改为"记录的目标值"（例如在 `attachment`/字段里缓存 `_lastHighlightTarget`），或先 `element.ClearValue(OpacityProperty)` 再比较。

**置信度**：中（判等语义推断自 WinUI 动画值优先级；实际观感未实测）。

---

### R20-S5-08　P3　`CollapsedChromeLayer_SizeChanged` 的 650ms 走马灯延迟被随后入队的 300ms 覆盖

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:4317-4327`（`QueueCompactMarquee(650)`）
- 同文件 `:2853-2946`（`ApplyCompactAdaptiveLayout` 末尾 `QueueCompactTextViewportWidths()`）
- 同文件 `:2948-2967`（入队）
- 同文件 `:3052-3086`（`UpdateCompactTextViewportWidths` 内 `StopCompactMarquee(); ... QueueCompactMarquee();`）
- 同文件 `:4053-4078`（`QueueCompactMarquee` 默认 300ms）

**现象**

```csharp
// :4317-4327
if (!_isCollapsed) return;
StopCompactMarquee();
ApplyCompactAdaptiveLayout();   // ← 内部同步调用，末尾 QueueCompactTextViewportWidths() 入队
QueueCompactMarquee(650);       // ← 期望 650ms 后启动
```

`ApplyCompactAdaptiveLayout()` 在 `:2948-2967` 把 `UpdateCompactTextViewportWidths()` 排到下一个 dispatcher turn，而该方法在 `:3052-3086` 里先 `StopCompactMarquee()` 再 `QueueCompactMarquee()`（默认 300ms）。执行顺序：`SizeChanged` → 同步 `QueueCompactMarquee(650)` → 下一 turn → `StopCompactMarquee()`（**取消刚排的 650ms**）→ `QueueCompactMarquee(300)`。结果 650ms 这个意图从未生效。

同理 `ShellRoot_PointerEntered`（`:4407-4427`）的 `QueueCompactMarquee(500)` 也会在尺寸变化时被 300ms 覆盖。

**影响**：纯时序调优失效（折叠后走马灯比设计更早启动，用户在动画/布局稳定前就看到文字开始滚动），属可维护性/一致性。

**建议**：`QueueCompactMarquee` 增加"更大延迟优先"的合并规则（`_compactMarqueeDelayMs = Math.Max(_compactMarqueeDelayMs, requested)`），或让 `UpdateCompactTextViewportWidths` 在已有更晚排程时不重置。

**置信度**：中高（调用顺序可静态确定；`DispatcherQueue` 的实际 turn 边界未实测）。

---

### R20-S5-09　P3　走马灯宽度探针不复制 `FlowDirection`/`Language`，RTL 下测量偏差

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:4205-4220`（`MeasureCompactTextWidth`）
- 使用点：`:4088-4167`（`StartCompactMarqueeIfNeeded`，用 `distance` 决定是否滚动与轨道宽度）
- 调用链：`:4053-4078` → `:4088`

**现象**

`MeasureCompactTextWidth` 每次走马灯启动都 `new TextBlock` 探针并 `Measure(∞, ∞)`，只复制 `FontFamily / FontSize / FontStretch / FontStyle / FontWeight / CharacterSpacing` 六项，**没有**复制：

- `FlowDirection`（RTL 语言 ar-SA 下实际渲染方向与探针相反）
- `Language`（影响字体回退与连字，进而影响宽度）
- `IsTextScaleFactorEnabled` / `TextScaleFactor`（系统文本缩放下宽度非线性放大）

`StartCompactMarqueeIfNeeded` 用 `distance = measuredWidth - viewportWidth` 与 `CompactMarqueeOverflowTolerance = 4`（`:117-129`）比较来决定是否滚动。测量偏小 → 溢出被判定为"没溢出"，长标题被静默省略号截断而本应滚动；测量偏大 → 本不该滚动时滚动。

**影响**：13 个语言中的 RTL 语言（ar-SA）与所有开启文本缩放的用户，标题走马灯行为不正确。属特定条件受损（P3）。

**建议**：探针补齐 `FlowDirection`、`Language`、`IsTextScaleFactorEnabled`、`TextScaleFactor`；或直接用 `TextBlock` 自身的 `DesiredSize`/`ActualWidth` 与 `Measure` 复用。

**置信度**：中高（属性缺失是硬证据；具体偏差幅度未实测）。

---

### R20-S5-10　P3　`OverlayIdentityHost` 整棵子树永久不可见（死 UI），`OverlayTitle` DP 全链路空转

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml:808-844`（`OverlayIdentityHost`：`IsHitTestVisible="False"`、`Opacity="0"`，内含 `OverlayTitleIcon` + `OverlayTitleText` 的 `x:Bind`）
- `src/DeskBox/Controls/WidgetShell.xaml.cs:4745`（`Visibility = Collapsed`）
- 同文件 `:4779`（`Opacity = 0`，位于 `SetOverlayChromeVisible` 内，无条件）
- 同文件 `:4507-4513`（`OnOverlayTitleChanged` → `shell.Bindings.Update()`）
- 同文件 `:249-254`（`OverlayTitleProperty` 注册）

**现象**

全仓对 `OverlayIdentityHost` 的写入只有两处，且都是"隐藏"：

```csharp
// :4745  ApplyChromeMode
OverlayIdentityHost.Visibility = Visibility.Collapsed;
// :4779  SetOverlayChromeVisible
OverlayIdentityHost.Opacity = 0;
```

没有任何代码把它设为 `Visible` 或非零 `Opacity`。XAML 声明本身也是 `Opacity="0"`。因此：

1. overlay chrome 模式下**标题文字与图标从不显示**；
2. `OverlayTitle` DP 的每次变化都执行 `Bindings.Update()`（`WidgetShell.xaml.cs:4507-4513`）—— 这是一次**全 shell 绑定重算**，而它的唯一消费者（`OverlayTitleText`）永远不可见。

**影响**：可维护性 + 高频路径浪费（`Bindings.Update()` 在标题变化时触发）。是否"应当显示"属产品判断：`WidgetShell.xaml:846-903` 的 `OverlayDragHandle` 才是 overlay 模式下真正可见的 chrome，`OverlayIdentityHost` 更像早期设计残留。

**建议**：删除 `OverlayIdentityHost` 子树 + `OverlayTitle` DP + `OnOverlayTitleChanged`；若确需保留，请在 `SetOverlayChromeVisible` 里给出可见分支。

**置信度**：高（全仓 grep 只有两处写入，均为隐藏）。

---

### R20-S5-11　P3　`IsPointOverGroupTitleBar` 裸 `catch { return false; }` 吞掉一切异常

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:5485-5512`
- 调用方：`:5478-5483`（`TitleBarGrid_PointerWheelChanged` → `HandleNativeGroupTitleWheel`，`:5514`）

**现象**

```csharp
// :5485-5512（结构）
try { ... VisualTreeHelper 上溯 + TransformToVisual ... }
catch { return false; }
```

`catch` 无类型、无日志、无 `Debug.WriteLine`。`TransformToVisual` 在元素已脱离树、跨窗口、或 `XamlRoot` 已关闭时会抛 `InvalidOperationException` / `ElementNotAvailableException`；`VisualTreeHelper.GetParent` 在跨线程访问时会抛 `COMException`。全部被吞成"不在组标题上"，导致：

- 滚轮在组标题条上切换成员的判定退化为"否"（功能静默失效）；
- 无任何日志，现场无法定位。

这是 R19 跨段共性 **C-3（`Handled = true` 全局吞异常制造静默缺陷）** 在本段的直接实例。

**建议**：`catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException)` + `App.LogVerbose`，其余不吞。

**置信度**：高。

---

### R20-S5-12　P3　`SetContent` 的入队尺寸通知无 `IsLoaded`/代际守卫，会向"换人后"的 content 重发旧尺寸

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:1275-1290`，关键 `:1286-1288`
- 接收方：`:1770-1782`（`NotifyHostedContentViewportSize`）

**现象**

```csharp
// :1283-1289
NotifyHostedContentViewportSize(ContentTransitionViewport.ActualWidth, ActualHeight);
DispatcherQueue.TryEnqueue(() => NotifyHostedContentViewportSize(
    ContentTransitionViewport.ActualWidth, ContentTransitionViewport.ActualHeight));
HostedContentChanged?.Invoke();
```

入队 lambda 里：

- 不判 `IsLoaded`（窗口关闭后仍会执行）；
- 不判 `_hostedContent` 是否仍是当初那个 content（代际缺失）；
- 尺寸在**执行时**重新读取，但接收方是**执行时**的 `_hostedContent`。

在组切换（`BeginContentTransition` → `SetContent(incoming)` 后立刻 `CompleteContentTransition` → 又一次 `SetContent`）这类连续换人场景里，先入队的 lambda 会把**新 content 的当前尺寸**发给**更新的那个 content**（或已 Dispose 的 content，取决于 `_hostedContent` 指向）。同族缺陷在 R19 已作为跨段共性 C-1′（异步副作用挂在同步生命周期契约上）记录，但本处是一个具体点位。

**影响**：被 Dispose 的 content 收到尺寸通知（多数实现会空判，但 `IWidgetHostViewportContent` 无此契约）；窗口关闭后仍执行一次。属健壮性（P3）。

**建议**：入队前捕获 `var content = _hostedContent;` 与尺寸，执行时 `if (IsLoaded && ReferenceEquals(content, _hostedContent))` 才转发。

**置信度**：中高（代码路径确定；实际是否造成可见问题取决于各 content 实现是否空判）。

---

### R20-S5-13　P3　`UpdateCompactActionRegionWidth` 在布局路径上做两次 LINQ 分配

**位置**

- `src/DeskBox/Controls/WidgetShell.xaml.cs:3021-3050`
- 调用点：`:2853-2946`（`ApplyCompactAdaptiveLayout` 末尾）、`:1259-1266`（`SetCompactReorderEnabled`）、`:1268-1273`（`SetCompactInteractionMode`）、`:1028-1053`（`SetGroupPresentation` 链路）

**现象**

```csharp
// :3021-3050（结构）
Button[] actionButtons = [ CompactPrimaryActionButton, CompactPreviousButton,
                           CompactPlayPauseButton, CompactNextButton, CompactExpandButton ];
var visibleButtons = actionButtons.Where(b => b.Visibility == Visibility.Visible).ToArray();
double buttonWidth = visibleButtons.Sum(b => double.IsNaN(b.Width) ? Math.Max(0, b.MinWidth) : Math.Max(0, b.Width));
double buttonSpacing = Math.Max(0, visibleButtons.Length - 1) * CompactActionHost.Spacing;
```

每次调用：1 个集合表达式数组 + `Where().ToArray()` 一次枚举 + 一次数组 + `Sum()` 一次枚举。该方法在**自适应布局**与**交互模式切换**路径上被调用，后者在紧凑控件上由指针进入/退出触发（`SetCompactInteractionMode` 经 `UpdateCompactInteractionRegionHighlights` 链路），属高频路径。

同类分配在 `ApplyCompactInnerCornerRadii`（`:3162-3172`，`foreach (var button in new[] { …5 个按钮 })`）、`UpdateCompactGroupPositionRail`（`:1055-1103`，每次 `Children.Clear()` 重建 `Border`）也存在。

**影响**：GC 压力与布局抖动（P3，R19 重点问题 ④）。项目已有 `SharedBrushCache` 等缓存设施，说明此类优化是既定方向。

**建议**：5 个按钮改为 `static readonly Button[]` 字段并手写 `for` 循环累加，去掉 LINQ。

**置信度**：高（代码即证据；实际 GC 影响未实测）。

---

### R20-S5-14　P3　`Localized` 的失败诊断只写 `Debug.WriteLine`，发布版完全静默；`Track` 为全表线性扫描

**位置**

- `src/DeskBox/Services/Localized.cs:123-145`（`RefreshAll`），关键 `:137-143`
- 同文件 `:296-337`（`SetLocalizedHeader` / `SetLocalizedDescription` 的 `default` 分支），关键 `:313-315`、`:333-335`
- 同文件 `:197-214`（`Track`）

**现象**

```csharp
// :137-143
catch (Exception ex) {
    System.Diagnostics.Debug.WriteLine(
        $"[Localized] RefreshAll Apply failed for {target.GetType().Name}: {ex.Message}");
}
```

`Debug.WriteLine` 在 `Debug` 条件编译下才输出；项目的零售发布走 AOT + Release（`scripts/publish-aot-retail.ps1`），因此**语言切换时任何元素的应用失败在发布版完全不可见**（无日志、无 UI 提示）。同一文件 `:313-315`/`:333-335` 的"HeaderKey ignored for unsupported target"诊断同理。这与项目其他位置统一走 `App.Log`/`App.LogVerbose` 的约定不一致（对照 `WidgetShellContentHost.cs:535-553` 的 `App.Log`）。

附带：`Track`（`:197-214`）在每次附加属性变化时对静态 `s_targets` 做**整表线性扫描**判断去重，而 `s_targets` 只增不减（`PruneDeadTargets`/`UntrackTree` 需显式调用）。设置页一次构造数百个本地化元素 → O(n²) 比较。

**影响**：可维护性/可诊断性（P3）。本地化缺键/应用失败在发布版静默降级为"显示键名或旧语言"，用户与支持人员都无从判断。

**建议**：改用 `App.LogVerbose`（或 `App.Log` 但做节流）；`Track` 改为 `HashSet<DependencyObject>`（弱引用语义可用 `ConditionalWeakTable` 实现）。

**置信度**：高。

---

### 2.15　R19-S5 复核确认清单（14 项，全部仍然存在）

> 复核方式：逐条打开原行号，确认代码未变。级别沿用 R19 判定。**R19-S5-01 已修且无回归**，见 §4.2 E1。

| R19 编号 | 级别 | 位置（本轮实测） | 复核结论 | 补充证据 |
|---|---|---|---|---|
| R19-S5-02 | P3 | `WidgetShell.xaml.cs:370`（字段）、`:5627-5631`（`??=` + `Tick -=/+=` + `Start`）、`:5647-5650`（`StopTitleBarClickCollapse` 只 `Stop()`）、`:514-526`（`Unloaded` 清单不含它） | **复核确认** | 对照规范样板 `:4070-4078` + `:4238-4249`（`RecordTransientUiTimerCreated/Released` 齐全）与 `MarkdownDocumentView.cs:302-338`；本条无任何记账与释放，`Tick` 强引用 shell |
| R19-S5-03 | P3 | `:4759`（`ApplyActionButtonSurface(false)` 恒 false）、`:4791-4803`、`:5341-5353`（`CreateOpaqueOverlayButtonBackground/Border` 零调用） | **复核确认** | 每次调用仍 `new SolidColorBrush(Colors.Transparent)` ×2 + `new Thickness(0)` + `new[]{6 按钮}` |
| R19-S5-04 | P3 | `:3483-3485`（`s_fullBleedTitleBrush` / `s_fullBleedSummaryBrush`） | **复核确认** | 全仓零引用；且 `static readonly Brush` 在 UI 线程外静态初始化 |
| R19-S5-05 | P3 | `WidgetGroupTitleSwitcher.Interaction.cs:937`（`CapsuleChrome.Opacity = 0`）、`:931-935`（每次 `ResolveThemeBrush` 取画刷）、`WidgetGroupTitleSwitcher.xaml:97` | **复核确认并加重** | 全仓 `CapsuleChrome` 仅 3 处引用（xaml 声明、`:931` 背景、`:937` 置 0），**没有任何代码把它设为非零** → 该元素永久不可见，属死 UI |
| R19-S5-06 | P3 | `Interaction.cs:27`（字段）、`:924-952`（`UpdateInteractionChrome`）、`:417`/`:926`（`StopAndClearStoryboard`） | **复核确认** | `:947-952` 建 storyboard 后直接 `Begin()`，**无 `Completed +=`**；`StopAndClearStoryboard`（`:1032-1038`）只 `Stop()+Children.Clear()`，不写回静止值 → 与 R20-S5-03 同族（`Stop` 后回落到 XAML 基值，`TitleInteractionChrome.Opacity` 可能闪一下） |
| R19-S5-07 | P3 | `WidgetShell.xaml.cs:5208-5220`（`QueueCompactActionRegionRefreshAfterExit`） | **复核确认** | 入队 lambda 内无 `IsLoaded`/代际门；调用点 `:4953`、`:5018`、`:5070` 均为指针退出高频路径 |
| R19-S5-08 | P3 | `:3255`（`CompactLiveProgress.Opacity = isAttention ? 1 : (isPlaying ? … : 0.4)`） | **复核确认** | 该行位于 `else`（`isPlaying == false`）分支内，`isPlaying` 恒假 → 三元恒取 `0.4` |
| R19-S5-09 | P3 | `:5711-5734`，关键 `:5726`（`>= 25` 硬编码） | **复核确认** | 对照 `:119`（`TitleBarClickDragThresholdSquared = 25`）与正确用法 `:5572` |
| R19-S5-10 | P3 | `:5086-5118`，关键 `:5095`（`App.Log($"[HoverDiag] title-overlay … title='{CompactTitleText.Text}'")`） | **复核确认** | 非 Verbose、含用户标题文本、在 compact 文本区 pointer enter/exit 路径、且位于 `!SystemAnimationsEnabled()` 早退**之前** |
| R19-S5-11 | P3 | `WidgetGroupTitleSwitcher.Tabs.cs:616-621`（每次新建 + lambda Tick）、`:722-727`（`CancelDragHoverSwitch` 只 `Stop()`）；`Interaction.cs:400-413`（`CreateWheelFeedbackFallbackTimer`，`DispatcherTimer` + lambda Tick） | **复核确认** | `Tabs.cs:619` 的 `timer.Tick += (_, _) => CommitDragHoverSwitch();` 是 lambda，**结构上无法 `-=`**；两处均无 `RecordTransientUiTimerCreated/Released` |
| R19-S5-12 | P3 | `Tabs.cs:53`（`(ResourceDictionary)TabsView.Resources.ThemeDictionaries["Default"]`）、`:67`（`((SolidColorBrush)resources[key]).Color = color`，10 个键） | **复核确认** | 双硬转 + 双索引器；`"Default"` 缺失 → `KeyNotFoundException`，键类型变更 → `InvalidCastException`。当前 XAML `:251-259` 全为 `SolidColorBrush`，故无现网故障 |
| R19-S5-13 | P3 | `WidgetShellContentHost.cs:343-389`，关键 `:359-369` | **复核确认** | 当前内容拿到 `OnWindowVisibilityChanged(false)` + `OnDeactivated()` 两个回调；过渡中的 `activeTransition.OutgoingContent` 只有 `:367` 的 `OnWindowVisibilityChanged(false)`，缺 `OnDeactivated()`（对照 `:202`、`:438`） |
| R19-S5-14 | P3 | `AttachmentTileStrip.xaml.cs:83`（`AttachmentTile_Loaded`）、`:88`（`AttachmentTile_DataContextChanged`） | **复核确认** | 两个 `async void` 均无 try/catch；`async void` 逃逸即进程崩溃（同项目 `TodoWidgetContent.DragDrop.cs:280` 注释已明确该风险） |
| R19-S5-15 | P3 | `WidgetFeedbackPresenter.xaml.cs:261-265`，关键 `:263`（`storyboard.Completed += (_, _) => FinishHide();`） | **复核确认** | lambda 无法解订阅、无代际守卫；`Show`（`:34-76`）在旧淡出动画未完成时重新显示，旧 `Completed` 仍会在新动画期间执行 `FinishHide()` → 新 toast 被立即隐藏（**本轮补充的机制**：`FinishHide` 无 `_generation` 校验，而 `DismissAfterDelayAsync` 有 `:145` 的 `_generation == generation` 守卫，两者保护不一致） |

---

## 3 观察项

> 不足以独立立案，但值得记录。

### 3.1　`WidgetShell` 卸载清理是枚举式维护，已漏项

`Unloaded` lambda（`WidgetShell.xaml.cs:514-526`）手工列出 10 项清理。已知漏项：`_titleBarClickCollapseTimer`（R19-S5-02）、`_contentTransitionClip`（`:325`，`InsetClip` 未 Dispose）、`_compactMarqueeStoryboard`（`:314`，由 `StopCompactMarquee` 收口但不置空）、`_compactVinylRotationStoryboard`（`:357`，由 `StopCompactVinylRotation` 处理）。建议改为"注册式清理"（构造时把清理动作加入 `List<Action>`，`Unloaded` 统一执行），从结构上消除漏项。

### 3.2　`WidgetShell` 无 `_isDisposed` 代际门

`ResumeVisualActivity`（`:529-545`）只判 `IsLoaded`；`SetPersistentAttention` 的入队 lambda（`:773-779`）只判 `_isPersistentAttentionActive`；`QueueCompactTextViewportWidths`（`:2948-2967`）只判 `IsLoaded`。窗口关闭后这些回调仍可能执行一次（`IsLoaded` 在 `Unloaded` 后才变 false，但入队项可能跨越该边界）。R19 §3.4 已观察，本轮未取得新的可复现路径，故不立案。

### 3.3　`UpdateTitleBarContentVisibility` 与 `ApplyChromeMode` 对同一组元素有两套判定

- `:4648-4661`：`hasGroupNavigation && !isEditingTitle`
- `:4726-4746`：`TitleIdentityHost` 用 `!isEditingTitle && (_groupPresentation is not null || usesOverlay)`；`GroupTitleSwitcher` 额外要求 `!usesOverlay`

两条路径由不同调用方触发（`SetGroupPresentation` 末尾依次调用两者：`:1028-1053`），最终状态取决于最后一次调用。当前两套判定在组导航 + overlay 的组合下会互相覆盖（`4648` 说显示、`4726` 说隐藏），属潜在不一致，但未找到用户可见症状。

### 3.4　`HasRegisteredContentBridgeDropTarget` 只信 `IsRegistered` 快照

`ContentWidgetWindow.NativeDragDrop.cs:183-195` 判断"内容桥已注册"仅看 `window != HWnd && target.IsRegistered`，`IsRegistered` 是上次 `Register()` 成功的布尔快照，不校验 HWND 是否仍存活。内容桥重建（WinUI 在 DPI/主题/尺寸变化时会重建 `DesktopChildSiteBridge`）后，旧句柄仍在 `_nativeFileDropTargets` 里，计时器会误判"已注册"并 `ReleaseNativeFileDropRegistrationTimer`，新桥永远拿不到 `IDropTarget`。**推断，中置信**（无法静态确定桥重建时机）。

### 3.5　OLE 回调线程上跨线程读 UI 状态

`ShouldUseNativeFileDropVisual`（`:256-268`）、`ShouldDefaultNativeFileDropToMove`（`:270-277`）、`CreateNativeFileDropDescription`（`:287-388`，内部调 `App.Current.LocalizationService.T/Format`）都在 `NativeDropTarget` 的回调里执行，而 `CurrentContent` 是 UI 线程字段、`Settings` 与 `LocalizationService` 是 UI 线程对象。当前实现"能跑"依赖这些对象内部无锁且只读；一旦设置热重载（`SettingsService` 有 debounce 计时器）与拖拽并发，存在撕裂/竞态。**推断，中置信**。

### 3.6　`WidgetTextShadow` 的 `PendingTexts` 静态台账只增不缩

`Helpers/WidgetTextShadow.cs:74` + `:205-215`：`Defer` 在特性关闭期间（默认状态）为**每个** `TextBlock` 追加一个弱引用；压缩阈值 `_pendingCompactionThreshold` 从 64 起**翻倍增长**（`:214`），且只有 `AdoptPendingTexts`（`:217-231`）会把它重置回 64。因此长时间运行、列表虚拟化滚动频繁的会话里，该列表会稳定在"当前存活 TextBlock 数"量级（数千条弱引用，约数百 KB），且每次压缩是 O(n)。无正确性问题。

### 3.7　`WidgetTextShadow` 的宿主插入会改变 `panel.Children` 索引

`EnsureHost`（`:517-543`）在 `panel.Children` 的 `anchorIndex` 处 `Insert` 一个 `Border`。对 `Grid`/`Canvas`/`RelativePanel` 的布局影响为零（0×0、无 `Grid.Row`、`Canvas.Left` 为 NaN），但**所有后续子元素的索引整体后移 1**。任何依赖 `panel.Children[i]` 或 `Children.Count` 的代码在该面板上会错位。当前未找到依赖索引的消费方（`UpdateCompactGroupPositionRail` 是 `Clear()` 后全量重建），故仅记录。

### 3.8　`WidgetTextShadow` 未覆盖 `RichTextBlock`

`TryGetElementMask`（`:785-790`）只支持 `TextBlock` 与 `Image`；`RichTextBlock` 无 `GetAlphaMask`。Markdown 正文因此走"快照镜像 `Image`"路径（`:782-784` 注释）。这是已知设计，但意味着 Markdown 正文的阴影在文本更新后有镜像延迟。

### 3.9　`MarkdownDocumentView` 是计时器管理的规范样板

`MarkdownDocumentView.cs:302-338`：`??=` 懒建 + `RecordTransientUiTimerCreated()` + `Tick -=` + `RecordTransientUiTimerReleased()` + Tick 内先 `Release` 再做事。建议把 R19-S5-02 / R19-S5-11 / `NativeDragDrop.cs:207` 三处统一向此样板收敛。

---

## 4 契约与架构隐患

### 4.1 隐患（按影响面排序）

**H1. 回执协议是"单点出口"而非"手势票据"**（关联 R20-S5-01、R19-S10-03）

`_isXamlDropPending` / `_lastXamlFileDropUtc` 这一对标志被三种消费者共享（XAML 路由 Drop、OLE 原生 Drop、轮询回退），但写入点有 3 处、清除点只有 1 处。任何"到达但没人接手"的落点都会让另外两条回退路径一起沉默。这与 R19 跨段共性 **C-4（"成功"语义被传输层污染）** 完全同构。

根因是"完成戳"用布尔表达，而拖放本质是一次**有 id 的手势**。建议改为 `long gestureId`：`DragEnter` 分配新 id，Drop 打 `pendingGesture = id`，回执 `NotifyXamlDropResult(id, success)`，回退路径只在 `pendingGesture != myGesture` 时才导入。

**H2. 异步副作用挂在同步生命周期契约上**（关联 R20-S5-02、R20-S5-12、R19-S5-07）

`IWidgetContent` 没有"过渡完成"或"Dispose 期 flush"的契约，所有异步收口都靠调用方在同步方法里补 `TryEnqueue`，于是出现：

- `WidgetShellContentHost.CompleteTransition` 先执行副作用再置空状态（顺序反了就无法自愈）；
- `SetContent` 入队尺寸不校验接收方身份；
- `QueueCompactActionRegionRefreshAfterExit` 不判 `IsLoaded`。

建议给 `IWidgetContent` 增加 `OnTransitionSettled()` 或在 host 层引入 `_transitionGeneration`，所有入队项携带代际并在执行时校验。

**H3. 硬类型转换 + 资源字典索引器构成"改名即崩"契约**（R19-S5-12）

`WidgetGroupTitleSwitcher.Tabs.cs:53,67` 依赖 10 个 Fluent 内部资源键（`TabViewItemHeaderForegroundSelected` 等）。这些键不是 WinUI 的公开契约，Windows App SDK 小版本升级即可能改名或改类型。建议在 `Tabs.cs` 里加"启动自检 + 兜底画刷"，而不是裸转。

**H4. `static readonly Brush` 在 UI 线程外初始化**（R19-S5-04）

`WidgetShell.xaml.cs:3483-3485` 的两个 `SolidColorBrush` 是 `static readonly`，在类型首次被访问时初始化。WinUI 的 `DependencyObject`（`Brush` 派生）有线程亲和性；如果类型首次被某后台线程触碰（例如日志/反射/单元测试），会抛或产生跨线程对象。当前这两个字段零引用所以从未被读，**删掉即可同时消除隐患与死代码**。

**H5. 视觉状态机有三种收口写法并存**（R20-S5-03、R19-S5-06、R19-S5-15）

`WidgetShell` 内部已有 `StoryboardSlot`（`:46-115`）作为统一收口设施，且 9 个槽字段都用了它。但 `TriggerEdgeGlowFlash` / `TriggerCapsuleBounce` / `Interaction.cs` 的 `_interactionChromeStoryboard` / `WidgetFeedbackPresenter.AnimateOut` 都绕开了它。建议把这 4 处迁移到 `StoryboardSlot`（或复制其 `Completed` 收口逻辑），并在代码评审清单里加一条"新增 storyboard 必须走槽"。

### 4.2 已排除候选（附推翻依据）

**E1. R19-S5-01「`WidgetShellContentHost` catch 漏 `_clearContent()`」— 已修，无回归**

`WidgetShellContentHost.cs:226-236` 的 `catch` 内现为：

```csharp
if (outgoingContent is null) { _clearContent(); }
```

并带注释 "R19-S5-01: the failed content is disposed already, but the shell would otherwise keep its visual tree…"。**推翻依据**：代码在位，注释在位，且非 null 分支另有 `_rollbackTransition` + 三个回调重放（`:238-251`）。

**E2. R19 §3.1「Overlay/Hidden 模式下 `ShowHoverButtons` 无效果」— 不成立，是设计**

**推翻依据**：

1. `src/DeskBox/Strings/en-US.json:896`：`"Settings.ShowHoverButtons.Description": "Show action buttons in the top-right corner of standard and compact title bars"` —— 文案明确限定 standard 与 compact，**overlay 不在承诺范围内**。
2. `WidgetShell.xaml:803-904` 的 `OverlayChromeLayer` 只含 `OverlayIdentityHost` 与 `OverlayDragHandle`，**没有任何操作按钮容器**，即 overlay 模式在结构上就没有按钮位。
3. overlay 模式下功能并非不可达：`Views/ContentWidgetWindow.xaml.cs:1494` 订阅 `ContentWidgetShell.RightTapped`（`:1519` 退订），右键菜单经路由事件冒泡到 shell 根仍可用。
4. `Services/WidgetContentFactory.cs:76/90/110/137` 把 `Music`/`Weather`/`SystemMonitor`/`Glance` 的 `DefaultChromeMode` 设为 `Overlay`，`Search` 为 `Standard`（`:123`）—— 这些 overlay 控件（音乐、天气）本身就有内联控件，不依赖标题栏按钮。

**E3. R19 §3.5「`TabsView_TabDragCompleted` 的 `await request.Completion` 无超时」— 不成立（已核实三处 Complete 保证不挂起）**

`WidgetGroupTitleSwitcher.Tabs.cs:745-784` 的 `try/catch/finally` 完整；`:761-765` 只在 `ReorderRequested is { } handler` 时才 `await`，且 handler 链（`WidgetShell.xaml.cs:446-456`）在无订阅者时走 `e.Complete(false)`。因此 `Completion` 一定会被 set。**保留为观察**：若未来新增订阅者忘记 `Complete`，`finally` 不执行 → `_isSavingTabOrder` 永真 → tab 条永久 busy（`IsTabInteractionBusy` 会阻塞 `SynchronizeTabs`）。

**E4. 「`WM_DROPFILES` 未 `DragFinish` → HDROP 句柄泄漏」— 不成立**

**推翻依据**：`src/DeskBox/Platform/Win32Helper.cs:626-654` 的 `GetDroppedFilePaths` 结构为 `try { DragQueryFile × 3 轮 } finally { DragFinish(hDrop); }`，句柄在 `finally` 中无条件释放。

**E5. 「`_groupFileDropPollCts` 永不释放」— 不成立**

**推翻依据**：`ContentWidgetWindow.NativeDragDrop.cs:759-778`（`StopGroupFileDropTracking`）里有 `_groupFileDropPollCts?.Cancel(); _groupFileDropPollCts?.Dispose(); _groupFileDropPollCts = null;`，且该方法在 `GroupFileDrop_DragLeave`（`:499`）、`GroupFileDrop_Drop`（`:522`）、轮询成功（`:713`/`:719`）、`RemoveGroupFileDropFallbackHandlers`（`:453`）五处被调用。

**E6. 「`RegisterTabPointerHandlers` 重复注册导致重复处理」— 不成立**

**推翻依据**：全仓唯一调用点是 `WidgetGroupTitleSwitcher.xaml.cs:111`（构造期），该控件**没有** `OnApplyTemplate` 覆写（全仓 grep `OnApplyTemplate` 在 `Controls/` 下零命中），因此模板重应用不会二次注册。

**E7. 「`_suppressNextTitleBarClickCollapse` 残留会吞掉下一次标题栏点击」— 不成立**

**推翻依据**：`WidgetShell.xaml.cs:5535-5562` 的 `TitleBarGrid_PointerPressed` 在 `:5549` 先把 `_suppressNextTitleBarClickCollapse = false`，再在 `:5540` 判断双击分支；只有"检测到双击"这一条路径会重新置 true，且置 true 后当次 press 已消费完毕。

---

## 5 统计

### 5.1 立案分布

| 级别 | 数量 | 编号 |
|---|---|---|
| P0 | 0 | — |
| P1 | 0 | — |
| **P2** | **2** | R20-S5-01、R20-S5-02 |
| P3 | 12 | R20-S5-03 ~ R20-S5-14 |
| **合计** | **14** | |

### 5.2 复核结果

| 分类 | 数量 | 说明 |
|---|---|---|
| 复核确认（未修，延续 R19） | 14 | R19-S5-02 ~ R19-S5-15，全部仍然存在 |
| 已验证修复（无回归） | 1 | R19-S5-01 |
| 疑似回归 | 0 | — |
| 已排除（推翻 R19 结论） | 2 | R19 §3.1（E2）、R19 §3.5（E3，降级为观察） |

### 5.3 按文件分布（新立案）

| 文件 | 条数 | 编号 |
|---|---|---|
| `src/DeskBox/Controls/WidgetShell.xaml.cs` | 10 | R20-S5-03/04/05/07/08/09/10/11/12/13 |
| `src/DeskBox/Controls/WidgetShellContentHost.cs` | 1 | R20-S5-02 |
| `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs` | 2 | R20-S5-01、R20-S5-06 |
| `src/DeskBox/Services/Localized.cs` | 1 | R20-S5-14 |
| `src/DeskBox/Helpers/WidgetTextShadow.cs` | 0 | 深读未立案（§3.6-3.8 观察） |

### 5.4 按重点问题分类

| 重点问题 | 新立案 | 复核确认 |
|---|---|---|
| ① 视觉状态机与代码状态不同步 | R20-S5-03、R20-S5-04、R20-S5-08 | R19-S5-06、S5-07、S5-08、S5-15 |
| ② 拖放 | R20-S5-01、R20-S5-05、R20-S5-06 | — |
| ③ 资源与订阅泄漏 | R20-S5-02、R20-S5-12 | R19-S5-02、S5-11 |
| ④ 高频路径日志/分配/布局抖动 | R20-S5-07、R20-S5-09、R20-S5-13 | R19-S5-10 |
| ⑤ 契约脆弱点 | R20-S5-10、R20-S5-11、R20-S5-14 | R19-S5-03、S5-04、S5-05、S5-12、S5-13、S5-14 |

### 5.5 覆盖量

- 深读（逐行）：6 文件 / 约 **11,700 行**（`WidgetShell.xaml.cs` 5904、`NativeDragDrop.cs` 2055、`WidgetTextShadow.cs` 844、`WidgetShellContentHost.cs` 635、`Localized.cs` 338、`WidgetFeedbackPresenter` 298、`WidgetShell.xaml` 结构 940）
- 定点读：8 文件 / 约 700 行
- 模式扫描：`Controls/` 根下 70 文件 + `Views/` 相关分部
- 观察项 9 条，已排除候选 7 条

---

## 6 复核命令

> 以下命令均为只读，供 lead / 后续轮次快速复验。工作目录 `E:\DeskBox`。

### 6.1 R20-S5-01（回执单点出口）

```powershell
# 1) 确认回执方法只有一个调用点
Select-String -Path .\src\DeskBox\**\*.cs -Pattern 'NotifyXamlDropResult' |
  Select-Object Path, LineNumber, Line

# 2) 确认 GroupFileDrop_Drop 无条件置 pending
Select-String -Path .\src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs -Pattern '_isXamlDropPending\s*=' |
  Select-Object LineNumber, Line

# 3) 确认静默放弃分支
Select-String -Path .\src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs -Pattern 'Task\.Delay\(300\)|Task\.Delay\(120\)' |
  Select-Object LineNumber, Line
```

### 6.2 R20-S5-02（`CompleteTransition` 顺序不对称）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShellContentHost.cs -Pattern '_activeTransition\s*=\s*null' -Context 6,2
Select-String -Path .\src\DeskBox\Controls\WidgetShellContentHost.cs -Pattern 'A content transition must be completed or rolled back'
```

### 6.3 R20-S5-03（storyboard 未回写基值）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'TriggerEdgeGlowFlash|TriggerCapsuleBounce' -Context 0,25
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'CompactIdentityPulseTransform'
```

### 6.4 R20-S5-04（焦点处理器缺手柄刷新）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'CollapsedChromeLayer_GotFocus|CollapsedChromeLayer_LostFocus' -Context 0,5
```

### 6.5 R20-S5-05（丢弃 `CapturePointer` 返回值）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'CapturePointer\(' -Context 1,1
```

### 6.6 R20-S5-06（注册失败泄漏 target）

```powershell
Select-String -Path .\src\DeskBox\Views\ContentWidgetWindow.NativeDragDrop.cs -Pattern 'Failed to register grouped IDropTarget' -Context 20,2
```

### 6.7 R20-S5-07（动画当前值判等）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'Math\.Abs\(element\.Opacity - target\)' -Context 4,4
```

### 6.8 R20-S5-08（650ms 被 300ms 覆盖）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'QueueCompactMarquee\(' -Context 2,2
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'QueueCompactTextViewportWidths|UpdateCompactTextViewportWidths'
```

### 6.9 R20-S5-09（探针属性缺失）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'MeasureCompactTextWidth' -Context 0,20
```

### 6.10 R20-S5-10（`OverlayIdentityHost` 死 UI）

```powershell
Select-String -Path .\src\DeskBox\**\*.cs,.\src\DeskBox\**\*.xaml -Pattern 'OverlayIdentityHost' |
  Select-Object Path, LineNumber, Line
```

### 6.11 R20-S5-11（裸 catch）

```powershell
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern 'IsPointOverGroupTitleBar' -Context 0,28
```

### 6.12 R20-S5-14（`Debug.WriteLine` 诊断）

```powershell
Select-String -Path .\src\DeskBox\Services\Localized.cs -Pattern 'Debug\.WriteLine'
```

### 6.13 R19 复核（一次性）

```powershell
# S5-02 / S5-03 / S5-04 / S5-07 / S5-08 / S5-09 / S5-10
Select-String -Path .\src\DeskBox\Controls\WidgetShell.xaml.cs -Pattern `
  '_titleBarClickCollapseTimer|ApplyActionButtonSurface|s_fullBleedTitleBrush|QueueCompactActionRegionRefreshAfterExit|isAttention \? 1 : \(isPlaying|>= 25|\[HoverDiag\]'
# S5-05 / S5-06 / S5-11(部分)
Select-String -Path .\src\DeskBox\Controls\WidgetGroupTitleSwitcher.Interaction.cs -Pattern 'CapsuleChrome|_interactionChromeStoryboard|CreateWheelFeedbackFallbackTimer'
# S5-11 / S5-12
Select-String -Path .\src\DeskBox\Controls\WidgetGroupTitleSwitcher.Tabs.cs -Pattern 'DispatcherQueue.CreateTimer|ThemeDictionaries\["Default"\]|\(SolidColorBrush\)resources'
# S5-13 / S5-01(已修)
Select-String -Path .\src\DeskBox\Controls\WidgetShellContentHost.cs -Pattern 'R19-S5-01|OnDeactivated\(\)'
# S5-14
Select-String -Path .\src\DeskBox\Controls\AttachmentTileStrip.xaml.cs -Pattern 'async void'
# S5-15
Select-String -Path .\src\DeskBox\Controls\WidgetFeedbackPresenter.xaml.cs -Pattern 'Completed \+='
```

---

## 7 自评

### 7.1 本轮补上的 R19 空白

| R19 §7 空白项 | 本轮状态 |
|---|---|
| `WidgetShell.xaml.cs` 5904 行只做模式扫描 | **已全量分段深读**（9 段），覆盖折叠/展开/置顶/chrome 模式/悬停/键盘路由/拖拽手柄/走马灯/粒子/自动化属性全部状态机 |
| `ContentWidgetWindow.NativeDragDrop.cs` 2055 行仅抽样 | **已全量分段深读**（3 段），拖放会话、OLE 数据对象、异步物化、回执协议、取消与 Esc 全部覆盖 |
| `Helpers/WidgetTextShadow.cs` 844 行 | **已全量深读，未立案**（这是本轮最有价值的"阴性结果"：该文件的生命周期收口质量高于本段其余文件） |
| `Services/Localized.cs` 338 行 | **已全量深读**，立案 1 条 P3 |

### 7.2 结论置信度

| 置信度 | 条数 | 说明 |
|---|---|---|
| 高（代码即证据，可直接 grep 复验） | 11 | R20-S5-01/03/04/05/06/08/09/10/11/13/14 |
| 中高（路径确定，概率/幅度未实测） | 2 | R20-S5-02、R20-S5-12 |
| 中（语义推断，已标注） | 1 | R20-S5-07 |

**未做运行时验证**：按铁律未运行应用、未 build、未 test，因此所有"触发概率"判断均为静态推断；P2 两条已尽量给出完整的静态调用链，但**实际复现仍需运行时确认**。

### 7.3 本段质量画像

- **强项**：`StoryboardSlot`（`WidgetShell.xaml.cs:46-115`）是设计良好、值得推广的统一收口设施；`ParticleAnimationBatch_Completed`（`:3847-3881`）的代际守卫完整；`WidgetTextShadow` 的三段式生命周期（`ReleaseComposition` → `UnwatchText` → `RemoveHost`）与 `ConditionalWeakTable` + 弱引用台账是本次审查中质量最高的代码；拖放侧对 `_xamlDropGate` 的撕裂防护、`pointerGeneration` 守卫、`UiDispatch.PostAfterCallback` 的"离开 OLE 回调帧"约束都有明确注释与依据。
- **弱项**：同一文件内 storyboard 收口有三种写法（R20-S5-03 / R19-S5-06 / R19-S5-15）；计时器管理有两套标准（`MarkdownDocumentView`/`QueueCompactMarquee` 规范 vs `_titleBarClickCollapseTimer`/`Tabs.cs:616`/`NativeDragDrop.cs:207` 无记账）；`Unloaded` 清理靠枚举维护（§3.1）；异常处理有两套标准（`App.Log` vs `Debug.WriteLine` vs 裸 `catch`）。

### 7.4 若再给一轮预算，我会优先做

1. **运行时复现 R20-S5-01**（拖文件到紧凑控件/标题栏，观察是否有任何 toast 与 `[DropDiagnostic]` 日志）——这是本段唯一可能升到 P1 的候选。
2. 读完 `WidgetGroupTitleSwitcher.xaml.cs`（1292 行）与 `Interaction.cs` 455-890，补齐身份切换 storyboard 的代际守卫检查（R19-S5-06 同族可能还有第二处）。
3. 读 `WidgetTitleIcon.xaml.cs`（437 行）验证 R19 §3.3"每次 DP 变化全量重建视觉"在紧凑 live-text 每秒刷新下的实际分配量。
4. 对 `WidgetShellContentHost` 的 `PrepareContentAsync` 做一次完整的取消/失败矩阵推演（`CancellationToken` × `IWidgetGroupContentCacheable` × 过渡中 × 已 Dispose 四种状态的 16 组合）。

### 7.5 与 R19 的对比

| 指标 | R19-S5 | R20-S5 |
|---|---|---|
| 立案 | 15（P2×1 + P3×14） | 14（P2×2 + P3×12） |
| 复核确认 | — | 14 |
| 已修验证 | — | 1 |
| 已排除（推翻） | 6 | 7（含推翻 R19 的两条观察） |
| 深读行数 | ~600（抽样） | ~11,700 |
| P2 密度 | 1 / 15 | 2 / 14 |

P2 从 1 条增至 2 条，且两条都在 R19 完全未进入的区域（拖放回执链、host 过渡状态机），说明本轮深读确实进入了新深度；同时 14 条 R19 立案全部复核成立，说明 R19 的抽样结论本身是可靠的，问题在于**覆盖不足而非判断失误**。
