"""Fresh-match DMC from the submitted trainer, using one row per accepted choice."""
from pathlib import Path
import json

import numpy as np
import torch
from torch.nn import functional as F

from action_features import encode
from assess_attack_readiness import readiness_cases
from export_learned_policy import parity_fixture, write_policy_artifact
from fundamentals_replay import certain_wins, read_games
from policy_model import ActionScorer
from train_imitation import read_json, sha256
from train_learned_dmc import write_report


HIDDEN = [256, 128]
TAU = 0.25
WINDOW = 300_000
BATCH = 512
VERSIONS = (6, 4, 3)
LESSON_WEIGHT = 0.1


def missed_lethal(policy, outcome, side, choice, spec, encoded=None):
    wins = certain_wins(policy)
    won_now = outcome["terminated"] and outcome[f"reward{side}"] == 1
    if choice in wins:
        if not won_now:
            raise ValueError("A certified lethal attack did not win immediately")
        return None
    if not wins or won_now:
        return None
    context, actions = encoded if encoded is not None else encode(policy, spec)
    worse = np.asarray(context + actions[choice], dtype=np.float16)
    for index in wins:
        better = np.asarray(context + actions[index], dtype=np.float16)
        if not np.array_equal(better, worse):
            return better, worse
    return None


def readiness_lessons(game, spec):
    for key, kind, policy, preferred, rejected in readiness_cases(game):
        match, seed, _, _, sequence, _, choice, attacked = key
        if kind != "observed_early_battle" or attacked or choice not in rejected:
            continue
        context, actions = encode(policy, spec)
        worse = np.asarray(context + actions[choice], dtype=np.float16)
        for index in preferred:
            better = np.asarray(context + actions[index], dtype=np.float16)
            if not np.array_equal(better, worse):
                yield better, worse, seed, match, sequence
                break


def game_samples(path, match, spec, lessons=None, epsilon=None, readiness=False):
    with path.open(encoding="utf-8-sig") as stream:
        header = json.loads(next(stream))
        if (header["record"] != "start" or not header["detailed"] or header["aiSchema"] != VERSIONS[2]
                or any(header[key] != match[key] for key in ("matchId", "seed", "bot0", "bot1"))):
            raise ValueError(f"Unexpected detailed trace header: {path}")
        sides = {side for side in (0, 1) if header[f"bot{side}"] in ("LearnedTrain", "Learned")}
        for side in (0, 1):
            if epsilon is not None and side in sides:
                if header["botProfiles"][side].get("epsilonGreedyExploration") != epsilon:
                    raise ValueError(f"Expected epsilon-greedy exploration in {path}")
            if header[f"bot{side}"] == "Hard":
                profile = header["botProfiles"][side]
                if profile["iterations"] != 96 or profile["learnedRootRanking"]:
                    raise ValueError(f"Expected standard Hard in {path}")
        pending = None
        result = None
        readiness_steps = []
        for line in stream:
            row = json.loads(line)
            if row["record"] == "attempt":
                pending = row
            elif row["record"] == "accepted":
                if pending is None or pending["sequence"] != row["sequence"]:
                    raise ValueError(f"Unmatched accepted action: {path}:{row['sequence']}")
                side = pending["action"]["player"]
                if readiness and side in sides and not pending["automatic"]:
                    policy = json.loads(pending["policyInputJson"])
                    readiness_steps.append({**pending, "policy": policy, "result": row})
                if side in sides and not pending["automatic"] and len(pending["legalActions"]) > 1:
                    if not readiness:
                        policy = json.loads(pending["policyInputJson"])
                    context, actions = encode(policy, spec)
                    choice = pending["selectedActionIndex"]
                    if not 0 <= choice < len(actions) or len(actions) != len(pending["legalActions"]):
                        raise ValueError(f"Invalid chosen candidate: {path}:{row['sequence']}")
                    if lessons is not None and not readiness:
                        pair = missed_lethal(policy, row, side, choice, spec, (context, actions))
                        if pair is not None:
                            lessons.append((*pair, match["seed"], match["matchId"], row["sequence"]))
                    winner = match["winner"]
                    yield np.asarray(context + actions[choice], dtype=np.float16), (0 if winner < 0 else 1 if side == winner else -1)
                pending = None
            elif row["record"] == "end":
                result = row["result"]
        if pending is not None or result is None or any(result[key] != match[key] for key in ("status", "winner", "actions")):
            raise ValueError(f"Detailed trace did not complete consistently: {path}")
        if readiness:
            side = match["leg"]
            game = (match["matchId"], match["seed"], side, match[f"bot{1-side}"],
                    None, match["winner"], readiness_steps)
            lessons.extend(readiness_lessons(game, spec))


def lesson_columns(lessons, width):
    return {
        "preferred": np.asarray([row[0] for row in lessons], np.float16).reshape(-1, width),
        "rejected": np.asarray([row[1] for row in lessons], np.float16).reshape(-1, width),
        "lesson_seeds": np.asarray([row[2] for row in lessons], np.int64),
        "lesson_matches": np.asarray([row[3] for row in lessons], dtype=str),
        "lesson_sequences": np.asarray([row[4] for row in lessons], np.int64),
    }


def pack_verified_lessons(collection, destination, spec, readiness=False):
    if destination.exists():
        return
    receipt = read_json(collection)
    lessons = []
    for game in read_games(collection, receipt["policySha256"]):
        if readiness:
            lessons.extend(readiness_lessons(game, spec))
            continue
        match, seed, side, _, _, _, steps = game
        for step in steps:
            if step["action"]["player"] != side or len(step["legalActions"]) < 2:
                continue
            pair = missed_lethal(step["policy"], step["result"], side, step["selectedActionIndex"], spec)
            if pair is not None:
                lessons.append((*pair, seed, match, step["sequence"]))
    temporary = destination.with_suffix(".tmp.npz")
    np.savez_compressed(temporary, **lesson_columns(lessons, spec["context_size"] + spec["action_size"]))
    temporary.replace(destination)
    kind = "attack-readiness" if readiness else "missed-lethal"
    print(f"Packed {len(lessons):,} {kind} lessons from verified replays", flush=True)


def ingest(run, destination, spec, epsilon=None, readiness=False):
    if destination.exists():
        return
    features, rewards, seeds = [], [], []
    lessons = [] if epsilon is not None or readiness else None
    with (run / "matches.jsonl").open(encoding="utf-8-sig") as stream:
        for line in stream:
            match = json.loads(line)
            if match["status"] != "Finished":
                continue
            if match["winner"] not in (-1, 0, 1) or match["trace"] != f"{match['matchId']}.jsonl":
                raise ValueError(f"Missing complete match data: {match['matchId']}")
            for features_row, reward in game_samples(run / "traces" / match["trace"], match, spec,
                                                    lessons, epsilon, readiness):
                features.append(features_row)
                rewards.append(reward)
                seeds.append(match["seed"])
    if not features:
        raise ValueError(f"No training samples found in {run}")
    temporary = destination.with_suffix(".tmp.npz")
    ranking = lesson_columns(lessons, len(features[0])) if lessons is not None else {}
    np.savez(temporary, features=np.stack(features), rewards=np.asarray(rewards, np.int8),
             seeds=np.asarray(seeds, np.int64), **ranking)
    temporary.replace(destination)
    print(f"Ingested {len(seeds):,} accepted choices from {run.name}", flush=True)


def load_buffers(paths):
    selected, total = [], 0
    for path in reversed(paths):
        with np.load(path, allow_pickle=False) as data:
            take = min(WINDOW - total, len(data["seeds"]))
            selected.append(tuple(data[key][-take:] for key in ("features", "rewards", "seeds")))
        total += take
        if total >= WINDOW:
            break
    features, rewards, seeds = (np.concatenate(column) for column in zip(*selected, strict=True))
    # The launcher schedules the same seed on both sides, decks and opponents.
    validation = seeds % 5 == 1
    if not validation.any() or validation.all():
        raise ValueError("DMC requires separate training and validation seeds")
    return features, rewards, validation, np.unique(seeds[~validation]).tolist(), np.unique(seeds[validation]).tolist()


def train(paths, output, imitation, epochs, initial=None, lesson_paths=(), *,
          lesson_kind="missed_certified_lethal", lesson_weight=LESSON_WEIGHT, batch_size=BATCH, fixed_epochs=False):
    export = read_json(imitation / "export.json")
    spec = export["featureSpec"]
    torch.manual_seed(20261201)
    torch.set_num_threads(4)
    rng = np.random.default_rng(20261201)
    lesson_rng = np.random.default_rng(20261202)
    x, y, held_out, training_seeds, validation_seeds = load_buffers(paths)
    train_rows, val_rows = np.flatnonzero(~held_out), np.flatnonzero(held_out)
    if lesson_paths:
        lesson_buffers = []
        sources = {}
        for path in lesson_paths:
            with np.load(path, allow_pickle=False) as data:
                lesson_buffers.append(tuple(data[key] for key in ("preferred", "rejected", "lesson_seeds")))
                sources[str(path)] = len(data["lesson_seeds"])
        preferred, rejected, lesson_seeds = (
            np.concatenate(column) for column in zip(*lesson_buffers, strict=True)
        )
        lesson_train = np.flatnonzero(lesson_seeds % 5 != 1)
        lesson_val = np.flatnonzero(lesson_seeds % 5 == 1)
        if len(np.unique(lesson_seeds[lesson_train])) < 2 or not len(lesson_val):
            raise ValueError(f"{lesson_kind} lessons need multiple training seeds and a held-out seed")
    model = ActionScorer(spec["context_size"], spec["action_size"], HIDDEN)
    initial_hash = None
    if initial is not None:
        previous = read_json(initial / "export.json")
        checkpoint = initial / "best.pt"
        initial_hash = sha256(checkpoint)
        if (previous["checkpointSha256"] != initial_hash or previous["featureSpec"] != spec
                or previous["hiddenSizes"] != HIDDEN):
            raise ValueError(f"Expected a compatible 256/128 DMC checkpoint: {checkpoint}")
        model.load_state_dict(torch.load(checkpoint, map_location="cpu", weights_only=True))
    optimizer = torch.optim.AdamW(model.parameters(), lr=3e-4, weight_decay=1e-5)
    updates_per_epoch = (len(train_rows) + batch_size - 1) // batch_size
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, epochs * updates_per_epoch)
    out = {"hidden_sizes": HIDDEN, "tau": TAU, "train_seeds": training_seeds, "validation_seeds": validation_seeds,
           "train_decisions": len(train_rows), "validation_decisions": len(val_rows), "epochs": [],
           "initial_checkpoint_sha256": initial_hash, "batch_size": batch_size, "updates_per_epoch": updates_per_epoch}
    if lesson_paths:
        out["lessons"] = {"kind": lesson_kind, "weight": lesson_weight, "sources": sources,
                          "train_pairs": len(lesson_train), "validation_pairs": len(lesson_val),
                          "train_seeds": np.unique(lesson_seeds[lesson_train]).tolist(),
                          "validation_seeds": np.unique(lesson_seeds[lesson_val]).tolist()}
    best, stale, best_epoch = float("inf"), 0, None
    prediction_constant = float(y[train_rows].mean())

    def loss(indices):
        scores = model.network(torch.from_numpy(x[indices].astype(np.float32))).flatten() * TAU
        return F.mse_loss(scores, torch.from_numpy(y[indices].astype(np.float32)))

    def lesson_differences(indices):
        good = model.network(torch.from_numpy(preferred[indices].astype(np.float32)))
        bad = model.network(torch.from_numpy(rejected[indices].astype(np.float32)))
        return good - bad

    if lesson_paths:
        with torch.inference_mode():
            out["lessons"]["initial_validation_accuracy"] = (lesson_differences(lesson_val) > 0).float().mean().item()

    output.mkdir(parents=True, exist_ok=True)
    for epoch in range(1, epochs + 1):
        model.train()
        order = rng.permutation(train_rows)
        for start in range(0, len(order), batch_size):
            optimizer.zero_grad(set_to_none=True)
            objective = loss(order[start:start + batch_size])
            if lesson_paths and lesson_weight:
                sample = lesson_rng.choice(lesson_train, min(64, len(lesson_train)), replace=False)
                objective = objective + lesson_weight * F.softplus(-lesson_differences(sample)).mean()
            objective.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1)
            optimizer.step()
            scheduler.step()
        model.eval()
        with torch.inference_mode():
            blocks = [val_rows[start:start + batch_size] for start in range(0, len(val_rows), batch_size)]
            mse = sum(loss(block).item() * len(block) for block in blocks) / len(val_rows)
            metrics = {"epoch": epoch, "mse": mse, "constant_mse": float(np.mean((y[val_rows] - prediction_constant) ** 2))}
            validation_loss = mse
            if lesson_paths:
                differences = lesson_differences(lesson_val)
                metrics["lesson_loss"] = F.softplus(-differences).mean().item()
                metrics["lesson_accuracy"] = (differences > 0).float().mean().item()
                validation_loss += lesson_weight * metrics["lesson_loss"]
                metrics["validation_loss"] = validation_loss
        out["epochs"].append(metrics)
        write_report(output / "training.json", out)
        print(f"DMC epoch {epoch}/{epochs} validation MSE {mse:.4f}", flush=True)
        if fixed_epochs and epoch < epochs:
            continue
        if fixed_epochs or validation_loss < best - 1e-5:
            best, stale, best_epoch = validation_loss, 0, epoch
            temporary = output / "best.tmp"
            torch.save(model.state_dict(), temporary)
            temporary.replace(output / "best.pt")
        else:
            stale += 1
            if stale >= 2:
                break
    model.load_state_dict(torch.load(output / "best.pt", map_location="cpu", weights_only=True))
    artifact = write_policy_artifact(model, spec, VERSIONS, output)
    fixtures = [parity_fixture(model, spec, row["policy"], row["source"]) for row in read_json(imitation / "parity.json")]
    write_report(output / "parity.json", fixtures)
    write_report(output / "export.json", {"dataset": "learned_fresh_dmc", "epoch": best_epoch, "artifactVersion": 1,
                 "featureSpec": spec, "hiddenSizes": HIDDEN, "tau": TAU, "artifactSha256": sha256(artifact),
                 "checkpointSha256": sha256(output / "best.pt")})
