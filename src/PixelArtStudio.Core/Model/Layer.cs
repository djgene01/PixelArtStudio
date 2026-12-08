namespace PixelArtStudio.Core.Model;

/// <summary>How a layer's colours combine with the layers below it.</summary>
public enum BlendMode
{
    Normal,

    /// <summary>Adds the colours (brightens; for glows and light).</summary>
    Add,

    /// <summary>Inverse multiply (brightens more gently than add).</summary>
    Screen,

    /// <summary>Multiplies the colours (darkens; for shadows).</summary>
    Multiply,
}

/// <summary>Layer properties shared by every frame. Pixels live in <see cref="Frame.Cels"/>.</summary>
public sealed class Layer
{
    private double _opacity = 1.0;

    public Layer(string name) => Name = name;

    public string Name { get; set; }
    public bool Visible { get; set; } = true;

    public double Opacity
    {
        get => _opacity;
        set => _opacity = Math.Clamp(value, 0.0, 1.0);
    }

    /// <summary>Locked layers refuse drawing and other pixel edits in the editor.</summary>
    public bool Locked { get; set; }

    public BlendMode Blend { get; set; }

    /// <summary>Name of the <see cref="LayerGroup"/> the layer belongs to, or null.</summary>
    public string? Group { get; set; }

    /// <summary>A tracing reference: shown in the editor but left out of exports, thumbnails and merges.</summary>
    public bool IsReference { get; set; }

    public Layer Clone() => new(Name)
    {
        Visible = Visible,
        Opacity = Opacity,
        Locked = Locked,
        Blend = Blend,
        Group = Group,
        IsReference = IsReference,
    };
}

/// <summary>
/// A named set of layers that can be hidden or faded together. Groups are flat (no nesting) and do not blend in
/// isolation: each member layer is blended on its own, with the group's visibility and opacity applied.
/// </summary>
public sealed class LayerGroup
{
    private double _opacity = 1.0;

    public LayerGroup(string name) => Name = name;

    public string Name { get; set; }
    public bool Visible { get; set; } = true;

    public double Opacity
    {
        get => _opacity;
        set => _opacity = Math.Clamp(value, 0.0, 1.0);
    }

    public LayerGroup Clone() => new(Name) { Visible = Visible, Opacity = Opacity };
}

/// <summary>A named range of frames (an animation such as "idle" or "run"), both ends inclusive.</summary>
public sealed class FrameTag
{
    public FrameTag(string name, int first, int last) => (Name, First, Last) = (name, first, last);

    public string Name { get; set; }
    public int First { get; set; }
    public int Last { get; set; }
    public int Count => Last - First + 1;

    public bool Contains(int frame) => frame >= First && frame <= Last;

    public FrameTag Clone() => new(Name, First, Last);
}
