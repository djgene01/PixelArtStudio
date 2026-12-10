using PixelArtStudio.Core.History;
using PixelArtStudio.Core.Model;

namespace PixelArtStudio.Mcp;

/// <summary>
/// What the MCP tools need from the editor. Every member is called on the editor's thread,
/// through <see cref="IStudioSession.RunAsync{T}"/>.
/// </summary>
public interface IStudioEditor
{
    SpriteDocument Document { get; }
    int ActiveFrame { get; set; }
    int ActiveLayer { get; set; }
    string DocumentName { get; }
    string? FilePath { get; }
    bool IsDirty { get; }

    /// <summary>Id of the active document (the one the other members describe).</summary>
    int ActiveDocumentId { get; }

    /// <summary>Every open document, in tab order.</summary>
    IReadOnlyList<OpenDocument> OpenDocuments { get; }

    /// <summary>Most documents that can be open at once.</summary>
    int MaxOpenDocuments { get; }

    /// <summary>False when a new document cannot be opened: the limit is reached and the only tab is not a blank Untitled.</summary>
    bool CanOpenDocument { get; }

    /// <summary>
    /// Opens a document in a new tab and makes it active, or in place of the only blank Untitled tab. Returns its id.
    /// The name is made unique among the open tabs (see <see cref="DocumentTabs.UniqueName"/>). Callers check
    /// <see cref="CanOpenDocument"/> first.
    /// </summary>
    int OpenInNewTab(SpriteDocument doc, string? path, string name);

    /// <summary>Makes another open document the active one. Throws when no open document has the id.</summary>
    void SwitchDocument(int id);

    /// <summary>An open document for reading (the active one included), or null when it is not open.</summary>
    SpriteDocument? DocumentById(int id);

    /// <summary>
    /// Closes an open document without asking: the caller has checked for unsaved changes. Closing the active one
    /// makes a neighbouring tab active; closing the last one opens a blank Untitled.
    /// </summary>
    void CloseDocument(int id);

    /// <summary>
    /// Runs <paramref name="draw"/> on one cel as a single undo step. Every write must first be announced to the
    /// recorder (raster ops do this when it is in their <c>PaintOptions</c>). If <paramref name="draw"/> throws, the
    /// cel is restored. Returns false if no pixel changed.
    /// </summary>
    bool EditCel(string name, int frame, int layer, Action<PixelBuffer, StrokeRecorder> draw);

    /// <summary>Applies a structural change as a single whole-document undo step.</summary>
    void EditDocument(string name, Action<SpriteDocument> change);

    /// <summary>
    /// Applies a change to palette, colour cycles, layer properties or frame durations as a single undo step.
    /// It must not change pixels or the frame and layer layout.
    /// </summary>
    void EditMeta(string name, Action<SpriteDocument> change);

    /// <summary>Replaces the open document and clears the history.</summary>
    void ReplaceDocument(SpriteDocument doc, string? path, string name);

    /// <summary>Saves a <c>.pxs</c> project and marks the document clean. Throws on failure.</summary>
    void Save(string path);

    /// <summary>Undoes one step and returns its name, or null when there is nothing to undo.</summary>
    string? Undo();

    /// <summary>Redoes one step and returns its name, or null when there is nothing to redo.</summary>
    string? Redo();
}

/// <summary>Runs work against the editor on the editor's thread.</summary>
public interface IStudioSession
{
    Task<T> RunAsync<T>(Func<IStudioEditor, T> action);
}
