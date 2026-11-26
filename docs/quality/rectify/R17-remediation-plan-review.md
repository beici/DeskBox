# R17 整改方案独立复核报告

- 复核对象：`docs/quality/rectify/R17-remediation-plan.md`（361 行，DEF-133/134/135/151/152）
- 对照台账：`docs/quality/defect-ledger.md` round-17 一节
- 复核方式：**只读**。逐条读源码/测试/门禁脚本/基线，用 pwsh 复刻门禁的计数与契约重放语义（未运行 `static_gate.py` 本身），未运行 `dotnet build` / `dotnet test`，未修改任何文件。
- 环境事实：`rg` 未安装（`Get-Command rg` → NOT FOUND），本机门禁走 `static_gate.py:40,100-103` 的纯 Python 回退分支；`C:\Python314\python.exe` 存在。HEAD = `61213206`。

---

## 1. 结论

**NO-GO。**

方案的 A 项（DEF-133）修法与回归测试**正确且可直接执行**；B、C 两项修法**正确**（C 有一处顺序可优化）；D、E 两项的**代码修法方向正确，但方案对「修完之后门禁会怎样」的判断与实测不符**，且 D 新增的写入门闩与 E 的修复互相锁死，方案 §6 第 5 步「期望 PASS」不可能达成。回滚章节对当前工作树状态的描述也是错的。

阻塞项（必须改完才能执行）：

| 编号 | 标题 |
|---|---|
| **R1** | DEF-152 修完门禁**必然变红**（实测 95 条新增 `contract-replay` 失败），与 §6 第 5 步「期望 PASS」自相矛盾 |
| **R2** | 新增的 `--update-baseline` 门闩把唯一合法出口也封死：R1 的红灯会让基线永远无法更新（互锁） |
| **R3** | §4.1 的「empty catch 117 > 116」不可复现（实测 **114**），「两条红灯」的前提错误 |
| **R4** | §7 回滚指令会破坏用户已有未提交改动，且对两个**未跟踪**文件 `git checkout --` 直接失败 |
| **R5** | 三处空 catch 的注释**未指定放置位置**；按最自然写法 `catch { // … }` 会把右花括号注释掉，编译失败 |

可直接采纳、无需返工的部分：A 全项；B 全项（但严重性叙述建议按 S8 修正）；C 的删除点与移动点；D 的 `async void → void` 与三处注释意图；E 的等价性论证。

---

## 2. 逐项核对表

### A. DEF-133 文本覆盖度（`src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`）

| # | 方案断言 | 我读到的代码证据 | 是否成立 |
|---|---|---|---|
| A1 | 根因是 `coverage[i] = green > blue ? green : blue` | `ScreenshotAnnotationRasterizer.cs:1249-1251`；全文件 grep `buffer[offset|coverage[i]` 仅此一处覆盖度计算 | ✅ |
| A2 | 哨兵/文字在 B 通道都是 0xFF，`max` 恒 255 | `:1132 SentinelColorRef = 0x00FF00FF`、`:1133 TextColorRef = 0x00FFFFFF`、`:1231 SetBkColor(Sentinel)`、`:1232 SetTextColor(White)`、`:1219-1226` 哨兵按 BGRA 写 B=0xFF/G=0x00/R=0xFF、`:1313-1325` `CreateTopDown32Bpp`（BitCount=32, Compression=0 即 BI_RGB, Height=-h） | ✅ |
| A3 | 只有绿通道是 `255 * coverage`，`coverage[i] = green` 是唯一正确修法 | 同上：R≡0xFF、B≡0xFF、G∈[0,255]；DIB 的 A 通道 GDI 不写（`:1117-1118` 注释亦如此），而代码只读 G/B，故 A 无关。`SetBkMode(OPAQUE)` 保证非墨迹像素精确等于哨兵 → G=0 | ✅ 唯一正确通道 |
| A4 | 类注释 `:1121-1123` 需改 | `:1121-1123` 原文「the **green (and blue)** channel is exactly `255 * coverage` - red and blue are 255 in both colours, so only green carries the signal」——同一句内自相矛盾 | ✅ |
| A5 | 缺陷存在时整个 DIB 矩形被刷成标注色 | `DrawText :936-986` 对 `coverage` 全数组逐像素 `BlendPixel(..., alpha/255.0, 1)`；coverage≡255 → alpha=1.0 → `BlendPixel :357-392` 直接写 color（黑）并把 A 置 0xFF；DIB 尺寸 = `extent + 2*Padding(:1130)=2`，故矩形含 2px 内边距 | ✅ |
| A6 | 新测试在**缺陷代码**上必然失败 | 测试 `:74-85`：白底帧 + 黑 "HH" → 缺陷下紧包围盒内 R=0 → `whiteInside == 0` → `:84 Assert.True(whiteInside > 0)` 必失败 | ✅ |
| A7 | 新测试在**修好代码**上必然通过 | 修好后 R=G=B=255*(1-coverage)：`coverage<0.5` 处判白、`>0.5` 处判黑；18px "HH" 笔画覆盖率约 25–35% → `darkInside*2 < area`（阈值 50%）与 `whiteInside>0` 均有余量；DIB≈30×22 完全落在 120×60 帧内 | ✅ |
| A8 | 测试不依赖字体度量 | 只断言拓扑（有无白像素 / 覆盖率是否过半），不断言绝对宽度；`right-left<100` 在 120 宽帧上恒真（缺陷时框宽≈30 也 <100）→ **该断言是无效断言**，但无害 | ✅（有冗余） |
| A9 | 标题「替换现有 1×1 无效断言」 | 正文 `:56-104` 只有**新增**；现有 `Render_OnAOnePixelFrame_StaysInBoundsForEveryTool :219-224` 保留。且该旧断言在修好/未修两种代码下都通过（帧像素落在 DIB 内边距，coverage=0 不绘制，仍为白 A=255） | ❌ 文案与内容不一致（不阻塞） |
| A10 | 风险「GDI 可能把绿通道写满导致仍接近实心」 | `AntialiasedQuality=4`(ANTIALIASED_QUALITY) 是灰度抗锯齿，逐像素 `fg*α+bg*(1-α)`，G 不会全域饱和；OPAQUE 背景保证单元内非墨迹像素 = 哨兵。真实剩余风险仅「gamma 使边缘非线性」，不影响本测试 | ✅ 风险叙述成立 |

**A 的附加结论**：`CreateText` 未 `AddPoint`（`tests/DeskBox.Tests/ScreenshotAnnotationRasterizerTests.cs:288-294`），FirstPoint=(0,0) → `DrawText` 的 origin=(-2,-2)，DIB 左/上各 2px 被裁。对断言无影响（包围盒仍取实际墨迹），但方案未提到这一点；若日后有人给 `CreateText` 补 point，测试仍然通过（只是裁切消失）。

### B. DEF-134 退出前置段移入 try（`src/DeskBox/App.xaml.cs`）

| # | 方案断言 | 证据 | 是否成立 |
|---|---|---|---|
| B1 | `MarkCleanExit()` 与 `ArmShutdownExitBackstop(150s)` 在 `try` 之外 | `:6726` 与 `:6736`，`try` 在 `:6738` | ✅ |
| B2 | 移入 `try` 后 catch/finally 仍覆盖所有路径 | `catch (Exception ex) { Log(...) }` `:6742-6745`；`finally :6746` 无条件执行 → 托盘关闭 `:6752-6763`、日志 drain `:6785`、武装 `:6798`、Store 分支 `:6800-6818`、`Exit()` `:6819` 全部仍在 | ✅ |
| B3 | 若 150s 引信自己抛异常，finally 的 5s/3s 仍能武装 | `:6798-6799` 位于 `try{DrainLogQueue()} finally{…}` 的最外层 finally 内，与外层 try 的 catch 无关 | ✅ |
| B4 | 不存在「移入后反而更糟」的路径 | 唯一语义变化：`MarkCleanExit` 抛出时 catch 会打 `"[Shutdown] Teardown failed"`（措辞略偏，无害）；`dependentTeardownCompleted` 仍为初始 `true`（`:6737`），Store 重启分支行为与今天完全同形（今天 arm150 抛出时同样不会执行 core） | ✅ |
| B5 | 定级 P1（退出功能完全失效） | `StartupSessionLedger.TryWrite :155-167` 内 `catch (Exception ex)` 全吞（含 OOM），故 `MarkCleanExit` 现实抛出面≈0；`new Thread` 的 OOM 面仍在。方案 `:136` **自己已写明**这一点 | ✅ 诚实，但 P1 定级偏保守（不阻塞） |

### C. DEF-135 互斥体释放点后移（`src/DeskBox/App.xaml.cs`）

| # | 方案断言 | 证据 | 是否成立 |
|---|---|---|---|
| C1 | `ShutdownCoreAsync` 末步无条件释放 | `:6975-6981`，且它是 `RunAsync(...)` 的最后一个实参 | ✅ |
| C2 | finally 里 `:6774-6784` 的条件释放退化为 no-op | 该块在 `if (dependentTeardownCompleted)` 内先 `ReleaseMutex` 再 `Dispose` 再置 null；步骤已置 null → `?.` 全空转 | ✅ |
| C3 | 删除后释放点唯一 | 全仓 `ShutdownCoreAsync` **唯一调用点** `:6740`；`ReleaseMutex` 全仓仅 `:6778`、`:6977` 两处 → 删 `:6975-6981` 后只剩 finally | ✅ 无第二条入口 |
| C4 | 移动后语法合法 | 片段 `:185-207` 花括号配平；`try { DrainLogQueue(); } finally { … }` 合法；缩进（方法体 8 / finally 体 12）与现文件一致，**无需调整** | ✅ |
| C5 | 契约测试仍成立 | `StartupResilienceContractTests.cs:232` 切片 `[ShutdownApplicationAsync, ShutdownCoreAsync)` **不含** `:6975-6981`；切片内断言：`:233 await ShutdownCoreAsync();`、`:234 finally`、`:235 Exit();`、`:244 Dependent teardown skipped`、`:245 ArmShutdownExitBackstop(`、`:266 if (dependentTeardownCompleted)`、`:267 ReleaseMutex` —— 全部仍落在切片内 | ✅ |
| C6 | 无测试断言该步骤存在 | `ShutdownSequenceTests.cs:52,55` 是**测试自建 mock 序列**（`ShutdownStep.Sync("single-instance", …)`），不引用生产 `ShutdownCoreAsync` | ✅ |
| C7 | 超时路径（返回 false）仍不释放 | 释放块受 `dependentTeardownCompleted` 守卫，`ShutdownSequence.ExecuteAsync` 超时分支 `TrySetResult(false)` | ✅ 保持原语义 |
| C8 | `ShutdownCoreAsync` 抛异常时 `dependentTeardownCompleted` 仍为 true → 释放仍执行 | `:6737 bool dependentTeardownCompleted = true;`，只在 `:6740` 成功返回时被赋值；`catch :6742` 不改它 → 抛异常路径**仍会释放**（这正是「throw 路径必须在 Exit 前释放」所需） | ✅ |
| C9 | 无遗漏释放路径 | 逐条核：① core 抛异常 → C8 释放；② 序列超时 → 不释放，3s 硬退避 + 进程死亡由内核释放（`:6798` 用 3s）；③ `DrainLogQueue` 抛异常 → 内层 finally 仍跑释放；④ `Exit()` 抛异常 → 释放已在前；⑤ Store 分支 `AppInstance.Restart` 成功即终止本进程 → 释放已在前；⑥ `_trayWindow?.Close()` 抛异常 → 内层 catch `:6764` 吞掉，finally 继续 | ✅ |
| C10 | 片段顺序（释放 → 武装 5s）| 若释放块抛异常（理论上仅 OOM，因整块被 `try/catch` 包裹），`ArmShutdownExitBackstop` 会被跳过 → 只剩 150s 引信。把武装放在释放**之前**可零代价消除该窗口 | ⚠️ 建议（S3） |

### D. DEF-151 门禁止血

| # | 方案断言 | 证据 | 是否成立 |
|---|---|---|---|
| D1 | `OpenBackupFolderButton_Click` 是 `async void` | `Views/SettingsWindow.Maintenance.cs:399` `private async void OpenBackupFolderButton_Click(...)`；方法体 `:401-417` 为 try/catch（catch 内 `App.Log` + `await ShowInfoDialogAsync`） | ✅ |
| D2 | 改成 `private void` + `_ = RunGuardedAsync(...)` 与真实签名匹配 | `Views/SettingsWindow.DataTools.cs:26` `private static async Task RunGuardedAsync(string operationName, Func<Task> action)`；`async () => {…}` 推断为 `Func<Task>`；同 partial 类可直接调用；`static` 方法接受捕获 `this` 的 lambda 合法 | ✅ |
| D3 | 「原 try/catch 体原样保留」与兜底重复/冲突 | 不冲突：内层 catch 处理预期失败并弹窗（不 rethrow），外层 catch 只在 `ShowInfoDialogAsync` 自身抛出时记日志——正是「止血」所需的兜底；且 `RunGuardedAsync` 无 UI 反馈、无耗时日志，不会重复提示 | ✅ |
| D4 | 三处空 catch 存在且注释理由成立 | `Services/SettingsService.cs:1088`（finally 内清理临时文件，`catch (IOException)`，外层 `:1093` 另有记录）；`Views/ContentWidgetWindow.NativeDragDrop.cs:1661`（window-Closed 回调内 `try{menu.Hide();}catch{}`，`completion.TrySetResult(Cancel)` 在其前 `:1656`）；`Controls/WidgetContents/FileSurfaceContent.ItemVisuals.cs:3005`（裸 catch） | ✅ |
| D5 | 「实测 async void 258 > 257」 | 复刻 `check_async_void :181-185`（按行）→ **258** | ✅ |
| D6 | 「实测 empty catch 117 > 116」 | 复刻 `check_forbidden_patterns :246-254`（`re.S` 逐匹配）→ **114**，且 114 < 116 ⇒ 门禁当前**不**在 empty_catch 上 FAIL | ❌ 不成立（R3） |
| D7 | 加注释能让 `catch\s*(\([^)]*\))?\s*\{\s*\}` 不再匹配 | 正则要求 `{` 与 `}` 之间只有空白；块内任何非空白字符（含注释）都会打断匹配 | ✅（但放置位置未指定 → R5） |
| D8 | 门闩不改变 `--json` / `--update-baseline` 契约 | 现实现 `:410-414` 的 `json.dump` 在 `if out_json:` 内，方案保留；但注意 **`--update-baseline` 单独使用时本来就不生效**（`save_baseline` 也在 `if out_json:` 内），方案未说明这一既有耦合 | ⚠️ 建议（S4） |
| D9 | 门闩不破坏「FAIL 时仍写报告」的既有用法 | CI 只跑 `python scripts/quality/static_gate.py`（`.github/workflows/ci.yml:57`，无 `--json`、无 `--update-baseline`）；全仓 `.ps1` 无任何 `static_gate` 调用；`--update-baseline` 的代码位点仅 `static_gate.py:411` | ✅ 无既有用法被破坏 |
| D10 | 基线残留 `failures` 键，且是死数据 | `static-baseline.json:899-901` 实存 `"failures": ["async void 257 > 基线 254"]`；`load_baseline()` 的消费者只有 `.get("async_void_count"/"sync_wait_count"/"empty_catch_count"/"reflection_count"/"contract_misses")` → `failures` 从不被读 | ✅ |
| D11 | 「不下调 empty_catch 基线」的理由 | 口径差异未解释前保留 slack 是保守且正确的选择；实测 114 ≤ 116，不下调不会造成红灯 | ✅ |
| D12 | 门闩「failures 非空则拒绝写基线」 | 与 E 的必然红灯组合后，基线再也无法被合法更新（详见 R2） | ❌ 范围过宽（R2） |

### E. DEF-152 回退分支 `tests/` 排除

| # | 方案断言 | 证据 | 是否成立 |
|---|---|---|---|
| E1 | `path.startswith("tests/")` 恒为 False | `:88-94` key = `os.path.join(dirpath, fn)`（`os.walk(ROOT)` 起点，**绝对路径**）；`:296` 直接比较 | ✅ |
| E2 | 修复后与 `-g "!tests/**"` 等价 | `os.path.join(ROOT,"tests")+os.sep` 与 walk 输出同源（同大小写、同为 `\` 分隔、`ROOT` 来自 `abspath` 已规范）→ 前缀比较成立；两者都只排除仓库根 `tests/`，都不排除 `src/**/tests/` | ✅ 等价 |
| E3 | 更稳妥写法 | 文件内 `:275` 已有现成归一化 `os.path.relpath(cf, ROOT).replace(os.sep, "/")`，复用它做 `rel.startswith("tests/")` 与 `:301` 的 miss 键同构，且对大小写/分隔符/`ROOT` 尾分隔符免疫 | ⚠️ 建议（S5） |
| E4 | 「修复后 contract_misses 可能增加」 | 实为**必然增加**：复刻回退语料（2094 文件 / 197 个契约文件 / 6778 条字面量）并排除 `tests/` 后 **misses=110，其中 95 条不在基线** → `new_misses` 非空 → `:380` 逐条 append → rc=1。保真性自检：基线 15 条 miss 在模拟中 15/15 复现 | ❌ 低估（R1） |
| E5 | 「doesnot_hits 870 → 预计 100 量级」 | 当前坏过滤下复刻得 **860**（基线 870，差 10 可由语料/树状态差异解释）→ 方向成立；修复后具体值待证 | ✅ 方向成立 |
| E6 | 其它调用 `_fallback_repo_files()` 不受影响 | 全文件仅两处：`:248`（empty_catch，随后按 `file_path.startswith(SRC)` 过滤，与 tests/ 无关）、`:295`（本次修复点）；缓存 `_REPO_FILE_CACHE` 只是复用 | ✅ |
| E7 | 「计数域依赖外部 rg（CI 不装）」 | `ci.yml:55-57` 只跑裸脚本，**无 rg 安装步骤**；但 GitHub `windows-latest` 镜像自带 ripgrep 的可能性未排除 → 若自带，CI 走 rg 分支，DEF-152 在 CI **不显形**，只在无 rg 的机器上显形 | ⚠️ 待证 |

---

## 3. 必须修改项（阻塞）

### R1 — DEF-152 修完后门禁必然变红，与 §6 第 5 步「期望 PASS」矛盾

**问题**：方案把 DEF-152 描述为「风险：`contract_misses` 可能增加」，并把 §6 第 5 步写成「跑全量门禁 → 期望 **PASS**」。按实测，这两件事不能同时成立。

**证据**：
- `static_gate.py:296` 修好后，回退分支真正开始排除 `tests/`。
- 复刻回退语料（`_fallback_repo_files()` 的扩展名白名单 + 跳过 `bin/obj/artifacts/.artifacts/node_modules/target/packages` 与 `.` 开头目录）共 2094 文件、197 个 `*ContractTests.cs`、6778 条断言字面量（Contains 5852 / DoesNotContain 926）。
- 排除 `tests/` 后：`misses = 110`，基线只有 15 条 → `new_misses = 95`（`static_gate.py:301,306-308`）→ `:380` 逐条进 `failures` → `:389-396` rc=1 → **FAIL**。
- 保真性自检：同一次模拟中基线的 15 条 miss **15/15 仍然失联**，说明复刻与门禁同构（同一 `content.count(lit) > 0` 语义、同一语料）。
- 95 条的成分（抽样）：`Assert.Equal(44, actual.Count);`、`Assert.Equal(105, actual.Values.Sum());`、`Write_AllFieldsAndNegativeIconIndexMatchCSharpOracle`、`PidlOnlyShortcut`、`BuildDeskBoxNativeTestModule` —— 绝大多数是**断言字面量只存在于测试文件自身**（自指断言），排除 tests/ 后必然 0 命中；另有约 30 条是回退语料缺 `.h` 等扩展名造成的假失联（例：`typedef struct DeskBoxShortcutReadRequestV2` 实际在 `native/include/deskbox_native.h:183`，`.h` 不在 `_FALLBACK_EXTS`）。

**具体改法**（三选一，需在方案里写死）：
1. **首选**：把 DEF-152 与「基线一次性扩充」拆成两步——先修 `:296`，跑一次门禁把 110 条全部导出，人工分三类（自指断言 / 语料缺口 / 真实失联），把前两类写入 `static-baseline.json` 的 `contract_misses`（这就是该键的用途，见 `:261` docstring「基线豁免历史项」），第三类另立 DEF；然后把 §6 第 5 步的期望改成「跑完记录实际 `contract_misses` 数字，PASS 以基线扩充完成为前提」。
2. 或本轮**只修 `:296` 不要求 PASS**，把门禁红作为已知状态记录进 ledger，Round-18 处理（但这样 R2 的门闩必须同时放宽，否则基线无法更新）。
3. 或本轮**不做 DEF-152**，先把 `.h` 等扩展名缺口（DEF-185 范畴）与自指断言治理做完再一起上。

无论选哪条，方案都必须删掉「期望 PASS」这句无根据的验收标准。

### R2 — 写入门闩与 R1 互锁，把唯一合法出口封死

**问题**：门闩写成「`failures` 非空则拒绝写基线」。R1 之后 `failures` 恰好非空（95 条 contract-replay），于是 `--update-baseline` 被拒绝 → 无法把已人工复核的 95 条写入基线 → 门禁**永久红**，且无任何合法手段恢复绿灯（除非回滚 DEF-152）。

**证据**：方案 `:280-291` 的 `if failures: print(拒绝)` + `static_gate.py:410-414` 的插入点；`failures` 的 append 点包括 `:380`（contract-replay 新增失联），与计数类失败（`:350` async void、`:373` 禁止模式）混在同一个列表里。

**具体改法**：门闩只拦「**计数类**」失败（`async void` / `empty catch` / `sync wait` / `reflection` / `clipboard`），不拦 `contract-replay` 的 triage 结果；例如把 `report` 拆成 `count_failures` 与 `contract_failures`，门闩判 `count_failures`。或保留单一 `failures`，但改为「本次运行前基线已带 `failures` 则拒绝」（即只防「红着写基线」的历史事故，不防「triage 后主动接受新失联」）。二者都比现方案安全。

### R3 — §4.1 的「empty catch 117 > 116」不可复现

**问题**：方案 `:266` 写「117 → 114 < 116」，`:245-254` 的「实测」表格把它列为第二条红灯。实测当前值就是 **114**，门禁在 empty_catch 上**本来就不 FAIL**。

**证据**：`check_forbidden_patterns :246-254` 用 `re.compile(r"catch\s*(\([^)]*\))?\s*\{\s*\}", re.S).finditer` 逐匹配计数；对 `src/DeskBox` 全部 .cs（923 个）复刻得 **114** 条，非 .cs 文件（.xaml/.json/.csproj/.props/.ps1/.md）内该模式 0 条。基线 `empty_catch_count = 116`。

**具体改法**：把 §4.1 改成「唯一红灯是 `async void 258 > 257`；`empty_catch` 当前 114，已在基线 116 之下（slack 2）」。三处注释仍值得做（它们是文档补全，不是刷分），但不要声称它们在修红灯；同时删掉「117 → 114」的推导，改为「114 → 111（补注释后）」。台账里同样写着 117，需一并订正。

### R4 — §7 回滚指令会破坏用户已有改动

**问题**：方案称「工作树内这些文件本轮改动均为本方案引入，用户已有改动集中在其它文件」，并让回滚用 `git checkout -- <file>`。事实相反。

**证据**（`git status --porcelain`，HEAD=`61213206`）：
- `src/DeskBox/App.xaml.cs`、`Views/SettingsWindow.Maintenance.cs`、`Views/SettingsWindow.DataTools.cs`、`scripts/quality/static_gate.py`、`scripts/quality/static-baseline.json` 均为 **`M`**，且同一工作树里另有约 150 个未提交的 `M`/`D` 文件（含 `docs/`、`.github/`、大量源码）。
- `src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs` 与 `tests/DeskBox.Tests/ScreenshotAnnotationRasterizerTests.cs` 是 **`??`（未跟踪）** → `git checkout -- <path>` 对它们直接报 `pathspec did not match`。

**具体改法**：把 §7 改成「改动前对 5 个目标文件做 `git diff -- <files> > .tmp-test/r17-before.patch`（未跟踪文件另存副本）；回滚用 `git apply -R` 或 `Copy-Item` 还原副本；**禁止**对整仓 `git checkout -- .` / `git stash`」。整批回滚若仍用 `git stash`，必须带路径限定 `git stash push -- <5 files>`。

### R5 — 三处空 catch 的注释放置位置未指定（可能导致编译失败）

**问题**：方案只给了注释文本（`:260-264`），没说放在哪。三处都是**单行** `catch { }` / `catch (IOException) { }`。若按最自然的字面写法 `catch { // 注释 }`，`//` 会把右花括号一并注释掉 → 编译错误；若把注释放在 `catch` 上方，正则仍匹配 → 计数不减（114 不变，虽仍 < 116 不致红灯，但方案的意图落空）。

**证据**：`SettingsService.cs:1088`、`ContentWidgetWindow.NativeDragDrop.cs:1661`、`FileSurfaceContent.ItemVisuals.cs:3005` 均为单行空块；`static_gate.py:247` 的正则要求花括号之间只有 `\s*`。

**具体改法**：明确写成多行形式并在块内注释：
```csharp
catch (IOException)
{
    // 诊断/清理失败无处可报：临时文件清理是尽力而为，外层已有记录。
}
```
并在方案里加一句「注释必须在花括号**内**，单行块需先展开为多行」。

---

## 4. 建议修改项（不阻塞）

- **S1（A9）**：§1 小标题「替换现有 1×1 无效断言」与正文（只新增）不一致。要么改成「新增 1 例（现有 1×1 用例对字形零验证，保留作为越界回归）」，要么顺手把 `:219-224` 的注释补一句「此用例不校验字形，字形覆盖度由新用例负责」。
- **S2（A8）**：`right - left < 100` 是恒真断言（缺陷时框宽≈30、修好后≈26，帧宽 120）。建议改成 `right - left < 60 && bottom - top < 40`，或直接删掉，避免读者误以为它验了什么。
- **S3（C10）**：把 `ArmShutdownExitBackstop(TimeSpan.FromSeconds(dependentTeardownCompleted ? 5 : 3));` 放到释放块**之前**。释放块本身被 `try/catch` 包住（仅 OOM 可逃），但「先武装引信再释放」零成本，且让「释放路径抛异常」时仍有 5s 兜底。
- **S4（D8）**：方案应写明 `--update-baseline` **只在同时传 `--json` 时生效**（`save_baseline` 位于 `if out_json:` 内，`:410-414`），否则运维会以为「跑了但没写」。顺带建议把 `save_baseline` 提到 `if out_json:` 之外，或至少在该分支里 `print` 一行「baseline written」。
- **S5（E3）**：回退分支用 `:275` 已有的归一化写法更稳：`rel = os.path.relpath(path, ROOT).replace(os.sep, "/"); if not rel.startswith("tests/")`。与 `:301` 的 miss 键同构，且对 `ROOT` 尾分隔符/大小写/分隔符混用免疫。
- **S6（D 的语义）**：`RunGuardedAsync` 只记 `ex.Message`（`SettingsWindow.DataTools.cs:26-32`），不记堆栈也不带耗时。既然本项是「门禁止血」，建议顺手把 `operationName` 与耗时一起记（一行 `Stopwatch`），否则下次排查仍要靠猜。
- **S7（E7）**：门禁应在开头 `print` 一行后端信息（`rg` 可用/回退 + 语料文件数）。当前 `_RG_AVAILABLE` 完全静默，导致「同一 commit 在两台机器上结论不同」无法从日志判断——这正是 DEF-152 的根因类别。加上这一行，本条的后续验证成本从「读脚本」降到「看一行日志」。
- **S8（B5）**：方案 `:136` 已诚实写明「现实抛出面只剩 `new Thread` 的 OOM」，建议把 DEF-134 的定级说明从「P1」改成「P1（契约级；现实触发面窄）」，避免后续读者误判优先级。

---

## 5. 方案遗漏（该做但没做）

- **M1（DEF-135 注释同步）**：`App.xaml.cs:6939-6940`（注释块 `:6935-6943`）写着「reach the sequence's finally (arm exit backstop, **release the single-instance lock**)」。释放点移出 `ShutdownCoreAsync` 后这句话就错了，必须同步改；方案只提了改 `:6767-6773` 的注释，漏了 `:6940`。
- **M2（架构文档同步）**：`docs/architecture/architecture-optimization-progress-20260922.md:527` 与 `:1866` 明确描述「正常路径由 `single-instance` 步执行并置空，null 传播防止双重释放」。改完即失效，方案未列入回填清单。
- **M3（测试与实现漂移）**：`tests/DeskBox.Tests/ShutdownSequenceTests.cs:52,55` 的 mock 序列仍以 `single-instance` 收尾并断言 `["settings-flush","single-instance"]`。它测的是 `ShutdownSequence` 机制（本身仍正确），但序列形状与生产脱钩后，正是 round-17 总报告 `:213` 批评的「测试与实现同源失明」的反面。建议把 mock 末步改成 `log-drain`，或加注释声明「此序列是机制夹具，不镜像生产」。
- **M4（DEF-152 的语料对齐）**：方案只对齐「排除 `tests/`」，未对齐语料本身——`_fallback_exts` 缺 `.h/.hpp/.c/.cpp/.inc/.xml/.manifest/.rc` 等（`:78-79`，基础集 `_FALLBACK_EXTS` 见 `:44`），且 `:83-84` 会剪掉 `.` 开头目录（`.github/`、`.githooks/`）而 rg 不剪。实测把语料补齐后 misses 从 110 降到 78（新增失联从 95 降到 65），即**约 30 条是纯语料缺口造成的假失联**。方案应至少记录这一差额，否则 triage 会把假失联当真实契约破坏处理。
- **M5（§6 第 5 步的目录）**：`.tmp-test/static-gate-r17.json` 的父目录若不存在，`json.dump` 会 `FileNotFoundError`（`:412-414` 无 `makedirs`）。执行步骤应先 `New-Item -ItemType Directory -Force .tmp-test`。
- **M6（DEF-133 的端到端验证）**：只有单元测试，没有「导出截图确实不再出现实心色块」的验证步骤。§6 第 7 步会启动 Debug 实例，建议加一条手工验证（截屏 → 加文字 → 保存/复制），成本一分钟，能覆盖单元测试到 `ScreenshotAnnotationLayer` 之间的接线。

---

## 6. 复核命令（实际执行，全部只读）

| 命令 | 用途 |
|---|---|
| `read docs/quality/rectify/R17-remediation-plan.md`（`:1-361` 分段读全） | 方案全文 |
| `grep "round-17"` + `read docs/quality/defect-ledger.md:519-606` | 台账本节 |
| `read src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs`（`:1108-1131`、`:1143-1290`、`:936-986`、`:357-392`、`:1313-1325`、`:1219-1226`） | A 源码 |
| `grep "buffer\[offset\|coverage\[i\]\|SentinelColorRef\|TextColorRef" src/DeskBox/Controls/ScreenshotAnnotationRasterizer.cs` | 确认覆盖度计算唯一 |
| `read tests/DeskBox.Tests/ScreenshotAnnotationRasterizerTests.cs`（`:172-245`、`:246-330`） | A 测试与 helper |
| `grep "NonWhiteBounds\|darkInside\|whiteInside" tests/` | 确认 helper 不存在、需新增 |
| `read src/DeskBox/App.xaml.cs`（`:6670-6830`、`:6930-7000`、`:332-335`、`:109`） | B/C 源码 |
| `read src/DeskBox/Services/ShutdownSequence.cs` | 步骤异常/超时语义 |
| `read tests/DeskBox.Tests/StartupResilienceContractTests.cs:219-268` | 契约切片范围 |
| `grep "ShutdownCoreAsync\|single-instance\|_singleInstanceMutex"`（全仓，83 命中） | 释放路径与测试覆盖 |
| `read src/DeskBox/Views/SettingsWindow.Maintenance.cs:378-425` + `read src/DeskBox/Views/SettingsWindow.DataTools.cs:20-40` | D 的 handler 与 `RunGuardedAsync` 真实签名 |
| `read src/DeskBox/Services/SettingsService.cs:1074-1095`、`read src/DeskBox/Views/ContentWidgetWindow.NativeDragDrop.cs:1650-1670` | D 的两处空 catch 实证 |
| `read scripts/quality/static_gate.py`（`:20-115`、`:181-256`、`:259-321`、`:324-419`） | D/E 门禁实现 |
| `grep "_fallback_repo_files\|_REPO_FILE_CACHE" scripts/quality/static_gate.py` | 确认仅 2 个消费者 |
| `read scripts/quality/static-baseline.json`（`:1-40`、`:890-902`）+ `ConvertFrom-Json` 键集检查 | 基线内容与 `failures` 死键 |
| `grep "static_gate" .github` + `read .github/workflows/ci.yml:42-64` | CI 调用形态（无 `--json`/`--update-baseline`） |
| `grep "static_gate" --include=*.ps1` | 无 ps1 调用 |
| `Get-Command rg` | 确认本机无 rg（走回退分支） |
| `pwsh`: 统计 `src/DeskBox/**/*.cs`（923 文件）、按行匹配 `\basync void\b`（258）、按 `re.S` 匹配 `catch\s*(\([^)]*\))?\s*\{\s*\}`（114） | 复刻门禁计数 |
| `pwsh`: 按 `_fallback_repo_files()` 语义建语料（2094 文件），对 6778 条断言字面量做 `IndexOf(Ordinal)` 复刻 `content.count(lit)>0`，分别统计「含 tests」「排除 tests」「补齐扩展名」三组 | 复刻契约重放（结果 110/95、78/65、860） |
| `git status --porcelain` / `git log -1` | 工作树状态与 HEAD |

> 说明：契约重放与计数均为**只读复刻**，不是门禁实跑（硬约束禁止 `python static_gate.py`）。复刻的可信度依据是「基线 15 条 `contract_misses` 在模拟中 15/15 复现」；R1 的最终数字应在实施时由门禁自身跑一次确认（允许实施者执行）。
