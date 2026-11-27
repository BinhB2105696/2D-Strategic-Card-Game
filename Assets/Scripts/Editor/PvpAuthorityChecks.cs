using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

// Pure checks shared by the Editor diagnostic and standalone development check; not shipped in Players.
public static class PvpAuthorityChecks
{
    private sealed class FixtureModifier : IContinuousModifier
    {
        private readonly int amount;
        public FixtureModifier(int amount) { this.amount = amount; }
        public int ModifyHealth(CardInstance source, CardInstance target) => 0;
        public int ModifyAttack(CardInstance source, CardInstance target) => amount;
        public int ModifyDefense(CardInstance source, CardInstance target) => 0;
    }

    public static int Run()
    {
        int checks = 0;
        void Check(bool success, string message)
        { if (!success) throw new InvalidOperationException(message); checks++; }
        CardDefinition Card(int index, int attack = 300) => new CardDefinition("pvp_fixture_" + index,
            "Fixture " + index, index == 9 ? CardCategory.Trap : CardCategory.Monster, "",
            default, default, default, 600, attack, 200, 1, default, default, 0,
            index == 9 ? CardSpeed.Speed2 : CardSpeed.Speed1);
        var cards = Enumerable.Range(0, 10).Select(index => Card(index)).ToArray();
        string[] deck = cards.SelectMany(card => Enumerable.Repeat(card.CardId, 3)).ToArray();
        string fingerprint = PvpCatalogFingerprint.Compute(cards);
        Check(fingerprint == PvpCatalogFingerprint.Compute(cards.Reverse()), "Unstable catalog ordering.");
        Check(fingerprint != PvpCatalogFingerprint.Compute(cards.Select((card, index) => index == 0 ? Card(0, 301) : card)),
            "Stat changes did not invalidate compatibility.");
        CardDefinition WithModifier(int amount) => new CardDefinition("modifier", "Modifier", CardCategory.Spell, "",
            default, default, default, 0, 0, 0, 0, SpellType.Equip, default, 0, CardSpeed.Speed1,
            new[] { new EffectDefinition("boost", EffectTriggerType.ManualActivation, EffectKind.Continuous,
                EffectPhaseMask.Any, EffectTurnScope.EitherTurn, EffectActivationWindow.OpenGameState,
                EffectActivationSource.Standard, null, null, EffectTargetType.OwnMonster, 1, null,
                continuousModifiers: new IContinuousModifier[] { new FixtureModifier(amount) }) });
        Check(PvpCatalogFingerprint.Compute(new[] { WithModifier(100) }) !=
            PvpCatalogFingerprint.Compute(new[] { WithModifier(200) }), "Private modifier amount was omitted from compatibility.");
        string Validate(string[] ids) => ids.Length == 30 && ids.GroupBy(id => id).All(group => group.Count() <= 3)
            ? null : "Invalid fixture deck.";
        PvpDuelAuthority New(uint seed) => new PvpDuelAuthority(cards, fingerprint, seed, Validate);
        var authority = New(42);
        Check(authority.Ready(0, "wrong", "Player", deck) != null, "Version mismatch accepted.");
        Check(authority.Ready(0, fingerprint, "Player", new[] { "unknown" }) != null, "Unknown card accepted.");
        Check(authority.Ready(2, fingerprint, "Player", deck) != null, "Invalid actor accepted.");
        Check(authority.Ready(0, fingerprint, "<b>A</b>", deck) == null && !authority.View(0).started,
            "Match started before both players were ready.");
        Check(authority.Ready(1, fingerprint, "B", deck) == null, "Valid ready rejected.");
        Check(!authority.View(0).started && authority.View(0).opening.round == 1 &&
            authority.TakePresentation(0).Length == 0, "Ready started the duel before Rock Paper Scissors.");
        Guid salt0 = Guid.NewGuid(), salt1 = Guid.NewGuid();
        string id = authority.View(0).matchId;
        Check(authority.CommitOpening(0, 1, DuelOpening.Commitment(id, 1, 0, DuelOpeningChoice.Rock, salt0)) == null,
            "The first opening choice could not be locked.");
        Check(authority.RevealOpening(0, 1, DuelOpeningChoice.Rock, salt0.ToString("N")) != null &&
            authority.View(1).opening.first == DuelOpeningChoice.None, "An opening choice was exposed before both locked.");
        Check(authority.CommitOpening(1, 1, DuelOpening.Commitment(id, 1, 1, DuelOpeningChoice.Rock, salt1)) == null &&
            authority.RevealOpening(0, 1, DuelOpeningChoice.Paper, salt0.ToString("N")) != null,
            "A player could change a locked opening choice.");
        Check(authority.RevealOpening(0, 1, DuelOpeningChoice.Rock, salt0.ToString("N")) == null &&
            authority.View(1).opening.first == DuelOpeningChoice.None, "One reveal leaked before resolution.");
        Check(authority.RevealOpening(1, 1, DuelOpeningChoice.Rock, salt1.ToString("N")) == null &&
            authority.View(0).opening.round == 2 && authority.View(0).opening.resultRound == 1 &&
            authority.View(0).opening.winner == -1 && !authority.View(0).started,
            "A tie must start a fresh opening round without dealing cards.");
        Check(authority.ConfirmOpening(0, 1) != null &&
            authority.CommitOpening(0, 1, DuelOpening.Commitment(id, 1, 0, DuelOpeningChoice.Rock, salt0)) != null,
            "A stale opening message changed the next round.");
        ResolveOpening(authority, 0);
        authority.BoardReady(0); authority.BoardReady(1);
        PvpMatchView first = authority.View(0);
        Check(first.activePlayer == 0 && first.firstPlayerSeat == 1, "The winner did not go first.");
        PvpPresentationBatch[] opening = authority.TakePresentation(0);
        Check(opening.Length >= 2 && opening[0].opening &&
            opening.Skip(1).SelectMany(batch => batch.events).Any(cue =>
                cue.type == GameEventType.EnergyRefreshed || cue.type == GameEventType.EnergyRefreshSkipped),
            "The opening deal or Recovery effects are missing from the presentation.");
        Check(first.started && first.phase == TurnPhase.Main.ToString() && first.turn == 1,
            "Opening automatic steps did not reach Main.");
        Check(first.players[0].hand.Length == first.players[0].handCount && first.players[1].hand.Length == 0,
            "Perspective leaked the opposing hand.");
        Check(!first.names[0].Contains("<"), "Untrusted name markup was retained.");
        Check(authority.Act(1, first.revision, 0) != null, "Wrong-turn action accepted.");
        Check(authority.Act(0, first.revision, -1) != null, "Invalid action index accepted.");
        Check(first.options.Length > 0 && authority.Act(0, first.revision, first.options[0].index) == null,
            "Legal action rejected.");
        int after = authority.View(0).revision;
        Check(authority.Act(0, first.revision, first.options[0].index) != null && authority.View(0).revision == after,
            "Duplicate/stale request changed the state.");
        authority.Surrender(0);
        Check(authority.View(0).outcome == "Loss" && authority.View(1).outcome == "Win", "Surrender outcome is wrong.");
        authority.Cancel();
        Check(authority.View(1).outcome == "Win", "Disconnect overwrote a completed result.");
        var disconnected = New(43);
        disconnected.Ready(0, fingerprint, "A", deck); disconnected.Ready(1, fingerprint, "B", deck);
        ResolveOpening(disconnected, 0);
        disconnected.Forfeit(1, "Disconnected");
        Check(disconnected.View(0).outcome == "Win" && disconnected.View(1).outcome == "Loss",
            "Disconnected player was not given an immediate defeat.");
        bool testedSet = false;
        for (uint seed = 1; seed <= 32 && !testedSet; seed++)
        {
            var trial = New(seed);
            trial.Ready(0, fingerprint, "A", deck); trial.Ready(1, fingerprint, "B", deck);
            ResolveOpening(trial, 0);
            trial.BoardReady(0); trial.BoardReady(1);
            PvpMatchView view = trial.View(0);
            for (int page = 0; page * PvpDuelAuthority.PageSize < view.optionTotal; page++)
            {
                var set = trial.View(0, page).options.FirstOrDefault(option => option.text.StartsWith("SetTrap"));
                if (set == null) continue;
                Check(trial.Act(0, view.revision, set.index) == null, "SetTrap failed through the host adapter.");
                PvpPublicCard own = trial.View(0).players[0].spells.First(card => card != null);
                PvpPublicCard enemy = trial.View(1).players[0].spells.First(card => card != null);
                Check(own.known && own.faceDown && !enemy.known && enemy.faceDown &&
                    enemy.cardId == "" && enemy.hp == 0 && enemy.atk == 0,
                    "Opponent face-down identity or stats leaked.");
                testedSet = true; break;
            }
        }
        Check(testedSet, "No face-down privacy case was exercised.");
        var complete = New(123);
        complete.Ready(0, fingerprint, "A", deck); complete.Ready(1, fingerprint, "B", deck);
        ResolveOpening(complete, 1);
        complete.BoardReady(0); complete.BoardReady(1);
        // Read only our adapter's session for the test policy; no private Core mutation.
        var hostSession = (GameSession)typeof(PvpDuelAuthority)
            .GetField("session", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(complete);
        var replayDeck = deck.Select(id => cards.First(card => card.CardId == id)).ToArray();
        var replay = GameSession.Create(GameConfig.CreateDefault(), 123, replayDeck, replayDeck, 1);
        var seeded = GameSession.Create(GameConfig.CreateDefault(), 123, replayDeck, replayDeck);
        Check(complete.View(0).firstPlayerSeat == 2 && replay.Log.Header.FirstPlayerIndex == 1 &&
            seeded.State.Players[0].Hand.Select(card => card.InstanceId)
                .SequenceEqual(replay.State.Players[0].Hand.Select(card => card.InstanceId)) &&
            seeded.State.Random.NextInt(100) == GameSession.Create(GameConfig.CreateDefault(), 123, replayDeck, replayDeck, 1)
                .State.Random.NextInt(100),
            "Forcing the first seat changed the seeded deal or RNG sequence.");
        int presentedRevision = 0;
        int replayed = 0;
        void CheckPresentation()
        {
            var reference = new List<string>();
            while (replayed < hostSession.Log.Actions.Count)
            {
                ActionResult applied = replay.TryApply(hostSession.Log.Actions[replayed++].Action);
                if (!applied.Succeeded) throw new InvalidOperationException("Reference replay rejected a host action.");
                reference.AddRange(applied.Events.Select(cue => $"{cue.Type}:{cue.PlayerIndex}:{cue.Phase}:{cue.Amount}"));
            }
            var stream = complete.TakePresentation(0);
            var guestStream = complete.TakePresentation(1);
            if (stream.Length != guestStream.Length ||
                !stream.SelectMany(batch => batch.events)
                    .Select(cue => $"{cue.type}:{cue.player}:{cue.phase}:{cue.amount}").SequenceEqual(reference) ||
                !guestStream.SelectMany(batch => batch.events)
                    .Select(cue => $"{cue.type}:{cue.player}:{cue.phase}:{cue.amount}").SequenceEqual(reference))
                throw new InvalidOperationException("PvP event order differs from the local rules replay.");
            for (int index = 0; index < stream.Length; index++)
            {
                presentedRevision++;
                if (stream[index].board.presentationSequence != presentedRevision ||
                    guestStream[index].board.presentationSequence != presentedRevision ||
                    stream[index].board.players[1].hand.Length != 0 ||
                    guestStream[index].board.players[0].hand.Length != 0)
                    throw new InvalidOperationException("The presentation sequence or hidden hand differs by seat.");
            }
        }
        CheckPresentation();
        var bot = new EasyBot();
        bool sawPublicGrave = false;
        for (int step = 0; step < 2000 && !complete.View(0).finished; step++)
        {
            int actor = hostSession.State.InteractionPlayerIndex;
            var legal = GameRules.GetLegalActions(hostSession.State, actor).ToList();
            GameAction selected = bot.ChooseAction(BotGameStateView.Create(hostSession.State, actor), legal);
            int index = legal.IndexOf(selected);
            string error = complete.Act(actor, complete.View(actor).revision, index);
            if (error != null) throw new InvalidOperationException("Full-match host adapter rejected a legal bot action: " + error);
            CheckPresentation();
            PvpMatchView perspective = complete.View(actor);
            if (perspective.players[1 - actor].hand.Length != 0)
                throw new InvalidOperationException("Opposing hand leaked during full match.");
            for (int player = 0; player < 2; player++)
            {
                var actual = hostSession.State.Players[player].Graveyard;
                if (actual.Count == 0) continue;
                if (!perspective.players[player].grave.Select(card => card.cardId)
                    .SequenceEqual(actual.Reverse().Select(card => card.Definition.CardId)))
                    throw new InvalidOperationException("Public Graveyard contents/order differ from the rules.");
                sawPublicGrave = true;
            }
        }
        Check(complete.View(0).finished && hostSession.State.IsFinished, "Host adapter did not finish a complete rules-driven match.");
        Check(sawPublicGrave, "Public Graveyard was not exercised.");
        Check(presentedRevision > 2, "The full match did not present any gameplay batches.");
        string firstOutcome = complete.View(0).outcome, secondOutcome = complete.View(1).outcome;
        Check((firstOutcome == "Win" && secondOutcome == "Loss") ||
            (firstOutcome == "Loss" && secondOutcome == "Win") || (firstOutcome == "Draw" && secondOutcome == "Draw"),
            "Rules-driven terminal views disagree.");
        double now = 100;
        var timed = new PvpDuelAuthority(cards, fingerprint, 17, Validate, () => now);
        timed.Ready(0, fingerprint, "A", deck); timed.Ready(1, fingerprint, "B", deck);
        ResolveOpening(timed, 0);
        now += 500; timed.Tick();
        Check(!timed.View(0).clockStarted && timed.View(0).turn == 1, "Clock ran before boards finished loading.");
        timed.BoardReady(0); timed.Tick();
        Check(!timed.View(0).clockStarted, "Clock started with only one board loaded.");
        timed.BoardReady(1);
        int beforeTimeout = timed.View(0).revision;
        now += 119; timed.Tick();
        Check(timed.View(0).turn == 1 && Math.Abs(timed.View(0).seconds[0] - 1) < .01, "120-second budget is inaccurate.");
        now += 2; timed.Tick();
        Check(timed.View(0).turn == 2 && timed.View(0).activePlayer == 1 && timed.View(1).seconds[1] == 120,
            "Timeout did not legally end the turn or reset the next player's budget.");
        Check(timed.Act(0, beforeTimeout, 0) != null, "Late action was accepted after timeout.");
        PvpMatchView endOptions = timed.View(1, 0, null, new PvpActionQuery { type = "EndTurn" });
        Check(endOptions.options.All(option => option.type == "EndTurn"), "Action filtering changed option types.");
        var filtered = timed.View(1, 0, null, new PvpActionQuery { type = "EnterEndPhase" });
        if (filtered.options.Length > 0)
            Check(timed.Act(1, filtered.revision, filtered.options[0].index) == null, "Filtered action lost its original legal-action index.");
        timed.Forfeit(0, "Disconnected");
        Check(timed.View(1).outcome == "Win" && timed.View(0).outcome == "Loss", "Host-side disconnect outcome is wrong.");
        return checks;
    }

    internal static void ResolveOpening(PvpDuelAuthority authority, int winner)
    {
        PvpMatchView view = authority.View(0);
        int round = view.opening.round;
        var first = winner == 0 ? DuelOpeningChoice.Rock : DuelOpeningChoice.Scissors;
        var second = winner == 0 ? DuelOpeningChoice.Scissors : DuelOpeningChoice.Rock;
        Guid salt0 = Guid.NewGuid(), salt1 = Guid.NewGuid();
        if (authority.CommitOpening(0, round, DuelOpening.Commitment(view.matchId, round, 0, first, salt0)) != null ||
            authority.CommitOpening(1, round, DuelOpening.Commitment(view.matchId, round, 1, second, salt1)) != null ||
            authority.RevealOpening(0, round, first, salt0.ToString("N")) != null ||
            authority.RevealOpening(1, round, second, salt1.ToString("N")) != null ||
            authority.View(0).opening.winner != winner || authority.ConfirmOpening(0, round) != null ||
            authority.View(0).started || authority.ConfirmOpening(1, round) != null || !authority.View(1).started)
            throw new InvalidOperationException("The opening could not resolve and confirm the winning seat.");
    }
}
