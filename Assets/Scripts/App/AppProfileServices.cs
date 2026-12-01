using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

[Serializable]
public sealed class PlayerAudioPreferences
{
    internal const float DefaultVolume = .5f;
    public float masterVolume = DefaultVolume;
    public float musicVolume = DefaultVolume;
    public float effectsVolume = DefaultVolume;
}

[Serializable]
public sealed class LocalMatchSummary
{
    public string matchId;
    public string finishedUtc;
    public string deckId;
    public string deckName;
    public string outcome;
    public string opponent = "Easy Bot";
    public int turns;
    public bool usedAuto;
    public uint seed;
}

// UI depends on this boundary. A future signed-in service must map an authenticated
// server identity to a local profile; the local ID is never proof of ownership.
public interface IPlayerProfileRepository
{
    LocalPlayerProfile Load(IReadOnlyDictionary<string, CardData> catalog, out string warning);
    bool Save(LocalPlayerProfile profile, IReadOnlyDictionary<string, CardData> catalog, out string error);
}

public sealed class LocalPlayerProfileRepository : IPlayerProfileRepository
{
    public LocalPlayerProfile Load(IReadOnlyDictionary<string, CardData> catalog, out string warning)
        => LocalDeckStore.Load(catalog, out warning);
    public bool Save(LocalPlayerProfile profile, IReadOnlyDictionary<string, CardData> catalog, out string error)
        => LocalDeckStore.Save(profile, catalog, out error);
}

public static class AppProfileServices
{
    public static IPlayerProfileRepository Profiles { get; private set; } = new LocalPlayerProfileRepository();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => Profiles = new LocalPlayerProfileRepository();
}

internal static class AppTextInput
{
    internal const int MaxLength = 24;

    internal static bool IsAllowed(char value) =>
        (value >= 'A' && value <= 'Z') || (value >= 'a' && value <= 'z') ||
        (value >= '0' && value <= '9') || value == ' ';

    internal static string Filter(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var filtered = new StringBuilder(Math.Min(value.Length, MaxLength));
        foreach (char character in value)
        {
            if (IsAllowed(character)) filtered.Append(character);
            if (filtered.Length == MaxLength) break;
        }
        return filtered.ToString();
    }

    internal static string CleanName(string value) =>
        string.Join(" ", Filter(value).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));

    internal static string PlayerName(string value)
    {
        string name = CleanName(value);
        return name.Length == 0 ? "Player" : name;
    }
}

public static class AppAudioSettings
{
    public static event Action Changed;
    public static float MusicVolume { get; private set; } = PlayerAudioPreferences.DefaultVolume;
    public static float EffectsVolume { get; private set; } = PlayerAudioPreferences.DefaultVolume;

    public static void Apply(PlayerAudioPreferences settings) =>
        Apply(settings.masterVolume, settings.musicVolume, settings.effectsVolume);

    internal static void Apply(float master, float music, float effects)
    {
        AudioListener.volume = Mathf.Clamp01(master);
        MusicVolume = Mathf.Clamp01(music);
        EffectsVolume = Mathf.Clamp01(effects);
        Changed?.Invoke();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset()
    {
        Changed = null;
        Apply(new PlayerAudioPreferences());
    }
}
