using CommunityToolkit.Mvvm.ComponentModel;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.ViewModels;

/// <summary>A row in the layer list. Edits go through the main view model so they are undoable.</summary>
public sealed class LayerViewModel(MainViewModel owner) : ObservableObject
{
    private string _name = "";
    private bool _visible = true;
    private int _opacityPercent = 100;
    private bool _locked;
    private BlendMode _blend;
    private string _group = "";
    private bool _isLinked;

    public int Index { get; private set; }

    public string Name
    {
        get => _name;
        set
        {
            string trimmed = (value ?? "").Trim();
            if (trimmed.Length == 0 || trimmed == _name) { OnPropertyChanged(); return; }
            _name = trimmed;
            owner.SetLayerName(Index, trimmed);
        }
    }

    public bool Visible
    {
        get => _visible;
        set
        {
            if (!SetProperty(ref _visible, value)) return;
            owner.SetLayerVisible(Index, value);
        }
    }

    public bool Locked
    {
        get => _locked;
        set
        {
            if (!SetProperty(ref _locked, value)) return;
            owner.SetLayerLocked(Index, value);
        }
    }

    public BlendMode Blend
    {
        get => _blend;
        set
        {
            if (!SetProperty(ref _blend, value)) return;
            owner.SetLayerBlend(Index, value);
        }
    }

    /// <summary>The group name; typing a new name makes a group, an empty name leaves the group.</summary>
    public string Group
    {
        get => _group;
        set
        {
            string trimmed = (value ?? "").Trim();
            if (trimmed == _group) return;
            _group = trimmed;
            owner.SetLayerGroup(Index, trimmed.Length == 0 ? null : trimmed);
        }
    }

    public int OpacityPercent => _opacityPercent;

    public bool IsReference { get; private set; }

    /// <summary>The layer's cel in the active frame is shared with other frames.</summary>
    public bool IsLinked
    {
        get => _isLinked;
        internal set => SetProperty(ref _isLinked, value);
    }

    public string Details => IsReference ? "Reference (not exported)" : Blend == BlendMode.Normal ? "" : Blend.ToString();

    internal void Sync(int index, Layer layer)
    {
        Index = index;
        _name = layer.Name;
        _visible = layer.Visible;
        _opacityPercent = (int)Math.Round(layer.Opacity * 100);
        _locked = layer.Locked;
        _blend = layer.Blend;
        _group = layer.Group ?? "";
        IsReference = layer.IsReference;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>A row in the layer group list.</summary>
public sealed class GroupViewModel(MainViewModel owner) : ObservableObject
{
    private bool _visible = true;
    private int _opacityPercent = 100;

    public string Name { get; private set; } = "";

    public bool Visible
    {
        get => _visible;
        set
        {
            if (!SetProperty(ref _visible, value)) return;
            owner.SetGroupVisible(Name, value);
        }
    }

    public int OpacityPercent
    {
        get => _opacityPercent;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (!SetProperty(ref _opacityPercent, clamped)) return;
            owner.SetGroupOpacity(Name, clamped / 100.0);
        }
    }

    internal void Sync(LayerGroup group)
    {
        Name = group.Name;
        _visible = group.Visible;
        _opacityPercent = (int)Math.Round(group.Opacity * 100);
        OnPropertyChanged(string.Empty);
    }
}
