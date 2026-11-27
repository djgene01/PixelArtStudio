using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Core.Model;
using static PixelArtStudio.Mcp.Tools.ToolHelpers;

namespace PixelArtStudio.Mcp.Tools;

[McpServerToolType]
public sealed class LayerTools(IStudioSession session)
{
    [McpServerTool(Name = "add_layer")]
    [Description("Adds a blank layer (in every frame) and makes it active. Returns its index. Layer 0 is the bottom.")]
    public Task<string> AddLayer(
        [Description("Layer name. Default: Layer N.")] string? name = null,
        [Description("Index of the layer that will sit directly below the new one; -1 adds it at the bottom. Default: the active layer.")] int? below = null) =>
        session.RunAsync(e =>
        {
            int count = e.Document.Layers.Count;
            int under = below is -1 ? -1 : Layer(e, below, "below");
            string? layerName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            CheckBudgetWith(e.Document, e.Document.Frames.Count, count + 1, e.Document.Frames.Count);
            int index = 0;
            e.EditDocument("Add layer", doc => index = doc.AddLayer(under, layerName));
            e.ActiveLayer = index;
            return $"Added {LayerLabel(e, index)}. The sprite has {count + 1} layers.";
        });

    [McpServerTool(Name = "duplicate_layer")]
    [Description("Copies a layer (all frames) directly above itself and makes the copy active.")]
    public Task<string> DuplicateLayer(
        [Description("Layer index. Default: the active layer.")] int? layer = null) =>
        session.RunAsync(e =>
        {
            int l = Layer(e, layer);
            CheckBudgetWith(e.Document, e.Document.Frames.Count, e.Document.Layers.Count + 1, e.Document.Frames.Count);
            int index = 0;
            e.EditDocument("Duplicate layer", doc => index = doc.DuplicateLayer(l));
            e.ActiveLayer = index;
            return $"Duplicated layer {l} as {LayerLabel(e, index)}.";
        });

    [McpServerTool(Name = "delete_layer", Destructive = true)]
    [Description("Deletes a layer from every frame. The last remaining layer cannot be deleted.")]
    public Task<string> DeleteLayer(
        [Description("Layer index. Default: the active layer.")] int? layer = null) =>
        session.RunAsync(e =>
        {
            int l = Layer(e, layer);
            if (e.Document.Layers.Count <= 1) throw new McpException("A sprite needs at least one layer; layer 0 cannot be deleted.");
            string label = LayerLabel(e, l);
            e.EditDocument("Delete layer", doc => doc.DeleteLayer(l));
            return $"Deleted {label}. The sprite has {e.Document.Layers.Count} layer(s).";
        });

    [McpServerTool(Name = "move_layer")]
    [Description("Moves a layer to a new position in the stack (0 is the bottom).")]
    public Task<string> MoveLayer(
        [Description("Current index of the layer.")] int from,
        [Description("New index of the layer.")] int to) =>
        session.RunAsync(e =>
        {
            int count = e.Document.Layers.Count;
            CheckIndex(from, count, "from");
            CheckIndex(to, count, "to");
            if (from == to) return $"Layer {from} is already at {to}.";
            e.EditDocument("Move layer", doc => doc.MoveLayer(from, to));
            e.ActiveLayer = to;
            return $"Moved layer {from} to {to}: {LayerLabel(e, to)}.";
        });

    [McpServerTool(Name = "merge_down", Destructive = true)]
    [Description("Blends a layer onto the layer below it (in every frame) and removes it.")]
    public Task<string> MergeDown(
        [Description("Layer index, 1 or more. Default: the active layer.")] int? layer = null) =>
        session.RunAsync(e =>
        {
            int l = Layer(e, layer);
            if (l == 0) throw new McpException("Layer 0 is the bottom layer; there is no layer below to merge into.");
            if (e.Document.Layers[l].IsReference || e.Document.Layers[l - 1].IsReference)
                throw new McpException("Reference layers cannot be merged; delete the reference layer instead.");
            string label = LayerLabel(e, l);
            e.EditDocument("Merge down", doc => doc.MergeDown(l));
            e.ActiveLayer = l - 1;
            return $"Merged {label} into {LayerLabel(e, l - 1)}.";
        });

    [McpServerTool(Name = "set_layer")]
    [Description("Changes a layer's name, visibility, opacity, lock, blend mode and/or group. Omitted values are left unchanged. " +
                 "Blend modes: normal, add or screen (glows, light), multiply (shadows); over transparent pixels every mode looks normal. " +
                 "A group (any name; empty leaves the group) lets layers be hidden or faded together; groups are created and removed as needed. " +
                 "Locked layers refuse drawing tools.")]
    public Task<string> SetLayer(
        [Description("Layer index. Default: the active layer.")] int? layer = null,
        [Description("New name.")] string? name = null,
        [Description("Show (true) or hide (false) the layer.")] bool? visible = null,
        [Description("Opacity from 0.0 (invisible) to 1.0 (opaque).")] double? opacity = null,
        [Description("Lock (true) or unlock (false) the layer.")] bool? locked = null,
        [Description("normal, add, screen or multiply.")] string? blend = null,
        [Description("Group name; an empty string removes the layer from its group.")] string? group = null,
        [Description("Opacity of the layer's group, 0.0 to 1.0.")] double? group_opacity = null,
        [Description("Show or hide the layer's whole group.")] bool? group_visible = null)
    {
        if (opacity is < 0 or > 1) throw new McpException($"opacity must be 0.0 to 1.0 (got {opacity}).");
        if (group_opacity is < 0 or > 1) throw new McpException($"group_opacity must be 0.0 to 1.0 (got {group_opacity}).");
        if (name != null && string.IsNullOrWhiteSpace(name)) throw new McpException("name cannot be empty.");
        if (name == null && visible == null && opacity == null && locked == null && blend == null && group == null &&
            group_opacity == null && group_visible == null)
            throw new McpException("Pass at least one of name, visible, opacity, locked, blend, group, group_opacity or group_visible.");
        BlendMode? mode = blend == null ? null : ParseEnum(blend, "blend", BlendMode.Normal);

        return session.RunAsync(e =>
        {
            int l = Layer(e, layer);
            string? groupName = group == null ? e.Document.Layers[l].Group : group.Trim().Length == 0 ? null : group.Trim();
            if ((group_opacity != null || group_visible != null) && groupName == null)
                throw new McpException($"{LayerLabel(e, l)} is not in a group; pass group to put it in one.");
            e.EditMeta("Layer properties", doc =>
            {
                var target = doc.Layers[l];
                if (name != null) target.Name = name.Trim();
                if (visible is { } v) target.Visible = v;
                if (opacity is { } o) target.Opacity = o;
                if (locked is { } k) target.Locked = k;
                if (mode is { } m) target.Blend = m;
                if (group != null) target.Group = groupName;
                doc.NormalizeGroups();
                if (doc.FindGroup(groupName) is { } g)
                {
                    if (group_opacity is { } go) g.Opacity = go;
                    if (group_visible is { } gv) g.Visible = gv;
                }
            });
            var result = e.Document.Layers[l];
            var resultGroup = e.Document.FindGroup(result.Group);
            return $"Layer {l}: name '{result.Name}', visible {result.Visible}, opacity {result.Opacity:0.##}, locked {result.Locked}, " +
                   $"blend {result.Blend.ToString().ToLowerInvariant()}" +
                   (resultGroup == null ? ", no group." : $", group '{resultGroup.Name}' (visible {resultGroup.Visible}, opacity {resultGroup.Opacity:0.##}).");
        });
    }

    [McpServerTool(Name = "add_reference_image")]
    [Description("Adds an image file as a reference layer to trace over: scaled to fit the canvas (nearest-neighbour), centred, on top, " +
                 "locked, at 50% opacity, one cel shared by every frame. Reference layers show in the editor but are left out of " +
                 "exports, view_frame, view_animation and get_pixels. Delete it with delete_layer when done.")]
    public async Task<string> AddReferenceImage(
        [Description("Absolute path of a PNG, BMP, GIF or WebP image.")] string path,
        [Description("Layer name. Default: the file name.")] string? name = null)
    {
        CheckAbsolute(path);
        if (!File.Exists(path)) throw new McpException($"File not found: {path}");
        PixelBuffer image;
        try
        {
            image = await Task.Run(() => ImageImporter.LoadPixels(path));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new McpException($"Could not load {path}: {ex.Message}", ex);
        }
        string layerName = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name.Trim();
        return await session.RunAsync(e =>
        {
            CheckBudgetWith(e.Document, 1, e.Document.Layers.Count + 1, e.Document.Frames.Count);
            int index = 0;
            e.EditDocument("Add reference image", doc => index = doc.AddReferenceLayer(image, layerName));
            return $"Added reference {LayerLabel(e, index)} from a {image.Width}x{image.Height} image. It is locked and not exported.";
        });
    }
}
