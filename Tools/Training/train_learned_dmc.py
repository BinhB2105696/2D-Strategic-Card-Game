"""Offline Deep Monte Carlo pilot on the replay-verified Reward v3 collection."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import time

import torch
from torch.nn import functional as F
from torch.utils.data import TensorDataset

from action_features import encode
from export_learned_policy import dataset_files, parity_fixture, write_policy_artifact
from fundamentals_replay import read_games
from train_imitation import JsonlPolicyDataset, limit_dataset, make_loader, read_json, run_epoch, sha256
from train_learned_fundamentals import new_model


SEED = 20261121
TAU = 0.25
EPOCHS = 6
PATIENCE = 2
BATCH = 256
VERSIONS = (6, 4, 3)


def collect(collection, policy_hash, spec, smoke):
    groups = defaultdict(list)
    training_seeds, validation_seeds = set(), set()
    games = Counter()
    return_counts = Counter()
    started = time.monotonic()
    run = Path(read_json(collection)["runDirectory"])
    first_seed = read_json(run / "run.json")["config"]["firstSeed"]
    for number, (match, seed, learner, opponent, deck, winner, steps) in enumerate(
            read_games(collection, policy_hash), 1):
        offset = seed - first_seed
        subset = "validation" if offset % 4 == 0 else "train"
        if not smoke or offset in (0, 1):
            samples = [row for row in steps if row["action"]["player"] == learner
                       and len(row["policy"]["legalActions"]) > 1]
            if not samples or winner not in (-1, 0, 1):
                raise ValueError(f"Missing verified learner decisions or result: {match}")
            (training_seeds if subset == "train" else validation_seeds).add(seed)
            games[subset, opponent, deck] += 1
            reward = 0 if winner == -1 else 1 if winner == learner else -1
            return_counts[subset, opponent, reward] += 1
            for row in samples:
                context, actions = encode(row["policy"], spec)
                # The shared scorer scores each action independently, so the unchosen features are unnecessary here.
                chosen = actions[row["selectedActionIndex"]]
                groups[subset, opponent].append((torch.tensor(context + chosen), reward, 1 / len(samples)))
        if number % 48 == 0:
            print(f"Checked {number}/192 replays ({time.monotonic() - started:.0f}s)", flush=True)

    expected_sets = (1, 1) if smoke else (12, 4)
    opponents = ("Easy", "Normal", "Hard")
    if ((len(training_seeds), len(validation_seeds)) != expected_sets or training_seeds & validation_seeds
            or any(games[split, opponent, deck] != 2 * len(seeds)
                   for split, seeds in (("train", training_seeds), ("validation", validation_seeds))
                   for opponent in opponents for deck in (0, 1))):
        raise ValueError("Unexpected number of replay-verified games in the seed split")
    details = {split: {"seeds": sorted(seeds), "opponents": {
        opponent: {"games": sum(games[split, opponent, deck] for deck in (0, 1)),
                   "decisions": len(groups[split, opponent]),
                   "wins_draws_losses": [return_counts[split, opponent, result] for result in (1, 0, -1)]}
        for opponent in opponents}} for split, seeds in (("train", training_seeds), ("validation", validation_seeds))}
    return groups, details


def tensors(samples):
    features, rewards, weights = zip(*samples, strict=True)
    return TensorDataset(torch.stack(features), torch.tensor(rewards, dtype=torch.float32), torch.tensor(weights))


@torch.inference_mode()
def measure(model, validation, constants):
    model.eval()
    results = {}
    for opponent, (features, rewards, weights) in validation.items():
        predicted = torch.cat([model.network(batch).flatten() * TAU for batch in features.split(BATCH)])
        mse = ((predicted - rewards).square() * weights).sum() / weights.sum()
        constant_mse = ((constants[opponent] - rewards).square() * weights).sum() / weights.sum()
        results[opponent] = {"mse": float(mse), "constant_mse": float(constant_mse)}
    results["mean_mse"] = sum(record["mse"] for record in results.values()) / len(validation)
    return results


def train_epoch(model, data, anchor, optimizer, epoch):
    model.train()
    rng = torch.Generator().manual_seed(SEED + epoch)
    anchor_batches = make_loader(anchor, 64, True, SEED + epoch, 0)
    anchor_iter = iter(anchor_batches)
    for indices in torch.randperm(len(data), generator=rng).split(BATCH):
        reference = next(anchor_iter, None)
        if reference is None:
            anchor_iter = iter(anchor_batches)
            reference = next(anchor_iter)
        c, a, m, y = reference
        features, rewards, weights = data[indices]
        predictions = model.network(features).flatten() * TAU
        dmc = ((predictions - rewards).square() * weights).sum() / weights.sum()
        loss = dmc + 0.25 * F.cross_entropy(model(c, a, m), y)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), 1)
        optimizer.step()


def write_report(path, data):
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(data, indent=2, allow_nan=False), encoding="utf-8")
    temporary.replace(path)


def main():
    root = Path(__file__).resolve().parents[2] / "SimulationResults"
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--smoke", action="store_true", help="verify the workflow on two seeds; do not export")
    mode.add_argument("--fixed-epochs", action="store_true", help="run all six epochs; keep the export gate")
    parser.add_argument("--output", type=Path, help="new output directory")
    args = parser.parse_args()
    output = args.output or root / "LearnedDmc" / ("smoke" if args.smoke else "offline-r001")
    if output.exists():
        raise FileExistsError(f"Choose a new --output directory: {output}")
    torch.set_num_threads(4)
    torch.use_deterministic_algorithms(True)

    parent = root / "LearnedReward/v1/candidate"
    original = read_json(parent / "export.json")
    spec = original["featureSpec"]
    policy_hash = original["artifactSha256"]
    checkpoint = parent / "best.pt"
    if (original["dataset"] != "full_game_reward_v1" or spec["ai_schema"] != VERSIONS[2]
            or sha256(checkpoint) != original["checkpointSha256"] or sha256(parent / "learned-policy-v1.bin") != policy_hash):
        raise ValueError("Expected the frozen Reward v1 checkpoint and artifact")
    selected = read_json(root / "TrainingRuns/rules-v6-imitation_20261119_083127/selection.json")
    mixed, = [row for row in selected["selected"] if row["dataset"] == "mixed_hard_normal"]
    anchor = dataset_files(mixed, "feature_spec.json", "train.jsonl", "validation.jsonl")
    if read_json(anchor / "feature_spec.json") != spec:
        raise ValueError("The anchor and Reward v1 use different features")

    collection = root / "LearnedReward/v3/verified-collection.json"
    groups, split = collect(collection, policy_hash, spec, args.smoke)
    training = tensors([sample for (part, _), rows in groups.items() if part == "train" for sample in rows])
    validation = {opponent: tensors(rows).tensors for (part, opponent), rows in groups.items() if part == "validation"}
    constants = {opponent: sum(reward * weight for _, reward, weight in rows) / sum(weight for _, _, weight in rows)
                 for (part, opponent), rows in groups.items() if part == "train"}
    del groups
    model = new_model(spec, spec, torch.load(checkpoint, weights_only=True, map_location="cpu"))
    baseline = measure(model, validation, constants)
    anchor_train = limit_dataset(JsonlPolicyDataset(anchor / "train.jsonl", spec), 2048, SEED)
    anchor_val = limit_dataset(JsonlPolicyDataset(anchor / "validation.jsonl", spec), 1024, SEED)
    baseline_anchor = run_epoch(model, make_loader(anchor_val, 128, False, SEED, 0), "cpu")["top1"]
    optimizer = torch.optim.AdamW(model.parameters(), lr=1e-4, weight_decay=1e-5)

    output.mkdir(parents=True)
    report = {"status": "training", "smoke": args.smoke, "fixed_epochs": args.fixed_epochs,
              "baseline_sha256": policy_hash, "collection": str(collection),
              "tau": TAU, "split": split, "baseline": baseline, "baseline_anchor_top1": baseline_anchor, "epochs": []}
    path = output / "report.json"
    write_report(path, report)
    best_mse, best, stale = baseline["mean_mse"], None, 0
    for epoch in range(1, (1 if args.smoke else EPOCHS) + 1):
        start = time.monotonic()
        train_epoch(model, training, anchor_train, optimizer, epoch)
        metrics = measure(model, validation, constants)
        anchor_top1 = run_epoch(model, make_loader(anchor_val, 128, False, SEED, 0), "cpu")["top1"]
        record = {"epoch": epoch, "scores": metrics, "anchor_top1": anchor_top1,
                  "seconds": round(time.monotonic() - start, 2)}
        report["epochs"].append(record)
        write_report(path, report)
        print(f"Epoch {epoch}: mean MSE {metrics['mean_mse']:.4f} (v1 {baseline['mean_mse']:.4f}), "
              f"anchor {anchor_top1:.2%}, {record['seconds']:.1f}s", flush=True)
        hard = metrics["Hard"]
        if (metrics["mean_mse"] < best_mse - 1e-5 and hard["mse"] < min(baseline["Hard"]["mse"], hard["constant_mse"])
                and anchor_top1 >= baseline_anchor - 0.02):
            best_mse, stale = metrics["mean_mse"], 0
            best = (epoch, {key: value.clone() for key, value in model.state_dict().items()})
        else:
            stale += 1
            if stale >= PATIENCE and not args.fixed_epochs:
                break

    passed = best is not None and not args.smoke
    if passed:
        epoch, state = best
        candidate = output / "candidate"
        candidate.mkdir()
        torch.save(state, candidate / "best.pt")
        model.load_state_dict(state)
        artifact = write_policy_artifact(model, spec, VERSIONS, candidate)
        fixtures = [parity_fixture(model, spec, row["policy"], row["source"]) for row in read_json(parent / "parity.json")]
        (candidate / "parity.json").write_text(json.dumps(fixtures, allow_nan=False), encoding="utf-8")
        write_report(candidate / "export.json", {"dataset": "learned_dmc_offline_r001", "epoch": epoch,
                     "artifactVersion": 1, "featureSpec": spec, "baselineSha256": policy_hash,
                     "artifactSha256": sha256(artifact), "checkpointSha256": sha256(candidate / "best.pt")})
    report.update(status="completed", passed=passed, candidate_epoch=best[0] if passed else None)
    write_report(path, report)
    print(f"Offline {'gate passed' if passed else 'gate not passed' if not args.smoke else 'smoke complete'}: {path}")


if __name__ == "__main__":
    main()
