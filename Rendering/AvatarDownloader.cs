namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;

/// <summary>
/// 下载发起渲染的用户头像到任务工作目录。头像只是装饰，任何失败都退化为不使用头像，
/// 不能影响渲染本身。
/// </summary>
public sealed class AvatarDownloader
{
    // 与 API 的头像上限（5 MiB）一致
    public const long MaxBytes = 5L * 1024 * 1024;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AvatarDownloader> _logger;

    public AvatarDownloader(IHttpClientFactory httpClientFactory, ILogger<AvatarDownloader> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <returns>头像的本地路径；没有头像或下载失败时返回 null</returns>
    public async Task<string?> TryDownloadAsync(
        string? presignedUrl,
        string workDirectory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(presignedUrl))
            return null;

        var path = Path.Combine(workDirectory, "avatar");
        try
        {
            using var client = _httpClientFactory.CreateClient("chart");
            using var response = await client.GetAsync(
                presignedUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("avatar download failed with {Status}, using default", (int)response.StatusCode);
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxBytes)
            {
                _logger.LogWarning("avatar is too large, using default");
                return null;
            }

            // 不信任 Content-Length：按实际读取的字节数限制
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var destination = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > MaxBytes)
                    {
                        _logger.LogWarning("avatar exceeded size limit while downloading, using default");
                        destination.Close();
                        File.Delete(path);
                        return null;
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
            }

            return path;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "avatar download failed, using default");
            TryDelete(path);
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
