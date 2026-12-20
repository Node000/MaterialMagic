public class TutorialDummyLEnemyModel : EnemyModel
{
    public static EnemyData FocusVariant(EnemyData template, bool left)
    {
        var data = template.CopyForEncounter();
        data.maxHealth = left ? 6 : 8;
        var defense = new EnemyIntentLoopData { groupId = 1, onlyOnce = true };
        var attack = new EnemyIntentLoopData { groupId = 2 };
        data.phases = new[] { new EnemyPhaseData {
            intentGroups = template.phases[0].intentGroups,
            intentLoop = left ? new[] { defense, attack } : new[] { attack }
        } };
        return data;
    }

    public TutorialDummyLEnemyModel(EnemyData data) : base(data)
    {
    }
}
