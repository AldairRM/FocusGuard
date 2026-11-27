using FocusGuard.Domain.Applications;

namespace FocusGuard.UnitTests.Domain;

public class ApplicationRuleSetTests
{
    private static ApplicationRule Rule(string path) => new(Guid.NewGuid(), ExecutablePath.Create(path), "");

    private static readonly ApplicationRuleSet Rules = new([Rule(@"C:\Games\Steam\steam.exe")]);

    [Theory]
    [InlineData(@"C:\Games\Steam\steam.exe")]
    [InlineData(@"c:\games\steam\STEAM.EXE")]
    [InlineData(@"\\?\C:\Games\Steam\steam.exe")]
    public void Match_finds_rule_by_exact_path_ignoring_case(string processPath)
    {
        Assert.NotNull(Rules.Match(processPath));
    }

    [Theory]
    [InlineData(@"C:\Games\Steam\notsteam.exe")]
    [InlineData(@"C:\Games\Steam\steam.exe.bak")]
    [InlineData(@"D:\Games\Steam\steam.exe")]
    [InlineData(@"C:\Games\SteamBackup\steam.exe")]
    [InlineData(@"C:\Games\Steam\bin\steam.exe")]
    [InlineData("steam.exe")]
    [InlineData(null)]
    public void Match_does_not_accept_same_name_elsewhere_or_similar_names(string? processPath)
    {
        Assert.Null(Rules.Match(processPath));
    }

    [Theory]
    [InlineData("steam", true)]
    [InlineData("STEAM.exe", true)]
    [InlineData("notsteam", false)]
    [InlineData("steamwebhelper", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCandidateName_is_only_a_cheap_name_prefilter(string? name, bool expected)
    {
        Assert.Equal(expected, Rules.IsCandidateName(name));
    }

    [Fact]
    public void Duplicate_paths_collapse_into_one_rule()
    {
        var set = new ApplicationRuleSet([Rule(@"C:\a\app.exe"), Rule(@"C:\A\APP.EXE")]);

        Assert.Single(set.Rules);
    }
}
