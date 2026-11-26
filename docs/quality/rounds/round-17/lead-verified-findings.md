# Round-17 Lead 独立复核记录（去重前工作底稿）

> 本文件记录主流程在等待 5 路 SubAgent 期间**独立静态复核**确认的问题，作为汇总阶段交叉验证与去重合并的输入。
> 审查对象：当前工作树（HEAD `61213206` + 未提交改动）。仅静态阅读，未执行任何代码/测试。

## LV-01（确定，P1）截图文本标注导出后变成实心色块

- 位置：`src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs:1245-1252`（`GdiText.TryRender` 覆盖度提取）
- 代码：

```csharp
coverage = new byte[bitmapWidth * bitmapHeight];
for (int i = 0; i < coverage.Length; i++)
{
    int offset = i * 4;
    byte green = buffer[offset + 1];
    byte blue = buffer[offset];
    coverage[i] = green > blue ? green : blue;
}
```

- 根因：DIB 为 32bpp BI_RGB（内存序 BGRA）。底图哨兵 `SentinelColorRef = 0x00FF00FF`（B=0xFF, G=0x00, R=0xFF），字形 `TextColorRef = 0x00FFFFFF`（B=G=R=0xFF）。**蓝色通道在哨兵与字形中恒为 0xFF**，因此 `max(green, blue)` 恒等于 255；GDI 抗锯齿实际只把 green 通道写成 `255 * coverage`。结果整块文本 DIB 矩形（`GetTextExtentPoint32W` extent + 2×`Padding`=2）被判为全覆盖，`DrawText`（同文件 `:936-986`）随后对每像素执行 `BlendPixel(..., alpha/255.0, 1)` → 导出图上的文字被标注色实心矩形覆盖。
- 自证矛盾：同文件 `:1116-1127` 的 `<remarks>` 写明"red and blue are 255 in both colours, so only green carries the signal"，而实现取了 `max(green, blue)`；正确写法应为 `coverage[i] = green;`。
- 影响面（确定）：
  - 导出链：`src/DeskBox/Views/ScreenshotCaptureWindow.xaml.cs:1751` `CapturedFrame annotated = AnnotationLayer.RenderToFrame(frame, _dpiScale);` → `src/DeskBox/Controls/ScreenshotAnnotationLayer.xaml.cs:1934` `RenderToFrame` → `ScreenshotAnnotationRasterizer.Render(...)`。保存 PNG / 复制到剪贴板 / 固定截图三条出口全部经过该路径。
  - 屏幕预览链不受影响：`ScreenshotAnnotationLayer.CreateAnnotationVisual` 的 `case ScreenshotAnnotationTool.Text` 用 `TextBlock` 正常显示 → **屏幕所见与导出结果不一致**（导出丢失文字，变成色块）。
- 测试盲区（确定）：`tests/DeskBox.Tests/ScreenshotAnnotationRasterizerTests.cs`（390 行）只覆盖 Rectangle/Mosaic/Blur/DPI/1px 边界/None-Eraser；文本用例仅断言 `Pixels.Length == 4` 与 `AlphaAt(0,0) == 255`（白底帧本身 alpha 即 255），未验证任何字形像素。
- 建议修复（最小侵入）：`coverage[i] = green;`（1 行），并补一条"文本标注中心像素 != 标注色、且存在部分覆盖像素"的回归断言；同时修正 `:1122` 的注释措辞（"green (and blue)" 应为 "green only"）。

## LV-02（确定，P2）当前工作树无法通过仓库自带静态门禁（CI 红）

- 命令：`C:\Python314\python.exe scripts/quality/static_gate.py`（`PYTHONIOENCODING=utf-8`）
- 结果：`门禁结论: FAIL (2 项)`
  - `async void 258 > 基线 257`
  - `empty_catch 新增 1 处`（当前 117，基线 116）
- 新增 `async void`（相对 HEAD，唯一新增）：`src/DeskBox/Views/SettingsWindow.Maintenance.cs:399` `private async void OpenBackupFolderButton_Click(...)`（仅 `catch` 分支里 `await ShowInfoDialogAsync(...)`；同文件 `:390`、`:419` 的同类处理器本已是 `async void`，属既有风格）。
- 新增空 `catch`（相对 HEAD 共 3 处，净超基线 1 处）：
  - `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:3005`（`catch { }` 包住 `ElementCompositionPreview.GetElementChildVisual/GetElementVisual` 探测）
  - `src/DeskBox/Services/SettingsService.cs:1088`（`finally` 里删临时文件的 `catch (IOException) { }`）
  - `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1661`（窗口 `Closed` 回调里 `menu.Hide()` 的 `catch { }`）
- 判据：`scripts/quality/static_gate.py:7` 明示"async void 计数 <= 基线"；`:370-373` 对 `empty_catch` 计数做棘轮。工作树已把这些数字写进 `scripts/quality/static-baseline.json`（`async_void_count: 257`、`empty_catch_count: 116`），但代码实际为 258/117 → 门禁必然失败，CI 无法通过。
- 工具弱点（观察项，非缺陷）：基线文件只存计数不存条目清单，门禁无法定位是哪一条；且超基线时把**当前全部**违规行都标成 `✗ [xxx 新增]`，标签误导。
- 建议修复（按最小侵入与仓库惯例二选一，需用户裁决）：
  1. 基线棘轮推进：`static_gate.py --update-baseline` 后提交新基线，并在 `notes` 记录新增 3 处空 catch 与 1 处 async void 的逐条理由（既有先例：基线 `notes` 里记录了 R9 的同类推进）。
  2. 消除新增：`SettingsWindow.Maintenance.cs:399` 改用 `RunGuardedAsync` 包装（与 `:390`/`:419` 一致）；三处空 catch 至少补 `App.Log` 或注释说明。

## 交叉验证备忘（已确认 PASS，供总报告引用）

- 13 语言资源一致性：3220 键 × 13 文件，0 缺失/0 多余（`.tmp-test/localization-parity.ps1`）；47 处占位符差异为语序/日期格式本地化，非缺陷。
- 剪贴板写配对：12 `SetContent` / 18 `MarkWrite` / 0 未配对。
- 契约断言重放：命中 5837，失联 15（新增 0）。
- 新增源码已纳入构建：`src/DeskBox/DeskBox.csproj` 使用默认 Compile glob（仅 `Remove` AOT smoke/fixture），未跟踪的 `ScreenshotAnnotation*.cs`、`Platform/ChildProcessJob.cs`、`Views/ScreenshotPinWindow*.cs` 均会被编译；`native/deskbox-native/src/lib.rs:9` 已声明 `mod com_scaffold;`。
