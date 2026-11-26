# Round 22 总报告：按文件簇十段审查

> 轮次：Round 22（第 22 轮全量代码缺陷审查）
> 日期：2026-10-27
> 方法：十路 SubAgent 纯静态审查（禁构建/禁运行/禁改源码/禁读 `docs/quality/**`），按**文件簇**分段，把 R18–R21 累计未逐行读的大文件一次吃透。
> 派单清单：`docs/quality/rounds/round-22/派单清单.md`
> Lead 复核记录：`docs/quality/rounds/round-22/LEAD-VERIFICATION.md`

## 0. 结论摘要

- 十段**全部交付**：S3（外壳与折叠）、S6（设置流水线）首派失效，15:11 重派后于 15:26 / 15:29 落盘。
- 十段合计立案 **134 条**：**P0 0 / P1 1 / P2 38 / P3 89 / P4 6**（计入 Lead 对 `R22-S1-01` 的改判后为 P2 37 / P3 90）。
- 合计逐行深读约 **11.4 万行**（S3 12,371、S2 14,097、S7 13,241、S9 12,574、S5 12,019、S4 11,765、S1 10,540、S10 10,458、S8 9,600、S6 ~6,700）。
- 唯一的 P1 是 `R22-S7-01`（标题点击抬升路径缺少 #553 前台归属守卫，同步 `SetForegroundWindow` 可再次挂死 UI 线程），Lead 已复核**维持 P1**。
- 无 P0：本簇最接近「必现损坏」的两条（`R22-S5-03` 恢复期重写暂存 JSON 丢未知字段、`R22-S8-01` 静默永久删除）都需要特定条件组合，不构成必现。
- Lead 复核了 8 条高价值条目（S1-01/S1-02/S1-03、S2-01/S2-03、S7-01、S8-01、S10-01）并复核 1 条结转项（R21 的 R-1 锁文件），**改判 1 条**：`R22-S1-01` 由 P2 降为 P3（托盘文字停留旧语言属显示层，不属「功能整体失效」）。
- 数据安全类条目集中在两个新簇：S5（备份/恢复/便签存储）7 条 P2、S8（文件操作与拖放权限）3 条 P2、S6（设置流水线）3 条 P2；其中 `R22-S8-01` 的「无句柄删除静默降级为永久删除」经取证确认**零售 AOT 包同样适用**（Rust 层只有回收站 QUERY/RESTORE 导出，不接管删除）。
- S3 段另有一条升级提示：`R22-S3-01`（`StoryboardSlot` 停止后是否回落基值，同一文件内两套互斥假设）当前计 P2，**若「停止即回落基值」成立则该条应为 P1** —— 定级取决于 `WidgetShell.xaml` 的声明初值，属 R23 定向补读项。

## 1. 分段与立案

| 段 | 主题 | 立案 | P1 | P2 | P3 | 深读行数 | 最大单点空白 |
|---|---|---|---|---|---|---|---|
| S1 | 应用主壳与托盘 | 10 | 0 | 3 | 7 | 10,540 | `Services/HookHealthWatchdog.cs`（331-626） |
| S2 | 文件面全簇 | 15 | 0 | 6 | 9 | 14,097 | `FileItemSurface` 模板/视觉层 |
| S3 | 外壳与折叠 | 8 | 0 | 1 | 4 | 12,371 | `Controls/WidgetShell.xaml`（940 行，仅读 ~160） |
| S4 | 浮层与截图 | 15 | 0 | 2 | 13 | 11,765 | `SearchPopupWindow.xaml` 模板层 |
| S5 | 数据与便签服务 | 16 | 0 | 7 | 9 | 12,019 | `CloudBackupService.cs` |
| S6 | 设置流水线 | 14 | 0 | 3 | 8 | 6,700 | 调用方扇出（缺口 3,300 行已声明） |
| S7 | 窗口管理与拓扑 | 12 | 1 | 4 | 7 | 13,241 | `WidgetSurfaceRegistry` claim 事务 / `ContentWidgetWindow` HWND 销毁时序 |
| S8 | 文件操作与拖放权限 | 20 | 0 | 3 | 17 | 9,600 | Rust 原生层删除/回收站实现 |
| S9 | Win32 边界 | 8 | 0 | 3 | 5 | 12,574 | `native/deskbox-native/src/` Rust 实现 |
| S10 | ViewModel 层 | 16 | 0 | 6 | 10 | 10,458 | `FileSurfaceContent*.cs` 整组视图 |

> 表中 P1/P2/P3 三列不含 P4：S3、S6 各另有 P4×3（合计 6 条，风格类，未逐条列出）。合计 134 = P0 0 + P1 1 + P2 38 + P3 89 + P4 6。

## 2. 级别分布

- 十段合计：P0 0 / P1 1 / P2 38 / P3 89 / P4 6（Lead 改判后 P2 37 / P3 90）。
- 与 R21（95 条：P0 0 / P1 1 / P2 23 / P3 69 / P4 2）相比，**P2 占比由 24% 升至 28%**：本轮的 P2 主要来自「备份/恢复」「窗口拓扑」「设置流水线」三个此前只做过模式扫描的簇，属新覆盖带来的真实增量，不是质量回退。
- 收敛信号：R18–R21 反复出现的「`async void` 逃逸」「状态标志无复位」两类在本轮仍各有多条，但形态已从「未加 try/catch」转向「加了 try 但复位点不全」（`R22-S2-02`、`R22-S10-02`），说明前一阶段的修法有效但覆盖不完整。

## 3. 重点条目（P1 / P2）

### 3.1 唯一的 P1

- **`R22-S7-01` 标题点击抬升路径缺少 #553 前台归属守卫**（`src/DeskBox/Services/WidgetLayerService.cs:955`）：兄弟方法 `BringGroupTemporarilyToFront` 在 `:899-905` 已有「前台已属本带即跳过」守卫（注释明确记录为 #553 死锁修复），而标题激活路径无条件调用 `Win32Helper.TrySetForegroundWindow`（`src/DeskBox/Platform/Win32Helper.cs:447-458` 只是 `SetForegroundWindow` + 失败日志，无非阻塞保护）。标题点击是 #553 三条热路径之一，命中「输入队列排空」即 UI 线程挂死。Lead 维持 P1。

### 3.2 数据安全（S5 / S8）

- `R22-S5-03`（P2，确定）恢复期整篇重写暂存 JSON：丢未知字段 + 枚举降级为数字（`DeskBoxDataBackupService.cs:2494` 的 `CreateDataJsonOptions` 无 `UseStringEnumConverter`，而各 Store 均启用）。
- `R22-S5-01`（P2）降低最近条目上限会不可逆丢弃超限记录及其图片（`QuickCaptureService.cs:2087-2108` `TrimRecentItemsCore` 用 `Take(max)` 后整表替换；tombstone 保留、live 超限项直接消失）。
- `R22-S5-04`（P2，高）快照清单枚举自定义目录下全部 `*.zip`，删除仅校验目录与后缀 → 目录内用户自己的 zip 可被当作旧快照删除。
- `R22-S5-05`（P2，高）scoped replace 逐文件覆盖、失败不回滚已应用域 → 可留半恢复态。
- `R22-S5-06`（P2，高）todo 重映射在保存目标库之前就删除暂存源目录。
- `R22-S5-07`（P2，确定）恢复替换主文件不轮转 `.bak`，回退源仍是恢复前内容。
- `R22-S5-09`（P2，确定）应用恢复失败即删标记与暂存，已确认事务被静默丢弃。
- `R22-S8-01`（P2，高）无窗口句柄的回收站删除会静默降级为永久删除（Lead 已复核，含 Rust 层不兜底的取证）。
- `R22-S8-02`（P2，高）超长路径无预算，`PathExists` 把探测失败当可用（`FileService.cs:2135`，`app.manifest` 无 `longPathAware`）。
- `R22-S8-03`（P2，中）零窗口句柄时「拖到回收站」静默无效（`WidgetViewModel.Operations.cs:999-1002`）。

### 3.3 UI 线程与交互

- `R22-S4-01`（P2，高）导出光栅化在 UI 线程同步执行（4K 选区 ~100MB 位图）。
- `R22-S4-02`（P2，确定）GDI 文本超 8192px 静默丢弃。
- `R22-S1-02`（P2，高）`OpenManagedStorageFromTray` 无异常守卫 + 两条 `async void` 出口 → 经 `OnUnhandledException` 无条件吞掉，用户「点了没反应」。
- `R22-S1-03`（P2，高）非 abort 的 `Bounded` 超时被计为成功 → `settings-flush` 超时仍 `TrySetResult(true)`，互斥体可能在写盘未完成时释放（不产生文件损坏，故不升 P1）。

### 3.4 状态机与残留（S2 / S10）

- `R22-S2-01`（P2）浮层「待显示栈键」永久滞留，该栈浮层再也打不开（Lead 复核维持 P2，不升 P1：切到别的栈可恢复）。
- `R22-S2-02`（P2）`_stackProjectionTransitionPending` 在异常路径上永久置位 → 拖放插入点永久失效。
- `R22-S2-03`（P2）`async void` 拖放处理器取得 deferral 后用未保护的 `Path.GetFullPath`（Lead 复核：影响是 deferral 永不 Complete 导致 OLE 事务悬挂，不是进程崩溃）。
- `R22-S10-02`（P2，高）拖入批量异常后排序模式永久停留 Manual（恢复逻辑在 `try/finally` 之外）。
- `R22-S10-01`（P2，高）文件夹计数水合用 `return` 代替 `continue`（Lead 已复核）。
- `R22-S10-03`（P2，高）`MoveStackUp/Down` 与 `CanMoveStackUp/Down` 顺序基准不一致 → 菜单可点但点了不动。
- `R22-S10-04` / `R22-S10-05` / `R22-S10-06`（P2）：`_stackOrder` 只增不减的死键、`SetSortMode` 不重置 `_stackOrder`、`FileStackGroupByDateAdded` 读写两侧被静默改写为 Kind。

### 3.5 窗口管理与拓扑（S7）

- `R22-S7-02`（P2）删除路径忽略组摘除结果、`config is null` 时整段跳过组清理 → 可持久化「组内悬空 memberId」，下次启动 `Normalize` 把 2 成员组整体丢弃。
- `R22-S7-03`（P2）组摘除回滚快照不覆盖拓扑布局服务。
- `R22-S7-04`（P2）合并回滚用克隆替换组列表，破坏引用同一性（与摘除路径的引用保持式回滚语义相反）。
- `R22-S7-05`（P2）屏幕绑定写入含完全相同的 if/else 死分支，成员绑定原地改写不发通知。

### 3.6 Win32 边界（S9）

- `R22-S9-01`（P2）`/select,"路径\"` 在反斜杠结尾路径上被 `CommandLineToArgvW` 误解 → 资源管理器定位静默失败。
- `R22-S9-02`（P2）UNC 回退路径同类引号缺陷。
- `R22-S9-03`（P2）`DeleteProcThreadAttributeList` 对未初始化缓冲区无条件调用。

### 3.7 外壳与折叠（S3）

- `R22-S3-01`（P2，若「停止即回落基值」成立则为 **P1**）`StoryboardSlot` 停止后是否回落基值，`src/DeskBox/Controls/WidgetShell.xaml.cs` 内存在两套互斥假设（`:4805-4856`/`:4858-4878`/`:5129-5159` 对照 `:4043-4050`/`:5841-5852`）——必有一方是错的，且这是本段唯一具跨调用点扩散性的系统性问题（「动画基值与动画值被混用」）。
- `R22-S3-02`（P3）`src/DeskBox/Controls/WidgetShell.xaml.cs:5670` `CompactActionRegionHighlight.Opacity *= 0.5;` 把动画瞬时值乘 0.5 写回基值，全文件无 `= 1` 恢复点。
- `R22-S3-03`（P3）`src/DeskBox/Views/WidgetWindowBase.Collapse.cs:4816-4837` 提交回调放在窗口级单槽字段，而待办移动队列按 HWND 去重，生命周期不一致会互相覆盖 → `completed` 被丢弃、过渡态只能靠 watchdog 兜底。

### 3.8 设置流水线（S6）

- `R22-S6-01`（P2，确定）`src/DeskBox/Services/SettingsService.cs:2907` 等 6 处对顶层集合无守卫解引用：`"widgets": null` 这类 schema 合法、语义非法的输入触发 `NullReferenceException`，被 `:1027` 的 `catch (Exception)` 捕获后**整份设置回落默认值**。对照 `WidgetLayoutStore.NormalizeStructure`（对 5 个集合逐个 `??=`）——同一份数据在 `widget-layout.json` 里被保护、在 `settings.json` 里不被保护。
- `R22-S6-03`（P2，高）`MusicSettingsStore` 的 `_cached` / `_writeChain` 均为实例级，而该 store 至少被 3 处独立实例化 → 两次不同实例的读-改-写必然互相覆盖，无冲突检测或合并。
- `R22-S6-05`（P2，中）`SettingsMigrationService.cs:830` 的 9→10 检查点仅以 `File.Exists` 判定迁移完成（不看文件有效性）；`:843` 的 `WaitForPendingPersist()` 在调用线程同步阻塞，而调用点位于 `SettingsService.cs:922`（`lock (_lock)` 自 `:896`）之内 = UI 线程持锁等待；`:857-872` 的 `MigrateAsync` 全仓无调用方。
- 本簇定性（S6 §0）：「防御性代码写得很多、但防线位置不对」——fsync、`.bak` 轮转、newer-schema 只读守卫、布局提交失败回滚都在，但全部建立在「`AppSettings` 内存结构永远合法」这一无人保证的前提上。

## 4. 跨段共性

- **C-1 非交互路径的静默降级**：S8-01（永久删除）、S8-03（拖到回收站无效）、S8-05（被 `Skip` 的条目计为完成）、S5-10（`TryDelete*` 静默吞异常）、S1-02（托盘动作无守卫）——共同形态是「没有用户可见确认/错误通道时，失败被记账为成功」。
- **C-2 状态标志缺少单一复位点**：S2-01（`_pendingStackPopoverKey`）、S2-02（`_stackProjectionTransitionPending`）、S10-02（`SortMode`）、S10-04/05（`_stackOrder`）、S7-11（`committedGroups` 浅拷贝）——R21 的同类修复（`_surfaceReorderPreviousSortMode`）证明「集中到单一 enter/exit 助手」是有效形态。
- **C-3 异常兜底依赖 `async void` 逃逸**：S2-03、S2-06、S4-14、S7-08、S1-02 都把「不崩溃」寄托在 `App.OnUnhandledException` 的 `e.Handled = true` 上，代价是用户侧完全静默。R21 的 V9-02 修法（逐处 try/catch + `App.Log`）应推广到本轮全部同类点。
- **C-4 顺序/排序双基准**：S10-03（`GetOrCreateOrder` vs `GetCurrentDisplayUnitOrder`）、S10-05、S2-12——`_stackOrder` 没有单一权威维护点。
- **C-5 契约与文档漂移**：S9-04/05（`OleInitialize` 静态构造、`DispatcherQueue` 静态缓存）、S7-06（墙钟当 generation）、S8-04（`DE_*` 结果码被当 Win32 码）——与 R21 的 V10 契约复核同源，建议 R23 把「平台互操作清单」做成可执行断言。

## 5. 已排除的伪缺陷

八段合计在各自 §4 排除了 **60+ 条**候选假设，其中价值最高的四条：

- S7：组摘除/跨组移动无双重归属（`WidgetGroupSettings.Normalize` 的 `Count < 2` 丢组与 `Groups.cs:1759` 的 `Count >= 2 ? group : null` 完全对齐）。
- S8：句柄绑定删除的 TOCTOU 已被「清单校验 + 身份复核 + 仅删空目录」堵死；「取消时收据声称已移动」已被 `IsCompletedShellMove` + 磁盘存在性双重过滤堵住。
- S10：语言切换后设置下拉框失选被 `SettingsComboBox.cs:47-49/83-94/96-121` 三重守卫推翻。
- S1：双武装启动看门狗、次实例不释放互斥体、托盘动画跨线程等 9 条均被代码内既有守卫推翻。

## 6. 正面结论

- **十三语言键一致性全绿**：S2、S7、S10 三段独立核对，13 个文件各 3220 键、键集与 en-US 全等、占位符无越界（S10 发现 3 处日期格式说明符差异，索引一致，属正确本地化）。
- **无 P0**，且启动链/关闭链结构在 S1 逐行读完后判定健全（`DEF-135` 提前释放互斥体的修复未见回归）。
- S9 逐条核对了结构体布局、vtable 槽位、句柄释放配对、COM 引用计数，**未发现 ABI 错位或内存安全缺陷**。
- S8 段确认 `FileService` 簇有 2,895 行测试且断言很硬，**不应写成「缺测试」**。

## 7. 未覆盖空白（R23 定向补读清单）

1. `native/deskbox-native/src/`（Rust 实现）——S8/S9 两段共同的最大空白，且 `R22-S8-01` 的零售包行为依赖它。
2. `src/DeskBox/Controls/WidgetShell.xaml`（940 行，S3 仅读 ~160 行）——`R22-S3-01` 的 P2/P1 定级**完全取决于**该文件各元素 `Opacity`/`IsHitTestVisible` 的声明初值与模板结构。
3. `src/DeskBox/Controls/WidgetContents/FileSurfaceContent*.cs` 整组视图（S2 只读了主文件，S10 完全未读）——VM 输出的唯一消费者，「活集合被外部枚举」的未证风险在此。
4. `src/DeskBox/Views/SearchPopupWindow.xaml` 模板层 + `ContentWidgetWindow.*`（3,408 行）。
5. `WidgetSurfaceRegistry` claim 事务与 `ContentWidgetWindow` HWND 销毁时序（S7 三条 P1/P2 的最终严重度依赖它）。
6. `Services/CloudBackupService.cs`（S5 空白）、`Services/HookHealthWatchdog.cs`（S1 空白）。
7. 设置流水线的调用方扇出（`WidgetGroupSettings`、`SettingsViewModel`、各 widget settings 协调器）——S6 声明缺口 3,300 行。
8. `tests/DeskBox.Tests` 的 z-order/拓扑契约测试（决定 `R22-S7-01` 是否需同时补测试）。

## 8. 下一步

> **状态（2026-10-27 16:40）**：用户指示暂停循环。Round 22 为**审查轮，未产生任何源码改动**（最近一次代码改动是 R21 第五批，12:41–12:56）；本轮成果到此为止，以下 2–4 项**未开始**。

1. ~~收齐 S3、S6~~ **已完成**：S3 15:26、S6 15:29 落盘，本报告 §0–§3、§7 已回填。
2. 未开始：`docs/quality/rectify/R22-remediation-plan.md` —— P1 必修（`R22-S7-01` 抽 `BandOwnsForeground` + 对称契约测试）、`R22-S3-01` 定级裁决（需先读 `WidgetShell.xaml`）、P2 按「数据安全 > UI 线程/死锁 > 状态残留」排序。
3. 未开始：台账追加 round-22 段（134 条 + Lead 改判 + 重派记录 + R21 三条未决项结项）、TODO 追加第 48 次循环。
4. 未开始：独立复核（V11–V15）→ 修复与门禁 → Round 23。
