# HANDOFF - LearnedBot cross-attacker confirmation
Updated 2026-11-22. Workspace: `D:\Unity\Projects\2D-Strategic-Card-Game`. Branch: `main`.
Read root `AGENTS.md` and this file first. Use the experiment log only for targeted evidence.

## AI/ML training priority

**When training the AI bot, prioritize the fastest, most direct way to improve gameplay. Avoid following a routine for its own sake or repeating poorly defined experiments while the model still struggles with basic skills.**

- Goal: strong win rates against fixed Easy and Normal, and a verified edge over 50% against original 96-iteration Hard. Keep rules, deck catalog and opponent strength fixed. Use actor-visible information and legal actions only.
- Rules/catalog/AI schema are `6/4/3`. Easy, Normal and Hard are the existing PvE bots. Hard is an information-set search bot and uses Normal for guidance and fallback. Frozen Reward v1 (128/64) is the active LearnedBot baseline.

## Resume here - 3,072-game confirmation

The large cross-attacker confirmation had not started as of this handoff. This is the third long batch the user wants to run. It evaluates a tactical correction on Reward v1 using new seeds. It does not train another DMC model.

Run in Windows CMD:

```cmd
cd /d "D:\Unity\Projects\2D-Strategic-Card-Game"
".\SimulationResults\TrainingEnvironment\python312_cpu\Scripts\python.exe" -B ".\Tools\Simulation\run_learned_attack_ranking.py" --large
```

- The existing `Build/Simulation/CardGameSimulation.exe` matches the successful 1,200-game pilot. Use it on this machine. Rebuild via Card Game > Simulation > Build Headless Windows Runner if the executable is missing or the preflight reports a stale build.
- Four preflight games verify the runner. Then 3,072 games in 16 resumable batches compare original Reward v1 with the same policy plus `learnedAttackKoBonus=2.3`. There are 128 new seeds, two matched decks, swapped sides and 512 games per arm against each of the three original bots. Estimate about three hours.
- Output is `SimulationResults/LearnedDmc/cross-attacker-confirm-v1/`. Completion message: `Attack ranking comparison completed`. Read `comparison.json`; use the batch `result.json`, `attempt-*.json` and logs to check progress or failures. The same command reuses completed batches after Ctrl+C. Preserve the pilot and confirmation separately.
- Once complete, verify 3,072 games and report paired wins gained/lost, seed-block intervals and affected games against each opponent. Treat immediate KOs as a tactical metric and win rate on fresh seeds as the decision metric. Keep Reward v1 as the fallback. If the gain remains small, test the order of two attacks on existing replay before another large batch.

## Evidence and local artifacts

- `Docs/AI_EXPERIMENT_LOG.md` is the append-only record. The cross-attacker rule predicted 247/247 resolved attacks and improved clean-KO choices from 34/110 to 90/110 on separate Normal replay. The 1,200-game pilot had Easy 103/200 -> 103/200, Normal 71/200 -> 72/200 and Hard 66/200 -> 66/200; 101 decisions changed across 80 games. Receipts: `SimulationResults/LearnedDmc/cross-attacker-v1/report.json` and `SimulationResults/LearnedDmc/cross-attacker-pilot-v1/comparison.json`.
- DMC 256/128 R1 and R2 won 31/180 and 27/180 on the matched benchmark versus 70/180 for Reward v1. Epsilon-greedy cut action deviations from 75.46% to 7.63% and recovered 13/96 wins versus 0/96 for standard softmax and 14/96 for greedy. A separate offline ranking adjustment did not clear its retention gate. See the experiment log before repeating these approaches.
- Live turn coaching is paused at the user's request. The optional code and records are preserved.
- Keep `SimulationResults/LearnedReward/v1/candidate/`, the `LearnedReward/v3/verified-collection.json` receipt and its `run.json` under `Runs/rules-v6/catalog-v4/ai-v3/20261120_074240_ee3588ee`. The confirmation preflight reads these files. Keep the CPU Python environment and existing runner; these local prerequisites are Git-ignored.
- The user archived the original DMC R1/R2 traces and old runner/rules-v4/legacy data to Google Drive and cleaned the originals from D:. Keep the compact `choices.npz` buffers, checkpoints and reports. Restore archived traces at their original relative paths only if replay or dataset regeneration requires them. See `SimulationResults/LearnedDmc/fresh-256-r001/data-manifest.json` and the corresponding R2 manifest.

## Git checkpoint

- Previous pushed checkpoint: `f9763d2` (Hard PvE and targeted LearnedBot training). This checkpoint adds the subsequent AI work and this handoff. Verify the exact revision with `git log -1`.
