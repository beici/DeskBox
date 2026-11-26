# S4 ViewModels与Features（设置/备份/外观/桌面组织）专项审查报告（Round-18）

## 0. 摘要

- 立案：**P0=0 P1=0 P2=5 P3=4**（共 9 条）；观察项 10 条；置信度分布：确定 3 / 高 5 / 中 1
- 一句话结论：这一片代码的"读路径"（快照投影、选项列表、日期格式化）普遍写得比"写路径"扎实；真正的风险集中在**写路径的失败语义**——`SettingsViewModel` 的"恢复默认设置"在落盘失败时既不回滚也不检查返回值（R18-S4-01），备份运行时的选项刷新用"丢弃"而非"合并"处理重入（R18-S4-04），以及 shell 与分区编辑器之间那套"事件回环 + 抑制标志"约定，抑制标志在 21 处用"无条件置 false"实现、只有 3 处用了保存/恢复（R18-S4-05）。

## 1. 覆盖率声明

- scope：`scope-S4.txt` 共 **94 文件**（`Features/**` 36 + `ViewModels/**` 58），约 **30,400 行**。
- 实际深读：**20 个文件 / ≈10,130 行**（逐行读完，或读完全部逻辑主体并标注了未读区间）：

  | 文件 | 行数 | 读法 |
  |---|---|---|
  | `Features/Appearance/AppearanceSettingsViewModel.cs` | 2225 | 全文 + 本轮复读 420-474、2085-2144 |
  | `Features/Appearance/AppearanceSettingsViewModel.AotBindableProperties.cs` | 163 | 全文 |
  | `Features/Backup/BackupRuntime.cs` | 183 | 全文 |
  | `Features/Backup/BackupSettingsViewModel.cs` | 440 | 全文 |
  | `Features/Backup/BackupSettingsViewModel.SettingsSurface.cs` | 808 | 全文 |
  | `Features/Todo/TodoSettingsViewModel.cs` | 1134 | 全文 |
  | `Features/Todo/TodoReminderRuntime.cs` | 120 | 全文 |
  | `ViewModels/TodoWidgetViewModel.cs` | 853 | 全文 |
  | `ViewModels/TodoWidgetViewModel.FilteringAndAppearance.cs` | 767 | 全文 |
  | `ViewModels/TodoItemViewModel.cs` | ≈620 | 380-619 |
  | `ViewModels/GlanceWidgetViewModel.cs` | 1068 | 全文 |
  | `ViewModels/WeatherWidgetViewModel.DataProcessing.cs` | 817 | 300-411、500-799 |
  | `ViewModels/PomodoroWidgetViewModel.cs` | 572 | 440-572 |
  | `ViewModels/SettingsViewModel.cs` | 453 | 全文 |
  | `ViewModels/SettingsViewModel.SettingsSync.cs` | 220 | 全文 |
  | `ViewModels/SettingsViewModel.PreferenceCallbacks.cs` | 225 | 全文 |
  | `ViewModels/SettingsViewModel.PreferenceCommands.cs` | 103 | 全文 |
  | `ViewModels/SettingsViewModel.AppearanceOptions.cs` | 247 | 全文 |
  | `ViewModels/SettingsViewModel.HoverActions.cs` | 229 | 全文 |
  | `ViewModels/SettingsViewModel.DesktopOrganization.cs` | 12 | 全文 |

- 模式扫描覆盖：**100%**（94/94 文件）。扫描项与命中：`async void`/`.Result`/`.Wait()`/`GetAwaiter()`/`Task.Run`（Features 侧 1 处 `async void`）、`catch` 家族（空 catch、`catch (Exception`、`catch {`）、`DateTime.Now/Today/UtcNow`（跨日/时区面）、`Save`/`SaveDebounced`/`SaveCheckedAsync`、`_ =` 丢弃返回值、`Dispose`/`+=`/`-=` 配对、`lock`/`Interlocked`/`SemaphoreSlim`/`CancellationTokenSource`、`Substring`/`[0]`/`First()`/`Math.Clamp`、`Path.Combine`/`Process.Start`。
- 为理解契约额外读了 **6 个** scope 外文件（不计入覆盖率）：`Services/AppearanceSettingsCoordinator.cs`(714)、`Contracts/IAppearanceSettings.cs`(383)、`Contracts/IBackupCommands.cs`(61)、`Services/SettingsService.cs` 局部、`App.xaml.cs` 局部、`Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs` 局部。

**明确未覆盖的空白（诚实声明）**

1. **`ViewModels/SearchPopupViewModel.cs`（1350 行）只做了模式扫描，未深读**。它是我 scope 内最大的文件，也是"命令可重入"风险最高的一处；本轮时间被设置/备份/外观三条主线吃掉，剩余预算不足以逐行读。建议主流程或下一轮补读。
2. `ViewModels/MusicWidgetViewModel.*`（4 个 partial，合计约 1,900 行）仅扫描未深读。
3. `ViewModels/QuickCaptureWidgetViewModel.*`（6 个 partial）、`Features/*/…SettingsViewModel.cs` 中除 Todo/Backup/Appearance 之外的 11 个分区编辑器（Capsule/Interaction/FileDisplay/FileStack/GroupNavigation/ManagedStorage/Music/Performance/QuickCapture/Search/Weather/FeatureWidgets）只做了**跨文件的标志位扫描**（见 R18-S4-05 的位点表），未逐行读其业务逻辑。
4. `Features/Maintenance`、`Features/ManagedStorage`、`Features/Performance`、`Features/Search` 的运行时类未读。

## 2. 缺陷清单（按严重度降序）

### R18-S4-01 恢复默认设置先改内存后落盘，落盘失败不回滚且丢弃返回值
- **严重度**：P2 / **置信度**：高
- **位置**：`src/DeskBox/ViewModels/SettingsViewModel.PreferenceCommands.cs:62-101`（关键 70、71、92）
- **代码**：
  ```csharp
  SettingsService.ApplyDefaultPreferences(_settingsService.Settings);
  ApplySettingsSnapshot();
  ...
  await _settingsService.SaveAsync();          // 返回值被丢弃
  ```
- **机制**：`ApplyDefaultPreferences` 是**原地覆盖**活的 `AppSettings` 实例（第 70 行），`ApplySettingsSnapshot()`（第 71 行）随即把默认值投影到全部 UI；到第 92 行才落盘，且 `SaveAsync()` 的返回结果没人接。仓库自己提供了带结果的事务版本——`SettingsService.SaveCheckedAsync`（其注释明写"Transactional callers use this before retiring a live surface so a disk failure can still roll back safely"），`Views/SettingsSections/DesktopOrganizationSettingsSection.xaml.cs:178-182` 就是按返回值判断的写法。本方法是全应用最具破坏性的设置写入，却正好用了不返回结果的那一个，且没有 `catch`、没有回滚分支。
- **触发条件**：磁盘满、配置文件目录只读/被 AV 占用、`%LocalAppData%` 被重定向到不可写位置时，用户点"恢复默认设置"。
- **影响**：UI 上已经是全默认；用户原偏好**在内存里已被覆盖**（`ApplyDefaultPreferences` 直接改了同一个对象），磁盘上也还是旧值——此刻应用处于"显示默认值、文件是旧值"的分裂态。随后用户任何一次无关操作（拖一下透明度滑块）触发 `SaveDebounced`，就把默认值永久写盘，**原设置彻底不可恢复**。用户侧只得到一条 `Settings.Persistence.SaveFailed` 通知，而且被 `App.xaml.cs:4226-4230` 限流成 5 分钟一次，很容易被忽略。
- **修法建议**：改用 `SaveCheckedAsync()`；调用前把 `AppSettings` 深拷贝一份，失败时回填并重新 `ApplySettingsSnapshot()`；把 `ApplySettingsSnapshot()` 挪到落盘成功之后（或失败时再跑一次以回滚 UI）。

### R18-S4-02 重置组件外框覆盖后没有任何宿主刷新，按钮点了界面不变
- **严重度**：P2 / **置信度**：高
- **位置**：`src/DeskBox/ViewModels/SettingsViewModel.AppearanceOptions.cs:195-208`、`:241`
- **代码**：
  ```csharp
  internal int ResetWidgetChromeOverrides(WidgetChromeCategory category)
  {
      int changed = ResetWidgetChromeOverrides(_settingsService.Settings, _widgetContentFactory, category);
      if (changed > 0) { _settingsService.SaveDebounced(); }
      return changed;
  }
  ```
- **机制**：重置只做两件事——写 `widget.Metadata[WidgetChromeModeNames.MetadataKey] = "system"`（第 241 行）和 `SaveDebounced()`。同文件的对照实现第 38-41 行（层模式改动）会显式调 `RefreshVisibleWidgetDesktopLayers("settings-layer-mode")`；`RefreshVisibleWidgetDesktopLayers` 全仓仅 3 个调用点（`App.xaml.cs:2140` 启动、`AppearanceOptions.cs:40`、`PreferenceCallbacks.cs:181` 显示桌面可见性），**没有一处覆盖外框重置**。而 `WidgetChromeModeResolver` 只在窗口创建/菜单构建时读该覆盖（`Services/WidgetChromeModeResolver.cs:16`），所以元数据改了、已存在的窗口不会重读。
- **触发条件**：点 `SettingsWindow.xaml:752` 那个"重置显示类组件外框"按钮（直接绑 `ResetDisplayWidgetChromeOverridesCommand`）。
- **影响**：已开着的组件外框保持旧样式，用户以为按钮无效；要等组件窗口重建（重启）才看到效果。同时 `SaveDebounced` 已经把新值写盘，形成"文件已改、界面没改"的错觉。
- **修法建议**：`changed > 0` 时补一次 `App.Current?.WidgetManager?.RefreshVisibleWidgetDesktopLayers("settings-chrome-reset")`，或走组件外框专用的重应用入口。

### R18-S4-03 材质持久化不按当前 OS 支持集校验，Win10 上可落到不存在的选项
- **严重度**：P2 / **置信度**：高
- **位置**：`src/DeskBox/Features/Appearance/AppearanceSettingsViewModel.cs:425-446`（setter）、`:2114-2126`（`UpdateHostEnvironment`）
- **代码**：
  ```csharp
  public string MaterialType
  {
      set
      {
          if (!SetProperty(ref _materialType, value)) return;
          if (!_isSyncingPresentation) { _settings.SetWidgetMaterialType(value); }  // 不校验 value
          ...
  ```
  ```csharp
  _supportedMaterialKinds = supportedMaterialKinds;   // 只换数组
  _cachedMaterialTypeNames = null;
  OnPropertyChanged(nameof(AvailableMaterialTypeOptions));   // 不重夹 MaterialType
  ```
- **机制**：`MaterialType` 的 setter 从不与 `_supportedMaterialKinds` 比对；`UpdateHostEnvironment` 在构造之后由 shell 推入"当前 OS 可提供的材质"（`SettingsViewModel.AppearanceOptions.cs:166-181`：Win10 只有 acrylic / acrylicBase / solid 三项），换数组、清缓存、发通知，但**不回夹当前 `MaterialType`**。于是设置文件若是在 Win11 写的（`mica`/`micaAlt`），Win10 上 `ComboBox` 的选中值不在 `ItemsSource` 里 → 选择框显示空白；同时 `ShowOpacitySlider => WidgetMaterialKinds.SupportsOpacity(MaterialType)`（第 529 行）仍按 mica 判断，给出一个对实际生效材质（降级后的 acrylic）无意义的滑块。
- **触发条件**：Win11 上配置过 Mica，随后在同一账号/漫游配置下于 Win10 运行；或用户在 Win10 上手工编辑 settings.json。
- **影响**：外观页材质下拉空白、透明度/强度滑块可见性与实际材质不符，且不合法的值被持久化并一直保留。渲染层有 `WindowsCompatibilityService.ResolveWidgetMaterialTypeForBuild` 兜底降级为 acrylic，所以不会渲染崩溃——影响限于 UI 一致性与持久化数据合法性。
- **修法建议**：`UpdateHostEnvironment` 末尾把 `MaterialType` 夹进新列表（不合法则取 `_supportedMaterialKinds[0]`）并写回；setter 增加一次 `_supportedMaterialKinds.Contains(value)` 校验。

### R18-S4-04 备份运行时用"丢弃"处理刷新重入，并发保存会静默丢失配置变更
- **严重度**：P2 / **置信度**：高
- **位置**：`src/DeskBox/Features/Backup/BackupRuntime.cs:53-64`（第 55、57-59 行）
- **代码**：
  ```csharp
  public void RefreshOptions(bool checkSchedule = false)
  {
      if (IsStopping || _refreshingOptions) return;      // 直接丢弃，不延后
      bool changed;
      _refreshingOptions = true;                          // 不在 _sync 内
      try { changed = _backend.RefreshOptions(); }
      finally { _refreshingOptions = false; }
      if (checkSchedule && changed) OnTick();
  }
  ```
- **机制**：`_refreshingOptions` 是**普通 bool**，读写都在 `lock (_sync)` 之外，而同类的其它状态（`:32-33`、`:105`、`:142`、`:159`）全部在锁内——保护范围不一致。更关键的是语义：并发请求被 `return` **丢弃**而不是"合并后重跑"，于是后一次配置变更的结果永远不会被 `_backend` 读到。设置保存经 `App.xaml.cs:4240-4243`（`RefreshAutomaticBackupOptionsFromSettings` → `_backupRuntime?.RefreshOptions()`）直通这里。
- **触发条件**：1 秒内连续改两个备份设置（例如先开"自动备份"再改"间隔"），第二次调用正好落在第一次 `_backend.RefreshOptions()` 内；或任何一次设置保存撞上进行中的刷新。
- **影响**：备份运行时按**旧**的 enabled/interval 运行——该备份时不备份、或按旧间隔备份，界面显示的是新配置。`checkSchedule: true` 的那一次被一起丢掉，计划立即评估也不发生。全程无日志、无提示。
- **修法建议**：改成合并式重入（`Interlocked.Exchange(ref _refreshing, 1)` + 进入时置 `_dirty`，`finally` 里发现 `_dirty` 就再跑一轮），并把标志纳入 `_sync`。

### R18-S4-05 抑制标志一律"无条件置 false"，21 处不可重入（同仓仅 3 处写法正确）
- **严重度**：P3 / **置信度**：高
- **位置**（同根因的代表位点）：`src/DeskBox/Features/Appearance/AppearanceSettingsViewModel.cs:2095-2105`
- **代码**：
  ```csharp
  public void UpdateAccentPresentation(bool useSystemAccentColor, string accentColorHex)
  {
      _isSyncingPresentation = true;
      try { AccentColorSource = ...; SelectedAccentColorHex = accentColorHex; }
      finally { _isSyncingPresentation = false; }        // 应恢复进入前的值
  }
  ```
- **机制**：shell 与分区编辑器之间是"用户改 → 编辑器发事件 → shell 处理 → push 回同一个编辑器"的**同步回环**（`SettingsViewModel.cs:337` 订阅 `AccentColorSourceUserChanged` → `AppearanceOptions.cs:87-96` → `RefreshAccentPreview()` → `AppearanceSettingsViewModel.cs:2093` 又 push 回编辑器）。内层 push 结束时把标志清成 `false`，外层剩余的 setter 就不再抑制写回，于是本该被抑制的值被写进 `SettingsService` 并排队落盘。
- **其它位点（同一写法，共 21 处 / 14 文件）**：`AppearanceSettingsViewModel.cs:1818/1832、2008/2057、2078/2085`；`CapsuleSettingsViewModel.cs:673/695、706/755`；`WeatherSettingsViewModel.cs:611/635`；`BackupSettingsViewModel.SettingsSurface.cs:124/143`；`TodoSettingsViewModel.cs:863/897`；`InteractionSettingsViewModel.cs:309/325、356/368`；`QuickCaptureSettingsViewModel.cs:792/820`；`GroupNavigationSettingsViewModel.cs:264/275、285/302`；`PerformanceSettingsViewModel.cs:365/389`；`MusicSettingsViewModel.cs:135/145`；`FileStackSettingsViewModel.cs:479/500`；`FileDisplaySettingsViewModel.cs:110/123`；`ManagedStorageSettingsViewModel.cs:254/265`；`FeatureWidgetsSettingsViewModel.cs:158/166`。
- **同仓正确写法（证明这不是风格差异，而是遗漏）**：`SettingsViewModel.PreferenceCallbacks.cs:72/82`（`bool wasApplyingSettingsSnapshot = _isApplyingSettingsSnapshot;`）、`SettingsViewModel.HoverActions.cs:68/80、115/140`、`SettingsViewModel.SettingsSync.cs:66/149`。
- **触发条件**：任一"编辑器事件 → shell 处理 → push 回同一编辑器"的同步路径；上例（改强调色来源）即可复现。
- **影响**：当前多数 setter 把事件触发放在最后一行，可观测后果有限（多一次写回/多一次 `SettingsChanged`）；但对后续任何在 setter 里加后置逻辑的改动都是陷阱——抑制会静默失效。
- **修法建议**：统一改成 `bool prev = _isSyncingPresentation; try { ... } finally { _isSyncingPresentation = prev; }`，或用一个 `IDisposable` 作用域类型统一收口。

### R18-S4-06 `ResetWidgetChromeOverrides` 的 `mode` 形参完全未被使用
- **严重度**：P3 / **置信度**：确定
- **位置**：`src/DeskBox/ViewModels/SettingsViewModel.AppearanceOptions.cs:210-246`（形参在第 214 行，方法体 216-245 行无任何引用）
- **代码**：
  ```csharp
  internal static int ResetWidgetChromeOverrides(
      AppSettings settings, WidgetContentFactory widgetContentFactory,
      WidgetChromeCategory category, string? mode = null)   // mode 从未被读
  ...
      WidgetChromeModeNames.SetOverrideMode(widget, WidgetChromeMode.System);   // 永远写 System
  ```
- **机制**：API 名义上"重置到指定模式"，实现恒写 `WidgetChromeMode.System`。唯一调用点（第 197-200 行）不传 `mode`，所以当前不可达；但签名对外宣告了一个不生效的契约。
- **触发条件**：未来任何传 `mode` 的调用（例如"重置为紧凑"）。
- **影响**：调用方以为指定了模式，实际被静默忽略。
- **修法建议**：删掉形参；或按 `mode` 解析成 `WidgetChromeMode` 后传入 `SetOverrideMode`。

### R18-S4-07 `FormatBytes` 误用 `string.Format`：culture 实参无效，且本地化串含花括号即抛异常
- **严重度**：P3 / **置信度**：确定
- **位置**：`src/DeskBox/ViewModels/SettingsViewModel.cs:406-433`（第 410-412、430-432 行）
- **代码**：
  ```csharp
  return string.Format(CultureInfo.CurrentCulture,
      $"{Math.Max(0, bytes)} {_localizationService.T("Size.Unit.Bytes")}",
      CultureInfo.CurrentCulture);
  ```
- **机制**：插值串在进入 `string.Format` 之前已经成形，里面**没有 `{0}` 占位符**，所以第三个实参完全无效（插值本身用的还是 `CurrentCulture`，与显式传 culture 的意图矛盾）；更实际的风险是 `string.Format` 会把资源字符串里的 `{`/`}` 当格式说明符解析——13 个语言文件里任何一个译者写出 `"1 {KB}"` 之类，这里立刻抛 `FormatException`。
- **触发条件**：`Size.Unit.Bytes/KB/MB/GB` 任一资源的译文包含未转义花括号。
- **影响**：设置页"存储占用"显示抛异常（属性 getter 抛异常会直接打断绑定/页面加载）。
- **修法建议**：直接 `return $"{Math.Max(0, bytes)} {unit}";`，去掉 `string.Format` 与冗余实参。

### R18-S4-08 `Dispose` 只退订了 10 个事件，19 个订阅残留（含外观提交链路）
- **严重度**：P3 / **置信度**：高
- **位置**：`src/DeskBox/ViewModels/SettingsViewModel.cs:357-385`
- **代码**：
  ```csharp
  _settingsService.SettingsChanged -= OnSettingsChanged;     // 375：已退订
  ...
  // 但 331-338 订阅的 8 个 _appearanceSettings.* 从未退订
  ```
- **机制**：`Dispose` 退订了 `SettingsChanged`/`AppearanceChanged`/`LanguageChanged` 等 10 个，却留下 19 个：`_appUpdateService.DownloadProgressChanged/DownloadCompleted`（225-226）、`_quickCaptureSettingsEditor.ListTextSizeCommitted/ContentTextSizeCommitted`（299-300）、`_todoSettings.ListTextSizeCommitted/ContentTextSizeCommitted`（306-307）、`_interactionSettings.*` 6 个（319-324）、`_appearanceSettings.*` 8 个（331-338）、`_groupNavigationSettings.PresentationUserChanged`（346）。其中 `OnAppearanceValueCommitted` → `SaveAppearanceChange()` → `_settingsService.SaveDebounced(...)`：**已退订 `SettingsChanged` 之后，外观编辑器仍能把 shell 拉起来再排一次落盘**。
- **触发条件**：应用退出/设置页销毁时序中，编辑器完成一次提交（滑块释放、ComboBox 提交）。
- **影响**：关机期多余写盘、偶发"退出后又写了一次设置"；`Dispose` 与 `_settingsService` 的生命周期顺序被打破。
- **修法建议**：把 19 个订阅补齐，或抽 `AttachEditors()` / `DetachEditors()` 成对方法，让订阅与退订在同一处维护。

### R18-S4-09 Todo 的"今天/逾期"派生状态没有跨日触发器
- **严重度**：P2 / **置信度**：中
- **位置**：`src/DeskBox/ViewModels/TodoItemViewModel.cs:415-417`；`src/DeskBox/ViewModels/TodoWidgetViewModel.cs`（全文件无日切钩子）
- **代码**：
  ```csharp
  public bool IsOverdue => DueDate is { } dueDate
      && dueDate.ToLocalTime() < DateTimeOffset.Now && !IsCompleted;
  ```
- **机制**：`IsOverdue`、`DueStatusText`、`MetadataDueDateText` 都是纯计算属性，`PropertyChanged` 只在编辑/刷新/重载时发出；Todo 侧既没有 Glance 那套 `_clockTimer` + `RefreshIfObservedDateChanged` 的日切策略（`GlanceWidgetViewModel.cs` + 独立策略类），也没有订阅系统时间/时区变更。
- **触发条件**：跨过本地午夜，或用户改了系统时区/时钟，而期间不做任何编辑操作。
- **影响**：小组件在跨日后仍把昨天的条目显示为"今天"、逾期项不变红，直到下一次用户交互或窗口重建。
- **修法建议**：复用 Glance 的日切策略；触发时对全部 `TodoItemViewModel` 补发 `IsOverdue`/`DueStatusText`/`MetadataDueDateText` 通知。**复核要点**：若 `ContentWidgetWindow` 在激活/可见性变化时会重读，则本条降级为观察项。

## 3. 观察项（不立案）

| 编号 | 位置 | 现象 | 为什么暂不立案 |
|---|---|---|---|
| O-S4-01 | `Features/Backup/BackupRuntime.cs:109` | `if (!queueWhenBusy && _laneCounts[lane] > 0) return Task.FromResult(busyResult);` —— `UploadNowAsync`（`:95-97`）传 `queueWhenBusy:false`，连点"立即上传"第二次直接拿到 `InProgress`，既不排队也不提示 | 上层 `BackupSettingsViewModel.SettingsSurface` 可能已把 `InProgress` 映射成"正在运行"提示；未逐条核对映射表 |
| O-S4-02 | `ViewModels/SettingsViewModel.cs:285-286` | 构造函数里两个 `_ = PopulateWeatherNearbyCitiesAsync(); _ = RefreshQuickAccessStateAsync();` 即发即忘 | 两个方法内部各自有 catch 的话无后果；未读其实现体 |
| O-S4-03 | `ViewModels/SettingsViewModel.HoverActions.cs:100-105` | 先 `NotifyHoverButtonActionPropertiesChanged()` 再判 `_isRestoringDefaults`/`_isApplyingSettingsSnapshot`，快照应用期每个属性赋值都推一次摘要 | 纯冗余推送，无正确性后果 |
| O-S4-04 | `Features/Todo/TodoSettingsViewModel.cs:863-897` | `Refresh()` 在每次 `RunWrite` 之后全量重投影约 25 个属性 | 每次用户操作一次，量级可接受 |
| O-S4-05 | `ViewModels/WeatherWidgetViewModel.DataProcessing.cs:665-683` | `ResolveNowInLocation` 用 `TimeZoneInfo.TryFindSystemTimeZoneById` 解析 API 返回的 IANA id，失败时静默回落到 `DateTimeOffset.Now`（本机时区） | 回落是刻意降级；只在 ICU 缺失/时区库裁剪的部署下才错，且错的是"今天"的索引 |
| O-S4-06 | `ViewModels/WeatherWidgetViewModel.DataProcessing.cs:692-750` | `IsDaytimeHour`/`FormatHourLabel`/`FormatTime`/`ParseDateToDayLabel` 各自 `catch { }` 静默返回空串或原串 | 吞的是解析失败，UI 退化为空标签，属"UI 层吞异常" |
| O-S4-07 | `ViewModels/WeatherWidgetViewModel.DataProcessing.cs:703` | `FormatHourLabel` 用 `$"{dt.Hour}:00"`（0 点特判为 `"0:00"`），而 `FormatTime` 用 `"HH:mm"`，小时标签不补零 | 视觉不一致，非功能缺陷 |
| O-S4-08 | `ViewModels/PomodoroWidgetViewModel.cs:555-571` | `Dispose` 只 `Stop()` + `-= Tick`，未 `Dispose` 定时器；已入队的 `TryEnqueue` 回调靠 `_isDisposed` 二次判断兜底 | 兜底存在，且 `DispatcherQueueTimer` 无强引用泄漏路径 |
| O-S4-09 | `ViewModels/SettingsViewModel.cs:351-355` | `[RelayCommand] SaveAsync()` 丢弃 `_settingsService.SaveAsync()` 的返回值 | 全局 `PersistenceFailed`（`App.xaml.cs:4215-4237`）会兜住并提示 |
| O-S4-10 | `ViewModels/SettingsViewModel.PreferenceCommands.cs:66` | `DeferAppearancePersistence = false;` 无条件覆盖调用前的拖拽延迟状态且 `finally` 不恢复 | 需要"恢复默认设置"与滑块拖拽同时发生，时序窗口极窄 |

## 4. 契约与架构隐患

1. **"分区编辑器 + shell"双层绑定面的同步契约只存在于代码里，没有文档判据。** batch 44/45/47/48 把设置页各分区的绑定面搬进了 `Features/*/…SettingsViewModel.cs`，shell 保留宿主副作用，靠"编辑器事件 → shell 处理 → push 回编辑器"的同步回环保持两边一致。这套回环的**唯一互斥机制**是各文件里的 `_isSyncingPresentation` 私有 bool，而它的实现有 21 处不可重入、3 处可重入（R18-S4-05）。`docs/architecture/current_architecture.md` 没有描述这条约定；建议补一节"设置分区编辑器契约"，至少写明：① 抑制标志必须保存/恢复；② push 方法必须在赋值前后成对；③ 编辑器不得在 push 期间发事件。
2. **`SaveAsync()` / `SaveCheckedAsync()` 双 API 没有编译期约束。** 事务性调用点（恢复默认设置，R18-S4-01）用了不返回结果的版本；`Services/SettingsService.cs` 里 `SaveCheckedAsync` 的注释明说它给"需要回滚的事务调用方"用，但两个方法签名只差返回类型，编译器不会替调用方把关。建议把 `SaveAsync()` 改为 `[Obsolete]` 或改名 `SaveFireAndForgetAsync()`。
3. **"改变持久化状态后通知宿主"缺少统一通道。** 层模式（`AppearanceOptions.cs:40`）、显示桌面可见性（`PreferenceCallbacks.cs:181`）各自手写一次 `RefreshVisibleWidgetDesktopLayers`，外框重置（R18-S4-02）就漏了。建议在 `SettingsService` 的 `SettingsChangeKind` 上补一个 `WidgetChrome` 分类，由 `App` 统一订阅并刷新，而不是让每个命令自己记得调。
4. **备份运行时的锁边界不一致。** `_sync` 保护 `_stopping`/`_pending`/`_laneCounts`（`:32-33,105,142,159`），却漏了 `_refreshingOptions`（`:57-59`），而后者正是"是否重入"的判定依据（R18-S4-04）。
5. **外观材质值的"合法集"随运行环境变化，但持久化层没有对应的收窄逻辑。** `ResolveSupportedMaterialKinds`（`SettingsViewModel.AppearanceOptions.cs:166-181`）在 shell 侧算，`UpdateHostEnvironment` 在编辑器侧存，`MaterialType` 在第三处直接落盘（R18-S4-03）。三处对"合法材质集"的认知没有单一来源。

## 5. 统计

| 项 | 值 |
|---|---|
| 严重度分布 | P0=0，P1=0，P2=5（01/02/03/04/09），P3=4（05/06/07/08） |
| 置信度分布 | 确定 3（06/07），高 5（01/02/03/04/08），中 1（09） |
| 观察项 | 10 条 |
| 深读行数 | ≈10,130 行 / 20 文件（另有 6 个 scope 外契约文件作参照） |
| 模式扫描 | 94/94 文件（100%） |
| 扫描命中（要点） | `async void` 1（Features 侧）、空 `catch {}` 5（Weather DataProcessing 4 + 1）、`catch (Exception` 大量、`_ =` 丢弃 4、`SaveDebounced` 18、`_isSyncingPresentation` 22 个作用域/14 文件、`DateTimeOffset.Now` 跨日计算点 6 |

## 6. 复核命令

```powershell
# R18-S4-01 恢复默认设置无回滚
Select-String -Path src\DeskBox\ViewModels\SettingsViewModel.PreferenceCommands.cs -Pattern 'ApplyDefaultPreferences|ApplySettingsSnapshot|SaveAsync' -Context 2,2
Select-String -Path src\DeskBox\Services\SettingsService.cs -Pattern 'SaveCheckedAsync' -Context 4,8

# R18-S4-02 外框重置无宿主刷新
Select-String -Path src\DeskBox\ViewModels\SettingsViewModel.AppearanceOptions.cs -Pattern 'ResetWidgetChromeOverrides|SaveDebounced' -Context 1,3
Select-String -Path src\DeskBox\**\*.cs -Pattern 'RefreshVisibleWidgetDesktopLayers'   # 期望只有 3 个调用点

# R18-S4-03 材质未按支持集校验
Select-String -Path src\DeskBox\Features\Appearance\AppearanceSettingsViewModel.cs -Pattern '_supportedMaterialKinds|SetWidgetMaterialType|UpdateHostEnvironment' -Context 2,4

# R18-S4-04 备份刷新重入丢弃
Get-Content src\DeskBox\Features\Backup\BackupRuntime.cs | Select-Object -Skip 52 -First 12

# R18-S4-05 抑制标志 21 处 vs 3 处
Select-String -Path src\DeskBox\**\*.cs -Pattern '_isSyncingPresentation = (true|false)'
Select-String -Path src\DeskBox\**\*.cs -Pattern 'wasApplyingSettingsSnapshot|wasRestoringDefaults|previousUpdating'

# R18-S4-06 死形参
Get-Content src\DeskBox\ViewModels\SettingsViewModel.AppearanceOptions.cs | Select-Object -Skip 209 -First 38

# R18-S4-07 FormatBytes
Get-Content src\DeskBox\ViewModels\SettingsViewModel.cs | Select-Object -Skip 405 -First 29

# R18-S4-08 Dispose 退订缺口
Get-Content src\DeskBox\ViewModels\SettingsViewModel.cs | Select-Object -Skip 356 -First 30
Select-String -Path src\DeskBox\ViewModels\SettingsViewModel.cs -Pattern '\+=|-\='

# R18-S4-09 跨日无触发器
Select-String -Path src\DeskBox\ViewModels\TodoItemViewModel.cs -Pattern 'IsOverdue|DueStatusText|DateTimeOffset.Now' -Context 1,2
Select-String -Path src\DeskBox\ViewModels\TodoWidgetViewModel*.cs -Pattern 'Timer|Midnight|DateChanged|RefreshIfObserved'
```

## 7. 自评

**最值得主流程复核的 3 条**

1. **R18-S4-01（恢复默认设置无回滚）**——这是本片唯一一条"用户数据不可恢复"的路径，且修复面很小（换一个 API + 一次快照回填）。它同时暴露了 `SaveAsync`/`SaveCheckedAsync` 双 API 无约束的架构问题。
2. **R18-S4-04（备份刷新被静默丢弃）**——备份是"以为在跑其实没跑"的高代价功能；这条的触发条件（连续改两个设置）非常日常，而且丢弃是无声的。
3. **R18-S4-02（外框重置无刷新）**——最容易验证也最容易修：grep 只有 3 个刷新调用点，一眼可判。若成立，说明"命令改了持久化状态却忘了通知宿主"是一类系统性遗漏。

**可能误报的条目**

- **R18-S4-09（Todo 跨日）**：置信度只给到"中"。若 `ContentWidgetWindow` 在窗口激活/可见性变化时整体重读 VM，则跨日后用户一看就自愈，应降为观察项。复核方式见 §6 最后一条命令。
- **R18-S4-03（材质下拉空白）**：结论依赖 WinUI `ComboBox` 在 `SelectedValue` 不在 `ItemsSource` 时的行为（显示空白 vs 自动落到首项）。机制部分（不校验、不回夹、滑块可见性按未生效材质算）是确定的；"下拉空白"这一具体表现是推断。
- **R18-S4-05（抑制标志不可重入）**：21 处写法确实如此，但"当前可观测后果"我没能给出一个用户可见症状——多数 setter 把事件触发放在最后一行。若主流程认为 P3 偏重，可降为观察项；不过它与 `SettingsSync.cs:66/149` 的正确写法并存，属于明确的实现不一致。
- **未覆盖空白**：`SearchPopupViewModel.cs`（1350 行，scope 内最大文件）未深读，是"命令可重入"维度最可能的漏网点，建议单独补审。
