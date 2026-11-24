"""Check the LearnedBot posture rule against 48 retained Reward v1 games."""
import argparse
from collections import Counter
import msvcrt
from pathlib import Path
from threading import Event

from run_dmc_round import BASELINE, OPPONENTS, PROJECT, RESULTS, RUNNER, config, load_matches, paired, policy_path, read_json, run_batch, sha256, write_report
from run_reward_rebuild_scorecard import BLOCK_SEEDS, DECKS, FIRST_SEED, RECEIPT, card_for, former_batch, fresh_game
from train_reward_early_defense import summon_pair


OUTPUT = RESULTS / "LearnedReward/summon-posture-rule-v1"
# Current rules-v6 card with CannotAttackOnSummonTurn in the retained replay corpus.
REST_ON_SUMMON = {"logistics_squire"}


def posture_choices(steps, all_blockers=False):
    for step in steps:
        action = step["action"]
        if action["type"] != "SummonMonster" or action["position"] not in ("Attack", "Defense"):
            continue
        if summon_pair(step):
            yield step
        elif all_blockers and (not any(a["type"] == "AdvancePhase" for a in step["legalActions"])
                               or card_for(step["policy"], step["selectedActionIndex"]) in REST_ON_SUMMON):
            other = "Defense" if action["position"] == "Attack" else "Attack"
            if {**action, "position": other} not in step["legalActions"]:
                continue
            yield step


def verify_game(old_run, old, new_run, new, all_blockers=False):
    before = fresh_game(old_run, old)[-1]
    after = fresh_game(new_run, new)[-1]
    old_choices = list(posture_choices(before, all_blockers))
    new_choices = list(posture_choices(after, all_blockers))
    if any(step["action"]["position"] == "Attack" for step in new_choices):
        raise ValueError(f"Attack summon still selected when an eligible Defense swap exists: {new['matchId']}")
    first = next((step for step in old_choices if step["action"]["position"] == "Attack"), None)
    if first is None:
        if old["actionDigest"] != new["actionDigest"] or old["finalStateHash"] != new["finalStateHash"]:
            raise ValueError(f"An unaffected game changed: {new['matchId']}")
    else:
        replacement = next((step for step in after if step["sequence"] == first["sequence"]), None)
        expected = {**first["action"], "position": "Defense"}
        if (replacement is None or replacement["stateHash"] != first["stateHash"]
                or replacement["action"] != expected):
            raise ValueError(f"First change was not the equivalent Defense summon: {new['matchId']}")
    return first is not None, old_choices, new_choices


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare-only", action="store_true", help="verify the retained comparison and print the schedule")
    parser.add_argument("--all-blockers", action="store_true", help="compare the expanded rule with the energy-only rule")
    args = parser.parse_args()
    if not RUNNER.is_file():
        raise FileNotFoundError(f"Missing headless runner: {RUNNER}")
    policy, digest = policy_path(BASELINE)
    receipt = read_json(RECEIPT)
    catalog = read_json(Path(receipt["runDirectory"]) / "run.json")["catalogFingerprint"]
    for source, expected in receipt["opponentSourceHashes"].items():
        if sha256(PROJECT / source).lower() != expected.lower():
            raise ValueError(f"Opponent source changed: {source}")
    old_run, reference, old_source = former_batch(policy, digest, catalog)
    settings = config(policy, FIRST_SEED, BLOCK_SEEDS, OPPONENTS, DECKS)
    settings["detailedMatches"] = len(reference)
    output = OUTPUT
    reference_name = "reward_v1"
    if args.all_blockers:
        prior = read_json(OUTPUT / "comparison.json")
        old_run = Path(prior["new_run"])
        reference, old_source = load_matches(old_run, settings, digest, catalog)
        if old_source != prior["new_build"]:
            raise ValueError("The previous posture report no longer matches its runner.")
        output = OUTPUT.with_name("summon-posture-rule-v3")
        reference_name = "energy_rule"
    if args.prepare_only:
        affected = sum(any(step["action"]["position"] == "Attack"
                           for step in posture_choices(fresh_game(old_run, match)[-1], args.all_blockers))
                       for match in reference)
        if affected == 0:
            raise ValueError("The reference does not include any summon that should change.")
        print(f"{len(reference)} detailed games, {len(reference) // len(OPPONENTS)} per opponent.")
        print(f"Matched seeds {FIRST_SEED}-{FIRST_SEED + BLOCK_SEEDS - 1}; two decks and swapped seats.")
        print(f"Retained reference: {old_run}")
        print(f"Reference games with a posture to correct: {affected}.")
        print(f"Output: {output}")
        return

    output.mkdir(parents=True, exist_ok=True)
    with (output / "round.lock").open("a+b") as lock:
        lock.seek(0)
        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        run, current, source = run_batch("with-rule", settings, digest, catalog, output, Event(), output)
        if source == old_source:
            raise ValueError("The posture check needs the rebuilt runner.")
        outcomes = paired(reference, current, reference_name)
        checks = {opponent: Counter() for opponent in OPPONENTS}
        for old, new in zip(reference, current, strict=True):
            if old["status"] != "Finished" or new["status"] != "Finished":
                raise ValueError(f"Posture check did not finish both games: {new['matchId']}")
            affected, old_choices, new_choices = verify_game(old_run, old, run, new, args.all_blockers)
            side = new["leg"]
            tally = checks[new[f"bot{1-side}"]]
            tally["games_with_confirmed_first_swap"] += affected
            tally["reference_attack_summons"] += sum(step["action"]["position"] == "Attack" for step in old_choices)
            tally["new_attack_summons"] += sum(step["action"]["position"] == "Attack" for step in new_choices)
            tally["reference_eligible_summons"] += len(old_choices)
            tally["new_eligible_summons"] += len(new_choices)
            tally["wins_gained"] += old["winner"] != side and new["winner"] == side
            tally["wins_lost"] += old["winner"] == side and new["winner"] != side
        write_report(output / "comparison.json", {
            "policySha256": digest, "matched_games": len(reference), "first_seed": FIRST_SEED,
            "reference_run": str(old_run), "new_run": str(run), "reference_build": old_source, "new_build": source,
            "opponents": outcomes, "posture_checks": checks,
        })
        print(f"Reward v1 summon posture check complete: {output / 'comparison.json'}", flush=True)


if __name__ == "__main__":
    main()
