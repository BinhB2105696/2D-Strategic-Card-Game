using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class DeckBuilderAppController
{
    private PvpRoomConnection pvpRoom;
    private PvpDuelCoordinator pvpDuel;
    private GameObject pvpPanel;
    private TMP_Text pvpCode, pvpStatus;
    private TMP_InputField pvpInput;
    private Button pvpCreate, pvpJoin, pvpCopy;

    private void OpenPvpRoom()
    {
        if (pvpRoom == null)
        {
            pvpRoom = gameObject.AddComponent<PvpRoomConnection>();
            pvpRoom.Changed += RefreshPvpRoom;
        }
        if (pvpDuel == null)
        {
            try
            {
                pvpDuel = gameObject.AddComponent<PvpDuelCoordinator>();
                pvpDuel.Initialize(pvpRoom, byId, profile.guestName, profile.avatarIndex);
                pvpDuel.Changed += RefreshPvpRoom;
            }
            catch (System.Exception exception)
            {
                if (pvpDuel != null) Destroy(pvpDuel);
                pvpDuel = null;
                SetMessage("PvP card/rule compatibility check failed: " + exception.Message);
                return;
            }
        }
        pvpDuel.SetLocalPlayer(profile.guestName, profile.avatarIndex);
        if (pvpPanel == null)
        {
            RectTransform panel = Panel(modalLayer.transform, "PvpRoomPanel", Navy,
                70, 385, 940, 1155).rectTransform;
            pvpPanel = panel.gameObject;
            Label(panel, "Title", PvpRoomTitle, 48, Gold, 35, 35, 870, 85);
            Label(panel, "Scope", "CHOOSE DECKS, THEN PLAY FOR FIRST TURN", 26,
                Cyan, 35, 125, 870, 65);
            pvpCode = Label(panel, "RoomCode", "ROOM CODE: ------", 43, Gold, 35, 210, 870, 80);
            pvpCopy = ButtonAt(panel, "Copy", "COPY CODE", 30, 270, 310, 400, 80, Blue,
                () => GUIUtility.systemCopyBuffer = pvpRoom.Code);
            pvpCreate = ButtonAt(panel, "Create", "CREATE ROOM", 36,
                70, 420, 800, 105, Blue, async () =>
                {
                    if (pvpRoom.Connected)
                        OpenDuelDeckSelection(deck =>
                        {
                            OpenModalPanel(pvpPanel);
                            pvpDuel.Ready(deck);
                        }, () => OpenModalPanel(pvpPanel));
                    else await pvpRoom.CreateAsync();
                });
            pvpInput = Input(panel, "JoinCode", "", 70, 555, 800, 85, "ENTER ROOM CODE");
            pvpInput.characterLimit = PvpRoomProtocol.MaxCodeLength;
            pvpInput.contentType = TMP_InputField.ContentType.Alphanumeric;
            pvpJoin = ButtonAt(panel, "Join", "JOIN ROOM", 36,
                70, 665, 800, 105, Blue, async () => await pvpRoom.JoinAsync(pvpInput.text));
            pvpStatus = Label(panel, "Status", "", 29, White, 45, 790, 850, 150);
            pvpStatus.enableWordWrapping = true;
            pvpStatus.overflowMode = TextOverflowModes.Overflow;
            ButtonAt(panel, "History", "PVP HISTORY", 29,
                70, 960, 390, 90, Blue, () => OpenPvpHistory(pvpPanel));
            Button back = ButtonAt(panel, "Back", "BACK", 30, 480, 960, 390, 90, Blue, () =>
            {
                pvpRoom.Leave();
                CloseModal();
            });
            AppShellSkin.StyleDuelButton(back, destructive: true);
            Label(panel, "Hint", "Keep the host app open. Closing it ends the room.",
                25, Cyan, 35, 1075, 870, 55);
        }
        RefreshPvpRoom();
        OpenModalPanel(pvpPanel);
    }

    private void RefreshPvpRoom()
    {
        if (pvpPanel == null || pvpRoom == null) return;
        pvpCode.text = "ROOM CODE: " + (string.IsNullOrEmpty(pvpRoom.Code) ? "------" : pvpRoom.Code);
        PvpMatchView view = pvpDuel?.View;
        pvpStatus.text = !string.IsNullOrEmpty(pvpDuel?.Notice) ? pvpDuel.Notice : pvpRoom.Message;
        if (view != null && !view.started && pvpRoom.Connected)
            pvpStatus.text += "\nYou: " + (view.myReady ? "READY" : "not ready") +
                " / Opponent: " + (view.opponentReady ? "READY" : "not ready");
        pvpCreate.GetComponentInChildren<TMP_Text>().text = pvpRoom.Connected
            ? (view != null && view.myReady ? "READY - WAITING" : "CHOOSE DECK") : "CREATE ROOM";
        pvpCreate.interactable = pvpRoom.CanOpen || (pvpDuel != null && pvpDuel.CanReady);
        pvpJoin.interactable = pvpInput.interactable = pvpRoom.CanOpen;
        pvpCopy.interactable = !string.IsNullOrEmpty(pvpRoom.Code);
        if (pvpRoom.Connected && view != null && !view.started && view.opening?.round > 0)
        {
            RefreshOnlineOpening(view);
            return;
        }
        if (showingOnlineOpening)
        {
            showingOnlineOpening = false;
            if (openingPanel != null && openingPanel.activeSelf) OpenModalPanel(pvpPanel);
        }
        if (view != null && view.started) RefreshPvpBattle(view);
    }
}
