---
id: kd_dfd1a44e-1ccc-437c-a9f4-b6896d0dce52
injectMode: inherit
injectAgents:
- '*'
aiEditMode: inherit
---

# UI、绑定与本地化

## 结构与职责

SampleScene_PC 的抽牌堆和弃牌堆仍在 BattleActionBar 下。HandSystemUI 在初始化及画布尺寸变化后的 LateUpdate 将两个图标的中心连线中点水平对齐 PlayArea 中心，保留间距和纵向位置。

Windows 主菜单由 StartMenuUI 在初始化、切换语言和恢复主菜单时刷新 ForumButton。保留入口的构建仅在简体中文显示玩家交流群。ForumFix 离线包保留此按钮，英文发行商构建仍在打包时移除。Android 不使用该语言限制。

Windows 默认无边框全屏。仅主菜单 StartScene 的 SettingsPanel 下有 DisplayModeButtons，两个 Button 通过 Inspector 绑定，使用 ui.display.fullscreen 和 ui.display.windowed。窗口化按工作区选择不超过 1280×720 的 16:9 尺寸。局内设置不提供显示模式切换，移动端隐藏此组。

PC 的 JuicyMotion、手牌、箭头行、道具、地图方向和详情触发器使用 HoverHitArea 记录鼠标命中的 Graphic 初始范围，动画期间动态补偿 raycastPadding，离开、禁用或拖动时恢复。PE 场景不启用该补偿。手牌、出牌、附魔、删除、牌堆和历史箭头还由 SpritePhysicsShapeRaycastFilter 检测起始位置与抬起位置之间的轮廓，原位置随行滚动。出手按钮的拳头图标也保留旋转、缩放前的命中轮廓。教程遮罩同步放行当前可操作箭头或出手按钮的悬停区域。

PC 主菜单隐藏反馈，底部按钮由 IconButtonGroup 等距布局。中文显示社群，非中文沿用隐藏社群的规则。PE 保留反馈。存档删除键使用 ui.save_slot.delete，显示 X，通用删除文案独立。

PC 道具拖拽按圆弧固定槽距和道具中心预览插入位置，跨过中点再多走 5% 槽距才换位。拖动期间暂停槽位悬停动效与提层，松手通过 ReorderMagic 提交。PE 仍按固定槽位命中。

主菜单StartMenuUI、游戏内HandSystemUI/UIManager编排，具体PanelUI与View负责刷新。Scene容器、Prefab内容项是现行协作偏好；旧代码的动态兜底和按名查找属于兼容实现，不作为新面板范式。

PC与PE分别保有布局/槽位预制体：`Assets/Scenes/SampleScene_PC.unity`、`Assets/Scenes/SampleScene_PE.unity`，`Assets/Prefabs/UI/MagicSlot_PC.prefab`、MagicSlot_PE.prefab。共享代码变化两端生效，Scene结构/绑定变化须逐端处理；不整场复制覆盖PE美术调参。PvOnly和PC二层亦可能挂共享组件，按实际用途确认范围。

UnifiedDetailContentBuilder生产统一详情，UnifiedDetailPopupUI展示；AddedDetailedUI/UnifiedDetailArrowSequenceUI显示附加框与序列。EnchantIconUI与Enchant_Color资产负责附魔图标。用户美术配色、文字、位置与引用要保留；不能为了点击行为运行时重写“X”等按钮文案。

战斗中，HandSystemUI 在出牌命令成功后用 PreviewMatches 检查包含本次插入箭头的配方。每个符合的道具槽复用 MagicTriggerFeedbackUI 的闪光层一次，方向波纹留给实际施法。商店商品价签由 ShopPriceStyle 控制文字颜色，不添加描边。金币不足使用警示色，可支付后恢复原色。

## 本地化

`Assets/Scripts/Data/LocalizationSystem.cs` 加载 Resources/Data/Localization 中的语言主表与 _UI/_Tutorial/_Buff/_Material/_Modifier/_MagicModifier/_Enemy/_Event/_Tag/_Relic 补表，中英各 11 份。JSON 顶层 items，每项为 **key/text**。首次启动默认 zh-CN，主菜单设置选择 English 后通过 PlayerPrefs 的 `localization.language` 保存。英文先加载中文再覆盖同名键，双参数 GetText 遇空串会返回调用处的 fallback。

原工程 StartScene 启用 TapTap 和首启数据收集询问，编辑器默认跳过 TapTap。PrivacyConsentPanel 绑定的中文正文和按钮未接语言表。使用 Tools/BuildPublisher.ps1 构建的独立 Windows 包关闭平台后端和采集询问，OXY_PUBLISHER 开放一键全解并将首次启动语言改为 en-US，中文仍作为缺键回退表。历史记录箭头数量后缀允许英文为空，使用单参数 GetText 保留空串。

`Assets/Scripts/LocalizedTMPText.cs`有有效key时表值覆盖场景TMP，缺失/空才fallback。改场景中文不等于运行文案已改；删组件前先确认英文是否因此回退中文。LocalizedImageSprite负责语言图片，详情/关键词另有解析。

TutorialManagerUI 按 SampleScene_PE 或移动平台选择教程布局。第 6 页道具说明和第 20 页事件说明读取 tutorial.v2.6.mobile、tutorial.v2.20.mobile，缺失回退共用正文。标题及其他页面共用 tutorial.v2.*。

事件中文审阅源为 `Assets/Docs/事件本地化文本审阅.md`；改动要回写中英表及相应事件结构。其他文案先确认目标key、场景组件和默认文本的来源，不自动“同步”覆盖美术独立内容。

历史记录列表与详情通过 RunSaveSystem.FormatHistoryProgress 根据章节、节点和关卡编号按当前语言生成进度。教程编号 100 使用 chapter.tutorial.name。存档里的 progressText 只保留结算时快照，切换语言无需改写历史文件。

## 常见边界

- RectTransform拉伸锚点时sizeDelta不是最终宽高；操作前看局部字段与世界标注，勿把画布像素/世界坐标混写。
- dim遮罩若是面板兄弟，开关必须覆盖两者；面板消失但遮罩仍可吞点击。
- SpringLineHighlightUI.hideOnAwake会停整棵子树，不可挂在需常显的内容父级却保留true。
- 悬停、移动确认与快捷键分支不同；真实点击要RaycastAll+ExecuteEvents，onClick.Invoke不能证明未被遮挡。
- FZG_CN SDF缺部分符号（如「」〈〉～◆※★）；以实际渲染/Console缺字告警判断，HasCharacter曾误判。优先用已有字形，别顺手重建字体资产。
- Serialized字段/方法改名先查代码及Unity序列化使用，加FormerlySerializedAs/迁移，避免例行保存场景把旧美术参数洗掉。

方法见 `Locus/knowledge/skill/scene-ui-integration/SKILL.md`。文档任务无需为此启动Play；无法观察的画面/真机明确未验证。
