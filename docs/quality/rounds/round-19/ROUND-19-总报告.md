# Round 19 总报告（十路专项静态审查）

- 汇总人：Lead
- 审查方式：10 个独立 SubAgent 分域纯静态审查（只读 + grep/Select-String），未运行应用、未执行 build/test、未修改源码
- 输入：`docs/quality/rounds/round-19/` 下十份分报告（S1–S10）
- 复核：Lead 对全部 P1 与关键 P2 逐条回读源码复核，结论见 `LEAD-VERIFICATION.md`

---

## 0 摘要

**立案 115 条**：P0 = 0，**P1 = 1**，P2 = 34，P3 = 80（分段原始立案 115 条中，4 条 P1 经 Lead 复核降为 P2，5 条 S3 条目原文未标注级别，已按证据补标为 3×P2 + 2×P3）。

**一句话结论**：本轮没有任何"正常使用路径上必然崩溃或必然丢数据"的 P0/P1，唯一存留的 P1 指向**"远端备份侧的静默降级"**——云备份"未校验通过的上传仍按最新执行保留删除"，连续若干次后远端仅剩坏快照。原 P1 的 `WidgetManager` 删除路径丢弃 `SaveAsync` 返回值（`R19-S2-01`）经复核降为 P2：触发需一次写盘失败，且用户本意就是删除该 Widget。P2 的分布重心从 Round 18 的"窗口生命周期"转向**持久化与恢复语义**：S8 六条里有五条、S10 四条里有三条都在同一个机制上——`ResilientJsonStore` 把"反序列化回调内的任意异常"等同"文件损坏"，于是一次局部形状异常就把整份设置/布局/Todo 隔离回滚。

**与 Round 18 的关系**：R18 的 89 条里，跨段共性 C-1（`async void` 生命周期钩子无退出屏障）本轮以更精确的形态复现（S6-01 内容层无 `Dispose` 期 flush 契约、S5-13 过渡内容不调 `OnDeactivated`），说明上一轮的"接口契约级"修法尚未落地；C-3（`Handled = true` 吞掉未观察异常）在本轮继续掩盖多处缺陷（S6-04/S6-05/S3-01 的"静默"都靠它成立）。

---

## 1 分段立案与覆盖率

| 段 | 域 | 立案 | P1 | P2 | P3 | 深读规模 |
|---|---|---|---|---|---|---|
| S1 | 数据安全与更新链路（更新/备份/归档/传输/监视/自动整理/云备份/Updater） | 12 | 1→2* | 5 | 6 | 11,363 行（+跨边界 ≈400） |
| S2 | Widget 管理与窗口会话 | 10 | 0 | 2 | 8 | 全文覆盖 WidgetManager 族 + 会话 |
| S3 | Views 与应用主壳 | 5 | 0 | 3 | 2 | 主壳全文 + `WidgetWindowBase.Collapse.cs` 定点 |
| S4 | ViewModels | 16 | 0 | 4 | 12 | 逐行 + grep 穷举调用点 |
| S5 | Controls 根层与内容宿主 | 15 | 0 | 1 | 14 | 宿主与壳全文，40 个控件仅扫描 |
| S6 | WidgetContents | 14 | 0 | 6 | 8 | 10,450 行 / 73 文件 |
| S7 | Services 与 Helpers | 10 | 0 | 2 | 8 | 上下文菜单/缩略图/图标族定点 |
| S8 | 持久化与序列化 | 11 | 2→0* | 3→5* | 6 | 存储族全文 |
| S9 | 原生层（Rust/互操作） | 11 | 0 | 2 | 9 | 原生层全文 + ABI 契约核对 |
| S10 | 契约、Helpers 与同步 | 11 | 1 | 3 | 7 | 12 段并发/缓存族全文 + 13 语言文件全量比对 |
| **合计** | | **115** | **1** | **34** | **80** | — |

\* S1-01 由 P1 降 P2（超时路径的未捕获异常被 `Handled = true` 吞掉，不崩溃也不提示）；S8-01/S8-02 由 P1 降 P2（触发需"外部损坏但可解析"的本地文件，非正常流程）；S2-01 由 P1 降 P2（触发需一次写盘失败，且用户本意即删除该 Widget，后果是"删除没落盘 + 空壳 Widget 回归"而非意外数据丢失）。

**未达声明深读量的段**：S5（`ContentWidgetWindow.NativeDragDrop.cs` 2055 行仅抽样、`Helpers/WidgetTextShadow.cs` 844 行与 `Services/Localized.cs` 338 行未读）、S1（`FileService.cs` 全文、`OrganizerService`、`SettingsService` 反向锁序、`WebDavBackupTransport` 未深读）、S10（`IconHelper.cs` 2,705、`ShortcutNativeBackend.cs` 1,112、`ShellThumbnailProxy.cs` 977、`ShellContextMenuProxy.cs` 908 仅扫描）。

---

## 2 P1 清单（复核后存留 1 条）

### R19-S10-01 · 未通过校验的云备份上传仍被标记成功，并立即执行远端保留删除

- 位点：`src/DeskBox/Services/CloudBackupService.cs:346-371`（判定后无条件继续）、`:720-747`（保留删除）、`:596-616`（`VerifyUploadAsync`，关键判定 `:604`）
- 机制：`VerifyUploadAsync` 在 `entry.Length is null` 时**直接判通过**（注释 `:601-603` 明写"服务端不报长度则只查存在性、永不标记未校验"）；即使返回 `false`，`:356-369` 的保留清理也与 `uploadVerified` 无关。`ApplyRetentionAsync` 按 `LastModified ?? ParseSnapshotTimestamp` 降序 `Skip(RetentionCount)` 删除尾部 —— 刚上传的坏快照因"最新"被保留，**被删的是唯一完好的旧快照**。
- 复核：Lead 逐行确认三处代码与报告一致；`MarkSuccessAsync(options, uploadVerified)` 只把 `uploadVerified` 用于提示/日志。
- 影响：连续 `RetentionCount` 次"HTTP 成功但内容被截断/被同名旧对象顶替"的上传后，远端只剩坏快照，且好快照由本机自己删除。
- 修法方向：①`uploadVerified == false` 时跳过保留删除；②`entry.Length is null` 归为"未校验"而非"通过"；③把"降级成功"状态透出 UI。

---

## 3 P2 清单（33 条）

### 3.1 持久化与恢复语义（S8 5 条 + S10 1 条，本轮最集中）

| 编号 | 结论 |
|---|---|
| R19-S8-01 | `settings.json` 的 `widgets` 数组含 `null` 元素 → 归一化链空引用 → 整份设置回默认、盖当前 schema 并覆盖原文件 |
| R19-S8-02 | `TodoWidgetStore` 把 `Normalize` 放进反序列化回调，`NormalizeSortOrders`/`NormalizeRecurrenceSeriesIds` 对 `null` 元素与重复 `Id` 抛异常 → 整份 Todo 被隔离为 `.corrupt-*` |
| R19-S8-03 | `ResilientJsonStore` 把"回调内任意异常"等同"文件损坏"，且隔离文件只留 2 份 —— 回调边界缺语义区分 |
| R19-S8-04 | 持久化文档中的未知枚举字符串无统一降级：`WidgetKind`/`ScreenBindingMode` 降级，`ViewMode`/`SortMode` 直接抛 → 整份布局被隔离回滚 |
| R19-S8-05 | 设置恢复默认后立刻把 `SchemaVersion` 盖成当前值并置 `HasResolvedInitialFileWidgetSetup` —— 迁移不再重放，救回文件也无法被正确迁移 |
| R19-S10-02 | `SettingsMigrationService.cs:600` 裸取 `WidgetTopologyLayouts.Count`，v12+null → 迁移链**永久停在 v12** |

### 3.2 更新与备份（S1 5 条）

| 编号 | 结论 |
|---|---|
| R19-S1-02 | 备份库存枚举用 `SingleOrDefault` 找 `manifest.json`，重复条目抛 `InvalidOperationException` → 一个坏归档让整页库存失败（同根 DEF-104 只修了解包侧） |
| R19-S1-03 | 目录监视重连走 `StartAsync` → `Stop()` 清零 `_reconnectAttempt` → 指数退避永远停在 2 秒 + 日志洪水 |
| R19-S1-04 | `_pendingChanges` 在持续事件下无上限增长（250 ms 防抖窗口内事件间隔始终更短） |
| R19-S1-05 | 归档直接以最终名 `FileMode.CreateNew` 写出，失败留不可读半成品（对比备份服务的 tmp + rename） |
| R19-S1-06 | 云备份保留策略按 `LastModified` 排序，跨设备配置同一远端时互相删除对方快照 |

### 3.3 窗口/会话/控件宿主（S2 1 条 + S5 1 条 + S3 3 条）

| 编号 | 结论 |
|---|---|
| R19-S2-02 | 池线程序列化 `_settings` 的同时另一线程对 `Widgets`/`WidgetGroups` 做原位增删 → 序列化读到中间态 |
| R19-S2-01 | `DeleteWidgetAsync` 用 `SaveAsync()` 持久化（`WidgetManager.cs:2274`）——该方法只返回 `Task`、内部把 `SaveToFileOnlyAsync()` 的 `bool` 吞掉，调用方无法感知写盘失败；而 Glance/Todo store 已在 `:2246`/`:2260` 删除、`finally` 仍释放墓碑 → 失败时"配置未落盘、数据已删"，重启后出现空壳 Widget 且无提示（`_hasPendingSave` 保持 1，后续保存会重试，故影响面有限） |
| R19-S5-01 | 内容宿主初始提交失败时回滚漏 `_clearContent()`（catch 内 `outgoing is null` 分支只 dispose）→ 已释放内容的 View 仍在视觉树被路由/布局/自动化访问 |
| R19-S3-01 | 未观察异常统一 `Handled = true` 静默吞掉（与 R18 C-3 同根，本轮由 S3 从主壳侧再确认） |
| R19-S3-02 | `ShowInfoDialogAsync` 的等待语义（关闭/重入） |
| R19-S3-03 | `RestoreDefaultPreferencesAsync` 的失败收口 |

### 3.4 ViewModels（S4 4 条）

| 编号 | 结论 |
|---|---|
| R19-S4-01 | Todo 跨 00:00 的分日边界（窗口常开必然发生） |
| R19-S4-02 | 早退分支跳过下一次重复项插入（`TodoWidgetViewModel.cs:773-783` vs `:810-829`） |
| R19-S4-03 | `RefreshAsync` 与 `InitializeAsync` 的等价性导致重复初始化副作用 |
| R19-S4-04 | `UndoLastAction` 以整表快照恢复（`EditingAndUndo.cs:261-297`），会覆盖快照之后的并发改动 |

### 3.5 WidgetContents（S6 6 条）

| 编号 | 结论 |
|---|---|
| R19-S6-01 | 内容层无 `Dispose` 期 flush 契约（R18 C-1 的接口级形态） |
| R19-S6-02 | 笔记保存失败静默（无 UI 反馈） |
| R19-S6-03 | 保存闸门无取消/超时 |
| R19-S6-04 | 缩略图 `async void` 逃逸（`IconHelper.GetIconAsync` 抛出时无人观察） |
| R19-S6-05 | 原始异常文本直推 toast |
| R19-S6-06 | 剪切态从不失效（UI 说谎，无数据损失） |

### 3.6 原生层与 Helpers（S7 2 条 + S9 2 条 + S10 2 条）

| 编号 | 结论 |
|---|---|
| R19-S7-01 | `ShellContextMenuProxy.Prewarm` 在 gate 之外 `DisposeServer` → 预热句柄与并发取用竞争 |
| R19-S7-10 | `Win32Helper` 的 `DEVMODE` 结构声明与系统布局不一致（R18 已立案，本轮 S7 独立复现并给出 68 vs 188 的字节证据） |
| R19-S9-01 | `JumpListNativeMethods` 的 `bool` 返回被 P/Invoke 读成 HRESULT 语义反转（`RESULT` 非 0 即 true） |
| R19-S9-02 | `lpDirectory` 用 UTF-8 传参，目标 API 期望 ACP |
| R19-S10-03 | 延迟拖放：先写完成回执、再发现导入忙，删文件后不回写回执 |
| R19-S10-04 | 剪贴板 `PreferredDropEffect` 二次 `SetClipboardData` 失败后静默降级 |

---

## 4 P3 分布（80 条）

| 段 | P3 | 主要主题 |
|---|---|---|
| S1 | 6 | 传输会话注册表、恢复标记顺序、事件订阅隔离、命名/文档 |
| S2 | 8 | `HashSet` 抑制嵌套、转移身份 off-by-one、死字段、快照刷新、失败不通知 |
| S3 | 2 | 定时器生命周期、`async void` 漏斗 |
| S4 | 12 | 排序/递归归一化边界、本地化、只写字段、死代码 |
| S5 | 14 | 折叠定时器、画刷分配与死代码、拖拽阈值硬编码、高频日志、CTS/Storyboard 收口 |
| S6 | 8 | 缩略图/图片缓存、详情面板草稿、`Math.Clamp` 反序 |
| S7 | 8 | 图标缓存键、缩略图代理句柄、上下文菜单 COM 引用 |
| S8 | 6 | 未知枚举、`ToDictionary` 重复键、只写字段 |
| S9 | 9 | ABI 出参、Rust 侧错误码、COM 释放时机 |
| S10 | 7 | 快照"最新"定义相反、279 个死键、本地时间命名、默认语言、AOT 冒烟空白、`Localized.s_targets`、STA 看门狗 |

P3 不逐条列表，完整 115 行见台账 `docs/quality/defect-ledger.md` 的 round-19 段与各分报告 §2。

---

## 5 跨段共性（Round 19 版）

- **C-1′（R18 C-1 的延续与细化）**：异步副作用挂在同步生命周期契约上。R18 记为"`async void` 钩子无退出屏障"，本轮落到具体契约：`IWidgetContent` 没有 `Dispose` 期 flush 点（S6-01），宿主在失败回滚时也不通知过渡内容（S5-13），`WidgetManager` 关闭时丢弃写盘任务（S2-01）。**结论：修法必须落在接口层（新增可等待的关闭/flush 契约），逐点加 `await` 是治不住的。**
- **C-2′（R18 C-2 的收窄）**：`ResilientJsonStore` 的"异常即损坏"边界。R18 记的是"持久化异常一律隔离"，本轮证明它的破坏面比预想大：一次局部形状异常（null 元素、未知枚举、重复键）就能把整份设置/布局/Todo 隔离回滚（S8-01…S8-05、S10-02）。**结论：需要"可修复的形状异常"与"真正的文件损坏"两条通道，前者走归一化修复，后者才隔离。**
- **C-3（不变）**：`Handled = true` 的全局吞异常仍是"静默缺陷"的温床（S3-01、S6-04、S6-05、S1-01 的降级依据）。
- **C-4（新）**：**"成功"的语义被传输层污染**。云备份把 HTTP 2xx 当"备份可用"（S10-01），拖放把"已写回执"当"已导入"（S10-03），剪贴板把"第一次成功"当"整体成功"（S10-04）。三处都在"部分成功"时对外宣称成功。

---

## 6 正面结论（本轮确认的健康面）

- 更新链路正向主路径防守扎实：清单域名白名单、SHA256 双段校验、`IsTrustedInstallerDownloadUri` 闸门、还原暂存区 + rollback + 崩溃恢复齐备（S1 复核确认，仅异常/超时路径有缺口）。
- 本地化资源**基本健康**：13 个语言文件键集合 100% 一致（各 3,220 键，缺失 0/多出 0/重复 0/空值 0），占位符集合不一致 0 处，44 处顺序差异经核实全部为自然语序；代码引用但 en-US 缺失的键 0 个；硬编码 UI 文本全仓仅 2 处（按键帽标签）。唯一系统性问题：279 键（8.7%）无任何引用（S10 全量比对）。
- 原生 ABI：Rust 层 panic 不跨 C ABI、出参写入与错误码路径逐条核对通过；`DEVMODE` 是本轮唯一结构体布局不一致（S7-10，与 R18 同条）。
- 反证效率提升：本轮十段合计排除候选 **90+ 条**（S2 13、S3 9、S10 12、S5 6、S1 11、S6/S7/S8/S9 各若干），说明"先构造假设再反向求证"的流程有效，避免了把伪缺陷写进台账。

---

## 7 Round 20 必读空白（下一轮必须补的洞）

1. `src/DeskBox/Controls/WidgetShell.xaml.cs`（5,904 行，R18/R19 两轮都只做模式扫描）——所有内容宿主的宿主。
2. `src/DeskBox/Controls/ContentWidgetWindow.NativeDragDrop.cs`（2,055 行，S5 仅抽样）。
3. `src/DeskBox/Helpers/IconHelper.cs`（2,705）、`src/DeskBox/Platform/ShortcutNativeBackend.cs`（1,112）、`src/DeskBox/Helpers/ShellThumbnailProxy.cs`（977）、`src/DeskBox/Helpers/ShellContextMenuProxy.cs`（908）——原生互操作 + 缓存密集区，P2 高发。
4. `src/DeskBox/Services/FileService.cs` 全文、`OrganizerService`、`WebDavBackupTransport`、`SettingsService` 的反向锁序。
5. `src/DeskBox/Views/WidgetWindowBase.Collapse.cs`（4,964 行，S3 只读约 1/4）。
6. `Helpers/WidgetTextShadow.cs`（844）、`Services/Localized.cs`（338）。
7. 待实机验证项：S6-04 缩略图 `async void` 逃逸、O-S8-01（Music 6 个 `async void`）、S3-01 的静默面。

---

## 8 下一步

1. R19 整改方案（P1 优先 + P2 分批），走独立复核 → 修复 → 门禁（build + 全量测试 + 重启验证）。
2. 台账与本总报告同步；TODO 清单追加第 35 次循环核验。
3. 修复完成后启动 Round 20 十路，重点转向本报告 §7 的空白文件与"接口级契约"类问题。
