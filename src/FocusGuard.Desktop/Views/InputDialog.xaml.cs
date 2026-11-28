using System.Windows;

namespace FocusGuard.Desktop.Views;

public partial class InputDialog : Window
{
    public InputDialog(string title, string label, string initialValue)
    {
        InitializeComponent();
        Title = title;
        PromptLabel.Content = label;
        ValueBox.Text = initialValue;
        ValueBox.SelectAll();
    }

    public string Value => ValueBox.Text;

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
