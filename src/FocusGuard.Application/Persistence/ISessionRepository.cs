using FocusGuard.Application.Blocking;
using FocusGuard.Domain.Sessions;

namespace FocusGuard.Application.Persistence;

/// <summary>Sessões persistidas com snapshot das regras, para sobreviver a reinícios.</summary>
public interface ISessionRepository
{
    void Add(FocusSession session);

    /// <summary>Sessões ainda não encerradas (podem já ter expirado enquanto o app estava fechado).</summary>
    IReadOnlyList<FocusSession> GetUnfinished();

    void MarkEnded(Guid sessionId, SessionEndReason reason, DateTimeOffset endedAtUtc);

    /// <summary>
    /// Verdadeiro se já houve sessão (ativa ou encerrada) para essa ocorrência de rotina: uma rotina
    /// encerrada antes do fim não recomeça na mesma ocorrência.
    /// </summary>
    bool HasSessionForOccurrence(Guid scheduleId, DateTimeOffset occurrenceStartUtc);
}
