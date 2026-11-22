"""Run the paired turn-coaching pilot from CMD and exchange actor-visible decisions."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import time
import uuid

from run_learned_fundamentals_evaluation import PROJECT, read, read_live_progress


OUTPUT = PROJECT / "SimulationResults/LearnedTurnCoach/v1"
PROGRESS = OUTPUT / "progress.json"
FIRST_SEED = 2026112601
SEEDS = 2
GAMES = 8 * SEEDS


def config_for(artifact):
    return {
        "schemaVersion": 1, "projectRoot": str(PROJECT),
        "learnedPolicyPath": artifact.relative_to(PROJECT).as_posix(),
        "firstSeed": FIRST_SEED, "seedCount": SEEDS, "warmupMatches": 0, "detailedMatches": GAMES,
        "maxTurns": 200, "maxActions": 10000, "maxMatchSeconds": 180, "decisionWarningMs": 1000,
        "coachOwnTurn": 2, "coachDecisionTimeoutSeconds": 1200,
        "matchups": [{"player0Bot": bot, "player1Bot": "Hard", "deck0": deck, "deck1": deck, "swapBots": True}
                     for deck in (0, 1) for bot in ("Coached", "Learned")],
    }


def pending_request():
    if not PROGRESS.exists():
        return None
    try:
        status = read_live_progress(PROGRESS)
    except (FileNotFoundError, PermissionError):
        return None
    if status["state"] != "running" or not status.get("runDirectory"):
        return None
    folder = Path(status["runDirectory"]) / "coach"
    pending = [path for path in folder.glob("*.request.json")
               if not any((folder / (path.name.split(".")[0] + suffix)).exists() for suffix in (".choice", ".expired"))]
    if len(pending) > 1:
        raise RuntimeError("Multiple unanswered requests in one run")
    return (pending[0], read(pending[0])) if pending else None


def present(packet):
    state = packet["state"]
    entities = state["entities"]
    fields = state["globalFeatures"]
    positions = {0: "None", 1: "Attack", 2: "Defense"}

    def card(i):
        return None if i < 0 else {"entity": i, "card": entities[i]["cardId"] or "hidden"}

    own_hand = [card(i) for i, e in enumerate(entities) if e["features"][:2] == [0, 1]]
    board = []
    for i, entity in enumerate(entities):
        row = entity["features"]
        if row[1] not in (2, 3, 5):
            continue
        info = {**card(i), "owner": "own" if row[0] == 0 else "enemy", "zone": row[1], "slot": row[2]}
        if row[3] and row[1] == 2:
            info.update(position=positions[row[6]], hp=round(1000*row[7]), atk=round(1000*row[9]),
                        def_=round(1000*row[10]), energy=round(5*row[11]), attack_cost=round(5*row[12]),
                        attacks_left=row[15], summoned_this_turn=bool(row[17]))
        board.append(info)
    actions = []
    for index, (name, action) in enumerate(zip(packet["actionTypes"], state["legalActions"], strict=True)):
        _, zone, amount, position = action["features"]
        info = {"index": index, "type": name}
        for key, value in (("source", card(action["source"])), ("zone", zone if zone >= 0 else None),
                           ("energy", round(5*amount) or None), ("position", positions[position] if position else None),
                           ("targets", [card(i) for i in action["targets"]] or None),
                           ("tributes", [card(i) for i in action["tributes"]] or None)):
            if value is not None:
                info[key] = value
        actions.append(info)
    return {"id": packet["id"], "turn": packet["turn"], "phase": packet["phase"],
            "response": bool(fields[4]), "trigger": bool(fields[5]), "baseline_index": packet["baselineIndex"],
            "own_lp": round(1000*fields[6]), "enemy_lp": round(1000*fields[7]), "energy": round(5*fields[8]),
            "own_hand": own_hand, "enemy_hand_size": round(10*fields[15]), "board": board,
            "retaliation": state["retaliationMarks"], "actions": actions}


def answer(identifier, index_text):
    pending = pending_request()
    if pending is None or pending[1]["id"] != identifier:
        raise ValueError("This is not the current coach request")
    path, packet = pending
    index = int(index_text)
    if not 0 <= index < len(packet["state"]["legalActions"]):
        raise ValueError("Choose a listed action index")
    choice = path.with_name(f"{identifier}.choice")
    temp = path.with_name(f"{identifier}.{uuid.uuid4().hex}.tmp")
    temp.write_text(str(index), encoding="ascii")
    try:
        temp.rename(choice)
    finally:
        temp.unlink(missing_ok=True)


def trace_rows(run, row):
    with (run / "traces" / row["trace"]).open(encoding="utf-8-sig") as stream:
        return list(map(json.loads, stream))


def turn_metrics(trace, seat, turn):
    counts = {"attacks": 0, "summons": 0, "enemy_lp_damage": 0, "own_lp_damage": 0,
              "enemy_kos": 0, "own_kos": 0, "own_monsters_before_end": None, "own_monsters_next_main": None}
    scope = False
    for row in trace:
        if row["record"] == "attempt":
            scope = row["turn"] == turn
            if (counts["own_monsters_next_main"] is None and row["turn"] == turn + 2 and row["phase"] == "Main"
                    and row["action"]["player"] == seat and row["policyInputJson"]):
                state = json.loads(row["policyInputJson"])
                if state["globalFeatures"][2:6] == [1, 1, 0, 0]:
                    counts["own_monsters_next_main"] = sum(e["features"][:2] == [0, 2] for e in state["entities"])
            if scope and row["action"]["player"] == seat:
                kind = row["action"]["type"]
                counts["attacks"] += kind == "Attack"
                counts["summons"] += kind == "SummonMonster"
                if kind == "EndTurn" and row["policyInputJson"]:
                    state = json.loads(row["policyInputJson"])
                    counts["own_monsters_before_end"] = sum(e["features"][:2] == [0, 2] for e in state["entities"])
        if row["record"] == "accepted" and scope:
            for event in row["events"]:
                who = "own" if event["PlayerIndex"] == seat else "enemy"
                if event["Type"] == "PlayerDamaged":
                    counts[f"{who}_lp_damage"] += event["Amount"]
                if event["Type"] == "MonsterDestroyed":
                    counts[f"{who}_kos"] += 1
    return counts


def paired_turn(run, coached, control, own_turn):
    seed, deck, leg = coached["seed"], coached["deck0"], coached["leg"]
    if (seed, deck, leg, coached["firstPlayer"]) != (control["seed"], control["deck0"], control["leg"], control["firstPlayer"]):
        raise ValueError("Different seed, deck or seat in paired games")
    traces = [trace_rows(run, row) for row in (control, coached)]
    if any(trace[0]["botProfiles"][1-leg]["iterations"] != 96 or
           trace[0]["botProfiles"][1-leg]["learnedRootRanking"] for trace in traces):
        raise ValueError("Expected full-strength Hard in both arms")
    manual = [r for r in traces[1] if r["record"] == "attempt" and "coachDecision" in r]
    overrides = sum(r["selectedActionIndex"] != r["coachDecision"]["baselineIndex"] for r in manual)
    if len(manual) != coached["coachDecisions"] or overrides != coached["coachOverrides"]:
        raise ValueError("Coaching counters disagree with trace")
    turn = 2 * (own_turn - 1) + (1 if leg == coached["firstPlayer"] else 2)
    if manual:
        first = manual[0]
        original = next(r for r in traces[0] if r["record"] == "attempt" and r["sequence"] == first["sequence"])
        if (first["stateHash"] != original["stateHash"] or first["policyHash"] != original["policyHash"] or
                first["coachDecision"]["baselineIndex"] != original["selectedActionIndex"]):
            raise ValueError("The paired states differ before the first coached decision")
    accepted = {r["sequence"] for r in traces[1] if r["record"] == "accepted"}
    plan = []
    for step in manual:
        decision = step["coachDecision"]
        identifier = decision["requestId"]
        state = json.loads(step["policyInputJson"])
        packet = read(run / "coach" / f"{identifier}.request.json")
        picked = int((run / "coach" / f"{identifier}.choice").read_text(encoding="ascii"))
        if (step["sequence"] not in accepted or step["turn"] != turn or step["action"]["player"] != leg
                or packet["id"] != identifier or packet["state"] != state or picked != step["selectedActionIndex"]
                or not 0 <= picked < len(state["legalActions"])):
            raise ValueError(f"Unverified coached choice: {identifier}")
        plan.append({"policy": state, "selected_action_index": picked, "baseline_index": decision["baselineIndex"],
                     "phase": step["phase"], "sequence": step["sequence"]})
    metrics = {"seed": seed, "deck": deck, "side": leg, "turn": turn, "coached_choices": len(manual),
               "overrides": overrides, "control_win": control["winner"] == leg, "coached_win": coached["winner"] == leg,
               "control_turn": turn_metrics(traces[0], leg, turn), "coached_turn": turn_metrics(traces[1], leg, turn),
               "control_trace": control["trace"], "coached_trace": coached["trace"]}
    return metrics, plan


def summarize(status, config, policy_hash):
    run = Path(status["runDirectory"])
    metadata = read(run / "run.json")
    if (status["state"] != "completed" or status["completed"] != GAMES
            or metadata["learnedPolicySha256"] != policy_hash
            or (metadata["rulesVersion"], metadata["catalogVersion"], metadata["aiContract"]["schema"]) != (6, 4, 3)
            or any(metadata["config"].get(k) != val for k, val in config.items())):
        raise ValueError(f"Unexpected coaching run: {run}")
    with (run / "matches.jsonl").open(encoding="utf-8-sig") as stream:
        rows = list(map(json.loads, stream))
    expected = {(seed, deck, leg, bot) for seed in range(FIRST_SEED, FIRST_SEED + SEEDS) for deck in (0, 1)
                for leg in (0, 1) for bot in ("Learned", "Coached")}
    indexed = {}
    for row in rows:
        leg = row["leg"]
        if (row["status"] != "Finished" or row.get("error") or row["deck0"] != row["deck1"]
                or row[f"bot{1-leg}"] != "Hard" or row["winner"] not in (-1, 0, 1)):
            raise ValueError(f"Unexpected match: {row['matchId']}")
        key = (row["seed"], row["deck0"], leg, row[f"bot{leg}"])
        expected.remove(key)
        indexed[key] = row
    if expected:
        raise ValueError(f"Incomplete comparison: {run}")
    pairs, demonstrations = [], []
    for seed, deck, leg, bot in sorted(indexed):
        if bot != "Coached":
            continue
        coached, control = indexed[seed, deck, leg, bot], indexed[seed, deck, leg, "Learned"]
        pair, plan = paired_turn(run, coached, control, config["coachOwnTurn"])
        pairs.append(pair)
        if plan:
            demonstrations.append({"metrics": pair, "plan": plan})
    summary = {"run_directory": str(run), "matches": len(rows), "pairs": pairs,
               "control_wins": sum(r["control_win"] for r in pairs), "coached_wins": sum(r["coached_win"] for r in pairs)}
    (OUTPUT / "comparison.json").write_text(json.dumps(summary, indent=2, allow_nan=False), encoding="utf-8")
    (OUTPUT / "demonstrations.jsonl").write_text("".join(json.dumps(row) + "\n" for row in demonstrations), encoding="utf-8")
    print(f"Coaching pilot complete: {OUTPUT / 'comparison.json'}", flush=True)


def run(prepare_only):
    artifact = PROJECT / "SimulationResults/LearnedReward/v1/candidate/learned-policy-v1.bin"
    export = read(artifact.with_name("export.json"))
    digest = hashlib.sha256(artifact.read_bytes()).hexdigest()
    if export["dataset"] != "full_game_reward_v1" or export["artifactSha256"] != digest:
        raise ValueError("Expected frozen Reward v1")
    config = config_for(artifact)
    OUTPUT.mkdir(parents=True, exist_ok=True)
    config_path = OUTPUT / "config.json"
    config_path.write_text(json.dumps(config, indent=2), encoding="utf-8")
    if prepare_only:
        print(f"Prepared {GAMES} games and {GAMES // 2} coached turns: {config_path}")
        return
    if PROGRESS.exists():
        summarize(read(PROGRESS), config, digest)
        return
    subprocess.run(["git", "diff", "--quiet", "8fdb490", "--", "Assets/Scripts/Bots", "Assets/Scripts/Core/EasyBot.cs"],
                   cwd=PROJECT, check=True)
    runner = PROJECT / "Build/Simulation/CardGameSimulation.exe"
    if not runner.is_file():
        raise FileNotFoundError("Build the updated Windows headless runner in Unity first")
    log = OUTPUT / "player.log"
    with subprocess.Popen([str(runner), "-batchmode", "-nographics", "-logFile", str(log),
                           "--simulation-config", str(config_path), "--simulation-progress", str(PROGRESS)], cwd=PROJECT) as process:
        seen = None
        try:
            while process.poll() is None:
                pending = pending_request()
                if pending and pending[1]["id"] != seen:
                    seen = pending[1]["id"]
                    print(f"Waiting for coach (turn {pending[1]['turn']} {pending[1]['phase']})", flush=True)
                time.sleep(1)
        except BaseException:
            if process.poll() is None:
                process.terminate()
            raise
        if process.returncode:
            raise RuntimeError(f"Unity runner exited with code {process.returncode}. Inspect {log}.")
    summarize(read(PROGRESS), config, digest)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_mutually_exclusive_group()
    commands.add_argument("--prepare-only", action="store_true")
    commands.add_argument("--peek", action="store_true")
    commands.add_argument("--choose", nargs=2, metavar=("REQUEST_ID", "INDEX"))
    args = parser.parse_args()
    if args.peek:
        pending = pending_request()
        print(json.dumps(present(pending[1]) if pending else {"pending": False}, ensure_ascii=True, indent=2))
    elif args.choose:
        answer(*args.choose)
    else:
        run(args.prepare_only)
