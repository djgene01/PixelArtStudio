using System.Windows;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Dialogs;

/// <summary>How a wind rig sways when baked.</summary>
public sealed record WindSettings(int Frames, int PeriodMs, double AmplitudeRad, double Stiffness, bool IntegerOffsets, bool AddMissingFrames);

/// <summary>Frames, loop length, bend and stiffness for baking wind sway.</summary>
public partial class WindDialog : Window
{
    public const int MaxFrames = 256;

    public WindDialog(int suggestedPeriodMs, string periodHint)
    {
        InitializeComponent();
        PeriodBox.Text = suggestedPeriodMs.ToString();
        PeriodHint.Text = periodHint;
        PeriodHint.Visibility = string.IsNullOrEmpty(periodHint) ? Visibility.Collapsed : Visibility.Visible;
        Loaded += (_, _) => { FramesBox.Focus(); FramesBox.SelectAll(); };
    }

    public WindSettings? Settings { get; private set; }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!DialogInput.TryReadInt(FramesBox, 2, MaxFrames, "Frames", out int frames) ||
            !DialogInput.TryReadInt(PeriodBox, WindRig.MinPeriodMs, WindRig.MaxPeriodMs, "Loop length", out int period) ||
            !DialogInput.TryReadInt(BendBox, 0, 85, "Bend", out int bend) ||
            !DialogInput.TryReadDouble(StiffnessBox, 0.1, 8, "Stiffness", out double stiffness))
            return;
        if (period / frames < Frame.MinDurationMs)
        {
            MessageBox.Show(this, $"{frames} frames over {period} ms is under {Frame.MinDurationMs} ms per frame. Use fewer frames or a longer loop.",
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Settings = new WindSettings(frames, period, bend * Math.PI / 180, stiffness, IntegerBox.IsChecked == true, AddFramesBox.IsChecked == true);
        DialogResult = true;
    }
}
