using KaedeHikarinCialloTeam.PhiRecorder.Worker.Interop;
using KaedeHikarinCialloTeam.PhiRecorder.Worker.Messaging;
using KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Tests.Rendering;

public sealed class TempDirectoryJanitorTests : IDisposable
{
    private readonly string _temp = Path.Combine(
        Path.GetTempPath(),
        "janitor-tests",
        Guid.NewGuid().ToString("N"));

    private readonly TempDirectoryJanitor _janitor;

    public TempDirectoryJanitorTests()
    {
        Directory.CreateDirectory(Path.Combine(_temp, "jobs"));
        _janitor = new TempDirectoryJanitor(
            Options.Create(new PhiRendererOptions { TempDirectory = _temp }),
            Options.Create(new RenderWorkerOptions()),
            NullLogger<TempDirectoryJanitor>.Instance);
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    [Fact]
    public void Sweep_ZeroAge_RemovesAllJobDirectoriesAndPcmFiles()
    {
        var job = MakeJobDirectory("a");
        var pcm = MakeFile(Path.Combine(_temp, "music1.f32le"));

        var removed = _janitor.Sweep(TimeSpan.Zero);

        Assert.Equal(2, removed);
        Assert.False(Directory.Exists(job));
        Assert.False(File.Exists(pcm));
    }

    [Fact]
    public void Sweep_YoungFilesAreKept_OldOnesRemoved()
    {
        var oldJob = MakeJobDirectory("old");
        var youngJob = MakeJobDirectory("young");
        var oldPcm = MakeFile(Path.Combine(_temp, "sfx-old.f32le"));
        var youngPcm = MakeFile(Path.Combine(_temp, "sfx-young.f32le"));
        Age(oldJob, TimeSpan.FromHours(3));
        File.SetLastWriteTimeUtc(oldPcm, DateTime.UtcNow - TimeSpan.FromHours(3));

        var removed = _janitor.Sweep(TimeSpan.FromHours(1));

        Assert.Equal(2, removed);
        Assert.False(Directory.Exists(oldJob));
        Assert.False(File.Exists(oldPcm));
        Assert.True(Directory.Exists(youngJob), "正在运行的任务目录不能被误删");
        Assert.True(File.Exists(youngPcm));
    }

    [Fact]
    public void Sweep_ActiveJobWithFreshFileInside_IsKept()
    {
        var job = MakeJobDirectory("active");
        // 目录本身很旧，但里面的输出文件刚刚写过：任务仍在渲染
        Directory.SetLastWriteTimeUtc(job, DateTime.UtcNow - TimeSpan.FromHours(3));
        File.SetLastWriteTimeUtc(Path.Combine(job, "output.mp4"), DateTime.UtcNow);

        var removed = _janitor.Sweep(TimeSpan.FromHours(1));

        Assert.Equal(0, removed);
        Assert.True(Directory.Exists(job));
    }

    [Fact]
    public void Sweep_DoesNotTouchUnrelatedFiles()
    {
        var other = MakeFile(Path.Combine(_temp, "keep.txt"));

        _janitor.Sweep(TimeSpan.Zero);

        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Sweep_MissingDirectory_DoesNotThrow()
    {
        Directory.Delete(_temp, recursive: true);
        Directory.CreateDirectory(_temp);

        Assert.Equal(0, _janitor.Sweep(TimeSpan.Zero));
    }

    private string MakeJobDirectory(string name)
    {
        var directory = Path.Combine(_temp, "jobs", name);
        Directory.CreateDirectory(Path.Combine(directory, "respack"));
        MakeFile(Path.Combine(directory, "output.mp4"));
        MakeFile(Path.Combine(directory, "chart.zip"));
        return directory;
    }

    private static string MakeFile(string path)
    {
        File.WriteAllText(path, "x");
        return path;
    }

    private static void Age(string jobDirectory, TimeSpan age)
    {
        var time = DateTime.UtcNow - age;
        foreach (var file in Directory.EnumerateFiles(jobDirectory, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, time);
        foreach (var directory in Directory.EnumerateDirectories(jobDirectory, "*", SearchOption.AllDirectories))
            Directory.SetLastWriteTimeUtc(directory, time);
        Directory.SetLastWriteTimeUtc(jobDirectory, time);
    }
}
