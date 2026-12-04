using System.Text;

namespace OpenBoard.Core;

/// <summary>The icon picker's Emoji tab: categories, and search by Unicode name ("rocket", "flag france").</summary>
public static class EmojiCatalog
{
    public sealed record Category(string Id, string Name, string Glyph, IReadOnlyList<string> Emoji);

    private static readonly List<(string Emoji, string Name)> Entries = new();

    public static readonly IReadOnlyList<Category> Categories = Build();

    public static readonly IReadOnlyList<string> All = Categories.SelectMany(category => category.Emoji).ToList();

    private static readonly HashSet<int> FirstRunes = All.Select(emoji => emoji.EnumerateRunes().First().Value).ToHashSet();

    private static List<Category> Build()
    {
        var categories = new List<Category>();
        foreach (var (id, name, glyph, lines) in EmojiData.Categories)
        {
            var emoji = new List<string>();
            foreach (var line in lines.Split('\n'))
            {
                var parts = line.Split('\t', 2);
                if (parts.Length != 2) continue;
                emoji.Add(parts[0]);
                Entries.Add((parts[0], parts[1].ToLowerInvariant()));
            }
            categories.Add(new Category(id, name, glyph, emoji));
        }
        return categories;
    }

    /// <summary>Every word must appear in the emoji's name.</summary>
    public static List<string> Search(string query)
    {
        var words = query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return All.ToList();
        return Entries.Where(entry => words.All(word => entry.Name.Contains(word, StringComparison.Ordinal)))
            .Select(entry => entry.Emoji).ToList();
    }

    public static bool IsEmoji(Rune rune) =>
        FirstRunes.Contains(rune.Value) || rune.Value is >= 0x1F300 and <= 0x1FAFF or >= 0x2600 and <= 0x27BF;
}
