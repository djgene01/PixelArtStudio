using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

// Parameter names are the argument names clients see, hence snake_case.
[McpServerToolType]
public sealed class DocumentTools(IStudioSession session)
{
    public const int MaxNewFrames = 256;
    public const int MaxNameLength = 64;

    [McpServerTool(Name = "get_state", ReadOnly = true)]
    [Description("Returns the open sprite: size, name, file path, unsaved flag, active frame and layer, layers (bottom first, with lock, " +
                 "blend mode, group and reference flag), groups, frame durations, tags, linked cels (frames sharing one cel per layer), " +
                 "palette (index = slot), colour cycles (layers: null for every layer; pixels_in_cycle: pixels of the active frame showing the cycle's colours) and cycle warnings.")]
    public Task<string> GetState() => session.RunAsync(e =>
    {
        var doc = e.Document;
        var links = new List<object>();
        for (int l = 0; l < doc.Layers.Count; l++)
        {
            foreach (var shared in Enumerable.Range(0, doc.Frames.Count).GroupBy(f => doc.GetCel(f, l), ReferenceEqualityComparer.Instance))
                if (shared.Count() > 1) links.Add(new { Layer = l, Frames = shared.ToList() });
        }
        var slotCounts = ColorCycleMap.BuildSlotLookup(doc.Palette, doc.Cycles)
            .Count(Compositor.Flatten(doc, e.ActiveFrame, includeReference: false).Pixels);
        return Json(new
        {
            Id = e.ActiveDocumentId,
            Name = e.DocumentName,
            Path = e.FilePath,
            Dirty = e.IsDirty,
            doc.Width,
            doc.Height,
            ActiveFrame = e.ActiveFrame,
            ActiveLayer = e.ActiveLayer,
            Layers = doc.Layers.Select((l, i) => new
            {
                Index = i, l.Name, l.Visible, l.Opacity, l.Locked, Blend = l.Blend.ToString().ToLowerInvariant(), l.Group, Reference = l.IsReference,
            }),
            Groups = doc.Groups.Select(g => new { g.Name, g.Visible, g.Opacity }),
            Frames = doc.Frames.Select((f, i) => new { Index = i, f.DurationMs }),
            Tags = doc.Tags.Select(t => new { t.Name, FirstFrame = t.First, LastFrame = t.Last }),
            Links = links,
            DistinctCels = doc.DistinctCels().Count(),
            Palette = doc.Palette.Colors.Select(ColorUtil.ToHex),
            Cycles = doc.Cycles.Select((c, i) => new { Index = i, c.Name, c.First, c.Last, c.StepMs, c.Reverse, c.Enabled, c.PingPong, c.Offset, Interpolation = c.Interpolation.ToString().ToLowerInvariant(), c.SubSteps, c.Layers, PixelsInCycle = slotCounts[i].Sum() }),
            CycleWarnings = doc.CycleWarnings().Select(w => w.Message),
        });
    });

    [McpServerTool(Name = "new_sprite", Destructive = true)]
    [Description("Opens a blank sprite (one layer, transparent) in a new tab and makes it the active one; the other sprites stay open. " +
                 "A blank untitled tab is replaced instead. The tab is named by name (default \"Untitled\"); when that name is taken by " +
                 "another open sprite it gets a number, as in \"Untitled 2\". With new_tab=false it replaces the active sprite, which " +
                 "fails if that has unsaved changes unless discard_changes is true.")]
    public Task<string> NewSprite(
        [Description("Width in pixels, 1-4096.")] int width,
        [Description("Height in pixels, 1-4096.")] int height,
        [Description("Number of blank frames, 1-256.")] int frames = 1,
        [Description("With new_tab=false only: drop unsaved changes in the active sprite.")] bool discard_changes = false,
        [Description("true (default): open in a new tab. false: replace the active sprite.")] bool new_tab = true,
        [Description("Name of the tab and sprite, up to 64 characters. Default: \"Untitled\".")] string? name = null)
    {
        CheckSize(width, height);
        if (frames < 1 || frames > MaxNewFrames) throw new McpException($"frames must be 1 to {MaxNewFrames} (got {frames}).");
        CheckBudget(width, height, 1, frames);
        string title = name == null ? "Untitled" : name.Trim();
        if (title.Length == 0 || title.Length > MaxNameLength) throw new McpException($"name must be 1 to {MaxNameLength} characters.");

        return session.RunAsync(e =>
        {
            var doc = SpriteDocument.Create(width, height);
            for (int i = 1; i < frames; i++) doc.AddFrame(i - 1);
            if (new_tab)
            {
                if (!e.CanOpenDocument) throw TabLimit(e);
                e.OpenInNewTab(doc, null, title);
            }
            else
            {
                RefuseIfDirty(e, discard_changes);
                e.ReplaceDocument(doc, null, title);
            }
            return $"[{e.DocumentName}] New {width}x{height} sprite with {frames} frame(s) and 1 layer.";
        });
    }

    [McpServerTool(Name = "open_file", Destructive = true)]
    [Description("Opens a .pxs project, or a PNG/BMP/GIF/WebP image (animated files open as frames), in a new tab that becomes active. " +
                 "A .pxs that is already open in a tab is not opened again: that tab becomes active instead, unchanged, even if it has " +
                 "unsaved changes. With new_tab=false it replaces the active sprite, which fails if that has unsaved changes unless discard_changes is true.")]
    public async Task<string> OpenFile(
        [Description("Absolute path of the file.")] string path,
        [Description("With new_tab=false only: drop unsaved changes in the active sprite.")] bool discard_changes = false,
        [Description("true (default): open in a new tab. false: replace the active sprite.")] bool new_tab = true)
    {
        CheckAbsolute(path);
        if (!File.Exists(path)) throw new McpException($"File not found: {path}");

        bool isProject = string.Equals(Path.GetExtension(path), ProjectFile.Extension, StringComparison.OrdinalIgnoreCase);
        SpriteDocument doc;
        try
        {
            doc = await Task.Run(() => isProject ? ProjectFile.Load(path) : ImageImporter.LoadDocument(path));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new McpException($"Could not open {path}: {ex.Message}", ex);
        }

        string name = Path.GetFileNameWithoutExtension(path);
        return await session.RunAsync(e =>
        {
            // Already open: switch to its tab and leave it as it is (no reload, so unsaved edits are kept).
            if (e.OpenDocuments.FirstOrDefault(d => DocumentTabs.SamePath(d.Path, path)) is { } open)
            {
                e.SwitchDocument(open.Id);
                return $"[{open.Name}] Already open; switched to it.";
            }
            if (new_tab)
            {
                if (!e.CanOpenDocument) throw TabLimit(e);
                e.OpenInNewTab(doc, isProject ? path : null, name);
            }
            else
            {
                RefuseIfDirty(e, discard_changes);
                e.ReplaceDocument(doc, isProject ? path : null, name);
            }
            return $"[{e.DocumentName}] Opened {path}: {doc.Width}x{doc.Height}, {doc.Frames.Count} frame(s), {doc.Layers.Count} layer(s)." +
                   (isProject ? "" : " It is an unsaved sprite until you save it as .pxs.") + CycleWarningText(doc);
        });
    }

    [McpServerTool(Name = "list_documents", ReadOnly = true)]
    [Description("Lists the open sprites (tabs): id, name, file path, size, frame and layer counts, unsaved flag, and which one is active. " +
                 "Tools that change a sprite act on the active one; switch_document makes another one active.")]
    public Task<string> ListDocuments() => session.RunAsync(e => Json(new
    {
        MaxOpen = e.MaxOpenDocuments,
        Documents = e.OpenDocuments.Select(d => new { d.Id, d.Name, d.Path, d.Width, d.Height, d.Frames, d.Layers, d.Dirty, d.Active }),
    }));

    [McpServerTool(Name = "switch_document", ReadOnly = true)]
    [Description("Makes another open sprite the active one, so the other tools act on it. Give its id or its name (from list_documents).")]
    public Task<string> SwitchDocument(
        [Description("Id or name of an open sprite.")] string document) => session.RunAsync(e =>
    {
        var target = ResolveDocument(e, document);
        e.SwitchDocument(target.Id);
        return $"[{target.Name}] is the active sprite now (id {target.Id}).";
    });

    [McpServerTool(Name = "close_document", Destructive = true)]
    [Description("Closes an open sprite (tab) without saving it. Without document, closes the active sprite. A sprite with unsaved " +
                 "changes is refused unless discard=true: switch_document to it and call save first, or pass discard=true to drop the changes. " +
                 "Closing the last sprite opens a blank one.")]
    public Task<string> CloseDocument(
        [Description("Id or name of the sprite to close. Default: the active sprite.")] string? document = null,
        [Description("Drop unsaved changes in that sprite.")] bool discard = false) => session.RunAsync(e =>
    {
        var target = ResolveDocument(e, document);
        if (target.Dirty && !discard)
            throw new McpException($"[{target.Name}] has unsaved changes. Switch to it and call save first, or pass discard=true to drop them.");
        e.CloseDocument(target.Id);
        return $"[{target.Name}] closed. The active sprite is [{e.DocumentName}].";
    });

    [McpServerTool(Name = "copy_from_document", Destructive = true)]
    [Description("Copies cels from another open sprite into the active one, as one undo step. Frames first_frame..last_frame of the source " +
                 "land at to_frame (default: the active frame) in the active sprite, placed at offset x, y. Layers are matched by index " +
                 "(layers, default all); the active sprite gets extra frames and layers when it lacks them. Pixels under a copied canvas " +
                 "are changed only where the source has paint: transparent source pixels leave the target as it is (transparent=skip, " +
                 "default), and semi-transparent ones are blended over it. transparent=replace overwrites the target everywhere, " +
                 "transparent pixels included. The rest is clipped. The source is not changed.")]
    public Task<string> CopyFromDocument(
        [Description("Id or name of the open sprite to copy from. It must not be the active one.")] string document,
        [Description("First frame of the source to copy.")] int first_frame,
        [Description("Last frame of the source to copy. Default: first_frame.")] int? last_frame = null,
        [Description("Source layer indices to copy. Default: all layers.")] int[]? layers = null,
        [Description("Frame of the active sprite where the first copied frame goes. Default: the active frame.")] int? to_frame = null,
        [Description("Horizontal offset of the copied canvas in the active sprite, in pixels.")] int x = 0,
        [Description("Vertical offset of the copied canvas in the active sprite, in pixels.")] int y = 0,
        [Description("\"skip\" (default): transparent source pixels leave the target unchanged. \"replace\": they erase the target pixels.")] string transparent = "skip") => session.RunAsync(e =>
    {
        if (transparent is not ("skip" or "replace")) throw new McpException($"transparent must be \"skip\" or \"replace\" (got \"{transparent}\").");
        bool skipTransparent = transparent == "skip";
        var source = ResolveDocument(e, document);
        if (source.Active) throw new McpException($"Copy from another sprite: [{source.Name}] is the active one, and it is the target.");
        var origin = e.DocumentById(source.Id) ?? throw new McpException($"[{source.Name}] is no longer open.");
        var target = e.Document;

        int last = last_frame ?? first_frame;
        if (first_frame < 0 || last < first_frame || last >= origin.Frames.Count)
            throw new McpException($"[{source.Name}] has {origin.Frames.Count} frame(s); frames {first_frame}-{last} are not in it.");
        int frames = last - first_frame + 1;
        int at = to_frame ?? e.ActiveFrame;
        if (at < 0 || at > target.Frames.Count) throw new McpException($"to_frame must be 0 to {target.Frames.Count} (got {at}).");

        IReadOnlyList<int>? chosen = null;
        if (layers != null)
        {
            if (layers.Length == 0) throw new McpException("layers must name at least one layer.");
            foreach (int l in layers)
                if (l < 0 || l >= origin.Layers.Count) throw new McpException($"[{source.Name}] has {origin.Layers.Count} layer(s); layer {l} does not exist.");
            chosen = layers.Distinct().OrderBy(l => l).ToList();
        }
        int topLayer = chosen?.Max() ?? origin.Layers.Count - 1;
        int layerCount = Math.Max(target.Layers.Count, topLayer + 1);
        int frameCount = Math.Max(target.Frames.Count, at + frames);
        CheckBudget(target.Width, target.Height, layerCount, frameCount);

        e.EditDocument($"Copy from {source.Name}", d => CelCopy.Copy(origin, d, first_frame, last, at, chosen, x, y, skipTransparent));
        return $"[{e.DocumentName}] copied frame(s) {first_frame}-{last} of [{source.Name}] to frame {at} at offset {x}, {y}" +
               (skipTransparent ? "" : ", transparent pixels replaced") +
               (layers != null ? $", layers {string.Join(", ", chosen!)}" : "") + ".";
    });

    /// <summary>The open sprite named by an id or a name. Null means the active one.</summary>
    private static OpenDocument ResolveDocument(IStudioEditor e, string? reference)
    {
        var docs = e.OpenDocuments;
        if (reference == null) return docs.First(d => d.Active);
        string text = reference.Trim();
        if (int.TryParse(text, out int id) && docs.FirstOrDefault(d => d.Id == id) is { } byId) return byId;
        var named = docs.Where(d => string.Equals(d.Name, text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) return named[0];
        if (named.Count > 1)
            throw new McpException($"More than one open sprite is named '{text}' (ids {string.Join(", ", named.Select(d => d.Id))}). Use its id.");
        throw new McpException($"No open sprite has the id or name '{text}'. Open: {string.Join(", ", docs.Select(d => $"{d.Id} '{d.Name}'"))}.");
    }

    private static McpException TabLimit(IStudioEditor e) =>
        new($"{e.MaxOpenDocuments} sprites are already open. Close one with close_document first, or pass new_tab=false to replace the active one.");

    [McpServerTool(Name = "save")]
    [Description("Saves the sprite as a .pxs project (keeps layers and frames). Use export for PNG/GIF and other image formats.")]
    public Task<string> Save(
        [Description("Absolute .pxs path. Optional when the sprite already has a file. Missing folders are created.")] string? path = null) =>
        session.RunAsync(e =>
        {
            string target = path ?? e.FilePath ?? throw new McpException("The sprite has never been saved; pass an absolute .pxs path.");
            CheckAbsolute(target);
            if (!string.Equals(Path.GetExtension(target), ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
                throw new McpException($"save writes .pxs projects only (got '{target}'). Use export for image formats.");
            try
            {
                e.Save(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new McpException($"Could not save {target}: {ex.Message} The previous file was not changed.", ex);
            }
            return $"Saved {target}";
        });

    [McpServerTool(Name = "export")]
    [Description("Exports the flattened sprite (visible layers; reference layers are left out) to image files and returns the files " +
                 "written. Multi-frame formats also report the loop length and image count. ico writes a Windows icon with several " +
                 "sizes from the current frame (whole-number ratios stay sharp); ico_own_frames gives a size its own hand-drawn frame. " +
                 "tag exports one tag's frames; split_by_tags writes one file per tag (sprite sheets: one row per tag).")]
    public async Task<string> Export(
        [Description("Absolute output path; its folder is created when missing. For png_sequence, files are named <name>_0001.png and so on next to it; with split_by_tags, <name>_<tag>.")] string path,
        [Description("One of: png, bmp, ico (one frame), png_sequence, sprite_sheet, gif, apng, webp (animated).")] string format,
        [Description("Integer nearest-neighbour upscale, 1-16. Not used by ico.")] int scale = 1,
        [Description("Frame for png, bmp and ico. Default: the active frame.")] int? frame = null,
        [Description("First frame of the range for multi-frame formats. Default: 0.")] int? first_frame = null,
        [Description("Last frame of the range (inclusive). Default: the last frame.")] int? last_frame = null,
        [Description("sprite_sheet columns; 0 means one row.")] int columns = 0,
        [Description("Animated formats: loop forever (true) or play once.")] bool loop = true,
        [Description("sprite_sheet: also write a .json file with frame rectangles, durations and tags.")] bool write_json = false,
        [Description("Multi-frame formats: render colour cycling into the output (an image per cycle step, over one full loop).")] bool bake_cycles = false,
        [Description("ico: sizes in px, 1-256. Default [16, 24, 32, 48, 64, 256].")] int[]? ico_sizes = null,
        [Description("ico: sizes drawn in their own frame, e.g. {\"16\": 1}: the 16 px icon is the top-left 16x16 of frame 1.")] Dictionary<string, int>? ico_own_frames = null,
        [Description("Multi-frame formats: export only this tag's frames (instead of first_frame/last_frame).")] string? tag = null,
        [Description("Multi-frame formats: one output per tag.")] bool split_by_tags = false)
    {
        CheckAbsolute(path);
        var exportFormat = format.Trim().ToLowerInvariant() switch
        {
            "png" => ExportFormat.Png,
            "bmp" => ExportFormat.Bmp,
            "ico" => ExportFormat.Ico,
            "png_sequence" => ExportFormat.PngSequence,
            "sprite_sheet" => ExportFormat.SpriteSheet,
            "gif" => ExportFormat.Gif,
            "apng" => ExportFormat.Apng,
            "webp" => ExportFormat.WebP,
            _ => throw new McpException($"format '{format}' is not valid; use png, bmp, ico, png_sequence, sprite_sheet, gif, apng or webp."),
        };
        if (scale < 1 || scale > ImageExporter.MaxScale) throw new McpException($"scale must be 1 to {ImageExporter.MaxScale} (got {scale}).");
        if (columns < 0) throw new McpException($"columns must be 0 or more (got {columns}).");
        if (tag != null && split_by_tags) throw new McpException("Pass either tag or split_by_tags, not both.");
        var sizes = (ico_sizes ?? IcoExporter.DefaultSizes).Distinct().ToList();
        if (sizes.Count == 0 || sizes.Any(s => s < 1 || s > IcoExporter.MaxSize)) throw new McpException($"ico_sizes must be 1 to {IcoExporter.MaxSize}.");
        var ownFrames = new Dictionary<int, int>();
        foreach (var (key, value) in ico_own_frames ?? [])
        {
            if (!int.TryParse(key, out int size) || size < 1 || size > IcoExporter.MaxSize)
                throw new McpException($"ico_own_frames key '{key}' must be an icon size from 1 to {IcoExporter.MaxSize}.");
            ownFrames[size] = value;
            if (!sizes.Contains(size)) sizes.Add(size);
        }
        var (doc, options) = await session.RunAsync(e =>
        {
            int count = e.Document.Frames.Count;
            int first = CheckIndex(first_frame ?? 0, count, "first_frame");
            int last = CheckIndex(last_frame ?? count - 1, count, "last_frame");
            if (last < first) throw new McpException($"last_frame {last} is before first_frame {first}.");
            if (tag != null && e.Document.FindTag(tag) == null)
                throw new McpException($"There is no tag named '{tag}'. Tags: {string.Join(", ", e.Document.Tags.Select(t => t.Name).DefaultIfEmpty("none"))}.");
            foreach (var (size, own) in ownFrames) CheckIndex(own, count, $"ico_own_frames[{size}]");
            var opts = new ExportOptions
            {
                Format = exportFormat,
                Scale = scale,
                CurrentFrame = Frame(e, frame),
                FirstFrame = first,
                LastFrame = last,
                SheetColumns = columns,
                Loop = loop,
                WriteJson = write_json,
                BakeCycles = bake_cycles,
                IcoSizes = sizes,
                IcoOwnFrames = ownFrames,
                Tag = tag,
                SplitByTags = split_by_tags,
            };
            return (e.Document.Clone(), opts);
        });

        try
        {
            var (files, truncated) = await Task.Run(() =>
            {
                var written = ImageExporter.Export(doc, path, options, out bool cut);
                return (written, cut);
            });
            return "Exported:\n" + string.Join("\n", files) + TimingNote(doc, options, truncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            throw new McpException($"Export failed: {ex.Message}", ex);
        }
    }

    /// <summary>The loop length and image count of a multi-frame export, and a note when baked cycling was cut short.</summary>
    private static string TimingNote(SpriteDocument doc, ExportOptions options, bool truncated)
    {
        if (!ImageExporter.IsMultiFrame(options.Format)) return "";
        var ranges = options.SplitByTags && doc.Tags.Count > 0
            ? doc.Tags.Select(t => (t.Name, t.First, t.Last)).ToList()
            : [("", ImageExporter.FrameRange(doc, options).First, ImageExporter.FrameRange(doc, options).Last)];
        var lines = ranges.Select(r =>
        {
            bool bake = options.BakeCycles && doc.Cycles.Any(c => c.Enabled);
            long loop = 0;
            for (int f = r.Item2; f <= r.Item3; f++) loop += doc.Frames[f].DurationMs;
            int images = r.Item3 - r.Item2 + 1;
            if (bake) (loop, images, _) = CycleTimeline.Describe(doc, r.Item2, r.Item3);
            string label = r.Item1.Length > 0 ? $"{r.Item1}: " : "";
            return $"{label}loop {loop} ms, {images} image(s){(bake ? " (colour cycling baked)" : "")}.";
        });
        string note = "\n" + string.Join("\n", lines);
        if (truncated)
            note += $"\nThe colour cycling loop was longer than {CycleTimeline.MaxLoopMs / 1000} s or {CycleTimeline.MaxSegments} images, " +
                    "so it was cut short and will not loop seamlessly. Retime the cycles so their loops line up.";
        return note;
    }

    [McpServerTool(Name = "set_active")]
    [Description("Selects the frame and/or layer shown and edited in the app, so the user sees what you are working on.")]
    public Task<string> SetActive(
        [Description("Frame index.")] int? frame = null,
        [Description("Layer index (0 is the bottom).")] int? layer = null) =>
        session.RunAsync(e =>
        {
            int f = Frame(e, frame), l = Layer(e, layer);
            e.ActiveFrame = f;
            e.ActiveLayer = l;
            return $"Active: frame {f}, {LayerLabel(e, l)}.";
        });

    [McpServerTool(Name = "undo")]
    [Description("Undoes the last step (yours or the user's). Each tool call that changes the sprite is one step.")]
    public Task<string> Undo() => session.RunAsync(e => e.Undo() is { } name ? $"Undid: {name}" : "Nothing to undo.");

    [McpServerTool(Name = "redo")]
    [Description("Redoes the last undone step.")]
    public Task<string> Redo() => session.RunAsync(e => e.Redo() is { } name ? $"Redid: {name}" : "Nothing to redo.");
}
