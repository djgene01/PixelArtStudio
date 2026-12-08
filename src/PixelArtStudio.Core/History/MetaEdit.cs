using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.History;

/// <summary>
/// The non-pixel state of a document: palette, colour cycles, layer properties, groups, tags and frame durations.
/// </summary>
public sealed class DocumentMeta
{
    private Palette _palette = new();
    private List<ColorCycle> _cycles = [];
    private List<Layer> _layers = [];
    private List<LayerGroup> _groups = [];
    private List<FrameTag> _tags = [];
    private List<WindRig> _windRigs = [];
    private StackRig? _stackRig;
    private List<int> _durations = [];

    public static DocumentMeta Capture(SpriteDocument doc) => new()
    {
        _palette = doc.Palette.Clone(),
        _cycles = doc.Cycles.Select(c => c.Clone()).ToList(),
        _layers = doc.Layers.Select(l => l.Clone()).ToList(),
        _groups = doc.Groups.Select(g => g.Clone()).ToList(),
        _tags = doc.Tags.Select(t => t.Clone()).ToList(),
        _windRigs = doc.WindRigs.Select(r => r.Clone()).ToList(),
        _stackRig = doc.StackRig?.Clone(),
        _durations = doc.Frames.Select(f => f.DurationMs).ToList(),
    };

    /// <summary>Restores the captured state. Layers and frames that no longer exist are skipped.</summary>
    public void Apply(SpriteDocument doc)
    {
        doc.Palette = _palette.Clone();
        doc.Cycles.Clear();
        doc.Cycles.AddRange(_cycles.Select(c => c.Clone()));
        doc.Groups.Clear();
        doc.Groups.AddRange(_groups.Select(g => g.Clone()));
        doc.Tags.Clear();
        doc.Tags.AddRange(_tags.Select(t => t.Clone()));
        doc.WindRigs.Clear();
        doc.WindRigs.AddRange(_windRigs.Select(r => r.Clone()));
        doc.StackRig = _stackRig?.Clone();
        for (int i = 0; i < Math.Min(_layers.Count, doc.Layers.Count); i++)
        {
            var (layer, saved) = (doc.Layers[i], _layers[i]);
            layer.Name = saved.Name;
            layer.Visible = saved.Visible;
            layer.Opacity = saved.Opacity;
            layer.Locked = saved.Locked;
            layer.Blend = saved.Blend;
            layer.Group = saved.Group;
            layer.IsReference = saved.IsReference;
        }
        for (int i = 0; i < Math.Min(_durations.Count, doc.Frames.Count); i++)
            doc.Frames[i].DurationMs = _durations[i];
    }

    internal long SizeBytes => 256 + _palette.Colors.Count * sizeof(uint) + _cycles.Count * 64 + _layers.Count * 96 +
                               _groups.Count * 64 + _tags.Count * 64 + _windRigs.Sum(r => 96 + r.Bones.Sum(b => 48 + b.Points.Count * 16)) +
                               (_stackRig == null ? 0 : 64 + _stackRig.Bones.Sum(b => 96 + b.Layers.Count * sizeof(int)) +
                                   _stackRig.Animations.Sum(a => 64 + a.Keys.Count * 64)) +
                               _durations.Count * sizeof(int);
}

/// <summary>An undo step for changes that touch no pixels, so no cels are copied.</summary>
/// <param name="mergeKey">Consecutive edits with the same non-null key collapse into one entry.</param>
public sealed class MetaEdit(string name, DocumentMeta before, DocumentMeta after, string? mergeKey = null) : IMergeableUndoEntry
{
    private DocumentMeta _after = after;

    public string Name { get; } = name;
    public string? MergeKey { get; } = mergeKey;
    public long SizeBytes => before.SizeBytes + _after.SizeBytes;

    public void Undo(SpriteDocument doc) => before.Apply(doc);

    public void Redo(SpriteDocument doc) => _after.Apply(doc);

    public bool TryMerge(IUndoEntry next)
    {
        if (MergeKey == null || next is not MetaEdit edit || edit.MergeKey != MergeKey) return false;
        _after = edit._after;
        return true;
    }
}
