using KaedeHikarinCialloTeam.PhiRecorder.Worker.Rendering;

namespace KaedeHikarinCialloTeam.PhiRecorder.Worker.Tests.Rendering;

public class RenderOutputFormatTests
{
    [Fact]
    public void For_Hires_UsesMov()
    {
        var format = RenderOutputFormat.For(hires: true);

        Assert.Equal(".mov", format.Extension);
        Assert.Equal("video/quicktime", format.ContentType);
    }

    [Fact]
    public void For_NotHires_UsesMp4()
    {
        var format = RenderOutputFormat.For(hires: false);

        Assert.Equal(".mp4", format.Extension);
        Assert.Equal("video/mp4", format.ContentType);
    }

    [Theory]
    [InlineData("render/abc/output.mp4", "render/abc/output.mov")]
    [InlineData("render/abc/output", "render/abc/output.mov")]
    [InlineData("render/a.b/output", "render/a.b/output.mov")]
    [InlineData("output.mp4", "output.mov")]
    public void ApplyExtension_ReplacesOrAppendsSuffix(string objectKey, string expected)
    {
        Assert.Equal(expected, RenderOutputFormat.Mov.ApplyExtension(objectKey));
    }

    [Fact]
    public void ApplyExtension_SameFormat_KeepsKey()
    {
        Assert.Equal("render/abc/output.mp4", RenderOutputFormat.Mp4.ApplyExtension("render/abc/output.mp4"));
    }
}
