using System.Text.Json.Nodes;
using Engine.Core;

namespace Engine.Cli;

/// <summary>Only the field name may be copied to a shareable draft.</summary>
internal sealed class ReplayMismatch(string fieldName, string message) : ArgumentException(message)
{
    public string Field => fieldName;
}

internal sealed class ReplayDiagnostics(bool hideVersions = false)
{
    private readonly List<(string Field, string Message)> _warnings = [];

    public IEnumerable<string> WarningFields => _warnings.Select(w => w.Field);

    public void Warn(string field, string message) => _warnings.Add((field, message));

    public void CheckScene(string recorded, string current, bool allow)
    {
        if (recorded == current) return;
        string message = $"Replay sceneHash {recorded} differs from current sceneHash {current}.";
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
            _warnings.Add((field, hideVersions ? $"Replay {field} differs from the current version." :
                $"Replay {field} '{recorded}' differs from current {field} '{current}'."));
    }

    public string Serialize(object result)
    {
        if (_warnings.Count == 0) return GameJson.Write(result);
        var body = JsonObject.Create(GameJson.ToElement(result))!;
        AddWarnings(body);
        return GameJson.Write(body);
    }

    public void AddWarnings(JsonObject body)
    {
        if (_warnings.Count != 0)
            body["warnings"] = new JsonArray(_warnings.Select(w => (JsonNode)w.Message).ToArray());
    }
}
