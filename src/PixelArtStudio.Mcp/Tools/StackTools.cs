using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Core.Stacking;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

/// <summary>Sprite stacking: preview the sprite's slices as a 3D model and export it for three.js.</summary>
[McpServerToolType]
public sealed class StackTools(IStudioSession session)
{
    public const int MaxAngles = 16;

    private const string SourceHelp = "frames (default): each frame is one horizontal slice seen from above, frame 0 at the bottom. " +
                                      "layers: each layer of one frame is a slice, layer 0 at the bottom.";

    [McpServerTool(Name = "view_stack", ReadOnly = true)]
    [Description("Returns a PNG preview of the sprite stacked into a 3D model (sprite stacking), seen from several angles side by side. " +
                 "Use it to check a model while you draw its slices, before export_model. For a sprite with a stack rig, " +
                 "view_stack_pose shows the rig posed (rest pose or an animation). The background is a checkerboard unless background is set. " +
                 "Previews over 1024 px or 700 KB are shrunk; save_to writes the full-size PNG.")]
    public async Task<IEnumerable<ContentBlock>> ViewStack(
        [Description(SourceHelp)] string source = "frames",
        [Description("frames: first (bottom) frame. Default 0.")] int? first_frame = null,
        [Description("frames: last (top) frame. Default: the last frame.")] int? last_frame = null,
        [Description("frames: use this tag's frames as the slices.")] string? tag = null,
        [Description("layers: the frame whose layers are stacked. Default: the active frame.")] int? frame = null,
        [Description("Voxels per slice, 1-32: how tall each slice is. Default 1.")] int slice_thickness = 1,
        [Description("How many angles, 1-16, spread over a full turn. Default 4.")] int angles = 4,
        [Description("Turn of the first view in degrees. Default 0 (the canvas bottom faces the viewer).")] double yaw = 0,
        [Description("Camera height in degrees, 15 (side) to 90 (straight down). Default 45.")] double pitch = StackRenderer.DefaultPitch,
        [Description("Backdrop behind the model: a #RRGGBB colour, or 'transparent' to keep transparency. Default: a grey checkerboard.")] string? background = null,
        [Description("Optional absolute .png path: also writes the full-size preview there (folders are created).")] string? save_to = null)
    {
        if (angles is < 1 or > MaxAngles) throw new McpException($"angles must be 1 to {MaxAngles} (got {angles}).");
        if (!double.IsFinite(yaw) || !double.IsFinite(pitch)) throw new McpException("yaw and pitch must be numbers.");
        if (pitch is < StackRenderer.MinPitch or > StackRenderer.MaxPitch)
            throw new McpException($"pitch must be {StackRenderer.MinPitch} to {StackRenderer.MaxPitch} degrees (got {pitch}).");
        var backdrop = Backdrop(background);
        CheckSavePath(save_to);

        var (doc, options) = await Snapshot(source, first_frame, last_frame, tag, frame, slice_thickness);
        var (image, label) = await Task.Run(() => Run(() =>
        {
            var model = VoxelModel.Build(doc, options);
            int size = StackRenderer.ImageSize(model);
            int columns = (int)Math.Ceiling(Math.Sqrt(angles));
            if (angles <= 4) columns = angles;
            int rows = (angles + columns - 1) / columns;
            if ((long)size * columns > ViewTools.MaxImageSize || (long)size * rows > ViewTools.MaxImageSize)
                throw new McpException($"The preview of this model would be over {ViewTools.MaxImageSize} px. Ask for fewer angles.");

            var sheet = new PixelBuffer(size * columns, size * rows);
            for (int i = 0; i < angles; i++)
            {
                var view = StackRenderer.Render(model, yaw + i * 360.0 / angles, pitch);
                Selection.Paste(sheet, view, i % columns * size, i / columns * size, skipTransparent: false);
            }
            int scale = Math.Clamp(ViewTools.TargetSheetSize / Math.Max(sheet.Width, sheet.Height), 1, ViewTools.MaxScale);
            string turns = string.Join(", ", Enumerable.Range(0, angles)
                .Select(i => ((yaw + i * 360.0 / angles) % 360).ToString("0.#", CultureInfo.InvariantCulture)));
            return (backdrop(Compositor.Scale(sheet, scale)),
                $"Sprite stack {Describe(model)}, pitch {pitch.ToString("0.#", CultureInfo.InvariantCulture)}, yaw {turns} degrees, shown at {scale}x.");
        }));
        return PreviewBlocks(image, label, save_to);
    }

    [McpServerTool(Name = "export_model")]
    [Description("Exports the sprite as a 3D model made by sprite stacking: a binary glTF (.glb) that three.js loads with GLTFLoader. " +
                 "+Y is up, the origin is at the centre of the base, and the canvas bottom faces +Z. Pixels at least half opaque are solid; " +
                 "reference layers are left out and colour cycles are not applied. Existing files are overwritten. " +
                 "A sprite with a stack rig (set_stack_rig) exports as a rigged model: each bone is a node, the animations are " +
                 "glTF animations, and the reply lists the bones and animations. Planes are never rigged.")]
    public async Task<string> ExportModel(
        [Description("Absolute output path ending in .glb; its folder is created when missing.")] string path,
        [Description(SourceHelp)] string source = "frames",
        [Description("frames: first (bottom) frame. Default 0.")] int? first_frame = null,
        [Description("frames: last (top) frame. Default: the last frame.")] int? last_frame = null,
        [Description("frames: use this tag's frames as the slices.")] string? tag = null,
        [Description("layers: the frame whose layers are stacked. Default: the active frame.")] int? frame = null,
        [Description("Voxels per slice, 1-32: how tall each slice is. Default 1.")] int slice_thickness = 1,
        [Description("voxels (default): a solid mesh of coloured cubes, good from every angle. planes: textured flat slices, the classic " +
                     "sprite-stacking look, see-through from the side.")] string style = "voxels",
        [Description("Size of one pixel in three.js units. Default 0.1.")] double voxel_size = ModelExportOptions.DefaultVoxelSize,
        [Description("Show the exact pixel colours and ignore scene lights. Default false.")] bool unlit = false,
        [Description("Also write <name>.viewer.html, a page that shows the model with three.js (loads three.js from the internet). Default false.")]
        bool write_viewer = false,
        [Description("Export the stack rig as a skeleton with its animations (solid voxels only). Default: automatic, rigged when the sprite has " +
                     "a rig and style is voxels. true with planes is an error.")] bool? rigged = null)
    {
        CheckAbsolute(path);
        if (!string.Equals(Path.GetExtension(path), ModelExporter.Extension, StringComparison.OrdinalIgnoreCase))
            throw new McpException($"export_model writes {ModelExporter.Extension} files (got '{path}').");
        var modelStyle = ParseEnum(style, "style", ModelStyle.Voxels);

        var (doc, stack) = await Snapshot(source, first_frame, last_frame, tag, frame, slice_thickness);
        var options = new ModelExportOptions
        {
            Stack = stack, Style = modelStyle, VoxelSize = voxel_size, Unlit = unlit, WriteViewer = write_viewer, Rigged = rigged,
        };
        var result = await Task.Run(() => Run(() =>
        {
            try
            {
                return ModelExporter.Export(doc, path, options);
            }
            catch (ArgumentException ex)
            {
                throw new McpException(ex.Message, ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new McpException($"Export failed: {ex.Message}", ex);
            }
        }));
        var model = result.Model;
        bool isRigged = rigged ?? (doc.StackRig != null && modelStyle == ModelStyle.Voxels);
        string rigText = "";
        if (isRigged && doc.StackRig is { } rig)
        {
            string bones = string.Join(", ", rig.Bones.Select(b => b.Name));
            string animations = rig.Animations.Count == 0
                ? "none"
                : string.Join(", ", rig.Animations.Select(a => $"{a.Name} ({a.DurationMs} ms)"));
            rigText = $"Rigged: bones {bones}; animations {animations}.\n";
        }
        return "Exported:\n" + string.Join("\n", result.Files) +
               $"\n{modelStyle.ToString().ToLowerInvariant()} model {Describe(model)}, {result.Triangles} triangles, " +
               FormattableString.Invariant(
                   $"{model.Width * voxel_size:0.###} x {model.Height * voxel_size:0.###} x {model.Depth * voxel_size:0.###} units (X x Y x Z).\n") +
               rigText +
               $"three.js: new GLTFLoader().load('{Path.GetFileName(path)}', gltf => scene.add(gltf.scene));";
    }

    /// <summary>A copy of the document and the checked stack options, taken on the editor's thread.</summary>
    internal Task<(SpriteDocument, StackOptions)> Snapshot(string source, int? firstFrame, int? lastFrame, string? tag, int? frame, int thickness)
    {
        var from = ParseEnum(source, "source", SliceSource.Frames);
        if (thickness is < 1 or > StackOptions.MaxThickness)
            throw new McpException($"slice_thickness must be 1 to {StackOptions.MaxThickness} (got {thickness}).");
        if (tag != null && (firstFrame != null || lastFrame != null)) throw new McpException("Pass either tag or first_frame/last_frame, not both.");
        if (from == SliceSource.Layers && (tag != null || firstFrame != null || lastFrame != null))
            throw new McpException("tag, first_frame and last_frame apply to source=frames; with source=layers pass frame.");
        if (from == SliceSource.Frames && frame != null)
            throw new McpException("frame applies to source=layers; with source=frames pass first_frame and last_frame.");

        return session.RunAsync(e =>
        {
            var doc = e.Document;
            int count = doc.Frames.Count;
            var options = new StackOptions { Source = from, Thickness = thickness };
            if (from == SliceSource.Layers)
            {
                options.Frame = Frame(e, frame);
            }
            else if (tag != null)
            {
                var found = doc.FindTag(tag) ?? throw new McpException(
                    $"There is no tag named '{tag}'. Tags: {string.Join(", ", doc.Tags.Select(t => t.Name).DefaultIfEmpty("none"))}.");
                (options.FirstFrame, options.LastFrame) = (found.First, found.Last);
            }
            else
            {
                options.FirstFrame = CheckIndex(firstFrame ?? 0, count, "first_frame");
                options.LastFrame = CheckIndex(lastFrame ?? count - 1, count, "last_frame");
                if (options.LastFrame < options.FirstFrame)
                    throw new McpException($"last_frame {options.LastFrame} is before first_frame {options.FirstFrame}.");
            }
            return (doc.Clone(), options);
        });
    }

    /// <summary>Reports a model that cannot be built as a tool error.</summary>
    private static T Run<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (InvalidOperationException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    private static string Describe(VoxelModel model) =>
        $"{model.Width} x {model.Height} x {model.Depth} voxels (X x Y x Z) from {model.SliceCount} slice(s)";
}
