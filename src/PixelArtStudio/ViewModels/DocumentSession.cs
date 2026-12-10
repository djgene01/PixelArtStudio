using CommunityToolkit.Mvvm.ComponentModel;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Services;

namespace PixelArtStudio.ViewModels;

/// <summary>
/// One open sprite (a tab). It owns the document, its undo history, its file path and name, its autosave and the
/// editor state that is kept while another tab is shown. The <see cref="MainViewModel"/> works on the active session:
/// the document, history, path and name are read through it, and the view state below is copied in and out on a switch.
/// </summary>
public sealed class DocumentSession : ObservableObject, IAutosaveSource
{
    private string? _filePath;
    private string _name;
    private bool _isActive;

    public DocumentSession(int id, SpriteDocument document, string? filePath, string name, AppSettings settings)
    {
        Id = id;
        Document = document;
        _filePath = filePath;
        _name = name;
        History = new UndoStack(100);
        History.Changed += (_, _) => OnPropertyChanged(nameof(IsDirty));
        ActiveLayer = document.Layers.Count - 1;
        Autosave = new AutosaveService(this, settings);
    }

    /// <summary>Unique and increasing within the editor; the tools refer to a sprite by it.</summary>
    public int Id { get; }

    // ---- Document-level state: the source of truth, also while the tab is active ----

    public SpriteDocument Document { get; set; }

    public string? FilePath
    {
        get => _filePath;
        set
        {
            if (SetProperty(ref _filePath, value)) OnPropertyChanged(nameof(PathText));
        }
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    /// <summary>The full path for the tab's tooltip, or a note that the sprite has not been saved yet.</summary>
    public string PathText => _filePath ?? "Not saved yet";

    /// <summary>True for the tab being shown in the editor; kept in step by the view model for the tab strip.</summary>
    public bool IsActive
    {
        get => _isActive;
        internal set => SetProperty(ref _isActive, value);
    }

    /// <summary>Undo and redo, and the saved position that decides whether the sprite is dirty.</summary>
    public UndoStack History { get; }

    public bool IsDirty => History.IsDirty;

    /// <summary>This sprite's recovery copy: each session autosaves its own document.</summary>
    public AutosaveService Autosave { get; }

    // ---- View state: copied in and out by MainViewModel when the tab is switched ----

    public int ActiveFrame { get; set; }
    public int ActiveLayer { get; set; }
    public int PreviewFrame { get; set; }
    public string? PlaybackTag { get; set; }
    public RectI? Selection { get; set; }

    /// <summary>Zoom at which the tab was left; null means "fit", as for a new sprite.</summary>
    public double? Zoom { get; set; }

    public bool CyclePreview { get; set; }
    public bool ShowCycleSlots { get; set; }
    public List<List<(int X, int Y)>> FlowStrokes { get; set; } = [];
    public List<List<(int X, int Y)>> BoneStrokes { get; set; } = [];

    /// <summary>True while the editor is mid-stroke or has a floating selection; set by the view model for the active tab.</summary>
    public Func<bool>? BusyProbe { get; set; }

    /// <summary>Shows an autosave message in the status bar; set by the view model for the active tab.</summary>
    public Action<string>? Report { get; set; }

    // ---- IAutosaveSource ----

    string IAutosaveSource.DocumentName => Name;
    long IAutosaveSource.HistoryVersion => History.Version;
    bool IAutosaveSource.IsBusyEditing => BusyProbe?.Invoke() ?? false;
    void IAutosaveSource.ReportAutosave(string message) => Report?.Invoke(message);
}
