using System.Windows;
using System.Windows.Controls;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;

namespace PixelArtStudio.Dialogs;

public partial class ExportDialog : Window
{
    private static readonly (ExportFormat Format, string Label, string Hint)[] Formats =
    [
        (ExportFormat.Png, "PNG image (current frame)", "Keeps full transparency."),
        (ExportFormat.Bmp, "BMP image (current frame)", "32-bit BMP with alpha. Some programs ignore BMP transparency."),
        (ExportFormat.Ico, "Windows icon (ICO)", "Several sizes in one file, from the current frame. Whole-number size ratios keep pixels sharp."),
        (ExportFormat.PngSequence, "PNG sequence", "One file per frame: name_0001.png, name_0002.png, ..."),
        (ExportFormat.SpriteSheet, "Sprite sheet (PNG)", "All frames in a grid in one image."),
        (ExportFormat.Gif, "Animated GIF", "GIF supports at most 256 colours per frame and no partial transparency: pixels under 50% alpha become transparent, the rest opaque."),
        (ExportFormat.Apng, "Animated PNG (APNG)", "Full colour and transparency. Plays in modern browsers."),
        (ExportFormat.WebP, "Animated WebP (lossless)", "Full colour and transparency. Plays in modern browsers."),
    ];

    private const string RangeItem = "Frame range below";

    private static ExportFormat _lastFormat = ExportFormat.Png;
    private static int _lastScale = 1;

    private readonly int _frameCount;
    private readonly int _currentFrame;
    private readonly bool _hasCycles;
    private readonly IReadOnlyList<(string Name, int First, int Last)> _tags;
    private readonly Func<int, int, (long FullLoopMs, int Images, bool Truncated)> _describe;
    private readonly bool _ready;

    /// <param name="hasCycles">The sprite has enabled colour cycles, so multi-frame formats can bake them.</param>
    /// <param name="tags">The sprite's tags with 0-based frame ranges.</param>
    /// <param name="describe">The baked loop length and image count for a 0-based frame range (<see cref="CycleTimeline.Describe"/>).</param>
    public ExportDialog(int frameCount, int currentFrame, bool hasCycles, IReadOnlyList<(string Name, int First, int Last)> tags,
        Func<int, int, (long FullLoopMs, int Images, bool Truncated)> describe)
    {
        (_frameCount, _currentFrame, _hasCycles, _tags, _describe) = (frameCount, currentFrame, hasCycles, tags, describe);
        InitializeComponent();

        foreach (var f in Formats) FormatBox.Items.Add(new ComboBoxItem { Content = f.Label, Tag = f.Format });
        foreach (int s in new[] { 1, 2, 3, 4, 5, 6, 8, 10, 12, 16 })
            ScaleBox.Items.Add(new ComboBoxItem { Content = $"{s * 100}%  ({s}x)", Tag = s });
        TagBox.Items.Add(RangeItem);
        foreach (var tag in tags) TagBox.Items.Add(tag.Name);
        TagBox.SelectedIndex = 0;

        FromBox.Text = "1";
        ToBox.Text = frameCount.ToString();
        ScaleBox.SelectedItem = ScaleBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == _lastScale) ?? ScaleBox.Items[0];
        _ready = true;
        FormatBox.SelectedIndex = Array.FindIndex(Formats, f => f.Format == _lastFormat);
    }

    public ExportOptions? Options { get; private set; }

    private ExportFormat SelectedFormat => FormatBox.SelectedItem is ComboBoxItem { Tag: ExportFormat f } ? f : ExportFormat.Png;
    private bool Split => SplitBox.IsChecked == true && TagPanel.Visibility == Visibility.Visible;
    private string? SelectedTag => TagBox.SelectedIndex > 0 ? (string)TagBox.SelectedItem : null;

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        var format = SelectedFormat;
        FormatHint.Text = Formats.First(f => f.Format == format).Hint;
        bool multiFrame = ImageExporter.IsMultiFrame(format);
        ScalePanel.Visibility = format == ExportFormat.Ico ? Visibility.Collapsed : Visibility.Visible;
        TagPanel.Visibility = multiFrame && _tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SheetPanel.Visibility = format == ExportFormat.SpriteSheet ? Visibility.Visible : Visibility.Collapsed;
        IcoPanel.Visibility = format == ExportFormat.Ico ? Visibility.Visible : Visibility.Collapsed;
        LoopBox.Visibility = ImageExporter.IsAnimated(format) ? Visibility.Visible : Visibility.Collapsed;
        BakePanel.Visibility = _hasCycles && multiFrame ? Visibility.Visible : Visibility.Collapsed;
        UpdateRangeAndHint();
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_ready) UpdateRangeAndHint();
    }

    /// <summary>Shows the range boxes only when no tag is chosen, and the baked loop length and image count.</summary>
    private void UpdateRangeAndHint()
    {
        bool multiFrame = ImageExporter.IsMultiFrame(SelectedFormat);
        RangePanel.Visibility = multiFrame && SelectedTag == null && !Split ? Visibility.Visible : Visibility.Collapsed;
        TagBox.IsEnabled = !Split;
        if (BakePanel.Visibility != Visibility.Visible) return;

        if (BakeBox.IsChecked != true)
        {
            LoopHint.Text = "Not baked: one image per frame.";
            LoopHint.ClearValue(TextBlock.ForegroundProperty);
            return;
        }

        var ranges = Split ? _tags.Select(t => (t.First, t.Last)).ToList()
            : SelectedTag is { } name ? _tags.Where(t => t.Name == name).Select(t => (t.First, t.Last)).ToList()
            : TryRange(out int from, out int to) ? [(from, to)] : [];
        if (ranges.Count == 0)
        {
            LoopHint.Text = "";
            return;
        }

        var described = ranges.Select(r => _describe(r.Item1, r.Item2)).ToList();
        var longest = described.MaxBy(d => d.Images);
        string scope = ranges.Count > 1 ? "Longest tag: loop" : "Loop";
        string text = $"{scope} {Seconds(longest.FullLoopMs)}, {longest.Images} image{(longest.Images == 1 ? "" : "s")}.";
        if (described.Any(d => d.Truncated))
        {
            text += $" Too long: it will be cut at {CycleTimeline.MaxLoopMs / 1000} s / {CycleTimeline.MaxSegments} images and will not loop seamlessly. " +
                    "Retime the cycles so their loops line up.";
            LoopHint.Foreground = (System.Windows.Media.Brush)FindResource("WarningText");
        }
        else
        {
            LoopHint.ClearValue(TextBlock.ForegroundProperty);
        }
        LoopHint.Text = text;
    }

    private static string Seconds(long ms) =>
        ms >= 3_600_000 ? "over an hour" : $"{ms / 1000.0:0.##} s";

    /// <summary>The 0-based range typed in the boxes, if it is valid.</summary>
    private bool TryRange(out int from, out int to)
    {
        (from, to) = (0, 0);
        if (!int.TryParse(FromBox.Text.Trim(), out int first) || !int.TryParse(ToBox.Text.Trim(), out int last) ||
            first < 1 || last < first || last > _frameCount)
            return false;
        (from, to) = (first - 1, last - 1);
        return true;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var format = SelectedFormat;
        var options = new ExportOptions
        {
            Format = format,
            Scale = ScaleBox.SelectedItem is ComboBoxItem { Tag: int s } ? s : 1,
            CurrentFrame = _currentFrame,
            Loop = LoopBox.IsChecked == true,
            WriteJson = JsonBox.IsChecked == true,
            BakeCycles = BakePanel.Visibility == Visibility.Visible && BakeBox.IsChecked == true,
            SplitByTags = Split,
            Tag = Split ? null : SelectedTag,
        };

        if (RangePanel.Visibility == Visibility.Visible)
        {
            if (!DialogInput.TryReadInt(FromBox, 1, _frameCount, "From frame", out int from) ||
                !DialogInput.TryReadInt(ToBox, from, _frameCount, "To frame", out int to))
                return;
            (options.FirstFrame, options.LastFrame) = (from - 1, to - 1);
        }
        if (format == ExportFormat.SpriteSheet)
        {
            if (!DialogInput.TryReadInt(ColumnsBox, 0, 1000, "Columns", out int columns)) return;
            options.SheetColumns = columns;
        }
        if (format == ExportFormat.Ico && !ReadIco(options)) return;

        (_lastFormat, _lastScale) = (format, options.Scale);
        Options = options;
        DialogResult = true;
    }

    private bool ReadIco(ExportOptions options)
    {
        var sizes = new List<int>();
        foreach (string part in IcoSizesBox.Text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, out int size) || size < 1 || size > IcoExporter.MaxSize)
            {
                MessageBox.Show(this, $"Icon sizes must be whole numbers from 1 to {IcoExporter.MaxSize}, separated by commas.", "Check the value",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                IcoSizesBox.Focus();
                return false;
            }
            if (!sizes.Contains(size)) sizes.Add(size);
        }
        if (sizes.Count == 0)
        {
            MessageBox.Show(this, "List at least one icon size.", "Check the value", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        options.IcoSizes = sizes;
        if (IcoFrameBox.Text.Trim().Length > 0)
        {
            if (!DialogInput.TryReadInt(IcoFrameBox, 1, _frameCount, "16 px icon frame", out int frame)) return false;
            options.IcoOwnFrames[16] = frame - 1;
            if (!sizes.Contains(16)) sizes.Insert(0, 16);
        }
        return true;
    }
}
