"""Offline pilot for rebuilding a board, taught from complete verified Hard turns."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
from statistics import mean

import torch
from torch.nn import functional as F
from torch.utils.data import DataLoader

from action_features import encode
from export_learned_policy import dataset_files, parity_fixture, write_policy_artifact
from fundamentals_replay import board, read_games
from train_imitation import JsonlPolicyDataset, collate_policy_batch, limit_dataset, make_loader, read_json, run_epoch, sha256
from train_learned_fundamentals import new_model


SEED = 20261121
BATCH = 64
EPOCHS = 2


def learnable_steps(steps):
    return [row for row in steps if len(row["policy"]["legalActions"]) > 1 and
            row["policy"]["globalFeatures"][1] in (2, 3)]


def collect_turns(collection, policy_hash):
    coverage = defaultdict(Counter)
    patterns = defaultdict(Counter)
    verified_hard_replays = 0
    ready = []
    for match, seed, learner, opponent, deck, winner, steps in read_games(collection, policy_hash):
        if opponent != "Hard":
            continue
        verified_hard_replays += 1
        for seat, bot in ((learner, "Reward v1 sample"), (1 - learner, "Hard")):
            first_main = {}
            end_turn = {}
            decisions = defaultdict(list)
            for row in steps:
                action = row["action"]
                if action["player"] != seat:
                    continue
                turn = row["turn"]
                policy = row["policy"]
                if policy["globalFeatures"][2] != 1:
                    continue
                if policy["globalFeatures"][1:6] == [2, 1, 1, 0, 0]:
                    first_main.setdefault(turn, policy)
                if action["type"] == "EndTurn":
                    end_turn[turn] = policy
                decisions[turn].append(row)

            for turn, before in first_main.items():
                if turn not in end_turn:
                    continue
                coverage[bot]["complete_main_to_end"] += 1
                own = len(board(before, 0))
                enemy = len(board(before, 1))
                if own > 1 or own >= enemy:
                    continue
                coverage[bot]["outnumbered_main"] += 1
                finish = len(board(end_turn[turn], 0))
                next_main = first_main.get(turn + 2)
                following = len(board(next_main, 0)) if next_main else None
                actions = [r["action"] for r in decisions[turn]]
                summons = [a for a in actions if a["type"] == "SummonMonster"]
                if following is None and winner in (-1, seat):
                    continue  # The next Main was unobserved without a loss to count as failure.
                outcome = bool(summons and finish > own and following)
                coverage[bot]["outnumbered_with_known_outcome"] += 1
                coverage[bot]["rebuilt_and_kept_monster"] += outcome
                start_has_summon = any(a["features"][0] == 4 for a in before["legalActions"])
                tactics = ["summon_legal_at_start" if start_has_summon else "no_summon_at_start"]
                if summons:
                    first_summon = actions.index(summons[0])
                    tactics += [f"summons_{min(len(summons), 3)}" + ("_or_more" if len(summons) >= 3 else ""),
                                f"first_summon_{summons[0]['position'].lower()}"]
                    if any(a["type"] in ("ActivateCard", "ActivateNormalSpell", "ResolveTriggeredEffect")
                           for a in actions[:first_summon]):
                        tactics.append("effect_before_first_summon")
                    if any(a["type"] == "AllocateEnergy" for a in actions[first_summon + 1:]):
                        tactics.append("allocation_after_first_summon")
                if not summons:
                    tactics.append("summons_0")
                for tactic in tactics:
                    for subset in ("both", f"deck_{deck}"):
                        patterns[bot, subset, tactic].update({"turns": 1, "rebuilt": int(outcome)})
                if bot == "Hard" and outcome:
                    rows = learnable_steps(decisions[turn])
                    if rows:
                        ready.append({"match": match, "seed": seed, "deck": deck, "turn": turn,
                                      "own_before": own, "enemy_before": enemy, "own_end": finish,
                                      "own_next_main": following, "tactics": tactics, "decisions": rows})
    if verified_hard_replays != 64:
        raise ValueError("Expected the 64 verified games against Hard")
    return coverage, patterns, ready


def encode_turns(turns, spec):
    rows = []
    for turn_index, turn in enumerate(turns):
        samples = turn["decisions"]
        for step in samples:
            context, actions = encode(step["policy"], spec)
            rows.append((context, actions, step["selectedActionIndex"], turn_index, 1 / len(samples), step["action"]["type"]))
    return rows


def collate(rows):
    return (*collate_policy_batch([r[:3] for r in rows]), [r[3] for r in rows],
            torch.tensor([r[4] for r in rows]), [r[5] for r in rows])


@torch.inference_mode()
def measure(model, rows):
    model.eval()
    by_turn = defaultdict(list)
    by_type = defaultdict(Counter)
    for context, actions, mask, targets, turns, _, types in DataLoader(rows, BATCH, collate_fn=collate):
        chosen = model(context, actions, mask).argmax(dim=1)
        for turn, hit, action_type in zip(turns, (chosen == targets).tolist(), types, strict=True):
            by_turn[turn].append(hit)
            by_type[action_type]["samples"] += 1
            by_type[action_type]["hits"] += hit
    return {"turns": len(by_turn), "decisions": len(rows), "turn_average_top1": mean(mean(values) for values in by_turn.values()),
            "by_action": dict(by_type)}


def fit(model, rows, anchor, spec):
    optimizer = torch.optim.AdamW(model.parameters(), lr=1e-4, weight_decay=1e-4)
    original = JsonlPolicyDataset(anchor / "train.jsonl", spec)
    for epoch in range(EPOCHS):
        seed = SEED + epoch
        batches = DataLoader(rows, BATCH, shuffle=True, generator=torch.Generator().manual_seed(seed), collate_fn=collate)
        reference = make_loader(limit_dataset(original, len(rows), seed), BATCH, True, seed, 0)
        model.train()
        for batch, original_batch in zip(batches, reference, strict=True):
            c, a, m, y, _, weight, _ = batch
            c0, a0, m0, y0 = original_batch
            imitation = F.cross_entropy(model(c, a, m), y, reduction="none")
            loss = (imitation * weight).sum() / weight.sum() + F.cross_entropy(model(c0, a0, m0), y0)
            optimizer.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1)
            optimizer.step()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path("SimulationResults/LearnedFundamentals/board-rebuild-v1"))
    parser.add_argument("--audit-only", action="store_true")
    args = parser.parse_args()
    output = args.output
    if output.exists():
        raise ValueError(f"Output already exists: {output}")
    torch.set_num_threads(4)
    torch.use_deterministic_algorithms(True)
    base = Path("SimulationResults")
    parent = base / "LearnedReward/v1/candidate"
    export = read_json(parent / "export.json")
    spec = export["featureSpec"]
    if (export["dataset"] != "full_game_reward_v1" or spec["encoder_version"] != 1 or
            sha256(parent / "best.pt") != export["checkpointSha256"] or
            sha256(parent / "learned-policy-v1.bin") != export["artifactSha256"]):
        raise ValueError("Expected frozen Reward v1")
    collection = base / "LearnedReward/v3/verified-collection.json"
    coverage, patterns, turns = collect_turns(collection, export["artifactSha256"])
    output.mkdir(parents=True)
    audit = {"coverage": coverage, "patterns": [{"bot": bot, "deck": deck, "tactic": tactic, **counts}
                                               for (bot, deck, tactic), counts in sorted(patterns.items())]}
    (output / "turn-audit.json").write_text(json.dumps(audit, indent=2), encoding="utf-8")
    print(json.dumps({"coverage": coverage, "demonstration_turns": len(turns)}), flush=True)
    if args.audit_only:
        return

    selected = read_json(base / "TrainingRuns/rules-v6-imitation_20261119_083127/selection.json")
    original, = [row for row in selected["selected"] if row["dataset"] == "mixed_hard_normal"]
    anchor = dataset_files(original, "feature_spec.json", "train.jsonl", "validation.jsonl")
    seeds = sorted({turn["seed"] for turn in turns})
    used = read_json(anchor / "training_manifest.json")
    if len(seeds) != 16 or set(seeds) & {s for split in ("train", "validation", "test") for s in used[f"{split}_seeds"]}:
        raise ValueError("Expected 16 seeds separate from the prior imitation dataset")
    holdout = set(seeds[::3])
    train = [turn for turn in turns if turn["seed"] not in holdout]
    validation = [turn for turn in turns if turn["seed"] in holdout]
    if any({t["deck"] for t in split} != {0, 1} for split in (train, validation)):
        raise ValueError("Both decks are required in each split")
    encoded_train = encode_turns(train, spec)
    encoded_validation = encode_turns(validation, spec)
    state = torch.load(parent / "best.pt", map_location="cpu", weights_only=True)
    model = new_model(spec, spec, state)
    legacy = make_loader(limit_dataset(JsonlPolicyDataset(anchor / "validation.jsonl", spec), 1024, SEED), 128, False, SEED, 0)
    before = {"rebuild": measure(model, encoded_validation), "anchor": run_epoch(model, legacy, "cpu")}
    fit(model, encoded_train, anchor, spec)
    after = {"rebuild": measure(model, encoded_validation), "anchor": run_epoch(model, legacy, "cpu")}
    gain = after["rebuild"]["turn_average_top1"] - before["rebuild"]["turn_average_top1"]
    passed = gain >= 0.05 and after["anchor"]["top1"] >= before["anchor"]["top1"] - 0.02
    report = {"train_turns": len(train), "train_decisions": len(encoded_train), "held_out_seeds": sorted(holdout),
              "before": before, "after": after, "gain": gain, "passed": passed}
    (output / "report.json").write_text(json.dumps(report, indent=2, allow_nan=False), encoding="utf-8")
    if passed:
        candidate = output / "candidate"
        candidate.mkdir()
        torch.save(model.state_dict(), candidate / "best.pt")
        artifact = write_policy_artifact(model, spec, (6, 4, 3), candidate)
        fixtures = [parity_fixture(model, spec, row["policy"], row["source"]) for row in read_json(parent / "parity.json")]
        (candidate / "parity.json").write_text(json.dumps(fixtures, allow_nan=False), encoding="utf-8")
        manifest = {"dataset": "learned_board_rebuild_v1", "epoch": EPOCHS, "artifactVersion": 1,
                    "artifactSha256": sha256(artifact), "checkpointSha256": sha256(candidate / "best.pt"),
                    "baselineSha256": export["artifactSha256"], "featureSpec": spec}
        (candidate / "export.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(json.dumps(report, allow_nan=False), flush=True)


if __name__ == "__main__":
    main()
