using CommunityToolkit.Mvvm.ComponentModel;
using FocusGuard.Domain.Profiles;

namespace FocusGuard.Desktop.ViewModels;

public sealed partial class ProfileItem(Profile profile, bool hasActiveSession) : ObservableObject
{
    public Guid Id { get; } = profile.Id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Summary), nameof(AccessibleName))]
    private Profile _profile = profile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private bool _hasActiveSession = hasActiveSession;

    public string Name => Profile.Name;

    public string Summary
    {
        get
        {
            var count = Profile.ApplicationRules.Count;
            var programs = count == 1 ? "1 programa" : $"{count} programas";
            return $"{programs} · {UnlockLevelText.Name(Profile.UnlockPolicy.Level)}";
        }
    }

    public string AccessibleName => HasActiveSession ? $"{Name}, {Summary}, sessão ativa" : $"{Name}, {Summary}";
}
