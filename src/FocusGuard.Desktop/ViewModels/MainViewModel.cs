using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Sessions;
using FocusGuard.Desktop.Services;
using FocusGuard.Infrastructure.Web;
using FocusGuard.Domain.Sessions;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Desktop.ViewModels;

public sealed class NotificationEventArgs(string title, string message, bool isWarning = false) : EventArgs
{
    public string Title { get; } = title;

    public string Message { get; } = message;

    public bool IsWarning { get; } = isWarning;
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public const int MinDurationMinutes = 1;
    public const int MaxDurationMinutes = 24 * 60;
    private const int MaxActivityEntries = 50;
    private static readonly TimeSpan NotificationCooldown = TimeSpan.FromSeconds(10);

    private readonly FocusService _focus;
    private readonly ProfileService _profiles;
    private readonly ScheduleService _schedules;
    private readonly ScheduleRunner _runner;
    private readonly TimeProvider _time;
    private readonly WebPipeServer _web;
    private readonly IFilePicker _filePicker;
    private readonly IDialogService _dialogs;
    private readonly ILogger<MainViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _countdown;
    private readonly Dictionary<Guid, DateTime> _lastNotificationByRule = [];
    private long _lastScheduleRefreshMinute;

    public MainViewModel(
        FocusService focus,
        ProfileService profiles,
        ScheduleService schedules,
        ScheduleRunner runner,
        TimeProvider time,
        WebPipeServer web,
        IFilePicker filePicker,
        IDialogService dialogs,
        ILogger<MainViewModel> logger)
    {
        _focus = focus;
        _profiles = profiles;
        _schedules = schedules;
        _runner = runner;
        _time = time;
        _web = web;
        _filePicker = filePicker;
        _dialogs = dialogs;
        _logger = logger;
        _dispatcher = Dispatcher.CurrentDispatcher;

        // Timer apenas de exibição; a expiração é decidida pelo motor.
        _countdown = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _countdown.Tick += (_, _) => RefreshCountdown();

        _focus.StateChanged += OnStateChanged;
        _focus.ProcessBlocked += OnProcessBlocked;
        _focus.SessionEnded += OnSessionEnded;
        _profiles.ProfilesChanged += OnStateChanged;
        _schedules.SchedulesChanged += OnStateChanged;
        _runner.ScheduledSessionStarted += OnScheduledSessionStarted;
        _web.ConnectionsChanged += OnWebConnectionsChanged;

        RefreshAll();
        RefreshExtensionStatus();
        SelectedProfile = Profiles.FirstOrDefault();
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
    [NotifyCanExecuteChangedFor(
        nameof(RenameProfileCommand), nameof(DeleteProfileCommand), nameof(ChangeUnlockLevelCommand),
        nameof(AddProgramsCommand), nameof(AddRunningProgramsCommand), nameof(StartSessionCommand), nameof(NewScheduleCommand), nameof(AddWebsiteCommand))]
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
    [NotifyCanExecuteChangedFor(nameof(StartSessionCommand))]
    private bool _isSelectedProfileActive;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(
        nameof(RemoveRuleCommand), nameof(ChangeUnlockLevelCommand), nameof(RemoveWebsiteCommand),
        nameof(EditScheduleCommand), nameof(ToggleScheduleCommand), nameof(DeleteScheduleCommand))]
    private bool _isSelectedProfileLocked;

    [ObservableProperty]
    private string _selectedLevelName = "";

    [ObservableProperty]
    private string _selectedLevelDescription = "";

    [ObservableProperty]
    private string? _selectedProfileNote;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isExtensionConnected;

    [ObservableProperty]
    private string _extensionStatusText = "";

    public bool HasSelectedProfile => SelectedProfile is not null;

    public string SelectedProfileName => SelectedProfile?.Name ?? "Nenhum perfil";

    public bool HasRules => Rules.Count > 0;

    public bool HasSchedules => Schedules.Count > 0;

    public bool HasWebsites => Websites.Count > 0;

    public string ProgramsTabHeader => $"Programas ({Rules.Count})";

    public string SitesTabHeader => $"Sites ({Websites.Count})";

    public bool HasSessions => Sessions.Count > 0;

    public string StatusText => Sessions.Count switch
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
    public string TrayStatusText => Sessions.Count == 0
        ? "Inativo"
        : string.Join("; ", Sessions.Select(s => $"{s.ProfileName} — {s.RemainingText} restantes"));

    /// <summary>Sessões que impedem sair do FocusGuard (nível acima de Normal).</summary>
    public IReadOnlyList<FocusSession> SessionsBlockingExit =>
        [.. _focus.ActiveSessions.Where(s => s.UnlockPolicy.Level != UnlockLevel.Normal)];

    public IReadOnlyList<FocusSession> ActiveSessions => _focus.ActiveSessions;

    // ---------- Perfis ----------

    [RelayCommand]
    private void NewProfile()
    {
        var name = _dialogs.PromptText("Novo perfil", "Nome do perfil:", "");
        if (name is null)
        {
            return;
        }

        TryRun(() =>
        {
            var result = _profiles.Create(name);
            if (result.Succeeded)
            {
                RefreshAll();
                SelectedProfile = Profiles.FirstOrDefault(p => p.Id == result.Profile!.Id);
                FeedbackMessage = $"Perfil “{result.Profile!.Name}” criado.";
            }
            else
            {
                FeedbackMessage = Describe(result.Error);
            }
        });
    }

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    private void RenameProfile()
    {
        var profile = SelectedProfile!;
        var name = _dialogs.PromptText("Renomear perfil", "Novo nome:", profile.Name);
        if (name is null)
        {
            return;
        }

        TryRun(() =>
        {
            var result = _profiles.Rename(profile.Id, name);
            FeedbackMessage = result.Succeeded ? null : Describe(result.Error);
        });
    }

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    private void DeleteProfile()
    {
        var profile = SelectedProfile!;
        if (!_dialogs.Confirm("Excluir perfil", $"Excluir o perfil “{profile.Name}” com seus programas e rotinas?"))
        {
            return;
        }

        TryRun(() =>
        {
            var result = _profiles.Delete(profile.Id);
            if (result.Succeeded)
            {
                FeedbackMessage = $"Perfil “{profile.Name}” excluído.";
                RefreshAll();
                SelectedProfile = Profiles.FirstOrDefault();
            }
            else
            {
                FeedbackMessage = Describe(result.Error);
            }
        });
    }

    private bool CanChangeUnlockLevel() => HasSelectedProfile && !IsSelectedProfileLocked && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanChangeUnlockLevel))]
    private async Task ChangeUnlockLevelAsync()
    {
        var profile = SelectedProfile!;
        var choice = _dialogs.ChooseUnlockPolicy(profile.Name, profile.Profile.UnlockPolicy);
        if (choice is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            // PBKDF2 é lento de propósito: fora da thread de UI.
            var result = await Task.Run(() => _profiles.SetUnlockPolicy(profile.Id, choice.Level, choice.NewPassword));
            FeedbackMessage = result.Succeeded
                ? $"Nível de desbloqueio de “{profile.Name}”: {UnlockLevelText.Name(choice.Level)}. Vale a partir da próxima sessão."
                : Describe(result.Error);
        }
        catch (StorageException ex)
        {
            ReportStorageError(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnIsBusyChanged(bool value) => ChangeUnlockLevelCommand.NotifyCanExecuteChanged();

    partial void OnSelectedProfileChanged(ProfileItem? value) => RefreshSelectedProfile();

    // ---------- Programas ----------

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    private void AddPrograms() => AddPaths(_filePicker.PickPrograms());

    /// <summary>Cadastra arquivos selecionados ou arrastados para a janela no perfil selecionado.</summary>
    public void AddPaths(IEnumerable<string> paths)
    {
        var profile = SelectedProfile;
        if (profile is null)
        {
            return;
        }

        var messages = new List<string>();
        var added = 0;

        TryRun(() =>
        {
            foreach (var path in paths)
            {
                var result = _profiles.AddApplicationRule(profile.Id, path);
                if (result.Succeeded)
                {
                    added++;
                }
                else
                {
                    messages.Add(Describe(result, path));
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

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    private async Task AddRunningProgramsAsync()
    {
        var profile = SelectedProfile!;
        IReadOnlyList<RunningApplicationCandidate> candidates;
        try
        {
            candidates = await Task.Run(() => _profiles.GetRunningApplications(profile.Id));
        }
        catch (StorageException ex)
        {
            ReportStorageError(ex);
            return;
        }

        var selected = _dialogs.PickRunningApplications(profile.Name, candidates);
        if (selected.Count > 0)
        {
            AddPaths(selected);
        }
    }

    private bool CanRemoveRule(RuleItem? item) => item is not null && !IsSelectedProfileLocked;

    [RelayCommand(CanExecute = nameof(CanRemoveRule))]
    private void RemoveRule(RuleItem? item)
    {
        var profile = SelectedProfile;
        if (item is null || profile is null)
        {
            return;
        }

        TryRun(() =>
        {
            var result = _profiles.RemoveApplicationRule(profile.Id, item.Id);
            FeedbackMessage = result.Succeeded
                ? IsSelectedProfileActive
                    ? $"{item.DisplayName} removido do perfil. A sessão em andamento continua bloqueando-o até o fim."
                    : $"{item.DisplayName} removido."
                : Describe(result.Error);
        });
    }

    // ---------- Sites ----------

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    private void AddWebsite()
    {
        var profile = SelectedProfile!;
        var choice = _dialogs.AddWebsite(profile.Name);
        if (choice is null)
        {
            return;
        }

        TryRun(() =>
        {
            var result = _profiles.AddWebsiteRule(profile.Id, choice.Pattern, choice.IncludeSubdomains, choice.IsException);
            FeedbackMessage = result.Succeeded
                ? $"{(result.Rule!.IsException ? "Exceção" : "Site")} “{result.Rule.Pattern}” adicionado." +
                  (IsSelectedProfileActive ? " Vale a partir da próxima sessão." : "") +
                  (_web.ConnectedClients == 0 ? " A extensão do Brave ainda não está conectada (veja o README)." : "")
                : Describe(result);
        });
    }

    private bool CanRemoveWebsite(WebsiteRuleItem? item) => item is not null && !(IsSelectedProfileLocked && !item.IsException);

    [RelayCommand(CanExecute = nameof(CanRemoveWebsite))]
    private void RemoveWebsite(WebsiteRuleItem? item)
    {
        var profile = SelectedProfile;
        if (item is null || profile is null)
        {
            return;
        }

        TryRun(() =>
        {
            var result = _profiles.RemoveWebsiteRule(profile.Id, item.Id);
            FeedbackMessage = result.Succeeded
                ? IsSelectedProfileActive
                    ? "Site removido do perfil. A sessão em andamento continua com as regras do início."
                    : "Site removido."
                : Describe(result);
        });
    }

    private void OnWebConnectionsChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(RefreshExtensionStatus);

    private void RefreshExtensionStatus()
    {
        var count = _web.ConnectedClients;
        IsExtensionConnected = count > 0;
        ExtensionStatusText = count switch
        {
            0 => "Extensão do Brave: não conectada",
            1 => "Extensão do Brave: conectada",
            _ => $"Extensão do Brave: conectada ({count} conexões)",
        };
    }

    // ---------- Rotinas ----------

    [RelayCommand(CanExecute = nameof(HasSelectedProfile))]
    private void NewSchedule()
    {
        var profile = SelectedProfile!;
        var choice = _dialogs.EditSchedule(profile.Name, current: null);
        if (choice is null)
        {
            return;
        }

        TryRun(() =>
        {
            var result = _schedules.Add(profile.Id, choice.Days, choice.Start, choice.End);
            FeedbackMessage = result.Succeeded
                ? $"Rotina criada: {ScheduleText.Days(choice.Days)}, {ScheduleText.Interval(result.Schedule!)}."
                    + (!profile.Profile.HasBlockingRules ? " Adicione programas ou sites ao perfil para que ela bloqueie algo." : "")
                : Describe(result.Error);
        });
    }

    private bool CanEditSchedule(ScheduleItem? item) => item is not null && !IsSelectedProfileLocked;

    [RelayCommand(CanExecute = nameof(CanEditSchedule))]
    private void EditSchedule(ScheduleItem? item)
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

        TryRun(() =>
        {
            var result = _schedules.Update(item.Id, choice.Days, choice.Start, choice.End, choice.IsEnabled);
            FeedbackMessage = result.Succeeded ? "Rotina alterada." + RunningOccurrenceNote(item) : Describe(result.Error);
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditSchedule))]
    private void ToggleSchedule(ScheduleItem? item)
    {
        if (item is null)
        {
            return;
        }

        TryRun(() =>
        {
            var result = _schedules.SetEnabled(item.Id, !item.IsEnabled);
            FeedbackMessage = result.Succeeded
                ? (item.IsEnabled ? "Rotina desativada." : "Rotina ativada.") + RunningOccurrenceNote(item)
                : Describe(result.Error);
        });
    }

    [RelayCommand(CanExecute = nameof(CanEditSchedule))]
    private void DeleteSchedule(ScheduleItem? item)
    {
        if (item is null || !_dialogs.Confirm("Excluir rotina", $"Excluir a rotina {item.DaysText}, {item.IntervalText}?"))
        {
            return;
        }

        TryRun(() =>
        {
            var result = _schedules.Delete(item.Id);
            FeedbackMessage = result.Succeeded ? "Rotina excluída." + RunningOccurrenceNote(item) : Describe(result.Error);
        });
    }

    /// <summary>A sessão de rotina em andamento usa o snapshot: mudanças valem para as próximas ocorrências.</summary>
    private string RunningOccurrenceNote(ScheduleItem item) =>
        _focus.ActiveSessions.Any(s => s.Schedule?.ScheduleId == item.Id)
            ? " A sessão desta rotina em andamento continua até o horário previsto."
            : "";

    private void OnScheduledSessionStarted(object? sender, ScheduledSessionStartedEventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        var session = e.Session;
        var text = $"{session.ProfileName}: {session.Rules.Rules.Count} programa(s) bloqueado(s) até {session.EndsAtUtc.ToLocalTime():HH:mm}.";
        AddActivity($"Rotina iniciada. {text}");
        NotificationRequested?.Invoke(this, new NotificationEventArgs("Rotina de foco iniciada", text));
    });

    private void RefreshSchedules()
    {
        var now = _time.GetUtcNow();
        _lastScheduleRefreshMinute = now.ToUnixTimeSeconds() / 60;
        Schedules.Clear();

        if (SelectedProfile is { } profile)
        {
            try
            {
                foreach (var schedule in _schedules.GetForProfile(profile.Id))
                {
                    Schedules.Add(new ScheduleItem(schedule, now, _time.LocalTimeZone));
                }
            }
            catch (StorageException ex)
            {
                ReportStorageError(ex);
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
        SelectedProfile is { } profile
        && !IsSelectedProfileActive
        && profile.Profile.HasBlockingRules
        && DurationMinutes is >= MinDurationMinutes and <= MaxDurationMinutes;

    [RelayCommand(CanExecute = nameof(CanStartSession))]
    private void StartSession()
    {
        var profile = SelectedProfile!;
        TryRun(() =>
        {
            var result = _focus.StartTimerSession(profile.Id, TimeSpan.FromMinutes(DurationMinutes));
            if (!result.Succeeded)
            {
                FeedbackMessage = Describe(result.Error);
                return;
            }

            var session = result.Session!;
            FeedbackMessage = null;
            var sites = session.WebsiteRules.Count(r => !r.IsException);
            AddActivity($"Sessão “{session.ProfileName}” iniciada por {DurationMinutes} min ({session.Rules.Rules.Count} programa(s), {sites} site(s), nível {UnlockLevelText.Name(session.UnlockPolicy.Level)}).");
            NotificationRequested?.Invoke(this, new NotificationEventArgs(
                "Sessão de foco iniciada",
                $"{session.ProfileName}: {session.Rules.Rules.Count} programa(s) e {sites} site(s) bloqueados até {session.EndsAtUtc.ToLocalTime():HH:mm}."));
        });
    }

    [RelayCommand]
    private void EndSession(SessionItem? item)
    {
        var session = item is null ? null : _focus.FindSession(item.Id);
        if (session is null)
        {
            return;
        }

        if (!session.UnlockPolicy.AllowsEarlyEnd)
        {
            _dialogs.ShowMessage(
                "Sessão rigorosa",
                $"A sessão “{session.ProfileName}” é rigorosa e não pode ser encerrada antes do fim ({session.EndsAtUtc.ToLocalTime():HH:mm}).");
            return;
        }

        _dialogs.RunUnlock(_focus, session);
    }

    /// <summary>Notifica restauração de sessões ao abrir o app.</summary>
    public void ReportRestoredSessions(IReadOnlyList<FocusSession> restored)
    {
        if (restored.Count == 0)
        {
            return;
        }

        foreach (var session in restored)
        {
            AddActivity($"Sessão “{session.ProfileName}” retomada; termina às {session.EndsAtUtc.ToLocalTime():HH:mm}.");
        }

        NotificationRequested?.Invoke(this, new NotificationEventArgs(
            "Sessões retomadas",
            restored.Count == 1 ? "1 sessão de foco continua ativa." : $"{restored.Count} sessões de foco continuam ativas."));
    }

    // ---------- Eventos do motor ----------

    private void OnStateChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(RefreshAll);

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        var message = e.Reason == SessionEndReason.Expired
            ? $"Sessão “{e.Session.ProfileName}” concluída."
            : $"Sessão “{e.Session.ProfileName}” encerrada antes do fim.";
        var remaining = _focus.ActiveSessions.Count;
        message += remaining == 0 ? " Os programas foram liberados." : " Programas de outras sessões ativas continuam bloqueados.";

        AddActivity(message);
        NotificationRequested?.Invoke(this, new NotificationEventArgs("FocusGuard", message));
    });

    private void OnProcessBlocked(object? sender, ProcessBlockedEventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        var name = e.Rule.DisplayName;
        var (message, warning) = e.Result switch
        {
            TerminationResult.Terminated => ($"{name} foi encerrado (bloqueado nesta sessão).", false),
            TerminationResult.AccessDenied => ($"Não foi possível encerrar {name}: acesso negado. Ele pode estar rodando como administrador.", true),
            _ => ($"Não foi possível encerrar {name} ({e.Result}).", true),
        };

        AddActivity(message);

        var now = DateTime.UtcNow;
        if (_lastNotificationByRule.TryGetValue(e.Rule.Id, out var last) && now - last < NotificationCooldown)
        {
            return;
        }

        _lastNotificationByRule[e.Rule.Id] = now;
        var session = _focus.ActiveSessions.Where(s => s.Rules.Match(e.Rule.ExecutablePath.Value) is not null)
            .MaxBy(s => s.EndsAtUtc);
        var suffix = session is null ? "" : $" Liberado às {session.EndsAtUtc.ToLocalTime():HH:mm}.";
        NotificationRequested?.Invoke(this, new NotificationEventArgs("Programa bloqueado", message + suffix, warning));
    });

    // ---------- Atualização ----------

    private void RefreshAll()
    {
        IReadOnlyList<Domain.Profiles.Profile> profiles;
        try
        {
            profiles = _profiles.GetProfiles();
        }
        catch (StorageException ex)
        {
            ReportStorageError(ex);
            return;
        }

        var sessions = _focus.ActiveSessions;
        var activeProfiles = sessions.Select(s => s.ProfileId).ToHashSet();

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

        if (!sessions.Select(s => s.Id).SequenceEqual(Sessions.Select(s => s.Id)))
        {
            Sessions.Clear();
            foreach (var session in sessions)
            {
                Sessions.Add(new SessionItem(session));
            }

            OnPropertyChanged(nameof(HasSessions));
            OnPropertyChanged(nameof(StatusText));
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
                Websites.Add(new WebsiteRuleItem(rule));
            }

            OnPropertyChanged(nameof(HasWebsites));
            OnPropertyChanged(nameof(SitesTabHeader));
        }

        var session = item is null ? null : _focus.FindActiveSessionForProfile(item.Id);
        IsSelectedProfileActive = session is not null;
        IsSelectedProfileLocked = session?.UnlockPolicy.Level == UnlockLevel.Strict;

        var level = item?.Profile.UnlockPolicy.Level ?? UnlockLevel.Normal;
        SelectedLevelName = UnlockLevelText.Name(level);
        SelectedLevelDescription = UnlockLevelText.Description(level);
        SelectedProfileNote = session switch
        {
            null => null,
            { UnlockPolicy.Level: UnlockLevel.Strict } =>
                $"Sessão rigorosa ativa até {session.EndsAtUtc.ToLocalTime():HH:mm}: não é possível remover programas nem reduzir o nível. Novos programas valem para a próxima sessão.",
            _ => $"Sessão ativa até {session.EndsAtUtc.ToLocalTime():HH:mm}. Alterações neste perfil valem a partir da próxima sessão.",
        };

        RefreshSchedules();

        OnPropertyChanged(nameof(SelectedProfileName));
        OnPropertyChanged(nameof(TrayStartLabel));
        StartSessionCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
        RemoveWebsiteCommand.NotifyCanExecuteChanged();
        EditScheduleCommand.NotifyCanExecuteChanged();
        ToggleScheduleCommand.NotifyCanExecuteChanged();
        DeleteScheduleCommand.NotifyCanExecuteChanged();
    }

    private void RefreshCountdown()
    {
        var now = _focus.UtcNow;
        foreach (var session in Sessions)
        {
            session.Tick(now);
        }

        IsUsingFallbackPolling = _focus.IsUsingFallbackPolling;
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

    private void TryRun(Action action)
    {
        try
        {
            action();
        }
        catch (StorageException ex)
        {
            ReportStorageError(ex);
        }
    }

    private void ReportStorageError(StorageException ex)
    {
        _logger.LogError(ex, "Falha de armazenamento.");
        FeedbackMessage = $"Não foi possível salvar ou ler os dados locais. {ex.Message}";
    }

    // ---------- Mensagens ----------

    private static string Describe(ProfileError error) => error switch
    {
        ProfileError.NotFound => "O perfil não existe mais.",
        ProfileError.InvalidName => "Informe um nome de até 60 caracteres.",
        ProfileError.DuplicateName => "Já existe um perfil com esse nome.",
        ProfileError.PasswordRequired => "O nível Protegido exige uma senha.",
        ProfileError.PasswordTooShort => "A senha deve ter pelo menos 6 caracteres.",
        ProfileError.BlockedByStrictSession => "Há uma sessão rigorosa ativa neste perfil: alterações que enfraquecem o bloqueio ficam bloqueadas até o fim.",
        ProfileError.HasActiveSession => "Este perfil tem uma sessão ativa. Aguarde o fim ou encerre a sessão antes de excluí-lo.",
        ProfileError.LastProfile => "É preciso manter pelo menos um perfil.",
        _ => error.ToString(),
    };

    private static string Describe(WebsiteRuleResult result) => result.Error switch
    {
        WebsiteRuleError.ProfileNotFound => "O perfil não existe mais.",
        WebsiteRuleError.RuleNotFound => "O site não está mais no perfil.",
        WebsiteRuleError.InvalidPattern => result.Detail ?? "Endereço inválido.",
        WebsiteRuleError.AlreadyRegistered => $"“{result.Rule?.Pattern}” já está neste perfil.",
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
        StartSessionError.NoRules => "Adicione pelo menos um programa ao perfil.",
        StartSessionError.InvalidDuration => $"A duração deve estar entre {MinDurationMinutes} e {MaxDurationMinutes} minutos.",
        StartSessionError.AlreadyActive => "Este perfil já tem uma sessão ativa (manual ou de rotina).",
        _ => error.ToString(),
    };

    private static string Describe(RuleRegistrationResult result, string path)
    {
        var file = Path.GetFileName(path);
        return result.Error switch
        {
            RuleRegistrationError.UnsupportedFileType when path.EndsWith(".url", StringComparison.OrdinalIgnoreCase) =>
                $"“{file}” é um atalho de internet (ex.: jogos da Steam). Cadastre o executável do programa.",
            RuleRegistrationError.UnsupportedFileType => $"“{file}” não é um executável (.exe) nem um atalho (.lnk).",
            RuleRegistrationError.FileNotFound => $"Arquivo não encontrado: {result.Detail ?? path}",
            RuleRegistrationError.InvalidShortcut => $"O atalho “{file}” está corrompido ou não pôde ser lido.",
            RuleRegistrationError.ShortcutWithoutExecutable =>
                $"O atalho “{file}” não aponta para um .exe (apps da Microsoft Store ainda não são suportados).",
            RuleRegistrationError.ProtectedExecutable =>
                $"“{Path.GetFileName(result.Detail ?? path)}” é essencial ao Windows ou ao FocusGuard e não pode ser bloqueado.",
            RuleRegistrationError.AlreadyRegistered => $"{result.Rule?.DisplayName ?? file} já está neste perfil.",
            RuleRegistrationError.ProfileNotFound => "O perfil não existe mais.",
            _ => $"Caminho inválido: {path}",
        };
    }

    public void Dispose()
    {
        _countdown.Stop();
        _focus.StateChanged -= OnStateChanged;
        _focus.ProcessBlocked -= OnProcessBlocked;
        _focus.SessionEnded -= OnSessionEnded;
        _profiles.ProfilesChanged -= OnStateChanged;
        _schedules.SchedulesChanged -= OnStateChanged;
        _runner.ScheduledSessionStarted -= OnScheduledSessionStarted;
        _web.ConnectionsChanged -= OnWebConnectionsChanged;
    }
}
