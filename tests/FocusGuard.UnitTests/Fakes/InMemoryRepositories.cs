using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Domain.Applications;
using FocusGuard.Domain.Profiles;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using FocusGuard.Domain.Websites;

namespace FocusGuard.UnitTests.Fakes;

internal sealed class InMemoryProfileRepository : IProfileRepository
{
    private readonly List<Profile> _profiles = [];

    public IReadOnlyList<Profile> GetAll() => [.. _profiles];

    public Profile? Find(Guid profileId) => _profiles.Find(p => p.Id == profileId);

    public void Add(Profile profile) => _profiles.Add(profile);

    public void Update(Profile profile)
    {
        var index = _profiles.FindIndex(p => p.Id == profile.Id);
        _profiles[index] = profile.WithRules(_profiles[index].ApplicationRules).WithWebsiteRules(_profiles[index].WebsiteRules);
    }

    public bool Delete(Guid profileId) => _profiles.RemoveAll(p => p.Id == profileId) > 0;

    public void AddApplicationRule(Guid profileId, ApplicationRule rule)
    {
        var index = _profiles.FindIndex(p => p.Id == profileId);
        _profiles[index] = _profiles[index].WithRules([.. _profiles[index].ApplicationRules, rule]);
    }

    public bool RemoveApplicationRule(Guid profileId, Guid ruleId)
    {
        var index = _profiles.FindIndex(p => p.Id == profileId);
        var rules = _profiles[index].ApplicationRules.Where(r => r.Id != ruleId).ToList();
        var removed = rules.Count != _profiles[index].ApplicationRules.Count;
        _profiles[index] = _profiles[index].WithRules(rules);
        return removed;
    }

    public void AddWebsiteRule(Guid profileId, WebsiteRule rule)
    {
        var index = _profiles.FindIndex(p => p.Id == profileId);
        _profiles[index] = _profiles[index].WithWebsiteRules([.. _profiles[index].WebsiteRules, rule]);
    }

    public bool RemoveWebsiteRule(Guid profileId, Guid ruleId)
    {
        var index = _profiles.FindIndex(p => p.Id == profileId);
        var rules = _profiles[index].WebsiteRules.Where(r => r.Id != ruleId).ToList();
        var removed = rules.Count != _profiles[index].WebsiteRules.Count;
        _profiles[index] = _profiles[index].WithWebsiteRules(rules);
        return removed;
    }
}

internal sealed class InMemorySessionRepository : ISessionRepository
{
    private readonly Dictionary<Guid, FocusSession> _sessions = [];

    public Dictionary<Guid, (SessionEndReason Reason, DateTimeOffset EndedAtUtc)> Ended { get; } = [];

    /// <summary>Simula falha de disco nas gravações.</summary>
    public bool FailWrites { get; set; }

    public void Add(FocusSession session)
    {
        ThrowIfFailing();
        _sessions.Add(session.Id, session);
    }

    public IReadOnlyList<FocusSession> GetUnfinished() =>
        [.. _sessions.Values.Where(s => !Ended.ContainsKey(s.Id)).OrderBy(s => s.StartedAtUtc)];

    public void MarkEnded(Guid sessionId, SessionEndReason reason, DateTimeOffset endedAtUtc)
    {
        ThrowIfFailing();
        if (_sessions.ContainsKey(sessionId))
        {
            Ended.TryAdd(sessionId, (reason, endedAtUtc));
        }
    }

    public bool HasSessionForOccurrence(Guid scheduleId, DateTimeOffset occurrenceStartUtc) =>
        _sessions.Values.Any(s => s.Schedule is { } origin && origin.ScheduleId == scheduleId && origin.OccurrenceStartUtc == occurrenceStartUtc);

    private void ThrowIfFailing()
    {
        if (FailWrites)
        {
            throw new StorageException("falha simulada");
        }
    }
}

internal sealed class InMemoryScheduleRepository : IScheduleRepository
{
    private readonly List<Schedule> _schedules = [];

    public IReadOnlyList<Schedule> GetAll() => [.. _schedules];

    public Schedule? Find(Guid scheduleId) => _schedules.Find(s => s.Id == scheduleId);

    public void Add(Schedule schedule) => _schedules.Add(schedule);

    public void Update(Schedule schedule) => _schedules[_schedules.FindIndex(s => s.Id == schedule.Id)] = schedule;

    public bool Delete(Guid scheduleId) => _schedules.RemoveAll(s => s.Id == scheduleId) > 0;
}
