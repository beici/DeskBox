# Round-17 全量代码缺陷审查（5 路并行 · 从零独立重审）

- 启动时间：2026-10-27
- 基线：工作树（HEAD `61213206` + 210 文件未提交改动 + 13 个未跟踪源码文件）
- 性质：**纯静态审查**，不运行代码/测试；最小侵入（只写报告）
- 原则：不信任任何历史审查结论，5 个 SubAgent 从代码本身独立取证；Lead 复核后统一编号定级

## 分工（按目录/域切分，清单见 `scope-S*.txt`，互不重叠）

| Agent | 维度 | 范围 | 规模 |
|---|---|---|---|
| S1 | 数据与服务面（持久化/迁移/备份/同步/更新/搜索/天气/待办/音乐/通知/热键/日志诊断） | `src/DeskBox/Services/**` 数据面 196 文件 | 61,277 行 |
| S2 | 窗口与 widget 生命周期、并发与线程归属、拖放、z-order、动画协调 | Services 窗口/拖放域 208 文件 + `Views/Widget*`、`ContentWidgetWindow*`、`ScreenshotCapture/PinWindow` | 72,694 行 |
| S3 | 设置/搜索/引导等界面与视图模型状态机、绑定、本地化呈现 | 其余 `Views/**` + `ViewModels/**` + `Features/**` 155 文件 | 57,140 行 |
| S4 | 控件层与模型层（WidgetContents/WidgetShell/FileSurface/ScreenshotAnnotation/DesktopOrganization UI/Models） | `Controls/**` + `Models/**` 210 文件 | 67,716 行 |
| S5 | Native Rust/AOT 契约/App 启动与生命周期/Platform/Helpers/构建脚本与安装器/本地化键/测试契约 | `native/**` + `App.*.cs` + `Contracts/**` + `Platform/**` + `Helpers/**` + Updater 183 文件 | 63,791 行 |

- 作业标准：`REVIEW-PROTOCOL.md`（分级、置信度、报告模板、风险模式清单）
- 报告：`S1-数据与服务面专项审查报告.md` … `S5-原生AOT与契约横切专项审查报告.md`

## 流程

1. 5 路独立审查 → 各自 Markdown 报告（含覆盖率声明、问题五要素、观察项、复核命令）
2. Lead 复核（逐条回读代码验证）→ 去重合并 → 分级分类 → `ROUND-17-总报告.md`
3. 台账：`docs/quality/defect-ledger.md` 追加 DEF-133 起编号；`docs/quality/全量任务TODO清单.md` 追加 Q 节
4. 整改：`docs/quality/rectify/R17-remediation-plan.md` → 独立方案复核 → 最小侵入修复 → 构建/回归/静态门禁验证
5. 修复验证通过后开启下一轮（10 个 SubAgent）
