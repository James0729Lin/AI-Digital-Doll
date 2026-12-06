using System;
using DigitalDoll.Character;
using DigitalDoll.Core.Acting;
using DigitalDoll.Core.Mascot;
using Godot;

namespace DigitalDoll.Mascot;

/// <summary>
/// The wardrobe: outfits are the same character saved as separate VRM files in
/// <c>user://characters/outfits</c> (named in an optional <c>outfits.json</c>). Changing
/// clothes is acted out: she twirls once, the model is swapped while her back is turned,
/// and she finishes with a pose to show the new outfit off.
/// </summary>
public partial class MascotRoot
{
    private const string WardrobeFolder = "user://characters/outfits";
    private const float TwirlSeconds = 1.1f;

    /// <summary>Poses to show a new outfit off, picked at random.</summary>
    private static readonly string[] ShowOffPoses =
    {
        "hand_on_hip", "twist_open", "heart_chest", "gal_peace", "tiptoe_v", "hands_on_hips", "finger_frame", "look_back",
    };

    private Wardrobe _wardrobe = Wardrobe.Empty;
    private string? _outfit;
    private PopupMenu? _wardrobeMenu;

    private Outfit? _pendingOutfit;
    private float _twirlTime = -1f;
    private bool _twirlSwapped;

    /// <summary>The outfits on disk (read again whenever the menu opens).</summary>
    internal Wardrobe Wardrobe => _wardrobe;

    /// <summary>The id of the outfit worn, or null when the character is not from the wardrobe.</summary>
    internal string? OutfitId => _body is HumanBody ? _outfit : null;

    private static string WardrobePath => ProjectSettings.GlobalizePath(WardrobeFolder);

    private void LoadWardrobe()
    {
        DirAccess.MakeDirRecursiveAbsolute(WardrobePath);
        _wardrobe = Wardrobe.Load(WardrobePath);
    }

    /// <summary>Starts with the outfit worn last time, if it is still in the wardrobe.</summary>
    private bool LoadSavedOutfit(string? id)
    {
        if (id == null || _wardrobe.Find(id) is not Outfit outfit)
            return false;
        if (!LoadCharacter(outfit.Path, persist: false))
            return false;
        _outfit = outfit.Id;
        return true;
    }

    /// <summary>A wardrobe action from the chat: <c>wear_&lt;id&gt;</c> or <c>change_outfit</c>.</summary>
    private void Wear(string action)
    {
        _wardrobe = Wardrobe.Load(WardrobePath);
        if (_wardrobe.ForAction(action, OutfitId) is Outfit outfit)
            ChangeOutfit(outfit);
        else
            _animator?.Play(_director.Vary(Gesture.Shrug), now: true);
    }

    /// <summary>Changes into an outfit, acted out (see the class summary).</summary>
    internal void ChangeOutfit(Outfit outfit)
    {
        if (_brain == null || _animator == null || _pendingOutfit != null)
            return;
        if (AnimalSpecies != null)
            return;
        if (outfit.Id == OutfitId)
        {
            // Already wearing it.
            _animator.Feel(Emotion.Happy, 0.6f, 2f);
            _animator.Play(_director.Vary(Gesture.Tilt), now: true);
            return;
        }

        _pendingOutfit = outfit;
        bool canTwirl = _brain.State is MascotState.Idle or MascotState.Walk or MascotState.Pose or MascotState.Dance;
        if (!canTwirl || _snapshot != null)
        {
            SwapOutfit();
            FinishOutfit();
            return;
        }
        // Outfits exported garment by garment are changed one piece at a time.
        if (StartUndressing(outfit))
            return;
        _twirlTime = 0f;
        _twirlSwapped = false;
        _brain.Hold(TwirlSeconds + 1f);
        _animator.StopGestures();
        _animator.Feel(Emotion.Happy, 0.8f, 3f);
        _animator.Play(_director.Vary(Gesture.Hop, 0.6f), now: true);
    }

    /// <summary>Advances the twirl; the extra turn it adds to the character's yaw.</summary>
    private float UpdateTwirl(float dt)
    {
        if (_twirlTime < 0f)
            return 0f;
        _twirlTime += dt;
        float t = Mathf.Clamp(_twirlTime / TwirlSeconds, 0f, 1f);
        // Eased in and out: one full turn.
        float angle = Mathf.Tau * t * t * (3f - 2f * t);
        if (!_twirlSwapped && t >= 0.5f)
        {
            _twirlSwapped = true;
            SwapOutfit();
        }
        if (t >= 1f)
        {
            _twirlTime = -1f;
            // The drawn yaw went once round; keep it continuous now the turn is gone.
            _yaw -= Mathf.Tau;
            FinishOutfit();
            return 0f;
        }
        return angle;
    }

    private bool Twirling => _twirlTime >= 0f;

    private void SwapOutfit()
    {
        var outfit = _pendingOutfit;
        if (outfit == null)
            return;
        _keepModelHeight = true;
        bool loaded = LoadCharacter(outfit.Path, persist: false);
        _keepModelHeight = false;
        if (loaded)
        {
            _outfit = outfit.Id;
            var settings = SettingsStore.Load();
            settings.Character = Core.CharacterSource.Vrm;
            settings.Outfit = outfit.Id;
            SettingsStore.Save(settings);
        }
        else
        {
            _pendingOutfit = null;
            _twirlTime = -1f;
            _animator?.Feel(Emotion.Sad, 0.7f, 3f);
            _chat?.Say(string.Format(Tr("WARDROBE_FAILED"), outfit.Name));
        }
    }

    private void FinishOutfit()
    {
        if (_pendingOutfit == null)
            return;
        _pendingOutfit = null;
        _animator?.Feel(Emotion.Happy, 0.9f, 4f);
        if (_brain != null && _snapshot == null && _brain.State is MascotState.Idle or MascotState.Pose or MascotState.Walk)
            PerformCommand(ShowOffPoses[_random.Next(ShowOffPoses.Length)]);
    }

    /// <summary>Forgets the outfit (another character was loaded).</summary>
    private void LeaveWardrobe()
    {
        if (Undressing)
            EndDressing();
        _pendingOutfit = null;
        _outfit = null;
        var settings = SettingsStore.Load();
        if (settings.Outfit != null)
        {
            settings.Outfit = null;
            SettingsStore.Save(settings);
        }
    }

    private PopupMenu BuildWardrobeMenu()
    {
        _wardrobeMenu = new PopupMenu { Name = "Wardrobe" };
        _wardrobeMenu.IdPressed += id =>
        {
            if (id == 1000)
            {
                OS.ShellOpen(WardrobePath);
                return;
            }
            if (id >= 0 && id < _wardrobe.Outfits.Count)
                ChangeOutfit(_wardrobe.Outfits[(int)id]);
        };
        return _wardrobeMenu;
    }

    /// <summary>Lists the outfits on disk now, the one worn checked.</summary>
    private void RefreshWardrobeMenu()
    {
        if (_wardrobeMenu == null)
            return;
        _wardrobe = Wardrobe.Load(WardrobePath);
        var menu = _wardrobeMenu;
        menu.Clear();
        for (int i = 0; i < _wardrobe.Outfits.Count; i++)
        {
            menu.AddRadioCheckItem(_wardrobe.Outfits[i].Name, i);
            menu.SetItemChecked(i, _wardrobe.Outfits[i].Id == OutfitId);
            menu.SetItemDisabled(i, AnimalSpecies != null);
        }
        if (_wardrobe.Outfits.Count == 0)
        {
            menu.AddItem(Tr("WARDROBE_EMPTY"), 999);
            menu.SetItemDisabled(menu.GetItemIndex(999), true);
        }
        menu.AddSeparator();
        menu.AddItem(Tr("WARDROBE_OPEN_FOLDER"), 1000);
    }
}
