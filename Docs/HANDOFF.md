# HANDOFF – Thesis and defense

Project: `D:\Unity\Projects\2D-Strategic-Card-Game`. Branch: `main`. Updated 1 December 2026 (Bangkok).
Read root `AGENTS.md`. The game is frozen while the thesis and defense are prepared. Read project files only.
If a defect is found, report evidence and impact and propose a fix and verification plan. Wait for explicit approval before changing the game.

## Start here
- Continue the English thesis from `C:\Users\Moderator\Downloads\Development-of-a-2D-Strategic-Card-Game-Thesis.docx`. Use Downloads for final Word files and an external temporary folder for QA. If the file is open in Word, preserve any user edits.
- Inputs in Downloads: `ThesisTemplate_HQP.docx` (English cover and structure), `MauLuanVan-NienLuan.docx` (presentation rules), `Bao_Cao_Luan_Van_Tot_Nghiep.docx` and `Thesis_Incident_Management_AI.docx` (structure examples only, no content reuse).
- Keep the two template covers, A4, Times New Roman 13 for body, 1.2 spacing, margins top/bottom 3 cm, left 3.5 cm, right 2 cm, and 80-page body limit excluding appendices. Front matter uses lower-case Roman numerals. Include English Abstract (100–150 words) and Vietnamese Tóm lược as the template rules require.
- Confirm class/cohort, advisor full name and academic title, submission month/year, and acknowledgments with the author. Student and registered title are in `README.md`.
- Existing draft has six chapters, references and two appendices, data-backed tables/plots, diagrams, editable equations, and Vietnamese insertion notes. Word showed 33 pages. Refresh fields with Ctrl+A, F9 after edits, then inspect pagination and fields in Word.

## Content and evidence
- App: 6,000 LP, 4 starting cards, 5 default maximum Energy, 30–40 cards per deck. Distinguish LP and persistent monster HP, allocated Energy and available Energy, posture, tributes and rank KO penalties. Verify special-case damage in `GameRules.cs` before editing equations.
- Explain Unity authoring with `CardEffectData.cs`, `Assets/Scripts/Effects/`, `Assets/Scripts/Core/Effects/` and `Docs/CARD_EFFECT_RULES.md`. Walk through timing, condition, cost, targets, validation, resolution and events. Explain why rules, presentation and reusable components are separate.
- PvP uses Relay, anonymous Unity Authentication, Netcode for GameObjects and host authority. See `PvpRoomConnection.cs`, `PvpRoomProtocol.cs`, `PvpCatalogFingerprint.cs`, `PvpDuelAuthority.cs`. Verify compatibility claims at the connection approval boundary and distinguish host authority from a dedicated server.
- The playable lineup is Easy, Normal and original Hard (96 iterations). LearnedBot, Reward v1 and DMC are simulation research. Explain Easy priorities, Normal tactical scoring/forecast, Hard information-set search and fallback, imitation, full-game reward and DMC as distinct methods.
- `Docs/AI_EXPERIMENT_LOG.md:100`: rules/catalog/AI schema 6/4/3, 280 replay-verified matches, 42,298 decisions, 8,493 forced choices excluded. Mixed train/validation/test 23,898/4,806/5,101, disjoint seed groups 20/4/4. Rows were counted against the manifest in `SimulationResults/Datasets/hard_normal_main_v2/mixed_hard_normal/`.
- `SimulationResults/TrainingRuns/rules-v6-imitation_20261119_083127/test_evaluation.json`: mixed 63.32% Top-1 and 87.14% Top-3 on 5,101 choices. Top-k is teacher agreement. Match win rate is a separate measure. The draft cites an actual reserved row at seed 630001, sequence 4.
- `SimulationResults/LearnedCheckpointComparison/reward-v1-development/` and `reward-v1-hard-probe/`: CSV-verified mixed to Reward v1 wins Easy 52/96 to 58/96, Normal 37/96 to 39/96, separate Hard probe 12/32 to 13/32. Hard interval includes zero.
- `SimulationResults/LearnedDmc/fresh-256-r001/comparison.json` and `fresh-256-r002/comparison.json`: Reward v1 70/180, R1 31/180, R2 27/180. R2 is backed by its retained comparison; candidate CSV was absent at the recorded path. Do not infer improvement or decline between rounds beyond the reported uncertainty.
- `SimulationResults/LearnedDmc/cross-attacker-confirm-v1/comparison.json` and its CSVs: 3,072 finished games / 1,536 pairs, one net extra win against Normal, unchanged Easy/Hard totals. Evaluation only, with training and detailed trace collection disabled.
- Frozen Reward v1 checkpoint is `SimulationResults/LearnedReward/v1/candidate/learned-policy-v1.bin` (SHA-256 in sibling `export.json`). Preserve `best.pt` and experiment artifacts. No new dataset or training needed to finish the thesis. Request approval if a specific additional comparison is needed.

## Remaining work
- Fill screenshots using the Vietnamese notes in Word: representative cards, effect components in Unity Inspector, home/deck builder, live duel/results, and PvP on two devices. Remove each insertion note after adding its image. Record incompatible-version refusal only if observed.
- Obtain final device/build-specific EXE and APK results. Android APK 0.3.0 from 29 Nov passed build, signature verification and Editor preflight. The local Windows EXE found on disk was from 25 Nov. The user reported no obvious problem in exploratory play. Use observed evidence for each case and mark unverified cases pending.
- Prepare English defense notes and rehearse 4–6 Dec. For each feature or method, explain the problem, concrete steps, reason for the design, alternatives and trade-offs, edge cases and evidence. Lead a short demo from deck setup to a real duel action, then explain a verified replay and paired bot result.
- The release checkpoint leaves local drafts, generated runner scene/catalog changes, and generated build/cache files in place. Continue the thesis from the Downloads copy. Do not clean or stage leftover files as part of thesis work.
