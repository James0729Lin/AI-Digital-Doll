using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Godot;

namespace DigitalDoll.Character;

/// <summary>
/// A motion baked from an HS2 Studio animation (.hsm, written by HS2VrmExport). Per frame
/// and bone it holds W: the bone's turn against its parent's posed frame, measured from the
/// rest (T) pose and written in the character frame (left, up, forward); posing every bone
/// as (W of its ancestors … W) · rest reproduces the animation on any import of the model,
/// whatever its bone axes. The hips also carry their offset from rest in metres.
/// </summary>
public sealed class HsMotion
{
    public required string[] Bones { get; init; }
    public float Fps { get; init; }
    public int Frames { get; init; }
    public bool Loop { get; init; }

    /// <summary>Frames × bones rotations, in the character frame (x = left, y = up, z = forward).</summary>
    public required Quaternion[] Rotations { get; init; }
    public required Vector3[] Hips { get; init; }

    public float Length => Frames <= 1 ? 0f : (Loop ? Frames : Frames - 1) / Fps;

    public static HsMotion Load(string path)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read)
            ?? throw new IOException($"Cannot open {path}");
        var bytes = file.GetBuffer((long)file.GetLength());
        using var gz = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var br = new BinaryReader(gz, Encoding.UTF8);
        if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "HSM1")
            throw new InvalidDataException($"{path} is not a motion file");
        float fps = br.ReadSingle();
        int frames = br.ReadInt32();
        bool loop = br.ReadBoolean();
        int count = br.ReadInt32();
        var bones = new string[count];
        for (int i = 0; i < count; i++)
            bones[i] = br.ReadString();
        var rotations = new Quaternion[frames * count];
        var hips = new Vector3[frames];
        for (int f = 0; f < frames; f++)
        {
            for (int b = 0; b < count; b++)
            {
                float x = br.ReadInt16() / 32767f, y = br.ReadInt16() / 32767f, z = br.ReadInt16() / 32767f, w = br.ReadInt16() / 32767f;
                rotations[f * count + b] = new Quaternion(x, y, z, w).Normalized();
            }
            hips[f] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
        }
        return new HsMotion { Bones = bones, Fps = fps, Frames = frames, Loop = loop, Rotations = rotations, Hips = hips };
    }

    /// <summary>Bone rotations and hips offset at <paramref name="time"/> seconds (looped or held at the end).</summary>
    public void Sample(float time, Quaternion[] into, out Vector3 hips)
    {
        int n = Bones.Length;
        if (Frames <= 1)
        {
            Array.Copy(Rotations, into, n);
            hips = Hips[0];
            return;
        }
        float f = time * Fps;
        int a, b;
        float t;
        if (Loop)
        {
            f %= Frames;
            if (f < 0f) f += Frames;
            a = (int)f;
            b = (a + 1) % Frames;
            t = f - a;
        }
        else
        {
            f = Mathf.Clamp(f, 0f, Frames - 1);
            a = Math.Min((int)f, Frames - 2);
            b = a + 1;
            t = f - a;
        }
        for (int i = 0; i < n; i++)
            into[i] = Rotations[a * n + i].Slerp(Rotations[b * n + i], t);
        hips = Hips[a].Lerp(Hips[b], t);
    }
}

/// <summary>One entry of the motion library's index (motions.json).</summary>
public sealed record MotionInfo(string Id, string Name, string Group, string Category, string File, float Length, bool Loop);

/// <summary>
/// The baked HS2 motions in <c>user://characters/motions</c>: the index, and clips loaded
/// on first use.
/// </summary>
public sealed class MotionLibrary
{
    private readonly string _folder;
    private readonly Dictionary<string, HsMotion?> _cache = new();

    public IReadOnlyList<MotionInfo> All { get; }

    private MotionLibrary(string folder, IReadOnlyList<MotionInfo> all)
    {
        _folder = folder;
        All = all;
    }

    public static readonly MotionLibrary Empty = new("", Array.Empty<MotionInfo>());

    public bool IsEmpty => All.Count == 0;

    public static MotionLibrary Load(string folder)
    {
        string index = Path.Combine(folder, "motions.json");
        if (!System.IO.File.Exists(index))
            return Empty;
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(index));
            var list = new List<MotionInfo>();
            foreach (var e in doc.RootElement.EnumerateArray())
                list.Add(new MotionInfo(
                    e.GetProperty("id").GetString() ?? "",
                    e.GetProperty("name").GetString() ?? "",
                    e.GetProperty("group").GetString() ?? "",
                    e.GetProperty("category").GetString() ?? "",
                    e.GetProperty("file").GetString() ?? "",
                    e.GetProperty("length").GetSingle(),
                    e.GetProperty("loop").GetBoolean()));
            return new MotionLibrary(folder, list);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Motion index {index} unreadable: {ex.Message}");
            return Empty;
        }
    }

    public MotionInfo? Find(string id) => All.FirstOrDefaultById(id);

    /// <summary>The clip, loaded once; null when its file is missing or broken.</summary>
    public HsMotion? Get(MotionInfo info)
    {
        if (_cache.TryGetValue(info.Id, out var cached))
            return cached;
        HsMotion? motion = null;
        try
        {
            motion = HsMotion.Load(Path.Combine(_folder, info.File));
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Motion {info.Id} ({info.Name}) failed to load: {ex.Message}");
        }
        _cache[info.Id] = motion;
        return motion;
    }

    /// <summary>Motions whose "group / category" starts with one of the prefixes.</summary>
    public List<MotionInfo> In(params string[] prefixes)
    {
        var list = new List<MotionInfo>();
        foreach (var m in All)
        {
            string key = m.Group + " / " + m.Category;
            foreach (var p in prefixes)
                if (key.StartsWith(p, StringComparison.Ordinal))
                {
                    list.Add(m);
                    break;
                }
        }
        return list;
    }
}

internal static class MotionInfoExtensions
{
    public static MotionInfo? FirstOrDefaultById(this IReadOnlyList<MotionInfo> list, string id)
    {
        foreach (var m in list)
            if (m.Id == id)
                return m;
        return null;
    }
}
