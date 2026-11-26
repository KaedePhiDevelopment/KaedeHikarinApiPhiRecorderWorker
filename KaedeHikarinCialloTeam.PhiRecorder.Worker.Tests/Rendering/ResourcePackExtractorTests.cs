using System.IO.Compression;
using KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;

namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Tests.Rendering;

public sealed class ResourcePackExtractorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "respack-tests",
        Guid.NewGuid().ToString("N"));

    public ResourcePackExtractorTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Extract_NormalPack_WritesFiles()
    {
        var zip = CreateZip(("info.yml", "name: x"), ("click.png", "png"));
        var target = Path.Combine(_root, "out");

        ResourcePackExtractor.Extract(zip, target);

        Assert.True(File.Exists(Path.Combine(target, "info.yml")));
        Assert.True(File.Exists(Path.Combine(target, "click.png")));
    }

    [Fact]
    public void Extract_PathTraversalEntry_IsRejected()
    {
        var zip = CreateZip(("../escaped.txt", "boom"));
        var target = Path.Combine(_root, "out");

        Assert.Throws<InvalidDataException>(() => ResourcePackExtractor.Extract(zip, target));

        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
    }

    [Fact]
    public void Extract_AbsolutePathEntry_IsRejected()
    {
        var absolute = Path.Combine(_root, "absolute.txt");
        var zip = CreateZip((absolute, "boom"));
        var target = Path.Combine(_root, "out");

        Assert.Throws<InvalidDataException>(() => ResourcePackExtractor.Extract(zip, target));
    }

    [Fact]
    public void Extract_TooManyEntries_IsRejected()
    {
        var entries = Enumerable
            .Range(0, ResourcePackExtractor.MaxEntries + 1)
            .Select(i => ($"f{i}.txt", "x"))
            .ToArray();
        var zip = CreateZip(entries);

        Assert.Throws<InvalidDataException>(
            () => ResourcePackExtractor.Extract(zip, Path.Combine(_root, "out")));
    }

    [Fact]
    public void FindRoot_InfoAtTop_ReturnsTop()
    {
        var target = Path.Combine(_root, "out");
        ResourcePackExtractor.Extract(CreateZip(("info.yml", "a")), target);

        Assert.Equal(target, ResourcePackExtractor.FindRoot(target));
    }

    [Fact]
    public void FindRoot_InfoInSubfolder_ReturnsSubfolder()
    {
        var target = Path.Combine(_root, "out");
        ResourcePackExtractor.Extract(CreateZip(("mypack/info.yml", "a"), ("mypack/click.png", "b")), target);

        Assert.Equal(Path.Combine(target, "mypack"), ResourcePackExtractor.FindRoot(target));
    }

    [Fact]
    public void FindRoot_NoInfo_Throws()
    {
        var target = Path.Combine(_root, "out");
        ResourcePackExtractor.Extract(CreateZip(("readme.txt", "a")), target);

        Assert.Throws<InvalidDataException>(() => ResourcePackExtractor.FindRoot(target));
    }

    private string CreateZip(params (string Name, string Content)[] entries)
    {
        var path = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }

        return path;
    }
}
