using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.UnitTests.Domain;

public class UnlockPolicyTests
{
    [Fact]
    public void Password_hash_verifies_only_the_original_password()
    {
        var hash = PasswordHash.Create("segredo123", TestData.FastIterations);

        Assert.True(hash.Verify("segredo123"));
        Assert.False(hash.Verify("Segredo123"));
        Assert.False(hash.Verify(""));
        Assert.False(hash.Verify(null));
    }

    [Fact]
    public void Password_hash_uses_random_salt_and_round_trips()
    {
        var a = PasswordHash.Create("segredo123", TestData.FastIterations);
        var b = PasswordHash.Create("segredo123", TestData.FastIterations);

        Assert.NotEqual(a.Encoded, b.Encoded);
        Assert.StartsWith("pbkdf2-sha256$1000$", a.Encoded, StringComparison.Ordinal);
        Assert.DoesNotContain("segredo123", a.Encoded, StringComparison.Ordinal);

        var parsed = PasswordHash.Parse(a.Encoded);
        Assert.True(parsed.Verify("segredo123"));
    }

    [Fact]
    public void Default_iterations_follow_current_recommendation()
    {
        Assert.Equal(600_000, PasswordHash.DefaultIterations);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("md5$1$abc$def")]
    [InlineData("pbkdf2-sha256$10$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$1000$não-base64$xx")]
    public void Malformed_hashes_are_rejected(string? encoded)
    {
        Assert.False(PasswordHash.TryParse(encoded, out _));
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("      ")]
    public void Short_or_blank_passwords_are_rejected(string password)
    {
        Assert.False(PasswordHash.IsAcceptablePassword(password));
        Assert.Throws<ArgumentException>(() => PasswordHash.Create(password, TestData.FastIterations));
    }

    [Fact]
    public void Protected_level_requires_password()
    {
        Assert.Throws<ArgumentException>(() => UnlockPolicy.Create(UnlockLevel.Protected));
        Assert.NotNull(TestData.Protected("segredo123").Password);
    }

    [Fact]
    public void Non_protected_levels_never_keep_a_password()
    {
        var hash = PasswordHash.Create("segredo123", TestData.FastIterations);

        Assert.Null(UnlockPolicy.Create(UnlockLevel.Hard, hash).Password);
    }

    [Theory]
    [InlineData(UnlockLevel.Strict, UnlockLevel.Normal, true)]
    [InlineData(UnlockLevel.Strict, UnlockLevel.Protected, true)]
    [InlineData(UnlockLevel.Moderate, UnlockLevel.Hard, false)]
    [InlineData(UnlockLevel.Hard, UnlockLevel.Hard, false)]
    [InlineData(UnlockLevel.Hard, UnlockLevel.Moderate, true)]
    public void Weakening_means_lowering_the_level(UnlockLevel current, UnlockLevel replacement, bool weakened)
    {
        static UnlockPolicy Make(UnlockLevel level) =>
            level == UnlockLevel.Protected ? TestData.Protected("segredo123") : UnlockPolicy.Create(level);

        Assert.Equal(weakened, Make(current).IsWeakenedBy(Make(replacement)));
    }

    [Fact]
    public void Only_strict_forbids_early_end()
    {
        Assert.False(UnlockPolicy.Create(UnlockLevel.Strict).AllowsEarlyEnd);
        Assert.True(UnlockPolicy.Create(UnlockLevel.Hard).AllowsEarlyEnd);
    }

    [Theory]
    [InlineData("  Hora   de dormir ", "Hora de dormir")]
    [InlineData("Estudos", "Estudos")]
    public void Profile_names_are_normalized(string raw, string expected)
    {
        Assert.Equal(expected, Profile.TryNormalizeName(raw));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("controle\u0007")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890")]
    public void Invalid_profile_names_are_rejected(string raw)
    {
        Assert.Null(Profile.TryNormalizeName(raw));
    }
}
