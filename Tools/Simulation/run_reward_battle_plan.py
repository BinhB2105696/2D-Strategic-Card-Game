"""Compare Reward v1 with and without bounded Battle planning on fresh paired seeds."""
import argparse
from collections import Counter
import msvcrt
from pathlib import Path
from threading import Event

from run_dmc_round import (BASELINE, OPPONENTS, PROJECT, RESULTS, RUNNER, config, paired,
                           policy_path, read_json, run_batch, run_batches, sha256, write_report)
from run_reward_rebuild_scorecard import DECKS, RECEIPT


OUTPUT = RESULTS / "LearnedReward/battle-plan-v1"
FIRST_SEED = 2026126301
SEEDS_PER_BLOCK = 4
BLOCKS = 2


def run_settings(policy, seed, count, opponents, decks, plan):
    settings = config(policy, seed, count, opponents, decks)
    if plan:
        settings["learnedBattlePlan"] = True
    return settings


def check_results(reference, candidate):
    comparison = paired(reference, candidate)
    tallies = {opponent: Counter() for opponent in OPPONENTS}
    for old, new in zip(reference, candidate, strict=True):
        if old["battlePlanChanges"] or old["status"] != "Finished" or new["status"] != "Finished":
            raise ValueError(f"Invalid match pair: {new['matchId']}")
        changes = new["battlePlanChanges"]
        if not changes and any(old[k] != new[k] for k in ("actionDigest", "finalStateHash")):
            raise ValueError(f"Unchanged policy decisions produced a different trajectory: {new['matchId']}")
        side = new["leg"]
        tally = tallies[new[f"bot{1-side}"]]
        tally["changed_decisions"] += changes
        tally["games_with_changes"] += bool(changes)
        tally["wins_gained"] += old["winner"] != side and new["winner"] == side
        tally["wins_lost"] += old["winner"] == side and new["winner"] != side
    for opponent, row in comparison.items():
        row["battle_plan_wins"] = row.pop("dmc_wins")
        row.update(tallies[opponent])
    return comparison


def execute(policy, digest, catalog, batches):
    stop = Event()
    preflight_sources = set()
    for name, plan in (("preflight-reference", False), ("preflight-plan", True)):
        settings = run_settings(policy, FIRST_SEED - 1, 1, ("Easy",), ((0, 0),), plan)
        _, rows, fingerprint = run_batch(name, settings, digest, catalog, OUTPUT, stop, OUTPUT)
        preflight_sources.add(fingerprint)
        if any(row["status"] != "Finished" or "battlePlanChanges" not in row for row in rows):
            raise ValueError("Preflight must finish and expose the battle plan counter")
    if len(preflight_sources) != 1:
        raise ValueError("Preflight used different runner builds")
    run_batches(batches, digest, catalog, OUTPUT, OUTPUT)
    results = {"reference": [], "plan": []}
    sources = {}
    for name, batch in batches.items():
        run, rows, fingerprint = run_batch(name, batch, digest, catalog, OUTPUT, stop, OUTPUT)
        if fingerprint not in preflight_sources:
            raise ValueError(f"Runner changed since the preflight: {name}")
        results[name.split("-")[0]].extend(rows)
        sources[name] = str(run)
    comparison = check_results(results["reference"], results["plan"])
    write_report(OUTPUT / "comparison.json", {"policy_sha256": digest, "first_seed": FIRST_SEED,
                 "seeds": SEEDS_PER_BLOCK * BLOCKS, "opponents": comparison, "runs": sources})
    print(f"Reward v1 Battle plan comparison complete: {OUTPUT / 'comparison.json'}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare-only", action="store_true", help="check prerequisites and print the schedule")
    args = parser.parse_args()
    if not RUNNER.is_file():
        raise FileNotFoundError(f"Missing headless runner: {RUNNER}")
    policy, digest = policy_path(BASELINE)
    verified = read_json(RECEIPT)
    catalog = read_json(Path(verified["runDirectory"]) / "run.json")["catalogFingerprint"]
    for source, digest_expected in verified["opponentSourceHashes"].items():
        if sha256(PROJECT / source).lower() != digest_expected.lower():
            raise ValueError(f"Opponent source changed: {source}")
    batches = {f"{name}-{block + 1:02d}": run_settings(policy, FIRST_SEED + block * SEEDS_PER_BLOCK,
               SEEDS_PER_BLOCK, OPPONENTS, DECKS, plan)
               for block in range(BLOCKS) for name, plan in (("reference", False), ("plan", True))}
    if args.prepare_only:
        count = sum(2 * c["seedCount"] * len(c["matchups"]) for c in batches.values())
        print(f"4 preflight games, {count} paired games ({count // 6} per opponent per arm). Two decks, swapped seats.")
        print(f"Fresh seeds: {FIRST_SEED}-{FIRST_SEED + SEEDS_PER_BLOCK * BLOCKS - 1}. Output: {OUTPUT}")
        return
    OUTPUT.mkdir(parents=True, exist_ok=True)
    with (OUTPUT / "round.lock").open("a+b") as lock:
        lock.seek(0)
        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        execute(policy, digest, catalog, batches)


if __name__ == "__main__":
    main()
