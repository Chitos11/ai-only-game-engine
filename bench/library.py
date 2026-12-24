"""Changes to disposable engine exports and scripted calibration submissions."""
from pathlib import Path

POOL = Path("src/Engine.Core/ComponentPool.cs")
DIFF = Path("src/Engine.Cli/TraceDiff.cs")
REPLAY = Path("src/Engine.Core/Replay.cs")


def edit(path, *changes):
    data = path.read_text()
    for old, new in changes:
        if data.count(old) != 1:
            raise ValueError("outdated mapping in " + path.name)
        data = data.replace(old, new)
    path.write_text(data)


def seed_project(task, seed):
    if task == "engine-order":
        edit(seed / POOL,
             ("    private readonly List<Entity>", "    private long _tail = -1;\n    private readonly List<Entity>"),
             ("        while (index", "        if (entity.Order < _tail)\n            while (index"),
             ("_values.Insert(index, component);", "_values.Insert(index, component);\n        _tail = _owners[^1].Order;"),
             ("_values.RemoveAt(index);", "_values.RemoveAt(index);\n        _tail = owner.Order;"))
    elif task == "engine-longdiff":
        inject_buffer(seed / DIFF)


def apply(task, answer):
    if task == "engine-order":
        order(answer)
    elif task == "engine-memo":
        memo(answer)
    else:
        longdiff(answer)


def order(answer):
    last = "_owners.Count == 0 ? -1 : _owners[^1].Order"
    if answer == "alternate":
        edit(POOL, ("    private long _tail = -1;\n", ""),
             ("if (entity.Order < _tail)\n            while", "while"),
             ("        _tail = _owners[^1].Order;\n", ""), ("        _tail = owner.Order;\n", ""))
    else:
        if answer == "wrong":
            last = "index != 0 ? owner.Order : " + last
        edit(POOL, ("_tail = owner.Order;", f"_tail = {last};"))
    # Removing the last ship would exercise deletion but miss the actual fault.
    remove, expected = ("z", "1, 2") if answer == "near" else ("x", "2, 3")
    Path("tests/Engine.Tests/ConvoyTests.cs").write_text(f"""using Engine.Core;

public class ConvoyTests
{{
    [Fact]
    public void SurvivorsMoveInLaunchOrder()
    {{
        var world = new World();
        world.Spawn("x").Add(1);
        var y = world.Spawn("y");
        world.Spawn("z").Add(3);
        world.Remove("{remove}");
        y.Add(2);
        Assert.Equal([{expected}], world.Components<int>());
    }}
}}
""")


BUFFER = "(long Tick, string Left, string Right)[] compared = [];"
APPEND = "compared = [.. compared, (x.Tick, x.Hash, y.Hash)];"


def inject_buffer(path):
    edit(path, ("long compared = 0;", BUFFER), ("compared++;", APPEND),
         ("compared, tick,", "compared.LongLength, tick,"))


def longdiff(answer):
    if answer in ("near", "wrong"):
        test = "!=" if answer == "near" else "=="
        changes = (BUFFER + "\n        long count = 0;",
                   f"if (firstState {test} null) {APPEND}\n                else count++;",
                   "count + compared.LongLength")
    elif answer == "alternate":
        changes = ("var compared = new List<long>();", "compared.Add(x.Tick);", "compared.Count")
    else:
        changes = ("long compared = 0;", "compared++;", "compared")
    edit(DIFF, *zip((BUFFER, APPEND, "compared.LongLength"), changes))


def memo(answer):
    omit = "[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]"
    end = "long? Seed = null);"
    if answer == "alternate":
        doc = f"long? Seed = null)\n    {{\n        {omit}\n        public string? Memo {{ get; init; }}\n    }}"
        write = "Inputs, m.Seed) { Memo = Memo });"
    else:
        doc = end[:-2] + ",\n        " + omit.replace("[", "[property: ") + " string? Memo = null);"
        write = "Inputs, m.Seed, Memo));"
    guard = ('if (doc.Memo == null && root.TryGetProperty("memo", out _))\n'
             '                throw new InvalidDataException("Expected a string memo.");\n            ')
    edit(REPLAY, ("WhenWritingNull)] " + end, "WhenWritingNull)] " + doc),
         ("public int Format =>", "public string? Memo { get; init; }\n\n    public int Format =>"),
         ("var metadata = new ReplayMetadata", ("" if answer == "wrong" else guard) + "var metadata = new ReplayMetadata"),
         ("doc.Inputs, metadata).Validate()", "doc.Inputs, metadata) { Memo = doc.Memo }.Validate()"),
         ("Inputs, m.Seed));", "Inputs, m.Seed));" if answer == "near" else write),
         ('fields["inputs"] =', 'fields["memo"] = new JsonObject { ["type"] = "string" };\n        fields["inputs"] ='))
