using System.Globalization;
using System.Text.Json;
using Engine.Cli;
using Starter;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class LanguageTests(ITestOutputHelper log) : IDisposable
{
    [Fact]
    public void TextKeysBelongToLabelsAndListTemplates()
    {
        var ui = UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"screen","children":[
                {"kind":"text","name":"title","textKey":"title"},
                {"kind":"list","name":"items","axis":"vertical","itemSize":40,
                 "item":{"kind":"button","name":"buy","textKey":"offer"}}]}}
            """);
        Assert.Equal(3, ui.Elements.Count);
    }

    [Fact]
    public void RejectBlankKeysAndKeysOnContainersTogether()
    {
        var error = Assert.Throws<UiLayoutException>(() => UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"panel","textKey":"bad","children":[
                {"kind":"button","name":"submit","textKey":" "}]}}
            """));
        Assert.Contains(error.Errors, e => e.Name == "panel" && e.Path == "$.root.textKey");
        Assert.Contains(error.Errors, e => e.Name == "submit" && e.Message.Contains("nonempty"));
    }

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string LayoutFile => Path.Combine(root.FullName, "ui.json");
    private string FileFor(string language) =>
        Path.Combine(root.CreateSubdirectory("languages").FullName, language + ".json");
    private void Write(string language, string json) => File.WriteAllText(FileFor(language), json);
    private static string Level => Path.Combine(AppContext.BaseDirectory, "starter/level.json");
    private static Demo Game() => new(File.ReadAllText(Level));

    public void Dispose() => root.Delete(true);

    private UiProfile<Demo, Input> Profile(Action<Demo, UiLayout>? bind = null, string folder = "languages")
    {
        if (!File.Exists(LayoutFile))
            File.WriteAllText(LayoutFile, """{"format":1,"root":{"name":"title","kind":"text","textKey":"title"}}""");
        return new(LayoutFile, new(200, 80), bind ?? ((_, _) => { }), (_, input) => input)
        { Languages = new("ko", folder) };
    }

    private JsonElement Run(UiProfile<Demo, Input> profile, int code, params string[] args)
    {
        var cli = new GameCli<Demo, Input>
        {
            DefaultScene = Level, Load = _ => Game(), Inspect = (g, id) => g.Snapshot(id), Ui = profile
        };
        using var writer = new StringWriter();
        int actual = cli.Run(args, writer, writer);
        Assert.True(actual == code, writer + $" (expected exit {code}, got {actual})");
        return JsonSerializer.Deserialize<JsonElement>(writer.ToString());
    }

    [Fact]
    public void CollectFileAndKeyErrorsAlongsideUnavailableFonts()
    {
        Write("ko", """{"strings":{"title":"제목","a":"{coins}","b":"글","c":"텍스트"}}""");
        Write("en", """{"typo":2,"strings":{"title":"Name","title":"Again"," ":"Empty","a":"{cost}","extra":"?","broken":"{price:Nx}","bad":"}"}}""");
        Write("ja", "not-json");
        var files = Profile();
        var result = Run(files, 1, "translations");
        var errors = result.GetProperty("errors").EnumerateArray().ToArray();
        foreach (var (kind, key) in new[] { ("duplicate", "title"), ("emptyKey", " "), ("unknownField", "typo"),
                     ("placeholder", "broken"), ("placeholder", "bad"), ("missing", "b"), ("extra", "extra"),
                     ("mismatch", "a") })
            Assert.Contains(errors, e => e.GetProperty("kind").GetString() == kind &&
                e.GetProperty("key").GetString() == key && e.GetProperty("language").GetString() == "en" &&
                e.GetProperty("file").GetString() == "languages/en.json");
        Assert.Contains(errors, e => e.GetProperty("file").GetString() == "languages/ja.json");
        Assert.Contains(errors, e => e.GetProperty("kind").GetString() == "fontsUnavailable");
        Assert.True(Run(files, 2, "validate").GetProperty("errors").GetArrayLength() >= 6);
        File.Delete(FileFor("ja"));
        Write("en", """{"strings":{"a":"{price}"}}""");
        Assert.Contains("mismatch", Run(files, 2, "validate").ToString());
        Write("en", """{"strings":{"extra":"not in base"}}""");
        Assert.Contains("extra", Run(files, 2, "validate").ToString());
        Write("en", """{"strings":{}}""");
        Assert.Equal(4, Run(files, 0, "validate").GetProperty("missingTranslations").GetInt32());
        Assert.Contains("제목", Run(files, 0, "ui", "--language", "en").GetProperty("elements")[0].GetProperty("text").GetString());
        Assert.Contains("ko", Run(files, 2, "ui", "--language", "nope").GetProperty("error").GetString());
        Assert.Contains("title", RunAfterRemovingTitle());

        string RunAfterRemovingTitle()
        {
            Write("ko", """{"strings":{}}""");
            return Run(files, 2, "validate").ToString();
        }
    }

    [Fact]
    public void BadTokensAreNotMissingAndAllLanguagesPaginateWithoutPseudo()
    {
        Write("ko", """{"strings":{"title":"abcdefg","cost":"{n:N0|을/를}"}}""");
        Write("en", """{"strings":{"title":"English","cost":"{n:F29}"}}""");
        var profile = Profile();
        var errors = Run(profile, 1, "translations").GetProperty("errors").EnumerateArray().ToArray();
        Assert.Contains(errors, e => e.GetProperty("kind").GetString() == "placeholder");
        Assert.DoesNotContain(errors, e => e.GetProperty("kind").GetString() == "missing");
        Write("en", """{"strings":{"title":"English","cost":"{n}"}}""");
        var page = Run(profile, 1, "ui", "--overflow", "true", "--language", "all", "--limit", "1");
        Assert.Equal(2, page.GetProperty("matched").GetInt32());
        Assert.Equal("en", page.GetProperty("elements")[0].GetProperty("language").GetString());
        string next = page.GetProperty("next").GetString()!;
        var last = Run(profile, 1, ["ui", .. next.Split(' ')]);
        Assert.Equal("ko", last.GetProperty("elements")[0].GetProperty("language").GetString());
        Assert.Equal("abcdefg~~~", Run(profile, 0, "ui", "--language", "pseudo")
            .GetProperty("elements")[0].GetProperty("text").GetString());
        var raw = Profile((_, ui) => ui.Set("title", "literal"));
        Assert.Equal("literal", Run(raw, 0, "ui", "--language", "pseudo")
            .GetProperty("elements")[0].GetProperty("text").GetString());
    }

    [Fact]
    public void OnlyOptedInGamesReadFilesAndPathsStayInData()
    {
        Write("ko", """{"strings":{"title":"제목"}}""");
        var outside = Profile(folder: "../languages");
        Assert.Contains("path", Run(outside, 2, "validate").ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path", Run(Profile(folder: root.FullName), 2, "validate").ToString(), StringComparison.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(FileFor("en"), FileFor("ko"));
            Assert.Contains("symbolic", Run(Profile(), 2, "validate").ToString(), StringComparison.OrdinalIgnoreCase);
            File.Delete(FileFor("en"));
            Directory.CreateSymbolicLink(Path.Combine(root.FullName, "alias"), Path.GetDirectoryName(FileFor("ko"))!);
            Assert.Contains("symbolic", Run(Profile(folder: "alias"), 2, "validate").ToString(), StringComparison.OrdinalIgnoreCase);
        }
        File.WriteAllText(LayoutFile, """{"format":1,"root":{"kind":"text","name":"title"}}""");
        Write("ko", "invalid");
        var plain = Profile() with { Languages = null };
        Assert.False(Run(plain, 0, "validate").TryGetProperty("missingTranslations", out _));
        Assert.DoesNotContain("--language", Run(plain, 0, "--help").ToString());
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void NamedValuesNumbersAndLiteralBracesArePortable(string culture)
    {
        Write("ko", """{"strings":{"title":"{{{item}}} {coins:N0} {price:F2} {item}","n":"{n:N0}"}}""");
        Write("en", """{"group":".","decimal":",","strings":{"title":"{price:N2} {coins:N0} {item}","n":"{n:N0}"}}""");
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new(culture);
            using var session = new UiSession<Demo, Input>(Profile());
            var ui = session.Layout;
            string Show() => ui.Translate("title", new("coins", -1234567), new("item", "Box"), new("price", 1234.5m));
            Assert.Equal("{Box} -1,234,567 1234.50 Box", Show());
            Assert.Equal("-9,223,372,036,854,775,808", ui.Translate("n", new TextValue("n", long.MinValue)));
            Assert.Equal("9,223,372,036,854,775,807", ui.Translate("n", new TextValue("n", long.MaxValue)));
            Assert.Equal("0", ui.Translate("n", new TextValue("n", 0)));
            ui.ChangeLanguage("en");
            Assert.Equal("1.234,50 -1.234.567 Box", Show());
            var missing = Assert.Throws<InvalidDataException>(() => ui.Translate("title", new TextValue("price", 2)));
            Assert.Contains("'title'", missing.Message);
            Assert.Contains("'coins'", missing.Message);
            var e = Assert.Throws<InvalidDataException>(() => ui.Translate("n"));
            Assert.Contains("'n'", e.Message);
            Assert.Contains("absent", Assert.Throws<InvalidDataException>(() => ui.Translate("absent")).Message);
            ui.ChangeLanguage("pseudo");
            Assert.Contains("{Box}", Show());
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void ParticlesUseTheLastSoundIncludingDigitsAndRieul()
    {
        Write("ko", """{"strings":{"title":"{x|은/는} {x|이/가} {x|을/를} {x|과/와} {x|으로/로}"}}""");
        using var session = new UiSession<Demo, Input>(Profile());
        foreach (var (words, expected) in new[]
        {
            (new[]{"집", "0", "3", "6", "1,000"}, "은 이 을 과 으로"),
            (new[]{"나무", "2", "4", "5", "9"}, "는 가 를 와 로"),
            (new[]{"길", "1", "7", "8"}, "은 이 을 과 로"),
            (new[]{"Box", ""}, "은(는) 이(가) 을(를) 과(와) 으로(로)")
        })
            foreach (string word in words)
                Assert.Equal(string.Join(" ", expected.Split(' ').Select(s => word + s)),
                    session.Layout.Translate("title", new TextValue("x", word)));
    }

    [Fact]
    public void KeysResetBeforeEachBindAndSwitchingCancelsPressWithoutMovingTheList()
    {
        File.WriteAllText(LayoutFile, """
            {"format":1,"root":{"kind":"box","name":"root","children":[
             {"name":"title","kind":"text","textKey":"title"},
             {"name":"stock","kind":"list","axis":"vertical","itemSize":40,
              "item":{"name":"buy","kind":"button","textKey":"button"}}]}}
            """);
        Write("ko", """{"strings":{"title":"제목","button":"구매"}}""");
        Write("en", """{"strings":{"title":"Title","button":"Buy"}}""");
        var keys = new UiKeys(["a","b","c","d"]);
        int phase = 0;
        using var session = new UiSession<Demo, Input>(Profile((_, ui) =>
        {
            if (phase == 0) ui.Set("title", "override");
            if (phase == 1) ui.Set("title", visible: false);
            if (phase == 2) ui.Set("title", "");
            ui.BindList("stock", keys, row =>
            {
                if (phase == 0) row.Set("buy", "");
                if (phase == 1) row.Set("buy", enabled: false);
            });
        }));
        var game = Game();
        var layout = session.Layout;
        string hash = session.Inspect(game);
        Assert.Equal("override", layout["title"].Text);
        Assert.Empty(layout["stock/a/buy"].Text);
        phase++;
        session.Refresh(game);
        Assert.False(layout["title"].Visible);
        Assert.Equal("제목", layout["title"].Text);
        Assert.Equal("구매", layout["stock/a/buy"].Text);
        Assert.False(layout["stock/a/buy"].Enabled);
        phase++;
        session.Refresh(game);
        Assert.Empty(layout["title"].Text);
        phase++;
        session.Refresh(game);
        Assert.Equal("제목", layout["title"].Text);
        layout.Reveal("stock/d/buy");
        layout.PointerDown(new(10,60));
        var item = layout["stock/d/buy"];
        Assert.True(item.Pressed);
        var offset = layout.Lists.Single().Offset;
        layout.Confirm();
        layout.ChangeLanguage("en");
        layout.PointerUp(new(10,60));
        Assert.Null(layout.TakePress());
        Assert.Equal(hash, session.Inspect(game));
        Assert.Equal(offset, layout.Lists.Single().Offset);
        Assert.True(layout["stock/d/buy"].Focused);
        Assert.Equal("Buy", layout["stock/d/buy"].Text);
        Assert.Equal("Title", layout["title"].Text);
    }


    private sealed class Counter(Action increment) : Engine.Core.Simulation<Input>(60)
    {
        protected override void Update(Input input) => increment();
    }

    [Fact]
    public void VerifyAllDrawsEachLanguageAtEachCheckpointButAdvancesOnce()
    {
        int updates = 0;
        var draws = new List<(long, string?)>();
        foreach (var name in new[] { "ko", "en", "ja" }) Write(name, """{"strings":{"title":"OK"}}""");
        var checks = Path.Combine(root.FullName, "checks.json");
        File.WriteAllText(checks, """
            [{"tick":2,"frame":[{"name":"title","text":"OK"}]},
             {"tick":5,"frame":[{"name":"title","text":"OK"}]}]
            """);
        var cli = new GameCli<Counter, Input>
        {
            DefaultScene = Level, Load = _ => new Counter(() => updates++), Inspect = (_, _) => new { },
            Ui = new(Profile().File, new(100, 60), (g, ui) => draws.Add((g.Tick, ui.Language)), (_, i) => i)
                { Languages = new("ko") }
        };
        using var writer = new StringWriter();
        Assert.True(cli.Run(["verify", "--checks", checks, "--language", "all"], writer, writer) == 0, writer.ToString());
        Assert.Equal(5, updates);
        Assert.Equal(6, draws.Count);
        foreach (long tick in new[] { 2L, 5L })
            Assert.Equal(["en", "ja", "ko"], draws.Where(p => p.Item1 == tick).Select(p => p.Item2).Order());
    }

    [Fact]
    public void StableValuesAndRepeatedRowKeysAllocateNothingAfterWarmup()
    {
        Write("ko", """{"strings":{"title":"제목","item":"{count:N0|은/는} {price:F2}","top":"{value:N2}"}}""");
        File.WriteAllText(LayoutFile, """
            {"format":1,"root":{"kind":"box","name":"root","children":[
             {"name":"title","kind":"text","textKey":"title"},{"name":"score","kind":"text"},
             {"name":"stock","kind":"list","axis":"vertical","itemSize":30,
              "item":{"name":"buy","kind":"button"}}]}}
            """);
        var game = Game();
        var keys = new UiKeys(["a","b","c","d"]);
        Action<UiRow> bind = row => row.SetMessage("buy", "item", new("count", row.Index), new("price", 2.75m));
        using var session = new UiSession<Demo, Input>(Profile((_, ui) =>
        {
            ui.Set("score", ui.Translate("top", new TextValue("value", 1000)));
            ui.BindList("stock", keys, bind);
        }));
        var frame = new Engine.Rendering.Frame2D();
        void Tick()
        {
            frame.Begin(200, 80);
            session.Draw(game, frame);
            frame.End();
        }
        AllocationCheck.Zero(() =>
        {
            for (int i = 0; i < 100; i++) Tick();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 5000; i++) Tick();
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }, log.WriteLine);
        Assert.Equal("1은 2.75", session.Layout["stock/b/buy"].Text);
    }

    [Fact]
    public void EqualDecimalsIgnoreHistoryInBothTranslationCaches()
    {
        Write("ko", """{"strings":{"title":"{x}","route":"{x|으로/로}","fixed":"{x:F2|으로/로}"}}""");
        var profile = Profile();

        string[] Show(UiLayout ui, decimal amount)
        {
            var value = new TextValue("x", amount);
            var results = new List<string>();
            foreach (string key in new[] { "title", "route", "fixed" })
            {
                ui.SetMessage(key, key, value);
                results.Add(ui[key].Text);
                results.Add(ui.Translate(key, value));
            }
            return results.ToArray();
        }

        File.WriteAllText(LayoutFile, """
            {"format":1,"root":{"name":"screen","kind":"box","children":[
              {"kind":"text","name":"title"},{"kind":"text","name":"route"},{"kind":"text","name":"fixed"}]}}
            """);
        foreach (var (first, second) in new[] { (1m, 1.00m), (1.00m, 1m) })
        {
            using var reused = new UiSession<Demo, Input>(profile);
            using var fresh = new UiSession<Demo, Input>(profile);
            Show(reused.Layout, first);
            var actual = Show(reused.Layout, second);
            Assert.Equal(Show(fresh.Layout, second), actual);
            Assert.Equal(["1", "1", "1로", "1로", "1.00으로", "1.00으로"], actual);
        }

        using var session = new UiSession<Demo, Input>(profile);
        foreach (var (number, plain, route, fixedRoute) in new (decimal, string, string, string)[]
        {
            (0.00m, "0", "0으로", "0.00으로"),
            (5.0m, "5", "5로", "5.00으로"),
            (-1.50m, "-1.5", "-1.5로", "-1.50으로"),
            (long.MinValue, "-9223372036854775808", "-9223372036854775808로", "-9223372036854775808.00으로"),
            (long.MaxValue, "9223372036854775807", "9223372036854775807로", "9223372036854775807.00으로"),
            (0.0000000000000000000000000001m, "0.0000000000000000000000000001",
                "0.0000000000000000000000000001로", "0.00으로"),
            (1.1234567890123456789012345678m, "1.1234567890123456789012345678",
                "1.1234567890123456789012345678로", "1.12로")
        })
            Assert.Equal([plain, plain, route, route, fixedRoute, fixedRoute], Show(session.Layout, number));
    }

    [Fact]
    public void HiddenRowsAndChildrenKeepKeysWithoutRequiringArguments()
    {
        File.WriteAllText(LayoutFile, """
            {"format":1,"root":{"kind":"box","name":"screen","children":[
             {"name":"parent","kind":"box","children":[{"name":"caption","kind":"text","textKey":"offer"}]},
             {"name":"stock","kind":"list","axis":"vertical","itemSize":40,
              "item":{"name":"price","kind":"text","textKey":"offer"}}]}}
            """);
        Write("ko", """{"strings":{"offer":"{number}번"}}""");
        Write("en", """{"strings":{"offer":"Item {number}"}}""");
        var keys = new UiKeys(["first", "second", "last"]);
        bool parent = false, row = false;
        var profile = Profile((_, ui) =>
        {
            ui.Set("parent", visible: parent);
            ui.BindList("stock", keys, item =>
            {
                if (item.Index == 0) item.SetMessage("price", "offer", new TextValue("number", 1));
                else item.Set("price", visible: row);
            });
        });
        var page = Run(profile, 0, "ui");
        foreach (string name in new[] { "caption", "stock/second/price", "stock/last/price" })
        {
            var item = Run(profile, 0, "ui", "--name", name).GetProperty("elements")[0];
            Assert.False(item.GetProperty("visible").GetBoolean());
            Assert.Equal("offer", item.GetProperty("key").GetString());
            Assert.Equal("", item.GetProperty("text").GetString());
        }
        Assert.Contains("stock/second/price", page.ToString());
        Run(profile, 0, "validate");
        Run(profile, 0, "frame");
        // Only the first row should reach measurement. This fixture has no font service.
        var overflow = Run(profile, 1, "ui", "--overflow", "true", "--language", "all");
        Assert.Equal(2, overflow.GetProperty("total").GetInt32());
        Assert.All(overflow.GetProperty("elements").EnumerateArray(),
            e => Assert.Equal("stock/first/price", e.GetProperty("name").GetString()));
        row = true;
        // FrameQuery reports exceptions during drawing as a game failure (3).
        foreach (var (command, code) in new[] { ("ui", 2), ("frame", 3), ("validate", 2) })
        {
            string error = Run(profile, code, command).GetProperty("error").GetString()!;
            foreach (string word in new[] { "stock/second/price", "offer", "number" }) Assert.Contains(word, error);
        }
        row = false;
        parent = true;
        Assert.Contains("caption", Run(profile, 2, "ui").GetProperty("error").GetString());
    }

    [Fact]
    public void ExplicitMessageCanAlsoWaitForItsParentToBecomeVisible()
    {
        Write("ko", """{"strings":{"title":"{x} {y}"}}""");
        bool show = false;
        var profile = Profile((_, layout) =>
        {
            layout.Set("title", visible: show);
            layout.SetMessage("title", "title", new TextValue("x", 10));
        });
        var title = Run(profile, 0, "ui").GetProperty("elements")[0];
        Assert.Equal("", title.GetProperty("text").GetString());
        Assert.Equal("title", title.GetProperty("key").GetString());
        show = true;
        Assert.Contains("'y'", Run(profile, 2, "ui").GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(null, "ko")]
    [InlineData("en", "en")]
    public void InitialLanguageSurvivesLanguageChanges(string? requested, string initial)
    {
        Write("ko", """{"strings":{"title":"제목"}}""");
        Write("en", """{"strings":{"title":"Title"}}""");
        using var session = new UiSession<Demo, Input>(Profile()) { Language = requested };
        var ui = session.Layout;
        ui.ChangeLanguage(initial == "ko" ? "en" : "ko");
        Assert.NotEqual(initial, ui.Language);
        Assert.Equal(initial, ui.InitialLanguage);
    }
}
