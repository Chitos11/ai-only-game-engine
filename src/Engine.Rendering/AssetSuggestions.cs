namespace Engine.Rendering;

internal static class AssetSuggestions
{
    public static string[] Closest(string name, IEnumerable<string> names) =>
        names.OrderBy(key => Distance(name, key)).Take(20).ToArray();

    // Bound the edit-distance table even for a malformed, exceptionally long name.
    private static int Distance(string name, string key)
    {
        if (name == key) return 0;
        if (name.Length > 64 || key.Length > 64) return Math.Max(name.Length, key.Length);
        Span<int> row = stackalloc int[key.Length + 1];
        for (int j = 0; j <= key.Length; j++) row[j] = j;
        for (int i = 0; i < name.Length; i++)
        {
            int diagonal = row[0]++;
            for (int j = 0; j < key.Length; j++)
            {
                int above = row[j + 1];
                int cost = char.ToUpperInvariant(name[i]) == char.ToUpperInvariant(key[j]) ? 0 : 1;
                row[j + 1] = Math.Min(diagonal + cost, Math.Min(row[j], above) + 1);
                diagonal = above;
            }
        }
        return row[^1];
    }
}
