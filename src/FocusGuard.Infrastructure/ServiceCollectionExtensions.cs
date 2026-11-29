using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Control;
using FocusGuard.Infrastructure.Control;
using FocusGuard.Infrastructure.Pipes;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Schedules;
using FocusGuard.Application.Web;
using FocusGuard.Application.Sessions;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Web;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra o motor de bloqueio, a persistência SQLite, os adaptadores Windows e os pipes locais
    /// (painel e NativeHost), acessíveis só aos usuários de <paramref name="access"/>. Usado pelo
    /// Worker. O chamador deve executar <see cref="SqliteDatabase.Initialize"/> antes de usar os
    /// serviços e iniciar o <see cref="ScheduleRunner"/> depois de restaurar as sessões.
    /// </summary>
    public static IServiceCollection AddFocusGuardEngine(this IServiceCollection services, FocusGuardPaths paths, PipeAccess access)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(access);

        services.AddSingleton(paths);
        services.AddSingleton(access);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new BlockingEngineOptions());
        services.AddSingleton(new UnlockOptions());
        services.AddSingleton(new ScheduleRunnerOptions());
        services.AddSingleton(sp => new SqliteDatabase(paths.DatabasePath, sp.GetRequiredService<ILogger<SqliteDatabase>>()));
        services.AddSingleton<IProfileRepository, SqliteProfileRepository>();
        services.AddSingleton<ISessionRepository, SqliteSessionRepository>();
        services.AddSingleton<IScheduleRepository, SqliteScheduleRepository>();
        services.AddSingleton<IProcessMonitor, WmiProcessMonitor>();
        services.AddSingleton<IProcessController, WindowsProcessController>();
        services.AddSingleton<IExecutableResolver, WindowsExecutableResolver>();
        services.AddSingleton(sp => new RuleRegistrationService(
            sp.GetRequiredService<IExecutableResolver>(),
            [Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory]));
        services.AddSingleton<BlockingEngine>();
        services.AddSingleton<ProfileService>();
        services.AddSingleton<FocusService>();
        services.AddSingleton<ScheduleService>();
        services.AddSingleton<ScheduleRunner>();
        services.AddSingleton<WebBridge>();
        services.AddSingleton(sp => new WebPipeServer(
            sp.GetRequiredService<WebBridge>(), sp.GetRequiredService<ILogger<WebPipeServer>>(), WebProtocol.PipeName, access));
        services.AddSingleton<IExtensionConnections>(sp => sp.GetRequiredService<WebPipeServer>());
        services.AddSingleton<ControlDispatcher>();
        services.AddSingleton<ControlPipeServer>();
        return services;
    }

    /// <summary>
    /// Registra o lado do painel: cliente do pipe do motor e os adaptadores que precisam do contexto
    /// do usuário (leitura de atalhos e lista de programas em execução). Sem banco nem motor.
    /// </summary>
    public static IServiceCollection AddFocusGuardClient(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ControlClient>();
        services.AddSingleton<IProcessController, WindowsProcessController>();
        services.AddSingleton<IExecutableResolver, WindowsExecutableResolver>();
        services.AddSingleton(sp => new RuleRegistrationService(
            sp.GetRequiredService<IExecutableResolver>(),
            [Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory]));
        return services;
    }
}
