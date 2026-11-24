using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class LearnedBot : IBot, IStateObservingBot
{
    private readonly LearnedPolicy policy;
    private readonly SeededGameRandom exploration;
    private readonly LearnedBattlePlanner battlePlanner;
    private readonly double temperature, uniformMix, epsilonGreedy, attackKoBonus;
    private GameState observed;
    private int observer;

    public string DisplayName => exploration == null ? "Learned" : "LearnedTrain";
    internal double? LastBehaviorLogProbability { get; private set; }
    internal int LastBehaviorGreedyIndex { get; private set; }
    internal bool LastAttackRankChanged { get; private set; }
    internal bool LastBattlePlanChanged { get; private set; }
    internal object Describe() => SimulationJson.Object("bot", DisplayName, "policySha256", policy.Sha256,
        "uniformExploration", exploration == null || epsilonGreedy > 0 ? (double?)null : uniformMix,
        "explorationTemperature", exploration == null || epsilonGreedy > 0 ? (double?)null : temperature,
        "epsilonGreedyExploration", exploration != null && epsilonGreedy > 0 ? (double?)epsilonGreedy : null,
        "explorationSeed", exploration?.InitialSeed);

    internal LearnedBot(LearnedPolicy policy, SeededGameRandom exploration = null, bool lowerExploration = false,
        double epsilonGreedy = 0, double attackKoBonus = 0, LearnedBattlePlanner battlePlanner = null)
    {
        this.policy = policy ?? throw new ArgumentNullException(nameof(policy));
        this.exploration = exploration;
        this.epsilonGreedy = epsilonGreedy;
        this.attackKoBonus = attackKoBonus;
        this.battlePlanner = battlePlanner;
        temperature = lowerExploration ? LearnedPolicySampling.LowTemperature : 1;
        uniformMix = lowerExploration ? LearnedPolicySampling.LowUniformMix : LearnedPolicySampling.UniformMix;
    }

    public void Observe(GameState state, int playerIndex)
    {
        observed = state;
        observer = playerIndex;
    }

    public GameAction ChooseAction(BotGameStateView view, IReadOnlyList<GameAction> legalActions)
    {
        GameState state = observed;
        observed = null;
        LastBehaviorLogProbability = null;
        LastAttackRankChanged = false;
        LastBattlePlanChanged = false;
        if (state == null || observer != view.ViewingPlayerIndex || observer != state.InteractionPlayerIndex)
            throw new InvalidOperationException("Learned requires a current observation for the acting player.");
        if (legalActions.Count == 1) return legalActions[0];
        var input = SimulationAiContract.Capture(state, observer, legalActions);
        float[] scores = policy.Score(input);
        int greedy = LearnedPolicy.SelectedIndex(scores);
        if (exploration == null)
        {
            int ranked = attackKoBonus > 0 ? LearnedAttackPrior.Select(input, scores, greedy, attackKoBonus) : greedy;
            LastAttackRankChanged = ranked != greedy;
            int planned = battlePlanner?.Select(state, view, legalActions, scores, ranked) ?? ranked;
            LastBattlePlanChanged = planned != ranked;
            return ChooseSummonPosture(state, legalActions, legalActions[planned]);
        }
        LastBehaviorGreedyIndex = greedy;
        double draw = exploration.NextUInt() / 4294967296.0;
        double logProbability;
        int selected = epsilonGreedy > 0
            ? LearnedPolicySampling.SelectEpsilonGreedy(scores.Length, greedy, draw, epsilonGreedy, out logProbability)
            : LearnedPolicySampling.Select(scores, draw, out logProbability, temperature, uniformMix);
        LastBehaviorLogProbability = logProbability;
        return legalActions[selected];
    }

    private static GameAction ChooseSummonPosture(GameState state, IReadOnlyList<GameAction> legalActions,
        GameAction chosen)
    {
        if (chosen.Type != GameActionType.SummonMonster || chosen.BattlePosition != BattlePosition.Attack ||
            CanAttackAfterSummon(state, legalActions, chosen))
            return chosen;

        foreach (GameAction action in legalActions)
            if (action.Type == GameActionType.SummonMonster && action.BattlePosition == BattlePosition.Defense &&
                action.PlayerIndex == chosen.PlayerIndex && action.SourceInstanceId == chosen.SourceInstanceId &&
                action.ZoneIndex == chosen.ZoneIndex && action.TributeInstanceIds.SequenceEqual(chosen.TributeInstanceIds))
                return action;

        return chosen;
    }

    private static bool CanAttackAfterSummon(GameState state, IReadOnlyList<GameAction> legalActions, GameAction summon)
    {
        // In Main, the legal transition exists only when the player can enter Battle.
        if (!legalActions.Any(action => action.Type == GameActionType.AdvancePhase && action.PlayerIndex == summon.PlayerIndex))
            return false;

        PlayerState player = state.Players[summon.PlayerIndex];
        CardInstance monster = player.FindCardInHand(summon.SourceInstanceId);
        if (monster == null)
            return true;

        int energyAfterSummon = player.AvailableEnergy - state.Config.NormalSummonEnergyCost;
        var summonTurnBlock = HardStrategicEvaluation.ProspectivePassive(monster, EffectOperationType.CannotAttackOnSummonTurn);
        return monster.AttacksUsedThisTurn < monster.MaxAttacksThisTurn &&
            (summonTurnBlock?.Amount ?? 0) <= 0 &&
            monster.AllocatedEnergy + energyAfterSummon >= monster.Definition.AttackEnergyRequirement;
    }
}
