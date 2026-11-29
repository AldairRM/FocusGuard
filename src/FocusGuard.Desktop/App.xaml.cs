using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using FocusGuard.Desktop.Services;
using FocusGuard.Desktop.ViewModels;
using FocusGuard.Infrastructure;
using FocusGuard.Infrastructure.Control;
using FocusGuard.Infrastructure.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Desktop;

/// <summary>
/// Painel do FocusGuard (Etapa 4): cliente do motor, que roda no serviço FocusGuard (ou em modo
/// console no desenvolvimento). Fechar a janela oculta; sair pela bandeja só fecha o painel — a
/// proteção continua no serviço.
/// </summary>
public partial class App : System.Windows.Application
{
    private SingleInstance? _singleInstance;
    private IHost? _host;
    private MainWindow? _window;
    private TrayIconService? _tray;
    private ILogger<App>? _logger;
    private bool _exiting;
    private bool _hiddenHintShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = SingleInstance.TryAcquire();
        if (_singleInstance is null)
        {
            // Outra instância já está rodando e foi sinalizada para mostrar o painel.
            Shutdown();
            return;
        }

        // Logs do painel ficam no perfil do usuário; os do motor, na pasta de dados do serviço.
        var paths = FocusGuardPaths.FromEnvironment();
        var builder = Host.CreateApplicationBuilder(e.Args);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddDebug();
        builder.Logging.AddProvider(new FileLoggerProvider(new FileLoggerOptions { Directory = paths.LogDirectory, FileName = "desktop.log" }));
        builder.Services.AddFocusGuardClient();
        builder.Services.AddSingleton<IFilePicker, FilePicker>();
        builder.Services.AddSingleton<IDialogService, DialogService>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainWindow>();
        builder.Services.AddSingleton<TrayIconService>();
        _host = builder.Build();

        _logger = _host.Services.GetRequiredService<ILogger<App>>();
        _logger.LogInformation("Painel do FocusGuard iniciado.");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SessionEnding += (_, _) => _exiting = true; // logoff/desligamento: nunca bloquear

        _window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = _window;
        _window.Closing += OnWindowClosing;

        _tray = _host.Services.GetRequiredService<TrayIconService>();
        _tray.OpenRequested += (_, _) => ShowMainWindow();
        _tray.ExitRequested += (_, _) => RequestExit();
        _singleInstance.ActivationRequested += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);

        _host.Services.GetRequiredService<ControlClient>().Start();

        if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
        {
            ShowMainWindow();
        }
    }

    private void ShowMainWindow()
    {
        if (_window is null)
        {
            return;
        }

        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting)
        {
            return;
        }

        // Fechar = ocultar. O ícone da bandeja reabre o painel e mostra as notificações.
        e.Cancel = true;
        _window!.Hide();

        if (!_hiddenHintShown)
        {
            _hiddenHintShown = true;
            _tray?.ShowInfo("O FocusGuard continua em execução", "Use o ícone na bandeja para reabrir o painel. O bloqueio é feito pelo serviço.");
        }
    }

    /// <summary>
    /// Fechar o painel não suspende o bloqueio (feito pelo serviço), então é sempre permitido; só
    /// avisa que as notificações param até o painel ser aberto de novo.
    /// </summary>
    private void RequestExit()
    {
        var viewModel = _host!.Services.GetRequiredService<MainViewModel>();
        if (viewModel.HasActiveSessions)
        {
            ShowMainWindow();
            var answer = MessageBox.Show(
                _window!,
                "Há sessão de foco ativa. Ela continua no serviço FocusGuard mesmo com o painel fechado, mas você não verá as notificações " +
                "nem o tempo restante até abrir o painel de novo.\n\nFechar o painel?",
                "Fechar o painel",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        _exiting = true;
        _window?.Close();
        Shutdown();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.LogError(e.Exception, "Erro não tratado na interface.");
        MessageBox.Show(
            $"Ocorreu um erro inesperado no painel:\n\n{e.Exception.Message}\n\nO bloqueio continua no serviço, se houver sessão.",
            "FocusGuard",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.LogInformation("Painel do FocusGuard encerrado.");
        _host?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
