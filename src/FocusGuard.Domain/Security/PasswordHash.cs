using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace FocusGuard.Domain.Security;

/// <summary>
/// Hash de senha PBKDF2-HMAC-SHA256 com salt aleatório. A senha em si nunca é armazenada.
/// Formato serializado: <c>pbkdf2-sha256$iterações$salt(base64)$hash(base64)</c>.
/// </summary>
public sealed class PasswordHash
{
    /// <summary>Recomendação OWASP (2023) para PBKDF2-HMAC-SHA256.</summary>
    public const int DefaultIterations = 600_000;

    public const int MinPasswordLength = 6;

    private const string Algorithm = "pbkdf2-sha256";
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int MinIterations = 1_000;
    private const int MaxIterations = 10_000_000;

    private readonly byte[] _salt;
    private readonly byte[] _hash;

    private PasswordHash(int iterations, byte[] salt, byte[] hash)
    {
        Iterations = iterations;
        _salt = salt;
        _hash = hash;
    }

    public int Iterations { get; }

    public string Encoded => string.Create(
        CultureInfo.InvariantCulture,
        $"{Algorithm}${Iterations}${Convert.ToBase64String(_salt)}${Convert.ToBase64String(_hash)}");

    public static bool IsAcceptablePassword(string? password) =>
        password is not null && password.Length >= MinPasswordLength && !string.IsNullOrWhiteSpace(password);

    public static PasswordHash Create(string password, int iterations = DefaultIterations)
    {
        if (!IsAcceptablePassword(password))
        {
            throw new ArgumentException($"A senha deve ter pelo menos {MinPasswordLength} caracteres.", nameof(password));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, MinIterations);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(iterations, MaxIterations);

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        return new PasswordHash(iterations, salt, Derive(password, salt, iterations));
    }

    public bool Verify(string? password)
    {
        if (password is null)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Derive(password, _salt, Iterations), _hash);
    }

    public static bool TryParse(string? encoded, out PasswordHash? hash)
    {
        hash = null;
        var parts = encoded?.Split('$');
        if (parts is not { Length: 4 } || parts[0] != Algorithm
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)
            || iterations is < MinIterations or > MaxIterations)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var value = Convert.FromBase64String(parts[3]);
            if (salt.Length != SaltSize || value.Length != HashSize)
            {
                return false;
            }

            hash = new PasswordHash(iterations, salt, value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static PasswordHash Parse(string encoded) =>
        TryParse(encoded, out var hash) ? hash! : throw new FormatException("Hash de senha inválido.");

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashSize);

    // Nunca expor o hash em logs ou mensagens.
    public override string ToString() => Algorithm;
}
