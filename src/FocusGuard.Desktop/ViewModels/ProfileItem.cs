using CommunityToolkit.Mvvm.ComponentModel;
using FocusGuard.Application.Control;

namespace FocusGuard.Desktop.ViewModels;

public sealed partial class ProfileItem(ProfileDto profile, bool hasActiveSession) : ObservableObject
{
    public Guid Id { get; } = profile.Id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Summary), nameof(AccessibleName))]
    private ProfileDto _profile = profile;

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
            var sites = Profile.WebsiteRules.Count(r => !r.IsException);
            var sitesText = sites == 0 ? "" : sites == 1 ? " · 1 site" : $" · {sites} sites";
            return $"{programs}{sitesText} · {UnlockLevelText.Name(Profile.UnlockLevel)}";
        }
    }

    public string AccessibleName => HasActiveSession ? $"{Name}, {Summary}, sessão ativa" : $"{Name}, {Summary}";
}
