# Round 20 整改方案（v1）

> 依据：`docs/quality/rounds/round-20/ROUND-20-总报告.md`（153 条立案：P0 0 / P1 1→0 / P2 44→45 / P3 108）、同目录 `LEAD-VERIFICATION.md`（§1–§7）、台账 round-20 段。
> 组织原则：**按跨段共性分批（C-1″…C-6），不按段分批**——同一共性下的条目往往共享同一个修法与同一个契约测试，按段分批会把同一个机制修 5 次。
> 约束：最小侵入；不改公开 ABI；不新增第三方依赖；所有改动必须过 §4 门禁。

---

## 0 范围与优先级

| 批次 | 主题 | 覆盖条目 | 数量 | 优先级 |
|---|---|---|---|---|
| B1 | 恢复 / 备份 / 更新链路的不可逆面 | S1-01、S1-02、S1-03、S1-04、S3-03、S10-01、S10-02 | 7 | **最高**（用户数据不可逆） |
| B2 | 持久化提交顺序与"成功"语义（C-4） | S2-01、S2-02、S2-04、S4-01、S6-16、S7-05、S7-06 | 7 | 高 |
| B3 | 窗口会话 / 控件宿主 / 拖放投递 | S2-03、S2-05、S5-01、S5-02、S6-07、S9-03 | 6 | 高 |
| B4 | 内容层与 ViewModels（C-5 契约面） | S6-02、S6-03、S6-04、S6-05、S6-06、S4-02、S4-03、S4-04、S4-05、S4-06 | 10 | 中高 |
| B5 | Models 与序列化健壮性 | S8-01、S8-02、S8-03、S8-05、S8-06 | 5 | 中 |
| B6 | 原生层与发布链 | S9-01、S9-02、S10-01（并入 B1 同修）、S10-02（并入 B1 同修） | 2 | 中高（S9-01 为 UB） |
| B7 | P3 家族化收口（计时器规范 / `ex.Message` lint / 死代码） | 108 条 P3 中约 60 条可家族化 | — | 低（随批顺带） |

**P2 全量纳入 B1–B6；P3 不逐条排期**，按 §3 的家族策略一次收口。

---

## 1 记录不修（架构债决策项，需用户拍板）

| 条目 | 现状 | 为什么不在本方案修 |
|---|---|---|
| C-5 `IWidgetContent.PrepareForReuse` / `OnDeactivated` 空默认契约 | S6-02 根因；R19 的 `OnDeactivated` 异步化同样卡在这 | 改接口影响 11 个实现者 + 宿主 4 处调用，属架构变更；**建议单独立项**，本轮只在 B4 内做"适配器必须覆写"的契约测试兜底 |
| C-3 `App.OnUnhandledException` 的 `e.Handled = true` | S3-01、S6-01 等 6 条的"静默"来源 | 该策略是刻意设计（避免单点异常终止进程）；正解是配"可见失败面"（诊断包计数 + 限流 toast），属产品决策 |
| `ResilientJsonStore` 双通道（`LoadAsync` 丢弃判定 / `LoadWithResultAsync` 带 source） | S7-05 根因 | 删除丢弃重载会波及 12 个 store；本轮只把 Todo/天气两个**已知误用**改到带 source 版本，并在重载上标 `[Obsolete]` |
| `music_volume.rs`（703 行正文） | S9 最大空白，`S9-16/17` 无独立证据链 | 需一轮完整深读，建议 Round 21 单列 |
| `scripts/publish-aot-audit.ps1`（10,632 行） | S10 最大空白 | 同上 |

---

## 2 分批实施

### B1 恢复 / 备份 / 更新链路的不可逆面（7 条）

| 条目 | 位点 | 修法 | 风险 |
|---|---|---|---|
| `R20-S10-02` | `src/DeskBox.Updater/Program.cs:91-97` | 缺 `--installer-sha256` 时**拒绝执行**（fail-closed），并把原因写进更新器日志；`AppUpdateService.cs:551-555` 在 `_lastDownloadedSha256` 为空时**不启动**更新器（改为提示重新下载） | 低。唯一副作用：历史版本残留的"无摘要调用"会失败——这正是期望行为 |
| `R20-S10-01` | `Program.cs:269-282`、`installer/DeskBox.iss:256/259` | 安装器写 `InstallInProgress` 哨兵（payload 覆盖前创建、清单落盘后删除）；更新器检测到哨兵即视为"上次安装被中断"，下次启动优先补装而非直接启动应用 | 中。需同时改 iss 与 updater，并覆盖"哨兵残留"的清理路径 |
| `R20-S1-01` | `AppUpdateService.cs:409-411`、`:464-488` | 总超时改抛 `UpdateTimedOutException`（自定义），或在 `:320-333` 的 `try/finally` 补 `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)` → 记日志 + 返回 `Failed`；同时清理 `.tmp` 残留 | 低 |
| `R20-S1-02` | `DeskBoxDataBackupService.cs:1480-1504`、`:1535-1556` | 拷贝阶段先写 `staging/`，全部成功后再逐文件替换；取消/失败时保留 marker 与 staging（已如此），并把 `ApplyAttemptCount` 自增**移到 rethrow 之前** | 中。需与 `R20-S1-03` 的恢复判定一起改，避免"永远重试" |
| `R20-S1-03` | `DeskBoxDataBackupService.cs:2500-2511`、`:1341-1375` | 恢复判定从"live 无用户文档"改为"`restore-rollback/*/data` 存在且 marker 不存在"；恢复失败时把 rollback 路径登记进诊断包与 UI 提示 | 中 |
| `R20-S1-04` | WebDAV `ResolveUri` / `RemotePath` | 对 `RemotePath` 与解析结果做 `Path.GetFullPath` 归一 + 前缀校验，拒绝含 `..` 段的输入 | 低 |
| `R20-S3-03` | `Views/SettingsWindow.Maintenance.cs:221-316/478-486`、`DeskBoxDataBackupService.cs:545/1626` | ①进入恢复流程即禁用全部恢复入口（含快照行）并置 `_isRestoring`；②`ConfirmPendingFullRestoreAsync` 增加 `expectedMarkerId` 参数，不匹配即拒绝；③`DeletePendingRestoreCore()` 只在"新 marker 即将写入"前调用，不做无条件清除 | 中高。服务层 + 视图层必须同改（报告已标注） |

### B2 持久化提交顺序与"成功"语义（C-4，7 条）

统一契约：**先落盘成功，再销毁/覆盖内存与磁盘上的旧状态**；落盘失败必须让调用方看见（返回 false 或抛异常），不得"返回 true 但没写"。

| 条目 | 位点 | 修法 |
|---|---|---|
| `R20-S2-02` | `WidgetManager.cs:2194-2234` | 把 `RemoveMappedWidgetShortcut` / `DeleteWidgetAssets` / `ApplyWidgetRemovalActionAsync` 全部移到 `SaveCheckedAsync()` 成功之后（`RemoveWidgetImmediate`/`RemoveSurface` 保留在前，它们只动内存） |
| `R20-S2-04` | 复合保存 | 布局落盘失败即整体返回 false，且不提交 `settings.json`（或先写 `settings.json` 的 tmp 再统一 rename） |
| `R20-S4-01` | Todo 12+ 命令 | 统一改为 `if (!await SaveAsync()) return false;`（或复用 `SaveCheckedAsync`），由调用方决定是否提示 |
| `R20-S6-16` | Todo 步骤写路径 | 同上 |
| `R20-S7-05` | `TodoWidgetStore.cs:195-204` | 改用 `LoadWithResultAsync` 并按 `Source` 决定"空 vs 保留原件"；`LoadAsync` 重载标 `[Obsolete]` |
| `R20-S7-06` | `SettingsService.cs:1146-1158` | `_hasPendingSave` 增加回零路径（保存成功后清零；失败时保留并让 `FlushPendingSaveAsync` 可重入） |
| `R20-S2-01` | `WidgetSessionManager.cs:81-86`、`:99-104` | 清零后补 `OnInteractionDepthChanged()`；两个订阅者各自处理"深度归零"的恢复语义 |

**契约测试（新增）**：`PersistenceOrderContractTests` —— 对 B2 每个条目断言"落盘调用序先于销毁调用"（沿用 R19 已建立的文本序断言范式）。

### B3 窗口会话 / 控件宿主 / 拖放投递（6 条）

| 条目 | 位点 | 修法 |
|---|---|---|
| `R20-S5-01` | `ContentWidgetWindow.NativeDragDrop.cs:506-523`、`:531-545` | 把"完成戳"的清除从 `FileSurfaceContent` 单点改为宿主兜底：路由 Drop 后启动一次性定时器，超时未见回执即自行 `NotifyXamlDropResult` 并走兜底逻辑；或在 `RootGrid` 的 `Drop` 后同步判定"落点是否在文件区" |
| `R20-S5-02` | `WidgetShellContentHost.cs:391-432` | 交换顺序：先 `_activeTransition = null` 再 `_completeTransition()`，并对 `CompleteContentTransition` 加 try/catch（失败仅记日志，不阻断后续 `PrepareContentAsync`） |
| `R20-S2-03` | `Collapse.cs:3306-3314`、`MoveAll.cs:342-389` | 判定改用"目标态已达成且无过渡"；反向请求改为排队（`MoveAll` 增加 pending 补做路径） |
| `R20-S2-05` | 折叠动画提交路径 | 提交失败时不宣告完成：回滚持久态或重试一次几何提交 |
| `R20-S6-07` | 弹层隐藏路径 | 隐藏后归还前台（`host.Activate()`，与 `:1713` 一致） |
| `R20-S9-03` | `ShellContextMenuProxy.cs:135-173` | pending 接力改为按 request id 匹配：新请求到达时，旧请求以 `Cancelled` 结束并**不**接收新结果；`MenuResult` 只回给发起它的请求 |

### B4 内容层与 ViewModels（10 条）

| 条目 | 修法 |
|---|---|
| `R20-S6-02` | 不升级接口（见 §1），改为在 `WidgetShellContentHost` 组内切换路径上**显式调用**两个适配器的 flush（QuickCapture/Todo 各实现一个 `FlushBeforeReuseAsync`），并加契约测试断言"适配器覆写率 2/2" |
| `R20-S6-03` | 延迟打开请求改为排队而非丢弃；弹层打开期间切换 stack 时把请求压栈，关闭后重放 |
| `R20-S6-04` | 宿主窗口关闭事件订阅到内容层，收到即置"弹层不可用"并重建 |
| `R20-S6-05` | 用户可见文案改为本地化键，原始异常只进日志 |
| `R20-S6-06` | 保存闸门 `WaitAsync(ct)` + 超时（如 5s），超时走"保存失败可见提示" |
| `R20-S4-02` | 新增日界 timer（午夜 + 时区变化 + 手动刷新），触发 `IsOverdue`/计数属性的 `PropertyChanged` |
| `R20-S4-03` | 早退分支改为"处理后继续"而非 `return` |
| `R20-S4-04` | `RefreshAsync` 与 `InitializeAsync` 分离：`RefreshAsync` 只重建集合、不动详情页与筛选 |
| `R20-S4-05` | 撤销改为"反向操作"而非整表恢复（或先比对差异再应用） |
| `R20-S4-06` | `_isApplyingSettingsSnapshot` 用 `try/finally` 保存/恢复；`OnSettingsChanged` 改为 `DispatcherQueue.TryEnqueue` |

### B5 Models 与序列化健壮性（5 条）

| 条目 | 修法 |
|---|---|
| `R20-S8-01` | `NormalizeWidgetContentSettings` 移到 layout 合并**之后**；`RemoveAll` 前过滤 `null` 元素 |
| `R20-S8-02` | `Normalize` 移进反序列化回调内（隔离机制可见），并对 `items` 的 `null` 元素过滤 |
| `R20-S8-03` | `RecoveryJournal.Items` 用 `?? []` 归一（沿用 R18-S8-06 的 backing-field 写法） |
| `R20-S8-05` | 为 `ViewMode` / `WidgetSortMode` 补降级转换器（未知值 → 默认） |
| `R20-S8-06` | `MsnWeatherResponse` 的裸 `string` 属性改 `string?` + `DescriptionToWmoCode` 接 `null` 返回 `Unknown` |

### B6 原生层（2 条）

| 条目 | 修法 | 风险 |
|---|---|---|
| `R20-S9-01` | `ShellUnelevatedLaunch.cs:86-92` 第 4 参改 `ref IntPtr`（或 `out IntPtr`），调用点 `:319-321` 用 `IntPtr` 局部 + `Marshal.AllocHGlobal((int)size)`；**同族死声明 `DragDropPermissionNativeMethods.cs:47-53` 一并修**（否则下次会被复制回来） | 低，但必须两处同改 |
| `R20-S9-02` | 协议分隔符改为长度前缀（`<len>:<field>`）或改用 `\0` 分隔；两侧注释同步更正；一次性兜底路径与常驻路径共用同一编解码器 | 中。需同时改 C# 与 Rust，并加"路径含 TAB/LF"的跨语言契约测试 |

---

## 3 P3 家族化收口（不逐条排期）

| 家族 | 覆盖 | 一次性做法 |
|---|---|---|
| 计时器 / storyboard 收口 | S5-03…S5-08、S5-10、S5-11、S6-09、S6-12、S3-09 等约 15 条 | 抽出 `StoryboardSlot` 的统一收口助手（项目已有该设施，被 4 处绕开），逐处替换；加 lint：`Begin()` 后必须登记 `Completed` 或使用 `StoryboardSlot` |
| `ex.Message` 进用户文案 | S3-06（13 处）、S6-05、S6-17 | 写 `scripts/quality/lint-localized-errors.ps1`：`Format(`/`T(` 键名匹配 `*Failed*` 且参数为 `ex.Message` 即报；CI 阻断 |
| 死代码 / 只写字段 | S6-09、S6-18、S6-19、S7 死字段、S2 若干 | 一次性清理 + 在 `scripts/quality/static-baseline.json` 记录基线下降 |
| 契约脆弱点 | S5-12（硬类型转换索引器）、S3-05（`_isClosed` 守卫 7/12 不一致）、S6-15（`Math.Clamp` 上下界可倒置） | 逐处加防御，不抽公共层 |

---

## 4 验证门禁

1. **构建**：`dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug -p:Platform=x64` → 0 错误。
2. **原生**：`cargo check -p deskbox-native -p deskbox-thumbnail-proxy --offline`（B6 必跑）。
3. **全量测试**：`dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore -p:Platform=x64`，基线 **6204 通过 / 11 失败 / 1 跳过 / 6216**，11 条为环境噪声；**新增测试必须使通过数上升、失败数不增**。
4. **契约测试新增**：`PersistenceOrderContractTests`（B2）、`DragDropReceiptContractTests`（B3）、`WidgetContentReuseContractTests`（B4）、`SerializationFallbackContractTests`（B5）、`NativeInteropSignatureContractTests`（B6，断言 `PSIZE_T` 类声明全仓为 `IntPtr`）。
5. **AOT 审计**：XAML/csproj 有改动时重跑 `scripts/publish-aot-audit.ps1`。
6. **运行时验证**：重启 Debug 实例（注意单实例锁可能被仓库外实例持有）。

---

## 5 实施记录（待填）

| 批次 | 状态 | 提交位点 | 门禁结果 |
|---|---|---|---|
| B1 | 未开始 | — | — |
| B2 | 未开始 | — | — |
| B3 | 未开始 | — | — |
| B4 | 未开始 | — | — |
| B5 | 未开始 | — | — |
| B6 | 未开始 | — | — |

---

## 6 方案 v2 修订（按 `R20-remediation-plan-review.md`，2026-10-27）

复核结论：v1 框架可用、修法需重写；10 条阻断逐条修订如下，**未列出的条目保持 v1 原样**。

### 6.1 数据安全优先（阻断 1–2）

- **S1-02（恢复"先删后拷"）** —— 撤回 v1 的"`ApplyAttemptCount` 自增移到 rethrow 前"。取消不是失败，把它计入尝试次数会让 3 次取消触发 `DeskBoxDataBackupService.cs:1550-1551` 删除 marker+staging，而 live 在 `:1489` 已被删光，属不可逆丢失。v2 修法：
  1. 保留"取消不记账"；
  2. 把 `:1480-1491` 的 `File.Delete(liveFile)` 循环改为**逐文件先拷到 `<live>.restore-tmp` 再 `File.Move(tmp, live, overwrite: true)`**，取消只会留下临时文件，live 始终是"旧文件"或"新文件"，不存在"全删未拷完"；
  3. 取消/失败时清理 `*.restore-tmp`，marker 保留供下次重试；
  4. `ApplyAttemptCount` 只在真正抛错（非取消）时递增。
- **S7-05（load-source 丢弃）** —— 撤回 v1 的"按 Source 决定空 vs 保留"（会把 `Backup`/`primaryUnreadable` 误判成只读，用户新编辑永不落盘）。v2：**逐 store 显式声明**"读失败时的写策略"（`ResilientJsonStore.LoadWithResultAsync` 返回值已带 `Source`），在 8 个 store 各自的文件里写明 `UnreadablePrimary → 只读`、`Backup → 可写`、`Empty → 可写`，并用一个共享的 `ShouldAllowWrites(ResilientJsonLoadSource)` 助手集中判定；删除丢弃判定重载或标 `[Obsolete]`。

### 6.2 编译/契约类（阻断 3–5）

- **S4-01（Todo 命令忽略落盘结果）** —— v1 的 `if (!await SaveAsync()) return false;` 在 8 个位点编译失败（6×`Task<int>`、2×`Task<TodoItemViewModel?>`），且 Todo VM 没有 `SaveCheckedAsync`。v2：
  1. `TodoWidgetViewModel.SaveAsync()` 改签名为 `Task<bool>`（内部转发 store 的落盘结果，`FilteringAndAppearance.cs:84` 是唯一定义处）；
  2. 8 个位点按返回类型改写：`Task<int>` → `return await SaveAsync() ? count : -1;`（或先算结果再判落盘）；`Task<TodoItemViewModel?>` → `return await SaveAsync() ? item : null;`；
  3. 失败时保留内存状态并记日志，不静默 `return true`。
- **S10-01（云备份未校验却标记成功并清理）** —— 撤回 v1 的"更新器检测哨兵"（更新器不在启动链，检测点不存在）。v2 改为**应用侧自检**：
  1. 更新器在 `RunInstaller` 之前把 `update-in-flight.json`（含版本、安装包路径、时间戳）写入 `%LOCALAPPDATA%\DeskBox\`；
  2. 安装成功重启后，应用启动早期读取该文件：若 `Version` 与当前版本不符 → 弹"上次更新未完成"并清理；相符 → 直接删除；
  3. 同时补 `installer/DeskBox.arm64.iss:241/245/246` 的同构处理；
  4. 非提权应用可能删不掉提权写入的残留 → 删除失败只记日志，不影响启动。
- **S10-02（更新器 fail-open）** —— **已实施**（见 §6.4），与复核要求一致：检查点位于 `src/DeskBox.Updater/Program.cs:91`（`--restart-only` 分支 `:61-71` 之后）、失败走 `RestartAfterIncompleteUpdate(options, "failed")`、退出码 `InstallerHashMismatchExitCode = 9` 经 `GetIncompleteUpdateOutcome` 映射为 `failed`（在应用侧结局白名单内）。
- **S9-02（菜单协议分隔符）** —— 补齐两处：`native/deskbox-native/src/main.rs:1971` 的 `strip_prefix("menu\t")` 必须同步改为新分隔符（否则每条命令 continue 静默丢弃）；`main.rs:2563-2610` 的 5 条 Rust 单测同步。**不做版本协商**（proxy 是子进程，`ShellContextMenuProxy.cs:556/95`，不会出现新旧版本共存）。

### 6.3 不变量类（阻断 6–10）

- **S7-06（`_hasPendingSave` 无回零）** —— 撤回 v1：回零**已存在 3 处**（`SettingsService.cs:1150-1153/1169-1172/1507-1510`）。真缺陷是 `:1154-1157` **无条件广播 `SettingsChanged`**（写盘失败也广播）→ v2 只改这一处：仅在 `saved` 为真时广播，失败路径改为 `PersistenceFailed`。
- **S6-06（保存闸无取消/超时）** —— v2 不用 `try/finally` 无条件 `Release`（会把 `CurrentCount` 变 2，`TodoWidgetContent.AotPersistenceSmoke.cs:147/224` 的断言会炸，R19 踩过）。改为：`if (!await _saveGate.WaitAsync(timeout, cancellationToken)) { 记日志并放弃本次保存 }` + 仅在成功获取的分支里 `Release`。
- **S8-01（WidgetContentSettings 空元素）** —— v2 只做**一半**：在 `SettingsService.cs:2821 RemoveAll` / `:2827 foreach` 之前过滤 `null` 元素；**保留** `:935` 的合并前归一（删掉会破坏 legacy 采纳），`:977` 的合并后重跑维持现状。
- **S5-02（内容宿主过渡提交失败卡死）** —— 撤回 v1 的"交换 `_completeTransition()` 与 `_activeTransition = null` 的顺序"（会让 `RollbackTransition` 命中 `:436-440` 变 no-op，与 `:399-401` 注释相反）。v2：在 `WidgetShellContentHost.cs:405` 外层包 `try/catch`，catch 里补 `_activeTransition = null` 并走既有 `RollbackTransition`；**不改** `WidgetShell.xaml.cs:1405-1418`（那里同时被 Rollback:1786 / Clear:1798 复用）。
- **S1-02 见 §6.1**。

### 6.4 已实施项（本轮已改代码，均 0 错误构建）

| 条目 | 文件 | 修法 | 复核对照 |
|---|---|---|---|
| R20-S9-01 | `src/DeskBox/Platform/ShellUnelevatedLaunch.cs:91`、`:325`；`DragDropPermissionNativeMethods.cs:49` | `ref int lpSize` → `ref IntPtr lpSize`，调用处 `IntPtr attributeListSize = IntPtr.Zero` | 复核未列为阻断；UB 位于安全路径 |
| R20-S9-10 | `src/DeskBox/Platform/JumpListNativeMethods.cs:16` | 去掉 `SetLastError = true`（HRESULT 入口不设 last error） | 复核 §2 采纳 |
| R20-S10-02 | `AppUpdateService.cs`（sidecar 写读 + 安装前 fail-closed）、`DeskBox.Updater/Program.cs:91` | 下载时把摘要写入 `<installer>.sha256`；安装前解析摘要，缺失即拒绝；更新器缺参数即拒绝 | 与复核 §6.2 一致（检查点在 `--restart-only` 之后、结局映射为 `failed`） |
| R20-S3-03 | `SettingsWindow.Maintenance.cs:221-320`、`SettingsWindow.xaml.cs:74`、`DeskBoxDataBackupService.cs:1628`/`:3812` | 视图加 `_isRestoring` 单入口守卫；`DeskBoxRestorePreparation` 增 `ArchivePath`/`PreparedAtUtc`；`ConfirmPendingFullRestoreAsync` 比对身份不符即拒绝并记日志 | 复核未列阻断；服务层与视图层同修（DEF-144 触发器） |

### 6.5 结构性补齐（复核 §5）

1. **9 条无归属 P2 落位**：`S3-01`/`S3-02` → **B3**（异常静默与对话框协调器）；`S6-01` → **B4**（缩略图逃逸，与 `R19-S6-04` 合并）；`S7-01`/`S7-02`/`S7-03`/`S7-04`/`S7-07`/`S7-08` → **B7 Services 业务层（新增批）**；`S1-06` 由 `S3-03③` 隐式覆盖，显式并入 **B1**。
2. **门禁补 AOT 冒烟**：`§4` 增加"凡触及内容宿主/保存闸/持久化的改动，除 `dotnet test` 外必须跑 `App.AotPersistenceSmoke` 相关用例"，因为 S6-06 这类改动会"单元测试全绿、冒烟才炸"。
3. **台账回写**：`docs/quality/defect-ledger.md:1009` 的"S9/S10 待补"标题需改为已收齐；`R20-S6-01` 的级别按 Lead 复核（`LEAD-VERIFICATION.md` §1）写为 **P2**（与 S6 报告 P1 并列注明分歧）。
4. **开工前基线核对**：本批改动（S9-01/S9-10/S10-02/S3-03）尚未提交，实施前先 `git diff --stat` 与台账对齐，避免"报告行号 ↔ 工作区"再次漂移。

### 6.6 实施顺序（复核建议）

1. **数据安全**：S1-02（逐文件 tmp+rename）、S7-05（逐 store 写策略）；
2. **编译/契约**：S4-01（VM 签名 + 8 位点）、S9-02（Rust 侧两处）、S10-01（应用侧自检 + arm64 iss）、S10-02（已完成）；
3. **不变量**：S5-02、S6-06、S8-01、S7-06；
4. 每批结束跑"构建 + 全量测试 + 相关 AOT 冒烟"，基线仍为 **6204 通过 / 11 失败 / 1 跳过 / 6216**（失败项与台账基线逐条一致）。
### 6.7 实施记录（2026-10-27，第三/四批）

| 批次 | 条目 | 处置 | 位点 |
|---|---|---|---|
| 第三批 | `R20-S1-01` | 已修：下载总超时归类 `Network` + 清理 `.tmp` | `src/DeskBox/Services/AppUpdateService.cs` `DownloadUpdateCoreAsync` |
| 第三批 | `R20-S1-04` | 已修：WebDAV 路径逐段拒绝 `.`/`..` | `src/DeskBox/Services/WebDavBackupTransport.cs:169-186` |
| 第三批 | `R20-S8-02` | 已修：历史元素级 null 过滤 | `src/DeskBox/Services/DesktopOrganizationHistoryStore.cs:173-186` |
| 第三批 | `R20-S8-03` | 已修：恢复日志在反序列化回调内归一 | `src/DeskBox/Services/DesktopOrganizationRecoveryStore.cs` `NormalizeJournal` |
| 第三批 | `R20-S2-01` | 已修：交互深度清零补发 `InteractionActiveChanged` | `src/DeskBox/Services/WidgetSessionManager.cs` `MarkDesktopResting`/`MarkHidden` |
| 第四批 | `R20-S3-02` | 已修：信息对话框统一走 `ShowDialogWhenFreeAsync` | `src/DeskBox/Views/SettingsWindow.DataTools.cs` `ShowInfoDialogAsync` |
| 第四批 | `R20-S2-02` | 已修：快捷方式映射与自定义图标资产移到「落盘成功」之后 | `src/DeskBox/Services/WidgetManager.cs` `DeleteWidgetAsync` |
| 复核撤回 | `R20-S1-03` | 降 P3：启动链无条件调 `TryRecoverStrandedRollback`，`HasUserDocuments` 门控可达 | `src/DeskBox/Services/DeskBoxDataBackupService.cs:1284` |
| 复核撤回 | `R20-S8-06` | 撤回：`WeatherCodeMapper` 已有 `IsNullOrWhiteSpace` 前置守卫 | `src/DeskBox/Helpers/WeatherCodeMapper.cs:132-138` |

**门禁**：`DeskBox` 构建 0 错误 / 20 既有警告；全量测试 6204 通过 / 11 失败 / 1 跳过 / 6216（11 条与 R18/R19 基线逐条一致）。

**累计**：R20 已修 14 条（`S9-01`、`S9-10`、`S10-02`、`S3-03`、`S1-02`、`S8-01`、`S6-06`、`S1-01`、`S1-04`、`S8-02`、`S8-03`、`S2-01`、`S3-02`、`S2-02`），复核改判 6 条，撤回 3 条。
### 6.7 第五批实施记录（V5 复核结论落地，2026-10-27）

| 编号 | 处置 | 落点 |
|---|---|---|
| `R20-V5-01` | 已修 | `WidgetManager.RemoveWidgetAsync` → `Task<bool>`；`ContentWidgetWindow.Commands.cs` 失败时 `ShowFeedback(Widget.DeleteWidgetFailed)` 并复位 `_isCloseWidgetPending`；`RemoveGlanceWidgetAsync` 显式丢弃结果 |
| `R20-V5-03` | 已修 | `CloudBackupService`：`OwnedDeviceSuffix`（身份缺失为 null）+ `IsOwnedSnapshotName` 据此判定，`nodevice` 不再被认领为自有 |
| `R20-V5-02` | 记录不修 | 换机旧快照增长；先实现的 180 天清理被 `CloudBackupTransportTests.RunBackupNow_PrunesRemoteBeyondRetention` 否决，判定"删除对端唯一备份"风险更高，保留 R19-S1-06 契约并在代码注释记录取舍 |
| `V2-01`/`V2-02` | 已修（本批前置） | 元素过滤下沉 `WidgetGroupSettings.Normalize`，`SettingsService` 的失效守卫已删；测试注释与门面预算（`SettingsService` 623、`WidgetGroupSettings` 20）同步 |

**门禁**：`DeskBox` 构建 0 错误 / 20 既有警告；定向 `~CloudBackup|~WidgetManager|~DataBackup` **234/234**；全量 **6204 通过 / 11 失败 / 1 跳过 / 6216**（11 条为沙箱与未跟踪文件基线，逐条与 R18/R19 一致）。
**R20 累计（台账逐行核对）**：已修 **15 条**（`S9-01`/`S9-10`/`S10-02`/`S3-03`/`S1-02`/`S6-06`/`S1-01`/`S1-04`/`S8-02`/`S8-03`/`S2-01`/`S3-02`/`S8-01`/`V5-01`/`V5-03`）、复核改判或撤回 **8 条**、记录不修 **3 项**（`S3-01` 的 `Handled = true` 策略、`S8-05`、`V5-02`）。