using System.IO;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Rules;
using FocusGuard.Desktop.Services;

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
    private readonly IFilePicker _filePicker;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _countdown;
    private readonly Dictionary<Guid, DateTime> _lastNotificationByRule = [];

    public MainViewModel(FocusService focus, IFilePicker filePicker)
    {
        _focus = focus;
        _filePicker = filePicker;
        _dispatcher = Dispatcher.CurrentDispatcher;

        // Timer apenas de exibição; a expiração é decidida pelo motor.
        _countdown = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _countdown.Tick += (_, _) => RefreshCountdown();

        _focus.StateChanged += OnStateChanged;
        _focus.ProcessBlocked += OnProcessBlocked;
        _focus.SessionEnded += OnSessionEnded;

        RefreshState();
    }

    /// <summary>Pedido de notificação ao usuário (exibido pela bandeja).</summary>
    public event EventHandler<NotificationEventArgs>? NotificationRequested;

    public ObservableCollection<RuleItem> Rules { get; } = [];

    public ObservableCollection<string> Activity { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(CanEditRules))]
    [NotifyCanExecuteChangedFor(nameof(StartSessionCommand), nameof(EndSessionCommand), nameof(AddProgramsCommand), nameof(RemoveRuleCommand))]
    private bool _isSessionActive;

    [ObservableProperty]
    private string _remainingText = FormatRemaining(TimeSpan.FromMinutes(5));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartSessionLabel))]
    [NotifyCanExecuteChangedFor(nameof(StartSessionCommand))]
    private int _durationMinutes = 5;

    [ObservableProperty]
    private string? _feedbackMessage;

    [ObservableProperty]
    private bool _isUsingFallbackPolling;

    [ObservableProperty]
    private string _sessionEndsAtText = "";

    public bool CanEditRules => !IsSessionActive;

    public string StatusText => IsSessionActive ? "Bloqueio ativo" : "Inativo";

    public string StartSessionLabel => $"Iniciar sessão ({DurationMinutes} min)";

    public bool HasRules => Rules.Count > 0;

    /// <summary>Texto curto para a dica da bandeja.</summary>
    public string TrayStatusText => IsSessionActive
        ? $"Bloqueio ativo — {RemainingText} restantes"
        : "Inativo";

    [RelayCommand(CanExecute = nameof(CanEditRules))]
    private void AddPrograms() => AddPaths(_filePicker.PickPrograms());

    /// <summary>Cadastra arquivos selecionados ou arrastados para a janela.</summary>
    public void AddPaths(IEnumerable<string> paths)
    {
        var messages = new List<string>();
        var added = 0;

        foreach (var path in paths)
        {
            var result = _focus.AddRule(path);
            if (result.Succeeded)
            {
                added++;
            }
            else
            {
                messages.Add(Describe(result, path));
            }
        }

        if (added > 0)
        {
            messages.Insert(0, added == 1 ? "1 programa adicionado." : $"{added} programas adicionados.");
        }

        FeedbackMessage = messages.Count == 0 ? null : string.Join(Environment.NewLine, messages);
    }

    [RelayCommand(CanExecute = nameof(CanRemoveRule))]
    private void RemoveRule(RuleItem? item)
    {
        if (item is not null && _focus.RemoveRule(item.Id))
        {
            FeedbackMessage = $"{item.DisplayName} removido.";
        }
    }

    private bool CanRemoveRule(RuleItem? item) => item is not null && CanEditRules;

    [RelayCommand]
    private void SetDuration(string? minutes)
    {
        if (int.TryParse(minutes, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            DurationMinutes = value;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartSession))]
    private void StartSession()
    {
        try
        {
            var session = _focus.StartTimerSession(TimeSpan.FromMinutes(DurationMinutes));
            FeedbackMessage = null;
            AddActivity($"Sessão iniciada por {DurationMinutes} min ({session.Rules.Rules.Count} programa(s)).");
            NotificationRequested?.Invoke(this, new NotificationEventArgs(
                "Sessão de foco iniciada",
                $"{session.Rules.Rules.Count} programa(s) bloqueado(s) até {session.EndsAtUtc.ToLocalTime():HH:mm}."));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            FeedbackMessage = ex.Message;
        }
    }

    private bool CanStartSession() =>
        !IsSessionActive && HasRules && DurationMinutes is >= MinDurationMinutes and <= MaxDurationMinutes;

    [RelayCommand(CanExecute = nameof(IsSessionActive))]
    private void EndSession() => _focus.EndSession();

    private void OnStateChanged(object? sender, EventArgs e) => _dispatcher.BeginInvoke(RefreshState);

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => _dispatcher.BeginInvoke(() =>
    {
        var message = e.Reason == SessionEndReason.Expired
            ? "Sessão concluída. Os programas foram liberados."
            : "Sessão encerrada antes do fim. Os programas foram liberados.";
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
        var remaining = _focus.RemainingTime;
        var suffix = remaining is null ? "" : $" Tempo restante: {FormatRemaining(remaining.Value)}.";
        NotificationRequested?.Invoke(this, new NotificationEventArgs("Programa bloqueado", message + suffix, warning));
    });

    private void RefreshState()
    {
        var rules = _focus.Rules;
        if (!rules.Select(r => r.Id).SequenceEqual(Rules.Select(r => r.Id)))
        {
            Rules.Clear();
            foreach (var rule in rules)
            {
                Rules.Add(new RuleItem(rule));
            }

            OnPropertyChanged(nameof(HasRules));
            StartSessionCommand.NotifyCanExecuteChanged();
        }

        var session = _focus.ActiveSession;
        IsSessionActive = session is not null;
        SessionEndsAtText = session is null ? "" : $"Termina às {session.EndsAtUtc.ToLocalTime():HH:mm:ss}";

        if (IsSessionActive)
        {
            _countdown.Start();
        }
        else
        {
            _countdown.Stop();
            _lastNotificationByRule.Clear();
        }

        RefreshCountdown();
    }

    private void RefreshCountdown()
    {
        RemainingText = FormatRemaining(_focus.RemainingTime ?? TimeSpan.FromMinutes(DurationMinutes));
        IsUsingFallbackPolling = _focus.IsUsingFallbackPolling;
        OnPropertyChanged(nameof(TrayStatusText));
    }

    partial void OnDurationMinutesChanged(int value)
    {
        if (!IsSessionActive)
        {
            RefreshCountdown();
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

    private static string FormatRemaining(TimeSpan remaining)
    {
        // Arredonda para cima: "00:00" só aparece quando realmente terminou.
        var seconds = (long)Math.Ceiling(remaining.TotalSeconds);
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{t.Minutes:00}:{t.Seconds:00}");
    }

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
            RuleRegistrationError.AlreadyRegistered => $"{result.Rule?.DisplayName ?? file} já está na lista.",
            RuleRegistrationError.SessionActive => "A lista não pode ser alterada durante uma sessão.",
            _ => $"Caminho inválido: {path}",
        };
    }

    public void Dispose()
    {
        _countdown.Stop();
        _focus.StateChanged -= OnStateChanged;
        _focus.ProcessBlocked -= OnProcessBlocked;
        _focus.SessionEnded -= OnSessionEnded;
    }
}
