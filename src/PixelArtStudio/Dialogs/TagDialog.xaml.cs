using System.Windows;

namespace PixelArtStudio.Dialogs;

/// <summary>Names a range of frames. Frame numbers are 1-based, as in the timeline.</summary>
public partial class TagDialog : Window
{
    private readonly int _frameCount;

    public TagDialog(string name, int first, int last, int frameCount)
    {
        _frameCount = frameCount;
        InitializeComponent();
        NameBox.Text = name;
        FirstBox.Text = first.ToString();
        LastBox.Text = last.ToString();
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    public string TagName { get; private set; } = "";
    public int First { get; private set; }
    public int Last { get; private set; }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "Give the tag a name.", "Check the value", MessageBoxButton.OK, MessageBoxImage.Warning);
            NameBox.Focus();
            return;
        }
        if (!DialogInput.TryReadInt(FirstBox, 1, _frameCount, "First frame", out int first) ||
            !DialogInput.TryReadInt(LastBox, first, _frameCount, "Last frame", out int last))
            return;
        (TagName, First, Last) = (name, first, last);
        DialogResult = true;
    }
}
