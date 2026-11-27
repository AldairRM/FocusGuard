using Microsoft.Win32;

namespace FocusGuard.Desktop.Services;

public interface IFilePicker
{
    IReadOnlyList<string> PickPrograms();
}

internal sealed class FilePicker : IFilePicker
{
    public IReadOnlyList<string> PickPrograms()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Escolha programas para bloquear",
            Filter = "Programas e atalhos (*.exe;*.lnk)|*.exe;*.lnk|Todos os arquivos (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
            // Mantém o .lnk para que o FocusGuard o resolva de forma controlada (sem executar).
            DereferenceLinks = false,
        };

        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }
}
