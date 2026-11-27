using System.Windows;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Dialogs;

/// <summary>Where to move a layer to over the following frames. Frame numbers are 1-based.</summary>
public partial class TweenDialog : Window
{
    public const int MaxFrames = 256;
    private const int MaxOffset = SpriteDocument.MaxSize;

    public TweenDialog(int toFrame)
    {
        InitializeComponent();
        ToBox.Text = toFrame.ToString();
        Loaded += (_, _) => { ToBox.Focus(); ToBox.SelectAll(); };
    }

    public int ToFrame { get; private set; }
    public int Dx { get; private set; }
    public int Dy { get; private set; }
    public Easing Easing => EasingBox.SelectedIndex == 1 ? Easing.EaseInOut : Easing.Linear;
    public bool AddMissingFrames => AddFramesBox.IsChecked == true;

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!DialogInput.TryReadInt(ToBox, 2, MaxFrames, "To frame", out int to) ||
            !DialogInput.TryReadInt(DxBox, -MaxOffset, MaxOffset, "Move right", out int dx) ||
            !DialogInput.TryReadInt(DyBox, -MaxOffset, MaxOffset, "Move down", out int dy))
            return;
        (ToFrame, Dx, Dy) = (to, dx, dy);
        DialogResult = true;
    }
}
