namespace PixelArtStudio.Tools;

/// <summary>
/// Draws wind bones over a layer's fronds: each drag adds a bone from its base to its tip, Shift+drag carries the last
/// one on. Nothing changes until the sway is baked (Enter); Backspace removes the last bone and Esc clears them.
/// </summary>
public sealed class BoneTool : ITool
{
    private bool _drawing;

    public ToolKind Kind => ToolKind.Bone;
    public string Name => "Wind bones";
    public bool Edits => true;

    public void OnDown(IToolContext ctx, ToolInput input)
    {
        _drawing = true;
        ctx.BeginBoneStroke(input.X, input.Y, input.Shift);
    }

    public void OnMove(IToolContext ctx, ToolInput input)
    {
        if (_drawing) ctx.ExtendBoneStroke(input.X, input.Y);
    }

    public void OnUp(IToolContext ctx, ToolInput input)
    {
        if (!_drawing) return;
        ctx.ExtendBoneStroke(input.X, input.Y);
        _drawing = false;
    }

    public void End(IToolContext ctx) => _drawing = false;
}
