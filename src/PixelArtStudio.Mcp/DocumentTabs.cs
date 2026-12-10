using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Mcp;

/// <summary>One open document (a tab) as the tools report it.</summary>
public sealed record OpenDocument(int Id, string Name, string? Path, int Width, int Height, int Frames, int Layers, bool Dirty, bool Active);

/// <summary>Rules shared by the editor and its fakes for open documents.</summary>
public static class DocumentTabs
{
    /// <summary>Most documents open at once (tabs).</summary>
    public const int MaxOpen = 16;

    /// <summary>
    /// True for the untouched start-up tab: an empty, unsaved "Untitled" with no edits. Opening another document
    /// replaces it instead of adding a second tab.
    /// </summary>
    public static bool IsBlankUntitled(SpriteDocument doc, string name, string? path, bool dirty, UndoStack history) =>
        name == "Untitled" && path == null && !dirty && history.Count == 0 && doc.DistinctCels().All(c => c.IsTransparent());

    /// <summary>True when two file paths name the same file: both are made absolute and compared case-insensitively.</summary>
    public static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="name"/> if no taken name matches it (case-insensitively), else the first of "name 2", "name 3", ...
    /// that is free. Keeps tab names unique, so a name always identifies one open sprite.
    /// </summary>
    public static string UniqueName(string name, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name)) return name;
        for (int n = 2; ; n++)
        {
            string candidate = $"{name} {n}";
            if (!used.Contains(candidate)) return candidate;
        }
    }
}
