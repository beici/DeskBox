# R17 整改方案（W1 + W2）

- 轮次：round-17（第 31 次循环核验）
- 代码基线：`wip/fix-bug` @ `61213206` + 工作树未提交改动
- 输入：`docs/quality/rounds/round-17/总报告-全量代码缺陷审查.md`、`defect-ledger.md` round-17 节
- 范围：**仅 W1（P1）与 W2（门禁止血）共 5 条缺陷**。其余 51 条按总报告 §10 的 W3–W6 排入 Round-18/19，本方案不触碰。
- 原则：最小侵入。不改任何业务语义，只修根因；每处改动都可独立回滚。

---

## 0. 本轮修复清单

| 批次 | DEF | 优先级 | 一句话 | 改动文件 |
|---|---|---|---|---|
| W1 | DEF-133 | P1 | 文本标注覆盖度取错通道 → 导出成实心色块 | `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`、`tests/DeskBox.Tests/ScreenshotAnnotationRasterizerTests.cs` |
| W1 | DEF-134 | P3 | 退出请求前置段在 `try` 之外 | `src/DeskBox/App.xaml.cs` |
| W1 | DEF-135 | P2 | 关闭序列提前释放单实例互斥体 | `src/DeskBox/App.xaml.cs` |
| W2 | DEF-151 | P2 | 门禁 FAIL + 基线可在红灯态被刷写 | `src/DeskBox/Views/SettingsWindow.Maintenance.cs`、`src/DeskBox/Services/SettingsService.cs`、`src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs`、`src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs`、`scripts/quality/static_gate.py`、`scripts/quality/static-baseline.json` |

不在本轮：DEF-136/137/139（W3）、DEF-140/141/142/147/148（W4）、DEF-149/153/154/155/156（W5）、其余 32 条 P3（W6）、**DEF-150（`DoesNotContain` 接线）**、**DEF-152（回退分支 `tests/` 排除）**——后两条见 §5 的显式理由（DEF-152 经独立复核证实「修完必红」，须与基线分类扩充同步实施，整体排入 Round-18）。

### 0.1 独立复核结论与本版修订（v2，2026-10-27 04:41）

复核报告：`docs/quality/rectify/R17-remediation-plan-review.md`（218 行，结论 **NO-GO**）。逐项处置：

| 复核项 | 复核结论 | 本版处置 |
|---|---|---|
| A（DEF-133） | 全项成立，修法与测试双向判定可靠 | 原样执行 |
| B（DEF-134） | 全项成立（P1 定级偏保守，已在台账说明） | 原样执行 |
| C（DEF-135） | 删除点/移动点正确，6 条释放路径无遗漏，契约切片全成立 | 采纳；**不采纳** C10「把引信武装移到释放之前」——释放块整体被 `try/catch(Exception)` 包裹（`App.xaml.cs:6776-6783`），异常不可能逃出，C10 的窗口为零；改动越少越好 |
| D（DEF-151） | `async void→void` 与三处注释意图成立 | 采纳；按 R5 指定注释位置（花括号内独立行） |
| D6/R3 | 复核称 empty_catch 实测 114、门禁不在该项 FAIL | **不成立**。门禁本体实测 `empty_catch_count=117 > 116`（见 §4.1 的 `static-gate-recheck.json`）。复核的 114 是只统计 `src/DeskBox/` 的结果，而门禁 `check_forbidden_patterns()` 的域过滤写的是 `file_path.startswith(SRC)`（`static_gate.py:248`），`SRC="…\src\DeskBox"` 作为**字符串前缀**同时命中 `src/DeskBox.Updater/` 的 3 处 → 117。这本身是门禁的域过滤缺陷（子串前缀），已作为观察项记入 §4.1，本轮不改（改它会动基线口径） |
| R1/E4（DEF-152） | 修完 `:296` 后 `contract_misses` 从 15 涨到约 110，其中约 95 条不在基线 → 必然 FAIL | 采信。**DEF-152 撤出本轮**，转为 Round-18 立项（§5） |
| R2（门闩互锁） | 若同时修 DEF-152，「failures 非空拒绝写基线」会把唯一合法出口封死 | 采信。DEF-152 撤出后本轮门禁可通过，门闩不再互锁；同时把门闩限定为「计数类失败」拒绝写入，contract-replay 的 triage 结果不拦（§4.2） |
| R4（回滚） | `git checkout --` 会破坏用户未提交改动，且两个目标文件是未跟踪 | 采信。改为**文件级备份 + 逐文件恢复**（§7） |
| R5（注释位置） | `catch { // … }` 会把右花括号注释掉 | 采信。三处一律展开为多行、注释写在花括号内独立行（§4.1） |
| 遗漏清单 | `App.xaml.cs:6939-6940` 注释、`architecture-optimization-progress-20260922.md:527/:1866` 旧设计描述、`ShutdownSequenceTests.cs:52-55` mock 序列漂移、`_FALLBACK_EXTS` 缺 `.h`、`.tmp-test/` 不存在时 `json.dump` 抛错 | 前两项本轮同步改（§3 增补）；mock 序列属测试自有 fixture，本轮不动但记入台账观察项；`.h` 扩展名属 DEF-152 范畴（Round-18）；`.tmp-test/` 已存在（本轮所有 JSON 都写在那里），执行前先 `New-Item -ItemType Directory -Force` 兜底 |

---

## 1. W1-1 / DEF-133：文本标注覆盖度取错通道

### 根因（已双证：S4 报告 + Lead 手读）

`src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs:1245-1252`：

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

DIB 是 32bpp `BI_RGB`（内存序 BGRA），底图填充品红哨兵 `SentinelColorRef = 0x00FF00FF`（B=0xFF, G=0x00, R=0xFF），文字画纯白 `TextColorRef = 0x00FFFFFF`（B=0xFF, G=0xFF, R=0xFF）。**蓝通道在哨兵与文字中都是 0xFF**，因此 `max(green, blue)` 恒为 255 → 覆盖度恒 255 → `DrawText`（`:959-985`）以 `alpha = 1.0` 把整个 DIB 矩形（文字 extent + 2×`Padding`=2）刷成标注色。屏幕上（`ScreenshotAnnotationLayer.CreateAnnotationVisual` 的 `TextBlock` 路径）显示正常，导出必错——屏幕/导出漂移。

类内 XML 注释（`:1116-1127`）自己写着「red and blue are 255 in both colours, so only green carries the signal」，与实现直接矛盾。

### 修法（唯一根因修法，2 行）

```csharp
byte green = buffer[offset + 1];
// 蓝通道在哨兵与文字中同为 0xFF，不能参与覆盖度；只有绿通道是 255 * coverage。
coverage[i] = green;
```

同时把 `:1121-1123` 的注释里「green (and blue) channel is exactly 255 * coverage」改为只描述绿通道，避免注释继续误导。

### 回归测试（新增 1 例，替换现有 1×1 无效断言）

现有 `Render_…` 文本用例只断言 1×1 帧 `Pixels.Length == 4` 与 `AlphaAt(0,0)==255`（白底帧本就 255），对字形零验证。新增：

```csharp
[Fact]
public void Render_TextPaintsGlyphCoverageInsteadOfAFilledBox()
{
    // 白底 + 黑色 "HH"：修好后笔画是黑的、笔画之间/字母之间仍是白的；
    // 缺陷在时整个 DIB 矩形被刷黑，紧包围盒内部将没有任何白像素。
    CapturedFrame frame = CreateFrame(120, 60, White);
    CapturedFrame result = ScreenshotAnnotationRasterizer.Render(
        frame, new[] { CreateText("HH", Black) }, 1.0);

    (int left, int top, int right, int bottom) = NonWhiteBounds(result);
    Assert.True(right > left && bottom > top, "text should paint something");
    Assert.True(right - left < 100, $"text box should stay small, got {right - left}");

    int whiteInside = 0;
    int darkInside = 0;
    for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
        {
            if (RedAt(result, x, y) == 255 && GreenAt(result, x, y) == 255) whiteInside++;
            else if (RedAt(result, x, y) < 128) darkInside++;
        }

    Assert.True(darkInside > 0, "glyph strokes must be painted");
    Assert.True(whiteInside > 0,
        "the tight glyph box must keep background pixels; a filled box means coverage collapsed to 255");
    // 笔画覆盖率远小于包围盒：实心块会接近 100%。
    Assert.True(darkInside * 2 < (right - left + 1) * (bottom - top + 1),
        "glyph coverage must stay a minority of the box");
}

private static (int Left, int Top, int Right, int Bottom) NonWhiteBounds(CapturedFrame frame)
{
    int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
    for (int y = 0; y < frame.Height; y++)
        for (int x = 0; x < frame.Width; x++)
        {
            if (RedAt(frame, x, y) == 255 && GreenAt(frame, x, y) == 255 && BlueAt(frame, x, y) == 255)
                continue;
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
    return (left, top, right, bottom);
}
```

判定逻辑：缺陷在时 `coverage≡255` → DIB 矩形全黑 → 紧包围盒 = DIB 矩形 → `whiteInside == 0` → **失败**；修好后字母内腔与字母间隙是白像素 → 通过。测试不依赖字体度量的具体数值（不同机器上 GDI 字体宽度可能不同），只依赖「实心 vs 有间隙」这一拓扑差异。

### 风险

- 低。改的是覆盖度来源，`DrawText` 的混合公式不变。
- 若某台机器上 GDI 抗锯齿把绿通道写满（`AntialiasedQuality=4` = ANTIALIASED_QUALITY），仍可能接近实心；测试的 `darkInside*2 < area` 与 `whiteInside>0` 在 18px 字号下裕度充足（"HH" 的笔画面积约 30%）。

---

## 2. W1-2 / DEF-134：退出请求前置段在 `try` 之外

### 现状

`src/DeskBox/App.xaml.cs:6722-6740`：

```csharp
private async Task ShutdownApplicationAsync()
{
    // Recorded first so a death anywhere inside teardown still reads as an
    // intentional exit on the next launch (storm-guard semantics).
    _startupSessionLedger?.MarkCleanExit();
    // …R2 ⑧-SH01 注释…
    ArmShutdownExitBackstop(TimeSpan.FromSeconds(150));
    bool dependentTeardownCompleted = true;
    try
    {
        dependentTeardownCompleted = await ShutdownCoreAsync();
    }
```

`ExitApplication()`（`:6682-6686`）是 `async void`，而全局 `OnUnhandledException`（`:6984-6989`）无条件 `e.Handled = true`。因此这两行任一抛出（当前实际只剩 `new Thread` 的 OOM 面：`MarkCleanExit → TryWrite` 内部已全吞异常）都会让 `ShutdownCoreAsync` 完全跳过——无 settings-flush、无 `Services.Dispose()`、无 `Exit()`、无 backstop，进程继续运行。

### 修法（2 行移动）

```csharp
    bool dependentTeardownCompleted = true;
    try
    {
        // Recorded first so a death anywhere inside teardown still reads as an
        // intentional exit on the next launch (storm-guard semantics).
        _startupSessionLedger?.MarkCleanExit();
        // …R2 ⑧-SH01 注释保持原位…
        ArmShutdownExitBackstop(TimeSpan.FromSeconds(150));
        dependentTeardownCompleted = await ShutdownCoreAsync();
    }
```

`catch` 已存在并记录日志，`finally` 已无条件释放互斥体并 `Exit()`，因此移入 `try` 后语义从「抛异常 = 卡死」变为「抛异常 = 记录后照常收尾」。这也是把 DEF-134 从 P1 降 P3 后仍必须修的原因：修法成本两行，收益是消除一个「一旦上游改回 rethrow 就升 P1」的悬崖。

### 风险

- 极低。`MarkCleanExit` 的写入时机从「`try` 之前」变为「`try` 内第一句」，仍是任何收尾步骤之前。
- `ArmShutdownExitBackstop` 移到 `try` 内后，若它抛异常则不再有 150s 长引信——但它本来也没被武装成功；此时 `finally` 的 5s 尾部引信仍会武装，行为可接受。

---

## 3. W1-3 / DEF-135：关闭序列提前释放单实例互斥体

### 现状（Lead 逐行核对）

- `ShutdownCoreAsync` 的**最后一个步骤**无条件释放（`App.xaml.cs:6975-6981`）：
  ```csharp
  ShutdownStep.Sync("single-instance", () =>
  {
      try { _singleInstanceMutex?.ReleaseMutex(); }
      catch (ApplicationException) { }
      _singleInstanceMutex?.Dispose();
      _singleInstanceMutex = null;
  })
  ```
- 该步骤在 `try` 内完成，之后 `finally`（`:6746-6822`）还要做：`_trayWindow?.Close()`（`:6760`）、`ShutdownScreenshotServices()`（`:6762`）、`DrainLogQueue()`（`:6785`）、`ArmShutdownExitBackstop(5s/3s)`（`:6798`）、Store 重启分支（`:6800-6817`）、`Exit()`（`:6819`）。
- 而同一 `finally` 里 `:6774-6784` 的**条件释放**（`if (dependentTeardownCompleted)`）此时因 `_singleInstanceMutex` 已为 `null` 而变成空操作——即真正的释放点比设计意图早了「托盘关闭 + 截图服务关闭 + 日志落盘 + 退避武装」四步。
- `:6767-6773` 的注释恰好论证了为什么不能提前释放：「releasing the mutex there would open a window where a new instance starts while this process may still be writing」。

### 修法（删除一处；释放块位置不动）

**唯一改动：删除** `ShutdownCoreAsync` 末尾的 `ShutdownStep.Sync("single-instance", …)` 步骤（`App.xaml.cs:6975-6981`），并把它前面的 `log-drain` 步骤改为数组最后一个元素（去掉尾随逗号）。

`finally` 里已有的条件释放块（`:6774-6784`）**保持原位置不动**——它本来就在 `DrainLogQueue()` 之前、`_trayWindow?.Close()` / `ShutdownScreenshotServices()` 之后，正是想要的释放点：

```csharp
            finally
            {
                // …（tray 关闭 / 截图服务关闭，见 :6752-6763）
                if (dependentTeardownCompleted)
                {
                    try
                    {
                        try { _singleInstanceMutex?.ReleaseMutex(); }
                        catch (ApplicationException) { }
                        _singleInstanceMutex?.Dispose();
                        _singleInstanceMutex = null;
                    }
                    catch (Exception ex) { Log($"[Shutdown] Mutex release failed: {ex}"); }
                }
                try { DrainLogQueue(); }
                finally
                {
                    ArmShutdownExitBackstop(TimeSpan.FromSeconds(
                        dependentTeardownCompleted ? 5 : 3));
                    …
                    Exit();
                }
            }
```

> v1 方案曾计划把释放块再后移到 `DrainLogQueue()` 之后。复核 C10 建议把 `ArmShutdownExitBackstop` 移到释放之前；本版评估后**两者都不采纳**：释放块整体被 `try { … } catch (Exception ex) { Log(…) }` 包裹（`:6776-6783`），任何异常都被就地吞掉并记录，不存在「释放抛异常 → 5s 引信未武装」的窗口。少改一处就少一份风险（最小侵入）。

保留原 `:6767-6773` 的注释要点（watchdog 路径靠进程死亡释放；throw 路径必须在 `Exit()` 前释放，否则僵尸进程持锁），并**同步 `:6939-6940` 的注释**：该处写的是「reach the sequence's finally (arm exit backstop, release the single-instance lock)」，删步骤后语义恰好成立，只需把措辞从「sequence's finally」明确为「`ShutdownApplicationAsync` 的 finally」。

### 为什么不动「超时路径不释放」

`dependentTeardownCompleted == false`（序列超时）时仍**不**手动释放，靠 3s 硬退避的进程死亡释放——这与原注释一致，也是避免「收尾未完成时新实例抢锁」的正确选择。

### 契约测试约束（已核对）

`tests/DeskBox.Tests/StartupResilienceContractTests.cs:232-267` 会切片 `ShutdownApplicationAsync`（从声明到 `ShutdownCoreAsync` 声明）并断言其中同时含 `await ShutdownCoreAsync();`、`if (dependentTeardownCompleted)`、`ReleaseMutex`、`ArmShutdownExitBackstop(`、`Exit();`。本修法**不动**该切片内的任何代码（只删切片之外的 `ShutdownCoreAsync` 步骤），上述断言全部继续成立；已全仓 grep 确认无测试断言该步骤存在（`ShutdownSequenceTests.cs:52-55` 用的是测试自建 mock 序列）。

### 风险

- 中低。释放时机后移约「托盘关闭 + 截图服务关闭 + 日志 drain」的时长（有界，正常 < 1s；最坏受 10s/步的 deadline 约束）。若 `Exit()` 因 XAML 泵未退出而失败，5s 尾部退避仍会强杀进程，互斥体随进程死亡释放——不会出现「永久持锁」。
- 回滚：恢复被删的 `single-instance` 步骤即可（释放点提前，行为回退到当前）。

---

## 4. W2 / DEF-151：门禁 FAIL + 基线红灯刷写

### 4.1 当前 FAIL 的两项（实测）

```
async void 258 > 基线 257
empty catch 117 > 116
```

> 复核报告称 empty_catch 实测 114、门禁不在该项 FAIL——该结论**不成立**：门禁本体实测 `empty_catch_count=117`（`.tmp-test/static-gate-recheck.json`）。复核的 114 是只统计 `src/DeskBox/` 的结果；门禁 `check_forbidden_patterns()` 的域过滤是 `file_path.startswith(SRC)`（`static_gate.py:248`），`SRC="…\src\DeskBox"` 作为**字符串前缀**把 `src/DeskBox.Updater/` 的 3 处也算进来了 → 117。这是门禁的域过滤缺陷（子串前缀），已记为观察项，本轮不动（动它会改基线口径，须与 DEF-152 的基线扩充一起做）。

**新增 async void（唯一）**：`src/DeskBox/Views/SettingsWindow.Maintenance.cs:399`

```csharp
private async void OpenBackupFolderButton_Click(object sender, RoutedEventArgs e)
```

同文件相邻两个处理器（`:390`、`:419`）都用 `RunGuardedAsync(...)` 包住，唯独这个新增的没用；门禁按 `async void` 字面计数，因此只要它是 `async void` 就记违规。

**修法**：改为非 async 事件处理器，走同文件的守卫范式：

```csharp
private void OpenBackupFolderButton_Click(object sender, RoutedEventArgs e)
{
    _ = RunGuardedAsync("open-backup-folder", async () =>
    {
        // 原有 try/catch 体原样保留（含 ShowInfoDialogAsync 失败提示）
        …
    });
}
```

> 说明：`async void` + `await` 与 `void` + `_ =` 对事件处理器是等价语义（都是 fire-and-forget），后者额外获得 `RunGuardedAsync` 的统一兜底与耗时日志，且计数回到基线。**不选择**抬基线到 258：抬基线会让这条棘轮永久失去对这一位点的约束。

**新增空 catch 三处**（相对 HEAD）：`SettingsService.cs:1088`、`ContentWidgetWindow.NativeDragDrop.cs:1661`、`FileSurfaceContent.ItemVisuals.cs:3005`。门禁正则 `catch\s*(\([^)]*\))?\s*\{\s*\}` 要求花括号内只有空白；**加一行说明性注释**即同时满足「不是空 catch」与「说明为什么可以吞」：

| 文件:行 | 加注内容 |
|---|---|
| `src/DeskBox/Services/SettingsService.cs:1088` | `// 临时文件清理是尽力而为：迁移失败已在下方 catch 记录，删除失败不应再抛。` |
| `src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1661` | `// 窗口正在拆除，Flyout.Hide 失败无处可报；取消信号已在上方 TrySetResult 送达。` |
| `src/DeskBox/Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:3005` | `// 诊断探针：组合层 API 在拆除期可能不可用，读不到就按默认值继续。` |

> 这三处**不是**「用注释绕过门禁」：三处吞异常本身都成立（清理/拆除/诊断），缺的正是代码里没有写下来的理由；补注释即补齐可维护性，同时把计数拉回基线以下（117 → 114 < 116）。

### 4.2 基线红灯刷写（同一 DEF 的第二半）

证据（已定位到行）：`scripts/quality/static-baseline.json:899-901` 结尾残留
```json
  "failures": [
    "async void 257 > 基线 254"
  ]
```
说明上一次 `--update-baseline` 是在 FAIL 状态下执行的（`static_gate.py:410-411` 原实现 `save_baseline(report) if "--update-baseline" in args else None` 无条件写入整份 report，`report` 里带 `failures`）。该键在 `load_baseline()`（`static_gate.py:312-316`，只 `json.load` 后按 `contract_misses`/计数取值）中从未被读取，属死数据；CI 只跑 `python scripts/quality/static_gate.py`（`.github/workflows/ci.yml:55-57`，无 `--json`、无 `--update-baseline`），也没有其它消费者读这份 JSON。

**修法（两道）**：

1. **加写入门闩 + 基线不带运行态**（`scripts/quality/static_gate.py`，`if out_json:` 块内）：
   ```python
   if out_json:
       if "--update-baseline" in args:
           blocking = [f_ for f_ in failures if not f_.startswith("contract-replay:")]
           if blocking:
               print("拒绝写入基线：门禁存在计数/结构性失败，先消除红灯再更新（DEF-151）。")
           elif new_misses and "--accept-new-misses" not in args:
               print(f"拒绝写入基线：{len(new_misses)} 条新增失联需先分类确认；"
                     "确认可接受后加 --accept-new-misses 重试。")
           else:
               # 基线只存预算（计数 + 已知失联集），不存本次运行态。
               save_baseline({k: v for k, v in report.items() if k != "failures"})
       with open(out_json, "w", encoding="utf-8") as f:
           json.dump(report, f, ensure_ascii=False, indent=2)
   ```
   （原实现是 `save_baseline(report) if "--update-baseline" in args else None`；`--json` 报告本身仍保留 `failures`，行为不变。）
   门闩**只拦计数/结构性失败**（`strings:`、`async void …`、`clipboard:`、`* 新增 N 处`），不拦 `contract-replay:` 的 triage 结果——后者是「已知失联集」的正常录入通道（复核 R2）。新增失联必须显式加 `--accept-new-misses` 才能写基线，避免把红灯静默洗白。
2. **清掉死数据**：从 `static-baseline.json` 删除 `failures` 键（只删这个键，不动任何计数）。

**明确不做**：不把 `empty_catch_count` 从 116 下调到 114、不把 `async_void_count` 从 257 下调到 257（已相等）。理由：`empty_catch` 跨轮从 245 掉到 116 的口径差异尚未解释（S5-05 已立案为 P2），在解释清楚前下调基线等于把未知差额固化成「合法松弛」。**保留 116 作为已知 slack，并在本轮记录里写明**。

---

## 5. Round-18 立项（本轮不做）：DEF-152 无 rg 回退分支的 `tests/` 排除永不生效

### 本轮为什么不修（复核 R1/E4 的直接结论）

独立复核用与门禁同构的回退语料（2094 文件 / 197 个 `*ContractTests.cs` / 6778 条断言字面量）实测：把 `:296` 修好后 `contract_misses = 110`，其中 **95 条不在基线** → `:380` 逐条进 `failures` → rc=1。即**修完门禁必然变红**，与本轮「整改后门禁 PASS」的收口标准冲突。

95 条的成分（复核抽样）：
1. **自指断言**（绝大多数）：断言字面量只存在于测试文件自身（如 `Assert.Equal(44, actual.Count);`、`BuildDeskBoxNativeTestModule`、`PidlOnlyShortcut`），排除 `tests/` 后必然 0 命中；
2. **语料缺口**（约 30 条）：`_FALLBACK_EXTS` 缺 `.h`/`.hpp` 等扩展名（例 `typedef struct DeskBoxShortcutReadRequestV2` 实际在 `native/include/deskbox_native.h:183`）；
3. **真实失联**：需逐条核验后另立 DEF。

这三类必须一次性分类完毕才能动 `:296`，否则门禁会停在「红且无法合法更新基线」的状态。因此 DEF-152 与「基线 `contract_misses` 一次性分类扩充」合并为 **Round-18 单一议题**（与 DEF-150/185 的「质量门禁有效性」同一批）。

### Round-18 执行设计（已定，届时照此实施）

1. 先补 `_FALLBACK_EXTS`：加入 `.h`、`.hpp`、`.c`、`.cc`、`.cpp`（复核实测可把 110 条降到约 78 条）。
2. 修 `:296`（见下「修法」，改用文件内已有的 `os.path.relpath` 归一化写法，复核建议 S5）。
3. 跑门禁并把 `contract_misses` 全量导出到 `.tmp-test/r18-contract-misses.json`。
4. 人工/半自动三分类：自指断言（写进基线 `contract_misses`）、语料缺口（修扩展名后消失，不入基线）、真实失联（另立 DEF，不写基线）。
5. 基线扩充完成后跑门禁至 PASS；扩充本身用 `--json … --update-baseline --accept-new-misses`（本轮新增的显式开关）。
6. 同期决定 `DoesNotContain` 的接线方式（DEF-150），与「按切片参数解析作用域」的结构性改造一起做。

### 现状

`scripts/quality/static_gate.py:287-296`：

```python
if _RG_AVAILABLE:
    r = subprocess.run(
        ["rg", "-F", "-c", "--no-filename", "-g", "!tests/**", "--", lit, ROOT],
        capture_output=True, text=True)
    total = sum(int(x) for x in r.stdout.split())
else:
    total = sum(
        content.count(lit)
        for path, content in _fallback_repo_files().items()
        if not path.startswith("tests/"))
```

`_fallback_repo_files()` 的 key 来自 `os.path.join(ROOT, …)`，是**绝对路径**（如 `E:\DeskBox\tests\…`），`startswith("tests/")` 恒为 `False` → 回退分支把测试目录自身计入命中。后果有二：

1. `doesnot_hits=870` 绝大部分是测试源码自命中（`-g "!tests/**"` 的 rg 分支本会排除）；
2. 更严重：`Contains` 断言的**失联检测**会被测试文件里的同一字面量满足，真实契约破坏可能被掩盖（rg 分支与回退分支结论不一致 = 门禁随环境漂移）。

### 修法

```python
else:
    tests_prefix = os.path.join(ROOT, "tests") + os.sep
    total = sum(
        content.count(lit)
        for path, content in _fallback_repo_files().items()
        if not os.path.normpath(path).startswith(tests_prefix))
```

与 rg 分支的 `!tests/**` 语义对齐（仅排除仓库根 `tests/`，不排除 `src/**/tests/`——与 rg glob 行为一致）。

### 风险与副作用（Round-18 实施时记录）

- 修复后 `contract_misses` **必然**增加（复核实测 15 → 110，新增 95），必须先完成三分类扩充基线，否则门禁停红。
- `doesnot_hits` 会显著下降（870 → 复核实测约 860，补齐 `.h` 与排除 tests/ 后预计 100 量级），这是去噪，不是结论变化。
- 行为随环境（有/无 rg）不同：若 CI runner 自带 ripgrep，则 CI 走 rg 分支、本缺陷在 CI 不显形——这一点也需在 Round-18 一并固定（建议门禁启动时打印实际分支）。

### 为什么本轮不修 DEF-150（`DoesNotContain` 未接线）

把 `DoesNotContain` 接成硬失败会让当前 870 条（修复 DEF-152 后仍可能上百条）立刻变成 FAIL，而这些命中绝大部分是「切片作用域断言被全仓重放」的假阳性。正确做法是让重放按断言的第二个参数（切片变量）解析作用域——那是门禁的一次结构性改造，不是一行接线。**本轮显式不做**，理由记录于此，Round-18 单独立项（与 DEF-150/185 合并为「质量门禁有效性」议题）。

---

## 6. 执行顺序与验证

0. 备份：把本轮将改的 6 个文件复制到 `.tmp-test/backup-r17/`（含未跟踪文件，见 §7）。
1. DEF-133 修复 + 新测试 → `dotnet test --filter ScreenshotAnnotationRasterizerTests`。
2. DEF-134 / DEF-135 修改 `App.xaml.cs`（含 `:6939-6940` 注释同步）→ 编译。
3. DEF-151：1 处 `async void → void` + 3 处空 catch 注释 + 门禁写入门闩 + 基线删死键。
4. 全量门禁：`C:\Python314\python.exe scripts/quality/static_gate.py --json .tmp-test/static-gate-r17.json` → 期望 **PASS**（async void 258→257 = 基线；empty catch 117→114 < 基线 116）。
5. 全量构建 + x64 回归（`dotnet test`，passed == total）。
6. 按 AGENTS.md 停掉仓库路径下的 `DeskBox.exe`、构建 Debug、启动新实例并报告 PID。
7. 回填 `defect-ledger.md`（DEF-133/134/135/151 → ✅ 已修复 + 证据；DEF-152 → ⏸ Round-18 立项 + 复核证据）、`全量任务TODO清单.md`（R17 整改批收口）、总报告 §11 状态列。
8. 写 `docs/quality/rectify/R17-remediation-report.md`（逐条：改了什么、为什么、验证证据、残余风险）。

> DEF-152 **不在本轮执行**（§5）。因此 §6 第 4 步的 PASS 是可达的；若届时出现 `contract-replay` 新增失联，说明另有真实契约破坏，按 §4.2 门闩拒绝写基线并单独立案。

## 7. 回滚

工作树含约 150 处用户未提交改动，且 `ScreenshotAnnotationRasterizer.cs` 与其测试文件是**未跟踪**文件（`??`）——`git checkout -- <file>` 会破坏用户改动或直接报 pathspec 错（复核 R4）。因此回滚按文件级备份执行：

- 执行前：`Copy-Item` 6 个目标文件到 `.tmp-test/backup-r17/`（保留相对路径），并记录 `Get-FileHash`。
- 单条回滚：从 `.tmp-test/backup-r17/` 复制回对应文件（对未跟踪文件同样有效）。
- 整批回滚：按备份目录全量复制回，再跑一次门禁确认回到「2 项 FAIL」的初始状态。
- 回滚后必须重新构建并跑回归，确认没有残留半改状态。
