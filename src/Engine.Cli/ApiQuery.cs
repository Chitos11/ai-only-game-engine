using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;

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
        ["ModelProfile"] = "models.md", ["Model3D"] = "models.md",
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
    private static bool Visible(MethodBase? method) =>
        method != null && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly);

    private static IEnumerable<MemberInfo> Members(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static |
            BindingFlags.Instance | BindingFlags.DeclaredOnly;
        // Avoid resolving nested renderers whose interfaces can belong to an optional library.
        IEnumerable<MemberInfo> members = type.GetConstructors(flags).Where(Visible);
        members = members.Concat(type.GetProperties(flags).Where(p => Visible(p.GetMethod) || Visible(p.SetMethod)))
            .Concat(type.GetEvents(flags).Where(e => Visible(e.AddMethod)))
            .Concat(type.GetFields(flags).Where(f => !f.IsSpecialName && (f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly)))
            .Concat(type.GetMethods(flags).Where(m => !m.IsSpecialName && Visible(m)));
        foreach (var member in members)
        {
            if (member.IsDefined(typeof(CompilerGeneratedAttribute)) || member.Name.StartsWith('<')) continue;
            try
            {
                // Exclude unusable overloads from both discovery and signature lookup.
                if (member is MethodBase method) _ = method.GetParameters();
            }
            catch (FileNotFoundException ex) when (ex.FileName?.StartsWith("Engine.", StringComparison.Ordinal) == true)
            {
                continue;
            }
            yield return member;
        }
    }

    private static Type Receiver(MethodInfo method)
    {
        var type = method.GetParameters()[0].ParameterType;
        if (type.IsByRef) type = type.GetElementType()!;
        return type.IsGenericType ? type.GetGenericTypeDefinition() : type;
    }

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // CLI JSON only. Keep C# generic brackets readable without changing any existing command.
    internal static string Serialize(object result) => JsonSerializer.Serialize(result, Json);

    internal static object Read(string? name, Dictionary<string, string> options)
    {
        int Number(string option, int fallback, int minimum)
        {
            if (!options.TryGetValue(option, out var value)) return fallback;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= minimum) return n;
            throw new ArgumentException($"Expected {option} of at least {minimum}.");
        }

        int from = Number("--from", 0, 0), limit = Number("--limit", int.MaxValue, 1);
        string? find = options.GetValueOrDefault("--find");
        if (find != null && name != null) throw new ArgumentException("Use api NAME or api --find TEXT separately.");
        var types = EngineTypes().Distinct().OrderBy(Qualified, StringComparer.Ordinal).ToArray();
        var extensions = types.Where(t => t.IsDefined(typeof(ExtensionAttribute)))
            .SelectMany(Members).OfType<MethodInfo>().Where(m => m.IsDefined(typeof(ExtensionAttribute)))
            .ToLookup(Receiver);
        IEnumerable<MemberInfo> Available(Type type) => Members(type).Concat(extensions[type]);

        string? title = null, guide = null, declaration = null, baseType = null;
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
            declaration = ApiSignature.Declaration(type);
            if (ApiSignature.Parent(type) is { } parent)
                baseType = Qualified(parent.IsGenericType ? parent.GetGenericTypeDefinition() : parent);
            var formatter = new ApiSignature();
            entries = Available(type).Select(m => (Member: m, Text: formatter.Format(m)))
                .OrderBy(x => x.Member is ConstructorInfo ? 0 : 1)
                .ThenBy(x => x.Member.Name, StringComparer.Ordinal)
                .ThenBy(x => x.Text, StringComparer.Ordinal).Select(x => x.Text);
        }
        else if (find != null)
        {
            bool Match(string text) => text.Contains(find, StringComparison.OrdinalIgnoreCase);
            entries = types.Where(t => Match(Simple(t))).Select(Qualified)
                .Concat(types.SelectMany(t => Available(t).Where(m => m is not ConstructorInfo && Match(m.Name))
                    .Select(m => Qualified(t) + "." + m.Name))).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        }
        else entries = types.Select(Qualified);

        var all = entries.ToArray();
        int available = Math.Max(0, all.Length - from);
        object Page(int count) => new { ok = true, type = title, declaration, baseType, guide, from, items = all.Skip(from).Take(count),
            remaining = available - count };
        int size = Math.Min(available, limit);
        if (options.ContainsKey("--limit")) return Page(size);
        // Find the largest prefix fitting the actual encoded JSON plus the terminating LF.
        int low = 0;
        while (low < size)
        {
            int mid = low + (size - low + 1) / 2;
            if (Serialize(Page(mid)).Length < 4000) low = mid;
            else size = mid - 1;
        }
        return Page(low);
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
