# HANDOFF - Finish the playable game

Updated 2026-11-24. Workspace `D:\Unity\Projects\2D-Strategic-Card-Game`, branch `main`.
Read root `AGENTS.md` first. This handoff supersedes the older DMC continuation plan.

## Current goal

Freeze bot work on 24 November and finish the playable Unity game by the end of 30 November. The delivery schedule is in `README.md`.

- **25–26 November:** Build a first Windows player. Finish essential duel UI, input locking and readable draw, summon, attack, KO and effect-chain animations. Play one full PvE match from menu to results.
- **27–28 November:** Finish room-code online PvP. On two clients, create and join a room, play a full match, verify turn/state/result synchronization, and test leaving or disconnecting.
- **29–30 November:** Fix demo-blocking issues and test the complete Windows player folder outside Unity. Save screenshots, video and bot results for the thesis.
- **1–3 December:** Write the thesis. **4–6 December:** Review the game and bots, rehearse the demo and practice thesis defense answers in English.

## Start the game work here

1. In Unity, use **Card Game > App Shell > Build Development Windows**. Launch `Build/AppShellWindows/CardGame.exe` outside the Editor with its supporting files alongside it.
2. Run one full PvE match and record flow, input-lock and presentation failures. Use the observed failures to choose the first UI or animation fix.
3. Use the existing room-code flow for the two-client PvP check. Full Windows and PvP acceptance are pending at this checkpoint.

## LearnedBot checkpoint

- Keep frozen Reward v1 (128/64) as the simulation baseline. Its policy is in `SimulationResults/LearnedReward/v1/candidate/learned-policy-v1.bin`, SHA-256 `c10959beecbac7f0658ff7c2f7f39fa613ec12b7fc7eb622063cc6ccc0d23f30`. Keep the sibling `best.pt` and `export.json` for future work. These local artifacts live outside Git.
- `LearnedBot.ChooseSummonPosture` picks the matching legal Defense summon when Battle is unavailable or the summoned monster cannot attack that turn due to energy, attack count or its card effect. The v3 check verified all 10 remaining switches and found Defense on all 124 eligible choices. The two arms won 17/48 games apiece.
- Keep `learnedBattlePlan` off by default. On 192 games across 96 fresh pairs, baseline and planner each won 40/96 (Easy 17/32, Normal 11/32, Hard 12/32). The planner changed 24 choices across 14 already-won games and flipped zero results.
- The board-rebuild scorecard pilots and early-defense trainer remain research tools. DMC R1/R2 won 31/180 and 27/180 on the evaluation where Reward v1 won 70/180. Historical DMC data was offloaded by the user. Leave DMC paused.
- The shipped PvE menu uses Easy, Normal and original Hard (96 iterations). LearnedBot work here is simulation-only. The rules/catalog/AI schema remain `6/4/3`.

## Resume LearnedBot when time permits

Start with early- and mid-game losses in retained traces. Compare legal attack order, energy retention and defense through the opponent's next reply. Use only actor-visible information. Label recurring choices with a clear downside, compare a small pilot to frozen Reward v1 with the posture rule, and use paired fresh seeds with swapped sides against original Easy, Normal and Hard. Promote a candidate only after a gameplay gain.

Retained receipts under `SimulationResults/LearnedReward/`: `battle-plan-v1/comparison.json`, `summon-posture-rule-v3/comparison.json` and `board-rebuild-scorecard-v1/targeted-pilot-seed-2026126101/report.json`. See `Docs/AI_EXPERIMENT_LOG.md` for historical DMC evidence.

For future verification from Windows CMD, after agreeing on the run with the user:

```cmd
cd /d "D:\Unity\Projects\2D-Strategic-Card-Game"
powershell.exe -NoProfile -File ".\Tools\Simulation\Build-TrainingRunner.ps1"
".\SimulationResults\TrainingEnvironment\python312_cpu\Scripts\python.exe" -B ".\Tools\Simulation\run_reward_summon_posture_check.py" --all-blockers
```

Build only if the simulation runner is absent or stale. The completed reports can be inspected directly. Get explicit approval before any new long simulation or training run, with the exact commands, game counts, expected time, disk use and artifact locations.
