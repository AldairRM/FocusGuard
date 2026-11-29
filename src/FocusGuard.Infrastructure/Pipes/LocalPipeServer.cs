using System.IO.Pipes;
using System.Security.Principal;
using FocusGuard.Application.Web;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Infrastructure.Pipes;

public sealed class LocalPipeServerOptions
{
    public required string PipeName { get; init; }

    /// <summary>Nome do tipo de cliente nos logs (ex.: "painel", "NativeHost").</summary>
    public required string ClientDescription { get; init; }

    public required PipeAccess Access { get; init; }

    public int MaxClients { get; init; } = 8;

    public required int MaxIncomingBytes { get; init; }

    public required int MaxOutgoingBytes { get; init; }

    /// <summary>Prazo para o cliente enviar a primeira mensagem (identificação).</summary>
    public TimeSpan FirstMessageTimeout { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>Cliente identificado e autorizado de um <see cref="LocalPipeServer"/>.</summary>
public sealed class PipeConnection : IDisposable
{
    private readonly NamedPipeServerStream _pipe;
    private readonly int _maxOutgoingBytes;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _disposed;

    internal PipeConnection(NamedPipeServerStream pipe, SecurityIdentifier user, int maxOutgoingBytes)
    {
        _pipe = pipe;
        User = user;
        _maxOutgoingBytes = maxOutgoingBytes;
    }

    public SecurityIdentifier User { get; }

    /// <summary>Estado do protocolo para esta conexão (definido pelo manipulador).</summary>
    public object? State { get; set; }

    internal NamedPipeServerStream Pipe => _pipe;

    public async Task SendAsync(byte[] message, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteAsync(_pipe, message, _maxOutgoingBytes, cancellationToken).ConfigureAwait(false);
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
            _pipe.Dispose();
        }
    }
}

/// <summary>
/// Servidor de Named Pipe local com framing de 32 bits, usado pelo pipe do painel e pelo do
/// NativeHost:
/// <list type="bullet">
/// <item>ACL restrita aos usuários autorizados, sem acesso pela rede (<see cref="PipeAccess"/>);</item>
/// <item>identidade do cliente conferida (impersonação em nível de identificação) após a primeira
/// mensagem; cliente não autorizado é desconectado sem resposta;</item>
/// <item>limite de conexões e de tamanho das mensagens; mensagem inválida encerra a conexão;</item>
/// <item>envio do estado a todos os clientes (<see cref="Broadcast"/>). Não abre portas de rede.</item>
/// </list>
/// </summary>
public sealed class LocalPipeServer : IDisposable
{
    // Com buffer zero (padrão), cada escrita espera a leitura do outro lado: se os dois lados escrevem
    // ao mesmo tempo (resposta e novo pedido), ficam bloqueados. Pedidos cabem com folga no buffer.
    private const int PipeBufferBytes = 64 * 1024;

    private readonly LocalPipeServerOptions _options;
    private readonly Func<PipeConnection, byte[], CancellationToken, Task<bool>> _handler;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private readonly List<PipeConnection> _clients = [];
    private int _pendingClients;
    private Task? _acceptLoop;

    /// <param name="handler">Processa uma mensagem; retorna <c>false</c> para encerrar a conexão.</param>
    public LocalPipeServer(LocalPipeServerOptions options, Func<PipeConnection, byte[], CancellationToken, Task<bool>> handler, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.PipeName);
        _options = options;
        _handler = handler;
        _logger = logger;
    }

    /// <summary>Cliente autorizado conectou ou saiu. Pode vir de thread de segundo plano.</summary>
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

            _acceptLoop = Task.Run(() => AcceptLoopAsync(_stopping.Token));
        }

        _logger.LogInformation("Pipe {PipeName} aguardando conexões ({Clients}).", _options.PipeName, _options.ClientDescription);
    }

    /// <summary>Envia a mensagem a todos os clientes autorizados; falhas desconectam o cliente.</summary>
    public void Broadcast(byte[] message)
    {
        PipeConnection[] clients;
        lock (_gate)
        {
            clients = [.. _clients];
        }

        foreach (var client in clients)
        {
            _ = PushAsync(client, message);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                var options = PipeOptions.Asynchronous;
                lock (_gate)
                {
                    // Sem nenhuma instância aberta, exige ser o primeiro: se outro processo já criou um
                    // pipe com este nome (tentativa de se passar pelo motor), a criação falha.
                    if (_clients.Count == 0 && _pendingClients == 0)
                    {
                        options |= PipeOptions.FirstPipeInstance;
                    }
                }

                pipe = NamedPipeServerStreamAcl.Create(
                    _options.PipeName,
                    PipeDirection.InOut,
                    _options.MaxClients,
                    PipeTransmissionMode.Byte,
                    options,
                    PipeBufferBytes,
                    PipeBufferBytes,
                    _options.Access.CreateSecurity());
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                Interlocked.Increment(ref _pendingClients);
                var accepted = pipe;
                pipe = null;
                _ = Task.Run(() => RunClientAsync(accepted, cancellationToken), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException ex)
            {
                // Todas as instâncias ocupadas: tenta de novo depois.
                _logger.LogWarning(ex, "Falha ao aguardar conexão no pipe {PipeName}; nova tentativa em 2 s.", _options.PipeName);
                await DelayAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(ex, "Não foi possível criar o pipe {PipeName}: outro processo pode estar usando o nome. Nova tentativa em 10 s.", _options.PipeName);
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

    private async Task RunClientAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        PipeConnection? connection = null;
        try
        {
            byte[]? first;
            using (var firstMessage = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                firstMessage.CancelAfter(_options.FirstMessageTimeout);
                first = await MessageFraming.ReadAsync(pipe, _options.MaxIncomingBytes, firstMessage.Token).ConfigureAwait(false);
            }

            if (first is null)
            {
                return;
            }

            // A impersonação só é possível depois de ler dados do cliente.
            var user = IdentifyClient(pipe);
            if (!_options.Access.IsAllowed(user))
            {
                _logger.LogWarning("Conexão recusada no pipe {PipeName}: usuário {User} não autorizado.", _options.PipeName, user?.Value ?? "(desconhecido)");
                return;
            }

            connection = new PipeConnection(pipe, user!, _options.MaxOutgoingBytes);
            lock (_gate)
            {
                _clients.Add(connection);
            }

            _logger.LogInformation("Cliente ({Clients}) conectado ao pipe {PipeName}.", _options.ClientDescription, _options.PipeName);
            ConnectionsChanged?.Invoke(this, EventArgs.Empty);

            var message = first;
            while (message is not null && !cancellationToken.IsCancellationRequested)
            {
                if (!await _handler(connection, message, cancellationToken).ConfigureAwait(false))
                {
                    _logger.LogWarning("Mensagem malformada no pipe {PipeName}; conexão encerrada.", _options.PipeName);
                    break;
                }

                message = await MessageFraming.ReadAsync(pipe, _options.MaxIncomingBytes, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
            if (ex is InvalidDataException)
            {
                _logger.LogWarning(ex, "Mensagem inválida no pipe {PipeName}; conexão encerrada.", _options.PipeName);
            }
        }
        finally
        {
            if (connection is null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                Remove(connection);
            }

            // Só depois de fechar a instância: a próxima criação pode exigir ser a primeira.
            Interlocked.Decrement(ref _pendingClients);
        }
    }

    private static SecurityIdentifier? IdentifyClient(NamedPipeServerStream pipe)
    {
        SecurityIdentifier? user = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent(System.Security.Principal.TokenAccessLevels.Query);
                user = identity.User;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }

        return user;
    }

    private async Task PushAsync(PipeConnection client, byte[] message)
    {
        try
        {
            await client.SendAsync(message, _stopping.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
            Remove(client);
        }
    }

    private void Remove(PipeConnection client)
    {
        bool removed;
        lock (_gate)
        {
            removed = _clients.Remove(client);
        }

        client.Dispose();
        if (removed)
        {
            _logger.LogInformation("Cliente ({Clients}) desconectado do pipe {PipeName}.", _options.ClientDescription, _options.PipeName);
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
        PipeConnection[] clients;
        lock (_gate)
        {
            if (_stopping.IsCancellationRequested)
            {
                return;
            }

            _stopping.Cancel();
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
}
