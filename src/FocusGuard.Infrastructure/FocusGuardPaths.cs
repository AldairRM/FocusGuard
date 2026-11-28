namespace FocusGuard.Infrastructure;

/// <summary>
/// Pasta de dados local do usuário: <c>%LOCALAPPDATA%\FocusGuard</c>. Pode ser trocada pela variável
/// de ambiente <c>FOCUSGUARD_DATA_DIR</c> (caminho absoluto), útil para testes manuais isolados.
/// </summary>
public sealed class FocusGuardPaths
{
    public const string DataDirectoryVariable = "FOCUSGUARD_DATA_DIR";

    public FocusGuardPaths(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        DataDirectory = Path.GetFullPath(dataDirectory);
    }

    public string DataDirectory { get; }

    public string DatabasePath => Path.Combine(DataDirectory, "focusguard.db");

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static FocusGuardPaths FromEnvironment()
    {
        var overridden = Environment.GetEnvironmentVariable(DataDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(overridden) && Path.IsPathFullyQualified(overridden))
        {
            return new FocusGuardPaths(overridden);
        }

        return new FocusGuardPaths(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "FocusGuard"));
    }
}
