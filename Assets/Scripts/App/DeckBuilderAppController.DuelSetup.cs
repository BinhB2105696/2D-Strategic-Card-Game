using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class DeckBuilderAppController
{
    private const int DuelDeckRows = 4;
    private readonly List<SavedDeck> availableDuelDecks = new List<SavedDeck>();
    private readonly Button[] duelDeckButtons = new Button[DuelDeckRows];
    private GameObject duelDeckPanel, openingPanel;
    private TMP_Text duelDeckStatus, openingStatus;
    private Button prevDuelDecks, nextDuelDecks, confirmDuelDeck, continueOpening;
    private readonly Button[] openingChoices = new Button[3];
    private int duelDeckPage, selectedDuelDeck;
    private Action<SavedDeck> acceptDuelDeck;
    private Action returnFromDeck, proceedFromOpening, returnFromOpening;
    private Action<DuelOpeningChoice> chooseOpening;
    private bool showingOnlineOpening;

    private void OpenDuelDeckSelection(Action<SavedDeck> accept, Action back)
    {
        EnsureDuelDeckPanel();
        acceptDuelDeck = accept;
        returnFromDeck = back;
        availableDuelDecks.Clear();
        var config = GameConfig.CreateDefault();
        foreach (SavedDeck deck in profile.decks)
            if (LocalDeckStore.Validate(deck, byId, config, out _))
                availableDuelDecks.Add(deck);
        SavedDeck preferred = profile.selectedDeck >= 0 && profile.selectedDeck < profile.decks.Count
            ? profile.decks[profile.selectedDeck] : null;
        selectedDuelDeck = availableDuelDecks.IndexOf(preferred);
        if (selectedDuelDeck < 0 && availableDuelDecks.Count > 0) selectedDuelDeck = 0;
        duelDeckPage = Math.Max(0, selectedDuelDeck) / DuelDeckRows;
        RefreshDuelDecks();
        OpenModalPanel(duelDeckPanel);
    }

    private void EnsureDuelDeckPanel()
    {
        if (duelDeckPanel != null) return;
        RectTransform panel = Panel(modalLayer.transform, "DuelDeckPicker", Navy, 70, 415, 940, 1080).rectTransform;
        duelDeckPanel = panel.gameObject;
        Label(panel, "Title", "CHOOSE DECK", 48, Gold, 35, 35, 870, 90);
        duelDeckStatus = Label(panel, "Status", "", 28, Cyan, 45, 125, 850, 85);
        for (int row = 0; row < DuelDeckRows; row++)
        {
            int index = row;
            duelDeckButtons[row] = ButtonAt(panel, "Deck" + row, "", 32,
                70, 220 + row * 126, 800, 105, Blue, () =>
                {
                    selectedDuelDeck = duelDeckPage * DuelDeckRows + index;
                    RefreshDuelDecks();
                });
            duelDeckButtons[row].GetComponentInChildren<TMP_Text>().richText = false;
        }
        prevDuelDecks = ButtonAt(panel, "Previous", "PREV", 28, 70, 742, 380, 75, Blue,
            () => { duelDeckPage--; RefreshDuelDecks(); });
        nextDuelDecks = ButtonAt(panel, "Next", "NEXT", 28, 490, 742, 380, 75, Blue,
            () => { duelDeckPage++; RefreshDuelDecks(); });
        confirmDuelDeck = ButtonAt(panel, "Confirm", "CONFIRM DECK", 34, 70, 844, 800, 100, Blue, () =>
        {
            if (selectedDuelDeck >= 0 && selectedDuelDeck < availableDuelDecks.Count)
                acceptDuelDeck(Copy(availableDuelDecks[selectedDuelDeck]));
        });
        ButtonAt(panel, "Back", "BACK", 30, 195, 969, 550, 75, Navy, () => returnFromDeck());
    }

    private void RefreshDuelDecks()
    {
        int count = availableDuelDecks.Count;
        int pages = Math.Max(1, (count + DuelDeckRows - 1) / DuelDeckRows);
        duelDeckPage = Mathf.Clamp(duelDeckPage, 0, pages - 1);
        duelDeckStatus.text = count == 0 ? "Save a valid deck in Deck Builder first." :
            "For this duel only  •  " + (duelDeckPage + 1) + "/" + pages;
        for (int row = 0; row < DuelDeckRows; row++)
        {
            int index = duelDeckPage * DuelDeckRows + row;
            Button button = duelDeckButtons[row];
            button.gameObject.SetActive(index < count);
            if (index >= count) continue;
            SavedDeck choice = availableDuelDecks[index];
            bool selected = index == selectedDuelDeck;
            button.GetComponent<Image>().color = selected ? Gold : Blue;
            TMP_Text label = button.GetComponentInChildren<TMP_Text>();
            label.color = selected ? Navy : White;
            label.text = choice.name + "  ·  " + choice.cardIds.Count + " cards";
        }
        prevDuelDecks.interactable = duelDeckPage > 0;
        nextDuelDecks.interactable = duelDeckPage + 1 < pages;
        confirmDuelDeck.interactable = selectedDuelDeck >= 0;
    }

    private void OpenPveDeckSelection(DuelBotDifficulty difficulty) =>
        OpenDuelDeckSelection(deck => OpenPveOpening(difficulty, deck), OpenDuelModes);

    private void OpenPveOpening(DuelBotDifficulty difficulty, SavedDeck deck)
    {
        EnsureOpeningPanel();
        showingOnlineOpening = false;
        DuelOpeningChoice botChoice = ChooseForBot();
        int winner = -1;
        chooseOpening = choice =>
        {
            winner = DuelOpening.Winner(choice, botChoice);
            RenderOpening(OpeningResult(choice, botChoice, difficulty + " Bot", winner),
                winner < 0, winner >= 0, winner >= 0);
            if (winner < 0) botChoice = ChooseForBot();
        };
        proceedFromOpening = () =>
        {
            if (winner >= 0) StartPve(difficulty, deck, winner);
        };
        returnFromOpening = () => OpenPveDeckSelection(difficulty);
        RenderOpening("Choose to decide who goes first.", true, false, false);
        OpenModalPanel(openingPanel);
    }

    private static DuelOpeningChoice ChooseForBot() =>
        (DuelOpeningChoice)UnityEngine.Random.Range((int)DuelOpeningChoice.Rock, (int)DuelOpeningChoice.Scissors + 1);

    private void RefreshOnlineOpening(PvpMatchView view)
    {
        EnsureOpeningPanel();
        if (!showingOnlineOpening)
        {
            showingOnlineOpening = true;
            chooseOpening = pvpDuel.ChooseOpening;
            proceedFromOpening = pvpDuel.ConfirmOpening;
            returnFromOpening = () => pvpRoom.Leave();
        }
        PvpOpeningView current = view.opening;
        string message = current.resultRound == 0 ? "Choose to decide who goes first." :
            OpeningResult(view.seat == 0 ? current.first : current.second,
                view.seat == 0 ? current.second : current.first, view.names[1 - view.seat],
                current.winner < 0 ? -1 : current.winner == view.seat ? 0 : 1);
        if (current.winner < 0 && (current.myCommitted || pvpDuel.Pending))
            message = "Choice locked. Waiting for your opponent.";
        else if (current.winner >= 0 && (current.myConfirmed || pvpDuel.Pending))
            message += "\nWaiting for your opponent to continue.";
        if (!string.IsNullOrEmpty(pvpDuel.Notice)) message += "\n" + pvpDuel.Notice;
        RenderOpening(message, current.winner < 0 && !current.myCommitted && !pvpDuel.Pending,
            current.winner >= 0, !current.myConfirmed && !pvpDuel.Pending);
        OpenModalPanel(openingPanel);
    }

    private void EnsureOpeningPanel()
    {
        if (openingPanel != null) return;
        RectTransform panel = Panel(modalLayer.transform, "DuelOpeningPicker", Navy, 70, 510, 940, 880).rectTransform;
        openingPanel = panel.gameObject;
        Label(panel, "Title", "ROCK · PAPER · SCISSORS", 44, Gold, 35, 40, 870, 90);
        openingStatus = Label(panel, "OpeningStatus", "", 35, White, 60, 160, 820, 240);
        openingStatus.richText = false;
        var choices = new[] { DuelOpeningChoice.Rock, DuelOpeningChoice.Paper, DuelOpeningChoice.Scissors };
        for (int index = 0; index < choices.Length; index++)
        {
            DuelOpeningChoice choice = choices[index];
            openingChoices[index] = ButtonAt(panel, choice.ToString(), choice.ToString().ToUpperInvariant(), 32,
                50 + index * 285, 440, 270, 112, Blue, () => chooseOpening(choice));
        }
        continueOpening = ButtonAt(panel, "Continue", "CONTINUE", 35, 195, 595, 550, 100, Blue,
            () => proceedFromOpening());
        ButtonAt(panel, "Back", "BACK", 30, 195, 735, 550, 85, Navy, () => returnFromOpening());
    }

    private void RenderOpening(string message, bool canChoose, bool hasWinner, bool canContinue)
    {
        openingStatus.text = message;
        foreach (Button button in openingChoices) button.interactable = canChoose;
        continueOpening.gameObject.SetActive(hasWinner);
        continueOpening.interactable = canContinue;
    }

    private static string OpeningResult(DuelOpeningChoice yours, DuelOpeningChoice other, string opponent, int winner)
    {
        string result = winner < 0 ? "Tie. Choose again." : winner == 0 ? "You go first." : opponent + " goes first.";
        return "You: " + yours + "\n" + opponent + ": " + other + "\n" + result;
    }
}
