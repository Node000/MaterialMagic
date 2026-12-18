# 项目开发导航

从 [文档索引](Assets/Docs/INDEX.md) 查找专题。开发工具使用 Node.js 18+，在项目根目录运行，无需安装 npm 依赖。

| 任务 | 命令 |
| --- | --- |
| 检查道具、遗物和敌人 | `node Tools/check.mjs content` |
| 根据 ID 或类名查配置、覆盖来源、工厂和实现 | `node Tools/check.mjs find magic_ignite` |
| 向标准输出生成 JSON 索引 | `node Tools/check.mjs index` |
| 运行 PlotWeave 区域数量测试 | `node Tools/check.mjs map` |
| 合并执行内容与地图检查 | `node Tools/check.mjs` |

检查范围和 Unity 对应测试见 [项目验证说明](Assets/Docs/Workflow/PROJECT.md#验证与任务边界)。地图制作和发布见 [PlotWeave](ExternalTool/PlotWeave/README.md)。

- 协作入口：`AGENTS.md`
- 项目现状：`Assets/Docs/Workflow/PROJECT.md`
- 架构地图：`Assets/Docs/Workflow/ARCHITECTURE.md`
- 模块知识：`Locus/knowledge/memory/unity-project-understanding/`
- 当前玩法：`Locus/knowledge/design/current-game.md`
- Skill 索引：`Locus/knowledge/skill/INDEX.md`
- 已知缺口：`Assets/Docs/Workflow/KNOWN_GAPS.md`
- 旧资料恢复档：`Assets/Docs/Archive/knowledge-before-rebuild-2026-11-05.zip`，非当前指令，不默认解压或读取。

不要建立第二套 docs/agent-skills 副本。项目知识纳入 Git，Locus 运行配置、会话与工作树继续忽略；不自动提交。新增/删除项目 Skill 同步索引即可，不安装到用户级目录。

未来修改时先更新对应现行说明；不复制源码中的完整数值表或每次生成全库哈希。无长期变化不制造日志。外部 BaseWorkflow 源副本不随本项目变化自动同步。
