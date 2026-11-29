using System.Windows;
using System.Windows.Controls;
using FocusGuard.Desktop.Services;
using FocusGuard.Desktop.ViewModels;
using FocusGuard.Domain.Security;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.Desktop.Views;

public partial class UnlockPolicyDialog : Window
{
    private readonly UnlockLevel _currentLevel;
    private readonly bool _hasPassword;
    private readonly Dictionary<UnlockLevel, RadioButton> _options = [];

    /// <param name="hasPassword">O perfil já tem senha (o painel nunca recebe o hash).</param>
    public UnlockPolicyDialog(string profileName, UnlockLevel currentLevel, bool hasPassword)
    {
        InitializeComponent();
        _currentLevel = currentLevel;
        _hasPassword = hasPassword;
        Heading.Text = $"Perfil “{profileName}”";

        foreach (var level in Enum.GetValues<UnlockLevel>())
        {
            var option = new RadioButton
            {
                GroupName = "Level",
                Margin = new Thickness(0, 0, 0, 10),
                IsChecked = level == currentLevel,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = UnlockLevelText.Name(level), FontWeight = FontWeights.SemiBold },
                        new TextBlock { Text = UnlockLevelText.Description(level), Style = (Style)FindResource("Caption") },
                    },
                },
            };
            System.Windows.Automation.AutomationProperties.SetName(option, $"{UnlockLevelText.Name(level)}: {UnlockLevelText.Description(level)}");
            option.Checked += (_, _) => UpdatePasswordPanel();
            _options[level] = option;
            Levels.Children.Add(option);
        }

        KeepPasswordHint.Visibility = hasPassword ? Visibility.Visible : Visibility.Collapsed;
        UpdatePasswordPanel();
    }

    public UnlockPolicyChoice? Choice { get; private set; }

    private UnlockLevel SelectedLevel => _options.First(o => o.Value.IsChecked == true).Key;

    private void UpdatePasswordPanel() =>
        PasswordPanel.Visibility = SelectedLevel == UnlockLevel.Protected ? Visibility.Visible : Visibility.Collapsed;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var level = SelectedLevel;
        string? password = null;

        if (level == UnlockLevel.Protected)
        {
            var first = PasswordBox1.Password;
            var second = PasswordBox2.Password;
            var keepCurrent = first.Length == 0 && second.Length == 0 && _hasPassword;

            if (!keepCurrent)
            {
                if (!PasswordHash.IsAcceptablePassword(first))
                {
                    ShowError($"A senha deve ter pelo menos {PasswordHash.MinPasswordLength} caracteres.");
                    return;
                }

                if (first != second)
                {
                    ShowError("As senhas não conferem.");
                    return;
                }

                password = first;
            }
        }

        if (level == UnlockLevel.Strict && _currentLevel != UnlockLevel.Strict
            && MessageBox.Show(
                this,
                "No nível Rigoroso, as sessões deste perfil não podem ser encerradas antes do fim e alterações que enfraquecem o perfil ficam bloqueadas enquanto elas durarem.\n\nDeseja continuar?",
                "Nível Rigoroso",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        Choice = new UnlockPolicyChoice(level, password);
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
