namespace PixelArtStudio.Core.Model;

/// <summary>How a colour cycle moves between whole steps.</summary>
public enum CycleInterpolation
{
    /// <summary>Jump one slot per step (the classic look).</summary>
    Step,

    /// <summary>Fade each slot towards the next colour over the step's sub-steps (adds in-between colours).</summary>
    Blend,

    /// <summary>Glide with an ordered (Bayer 4x4) dither between the two colours, so only palette colours are shown.</summary>
    Dither,
}

/// <summary>
/// Colour cycling over a contiguous range of palette slots, the classic "palette swap" animation: every
/// <see cref="StepMs"/> the colours of slots <see cref="First"/> to <see cref="Last"/> rotate by one place.
/// Pixels are not changed; the rotation is applied when the sprite is shown or exported.
/// </summary>
public sealed class ColorCycle
{
    public const int MinStepMs = 20;
    public const int MaxStepMs = 10_000;
    public const int DefaultStepMs = 100;

    public const int MinSubSteps = 1;
    public const int MaxSubSteps = 16;
    public const int DefaultSubSteps = 4;

    private int _stepMs = DefaultStepMs;
    private int _subSteps = DefaultSubSteps;

    public string Name { get; set; } = "Cycle";

    /// <summary>First palette slot of the range (inclusive).</summary>
    public int First { get; set; }

    /// <summary>Last palette slot of the range (inclusive).</summary>
    public int Last { get; set; }

    /// <summary>Time per one-slot step, clamped to 20..10000 ms and rounded to 10 ms.</summary>
    public int StepMs
    {
        get => _stepMs;
        set => _stepMs = Math.Clamp((int)Math.Round(value / 10.0) * 10, MinStepMs, MaxStepMs);
    }

    /// <summary>Rotate towards lower slots instead of higher ones.</summary>
    public bool Reverse { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Rotate forwards then back again (0, 1, ..., n-1, n-2, ..., 1) instead of wrapping around.</summary>
    public bool PingPong { get; set; }

    /// <summary>Steps the cycle is already advanced at time 0, so cycles over the same speed can run out of phase. Wrapped to the period.</summary>
    public int Offset { get; set; }

    /// <summary>How the cycle moves between whole steps; <see cref="CycleInterpolation.Step"/> jumps.</summary>
    public CycleInterpolation Interpolation { get; set; }

    /// <summary>In-between images per step for blend and dither, clamped to 1..16.</summary>
    public int SubSteps
    {
        get => _subSteps;
        set => _subSteps = Math.Clamp(value, MinSubSteps, MaxSubSteps);
    }

    /// <summary>Layer indices the cycle applies to; null applies it to every layer.</summary>
    public List<int>? Layers { get; set; }

    /// <summary>Whether the cycle applies to layer <paramref name="layerIndex"/>.</summary>
    public bool AppliesTo(int layerIndex) => Layers == null || Layers.Contains(layerIndex);

    /// <summary>Sub-steps per step that the cycle actually shows: 1 for step mode, else <see cref="SubSteps"/>.</summary>
    public int Quanta => Interpolation == CycleInterpolation.Step ? 1 : SubSteps;

    /// <summary>
    /// The cycle's position at <paramref name="elapsedMs"/> in sub-step units (rotation x <see cref="Quanta"/> + sub-step),
    /// including the offset. Ping-pong folds into a triangle wave, so the value always lies between rotation
    /// value / Quanta and the one after. In step mode it equals <see cref="RotationAt"/> of whole steps.
    /// </summary>
    public int PhaseAt(long elapsedMs)
    {
        elapsedMs = Math.Max(0, elapsedMs);
        int q = Quanta;
        if (q == 1) return RotationAt(elapsedMs / StepMs);
        long period = (long)PeriodSteps * q;
        long total = elapsedMs * q / StepMs + (long)Offset * q;
        long p = (total % period + period) % period;
        long top = (long)(Length - 1) * q;
        return (int)(!PingPong || p <= top ? p : period - p);
    }

    /// <summary>Number of slots in the range.</summary>
    public int Length => Last - First + 1;

    /// <summary>Steps before the cycle repeats: the length, or 2 x (length - 1) when ping-ponging.</summary>
    public int PeriodSteps => PingPong ? Math.Max(1, 2 * (Length - 1)) : Length;

    /// <summary>The rotation (0..length-1) after <paramref name="steps"/> steps, including the offset.</summary>
    public int RotationAt(long steps)
    {
        int period = PeriodSteps;
        int p = (int)(((steps + Offset) % period + period) % period);
        return p < Length ? p : period - p;
    }

    public ColorCycle Clone() => new()
    {
        Name = Name,
        First = First,
        Last = Last,
        StepMs = StepMs,
        Reverse = Reverse,
        Enabled = Enabled,
        PingPong = PingPong,
        Offset = Offset,
        Interpolation = Interpolation,
        SubSteps = SubSteps,
        Layers = Layers == null ? null : [.. Layers],
    };
}
