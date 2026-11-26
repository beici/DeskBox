# Round-18 十路全量代码缺陷深度审查

- 基线：`wip/fix-bug` @ `61213206` + 工作树未提交改动（含 R17 整改批 5 处修复与未跟踪截图标注源码）
- 方式：纯静态审查，不运行任何代码/构建/测试；十路并行，各自独立出报告；主流程汇总、复核、去重、分级
- 协议：`REVIEW-PROTOCOL.md`（严重度 P0–P3、置信度、模式扫描 + 深读预算、7 节报告模板、编号规则）
- 覆盖面：994 文件 / 358,283 行，十份 `scope-S1.txt` … `scope-S10.txt` 互不重叠

## 分工

| 路 | 维度 | 文件数 | 行数 | 报告 |
| --- | --- | --- | --- | --- |
| S1 | 服务层基础与外壳交互（Services A–G 段） | 129 | 41,202 | `S1-服务层基础与外壳交互专项审查报告.md` |
| S2 | 服务层功能域（搜索/天气/待办/音乐/更新/通知/钩子） | 149 | 40,617 | `S2-服务层功能域专项审查报告.md` |
| S3 | 服务层 widget 编排与动画 | 126 | 39,984 | `S3-服务层Widget编排与动画专项审查报告.md` |
| S4 | ViewModels 与 Features | 94 | 30,360 | `S4-ViewModels与Features专项审查报告.md` |
| S5 | ViewModels 后半段 + Views 设置分区/窗口基类 | 50 | 31,324 | `S5-ViewModels与Views专项审查报告.md` |
| S6 | Views 设置分区与窗口实现 | 51 | 29,208 | `S6-Views设置分区与窗口实现专项审查报告.md` |
| S7 | Controls 基础控件与标注层 | 86 | 37,987 | `S7-Controls基础控件与标注层专项审查报告.md` |
| S8 | Controls/WidgetContents 与 Models | 124 | 37,025 | `S8-WidgetContents与Models专项审查报告.md` |
| S9 | 原生 Rust 层 + App 启动/关闭序列 + AOT 契约 | 58 | 39,603 | `S9-原生层与启动关闭专项审查报告.md` |
| S10 | Contracts + Platform + Helpers + Sync | 127 | 30,973 | `S10-契约Platform与Helpers专项审查报告.md` |

## 流程

1. 十路审查（本目录各专项报告）
2. 主流程复核与去重 → `总报告-全量代码缺陷审查.md`
3. 台账更新（`docs/quality/defect-ledger.md`）与 TODO 清单（`docs/quality/全量任务TODO清单.md`）
4. 整改方案（`docs/quality/rectify/R18-remediation-plan.md`）→ 独立方案复核 → 按方案修复 → 修复验证
5. 下一轮（Round-19）重新开启十路审查，持续迭代

## 本轮前置状态（供审查员参考，不构成结论）

- R17 整改批已落地并验证：DEF-133（文本标注导出成实心块）、DEF-134（退出前置段移入 try）、DEF-135（删除 `single-instance` 步骤，互斥体统一由 `ShutdownApplicationAsync` 的 finally 释放）、DEF-151（门禁棘轮 + 基线红灯刷写）、DEF-189（新立案：栅格化器 P/Invoke 越过 Platform 域）。
- 全量回归 6214 项中 11 项失败，已分类为环境（%TEMP%/注册表/无打包上下文/缩略图通道）与存量契约漂移（`ModuleBoundaryContractTests` 对 `ScreenshotAnnotationRasterizer.cs` 的 12 处 P/Invoke），无本轮引入的回归。
