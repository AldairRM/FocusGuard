using FocusGuard.Application;
using FocusGuard.Application.Control;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Schedules;
using FocusGuard.Infrastructure.Control;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Web;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Worker;

/// <summary>
/// Ciclo de vida do motor: abre o banco (recuperando de corrupção sem perder o arquivo), retoma as
/// sessões salvas sem reiniciar a contagem, inicia as rotinas e os pipes. Ao parar, as sessões
/// continuam salvas e são retomadas na próxima inicialização (reinício do serviço ou do Windows).
/// </summary>
internal sealed class EngineService(
    WorkerOptions options,
    SqliteDatabase database,
    FocusService focus,
    ScheduleRunner runner,
    WebPipeServer web,
    ControlPipeServer control,
    ControlDispatcher dispatcher,
    TimeProvider time,
    ILogger<EngineService> logger) : IHostedService, IDisposable
{
    private EventWaitHandle? _instance;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _instance = AcquireInstance(options.IsService);

        logger.LogInformation(
            "Motor iniciando ({Mode}). Dados em {DataDirectory}; usuário autorizado {Owner}.",
            options.IsService ? "serviço" : "console",
            options.Paths.DataDirectory,
            options.Owner.Value);

        InitializeDatabase();

        var restored = focus.RestoreSessions();
        foreach (var session in restored)
        {
            logger.LogInformation("Sessão {SessionId} ({Profile}) retomada até {EndsAtUtc:O}.", session.Id, session.ProfileName, session.EndsAtUtc);
        }

        // Depois de restaurar: uma rotina em andamento com sessão já salva não gera outra.
        runner.Start();
        web.Start();
        control.Start();
        logger.LogInformation("Motor pronto: {Count} sessão(ões) ativa(s).", focus.ActiveSessions.Count);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Motor parando; {Count} sessão(ões) ativa(s) permanecem salvas.", focus.ActiveSessions.Count);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Banco corrompido ou ilegível: move para um backup ao lado (nada é apagado), recria e avisa o
    /// painel. Sem UI no serviço, esperar uma decisão deixaria o computador sem proteção.
    /// </summary>
    private void InitializeDatabase()
    {
        try
        {
            database.Initialize();
            return;
        }
        catch (StorageException ex)
        {
            logger.LogError(ex, "Falha ao abrir o banco {Path}; ele será movido para um backup.", database.DatabasePath);
        }

        var backup = database.MoveToBackup(time.GetLocalNow());
        database.Initialize();
        dispatcher.StorageNotice =
            $"Os dados do FocusGuard não puderam ser lidos e foram recriados em {time.GetLocalNow():dd/MM/yyyy HH:mm}. " +
            $"O arquivo anterior foi preservado em {backup}.";
        logger.LogWarning("Banco recriado; arquivo anterior em {Backup}.", backup);
    }

    /// <summary>
    /// Marca o motor em execução, para um motor em modo console não disputar os pipes com outro. O
    /// serviço só marca e nunca se recusa a iniciar (o SCM já garante uma instância; um objeto com o
    /// mesmo nome criado por um usuário não pode impedir a proteção).
    /// </summary>
    private static EventWaitHandle? AcquireInstance(bool isService)
    {
        var name = $@"Global\FocusGuard.Engine.{ControlProtocol.PipeName}";
        EventWaitHandle handle;
        bool createdNew;
        try
        {
            handle = new EventWaitHandle(false, EventResetMode.ManualReset, name, out createdNew);
        }
        catch (UnauthorizedAccessException) when (!isService)
        {
            // Criado pelo serviço (SYSTEM): o usuário não tem acesso, mas ele existe.
            throw new InvalidOperationException("O serviço FocusGuard já está em execução; o modo console não é necessário.");
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        if (!createdNew && !isService)
        {
            handle.Dispose();
            throw new InvalidOperationException("Outro motor do FocusGuard já está em execução.");
        }

        return handle;
    }

    public void Dispose() => _instance?.Dispose();
}
