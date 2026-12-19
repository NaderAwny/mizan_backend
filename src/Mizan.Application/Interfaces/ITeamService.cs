using Mizan.Application.DTOs.Team;

namespace Mizan.Application.Interfaces;

/// <summary>فريق الوكلاء: نظرة عامة، إعدادات الحدود، ووكيل التحصيل (من غير إرسال خارجي).</summary>
public interface ITeamService
{
    Task<TeamOverviewResponse> GetOverviewAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<AgentSettingsDto> GetSettingsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<AgentSettingsDto> UpdateSettingsAsync(Guid userId, UpdateAgentSettingsRequest request, CancellationToken cancellationToken = default);
    Task<CollectionsResponse> GetCollectionsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<CollectionPromiseDto> CreatePromiseAsync(Guid userId, CreateCollectionPromiseRequest request, CancellationToken cancellationToken = default);
    Task<CollectionPromiseDto> UpdatePromiseStatusAsync(Guid userId, Guid promiseId, string status, CancellationToken cancellationToken = default);

    /// <summary>نص تقرير صباحي قصير (لتيليجرام /today و/report).</summary>
    Task<string> GetMorningReportTextAsync(Guid userId, CancellationToken cancellationToken = default);
}
