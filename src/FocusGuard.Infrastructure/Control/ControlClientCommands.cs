using FocusGuard.Application.Control;
using FocusGuard.Application.Sessions;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.Infrastructure.Control;

/// <summary>Comandos tipados sobre <see cref="ControlClient"/>.</summary>
public static class ControlClientCommands
{
    public static Task<EngineStateDto> GetStateAsync(this ControlClient client) =>
        client.SendAsync<EngineStateDto>(ControlCommands.GetState);

    public static Task<ProfileCommandResult> CreateProfileAsync(this ControlClient client, string name) =>
        client.SendAsync<ProfileCommandResult>(ControlCommands.CreateProfile, new CreateProfileArgs(name));

    public static Task<ProfileCommandResult> RenameProfileAsync(this ControlClient client, Guid profileId, string name) =>
        client.SendAsync<ProfileCommandResult>(ControlCommands.RenameProfile, new RenameProfileArgs(profileId, name));

    public static Task<ProfileCommandResult> DeleteProfileAsync(this ControlClient client, Guid profileId) =>
        client.SendAsync<ProfileCommandResult>(ControlCommands.DeleteProfile, new ProfileIdArgs(profileId));

    public static Task<ProfileCommandResult> SetUnlockPolicyAsync(this ControlClient client, Guid profileId, UnlockLevel level, string? newPassword) =>
        client.SendAsync<ProfileCommandResult>(ControlCommands.SetUnlockPolicy, new SetUnlockPolicyArgs(profileId, level, newPassword));

    public static Task<ApplicationCommandResult> AddApplicationAsync(
        this ControlClient client, Guid profileId, string executablePath, string? displayName, string? sourceShortcutPath) =>
        client.SendAsync<ApplicationCommandResult>(
            ControlCommands.AddApplication, new AddApplicationArgs(profileId, executablePath, displayName, sourceShortcutPath));

    public static Task<ProfileCommandResult> RemoveApplicationAsync(this ControlClient client, Guid profileId, Guid ruleId) =>
        client.SendAsync<ProfileCommandResult>(ControlCommands.RemoveApplication, new RemoveRuleArgs(profileId, ruleId));

    public static Task<WebsiteCommandResult> AddWebsiteAsync(this ControlClient client, Guid profileId, string pattern, bool includeSubdomains, bool isException) =>
        client.SendAsync<WebsiteCommandResult>(ControlCommands.AddWebsite, new AddWebsiteArgs(profileId, pattern, includeSubdomains, isException));

    public static Task<WebsiteCommandResult> RemoveWebsiteAsync(this ControlClient client, Guid profileId, Guid ruleId) =>
        client.SendAsync<WebsiteCommandResult>(ControlCommands.RemoveWebsite, new RemoveRuleArgs(profileId, ruleId));

    public static Task<ScheduleCommandResult> AddScheduleAsync(this ControlClient client, Guid profileId, WeekDays days, TimeOnly start, TimeOnly end) =>
        client.SendAsync<ScheduleCommandResult>(ControlCommands.AddSchedule, new AddScheduleArgs(profileId, days, start, end));

    public static Task<ScheduleCommandResult> UpdateScheduleAsync(this ControlClient client, Guid scheduleId, WeekDays days, TimeOnly start, TimeOnly end, bool isEnabled) =>
        client.SendAsync<ScheduleCommandResult>(ControlCommands.UpdateSchedule, new UpdateScheduleArgs(scheduleId, days, start, end, isEnabled));

    public static Task<ScheduleCommandResult> SetScheduleEnabledAsync(this ControlClient client, Guid scheduleId, bool isEnabled) =>
        client.SendAsync<ScheduleCommandResult>(ControlCommands.SetScheduleEnabled, new SetScheduleEnabledArgs(scheduleId, isEnabled));

    public static Task<ScheduleCommandResult> DeleteScheduleAsync(this ControlClient client, Guid scheduleId) =>
        client.SendAsync<ScheduleCommandResult>(ControlCommands.DeleteSchedule, new ScheduleIdArgs(scheduleId));

    public static Task<StartSessionCommandResult> StartTimerSessionAsync(this ControlClient client, Guid profileId, TimeSpan duration) =>
        client.SendAsync<StartSessionCommandResult>(ControlCommands.StartTimerSession, new StartTimerArgs(profileId, duration));

    public static async Task<UnlockChallenge?> RequestUnlockAsync(this ControlClient client, Guid sessionId) =>
        (await client.SendAsync<UnlockChallengeResult>(ControlCommands.RequestUnlock, new SessionIdArgs(sessionId)).ConfigureAwait(false)).Challenge;

    public static Task<EndSessionResult> EndSessionAsync(this ControlClient client, Guid sessionId, string? response) =>
        client.SendAsync<EndSessionResult>(ControlCommands.EndSession, new EndSessionArgs(sessionId, response));
}
