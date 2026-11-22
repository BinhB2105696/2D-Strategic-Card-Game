"""Offline action-ranking pilot with a frozen Reward v1 branch and tactical replay labels."""
from collections import Counter
from pathlib import Path

import torch
from torch import nn
from torch.nn import functional as F
from torch.utils.data import DataLoader

from export_learned_policy import dataset_files, parity_fixture, write_policy_artifact
from fundamentals_replay import extract
from policy_model import ActionScorer
from train_imitation import JsonlPolicyDataset, limit_dataset, make_loader, read_json, run_epoch, sha256
from train_learned_dmc import write_report
from train_learned_fundamentals import encode_lessons, lesson_batch, measure, new_model


SEED = 20261121
EPOCHS = 8
BATCH = 32


class AnchoredScorer(nn.Module):
    def __init__(self, spec, weights):
        super().__init__()
        self.base = new_model(spec, spec, weights).requires_grad_(False)
        self.adjustment = new_model(spec, spec, weights)
        with torch.no_grad():
            self.adjustment.network[-1].weight.zero_()
            self.adjustment.network[-1].bias.zero_()

    def forward(self, context, actions, legal):
        return self.base(context, actions, legal) + self.adjustment(context, actions, legal)

    @torch.no_grad()
    def merged(self, spec):
        model = ActionScorer(spec["context_size"], spec["action_size"], [256, 128])
        base, adjustment = self.base.network, self.adjustment.network
        model.network[0].weight.copy_(torch.cat((base[0].weight, adjustment[0].weight)))
        model.network[0].bias.copy_(torch.cat((base[0].bias, adjustment[0].bias)))
        model.network[2].weight.copy_(torch.block_diag(base[2].weight, adjustment[2].weight))
        model.network[2].bias.copy_(torch.cat((base[2].bias, adjustment[2].bias)))
        model.network[4].weight.copy_(torch.cat((base[4].weight, adjustment[4].weight), dim=1))
        model.network[4].bias.copy_(base[4].bias + adjustment[4].bias)
        return model.eval()


def train_epoch(model, lessons, anchors, optimizer, epoch):
    generator = torch.Generator().manual_seed(SEED + epoch)
    loader = DataLoader(lessons, batch_size=BATCH, shuffle=True, generator=generator, collate_fn=lesson_batch)
    anchor_loader = make_loader(limit_dataset(anchors, len(lessons), SEED + epoch), BATCH, True, SEED + epoch, 0)
    frequencies = Counter(row[3] for row in lessons)
    model.train()
    for (c, a, m, targets, skills), (c0, a0, m0, _) in zip(loader, anchor_loader, strict=True):
        scores = model(c, a, m)
        objective = scores.logsumexp(dim=1) - scores.masked_fill(~targets, -torch.inf).logsumexp(dim=1)
        weights = torch.tensor([frequencies[skill] ** -0.5 for skill in skills])
        with torch.no_grad():
            teacher = model.base(c0, a0, m0).softmax(dim=1)
        student = model(c0, a0, m0).log_softmax(dim=1).masked_fill(~m0, 0)
        preserve = F.kl_div(student, teacher, reduction="batchmean")
        loss = (weights * objective).sum() / weights.sum() + 4 * preserve
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        torch.nn.utils.clip_grad_norm_(model.adjustment.parameters(), 1.0)
        optimizer.step()


@torch.inference_mode()
def compare(model, baseline, loader):
    model.eval()
    same = count = 0
    max_error = 0.0
    for context, actions, legal, _ in loader:
        left, right = model(context, actions, legal), baseline(context, actions, legal)
        same += int((left.argmax(dim=1) == right.argmax(dim=1)).sum())
        count += len(context)
        max_error = max(max_error, float((left[legal] - right[legal]).abs().max()))
    return {"agreement": same / count, "max_logit_error": max_error}


def main():
    root = Path(__file__).resolve().parents[2] / "SimulationResults"
    parent = root / "LearnedReward/v1/candidate"
    output = root / "LearnedDmc/rank-anchor-v1"
    if output.exists():
        raise FileExistsError(output)
    torch.manual_seed(SEED)
    torch.set_num_threads(4)
    torch.use_deterministic_algorithms(True)
    export = read_json(parent / "export.json")
    spec = export["featureSpec"]
    weights = parent / "best.pt"
    if (sha256(weights) != export["checkpointSha256"]
            or sha256(parent / "learned-policy-v1.bin") != export["artifactSha256"]):
        raise ValueError("Expected the frozen Reward v1 policy and checkpoint")
    selection = read_json(root / "TrainingRuns/rules-v6-imitation_20261119_083127/selection.json")
    mixed, = [record for record in selection["selected"] if record["dataset"] == "mixed_hard_normal"]
    anchor = dataset_files(mixed, "feature_spec.json", "train.jsonl", "validation.jsonl")
    if read_json(anchor / "feature_spec.json") != spec:
        raise ValueError("Anchor feature specification changed")

    collection = root / "LearnedReward/v3/verified-collection.json"
    _, _, raw = extract(collection, export["artifactSha256"])
    seeds = sorted({row[0] for row in raw})
    anchor_manifest = read_json(anchor / "training_manifest.json")
    if len(seeds) != 16 or set(seeds) & {s for part in ("train", "validation", "test") for s in anchor_manifest[f"{part}_seeds"]}:
        raise ValueError("Expected 16 tactical seeds distinct from the imitation datasets")
    held_out = set(seeds[::4])
    train = encode_lessons([row for row in raw if row[0] not in held_out], spec)
    validation_rows = [row for row in raw if row[0] in held_out]
    validation = encode_lessons(validation_rows, spec)
    reference = make_loader(limit_dataset(JsonlPolicyDataset(anchor / "validation.jsonl", spec), 1024, SEED),
                            128, False, SEED, 0)
    anchors = JsonlPolicyDataset(anchor / "train.jsonl", spec)
    model = AnchoredScorer(spec, torch.load(weights, map_location="cpu", weights_only=True))
    baseline = {"lessons": measure(model.base, validation), "anchor": run_epoch(model.base, reference, "cpu")}
    identity = compare(model.merged(spec), model.base, reference)
    if identity["agreement"] != 1 or identity["max_logit_error"] > 1e-5:
        raise ValueError(f"The initial 256/128 scorer did not preserve Reward v1: {identity}")
    report = {"collection": str(collection), "train_seeds": sorted(set(seeds) - held_out),
              "validation_seeds": sorted(held_out), "train_choices": len(train), "initial_identity": identity,
              "baseline": baseline, "epochs": [], "selected_epoch": None}
    output.mkdir(parents=True)
    optimizer = torch.optim.AdamW(model.adjustment.parameters(), lr=1e-4)
    best_model, best_hits = None, baseline["lessons"]["all"]["hits"]
    for epoch in range(1, EPOCHS + 1):
        train_epoch(model, train, anchors, optimizer, epoch)
        lessons = measure(model, validation)
        anchor_scores = run_epoch(model, reference, "cpu")
        preservation = compare(model, model.base, reference)["agreement"]
        hits = lessons["all"]["hits"]
        eligible = (hits >= baseline["lessons"]["all"]["hits"] + 4
                    and lessons["lethal"]["hits"] >= baseline["lessons"]["lethal"]["hits"]
                    and anchor_scores["top1"] >= baseline["anchor"]["top1"] - 0.01 and preservation >= 0.98)
        report["epochs"].append({"epoch": epoch, "lessons": lessons, "anchor": anchor_scores,
                                 "agreement": preservation, "eligible": eligible})
        if eligible and hits > best_hits:
            best_hits, best_model = hits, model.merged(spec)
            merged = compare(best_model, model, reference)
            if merged["agreement"] != 1 or merged["max_logit_error"] > 1e-5:
                raise ValueError(f"Merged policy scores diverged: {merged}")
            report["selected_epoch"] = epoch
        print(f"Epoch {epoch}: {hits}/{len(validation)} lesson hits, {preservation:.2%} Reward v1 agreement", flush=True)
    if best_model is not None:
        candidate = output / "candidate"
        candidate.mkdir()
        torch.save(best_model.state_dict(), candidate / "best.pt")
        artifact = write_policy_artifact(best_model, spec, (6, 4, 3), candidate)
        fixtures = [parity_fixture(best_model, spec, row["policy"], row["source"]) for row in read_json(parent / "parity.json")]
        fixtures += [parity_fixture(best_model, spec, policy, f"{match}:{seq}") for _, _, _, policy, _, match, seq in validation_rows[:12]]
        write_report(candidate / "parity.json", fixtures)
        write_report(candidate / "export.json", {"dataset": "learned_rank_anchor_v1", "featureSpec": spec,
                     "artifactVersion": 1, "epoch": report["selected_epoch"], "hiddenSizes": [256, 128],
                     "baselineSha256": export["artifactSha256"], "artifactSha256": sha256(artifact),
                     "checkpointSha256": sha256(candidate / "best.pt")})
    write_report(output / "report.json", report)
    print(f"Ranking pilot finished: {output / 'report.json'}", flush=True)


if __name__ == "__main__":
    main()
