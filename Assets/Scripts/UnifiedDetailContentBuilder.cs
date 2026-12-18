using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

public enum UnifiedDetailSourceType
{
    None = 0,
    Magic = 1,
    Material = 2,
    Buff = 3,
    EnemyIntent = 4,
    EventOption = 5,
    BonusReward = 6,
    MagicModifier = 7,
    /// <summary>箭头附魔（MaterialModifierData）。</summary>
    MaterialModifier = 8,
    /// <summary>商店功能按钮（刷新商品 / 删除箭头）等自建的按钮详情：主图标缩放单独控制。</summary>
    ShopFunction = 9
}

public enum UnifiedDetailAddedDetailType
{
    Keyword = 0,
    Enhancement = 1,
    Modifier = 2
}

public struct UnifiedDetailAddedDetail
{
    public int StackCount;
    public UnifiedDetailAddedDetailType Type;
    public string Title;
    public string Body;
    /// <summary>附魔类附加说明对应的附魔 id（用于在附加框标题左侧画两层附魔图标）；非附魔内容为 null。</summary>
    public string EnchantId;
    /// <summary>单层 Sprite 图标（如道具强化的图标）；没配时为 null。</summary>
    public Sprite Icon;
}

public struct UnifiedDetailContent
{
    public UnifiedDetailSourceType SourceType;
    public Sprite Icon;
    public string Title;
    public string Body;
    public Color AccentColor;
    public List<UnifiedDetailAddedDetail> AddedDetails;
    /// <summary>本内容对应的箭头附魔 id（附魔自身的详情，用于在面板左上角画附魔图标）；其它内容为 null。</summary>
    public string EnchantId;
    /// <summary>箭头的施法序列；非道具内容或空序列时为 null。</summary>
    public IReadOnlyList<MaterialEnum> Recipe;
}

public static class UnifiedDetailContentBuilder
{
    private const string DefaultSectionColor = "#FFE99E";
    private static UnifiedDetailTextConfig cachedTextConfig;

    private static UnifiedDetailTextConfig TextConfig
    {
        get
        {
            if (cachedTextConfig == null)
                cachedTextConfig = Resources.Load<UnifiedDetailTextConfig>("Config/UnifiedDetailTextConfig");
            return cachedTextConfig;
        }
    }
    public static UnifiedDetailContent Build(MagicModel magic, PlayerState player = null)
    {
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.Magic,
            Title = magic != null ? magic.Name : string.Empty,
            Body = BuildMagicBody(magic),
            AccentColor = MagicRaritySystem.GetBorderColor(magic != null ? magic.Data : null, Color.white),
            Icon = LoadMagicIcon(magic),
            AddedDetails = BuildMagicAddedDetails(magic),
            Recipe = magic?.GetCombatTrigger(player).Recipe
        };
        return content;
    }

    public static UnifiedDetailContent BuildEmptyMagicSlot()
    {
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.Magic,
            Title = LocalizationSystem.GetText("ui.magic.empty_slot.title", "空道具栏"),
            Body = LocalizationSystem.GetText("ui.magic.empty_slot.body", "可以放入新的道具"),
            AccentColor = Color.white,
            Icon = null
        };
        return content;
    }

    public static UnifiedDetailContent Build(MagicModifierData modifier)
    {
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.MagicModifier,
            Title = modifier != null ? LocalizationSystem.GetText(modifier.nameKey, modifier.id) : string.Empty,
            Body = modifier != null ? LocalizationSystem.GetText(modifier.descriptionKey, string.Empty) : string.Empty,
            AccentColor = Color.white,
            Icon = MagicModifierIconDatabase.Get(modifier)
        };
        return content;
    }

    public static UnifiedDetailContent Build(MaterialModifierData modifier)
    {
        return new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.MaterialModifier,
            Title = modifier != null ? LocalizationSystem.GetText(modifier.nameKey, modifier.id) : string.Empty,
            Body = modifier != null ? LocalizationSystem.GetText(modifier.descriptionKey, string.Empty) : string.Empty,
            AccentColor = Color.white,
            Icon = null,
            EnchantId = modifier != null ? modifier.id : null
        };
    }

    public static UnifiedDetailContent Build(MaterialModel material)
    {
        MaterialEnum displayMaterial = material != null ? material.GetArrowDisplayMaterial() : MaterialEnum.None;
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.Material,
            Title = GetMaterialTitle(material, displayMaterial),
            Body = BuildMaterialBody(material),
            AccentColor = GetMaterialAccentColor(material, displayMaterial),
            Icon = MaterialCardView.GetMaterialIcon(displayMaterial),
            AddedDetails = BuildMaterialAddedDetails(material)
        };
        return content;
    }

    public static UnifiedDetailContent BuildMapMove(MaterialEnum material)
    {
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.Material,
            Title = TextConfig.MapMoveTitle,
            Body = TextConfig.GetMapMoveBody(material),
            AccentColor = MaterialCardView.GetMaterialColor(material),
            Icon = MaterialCardView.GetMaterialIcon(material)
        };
        return content;
    }

    public static UnifiedDetailContent Build(BuffModel buff)
    {
        BuffDisplayData display = buff != null ? BuffDisplayDatabase.Get(buff.buffType) : null;
        string stackText = buff != null ? buff.GetTooltipStackText() : string.Empty;
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.Buff,
            Title = display != null ? display.Name + (!string.IsNullOrEmpty(stackText) ? TextConfig.BuffTitleStackSeparator + stackText : string.Empty) : string.Empty,
            Body = buff != null ? buff.GetDesc() : string.Empty,
            AccentColor = display != null && display.Icon == null ? display.FallbackColor : Color.white,
            Icon = display != null ? display.Icon : null
        };
        return content;
    }

    public static UnifiedDetailContent Build(EnemyModel enemy, EnemyIntentData intent, PlayerState playerState)
    {
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.EnemyIntent,
            Title = enemy != null ? enemy.GetIntentTooltipTitle(intent) : string.Empty,
            Body = BuildEnemyIntentBody(enemy, intent, playerState),
            AccentColor = new Color(1f, 0.48f, 0.9f, 1f),
            Icon = LoadEnemyIntentIcon(intent),
            AddedDetails = BuildIntentBuffDetails(enemy != null ? enemy.GetIntentTooltipBuffs(intent, playerState) : null)
        };
        return content;
    }

    public static UnifiedDetailContent Build(BattleIntentSnapshot snapshot)
    {
        if (snapshot == null) return default;
        return new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.EnemyIntent,
            Title = snapshot.TooltipTitle, Body = snapshot.TooltipDescription,
            Icon = LoadEnemyIntentIcon(snapshot.Intent), AddedDetails = BuildIntentBuffDetails(snapshot.TooltipBuffs)
        };
    }

    private static string BuildEnemyIntentBody(EnemyModel enemy, EnemyIntentData intent, PlayerState playerState)
    {
        if (enemy == null)
            return string.Empty;

        StringBuilder builder = new StringBuilder();
        AppendParagraph(builder, enemy.GetIntentTooltipDescription(intent, playerState));
        return builder.ToString();
    }

    private static string BuildIntentBuffBody(IReadOnlyList<BuffStackData> buffs)
    {
        if (buffs == null || buffs.Count == 0)
            return string.Empty;

        StringBuilder builder = new StringBuilder();
        for (int i = 0; i < buffs.Count; i++)
        {
            BuffStackData buffData = buffs[i];
            if (buffData == null || buffData.buffType == BuffEnum.None)
                continue;

            BuffModel buff = BuffModel.Create(buffData.buffType, buffData.stack);
            if (buff == null)
                continue;

            string name = LocalizationKeys.GetBuffName(buffData.buffType);
            if (string.IsNullOrEmpty(name))
                name = buffData.buffType.ToString();

            string description = buff.GetDesc();
            if (string.IsNullOrEmpty(description))
                continue;

            if (builder.Length > 0)
                builder.Append(TextConfig != null ? TextConfig.ParagraphSeparator : "\n\n");
            builder.Append(FormatTagTitle(name));
            builder.Append(TextConfig.LineBreak);
            builder.Append(description);
        }
        return builder.ToString();
    }

    public static UnifiedDetailContent Build(EventOptionData option)
    {
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.EventOption,
            Title = option != null ? LocalizationSystem.GetText(option.titleKey, option.id) : string.Empty,
            Body = BuildEventOptionBody(option),
            AccentColor = new Color(0.94f, 0.76f, 0.34f, 1f),
            Icon = LoadEventOptionIcon(option),
            AddedDetails = BuildTagDetails(option != null ? option.tagIds : null)
        };
        return content;
    }

    public static UnifiedDetailContent Build(BonusRewardData rewardData)
    {
        UnifiedDetailContent content = new UnifiedDetailContent
        {
            SourceType = UnifiedDetailSourceType.BonusReward,
            Title = GetBonusRewardTitle(rewardData),
            Body = BuildBonusRewardBody(rewardData),
            AccentColor = GetRewardAccentColor(rewardData),
            Icon = LoadRewardIcon(rewardData)
        };
        return content;
    }

    private static string BuildMagicBody(MagicModel magic)
    {
        if (magic == null)
            return string.Empty;

        StringBuilder builder = new StringBuilder();
        AppendParagraph(builder, magic.Description);
        return builder.ToString();
    }

    private static string BuildMaterialBody(MaterialModel material)
    {
        if (material == null)
            return string.Empty;

        StringBuilder builder = new StringBuilder();
        AppendParagraph(builder, BuildMaterialArrowEffectBody(material));

        MaterialEnum displayMaterial = material.GetArrowDisplayMaterial();
        if (displayMaterial != material.material && displayMaterial != MaterialEnum.None)
            AppendParagraph(builder, FormatInlineLabelValue(TextConfig.DisplayDirectionLabel, GetMaterialDirectionToken(displayMaterial)));

        return builder.ToString();
    }

    private static List<UnifiedDetailAddedDetail> BuildMagicAddedDetails(MagicModel magic)
    {
        List<UnifiedDetailAddedDetail> details = BuildTagDetails(magic != null && magic.Data != null ? magic.Data.tagIds : null);
        if (magic != null && magic.HasModifier && magic.PrimaryModifier != null)
            AddDetail(details, UnifiedDetailAddedDetailType.Enhancement, magic.PrimaryModifier.Name, magic.PrimaryModifier.Description, null, MagicModifierIconDatabase.Get(magic.PrimaryModifier));
        return details;
    }

    private static List<UnifiedDetailAddedDetail> BuildMaterialAddedDetails(MaterialModel material)
    {
        List<UnifiedDetailAddedDetail> details = new List<UnifiedDetailAddedDetail>();
        if (material == null)
            return details;

        for (int i = 0; i < material.enhancementIds.Count; i++)
            AddDetail(details, UnifiedDetailAddedDetailType.Enhancement, material.enhancementIds[i], string.Empty);

        if (material.modifiers != null)
        {
            var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < material.modifiers.Count; i++)
            {
                MaterialModifierModel modifier = material.modifiers[i];
                if (modifier == null)
                    continue;

                string modifierId = MaterialModifierFactory.GetId(modifier);
                if (!string.IsNullOrEmpty(modifierId) && indexById.TryGetValue(modifierId, out int index))
                {
                    UnifiedDetailAddedDetail detail = details[index];
                    detail.StackCount++;
                    details[index] = detail;
                    continue;
                }
                int nextIndex = details.Count;
                AddDetail(details, UnifiedDetailAddedDetailType.Modifier, LocalizationKeys.GetModifierName(modifier), LocalizationKeys.GetModifierDescription(modifier), modifierId);
                if (!string.IsNullOrEmpty(modifierId) && details.Count > nextIndex)
                    indexById.Add(modifierId, nextIndex);
            }
        }
        return details;
    }

    private static List<UnifiedDetailAddedDetail> BuildIntentBuffDetails(IReadOnlyList<BuffStackData> buffs)
    {
        List<UnifiedDetailAddedDetail> details = new List<UnifiedDetailAddedDetail>();
        if (buffs == null)
            return details;

        for (int i = 0; i < buffs.Count; i++)
        {
            BuffStackData buffData = buffs[i];
            if (buffData == null || buffData.buffType == BuffEnum.None)
                continue;

            BuffModel buff = BuffModel.Create(buffData.buffType, buffData.stack);
            if (buff == null)
                continue;

            string name = LocalizationKeys.GetBuffName(buffData.buffType);
            if (string.IsNullOrEmpty(name))
                name = buffData.buffType.ToString();
            AddDetail(details, UnifiedDetailAddedDetailType.Keyword, name, buff.GetDesc());
        }
        return details;
    }

    private static List<UnifiedDetailAddedDetail> BuildTagDetails(string[] tagIds)
    {
        List<UnifiedDetailAddedDetail> details = new List<UnifiedDetailAddedDetail>();
        if (tagIds == null)
            return details;

        for (int i = 0; i < tagIds.Length; i++)
        {
            string tagId = tagIds[i];
            if (string.IsNullOrEmpty(tagId) || !GameDataDatabase.TryGetTagData(tagId, out TagData tag))
                continue;

            AddDetail(details, UnifiedDetailAddedDetailType.Keyword, LocalizationKeys.GetTagName(tag), LocalizationKeys.GetTagDescription(tag));
        }
        return details;
    }

    private static void AddDetail(List<UnifiedDetailAddedDetail> details, UnifiedDetailAddedDetailType type, string title, string body, string enchantId = null, Sprite icon = null)
    {
        if (details == null || string.IsNullOrEmpty(title))
            return;

        details.Add(new UnifiedDetailAddedDetail
        {
            Type = type,
            StackCount = 1,
            Title = title,
            Body = body,
            EnchantId = enchantId,
            Icon = icon
        });
    }

    private static string BuildMaterialArrowEffectBody(MaterialModel material)
    {
        if (material == null)
            return string.Empty;

        List<string> lines = new List<string>();
        lines.Add(GetMaterialSinglePlayEffectText(material.material));
        AppendMaterialReadRuleLines(lines, material);

        StringBuilder builder = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
                builder.Append(TextConfig.LineBreak);
            builder.Append(i == 0 ? StripMaterialEffectPrefix(lines[i]) : lines[i]);
        }
        return builder.ToString();
    }

    private static string BuildMaterialModifierBody(MaterialModel material)
    {
        if (material == null || material.modifiers == null || material.modifiers.Count == 0)
            return string.Empty;

        StringBuilder builder = new StringBuilder();
        for (int i = 0; i < material.modifiers.Count; i++)
        {
            MaterialModifierModel modifier = material.modifiers[i];
            if (modifier == null)
                continue;

            string name = LocalizationKeys.GetModifierName(modifier);
            string description = LocalizationKeys.GetModifierDescription(modifier);
            if (builder.Length > 0)
                builder.Append(TextConfig != null ? TextConfig.ParagraphSeparator : "\n\n");
            builder.Append(FormatModifierTitle(name));
            builder.Append(TextConfig.LineBreak);
            builder.Append(!string.IsNullOrEmpty(description) ? description : name);
        }
        return builder.ToString();
    }

    private static void AppendMaterialReadRuleLines(List<string> lines, MaterialModel material)
    {
        if (material == null)
            return;

        AppendCanActAsLines(lines, material);

        int additionalReadCount = material.GetAdditionalArrowReadCount();
        if (additionalReadCount > 0)
            lines.Add(LocalizationSystem.GetText("material.read_rule.additional_read", "额外读取{0}次").Replace("{0}", additionalReadCount.ToString()));
        if (material.ShouldPackFollowingArrows())
            lines.Add(LocalizationSystem.GetText("material.read_rule.pack_following", "读取时会打包后续箭头"));
        if (material.IsLinkedArrowContainer())
            lines.Add(LocalizationSystem.GetText("material.read_rule.linked_container", "这是一个连锁/容器箭头"));
        if (material.ShouldRemoveSourceAfterArrowRead())
            lines.Add(LocalizationSystem.GetText("material.read_rule.remove_self", "读取后会移除自身"));

        ArrowReadAfterReadAction action = material.GetArrowAfterReadAction();
        if (action == ArrowReadAfterReadAction.ReturnNextTurn)
            lines.Add(LocalizationSystem.GetText("material.read_rule.return_next_turn", "读取后下回合返回"));
        else if (action == ArrowReadAfterReadAction.Consume)
            lines.Add(LocalizationSystem.GetText("material.read_rule.consume", "读取后消耗"));
        else if (action == ArrowReadAfterReadAction.SplitIntoHalfArrowsToDiscard)
            lines.Add(LocalizationSystem.GetText("material.read_rule.split_half_discard", "读取后消耗自身，并添加半箭头进入弃牌堆"));

        IReadOnlyList<MaterialModel> linkedCards = material.GetArrowLinkedCards();
        if (linkedCards != null && linkedCards.Count > 0)
            lines.Add(LocalizationSystem.GetText("material.read_rule.linked_count", "内部包含{0}张连锁箭头").Replace("{0}", linkedCards.Count.ToString()));

    }

    private static void AppendCanActAsLines(List<string> lines, MaterialModel material)
    {
        bool canFire = material.CanActAs(MaterialEnum.Fire);
        bool canWater = material.CanActAs(MaterialEnum.Water);
        bool canWind = material.CanActAs(MaterialEnum.Wind);
        bool canEarth = material.CanActAs(MaterialEnum.Earth);

        MaterialEnum displayMaterial = material.GetArrowDisplayMaterial();
        List<string> actsAs = new List<string>(4);
        if (canFire && !IsDisplayedNativeDirection(material, displayMaterial, MaterialEnum.Fire))
            actsAs.Add(GetMaterialDirectionToken(MaterialEnum.Fire));
        if (canWater && !IsDisplayedNativeDirection(material, displayMaterial, MaterialEnum.Water))
            actsAs.Add(GetMaterialDirectionToken(MaterialEnum.Water));
        if (canWind && !IsDisplayedNativeDirection(material, displayMaterial, MaterialEnum.Wind))
            actsAs.Add(GetMaterialDirectionToken(MaterialEnum.Wind));
        if (canEarth && !IsDisplayedNativeDirection(material, displayMaterial, MaterialEnum.Earth))
            actsAs.Add(GetMaterialDirectionToken(MaterialEnum.Earth));
        if (actsAs.Count > 0)
            lines.Add(LocalizationSystem.GetText("material.read_rule.can_act_as", "可视为{0}").Replace("{0}", string.Join(" / ", actsAs)));
    }

    private static bool IsDisplayedNativeDirection(MaterialModel material, MaterialEnum displayMaterial, MaterialEnum direction)
    {
        return displayMaterial == direction && (material.material == direction || material.alternateMaterial == direction);
    }

    private static string BuildEventOptionBody(EventOptionData option)
    {
        if (option == null)
            return string.Empty;

        StringBuilder builder = new StringBuilder();
        AppendParagraph(builder, EventDetailTextUtility.GetOptionEffectText(option));
        return builder.ToString();
    }

    private static string GetBonusRewardTitle(BonusRewardData rewardData)
    {
        if (rewardData == null)
            return string.Empty;

        switch (rewardData.rewardType)
        {
            case BonusRewardType.Gold:
                return LocalizationSystem.GetText("ui.reward_grid.reward.gold.name", "金币");
            case BonusRewardType.Heal:
                return LocalizationSystem.GetText("ui.reward_grid.reward.heal.name", "生命值");
            default:
                return !string.IsNullOrEmpty(rewardData.rewardName) ? LocalizationSystem.GetText(rewardData.rewardName, rewardData.rewardName) : TextConfig.FallbackBonusRewardNone;
        }
    }

    private static string BuildBonusRewardBody(BonusRewardData rewardData)
    {
        if (rewardData == null)
            return string.Empty;

        switch (rewardData.rewardType)
        {
            case BonusRewardType.Gold:
                return TextConfig.GetRewardGoldText(rewardData.amount);
            case BonusRewardType.Heal:
                return TextConfig.GetRewardHealText(rewardData.amount);
            default:
                return GetBonusRewardTitle(rewardData);
        }
    }

    private static string BuildTagBody(string[] tagIds)
    {
        if (tagIds == null || tagIds.Length == 0)
            return string.Empty;

        StringBuilder builder = new StringBuilder();
        for (int i = 0; i < tagIds.Length; i++)
        {
            string tagId = tagIds[i];
            if (string.IsNullOrEmpty(tagId) || !GameDataDatabase.TryGetTagData(tagId, out TagData tag))
                continue;

            string name = LocalizationKeys.GetTagName(tag);
            string description = LocalizationKeys.GetTagDescription(tag);
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(description))
                continue;

            if (builder.Length > 0)
                builder.Append(TextConfig != null ? TextConfig.ParagraphSeparator : "\n\n");
            builder.Append(FormatTagTitle(name));
            builder.Append(TextConfig.LineBreak);
            builder.Append(description);
        }
        return builder.ToString();
    }

    private static void AppendParagraph(StringBuilder builder, string paragraph)
    {
        if (string.IsNullOrEmpty(paragraph))
            return;

        if (builder.Length > 0)
            builder.Append(TextConfig.ParagraphSeparator);
        builder.Append(paragraph);
    }

    private static string FormatLabelValue(string label, string value, bool inline, string description)
    {
        if (inline)
            return FormatInlineLabelValue(label, value);

        if (string.IsNullOrEmpty(description))
            return FormatInlineLabelValue(label, value);

        StringBuilder builder = new StringBuilder();
        builder.Append(FormatInlineLabelValue(label, value));
        builder.Append(TextConfig != null ? TextConfig.LineBreak : "\n");
        builder.Append(description);
        return builder.ToString();
    }

    private static string FormatInlineLabelValue(string label, string value)
    {
        return FormatSectionTitle(label) + value;
    }

    private static string FormatSectionTitle(string title)
    {
        if (string.IsNullOrEmpty(title))
            return string.Empty;

        if (TextConfig != null)
            return TextConfig.FormatSectionLabel(title);

        return "<color=" + DefaultSectionColor + ">" + title + "：</color>";
    }

    private static string FormatModifierTitle(string title)
    {
        if (string.IsNullOrEmpty(title))
            return string.Empty;

        if (TextConfig != null)
            return TextConfig.FormatModifierLabel(title);

        return "<color=" + DefaultSectionColor + ">" + title + "：</color>";
    }

    private static string FormatTagTitle(string title)
    {
        if (string.IsNullOrEmpty(title))
            return string.Empty;

        if (TextConfig != null)
            return TextConfig.FormatTagLabel(title);

        return "<color=" + DefaultSectionColor + ">" + title + "：</color>";
    }

    private static string FormatArrowEffectTitle(string title)
    {
        if (string.IsNullOrEmpty(title))
            return string.Empty;

        if (TextConfig != null)
            return TextConfig.FormatArrowEffectLabel(title);

        return "<color=" + DefaultSectionColor + ">" + title + "：</color>";
    }

    private static string GetMaterialTitle(MaterialModel material, MaterialEnum displayMaterial)
    {
        string materialName = LocalizationKeys.GetMaterialName(displayMaterial);
        string fallbackTitle = TextConfig != null ? TextConfig.FallbackMaterialTitle : LocalizationSystem.GetText("ui.unified_detail.material.fallback_title", string.Empty);
        return string.IsNullOrEmpty(materialName) ? fallbackTitle : materialName + fallbackTitle;
    }

    private static string GetMaterialSinglePlayEffectText(MaterialEnum material)
    {
        return TextConfig != null ? TextConfig.GetMaterialSinglePlay(material) : GetMaterialSinglePlayFallback(material);
    }

    private static string StripMaterialEffectPrefix(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        int separatorIndex = text.IndexOf('：');
        if (separatorIndex < 0)
            separatorIndex = text.IndexOf(':');
        if (separatorIndex < 0 || separatorIndex >= text.Length - 1)
            return text;

        string prefix = text.Substring(0, separatorIndex);
        if (IsMaterialEffectPrefix(prefix))
            return text.Substring(separatorIndex + 1).TrimStart();
        return text;
    }

    private static bool IsMaterialEffectPrefix(string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return false;

        string directionPrefix = LocalizationSystem.GetText("ui.unified_detail.material.direction_prefix", string.Empty);
        string singlePlayPrefix = LocalizationSystem.GetText("ui.unified_detail.material.single_play_prefix", string.Empty);
        if (!string.IsNullOrEmpty(directionPrefix) && prefix.StartsWith(directionPrefix, StringComparison.Ordinal))
            return true;
        if (!string.IsNullOrEmpty(singlePlayPrefix) && prefix.StartsWith(singlePlayPrefix, StringComparison.Ordinal))
            return true;

        return prefix == LocalizationKeys.GetMaterialName(MaterialEnum.Fire)
            || prefix == LocalizationKeys.GetMaterialName(MaterialEnum.Water)
            || prefix == LocalizationKeys.GetMaterialName(MaterialEnum.Wind)
            || prefix == LocalizationKeys.GetMaterialName(MaterialEnum.Earth);
    }

    private static string GetMaterialSinglePlayFallback(MaterialEnum material)
    {
        switch (material)
        {
            case MaterialEnum.Fire:
                return LocalizationSystem.GetText("material.fire.single_play", string.Empty);
            case MaterialEnum.Water:
                return LocalizationSystem.GetText("material.water.single_play", string.Empty);
            case MaterialEnum.Wind:
                return LocalizationSystem.GetText("material.wind.single_play", string.Empty);
            case MaterialEnum.Earth:
                return LocalizationSystem.GetText("material.earth.single_play", string.Empty);
            case MaterialEnum.Wild:
                return LocalizationSystem.GetText("material.wild.single_play", string.Empty);
            default:
                return LocalizationSystem.GetText("material.none.single_play", string.Empty);
        }
    }

    private static string GetMaterialDirectionToken(MaterialEnum material)
    {
        switch (material)
        {
            case MaterialEnum.Fire: return "<fire>" + LocalizationKeys.GetMaterialName(MaterialEnum.Fire);
            case MaterialEnum.Water: return "<water>" + LocalizationKeys.GetMaterialName(MaterialEnum.Water);
            case MaterialEnum.Wind: return "<wind>" + LocalizationKeys.GetMaterialName(MaterialEnum.Wind);
            case MaterialEnum.Earth: return "<earth>" + LocalizationKeys.GetMaterialName(MaterialEnum.Earth);
            case MaterialEnum.Wild: return LocalizationKeys.GetMaterialName(MaterialEnum.Wild);
            default: return LocalizationKeys.GetMaterialName(MaterialEnum.None);
        }
    }

    private static Color GetMaterialAccentColor(MaterialModel material, MaterialEnum displayMaterial)
    {
        if (material != null && material.modifiers != null)
        {
            for (int i = 0; i < material.modifiers.Count; i++)
            {
                MaterialModifierModel modifier = material.modifiers[i];
                if (modifier != null && MaterialModifierDisplayDatabase.TryGetLineColor(modifier, out Color color))
                    return color;
            }
        }
        return MaterialCardView.GetMaterialColor(displayMaterial);
    }

    private static Sprite LoadMagicIcon(MagicModel magic)
    {
        if (magic == null || magic.Data == null || string.IsNullOrEmpty(magic.Data.iconName))
            return null;
        return Resources.Load<Sprite>("Images/Magics/" + magic.Data.iconName);
    }

    private static Sprite LoadEnemyIntentIcon(EnemyIntentData intent)
    {
        string displayType = intent != null ? intent.displayType : null;
        if (!string.IsNullOrEmpty(displayType))
        {
            Sprite sprite = Resources.Load<Sprite>("Images/Intent/" + displayType);
            if (sprite != null)
                return sprite;
        }
        return null;
    }

    /// <summary>事件选项图标：数据里只写图片名，这里统一拼 Resources 路径（缺图或留空时返回 null，详情面板不显示图标）。</summary>
    private static Sprite LoadEventOptionIcon(EventOptionData option)
    {
        if (option == null || string.IsNullOrEmpty(option.iconName))
            return null;
        return Resources.Load<Sprite>("Images/Events/" + option.iconName);
    }

    private static Sprite LoadRewardIcon(BonusRewardData rewardData)
    {
        if (rewardData == null || string.IsNullOrEmpty(rewardData.texturePath))
            return null;
        return Resources.Load<Sprite>(rewardData.texturePath);
    }

    private static Color GetRewardAccentColor(BonusRewardData rewardData)
    {
        if (rewardData == null)
            return Color.white;
        switch (rewardData.rewardType)
        {
            case BonusRewardType.Gold: return new Color(1f, 0.88f, 0.22f, 1f);
            case BonusRewardType.Heal: return new Color(0.2f, 1f, 0.78f, 1f);
            default: return Color.white;
        }
    }
}

public static class EventDetailTextUtility
{
    public static string GetOptionEffectText(EventOptionData option)
    {
        string effect = GetOptionEffectBodyText(option);
        return LocalizationSystem.GetText("ui.unified_detail.event.effect_prefix", "效果：") + effect;
    }

    private static string GetOptionEffectBodyText(EventOptionData option)
    {
        if (option != null && option.effects != null && option.effects.Length > 0)
        {
            StringBuilder builder = new StringBuilder();
            string separator = LocalizationSystem.GetText("ui.event.effect.separator", "；");
            for (int i = 0; i < option.effects.Length; i++)
            {
                string effectText = GetEffectDataText(option.effects[i], option);
                if (string.IsNullOrEmpty(effectText))
                    continue;
                if (builder.Length > 0)
                    builder.Append(separator);
                builder.Append(effectText);
            }
            return builder.Length > 0 ? builder.ToString() : GetNoDirectEffectText();
        }

        return GetLegacyResultEffectText(option);
    }

    private static string GetLegacyResultEffectText(EventOptionData option)
    {
        if (option == null)
            return GetNoDirectEffectText();

        if (option.resultId == 1)
            return FormatText("ui.event.effect.heal_amount", "恢复{0}点生命", "10");
        if (option.resultId == 2)
            return LocalizationSystem.GetText("ui.event.effect.increase_draw_count_per_turn", "每回合抽牌数+1");
        if (option.resultId == 100)
            return FormatText("ui.event.effect.remove_material_choice", "选择并删除{0}张箭头", GetChoiceCountText(option));
        if (option.resultId >= 101 && option.resultId <= 104)
            return FormatText("ui.event.effect.gain_material_count", "获得{0}张箭头", "1");
        if (option.resultId == 201)
            return FormatText("ui.event.effect.apply_material_modifier", "选择{0}张手牌箭头，添加{1}", GetChoiceCountText(option), GetModifierNameText("kindling"));
        if (option.resultId == 202)
            return FormatText("ui.event.effect.apply_material_modifier", "选择{0}张手牌箭头，添加{1}", GetChoiceCountText(option), GetModifierNameText("flow"));
        if (option.resultId == 203)
            return FormatText("ui.event.effect.apply_material_modifier", "选择{0}张手牌箭头，添加{1}", GetChoiceCountText(option), GetModifierNameText("liquefy"));
        if (option.resultId == 300)
            return FormatText("ui.event.effect.heal_percent_max", "恢复{0}%最大生命", "30");
        if (option.resultId == 301)
            return LocalizationSystem.GetText("rest.option.study.effect", "从2个强化中选择1个，附魔到一个道具上");
        if (option.resultId == 302)
            return LocalizationSystem.GetText("rest.option.arrow_modifier.effect", "从2个强化中选择1个，附魔到一个箭头上");

        return GetNoDirectEffectText();
    }

    private static string GetEffectDataText(EventEffectData effect, EventOptionData option)
    {
        if (effect == null)
            return string.Empty;

        switch (effect.rewardType)
        {
            case EventRewardType.Heal:
                return FormatText("ui.event.effect.heal_amount", "恢复{0}点生命", GetEffectAmountText(effect, 10));
            case EventRewardType.LoseHealth:
                string loseText = FormatText("ui.event.effect.lose_health_amount", "失去{0}点生命", GetEffectAmountText(effect, 1));
                if (effect.escalatePerUse > 0)
                    loseText += FormatText("ui.event.effect.escalate_per_use_suffix", "（每次重复+{0}）", effect.escalatePerUse.ToString());
                return loseText;
            case EventRewardType.GainGold:
                return FormatText("ui.event.effect.gain_gold", "获得{0}金币", GetEffectAmountText(effect, 1));
            case EventRewardType.GainMagic:
                return LocalizationSystem.GetText("ui.event.effect.gain_magic", "选择并获得1件道具");
            case EventRewardType.GainMagicModifier:
                if (!string.IsNullOrEmpty(effect.modifierId))
                    return FormatText("ui.event.effect.gain_magic_modifier_specified", "选择1件道具获得【{0}】", GetMagicModifierNameText(effect.modifierId));
                return LocalizationSystem.GetText("ui.event.effect.gain_magic_modifier", "选择并获得1次道具强化");
            case EventRewardType.IncreaseMaxHealth:
                return FormatText("ui.event.effect.increase_max_health", "生命上限+{0}", GetEffectAmountText(effect, 5));
            case EventRewardType.GainMaterial:
                if (!string.IsNullOrEmpty(effect.modifierId))
                    return FormatText("ui.event.effect.gain_material_with_modifier", "获得{0}张{1}，并使其获得【{2}】", GetEffectCountText(effect, 1), GetMaterialArrowText(effect.material), GetModifierNameText(effect.modifierId));
                return FormatText("ui.event.effect.gain_material_direction", "获得{0}张{1}", GetEffectCountText(effect, 1), GetMaterialArrowText(effect.material));
            case EventRewardType.GainRandomMaterial:
                return FormatText("ui.event.effect.gain_random_material", "获得{0}张随机箭头", GetEffectCountText(effect, 1));
            case EventRewardType.GainSameRandomMaterials:
                return FormatText("ui.event.effect.gain_same_random_materials", "获得{0}张相同的随机箭头", GetEffectCountText(effect, 2));
            case EventRewardType.IncreaseDrawCount:
                return FormatText("ui.event.effect.increase_draw_count", "每回合抽牌数+{0}", GetEffectAmountText(effect, 1));
            case EventRewardType.RemoveMaterial:
                return FormatText("ui.event.effect.remove_material_choice", "选择并删除{0}张箭头", GetEffectChoiceCountText(effect, option, 1));
            case EventRewardType.GainNextBattleStartShield:
                return FormatText("ui.event.effect.gain_next_battle_start_shield", "下一场战斗开始时获得{0}点护盾", GetEffectAmountText(effect, 3));
            case EventRewardType.GainMaterialModifier:
                return FormatText("ui.event.effect.gain_material_modifier_to_choice", "选择{0}张箭头获得【{1}】", GetEffectChoiceCountText(effect, option, 1), GetModifierNameText(effect.modifierId));
            case EventRewardType.SpendAllGold:
                return LocalizationSystem.GetText("ui.event.effect.spend_all_gold", "花光所有金币");
            case EventRewardType.RandomizeDeckBasicMaterials:
                return LocalizationSystem.GetText("ui.event.effect.randomize_deck_basic_materials", "将牌库中的基础箭头随机重置（保留附魔）");
            case EventRewardType.GainRandomSyntaxMaterial:
                return FormatText("ui.event.effect.gain_random_syntax_material", "获得{0}张随机语法箭头", GetEffectCountText(effect, 1));
            case EventRewardType.IncreasePlayLimit:
                return FormatText("ui.event.effect.increase_play_limit", "每回合出牌数+{0}", GetEffectAmountText(effect, 1));
            case EventRewardType.DecreaseMaxHealth:
                return FormatText("ui.event.effect.decrease_max_health", "生命上限-{0}", GetEffectAmountText(effect, 1));
            case EventRewardType.LoseGold:
                return FormatText("ui.event.effect.lose_gold", "失去{0}金币", GetEffectAmountText(effect, 1));
            case EventRewardType.ApplyMaterialModifierToDeck:
                return GetDeckModifierEffectText(effect);
            case EventRewardType.RandomizeRandomMaterials:
                return FormatText("ui.event.effect.randomize_random_materials", "随机选择并变化{0}张箭头", GetEffectCountText(effect, 1));
            case EventRewardType.GainMagicById:
                return FormatText("ui.event.effect.gain_magic_by_id", "获得道具：{0}", GetMagicNamesText(effect));
            default:
                return string.Empty;
        }
    }

    private static string GetDeckModifierEffectText(EventEffectData effect)
    {
        string modifierName = GetModifierNameText(effect != null ? effect.modifierId : null);
        if (effect != null && effect.percent > 0)
            return FormatText("ui.event.effect.deck_arrows_modifier_percent", "使牌组中随机{0}%的箭头获得【{1}】", Mathf.Clamp(effect.percent, 1, 100).ToString(), modifierName);
        if (effect != null && effect.count > 0)
            return FormatText("ui.event.effect.deck_arrows_modifier_count", "使牌组中随机{0}张箭头获得【{1}】", effect.count.ToString(), modifierName);
        return FormatText("ui.event.effect.deck_arrows_modifier_all", "使牌组中所有箭头获得【{0}】", modifierName);
    }

    /// <summary>GainMaterial 的箭头描述：未指定 material 时按随机方向显示。</summary>
    private static string GetMaterialArrowText(MaterialEnum material)
    {
        if (material == MaterialEnum.None)
            return LocalizationSystem.GetText("ui.event.effect.random_direction_material", "随机方向箭头");

        return FormatText("ui.event.effect.material_arrow_name", "{0}箭头", LocalizationKeys.GetMaterialName(material));
    }

    private static string GetMagicModifierNameText(string modifierId)
    {
        if (string.IsNullOrEmpty(modifierId))
            return LocalizationSystem.GetText("ui.event.effect.gain_magic_modifier", "选择并获得1次道具强化");
        return LocalizationSystem.GetText("magic_modifier." + modifierId + ".name", modifierId);
    }

    /// <summary>GainMagicById 的道具名列表，用于事件选项 tooltip。</summary>
    private static string GetMagicNamesText(EventEffectData effect)
    {
        if (effect == null || effect.magicIds == null || effect.magicIds.Length == 0)
            return GetNoDirectEffectText();

        StringBuilder builder = new StringBuilder();
        for (int i = 0; i < effect.magicIds.Length; i++)
        {
            if (!GameDataDatabase.TryGetMagicData(effect.magicIds[i], out MagicData magicData) || magicData == null)
                continue;

            if (builder.Length > 0)
                builder.Append(LocalizationSystem.GetText("ui.event.effect.separator", "；"));
            builder.Append(LocalizationSystem.GetText(magicData.nameKey, magicData.id));
        }

        return builder.Length > 0 ? builder.ToString() : GetNoDirectEffectText();
    }

    private static string GetModifierNameText(string modifierId)
    {
        if (string.IsNullOrEmpty(modifierId))
            return LocalizationSystem.GetText("ui.event.effect.arrow_modifier", "箭头附魔");
        return LocalizationSystem.GetText("modifier." + modifierId + ".name", modifierId);
    }

    private static string GetNoDirectEffectText()
    {
        return LocalizationSystem.GetText("ui.event.effect.none", "无直接效果");
    }

    private static string FormatText(string key, string fallback, params object[] args)
    {
        return string.Format(LocalizationSystem.GetText(key, fallback), args);
    }

    private static string GetEffectAmountText(EventEffectData effect, int fallback)
    {
        int amount = effect != null && effect.amount > 0 ? effect.amount : fallback;
        return amount.ToString();
    }

    private static string GetEffectCountText(EventEffectData effect, int fallback)
    {
        int count = effect != null && effect.count > 0 ? effect.count : fallback;
        return count.ToString();
    }

    private static string GetEffectChoiceCountText(EventEffectData effect, EventOptionData option, int fallback)
    {
        int count = effect != null && effect.choiceCount > 0 ? effect.choiceCount : option != null && option.choiceCount > 0 ? option.choiceCount : fallback;
        return count.ToString();
    }

    private static string GetChoiceCountText(EventOptionData option)
    {
        return option != null && option.choiceCount > 0 ? option.choiceCount.ToString() : "1";
    }
}
