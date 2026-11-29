using FocusGuard.Application.Web;
using FocusGuard.Infrastructure.Pipes;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Web;

/// <summary>
/// Named Pipe local que o NativeHost usa para obter o estado das regras de sites. Só aceita os
/// usuários de <see cref="PipeAccess"/>, limita conexões e tamanho das mensagens, e só responde a
/// pedidos de leitura (<see cref="WebBridge"/>). Envia o estado novo a todos os clientes sempre que
/// uma sessão começa ou termina. Não abre portas de rede.
/// </summary>
public sealed class WebPipeServer : IExtensionConnections, IDisposable
{
    private readonly WebBridge _bridge;
    private readonly LocalPipeServer _server;
    private int _started;

    public WebPipeServer(WebBridge bridge, ILogger<WebPipeServer> logger)
        : this(bridge, logger, WebProtocol.PipeName, PipeAccess.CurrentUser())
    {
    }

    public WebPipeServer(WebBridge bridge, ILogger<WebPipeServer> logger, string pipeName)
        : this(bridge, logger, pipeName, PipeAccess.CurrentUser())
    {
    }

    public WebPipeServer(WebBridge bridge, ILogger<WebPipeServer> logger, string pipeName, PipeAccess access)
    {
        _bridge = bridge;
        _server = new LocalPipeServer(
            new LocalPipeServerOptions
            {
                PipeName = pipeName,
                ClientDescription = "NativeHost",
                Access = access,
                MaxIncomingBytes = WebProtocol.MaxIncomingBytes,
                MaxOutgoingBytes = WebProtocol.MaxOutgoingBytes,
            },
            HandleAsync,
            logger);
        _server.ConnectionsChanged += OnConnectionsChanged;
    }

    /// <summary>Clientes conectados mudou. Pode vir de thread de segundo plano.</summary>
    public event EventHandler? ConnectionsChanged;

    public int ConnectedClients => _server.ConnectedClients;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _bridge.StateChanged += OnStateChanged;
        }

        _server.Start();
    }

    private async Task<bool> HandleAsync(PipeConnection connection, byte[] request, CancellationToken cancellationToken)
    {
        var response = _bridge.Handle(request);
        if (response is null)
        {
            return false;
        }

        await connection.SendAsync(response, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (_server.ConnectedClients > 0)
        {
            _server.Broadcast(WebProtocol.Serialize(_bridge.CreateState()));
        }
    }

    private void OnConnectionsChanged(object? sender, EventArgs e) => ConnectionsChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        _bridge.StateChanged -= OnStateChanged;
        _server.ConnectionsChanged -= OnConnectionsChanged;
        _server.Dispose();
    }
}
