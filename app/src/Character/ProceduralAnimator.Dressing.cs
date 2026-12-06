using System;
using DigitalDoll.Core.Acting;
using Godot;

namespace DigitalDoll.Character;

/// <summary>A step of getting changed, acted out by <see cref="ProceduralAnimator.PlayDress"/>.</summary>
public enum DressMove
{
    /// <summary>Hands cross to the hem and pull the top up over the head.</summary>
    TopOff,

    /// <summary>Thumbs in the waist, bend down pushing the skirt or trousers to the ankles, step out.</summary>
    BottomOff,

    /// <summary>Step into it, then pull it up from the knees to the waist.</summary>
    BottomOn,

    /// <summary>Arms up into it over the head, then tug the hem down.</summary>
    TopOn,
}

/// <summary>
/// Getting changed: hand-made motions for taking clothes off and putting them on. Each runs
/// for a set time; the wardrobe hides or shows the garment at <see cref="DressSwapPoint"/>,
/// when the hands carry it out of sight (over the head, down at the feet).
/// </summary>
public sealed partial class ProceduralAnimator
{
    private DressMove _dressMove;
    private float _dressTime = -1f, _dressLength = 1f;

    /// <summary>Starts a dressing step lasting <paramref name="seconds"/>; gestures and fidgets stop.</summary>
    public void PlayDress(DressMove move, float seconds)
    {
        StopGestures();
        _dressMove = move;
        _dressLength = MathF.Max(0.5f, seconds);
        _dressTime = 0f;
    }

    /// <summary>Stops getting changed (the motion eases out).</summary>
    public void StopDress() => _dressTime = -1f;

    /// <summary>Playing a dressing step now.</summary>
    public bool Dressing => _dressTime >= 0f && _dressTime < _dressLength;

    /// <summary>The fraction of a step at which the garment comes off or goes on.</summary>
    public static float DressSwapPoint(DressMove move) => move switch
    {
        DressMove.TopOff => 0.58f,
        DressMove.BottomOff => 0.5f,
        DressMove.BottomOn => 0.42f,
        DressMove.TopOn => 0.36f,
        _ => 0.5f,
    };

    private float _dressWeight;

    private void AdvanceDress(float dt)
    {
        if (_dressTime >= 0f)
        {
            _dressTime += dt;
            if (_dressTime >= _dressLength)
                _dressTime = -1f;
        }
        // Each step starts and ends standing, so consecutive steps join up; the weight only
        // eases at the very start and end of the whole change.
        Ease(ref _dressWeight, _dressTime >= 0f ? 1f : 0f, dt, 6f);
    }

    private void PoseDress()
    {
        float w = _dressWeight * Allowance(GestureReach.Whole);
        if (w <= 0.001f || _dressTime < 0f)
            return;
        float u = Mathf.Clamp(_dressTime / _dressLength, 0f, 1f);
        var left = _rig.Left;
        var up = _rig.Up;

        // Piecewise keys: s(a, b) rises 0 → 1 between phases a and b.
        static float S(float u, float a, float b) => Smooth(Mathf.Clamp((u - a) / (b - a), 0f, 1f));

        switch (_dressMove)
        {
            case DressMove.TopOff:
            {
                // Reach across to the hem (0–.25), lift it up past the face and over the head
                // (.25–.6), drop it and let the arms fall (.65–1).
                float grab = S(u, 0f, 0.22f) * (1f - S(u, 0.7f, 0.95f));
                float lift = S(u, 0.25f, 0.6f) * (1f - S(u, 0.62f, 0.9f));
                float duck = MathF.Sin(MathF.PI * Mathf.Clamp((u - 0.3f) / 0.35f, 0f, 1f));
                for (int side = -1; side <= 1; side += 2)
                    // Crossed at the hem → hands together above the head, elbows bent as they pull.
                    Arm(side, 0.1f * grab * (1f - lift), Mathf.Lerp(0.5f * grab, 2.65f, lift), Mathf.Lerp(1.15f * grab, 0.75f, lift), Mathf.Lerp(0.85f * grab, 0.45f, lift), 0f, w);
                Head(0.25f * duck * w, 0f, 0f);
                _rig.Rotate("Spine", left, (0.12f * grab - 0.1f * lift) * w);
                _rig.Rotate("Chest", left, 0.08f * duck * w);
                // A little shake of the head and hair once it is off.
                float toss = MathF.Sin(MathF.PI * Mathf.Clamp((u - 0.68f) / 0.25f, 0f, 1f));
                Head(-0.08f * toss * w, 0.18f * MathF.Sin(u * 40f) * toss * w, 0f);
                break;
            }
            case DressMove.BottomOff:
            case DressMove.BottomOn:
            {
                bool off = _dressMove == DressMove.BottomOff;
                // Off: hands at the waist (0–.15), bend pushing it down to the ankles (.15–.5),
                // step out of it one foot then the other (.5–.8), stand up (.8–1).
                // On: bend down (0–.2), step in (.2–.45), pull it up to the waist (.45–.8), smooth it (.8–1).
                float bend, hands, stepA, stepB, waist;
                if (off)
                {
                    waist = S(u, 0f, 0.15f);
                    bend = S(u, 0.15f, 0.5f) * (1f - S(u, 0.8f, 1f));
                    stepA = MathF.Sin(MathF.PI * Mathf.Clamp((u - 0.5f) / 0.15f, 0f, 1f));
                    stepB = MathF.Sin(MathF.PI * Mathf.Clamp((u - 0.65f) / 0.15f, 0f, 1f));
                    hands = bend;
                }
                else
                {
                    bend = S(u, 0f, 0.2f) * (1f - S(u, 0.45f, 0.8f));
                    stepA = MathF.Sin(MathF.PI * Mathf.Clamp((u - 0.2f) / 0.12f, 0f, 1f));
                    stepB = MathF.Sin(MathF.PI * Mathf.Clamp((u - 0.32f) / 0.12f, 0f, 1f));
                    hands = bend;
                    waist = S(u, 0.45f, 0.75f) * (1f - S(u, 0.85f, 1f));
                }
                // Folding at the hips with soft knees.
                _rig.Rotate("Spine", left, 0.75f * bend * w);
                _rig.Rotate("Chest", left, 0.35f * bend * w);
                _rig.Rotate("LeftUpperLeg", left, -0.5f * bend * w);
                _rig.Rotate("RightUpperLeg", left, -0.5f * bend * w);
                _rig.Rotate("LeftLowerLeg", left, 0.85f * bend * w);
                _rig.Rotate("RightLowerLeg", left, 0.85f * bend * w);
                _rig.OffsetHips(up * (-0.12f * _legScale * bend * w));
                Head(-0.1f * bend * w, 0f, 0f);
                // Hands: at the hips (thumbs in the waistband), then down along the legs.
                for (int side = -1; side <= 1; side += 2)
                    Arm(side, 0.3f * waist * (1f - hands), 0.1f * waist + 1.0f * hands, 1.25f * waist * (1f - hands) + 0.2f * hands, 0.25f * waist + 0.15f * hands, 0f, w);
                // Stepping out of (or into) it: lift a knee, one foot then the other.
                _rig.Rotate("RightUpperLeg", left, -0.6f * stepA * w);
                _rig.Rotate("RightLowerLeg", left, 1.0f * stepA * w);
                _rig.Rotate("LeftUpperLeg", left, -0.6f * stepB * w);
                _rig.Rotate("LeftLowerLeg", left, 1.0f * stepB * w);
                _rig.OffsetHips(left * (0.03f * _legScale * (stepA - stepB) * w));
                break;
            }
            case DressMove.TopOn:
            {
                // Arms up into it (0–.35), pull it down over the head (.35–.65), tug the hem
                // and smooth it (.65–1).
                float raise = S(u, 0f, 0.3f) * (1f - S(u, 0.38f, 0.65f));
                float tug = S(u, 0.55f, 0.72f) * (1f - S(u, 0.85f, 1f));
                float duck = MathF.Sin(MathF.PI * Mathf.Clamp((u - 0.28f) / 0.3f, 0f, 1f));
                for (int side = -1; side <= 1; side += 2)
                    // Hands together above the head, then at the hem in front.
                    Arm(side, 0.1f * tug, 2.65f * raise + 0.45f * tug, 0.75f * raise + 1.0f * tug, 0.45f * raise + 0.45f * tug, 0f, w);
                Head(0.2f * duck * w, 0f, 0f);
                _rig.Rotate("Spine", left, (-0.08f * raise + 0.08f * tug) * w);
                // A look down at the new clothes.
                Head(0.3f * tug * w, 0f, 0f);
                break;
            }
        }
    }
}
