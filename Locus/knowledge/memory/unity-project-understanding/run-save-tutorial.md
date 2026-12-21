---
id: kd_c817b79d-4847-449c-9cd0-e38ada2b7d43
injectMode: inherit
injectAgents:
- '*'
aiEditMode: inherit
---

# 运行、保存与教程隔离

## 正常入口

`Assets/Scenes/StartScene.unity` 的 StartMenuUI 选择槽位、开局配置与进阶，再经 SceneTransitionManager 进入主体场景。`Assets/Scripts/HandSystemUI.cs` 的 Awake 检查 GameSceneEntryRequested/场景转场标记；直接 Play 主体场景通常建立 directSampleDebugRun，不写正式检查点。Debug 场景通过不证明正常入口可存档。

`Assets/Scripts/Data/RunManager.cs` 管章节池、地图与局内随机，`Assets/Scripts/Simulation/RunSession.cs` 持正式节点状态转移；`Assets/Scripts/Data/RunMapNodeModel.cs` 管格子。PlayerStatus携带seed/step按需生成并保存，不预生成串；正常收益随机走此链，但敌人首次意图仍有全局Random旁路。`GameSession` 是共享会话的整局脚本host；Production factory使用真实开局与一层生成。

## 保存契约

`Assets/Scripts/UnityAdapters/RunSaveSystem.cs` 持版本4正式三槽IO、PlayerPrefs选槽与history（最多100条）；`Application.persistentDataPath/Save/` 下run_slot_N.json、history_slot_N.json，N=1..3。纯DTO导出/重建已在 `Assets/Scripts/Simulation/RuleRunSnapshot.cs`，RunSaveSystem委托该规则，不把Resources当用户档。

正式DTO含牌库/道具/附魔、地图/池/Boss组、进阶、seed/step、节点战斗/商店/事件；MaterialCardSaveData递归linkedCards，MagicSlot按numericId/modifierId重建，magicReadingOrder另存槽位阅读rank。v4含遗物/pending及有状态Buff runtime；旧档缺字段兼容，不触发获得/施加链。保ID不等于保所有运行字段，旧JSON不是完整内存图；循环linkedCards正式导出明确拒绝，不静默裁断。遗物未settled或faulted不可保存。

HandSystemUI.SaveRunProgress按Map/Node检查点去重；Force仅绕去重，不绕directSampleDebugRun与事务guard。`HasUnpersistedChoiceSession` 从战斗基础金币准备起至奖励事务收尾、以及整个EventChoiceSession/BattleRewardSession存在期间拦普通/Force保存，不仅检查当前是否PendingChoice，防基础金币、即时效果、取消/多阶段选择被半途落盘。商店从player.CurrentShop导出offers/undo/refreshCount/layerOfferCounts，不查面板。奖励棋盘正式DTO仍无坐标/已领取中途快照，保持原节点边界，不能逐格强存收益。

`RunMemorySnapshot` 是进程内分支：显式catalog/profile、Combat/命令状态，加[JsonIgnore] FullGraph与EnemyRuntime保共享/循环卡图、具体modifier/buff/敌派生runtime。只在settled决策点捕获，死亡/遗物队列中拒绝；JSON往返会失去这两个内存分支，不能称完整跨进程快照。

`GameSessionCheckpoint` 是另一种跨进程方案：归档content/profile/difficulty/初始生命金币/seed与完整命令日志，使用同一factory初始化后重放到相同决策/PendingChoice并核验指纹；不是序列化半个PendingChoice。Choice nonce归一为choice:N，恢复强制Simulation服务。Factory须从恢复player的scoped catalog创建适配器（CreateContent），不能闭包旧世界；contentVersion/factory兼容性由调用方负责。指纹是断言，不是完整状态克隆；此协议不替代正式槽位IO。

普通保存未传sceneName，EnterSecondFloor显式传，后续空值覆盖风险仍需按当前代码核验。事件/休息恢复未存手牌且先构造随机配方再覆盖，会额外耗流、重发手牌并再次保存step；鹿男缓存未持久化、恢复后显示getter重抽。商店savedState直接恢复具体货架，成功刷新事务在动画前Force保存，未证简单load能免费刷货架。仅只读审查未修，详见 `Assets/Docs/运行随机数与防SL审查.md`。

直接Debug只挡两条检查点保存，不挡Awake.EmitAscensionSelect直接读unlock、默认services图鉴写入、正式StartShopLevel读run或结果页清档。运行隔离必须在SubsystemRegistration后、目标Awake前注入无IOservices/profile并检查旁路；不能宣称directSampleDebugRun本身保证零用户档读写。未授权不清真实档。

## 教程

主菜单 StartTutorial 直接以 balanced 进入教程，跳过牌组选择。RunSaveSystem.BeginNewTutorialRun/ConsumeStartingTutorialRun/EndTutorialRun 控制临时上下文；SaveCurrentRun 与 RecordRunEndAndClearCurrentRun 在教程中跳过，不清普通运行档。DifficultyUpgradeSystem.InitializeNewRun 对教程用A0，教程开局固定配置和金币10。

新版教程分镜见 `docs/review/tutorial-v2.md`。章节 100 是 1×6 地图，出生后依次为 1001 首战、1004 集火战、301 奖励棋盘、1002 路牌和 1005 Boss。首战结算选择道具，排序页点击继续，保留原顺序并按普通规则生成商店货架。第二战结束直接返回地图。奖励棋盘自由操作，高级假人（1002）生命为 20，Boss 使用普通战斗规则。教程出牌阶段允许点击取回和拖动重排手牌、出牌区箭头；取回后回到对应选牌步骤，不回退集火或已完成的换牌。

`TutorialPolicy` 与 `BattleCommandSession` 负责出牌、集火、换牌和出手条件。首战等待两页说明结束再开始回合，首战及第二战首回合固定两张上箭头。第二战第二回合两张右箭头换两张上箭头，事件两张右箭头换两张左箭头，只打一张。教学假人的外观沿用配置资产，GameDataReader 使用 Enemy_1001.json 的生命、初始状态和意图，第二战通过 FocusVariant 区分左右。路牌事件 1001 的灼热、坚固由 EventResolutionSession 执行，分别限定火酒和普通上箭头。

`TutorialManagerUI` 复用 PC/PE 的场景窗口与中英 Tutorial 表中 tutorial.v2.* 文本。地图引入直接框住地图面板，首次移动显示说明，后续回图进入 MapAdvance，只框住 ↑。PC 的事件、强化和附魔教学位于屏幕左侧，按同级顺序保持在对应面板上层，仅避让高亮目标。所有说明页均可全屏点击继续，无定时翻页。PC 道具高亮使用半量边距。悬停和长按均保留高亮框与遮罩，仅路牌选项额外高亮详情，PC 合并为一框，PE 将左侧详情与右侧选项分框，关闭后恢复，不改变步骤和输入限制。强制操作页须完成指定动作。道具强化先选灼热（Upgrade），再点击火酒（UpgradeTarget），通过事件选择流程立即生效，直接进入箭头附魔。标题居中，正文段落用双换行分隔。说明窗口靠近目标并留出阴影间距，道具栏、出手和更换优先向上排，手牌说明在侧边避让出牌区。PE 说明窗口按安全区域排布，手牌、事件与箭头附魔说明优先放在右侧更换按钮上方，选取附魔目标时还要避开选牌面板。换牌过渡期间无手牌目标时继续定位。说明框按关联面板开合、手牌入场和位置稳定状态显示，不添加固定等待。奖励棋盘说明临时加高，PC 在棋盘左侧，PE 在右侧，不增加输入限制。道具强化说明在左侧垂直居中，道具介绍与排序在固定栏左侧，右侧相邻按钮仅收紧视觉框。HandSystemUI.GetTutorialTargets 提供实时控件，TutorialCutoutMaskUI 绘制合并线框，TutorialInputBlockerUI 只放行目标矩形。商店和奖励棋盘不拦截操作。实际游玩和无场景命令共用战斗门控，场景内排序说明、商店和说明时序须在 Player 单独检查。
