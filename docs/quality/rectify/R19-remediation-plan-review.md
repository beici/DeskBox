# R19 整改方案 · 独立复核报告

- 复核对象：`docs/quality/rectify/R19-remediation-plan.md`（135 行，B1–B6 + §4 记录不修）
- 复核方式：**纯静态**。只读源码/文档求证，未运行 `build`/`test`/应用，未修改任何源码、配置或脚本。
- 复核时点：`2026-10-27T07:19:48+08:00`
- 证据口径：`file:line` 以复核时点的工作树为准；方案自身断言以 `docs/quality/rectify/R19-remediation-plan.md:NN` 引用。

## 复核快照（先读这段，否则下面的行号会被误用）

复核期间**工作树被并发修改**，方案中已有多条被实际实施，行号随之漂移。实测证据：

| 文件 | 最后写入 | 与 HEAD 的差异 |
|---|---|---|
| `src/DeskBox/Services/WidgetManager.cs` | 07:18:04 | +234 / −（含删除路径重构） |
| `src/DeskBox/Services/CloudBackupService.cs` | 07:16:01 | +116 |
| `src/DeskBox/Services/DeskBoxDataBackupService.cs` | 07:12:36 | +63 |
| `src/DeskBox/Controls/WidgetShellContentHost.cs` | 07:12:15 | +9 |
| `src/DeskBox/Services/SettingsService.cs` | 07:12 前后 | +27 |

已落盘（与本方案相关）的 5 项：

1. `R19-S2-01`（B1.1）：`WidgetManager.cs:2282` 已改为 `if (!await _settingsService.SaveCheckedAsync())`，并把 `GlanceWidgetStore/TodoWidgetStore.DeleteForWidgetAsync` 移到保存成功之后（`:2289-2296`）。
2. `R19-S1-06`/B1.2：`CloudBackupService.cs:769 TryCaptureNewestSnapshotNameAsync` + `:797-800 ApplyRetentionAsync(..., protectedName, ...)` + `:822-823` 跳过受保护项；未验证时整体跳过保留（`:368-375`）。
3. `R19-S1-02`（B3）：`DeskBoxDataBackupService.cs:2987+` 改为 `Where(manifest.json).ToList()` + 计数告警取第一份。
4. `R19-S5-01`（B4）：`WidgetShellContentHost.cs:227+` 在 catch 的 `outgoingContent is null` 分支补 `_clearContent()`。
5. `R19-S8-05`（B2）：`SettingsService.cs:980` 恢复分支新增 `PreserveSettingsFileBeforeDefaults()`。

**结论的适用边界**：本报告评审的是**方案文本**（这是被复核的交付物），并在每条标注树内状态。由于树在动，**任何行号都不具备长期可复现性**；建议先 `git stash`/切分支把版本 pin 住，再把本报告当作 diff 的验收清单。

---

## 0. 结论摘要

| 批次 | 结论 | 一句话理由 |
|---|---|---|
| B1（2 条） | **有条件通过** | B1.1 的修法 API 在方案里不可编译（`SaveToFileOnlyAsync` 是 `private`），且副作用顺序只搬了两处、漏两处；B1.2 的保护对象与排序方向与代码相反（代码是降序、末尾是最旧），"已验证"标记在传输层不存在。 |
| B2（6 条） | **有条件通过（含 1 条误报）** | S8-01/S10-02 成立但 S8-01 把两层不同类型混成一条；S8-05 位点写错（恢复分支不写盘）；**S8-02 是误报**，两条修法无的放矢；S8-04 无位点，不可复核。 |
| B3（5 条） | **有条件通过** | S1-02/S1-05 成立；**S1-03 描述与修法双重错误**（退避本来就封顶，`BeginReconnect(resetAttempt:)` 已存在）；S1-04 的 4096 与既有阈值 64 差两个数量级；S1-06 按"设备前缀"过滤不可行。 |
| B4（8 条） | **有条件通过** | **S2-02 的"锁内浅拷贝"修法无效**（拷贝仍在锁内枚举同一活 `List<T>`）；S3-02 范围过窄（6 处 `ShowAsync` + 1 处 fire-and-forget）；S3-03 判据错（不是异常，是丢弃 bool）；S5-01/S4-02 可直接实施。 |
| B5（6 条） | **有条件通过** | **S6-01 的"新增可选接口"在同步宿主上兑现不了**（`DisposeContent` 是同步方法）；S6-02 与既有失败 UI 重复；S6-03 会打破 AOT 冒烟断言；S6-04/05/06 成立。 |
| B6（6 条） | **驳回** | **S7-10 与 S10-03 的修法本身是错的**：188 是当前错误尺寸（原生 220），"改用 `Marshal.SizeOf` 校验"正是现状；S10-03 的事后回写回执违反异步协议，且评级应为"高"（可致数据丢失）。其余 4 条成立。 |
| §4 记录不修（3 条） | **通过** | 三条都同意延后；仅"影响 8 个实现"应更正为 **11 个实现者**。 |

**阻断项（必须先改方案才能实施）：10 条** —— B1.1、B1.2、B2/S8-02、B2/S8-04、B3/S1-03、B3/S1-06、B4/S2-02、B5/S6-01、B6/S7-10、B6/S10-03。

---

## 1. 逐批问题清单

### B1 数据丢失与备份安全（2 条）

| 编号 | 问题 | 证据（file:line） | 建议改法 |
|---|---|---|---|
| B1.1-a | 方案把缺陷描述成"丢弃保存任务"，实际**已经 `await`**；真正的缺陷是丢弃 `bool` 返回值 + 无条件假成功日志 | 复核时 `WidgetManager.cs:2282`（已改）；HEAD 版为 `await _settingsService.SaveAsync();`，随后无条件 `App.Log("Widget delete persisted")`；`SaveAsync` 失败不抛异常，见 `Services/SettingsService.cs:1104-1116` | 方案改为"检查保存结果"，删掉"丢弃任务"的措辞 |
| B1.1-b | **修法不可编译**：方案要求 `await _settingsService.SaveToFileOnlyAsync()`，该方法 `private` | `Services/SettingsService.cs:1148 private async Task<bool> SaveToFileOnlyAsync()` | 改用 `SaveCheckedAsync()`（`SettingsService.cs:1123-1137`）；其 XML 注释 `:1118-1122` 正是本场景："Transactional callers use this before retiring a live surface so a disk failure can still roll back safely" |
| B1.1-c | 副作用顺序只搬了 Glance/Todo 两处，**漏掉快捷方式与图标资产**；保存失败时它们已被删，widget 却在磁盘上 → 下次启动"widget 还在、图标没了/快捷方式没了" | `WidgetManager.cs:2231 RemoveMappedWidgetShortcut(config);`、`:2234 WidgetTitleIconAssetStore.Current.DeleteWidgetAssets(config.Id);` 均早于 `:2282` 的保存 | 三处一起搬到保存成功之后；或接受不一致但记日志并纳入下次启动自愈（明确写清取舍） |
| B1.1-d | 方案要求"失败保留墓碑 + UI 反馈"，树内只做到日志；且 `finally` 无条件移除墓碑 → 失败后本次会话 UI 已消失、下次启动"复活"（幽灵删除），用户无感知 | `WidgetManager.cs:2300-2307 finally { _deletedWidgetIds.Remove(widgetId); }`（`:2286 return` 也走 finally） | 要么保留墓碑到成功为止，要么接受"复活"但必须给用户可见反馈（本地化 toast/对话框） |
| B1.1-e | "可选重试一次"是新增逻辑且**无收益**：写盘失败的主因是 schema 拒写（不可重试） | `SettingsService.cs:1160-1183` 记录 `LastPersistenceFailure` 后 `return false`；`SaveCheckedAsync`（`:1123-1137`）无内建重试 | 删掉重试项，改为"失败即提示 + 保留数据" |
| B1.1-f | 保存成功后 `DeleteForWidgetAsync` 抛异常 → 设置已删、数据残留（孤儿），无补偿路径 | `WidgetManager.cs:2289-2296` 无 try/catch | 吞异常并记日志（数据残留可接受；不要回滚已提交的设置） |
| B1.2-a | `CloudBackupRemoteEntry` **无任何"已验证"标记**，方案自己也承认；因此"永不删除最近一次已验证快照"缺少判据 | `Services/ICloudBackupTransport.cs:41-45`（Name/Length/LastModified/IsCollection） | 见 §3.1 的替代机制 |
| B1.2-b | "按 LastModified 排序后**保留末尾一个**已验证项"方向相反：排序是 `OrderByDescending`，末尾是**最旧** | `CloudBackupService.cs:734`（HEAD 版行号）`OrderByDescending(e => e.LastModified ?? ParseSnapshotTimestamp(e.Name) ?? MinValue)`；`:739 Skip(Math.Max(1, RetentionCount))` | 改为"保护 `snapshots[0]`（最新）以及最近一次已验证项"；注意 `Skip(Math.Max(1,...))` 已保证最新项不被删，所以对"最新"再加保护是冗余的 |
| B1.2-c | 方案第 4 点"复用现有 `UploadUnverified` 字段在 UI 区分"是**已有实现**，不是改动 | `CloudBackupService.cs`（`CloudBackupRunCompletedInfo` 的 `UploadUnverified`）；`App.xaml.cs:4288`；`Views/SettingsWindow.CloudBackup.cs:97`；键 `Settings.CloudBackup.UploadUnverified.Title/.Body` 13 语言各在 `Strings/*.json:2872-2873` | 从修法里删掉，避免实施者以为要加 UI（会误触发 13 语言改动） |
| B1.2-d | 方案第 43 行有**编辑残留断句**，语义不完整 | `docs/quality/rectify/R19-remediation-plan.md:43`（"把其中最旧的… 改为保留该清单中最新一项的名字"） | 重写该行 |
| B1.2-e | 树内实现与方案写法不同（"未验证则整体跳过保留" vs 方案"protectedName 永不删"），两者都合理但**必须统一**，否则 §6 实施记录与代码对不上 | `CloudBackupService.cs:368-375`（跳过保留 + 日志）、`:379-381`（传 protectedName）、`:822-823`（跳过受保护项） | 方案按树内实际写法回填 |

### B2 设置/布局/Todo 加载链（6 条）

| 编号 | 问题 | 证据（file:line） | 建议改法 |
|---|---|---|---|
| B2/S8-01-a | 成立，但方案把**两层不同类型**混在一条：`AppSettings.Widgets` 是 `WidgetInstance`，`WidgetLayoutStore` 里是 `WidgetLayoutEntry` | `Services/WidgetGroupSettings.cs:99`（`settings.Widgets.Where(w => !deletedWidgetIds.Contains(w.Id))`，无 null 过滤）、`:167-168`；`Services/WidgetLayoutStore.cs:279-308 NormalizeStructure` 只修 null **列表** | 拆成两条：①`AppSettings.Widgets` 元素级过滤；②布局文件元素级过滤。分开写才不会改错层 |
| B2/S8-01-b | 崩溃点在**布局采纳之前**，所以"先修布局层"是错的顺序 | `SettingsService.cs:900 NormalizeWidgetContentSettings`（内部 `WidgetGroupSettings.Normalize`，`:2769`）早于 `:931-932 Layout.LoadAsync` | 先修 `WidgetGroupSettings.Normalize`（`:70`）的入口过滤即可阻断进入恢复分支 |
| B2/S8-01-c | `:2785 foreach` 加空判只是止血；同一函数 `:2779 RemoveAll(w => w.WidgetKind == ...)` 也是 NRE 点 | `SettingsService.cs:2779`、`:2785` | 在归一化入口一次性剔除 null，函数内不再逐点判空 |
| B2/S8-02 | **误报**：null 过滤与重复 Id 去重**已存在**，方案两条修法无的放矢 | `Services/TodoWidgetStore.cs:314-326` 先 `Where(item => item is not null …)` + `GroupBy(item => item.Id, StringComparer.Ordinal)` + `OrderBy(SortOrder).ThenByDescending(UpdatedAt)`，**之后**才 `:328 NormalizeRecurrenceSeriesIds`、`:329 NormalizeSortOrders`；因此 `:446-456 ToDictionary(item => item.Id)` 的重复键异常与 `:504-510 items[index].SortOrder` 的 NRE 在当前路径**不可达** | 撤销本条；若只想改异常归因（Normalize 抛错被当成"文件损坏"），把 Normalize 移出反序列化回调是 P3，不必占 B2 |
| B2/S8-03 | 方向对，但"隔离份数 2→3"与"语义分流"无关，属凑数改动 | `Services/ResilientJsonStore.cs:203-204 IsTransientReadFailure`（已区分 IO/权限）、`:104-115`、`:120-127`、`:154-166`、`:526-539 QuarantineCorruptFile`、`:547 MaxQuarantinedCopiesPerStore = 2` | 分流只需在 catch 里排除 transient（复用现有 helper）；份数改动并入 §4 第 3 条，避免"半改" |
| B2/S8-04 | **无位点，不可复核**（方案未给 `file:line`） | `docs/quality/rectify/R19-remediation-plan.md:55` 只有条目名；仓内源生成序列化见 `SettingsService.cs:1376-1379` | 先定位 `ViewMode`/`SortMode` 的属性与 JSON 上下文（含默认值策略），再写修法 |
| B2/S8-05 | 修法方向对，**位点写错**：恢复分支不写盘，"覆盖前备份"在该分支无对象可备份 | `SettingsService.cs:976-1015` 全程无 `SaveToFileOnlyAsync` 调用；真正覆盖发生在 `:973`/`:1107`/`:1126`/`:1453` | 改为"在默认档可能被持久化之前复制当前磁盘字节"，落点 `:980`（树内已如此：`PreserveSettingsFileBeforeDefaults()`）；不要放进 `SaveToFileOnlyAsync` 锁内（`:1150` 之后），那时 `.bak` 轮转（`ResilientJsonStore.cs:280-284`）可能已覆盖原字节 |
| B2/S8-05-b | 新增 `.recovery-*` 副本**没有修剪路径**：现有修剪只认 `.unreadable-*` | `ResilientJsonStore.cs:49 GetBackupPath` 只认 `.bak`；`:260-266` 只修剪 `{storePath}.unreadable-*` | 自管修剪（保留 N 份），并确认命名不会被当成 `.bak`/`.unreadable-*` 参与恢复 |
| B2/S10-02 | 成立 | `Services/SettingsMigrationService.cs:600` `if (settings.WidgetTopologyLayouts.Count == 0)`；迁移在 `:871 RunMigrationsOnCopy`，早于 `:901 NormalizeWidgetTopologyLayouts` | `?.Count ?? 0`；同批 grep 其余 `WidgetTopologyLayouts.` 直接成员访问 |

### B3 文件监视/归档/云备份保留（5 条）

| 编号 | 问题 | 证据（file:line） | 建议改法 |
|---|---|---|---|
| B3/S1-02 | 成立（树内已落地）；但"多份 manifest"本身是可疑备份，静默取第一份会掩盖损坏 | `Services/DeskBoxDataBackupService.cs:2988-2989`（HEAD 版 `SingleOrDefault`）；catch 过滤器 `:3017` 不含 `InvalidOperationException`，异常会逃出该方法 | 保留树内的"计数 + 日志 + 取第一份"，但把"多份 manifest"升级为"该备份标记为可疑"，不要静默 |
| B3/S1-03-a | 描述不成立：退避**本来就封顶**在 `ReconnectPlateauSeconds` | `Services/FolderWatcherService.cs:884-887 Interval = TimeSpan.FromSeconds(Math.Min(ReconnectPlateauSeconds, ReconnectBaseDelaySeconds * Math.Pow(2, attempt - 1)))`，`:60 ReconnectPlateauSeconds = 180` | 删掉"退避真正递增到 ReconnectPlateauSeconds"这句；真实缺陷只是 `:631` 清零导致永远 `attempt=1` |
| B3/S1-03-b | 修法重复发明：`BeginReconnect(path, resetAttempt)` **已存在** | `FolderWatcherService.cs:838-856`（`:849-852 if (resetAttempt) _reconnectAttempt = 0;`）；调用点 `:272`（`resetAttempt: true`）、`:319`（不重置） | 改为：删 `Stop()` 里的 `:631 _reconnectAttempt = 0`，给 `StartAsync` 加 `bool resetReconnectAttempt = true`，重连路径（`:955`）传 `false`；成功分支 `:326-330` 已负责正常归零 |
| B3/S1-04 | 成立，但**数值与既有阈值冲突**（4096 vs 64，差两个数量级） | `FolderWatcherService.cs:53 MaxBufferedChangesBeforeReload = 64`、`:994 _pendingChanges.Add`、`:995-998` 只置 `_requiresFullReload` 不停止累加、`:1044 Clear()`、`:1049 if (batch.Changes.Count == 0 && !batch.RequiresFullReload) return;` | 达到 `MaxBufferedChangesBeforeReload` 时直接 `Clear()` 并置 `RequiresFullReload = true`（语义已表达"这批被放弃"），不新增常量 |
| B3/S1-05 | 成立，行号偏移：`WriteZip` 从 `:81` 起，方案写的 `:86-94` 只是其中一段（且那段有异常缩进） | `Services/ArchiveZipService.cs:81-94` 直接 `new FileStream(zipPath, FileMode.CreateNew, ...)`；外层 `:46-79 CompressAsync` 用 `Task.Run` + `FileService.GetAvailablePath`（`:62-66`） | tmp + rename；`PersistenceFileMutations` 的可见性**未能证实**（未读该类），实施前先确认可复用，否则自写 `File.Move` |
| B3/S1-06 | "只删带本机 8 位后缀的快照"不可按"前缀"实现：设备标识是**后缀**，且大小写/位置无锚点 | `CloudBackupService.cs:646-650 BuildRemoteSnapshotName()`，`:648 deviceSuffix = DeviceIdentity.Id is { Length: >= 8 } id ? id[..8] : "nodevice"`；`:652-654 IsSnapshotName`、`:661-666 IsSafeSnapshotBasename`（不做前缀判断） | 见 §3.3 |

### B4 会话/设置窗口/ViewModels（8 条）

| 编号 | 问题 | 证据（file:line） | 建议改法 |
|---|---|---|---|
| B4/S2-02 | **修法无效**：`Settings` getter 返回活对象，`_lock` 内浅拷贝仍在锁内枚举同一个 `List<T>`，`InvalidOperationException("Collection was modified")` 照旧 | 6 处原位增删 + 14 处原位改（`docs/quality/rounds/round-19/S2-Widget管理与窗口会话专项审查报告.md:178-207`）；序列化侧 `SettingsService.cs:1328 lock (_lock)` + `:1376-1379` | 要么给 mutator 加锁，要么 `Settings` 返回快照且变更走 service API；本条应为**高**并单独立项 |
| B4/S5-01 | 成立，描述与行号一致；树内已按此修 | HEAD 版 `Controls/WidgetShellContentHost.cs:226-244` catch 的 `outgoingContent is null` 分支缺 `_clearContent()`；复核时 `:227+` 已补 | 保留树内改法；`_clearContent` 对 null 的语义未读，实施时确认（与 `:356` 同入口即可） |
| B4/S3-02 | 范围过窄：不止 `ShowInfoDialogAsync`，同文件还有 5 处直接 `ShowAsync()`；另有 fire-and-forget 调用点 | `Views/SettingsWindow.DataTools.cs:418-434`（无闸门）、`:67`、`:107`、`:145`、`:163`、`:415`；`Views/SettingsWindow.StorageAndUpdates.cs:299 _ = ShowInfoDialogAsync(...)` | 在统一 helper 上加 `SemaphoreSlim(1,1)` + `XamlRoot` 判空；`_ =` 改为 await 或 `RunAsync` 包裹（否则异常不可观测） |
| B4/S3-03 | 判据错：不是"失败没日志"，而是**丢弃 bool**，无异常可捕 | `ViewModels/SettingsViewModel.PreferenceCommands.cs:92 await _settingsService.SaveAsync();`（返回 bool）；`SettingsService.cs:1104-1116` | 检查返回值 + 用户可见反馈（"恢复默认未能写入磁盘"）；仅补日志不足 |
| B4/S4-01 | **位点缺失，未能证实**；仓内只有 `DateTime.Today` 的两处使用 | `ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs:501`、`:517` | 补位点与失败场景（跨日不刷新/重复提醒），否则不可复核 |
| B4/S4-02 | 成立 | `ViewModels/TodoWidgetViewModel.cs:773-783`：`changedItem` 在 `Items` 中找不到时 `:782 return;`，跳过 `:810-829` 的 `insertedItem` 插入块 | 改为"只跳过 changed 合并、继续插入" |
| B4/S4-03 | **位点缺失，未能证实** | `docs/quality/rectify/R19-remediation-plan.md:84` 无 `file:line` | 补位点；抽公共实现前先证明 `RefreshAsync` 与 `InitializeAsync` 真同构 |
| B4/S4-04 | 应降级（见 §3.4） | `ViewModels/TodoWidgetViewModel.EditingAndUndo.cs:261-297`（`:279 Items.Clear()` + `:280-283` 重建，丢弃快照后新增项，`:295 await SaveAsync()` 把丢失写盘） | 先做 5 行补丁，不重写撤销机制 |

### B5 内容层保存与反馈（6 条）

| 编号 | 问题 | 证据（file:line） | 建议改法 |
|---|---|---|---|
| B5/S6-01 | 方案"新增可选接口 `IPendingSaveFlusher` + 在 `DisposeContent` 前调用"**在同步宿主上兑现不了**（见 §3.5）；且实现者是 adapter 不是控件 | `Controls/WidgetShellContentHost.cs:336-382 DisposeContent()` 同步；`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:22/:28` 返回 void；`TodoWidgetContentAdapter.cs:256-268`、`QuickCaptureWidgetContentAdapter.cs:251-264`、`MusicWidgetContentAdapter.cs:137-150` | 见 §3.5 |
| B5/S6-02 | 与既有 UI **重复**：已有可见失败条 + 重试按钮 | `Controls/WidgetContents/TodoWidgetContent.DetailNotesAndSteps.cs:289-293`（`DetailNotesSaveFailure.Visibility = Visible` + 保持编辑态）、`:187 DetailNotesRetryButton_Click` | 撤销本条，或降级为"失败文案本地化"（需 13 语言同步） |
| B5/S6-03 | 成立，但**会打破 AOT 冒烟**；且 `WaitAsync` 在 try 之外，加超时后异常会逃逸 | `TodoWidgetContent.DetailNotesAndSteps.cs:270 await _notesSaveGate.WaitAsync();`（try 从 `:271` 起）；`QuickCaptureSurfaceContent.xaml.cs:1536`；`TodoWidgetContent.AotPersistenceSmoke.cs:147` 断言 `_notesSaveGate.CurrentCount == 1` | 把 `WaitAsync(token)` 移进 try + CTS 超时 + 捕获 `OperationCanceledException`；同步更新 AOT 冒烟断言 |
| B5/S6-04 | 成立 | `QuickCaptureSurfaceContent.xaml.cs:3271-3275`、`:3277-3282` 两个 `async void` 无 try/catch；下游 `ViewModels/TodoAttachmentViewModel.cs:68-87` 只有 finally | 两处 handler 走既有 `RunAsync`（`:3604-3618`）+ 下游补 catch |
| B5/S6-05 | 成立 | `QuickCaptureSurfaceContent.xaml.cs:3056-3115` `RaiseFeedback(ex.Message, …)`；反例 `Helpers/ImportFailureMessagePolicy.cs:5-10`、`FileSurfaceContent.xaml.cs:4822-4848 DescribeImportFailure` | 按异常类型映射本地化键（**13 个 JSON 同步**）；同根点 `:3117-3184` 一并处理 |
| B5/S6-06 | 成立 | `FileSurfaceContent.xaml.cs:42 _cutClipboardPaths`、`:5889`、`:6159`、`:707-769`（只在条目离开时修剪）；`Clipboard.ContentChanged` 在 `Controls/WidgetContents/**` **0 处订阅**；`Services/DeskBoxClipboardWriteScope.cs` 已有写标记且 `FileSurfaceContent.xaml.cs:5861-5863` 调 `MarkWrite` | 订阅 `ContentChanged` 或用既有 scope 标记校验，失效即清空 `_cutClipboardPaths`；粘贴不依赖该字段（`:5914-6051` 每次重读剪贴板），无数据损失 |

### B6 原生层与 Helpers（6 条）

| 编号 | 问题 | 证据（file:line） | 建议改法 |
|---|---|---|---|
| B6/S7-01 | 成立 | `Helpers/ShellContextMenuProxy.cs:249-278`：gate 在 `:255` 取、`:267` 放，catch `:274 DisposeServer()` 在 gate **外** | 用 `bool failed` 标记，在 `Release()` 之前 dispose；并区分"`WaitAsync` 本身抛（未持锁）"的分支不要 dispose |
| B6/S7-10 | **修法错误 + 路径错误**：188 是当前错误尺寸（原生 DEVMODEW = 220），"改用 `Marshal.SizeOf` 校验"正是现状 | 实际文件 `src/DeskBox/Platform/Win32Helper.cs:2631-2658`（方案写 `Win32Helper.cs`，仓内 `Helpers/` 下无此文件）；`:2934 dmSize = (short)Marshal.SizeOf<DEVMODE>()`；`:2936 EnumDisplaySettings(..., ref mode)`；结构体缺 union 的打印部分（`dmOrientation/dmPaperSize/dmPaperLength/dmPaperWidth/dmScale/dmCopies/dmDefaultSource/dmPrintQuality` 共 16 字节 → union 只有 16 而非 24），故 `dmFormName` 之后所有字段相对原生偏移 **−8**：`dmDisplayFrequency` 在 188 结构里位于 184，原生在 192 | 补齐 union 打印成员使 `Marshal.SizeOf<DEVMODE>() == 220`，并断言 `OffsetOf(dmDisplayFrequency) == 192`；输出型 API 还会按原生 220 写满缓冲（当前只分配 188，存在 32 字节越界写） |
| B6/S9-01 | 成立；但修法里的 `Marshal.GetHRForLastWin32Error` **不适用** | `Platform/JumpListNativeMethods.cs:12-15`（`:13 SetLastError = true` 对 HRESULT API 无意义）；`:14 [return: MarshalAs(UnmanagedType.Bool)]` 使 `S_OK(0)→false`、失败 HRESULT→`true`（语义反转）；调用点 `Services/JumpListService.cs:28` 不检查返回值、`:29` 无条件记 "registered" | 返回 `int` 判 `>= 0`；删 `SetLastError`；`:29` 移入成功分支 |
| B6/S9-02 | 成立，但非最小修法 | `native/deskbox-thumbnail-proxy/src/main.rs:1630-1632`（UTF-8 字节当 ANSI）、`:1652-1656`（传入 `lpDirectory`）；`lpDirectoryW` 已填 `:1663-1667`，`CMIC_MASK_UNICODE` 已置 `:1639` | 首选 `lpDirectory: PCSTR::null()`（零分配、零依赖）；确需兼容读 ANSI 的第三方 handler 再按 `CP_ACP` 转换（`windows-sys` 是否已启 `Win32_Globalization` **未能证实**） |
| B6/S10-03 | **评级过低 + 修法违反协议**（详见 §3 与 §4） | `Helpers/NativeDropTarget.cs:1024-1030`（"回执与 EndOperation 已由 worker 先写好"）、`:1087-1099`（忙判定在回执后，`:1097` 后台删物化文件）；worker `Helpers/NativeDropMaterializationWorker.cs:206-207`（按 `job.CompletionEffect` 提交 S_OK）、`:216-220`（回执必须在 EndOperation 之前、在 proxy apartment 线程）、`:230-238`（失败通道） | 见 §4 第 1 条 |
| B6/S10-04 | 成立（无句柄泄漏：失败时 `SetClipboardData` 未接管，`finally` 的 `GlobalFree` 正确） | `Helpers/ShellClipboardHelper.cs:48 EmptyClipboard` → `:60 SetClipboardData(CF_HDROP)` → `:67-72` 第二次失败即 `return false`；此时剪贴板已有 HDROP 而无 Preferred DropEffect（系统按"复制"处理），与 `cut=true` 意图不符 | 回退"仅复制"并提示；`effectHandle` 失败时非零 → `:84-87` 释放正确，无需改 |

### §4 记录不修（3 条）

| 条目 | 结论 | 证据/说明 |
|---|---|---|
| `IWidgetContent.OnDeactivated` 异步化 | 同意延后，但**数量要更正** | `src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:10-60`；实现者 11 个：`WidgetContentAdapterBase.cs:15` + 8 个派生 adapter（Pomodoro/Glance/Music/File/Weather/QuickCapture/Search/Todo）+ `ExistingWidgetContent.cs:10` + `PlaceholderWidgetContent.cs:13`。改契约会动 Abstractions 公共面 |
| `Handled = true` 全局吞异常策略 | 同意延后 | 但 B5/S6-04、S6-05 的修法**不得**顺手改全局 `Handled` 策略，只能"捕获后本地化提示" |
| `ResilientJsonStore` 隔离份数与语义通道 | 同意延后 | 建议把 B2/S8-03 的"份数 2→3"并入本条，避免半改 |

---

## 2. 行号/描述不符清单

| 方案写的 | 实际（复核时） |
|---|---|
| B1.1「`WidgetManager.cs:2274` 丢弃保存任务」 | 该行**已 `await`**；缺陷是丢弃 `bool` 返回值 + `:2275` 无条件假成功日志 |
| B1.1「改用 `SaveToFileOnlyAsync()`」 | `SettingsService.cs:1148` 是 `private` → **不可编译** |
| B1.1「把 Glance/Todo `DeleteForWidgetAsync` 移到写盘后」 | 只覆盖两处；`WidgetManager.cs:2231`（`RemoveMappedWidgetShortcut`）、`:2234`（`DeleteWidgetAssets`）仍在保存前 |
| B1.2「保留末尾一个已验证项」 | `OrderByDescending`（`:734`）→ 末尾是**最旧**；最新是 `snapshots[0]` |
| B1.2「复用现有 `UploadUnverified` 在 UI 区分」 | 已是既有实现（`App.xaml.cs:4288`、`SettingsWindow.CloudBackup.cs:97`、13 语言 `:2872-2873`） |
| B1.2 第 43 行断句 | 编辑残留，句子不完整 |
| B2/S8-01「`WidgetLayoutStore.cs:273-308`」 | 实际 `NormalizeStructure` 在 `:279-308`；且它修的是 `WidgetLayoutEntry`，与 `AppSettings.Widgets`（`WidgetInstance`）不同层 |
| B2/S8-02「Normalize 在 `:504` 重新遍历未过滤列表」 | `TodoWidgetStore.cs:314-326` 已过滤 + `GroupBy` 去重，`:328/:329` 在其后 → **不可达**，本条为误报 |
| B2/S8-04 | 无 `file:line`，不可复核 |
| B2/S8-05「在 `SettingsService.cs:983-989` 覆盖前备份」 | 该分支不写盘；备份应在 `:980`（默认档可能被持久化之前），树内已如此 |
| B3/S1-03「退避真正递增到 `ReconnectPlateauSeconds`」 | `:884-887` 已 `Math.Min(ReconnectPlateauSeconds, …)` 封顶 |
| B3/S1-03「拆 `ResetReconnectState()`」 | `:838-856 BeginReconnect(path, resetAttempt)` 已提供该能力 |
| B3/S1-04「上限 4096」 | 既有阈值 `:53 MaxBufferedChangesBeforeReload = 64` |
| B3/S1-05「`ArchiveZipService.cs:86-94`」 | `WriteZip` 方法体从 `:81` 起，`:86-94` 只是其中一段 |
| B4/S3-02「`ShowInfoDialogAsync` 可重入/取消」（无 file:line） | 定义在 `Views/SettingsWindow.DataTools.cs:418-434`；同文件 `:67/:107/:145/:163/:415` 也直接 `ShowAsync()`；`Views/SettingsWindow.StorageAndUpdates.cs:299` 是 `_ =` fire-and-forget |
| B4/S3-03「失败补日志」 | 无异常可捕：`PreferenceCommands.cs:92` 丢弃 `SaveAsync` 的 `bool` |
| B4/S4-01、S4-03 | 无 `file:line`，未能证实 |
| B5/S6-01「实现者 QuickCapture/Todo/Music」 | 实现者是 adapter（`QuickCaptureWidgetContentAdapter.cs:251-264`、`TodoWidgetContentAdapter.cs:256-268`、`MusicWidgetContentAdapter.cs:137-150`），不是控件 |
| B5/S6-02「补 `RaiseFeedback`」 | 已有 `DetailNotesSaveFailure` 可见失败条 + 重试按钮（`:289-293`、`:187`） |
| B6/S7-10「`Win32Helper.cs:2631-2658`」 | 实际 `src/DeskBox/Platform/Win32Helper.cs:2631-2658`；`Helpers/` 下无此文件 |
| B6/S7-10「union 尺寸（188 字节）」 | 188 是**当前错误尺寸**；原生 DEVMODEW = 220 |
| B6/S7-10「或改用 `Marshal.SizeOf` 校验」 | `:2934` 已在用 `Marshal.SizeOf` —— 这正是缺陷来源 |
| B6/S9-01「`Marshal.GetHRForLastWin32Error` 语义」 | 不适用：HRESULT 返回值本身就是结果，该 API 无 `SetLastError` 语义（`:13` 的 `SetLastError = true` 应删） |
| B6/S10-03「忙判定提前到写回执之前」 | 回执由 worker 写（`NativeDropMaterializationWorker.cs:220`），不在 `NativeDropTarget.cs`；"提前"必须改 worker |
| §4「影响 8 个实现」 | `IWidgetContent` 实现者 11 个 |
| §5「`C:\Users\scrip\.dotnet\dotnet.exe`」 | **实测存在**（无问题）；但当前 `DOTNET_ROOT` 为空，门禁需同时设置 |

---

## 3. 5 处压力测试的结论与替代方案

### 3.1 B1.2「永不删除最近一次已验证快照」是否可落地？

**结论：方案机制不成立，但替代机制可落地且不需要新增持久化字段。**

- `CloudBackupRemoteEntry` 只有 `(Name, Length, LastModified, IsCollection)`（`Services/ICloudBackupTransport.cs:41-45`），**没有** verified 标记。
- 本机侧只有**时间戳**、没有快照名：`MarkSuccessAsync(options, uploadVerified)`（`CloudBackupService.cs:870` 签名）写 `CloudBackupLastSuccessUtcTicks` / `CloudBackupLastFailureUtcTicks` / `CloudBackupLastUnverifiedUtcTicks`，其中 `:894-895` 明确 `uploadVerified ? 0 : now.UtcTicks` 写 unverified。
- 方案要的"上传前 ListAsync 清单取最新一项"树内已实现（`TryCaptureNewestSnapshotNameAsync`，`:769-795`），但它保护的是**上传前的最新项**，不区分该项当初是否已验证。

**替代机制（推荐）**：把"已验证"由**名字 + 本机成功时间戳**推导，零迁移：

1. `ApplyRetentionAsync` 增加第二个保护判据 `verifiedName`：
   `verifiedName = snapshots.Where(名字可解析出时间戳).FirstOrDefault(e => |ParseSnapshotTimestamp(e.Name) − CloudBackupLastSuccessUtcTicks| ≤ 2s)`。
   依据：快照名内含 UTC 时间戳（`BuildRemoteSnapshotName`，`:646-650`），`ParseSnapshotTimestamp`（`:674-718`）可解析新/旧两种格式；`MarkSuccessAsync` 在未验证时写 unverified 而不写 success（`:894-895`），所以 `LastSuccessUtcTicks` 天然就是"最近一次**已验证**运行"。
2. 保护集合 = `{preRunNewest, verifiedName}`；两者都可能不存在（清单失败/时间戳解析失败）→ 退化为现有行为，不阻塞保留（`:352-355` 的注释已说明"保留失败不能抑制成功标记"）。
3. 若判定"时间戳比对太脆"，再考虑新增 `CloudBackupLastVerifiedSnapshotName` 字段——但**代价明确**：要动 `SettingsJsonContext`（`SettingsService.cs:1376-1379`）与 `tests/DeskBox.Tests/JsonSerializationBaselineContractTests.cs`（被 8 个 `AotStage5B4*ContractTests.cs` 读取，如 `AotStage5B4B1ContractTests.cs:337`），属跨测试面改动。

**验收点**：给定"清单含 1 个已验证旧快照 + 2 个未验证新快照 + RetentionCount=1"，断言旧快照与 pre-run 最新项都不被删；清单失败时保留仍执行且不抛。

### 3.2 B2/R19-S8-05「覆盖前备份」能否在恢复路径实现？

**结论：能，但**不在**方案写的位置；树内已用正确位置实现。**

- `SettingsService.LoadAsync` 的恢复分支 `:976-1015` **全程不写盘**（无 `SaveToFileOnlyAsync`），所以"在 `:983-989` 覆盖前备份"没有可备份的覆盖动作。
- 真正覆盖发生在之后任一次保存：`:973`（加载期 `changed`）、`:1107`（`SaveAsync`）、`:1126`（`SaveCheckedAsync`）、`:1453`（防抖）。
- 若把备份放进 `SaveToFileOnlyAsync` 的锁内（`:1150` 之后），语义更弱：`ResilientJsonStore.SaveAsync` 用 `File.Replace(source, destination, backupPath)`（`:274-286`），每次保存都把旧文件轮转进 `.bak`（`GetBackupPath`，`:49`）；等到第一次保存时，磁盘上的 `settings.json` 仍是原始字节，但**第二次**保存就会覆盖 `.bak`，届时若还没有 recovery 副本，原始字节就永久丢失。
- 因此正确落点是**恢复分支一开始就复制当前磁盘字节**（`SettingsService.cs:980`，树内 `PreserveSettingsFileBeforeDefaults()` 即此），不依赖锁、且早于任何默认档持久化。
- 必须补的两件事：①`.recovery-*` 的自管修剪（现有修剪只认 `.unreadable-*`，`ResilientJsonStore.cs:260-266`）；②确认命名不会被 `GetBackupPath`（`:49`）误认成 `.bak` 参与 `RevertLastCommit`（`:464-476`）。

**与 DEF-075 的关系**：盖章决定（`:988` 设 `SchemaVersion = CurrentSchemaVersion`）**不要动**；备份与盖章正交，方案"不撤销盖章"的判断正确。

### 3.3 B3/R19-S1-06「按设备身份前缀过滤」是否可行？

**结论：不可行（标识是后缀，不是前缀），但最小可行替代很轻。**

- `BuildRemoteSnapshotName()`（`:646-650`）= `DeskBox-CloudBackup-{yyyyMMdd'T'HHmmss'Z'}-{device8}.zip`；`deviceSuffix` 取 `DeviceIdentity.Id[..8]`，不足 8 位写死 `"nodevice"`（`:648`）。
- `IsSafeSnapshotBasename`（`:661-666`）= `IsSnapshotName` + 不含 `'/'`、`'\\'`、`".."`，**不做任何归属判断**。
- 后果：`"nodevice"` 是**所有缺设备 ID 的机器共用**的后缀；不同机器只要设备 ID 前 8 位碰撞就无法区分。所以"按前缀过滤"既写不出来（没有前缀），也不能真正解决归属问题。

**最小可行替代（推荐，按代价升序）**：

1. **只删"本次 run 自己创建的"快照**：`ApplyRetentionAsync` 传入本次 `remoteFilePath` 的 basename 前缀集合（`BuildRemoteSnapshotName` 的日期部分 + 后缀），仅对"同后缀"的条目计数保留。这解决"误删别的设备"的主诉求，不需要任何新元数据。
2. **加一份远端清单文件**（`DeskBox-CloudBackup-index.json`，记 `{name, deviceId, verifiedUtc}`）：能真正表达"已验证"，但引入并发写与损坏面，不建议在 B3 做。
3. 若坚持"按后缀 + 只删自己的"：把 `"nodevice"` 改成"写入时若设备 ID 缺失则不参与保留"（即 `nodevice` 快照永不删），代价是这类机器的远端会缓慢增长——比误删别人安全。

**注意**：方案说"只删带本机 8 位后缀的快照，其余永不删"会带来**远端无界增长**（旧版本/其他设备的快照永久留存），必须同时给出上限告警或让用户在 UI 看到"未清理的他人快照数"，否则是把"误删"换成"泄漏"。

### 3.4 B4/R19-S4-04 撤销是否该改按条目差异？

**结论：应降级为"保持整表恢复 + 版本/时间戳校验"，先做 5 行补丁。**

- 现缺陷明确：`TodoWidgetViewModel.EditingAndUndo.cs:261-297` 用 `:279 Items.Clear()` + `:280-283` 从 `_undoSnapshot.Items` 克隆重建，**丢弃快照之后新增的条目**，随后 `:295 await SaveAsync()` 把丢失写盘 → 净数据丢失。
- 但"按条目差异恢复"要处理：新增/删除/移动/字段级修改（标题、完成态、截止、重复规则、子步骤、附件、标签、排序键）、Id 复用、`_tombstones` 交互、跨日边界重算、以及 `RefreshAsync` 的视图重建。仓内已有 `CloneTodoItem`（`TodoWidgetViewModel.FilteringAndAppearance.cs:712-739`）与 `CaptureUndoSnapshot`（`:697-703`），差异算法要覆盖这些字段才等价——这是**新算法**，不是最小修。
- 最小可行修法（报告也给过）：`restoredIds = snapshot.Ids`；`addedAfter = 当前 Items.Where(id ∉ restoredIds)`；恢复后把 `addedAfter` 追加回去；并在结构性 mutator 里 `DismissUndo()`（`EditingAndUndo.cs:299-308` 已有该入口）。这保留了"整表恢复"的简单性，只补上"快照后新增不丢"。
- `_tombstones` 不恢复是**安全**的：`FilteringAndAppearance.cs:92-98` 会把复活的 Id 从持久化墓碑里剔除。
- 建议：本条降为"保持整表恢复 + 补 `addedAfter` + 加版本号校验（`_undoSnapshot.Version != _currentVersion` 时拒绝撤销并提示）"，差异恢复单独立项。

### 3.5 B5/R19-S6-01 新增 `IPendingSaveFlusher` 是否比宿主按类型调 flush 更重？

**结论：更重，而且**解决不了**根因。方案方向应从"新增接口"改为"补 `_isDisposed` 守卫 + 把 fire-and-forget 改成 await"。**

- 根因是契约无法表达"收尾必须完成"：`IWidgetContent.OnDeactivated()`/`OnWindowVisibilityChanged(bool)` 返回 `void`（`src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:22/:28`）。
- 宿主侧 `DisposeContent()` 是**同步方法**（`Controls/WidgetShellContentHost.cs:336-382`），调用链来自窗口 `Closed`；因此即使新增 `IPendingSaveFlusher.TryFlushPendingSaves()`，在同步方法里也只能 `_ = flusher.TryFlushPendingSaves()` —— **又是一次 fire-and-forget**，与现状同级。
- 代价面：`IWidgetContent` 在独立项目 `src/DeskBox.Abstractions`（公共面），新增可选接口要审计 11 个实现者（§4 自己说"影响 8 个实现"，数量已不准）；而 Music 已经是正确模板（`MusicWidgetContentAdapter.cs:137-150` 先 `musicContent.Dispose()` 再 `ViewModel.Dispose()`），Todo/QuickCapture 缺的是"Dispose 前把在飞的保存等完"，不是"多一个接口"。
- 方案与 §4 自相矛盾：§4 第 1 条把"`OnDeactivated` 异步化（改契约）"列为需单独立项，B5 却又要新增契约接口——同类风险、不同待遇。

**更轻的替代（推荐）**：

1. 在 `TodoWidgetContent.DetailNotesAndSteps.cs` / `QuickCaptureSurfaceContent.xaml.cs` 的保存入口加 `_isDisposed` 守卫（避免 dispose 后继续写控件状态），并在 `Dispose`/`Unloaded` 里 `await` 一次收尾（`TodoWidgetContent.xaml.cs:225` 现在是 `_ = SaveActiveNotesAsync(keepEditing: false);`，改为在 `Unloaded`（已是 async void）里 await，并 `Stop()` `_notesAutosaveTimer`）。
2. 宿主侧不新增接口：`DisposeContent()` 里对"已知类型"的顺序已经由 adapter 的 `Dispose()` 负责（Music 就是范例），把 Todo/QuickCapture adapter 的 `Dispose(bool)` 对齐 Music 的模板（先内容、后 VM）。
3. 若日后确实需要"可等待的收尾"，唯一正确形态是**把 `OnDeactivated` 改成返回 `Task`/`ValueTask`** 并把窗口 `Closed` 处理器改 async——这正是 §4 第 1 条，应保持"单独立项"。

**验收点**：关闭含未保存笔记的 Todo 窗口后立即退出应用，笔记必须落盘（当前 `App.xaml.cs:6949-6966` 的 `settings-flush` 步骤只覆盖设置类 store，不覆盖笔记内容）。

---

## 4. 遗漏项（方案未覆盖但应纳入本批）

1. **B6/S10-03 应为"高"，且修法必须重写**（数据丢失）：
   `NativeDropTarget.cs:1024-1030` 的注释写明"回执与 EndOperation 已由 worker 先写好"，`:1087` 的忙判定发生在**回执之后**；worker `NativeDropMaterializationWorker.cs:206-207` 已按 `job.CompletionEffect` 提交 `S_OK`。对 move 语义的源（Explorer 剪切），源文件此时已被删，随后 `NativeDropTarget.cs:1096-1098` 再删物化文件 → **净数据丢失**。
   方案"已在回执后失败则回写'取消/失败'回执"**违反协议**：worker `:216-219` 明写回执必须在 `EndOperation` 之前、且在 proxy apartment 线程写。
   正解：在 drop 时（UI 线程）捕获忙状态并随 job 传入 worker，worker 在 `:206` 之前判定，忙则走 `:230-238` 的既有失败通道（`finalEffect = None` + `E_UNEXPECTED`），`NativeDropTarget.cs:1087-1099` 的拒绝分支随之删除。注意 `ImportBusyProbe` 是委托（`:1198`），不能从 worker 线程直接调。
2. **B4/S3-02 覆盖不全**：除 `ShowInfoDialogAsync` 外，`Views/SettingsWindow.DataTools.cs:67/:107/:145/:163/:415` 也直接 `ShowAsync()`；`Views/SettingsWindow.StorageAndUpdates.cs:299 _ = ShowInfoDialogAsync(...)` 让异常不可观测。
3. **B5/S6-03 与 AOT 冒烟耦合**：`TodoWidgetContent.AotPersistenceSmoke.cs:147` 断言 `_notesSaveGate.CurrentCount == 1`，`:29` 读 `_notesAutosaveTimer.IsEnabled`。改闸门/自动保存时序会直接打红 AOT 冒烟；方案未列，实施会返工。
4. **B1.1 只落到日志，未落"UI 反馈"**：方案自己要求"UI 反馈"，树内只有 `App.Log`（`WidgetManager.cs:2284-2285`）；且 `finally`（`:2300-2307`）无条件移除墓碑 → 保存失败后本次会话 widget 消失、下次启动"复活"，用户全程无感。
5. **B1.1 保存成功后清理失败无补偿**：`:2289-2296` 无 try/catch；`DeleteForWidgetAsync` 抛异常会让"设置已删、数据残留"变成静默孤儿。
6. **`WidgetShellContentHost.DisposeContent` 与关闭序列的时序**未纳入 B5：`App.xaml.cs:6932 ShutdownStep.Sync("widgets", () => WidgetManager?.CloseAll())` 早于 `:6949 settings-flush`，而 `CloseAll()`（`WidgetManager.cs:2736-2790`）对内容调 `Dispose()` 后 `Close()`。若 S6-01 要"关闭前 flush"，必须说明它发生在 `CloseAll` 内部（同步）还是 `settings-flush`（有 10s grace，`ShutdownStep.Bounded`，`Services/ShutdownSequence.cs:12-26`）。**把内容层 flush 挂到 `settings-flush` 步骤是更省力的选择**，方案未讨论。
7. **方案 §5 门禁缺静态审计步骤**：AGENTS.md 要求 XAML/csproj 变更后跑 `scripts/publish-aot-audit.ps1`；B5 若新增控件/改 XAML 需补该步。
8. **B2/S8-04 无位点**，等同不可实施（见 §1）。

---

## 5. 与仓库约束的冲突

| 约束 | 冲突点 | 证据 | 处置 |
|---|---|---|---|
| 13 语言资源必须同步（键 + 占位符） | B5/S6-05 新增失败文案；B5/S6-02 若改文案；B1.1 若加删除失败提示 | `src/DeskBox/Strings/*.json`（13 个）；既有范式 `Settings.CloudBackup.UploadUnverified.Title/.Body` 各语言 `:2872-2873` | 每批一次性补齐 13 份；门禁加"键/占位符一致性"检查 |
| Native AOT（`PublishAot=true`） | B5/S6-01 新增 `IPendingSaveFlusher` 会扩 `src/DeskBox.Abstractions` 公共面；B1.2 若新增持久化字段需同步 `SettingsJsonContext` | `src/DeskBox.Abstractions/Contracts/IWidgetContent.cs:10-60`；`SettingsService.cs:1376-1379`；`tests/DeskBox.Tests/JsonSerializationBaselineContractTests.cs`（被 8 个 `AotStage5B4*ContractTests.cs` 读取，如 `AotStage5B4B1ContractTests.cs:337`） | 优先用 §3.5 的轻替代；确需新字段时把 JSON 基线一起改 |
| AOT 冒烟脚本 | B5/S6-03 改保存闸门会打破 `TodoWidgetContent.AotPersistenceSmoke.cs:147`（`CurrentCount == 1`）与 `:29`（`IsEnabled`） | 同上 | 同批更新冒烟断言，并跑 `scripts/run-aot-*.ps1` |
| DEF-075 盖章取舍 | B2/S8-05 不得撤销 `:988` 盖章；任何"保存失败回滚"**不得**回滚 `SchemaVersion` | `SettingsService.cs:983-989`（注释 "DEF-075 (residual)"）、`:856`、`:1041` | 保持现状；备份与盖章正交 |
| `Handled = true` 全局策略 | B5/S6-04、S6-05 的 catch 只能"捕获 + 本地化提示"，不得改全局策略 | §4 第 2 条已延后；`FileSurfaceContent.xaml.cs:4822-4848` 是既有范式 | 明确写进批次约束 |
| `IWidgetContent` 契约变更影响面 | §4 说"8 个实现"，实际 11 个 | `WidgetContentAdapterBase.cs:15` + 8 adapter + `ExistingWidgetContent.cs:10` + `PlaceholderWidgetContent.cs:13` | 更正数字；B5 不得顺手改契约 |
| 测试必须 `-p:Platform=x64`，通过数==总数 | §5 已写对 | `docs/quality/rectify/R19-remediation-plan.md:127` | 保持 |
| 无新依赖 | S9-02 若用 `CP_ACP` 转换，需 `windows-sys` 的 `Win32_Globalization` 特性（是否已启用**未能证实**） | `native/deskbox-thumbnail-proxy/src/main.rs:1630-1632` | 首选置空 ANSI 字段（零依赖） |
| 构建工具链 | §5 用 `C:\Users\scrip\.dotnet\dotnet.exe` —— **实测存在**，无问题；但当前 `DOTNET_ROOT` 为空 | `Test-Path` 实测 True；`$env:DOTNET_ROOT` 为空 | 门禁第 1 步同时 `$env:DOTNET_ROOT='C:\Users\scrip\.dotnet'` |
| 只读复核边界 | 工作树在复核期间被并发修改（见"复核快照"） | `git diff --stat`：WidgetManager +234、CloudBackupService +116 等 | 先 pin 版本，再按本报告验收 |

---

## 6. 建议的实施顺序与验证点

### 6.1 阶段划分

**阶段 0（先决）**：pin 版本（`git stash`/切分支）；把已落地的 5 项（B1.1、B1.2、S1-02、S5-01、S8-05）回填方案 §6 并从待办移除；按本报告修正 10 条阻断项的方案文本。

**阶段 1（零 UI、零资源键、零关闭链）**：B2/S10-02、B2/S8-01；B3/S1-03、S1-04、S1-05。
理由：只动归一化/监视/归档，回归面最小，可先用单测锁住。

**阶段 2（Helpers/原生，纯局部）**：B6/S9-01、S9-02、S7-01、S10-04。
理由：无 UI、无资源键；`S9-01` 改签名后只有 `JumpListService.cs:28` 一个调用点。

**阶段 3（设置窗口 / UI 线程）**：B4/S3-02、S3-03、S4-02。
理由：都要动 UI 线程与对话框闸门，需要 Debug 实例手工验证。

**阶段 4（内容层保存链 + 资源键）**：B5/S6-04、S6-05、S6-06、S6-03（与 AOT 冒烟同改）。
理由：S6-05 会新增 13 语言键，集中一批验证资源一致性；S6-03 必须同批更新 AOT 冒烟。

**阶段 5（需设计/单独立项）**：B6/S7-10、S10-03；B4/S2-02、S4-04；B5/S6-01；B2/S8-03 完整形态。
理由：跨文件设计（结构体布局、worker 协议、锁模型、撤销语义），放最后避免阻塞其它批次。

### 6.2 每阶段验证点

1. `dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug --no-restore -p:Platform=x64`（先停仓库内 `DeskBox.exe`；以 `DeskBox.dll` 写入时间判定成功）。
2. `dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore --verbosity:minimal -p:Platform=x64`，**通过数 == 总数**。
3. 涉及启动/关闭链（B1、B4、B5）：`dev-restart.ps1` 门禁 + Debug 实例手工验证（关闭含未保存笔记的 Todo、云备份一次完整 run）。
4. 涉及 XAML/csproj：`scripts/publish-aot-audit.ps1`。
5. 涉及 AOT 断言：`scripts/run-aot-todo-notification-smoke.ps1` 等受影响脚本。
6. 资源键：13 份 JSON 键/占位符一致性。
7. 每批回填方案 §6 与 `docs/quality/defect-ledger.md` 状态。

### 6.3 必须新增的测试

| # | 测试 | 目的 | 建议落点 |
|---|---|---|---|
| 1 | `widgets:[null]` 归一化后剔除、且不进入 `DefaultsAfterFailure` | 锁住 B2/S8-01 | 新 `WidgetGroupSettingsNormalizationTests.cs` |
| 2 | `WidgetTopologyLayouts: null` 不 NRE | 锁住 B2/S10-02 | 迁移测试目录 |
| 3 | 重连触发的 `StartAsync` 不重置 `_reconnectAttempt`；显式启动重置 | 锁住 B3/S1-03 | `FolderWatcherServiceTests`（需可注入时钟或 `InternalsVisibleTo`） |
| 4 | 变更数达 `MaxBufferedChangesBeforeReload` 后缓冲被清空且 `RequiresFullReload = true` | 锁住 B3/S1-04 | 同上 |
| 5 | 归档写入中断后无半成品 zip | 锁住 B3/S1-05 | `ArchiveZipServiceTests` |
| 6 | `ApplyRetentionAsync` 不删 `protectedName` 与"最近已验证项"；清单失败时保留仍执行 | 锁住 B1.2 / §3.1 | fake `ICloudBackupTransport` |
| 7 | 恢复分支产生 `.recovery-*` 副本且可修剪；不被当成 `.bak` | 锁住 B2/S8-05 | `SettingsServiceRecoveryTests` |
| 8 | `ApplyExternalStoreChange`：changedItem 不存在时仍插入 insertedItem | 锁住 B4/S4-02 | `TodoWidgetViewModelTests` |
| 9 | 撤销保留"快照后新增"的条目 | 锁住 B4/S4-04 的 5 行补丁 | 同上 |
| 10 | `Marshal.SizeOf<DEVMODE>() == 220` 且 `OffsetOf(dmDisplayFrequency) == 192` | 锁住 B6/S7-10（纯 Marshal，AOT 可跑） | `Win32StructLayoutTests` |
| 11 | 抽出 `static bool IsSuccess(int hr)` 后单测 HRESULT 语义（0 成功、负数失败） | 锁住 B6/S9-01（不直接 P/Invoke） | `JumpListHresultTests` |
| 12 | 第二次 `SetClipboardData` 失败 → 返回 true 且 effect 为 copy | 锁住 B6/S10-04（需抽象 Win32 层；不可测则记手工验证） | `ShellClipboardHelperTests` |
| 13 | 忙时 worker 在写回执前拒绝（`finalEffect = None`、`E_UNEXPECTED`） | 锁住 B6/S10-03 | fake job + fake dataObject |
| 14 | `CommitPreparedContent` catch 且 `outgoingContent == null` → `CurrentContent == null` 且清空被调 | 锁住 B4/S5-01 | 扩展 `WidgetShellContentHostTests.cs` |
| 15 | 内容层 `Dispose` 后保存不再触碰已释放控件；未保存笔记在关闭时落盘 | 锁住 B5/S6-01 的替代方案 | `TodoWidgetContentAdapterTests`（已存在） |
| 16 | 13 语言键/占位符一致性 | 锁住所有新增文案 | 若仓内已有该测试则复用（**未能证实**是否存在） |

---

## 附：未能证实项（需实施者补证）

1. `PersistenceFileMutations` 的可见性/可复用性（B3/S1-05）。
2. B2/S8-04 的 `ViewMode`/`SortMode` 反序列化位点（方案未给）。
3. B4/S4-01 的"Todo 分日边界"缺陷形态与位点（方案未给）。
4. B4/S4-03 的 `RefreshAsync`/`InitializeAsync` 同构性（方案未给位点）。
5. `windows-sys` 是否已启用 `Win32_Globalization` 特性（B6/S9-02 走 ACP 时需要）。
6. `WidgetShellContentHost._clearContent` 对 null 的具体语义（B4/S5-01 补调用后需确认）。
7. 仓内是否已有"13 语言资源键一致性"测试。
