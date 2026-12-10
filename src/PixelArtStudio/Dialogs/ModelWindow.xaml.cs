using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Core.Stacking;
using PixelArtStudio.Services;
using PixelArtStudio.ViewModels;

namespace PixelArtStudio.Dialogs;

/// <summary>
/// A live sprite-stack preview of the open sprite, and its export as a 3D model. It is not modal, so the model
/// updates while the slices are drawn in the main window. A sprite with a stack rig previews the rig posed, and can play
/// its animations.
/// </summary>
public partial class ModelWindow : Window
{
    private const string AllFrames = "All frames";
    private const string RestPose = "Rest pose";
    private const double SpinDegreesPerSecond = 45;
    private const double DragDegreesPerPixel = 0.6;

    /// <summary>Playback draws a new frame at most this often (about 15 frames a second).</summary>
    private const double PlayFrameMs = 66;

    /// <summary>The model is rebuilt at most this often while the sprite changes.</summary>
    private static readonly TimeSpan RebuildInterval = TimeSpan.FromMilliseconds(200);

    private readonly MainViewModel _vm;
    private readonly DialogService _dialogs;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _sinceRebuild = Stopwatch.StartNew();
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private readonly Stopwatch _sincePlayFrame = Stopwatch.StartNew();
    private readonly bool _ready;

    /// <summary>The plain stack, when the sprite has no rig.</summary>
    private VoxelModel? _model;

    /// <summary>The rig's parts (built once per rebuild) and the rig they came from, when the sprite has a rig.</summary>
    private IReadOnlyList<RigPart>? _parts;
    private StackRig? _rig;

    private double _playTimeMs;
    private bool _modelStale = true;
    private bool _imageStale = true;
    private bool _rendering;
    private double _yaw = 30;
    private Point? _drag;

    public ModelWindow(MainViewModel vm, DialogService dialogs)
    {
        (_vm, _dialogs) = (vm, dialogs);
        InitializeComponent();
        SourceBox.SelectedIndex = 0;
        StyleBox.SelectedIndex = 0;
        SyncTags();
        _ready = true;
        SyncRig();

        _vm.CanvasChanged += OnCanvasChanged;
        _vm.SessionShown += OnSessionShown;
        _timer.Tick += OnTick;
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _vm.CanvasChanged -= OnCanvasChanged;
            _vm.SessionShown -= OnSessionShown;
        };
    }

    /// <summary>Another tab is now shown: its tags and stack rig replace the ones this window was built from.</summary>
    private void OnSessionShown(DocumentSession session)
    {
        SyncTags();
        SyncRig();
        Invalidate();
    }

    private bool HasModel => _model != null || _parts != null;

    private void OnCanvasChanged(RectI? region) => _modelStale = true;

    private void OnSliceOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        FramesPanel.Visibility = SourceBox.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        Invalidate();
    }

    private void OnThicknessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        ThicknessText.Text = ((int)ThicknessSlider.Value).ToString();
        Invalidate();
    }

    private void OnPitchChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => _imageStale = true;

    private void OnStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        UpdateRigNote();
    }

    /// <summary>Rebuilds on the next tick, without waiting out the interval.</summary>
    private void Invalidate()
    {
        _modelStale = true;
        _sinceRebuild.Reset();
    }

    /// <summary>Keeps the list of tags in step with the sprite, keeping the choice when it still exists.</summary>
    private void SyncTags()
    {
        var names = new List<string> { AllFrames };
        names.AddRange(_vm.Document.Tags.Select(t => t.Name));
        if (TagBox.Items.Cast<string>().SequenceEqual(names)) return;

        var selected = TagBox.SelectedItem as string;
        TagBox.Items.Clear();
        foreach (string name in names) TagBox.Items.Add(name);
        TagBox.SelectedIndex = Math.Max(0, selected == null ? 0 : names.IndexOf(selected));
    }

    /// <summary>
    /// Shows the rig row when the sprite has a rig, with its animations in the list. A rig poses frames, so the slices come
    /// from frames while it is set (the source choice is locked to frames).
    /// </summary>
    private void SyncRig()
    {
        var rig = _vm.Document.StackRig;
        RigPanel.Visibility = rig == null ? Visibility.Collapsed : Visibility.Visible;
        SourceBox.IsEnabled = rig == null;
        SourceBox.ToolTip = rig == null
            ? null
            : "A stack rig poses frames, so the slices come from frames while the sprite has a rig. Remove the rig to stack layers.";
        if (rig != null && SourceBox.SelectedIndex != 0) SourceBox.SelectedIndex = 0;

        string? previous = SelectedAnimation()?.Name;
        _rig = rig;
        if (rig == null)
        {
            AnimationBox.Items.Clear();
            PlayButton.IsEnabled = false;
            UpdateRigNote();
            return;
        }

        var labels = new List<string> { RestPose };
        labels.AddRange(rig.Animations.Select(a =>
            $"{a.Name} ({(a.DurationMs / 1000.0).ToString("0.0#", CultureInfo.InvariantCulture)} s)"));
        if (!AnimationBox.Items.Cast<string>().SequenceEqual(labels))
        {
            AnimationBox.Items.Clear();
            foreach (string label in labels) AnimationBox.Items.Add(label);
            // Keep the animation chosen before, by name; the rest pose when it is gone.
            AnimationBox.SelectedIndex = previous == null ? 0 : rig.Animations.FindIndex(a => a.Name == previous) + 1;
        }
        UpdatePlayEnabled();
        UpdateRigNote();
    }

    /// <summary>The animation chosen in the list, or null for the rest pose.</summary>
    private StackAnimation? SelectedAnimation()
    {
        int index = AnimationBox.SelectedIndex - 1;
        return _rig is { } rig && index >= 0 && index < rig.Animations.Count ? rig.Animations[index] : null;
    }

    private void UpdatePlayEnabled()
    {
        PlayButton.IsEnabled = SelectedAnimation() != null;
        if (!PlayButton.IsEnabled && PlayButton.IsChecked == true) PlayButton.IsChecked = false;
        UpdateTime();
    }

    private void UpdateRigNote() =>
        RigNoteText.Visibility = _rig != null && StyleBox.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateTime()
    {
        var animation = SelectedAnimation();
        TimeText.Text = animation == null
            ? ""
            : string.Format(CultureInfo.InvariantCulture, "{0:0.00} s of {1:0.00} s", _playTimeMs / 1000, animation.DurationMs / 1000.0);
    }

    private void OnAnimationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _playTimeMs = 0;
        UpdatePlayEnabled();
        _imageStale = true;
    }

    private void OnPlayChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool on = PlayButton.IsChecked == true;
        PlayButton.Content = on ? "Pause" : "Play";
        if (on)
        {
            // Pressing play after a holding animation ended starts it again.
            if (SelectedAnimation() is { Loop: false } holding && _playTimeMs >= holding.DurationMs) _playTimeMs = 0;
            _sincePlayFrame.Restart();
        }
        UpdateTime();
        _imageStale = true;
    }

    private void OnShowJointsClick(object sender, RoutedEventArgs e) => _imageStale = true;

    /// <summary>Space plays and pauses, unless the focus is on a control that uses Space itself.</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.Handled || !PlayButton.IsEnabled) return;
        if (Keyboard.FocusedElement is TextBox or ComboBox or ButtonBase or Slider) return;
        PlayButton.IsChecked = PlayButton.IsChecked != true;
        e.Handled = true;
    }

    private StackOptions CurrentOptions()
    {
        // A rig poses frames, so it is always stacked from frames.
        var options = new StackOptions
        {
            Source = _vm.Document.StackRig == null && SourceBox.SelectedIndex == 1 ? SliceSource.Layers : SliceSource.Frames,
            Frame = _vm.ActiveFrameIndex,
            Thickness = (int)ThicknessSlider.Value,
        };
        if (TagBox.SelectedIndex > 0 && _vm.Document.FindTag((string)TagBox.SelectedItem) is { } tag)
            (options.FirstFrame, options.LastFrame) = (tag.First, tag.Last);
        return options;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        double elapsed = _frameClock.Elapsed.TotalSeconds;
        _frameClock.Restart();
        if (WindowState == WindowState.Minimized) return;

        if (_modelStale && (!_sinceRebuild.IsRunning || _sinceRebuild.Elapsed >= RebuildInterval)) Rebuild();

        if (PlayButton.IsChecked == true) AdvancePlayback(elapsed);

        if (SpinBox.IsChecked == true && _drag == null)
        {
            _yaw = (_yaw + SpinDegreesPerSecond * Math.Min(elapsed, 0.25)) % 360;
            _imageStale = true;
        }
        if (!_imageStale || _rendering || !HasModel) return;

        // Rendering runs off the UI thread. Parameters are read here, before the work starts.
        var parts = _parts;
        var rig = _rig;
        var model = _model;
        var animation = SelectedAnimation();
        double time = _playTimeMs, yaw = _yaw, pitch = PitchSlider.Value;
        bool joints = ShowJointsBox.IsChecked == true;
        object source = (object?)parts ?? model!;

        _imageStale = false;
        _rendering = true;
        try
        {
            var image = await Task.Run(() => parts != null && rig != null
                ? RigPreview.Render(RigPreview.Pose(parts, rig, animation, time), rig, yaw, pitch, joints)
                : StackRenderer.Render(model!, yaw, pitch));
            if (ReferenceEquals(source, (object?)_parts ?? _model)) Show(image);
            else _imageStale = true;
        }
        catch (OutOfMemoryException)
        {
            _model = null;
            _parts = null;
            PreviewImage.Source = null;
            EmptyText.Text = "Not enough memory to preview this model.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            PreviewImage.Source = null;
            EmptyText.Text = ex.Message;
        }
        finally
        {
            _rendering = false;
        }
    }

    /// <summary>Moves the playback clock by real time, and asks for a new frame at most every <see cref="PlayFrameMs"/>.</summary>
    private void AdvancePlayback(double elapsedSeconds)
    {
        var animation = SelectedAnimation();
        if (animation == null)
        {
            PlayButton.IsChecked = false;
            return;
        }

        _playTimeMs += elapsedSeconds * 1000;
        if (animation.Loop)
        {
            if (animation.DurationMs > 0) _playTimeMs %= animation.DurationMs;
        }
        else if (_playTimeMs >= animation.DurationMs)
        {
            // A holding animation stops on its last pose.
            _playTimeMs = animation.DurationMs;
            PlayButton.IsChecked = false;
        }

        if (_sincePlayFrame.Elapsed.TotalMilliseconds >= PlayFrameMs)
        {
            _imageStale = true;
            _sincePlayFrame.Restart();
        }
        UpdateTime();
    }

    private void Rebuild()
    {
        _modelStale = false;
        _sinceRebuild.Restart();
        SyncTags();
        SyncRig();
        try
        {
            var doc = _vm.Document;
            var options = CurrentOptions();
            if (doc.StackRig is { } rig)
            {
                _parts = RiggedModel.Build(doc, rig, options);
                _model = null;
                var first = _parts[0].Model;
                InfoText.Text = $"{first.Width} wide x {first.Height} tall x {first.Depth} deep, {rig.Bones.Count} rigid part(s). " +
                                "Drag to turn and tilt.";
            }
            else
            {
                _model = VoxelModel.Build(doc, options);
                _parts = null;
                InfoText.Text = $"{_model.Width} wide x {_model.Height} tall x {_model.Depth} deep, from {_model.SliceCount} slice(s). " +
                                "Drag to turn and tilt.";
            }
            _imageStale = true;
            EmptyText.Text = "";
            ExportButton.IsEnabled = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _model = null;
            _parts = null;
            PreviewImage.Source = null;
            EmptyText.Text = ex.Message;
            InfoText.Text = "";
            ExportButton.IsEnabled = false;
        }
    }

    /// <summary>Shows the render at the largest whole-number zoom that fits, so pixels stay crisp.</summary>
    private void Show(PixelBuffer image)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double room = Math.Min(PreviewArea.ActualWidth * dpi.DpiScaleX, PreviewArea.ActualHeight * dpi.DpiScaleY);
        double zoom = image.Width <= room ? Math.Floor(room / image.Width) : room / image.Width;
        if (zoom <= 0) return;
        PreviewImage.Source = BitmapHelper.ToBitmapSource(image);
        PreviewImage.Width = image.Width * zoom / dpi.DpiScaleX;
        PreviewImage.Height = image.Height * zoom / dpi.DpiScaleY;
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        _drag = e.GetPosition(PreviewArea);
        PreviewArea.CaptureMouse();
    }

    private void OnDrag(object sender, MouseEventArgs e)
    {
        if (_drag is not { } from) return;
        var to = e.GetPosition(PreviewArea);
        _yaw = (_yaw - (to.X - from.X) * DragDegreesPerPixel) % 360;
        PitchSlider.Value += (to.Y - from.Y) * DragDegreesPerPixel;
        _drag = to;
        _imageStale = true;
    }

    private void OnDragEnd(object sender, MouseButtonEventArgs e) => PreviewArea.ReleaseMouseCapture();

    private void OnDragLost(object sender, MouseEventArgs e) => _drag = null;

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        // Accept both "0.1" and the local decimal separator.
        string text = SizeBox.Text.Trim();
        if (!(double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) ||
              double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out size)) ||
            !(size >= ModelExportOptions.MinVoxelSize && size <= ModelExportOptions.MaxVoxelSize))
        {
            MessageBox.Show(this, $"The pixel size must be a number from {ModelExportOptions.MinVoxelSize} to {ModelExportOptions.MaxVoxelSize}.",
                "Check the value", MessageBoxButton.OK, MessageBoxImage.Warning);
            SizeBox.Focus();
            return;
        }

        string? path = _dialogs.SaveFile($"glTF binary model (*{ModelExporter.Extension})|*{ModelExporter.Extension}", "Export 3D Model",
            _vm.DocumentName + ModelExporter.Extension, this);
        if (path == null) return;
        if (!string.Equals(Path.GetExtension(path), ModelExporter.Extension, StringComparison.OrdinalIgnoreCase))
            path += ModelExporter.Extension;

        var snapshot = _vm.SnapshotForExport();
        // A rig is exported automatically with solid voxels (Rigged stays null); planes ignore it.
        var options = new ModelExportOptions
        {
            Stack = CurrentOptions(),
            Style = StyleBox.SelectedIndex == 1 ? ModelStyle.Planes : ModelStyle.Voxels,
            VoxelSize = size,
            Unlit = UnlitBox.IsChecked == true,
            WriteViewer = ViewerBox.IsChecked == true,
        };

        ExportButton.IsEnabled = false;
        ResultText.Text = "Exporting...";
        try
        {
            var result = await Task.Run(() => ModelExporter.Export(snapshot, path, options));
            ResultText.Text = $"Saved {string.Join(" and ", result.Files.Select(Path.GetFileName))} ({result.Triangles:N0} triangles).";
            _vm.StatusMessage = $"Exported 3D model {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            ResultText.Text = "Export failed.";
            _dialogs.ShowError($"Export failed.\n\n{ex.Message}");
        }
        finally
        {
            ExportButton.IsEnabled = HasModel;
        }
    }
}
