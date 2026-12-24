using System.Text.Json;

namespace Engine.Core;

/// <summary>Versioned game data. A failed write never truncates an existing slot.</summary>
public sealed class SaveSlot<T> where T : notnull
{
    private sealed record Envelope<TData>(int Version, TData Data);
    private readonly string _path;
    private readonly int _version;

    public SaveSlot(string path, int version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(version);
        _path = Path.GetFullPath(path);
        _version = version;
    }

    public bool Exists => File.Exists(_path);

    public T Read()
    {
        try
        {
            // Earlier versions can have a completely different payload.
            var saved = GameJson.Read<Envelope<JsonElement>>(_path);
            if (saved.Version != _version)
                throw new InvalidDataException($"Save version {saved.Version} does not match {_version}.");
            return GameJson.FromElement<T>(saved.Data) ?? throw new InvalidDataException("Missing save data.");
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid save JSON.", ex); }
    }

    public void Write(T data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var text = GameJson.Write(new Envelope<T>(_version, data));
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string scratch = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(scratch, text);
            File.Move(scratch, _path, true);
        }
        finally { File.Delete(scratch); }
    }
}
