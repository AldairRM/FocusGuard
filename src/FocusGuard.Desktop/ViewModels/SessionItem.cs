using CommunityToolkit.Mvvm.ComponentModel;
using FocusGuard.Application.Control;

namespace FocusGuard.Desktop.ViewModels;

public sealed partial class SessionItem(SessionDto session) : ObservableObject
{
    public SessionDto Session { get; } = session;

    public Guid Id => Session.Id;

    public string ProfileName => Session.ProfileName;

    public string EndsAtText => Session.IsScheduled
        ? $"Rotina · termina às {Session.EndsAtUtc.ToLocalTime():HH:mm}"
        : $"Termina às {Session.EndsAtUtc.ToLocalTime():HH:mm:ss}";

    public string LevelText => $"Nível {UnlockLevelText.Name(Session.UnlockLevel)}";

    public bool CanEndEarly => Session.AllowsEarlyEnd;

    public string EndButtonText => CanEndEarly ? "Encerrar…" : "Sem encerramento antecipado";

    public string ProgramsText
    {
        get
        {
            var names = Session.ApplicationRules.Select(r => r.DisplayName)
                .Concat(Session.WebsiteRules.Where(r => !r.IsException).Select(r => r.ToDomain().Pattern))
                .ToList();
            return names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} e mais {names.Count - 3}";
        }
    }

    [ObservableProperty]
    private string _remainingText = "";

    public void Tick(DateTimeOffset now) => RemainingText = TimeFormat.Remaining(Session.RemainingAt(now));
}
