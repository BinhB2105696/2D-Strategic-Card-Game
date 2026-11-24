using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class LearnedBattlePlanner
{
    private const int MaxAttacks = 3;
    private const int BranchBudget = 192;
    private readonly IReadOnlyList<CardDefinition> catalog;
    private readonly IReadOnlyList<CardDefinition> ownDeck;

    internal LearnedBattlePlanner(IReadOnlyList<CardDefinition> catalog, IReadOnlyList<CardDefinition> ownDeck)
    {
        this.catalog = catalog;
        this.ownDeck = ownDeck;
    }

    internal int Select(GameState state, BotGameStateView view, IReadOnlyList<GameAction> legal, float[] scores, int selected)
    {
        if (legal[selected].Type != GameActionType.Attack || view.CurrentPhase != TurnPhase.Battle ||
            view.CurrentPlayerIndex != view.ViewingPlayerIndex || view.HasOpenResponseWindow || view.HasPendingTriggeredEffect ||
            view.Players.Any(side => side.FieldSpell != null || side.SpellTrapZones.Any(card => card != null) ||
                side.MonsterZones.Any(card => card != null && !card.IsKnown)))
            return selected;

        int player = view.ViewingPlayerIndex;
        int[] roots = Enumerable.Range(0, legal.Count).Where(i => legal[i].Type == GameActionType.Attack).ToArray();
        if (roots.Select(i => legal[i].SourceInstanceId).Distinct().Count() < 2)
            return selected;

        GameState fork;
        try { fork = state.CreateInformationSetFork(player, catalog, 0x27D4EB2Du, ownDeck); }
        catch (InvalidOperationException) { return selected; }

        int budget = BranchBudget;
        if (!ScoreRoot(fork, player, legal[selected], ref budget, out var baseline))
            return selected;
        int bestIndex = selected;
        var best = baseline;
        foreach (int i in roots.Where(i => i != selected).OrderByDescending(i => scores[i]).ThenBy(i => i))
        {
            if (!ScoreRoot(fork, player, legal[i], ref budget, out var candidate))
                return selected;
            if (Dominates(candidate, baseline) && candidate.CompareTo(best) > 0)
            {
                bestIndex = i;
                best = candidate;
            }
        }
        return bestIndex;
    }

    private static bool ScoreRoot(GameState fork, int player, GameAction requested, ref int budget,
        out (int outcome, int ownLP, int ownMonsters, int enemyMonsters, int enemyLP, int enemyAttack) best)
    {
        var action = GameRules.GetLegalActions(fork, player).FirstOrDefault(move =>
            move.Type == GameActionType.Attack && move.SourceInstanceId == requested.SourceInstanceId &&
            move.TargetInstanceId == requested.TargetInstanceId);
        if (action == null)
        {
            best = default;
            return false;
        }
        return ScoreBranch(fork, player, action, MaxAttacks, ref budget, out best);
    }

    private static bool ScoreBranch(GameState from, int player, GameAction action, int remaining, ref int budget,
        out (int outcome, int ownLP, int ownMonsters, int enemyMonsters, int enemyLP, int enemyAttack) best)
    {
        best = default;
        if (budget-- <= 0) return false;
        GameState fork = from.CreateSearchFork();
        if (!ApplyWithoutChoices(fork, action)) return false;
        best = Measure(fork, player);
        if (remaining == 1 || fork.IsFinished || fork.CurrentPhase != TurnPhase.Battle ||
            fork.InteractionPlayerIndex != player)
            return true;

        foreach (GameAction next in GameRules.GetLegalActions(fork, player))
        {
            if (next.Type != GameActionType.Attack) continue;
            if (!ScoreBranch(fork, player, next, remaining - 1, ref budget, out var score)) return false;
            if (score.CompareTo(best) > 0) best = score;
        }
        return true;
    }

    private static bool ApplyWithoutChoices(GameState fork, GameAction action)
    {
        for (int step = 0; step < 4; step++)
        {
            ActionResult applied = GameRules.ApplyAction(fork, action);
            if (!applied.Succeeded || applied.Events.Any(e => e.Type == GameEventType.EffectResolved ||
                e.Type == GameEventType.CardDrawn || e.Type == GameEventType.CardAddedToHand ||
                e.Type == GameEventType.MonsterSummoned) || fork.HasPendingTriggeredEffect)
                return false;
            if (fork.IsFinished || !fork.HasOpenResponseWindow) return true;
            var replies = GameRules.GetLegalActions(fork, fork.InteractionPlayerIndex);
            if (replies.Count != 1 || replies[0].Type != GameActionType.PassResponse) return false;
            action = replies[0];
        }
        return false;
    }

    private static (int outcome, int ownLP, int ownMonsters, int enemyMonsters, int enemyLP, int enemyAttack)
        Measure(GameState state, int player)
    {
        PlayerState own = state.Players[player], enemy = state.Players[1 - player];
        int outcome = !state.IsFinished || state.WinnerPlayerIndex < 0 ? 0 : state.WinnerPlayerIndex == player ? 1 : -1;
        return (outcome, own.Health, own.MonsterZones.Count(c => c != null), -enemy.MonsterZones.Count(c => c != null),
            -enemy.Health, -enemy.MonsterZones.Where(c => c != null).Sum(c => Math.Max(0, c.CurrentAttack)));
    }

    private static bool Dominates(
        (int outcome, int ownLP, int ownMonsters, int enemyMonsters, int enemyLP, int enemyAttack) candidate,
        (int outcome, int ownLP, int ownMonsters, int enemyMonsters, int enemyLP, int enemyAttack) baseline)
    {
        if (candidate.outcome != baseline.outcome) return candidate.outcome > baseline.outcome;
        return candidate.ownLP >= baseline.ownLP && candidate.ownMonsters >= baseline.ownMonsters &&
            candidate.enemyMonsters >= baseline.enemyMonsters && candidate.enemyLP >= baseline.enemyLP &&
            candidate.enemyAttack >= baseline.enemyAttack;
    }
}
