using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using FocusGuard.Application;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Schedules;
using FocusGuard.Desktop.Services;
using FocusGuard.Desktop.ViewModels;
using FocusGuard.Infrastructure;
using FocusGuard.Infrastructure.Logging;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Desktop;

/// <summary>
/// Composição do protótipo: o motor roda neste processo (sem dependência da UI) e a janela
/// apenas o controla. Fechar a janela oculta; sair pelo menu da bandeja suspende a proteção até
/// o FocusGuard ser aberto de novo, quando as sessões persistidas são retomadas.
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

        var paths = FocusGuardPaths.FromEnvironment();
        var builder = Host.CreateApplicationBuilder(e.Args);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddDebug();
        builder.Logging.AddProvider(new FileLoggerProvider(new FileLoggerOptions { Directory = paths.LogDirectory }));
        builder.Services.AddFocusGuardEngine(paths);
        builder.Services.AddSingleton<IFilePicker, FilePicker>();
        builder.Services.AddSingleton<IDialogService, DialogService>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainWindow>();
        builder.Services.AddSingleton<TrayIconService>();
        _host = builder.Build();

        _logger = _host.Services.GetRequiredService<ILogger<App>>();
        _logger.LogInformation("FocusGuard iniciado. Dados em {DataDirectory}.", paths.DataDirectory);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SessionEnding += (_, _) => _exiting = true; // logoff/desligamento: nunca bloquear

        if (!InitializeDatabase(_host.Services.GetRequiredService<SqliteDatabase>()))
        {
            _exiting = true;
            Shutdown();
            return;
        }

        IReadOnlyList<Domain.Sessions.FocusSession> restored = [];
        try
        {
            restored = _host.Services.GetRequiredService<FocusService>().RestoreSessions();
        }
        catch (StorageException ex)
        {
            _logger.LogError(ex, "Falha ao restaurar sessões.");
            MessageBox.Show($"Não foi possível retomar as sessões salvas:\n\n{ex.Message}", "FocusGuard", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        _window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = _window;
        _window.Closing += OnWindowClosing;

        _tray = _host.Services.GetRequiredService<TrayIconService>();
        _tray.OpenRequested += (_, _) => ShowMainWindow();
        _tray.ExitRequested += (_, _) => RequestExit();
        _singleInstance.ActivationRequested += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);

        _host.Services.GetRequiredService<MainViewModel>().ReportRestoredSessions(restored);

        // Depois de restaurar: uma rotina em andamento com sessão já salva não gera outra.
        _host.Services.GetRequiredService<ScheduleRunner>().Start();

        // Pipe local para o NativeHost do Brave (só o usuário atual; sem portas de rede).
        _host.Services.GetRequiredService<WebPipeServer>().Start();

        if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
        {
            ShowMainWindow();
        }
    }

    /// <summary>
    /// Aplica migrações. Se o arquivo estiver corrompido ou ilegível, oferece movê-lo para um backup
    /// (nada é apagado) e começar com um banco novo.
    /// </summary>
    private bool InitializeDatabase(SqliteDatabase database)
    {
        try
        {
            database.Initialize();
            return true;
        }
        catch (StorageException ex)
        {
            _logger!.LogError(ex, "Falha ao abrir o banco de dados {Path}.", database.DatabasePath);

            var answer = MessageBox.Show(
                $"Não foi possível abrir os dados do FocusGuard:\n\n{ex.Message}\n\nArquivo: {database.DatabasePath}\n\n" +
                "Deseja mover esse arquivo para um backup e começar com dados novos? Perfis e sessões salvos não serão carregados, " +
                "mas o arquivo antigo será preservado ao lado do original.\n\nEscolha Não para sair sem alterar nada.",
                "FocusGuard — dados locais",
                MessageBoxButton.YesNo,
                MessageBoxImage.Error,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
            {
                return false;
            }
        }

        try
        {
            var backup = database.MoveToBackup(DateTimeOffset.Now);
            database.Initialize();
            MessageBox.Show($"Dados recriados. O arquivo anterior foi preservado em:\n{backup}", "FocusGuard", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException)
        {
            _logger!.LogError(ex, "Falha ao recriar o banco de dados.");
            MessageBox.Show($"Não foi possível recriar os dados:\n\n{ex.Message}", "FocusGuard", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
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

    /// <summary>
    /// Sair suspende o bloqueio, então só é permitido quando isso não contorna o nível de
    /// desbloqueio: com sessão acima de Normal ativa, é preciso encerrá-la (ou aguardar) antes.
    /// </summary>
    private void RequestExit()
    {
        var viewModel = _host!.Services.GetRequiredService<MainViewModel>();
        var blocking = viewModel.SessionsBlockingExit;
        if (blocking.Count > 0)
        {
            ShowMainWindow();
            var latest = blocking.MaxBy(s => s.EndsAtUtc)!;
            MessageBox.Show(
                _window!,
                $"Há {(blocking.Count == 1 ? "uma sessão ativa" : $"{blocking.Count} sessões ativas")} com nível de desbloqueio acima de Normal " +
                $"(“{latest.ProfileName}”, até {latest.EndsAtUtc.ToLocalTime():HH:mm}).\n\n" +
                "Sair do FocusGuard suspenderia o bloqueio, por isso não é permitido agora. Encerre a sessão pelo painel " +
                "(respeitando o nível de desbloqueio) ou aguarde o fim.",
                "Sair do FocusGuard",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (viewModel.ActiveSessions.Count > 0)
        {
            ShowMainWindow();
            var answer = MessageBox.Show(
                _window!,
                "Há sessão de foco ativa. Se você sair, os programas deixam de ser bloqueados enquanto o FocusGuard estiver fechado. " +
                "A sessão fica salva e é retomada (sem reiniciar a contagem) quando o FocusGuard for aberto de novo.\n\nDeseja sair mesmo assim?",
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
        _logger?.LogInformation("FocusGuard encerrado; sessões ativas permanecem salvas.");

        // O container descarta os singletons em ordem inversa de criação: bandeja, view model,
        // serviços e BlockingEngine (para o monitor sem marcar as sessões como encerradas).
        _host?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
