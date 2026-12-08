using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Services;

namespace PixelArtStudio.ViewModels;

/// <summary>Where the gradient tool takes its colours from.</summary>
public enum GradientSource { PrimaryToSecondary, SwatchRange, Cycle }

/// <summary>Tool options, layer effects and properties, linked cels, reference images, tags, tweening and cycle warnings.</summary>
public sealed partial class MainViewModel
{
    public const string AllFramesTag = "All frames";

    public static int[] DitherPercents { get; } = [25, 50, 75];
    public static GradientShape[] GradientShapes { get; } = Enum.GetValues<GradientShape>().Where(s => s != GradientShape.Flow).ToArray();
    public static DitherKind[] DitherKinds { get; } = Enum.GetValues<DitherKind>();
    public static GradientRegion[] GradientRegions { get; } = Enum.GetValues<GradientRegion>();
    public static BlendMode[] BlendModes { get; } = Enum.GetValues<BlendMode>();
    public static IReadOnlyList<PixelFont> TextFonts => PixelFont.All;

    public ObservableCollection<GroupViewModel> Groups { get; } = [];
    public bool HasGroups => Groups.Count > 0;
    public ObservableCollection<string> GroupNames { get; } = [];

    /// <summary>"All frames" followed by the tag names, for the timeline's playback range.</summary>
    public ObservableCollection<string> PlaybackTags { get; } = [AllFramesTag];

    private string? _playbackTag;

    // ---- Dither brush ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DitherLevel))]
    private int _ditherPercent = 50;

    public int DitherLevel => Math.Clamp(DitherPercent, 1, 100) * Dither.Solid / 100;

    // ---- Gradient ----

    /// <summary>Index into <see cref="GradientSource"/>: primary to secondary, selected swatches, selected cycle.</summary>
    [ObservableProperty]
    private int _gradientSourceIndex;

    [ObservableProperty]
    private GradientShape _selectedGradientShape;

    [ObservableProperty]
    private DitherKind _selectedGradientDither = DitherKind.Bayer;

    [ObservableProperty]
    private bool _gradientRepeat;

    [ObservableProperty]
    private GradientRegion _selectedGradientRegion;

    public GradientOptions GradientOptions =>
        new(SelectedGradientShape, SelectedGradientDither, GradientRepeat, SelectedGradientRegion, _selection);

    public IReadOnlyList<uint>? GradientColors()
    {
        switch ((GradientSource)GradientSourceIndex)
        {
            case GradientSource.SwatchRange:
                if (_swatchFirst < 0)
                {
                    StatusMessage = "Select palette swatches for the gradient first: click one, then Shift+click another.";
                    return null;
                }
                return Document.Palette.Range(_swatchFirst, _swatchLast);
            case GradientSource.Cycle:
                if (SelectedCycle is not { } selected || selected.Index >= Document.Cycles.Count)
                {
                    StatusMessage = "Select a colour cycle in the list first; the gradient paints its palette slots in order.";
                    return null;
                }
                var cycle = Document.Cycles[selected.Index];
                StatusMessage = $"Gradient over {cycle.Name}: palette slots {cycle.First}-{cycle.Last} are painted in order, so the cycle animates them.";
                return Document.Palette.Range(cycle.First, cycle.Last);
            default:
                return [_primary, _secondary];
        }
    }

    // ---- Text ----

    [ObservableProperty]
    private string _textContent = "TEXT";

    [ObservableProperty]
    private PixelFont _textFont = PixelFont.Regular5x7;

    [ObservableProperty]
    private int _textScale = 1;

    /// <summary>Outline the text in the secondary colour.</summary>
    [ObservableProperty]
    private bool _textOutline;

    [ObservableProperty]
    private bool _textShadow;

    [ObservableProperty]
    private string _textShadowHex = "#000000";

    public void PlaceText(int x, int y)
    {
        if (string.IsNullOrEmpty(TextContent))
        {
            StatusMessage = "Type the text in the Text options first.";
            return;
        }
        uint? shadow = null;
        if (TextShadow)
        {
            if (!ColorUtil.TryParseHex(TextShadowHex, out uint parsed))
            {
                StatusMessage = "The shadow colour must be #RRGGBB or #RRGGBBAA.";
                return;
            }
            shadow = parsed;
        }
        PixelBuffer pixels;
        try
        {
            var style = new TextStyle(_primary, Math.Clamp(TextScale, 1, TextRenderer.MaxScale), Outline: TextOutline ? _secondary : null, Shadow: shadow);
            pixels = TextRenderer.Render(TextContent.Replace("\\n", "\n"), TextFont, style);
        }
        catch (ArgumentException ex)
        {
            StatusMessage = ex.Message;
            return;
        }
        StartFloating(pixels, x, y, "Text");
        StatusMessage = "Drag the text into place, then press Enter (Esc keeps it where it is).";
    }

    // ---- Layer effects ----

    [RelayCommand]
    private void OutlineLayer()
    {
        FinishPendingEdits();
        if (RefuseLocked("outline it")) return;
        if (_dialogs.AskOutline(ColorUtil.ToHex(_primary)) is not { } o) return;
        ApplyEffect(o.Inner ? "Inner outline" : "Outline", o.AllFrames,
            (cel, region, recorder) => Effects.Outline(cel, o.Color, o.Inner, o.Corners, region, recorder));
    }

    [RelayCommand]
    private void DropShadowLayer()
    {
        FinishPendingEdits();
        if (RefuseLocked("add a shadow")) return;
        if (_dialogs.AskShadow(ColorUtil.ToHex(_primary)) is not { } s) return;
        ApplyEffect("Drop shadow", s.AllFrames, (cel, region, recorder) => Effects.DropShadow(cel, s.Color, s.Dx, s.Dy, region, recorder));
    }

    /// <summary>Runs an effect on the selection (or the whole active cel) as one undo step, in this frame or every frame.</summary>
    private void ApplyEffect(string name, bool allFrames, Func<PixelBuffer, RectI?, StrokeRecorder?, RectI?> effect)
    {
        var region = _selection;
        string where = region == null ? "the layer" : "the selection";
        if (allFrames)
        {
            int layer = _activeLayer;
            int changed = 0;
            ApplyStructural(name, d =>
            {
                foreach (var cel in d.Frames.Select(f => f.Cels[layer]).Distinct(ReferenceEqualityComparer.Instance).Cast<PixelBuffer>())
                    if (effect(cel, region, null) != null) changed++;
            });
            StatusMessage = changed == 0 ? $"{name}: nothing to change in {where}." : $"{name} applied to {where} in every frame.";
            return;
        }

        var recorder = BeginStroke();
        var bounds = effect(ActiveCel, region, recorder);
        Commit(name);
        RaiseCanvasChanged(bounds);
        StatusMessage = bounds == null ? $"{name}: nothing to change in {where}." : $"{name} applied to {where}.";
    }

    // ---- Layer properties and groups ----

    internal void SetLayerLocked(int index, bool locked)
    {
        if (_syncingLists || index >= Document.Layers.Count) return;
        ApplyStructural(locked ? "Lock layer" : "Unlock layer", d => d.Layers[index].Locked = locked, syncLists: false, thumbnails: false, pixels: false);
    }

    internal void SetLayerBlend(int index, BlendMode mode)
    {
        if (_syncingLists || index >= Document.Layers.Count) return;
        ApplyStructural("Blend mode", d => d.Layers[index].Blend = mode, syncLists: false, pixels: false);
        Layers.FirstOrDefault(l => l.Index == index)?.Sync(index, Document.Layers[index]);
    }

    internal void SetLayerGroup(int index, string? group)
    {
        if (_syncingLists || index >= Document.Layers.Count || Document.Layers[index].Group == group) return;
        ApplyStructural(group == null ? "Leave group" : "Layer group", d => d.Layers[index].Group = group, pixels: false);
    }

    internal void SetGroupVisible(string name, bool visible)
    {
        if (_syncingLists || Document.FindGroup(name) == null) return;
        ApplyStructural(visible ? "Show group" : "Hide group", d => d.FindGroup(name)!.Visible = visible, syncLists: false, pixels: false);
    }

    internal void SetGroupOpacity(string name, double opacity)
    {
        if (_syncingLists || Document.FindGroup(name) == null) return;
        ApplyStructural("Group opacity", d => d.FindGroup(name)!.Opacity = opacity, mergeKey: $"group-opacity:{name}", syncLists: false, pixels: false);
    }

    // ---- Linked cels and reference images ----

    [RelayCommand]
    private void LinkCelAllFrames()
    {
        if (Document.Frames.Count < 2)
        {
            StatusMessage = "There is only one frame; add frames to link the cel into.";
            return;
        }
        int frame = _activeFrame, layer = _activeLayer;
        ApplyStructural("Link cel", d =>
        {
            var cel = d.GetCel(frame, layer);
            foreach (var f in d.Frames) f.Cels[layer] = cel;
        });
        StatusMessage = $"{Document.Layers[layer].Name} now shows this frame's cel in all {Document.Frames.Count} frames. Drawing on it changes every frame.";
    }

    [RelayCommand]
    private void LinkCelPrevious()
    {
        if (_activeFrame == 0)
        {
            StatusMessage = "The first frame has no previous frame to link to.";
            return;
        }
        int frame = _activeFrame, layer = _activeLayer;
        ApplyStructural("Link cel to previous frame", d => d.LinkCels(layer, frame - 1, frame));
        StatusMessage = $"Frame {frame + 1} now shares {Document.Layers[layer].Name} with frame {frame}.";
    }

    [RelayCommand]
    private void UnlinkCel()
    {
        if (!Document.IsLinked(_activeFrame, _activeLayer))
        {
            StatusMessage = "This cel is not linked.";
            return;
        }
        if (!CheckExtraCels(1)) return;
        int frame = _activeFrame, layer = _activeLayer;
        ApplyStructural("Unlink cel", d => d.UnlinkCel(frame, layer));
        StatusMessage = $"Frame {frame + 1} has its own copy of {Document.Layers[layer].Name} now.";
    }

    [RelayCommand]
    private void AddReferenceImage()
    {
        FinishPendingEdits();
        string? path = _dialogs.OpenFile(DialogService.ImageFilter, "Add Reference Image");
        if (path == null) return;
        PixelBuffer image;
        try
        {
            image = ImageImporter.LoadPixels(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _dialogs.ShowError($"Could not load {Path.GetFileName(path)}.\n\n{ex.Message}");
            return;
        }
        if (!CheckExtraCels(1)) return;
        ApplyStructural("Add reference image", d => d.AddReferenceLayer(image, Path.GetFileNameWithoutExtension(path)), thumbnails: false);
        StatusMessage = "Added a locked reference layer on top at 50% opacity. It shows here but is left out of exports.";
    }

    /// <summary>Marks the layers whose cel in the active frame is shared with other frames.</summary>
    private void RefreshLinkMarks()
    {
        foreach (var row in Layers)
            if (row.Index < Document.Layers.Count) row.IsLinked = Document.IsLinked(_activeFrame, row.Index);
    }

    // ---- Frames: linked frames, tags and tweening ----

    [RelayCommand]
    private void AddLinkedFrame()
    {
        int index = 0;
        ApplyStructural("New linked frame", d => index = d.AddLinkedFrame(_activeFrame));
        ActiveFrameIndex = index;
        StatusMessage = "Added a frame that shares every cel with the one before. Use Frame > Unlink cel before drawing changes for this frame only.";
    }

    [RelayCommand]
    private void TagFrames()
    {
        var existing = Document.Tags.FirstOrDefault(t => t.Contains(_activeFrame));
        string name = existing?.Name ?? $"Tag {Document.Tags.Count + 1}";
        int first = existing?.First ?? _activeFrame, last = existing?.Last ?? _activeFrame;
        if (_dialogs.AskTag(name, first + 1, last + 1, Document.Frames.Count) is not { } tag) return;
        ApplyStructural("Tag frames", d =>
        {
            if (d.FindTag(tag.Name) is { } same) (same.First, same.Last) = (tag.First - 1, tag.Last - 1);
            else d.Tags.Add(new FrameTag(tag.Name, tag.First - 1, tag.Last - 1));
        }, thumbnails: false, pixels: false);
        StatusMessage = $"Frames {tag.First}-{tag.Last} are tagged '{tag.Name}'. Pick the tag next to Play to loop it, or export one file per tag.";
    }

    [RelayCommand]
    private void RemoveTag()
    {
        var tag = Document.FindTag(_playbackTag) ?? Document.Tags.FirstOrDefault(t => t.Contains(_activeFrame));
        if (tag == null)
        {
            StatusMessage = "No tag holds this frame. Pick a tag next to Play to remove it.";
            return;
        }
        string name = tag.Name;
        ApplyStructural("Remove tag", d => d.Tags.RemoveAll(t => t.Name == name), thumbnails: false, pixels: false);
        StatusMessage = $"Removed tag '{name}'.";
    }

    [RelayCommand]
    private void TweenLayer()
    {
        FinishPendingEdits();
        if (RefuseLocked("move it")) return;
        int from = _activeFrame, layer = _activeLayer;
        if (_dialogs.AskTween(Math.Max(from + 2, Document.Frames.Count)) is not { } t) return;
        int to = t.ToFrame - 1;
        if (to <= from)
        {
            StatusMessage = $"Pick a later frame than this one (frame {from + 1}).";
            return;
        }
        int missing = Math.Max(0, to - (Document.Frames.Count - 1));
        if (missing > 0 && !t.AddMissingFrames)
        {
            StatusMessage = $"The sprite has {Document.Frames.Count} frames. Tick Add missing frames to tween to frame {to + 1}.";
            return;
        }
        if (!CheckExtraCels(to - from)) return;
        ApplyStructural("Tween layer", d =>
        {
            while (d.Frames.Count <= to) d.AddLinkedFrame(d.Frames.Count - 1);
            d.TweenLayer(layer, from, to, t.Dx, t.Dy, t.Easing);
        });
        StatusMessage = $"Moved {Document.Layers[layer].Name} by ({t.Dx}, {t.Dy}) over frames {from + 1}-{to + 1}.";
    }

    /// <summary>The tag to play, or "All frames".</summary>
    public string SelectedPlaybackTag
    {
        get => _playbackTag ?? AllFramesTag;
        set
        {
            // Null comes from the combo box losing its item (a removed tag); keep the current choice then.
            if (_syncingLists || value == null) return;
            _playbackTag = value == AllFramesTag ? null : value;
            OnPropertyChanged();
        }
    }

    /// <summary>The frames playback loops over: the chosen tag's, or all of them.</summary>
    private (int First, int Last) PlaybackRange() =>
        Document.FindTag(_playbackTag) is { } tag ? (tag.First, tag.Last) : (0, Document.Frames.Count - 1);

    // ---- Cycle warnings ----

    /// <summary>Updates the warning mark on each cycle row and returns the warnings.</summary>
    private List<CycleWarning> RefreshCycleWarnings()
    {
        var warnings = Document.CycleWarnings();
        for (int i = 0; i < Cycles.Count; i++)
            Cycles[i].Warning = string.Join("\n", warnings.Where(w => w.Cycle == i).Select(w => w.Message));
        return warnings;
    }

    /// <summary>Refreshes the cycle warnings and shows the first one in the status bar.</summary>
    private void AnnounceCycleWarnings()
    {
        var warnings = RefreshCycleWarnings();
        if (warnings.Count == 0) return;
        StatusMessage = $"Warning: {warnings[0].Message}" + (warnings.Count > 1 ? $" ({warnings.Count - 1} more in the colour cycle list.)" : "");
    }

    // ---- Lists ----

    /// <summary>Groups, tags, link marks and cycle warnings; part of <see cref="SyncLists"/>.</summary>
    private void SyncFeatureLists()
    {
        for (int i = 0; i < Frames.Count; i++)
            Frames[i].TagText = string.Join(", ", Document.Tags.Where(t => t.Contains(i)).Select(t => t.Name));

        while (Groups.Count > Document.Groups.Count) Groups.RemoveAt(Groups.Count - 1);
        while (Groups.Count < Document.Groups.Count) Groups.Add(new GroupViewModel(this));
        for (int i = 0; i < Groups.Count; i++) Groups[i].Sync(Document.Groups[i]);
        if (!GroupNames.SequenceEqual(Document.Groups.Select(g => g.Name)))
        {
            GroupNames.Clear();
            foreach (var g in Document.Groups) GroupNames.Add(g.Name);
        }

        // Update the tag list in place: clearing it would deselect the combo box, which then writes null back after the sync.
        if (_playbackTag != null && Document.FindTag(_playbackTag) == null) _playbackTag = null;
        var tagNames = Document.Tags.Select(t => t.Name).ToList();
        for (int i = PlaybackTags.Count - 1; i >= 1; i--)
            if (!tagNames.Contains(PlaybackTags[i])) PlaybackTags.RemoveAt(i);
        for (int i = 0; i < tagNames.Count; i++)
        {
            int at = PlaybackTags.IndexOf(tagNames[i]);
            if (at < 0) PlaybackTags.Insert(i + 1, tagNames[i]);
            else if (at != i + 1) PlaybackTags.Move(at, i + 1);
        }

        RefreshLinkMarks();
        RefreshCycleWarnings();
    }

    // ---- Flow fill ----

    private readonly List<List<(int X, int Y)>> _flowStrokes = [];

    /// <summary>The flow tool's guides, upstream point first, in canvas pixels.</summary>
    public IReadOnlyList<IReadOnlyList<(int X, int Y)>> FlowStrokes => _flowStrokes;

    /// <summary>Pixels of flow for one trip through the cycle's colours.</summary>
    [ObservableProperty]
    private double _flowBandLength = 12;

    /// <summary>Noise added to the bands, in colours.</summary>
    [ObservableProperty]
    private double _flowJitter;

    [ObservableProperty]
    private GradientRegion _selectedFlowRegion = GradientRegion.Opaque;

    /// <summary>Draw the flow direction as arrows over the canvas while the flow tool has guides.</summary>
    [ObservableProperty]
    private bool _showFlowField;

    partial void OnShowFlowFieldChanged(bool value) => OverlayChanged?.Invoke();

    public void BeginFlowStroke(int x, int y, bool continueLast)
    {
        if (!(continueLast && _flowStrokes.Count > 0)) _flowStrokes.Add([]);
        ExtendFlowStroke(x, y);
        StatusMessage = $"{_flowStrokes.Count} flow guide(s). Draw from upstream to downstream; Shift+drag carries the last one on, " +
                        "Backspace removes it, Esc clears, Enter fills the selected cycle along them.";
    }

    public void ExtendFlowStroke(int x, int y)
    {
        if (_flowStrokes.Count == 0) return;
        var stroke = _flowStrokes[^1];
        if (stroke.Count > 0 && stroke[^1] == (x, y)) return;
        stroke.Add((x, y));
        OverlayChanged?.Invoke();
    }

    /// <summary>The field of the current guides (those with two different points), or null when there are none.</summary>
    public FlowField? CurrentFlowField()
    {
        var guides = _flowStrokes.Where(s => s.Distinct().Count() >= 2)
            .Select(s => new FlowGuide(s.Select(p => ((double)p.X, (double)p.Y)).ToList())).ToList();
        if (guides.Count == 0) return null;
        try
        {
            return new FlowField(guides, Math.Max(1, FlowBandLength), Math.Max(0, FlowJitter));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    [RelayCommand]
    private void RemoveLastFlowStroke()
    {
        if (_flowStrokes.Count == 0) return;
        _flowStrokes.RemoveAt(_flowStrokes.Count - 1);
        StatusMessage = $"{_flowStrokes.Count} flow guide(s) left.";
        OverlayChanged?.Invoke();
    }

    [RelayCommand]
    private void ClearFlowStrokes()
    {
        if (_flowStrokes.Count == 0) return;
        _flowStrokes.Clear();
        StatusMessage = "Flow guides cleared.";
        OverlayChanged?.Invoke();
    }

    /// <summary>Paints the selected cycle's slots along the guides as one undo step, then clears the guides.</summary>
    [RelayCommand]
    private void ApplyFlowFill()
    {
        if (SelectedCycle is not { } selected || selected.Index >= Document.Cycles.Count)
        {
            StatusMessage = "Select a colour cycle in the list first; the flow fill paints its palette slots along the guides.";
            return;
        }
        var cycle = Document.Cycles[selected.Index];
        if (cycle.First < 0 || cycle.Last >= Document.Palette.Colors.Count || cycle.Length < 2)
        {
            StatusMessage = $"{cycle.Name} does not cover two or more palette slots.";
            return;
        }
        if (_flowStrokes.Count > 0 && CurrentFlowField() is null)
        {
            StatusMessage = "The flow guides are too short or too many. Drag longer guides, or press Esc and start again.";
            return;
        }
        if (CurrentFlowField() is not { } field)
        {
            StatusMessage = "Draw flow guides first: drag from upstream to downstream.";
            return;
        }
        if (!Document.Layers[_activeLayer].Visible)
        {
            StatusMessage = "The active layer is hidden. Show it to fill on it.";
            return;
        }
        if (RefuseLocked("fill on it")) return;

        var bounds = _selection?.Intersect(ActiveCel.Bounds) ?? ActiveCel.Bounds;
        if ((long)bounds.Width * bounds.Height > FlowField.MaxPixels)
        {
            StatusMessage = "The flow fill covers too many pixels; select a smaller area first.";
            return;
        }
        var start = field.GuidePoints(0)[0];
        if (SelectedFlowRegion == GradientRegion.Contiguous && !bounds.Contains((int)start.X, (int)start.Y))
        {
            StatusMessage = "The first guide starts outside the canvas or selection. Contiguous fills from there; start it inside.";
            return;
        }
        var ramp = Document.Palette.Range(cycle.First, cycle.Last);
        var options = new GradientOptions(GradientShape.Flow, SelectedGradientDither, true, SelectedFlowRegion, _selection, field);
        var recorder = BeginStroke();
        RectI? painted;
        try
        {
            painted = Gradient.Fill(ActiveCel, ramp, (int)start.X, (int)start.Y, (int)start.X, (int)start.Y, options, recorder);
        }
        catch (ArgumentException ex)
        {
            CancelStroke();
            StatusMessage = ex.Message;
            return;
        }
        Commit("Flow fill");
        if (painted is not { } p)
        {
            StatusMessage = "Nothing was painted: the region is empty (Opaque needs painted pixels).";
            return;
        }
        Invalidate(p);
        _flowStrokes.Clear();
        OverlayChanged?.Invoke();
        StatusMessage = $"Flow fill over {cycle.Name}: forward rotation now runs downstream along the guides.";
    }

    // ---- Wind sway ----

    private readonly List<List<(int X, int Y)>> _boneStrokes = [];

    /// <summary>The bone tool's bones, base point first, in canvas pixels.</summary>
    public IReadOnlyList<IReadOnlyList<(int X, int Y)>> BoneStrokes => _boneStrokes;

    public void BeginBoneStroke(int x, int y, bool continueLast)
    {
        if (!(continueLast && _boneStrokes.Count > 0)) _boneStrokes.Add([]);
        ExtendBoneStroke(x, y);
        StatusMessage = $"{_boneStrokes.Count} wind bone(s). Drag from each frond's base to its tip; Shift+drag carries the last one on, " +
                        "Backspace removes it, Esc clears, Enter bakes the sway of the active layer.";
    }

    public void ExtendBoneStroke(int x, int y)
    {
        if (_boneStrokes.Count == 0) return;
        var stroke = _boneStrokes[^1];
        if (stroke.Count > 0 && stroke[^1] == (x, y)) return;
        stroke.Add((x, y));
        OverlayChanged?.Invoke();
    }

    [RelayCommand]
    private void RemoveLastBone()
    {
        if (_boneStrokes.Count == 0) return;
        _boneStrokes.RemoveAt(_boneStrokes.Count - 1);
        StatusMessage = $"{_boneStrokes.Count} wind bone(s) left.";
        OverlayChanged?.Invoke();
    }

    [RelayCommand]
    private void ClearBones()
    {
        if (_boneStrokes.Count == 0) return;
        _boneStrokes.Clear();
        StatusMessage = "Wind bones cleared.";
        OverlayChanged?.Invoke();
    }

    /// <summary>
    /// Asks for the sway settings, then stores a wind rig over the drawn bones on the active layer and bakes it into frames
    /// from the active frame on, as one undo step.
    /// </summary>
    [RelayCommand]
    private void BakeWindSway()
    {
        FinishPendingEdits();
        var bones = _boneStrokes.Select(Simplified).Where(s => s.Count >= 2).Take(WindRig.MaxBones).ToList();
        if (bones.Count == 0)
        {
            StatusMessage = "Draw wind bones first: drag from each frond's base to its tip.";
            return;
        }
        if (RefuseLocked("bake wind on it")) return;
        if (Document.Layers[_activeLayer].IsReference)
        {
            StatusMessage = "Reference layers cannot sway. Pick the layer with the fronds.";
            return;
        }

        var (period, hint) = SuggestWindPeriod();
        if (_dialogs.AskWind(period, hint) is not { } settings) return;
        int from = _activeFrame, layer = _activeLayer;
        int missing = Math.Max(0, from + settings.Frames - Document.Frames.Count);
        if (missing > 0 && !settings.AddMissingFrames)
        {
            StatusMessage = $"The sprite has {Document.Frames.Count} frames. Tick Add missing frames to bake {settings.Frames} frames from frame {from + 1}.";
            return;
        }
        if (!CheckExtraCels(settings.Frames)) return;

        var rig = new WindRig
        {
            Layer = layer,
            Root = bones[0][0],
            Bones = bones.Select(b => new WindBone { Points = b }).ToList(),
            AmplitudeRad = settings.AmplitudeRad,
            PeriodMs = settings.PeriodMs,
            Stiffness = settings.Stiffness,
            SourceFrame = from,
            IntegerOffsets = settings.IntegerOffsets,
        };
        if (!rig.Normalize())
        {
            StatusMessage = "The wind bones are too short. Drag longer bones.";
            return;
        }
        if (Warp.Work(rig, Document.Width, Document.Height) > Warp.MaxWork)
        {
            StatusMessage = "Too many bone segments for a canvas this size. Draw fewer or straighter bones.";
            return;
        }
        // A new bake replaces the layer's earlier rig, so rigs do not pile up.
        ApplyStructural("Wind sway", d =>
        {
            d.WindRigs.RemoveAll(r => r.Layer == layer);
            if (d.WindRigs.Count >= SpriteDocument.MaxWindRigs) d.WindRigs.RemoveAt(0);
            d.WindRigs.Add(rig);
            d.BakeWind(d.WindRigs.Count - 1, settings.Frames, settings.AddMissingFrames, from);
        });
        _boneStrokes.Clear();
        OverlayChanged?.Invoke();
        StatusMessage = $"Baked wind sway of {Document.Layers[layer].Name} into frames {from + 1}-{from + settings.Frames} ({settings.PeriodMs} ms loop).";
    }

    /// <summary>A bone with its drag points thinned to about one every 3 px, keeping both ends.</summary>
    private static List<(double X, double Y)> Simplified(List<(int X, int Y)> stroke)
    {
        var points = new List<(double X, double Y)>();
        foreach (var (x, y) in stroke)
        {
            if (points.Count > 0 && Math.Abs(points[^1].X - x) + Math.Abs(points[^1].Y - y) < 3) continue;
            points.Add((x, y));
        }
        if (stroke.Count > 0 && points[^1] != (stroke[^1].X, stroke[^1].Y)) points.Add((stroke[^1].X, stroke[^1].Y));
        if (points.Count > WindBone.MaxPoints) points = points.Where((_, i) => i % ((points.Count + WindBone.MaxPoints - 1) / WindBone.MaxPoints) == 0 || i == points.Count - 1).ToList();
        return points.Distinct().Count() >= 2 ? points : [];
    }

    /// <summary>A loop length that fits the colour cycles (their whole loop, or a part of it), and a hint saying why.</summary>
    private (int PeriodMs, string Hint) SuggestWindPeriod()
    {
        const int fallback = 1600;
        if (!Document.Cycles.Any(c => c.Enabled)) return (fallback, "");
        long loop = CycleTimeline.Describe(Document, 0, Document.Frames.Count - 1).FullLoopMs;
        if (loop <= 0) return (fallback, "");
        long period = loop;
        while (period > 4000 && period % 2 == 0) period /= 2;
        if (period < WindRig.MinPeriodMs || period > WindRig.MaxPeriodMs)
            return (fallback, $"The colour cycles loop every {loop} ms, which no sway length divides well.");
        return ((int)period, $"The colour cycles loop every {loop} ms; {period} ms divides it, so the GIF loops seamlessly.");
    }
}
