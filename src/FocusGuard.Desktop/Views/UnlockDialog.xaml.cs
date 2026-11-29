using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FocusGuard.Application.Control;
using FocusGuard.Application.Sessions;
using FocusGuard.Desktop.ViewModels;
using FocusGuard.Domain.Sessions;
using FocusGuard.Infrastructure.Control;

namespace FocusGuard.Desktop.Views;

/// <summary>
/// Apresenta o desafio de desbloqueio. Quem decide se a sessão pode terminar é o motor (serviço),
/// pelo pipe; este diálogo só coleta a resposta e mostra o resultado.
/// </summary>
public partial class UnlockDialog : Window
{
    private readonly ControlClient _engine;
    private readonly SessionDto _session;
    private readonly DispatcherTimer _timer;
    private DateTimeOffset? _availableAtUtc;
    private string? _challengeText;

    public UnlockDialog(ControlClient engine, SessionDto session)
    {
        InitializeComponent();
        _engine = engine;
        _session = session;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => UpdateWait();
        Closed += (_, _) => _timer.Stop();

        var level = session.UnlockLevel;
        Heading.Text = $"Sessão “{session.ProfileName}” · nível {UnlockLevelText.Name(level)}";
        const string Release = "Os programas deste perfil serão liberados, exceto os bloqueados por outras sessões ativas.";

        switch (level)
        {
            case UnlockLevel.Normal:
                Instructions.Text = $"Encerrar a sessão agora? {Release}";
                break;

            case UnlockLevel.Moderate:
                Instructions.Text = $"Aguarde 60 segundos para poder encerrar. Se mudar de ideia, continue focado. {Release}";
                WaitText.Visibility = Visibility.Visible;
                Loaded += async (_, _) => await RequestChallengeAsync();
                break;

            case UnlockLevel.Hard:
                Instructions.Text = $"Para encerrar antes do fim, digite o texto aleatório de 300 caracteres. {Release}";
                HardPanel.Visibility = Visibility.Visible;
                DataObject.AddPastingHandler(ResponseBox, (_, e) => e.CancelCommand());
                ResponseBox.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, (_, _) => { }, (_, e) => { e.CanExecute = false; e.Handled = true; }));
                ResponseBox.AllowDrop = false;
                ResponseBox.ContextMenu = new ContextMenu { Visibility = Visibility.Collapsed };
                Loaded += async (_, _) =>
                {
                    ResponseBox.Focus();
                    await RequestChallengeAsync();
                };
                break;

            case UnlockLevel.Protected:
                Instructions.Text = $"Informe a senha do perfil para encerrar antes do fim. {Release}";
                PasswordPanel.Visibility = Visibility.Visible;
                Loaded += (_, _) => PasswordInput.Focus();
                break;

            default:
                Instructions.Text = $"Esta sessão não pode ser encerrada antes do fim ({session.EndsAtUtc.ToLocalTime():HH:mm}).";
                ConfirmButton.Visibility = Visibility.Collapsed;
                CancelButton.Content = "Fechar";
                break;
        }
    }

    /// <summary>Verdadeiro se a sessão foi encerrada.</summary>
    public bool Ended { get; private set; }

    private async Task RequestChallengeAsync()
    {
        UnlockChallenge? challenge;
        try
        {
            challenge = await _engine.RequestUnlockAsync(_session.Id);
        }
        catch (Exception ex) when (ex is EngineUnavailableException or ControlCommandException)
        {
            ShowMessage(ex.Message);
            return;
        }

        if (challenge is null)
        {
            ShowSessionGone();
            return;
        }

        _availableAtUtc = challenge.AvailableAtUtc;
        _challengeText = challenge.TextToType;

        if (_challengeText is not null)
        {
            ChallengeText.Text = _challengeText;
            ResponseBox.Clear();
            UpdateProgress();
        }

        if (_availableAtUtc is not null)
        {
            _timer.Start();
            UpdateWait();
        }
    }

    private void UpdateWait()
    {
        if (_availableAtUtc is null)
        {
            return;
        }

        var remaining = _availableAtUtc.Value - DateTimeOffset.UtcNow;
        var ready = remaining <= TimeSpan.Zero;
        WaitText.Text = ready ? "Pronto" : TimeFormat.Remaining(remaining);
        ConfirmButton.IsEnabled = ready;
        if (ready)
        {
            _timer.Stop();
        }
    }

    private void OnResponseChanged(object sender, TextChangedEventArgs e) => UpdateProgress();

    private void UpdateProgress()
    {
        if (_challengeText is not null)
        {
            ProgressText.Text = $"{ResponseBox.Text.Length} de {_challengeText.Length} caracteres";
        }
    }

    private async void OnConfirm(object sender, RoutedEventArgs e)
    {
        var level = _session.UnlockLevel;
        var response = level switch
        {
            UnlockLevel.Hard => ResponseBox.Text,
            UnlockLevel.Protected => PasswordInput.Password,
            _ => null,
        };

        ConfirmButton.IsEnabled = false;
        EndSessionResult result;
        try
        {
            // O serviço verifica (a senha com PBKDF2, lento de propósito); a UI não bloqueia.
            result = await _engine.EndSessionAsync(_session.Id, response);
        }
        catch (Exception ex) when (ex is EngineUnavailableException or ControlCommandException)
        {
            ShowMessage(ex.Message);
            return;
        }
        finally
        {
            ConfirmButton.IsEnabled = true;
        }

        switch (result.Status)
        {
            case EndSessionStatus.Ended:
                Ended = true;
                DialogResult = true;
                return;

            case EndSessionStatus.SessionNotFound:
                ShowSessionGone();
                return;

            case EndSessionStatus.WaitRequired:
                ShowMessage("Ainda é preciso aguardar.");
                UpdateWait();
                return;

            case EndSessionStatus.ChallengeRequired:
                ShowMessage(level == UnlockLevel.Moderate
                    ? "O prazo para confirmar expirou. Aguarde de novo."
                    : "Um novo desafio foi gerado.");
                await RequestChallengeAsync();
                return;

            case EndSessionStatus.WrongResponse:
                ShowMessage(level == UnlockLevel.Protected ? "Senha incorreta." : "O texto não confere. Verifique letras, números e espaços.");
                PasswordInput.Clear();
                return;

            case EndSessionStatus.TooManyAttempts:
                ShowMessage($"Muitas tentativas incorretas. Tente novamente após {result.RetryAtUtc?.ToLocalTime():HH:mm:ss}.");
                PasswordInput.Clear();
                return;

            default:
                ShowMessage("Esta sessão não pode ser encerrada antes do fim.");
                return;
        }
    }

    private void ShowSessionGone()
    {
        ShowMessage("A sessão já terminou.");
        ConfirmButton.Visibility = Visibility.Collapsed;
        CancelButton.Content = "Fechar";
        _timer.Stop();
    }

    private void ShowMessage(string message)
    {
        MessageText.Text = message;
        MessageText.Visibility = Visibility.Visible;
    }
}
