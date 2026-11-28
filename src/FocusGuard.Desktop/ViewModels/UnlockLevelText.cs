using FocusGuard.Domain.Sessions;

namespace FocusGuard.Desktop.ViewModels;

/// <summary>Textos em PT-BR dos níveis de desbloqueio.</summary>
public static class UnlockLevelText
{
    public static string Name(UnlockLevel level) => level switch
    {
        UnlockLevel.Normal => "Normal",
        UnlockLevel.Moderate => "Moderado",
        UnlockLevel.Hard => "Difícil",
        UnlockLevel.Protected => "Protegido",
        UnlockLevel.Strict => "Rigoroso",
        _ => level.ToString(),
    };

    public static string Description(UnlockLevel level) => level switch
    {
        UnlockLevel.Normal => "A sessão pode ser encerrada a qualquer momento.",
        UnlockLevel.Moderate => "Para encerrar antes do fim, é preciso aguardar 60 segundos.",
        UnlockLevel.Hard => "Para encerrar antes do fim, é preciso digitar um texto aleatório de 300 caracteres.",
        UnlockLevel.Protected => "Para encerrar antes do fim, é preciso informar a senha do perfil.",
        UnlockLevel.Strict =>
            "Sem encerramento antecipado. Até o fim da sessão, não é possível remover programas nem reduzir o nível.",
        _ => "",
    };
}
