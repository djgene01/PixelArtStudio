using PixelArtStudio.Core.History;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp;

namespace PixelArtStudio.Tests;

/// <summary>
/// A headless editor for the MCP tools: open documents (tabs) with their own undo stacks, and actions run inline.
/// Mirrors the rules of the app's editor: one active tab, tabs replaced when blank, closing neighbours.
/// </summary>
internal sealed class FakeStudio : IStudioEditor, IStudioSession
{
    private sealed class Tab(int id, SpriteDocument document, string? path, string name)
    {
        public int Id { get; } = id;
        public SpriteDocument Document { get; set; } = document;
        public string? FilePath { get; set; } = path;
        public string Name { get; set; } = name;
        public UndoStack History { get; } = new(100);
        public int ActiveFrame;
        public int ActiveLayer = document.Layers.Count - 1;
    }

    private readonly object _lock = new();
    private readonly List<Tab> _tabs = [];
    private readonly int _width, _height;
    private Tab _active;
    private int _nextId = 1;

    public FakeStudio(int width = 8, int height = 8)
    {
        _width = width;
        _height = height;
        _active = NewTab(SpriteDocument.Create(width, height), null, "Untitled");
        _tabs.Add(_active);
    }

    public SpriteDocument Document => _active.Document;
    public UndoStack History => _active.History;
    public string DocumentName => _active.Name;
    public string? FilePath => _active.FilePath;
    public bool IsDirty => History.IsDirty;

    public int ActiveFrame
    {
        get => _active.ActiveFrame;
        set => _active.ActiveFrame = Math.Clamp(value, 0, Document.Frames.Count - 1);
    }

    public int ActiveLayer
    {
        get => _active.ActiveLayer;
        set => _active.ActiveLayer = Math.Clamp(value, 0, Document.Layers.Count - 1);
    }

    public int ActiveDocumentId => _active.Id;

    public IReadOnlyList<OpenDocument> OpenDocuments => _tabs.Select(t => new OpenDocument(
        t.Id, t.Name, t.FilePath, t.Document.Width, t.Document.Height, t.Document.Frames.Count, t.Document.Layers.Count,
        t.History.IsDirty, ReferenceEquals(t, _active))).ToList();

    public int MaxOpenDocuments => DocumentTabs.MaxOpen;

    public bool CanOpenDocument => IsReplaceable || _tabs.Count < DocumentTabs.MaxOpen;

    private bool IsReplaceable => _tabs.Count == 1 &&
        DocumentTabs.IsBlankUntitled(_active.Document, _active.Name, _active.FilePath, _active.History.IsDirty, _active.History);

    public int OpenInNewTab(SpriteDocument doc, string? path, string name)
    {
        if (IsReplaceable)
        {
            ReplaceDocument(doc, path, name);
            return _active.Id;
        }
        if (_tabs.Count >= DocumentTabs.MaxOpen) throw new InvalidOperationException("The tab limit is reached.");
        _active = NewTab(doc, path, DocumentTabs.UniqueName(name, _tabs.Select(t => t.Name)));
        _tabs.Add(_active);
        return _active.Id;
    }

    public void SwitchDocument(int id) => _active = FindTab(id);

    public SpriteDocument? DocumentById(int id) => _tabs.FirstOrDefault(t => t.Id == id)?.Document;

    public void CloseDocument(int id)
    {
        var tab = FindTab(id);
        int index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (_tabs.Count == 0)
        {
            _active = NewTab(SpriteDocument.Create(_width, _height), null, "Untitled");
            _tabs.Add(_active);
        }
        else if (ReferenceEquals(tab, _active))
        {
            _active = _tabs[Math.Min(index, _tabs.Count - 1)];
        }
    }

    public Task<T> RunAsync<T>(Func<IStudioEditor, T> action)
    {
        lock (_lock)
        {
            try
            {
                return Task.FromResult(action(this));
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }
    }

    public bool EditCel(string name, int frame, int layer, Action<PixelBuffer, StrokeRecorder> draw)
    {
        var cel = Document.GetCel(frame, layer);
        var recorder = new StrokeRecorder(cel);
        try
        {
            draw(cel, recorder);
        }
        catch
        {
            recorder.Restore();
            throw;
        }
        var edit = CelEdit.FromRecorder(name, frame, layer, recorder);
        if (edit.IsEmpty) return false;
        History.Push(edit);
        return true;
    }

    public void EditDocument(string name, Action<SpriteDocument> change)
    {
        var before = Document.Clone();
        change(Document);
        History.Push(DocumentSnapshot.Capture(name, before, Document));
        ClampActive();
    }

    public void EditMeta(string name, Action<SpriteDocument> change)
    {
        var before = DocumentMeta.Capture(Document);
        change(Document);
        History.Push(new MetaEdit(name, before, DocumentMeta.Capture(Document)));
    }

    public void ReplaceDocument(SpriteDocument doc, string? path, string name)
    {
        _active.Document = doc;
        _active.FilePath = path;
        _active.Name = DocumentTabs.UniqueName(name, _tabs.Where(t => !ReferenceEquals(t, _active)).Select(t => t.Name));
        _active.ActiveFrame = 0;
        _active.ActiveLayer = doc.Layers.Count - 1;
        History.Clear();
    }

    public void Save(string path)
    {
        ProjectFile.Save(Document, path);
        _active.FilePath = path;
        _active.Name = Path.GetFileNameWithoutExtension(path);
        History.MarkSaved();
    }

    public string? Undo()
    {
        var entry = History.PeekUndo;
        if (!History.Undo(Document)) return null;
        ClampActive();
        return entry!.Name;
    }

    public string? Redo()
    {
        var entry = History.PeekRedo;
        if (!History.Redo(Document)) return null;
        ClampActive();
        return entry!.Name;
    }

    private Tab NewTab(SpriteDocument doc, string? path, string name) => new(_nextId++, doc, path, name);

    private Tab FindTab(int id) =>
        _tabs.FirstOrDefault(t => t.Id == id) ?? throw new InvalidOperationException($"No open document has id {id}.");

    private void ClampActive()
    {
        ActiveFrame = _active.ActiveFrame;
        ActiveLayer = _active.ActiveLayer;
    }
}
