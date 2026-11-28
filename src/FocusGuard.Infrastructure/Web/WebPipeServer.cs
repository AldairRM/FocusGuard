using System.IO.Pipes;
using FocusGuard.Application.Web;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Web;

/// <summary>
/// Named Pipe local que o NativeHost usa para obter o estado das regras de sites. Só aceita
/// clientes do mesmo usuário (<see cref="PipeOptions.CurrentUserOnly"/>), limita conexões e tamanho
/// das mensagens, e só responde a pedidos de leitura (<see cref="WebBridge"/>). Envia o estado novo a
/// todos os clientes sempre que uma sessão começa ou termina. Não abre portas de rede.
/// </summary>
public sealed class WebPipeServer : IDisposable
{
    private const int MaxClients = 8;

    // Com buffer zero (padrão), cada escrita espera a leitura do outro lado: se os dois lados escrevem
    // ao mesmo tempo (resposta e novo pedido), ficam bloqueados. Pedidos cabem com folga no buffer.
    private const int PipeBufferBytes = 64 * 1024;

    private readonly WebBridge _bridge;
    private readonly ILogger<WebPipeServer> _logger;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private readonly List<Client> _clients = [];
    private Task? _acceptLoop;

    public WebPipeServer(WebBridge bridge, ILogger<WebPipeServer> logger)
        : this(bridge, logger, WebProtocol.PipeName)
    {
    }

    public WebPipeServer(WebBridge bridge, ILogger<WebPipeServer> logger, string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _bridge = bridge;
        _logger = logger;
        _pipeName = pipeName;
    }

    /// <summary>Clientes conectados mudou. Pode vir de thread de segundo plano.</summary>
    public event EventHandler? ConnectionsChanged;

    public int ConnectedClients
    {
        get
        {
            lock (_gate)
            {
                return _clients.Count;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopping.IsCancellationRequested, this);
            if (_acceptLoop is not null)
            {
                return;
            }

            _bridge.StateChanged += OnStateChanged;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_stopping.Token));
        }

        _logger.LogInformation("Pipe de regras de sites aguardando conexões ({PipeName}).", _pipeName);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    MaxClients,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    PipeBufferBytes,
                    PipeBufferBytes);
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                var client = new Client(pipe);
                pipe = null;
                lock (_gate)
                {
                    _clients.Add(client);
                }

                _logger.LogInformation("NativeHost conectado ao pipe.");
                ConnectionsChanged?.Invoke(this, EventArgs.Empty);
                _ = Task.Run(() => RunClientAsync(client, cancellationToken), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException ex)
            {
                // Todas as instâncias ocupadas ou pipe com o mesmo nome em uso: tenta de novo depois.
                _logger.LogWarning(ex, "Falha ao aguardar conexão no pipe; nova tentativa em 2 s.");
                await DelayAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(ex, "Sem permissão para criar o pipe {PipeName}; nova tentativa em 10 s.", _pipeName);
                await DelayAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (pipe is not null)
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private async Task RunClientAsync(Client client, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var request = await MessageFraming.ReadAsync(client.Pipe, WebProtocol.MaxIncomingBytes, cancellationToken).ConfigureAwait(false);
                if (request is null)
                {
                    break;
                }

                var response = _bridge.Handle(request);
                if (response is null)
                {
                    _logger.LogWarning("Mensagem malformada no pipe; conexão encerrada.");
                    break;
                }

                await client.SendAsync(response, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
            if (ex is InvalidDataException)
            {
                _logger.LogWarning(ex, "Mensagem inválida no pipe; conexão encerrada.");
            }
        }
        finally
        {
            Remove(client);
        }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        Client[] clients;
        lock (_gate)
        {
            clients = [.. _clients];
        }

        if (clients.Length == 0)
        {
            return;
        }

        var state = WebProtocol.Serialize(_bridge.CreateState());
        foreach (var client in clients)
        {
            _ = PushAsync(client, state);
        }
    }

    private async Task PushAsync(Client client, byte[] state)
    {
        try
        {
            await client.SendAsync(state, _stopping.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
            Remove(client);
        }
    }

    private void Remove(Client client)
    {
        bool removed;
        lock (_gate)
        {
            removed = _clients.Remove(client);
        }

        client.Dispose();
        if (removed)
        {
            _logger.LogInformation("NativeHost desconectado do pipe.");
            ConnectionsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        Client[] clients;
        lock (_gate)
        {
            if (_stopping.IsCancellationRequested)
            {
                return;
            }

            _stopping.Cancel();
            _bridge.StateChanged -= OnStateChanged;
            clients = [.. _clients];
            _clients.Clear();
        }

        foreach (var client in clients)
        {
            client.Dispose();
        }

        try
        {
            _acceptLoop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _stopping.Dispose();
    }

    private sealed class Client(NamedPipeServerStream pipe) : IDisposable
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private int _disposed;

        public NamedPipeServerStream Pipe { get; } = pipe;

        public async Task SendAsync(byte[] message, CancellationToken cancellationToken)
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await MessageFraming.WriteAsync(Pipe, message, WebProtocol.MaxOutgoingBytes, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                // O semáforo não é descartado: um envio em andamento ainda pode liberá-lo.
                Pipe.Dispose();
            }
        }
    }
}
