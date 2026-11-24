using System;
using System.Collections.Generic;
using System.Linq;

// Collects counterfactual scores without taking part in the live bot's decision.
internal sealed class BoardRebuildRolloutComparison
{
    private const int Worlds = 8;
    private readonly IReadOnlyList<CardDefinition> catalog;
    private readonly IReadOnlyList<CardDefinition> ownDeck;
    private readonly HardTacticalPolicy rootTactics;
    private readonly NormalBot guide = new NormalBot();
    private int lastMainTurn = -1;

    internal BoardRebuildRolloutComparison(IReadOnlyList<CardDefinition> catalog, IReadOnlyList<CardDefinition> ownDeck)
    {
        this.catalog = catalog.OrderBy(card => card.CardId, StringComparer.Ordinal).ToArray();
        this.ownDeck = ownDeck;
        rootTactics = new HardTacticalPolicy(this.catalog);
    }

    internal Dictionary<string, object> Compare(GameState state, BotGameStateView view, IReadOnlyList<GameAction> legal,
        GameAction played)
    {
        int player = view.ViewingPlayerIndex;
        if (view.TurnNumber > 8 || view.TurnNumber == lastMainTurn || view.CurrentPhase != TurnPhase.Main ||
            view.CurrentPlayerIndex != player || view.HasOpenResponseWindow || view.HasPendingTriggeredEffect)
            return null;
        lastMainTurn = view.TurnNumber;
        int ownCount = view.Players[player].MonsterZones.Count(card => card != null);
        int enemyCount = view.Players[1 - player].MonsterZones.Count(card => card != null);
        if (ownCount > 1 || ownCount >= enemyCount ||
            !legal.Any(IsSummon) || !legal.Any(IsEffect))
            return null;

        guide.Observe(state, player);
        rootTactics.Observe(state, player);
        GameAction summon = IsSummon(played) ? played : Best(view, legal.Where(IsSummon));
        GameAction effect = IsEffect(played) ? played : Best(view, legal.Where(IsEffect));
        GameAction[] pair = IsEffect(played) ? new[] { effect, summon } : new[] { summon, effect };
        int[] indices = pair.Select(action => SimulationAiContract.SelectedIndex(legal, action)).ToArray();
        var report = SimulationJson.Object("comparisonMode", "board-rebuild", "status", "unsupported-sampled-action",
            "legalIndices", indices, "relativeScores", null);
        var shortScores = new[] { new double[Worlds], new double[Worlds] };
        var longScores = new[] { new double[Worlds], new double[Worlds] };
        uint seed = unchecked(0xBBAD849Fu + 0x9E3779B9u * (uint)(2 * view.TurnNumber + player));
        var random = new SeededGameRandom(seed);
        for (int sample = 0; sample < Worlds; sample++)
        {
            uint worldSeed = random.NextUInt();
            for (int branch = 0; branch < pair.Length; branch++)
            {
                GameState fork;
                try { fork = state.CreateInformationSetFork(player, catalog, worldSeed, ownDeck); }
                catch (InvalidOperationException) { return report; }
                GameAction root = GameRules.GetLegalActions(fork, player).FirstOrDefault(action => SameAction(action, pair[branch]));
                if (root == null) return report;
                var tactics = new HardTacticalPolicy(catalog);
                tactics.BeginSimulationFrom(rootTactics);
                tactics.Observe(fork, player);
                tactics.Commit(root);
                Apply(fork, root);
                var guides = new[] { new NormalBot(), new NormalBot() };
                Continue(fork, player, view.TurnNumber + 2, 64, tactics, guides);
                shortScores[branch][sample] = Evaluate(fork, player);
                Continue(fork, player, view.TurnNumber + 8, 192, tactics, guides);
                longScores[branch][sample] = Evaluate(fork, player);
            }
            shortScores[1][sample] -= shortScores[0][sample];
            longScores[1][sample] -= longScores[0][sample];
            shortScores[0][sample] = longScores[0][sample] = 0;
        }
        report["status"] = "scored";
        report["relativeScores"] = shortScores;
        report["longRelativeScores"] = longScores;
        return report;
    }

    private GameAction Best(BotGameStateView view, IEnumerable<GameAction> actions) =>
        actions.OrderByDescending(action => rootTactics.Score(view, action, guide)).First();

    private static bool IsSummon(GameAction action) => action.Type == GameActionType.SummonMonster;
    private static bool IsEffect(GameAction action) =>
        action.Type == GameActionType.ActivateCard || action.Type == GameActionType.ActivateNormalSpell;

    private static bool SameAction(GameAction a, GameAction b) =>
        a.Type == b.Type && a.PlayerIndex == b.PlayerIndex && a.SourceInstanceId == b.SourceInstanceId &&
        a.ZoneIndex == b.ZoneIndex && a.Amount == b.Amount && a.BattlePosition == b.BattlePosition &&
        a.TargetInstanceIds.SequenceEqual(b.TargetInstanceIds) && a.TributeInstanceIds.SequenceEqual(b.TributeInstanceIds);

    private static void Continue(GameState fork, int player, int horizon, int steps,
        HardTacticalPolicy tactics, NormalBot[] guides)
    {
        for (int step = 0; step < steps && !fork.IsFinished; step++)
        {
            AdvanceAutomatic(fork);
            if (fork.IsFinished || fork.TurnNumber >= horizon) break;
            int actor = fork.InteractionPlayerIndex;
            var legal = GameRules.GetLegalActions(fork, actor);
            if (legal.Count == 0) throw new InvalidOperationException("Board rebuild rollout reached no legal action.");
            var view = BotGameStateView.Create(fork, actor);
            guides[actor].Observe(fork, actor);
            GameAction action;
            if (actor == player)
            {
                tactics.Observe(fork, actor);
                action = tactics.Choose(view, legal, guides[actor]);
                tactics.Commit(action);
            }
            else action = guides[actor].ChooseAction(view, legal);
            Apply(fork, action);
        }
        AdvanceAutomatic(fork);
    }

    private static void AdvanceAutomatic(GameState fork)
    {
        for (int step = 0; step < 8; step++)
        {
            GameAction action = SimulationEngine.AutomaticAction(fork);
            if (action == null) break;
            Apply(fork, action);
        }
    }

    private static void Apply(GameState fork, GameAction action)
    {
        ActionResult result = GameRules.ApplyAction(fork, action);
        if (!result.Succeeded) throw new InvalidOperationException("Board rebuild rollout rejected: " + result.ErrorMessage);
    }

    // Use the same position heuristic and scale as the legacy Hard rollout scorer.
    private static double Evaluate(GameState fork, int player)
    {
        if (fork.IsFinished) return fork.WinnerPlayerIndex < 0 ? 0.5 : fork.WinnerPlayerIndex == player ? 1 : 0;
        return 0.5 + 0.49 * Math.Tanh((PositionValue(fork, player) - PositionValue(fork, 1 - player)) / 6000.0);
    }

    private static double PositionValue(GameState fork, int owner)
    {
        PlayerState player = fork.Players[owner], enemy = fork.Players[1 - owner];
        double value = player.Health + player.Hand.Count * 180 + player.AvailableEnergy * 45 + player.MaxEnergy * 90;
        foreach (CardInstance card in player.MonsterZones)
            if (card != null) value += 250 + card.CurrentHealth * 0.3 + card.CurrentAttack * 0.4 + card.CurrentDefense * 0.12;
        value += player.SpellTrapZones.Count(card => card != null) * 140 + (player.FieldSpell == null ? 0 : 220);
        return value + HardStrategicEvaluation.PortfolioBonus(player.Hand, player.MonsterZones, enemy.MonsterZones,
            player.Deck.Count, player.AvailableEnergy, player.MaxEnergy, enemy.MaxEnergy,
            fork.Config.NormalSummonEnergyCost, fork.Config.MonsterZoneCount);
    }
}
