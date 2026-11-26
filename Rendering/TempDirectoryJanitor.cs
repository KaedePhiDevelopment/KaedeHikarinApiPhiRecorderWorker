using KaedeHikarinCialloTeam.PhiRecorder.Worker.Interop;
using KaedeHikarinCialloTeam.PhiRecorder.Worker.Messaging;
using Microsoft.Extensions.Options;

namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;

/// <summary>
/// 清理渲染临时目录里的残留。
/// 渲染子进程被强杀（取消、超时、容器重启）时，任务工作目录和原生库写在临时目录根下的
/// 音频 PCM 文件（sfx/music/ending*.f32le）不会自动删除，这里在启动时和定期扫描清掉超龄文件。
/// </summary>
public sealed class TempDirectoryJanitor : BackgroundService
{
    private readonly string _tempDirectory;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _minAge;
    private readonly ILogger<TempDirectoryJanitor> _logger;

    public TempDirectoryJanitor(
        IOptions<PhiRendererOptions> rendererOptions,
        IOptions<RenderWorkerOptions> workerOptions,
        ILogger<TempDirectoryJanitor> logger)
    {
        _tempDirectory = rendererOptions.Value.ResolveTempDirectory();
        _interval = workerOptions.Value.TempCleanupInterval;
        // 超龄阈值必须大于任务执行上限，否则会误删正在运行的任务的文件
        _minAge = workerOptions.Value.JobExecutionTimeout + TimeSpan.FromMinutes(10);
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 启动时一次性清理上一次进程遗留的内容：此刻没有任何任务在运行，不受年龄限制
        Sweep(TimeSpan.Zero);

        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                Sweep(_minAge);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// 删除最后修改时间早于 <paramref name="minAge"/> 的任务目录与原生库临时文件。
    /// </summary>
    /// <returns>删除的条目数量</returns>
    public int Sweep(TimeSpan minAge)
    {
        var removed = 0;
        if (!Directory.Exists(_tempDirectory))
            return removed;

        var cutoff = DateTime.UtcNow - minAge;
        try
        {
            var jobsDirectory = Path.Combine(_tempDirectory, "jobs");
            if (Directory.Exists(jobsDirectory))
            {
                foreach (var directory in Directory.EnumerateDirectories(jobsDirectory))
                {
                    if (LastWriteUtc(directory) <= cutoff && TryDelete(directory, isDirectory: true))
                        removed++;
                }
            }

            // 原生库的音频 PCM 临时文件直接放在根目录，前缀固定
            foreach (var file in Directory.EnumerateFiles(_tempDirectory, "*.f32le"))
            {
                if (File.GetLastWriteTimeUtc(file) <= cutoff && TryDelete(file, isDirectory: false))
                    removed++;
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "temp directory sweep failed: {Path}", _tempDirectory);
        }

        if (removed > 0)
            _logger.LogInformation("temp directory sweep removed {Count} leftovers", removed);
        return removed;
    }

    private static DateTime LastWriteUtc(string directory)
    {
        // 目录自身的修改时间只反映直接子项变化，取目录与其直接子项中最新的一个
        var latest = Directory.GetLastWriteTimeUtc(directory);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var time = Directory.Exists(entry)
                ? Directory.GetLastWriteTimeUtc(entry)
                : File.GetLastWriteTimeUtc(entry);
            if (time > latest)
                latest = time;
        }

        return latest;
    }

    private bool TryDelete(string path, bool isDirectory)
    {
        try
        {
            if (isDirectory)
                Directory.Delete(path, recursive: true);
            else
                File.Delete(path);
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "failed to delete temp leftover {Path}", path);
            return false;
        }
    }
}
