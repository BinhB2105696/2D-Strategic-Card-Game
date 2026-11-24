"""Fine-tune Reward v1 on verified summon posture pairs with no immediate attack."""
import argparse
from collections import Counter
from dataclasses import replace
import hashlib
import json
from pathlib import Path
import random
import sys

import torch
from torch.nn import functional as F

from export_learned_policy import dataset_files, parity_fixture, write_policy_artifact
from train_imitation import JsonlPolicyDataset, limit_dataset, make_loader, read_json, sha256
from train_learned_fundamentals import new_model
from train_learned_reward_pilot import records
from train_learned_summon_posture import SUMMON_COST, Example, damage, posture_cases, prepare, scores, stat, summarize


PROJECT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(PROJECT / "Tools/Simulation"))
from run_reward_rebuild_scorecard import fresh_game, write_report  # noqa: E402


RESULTS = PROJECT / "SimulationResults"
OUTPUT = RESULTS / "LearnedReward/early-defense-v2"
FRESH = RESULTS / "LearnedReward/board-rebuild-scorecard-v1/seed-2026126101/report.json"
VERIFIED = RESULTS / "LearnedReward/v3/verified-collection.json"
DEFENSE = {"opening_defense", "unfunded_defense"}
LESSONS = DEFENSE | {"funded_offense"}
SEED = 20261201


def summon_pair(step):
    action = step["action"]
    legal = step["legalActions"]
    attack = {**action, "position": "Attack"}
    defend = {**action, "position": "Defense"}
    if attack not in legal or defend not in legal:
        return None
    policy = step["policy"]
    chosen = policy["legalActions"][step["selectedActionIndex"]]
    card = policy["entities"][chosen["source"]]
    remaining = stat(policy["globalFeatures"], 8, 5) - SUMMON_COST
    if step["turn"] == 1:
        lesson = "opening_defense"
    elif remaining + stat(card["features"], 11, 5) < stat(card["features"], 12, 5):
        lesson = "unfunded_defense"
    else:
        return None
    return card, legal.index(defend), legal.index(attack), lesson


def observed_defense(game, trace):
    match, seed, player, opponent, deck, _, steps = game
    summons = {}
    by_sequence = {step["sequence"]: step for step in steps}
    pending = hit = None
    for row in records(trace):
        if row["record"] == "attempt":
            pending = row
            continue
        if row["record"] != "accepted":
            continue
        action, turn = pending["action"], pending["turn"]
        if action["player"] == player:
            if action["type"] == "SummonMonster":
                step = by_sequence[row["sequence"]]
                pair = summon_pair(step)
                if pair is not None:
                    summons[action["source"]] = (step, pair)
            elif action["type"] in ("Attack", "ChangeBattlePosition"):
                summons.pop(action["source"], None)
        elif action["type"] == "Attack":
            hit = None
            if len(action["targets"]) == 1 and action["targets"][0] in summons:
                target = action["targets"][0]
                step, pair = summons[target]
                if turn == step["turn"] + 1:
                    reply = json.loads(pending["policyInputJson"])
                    attack = reply["legalActions"][pending["selectedActionIndex"]]
                    attacker = reply["entities"][attack["source"]]
                    defender = reply["entities"][attack["targets"][0]]
                    power, hp = stat(attacker["features"], 9), stat(defender["features"], 7)
                    reduced = damage(power, stat(defender["features"], 10), attacker["cardId"])
                    if power >= hp > reduced:
                        hit = (target, attacker["cardId"], power, reduced, hp)
        events = row["events"]
        if hit:
            target, threat, power, reduced, hp = hit
            actual = [event["Amount"] for event in events
                      if event["Type"] == "MonsterDamaged" and event["CardInstanceId"] == target]
            if actual:
                step, (card, preferred, alternative, lesson) = summons.pop(target)
                chosen = step["selectedActionIndex"]
                expected = power if chosen == alternative else reduced
                destroyed = any(event["Type"] == "MonsterDestroyed" and event["CardInstanceId"] == target for event in events)
                visible_before = any(entity["cardId"] == threat and entity["features"][:2] == [1, 2]
                                     and entity["features"][3] == 1 and entity["features"][6] == 1
                                     and stat(entity["features"], 9) == power
                                     for entity in step["policy"]["entities"])
                if (chosen in (preferred, alternative) and actual == [expected] and destroyed == (chosen == alternative)
                        and (lesson == "opening_defense" or visible_before)):
                    yield Example(match, seed, deck, opponent, step["sequence"], step["policy"], preferred,
                                  alternative, chosen, lesson, card["cardId"], threat, power, reduced, hp)
                hit = None
        for event in events:
            if event["Type"] == "MonsterDestroyed":
                summons.pop(event["CardInstanceId"], None)
            if event["Type"] == "PhaseChanged" and event["Phase"] != "Battle":
                hit = None


def spent_last_energy_cases(game):
    match, seed, player, opponent, deck, _, steps = game
    attacked = {(s["turn"], s["action"]["source"]) for s in steps if s["action"]["type"] == "Attack"}
    for step in steps:
        if step["turn"] <= 1 or step["action"]["type"] != "SummonMonster":
            continue
        policy = step["policy"]
        if stat(policy["globalFeatures"], 8, 5) != SUMMON_COST or (step["turn"], step["action"]["source"]) in attacked:
            continue
        pair = summon_pair(step)
        if pair is None:
            continue
        card, preferred, alternative, lesson = pair
        # Compare one visible hit at the current stats, with a summon legal in either stance.
        enemies = [entity for entity in policy["entities"] if entity["features"][:2] == [1, 2]
                   and entity["features"][3] == 1 and entity["features"][6] == 1
                   and stat(entity["features"], 11, 5) + stat(policy["globalFeatures"], 10, 5)
                   >= stat(entity["features"], 12, 5)]
        hp, defense = stat(card["features"], 7), stat(card["features"], 10)
        if not enemies or hp <= 0:
            continue
        threat = max(enemies, key=lambda entity: stat(entity["features"], 9))
        power = stat(threat["features"], 9)
        reduced = max(damage(stat(enemy["features"], 9), defense, enemy["cardId"]) for enemy in enemies)
        if power >= hp > reduced:
            yield Example(match, seed, deck, opponent, step["sequence"], policy, preferred, alternative,
                          step["selectedActionIndex"], lesson, card["cardId"], threat["cardId"], power, reduced, hp)


def replay_cases(runs, last_energy=False):
    for run in runs:
        for match in records(run / "matches.jsonl"):
            if match["status"] != "Finished":
                continue
            game = fresh_game(run, match)
            if last_energy:
                yield from spent_last_energy_cases(game)
            else:
                yield from observed_defense(game, run / "traces" / match["trace"])
            for case in posture_cases(game):
                if case.lesson == "funded_offense":
                    yield case
                    continue
                if last_energy:
                    continue
                action = case.policy["legalActions"][case.preferred]
                monster = case.policy["entities"][action["source"]]["features"]
                remaining = stat(case.policy["globalFeatures"], 8, 5) - SUMMON_COST
                if remaining + stat(monster, 11, 5) < stat(monster, 12, 5):
                    yield replace(case, lesson="unfunded_defense")


def unique_cases(cases, seen):
    for case in cases:
        # Same seed and public position can recur against several opponents.
        state = hashlib.sha256(json.dumps(case.policy, sort_keys=True).encode()).digest()
        key = state, case.preferred, case.alternative
        if key not in seen:
            seen.add(key)
            yield case


def choose_held_out_seeds(fresh, lessons, require_observed_misses=False):
    # Use label coverage only, before computing model scores or updating any weights.
    population = sorted({case.seed for case in fresh})
    if len(population) < 8:
        raise ValueError("Expected at least eight labeled seeds in the fresh collection")
    seeds_by_lesson = {lesson: {case.seed for case in fresh if case.lesson == lesson} for lesson in lessons}
    misses = {case.seed for case in fresh if case.lesson == "unfunded_defense" and case.observed == case.alternative}
    rng = random.Random(SEED)
    for _ in range(256):
        sample = set(rng.sample(population, 8))
        if require_observed_misses and (not sample.intersection(misses) or not misses - sample):
            continue
        if all(len(sample & seeds) >= 2 and len(seeds - sample) >= 1 for seeds in seeds_by_lesson.values()):
            return sample
    return set(population[::4])


def fit(model, baseline, learning, spec, anchor):
    model.network[0].requires_grad_(False)
    optimizer = torch.optim.Adam(model.parameters(), lr=0.0001)
    context, actions, mask, _ = prepare(learning, spec)
    pairs = torch.tensor([(case.preferred, case.alternative) for case in learning])
    counts = Counter(case.lesson for case in learning)
    weights = torch.tensor([1 / counts[case.lesson] for case in learning])
    examples = limit_dataset(JsonlPolicyDataset(anchor / "train.jsonl", spec), 1536, SEED)
    for c0, a0, m0, y0 in make_loader(examples, 64, True, SEED, 0):
        chosen = model(context, actions, mask).gather(1, pairs)
        pair_loss = (F.softplus(chosen[:, 1] - chosen[:, 0]) * weights).sum() / weights.sum()
        anchor_logits = model(c0, a0, m0)
        with torch.no_grad():
            original = baseline(c0, a0, m0)
        preservation = F.mse_loss(anchor_logits[m0], original[m0])
        objective = pair_loss + 0.3 * F.cross_entropy(anchor_logits, y0) + 2.0 * preservation
        optimizer.zero_grad(set_to_none=True)
        objective.backward()
        optimizer.step()
    model.eval()


@torch.no_grad()
def anchor_check(baseline, model, anchor, spec):
    validation = limit_dataset(JsonlPolicyDataset(anchor / "validation.jsonl", spec), 1024, SEED)
    counts = Counter()
    for c, a, m, targets in make_loader(validation, 128, False, SEED, 0):
        old = baseline(c, a, m).argmax(dim=1)
        new = model(c, a, m).argmax(dim=1)
        counts.update(cases=len(targets), baseline_correct=int((old == targets).sum()),
                      candidate_correct=int((new == targets).sum()), unchanged=int((old == new).sum()))
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--spent-last-energy", action="store_true", help="teach posture when summoning spends all energy")
    args = parser.parse_args()
    last_energy = args.spent_last_energy
    output_root = RESULTS / "LearnedReward/spent-last-energy-defense-v1" if last_energy else OUTPUT
    lessons = {"unfunded_defense", "funded_offense"} if last_energy else LESSONS
    torch.manual_seed(SEED)
    torch.set_num_threads(2)
    torch.use_deterministic_algorithms(True)
    if output_root.exists():
        raise FileExistsError(output_root)
    parent = RESULTS / "LearnedReward/v1/candidate"
    export = read_json(parent / "export.json")
    weights_path = parent / "best.pt"
    digest = export["artifactSha256"]
    if sha256(weights_path) != export["checkpointSha256"] or sha256(parent / "learned-policy-v1.bin") != digest:
        raise ValueError("Expected frozen Reward v1")
    corpus = read_json(FRESH)
    verified = read_json(VERIFIED)
    if corpus["reward_v1_sha256"] != digest or verified["policySha256"] != digest:
        raise ValueError("Replay corpus must come from Reward v1")
    spec = export["featureSpec"]
    selected = read_json(RESULTS / "TrainingRuns/rules-v6-imitation_20261119_083127/selection.json")
    mixed, = (row for row in selected["selected"] if row["dataset"] == "mixed_hard_normal")
    anchor = dataset_files(mixed, "feature_spec.json", "train.jsonl", "validation.jsonl")
    if read_json(anchor / "feature_spec.json") != spec:
        raise ValueError("Expected the same encoder features as Reward v1")
    fresh = list(replay_cases(map(Path, corpus["runs"].values()), last_energy))
    held_out_seeds = choose_held_out_seeds(fresh, lessons, require_observed_misses=last_energy)
    seen = set()
    held_out = list(unique_cases((case for case in fresh if case.seed in held_out_seeds), seen))
    learning = list(unique_cases([*replay_cases([Path(verified["runDirectory"])], last_energy),
                                  *(case for case in fresh if case.seed not in held_out_seeds)], seen))
    assert {case.seed for case in learning}.isdisjoint(case.seed for case in held_out)
    groups = {"train": learning, "held_out": held_out}
    coverage = {
        split: {lesson: {"pairs": len(cases), "seeds": len({case.seed for case in cases}),
                         "decks": sorted({case.deck for case in cases})}
                for lesson in sorted(lessons)
                for cases in ([case for case in rows if case.lesson == lesson],)}
        for split, rows in groups.items()
    }
    trained = all(coverage["train"][lesson]["seeds"] >= 2 and coverage["held_out"][lesson]["seeds"] >= 2
                  for lesson in lessons)
    original = torch.load(weights_path, map_location="cpu", weights_only=True)
    base = new_model(spec, spec, original).eval()
    candidate = new_model(spec, spec, original).eval()
    if trained:
        fit(candidate, base, learning, spec, anchor)
    metrics = summarize(held_out, scores(base, held_out, spec), scores(candidate, held_out, spec))
    anchor_metrics = anchor_check(base, candidate, anchor, spec)
    passed = trained and anchor_metrics["unchanged"] >= 0.98 * anchor_metrics["cases"]
    passed = passed and anchor_metrics["candidate_correct"] >= anchor_metrics["baseline_correct"] - 0.01 * anchor_metrics["cases"]
    gains = 0
    for lesson in lessons:
        group = metrics.get(lesson, {}).get("All")
        if group is None:
            passed = False
            continue
        full_gain = group["preferred_in_full_list_after"] - group["preferred_in_full_list_before"]
        passed &= group["after"] >= group["before"] and full_gain >= 0
        if lesson in DEFENSE:
            gains += full_gain
    passed &= gains >= (1 if last_energy else 2)
    output_root.mkdir(parents=True)
    report = {"baseline_sha256": digest, "coverage": coverage, "held_out_seeds": sorted(held_out_seeds),
              "trained": trained, "passed": passed, "held_out": metrics, "anchor": anchor_metrics}
    if passed:
        output = output_root / "candidate"
        output.mkdir()
        checkpoint = output / "best.pt"
        torch.save(candidate.state_dict(), checkpoint)
        artifact = write_policy_artifact(candidate, spec, (6, 4, 3), output)
        fixtures = [parity_fixture(candidate, spec, row["policy"], row["source"])
                    for row in read_json(parent / "parity.json")]
        write_report(output / "parity.json", fixtures)
        write_report(output / "export.json", {"dataset": output_root.name, "artifactVersion": 1,
                     "artifactSha256": sha256(artifact), "checkpointSha256": sha256(checkpoint),
                     "baselineSha256": digest, "featureSpec": spec})
    write_report(output_root / "report.json", report)
    print(json.dumps(report), flush=True)


if __name__ == "__main__":
    main()
