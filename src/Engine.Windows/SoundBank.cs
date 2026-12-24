using System.Media;

namespace Engine.Windows;

/// <summary>Short WAV effects on a single Windows playback channel. No audio device is required to load.</summary>
public sealed class SoundBank : IDisposable
{
    private readonly Dictionary<string, SoundPlayer> _sounds = new(StringComparer.Ordinal);
    public bool Muted { get; set; }

    public void Load(string id, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (_sounds.ContainsKey(id)) throw new ArgumentException($"Duplicate sound '{id}'.");
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[12];
        if (file.Read(header) != 12 || !header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8))
            throw new InvalidDataException($"Invalid WAV for '{id}'.");
        var player = new SoundPlayer(Path.GetFullPath(path));
        try { player.Load(); }
        catch { player.Dispose(); throw; }
        _sounds.Add(id, player);
    }

    public bool Play(string id)
    {
        var sound = _sounds[id];
        if (Muted) return false;
        sound.Play();
        return true;
    }

    public void Dispose()
    {
        foreach (var sound in _sounds.Values) sound.Dispose();
        _sounds.Clear();
    }
}
