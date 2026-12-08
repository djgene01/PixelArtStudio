using System.Numerics;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Core.Drawing;

/// <summary>
/// The colour remap of a document's colour cycles at one moment. A pixel whose colour equals a palette colour in
/// a cycle's slot range is shown as the colour currently rotated into that slot; every other colour is unchanged.
/// </summary>
public sealed class ColorCycleMap
{
    private const int MinTableSize = 1024;

    private readonly uint[] _keys;
    private readonly uint[] _values;
    private readonly uint[] _next;
    private readonly byte[] _threshold;
    private readonly int _shift;
    private readonly Dictionary<long, ColorCycleMap?> _scoped = [];
    private Palette? _palette;
    private IReadOnlyList<ColorCycle>? _cycles;
    private int[]? _steps;

    /// <summary>4x4 ordered-dither thresholds (0..15).</summary>
    private static readonly byte[] Bayer4 = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    private ColorCycleMap(int capacity)
    {
        int size = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(MinTableSize, capacity * 2));
        _keys = new uint[size];
        _values = new uint[size];
        _next = new uint[size];
        _threshold = new byte[size];
        _shift = 32 - BitOperations.Log2((uint)size);
    }

    /// <summary>
    /// True when some colour is dithered, so <see cref="MapAt"/> (with the pixel's canvas position) must be used
    /// instead of <see cref="Map"/>.
    /// </summary>
    public bool NeedsPosition { get; private set; }

    /// <summary>
    /// How far each cycle has rotated at <paramref name="elapsedMs"/>, in cycle order; -1 for a cycle that is
    /// disabled or does not fit the palette. A step-mode cycle gives whole steps; a blend or dither cycle gives
    /// sub-steps (rotation x <see cref="ColorCycle.Quanta"/> + sub-step). Two times with equal values give the same map.
    /// </summary>
    public static int[] StepsAt(Palette palette, IReadOnlyList<ColorCycle> cycles, long elapsedMs)
    {
        var steps = new int[cycles.Count];
        for (int i = 0; i < cycles.Count; i++)
        {
            var c = cycles[i];
            bool valid = c.Enabled && c.First >= 0 && c.Last < palette.Colors.Count && c.Length >= 2;
            steps[i] = valid ? c.PhaseAt(elapsedMs) : -1;
        }
        return steps;
    }

    /// <summary>The map at <paramref name="elapsedMs"/>, or null when no cycle has moved (nothing to remap).</summary>
    public static ColorCycleMap? Build(Palette palette, IReadOnlyList<ColorCycle> cycles, long elapsedMs) =>
        Build(palette, cycles, StepsAt(palette, cycles, elapsedMs));

    /// <summary>The map for the given per-cycle steps (from <see cref="StepsAt"/>), or null when every step is 0 or -1.</summary>
    public static ColorCycleMap? Build(Palette palette, IReadOnlyList<ColorCycle> cycles, int[] steps)
    {
        if (!steps.Any(s => s > 0)) return null;
        var map = BuildCore(palette, cycles, steps);
        if (cycles.Where((c, i) => steps[i] >= 0).Any(c => c.Layers != null))
        {
            map._palette = palette;
            map._cycles = [.. cycles];
            map._steps = steps;
        }
        return map;
    }

    /// <summary>True when some moving cycle applies only to some layers, so <see cref="ForLayer"/> must be used per layer.</summary>
    public bool IsScoped => _cycles != null;

    /// <summary>
    /// The map for the pixels of layer <paramref name="layerIndex"/>: this map when no cycle is layer-scoped, else one
    /// built from only the cycles that apply to that layer (null when none of them moves). Cached by cycle set; thread-safe.
    /// </summary>
    public ColorCycleMap? ForLayer(int layerIndex)
    {
        if (_cycles == null) return this;
        var steps = (int[])_steps!.Clone();
        long signature = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            if (steps[i] >= 0 && !_cycles[i].AppliesTo(layerIndex)) steps[i] = -1;
            else if (i < 63) signature |= 1L << i;
        }
        lock (_scoped)
        {
            if (_scoped.TryGetValue(signature, out var cached)) return cached;
            var built = steps.Any(s => s > 0) ? BuildCore(_palette!, _cycles, steps) : null;
            _scoped[signature] = built;
            return built;
        }
    }

    private static ColorCycleMap BuildCore(Palette palette, IReadOnlyList<ColorCycle> cycles, int[] steps)
    {

        int capacity = 0;
        for (int i = 0; i < cycles.Count; i++)
            if (steps[i] >= 0) capacity += cycles[i].Length;

        var map = new ColorCycleMap(capacity);
        var colors = palette.Colors;
        for (int i = 0; i < cycles.Count; i++)
        {
            int v = steps[i];
            if (v < 0) continue;
            var c = cycles[i];
            int n = c.Length;
            int quanta = c.Quanta;
            int s = v / quanta, q = v % quanta;
            for (int k = 0; k < n; k++)
            {
                uint key = colors[c.First + k];
                uint current = colors[c.First + SourceSlot(c, k, s)];
                if (q == 0)
                {
                    map.TryAdd(key, current);
                    continue;
                }
                uint next = colors[c.First + SourceSlot(c, k, s + 1)];
                if (c.Interpolation == CycleInterpolation.Blend)
                    map.TryAdd(key, Lerp(current, next, q, quanta));
                else if (map.TryAdd(key, current, next, (byte)(q * 16 / quanta)))
                    map.NeedsPosition = true;
            }
        }
        return map;
    }

    /// <summary>The slot (0-based in the range) whose colour is shown in slot <paramref name="k"/> after <paramref name="rotation"/> whole steps.</summary>
    public static int SourceSlot(ColorCycle c, int k, int rotation)
    {
        int n = c.Length;
        return c.Reverse ? ((k + rotation) % n + n) % n : ((k - rotation) % n + n) % n;
    }

    /// <summary>
    /// Which cycle slot each colour belongs to, by the same first-claim rule as <see cref="Build(Palette, IReadOnlyList{ColorCycle}, int[])"/>
    /// (enabled cycles that fit the palette, in order, then slots in order).
    /// </summary>
    public static SlotLookup BuildSlotLookup(Palette palette, IReadOnlyList<ColorCycle> cycles)
    {
        var slots = new Dictionary<uint, int>();
        var lengths = new int[cycles.Count];
        var colors = palette.Colors;
        for (int i = 0; i < cycles.Count; i++)
        {
            var c = cycles[i];
            if (!c.Enabled || c.First < 0 || c.Last >= colors.Count || c.Length < 2) continue;
            lengths[i] = c.Length;
            for (int k = 0; k < c.Length; k++)
            {
                uint key = colors[c.First + k];
                if (key >> 24 != 0) slots.TryAdd(key, i << 8 | k);
            }
        }
        return new SlotLookup(slots, lengths);
    }

    /// <summary>Per-channel sRGB lerp from <paramref name="a"/> to <paramref name="b"/> by num/den, alpha included.</summary>
    private static uint Lerp(uint a, uint b, int num, int den)
    {
        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            int ca = (int)(a >> shift) & 0xFF, cb = (int)(b >> shift) & 0xFF;
            int c = (ca * (den - num) + cb * num + den / 2) / den;
            result |= (uint)c << shift;
        }
        return result;
    }

    /// <summary>
    /// The colour to show for <paramref name="argb"/> at canvas pixel (<paramref name="x"/>, <paramref name="y"/>);
    /// differs from <see cref="Map"/> only for dithered colours.
    /// </summary>
    public uint MapAt(uint argb, int x, int y)
    {
        if (argb >> 24 == 0) return argb;
        int mask = _keys.Length - 1;
        for (int i = Slot(argb); ; i = (i + 1) & mask)
        {
            uint key = _keys[i];
            if (key == argb)
                return Bayer4[(y & 3) * 4 + (x & 3)] < _threshold[i] ? _next[i] : _values[i];
            if (key == 0) return argb;
        }
    }

    /// <summary>The colour to show for <paramref name="argb"/>.</summary>
    public uint Map(uint argb)
    {
        if (argb >> 24 == 0) return argb;
        int mask = _keys.Length - 1;
        for (int i = Slot(argb); ; i = (i + 1) & mask)
        {
            uint key = _keys[i];
            if (key == argb) return _values[i];
            if (key == 0) return argb;
        }
    }

    /// <summary>
    /// Adds a mapping unless the colour already has one (the first cycle and slot win). With a dither
    /// <paramref name="threshold"/> above 0, pixels whose Bayer value is below it show <paramref name="next"/>.
    /// Returns whether a dithered mapping was added.
    /// </summary>
    private bool TryAdd(uint key, uint value, uint next = 0, byte threshold = 0)
    {
        if (key >> 24 == 0) return false;
        int mask = _keys.Length - 1;
        for (int i = Slot(key); ; i = (i + 1) & mask)
        {
            if (_keys[i] == key) return false;
            if (_keys[i] != 0) continue;
            _keys[i] = key;
            _values[i] = value;
            _next[i] = next;
            _threshold[i] = threshold;
            return threshold > 0;
        }
    }

    private int Slot(uint key) => (int)((key * 2654435761u) >> _shift);
}

/// <summary>Maps a colour to the cycle slot that claims it (see <see cref="ColorCycleMap.BuildSlotLookup"/>).</summary>
public sealed class SlotLookup
{
    private readonly Dictionary<uint, int> _slots;
    private readonly int[] _lengths;

    internal SlotLookup(Dictionary<uint, int> slots, int[] lengths)
    {
        _slots = slots;
        _lengths = lengths;
    }

    /// <summary>True when no colour belongs to a cycle.</summary>
    public bool IsEmpty => _slots.Count == 0;

    /// <summary>cycle &lt;&lt; 8 | slot for a colour in a cycle, or -1.</summary>
    public int SlotOf(uint argb) => argb >> 24 != 0 && _slots.TryGetValue(argb, out int v) ? v : -1;

    /// <summary>Pixel counts per cycle and slot ([cycle][slot]; empty for a cycle not in the lookup).</summary>
    public int[][] Count(uint[] pixels)
    {
        var counts = _lengths.Select(n => new int[n]).ToArray();
        foreach (uint c in pixels)
        {
            int v = SlotOf(c);
            if (v >= 0) counts[v >> 8][v & 0xFF]++;
        }
        return counts;
    }

    /// <summary>The slot count of cycle <paramref name="cycle"/> (0 when it is disabled or does not fit the palette).</summary>
    public int LengthOf(int cycle) => (uint)cycle < (uint)_lengths.Length ? _lengths[cycle] : 0;
}
