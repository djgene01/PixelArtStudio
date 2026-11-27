using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio;

/// <summary>
/// Shown while the main window loads. Plays the fairy garden sprite with the editor's own compositor, so its
/// frames and colour cycles animate exactly as they do in the app.
/// </summary>
public partial class SplashWindow : Window
{
    private static readonly Uri ArtUri = new("pack://application:,,,/Assets/splash.pxs");

    private readonly SpriteDocument? _art;
    private readonly WriteableBitmap? _bitmap;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _shownFrame = -1;
    private int[]? _shownSteps;

    public SplashWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = version == null ? "Starting..." : $"Version {version.ToString(3)}  -  starting...";

        try
        {
            using var stream = Application.GetResourceStream(ArtUri)!.Stream;
            _art = ProjectFile.Read(stream);
        }
        catch (Exception ex)
        {
            // The splash must never stop the app from starting; show the plain background instead.
            Debug.WriteLine($"Splash art failed to load: {ex.Message}");
            return;
        }

        _bitmap = new WriteableBitmap(_art.Width, _art.Height, 96, 96, PixelFormats.Bgra32, null);
        Art.Source = _bitmap;
        Render();
        _timer.Tick += (_, _) => Render();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Draws the frame and colour cycle state for the current time, if either changed.</summary>
    private void Render()
    {
        if (_art == null || _bitmap == null) return;
        long ms = _clock.ElapsedMilliseconds;
        int frame = FrameAt(ms);
        var steps = ColorCycleMap.StepsAt(_art.Palette, _art.Cycles, ms);
        if (frame == _shownFrame && _shownSteps != null && steps.AsSpan().SequenceEqual(_shownSteps)) return;
        (_shownFrame, _shownSteps) = (frame, steps);

        var pixels = Compositor.Flatten(_art, frame, cycle: ColorCycleMap.Build(_art.Palette, _art.Cycles, steps));
        _bitmap.WritePixels(new Int32Rect(0, 0, pixels.Width, pixels.Height), pixels.Pixels, pixels.Width * 4, 0);
    }

    /// <summary>The frame showing at <paramref name="ms"/> into the looping animation.</summary>
    private int FrameAt(long ms)
    {
        long t = ms % _art!.Frames.Sum(f => (long)f.DurationMs);
        for (int i = 0; i < _art.Frames.Count; i++)
        {
            t -= _art.Frames[i].DurationMs;
            if (t < 0) return i;
        }
        return 0;
    }
}
