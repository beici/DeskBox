# Round-17 全量代码缺陷审查协议（5 路专项 · 纯静态）

> 本文件是 5 个审查 SubAgent 的唯一作业标准。**逐条遵守**；任何与本文件冲突的临时想法以本文件为准。
> 本轮由 Lead 统一编号、复核、去重、定级；SubAgent 只负责「发现 + 证据 + 建议」。

## 1. 任务性质与硬约束

- **纯静态审查**：只读代码、读文档、读配置。**禁止**运行 `dotnet build` / `dotnet test` / 任何脚本 / 启动 DeskBox / 修改任何源码或配置。本机当前没有可用 .NET SDK（global.json 要求 10.0.402），运行也只会失败。
- **最小侵入**：除你自己的报告文件外，**不得写入、移动、删除任何文件**。不得格式化、不得"顺手修一下"。
- **审查对象 = 当前工作树**，不是 HEAD。工作树相对 HEAD `61213206` 有 210 个文件改动（+9484/-2019）与 13 个未跟踪源码文件。未提交/未跟踪的新代码是最高优先级审查对象。
- **禁止阅读历史审查结论**：不得读取 `docs/quality/**`（尤其 `defect-ledger.md`、`全量任务TODO清单.md`、`rounds/round-*`、`rectify/**`）、`docs/audit/**`。目的是避免被既有结论锚定，必须从代码本身独立得出结论。允许阅读：`docs/architecture/**`（契约判据）、`AGENTS.md`、`CONTRIBUTING.md`、`README.md`、`native/README.md`、`src/DeskBox/Strings/*.json`。
- **禁止编造**：每一条问题必须能落到具体 `文件:行号` 与真实代码摘录。无法确证但有明显风险的，放进「观察项」，不得冒充缺陷。
- 不把「缺单测」「命名/风格」「注释缺失」「TODO 未做」当缺陷（除非契约测试本身失效、或 TODO 对应已承诺的运行时行为）。

## 2. 审查方法（必须执行，报告里要交代执行情况）

### 2.1 全覆盖模式扫描（scope 内所有文件）
用 grep 工具（不要用 shell grep）在 scope 文件清单上执行下列正则，逐条筛出候选：

| 主题 | 建议正则 |
|---|---|
| 异步阻塞/死锁 | `\.Result\b|\.Wait\(\)|GetAwaiter\(\)\.GetResult\(\)|Task\.WaitAll|Task\.WaitAny` |
| 异步空壳 | `async void` |
| 吞异常 | `catch\s*\{\s*\}|catch\s*\(\s*(Exception|System\.Exception)` |
| 即发即忘 | `_ = .*Async\(|Task\.Run\(|\.ContinueWith\(` |
| 线程归属 | `DispatcherQueue|TryEnqueue|HasThreadAccess|CoreDispatcher` |
| 定时器/取消 | `DispatcherTimer|System\.Threading\.Timer|CancellationTokenSource|PeriodicTimer` |
| 事件泄漏 | `\+=`（配合 `-=` 缺失判断） |
| 静态可变状态 | `static\s+(?!readonly|class|void|async|Task|bool|int|string|double|float|long|event|partial|sealed)[A-Za-z<>,\[\]\? ]+\s+[A-Za-z_]+\s*(=|;)` |
| 文件系统危险操作 | `File\.(Move|Copy|Delete|WriteAllText|Replace)|Directory\.Delete|Path\.Combine` |
| 反序列化/空值 | `JsonSerializer\.(Deserialize|DeserializeAsync)|GetProperty\(|\["` |
| 资源释放 | `IDisposable|Dispose\(|SafeHandle|Marshal\.(Free|Alloc)|CreateFile|CloseHandle` |
| P/Invoke | `DllImport|LibraryImport|extern` |
| 数值/索引 | `\[[a-zA-Z_][a-zA-Z0-9_]*\s*[-+]|Substring\(|\.First\(\)|\.Single\(\)|\[0\]` |
| 时间 | `DateTime\.Now|DateTime\.UtcNow|DateTimeOffset\.Now|TimeSpan\.From` |
| 本地化 | `Strings\.|ResourceLoader|GetString\(` |
| AOT/反射 | `GetType\(\)\.Get|Activator\.CreateInstance|Type\.GetType|MakeGenericType|dynamic` |

对每个命中：先判断是否是「本项目既有安全封装」（如 `UiDispatch`、`ResilientJsonStore`、`SafeHandle` 包装）→ 是则跳过并记入观察项；否则回读上下文 30–80 行确认可达性。

### 2.2 深读预算
- 深读（完整读）**10,000–15,000 行**，优先：scope 内行数最大的 10 个文件 + 本轮改动最大的 10 个文件 + 全部未跟踪新文件（在你 scope 内的）。
- 其余文件：靠 2.1 扫描 + 定点阅读（每次 ≤200 行，围绕命中点）。
- 报告必须声明：深读文件清单、扫描覆盖文件数/行数、未覆盖部分及原因。

### 2.3 交叉验证
- 判断「是否真缺陷」必须考虑调用方：grep 该 API 的调用点，确认参数来源、线程上下文、异常路径。至少对每个 P0/P1 候选做一次调用链回读。
- 涉及契约的（widget 生命周期、z-order、native ABI、本地化键、AOT），以 `docs/architecture/**`、`native/README.md`、`AGENTS.md` 为准绳，指出「代码与契约不一致」而不是「代码与我的偏好不一致」。

## 3. 分级与置信度

**严重度（只按用户可感知后果定级，不按代码丑不丑）**
- **P0**：常见使用路径上必现的数据丢失/损坏、崩溃、启动失败、安全漏洞（任意路径写入/提权/凭据泄漏）、native 层 UB 或 panic 跨 C ABI。
- **P1**：特定但现实条件下（并发、异常、断电、特定系统版本、特定文件类型/名称）的数据丢失/损坏/崩溃/功能完全失效；资源泄漏导致长时间使用后失效。
- **P2**：功能缺陷或体验破坏（错误结果、状态不一致、竞态偶发、泄漏有限、错误被静默吞掉导致用户困惑），有明确触发条件。
- **P3**：低影响（边界输入、日志噪音、理论竞态、可维护性风险但当前不可达）。

**置信度**
- **确定**：已回读全部相关代码路径，能给出触发步骤。
- **高**：代码证据充分，仅缺少运行时确认。
- **中**：证据存在但依赖未验证的外部条件（系统版本/驱动/时序）。
- **待证**：疑似，需运行或更多上下文；只能进观察项，**不得**计入缺陷统计。

## 4. 报告结构（严格按此模板，中文书写，标识符原样）

```markdown
# <Sx> <维度名>专项审查报告（Round-17）

- 审查 Agent：Sx
- 审查时间：2026-10-27
- 审查基线：工作树（HEAD 61213206 + 未提交改动 + 未跟踪文件）
- scope 清单：docs/quality/rounds/round-17/scope-Sx.txt（N 文件 / M 行）
- 深读：K 文件 / L 行；扫描覆盖：P 文件 / Q 行（覆盖率 R%）

## 0. 结论摘要
（3–8 行：本维度最严重的 3 个问题、总体风险判断、是否有 P0/P1）

## 1. 覆盖率与限制
- 深读文件清单（路径 + 行数）
- 未覆盖/浅覆盖文件与原因
- 方法学限制（静态审查不能证明什么）

## 2. 缺陷清单
### Sx-01 <一句话标题>
- **严重度**：P1　**置信度**：高　**类别**：并发/持久化/资源/异常/契约/安全/UI
- **位置**：`src/DeskBox/....cs:123-140`（多处位点全部列出）
- **代码证据**：
  ```csharp
  // 摘录 2–8 行，保留原始缩进
  ```
- **触发条件**：（具体、可复现的步骤或时序）
- **后果**：（用户可见后果，量化：丢多少数据/多大概率/多久后失效）
- **根因机制**：（为什么会这样，涉及哪条调用链/哪个不变量被破坏）
- **修复方向**：（1–3 条，最小侵入优先；不要写完整补丁）
- **关联**：（同根因的其他位点 ID）

（重复上述结构；同一根因合并为一条，位点列全）

## 3. 观察项（非缺陷但需关注）
- 每条：位置 + 现象 + 为什么暂不定性为缺陷

## 4. 契约与架构隐患
- 与 docs/architecture、AGENTS.md 契约不一致之处；分层/依赖方向问题；扩展点缺失

## 5. 统计
| 严重度 | 数量 | | 置信度 | 数量 |
|---|---|---|---|---|
（表格）

## 6. 复核用检索命令
（列出 5–10 条 grep 正则/文件:行，供 Lead 在 30 秒内验证最关键结论）
```

## 5. 去重与归属

- 同一根因多处位点 → 一条，`位置` 列全，标题写「模式名（N 处位点）」。
- 只报你 scope 内文件的问题；若根因在 scope 外，写清「根因位于 X，本报告只记录症状」。
- 不要引用其他 SubAgent 的报告（你们互相不可见）。

## 6. 输出

- 报告路径见各自任务说明；**只写这一个文件**。
- 完成后向 Lead 返回 ≤40 行摘要：各严重度数量、P0/P1 逐条（ID｜文件:行｜标题｜置信度）、最值得复核的 3 条及理由、覆盖率。
