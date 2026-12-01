using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

internal static class AppGameAudio
{
    internal enum Cue
    {
        Click, CardDraw, CardPlace, CardFlip, Summon, Tribute, Attack, Hit,
        Knockout, Spell, Trap, Heal, Victory, Defeat
    }

    private const string ResourceFolder = "GameAudio/";
    private static readonly Dictionary<Cue, AudioClip> clips = new Dictionary<Cue, AudioClip>();
    private static AudioSource effects;
    private static AudioSource menuMusic;
    private static AudioSource duelMusic;
    private static double lastDraw = double.NegativeInfinity;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset()
    {
        clips.Clear();
        effects = null;
        menuMusic = null;
        duelMusic = null;
        lastDraw = double.NegativeInfinity;
    }

    internal static UnityAction WithClick(UnityAction action) => () =>
    {
        Play(Cue.Click, .5f);
        action();
    };

    internal static void Play(Cue cue, float gain = 1f)
    {
        if (!Application.isPlaying)
            return;
        if (!clips.TryGetValue(cue, out AudioClip clip))
        {
            clip = Resources.Load<AudioClip>(ResourceFolder + cue);
            clips.Add(cue, clip);
        }
        if (clip == null)
            return;
        if (cue == Cue.CardDraw)
        {
            // Both hands may animate at the same time during the opening deal.
            double now = Time.unscaledTimeAsDouble;
            if (now - lastDraw < .06)
                return;
            lastDraw = now;
        }
        if (effects == null)
        {
            var root = new GameObject("Game Sound Effects");
            Object.DontDestroyOnLoad(root);
            effects = AddSource(root, AppAudioChannel.Channel.Effects, .75f);
        }
        effects.PlayOneShot(clip, gain);
    }

    internal static void StartMenuMusic(Transform shell)
    {
        if (!Application.isPlaying) return;
        if (duelMusic != null && duelMusic.isPlaying) duelMusic.Stop();
        if (menuMusic != null)
        {
            if (!menuMusic.isPlaying) menuMusic.UnPause();
            return;
        }
        menuMusic = CreateLoop(shell, "MenuMusic", "Menu Music", .32f);
        if (menuMusic != null) menuMusic.Play();
    }

    internal static void StartDuelMusic(Transform duel)
    {
        if (!Application.isPlaying || (duelMusic != null && duelMusic.isPlaying)) return;
        if (menuMusic != null) menuMusic.Pause();
        if (duelMusic == null) duelMusic = CreateLoop(duel, "DuelMusic", "Duel Music", .24f);
        if (duelMusic != null) duelMusic.Play();
    }

    private static AudioSource CreateLoop(Transform owner, string resource, string objectName, float gain)
    {
        AudioClip clip = Resources.Load<AudioClip>(ResourceFolder + resource);
        if (clip == null) return null;
        var root = new GameObject(objectName);
        root.transform.SetParent(owner, false);
        AudioSource source = AddSource(root, AppAudioChannel.Channel.Music, gain);
        source.clip = clip;
        source.loop = true;
        return source;
    }

    internal static void PlayResult(int winner, int viewingPlayer)
    {
        if (duelMusic != null)
            duelMusic.Stop();
        if (winner < 0)
            return;
        if (winner == viewingPlayer)
            Play(Cue.Victory);
        else
            Play(Cue.Defeat, .45f);
    }

    private static AudioSource AddSource(GameObject root, AppAudioChannel.Channel channel, float gain)
    {
        AudioSource source = root.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 0f;
        root.AddComponent<AppAudioChannel>().Configure(channel, gain);
        return source;
    }
}
