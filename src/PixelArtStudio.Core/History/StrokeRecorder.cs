using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.History;

/// <summary>
/// Remembers the original pixels of one cel, tile by tile, as a stroke changes it, so starting a stroke costs nothing
/// on a big canvas. Every write must be announced first with <see cref="BeforeWrite"/> or <see cref="Touch"/>;
/// <see cref="CelEdit.FromRecorder"/> then turns the saved tiles into an undo entry.
/// </summary>
public sealed class StrokeRecorder
{
    public const int TileSize = 64;

    private readonly int _tilesX;
    private readonly bool[] _saved;
    private readonly bool[] _dirty;
    private readonly Dictionary<int, uint[]> _tiles = [];
    private readonly List<int> _dirtyList = [];

    public StrokeRecorder(PixelBuffer cel)
    {
        Cel = cel;
        _tilesX = (cel.Width + TileSize - 1) / TileSize;
        int tilesY = (cel.Height + TileSize - 1) / TileSize;
        _saved = new bool[_tilesX * tilesY];
        _dirty = new bool[_saved.Length];
    }

    /// <summary>The cel being recorded.</summary>
    public PixelBuffer Cel { get; }

    /// <summary>The union of the saved tiles (clipped to the cel), or null when nothing was touched.</summary>
    public RectI? TouchedBounds
    {
        get
        {
            var bounds = default(RectI);
            foreach (int tile in _tiles.Keys) bounds = bounds.Union(TileRect(tile));
            return bounds.IsEmpty ? null : bounds;
        }
    }

    /// <summary>Call before writing pixel (x, y). Out-of-range pixels are ignored.</summary>
    public void BeforeWrite(int x, int y)
    {
        if (!Cel.Contains(x, y)) return;
        int tile = y / TileSize * _tilesX + x / TileSize;
        if (!_dirty[tile]) MarkDirty(tile);
    }

    /// <summary>Call before writing anywhere inside <paramref name="rect"/>.</summary>
    public void Touch(RectI rect)
    {
        rect = rect.Intersect(Cel.Bounds);
        if (rect.IsEmpty) return;
        int tx0 = rect.X / TileSize, tx1 = (rect.Right - 1) / TileSize;
        int ty0 = rect.Y / TileSize, ty1 = (rect.Bottom - 1) / TileSize;
        for (int ty = ty0; ty <= ty1; ty++)
        for (int tx = tx0; tx <= tx1; tx++)
        {
            int tile = ty * _tilesX + tx;
            if (!_dirty[tile]) MarkDirty(tile);
        }
    }

    /// <summary>
    /// Puts back the original pixels of every tile written since the last restore. The originals stay saved, so the
    /// stroke can be redrawn (shape previews) and still committed.
    /// </summary>
    public void Restore()
    {
        foreach (int tile in _dirtyList)
        {
            CopyTile(tile, _tiles[tile], toCel: true);
            _dirty[tile] = false;
        }
        _dirtyList.Clear();
    }

    /// <summary>Saved tiles with their original pixels (row-major, tile-rect sized).</summary>
    internal IEnumerable<(RectI Rect, uint[] Pixels)> SavedTiles() => _tiles.Select(t => (TileRect(t.Key), t.Value));

    private void MarkDirty(int tile)
    {
        _dirty[tile] = true;
        _dirtyList.Add(tile);
        if (_saved[tile]) return;
        _saved[tile] = true;
        var rect = TileRect(tile);
        var pixels = new uint[rect.Width * rect.Height];
        _tiles[tile] = pixels;
        CopyTile(tile, pixels, toCel: false);
    }

    private void CopyTile(int tile, uint[] pixels, bool toCel)
    {
        var rect = TileRect(tile);
        for (int y = 0; y < rect.Height; y++)
        {
            int celIndex = (rect.Y + y) * Cel.Width + rect.X;
            if (toCel) Array.Copy(pixels, y * rect.Width, Cel.Pixels, celIndex, rect.Width);
            else Array.Copy(Cel.Pixels, celIndex, pixels, y * rect.Width, rect.Width);
        }
    }

    private RectI TileRect(int tile)
    {
        int x = tile % _tilesX * TileSize, y = tile / _tilesX * TileSize;
        return new RectI(x, y, Math.Min(TileSize, Cel.Width - x), Math.Min(TileSize, Cel.Height - y));
    }
}
