using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using FocusGuard.Application.Control;
using FocusGuard.Application.Sessions;
using FocusGuard.Application.Web;
using FocusGuard.Domain.Sessions;
using FocusGuard.Infrastructure;
using FocusGuard.Infrastructure.Control;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Pipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FocusGuard.IntegrationTests;

/// <summary>
/// Pipe do painel com o motor real (SQLite temporário) e o executável FocusGuard.Worker real em modo
/// console. Pipes com nomes únicos; nenhum serviço é registrado e nenhum programa real é encerrado.
/// </summary>
public sealed class ControlEndToEndTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly string WorkerPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.Worker.exe");

    private readonly TempDirectory _dir = new();
    private readonly string _controlPipe = "FocusGuard.Control.Test." + Guid.NewGuid().ToString("N");
    private readonly string _webPipe = "FocusGuard.Web.Test." + Guid.NewGuid().ToString("N");
    private readonly List<Process> _workers = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _workerLog = new();

    public void Dispose()
    {
        foreach (var worker in _workers)
        {
            if (!worker.HasExited)
            {
                worker.Kill();
                worker.WaitForExit(5000);
            }

            worker.Dispose();
        }

        _dir.Dispose();
    }

    [Fact]
    public async Task Client_controls_the_engine_and_receives_pushed_state()
    {
        using var provider = CreateEngine(PipeAccess.CurrentUser(), out var server);
        using var serverScope = server;
        server.Start();
        using var client = new ControlClient(_controlPipe, NullLogger<ControlClient>.Instance, verifyServer: true, TimeSpan.FromMilliseconds(200));
        var states = new List<EngineStateDto>();
        client.StateReceived += (_, s) => { lock (states) { states.Add(s); } };
        client.Start();
        await WaitUntilAsync(() => client.IsConnected);

        var created = await client.CreateProfileAsync("Integração");
        Assert.True(created.Succeeded);
        var site = await client.AddWebsiteAsync(created.ProfileId!.Value, "youtube.com/shorts", includeSubdomains: true, isException: false);
        Assert.True(site.Succeeded, site.Error + " " + site.Detail);

        var started = await client.StartTimerSessionAsync(created.ProfileId.Value, TimeSpan.FromMinutes(10));
        Assert.True(started.Succeeded);

        // O estado novo chega sem ser pedido (push).
        await WaitUntilAsync(() => client.State?.Sessions.Any(s => s.Id == started.Session!.Id) == true);
        Assert.Contains(client.State!.Profiles, p => p.Name == "Integração" && p.WebsiteRules.Count == 1);

        var end = await client.EndSessionAsync(started.Session!.Id, null);
        Assert.Equal(EndSessionStatus.Ended, end.Status);
        await WaitUntilAsync(() => client.State?.Sessions.Count == 0);

        // Argumentos inválidos são recusados pelo motor (o cliente recebe exceção tipada).
        var error = await Assert.ThrowsAsync<ControlCommandException>(() => client.DeleteProfileAsync(Guid.Empty));
        Assert.Equal(ControlErrors.InvalidArguments, error.Code);
    }

    [Fact]
    public async Task Pipe_enforces_hello_and_closes_on_malformed_or_oversized_messages()
    {
        using var provider = CreateEngine(PipeAccess.CurrentUser(), out var server);
        using var serverScope = server;
        server.Start();

        await using (var pipe = await ConnectRawAsync())
        {
            await WriteAsync(pipe, new ControlRequest(1, ControlCommands.GetState));
            Assert.Equal(ControlErrors.HelloRequired, (await ReadResponseAsync(pipe)).Error);

            await WriteAsync(pipe, new ControlRequest(2, ControlCommands.Hello, ControlProtocol.ToElement(new HelloArgs(ControlProtocol.Version))));
            Assert.Null((await ReadResponseAsync(pipe)).Error);

            await WriteAsync(pipe, new ControlRequest(3, "system.exec", ControlProtocol.ToElement(new { command = "cmd.exe /c calc" })));
            Assert.Equal(ControlErrors.UnknownCommand, (await ReadResponseAsync(pipe)).Error);

            await MessageFraming.WriteAsync(pipe, "não é json"u8.ToArray(), ControlProtocol.MaxRequestBytes);
            Assert.Null(await ReadAsync(pipe));
        }

        await using (var pipe = await ConnectRawAsync())
        {
            var header = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)ControlProtocol.MaxRequestBytes + 1);
            await pipe.WriteAsync(header);
            await pipe.FlushAsync();
            Assert.Null(await ReadAsync(pipe));
        }
    }

    [Fact]
    public async Task Unauthorized_users_are_disconnected_without_any_response()
    {
        // Só SYSTEM autorizado. Aqui o servidor roda como o próprio usuário do teste, dono do pipe, então
        // a ACL ainda o deixa abrir; a identidade conferida no servidor recusa o primeiro comando. (No
        // serviço, o servidor é SYSTEM e a ACL já barra outros usuários ao abrir o pipe.)
        using var provider = CreateEngine(new PipeAccess([new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)]), out var server);
        using var serverScope = server;
        server.Start();

        await using var pipe = await ConnectRawAsync();
        await WriteAsync(pipe, new ControlRequest(1, ControlCommands.Hello, ControlProtocol.ToElement(new HelloArgs(ControlProtocol.Version))));
        Assert.Null(await ReadAsync(pipe));
        Assert.Equal(0, server.ConnectedClients);
    }

    [Fact]
    public void Verifier_trusts_own_process_only_on_non_default_pipes_when_the_service_is_installed()
    {
        using var provider = CreateEngine(PipeAccess.CurrentUser(), out var server);
        using var serverScope = server;
        server.Start();
        using var pipe = new NamedPipeClientStream(".", _controlPipe, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
        pipe.Connect((int)Timeout.TotalMilliseconds);

        Assert.True(PipeServerVerifier.IsTrusted(pipe, isDefaultPipe: false, out var reason), reason);
        var serviceInstalled = PipeServerVerifier.QueryService(PipeServerVerifier.ServiceName, out _);
        Assert.Equal(!serviceInstalled, PipeServerVerifier.IsTrusted(pipe, isDefaultPipe: true, out reason));
    }

    [Fact]
    public async Task Worker_process_restores_the_session_after_a_crash_and_refuses_a_second_instance()
    {
        var first = StartWorker();
        using var client = new ControlClient(_controlPipe, NullLogger<ControlClient>.Instance, verifyServer: true, TimeSpan.FromMilliseconds(300));
        client.Start();
        await WaitUntilAsync(() => client.IsConnected);

        var profile = await client.CreateProfileAsync("Worker");
        await client.AddWebsiteAsync(profile.ProfileId!.Value, "reddit.com", includeSubdomains: true, isException: false);
        await client.SetUnlockPolicyAsync(profile.ProfileId.Value, UnlockLevel.Strict, null);
        var session = (await client.StartTimerSessionAsync(profile.ProfileId.Value, TimeSpan.FromMinutes(30))).Session!;

        // Segundo motor com os mesmos pipes: recusa iniciar (código 1).
        var second = StartWorker();
        Assert.True(second.WaitForExit((int)Timeout.TotalMilliseconds), Log("O segundo motor não saiu."));
        Assert.Equal(1, second.ExitCode);

        // Queda do motor (equivale a reiniciar o serviço ou o Windows): o painel perde a conexão.
        first.Kill();
        first.WaitForExit(5000);
        await WaitUntilAsync(() => !client.IsConnected);
        await Assert.ThrowsAsync<EngineUnavailableException>(() => client.GetStateAsync());

        // Novo motor: a sessão rigorosa volta com o mesmo fim, sem reiniciar a contagem, e o painel reconecta sozinho.
        StartWorker();
        await WaitUntilAsync(() => client.IsConnected && client.State?.Sessions.Count == 1);
        var restored = Assert.Single(client.State!.Sessions);
        Assert.Equal(session.Id, restored.Id);
        // O banco guarda milissegundos; o fim é o mesmo, sem reiniciar a contagem.
        Assert.InRange((restored.EndsAtUtc - session.EndsAtUtc).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
        Assert.Equal(UnlockLevel.Strict, restored.UnlockLevel);

        // A regra continua no motor, não no painel: encerrar antes do fim segue recusado.
        Assert.Equal(EndSessionStatus.NotAllowed, (await client.EndSessionAsync(session.Id, null)).Status);
    }

    [Fact]
    public void Worker_refuses_unknown_arguments_and_invalid_owner()
    {
        foreach (var args in new[] { "--qualquer", "--owner-sid", "--owner-sid S-1-5-18", "--owner-sid abc" })
        {
            var worker = StartWorker(args);
            Assert.True(worker.WaitForExit((int)Timeout.TotalMilliseconds), Log($"Worker com '{args}' não saiu."));
            Assert.Equal(2, worker.ExitCode);
        }
    }

    private ServiceProvider CreateEngine(PipeAccess access, out ControlPipeServer server)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddFocusGuardEngine(new FocusGuardPaths(_dir.Path), access);
        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<SqliteDatabase>().Initialize();
        server = new ControlPipeServer(
            provider.GetRequiredService<ControlDispatcher>(), access, provider.GetRequiredService<ILogger<ControlPipeServer>>(), _controlPipe);
        return provider;
    }

    private Process StartWorker(string arguments = "")
    {
        Assert.True(File.Exists(WorkerPath), $"Worker não encontrado: {WorkerPath}");
        var info = new ProcessStartInfo(WorkerPath, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        info.Environment[FocusGuardPaths.DataDirectoryVariable] = _dir.Path;
        info.Environment[ControlProtocol.PipeNameVariable] = _controlPipe;
        info.Environment[WebProtocol.PipeNameVariable] = _webPipe;

        var process = Process.Start(info)!;
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { _workerLog.Enqueue(e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { _workerLog.Enqueue(e.Data); } };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _workers.Add(process);
        return process;
    }

    private string Log(string message) => message + "\nSaída do Worker:\n" + string.Join('\n', _workerLog);

    private async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(Log("Condição não atingida a tempo."));
            }

            await Task.Delay(50);
        }
    }

    private async Task<NamedPipeClientStream> ConnectRawAsync()
    {
        var pipe = new NamedPipeClientStream(".", _controlPipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(Timeout, CancellationToken.None);
        return pipe;
    }

    private static Task WriteAsync(Stream stream, ControlRequest request) =>
        MessageFraming.WriteAsync(stream, ControlProtocol.Serialize(request), ControlProtocol.MaxRequestBytes);

    private static async Task<JsonElement?> ReadAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        try
        {
            var payload = await MessageFraming.ReadAsync(stream, ControlProtocol.MaxMessageBytes, timeout.Token);
            if (payload is null)
            {
                return null;
            }

            using var document = JsonDocument.Parse(payload);
            return document.RootElement.Clone();
        }
        catch (IOException)
        {
            // Servidor fechou a conexão (pipe quebrado).
            return null;
        }
    }

    private static async Task<ControlResponse> ReadResponseAsync(Stream stream)
    {
        while (true)
        {
            var message = await ReadAsync(stream) ?? throw new EndOfStreamException("Conexão encerrada antes da resposta.");
            if (message.GetProperty("type").GetString() == "response")
            {
                return message.Deserialize<ControlResponse>(ControlProtocol.JsonOptions)!;
            }
        }
    }
}
