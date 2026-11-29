using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Sound = AppGameAudio.Cue;

// Plays accepted GameEvents over the previously rendered board. The core has
// already resolved each action; these objects never change gameplay state.
public sealed class DuelPresentationController : MonoBehaviour
{
    internal const int InputBlockerOrder = 21;
    private sealed class CardBefore
    {
        public BotCardView Card;
        public CardZone Zone;
        public int Owner;
        public int Index;
        public bool FaceDown;
        public int Health;
        public int MaximumHealth;
        public int Attack;
        public int Defense;
        public int Energy;
        public RectTransform Visual;
    }

    private sealed class BoardBefore
    {
        public int ViewingPlayer;
        public int TurnNumber;
        public TurnPhase Phase;
        public RecoveryStep RecoveryStep;
        public readonly int[] Health = new int[2];
        public readonly int[] Energy = new int[2];
        public readonly Dictionary<long, CardBefore> Cards =
            new Dictionary<long, CardBefore>();
    }

    [Header("Runtime presentation timing")]
    [SerializeField, Range(0.1f, 1.2f)] private float cardMoveSeconds = 0.38f;
    [SerializeField, Range(0.1f, 0.8f)] private float fastDrawSeconds = 0.2f;
    [SerializeField, Range(0.1f, 0.8f)] private float recoveryDrawSeconds = 0.32f;
    [SerializeField, Range(0.3f, 1f)] private float recoveryStepSeconds = 0.65f;
    [SerializeField, Range(0.08f, 0.8f)] private float cardFlipSeconds = 0.24f;
    [SerializeField, Range(0.08f, 0.8f)] private float attackSeconds = 0.32f;
    [SerializeField, Range(0.08f, 1f)] private float numberSeconds = 0.5f;
    [SerializeField, Range(0.08f, 1f)] private float bannerSeconds = 0.38f;
    [SerializeField] private AnimationCurve motionCurve =
        AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

    private readonly List<GameEvent> pendingEvents = new List<GameEvent>();
    private DuelPresentationFrame playbackFrame;
    private bool waitingForConfirmation;
    private readonly Dictionary<long, RectTransform> ghosts =
        new Dictionary<long, RectTransform>();
    private readonly Dictionary<long, int> visibleMonsterHealth =
        new Dictionary<long, int>();
    private readonly Dictionary<long, int> visibleMonsterEnergy =
        new Dictionary<long, int>();
    private readonly List<GameObject> hiddenGraveStatuses =
        new List<GameObject>();
    private readonly Dictionary<long, int> visibleMonsterMaximumHealth = new Dictionary<long, int>();
    private readonly Dictionary<long, int> visibleMonsterAttack = new Dictionary<long, int>();
    private readonly Dictionary<long, int> visibleMonsterDefense = new Dictionary<long, int>();
    private readonly List<long>[] visibleHands = { new List<long>(), new List<long>() };
    private readonly int[] visibleHealth = new int[2];
    private readonly int[] visibleEnergy = new int[2];
    private DuelBoardReadOnlyDemo board;
    private BoardBefore before;
    private RectTransform visualRoot;
    private RectTransform cardLayer;
    private GameObject blocker;
    private TMP_FontAsset font;
    private long pendingAttackerId;
    private long pendingAttackTargetId;
    private bool pendingAttackLunged;
    private int pendingAttackerPlayerIndex;
    private RectTransform attackDeclarationArrow;
    private float recoveryStepStartedAt;
    private int displayedTurnNumber;
    private float phaseHudBaseFontSize;
    private GameObject activationPreview;
    private readonly HashSet<long> announcedActivations = new HashSet<long>();
    private readonly HashSet<long> announcedChainSources = new HashSet<long>();
    private GameObject movingStatus;
    private GameObject hiddenStatus;

    public bool IsPlaying { get; private set; }
    public bool HasPendingEvents => pendingEvents.Count > 0;
    public bool IsBusy => IsPlaying || HasPendingEvents || waitingForConfirmation;

    private IEnumerator RotateCard(RectTransform visual, Quaternion rotation)
    {
        Quaternion before = visual.rotation;
        for (float elapsed = 0; elapsed < cardFlipSeconds; elapsed += Time.unscaledDeltaTime)
        { visual.rotation = Quaternion.Slerp(before, rotation, elapsed / cardFlipSeconds); yield return null; }
        visual.rotation = rotation;
    }

    public void Initialize(DuelBoardReadOnlyDemo duelBoard)
    {
        board = duelBoard;
        Transform layer = transform.Find("SafeAreaRoot/OverlayLayer");
        if (layer == null)
        {
            Debug.LogError("OverlayLayer is required for duel presentation.", this);
            return;
        }

        GameObject root = new GameObject(
            "RuntimePresentationLayer",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(GraphicRaycaster));
        root.layer = layer.gameObject.layer;
        visualRoot = root.GetComponent<RectTransform>();
        visualRoot.SetParent(layer, false);
        visualRoot.anchorMin = Vector2.zero;
        visualRoot.anchorMax = Vector2.one;
        visualRoot.offsetMin = Vector2.zero;
        visualRoot.offsetMax = Vector2.zero;
        Canvas canvas = root.GetComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 18;

        GameObject movingCards = new GameObject(
            "RuntimeMovingCards", typeof(RectTransform), typeof(Canvas));
        movingCards.layer = root.layer;
        cardLayer = movingCards.GetComponent<RectTransform>();
        cardLayer.SetParent(visualRoot, false);
        cardLayer.anchorMin = Vector2.zero;
        cardLayer.anchorMax = Vector2.one;
        cardLayer.offsetMin = Vector2.zero;
        cardLayer.offsetMax = Vector2.zero;
        Canvas cardCanvas = movingCards.GetComponent<Canvas>();
        cardCanvas.overrideSorting = true;
        cardCanvas.sortingOrder = 12;

        blocker = new GameObject(
            "PresentationInputBlocker",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image));
        blocker.layer = root.layer;
        RectTransform blockerRect = blocker.GetComponent<RectTransform>();
        blockerRect.SetParent(visualRoot, false);
        blockerRect.anchorMin = Vector2.zero;
        blockerRect.anchorMax = Vector2.one;
        blockerRect.offsetMin = Vector2.zero;
        blockerRect.offsetMax = Vector2.zero;
        Image blockerImage = blocker.GetComponent<Image>();
        blockerImage.color = new Color(0f, 0f, 0f, 0f);
        blockerImage.raycastTarget = true;
        Canvas blockerCanvas = blocker.AddComponent<Canvas>();
        blockerCanvas.overrideSorting = true;
        blockerCanvas.sortingOrder = InputBlockerOrder;
        blocker.AddComponent<GraphicRaycaster>();
        blocker.SetActive(false);
        TMP_Text phaseText = transform.Find(
            "SafeAreaRoot/HudLayer/TurnPhaseHUD/PhaseText")
            ?.GetComponent<TMP_Text>();
        phaseHudBaseFontSize = phaseText != null ? phaseText.fontSize : 30f;
        AppShellSkin.GrowDuelLabel(phaseText);
    }

    internal void CaptureBeforeAction(DuelPresentationFrame frame)
    {
        if (before != null || visualRoot == null)
            return;

        Canvas.ForceUpdateCanvases();
        before = new BoardBefore
        {
            ViewingPlayer = frame.ViewingPlayer,
            TurnNumber = frame.TurnNumber,
            Phase = frame.Phase,
            RecoveryStep = frame.RecoveryStep
        };
        for (int playerIndex = 0; playerIndex < frame.Players.Count; playerIndex++)
        {
            DuelPresentationFrame.Player player = frame.Players[playerIndex];
            before.Health[playerIndex] = player.Health;
            before.Energy[playerIndex] = player.Energy;
            visibleHands[playerIndex].Clear();
            foreach (BotCardView card in player.Hand)
                visibleHands[playerIndex].Add(card.InstanceId);
            AddCards(player.Deck, CardZone.Deck, playerIndex);
            AddCards(player.Hand, CardZone.Hand, playerIndex);
            AddCards(player.Graveyard, CardZone.Graveyard, playerIndex);
            AddCards(player.MonsterZones, CardZone.MonsterZone, playerIndex);
            AddCards(player.SpellTrapZones, CardZone.SpellTrapZone, playerIndex);
            AddCard(player.FieldSpell, CardZone.FieldZone, playerIndex, 0);
        }
    }

    public void Record(IReadOnlyList<GameEvent> events)
    {
        if (before == null || events == null)
            return;
        for (int index = 0; index < events.Count; index++)
            pendingEvents.Add(events[index]);
    }

    public void DiscardEmptyCapture()
    {
        if (pendingEvents.Count == 0 && !IsPlaying)
            before = null;
    }

    internal void PlayPending(DuelPresentationFrame finalFrame, Action renderFinal,
        Action onComplete = null)
    {
        if (IsPlaying || before == null || pendingEvents.Count == 0 ||
            visualRoot == null)
            return;

        List<GameEvent> events = new List<GameEvent>(pendingEvents);
        pendingEvents.Clear();
        playbackFrame = finalFrame;
        board.GetComponent<DuelCardInteractionController>()?.DismissForPresentation();
        IsPlaying = true;
        blocker.SetActive(true);
        board.CloseCardWindows();
        visibleHealth[0] = before.Health[0];
        visibleHealth[1] = before.Health[1];
        visibleEnergy[0] = before.Energy[0];
        visibleEnergy[1] = before.Energy[1];
        displayedTurnNumber = before.TurnNumber;
        visibleMonsterHealth.Clear();
        visibleMonsterMaximumHealth.Clear();
        visibleMonsterEnergy.Clear();
        visibleMonsterAttack.Clear();
        visibleMonsterDefense.Clear();
        foreach (KeyValuePair<long, CardBefore> pair in before.Cards)
        {
            visibleMonsterHealth[pair.Key] = pair.Value.Health;
            visibleMonsterMaximumHealth[pair.Key] = pair.Value.MaximumHealth;
            visibleMonsterEnergy[pair.Key] = pair.Value.Energy;
            visibleMonsterAttack[pair.Key] = pair.Value.Attack;
            visibleMonsterDefense[pair.Key] = pair.Value.Defense;
        }
        StartCoroutine(PlaySequence(events, renderFinal, onComplete));
    }

    internal void PlayOpeningDeal(DuelPresentationFrame frame, Action renderFinal,
        Action onComplete = null)
    {
        if (IsPlaying || HasPendingEvents || before != null || visualRoot == null)
            return;

        AppGameAudio.StartDuelMusic(transform);
        CaptureBeforeAction(frame);
        playbackFrame = frame;
        visibleHands[0].Clear();
        visibleHands[1].Clear();
        bool hasDealtCards = false;
        int firstPlayer = before.ViewingPlayer;
        int maxCards = Mathf.Max(
            frame.Players[0].Hand.Count,
            frame.Players[1].Hand.Count);
        for (int cardIndex = 0; cardIndex < maxCards; cardIndex++)
            for (int side = 0; side < 2; side++)
            {
                int playerIndex = side == 0 ? firstPlayer : 1 - firstPlayer;
                IReadOnlyList<BotCardView> hand = frame.Players[playerIndex].Hand;
                if (cardIndex >= hand.Count)
                    continue;
                RectTransform ghost = GetGhost(hand[cardIndex].InstanceId);
                if (ghost == null)
                    continue;
                ghost.anchoredPosition = ZonePosition(
                    playerIndex, CardZone.Deck, 0);
                ghost.localScale = Vector3.one * 0.6f;
                ghost.GetComponent<CardView>()?.SetFaceDown(true);
                hasDealtCards = true;
            }

        if (!hasDealtCards)
        {
            before = null;
            playbackFrame = null;
            onComplete?.Invoke();
            return;
        }
        IsPlaying = true;
        blocker.SetActive(true);
        StartCoroutine(PlayOpeningDealSequence(frame, renderFinal, onComplete));
    }

    private void AddCards(
        IReadOnlyList<BotCardView> cards,
        CardZone zone,
        int playerIndex)
    {
        for (int index = 0; index < cards.Count; index++)
            AddCard(cards[index], zone, playerIndex, index);
    }

    private void AddCard(
        BotCardView card,
        CardZone zone,
        int playerIndex,
        int index)
    {
        if (card == null)
            return;
        before.Cards[card.InstanceId] = new CardBefore
        {
            Card = card,
            Zone = zone,
            Owner = playerIndex,
            Index = index,
            FaceDown = zone == CardZone.Deck || card.IsFaceDown ||
                (zone == CardZone.Hand && playerIndex != before.ViewingPlayer),
            Health = card.CurrentHealth,
            MaximumHealth = card.MaximumHealth,
            Attack = card.CurrentAttack,
            Defense = card.CurrentDefense,
            Energy = card.AllocatedEnergy,
            Visual = board.FindRenderedCard(card.InstanceId)
        };
    }

    private IEnumerator PlaySequence(
        IReadOnlyList<GameEvent> events,
        Action renderFinal,
        Action onComplete)
    {
        announcedActivations.Clear();
        if (before.Phase == TurnPhase.Recovery)
            SetRecoveryHud(before.RecoveryStep);
        for (int index = 0; index < events.Count; index++)
        {
            if (IsDrawEvent(events[index]))
            {
                List<GameEvent> draws = new List<GameEvent>();
                while (index < events.Count && IsDrawEvent(events[index]))
                    draws.Add(events[index++]);
                index--;
                float duration = draws[0].Type == GameEventType.CardDrawn &&
                    draws[0].Phase == TurnPhase.Recovery
                    ? recoveryDrawSeconds : fastDrawSeconds;
                yield return PlayDraws(draws, duration);
                continue;
            }

            if (events[index].Type == GameEventType.CardPlacedInSpellTrapZone)
            {
                GameEvent placed = events[index];
                bool faceDown = index + 1 < events.Count &&
                    events[index + 1].Type == GameEventType.CardSet &&
                    events[index + 1].CardInstanceId == placed.CardInstanceId;
                AppGameAudio.Play(Sound.CardPlace, .75f);
                yield return MoveCardTo(placed.CardInstanceId,
                    CardZone.SpellTrapZone, placed.PlayerIndex,
                    placed.Amount, faceDown);
                continue;
            }

            yield return PlayEvent(events[index]);
        }

        DuelPresentationFrame completedFrame = playbackFrame;
        ClearGhosts();
        renderFinal();
        hiddenGraveStatuses.Clear();
        before = null;
        blocker.SetActive(waitingForConfirmation);
        IsPlaying = false;
        if (!completedFrame.HasOpenResponseWindow)
        {
            announcedChainSources.Clear();
            ClearAttackDeclaration();
            pendingAttackerId = 0;
            pendingAttackTargetId = 0;
            pendingAttackLunged = false;
        }
        else if (pendingAttackerId != 0 && !pendingAttackLunged)
            ShowAttackDeclaration(true);
        playbackFrame = null;
        if (completedFrame.IsFinished)
            AppGameAudio.PlayResult(completedFrame.WinnerPlayerIndex, completedFrame.ViewingPlayer);
        onComplete?.Invoke();
    }

    private IEnumerator PlayOpeningDealSequence(
        DuelPresentationFrame frame, Action renderFinal, Action onComplete)
    {
        int maxCards = Mathf.Max(frame.Players[0].Hand.Count,
            frame.Players[1].Hand.Count);
        for (int cardIndex = 0; cardIndex < maxCards; cardIndex++)
        {
            int running = 0;
            for (int side = 0; side < 2; side++)
            {
                IReadOnlyList<BotCardView> hand = frame.Players[side].Hand;
                if (cardIndex >= hand.Count)
                    continue;
                BotCardView card = hand[cardIndex];
                running++;
                StartCoroutine(PlayDraw(card.InstanceId,
                    card.OwnerPlayerIndex, fastDrawSeconds,
                    () => running--));
            }
            while (running > 0)
                yield return null;
        }

        ClearGhosts();
        renderFinal();
        before = null;
        playbackFrame = null;
        blocker.SetActive(waitingForConfirmation);
        IsPlaying = false;
        onComplete?.Invoke();
    }

    private static bool IsDrawEvent(GameEvent eventData)
    {
        return eventData.Type == GameEventType.CardDrawn ||
            eventData.Type == GameEventType.CardAddedToHand;
    }

    private IEnumerator PlayDraws(IReadOnlyList<GameEvent> draws, float duration)
    {
        // Each player's cards stay in draw order, while the two hands animate
        // concurrently whenever one action yields draws for both players.
        int running = 0;
        for (int playerIndex = 0; playerIndex < 2; playerIndex++)
        {
            List<GameEvent> side = new List<GameEvent>();
            foreach (GameEvent draw in draws)
                if (draw.PlayerIndex == playerIndex)
                    side.Add(draw);
            if (side.Count == 0)
                continue;
            running++;
            StartCoroutine(PlayPlayerDraws(side, duration,
                () => running--));
        }
        while (running > 0)
            yield return null;
    }

    private IEnumerator PlayPlayerDraws(
        IReadOnlyList<GameEvent> draws, float duration, Action onComplete)
    {
        foreach (GameEvent draw in draws)
            yield return PlayDraw(draw.CardInstanceId, draw.PlayerIndex, duration);
        onComplete?.Invoke();
    }

    private IEnumerator PlayDraw(
        long instanceId, int playerIndex, float duration, Action onComplete = null)
    {
        if (!before.Cards.ContainsKey(instanceId))
            AddCard(playbackFrame.FindCard(instanceId), CardZone.Deck, playerIndex, 0);
        AppGameAudio.Play(Sound.CardDraw, .75f);
        yield return MoveCardTo(instanceId, CardZone.Hand, playerIndex, 0,
            playerIndex != before.ViewingPlayer, duration);
        onComplete?.Invoke();
    }

    private IEnumerator PlayEvent(GameEvent eventData)
    {
        switch (eventData.Type)
        {
            case GameEventType.CardDrawn:
            case GameEventType.CardAddedToHand:
                // Draw events are grouped in PlaySequence so both players can
                // move simultaneously without reordering either hand.
                break;
            case GameEventType.MonsterSummoned:
                AppGameAudio.Play(Sound.Summon);
                yield return MoveCardTo(eventData.CardInstanceId,
                    CardZone.MonsterZone, eventData.PlayerIndex,
                    eventData.Amount, false);
                break;
            case GameEventType.CardPlacedInSpellTrapZone:
                break;
            case GameEventType.FieldSpellActivated:
                yield return MoveCardTo(eventData.CardInstanceId,
                    CardZone.FieldZone, eventData.PlayerIndex, 0, false);
                break;
            case GameEventType.CardSet:
                yield return SetFace(eventData.CardInstanceId, true);
                break;
            case GameEventType.SpellActivated:
            case GameEventType.TrapActivated:
                AppGameAudio.Play(eventData.Type == GameEventType.TrapActivated ? Sound.Trap : Sound.Spell);
                yield return SetFace(eventData.CardInstanceId, false);
                announcedChainSources.Add(eventData.CardInstanceId);
                yield return ShowActivationCard(eventData.CardInstanceId, eventData.PlayerIndex);
                yield return Pulse(CardPosition(eventData.CardInstanceId),
                    new Color32(100, 210, 255, 220));
                break;
            case GameEventType.EffectResolved:
                // Triggered monster effects can resolve without a spell or trap activation event.
                BotCardView source = FindCard(eventData.CardInstanceId);
                if (source != null && source.Category == CardCategory.Monster && !source.IsFaceDown &&
                    source.Zone != CardZone.Hand && source.Zone != CardZone.Deck &&
                    !announcedChainSources.Contains(eventData.CardInstanceId) &&
                    announcedActivations.Add(eventData.CardInstanceId))
                    yield return ShowActivationCard(eventData.CardInstanceId, eventData.PlayerIndex);
                break;
            case GameEventType.MonsterTributed:
            case GameEventType.MonsterDestroyed:
            case GameEventType.CardSentToGraveyard:
                AppGameAudio.Play(eventData.Type == GameEventType.MonsterDestroyed ? Sound.Knockout :
                    eventData.Type == GameEventType.MonsterTributed ? Sound.Tribute : Sound.CardPlace);
                yield return MoveCardTo(eventData.CardInstanceId,
                    CardZone.Graveyard, eventData.PlayerIndex, 0, false);
                break;
            case GameEventType.AttackDeclared:
                pendingAttackerId = eventData.CardInstanceId;
                pendingAttackTargetId = eventData.TargetInstanceId;
                pendingAttackerPlayerIndex = eventData.PlayerIndex;
                pendingAttackLunged = false;
                ShowAttackDeclaration();
                yield return Pulse(CardPosition(pendingAttackerId),
                    new Color32(255, 210, 45, 220));
                break;
            case GameEventType.MonsterAttackModified:
                yield return ChangeMonsterStat(eventData.CardInstanceId,
                    eventData.Amount, false);
                break;
            case GameEventType.MonsterDefenseModified:
                yield return ChangeMonsterStat(eventData.CardInstanceId,
                    eventData.Amount, true);
                break;
            case GameEventType.BattlePositionChanged:
                AppGameAudio.Play(Sound.CardFlip, .65f);
                yield return ChangeBattlePosition(eventData.CardInstanceId,
                    (BattlePosition)eventData.Amount);
                break;
            case GameEventType.MonsterDamaged:
                yield return LungeForDamage(eventData.CardInstanceId,
                    ChangeMonsterHealth(eventData.CardInstanceId, -eventData.Amount));
                break;
            case GameEventType.PlayerDamaged:
                if (pendingAttackTargetId == 0)
                    yield return LungeForDamage(0,
                        ChangePlayerHealth(eventData.PlayerIndex, -eventData.Amount));
                else
                    yield return ChangePlayerHealth(eventData.PlayerIndex, -eventData.Amount);
                break;
            case GameEventType.MonsterHealthModified:
                yield return ChangeMonsterHealth(eventData.CardInstanceId,
                    eventData.Amount);
                break;
            case GameEventType.CardRevealed:
                AppGameAudio.Play(Sound.CardFlip, .8f);
                yield return SetFace(eventData.CardInstanceId, false);
                BotCardView revealed = FindCard(eventData.CardInstanceId);
                if (revealed != null) yield return ShowBanner("Revealed: " + revealed.CardName);
                break;
            case GameEventType.MonsterMaximumHealthModified:
                visibleMonsterMaximumHealth.TryGetValue(eventData.CardInstanceId, out int maximum);
                visibleMonsterMaximumHealth[eventData.CardInstanceId] = Mathf.Max(0, maximum + eventData.Amount);
                if (visibleMonsterHealth.TryGetValue(eventData.CardInstanceId, out int current))
                    DuelMonsterZoneStatusView.SetHealthText(
                        MonsterLabel(eventData.CardInstanceId, "HealthText"), current,
                        visibleMonsterMaximumHealth[eventData.CardInstanceId]);
                break;
            case GameEventType.EnergySpent:
                yield return ChangeEnergy(eventData.PlayerIndex,
                    -eventData.Amount);
                break;
            case GameEventType.EnergyRestored:
                yield return ChangeEnergy(eventData.PlayerIndex, eventData.Amount);
                break;
            case GameEventType.EnergyRefreshed:
                yield return ChangeEnergy(eventData.PlayerIndex,
                    eventData.Amount - visibleEnergy[eventData.PlayerIndex]);
                break;
            case GameEventType.EnergyAllocated:
            case GameEventType.AllocatedEnergyRemoved:
                int delta = eventData.Type == GameEventType.EnergyAllocated
                    ? eventData.Amount : -eventData.Amount;
                yield return ChangeMonsterEnergy(eventData.CardInstanceId, delta);
                break;
            case GameEventType.PhaseChanged:
                if (eventData.Phase == TurnPhase.Recovery)
                {
                    SetRecoveryHud(RecoveryStep.Draw);
                    break;
                }
                if (eventData.Phase == TurnPhase.Standby)
                    yield return WaitForRecoveryStep();
                SetPhaseHud(eventData.Phase + " Phase");
                if (eventData.Phase == TurnPhase.Main ||
                    eventData.Phase == TurnPhase.Battle)
                    yield return ShowBanner(eventData.Phase + " Phase");
                break;
            case GameEventType.TurnStarted:
                displayedTurnNumber = eventData.Amount;
                break;
            case GameEventType.RecoveryStepChanged:
                yield return WaitForRecoveryStep();
                SetRecoveryHud((RecoveryStep)eventData.Amount);
                break;
        }
    }

    private IEnumerator ShowActivationCard(long instanceId, int owner)
    {
        BotCardView card = FindCard(instanceId);
        if (card == null || card.CardId == DuelBoardState.HiddenCardId)
            yield break;

        activationPreview = board.CreateRuntimeCardPreview(card.CardId, visualRoot);
        if (activationPreview == null)
            yield break;

        activationPreview.name = "RuntimeActivationPreview";
        foreach (Graphic graphic in activationPreview.GetComponentsInChildren<Graphic>(true))
            graphic.raycastTarget = false;
        foreach (Button button in activationPreview.GetComponentsInChildren<Button>(true))
            button.enabled = false;
        activationPreview.GetComponent<CardView>()?.SetFaceDown(false);
        RectTransform rect = activationPreview.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
        rect.sizeDelta = new Vector2(250f, 350f);
        rect.localRotation = Quaternion.identity;
        float scale = Mathf.Min(visualRoot.rect.width * .46f / 250f, visualRoot.rect.height * .48f / 350f);
        rect.localScale = Vector3.one * scale;
        float edge = (visualRoot.rect.width + 250f * scale) * .5f;
        float direction = owner == playbackFrame.ViewingPlayer ? -1f : 1f;
        Vector2 entry = new Vector2(direction * edge, 0f);
        const float slide = .20f;
        const float pause = .38f;
        float elapsed = 0f;
        while (elapsed < 2f * slide + pause)
        {
            float entering = Mathf.Clamp01(elapsed / slide);
            float leaving = Mathf.Clamp01((elapsed - slide - pause) / slide);
            rect.anchoredPosition = entry * (1f - Mathf.SmoothStep(0f, 1f, entering) - Mathf.SmoothStep(0f, 1f, leaving));
            yield return null;
            elapsed += Time.unscaledDeltaTime;
        }
        ClearActivationPreview();
    }

    private void ClearActivationPreview()
    {
        if (activationPreview == null) return;
        activationPreview.SetActive(false);
        Destroy(activationPreview);
        activationPreview = null;
    }

    private void SetRecoveryHud(RecoveryStep step)
    {
        SetPhaseHud("Recovery Phase\n" +
            (step == RecoveryStep.Draw ? "Draw Step" : "Energy Refresh"));
        recoveryStepStartedAt = Time.unscaledTime;
    }

    private IEnumerator WaitForRecoveryStep()
    {
        while (Time.unscaledTime - recoveryStepStartedAt < recoveryStepSeconds)
            yield return null;
    }

    private void SetPhaseHud(string phase)
    {
        Transform hud = transform.Find("SafeAreaRoot/HudLayer/TurnPhaseHUD");
        TMP_Text turn = hud?.Find("TurnText")?.GetComponent<TMP_Text>();
        TMP_Text phaseText = hud?.Find("PhaseText")?.GetComponent<TMP_Text>();
        if (turn != null)
            turn.text = "TURN " + displayedTurnNumber.ToString("00");
        if (phaseText != null)
        {
            phaseText.text = phase.ToUpperInvariant();
            float size = phase.Contains("\n")
                ? Mathf.Min(phaseHudBaseFontSize, 22f)
                : phaseHudBaseFontSize;
            phaseText.fontSizeMin = size;
            phaseText.fontSizeMax = size + 3f;
        }
    }

    private IEnumerator MoveCardTo(
        long instanceId,
        CardZone zone,
        int playerIndex,
        int zoneIndex,
        bool faceDown,
        float duration = -1f)
    {
        RectTransform ghost = GetGhost(instanceId);
        if (ghost == null)
            yield break;

        if (zone == CardZone.Graveyard && before != null &&
            before.Cards.TryGetValue(instanceId, out CardBefore departing) &&
            departing.Zone == CardZone.MonsterZone &&
            departing.Visual != null)
        {
            Transform sourceZone = departing.Visual.parent != null
                ? departing.Visual.parent.parent : null;
            GameObject status = sourceZone?.Find("RuntimeMonsterStatus")
                ?.gameObject;
            if (status != null && status.activeSelf &&
                !hiddenGraveStatuses.Contains(status))
            {
                hiddenGraveStatuses.Add(status);
                status.SetActive(false);
            }
        }

        if (zone == CardZone.Hand && before != null &&
            !before.Cards.ContainsKey(instanceId))
        {
            ghost.anchoredPosition = ZonePosition(
                playerIndex, CardZone.Deck, 0);
            ghost.localScale = Vector3.one * 0.6f;
            ghost.GetComponent<CardView>()?.SetFaceDown(true);
        }

        List<RectTransform> handNeighbours = new List<RectTransform>();
        List<Vector2> handStarts = new List<Vector2>();
        List<Vector2> handEnds = new List<Vector2>();
        if (zone == CardZone.Hand)
        {
            if (!visibleHands[playerIndex].Contains(instanceId))
                visibleHands[playerIndex].Add(instanceId);
            foreach (long handId in visibleHands[playerIndex])
            {
                if (handId == instanceId) continue;
                RectTransform neighbour = GetGhost(handId);
                if (neighbour == null) continue;
                handNeighbours.Add(neighbour);
                handStarts.Add(neighbour.anchoredPosition);
                handEnds.Add(HandPosition(playerIndex, handId));
            }
            ghost.SetAsLastSibling();
        }
        else
            visibleHands[playerIndex].Remove(instanceId);

        Vector2 start = ghost.anchoredPosition;
        Vector2 end = zone == CardZone.Hand
            ? HandPosition(playerIndex, instanceId)
            : ZonePosition(playerIndex, zone, zoneIndex);
        float startScale = ghost.localScale.x;
        float endScale = zone == CardZone.Hand ? 0.7f :
            zone == CardZone.MonsterZone || zone == CardZone.SpellTrapZone ||
            zone == CardZone.Graveyard || zone == CardZone.Deck
                ? 0.6f : 1f;
        if (zone == CardZone.FieldZone)
        {
            Transform anchor = ZoneAnchor(playerIndex, zone, zoneIndex);
            if (anchor != null)
                endScale = visualRoot.InverseTransformVector(
                    anchor.TransformVector(Vector3.right)).magnitude;
        }
        BotCardView card = FindCard(instanceId);
        float endAngle = CardPresentationAngle(playerIndex,
            zone == CardZone.MonsterZone && card != null &&
            card.BattlePosition == BattlePosition.Defense);
        float startAngle = ghost.localEulerAngles.z;
        CardView view = ghost.GetComponent<CardView>();
        bool flip = view != null && view.IsFaceDown != faceDown;
        float moveSeconds = duration > 0f ? duration : cardMoveSeconds;
        float elapsed = 0f;
        while (elapsed < moveSeconds)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / moveSeconds);
            float curved = motionCurve.Evaluate(t);
            for (int index = 0; index < handNeighbours.Count; index++)
                handNeighbours[index].anchoredPosition =
                    Vector2.LerpUnclamped(handStarts[index], handEnds[index], curved);
            ghost.anchoredPosition = Vector2.LerpUnclamped(start, end, curved) +
                (zone == CardZone.Graveyard ? Vector2.zero :
                    Vector2.up * Mathf.Sin(t * Mathf.PI) * 35f);
            float scale = Mathf.Lerp(startScale, endScale, curved);
            if (flip)
            {
                float width = Mathf.Abs(1f - 2f * t);
                scale *= Mathf.Max(0.03f, width);
                if (t >= 0.5f && view.IsFaceDown != faceDown)
                    view.SetFaceDown(faceDown);
            }
            ghost.localScale = Vector3.one * scale;
            ghost.localRotation = Quaternion.Euler(0f, 0f,
                Mathf.LerpAngle(startAngle, endAngle, curved));
            yield return null;
        }
        ghost.anchoredPosition = end;
        ghost.localScale = Vector3.one * endScale;
        ghost.localRotation = Quaternion.Euler(0f, 0f, endAngle);
        for (int index = 0; index < handNeighbours.Count; index++)
            handNeighbours[index].anchoredPosition = handEnds[index];
        if (view != null)
            view.SetFaceDown(faceDown);
    }

    private IEnumerator SetFace(long instanceId, bool faceDown)
    {
        RectTransform ghost = GetGhost(instanceId);
        CardView view = ghost != null ? ghost.GetComponent<CardView>() : null;
        if (view == null || view.IsFaceDown == faceDown)
            yield break;

        float scale = ghost.localScale.x;
        float elapsed = 0f;
        while (elapsed < cardFlipSeconds)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / cardFlipSeconds);
            if (t >= 0.5f && view.IsFaceDown != faceDown)
                view.SetFaceDown(faceDown);
            Vector3 localScale = ghost.localScale;
            localScale.x = scale * Mathf.Max(0.03f, Mathf.Abs(1f - 2f * t));
            ghost.localScale = localScale;
            yield return null;
        }
        ghost.localScale = Vector3.one * scale;
        view.SetFaceDown(faceDown);
    }

    private IEnumerator LungeForDamage(long targetId, IEnumerator damageAnimation)
    {
        if (pendingAttackerId == 0 || pendingAttackLunged ||
            (pendingAttackTargetId != targetId && targetId != 0))
        {
            yield return damageAnimation;
            yield break;
        }

        RectTransform ghost = GetGhost(pendingAttackerId);
        if (ghost == null)
        {
            yield return damageAnimation;
            yield break;
        }
        pendingAttackLunged = true;
        ClearAttackDeclaration();
        Vector2 start = ghost.anchoredPosition;
        Vector2 target = AttackTargetPosition(targetId);
        Vector2 direction = target - start;
        Quaternion originalRotation = ghost.localRotation;
        Quaternion facing = direction.sqrMagnitude > .01f
            ? Quaternion.Euler(0f, 0f, Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg - 90f)
            : originalRotation;
        // The top-edge midpoint makes contact; the attacker's center stops short.
        Vector3 nose = new Vector3(ghost.rect.center.x, ghost.rect.yMax, 0f);
        Vector2 contactCenter = target - (Vector2)(facing * Vector3.Scale(nose, ghost.localScale));
        AttachMovingMonsterStatus(pendingAttackerId, start);
        yield return RotateCard(ghost, ghost.parent.rotation * facing);
        AppGameAudio.Play(Sound.Attack);
        float elapsed = 0f;
        float outwardSeconds = attackSeconds * .55f;
        while (elapsed < outwardSeconds)
        {
            elapsed += Time.unscaledDeltaTime;
            float travel = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / outwardSeconds));
            ghost.anchoredPosition = Vector2.Lerp(start, contactCenter, travel);
            if (movingStatus != null)
                movingStatus.GetComponent<RectTransform>().anchoredPosition =
                    ghost.anchoredPosition;
            yield return null;
        }
        ghost.anchoredPosition = contactCenter;
        yield return Pulse(target, new Color32(255, 230, 145, 245));
        yield return damageAnimation;
        elapsed = 0f;
        float returnSeconds = attackSeconds * .45f;
        while (elapsed < returnSeconds)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / returnSeconds));
            ghost.anchoredPosition = Vector2.Lerp(contactCenter, start, t);
            ghost.localRotation = Quaternion.Slerp(facing, originalRotation, t);
            if (movingStatus != null)
                movingStatus.GetComponent<RectTransform>().anchoredPosition = ghost.anchoredPosition;
            yield return null;
        }
        ghost.anchoredPosition = start;
        ghost.localRotation = originalRotation;
        RestoreMovingMonsterStatus();
    }

    private Vector2 AttackTargetPosition(long targetId)
    {
        if (targetId != 0) return CardPosition(targetId);
        string side = 1 - pendingAttackerPlayerIndex == board.ViewingPlayerIndex ? "Player" : "Opp";
        RectTransform strip = transform.Find("SafeAreaRoot/HudLayer/" + side + "_HUD/LpText")
            as RectTransform;
        if (strip != null)
        {
            // Aim at the LP strip's end facing the playfield, not the avatar.
            float tipX = side == "Opp" ? strip.rect.xMax : strip.rect.xMin;
            return visualRoot.InverseTransformPoint(strip.TransformPoint(
                new Vector3(tipX, strip.rect.center.y, 0f)));
        }
        Transform avatar = transform.Find("SafeAreaRoot/HudLayer/" + side + "_HUD/AvatarFrame");
        return avatar != null ? Position(avatar) : Vector2.zero;
    }

    private void ShowAttackDeclaration(bool renderedBoard = false)
    {
        ClearAttackDeclaration();
        RectTransform attacker = renderedBoard
            ? board.FindRenderedCard(pendingAttackerId) : null;
        RectTransform defender = renderedBoard && pendingAttackTargetId != 0
            ? board.FindRenderedCard(pendingAttackTargetId) : null;
        if (renderedBoard && (attacker == null ||
            (pendingAttackTargetId != 0 && defender == null)))
            return;

        Vector2 start = renderedBoard ? Position(attacker) : CardPosition(pendingAttackerId);
        Vector2 end;
        if (pendingAttackTargetId != 0)
            end = renderedBoard ? Position(defender) : CardPosition(pendingAttackTargetId);
        else
            end = AttackTargetPosition(0);
        Vector2 direction = end - start;
        float length = direction.magnitude - 70f;
        if (length <= 0f) return;
        GameObject arrow = new GameObject("RuntimeAttackDeclarationArrow",
            typeof(RectTransform), typeof(CanvasRenderer), typeof(DuelAttackDeclarationArrow));
        arrow.layer = visualRoot.gameObject.layer;
        attackDeclarationArrow = arrow.GetComponent<RectTransform>();
        attackDeclarationArrow.SetParent(visualRoot, false);
        attackDeclarationArrow.anchorMin = attackDeclarationArrow.anchorMax = new Vector2(.5f, .5f);
        attackDeclarationArrow.pivot = new Vector2(0f, .5f);
        attackDeclarationArrow.sizeDelta = new Vector2(length, 40f);
        attackDeclarationArrow.anchoredPosition = start + direction.normalized * 38f;
        attackDeclarationArrow.localRotation = Quaternion.Euler(0f, 0f,
            Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg);
        DuelAttackDeclarationArrow graphic = arrow.GetComponent<DuelAttackDeclarationArrow>();
        graphic.color = new Color(1f, .82f, .18f, .32f);
        graphic.raycastTarget = false;
    }

    private void ClearAttackDeclaration()
    {
        if (attackDeclarationArrow == null) return;
        attackDeclarationArrow.gameObject.SetActive(false);
        Destroy(attackDeclarationArrow.gameObject);
        attackDeclarationArrow = null;
    }

    private IEnumerator ChangeBattlePosition(long instanceId, BattlePosition position)
    {
        RectTransform ghost = GetGhost(instanceId);
        if (ghost == null) yield break;
        Quaternion start = ghost.localRotation;
        BotCardView card = FindCard(instanceId);
        Quaternion end = Quaternion.Euler(0f, 0f, CardPresentationAngle(
            card != null ? card.OwnerPlayerIndex : before.ViewingPlayer,
            position == BattlePosition.Defense));
        for (float elapsed = 0f; elapsed < cardFlipSeconds; elapsed += Time.unscaledDeltaTime)
        {
            ghost.localRotation = Quaternion.Slerp(start, end,
                motionCurve.Evaluate(Mathf.Clamp01(elapsed / cardFlipSeconds)));
            yield return null;
        }
        ghost.localRotation = end;
    }

    private IEnumerator ChangeMonsterStat(long instanceId, int delta, bool defense)
    {
        Dictionary<long, int> values = defense ? visibleMonsterDefense : visibleMonsterAttack;
        if (!values.TryGetValue(instanceId, out int oldValue)) yield break;
        int newValue = Mathf.Max(0, oldValue + delta);
        values[instanceId] = newValue;
        TMP_Text label = MonsterLabel(instanceId, defense ? "DefenseText" : "AttackText");
        if (label == null) yield break;
        yield return AnimateNumber(label, defense ? "DEF " : "ATK ", oldValue, newValue,
            CardPosition(instanceId) + Vector2.up * 70f, LabelPosition(label));
    }

    private void AttachMovingMonsterStatus(long instanceId, Vector2 start)
    {
        RestoreMovingMonsterStatus();
        if (before == null || !before.Cards.TryGetValue(instanceId,
                out CardBefore old) || old.Visual == null ||
            old.Zone != CardZone.MonsterZone)
            return;

        Transform zone = old.Visual.parent != null
            ? old.Visual.parent.parent : null;
        Transform source = zone?.Find("RuntimeMonsterStatus");
        if (source == null || !source.gameObject.activeSelf)
            return;

        hiddenStatus = source.gameObject;
        movingStatus = Instantiate(hiddenStatus, visualRoot);
        movingStatus.name = "RuntimeMovingMonsterStatus";
        RectTransform rect = movingStatus.GetComponent<RectTransform>();
        RectTransform sourceRect = source as RectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot =
            new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(Width(sourceRect), Height(sourceRect));
        rect.localScale = Vector3.one;
        rect.localRotation = Quaternion.identity;
        rect.anchoredPosition = start;
        Canvas canvas = movingStatus.GetComponent<Canvas>();
        if (canvas != null)
            canvas.sortingOrder = 17;
        foreach (Graphic graphic in movingStatus.GetComponentsInChildren<Graphic>())
            graphic.raycastTarget = false;
        hiddenStatus.SetActive(false);
    }

    private void RestoreMovingMonsterStatus()
    {
        if (hiddenStatus != null)
            hiddenStatus.SetActive(true);
        if (movingStatus != null)
        {
            movingStatus.SetActive(false);
            Destroy(movingStatus);
        }
        hiddenStatus = null;
        movingStatus = null;
    }

    private IEnumerator ChangeMonsterHealth(long instanceId, int delta)
    {
        if (!visibleMonsterHealth.TryGetValue(instanceId, out int oldValue))
            yield break;
        int newValue = Mathf.Max(0, oldValue + delta);
        if (newValue != oldValue)
            AppGameAudio.Play(newValue < oldValue ? Sound.Hit : Sound.Heal);
        visibleMonsterHealth[instanceId] = newValue;
        TMP_Text label = MonsterLabel(instanceId, "HealthText");
        Vector2 target = LabelPosition(label);
        Vector2 source = delta < 0 && pendingAttackerId != 0 &&
            pendingAttackTargetId == instanceId
            ? CardPosition(pendingAttackerId)
            : CardPosition(instanceId) + Vector2.up * 70f;
        yield return AnimateNumber(label, "HP ", oldValue, newValue,
            source, target, value => DuelMonsterZoneStatusView.SetHealthText(label, value,
                visibleMonsterMaximumHealth.TryGetValue(instanceId, out int maximum) ? maximum : newValue));
    }

    private IEnumerator ChangePlayerHealth(int playerIndex, int delta)
    {
        int oldValue = visibleHealth[playerIndex];
        int newValue = Mathf.Max(0, oldValue + delta);
        if (newValue != oldValue)
            AppGameAudio.Play(newValue < oldValue ? Sound.Hit : Sound.Heal);
        visibleHealth[playerIndex] = newValue;
        TMP_Text label = PlayerLpLabel(playerIndex);
        Vector2 target = LabelPosition(label);
        Vector2 source = pendingAttackerId != 0 && pendingAttackTargetId == 0
            ? CardPosition(pendingAttackerId)
            : target + Vector2.up * 70f;
        yield return AnimateNumber(label, "LP:", oldValue, newValue,
            source, target);
    }

    private IEnumerator ChangeEnergy(int playerIndex, int delta)
    {
        int oldValue = visibleEnergy[playerIndex];
        int newValue = Mathf.Max(0, oldValue + delta);
        visibleEnergy[playerIndex] = newValue;
        TMP_Text label = PlayerEnergyLabel(playerIndex);
        yield return AnimateNumber(label, "", oldValue, newValue,
            LabelPosition(label) + Vector2.up * 50f,
            LabelPosition(label));
    }

    private IEnumerator ChangeMonsterEnergy(long instanceId, int delta)
    {
        if (!visibleMonsterEnergy.TryGetValue(instanceId, out int oldValue))
            yield break;
        int newValue = Mathf.Max(0, oldValue + delta);
        visibleMonsterEnergy[instanceId] = newValue;
        TMP_Text label = MonsterLabel(instanceId, "EnergyText");
        BotCardView card = FindCard(instanceId);
        if (label == null || card == null) yield break;
        yield return AnimateNumber(label, "E ", oldValue, newValue,
            CardPosition(instanceId) + Vector2.up * 70f, LabelPosition(label),
            value => label.text = "E " + value + "/" + card.AttackEnergyRequirement);
    }

    private IEnumerator AnimateNumber(
        TMP_Text label,
        string prefix,
        int oldValue,
        int newValue,
        Vector2 source,
        Vector2 target,
        Action<int> onValue = null)
    {
        int change = newValue - oldValue;
        if (change == 0)
        {
            onValue?.Invoke(newValue);
            yield break;
        }

        TextMeshProUGUI flying = CreateText(
            "RuntimeValueChange",
            prefix + (change > 0 ? "+" : "−") + Mathf.Abs(change),
            change > 0
                ? new Color32(108, 255, 160, 255)
                : new Color32(255, 105, 95, 255),
            53f);
        TMP_Text scoreFont = transform.Find("SafeAreaRoot/HudLayer/Player_HUD/LpText")?.GetComponent<TMP_Text>();
        if (scoreFont != null) flying.font = scoreFont.font;
        flying.fontStyle = FontStyles.Bold;
        RectTransform rect = flying.rectTransform;
        rect.sizeDelta = new Vector2(300f, 95f);
        rect.anchoredPosition = source;
        float elapsed = 0f;
        while (elapsed < numberSeconds)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / numberSeconds);
            rect.anchoredPosition = Vector2.Lerp(source, target, motionCurve.Evaluate(t));
            flying.color = new Color(flying.color.r, flying.color.g,
                flying.color.b, 1f - 0.35f * t);
            if (label != null)
                label.text = prefix + Mathf.RoundToInt(
                    Mathf.Lerp(oldValue, newValue, t));
            onValue?.Invoke(Mathf.RoundToInt(Mathf.Lerp(oldValue, newValue, t)));
            yield return null;
        }
        if (label != null)
            label.text = prefix + newValue;
        onValue?.Invoke(newValue);
        Destroy(flying.gameObject);
    }

    private IEnumerator Pulse(Vector2 position, Color color)
    {
        GameObject pulse = new GameObject("RuntimeImpact",
            typeof(RectTransform));
        pulse.layer = visualRoot.gameObject.layer;
        RectTransform rect = pulse.GetComponent<RectTransform>();
        rect.SetParent(visualRoot, false);
        rect.anchorMin = rect.anchorMax = rect.pivot =
            new Vector2(0.5f, 0.5f);
        rect.sizeDelta = Vector2.zero;
        rect.anchoredPosition = position;
        Image flash = CreateImpactPart(rect, "Flash", Vector2.zero,
            new Vector2(75f, 75f), 45f);
        Image core = CreateImpactPart(rect, "Core", Vector2.zero,
            new Vector2(36f, 36f), 45f);
        Image[] rays = new Image[10];
        for (int index = 0; index < rays.Length; index++)
        {
            float angle = index * 360f / rays.Length;
            rays[index] = CreateImpactPart(rect, "Spark_" + index,
                Vector2.zero, new Vector2(12f, 65f), angle);
        }
        const float duration = 0.32f;
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            float alpha = color.a * (1f - t);
            flash.rectTransform.localScale = Vector3.one *
                Mathf.Lerp(0.35f, 2.5f, t);
            flash.color = new Color(color.r, color.g, color.b,
                alpha * 0.55f);
            core.rectTransform.localScale = Vector3.one *
                Mathf.Lerp(0.4f, 1.4f, t);
            core.color = new Color(1f, 1f, 0.85f, alpha);
            for (int index = 0; index < rays.Length; index++)
            {
                float angle = index * Mathf.PI * 2f / rays.Length;
                rays[index].rectTransform.anchoredPosition =
                    new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) *
                    Mathf.Lerp(10f, 105f, t);
                rays[index].color = new Color(color.r, color.g, color.b,
                    alpha * 0.9f);
            }
            yield return null;
        }
        pulse.SetActive(false);
        Destroy(pulse);
    }

    private static Image CreateImpactPart(
        RectTransform parent, string name, Vector2 position,
        Vector2 size, float rotation)
    {
        GameObject part = new GameObject(name, typeof(RectTransform),
            typeof(CanvasRenderer), typeof(Image));
        part.layer = parent.gameObject.layer;
        RectTransform rect = part.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot =
            new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
        rect.localRotation = Quaternion.Euler(0f, 0f, rotation);
        Image image = part.GetComponent<Image>();
        image.raycastTarget = false;
        return image;
    }

    private IEnumerator ShowBanner(string message)
    {
        TextMeshProUGUI text = CreateText(
            "RuntimePhaseBanner", message,
            new Color32(255, 224, 120, 255), 46f);
        RectTransform rect = text.rectTransform;
        rect.sizeDelta = new Vector2(650f, 90f);
        rect.anchoredPosition = Vector2.zero;
        float elapsed = 0f;
        while (elapsed < bannerSeconds)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / bannerSeconds);
            text.alpha = Mathf.Sin(t * Mathf.PI);
            rect.localScale = Vector3.one * Mathf.Lerp(0.85f, 1.1f, t);
            yield return null;
        }
        Destroy(text.gameObject);
    }

    private TextMeshProUGUI CreateText(
        string name,
        string value,
        Color color,
        float size)
    {
        GameObject label = new GameObject(
            name,
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(TextMeshProUGUI));
        label.layer = visualRoot.gameObject.layer;
        RectTransform rect = label.GetComponent<RectTransform>();
        rect.SetParent(visualRoot, false);
        rect.anchorMin = rect.anchorMax = rect.pivot =
            new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(240f, 95f);
        TextMeshProUGUI text = label.GetComponent<TextMeshProUGUI>();
        if (font == null)
        {
            TMP_Text sample = transform.Find(
                "SafeAreaRoot/HudLayer/TurnPhaseHUD/TurnText")
                ?.GetComponent<TMP_Text>();
            font = sample != null ? sample.font : TMP_Settings.defaultFontAsset;
        }
        text.font = font;
        text.fontSize = size;
        text.alignment = TextAlignmentOptions.Center;
        text.enableWordWrapping = false;
        text.raycastTarget = false;
        text.color = color;
        text.text = value;
        return text;
    }

    private RectTransform GetGhost(long instanceId)
    {
        if (ghosts.TryGetValue(instanceId, out RectTransform existing))
            return existing;
        BotCardView instance = FindCard(instanceId);
        if (instance == null)
            return null;

        GameObject preview = board.CreateRuntimeCardPreview(instance.CardId, cardLayer);
        if (preview == null)
            return null;
        preview.name = "RuntimeMovingCard_" + instanceId;
        foreach (Graphic graphic in preview.GetComponentsInChildren<Graphic>(true))
            graphic.raycastTarget = false;
        foreach (Button button in preview.GetComponentsInChildren<Button>(true))
            button.enabled = false;

        RectTransform rect = preview.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot =
            new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(250f, 350f);
        rect.anchoredPosition = CardPosition(instanceId);
        rect.localScale = Vector3.one * CardScale(instanceId);
        rect.localRotation = Quaternion.Euler(0f, 0f,
            CardPresentationAngle(instance.OwnerPlayerIndex, false));
        if (before.Cards.TryGetValue(instanceId, out CardBefore old))
        {
            preview.GetComponent<CardView>()?.SetFaceDown(old.FaceDown);
            if (old.Visual != null)
            {
                rect.localRotation = old.Visual.localRotation;
                old.Visual.gameObject.SetActive(false);
            }
        }
        ghosts.Add(instanceId, rect);
        return rect;
    }

    private float CardPresentationAngle(int ownerPlayerIndex, bool defense) =>
        DuelBoardReadOnlyDemo.CardPresentationAngle(
            ownerPlayerIndex, defense, playbackFrame.ViewingPlayer);

    private BotCardView FindCard(long instanceId)
    {
        BotCardView current = playbackFrame?.FindCard(instanceId);
        if (current != null && current.CardId != DuelBoardState.HiddenCardId)
            return current;
        if (before != null && before.Cards.TryGetValue(
                instanceId, out CardBefore old))
            return old.Card;
        return current;
    }

    private Vector2 CardPosition(long instanceId)
    {
        if (ghosts.TryGetValue(instanceId, out RectTransform ghost))
            return ghost.anchoredPosition;
        if (before != null && before.Cards.TryGetValue(
                instanceId, out CardBefore old))
        {
            if (old.Visual != null)
                return Position(old.Visual);
            return ZonePosition(old.Owner, old.Zone, old.Index);
        }
        return Vector2.zero;
    }

    private float CardScale(long instanceId)
    {
        if (before != null && before.Cards.TryGetValue(
                instanceId, out CardBefore old))
        {
            if (old.Visual != null)
                return Mathf.Max(0.1f, Width(old.Visual) / 250f);
            if (old.Zone == CardZone.Hand)
                return 0.7f;
            if (old.Zone == CardZone.MonsterZone ||
                old.Zone == CardZone.SpellTrapZone ||
                old.Zone == CardZone.Deck ||
                old.Zone == CardZone.Graveyard)
                return 0.6f;
        }
        return 1f;
    }

    private Vector2 ZonePosition(int playerIndex, CardZone zone, int index)
    {
        Transform target = ZoneAnchor(playerIndex, zone, index);
        return target != null ? Position(target) : Vector2.zero;
    }

    private Transform ZoneAnchor(int playerIndex, CardZone zone, int index)
    {
        string side = playerIndex == before.ViewingPlayer ? "Player" : "Opp";
        string prefix = "SafeAreaRoot/BoardLayer/";
        string path;
        switch (zone)
        {
            case CardZone.Deck:
                path = side + "_PileColumn/" + side + "_DeckZone/CardAnchor";
                break;
            case CardZone.Graveyard:
                path = side + "_PileColumn/" + side + "_GraveyardZone/CardAnchor";
                break;
            case CardZone.MonsterZone:
            case CardZone.SpellTrapZone:
                int shownIndex = side == "Opp" ? 2 - index : index;
                string row = zone == CardZone.MonsterZone
                    ? "_MonsterRow/" + side + "_MonsterZone_"
                    : "_SpellTrapRow/" + side + "_SpellTrapZone_";
                path = side + row + shownIndex + "/CardAnchor";
                break;
            case CardZone.FieldZone:
                path = side + "_FieldZone/CardAnchor";
                break;
            default:
                path = side + "_HandArea/HandContent";
                break;
        }
        return transform.Find(prefix + path);
    }

    private Vector2 HandPosition(int playerIndex, long instanceId)
    {
        string side = playerIndex == before.ViewingPlayer ? "Player" : "Opp";
        RectTransform content = transform.Find(
            "SafeAreaRoot/BoardLayer/" + side + "_HandArea/HandContent")
            as RectTransform;
        if (content == null)
            return Vector2.zero;

        List<long> hand = visibleHands[playerIndex];
        int index = hand.IndexOf(instanceId);
        if (index < 0)
            return Position(content);

        float step = hand.Count > 1
            ? Mathf.Min(125f,
                Mathf.Max(0f, content.rect.width - 175f) / (hand.Count - 1))
            : 0f;
        int visualIndex = side == "Opp" ? hand.Count - 1 - index : index;
        Vector3 localOffset = Vector3.right * ((visualIndex - (hand.Count - 1) * 0.5f) * step);
        return visualRoot.InverseTransformPoint(content.TransformPoint((Vector3)content.rect.center + localOffset));
    }

    private TMP_Text MonsterLabel(long instanceId, string labelName)
    {
        if (before == null || !before.Cards.TryGetValue(
                instanceId, out CardBefore card) ||
            card.Zone != CardZone.MonsterZone)
            return null;
        string side = card.Owner == before.ViewingPlayer ? "Player" : "Opp";
        int index = side == "Opp" ? 2 - card.Index : card.Index;
        Transform target = transform.Find(
            "SafeAreaRoot/BoardLayer/" + side + "_MonsterRow/" +
            side + "_MonsterZone_" + index +
            "/RuntimeMonsterStatus/" + labelName);
        return target != null ? target.GetComponent<TMP_Text>() : null;
    }

    private TMP_Text PlayerLpLabel(int playerIndex)
    {
        string side = playerIndex == before.ViewingPlayer ? "Player" : "Opp";
        Transform target = transform.Find(
            "SafeAreaRoot/HudLayer/" + side + "_HUD/LpText");
        return target != null ? target.GetComponent<TMP_Text>() : null;
    }

    private TMP_Text PlayerEnergyLabel(int playerIndex)
    {
        string side = playerIndex == before.ViewingPlayer ? "Player" : "Opp";
        Transform target = transform.Find(
            "SafeAreaRoot/HudLayer/" + side + "_EnergyWidget/ValueText");
        return target != null ? target.GetComponent<TMP_Text>() : null;
    }

    private Vector2 LabelPosition(TMP_Text label)
    {
        return label != null ? Position(label.rectTransform) : Vector2.zero;
    }

    private Vector2 Position(Transform target)
    {
        RectTransform rect = target as RectTransform;
        Vector3 world = rect != null
            ? rect.TransformPoint(rect.rect.center)
            : target.position;
        return visualRoot.InverseTransformPoint(world);
    }

    private float Width(RectTransform rect)
    {
        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        return Vector3.Distance(
            visualRoot.InverseTransformPoint(corners[0]),
            visualRoot.InverseTransformPoint(corners[3]));
    }

    private float Height(RectTransform rect)
    {
        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        return Vector3.Distance(
            visualRoot.InverseTransformPoint(corners[0]),
            visualRoot.InverseTransformPoint(corners[1]));
    }

    private void ClearGhosts()
    {
        RestoreMovingMonsterStatus();
        foreach (RectTransform ghost in ghosts.Values)
            if (ghost != null)
            {
                ghost.gameObject.SetActive(false);
                Destroy(ghost.gameObject);
            }
        ghosts.Clear();
    }

    internal void SetWaitingForConfirmation(bool waiting)
    {
        waitingForConfirmation = waiting;
        if (blocker != null)
            blocker.SetActive(IsPlaying || waiting);
    }

    private void OnDisable() => StopPlayback();

    internal void StopPlayback()
    {
        StopAllCoroutines();
        ClearActivationPreview();
        announcedChainSources.Clear();
        ClearAttackDeclaration();
        pendingAttackerId = 0;
        pendingAttackTargetId = 0;
        pendingAttackLunged = false;
        ClearGhosts();
        foreach (GameObject status in hiddenGraveStatuses)
            if (status != null)
                status.SetActive(true);
        hiddenGraveStatuses.Clear();
        if (before != null)
            foreach (CardBefore card in before.Cards.Values)
                if (card.Visual != null)
                    card.Visual.gameObject.SetActive(true);
        pendingEvents.Clear();
        before = null;
        playbackFrame = null;
        waitingForConfirmation = false;
        IsPlaying = false;
        if (blocker != null)
            blocker.SetActive(false);
    }
}

// A translucent, input-transparent intention marker, separate from the attack motion.
public sealed class DuelAttackDeclarationArrow : MaskableGraphic
{
    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        float length = rectTransform.rect.width;
        if (length <= 0f) return;
        float head = Mathf.Min(34f, length * .3f);
        float neck = length - head;
        Color tail = color; tail.a *= .2f;
        mesh.AddVert(new Vector3(0f, -5f), tail, Vector2.zero);
        mesh.AddVert(new Vector3(0f, 5f), tail, Vector2.zero);
        mesh.AddVert(new Vector3(neck, 5f), color, Vector2.zero);
        mesh.AddVert(new Vector3(neck, -5f), color, Vector2.zero);
        mesh.AddTriangle(0, 1, 2); mesh.AddTriangle(2, 3, 0);
        mesh.AddVert(new Vector3(neck, 19f), color, Vector2.zero);
        mesh.AddVert(new Vector3(length, 0f), color, Vector2.zero);
        mesh.AddVert(new Vector3(neck, -19f), color, Vector2.zero);
        mesh.AddTriangle(4, 5, 6);
    }
}

// A restrained, input-transparent frame for monsters that have a legal Attack.
public sealed class DuelAttackReadyGlow : MonoBehaviour
{
    private readonly List<Image> edges = new List<Image>();

    public static GameObject Create(Transform parent)
    {
        GameObject root = new GameObject(
            "RuntimeAttackReadyGlow", typeof(RectTransform),
            typeof(Canvas), typeof(DuelAttackReadyGlow));
        root.layer = parent.gameObject.layer;
        RectTransform rect = root.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot =
            new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(270f, 370f);
        rect.SetAsFirstSibling();
        Canvas canvas = root.GetComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = 16;

        DuelAttackReadyGlow glow = root.GetComponent<DuelAttackReadyGlow>();
        glow.AddEdge("Top", new Vector2(0f, 185f),
            new Vector2(270f, 8f));
        glow.AddEdge("Bottom", new Vector2(0f, -185f),
            new Vector2(270f, 8f));
        glow.AddEdge("Left", new Vector2(-135f, 0f),
            new Vector2(8f, 370f));
        glow.AddEdge("Right", new Vector2(135f, 0f),
            new Vector2(8f, 370f));
        return root;
    }

    private void AddEdge(string name, Vector2 position, Vector2 size)
    {
        GameObject edge = new GameObject(
            name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        edge.layer = gameObject.layer;
        RectTransform rect = edge.GetComponent<RectTransform>();
        rect.SetParent(transform, false);
        rect.anchorMin = rect.anchorMax = rect.pivot =
            new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        Image image = edge.GetComponent<Image>();
        image.raycastTarget = false;
        edges.Add(image);
    }

    private void Update()
    {
        float alpha = 0.55f + 0.25f * Mathf.Sin(Time.unscaledTime * 5f);
        foreach (Image edge in edges)
            edge.color = new Color(1f, 0.78f, 0.1f, alpha);
    }
}
