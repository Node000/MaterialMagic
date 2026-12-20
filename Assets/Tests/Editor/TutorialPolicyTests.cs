using System.Collections.Generic;
using NUnit.Framework;

public sealed class TutorialPolicyTests
{
    [Test]
    public void FirstBattleAllowsEditingButRequiresBothArrowsBeforeStrike()
    {
        var policy = new TutorialPolicy();
        policy.Initialize(true);
        policy.BeginBattle();
        var up = new MaterialModel("up", MaterialEnum.Fire);
        var zone = new List<MaterialModel>();
        foreach (var step in new[] { TutorialStep.BattleInfo, TutorialStep.BattleEnemyInfo,
            TutorialStep.BattleArrowBase, TutorialStep.BattleMagicBook })
        {
            Assert.That(policy.State.CurrentStep, Is.EqualTo(step));
            Assert.That(policy.CanMoveCardToPlay(up, zone), Is.False);
            Assert.That(policy.CanReorderCards, Is.False);
            Assert.That(policy.CanMovePlayCardToHand(up), Is.False);
            Assert.That(policy.Continue(), Is.True);
        }
        Assert.That(policy.CanMoveCardToPlay(up, zone), Is.True);
        zone.Add(up);
        policy.Played(1);
        Assert.That(policy.CanEndTurn(zone), Is.False);
        Assert.That(policy.CanMovePlayCardToHand(up), Is.True);
        zone.Add(new MaterialModel("up2", MaterialEnum.Fire));
        policy.Played(2);
        Assert.That(policy.CanEndTurn(zone), Is.True);
        Assert.That(policy.AllowsRefresh, Is.False);
        Assert.That(policy.CanReorderCards, Is.True);
        zone.Remove(up);
        policy.Withdrawn();
        Assert.That(policy.AllowsEndTurn, Is.False);
        Assert.That(policy.CanMoveCardToPlay(up, zone), Is.True);
        policy.EndBattle();
        Assert.That(policy.CanMovePlayCardToHand(up), Is.True);
        Assert.That(policy.CanReorderCards, Is.True);
        Assert.That(policy.AllowsUndo, Is.False);
        policy.Initialize(false);
        Assert.That(policy.CanMovePlayCardToHand(up), Is.True);
    }

    [TestCase(TutorialStep.RefreshCards, TutorialStep.BattleRefresh, 2)]
    [TestCase(TutorialStep.EventCards, TutorialStep.EventRefresh, 2)]
    [TestCase(TutorialStep.EventLeft, TutorialStep.EventSubmit, 1)]
    public void EditingPendingActionRequiresRefilling(TutorialStep start, TutorialStep action, int count)
    {
        var policy = new TutorialPolicy();
        policy.Initialize(true);
        policy.Show(start, false);
        policy.Played(count);
        Assert.That(policy.State.CurrentStep, Is.EqualTo(action));
        Assert.That(policy.CanReorderCards, Is.True);
        policy.Withdrawn();
        Assert.That(policy.State.CurrentStep, Is.EqualTo(start));
        Assert.That(policy.AllowsRefresh || policy.AllowsEndTurn, Is.False);
        policy.Played(count);
        Assert.That(policy.State.CurrentStep, Is.EqualTo(action));
    }

    [Test]
    public void FocusBattleAndEventRequireDifferentRedraws()
    {
        var policy = new TutorialPolicy();
        policy.Initialize(true);
        var right = new EnemyModel(new EnemyData { maxHealth = 8 });
        var player = new PlayerStatus(50, 0, PlayerStateServices.Simulation, new RunDifficultySaveData(),
            content: new RuleContentSnapshot().Freeze(), profilePolicy: RuleProfilePolicy.AllUnlocked);
        policy.BeginBattle(true, right);
        policy.TryApplyFixedTurnHand(player);
        Assert.That(policy.CanToggleFocus(new EnemyModel(new EnemyData { maxHealth = 6 })), Is.False);
        Assert.That(policy.CanToggleFocus(right), Is.True);
        policy.FocusChanged(right);
        Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.FocusPlay));
        policy.TryApplyFixedTurnHand(player);
        Assert.That(player.Hand.Count, Is.EqualTo(2));
        Assert.That(player.Hand.TrueForAll(c => c.material == MaterialEnum.Earth), Is.True);
        var redraw = new List<MaterialEnum>();
        Assert.That(policy.AllowsRefresh, Is.False);
        policy.Played(2);
        Assert.That(policy.TryGetForcedRefreshMaterialsForPlayZone(2, redraw), Is.True);
        Assert.That(redraw, Is.EqualTo(new[] { MaterialEnum.Fire, MaterialEnum.Fire }));
        policy.OnRefreshCompleted();
        Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.FinishCards));
        policy.EndBattle();
        policy.OnEventOptionsShown();
        policy.Continue();
        policy.Played(2);
        Assert.That(policy.TryGetForcedRefreshMaterialsForPlayZone(2, redraw), Is.True);
        Assert.That(redraw, Is.EqualTo(new[] { MaterialEnum.Wind, MaterialEnum.Wind }));
        policy.OnRefreshCompleted();
        policy.Played(1);
        Assert.That(policy.CanMoveCardToPlay(new MaterialModel("left", MaterialEnum.Wind), null), Is.False);
        policy.OnEventOptionResolved();
        Assert.That(policy.State.EventTutorialShown, Is.True);
    }

    [Test]
    public void ReturningToMapOnlyPromptsForDirection()
    {
        var policy = new TutorialPolicy();
        policy.Initialize(true);
        policy.OnLevelSelectShown(0);
        policy.OnLevelSelectShown(0);
        Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.MapPanel));
        policy.Continue();
        policy.OnLevelSelectShown(0);
        Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.MapMovement));
        for (int i = 1; i <= 4; i++)
        {
            policy.Hide();
            policy.OnLevelSelectShown(i);
            Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.MapAdvance));
            Assert.That(policy.State.IsMapDirectionStep, Is.True);
            Assert.That(policy.State.WaitingForContinue, Is.False);
        }
    }

    [Test]
    public void ReadingPagesAcceptImmediateClicksAndDelayedDrawCannotRewindThem()
    {
        var policy = new TutorialPolicy();
        policy.Initialize(true);
        policy.OnLevelSelectShown(0);
        Assert.That(policy.Continue(), Is.True);
        Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.MapMovement));
        Assert.That(policy.Continue(), Is.False);
        policy.BeginBattle();
        policy.Continue();
        policy.Continue();
        policy.Continue();
        var player = new PlayerStatus(50, 0, PlayerStateServices.Simulation, new RunDifficultySaveData(),
            content: new RuleContentSnapshot().Freeze(), profilePolicy: RuleProfilePolicy.AllUnlocked);
        policy.TryApplyFixedTurnHand(player);
        Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.BattleMagicBook));
        Assert.That(policy.Continue(), Is.True);
        Assert.That(policy.Continue(), Is.False);
    }

    [Test] public void ParagraphsGateActions_WithoutOwningNextStepRules()
    {
        var policy = new TutorialPolicy();
        policy.Initialize(true);
        policy.BeginBattle();
        policy.Show(TutorialStep.BattleRefresh, false);
        policy.ConfigureParagraphCount(3);
        Assert.That(policy.AllowsRefresh, Is.False);
        policy.Continue();
        Assert.That(policy.State.ParagraphIndex, Is.EqualTo(1));
        policy.Continue();
        Assert.That(policy.State.CurrentStep, Is.EqualTo(TutorialStep.BattleRefresh));
        Assert.That(policy.AllowsRefresh, Is.True);
        Assert.That(policy.Continue(), Is.False);
    }

}
