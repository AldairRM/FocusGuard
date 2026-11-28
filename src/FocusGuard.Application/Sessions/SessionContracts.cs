using FocusGuard.Domain.Sessions;

namespace FocusGuard.Application.Sessions;

public sealed class UnlockOptions
{
    /// <summary>Iterações PBKDF2 para novas senhas (testes usam valores baixos).</summary>
    public int PasswordHashIterations { get; init; } = Domain.Security.PasswordHash.DefaultIterations;

    /// <summary>Tentativas de senha erradas antes do bloqueio temporário.</summary>
    public int MaxPasswordAttempts { get; init; } = 5;

    public TimeSpan PasswordLockout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Tempo para confirmar o encerramento depois que a espera do nível Moderado termina.</summary>
    public TimeSpan ModerateConfirmationWindow { get; init; } = TimeSpan.FromMinutes(5);
}

public enum StartSessionError
{
    None,
    ProfileNotFound,
    NoRules,
    InvalidDuration,
    AlreadyActive,

    /// <summary>A ocorrência da rotina já teve uma sessão (concluída ou encerrada antes do fim).</summary>
    OccurrenceAlreadyHandled,

    /// <summary>A ocorrência da rotina não está em andamento.</summary>
    OccurrenceNotActive,
}

public sealed record StartSessionResult(StartSessionError Error, FocusSession? Session = null)
{
    public bool Succeeded => Error == StartSessionError.None;
}

/// <summary>Desafio para encerrar uma sessão antes do fim, conforme o nível de desbloqueio.</summary>
/// <param name="AvailableAtUtc">Moderado: instante a partir do qual o encerramento é aceito.</param>
/// <param name="TextToType">Difícil: texto que deve ser digitado exatamente.</param>
public sealed record UnlockChallenge(Guid SessionId, UnlockLevel Level, DateTimeOffset? AvailableAtUtc = null, string? TextToType = null);

public enum EndSessionStatus
{
    Ended,
    SessionNotFound,

    /// <summary>É preciso pedir um desafio (<c>RequestUnlock</c>) antes.</summary>
    ChallengeRequired,

    /// <summary>Moderado: a espera ainda não terminou.</summary>
    WaitRequired,

    /// <summary>Texto ou senha incorretos.</summary>
    WrongResponse,

    /// <summary>Protegido: muitas senhas erradas; tente depois de <c>RetryAtUtc</c>.</summary>
    TooManyAttempts,

    /// <summary>Rigoroso: sem encerramento antecipado.</summary>
    NotAllowed,
}

public sealed record EndSessionResult(EndSessionStatus Status, DateTimeOffset? RetryAtUtc = null)
{
    public bool Succeeded => Status == EndSessionStatus.Ended;
}
