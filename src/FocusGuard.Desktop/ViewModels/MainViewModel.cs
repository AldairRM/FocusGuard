using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Control;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Sessions;
using FocusGuard.Desktop.Services;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Sessions;
using FocusGuard.Infrastructure.Control;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Desktop.ViewModels;

public sealed class NotificationEventArgs(string title, string message, bool isWarning = false) : EventArgs
{
    public string Title { get; } = title;

    public string Message { get; } = message;

    public bool IsWarning { get; } = isWarning;
}

/// <summary>
/// Painel do FocusGuard. Desde a Etapa 4 não contém o motor: mostra o estado enviado pelo serviço e
/// envia comandos pelo pipe (<see cref="ControlClient"/>). As regras de negócio (níveis de
/// desbloqueio, sessão rigorosa) são decididas no serviço; aqui só se desabilitam botões por clareza.
/// Atalhos e a lista de programas abertos são lidos aqui, no contexto do usuário.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public const int MinDurationMinutes = 1;
    public const int MaxDurationMinutes = 24 * 60;
    private const int MaxActivityEntries = 50;
    private static readonly TimeSpan NotificationCooldown = TimeSpan.FromSeconds(10);

    private readonly ControlClient _engine;
    private readonly RuleRegistrationService _registration;
    private readonly IProcessController _processes;
    private readonly TimeProvider _time;
    private readonly IFilePicker _filePicker;
    private readonly IDialogService _dialogs;
    private readonly ILogger<MainViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _countdown;
    private readonly Dictionary<Guid, DateTime> _lastNotificationByRule = [];
    private EngineStateDto? _state;
    private long _lastScheduleRefreshMinute;
    private bool _hasConnectedBefore;

    public MainViewModel(
        ControlClient engine,
        RuleRegistrationService registration,
        IProcessController processes,
        TimeProvider time,
        IFilePicker filePicker,
        IDialogService dialogs,
        ILogger<MainViewModel> logger)
    {
        _engine = engine;
        _registration = registration;
        _processes = processes;
        _time = time;
        _filePicker = filePicker;
        _dialogs = dialogs;
        _logger = logger;
        _dispatcher = Dispatcher.CurrentDispatcher;

        // Timer apenas de exibição; a expiração é decidida pelo motor.
        _countdown = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _countdown.Tick += (_, _) => RefreshCountdown();

        _engine.ConnectionChanged += OnConnectionChanged;
        _engine.StateReceived += OnStateReceived;
        _engine.EventReceived += OnEventReceived;

        RefreshConnection();
        if (_engine.State is { } state)
        {
            ApplyState(state);
        }
    }

    /// <summary>Pedido de notificação ao usuário (exibido pela bandeja).</summary>
    public event EventHandler<NotificationEventArgs>? NotificationRequested;

    public ObservableCollection<ProfileItem> Profiles { get; } = [];

    public ObservableCollection<RuleItem> Rules { get; } = [];

    public ObservableCollection<SessionItem> Sessions { get; } = [];

    public ObservableCollection<ScheduleItem> Schedules { get; } = [];

    public ObservableCollection<WebsiteRuleItem> Websites { get; } = [];

    public ObservableCollection<string> Activity { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProfile), nameof(SelectedProfileName), nameof(TrayStartLabel))]
    private ProfileItem? _selectedProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartSessionLabel), nameof(TrayStartLabel))]
    [NotifyCanExecuteChangedFor(nameof(StartSessionCommand))]
    private int _durationMinutes = 5;

    [ObservableProperty]
    private string? _feedbackMessage;

    [ObservableProperty]
    private bool _isUsingFallbackPolling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _hasActiveSessions;

    [ObservableProperty]
    private bool _isSelectedProfileActive;

    [ObservableProperty]
    private bool _isSelectedProfileLocked;

    [ObservableProperty]
    private string _selectedLevelName = "";

    [ObservableProperty]
    private string _selectedLevelDescription = "";

    [ObservableProperty]
    private string? _selectedProfileNote;

    [ObservableProperty]
    private bool _isExtensionConnected;

    [ObservableProperty]
    private string _extensionStatusText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isEngineConnected;

    /// <summary>Aviso no topo: sem conexão com o serviço ou dados recriados. <c>null</c> = oculto.</summary>
    [ObservableProperty]
    private string? _engineNotice;

    public bool HasSelectedProfile => SelectedProfile is not null;

    public string SelectedProfileName => SelectedProfile?.Name ?? "Nenhum perfil";

    public bool HasRules => Rules.Count > 0;

    public bool HasSchedules => Schedules.Count > 0;

    public bool HasWebsites => Websites.Count > 0;

    public string ProgramsTabHeader => $"Programas ({Rules.Count})";

    public string SitesTabHeader => $"Sites ({Websites.Count})";

    public bool HasSessions => Sessions.Count > 0;

    public string StatusText => !IsEngineConnected && Sessions.Count == 0
        ? "Sem conexão"
        : Sessions.Count switch
        {
            0 => "Inativo",
            1 => "Bloqueio ativo",
            var n => $"{n} sessões ativas",
        };

    public string StartSessionLabel => $"Iniciar sessão ({DurationMinutes} min)";

    public string TrayStartLabel => SelectedProfile is null
        ? StartSessionLabel
        : $"Iniciar sessão: {SelectedProfile.Name} ({DurationMinutes} min)";

    /// <summary>Texto curto para a dica e o menu da bandeja.</summary>
    public string TrayStatusText => !IsEngineConnected
        ? "sem conexão com o serviço"
        : Sessions.Count == 0
            ? "Inativo"
            : string.Join("; ", Sessions.Select(s => $"{s.ProfileName} — {s.RemainingText} restantes"));

    private bool CanEditProfile => IsEngineConnected && HasSelectedProfile;

    // ---------- Perfis ----------

    [RelayCommand(CanExecute = nameof(IsEngineConnected))]
    private async Task NewProfileAsync()
    {
        var name = _dialogs.PromptText("Novo perfil", "Nome do perfil:", "");
        if (name is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.CreateProfileAsync(name);
            if (result.Succeeded)
            {
                await RefreshFromEngineAsync();
                SelectedProfile = Profiles.FirstOrDefault(p => p.Id == result.ProfileId);
                FeedbackMessage = $"Perfil “{result.Name}” criado.";
            }
            else
            {
                FeedbackMessage = Describe(result.Error);
            }
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task RenameProfileAsync()
    {
        var profile = SelectedProfile!;
        var name = _dialogs.PromptText("Renomear perfil", "Novo nome:", profile.Name);
        if (name is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.RenameProfileAsync(profile.Id, name);
            FeedbackMessage = result.Succeeded ? null : Describe(result.Error);
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task DeleteProfileAsync()
    {
        var profile = SelectedProfile!;
        if (!_dialogs.Confirm("Excluir perfil", $"Excluir o perfil “{profile.Name}” com seus programas e rotinas?"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.DeleteProfileAsync(profile.Id);
            FeedbackMessage = result.Succeeded ? $"Perfil “{profile.Name}” excluído." : Describe(result.Error);
        });
    }

    private bool CanChangeUnlockLevel() => CanEditProfile && !IsSelectedProfileLocked;

    [RelayCommand(CanExecute = nameof(CanChangeUnlockLevel))]
    private async Task ChangeUnlockLevelAsync()
    {
        var profile = SelectedProfile!;
        var choice = _dialogs.ChooseUnlockPolicy(profile.Name, profile.Profile.UnlockLevel, profile.Profile.HasPassword);
        if (choice is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            // O serviço gera o hash (PBKDF2, lento de propósito); a senha não fica no painel.
            var result = await _engine.SetUnlockPolicyAsync(profile.Id, choice.Level, choice.NewPassword);
            FeedbackMessage = result.Succeeded
                ? $"Nível de desbloqueio de “{profile.Name}”: {UnlockLevelText.Name(choice.Level)}. Vale a partir da próxima sessão."
                : Describe(result.Error);
        });
    }

    partial void OnSelectedProfileChanged(ProfileItem? value) => RefreshSelectedProfile();

    partial void OnIsSelectedProfileLockedChanged(bool value) => NotifyCommands();

    partial void OnIsSelectedProfileActiveChanged(bool value) => NotifyCommands();

    partial void OnIsEngineConnectedChanged(bool value) => NotifyCommands();

    // ---------- Programas ----------

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private Task AddProgramsAsync() => AddPathsAsync(_filePicker.PickPrograms());

    /// <summary>
    /// Cadastra arquivos selecionados ou arrastados para a janela no perfil selecionado. O atalho é
    /// resolvido aqui (contexto do usuário); o serviço recebe e revalida o executável.
    /// </summary>
    public async Task AddPathsAsync(IEnumerable<string> paths)
    {
        var profile = SelectedProfile;
        if (profile is null || !IsEngineConnected)
        {
            return;
        }

        var messages = new List<string>();
        var added = 0;

        await RunAsync(async () =>
        {
            foreach (var path in paths)
            {
                var local = await Task.Run(() => _registration.CreateRule(path));
                if (!local.Succeeded)
                {
                    messages.Add(Describe(local.Error, local.Detail, local.Rule?.DisplayName, path));
                    continue;
                }

                var rule = local.Rule!;
                var result = await _engine.AddApplicationAsync(profile.Id, rule.ExecutablePath.Value, rule.DisplayName, rule.SourceShortcutPath);
                if (result.Succeeded)
                {
                    added++;
                }
                else
                {
                    messages.Add(Describe(result.Error, result.Detail, result.DisplayName, path));
                }
            }
        });

        if (added > 0)
        {
            var text = added == 1 ? "1 programa adicionado" : $"{added} programas adicionados";
            messages.Insert(0, IsSelectedProfileActive ? $"{text}. Vale a partir da próxima sessão." : $"{text}.");
        }

        if (messages.Count > 0)
        {
            FeedbackMessage = string.Join(Environment.NewLine, messages);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task AddRunningProgramsAsync()
    {
        var profile = SelectedProfile!;
        var registered = profile.Profile.ApplicationRules
            .Select(r => ExecutablePath.TryCreate(r.ExecutablePath, out var path) ? path : null)
            .OfType<ExecutablePath>()
            .ToHashSet();

        var candidates = await Task.Run(() => ProfileService.FindRunningApplications(_processes, _registration, registered.Contains));
        var selected = _dialogs.PickRunningApplications(profile.Name, candidates);
        if (selected.Count > 0)
        {
            await AddPathsAsync(selected);
        }
    }

    private bool CanRemoveRule(RuleItem? item) => item is not null && IsEngineConnected && !IsSelectedProfileLocked;

    [RelayCommand(CanExecute = nameof(CanRemoveRule))]
    private async Task RemoveRuleAsync(RuleItem? item)
    {
        var profile = SelectedProfile;
        if (item is null || profile is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.RemoveApplicationAsync(profile.Id, item.Id);
            FeedbackMessage = result.Succeeded
                ? IsSelectedProfileActive
                    ? $"{item.DisplayName} removido do perfil. A sessão em andamento continua bloqueando-o até o fim."
                    : $"{item.DisplayName} removido."
                : Describe(result.Error);
        });
    }

    // ---------- Sites ----------

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task AddWebsiteAsync()
    {
        var profile = SelectedProfile!;
        var choice = _dialogs.AddWebsite(profile.Name);
        if (choice is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.AddWebsiteAsync(profile.Id, choice.Pattern, choice.IncludeSubdomains, choice.IsException);
            FeedbackMessage = result.Succeeded
                ? $"{(result.IsException ? "Exceção" : "Site")} “{result.Pattern}” adicionado." +
                  (IsSelectedProfileActive ? " Vale a partir da próxima sessão." : "") +
                  (!IsExtensionConnected ? " A extensão do Brave ainda não está conectada (veja o README)." : "")
                : Describe(result);
        });
    }

    private bool CanRemoveWebsite(WebsiteRuleItem? item) =>
        item is not null && IsEngineConnected && !(IsSelectedProfileLocked && !item.IsException);

    [RelayCommand(CanExecute = nameof(CanRemoveWebsite))]
    private async Task RemoveWebsiteAsync(WebsiteRuleItem? item)
    {
        var profile = SelectedProfile;
        if (item is null || profile is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.RemoveWebsiteAsync(profile.Id, item.Id);
            FeedbackMessage = result.Succeeded
                ? IsSelectedProfileActive
                    ? "Site removido do perfil. A sessão em andamento continua com as regras do início."
                    : "Site removido."
                : Describe(result);
        });
    }

    private void RefreshExtensionStatus(int count)
    {
        IsExtensionConnected = count > 0;
        ExtensionStatusText = !IsEngineConnected
            ? "Extensão do Brave: desconhecido (sem conexão com o serviço)"
            : count switch
            {
                0 => "Extensão do Brave: não conectada",
                1 => "Extensão do Brave: conectada",
                _ => $"Extensão do Brave: conectada ({count} conexões)",
            };
    }

    // ---------- Rotinas ----------

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task NewScheduleAsync()
    {
        var profile = SelectedProfile!;
        var choice = _dialogs.EditSchedule(profile.Name, current: null);
        if (choice is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.AddScheduleAsync(profile.Id, choice.Days, choice.Start, choice.End);
            FeedbackMessage = result.Succeeded
                ? $"Rotina criada: {ScheduleText.Days(choice.Days)}, {ScheduleText.Interval(result.Schedule!.ToDomain())}."
                    + (!profile.Profile.HasBlockingRules ? " Adicione programas ou sites ao perfil para que ela bloqueie algo." : "")
                : Describe(result.Error);
        });
    }

    private bool CanEditSchedule(ScheduleItem? item) => item is not null && IsEngineConnected && !IsSelectedProfileLocked;

    [RelayCommand(CanExecute = nameof(CanEditSchedule))]
    private async Task EditScheduleAsync(ScheduleItem? item)
    {
        var profile = SelectedProfile;
        if (item is null || profile is null)
        {
            return;
        }

        var choice = _dialogs.EditSchedule(profile.Name, item.Schedule);
        if (choice is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.UpdateScheduleAsync(item.Id, choice.Days, choice.Start, choice.End, choice.IsEnabled);
            FeedbackMessage = result.Succeeded ? "Rotina alterada." + RunningOccurrenceNote(item) : Describe(result.Error);
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditSchedule))]
    private async Task ToggleScheduleAsync(ScheduleItem? item)
    {
        if (item is null)
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.SetScheduleEnabledAsync(item.Id, !item.IsEnabled);
            FeedbackMessage = result.Succeeded
                ? (item.IsEnabled ? "Rotina desativada." : "Rotina ativada.") + RunningOccurrenceNote(item)
                : Describe(result.Error);
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditSchedule))]
    private async Task DeleteScheduleAsync(ScheduleItem? item)
    {
        if (item is null || !_dialogs.Confirm("Excluir rotina", $"Excluir a rotina {item.DaysText}, {item.IntervalText}?"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            var result = await _engine.DeleteScheduleAsync(item.Id);
            FeedbackMessage = result.Succeeded ? "Rotina excluída." + RunningOccurrenceNote(item) : Describe(result.Error);
        });
    }

    /// <summary>A sessão de rotina em andamento usa o snapshot: mudanças valem para as próximas ocorrências.</summary>
    private string RunningOccurrenceNote(ScheduleItem item) =>
        Sessions.Any(s => s.Session.ScheduleId == item.Id)
            ? " A sessão desta rotina em andamento continua até o horário previsto."
            : "";

    private void RefreshSchedules()
    {
        var now = _time.GetUtcNow();
        _lastScheduleRefreshMinute = now.ToUnixTimeSeconds() / 60;
        Schedules.Clear();

        if (SelectedProfile is { } profile && _state is { } state)
        {
            foreach (var schedule in state.Schedules.Where(s => s.ProfileId == profile.Id))
            {
                Schedules.Add(new ScheduleItem(schedule.ToDomain(), now, _time.LocalTimeZone));
            }
        }

        OnPropertyChanged(nameof(HasSchedules));
    }

    // ---------- Sessões ----------

    [RelayCommand]
    private void SetDuration(string? minutes)
    {
        if (int.TryParse(minutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            DurationMinutes = value;
        }
    }

    private bool CanStartSession() =>
        IsEngineConnected
        && SelectedProfile is { } profile
        && !IsSelectedProfileActive
        && profile.Profile.HasBlockingRules
        && DurationMinutes is >= MinDurationMinutes and <= MaxDurationMinutes;

    [RelayCommand(CanExecute = nameof(CanStartSession))]
    private async Task StartSessionAsync()
    {
        var profile = SelectedProfile!;
        var minutes = DurationMinutes;
        await RunAsync(async () =>
        {
            var result = await _engine.StartTimerSessionAsync(profile.Id, TimeSpan.FromMinutes(minutes));
            if (!result.Succeeded)
            {
                FeedbackMessage = Describe(result.Error);
                return;
            }

            var session = result.Session!;
            FeedbackMessage = null;
            var sites = session.WebsiteRules.Count(r => !r.IsException);
            AddActivity($"Sessão “{session.ProfileName}” iniciada por {minutes} min ({session.ApplicationRules.Count} programa(s), {sites} site(s), nível {UnlockLevelText.Name(session.UnlockLevel)}).");
            NotificationRequested?.Invoke(this, new NotificationEventArgs(
                "Sessão de foco iniciada",
                $"{session.ProfileName}: {session.ApplicationRules.Count} programa(s) e {sites} site(s) bloqueados até {session.EndsAtUtc.ToLocalTime():HH:mm}."));
        });
    }

    [RelayCommand]
    private void EndSession(SessionItem? item)
    {
        var session = item?.Session;
        if (session is null)
        {
            return;
        }

        if (!session.AllowsEarlyEnd)
        {
            _dialogs.ShowMessage(
                "Sessão rigorosa",
                $"A sessão “{session.ProfileName}” é rigorosa e não pode ser encerrada antes do fim ({session.EndsAtUtc.ToLocalTime():HH:mm}).");
            return;
        }

        _dialogs.RunUnlock(_engine, session);
    }

    // ---------- Eventos do motor ----------

    private void OnConnectionChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(RefreshConnection);

    private void OnStateReceived(object? sender, EngineStateDto state) => _dispatcher.BeginInvoke(() => ApplyState(state));

    private void OnEventReceived(object? sender, ControlEventMessage e) => _dispatcher.BeginInvoke(() =>
    {
        try
        {
            switch (e.Event)
            {
                case ControlEvents.SessionEnded when e.Data.Deserialize<SessionEndedEventDto>(ControlProtocol.JsonOptions) is { } ended:
                    ReportSessionEnded(ended);
                    break;

                case ControlEvents.ProcessBlocked when e.Data.Deserialize<ProcessBlockedEventDto>(ControlProtocol.JsonOptions) is { } blocked:
                    ReportProcessBlocked(blocked);
                    break;

                case ControlEvents.ScheduledSessionStarted when e.Data.Deserialize<ScheduledSessionStartedEventDto>(ControlProtocol.JsonOptions) is { } started:
                    var session = started.Session;
                    var text = $"{session.ProfileName}: {session.ApplicationRules.Count} programa(s) bloqueado(s) até {session.EndsAtUtc.ToLocalTime():HH:mm}.";
                    AddActivity($"Rotina iniciada. {text}");
                    NotificationRequested?.Invoke(this, new NotificationEventArgs("Rotina de foco iniciada", text));
                    break;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Evento do motor inválido ignorado.");
        }
    });

    private void RefreshConnection()
    {
        var connected = _engine.IsConnected;
        var changed = connected != IsEngineConnected;
        IsEngineConnected = connected;

        if (connected)
        {
            EngineNotice = _state?.StorageNotice;
            if (changed)
            {
                AddActivity(_hasConnectedBefore ? "Conexão com o serviço FocusGuard restabelecida." : "Conectado ao serviço FocusGuard.");
                _hasConnectedBefore = true;
            }
        }
        else
        {
            EngineNotice = (_engine.ConnectionProblem ?? "Conectando ao serviço FocusGuard…") +
                " O bloqueio é feito pelo serviço, mesmo com este painel fechado; sem ele, nada é bloqueado. Veja o README (seção Serviço).";
            if (changed && _hasConnectedBefore)
            {
                AddActivity("Conexão com o serviço FocusGuard perdida; tentando reconectar.");
            }
        }

        RefreshExtensionStatus(_state?.ExtensionConnections ?? 0);
        OnPropertyChanged(nameof(TrayStatusText));
    }

    private void ReportSessionEnded(SessionEndedEventDto e)
    {
        var message = e.Reason == SessionEndReason.Expired
            ? $"Sessão “{e.ProfileName}” concluída."
            : $"Sessão “{e.ProfileName}” encerrada antes do fim.";
        message += e.RemainingSessions == 0 ? " Os programas foram liberados." : " Programas de outras sessões ativas continuam bloqueados.";

        AddActivity(message);
        NotificationRequested?.Invoke(this, new NotificationEventArgs("FocusGuard", message));
    }

    private void ReportProcessBlocked(ProcessBlockedEventDto e)
    {
        var name = e.DisplayName;
        var (message, warning) = e.Result switch
        {
            TerminationResult.Terminated => ($"{name} foi encerrado (bloqueado nesta sessão).", false),
            TerminationResult.AccessDenied => ($"Não foi possível encerrar {name}: acesso negado.", true),
            _ => ($"Não foi possível encerrar {name} ({e.Result}).", true),
        };

        AddActivity(message);

        var now = DateTime.UtcNow;
        if (_lastNotificationByRule.TryGetValue(e.RuleId, out var last) && now - last < NotificationCooldown)
        {
            return;
        }

        _lastNotificationByRule[e.RuleId] = now;
        var suffix = e.ReleasedAtUtc is { } released ? $" Liberado às {released.ToLocalTime():HH:mm}." : "";
        NotificationRequested?.Invoke(this, new NotificationEventArgs("Programa bloqueado", message + suffix, warning));
    }

    // ---------- Atualização ----------

    private async Task RefreshFromEngineAsync() => ApplyState(await _engine.GetStateAsync());

    private void ApplyState(EngineStateDto state)
    {
        var first = _state is null;
        _state = state;

        var sessions = state.Sessions;
        var activeProfiles = sessions.Select(s => s.ProfileId).ToHashSet();
        var profiles = state.Profiles;

        if (profiles.Select(p => p.Id).SequenceEqual(Profiles.Select(p => p.Id)))
        {
            foreach (var (item, profile) in Profiles.Zip(profiles))
            {
                item.Profile = profile;
                item.HasActiveSession = activeProfiles.Contains(profile.Id);
            }
        }
        else
        {
            var selectedId = SelectedProfile?.Id;
            Profiles.Clear();
            foreach (var profile in profiles)
            {
                Profiles.Add(new ProfileItem(profile, activeProfiles.Contains(profile.Id)));
            }

            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == selectedId) ?? Profiles.FirstOrDefault();
        }

        if (!sessions.Select(s => (s.Id, s.EndsAtUtc)).SequenceEqual(Sessions.Select(s => (s.Id, s.Session.EndsAtUtc))))
        {
            Sessions.Clear();
            foreach (var session in sessions)
            {
                Sessions.Add(new SessionItem(session));
            }

            OnPropertyChanged(nameof(HasSessions));
            OnPropertyChanged(nameof(StatusText));
        }

        if (first && sessions.Count > 0)
        {
            foreach (var session in sessions)
            {
                AddActivity($"Sessão “{session.ProfileName}” ativa no serviço; termina às {session.EndsAtUtc.ToLocalTime():HH:mm}.");
            }
        }

        HasActiveSessions = Sessions.Count > 0;
        if (HasActiveSessions)
        {
            _countdown.Start();
        }
        else
        {
            _countdown.Stop();
            _lastNotificationByRule.Clear();
        }

        IsUsingFallbackPolling = state.IsUsingFallbackPolling;
        if (IsEngineConnected)
        {
            EngineNotice = state.StorageNotice;
        }

        RefreshExtensionStatus(state.ExtensionConnections);
        RefreshSelectedProfile();
        RefreshCountdown();
    }

    private void RefreshSelectedProfile()
    {
        var item = SelectedProfile;
        var rules = item?.Profile.ApplicationRules ?? [];
        if (!rules.Select(r => r.Id).SequenceEqual(Rules.Select(r => r.Id)))
        {
            Rules.Clear();
            foreach (var rule in rules)
            {
                Rules.Add(new RuleItem(rule));
            }

            OnPropertyChanged(nameof(HasRules));
            OnPropertyChanged(nameof(ProgramsTabHeader));
        }

        var websites = item?.Profile.WebsiteRules ?? [];
        if (!websites.Select(r => r.Id).SequenceEqual(Websites.Select(r => r.Id)))
        {
            Websites.Clear();
            foreach (var rule in websites)
            {
                Websites.Add(new WebsiteRuleItem(rule.ToDomain()));
            }

            OnPropertyChanged(nameof(HasWebsites));
            OnPropertyChanged(nameof(SitesTabHeader));
        }

        var session = item is null ? null : Sessions.FirstOrDefault(s => s.Session.ProfileId == item.Id)?.Session;
        IsSelectedProfileActive = session is not null;
        IsSelectedProfileLocked = session?.UnlockLevel == UnlockLevel.Strict;

        var level = item?.Profile.UnlockLevel ?? UnlockLevel.Normal;
        SelectedLevelName = UnlockLevelText.Name(level);
        SelectedLevelDescription = UnlockLevelText.Description(level);
        SelectedProfileNote = session switch
        {
            null => null,
            { UnlockLevel: UnlockLevel.Strict } =>
                $"Sessão rigorosa ativa até {session.EndsAtUtc.ToLocalTime():HH:mm}: não é possível remover programas nem reduzir o nível. Novos programas valem para a próxima sessão.",
            _ => $"Sessão ativa até {session.EndsAtUtc.ToLocalTime():HH:mm}. Alterações neste perfil valem a partir da próxima sessão.",
        };

        RefreshSchedules();

        OnPropertyChanged(nameof(SelectedProfileName));
        OnPropertyChanged(nameof(TrayStartLabel));
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        NewProfileCommand.NotifyCanExecuteChanged();
        RenameProfileCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();
        ChangeUnlockLevelCommand.NotifyCanExecuteChanged();
        AddProgramsCommand.NotifyCanExecuteChanged();
        AddRunningProgramsCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
        AddWebsiteCommand.NotifyCanExecuteChanged();
        RemoveWebsiteCommand.NotifyCanExecuteChanged();
        NewScheduleCommand.NotifyCanExecuteChanged();
        EditScheduleCommand.NotifyCanExecuteChanged();
        ToggleScheduleCommand.NotifyCanExecuteChanged();
        DeleteScheduleCommand.NotifyCanExecuteChanged();
        StartSessionCommand.NotifyCanExecuteChanged();
    }

    private void RefreshCountdown()
    {
        var now = _time.GetUtcNow();
        foreach (var session in Sessions)
        {
            session.Tick(now);
        }

        OnPropertyChanged(nameof(TrayStatusText));

        // "Próxima: …" e "Em andamento até …" mudam com o tempo.
        if (now.ToUnixTimeSeconds() / 60 != _lastScheduleRefreshMinute)
        {
            RefreshSchedules();
        }
    }

    private void AddActivity(string message)
    {
        Activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (Activity.Count > MaxActivityEntries)
        {
            Activity.RemoveAt(Activity.Count - 1);
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (EngineUnavailableException ex)
        {
            FeedbackMessage = $"{ex.Message} Tente de novo quando o serviço estiver conectado.";
        }
        catch (ControlCommandException ex)
        {
            _logger.LogWarning(ex, "Comando recusado pelo motor ({Code}).", ex.Code);
            FeedbackMessage = ex.Code == ControlErrors.Storage
                ? $"O serviço não conseguiu salvar ou ler os dados. {ex.Message}"
                : $"O serviço recusou o pedido: {ex.Message}";
        }
    }

    // ---------- Mensagens ----------

    private static string Describe(ProfileError error) => error switch
    {
        ProfileError.NotFound => "O perfil (ou o item) não existe mais.",
        ProfileError.InvalidName => "Informe um nome de até 60 caracteres.",
        ProfileError.DuplicateName => "Já existe um perfil com esse nome.",
        ProfileError.PasswordRequired => "O nível Protegido exige uma senha.",
        ProfileError.PasswordTooShort => "A senha deve ter pelo menos 6 caracteres.",
        ProfileError.BlockedByStrictSession => "Há uma sessão rigorosa ativa neste perfil: alterações que enfraquecem o bloqueio ficam bloqueadas até o fim.",
        ProfileError.HasActiveSession => "Este perfil tem uma sessão ativa. Aguarde o fim ou encerre a sessão antes de excluí-lo.",
        ProfileError.LastProfile => "É preciso manter pelo menos um perfil.",
        _ => error.ToString(),
    };

    private static string Describe(WebsiteCommandResult result) => result.Error switch
    {
        WebsiteRuleError.ProfileNotFound => "O perfil não existe mais.",
        WebsiteRuleError.RuleNotFound => "O site não está mais no perfil.",
        WebsiteRuleError.InvalidPattern => result.Detail ?? "Endereço inválido.",
        WebsiteRuleError.AlreadyRegistered => $"“{result.Pattern}” já está neste perfil.",
        WebsiteRuleError.BlockedByStrictSession =>
            "Há uma sessão rigorosa ativa neste perfil: criar exceções ou remover sites bloqueados fica bloqueado até o fim.",
        _ => result.Error.ToString(),
    };

    private static string Describe(ScheduleError error) => error switch
    {
        ScheduleError.NotFound => "A rotina não existe mais.",
        ScheduleError.ProfileNotFound => "O perfil não existe mais.",
        ScheduleError.NoDays => "Marque pelo menos um dia.",
        ScheduleError.InvalidTimes => "O início e o fim precisam ser diferentes.",
        ScheduleError.BlockedByStrictSession =>
            "Há uma sessão rigorosa ativa neste perfil: editar, desativar ou excluir rotinas fica bloqueado até o fim. Criar novas rotinas continua permitido.",
        _ => error.ToString(),
    };

    private static string Describe(StartSessionError error) => error switch
    {
        StartSessionError.ProfileNotFound => "O perfil não existe mais.",
        StartSessionError.NoRules => "Adicione pelo menos um programa ou site bloqueado ao perfil.",
        StartSessionError.InvalidDuration => $"A duração deve estar entre {MinDurationMinutes} e {MaxDurationMinutes} minutos.",
        StartSessionError.AlreadyActive => "Este perfil já tem uma sessão ativa (manual ou de rotina).",
        _ => error.ToString(),
    };

    private static string Describe(RuleRegistrationError error, string? detail, string? displayName, string path)
    {
        var file = Path.GetFileName(path);
        return error switch
        {
            RuleRegistrationError.UnsupportedFileType when path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) =>
                $"“{file}” é um atalho de internet (ex.: jogos da Steam). Cadastre o executável do programa.",
            RuleRegistrationError.UnsupportedFileType => $"“{file}” não é um executável (.exe) nem um atalho (.lnk).",
            RuleRegistrationError.FileNotFound => $"Arquivo não encontrado: {detail ?? path}",
            RuleRegistrationError.InvalidShortcut => $"O atalho “{file}” está corrompido ou não pôde ser lido.",
            RuleRegistrationError.ShortcutWithoutExecutable =>
                $"O atalho “{file}” não aponta para um .exe (apps da Microsoft Store ainda não são suportados).",
            RuleRegistrationError.ProtectedExecutable =>
                $"“{Path.GetFileName(detail ?? path)}” é essencial ao Windows ou ao FocusGuard e não pode ser bloqueado.",
            RuleRegistrationError.AlreadyRegistered => $"{displayName ?? file} já está neste perfil.",
            RuleRegistrationError.ProfileNotFound => "O perfil não existe mais.",
            _ => $"Caminho inválido: {path}",
        };
    }

    public void Dispose()
    {
        _countdown.Stop();
        _engine.ConnectionChanged -= OnConnectionChanged;
        _engine.StateReceived -= OnStateReceived;
        _engine.EventReceived -= OnEventReceived;
    }
}
