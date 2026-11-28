using FocusGuard.Application.Blocking;
using FocusGuard.Application.Persistence;
using FocusGuard.Domain.Schedules;
using FocusGuard.Domain.Sessions;
using Microsoft.Extensions.Logging;

namespace FocusGuard.Application.Schedules;

public enum ScheduleError
{
    None,
    NotFound,
    ProfileNotFound,

    /// <summary>Nenhum dia selecionado.</summary>
    NoDays,

    /// <summary>Início igual ao fim ou horário fora de minutos inteiros.</summary>
    InvalidTimes,

    /// <summary>Editar, desativar ou excluir rotinas fica bloqueado durante sessão rigorosa do perfil.</summary>
    BlockedByStrictSession,
}

public sealed record ScheduleResult(ScheduleError Error, Schedule? Schedule = null)
{
    public bool Succeeded => Error == ScheduleError.None;

    public static ScheduleResult Ok(Schedule? schedule = null) => new(ScheduleError.None, schedule);

    public static ScheduleResult Fail(ScheduleError error) => new(error);
}

/// <summary>
/// CRUD de rotinas semanais. Criar uma rotina sempre é permitido (reforça o perfil); editar,
/// desativar ou excluir é recusado enquanto o perfil tem sessão rigorosa ativa. A sessão em
/// andamento usa o snapshot do início, então mudanças valem para as próximas ocorrências.
/// </summary>
public sealed class ScheduleService(
    IScheduleRepository repository,
    IProfileRepository profiles,
    BlockingEngine engine,
    ILogger<ScheduleService> logger)
{
    private readonly Lock _gate = new();

    public event EventHandler? SchedulesChanged;

    public IReadOnlyList<Schedule> GetAll() => repository.GetAll();

    public IReadOnlyList<Schedule> GetForProfile(Guid profileId) => [.. repository.GetAll().Where(s => s.ProfileId == profileId)];

    public bool IsLockedByStrictSession(Guid profileId) =>
        engine.ActiveSessions.Any(s => s.ProfileId == profileId && s.UnlockPolicy.Level == UnlockLevel.Strict);

    public ScheduleResult Add(Guid profileId, WeekDays days, TimeOnly start, TimeOnly end)
    {
        Schedule schedule;
        lock (_gate)
        {
            if (Validate(days, start, end) is { } error)
            {
                return ScheduleResult.Fail(error);
            }

            if (profiles.Find(profileId) is null)
            {
                return ScheduleResult.Fail(ScheduleError.ProfileNotFound);
            }

            schedule = new Schedule(Guid.NewGuid(), profileId, days, start, end);
            repository.Add(schedule);
        }

        logger.LogInformation("Rotina {ScheduleId} criada no perfil {ProfileId}: {Days} {Start}-{End}.", schedule.Id, profileId, days, start, end);
        RaiseChanged();
        return ScheduleResult.Ok(schedule);
    }

    public ScheduleResult Update(Guid scheduleId, WeekDays days, TimeOnly start, TimeOnly end, bool isEnabled)
    {
        Schedule updated;
        lock (_gate)
        {
            var schedule = repository.Find(scheduleId);
            if (schedule is null)
            {
                return ScheduleResult.Fail(ScheduleError.NotFound);
            }

            if (Validate(days, start, end) is { } error)
            {
                return ScheduleResult.Fail(error);
            }

            if (IsLockedByStrictSession(schedule.ProfileId))
            {
                return ScheduleResult.Fail(ScheduleError.BlockedByStrictSession);
            }

            updated = schedule.With(days, start, end, isEnabled);
            repository.Update(updated);
        }

        logger.LogInformation("Rotina {ScheduleId} alterada: {Days} {Start}-{End}, ativa: {Enabled}.", scheduleId, days, start, end, isEnabled);
        RaiseChanged();
        return ScheduleResult.Ok(updated);
    }

    public ScheduleResult SetEnabled(Guid scheduleId, bool isEnabled)
    {
        var schedule = repository.Find(scheduleId);
        return schedule is null
            ? ScheduleResult.Fail(ScheduleError.NotFound)
            : Update(scheduleId, schedule.Days, schedule.Start, schedule.End, isEnabled);
    }

    public ScheduleResult Delete(Guid scheduleId)
    {
        lock (_gate)
        {
            var schedule = repository.Find(scheduleId);
            if (schedule is null)
            {
                return ScheduleResult.Fail(ScheduleError.NotFound);
            }

            if (IsLockedByStrictSession(schedule.ProfileId))
            {
                return ScheduleResult.Fail(ScheduleError.BlockedByStrictSession);
            }

            repository.Delete(scheduleId);
        }

        logger.LogInformation("Rotina {ScheduleId} excluída.", scheduleId);
        RaiseChanged();
        return ScheduleResult.Ok();
    }

    private static ScheduleError? Validate(WeekDays days, TimeOnly start, TimeOnly end)
    {
        if ((days & WeekDays.All) == WeekDays.None)
        {
            return ScheduleError.NoDays;
        }

        return Schedule.IsValid(days, start, end) ? null : ScheduleError.InvalidTimes;
    }

    private void RaiseChanged() => SchedulesChanged?.Invoke(this, EventArgs.Empty);
}
