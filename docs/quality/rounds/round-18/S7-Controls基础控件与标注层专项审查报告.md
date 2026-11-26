# Round-18 S7 专项审查报告：Controls 基础控件与标注层

- 审查员：第 7 路（S7）
- 审查对象：当前工作树（纯静态，未运行任何产品代码、未构建、未修改源码）
- 审查范围：`docs/quality/rounds/round-18/scope-S7.txt`（86 文件 / 37,984 行）
- 编号前缀：缺陷 `R18-S7-NN`，观察项 `O-S7-NN`

---

## 0 摘要

| 严重度 | 数量 |
|---|---|
| P0 | 0 |
| P1 | 0 |
| P2 | 0 |
| P3 | 4 |
| 观察项 | 19 |

置信度分布：确定 0 / 高 3 / 中 1 / 待证 0（待证项全部降级为观察项，不计入缺陷）。

一句话结论：S7 段（`Controls/` 前半段，含 `FileSurfaceContent` 全家、截图标注层与其栅格化器、`FileItemSurface` 及若干小型布局/几何控件）在依赖属性、指针捕获配对、视觉树重建、Composition 资源、测量/排列的除零与 NaN 六个重点方向上**未发现 P0–P2 级缺陷**；发现 4 条 P3（两套布局常驻可视树、共享样式缓存契约漂移、`Math.Clamp` 上下界倒置、多选命令栏永久折叠）与 19 条观察项。该段代码的防御密度明显高于均值：所有 `Math.Clamp` 除一处外都带 `Math.Max(0|1|2, …)` 兜底，所有 `CapturePointer` 都有对应的 `ReleasePointerCapture` 或 `PointerCaptureLost` 收尾，所有 GDI 句柄在每条早退路径上都有 `finally` 配对。

---

## 1 覆盖率声明

### 1.1 范围规模

| 项 | 值 |
|---|---|
| 范围文件数 | 86（全部位于 `src/DeskBox/Controls/`，含 `WidgetContents/`） |
| 真实总行数（含空行） | 37,984 |
| 参考：`Get-Content \| Measure-Object -Line` 计数 | 34,755（该方法跳过空行，偏低，不作为口径） |
| 全文件精读 | 10 文件 / 11,226 行 |
| 部分精读（关键区域） | 4 文件 / 1,551 行 |
| 深读累计 | **12,777 行（33.6%）**，达到 ≥10,000 行要求 |
| 100% 模式扫描 | 86/86 文件 |

### 1.2 全文件精读清单

| 文件 | 行数 | 结论 |
|---|---|---|
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs` | 6396 | 多轮通读（1-1450 / 1451-2200 / 2201-2950 / 2951-3700 / 3701-4450 / 4451-5200 / 5201-6396） |
| `src/DeskBox/Controls/ScreenshotAnnotationLayer.xaml.cs` | 1936 | 通读；指针/文本编辑/撤销栈/像素效果全部核对 |
| `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs` | 1406 | 通读；GDI 句柄配对、双缓冲模糊、掩膜合成全部核对 |
| `src/DeskBox/Controls/FileItemSurface.xaml.cs` | 597 | 通读 |
| `src/DeskBox/Controls/FileItemSurface.xaml` | 202 | 通读 |
| `src/DeskBox/Controls/FileItemSelectionGeometry.cs` | 100 | 通读 |
| `src/DeskBox/Controls/CenteredWrapPanel.cs` | 139 | 通读 |
| `src/DeskBox/Controls/FileItemSurfaceStyleCache.cs` | 163 | 通读 |
| `src/DeskBox/Controls/FileItemPointerFeedback.cs` | 59 | 通读 |
| `src/DeskBox/Controls/AttachmentTileStrip.xaml.cs` | 228 | 通读 |

### 1.3 部分精读清单

| 文件 | 已读区域 | 行数 |
|---|---|---|
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs` | 1-620、2120-2228 | 729 / 2228 |
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs` | 82-341、620-905 | 546 / 3086 |
| `src/DeskBox/Controls/DesktopOrganizationPreviewCard.xaml.cs` | 55-124、243-307、405-484 | 215 / 542 |
| `src/DeskBox/Controls/MasterDetailLayoutPolicy.cs` | 95-155 | 61 / 155 |

### 1.4 模式扫描覆盖（86/86 文件）

已执行并在范围内逐条目视复核的扫描项：

- 并发/生命周期：`async void`（范围内 42 处）、`Task.Run`、`DispatcherQueue.TryEnqueue`、`ConfigureAwait`、`lock`、`SemaphoreSlim`、`CancellationTokenSource`、`Interlocked`、`+=`/`-=` 配对、`Dispose`、`Closed`/`Unloaded`。
- 资源：`FileStream`、`File.`、`Directory.`、`CreateFile`、`GetDC`、`DllImport`、`Marshal.Alloc`、`SafeHandle`、`CreateDIBSection`、`DeleteObject`。
- 错误处理：`catch`、`catch {`、`throw;`、`Task.FromResult`、丢弃式 `_ =`。
- 数据一致性：`Save`、`Flush`、`WriteAllText`、`File.Move`/`Replace`、`Rename`、journal。
- 边界：`Math.Clamp`（范围内 30 处，`Controls/` 全域 105 处全部过目）、`Substring`、`[0]`、`First()`、`Single()`、`int.Parse`、除法、`%`、`checked`。
- 安全：`Path.Combine`、`..`、符号链接、`Process.Start`、引号。

### 1.5 明确未覆盖的空白

按协议 §方法(3) 的 12–20 文件上限与时间预算，以下大文件**仅完成模式扫描，未逐行精读**，是本报告的盲区：

| 文件 | 行数 | 风险点（未验证） |
|---|---|---|
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.StackPopover.cs` | 3208 | 叠放弹窗开/关状态机、标题编辑子窗口生命周期、释放恢复 |
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs` | 剩余 2540 | `StackSurface_Drop`（2308）及叠放卡片视觉 |
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs` | 剩余 1499 | 菜单构建、快捷键分发 |
| `src/DeskBox/Controls/MarkdownDocumentView.cs` | 1341 | 文档测量/滚动/虚拟化 |
| `src/DeskBox/Controls/WidgetContents/MusicWidgetContent.xaml` | 1217 | 纯 XAML 绑定 |
| `src/DeskBox/Controls/WidgetContents/GlanceWidgetContent.xaml.cs` | 1195 | 3 处 `async void`、持久化 smoke |
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml` | 1081 | 视觉状态、`DropOverlay`、`SelectionCommandBar` 定义 |
| `src/DeskBox/Controls/MarkdownSourceEditor.xaml.cs` | 896 | 选择区 `Math.Clamp`（已抽查 660-721，安全） |
| 其余 ~68 个小文件 | ≈ 5,900 | `FileItemMenuBuilder`、`NativeShellFileDragProvider`、`FileItemDragPackage`、`FileDragSourceGuardDataObject`、`FileDragSessionState`、`SettingsComboBox`、`SettingsMultiSelectMenu`、`SearchResultRowControl`、`QuickCaptureDragPackage`、`TodoDragPackage`、`ImportFailureMessagePolicy`、`WidgetCompactPresentation`、`DesktopOrganizationTaskView.*` 等 |

---

## 2 缺陷清单

> 排序：严重度降序。同一根因多处出现时合并为一条并标注「其它位点」。

### R18-S7-01 模式切换后两套布局同时常驻可视树

- **严重度**：P3
- **置信度**：高
- **位置**：`src/DeskBox/Controls/FileItemSurface.xaml.cs:427-434`（`OnPresentationPropertyChanged`）、`src/DeskBox/Controls/FileItemSurface.xaml.cs:283-303`（`EnsureActiveLayout`）
- **代码**：

```csharp
if (args.Property == ModeProperty)
{
    if (surface._iconLayout is not null || surface._listLayout is not null)
    {
        surface.EnsureActiveLayout();
    }
    surface.InvalidateMeasure();
}
```

`EnsureActiveLayout()` 的实现只有「该布局为 null 时创建并 `LayoutHost.Children.Add`」，**没有任何移除另一套布局的分支**。

- **机制**：`Mode` 从 Icon 切到 List 时，`EnsureActiveLayout()` 新建列表模板并加入 `LayoutHost`，而先前创建的图标模板仍留在 `LayoutHost.Children` 中，仅靠 XAML 里的 `Visibility="{x:Bind IconLayoutVisibility, Mode=OneWay}"` 折叠。折叠元素的 `x:Bind LayoutContext` OneWay 绑定、`ProcessBindings` 生成的 `IDataTemplateComponent`、以及 `Image Source="{Binding Icon}"` 持有的位图引用全部继续存活。
- **触发条件**：任一已实现的 `FileItemSurface` 在 Icon/List 之间切换一次（切换视图按钮、或设置里的默认视图变更后重建容器时）。
- **影响**：每个条目长期携带第二套（折叠）子树；列表模式下 `LayoutHost` 的测量遍历与命中测试面积按 2 倍计。数量有界（每条目最多 2 套，反复切换不增长），因此**不是泄漏**，属常驻开销与命中测试风险；折叠子树的 `Image` 仍持有缩略图位图引用，会抬高每条目常驻内存。
- **修法建议**：`EnsureActiveLayout()` 在创建目标布局后把非活动布局 `LayoutHost.Children.Remove(...)`（保留字段引用即可复用，避免重建开销）；或在切换时对非活动布局设 `IsHitTestVisible = false` 并解除 `LayoutContext` 绑定。

### R18-S7-02 名称展开浮层每次调用新建两支 `SolidColorBrush`，违反共享样式缓存收敛决定

- **严重度**：P3
- **置信度**：高
- **位置**：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:173-182`（`ShowNameExpansion` 内）
- **代码**：

```csharp
tile.Background = new SolidColorBrush(
    FileItemSurfaceStyleCache.GetNeutralStateLayer(...));
...
nameText.Foreground = new SolidColorBrush(dark
    ? Color.FromArgb(0x8B, 0xFF, 0xFF, 0xFF)
    : Color.FromArgb(0x72, 0x00, 0x00, 0x00));
```

同文件 `ApplySelectionRectangleAppearance`（338-341）对同类需求使用的是 `SharedBrushCache.GetOrCreate(...)`。

- **机制**：`ShowNameExpansion` 每次调用都 `new` 两支画刷赋给条目元素，元素被回收复用后旧画刷成为垃圾；`SharedBrushCache` 已存在且同文件在用，此处绕过了它。
- **触发条件**：任何「名称被裁剪的图标模式条目」被单独选中 → `UpdateNameExpansionOverlay` → `ShowNameExpansion`。选中在文件网格里是高频动作（每次点选/方向键移动都会走一次视觉刷新）。
- **影响**：每条命中路径 2 次托管分配 + 2 个 `DependencyObject` 注册，随选中次数线性累积 GC 压力；无功能错误。与 `docs/architecture/drop_on_shortcut_open.md:271-274` 记录的「投放视觉全部收敛到共享样式缓存」决定不一致，属同类视觉代码的契约漂移。
- **修法建议**：改用 `SharedBrushCache.GetOrCreate(key, () => new SolidColorBrush(color))`，key 含 `dark` 与状态层 alpha。

### R18-S7-03 列表模式重命名编辑框的 `Math.Clamp` 上下界可能倒置并抛 `ArgumentException`

- **严重度**：P3
- **置信度**：中
- **位置**：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:2216-2218`
- **代码**：

```csharp
double contentWidth = Math.Max(60, host.ActualWidth - hostPaddingHorizontal);
double availableWidth = Math.Max(60, contentWidth - offsetX - 8);
width = ViewModel.IsListMode
    ? Math.Clamp(availableWidth, 80, contentWidth)
    : Math.Clamp(target.ActualWidth + (2 * (border + horizontalPadding)), 60, availableWidth);
```

- **机制**：`Math.Clamp(value, min, max)` 在 `min > max` 时抛 `ArgumentException`。此处 `min = 80` 是常量，`max = contentWidth` 的**下界被 `Math.Max(60, …)` 钉在 60**，因此当 `contentWidth ∈ [60, 79]` 时 `min > max`。同一表达式的另一支（图标模式）以 `availableWidth` 为 `max`，而 `availableWidth` 同样有 60 下限，恒满足 `60 <= availableWidth`，故安全；再往下的 `Math.Clamp(offsetX, 0, Math.Max(0, contentWidth - width))`（2255）也用 `Math.Max(0, …)` 正确兜住了倒置区间——**唯独 2217 这一处缺少同类兜底**，说明作者已意识到窄宿主场景但未覆盖这一支。
- **触发条件**：`host.ActualWidth - hostPaddingHorizontal <= 79`，即内容宿主宽度不足 80 DIP。最现实的入口是内容宿主尚未完成排列（`ActualWidth == 0` → `contentWidth == 60` → `Math.Clamp(60, 80, 60)` 必抛）；其次是窗口宽度被压到极窄的退化状态。
- **影响**：异常从 `PositionItemRenameTextBox` 抛出，经 `StartItemRenameAsync` → `RenameItemAsync`（`FileSurfaceContent.xaml.cs:1950`）一路无 `try/catch`，最终由 `_ = RenameItemAsync(armedItem)`（`OnSlowClickRenameTimerTick`，985）这类丢弃式调用或 `async void` 事件处理器抛出 → 被 `App.OnUnhandledException` 记日志并吞掉（`App.xaml.cs:6991` 设 `e.Handled = true`），表现为「重命名框不出现 / 慢点击重命名静默失效」，不崩溃。
- **修法建议**：`Math.Clamp(availableWidth, Math.Min(80, contentWidth), contentWidth)`；或先 `double safeMin = Math.Min(80, contentWidth);` 再 clamp，与 2255 行的 `Math.Max(0, …)` 兜底风格保持一致。

### R18-S7-04 多选命令栏永久折叠，5 个 `async void` 处理器与忙碌态写入成为不可达代码

- **严重度**：P3
- **置信度**：高
- **位置**：`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.xaml.cs:5787-5790`
- **代码**：

```csharp
private void UpdateSelectionCommandBar()
{
    SelectionCommandBar.Visibility = Visibility.Collapsed;
}
```

- **机制**：该方法签名与调用点（约 8 处，含每次框选增量 `ApplySelectionPreview`）都暗示「按选中数量更新命令栏」，实现却无条件写常量 `Collapsed`。`SetBusyOverlay`（3470-3502）仍在写 `SelectionCommandBar.IsEnabled = !isBusy`，XAML 里 5 个处理器仍挂着：`OpenSelectionButton_Click`（5792）、`CopySelectionButton_Click`（5800）、`CutSelectionButton_Click`（5805）、`DeleteSelectionButton_Click`（5810）、`RenameSelectionButton_Click`（5818），全部 `async void` 且用 `.SingleOrDefault()` 取条目。
- **触发条件**：无需触发——命令栏在构造后始终不可见。
- **影响**：无功能损失（多选操作仍可经右键菜单与快捷键完成），但造成三类长期债：①每次框选增量都执行一次无效的依赖属性写入；②5 个 `async void` 处理器成为死代码，一旦将来恢复可见就会立刻以 `.SingleOrDefault()` 面对空集合/多选集合；③`SelectionCommandBar` 的 XAML 定义、`IsEnabled` 写入与 `Visibility` 写入三处状态互相矛盾，后续维护者无法从代码判断该栏应否可见。
- **修法建议**：若确为有意退役，删除 `SelectionCommandBar` 的 XAML、5 个处理器、`UpdateSelectionCommandBar` 的全部调用点与 `SetBusyOverlay` 中的 `IsEnabled` 写入；若为临时禁用，改为 `Visibility = SelectedItems.Count > 1 ? Visible : Collapsed` 并在方法上注明禁用原因。

---

## 3 观察项

| 编号 | 位置 | 现象 | 为什么暂不立案 |
|---|---|---|---|
| O-S7-01 | `ScreenshotAnnotationLayer.xaml.cs:1860-1892` | `RebuildCanvas` 用 `AnnotationCanvas.Children.Clear()` 摘下正在编辑的内联 `TextBox` 后原样加回，**从不调用 `Focus()`**；`TextEditor_LostFocus` 因 `_isRebuilding` 早退而不提交，`_textEditor` 仍非空 | 唯一可达入口是 `SetSourceFrame` → `RequestRebuild`（截图捕获时调用一次）；其余调用方（`Undo`/`Redo`/`EraseAt`/`Clear`/`SetBounds`/`ActiveTool` setter）都先 commit 或 cancel 编辑器。属理论可达但实际时序不可达 |
| O-S7-02 | `ScreenshotAnnotationLayer.xaml.cs:666-680` | `ClampToBounds` 在 `_boundsWidth/_boundsHeight` 与 `AnnotationCanvas.ActualWidth/Height` 同时为 0 时返回未裁剪坐标，可记录越界标注 | 需要宿主在 `SetBounds` 之前就派发指针事件；导出时 `RenderToFrame` 走 `TryGetPixelRegion` 会再裁一次 |
| O-S7-03 | `ScreenshotAnnotationRasterizer.cs:936`（`DrawText`） | 导出用 `TextOutW`，不处理 CR/LF，多行文本导出为单行；屏幕预览用 `TextBlock` 会自动换行 | 未验证内联编辑器是否接受 Enter（`TextEditor_PreviewKeyDown` 把 Enter 映射为提交，故多行可能根本无法产生） |
| O-S7-04 | `ScreenshotAnnotationRasterizer.cs:470` | `DrawEllipse` 段数上限 512，超大椭圆导出可见多边形 | 视觉近似，非功能缺陷 |
| O-S7-05 | `ScreenshotAnnotationRasterizer.cs:1128-1210`（`GdiText`） | `MaximumExtent = 8192` 允许单次分配 8192×8192×4 的哨兵位图 + 同尺寸缓冲 + 覆盖度数组（约 600 MB） | 需要一条被渲染成 8192×8192 的单行文本标注；实际标注文本长度受编辑器输入限制 |
| O-S7-06 | `CenteredWrapPanel.cs:91-118` | 单个子元素宽于面板时按 `(finalSize.Width - lineWidth)/2` 居中，X 为负值被左侧裁剪 | 该面板用于紧凑横排图标，无超宽子元素场景；属布局语义边界 |
| O-S7-07 | `CenteredWrapPanel.cs:51-89` | 用 `lineWidth == 0` 作「本行为空」哨兵，零宽子元素会吞掉后续子元素的间距并跳过换行判定 | 需要零宽子元素，实际不可达 |
| O-S7-08 | `FileItemSurfaceStyleCache.cs:145-160` | `BlendColors` 为私有且无任何调用点（死代码） | 无运行时影响 |
| O-S7-09 | `FileSurfaceContent.xaml.cs:5302-5317` | `ApplyDropVisual(state)` 的 `state` 参数对结果无影响：无论何值都写 `DropOverlay.Visibility = Collapsed`、各面板 `Opacity = 1`；`_lastDropVisualState` 只为提前返回而维护 | 方法内有注释说明这是与独立文件控件对齐的**有意**行为（改由原生拖拽标题条传达操作语义），`DropOverlay` 因此永久折叠 |
| O-S7-10 | `FileSurfaceContent.xaml.cs:3184-3191` | `var deferral = e.GetDeferral()` 之后、`try` 之前还有 `NoteImportStartedForProtocol` 与 `BeginTrackedImport()` 两条语句；若其中任一句抛出（`BeginTrackedImport` 会同步改 UI 并触发 `ImportBusyChanged` 订阅者），deferral 永不 `Complete()`，拖放会话悬挂 | 需要订阅者抛异常才可达；同型位点：`FileSurfaceContent.ItemVisuals.cs:665-669`（`ItemSurface_Drop`）。两者都属「deferral 取得早于 try」的同一模式，暂按观察记录 |
| O-S7-11 | `FileSurfaceContent.SelectionAndMenus.cs:291-323` | `CacheSelectionHits` 一次性缓存 `TransformToVisual(selectionOverlay)` 的边界，框选过程中列表若滚动则命中判定用陈旧坐标 | 未观察到框选期间的自动滚动实现 |
| O-S7-12 | `FileSurfaceContent.SelectionAndMenus.cs:2133-2170` | `ApplyStackProjectionChange` 用 `_stackProjectionTransitionPending` 做窗口闩锁，但闩锁是布尔而非计数：两次重叠调用时第一次的 Low 优先级回调会把标志清零，第二次窗口尚未结束 | 需要两个投影变更在同一帧内重叠；后果仅是拖拽预览提前一帧恢复 |
| O-S7-13 | `FileSurfaceContent.SelectionAndMenus.cs:606-618` | `_ = ViewModel.CreateManualStack(items)` 丢弃 `bool` 返回值，创建失败（返回 `false`）时用户无任何反馈 | `CreateManualStack` 为同步方法（`WidgetViewModel.Stacks.cs:1178`），丢弃的只是失败信号，非并发风险 |
| O-S7-14 | `FileSurfaceContent.ItemVisuals.cs:245-292` | `EnsureStackPopoverNameExpansionOverlay` 直接返回缓存的 overlay，不校验它是否仍挂在当前 `_stackPopoverSelectionHost` 下 | 弹窗宿主重建路径未精读（`StackPopover.cs` 未覆盖），无法确认宿主是否会换 |
| O-S7-15 | `AttachmentTileStrip.xaml.cs:83,88` | `async void AttachmentTile_Loaded` 与 `async void AttachmentTile_DataContextChanged` 均无 `try/catch`，直接 `await attachment.EnsureThumbnailAsync()`；后者只有 `try/finally` 无 `catch`（`TodoAttachmentViewModel.cs:68-87`） | `App.OnUnhandledException` 设 `e.Handled = true`（`App.xaml.cs:6991`），进程存活；`_thumbnailLoadAttempted = Thumbnail is not null` 使失败可重试。后果仅为日志 + 占位图标 |
| O-S7-16 | `DesktopOrganizationPreviewCard.xaml.cs:262-266` | `int visible = _target.Items.Count;` —— 预览卡片**不做虚拟化**，一次 `LayoutItems` 为全部条目 `CreateTile`（每 tile 含 `Image`+`FontIcon`+`TextBlock`+`Button` 并读取设置）；`_tiles` 只增不减，条目数下降后多余 tile 的 `Image.Source` 仍持有位图 | 分组条目数受桌面整理分组规模限制；`Dispose`（529-530）会统一 `Image.Source = null` 并清空 |
| O-S7-17 | `DesktopOrganizationPreviewCard.xaml.cs:281,440` | `ExpandButton.Visibility = Visibility.Collapsed` 恒执行；`if (next >= _visibleCount)` 因 `_visibleCount == Items.Count` 恒为假 —— `_expanded` / `ExpandButton` / `IsExpanded` 整条「展开更多」通路为死代码 | 无功能损失（全部条目始终可见），属遗留代码 |
| O-S7-18 | `FileSurfaceContent.xaml.cs:1883-1916` | `Environment.GetFolderPath(DesktopDirectory)` 在桌面被重定向或不可用时返回空串，`Path.Combine("", candidateName)` 退化为相对路径，`SuppressDraggedArrivals` 收到永不匹配的路径 | 结果只是抑制登记无效（该文件仍会被自动整理），不影响文件本身 |
| O-S7-19 | `FileItemSurface.xaml.cs:261` | `ItemNameText` getter 用 `!` 抑制 `_listItemNameText`/`_iconItemNameText` 的可空性，而 `FindName` 失败时二者真为 null → 调用方 `NullReferenceException` | 需要模板元素名与 `CreateLayout` 的字符串不一致（模板漂移），当前一致 |

> 另有两条因篇幅并入正文说明、未单列：`FileItemSelectionGeometry.cs:60-88` 以字符串 `Tag is "InteractiveSurface" or "StackSurface"` 作为控件契约（字符串契约，重构即静默失效）；`FileSurfaceContent.SelectionAndMenus.cs:480/528` 存在同名重载 `FindItemSurface(WidgetItem)` 与 `static FindItemSurface(object?)`（重载解析陷阱）。

---

## 4 契约与架构隐患

1. **`FileItemSurface` 的「呈现所有权」契约与实现不一致。** `docs/architecture/current_architecture.md:318` 写明「`FileItemSurface` owns icon/list item presentation」。实现中 `Mode` 切换只折叠不卸载（见 R18-S7-01），因此「owns presentation」实际是「owns both presentations simultaneously」。若后续有人依据该行文档假定同一时刻只有一套模板存在（例如在 `CreateLayout` 的 `FindName` 结果上做缓存失效判断），会得到与文档相反的事实。

2. **共享样式缓存收敛决定存在未覆盖点。** `docs/architecture/drop_on_shortcut_open.md:271-274` 记录了一次明确的收敛决定：把投放/悬停/叠放三种视觉统一到 `FileItemSurfaceStyleCache`，并删除 `_dropTargetSurfaceBrush` / `_dropTargetBorderBrush` / `_pressedSurfaceBrush` 三个私有画刷。该决定只覆盖了「投放类」视觉，**名称展开浮层（`ShowNameExpansion`）仍在自建画刷**（R18-S7-02），成为同类视觉的第二套来源。建议把该收敛决定的作用域从「投放视觉」扩展到「条目上的所有临时着色层」。

3. **拖放 deferral 取得顺序未纳入拖拽契约。** `docs/architecture/[重要勿删]file_drag_stack_contract.md:3` 定义该文件族是「拖拽、排序、叠放、真实传输之间边界」的回归清单，`435-437` 给出了 partial 到职责的映射。但契约未规定「`GetDeferral()` 必须紧贴 `try`」这一条不变式，而 `FileSurfaceContent.xaml.cs:3184` 与 `ItemSurface_Drop`（`ItemVisuals.cs:665`）两处都在 deferral 与 `try` 之间插入了会同步触发 UI 通知的语句（O-S7-10）。建议在该契约文档中补一条「deferral 与其 `try` 之间不得有可抛语句」。

4. **架构文档的行号引用已漂移。** `docs/architecture/widget-group-residency-roadmap-20260918.md:50` 把磁盘对账指向 `FileSurfaceContent.xaml.cs:587-639`（当前为 585-645）、`:59` 把挂起指向 `563-585`（当前 `OnDeactivated` 在 465）、`:64` 把 `Dispose` 指向 `5249-5291`（当前 `Dispose` 在 6351-6396）。文档结论仍成立，但行号已不可导航，会削弱后续审查的复核效率。

5. **`SelectionCommandBar` 存在三处互相矛盾的状态写入**（R18-S7-04）：XAML 定义、`UpdateSelectionCommandBar` 的无条件 `Collapsed`、`SetBusyOverlay` 的 `IsEnabled = !isBusy`。`docs/architecture/current_architecture.md:383` 明确「File-specific title editing and drag behavior stay in `FileSurfaceContent`」，即该控件内的文件专属交互归本类所有；一处「永远折叠」的实现与 5 个仍挂接的处理器并存，属于本类内部契约自相矛盾，建议在下一轮直接清理而非保留。

---

## 5 统计

### 5.1 缺陷与观察项分布

| 维度 | P0 | P1 | P2 | P3 | 合计 |
|---|---|---|---|---|---|
| 数量 | 0 | 0 | 0 | 4 | 4 |
| 占比 | 0% | 0% | 0% | 100% | 100% |

| 置信度 | 确定 | 高 | 中 | 待证 |
|---|---|---|---|---|
| 缺陷 | 0 | 3 | 1 | 0 |
| 观察项 | — | — | — | 19 |

### 5.2 缺陷密度

| 指标 | 值 |
|---|---|
| 缺陷 / 千行（按 37,984 行） | 0.105 |
| 观察项 / 千行 | 0.500 |
| P0+P1 / 千行 | 0.000 |

### 5.3 按重点方向归类

| 重点方向 | 命中缺陷 | 命中观察项 | 判定 |
|---|---|---|---|
| 依赖属性 / 事件泄漏 | 0 | 2（O-S7-14、O-S7-19） | 依赖属性回调全部幂等，事件订阅配对完整 |
| 指针捕获与释放配对 | 0 | 0 | `ScreenshotAnnotationLayer`、`SelectionAndMenus`、`SearchResultRowControl`、`StackPopover` 全部成对；`PointerCaptureLost` 兜底齐备 |
| 视觉树重建状态丢失 | 1（R18-S7-01） | 2（O-S7-01、O-S7-14） | 唯一实质问题为双布局常驻 |
| `Composition` / `Visual` 资源释放 | 0 | 0 | `ElementCompositionPreview.GetElementVisual` + `StartAnimation`/`StopAnimation` 均为元素自有资源，无需 `Dispose`；无 `Compositor` 自建 |
| 测量/排列除零与 NaN | 1（R18-S7-03） | 3（O-S7-02、O-S7-06、O-S7-07） | `Math.Clamp` 倒置 1 处；除零全部有 `Math.Max(1, …)` 兜底 |
| 原生资源（GDI 句柄） | 0 | 1（O-S7-05） | `CreateDIBSection`/`CreateFont`/`CreateCompatibleDC` 在每条早退路径上均由 `finally` 配对 `DeleteObject`/`DeleteDC` |

### 5.4 扫描命中量（范围内）

| 模式 | 命中数 | 已复核 |
|---|---|---|
| `async void` | 42 | 42 |
| `Math.Clamp` | 30（`Controls/` 全域 105） | 105 |
| `CapturePointer` / `ReleasePointerCapture` | 24 | 24 |
| `GetDeferral()` | 2 | 2 |
| `DispatcherQueue.TryEnqueue` | 21 | 21 |
| `catch {`（无异常变量） | 9 | 9 |
| `DllImport` | 6 | 6 |

---

## 6 复核命令（只读）

```powershell
# 1. R18-S7-01：确认 EnsureActiveLayout 只增不减、Mode 变更只折叠不卸载
Select-String -Path 'src\DeskBox\Controls\FileItemSurface.xaml.cs' -Pattern 'EnsureActiveLayout|_iconLayout|_listLayout|LayoutHost.Children'
Select-String -Path 'src\DeskBox\Controls\FileItemSurface.xaml' -Pattern 'IconLayoutVisibility|ListLayoutVisibility'

# 2. R18-S7-02：确认同文件内两种画刷来源并存
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.ItemVisuals.cs' -Pattern 'new SolidColorBrush|SharedBrushCache.GetOrCreate'

# 3. R18-S7-03：确认列表模式 clamp 的上下界来源
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs' -Pattern 'Math.Clamp\(' -Context 2,1

# 4. R18-S7-04：确认命令栏永久折叠且处理器仍在
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs' -Pattern 'UpdateSelectionCommandBar|SelectionCommandBar'
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml' -Pattern 'SelectionCommandBar'

# 5. O-S7-10：确认 deferral 与 try 之间存在可抛语句
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs','src\DeskBox\Controls\WidgetContents\FileSurfaceContent.ItemVisuals.cs' -Pattern 'GetDeferral|BeginTrackedImport|NoteImportStartedForProtocol' -Context 0,3

# 6. 契约漂移：确认架构文档行号与当前实现不符
Select-String -Path 'docs\architecture\widget-group-residency-roadmap-20260918.md' -Pattern 'FileSurfaceContent.xaml.cs:\d+'
Select-String -Path 'src\DeskBox\Controls\WidgetContents\FileSurfaceContent.xaml.cs' -Pattern 'private void Dispose|QueueDiskReconciliationIfStale|OnDeactivated'
```

---

## 7 自评

### 7.1 最值得复核的 3 条

1. **R18-S7-03（`Math.Clamp(availableWidth, 80, contentWidth)` 倒置）** —— 这是本段唯一一处能在窄宿主下抛 `ArgumentException` 的真实边界缺陷，且同一表达式相邻分支都做了 `Math.Max` 兜底，唯独此处没有。复核要点：确认内容宿主的最小宽度是否被上游（widget 最小尺寸 / 网格列宽）保证 `>= 80`；若上游确有保证，本条应降为观察项，但**仍建议改写成 `Math.Min(80, contentWidth)`**，因为该保证不在本文件内可见。
2. **R18-S7-01（双布局常驻）** —— 影响面最大（每个已实现条目 ×2 子树 + 位图引用），且与 `current_architecture.md:318` 的「owns presentation」表述冲突。复核要点：`LayoutContext` 的 OneWay 绑定在折叠子树上是否仍会触发 `PropertyChanged` 刷新（若是，则每次 ViewModel 属性变更都要多付一份绑定代价）。
3. **R18-S7-02（名称展开浮层自建画刷）** —— 复核要点：确认 `SharedBrushCache` 的 key 设计是否支持「随主题变化的半透明中性层」，若支持则本条为纯修正；若不支持则说明当初绕过缓存是有意的，本条应改为观察项。

### 7.2 可能误判（自我怀疑）

- **R18-S7-03** 的触发条件依赖「内容宿主 `ActualWidth` 可小于 80」。我没有找到 widget 最小宽度的定义（`WidgetShell`/`WidgetManager` 在本段范围外且未精读），因此**若上游有硬下限 ≥ 200 DIP，本条实际不可达**，应降级为观察项。这是我给出的唯一一条「中」置信度缺陷，请优先验证。
- **R18-S7-04** 我无法证明「命令栏本应可见」。若产品在某一轮已明确退役多选命令栏，本条应改判为「死代码清理建议」而非缺陷。判定依据只能来自产品意图，代码本身无法给出。
- **R18-S7-01** 若 `IconLayoutVisibility`/`ListLayoutVisibility` 之外还有一层「非活动布局 `LayoutHost.Children.Remove`」的逻辑（我未在 597 行内找到，但未逐行 grep 全部 `Children.Remove` 调用），则本条不成立。

### 7.3 本次审查的局限

- 本段代码的防御密度很高（`Math.Max`/`Math.Min` 兜底、`try/finally` 配对、`_isDisposed`/`_isRebuilding`/`_isCommittingText` 一类重入闩锁遍布），**4 条 P3 的结果可能低估了缺陷密度**：真正的风险更可能藏在未精读的 25,000 行里，尤其是 `FileSurfaceContent.StackPopover.cs`（3208 行，叠放弹窗的状态机与子窗口生命周期）与 `FileSurfaceContent.ItemVisuals.cs` 剩余 2540 行（`StackSurface_Drop`）。建议下一轮把这两处列为首要深读对象。
- 所有结论均来自静态阅读，未做任何运行时验证；凡涉及「时序是否可达」的判断（O-S7-01、O-S7-02、R18-S7-03）都带有不可消除的不确定性。
