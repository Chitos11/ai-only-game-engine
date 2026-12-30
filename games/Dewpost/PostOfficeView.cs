using System.Drawing;
using System.Globalization;
using Engine.Cli;
using Engine.Rendering;

namespace Dewpost;

internal sealed partial class Board(Harbor game)
{
    readonly UiKeys stations = new(Enumerable.Range(0, game.Route.Trays.Length).Select(i => $"buy-{i}"));
    readonly UiKeys plans = new(Enumerable.Range(0, game.Route.Coats.Length).Select(i => $"coat-{i}"));
    UiLayout ui = null!;
    bool switched;
    string T(string key) => ui.Translate(key);
    Ledger Book => game.Book;
    Route Route => game.Route;

    string Number(long amount)
    {
        if (amount < 1000 || Book.Full) return amount.ToString("N0", CultureInfo.InvariantCulture);
        decimal value = amount;
        int unit = 0;
        while (value >= 1000) { value /= 1000; unit++; }
        return (decimal.Truncate(value * 100) / 100).ToString("0.##", CultureInfo.InvariantCulture)
            + " KMBTQ"[unit];
    }

    string Duration(long seconds)
    {
        long minutes = seconds / 60;
        if (minutes >= 60) return $"{minutes / 60}{T("hour")} {minutes % 60}{T("minute")}";
        if (minutes > 0) return $"{minutes}{T("minute")} {seconds % 60}{T("second")}";
        return $"{seconds}{T("second")}";
    }

    internal static Order Press(string name, Order input) =>
        input with { Press = name.Contains('/') ? name.Split('/')[1] : name };

    internal static void Bind(Harbor game, UiLayout ui) => game.View.Refresh(ui);

    void Refresh(UiLayout layout)
    {
        // An all-languages inspection supplies a different current language on each pass.
        if (Book.English) layout.ChangeLanguage(layout.InitialLanguage == "en" ? "ko" : "en");
        else if (switched && ui == layout) layout.ChangeLanguage(layout.InitialLanguage ?? "ko");
        ui = layout;
        switched = Book.English;
        int page = game.Day.Page;
        ui.Set("title", T("title"));
        ui.Set("stamps", $"{T("stamps")}  {Book.Stamps}     /     ×{game.Bonus}");
        ui.Set("balance", Number(Book.Coins));
        ui.Set("rate", $"+{Number(game.Rate)} / {T("second")}");
        ui.Set("collect", $"{T("collect")}   +{Route.Tap}");
        var goal = Route.Goals.ElementAtOrDefault(Book.Goal);
        ui.Set("goal", goal == null ? T("free") :
            $"{Book.Goal + 1:D2}   {T(goal.Label)}     {Number(Math.Min(game.Value(goal), goal.Target))} / {Number(goal.Target)}");
        void Tab(string id, bool active) => ui.Set(id, (active ? "●  " : "") + T(id));
        Tab("stations", page == 0);
        Tab("plans", page == 1);
        Tab("map", page == 2);
        Tab("settings", page == 3);
        ui.Set("bulk", visible: page == 0);
        Tab("one", game.Day.Batch == 1);
        Tab("ten", game.Day.Batch == 10);
        Tab("max", game.Day.Batch == -1);
        ui.Set("cost", T("cost"));
        ui.Set("help", T("help"), visible: page == 1);
        ui.Set("trays", visible: page == 0);
        ui.Set("coats", visible: page == 1);
        ui.BindList("trays", stations, Station);
        ui.BindList("coats", plans, Coating);
        bool smallGift = page != 5 && Book.Seconds > 0 && game.Day.Delivered >= 0 &&
            game.Tick - game.Day.Delivered <= 3 * Harbor.Hz;
        bool notice = game.Day.SaveFailed || smallGift;
        ui.Set("footer", T("footer"), visible: page < 4 && !notice);
        ui.Set("notice", game.Day.SaveFailed ? T("saveWarning") : smallGift ?
            $"{T("elapsed")}  {Duration(Book.Seconds)}    /    {T("reward")}  +{Number(Book.Gift)}" : "",
            visible: notice);
        ui.Set("chart", visible: page == 2);
        string port = T(Route.DepartureLabel);
        string bonus = $"{T("permanent")}  ×{game.Bonus + Route.StampBonus}";
        ui.Set("port", port);
        ui.Set("voyage", $"{T("voyage")}    {Number(Book.Voyage)} / {Number(Route.Fare)}");
        ui.Set("permanent", Book.Stamps < Route.StampLimit ? bonus : T("limit"));
        ui.Set("wipe", T("wipe"));
        ui.Set("sail", port, enabled: game.CanSail);
        ui.Set("options", visible: page == 3);
        ui.Set("volume", $"{T("volume")}    /    {Book.Volume * 25}%");
        ui.Set("language", T("language"));
        ui.Set("notation", $"{T("notation")}    /    {T(Book.Full ? "full" : "short")}");
        ui.Set("erase", T("erase"));
        ui.Set("letter", visible: page >= 4);
        if (page < 4) return;
        var (title, first, second) = page switch
        {
            4 => (port, bonus, T("wipe")),
            5 => (T("gift"), $"{T("elapsed")}   {Duration(Book.Seconds)}",
                $"{T("reward")}   +{Number(Book.Gift)}"),
            6 => (T("final"), $"{T("total")}   {Number(Book.Lifetime)}", $"{T("stamps")}   {Book.Stamps}"),
            9 => (T("rescued"), T("backup"), T("new")),
            _ => (T(page == 7 ? "confirmFirst" : "confirmLast"), T("forget"), T("undo"))
        };
        ui.Set("heading", title);
        ui.Set("line1", first);
        ui.Set("line2", second);
        ui.Set("launch", T("launch"), visible: page == 4);
        ui.Set("confirm", T("confirm"), visible: page == 7);
        ui.Set("reset", T("reset"), visible: page == 8);
        ui.Set("back", T(page switch { 4 or 7 or 8 => "cancel", 6 => "keep", _ => "back" }));
    }

    void Station(UiRow row)
    {
        int i = row.Index;
        var t = Route.Trays[i];
        int n = Book.Levels[i], batch = game.Day.Batch;
        row.Set("name", $"{T(t.Label)}    Lv {n}");
        long next = game.Quote(i, 1);
        row.Set("yield", $"+{Number(game.Output(i))}/{T("second")}" +
            (next == 0 ? "" : $"  ·  1×{Number(next)}"));
        int count = game.Quantity(i, batch);
        long price = game.Quote(i, batch);
        if (batch == -1 && count == 0) price = game.Quote(i, 1);
        bool open = game.Open(i);
        string text = !open ? T("sealed") : price == 0 ? (n == Route.MaxLevel ? T("done") : $"Max  {Route.MaxLevel - n}") :
            price > Book.Coins ? $"{T("need")}  {Number(price - Book.Coins)}" : $"{T("buy")}×{count} {Number(price)}";
        row.Set("buy", text, enabled: open && count != 0 && price <= Book.Coins);
    }

    void Coating(UiRow row)
    {
        int i = row.Index;
        var c = Route.Coats[i];
        bool owned = Book.Owned[i], unlocked = game.Unlocked(i);
        row.Set("name", T(c.Label));
        row.Set("yield", $"Lv {c.Level}    /    ×{c.Factor}    /    {Number(c.Cost)}");
        string text = owned ? T("done") : !unlocked ?
            (c.Requires != null && !Book.Owned[Array.FindIndex(Route.Coats, x => x.Id == c.Requires)] ?
                T("requires") : $"Lv {c.Level}") :
            c.Cost > Book.Coins ? $"{T("need")}  {Number(c.Cost - Book.Coins)}" : T("buy");
        row.Set("coat", text, enabled: !owned && unlocked && Book.Coins >= c.Cost);
    }
}
