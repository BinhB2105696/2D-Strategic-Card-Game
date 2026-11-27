using System;

[Serializable]
public sealed class PvpMatchMessage
{
    public int protocol = PvpRoomProtocol.Version;
    public string kind, fingerprint, name, matchId;
    public string[] deck;
    public int revision, action, page, avatar;
    public bool finishTurn;
    public int openingRound;
    public DuelOpeningChoice openingChoice;
    public string openingCommitment, openingNonce;
    public PvpActionQuery query;
    public PvpMatchView view;
    public PvpPresentationBatch presentation;
    public PvpActionPage actionPage;
}

[Serializable]
public sealed class PvpMatchView
{
    public string matchId, phase, outcome, reason, notice;
    public int revision, seat, activePlayer, interactionPlayer, turn, optionTotal, optionPage;
    public bool started, finished, myReady, opponentReady, clockStarted, response, trigger;
    public float[] seconds;
    public int timerActor, logSequence;
    public int presentationSequence, recoveryStep, chainLinks, responseType, triggerEffect = -1;
    public int firstPlayerSeat;
    public PvpOpeningView opening;
    public long triggerSource;
    public long[] opponentHand;
    public PvpPublicCard[] deckChoices;
    public PvpActionQuery query;
    public PvpActionChoices choices;
    public string[] names, log;
    public int[] avatars;
    public PvpPlayerView[] players;
    public PvpActionOption[] options;
}

[Serializable]
public sealed class PvpOpeningView
{
    public int round, resultRound;
    public int winner = -1;
    public bool myCommitted, bothCommitted, myRevealed, myConfirmed;
    public DuelOpeningChoice first, second;
}

[Serializable]
public sealed class PvpPresentationBatch
{
    public PvpMatchView board;
    public PvpPresentationEvent[] events;
    public bool opening;
}

[Serializable]
public sealed class PvpPresentationEvent
{
    public GameEventType type;
    public int player, amount;
    public long card, target;
    public TurnPhase phase;

    internal GameEvent ToEvent() => new GameEvent(type, player, card, target, amount, phase);
}

[Serializable]
public sealed class PvpActionPage
{
    public string matchId;
    public int revision, offset, total;
    public PvpLegalAction[] entries;
}

[Serializable]
public sealed class PvpLegalAction
{
    public GameActionType type;
    public long source;
    public int zone, amount;
    public BattlePosition position;
    public long[] targets, tributes;

    internal GameAction ToAction(int seat) =>
        new GameAction(type, seat, source, zoneIndex: zone, amount: amount,
            battlePosition: position, tributeInstanceIds: tributes, targetInstanceIds: targets);
}

[Serializable]
public sealed class PvpPlayerView
{
    public int health, energy, maxEnergy, deckCount, handCount, graveCount;
    public PvpPublicCard[] hand, monsters, spells, grave;
    public PvpPublicCard field;
}

[Serializable]
public sealed class PvpPublicCard
{
    public string cardId, name, position;
    public long instanceId;
    public bool known, monster, faceDown;
    public int hp, maxHp, atk, def, energy, attackRequirement;
}

[Serializable]
public sealed class PvpActionOption
{
    public int index;
    public string text;
    public string type;
    public long source;
}

[Serializable]
public sealed class PvpActionQuery
{
    public long source;
    public string type, position;
    public int zone = -1, amount = -1;
    public long[] targets = new long[0], tributes = new long[0];
}

[Serializable]
public sealed class PvpActionChoices
{
    public string[] types = new string[0], positions = new string[0], transitions = new string[0];
    public int[] zones = new int[0], amounts = new int[0];
    public long[] sources = new long[0], targets = new long[0], tributes = new long[0];
    public int targetCount, tributeCount;
}
