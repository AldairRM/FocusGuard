using FocusGuard.Domain.Schedules;

namespace FocusGuard.Application.Persistence;

/// <summary>Rotinas semanais. Excluir o perfil exclui suas rotinas.</summary>
public interface IScheduleRepository
{
    IReadOnlyList<Schedule> GetAll();

    Schedule? Find(Guid scheduleId);

    void Add(Schedule schedule);

    void Update(Schedule schedule);

    bool Delete(Guid scheduleId);
}
