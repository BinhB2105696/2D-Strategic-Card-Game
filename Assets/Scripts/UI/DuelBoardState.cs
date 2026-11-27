using System;
using System.Collections.Generic;
using System.Linq;

// Both modes render and select from this view. Network cards are detached
// display objects and the host supplies the only legal action list for them.
internal sealed class DuelBoardState
{
    internal const string HiddenCardId = "__duel_hidden";

    private static readonly CardDefinition hiddenCard = new CardDefinition(
        HiddenCardId, "Hidden card", CardCategory.Trap, "", default, default, default,
        0, 0, 0, 0, default, default, 0, default);

    internal sealed class Player
    {
        internal int PlayerIndex, Health, AvailableEnergy, DeckCount;
        internal IReadOnlyList<CardInstance> Deck, Hand, MonsterZones, SpellTrapZones, Graveyard;
        internal CardInstance FieldSpell;
    }

    internal int CurrentPlayerIndex, InteractionPlayerIndex, TurnNumber, WinnerPlayerIndex;
    internal TurnPhase CurrentPhase;
    internal RecoveryStep CurrentRecoveryStep;
    internal bool IsFinished, HasOpenResponseWindow, HasPendingTriggeredEffect;
    internal ResponseWindowType ResponseType;
    internal int ChainLinks;
    internal long TriggerSource;
    internal EffectDefinition TriggerEffect;
    internal IReadOnlyList<Player> Players;

    private readonly GameState local;
    private readonly IReadOnlyList<GameAction> actions;
    private readonly Dictionary<long, CardInstance> visibleCards;

    internal DuelBoardState(GameState state)
    {
        local = state;
        CurrentPlayerIndex = state.CurrentPlayerIndex;
        InteractionPlayerIndex = state.InteractionPlayerIndex;
        TurnNumber = state.TurnNumber;
        CurrentPhase = state.CurrentPhase;
        CurrentRecoveryStep = state.CurrentRecoveryStep;
        IsFinished = state.IsFinished;
        WinnerPlayerIndex = state.WinnerPlayerIndex;
        HasOpenResponseWindow = state.HasOpenResponseWindow;
        HasPendingTriggeredEffect = state.HasPendingTriggeredEffect;
        if (state.ActiveChain != null)
        {
            ResponseType = state.ActiveChain.WindowType;
            ChainLinks = state.ActiveChain.Links.Count;
        }
        if (state.PendingTriggeredEffect != null)
        {
            TriggerSource = state.PendingTriggeredEffect.SourceInstanceId;
            TriggerEffect = state.PendingTriggeredEffect.Effect;
        }
        Players = state.Players.Select(player => new Player
        {
            PlayerIndex = player.PlayerIndex, Health = player.Health, AvailableEnergy = player.AvailableEnergy,
            DeckCount = player.Deck.Count, Deck = player.Deck, Hand = player.Hand, MonsterZones = player.MonsterZones,
            SpellTrapZones = player.SpellTrapZones, Graveyard = player.Graveyard, FieldSpell = player.FieldSpell
        }).ToArray();
    }

    internal DuelBoardState(PvpMatchView view, IReadOnlyDictionary<string, CardDefinition> catalog,
        IReadOnlyList<GameAction> legal)
    {
        actions = legal;
        visibleCards = new Dictionary<long, CardInstance>();
        CurrentPlayerIndex = view.activePlayer;
        InteractionPlayerIndex = view.interactionPlayer;
        TurnNumber = view.turn;
        CurrentPhase = (TurnPhase)Enum.Parse(typeof(TurnPhase), view.phase);
        CurrentRecoveryStep = (RecoveryStep)view.recoveryStep;
        IsFinished = view.finished;
        WinnerPlayerIndex = view.outcome == "Win" ? view.seat : view.outcome == "Loss" ? 1 - view.seat : -1;
        HasOpenResponseWindow = view.response;
        HasPendingTriggeredEffect = view.trigger;
        ResponseType = (ResponseWindowType)view.responseType;
        ChainLinks = view.chainLinks;
        TriggerSource = view.triggerSource;
        var players = new Player[2];
        for (int seat = 0; seat < players.Length; seat++)
        {
            PvpPlayerView player = view.players[seat];
            int owner = seat;
            players[seat] = new Player
            {
                PlayerIndex = seat, Health = player.health, AvailableEnergy = player.energy,
                DeckCount = player.deckCount, Deck = Array.Empty<CardInstance>(),
                Hand = seat == view.seat
                    ? player.hand.Select(card => DisplayCard(card, owner, CardZone.Hand, catalog)).ToArray()
                    : view.opponentHand.Select(id => Hidden(id, owner, CardZone.Hand)).ToArray(),
                MonsterZones = player.monsters.Select(card => DisplayCard(card, owner, CardZone.MonsterZone, catalog)).ToArray(),
                SpellTrapZones = player.spells.Select(card => DisplayCard(card, owner, CardZone.SpellTrapZone, catalog)).ToArray(),
                Graveyard = player.grave.Reverse().Select(card => DisplayCard(card, owner, CardZone.Graveyard, catalog)).ToArray(),
                FieldSpell = DisplayCard(player.field, seat, CardZone.FieldZone, catalog)
            };
        }
        Players = players;
        foreach (PvpPublicCard card in view.deckChoices ?? Array.Empty<PvpPublicCard>())
            DisplayCard(card, view.seat, CardZone.Deck, catalog);
        CardInstance source = FindCard(TriggerSource);
        if (source != null && view.triggerEffect >= 0 && view.triggerEffect < source.Definition.Effects.Count)
            TriggerEffect = source.Definition.Effects[view.triggerEffect];
    }

    internal IReadOnlyList<GameAction> LegalActions =>
        local != null ? GameRules.GetLegalActions(local, InteractionPlayerIndex) : actions;

    internal CardInstance FindCard(long id)
    {
        if (local != null)
            return local.FindCard(id);
        return visibleCards.TryGetValue(id, out CardInstance card) ? card : null;
    }

    private CardInstance Hidden(long id, int owner, CardZone zone)
    {
        var card = new CardInstance(id, owner, hiddenCard);
        card.MoveToZone(zone, true);
        visibleCards.Add(id, card);
        return card;
    }

    private CardInstance DisplayCard(PvpPublicCard data, int owner, CardZone zone,
        IReadOnlyDictionary<string, CardDefinition> catalog)
    {
        if (data == null || data.instanceId <= 0) return null;
        if (!data.known) return Hidden(data.instanceId, owner, zone);
        var card = new CardInstance(data.instanceId, owner, catalog[data.cardId]);
        if (zone == CardZone.MonsterZone)
            card.Summon(data.position == "Defense" ? BattlePosition.Defense : BattlePosition.Attack);
        else
            card.MoveToZone(zone, data.faceDown);
        if (card.Definition.IsMonster)
        {
            card.ModifyMaximumHealth(data.maxHp - card.Definition.BaseHealth);
            card.ReceiveDamage(Math.Max(0, card.MaximumHealth - data.hp));
            card.ModifyAttack(data.atk - card.Definition.BaseAttack);
            card.ModifyDefense(data.def - card.Definition.BaseDefense);
            if (data.energy > 0) card.AllocateEnergy(data.energy);
        }
        visibleCards.Add(card.InstanceId, card);
        return card;
    }
}
