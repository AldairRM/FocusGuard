using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using FocusGuard.Application.Control;
using FocusGuard.Application.Web;
using FocusGuard.Infrastructure.Pipes;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Control;

/// <summary>O motor não está acessível (serviço parado, reiniciando ou conexão perdida).</summary>
public sealed class EngineUnavailableException(string message) : Exception(message);

/// <summary>O motor recusou o pedido no nível do protocolo (argumentos, versão, armazenamento).</summary>
public sealed class ControlCommandException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Cliente do pipe do painel: conecta e reconecta sozinho, confere que o servidor é o serviço
/// FocusGuard (ou um motor do próprio usuário), faz o <c>hello</c>, mantém o último estado recebido
/// e correlaciona pedidos e respostas. Eventos podem vir de thread de segundo plano.
/// </summary>
public sealed class ControlClient : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan UntrustedServerDelay = TimeSpan.FromSeconds(10);

    private readonly string _pipeName;
    private readonly ILogger<ControlClient> _logger;
    private readonly bool _verifyServer;
    private readonly TimeSpan _reconnectDelay;
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<ControlResponse>> _pending = new();
    private volatile NamedPipeClientStream? _pipe;
    private volatile EngineStateDto? _state;
    private volatile bool _connected;
    private int _nextId;
    private Task? _loop;

    public ControlClient(ILogger<ControlClient> logger)
        : this(ControlProtocol.PipeName, logger, verifyServer: true, TimeSpan.FromSeconds(2))
    {
    }

    public ControlClient(string pipeName, ILogger<ControlClient> logger, bool verifyServer, TimeSpan reconnectDelay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
        _logger = logger;
        _verifyServer = verifyServer;
        _reconnectDelay = reconnectDelay;
    }

    /// <summary><see cref="IsConnected"/> mudou.</summary>
    public event EventHandler? ConnectionChanged;

    public event EventHandler<EngineStateDto>? StateReceived;

    public event EventHandler<ControlEventMessage>? EventReceived;

    /// <summary>Conectado, com hello concluído e estado recebido.</summary>
    public bool IsConnected => _connected;

    /// <summary>Último estado recebido (pode ser de antes de uma desconexão).</summary>
    public EngineStateDto? State => _state;

    /// <summary>Motivo da última falha de conexão, para exibir no painel.</summary>
    public string? ConnectionProblem { get; private set; }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_stopping.IsCancellationRequested, this);
        _loop ??= Task.Run(() => RunAsync(_stopping.Token));
    }

    /// <summary>
    /// Envia um comando e retorna o resultado. Lança <see cref="EngineUnavailableException"/> sem
    /// conexão e <see cref="ControlCommandException"/> se o motor recusar o pedido.
    /// </summary>
    public Task<TResult> SendAsync<TResult>(string command, object? args = null, CancellationToken cancellationToken = default)
    {
        if (!_connected)
        {
            throw new EngineUnavailableException("O serviço FocusGuard não está conectado.");
        }

        return SendCoreAsync<TResult>(command, args, cancellationToken);
    }

    private async Task<TResult> SendCoreAsync<TResult>(string command, object? args, CancellationToken cancellationToken)
    {
        var pipe = _pipe ?? throw new EngineUnavailableException("O serviço FocusGuard não está conectado.");
        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<ControlResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        try
        {
            var request = new ControlRequest(id, command, args is null ? null : ControlProtocol.ToElement(args));
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await MessageFraming.WriteAsync(pipe, ControlProtocol.Serialize(request), ControlProtocol.MaxRequestBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                throw new EngineUnavailableException("A conexão com o serviço FocusGuard foi perdida.");
            }
            finally
            {
                _writeLock.Release();
            }

            ControlResponse response;
            try
            {
                response = await completion.Task.WaitAsync(RequestTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new EngineUnavailableException("O serviço FocusGuard não respondeu a tempo.");
            }

            if (response.Error is not null)
            {
                throw new ControlCommandException(response.Error, response.Message ?? response.Error);
            }

            if (response.Result is not { } result)
            {
                throw new ControlCommandException(ControlErrors.Internal, "Resposta sem resultado.");
            }

            try
            {
                return result.Deserialize<TResult>(ControlProtocol.JsonOptions)
                    ?? throw new ControlCommandException(ControlErrors.Internal, "Resposta vazia.");
            }
            catch (JsonException ex)
            {
                throw new ControlCommandException(ControlErrors.Internal, $"Resposta inválida do serviço: {ex.Message}");
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = _reconnectDelay;
            try
            {
                delay = await ConnectAndRunAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or EngineUnavailableException
                                           or ControlCommandException or InvalidDataException or JsonException or ObjectDisposedException)
            {
                ConnectionProblem = ex is UnauthorizedAccessException
                    ? "Acesso negado ao serviço FocusGuard: ele foi instalado para outro usuário."
                    : "O serviço FocusGuard não está em execução.";
                _logger.LogDebug(ex, "Sem conexão com o motor.");
            }
            finally
            {
                Disconnect();
            }

            try
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Uma conexão completa; retorna o atraso até a próxima tentativa.</summary>
    private async Task<TimeSpan> ConnectAndRunAsync(CancellationToken cancellationToken)
    {
        // Identificação (não impersonação): o servidor só pode consultar quem somos, não agir por nós.
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(ConnectTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (_verifyServer && !PipeServerVerifier.IsTrusted(pipe, _pipeName == ControlProtocol.DefaultPipeName, out var reason))
        {
            _logger.LogError("Pipe {PipeName} recusado: {Reason}.", _pipeName, reason);
            ConnectionProblem = $"Conexão recusada: {reason}.";
            await pipe.DisposeAsync().ConfigureAwait(false);
            return UntrustedServerDelay;
        }

        _pipe = pipe;
        var reader = Task.Run(() => ReadLoopAsync(pipe, cancellationToken), CancellationToken.None);

        var hello = await SendCoreAsync<HelloResult>(ControlCommands.Hello, new HelloArgs(ControlProtocol.Version), cancellationToken).ConfigureAwait(false);
        if (hello.ProtocolVersion != ControlProtocol.Version)
        {
            throw new ControlCommandException(ControlErrors.UnsupportedVersion, "Versão do serviço incompatível.");
        }

        var state = await SendCoreAsync<EngineStateDto>(ControlCommands.GetState, null, cancellationToken).ConfigureAwait(false);
        _state = state;
        ConnectionProblem = null;
        _connected = true;
        _logger.LogInformation("Conectado ao motor ({Server}).", hello.Server);
        ConnectionChanged?.Invoke(this, EventArgs.Empty);
        StateReceived?.Invoke(this, state);

        await reader.ConfigureAwait(false);
        ConnectionProblem = "A conexão com o serviço FocusGuard foi perdida.";
        return _reconnectDelay;
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await MessageFraming.ReadAsync(pipe, ControlProtocol.MaxMessageBytes, cancellationToken).ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                Dispatch(message);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
            _logger.LogDebug(ex, "Leitura do pipe do motor encerrada.");
        }
        finally
        {
            FailPending();
        }
    }

    private void Dispatch(byte[] message)
    {
        try
        {
            using var document = JsonDocument.Parse(message);
            var type = document.RootElement.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            switch (type)
            {
                case "response":
                    var response = document.RootElement.Deserialize<ControlResponse>(ControlProtocol.JsonOptions);
                    if (response is not null && _pending.TryGetValue(response.Id, out var completion))
                    {
                        completion.TrySetResult(response);
                    }

                    break;

                case "state":
                    if (document.RootElement.Deserialize<ControlStateMessage>(ControlProtocol.JsonOptions)?.State is { } state)
                    {
                        _state = state;
                        if (_connected)
                        {
                            StateReceived?.Invoke(this, state);
                        }
                    }

                    break;

                case "event":
                    if (document.RootElement.Deserialize<ControlEventMessage>(ControlProtocol.JsonOptions) is { } controlEvent)
                    {
                        EventReceived?.Invoke(this, controlEvent);
                    }

                    break;

                default:
                    _logger.LogWarning("Mensagem do motor com tipo desconhecido ignorada.");
                    break;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Mensagem inválida do motor ignorada.");
        }
    }

    private void FailPending()
    {
        foreach (var (id, completion) in _pending)
        {
            if (_pending.TryRemove(id, out _))
            {
                completion.TrySetException(new EngineUnavailableException("A conexão com o serviço FocusGuard foi perdida."));
            }
        }
    }

    private void Disconnect()
    {
        var pipe = _pipe;
        _pipe = null;
        pipe?.Dispose();
        FailPending();

        if (_connected)
        {
            _connected = false;
            _logger.LogInformation("Desconectado do motor.");
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_stopping.IsCancellationRequested)
        {
            return;
        }

        _stopping.Cancel();
        _pipe?.Dispose();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _stopping.Dispose();
    }
}
