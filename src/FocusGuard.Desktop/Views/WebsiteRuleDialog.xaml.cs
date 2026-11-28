using System.Windows;
using FocusGuard.Desktop.Services;
using FocusGuard.Domain.Websites;

namespace FocusGuard.Desktop.Views;

public partial class WebsiteRuleDialog : Window
{
    public WebsiteRuleDialog(string profileName)
    {
        InitializeComponent();
        Heading.Text = $"Adicionar site — “{profileName}”";
    }

    public WebsiteRuleChoice? Choice { get; private set; }

    private void OnPatternChanged(object sender, RoutedEventArgs e)
    {
        if (Preview is null || SubdomainsBox is null)
        {
            return; // durante InitializeComponent
        }

        Preview.Text = WebsitePattern.TryParse(PatternBox.Text, out var host, out var path, out var force, out _)
            ? $"Vale para: {(SubdomainsBox.IsChecked == true || force ? $"{host} e subdomínios" : host)}{(path.Length == 0 ? " (site inteiro)" : $", caminho {path}")}"
            : "";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!WebsitePattern.TryParse(PatternBox.Text, out _, out _, out _, out var error))
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        Choice = new WebsiteRuleChoice(PatternBox.Text, SubdomainsBox.IsChecked == true, ExceptionOption.IsChecked == true);
        DialogResult = true;
    }
}
