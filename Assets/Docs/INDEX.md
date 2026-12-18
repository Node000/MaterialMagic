# 项目文档入口

日常开发从 `AGENTS.md` 或 [项目现状](Workflow/PROJECT.md)进入；方法在 [项目Skill索引](../../Locus/knowledge/skill/INDEX.md)。本目录保留人类说明、文案与交付资料，模块事实留在项目知识，不再复制多份完整架构。

| 内容 | 入口 |
| --- | --- |
| 环境/场景/配置权威来源 | [PROJECT](Workflow/PROJECT.md) |
| 模块与HandSystemUI入口 | [ARCHITECTURE](Workflow/ARCHITECTURE.md) |
| 已知缺口/未接入边界 | [KNOWN_GAPS](Workflow/KNOWN_GAPS.md) |
| 逻辑/表现分离运行验收 | [PC/PE截图与真实交互](逻辑表现分离运行验收.md) |
| 随机数与防SL（仅审查） | [seed、恢复与商店保护](运行随机数与防SL审查.md) |
| Bug 96–110（实施前方案） | [修正入口、设计口径与验收](Bug96-110修复方案.md) |
| 内容查询与测试 | [开发命令](../../README_WORKFLOW.md) |
| 二层地图制作、同步与发布 | [PlotWeave 操作说明](../../ExternalTool/PlotWeave/README.md) |
| 当前游戏规则 | [current-game](../../Locus/knowledge/design/current-game.md) |
| 二层 3D 与小地图 | [现有内容盘点与生成规划](二层3D与小地图生成规划.md) |
| 遗物逻辑系统（已实现，未接投放/UI） | [实现与测试](遗物系统逻辑实现说明.md)、[完整设计](遗物系统代码设计.md) |
| 事件文本编辑源 | [事件文案](事件本地化文本审阅.md) |
| 教程当前文本/推进 | [教程文案](教程文本与顺序审阅.md) |
| PC/PE场景维护 | [平台场景](PE场景迁移方案.md) |
| Boss/附魔图标 | [图标配置](Boss图标与附魔图标配置.md) |
| 敌人意图/状态图标 | [敌人显示](敌人特殊意图与状态图标绘制清单.md) |
| 附魔价格模型 | [价格配置](箭头附魔价格配置.md) |
| 匹配/视觉顺序 | [道具顺序](道具触发顺序修复.md) |
| SFX增益方法 | [SFX](SFX音量归一化.md) |
| 平台开关/UI行为 | [同意UI](隐私授权UI需求与文案.md) |
| 政策草稿（未发布） | [政策草稿](隐私政策（最新埋点审阅版）.md) |
| 埋点本地登记 | [维护说明](埋点后台录入表.md)，[event.csv](event.csv)、[eventProp.csv](eventProp.csv)、[userProp.csv](userProp.csv) |
| 埋点分析入口 | [分析指南](TapDB数据分析配置清单.md) |

## 历史方案与恢复

- 二层地图早期方案可查 [现状调研与改造批次](History/二层地图现状调研与改造实施案.md)、[需求与整体方案](History/二层地图系统实现方案.md)、[代码详细架构](History/二层地图系统代码架构.md)。当前生成与发布流程以 PlotWeave 和 Unity 实现为准。
- [知识重建与恢复方式](History/REBUILD_RESULT.md)。旧 PE 同步、Bug 方案、音效候选与政策版本路径保留简短跳转。旧全文保存在 [恢复档](Archive/knowledge-before-rebuild-2026-11-05.zip)，日常不加载。

新增道具/敌人/事件的Resources就近README只作Skill导航；详细说明继续放Assets/Docs，不再在数据旁维护第二套字段教程。
