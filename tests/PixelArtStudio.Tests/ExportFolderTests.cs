using ModelContextProtocol;
using PixelArtStudio.Mcp.Tools;

namespace PixelArtStudio.Tests;

/// <summary>Output paths whose folders do not exist yet are created, and a folder that cannot be created is named in the error.</summary>
public class ExportFolderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pas-folders-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Save_CreatesMissingFolders()
    {
        string path = Path.Combine(_dir, "a", "b", "sprite.pxs");

        await new DocumentTools(new FakeStudio(8, 8)).Save(path);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Export_CreatesMissingFoldersForPng()
    {
        string path = Path.Combine(_dir, "a", "b", "out.png");

        await new DocumentTools(new FakeStudio(8, 8)).Export(path, "png");

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Export_CreatesMissingFoldersForGif()
    {
        string path = Path.Combine(_dir, "c", "anim.gif");

        await new DocumentTools(new FakeStudio(8, 8)).Export(path, "gif");

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task ExportModel_CreatesMissingFoldersIncludingTheViewer()
    {
        string path = Path.Combine(_dir, "d", "e", "model.glb");
        var studio = new FakeStudio(8, 8);
        studio.Document.GetCel(0, 0).Set(3, 3, 0xFFFF0000);   // an empty sprite has nothing to build

        await new StackTools(studio).ExportModel(path, write_viewer: true);

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(Path.Combine(_dir, "d", "e", "model.viewer.html")));
    }

    [Fact]
    public async Task Export_NamesTheFolderWhenItCannotBeCreated()
    {
        // A file where the folder should be: the folder can never be created.
        string blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "not a folder");
        string path = Path.Combine(blocker, "sub", "out.png");

        var ex = await Assert.ThrowsAsync<McpException>(() => new DocumentTools(new FakeStudio(8, 8)).Export(path, "png"));

        Assert.Contains("Could not create the folder", ex.Message);
        Assert.Contains("blocker", ex.Message);
    }
}
