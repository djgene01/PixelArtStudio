namespace PixelArtStudio.Core.Model;

/// <summary>One frond of a wind rig: a polyline from its base (first point) to its tip.</summary>
public sealed class WindBone
{
    public const int MaxPoints = 64;

    /// <summary>Joints in canvas pixels, base first.</summary>
    public List<(double X, double Y)> Points { get; set; } = [];

    /// <summary>How strongly this frond bends, times the rig's amplitude. 0..4.</summary>
    public double Gain { get; set; } = 1;

    /// <summary>
    /// How far the gust reaches the tip after the base, as a fraction of the period (0..1). Null picks a fixed
    /// value from the bone index and the rig's seed, so fronds do not move in lock step.
    /// </summary>
    public double? Lag { get; set; }

    /// <summary>Radius in pixels around the base that stays fixed. 0..16.</summary>
    public double Thickness { get; set; } = 2;

    public WindBone Clone() => new() { Points = [.. Points], Gain = Gain, Lag = Lag, Thickness = Thickness };
}

/// <summary>
/// A wind rig: bones laid over the fronds of one layer, bent by a looping gust so the layer sways. The rig is only a
/// description; <see cref="SpriteDocument.BakeWind"/> writes the bent cels into frames.
/// </summary>
public sealed class WindRig
{
    public const int MaxBones = 32;
    public const int MinPeriodMs = 200;
    public const int MaxPeriodMs = 60_000;
    public const double MaxAmplitudeRad = 1.5;

    private int _periodMs = 1600;

    /// <summary>Index of the layer the rig bends.</summary>
    public int Layer { get; set; }

    /// <summary>The plant's root; pixels within 1.5 px of it never move.</summary>
    public (double X, double Y) Root { get; set; }

    public List<WindBone> Bones { get; set; } = [];

    /// <summary>Bend of a tip at full gust, in radians (before each bone's gain).</summary>
    public double AmplitudeRad { get; set; } = 0.25;

    /// <summary>Length of one gust loop, clamped to 200..60000 ms.</summary>
    public int PeriodMs
    {
        get => _periodMs;
        set => _periodMs = Math.Clamp(value, MinPeriodMs, MaxPeriodMs);
    }

    /// <summary>How the bend grows towards the tip: u^Stiffness, where u runs 0 at the base to 1 at the tip.</summary>
    public double Stiffness { get; set; } = 1.6;

    /// <summary>Picks the default lag of each bone.</summary>
    public int Seed { get; set; }

    /// <summary>The frame whose cel is the rest pose.</summary>
    public int SourceFrame { get; set; }

    /// <summary>Move each pixel by its segment's rounded displacement without rotating it (keeps clusters intact).</summary>
    public bool IntegerOffsets { get; set; }

    public WindRig Clone() => new()
    {
        Layer = Layer,
        Root = Root,
        Bones = Bones.Select(b => b.Clone()).ToList(),
        AmplitudeRad = AmplitudeRad,
        PeriodMs = PeriodMs,
        Stiffness = Stiffness,
        Seed = Seed,
        SourceFrame = SourceFrame,
        IntegerOffsets = IntegerOffsets,
    };

    /// <summary>
    /// Clamps the numbers to their ranges and drops bones with fewer than two distinct points or non-finite values.
    /// Returns false when no bone is left.
    /// </summary>
    public bool Normalize()
    {
        Bones.RemoveAll(b => b.Points.Count < 2 || b.Points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)) ||
                             b.Points.Zip(b.Points.Skip(1)).All(z => z.First == z.Second));
        while (Bones.Count > MaxBones) Bones.RemoveAt(Bones.Count - 1);
        foreach (var bone in Bones)
        {
            if (bone.Points.Count > WindBone.MaxPoints) bone.Points.RemoveRange(WindBone.MaxPoints, bone.Points.Count - WindBone.MaxPoints);
            bone.Gain = Clamp(bone.Gain, 0, 4, 1);
            bone.Thickness = Clamp(bone.Thickness, 0, 16, 2);
            if (bone.Lag is { } lag) bone.Lag = Clamp(lag, 0, 1, 0);
        }
        AmplitudeRad = Clamp(AmplitudeRad, 0, MaxAmplitudeRad, 0.25);
        Stiffness = Clamp(Stiffness, 0.1, 8, 1.6);
        if (!double.IsFinite(Root.X) || !double.IsFinite(Root.Y)) Root = Bones.Count > 0 ? Bones[0].Points[0] : (0, 0);
        SourceFrame = Math.Max(SourceFrame, 0);
        return Bones.Count > 0;
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
