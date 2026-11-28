using CommunityToolkit.Mvvm.ComponentModel;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.Desktop.ViewModels;

public sealed partial class SessionItem(FocusSession session) : ObservableObject
{
    public FocusSession Session { get; } = session;

    public Guid Id => Session.Id;

    public string ProfileName => Session.ProfileName;

    public string EndsAtText => Session.IsScheduled
        ? $"Rotina · termina às {Session.EndsAtUtc.ToLocalTime():HH:mm}"
        : $"Termina às {Session.EndsAtUtc.ToLocalTime():HH:mm:ss}";

    public string LevelText => $"Nível {UnlockLevelText.Name(Session.UnlockPolicy.Level)}";

    public bool CanEndEarly => Session.UnlockPolicy.AllowsEarlyEnd;

    public string EndButtonText => CanEndEarly ? "Encerrar…" : "Sem encerramento antecipado";

    public string ProgramsText
    {
        get
        {
            var names = Session.Rules.Rules.Select(r => r.DisplayName)
                .Concat(Session.WebsiteRules.Where(r => !r.IsException).Select(r => r.Pattern))
                .ToList();
            return names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} e mais {names.Count - 3}";
        }
    }

    [ObservableProperty]
    private string _remainingText = "";

    public void Tick(DateTimeOffset now) => RemainingText = TimeFormat.Remaining(Session.RemainingAt(now));
}
