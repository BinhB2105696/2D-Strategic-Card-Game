"""Fresh-match DMC from the submitted trainer, using one row per accepted choice."""
from pathlib import Path
import json

import numpy as np
import torch
from torch.nn import functional as F

from action_features import encode
from export_learned_policy import parity_fixture, write_policy_artifact
from policy_model import ActionScorer
from train_imitation import read_json, sha256
from train_learned_dmc import write_report


HIDDEN = [256, 128]
TAU = 0.25
WINDOW = 300_000
BATCH = 512
VERSIONS = (6, 4, 3)


def game_samples(path, match, spec):
    with path.open(encoding="utf-8-sig") as stream:
        header = json.loads(next(stream))
        if (header["record"] != "start" or not header["detailed"] or header["aiSchema"] != VERSIONS[2]
                or any(header[key] != match[key] for key in ("matchId", "seed", "bot0", "bot1"))):
            raise ValueError(f"Unexpected detailed trace header: {path}")
        sides = {side for side in (0, 1) if header[f"bot{side}"] in ("LearnedTrain", "Learned")}
        for side in (0, 1):
            if header[f"bot{side}"] == "Hard":
                profile = header["botProfiles"][side]
                if profile["iterations"] != 96 or profile["learnedRootRanking"]:
                    raise ValueError(f"Expected standard Hard in {path}")
        pending = None
        result = None
        for line in stream:
            row = json.loads(line)
            if row["record"] == "attempt":
                pending = row
            elif row["record"] == "accepted":
                if pending is None or pending["sequence"] != row["sequence"]:
                    raise ValueError(f"Unmatched accepted action: {path}:{row['sequence']}")
                side = pending["action"]["player"]
                if side in sides and not pending["automatic"] and len(pending["legalActions"]) > 1:
                    policy = json.loads(pending["policyInputJson"])
                    context, actions = encode(policy, spec)
                    choice = pending["selectedActionIndex"]
                    if not 0 <= choice < len(actions) or len(actions) != len(pending["legalActions"]):
                        raise ValueError(f"Invalid chosen candidate: {path}:{row['sequence']}")
                    winner = match["winner"]
                    yield np.asarray(context + actions[choice], dtype=np.float16), (0 if winner < 0 else 1 if side == winner else -1)
                pending = None
            elif row["record"] == "end":
                result = row["result"]
        if pending is not None or result is None or any(result[key] != match[key] for key in ("status", "winner", "actions")):
            raise ValueError(f"Detailed trace did not complete consistently: {path}")


def ingest(run, destination, spec):
    if destination.exists():
        return
    features, rewards, seeds = [], [], []
    with (run / "matches.jsonl").open(encoding="utf-8-sig") as stream:
        for line in stream:
            match = json.loads(line)
            if match["status"] != "Finished":
                continue
            if match["winner"] not in (-1, 0, 1) or match["trace"] != f"{match['matchId']}.jsonl":
                raise ValueError(f"Missing complete match data: {match['matchId']}")
            for features_row, reward in game_samples(run / "traces" / match["trace"], match, spec):
                features.append(features_row)
                rewards.append(reward)
                seeds.append(match["seed"])
    if not features:
        raise ValueError(f"No training samples found in {run}")
    temporary = destination.with_suffix(".tmp.npz")
    np.savez(temporary, features=np.stack(features), rewards=np.asarray(rewards, np.int8), seeds=np.asarray(seeds, np.int64))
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


def train(paths, output, imitation, epochs, initial=None):
    export = read_json(imitation / "export.json")
    spec = export["featureSpec"]
    torch.manual_seed(20261201)
    torch.set_num_threads(4)
    rng = np.random.default_rng(20261201)
    x, y, held_out, training_seeds, validation_seeds = load_buffers(paths)
    train_rows, val_rows = np.flatnonzero(~held_out), np.flatnonzero(held_out)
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
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, epochs * ((len(train_rows) + BATCH - 1) // BATCH))
    out = {"hidden_sizes": HIDDEN, "tau": TAU, "train_seeds": training_seeds, "validation_seeds": validation_seeds,
           "train_decisions": len(train_rows), "validation_decisions": len(val_rows), "epochs": [],
           "initial_checkpoint_sha256": initial_hash}
    best, stale, best_epoch = float("inf"), 0, None
    prediction_constant = float(y[train_rows].mean())

    def loss(indices):
        scores = model.network(torch.from_numpy(x[indices].astype(np.float32))).flatten() * TAU
        return F.mse_loss(scores, torch.from_numpy(y[indices].astype(np.float32)))

    output.mkdir(parents=True, exist_ok=True)
    for epoch in range(1, epochs + 1):
        model.train()
        order = rng.permutation(train_rows)
        for start in range(0, len(order), BATCH):
            optimizer.zero_grad(set_to_none=True)
            loss(order[start:start + BATCH]).backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1)
            optimizer.step()
            scheduler.step()
        model.eval()
        with torch.inference_mode():
            blocks = [val_rows[start:start + BATCH] for start in range(0, len(val_rows), BATCH)]
            mse = sum(loss(block).item() * len(block) for block in blocks) / len(val_rows)
        out["epochs"].append({"epoch": epoch, "mse": mse, "constant_mse": float(np.mean((y[val_rows] - prediction_constant) ** 2))})
        write_report(output / "training.json", out)
        print(f"DMC epoch {epoch}/{epochs} validation MSE {mse:.4f}", flush=True)
        if mse < best - 1e-5:
            best, stale, best_epoch = mse, 0, epoch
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
