using Mizan.Application.DTOs.Company;
using Mizan.Application.DTOs.CompanyFlow;

namespace Mizan.Application.Interfaces;

/// <summary>
/// فلو الشركة — مرحلة 1: حفظ/جلب تعريف الفلو وتجربة جافة فقط.
/// لا إرسال حقيقي ولا تسجيل فلوس في هذه المرحلة.
/// </summary>
public interface ICompanyFlowService
{
    Task<CompanyFlowDto?> GetFlowAsync(Guid ownerUserId, CancellationToken cancellationToken = default);
    Task<CompanyFlowDto> SaveFlowAsync(Guid ownerUserId, SaveCompanyFlowRequest request, CancellationToken cancellationToken = default);
    Task<CompanyFlowDryRunResultDto> DryRunAsync(Guid ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>شات تعديل الفلو: Gemini مقيد بأنواع مسموحة + تحقق صارم + fallback محلي عربي.</summary>
    Task<CompanyFlowChatResponse> ChatAsync(Guid ownerUserId, CompanyFlowChatRequest request, CancellationToken cancellationToken = default);
}
