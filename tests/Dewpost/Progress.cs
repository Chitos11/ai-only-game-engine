using Dewpost;
using Engine.Core;
using System.Text.Json.Nodes;

static partial class Checks
{
    static void Broken(string path, Action<JsonObject> change)
    {
        var tree = JsonNode.Parse(Scene)!;
        change(tree["resources"]!["dew.route"]!.AsObject());
        try { _ = new Harbor(tree.ToJsonString()); }
        catch (InvalidDataException e) when (e.Message.Contains(path) && e.Message.Contains("level.json")) { return; }
        throw new Exception("Missing invalid data check " + path);
    }

    static void Progress()
    {
        var game = New();
        game.Book.Coins = Harbor.Cap;
        Test(!game.Buy(1, 1) && !game.Enhance(0), "locked");
        Test(game.Buy(0, 10) && game.Enhance(0) && !game.Enhance(0), "upgrade");
        Test(game.Rate == 21 && !game.Enhance(1), "coating bonus");
        game.Book.Voyage = Harbor.Cap;
        game.Book.Volume = 1;
        game.Book.English = true;
        game.Book.Full = true;
        game.Step(new("sail"));
        Test(game.Day.Page == 4 && game.Book.Stamps == 0, "confirm");
        game.Step(new("back"));
        Test(game.Book.Levels[0] == 10 && game.Book.Stamps == 0, "cancel");
        game.Step(new("sail"));
        game.Step(new("launch"));
        var b = game.Book;
        Test(b.Levels.All(x => x == 0) && !b.Owned.Any(x => x) && b.Voyage == 0 && b.Coins == 0, "clear run");
        Test(b.Stamps == 1 && b.Orders == 10 && b.Improvements == 1 && game.Rate == 2 &&
            b.Volume == 1 && b.English && b.Full, "keep permanent");
        game.Step(new("launch"));
        Test(game.Book.Stamps == 1, "cannot bypass confirmation");
        Broken("trays[2].id", r => r["trays"]![2]!["id"] = "funnel");
        Broken("trays[0].cost", r => r["trays"]![0]!["cost"] = 0);
        Broken("coats[0].tray", r => r["coats"]![0]!["tray"] = "ghost");
        Broken("coats[1].level", r => r["coats"]![1]!["level"] = 9999);
        Broken("coats[0].cost", r => r["coats"]![0]!["cost"] = -4);
        Console.WriteLine("Upgrades, departure and validation passed");
    }
}
