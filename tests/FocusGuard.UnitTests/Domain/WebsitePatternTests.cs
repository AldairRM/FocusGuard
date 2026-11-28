using FocusGuard.Domain.Websites;

namespace FocusGuard.UnitTests.Domain;

public sealed class WebsitePatternTests
{
    [Theory]
    [InlineData("youtube.com", "youtube.com", "", false)]
    [InlineData("  YouTube.COM  ", "youtube.com", "", false)]
    [InlineData("https://www.youtube.com/shorts/*", "youtube.com", "/shorts", false)]
    [InlineData("http://youtube.com/Shorts/", "youtube.com", "/shorts", false)]
    [InlineData("youtube.com/shorts?feature=x#top", "youtube.com", "/shorts", false)]
    [InlineData("reddit.com/r/dotnet/*", "reddit.com", "/r/dotnet", false)]
    [InlineData("*.example.com", "example.com", "", true)]
    [InlineData("example.com:8080/a", "example.com", "/a", false)]
    [InlineData("example.com/", "example.com", "", false)]
    [InlineData("example.com.", "example.com", "", false)]
    [InlineData("ação.com.br", "xn--ao-siap.com.br", "", false)]
    [InlineData("localhost", "localhost", "", false)]
    public void Valid_patterns_are_normalized(string input, string host, string path, bool forceSubdomains)
    {
        Assert.True(WebsitePattern.TryParse(input, out var parsedHost, out var parsedPath, out var force, out var error), error);
        Assert.Equal(host, parsedHost);
        Assert.Equal(path, parsedPath);
        Assert.Equal(forceSubdomains, force);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("you tube.com")]
    [InlineData("ftp://example.com")]
    [InlineData("chrome://settings")]
    [InlineData("user@example.com")]
    [InlineData("[::1]")]
    [InlineData("-bad.com")]
    [InlineData("bad_host.com")]
    [InlineData("example..com")]
    [InlineData("example.com/a*b")]
    [InlineData("*.*.example.com")]
    [InlineData("example.com:abc")]
    public void Invalid_patterns_are_rejected_with_a_message(string input)
    {
        Assert.False(WebsitePattern.TryParse(input, out _, out _, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Path_longer_than_limit_is_rejected()
    {
        Assert.False(WebsitePattern.TryParse("example.com/" + new string('a', 250), out _, out _, out _, out _));
    }

    [Fact]
    public void Rule_requires_normalized_values_and_compares_targets()
    {
        Assert.Throws<ArgumentException>(() => new WebsiteRule(Guid.NewGuid(), "YouTube.com", true, "", false));
        Assert.Throws<ArgumentException>(() => new WebsiteRule(Guid.NewGuid(), "youtube.com", true, "/Shorts", false));
        Assert.Throws<ArgumentException>(() => new WebsiteRule(Guid.NewGuid(), "youtube.com", true, "/shorts/", false));

        var a = new WebsiteRule(Guid.NewGuid(), "youtube.com", true, "/shorts", false);
        var b = new WebsiteRule(Guid.NewGuid(), "youtube.com", true, "/shorts", false);
        var exception = new WebsiteRule(Guid.NewGuid(), "youtube.com", true, "/shorts", true);

        Assert.True(a.HasSameTarget(b));
        Assert.False(a.HasSameTarget(exception));
        Assert.Equal("youtube.com/shorts", a.Pattern);
    }
}
