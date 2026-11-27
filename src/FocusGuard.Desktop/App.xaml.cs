using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using FocusGuard.Application;
using FocusGuard.Desktop.Services;
using FocusGuard.Desktop.ViewModels;
using FocusGuard.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Desktop;

/// <summary>
/// Composição do protótipo: o motor roda neste processo (sem dependência da UI) e a janela
/// apenas o controla. Fechar a janela oculta; sair pelo menu da bandeja encerra a proteção.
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

        var builder = Host.CreateApplicationBuilder(e.Args);
        builder.Logging.ClearProviders();
        builder.Logging.AddDebug();
        builder.Services.AddFocusGuardEngine();
        builder.Services.AddSingleton<IFilePicker, FilePicker>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainWindow>();
        builder.Services.AddSingleton<TrayIconService>();
        _host = builder.Build();

        _logger = _host.Services.GetRequiredService<ILogger<App>>();
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _window = _host.Services.GetRequiredService<MainWindow>();
        _window.Closing += OnWindowClosing;

        _tray = _host.Services.GetRequiredService<TrayIconService>();
        _tray.OpenRequested += (_, _) => ShowMainWindow();
        _tray.ExitRequested += (_, _) => RequestExit();
        _singleInstance.ActivationRequested += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);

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

        // Fechar = ocultar. O motor continua rodando e o ícone da bandeja reabre o painel.
        e.Cancel = true;
        _window!.Hide();

        if (!_hiddenHintShown)
        {
            _hiddenHintShown = true;
            _tray?.ShowInfo("O FocusGuard continua em execução", "Use o ícone na bandeja para reabrir o painel ou sair.");
        }
    }

    private void RequestExit()
    {
        var focus = _host!.Services.GetRequiredService<FocusService>();
        if (focus.ActiveSession is not null)
        {
            ShowMainWindow();
            var answer = MessageBox.Show(
                _window!,
                "Há uma sessão de foco ativa. Nesta versão, sair do FocusGuard encerra a proteção e os programas bloqueados voltam a abrir normalmente.\n\nDeseja sair mesmo assim?",
                "Sair do FocusGuard",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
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
            $"Ocorreu um erro inesperado:\n\n{e.Exception.Message}\n\nO bloqueio continua ativo, se houver sessão.",
            "FocusGuard",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // O container descarta os singletons em ordem inversa de criação: bandeja, view model,
        // FocusService, BlockingEngine (encerra a sessão) e por fim o monitor WMI.
        _host?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
