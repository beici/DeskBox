# Round 22 · S10 段：ViewModel 层专项审查报告

- 审查对象：DeskBox（`E:\DeskBox`），Round 22 第 S10 段
- 审查方式：纯静态阅读（不构建、不测试、不运行、不改源码）
- 审查日期：2026-10-27
- 编号前缀：`R22-S10-nn`
- 深读总量：**10,458 行**（明细见 §1.2）

---

## 0 结论摘要

**总判断：本簇（File widget 的 ViewModel 主干 + Appearance 设置 VM）没有 P0，也没有 P1。** 数据流的主干（枚举 → 快照同步 → 排序 → 栈投影 → 渲染窗口前缀 → 水合）设计相当克制，几乎每个危险位置都写了守卫和解释性注释；本段立案的 16 条问题里，6 条是“特定条件下失效/明确副作用”，10 条是健壮性与可维护性。

最值得关注的是**三条同源问题**：`_stackOrder`（持久化键表）与 `_stackMemberOverrides`（成员表）与“当前可见顺序”三者之间没有单一权威来源，导致

- 排序模式切换对可见顺序失效（S10-05），
- `MoveStackUp/Down` 的可用性与实际行为基准不一致（S10-03），
- 删除路径不同步清理键表（S10-04 / S10-07）。

第二条主线是**“异常路径上的状态回滚”**：`ApplyImportedTransferResultsAsync` 把 `Config.SortMode` 改成 Manual 之后，恢复逻辑落在 `try/finally` 之外（S10-02），一次文件被占用的拖入就会把排序模式静默留在手动。

第三条是 **DateAdded 分组维度的读写两侧被静默改写**（S10-06），属于“序列化往返丢字段”，且让 `ScheduleStackDateBoundaryRefresh` 的午夜刷新分支变成不可达代码。

| 级别 | 数量 | 编号 |
| --- | --- | --- |
| P0 | 0 | — |
| P1 | 0 | — |
| P2 | 6 | S10-01、S10-02、S10-03、S10-04、S10-05、S10-06 |
| P3 | 10 | S10-07 ～ S10-16 |
| 合计 | 16 | |

**最值得复核的 3 条**

1. **R22-S10-02**（`WidgetViewModel.Operations.cs:232-242 / :296-313`）：拖入批量在中途抛异常时，`Config.SortMode` 被永久留在 Manual，且恢复逻辑根本不在 `finally` 里。
2. **R22-S10-01**（`WidgetViewModel.ItemHydration.cs:744-751`）：文件夹计数水合循环里把“跳过这一项”写成了 `return`，一个已删除/离线的文件夹会让其后所有文件夹本代永远拿不到计数。
3. **R22-S10-03**（`WidgetViewModel.Stacks.cs:1551-1577`）：`MoveStackUp/Down` 用持久化键表算索引、`CanMoveStackUp/Down` 用可见顺序算索引，死键一多就出现“菜单项可点、点了不动”。

**本段正面结论（可复核）**：13 个语言文件键集合完全一致（各 3220 键，交集 3220，无缺无多）；占位符仅 `FileInfo.FileModified` 在 fr-FR / pt-BR / ru-RU 使用本地日期格式，占位符索引一致，属正确的本地化而非缺陷。详见 §1.3 与 §4-6、§4-7。

---

## 1 范围与方法

### 1.1 文件簇与实测行数（read 工具口径）

| 文件 | 实测行数 | 处理方式 |
| --- | --- | --- |
| `src/DeskBox/ViewModels/WidgetViewModel.Stacks.cs` | 2602 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetViewModel.SortingAndWatchers.cs` | 1110 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetViewModel.Operations.cs` | 1097 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetViewModel.ItemHydration.cs` | 1084 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetViewModel.cs` | 483 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetViewModel.Windowing.cs` | 397 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetStackItem.cs` | 196 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetViewModel.ItemMutationBatch.cs` | 159 | 全文深读 |
| `src/DeskBox/ViewModels/WidgetViewModel.LayoutAndSettings.cs` | 407（读 270-407） | 定点深读 |
| `src/DeskBox/Features/Appearance/AppearanceSettingsViewModel.cs` | 2225 | 全文深读 |
| `src/DeskBox/Services/WidgetFileStackSettings.cs` | 719 | 全文深读 |
| `src/DeskBox/Services/SettingsService.cs` | 3060-3109、3330-3389 | 定点深读 |
| `src/DeskBox/Models/SettingsOption.cs` | 15 | 全文深读 |
| `src/DeskBox/Controls/SettingsComboBox.cs` | 123 | 全文深读 |

注意：任务书给出的行数是近似值，实测多处偏大（`Operations.cs` 993→1097、`ItemHydration.cs` 981→1084、`AppearanceSettingsViewModel.cs` 1971→2225），本报告一律以 read 工具的 `(End of file - total N lines)` 为准。

### 1.2 深读累计

`2602 + 196 + 483 + 159 + 397 + 1110 + 719 + 2225 + 15 + 123 + 1097 + 1084 + 138 + 110 = 10,458` 行。

下限 10,000 行已达成，无需在 §1.4 声明总量缺口；§1.4 只声明**同簇未读文件**。

### 1.3 交叉核对：十三语言键与占位符

用脚本比较 `src/DeskBox/Strings/*.json`（命令见 §6-3、§6-4）：

- 13 个文件键数均为 **3220**，与 en-US 的交集也是 3220，**无缺失、无多余**。
- 本段涉及的 4 个键 `Widget.Stack.ManualDefaultName`、`Widget.Validation.NameRequired`、`Widget.ManagedFolderBaseName`、`Common.Desktop` 均 13/13 存在。
- 占位符逐键比对：仅 3 处差异，全部是 `FileInfo.FileModified` 的日期格式说明符（`{1:dd/MM/yyyy HH:mm}` / `{1:dd.MM.yyyy HH:mm}` 对 en-US 的 `{1:yyyy/M/d HH:mm}`），**占位符索引一致**，属于正确的本地化处理，不立案。

### 1.4 覆盖缺口声明

本段按“行数从大到小 + 与已读簇耦合度”取舍，`src/DeskBox/ViewModels/` 下**未深读**：`SearchPopupViewModel.cs`(1350)、`GlanceWidgetViewModel.cs`(1068)、`MusicWidgetViewModel.cs`(991)、`WeatherWidgetViewModel.cs`(906) 及 `.DataProcessing.cs`(754)、`.RefreshAndLayout.cs`(500)、`TodoWidgetViewModel*.cs`(687/663/553)、`SettingsViewModel.AboutAndUpdates.cs`(625)、`TodoItemViewModel.cs`(618)、`QuickCaptureWidgetViewModel*.cs`(599/451)、`PomodoroWidgetViewModel.cs`(482)、`WidgetViewModel.Navigation.cs`(465)。这些属于**非 File 分支**，与本次立案的栈投影/排序/水合链路无直接耦合。

`src/DeskBox/Models/` 未深读 `AppSettings.cs`(570)、`SearchModels.cs`(274)、`WidgetShellSettingsSlice.cs`(267) 等，因此“序列化往返丢字段”（S10-06）只覆盖到 `WidgetFileStackSettings` 这一层的读写函数，**没有覆盖 `AppSettings` 的 JSON 特性与 `WidgetMetadata` 字典本身的往返**（见 §7）。

---

## 2 缺陷清单

| 编号 | 级别 | 位置 | 摘要 | 置信度 |
| --- | --- | --- | --- | --- |
| R22-S10-01 | P2 | `WidgetViewModel.ItemHydration.cs:744-751` | 文件夹计数水合用 `return` 代替 `continue`，一项消失即终止整代 | 高 |
| R22-S10-02 | P2 | `WidgetViewModel.Operations.cs:232-242`、`:269-286`、`:296-313` | 拖入批量异常时 `SortMode` 永久留在 Manual，恢复逻辑在 `try/finally` 之外 | 高 |
| R22-S10-03 | P2 | `WidgetViewModel.Stacks.cs:1551-1577` | `MoveStackUp/Down` 与 `CanMoveStackUp/Down` 顺序基准不一致，死键下点了不动 | 高 |
| R22-S10-04 | P2 | `WidgetViewModel.Stacks.cs:2427-2460`、`:2384-2412`；`Services/WidgetFileStackSettings.cs:448-508` | `_stackOrder` 只增不减，`Item:` 死键永久累积 | 中 |
| R22-S10-05 | P2 | `WidgetViewModel.SortingAndWatchers.cs:15-55` | `SetSortMode` 不重置 `_stackOrder`，拖过一次后改排序模式对可见顺序无效 | 中 |
| R22-S10-06 | P2 | `Services/WidgetFileStackSettings.cs:63-66`、`:154-168`；`Services/SettingsService.cs:3082-3091` | `FileStackGroupByDateAdded` 读写两侧被静默改写为 Kind，往返丢字段 | 中 |
| R22-S10-07 | P3 | `WidgetViewModel.Operations.cs:438-447`、`:453-469` | 失效快捷方式删除时不清栈成员覆盖，留下死键 | 高 |
| R22-S10-08 | P3 | `WidgetViewModel.Stacks.cs:1178-1232`、`:1234-1298` | 插入点先算后删键，新建/转换手动栈落点偏移 | 中 |
| R22-S10-09 | P3 | `WidgetViewModel.Stacks.cs:796-958`（`:835-838`）、`:460` | 多选块含栈卡片时静默跳过，无提示 | 高 |
| R22-S10-10 | P3 | `WidgetViewModel.ItemHydration.cs:575-602` | 重试判据用全量 `Items`，渲染窗口模式下恒真、必然跑满重试 | 中 |
| R22-S10-11 | P3 | `WidgetViewModel.ItemHydration.cs:1048-1069`；`LayoutAndSettings.cs:309` | 快捷方式图标刷新无 generation 守卫、无 try/catch、火忘触发 | 中 |
| R22-S10-12 | P3 | `Features/Appearance/AppearanceSettingsViewModel.cs:1914-1944` | 间距滑杆回滚路径直接重入公开 setter，无一次性重入闸 | 中 |
| R22-S10-13 | P3 | `Features/Appearance/AppearanceSettingsViewModel.cs:2008-2058`、`:2078-2086`、`:2095-2106`、`:1818-1834` | `_isSyncingPresentation` 是普通 bool，不保存/恢复外层值 | 中 |
| R22-S10-14 | P3 | `Features/Appearance/AppearanceSettingsViewModel.cs:2114-2126` | `UpdateHostEnvironment` 不校验当前 `MaterialType` 是否仍受支持 | 中 |
| R22-S10-15 | P3 | `WidgetViewModel.Stacks.cs:1798-1807` | `CleanupStacks` 不清 `_stackDisplayItems`/`_stackItems` | 低 |
| R22-S10-16 | P3 | `WidgetViewModel.ItemHydration.cs:15-34` | `EnsureFolderBackedConfig` 静默清空 `Config.Items` 与添加时间 | 低 |

---

## 3 详细论证

### R22-S10-01（P2，高）文件夹计数水合：一项消失就终止整代

**位置**：`src/DeskBox/ViewModels/WidgetViewModel.ItemHydration.cs:744-751`

```csharp
foreach (var item in folders)
{
    cancellationToken.ThrowIfCancellationRequested();
    if (generation != Volatile.Read(ref _itemHydrationGeneration) ||
        !Items.Contains(item) ||
        !Directory.Exists(item.Path))
    {
        return;          // ← 744-751
    }
```

**触发条件**：任一文件夹项在枚举快照与计数水合之间从 `Items` 消失（用户删除/移动/外部同步），或 `Directory.Exists(item.Path)` 为假（文件夹被删、网络位置离线、可移动盘拔出）。

**影响**：`return` 退出整个方法，`folders` 列表里**其后所有文件夹**本代都不再取计数。`IsFolderItemCountLoaded` 保持 `false`，而唯一的“补一次”通道是新一代水合（进文件夹、手动刷新、改名、改图标设置），所以文件夹角标会一直空着，直到用户触发一次刷新。用户看到的是“有些文件夹有数字、后面的全没有”，且刷新一下又换一批，行为显得随机。

**修法方向**：把两个条件拆开——`!Items.Contains(item)` 用 `continue`（该项已不在集合里，无需处理）；`!Directory.Exists(item.Path)` 走 `MarkFolderItemCountUnavailable(item, path, generation, ...)` 的既有分支（它会保留旧值并保持 `false` 以便重试），用 `continue` 继续下一项。同一方法的兄弟实现 `HydrateIconsAsync`（:623-632）和 `HydrateShortcutTargetsAsync`（:811-814）都是按批 `.Where(...)` 过滤而不是提前退出，本方法的不一致本身就是“写错了”的证据。

**反向求证**：尝试用已有守卫推翻——
1. `MarkFolderItemCountUnavailable`（:981-1011）确实会把 flag 保持 `false` 让下一代重试，但它只在**异常**分支被调用，`Directory.Exists` 为假走的是 `return`，连日志都没有；推翻失败。
2. `HealReleasedItemIconsIfIdle`（:552-567）会在有空图标时重启水合，但它只判 `item.Icon is null`，完全不看计数 flag；推翻失败。
3. `CanApplyHydrationResult`（:1041-1046）只影响“结果能否写入”，不影响循环是否继续；推翻失败。

**置信度**：确定（代码形状与两个兄弟方法直接对立）。

---

### R22-S10-02（P2，高）拖入批量异常：排序模式被永久改成 Manual

**位置**：`src/DeskBox/ViewModels/WidgetViewModel.Operations.cs:232-242`（切换）、`:269-286`（finally）、`:296-313`（恢复）

```csharp
activateManualSortOnSuccess && (...) && Config.SortMode != Manual
    => originalSortMode = Config.SortMode;      // 202-203 附近
       Config.SortMode = Manual;
       Config.SortDescending = false;
       NormalizeSortOrder();
       OnPropertyChanged(nameof(SortModeLabel));
...
finally
{
    ... stopwatch.Stop(); batchScope.Dispose(); log;
}
// ↑ finally 到此结束；下面的恢复逻辑在 try/finally 之外
:288-294  insertedAny && preferredStackAnchor => ApplyImportedStackInsertion(...)
:296-313  originalSortMode.HasValue => insertedAny ? PersistManualOrder() : 恢复 mode/descending + SortItems
```

**触发条件**：`activateManualSortOnSuccess` 为真（拖入/粘贴带目标插入位置）、且 `Config.SortMode != Manual`、且 upsert 循环（:244-267）中途抛异常——例如目标文件被占用、ACL 拒绝、`CreateWidgetItemAsync` 内部 I/O 失败。`ImportPathsAsync`（:124-135）在 catch 里会**先**应用部分结果再 `throw;`，所以这条路径是真实可达的，不是理论路径。

**影响**：`Config.SortMode` 停在 `Manual`、`SortDescending` 停在 `false`，`NormalizeSortOrder()` 已经把当时的顺序固化成 `SortOrder`，因此用户看到的是“文件确实插到了我想要的位置，但从这以后新文件都按插入位置排，不再按名称排”。由于 `Config` 随 `SaveDebounced` 落盘，这是**持久化副作用**，用户只能手动切回排序模式。代码注释 :316-322 自称“不会留下幽灵 Manual”，但那条保证只覆盖 `insertedCount == 0` 的情况，没覆盖异常。

**修法方向**：把“切 Manual + 记录原模式”和“恢复原模式”成对放进同一个 `try/finally`：`finally` 里若 `insertedCount == 0` 或已异常，则还原 `Config.SortMode`/`SortDescending` 并 `SortItems()`；`ApplyImportedStackInsertion` 与 `PersistManualOrder` 留在 `try` 内成功分支。`ApplyManualInsertionAsync`（:323-396）是同一模式，需同步修。

**反向求证**：
1. `EnterItemMutationScope().Dispose()`（`ItemMutationBatch.cs:116-157`）在 depth 归零且 dirty 时做 `NormalizeSortOrder` / `PersistManualOrderSnapshotIfChanged` / `PersistAddedAtTracking` / `QueueStackDisplayRebuild` / `QueuePostBatchHydration` / `RunDeferredFolderRefreshAsync`——**没有任何一处还原 `SortMode`**；推翻失败。
2. `ApplyImportedTransferResultsAsync` 的 `catch` 分支（:124-135）只处理 `IFileTransferWithCompletedResults`，且只应用结果、不还原模式；推翻失败。
3. `PersistManualOrder()`（`SortingAndWatchers.cs:260-270`）要求 `Manual && IsAtMappedRoot`，异常路径根本不执行，所以连“把顺序持久化好”的补偿都没有；推翻失败。

**置信度**：确定（控制流形状可直接读出）。

---

### R22-S10-03（P2，高）`MoveStackUp/Down` 与 `CanMoveStackUp/Down` 顺序基准不一致

**位置**：`src/DeskBox/ViewModels/WidgetViewModel.Stacks.cs:1551-1577`

- `MoveStackUp`/`MoveStackDown`（:1551-1570）用 `GetOrCreateOrder()`，即 `_stackOrder`——**持久化键表**，`OrderDisplayUnits`（:2427-2460）明确“未知键保留不删”，所以它可能含历史死键。
- `CanMoveStackUp`/`CanMoveStackDown`（:1560/:1572 起）用 `GetCurrentDisplayUnitOrder()`——**当前可见单位顺序**。

**触发条件**：用户拖拽过一次栈（写入完整 `_stackOrder`），之后删除了其中某个**非栈**成员文件。`RemoveStackMemberOverridePaths`（:2384-2412）不同步 `_stackOrder`，于是该文件的 `Item:<PATH>` 键成为死键。此时两个基准的索引空间不再相同。

**影响**：UI 侧唯一调用点 `Controls/WidgetContents/FileSurfaceContent.SelectionAndMenus.cs:1953-1963` 用 `ViewModel.CanMoveStackUp(stack.StackKey)` 决定菜单项是否可用，而点击后执行的是 `MoveStackUp`。于是出现“菜单项可点，点了没反应”或“点一次跳两格”。这是用户可感知的交互失效，且因为死键只能靠“清除自定义顺序”清掉，故障会长期存在。

**修法方向**：两者统一。最省事的是让 `MoveStackUp/Down` 也用 `GetCurrentDisplayUnitOrder()` 算目标索引，再 `MoveDisplayUnitForReorder`（:1594-1648，它本来就用可见顺序重算并覆盖 `_stackOrder`）；或者让 `CanMove*` 改用 `GetOrCreateOrder()`——但后者会把死键带来的错位暴露成“上移按钮灰掉”，更糟。推荐前者。

**反向求证**：
1. `MoveDisplayUnitForReorder`（:1594-1648）确实会用 `GetCurrentDisplayUnitOrder()` 重算并整体覆盖 `_stackOrder`，也就是说**拖拽路径是自愈的**；但 `MoveStackUp/Down` 走的是 `GetOrCreateOrder()` 分支，不经过它；推翻失败。
2. `OrderDisplayUnits`（:2427-2460）把未知键保留在排序结果里但不产生显示单位，所以死键只影响“键在数组里的下标”，不影响可见单位集合——这正是索引错位的机制，反而确认了缺陷。
3. `ClearStackDisplayOrderOverride`（:1161-1176）能清掉死键，但它是用户手动操作，不是自动恢复；推翻失败。

**置信度**：高（两处代码基准不同是确定的；“点了不动”的具体表现依赖死键分布，属推断）。

---

### R22-S10-04（P2，中）`_stackOrder` 只增不减，`Item:` 死键永久累积

**位置**：`WidgetViewModel.Stacks.cs:2427-2460`（保留未知键）、`:2384-2412`（删除路径不动键表）；`Services/WidgetFileStackSettings.cs:448-508`（只清 `Manual:` 前缀）

**触发条件**：任何“曾经进入过 `_stackOrder` 的文件被删除/移出”的路径。`_stackOrder` 在第一次拖拽（`MoveDisplayUnitForReorder` :1594-1648）时被写成**全部可见单位**的完整键表，此后每次删除都会留下一条死键。

**影响**：
1. 元数据单调增长：`FileStackGroupOrder` 会随使用年限线性膨胀（每删一个拖拽过的文件 +1 条），`SetStackOrder` 每次全量序列化，`OrderDisplayUnits` 每次 rebuild 全量排序比对。
2. 死键是 S10-03 的直接触发器，也是 S10-07 的产物。
3. `PruneOrphanedManualStackMetadata`（`WidgetFileStackSettings.cs:448-502`）的 `IsOrphanedManualKey`（:504-508）只认 `Manual:` 前缀，`LooseItemOrderKeyPrefix = "Item:"`（:21-22）**永不清理**；`RebaseManagedFolderPaths`（:373-441）也只重写不删。

**修法方向**：在 `RebuildStackDisplayItems` 末尾（:1976-2063，`_stackItems` 死键清理的同一位置）用当前可见单位键集合裁剪 `_stackOrder`；或在 `RemoveItemByPath`（`SortingAndWatchers.cs:844-871`）里同步移除 `Item:<path>` 键。前者更集中，且能顺带修掉历史脏数据。

**反向求证**：
1. `OrderDisplayUnits` 的注释明确说未知键保留是为了“不丢用户顺序”（对重命名/临时不可见是必要的），所以“保留”本身是设计而非疏忽；但**删除**语义下保留没有意义，缺的是“何时该裁”的判断；推翻失败（缺陷仍成立，只是修法需要区分“临时不可见”和“已删除”）。
2. `UpdateStackMemberOverridePath`（:2337-2382）在重命名时同步了 `Item:` 键，说明作者知道键表会漂移；`RemoveStackMemberOverridePaths`（:2384-2412）却只处理成员表——不对称本身就是证据。
3. `WidgetFileStackSettings.PruneOrphanedManualStackMetadata` 由 `NormalizeOverrides`（:664-693）在 `SettingsService.cs:2993` 调用，是唯一的全局清理入口；它明确不碰 `Item:` 键；推翻失败。

**置信度**：高（累积是确定的）；“影响严重程度”按 P2 下限计，因为不会崩也不会丢文件。

---

### R22-S10-05（P2，中）`SetSortMode` 不重置 `_stackOrder`

**位置**：`src/DeskBox/ViewModels/WidgetViewModel.SortingAndWatchers.cs:15-55`

`SetSortMode` 的三种分支（同模式翻转 `SortDescending` / 切到 Manual / 切到自动模式 `Items.Clear()` + 逐个 `Add` + `NormalizeSortOrder`）**全程不触碰 `_stackOrder`**。而 `RebuildStackDisplayItems` 的顺序由 `OrderDisplayUnits`（`Stacks.cs:2427-2460`）决定，它优先按 `_stackOrder` 排。

**触发条件**：用户拖拽过一次栈 → `_stackOrder` 已包含全部单位 → 之后在设置里改“排序方式”（`FileStackOrderBy`）或改 `SortMode`。

**影响**：可见顺序不变。用户改“按名称”/“按修改时间”后列表纹丝不动，只有退出并清除自定义顺序（`ClearStackDisplayOrderOverride`，`Stacks.cs:1161-1176`，UI 入口 `FileSurfaceContent.SelectionAndMenus.cs:1644`）才恢复。这属于“特定条件下功能失效”，但因为存在明确的用户出口，定 P2 而非 P1。

**修法方向**：`SetSortMode` 与 `FileStackOrderBy` 的 setter 在“用户显式改变排序依据”时清 `_stackOrder`（`SetStackOrder(Config, null)`），把“显式排序意图”优先于“历史拖拽顺序”。注意不要清 `_stackMemberOverrides`——手动栈的分组应当保留。

**反向求证**：
1. `ApplyStackSettings`（`Stacks.cs:1845-1910`）只在 `sourceChanged` 时同步并通知 `VisibleItems`，它不改 `_stackOrder`；推翻失败。
2. `SynchronizeItemsOrderFromStackProjection`（:1912-1974）在投影关闭时把可见顺序拍平进 `Items`——方向相反（栈顺序 → 条目顺序），不能用于“改排序依据”；推翻失败。
3. `ClearStackDisplayOrderOverride` 是存在的用户出口，且不清成员覆盖（:1161-1176），说明“清键表、留成员表”是被接受的做法——这正是修法方向的先例，不构成推翻。

**置信度**：中（`SetSortMode` 与 `_stackOrder` 无交集是确定的；“改排序模式无效”是行为推断，未运行验证）。

---

### R22-S10-06（P2，中）`FileStackGroupByDateAdded` 读写两侧被静默改写为 Kind

**位置**：
- 读：`src/DeskBox/Services/WidgetFileStackSettings.cs:46-67`，其中 `:63-66`
  `return normalized == FileStackGroupByDateAdded ? FileStackGroupByKind : normalized;`
- 写：同文件 `:154-168`（`SetGroupByOverride` 同样把 DateAdded 写成 Kind）
- 全局默认值：`src/DeskBox/Services/SettingsService.cs:3082-3091`（`NormalizeOrganizerSettings` 同样改写）

而下游仍把它当活模式：`WidgetViewModel.Stacks.cs:2574-2601`（`ScheduleStackDateBoundaryRefresh` 只在 `FileStackGroupByDateAdded/DateModified` 时排午夜刷新）、`Services/WidgetStackGroupingService.cs:74/183/193`、`Services/FileStackSettingsCoordinator.cs:63`。

**触发条件**：任何把 `DateAdded` 写入分组维度的来源——旧版本设置文件、手工编辑、将来 UI 恢复该选项。写入成功，但下一次读取/归一化即变成 `Kind`。

**影响**：
1. **序列化往返丢字段**：写入 `DateAdded` → 读回 `Kind`，用户的分组选择被静默替换成“按类型”。
2. `ScheduleStackDateBoundaryRefresh` 的 `FileStackGroupByDateAdded` 分支成为**不可达代码**（死分支），而 `DateModified` 分支仍可达——两行并排，一行永远不成立，属于会误导后续维护者的“半死代码”。
3. 分组结果变化会连带触发 `QueueStackDisplayRebuild`，即用户看到的分组形态与所选维度不符。

**修法方向**：二选一，不能停在中间态——(a) 若产品上已废弃 DateAdded，就在 `FileStackOptionKinds.NormalizeGroupBy` 层统一拒绝，并**同时删掉** `ScheduleStackDateBoundaryRefresh` 与 `WidgetStackGroupingService` 里的 DateAdded 分支、删掉 UI 选项；(b) 若仍支持，就去掉三处改写，让往返保真。当前“读写改写 + 下游当活模式”是最坏的组合。

**反向求证**：
1. 改写是不是“为了兼容旧数据的一次性迁移”？——`NormalizeOverrides` 每次加载都跑（`SettingsService.cs:2993`），不是一次性；且 `SetGroupByOverride`（写入侧）也改写，说明不是迁移而是永久策略；推翻失败。
2. 下游的 DateAdded 分支是不是也有自己的改写保护？——`Stacks.cs:2581` 只是读 `FileStackGroupBy == SettingsService.FileStackGroupByDateAdded`，没有；推翻失败。
3. `SettingsService.cs:241` 仍定义 `public const string FileStackGroupByDateAdded`，说明常量是活的，与改写形成矛盾；推翻失败。

**置信度**：中（代码事实确定；“是否为有意废弃”需要产品确认，故不定 P1）。

---

### R22-S10-07（P3，高）失效快捷方式删除时不清栈成员覆盖

**位置**：`src/DeskBox/ViewModels/WidgetViewModel.Operations.cs:438-447`（`OpenItem`）与 `:453-469`（`OpenItemAsync`）

```csharp
if (status == ShortcutStatus.ShortcutDeleted)
{
    RemoveItemByPath(item.Path);        // 只做这一件事
}
```

对比同一文件里所有其他删除/移出路径都成对调用：`:499`（`MoveItemBackToDesktopAsync`）、`:714`（`HandleItemsMovedOutAsync`）、`:907`/`:956`（`DeleteItemsAsync` 两条分支）、`:1026`（`DeleteDroppedPathsForBinAsync`）。

**触发条件**：双击一个目标已不存在的快捷方式，走 `ShortcutDeleted` 分支。

**影响**：`Item:` 顺序键与手动栈成员条目残留，成为 S10-04 的脏数据来源；若该快捷方式曾属于手动栈，栈的成员数会与真实文件数不符（`PruneOrphanedManualStackMetadata` 只在持久化成员 < 2 时才把整个手动栈判为孤儿，成员数 ≥ 2 时不会清理）。

**修法方向**：与兄弟路径对齐，补 `RemoveStackMemberOverridePaths(new[] { item.Path })`，并与 `RemoveItemByPath` 放进同一个批量作用域，避免逐项 `UpdateWidget`/`SaveDebounced`。

**反向求证**：`RemoveItemByPath`（`SortingAndWatchers.cs:844-871`）内部会清图标缓存、`RemoveAt`、`Untrack`、`RemoveFileAddedAt`——**不含任何栈元数据处理**；`Items.CollectionChanged` 触发的 `QueueStackDisplayRebuild` 只重建显示，不回写持久化键表；推翻失败。

**置信度**：确定（不对称可直接对比）。

---

### R22-S10-08（P3，中）手动栈插入点先算后删键，落点偏移

**位置**：`WidgetViewModel.Stacks.cs:1178-1232`（`CreateManualStack`）、`:1234-1298`（`ConvertStackToManual`）

`CreateManualStack`：`:1192` 先算 `insertionIndex`，`:1199-1204` 才 `currentOrder.RemoveAll(Manual:* 且未被 `_stackMemberOverrides` 覆盖)`。`ConvertStackToManual`：`:1246` 先算，`:1268-1280` 才删。

**触发条件**：`_stackOrder` 里存在“已被剪除的手动栈键”（孤儿 Manual 键）且位置在插入点之前。

**影响**：删除这些键后数组变短，`insertionIndex` 指向的真实位置前移，新栈落在用户预期之后若干格。属于可见但不严重的排序错位。

**修法方向**：先 `RemoveAll`，再用 `ResolveManualStackInsertionIndex`（:2250-2286）算插入点。

**反向求证**：`ResolveManualStackInsertionIndex` 本身只按 `GetCurrentDisplayUnitOrder()` 定位锚点，不感知待删键；`SetStackOrder`（:1153-1159）无校验直接赋值；推翻失败。孤儿 Manual 键确实存在——`PruneOrphanedManualStackMetadata`（`WidgetFileStackSettings.cs:448-502`）只在持久化成员 < 2 时清，若某手动栈被删到 0 个成员但 `_stackOrder` 在内存里仍有键，rebuild 期间就会出现；`ClearStackDisplayOrderOverride` 也不会清成员表。所以触发面窄但真实。

**置信度**：中。

---

### R22-S10-09（P3，高）多选块含栈卡片时静默跳过

**位置**：`WidgetViewModel.Stacks.cs:796-958`，关键行 `:835-838`

```csharp
if (item is WidgetStackItem) continue;   // 多选块里静默丢弃栈卡片
```

单选路径 `:460` 也直接 `return false`（栈卡片不可拖）。

**触发条件**：用户框选“若干文件 + 一个折叠栈卡片”，拖到目标位置。

**影响**：文件被移动，栈卡片原地不动，**没有任何提示或部分失败反馈**。用户会认为拖拽部分失败或顺序错乱。因为栈卡片的“移动”语义本来就与文件不同（移动的是显示单位），静默跳过在实现上可理解，但对用户是明确的行为不一致。

**修法方向**：块内出现栈卡片时整体返回 `false`（让 view 侧走“不可拖”的既有反馈路径），或对栈卡片按 display-unit 语义一起重排。

**反向求证**：`TryComputeItemBlockReorder`（`SortingAndWatchers.cs:213-254`）与 `ApplyBlockReorder`（:174-207）只处理 `Items` 下标，`WidgetStackItem` 不在 `Items` 里，所以视图层无法通过别的路径补偿；推翻失败。

**置信度**：确定（代码形状），影响程度 P3。

---

### R22-S10-10（P3，中）图标重试判据用全量集合，渲染窗口模式下恒真

**位置**：`WidgetViewModel.ItemHydration.cs:575-602`，判据在 `:584-591`

```csharp
if (generation != ... || !Items.Any(item => item.Icon is null)) return;
await Task.Delay(s_iconHydrationRetryDelays[...], ct);
await HydrateIconsAsync(generation, clearCacheBeforeLoad: true, ct);
```

实际水合范围是 `HydrationUniverseItems`，在非栈模式下等于 `RenderedItems`（渲染窗口前缀，`WidgetViewModel.Windowing.cs:79-81`；常量 `RenderWindowInitialSize = 30`、`RenderWindowGrowChunk = 200`，`Windowing.cs:26-28`）。

**触发条件**：文件夹条目数 > 渲染窗口覆盖数（>30 起步），即几乎所有真实文件夹。

**影响**：窗口外永远有 `Icon is null` 的项 → 判据恒真 → 每次水合必然跑满 `IconHydrationRetryCount` 次重试，每次重试都带一次 `clearCacheBeforeLoad: true`（对前缀内未加载项清缓存）与一次 `Task.Delay`。这是“每次进文件夹都多付的固定开销”，不是功能失效，故 P3。

**修法方向**：判据改成 `HydrationUniverseItems.Any(item => item.Icon is null)`，与 `HealReleasedItemIconsIfIdle`（:552-567）保持一致。

**反向求证**：`HydrateIconsAsync` 内部第二层过滤（:626 `.Where(item => Items.Contains(item) ...)`）确实保证了**不会重复做无用功**（前缀已加载完时 `items` 为空、循环体不执行），所以开销是“若干次 Delay + 一次空枚举”而非全量重取；这削弱了严重程度但不推翻“判据写错”的事实。

**置信度**：中。

---

### R22-S10-11（P3，中）`RefreshShortcutIconsAsync` 无守卫、无异常处理、火忘触发

**位置**：`WidgetViewModel.ItemHydration.cs:1048-1069`；触发点 `WidgetViewModel.LayoutAndSettings.cs:309`（`_ = ApplySettingsChangesAsync();`）与 `:386`（`await RefreshShortcutIconsAsync();`）

**触发条件**：设置里切换“隐藏快捷方式箭头”（`shouldRefreshShortcutIcons`），随后在刷新完成前切换文件夹 / 换语言 / 再改一次设置。

**影响**：
1. 无 `CanApplyHydrationResult` / generation 校验 → 旧任务把图标写回已不在 `Items` 里的项，或覆盖更新的一次刷新。
2. 无 `try/catch`，而入口是 `_ = ApplySettingsChangesAsync()` 火忘 → 异常成为未观察任务异常，该次设置应用**静默中止**（后续 `RefreshAllIcons` 等分支不再执行）。
3. 两次快速改设置会并发跑两遍全量快捷方式图标提取。

**修法方向**：复用 `CanApplyHydrationResult(item, expectedPath, generation)` 守卫；包 `try/catch` 记 `App.Log`；入口改为 `_ = ...ContinueWith` 或给 `ApplySettingsChangesAsync` 加统一 catch。

**反向求证**（线程安全部分已排除）：`OnSettingsChanged`（`LayoutAndSettings.cs:283-294`）先判 `_dispatcherQueue.HasThreadAccess` 再 `TryEnqueue`，`ApplySettingsChangesAsync` 的 `await` 在 UI 线程恢复，所以**不是**跨线程写属性——这一半是伪缺陷（见 §4-3），只剩守卫与异常处理问题。

**置信度**：中。

---

### R22-S10-12（P3，中）间距滑杆回滚直接重入公开 setter

**位置**：`Features/Appearance/AppearanceSettingsViewModel.cs:1914-1944`

```csharp
field = value; OnPropertyChanged(propertyName); OnPropertyChanged(textPropertyName);
if (_isSyncingPresentation) return;
AppearanceValueUpdate update = updateWrite(value);
if (!update.Committed) { reenter(update.Value); return; }   // ← 直接重入公开 setter
SyncDensitySelection();
AppearanceValueCommitted?.Invoke();
```

**触发条件**：`updateWrite` 返回未提交（例如保存闸门判定值非法或正在批量应用）。

**影响**：`reenter` 是 `HorizontalSpacingScale = v` 之类的公开 setter，会再次进入 `ApplySpacingScaleChange`。当前 `updateWrite` 的归一化是幂等的，所以最多两跳就收敛（第二次 `Math.Abs(v - field) <= epsilon` 直接返回），**不会无限递归**。风险在于这是一条“靠被调用方幂等性兜底”的隐式约定：任何将来出现的“始终不提交”实现都会把这里变成 setter↔setter 递归。

**修法方向**：加 `_isRevertingSpacingScale` 一次性闸（或用 `_isSyncingPresentation` 的语义扩展），保证回滚只发生一次。

**反向求证**：三个 spacing setter（`:1197-1207`、`:1212-1222`、`:1227-1237`）都是 `ref` 字段直传，`Math.Abs(value - field) > EqualityEpsilon`（`EqualityEpsilon = 0.0001`，:32）是入口守卫——这条守卫正是让递归收敛的原因，所以“递归爆炸”不成立，只剩“约定脆弱”。据此定 P3 而非 P2。

**置信度**：中（脆弱性是确定的，故障是假设的）。

---

### R22-S10-13（P3，中）`_isSyncingPresentation` 不可嵌套

**位置**：`AppearanceSettingsViewModel.cs:2008-2058`（`SyncPresentation`）、`:2078-2086`（`UpdateThemeSelection`）、`:2095-2106`（`UpdateAccentPresentation`）、`:1818-1834`（`ApplyDensityPreset`）

四处统一是 `_isSyncingPresentation = true; try { ... } finally { _isSyncingPresentation = false; }`，**不保存也不恢复外层值**。

**触发条件**：任一“在同步过程中调用另一个同步方法”的嵌套。

**影响**：内层 `finally` 把标志清成 `false`，外层后续的字段赋值不再被抑制 → 同步过程中把中间态逐条写回设置（并触发 `AppearanceValueCommitted` 链路），可能造成“打开设置页就把某些值改掉”的诡异现象。

**修法方向**：改成 `int _presentationSyncDepth` 计数（`++`/`finally --`，判定用 `> 0`）。

**反向求证**（逐个排查当前是否有嵌套，结论：**没有**）：
- `SyncPresentation` 内 `LayoutDensity = ...` 的 setter 在 `_isSyncingPresentation` 处提前 return（:1044-1047），不会进 `ApplyDensityPreset`；
- `ApplyDensityPreset` 只在 `LayoutDensity` setter 的非同步分支被调用；
- `UpdateThemeSelection` / `UpdateAccentPresentation` 由外部事件（`ThemeService` / 强调色变更）触发，不在上述三者内部。
因此当前是**潜伏缺陷**，不是现存故障——这正是定 P3 而非 P2 的理由。

**置信度**：中（结构性脆弱确定，现网无触发点）。

---

### R22-S10-14（P3，中）`UpdateHostEnvironment` 不校验当前 `MaterialType`

**位置**：`AppearanceSettingsViewModel.cs:2114-2126`

```csharp
_supportedMaterialKinds = supportedMaterialKinds;
_cachedMaterialTypeNames = null;
OnPropertyChanged(nameof(AvailableMaterialTypeOptions)); ...
```

**触发条件**：切换 Windows 10 兼容模式（`windows10Compatibility`）导致受支持材质集合缩小，而当前 `MaterialType` 恰是被移除的那一个（如 Mica/Acrylic）。

**影响**：`AvailableMaterialTypeOptions` 不再包含当前值；`SettingsComboBox.ApplyValueToSelection`（`Controls/SettingsComboBox.cs:104-110`）找不到匹配项就直接 `return`，下拉框显示为空但 `MaterialType` 仍是旧值继续被应用——用户看到“材质：空”，而窗口仍用旧材质，无法通过该下拉框纠正（因为再选一个值才会覆盖）。

**修法方向**：更新环境后若当前值不在新列表内，回退到首个受支持项并写回设置 + 通知。

**反向求证**：`SettingsComboBox` 的 `OnSelectionChanged`（:83-94）在 `SelectedItem is not SettingsOption` 时直接 return，所以**不会**把 null 写回 `MaterialType`——这排除了“值被清空”的更严重后果，只剩“显示为空 + 值陈旧”。据此定 P3。

**置信度**：中。

---

### R22-S10-15（P3，低）`CleanupStacks` 不清投影集合

**位置**：`WidgetViewModel.Stacks.cs:1798-1807`

`CleanupStacks` 解绑 `Items.CollectionChanged`、停日期边界计时器并解绑 `Tick`，但**不清** `_stackDisplayItems` / `_stackItems`，二者仍持有全部 `WidgetItem` 引用（含图标位图引用链）。

**触发条件**：`Dispose()`（`WidgetViewModel.cs:431-459` 调 `CleanupStacks()`）后 VM 仍被 view 短暂持有。

**影响**：整棵栈投影图与所有 `WidgetItem` 在 GC 前存活，与 `Dispose` 的意图不符。因为 `ReleaseUnrenderedItemIcons`（`ItemHydration.cs:495-514`）在 `_isDisposed` 时早退，图标不会被释放。

**修法方向**：`_stackDisplayItems.Clear(); _stackItems.Clear();`（以及 `_stackMemberOverrides` 视需要）。

**反向求证**：`WidgetViewModel.Dispose`（:431-459）确实置 `_isDisposed = true` 并取消 `folderNavigation`/`ItemHydration`，`Items` 也会随 VM 一起被回收——所以这是“持有时间被延长”而非泄漏；定 P3/低。

**置信度**：中。

---

### R22-S10-16（P3，低）`EnsureFolderBackedConfig` 静默清空条目与添加时间

**位置**：`WidgetViewModel.ItemHydration.cs:15-34`

```csharp
Config.FollowsDefaultStoragePath = true;
Config.ManagedFolderName = ...;
Config.MappedFolderPath = Path.Combine(root, Config.ManagedFolderName);
Directory.CreateDirectory(Config.MappedFolderPath);
Config.Items.Clear();          // ← 无确认、无备份
ResetAddedAtTracking();
_settingsService.SaveDebounced();
```

**触发条件**：`MappedFolderPath` 为空。正常创建流程下这是“新建 widget”，行为正确；但 `RefreshFromConfigAsync`（`Operations.cs:578-609`）无条件调用它，所以任何导致该字段丢失的配置损坏/迁移事故都会走到这里。

**影响**：该 widget 的持久化顺序（`Config.Items` 的 `SortOrder`）与 `FileAddedAt` 追踪被静默清空。文件本身不动，属于**元数据丢失**。

**修法方向**：仅在 `Config.Items.Count == 0` 或显式“新建”调用链时清空；否则只补 `MappedFolderPath` 并保留既有条目。

**反向求证**：清空的合理性在于“换了新目录后旧条目路径必然失效”；但 `MappedFolderPath` 为空时旧条目本应也指向旧目录，所以清空对“目录丢失”场景是对的、对“字段丢失”场景是错的——两者不可区分，故定 P3/低。

**置信度**：低（触发面窄）。

---

## 4 已排除的伪缺陷

以下 8 条曾被列为候选，用代码里已有的守卫成功推翻，记录在此以免后续重复立案。

**4-1 语言切换后设置下拉框失选 / null 写回 `Theme`（推翻）**
`RefreshLocalization`（`AppearanceSettingsViewModel.cs:2132-2184`）清空全部 19 个 `_cached*Names` 并逐项 `OnPropertyChanged`，`AvailableXxxOptions` 每次 get 新建 `SettingsOption[]`，ItemsSource 因此被整体替换，表面上会让 ComboBox 丢选中项。但 `Controls/SettingsComboBox.cs` 专门处理了这一点：`:47-49` 用 `RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, OnItemsSourceChanged)` 在换源后重排一次 `ApplyValueToSelection`；`:83-94` 的 `OnSelectionChanged` 在 `SelectedItem is not SettingsOption` 时直接 return，**换源瞬间的清空不会把 null 写回**；`:96-121` 按 `option.Value` 值相等重新选中。三者合起来使该路径安全。**确定伪缺陷。**

**4-2 `_pendingFolderRefreshAfterBatch` 只置位不标脏，延迟刷新永不执行（推翻）**
`ItemMutationBatch.cs:131` 确实是 `if (depth > 0 || !dirty) return;`，看起来“置位 pending 但没置 dirty 就丢了”。但 grep 全部置位点：`ItemHydration.cs:155-156`、`SortingAndWatchers.cs:459-460` 都是紧邻两行成对调用 `MarkItemMutationBatchDirty()`，消费者 `ItemMutationBatch.cs:152-154` 在 finally 里读取。**确定伪缺陷。**

**4-3 跨线程写 `item.Icon`（推翻）**
`RefreshShortcutIconsAsync`（`ItemHydration.cs:1048-1069`）在 `await` 之后直接赋 `item.Icon`，看起来是后台线程改可绑定属性。但唯一入口 `OnSettingsChanged`（`LayoutAndSettings.cs:283-294`）先判 `_dispatcherQueue.HasThreadAccess`，否则 `TryEnqueue`，`ApplySettingsChangesAsync` 的续体在 UI 线程恢复。**线程安全成立**（守卫缺失问题另立 S10-11）。**确定伪缺陷。**

**4-4 `CancelItemHydration` 在 CTS 已 Dispose 后调用会抛（推翻）**
`ItemHydration.cs:352-367` 的 `Interlocked.Exchange` 取到旧 CTS 后立刻 `Cancel()`，与旧代的 `finally`（:461-469）存在竞态窗口。但 `CancelItemHydration`（:421-433）catch 了 `ObjectDisposedException`，且 `finally` 先 `CompareExchange(..., null, cancellation)` 再 `Dispose()`，双重保护。**确定伪缺陷。**

**4-5 `HealReleasedItemIconsIfIdle` 在栈模式下被 `WidgetStackItem` 的 null 图标反复触发（推翻）**
该方法（`ItemHydration.cs:552-567`）遍历 `HydrationUniverseItems`。若栈模式下该属性返回 `RenderedItems`（含 wrapper），wrapper 的 `Icon` 恒为 null 会让每次调用都重启水合。但 `HydrationUniverseItems => UsesStackProjection ? Items : RenderedItems`（`WidgetViewModel.Windowing.cs:79-81`），栈模式下返回的是**不含 wrapper** 的 `Items`。**确定伪缺陷。**

**4-6 十三语言键不一致（推翻）**
13 个文件各 3220 键，与 en-US 交集 3220，无缺失、无多余。命令见 §6-3。

**4-7 占位符不一致（推翻）**
逐键比对占位符集合，仅 `FileInfo.FileModified` 在 fr-FR / pt-BR / ru-RU 使用 `{1:dd/MM/yyyy HH:mm}` 与 `{1:dd.MM.yyyy HH:mm}`，**占位符索引 `{0}`、`{1}` 与 en-US 完全一致**，差异仅在日期格式说明符，属正确的本地化。命令见 §6-4。

**4-8 `MoveDisplayUnitForReorder` 会丢掉 `_stackOrder` 的历史键（部分推翻）**
该函数（`Stacks.cs:1594-1648`）确实用 `GetCurrentDisplayUnitOrder()` 重算并整体覆盖 `_stackOrder`，因此**拖拽路径会自愈死键**。但删除路径不经过它，S10-03/S10-04 仍然成立。这一条作为“拖拽会导致顺序丢失”的候选被推翻，同时它反过来确认了“键表缺乏统一维护点”的判断。

---

## 5 观察项与架构隐患

**5-1 `_stackOrder` / `_stackMemberOverrides` / 可见顺序三源并存（架构级）**
本段 4 条缺陷（S10-03、S10-04、S10-05、S10-07）全部源于“顺序/成员关系有两套持久化表示 + 一套运行时表示，且没有单一权威”。建议在 `RebuildStackDisplayItems`（`Stacks.cs:1976-2063`）末尾集中做一次“键表规约”，把 `_stackOrder` 变成可见单位的纯函数输出，而不是独立可变状态。

**5-2 `VisibleItems` 返回活集合，且被外部直接枚举**
`Stacks.cs:36-38` 的 `VisibleItems` 直接返回 `_stackDisplayItems`（非快照）。XAML 实际绑定的是 `Windowing.cs:30` 的 `RenderedItems`（前缀镜像），但 `Services/WidgetManager.Groups.cs:1649` 直接 `fileSurface.ViewModel.VisibleItems.Count()`、`FileSurfaceContent.ItemVisuals.cs:1257` 与 `FileSurfaceContent.StackPopover.cs:2999` 直接 `foreach` 枚举。任何在枚举过程中触发的 rebuild（`RebuildStackDisplayItems` 会 `Move`/`Insert`/尾删 `_stackDisplayItems`，:2522-2548）都会让这些枚举抛 `InvalidOperationException`。当前这些调用点是否都在“安全窗口”内未证（见 §7）。建议对外暴露快照或只读包装。

**5-3 枚举中修改集合：本簇未见直接违规（正面结论）**
逐处核对——`SyncFolderItems`（`ItemHydration.cs:238-244`）倒序 `for`；`ApplyReconciledManualOrder`（:322-350）倒序 + 位置索引；`RefreshItemDisplayNames`（:1071-1083）只改属性不改集合；`HydrateFolderItemCountsAsync`（:743）遍历的是快照 `List`；`ReleaseUnrenderedItemIcons`（:504）只改属性。**没有发现“在枚举中修改集合”的直接违规**，值得记录。

**5-4 栈投影的每次 rebuild 都是 UI 线程热点**
`RebuildStackDisplayItems`（:1976-2063）先把**所有** `Items` 的 `IsStackChild = false`（:1983-1986，逐项属性通知），再 `WidgetStackGroupingService.Group(...)`，再 `CreateStackItem` 对每个单位调 `stack.Update(...)`（:2462-2501，`WidgetStackItem.Update` 内部发 15 个通知，`WidgetStackItem.cs:88-165`）。大文件夹 + 频繁 `ShellKind` 水合（`ItemHydration.cs:1013-1039` 每个类别变化的项都 `QueueStackDisplayRebuild`）时会放大。虽有 dispatcher 队列合并，但仍是 O(单位数 × 通知数)。

**5-5 `CompareItems` 的文件夹优先与 `SortDescending` 顺序**
`SortingAndWatchers.cs:1079-1109`：文件夹优先判断在 `return Config.SortDescending ? -result : result;` **之前**（`if (left.IsFolder != right.IsFolder) return left.IsFolder ? -1 : 1;`），所以降序时文件夹仍在前（合理）；但 Manual 分支用 `SortOrder` 比较后同样被取反，即 `Manual + SortDescending = true` 会**反转手动顺序**。而 `SetSortMode`（:15-55）在切到 Manual 时只 `NormalizeSortOrder` + `SyncConfigItemsOrder`，不清 `SortDescending`。是否可达取决于 UI 是否允许在 Manual 下切降序，未证。

**5-6 命名误导**
`PrepareStackDisplayForReuse`（`Stacks.cs:1057-1081`）调用 `PerformanceLogger.RecordStackProjectionReuseSkip()`，但它走的是**复用**路径而非跳过路径。计数口径与命名相反，会让性能统计读反。

**5-7 `AvailableXxxOptions` 每次 get 新建数组是 AOT 约束下的正确取舍**
`AppearanceSettingsViewModel.cs:299-307` 有明确注释：hidden read-only-array 类型无法跨 WinRT ABI，AOT 下 `ItemsSource` 会空。代价是每次通知重建 19 个数组（其中 5 个还每次重建本地化字典），属于**有意的性能换正确性**，记录在案不作为缺陷。

**5-8 `IsStackChild` 全量清零带来的通知风暴（与 5-4 同源）**
可考虑改为“只对从 true 变 false 的项发通知”（`RebuildStackDisplayItems` 目前对所有项无条件赋值）。

---

## 6 可复核命令

以下命令均为只读，可直接复现本报告的关键结论。

**6-1 行数复核（read 工具口径）**

```
glob  src/DeskBox/ViewModels/*.cs
read  src/DeskBox/ViewModels/WidgetViewModel.Stacks.cs
read  src/DeskBox/ViewModels/WidgetViewModel.Operations.cs
read  src/DeskBox/ViewModels/WidgetViewModel.ItemHydration.cs
read  src/DeskBox/ViewModels/WidgetViewModel.SortingAndWatchers.cs
read  src/DeskBox/Features/Appearance/AppearanceSettingsViewModel.cs
```

每个文件末尾的 `(End of file - total N lines)` 即实测行数。

**6-2 关键缺陷定位**

```
grep -n "Directory.Exists(item.Path)" src/DeskBox/ViewModels/WidgetViewModel.ItemHydration.cs
grep -n "originalSortMode" src/DeskBox/ViewModels/WidgetViewModel.Operations.cs
grep -n "GetOrCreateOrder\|GetCurrentDisplayUnitOrder" src/DeskBox/ViewModels/WidgetViewModel.Stacks.cs
grep -n "FileStackGroupByDateAdded" src/DeskBox --include=*.cs -r
grep -n "_pendingFolderRefreshAfterBatch\|MarkItemMutationBatchDirty" src/DeskBox --include=*.cs -r
grep -n "RemoveStackMemberOverridePaths" src/DeskBox --include=*.cs -r
```

**6-3 十三语言键一致性**

```powershell
$files = Get-ChildItem 'E:\DeskBox\src\DeskBox\Strings\*.json' | Sort-Object Name
$sets = @{}
foreach ($f in $files) {
  $j = Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
  $keys = $j.PSObject.Properties.Name
  $sets[$f.Name] = [System.Collections.Generic.HashSet[string]]::new([string[]]$keys)
  "{0}`t{1}" -f $f.Name, $keys.Count
}
```

期望：13 行，每行均为 `3220`。

**6-4 占位符一致性**

```powershell
$files = Get-ChildItem 'E:\DeskBox\src\DeskBox\Strings\*.json' | Sort-Object Name
$maps = @{}
foreach ($f in $files) { $maps[$f.Name] = Get-Content -LiteralPath $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json }
$base = 'en-US.json'
foreach ($k in $maps.Keys | Sort-Object) {
  if ($k -eq $base) { continue }
  foreach ($key in $maps[$base].PSObject.Properties.Name) {
    $bp = ([regex]::Matches([string]$maps[$base].$key,'\{[^}]*\}') | %{$_.Value} | Sort-Object -Unique) -join '|'
    $op = ([regex]::Matches([string]$maps[$k].$key,'\{[^}]*\}') | %{$_.Value} | Sort-Object -Unique) -join '|'
    if ($bp -ne $op) { "$k $key : base=[$bp] other=[$op]" }
  }
}
```

期望：仅 3 行，均为 `FileInfo.FileModified` 的日期格式差异。

**6-5 设置下拉框守卫复核（伪缺陷 4-1 的推翻依据）**

```
read src/DeskBox/Controls/SettingsComboBox.cs          # 47-49、83-94、96-121
read src/DeskBox/Models/SettingsOption.cs              # 无 Equals 重写 → 引用相等
grep -n "SettingsComboBox.Value" src/DeskBox/Views/SettingsSections/AppearanceSettingsSection.xaml
```

---

## 7 未覆盖与待证

### 7-1 本簇最大单点空白

**`src/DeskBox/Controls/WidgetContents/FileSurfaceContent*.cs` 这一整组视图文件没有被深读。**

它是本段所有 ViewModel 输出的**唯一消费者**：`VisibleItems`（132 处引用中的绝大多数）、`MoveVisibleItemsForReorder`（`FileSurfaceContent.xaml.cs:5223`）、`CaptureVisibleInsertionAnchor`（`FileSurfaceContent.xaml.cs:5109`）、`CanMoveStackUp/CanMoveStackDown` 与 `ClearStackDisplayOrderOverride`（`FileSurfaceContent.SelectionAndMenus.cs:1953-1963`、`:1644`）、`RefreshItemIconsAsync`（`FileSurfaceContent.xaml.cs:3792`）、`VisibleItems` 的枚举（`FileSurfaceContent.ItemVisuals.cs:1257`、`FileSurfaceContent.StackPopover.cs:2999`）。

本次只按 grep 看了行号，因此：
- S10-03 的用户可见症状（“菜单项可点但点了不动”）是**从两侧代码基准不一致推断**的，没有在 view 侧确认 `CanMoveStackUp` 到 `MoveStackUp` 之间是否存在二次校验把它挡住（如果 view 侧还查了别的条件，症状可能变成“灰掉不可点”，那仍然是缺陷但表现不同）。
- S10-09 的“静默跳过”是否在 view 侧另有拦截（例如块选择阶段就排除了栈卡片），未证。
- 5-2 的“枚举活集合”风险，取决于这些 view 调用点是否可能落在 `RebuildStackDisplayItems` 的同步区间内——这是**本段最可能升级为 P1/P2 的未证风险**。

建议 Round 23 以 `FileSurfaceContent` 三件套（`.xaml.cs` / `.SelectionAndMenus.cs` / `.StackPopover.cs`）为主体做一次“视图-ViewModel 契约”专项。

### 7-2 其它未覆盖

1. **`Services/WidgetStackGroupingService.cs` 只按 grep 看了 3 行**（:74/:183/:193 的 DateAdded 分支）。`Group(items, groupBy, orderBy, customRules, unmatchedBehavior)` 的实际分组、自定义规则匹配、`unmatchedBehavior` 语义都未读，因此 S10-06 的**下游影响面**（“用户实际看到的分组形态”）是推断，不是结论。
2. **`WidgetManualOrderPolicy.Reconcile` 实现未读**（`ItemHydration.cs:226-230` 依赖它）。Manual 模式下“新增项落在哪、被删项如何剔除”的正确性无法评价。
3. **`Models/AppSettings.cs`(570) 与 `WidgetMetadata` 字典的序列化未读**。S10-06 只覆盖了 `WidgetFileStackSettings` 的读写函数，没有覆盖 JSON 特性（`JsonSerializerContext`、`Metadata` 模式）本身是否还有第二层改写或丢字段。
4. **`WidgetViewModel.Navigation.cs`(465) 未读**，而 `VisibleItems` 的另一个大消费者是导航/面包屑；`WidgetManager.Groups.cs:1649` 的 `VisibleItems.Count()` 上下文也未读。
5. **非 File 分支的 ViewModel 全部未深读**（Search / Glance / Music / Weather / Todo / QuickCapture / Pomodoro，合计约 7,000 行）。本段的“ViewModel 层”结论**只对 File widget 主干成立**，不能外推到其它 widget。
6. **`AppearanceSettingsViewModel.AotBindableProperties.cs`(101) 未读**，因此“哪些属性真的跨 AOT 边界可绑定”只从主文件注释推断。
7. **未运行任何代码**，所有“用户可见症状”均为静态推断；`MoveStackUp` 的实际表现、`SetSortMode` 对可见顺序的实际影响都需要运行验证才能定级上调。

### 7-3 需要产品/维护者确认的问题

1. `FileStackGroupByDateAdded` 是**已废弃但未清理**，还是**被误改写**？（决定 S10-06 是修 bug 还是删代码）
2. 手动排序模式下是否允许 `SortDescending = true`？（决定 5-5 是否立案）
3. 栈卡片参与多选拖拽时，产品期望是“整体拒绝”还是“按显示单位一起移动”？（决定 S10-09 的修法方向）
