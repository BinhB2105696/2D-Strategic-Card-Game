"""Report confidence and error concentration for a selected policy checkpoint."""
import argparse
import json
import math
import re
from collections import defaultdict
from pathlib import Path

import torch
from torch.nn import functional as F

from action_features import encode
from policy_model import ActionScorer
from train_imitation import collate_policy_batch, verify_dataset


ACTION_NAMES = [
    "ResolveDrawStep", "ResolveEnergyRefreshStep", "AdvancePhase", "EndTurn",
    "SummonMonster", "AllocateEnergy", "ChangeBattlePosition", "Attack",
    "ActivateNormalSpell", "ActivateCard", "SetTrap", "PassResponse",
    "EnterEndPhase", "ResolveTriggeredEffect", "DeclineTriggeredEffect",
]


def percentile(values, fraction):
    ordered = sorted(values)
    return ordered[round((len(ordered) - 1) * fraction)]


def summarize(rows):
    count = len(rows)
    correct = [row for row in rows if row["correct"]]
    wrong = [row for row in rows if not row["correct"]]
    return {
        "samples": count,
        "loss": sum(row["nll"] for row in rows) / count,
        "top1": len(correct) / count,
        "top3": sum(row["top3"] for row in rows) / count,
        "mean_predicted_confidence": sum(row["confidence"] for row in rows) / count,
        "mean_confidence_when_correct": (sum(row["confidence"] for row in correct) / len(correct)) if correct else None,
        "mean_confidence_when_wrong": (sum(row["confidence"] for row in wrong) / len(wrong)) if wrong else None,
        "nll_p50": percentile([row["nll"] for row in rows], 0.50),
        "nll_p90": percentile([row["nll"] for row in rows], 0.90),
        "nll_p95": percentile([row["nll"] for row in rows], 0.95),
        "nll_p99": percentile([row["nll"] for row in rows], 0.99),
        "nll_max": max(row["nll"] for row in rows),
        "nll_at_least_5": sum(row["nll"] >= 5.0 for row in rows),
        "nll_at_least_10": sum(row["nll"] >= 10.0 for row in rows),
    }


def diagnose(dataset, checkpoint, split, batch_size=128):
    dataset_dir = Path(dataset).resolve()
    _, spec = verify_dataset(dataset_dir)
    saved = torch.load(checkpoint, map_location="cpu", weights_only=False)
    if saved["feature_spec"] != spec:
        raise ValueError("Checkpoint feature spec does not match the dataset")
    model = ActionScorer(spec["context_size"], spec["action_size"], saved["config"]["hidden_sizes"])
    model.load_state_dict(saved["model_state"])
    model.eval()

    rows, pending, metadata = [], [], []

    def flush():
        if not pending:
            return
        contexts, actions, mask, labels = collate_policy_batch(pending)
        with torch.no_grad():
            logits = model(contexts, actions, mask)
            log_probs = F.log_softmax(logits, dim=1)
            probabilities = log_probs.exp()
        for index, item in enumerate(metadata):
            label = labels[index].item()
            prediction = logits[index].argmax().item()
            candidate_count = item["candidate_count"]
            top = logits[index, :candidate_count].topk(min(3, candidate_count)).indices.tolist()
            rows.append({**item,
                         "nll": -log_probs[index, label].item(),
                         "confidence": probabilities[index, prediction].item(),
                         "selected_probability": probabilities[index, label].item(),
                         "correct": prediction == label,
                         "top3": label in top,
                         "predicted_action_type": item["candidate_action_types"][prediction],
                         "predicted_action_name": ACTION_NAMES[item["candidate_action_types"][prediction]]})
        pending.clear(); metadata.clear()

    split_path = dataset_dir / f"{split}.jsonl"
    with split_path.open("r", encoding="utf-8-sig") as stream:
        for line in stream:
            sample = json.loads(line)
            context, actions = encode(sample["policy"], spec)
            selected = int(sample["selected_action_index"])
            candidate_types = [int(action["features"][0]) for action in sample["policy"]["legalActions"]]
            match = re.search(r"(?:^|/)s(\d+)_", sample["episode"])
            action_type = candidate_types[selected]
            turn = round(float(sample["policy"]["globalFeatures"][0]) * 100)
            if turn <= 20:
                turn_band = "01-20"
            elif turn <= 40:
                turn_band = "21-40"
            elif turn <= 60:
                turn_band = "41-60"
            elif turn <= 80:
                turn_band = "61-80"
            else:
                turn_band = "81+"
            pending.append((context, actions, selected))
            metadata.append({
                "episode": sample["episode"], "sequence": sample["sequence"],
                "teacher": sample["teacher"], "deck": int(match.group(1)) if match else -1,
                "turn": turn, "turn_band": turn_band, "entity_count": len(sample["policy"]["entities"]),
                "selected_action_type": action_type, "selected_action_name": ACTION_NAMES[action_type],
                "candidate_count": len(actions), "candidate_action_types": candidate_types,
            })
            if len(pending) >= batch_size:
                flush()
    flush()
    if not rows or any(not math.isfinite(row["nll"]) for row in rows):
        raise ValueError("Diagnostics found no samples or non-finite loss")

    groups = {}
    for group_name, key in (("teacher", lambda row: row["teacher"]),
                            ("deck", lambda row: str(row["deck"])),
                            ("selected_action", lambda row: row["selected_action_name"]),
                            ("turn_band", lambda row: row["turn_band"]),
                            ("episode", lambda row: row["episode"]),
                            ("teacher_deck", lambda row: f'{row["teacher"]}/deck{row["deck"]}')):
        buckets = defaultdict(list)
        for row in rows:
            buckets[key(row)].append(row)
        groups[group_name] = {name: summarize(items) for name, items in sorted(buckets.items())}

    worst = sorted(rows, key=lambda row: row["nll"], reverse=True)[:20]
    for row in worst:
        row.pop("candidate_action_types", None)
    return {
        "schema": 1, "dataset": str(dataset_dir), "split": split,
        "checkpoint": str(Path(checkpoint).resolve()), "checkpoint_epoch": saved["epoch"],
        "overall": summarize(rows), "groups": groups, "worst_errors": worst,
        "caution": "Metadata is used only for diagnostics, not as model input. Test diagnostics are consumed baseline evidence, not tuning data.",
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dataset", required=True)
    parser.add_argument("--checkpoint", required=True)
    parser.add_argument("--split", choices=("train", "validation", "test"), required=True)
    parser.add_argument("--output", required=True)
    parser.add_argument("--batch-size", type=int, default=128)
    args = parser.parse_args()
    report = diagnose(args.dataset, args.checkpoint, args.split, args.batch_size)
    Path(args.output).write_text(json.dumps(report, indent=2), encoding="utf-8")
