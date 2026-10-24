# DeskBox fork 网络工作接手提示词

> 本文件写给接手本仓库 fork 网络后续工作的 agent。读三样东西即可开工:本文件全文、`docs/forks/fork-network-analysis.md` 的「〇、行动决策」(唯一权威入口)、`AGENTS.md`(全条有效)。分析报告的每条结论都经过两轮代码核对并带 file:line 证据;若你发现与实树冲突的事实,**先核实再改文档**。

## 0. 环境与身份

- 仓库 `E:\DeskBox`,分支 `wip/fix-bug`;origin=beici/DeskBox(本 fork),upstream=Tianyu199509/DeskBox(上游)。
- **提交/PR 身份只允许 `Simon <1047078635@qq.com>`**;禁止 Co-Authored-By/Generated with/任何助手署名——`.githooks/commit-msg` 与 CI 强制(新克隆先 `git config core.hooksPath .githooks`)。
- Windows + Git Bash。gh CLI 未安装;GitHub 未认证 API 限额 60 次/小时且出口为共享代理 IP、极易耗尽——**优先用 git 协议与本地对象**(`git ls-remote`、`git fetch`、本地 diff),curl 仅在必要时用。git 网络走仓库本地配置:`http.proxy=http://127.0.0.1:7897` + `http.sslBackend=schannel`(对 github.com 全局已带代理;在仓库目录外操作 git 时显式 `-c` 传这两项)。
- 构建/运行纪律(AGENTS.md 全文有效):改应用代码前**先停可执行路径在本仓库内的 DeskBox.exe**;构建 `dotnet build .\src\DeskBox\DeskBox.csproj -c Debug --no-restore -p:Platform=x64`;构建是否真落盘以 `src/DeskBox/bin/Debug/net10.0-windows10.0.22621.0/DeskBox.dll` 写时间晚于构建开始为准;测试 `dotnet test .\tests\DeskBox.Tests\DeskBox.Tests.csproj --no-restore -p:Platform=x64`(全绿 = passed==total,失败:0 也可能是中止);零售发布只走 `scripts/publish-aot-retail.ps1`。
- **架构红线**:`AppSettings` 冻结线(改 schema 必须带版本迁移)、本地化 JSON 键/占位符全语言一致(当前 12 个,合并上游后变 13,见任务一)、`docs/architecture/[重要勿删]widget_zorder_lifecycle.md`(碰 z-order 前必读)、新组件必须走共享内容窗口路径、`native/` Rust ABI 冻结(ABI 2 / capability mask 511 / 十导出)、NuGet 双 lock(`packages.lock.json` + `packages.aot.lock.json` 都要提交)。

## 1. 权威文档

- `docs/forks/fork-network-analysis.md`——fork 网络分析 + 行动决策。**〇节是唯一权威**:4 项立项 / 9 项待办池(三档)/ 不采用清单 / 上游合并任务;其余章节是证据与历史判定(部分已被核对注修正,以核对注为准)。
- `docs/architecture/current_architecture.md`——当前架构;**§Fork additions 是本 fork 自有服务清单,合并与重构不得破坏**:WidgetShowDesktopSelfHealService、WidgetCompactTransitionProgressPolicy、MusicSettingsStore(schema v10)、DesktopIconGeometryService、WidgetMarginReferenceCalculator、WidgetPeerOrderMovePlanner、WidgetTitleAppearanceSettings、QuickCaptureClipboardColorSettings、src/DeskBox.Abstractions。
- 完成任何一项后:更新报告〇节对应状态 + 文末修订记录;每项独立提交。

## 2. 任务一:上游合并(优先级最高)

现状(2026-10-24 核实,动手前先 `git fetch upstream --prune` 重新确认):

- upstream/main = `1fdf0bd9`(分析快照后零新增);`wip/fix-bug` 落后 main **34 个提交**(merge-base `bbb9e697`)——内容是 **1.5.9 发布 train**:Win11 原生右键菜单、更新体验六批、**新增韩语(语言 12→13)**、配置清空恢复提议、托盘图标隐藏样式、格子内回收站投放、长文件名三环链、隐藏修剪宽限 3s→30s+80MB 地板等。
- `upstream/feat/160-kickoff` 新增 **22 个提交**(`055a6569..1493e3bd`,领先 main 35):设置进程拆分成独立宿主进程的大特性线,**未进 main**。

### A. 合并 upstream/main(必要)

1. `git fetch upstream --prune`,确认 main 是否又有前进(以实树为准,下述行号可能漂移)。
2. `git merge upstream/main` 进 `wip/fix-bug`。
3. **冲突处理铁则——选最优解,不机械 ours/theirs**:
   - 逐处按"哪个实现更符合本仓库当前架构与〇节决策"语义取舍;
   - 上游与本仓库各自修过同一 bug 时,保留本仓库实现并在合并提交信息记录等价性;
   - 上游新功能对照报告〇节决策状态:已立项的收,不采用/放弃的丢;
   - §Fork additions 清单里的自有服务与文件合并后**行为必须不变**。
4. **约定变化——语言 12→13**:合并后本地化硬约定 = 13 个 JSON(含韩语);后续所有立项/待办项文案按 13 文件补齐并跑键覆盖一致性检查。本报告早期文字按 12 语言书写,以合并后实树为准;vi-VN 仍属未经产品决策的私扩(将成第 14 语言),判定不变。
5. **AOT 门禁重钉**:1.5.9 train 改过门禁计数(WMC1510 875→790、SettingsViewModel 可绑定属性 34→33、冒烟必需键改名),与本仓库 864 基线冲突。合并后重跑 `scripts/publish-aot-audit.ps1`,按合并后实树重钉,**禁止静默漂移**。
6. **合并后验证清单**:全量测试绿(数量以合并后为准,1.5.9 基线 5803)→ AOT 审计零漂移 → 13 语言键覆盖 → dev-restart 冒烟 → 重点回归 §Fork additions 自有服务行为(SelfHeal / CompactTransition / MusicSettingsStore 迁移 / DesktopIconGeometry / QuickCapture 颜色设置)→ **复核报告〇节核对结论中受 1.5.9 影响的行**:#1③ 修剪门控(上游改了隐藏修剪宽限与 80MB 地板)、菜单/搜索弹窗相关(1.5.9 重做右键菜单)、AOT 计数。

### B. feat/160-kickoff(观察,禁止现在合并)

- 未进 main 的设置宿主拆分线(独立宿主进程 + IPC)。与本 fork 的 settings coordinator 体系 / `DeskBox.Abstractions` 契约大面积重叠,风险高。
- 动作:定期 `git fetch upstream` 观察是否进 main;进 main 后按任务 A 流程**专项评估**(重点:layout/settings 域权威语义、宿主 IPC 面与本 fork 私有设置的冲突面)。用户点名提前采用时,先出专项冲突评估再动。

## 3. 任务二:立项实施(4 项,建议顺序)

按报告〇节「立项」表执行,以下是要点与病灶坐标(合并上游后行号可能漂移,以实树为准):

1. **拖入无响应/空包掩盖修复**(来源 agogo233 `2952c9c1`):病灶 = 拖放路由事件"到达即写"时间戳(`ContentWidgetWindow.NativeDragDrop.cs:462/1109`)+ 500ms 掩盖窗(:1545)+ `GetStorageItemsAsync` 失败产出空包无回退(`DeskBoxDragData.cs:175-232`;`FileSurfaceContent.xaml.cs:3932` 的 `SkippedCount>0` 无处理)。方案:成功才写时间戳 + 空包回退合并 + `DroppedFileBatch` Dispose 幂等;约 150 行;fork diff 直接参考;完成后回归拖放测试。
2. **启动抬升沉底修复**(来源 agogo233 `5c3a767f`):病灶 = 启动落位走"相对前台"(`WidgetManager.cs:984` → `RelativeLayerRestorePolicy.cs:35` BehindForeground → 组件插到第三方窗口正下),bedding watchdog 仅 pinned 模式。修法 = 落位走绝对桌面底(`MoveToDesktopBottom` 原语已在 `WidgetLayerService.cs:72`)+ 守卫映射到本仓库 `_sessionManager.IsInteractionActive` / `_widgetsRaisedFromTray`;**实施前读 z-order 勿删文档并出小设计**。
3. **文件格单格隐藏图标文字**(来源 PepinoLatte `30934a7`):按当前 `FileWidgetIconLayout`/`WidgetConfig` 适配(不可直搬);可空覆盖(WhenWritingNull)+ 进格子样式备份白名单 + 13 语言 + 测试。
4. **截图增强**(来源 bbkien2312 `49d306e9`/`ad4480c5`,基础 UI 在更早的 `13eded91`):**第一步先出 System.Drawing → WIC/SoftwareBitmap 的 AOT 替换设计并评审,通过才动码**(System.Drawing.Common 在 Native AOT 无官方支持);新增 NuGet(Vortice.Direct3D11)须同时更新双 lock 并重跑 AOT 审计;下游复用 `QuickCaptureClipboardService` 图像读取线,图像写剪贴板新建。

每项:独立提交(Conventional Commits,只带 Simon 身份)→ 全量测试 + AOT 门 + 13 语言 → 更新报告〇节状态与修订记录。

## 4. 任务三:待办池(9 项,按分档)

- **第一档(建议排期)**:#1 性能 O(n²)(**范围仅①**:`WidgetViewModel.ItemHydration.cs:259/287` 位置字典;②盲重载、③钩子期 Trim 经核对受既有设计门控,**不实施**)/ #5 托盘菜单 show 期 E_NOTIMPL 降级补丁 / #9 单格隐藏文字(= 任务二第 3 项,同一项)。
- **第二档(先证实再动,别自作主张)**:#6 OfflineNetwork(9 处 HttpClient 出口清单在报告〇节)/ #7 桌面图标避让 / #12 缩略图磁盘缓存(闪烁动机已被现有 `preserveExistingIconWhenMissing` 缓解)。
- **第三档(观察)**:#2 WinEvent re-bed / #4 .lnk 持久化 / #11 分页搜索(随功能立项整体做,不要单独移植策略层)。
- 疑点:单选前向拖放疑似落点偏后一格(`SortingAndWatchers.cs:102` 无前移修正)——先运行时验证再议。

## 5. 明确不做(防自作主张)

每格背景+清爽桌面(Pictus08)、AI 桌面整理线(GIT-LINCC)、独立日历格、滴答清单桥接、lmyyds1 删语言线、未经产品决策的第 14+ 语言(vi-VN)、AOT 审计放松(joeshu 式)、fork 自建更新通道、白牌化、Command API/MCP、AI harness、数据式主题包(本轮不立项,仅路线图)。完整理由见报告〇节「明确不采用 / 放弃」与第四节。

## 6. 工作方式

- 逐项推进,不同时开多条写树的实施线;每项完成即更新文档并提交。子代理并行的规则见第 7 节。
- 顺序建议:任务一 A(合并)→ 任务二 1 → 2 → 3 → 任务三第一档剩余 → 任务二 4(截图,设计先行)。
- 任何产品级取舍(第二档三项、kickoff 是否提前采用)问用户,不要替用户决定。
- 报告文档随做随更:状态、证据、修订记录一个都不能少。

## 7. 子代理使用(允许最多 5 个)

- **允许同时使用最多 5 个 subagent**。用于并行勘察与验证,不为小事开团;本报告本身就是"两个 subagent 并行深挖 + 主会话抽查关键结论"的产物,照此模式办理。
- 适合并行的场景(举例):
  - 任务一 A 合并后的验证分工:全量测试、AOT 审计与门禁重钉核对、13 语言键覆盖检查、§Fork additions 自有服务行为回归——各交一个 subagent,主会话汇总;
  - 合并冲突面的逐文件分析:按冲突文件/子系统切块,每个 subagent 产出"ours/theirs 差异语义 + 最优解建议 + 证据"清单;
  - 任务二各立项项的移植预研(病灶复核 + fork diff 精读 + 移植设计草案)可并行;
  - 大范围复核(如报告〇节核对结论在合并后是否仍然成立)。
- **分配纪律**:每个 subagent 任务单一,提示词里给足输入(文件路径、行号坐标、commit SHA、scratch 仓库路径)并规定输出格式(判定 + file:line 证据 + 代码摘录,禁止无证据推断);主会话必须亲自抽查将进入结论的关键判定(本报告历轮均如此)。
- **硬限制**:subagent 只做只读勘察、验证与设计草案;**改码与提交一律由主会话串行执行**,不同 subagent 不得各自改动工作区;涉及 `native/`、`AppSettings`、z-order 勿删文档的结论必须由主会话二次核实后方可写入文档。
