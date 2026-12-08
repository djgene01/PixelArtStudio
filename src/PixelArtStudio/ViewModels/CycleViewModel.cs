using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Services;

namespace PixelArtStudio.ViewModels;

/// <summary>A row in the colour cycle list. Edits go through the main view model so they are undoable.</summary>
public sealed class CycleViewModel(MainViewModel owner) : ObservableObject
{
    private string _name = "";
    private int _stepMs;
    private bool _reverse;
    private bool _enabled;

    public int Index { get; private set; }
    public int First { get; private set; }
    public int Last { get; private set; }
    public string RangeText => $"Slots {First}-{Last}";

    public string Name
    {
        get => _name;
        set
        {
            string trimmed = (value ?? "").Trim();
            if (trimmed.Length == 0 || trimmed == _name) { OnPropertyChanged(); return; }
            _name = trimmed;
            owner.EditCycle(Index, "Rename colour cycle", c => c.Name = trimmed);
        }
    }

    /// <summary>Milliseconds per step. Out-of-range values are clamped by the model.</summary>
    public int StepMs
    {
        get => _stepMs;
        set
        {
            if (value == _stepMs) return;
            owner.EditCycle(Index, "Colour cycle speed", c => c.StepMs = value, mergeKey: $"cycle-step:{Index}");
        }
    }

    public bool Reverse
    {
        get => _reverse;
        set
        {
            if (!SetProperty(ref _reverse, value)) return;
            owner.EditCycle(Index, "Colour cycle direction", c => c.Reverse = value);
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (!SetProperty(ref _enabled, value)) return;
            owner.EditCycle(Index, value ? "Enable colour cycle" : "Disable colour cycle", c => c.Enabled = value);
        }
    }

    public bool PingPong
    {
        get => _pingPong;
        set
        {
            if (!SetProperty(ref _pingPong, value)) return;
            owner.EditCycle(Index, "Colour cycle ping-pong", c => c.PingPong = value);
        }
    }

    /// <summary>Steps the cycle starts ahead by.</summary>
    public int Offset
    {
        get => _offset;
        set
        {
            if (value == _offset) return;
            owner.EditCycle(Index, "Colour cycle offset", c => c.Offset = value, mergeKey: $"cycle-offset:{Index}");
        }
    }

    /// <summary>Step, blend or dither, as the index of <see cref="CycleInterpolation"/> (bound to a combo box).</summary>
    public int InterpolationIndex
    {
        get => (int)_interpolation;
        set
        {
            var mode = (CycleInterpolation)value;
            if (value < 0 || mode == _interpolation || !Enum.IsDefined(mode)) return;
            _interpolation = mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSmooth));
            owner.EditCycle(Index, "Colour cycle interpolation", c => c.Interpolation = mode);
        }
    }

    /// <summary>True for blend and dither, which use <see cref="SubSteps"/>.</summary>
    public bool IsSmooth => _interpolation != CycleInterpolation.Step;

    /// <summary>In-between images per step for blend and dither. Out-of-range values are clamped by the model.</summary>
    public int SubSteps
    {
        get => _subSteps;
        set
        {
            if (value == _subSteps) return;
            owner.EditCycle(Index, "Colour cycle sub-steps", c => c.SubSteps = value, mergeKey: $"cycle-substeps:{Index}");
        }
    }

    /// <summary>Problems with the cycle's palette range (repeated or shared colours), one per line; empty when fine.</summary>
    public string Warning
    {
        get => _warning;
        internal set
        {
            if (!SetProperty(ref _warning, value)) return;
            OnPropertyChanged(nameof(HasWarning));
        }
    }

    public bool HasWarning => _warning.Length > 0;

    /// <summary>One check box per layer (top layer first); the cycle applies to the checked ones, or to all when none or all are checked.</summary>
    public IReadOnlyList<CycleLayerChoice> LayerChoices { get; private set; } = [];

    /// <summary>"All layers" or the names of the layers the cycle is limited to.</summary>
    public string LayersText { get; private set; } = "All layers";

    internal void ToggleLayer()
    {
        if (_syncing) return;
        var chosen = LayerChoices.Where(c => c.IsChecked).Select(c => c.Index).Order().ToList();
        List<int>? scope = chosen.Count == 0 || chosen.Count == LayerChoices.Count ? null : chosen;
        owner.EditCycle(Index, "Colour cycle layers", c => c.Layers = scope);
    }

    private bool _pingPong;
    private int _offset;
    private CycleInterpolation _interpolation;
    private int _subSteps;
    private string _warning = "";
    private uint[] _swatchColors = [];
    private bool _syncing;

    /// <summary>The colours shown in the cycle's slots right now, left to right.</summary>
    public IReadOnlyList<Brush> RotatedSwatches { get; private set; } = [];

    internal void SetSwatches(uint[] colors)
    {
        if (colors.AsSpan().SequenceEqual(_swatchColors)) return;
        _swatchColors = colors;
        RotatedSwatches = colors.Select(BitmapHelper.ToBrush).ToArray();
        OnPropertyChanged(nameof(RotatedSwatches));
    }

    internal void Sync(int index, ColorCycle cycle)
    {
        Index = index;
        First = cycle.First;
        Last = cycle.Last;
        _name = cycle.Name;
        _stepMs = cycle.StepMs;
        _reverse = cycle.Reverse;
        _enabled = cycle.Enabled;
        _pingPong = cycle.PingPong;
        _offset = cycle.Offset;
        _interpolation = cycle.Interpolation;
        _subSteps = cycle.SubSteps;
        _syncing = true;
        var layers = owner.Document.Layers;
        LayerChoices = Enumerable.Range(0, layers.Count).Reverse()
            .Select(l => new CycleLayerChoice(this, l, layers[l].Name, cycle.Layers?.Contains(l) == true)).ToArray();
        _syncing = false;
        LayersText = cycle.Layers == null ? "All layers"
            : cycle.Layers.Count == 0 ? "No layer"
            : string.Join(", ", cycle.Layers.Where(l => l < layers.Count).Select(l => layers[l].Name));
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>A layer check box in a cycle row's layer list.</summary>
public sealed class CycleLayerChoice(CycleViewModel owner, int index, string name, bool isChecked) : ObservableObject
{
    private bool _isChecked = isChecked;

    public int Index { get; } = index;
    public string Name { get; } = name;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (!SetProperty(ref _isChecked, value)) return;
            owner.ToggleLayer();
        }
    }
}
