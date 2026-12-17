using Mizan.Application.DTOs.Assistant;

namespace Mizan.Application.Interfaces;

public interface IAssistantService
{
    Task<SessionDto> StartSessionAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<AssistantResponse> ProcessAsync(Guid userId, Guid? sessionId, string text, CancellationToken cancellationToken = default);
    Task<AssistantResponse> ConfirmAsync(Guid userId, Guid sessionId, Guid actionId, CancellationToken cancellationToken = default);
    Task<AssistantResponse> CancelAsync(Guid userId, Guid sessionId, Guid actionId, CancellationToken cancellationToken = default);
    Task EndSessionAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken = default);
}
