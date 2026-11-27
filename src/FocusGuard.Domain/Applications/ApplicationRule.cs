namespace FocusGuard.Domain.Applications;

/// <summary>Programa a bloquear, identificado pelo caminho do executável.</summary>
public sealed record ApplicationRule
{
    public ApplicationRule(Guid id, ExecutablePath executablePath, string displayName, string? sourceShortcutPath = null)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("O ID da regra não pode ser vazio.", nameof(id));
        }

        ArgumentNullException.ThrowIfNull(executablePath);

        Id = id;
        ExecutablePath = executablePath;
        DisplayName = string.IsNullOrWhiteSpace(displayName)
            ? executablePath.FileNameWithoutExtension
            : displayName.Trim();
        SourceShortcutPath = sourceShortcutPath;
    }

    public Guid Id { get; }

    public ExecutablePath ExecutablePath { get; }

    public string DisplayName { get; }

    /// <summary>Atalho <c>.lnk</c> de origem, quando a regra foi criada a partir de um.</summary>
    public string? SourceShortcutPath { get; }
}
