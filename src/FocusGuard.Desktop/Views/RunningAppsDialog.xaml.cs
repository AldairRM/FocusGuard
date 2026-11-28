using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using FocusGuard.Application.Profiles;

namespace FocusGuard.Desktop.Views;

public partial class RunningAppsDialog : Window
{
    private readonly List<CandidateItem> _items;

    public RunningAppsDialog(string profileName, IReadOnlyList<RunningApplicationCandidate> candidates)
    {
        InitializeComponent();
        Heading.Text = $"Adicionar ao perfil “{profileName}”";
        _items = [.. candidates.Select(c => new CandidateItem(c))];
        ApplyFilter();
    }

    public IReadOnlyList<string> SelectedPaths { get; private set; } = [];

    private void OnFilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var showAll = ShowBackground.IsChecked == true;
        var visible = _items.Where(i => showAll || i.Candidate.HasVisibleWindow || i.IsChecked).ToList();
        List.ItemsSource = visible;
        EmptyText.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        SelectedPaths = [.. _items.Where(i => i.IsChecked && i.CanSelect).Select(i => i.Path)];
        DialogResult = true;
    }

    private sealed partial class CandidateItem(RunningApplicationCandidate candidate) : ObservableObject
    {
        public RunningApplicationCandidate Candidate { get; } = candidate;

        public string DisplayName => Candidate.DisplayName;

        public string Path => Candidate.ExecutablePath.Value;

        public string PathText => Candidate.AlreadyInProfile ? $"Já está no perfil · {Path}" : Path;

        public bool CanSelect => !Candidate.AlreadyInProfile;

        [ObservableProperty]
        private bool _isChecked;
    }
}
