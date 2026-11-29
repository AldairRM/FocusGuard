using FocusGuard.Application.Control;
using FocusGuard.Infrastructure.Pipes;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Control;

/// <summary>
/// Named Pipe do painel (<see cref="ControlProtocol"/>). Repassa cada pedido ao
/// <see cref="ControlDispatcher"/>, que valida e executa; envia o estado e os acontecimentos a todos os
/// painéis conectados. Só os usuários de <see cref="PipeAccess"/> conectam.
/// </summary>
public sealed class ControlPipeServer : IDisposable
{
    private readonly ControlDispatcher _dispatcher;
    private readonly LocalPipeServer _server;
    private int _started;

    public ControlPipeServer(ControlDispatcher dispatcher, PipeAccess access, ILogger<ControlPipeServer> logger)
        : this(dispatcher, access, logger, ControlProtocol.PipeName)
    {
    }

    public ControlPipeServer(ControlDispatcher dispatcher, PipeAccess access, ILogger<ControlPipeServer> logger, string pipeName)
    {
        _dispatcher = dispatcher;
        _server = new LocalPipeServer(
            new LocalPipeServerOptions
            {
                PipeName = pipeName,
                ClientDescription = "painel",
                Access = access,
                MaxIncomingBytes = ControlProtocol.MaxRequestBytes,
                MaxOutgoingBytes = ControlProtocol.MaxMessageBytes,
            },
            HandleAsync,
            logger);
    }

    public int ConnectedClients => _server.ConnectedClients;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _dispatcher.StateChanged += OnStateChanged;
            _dispatcher.EventRaised += OnEventRaised;
        }

        _server.Start();
    }

    private async Task<bool> HandleAsync(PipeConnection connection, byte[] request, CancellationToken cancellationToken)
    {
        var state = connection.State as ControlConnectionState ?? new ControlConnectionState();
        connection.State = state;

        // PBKDF2 (senha) é lento de propósito: fora da thread de leitura do pipe.
        var response = await Task.Run(() => _dispatcher.Handle(request, state), cancellationToken).ConfigureAwait(false);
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
            _server.Broadcast(_dispatcher.SerializeState());
        }
    }

    private void OnEventRaised(object? sender, ControlEventMessage e)
    {
        if (_server.ConnectedClients > 0)
        {
            _server.Broadcast(ControlProtocol.Serialize(e));
        }
    }

    public void Dispose()
    {
        _dispatcher.StateChanged -= OnStateChanged;
        _dispatcher.EventRaised -= OnEventRaised;
        _server.Dispose();
    }
}
