using System.Text.Json.Nodes;

namespace Engine.Cli;

/// <summary>Optional model support supplied by Engine.Models. No format dependency in the host.</summary>
public abstract class ModelSource
{
    internal ModelSource() { }
    internal abstract string Manifest { get; }
    internal abstract IReadOnlyCollection<string> LoadNames();
    internal abstract IEnumerable<string> Files();
    internal abstract void Inspect(Action<string, string?, string?> visit);
    internal abstract object Query(Dictionary<string, string> options);
    internal abstract JsonNode Schema();
}
