using System.Windows;
using Microsoft.Win32;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Dialogs;
using PixelArtStudio.ViewModels;

namespace PixelArtStudio.Services;

/// <summary>File pickers, message boxes and the app's own dialogs, owned by the main window.</summary>
public sealed class DialogService
{
    public const string ProjectFilter = "PixelArtStudio sprite (*.pxs)|*.pxs";
    public const string ImageFilter = "Images (*.png;*.gif;*.webp;*.bmp)|*.png;*.gif;*.webp;*.bmp";
    public const string OpenFilter = "Sprites and images (*.pxs;*.png;*.gif;*.webp;*.bmp)|*.pxs;*.png;*.gif;*.webp;*.bmp|" + ProjectFilter + "|" + ImageFilter;
    public const string PaletteFilter = "Palettes (*.hex;*.gpl)|*.hex;*.gpl|Hex palette (*.hex)|*.hex|GIMP palette (*.gpl)|*.gpl";

    private static Window? Owner => Application.Current?.MainWindow;

    public string? OpenFile(string filter, string title)
    {
        var dialog = new OpenFileDialog { Filter = filter, Title = title };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    public string? SaveFile(string filter, string title, string fileName, Window? owner = null)
    {
        var dialog = new SaveFileDialog { Filter = filter, Title = title, FileName = fileName, OverwritePrompt = true };
        return dialog.ShowDialog(owner ?? Owner) == true ? dialog.FileName : null;
    }

    public MessageBoxResult Ask(string message, string title, MessageBoxButton buttons) =>
        Owner is { } owner
            ? MessageBox.Show(owner, message, title, buttons, MessageBoxImage.Question)
            : MessageBox.Show(message, title, buttons, MessageBoxImage.Question);

    public void ShowError(string message, string title = "PixelArtStudio")
    {
        if (Owner is { } owner) MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public (int Width, int Height)? AskNewDocument(int width, int height)
    {
        var dialog = new NewDocumentDialog(width, height) { Owner = Owner };
        return dialog.ShowDialog() == true ? (dialog.SpriteWidth, dialog.SpriteHeight) : null;
    }

    public (int Width, int Height, Anchor Anchor)? AskResize(int width, int height)
    {
        var dialog = new ResizeCanvasDialog(width, height) { Owner = Owner };
        return dialog.ShowDialog() == true ? (dialog.NewWidth, dialog.NewHeight, dialog.Anchor) : null;
    }

    public (int FrameWidth, int FrameHeight, int DurationMs, bool SkipEmpty)? AskSheetSlice(int sheetWidth, int sheetHeight)
    {
        var dialog = new ImportSheetDialog(sheetWidth, sheetHeight) { Owner = Owner };
        return dialog.ShowDialog() == true ? (dialog.FrameWidth, dialog.FrameHeight, dialog.DurationMs, dialog.SkipEmpty) : null;
    }

    public ExportOptions? AskExport(int frameCount, int currentFrame, bool hasCycles, IReadOnlyList<(string Name, int First, int Last)> tags,
        Func<int, int, (long FullLoopMs, int Images, bool Truncated)> describe)
    {
        var dialog = new ExportDialog(frameCount, currentFrame, hasCycles, tags, describe) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Options : null;
    }

    private ModelWindow? _modelWindow;

    /// <summary>Opens the sprite-stack 3D model window, or brings it forward when it is already open.</summary>
    public void ShowModelWindow(MainViewModel editor)
    {
        if (_modelWindow == null)
        {
            _modelWindow = new ModelWindow(editor, this) { Owner = Owner };
            _modelWindow.Closed += (_, _) => _modelWindow = null;
            _modelWindow.Show();
            return;
        }
        if (_modelWindow.WindowState == WindowState.Minimized) _modelWindow.WindowState = WindowState.Normal;
        _modelWindow.Activate();
    }

    public (uint Color, bool Inner, bool Corners, bool AllFrames)? AskOutline(string colorHex)
    {
        var dialog = new EffectDialog(shadow: false, colorHex) { Owner = Owner };
        return dialog.ShowDialog() == true ? (dialog.Color, dialog.Inner, dialog.Corners, dialog.AllFrames) : null;
    }

    public (uint Color, int Dx, int Dy, bool AllFrames)? AskShadow(string colorHex)
    {
        var dialog = new EffectDialog(shadow: true, colorHex) { Owner = Owner };
        return dialog.ShowDialog() == true ? (dialog.Color, dialog.Dx, dialog.Dy, dialog.AllFrames) : null;
    }

    /// <summary>Asks for a tag name and a 1-based frame range.</summary>
    public (string Name, int First, int Last)? AskTag(string name, int first, int last, int frameCount)
    {
        var dialog = new TagDialog(name, first, last, frameCount) { Owner = Owner };
        return dialog.ShowDialog() == true ? (dialog.TagName, dialog.First, dialog.Last) : null;
    }

    /// <summary>Asks where to tween the active layer to; the frame is 1-based.</summary>
    public (int ToFrame, int Dx, int Dy, Easing Easing, bool AddMissingFrames)? AskTween(int toFrame)
    {
        var dialog = new TweenDialog(toFrame) { Owner = Owner };
        return dialog.ShowDialog() == true ? (dialog.ToFrame, dialog.Dx, dialog.Dy, dialog.Easing, dialog.AddMissingFrames) : null;
    }

    /// <summary>Asks how the drawn bones should sway; <paramref name="suggestedPeriodMs"/> pre-fills the loop length.</summary>
    public WindSettings? AskWind(int suggestedPeriodMs, string periodHint)
    {
        var dialog = new WindDialog(suggestedPeriodMs, periodHint) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Settings : null;
    }
}
