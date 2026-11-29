using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using FocusGuard.Application;
using FocusGuard.Application.Blocking;
using FocusGuard.Application.Processes;
using FocusGuard.Application.Sessions;
using FocusGuard.Application.Web;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Sessions;
using FocusGuard.Domain.Websites;
using FocusGuard.Infrastructure.Persistence;
using FocusGuard.Infrastructure.Web;
using Microsoft.Extensions.Logging.Abstractions;

namespace FocusGuard.IntegrationTests;

/// <summary>
/// Motor real (SQLite temporário) + Named Pipe real + executável FocusGuard.NativeHost real, falando o
/// protocolo de Native Messaging por stdin/stdout. Pipe com nome único por teste.
/// </summary>
public sealed class WebBridgeEndToEndTests : IDisposable
{
    private const string ExtensionOrigin = "chrome-extension://bahlafldgojiijhcpplonckaegaepgnj/";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly string NativeHostPath = Path.Combine(AppContext.BaseDirectory, "FocusGuard.NativeHost.exe");

    private readonly TempDirectory _dir = new();
    private readonly string _pipeName = "FocusGuard.Web.Test." + Guid.NewGuid().ToString("N");
    private readonly BlockingEngine _engine;
    private readonly FocusService _focus;
    private readonly WebBridge _bridge;
    private readonly WebPipeServer _server;
    private readonly Profile _profile;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _hostLog = new();

    public WebBridgeEndToEndTests()
    {
        var database = new SqliteDatabase(_dir.File("focusguard.db"), NullLogger<SqliteDatabase>.Instance);
        database.Initialize();
        var profiles = new SqliteProfileRepository(database, TimeProvider.System);
        var sessions = new SqliteSessionRepository(database, NullLogger<SqliteSessionRepository>.Instance);

        _profile = new Profile(
            Guid.NewGuid(),
            "Foco web",
            UnlockPolicy.Normal,
            [],
            [
                new WebsiteRule(Guid.NewGuid(), "youtube.com", true, "/shorts", false),
                new WebsiteRule(Guid.NewGuid(), "youtube.com", true, "/shorts/permitido", true),
            ]);
        profiles.Add(_profile);

        _engine = new BlockingEngine(new IdleMonitor(), new IdleController(), TimeProvider.System, NullLogger<BlockingEngine>.Instance);
        _focus = new FocusService(_engine, profiles, sessions, TimeProvider.System, new UnlockOptions(), NullLogger<FocusService>.Instance);
        _bridge = new WebBridge(_focus, TimeProvider.System);
        _server = new WebPipeServer(_bridge, NullLogger<WebPipeServer>.Instance, _pipeName);
    }

    public void Dispose()
    {
        _server.Dispose();
        _bridge.Dispose();
        _focus.Dispose();
        _engine.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task Pipe_answers_requests_and_pushes_state_changes()
    {
        _server.Start();
        await using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(Timeout, CancellationToken.None);

        await WriteAsync(client, new { type = "hello", protocolVersion = 1 });
        Assert.Equal("FocusGuard", (await ReadUntilAsync(client, m => Type(m) == "hello")).GetProperty("sender").GetString());

        await WriteAsync(client, new { type = "getState", protocolVersion = 1 });
        Assert.Equal(0, (await ReadUntilAsync(client, m => Type(m) == "state")).GetProperty("sessions").GetArrayLength());

        var session = _focus.StartTimerSession(_profile.Id, TimeSpan.FromMinutes(10)).Session!;
        var pushed = await ReadUntilAsync(client, m => Type(m) == "state" && m.GetProperty("sessions").GetArrayLength() == 1);
        var dto = pushed.GetProperty("sessions")[0];
        Assert.Equal(session.Id, dto.GetProperty("sessionId").GetGuid());
        Assert.Equal("Foco web", dto.GetProperty("profileName").GetString());
        Assert.Equal(2, dto.GetProperty("rules").GetArrayLength());

        Assert.True(_focus.TryEndSession(session.Id).Succeeded);
        await ReadUntilAsync(client, m => Type(m) == "state" && m.GetProperty("sessions").GetArrayLength() == 0);

        // Comandos de escrita não existem; mensagens malformadas encerram a conexão.
        await WriteAsync(client, new { type = "endSession", sessionId = session.Id });
        Assert.Equal("unknown-type", (await ReadUntilAsync(client, m => Type(m) == "error")).GetProperty("code").GetString());
        await WriteRawAsync(client, "não é json"u8.ToArray());
        Assert.Null(await ReadAsync(client));
    }

    [Fact]
    public async Task Native_host_relays_state_and_reports_engine_disconnection()
    {
        _server.Start();
        var session = _focus.StartTimerSession(_profile.Id, TimeSpan.FromMinutes(10)).Session!;

        using var host = StartNativeHost();
        var stdin = host.StandardInput.BaseStream;
        var stdout = host.StandardOutput.BaseStream;

        await WriteAsync(stdin, new { type = "hello", protocolVersion = 1, extensionVersion = "0.3.0" });
        Assert.Equal("FocusGuard.NativeHost", (await ReadUntilAsync(stdout, m => Type(m) == "hello" && m.GetProperty("sender").GetString() == "FocusGuard.NativeHost")).GetProperty("sender").GetString());

        // O estado inicial pode chegar antes ou depois da resposta ao hello; pedir de novo é sempre seguro
        // (se o pipe ainda não conectou, o host pede o estado ao conectar).
        await WriteAsync(stdin, new { type = "getState", protocolVersion = 1 });
        var state = await ReadUntilAsync(stdout, m => Type(m) == "state" && m.GetProperty("sessions").GetArrayLength() == 1);
        Assert.Equal(session.Id, state.GetProperty("sessions")[0].GetProperty("sessionId").GetGuid());

        // Motor fecha: o host avisa, e a extensão mantém as últimas regras.
        _server.Dispose();
        var status = await ReadUntilAsync(stdout, m => Type(m) == "status" && !m.GetProperty("connected").GetBoolean());
        Assert.Contains("não está em execução", status.GetProperty("message").GetString(), StringComparison.Ordinal);

        // Navegador fecha a porta: o host termina normalmente.
        stdin.Close();
        Assert.True(host.WaitForExit((int)Timeout.TotalMilliseconds));
        Assert.Equal(0, host.ExitCode);
    }

    [Fact]
    public async Task Native_host_without_engine_reports_status_and_rejects_invalid_messages()
    {
        using var host = StartNativeHost();
        var stdin = host.StandardInput.BaseStream;
        var stdout = host.StandardOutput.BaseStream;

        await WriteAsync(stdin, new { type = "hello", protocolVersion = 1 });
        await ReadUntilAsync(stdout, m => Type(m) == "status" && !m.GetProperty("connected").GetBoolean());

        await WriteAsync(stdin, new { type = "hello", protocolVersion = 99 });
        Assert.Equal("unsupported-version", (await ReadUntilAsync(stdout, m => Type(m) == "error")).GetProperty("code").GetString());

        await WriteAsync(stdin, new { type = "endSession" });
        Assert.Equal("unknown-type", (await ReadUntilAsync(stdout, m => Type(m) == "error")).GetProperty("code").GetString());

        // Prefixo maior que o limite: o fluxo não pode ser ressincronizado, então o host sai com erro.
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)WebProtocol.MaxIncomingBytes + 1);
        await stdin.WriteAsync(header);
        await stdin.FlushAsync();

        Assert.Equal("invalid-message", (await ReadUntilAsync(stdout, m => Type(m) == "error")).GetProperty("code").GetString());
        Assert.True(host.WaitForExit((int)Timeout.TotalMilliseconds));
        Assert.Equal(1, host.ExitCode);
    }

    private Process StartNativeHost()
    {
        Assert.True(File.Exists(NativeHostPath), $"NativeHost não encontrado: {NativeHostPath}");
        var info = new ProcessStartInfo(NativeHostPath, ExtensionOrigin)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        info.Environment[WebProtocol.PipeNameVariable] = _pipeName;

        var process = Process.Start(info)!;
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { _hostLog.Enqueue(e.Data); } }; // diagnóstico (stderr)
        process.BeginErrorReadLine();
        return process;
    }

    private static string? Type(JsonElement message) =>
        message.TryGetProperty("type", out var type) ? type.GetString() : null;

    private static Task WriteAsync(Stream stream, object message) => WriteRawAsync(stream, WebProtocol.Serialize(message));

    private static Task WriteRawAsync(Stream stream, byte[] payload) => MessageFraming.WriteAsync(stream, payload, WebProtocol.MaxIncomingBytes);

    private static async Task<JsonElement?> ReadAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        var payload = await MessageFraming.ReadAsync(stream, WebProtocol.MaxOutgoingBytes, timeout.Token);
        if (payload is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(payload); // stdout deve conter só mensagens válidas
        return document.RootElement.Clone();
    }

    private async Task<JsonElement> ReadUntilAsync(Stream stream, Func<JsonElement, bool> predicate)
    {
        try
        {
            return await ReadUntilCoreAsync(stream, predicate);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or EndOfStreamException)
        {
            throw new TimeoutException("Mensagem esperada não chegou. stderr do host:\n" + string.Join('\n', _hostLog), ex);
        }
    }

    private static async Task<JsonElement> ReadUntilCoreAsync(Stream stream, Func<JsonElement, bool> predicate)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            var message = await ReadAsync(stream) ?? throw new EndOfStreamException("Conexão encerrada antes da mensagem esperada.");
            if (predicate(message))
            {
                return message;
            }
        }

        throw new TimeoutException("Mensagem esperada não chegou.");
    }

    private sealed class IdleMonitor : IProcessMonitor
    {
        public event EventHandler<ProcessStartedEventArgs>? ProcessStarted { add { } remove { } }

        public event EventHandler<ProcessMonitorFaultedEventArgs>? Faulted { add { } remove { } }

        public bool IsRunning => false;

        public void Start()
        {
        }

        public void Stop()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class IdleController : IProcessController
    {
        public IReadOnlyList<RunningProcess> GetRunningProcesses() => [];

        public IReadOnlyList<RunningApplication> GetRunningApplications() => [];

        public string? TryGetExecutablePath(int processId) => null;

        public TerminationResult TryTerminate(int processId, string expectedExecutablePath) => TerminationResult.NotFound;
    }
}
