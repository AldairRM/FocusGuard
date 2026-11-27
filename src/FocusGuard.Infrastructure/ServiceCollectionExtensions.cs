using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Rules;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace FocusGuard.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra o motor de bloqueio e seus adaptadores Windows. Não depende de UI, para que a
    /// mesma composição seja reaproveitada pelo Worker na Etapa 4.
    /// </summary>
    public static IServiceCollection AddFocusGuardEngine(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new BlockingEngineOptions());
        services.AddSingleton<IProcessMonitor, WmiProcessMonitor>();
        services.AddSingleton<IProcessController, WindowsProcessController>();
        services.AddSingleton<IExecutableResolver, WindowsExecutableResolver>();
        services.AddSingleton(sp => new RuleRegistrationService(
            sp.GetRequiredService<IExecutableResolver>(),
            [Environment.GetFolderPath(Environment.SpecialFolder.Windows), AppContext.BaseDirectory]));
        services.AddSingleton<BlockingEngine>();
        services.AddSingleton<FocusService>();
        return services;
    }
}
