using System;
using System.Collections.Generic;
using DigitalDoll.Core.Acting;
using DigitalDoll.Core.Mascot;
using Godot;

namespace DigitalDoll.Character;

/// <summary>
/// Baked HS2 motions (<see cref="MotionLibrary"/>) played over the procedural layers: when
/// the library is installed the character stands with an HS2 idle loop, now and then plays
/// a short HS2 action, and shows strong feelings with HS2 emotion loops. Walking, being
/// carried, falling, gestures and getting changed stay procedural; the motion layer fades
/// out for them and back in afterwards.
/// </summary>
public sealed partial class ProceduralAnimator
{
    private const float MotionFade = 0.45f;

    private MotionLibrary _library = MotionLibrary.Empty;
    private Playing? _motionNow, _motionBefore;
    private float _motionMix = 1f, _motionLayer;
    private float _motionFidgetTimer = 12f;
    private string? _requestedMotion;
    private bool _requestedByPose;
    private readonly List<string> _idleFidgets = new();
    private Quaternion[] _sample = Array.Empty<Quaternion>();

    private sealed class Playing
    {
        public required MotionInfo Info;
        public required HsMotion Clip;
        public float Time;
        /// <summary>Played once, then back to the idle loop.</summary>
        public bool Once;
    }

    /// <summary>The baked motions; empty keeps every motion procedural.</summary>
    public MotionLibrary Motions
    {
        get => _library;
        set
        {
            _library = value;
            _motionNow = _motionBefore = null;
            PickIdleSet();
        }
    }

    /// <summary>The standing loop (an id in <see cref="Motions"/>), by default a cheerful one.</summary>
    public string IdleMotion { get; set; } = "0_0_61";

    /// <summary>Plays a motion now: loops hold until another starts, one-shots return to idle.</summary>
    public bool PlayMotion(string id, bool once = false)
    {
        if (_library.Find(id) is not MotionInfo info || _library.Get(info) is not HsMotion clip)
            return false;
        _requestedMotion = id;
        Start(info, clip, once || !info.Loop);
        return true;
    }

    /// <summary>Stops a motion asked for with <see cref="PlayMotion"/>.</summary>
    public void StopMotion() => _requestedMotion = null;

    /// <summary>Holds a motion for the Pose behaviour; let go when the pose ends.</summary>
    private void HoldMotion(string id)
    {
        // Asked for every frame while posing: start it once (a one-shot is not restarted).
        if (_heldMotion == id)
            return;
        _heldMotion = id;
        _requestedByPose = PlayMotion(id);
    }

    private string? _heldMotion;

    public string? CurrentMotion => _motionNow?.Info.Id;

    private void PickIdleSet()
    {
        _idleFidgets.Clear();
        if (_library.IsEmpty)
            return;
        var idle = _library.Find(IdleMotion);
        string personality = idle != null && idle.Name.Contains('：') ? idle.Name[..idle.Name.IndexOf('：')] : "";
        foreach (var m in _library.All)
        {
            bool own = personality.Length > 0 && m.Name.StartsWith(personality + "：", StringComparison.Ordinal)
                && (m.Name.EndsWith("放置", StringComparison.Ordinal) || m.Name.EndsWith("考える", StringComparison.Ordinal));
            bool shared = m.Group == "キャラ" && m.Category == "感情" && (m.Name is "あくび" or "クスクス" or "もじもじ");
            if (own || shared)
                _idleFidgets.Add(m.Id);
        }
    }

    private void Start(MotionInfo info, HsMotion clip, bool once)
    {
        if (_motionNow != null && _motionNow.Info.Id == info.Id && !once)
            return;
        _motionBefore = _motionNow;
        _motionNow = new Playing { Info = info, Clip = clip, Once = once };
        _motionMix = _motionBefore == null ? 1f : 0f;
    }

    /// <summary>The HS2 emotion loop for a strong feeling (キャラ2 / 感情), if any.</summary>
    private string? EmotionMotion(Emotion emotion) => emotion switch
    {
        Emotion.Happy or Emotion.Relaxed => "19_2_0",
        Emotion.Angry => "19_2_10",
        Emotion.Sad or Emotion.Worried => "19_2_20",
        Emotion.Shy => "19_2_30",
        Emotion.Surprised => "0_2_6",
        _ => null,
    };

    private void AdvanceMotion(float dt, MascotState state)
    {
        if (_library.IsEmpty)
        {
            _motionLayer = 0f;
            return;
        }

        if (state != MascotState.Pose)
            _heldMotion = null;
        if (_requestedByPose && state != MascotState.Pose)
        {
            _requestedByPose = false;
            _requestedMotion = null;
        }
        bool standing = state is MascotState.Idle or MascotState.Pose;
        bool free = _gesture == null && _dressWeight < 0.01f && (_pose < 0.01f || _requestedMotion != null);
        Ease(ref _motionLayer, standing && free ? 1f : 0f, dt, 5f);

        if (standing && free)
            ChooseMotion(dt);

        if (_motionNow != null)
        {
            _motionNow.Time += dt;
            if (_motionNow.Once && _motionNow.Time >= _motionNow.Clip.Length)
            {
                if (_requestedMotion == _motionNow.Info.Id)
                    _requestedMotion = null;
                StartIdle();
            }
        }
        if (_motionBefore != null)
        {
            _motionBefore.Time += dt;
            _motionMix = MathF.Min(1f, _motionMix + dt / MotionFade);
            if (_motionMix >= 1f)
                _motionBefore = null;
        }
    }

    private void ChooseMotion(float dt)
    {
        if (_requestedMotion != null)
            return;
        if (_emotionLevel > 0.5f && EmotionMotion(_emotion) is string feeling)
        {
            if (_motionNow?.Info.Id != feeling && _library.Find(feeling) is MotionInfo info && _library.Get(info) is HsMotion clip)
                Start(info, clip, once: !info.Loop);
            return;
        }
        if (_motionNow == null || (!_motionNow.Once && _motionNow.Info.Id != IdleMotion))
        {
            StartIdle();
            return;
        }
        // Now and then something small: thinking, a yawn, a giggle.
        if (!Fidgets || Talking || Petted || _motionNow.Once || _idleFidgets.Count == 0)
            return;
        _motionFidgetTimer -= dt;
        if (_motionFidgetTimer > 0f)
            return;
        _motionFidgetTimer = 12f + 14f * (float)_random.NextDouble();
        string id = _idleFidgets[_random.Next(_idleFidgets.Count)];
        if (_library.Find(id) is MotionInfo pick && _library.Get(pick) is HsMotion fidget)
            Start(pick, fidget, once: true);
    }

    private void StartIdle()
    {
        if (_library.Find(IdleMotion) is MotionInfo info && _library.Get(info) is HsMotion clip)
            Start(info, clip, once: false);
        else if (_motionNow?.Once == true)
            _motionNow = null;
    }

    /// <summary>The motion layer is playing (procedural fidgets wait).</summary>
    private bool MotionActive => _motionLayer > 0.01f;

    private void PoseMotion()
    {
        if (_motionNow == null || _motionLayer <= 0.001f)
            return;
        float layer = _motionLayer * _motionLayer * (3f - 2f * _motionLayer);
        _rig.SetMotionWeight(layer);
        if (_motionBefore != null)
            Mix(_motionBefore, 1f);
        float mix = _motionBefore == null ? 1f : _motionMix * _motionMix * (3f - 2f * _motionMix);
        Mix(_motionNow, mix);
    }

    private void Mix(Playing playing, float mix)
    {
        var clip = playing.Clip;
        if (_sample.Length < clip.Bones.Length)
            _sample = new Quaternion[clip.Bones.Length];
        float time = playing.Once ? MathF.Min(playing.Time, clip.Length) : playing.Time;
        clip.Sample(time, _sample, out var hips);
        _rig.MixMotion(clip.Bones, _sample, hips, mix);
    }
}
