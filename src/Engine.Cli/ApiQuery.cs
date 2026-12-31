using System.Globalization;
using System.Reflection;
using Engine.Core;

namespace Engine.Cli;

/// <summary>Inspect only the engine libraries resolved by the host, without loading game data.</summary>
internal static class ApiQuery
{
    internal sealed class NameError(object details) : Exception
    {
        public object Details => details;
    }

    private static readonly Dictionary<string, string> Guides = new()
    {
        ["CollisionSpace2D"] = "collision-2d.md", ["CollisionBody2D"] = "collision-2d.md",
        ["CollisionSpace3D"] = "collision-3d.md", ["CollisionBody3D"] = "collision-3d.md",
        ["Pathfinder2D"] = "pathfinding.md", ["PathWalk2D"] = "pathfinding.md",
        ["SaveSlot"] = "saves.md", ["GameClock"] = "gameplay-time.md", ["GameTime"] = "gameplay-time.md",
        ["Frame2D"] = "offscreen-gpu.md", ["RenderCommand"] = "offscreen-gpu.md",
        ["ControlState"] = "drive.md", ["InputProfile"] = "drive.md",
        ["UiProfile"] = "ui.md", ["UiLayout"] = "ui.md", ["SoundProfile"] = "music.md",
        ["ImageProfile"] = "images.md", ["ParticleEffect"] = "particles.md"
    };

    private static IEnumerable<Type> EngineTypes()
    {
        string paths = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "";
        foreach (string path in paths.Split(Path.PathSeparator))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!name.StartsWith("Engine.", StringComparison.Ordinal) || name == "Engine.Tests" ||
                name.EndsWith(".resources", StringComparison.Ordinal)) continue;
            foreach (var type in Assembly.Load(new AssemblyName(name)).GetExportedTypes())
                if (type.Namespace?.StartsWith("Engine.", StringComparison.Ordinal) == true)
                    yield return type;
        }
    }

    private static string Simple(Type type) => type.Name.Split('`')[0];
    private static string Qualified(Type type) => type.Namespace + "." + ApiSignature.TypeName(type);
    private static IEnumerable<MemberInfo> Members(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        // GetMembers also resolves nested types. A private renderer can implement an interface
        // from a geometry library that a 2D game deliberately does not ship.
        IEnumerable<MemberInfo> members = type.GetConstructors(flags);
        members = members.Concat(type.GetProperties(flags)).Concat(type.GetEvents(flags))
            .Concat(type.GetFields(flags)).Concat(type.GetMethods(flags));
        foreach (var member in members)
        {
            if (member is MethodInfo { IsSpecialName: true } or FieldInfo { IsSpecialName: true } ||
                member.Name.StartsWith('<')) continue;
            try
            {
                // Both discovery and signature lookup must omit an unusable overload, not its type.
                if (member is MethodBase method) _ = method.GetParameters();
            }
            catch (FileNotFoundException ex) when (ex.FileName?.StartsWith("Engine.", StringComparison.Ordinal) == true)
            {
                continue;
            }
            yield return member;
        }
    }

    internal static object Read(string? name, Dictionary<string, string> options)
    {
        int Number(string option, int fallback, int minimum)
        {
            if (!options.TryGetValue(option, out var value)) return fallback;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= minimum) return n;
            throw new ArgumentException($"Expected {option} of at least {minimum}.");
        }

        int from = Number("--from", 0, 0), limit = Number("--limit", 20, 1);
        string? find = options.GetValueOrDefault("--find");
        if (find != null && name != null) throw new ArgumentException("Use api NAME or api --find TEXT separately.");
        var types = EngineTypes().Distinct().OrderBy(Qualified, StringComparer.Ordinal).ToArray();
        string? title = null, guide = null;
        IEnumerable<string> entries;
        if (name != null)
        {
            var matches = types.Where(t => name == Simple(t) || name == t.Namespace + "." + Simple(t) ||
                name == ApiSignature.TypeName(t) || name == Qualified(t)).ToArray();
            if (matches.Length > 1)
                throw new NameError(new { ok = false, error = "Ambiguous type. Use one of the candidates.", candidates = matches.Select(Qualified) });
            if (matches.Length == 0)
            {
                string key = name.Split('.').Last().Split('<')[0].ToUpperInvariant();
                var suggestions = types.OrderBy(t => Distance(key, Simple(t).ToUpperInvariant())).Take(5).Select(Qualified);
                throw new NameError(new { ok = false, error = "Unknown type. Try api --find TEXT.", suggestions });
            }
            var type = matches[0];
            title = Qualified(type);
            if (Guides.TryGetValue(Simple(type), out var file)) guide = "docs/" + file;
            var formatter = new ApiSignature();
            entries = Members(type).Select(formatter.Format);
        }
        else if (find != null)
        {
            bool Match(string text) => text.Contains(find, StringComparison.OrdinalIgnoreCase);
            entries = types.Where(t => Match(Simple(t))).Select(Qualified)
                .Concat(types.SelectMany(t => Members(t).Where(m => m is not ConstructorInfo && Match(m.Name))
                    .Select(m => Qualified(t) + "." + m.Name))).Distinct(StringComparer.Ordinal);
        }
        else entries = types.Select(Qualified);

        var all = entries.Order(StringComparer.Ordinal).ToArray();
        int available = Math.Max(0, all.Length - from);
        object Page(int count) => new { ok = true, type = title, guide, from, items = all.Skip(from).Take(count),
            remaining = available - count };
        int size = Math.Min(available, limit);
        // Count escaped JSON and the terminating LF. Explicit limits allow longer listings.
        if (!options.ContainsKey("--limit"))
            while (size > 0 && GameJson.Write(Page(size)).Length >= 4000) size--;
        return Page(size);
    }

    private static int Distance(string left, string right)
    {
        int[] row = Enumerable.Range(0, right.Length + 1).ToArray();
        for (int i = 0; i < left.Length; i++)
        {
            int previous = row[0]++;
            for (int j = 0; j < right.Length; j++)
            {
                int cost = previous + (left[i] == right[j] ? 0 : 1);
                previous = row[j + 1];
                row[j + 1] = Math.Min(cost, 1 + Math.Min(row[j], previous));
            }
        }
        return row[^1];
    }
}
