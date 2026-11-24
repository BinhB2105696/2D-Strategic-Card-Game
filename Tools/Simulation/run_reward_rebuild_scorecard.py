"""Measure early Main decisions from Reward v1 replays and sampled paired continuations."""
import argparse
from collections import Counter, defaultdict
import csv
import ctypes
import json
import math
import msvcrt
from pathlib import Path
from statistics import mean
from threading import Event

from run_dmc_round import (BASELINE, ES_CONTINUOUS, ES_SYSTEM_REQUIRED, OPPONENTS, PROJECT,
                           RESULTS, RUNNER, config, load_matches, policy_path, read_json, run_batch,
                           run_batches, sha256, write_report)
from assess_attack_readiness import learner_rollout_games
from fundamentals_replay import board, read_games, records
from train_learned_rollout_pilot import MARGIN, stable_preferences


OUTPUT = RESULTS / "LearnedReward/board-rebuild-scorecard-v1"
RECEIPT = RESULTS / "LearnedReward/v3/verified-collection.json"
FIRST_SEED = 2026126101
SEEDS = 32
BLOCK_SEEDS = 4
DECKS = ((0, 0), (1, 1))
TYPES = {2: "leave_main", 4: "summon", 8: "effect", 9: "effect", 12: "leave_main"}
OPEN_MAIN = [2, 1, 1, 0, 0]


def kind(action):
    return TYPES.get(action["features"][0], "other")


def card_for(policy, index):
    entity = policy["legalActions"][index]["source"]
    return policy["entities"][entity]["cardId"] if entity >= 0 else None


def snapshot(policy, prefix):
    features = policy["globalFeatures"] if policy else None
    return {
        f"{prefix}_own_lp": round(features[6] * 1000) if features else None,
        f"{prefix}_enemy_lp": round(features[7] * 1000) if features else None,
        f"{prefix}_own_monsters": len(board(policy, 0)) if policy else None,
        f"{prefix}_enemy_monsters": len(board(policy, 1)) if policy else None,
        f"{prefix}_own_hand": round(features[14] * 10) if features else None,
        f"{prefix}_own_energy": round(features[8] * 5) if features else None,
    }


def compare(step):
    """Keep paired outcomes separate from the trajectory that was actually played."""
    label = step.get("learnerRolloutComparison")
    policy = step["policy"]
    chosen = step["selectedActionIndex"]
    legal = policy["legalActions"]
    if not label or label["status"] != "scored":
        return
    indices = label["legalIndices"]
    short = label["relativeScores"]
    long = label.get("longRelativeScores")
    targeted = label.get("comparisonMode") == "board-rebuild"
    if (not 2 <= len(indices) <= 3 or len(set(indices)) != len(indices)
            or any(type(i) is not int or not 0 <= i < len(legal) for i in indices)):
        raise ValueError(f"Invalid paired candidates at sequence {step['sequence']}")
    reference = indices[0]
    if targeted:
        if (len(indices) != 2 or {kind(legal[i]) for i in indices} != {"summon", "effect"} or long is None
                or (kind(legal[chosen]) in ("summon", "effect") and reference != chosen)):
            raise ValueError(f"Invalid targeted pair at sequence {step['sequence']}")
    elif reference != chosen:
        raise ValueError(f"Invalid played reference at sequence {step['sequence']}")
    for matrix in (short,) if long is None else (short, long):
        if (len(matrix) != len(indices) or any(len(scores) != 8 for scores in matrix)
                or any(not math.isfinite(score) for scores in matrix for score in scores)
                or any(matrix[0])):
            raise ValueError(f"Invalid paired scores at sequence {step['sequence']}")
    for position, alternative in enumerate(indices[1:], 1):
        if {kind(legal[reference]), kind(legal[alternative])} != {"summon", "effect"}:
            continue

        def preference(matrix):
            pair = (matrix[0], matrix[position])
            ordered = next(stable_preferences((reference, alternative), pair), None)
            return 0 if ordered is None else (1 if ordered[0] == alternative else -1)

        short_preference = preference(short)
        long_preference = preference(long) if long is not None else 0
        grade, evidence = None, "uncertain"
        if long is None and short_preference:
            grade, evidence = short_preference, "short_only"
        elif short_preference and long_preference == short_preference:
            grade, evidence = 2 * short_preference, "both_horizons"
        elif long is not None and not any(short[position]) and not any(long[position]):
            grade, evidence = 0, "equal_in_samples"
        yield {
            "reference_index": reference, "reference_kind": kind(legal[reference]),
            "reference_card": card_for(policy, reference),
            "alternative_index": alternative, "alternative_kind": kind(legal[alternative]),
            "alternative_card": card_for(policy, alternative), "evidence": evidence,
            "alternative_grade": grade, "short_delta": mean(short[position]),
            "long_delta": mean(long[position]) if long is not None else None,
            "short_world_deltas": json.dumps(short[position]),
            "long_world_deltas": json.dumps(long[position]) if long is not None else None,
        }


def score_game(game, source, counts, rows):
    match, seed, learner, opponent, deck, winner, steps = game
    counter = counts[source, opponent]
    counter["finished_games"] += 1
    first, end, spent = {}, {}, Counter()
    for step in steps:
        if step["action"]["player"] != learner:
            continue
        turn = step["turn"]
        policy = step["policy"]
        if policy["globalFeatures"][1:6] == OPEN_MAIN:
            first.setdefault(turn, step)
        if step["action"]["type"] == "EndTurn":
            end[turn] = policy
        spent[turn] += sum(event["Amount"] for event in step["result"]["events"]
                           if event["Type"] == "EnergySpent" and event["PlayerIndex"] == learner)
    eligible = False
    for turn, step in first.items():
        policy = step["policy"]
        own, enemy = len(board(policy, 0)), len(board(policy, 1))
        actions = policy["legalActions"]
        if turn > 8 or own > 1 or own >= enemy:
            continue
        action_kinds = Counter(kind(action) for action in actions)
        if not action_kinds["summon"] or not action_kinds["effect"]:
            continue
        eligible = True
        counter["eligible_states"] += 1
        chosen = step["selectedActionIndex"]
        label = step.get("learnerRolloutComparison") or {}
        if label.get("comparisonMode") == "board-rebuild":
            counter["targeted_attempts"] += 1
            counter["targeted_unavailable"] += label["status"] != "scored"
        options = list(compare(step))
        counter["states_with_paired_evidence"] += bool(options)
        next_main = first[turn + 2]["policy"] if turn + 2 in first else None
        item = {
            "source": source, "opponent": opponent, "deck": deck, "seed": seed, "match": match,
            "turn": turn, "sequence": step["sequence"], "played_index": chosen,
            "played_kind": kind(actions[chosen]), "played_card": card_for(policy, chosen),
            "legal_summons": action_kinds["summon"], "legal_effects": action_kinds["effect"],
            "played_energy_spent": spent[turn],
            "match_outcome": None if winner is None else 0 if winner == -1 else int(winner == learner) * 2 - 1,
            **snapshot(policy, "start"), **snapshot(end.get(turn), "before_end"),
            **snapshot(next_main, "next_main"),
        }
        if not options:
            options = [dict.fromkeys(("reference_index", "reference_kind", "reference_card",
                                      "alternative_index", "alternative_kind", "alternative_card",
                                      "alternative_grade", "short_delta", "long_delta",
                                      "short_world_deltas", "long_world_deltas")) | {"evidence": "unscored"}]
        for option in options:
            counter[option["evidence"]] += 1
            rows.append({**item, **option})
    counter["games_with_eligible_states"] += eligible


def write_scorecard(output, rows):
    if not rows:
        raise ValueError("No eligible opening Main decisions")
    temporary = output / "scorecard.csv.tmp"
    with temporary.open("w", newline="", encoding="utf-8-sig") as stream:
        writer = csv.DictWriter(stream, list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    temporary.replace(output / "scorecard.csv")


def write_summary(output, rows, counts, **metadata):
    stable = [row for row in rows if row["evidence"] == "both_horizons"]
    preferred_kinds = Counter(row["alternative_kind"] if row["alternative_grade"] > 0 else row["reference_kind"]
                              for row in stable)
    write_scorecard(output, rows)
    write_report(output / "report.json", {
        **metadata, "paired_margin": MARGIN, "scored_turn_limit": 8, "scorecard_rows": len(rows),
        "both_horizon_pairs": len(stable), "both_horizon_seeds": len({row["seed"] for row in stable}),
        "both_horizon_preferred_kinds": preferred_kinds,
        "counts": {f"{source}/{opponent}": values for (source, opponent), values in sorted(counts.items())},
    })


def audit_existing(output, digest, catalog):
    rows, counts = [], defaultdict(Counter)
    for source, games in (("reward_v1_sample", read_games(RECEIPT, digest)),
                          ("mixed_v1_normal", learner_rollout_games(RESULTS / "LearnedRollout", catalog))):
        for game in games:
            score_game(game, source, counts, rows)
    write_summary(output, rows, counts, reward_v1_sha256=digest, catalog_fingerprint=catalog)
    print(f"Existing replay scorecard complete: {output / 'report.json'}", flush=True)


def fresh_game(run, match):
    if match["trace"] != f"{match['matchId']}.jsonl":
        raise ValueError(f"Missing detailed trace: {run} / {match['matchId']}")
    path = run / "traces" / match["trace"]
    trace = records(path)
    header = next(trace)
    side = match["leg"]
    opponent = match[f"bot{1-side}"]
    if (header["record"] != "start" or not header["detailed"] or header["aiSchema"] != 3
            or any(header[k] != match[k] for k in ("matchId", "seed", "bot0", "bot1"))):
        raise ValueError(f"Unexpected trace header: {path}")
    if opponent == "Hard":
        profile = header["botProfiles"][1-side]
        if profile["iterations"] != 96 or profile["learnedRootRanking"]:
            raise ValueError(f"Expected original full-strength Hard: {path}")
    steps, pending, final = [], None, None
    for row in trace:
        if row["record"] == "attempt":
            if pending is not None:
                raise ValueError(f"Unaccepted action in {path}")
            pending = row
        elif row["record"] == "accepted":
            if pending is None or pending["sequence"] != row["sequence"]:
                raise ValueError(f"Invalid accepted action in {path}")
            if pending["action"]["player"] == side and not pending["automatic"]:
                policy = json.loads(pending["policyInputJson"])
                index = pending["selectedActionIndex"]
                legal = pending["legalActions"]
                if (not 0 <= index < len(legal) or legal[index] != pending["action"]
                        or len(legal) != len(policy["legalActions"])):
                    raise ValueError(f"Invalid legal action index in {path}")
                steps.append({**pending, "policy": policy, "result": row})
            pending = None
        elif row["record"] == "end":
            final = row["result"]
    if pending is not None or final is None or any(final[k] != match[k] for k in ("status", "winner", "actions")):
        raise ValueError(f"Trace end differs from the match result: {path}")
    deck = match[f"deck{side}"]
    return match["matchId"], match["seed"], side, opponent, deck, match["winner"], steps


def settings(policy, seed, count, decks, scored, targeted=False):
    result = config(policy, seed, count, OPPONENTS, decks)
    result["detailedMatches"] = 2 * count * len(result["matchups"]) if scored else 0
    if scored:
        result.update(compareLearnedRollouts=True, compareRolloutHorizons=True)
        if targeted:
            result["compareBoardRebuildRollouts"] = True
    return result


def require_same_trajectories(control, scored, detail):
    keys = ("matchId", "firstPlayer", "actionDigest", "finalStateHash")
    if any(a["status"] != "Finished" or b["status"] != "Finished" or any(a[k] != b[k] for k in keys)
           for a, b in zip(control, scored, strict=True)):
        raise ValueError(f"Match trajectories differ: {detail}")


def former_batch(policy, digest, catalog):
    folder = OUTPUT / f"seed-{FIRST_SEED}" / "collect-01"
    path = Path(read_json(folder / "result.json")["runDirectory"])
    matches, source = load_matches(path, settings(policy, FIRST_SEED, BLOCK_SEEDS, DECKS, True), digest, catalog)
    return path, matches, source


def coverage(rows):
    def state(row):
        return row["match"], row["sequence"]

    scored = [row for row in rows if row["alternative_index"] is not None]
    consistent = [row for row in scored if row["evidence"] == "both_horizons"]
    return {
        "eligible_states": len({state(row) for row in rows}),
        "scored_states": len({state(row) for row in scored}),
        "consistent_states": len({state(row) for row in consistent}),
        "consistent_by_deck": dict(Counter(deck for _, deck in {(state(row), row["deck"]) for row in consistent})),
        "consistent_pairs": len(consistent),
    }


def execute(output, policy, digest, catalog, first_seed, batches, targeted):
    legacy = former_batch(policy, digest, catalog) if targeted else None
    control_name = "preflight-control"
    if legacy:
        build_path = RUNNER.with_name("build-info.json")
        build = read_json(build_path) if build_path.is_file() else {}
        source = build.get("sourceFingerprint")
        if not source or source == legacy[2]:
            raise RuntimeError("Runner is still the legacy build. In Unity, run Card Game > Simulation > Build Headless Windows Runner and wait for a new succeeded status.")
        # The control from an older failed attempt belongs to a different build.
        control_name = f"{control_name}-{source[:12]}"
    stop = Event()
    smoke_results = []
    for name, scored in ((control_name, False), ("preflight-scored", True)):
        config_for_smoke = settings(policy, first_seed - 1, 1, ((0, 0),), scored, targeted)
        _, matches, fingerprint = run_batch(name, config_for_smoke, digest, catalog, output, stop, OUTPUT)
        smoke_results.append((matches, fingerprint))
    (control, expected_source), (scored, actual_source) = smoke_results
    if actual_source != expected_source or (not targeted and not any(row["rolloutHorizonComparisons"] for row in scored)):
        raise ValueError("Preflight used a different build or did not record paired horizons")
    require_same_trajectories(control, scored, "preflight")
    print("Preflight passed (6 matched trajectories with and without paired scoring).", flush=True)
    run_batches(batches, digest, catalog, output, OUTPUT)
    rows, counts, sources = [], defaultdict(Counter), {}
    for name, batch in batches.items():
        run, matches, source = run_batch(name, batch, digest, catalog, output, stop, OUTPUT)
        if source != expected_source:
            raise ValueError(f"Runner changed since the preflight: {name}")
        if legacy:
            require_same_trajectories(legacy[1], matches, "the retained 48-game block")
        sources[name] = str(run)
        for match in matches:
            opponent = match[f"bot{1-match['leg']}"]
            counts["fresh_reward_v1", opponent]["scheduled_games"] += 1
            if match["status"] != "Finished":
                counts["fresh_reward_v1", opponent]["truncated_games"] += 1
                continue
            score_game(fresh_game(run, match), "fresh_reward_v1", counts, rows)
    extra = {}
    if legacy:
        legacy_rows, legacy_counts = [], defaultdict(Counter)
        for match in legacy[1]:
            score_game(fresh_game(legacy[0], match), "legacy_reward_v1", legacy_counts, legacy_rows)
        extra["matched_coverage"] = {
            "identical_trajectories": len(legacy[1]), "legacy_run": str(legacy[0]),
            "legacy": coverage(legacy_rows), "targeted": coverage(rows),
        }
    write_summary(output, rows, counts, first_seed=first_seed, seed_count=BLOCK_SEEDS if targeted else SEEDS,
                  scheduled_games=sum(batch["detailedMatches"] for batch in batches.values()),
                  reward_v1_sha256=digest, catalog_fingerprint=catalog, runner_fingerprint=expected_source,
                  runs=sources, **extra)
    print(f"Reward v1 rebuild scorecard complete: {output / 'report.json'}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--audit-existing", action="store_true", help="score the 336 retained verified replays")
    mode.add_argument("--prepare-only", action="store_true", help="check prerequisites and print the fresh schedule")
    parser.add_argument("--targeted-pilot", action="store_true", help="rerun the first 48 games with explicit candidate pairs")
    parser.add_argument("--seed", type=int, default=FIRST_SEED, help="first fresh collection seed")
    args = parser.parse_args()
    if args.targeted_pilot and (args.seed != FIRST_SEED or args.audit_existing):
        parser.error("--targeted-pilot uses the retained first collection block")
    if not 2 <= args.seed <= 2**31 - SEEDS:
        parser.error("--seed is outside the supported 32-bit range")
    policy, digest = policy_path(BASELINE)
    receipt = read_json(RECEIPT)
    catalog = read_json(Path(receipt["runDirectory"]) / "run.json")["catalogFingerprint"]
    for source, expected in receipt["opponentSourceHashes"].items():
        if sha256(PROJECT / source).lower() != expected.lower():
            raise ValueError(f"Opponent source changed: {source}")
    if args.audit_existing:
        output = OUTPUT / "existing-replays"
        output.mkdir(parents=True, exist_ok=True)
        audit_existing(output, digest, catalog)
        return
    if not RUNNER.is_file():
        raise FileNotFoundError(f"Missing headless runner: {RUNNER}")
    output = OUTPUT / (f"targeted-pilot-seed-{args.seed}" if args.targeted_pilot else f"seed-{args.seed}")
    count = BLOCK_SEEDS if args.targeted_pilot else SEEDS
    batches = {f"collect-{index + 1:02d}": settings(policy, first, BLOCK_SEEDS, DECKS, True, args.targeted_pilot)
               for index, first in enumerate(range(args.seed, args.seed + count, BLOCK_SEEDS))}
    if args.prepare_only:
        if args.targeted_pilot:
            legacy_path, legacy_matches, _ = former_batch(policy, digest, catalog)
            print(f"Match against {len(legacy_matches)} retained trajectories from {legacy_path}")
            print("Rebuild the Headless Windows Runner with the board-rebuild comparison before running this pilot.")
        print(f"12 preflight games; {12 * count} collection games, {4 * count} per opponent, in {len(batches)} batches.")
        print(f"Collection seeds: {args.seed}-{args.seed + count - 1}. Decks: 0 and 1, swapped seats.")
        print(f"Output: {output}")
        return
    output.mkdir(parents=True, exist_ok=True)
    with (output / "round.lock").open("a+b") as lock:
        lock.seek(0)
        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        keep_awake = ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)
        try:
            execute(output, policy, digest, catalog, args.seed, batches, args.targeted_pilot)
        finally:
            if keep_awake:
                ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS)


if __name__ == "__main__":
    main()
