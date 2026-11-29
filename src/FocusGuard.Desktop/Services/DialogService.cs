using System.Windows;
using FocusGuard.Application.Control;
using FocusGuard.Application.Profiles;
using FocusGuard.Desktop.Views;
using FocusGuard.Infrastructure.Control;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.Desktop.Services;

public sealed class DialogService : IDialogService
{
    private static Window? Owner
    {
        get
        {
            var main = System.Windows.Application.Current?.MainWindow;
            return main is { IsVisible: true } ? main : null;
        }
    }

    public bool Confirm(string title, string message) =>
        Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public void ShowMessage(string title, string message, bool warning = false) =>
        Show(message, title, MessageBoxButton.OK, warning ? MessageBoxImage.Warning : MessageBoxImage.Information, MessageBoxResult.OK);

    public string? PromptText(string title, string label, string initialValue)
    {
        var dialog = new InputDialog(title, label, initialValue) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    public UnlockPolicyChoice? ChooseUnlockPolicy(string profileName, UnlockLevel currentLevel, bool hasPassword)
    {
        var dialog = new UnlockPolicyDialog(profileName, currentLevel, hasPassword) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Choice : null;
    }

    public ScheduleChoice? EditSchedule(string profileName, Schedule? current)
    {
        var dialog = new ScheduleDialog(profileName, current) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Choice : null;
    }

    public WebsiteRuleChoice? AddWebsite(string profileName)
    {
        var dialog = new WebsiteRuleDialog(profileName) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.Choice : null;
    }

    public IReadOnlyList<string> PickRunningApplications(string profileName, IReadOnlyList<RunningApplicationCandidate> candidates)
    {
        var dialog = new RunningAppsDialog(profileName, candidates) { Owner = Owner };
        return dialog.ShowDialog() == true ? dialog.SelectedPaths : [];
    }

    public bool RunUnlock(ControlClient engine, SessionDto session)
    {
        var dialog = new UnlockDialog(engine, session) { Owner = Owner };
        dialog.ShowDialog();
        return dialog.Ended;
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult) =>
        Owner is { } owner
            ? MessageBox.Show(owner, message, title, buttons, image, defaultResult)
            : MessageBox.Show(message, title, buttons, image, defaultResult);
}
