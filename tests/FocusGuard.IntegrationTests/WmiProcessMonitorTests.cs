using System.Collections.Concurrent;
using FocusGuard.Application.Processes;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.Logging.Abstractions;

namespace FocusGuard.IntegrationTests;

public class WmiProcessMonitorTests
{
    [Fact]
    public void Reports_creation_of_new_process()
    {
        using var monitor = new WmiProcessMonitor(NullLogger<WmiProcessMonitor>.Instance);
        var events = new BlockingCollection<ProcessStartedEventArgs>();
        monitor.ProcessStarted += (_, e) => events.Add(e);

        monitor.Start();
        Assert.True(monitor.IsRunning);
        Assert.NotNull(monitor.ActiveSource);

        using var target = TestTarget.Start();

        ProcessStartedEventArgs? match = null;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (match is null && events.TryTake(out var e, deadline - DateTime.UtcNow))
        {
            if (e.ProcessId == target.Id)
            {
                match = e;
            }
        }

        Assert.NotNull(match);
        Assert.Equal("FocusGuard.TestTarget.exe", match.ProcessName, ignoreCase: true);

        monitor.Stop();
        Assert.False(monitor.IsRunning);
    }
}
