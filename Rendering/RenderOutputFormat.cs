namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;

/// <summary>
/// 渲染输出的容器格式。容器由原生库决定（<c>renderer-core/src/ffmpeg.rs</c> 的 <c>build_output_args</c>）：
/// 启用 Hires 时输出 PCM 音频的 MOV，否则输出 AAC 音频的 MP4。
/// 本地文件后缀、上传对象键后缀和 Content-Type 都必须与之保持一致。
/// </summary>
public sealed record RenderOutputFormat(string Extension, string ContentType)
{
    public static readonly RenderOutputFormat Mp4 = new(".mp4", "video/mp4");

    public static readonly RenderOutputFormat Mov = new(".mov", "video/quicktime");

    public static RenderOutputFormat For(bool hires) => hires ? Mov : Mp4;

    /// <summary>
    /// 把对象键的后缀替换为本格式的后缀；对象键没有后缀时直接追加。
    /// </summary>
    public string ApplyExtension(string objectKey)
    {
        var lastSlash = objectKey.LastIndexOf('/');
        var lastDot = objectKey.LastIndexOf('.');
        var stem = lastDot > lastSlash + 1 ? objectKey[..lastDot] : objectKey;
        return stem + Extension;
    }
}
