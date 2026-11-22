"""Teach the choice between two legal postures before the first Main summon."""
from collections import Counter, defaultdict
from dataclasses import dataclass
import json
from pathlib import Path

import torch
from torch.nn import functional as F

from action_features import encode
from assess_attack_readiness import learner_rollout_games
from export_learned_policy import dataset_files, parity_fixture, write_policy_artifact
from fundamentals_replay import read_games
from train_imitation import JsonlPolicyDataset, collate_policy_batch, limit_dataset, make_loader, read_json, run_epoch, sha256
from train_learned_fundamentals import new_model


SEED = 20261121
SUMMON, ATTACK, DEFENSE = 4, 1, 2
SUMMON_COST = 1  # Rules-v6 default GameConfig.
STAT_AURAS = {"battle_herald", "bastion_keeper"}
PIERCE = {"siegebreaker": 300}


@dataclass(frozen=True)
class Example:
    match: str
    seed: int
    deck: int
    opponent: str
    sequence: int
    policy: dict
    preferred: int
    alternative: int
    observed: int
    lesson: str
    summon_card: str
    threat_card: str
    attack_damage: int
    defense_damage: int
    summon_hp: int


def stat(features, index, unit=1000):
    return round(unit * features[index])


def damage(attack, defense, attacker):
    return max(0, attack - max(0, defense - PIERCE.get(attacker, 0)))


def posture_cases(game):
    match, seed, player, opponent, deck, _, rows = game
    seen = set()
    summoned = set()
    for row in rows:
        policy = row["policy"]
        state = policy["globalFeatures"]
        turn = row["turn"]
        if row["action"]["player"] != player or turn in summoned or state[1:6] != [2, 1, 1, 0, 0]:
            continue
        if row["action"]["type"] == "SummonMonster":
            summoned.add(turn)
        entities = policy["entities"]
        allies = {i for i, entity in enumerate(entities) if entity["features"][:2] == [0, 2]}
        enemies = [entity for entity in entities if entity["features"][:2] == [1, 2]]
        if enemies and (len(allies) >= len(enemies) or any(e["features"][3] != 1 for e in enemies)):
            continue
        if any(e["features"][1] == 5 for e in entities):
            continue  # Field effects can change the projected summon stats.
        enemy_support = any(e["features"][:2] == [1, 3] for e in entities)

        required_tributes = allies if enemies else set()
        pairs = defaultdict(dict)
        for i, action in enumerate(policy["legalActions"]):
            kind, slot, _, posture = action["features"]
            if kind == SUMMON and set(action["tributes"]) == required_tributes:
                pairs[action["source"], slot, tuple(sorted(action["tributes"]))][posture] = i
        for (source, _, _), choices in pairs.items():
            card = entities[source]
            name = card["cardId"]
            if not choices.keys() >= {ATTACK, DEFENSE} or name in STAT_AURAS:
                continue
            monster = card["features"]
            hp = stat(monster, 7)
            attack_damage = defense_damage = 0
            threat = None
            can_ko = False
            can_attack = turn > 1 and name != "logistics_squire" and (
                stat(state, 8, 5) - SUMMON_COST >= stat(monster, 12, 5))
            for enemy_card in enemies:
                enemy = enemy_card["features"]
                enemy_defense = stat(enemy, 10) if enemy[6] == DEFENSE else 0
                can_ko |= can_attack and damage(stat(monster, 9), enemy_defense, name) >= stat(enemy, 7)
                if enemy[6] == ATTACK:
                    attack_damage = max(attack_damage, stat(enemy, 9))
                    through_defense = damage(stat(enemy, 9), stat(monster, 10), enemy_card["cardId"])
                    if threat is None or through_defense > defense_damage:
                        defense_damage, threat = through_defense, enemy_card["cardId"]
            direct_attack = not enemies and can_attack and stat(monster, 9) > 0
            if not enemy_support and (direct_attack or (can_ko and len(enemies) == 1 and hp > 250)):
                # Keep a control for situations where funding this summon yields immediate offense.
                preferred, alternative, lesson = ATTACK, DEFENSE, "funded_offense"
                threat = enemies[0]["cardId"] if enemies else None
            elif defense_damage < hp <= attack_damage and not can_ko:
                # The strongest current single hit in each posture is the comparison.
                preferred, alternative, lesson = DEFENSE, ATTACK, "one_hit_survival"
            else:
                continue
            key = (turn, name, lesson)
            if key in seen:
                continue  # Do not repeat the same card and lesson in other slots or later decisions this turn.
            seen.add(key)
            yield Example(match, seed, deck, opponent, row["sequence"], policy,
                          choices[preferred], choices[alternative], row["selectedActionIndex"], lesson,
                          name, threat, attack_damage, defense_damage, hp)


def prepare(cases, spec):
    rows = [(*encode(case.policy, spec), case.preferred) for case in cases]
    return collate_policy_batch(rows)


def summarize(cases, before, after):
    counts = defaultdict(Counter)
    for case, old, new in zip(cases, before, after, strict=True):
        for group in ((case.lesson, "All"), (case.lesson, case.opponent)):
            tally = counts[group]
            tally["cases"] += 1
            tally["before"] += int(old[case.preferred] > old[case.alternative])
            tally["after"] += int(new[case.preferred] > new[case.alternative])
            tally["preferred_in_full_list_before"] += int(old.argmax() == case.preferred)
            tally["preferred_in_full_list_after"] += int(new.argmax() == case.preferred)
            tally["newly_selects_this_pair"] += int(old.argmax() not in (case.preferred, case.alternative)
                                                     and new.argmax() in (case.preferred, case.alternative))
    result = defaultdict(dict)
    for (lesson, opponent), tally in counts.items():
        result[lesson][opponent] = tally
    return result


def train(model, cases, spec, anchor):
    model.requires_grad_(False)
    weight = model.network[0].weight
    weight.requires_grad_(True)
    mask = torch.zeros_like(weight)
    mask[:, spec["context_size"] + 3] = 1  # The existing action-position column.
    weight.register_hook(lambda grad: grad * mask)
    pair = torch.tensor([(case.preferred, case.alternative) for case in cases])
    lesson_count = Counter(case.lesson for case in cases)
    frequencies = torch.tensor([1 / lesson_count[case.lesson] for case in cases])
    context, actions, legal, _ = prepare(cases, spec)
    optimizer = torch.optim.Adam([weight], lr=0.003)
    originals = limit_dataset(JsonlPolicyDataset(anchor / "train.jsonl", spec), 1536, SEED)
    model.train()
    for c0, a0, m0, y0 in make_loader(originals, 64, True, SEED, 0):
        logits = model(context, actions, legal).gather(1, pair)
        loss = (F.softplus(logits[:, 1] - logits[:, 0]) * frequencies).sum() / frequencies.sum()
        loss += F.cross_entropy(model(c0, a0, m0), y0)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        optimizer.step()
    model.eval()


@torch.no_grad()
def scores(model, cases, spec):
    result = []
    for begin in range(0, len(cases), 64):
        c, a, m, _ = prepare(cases[begin:begin + 64], spec)
        result.extend(model(c, a, m))
    return result


def main():
    torch.set_num_threads(2)
    torch.use_deterministic_algorithms(True)
    base = Path("SimulationResults")
    output = base / "LearnedFundamentals/summon-posture-v3"
    if output.exists():
        raise FileExistsError(output)
    parent = base / "LearnedReward/v1/candidate"
    export = read_json(parent / "export.json")
    checkpoint = parent / "best.pt"
    policy_hash = export["artifactSha256"]
    spec = export["featureSpec"]
    if sha256(checkpoint) != export["checkpointSha256"] or sha256(parent / "learned-policy-v1.bin") != policy_hash:
        raise ValueError("Reward v1 checkpoint or policy changed")
    collection = base / "LearnedReward/v3/verified-collection.json"
    catalog = read_json(Path(read_json(collection)["runDirectory"]) / "run.json")["catalogFingerprint"]
    cases = [case for game in read_games(collection, policy_hash) for case in posture_cases(game)]
    independent = [case for game in learner_rollout_games(base / "LearnedRollout", catalog) for case in posture_cases(game)]
    held_out = set(sorted({case.seed for case in cases})[::3])
    learning = [case for case in cases if case.seed not in held_out]
    validation = [case for case in cases if case.seed in held_out]
    if {case.seed for case in cases} & {case.seed for case in independent}:
        raise ValueError("Independent cases must be seed-separated")

    selected = read_json(base / "TrainingRuns/rules-v6-imitation_20261119_083127/selection.json")
    original, = [row for row in selected["selected"] if row["dataset"] == "mixed_hard_normal"]
    anchor = dataset_files(original, "feature_spec.json", "train.jsonl", "validation.jsonl")
    if read_json(anchor / "feature_spec.json") != spec:
        raise ValueError("Expected the Reward v1 feature specification")
    parent_weights = torch.load(checkpoint, map_location="cpu", weights_only=True)
    baseline = new_model(spec, spec, parent_weights).eval()
    model = new_model(spec, spec, parent_weights)
    split = {"train": learning, "held_out": validation, "independent": independent}
    coverage = {name: Counter(case.lesson for case in rows) for name, rows in split.items()}
    lessons = {"funded_offense", "one_hit_survival"}
    enough = all(all(counts[lesson] >= 6 for lesson in lessons) and {case.deck for case in split[name]} == {0, 1}
                 for name, counts in coverage.items())
    if enough:
        train(model, learning, spec, anchor)
    report = {"coverage": coverage, "trained": enough, "held_out_seeds": sorted(held_out), "passed": False}
    metrics = {}
    for name, subset in split.items():
        metrics[name] = summarize(subset, scores(baseline, subset, spec), scores(model, subset, spec))
    report["metrics"] = metrics
    anchor_rows = limit_dataset(JsonlPolicyDataset(anchor / "validation.jsonl", spec), 1024, SEED)
    anchor_scores = [run_epoch(scorer, make_loader(anchor_rows, 128, False, SEED, 0), "cpu")["top1"]
                     for scorer in (baseline, model)]
    report["anchor_top1"] = anchor_scores
    if enough:
        def improved(metrics_by_lesson):
            defense = metrics_by_lesson["one_hit_survival"]["All"]
            offense = metrics_by_lesson["funded_offense"]["All"]
            return (defense["after"] > defense["before"] and offense["after"] >= offense["before"]
                    and defense["preferred_in_full_list_after"] >= defense["preferred_in_full_list_before"]
                    and offense["preferred_in_full_list_after"] >= offense["preferred_in_full_list_before"])

        report["passed"] = (all(improved(metrics[name]) for name in ("held_out", "independent"))
                            and anchor_scores[1] >= anchor_scores[0] - 0.01)
    output.mkdir(parents=True)
    (output / "report.json").write_text(json.dumps(report, indent=2, allow_nan=False), encoding="utf-8")
    with (output / "examples.jsonl").open("w", encoding="utf-8") as handle:
        for name, subset in split.items():
            for case in subset:
                index = {key: value for key, value in vars(case).items() if key != "policy"}
                handle.write(json.dumps({"split": name, **index}) + "\n")
    if report["passed"]:
        candidate = output / "candidate"
        candidate.mkdir()
        torch.save(model.state_dict(), candidate / "best.pt")
        artifact = write_policy_artifact(model, spec, (6, 4, 3), candidate)
        fixtures = [parity_fixture(model, spec, row["policy"], row["source"]) for row in read_json(parent / "parity.json")]
        fixtures += [parity_fixture(model, spec, case.policy, f"{case.match}:{case.sequence}") for case in validation[:8]]
        (candidate / "parity.json").write_text(json.dumps(fixtures, allow_nan=False), encoding="utf-8")
        manifest = {"dataset": "learned_summon_posture_v3", "artifactVersion": 1,
                    "artifactSha256": sha256(artifact), "checkpointSha256": sha256(candidate / "best.pt"),
                    "baselineSha256": policy_hash, "featureSpec": spec}
        (candidate / "export.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(json.dumps({"coverage": coverage, "trained": enough, "passed": report["passed"], "anchor_top1": anchor_scores}))


if __name__ == "__main__":
    main()
