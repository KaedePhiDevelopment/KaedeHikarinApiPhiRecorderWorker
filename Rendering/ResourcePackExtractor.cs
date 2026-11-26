using System.IO.Compression;

namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;

/// <summary>
/// 下载用户自定义资源包（zip）并解压到任务工作目录，返回解压后的资源包根目录。
/// 资源包内容来自用户，必须防御路径穿越、符号链接与解压炸弹。
/// </summary>
public sealed class ResourcePackExtractor
{
    public const int MaxEntries = 2000;
    public const long MaxTotalUncompressedBytes = 512L * 1024 * 1024;
    private const string InfoFileName = "info.yml";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ResourcePackExtractor> _logger;

    public ResourcePackExtractor(
        IHttpClientFactory httpClientFactory,
        ILogger<ResourcePackExtractor> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<string> DownloadAndExtractAsync(
        string presignedUrl,
        string workDirectory,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient("chart");
        using var response = await client.GetAsync(
            presignedUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"respack download failed with {(int)response.StatusCode} ({response.ReasonPhrase})");
        }

        var zipPath = Path.Combine(workDirectory, "respack.zip");
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var destination = File.Create(zipPath))
        {
            await source.CopyToAsync(destination, cancellationToken);
        }

        var extractDirectory = Path.Combine(workDirectory, "respack");
        Extract(zipPath, extractDirectory);
        File.Delete(zipPath);

        var root = FindRoot(extractDirectory);
        _logger.LogInformation("respack extracted to {Path}", root);
        return root;
    }

    /// <summary>
    /// 安全解压 zip：逐条校验目标路径、条目数量与累计解压后大小（按实际写入的字节计数，不信任头部声明）。
    /// </summary>
    public static void Extract(string zipPath, string extractDirectory)
    {
        Directory.CreateDirectory(extractDirectory);
        var rootFullPath = Path.GetFullPath(extractDirectory) + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxEntries)
            throw new InvalidDataException($"respack has too many entries ({archive.Entries.Count})");

        long total = 0;
        foreach (var entry in archive.Entries)
        {
            // 目录条目（以 / 结尾）没有内容，文件条目才落盘
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            var destination = Path.GetFullPath(Path.Combine(extractDirectory, entry.FullName));
            if (!destination.StartsWith(rootFullPath, StringComparison.Ordinal))
                throw new InvalidDataException($"respack entry escapes target directory: {entry.FullName}");

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = entry.Open();
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxTotalUncompressedBytes)
                    throw new InvalidDataException("respack uncompressed size exceeds the limit");
                output.Write(buffer, 0, read);
            }
        }
    }

    /// <summary>
    /// 资源包可能被多包了一层目录：找到包含 info.yml 的目录作为根。
    /// </summary>
    public static string FindRoot(string extractDirectory)
    {
        if (File.Exists(Path.Combine(extractDirectory, InfoFileName)))
            return extractDirectory;

        var candidates = Directory
            .EnumerateFiles(extractDirectory, InfoFileName, SearchOption.AllDirectories)
            .Select(Path.GetDirectoryName)
            .Where(directory => directory is not null)
            .OrderBy(directory => directory!.Length)
            .ToList();
        if (candidates.Count == 0)
            throw new InvalidDataException("respack does not contain info.yml");

        return candidates[0]!;
    }
}
