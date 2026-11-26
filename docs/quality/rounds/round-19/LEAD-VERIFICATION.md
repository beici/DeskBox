# Round 19 主流程复核记录（Lead）

复核对象：`docs/quality/rounds/round-19/` 下各段专项报告。规则：只复核 P0/P1/P2 与跨段重复项；
复核方式为**回读源码取证**，不采信报告自述；结论分「维持 / 降级 / 升级 / 推翻」四档，并写明依据。
本文件随报告到货逐段追加。

---

## 1. R19-S1-01（原判 P1/高）→ **降级为 P2（机制成立，影响面缩小）**

**报告主张**：`AppUpdateService.cs:409-411` 的 10 分钟总超时只取消 linked CTS，正文读写阶段抛出的
裸 `OperationCanceledException` 不匹配 `:464-488` 任何一个 catch 过滤器 → 异常穿出，`.tmp` 残留。

**取证（Lead 回读）**：

| 环节 | 位置 | 事实 |
|---|---|---|
| 超时源 | `src/DeskBox/Services/AppUpdateService.cs:409-411` | `CreateLinkedTokenSource(cancellationToken)` + `CancelAfter(OverallDownloadTimeout)`，`linkedToken` 用于 `GetAsync` / `ReadAsStreamAsync` / `ReadAsync` / `WriteAsync` / `FlushAsync` |
| 过滤器 1 | `:464` | `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)` — 仅调用方取消才命中 |
| 过滤器 2 | `:469` | `catch (TimeoutException)` — 只覆盖 `WaitAsync(ReadChunkTimeout)` 的单次读停顿 |
| 过滤器 3 | `:479` | `catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)` — `TaskCanceledException` 是 `OperationCanceledException` 的**子类**，基类实例不匹配 |
| 过滤器 4 | `:484` | `IOException or UnauthorizedAccessException` — 不匹配 |
| 调用方 | `src/DeskBox/Services/AppUpdateService.cs:305-358` | `DownloadUpdateAsync` 只有 `try/finally`（`:321-333` 释放 `_downloadInProgress`），**无 catch** |
| 调用链 | `src/DeskBox/ViewModels/SettingsViewModel.AboutAndUpdates.cs:361-426` | `DownloadAvailableUpdateAsync` 同样只有 `try/finally`（`:392-425`） |
| 终点 | `src/DeskBox/Views/SettingsWindow.StorageAndUpdates.cs:419-422` | `private async void OneClickUpdateButton_Click` → `await RunOneClickUpdateFlowAsync()`，无 catch → 逃逸至 `App` 未处理异常（`App.xaml.cs` 中 `Handled = true`） |

**结论**：机制**完全成立**——总超时在正文阶段触发时，异常确实会穿出且 `.tmp` 不删（`TryDelete` 只在 catch 里）。
但影响面比报告描述的小，故降级：

1. 异常被 `App` 的未处理异常钩子吞掉（`Handled = true`），**不崩溃**；
2. 下一次下载开头 `:404-407` 会 `File.Delete(tempPath)`，`.tmp` 不会无限堆积；
3. 用户可见后果是「进度停在 Downloading…、无失败对话框、无重试入口」，属静默失败（协议 P2 定义），
   而非 P1 的「功能完全失效或数据丢失」。

**修法（并入下一批）**：在 `:464` 前补一条 `catch (OperationCanceledException) when (overallCts.IsCancellationRequested)`
→ `TryDelete(tempPath)` + `AppUpdateDownloadFailureKind.Timeout`（或复用 `Network` 并给出「下载超时」文案）；
更彻底的做法是把「总超时」与「调用方取消」在异常类型层面区分开（例如统一包装成 `TimeoutException`）。

---

## 2. R19-S2-01（原判 P1/高）→ **维持 P1，但改写影响描述**

**报告主张**：`WidgetManager.cs:2274-2275` 丢弃 `SaveAsync()` 结果并无条件打印 "Widget delete persisted"，
而不可逆副作用（回收站/移回、资产删除、快捷方式移除、Glance/Todo 存储删除）都在保存之前。

**取证（Lead 回读）**：

| 环节 | 位置 | 事实 |
|---|---|---|
| 丢弃点 | `src/DeskBox/Services/WidgetManager.cs:2274-2275` | `await _settingsService.SaveAsync();` 后紧接 `App.Log($"[WidgetManager] Widget delete persisted: …")` |
| 契约 | `src/DeskBox/Services/SettingsService.cs:1104-1116` | `public async Task SaveAsync(bool notifySubscribers = true)` — **返回 void、失败不抛**，且 `notifySubscribers` 分支**无条件**广播 `SettingsChanged` |
| 有检查的变体 | `src/DeskBox/Services/SettingsService.cs:1123-1129` | `public async Task<bool> SaveCheckedAsync(...)` 存在，说明「需要知道成败」是既有设计意图 |
| 必然失败路径 | `src/DeskBox/Services/SettingsService.cs:1153-1183` | 磁盘 schema 比本 build 新时**主动拒写** → `LastPersistenceFailure` + `PersistenceFailed` 事件 + `return false` |

**结论**：维持 P1。与报告的唯一差异在后果措辞——托管文件夹是被**移入回收站**（可恢复）、快捷方式/资产是删除，
所以不是「静默永久丢失用户数据」，而是「**控件删除实际未生效且日志谎报成功，同时已产生不可逆副作用**」。
降级触发条件（用户从新版本回退到旧版本一次）在现实中完全可达，且失败是**持续**的而非偶发。

**修法（并入下一批，系统性）**：
1. 删除路径改用 `SaveCheckedAsync`，失败时回滚已做的不可逆步骤（或在做之前先保存）；
2. `App.Log` 的成功文案改为按 `saved` 分支；
3. 系统性收敛：全仓 38 处丢弃 `SaveAsync()` 的位点中，凡「先做不可逆副作用、后保存」的都必须改 `SaveCheckedAsync`
   （清单见 `S2` 报告 §2 同根位点；`WidgetManager.FeatureWidgets.cs` 13 处为下一轮必读补审点）。

---

## 3. R19-S2-02（原判 P2/高）→ **维持 P2（机制确认）**

**取证**：`src/DeskBox/Services/SettingsService.cs:502-505` 的 `Settings` getter 是
`get { lock (_lock) return _settings; }` —— 锁只保护**取引用**这一瞬间，返回的是活对象；
调用方随后 `Settings.Widgets.Add/Insert/RemoveAt` 或改 `WidgetGroups` 的列表都在锁外，
与防抖保存线程里 `JsonSerializer` 的枚举并发。`InvalidOperationException`（集合被修改）会被
`SaveToFileOnlyAsync` 的异常分支吞成 `return false`（`:1274` 一带），于是保存静默失败。

**结论**：维持 P2。它与 R19-S2-01 是**同一条系统性主线**：保存失败没有可靠的传播路径
（`SaveAsync` 返回 void + 失败仍广播），所以并发枚举失败与磁盘拒写最终都表现为「用户以为成功」。
两条应在同一批修复：先把「保存成败」变成不可忽略的契约（`SaveCheckedAsync`），再处理锁内枚举。

---

## 4. R19-S4-01（P2/高）→ **维持 P2**

Todo 的 `IsOverdue` / `DueStatusText` / `TodayFilterCount` 是纯 `DateTimeOffset.Now` 派生 getter，
只在 setter 里 raise；S4 用 grep 穷举证明 VM 与 view 都没有日界 timer（`TodoWidgetViewModel.Dispose()`
只退订 `LanguageChanged`），而 `TodoWidgetContent.xaml:401-412` 持续绑定。窗口常开跨 00:00 必然
出现「逾期徽标不出现 / Today 计数陈旧」。仓库已有三处现成范式（Glance 的日界策略、`Stacks.cs` 的
`_stackDateBoundaryTimer`、Pomodoro 的 1s timer），属**机制现成、Todo 漏接**，修复成本低。

---

## 5. R19-S4-02（原判 P2，S4 请求升 P1）→ **维持 P2（机制确认，可达性未证）**

**取证（Lead 回读）**：

| 环节 | 位置 | 事实 |
|---|---|---|
| 早退点 | `src/DeskBox/ViewModels/TodoWidgetViewModel.cs:765-786` | `ApplyExternalStoreChange` 在 `match is null` 时 `return`，注释自认场景是「提醒触发后用户删除了该项」 |
| 被跳过的插入块 | 同文件 `:800-830` | `insertedItem is not null` 且不在 `Items` 时插入下一 occurrence（`anchorIndex` 取 `changedItem` 位置） |
| 唯一调用方 | `src/DeskBox/Controls/WidgetContents/TodoWidgetContent.xaml.cs:156-167` | `OnTodoStoreChangedByReminder` → `ViewModel.ApplyExternalStoreChange`（DEF-043 的合并通道） |
| 生产端 | `src/DeskBox/Services/TodoReminderService.cs:413-435` | 提醒服务**确实**会 `item.IsCompleted = true` + `TodoRecurrenceService.TryCreateNextOccurrence` + 插入下一 occurrence，然后 `PublishStoreChanged(..., insertedItem)`（`:667`） |

**结论**：代码形状成立——一旦 `changedItem` 已不在 `Items` 而 `insertedItem` 非空，下一 occurrence
既不进内存，随后 `SaveAsync` 以 `Items` 整体重写文档时也不在盘上（无 tombstone、不触发 `SaveFailed`）。
但**可达性未证**：需要「提醒服务完成重复任务」与「用户在 UI 删除同一项」在同一窗口内竞态，
而删除会同时改存储，尚未构造出确定时序。按协议保持 P2，并列入下一轮「补证」清单（需读
`TodoReminderService.cs` 的读取-写入时序 + 存储层的并发语义）。

---

## 6. R19-S1-02（P2/高）→ **维持 P2（机制确认）**

**取证**：`src/DeskBox/Services/DeskBoxDataBackupService.cs:2988-2989` 用
`archive.Entries.SingleOrDefault(e => e.FullName == "manifest.json")`；ZIP 允许同名条目，
重复时 `SingleOrDefault` 抛 `InvalidOperationException`，而 `:3017` 的过滤器只含
`IOException or UnauthorizedAccessException or InvalidDataException or JsonException` → 异常穿出。
调用方 `GetSnapshotInventoryAsync`（`:2740-2784`）在 `:2768` 循环内直接 `await`，**整段没有 catch**
→ 一个坏归档让整个快照库存枚举失败（其余快照全部不可见）。`ReadSnapshotManifestSummaryAsync`
的存在本身就说明「读不出清单要降级为 `Unreadable`」是既定设计，此处属设计未覆盖的条目形态。
修法：改 `FirstOrDefault`（或按 `Last()` 取后者）+ 把 `InvalidOperationException` 纳入过滤器。

---

## 7. R19-S6-04（P2/中，S6 提出「若无 catch 应升 P1」）→ **维持 P2，不升 P1**

**取证**：`src/DeskBox/Helpers/IconHelper.cs`（2,994 行）确有多处 `try/catch`（`:419/474`、`:491/516`、
`:579/605/609/621`、`:1328/1385/1411/1475/1497/1573/1588/1611` 等），但 `GetIconAsync`（`:114` 起）
方法体前段（`:114-173`）的 `await LoadMediaThumbnailAsync` / `HasRegisteredThumbnailProviderAsync` /
`LoadShellThumbnailAsync` / `ResolveIconSourceWithCacheKeyAsync` 均在无 try 区域，不能排除后续抛异常。

**但「崩进程」不成立**：`App` 注册了未处理异常钩子并置 `Handled = true`（`App.xaml.cs` 内），
`async void` 处理器逃逸的异常不会终止进程。因此该条的真实后果是「缩略图静默不出现 + 异常日志」，
按协议仍是 P2（静默失败），不升 P1。修法仍是给两个 handler 补 catch（成本极低）。

---

## 8. R19-S6-01（P2/高）→ **维持 P2，并升级为架构级长期项**

`src/DeskBox/Controls/WidgetShellContentHost.cs:352-357` 的收尾顺序是
`CurrentContent = null → OnWindowVisibilityChanged(false) → OnDeactivated() → _clearContent() → DisposeContentOnce()`，
而契约 `src/DeskBox.Abstractions/Contracts/IWidgetContent.cs` 的 `OnDeactivated` / `OnWindowVisibilityChanged`
都返回 `void` —— 内容层无法让宿主等待收尾完成，只能 fire-and-forget。
这与 R18-S8-01 是同一根因的第二次独立发现（两轮不同审查员、不同分段得出同一结论），
因此从「分段缺陷」升格为**架构隐患 A-1**（长期台账跟踪）：
根治方案是给 `IWidgetContent` 增加 `ValueTask OnDeactivatedAsync(CancellationToken)` 并让宿主 `await`，
影响 8 个实现类；最小方案是内容层在 `Dispose` 里同步把未落盘状态写进「待恢复草稿」字段。

---

## 9. R19-S3-01（P2/高）→ **维持 P2，并认定为跨段「放大器」**

`src/DeskBox/App.xaml.cs:6986-7000`：`e.Handled = true` 之后只有 `!IsStartupLifelineEstablished` 才
`FailStartup`，生命线建立后所有未处理异常**只写日志**。方法自身 XML 注释声称「the fatal path reports the
failure to the user」，与实现不符；同文件 `OnLaunched` 的 catch（`:1902-1939`）与 `OnSettingsPersistenceFailed`
（`:4215-4238`）都有用户可见出口，说明「异常要可见」是既有契约。

**它为什么是放大器**：R19-S1-01（下载超时异常逃逸）、R19-S6-04（缩略图 async void）、R19-S3-02/03/05
的「静默」全部由它定义——没有这个 `Handled = true` 兜底，那几条会各自表现为崩溃或被上层 catch。
因此本轮把「全局兜底不汇报」列为**跨段共性根因 C-1**，修复顺序上优先于它放大的那些条目
（给未处理异常加一个低频、去重的用户可见提示，而不是只写日志）。

---

## 10. R19-S3-02（P2/高）→ **维持 P2（机制确认）**

**取证**：`src/DeskBox/Views/SettingsWindow.DataTools.cs:418-434` 的 `ShowInfoDialogAsync` 直接
`new ContentDialog { XamlRoot = SettingsRoot.XamlRoot, … }` 后 `await dialog.ShowAsync()`——
既不判 `SettingsRoot.XamlRoot is null`（同文件 `ConfirmManagedStorageActionAsync` 在 `:394-399` 判了），
也没有 catch，也不走 `ShowDialogWhenFreeAsync`（`DialogCoordination.cs` 里为修 `0x80000019` 崩溃而写的协调器）。
`XamlRoot` 为 null 时 `ShowAsync` 会抛 `InvalidOperationException`/`ArgumentException`，异常逃进
`async void` 调用点后被 R19-S3-01 吞掉，**并跳过调用点之后的刷新语句**。

**结论**：维持 P2。与 S3 报告的差异只在「33 处调用点」这一量化——我未逐一复核该计数，但结构性事实
（守卫方法与它的 3 个使用者 vs 无守卫的通用方法）已由源码确认。

---

## 11. R19-S3-03（P2/高）→ **维持 P2（机制确认）**

**取证**：`src/DeskBox/ViewModels/SettingsViewModel.PreferenceCommands.cs:62-101`
`RestoreDefaultPreferencesAsync` 是 `try { … } finally { … }` **无 catch**：
`:70` `SettingsService.ApplyDefaultPreferences(_settingsService.Settings)` 已改内存并 `:71 ApplySettingsSnapshot()` 刷新界面；
`:85` `await globalHotkeyService.RefreshRegistrationAsync()`（注释自陈要等保留钩子握手最多 ~1.5 s，可失败/超时）；
`:92` `await _settingsService.SaveAsync()` 在其后 → 一旦 `:85` 抛出，**内存已复位、磁盘仍旧值、界面部分刷新、无任何提示**。
修法：catch 内回滚快照 + 把 `SaveAsync` 提到 UI 刷新之前（并用 `SaveCheckedAsync` 拿结果）。

---

## 12. R19-S1-03（P2/高）→ **维持 P2（机制确认）**

**取证**：`src/DeskBox/Services/FolderWatcherService.cs`
`:245` `StartAsync` 一进来就 `Stop()`；`Stop()` 在 `:631` 执行 `_reconnectAttempt = 0;`；
随后 `:269-274` 若探测仍不可用 → `BeginReconnect(folderPath, resetAttempt: true)`（`:838` 起，`resetAttempt`
为 true 时 `:851` 再清一次）。重连 tick（`:975`）走 `BeginReconnect(path)` → 再次 `await StartAsync`，
于是每次重连都把自己的尝试计数清零，`MaxReconnectAttempts`/`ReconnectPlateauSeconds`（`:60`）永不生效，
退避恒定在最短间隔，并伴随 `:273` 的非 verbose 日志。修法：重连路径不要经过会 `Stop()` 的 `StartAsync`，
或在 `BeginReconnect` 里保留计数（`resetAttempt` 只应由用户主动重试触发）。

---

## 13. R19-S1-05（P3/高）→ **维持 P3**

**取证**：`src/DeskBox/Services/ArchiveZipService.cs:86-94` 的 `WriteZip` 直接对**最终路径**用
`FileMode.CreateNew` 建流并写 `ZipArchive`，无 tmp+rename。中途异常（源文件被占用、磁盘满）会在最终
文件名下留下半成品；而备份服务同类写盘走 tmp+rename（`DeskBoxDataBackupService`），两者不一致。
后果不是用户数据丢失，而是「归档看起来存在但不可读」→ 维持 P3（与 R19-S1-02 同属「坏归档」主题，
可在同一批修复里一起处理）。

---

## 14. R19-S5-01（P2/高）→ **维持 P2，但报告引用行号需更正**

**取证（行号以 Lead 实测为准）**：`src/DeskBox/Controls/WidgetShellContentHost.cs`
`CommitPreparedContent` 在 `:180-253`；`try` 内 `outgoingContent is null` 走 `_setContent(content)`（`:206-209`），
否则 `_beginTransition`（`:211-213`）；`catch`（`:226-244`）里 `CurrentContent = outgoingContent;`
`DisposeContentOnce(content);`，**只有 `outgoingContent is not null` 时才 `_rollbackTransition(...)` 恢复视觉**
（`:230-242`）；`outgoingContent is null` 时没有任何语句把刚 `_setContent` 进去的视图摘下来。
对照 `RollbackTransition`（`:427-462`）：它的 `else` 分支明确写了 `_clearContent(); CurrentContent = null;`（`:454-458`）——
即同一条回滚语义在两条路径上不对称，`CommitPreparedContent` 的 catch 少了这一行。

**报告写的 `:336-362` 实际是 `DisposeContent`**（那里 `:356` 有 `_clearContent()`，是正确的），引用需改为
`:180-253` + `:226-244`。**结论不变**：维持 P2（异常路径下壳持有已 Dispose 内容的视图，输入/布局/自动化
继续路由到已释放对象；因 R19-S3-01 的 `Handled = true` 不会当场崩溃，而是留下持续错乱）。修法一行：
catch 的 `if (outgoingContent is not null)` 加 `else { _clearContent(); }`。

---

## 15. R19-S8-01（P1/高）→ **维持 P1（机制已由 Lead 独立确认）**

**取证**：`src/DeskBox/Services/SettingsService.cs:976-1015` 的 `catch (Exception ex)` 覆盖**整条加载流水线**
（反序列化之后的归一化、迁移、历史库接管都在这段 try 里）。异常时：`:981` 换 `new AppSettings()`、
`:982` 套默认偏好、`:988` 把 `SchemaVersion` 盖成 `SettingsMigrationPipeline.CurrentSchemaVersion`、
`:989` 置 `HasResolvedInitialFileWidgetSetup = true`，然后 `:990-1014` 只尝试单独救回 `widget-layout.json`。
**原 `settings.json` 不会被隔离**（`ResilientJsonStore` 只在反序列化本身失败时 quarantine，本例反序列化成功），
所以下一次任何设置保存都会把它覆盖掉——用户再也拿不回原文件，且因为版本号已被盖成当前值，
即使事后手工找回文件也不会重放迁移（这条同时是 R19-S8-05 的机制）。

**判定**：维持 P1。它是「静默 + 不可恢复 + 覆盖面为全部设置」三件事叠加；触发点是归一化链里任意一处
空引用（S8 已确证 `WidgetGroupSettings.cs:97-102`/`:167` 与 `SettingsService.cs:2779`/`:2785` 这一条路径，
其余抛点未穷举）。修法方向：把 catch 范围收窄到「反序列化」，归一化异常单独走「就地修复 + 保留原文件副本」，
并禁止在恢复会话里盖 `SchemaVersion`/`HasResolvedInitialFileWidgetSetup`。

---

## 16. R19-S8-02（P1/高）→ **维持 P1（硬矛盾已复核）**

**取证**：`src/DeskBox/Services/TodoWidgetStore.cs:199` 是
`json => Normalize(JsonSerializer.Deserialize(...))`——**归一化跑在 `ResilientJsonStore` 的反序列化回调里**，
回调内任何异常都会落到 `ResilientJsonStore.cs:110`/`:159` 的 catch-all，被当成「文件损坏」→ 隔离 `.corrupt-*`
并回退 `.bak` 或空库。而同文件 `:227` 是 `foreach (var item in data.Items.Where(item => item is not null))`
——只过滤了循环，**没有回写 `data.Items`**；紧接着 `:328-329`
`NormalizeRecurrenceSeriesIds(data.Items); NormalizeSortOrders(data.Items);` 传的是**未过滤**列表，
`:456` `recurringItems.ToDictionary(item => item.Id, StringComparer.Ordinal)` 遇到 null 元素直接 NRE
（重复 Id 则是 `ArgumentException`）。

**判定**：维持 P1。`widgets`/`items` 里出现 null 元素在「历史版本写过、外部编辑、崩溃半写」三种情况下都可达，
而后果是**整个待办库被隔离**（用户看到空库 + 需要人工找回 `.corrupt-*`）。修法：把 `Normalize` 移出
反序列化回调（解析失败与归一化失败分流），并在归一化入口一次性 `data.Items = data.Items.Where(i => i is not null).ToList();`。

---

## 17. R19-S8-03（P2/高）→ **维持 P2（放大器）**

`ResilientJsonStore.cs:110`/`:159` 的 catch-all 把「回调内任意异常」等同「文件损坏」，且 `.corrupt` 只保留 2 份
（`:547 MaxQuarantinedCopiesPerStore = 2`）。它是 S8-01/S8-02 的共同放大器：只要把「归一化失败」与「解析失败」
分开，这两条 P1 会同时降到 P3 级。修复顺序上应与 S8-01/S8-02 同批，不能只修调用方。

---

## 18. R19-S7-10（P2/中）→ **维持 P2，但理由改为「契约违规」，并补充适用范围**

**取证**：`src/DeskBox/Platform/Win32Helper.cs:2631-2658` 的 `DEVMODE` 只声明到 `dmDisplayFrequency`（Lead 手算 188 字节），
`:2934` 与 `src/DeskBox/Platform/Win32Helper.DisplayTiming.cs:205` 都把 `dmSize` 设为 `Marshal.SizeOf<DEVMODE>()` = 188。
两处消费点**都只用于 `EnumDisplaySettingsW` 读取**（`Win32Helper.cs:2744-2749` 的 P/Invoke 声明，
调用点 `:2936`、`DisplayTiming.cs:206`），全仓无 `ChangeDisplaySettingsExW` 调用。

**判定**：维持 P2，但**不是内存安全问题**（缓冲区恰好 188 字节，API 最多写 `dmSize` 字节，尾部 8 个 DWORD 从未被读）。
真实风险是文档要求的 `dmSize = sizeof(DEVMODEW)` 未被满足，个别显示栈/驱动可能直接返回失败，
使分辨率或刷新率探测退化为空结果。若确认仅作只读枚举且已有回退，可降 P3；修法成本同样低
（补全尾部 8 个 DWORD 并让 `dmSize` 自然变成 220）。

**⚠ 需更正上游回报中的一处数字**：S7 的结项回报写成「`DEVMODE` 被声明为 68 字节，位置 `Win32Helper.cs:87`」，
与它自己报告正文（`:2631-2658`、188 字节）矛盾。Lead 复核：`Get-ChildItem -Recurse -Include *.cs -Path src |
Select-String 'struct DEVMODE'` 全树**只有一处**声明 `src/DeskBox/Platform/Win32Helper.cs:2632`，`dmSize` 赋值
只有 `:2934` 与 `Win32Helper.DisplayTiming.cs:205` 两处。**以报告正文与本节为准：188 字节，不是 68。**

---

## 19. R19-S9-01（P2/高）→ **维持 P2（签名与调用点均已核实）**

**取证**：`src/DeskBox/Platform/JumpListNativeMethods.cs:12-15`
`internal static extern bool SetCurrentProcessExplicitAppUserModelID(string appId);`
——该 API 返回 `HRESULT`，而 `DllImport` 默认 `PreserveSig = true`，返回值按声明的 `bool` 走 Win32 `BOOL` 语义
（非零即 true），于是 **`S_OK`(0) → false、失败 HRESULT(负值) → true**，语义完全反转。
调用点 `src/DeskBox/Services/JumpListService.cs:28-29`：`SetCurrentProcessExplicitAppUserModelID(AppUserModelId);`
**丢弃返回值**，紧接着无条件 `App.LogVerbose($"[JumpList] AUMID registered: {AppUserModelId}");`
——失败时日志仍然宣称成功，且跳转列表绑定失败没有任何其他痕迹（`:33` 的 catch 只覆盖异常，覆盖不到 HRESULT 失败）。

**判定**：维持 P2。修法：`[DllImport(..., PreserveSig = true)] static extern int SetCurrentProcessExplicitAppUserModelID(...)`，
按 `>= 0` 判成功，失败走 `App.Log`。

---

## 20. R19-S9-02（P2/中）→ **接受为 P2（静态证据充分，无动态复核条件）**

`native/deskbox-thumbnail-proxy/src/main.rs:1630-1633` 用 UTF-8 字节填 `CMINVOKECOMMANDINFOEX.lpDirectory`
（该字段文档为 `LPCSTR`，系统 ACP 语义），使用点 `:1652-1656`。因 `CMIC_MASK_UNICODE` 已置，规范的 shell
处理器读 `lpDirectoryW` 不受影响，受影响的是忽略该掩码的第三方菜单扩展（非 ASCII 路径下拿到乱码目录）。
无法静态判定哪些第三方扩展受影响，故维持 P2 不升 P1。修法：同时填 `lpDirectoryW`（宽字符），
或对 `lpDirectory` 走 `WideCharToMultiByte(CP_ACP)`。

---

## 21. 待复核队列（随报告到货补充）

- R19-S1-02 `SingleOrDefault` 重复条目 → 库存枚举整页失败（P2）
- R19-S1-03 `FolderWatcherService` 重连 tick 走 `StartAsync` 清零 `_reconnectAttempt`（P2）
- R19-S2-01 同根扩散面：`WidgetManager.FeatureWidgets.cs` 13 处「先删后保存」（下一轮必读）
- R19-S4-02 可达性补证（需 `TodoReminderService.cs` 时序 + 存储并发语义）

---

## 14 R19-S10-01 云备份保留安全（P1，维持）

- 复核位点：`src/DeskBox/Services/CloudBackupService.cs:338-371`（校验 → 保留清理 → `MarkSuccessAsync`）、`:596-616`（`VerifyUploadAsync`）、`:720-747`（`ApplyRetentionAsync`）。
- 代码事实：`:604` `if (found is { } entry && (entry.Length is null || entry.Length == expectedBytes)) return true;` —— 服务端不报长度即判通过（`:601-603` 注释自认）；`:356-369` 的保留清理只在 `cancellationToken.IsCancellationRequested` 时跳过，与 `uploadVerified` 无关；`:739` `Skip(Math.Max(1, options.RetentionCount))` 按 `LastModified ?? ParseSnapshotTimestamp` 降序删除尾部。
- 结论：**维持 P1**。删除远端快照不可逆，且"最新 = 本次上传"使坏快照恒被保留、好快照恒被删除。触发前提是远端为 WebDAV 且可能不报长度/内容被截断（自建、反代、配额、服务端 bug）。
- 附注：`MarkSuccessAsync(options, uploadVerified)` 只把 `uploadVerified` 用于提示/日志，调度器仍认为成功。

## 15 R19-S8-01 `settings.json` 的 `null` 元素导致整份设置重置（P1→P2）

- 复核位点：`src/DeskBox/Services/SettingsService.cs:968-1015`。
- 代码事实：`:971-974` 在 `changed` 时 `await SaveToFileOnlyAsync()`；`:976-1015` catch-all → `LastLoadRecoveryState = DefaultsAfterFailure`、`new AppSettings()`、`ApplyDefaultPreferences`、`SchemaVersion = CurrentSchemaVersion`、`HasResolvedInitialFileWidgetSetup = true`，随后尝试重新收养 `widget.layout`。
- 结论：报告影响链成立（回默认 + 盖当前 schema + 覆盖原文件）。但触发需 `settings.json` 的 `widgets` 数组含 `null` 元素（应用自身不写 `null`），属"外部损坏但可解析"输入 → **P2**，修复优先级仍高（后果不可逆）。

## 16 R19-S8-02 `TodoWidgetStore` 归一化在反序列化回调内（P1→P2）

- 复核位点：`src/DeskBox/Services/TodoWidgetStore.cs:195-204`（`Normalize` 在 `LoadAsync` 回调内）、`:227`（同文件 `Where(item => item is not null)` 证明 `null` 元素是预期输入）、`:446-456`（`ToDictionary(item => item.Id)` 重复键抛）、`:504-510`（`items[index].SortOrder` 无空判）；`src/DeskBox/Services/ResilientJsonStore.cs:104-127`（catch → 隔离 → `.bak` → 默认）、`:526-547`（每 store 只留 2 份隔离）。
- 结论：**P2**；`.corrupt-*` 隔离 + `.bak` 提供恢复通道，但隔离只留 2 份（S8-03 同时指出该点）。

## 17 R19-S5-01 内容宿主回滚漏清壳内容（P2，维持）

- 复核位点：`src/DeskBox/Controls/WidgetShellContentHost.cs:226-244`（catch）；对照 `:202-213`（成功路径有 `_clearContent()`）。
- 结论：**维持 P2**；修法一行（catch 内 `outgoing is null` 分支补 `_clearContent()`），影响面按 P2 下沿。

## 18 R19-S7-10 `DEVMODE` 结构截断（P2，维持；机理更正）

- 复核位点：`src/DeskBox/Platform/Win32Helper.cs:2632`（全仓唯一 `DEVMODE` 声明）、`:2934`（`dmSize = (short)Marshal.SizeOf<DEVMODE>()`）、`:2936`（`EnumDisplaySettingsW`）。
- 复核员主张"缺 8 个打印成员导致 `dmDisplayFrequency` 读到 `dmPelsHeight`（偏移 −8）"。**手算否证**：`dmDeviceName` 0..64、5 个 WORD 到 72、`dmFields` 到 76、`dmPositionX/Y`+`dmDisplayOrientation`+`dmDisplayFixedOutput` 到 92、5 个 short 到 102、`dmFormName` 到 166、`dmLogPixels` 到 168（`dmBitsPerPel` 需 4 对齐，恰好落在 168）、`dmPelsWidth` 172..176、`dmPelsHeight` 176..180、`dmDisplayFlags` 180..184、`dmDisplayFrequency` **184..188** —— 与 Win32 头文件完全一致，不存在 −8 偏移。
- 真实缺陷：结构在 188 字节处**截断**，而 `sizeof(DEVMODEW)` 是 220；`dmSize` 因此少报 32 字节，`EnumDisplaySettingsW` 拿到的缓冲区契约不满足。
- 处置：**已修**（补齐尾部 8 个 `int` → 220 字节，`dmSize` 自动正确）。级别维持 P2。

## 19 R19-S9-01 AUMID HRESULT 被声明为 bool（P2，维持；已修）

- 复核位点：`src/DeskBox/Platform/JumpListNativeMethods.cs:12-15`、`src/DeskBox/Services/JumpListService.cs:28-29`；全仓仅此一个调用点（grep 确认）。
- 结论：**P2 成立**。`SetCurrentProcessExplicitAppUserModelID` 返回 `HRESULT`，`[return: MarshalAs(UnmanagedType.Bool)]` 会把 `S_OK(0)` 读成 `false`、把负 HRESULT 读成 `true`，语义完全反转；调用方还无条件 `App.LogVerbose("AUMID registered")`，失败不可见。
- 处置：**已修**（改 `int` 返回 + `hr < 0` 记失败日志）。

## 20 R19-S9-02 `lpDirectory` 用 UTF-8 填充 ANSI 字段（P2，维持；已修）

- 复核位点：`native/deskbox-thumbnail-proxy/src/main.rs:1630-1633`（构造）、`:1652-1656`（使用）、`:1639`（`CMIC_MASK_UNICODE` 已置位）、`:1663`（`lpDirectoryW` 同时提供）。
- 结论：**P2 成立**。`CMINVOKECOMMANDINFOEX::lpDirectory` 是 `LPCSTR`，按系统 ACP 解释；原实现把 `to_string_lossy().into_bytes()` 的 UTF-8 字节塞进去，ACP≠65001 的机器上必然乱码，读取该字段的第三方扩展会定位到错误工作目录。
- 处置：**已修**（新增 `encode_ansi_path()` 走 `WideCharToMultiByte(CP_ACP, …)`；`windows` crate 增开 `Win32_Globalization`；`cargo check` 通过）。`lpDirectoryW` 保持不变，Unicode 处理器不受影响。

## 21 R19-S3-03 恢复默认偏好丢弃写盘结果（P2 → P3）

- 复核位点：`src/DeskBox/ViewModels/SettingsViewModel.PreferenceCommands.cs:92`（`await _settingsService.SaveAsync();`）、`src/DeskBox/App.xaml.cs:501`（订阅 `SettingsService.PersistenceFailed`）、`:4215-4238`（`OnSettingsPersistenceFailed` → `ShowSettingsNotification("Settings.Persistence.SaveFailedTitle", …)`，5 分钟节流）。
- 结论：**降为 P3**。写盘失败并非静默：`SettingsService` 在 `:1301-1332` 三处失败路径都会 `PersistenceFailed?.Invoke(failure)`，App 已订阅并弹用户可见警告；`RestoreDefaultPreferencesAsync` 少的是"就地反馈"，不是"无任何反馈"。
- 处置：**不单独改**，并入 §4 债务（若后续统一 settings 反馈通道再收口）。

## 22 R19-S1-02 / S1-03 / S1-05 三条落地前复核

- `R19-S1-02`：`DeskBoxDataBackupService.cs:2988-2993` `SingleOrDefault` + `manifestEntry is null || Length > 1MB` → 重复条目抛 `InvalidOperationException`（不在 `IOException`/`InvalidDataException` 过滤器内）→ **成立，已修**。
- `R19-S1-03`：`FolderWatcherService.cs:245`（`StartAsync` 调 `Stop()`）、`:631`（`Stop()` 无条件 `_reconnectAttempt = 0`）、`:53`（`ReconnectPlateauSeconds = 180` 成死常量）→ **成立，已修**；与复核员"退避本就封顶"的判断分歧，以代码为准。
- `R19-S1-05`：`ArchiveZipService.cs:86-94` `new FileStream(zipPath, FileMode.CreateNew, …)` 直写最终名 → 中途失败留不可读半成品 → **成立，已修**（tmp + `File.Move`）。
## §23 整改批门禁与运行时验证（2026-10-27）

- 构建：`dotnet build .\src\DeskBox\DeskBox.csproj --configuration Debug -p:Platform=x64` → 0 错误 / 22 既有警告；产物 `src\DeskBox\bin\x64\Debug\net10.0-windows10.0.22621.0\DeskBox.dll`（07:47:56 写入，晚于构建开始，证明输出确实重写）。
- 原生：`cargo check -p deskbox-thumbnail-proxy --offline` 通过（仅既有 `AlphaThreshold` 命名警告）。
- 全量测试：6204 通过 / 11 失败 / 1 跳过 / 6216，与 R18 收尾基线逐条一致；11 条失败均为既有环境噪声（`DesktopOrganizationTests`×5、`QuickCaptureServiceTests`×3、`FileDragSafetyTests`×1、`StartupRegistryAccessTests`×1、`ModuleBoundaryContractTests.PlatformInterop_StaysInsideThePlatformDomain`×1）。
- 门禁拦下的两个由本次修复引入的真实回归：①云备份保留清理原本在上传前额外列举一次远端，使 `CloudBackupTransportTests` 的 `ListRequested` 信号提前触发、取消落在导出阶段（`TaskCanceledException` 于 `DeskBoxDataBackupService.cs:3585`）→ 改为在保留清理的同一次列举内推导保护对象，不再增加列举次数；②`TodoOrphanCleanupContractTests` 的文本序断言暴露"先删 store 再落盘"的顺序问题 → 契约改为"先落盘、再删 store"。
- 运行时验证受阻（如实记录）：新构建 exe 启动后立即退出，单实例锁被本仓库之外的 `E:\DeskBox-dev\app5\DeskBox.exe` 持有；按 AGENTS.md 只终止本仓库路径下的实例，未处理该进程。