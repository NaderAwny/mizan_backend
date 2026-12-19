using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Transactions;
using Mizan.Application.DTOs.VoiceNotes;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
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
            Data = results.Select(x => x.Data).ToList(),
            Steps = calls.Take(MaxToolsPerTurn).Select(c => new AssistantStepDto
            {
                Title = ToolTitle(c.Name),
                Agent = ToolAgent(c.Name),
                Status = "done"
            }).ToList()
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

            case "get_notifications":
                return await ToolNotificationsWithPeriodAsync(call, userId, ct);

            case "get_transaction_details":
                return await ToolGetTransactionDetailsAsync(call, userId, ct);

            case "search_transactions":
                return await ToolSearchTransactionsAsync(call, userId, ct);

            case "get_installments_of_transaction":
                return await ToolGetInstallmentsOfTransactionAsync(call, userId, ct);

            case "get_voice_recordings_summary":
                return await ToolVoiceRecordingsSummaryAsync(call, userId, ct);

            case "list_voice_recordings":
                return await ToolListVoiceRecordingsAsync(call, userId, ct);

            case "get_voice_recording_details":
                return await ToolGetVoiceRecordingDetailsAsync(call, userId, ct);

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

    // ───────────────────────── الإشعارات (مع فلتر التاريخ) ─────────────────────────

    private async Task<AssistantResponse> ToolNotificationsWithPeriodAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        if (_notificationService == null)
            return new AssistantResponse { Type = "answer", Message = "الإشعارات مش متاحة دلوقتي." };

        var unreadOnly = call.Bool("unread_only");
        var page = await _notificationService.GetPagedAsync(userId, 1, 50, unreadOnly, ct);
        var items = page.Items.ToList();

        var period = (call.Str("period") ?? "").Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(period))
        {
            var todayLocal = EgyptTime.TodayLocal();
            DateTime? fromLocal = null, toLocal = null;
            switch (period)
            {
                case "today": fromLocal = todayLocal; toLocal = todayLocal; break;
                case "yesterday": fromLocal = todayLocal.AddDays(-1); toLocal = todayLocal.AddDays(-1); break;
                case "this_week":
                    var diff = ((int)todayLocal.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7;
                    fromLocal = todayLocal.AddDays(-diff); toLocal = todayLocal; break;
                case "last_week":
                    var diffL = ((int)todayLocal.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7;
                    fromLocal = todayLocal.AddDays(-diffL - 7); toLocal = todayLocal.AddDays(-diffL - 1); break;
                case "this_month": fromLocal = new DateTime(todayLocal.Year, todayLocal.Month, 1); toLocal = todayLocal; break;
                case "last_month":
                    var fm = new DateTime(todayLocal.Year, todayLocal.Month, 1).AddMonths(-1);
                    fromLocal = fm; toLocal = fm.AddMonths(1).AddDays(-1); break;
                case "specific_date":
                    var dateStr = call.Str("date");
                    if (DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var sd))
                        fromLocal = toLocal = sd.Date;
                    break;
            }
            if (fromLocal.HasValue)
            {
                var (fUtc, tUtc) = EgyptTime.LocalDateRangeToUtc(fromLocal.Value, toLocal ?? fromLocal.Value);
                items = items.Where(n => n.CreatedAt >= fUtc && n.CreatedAt < tUtc).ToList();
            }
        }

        if (items.Count == 0)
            return new AssistantResponse { Type = "answer", Message = unreadOnly ? "مفيش إشعارات غير مقروءة في هذه الفترة." : "مفيش إشعارات في هذه الفترة." };

        var header = $"الإشعارات ({items.Count}):";
        var lines = items.Take(15).Select(n => $"• {n.Title}: {Trunc(n.Message, 80)}");
        return new AssistantResponse
        {
            Type = "answer",
            Message = header + "\n" + string.Join("\n", lines),
            Data = new { totalCount = items.Count }
        };
    }

    // ───────────────────────── العمليات ─────────────────────────

    private async Task<AssistantResponse> ToolGetTransactionDetailsAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        var txIdStr = call.Str("transaction_id");
        if (!string.IsNullOrWhiteSpace(txIdStr) && Guid.TryParse(txIdStr, out var txGuid))
        {
            try
            {
                var tx = await _transactionService.GetByIdAsync(userId, txGuid, ct);
                return FormatTransactionDetails(tx);
            }
            catch { /* fall through to search */ }
        }

        var contact = call.Str("contact_name");
        Guid? contactId = null;
        if (!string.IsNullOrWhiteSpace(contact) && _contactService != null)
        {
            var cp = await _contactService.GetPagedAsync(userId, 1, 10, contact, ct);
            if (cp.Items.Count == 1) contactId = cp.Items[0].Id;
            else if (cp.Items.Count > 1)
                return new AssistantResponse { Type = "clarification", Message = $"لقيت {cp.Items.Count} عملاء بالاسم ده، تقصد مين؟", Options = cp.Items.Take(5).Select((c, i) => $"{i + 1}. {c.Name}").ToList() };
        }

        var txPage = await _transactionService.GetPagedAsync(userId, 1, 10, contactId: contactId, cancellationToken: ct);
        if (txPage.Items.Count == 0) return new AssistantResponse { Type = "answer", Message = "مش لاقي عمليات مطابقة." };
        if (txPage.Items.Count == 1) return FormatTransactionDetails(txPage.Items[0]);

        var opts = txPage.Items.Take(5).Select((t, i) => $"{i + 1}. {t.PartyName ?? "؟"} - {t.Amount:N0} جنيه - {ToEgypt(t.TransactionDate):yyyy-MM-dd}").ToList();
        return new AssistantResponse { Type = "clarification", Message = "لقيت أكتر من عملية، تقصد إيه؟", Options = opts };
    }

    private AssistantResponse FormatTransactionDetails(TransactionResponse tx)
    {
        var msg = $"عملية {TxTypeAr(tx.Type)} - {tx.PartyName ?? "بدون اسم"} - {tx.Amount:N0} جنيه ({PayAr(tx.PaymentMethod)}) - {ToEgypt(tx.TransactionDate):yyyy-MM-dd}";
        return new AssistantResponse { Type = "answer", Message = msg, Data = tx };
    }

    private async Task<AssistantResponse> ToolSearchTransactionsAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        var contact = call.Str("contact_name");
        var typeStr = call.Str("type");
        var period = (call.Str("period") ?? "this_month").Trim().ToLowerInvariant();

        TransactionType? txType = Enum.TryParse<TransactionType>(typeStr, true, out var tt) ? tt : null;
        Guid? contactId = null;
        if (!string.IsNullOrWhiteSpace(contact) && _contactService != null)
        {
            var cp = await _contactService.GetPagedAsync(userId, 1, 5, contact, ct);
            if (cp.Items.Count == 1) contactId = cp.Items[0].Id;
        }

        var today = EgyptTime.TodayLocal();
        DateTime? fromUtc = null, toUtc = null;
        switch (period)
        {
            case "today":
                (fromUtc, toUtc) = EgyptTime.LocalDateRangeToUtc(today, today);
                break;
            case "this_month":
                (fromUtc, toUtc) = EgyptTime.LocalDateRangeToUtc(new DateTime(today.Year, today.Month, 1), today);
                break;
            case "last_month":
                var fmTx = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
                (fromUtc, toUtc) = EgyptTime.LocalDateRangeToUtc(fmTx, fmTx.AddMonths(1).AddDays(-1));
                break;
        }

        var txPage = await _transactionService.GetPagedAsync(userId, 1, 15, contactId: contactId, type: txType, dateFrom: fromUtc, dateTo: toUtc, cancellationToken: ct);
        if (txPage.Items.Count == 0) return new AssistantResponse { Type = "answer", Message = "مش لاقي عمليات مطابقة." };

        var lines = txPage.Items.Take(10).Select(t => $"• {TxTypeAr(t.Type)} {t.Amount:N0} جنيه - {t.PartyName ?? "؟"} - {ToEgypt(t.TransactionDate):yyyy-MM-dd}");
        return new AssistantResponse
        {
            Type = "answer",
            Message = $"العمليات (إجمالي {txPage.TotalCount}):\n" + string.Join("\n", lines),
            Data = new { totalCount = txPage.TotalCount }
        };
    }

    private async Task<AssistantResponse> ToolGetInstallmentsOfTransactionAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        var txIdStr = call.Str("transaction_id");
        TransactionResponse? tx = null;
        if (!string.IsNullOrWhiteSpace(txIdStr) && Guid.TryParse(txIdStr, out var txGuid))
        {
            try { tx = await _transactionService.GetByIdAsync(userId, txGuid, ct); } catch { /* fall through */ }
        }

        if (tx == null)
        {
            var contact = call.Str("contact_name");
            Guid? cid = null;
            if (!string.IsNullOrWhiteSpace(contact) && _contactService != null)
            {
                var cp = await _contactService.GetPagedAsync(userId, 1, 5, contact, ct);
                if (cp.Items.Count == 1) cid = cp.Items[0].Id;
            }
            var txPage = await _transactionService.GetPagedAsync(userId, 1, 10, contactId: cid, cancellationToken: ct);
            var installmentTxs = txPage.Items.Where(t => t.IsInstallment).ToList();
            if (installmentTxs.Count == 0) return new AssistantResponse { Type = "answer", Message = "مش لاقي عمليات تقسيط مطابقة." };
            if (installmentTxs.Count == 1)
                tx = await _transactionService.GetByIdAsync(userId, installmentTxs[0].Id, ct);
            else
                return new AssistantResponse { Type = "clarification", Message = "لقيت أكتر من عملية تقسيط، تقصد إيه؟", Options = installmentTxs.Take(5).Select((t, i) => $"{i + 1}. {t.PartyName ?? "؟"} - {t.Amount:N0} جنيه - {ToEgypt(t.TransactionDate):yyyy-MM-dd}").ToList() };
        }

        if (tx?.Installments == null || tx.Installments.Count == 0)
            return new AssistantResponse { Type = "answer", Message = "العملية دي مفيهاش أقساط." };

        var lines = tx.Installments.Select(i =>
            $"القسط {i.InstallmentNumber}: {i.Amount:N0} جنيه - {ToEgypt(i.DueDate):yyyy-MM-dd} - {(i.Status == InstallmentStatus.Paid ? "✅ مدفوع" : i.Status == InstallmentStatus.Overdue ? "⚠️ متأخر" : "🕐 قادم")}");

        return new AssistantResponse
        {
            Type = "answer",
            Message = $"أقساط {tx.PartyName ?? "؟"} ({tx.Installments.Count} قسط، متبقي {tx.TotalRemaining:N0} جنيه):\n" + string.Join("\n", lines),
            Data = new { transactionId = tx.Id, installments = tx.Installments }
        };
    }

    // ───────────────────────── التسجيلات الصوتية ─────────────────────────

    private async Task<AssistantResponse> ToolVoiceRecordingsSummaryAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        if (_voiceNoteService == null)
            return new AssistantResponse { Type = "answer", Message = "التسجيلات الصوتية مش متاحة دلوقتي." };

        var period = call.Str("period") ?? "this_month";
        var summary = await _voiceNoteService.GetSummaryAsync(userId, period, null, null, ct);

        if (summary.Count == 0)
            return new AssistantResponse { Type = "answer", Message = "مفيش تسجيلات صوتية في هذه الفترة." };

        var msg = $"ملخص التسجيلات الصوتية:\n• مبيعات: {summary.TotalSales:N0} جنيه\n• مشتريات: {summary.TotalPurchases:N0} جنيه\n• صافي: {summary.Net:N0} جنيه\n• عدد العمليات: {summary.Count}";
        return new AssistantResponse
        {
            Type = "answer",
            Message = msg,
            Data = new { totalSales = summary.TotalSales, totalPurchases = summary.TotalPurchases, net = summary.Net, count = summary.Count, period = summary.Period }
        };
    }

    private async Task<AssistantResponse> ToolListVoiceRecordingsAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        if (_voiceNoteService == null)
            return new AssistantResponse { Type = "answer", Message = "التسجيلات الصوتية مش متاحة دلوقتي." };

        var limitRaw = call.Int("limit");
        var pageSize = Math.Clamp(limitRaw ?? 10, 1, 20);
        var page = await _voiceNoteService.GetPagedAsync(userId, 1, pageSize, ct);

        if (page.Items.Count == 0) return new AssistantResponse { Type = "answer", Message = "مفيش تسجيلات صوتية." };

        var lines = page.Items.Select((v, i) => $"{i + 1}. {v.ContactName ?? "؟"} - {TxTypeAr((TransactionType)v.OperationType)} {v.Amount:N0} جنيه - {ToEgypt(v.OperationDate):yyyy-MM-dd}");
        return new AssistantResponse
        {
            Type = "answer",
            Message = $"التسجيلات الصوتية ({page.TotalCount} إجمالي):\n" + string.Join("\n", lines),
            Data = new { totalCount = page.TotalCount, items = page.Items }
        };
    }

    private async Task<AssistantResponse> ToolGetVoiceRecordingDetailsAsync(ToolCall call, Guid userId, CancellationToken ct)
    {
        if (_voiceNoteService == null)
            return new AssistantResponse { Type = "answer", Message = "التسجيلات الصوتية مش متاحة دلوقتي." };

        var idStr = call.Str("id");
        if (!string.IsNullOrWhiteSpace(idStr) && Guid.TryParse(idStr, out var gid))
        {
            var vn = await _voiceNoteService.GetByIdAsync(userId, gid, ct);
            var notes = string.IsNullOrWhiteSpace(vn.Notes) ? "" : $"\nملاحظة: {vn.Notes}";
            return new AssistantResponse
            {
                Type = "answer",
                Message = $"تسجيل: {vn.ContactName ?? "؟"} - {TxTypeAr((TransactionType)vn.OperationType)} {vn.Amount:N0} جنيه - {ToEgypt(vn.OperationDate):yyyy-MM-dd}{notes}",
                Data = vn
            };
        }
        return new AssistantResponse { Type = "question", Message = "معرّف التسجيل الصوتي إيه؟" };
    }
}
