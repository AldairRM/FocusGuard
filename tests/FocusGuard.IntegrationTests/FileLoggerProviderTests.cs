using FocusGuard.Infrastructure.Logging;
using Microsoft.Extensions.Logging;

namespace FocusGuard.IntegrationTests;

public sealed class FileLoggerProviderTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Writes_formatted_lines_and_respects_minimum_level()
    {
        using (var provider = new FileLoggerProvider(new FileLoggerOptions { Directory = _dir.Path }))
        {
            var logger = provider.CreateLogger("FocusGuard.Application.FocusService");
            logger.LogDebug("não deve aparecer");
            logger.LogInformation("Sessão {Id} iniciada", 42);
            logger.LogError(new InvalidOperationException("falhou"), "Erro ao salvar");
        }

        var text = File.ReadAllText(_dir.File("focusguard.log"));
        Assert.Contains("[INF] FocusService: Sessão 42 iniciada", text, StringComparison.Ordinal);
        Assert.Contains("[ERR] FocusService: Erro ao salvar", text, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException: falhou", text, StringComparison.Ordinal);
        Assert.DoesNotContain("não deve aparecer", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Rotates_by_size_and_keeps_limited_history()
    {
        var options = new FileLoggerOptions { Directory = _dir.Path, MaxFileSizeBytes = 1_000, MaxRetainedFiles = 2 };
        using (var provider = new FileLoggerProvider(options))
        {
            var logger = provider.CreateLogger("Teste");
            for (var i = 0; i < 100; i++)
            {
                logger.LogInformation("Linha {Index} com algum conteúdo para ocupar espaço no arquivo de log.", i);
            }
        }

        var files = Directory.GetFiles(_dir.Path).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new List<string> { "focusguard.1.log", "focusguard.2.log", "focusguard.log" }, files);
        Assert.All(Directory.GetFiles(_dir.Path), f => Assert.True(new FileInfo(f).Length <= 1_000));
        Assert.Contains("Linha 99 ", File.ReadAllText(_dir.File("focusguard.log")), StringComparison.Ordinal);
    }
}
