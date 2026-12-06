using System.Collections.Generic;
using Godot;

namespace DigitalDoll.Character;

/// <summary>
/// Poses a VRM humanoid skeleton with rotations expressed in the character's own
/// frame (left / up / forward), so the same procedural animation works on every
/// model regardless of how its bones are oriented.
/// </summary>
public sealed class HumanoidRig
{
    public static readonly string[] AnimatedBones =
    {
        "Hips", "Spine", "Chest", "UpperChest", "Neck", "Head",
        "LeftShoulder", "LeftUpperArm", "LeftLowerArm", "LeftHand",
        "RightShoulder", "RightUpperArm", "RightLowerArm", "RightHand",
        "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "LeftToes",
        "RightUpperLeg", "RightLowerLeg", "RightFoot", "RightToes",
    };

    private readonly Dictionary<string, int> _bones = new();
    private readonly Dictionary<int, Quaternion> _pending = new();
    private readonly Vector3 _hipsRestPosition;
    private readonly Basis _hipsParentRestInverse = Basis.Identity;
    private Vector3 _hipsOffset;

    // A baked motion (see HsMotion) blended over the procedural pose: skeleton-space turns
    // by bone index, and every bone a motion has touched (reset to rest once it lets go).
    private readonly Dictionary<string, int> _anyBone = new();
    private readonly Dictionary<int, Quaternion> _motion = new();
    private readonly HashSet<int> _motionTouched = new();
    private Vector3 _motionHips;
    private float _motionWeight;

    private HumanoidRig(Skeleton3D skeleton)
    {
        Skeleton = skeleton;
        foreach (var name in AnimatedBones)
        {
            int index = skeleton.FindBone(name);
            if (index >= 0)
                _bones[name] = index;
        }

        Up = Vector3.Up;
        var left = BoneRestPosition("LeftUpperLeg") - BoneRestPosition("RightUpperLeg");
        left.Y = 0f;
        Left = left.LengthSquared() > 1e-8f ? left.Normalized() : Vector3.Right;
        Forward = Left.Cross(Up).Normalized();

        if (_bones.TryGetValue("Hips", out int hips))
        {
            _hipsRestPosition = skeleton.GetBoneRest(hips).Origin;
            int parent = skeleton.GetBoneParent(hips);
            if (parent >= 0)
                _hipsParentRestInverse = skeleton.GetBoneGlobalRest(parent).Basis.Inverse();
        }

        // T-pose models hold the arms level; A-pose models (MakeHuman) already lower them.
        var arm = BoneRestPosition("LeftLowerArm") - BoneRestPosition("LeftUpperArm");
        ArmDroop = arm.LengthSquared() > 1e-8f ? Mathf.Atan2(-arm.Y, new Vector2(arm.X, arm.Z).Length()) : 0f;

        LeftElbowHinge = Hinge("LeftLowerArm", "LeftHand");
        RightElbowHinge = Hinge("RightLowerArm", "RightHand");

        float footY = Mathf.Min(BoneRestPosition("LeftFoot").Y, BoneRestPosition("RightFoot").Y);
        HipHeight = BoneRestPosition("Hips").Y;
        float headY = BoneRestPosition("Head").Y;
        // The head bone sits around the jaw; the crown is roughly 0.2 m above it on an adult.
        Height = Mathf.Max(headY - footY, 0.3f) * 1.14f;
        FootHeight = footY;
    }

    public Skeleton3D Skeleton { get; }

    /// <summary>Character axes in skeleton space.</summary>
    public Vector3 Left { get; }
    public Vector3 Up { get; }
    public Vector3 Forward { get; }

    /// <summary>Approximate standing height in skeleton units (metres for VRM).</summary>
    public float Height { get; }

    /// <summary>How far the rest pose's upper arms already point below horizontal (radians).</summary>
    public float ArmDroop { get; }

    /// <summary>
    /// Elbow axes in the rest frame: a positive rotation about them bends the forearm
    /// forward, whether the rest pose holds the arms level (T) or lowered (A).
    /// </summary>
    public Vector3 LeftElbowHinge { get; }
    public Vector3 RightElbowHinge { get; }

    /// <summary>Rest height of the hips above the skeleton origin (the floor).</summary>
    public float HipHeight { get; }

    /// <summary>Rest height of the ankle above the skeleton origin.</summary>
    public float FootHeight { get; }

    public static HumanoidRig? Create(Node root)
    {
        var skeleton = FindSkeleton(root);
        if (skeleton == null || skeleton.FindBone("Hips") < 0)
            return null;
        return new HumanoidRig(skeleton);
    }

    public bool Has(string bone) => _bones.ContainsKey(bone);

    /// <summary>Starts a new pose; every bone is reset to rest when <see cref="Commit"/> runs.</summary>
    public void Begin()
    {
        _pending.Clear();
        _hipsOffset = Vector3.Zero;
        _motion.Clear();
        _motionWeight = 0f;
        _motionHips = Vector3.Zero;
    }

    /// <summary>How much of the motion set with <see cref="MixMotion"/> replaces this frame's pose (0–1).</summary>
    public void SetMotionWeight(float weight) => _motionWeight = Mathf.Clamp(weight, 0f, 1f);

    /// <summary>
    /// Mixes a sampled motion into this frame's motion by <paramref name="mix"/> (1 replaces
    /// what earlier calls set; less crossfades from it). Rotations are in the character
    /// frame, per name in <paramref name="bones"/>; bones the model lacks are skipped.
    /// <paramref name="hips"/> is the hips offset for a character 1.55 m tall, scaled here.
    /// </summary>
    public void MixMotion(string[] bones, Quaternion[] rotations, Vector3 hips, float mix)
    {
        var m = new Basis(Left, Up, Forward);
        var mt = m.Transposed();
        _mixed.Clear();
        for (int i = 0; i < bones.Length; i++)
        {
            int index = AnyBone(bones[i]);
            if (index < 0)
                continue;
            var turn = (m * new Basis(rotations[i]) * mt).GetRotationQuaternion();
            _motion[index] = _motion.TryGetValue(index, out var before) ? before.Slerp(turn, mix) : Quaternion.Identity.Slerp(turn, mix);
            _motionTouched.Add(index);
            _mixed.Add(index);
        }
        // Bones the earlier motion turned and this one does not: toward rest.
        foreach (var index in new List<int>(_motion.Keys))
            if (!_mixed.Contains(index))
                _motion[index] = _motion[index].Slerp(Quaternion.Identity, mix);
        var offset = (Left * hips.X + Up * hips.Y + Forward * hips.Z) * (Height / 1.55f);
        _motionHips = _motionHips.Lerp(offset, mix);
    }

    private readonly HashSet<int> _mixed = new();

    private int AnyBone(string name)
    {
        if (!_anyBone.TryGetValue(name, out int index))
            _anyBone[name] = index = Skeleton.FindBone(name);
        return index;
    }

    /// <summary>
    /// Rotates a bone about an axis given in the character frame. Calls are applied in
    /// order, and children follow their parent's rotation.
    /// </summary>
    public void Rotate(string bone, Vector3 axis, float radians)
    {
        if (radians == 0f || !_bones.TryGetValue(bone, out int index))
            return;
        var q = new Quaternion(axis.Normalized(), radians);
        _pending[index] = _pending.TryGetValue(index, out var existing) ? q * existing : q;
    }

    /// <summary>Moves the hips in skeleton space (bobbing, crouching).</summary>
    public void OffsetHips(Vector3 offset) => _hipsOffset += offset;

    public void Commit()
    {
        float w = _motionWeight;
        foreach (var (name, index) in _bones)
        {
            var world = _pending.TryGetValue(index, out var p) ? p : Quaternion.Identity;
            if (w > 0f)
                world = world.Slerp(_motion.TryGetValue(index, out var m) ? m : Quaternion.Identity, w);
            Pose(index, world);

            if (name == "Hips")
            {
                var offset = w > 0f ? _hipsOffset.Lerp(_motionHips, w) : _hipsOffset;
                Skeleton.SetBonePosePosition(index, _hipsRestPosition + _hipsParentRestInverse * offset);
            }
        }

        // Bones only motions move (fingers, twist and helper bones): posed by the motion,
        // back to rest when it fades.
        if (_motionTouched.Count == 0)
            return;
        var done = new List<int>();
        foreach (int index in _motionTouched)
        {
            if (_bones.ContainsValue(index))
                continue;
            var turn = w > 0f && _motion.TryGetValue(index, out var m) ? Quaternion.Identity.Slerp(m, w) : Quaternion.Identity;
            Pose(index, turn);
            if (w <= 0f)
                done.Add(index);
        }
        foreach (int index in done)
            _motionTouched.Remove(index);
    }

    private void Pose(int index, Quaternion world)
    {
        var rotation = Skeleton.GetBoneRest(index).Basis.GetRotationQuaternion();
        if (!world.IsEqualApprox(Quaternion.Identity))
        {
            var restGlobal = Skeleton.GetBoneGlobalRest(index).Basis.GetRotationQuaternion();
            rotation *= restGlobal.Inverse() * world * restGlobal;
        }
        Skeleton.SetBonePoseRotation(index, rotation.Normalized());
    }

    /// <summary>A bone's posed position in skeleton space (the origin when it is missing).</summary>
    public Vector3 BonePosition(string bone) =>
        _bones.TryGetValue(bone, out int index) ? Skeleton.GetBoneGlobalPose(index).Origin : Vector3.Zero;

    public Vector3 BoneGlobalPosition(string bone) =>
        _bones.TryGetValue(bone, out int index)
            ? Skeleton.GlobalTransform * Skeleton.GetBoneGlobalPose(index).Origin
            : Skeleton.GlobalPosition;

    private Vector3 Hinge(string from, string to)
    {
        var direction = BoneRestPosition(to) - BoneRestPosition(from);
        var hinge = direction.Cross(Forward);
        return hinge.LengthSquared() > 1e-10f ? hinge.Normalized() : Left;
    }

    private Vector3 BoneRestPosition(string bone)
    {
        int index = Skeleton.FindBone(bone);
        return index >= 0 ? Skeleton.GetBoneGlobalRest(index).Origin : Vector3.Zero;
    }

    private static Skeleton3D? FindSkeleton(Node root)
    {
        if (root is Skeleton3D skeleton)
            return skeleton;
        foreach (var child in root.GetChildren())
        {
            var found = FindSkeleton(child);
            if (found != null)
                return found;
        }
        return null;
    }
}
