using System.Text.Json;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.Application.Web;

/// <summary>
/// Lado do motor do contrato com a extensão: monta o estado (sessões ativas com regras de sites) e
/// responde pedidos validados. Só leitura: nenhum pedido altera sessões ou regras.
/// </summary>
public sealed class WebBridge : IDisposable
{
    private readonly FocusService _focus;
    private readonly TimeProvider _time;

    public WebBridge(FocusService focus, TimeProvider time)
    {
        _focus = focus;
        _time = time;
        _focus.StateChanged += OnStateChanged;
    }

    /// <summary>O estado mudou (sessão iniciada ou encerrada). Pode vir de thread de segundo plano.</summary>
    public event EventHandler? StateChanged;

    public WebStateMessage CreateState()
    {
        var now = _time.GetUtcNow();
        return new WebStateMessage(
            WebProtocol.Version,
            now,
            [
                .. _focus.ActiveSessions
                    .Where(s => !s.IsExpiredAt(now) && s.WebsiteRules.Count > 0)
                    .Select(ToDto),
            ]);
    }

    /// <summary>
    /// Processa um pedido (<c>hello</c> ou <c>getState</c>) e retorna a resposta serializada.
    /// Retorna <c>null</c> se o pedido é malformado (o chamador deve encerrar a conexão).
    /// </summary>
    public byte[]? Handle(ReadOnlySpan<byte> request)
    {
        string? type;
        int? version;
        try
        {
            using var document = JsonDocument.Parse(request.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            type = document.RootElement.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            version = document.RootElement.TryGetProperty("protocolVersion", out var v) && v.TryGetInt32(out var number) ? number : null;
        }
        catch (JsonException)
        {
            return null;
        }

        return type switch
        {
            "hello" when version != WebProtocol.Version => WebProtocol.Serialize(
                new WebErrorMessage("unsupported-version", $"Versão de protocolo suportada: {WebProtocol.Version}.")),
            "hello" => WebProtocol.Serialize(new WebHelloMessage(WebProtocol.Version, "FocusGuard")),
            "getState" => WebProtocol.Serialize(CreateState()),
            null => null,
            _ => WebProtocol.Serialize(new WebErrorMessage("unknown-type", "Tipo de mensagem não suportado.")),
        };
    }

    private static WebSessionDto ToDto(FocusSession session) => new(
        session.Id,
        session.ProfileName,
        session.EndsAtUtc,
        session.IsScheduled,
        [.. session.WebsiteRules.Select(r => new WebRuleDto(r.Id, r.Host, r.IncludeSubdomains, r.Path, r.IsException))]);

    private void OnStateChanged(object? sender, EventArgs e) => StateChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose() => _focus.StateChanged -= OnStateChanged;
}
