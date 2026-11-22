"""Compare three exploration policies on the same frozen DMC checkpoint."""
import argparse
from collections import Counter
import ctypes
import json
import math
import msvcrt
from pathlib import Path
from threading import Event

from run_dmc_round import (DMC, ES_CONTINUOUS, ES_SYSTEM_REQUIRED, OPPONENTS, PROJECT, RESULTS,
                           RUNNER, UnsupportedRunnerConfig, config, paired, policy_path, read_json, round_directory,
                           run_batch, run_batches, sha256, write_report)


EPSILON = 0.08
FIRST_SEED = 2026122001
SEED_COUNT = 8
DECKS = ((0, 0), (1, 1))
OUTPUT = DMC / "exploration-pilot-v1"


def summarize(run, rows, mode):
    result = {}
    normalized = []
    for row in rows:
        side = row["leg"]
        opponent = row[f"bot{1-side}"]
        counts = result.setdefault(opponent, Counter(scheduled=0, finished=0, wins=0, draws=0,
                                                     sampled_actions=0, deviations=0))
        counts["scheduled"] += 1
        normalized.append({**row, f"bot{side}": "Learned"})
        if row["status"] != "Finished":
            continue
        counts["finished"] += 1
        counts["wins"] += row["winner"] == side
        counts["draws"] += row["winner"] == -1
        if mode == "greedy":
            continue
        trace = run / "traces" / row["trace"]
        with trace.open(encoding="utf-8-sig") as stream:
            header = json.loads(next(stream))
            profile = header["botProfiles"][side]
            expected_epsilon = EPSILON if mode == "epsilon" else None
            if profile.get("epsilonGreedyExploration") != expected_epsilon:
                raise ValueError(f"Wrong sampling profile in {trace}")
            if opponent == "Hard":
                hard = header["botProfiles"][1 - side]
                if hard["iterations"] != 96 or hard["learnedRootRanking"]:
                    raise ValueError(f"Expected full-strength Hard: {trace}")
            for line in stream:
                action = json.loads(line)
                if (action["record"] != "attempt" or action["automatic"] or action["action"]["player"] != side
                        or len(action["legalActions"]) < 2):
                    continue
                count = len(action["legalActions"])
                greedy = action["behaviorGreedyActionIndex"]
                selected = action["selectedActionIndex"]
                logp = action["behaviorLogProbability"]
                if not (0 <= greedy < count and 0 <= selected < count and math.isfinite(logp)):
                    raise ValueError(f"Invalid sampling telemetry: {trace}")
                deviation = selected != greedy
                if mode == "epsilon":
                    probability = EPSILON / (count - 1) if deviation else 1 - EPSILON
                    if not math.isclose(logp, math.log(probability), rel_tol=1e-10, abs_tol=1e-10):
                        raise ValueError(f"Incorrect epsilon-greedy probability: {trace}")
                counts["sampled_actions"] += 1
                counts["deviations"] += deviation
    return result, normalized


def execute(policy, digest, settings):
    reference = read_json(RESULTS / "LearnedReward/v3/verified-collection.json")
    catalog = read_json(Path(reference["runDirectory"]) / "run.json")["catalogFingerprint"]
    for source, expected in reference["opponentSourceHashes"].items():
        if sha256(PROJECT / source).lower() != expected.lower():
            raise ValueError(f"Opponent source changed: {source}")

    preflight = config(policy, FIRST_SEED - 1, 1, ("Easy",), ((0, 0),), explore=80800)
    preflight["learnerEpsilonGreedy"] = EPSILON
    run, rows, source = run_batch("preflight", preflight, digest, catalog, OUTPUT, Event())
    stats, _ = summarize(run, rows, "epsilon")
    if stats["Easy"]["finished"] != 2 or not stats["Easy"]["sampled_actions"]:
        raise RuntimeError(f"The two-game epsilon-greedy preflight did not complete: {run}")

    run_batches(settings, digest, catalog, OUTPUT)
    reports, pairs, paths = {}, {}, {}
    for mode, batch in settings.items():
        run, rows, actual_source = run_batch(mode, batch, digest, catalog, OUTPUT, Event())
        if actual_source != source:
            raise ValueError("The preflight and benchmark used different runner source versions")
        reports[mode], pairs[mode] = summarize(run, rows, mode)
        paths[mode] = str(run)
    write_report(OUTPUT / "comparison.json", {"policySha256": digest, "epsilon": EPSILON,
                 "firstSeed": FIRST_SEED, "seedCount": SEED_COUNT, "runs": paths, "modes": reports,
                 "epsilon_vs_standard": paired(pairs["standard"], pairs["epsilon"], "standard"),
                 "epsilon_vs_greedy": paired(pairs["greedy"], pairs["epsilon"], "greedy")})
    print(f"Exploration comparison completed: {OUTPUT / 'comparison.json'}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare-only", action="store_true")
    args = parser.parse_args()
    policy, digest = policy_path(round_directory(1) / "candidate")
    settings = {"greedy": config(policy, FIRST_SEED, SEED_COUNT, OPPONENTS, DECKS),
                "standard": config(policy, FIRST_SEED, SEED_COUNT, OPPONENTS, DECKS, explore=80801),
                "epsilon": config(policy, FIRST_SEED, SEED_COUNT, OPPONENTS, DECKS, explore=80801)}
    settings["epsilon"]["learnerEpsilonGreedy"] = EPSILON
    if args.prepare_only:
        print(f"2 preflight games and {6 * SEED_COUNT * len(OPPONENTS) * len(DECKS)} benchmark games. Output: {OUTPUT}")
        return
    if not RUNNER.is_file():
        raise FileNotFoundError("Build the current Headless Windows Runner in Unity first.")
    OUTPUT.mkdir(parents=True, exist_ok=True)
    with (OUTPUT / "round.lock").open("a+b") as lock:
        lock.seek(0)
        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        keep_awake = ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)
        try:
            execute(policy, digest, settings)
        finally:
            if keep_awake:
                ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS)


if __name__ == "__main__":
    try:
        main()
    except UnsupportedRunnerConfig as error:
        raise SystemExit(str(error)) from error
