using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DigitalDoll.Core.Acting;

/// <summary>One outfit: the same character as its own VRM file.</summary>
/// <param name="Id">ASCII id used in performance tags (<c>wear_&lt;id&gt;</c>).</param>
/// <param name="Name">What the user and the AI call it ("運動服").</param>
/// <param name="Aliases">Other words that name it.</param>
public sealed record Outfit(string Id, string Name, string Path, IReadOnlyList<string> Aliases)
{
    public string Action => Wardrobe.WearPrefix + Id;

    /// <summary>Every word that names this outfit, longest first.</summary>
    public IEnumerable<string> Words =>
        new[] { Name, Id, Id.Replace('_', ' ') }.Concat(Aliases)
            .Where(w => w.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(w => w.Length);
}

/// <summary>
/// The outfits a character can change into: one VRM per outfit in a folder, named in an
/// optional <c>outfits.json</c> ({"tracksuit": {"name": "運動服", "aliases": ["jersey"]}})
/// or by the file name. The AI changes clothes with a <c>wear_&lt;id&gt;</c> action
/// (<c>change_outfit</c> picks another one), and requests like "換上運動服" are recognised
/// directly by <see cref="Match"/>.
/// </summary>
public sealed partial class Wardrobe
{
    public const string WearPrefix = "wear_";
    public const string ChangeAction = "change_outfit";
    public const string ManifestName = "outfits.json";

    public static readonly Wardrobe Empty = new(Array.Empty<Outfit>());

    private static readonly string[] ChangeWords =
    {
        "換", "穿", "改穿", "換上", "換成", "換穿", "換回", "穿上", "穿回", "試穿",
        "wear", "put on", "change into", "change to", "switch to", "dress in", "dress up",
    };

    private static readonly string[] AnyOutfitWords =
    {
        "換衣服", "換套衣服", "換件衣服", "換一套", "換一件", "換裝", "換個造型", "換別的衣服", "換套",
        "change clothes", "change your clothes", "change outfit", "change your outfit", "another outfit", "something else to wear",
    };

    public Wardrobe(IReadOnlyList<Outfit> outfits) => Outfits = outfits;

    public IReadOnlyList<Outfit> Outfits { get; }
    public bool IsEmpty => Outfits.Count == 0;

    public Outfit? Find(string idOrAction)
    {
        string id = idOrAction.StartsWith(WearPrefix, StringComparison.OrdinalIgnoreCase) ? idOrAction[WearPrefix.Length..] : idOrAction;
        return Outfits.FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The outfit after <paramref name="currentId"/> (the first when there is none).</summary>
    public Outfit? Next(string? currentId)
    {
        if (IsEmpty)
            return null;
        int at = currentId == null ? -1 : Outfits.ToList().FindIndex(o => string.Equals(o.Id, currentId, StringComparison.OrdinalIgnoreCase));
        return Outfits[(at + 1) % Outfits.Count];
    }

    /// <summary>The outfit an action asks for: <c>wear_x</c>, or the next one for <c>change_outfit</c>.</summary>
    public Outfit? ForAction(string action, string? currentId)
    {
        action = action.Trim().ToLowerInvariant();
        if (action == ChangeAction)
            return Next(currentId);
        return action.StartsWith(WearPrefix, StringComparison.Ordinal) ? Find(action) : null;
    }

    /// <summary>True for <c>wear_&lt;id&gt;</c> and <c>change_outfit</c>: tag words that change clothes.</summary>
    public static bool IsOutfitAction(string word)
    {
        word = word.Trim().ToLowerInvariant();
        return word == ChangeAction || (word.StartsWith(WearPrefix, StringComparison.Ordinal) && word.Length > WearPrefix.Length && IdShape().IsMatch(word[WearPrefix.Length..]));
    }

    /// <summary>
    /// A request to change clothes in the user's words: "換上運動服" → the tracksuit,
    /// "換件衣服" → the next outfit. Null when the text asks for no change.
    /// </summary>
    public Outfit? Match(string userText, string? currentId)
    {
        if (IsEmpty)
            return null;
        var s = userText.Trim().ToLowerInvariant();
        if (s.Length == 0 || s.Length > 60)
            return null;

        bool asksToChange = ChangeWords.Any(w => s.Contains(w, StringComparison.Ordinal));
        if (asksToChange)
        {
            Outfit? best = null;
            int bestLength = 0;
            foreach (var outfit in Outfits)
            {
                foreach (var word in outfit.Words)
                {
                    if (word.Length > bestLength && s.Contains(word.ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        best = outfit;
                        bestLength = word.Length;
                    }
                }
            }
            if (best != null)
                return best;
        }
        return AnyOutfitWords.Any(w => s.Contains(w, StringComparison.Ordinal)) ? Next(currentId) : null;
    }

    /// <summary>
    /// Reads a wardrobe folder: every <c>.vrm</c> file is an outfit, its id from the file
    /// name (lower case; anything but letters, digits and '_' becomes '_') and its name
    /// from <c>outfits.json</c> when listed there.
    /// </summary>
    public static Wardrobe Load(string folder)
    {
        if (!Directory.Exists(folder))
            return Empty;
        var manifest = ReadManifest(Path.Combine(folder, ManifestName));
        var files = Directory.GetFiles(folder, "*.vrm").OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
        return FromFiles(files, manifest);
    }

    public sealed record Entry(string? Name, IReadOnlyList<string> Aliases, int Order);

    public static Wardrobe FromFiles(IEnumerable<string> files, IReadOnlyDictionary<string, Entry> manifest)
    {
        var outfits = new List<Outfit>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            string stem = System.IO.Path.GetFileNameWithoutExtension(file);
            string id = ToId(stem);
            if (id.Length == 0)
                id = "outfit";
            string unique = id;
            for (int n = 2; !used.Add(unique); n++)
                unique = $"{id}_{n}";
            manifest.TryGetValue(stem, out var entry);
            if (entry == null)
                manifest.TryGetValue(unique, out entry);
            string name = !string.IsNullOrWhiteSpace(entry?.Name) ? entry!.Name!.Trim() : stem;
            outfits.Add(new Outfit(unique, name, file, entry?.Aliases ?? Array.Empty<string>()));
        }
        int Order(Outfit o) => manifest.TryGetValue(o.Id, out var e) ? e.Order : int.MaxValue;
        return new Wardrobe(outfits.OrderBy(Order).ToList());
    }

    public static IReadOnlyDictionary<string, Entry> ReadManifest(string path)
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
            return result;
        try
        {
            return ParseManifest(File.ReadAllText(path));
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return result;
        }
    }

    /// <summary>{"id": "名稱"} or {"id": {"name": "名稱", "aliases": ["…"]}}; the order is kept.</summary>
    public static IReadOnlyDictionary<string, Entry> ParseManifest(string json)
    {
        var result = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            return result;
        int order = 0;
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            string? name = null;
            var aliases = new List<string>();
            if (property.Value.ValueKind == JsonValueKind.String)
                name = property.Value.GetString();
            else if (property.Value.ValueKind == JsonValueKind.Object)
            {
                if (property.Value.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    name = n.GetString();
                if (property.Value.TryGetProperty("aliases", out var a) && a.ValueKind == JsonValueKind.Array)
                    aliases.AddRange(a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length > 0));
            }
            result[property.Name] = new Entry(name, aliases, order++);
        }
        return result;
    }

    /// <summary>"Track Suit-2" → "track_suit_2"; non-ASCII letters are dropped.</summary>
    public static string ToId(string text)
    {
        var id = NotId().Replace(text.Trim().ToLowerInvariant(), "_").Trim('_');
        return MultiUnderscore().Replace(id, "_");
    }

    [GeneratedRegex(@"^[a-z0-9_]+$")]
    private static partial Regex IdShape();

    [GeneratedRegex(@"[^a-z0-9_]+")]
    private static partial Regex NotId();

    [GeneratedRegex(@"_+")]
    private static partial Regex MultiUnderscore();
}
