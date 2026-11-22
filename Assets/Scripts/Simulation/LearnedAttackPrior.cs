using System;
using System.Collections.Generic;
using System.Linq;

internal static class LearnedAttackPrior
{
    internal static int Select(Dictionary<string, object> input, float[] scores, int greedy, double bonus)
    {
        var globals = (double[])input["globalFeatures"];
        if (globals[1] != (int)TurnPhase.Battle || globals[2] != 1 || globals[3] != 1 || globals[4] != 0 || globals[5] != 0)
            return greedy;
        var actions = Items(input, "legalActions");
        if (!IsTargetedAttack(actions[greedy])) return greedy;
        var entities = Items(input, "entities");
        if (entities.Any(entity => Features(entity)[1] == (int)CardZone.SpellTrapZone ||
                                   Features(entity)[1] == (int)CardZone.FieldZone)) return greedy;
        var attacks = Enumerable.Range(0, actions.Length).Where(i => IsTargetedAttack(actions[i]))
            .GroupBy(i => (int)actions[i]["source"]);
        var marks = Items(input, "retaliationMarks").ToDictionary(mark =>
            ((int)mark["source"], (int)mark["target"]), mark => Points(mark, 0));
        var clean = new List<(int source, int index, int threat, bool knockout)>();
        foreach (var group in attacks)
        {
            if (group.Any(i => Target(actions[i]) < 0 || Features(entities[Target(actions[i])])[3] != 1)) continue;
            var attacker = entities[group.Key];
            foreach (int i in group)
            {
                int target = Target(actions[i]);
                var enemy = entities[target];
                bool defending = Features(enemy)[6] == (int)BattlePosition.Defense;
                int pierce = (string)attacker["cardId"] == "siegebreaker" ? 300 : 0;
                int defense = defending ? Math.Max(0, Points(enemy, 10) - pierce) : 0;
                marks.TryGetValue((target, group.Key), out int reduction);
                int damage = Math.Max(0, Points(attacker, 9) - defense - reduction);
                int hp = Points(enemy, 7);
                int reflection = defending && (string)enemy["cardId"] == "thorn_bastion" ? Math.Min(Math.Min(damage, hp), 250) : 0;
                if (Points(attacker, 7) > reflection) clean.Add((group.Key, i, Points(enemy, 9), damage >= hp && hp > 0));
            }
        }
        var other = clean.Where(attack => !attack.knockout).ToArray();
        if (!other.Any(attack => attack.index == greedy)) return greedy;
        int threat = other.Max(attack => attack.threat);
        var preferred = clean.Where(attack => attack.knockout && attack.threat >= threat).ToArray();
        if (!preferred.Any(attack => other.Any(alternative => alternative.source != attack.source))) return greedy;
        int best = preferred.OrderByDescending(attack => scores[attack.index]).ThenBy(attack => attack.index).First().index;
        return (double)scores[best] + bonus > scores[greedy] ? best : greedy;
    }

    private static Dictionary<string, object>[] Items(Dictionary<string, object> data, string key) =>
        ((IEnumerable<object>)data[key]).Cast<Dictionary<string, object>>().ToArray();
    private static double[] Features(Dictionary<string, object> item) => (double[])item["features"];
    private static int Points(Dictionary<string, object> item, int index) => (int)Math.Round(1000 * Features(item)[index]);
    private static int Target(Dictionary<string, object> action) => ((int[])action["targets"])[0];
    private static bool IsTargetedAttack(Dictionary<string, object> action) =>
        Features(action)[0] == (int)GameActionType.Attack && (int)action["source"] >= 0 && ((int[])action["targets"]).Length == 1;
}
