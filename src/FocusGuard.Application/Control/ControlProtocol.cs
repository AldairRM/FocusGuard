using System.Text.Json;
using System.Text.Json.Serialization;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Sessions;
using FocusGuard.Application.Web;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using FocusGuard.Domain.Websites;

namespace FocusGuard.Application.Control;

/// <summary>
/// Contrato local entre o painel (desktop) e o motor (Worker), versão 1. Mesmo framing do contrato
/// web (JSON UTF-8 com prefixo de 32 bits little-endian). O motor é a autoridade: valida cada pedido
/// e decide se um bloqueio pode ser encerrado; o painel só envia intenções e mostra o estado.
/// </summary>
public static class ControlProtocol
{
    public const int Version = 1;

    public const string DefaultPipeName = "FocusGuard.Control.v1";

    /// <summary>Substitui o nome do pipe (testes de integração isolados).</summary>
    public const string PipeNameVariable = "FOCUSGUARD_CONTROL_PIPE_NAME";

    /// <summary>Pedidos do painel são pequenos (nomes, caminhos, senha).</summary>
    public const int MaxRequestBytes = 64 * 1024;

    /// <summary>Estado completo (perfis, sessões, rotinas) com folga.</summary>
    public const int MaxMessageBytes = 4 * 1024 * 1024;

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,

        // Enums por nome; números são recusados para não aceitar valores fora do enum.
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    public static string PipeName =>
        Environment.GetEnvironmentVariable(PipeNameVariable) is { Length: > 0 } name ? name : DefaultPipeName;

    public static byte[] Serialize<T>(T message) => JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);

    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, JsonOptions);
}

/// <summary>Nomes dos comandos aceitos pelo motor.</summary>
public static class ControlCommands
{
    public const string Hello = "hello";
    public const string GetState = "getState";
    public const string CreateProfile = "profiles.create";
    public const string RenameProfile = "profiles.rename";
    public const string DeleteProfile = "profiles.delete";
    public const string SetUnlockPolicy = "profiles.setUnlockPolicy";
    public const string AddApplication = "applications.add";
    public const string RemoveApplication = "applications.remove";
    public const string AddWebsite = "websites.add";
    public const string RemoveWebsite = "websites.remove";
    public const string AddSchedule = "schedules.add";
    public const string UpdateSchedule = "schedules.update";
    public const string SetScheduleEnabled = "schedules.setEnabled";
    public const string DeleteSchedule = "schedules.delete";
    public const string StartTimerSession = "sessions.startTimer";
    public const string RequestUnlock = "sessions.requestUnlock";
    public const string EndSession = "sessions.end";
}

/// <summary>Códigos de falha do protocolo (erros de negócio vêm no resultado de cada comando).</summary>
public static class ControlErrors
{
    public const string HelloRequired = "hello-required";
    public const string UnsupportedVersion = "unsupported-version";
    public const string UnknownCommand = "unknown-command";
    public const string InvalidArguments = "invalid-arguments";
    public const string Storage = "storage";
    public const string Internal = "internal";
}

// ---------- Envelopes ----------

/// <summary>Pedido do painel. <paramref name="Id"/> correlaciona a resposta.</summary>
public sealed record ControlRequest(int Id, string Command, JsonElement? Args = null, string Type = "request");

/// <summary>Resposta a um pedido: <paramref name="Result"/> ou <paramref name="Error"/>.</summary>
public sealed record ControlResponse(int Id, JsonElement? Result = null, string? Error = null, string? Message = null, string Type = "response");

/// <summary>Estado completo, enviado após o hello, a cada pedido <c>getState</c> e sempre que muda.</summary>
public sealed record ControlStateMessage(EngineStateDto State, string Type = "state");

/// <summary>Acontecimento para notificação (programa encerrado, sessão terminada, rotina iniciada).</summary>
public sealed record ControlEventMessage(string Event, JsonElement Data, string Type = "event");

public static class ControlEvents
{
    public const string ProcessBlocked = "processBlocked";
    public const string SessionEnded = "sessionEnded";
    public const string ScheduledSessionStarted = "scheduledSessionStarted";
}

// ---------- Estado ----------

/// <param name="StorageNotice">Aviso de recuperação dos dados (banco recriado), para o painel exibir.</param>
public sealed record EngineStateDto(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<ProfileDto> Profiles,
    IReadOnlyList<SessionDto> Sessions,
    IReadOnlyList<ScheduleDto> Schedules,
    bool IsUsingFallbackPolling,
    int ExtensionConnections,
    string? StorageNotice = null);

/// <summary>Perfil sem o hash da senha: o painel só sabe se existe uma.</summary>
public sealed record ProfileDto(
    Guid Id,
    string Name,
    UnlockLevel UnlockLevel,
    bool HasPassword,
    IReadOnlyList<ApplicationRuleDto> ApplicationRules,
    IReadOnlyList<WebRuleDto> WebsiteRules)
{
    [JsonIgnore]
    public bool HasBlockingRules => ApplicationRules.Count > 0 || WebsiteRules.Any(r => !r.IsException);
}

public sealed record ApplicationRuleDto(Guid Id, string ExecutablePath, string DisplayName, string? SourceShortcutPath = null);

public sealed record SessionDto(
    Guid Id,
    Guid ProfileId,
    string ProfileName,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset EndsAtUtc,
    UnlockLevel UnlockLevel,
    IReadOnlyList<ApplicationRuleDto> ApplicationRules,
    IReadOnlyList<WebRuleDto> WebsiteRules,
    Guid? ScheduleId = null)
{
    [JsonIgnore]
    public bool IsScheduled => ScheduleId is not null;

    [JsonIgnore]
    public bool AllowsEarlyEnd => UnlockLevel != UnlockLevel.Strict;

    public TimeSpan RemainingAt(DateTimeOffset now) => EndsAtUtc > now ? EndsAtUtc - now : TimeSpan.Zero;
}

public sealed record ScheduleDto(Guid Id, Guid ProfileId, WeekDays Days, TimeOnly Start, TimeOnly End, bool IsEnabled);

// ---------- Argumentos ----------

public sealed record HelloArgs(int ProtocolVersion);

public sealed record CreateProfileArgs(string Name);

public sealed record RenameProfileArgs(Guid ProfileId, string Name);

public sealed record ProfileIdArgs(Guid ProfileId);

/// <param name="NewPassword">Somente no nível Protegido; <c>null</c> mantém a senha atual.</param>
public sealed record SetUnlockPolicyArgs(Guid ProfileId, UnlockLevel Level, string? NewPassword = null);

/// <summary>
/// Programa já resolvido pelo painel (o atalho <c>.lnk</c> é lido no contexto do usuário). O motor
/// só aceita <c>.exe</c> e revalida existência, caminho canônico e proteção.
/// </summary>
public sealed record AddApplicationArgs(Guid ProfileId, string ExecutablePath, string? DisplayName = null, string? SourceShortcutPath = null);

public sealed record RemoveRuleArgs(Guid ProfileId, Guid RuleId);

public sealed record AddWebsiteArgs(Guid ProfileId, string Pattern, bool IncludeSubdomains, bool IsException);

public sealed record AddScheduleArgs(Guid ProfileId, WeekDays Days, TimeOnly Start, TimeOnly End);

public sealed record UpdateScheduleArgs(Guid ScheduleId, WeekDays Days, TimeOnly Start, TimeOnly End, bool IsEnabled);

public sealed record SetScheduleEnabledArgs(Guid ScheduleId, bool IsEnabled);

public sealed record ScheduleIdArgs(Guid ScheduleId);

public sealed record StartTimerArgs(Guid ProfileId, TimeSpan Duration);

public sealed record SessionIdArgs(Guid SessionId);

/// <param name="Response">Texto digitado (Difícil) ou senha (Protegido). Nunca registrado em log.</param>
public sealed record EndSessionArgs(Guid SessionId, string? Response = null);

// ---------- Resultados ----------

public sealed record HelloResult(int ProtocolVersion, string Server);

public sealed record ProfileCommandResult(ProfileError Error, Guid? ProfileId = null, string? Name = null)
{
    [JsonIgnore]
    public bool Succeeded => Error == ProfileError.None;
}

public sealed record ApplicationCommandResult(RuleRegistrationError Error, string? Detail = null, string? DisplayName = null)
{
    [JsonIgnore]
    public bool Succeeded => Error == RuleRegistrationError.None;
}

public sealed record WebsiteCommandResult(WebsiteRuleError Error, string? Detail = null, string? Pattern = null, bool IsException = false)
{
    [JsonIgnore]
    public bool Succeeded => Error == WebsiteRuleError.None;
}

public sealed record ScheduleCommandResult(ScheduleError Error, ScheduleDto? Schedule = null)
{
    [JsonIgnore]
    public bool Succeeded => Error == ScheduleError.None;
}

public sealed record StartSessionCommandResult(StartSessionError Error, SessionDto? Session = null)
{
    [JsonIgnore]
    public bool Succeeded => Error == StartSessionError.None;
}

/// <summary>Desafio de desbloqueio; <paramref name="Challenge"/> nulo se a sessão não está ativa.</summary>
public sealed record UnlockChallengeResult(UnlockChallenge? Challenge);

// ---------- Eventos ----------

/// <param name="ReleasedAtUtc">Fim da última sessão que bloqueia o programa.</param>
public sealed record ProcessBlockedEventDto(Guid RuleId, string DisplayName, TerminationResult Result, DateTimeOffset? ReleasedAtUtc);

public sealed record SessionEndedEventDto(Guid SessionId, string ProfileName, SessionEndReason Reason, int RemainingSessions);

public sealed record ScheduledSessionStartedEventDto(SessionDto Session);

// ---------- Conversões ----------

public static class ControlMapping
{
    public static ProfileDto ToDto(this Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new ProfileDto(
            profile.Id,
            profile.Name,
            profile.UnlockPolicy.Level,
            profile.UnlockPolicy.Password is not null,
            [.. profile.ApplicationRules.Select(ToDto)],
            [.. profile.WebsiteRules.Select(ToDto)]);
    }

    public static ApplicationRuleDto ToDto(this ApplicationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new ApplicationRuleDto(rule.Id, rule.ExecutablePath.Value, rule.DisplayName, rule.SourceShortcutPath);
    }

    public static WebRuleDto ToDto(this WebsiteRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new WebRuleDto(rule.Id, rule.Host, rule.IncludeSubdomains, rule.Path, rule.IsException);
    }

    public static SessionDto ToDto(this FocusSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new SessionDto(
            session.Id,
            session.ProfileId,
            session.ProfileName,
            session.StartedAtUtc,
            session.EndsAtUtc,
            session.UnlockPolicy.Level,
            [.. session.Rules.Rules.Select(ToDto)],
            [.. session.WebsiteRules.Select(ToDto)],
            session.Schedule?.ScheduleId);
    }

    public static ScheduleDto ToDto(this Schedule schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return new ScheduleDto(schedule.Id, schedule.ProfileId, schedule.Days, schedule.Start, schedule.End, schedule.IsEnabled);
    }

    /// <summary>Reconstrói a regra no painel (padrão de exibição e validação do domínio).</summary>
    public static WebsiteRule ToDomain(this WebRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new WebsiteRule(rule.Id, rule.Host, rule.IncludeSubdomains, rule.Path, rule.IsException);
    }

    /// <summary>Reconstrói a rotina no painel (cálculo de "próxima ocorrência" na hora local).</summary>
    public static Schedule ToDomain(this ScheduleDto schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return new Schedule(schedule.Id, schedule.ProfileId, schedule.Days, schedule.Start, schedule.End, schedule.IsEnabled);
    }
}
