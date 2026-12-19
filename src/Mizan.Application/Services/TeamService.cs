using System.Globalization;
using System.Text.Json;
using Mizan.Application.DTOs.Team;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
using Mizan.Core.DataTransfer;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// فريق الوكلاء الخمسة فوق بيانات المحل الحقيقية (مفيش أرقام مخترعة):
/// المدير، التحصيل، المبيعات/إحياء العملاء، خدمة العملاء، المحاسب/المحلل.
/// وكيل التحصيل هنا أساس بس: قائمة متأخرين ومراحل ورسائل جاهزة ووعود —
/// مفيش أي إرسال خارجي في المرحلة دي.
/// </summary>
public class TeamService : ITeamService
{
    private readonly IUnitOfWork _unitOfWork;

    public TeamService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public async Task<TeamOverviewResponse> GetOverviewAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var settings = await GetOrCreateSettingsAsync(userId, cancellationToken);
        var shopId = await ResolveShopIdAsync(userId, cancellationToken);
        var rows = await _unitOfWork.Installments.GetDashboardRowsByShopAsync(shopId, cancellationToken);
        var today = EgyptTime.TodayLocal().Date;

        var morning = BuildMorningReport(rows, today);
        var weekly = await BuildWeeklyProofAsync(userId, rows, today, cancellationToken);
        var agents = await BuildAgentsAsync(userId, rows, today, cancellationToken);

        return new TeamOverviewResponse
        {
            Mode = ModeText(settings.Mode),
            Agents = agents,
            MorningReport = morning,
            WeeklyProof = weekly,
            Settings = ToSettingsDto(settings)
        };
    }

    public async Task<AgentSettingsDto> GetSettingsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var settings = await GetOrCreateSettingsAsync(userId, cancellationToken);
        return ToSettingsDto(settings);
    }

    public async Task<AgentSettingsDto> UpdateSettingsAsync(
        Guid userId,
        UpdateAgentSettingsRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
            throw new BadRequestException("بيانات الإعدادات مطلوبة.");

        var mode = (request.Mode ?? "assistant").Trim().ToLowerInvariant() switch
        {
            "assistant" => AgentMode.Assistant,
            "autopilot" => AgentMode.Autopilot,
            _ => throw new BadRequestException("الوضع لازم يكون assistant أو autopilot.")
        };

        var doNotContact = (request.DoNotContact ?? new List<string>())
            .Select(x => (x ?? string.Empty).Trim())
            .Where(x => x.Length > 0)
            .Select(x => EgyptianPhone.TryNormalize(x) ?? x)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToList();

        var settings = await GetOrCreateSettingsAsync(userId, cancellationToken);
        settings.Update(
            mode,
            request.MaxPostponeDays,
            request.MaxDiscountPercent,
            JsonSerializer.Serialize(doNotContact));
        _unitOfWork.AgentSettings.Update(settings);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToSettingsDto(settings);
    }

    public async Task<CollectionsResponse> GetCollectionsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var settings = await GetOrCreateSettingsAsync(userId, cancellationToken);
        var shopId = await ResolveShopIdAsync(userId, cancellationToken);
        var rows = await _unitOfWork.Installments.GetDashboardRowsByShopAsync(shopId, cancellationToken);
        var today = EgyptTime.TodayLocal().Date;
        var doNotContact = DoNotContactList.Parse(settings);

        var overdue = rows
            .Where(r => !r.IsPaid && EgyptTime.ToLocalDate(r.DueDate) < today)
            .ToList();

        var items = overdue
            .GroupBy(r => r.ContactId?.ToString() ?? r.PartyName)
            .Select(group =>
            {
                var first = group.First();
                var name = first.ContactName ?? first.PartyName;
                var phone = EgyptianPhone.TryNormalize(first.PhoneNumber);
                var maxDays = group.Max(r => (today - EgyptTime.ToLocalDate(r.DueDate)).Days);
                var total = group.Sum(r => r.Amount);
                var (stage, stageText) = StageFor(maxDays);
                var blocked = DoNotContactList.Contains(doNotContact, name, phone, first.PhoneNumber);

                return new OverdueCustomerDto
                {
                    ContactId = first.ContactId,
                    ContactName = name,
                    PhoneNumber = phone ?? first.PhoneNumber,
                    HasValidPhone = phone != null,
                    DoNotContact = blocked,
                    TotalOverdueAmount = total,
                    OverdueInstallmentsCount = group.Count(),
                    MaxDaysOverdue = maxDays,
                    OldestInstallmentId = group.OrderBy(r => r.DueDate).First().InstallmentId,
                    Stage = stage,
                    StageText = stageText,
                    SuggestedMessage = blocked
                        ? "العميل ده في قائمة منع التواصل — متبعتلوش."
                        : SuggestedMessage(name, total, maxDays, stage)
                };
            })
            .OrderByDescending(i => i.MaxDaysOverdue)
            .ThenByDescending(i => i.TotalOverdueAmount)
            .ToList();

        var promises = await _unitOfWork.CollectionPromises.GetByOwnerAsync(userId, 100, cancellationToken);

        return new CollectionsResponse
        {
            Items = items,
            TotalOverdueAmount = items.Sum(i => i.TotalOverdueAmount),
            Promises = promises.Select(ToPromiseDto).ToList()
        };
    }

    public async Task<CollectionPromiseDto> CreatePromiseAsync(
        Guid userId,
        CreateCollectionPromiseRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.ContactName))
            throw new BadRequestException("اسم العميل مطلوب لتسجيل الوعد.");

        if (request.Amount <= 0)
            throw new BadRequestException("مبلغ الوعد لازم يكون أكبر من صفر.");

        if (!DateTime.TryParseExact(
                request.PromisedDate?.Trim(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var promisedDate))
        {
            throw new BadRequestException("تاريخ الوعد لازم يكون بصيغة YYYY-MM-DD.");
        }

        string? phone = null;
        if (!string.IsNullOrWhiteSpace(request.PhoneNumber))
        {
            phone = EgyptianPhone.TryNormalize(request.PhoneNumber)
                ?? throw new BadRequestException("رقم الموبايل مش رقم مصري صحيح (11 رقم بيبدأ بـ 010 أو 011 أو 012 أو 015).");
        }

        var promise = CollectionPromise.Create(
            userId,
            request.ContactId,
            request.ContactName,
            phone,
            request.InstallmentId,
            request.Amount,
            promisedDate,
            request.Note);
        await _unitOfWork.CollectionPromises.AddAsync(promise, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToPromiseDto(promise);
    }

    public async Task<CollectionPromiseDto> UpdatePromiseStatusAsync(
        Guid userId,
        Guid promiseId,
        string status,
        CancellationToken cancellationToken = default)
    {
        var parsed = (status ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "pending" => CollectionPromiseStatus.Pending,
            "kept" => CollectionPromiseStatus.Kept,
            "broken" => CollectionPromiseStatus.Broken,
            "cancelled" => CollectionPromiseStatus.Cancelled,
            _ => throw new BadRequestException("حالة الوعد لازم تكون pending أو kept أو broken أو cancelled.")
        };

        var promise = await _unitOfWork.CollectionPromises.GetByIdAsync(promiseId, userId, cancellationToken)
            ?? throw new NotFoundException("الوعد غير موجود");

        promise.SetStatus(parsed);
        _unitOfWork.CollectionPromises.Update(promise);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return ToPromiseDto(promise);
    }

    public async Task<string> GetMorningReportTextAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var overview = await GetOverviewAsync(userId, cancellationToken);
        var m = overview.MorningReport;
        var lines = new List<string>
        {
            $"صباح الخير 🌅 تقرير ميزان {m.Date}",
            m.Summary,
            overview.WeeklyProof.Summary
        };
        return string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l)));
    }

    // ───────────────────────── بناء التقارير من بيانات حقيقية ─────────────────────────

    private static MorningReportDto BuildMorningReport(
        IReadOnlyList<InstallmentDashboardRawRow> rows,
        DateTime today)
    {
        var unpaid = rows.Where(r => !r.IsPaid).ToList();
        var dueToday = unpaid.Where(r => EgyptTime.ToLocalDate(r.DueDate) == today).ToList();
        var overdue = unpaid.Where(r => EgyptTime.ToLocalDate(r.DueDate) < today).ToList();

        var top = overdue
            .OrderBy(r => r.DueDate)
            .ThenByDescending(r => r.Amount)
            .FirstOrDefault()
            ?? dueToday.OrderByDescending(r => r.Amount).FirstOrDefault();

        var report = new MorningReportDto
        {
            Date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DueTodayAmount = dueToday.Sum(r => r.Amount),
            DueTodayCount = dueToday.Count,
            OverdueAmount = overdue.Sum(r => r.Amount),
            OverdueCount = overdue.Count,
            TopContactName = top == null ? null : top.ContactName ?? top.PartyName,
            TopContactAmount = top?.Amount,
            TopContactDaysOverdue = top == null
                ? null
                : Math.Max(0, (today - EgyptTime.ToLocalDate(top.DueDate)).Days)
        };

        report.Summary = report.OverdueCount == 0 && report.DueTodayCount == 0
            ? "النهارده مفيش أقساط مستحقة ولا متأخرة. يوم هادي 👌"
            : $"تحصيل النهارده المتوقع {report.DueTodayAmount:N0} جنيه من {report.DueTodayCount} قسط، " +
              $"والمتأخر {report.OverdueAmount:N0} جنيه في {report.OverdueCount} قسط." +
              (report.TopContactName != null
                  ? $" أهم اسم: {report.TopContactName} ({report.TopContactAmount:N0} جنيه" +
                    (report.TopContactDaysOverdue > 0 ? $"، متأخر {report.TopContactDaysOverdue} يوم" : "، مستحق النهارده") + ")."
                  : "");

        return report;
    }

    private async Task<WeeklyProofDto> BuildWeeklyProofAsync(
        Guid userId,
        IReadOnlyList<InstallmentDashboardRawRow> rows,
        DateTime today,
        CancellationToken cancellationToken)
    {
        var from = today.AddDays(-6);

        // فلتر التواريخ في الـ repository بيشتغل بتاريخ العملية المحلي (Date)
        var (transactions, _) = await _unitOfWork.Transactions.GetPagedByOwnerAsync(
            userId, 1, 500, null, TransactionType.InstallmentCollection, from, today, cancellationToken);
        var collections = transactions.Where(t => t.IsActive).ToList();

        var paidThisWeek = rows
            .Where(r => r.IsPaid && r.PaidAt.HasValue &&
                        EgyptTime.ToLocalDate(r.PaidAt.Value) >= from &&
                        EgyptTime.ToLocalDate(r.PaidAt.Value) <= today)
            .ToList();

        var promises = await _unitOfWork.CollectionPromises.GetByOwnerAsync(userId, 500, cancellationToken);
        var promisesThisWeek = promises
            .Where(p => EgyptTime.ToLocalDate(p.CreatedAt) >= from)
            .ToList();

        var proof = new WeeklyProofDto
        {
            FromDate = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ToDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            CollectedAmount = collections.Sum(t => t.Amount),
            CollectionsCount = collections.Count,
            InstallmentsPaidAmount = paidThisWeek.Sum(r => r.Amount),
            InstallmentsPaidCount = paidThisWeek.Count,
            PromisesMade = promisesThisWeek.Count,
            PromisesKept = promisesThisWeek.Count(p => p.Status == CollectionPromiseStatus.Kept)
        };

        proof.Summary = proof.CollectionsCount == 0 && proof.InstallmentsPaidCount == 0 && proof.PromisesMade == 0
            ? "آخر 7 أيام لسه مفيش تحصيلات أو وعود مسجلة — أول ما تسجل هنوريك الأثر هنا."
            : $"آخر 7 أيام: اتحصّل {proof.CollectedAmount:N0} جنيه في {proof.CollectionsCount} عملية، " +
              $"واتسدد {proof.InstallmentsPaidCount} قسط بـ {proof.InstallmentsPaidAmount:N0} جنيه، " +
              $"واتسجل {proof.PromisesMade} وعد سداد ({proof.PromisesKept} اتنفذ).";

        return proof;
    }

    private async Task<List<AgentStatusDto>> BuildAgentsAsync(
        Guid userId,
        IReadOnlyList<InstallmentDashboardRawRow> rows,
        DateTime today,
        CancellationToken cancellationToken)
    {
        var overdue = rows.Where(r => !r.IsPaid && EgyptTime.ToLocalDate(r.DueDate) < today).ToList();
        var dueToday = rows.Where(r => !r.IsPaid && EgyptTime.ToLocalDate(r.DueDate) == today).ToList();
        var lastPaid = rows.Where(r => r.IsPaid && r.PaidAt.HasValue)
            .OrderByDescending(r => r.PaidAt)
            .FirstOrDefault();

        var recentTransactions = await _unitOfWork.Transactions.GetRecentActiveByOwnerAsync(userId, 20, cancellationToken);
        var lastSale = recentTransactions.FirstOrDefault(t => t.Type == TransactionType.Sale);
        var lastTransaction = recentTransactions.FirstOrDefault();

        var (contacts, contactsCount) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(
            userId, 1, 1, null, cancellationToken);
        var lastContact = contacts.FirstOrDefault();

        var (notifications, _) = await _unitOfWork.Notifications.GetPagedByOwnerAsync(
            userId, 1, 1, false, cancellationToken);
        var lastNotification = notifications.FirstOrDefault();
        var unreadCount = await _unitOfWork.Notifications.GetUnreadCountAsync(userId, cancellationToken);

        return new List<AgentStatusDto>
        {
            new()
            {
                Key = "manager",
                Name = "المدير",
                Description = "بيوزع المهام على الفريق وبيجهز تقريرك الصباحي وإثبات القيمة الأسبوعي.",
                Status = overdue.Count > 0 || dueToday.Count > 0 ? "needs_attention" : "active",
                StatusText = overdue.Count > 0
                    ? $"فيه {overdue.Count} قسط متأخر محتاج متابعة"
                    : dueToday.Count > 0
                        ? $"فيه {dueToday.Count} قسط مستحق النهارده"
                        : "كل حاجة تحت السيطرة",
                LastActivityAt = lastTransaction?.CreatedAt,
                LastActivityText = lastTransaction == null
                    ? null
                    : $"آخر عملية مسجلة {lastTransaction.Amount:N0} جنيه لـ {lastTransaction.PartyName}"
            },
            new()
            {
                Key = "collections",
                Name = "التحصيل",
                Description = "بيتابع الأقساط المتأخرة بمراحل تصعيد وبيسجل وعود السداد — من غير إرسال من وراك.",
                Status = overdue.Count > 0 ? "needs_attention" : "idle",
                StatusText = overdue.Count > 0
                    ? $"{overdue.Count} قسط متأخر بإجمالي {overdue.Sum(r => r.Amount):N0} جنيه"
                    : "مفيش متأخرات حالياً",
                LastActivityAt = lastPaid?.PaidAt,
                LastActivityText = lastPaid == null
                    ? null
                    : $"آخر قسط اتسدد {lastPaid.Amount:N0} جنيه من {lastPaid.ContactName ?? lastPaid.PartyName}"
            },
            new()
            {
                Key = "sales",
                Name = "المبيعات وإحياء العملاء",
                Description = "بيراقب العملاء والمبيعات وبيقترح مين ترجع تكلمه.",
                Status = contactsCount > 0 ? "active" : "idle",
                StatusText = contactsCount > 0 ? $"عندك {contactsCount} عميل مسجل" : "لسه مفيش عملاء مسجلين",
                LastActivityAt = lastSale?.CreatedAt,
                LastActivityText = lastSale == null
                    ? null
                    : $"آخر بيع {lastSale.Amount:N0} جنيه لـ {lastSale.PartyName}"
            },
            new()
            {
                Key = "support",
                Name = "خدمة العملاء",
                Description = "بيجهز ردود ورسائل جاهزة وبيتابع إشعاراتك.",
                Status = unreadCount > 0 ? "needs_attention" : "idle",
                StatusText = unreadCount > 0 ? $"عندك {unreadCount} إشعار غير مقروء" : "مفيش إشعارات مستنية",
                LastActivityAt = lastNotification?.CreatedAt,
                LastActivityText = lastNotification?.Title
            },
            new()
            {
                Key = "accountant",
                Name = "المحاسب والمحلل",
                Description = "بيحسب المبيعات والديون والتحصيل من بياناتك الفعلية.",
                Status = lastTransaction != null ? "active" : "idle",
                StatusText = lastTransaction != null
                    ? "بياناتك محدثة لآخر عملية"
                    : "سجّل أول عملية وهنبدأ التحليل",
                LastActivityAt = lastTransaction?.CreatedAt,
                LastActivityText = lastTransaction == null
                    ? null
                    : $"آخر عملية {lastTransaction.Amount:N0} جنيه ({lastTransaction.PartyName})"
            }
        };
    }

    // ───────────────────────── مساعدات ─────────────────────────

    private async Task<AgentSettings> GetOrCreateSettingsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var existing = await _unitOfWork.AgentSettings.GetByOwnerAsync(userId, cancellationToken);
        if (existing != null)
            return existing;

        var created = AgentSettings.CreateDefault(userId);
        await _unitOfWork.AgentSettings.AddAsync(created, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return created;
    }

    private async Task<Guid> ResolveShopIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        var shop = await _unitOfWork.Shops.GetByOwnerIdAsync(userId, cancellationToken);
        return shop?.Id ?? userId;
    }

    private static (string Stage, string StageText) StageFor(int daysOverdue) => daysOverdue switch
    {
        <= 7 => ("gentle", "تذكير ودي"),
        <= 30 => ("firm", "متابعة حازمة"),
        _ => ("escalated", "تصعيد — محتاج قرارك")
    };

    private static string SuggestedMessage(string name, decimal total, int daysOverdue, string stage) => stage switch
    {
        "gentle" => $"أهلاً {name} 👋 فكرناك إن عليك {total:N0} جنيه مستحقة من {daysOverdue} يوم. تقدر تسددها النهارده؟",
        "firm" => $"أهلاً {name}، لسه عليك {total:N0} جنيه متأخرة {daysOverdue} يوم. من فضلك حدد معاد سداد واضح النهارده.",
        _ => $"أهلاً {name}، المبلغ المتأخر {total:N0} جنيه بقاله {daysOverdue} يوم. محتاجين نسوي الحساب فوراً — كلمنا النهارده عشان نتفق."
    };

    private static string ModeText(AgentMode mode) =>
        mode == AgentMode.Autopilot ? "autopilot" : "assistant";

    private static AgentSettingsDto ToSettingsDto(AgentSettings settings) => new()
    {
        Mode = ModeText(settings.Mode),
        MaxPostponeDays = settings.MaxPostponeDays,
        MaxDiscountPercent = settings.MaxDiscountPercent,
        DoNotContact = DoNotContactList.Parse(settings),
        UpdatedAt = settings.UpdatedAt
    };

    private static CollectionPromiseDto ToPromiseDto(CollectionPromise promise) => new()
    {
        Id = promise.Id,
        ContactId = promise.ContactId,
        ContactName = promise.ContactName,
        PhoneNumber = promise.PhoneNumber,
        InstallmentId = promise.InstallmentId,
        Amount = promise.Amount,
        PromisedDate = promise.PromisedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        Status = promise.Status.ToString().ToLowerInvariant(),
        Note = promise.Note,
        CreatedAt = promise.CreatedAt
    };
}
