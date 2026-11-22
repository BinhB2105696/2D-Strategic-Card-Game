"""Paired checks of the learned cross-attacker score correction."""
import argparse
from collections import Counter
import ctypes
import msvcrt
from pathlib import Path
from threading import Event

from run_dmc_round import (BASELINE, DMC, ES_CONTINUOUS, ES_SYSTEM_REQUIRED, OPPONENTS,
                           PROJECT, RESULTS, RUNNER, UnsupportedRunnerConfig, config, paired,
                           policy_path, read_json, run_batch, run_batches, sha256, write_report)


FIRST_SEED = 2026123001
SEEDS_PER_BLOCK = 10
BLOCKS = 5
DECKS = ((0, 0), (1, 1))
OUTPUT = DMC / "cross-attacker-pilot-v1"


def batches(policy, bonus, first_seed, seeds_per_block, blocks):
    result = {}
    for block in range(blocks):
        first = first_seed + block * seeds_per_block
        for name in ("control", "ranked"):
            settings = config(policy, first, seeds_per_block, OPPONENTS, DECKS)
            if name == "ranked":
                settings["learnedAttackKoBonus"] = bonus
            result[f"{name}-{block + 1:02d}"] = settings
    return result


def execute(policy, digest, bonus, settings, output, first_seed, seed_count):
    receipt = read_json(RESULTS / "LearnedReward/v3/verified-collection.json")
    catalog = read_json(Path(receipt["runDirectory"]) / "run.json")["catalogFingerprint"]
    for source, expected in receipt["opponentSourceHashes"].items():
        if sha256(PROJECT / source).lower() != expected.lower():
            raise ValueError(f"Opponent source changed: {source}")
    preflight = config(policy, first_seed - 2, 2, ("Easy",), ((0, 0),))
    preflight["learnedAttackKoBonus"] = bonus
    _, games, fingerprint = run_batch("preflight", preflight, digest, catalog, output, Event())
    if any(game["status"] != "Finished" or "attackRankChanges" not in game for game in games):
        raise ValueError("The updated runner did not complete the four-game preflight")

    run_batches(settings, digest, catalog, output)
    rows = {"control": [], "ranked": []}
    runs = {}
    for name, batch in settings.items():
        run, games, source = run_batch(name, batch, digest, catalog, output, Event())
        if source != fingerprint:
            raise ValueError("Preflight and benchmark used different builds")
        runs[name] = str(run)
        rows[name.split("-")[0]].extend(games)
    if any(row["attackRankChanges"] for row in rows["control"]):
        raise ValueError("The control arm unexpectedly changed the attack rankings")
    comparison = paired(rows["control"], rows["ranked"])
    changes = {opponent: Counter() for opponent in OPPONENTS}
    for control, ranked in zip(rows["control"], rows["ranked"], strict=True):
        if control["status"] != "Finished" or ranked["status"] != "Finished":
            continue
        side = control["leg"]
        counts = changes[control[f"bot{1-side}"]]
        before, after = control["winner"] == side, ranked["winner"] == side
        counts["wins_gained"] += not before and after
        counts["wins_lost"] += before and not after
    for opponent, result in comparison.items():
        result["ranked_wins"] = result.pop("dmc_wins")
        cases = [row for row in rows["ranked"] if row[f"bot{1-row['leg']}"] == opponent]
        result["changed_decisions"] = sum(row["attackRankChanges"] for row in cases)
        result["games_with_changes"] = sum(bool(row["attackRankChanges"]) for row in cases)
        result.update(changes[opponent])
    write_report(output / "comparison.json", {"policySha256": digest, "bonus": bonus, "firstSeed": first_seed,
                 "seedCount": seed_count, "opponents": comparison, "runs": runs})
    print(f"Attack ranking comparison completed: {output / 'comparison.json'}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare-only", action="store_true")
    parser.add_argument("--large", action="store_true", help="run the 3,072-game confirmation on new seeds")
    args = parser.parse_args()
    report = read_json(DMC / "cross-attacker-v1/report.json")
    bonus = report["learned_bonus"]
    if report["cross_attackers"] is not True or not 0 < bonus <= 3:
        raise ValueError("Expected the offline cross-attacker adjustment")
    policy, digest = policy_path(BASELINE)
    if args.large:
        first_seed, seeds_per_block, blocks = 2026124001, 16, 8
        output = DMC / "cross-attacker-confirm-v1"
    else:
        first_seed, seeds_per_block, blocks = FIRST_SEED, SEEDS_PER_BLOCK, BLOCKS
        output = OUTPUT
    settings = batches(policy, bonus, first_seed, seeds_per_block, blocks)
    if args.prepare_only:
        total = sum(2 * len(c["matchups"]) * c["seedCount"] for c in settings.values())
        print(f"4 preflight games and {total} benchmark games in {len(settings)} batches. Output: {output}")
        return
    if not RUNNER.is_file():
        raise FileNotFoundError("Build the current Headless Windows Runner in Unity first.")
    output.mkdir(parents=True, exist_ok=True)
    with (output / "round.lock").open("a+b") as lock:
        lock.seek(0)
        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        keep_awake = ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)
        try:
            execute(policy, digest, bonus, settings, output, first_seed, seeds_per_block * blocks)
        finally:
            if keep_awake:
                ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS)


if __name__ == "__main__":
    try:
        main()
    except UnsupportedRunnerConfig as error:
        raise SystemExit(str(error)) from error
