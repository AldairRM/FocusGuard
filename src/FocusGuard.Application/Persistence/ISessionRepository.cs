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
}
