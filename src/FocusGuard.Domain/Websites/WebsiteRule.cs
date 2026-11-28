using System.Globalization;

namespace FocusGuard.Domain.Websites;

/// <summary>
/// Regra de site de um perfil: domínio (com ou sem subdomínios) e, opcionalmente, um caminho.
/// Exceções valem só dentro do próprio perfil: liberam o que o perfil bloqueia, mas não anulam
/// o bloqueio de outro perfil ativo.
/// </summary>
/// <remarks>
/// Correspondência (implementada na extensão): o host é igual a <see cref="Host"/> ou, com
/// <see cref="IncludeSubdomains"/>, termina em <c>"." + Host</c> (logo <c>youtube.com</c> nunca
/// corresponde a <c>notyoutube.com</c>). O caminho é um prefixo por segmento, sem distinção de
/// maiúsculas: <c>/shorts</c> corresponde a <c>/shorts</c> e <c>/shorts/abc</c>, mas não a
/// <c>/shortsx</c>. Consulta e fragmento são ignorados.
/// </remarks>
public sealed record WebsiteRule
{
    public const int MaxPathLength = 200;

    public WebsiteRule(Guid id, string host, bool includeSubdomains, string path, bool isException)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("O ID da regra não pode ser vazio.", nameof(id));
        }

        if (!WebsitePattern.IsNormalizedHost(host) || !WebsitePattern.IsNormalizedPath(path))
        {
            throw new ArgumentException($"Padrão de site inválido: {host}{path}");
        }

        Id = id;
        Host = host;
        IncludeSubdomains = includeSubdomains;
        Path = path;
        IsException = isException;
    }

    public Guid Id { get; }

    /// <summary>Host em minúsculas, ASCII (IDN convertido), sem <c>www.</c>.</summary>
    public string Host { get; }

    public bool IncludeSubdomains { get; }

    /// <summary>Prefixo de caminho em minúsculas, começando com <c>/</c>, ou vazio (site inteiro).</summary>
    public string Path { get; }

    public bool IsException { get; }

    /// <summary>Texto para a interface, ex.: <c>youtube.com/shorts</c>.</summary>
    public string Pattern => Host + Path;

    /// <summary>Mesmo alvo (independe do ID): usado para evitar duplicatas.</summary>
    public bool HasSameTarget(WebsiteRule other) =>
        other is not null
        && Host == other.Host
        && IncludeSubdomains == other.IncludeSubdomains
        && Path == other.Path
        && IsException == other.IsException;
}

/// <summary>Normaliza o texto digitado pelo usuário (<c>https://www.YouTube.com/shorts/*</c> → <c>youtube.com</c> + <c>/shorts</c>).</summary>
public static class WebsitePattern
{
    private static readonly IdnMapping Idn = new() { UseStd3AsciiRules = true };

    /// <summary>
    /// Interpreta um padrão. Aceita esquema http(s), <c>*.</c> no início (força subdomínios), porta
    /// (ignorada) e <c>*</c> só no fim do caminho. Retorna <c>false</c> com uma mensagem em PT-BR.
    /// </summary>
    public static bool TryParse(string? input, out string host, out string path, out bool forceSubdomains, out string? error)
    {
        host = "";
        path = "";
        forceSubdomains = false;
        error = null;

        var text = input?.Trim() ?? "";
        if (text.Length == 0)
        {
            error = "Informe um site, por exemplo youtube.com ou youtube.com/shorts.";
            return false;
        }

        if (text.Any(char.IsWhiteSpace) || text.Any(char.IsControl))
        {
            error = "O endereço não pode conter espaços.";
            return false;
        }

        var schemeEnd = text.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0)
        {
            var scheme = text[..schemeEnd];
            if (!scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && !scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            {
                error = "Use apenas endereços http ou https.";
                return false;
            }

            text = text[(schemeEnd + 3)..];
        }

        if (text.StartsWith("*.", StringComparison.Ordinal))
        {
            forceSubdomains = true;
            text = text[2..];
        }

        var hostEnd = text.IndexOfAny(['/', '?', '#']);
        var rawHost = hostEnd < 0 ? text : text[..hostEnd];
        var rest = hostEnd < 0 ? "" : text[hostEnd..];

        if (rawHost.Contains('@', StringComparison.Ordinal) || rawHost.Contains('[', StringComparison.Ordinal))
        {
            error = "Endereço não suportado.";
            return false;
        }

        var portStart = rawHost.LastIndexOf(':');
        if (portStart >= 0)
        {
            if (!rawHost[(portStart + 1)..].All(char.IsAsciiDigit))
            {
                error = "Endereço inválido.";
                return false;
            }

            rawHost = rawHost[..portStart];
        }

        string ascii;
        try
        {
            ascii = Idn.GetAscii(rawHost.TrimEnd('.')).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            error = $"“{rawHost}” não é um domínio válido.";
            return false;
        }

        if (ascii.StartsWith("www.", StringComparison.Ordinal) && ascii.Length > 4)
        {
            ascii = ascii[4..];
        }

        if (!IsNormalizedHost(ascii))
        {
            error = $"“{rawHost}” não é um domínio válido.";
            return false;
        }

        var queryStart = rest.IndexOfAny(['?', '#']);
        var rawPath = (queryStart < 0 ? rest : rest[..queryStart]).ToLowerInvariant();
        if (rawPath.EndsWith('*'))
        {
            rawPath = rawPath[..^1];
        }

        rawPath = rawPath.TrimEnd('/');
        if (rawPath.Contains('*', StringComparison.Ordinal))
        {
            error = "Curingas (*) só são aceitos no início (*.site.com) ou no fim do caminho (site.com/caminho/*).";
            return false;
        }

        if (!IsNormalizedPath(rawPath))
        {
            error = $"Caminho inválido (até {WebsiteRule.MaxPathLength} caracteres).";
            return false;
        }

        host = ascii;
        path = rawPath;
        return true;
    }

    public static bool IsNormalizedHost(string? host)
    {
        if (string.IsNullOrEmpty(host) || host.Length > 253)
        {
            return false;
        }

        foreach (var label in host.Split('.'))
        {
            if (label.Length is 0 or > 63
                || label[0] == '-'
                || label[^1] == '-'
                || !label.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsNormalizedPath(string? path) =>
        path is not null
        && (path.Length == 0
            || (path.Length <= WebsiteRule.MaxPathLength
                && path[0] == '/'
                && path[^1] != '/'
                && !path.Contains('*', StringComparison.Ordinal)
                && !path.Contains('?', StringComparison.Ordinal)
                && !path.Contains('#', StringComparison.Ordinal)
                && !path.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || char.IsAsciiLetterUpper(c))));
}
