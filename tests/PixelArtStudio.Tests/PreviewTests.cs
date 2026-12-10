using System.Text;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using PixelArtStudio.Core.Drawing;
using PixelArtStudio.Core.IO;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

/// <summary>The preview size cap, the save_to file and the checkerboard background, checked through the view tools.</summary>
public class PreviewTests : IDisposable
{
    /// <summary>The cap the server uses for a preview sent to the client (ToolHelpers.MaxPreviewBytes).</summary>
    private const int ByteCap = 700 * 1024;

    private readonly string _dir = Directory.CreateTempSubdirectory("pas-preview-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>The PNG width and height from its IHDR chunk.</summary>
    private static (int Width, int Height) PngSize(byte[] png)
    {
        Assert.Equal(0x89, png[0]);
        int Read(int at) => png[at] << 24 | png[at + 1] << 16 | png[at + 2] << 8 | png[at + 3];
        return (Read(16), Read(20));
    }

    /// <summary>The PNG bytes an image block carries (the SDK may hold them base64-encoded).</summary>
    private static byte[] PngBytes(ImageContentBlock image)
    {
        byte[] raw = image.Data.ToArray();
        return raw[0] == 0x89 ? raw : Convert.FromBase64String(Encoding.ASCII.GetString(raw));
    }

    private static string Text(IEnumerable<ContentBlock> blocks) => Assert.IsType<TextContentBlock>(blocks.First()).Text;

    private static ImageContentBlock Image(IEnumerable<ContentBlock> blocks) => Assert.IsType<ImageContentBlock>(blocks.ElementAt(1));

    /// <summary>A 1024x1024 sprite of pseudo-random opaque pixels: its PNG is over the byte cap at full size.</summary>
    private static FakeStudio NoisySprite()
    {
        var studio = new FakeStudio(1024, 1024);
        var cel = studio.Document.GetCel(0, 0);
        var random = new Random(7);
        for (int y = 0; y < 1024; y++)
        for (int x = 0; x < 1024; x++)
            cel.Set(x, y, 0xFF000000u | (uint)random.Next(0x1000000));
        return studio;
    }

    [Fact]
    public async Task ViewFrame_OverTheSideCapIsShrunkAndSaysSo()
    {
        var studio = new FakeStudio(128, 128);
        studio.Document.GetCel(0, 0).Set(3, 3, 0xFF101010);

        var blocks = (await new ViewTools(studio).ViewFrame(scale: 16)).ToList();

        var (width, height) = PngSize(PngBytes(Image(blocks)));
        Assert.Equal((1024, 1024), (width, height));                    // 2048 px asked, 1/2 sent
        Assert.Contains("sent shrunk to 1/2 (1024x1024)", Text(blocks));
    }

    [Fact]
    public async Task ViewFrame_OverTheByteCapIsShrunkUnderIt()
    {
        var blocks = (await new ViewTools(NoisySprite()).ViewFrame(scale: 1)).ToList();

        var sent = PngBytes(Image(blocks));
        Assert.True(sent.Length <= ByteCap, $"sent {sent.Length} bytes, cap {ByteCap}");
        Assert.Contains("shrunk", Text(blocks));
    }

    [Fact]
    public async Task ViewFrame_SmallPreviewIsSentAtFullSize()
    {
        var studio = new FakeStudio(8, 8);
        studio.Document.GetCel(0, 0).Set(3, 3, 0xFF101010);

        var blocks = (await new ViewTools(studio).ViewFrame(scale: 8)).ToList();

        Assert.Equal("image/png", Image(blocks).MimeType);
        Assert.Equal((64, 64), PngSize(PngBytes(Image(blocks))));
        Assert.Contains("64x64 px, sent at full size", Text(blocks));
    }

    [Fact]
    public async Task ViewFrame_SaveToWritesTheFullPreviewIntoANewFolder()
    {
        var studio = new FakeStudio(128, 128);
        string path = Path.Combine(_dir, "new", "nested", "preview.png");

        var blocks = (await new ViewTools(studio).ViewFrame(scale: 16, save_to: path)).ToList();

        Assert.Equal((2048, 2048), PngSize(File.ReadAllBytes(path)));   // the file keeps the full size
        Assert.Equal((1024, 1024), PngSize(PngBytes(Image(blocks))));   // the client gets the shrunk one
        Assert.Contains($"full preview saved to {path}", Text(blocks));
    }

    [Fact]
    public async Task ViewFrame_RefusesASaveToThatIsNotAnAbsolutePng()
    {
        var studio = new FakeStudio(8, 8);

        await Assert.ThrowsAsync<McpException>(() => new ViewTools(studio).ViewFrame(save_to: "relative.png"));
        await Assert.ThrowsAsync<McpException>(() => new ViewTools(studio).ViewFrame(save_to: Path.Combine(_dir, "preview.gif")));
    }

    [Fact]
    public async Task ViewFrame_DefaultBackgroundIsOpaqueAndTransparentKeepsAlpha()
    {
        var studio = new FakeStudio(8, 8);                               // every pixel transparent

        var checker = (await new ViewTools(studio).ViewFrame(scale: 1)).ToList();
        var kept = (await new ViewTools(studio).ViewFrame(scale: 1, background: "transparent")).ToList();

        var checkerPixels = ImageImporter.LoadPixels(new MemoryStream(PngBytes(Image(checker))));
        var keptPixels = ImageImporter.LoadPixels(new MemoryStream(PngBytes(Image(kept))));
        Assert.Equal(0xFFu, checkerPixels.Get(0, 0) >> 24);             // the checkerboard is drawn behind
        Assert.Equal(0u, keptPixels.Get(0, 0) >> 24);                   // transparent keeps the alpha
    }

    [Fact]
    public async Task ViewStack_ReturnsTextAndAnImageBlock()
    {
        var studio = new FakeStudio(8, 8);
        studio.Document.GetCel(0, 0).Set(3, 3, 0xFFFF0000);

        var blocks = (await new StackTools(studio).ViewStack(angles: 2)).ToList();

        Assert.Equal(2, blocks.Count);
        Assert.Equal("image/png", Image(blocks).MimeType);
    }
}
