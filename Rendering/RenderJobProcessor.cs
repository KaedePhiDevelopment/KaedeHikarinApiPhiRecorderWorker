using KaedeHikarinCialloTeam.PhiRecorder.Worker.Interop;
using KaedeHikarinCialloTeam.PhiRecorder.Worker.Messaging;
using KaedeHikarinCialloTeam.PhiRecorder.Worker.Messaging.Contracts;
using Microsoft.Extensions.Options;

namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;

public sealed class RenderJobProcessor
{
    private readonly PhiRenderer _renderer;
    private readonly PhiRendererOptions _rendererOptions;
    private readonly RenderWorkerOptions _workerOptions;
    private readonly RenderEventPublisher _publisher;
    private readonly RenderJobState _jobState;
    private readonly ChartDownloader _chartDownloader;
    private readonly ResourcePackExtractor _resourcePackExtractor;
    private readonly AvatarDownloader _avatarDownloader;
    private readonly ResultUploader _resultUploader;
    private readonly ILogger<RenderJobProcessor> _logger;

    public RenderJobProcessor(
        PhiRenderer renderer,
        IOptions<PhiRendererOptions> rendererOptions,
        IOptions<RenderWorkerOptions> workerOptions,
        RenderEventPublisher publisher,
        RenderJobState jobState,
        ChartDownloader chartDownloader,
        ResourcePackExtractor resourcePackExtractor,
        AvatarDownloader avatarDownloader,
        ResultUploader resultUploader,
        ILogger<RenderJobProcessor> logger)
    {
        _renderer = renderer;
        _rendererOptions = rendererOptions.Value;
        _workerOptions = workerOptions.Value;
        _publisher = publisher;
        _jobState = jobState;
        _chartDownloader = chartDownloader;
        _resourcePackExtractor = resourcePackExtractor;
        _avatarDownloader = avatarDownloader;
        _resultUploader = resultUploader;
        _logger = logger;
    }

    public async Task ProcessAsync(RenderTaskMessage task, CancellationToken stoppingToken)
    {
        using var timeoutCts = new CancellationTokenSource(_workerOptions.JobExecutionTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeoutCts.Token);
        _jobState.BeginJob(task.JobId, linkedCts);

        string? workDirectory = null;
        try
        {
            await PublishFinalAsync(RenderEventMessage.Started(task.JobId), stoppingToken);

            workDirectory = Path.Combine(
                _rendererOptions.ResolveTempDirectory(),
                "jobs",
                task.JobId.ToString("N"));
            Directory.CreateDirectory(workDirectory);
            var chartPath = await _chartDownloader.DownloadAsync(
                task.ChartPresignedUrl,
                workDirectory,
                linkedCts.Token);
            var config = task.Config.ToPhiRenderConfig();
            // 容器格式由原生库根据 Hires 决定，文件后缀、对象键和 Content-Type 都要跟随
            var outputFormat = RenderOutputFormat.For(config.Hires);
            var outputPath = Path.Combine(workDirectory, "output" + outputFormat.Extension);
            var outputObjectKey = outputFormat.ApplyExtension(task.OutputObjectKey);
            // 本地路径只能由 Worker 自己决定：丢弃消息里的任何值，仅在有预签名URL时指向解压目录
            config.ResourcePackPath = null;
            // 头像同样是本地路径，Worker 不接受消息里的值；有预签名URL时下载后指向本地文件，否则留空使用缺省
            config.PlayerAvatar = await _avatarDownloader.TryDownloadAsync(
                task.PlayerAvatarPresignedUrl,
                workDirectory,
                linkedCts.Token);
            if (!string.IsNullOrWhiteSpace(task.ResourcePackPresignedUrl))
            {
                config.ResourcePackPath = await _resourcePackExtractor.DownloadAndExtractAsync(
                    task.ResourcePackPresignedUrl,
                    workDirectory,
                    linkedCts.Token);
            }
            config.Validate();

            using var job = _renderer.SubmitRender(
                new PhiRenderRequest
                {
                    ChartPath = chartPath,
                    OutputPath = outputPath,
                    Config = config,
                },
                linkedCts.Token);

            var lastProgressPublish = DateTime.MinValue;
            PhiJobEventData? terminalEvent = null;
            await foreach (var evt in job.Events.ReadAllAsync(stoppingToken))
            {
                if (!evt.IsTerminal)
                {
                    var now = DateTime.UtcNow;
                    if (now - lastProgressPublish >= _workerOptions.ProgressPublishInterval)
                    {
                        lastProgressPublish = now;
                        var progressSnapshot = job.Snapshot;
                        await PublishProgressSafeAsync(
                            RenderEventMessage.ProgressUpdate(
                                task.JobId,
                                progressSnapshot.Progress,
                                progressSnapshot.Fps,
                                progressSnapshot.Frame,
                                progressSnapshot.TotalFrames),
                            stoppingToken);
                    }

                    continue;
                }

                terminalEvent = evt;
                break;
            }

            if (timeoutCts.IsCancellationRequested)
            {
                _logger.LogWarning("job {JobId} exceeded execution timeout", task.JobId);
                await PublishFinalAsync(
                    RenderEventMessage.Failed(
                        task.JobId,
                        RenderFailReason.ExecutionTimeout,
                        $"job exceeded execution timeout of {_workerOptions.JobExecutionTimeout}"),
                    stoppingToken);
                return;
            }

            if (stoppingToken.IsCancellationRequested || _jobState.IsCanceled(task.JobId))
            {
                await PublishFinalAsync(RenderEventMessage.Canceled(task.JobId), stoppingToken);
                return;
            }

            var snapshot = job.Snapshot;
            switch (snapshot.State)
            {
                case PhiJobState.Done:
                {
                    var uploaded = await _resultUploader.UploadAsync(
                        outputPath,
                        outputObjectKey,
                        outputFormat.ContentType,
                        stoppingToken);
                    await PublishFinalAsync(
                        RenderEventMessage.Done(
                            task.JobId,
                            uploaded.PresignedUrl,
                            uploaded.ExpiresAtUtc,
                            snapshot.TotalFrames),
                        stoppingToken);
                    break;
                }

                case PhiJobState.Failed:
                {
                    var error = terminalEvent?.Message;
                    if (string.IsNullOrWhiteSpace(error))
                    {
                        error = _renderer.GetLastError() ?? "native render failed";
                    }
                    await PublishFinalAsync(
                        RenderEventMessage.Failed(task.JobId, RenderFailReason.RenderFailed, error),
                        stoppingToken);
                    break;
                }

                default:
                    await PublishFinalAsync(RenderEventMessage.Canceled(task.JobId), stoppingToken);
                    break;
            }
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
        {
            _logger.LogWarning("job {JobId} timed out during pipeline stage", task.JobId);
            await PublishFinalAsync(
                RenderEventMessage.Failed(
                    task.JobId,
                    RenderFailReason.ExecutionTimeout,
                    $"job exceeded execution timeout of {_workerOptions.JobExecutionTimeout}"),
                stoppingToken);
        }
        catch (OperationCanceledException)
        {
            await PublishFinalAsync(RenderEventMessage.Canceled(task.JobId), stoppingToken);
        }
        catch (HttpRequestException exception)
        {
            _logger.LogError(exception, "job {JobId} chart download failed", task.JobId);
            await PublishFinalAsync(
                RenderEventMessage.Failed(task.JobId, RenderFailReason.ChartDownloadFailed, exception.Message),
                stoppingToken);
        }
        catch (Exception exception)
        {
            var nativeError = _renderer.GetLastError();
            var message = nativeError is null
                ? exception.Message
                : $"{exception.Message} | native: {nativeError}";
            _logger.LogError(exception, "job {JobId} failed", task.JobId);
            await PublishFinalAsync(
                RenderEventMessage.Failed(task.JobId, RenderFailReason.RenderFailed, message),
                stoppingToken);
            throw;
        }
        finally
        {
            _jobState.EndJob(task.JobId);
            if (workDirectory is not null)
            {
                await DeleteWorkDirectoryAsync(workDirectory);
            }
        }
    }

    /// <summary>
    /// 删除任务工作目录。渲染子进程或上传流刚释放时文件可能仍被占用，重试几次；
    /// 仍失败的残留由 <see cref="TempDirectoryJanitor"/> 定期清理。
    /// </summary>
    private async Task DeleteWorkDirectoryAsync(string workDirectory)
    {
        const int attempts = 5;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                if (Directory.Exists(workDirectory))
                {
                    Directory.Delete(workDirectory, recursive: true);
                }

                return;
            }
            catch (Exception exception) when (attempt < attempts)
            {
                _logger.LogDebug(
                    exception,
                    "work directory {Path} still busy, retry {Attempt}/{Attempts}",
                    workDirectory,
                    attempt,
                    attempts);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "failed to clean up work directory {Path}", workDirectory);
            }
        }
    }

    private async Task PublishProgressSafeAsync(RenderEventMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await _publisher.PublishAsync(message, cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "failed to publish progress event for job {JobId}", message.JobId);
        }
    }

    private async Task PublishFinalAsync(RenderEventMessage message, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        await _publisher.PublishAsync(message, linked.Token);
    }
}
