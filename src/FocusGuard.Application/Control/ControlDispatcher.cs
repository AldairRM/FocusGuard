using System.Text.Json;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Web;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Application.Control;

/// <summary>Estado de uma conexão do painel: comandos só depois do <c>hello</c> com versão compatível.</summary>
public sealed class ControlConnectionState
{
    public bool HelloCompleted { get; internal set; }
}

/// <summary>
/// Lado do motor do contrato com o painel: valida cada pedido (envelope, versão, argumentos) e o
/// executa nos serviços, que aplicam as regras de negócio (inclusive os níveis de desbloqueio). Não
/// conhece o transporte; o servidor de pipe só repassa bytes.
/// </summary>
public sealed class ControlDispatcher : IDisposable
{
    public const string ServerName = "FocusGuard.Worker";

    private readonly FocusService _focus;
    private readonly ProfileService _profiles;
    private readonly ScheduleService _schedules;
    private readonly ScheduleRunner _runner;
    private readonly IExtensionConnections _extension;
    private readonly TimeProvider _time;
    private readonly ILogger<ControlDispatcher> _logger;

    public ControlDispatcher(
        FocusService focus,
        ProfileService profiles,
        ScheduleService schedules,
        ScheduleRunner runner,
        IExtensionConnections extension,
        TimeProvider time,
        ILogger<ControlDispatcher> logger)
    {
        _focus = focus;
        _profiles = profiles;
        _schedules = schedules;
        _runner = runner;
        _extension = extension;
        _time = time;
        _logger = logger;

        _focus.StateChanged += OnStateChanged;
        _profiles.ProfilesChanged += OnStateChanged;
        _schedules.SchedulesChanged += OnStateChanged;
        _extension.ConnectionsChanged += OnStateChanged;
        _focus.ProcessBlocked += OnProcessBlocked;
        _focus.SessionEnded += OnSessionEnded;
        _runner.ScheduledSessionStarted += OnScheduledSessionStarted;
    }

    /// <summary>O estado mudou; o servidor envia o novo a todos. Pode vir de thread de segundo plano.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Acontecimento para notificar os painéis. Pode vir de thread de segundo plano.</summary>
    public event EventHandler<ControlEventMessage>? EventRaised;

    /// <summary>Aviso de recuperação dos dados, mostrado pelo painel (ex.: banco recriado).</summary>
    public string? StorageNotice { get; set; }

    public EngineStateDto CreateState() => new(
        _time.GetUtcNow(),
        [.. _profiles.GetProfiles().Select(p => p.ToDto())],
        [.. _focus.ActiveSessions.Select(s => s.ToDto())],
        [.. _schedules.GetAll().Select(s => s.ToDto())],
        _focus.IsUsingFallbackPolling,
        _extension.ConnectedClients,
        StorageNotice);

    public byte[] SerializeState() => ControlProtocol.Serialize(new ControlStateMessage(CreateState()));

    /// <summary>
    /// Processa um pedido e retorna a resposta serializada. Retorna <c>null</c> se o envelope é
    /// malformado (sem <c>id</c> ou <c>command</c>): o chamador deve encerrar a conexão.
    /// </summary>
    public byte[]? Handle(ReadOnlySpan<byte> message, ControlConnectionState connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        ControlRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<ControlRequest>(message, ControlProtocol.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (request is null || request.Id <= 0 || string.IsNullOrEmpty(request.Command) || request.Type != "request")
        {
            return null;
        }

        return ControlProtocol.Serialize(Execute(request, connection));
    }

    private ControlResponse Execute(ControlRequest request, ControlConnectionState connection)
    {
        if (request.Command == ControlCommands.Hello)
        {
            if (!TryRead<HelloArgs>(request, out var hello) || hello.ProtocolVersion != ControlProtocol.Version)
            {
                return Fail(request, ControlErrors.UnsupportedVersion, $"Versão de protocolo suportada: {ControlProtocol.Version}.");
            }

            connection.HelloCompleted = true;
            return Ok(request, new HelloResult(ControlProtocol.Version, ServerName));
        }

        if (!connection.HelloCompleted)
        {
            return Fail(request, ControlErrors.HelloRequired, "Envie hello antes dos comandos.");
        }

        try
        {
            return request.Command switch
            {
                ControlCommands.GetState => Ok(request, CreateState()),
                ControlCommands.CreateProfile => Run<CreateProfileArgs>(request, a => a.Name is not null, a => ToResult(_profiles.Create(a.Name))),
                ControlCommands.RenameProfile => Run<RenameProfileArgs>(request, a => a.ProfileId != Guid.Empty && a.Name is not null, a => ToResult(_profiles.Rename(a.ProfileId, a.Name))),
                ControlCommands.DeleteProfile => Run<ProfileIdArgs>(request, a => a.ProfileId != Guid.Empty, a => ToResult(_profiles.Delete(a.ProfileId))),
                ControlCommands.SetUnlockPolicy => Run<SetUnlockPolicyArgs>(
                    request,
                    a => a.ProfileId != Guid.Empty && Enum.IsDefined(a.Level),
                    a => ToResult(_profiles.SetUnlockPolicy(a.ProfileId, a.Level, a.NewPassword))),
                ControlCommands.AddApplication => Run<AddApplicationArgs>(
                    request,
                    a => a.ProfileId != Guid.Empty && !string.IsNullOrWhiteSpace(a.ExecutablePath),
                    a => ToResult(_profiles.AddResolvedApplicationRule(a.ProfileId, a.ExecutablePath, a.DisplayName, a.SourceShortcutPath))),
                ControlCommands.RemoveApplication => Run<RemoveRuleArgs>(
                    request,
                    a => a.ProfileId != Guid.Empty && a.RuleId != Guid.Empty,
                    a => ToResult(_profiles.RemoveApplicationRule(a.ProfileId, a.RuleId))),
                ControlCommands.AddWebsite => Run<AddWebsiteArgs>(
                    request,
                    a => a.ProfileId != Guid.Empty && a.Pattern is not null,
                    a => ToResult(_profiles.AddWebsiteRule(a.ProfileId, a.Pattern, a.IncludeSubdomains, a.IsException))),
                ControlCommands.RemoveWebsite => Run<RemoveRuleArgs>(
                    request,
                    a => a.ProfileId != Guid.Empty && a.RuleId != Guid.Empty,
                    a => ToResult(_profiles.RemoveWebsiteRule(a.ProfileId, a.RuleId))),
                ControlCommands.AddSchedule => Run<AddScheduleArgs>(
                    request,
                    a => a.ProfileId != Guid.Empty && IsValidDays(a.Days),
                    a => ToResult(_schedules.Add(a.ProfileId, a.Days, a.Start, a.End))),
                ControlCommands.UpdateSchedule => Run<UpdateScheduleArgs>(
                    request,
                    a => a.ScheduleId != Guid.Empty && IsValidDays(a.Days),
                    a => ToResult(_schedules.Update(a.ScheduleId, a.Days, a.Start, a.End, a.IsEnabled))),
                ControlCommands.SetScheduleEnabled => Run<SetScheduleEnabledArgs>(
                    request,
                    a => a.ScheduleId != Guid.Empty,
                    a => ToResult(_schedules.SetEnabled(a.ScheduleId, a.IsEnabled))),
                ControlCommands.DeleteSchedule => Run<ScheduleIdArgs>(
                    request,
                    a => a.ScheduleId != Guid.Empty,
                    a => ToResult(_schedules.Delete(a.ScheduleId))),
                ControlCommands.StartTimerSession => Run<StartTimerArgs>(
                    request,
                    a => a.ProfileId != Guid.Empty,
                    a =>
                    {
                        var result = _focus.StartTimerSession(a.ProfileId, a.Duration);
                        return new StartSessionCommandResult(result.Error, result.Session?.ToDto());
                    }),
                ControlCommands.RequestUnlock => Run<SessionIdArgs>(
                    request,
                    a => a.SessionId != Guid.Empty,
                    a => new UnlockChallengeResult(_focus.RequestUnlock(a.SessionId))),
                ControlCommands.EndSession => Run<EndSessionArgs>(
                    request,
                    a => a.SessionId != Guid.Empty,
                    a => _focus.TryEndSession(a.SessionId, a.Response)),
                _ => Fail(request, ControlErrors.UnknownCommand, "Comando desconhecido."),
            };
        }
        catch (StorageException ex)
        {
            _logger.LogError(ex, "Falha de armazenamento no comando {Command}.", request.Command);
            return Fail(request, ControlErrors.Storage, ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _logger.LogError(ex, "Falha inesperada no comando {Command}.", request.Command);
            return Fail(request, ControlErrors.Internal, "Falha inesperada no motor; veja o log do serviço.");
        }
    }

    private ControlResponse Run<TArgs>(ControlRequest request, Func<TArgs, bool> isValid, Func<TArgs, object> execute)
        where TArgs : class
    {
        if (!TryRead<TArgs>(request, out var args) || !isValid(args))
        {
            // Os argumentos podem conter senha: não registrar o conteúdo.
            _logger.LogWarning("Argumentos inválidos no comando {Command}.", request.Command);
            return Fail(request, ControlErrors.InvalidArguments, "Argumentos ausentes ou inválidos.");
        }

        return Ok(request, execute(args));
    }

    private static bool TryRead<TArgs>(ControlRequest request, out TArgs args)
        where TArgs : class
    {
        args = null!;
        if (request.Args is not { ValueKind: JsonValueKind.Object } element)
        {
            return false;
        }

        try
        {
            args = element.Deserialize<TArgs>(ControlProtocol.JsonOptions)!;
            return args is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsValidDays(Domain.Schedules.WeekDays days) => (days & ~Domain.Schedules.WeekDays.All) == 0;

    private static ControlResponse Ok<T>(ControlRequest request, T result) => new(request.Id, ControlProtocol.ToElement(result));

    private static ControlResponse Fail(ControlRequest request, string error, string message) => new(request.Id, Error: error, Message: message);

    private static ProfileCommandResult ToResult(ProfileResult result) => new(result.Error, result.Profile?.Id, result.Profile?.Name);

    private static ApplicationCommandResult ToResult(Rules.RuleRegistrationResult result) =>
        new(result.Error, result.Detail, result.Rule?.DisplayName);

    private static WebsiteCommandResult ToResult(WebsiteRuleResult result) =>
        new(result.Error, result.Detail, result.Rule?.Pattern, result.Rule?.IsException ?? false);

    private static ScheduleCommandResult ToResult(ScheduleResult result) => new(result.Error, result.Schedule?.ToDto());

    private void OnStateChanged(object? sender, EventArgs e) => StateChanged?.Invoke(this, EventArgs.Empty);

    private void OnProcessBlocked(object? sender, ProcessBlockedEventArgs e)
    {
        var releasedAt = _focus.ActiveSessions
            .Where(s => s.Rules.Match(e.Rule.ExecutablePath.Value) is not null)
            .Select(s => (DateTimeOffset?)s.EndsAtUtc)
            .Max();
        Raise(ControlEvents.ProcessBlocked, new ProcessBlockedEventDto(e.Rule.Id, e.Rule.DisplayName, e.Result, releasedAt));
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) =>
        Raise(ControlEvents.SessionEnded, new SessionEndedEventDto(e.Session.Id, e.Session.ProfileName, e.Reason, _focus.ActiveSessions.Count));

    private void OnScheduledSessionStarted(object? sender, ScheduledSessionStartedEventArgs e) =>
        Raise(ControlEvents.ScheduledSessionStarted, new ScheduledSessionStartedEventDto(e.Session.ToDto()));

    private void Raise<T>(string name, T data) => EventRaised?.Invoke(this, new ControlEventMessage(name, ControlProtocol.ToElement(data)));

    public void Dispose()
    {
        _focus.StateChanged -= OnStateChanged;
        _profiles.ProfilesChanged -= OnStateChanged;
        _schedules.SchedulesChanged -= OnStateChanged;
        _extension.ConnectionsChanged -= OnStateChanged;
        _focus.ProcessBlocked -= OnProcessBlocked;
        _focus.SessionEnded -= OnSessionEnded;
        _runner.ScheduledSessionStarted -= OnScheduledSessionStarted;
    }
}
