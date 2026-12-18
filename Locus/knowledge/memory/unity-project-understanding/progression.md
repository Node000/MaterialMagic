---
id: kd_613daf22-d9c2-43c9-8988-b4c017e3159a
injectMode: inherit
injectAgents:
- '*'
aiEditMode: inherit
---

# 进阶、解锁、基础强化与图鉴

`Assets/Scripts/Data/DifficultyUpgradeSystem.cs`同时定义进阶数据/运行状态与修改器；AscensionSystem管理选择和可选边界。`Assets/Resources/Data/AscensionData.json`列等级到upgradeIds，DifficultyUpgradeData.json列实际效果。正负阶按各自方向累计；教程InitializeNewRun使用A0，读档InitializeFromSave恢复difficulty而非菜单当前选择。

StartAscensionSelectionUI、AscensionDetailPanelUI、AscensionTopBarIndicatorUI分别对应菜单抽屉、详情与局内显示。新增进阶应检查实际Modify入口是否被玩法调用，不仅增加一条数据。地图、敌人运行定义、金币、商店、出牌上限等有不同修改点；配置数值不能直接当最终值。

`Assets/Scripts/Data/UnlockSystem.cs`按targetType/targetId规则过滤开局、道具、箭头附魔、道具强化；没有规则通常默认开放。Magic可先按字符串id规则，再按numericId回退。UnityAdapters/UnlockProgressSaveSystem经RuleProfilePersistence端口持久化进度；每世界Rules.Profile是detached固定输入，Simulation不读写真实profile；正常运行结算调用推进与弹窗；教程隔离，不用调试授予代替正式条件验证。

主菜单设置中的「一键全解」开放给 Editor、带 `OXY_PUBLISHER` 的发行商包和显式启用 `MATERIALMAGIC_QA_UNLOCK` 的 Development Build。构建场景处理器读取目标平台的 Scripting Define Symbols，普通正式包移除按钮子树且不编入解锁逻辑。发行商用 Oxy Dungeon 原有的 Save 和选槽键，QA 玩家包用 Save_QA 和独立选槽键。Editor 可用绝对路径环境变量 `MATERIALMAGIC_EDITOR_SAVE_PATH` 隔离验证。

确认后 `DeveloperUnlockService` 只给当前槽补规则、开放进阶上限、点亮现有道具图鉴；不伪造通关、不清原弹窗队列、不修改正在进行的局。操作持久化，可重复调用补后续内容；图鉴/解锁各写自己的文件，失败可以重试。

主菜单预先创建图鉴条目。每次打开图鉴，StartMagicCodexPanelUI 按当前槽刷新；StartMagicCodexItemUI 从锁定切换为已发现时，通过 MagicItemView.RefreshBoundVisual 恢复已绑定道具的图标、名称和标记。验证全解时也要检查同一会话中预热过的卡片，单看发现数量无法确认占位图已替换。

`Assets/Scripts/Data/ArrowUpgradeSystem.cs`、ArrowUpgradeConfig、ArrowUpgradePanelUI与Visual配置已存在；RunSaveSystem保存节点ID、下回合护盾等，PlayerState基础效果接入。二层入口未正式串联，不能把“强化系统存在”写成“二层过渡流程完成”。数值/颜色从SO和现有视觉配置读，不复制到代码默认值。

`Assets/Scripts/StartMagicCodexPanelUI.cs` 的RebuildMagicItemList枚举GameDataDatabase.MagicData.Values、按numericId排序，常规新增道具无需另一份图鉴登记。面板已构建后缓存列表，改数据库需重建面板/新会话，普通刷新不保证新项出现。

`Assets/Scripts/MagicCodexProgressSystem.cs` 管发现/NEW标记，PlayerState.SetMagicAtSlot经Services通知发现；生产bootstrap绑定MarkMagicDiscovered，Simulation无真实写入。图鉴发现不等于UnlockSystem开放奖励池；验证入槽可能影响真实图鉴进度，要隔离/恢复。新增内容按需求考虑获得、解锁、图鉴和历史存档，不默认把四者全部强制联动。

遗物纯逻辑已实现，入口见 `memory/unity-project-understanding/relics.md` 与 `skill/relic-integration/SKILL.md`；包含实例/计数、Buff/战斗联动、候选领取和v4存档。二层门控、正常渠道投放与UI未接，ShopSlotEnum.Relic/GainRelic仍不能当完整商品/事件入口。故障值/Tag过渡系统只留历史设计恢复档。
