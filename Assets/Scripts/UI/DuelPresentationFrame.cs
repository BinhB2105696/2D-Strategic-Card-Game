using System.Collections.Generic;

// Input to the duel animation player. It contains values, not a live rules session.
internal sealed class DuelPresentationFrame
{
    internal sealed class Player
    {
        public int Health { get; }
        public int Energy { get; }
        public IReadOnlyList<BotCardView> Deck { get; }
        public IReadOnlyList<BotCardView> Hand { get; }
        public IReadOnlyList<BotCardView> Graveyard { get; }
        public IReadOnlyList<BotCardView> MonsterZones { get; }
        public IReadOnlyList<BotCardView> SpellTrapZones { get; }
        public BotCardView FieldSpell { get; }

        internal Player(DuelBoardState.Player player, Dictionary<long, BotCardView> cardsById)
        {
            Health = player.Health;
            Energy = player.AvailableEnergy;
            Deck = CaptureCards(player.Deck, cardsById);
            Hand = CaptureCards(player.Hand, cardsById);
            Graveyard = CaptureCards(player.Graveyard, cardsById);
            MonsterZones = CaptureCards(player.MonsterZones, cardsById);
            SpellTrapZones = CaptureCards(player.SpellTrapZones, cardsById);
            FieldSpell = CaptureCard(player.FieldSpell, cardsById);
        }
    }

    private readonly Dictionary<long, BotCardView> cardsById = new Dictionary<long, BotCardView>();

    public int ViewingPlayer { get; }
    public int TurnNumber { get; }
    public TurnPhase Phase { get; }
    public RecoveryStep RecoveryStep { get; }
    public bool HasOpenResponseWindow { get; }
    public bool IsFinished { get; }
    public int WinnerPlayerIndex { get; }
    public IReadOnlyList<Player> Players { get; }

    // The local match can supply card art for a flip later in the animation.
    // Online frames must use only data the host has disclosed to that seat.
    internal DuelPresentationFrame(DuelBoardState state, int viewingPlayer)
    {
        ViewingPlayer = viewingPlayer;
        TurnNumber = state.TurnNumber;
        Phase = state.CurrentPhase;
        RecoveryStep = state.CurrentRecoveryStep;
        HasOpenResponseWindow = state.HasOpenResponseWindow;
        IsFinished = state.IsFinished;
        WinnerPlayerIndex = state.WinnerPlayerIndex;
        Players = new[] { new Player(state.Players[0], cardsById), new Player(state.Players[1], cardsById) };
    }

    internal BotCardView FindCard(long instanceId) =>
        cardsById.TryGetValue(instanceId, out BotCardView card) ? card : null;

    private static BotCardView[] CaptureCards(IReadOnlyList<CardInstance> cards,
        Dictionary<long, BotCardView> cardsById)
    {
        var result = new BotCardView[cards.Count];
        for (int index = 0; index < cards.Count; index++)
            result[index] = CaptureCard(cards[index], cardsById);
        return result;
    }

    private static BotCardView CaptureCard(CardInstance card, Dictionary<long, BotCardView> cardsById)
    {
        if (card == null)
            return null;
        var view = new BotCardView(card);
        cardsById.Add(view.InstanceId, view);
        return view;
    }
}
