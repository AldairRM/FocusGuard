using FocusGuard.Application.Control;
using FocusGuard.Application.Profiles;
using FocusGuard.Infrastructure.Control;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.Desktop.Services;

public sealed record UnlockPolicyChoice(UnlockLevel Level, string? NewPassword);

public sealed record WebsiteRuleChoice(string Pattern, bool IncludeSubdomains, bool IsException);

public sealed record ScheduleChoice(WeekDays Days, TimeOnly Start, TimeOnly End, bool IsEnabled);

/// <summary>Diálogos modais usados pelos view models (substituível em testes).</summary>
public interface IDialogService
{
    bool Confirm(string title, string message);

    void ShowMessage(string title, string message, bool warning = false);

    /// <summary>Retorna o texto digitado ou <c>null</c> se cancelado.</summary>
    string? PromptText(string title, string label, string initialValue);

    UnlockPolicyChoice? ChooseUnlockPolicy(string profileName, UnlockLevel currentLevel, bool hasPassword);

    /// <summary>Cria (<paramref name="current"/> nulo) ou edita uma rotina; <c>null</c> se cancelado.</summary>
    ScheduleChoice? EditSchedule(string profileName, Schedule? current);

    WebsiteRuleChoice? AddWebsite(string profileName);

    /// <summary>Retorna os caminhos selecionados (vazio se cancelado).</summary>
    IReadOnlyList<string> PickRunningApplications(string profileName, IReadOnlyList<RunningApplicationCandidate> candidates);

    /// <summary>Conduz o desafio de desbloqueio. Retorna verdadeiro se a sessão foi encerrada.</summary>
    bool RunUnlock(ControlClient engine, SessionDto session);
}
