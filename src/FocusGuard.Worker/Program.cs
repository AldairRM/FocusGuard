using FocusGuard.Infrastructure;
using FocusGuard.Infrastructure.Logging;
using FocusGuard.Infrastructure.Pipes;
using FocusGuard.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;

var isService = WindowsServiceHelpers.IsWindowsService();
if (!isService)
{
    // Acentos legíveis no console independentemente da página de código.
    Console.OutputEncoding = System.Text.Encoding.UTF8;
}

WorkerOptions options;
try
{
    options = WorkerOptions.Parse(args, isService);
    options.EnsureDataDirectory();
}
catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"FocusGuard.Worker: {ex.Message}");
    return 2;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    ApplicationName = "FocusGuard.Worker",
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Logging.ClearProviders();
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Logging.AddProvider(new FileLoggerProvider(new FileLoggerOptions { Directory = options.Paths.LogDirectory, FileName = "engine.log" }));
if (!isService)
{
    builder.Logging.AddSimpleConsole(o => o.TimestampFormat = "HH:mm:ss ");
}

builder.Services.AddWindowsService(o => o.ServiceName = PipeServerVerifier.ServiceName);
builder.Services.AddSingleton(options);
builder.Services.AddFocusGuardEngine(options.Paths, new PipeAccess([options.Owner]));
builder.Services.AddHostedService<EngineService>();

using var host = builder.Build();

// Obtido antes: RunAsync descarta o host se a inicialização falhar.
var logger = host.Services.GetRequiredService<ILogger<EngineService>>();
try
{
    await host.RunAsync();
    return 0;
}
catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
{
    // Falha ao iniciar (ex.: outro motor em execução, banco inacessível). No serviço, o SCM aplica a
    // política de recuperação configurada pelo instalador (reinício).
    logger.LogCritical(ex, "O motor não pôde iniciar.");
    Console.Error.WriteLine($"FocusGuard.Worker: {ex.Message}");
    return 1;
}
