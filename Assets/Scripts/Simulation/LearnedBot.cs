using System;
using System.Collections.Generic;

internal sealed class LearnedBot : IBot, IStateObservingBot
{
    private readonly LearnedPolicy policy;
    private readonly SeededGameRandom exploration;
    private readonly double temperature, uniformMix, epsilonGreedy, attackKoBonus;
    private GameState observed;
    private int observer;

    public string DisplayName => exploration == null ? "Learned" : "LearnedTrain";
    internal double? LastBehaviorLogProbability { get; private set; }
    internal int LastBehaviorGreedyIndex { get; private set; }
    internal bool LastAttackRankChanged { get; private set; }
    internal object Describe() => SimulationJson.Object("bot", DisplayName, "policySha256", policy.Sha256,
        "uniformExploration", exploration == null || epsilonGreedy > 0 ? (double?)null : uniformMix,
        "explorationTemperature", exploration == null || epsilonGreedy > 0 ? (double?)null : temperature,
        "epsilonGreedyExploration", exploration != null && epsilonGreedy > 0 ? (double?)epsilonGreedy : null,
        "explorationSeed", exploration?.InitialSeed);

    internal LearnedBot(LearnedPolicy policy, SeededGameRandom exploration = null, bool lowerExploration = false,
        double epsilonGreedy = 0, double attackKoBonus = 0)
    {
        this.policy = policy ?? throw new ArgumentNullException(nameof(policy));
        this.exploration = exploration;
        this.epsilonGreedy = epsilonGreedy;
        this.attackKoBonus = attackKoBonus;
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
            return legalActions[ranked];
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
}
