using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Runtime-only bridge from card taps to concrete, validated GameActions.
// It reuses CardActionPanel and does not edit the saved scene or prefabs.
public sealed class DuelCardInteractionController : MonoBehaviour, IPointerClickHandler
{
    private const float CardListTop = .34f;
    private static readonly Color CardListIdleBorder = new Color32(53, 106, 140, 255);
    private static readonly Color CardListSelectedBorder = new Color32(255, 218, 90, 255);
    private const float CardInfoBodySize = 45f;
    private const float MinimumCardInfoBodySize = 24f;

    private sealed class ActionOption
    {
        public string Label { get; }
        public GameAction Action { get; }

        public ActionOption(string label, GameAction action)
        {
            Label = label;
            Action = action;
        }
    }

    private DuelBoardReadOnlyDemo board;
    private DuelBoardState state;
    private TMP_FontAsset panelFont;
    private GameObject detailPanel;
    private TMP_Text detailText;
    private RectTransform detailCardArea;
    private RectTransform detailButtonArea;
    private RectTransform cardInfoPanel, cardInfoButtons, regularDetailButtons;
    private TMP_Text cardInfoTitle, cardInfoBody, cardInfoClassification, cardActionHint;
    private readonly TMP_Text[] cardInfoStats = new TMP_Text[3];
    private RectTransform cardInfoBodyViewport;
    private ScrollRect cardInfoScroll;
    private GameObject fullCardPreview;
    private RectTransform cardListPanel;
    private TMP_Text cardListTitle;
    private string cardListHeading;
    private readonly List<GameObject> detailCards = new List<GameObject>();
    private readonly List<GameObject> detailButtons = new List<GameObject>();
    private readonly Dictionary<long, Image> tributeHighlights =
        new Dictionary<long, Image>();
    private readonly Dictionary<long, Image> targetHighlights =
        new Dictionary<long, Image>();
    private readonly Dictionary<long, TMP_Text> targetSelectionLabels =
        new Dictionary<long, TMP_Text>();
    private readonly Dictionary<long, string> targetSelectionBaseLabels =
        new Dictionary<long, string>();
    private readonly List<GameAction> pendingTargetActions =
        new List<GameAction>();
    private GameObject energyPanel;
    private TMP_Text energyText;
    private RectTransform energyAmountButtonArea;
    private RectTransform energyFooterButtonArea;
    private readonly List<GameObject> energyAmountButtons =
        new List<GameObject>();
    private readonly List<GameObject> energyFooterButtons =
        new List<GameObject>();
    private readonly Dictionary<int, Button> energyAmountButtonViews =
        new Dictionary<int, Button>();
    private readonly Dictionary<long, GameObject> cardObjects =
        new Dictionary<long, GameObject>();
    private readonly List<long> selectedTributes = new List<long>();
    private readonly List<long> selectedTargetInstanceIds = new List<long>();
    private CardInstance selectedCard;
    private Button tributeConfirmButton;
    private Button targetConfirmButton;
    private GameAction selectedEnergyAction;
    private Button energyConfirmButton;
    internal bool HasOpenWindow => (cardInfoPanel != null && cardInfoPanel.gameObject.activeSelf) ||
        cardListPanel != null ||
        fullCardPreview != null || (cardInfoButtons != null && cardInfoButtons.gameObject.activeSelf) ||
        (detailPanel != null && detailPanel.activeSelf) || (energyPanel != null && energyPanel.activeSelf);

    public void Initialize(DuelBoardReadOnlyDemo duelBoard)
    {
        board = duelBoard;
        Transform legacyPanel = transform.Find("SafeAreaRoot/OverlayLayer/CardActionPanel");
        panelFont = legacyPanel?.Find("PlaceholderText")?.GetComponent<TMP_Text>()?.font ??
            TMP_Settings.defaultFontAsset;
        if (legacyPanel != null) legacyPanel.gameObject.SetActive(false);
        InitializeDetailPanel();
        InitializeEnergyPanel();

        Transform safeArea = transform.Find("SafeAreaRoot");
        RectTransform tapArea = CreateRuntimeArea(safeArea, "EmptyBoardTapArea", Vector2.zero,
            Vector2.one, new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
        tapArea.SetAsFirstSibling();
        tapArea.gameObject.AddComponent<Image>().color = Color.clear;
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button != PointerEventData.InputButton.Left || board.IsPresenting ||
            cardInfoPanel == null || !cardInfoPanel.gameObject.activeSelf || fullCardPreview != null)
            return;

        GameObject target = eventData.pointerCurrentRaycast.gameObject;
        if (target == null || target.transform.IsChildOf(cardInfoPanel) || target.GetComponentInParent<CardView>() != null ||
            (cardListPanel != null && target.transform.IsChildOf(cardListPanel)))
            return;

        if (cardListPanel != null) cardInfoPanel.gameObject.SetActive(false);
        else CloseSelection();
    }

    internal void BeginRender(DuelBoardState newState)
    {
        state = newState;
        selectedCard = null;
        selectedTributes.Clear();
        cardObjects.Clear();
        CloseFullCardPreview();
        CloseDetailPanel();
        CloseEnergyPanel();
    }

    public void BindCard(
        CardInstance instance,
        GameObject cardObject,
        bool allowTap)
    {
        if (instance == null || cardObject == null)
            return;

        cardObjects[instance.InstanceId] = cardObject;
        if (!allowTap || instance.Definition.CardId == DuelBoardState.HiddenCardId)
            return;

        Button button = cardObject.GetComponent<Button>();
        if (button == null)
            button = cardObject.AddComponent<Button>();

        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.targetGraphic = cardObject.GetComponent<Graphic>() ??
            cardObject.GetComponentInChildren<Graphic>();
        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(AppGameAudio.WithClick(() => SelectCard(instance)));
        BindCardHold(cardObject, instance);
    }

    internal void BindCardHold(GameObject cardObject, CardInstance card) =>
        cardObject.AddComponent<DuelCardHoldGesture>().ShowPreview = () => ShowFullCardPreview(card);

    internal void ShowMatchResult(DuelBoardState completedState)
    {
        if (completedState == null || !completedState.IsFinished)
            return;

        selectedCard = null;
        selectedTributes.Clear();
        CloseEnergyPanel();
        ClearDetailRuntime();
        detailPanel.SetActive(true);
        detailText.text = completedState.WinnerPlayerIndex < 0 ? "Draw\nBoth players' LP reached 0." : "Player " +
            (completedState.WinnerPlayerIndex + 1) +
            " Wins\nThe opponent's LP reached 0.";
        AddPanelButton(
            detailButtonArea,
            detailButtons,
            "Close",
            CloseDetailPanel);
        LayoutPanelButtons(detailButtons);
    }

    public void CloseAllCardWindows()
    {
        CloseSelection();
    }

    internal void DismissForPresentation() => ClearSelectionWindows();

    public void ShowGraveyard(int playerIndex)
    {
        if (state == null || board.IsPresenting ||
            playerIndex < 0 || playerIndex >= state.Players.Count ||
            (cardListPanel != null && pendingTargetActions.Count > 0))
            return;

        GetComponentInChildren<DuelHudPrototypeController>(true)?.PrepareForCardSelection();
        ClearSelectionWindows();
        IReadOnlyList<CardInstance> graveyard = state.Players[playerIndex].Graveyard;
        var cards = new List<CardInstance>(graveyard.Count);
        for (int i = graveyard.Count - 1; i >= 0; i--)
            if (graveyard[i] != null) cards.Add(graveyard[i]);

        string heading = playerIndex == board.ViewingPlayerIndex ? "Your Graveyard" : "Opponent Graveyard";
        ShowCardList(cards, heading, false, "Close", CloseSelection);
    }

    public void ShowResponsePrompt()
    {
        if (!MayChoosePrivateEffect() || !state.HasOpenResponseWindow)
            return;

        ClearSelectionWindows();
        IReadOnlyList<GameAction> legalActions = state.LegalActions;
        List<GameAction> legalResponses = new List<GameAction>();
        GameAction passAction = null;
        for (int index = 0; index < legalActions.Count; index++)
        {
            GameAction action = legalActions[index];
            if (action.PlayerIndex != board.ViewingPlayerIndex)
                continue;
            if (action.Type == GameActionType.ActivateCard &&
                state.FindCard(action.SourceInstanceId)?.OwnerPlayerIndex == board.ViewingPlayerIndex)
                legalResponses.Add(action);
            else if (action.Type == GameActionType.PassResponse)
                passAction = action;
        }
        if (legalResponses.Count == 0 || passAction == null)
            return;

        ClearDetailRuntime();
        detailPanel.SetActive(true);

        if (state.ChainLinks == 0 &&
            state.ResponseType == ResponseWindowType.AttackDeclaration)
        {
            detailText.text =
                "Your opponent declared an attack.\n" +
                "Activate a card or effect?";
        }
        else
        {
            detailText.text =
                "A card or effect was activated (Chain Link " +
                state.ChainLinks + ").\nActivate a response?";
        }

        Dictionary<long, List<GameAction>> actionsByCard =
            new Dictionary<long, List<GameAction>>();
        foreach (GameAction action in legalResponses)
        {
            if (!actionsByCard.TryGetValue(
                    action.SourceInstanceId,
                    out List<GameAction> cardActions))
            {
                cardActions = new List<GameAction>();
                actionsByCard.Add(action.SourceInstanceId, cardActions);
            }
            cardActions.Add(action);
        }

        int cardIndex = 0;
        foreach (KeyValuePair<long, List<GameAction>> pair in actionsByCard)
        {
            CardInstance card = state.FindCard(pair.Key);
            if (card != null)
            {
                CreateResponseCardChoice(
                    card,
                    pair.Value,
                    cardIndex,
                    actionsByCard.Count);
                cardIndex++;
            }
        }

        Button passButton = AddPanelButton(
            detailButtonArea,
            detailButtons,
            "NO / PASS",
            () => Submit(passAction));
        SetButtonColor(passButton, new Color32(142, 31, 31, 250));
        LayoutPanelButtons(detailButtons);
    }

    public void ShowTriggeredEffectPrompt()
    {
        if (!MayChoosePrivateEffect() || !state.HasPendingTriggeredEffect)
            return;

        ClearSelectionWindows();
        EffectDefinition effect = state.TriggerEffect;
        IReadOnlyList<GameAction> legalActions = state.LegalActions;
        List<GameAction> choices = FindActions(
            legalActions,
            GameActionType.ResolveTriggeredEffect);
        GameAction decline = FindAction(
            legalActions,
            GameActionType.DeclineTriggeredEffect);
        if (decline == null || decline.PlayerIndex != board.ViewingPlayerIndex)
            return;

        selectedCard = state.FindCard(state.TriggerSource);
        ClearDetailRuntime();
        detailPanel.SetActive(true);
        bool fieldUpkeep = selectedCard != null && selectedCard.Definition.Category == CardCategory.Spell &&
            selectedCard.Definition.SpellType == SpellType.Field && effect?.Trigger == EffectTriggerType.EndPhase;
        int recoveryPerEnergy = 0;
        bool ambushChoice = false;
        foreach (EffectOperationDefinition operation in effect?.Operations ?? Array.Empty<EffectOperationDefinition>())
        {
            if (operation.Type == EffectOperationType.RestoreHealthPerRemovedAllocatedEnergy)
                recoveryPerEnergy = operation.Amount;
            if (operation.Type == EffectOperationType.SwitchToDefenseAfterBattle) ambushChoice = true;
        }
        if (fieldUpkeep || recoveryPerEnergy > 0 || ambushChoice || choices.Count == 0)
        {
            string name = selectedCard != null ? selectedCard.Definition.CardName : "this card";
            if (fieldUpkeep)
            {
                int cost = 0;
                foreach (EffectCostDefinition item in effect.Costs) cost += item.Amount;
                detailText.text = name + "\nPay " + cost + " Energy to keep this Field Spell, or send it to the Graveyard.";
            }
            else if (ambushChoice && selectedCard != null)
                detailText.text = name + "\nRemove all " + selectedCard.AllocatedEnergy +
                    " allocated Energy to change to Defense Position, or keep attacking position.";
            else if (selectedCard != null && recoveryPerEnergy > 0)
            {
                int recovered = Mathf.Min(selectedCard.MaximumHealth - selectedCard.CurrentHealth,
                    selectedCard.AllocatedEnergy * recoveryPerEnergy);
                detailText.text = name + "\nRemove all " + selectedCard.AllocatedEnergy +
                    " allocated Energy to recover " + recovered + " HP, or keep the Energy.";
            }
            else detailText.text = name + "\nThis effect is no longer available.";
            if (choices.Count > 0)
                AddPanelButton(detailButtonArea, detailButtons, fieldUpkeep ? "PAY" : ambushChoice ? "DEFENSE" : "RECOVER",
                    () => Submit(choices[0]));
            AddPanelButton(detailButtonArea, detailButtons, fieldUpkeep ? "DISCARD FIELD" : "SKIP",
                () => Submit(decline));
            LayoutPanelButtons(detailButtons);
            return;
        }
        pendingTargetActions.AddRange(choices);
        ShowCardList(CollectTargets(choices), TargetListHeading(), true, "Skip", () => Submit(decline));
    }

    private bool MayChoosePrivateEffect() =>
        state != null && !state.IsFinished && state.InteractionPlayerIndex == board.ViewingPlayerIndex &&
        board.CanUseInput(state.InteractionPlayerIndex);

    private void SelectCard(CardInstance card)
    {
        if (state == null || state.IsFinished || card == null || board.IsPresenting)
            return;
        if (cardListPanel != null && pendingTargetActions.Count > 0)
            return;

        if (cardInfoPanel != null && cardInfoPanel.gameObject.activeSelf &&
            selectedCard != null && selectedCard.InstanceId == card.InstanceId)
            return;

        DuelHudPrototypeController hudController =
            GetComponentInChildren<DuelHudPrototypeController>(true);
        hudController?.PrepareForCardSelection();
        selectedTributes.Clear();
        selectedCard = card;
        ShowActions(string.Empty);
    }

    private void ShowActions(string resultMessage)
    {
        if (selectedCard == null || state == null)
        {
            CloseDetailPanel();
            return;
        }

        CloseEnergyPanel();
        ClearDetailRuntime();
        CreateCardInformation(selectedCard);
        List<GameAction> cardActions = GetLegalActionsForSource(selectedCard);
        List<ActionOption> options = BuildDisplayOptions(
            selectedCard,
            cardActions);
        List<GameAction> activationActions = FindActions(
            cardActions,
            GameActionType.ActivateCard);
        List<GameAction> attackActions = FindActions(
            cardActions,
            GameActionType.Attack);
        int specialActionCount = 0;

        if (ContainsActionType(cardActions, GameActionType.SummonMonster))
        {
            AddPanelButton(
                detailButtonArea,
                detailButtons,
                "Summon",
                BeginSummon);
            specialActionCount++;
        }

        if (ContainsActionType(cardActions, GameActionType.AllocateEnergy))
        {
            AddPanelButton(
                detailButtonArea,
                detailButtons,
                "Allocate Energy",
                ShowEnergyAllocation);
            specialActionCount++;
        }

        if (activationActions.Count > 0)
        {
            List<GameAction> actions = activationActions;
            AddPanelButton(
                detailButtonArea,
                detailButtons,
                BuildActivationLabel(selectedCard),
                () => BeginActivation(actions));
            specialActionCount++;
        }

        if (attackActions.Count > 0)
        {
            List<GameAction> targetedAttacks = new List<GameAction>();
            GameAction directAttack = null;
            for (int index = 0; index < attackActions.Count; index++)
            {
                if (attackActions[index].TargetInstanceIds.Count == 0)
                    directAttack = attackActions[index];
                else
                    targetedAttacks.Add(attackActions[index]);
            }

            if (targetedAttacks.Count > 0)
            {
                List<GameAction> actions = targetedAttacks;
                AddPanelButton(
                    detailButtonArea,
                    detailButtons,
                    "Attack",
                    () => ShowTargetSelection(actions));
                specialActionCount++;
            }
            else if (directAttack != null)
            {
                GameAction action = directAttack;
                AddPanelButton(
                    detailButtonArea,
                    detailButtons,
                    "Direct Attack",
                    () => Submit(action));
                specialActionCount++;
            }
        }

        foreach (ActionOption option in options)
        {
            GameAction action = option.Action;
            AddPanelButton(
                detailButtonArea,
                detailButtons,
                option.Label,
                () => Submit(action));
        }
        if (state.HasOpenResponseWindow && MayChoosePrivateEffect())
        {
            GameAction pass = FindAction(
                state.LegalActions,
                GameActionType.PassResponse);
            if (pass != null)
            {
                AddPanelButton(
                    detailButtonArea,
                    detailButtons,
                    "Pass",
                    () => Submit(pass));
            }
        }
        string guidance;
        if (!string.IsNullOrEmpty(resultMessage))
            guidance = resultMessage;
        else if (options.Count + specialActionCount == 0)
            guidance = GetNoActionReason(selectedCard);
        else
            guidance = "";

        FitCardInformation(guidance);
    }

    private List<GameAction> GetLegalActionsForSource(CardInstance card)
    {
        List<GameAction> results = new List<GameAction>();
        if (card == null || !MayChoosePrivateEffect())
            return results;

        IReadOnlyList<GameAction> legalActions = state.LegalActions;
        for (int index = 0; index < legalActions.Count; index++)
        {
            GameAction action = legalActions[index];
            if (action.SourceInstanceId == card.InstanceId)
                results.Add(action);
        }
        return results;
    }

    private List<ActionOption> BuildDisplayOptions(
        CardInstance card,
        IReadOnlyList<GameAction> cardActions)
    {
        List<ActionOption> options = new List<ActionOption>();
        for (int index = 0; index < cardActions.Count; index++)
        {
            GameAction action = cardActions[index];
            if (action.Type == GameActionType.SummonMonster ||
                action.Type == GameActionType.AllocateEnergy ||
                action.Type == GameActionType.ActivateCard ||
                action.Type == GameActionType.Attack)
                continue;

            options.Add(new ActionOption(
                BuildActionLabel(card, action),
                action));
        }
        return options;
    }

    private string BuildActionLabel(CardInstance card, GameAction action)
    {
        switch (action.Type)
        {
            case GameActionType.SetTrap:
                return "Set Trap";
            case GameActionType.ChangeBattlePosition:
                return action.BattlePosition == BattlePosition.Attack
                    ? "To ATK"
                    : "To DEF";
            default:
                return action.Type.ToString();
        }
    }

    private static string BuildActivationLabel(CardInstance card)
    {
        if (card.Definition.Category == CardCategory.Monster)
            return "Activate Effect";
        if (card.Definition.Category == CardCategory.Trap)
            return "Activate Trap";
        if (card.Definition.SpellType == SpellType.Field)
            return "Activate Field";
        if (card.Definition.SpellType == SpellType.Equip)
            return "Equip";
        return "Activate";
    }

    private static List<GameAction> FindActions(
        IReadOnlyList<GameAction> actions,
        GameActionType type)
    {
        List<GameAction> matches = new List<GameAction>();
        for (int index = 0; index < actions.Count; index++)
        {
            if (actions[index].Type == type)
                matches.Add(actions[index]);
        }
        return matches;
    }

    private void BeginActivation(List<GameAction> actions)
    {
        if (actions == null || actions.Count == 0)
            return;

        List<GameAction> targetedActions = new List<GameAction>();
        for (int index = 0; index < actions.Count; index++)
        {
            if (actions[index].TargetInstanceIds.Count > 0)
                targetedActions.Add(actions[index]);
        }

        if (targetedActions.Count > 0)
        {
            ShowTargetSelection(targetedActions);
            return;
        }

        GameAction action = actions[0];
        if (selectedCard.Definition.Category == CardCategory.Monster)
            ShowMonsterEffectConfirmation(action);
        else
            Submit(action);
    }

    private void ShowTargetSelection(List<GameAction> actions)
    {
        CloseEnergyPanel();
        ClearDetailRuntime();
        pendingTargetActions.AddRange(actions);
        if (actions[0].Type != GameActionType.Attack)
        {
            ShowCardList(CollectTargets(actions), TargetListHeading(), true, "Cancel", CancelCardWorkflow);
            return;
        }

        detailPanel.SetActive(true);
        List<long> targetIds = new List<long>();
        for (int index = 0; index < actions.Count; index++)
        {
            for (int targetIndex = 0;
                 targetIndex < actions[index].TargetInstanceIds.Count;
                 targetIndex++)
            {
                long targetId = actions[index].TargetInstanceIds[targetIndex];
                if (targetId != 0 && !targetIds.Contains(targetId))
                    targetIds.Add(targetId);
            }
        }

        targetIds.Sort(CompareTargetScreenOrder);

        for (int index = 0; index < targetIds.Count; index++)
        {
            CardInstance target = state.FindCard(targetIds[index]);
            if (target == null)
                continue;

            Image highlight = CreateTargetCard(
                target,
                index,
                targetIds.Count);
            targetHighlights[target.InstanceId] = highlight;
        }

        targetConfirmButton = AddPanelButton(
            detailButtonArea,
            detailButtons,
            "OK",
            ConfirmTargetActivation);
        AddPanelButton(
            detailButtonArea,
            detailButtons,
            "Cancel",
            CancelCardWorkflow);
        LayoutPanelButtons(detailButtons);
        UpdateTargetSelectionVisuals();
    }

    private void ToggleTarget(long instanceId)
    {
        if (selectedTargetInstanceIds.Contains(instanceId))
        {
            selectedTargetInstanceIds.Remove(instanceId);
        }
        else
        {
            int required = GetRequiredTargetCount();
            if (selectedTargetInstanceIds.Count < required)
                selectedTargetInstanceIds.Add(instanceId);
        }
        UpdateTargetSelectionVisuals();
    }

    private void UpdateTargetSelectionVisuals()
    {
        int required = GetRequiredTargetCount();
        if (cardListPanel != null)
        {
            cardListTitle.text = cardListHeading + "\nSelected " + selectedTargetInstanceIds.Count + "/" + required +
                (required > 1 ? "  ·  Order matters" : "");
            foreach (KeyValuePair<long, Image> pair in targetHighlights)
            {
                int order = selectedTargetInstanceIds.IndexOf(pair.Key);
                pair.Value.color = order >= 0 ? CardListSelectedBorder : CardListIdleBorder;
                if (targetSelectionLabels.TryGetValue(pair.Key, out TMP_Text badge))
                {
                    badge.transform.parent.gameObject.SetActive(order >= 0);
                    if (order >= 0) badge.text = (order + 1).ToString();
                }
            }
            targetConfirmButton.interactable = FindSelectedTargetAction() != null;
            return;
        }
        detailText.text = BuildTargetSelectionPrompt(required);

        foreach (KeyValuePair<long, Image> pair in targetHighlights)
        {
            pair.Value.color = selectedTargetInstanceIds.Contains(pair.Key)
                ? new Color32(224, 174, 48, 245)
                : new Color32(22, 77, 139, 235);
            if (targetSelectionLabels.TryGetValue(
                    pair.Key,
                    out TMP_Text label) &&
                targetSelectionBaseLabels.TryGetValue(
                    pair.Key,
                    out string baseLabel))
            {
                int order = selectedTargetInstanceIds.IndexOf(pair.Key);
                label.text = required > 1 && order >= 0
                    ? baseLabel + "  [" + (order + 1) + "]"
                    : baseLabel;
            }
        }

        if (targetConfirmButton != null)
            targetConfirmButton.interactable =
                selectedTargetInstanceIds.Count == required;
    }

    private void ConfirmTargetActivation()
    {
        GameAction action = FindSelectedTargetAction();
        if (action != null) Submit(action);
    }

    private GameAction FindSelectedTargetAction()
    {
        if (selectedTargetInstanceIds.Count != GetRequiredTargetCount()) return null;
        for (int index = 0; index < pendingTargetActions.Count; index++)
        {
            GameAction action = pendingTargetActions[index];
            if (HaveSameOrderedIds(
                    action.TargetInstanceIds,
                    selectedTargetInstanceIds))
                return action;
        }
        return null;
    }

    private string TargetListHeading()
    {
        int required = GetRequiredTargetCount();
        string source = selectedCard != null ? selectedCard.Definition.CardName : "this effect";
        return "Select " + required + (required == 1 ? " target for " : " targets for ") + source;
    }

    private int GetRequiredTargetCount()
    {
        return pendingTargetActions.Count == 0
            ? 1
            : pendingTargetActions[0].TargetInstanceIds.Count;
    }

    private string BuildTargetSelectionPrompt(int required)
    {
        GameActionType actionType = pendingTargetActions.Count > 0
            ? pendingTargetActions[0].Type
            : GameActionType.ActivateCard;
        string heading = actionType == GameActionType.Attack
            ? "Choose a Monster to attack with " +
              selectedCard.Definition.CardName + "."
            : "Select " + required +
              (required == 1 ? " target for " : " targets for ") +
              selectedCard.Definition.CardName + ".";
        return heading +
            (required > 1 ? "\nSelection order matters." : string.Empty) +
            "\nSelected " + selectedTargetInstanceIds.Count + "/" + required;
    }

    private int CompareTargetScreenOrder(long leftId, long rightId)
    {
        CardInstance left = state.FindCard(leftId);
        CardInstance right = state.FindCard(rightId);
        return GetScreenZoneIndex(left).CompareTo(
            GetScreenZoneIndex(right));
    }

    private int GetScreenZoneIndex(CardInstance card)
    {
        if (card == null)
            return int.MaxValue;

        DuelBoardState.Player owner = state.Players[card.OwnerPlayerIndex];
        int zoneIndex = FindMonsterZoneIndex(owner, card.InstanceId);
        if (zoneIndex < 0)
            return int.MaxValue;

        bool isOpponentFromCurrentView =
            card.OwnerPlayerIndex != board.ViewingPlayerIndex;
        return isOpponentFromCurrentView
            ? owner.MonsterZones.Count - 1 - zoneIndex
            : zoneIndex;
    }

    private static bool HaveSameOrderedIds(
        IReadOnlyList<long> left,
        IReadOnlyList<long> right)
    {
        if (left.Count != right.Count)
            return false;
        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
                return false;
        }
        return true;
    }

    private static bool ContainsActionType(
        IReadOnlyList<GameAction> actions,
        GameActionType type)
    {
        return FindAction(actions, type) != null;
    }

    private static GameAction FindAction(
        IReadOnlyList<GameAction> actions,
        GameActionType type)
    {
        for (int index = 0; index < actions.Count; index++)
        {
            if (actions[index].Type == type)
                return actions[index];
        }
        return null;
    }

    private void BeginSummon()
    {
        selectedTributes.Clear();
        if (selectedCard.Definition.TributeCount == 0)
            ShowSummonPositionChoices();
        else
            ShowTributeSelection();
    }

    private void ShowTributeSelection()
    {
        CloseEnergyPanel();
        ClearDetailRuntime();
        detailPanel.SetActive(true);
        tributeHighlights.Clear();

        DuelBoardState.Player player = state.Players[state.CurrentPlayerIndex];
        for (int zoneIndex = 0;
             zoneIndex < player.MonsterZones.Count;
             zoneIndex++)
        {
            CardInstance monster = player.MonsterZones[zoneIndex];
            if (monster == null || !IsLegalTributeCandidate(monster.InstanceId))
                continue;

            Image highlight = CreateTributeCard(monster, zoneIndex);
            tributeHighlights[monster.InstanceId] = highlight;
        }

        tributeConfirmButton = AddPanelButton(
            detailButtonArea,
            detailButtons,
            "OK",
            ShowSummonPositionChoices);
        AddPanelButton(
            detailButtonArea,
            detailButtons,
            "Cancel",
            CancelCardWorkflow);
        LayoutPanelButtons(detailButtons);
        UpdateTributeSelectionVisuals();
    }

    private void ToggleTribute(long instanceId)
    {
        if (selectedTributes.Contains(instanceId))
        {
            selectedTributes.Remove(instanceId);
        }
        else if (selectedTributes.Count < selectedCard.Definition.TributeCount)
        {
            selectedTributes.Add(instanceId);
            DuelBoardState.Player player = state.Players[state.CurrentPlayerIndex];
            selectedTributes.Sort((left, right) =>
                FindMonsterZoneIndex(player, left).CompareTo(
                    FindMonsterZoneIndex(player, right)));

            if (!CanCompleteSelectedTributes())
                selectedTributes.Remove(instanceId);
        }

        UpdateTributeSelectionVisuals();
    }

    private void UpdateTributeSelectionVisuals()
    {
        int required = selectedCard.Definition.TributeCount;
        detailText.text = "Select " + required + " tribute(s) for " +
            selectedCard.Definition.CardName + "\nSelected " +
            selectedTributes.Count + "/" + required;

        foreach (KeyValuePair<long, Image> pair in tributeHighlights)
        {
            pair.Value.color = selectedTributes.Contains(pair.Key)
                ? new Color32(224, 174, 48, 245)
                : new Color32(22, 77, 139, 235);
        }

        if (tributeConfirmButton != null)
        {
            tributeConfirmButton.interactable =
                selectedTributes.Count == required &&
                (FindLegalSummon(
                     BattlePosition.Attack,
                     selectedTributes) != null ||
                 FindLegalSummon(
                     BattlePosition.Defense,
                     selectedTributes) != null);
        }
    }

    private void ShowSummonPositionChoices()
    {
        CloseDetailPanel();
        CloseEnergyPanel();
        if (cardInfoButtons == null) InitializeCardInformation();
        cardInfoButtons.gameObject.SetActive(true);
        cardInfoButtons.SetAsLastSibling();

        GameAction attackSummon = FindLegalSummon(
            BattlePosition.Attack,
            selectedTributes);
        if (attackSummon != null)
        {
            AddPanelButton(cardInfoButtons, detailButtons,
                "Attack Position",
                () => SubmitSummon(BattlePosition.Attack));
        }

        GameAction defenseSummon = FindLegalSummon(
            BattlePosition.Defense,
            selectedTributes);
        if (defenseSummon != null)
        {
            AddPanelButton(cardInfoButtons, detailButtons,
                "Defense Position",
                () => SubmitSummon(BattlePosition.Defense));
        }

        AddPanelButton(cardInfoButtons, detailButtons, "Cancel", CancelCardWorkflow);
        LayoutCardActionStrip("");
    }

    private void SubmitSummon(BattlePosition position)
    {
        GameAction action = FindLegalSummon(
            position,
            selectedTributes);
        if (action == null)
        {
            ShowActions("No legal Monster Zone is available.");
            return;
        }

        Submit(action);
    }

    private void ShowEnergyAllocation()
    {
        CloseDetailPanel();
        ClearEnergyRuntime();
        energyPanel.SetActive(true);

        DuelBoardState.Player player = state.Players[state.CurrentPlayerIndex];
        energyText.text = "Allocate Energy to " +
            selectedCard.Definition.CardName +
            "\nAvailable Energy: " + player.AvailableEnergy;

        List<GameAction> cardActions = GetLegalActionsForSource(selectedCard);
        for (int index = 0; index < cardActions.Count; index++)
        {
            GameAction action = cardActions[index];
            if (action.Type != GameActionType.AllocateEnergy)
                continue;

            GameAction selectableAction = action;
            Button amountButton = AddPanelButton(
                energyAmountButtonArea,
                energyAmountButtons,
                action.Amount.ToString(),
                () => SelectEnergyAmount(selectableAction));
            energyAmountButtonViews[action.Amount] = amountButton;
        }

        energyConfirmButton = AddPanelButton(
            energyFooterButtonArea,
            energyFooterButtons,
            "OK",
            ConfirmEnergyAllocation);
        energyConfirmButton.interactable = false;
        AddPanelButton(
            energyFooterButtonArea,
            energyFooterButtons,
            "Cancel",
            CancelEnergyAllocation);
        LayoutPanelButtons(energyAmountButtons);
        LayoutPanelButtons(energyFooterButtons);
    }

    private void SelectEnergyAmount(GameAction action)
    {
        selectedEnergyAction = action;
        foreach (KeyValuePair<int, Button> pair in energyAmountButtonViews)
        {
            SetButtonColor(
                pair.Value,
                pair.Key == action.Amount
                    ? new Color32(224, 174, 48, 245)
                    : new Color32(22, 77, 139, 245));
        }

        if (energyConfirmButton != null)
            energyConfirmButton.interactable = true;
    }

    private void ConfirmEnergyAllocation()
    {
        if (selectedEnergyAction != null)
            Submit(selectedEnergyAction);
    }

    private void CancelEnergyAllocation()
    {
        CloseSelection();
    }

    private void CancelCardWorkflow()
    {
        CloseSelection();
    }

    private void Submit(GameAction action)
    {
        ActionResult result = board.TryApplyAction(action);
        if (result.Succeeded)
        {
            Debug.Log(
                "Card UI action accepted: " + action +
                " (" + result.Events.Count + " event(s)).",
                this);
            return;
        }

        CloseDetailPanel();
        CloseEnergyPanel();
        ShowActions("Rejected by GameRules: " + result.ErrorMessage);
        Debug.LogWarning(
            "Card UI action rejected: " + result.ErrorMessage,
            this);
    }

    private string GetNoActionReason(CardInstance card)
    {
        if (card.OwnerPlayerIndex != state.InteractionPlayerIndex)
            return "Opponent card: no player action available.";
        if (state.HasOpenResponseWindow)
            return "This card cannot respond now. Choose another Trap or Pass.";
        if (card.Zone == CardZone.Hand &&
            card.Definition.Category == CardCategory.Trap)
            return "This Trap cannot be Set now: check Main Phase and open zones.";
        if (card.Zone == CardZone.Hand &&
            card.Definition.Category == CardCategory.Spell)
            return "This Spell has no legal activation or target now.";
        if (card.Zone == CardZone.Hand &&
            card.Definition.Category == CardCategory.Monster)
            return "No legal summon: check Energy, tributes, and zones.";
        return "No legal action is available for this card now.";
    }

    private static int FindMonsterZoneIndex(
        DuelBoardState.Player player,
        long instanceId)
    {
        for (int index = 0; index < player.MonsterZones.Count; index++)
        {
            CardInstance monster = player.MonsterZones[index];
            if (monster != null && monster.InstanceId == instanceId)
                return index;
        }
        return -1;
    }

    private GameAction FindLegalSummon(
        BattlePosition position,
        IReadOnlyList<long> tributes)
    {
        List<GameAction> actions = GetLegalActionsForSource(selectedCard);
        for (int index = 0; index < actions.Count; index++)
        {
            GameAction action = actions[index];
            if (action.Type == GameActionType.SummonMonster &&
                action.BattlePosition == position &&
                HaveSameIds(action.TributeInstanceIds, tributes))
            {
                return action;
            }
        }
        return null;
    }

    private bool IsLegalTributeCandidate(long instanceId)
    {
        List<GameAction> actions = GetLegalActionsForSource(selectedCard);
        for (int actionIndex = 0; actionIndex < actions.Count; actionIndex++)
        {
            GameAction action = actions[actionIndex];
            if (action.Type != GameActionType.SummonMonster)
                continue;

            for (int tributeIndex = 0;
                 tributeIndex < action.TributeInstanceIds.Count;
                 tributeIndex++)
            {
                if (action.TributeInstanceIds[tributeIndex] == instanceId)
                    return true;
            }
        }
        return false;
    }

    private bool CanCompleteSelectedTributes()
    {
        List<GameAction> actions = GetLegalActionsForSource(selectedCard);
        for (int actionIndex = 0; actionIndex < actions.Count; actionIndex++)
        {
            GameAction action = actions[actionIndex];
            if (action.Type == GameActionType.SummonMonster &&
                ContainsAllIds(
                    action.TributeInstanceIds,
                    selectedTributes))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsAllIds(
        IReadOnlyList<long> available,
        IReadOnlyList<long> selected)
    {
        for (int selectedIndex = 0;
             selectedIndex < selected.Count;
             selectedIndex++)
        {
            bool found = false;
            for (int availableIndex = 0;
                 availableIndex < available.Count;
                 availableIndex++)
            {
                if (selected[selectedIndex] == available[availableIndex])
                {
                    found = true;
                    break;
                }
            }

            if (!found)
                return false;
        }
        return true;
    }

    private static bool HaveSameIds(
        IReadOnlyList<long> left,
        IReadOnlyList<long> right)
    {
        return left.Count == right.Count && ContainsAllIds(left, right);
    }

    private void ShowMonsterEffectConfirmation(GameAction action)
    {
        ClearDetailRuntime();
        detailPanel.SetActive(true);
        detailText.text =
            "Activate the effect of \"" +
            selectedCard.Definition.CardName + "\"?";

        GameObject bodyObject = new GameObject(
            "EffectConfirmationText",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(TextMeshProUGUI));
        bodyObject.layer = detailCardArea.gameObject.layer;
        RectTransform bodyRect = bodyObject.GetComponent<RectTransform>();
        bodyRect.SetParent(detailCardArea, false);
        bodyRect.anchorMin = new Vector2(0.08f, 0.12f);
        bodyRect.anchorMax = new Vector2(0.92f, 0.88f);
        bodyRect.offsetMin = Vector2.zero;
        bodyRect.offsetMax = Vector2.zero;

        TextMeshProUGUI body = bodyObject.GetComponent<TextMeshProUGUI>();
        body.font = panelFont;
        body.fontSize = 31f;
        body.color = Color.white;
        body.alignment = TextAlignmentOptions.Center;
        body.enableWordWrapping = true;
        body.text = selectedCard.Definition.EffectText;
        body.raycastTarget = false;
        AppShellSkin.GrowDuelLabel(body);
        detailCards.Add(bodyObject);

        Button noButton = AddPanelButton(
            detailButtonArea,
            detailButtons,
            "NO",
            () => ShowActions(string.Empty));
        SetButtonColor(noButton, new Color32(142, 31, 31, 250));
        Button yesButton = AddPanelButton(
            detailButtonArea,
            detailButtons,
            "YES",
            () => Submit(action));
        SetButtonColor(yesButton, new Color32(19, 85, 151, 250));
        LayoutPanelButtons(detailButtons);
    }

    private void CreateCardInformation(CardInstance card, bool listPreview = false)
    {
        if (cardInfoPanel == null)
            InitializeCardInformation();

        detailPanel.SetActive(false);
        cardInfoPanel.gameObject.SetActive(true);
        cardInfoPanel.SetAsLastSibling();
        cardInfoButtons.gameObject.SetActive(!listPreview);
        if (!listPreview)
        {
            cardInfoButtons.SetAsLastSibling();
            detailButtonArea = cardInfoButtons;
        }
        CardDefinition definition = card.Definition;
        cardInfoTitle.text = definition.CardName;
        cardInfoBody.text = definition.EffectText;
        bool monster = definition.Category == CardCategory.Monster;
        cardInfoStats[0].text = monster ? "HP  " + card.CurrentHealth + "/" + card.MaximumHealth : definition.Category.ToString();
        cardInfoStats[1].text = monster ? "ATK  " + card.CurrentAttack :
            definition.Category == CardCategory.Spell ? definition.SpellType.ToString() : definition.TrapType.ToString();
        cardInfoStats[2].text = monster ? "DEF  " + card.CurrentDefense : "Speed  " + (int)definition.Speed;
        cardInfoClassification.gameObject.SetActive(monster);
        if (monster)
            cardInfoClassification.text = definition.MonsterRank + "  /  " + definition.MonsterType + "  /  " +
                definition.MonsterAttribute + "     •     Attack Energy  " + card.AllocatedEnergy + "/" +
                definition.AttackEnergyRequirement;
    }

    private void InitializeCardInformation()
    {
        Transform overlay = detailPanel.transform.parent;
        cardInfoPanel = CreateRuntimeArea(overlay, "CardInformation",
            new Vector2(.04f, .74f), new Vector2(.96f, .74f),
            new Vector2(.5f, 1f), new Vector2(0f, 320f), Vector2.zero);
        Image background = cardInfoPanel.gameObject.AddComponent<Image>();
        AppShellSkin.StyleDuelSurface(background);
        background.color = new Color32(6, 16, 31, 245);
        Image edge = cardInfoPanel.Find("SurfaceEdge")?.GetComponent<Image>();
        if (edge != null) edge.color = new Color32(85, 204, 229, 235);

        AddCardInfoBand("TitleSurface", 10f, 80f, new Color32(13, 46, 67, 255));
        AddCardInfoBand("TitleDivider", 90f, 2f, new Color32(80, 186, 211, 235));
        AddCardInfoBand("StatsDivider", 152f, 2f, new Color32(57, 113, 139, 230));
        cardInfoTitle = CreateCardInfoLabel("CardName", 0, 1, 10f, 80f, 53f);
        cardInfoTitle.alignment = TextAlignmentOptions.MidlineLeft;
        cardInfoTitle.fontStyle = FontStyles.Bold;
        for (int i = 0; i < cardInfoStats.Length; i++)
        {
            cardInfoStats[i] = CreateCardInfoLabel("Stat" + i, i / 3f, (i + 1) / 3f, 92f, 60f, 42f);
            cardInfoStats[i].fontStyle = FontStyles.Bold;
        }
        cardInfoClassification = CreateCardInfoLabel("Classification", 0, 1, 154f, 51f, 39f);
        cardInfoClassification.alignment = TextAlignmentOptions.MidlineLeft;
        cardInfoClassification.color = new Color32(154, 224, 233, 255);

        cardInfoBodyViewport = CreateRuntimeArea(cardInfoPanel, "TextViewport", Vector2.zero,
            Vector2.one, new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
        cardInfoBodyViewport.gameObject.AddComponent<Image>().color = Color.clear;
        cardInfoBodyViewport.gameObject.AddComponent<RectMask2D>();
        cardInfoScroll = cardInfoBodyViewport.gameObject.AddComponent<ScrollRect>();
        cardInfoBody = CreatePanelLabel(cardInfoBodyViewport, "CardText", "", CardInfoBodySize);
        RectTransform body = cardInfoBody.rectTransform;
        body.anchorMin = new Vector2(0f, 1f);
        body.anchorMax = Vector2.one;
        body.pivot = new Vector2(.5f, 1f);
        body.anchoredPosition = Vector2.zero;
        cardInfoBody.font = cardInfoTitle.font;
        cardInfoBody.enableAutoSizing = false;
        cardInfoBody.richText = false;
        cardInfoBody.alignment = TextAlignmentOptions.TopLeft;
        cardInfoScroll.viewport = cardInfoBodyViewport;
        cardInfoScroll.content = body;
        cardInfoScroll.horizontal = false;
        cardInfoScroll.movementType = ScrollRect.MovementType.Clamped;
        cardInfoScroll.scrollSensitivity = 55f;

        cardInfoButtons = CreateRuntimeArea(overlay, "CardActions", new Vector2(.04f, .5f),
            new Vector2(.96f, .5f), new Vector2(.5f, .5f),
            new Vector2(0f, 72f), new Vector2(0f, -600f));
        RectTransform hint = CreateRuntimeArea(cardInfoButtons, "ActionHint", new Vector2(0f, 1f),
            Vector2.one, new Vector2(.5f, 0f), new Vector2(-16f, 48f), new Vector2(0f, 4f));
        Image hintBackground = hint.gameObject.AddComponent<Image>();
        AppShellSkin.StyleDuelSurface(hintBackground);
        hintBackground.raycastTarget = false;
        cardActionHint = CreatePanelLabel(hint, "Message", "", 32f);
        cardActionHint.fontSizeMax = 36f;
        cardActionHint.rectTransform.anchorMin = Vector2.zero;
        cardActionHint.rectTransform.anchorMax = Vector2.one;
        cardActionHint.rectTransform.offsetMin = new Vector2(12f, 0f);
        cardActionHint.rectTransform.offsetMax = new Vector2(-12f, 0f);
        cardActionHint.font = cardInfoTitle.font;
        cardActionHint.enableWordWrapping = false;
        cardActionHint.overflowMode = TextOverflowModes.Ellipsis;
    }

    private void AddCardInfoBand(string name, float top, float height, Color color)
    {
        RectTransform band = CreateRuntimeArea(cardInfoPanel, name, new Vector2(0f, 1f),
            Vector2.one, new Vector2(.5f, 1f), new Vector2(-20f, height), new Vector2(0f, -top));
        Image image = band.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
    }

    private TMP_Text CreateCardInfoLabel(string name, float left, float right, float top, float height, float size)
    {
        TMP_Text label = CreatePanelLabel(cardInfoPanel, name, "", size);
        label.rectTransform.anchorMin = new Vector2(left, 1f);
        label.rectTransform.anchorMax = new Vector2(right, 1f);
        label.rectTransform.offsetMin = new Vector2(26f, -top - height);
        label.rectTransform.offsetMax = new Vector2(-26f, -top);
        label.font = TMP_Settings.defaultFontAsset ?? panelFont;
        label.enableWordWrapping = false;
        label.enableAutoSizing = true;
        label.fontSizeMin = 24f;
        label.fontSizeMax = size;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.richText = false;
        return label;
    }

    private void FitCardInformation(string guidance = "", bool listPreview = false)
    {
        cardInfoBodyViewport.offsetMin = new Vector2(26f, 22f);
        cardInfoBodyViewport.offsetMax = new Vector2(-26f, cardInfoClassification.gameObject.activeSelf ? -208f : -168f);
        Rect parentRect = ((RectTransform)cardInfoPanel.parent).rect;
        float width = Mathf.Max(1f, cardInfoPanel.rect.width - 52f);
        const float textPadding = 4f;
        float chromeHeight = cardInfoBodyViewport.offsetMin.y - cardInfoBodyViewport.offsetMax.y;
        float maxHeight = listPreview ? parentRect.height * (.74f - CardListTop) - 16f : parentRect.height * .44f;
        cardInfoBody.fontSize = CardInfoBodySize;
        float paddingHeight = chromeHeight + textPadding;
        float preferredHeight = cardInfoBody.GetPreferredValues(cardInfoBody.text, width, Mathf.Infinity).y;
        float panelHeight = Mathf.Min(Mathf.Max(320f, preferredHeight + paddingHeight), maxHeight);
        cardInfoPanel.sizeDelta = new Vector2(0f, panelHeight);
        float availableHeight = Mathf.Max(0f, panelHeight - paddingHeight);

        if (preferredHeight > availableHeight)
        {
            // Keep the largest fitting size in quarter-point steps. Very long text stays scrollable.
            int smallest = Mathf.RoundToInt(MinimumCardInfoBodySize * 4f);
            int largest = Mathf.RoundToInt(CardInfoBodySize * 4f) - 1;
            while (smallest < largest)
            {
                int candidate = (smallest + largest + 1) / 2;
                cardInfoBody.fontSize = candidate / 4f;
                float candidateHeight = cardInfoBody.GetPreferredValues(cardInfoBody.text, width, Mathf.Infinity).y;
                if (candidateHeight <= availableHeight)
                    smallest = candidate;
                else
                    largest = candidate - 1;
            }
            cardInfoBody.fontSize = smallest / 4f;
            preferredHeight = cardInfoBody.GetPreferredValues(cardInfoBody.text, width, Mathf.Infinity).y;
        }

        cardInfoBody.rectTransform.sizeDelta = new Vector2(0f, preferredHeight + textPadding);
        cardInfoScroll.StopMovement();
        cardInfoBody.rectTransform.anchoredPosition = Vector2.zero;
        if (!listPreview) LayoutCardActionStrip(guidance);
    }

    private void LayoutCardActionStrip(string guidance)
    {
        RectTransform energy = transform.Find("SafeAreaRoot/HudLayer/Player_EnergyWidget") as RectTransform;
        const float buttonWidth = 270f;
        const float minimumRowWidth = 190f;
        const float buttonHeight = 112f;
        const float gap = 14f;
        float stripWidth = cardInfoButtons.rect.width;
        int capacity = Mathf.Max(1, Mathf.FloorToInt((stripWidth + gap) / (minimumRowWidth + gap)));
        int perRow = Mathf.Clamp(detailButtons.Count, 1, capacity);
        float width = Mathf.Min(buttonWidth, (stripWidth + gap) / perRow - gap);
        float spacing = width + gap;
        int rows = Mathf.Max(1, (detailButtons.Count + perRow - 1) / perRow);
        cardInfoButtons.sizeDelta = new Vector2(0f, rows * buttonHeight + (rows - 1) * gap);
        if (energy != null)
            cardInfoButtons.anchoredPosition =
                (Vector2)cardInfoButtons.parent.InverseTransformPoint(energy.position) -
                ((RectTransform)cardInfoButtons.parent).rect.center;
        for (int i = 0; i < detailButtons.Count; i++)
        {
            int row = i / perRow;
            int column = i % perRow;
            int rowCount = Mathf.Min(perRow, detailButtons.Count - row * perRow);
            RectTransform rect = (RectTransform)detailButtons[i].transform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.sizeDelta = new Vector2(width, buttonHeight);
            rect.anchoredPosition = new Vector2((column - (rowCount - 1) * .5f) * spacing,
                ((rows - 1) * .5f - row) * (buttonHeight + gap));
        }
        cardActionHint.text = guidance;
        cardActionHint.transform.parent.gameObject.SetActive(!string.IsNullOrEmpty(guidance));
    }

    private bool ShowFullCardPreview(CardInstance card)
    {
        if (card.Definition.CardId == DuelBoardState.HiddenCardId || board.IsPresenting ||
            fullCardPreview != null)
            return false;

        Transform overlay = detailPanel.transform.parent;
        RectTransform root = CreateRuntimeArea(overlay, "FullCardPreview", Vector2.zero, Vector2.one,
            new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
        fullCardPreview = root.gameObject;
        RectTransform backdrop = CreateRuntimeArea(root, "DismissPreview", Vector2.zero, Vector2.one,
            new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
        Image shade = backdrop.gameObject.AddComponent<Image>();
        shade.color = new Color32(0, 8, 17, 205);
        Button dismiss = backdrop.gameObject.AddComponent<Button>();
        dismiss.targetGraphic = shade;
        dismiss.transition = Selectable.Transition.None;
        dismiss.onClick.AddListener(CloseFullCardPreview);

        Rect overlayRect = ((RectTransform)overlay).rect;
        float scale = Mathf.Min(overlayRect.width * .90f / 250f, overlayRect.height * .90f / 350f);
        RectTransform cardFrame = CreateRuntimeArea(root, "PreviewCard", new Vector2(.5f, .5f),
            new Vector2(.5f, .5f), new Vector2(.5f, .5f),
            new Vector2(250f, 350f) * scale, Vector2.zero);
        cardFrame.gameObject.AddComponent<Image>().color = Color.clear;
        CreateCardPreview(card, cardFrame, Vector2.zero, scale);
        return true;
    }

    private void CloseFullCardPreview()
    {
        if (fullCardPreview == null) return;
        fullCardPreview.SetActive(false);
        Destroy(fullCardPreview);
        fullCardPreview = null;
    }

    private void CreateResponseCardChoice(
        CardInstance card,
        List<GameAction> actions,
        int index,
        int count)
    {
        GameObject choiceObject = new GameObject(
            "ResponseChoice_" + card.InstanceId,
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button));
        choiceObject.layer = detailCardArea.gameObject.layer;
        RectTransform choice = choiceObject.GetComponent<RectTransform>();
        choice.SetParent(detailCardArea, false);
        choice.anchorMin = new Vector2((float)index / count, 0f);
        choice.anchorMax = new Vector2((float)(index + 1) / count, 1f);
        choice.offsetMin = new Vector2(12f, 10f);
        choice.offsetMax = new Vector2(-12f, -10f);

        Image background = choiceObject.GetComponent<Image>();
        background.color = new Color32(9, 38, 65, 235);
        Button button = choiceObject.GetComponent<Button>();
        button.targetGraphic = background;
        button.onClick.AddListener(() =>
            ShowResponseCardInformation(card, actions));

        CreateCardPreview(card, choice, new Vector2(0f, 22f), 0.68f);
        TMP_Text label = CreatePanelLabel(
            choice,
            "CardName",
            card.Definition.CardName,
            24f);
        RectTransform labelRect = label.rectTransform;
        labelRect.anchorMin = new Vector2(0f, 0f);
        labelRect.anchorMax = new Vector2(1f, 0f);
        labelRect.pivot = new Vector2(0.5f, 0f);
        labelRect.anchoredPosition = new Vector2(0f, 4f);
        labelRect.sizeDelta = new Vector2(-10f, 42f);
        detailCards.Add(choiceObject);
    }

    private void ShowResponseCardInformation(
        CardInstance card,
        List<GameAction> actions)
    {
        selectedCard = card;
        ClearDetailRuntime();
        CreateCardInformation(card);

        List<GameAction> responseActions = actions;
        Button activateButton = AddPanelButton(
            detailButtonArea,
            detailButtons,
            "ACTIVATE EFFECT",
            () => BeginActivation(responseActions));
        SetButtonColor(
            activateButton,
            new Color32(19, 85, 151, 250));
        FitCardInformation();
    }

    private void CreateCardPreview(
        CardInstance card,
        RectTransform parent,
        Vector2 position,
        float scale,
        bool reveal = true)
    {
        GameObject preview;
        if (cardObjects.TryGetValue(
                card.InstanceId,
                out GameObject sourceCard))
        {
            preview = Instantiate(sourceCard, parent);
        }
        else
        {
            preview = board.CreateRuntimeCardPreview(card, parent);
        }
        if (preview == null)
            return;
        preview.name = "InformationPreview_" + card.InstanceId;
        Button previewButton = preview.GetComponent<Button>();
        if (previewButton != null)
        {
            previewButton.onClick.RemoveAllListeners();
            previewButton.enabled = false;
        }
        CardView view = preview.GetComponent<CardView>();
        if (view != null)
            view.SetFaceDown(!reveal);
        foreach (Graphic graphic in preview.GetComponentsInChildren<Graphic>(true))
            graphic.raycastTarget = false;

        RectTransform previewRect = preview.GetComponent<RectTransform>();
        previewRect.anchorMin = previewRect.anchorMax =
            previewRect.pivot = new Vector2(0.5f, 0.5f);
        previewRect.anchoredPosition = position;
        previewRect.sizeDelta = new Vector2(250f, 350f);
        previewRect.localScale = Vector3.one * scale;
        previewRect.localRotation = Quaternion.identity;
    }

    private List<CardInstance> CollectTargets(IReadOnlyList<GameAction> actions)
    {
        var seen = new HashSet<long>();
        var cards = new List<CardInstance>();
        foreach (GameAction action in actions)
        {
            foreach (long id in action.TargetInstanceIds)
            {
                if (id == 0 || !seen.Add(id)) continue;
                CardInstance card = state.FindCard(id);
                if (card != null) cards.Add(card);
            }
        }
        return cards;
    }

    private void ShowCardList(IReadOnlyList<CardInstance> cards, string heading, bool selectsTargets,
        string exitLabel, UnityEngine.Events.UnityAction exit)
    {
        Transform overlay = detailPanel.transform.parent;
        detailPanel.SetActive(false);
        cardListPanel = CreateRuntimeArea(overlay, "CardListTray", new Vector2(.02f, 0f),
            new Vector2(.98f, CardListTop), new Vector2(.5f, 0f), Vector2.zero, Vector2.zero);
        detailCards.Add(cardListPanel.gameObject);
        cardListPanel.SetAsLastSibling();
        Image surface = cardListPanel.gameObject.AddComponent<Image>();
        AppShellSkin.StyleDuelSurface(surface);
        surface.color = new Color32(9, 24, 43, 248);

        cardListHeading = heading;
        cardListTitle = CreatePanelLabel(cardListPanel, "ListTitle", heading, 37f);
        RectTransform title = cardListTitle.rectTransform;
        title.anchorMin = new Vector2(0f, 1f);
        title.anchorMax = Vector2.one;
        title.offsetMin = new Vector2(24f, -96f);
        title.offsetMax = new Vector2(-24f, -8f);
        cardListTitle.font = TMP_Settings.defaultFontAsset ?? panelFont;
        cardListTitle.fontStyle = FontStyles.Bold;
        cardListTitle.fontSizeMin = 28f;
        cardListTitle.overflowMode = TextOverflowModes.Ellipsis;
        cardListTitle.richText = false;

        RectTransform viewport = CreateRuntimeArea(cardListPanel, "Viewport", Vector2.zero,
            Vector2.one, new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
        viewport.offsetMin = new Vector2(12f, 108f);
        viewport.offsetMax = new Vector2(-12f, -104f);
        viewport.gameObject.AddComponent<Image>().color = new Color32(5, 15, 30, 115);
        viewport.gameObject.AddComponent<RectMask2D>();
        ScrollRect scroll = viewport.gameObject.AddComponent<ScrollRect>();
        RectTransform content = CreateRuntimeArea(viewport, "Cards", new Vector2(0f, 1f),
            Vector2.one, new Vector2(.5f, 1f), Vector2.zero, Vector2.zero);
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 38f;

        const int columns = 5;
        const float spacing = 18f;
        float width = Mathf.Max(1f, (viewport.rect.width - spacing * (columns + 1)) / columns);
        float height = (width - 10f) * 1.4f + 10f;
        GridLayoutGroup grid = content.gameObject.AddComponent<GridLayoutGroup>();
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = columns;
        grid.startAxis = GridLayoutGroup.Axis.Horizontal;
        grid.childAlignment = TextAnchor.UpperLeft;
        grid.cellSize = new Vector2(width, height);
        grid.spacing = Vector2.one * spacing;
        grid.padding = new RectOffset(18, 18, 14, 14);
        int rows = (cards.Count + columns - 1) / columns;
        content.sizeDelta = new Vector2(0f, grid.padding.vertical + rows * height + Mathf.Max(0, rows - 1) * spacing);
        foreach (CardInstance card in cards)
            AddCardListTile(content, card, (width - 10f) / 250f, selectsTargets);

        if (cards.Count == 0)
        {
            TMP_Text empty = CreatePanelLabel(viewport, "Empty", "No cards to display.", 35f);
            empty.rectTransform.anchorMin = Vector2.zero;
            empty.rectTransform.anchorMax = Vector2.one;
            empty.rectTransform.offsetMin = empty.rectTransform.offsetMax = Vector2.zero;
        }

        RectTransform footer = CreateRuntimeArea(cardListPanel, "ListActions", Vector2.zero,
            new Vector2(1f, 0f), new Vector2(.5f, 0f), new Vector2(-38f, 90f), new Vector2(0f, 10f));
        if (selectsTargets)
        {
            targetConfirmButton = AddPanelButton(footer, detailButtons, "OK", ConfirmTargetActivation);
            SetButtonColor(targetConfirmButton, new Color32(23, 117, 153, 255));
        }
        AddPanelButton(footer, detailButtons, exitLabel, exit);
        foreach (GameObject button in detailButtons)
        {
            TMP_Text label = button.GetComponentInChildren<TMP_Text>();
            label.font = cardListTitle.font;
            label.fontStyle = FontStyles.Bold;
            label.fontSizeMax = 38f;
        }
        LayoutPanelButtons(detailButtons);
        if (selectsTargets) UpdateTargetSelectionVisuals();
    }

    private void AddCardListTile(RectTransform content, CardInstance card, float scale, bool selectsTargets)
    {
        RectTransform tile = CreateRuntimeArea(content, "ListCard_" + card.InstanceId, Vector2.zero,
            Vector2.zero, new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
        Image border = tile.gameObject.AddComponent<Image>();
        border.color = CardListIdleBorder;
        Button button = tile.gameObject.AddComponent<Button>();
        button.targetGraphic = border;
        button.transition = Selectable.Transition.None;
        bool visible = card.Definition.CardId != DuelBoardState.HiddenCardId &&
            (card.Zone == CardZone.Graveyard || !card.IsFaceDown || card.OwnerPlayerIndex == board.ViewingPlayerIndex);
        CreateCardPreview(card, tile, Vector2.zero, scale, visible);
        if (visible) BindCardHold(tile.gameObject, card);
        if (selectsTargets)
        {
            targetHighlights[card.InstanceId] = border;
            if (GetRequiredTargetCount() > 1)
            {
                RectTransform badge = CreateRuntimeArea(tile, "SelectionOrder", new Vector2(1f, 0f),
                    new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(48f, 47f), new Vector2(-5f, 5f));
                Image badgeSurface = badge.gameObject.AddComponent<Image>();
                badgeSurface.color = CardListSelectedBorder;
                badgeSurface.raycastTarget = false;
                TMP_Text number = CreatePanelLabel(badge, "Number", "", 32f);
                number.font = cardListTitle.font;
                number.fontStyle = FontStyles.Bold;
                number.color = new Color32(14, 26, 44, 255);
                number.rectTransform.anchorMin = Vector2.zero;
                number.rectTransform.anchorMax = Vector2.one;
                number.rectTransform.offsetMin = number.rectTransform.offsetMax = Vector2.zero;
                targetSelectionLabels[card.InstanceId] = number;
                badge.gameObject.SetActive(false);
            }
        }
        button.onClick.AddListener(AppGameAudio.WithClick(() =>
        {
            if (visible)
            {
                CreateCardInformation(card, listPreview: true);
                FitCardInformation(listPreview: true);
            }
            else if (cardInfoPanel != null)
            {
                cardInfoPanel.gameObject.SetActive(false);
            }
            if (selectsTargets) ToggleListTarget(card.InstanceId);
        }));
    }

    private void ToggleListTarget(long instanceId)
    {
        int index = selectedTargetInstanceIds.IndexOf(instanceId);
        if (index >= 0)
            selectedTargetInstanceIds.RemoveRange(index, selectedTargetInstanceIds.Count - index);
        else if (GetRequiredTargetCount() == 1)
        {
            selectedTargetInstanceIds.Clear();
            selectedTargetInstanceIds.Add(instanceId);
        }
        else if (pendingTargetActions.Exists(action => CanExtendTargetSelection(action, instanceId)))
        {
            selectedTargetInstanceIds.Add(instanceId);
        }
        UpdateTargetSelectionVisuals();
    }

    private bool CanExtendTargetSelection(GameAction action, long nextId)
    {
        int count = selectedTargetInstanceIds.Count;
        if (count >= action.TargetInstanceIds.Count || action.TargetInstanceIds[count] != nextId) return false;
        for (int i = 0; i < count; i++)
            if (action.TargetInstanceIds[i] != selectedTargetInstanceIds[i]) return false;
        return true;
    }

    private void InitializeDetailPanel()
    {
        Transform panel = transform.Find(
            "SafeAreaRoot/OverlayLayer/CardDetailPanel");
        if (panel == null)
        {
            Debug.LogError("CardDetailPanel is missing from OverlayLayer.", this);
            return;
        }

        detailPanel = panel.gameObject;
        Image background = detailPanel.GetComponent<Image>();
        if (background != null)
        {
            background.raycastTarget = true;
            background.color = new Color32(8, 28, 47, 246);
            Outline outline = detailPanel.GetComponent<Outline>();
            if (outline == null)
                outline = detailPanel.AddComponent<Outline>();
            outline.effectColor = new Color32(53, 211, 235, 230);
            outline.effectDistance = new Vector2(3f, -3f);
        }

        Transform placeholder = panel.Find("PlaceholderText");
        detailText = placeholder != null
            ? placeholder.GetComponent<TMP_Text>()
            : null;
        if (detailText == null)
        {
            Debug.LogError("CardDetailPanel/PlaceholderText is missing.", this);
            return;
        }

        RectTransform textRect = detailText.rectTransform;
        textRect.anchorMin = new Vector2(0f, 1f);
        textRect.anchorMax = new Vector2(1f, 1f);
        textRect.pivot = new Vector2(0.5f, 1f);
        textRect.anchoredPosition = new Vector2(0f, -55f);
        textRect.sizeDelta = new Vector2(-90f, 260f);
        detailText.fontSize = 34f;
        detailText.alignment = TextAlignmentOptions.Center;
        AppShellSkin.GrowDuelLabel(detailText);

        detailCardArea = CreateRuntimeArea(
            panel,
            "RuntimeTributeCards",
            new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f),
            new Vector2(0.5f, 0.5f),
            new Vector2(780f, 440f),
            new Vector2(0f, 30f));
        detailButtonArea = CreateRuntimeArea(
            panel,
            "RuntimeDetailButtons",
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(0.5f, 0f),
            new Vector2(-80f, 140f),
            new Vector2(0f, 70f));
        regularDetailButtons = detailButtonArea;
        detailPanel.SetActive(false);
    }

    private void InitializeEnergyPanel()
    {
        Transform panel = transform.Find(
            "SafeAreaRoot/OverlayLayer/EnergyAllocationPopup");
        if (panel == null)
        {
            Debug.LogError(
                "EnergyAllocationPopup is missing from OverlayLayer.",
                this);
            return;
        }

        energyPanel = panel.gameObject;
        Image background = energyPanel.GetComponent<Image>();
        if (background != null)
            background.raycastTarget = true;

        Transform placeholder = panel.Find("PlaceholderText");
        energyText = placeholder != null
            ? placeholder.GetComponent<TMP_Text>()
            : null;
        if (energyText == null)
        {
            Debug.LogError(
                "EnergyAllocationPopup/PlaceholderText is missing.",
                this);
            return;
        }

        RectTransform textRect = energyText.rectTransform;
        textRect.anchorMin = new Vector2(0f, 1f);
        textRect.anchorMax = new Vector2(1f, 1f);
        textRect.pivot = new Vector2(0.5f, 1f);
        textRect.anchoredPosition = new Vector2(0f, -36f);
        textRect.sizeDelta = new Vector2(-60f, 145f);
        energyText.fontSize = 30f;
        energyText.alignment = TextAlignmentOptions.Center;
        AppShellSkin.GrowDuelLabel(energyText);
        AppShellSkin.StyleDuelSurface(background);

        energyAmountButtonArea = CreateRuntimeArea(
            panel,
            "RuntimeEnergyAmountButtons",
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(0.5f, 0f),
            new Vector2(-50f, 150f),
            new Vector2(0f, 112f));
        energyFooterButtonArea = CreateRuntimeArea(
            panel,
            "RuntimeEnergyFooterButtons",
            new Vector2(0f, 0f),
            new Vector2(1f, 0f),
            new Vector2(0.5f, 0f),
            new Vector2(-50f, 72f),
            new Vector2(0f, 24f));
        energyPanel.SetActive(false);
    }

    private Image CreateTributeCard(CardInstance monster, int zoneIndex)
    {
        GameObject slotObject = new GameObject(
            "TributeZone_" + zoneIndex,
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button));
        slotObject.layer = detailCardArea.gameObject.layer;
        RectTransform slot = slotObject.GetComponent<RectTransform>();
        slot.SetParent(detailCardArea, false);
        slot.anchorMin = new Vector2(zoneIndex / 3f, 0f);
        slot.anchorMax = new Vector2((zoneIndex + 1) / 3f, 1f);
        slot.offsetMin = new Vector2(14f, 10f);
        slot.offsetMax = new Vector2(-14f, -10f);

        Image background = slotObject.GetComponent<Image>();
        background.color = new Color32(22, 77, 139, 235);
        Button button = slotObject.GetComponent<Button>();
        button.targetGraphic = background;
        long instanceId = monster.InstanceId;
        button.onClick.AddListener(AppGameAudio.WithClick(() => ToggleTribute(instanceId)));

        if (cardObjects.TryGetValue(instanceId, out GameObject sourceCard))
        {
            GameObject preview = Instantiate(sourceCard, slot);
            preview.name = "Preview_" + instanceId;
            Button previewButton = preview.GetComponent<Button>();
            if (previewButton != null)
            {
                previewButton.onClick.RemoveAllListeners();
                previewButton.enabled = false;
            }
            foreach (Graphic graphic in
                     preview.GetComponentsInChildren<Graphic>(true))
            {
                graphic.raycastTarget = false;
            }

            RectTransform previewRect = preview.GetComponent<RectTransform>();
            previewRect.anchorMin = previewRect.anchorMax =
                previewRect.pivot = new Vector2(0.5f, 0.5f);
            previewRect.anchoredPosition = new Vector2(0f, 10f);
            previewRect.sizeDelta = new Vector2(250f, 350f);
            previewRect.localScale = Vector3.one * 0.62f;
            previewRect.localRotation = Quaternion.identity;
        }

        TMP_Text zoneLabel = CreatePanelLabel(
            slot,
            "ZoneLabel",
            "Your " + GetZonePositionName(zoneIndex),
            24f);
        RectTransform labelRect = zoneLabel.rectTransform;
        labelRect.anchorMin = new Vector2(0f, 0f);
        labelRect.anchorMax = new Vector2(1f, 0f);
        labelRect.pivot = new Vector2(0.5f, 0f);
        labelRect.anchoredPosition = new Vector2(0f, 4f);
        labelRect.sizeDelta = new Vector2(-10f, 42f);

        detailCards.Add(slotObject);
        return background;
    }

    private Image CreateTargetCard(
        CardInstance target,
        int index,
        int count)
    {
        GameObject slotObject = new GameObject(
            "TargetChoice_" + target.InstanceId,
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button));
        slotObject.layer = detailCardArea.gameObject.layer;
        RectTransform slot = slotObject.GetComponent<RectTransform>();
        slot.SetParent(detailCardArea, false);
        slot.anchorMin = new Vector2((float)index / count, 0f);
        slot.anchorMax = new Vector2((float)(index + 1) / count, 1f);
        slot.offsetMin = new Vector2(12f, 10f);
        slot.offsetMax = new Vector2(-12f, -10f);

        Image background = slotObject.GetComponent<Image>();
        background.color = new Color32(22, 77, 139, 235);
        Button button = slotObject.GetComponent<Button>();
        button.targetGraphic = background;
        long instanceId = target.InstanceId;
        button.onClick.AddListener(AppGameAudio.WithClick(() => ToggleTarget(instanceId)));

        CreateCardPreview(target, slot, new Vector2(0f, 22f), 0.68f);

        string ownerLabel = target.OwnerPlayerIndex ==
            board.ViewingPlayerIndex
            ? "Your"
            : "Opponent";
        TMP_Text label = CreatePanelLabel(
            slot,
            "TargetLabel",
            ownerLabel + " " + GetZonePositionName(GetScreenZoneIndex(target)),
            24f);
        RectTransform labelRect = label.rectTransform;
        labelRect.anchorMin = new Vector2(0f, 0f);
        labelRect.anchorMax = new Vector2(1f, 0f);
        labelRect.pivot = new Vector2(0.5f, 0f);
        labelRect.anchoredPosition = new Vector2(0f, 4f);
        labelRect.sizeDelta = new Vector2(-10f, 42f);
        targetSelectionLabels[target.InstanceId] = label;
        targetSelectionBaseLabels[target.InstanceId] = label.text;

        detailCards.Add(slotObject);
        return background;
    }

    private static string GetZonePositionName(int screenZoneIndex)
    {
        switch (screenZoneIndex)
        {
            case 0:
                return "Left";
            case 1:
                return "Middle";
            case 2:
                return "Right";
            default:
                return "Zone";
        }
    }

    private Button AddPanelButton(
        RectTransform parent,
        List<GameObject> collection,
        string label,
        UnityEngine.Events.UnityAction action)
    {
        GameObject buttonObject = CreateButtonObject(parent, label, action);
        collection.Add(buttonObject);
        return buttonObject.GetComponent<Button>();
    }

    private static void SetButtonColor(Button button, Color color)
    {
        if (button == null)
            return;
        Image image = button.GetComponent<Image>();
        if (image != null)
            image.color = color;
    }

    private GameObject CreateButtonObject(
        RectTransform parent,
        string label,
        UnityEngine.Events.UnityAction action)
    {
        GameObject buttonObject = new GameObject(
            "Action_" + label.Replace(" ", string.Empty),
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button));
        buttonObject.layer = parent.gameObject.layer;
        RectTransform rect = buttonObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);

        Image image = buttonObject.GetComponent<Image>();
        image.color = new Color32(22, 77, 139, 245);
        Button button = buttonObject.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(AppGameAudio.WithClick(action));

        bool energyStrip = parent == cardInfoButtons;
        TMP_Text text = CreatePanelLabel(rect, "Label", label, energyStrip ? 29f : 24f);
        RectTransform textRect = text.rectTransform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        Vector2 padding = energyStrip ? new Vector2(12f, 8f) : new Vector2(6f, 5f);
        textRect.offsetMin = padding;
        textRect.offsetMax = -padding;
        if (energyStrip)
        {
            text.font = cardInfoTitle.font;
            text.fontStyle = FontStyles.Bold;
            text.fontSizeMin = 26f;
            text.fontSizeMax = 34f;
            text.overflowMode = TextOverflowModes.Ellipsis;
        }
        AppShellSkin.StyleDuelButton(button);
        return buttonObject;
    }

    private TMP_Text CreatePanelLabel(
        RectTransform parent,
        string name,
        string value,
        float fontSize)
    {
        GameObject labelObject = new GameObject(
            name,
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(TextMeshProUGUI));
        labelObject.layer = parent.gameObject.layer;
        RectTransform rect = labelObject.GetComponent<RectTransform>();
        rect.SetParent(parent, false);

        TextMeshProUGUI text = labelObject.GetComponent<TextMeshProUGUI>();
        text.text = value;
        text.font = panelFont;
        text.fontSize = fontSize;
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.Center;
        text.enableWordWrapping = true;
        text.raycastTarget = false;
        AppShellSkin.GrowDuelLabel(text);
        return text;
    }

    private static RectTransform CreateRuntimeArea(
        Transform parent,
        string name,
        Vector2 anchorMin,
        Vector2 anchorMax,
        Vector2 pivot,
        Vector2 size,
        Vector2 position)
    {
        GameObject area = new GameObject(name, typeof(RectTransform));
        area.layer = parent.gameObject.layer;
        RectTransform rect = area.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
        return rect;
    }

    private static void LayoutPanelButtons(List<GameObject> panelButtons)
    {
        int count = panelButtons.Count;
        if (count == 0)
            return;

        int columns = Math.Min(3, count);
        int rows = (count + columns - 1) / columns;
        for (int index = 0; index < count; index++)
        {
            int column = index % columns;
            int row = index / columns;
            RectTransform rect =
                panelButtons[index].GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(
                (float)column / columns,
                1f - (float)(row + 1) / rows);
            rect.anchorMax = new Vector2(
                (float)(column + 1) / columns,
                1f - (float)row / rows);
            rect.offsetMin = new Vector2(5f, 5f);
            rect.offsetMax = new Vector2(-5f, -5f);
        }
    }

    private void ClearDetailRuntime()
    {
        cardListPanel = null;
        cardListTitle = null;
        cardListHeading = null;
        if (cardInfoPanel != null) cardInfoPanel.gameObject.SetActive(false);
        if (cardInfoButtons != null) cardInfoButtons.gameObject.SetActive(false);
        detailButtonArea = regularDetailButtons;
        ClearRuntimeObjects(detailCards);
        ClearRuntimeObjects(detailButtons);
        tributeHighlights.Clear();
        targetHighlights.Clear();
        targetSelectionLabels.Clear();
        targetSelectionBaseLabels.Clear();
        pendingTargetActions.Clear();
        selectedTargetInstanceIds.Clear();
        tributeConfirmButton = null;
        targetConfirmButton = null;
    }

    private static void ClearRuntimeObjects(List<GameObject> objects)
    {
        foreach (GameObject item in objects)
        {
            if (item != null)
            {
                item.SetActive(false);
                Destroy(item);
            }
        }
        objects.Clear();
    }

    private void CloseDetailPanel()
    {
        ClearDetailRuntime();
        if (detailPanel != null)
            detailPanel.SetActive(false);
    }

    private void CloseEnergyPanel()
    {
        ClearEnergyRuntime();
        if (energyPanel != null)
            energyPanel.SetActive(false);
    }

    private void ClearEnergyRuntime()
    {
        ClearRuntimeObjects(energyAmountButtons);
        ClearRuntimeObjects(energyFooterButtons);
        energyAmountButtonViews.Clear();
        selectedEnergyAction = null;
        energyConfirmButton = null;
    }

    private void CloseSelection()
    {
        bool returnToResponse = state != null && state.HasOpenResponseWindow;
        ClearSelectionWindows();
        if (returnToResponse)
            ShowResponsePrompt();
    }

    private void ClearSelectionWindows()
    {
        CloseFullCardPreview();
        selectedTributes.Clear();
        CloseDetailPanel();
        CloseEnergyPanel();
        selectedCard = null;
    }
}

internal sealed class DuelCardHoldGesture : MonoBehaviour,
    IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
{
    private const float HoldSeconds = .3f;

    internal Func<bool> ShowPreview;
    private PointerEventData pressed;
    private float pressedAt;
    private bool tracking, held;

    public void OnPointerDown(PointerEventData data)
    {
        if (data.button != PointerEventData.InputButton.Left || pressed != null) return;
        pressed = data;
        pressedAt = Time.unscaledTime;
        tracking = true;
        held = false;
    }

    public void OnPointerUp(PointerEventData data)
    {
        if (pressed != data) return;
        Update();
        if (held) data.eligibleForClick = false;
        pressed = null;
        tracking = false;
    }

    public void OnPointerExit(PointerEventData data)
    {
        if (pressed == data) tracking = false;
    }

    private void Update()
    {
        if (!tracking || pressed == null) return;
        int threshold = EventSystem.current != null ? EventSystem.current.pixelDragThreshold : 10;
        if (pressed.dragging || (pressed.position - pressed.pressPosition).sqrMagnitude > threshold * threshold)
        {
            tracking = false;
            return;
        }
        if (Time.unscaledTime - pressedAt < HoldSeconds) return;
        tracking = false;
        held = ShowPreview?.Invoke() == true;
        if (held) pressed.eligibleForClick = false;
    }

    private void OnDisable()
    {
        pressed = null;
        tracking = false;
        held = false;
    }
}
