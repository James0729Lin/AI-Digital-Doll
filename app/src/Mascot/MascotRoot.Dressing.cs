using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using DigitalDoll.Character;
using DigitalDoll.Core.Acting;
using DigitalDoll.Core.Mascot;
using Godot;

namespace DigitalDoll.Mascot;

/// <summary>
/// Getting changed garment by garment. Outfits exported with their clothes as separate
/// meshes (nodes named <c>slot_&lt;slot&gt;__…</c>: top, bot, inner_t, inner_b, gloves,
/// panst, socks, shoes, acs) are changed like a person would: the top comes off over the
/// head, the skirt is pushed down and stepped out of, and the new outfit goes on the
/// same way in reverse. Each garment disappears or appears at the moment the hands carry
/// it (<see cref="ProceduralAnimator.DressSwapPoint"/>). The body is the same in every
/// outfit, so the model is swapped while she stands in her underwear.
/// </summary>
public partial class MascotRoot
{
    private static readonly string[] TopSlots = { "top", "gloves", "acs" };
    private static readonly string[] BottomSlots = { "bot", "panst", "socks", "shoes" };

    private const float TopSeconds = 2.4f;
    private const float BottomSeconds = 3.0f;
    private const float PauseSeconds = 0.25f;

    private sealed record DressStep(DressMove Move, string[] Slots, bool AfterSwap);

    private readonly List<DressStep> _dressSteps = new();
    private int _dressStep = -1;
    private float _dressStepTime;
    private bool _dressStepApplied;
    private string[] _hiddenAfterSwap = Array.Empty<string>();
    private bool _keepModelHeight;

    private bool Undressing => _dressStep >= 0;

    /// <summary>Plans the change from what is worn now to <paramref name="outfit"/>; false when neither has garments to act with.</summary>
    private bool StartUndressing(Outfit outfit)
    {
        if (_body is not HumanBody || _animator is not ProceduralAnimator)
            return false;
        var from = SlotsOf(_body.Model);
        var to = OutfitSlots(outfit.Path);
        if (from.Count == 0 && to.Count == 0)
            return false;
        // Out of a standing pose first; a pose on the ground falls back to the twirl.
        if (_brain!.State == MascotState.Pose)
            _brain.GetUp();
        if (_brain.State is not (MascotState.Idle or MascotState.Walk or MascotState.Dance))
            return false;

        _dressSteps.Clear();
        string[] Present(HashSet<string> worn, IEnumerable<string> slots) => slots.Where(worn.Contains).ToArray();

        var offTop = Present(from, TopSlots);
        var offBottom = Present(from, BottomSlots);
        if (offTop.Length > 0) _dressSteps.Add(new DressStep(DressMove.TopOff, offTop, false));
        if (offBottom.Length > 0) _dressSteps.Add(new DressStep(DressMove.BottomOff, offBottom, false));
        // Underwear only changes hands when one of the two outfits has none.
        bool innerTopOff = from.Contains("inner_t") && !to.Contains("inner_t");
        bool innerBottomOff = from.Contains("inner_b") && !to.Contains("inner_b");
        if (innerTopOff) _dressSteps.Add(new DressStep(DressMove.TopOff, new[] { "inner_t" }, false));
        if (innerBottomOff) _dressSteps.Add(new DressStep(DressMove.BottomOff, new[] { "inner_b" }, false));

        bool innerBottomOn = to.Contains("inner_b") && !from.Contains("inner_b");
        bool innerTopOn = to.Contains("inner_t") && !from.Contains("inner_t");
        var onBottom = Present(to, BottomSlots);
        var onTop = Present(to, TopSlots);
        if (innerBottomOn) _dressSteps.Add(new DressStep(DressMove.BottomOn, new[] { "inner_b" }, true));
        if (innerTopOn) _dressSteps.Add(new DressStep(DressMove.TopOn, new[] { "inner_t" }, true));
        if (onBottom.Length > 0) _dressSteps.Add(new DressStep(DressMove.BottomOn, onBottom, true));
        if (onTop.Length > 0) _dressSteps.Add(new DressStep(DressMove.TopOn, onTop, true));

        if (_dressSteps.Count == 0)
            return false;
        _hiddenAfterSwap = _dressSteps.Where(s => s.AfterSwap).SelectMany(s => s.Slots).ToArray();
        // If nothing comes off first, the swap happens before the first step.
        _dressStep = 0;
        _dressStepTime = 0f;
        _dressStepApplied = false;
        float total = _dressSteps.Sum(s => Seconds(s.Move) + PauseSeconds);
        _brain!.Hold(total + 1.5f);
        _animator.StopGestures();
        _animator.Feel(Emotion.Happy, 0.5f, total);
        BeginDressStep();
        return true;
    }

    private static float Seconds(DressMove move) => move is DressMove.TopOff or DressMove.TopOn ? TopSeconds : BottomSeconds;

    private void BeginDressStep()
    {
        var step = _dressSteps[_dressStep];
        if (step.AfterSwap && (_dressStep == 0 || !_dressSteps[_dressStep - 1].AfterSwap))
        {
            // Everything that had to come off is off: put on the new outfit's model,
            // with the garments still to go on hidden.
            SwapOutfit();
            if (_pendingOutfit == null)
            {
                EndDressing();
                return;
            }
            if (_body != null)
                SetSlotsVisible(_body.Model, _hiddenAfterSwap, false);
        }
        (_animator as ProceduralAnimator)?.PlayDress(step.Move, Seconds(step.Move));
        _brain?.Hold(Seconds(step.Move) + 1.5f);
    }

    /// <summary>Advances the change; garments come off and go on at their moment.</summary>
    private void UpdateDressing(float dt)
    {
        if (!Undressing || _body == null)
            return;
        // Picked up or thrown mid-change: finish at once.
        if (_brain != null && _brain.State is not MascotState.Idle)
        {
            CompleteDressingNow();
            return;
        }
        var step = _dressSteps[_dressStep];
        float length = Seconds(step.Move);
        _dressStepTime += dt;
        if (!_dressStepApplied && _dressStepTime >= length * ProceduralAnimator.DressSwapPoint(step.Move))
        {
            _dressStepApplied = true;
            SetSlotsVisible(_body.Model, step.Slots, step.AfterSwap);
        }
        if (_dressStepTime < length + PauseSeconds)
            return;
        _dressStep++;
        _dressStepTime = 0f;
        _dressStepApplied = false;
        if (_dressStep >= _dressSteps.Count)
        {
            // Nothing went on afterwards (changing into nothing): swap now.
            if (_pendingOutfit != null && _dressSteps.All(s => !s.AfterSwap))
                SwapOutfit();
            EndDressing();
            FinishOutfit();
            return;
        }
        BeginDressStep();
    }

    /// <summary>Skips to the end: wearing the new outfit, fully dressed.</summary>
    private void CompleteDressingNow()
    {
        bool swapped = _pendingOutfit == null || _outfit == _pendingOutfit.Id;
        if (!swapped)
            SwapOutfit();
        else if (_body != null)
            SetSlotsVisible(_body.Model, _hiddenAfterSwap, true);
        EndDressing();
        _pendingOutfit = null;
    }

    private void EndDressing()
    {
        (_animator as ProceduralAnimator)?.StopDress();
        _dressStep = -1;
        _dressSteps.Clear();
    }

    /// <summary>The garment slots of a loaded model (from its node names).</summary>
    private static HashSet<string> SlotsOf(Node model)
    {
        var slots = new HashSet<string>();
        foreach (var node in model.FindChildren("slot_*", "", true, false))
            if (SlotName(node.Name) is string slot)
                slots.Add(slot);
        return slots;
    }

    private static string? SlotName(string nodeName)
    {
        if (!nodeName.StartsWith("slot_", StringComparison.Ordinal))
            return null;
        int end = nodeName.IndexOf("__", 5, StringComparison.Ordinal);
        return end > 5 ? nodeName.Substring(5, end - 5) : null;
    }

    private static void SetSlotsVisible(Node model, IReadOnlyCollection<string> slots, bool visible)
    {
        foreach (var node in model.FindChildren("slot_*", "", true, false))
            if (node is Node3D n && SlotName(node.Name) is string slot && slots.Contains(slot))
                n.Visible = visible;
    }

    /// <summary>The garment slots of a .vrm on disk, read from its glTF JSON without loading it.</summary>
    internal static HashSet<string> OutfitSlots(string path)
    {
        var slots = new HashSet<string>();
        try
        {
            using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
            if (file == null || file.Get32() != 0x46546C67)
                return slots;
            file.Get32();
            file.Get32();
            uint length = file.Get32();
            if (file.Get32() != 0x4E4F534A)
                return slots;
            string json = Encoding.UTF8.GetString(file.GetBuffer(length));
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("nodes", out var nodes))
                foreach (var node in nodes.EnumerateArray())
                    if (node.TryGetProperty("name", out var name) && SlotName(name.GetString() ?? "") is string slot)
                        slots.Add(slot);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Could not read the garments of {path}: {e.Message}");
        }
        return slots;
    }
}
