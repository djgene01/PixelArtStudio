namespace PixelArtStudio.Tools;

/// <summary>
/// Draws flow guides for a flow fill: each drag adds a guide from upstream to downstream, Shift+drag carries the last
/// one on. Nothing is painted until the fill is applied (Enter); Backspace removes the last guide and Esc clears them.
/// </summary>
public sealed class FlowTool : ITool
{
    private bool _drawing;

    public ToolKind Kind => ToolKind.Flow;
    public string Name => "Flow fill";
    public bool Edits => true;

    public void OnDown(IToolContext ctx, ToolInput input)
    {
        _drawing = true;
        ctx.BeginFlowStroke(input.X, input.Y, input.Shift);
    }

    public void OnMove(IToolContext ctx, ToolInput input)
    {
        if (_drawing) ctx.ExtendFlowStroke(input.X, input.Y);
    }

    public void OnUp(IToolContext ctx, ToolInput input)
    {
        if (!_drawing) return;
        ctx.ExtendFlowStroke(input.X, input.Y);
        _drawing = false;
    }

    public void End(IToolContext ctx) => _drawing = false;
}
