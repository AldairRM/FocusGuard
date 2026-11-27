using System.Diagnostics;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FocusGuard.IntegrationTests;

/// <summary>Processo descartável iniciado pelos testes. Sempre encerrado no Dispose.</summary>
internal sealed class TestTarget : IDisposable
{
    public static string ExecutablePath { get; } = Path.Combine(AppContext.BaseDirectory, "FocusGuard.TestTarget.exe");

    private TestTarget(Process process) => Process = process;

    public Process Process { get; }

    public int Id => Process.Id;

    public static TestTarget Start(string? executablePath = null)
    {
        var path = executablePath ?? ExecutablePath;
        Assert.True(File.Exists(path), $"Alvo de teste não encontrado: {path}");

        // Tempo de vida limitado: mesmo que o teste falhe, o processo some sozinho.
        var process = Process.Start(new ProcessStartInfo(path, "120")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        return new TestTarget(process);
    }

    public bool WaitForExit(TimeSpan timeout) => Process.WaitForExit(timeout);

    public void Dispose()
    {
        try
        {
            if (!Process.HasExited)
            {
                Process.Kill();
                Process.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
        }

        Process.Dispose();
    }
}
