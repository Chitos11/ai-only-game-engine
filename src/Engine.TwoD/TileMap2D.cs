using System.Numerics;

namespace Engine.TwoD;

/// <summary>A rectangular character grid. Adjacent solid tiles on each row share a collider.</summary>
public sealed class TileMap2D
{
    private readonly string[] _rows;
    private readonly Rect2D[] _solids;

    public TileMap2D(string[] rows, int tileSize, char solid = '#')
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tileSize);
        if (rows.Length == 0 || string.IsNullOrEmpty(rows[0]) ||
            rows.Any(r => r == null || r.Length != rows[0].Length))
            throw new InvalidDataException("Expected non-empty tile rows of equal width.");
        _rows = (string[])rows.Clone();
        TileSize = tileSize;
        Size = new(checked(Columns * tileSize), checked(Rows * tileSize));
        var solids = new List<Rect2D>();
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
        {
            if (this[x, y] != solid) continue;
            int first = x;
            while (x + 1 < Columns && this[x + 1, y] == solid) x++;
            solids.Add(new(first * tileSize, y * tileSize, (x + 1 - first) * tileSize, tileSize));
        }
        _solids = solids.ToArray();
    }

    public int TileSize { get; }
    public int Columns => _rows[0].Length;
    public int Rows => _rows.Length;
    public Vector2 Size { get; }
    public char this[int x, int y] => _rows[y][x];
    public ReadOnlySpan<Rect2D> Solids => _solids;
    public IEnumerable<Vector2> Find(char marker)
    {
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
            if (this[x, y] == marker) yield return new Vector2(x + 0.5f, y + 0.5f) * TileSize;
    }
}
