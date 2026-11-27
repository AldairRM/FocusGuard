using FocusGuard.Domain.Applications;

namespace FocusGuard.UnitTests.Domain;

public class ExecutablePathTests
{
    [Theory]
    [InlineData(@"C:\Games\Steam\steam.exe", @"C:\Games\Steam\steam.exe")]
    [InlineData(@"  ""C:\Games\Steam\steam.exe""  ", @"C:\Games\Steam\steam.exe")]
    [InlineData(@"C:/Games/Steam/steam.exe", @"C:\Games\Steam\steam.exe")]
    [InlineData(@"\\?\C:\Games\Steam\steam.exe", @"C:\Games\Steam\steam.exe")]
    [InlineData(@"C:\Games\Other\..\Steam\.\steam.exe", @"C:\Games\Steam\steam.exe")]
    [InlineData(@"\\?\UNC\server\share\app.exe", @"\\server\share\app.exe")]
    [InlineData(@"\\server\share\app.exe", @"\\server\share\app.exe")]
    public void Normalize_produces_canonical_absolute_path(string raw, string expected)
    {
        Assert.Equal(expected, ExecutablePath.Normalize(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("steam.exe")]
    [InlineData(@"Games\steam.exe")]
    [InlineData(@"\Games\steam.exe")]
    [InlineData(@"C:steam.exe")]
    [InlineData(@"C:\")]
    [InlineData(@"\\")]
    public void Normalize_rejects_relative_empty_or_directory_paths(string? raw)
    {
        Assert.Null(ExecutablePath.Normalize(raw));
        Assert.False(ExecutablePath.TryCreate(raw, out _));
    }

    [Fact]
    public void Equality_ignores_case()
    {
        var a = ExecutablePath.Create(@"C:\Program Files (x86)\Steam\steam.exe");
        var b = ExecutablePath.Create(@"c:\PROGRAM FILES (X86)\steam\STEAM.EXE");

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Exposes_file_names()
    {
        var path = ExecutablePath.Create(@"C:\Games\Steam\steam.exe");

        Assert.Equal("steam.exe", path.FileName);
        Assert.Equal("steam", path.FileNameWithoutExtension);
    }
}
