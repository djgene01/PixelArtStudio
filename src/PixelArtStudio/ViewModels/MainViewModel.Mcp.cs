using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using PixelArtStudio.Core.History;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp;

namespace PixelArtStudio.ViewModels;

/// <summary>The editor surface the MCP tools drive. Always called on the UI thread.</summary>
public sealed partial class MainViewModel : IStudioEditor
{
    /// <summary>Status bar text for the MCP server, e.g. "MCP: 127.0.0.1:47821".</summary>
    [ObservableProperty]
    private string _mcpStatus = "MCP: off";

    int IStudioEditor.ActiveFrame
    {
        get => _activeFrame;
        set => ActiveFrameIndex = value;
    }

    int IStudioEditor.ActiveLayer
    {
        get => _activeLayer;
        set => ActiveLayerIndex = value;
    }

    bool IStudioEditor.EditCel(string name, int frame, int layer, Action<PixelBuffer, StrokeRecorder> draw)
    {
        StopPlayback();
        FinishPendingEdits();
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
        if (!edit.IsEmpty)
        {
            History.Push(edit);
            RefreshCelThumbnails(frame, layer);
            RaiseCanvasChanged(frame == _activeFrame ? edit.Bounds : null);
        }
        StatusMessage = $"Claude: {name}";
        return !edit.IsEmpty;
    }

    void IStudioEditor.EditDocument(string name, Action<SpriteDocument> change)
    {
        StopPlayback();
        ApplyStructural(name, change);
        Selection = null;
        Zoom = Zoom;   // re-clamp in case the size changed
        StatusMessage = $"Claude: {name}";
    }

    void IStudioEditor.EditMeta(string name, Action<SpriteDocument> change)
    {
        StopPlayback();
        ApplyStructural(name, change, pixels: false);
        StatusMessage = $"Claude: {name}";
    }

    int IStudioEditor.ActiveDocumentId => ActiveSession.Id;

    IReadOnlyList<OpenDocument> IStudioEditor.OpenDocuments => Sessions
        .Select(s => new OpenDocument(s.Id, s.Name, s.FilePath, s.Document.Width, s.Document.Height,
            s.Document.Frames.Count, s.Document.Layers.Count, s.IsDirty, ReferenceEquals(s, ActiveSession)))
        .ToList();

    int IStudioEditor.MaxOpenDocuments => MaxOpenDocuments;

    bool IStudioEditor.CanOpenDocument => CanOpenDocument;

    int IStudioEditor.OpenInNewTab(SpriteDocument doc, string? path, string name)
    {
        var session = OpenInNewSession(doc, path, name);
        if (path != null && string.Equals(Path.GetExtension(path), ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
            AddRecent(path);
        StatusMessage = $"Claude: opened {name}";
        return session.Id;
    }

    void IStudioEditor.SwitchDocument(int id)
    {
        var session = Sessions.FirstOrDefault(s => s.Id == id)
            ?? throw new InvalidOperationException($"No open sprite has id {id}.");
        ActivateSession(session);
        StatusMessage = $"Claude: switched to {session.Name}";
    }

    SpriteDocument? IStudioEditor.DocumentById(int id) => Sessions.FirstOrDefault(s => s.Id == id)?.Document;

    void IStudioEditor.CloseDocument(int id)
    {
        var session = Sessions.FirstOrDefault(s => s.Id == id)
            ?? throw new InvalidOperationException($"No open sprite has id {id}.");
        RemoveSession(session);
        StatusMessage = $"Claude: closed {session.Name}";
    }

    void IStudioEditor.ReplaceDocument(SpriteDocument doc, string? path, string name)
    {
        ReplaceActiveDocument(doc, path, name);
        if (path != null && string.Equals(Path.GetExtension(path), ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
            AddRecent(path);
        StatusMessage = $"Claude: opened {name}";
    }

    void IStudioEditor.Save(string path)
    {
        FinishPendingEdits();
        ProjectFile.Save(Document, path);
        AfterSave(path);
        StatusMessage = $"Claude: saved {Path.GetFileName(path)}";
    }

    string? IStudioEditor.Undo() => StepFromClaude(undo: true);

    string? IStudioEditor.Redo() => StepFromClaude(undo: false);

    private string? StepFromClaude(bool undo)
    {
        StopPlayback();
        var entry = StepHistory(undo);
        if (entry != null) StatusMessage = $"Claude: {(undo ? "Undo" : "Redo")} {entry.Name}";
        return entry?.Name;
    }
}
