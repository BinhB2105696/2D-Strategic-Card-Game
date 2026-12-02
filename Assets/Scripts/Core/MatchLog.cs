using System;
using System.Collections.Generic;

[Serializable]
public sealed class MatchHeader
{
    public const int CurrentSchemaVersion = 1;
    public const int CurrentRulesVersion = 6;
    public const int CurrentCardCatalogVersion = 5;

    public int SchemaVersion { get; }
    public int RulesVersion { get; }
    public int CardCatalogVersion { get; }
    public int RandomAlgorithmVersion { get; }
    public uint Seed { get; }
    public int FirstPlayerIndex { get; }

    public MatchHeader(uint seed, int firstPlayerIndex = -1)
    {
        SchemaVersion = CurrentSchemaVersion;
        RulesVersion = CurrentRulesVersion;
        CardCatalogVersion = CurrentCardCatalogVersion;
        RandomAlgorithmVersion = SeededGameRandom.AlgorithmVersion;
        Seed = seed;
        FirstPlayerIndex = firstPlayerIndex;
    }
}

[Serializable]
public sealed class ActionRecord
{
    public int SequenceNumber { get; }
    public GameAction Action { get; }

    public ActionRecord(int sequenceNumber, GameAction action)
    {
        SequenceNumber = sequenceNumber;
        Action = action;
    }
}

[Serializable]
public sealed class MatchLog
{
    private readonly List<ActionRecord> actions =
        new List<ActionRecord>();

    public MatchHeader Header { get; }
    public IReadOnlyList<ActionRecord> Actions => actions;

    public MatchLog(uint seed, int firstPlayerIndex = -1)
    {
        Header = new MatchHeader(seed, firstPlayerIndex);
    }

    internal void Add(GameAction action)
    {
        actions.Add(new ActionRecord(actions.Count + 1, action));
    }
}
