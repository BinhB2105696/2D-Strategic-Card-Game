using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class PvpOfficialDuelView : MonoBehaviour
{
    private DuelBoardReadOnlyDemo board;
    private DuelHudPrototypeController hud;
    private DuelCardInteractionController windows;
    private PvpDuelCoordinator coordinator;
    private PvpRoomConnection room;
    private AppDuelFlow result;
    private Dictionary<string, CardDefinition> definitions;
    private Sprite localAvatar;
    private Sprite[] avatars;
    private PvpMatchView latest;
    private GameAction[] actions = Array.Empty<GameAction>();
    private int renderedRevision = -1;
    private bool playing, renderedInteractive, boardReady, preview;
    private string savedMatch;
    private string shownResultWarning;
    private bool shownResult;

    internal int Seat => latest?.seat ?? 0;
    internal string PlayerName(int player) => latest?.names[player] ?? "";
    internal Sprite Avatar(int player)
    {
        if (avatars != null && avatars.Length > 0 && latest?.avatars != null)
            return avatars[Mathf.Clamp(latest.avatars[player], 0, avatars.Length - 1)];
        return player == Seat ? localAvatar : null;
    }

    public void Configure(DuelBoardReadOnlyDemo duelBoard, PvpDuelCoordinator duel, PvpRoomConnection connection,
        IReadOnlyDictionary<string, CardData> cards, SavedDeck deck, Sprite avatar, Sprite[] avatarChoices,
        GameObject resultPrefab, Action returnHome)
    {
        board = duelBoard;
        coordinator = duel;
        room = connection;
        localAvatar = avatar;
        avatars = avatarChoices;
        definitions = cards.ToDictionary(item => item.Key, item => CardDataConverter.ToDefinition(item.Value));
        board.ConfigureNetwork(this, cards);
        windows = board.GetComponent<DuelCardInteractionController>();
        hud = GetComponentInChildren<DuelHudPrototypeController>(true);
        hud.ConfigureNetwork(duel, deck.name + "\n\n" +
            string.Join("\n", deck.cardIds.GroupBy(id => id)
                .Select(group => cards[group.Key].CardName + " x" + group.Count())));
        GameObject resultObject = Instantiate(resultPrefab);
        SceneManager.MoveGameObjectToScene(resultObject, gameObject.scene);
        result = resultObject.GetComponent<AppDuelFlow>();
        result.InitializeNetwork(returnHome);
    }

    public void Receive(PvpMatchView view)
    {
        if (board == null || view == null || !view.started) return;
        latest = view;
        if (view.finished && view.reason != "Rules" && !shownResult)
        {
            board.StopNetworkPresentation();
            playing = false;
            while (coordinator.TakePresentation() != null) { }
            int winner = view.outcome == "Win" ? view.seat : view.outcome == "Loss" ? 1 - view.seat : -1;
            AppGameAudio.PlayResult(winner, view.seat);
        }
        PresentNext();
    }

    private void PresentNext()
    {
        if (playing) return;
        PvpPresentationBatch next = coordinator.TakePresentation();
        if (next != null)
        {
            playing = true;
            board.LockNetworkInput(true);
            var state = new DuelBoardState(next.board, definitions, Array.Empty<GameAction>());
            board.PresentNetwork(state, next.events.Select(cue => cue.ToEvent()).ToArray(), next.opening,
                () => { playing = false; PresentNext(); });
            return;
        }

        bool interactive = CanUseLatestBoard(latest.interactionPlayer);
        if (renderedRevision != latest.revision || renderedInteractive != interactive ||
            board.InputState == null || board.InputState.IsFinished != latest.finished)
            RefreshBoard();
        board.LockNetworkInput(coordinator.Pending && !latest.finished);
        if (!boardReady && !latest.finished)
        {
            boardReady = true;
            coordinator.BoardReady();
        }
        if (latest.finished)
            ShowResult();
    }

    internal void RefreshBoard()
    {
        if (latest == null || playing) return;
        renderedRevision = latest.revision;
        renderedInteractive = CanUseLatestBoard(latest.interactionPlayer);
        actions = coordinator.ActionsFor(latest.revision).ToArray();
        board.RenderNetwork(new DuelBoardState(latest, definitions, actions));
    }

    private bool CanUseLatestBoard(int player) => latest != null && latest.seat == player &&
        latest.interactionPlayer == player && !latest.finished &&
        (preview || (latest.clockStarted && room.Connected && !coordinator.Pending));

    internal bool CanAct(int player) =>
        !playing && renderedRevision == latest?.revision && CanUseLatestBoard(player);

    internal ActionResult SubmitAction(GameAction action, bool finishTurn)
    {
        if (!CanAct(action.PlayerIndex))
            return ActionResult.Failure("Wait for the current duel update.");
        int index = Array.IndexOf(actions, action);
        if (index < 0)
            return ActionResult.Failure("The board changed. Choose an action again.");
        board.CloseCardWindows();
        board.LockNetworkInput(true);
        coordinator.Act(index, renderedRevision, finishTurn);
        board.LockNetworkInput(playing || coordinator.Pending);
        return ActionResult.Success(Array.Empty<GameEvent>());
    }

    private void Update()
    {
        if (latest == null || preview) return;
        hud.UpdateNetworkTimer();
        if (Input.GetKeyDown(KeyCode.Escape) && !latest.finished && !playing && !coordinator.Pending)
        {
            if (windows.HasOpenWindow) windows.CloseAllCardWindows();
            else hud.NetworkEscape();
        }
    }

    private void ShowResult()
    {
        hud.CloseNetworkMenus();
        string warning = null;
        if (savedMatch != latest.matchId && PvpLocalHistory.Save(latest, out warning))
            savedMatch = latest.matchId;
        if (!coordinator.CanLeaveResult && string.IsNullOrEmpty(warning))
            warning = "Waiting for opponent to acknowledge the result.";
        if (shownResult && shownResultWarning == warning) return;
        shownResult = true;
        shownResultWarning = warning;
        result.ShowNetworkResult(latest, warning);
    }

    public void ShowSaveError(string message) => result.ShowNetworkResult(latest, message);

#if UNITY_EDITOR
    public void VerifyPreviewLayout(PvpMatchView view, IReadOnlyList<GameAction> legal)
    {
        preview = true;
        latest = view;
        renderedRevision = view.revision;
        board.RenderNetwork(new DuelBoardState(view, definitions, legal));
    }
#endif
}
