using System.Collections.Generic;
using UnityEngine;

internal sealed class MimicChestAudio : MonoBehaviour
{
    internal enum Cue
    {
        Open, Lever, Roll, Stop1, Stop2, Stop3, Stop4, Stop5,
        WildFirst, WildSecond, WildThird, WildLock, WinningLine, Win, BigWin,
        PayoutTick, NoPayout, FreeSpinsTrigger, FreeSpinStart, FreeSpinsResult, SkinReward, Denied, WildFourth, WildFifth
    }

    private const string VolumeKey = "Audio.BurmaldaVolume";
    private const string SoundPath = "Audio/Burmalda/";
    private const float WildInterval = .26f;
    private static readonly string[] Names =
    {
        "01_Cabinet_Open", "02_Lever_Pull", "03_Reels_Roll_Loop",
        "04_Reel_Stop_1", "04_Reel_Stop_2", "04_Reel_Stop_3", "04_Reel_Stop_4", "04_Reel_Stop_5",
        "05_Wild_Reveal", "05_Wild_Second", "05_Wild_Third", "06_Wild_Lock",
        "07_Winning_Line", "08_Win", "09_Big_Win", "10_Payout_Tick", "11_No_Payout",
        "12_Free_Spins_Trigger", "13_Free_Spin_Start", "14_Free_Spins_Result", "15_Skin_Reward", "16_Button_Denied",
        "06_Wild_Lock_4", "06_Wild_Lock_5"
    };
    private static readonly AudioClip[] Clips = new AudioClip[Names.Length];

    private static int? _volume;
    private static event System.Action VolumeChanged;
    private readonly Queue<Cue> _wilds = new();
    private AudioSource _effects, _reels, _reelStop;
    private float _reelGain, _nextWild;
    private int _wildCount;

    internal static int Volume => _volume ??= Mathf.Clamp(PlayerPrefs.GetInt(VolumeKey, 70), 0, 100);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetVolume()
    {
        _volume = null;
        VolumeChanged = null;
    }

    internal static void SetVolume(int value)
    {
        value = Mathf.Clamp(value, 0, 100);
        if (value == Volume) return;
        _volume = value;
        PlayerPrefs.SetInt(VolumeKey, value);
        VolumeChanged?.Invoke();
    }

    private void Awake()
    {
        _effects = CreateSource();
        _reels = CreateSource();
        _reels.loop = true;
        _reelStop = CreateSource();
    }

    private AudioSource CreateSource()
    {
        var source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 0;
        source.dopplerLevel = 0;
        return source;
    }

    private void OnEnable()
    {
        VolumeChanged += RefreshGain;
        RefreshGain();
    }

    private void OnDisable()
    {
        VolumeChanged -= RefreshGain;
        StopAll();
    }

    private void Update()
    {
        if (_wilds.Count == 0 || Time.unscaledTime < _nextWild) return;
        Play(_wilds.Dequeue(), .86f);
        _nextWild = Time.unscaledTime + WildInterval;
    }

    private static AudioClip GetClip(Cue cue)
    {
        int index = (int)cue;
        if (Clips[index] == null) Clips[index] = Resources.Load<AudioClip>(SoundPath + Names[index]);
        return Clips[index];
    }

    internal void Preload()
    {
        for (int i = 0; i < Names.Length; i++) GetClip((Cue)i);
    }

    private void RefreshGain()
    {
        float gain = Volume / 100f;
        _effects.volume = gain;
        _reels.volume = gain * _reelGain;
        _reelStop.volume = gain * .69f;
    }

    internal void Play(Cue cue, float gain = 1)
    {
        if (!isActiveAndEnabled || Volume == 0) return;
        var clip = GetClip(cue);
        if (clip != null) _effects.PlayOneShot(clip, gain);
    }

    internal void StartReels(bool free)
    {
        // Let announcements and win sounds finish over the next spin.
        ResetWilds();
        if (!isActiveAndEnabled) return;
        Play(free ? Cue.FreeSpinStart : Cue.Lever, .82f);
        _reels.clip = GetClip(Cue.Roll);
        if (_reels.clip == null) return;
        _reelGain = .43f;
        RefreshGain();
        _reels.Play();
    }

    internal void ReelStopped(int column, int remaining)
    {
        if (remaining <= 0) _reels.Stop();
        _reelStop.Stop();
        if (!isActiveAndEnabled || Volume == 0) return;
        _reelStop.clip = GetClip(Cue.Stop1 + column);
        if (_reelStop.clip != null) _reelStop.Play();
    }

    internal void UpdateReelGain(int remaining, float secondsToLastStop)
    {
        if (!_reels.isPlaying) return;
        float fade = Mathf.Clamp01(secondsToLastStop / .15f);
        _reelGain = Mathf.Lerp(.13f, .43f, remaining / (float)MimicChestRules.Columns) * fade;
        RefreshGain();
    }

    internal void WildsLanded(int count, bool free)
    {
        if (!isActiveAndEnabled || count <= 0) return;
        // Announce a lock once per reel. Limit the voice run to five rising notes.
        int announcements = free ? 1 : count;
        for (int i = 0; i < announcements && _wildCount < 5; i++)
        {
            _wildCount++;
            _wilds.Enqueue(_wildCount switch
            {
                1 => free ? Cue.WildLock : Cue.WildFirst,
                2 => Cue.WildSecond,
                3 => Cue.WildThird,
                4 => Cue.WildFourth,
                _ => Cue.WildFifth
            });
        }

        // Play the first reveal on the stop frame and space out wilds within the same reel.
        Update();
    }

    private void ResetWilds()
    {
        _wilds.Clear();
        _wildCount = 0;
        _nextWild = 0;
    }

    internal void StopAll()
    {
        ResetWilds();
        _effects.Stop();
        _reels.Stop();
        _reelStop.Stop();
    }
}
