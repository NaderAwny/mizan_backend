using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Transactions;
using Mizan.Application.Helpers;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// أدوات القراءة للمساعد (Function Calling). كل أداة بتستخدم services موجودة أصلاً،
/// والرد بيكتبه السيرفر (مفيش بيانات بتتبعت لـ Gemini).
/// </summary>
public partial class AssistantService
{
    private const int MaxToolsPerTurn = 3;

    private static readonly string[] ArabicMonths =
    {
        "يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو",
        "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر"
    };

    private async Task<AssistantResponse> ExecuteReadToolsAsync(
        IReadOnlyList<ToolCall> calls,
        SessionState state,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken ct)
    {
        var results = new List<AssistantResponse>();

        foreach (var call in calls.Take(MaxToolsPerTurn))
        {
            AssistantResponse r;
            try
            {
                r = await ExecuteOneToolAsync(call, state, contacts, shopId, userId, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Assistant tool {Tool} failed", call.Name);
                r = new AssistantResponse
                {
                    Type = "error",
                    Message = "حصلت مشكلة وأنا بجيب البيانات دي. جرّب تاني بعد شوية."
                };
            }

            // لو الأداة محتاجة إجابة من المستخدم (اختيار عميل مثلاً) وقّف وارجع بيها لوحدها
            if (r.Type is "clarification" or "question")
                return r;

            results.Add(r);
        }

        if (results.Count == 0)
            return new AssistantResponse { Type = "answer", Message = "مش قادر أنفّذ الطلب ده دلوقتي." };

        if (results.Count == 1)
            return results[0];

        return new AssistantResponse
        {
            Type = "answer",
            Message = string.Join("\n\n", results.Select(x => x.Message)),
            Data = results.Select(x => x.Data).ToList()
        };
    }

    private async Task<AssistantResponse> ExecuteOneToolAsync(
        ToolCall call,
        SessionState state,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken ct)
    {
        switch (call.Name)
        {
            case "get_statistics":
                return await ToolStatisticsAsync(call, shopId, ct);

            case "get_debts_overview":
                return await HandleTotalDebtsAsync(state, shopId, ct);

            case "list_installments":
                return await ToolListInstallmentsAsync(call, state, shopId, ct);

            case "get_contact_info":
                return await ToolContactInfoAsync(call, state, contacts, shopId, userId, ct);

            case "list_vip_contacts":
                return await ToolVipContactsAsync(userId, ct);

            case "search_contacts":
                return await ToolSearchContactsAsync(call, userId, ct);

            case "list_notifications":
                return await ToolNotificationsAsync(call, userId, ct);

            default:
                _logger.LogWarning("Unknown assistant tool requested: {Tool}", call.Name);
                return new AssistantResponse
                {
                    Type = "answer",
                    Message = "لسه معرفش أعمل الحاجة دي. اسألني عن المبيعات أو المشتريات أو الأقساط أو العملاء أو الإشعارات."
                };
        }
    }

    // ───────────────────────── الإحصائيات ─────────────────────────

    private async Task<AssistantResponse> ToolStatisticsAsync(ToolCall call, Guid shopId, CancellationToken ct)
    {
        var metric = (call.Str("metric") ?? "both").Trim().ToLowerInvariant();
        if (metric != "sales" && metric != "purchases" && metric != "both") metric = "both";

        var period = (call.Str("period") ?? "today").Trim().ToLowerInvariant();
        var showTransactions = call.Bool("show_transactions");
        var today = EgyptTime.TodayLocal().Date;

        decimal sales = 0m, purchases = 0m;
        var count = 0;
        var txs = new List<TransactionResponseDto>();
        string label;

        switch (period)
        {
            case "this_month":
            case "last_month":
            case "specific_month":
            {
                int year, month;
                if (period == "this_month")
                {
                    year = today.Year; month = today.Month;
                    label = $"الشهر ده ({ArabicMonths[month - 1]} {year})";
                }
                else if (period == "last_month")
                {
                    var prev = today.AddMonths(-1);
                    year = prev.Year; month = prev.Month;
                    label = $"الشهر اللي فات ({ArabicMonths[month - 1]} {year})";
                }
                else
                {
                    year = call.Int("year") ?? today.Year;
                    month = call.Int("month") ?? today.Month;
                    if (month < 1 || month > 12 || year < 2000 || year > 2100)
                        return new AssistantResponse { Type = "question", Message = "تقصد أنهي شهر وسنة بالظبط؟" };
                    label = $"شهر {ArabicMonths[month - 1]} {year}";
                }

                var m = await _transactionService.GetMonthlyStatisticsAsync(shopId, year, month, ct);
                sales = m.TotalSales;
                purchases = m.TotalPurchases;
                count = m.OperationsCount;
                txs = m.Transactions;
                break;
            }

            case "this_week":
            case "last_week":
            {
                // الأسبوع في مصر بيبدأ السبت
                var weekStart = StartOfWeek(today);
                var rangeFrom = period == "this_week" ? weekStart : weekStart.AddDays(-7);
                var rangeTo = period == "this_week" ? today : weekStart.AddDays(-1);

                for (var d = rangeFrom; d <= rangeTo; d = d.AddDays(1))
                {
                    var day = await _transactionService.GetDailyStatisticsAsync(shopId, d, ct);
                    sales += day.TotalSales;
                    purchases += day.TotalPurchases;
                    count += day.OperationsCount;
                    txs.AddRange(day.Transactions);
                }

                label = period == "this_week"
                    ? $"الأسبوع ده (من {rangeFrom:yyyy-MM-dd})"
                    : $"الأسبوع اللي فات ({rangeFrom:yyyy-MM-dd} → {rangeTo:yyyy-MM-dd})";
                break;
            }

            default: // today | yesterday | specific_date
            {
                var date = today;
                if (period == "yesterday")
                {
                    date = today.AddDays(-1);
                    label = "امبارح";
                }
                else if (period == "specific_date")
                {
                    if (!DateTime.TryParseExact(call.Str("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out date))
                        return new AssistantResponse { Type = "question", Message = "تقصد أنهي تاريخ بالظبط؟" };
                    label = $"يوم {date:yyyy-MM-dd}";
                }
                else
                {
                    label = "النهارده";
                }

                var day = await _transactionService.GetDailyStatisticsAsync(shopId, date, ct);
                sales = day.TotalSales;
                purchases = day.TotalPurchases;
                count = day.OperationsCount;
                txs = day.Transactions;
                break;
            }
        }

        var sb = new StringBuilder();
        if (count == 0 && sales == 0m && purchases == 0m)
        {
            sb.Append($"مفيش عمليات مسجّلة {label}.");
        }
        else
        {
            switch (metric)
            {
                case "sales":
                    sb.Append($"مبيعاتك {label}: {sales:N0} جنيه.");
                    break;
                case "purchases":
                    sb.Append($"مشترياتك {label}: {purchases:N0} جنيه.");
                    break;
                default:
                    sb.Append($"{label}: مبيعات {sales:N0} جنيه، ومشتريات {purchases:N0} جنيه.");
                    break;
            }

            sb.Append($" عدد العمليات في الفترة: {count}.");
            if (metric != "purchases" && sales > 0m)
                sb.Append(" (المبيعات بتشمل تحصيل الأقساط)");
        }

        var relevant = txs
            .Where(t => metric switch
            {
                "sales" => t.OperationType == TransactionType.Sale || t.OperationType == TransactionType.InstallmentCollection,
                "purchases" => t.OperationType == TransactionType.Purchase || t.OperationType == TransactionType.InstallmentPayment,
                _ => true
            })
            .OrderByDescending(t => t.OperationDate)
            .ToList();

        if (showTransactions && relevant.Count > 0)
        {
            sb.Append("\n");
            foreach (var t in relevant.Take(8))
                sb.Append($"\n• {t.PartyName}: {t.Amount:N0} جنيه ({TxTypeAr(t.OperationType)}، {PayAr(t.PaymentMethod)})");
            if (relevant.Count > 8)
                sb.Append($"\n... و {relevant.Count - 8} عمليات تانية.");
        }

        return new AssistantResponse
        {
            Type = "answer",
            Message = sb.ToString(),
            Data = new
            {
                metric,
                period,
                label,
                totalSales = sales,
                totalPurchases = purchases,
                operationsCount = count,
                transactions = relevant.Take(20).Select(t => new
                {
                    partyName = t.PartyName,
                    type = t.OperationType.ToString(),
                    amount = t.Amount,
                    paymentMethod = t.PaymentMethod.ToString(),
                    date = t.OperationDate
                }).ToList()
            }
        };
    }

    private static DateTime StartOfWeek(DateTime today)
    {
        var daysSinceSaturday = ((int)today.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7;
        return today.AddDays(-daysSinceSaturday);
    }

    // ───────────────────────── الأقساط ─────────────────────────

    private async Task<AssistantResponse> ToolListInstallmentsAsync(
        ToolCall call, SessionState state, Guid shopId, CancellationToken ct)
    {
        var status = (call.Str("status") ?? "overdue").Trim().ToLowerInvariant();

        switch (status)
        {
            case "overdue":
                return await HandleListOverdueInstallmentsAsync(state, shopId, ct);

            case "due_today":
                return await HandleListDueTodayAsync(state, shopId, ct);

            case "paid":
            {
                var history = await _installmentDashboardService.GetHistoryAsync(shopId, "paid", 1, 20, ct);
                if (history.Items.Count == 0)
                    return new AssistantResponse { Type = "answer", Message = "مفيش أقساط مدفوعة مسجّلة." };

                var lines = history.Items.Take(8).Select(i =>
                    $"• {i.ContactName}: {i.Amount:N0} جنيه" +
                    (i.PaidAt.HasValue ? $" (اتدفع {ToEgypt(i.PaidAt.Value):yyyy-MM-dd})" : ""));

                return new AssistantResponse
                {
                    Type = "answer",
                    Message = $"آخر الأقساط المدفوعة (إجمالي {history.TotalCount}):\n" + string.Join("\n", lines),
                    Data = new { totalCount = history.TotalCount }
                };
            }

            default: // upcoming
            {
                var history = await _installmentDashboardService.GetHistoryAsync(shopId, "upcoming", 1, 20, ct);
                if (history.Items.Count == 0)
                    return new AssistantResponse { Type = "answer", Message = "مفيش أقساط قادمة." };

                // نحفظ القايمة عشان "فكّرهم" بعدها تشتغل
                state.LastResultRefs = new LastResultRefs
                {
                    Category = "upcoming_installments",
                    Items = history.Items.Select(i => new ResultRefItem
                    {
                        Id = i.InstallmentId,
                        ContactId = i.ContactId,
                        ContactName = i.ContactName,
                        Amount = i.Amount,
                        DueDate = i.DueDate
                    }).ToList()
                };

                var lines = history.Items.Take(8).Select(i =>
                    $"• {i.ContactName}: {i.Amount:N0} جنيه (يوم {i.DueDate:yyyy-MM-dd})");

                return new AssistantResponse
                {
                    Type = "answer",
                    Message = $"الأقساط القادمة ({history.TotalCount}):\n" + string.Join("\n", lines) +
                              (history.TotalCount > 8 ? $"\n... و {history.TotalCount - 8} أقساط تانية." : ""),
                    Data = new { totalCount = history.TotalCount, items = state.LastResultRefs.Items }
                };
            }
        }
    }

    // ───────────────────────── العملاء ─────────────────────────

    private async Task<AssistantResponse> ToolContactInfoAsync(
        ToolCall call,
        SessionState state,
        List<ContactLookupDto> contacts,
        Guid shopId,
        Guid userId,
        CancellationToken ct)
    {
        var name = call.Str("contact_name");

        // نفس منطق الحساب والتشابه الموجود (بيحط PendingChoice لو فيه أكتر من عميل)
        var balance = await HandleContactBalanceAsync(
            state,
            new ParsedCommand { Intent = AssistantIntent.ContactBalance, ContactName = name },
            contacts, shopId, userId, ct);

        if (balance.Type != "answer" || _contactService == null || string.IsNullOrWhiteSpace(name))
            return balance;

        var match = ArabicTextNormalizer.MatchContact(name, contacts);
        if (!match.HasMatch)
            return balance;

        try
        {
            var details = await _contactService.GetContactTransactionsAsync(userId, match.MatchedContact!.Id, ct);
            var recent = details.Transactions
                .OrderByDescending(t => t.TransactionDate)
                .Take(5)
                .ToList();

            if (recent.Count == 0)
                return balance;

            var lines = recent.Select(t =>
                $"• {ToEgypt(t.TransactionDate):yyyy-MM-dd}: {TxTypeAr(t.Type)} {t.Amount:N0} جنيه ({PayAr(t.PaymentMethod)})");

            return new AssistantResponse
            {
                Type = "answer",
                Message = balance.Message + $"\nآخر عملياته (من {details.TotalTransactions}):\n" + string.Join("\n", lines),
                Data = new
                {
                    balance = balance.Data,
                    recentTransactions = recent.Select(t => new
                    {
                        type = t.Type.ToString(),
                        amount = t.Amount,
                        paymentMethod = t.PaymentMethod.ToString(),
                        date = t.TransactionDate
                    }).ToList()
                }
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not load recent transactions for contact.");
            return balance; // الرصيد كفاية لو التفاصيل فشلت
        }
    }

    private async Task<AssistantResponse> ToolVipContactsAsync(Guid userId, CancellationToken ct)
    {
        if (_contactService == null)
            return new AssistantResponse { Type = "answer", Message = "قائمة العملاء المميزين مش متاحة دلوقتي." };

        var page = await _contactService.GetVipContactsAsync(userId, 1, 20, ct);
        var items = page.Items.ToList();

        if (items.Count == 0)
            return new AssistantResponse { Type = "answer", Message = "مفيش عملاء مميزين لسه." };

        var lines = items.Take(10).Select(c => $"• {c.Name}");
        return new AssistantResponse
        {
            Type = "answer",
            Message = $"عملاءك المميزين ({page.TotalCount}):\n" + string.Join("\n", lines),
            Data = new { totalCount = page.TotalCount, names = items.Select(c => c.Name).ToList() }
        };
    }

    private async Task<AssistantResponse> ToolSearchContactsAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        var query = call.Str("query");
        if (string.IsNullOrWhiteSpace(query))
            return new AssistantResponse { Type = "question", Message = "تدوّر على مين؟" };

        if (_contactService == null)
            return new AssistantResponse { Type = "answer", Message = "البحث عن العملاء مش متاح دلوقتي." };

        var page = await _contactService.GetPagedAsync(userId, 1, 10, query, ct);
        var items = page.Items.ToList();

        if (items.Count == 0)
            return new AssistantResponse { Type = "answer", Message = $"مفيش عميل باسم «{query}»." };

        var lines = items.Select(c => $"• {c.Name}");
        return new AssistantResponse
        {
            Type = "answer",
            Message = $"لقيت {page.TotalCount} عميل:\n" + string.Join("\n", lines),
            Data = new { totalCount = page.TotalCount, names = items.Select(c => c.Name).ToList() }
        };
    }

    // ───────────────────────── الإشعارات ─────────────────────────

    private async Task<AssistantResponse> ToolNotificationsAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        if (_notificationService == null)
            return new AssistantResponse { Type = "answer", Message = "الإشعارات مش متاحة دلوقتي." };

        var unreadOnly = call.Bool("unread_only");
        var page = await _notificationService.GetPagedAsync(userId, 1, 8, unreadOnly, ct);
        var items = page.Items.ToList();

        if (items.Count == 0)
        {
            return new AssistantResponse
            {
                Type = "answer",
                Message = unreadOnly ? "مفيش إشعارات غير مقروءة." : "مفيش إشعارات."
            };
        }

        var header = unreadOnly
            ? $"عندك {page.TotalCount} إشعار غير مقروء:"
            : $"آخر الإشعارات (إجمالي {page.TotalCount}):";

        var lines = items.Select(n => $"• {n.Title}: {Trunc(n.Message, 90)}");
        return new AssistantResponse
        {
            Type = "answer",
            Message = header + "\n" + string.Join("\n", lines),
            Data = new { totalCount = page.TotalCount, unreadOnly }
        };
    }

    // ───────────────────────── مساعدات ─────────────────────────

    private static string TxTypeAr(TransactionType t) => t switch
    {
        TransactionType.Sale => "بيع",
        TransactionType.Purchase => "شراء",
        TransactionType.InstallmentCollection => "تحصيل قسط",
        TransactionType.InstallmentPayment => "سداد قسط",
        _ => t.ToString()
    };

    private static string PayAr(PaymentMethod p) => p switch
    {
        PaymentMethod.Cash => "كاش",
        PaymentMethod.BankTransfer => "تحويل",
        PaymentMethod.Deferred => "آجل",
        _ => p.ToString()
    };

    private static DateTime ToEgypt(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), EgyptTime.Zone);

    private static string Trunc(string? s, int max) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "...");
}
