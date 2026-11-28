using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FocusGuard.Application.Web;

/// <summary>
/// Contrato local entre motor, NativeHost e extensão (versão 1). Mensagens JSON UTF-8 com prefixo de
/// 32 bits little-endian, igual ao Native Messaging; o mesmo framing é usado no Named Pipe.
/// A extensão só lê o estado: não há comando que encerre sessões ou altere regras.
/// </summary>
public static class WebProtocol
{
    public const int Version = 1;

    /// <summary>Pipe local do motor (somente o usuário atual pode conectar).</summary>
    public const string DefaultPipeName = "FocusGuard.Web.v1";

    /// <summary>Substitui o nome do pipe (testes de integração isolados).</summary>
    public const string PipeNameVariable = "FOCUSGUARD_PIPE_NAME";

    /// <summary>Nome do host registrado no navegador.</summary>
    public const string NativeHostName = "com.focusguard.host";

    /// <summary>Limite do navegador para mensagens do host para a extensão (1 MB).</summary>
    public const int MaxOutgoingBytes = 1024 * 1024;

    /// <summary>Pedidos da extensão são pequenos; qualquer coisa maior é inválida.</summary>
    public const int MaxIncomingBytes = 64 * 1024;

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string PipeName =>
        Environment.GetEnvironmentVariable(PipeNameVariable) is { Length: > 0 } name ? name : DefaultPipeName;

    public static byte[] Serialize<T>(T message) => JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
}

/// <summary>Leitura e escrita de mensagens com prefixo de tamanho (uint32 little-endian).</summary>
public static class MessageFraming
{
    /// <summary>
    /// Lê uma mensagem. Retorna <c>null</c> no fim do fluxo antes de um novo prefixo (o outro lado
    /// fechou). Lança <see cref="InvalidDataException"/> se o tamanho excede o limite ou o fluxo
    /// termina no meio da mensagem.
    /// </summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, int maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var header = new byte[4];
        var read = await ReadFullyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read < header.Length)
        {
            throw new InvalidDataException("Prefixo de mensagem incompleto.");
        }

        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length == 0 || length > maxBytes)
        {
            throw new InvalidDataException($"Tamanho de mensagem inválido: {length} bytes (máximo {maxBytes}).");
        }

        var payload = new byte[length];
        if (await ReadFullyAsync(stream, payload, cancellationToken).ConfigureAwait(false) < payload.Length)
        {
            throw new InvalidDataException("Mensagem truncada.");
        }

        return payload;
    }

    public static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> payload, int maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (payload.Length == 0 || payload.Length > maxBytes)
        {
            throw new InvalidDataException($"Mensagem de {payload.Length} bytes fora do limite ({maxBytes}).");
        }

        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}

/// <summary>Estado enviado à extensão: sessões ativas com regras de sites (snapshot).</summary>
public sealed record WebStateMessage(int ProtocolVersion, DateTimeOffset GeneratedAtUtc, IReadOnlyList<WebSessionDto> Sessions, string Type = "state");

public sealed record WebSessionDto(
    Guid SessionId,
    string ProfileName,
    DateTimeOffset EndsAtUtc,
    bool IsScheduled,
    IReadOnlyList<WebRuleDto> Rules);

public sealed record WebRuleDto(Guid Id, string Host, bool IncludeSubdomains, string Path, bool IsException);

/// <summary>Resposta ao <c>hello</c>.</summary>
public sealed record WebHelloMessage(int ProtocolVersion, string Sender, string Type = "hello");

/// <summary>Conexão com o motor (enviada pelo NativeHost quando o FocusGuard não está aberto).</summary>
public sealed record WebStatusMessage(bool Connected, string Message, string Type = "status");

public sealed record WebErrorMessage(string Code, string Message, string Type = "error");
