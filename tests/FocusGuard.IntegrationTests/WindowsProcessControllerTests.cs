using FocusGuard.Application.Processes;
using FocusGuard.Infrastructure.Windows;
using Microsoft.Extensions.Logging.Abstractions;

namespace FocusGuard.IntegrationTests;

public class WindowsProcessControllerTests
{
    private readonly WindowsProcessController _controller = new(NullLogger<WindowsProcessController>.Instance);

    [Fact]
    public void Reads_full_executable_path_of_running_process()
    {
        using var target = TestTarget.Start();

        var path = _controller.TryGetExecutablePath(target.Id);

        Assert.Equal(TestTarget.ExecutablePath, path, ignoreCase: true);
        Assert.Contains(_controller.GetRunningProcesses(), p => p.ProcessId == target.Id && p.ProcessName == "FocusGuard.TestTarget");
    }

    [Fact]
    public void Lists_running_applications_with_paths()
    {
        using var target = TestTarget.Start();

        var apps = _controller.GetRunningApplications();

        var app = Assert.Single(apps, a => a.ProcessId == target.Id);
        Assert.Equal(TestTarget.ExecutablePath, app.ExecutablePath, ignoreCase: true);
        Assert.False(app.HasVisibleWindow); // iniciado com CreateNoWindow
    }

    [Fact]
    public void Refuses_to_terminate_when_identity_does_not_match()
    {
        using var target = TestTarget.Start();

        var result = _controller.TryTerminate(target.Id, @"C:\Games\Steam\steam.exe");

        Assert.Equal(TerminationResult.IdentityMismatch, result);
        Assert.False(target.Process.HasExited);
    }

    [Fact]
    public void Terminates_process_with_confirmed_identity()
    {
        using var target = TestTarget.Start();

        var result = _controller.TryTerminate(target.Id, TestTarget.ExecutablePath.ToUpperInvariant());

        Assert.Equal(TerminationResult.Terminated, result);
        Assert.True(target.WaitForExit(TimeSpan.FromSeconds(5)));
        Assert.Equal(0xF0C5, target.Process.ExitCode);
    }

    [Fact]
    public void Reports_not_found_for_exited_process()
    {
        int id;
        using (var target = TestTarget.Start())
        {
            id = target.Id;
        }

        Assert.Equal(TerminationResult.NotFound, _controller.TryTerminate(id, TestTarget.ExecutablePath));
    }

    [Fact]
    public void Never_terminates_own_process()
    {
        Assert.Equal(TerminationResult.Protected, _controller.TryTerminate(Environment.ProcessId, Environment.ProcessPath!));
    }
}
