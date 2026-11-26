# Round 18 全量代码缺陷审查总报告

- 轮次：Round 18（十路分段静态审查）
- 日期：2026-10-27
- 主流程：Lead（Team Lead 会话）
- 审查方式：**纯静态逻辑校验**。全程未运行应用、未执行任何测试、未修改任何源码。
- 分段报告：`docs/quality/rounds/round-18/S1…S10-*.md`（十份，每份自带证据链、扫描统计与伪缺陷排除记录）
- 复核记录：`docs/quality/rounds/round-18/LEAD-VERIFICATION.md`（Lead 亲自取证的 6 组复核）

---

## 1. 审查范围与方法

### 1.1 分段切分（互不重叠，覆盖全仓 C# 与 XAML）

| 段 | 维度 | 范围要点 |
|---|---|---|
| S1 | 服务层基础与外壳交互 | `Services/` 基础服务（更新、备份、归档、传输、监视）、`Helpers/` 外壳交互 |
| S2 | 服务层功能域 | 热键/钩子、音乐会话与音量、搜索、通知、Todo 存储 |
| S3 | 服务层 Widget 编排与动画 | `WidgetManager.*`、z-order、组编排、托盘/桌面层、背板采样 |
| S4 | ViewModels 与 Features | `ViewModels/`、`Features/` 设置与命令 |
| S5 | ViewModels 与 Views | 搜索弹窗、引导流程、设置分区交互、拖放 |
| S6 | Views 设置分区与窗口实现 | 设置页各分区、显示器/番茄钟/Glance 设置、窗口实现 |
| S7 | Controls 基础控件与标注层 | `FileSurfaceContent` 全家、截图标注层与栅格化器、几何控件 |
| S8 | WidgetContents 与 Models | 36 个 `WidgetContents/` + 70 个 `Models/` |
| S9 | 原生 Rust 层 + 启动/关闭序列 + AOT 契约 | `native/deskbox-native`、`deskbox-thumbnail-proxy`、`App.xaml.cs` 启动/关闭、`ShutdownSequence`、AOT 冒烟隔离门 |
| S10 | Contracts + Platform + Helpers + Sync | `Contracts/`、`Platform/`、`Helpers/`、`Sync/`（COM/P-Invoke 密集区） |

### 1.2 方法约束

- 每段先做**全量模式扫描**（`async void`、`Dispose` 配对、`_ =` 丢弃任务、`Math.Clamp`、`JsonSerializer`、`Task.Run`、`lock(`、`null!`、`!` 断言、事件订阅/退订配对、`ConfigureAwait`、`catch {}` 空吞、`OnUnhandledException` 逃逸面等），再对高风险文件**定点深读**。
- 每段必须给出：已排除的伪缺陷（附排除理由）、未覆盖空白（如实声明）、置信度分级（确定/高/中/待证）。
- 严重度判据（全局统一）：
  - **P0**：必然崩溃/数据损坏，正常使用即触发。
  - **P1**：特定但现实条件下功能完全失效，或不可逆数据丢失。
  - **P2**：功能降级、错误静默、资源泄漏累积、特定条件下可观察的错误行为。
  - **P3**：健壮性缺口、死代码、契约漂移、可维护性/一致性缺陷。

### 1.3 S9/S10 结论摘要

- **S9（原生层与启动关闭）**：立案 8 条（P2×6 / P3×2），观察 12。ABI 三方（`native/include/deskbox_native.h` / `lib.rs` / `Helpers/ShortcutNativeBackend.cs`）17 个结构体 sizeof、`struct_version=2`、`extern "C"` ↔ `delegate* unmanaged[Cdecl]`、9 个能力位 mask 511、空串必须 null 指针 —— **逐字段手算全部一致，无漂移**；Rust 生产路径无显式 panic（250 条 `unwrap/expect/panic!` 命中全在 `#[cfg(test)]`），COM 初始化/释放、ILFree/CloseHandle、GDI DC 配对、`CallNextHookEx` 全路径调用均正确。缺陷集中在**失败语义被抹平**：`music_volume` 读失败仍返回 `STATUS_OK`（S9-01）、关闭序列超时跳过其后全部步骤（S9-02）、`InvokeVerb` 投递成功当状态已变（S9-03）、长路径/单字段失败整次 `OPERATION_FAILED`（S9-04/05/06）、`restored_count` 虚构（S9-07）、零售 AOT 的「精确回收站恢复」**没有生产调用者**（S9-08，与 `native/README.md`/AGENTS.md 声明相悖）。
- **S10（Contracts/Platform/Helpers/Sync）**：立案 6 条（P2×2 / P3×4），观察 14。经前 17 轮清理后**结构性缺陷基本清零**：vtable 槽位（`IDataObject`/`IPersistFile`/`IShellLinkW`/`IShellItem`/`IAsyncOperation`）、句柄释放配对、COM 引用计数、`GetLastError` 读取时机、GDI/注册表释放、除 `DEVMODE` 外的结构体布局逐条核对通过；`async void` 零命中。两条 P2：缩略图缓存 `pathPrefix` 不含 decode 段导致同路径不同宽度互相驱逐（S10-01）、`DEVMODE` 托管结构 188 字节 vs 原生 220 字节（S10-02）。

---

## 2. 缺陷总览

### 2.1 严重度分布（S1–S10，共 89 条立案）

| 严重度 | 数量 | 占比 | 条目 |
|---|---|---|---|
| P0 | 0 | 0% | — |
| P1 | 3（复核后 **1**） | 3% | S1-001、S2-01、S6-01（后两条复核降级，见 §6） |
| P2 | 33（复核后 **35**） | 37% | 见 §3.2 |
| P3 | 53 | 60% | 见 §3.3 |
| **合计** | **89** | 100% | — |

### 2.2 分段立案数

| 段 | 立案 | P0 | P1 | P2 | P3 | 观察项 | 已排除伪缺陷 |
|---|---|---|---|---|---|---|---|
| S1 | 7 | 0 | 1 | 2 | 4 | 7 | 4 |
| S2 | 12 | 0 | 1 | 3 | 8 | — | — |
| S3 | 15 | 0 | 0 | 5 | 10 | — | — |
| S4 | 9 | 0 | 0 | 5 | 4 | 10 | — |
| S5 | 10 | 0 | 0 | 5 | 5 | — | — |
| S6 | 12 | 0 | 1 | 5 | 6 | — | — |
| S7 | 4 | 0 | 0 | 0 | 4 | 19 | — |
| S8 | 6 | 0 | 0 | 0 | 6 | 10 | 8 |
| S9 | 8 | 0 | 0 | 6 | 2 | 12 | — |
| S10 | 6 | 0 | 0 | 2 | 4 | 14 | 4 |
| **合计** | **89** | **0** | **3** | **33** | **53** | **100+** | **16+** |

### 2.3 去重合并结果

十路之间**没有出现同一代码位置的重复立案**（分段切分按目录/文件边界互斥，唯一相邻处是 S7 的 `FileSurfaceContent` 与 S8 的 `WidgetContents/`，两者文件不重叠）。因此本轮无「合并」动作，只有**跨段共性归并**（§4，同一根因模式在不同段的多个位点）。

---

## 3. 风险等级分布与优先级排序

### 3.1 优先级排序原则

1. 先修**不可逆数据风险**与**整平台功能失效**（P1）；
2. 再修**用户可感知的静默失败**与**资源泄漏累积**（P2 高档）；
3. 然后是**只在异常路径/窄条件下出现**的 P2（P2 低档）；
4. P3 按「是否死代码/是否契约漂移/是否影响可维护性」分三批，**与 P2 同批处理低成本项**。

### 3.2 P1 与 P2 清单（按优先级排序）

| 序 | 编号 | 级别 | 一句话 | 复核 |
|---|---|---|---|---|
| 1 | R18-S1-001 | **P1** | ARM64 上「检查更新」恒定失败（`arm64Sha256` 缺失时用空串覆盖 `sha256`） | Lead 实证：线上清单缺字段 ✅ |
| 2 | R18-S1-003 | P2 | `HasUserDocuments` 漏判 `quick-capture.json`/`desktop-organization-history.json`，7 天后可能永久删除只含快记数据的目录 | Lead 复核：维持 P2，收紧触发面 ✅ |
| 3 | R18-S2-04 | P2 | `SearchEngineService` 在后台线程枚举 UI 线程可变 `List<WidgetConfig>` → 并发增删抛 `InvalidOperationException` | 分段 |
| 4 | R18-S2-08 | P2 | `SearchEngineService.Dispose()` 先 Dispose 再被事件源读 `.Token` → `ObjectDisposedException` 冒泡进保存路径 | 分段 |
| 5 | R18-S2-09 | P2 | `HotkeyRecorderHookService.Stop()` 在 threadId 未登记时永久泄漏消息泵线程，录制器此后无法启动 | 分段 |
| 6 | R18-S3-03 | P2 | 组变更回滚快照漏捕屏幕绑定三字段 → 回滚后成员屏幕绑定停留在组的值 | 分段 |
| 7 | R18-S3-01 | P2 | z-order 延迟调度体是隐式 `async void`，且忽略 `TryEnqueue` 返回值 → 抬升/回落可能整批丢失 | 分段 |
| 8 | R18-S3-02 | P2 | `_widgetsRaisedFromTray` 被直接赋值绕过 setter → `TrayLayerStateChanged` 的 false→true 边沿永不触发 | 分段 |
| 9 | R18-S2-01 | P2（原 P1） | 保留热键钩子启动超时分支是死代码，超时抛 `TimeoutException` 并跳过 `Stop()` | Lead 降级 ✅ |
| 10 | R18-S6-01 | P2（原 P1） | `ContentDialog.ShowAsync()` 在 `async void` 中无异常保护 | Lead 降级：`App.xaml.cs:6991` 无条件 `Handled=true`，不崩 ✅ |
| 11 | R18-S5-01 | P2 | 搜索弹窗重命名对话框 `ShowAsync` 在异常边界之外 → 静默无响应 | Lead 归并同因 ✅ |
| 12 | R18-S5-02 | P2 | 引导流程错误对话框在 `catch` 内再次 `await ShowAsync()` → 二次逃逸 | Lead 归并同因 ✅ |
| 13 | R18-S6-04 | P2 | 设置分区的异步失败一律静默：用户看到「没反应」而非「失败」 | 分段 |
| 14 | R18-S4-01 | P2 | 恢复默认设置先改内存后落盘，落盘失败不回滚且丢弃返回值 | 分段 |
| 15 | R18-S4-02 | P2 | 重置组件外框覆盖后没有任何宿主刷新，按钮点了界面不变 | 分段 |
| 16 | R18-S4-04 | P2 | 备份运行时用「丢弃」处理刷新重入，并发保存静默丢失配置变更 | 分段 |
| 17 | R18-S4-09 | P2 | Todo「今天/逾期」派生状态没有跨日触发器 | 分段 |
| 18 | R18-S1-002 | P2 | `_lastDownloadedSha256` 与下载核心实际校验的架构哈希不同源 → 补齐 arm64 后可能重下-重删 | 分段 |
| 19 | R18-S2-02 | P2 | `HookHealthWatchdog` 退避最多升一级，稳态在 90s/180s 振荡，8 分钟上限不可达 | 分段 |
| 20 | R18-S2-03 | P2 | `MusicSessionService` 多 SMTC 会话时 SessionId 塌缩成 ordinal 0 → 选择器指向错误会话 | 分段 |
| 21 | R18-S2-05 | P2 | `MusicVolumeService` 的 `ISimpleAudioVolume`/`IAudioSessionControl2` RCW 从不释放 | 分段 |
| 22 | R18-S2-06 | P2 | `TodoWidgetStore.DeleteForWidgetAsync` 绕过路径级信号量，删除后仍可能被并发写者重建 | 分段 |
| 23 | R18-S2-10 | P2 | `NativeAppNotificationService.Register` 无并发保护，双重订阅导致一次点击触发两次激活 | 分段 |
| 24 | R18-S2-11 | P2 | `SearchSettingsCoordinator.StopCoreAsync` 在 `finally` 里 `_enableGate.Dispose()`，与 `SetEnabledAsync` 竞争 | 分段 |
| 25 | R18-S2-12 | P2 | `MusicSessionService.AttachCurrentSession` 无同步，三个事件可被重复订阅 | 分段 |
| 26 | R18-S3-04 | P2 | `InvalidateBackdropSampleAfterMove` 是领先沿合并，注释描述尾沿合并 → 背板冻结在 burst 中持续 | 分段 |
| 27 | R18-S3-05 | P2 | `RaiseVisibleWidgetsTemporarily` 抬升循环无保护，租约与回落定时器在循环之后 | 分段 |
| 28 | R18-S5-03 | P2 | `UpdateFooterState` 无条件重新启用「下一步」→ 可与完成流程并发双次 `Close()` | 分段 |
| 29 | R18-S5-04 | P2 | `RootGrid_Drop` 是 `async void` 且 `try` 只有 `finally` 没有 `catch` | 分段 |
| 30 | R18-S5-05 | P2 | 右键拖放取消分支在 UI 线程同步递归删除临时目录 | 分段 |
| 31 | R18-S4-03 | P2 | 材质持久化不按当前 OS 支持集校验，Win10 上可落到不存在的选项 | 分段 |
| 32 | R18-S6-02 | P2 | 显示器「全部移动」的撤销按钮挂上同一行就被清空，撤销入口永远不可达 | 分段 |
| 33 | R18-S6-03 | P2 | 「收纳与路径」分区挂载依赖创建顺序，直达入口会让它留在页面级 ContentHost | 分段 |
| 34 | R18-S6-05 | P2 | 同一窗口两套屏幕坐标原点定义矛盾，紧凑拖拽条/展开区命中区被不可见边框偏移 | 分段 |
| 35 | R18-S6-06 | P2 | 番茄钟设置用未归一化当前值做变更判定，越界存储值永不修复 | 分段 |
| 36 | R18-S9-02 | P2 | 关闭序列 `abortFollowingStepsOnTimeout` 超时即跳过其后**全部**步骤（含 `settings-flush`/`log-drain`/`service-container`）→ 关闭瞬间设置与日志尾部丢失 | 分段（**建议与序 1–2 同批**） |
| 37 | R18-S9-01 | P2 | `music_volume` 读系统音量失败仍返回 `STATUS_OK/S_OK`，`system_volume=0.0` → 控件把「不可读」显示成 0% | 分段 |
| 38 | R18-S10-01 | P2 | 缩略图缓存 `pathPrefix` 不含 decode 段，同路径不同宽度互相判 stale 删除 → 命中率退化、滚动掉帧 | 分段 |
| 39 | R18-S10-02 | P2 | `DEVMODE` 托管结构 188 字节 vs 原生 220，`dmSize` 据此传给 `EnumDisplaySettingsW` → 刷新率检测失效（越界写分支不成立，API 校验 dmSize） | Lead 读结构体确认截断 ✅ |
| 40 | R18-S9-03 | P2 | `recycle_bin`/`quick_access` 把 `InvokeVerb` 投递成功当状态已改变 → 恢复/固定失败仍报成功 | 分段（需实机） |
| 41 | R18-S9-05 / S9-06 | P2 | `shortcut.rs` 单字段 HRESULT 失败即整次 `OPERATION_FAILED`；IDList 型 `.lnk` 写得出、读不回 | 分段（需实测） |

> 共 41 行（P1×1 + P2×40 表述，实际去重后 P2 条目 35）。序 36–41 为 S9/S10 段新增，其中序 36 建议与序 1–2 同批处理（都是「静默数据风险」）。

### 3.3 P3 清单（47 条，按主题归组）

| 主题 | 条目 |
|---|---|
| 死代码/不可达 | S3-07（`WidgetGroupTransientState.IsEmpty` 恒 false）、S3-09（`RegisterBoundsTransition` 容量闸门）、S3-10（`TryCommitBatch` 放弃 HDWP 事务块）、S4-06（`ResetWidgetChromeOverrides` 的 `mode` 形参未用）、S7-04（多选命令栏永久折叠 + 5 个 `async void` 成死代码）、S8-02（`_copyTapGeneration` 失效的代际守卫） |
| 资源泄漏 | S1-007（`DesktopAutoOrganizationWatcher` linked CTS 泄漏）、S3-12（组拖拽驻留计时器不 Dispose）、S6-07（Glance 三个防抖定时器卸载后继续跑）、S6-09（`_pinnedNoticeInfoBars` 永不清理 + 主题回调无解绑）、S8-03（悬停切换 CTS 只 Cancel 不 Dispose）、S2-09 的伴生项 |
| 事件/订阅配对 | S4-08（`Dispose` 只退订 10/29）、S3-11（`CloseAll` 未清静态回调）、S2-12 的伴生项 |
| 异常隔离 | S1-006（`FolderWatcherService` debounce 回调无异常隔离）、S3-06（逐窗偏移设置无 try/catch）、S3-08（`finally` 里 `await loadingDelay` 顶替原始异常）、S8-04（附件拖放把 `ex.Message` 原样弹给用户）、S5-06（规则转移成功提示被覆盖）、S5-07（`_isRefreshing` 裸赋值）、S6-11（60 余个 `null!` 访问器） |
| 契约/一致性漂移 | S1-005（`allowShellElevation` 分支丢 `onItemError`/`skippedItems`）、S2-07（`SanitizeWidgetId` 放行 `..`，Lead 降 P3）、S3-13（无上限 250ms 自续轮询）、S3-14（重入期静默丢弃一致性票据）、S3-15（组解散不清两个字典）、S4-05（21 处抑制标志无条件置 false）、S4-07（`FormatBytes` 误用 `string.Format`）、S5-08（`AutoOrganizationToggle_Toggled` 无重入保护）、S5-09（`e.Handled` 在 `await` 后置位）、S5-10（上移/下移堆栈静默无效）、S6-08（`RefreshGlobalHotkeyControls` 判空只覆盖一个控件）、S6-10（Glance 添加实例按钮无重入保护）、S6-12（下拉框每次重建强制关闭）、S7-01（两套布局常驻可视树）、S7-02（浮层每次新建两支 `SolidColorBrush`）、S7-03（`Math.Clamp` 上下界可能倒置）、S8-05（笔记「取消」不取消在飞自动保存）、S8-06（`AppUpdateManifest` 集合属性无 null 防护） |
| 生命周期/退出屏障 | S8-01（最后一次写盘在不被等待的 `async void` 钩子里）、S4-04 的伴生项、S1-004（`ArchiveZipService.WriteZip` 缺「排除自身归档」） |

---

## 4. 跨段共性根因（比单条缺陷更值得修）

### 4.1 「`async void` + 无人观察的失败」是本仓第一号系统性风险

十段合计 `async void` 出现 **300+ 处**（S7 段 0 显式、S8 段 82 处/11 文件、S3 段另有 6 处隐式 `async void` lambda）。其中被立案的是两类：

1. **隐式 `async void` 调度体**（`DispatcherQueue.TryEnqueue(async () => …)`、`UiDispatch.RunOrDefer(async () => …)`）：S3-01、S3-05。既无 `try/catch`，也不检查 `TryEnqueue` 返回值，而 `App.xaml.cs:6991` 无条件 `e.Handled = true` → **失败只留一行日志，不重试、不回落、不报错**。
2. **生命周期钩子**（`IWidgetContent.OnDeactivated()` 等同步契约上挂异步体）：S8-01。

**根因**：`App.OnUnhandledException` 把「不崩」做成了全局默认，却没有配套的「失败必须可见」机制（无崩溃计数、无用户提示、无重试策略）。**建议**：新增一个 `UiDispatch.FireAndForget(Task, string operation)` 统一入口——内部 `try/catch` + 结构化日志 + 可选的失败计数与一次性 toast，把「静默」变成「有记录的静默」，再逐步把高危调度体迁过去。这一条能同时消解 S3-01、S3-05、S5-01、S5-02、S6-01、S6-04 的**可观察后果**（不是逐条打补丁）。

### 4.2 「抑制标志一律无条件置 false」的重入保护写法（S4-05，21 处）

正确写法是「进入时记旧值、`finally` 里恢复旧值」，全仓只有 3 处这么写。21 处裸赋值意味着：**外层操作进行中，内层操作结束后会把标志清掉**，于是外层后续步骤被当作「无操作在进行」而重入。这是「看起来有保护、实际没有」的典型，且会放大 §4.1 的静默失败。

### 4.3 快照/投影手写字段枚举的漂移（S3-03）

`WidgetGroupMutationSnapshot.MemberState` 手写 18 个字段，`ApplyGroupLayoutToMember` 手写 21 个赋值，两者没有任何机制保证一致 → S3-03 就是漂移产物。**建议**：把「快照字段集 = 投影字段集」变成编译期约束（同一个 record 承载两边，或加一条单测反射比对），否则下一轮还会漏。

### 4.4 `Dispose` 与订阅/计时器/CTS 的配对靠人工（S4-08、S3-12、S6-07、S6-09、S8-03、S1-007）

没有统一的「可释放资源注册表」，每个类自己记得退订/停表/Dispose CTS。S4 段 `Dispose` 只退订了 10/29 个事件是最直接的证据。

### 4.5 错误呈现层缺失（S6-04、S5-01、S5-02、S8-04）

设置分区的异步失败一律静默、附件拖放把 `ex.Message` 原样弹给用户（未本地化、泄漏绝对路径）——两极分化：**要么不告诉用户，要么把原始异常甩给用户**。缺少统一的「用户可读错误 + 详细日志」映射层。

### 4.6 元级结论：**审计矩阵全绿，但产品路径不成立**

S9 与 S10 各自独立撞到同一种模式，值得单列为本轮最高价值的系统性判断：

| 证据 | 现象 |
|---|---|
| R18-S9-08 | `deskbox_recycle_bin_v1` 的「精确回收站恢复」只有 `App.AotRecycleBinSmoke.cs` 调用，**零售 AOT 生产路径没有调用者**（生产走 C# `Platform/ShellRecycleBinInterop.cs` 的总数查询/清空），但 `native/README.md` 与 AGENTS.md 都宣称「owns … exact Recycle Bin recovery」 |
| R18-S9-01 | `music_volume` 读失败仍返回 `STATUS_OK/S_OK`，而 AOT 冒烟断言只查 `SystemHResult >= 0` → **审计永远绿** |
| R18-S9-03 / S9-07 | `InvokeVerb` 投递成功即报 `restored_count=1`；`enumerate_hresult` 被无条件覆盖成 `S_OK` → 「确实没有」与「扫描不全」不可区分 |
| R18-S10-06 | `createdShellApplicationLinks` 在同步路径从未赋值 → 日志字段恒假，审计看不出延迟物化路径丢了 `DataObject` |

**根因**：验证手段（冒烟 + 契约测试）只校验「调用没报错」，不校验「状态真的变了」与「能力位真的有生产调用者」。**建议**（下一轮）：在 `AotRetailIsolationContractTests` 增加一条静态断言 —— **每个 native 能力位在非 `Aot*Smoke` 代码中至少存在一个调用者**；对 `restored_count`/`fixed`/`system_volume` 这类「状态型返回值」增加「投递后再复查一次」的读回校验。这一条能一次性堵住本轮 5 条缺陷的复发面。

---

## 5. 分级分类处理与整改建议

### 5.1 立即修（本迭代，低风险高收益）

| 批次 | 条目 | 理由 |
|---|---|---|
| B1 更新链路 | S1-001（代码侧回退 + 发布侧补字段）、S1-002 | 唯一 P1；改动局部、可测 |
| B2 数据保全 | S1-003（`HasUserDocuments` 加两个文件） | 一行级改动，消除不可逆删除面 |
| B3 静默失败可见化 | 新增 `UiDispatch.FireAndForget` + 迁移 S3-01/S3-05/S5-01/S5-02/S6-01 | 一次投入消解 6 条 |
| B4 泄漏与配对 | S1-007、S3-12、S6-07、S6-09、S8-03、S4-08 | 局部 `finally`/`Dispose` 补齐 |
| B5 存储与并发 | S2-06、S2-08、S2-10、S2-11、S2-12 | 加锁/取消检查顺序，回归面小 |

### 5.2 需要设计决策（先出方案再动）

| 条目 | 决策点 |
|---|---|
| S8-01 | 加 `App` 级聚合 flush（保持 P3）**或** 把 `IWidgetContent.OnDeactivated` 升级为异步契约（架构级，影响 8 个实现） |
| S3-03 | 快照/投影字段集是否改为单一 record 承载 |
| S6-05 | 两套屏幕坐标原点定义收敛到哪一套 |
| S2-01 | 修 `WaitAsync` 死分支（改 `try/catch TimeoutException` + 保证 `Stop()`）是否同时把 `TryStart`（同步版）与 `TryStartAsync` 合并 |

### 5.3 观察项（不立案，进台账观察区）

46+ 条观察项集中在：S7 的依赖属性/指针捕获配对（19 条，均已被现有守卫覆盖）、S8 的 Music `async void` 无 try/catch（依赖下游 catch 兜底）、S3 的 `GroupTitle_DropCompleted` 把 `DropResult.None` 当拆分意图（待实机验证）。**下一轮若同一观察项二次出现，升级为立案。**

---

## 6. 复核与降级说明

详见 `docs/quality/rounds/round-18/LEAD-VERIFICATION.md`。要点：

1. **S1-001 维持 P1**：线上 `stable.json`（2026-10-27 抓取，version 1.5.9）确有 `arm64DownloadUrl`、**无 `arm64Sha256`**；代码 `AppUpdateService.cs:897-898` 无空值回退、`:249-261` 因此判 `InvalidManifest`；`IsManifestUsable` 不校验 `Sha256`，可排除「清单门」误判。
2. **S2-01 由 P1 降 P2**：`WaitAsync(TimeSpan)` 超时抛 `TimeoutException`（死分支成立），但两个调用方 `GlobalHotkeyService.cs:210-234` 与 `SearchHotkeyService.cs:183` 都有 `catch (Exception)` 兜底，且下一次 `TryStartAsync` 开头的 `Stop()`（`:246`）会作废迟到线程 → 后果是「该次注册不可用 + 钩子短暂残留」，非崩溃。
3. **S6-01 / S5-01 / S5-02 由 P1 降 P2**：`App.xaml.cs:6986-6991` 无条件 `e.Handled = true`（先置位再判断启动期），`async void` 逃逸不终止进程，用户看到「点了没反应」。分段报告「可致进程崩溃」的措辞在总报告更正。
4. **S2-07 由 P2 降 P3**：`Path.GetInvalidFileNameChars()` 含 `\` `/`，无法构造多级回溯，`widgets/../todo.json` 落在数据根且无同名消费者。
5. **S8-01 同意分段自降 P3**：写盘走无 `_isDisposed` 守卫的纯转发，正常关窗仍落盘；对外禁止表述为「关窗丢数据」。

---

## 7. 未覆盖空白（下一轮必须补）

| 空白 | 规模 | 影响 |
|---|---|---|
| `src/DeskBox/Controls/WidgetShell.xaml.cs` | 5,904 行 | 所有内容宿主的宿主，S8 段只做模式扫描，其自身状态机未核对 |
| `src/DeskBox/Models/` 下 55 个文件 | 仅模式扫描 | 序列化契约只抽检了 `AppSettings`/`MsnWeatherResponse`/`AppUpdateManifest` |
| `WidgetGroupTitleSwitcher.Tabs.cs`(789)、`WidgetTitleIcon.xaml.cs`(501)、`Models/DesktopOrganizationModels.cs`(327) | 未深读 | S8 段空白 |
| 实机待证 | Music `async void` 逃逸、`GroupTitle_DropCompleted` 误拆 | 需运行验证（本轮禁止） |
| 13 语言 `Strings/*.json` 键一致性 | 未校验 | S8-04 的修法依赖（属修复阶段验证项） |
| `src/DeskBox/Helpers/ShortcutNativeBackend.cs`(1,112) + `Helpers/ShellContextMenuProxy.cs`(908) | 未深读 | S10 段最大空白，两个 COM/P-Invoke 密集区 |
| `native/deskbox-thumbnail-proxy/src/main.rs` 剩余约 2,380 行 | 只读头部 | 独立进程、不跨 ABI（菜单/主题绘制） |
| `App.Aot*Smoke.cs` 30 个（约 13,000 行） | 只深读 1 个片段 | AOT 冒烟自身逻辑与断言强度 |
| `App.xaml.cs` 剩余约 5,300 行 + `App.Tray.cs` 剩余约 1,300 行 | 未读 | widget 菜单、托盘定位 |

---

## 8. 台账与 TODO 同步

- 缺陷台账：`docs/quality/defect-ledger.md` 的 `## round-18` 节，**89 条全部录入**（按 `R18-S{n}-nn` 编号，含级别与状态列）。
- 全量任务清单：同节 `### round-18 整改批` 表（B1–B6 批次）+ `### round-18 新增高价值候选` 表（B7–B10）。
- 修复方案：`docs/quality/rectify/R18-remediation-plan.md`（v1，待独立复核后定稿）。
- 下一轮：Round 19 十路审查，**不信任本轮任何结论**，重新从代码出发；本轮所有「未覆盖空白」（§7）作为 Round 19 的必读清单。
