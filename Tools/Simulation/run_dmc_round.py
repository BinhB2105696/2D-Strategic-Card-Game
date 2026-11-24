"""Run the submitted fresh-game DMC round from CMD with owned Unity processes."""
import argparse
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, wait
import ctypes
from datetime import datetime
import errno
from itertools import islice
import json
import msvcrt
from pathlib import Path
import subprocess
import sys
from threading import Event
import time

import numpy as np

from run_learned_fundamentals_evaluation import read_live_progress


PROJECT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(PROJECT / "Tools/Training"))
from train_dmc import HIDDEN, LESSON_WEIGHT, VERSIONS, ingest, pack_verified_lessons, train  # noqa: E402
from train_imitation import read_json, sha256  # noqa: E402
from train_learned_dmc import write_report  # noqa: E402


RESULTS = PROJECT / "SimulationResults"
DMC = RESULTS / "LearnedDmc"
UNITY_RUNS = RESULTS / "Runs" / f"rules-v{VERSIONS[0]}" / f"catalog-v{VERSIONS[1]}" / f"ai-v{VERSIONS[2]}"
IMITATION = RESULTS / "TrainingRuns/rules-v6-imitation_20261119_083127/learned-policy-v1"
BASELINE = RESULTS / "LearnedReward/v1/candidate"
RUNNER = PROJECT / "Build/Simulation/CardGameSimulation.exe"
OPPONENTS = ("Easy", "Normal", "Hard")
LESSON_EPSILON = 0.08
LESSON_SMOKE_SEED = 2026125001
READINESS_COLLECTION_SEED = 2026125201
READINESS_EVALUATION_SEED = 2026125301
READINESS_SEEDS = 8
READINESS_EPOCHS = 3
READINESS_BATCH_SIZE = 128
READINESS_CANDIDATES = ("candidate-outcomes", "candidate-readiness")
READINESS_EVALUATIONS = ("eval-reward-v1", "eval-r1", "eval-outcomes", "eval-readiness")
HEARTBEAT_TIMEOUT_SECONDS = 240
POLL_GAP_SECONDS = 15
ES_CONTINUOUS = 0x80000000
ES_SYSTEM_REQUIRED = 0x00000001


def policy_path(directory):
    export = read_json(directory / "export.json")
    policy = directory / "learned-policy-v1.bin"
    digest = sha256(policy)
    if digest != export["artifactSha256"]:
        raise ValueError(f"Policy artifact changed: {policy}")
    return policy.relative_to(PROJECT).as_posix(), digest


def config(policy, first_seed, count, opponents, decks, explore=0):
    matchups = [{"player0Bot": "LearnedTrain" if explore else "Learned", "player1Bot": enemy,
                 "deck0": deck0, "deck1": deck1, "swapBots": True}
                for enemy in opponents for deck0, deck1 in decks]
    settings = {"schemaVersion": 1, "projectRoot": str(PROJECT), "learnedPolicyPath": policy,
                "firstSeed": first_seed, "seedCount": count, "warmupMatches": 0,
                "maxTurns": 200, "maxActions": 10000, "maxMatchSeconds": 180,
                "decisionWarningMs": 1000, "detailedMatches": 2 * count * len(matchups) if explore else 0,
                "matchups": matchups}
    if explore:
        settings["learnerExplorationSeed"] = explore
    return settings


def round_directory(number):
    return DMC / f"fresh-256-r{number:03d}"


def collection(policy, smoke, number=1):
    decks = ((0, 0),) if smoke else ((0, 0), (1, 1), (2, 2), (0, 1), (1, 2), (2, 0))
    if smoke:
        return {"smoke-hard": config(policy, 1009900001, 2, ("Hard",), decks, 7599900),
                "smoke-field": config(policy, 1009100001, 2, ("Easy", "Normal", "Learned"), ((2, 0),), 7599901)}
    seed_offset = (number - 1) * 10_000_000
    exploration_offset = (number - 1) * 100
    hard = config(policy, 1019000000 + seed_offset, 4, ("Hard",), decks, 7500199 + exploration_offset)
    batches = {"collect-hard": hard}
    for stream in (1, 2):
        for block in range(5):
            name = f"collect-{stream}-{block + 1}"
            batches[name] = config(policy, 1010000000 + seed_offset + stream * 1000000 + block * 10, 10,
                                   ("Easy", "Normal", "Learned"), decks,
                                   7500100 + exploration_offset + stream * 10 + block)
    return batches


def lesson_smoke_collection(policy):
    batches = {}
    for index, opponent in enumerate(OPPONENTS):
        settings = config(policy, LESSON_SMOKE_SEED, 2, (opponent,), ((0, 0), (1, 1)), 80901 + index)
        settings["learnerEpsilonGreedy"] = LESSON_EPSILON
        batches[f"collect-{opponent.lower()}"] = settings
    return batches


def readiness_pilot_collection(policy):
    batches = {}
    decks = ((0, 0), (1, 1))
    batch_seeds = READINESS_SEEDS // 2
    for opponent_index, opponent in enumerate(("Hard", "Normal", "Easy")):
        for block in range(2):
            first_seed = READINESS_COLLECTION_SEED + block * batch_seeds
            settings = config(policy, first_seed, batch_seeds, (opponent,), decks, 81001 + opponent_index * 2 + block)
            settings["learnerEpsilonGreedy"] = LESSON_EPSILON
            batches[f"collect-{opponent.lower()}-{block + 1:02d}"] = settings
    return batches


def load_matches(run, settings, digest, catalog):
    metadata = read_json(run / "run.json")
    if ((metadata["rulesVersion"], metadata["catalogVersion"], metadata["aiContract"]["schema"]) != VERSIONS
            or metadata["catalogFingerprint"] != catalog or metadata["learnedPolicySha256"] != digest
            or any(metadata["config"].get(key) != value for key, value in settings.items())):
        raise ValueError(f"Unexpected rules, policy or configuration in {run}")
    with (run / "matches.jsonl").open(encoding="utf-8-sig") as stream:
        rows = [json.loads(line) for line in stream]
    expected_seeds = range(settings["firstSeed"], settings["firstSeed"] + settings["seedCount"])
    scheduled = {}
    for index, matchup in enumerate(settings["matchups"]):
        for seed in expected_seeds:
            for side in (0, 1):
                scheduled[f"s{index}_seed{seed}_leg{side}"] = (matchup, seed, side)
    for row in rows:
        matchup, seed, side = scheduled.pop(row["matchId"])
        if (row["seed"] != seed or row["leg"] != side or row["deck0"] != matchup["deck0"]
                or row["deck1"] != matchup["deck1"] or row[f"bot{side}"] != matchup["player0Bot"]
                or row[f"bot{1-side}"] != matchup["player1Bot"] or row.get("error")
                or row["status"] not in ("Finished", "TimeLimit", "TurnLimit", "ActionLimit")):
            raise ValueError(f"Unexpected match outcome in {run}: {row['matchId']}")
    if scheduled:
        raise ValueError(f"Missing matches in {run}")
    return rows, metadata["sourceFingerprint"]


class UnsupportedRunnerConfig(RuntimeError):
    pass


def local_raw(folder, progress, state, settings, archive_root=DMC):
    if not state.get("runDirectory"):
        return None
    origin = Path(state["runDirectory"]).resolve()
    destination = (folder / "raw" / progress.stem).resolve()
    if origin.parent != UNITY_RUNS.resolve() or not origin.is_relative_to(PROJECT.resolve()):
        raise ValueError(f"Unexpected Unity results directory: {origin}")
    if (not destination.is_relative_to(archive_root.resolve()) or not destination.is_relative_to(RESULTS.resolve())
            or not destination.is_relative_to(PROJECT.resolve())):
        raise ValueError(f"Unexpected batch destination: {destination}")
    if destination.is_dir() and not origin.exists():
        return destination  # The original path is retained in Unity's progress snapshot.
    if not origin.is_dir() or not (origin / "run.json").is_file():
        return None
    metadata = read_json(origin / "run.json")
    actual = metadata["config"]
    mismatches = [key for key, value in settings.items() if actual.get(key) != value]
    if (len(mismatches) == 1 and mismatches[0] in ("learnerEpsilonGreedy", "learnedAttackKoBonus",
                                                 "compareBoardRebuildRollouts", "learnedBattlePlan")
            and mismatches[0] not in actual):
        raise UnsupportedRunnerConfig(f"This runner build ignored {mismatches[0]}. "
                                      f"Rebuild the headless Windows runner before retrying. Old results: {origin}")
    if mismatches:
        raise ValueError(f"Run did not match the batch config ({', '.join(mismatches)}): {origin}")
    if destination.exists():
        raise FileExistsError(destination)
    destination.parent.mkdir(parents=True, exist_ok=True)
    origin.rename(destination)
    return destination


class RunnerWatchdog:
    def __init__(self, now):
        self.last_progress = self.last_poll = now
        self.heartbeat = None
        self.state = {}

    def expired(self, now, state):
        heartbeat = state.get("utc")
        # A suspended launcher did not observe the runner during this gap.
        if now - self.last_poll > POLL_GAP_SECONDS or (heartbeat and heartbeat != self.heartbeat):
            self.last_progress = now
        if heartbeat:
            self.heartbeat = heartbeat
            self.state = state
        self.last_poll = now
        return now - self.last_progress >= HEARTBEAT_TIMEOUT_SECONDS


def launch_batch(name, settings_path, log, progress, total, stop):
    if stop.is_set():
        raise InterruptedError(name)
    print(f"Starting {name} ({total} games); log {log}", flush=True)
    with subprocess.Popen([str(RUNNER), "-batchmode", "-nographics", "-logFile", str(log),
                           "--simulation-config", str(settings_path), "--simulation-progress", str(progress)],
                          cwd=PROJECT, creationflags=subprocess.CREATE_NO_WINDOW) as process:
        watchdog = RunnerWatchdog(time.monotonic())
        next_report = 0
        try:
            while process.poll() is None:
                if stop.wait(1):
                    raise InterruptedError(name)
                try:
                    state = read_live_progress(progress)
                except (FileNotFoundError, PermissionError, json.JSONDecodeError):
                    state = {}
                completed = state.get("completed", 0)
                if state and completed >= next_report:
                    print(f"{name}: {completed}/{total}", flush=True)
                    next_report = (completed // 10 + 1) * 10
                if watchdog.expired(time.monotonic(), state):
                    last = watchdog.state
                    raise RuntimeError(f"No runner heartbeat for {HEARTBEAT_TIMEOUT_SECONDS}s during polling. "
                                       f"Last: {last.get('completed', 0)}/{total}, {last.get('activeMatch')}, "
                                       f"turn={last.get('turn')}, utc={last.get('utc')}. Log: {log}")
            if process.returncode:
                raise RuntimeError(f"Unity runner exit {process.returncode}: {log}")
        finally:
            if process.poll() is None:
                process.terminate()
                process.wait()


def run_batch(name, settings, digest, catalog, folder, stop, archive_root=DMC):
    folder = folder / name
    folder.mkdir(parents=True, exist_ok=True)
    receipt = folder / "result.json"
    if receipt.exists():
        run = Path(read_json(receipt)["runDirectory"])
        return run, *load_matches(run, settings, digest, catalog)
    settings_path = folder / "config.json"
    if settings_path.exists() and read_json(settings_path) != settings:
        raise ValueError(f"Existing config differs: {settings_path}")
    write_report(settings_path, settings)
    total = settings["seedCount"] * 2 * len(settings["matchups"])

    def finish(run):
        rows, fingerprint = load_matches(run, settings, digest, catalog)
        write_report(receipt, {"runDirectory": str(run), "sourceFingerprint": fingerprint, "matches": len(rows)})
        return run, rows, fingerprint

    for progress in sorted(folder.glob("attempt-*.json"), reverse=True):
        state = read_json(progress)
        try:
            run = local_raw(folder, progress, state, settings, archive_root)
        except UnsupportedRunnerConfig:
            print(f"Skipping {progress.stem}: preserved results from an older runner build.", flush=True)
            continue
        if run is not None and state["state"] == "completed" and state["completed"] == total:
            return finish(run)

    attempt = len(list(folder.glob("attempt-*.log"))) + 1
    log = folder / f"attempt-{attempt:02d}.log"
    progress = folder / f"attempt-{attempt:02d}.json"
    state, run = {}, None
    try:
        launch_batch(name, settings_path, log, progress, total, stop)
    except InterruptedError:
        raise
    except (OSError, RuntimeError) as error:
        write_report(log.with_suffix(".failure"), {"utc": datetime.now().astimezone().isoformat(),
                      "message": str(error)})
        raise
    finally:
        if progress.is_file():
            state = read_json(progress)
            run = local_raw(folder, progress, state, settings, archive_root)
    if run is None or state.get("state") != "completed" or state.get("completed") != total:
        raise RuntimeError(f"Incomplete batch: {progress}")
    return finish(run)


def run_batches(batches, digest, catalog, output, archive_root=DMC):
    stop = Event()
    workers_count = 2
    queue = iter(batches.items())
    with ThreadPoolExecutor(max_workers=workers_count) as workers:
        pending = set()
        try:
            pending.update(workers.submit(run_batch, name, settings, digest, catalog, output, stop, archive_root)
                           for name, settings in islice(queue, workers_count))
            while pending:
                ready, pending = wait(pending, timeout=1, return_when=FIRST_COMPLETED)
                for future in ready:
                    future.result()
                pending.update(workers.submit(run_batch, name, settings, digest, catalog, output, stop, archive_root)
                               for name, settings in islice(queue, len(ready)))
        finally:
            stop.set()


def paired(reference, candidate, reference_name="reward_v1"):
    results = {}
    rng = np.random.default_rng(20261201)
    for opponent in OPPONENTS:
        by_seed = {}
        wins = [0, 0]
        eligible, truncated = 0, 0
        for control, trial in zip(reference, candidate, strict=True):
            keys = ("matchId", "seed", "leg", "deck0", "deck1", "firstPlayer", "bot0", "bot1")
            if any(control[key] != trial[key] for key in keys):
                raise ValueError("Evaluation matches are not paired")
            side = control["leg"]
            if control[f"bot{1-side}"] != opponent:
                continue
            if control["status"] != "Finished" or trial["status"] != "Finished":
                truncated += 1
                continue
            won_before = control["winner"] == side
            won_after = trial["winner"] == side
            wins[0] += won_before
            wins[1] += won_after
            eligible += 1
            by_seed.setdefault(control["seed"], []).append(int(won_after) - int(won_before))
        interval = None
        if len(by_seed) > 1:
            blocks = np.asarray([(sum(block), len(block)) for block in by_seed.values()])
            samples = blocks[rng.integers(len(blocks), size=(10000, len(blocks)))].sum(axis=1)
            interval = np.quantile(samples[:, 0] / samples[:, 1], (0.025, 0.975)).tolist()
        results[opponent] = {"completed_pairs": eligible, "truncated_pairs": truncated,
                             f"{reference_name}_wins": wins[0], "dmc_wins": wins[1], "paired_seed_block_95": interval}
    return results


def cached_evaluation(output, name, settings, digest, catalog):
    folder = output / name
    cache = folder / "pairs.json"
    identity = {"config": settings, "policySha256": digest, "catalogFingerprint": catalog}
    if cache.is_file():
        record = read_json(cache)
        if any(record[key] != value for key, value in identity.items()):
            raise ValueError(f"Evaluation cache does not match the benchmark: {cache}")
        return record
    run = Path(read_json(folder / "result.json")["runDirectory"])
    rows, source = load_matches(run, settings, digest, catalog)
    keys = ("matchId", "seed", "leg", "deck0", "deck1", "firstPlayer", "bot0", "bot1", "status", "winner")
    record = {**identity, "sourceFingerprint": source, "runDirectory": str(run),
              "rows": [{key: row[key] for key in keys} for row in rows]}
    write_report(cache, record)
    return record


def write_inventory(output, number, previous):
    batches = {}
    for receipt in sorted(output.glob("*/result.json")):
        record = read_json(receipt)
        raw = Path(record["runDirectory"]).resolve()
        if not raw.is_relative_to(RESULTS.resolve()):
            raise ValueError(f"Unexpected run in DMC inventory: {raw}")
        batches[receipt.parent.name] = {"matches": record["matches"],
                                      "raw_directory": raw.relative_to(PROJECT).as_posix()}
    files = ["comparison.json", "verification.json", "verified-lessons.npz"]
    for name in ("candidate", *READINESS_CANDIDATES):
        files.extend(f"{name}/{file}" for file in ("training.json", "export.json", "best.pt", "learned-policy-v1.bin"))
    files.extend(path.relative_to(output).as_posix() for path in sorted(output.glob("eval-*/pairs.json")))
    write_report(output / "data-manifest.json", {"round": number,
                 "parent": previous.relative_to(PROJECT).as_posix() if previous else None,
                 "batches": batches, "compact_buffers": sorted(p.relative_to(output).as_posix()
                 for p in output.glob("collect-*/choices.npz")),
                 "checkpoints_and_reports": [name for name in files if (output / name).is_file()]})


def pack_batches(output, batches, spec, digest, catalog, *, strict_finished=False, readiness=False):
    buffers, fingerprints = [], set()
    for name, settings in batches.items():
        folder = output / name
        run = Path(read_json(folder / "result.json")["runDirectory"])
        rows, fingerprint = load_matches(run, settings, digest, catalog)
        fingerprints.add(fingerprint)
        truncated = sum(row["status"] != "Finished" for row in rows)
        if truncated:
            if strict_finished:
                raise ValueError(f"{name}: {truncated} collection games did not finish")
            print(f"{name}: excluded {truncated} truncated games", flush=True)
        path = folder / "choices.npz"
        ingest(run, path, spec, epsilon=settings.get("learnerEpsilonGreedy"), readiness=readiness)
        buffers.append(path)
    if len(fingerprints) != 1:
        raise ValueError("Collection used different runner source versions")
    return buffers


def execute_readiness_pilot(stage, output, batches, digest, catalog, collection_receipt):
    r1 = round_directory(1) / "candidate"
    if stage in ("all", "collect"):
        run_batches(batches, digest, catalog, output)
    if stage in ("all", "train"):
        pending = [(name, weight) for name, weight in zip(READINESS_CANDIDATES, (0.0, LESSON_WEIGHT), strict=True)
                   if not (output / name / "export.json").is_file()]
        if pending:
            spec = read_json(IMITATION / "export.json")["featureSpec"]
            buffers = pack_batches(output, batches, spec, digest, catalog, readiness=True)
            lessons = output / "verified-lessons.npz"
            pack_verified_lessons(collection_receipt, lessons, spec, readiness=True)
            for name, weight in pending:
                print(f"Training {name} (lesson loss weight {weight})", flush=True)
                train(buffers, output / name, IMITATION, epochs=READINESS_EPOCHS, initial=r1,
                      lesson_paths=[*buffers, lessons], lesson_kind="attack_readiness", lesson_weight=weight,
                      batch_size=READINESS_BATCH_SIZE, fixed_epochs=True)
    if stage in ("all", "eval"):
        directories = (BASELINE, r1, *(output / name for name in READINESS_CANDIDATES))
        policies = [policy_path(directory) for directory in directories]
        sources = {read_json(output / name / "result.json")["sourceFingerprint"] for name in batches}
        evaluations = {}
        for name, (policy, policy_hash) in zip(READINESS_EVALUATIONS, policies, strict=True):
            settings = config(policy, READINESS_EVALUATION_SEED, READINESS_SEEDS, OPPONENTS, ((0, 0),))
            run_batch(name, settings, policy_hash, catalog, output, Event())
            evaluations[name] = cached_evaluation(output, name, settings, policy_hash, catalog)
            sources.add(evaluations[name]["sourceFingerprint"])
            if len(sources) != 1:
                raise ValueError("Collection and evaluation used different runner source versions")
        reference, previous, outcomes, readiness = (evaluations[name]["rows"] for name in READINESS_EVALUATIONS)
        report = {
            "eval_seed": READINESS_EVALUATION_SEED,
            "eval_seeds": READINESS_SEEDS,
            "readiness_vs_outcomes": paired(outcomes, readiness, "outcomes_only"),
            "outcomes_vs_r1": paired(previous, outcomes, "r1"),
            "readiness_vs_r1": paired(previous, readiness, "r1"),
            "outcomes_vs_reward_v1": paired(reference, outcomes),
            "readiness_vs_reward_v1": paired(reference, readiness),
            "runs": {name: evaluation["runDirectory"] for name, evaluation in evaluations.items()},
        }
        write_report(output / "comparison.json", report)
        print(f"DMC readiness comparison completed: {output / 'comparison.json'}", flush=True)


def execute(args, output, batches, digest, evaluation_decks, eval_count, previous):
    if args.stage != "train" and not RUNNER.is_file():
        raise FileNotFoundError("Build the current Headless Windows Runner in Unity before collecting or evaluating.")
    collection_receipt = RESULTS / "LearnedReward/v3/verified-collection.json"
    original = read_json(collection_receipt)
    catalog = read_json(Path(original["runDirectory"]) / "run.json")["catalogFingerprint"]
    for source, expected in original["opponentSourceHashes"].items():
        if sha256(PROJECT / source).lower() != expected.lower():
            raise ValueError(f"Opponent source changed: {source}")
    if args.readiness_pilot:
        execute_readiness_pilot(args.stage, output, batches, digest, catalog, collection_receipt)
        return
    candidate = output / "candidate"
    if args.lesson_smoke:
        eval_seed = LESSON_SMOKE_SEED + 5
    else:
        eval_seed = 2026121901 if args.smoke else 2026121001
        reference_policy, reference_hash = policy_path(BASELINE)
        reference_settings = config(reference_policy, eval_seed, eval_count, OPPONENTS, evaluation_decks)
    baseline, prior_eval = None, None
    if previous and args.stage in ("all", "eval"):
        baseline = cached_evaluation(round_directory(1), "eval-reward-v1", reference_settings, reference_hash, catalog)
        prior_policy, prior_hash = policy_path(previous / "candidate")
        prior_settings = config(prior_policy, eval_seed, eval_count, OPPONENTS, evaluation_decks)
        prior_eval = cached_evaluation(previous, "eval-dmc", prior_settings, prior_hash, catalog)
    buffers = []
    if previous and args.stage in ("all", "train") and not (candidate / "export.json").is_file():
        buffers = [previous / name / "choices.npz" for name in sorted(batches)]
        for path in buffers:
            if not path.is_file():
                raise FileNotFoundError(f"Restore the previous round's compact training buffer: {path}")
    if args.stage in ("all", "collect"):
        run_batches(batches, digest, catalog, output)
    if args.stage in ("all", "train") and not (candidate / "export.json").is_file():
        spec = read_json(IMITATION / "export.json")["featureSpec"]
        new_batches = dict(sorted(batches.items())) if previous else batches
        buffers.extend(pack_batches(output, new_batches, spec, digest, catalog, strict_finished=args.lesson_smoke))
        if args.lesson_smoke:
            lessons = output / "verified-lessons.npz"
            pack_verified_lessons(collection_receipt, lessons, spec)
            train(buffers, candidate, IMITATION, epochs=1, initial=round_directory(1) / "candidate",
                  lesson_paths=[*buffers, lessons])
        else:
            train(buffers, candidate, IMITATION, epochs=1 if args.smoke else 6,
                  initial=previous / "candidate" if previous else None)
    if args.lesson_smoke and args.stage in ("all", "eval"):
        policy, policy_hash = policy_path(candidate)
        settings = config(policy, eval_seed, eval_count, OPPONENTS, evaluation_decks)
        run, rows, fingerprint = run_batch("eval-dmc", settings, policy_hash, catalog, output, Event())
        receipts = [read_json(output / name / "result.json") for name in batches]
        if any(receipt["sourceFingerprint"] != fingerprint for receipt in receipts):
            raise ValueError("Collection and model reload used different runner source versions")
        if any(row["status"] != "Finished" for row in rows):
            raise ValueError("The exported model did not complete its smoke evaluation")
        write_report(output / "verification.json", {"collected_matches": sum(row["matches"] for row in receipts),
                     "reload_matches": len(rows), "lesson_epsilon": LESSON_EPSILON, "policy_sha256": policy_hash,
                     "source_fingerprint": fingerprint, "reload_run": str(run)})
        print(f"DMC lesson smoke completed: {output / 'verification.json'}", flush=True)
        return
    if args.stage in ("all", "eval"):
        if read_json(candidate / "export.json")["hiddenSizes"] != HIDDEN:
            raise ValueError("Expected the 256/128 DMC candidate")
        stop = Event()
        if baseline is None:
            run_batch("eval-reward-v1", reference_settings, reference_hash, catalog, output, stop)
            baseline = cached_evaluation(output, "eval-reward-v1", reference_settings, reference_hash, catalog)
        eval_policy, eval_digest = policy_path(candidate)
        settings = config(eval_policy, eval_seed, eval_count, OPPONENTS, evaluation_decks)
        if not (output / "eval-dmc" / "pairs.json").is_file():
            run_batch("eval-dmc", settings, eval_digest, catalog, output, stop)
        current = cached_evaluation(output, "eval-dmc", settings, eval_digest, catalog)
        first_batch = output / next(iter(batches)) / "result.json"
        sources = {current["sourceFingerprint"], baseline["sourceFingerprint"], read_json(first_batch)["sourceFingerprint"]}
        if prior_eval:
            sources.add(prior_eval["sourceFingerprint"])
        if len(sources) != 1:
            raise ValueError("Collection and evaluation used different runner source versions")
        report = {"opponents": paired(baseline["rows"], current["rows"]), "eval_seed": eval_seed,
                  "eval_seeds": eval_count, "smoke": args.smoke, "hidden_sizes": HIDDEN,
                  "runs": {"eval-reward-v1": baseline["runDirectory"], "eval-dmc": current["runDirectory"]}}
        if prior_eval:
            report["versus_previous"] = paired(prior_eval["rows"], current["rows"], "previous_round")
        write_report(output / "comparison.json", report)
        print(f"DMC comparison completed: {output / 'comparison.json'}", flush=True)


def round_locked(output):
    try:
        with (output / "round.lock").open("rb") as lock:
            try:
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError as error:
                if error.errno != errno.EACCES:
                    raise
                return True
            return False
    except FileNotFoundError:
        return False


def show_status(output, batches, continuous, lesson_smoke=False, readiness_pilot=False):
    try:
        while True:
            active = round_locked(output)
            now = datetime.now().astimezone()
            completed = {name for name in batches if (output / name / "result.json").is_file()}
            total = sum(batch["detailedMatches"] for batch in batches.values())
            sealed = sum(batches[name]["detailedMatches"] for name in completed)
            report = output / ("verification.json" if lesson_smoke else "comparison.json")
            status = "COMPLETE" if report.is_file() else "LAUNCHER ACTIVE" if active else "NO ACTIVE LAUNCHER"
            print(f"[{now:%H:%M:%S}] {output.name}: {status} | collection batches {len(completed)}/{len(batches)}, "
                  f"saved matches {sealed}/{total}", flush=True)
            launcher_state = output / "launcher-state.json"
            if not active and not report.is_file() and launcher_state.is_file():
                final = read_json(launcher_state)
                print(f"  Launcher: {final['state']} at {final['utc']} | {final.get('message', final['stage'])}", flush=True)
            evaluation_names = READINESS_EVALUATIONS if readiness_pilot else ("eval-reward-v1", "eval-dmc")
            for name in (*batches, *evaluation_names):
                folder = output / name
                if (folder / "result.json").is_file():
                    if name.startswith("eval-"):
                        print(f"  {name}: complete", flush=True)
                    continue
                log = max(folder.glob("attempt-*.log"), default=None)
                if log is None:
                    continue
                try:
                    state = read_live_progress(log.with_suffix(".json"))
                except (FileNotFoundError, PermissionError, json.JSONDecodeError):
                    state = {}
                failure = log.with_suffix(".failure")
                if failure.is_file():
                    error = read_json(failure)
                    print(f"  {name}: FAILED at {error['utc']} | {error['message']}", flush=True)
                    continue
                if not state:
                    label = "waiting for first heartbeat" if active else "stopped before first heartbeat"
                    print(f"  {name}: {label} | {log.name}", flush=True)
                    continue
                age = max(0, (now - datetime.fromisoformat(state["utc"])).total_seconds()) if state.get("utc") else None
                archived = (folder / "raw" / log.stem).is_dir()
                label = state["state"]
                if label in ("running", "warming-up"):
                    if archived or not active:
                        label = "interrupted attempt"
                    elif age is not None and age >= POLL_GAP_SECONDS:
                        label = "waiting for heartbeat"
                timing = f"last heartbeat {age:.0f}s ago" if age is not None else "no heartbeat timestamp"
                print(f"  {name}: {label} {state.get('completed', 0)}/{state.get('expected', '?')} | "
                      f"{state.get('activeMatch') or '-'} turn={state.get('turn')} actions={state.get('actions')} | {timing}", flush=True)
                if state.get("error"):
                    print(f"    {state['error'].splitlines()[0]}", flush=True)
            if completed == batches.keys() and not report.is_file():
                for name in READINESS_CANDIDATES if readiness_pilot else ("candidate",):
                    candidate = output / name
                    if (candidate / "export.json").is_file():
                        print(f"  {name}: model exported.", flush=True)
                    elif (candidate / "training.json").is_file():
                        epochs = read_json(candidate / "training.json")["epochs"]
                        print(f"  {name}: {len(epochs)} epochs logged.", flush=True)
                else:
                    print("  Awaiting ingestion or first training epoch.", flush=True)
            if not continuous or not active or report.is_file():
                return
            time.sleep(5)
    except KeyboardInterrupt:
        print("Stopped watching. The training launcher was left alone.", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--smoke", action="store_true", help="verify both branches on small batches")
    mode.add_argument("--lesson-smoke", action="store_true", help="collect 24 games, train with replay lessons and verify the export")
    mode.add_argument("--readiness-pilot", action="store_true", help="collect 96 games and compare DMC with and without readiness lessons")
    parser.add_argument("--round", type=int, choices=range(1, 91), default=1, metavar="1-90")
    parser.add_argument("--stage", choices=("all", "collect", "train", "eval"), default="all")
    parser.add_argument("--prepare-only", action="store_true", help="print the scheduled sizes without launching")
    parser.add_argument("--status", action="store_true", help="read the current progress without launching")
    parser.add_argument("--watch", action="store_true", help="read the current progress every five seconds")
    args = parser.parse_args()
    if (args.lesson_smoke or args.readiness_pilot) and args.round != 1:
        parser.error("The lesson trials use R1 as their warm start")
    if args.smoke and args.round != 1:
        parser.error("--smoke uses the original small round-1 schedule")
    if args.readiness_pilot:
        output = DMC / "readiness-pilot-r1-v1"
    elif args.lesson_smoke:
        output = DMC / "lesson-smoke-r1-v1"
    else:
        output = DMC / "fresh-256-smoke" if args.smoke else round_directory(args.round)
    previous = round_directory(args.round - 1) if args.round > 1 else None
    initial = round_directory(1) if args.lesson_smoke or args.readiness_pilot else previous
    policy, digest = ("", "") if args.status or args.watch else policy_path(initial / "candidate" if initial else IMITATION)
    if args.readiness_pilot:
        batches = readiness_pilot_collection(policy)
        evaluation_decks, eval_count = ((0, 0),), READINESS_SEEDS
    elif args.lesson_smoke:
        batches = lesson_smoke_collection(policy)
        evaluation_decks, eval_count = ((0, 0),), 1
    else:
        batches = collection(policy, args.smoke, args.round)
        evaluation_decks = ((0, 0),) if args.smoke else ((0, 0), (1, 1), (0, 1))
        eval_count = 1 if args.smoke else 10
    if args.status or args.watch:
        show_status(output, batches, args.watch, args.lesson_smoke, args.readiness_pilot)
        return
    if args.prepare_only:
        if args.readiness_pilot:
            if args.stage in ("all", "eval"):
                policy_path(BASELINE)
            if args.stage != "train" and not RUNNER.is_file():
                raise FileNotFoundError(f"Missing headless runner: {RUNNER}")
            if args.stage in ("all", "collect"):
                for opponent in OPPONENTS:
                    games = sum(settings["detailedMatches"] for name, settings in batches.items()
                                if name.startswith(f"collect-{opponent.lower()}-"))
                    print(f"Collect {opponent}: {games} detailed games; epsilon={LESSON_EPSILON}")
                print(f"Collection seeds: {READINESS_COLLECTION_SEED}-{READINESS_COLLECTION_SEED + READINESS_SEEDS - 1}")
            if args.stage in ("all", "train"):
                print(f"Pack traces and train two R1 warm-start candidates for {READINESS_EPOCHS} fixed epochs;"
                      f" batch size {READINESS_BATCH_SIZE}, lesson weights 0 and {LESSON_WEIGHT}.")
            if args.stage in ("all", "eval"):
                per_opponent = 2 * READINESS_SEEDS
                total = per_opponent * len(OPPONENTS) * len(READINESS_EVALUATIONS)
                print(f"Evaluate {total} games: {per_opponent} per opponent per policy across "
                      f"{len(READINESS_EVALUATIONS)} policies. Seed start: {READINESS_EVALUATION_SEED}.")
            print(f"Output: {output}")
        elif args.lesson_smoke:
            for name, settings in batches.items():
                print(f"{name}: {settings['detailedMatches']} detailed games, epsilon={settings['learnerEpsilonGreedy']}")
            print(f"24 collection games, one training epoch and 6 model reload games. Output: {output}")
        else:
            evaluations = (2 if previous else 4) * len(OPPONENTS) * len(evaluation_decks) * eval_count
            print(f"Round {args.round}: {sum(c['detailedMatches'] for c in batches.values()):,} collection games in "
                  f"{len(batches)} batches and {evaluations} new evaluation games. Output: {output}")
        return
    output.mkdir(parents=True, exist_ok=True)
    with (output / "round.lock").open("a+b") as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as error:
            raise RuntimeError(f"A DMC process already holds the round lock: {output}") from error
        keep_awake = ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)
        if not keep_awake:
            print("Windows did not grant an idle-sleep request for this run.", file=sys.stderr)
        launcher_state = output / "launcher-state.json"
        state = {"state": "running", "stage": args.stage, "utc": datetime.now().astimezone().isoformat()}
        try:
            write_report(launcher_state, state)
            execute(args, output, batches, digest, evaluation_decks, eval_count, previous)
            state["state"] = "completed stage"
        except KeyboardInterrupt:
            state["state"] = "interrupted"
            raise
        except Exception as error:
            state.update(state="failed", message=str(error))
            raise
        finally:
            try:
                state["utc"] = datetime.now().astimezone().isoformat()
                write_report(launcher_state, state)
                write_inventory(output, args.round, initial if args.readiness_pilot else previous)
            finally:
                if keep_awake:
                    ctypes.windll.kernel32.SetThreadExecutionState(ES_CONTINUOUS)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        print("Interrupted. Completed batches and original traces were preserved.", file=sys.stderr)
        sys.exit(130)
