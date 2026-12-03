using TMPro;
using UnityEngine;
using UnityEngine.UI;
using System.Linq;
using System.Collections.Generic;

public class DuelHudPrototypeController : MonoBehaviour
{
    private enum PendingConfirmation
    {
        None,
        EnterBattle,
        EndTurn,
        Surrender
    }

    [Header("Phase Menu")]
    [SerializeField] private Button phaseMenuButton;
    [SerializeField] private GameObject phaseChoices;
    [SerializeField] private Button battlePhaseButton;
    [SerializeField] private Button endPhaseButton;

    [Header("Settings Overlay")]
    [SerializeField] private Button settingsButton;
    [SerializeField] private Button closeSettingsButton;
    [SerializeField] private GameObject settingsOverlay;
    [SerializeField] private Button duelLogTabButton;
    [SerializeField] private Button deckInfoTabButton;
    [SerializeField] private Button duelSettingsTabButton;
    [SerializeField] private GameObject duelLogContent;
    [SerializeField] private GameObject deckInfoContent;
    [SerializeField] private GameObject duelSettingsContent;
    [SerializeField] private Button surrenderButton;

    [Header("Confirmation Overlay")]
    [SerializeField] private GameObject confirmationPopup;
    [SerializeField] private TMP_Text confirmationMessageText;
    [SerializeField] private Button confirmationAcceptButton;
    [SerializeField] private Button confirmationCancelButton;

    private PendingConfirmation pendingConfirmation;
    private DuelEasyBotController easyBotController;
    private Button easyBotToggleButton;
    private TMP_Text easyBotToggleText;
    private Button autoPlayButton;
    private TMP_Text autoPlayText;
    private Canvas autoPlayCanvas;
    private PvpDuelCoordinator multiplayer;
    private Slider masterVolume, musicVolume, effectsVolume;

    private void Awake()
    {
        BindButtons();
        StyleHud();
        SetPhaseChoicesVisible(false);
        SetSettingsVisible(false);
        SetConfirmationVisible(false);
        ShowDuelLogTab();
    }

    public void Configure(
        Button newPhaseMenuButton,
        GameObject newPhaseChoices,
        Button newBattlePhaseButton,
        Button newEndPhaseButton,
        Button newSettingsButton,
        Button newCloseSettingsButton,
        GameObject newSettingsOverlay,
        Button newDuelLogTabButton,
        Button newDeckInfoTabButton,
        Button newDuelSettingsTabButton,
        GameObject newDuelLogContent,
        GameObject newDeckInfoContent,
        GameObject newDuelSettingsContent,
        Button newSurrenderButton,
        GameObject newConfirmationPopup,
        TMP_Text newConfirmationMessageText,
        Button newConfirmationAcceptButton,
        Button newConfirmationCancelButton)
    {
        phaseMenuButton = newPhaseMenuButton;
        phaseChoices = newPhaseChoices;
        battlePhaseButton = newBattlePhaseButton;
        endPhaseButton = newEndPhaseButton;
        settingsButton = newSettingsButton;
        closeSettingsButton = newCloseSettingsButton;
        settingsOverlay = newSettingsOverlay;
        duelLogTabButton = newDuelLogTabButton;
        deckInfoTabButton = newDeckInfoTabButton;
        duelSettingsTabButton = newDuelSettingsTabButton;
        duelLogContent = newDuelLogContent;
        deckInfoContent = newDeckInfoContent;
        duelSettingsContent = newDuelSettingsContent;
        surrenderButton = newSurrenderButton;
        confirmationPopup = newConfirmationPopup;
        confirmationMessageText = newConfirmationMessageText;
        confirmationAcceptButton = newConfirmationAcceptButton;
        confirmationCancelButton = newConfirmationCancelButton;
    }

    public void ConfigureEasyBot(DuelEasyBotController controller)
    {
        easyBotController = controller;
        if (easyBotToggleButton == null)
            CreateEasyBotToggle();
        if (autoPlayButton == null)
            CreateAutoPlayToggle();
        RefreshEasyBotToggle();
        RefreshAutoPlayToggle();
    }

    internal void ConfigureNetwork(PvpDuelCoordinator coordinator)
    {
        multiplayer = coordinator;
        if (easyBotToggleButton != null) easyBotToggleButton.gameObject.SetActive(false);
        if (autoPlayButton == null)
            CreateAutoPlayToggle();
        autoPlayButton.onClick.RemoveAllListeners();
        autoPlayButton.enabled = false;
        autoPlayButton.gameObject.name = "PvpTurnTimer";
        autoPlayText.text = "02:00";
        DuelLogView log = duelLogContent.GetComponent<DuelLogView>() ?? duelLogContent.AddComponent<DuelLogView>();
        log.InitializeNetwork(() => coordinator.Journal, () => coordinator.View?.logSequence ?? 0);
    }

    private void StyleHud()
    {
        AppShellSkin.StyleDuelButton(phaseMenuButton, primary: true);
        AppShellSkin.StyleDuelButton(battlePhaseButton, primary: true);
        AppShellSkin.StyleDuelButton(endPhaseButton);
        AppShellSkin.StyleDuelButton(settingsButton);
        AppShellSkin.StyleDuelButton(closeSettingsButton);
        AppShellSkin.StyleDuelButton(duelLogTabButton);
        AppShellSkin.StyleDuelButton(deckInfoTabButton);
        AppShellSkin.StyleDuelButton(duelSettingsTabButton);
        AppShellSkin.StyleDuelButton(confirmationAcceptButton, primary: true);
        AppShellSkin.StyleDuelButton(confirmationCancelButton);
        SetButtonLabel(battlePhaseButton, "ENTER BATTLE");
        SetButtonLabel(endPhaseButton, "END TURN");
        SetButtonLabel(deckInfoTabButton, "MY DECK");
        SetButtonLabel(duelSettingsTabButton, "AUDIO");
        AppShellSkin.StyleDuelSurface(deckInfoContent?.transform.parent.GetComponent<Image>());
        AppShellSkin.StyleDuelSurface(confirmationPopup?.GetComponent<Image>());

        Transform hud = transform.parent;
        foreach (TMP_Text label in hud.GetComponentsInChildren<TMP_Text>(true))
            if (label.name != "PhaseText" && label.name != "TurnText") AppShellSkin.GrowDuelLabel(label);
        Transform turnPhase = hud.Find("TurnPhaseHUD");
        if (turnPhase != null) StyleTurnPhase(turnPhase);
        Transform board = hud.parent?.Find("BoardLayer");
        if (board != null)
            foreach (TMP_Text label in board.GetComponentsInChildren<TMP_Text>(true))
                if (label.name == "CountText")
                {
                    label.rectTransform.sizeDelta = new Vector2(96f, 65f);
                    label.fontSize = 51f;
                    label.fontSizeMax = 51f;
                    CardView.FitTextToBounds(label);
                    const float outlineWidth = .24f;
                    // Offset the inward half of the TMP outline so the digit keeps its full stroke.
                    label.fontMaterial.SetFloat(ShaderUtilities.ID_FaceDilate, outlineWidth);
                    label.outlineWidth = outlineWidth;
                    label.outlineColor = Color.white;
                    label.extraPadding = true;
                }
        if (settingsOverlay != null && !settingsOverlay.transform.IsChildOf(hud))
            foreach (TMP_Text label in settingsOverlay.GetComponentsInChildren<TMP_Text>(true))
                AppShellSkin.GrowDuelLabel(label);
        if (confirmationPopup != null && !confirmationPopup.transform.IsChildOf(hud))
            foreach (TMP_Text label in confirmationPopup.GetComponentsInChildren<TMP_Text>(true))
                AppShellSkin.GrowDuelLabel(label);
    }

    private void StyleTurnPhase(Transform turnPhase)
    {
        Image background = turnPhase.Find("Background")?.GetComponent<Image>();
        AppShellSkin.StyleDuelSurface(background);
        if (background != null) background.raycastTarget = false;

        TMP_Text turn = turnPhase.Find("TurnText")?.GetComponent<TMP_Text>();
        if (turn != null)
        {
            turn.rectTransform.anchorMin = new Vector2(0f, .54f);
            turn.fontStyle = FontStyles.Bold;
            turn.color = new Color32(238, 246, 255, 255);
            turn.enableAutoSizing = true;
            turn.fontSizeMin = 40f;
            turn.fontSizeMax = 43f;
        }

        TMP_Text phase = turnPhase.Find("PhaseText")?.GetComponent<TMP_Text>();
        if (phase != null)
        {
            phase.rectTransform.anchorMax = new Vector2(1f, .54f);
            TMP_FontAsset headingFont = settingsButton?.GetComponentInChildren<TMP_Text>(true)?.font;
            if (headingFont != null) phase.font = headingFont;
            phase.color = AppShellSkin.Accent;
            phase.fontStyle = FontStyles.Bold;
            phase.enableWordWrapping = false;
        }
    }

    private static void SetButtonLabel(Button button, string value)
    {
        TMP_Text label = button?.GetComponentInChildren<TMP_Text>(true);
        if (label != null) label.text = value;
    }

    internal void ConfigureMatchSettings(string deckName, IEnumerable<string> cards,
        LocalPlayerProfile profile, IReadOnlyDictionary<string, CardData> catalog)
    {
        AppShellSkin.StyleDuelButton(surrenderButton, destructive: true);
        if (deckInfoContent != null)
        {
            TMP_Text placeholder = deckInfoContent.GetComponentInChildren<TMP_Text>(true);
            string[] names = cards.ToArray();
            string entries = string.Join("\n", names.GroupBy(name => name).OrderBy(group => group.Key)
                .Select(group => group.Count() + "x   " + group.Key));
            RectTransform viewport = Place(deckInfoContent.transform, "DeckList", 20, 96, 20, 0);
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            viewport.gameObject.AddComponent<RectMask2D>();
            ScrollRect scroll = viewport.gameObject.AddComponent<ScrollRect>();
            TMP_Text list = SettingsLabel(viewport, "Cards", entries, placeholder?.font, 31);
            RectTransform listRect = list.rectTransform;
            listRect.anchorMin = new Vector2(0, 1);
            listRect.anchorMax = listRect.pivot = Vector2.one;
            listRect.sizeDelta = new Vector2(-10, 0);
            listRect.anchoredPosition = Vector2.zero;
            list.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = viewport;
            scroll.content = listRect;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            TMP_Text header = SettingsLabel(PlaceTop(deckInfoContent.transform, "Header", 20, 0, 76),
                "DeckTitle",
                deckName + "   " + names.Length + " cards", placeholder?.font, 34);
            Stretch(header.rectTransform);
            header.enableAutoSizing = true;
            header.fontSizeMin = 29;
            header.fontSizeMax = 34;
            header.overflowMode = TextOverflowModes.Ellipsis;
            if (placeholder != null) placeholder.gameObject.SetActive(false);
        }

        if (duelSettingsContent == null) return;
        Transform panel = duelSettingsContent.transform;
        TMP_Text original = panel.GetComponentsInChildren<TMP_Text>(true)
            .FirstOrDefault(item => item.GetComponentInParent<Button>() == null);
        TMP_FontAsset font = original?.font;
        if (original != null) original.gameObject.SetActive(false);
        masterVolume = VolumeSlider(panel, "Master volume", font, 18,
            value => AppAudioSettings.Apply(value, AppAudioSettings.MusicVolume, AppAudioSettings.EffectsVolume));
        musicVolume = VolumeSlider(panel, "Music", font, 156,
            value => AppAudioSettings.Apply(AudioListener.volume, value, AppAudioSettings.EffectsVolume));
        effectsVolume = VolumeSlider(panel, "Sound effects", font, 294,
            value => AppAudioSettings.Apply(AudioListener.volume, AppAudioSettings.MusicVolume, value));

        RectTransform okRect = PlaceTop(panel, "ApplyVolume", 285, 430, 78);
        Button ok = okRect.gameObject.AddComponent<Button>();
        ok.targetGraphic = okRect.gameObject.AddComponent<Image>();
        TMP_Text okLabel = SettingsLabel(okRect, "Label", "OK", font, 34);
        Stretch(okLabel.rectTransform);
        okLabel.alignment = TextAlignmentOptions.Center;
        AppShellSkin.StyleDuelButton(ok, primary: true);
        TMP_Text note = SettingsLabel(PlaceTop(panel, "SettingsNote", 26, 526, 105),
            "Label", "", font, 30);
        Stretch(note.rectTransform);
        string modeNote = multiplayer != null ? "120 seconds per turn\nLeaving the match counts as a loss" : "";
        note.text = modeNote;
        ok.onClick.AddListener(AppGameAudio.WithClick(() =>
        {
            var volumes = new PlayerAudioPreferences
            {
                masterVolume = masterVolume.value,
                musicVolume = musicVolume.value,
                effectsVolume = effectsVolume.value
            };
            if (profile != null)
            {
                PlayerAudioPreferences previous = profile.settings;
                profile.settings = volumes;
                if (!AppProfileServices.Profiles.Save(profile, catalog, out string error))
                {
                    profile.settings = previous;
                    note.text = "Could not save audio settings";
                    Debug.LogWarning(error, this);
                    return;
                }
            }
            AppAudioSettings.Apply(volumes);
            note.text = modeNote;
            CloseSettings();
        }));
    }

    private static Slider VolumeSlider(Transform parent, string title, TMP_FontAsset font, float top,
        UnityEngine.Events.UnityAction<float> preview)
    {
        RectTransform row = PlaceTop(parent, title, 26, top, 118);
        TMP_Text label = SettingsLabel(row, "Caption", title + "   0%", font, 32);
        Stretch(label.rectTransform);
        RectTransform track = Place(row, "Track", 0, 52, 0, 0);
        Image rail = track.gameObject.AddComponent<Image>();
        Slider slider = track.gameObject.AddComponent<Slider>();
        RectTransform lane = Place(track, "HandleArea", 30, 1, 30, 1);
        RectTransform handle = new GameObject("Handle", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
        handle.gameObject.layer = parent.gameObject.layer;
        handle.SetParent(lane, false);
        handle.sizeDelta = new Vector2(56, 0);
        slider.handleRect = handle;
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.onValueChanged.AddListener(value => label.text = title + "   " + Mathf.RoundToInt(100 * value) + "%");
        slider.onValueChanged.AddListener(preview);
        AppShellSkin.StyleSlider(slider);
        rail.raycastTarget = true;
        return slider;
    }

    private static TMP_Text SettingsLabel(Transform parent, string name, string value, TMP_FontAsset font, float size)
    {
        var label = new GameObject(name, typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
        label.gameObject.layer = parent.gameObject.layer;
        label.transform.SetParent(parent, false);
        label.font = font != null ? font : TMP_Settings.defaultFontAsset;
        label.text = value;
        label.fontSize = size;
        label.richText = false;
        label.raycastTarget = false;
        label.enableWordWrapping = true;
        label.alignment = TextAlignmentOptions.TopLeft;
        return label;
    }

    private static RectTransform Place(Transform parent, string name, float left, float top, float right, float bottom)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.gameObject.layer = parent.gameObject.layer;
        rect.SetParent(parent, false);
        Stretch(rect);
        rect.offsetMin = new Vector2(left, bottom);
        rect.offsetMax = new Vector2(-right, -top);
        return rect;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    private static RectTransform PlaceTop(Transform parent, string name, float inset, float top, float height)
    {
        RectTransform rect = Place(parent, name, 0, 0, 0, 0);
        rect.anchorMin = new Vector2(0, 1);
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(inset, -top - height);
        rect.offsetMax = new Vector2(-inset, -top);
        return rect;
    }

    internal void UpdateNetworkTimer()
    {
        PvpMatchView view = multiplayer?.View;
        if (view == null || !view.started) return;
        float remaining = multiplayer.RemainingSeconds;
        int seconds = Mathf.CeilToInt(remaining);
        bool own = view.timerActor == view.seat;
        autoPlayText.text = (own ? "YOU\n" : "OPP\n") + (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
        autoPlayText.color = remaining <= 15 ? new Color32(255, 100, 80, 255) :
            own ? new Color32(255, 224, 100, 255) : Color.white;
    }

    internal void NetworkEscape()
    {
        if (confirmationPopup.activeSelf) CancelConfirmation();
        else if (settingsOverlay.activeSelf) CloseSettings();
        else RequestSurrender();
    }

    internal void CloseNetworkMenus()
    {
        CancelConfirmation();
        SetPhaseChoicesVisible(false);
        SetSettingsVisible(false);
    }

    public void ConfigureDuelLog(DuelLogModel journal)
    {
        if (duelLogContent == null) return;
        DuelLogView view = duelLogContent.GetComponent<DuelLogView>();
        if (view == null) view = duelLogContent.AddComponent<DuelLogView>();
        view.Initialize(journal);
    }

    private void BindButtons()
    {
        AddListener(phaseMenuButton, TogglePhaseChoices);
        AddListener(battlePhaseButton, RequestBattlePhase);
        AddListener(endPhaseButton, RequestEndTurn);
        AddListener(settingsButton, OpenSettings);
        AddListener(closeSettingsButton, CloseSettings);
        AddListener(duelLogTabButton, ShowDuelLogTab);
        AddListener(deckInfoTabButton, ShowDeckInfoTab);
        AddListener(duelSettingsTabButton, ShowDuelSettingsTab);
        if (surrenderButton != null)
            surrenderButton.onClick.AddListener(RequestSurrender);
        AddListener(confirmationAcceptButton, AcceptPrototypeConfirmation);
        AddListener(confirmationCancelButton, CancelConfirmation);
    }

    private static void AddListener(Button button, UnityEngine.Events.UnityAction action)
    {
        if (button != null)
        {
            button.onClick.AddListener(AppGameAudio.WithClick(action));
        }
    }

    private void TogglePhaseChoices()
    {
        if (TryGetDuel(out _, out DuelBoardState state))
            RefreshPhaseControls(state);

        bool becomesVisible = phaseChoices != null && !phaseChoices.activeSelf;
        if (becomesVisible)
        {
            CloseCardWindows();
            SetSettingsVisible(false);
        }
        SetPhaseChoicesVisible(becomesVisible);
    }

    public void PrepareForCardSelection()
    {
        SetPhaseChoicesVisible(false);
        SetSettingsVisible(false);
    }

    internal void RefreshPhaseControls(DuelBoardState state)
    {
        DuelBoardReadOnlyDemo board =
            GetComponentInParent<DuelBoardReadOnlyDemo>();
        bool humanMayUsePhaseControls = board == null ||
            board.CanUseInput(state.InteractionPlayerIndex);
        GameAction enterBattle = FindLegalAction(
            state,
            GameActionType.AdvancePhase);
        GameAction enterEnd = FindLegalAction(
            state,
            GameActionType.EnterEndPhase);
        GameAction endTurn = FindLegalAction(
            state,
            GameActionType.EndTurn);
        bool canEnterBattle = enterBattle != null &&
            state.CurrentPhase == TurnPhase.Main;
        bool canEndTurn = enterEnd != null || endTurn != null;
        bool mayOpenPhaseMenu = humanMayUsePhaseControls &&
            (canEnterBattle || canEndTurn);

        if (phaseMenuButton != null)
            phaseMenuButton.interactable = mayOpenPhaseMenu;

        if (battlePhaseButton != null)
            battlePhaseButton.interactable =
                humanMayUsePhaseControls && canEnterBattle;

        if (endPhaseButton != null)
            endPhaseButton.interactable =
                humanMayUsePhaseControls && canEndTurn;

        if (!mayOpenPhaseMenu)
            SetPhaseChoicesVisible(false);

        if (autoPlayButton != null && multiplayer == null)
            autoPlayButton.interactable = !state.IsFinished;
        if (multiplayer == null) RefreshAutoPlayToggle();
    }

    private void RequestBattlePhase()
    {
        if (!TryGetDuel(out DuelBoardReadOnlyDemo board, out DuelBoardState state) ||
            !board.CanUseInput(state.InteractionPlayerIndex) ||
            FindLegalAction(state, GameActionType.AdvancePhase) == null)
            return;

        OpenConfirmation(
            PendingConfirmation.EnterBattle,
            "Enter Battle Phase?\nYou cannot return to Main Phase this turn.");
    }

    private void RequestEndTurn()
    {
        if (!TryGetDuel(out DuelBoardReadOnlyDemo board, out DuelBoardState state) ||
            !board.CanUseInput(state.InteractionPlayerIndex) ||
            (FindLegalAction(state, GameActionType.EnterEndPhase) == null &&
             FindLegalAction(state, GameActionType.EndTurn) == null))
            return;

        OpenConfirmation(
            PendingConfirmation.EndTurn,
            "End the current turn?");
    }

    private void RequestSurrender()
    {
        AppGameAudio.Play(AppGameAudio.Cue.Click, .5f);
        SetSettingsVisible(false);
        OpenConfirmation(
            PendingConfirmation.Surrender,
            "Surrender this duel?\nThis action will count as a loss.");
    }

    public void ConfigureAppExit(AppDuelFlow flow)
    {
        if (flow == null || surrenderButton == null) return;
        surrenderButton.onClick.RemoveListener(RequestSurrender);
        surrenderButton.onClick.AddListener(AppGameAudio.WithClick(() =>
        {
            SetSettingsVisible(false);
            flow.RequestExit();
        }));
        TMP_Text label = surrenderButton.GetComponentInChildren<TMP_Text>(true);
        if (label != null) label.text = "RETURN HOME";
    }

    private void OpenSettings()
    {
        CloseCardWindows();
        SetPhaseChoicesVisible(false);
        SetSettingsVisible(true);
        ShowDuelLogTab();
    }

    private void CloseSettings()
    {
        SetSettingsVisible(false);
        if (TryGetDuel(out DuelBoardReadOnlyDemo board, out DuelBoardState state) &&
            state.HasOpenResponseWindow)
        {
            board.RefreshBoard();
        }
    }

    private void OpenConfirmation(PendingConfirmation action, string message)
    {
        pendingConfirmation = action;

        if (confirmationMessageText != null)
        {
            confirmationMessageText.text = message;
        }

        SetPhaseChoicesVisible(false);
        SetConfirmationVisible(true);
    }

    private void AcceptPrototypeConfirmation()
    {
        PendingConfirmation confirmedAction = pendingConfirmation;
        pendingConfirmation = PendingConfirmation.None;
        SetConfirmationVisible(false);

        if (confirmedAction == PendingConfirmation.Surrender)
        {
            if (multiplayer != null) multiplayer.Surrender();
            else Debug.Log("Surrender remains a prototype action.", this);
            return;
        }

        if (!TryGetDuel(out DuelBoardReadOnlyDemo board, out DuelBoardState state) ||
            !board.CanUseInput(state.InteractionPlayerIndex))
            return;

        if (confirmedAction == PendingConfirmation.EnterBattle)
        {
            GameAction enterBattle = FindLegalAction(
                state,
                GameActionType.AdvancePhase);
            if (enterBattle == null)
                return;

            ApplyAction(board, enterBattle);
        }
        else if (confirmedAction == PendingConfirmation.EndTurn)
        {
            GameAction enterEnd = FindLegalAction(
                state,
                GameActionType.EnterEndPhase);
            if (enterEnd != null)
            {
                if (!ApplyAction(board, enterEnd, false))
                    return;
                if (board.IsNetworkDuel)
                    return;
                state = board.InputState;
            }

            GameAction endTurn = FindLegalAction(
                state,
                GameActionType.EndTurn);
            if (endTurn == null)
            {
                board.RefreshBoard();
                return;
            }
            if (!ApplyAction(board, endTurn, false))
                return;

            if (!board.IsNetworkDuel) board.PresentTurnTransitionThenResolveAutomatic();
        }
    }

    private bool TryGetDuel(
        out DuelBoardReadOnlyDemo board,
        out DuelBoardState state)
    {
        board = GetComponentInParent<DuelBoardReadOnlyDemo>();
        state = board?.InputState;
        return state != null && !state.IsFinished;
    }

    private static GameAction FindLegalAction(
        DuelBoardState state,
        GameActionType type)
    {
        if (state == null || state.IsFinished)
            return null;

        var actions = state.LegalActions;
        for (int index = 0; index < actions.Count; index++)
        {
            if (actions[index].Type == type)
                return actions[index];
        }
        return null;
    }

    private bool ApplyAction(
        DuelBoardReadOnlyDemo board,
        GameAction action,
        bool refreshBoard = true)
    {
        ActionResult result = board.TryApplyAction(action, refreshBoard);
        if (result.Succeeded)
            return true;

        board.RefreshBoard();
        Debug.LogWarning("Phase action rejected: " + result.ErrorMessage, this);
        return false;
    }

    private void CancelConfirmation()
    {
        pendingConfirmation = PendingConfirmation.None;
        SetConfirmationVisible(false);
    }

    private void ShowDuelLogTab()
    {
        SetTab(duelLogContent);
    }

    private void ShowDeckInfoTab()
    {
        SetTab(deckInfoContent);
    }

    private void ShowDuelSettingsTab()
    {
        SetTab(duelSettingsContent);
    }

    private void SetTab(GameObject visibleContent)
    {
        if (duelLogContent != null)
        {
            duelLogContent.SetActive(visibleContent == duelLogContent);
        }

        if (deckInfoContent != null)
        {
            deckInfoContent.SetActive(visibleContent == deckInfoContent);
        }

        if (duelSettingsContent != null)
        {
            duelSettingsContent.SetActive(visibleContent == duelSettingsContent);
        }

        HighlightTab(duelLogTabButton, visibleContent == duelLogContent);
        HighlightTab(deckInfoTabButton, visibleContent == deckInfoContent);
        HighlightTab(duelSettingsTabButton, visibleContent == duelSettingsContent);
    }

    private static void HighlightTab(Button button, bool active)
    {
        if (button == null) return;
        if (button.targetGraphic is Image image)
            image.color = active ? new Color32(21, 79, 105, 255) : new Color32(24, 49, 76, 255);
        TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
        if (label != null) label.color = active ? AppShellSkin.Accent : Color.white;
    }

    private void SetPhaseChoicesVisible(bool visible)
    {
        if (phaseChoices != null)
        {
            phaseChoices.SetActive(visible);
        }
    }

    private void SetSettingsVisible(bool visible)
    {
        if (visible && masterVolume != null)
        {
            masterVolume.value = AudioListener.volume;
            musicVolume.value = AppAudioSettings.MusicVolume;
            effectsVolume.value = AppAudioSettings.EffectsVolume;
        }
        if (settingsOverlay != null)
        {
            settingsOverlay.SetActive(visible);
        }
    }

    private void SetConfirmationVisible(bool visible)
    {
        if (confirmationPopup != null)
        {
            confirmationPopup.SetActive(visible);
        }
    }

    private void CloseCardWindows()
    {
        DuelBoardReadOnlyDemo board =
            GetComponentInParent<DuelBoardReadOnlyDemo>();
        DuelCardInteractionController cardInteraction = board != null
            ? board.GetComponent<DuelCardInteractionController>()
            : null;
        cardInteraction?.CloseAllCardWindows();
    }

    private void CreateEasyBotToggle()
    {
        if (duelSettingsContent == null || surrenderButton == null)
            return;

        GameObject toggleObject = Instantiate(
            surrenderButton.gameObject,
            duelSettingsContent.transform);
        toggleObject.name = "EasyBotToggleButton_Runtime";
        easyBotToggleButton = toggleObject.GetComponent<Button>();
        easyBotToggleButton.onClick.RemoveAllListeners();
        easyBotToggleButton.onClick.AddListener(ToggleEasyBot);

        RectTransform toggleRect =
            toggleObject.GetComponent<RectTransform>();
        toggleRect.anchoredPosition = new Vector2(0f, 120f);

        Image background = toggleObject.GetComponent<Image>();
        if (background != null)
            background.color = new Color32(22, 77, 139, 245);

        easyBotToggleText =
            toggleObject.GetComponentInChildren<TMP_Text>(true);
        AppShellSkin.StyleDuelButton(easyBotToggleButton);
    }

    private void ToggleEasyBot()
    {
        if (easyBotController == null)
            return;

        easyBotController.SetEnabled(!easyBotController.IsEnabled);
        RefreshEasyBotToggle();
        RefreshAutoPlayToggle();
        SetSettingsVisible(false);
    }

    private void RefreshEasyBotToggle()
    {
        if (easyBotToggleText == null)
            return;

        string botName = easyBotController != null ? easyBotController.BotDisplayName : "Easy Bot";
        easyBotToggleText.text = easyBotController != null &&
            easyBotController.IsEnabled
            ? botName + " Opponent ON"
            : botName + " Opponent OFF";
    }

    private void CreateAutoPlayToggle()
    {
        Transform hudLayer = transform.parent;
        RectTransform turnPhase = hudLayer != null
            ? hudLayer.Find("TurnPhaseHUD") as RectTransform
            : null;
        if (hudLayer == null || turnPhase == null)
            return;

        GameObject buttonObject = new GameObject(
            "AutoPlayButton_Runtime",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(Button),
            typeof(Canvas),
            typeof(GraphicRaycaster));
        buttonObject.layer = hudLayer.gameObject.layer;
        buttonObject.transform.SetParent(hudLayer, false);

        RectTransform rect = buttonObject.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 1f);
        rect.sizeDelta = new Vector2(128f, 96f);
        rect.anchoredPosition = turnPhase.anchoredPosition +
            new Vector2(0f, -turnPhase.rect.height - 12f);

        Image background = buttonObject.GetComponent<Image>();
        background.color = new Color32(20, 72, 126, 240);

        autoPlayButton = buttonObject.GetComponent<Button>();
        autoPlayButton.targetGraphic = background;
        autoPlayButton.onClick.AddListener(AppGameAudio.WithClick(ToggleAutoPlay));

        autoPlayCanvas = buttonObject.GetComponent<Canvas>();
        autoPlayCanvas.overrideSorting = true;
        autoPlayCanvas.sortingOrder = DuelPresentationController.InputBlockerOrder - 1;

        GameObject textObject = new GameObject(
            "Label",
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(TextMeshProUGUI));
        textObject.layer = buttonObject.layer;
        textObject.transform.SetParent(buttonObject.transform, false);
        RectTransform textRect = textObject.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(10f, 4f);
        textRect.offsetMax = new Vector2(-10f, -4f);

        autoPlayText = textObject.GetComponent<TextMeshProUGUI>();
        TMP_Text phaseLabel = phaseMenuButton != null
            ? phaseMenuButton.GetComponentInChildren<TMP_Text>(true)
            : null;
        if (phaseLabel != null)
            autoPlayText.font = phaseLabel.font;
        autoPlayText.text = "Auto";
        autoPlayText.fontSize = 31f;
        autoPlayText.fontStyle = FontStyles.Bold;
        autoPlayText.alignment = TextAlignmentOptions.Center;
        autoPlayText.color = Color.white;
        autoPlayText.raycastTarget = false;
        autoPlayText.enableWordWrapping = false;
        AppShellSkin.StyleDuelButton(autoPlayButton);
    }

    private void ToggleAutoPlay()
    {
        if (easyBotController == null)
            return;

        easyBotController.SetAutoPlayerEnabled(
            !easyBotController.IsAutoPlayerEnabled);
        RefreshEasyBotToggle();
        RefreshAutoPlayToggle();
        SetPhaseChoicesVisible(false);
        SetSettingsVisible(false);
        CloseCardWindows();
    }

    private void RefreshAutoPlayToggle()
    {
        if (autoPlayButton == null)
            return;

        bool active = easyBotController != null &&
            easyBotController.IsAutoPlayerEnabled;
        // Only the active Auto control can receive a click through presentation.
        autoPlayCanvas.sortingOrder = DuelPresentationController.InputBlockerOrder + (active ? 1 : -1);
        Image background = autoPlayButton.targetGraphic as Image;
        if (background != null)
        {
            background.color = active
                ? AppShellSkin.WarmAccent
                : new Color32(24, 49, 76, 255);
        }
        if (autoPlayText != null)
        {
            autoPlayText.text = active ? "AUTO\nON" : "AUTO\nOFF";
            autoPlayText.color = active ? new Color32(12, 28, 47, 255) : Color.white;
        }
    }
}
