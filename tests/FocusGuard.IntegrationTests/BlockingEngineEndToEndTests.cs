using FocusGuard.Application.Blocking;
using FocusGuard.Application.Processes;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.Logging.Abstractions;

namespace FocusGuard.IntegrationTests;

/// <summary>Motor real (WMI + Win32) bloqueando somente o executável descartável.</summary>
public sealed class BlockingEngineEndToEndTests : IDisposable
{
    private readonly WmiProcessMonitor _monitor = new(NullLogger<WmiProcessMonitor>.Instance);
    private readonly BlockingEngine _engine;

    public BlockingEngineEndToEndTests()
    {
        _engine = new BlockingEngine(
            _monitor,
            new WindowsProcessController(NullLogger<WindowsProcessController>.Instance),
            TimeProvider.System,
            NullLogger<BlockingEngine>.Instance);
    }

    public void Dispose()
    {
        _engine.Dispose();
        _monitor.Dispose();
    }

    private static FocusSession Session(TimeSpan duration) =>
        FocusSession.StartTimer(
            new Profile(
                Guid.NewGuid(),
                "Teste",
                UnlockPolicy.Normal,
                [new ApplicationRule(Guid.NewGuid(), ExecutablePath.Create(TestTarget.ExecutablePath), "Alvo de teste")]),
            duration,
            TimeProvider.System.GetUtcNow());

    [Fact]
    public void Blocks_existing_and_new_instances_then_releases_after_expiry()
    {
        var blocked = new List<ProcessBlockedEventArgs>();
        using var ended = new ManualResetEventSlim();
        _engine.ProcessBlocked += (_, e) => { lock (blocked) { blocked.Add(e); } };
        _engine.SessionEnded += (_, _) => ended.Set();

        using var existing = TestTarget.Start();
        Thread.Sleep(500);

        _engine.Start(Session(TimeSpan.FromSeconds(8)));

        Assert.True(existing.WaitForExit(TimeSpan.FromSeconds(5)), "Processo já aberto não foi encerrado.");

        using var launched = TestTarget.Start();
        Assert.True(launched.WaitForExit(TimeSpan.FromSeconds(6)), "Processo novo não foi encerrado.");

        Assert.True(ended.Wait(TimeSpan.FromSeconds(15)), "Sessão não expirou.");
        Assert.Empty(_engine.ActiveSessions);

        using var afterExpiry = TestTarget.Start();
        Assert.False(afterExpiry.WaitForExit(TimeSpan.FromSeconds(3)), "Processo foi encerrado após a expiração.");

        lock (blocked)
        {
            Assert.Contains(blocked, b => b.ProcessId == existing.Id && b.Result == TerminationResult.Terminated);
            Assert.Contains(blocked, b => b.ProcessId == launched.Id && b.Result == TerminationResult.Terminated);
        }
    }
}
