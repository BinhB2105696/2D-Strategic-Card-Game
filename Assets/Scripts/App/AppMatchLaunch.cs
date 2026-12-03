using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public enum DuelBotDifficulty { Easy, Normal, Hard, Learned }

public sealed class AppMatchRequest
{
    public string matchId;
    public string startedUtc;
    public uint seed;
    public LocalPlayerProfile profile;
    public SavedDeck deck;
    public Dictionary<string, CardData> catalog;
    public CardData[] playerCards;
    public Sprite avatar;
    public GameObject overlayPrefab;
    public DuelBotDifficulty difficulty;
    public int? firstPlayer;
    internal LearnedPolicy learnedPolicy;
    public string OpponentName => difficulty + " Bot";
}

// One-use scene handoff; direct Play of SampleScene keeps its original demo.
public static class AppMatchLaunch
{
    private static AppMatchRequest pending;
    public static bool ReturningHome { get; set; }

    public static void Prepare(LocalPlayerProfile profile, SavedDeck deck,
        IReadOnlyDictionary<string, CardData> catalog, Sprite avatar, GameObject overlayPrefab,
        DuelBotDifficulty difficulty = DuelBotDifficulty.Easy, int? firstPlayer = null)
    {
        LearnedPolicy learnedPolicy = difficulty == DuelBotDifficulty.Learned
            ? LoadLearnedPolicy(catalog.Keys) : null;
        var cards = new List<CardData>();
        foreach (string id in deck.cardIds) cards.Add(catalog[id]);
        var catalogCopy = new Dictionary<string, CardData>();
        foreach (var item in catalog) catalogCopy.Add(item.Key, item.Value);
        pending = new AppMatchRequest
        {
            matchId = Guid.NewGuid().ToString("N"), startedUtc = DateTime.UtcNow.ToString("o"),
            seed = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0),
            profile = profile,
            deck = new SavedDeck { deckId = deck.deckId, name = deck.name, cardIds = new List<string>(deck.cardIds) },
            catalog = catalogCopy, playerCards = cards.ToArray(), avatar = avatar, overlayPrefab = overlayPrefab,
            difficulty = difficulty, firstPlayer = firstPlayer, learnedPolicy = learnedPolicy
        };
    }

    private static LearnedPolicy LoadLearnedPolicy(IEnumerable<string> cardIds)
    {
        const int trainingCatalogVersion = 4;
        const int playableCatalogVersion = 5;
        const string rewardV1Hash = "c10959beecbac7f0658ff7c2f7f39fa613ec12b7fc7eb622063cc6ccc0d23f30";
        if (MatchHeader.CurrentCardCatalogVersion != playableCatalogVersion)
            throw new InvalidDataException("Learned Bot has not been checked with this card catalog.");

        var asset = Resources.Load<TextAsset>("LearnedBots/RewardV1");
        if (asset == null)
            throw new InvalidDataException("Learned Bot model is missing from this build.");

        // Reward v1 was trained on catalog v4. The PvE v5 exception applies only to
        // these exact weights and the same card IDs. Simulation keeps its strict version check.
        using (var stream = new MemoryStream(asset.bytes, writable: false))
        {
            LearnedPolicy policy = LearnedPolicy.Load(stream, MatchHeader.CurrentRulesVersion,
                trainingCatalogVersion, SimulationAiContract.Schema, rewardV1Hash);
            if (!policy.MatchesCardIds(cardIds))
                throw new InvalidDataException("Learned Bot model does not match this card catalog.");
            return policy;
        }
    }

    public static AppMatchRequest Consume()
    {
        AppMatchRequest result = pending;
        pending = null;
        return result;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() { pending = null; ReturningHome = false; }
}
