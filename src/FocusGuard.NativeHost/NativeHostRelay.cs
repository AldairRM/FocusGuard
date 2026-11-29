using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using FocusGuard.Application.Web;
using FocusGuard.Infrastructure.Pipes;

namespace FocusGuard.NativeHost;

/// <summary>
/// Ponte entre a extensão (stdin/stdout, Native Messaging) e o motor (Named Pipe).
/// <list type="bullet">
/// <item>stdout é exclusivo do protocolo; diagnóstico vai para stderr.</item>
/// <item>Pedidos da extensão são validados (tamanho, JSON, tipo, versão); só leitura é repassada.</item>
/// <item>Sem o motor (serviço FocusGuard) em execução, informa <c>status: connected=false</c> e tenta reconectar; a
/// extensão mantém as últimas regras válidas.</item>
/// <item>Termina quando o navegador fecha o stdin.</item>
/// </list>
/// </summary>
internal sealed class NativeHostRelay(Stream input, Stream output, string pipeName, TextWriter log, TimeSpan reconnectDelay) : IDisposable
{
    private static readonly byte[] GetStateRequest = WebProtocol.Serialize(new { type = "getState", protocolVersion = WebProtocol.Version });
    private static readonly byte[] HelloRequest = WebProtocol.Serialize(new { type = "hello", protocolVersion = WebProtocol.Version });

    private readonly SemaphoreSlim _outputLock = new(1, 1);
    private readonly SemaphoreSlim _pipeLock = new(1, 1);
    private volatile NamedPipeClientStream? _pipe;
    private bool? _lastReportedConnected;

    /// <summary>0 = encerrado normalmente (stdin fechado); 1 = protocolo violado pela extensão.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipeLoop = Task.Run(() => PipeLoopAsync(stopping.Token), CancellationToken.None);

        int exitCode;
        try
        {
            exitCode = await InputLoopAsync(stopping.Token).ConfigureAwait(false);
        }
        finally
        {
            await stopping.CancelAsync().ConfigureAwait(false);
            _pipe?.Dispose();
        }

        try
        {
            await pipeLoop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        return exitCode;
    }

    private async Task<int> InputLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            byte[]? message;
            try
            {
                message = await MessageFraming.ReadAsync(input, WebProtocol.MaxIncomingBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                // Framing quebrado: não há como ressincronizar o fluxo.
                Log($"Mensagem inválida da extensão: {ex.Message}");
                await SendAsync(new WebErrorMessage("invalid-message", "Mensagem fora do formato ou do tamanho permitido."), cancellationToken).ConfigureAwait(false);
                return 1;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }

            if (message is null)
            {
                Log("Navegador fechou a conexão.");
                return 0;
            }

            switch (ReadType(message, out var version))
            {
                case "hello" when version != WebProtocol.Version:
                    await SendAsync(new WebErrorMessage("unsupported-version", $"Versão de protocolo suportada: {WebProtocol.Version}."), cancellationToken).ConfigureAwait(false);
                    break;

                case "hello":
                    await SendAsync(new WebHelloMessage(WebProtocol.Version, "FocusGuard.NativeHost"), cancellationToken).ConfigureAwait(false);
                    await ReportConnectionAsync(_pipe is not null, force: true, cancellationToken).ConfigureAwait(false);
                    break;

                case "getState":
                    if (!await TrySendToPipeAsync(GetStateRequest, cancellationToken).ConfigureAwait(false))
                    {
                        await ReportConnectionAsync(false, force: true, cancellationToken).ConfigureAwait(false);
                    }

                    break;

                case null:
                    Log("Mensagem da extensão sem tipo ou com JSON inválido.");
                    await SendAsync(new WebErrorMessage("invalid-message", "JSON inválido ou sem campo type."), cancellationToken).ConfigureAwait(false);
                    break;

                default:
                    await SendAsync(new WebErrorMessage("unknown-type", "Tipo de mensagem não suportado."), cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return 0;
    }

    private async Task PipeLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            // O motor roda como serviço (SYSTEM), então CurrentUserOnly não serve: a identidade do
            // servidor é conferida por PipeServerVerifier. Identificação: o servidor não age por nós.
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            try
            {
                await pipe.ConnectAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                await ReportConnectionAsync(false, force: false, cancellationToken).ConfigureAwait(false);
                await Task.Delay(reconnectDelay, cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            if (!PipeServerVerifier.IsTrusted(pipe, pipeName == WebProtocol.DefaultPipeName, out var reason))
            {
                Log($"Pipe recusado: {reason}.");
                await pipe.DisposeAsync().ConfigureAwait(false);
                await ReportConnectionAsync(false, force: false, cancellationToken).ConfigureAwait(false);
                await Task.Delay(reconnectDelay * 3, cancellationToken).ConfigureAwait(false);
                continue;
            }

            _pipe = pipe;
            Log("Conectado ao FocusGuard.");
            try
            {
                await ReportConnectionAsync(true, force: false, cancellationToken).ConfigureAwait(false);
                await TrySendToPipeAsync(HelloRequest, cancellationToken).ConfigureAwait(false);
                await TrySendToPipeAsync(GetStateRequest, cancellationToken).ConfigureAwait(false);

                while (!cancellationToken.IsCancellationRequested)
                {
                    var message = await MessageFraming.ReadAsync(pipe, WebProtocol.MaxOutgoingBytes, cancellationToken).ConfigureAwait(false);
                    if (message is null)
                    {
                        break;
                    }

                    if (ReadType(message, out _) is null)
                    {
                        Log("Mensagem inválida do FocusGuard ignorada.");
                        continue;
                    }

                    await SendRawAsync(message, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException)
            {
                Log($"Conexão com o FocusGuard perdida: {ex.Message}");
            }
            finally
            {
                _pipe = null;
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            await ReportConnectionAsync(false, force: false, cancellationToken).ConfigureAwait(false);
            await Task.Delay(reconnectDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> TrySendToPipeAsync(byte[] request, CancellationToken cancellationToken)
    {
        var pipe = _pipe;
        if (pipe is null)
        {
            return false;
        }

        await _pipeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteAsync(pipe, request, WebProtocol.MaxIncomingBytes, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            _pipeLock.Release();
        }
    }

    /// <summary>Envia <c>status</c> quando a conexão muda (ou sempre, com <paramref name="force"/>).</summary>
    private async Task ReportConnectionAsync(bool connected, bool force, CancellationToken cancellationToken)
    {
        if (!force && _lastReportedConnected == connected)
        {
            return;
        }

        _lastReportedConnected = connected;
        var message = connected
            ? "Conectado ao FocusGuard."
            : "O serviço FocusGuard não está em execução. As últimas regras recebidas continuam valendo até expirarem.";
        await SendAsync(new WebStatusMessage(connected, message), cancellationToken).ConfigureAwait(false);
    }

    private Task SendAsync<T>(T message, CancellationToken cancellationToken) =>
        SendRawAsync(WebProtocol.Serialize(message), cancellationToken);

    private async Task SendRawAsync(byte[] message, CancellationToken cancellationToken)
    {
        await _outputLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteAsync(output, message, WebProtocol.MaxOutgoingBytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _outputLock.Release();
        }
    }

    /// <summary>Tipo da mensagem (objeto JSON com <c>type</c> string) ou <c>null</c> se inválida.</summary>
    private static string? ReadType(byte[] message, out int? version)
    {
        version = null;
        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var type)
                || type.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            if (root.TryGetProperty("protocolVersion", out var v) && v.TryGetInt32(out var number))
            {
                version = number;
            }

            return type.GetString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _outputLock.Dispose();
        _pipeLock.Dispose();
    }

    private void Log(string message)
    {
        try
        {
            log.WriteLine($"[FocusGuard.NativeHost {DateTimeOffset.Now:HH:mm:ss}] {message}");
            log.Flush();
        }
        catch (IOException)
        {
        }
    }
}
