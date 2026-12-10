using System.IO;
using System.Text.Json;
using ModelContextProtocol;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

/// <summary>Several sprites open at once (tabs): their own undo history, frame and layer, closing, the limit and copying between them.</summary>
public class DocumentTabsTests
{
    private const uint Red = 0xFFFF0000, Blue = 0xFF0000FF;

    private readonly FakeStudio _studio = new(8, 8);

    private DocumentTools Docs => new(_studio);
    private DrawingTools Drawing => new(_studio);
    private PixelBuffer Cel(int frame = 0, int layer = 0) => _studio.Document.GetCel(frame, layer);

    private static DrawOp Px(int x, int y, string color = "#FF0000") => new() { Type = "pixels", Color = color, Points = [[x, y]] };

    /// <summary>Makes the active sprite dirty, so it is not a blank tab that a new sprite would replace.</summary>
    private async Task MakeDirty(int x = 0, int y = 0) => await Drawing.Draw([Px(x, y)]);

    [Fact]
    public async Task OpeningASecondSprite_KeepsTheFirstAndListsBoth()
    {
        await MakeDirty();
        await Docs.NewSprite(16, 16);

        Assert.Equal(2, _studio.OpenDocuments.Count);
        using var list = JsonDocument.Parse(await Docs.ListDocuments());
        var documents = list.RootElement.GetProperty("documents");
        Assert.Equal(2, documents.GetArrayLength());
        Assert.Equal(1, documents.EnumerateArray().Count(d => d.GetProperty("active").GetBoolean()));
        Assert.Equal(16, _studio.Document.Width);
    }

    [Fact]
    public async Task UndoHistory_StaysSeparatePerSprite()
    {
        await MakeDirty(0, 0);                              // A: red at (0, 0)
        int a = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);                         // B
        await Drawing.Draw([Px(1, 1, "#0000FF")]);          // B: blue at (1, 1)

        await Docs.Undo();                                  // undoes only B's blue
        Assert.Equal(0u, Cel().Get(1, 1));

        await Docs.SwitchDocument(a.ToString());
        Assert.Equal(Red, Cel().Get(0, 0));                 // A untouched by B's undo
        Assert.True(_studio.IsDirty);

        await Docs.Undo();                                  // A's own undo works
        Assert.Equal(0u, Cel().Get(0, 0));
    }

    [Fact]
    public async Task FrameAndLayer_AreKeptPerSprite()
    {
        _studio.EditDocument("add frame", d => d.AddFrame(0));
        _studio.ActiveFrame = 1;
        int a = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8, frames: 3);
        _studio.ActiveFrame = 2;

        await Docs.SwitchDocument(a.ToString());
        Assert.Equal(1, _studio.ActiveFrame);
        Assert.Equal(0, _studio.ActiveLayer);
    }

    [Fact]
    public async Task CloseWithoutDiscard_RefusesADirtySprite()
    {
        await MakeDirty();
        int a = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);

        var ex = await Assert.ThrowsAsync<McpException>(() => Docs.CloseDocument(a.ToString()));
        Assert.Contains("unsaved changes", ex.Message);
        Assert.Equal(2, _studio.OpenDocuments.Count);

        await Docs.CloseDocument(a.ToString(), discard: true);
        Assert.Single(_studio.OpenDocuments);
    }

    [Fact]
    public async Task CloseActive_ShowsANeighbour_AndClosingTheLastOpensABlankSprite()
    {
        await MakeDirty();
        int first = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);
        int second = _studio.ActiveDocumentId;

        await Docs.CloseDocument(discard: true);            // closes the active one (second)
        Assert.Equal(first, _studio.ActiveDocumentId);

        await Docs.CloseDocument(discard: true);            // the last one: a blank sprite replaces it
        Assert.Single(_studio.OpenDocuments);
        Assert.Equal("Untitled", _studio.DocumentName);
        Assert.False(_studio.IsDirty);
        Assert.NotEqual(first, _studio.ActiveDocumentId);
        Assert.NotEqual(second, _studio.ActiveDocumentId);
    }

    [Fact]
    public async Task ABlankUntitledTab_IsReplacedNotDuplicated()
    {
        await Docs.NewSprite(4, 4);

        Assert.Single(_studio.OpenDocuments);
        Assert.Equal((4, 4), (_studio.Document.Width, _studio.Document.Height));
    }

    [Fact]
    public async Task TheLimitOfSixteenSprites_IsEnforced()
    {
        await MakeDirty();                                  // the start-up tab is not blank any more
        for (int i = 1; i < DocumentTabs.MaxOpen; i++) await Docs.NewSprite(4, 4);
        Assert.Equal(DocumentTabs.MaxOpen, _studio.OpenDocuments.Count);

        var ex = await Assert.ThrowsAsync<McpException>(() => Docs.NewSprite(4, 4));
        Assert.Contains($"{DocumentTabs.MaxOpen} sprites are already open", ex.Message);
        Assert.Equal(DocumentTabs.MaxOpen, _studio.OpenDocuments.Count);
    }

    [Fact]
    public async Task NewTabFalse_ReplacesTheActiveSprite_AndKeepsItsId()
    {
        await MakeDirty();
        int id = _studio.ActiveDocumentId;
        await Assert.ThrowsAsync<McpException>(() => Docs.NewSprite(16, 16, new_tab: false));

        await Docs.NewSprite(16, 16, discard_changes: true, new_tab: false);

        Assert.Single(_studio.OpenDocuments);
        Assert.Equal(id, _studio.ActiveDocumentId);
        Assert.Equal(16, _studio.Document.Width);
    }

    [Fact]
    public async Task CopyFromDocument_CopiesPixelsWithAnOffset_AsOneUndoStep_AndLeavesTheSourceAlone()
    {
        await Drawing.Draw([Px(1, 1), Px(2, 2, "#0000FF")]);   // the source (8x8), layer 0
        int source = _studio.ActiveDocumentId;
        await Docs.NewSprite(16, 16);
        int undoBefore = _studio.History.Count;

        await Docs.CopyFromDocument(source.ToString(), first_frame: 0, x: 3, y: 4);

        Assert.Equal(Red, Cel().Get(4, 5));
        Assert.Equal(Blue, Cel().Get(5, 6));
        Assert.Equal(undoBefore + 1, _studio.History.Count);

        await Docs.Undo();
        Assert.Equal(0u, Cel().Get(4, 5));

        await Docs.SwitchDocument(source.ToString());
        Assert.Equal(Red, Cel().Get(1, 1));
        Assert.Equal(Blue, Cel().Get(2, 2));
        Assert.Equal(8, _studio.Document.Width);
    }

    [Fact]
    public async Task CopyFromDocument_ClipsWhatFallsOutsideTheCanvas()
    {
        await Drawing.Draw([Px(1, 1)]);
        int source = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);

        await Docs.CopyFromDocument(source.ToString(), first_frame: 0, x: -1, y: -1);

        Assert.Equal(Red, Cel().Get(0, 0));
    }

    [Fact]
    public async Task CopyFromDocument_AddsMissingFramesAndLayers()
    {
        _studio.EditDocument("add frame", d => d.AddFrame(0));
        _studio.EditMeta("add layer", d => d.AddLayer(d.Layers.Count - 1));
        await Drawing.Draw([Px(0, 0)]);                       // frame 1 is the active one; paint on layer 1 too
        _studio.ActiveFrame = 0;
        int source = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8, frames: 1);

        await Docs.CopyFromDocument(source.ToString(), first_frame: 0, last_frame: 1, layers: [0, 1], to_frame: 0);

        Assert.Equal(2, _studio.Document.Frames.Count);
        Assert.Equal(2, _studio.Document.Layers.Count);
    }

    [Fact]
    public async Task CopyFromDocument_CannotCopyFromTheActiveSprite()
    {
        await MakeDirty();
        await Assert.ThrowsAsync<McpException>(() => Docs.CopyFromDocument(_studio.ActiveDocumentId.ToString(), first_frame: 0));
    }

    [Fact]
    public async Task SwitchDocument_ByIdOrNameCaseInsensitive_ReportsTheActiveSprite()
    {
        await MakeDirty();
        int first = _studio.ActiveDocumentId;

        string byName = await Docs.SwitchDocument("untitled");
        Assert.StartsWith("[Untitled] ", byName);
        Assert.Equal(first, _studio.ActiveDocumentId);

        string byId = await Docs.SwitchDocument(first.ToString());
        Assert.StartsWith("[Untitled] ", byId);
    }

    [Fact]
    public async Task NewSpriteAndCopy_PrefixTheirReplyWithTheSpriteName()
    {
        string created = await Docs.NewSprite(8, 8);
        Assert.StartsWith("[Untitled] ", created);
        await MakeDirty();
        int source = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);
        string copied = await Docs.CopyFromDocument(source.ToString(), first_frame: 0);
        Assert.StartsWith("[Untitled 2] ", copied);            // the new sprite; "Untitled" was taken
    }

    [Fact]
    public async Task NewSprite_DefaultNamesAreMadeUnique_SoANameStillFindsOneSprite()
    {
        await MakeDirty();
        await Docs.NewSprite(8, 8);                           // "Untitled 2"
        await Docs.NewSprite(8, 8);                           // "Untitled 3"

        Assert.Equal(new[] { "Untitled", "Untitled 2", "Untitled 3" }, _studio.OpenDocuments.Select(d => d.Name));
        string second = await Docs.SwitchDocument("Untitled 2");
        Assert.StartsWith("[Untitled 2] ", second);
        var missing = await Assert.ThrowsAsync<McpException>(() => Docs.SwitchDocument("nope"));
        Assert.Contains("No open sprite", missing.Message);
    }

    [Fact]
    public async Task NewSprite_NameIsUsedForTheTab_AndATakenNameGetsANumber()
    {
        await MakeDirty();                                    // "Untitled"
        string hero = await Docs.NewSprite(8, 8, name: "  Hero  ");
        Assert.StartsWith("[Hero] ", hero);
        await Docs.NewSprite(8, 8);                           // "Untitled" is taken: "Untitled 2"
        await Docs.NewSprite(8, 8, name: "hero");             // case-insensitively taken: "hero 2"
        await Docs.NewSprite(8, 8);                           // "Untitled 3"

        Assert.Equal(new[] { "Untitled", "Hero", "Untitled 2", "hero 2", "Untitled 3" }, _studio.OpenDocuments.Select(d => d.Name));
        await Assert.ThrowsAsync<McpException>(() => Docs.NewSprite(8, 8, name: "   "));
        await Assert.ThrowsAsync<McpException>(() => Docs.NewSprite(8, 8, name: new string('x', DocumentTools.MaxNameLength + 1)));
    }

    /// <summary>Paints a blue disc (radius 2, centre 5,5) into the active sprite's cel; the rest stays transparent.</summary>
    private void PaintBlueDisc()
    {
        for (int x = 0; x < 8; x++)
            for (int y = 0; y < 8; y++)
                if ((x - 5) * (x - 5) + (y - 5) * (y - 5) <= 4) Cel().Set(x, y, Blue);
    }

    /// <summary>Paints a red 4x4 square in the top-left of the active sprite's cel.</summary>
    private void PaintRedRect()
    {
        for (int x = 0; x < 4; x++)
            for (int y = 0; y < 4; y++) Cel().Set(x, y, Red);
    }

    [Fact]
    public async Task CopyFromDocument_TransparentSourcePixels_LeaveTheTargetPaintedUnderneath()
    {
        PaintBlueDisc();                                      // the source: the first tab
        int source = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);                           // the target
        PaintRedRect();

        await Docs.CopyFromDocument(source.ToString(), first_frame: 0);

        Assert.Equal(Red, Cel().Get(0, 0));                   // the red rectangle is still there
        Assert.Equal(Red, Cel().Get(3, 3));
        Assert.Equal(Blue, Cel().Get(5, 5));                  // and the blue disc is on it
        Assert.Equal(Blue, Cel().Get(3, 5));
        Assert.Equal(0u, Cel().Get(7, 0));
    }

    [Fact]
    public async Task CopyFromDocument_ReplaceMode_ErasesTheTargetWhereTheSourceIsTransparent()
    {
        PaintBlueDisc();
        int source = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);
        PaintRedRect();

        await Docs.CopyFromDocument(source.ToString(), first_frame: 0, transparent: "replace");

        Assert.Equal(0u, Cel().Get(0, 0));
        Assert.Equal(Blue, Cel().Get(5, 5));
        await Assert.ThrowsAsync<McpException>(() => Docs.CopyFromDocument(source.ToString(), first_frame: 0, transparent: "erase"));
    }

    [Fact]
    public async Task CopyFromDocument_SkipMode_BlendsASemiTransparentSourcePixelOverTheTarget()
    {
        Cel().Set(0, 0, 0x80FF0000);                          // the source: half-transparent red
        int source = _studio.ActiveDocumentId;
        await Docs.NewSprite(8, 8);
        Cel().Set(0, 0, Blue);

        await Docs.CopyFromDocument(source.ToString(), first_frame: 0);

        Assert.Equal(PixelArtStudio.Core.Drawing.Compositor.BlendOver(Blue, 0x80FF0000), Cel().Get(0, 0));
    }

    [Fact]
    public async Task OpenFile_ForAFileAlreadyOpen_SwitchesToItsTabAndKeepsItsUnsavedEdits()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pxs-open-{Guid.NewGuid():N}.pxs");
        try
        {
            var saved = SpriteDocument.Create(8, 8);
            saved.GetCel(0, 0).Set(0, 0, Blue);
            ProjectFile.Save(saved, path);
            string name = Path.GetFileNameWithoutExtension(path);

            await MakeDirty();
            int first = _studio.ActiveDocumentId;
            string opened = await Docs.OpenFile(path);
            Assert.StartsWith($"[{name}] Opened", opened);
            int tab = _studio.ActiveDocumentId;
            await Drawing.Draw([Px(0, 0)]);                   // an unsaved edit in the opened tab

            await Docs.SwitchDocument(first.ToString());
            string again = await Docs.OpenFile(path.ToUpperInvariant());   // same file, other letter case

            Assert.Equal($"[{name}] Already open; switched to it.", again);
            Assert.Equal(tab, _studio.ActiveDocumentId);
            Assert.Equal(2, _studio.OpenDocuments.Count);
            Assert.True(_studio.OpenDocuments.Single(d => d.Id == tab).Dirty);
            Assert.Equal(Red, Cel().Get(0, 0));               // not reloaded from disk: Blue would be back
        }
        finally
        {
            File.Delete(path);
        }
    }
}
