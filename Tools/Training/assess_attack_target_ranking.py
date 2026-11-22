"""Offline test of selecting a clean, immediate KO over another target of the same attacker."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path

import torch
from torch.nn import functional as F

from action_features import encode
from assess_attack_readiness import learner_rollout_games
from fundamentals_replay import read_games
from train_imitation import collate_policy_batch, read_json, sha256
from train_learned_dmc import write_report
from train_learned_fundamentals import new_model


PIERCE = {"siegebreaker": 300}
REFLECT = {"thorn_bastion": 250}


def points(entity, index):
    return round(entity["features"][index] * 1000)


def clean_attacks(policy):
    if policy["globalFeatures"][1:6] != [3, 1, 1, 0, 0]:
        return
    entities = policy["entities"]
    if any(entity["features"][1] in (3, 5) for entity in entities):
        return
    marks = {(mark["source"], mark["target"]): round(1000 * mark["features"][0])
             for mark in policy["retaliationMarks"]}
    candidates = defaultdict(list)
    for index, action in enumerate(policy["legalActions"]):
        if action["features"][0] == 7 and len(action["targets"]) == 1 and action["source"] >= 0:
            candidates[action["source"]].append((index, action["targets"][0]))
    for source, targets in candidates.items():
        if any(target < 0 or not entities[target]["features"][3] for _, target in targets):
            continue
        attacker = entities[source]
        for index, target in targets:
            enemy = entities[target]
            features = enemy["features"]
            defense = max(0, points(enemy, 10) - PIERCE.get(attacker["cardId"], 0)) if features[6] == 2 else 0
            damage = max(0, points(attacker, 9) - defense - marks.get((target, source), 0))
            hp = points(enemy, 7)
            reflected = min(damage, hp, REFLECT.get(enemy["cardId"], 0)) if features[6] == 2 else 0
            if points(attacker, 7) <= reflected:
                continue
            yield source, index, damage >= hp > 0, points(enemy, 9)


def target_groups(policy, cross_attackers=False):
    grouped = defaultdict(list)
    for source, index, knockout, enemy_attack in clean_attacks(policy):
        grouped[-1 if cross_attackers else source].append((source, index, knockout, enemy_attack))
    for key, rows in grouped.items():
        other = [(source, index, atk) for source, index, ko, atk in rows if not ko]
        if not other:
            continue
        strongest = max(atk for _, _, atk in other)
        keep = [(source, index) for source, index, ko, atk in rows if ko and atk >= strongest]
        if keep and (not cross_attackers or any(a != b for a, _ in keep for b, _, _ in other)):
            yield key, [index for _, index in keep], [index for _, index, _ in other]


def collect(games, spec, model, cross_attackers=False):
    samples = []
    checks = Counter()
    for match, seed, learner, opponent, deck, _, steps in games:
        seen = set()
        pending = []
        for step in steps:
            policy = step["policy"]
            side = step["action"]["player"]
            selected = step["selectedActionIndex"]
            projected = list(target_groups(policy, cross_attackers))
            if not projected:
                continue
            for source, preferred, alternative in projected:
                if selected in preferred + alternative:
                    events = step["result"]["events"]
                    target, = step["action"]["targets"]
                    # Empty back rows can still produce deferred combat. Use only immediate resolution checks.
                    if any(e["Type"] == "MonsterDamaged" and e["CardInstanceId"] == target for e in events):
                        enemy_ko = any(e["Type"] == "MonsterDestroyed" and e["CardInstanceId"] == target for e in events)
                        friendly_ko = any(e["Type"] == "MonsterDestroyed" and e["PlayerIndex"] == side for e in events)
                        checks["resolved"] += 1
                        checks["matching"] += enemy_ko == (selected in preferred) and not friendly_ko
                key = (step["turn"], side, source)
                if key in seen:
                    continue
                seen.add(key)
                teacher = None
                if opponent == "Hard" and side != learner and selected in preferred + alternative:
                    teacher = selected in preferred
                pending.append((policy, preferred, alternative, teacher))
        if not pending:
            continue
        with torch.inference_mode():
            c, a, legal, _ = collate_policy_batch([(*encode(policy, spec), 0) for policy, *_ in pending])
            scores = model(c, a, legal)
        for row, (policy, preferred, alternative, teacher) in zip(scores, pending, strict=True):
            best = int(row.argmax())
            best_action = policy["legalActions"][best]
            kind = best_action["features"][0]
            outside = None
            if best not in preferred + alternative:
                outside = "another_attack" if kind == 7 else "phase_exit" if kind in (2, 3, 12) else "other_action"
            margin = float(row[preferred].max() - row[alternative].max())
            samples.append({"seed": seed, "deck": deck, "match": match, "opponent": opponent,
                            "teacher_ko": teacher, "margin": margin, "outside_pair": outside})
    return samples, checks


def measure(rows, bonus):
    teacher = [row for row in rows if row["teacher_ko"] is not None]
    eligible = [row for row in rows if row["outside_pair"] is None]
    return {"pairs": len(rows), "matches": len({row["match"] for row in rows}),
            "seeds": len({row["seed"] for row in rows}), "decks": sorted({row["deck"] for row in rows}),
            "prefers_ko": sum(row["margin"] + bonus > 0 for row in rows),
            "selected_target_pairs": len(eligible), "selected_ko": sum(row["margin"] + bonus > 0 for row in eligible),
            "outside_pair": Counter(row["outside_pair"] for row in rows if row["outside_pair"]),
            "teacher_samples": len(teacher), "teacher_ko": sum(row["teacher_ko"] for row in teacher),
            "teacher_matches": sum((row["margin"] + bonus > 0) == row["teacher_ko"] for row in teacher)}


def main():
    torch.set_num_threads(4)
    root = Path(__file__).resolve().parents[2] / "SimulationResults"
    parent = root / "LearnedReward/v1/candidate"
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=root / "LearnedDmc/attack-target-v1")
    parser.add_argument("--cross-attackers", action="store_true")
    args = parser.parse_args()
    output = args.output
    if output.exists():
        raise FileExistsError(output)
    frozen = read_json(parent / "export.json")
    spec = frozen["featureSpec"]
    if sha256(parent / "best.pt") != frozen["checkpointSha256"]:
        raise ValueError("Reward v1 checkpoint changed")
    model = new_model(spec, spec, torch.load(parent / "best.pt", map_location="cpu", weights_only=True)).eval()
    collection = root / "LearnedReward/v3/verified-collection.json"
    rows, checks = collect(read_games(collection, frozen["artifactSha256"]), spec, model, args.cross_attackers)
    held_out = {2026112345, 2026112349, 2026112353, 2026112357}
    train = [row for row in rows if row["seed"] not in held_out and row["teacher_ko"] is not None]
    validation = [row for row in rows if row["seed"] in held_out]
    bonus = None
    # A scalar correction affects only alternatives of the attacker the baseline already picked.
    if len(train) >= 12 and len({row["seed"] for row in train}) >= 4:
        margins = torch.tensor([row["margin"] for row in train])
        targets = torch.tensor([float(row["teacher_ko"]) for row in train])
        grid = [i / 10 for i in range(31)]
        bonus = min(grid, key=lambda value: float(F.binary_cross_entropy_with_logits(margins + value, targets))
                    + 0.03 * value * value)
    original_run = Path(read_json(collection)["runDirectory"])
    catalog = read_json(original_run / "run.json")["catalogFingerprint"]
    independent, independent_checks = collect(learner_rollout_games(root / "LearnedRollout", catalog), spec, model,
                                               args.cross_attackers)
    if {row["seed"] for row in rows} & {row["seed"] for row in independent}:
        raise ValueError("The independent replays must use distinct seeds")
    report = {"cross_attackers": args.cross_attackers, "resolved_strike_check": checks,
              "train": measure(train, 0), "held_out_seeds": sorted(held_out),
              "all_replay_states": measure(rows, 0), "baseline": measure(validation, 0), "learned_bonus": bonus,
              "candidate": measure(validation, bonus) if bonus is not None else None,
              "independent_strike_check": independent_checks, "independent_baseline": measure(independent, 0),
              "independent_candidate": measure(independent, bonus) if bonus is not None else None}
    output.mkdir(parents=True)
    write_report(output / "report.json", report)
    print(json.dumps(report, allow_nan=False), flush=True)


if __name__ == "__main__":
    main()
