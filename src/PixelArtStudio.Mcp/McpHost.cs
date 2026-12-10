using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Mcp;

/// <summary>Hosts the MCP server (Streamable HTTP) on the loopback interface.</summary>
public static class McpHost
{
    public const int DefaultPort = 47821;
    public const string Path = "/mcp";

    public const string Instructions = """
        You are controlling Pixel Art Studio, a pixel art and sprite animation editor the user has open.
        Your edits appear live in their window and each tool call is one step on their undo stack.
        - Coordinates are 0-based pixels with the origin at the top-left.
        - Frame and layer indices are 0-based. Layer 0 is the bottom layer.
        - Colours are #RRGGBB, #RRGGBBAA or "transparent".
        - frame and layer arguments default to the active frame and layer.
        - Several sprites can be open at once, each in its own tab with its own undo history. Tools act on the active
          one. list_documents shows them, switch_document makes another one active, and new_sprite or open_file open
          a new tab (new_tab=false replaces the active sprite instead). close_document closes one; copy_from_document
          copies cels from another open sprite into the active one, as one undo step. get_state names the active sprite.
        Recommended loop: get_state, then draw (draw or paint_rows), then check the result with view_frame
        or view_animation, then save (.pxs project) and/or export (PNG, GIF, sprite sheet...).
        For animations, build one frame, then add_frame with duplicate_of and adjust it (shift_cel, draw).
        To repeat a run of frames (a walk cycle, a loop), use copy_frames with times: one undo step for all copies.
        Use set_active to show the user the frame you are working on.
        Canvases go up to 4096x4096. On big canvases, draw in parts and check detail with view_frame's x, y, width
        and height region; the whole frame is shrunk to fit 2048 px.
        Colour cycling (palette-swap animation): paint with exact palette colours from a contiguous range of palette
        slots (get_state lists them), then add_color_cycle over that range. Check it with view_frame cycle_time_ms
        and export with bake_cycles. Each colour must appear once in a cycle's range (tool results list warnings).
        To paint a cycle's slots in order (auras, waterfalls, ripples), use gradient_fill with cycle: linear,
        radial (repeat for rings) or distance (inward from a shape's edge). ping_pong and offset vary the motion;
        export reports the loop length and image count, so retime cycles whose loops do not line up.
        To start from a picture instead of drawing from memory, use pixelate_image (shrinks it, optional background
        removal, limits it to a palette), then refine with draw and check with view_frame.
        Built-ins instead of hand-written code: draw_text (pixel fonts with outline and shadow), gradient_fill
        (dithered, palette-only), outline and drop_shadow, draw ops with dither 25/50/75.
        Animation: add_frame linked=true or link_cels for layers that do not change (one shared cel), set_tag for
        named ranges (export tag or split_by_tags), tween_layer to move a layer over frames.
        Layers: set_layer locked/blend (add, screen, multiply)/group; locked layers refuse edits until unlocked.
        add_reference_image adds a locked tracing layer that is never exported. export format ico writes icons.
        3D models (sprite stacking, for three.js): draw horizontal slices seen from above, bottom to top, one per
        frame (frame 0 is the floor; canvas bottom is the front) or one per layer. Keep the object centred and each
        feature at least 2 px wide, start a slice with add_frame duplicate_of the one below and adjust it, check with
        view_stack from several angles, then export_model writes a .glb (write_viewer adds a preview web page).
        add_color_cycle layers:[n] limits a cycle to some layers, so the same colours elsewhere stay still (and two
        cycles on different layers may share colours). interpolation dither glides between steps using palette
        colours only; blend fades but adds colours outside the palette.
        view_frame overlay=slots (or slot_hues, optionally cycle:n) marks which pixels each cycle slot moves and
        counts them; swatch_strip adds the rotated cycle colours below the image.
        flow_fill paints a cycle's slots along guide strokes (bands follow bends, like water down a fall);
        view_flow_field shows the guides and the flow direction before you fill.
        Wind sway: set_wind_rig with bones (point lists from base to tip) on one layer, view_wind_pose to preview a
        time, bake_wind to write the looping frames (time 0 is the rest pose, so a rig can be retuned and baked again), remove_wind_rig to drop a rig.
        Stack rigs (rigged 3D models): with a sprite stacked as slices, draw each moving part on its own layer across the frames,
        then set_stack_rig with bones whose pivots sit at the joints (pivot is [canvas x, height in slices, canvas y]) and the layers
        each bone draws. Add poses with set_stack_animation (keys: t in ms, r rotation in degrees, d offset in voxels), and check
        them with view_stack_pose, whose pivot markers show where the joints land. export_model then writes the animated .glb
        (rigged=false for a plain model). get_stack_rig returns the rig as JSON to edit and set again; remove_stack_animation and remove_stack_rig drop parts of it.
        Scene recipe (a looping waterfall): 1) new_sprite, then 4 layers: background, rocks, water, foliage.
        2) set_palette with the scene colours plus 5 water slots (dark to light) and 3 spray slots, each colour used
        once. 3) add_color_cycle over the water slots with layers:[water] and interpolation:dither. 4) flow_fill on
        the water layer with that cycle and strokes drawn down the fall (upstream first; speeds for a faster drop).
        5) view_frame overlay=slots to check the bands follow the flow. 6) a ping_pong spray cycle over the 3 spray
        slots, painted at the foot with gradient_fill radial repeat or flow_fill with strokes radiating out and
        jitter. 7) set_wind_rig with bones along the fronds of the foliage layer, then bake_wind, with a period_ms
        that divides the cycle loop. 8) export format gif with bake_cycles; it reports the loop and image count.
        """;

    /// <summary>Starts the server. Pass port 0 to pick a free port; the bound address is in <c>app.Urls</c>.</summary>
    public static async Task<WebApplication> StartAsync(IStudioSession session, int port, CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        builder.Services.AddSingleton(session);
        builder.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "pixel-art-studio", Title = "Pixel Art Studio", Version = "1.0.0" };
                o.ServerInstructions = Instructions;
            })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<DocumentTools>()
            .WithTools<DrawingTools>()
            .WithTools<ViewTools>()
            .WithTools<FrameTools>()
            .WithTools<LayerTools>()
            .WithTools<CanvasTools>()
            .WithTools<ArtTools>()
            .WithTools<AnimationTools>()
            .WithTools<StackTools>()
            .WithTools<RigTools>();

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            // Browsers always send Origin; refusing foreign origins blocks web pages and DNS rebinding.
            string origin = context.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !IsLocalOrigin(origin))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        });
        app.MapMcp(Path);

        try
        {
            await app.StartAsync(cancellationToken);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
        return app;
    }

    private static bool IsLocalOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Host is "localhost" or "127.0.0.1" or "[::1]";
}
