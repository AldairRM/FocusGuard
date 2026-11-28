using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Profiles;
using FocusGuard.Application.Rules;
using FocusGuard.Application.Sessions;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra o motor de bloqueio, a persistência SQLite e os adaptadores Windows. Não depende de
    /// UI, para que a mesma composição seja reaproveitada pelo Worker na Etapa 4. O chamador deve
    /// executar <see cref="SqliteDatabase.Initialize"/> antes de usar os serviços.
    /// </summary>
    public static IServiceCollection AddFocusGuardEngine(this IServiceCollection services, FocusGuardPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new BlockingEngineOptions());
        services.AddSingleton(new UnlockOptions());
        services.AddSingleton(sp => new SqliteDatabase(paths.DatabasePath, sp.GetRequiredService<ILogger<SqliteDatabase>>()));
        services.AddSingleton<IProfileRepository, SqliteProfileRepository>();
        services.AddSingleton<ISessionRepository, SqliteSessionRepository>();
        services.AddSingleton<IProcessMonitor, WmiProcessMonitor>();
        services.AddSingleton<IProcessController, WindowsProcessController>();
        services.AddSingleton<IExecutableResolver, WindowsExecutableResolver>();
        services.AddSingleton(sp => new RuleRegistrationService(
            sp.GetRequiredService<IExecutableResolver>(),
            [Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory]));
        services.AddSingleton<BlockingEngine>();
        services.AddSingleton<ProfileService>();
        services.AddSingleton<FocusService>();
        return services;
    }
}
