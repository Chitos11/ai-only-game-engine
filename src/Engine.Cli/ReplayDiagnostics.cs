using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>Only the field name may be copied to a shareable draft.</summary>
internal sealed class ReplayMismatch(string fieldName, string message) : ArgumentException(message)
{
    public string Field => fieldName;
}

internal sealed class ReplayDiagnostics
{
    private readonly List<(string Field, string Message)> _warnings = [];

    public IEnumerable<string> WarningFields => _warnings.Select(w => w.Field);

    public void Warn(string field, string message) => _warnings.Add((field, message));

    public void CheckScene(ReplayMetadata metadata, string current, SceneList? list, bool allow)
    {
        var original = metadata.SceneHashes;
        string[] changed = original == null || list == null ? [] :
            original.Keys.Union(list.Hashes.Keys).Where(key =>
                original.GetValueOrDefault(key) != list.Hashes.GetValueOrDefault(key)).Order(StringComparer.Ordinal).ToArray();
        if (metadata.SceneHash == current && changed.Length == 0 && (original == null) == (list == null)) return;
        string message = $"Replay sceneHash {metadata.SceneHash} differs from current sceneHash {current}.";
        if (changed.Length > 0) message += $" Changed scenes: {string.Join(", ", changed)}.";
        else if (list != null && original != null) message += $" The default start scene changed to '{list.Start}'.";
        if (!allow) throw new ReplayMismatch("sceneHash", message + " Use --scene-mismatch allow to replay anyway.");
        _warnings.Add(("sceneHash", message));
    }

    public void CheckGame(ReplayMetadata recorded, ReplayMetadata current)
    {
        if (recorded.TickRate != current.TickRate)
            throw new ReplayMismatch("tickRate", $"Replay tickRate {recorded.TickRate} differs from current tickRate {current.TickRate}.");
        CheckSeed(recorded.Seed, current.Seed);
        CheckVersion("engineVersion", recorded.EngineVersion, current.EngineVersion);
        CheckVersion("gameVersion", recorded.GameVersion, current.GameVersion);
    }

    public static void CheckSeed(long? recorded, long? current)
    {
        static string Value(long? seed) => seed?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "absent";
        if (recorded != current)
            throw new ReplayMismatch("seed", $"Replay seed {Value(recorded)} differs from current seed {Value(current)}.");
    }

    private void CheckVersion(string field, string recorded, string current)
    {
        if (recorded.Split('+')[0] != current.Split('+')[0])
            _warnings.Add((field, $"Replay {field} '{recorded}' differs from current {field} '{current}'."));
    }

    public CanvasView? View { get; set; }
    public VerificationImages? VerificationImages { get; set; }

    public string Serialize(object result)
    {
        if (_warnings.Count == 0 && View == null) return GameJson.Write(result);
        var body = JsonObject.Create(GameJson.ToElement(result))!;
        AddDetails(body);
        return GameJson.Write(body);
    }

    public void AddDetails(JsonObject body)
    {
        if (View is { } view)
        {
            static JsonObject Dimensions(System.Drawing.Size size) =>
                new() { ["width"] = size.Width, ["height"] = size.Height };
            body["window"] = Dimensions(view.Window);
            body["canvas"] = Dimensions(view.Canvas);
        }
        if (_warnings.Count != 0)
            body["warnings"] = new JsonArray(_warnings.Select(w => (JsonNode)w.Message).ToArray());
    }
}
