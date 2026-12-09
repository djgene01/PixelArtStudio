using System.Text;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using PixelArtStudio.Core.Model;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

/// <summary>The stack rig MCP tools: setting and reading the rig, its animations, the pose preview and rigged export.</summary>
public class McpRigToolsTests : IDisposable
{
    private const uint Body = 0xFF3050C0, Arm = 0xFFC04040;

    /// <summary>Two bones: body (layer 0) is the root, arm (layer 1) hangs off it. Animation "wave" turns the arm.</summary>
    private const string Rig =
        """{"bones":[{"name":"body","pivot":[4,0,4],"layers":[0]},{"name":"arm","parent":"body","pivot":[5,1,3],"layers":[1]}],"animations":[{"name":"wave","loop":true,"keys":[{"t":0,"bone":"arm","r":[0,0,0]},{"t":1000,"bone":"arm","r":[0,0,90],"d":[0,1,0]}]}]}""";

    private readonly string _dir = Directory.CreateTempSubdirectory("pas-rigtools-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static void Fill(PixelBuffer cel, int x, int y, int width, int height, uint color)
    {
        for (int j = y; j < y + height; j++)
        for (int i = x; i < x + width; i++)
            cel.Set(i, j, color);
    }

    /// <summary>An 8x8 sprite with three frames (slices): a 4x4 body on layer 0 and one arm pixel on layer 1.</summary>
    private static FakeStudio Studio()
    {
        var studio = new FakeStudio(8, 8);
        var doc = studio.Document;
        doc.AddFrame(0);
        doc.AddFrame(1);
        doc.AddLayer(0, "Arm");
        for (int f = 0; f < 3; f++) Fill(doc.GetCel(f, 0), 2, 2, 4, 4, Body);
        for (int f = 1; f < 3; f++) doc.GetCel(f, 1).Set(6, 3, Arm);
        return studio;
    }

    /// <summary>The PNG width and height from its IHDR chunk.</summary>
    private static (int Width, int Height) PngSize(ImageContentBlock image)
    {
        // Data may hold the PNG bytes or their base64 text, depending on the SDK; accept both.
        byte[] raw = image.Data.ToArray();
        byte[] png = raw[0] == 0x89 ? raw : Convert.FromBase64String(Encoding.ASCII.GetString(raw));
        Assert.Equal(0x89, png[0]);
        int Read(int at) => png[at] << 24 | png[at + 1] << 16 | png[at + 2] << 8 | png[at + 3];
        return (Read(16), Read(20));
    }

    private static byte[] ReadJsonChunk(string path)
    {
        byte[] glb = File.ReadAllBytes(path);
        return glb.AsSpan(20, (int)BitConverter.ToUInt32(glb, 12)).ToArray();
    }

    // ---- set / get / remove the rig ----

    [Fact]
    public async Task SetStackRig_IsOneUndoStep()
    {
        var studio = Studio();
        string text = await new RigTools(studio).SetStackRig(Rig);

        Assert.Equal(2, studio.Document.StackRig!.Bones.Count);
        Assert.Contains("- body pivot [4, 0, 4] draws layer 0 (", text);
        Assert.Contains("  - arm", text);
        Assert.Equal(1, studio.History.Count);

        studio.Undo();
        Assert.Null(studio.Document.StackRig);
    }

    [Fact]
    public async Task SetStackRig_RefusesBadRigs_AndLeavesTheDocumentAlone()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        const string unknownParent = """{"bones":[{"name":"a","parent":"zzz","pivot":[1,0,1],"layers":[0]}]}""";
        const string duplicateLayer = """{"bones":[{"name":"a","pivot":[1,0,1],"layers":[0]},{"name":"b","pivot":[2,0,2],"layers":[0]}]}""";

        await Assert.ThrowsAsync<McpException>(() => tools.SetStackRig("{not json"));
        await Assert.ThrowsAsync<McpException>(() => tools.SetStackRig(unknownParent));
        await Assert.ThrowsAsync<McpException>(() => tools.SetStackRig(duplicateLayer));
        await Assert.ThrowsAsync<McpException>(() => tools.SetStackRig("""{"bones":[{"name":"a","pivot":[1,0]}]}"""));

        Assert.Null(studio.Document.StackRig);
        Assert.Equal(0, studio.History.Count);
    }

    [Fact]
    public async Task GetStackRig_RoundTripsThroughSetStackRig()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        await tools.SetStackRig(Rig);

        string first = await tools.GetStackRig();
        await tools.SetStackRig(first);
        string second = await tools.GetStackRig();

        Assert.Equal(first, second);
        Assert.Contains("\"wave\"", first);
    }

    [Fact]
    public async Task GetStackRig_SaysWhenThereIsNoRig()
    {
        Assert.Contains("no stack rig", await new RigTools(Studio()).GetStackRig());
    }

    [Fact]
    public async Task SetStackRig_WithoutAnimations_KeepsThemMinusMissingBones()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        await tools.SetStackRig(Rig);

        // Drop the arm bone: the wave keys for it go, the animation stays.
        await tools.SetStackRig("""{"bones":[{"name":"body","pivot":[4,0,4],"layers":[0]}]}""");

        Assert.Single(studio.Document.StackRig!.Animations);
        Assert.Empty(studio.Document.StackRig!.Animations[0].Keys);
    }

    // ---- animations ----

    [Fact]
    public async Task SetStackAnimation_AddsThenReplaces_AndRemoveStackAnimationDropsOne()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        await tools.SetStackRig(Rig);

        await tools.SetStackAnimation("bounce", """[{"t":0,"bone":"arm"},{"t":500,"bone":"arm","r":[0,0,30]}]""");
        Assert.Equal(2, studio.Document.StackRig!.Animations.Count);

        await tools.SetStackAnimation("bounce", """[{"t":0,"bone":"body","d":[0,1,0]}]""", loop: false);
        Assert.Equal(2, studio.Document.StackRig!.Animations.Count);
        var bounce = studio.Document.StackRig!.Animations.Single(a => a.Name == "bounce");
        Assert.Single(bounce.Keys);
        Assert.False(bounce.Loop);

        await tools.RemoveStackAnimation("bounce");
        Assert.Equal(new[] { "wave" }, studio.Document.StackRig!.Animations.Select(a => a.Name));

        await tools.RemoveStackRig();
        Assert.Null(studio.Document.StackRig);
    }

    [Fact]
    public async Task SetStackAnimation_NeedsARigAndValidKeys()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        await Assert.ThrowsAsync<McpException>(() => tools.SetStackAnimation("wave", """[{"t":0,"bone":"arm"}]"""));

        await tools.SetStackRig(Rig);
        await Assert.ThrowsAsync<McpException>(() => tools.SetStackAnimation("wave", """[{"t":0,"bone":"nope"}]"""));
        await Assert.ThrowsAsync<McpException>(() => tools.SetStackAnimation("wave", "not json"));
        Assert.Single(studio.Document.StackRig!.Animations);
    }

    // ---- preview ----

    [Fact]
    public async Task ViewStackPose_ComposesOneImageForTheTimes()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        await tools.SetStackRig(Rig);

        var rest = (await tools.ViewStackPose()).ToList();
        var restImage = Assert.IsType<ImageContentBlock>(rest[1]);
        var (restWidth, restHeight) = PngSize(restImage);
        Assert.Equal(restWidth, restHeight);
        Assert.Contains("rest pose", Assert.IsType<TextContentBlock>(rest[0]).Text);

        var two = (await tools.ViewStackPose(animation: "wave", times_ms: new[] { 0, 500 })).ToList();
        var (width, height) = PngSize(Assert.IsType<ImageContentBlock>(two[1]));
        Assert.Equal(2 * height, width);   // two poses side by side, square each
        Assert.Contains("500 ms", Assert.IsType<TextContentBlock>(two[0]).Text);

        var plain = (await tools.ViewStackPose(animation: "wave", times_ms: new[] { 250 }, show_pivots: false)).ToList();
        Assert.Equal("image/png", Assert.IsType<ImageContentBlock>(plain[1]).MimeType);
    }

    [Fact]
    public async Task ViewStackPose_ErrorsAreToolErrors()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        await Assert.ThrowsAsync<McpException>(() => tools.ViewStackPose());   // no rig yet

        await tools.SetStackRig(Rig);
        await Assert.ThrowsAsync<McpException>(() => tools.ViewStackPose(animation: "missing"));
        await Assert.ThrowsAsync<McpException>(() => tools.ViewStackPose(times_ms: Enumerable.Range(0, 13).ToArray()));
        await Assert.ThrowsAsync<McpException>(() => tools.ViewStackPose(pitch: 5));
    }

    [Fact]
    public async Task ViewStackPose_DefaultsToSixTimesAcrossTheAnimation()
    {
        var studio = Studio();
        var tools = new RigTools(studio);
        await tools.SetStackRig(Rig);

        var blocks = (await tools.ViewStackPose(animation: "wave")).ToList();
        string text = Assert.IsType<TextContentBlock>(blocks[0]).Text;
        Assert.Contains("0 ms, 167 ms, 333 ms, 500 ms, 667 ms, 833 ms", text);
    }

    // ---- export ----

    [Fact]
    public async Task ExportModel_WithARig_WritesAnimations()
    {
        var studio = Studio();
        await new RigTools(studio).SetStackRig(Rig);
        string path = Path.Combine(_dir, "rig.glb");

        string text = await new StackTools(studio).ExportModel(path);

        Assert.Contains("\"animations\"", Encoding.UTF8.GetString(ReadJsonChunk(path)));
        Assert.Contains("Rigged: bones body, arm; animations wave (1000 ms).", text);
    }

    [Fact]
    public async Task ExportModel_RiggedFalse_WritesAPlainModel()
    {
        var studio = Studio();
        await new RigTools(studio).SetStackRig(Rig);
        string path = Path.Combine(_dir, "plain.glb");

        string text = await new StackTools(studio).ExportModel(path, rigged: false);

        Assert.DoesNotContain("\"animations\"", Encoding.UTF8.GetString(ReadJsonChunk(path)));
        Assert.DoesNotContain("Rigged:", text);
    }

    [Fact]
    public async Task ExportModel_ExplicitRiggedWithPlanes_IsAToolError()
    {
        var studio = Studio();
        await new RigTools(studio).SetStackRig(Rig);
        string path = Path.Combine(_dir, "planes.glb");

        await Assert.ThrowsAsync<McpException>(() => new StackTools(studio).ExportModel(path, style: "planes", rigged: true));
        // Automatic with planes exports the plain planes.
        string text = await new StackTools(studio).ExportModel(path, style: "planes");
        Assert.DoesNotContain("Rigged:", text);
    }
}
