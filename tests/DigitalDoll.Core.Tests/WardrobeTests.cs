using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DigitalDoll.Core.Acting;
using DigitalDoll.Core.Ai;
using Xunit;

namespace DigitalDoll.Core.Tests;

public class WardrobeTests
{
    private static Wardrobe Sample() => Wardrobe.FromFiles(
        new[] { "o/suit.vrm", "o/tracksuit.vrm", "o/gothic.vrm", "o/waitress.vrm" },
        Wardrobe.ParseManifest("""
            {
              "suit": "套裝",
              "tracksuit": { "name": "運動服", "aliases": ["jersey", "運動外套"] },
              "gothic": { "name": "哥德蘿莉裝", "aliases": ["洋裝"] },
              "waitress": "女服務生制服"
            }
            """));

    [Theory]
    [InlineData("Track Suit", "track_suit")]
    [InlineData("dress-2", "dress_2")]
    [InlineData("  Gothic__Lolita ", "gothic_lolita")]
    [InlineData("睡衣", "")]
    public void IdsAreAsciiWords(string text, string id) => Assert.Equal(id, Wardrobe.ToId(text));

    [Fact]
    public void OutfitsTakeTheirNamesAndOrderFromTheManifest()
    {
        var wardrobe = Wardrobe.FromFiles(
            new[] { "o/b.vrm", "o/a.vrm", "o/睡衣.vrm", "o/浴衣.vrm" },
            Wardrobe.ParseManifest("""{ "b": "第二", "a": { "name": "第一" } }"""));
        Assert.Equal(new[] { "b", "a", "outfit", "outfit_2" }, wardrobe.Outfits.Select(o => o.Id));
        Assert.Equal(new[] { "第二", "第一", "睡衣", "浴衣" }, wardrobe.Outfits.Select(o => o.Name));
        Assert.Equal("wear_b", wardrobe.Outfits[0].Action);
    }

    [Fact]
    public void LoadReadsAFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wardrobe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "tracksuit.vrm"), "");
            File.WriteAllText(Path.Combine(dir, "suit.vrm"), "");
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "");
            File.WriteAllText(Path.Combine(dir, Wardrobe.ManifestName), """{ "suit": "套裝", "tracksuit": "運動服" }""");
            var wardrobe = Wardrobe.Load(dir);
            Assert.Equal(new[] { "套裝", "運動服" }, wardrobe.Outfits.Select(o => o.Name));
            Assert.True(Wardrobe.Load(Path.Combine(dir, "missing")).IsEmpty);

            // A broken manifest still lists the files.
            File.WriteAllText(Path.Combine(dir, Wardrobe.ManifestName), "{ nope");
            Assert.Equal(new[] { "suit", "tracksuit" }, Wardrobe.Load(dir).Outfits.Select(o => o.Name));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("wear_tracksuit", true)]
    [InlineData("wear_outfit_2", true)]
    [InlineData("change_outfit", true)]
    [InlineData("wear_", false)]
    [InlineData("wear", false)]
    [InlineData("dress", false)]
    public void OutfitActionsAreRecognised(string word, bool expected)
    {
        Assert.Equal(expected, Wardrobe.IsOutfitAction(word));
        Assert.Equal(expected, PerformanceDirector.IsAction(word));
    }

    [Fact]
    public void TagsCarryOutfitActions()
    {
        var cue = CueParser.Parse("happy:0.8 wear_tracksuit")!;
        Assert.Equal(Emotion.Happy, cue.Emotion);
        Assert.Equal(new[] { "wear_tracksuit" }, cue.Actions);
        Assert.Equal(new[] { "wear_outfit_2" }, CueParser.Parse("wear_outfit_2")!.Actions);
        Assert.Equal(new[] { "change_outfit", "wave" }, CueParser.Parse("happy change_outfit wave")!.Actions);

        var script = new ReplyScript();
        script.Feed("⟨happy:0.7 wear_gothic⟩ 換好了！好看嗎？");
        script.Finish();
        Assert.Equal("換好了！好看嗎？", script.Text);
        Assert.Contains("wear_gothic", script.Cues[0].Cue.Actions);
    }

    [Fact]
    public void ActionsPickTheOutfit()
    {
        var w = Sample();
        Assert.Equal("gothic", w.ForAction("wear_gothic", "suit")!.Id);
        Assert.Equal("gothic", w.ForAction("WEAR_GOTHIC", null)!.Id);
        Assert.Null(w.ForAction("wear_bikini", "suit"));
        Assert.Equal("tracksuit", w.ForAction("change_outfit", "suit")!.Id);
        Assert.Equal("suit", w.ForAction("change_outfit", "waitress")!.Id);
        Assert.Equal("suit", w.ForAction("change_outfit", null)!.Id);
        Assert.Null(Wardrobe.Empty.ForAction("change_outfit", null));
    }

    [Theory]
    [InlineData("換上運動服", "tracksuit")]
    [InlineData("可以穿哥德蘿莉裝給我看嗎", "gothic")]
    [InlineData("換成洋裝好不好", "gothic")]
    [InlineData("妳穿回套裝吧", "suit")]
    [InlineData("put on the jersey", "tracksuit")]
    [InlineData("change into waitress", "waitress")]
    [InlineData("換件衣服", "tracksuit")]
    [InlineData("換套衣服吧", "tracksuit")]
    [InlineData("change your outfit", "tracksuit")]
    public void RequestsInTheUsersWordsPickTheOutfit(string text, string id)
    {
        Assert.Equal(id, Sample().Match(text, "suit")?.Id);
    }

    [Theory]
    [InlineData("今天天氣真好")]
    [InlineData("運動服是什麼顏色")]
    [InlineData("你喜歡穿什麼")]
    [InlineData("")]
    public void OtherTextChangesNothing(string text) => Assert.Null(Sample().Match(text, "suit"));

    [Fact]
    public void ThePromptListsTheWardrobe()
    {
        var settings = new AiSettings();
        var outfits = Sample().Outfits;
        string prompt = Conversation.SystemPrompt(settings, null, null, outfits, "tracksuit");
        Assert.Contains("wear_tracksuit（運動服）", prompt);
        Assert.Contains("wear_gothic（哥德蘿莉裝）", prompt);
        Assert.Contains(Wardrobe.ChangeAction, prompt);
        Assert.Contains("你現在穿的是「運動服」", prompt);
        Assert.Contains("- 依內容挑最貼切的動作", prompt);

        // No wardrobe, or an animal: nothing about clothes.
        Assert.DoesNotContain("wear_", Conversation.SystemPrompt(settings));
        Assert.DoesNotContain("wear_", Conversation.SystemPrompt(settings, "貓", Species.Cat, outfits, "suit"));
    }

    [Fact]
    public void SettingsRememberTheOutfit()
    {
        var settings = new AppSettings { Character = CharacterSource.Vrm, Outfit = "gothic" };
        var back = AppSettings.FromJson(settings.ToJson());
        Assert.Equal("gothic", back.Outfit);
        Assert.Null(AppSettings.FromJson("{}").Outfit);
    }
}
