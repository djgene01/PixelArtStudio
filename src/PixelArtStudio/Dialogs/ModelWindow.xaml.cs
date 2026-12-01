using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
/// updates while the slices are drawn in the main window.
/// </summary>
public partial class ModelWindow : Window
{
    private const string AllFrames = "All frames";
    private const double SpinDegreesPerSecond = 45;
    private const double DragDegreesPerPixel = 0.6;

    /// <summary>The model is rebuilt at most this often while the sprite changes.</summary>
    private static readonly TimeSpan RebuildInterval = TimeSpan.FromMilliseconds(200);

    private readonly MainViewModel _vm;
    private readonly DialogService _dialogs;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _sinceRebuild = Stopwatch.StartNew();
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private readonly bool _ready;

    private VoxelModel? _model;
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

        _vm.CanvasChanged += OnCanvasChanged;
        _timer.Tick += OnTick;
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _vm.CanvasChanged -= OnCanvasChanged;
        };
    }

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

    private StackOptions CurrentOptions()
    {
        var options = new StackOptions
        {
            Source = SourceBox.SelectedIndex == 1 ? SliceSource.Layers : SliceSource.Frames,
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

        if (SpinBox.IsChecked == true && _drag == null)
        {
            _yaw = (_yaw + SpinDegreesPerSecond * Math.Min(elapsed, 0.25)) % 360;
            _imageStale = true;
        }
        if (!_imageStale || _rendering || _model is not { } model) return;

        _imageStale = false;
        _rendering = true;
        double yaw = _yaw, pitch = PitchSlider.Value;
        try
        {
            var image = await Task.Run(() => StackRenderer.Render(model, yaw, pitch));
            if (ReferenceEquals(model, _model)) Show(image);
            else _imageStale = true;
        }
        catch (OutOfMemoryException)
        {
            _model = null;
            PreviewImage.Source = null;
            EmptyText.Text = "Not enough memory to preview this model.";
        }
        finally
        {
            _rendering = false;
        }
    }

    private void Rebuild()
    {
        _modelStale = false;
        _sinceRebuild.Restart();
        SyncTags();
        try
        {
            _model = VoxelModel.Build(_vm.Document, CurrentOptions());
            _imageStale = true;
            EmptyText.Text = "";
            InfoText.Text = $"{_model.Width} wide x {_model.Height} tall x {_model.Depth} deep, from {_model.SliceCount} slice(s). " +
                            "Drag to turn and tilt.";
            ExportButton.IsEnabled = true;
        }
        catch (InvalidOperationException ex)
        {
            _model = null;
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
            ExportButton.IsEnabled = _model != null;
        }
    }
}
