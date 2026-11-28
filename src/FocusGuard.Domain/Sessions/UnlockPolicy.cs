using FocusGuard.Domain.Security;

namespace FocusGuard.Domain.Sessions;

/// <summary>Quanto esforço é exigido para encerrar uma sessão antes do fim. Ordem crescente de rigor.</summary>
public enum UnlockLevel
{
    /// <summary>Encerramento imediato.</summary>
    Normal = 0,

    /// <summary>Espera de 60 segundos após o pedido.</summary>
    Moderate = 1,

    /// <summary>Digitação de um texto aleatório de 300 caracteres.</summary>
    Hard = 2,

    /// <summary>Senha (armazenada apenas como hash com salt).</summary>
    Protected = 3,

    /// <summary>Sem encerramento antecipado; alterações que enfraquecem o perfil ficam bloqueadas.</summary>
    Strict = 4,
}

/// <summary>Política de desbloqueio de um perfil; copiada para a sessão no início (snapshot).</summary>
public sealed record UnlockPolicy
{
    public static readonly TimeSpan ModerateWait = TimeSpan.FromSeconds(60);

    public const int HardTextLength = 300;

    private UnlockPolicy(UnlockLevel level, PasswordHash? password)
    {
        Level = level;
        Password = password;
    }

    public static UnlockPolicy Normal { get; } = new(UnlockLevel.Normal, null);

    public UnlockLevel Level { get; }

    /// <summary>Presente somente no nível <see cref="UnlockLevel.Protected"/>.</summary>
    public PasswordHash? Password { get; }

    public bool AllowsEarlyEnd => Level != UnlockLevel.Strict;

    public static UnlockPolicy Create(UnlockLevel level, PasswordHash? password = null)
    {
        if (!Enum.IsDefined(level))
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "Nível de desbloqueio desconhecido.");
        }

        if (level == UnlockLevel.Protected)
        {
            return password is null
                ? throw new ArgumentException("O nível Protegido exige senha.", nameof(password))
                : new UnlockPolicy(level, password);
        }

        return level == UnlockLevel.Normal ? Normal : new UnlockPolicy(level, null);
    }

    /// <summary>Verdadeiro se trocar esta política por <paramref name="replacement"/> reduz o rigor.</summary>
    public bool IsWeakenedBy(UnlockPolicy replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return replacement.Level < Level;
    }
}
