using System.Windows;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Dialogs;

/// <summary>Options for the layer outline or the drop shadow.</summary>
public partial class EffectDialog : Window
{
    private const int MaxOffset = 64;

    private readonly bool _shadow;

    public EffectDialog(bool shadow, string colorHex)
    {
        _shadow = shadow;
        InitializeComponent();
        Title = shadow ? "Drop Shadow" : "Outline";
        ColorBox.Text = colorHex;
        OutlinePanel.Visibility = shadow ? Visibility.Collapsed : Visibility.Visible;
        ShadowPanel.Visibility = shadow ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => { ColorBox.Focus(); ColorBox.SelectAll(); };
    }

    public uint Color { get; private set; }
    public bool Inner => InnerBox.IsChecked == true;
    public bool Corners => CornersBox.IsChecked == true;
    public bool AllFrames => AllFramesBox.IsChecked == true;
    public int Dx { get; private set; }
    public int Dy { get; private set; }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!ColorUtil.TryParseHex(ColorBox.Text, out uint color))
        {
            MessageBox.Show(this, "The colour must be #RRGGBB or #RRGGBBAA.", "Check the value", MessageBoxButton.OK, MessageBoxImage.Warning);
            ColorBox.Focus();
            return;
        }
        if (_shadow)
        {
            if (!DialogInput.TryReadInt(DxBox, -MaxOffset, MaxOffset, "Offset right", out int dx) ||
                !DialogInput.TryReadInt(DyBox, -MaxOffset, MaxOffset, "Offset down", out int dy))
                return;
            (Dx, Dy) = (dx, dy);
        }
        Color = color;
        DialogResult = true;
    }
}
