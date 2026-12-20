using System;
using System.Collections.Generic;
using UnityEngine;

public interface IDataRecord
{
    string Id { get; }
}

public interface INumericDataRecord
{
    int NumericId { get; }
}

[Serializable]
public class DataTable<T>
{
    public List<T> items = new List<T>();
}

public static class GameDataReader
{
    private const string DataRoot = "Data/";
    private static readonly Dictionary<string, TextAsset> TextAssetCache = new Dictionary<string, TextAsset>();

    public static DataTable<T> LoadTable<T>(string tablePath)
    {
        if (typeof(T) == typeof(MaterialModifierData) && tablePath == "MaterialModifierData")
        {
            IReadOnlyList<MaterialModifierData> definitions = MaterialModifierDatabase.RuntimeData;
            DataTable<T> materialModifierTable = new DataTable<T>();
            for (int i = 0; i < definitions.Count; i++)
                materialModifierTable.items.Add((T)(object)definitions[i]);
            return materialModifierTable;
        }

        TextAsset asset = LoadTextAsset(DataRoot + tablePath);
        if (asset == null)
            return new DataTable<T>();

        DataTable<T> table = JsonUtility.FromJson<DataTable<T>>(asset.text);
        return table ?? new DataTable<T>();
    }

    public static Dictionary<string, T> LoadDictionary<T>(string tablePath) where T : IDataRecord
    {
        DataTable<T> table = LoadTable<T>(tablePath);
        Dictionary<string, T> dictionary = new Dictionary<string, T>(table.items.Count);

        for (int i = 0; i < table.items.Count; i++)
        {
            T item = table.items[i];
            if (item == null || string.IsNullOrEmpty(item.Id))
                continue;

            dictionary[item.Id] = item;
        }

        return dictionary;
    }

    public static Dictionary<int, T> LoadNumericDictionary<T>(string tablePath) where T : INumericDataRecord
    {
        DataTable<T> table = LoadTable<T>(tablePath);
        Dictionary<int, T> dictionary = new Dictionary<int, T>(table.items.Count);

        for (int i = 0; i < table.items.Count; i++)
        {
            T item = table.items[i];
            AddNumericItem(dictionary, item);
        }

        return dictionary;
    }

    public static Dictionary<int, T> LoadSignedNumericDictionary<T>(string tablePath) where T : INumericDataRecord
    {
        DataTable<T> table = LoadTable<T>(tablePath);
        Dictionary<int, T> dictionary = new Dictionary<int, T>(table.items.Count);

        for (int i = 0; i < table.items.Count; i++)
        {
            T item = table.items[i];
            if (item != null && item.NumericId != 0)
                dictionary[item.NumericId] = item;
        }

        return dictionary;
    }

    public static Dictionary<int, T> LoadNumericDictionary<T>(string tablePath, string folderPath) where T : INumericDataRecord
    {
        Dictionary<int, T> dictionary = LoadNumericDictionary<T>(tablePath);
        TextAsset[] assets = Resources.LoadAll<TextAsset>(DataRoot + folderPath);
        for (int i = 0; i < assets.Length; i++)
        {
            TextAsset asset = assets[i];
            if (asset == null)
                continue;

            if (!LooksLikeJsonObject(asset.text))
                continue;

            T item = JsonUtility.FromJson<T>(asset.text);
            AddNumericItem(dictionary, item);
        }

        return dictionary;
    }

    private static bool LooksLikeJsonObject(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
                return text[i] == '{';
        }

        return false;
    }

    private static void AddNumericItem<T>(Dictionary<int, T> dictionary, T item) where T : INumericDataRecord
    {
        if (item == null || item.NumericId <= 0)
            return;

        dictionary[item.NumericId] = item;
    }

    public static TextAsset LoadTextAsset(string path)
    {
        if (TextAssetCache.TryGetValue(path, out TextAsset cachedAsset))
            return cachedAsset;

        TextAsset asset = Resources.Load<TextAsset>(path);
        TextAssetCache[path] = asset;
        return asset;
    }

    public static void ClearCache()
    {
        TextAssetCache.Clear();
    }
}

public static class GameDataDatabase
{
    private static IRuleContentProvider Content => RuleContentProviderHost.IsCapturing ? null : RuleExecutionScope.Current?.Content;
    private static Dictionary<int, RelicData> relicData;
    private static Dictionary<string, RelicPoolData> relicPoolData;
    public static IReadOnlyDictionary<int, RelicData> RelicData => Content != null ? Content.Numeric<RelicData>() : (relicData ??= GameDataReader.LoadNumericDictionary<RelicData>("RelicData"));
    public static IReadOnlyDictionary<string, RelicPoolData> RelicPoolData => Content != null ? Content.Named<RelicPoolData>() : (relicPoolData ??= GameDataReader.LoadDictionary<RelicPoolData>("RelicPoolData"));
    public static bool TryGetRelicData(int id, out RelicData data) => RelicData.TryGetValue(id, out data);

    private static Dictionary<int, MagicData> magicData;
    private static Dictionary<MagicRarity, MagicRarityData> magicRarityData;
    private static Dictionary<int, EnemyData> enemyData;
    private static Dictionary<int, EventData> eventData;
    private static Dictionary<int, LevelData> levelData;
    private static Dictionary<int, RewardPoolData> rewardPoolData;
    private static Dictionary<int, BonusLevelData> bonusLevelData;
    private static Dictionary<int, ChapterData> chapterData;
    private static Dictionary<int, MapGenConfigData> mapGenConfigData;
    private static Dictionary<int, EconomyConfigData> economyConfigData;
    private static Dictionary<int, ShopProductPoolData> shopProductPoolData;
    private static Dictionary<int, AscensionData> ascensionData;
    private static Dictionary<string, DifficultyUpgradeData> difficultyUpgradeData;
    private static Dictionary<string, TagData> tagData;
    private static Dictionary<string, MagicModifierData> magicModifierData;
    private static Dictionary<string, PlayerStartConfigData> playerStartConfigData;

    public static IReadOnlyDictionary<int, MagicData> MagicData => Content != null ? Content.Numeric<MagicData>() : (magicData ??= GameDataReader.LoadNumericDictionary<MagicData>("MagicData"));
    public static IReadOnlyDictionary<MagicRarity, MagicRarityData> MagicRarityData => Content != null ? Content.Rarities : (magicRarityData ??= LoadMagicRarityData());
    public static IReadOnlyDictionary<int, EnemyData> EnemyData => Content != null ? Content.Numeric<EnemyData>() : (enemyData ??= LoadEnemyData());
    public static IReadOnlyDictionary<int, EventData> EventData => Content != null ? Content.Numeric<EventData>() : (eventData ??= GameDataReader.LoadNumericDictionary<EventData>("EventData"));
    public static IReadOnlyDictionary<int, LevelData> LevelData => Content != null ? Content.Numeric<LevelData>() : (levelData ??= GameDataReader.LoadNumericDictionary<LevelData>("LevelData"));
    public static IReadOnlyDictionary<int, RewardPoolData> RewardPoolData => Content != null ? Content.Numeric<RewardPoolData>() : (rewardPoolData ??= GameDataReader.LoadNumericDictionary<RewardPoolData>("RewardPoolData"));
    public static IReadOnlyDictionary<int, BonusLevelData> BonusLevelData => Content != null ? Content.Numeric<BonusLevelData>() : (bonusLevelData ??= GameDataReader.LoadNumericDictionary<BonusLevelData>("BonusLevelData"));
    public static IReadOnlyDictionary<int, ChapterData> ChapterData => Content != null ? Content.Numeric<ChapterData>() : (chapterData ??= GameDataReader.LoadNumericDictionary<ChapterData>("ChapterData"));
    public static IReadOnlyDictionary<int, MapGenConfigData> MapGenConfigData => Content != null ? Content.Numeric<MapGenConfigData>() : (mapGenConfigData ??= GameDataReader.LoadNumericDictionary<MapGenConfigData>("MapGenConfig"));
    public static IReadOnlyDictionary<int, EconomyConfigData> EconomyConfigData => Content != null ? Content.Numeric<EconomyConfigData>() : (economyConfigData ??= GameDataReader.LoadNumericDictionary<EconomyConfigData>("EconomyConfig"));
    public static IReadOnlyDictionary<int, ShopProductPoolData> ShopProductPoolData => Content != null ? Content.Numeric<ShopProductPoolData>() : (shopProductPoolData ??= GameDataReader.LoadNumericDictionary<ShopProductPoolData>("ShopProductPoolData"));
    public static IReadOnlyDictionary<int, AscensionData> AscensionData => Content != null ? Content.Numeric<AscensionData>() : (ascensionData ??= GameDataReader.LoadSignedNumericDictionary<AscensionData>("AscensionData"));
    public static IReadOnlyDictionary<string, DifficultyUpgradeData> DifficultyUpgradeData => Content != null ? Content.Named<DifficultyUpgradeData>() : (difficultyUpgradeData ??= GameDataReader.LoadDictionary<DifficultyUpgradeData>("DifficultyUpgradeData"));
    public static IReadOnlyDictionary<string, TagData> TagData => Content != null ? Content.Named<TagData>() : (tagData ??= GameDataReader.LoadDictionary<TagData>("TagData"));
    public static IReadOnlyDictionary<string, MagicModifierData> MagicModifierData => Content != null ? Content.Named<MagicModifierData>() : (magicModifierData ??= GameDataReader.LoadDictionary<MagicModifierData>("MagicModifierData"));
    public static IReadOnlyDictionary<string, PlayerStartConfigData> PlayerStartConfigData => Content != null ? Content.Named<PlayerStartConfigData>() : (playerStartConfigData ??= GameDataReader.LoadDictionary<PlayerStartConfigData>("StartConfig"));

    private static Dictionary<int, EnemyData> LoadEnemyData()
    {
        Dictionary<int, EnemyData> dictionary = GameDataReader.LoadNumericDictionary<EnemyData>("EnemyData", "Enemies");
        GameContentDatabase database = GameContentDatabase.Load();
        if (database == null)
            return dictionary;

        Dictionary<int, EnemyData> contentData = database.CreateEnemyDataDictionary();
        foreach (KeyValuePair<int, EnemyData> pair in contentData)
        {
            // Keep the authored dummy graphics and use the tutorial encounter rules from Enemy_1001.json.
            if (pair.Key == RunMapGenerationRules.TutorialBattleLevelId && dictionary.TryGetValue(pair.Key, out var lesson))
            {
                var dummy = pair.Value.CopyForEncounter();
                dummy.maxHealth = lesson.maxHealth;
                dummy.initialBuffs = lesson.initialBuffs;
                dummy.phases = lesson.phases;
                dictionary[pair.Key] = dummy;
            }
            else dictionary[pair.Key] = pair.Value;
        }

        return dictionary;
    }

    private static Dictionary<MagicRarity, MagicRarityData> LoadMagicRarityData()
    {
        DataTable<MagicRarityData> table = GameDataReader.LoadTable<MagicRarityData>("MagicRarityData");
        Dictionary<MagicRarity, MagicRarityData> dictionary = new Dictionary<MagicRarity, MagicRarityData>(table.items.Count);
        for (int i = 0; i < table.items.Count; i++)
        {
            MagicRarityData item = table.items[i];
            if (item != null)
                dictionary[item.rarity] = item;
        }
        return dictionary;
    }

    public static bool TryGetMagicData(int id, out MagicData data)
    {
        return MagicData.TryGetValue(id, out data);
    }

    public static bool TryGetMagicRarityData(MagicRarity rarity, out MagicRarityData data)
    {
        return MagicRarityData.TryGetValue(rarity, out data);
    }

    public static bool TryGetEnemyData(int id, out EnemyData data)
    {
        return EnemyData.TryGetValue(id, out data);
    }

    public static bool TryGetEventData(int id, out EventData data)
    {
        return EventData.TryGetValue(id, out data);
    }

    public static bool TryGetLevelData(int id, out LevelData data)
    {
        return LevelData.TryGetValue(id, out data);
    }

    public static bool TryGetRewardPoolData(int id, out RewardPoolData data)
    {
        return RewardPoolData.TryGetValue(id, out data);
    }

    public static bool TryGetBonusLevelData(int id, out BonusLevelData data)
    {
        return BonusLevelData.TryGetValue(id, out data);
    }

    public static bool TryGetChapterData(int id, out ChapterData data)
    {
        return ChapterData.TryGetValue(id, out data);
    }

    public static bool TryGetMapGenConfigData(int id, out MapGenConfigData data)
    {
        return MapGenConfigData.TryGetValue(id, out data);
    }

    public static bool TryGetEconomyConfigData(int id, out EconomyConfigData data)
    {
        return EconomyConfigData.TryGetValue(id, out data);
    }

    public static bool TryGetShopProductPoolData(int id, out ShopProductPoolData data)
    {
        return ShopProductPoolData.TryGetValue(id, out data);
    }

    public static bool TryGetAscensionData(int id, out AscensionData data)
    {
        return AscensionData.TryGetValue(id, out data);
    }

    public static bool TryGetDifficultyUpgradeData(string id, out DifficultyUpgradeData data)
    {
        return DifficultyUpgradeData.TryGetValue(id, out data);
    }

    public static EconomyConfigData GetDefaultEconomyConfig()
    {
        if (TryGetEconomyConfigData(1, out EconomyConfigData data))
            return data;

        foreach (EconomyConfigData value in EconomyConfigData.Values)
        {
            if (value != null)
                return value;
        }
        return null;
    }

    public static bool TryGetTagData(string id, out TagData data)
    {
        return TagData.TryGetValue(id, out data);
    }

    public static bool TryGetMagicModifierData(string id, out MagicModifierData data)
    {
        return MagicModifierData.TryGetValue(id, out data);
    }

    public static bool TryGetPlayerStartConfigData(string id, out PlayerStartConfigData data)
    {
        return PlayerStartConfigData.TryGetValue(id, out data);
    }

    public static void ClearCache()
    {
        relicData = null;
        relicPoolData = null;
        magicData = null;
        magicRarityData = null;
        enemyData = null;
        eventData = null;
        levelData = null;
        rewardPoolData = null;
        bonusLevelData = null;
        chapterData = null;
        mapGenConfigData = null;
        economyConfigData = null;
        shopProductPoolData = null;
        ascensionData = null;
        difficultyUpgradeData = null;
        tagData = null;
        magicModifierData = null;
        playerStartConfigData = null;
        GameDataReader.ClearCache();
    }
}
