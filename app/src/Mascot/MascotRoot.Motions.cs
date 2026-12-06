using System;
using System.Collections.Generic;
using System.Linq;
using DigitalDoll.Character;
using Godot;

namespace DigitalDoll.Mascot;

/// <summary>
/// The right-click menu's list of baked HS2 motions (<see cref="MotionLibrary"/>), grouped
/// by kind. Picking one holds it as a pose ("hs:&lt;id&gt;"): loops for a while, one-shots
/// once; sitting and lying ones get up afterwards.
/// </summary>
public partial class MascotRoot
{
    private const int MotionStopId = 100000;
    private const float MotionLoopSeconds = 30f;

    private static readonly Dictionary<string, string> MotionCategoryNames = new()
    {
        ["基本"] = "MOTION_CAT_BASIC", ["アクション"] = "MOTION_CAT_ACTION", ["感情"] = "MOTION_CAT_EMOTION",
        ["ポーズ"] = "MOTION_CAT_POSE", ["床"] = "MOTION_CAT_FLOOR", ["寝"] = "MOTION_CAT_LIE",
        ["椅子"] = "MOTION_CAT_CHAIR", ["椅子・机"] = "MOTION_CAT_DESK", ["飲食"] = "MOTION_CAT_EAT",
        ["遊戯"] = "MOTION_CAT_PLAY", ["採取"] = "MOTION_CAT_GATHER", ["歩く・走る"] = "MOTION_CAT_WALK",
        ["グラビア"] = "MOTION_CAT_GRAVURE", ["ダンス"] = "MOTION_CAT_DANCE",
    };

    private PopupMenu? _motionMenu;

    private MotionLibrary MotionLib => _motions ??= MotionLibrary.Load(ProjectSettings.GlobalizePath(MotionFolder));

    /// <summary>The motions submenu, or null when no motions are installed.</summary>
    private PopupMenu? BuildMotionMenu()
    {
        var library = MotionLib;
        if (library.IsEmpty)
            return null;
        _motionMenu = new PopupMenu { Name = "Motions" };
        _motionMenu.AddItem(Tr("MOTION_STOP"), MotionStopId);
        _motionMenu.AddSeparator();
        _motionMenu.IdPressed += id =>
        {
            if (id == MotionStopId)
                StopHeldMotion();
        };

        // One submenu per kind, in the order the kinds first appear.
        var kinds = library.All.Select(m => m.Category).Distinct().ToList();
        foreach (string kind in kinds)
        {
            var motions = library.All.Where(m => m.Category == kind).ToList();
            var sub = new PopupMenu { Name = "Motions_" + kinds.IndexOf(kind) };
            for (int i = 0; i < motions.Count; i++)
            {
                var m = motions[i];
                string label = m.Name.Trim();
                if (m.Group != "キャラ")
                    label += "  ·" + m.Group;
                sub.AddItem(label, i);
            }
            sub.IdPressed += id => PerformCommand("hs:" + motions[(int)id].Id);
            string title = MotionCategoryNames.TryGetValue(kind, out var key) ? Tr(key) : kind;
            _motionMenu.AddSubmenuNodeItem($"{title} ({motions.Count})", sub);
        }
        return _motionMenu;
    }

    /// <summary>Plays a baked motion as a pose; false when there is no such motion.</summary>
    private bool HoldMotion(string id)
    {
        if (_brain == null || MotionLib.Find(id) is not MotionInfo info)
            return false;
        bool grounded = info.Category is "床" or "寝" or "椅子" or "椅子・机"
            || info.Name.StartsWith("座り", StringComparison.Ordinal) || info.Name.StartsWith("寝", StringComparison.Ordinal)
            || info.Name.StartsWith("椅子", StringComparison.Ordinal);
        float seconds = info.Loop ? MotionLoopSeconds : MathF.Max(1f, info.Length);
        _brain.StrikePose(grounded, seconds, "hs:" + id);
        return true;
    }

    private void StopHeldMotion()
    {
        if (_brain?.State == Core.Mascot.MascotState.Pose && _brain.PoseId?.StartsWith("hs:", StringComparison.Ordinal) == true)
            _brain.GetUp();
        (_animator as ProceduralAnimator)?.StopMotion();
    }
}
