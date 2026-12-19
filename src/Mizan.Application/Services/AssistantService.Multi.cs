using System.Globalization;
using System.Text.RegularExpressions;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.CompanyFlow;
using Mizan.Application.DTOs.Contacts;
using Mizan.Application.DTOs.Transactions;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Time;

namespace Mizan.Application.Services;

/// <summary>
/// يا ميزان متعدد الطلبات: خطة خطوات ظاهرة، أدوات حقيقية، سؤال عن الناقص
/// (موبايل/إيميل) وحفظ pending وإكمال من حيث وقف، تأكيد قبل الفلوس/الإرسال/الحذف.
/// الرد كتابة فقط دائمًا. Parser عربي محلي آمن يعمل حتى دون Gemini.
/// </summary>
public partial class AssistantService
{
    private async Task<AssistantResponse?> TryHandleMultiAsync(
        AssistantSession session, SessionState state, Guid userId, Guid shopId,
        string text, CancellationToken ct)
    {
        // إكمال خطة محفوظة: إجابة عن سؤال ناقص أو تأكيد/إلغاء
        if (state.MultiPlan != null &&
            (state.MultiPlan.AwaitingField != null || state.MultiPlan.AwaitingConfirmation))
        {
            return await ContinueMultiPlanAsync(state, userId, shopId, text, ct);
        }

        var plan = ParseMultiRequest(text);
        if (plan == null) return null;

        state.MultiPlan = plan;
        return await ExecuteMultiPlanAsync(state, userId, shopId, confirmed: false, ct);
    }

    private async Task<AssistantResponse> ContinueMultiPlanAsync(
        SessionState state, Guid userId, Guid shopId, string text, CancellationToken ct)
    {
        var plan = state.MultiPlan!;
        var normalized = NormalizeDigits(text.Trim());

        if (ContainsAny(normalized, "الغي", "إلغاء", "الغاء", "بلاش", "سيبك", "وقف الخطة"))
        {
            state.MultiPlan = null;
            return new AssistantResponse
            {
                Type = "cancelled",
                Message = "لغيت الخطة. الخطوات اللي اتنفذت قبل كده فضلت زي ما هي.",
                Steps = plan.Steps.Select(ToStepDto).ToList()
            };
        }

        if (plan.AwaitingConfirmation)
        {
            if (!ContainsAny(normalized, "ايوه", "أيوه", "تمام", "أكد", "اكد", "نفذ", "موافق", "yes", "ok"))
            {
                return new AssistantResponse
                {
                    Type = "confirmation",
                    Message = "لسه مستني تأكيدك. اكتب «تمام» للتنفيذ أو «الغي» للإلغاء.",
                    Steps = plan.Steps.Select(ToStepDto).ToList(),
                    PendingQuestion = plan.PendingQuestion,
                    NeedsConfirmation = true
                };
            }
            plan.AwaitingConfirmation = false;
            plan.PendingQuestion = null;
            return await ExecuteMultiPlanAsync(state, userId, shopId, confirmed: true, ct);
        }

        // إجابة عن حقل ناقص
        var waiting = plan.Steps.FirstOrDefault(s => s.Status == "waiting");
        if (waiting != null)
        {
            if (plan.AwaitingField == "contact_info")
            {
                var phone = ExtractPhone(normalized);
                var email = ExtractEmail(normalized);
                if (phone != null) waiting.PhoneNumber = phone;
                if (email != null) waiting.Email = email;
                if (phone == null && email == null &&
                    !ContainsAny(normalized, "من غير", "مش معايا", "معنديش", "تخطي", "كمل", "كمّل"))
                {
                    return new AssistantResponse
                    {
                        Type = "question",
                        Message = "محتاج رقم موبايل (01xxxxxxxxx) أو إيميل العميل، أو اكتب «كمل من غير» وأكمل من غيرهم.",
                        Steps = plan.Steps.Select(ToStepDto).ToList(),
                        PendingQuestion = plan.PendingQuestion
                    };
                }
            }
            else if (plan.AwaitingField == "amount")
            {
                var amount = ExtractAmount(normalized);
                if (amount == null)
                {
                    return new AssistantResponse
                    {
                        Type = "question",
                        Message = "المبلغ كام جنيه؟",
                        Steps = plan.Steps.Select(ToStepDto).ToList(),
                        PendingQuestion = plan.PendingQuestion
                    };
                }
                waiting.Amount = amount;
            }
            else if (plan.AwaitingField == "contact_name")
            {
                var name = normalized.Trim();
                if (name.Length == 0 || name.Length > 100)
                {
                    return new AssistantResponse
                    {
                        Type = "question",
                        Message = "اسم العميل إيه؟",
                        Steps = plan.Steps.Select(ToStepDto).ToList(),
                        PendingQuestion = plan.PendingQuestion
                    };
                }
                waiting.ContactName = name;
            }
            waiting.Status = "pending";
        }
        plan.AwaitingField = null;
        plan.PendingQuestion = null;
        return await ExecuteMultiPlanAsync(state, userId, shopId, confirmed: false, ct);
    }

    private async Task<AssistantResponse> ExecuteMultiPlanAsync(
        SessionState state, Guid userId, Guid shopId, bool confirmed, CancellationToken ct)
    {
        var plan = state.MultiPlan!;
        var messages = new List<string>();

        foreach (var step in plan.Steps.Where(s => s.Status is "pending" or "waiting"))
        {
            // سؤال عن الناقص قبل التنفيذ
            if (step.Kind == "create_contact")
            {
                if (string.IsNullOrWhiteSpace(step.ContactName))
                    return AskQuestion(plan, step, "contact_name", "اسم العميل الجديد إيه؟");
                if (string.IsNullOrWhiteSpace(step.PhoneNumber) && string.IsNullOrWhiteSpace(step.Email))
                    return AskQuestion(plan, step, "contact_info",
                        $"رقم موبايل {step.ContactName} أو إيميله إيه؟ الشركة محتاجاهم عشان توصله. أو اكتب «كمل من غير».");
            }
            if (step.Kind == "create_installment" && step.Amount == null)
                return AskQuestion(plan, step, "amount", "مبلغ القسط/العملية كام جنيه؟");

            // تأكيد قبل الفلوس/الإرسال/الحذف/تشغيل الشركة
            if (!confirmed && step.Kind is "create_installment" or "send_reminder" or "delete_transaction" or "create_flow")
            {
                plan.AwaitingConfirmation = true;
                plan.PendingQuestion = $"أكد تنفيذ: {step.Title}؟ اكتب «تمام» أو «الغي».";
                return new AssistantResponse
                {
                    Type = "confirmation",
                    Message = string.Join("\n", messages.Append(plan.PendingQuestion)),
                    Steps = plan.Steps.Select(ToStepDto).ToList(),
                    PendingQuestion = plan.PendingQuestion,
                    NeedsConfirmation = true
                };
            }

            try
            {
                var result = await ExecuteMultiStepAsync(plan, step, state, userId, shopId, ct);
                step.Status = "done";
                step.Result = result;
                messages.Add($"✓ {step.Title}: {result}");
            }
            catch (Exception ex)
            {
                step.Status = "failed";
                step.Result = ex.Message;
                messages.Add($"✗ {step.Title}: {ex.Message}");
            }
        }

        var steps = plan.Steps.Select(ToStepDto).ToList();
        state.MultiPlan = null;
        return new AssistantResponse
        {
            Type = "success",
            Message = string.Join("\n", messages),
            Steps = steps
        };
    }

    private static AssistantResponse AskQuestion(
        AssistantMultiPlan plan, AssistantMultiStep step, string field, string question)
    {
        step.Status = "waiting";
        plan.AwaitingField = field;
        plan.PendingQuestion = question;
        return new AssistantResponse
        {
            Type = "question",
            Message = question,
            Steps = plan.Steps.Select(ToStepDto).ToList(),
            PendingQuestion = question
        };
    }

    private async Task<string> ExecuteMultiStepAsync(
        AssistantMultiPlan plan, AssistantMultiStep step, SessionState state,
        Guid userId, Guid shopId, CancellationToken ct)
    {
        switch (step.Kind)
        {
            case "create_contact":
            {
                var (existing, _) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(userId, 1, 500, null, ct);
                var match = existing.FirstOrDefault(c =>
                    string.Equals(c.Name.Trim(), step.ContactName!.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    step.ContactId = match.Id;
                    return $"العميل موجود أصلًا ({match.Name})";
                }
                Guid contactId;
                if (_contactService != null)
                {
                    var created = await _contactService.CreateAsync(userId, new CreateContactRequest
                    {
                        Name = step.ContactName!,
                        PhoneNumber = step.PhoneNumber
                    }, ct);
                    contactId = created.Id;
                }
                else
                {
                    var contact = Contact.Create(userId, step.ContactName!, step.PhoneNumber, null);
                    if (!string.IsNullOrWhiteSpace(step.Email)) contact.SetContactEmail(step.Email);
                    await _unitOfWork.Contacts.AddAsync(contact, ct);
                    await _unitOfWork.SaveChangesAsync(ct);
                    contactId = contact.Id;
                }
                if (!string.IsNullOrWhiteSpace(step.Email) && _contactService != null)
                {
                    var contact = await _unitOfWork.Contacts.GetByIdAsync(contactId, userId, ct);
                    if (contact != null)
                    {
                        contact.SetContactEmail(step.Email);
                        _unitOfWork.Contacts.Update(contact);
                        await _unitOfWork.SaveChangesAsync(ct);
                    }
                }
                step.ContactId = contactId;
                // اربط الخطوات التالية بنفس العميل
                foreach (var later in plan.Steps.Where(s => s.Status is "pending" or "waiting"))
                {
                    later.ContactId ??= contactId;
                    later.ContactName ??= step.ContactName;
                }
                return $"اتضاف {step.ContactName}" +
                       (step.PhoneNumber != null ? $" بموبايل {step.PhoneNumber}" : "") +
                       (step.Email != null ? $" وإيميل {step.Email}" : "");
            }
            case "create_installment":
            {
                var count = step.InstallmentsCount ?? 1;
                var today = EgyptTime.TodayLocal();
                var response = await _transactionService.CreateAsync(userId, new CreateTransactionRequest
                {
                    ContactId = step.ContactId,
                    PartyName = step.ContactName,
                    Type = TransactionType.Sale,
                    Amount = step.Amount!.Value,
                    PaymentMethod = PaymentMethod.Deferred,
                    TransactionDate = today,
                    IsInstallment = count >= 2,
                    InstallmentPlanMode = count >= 2 ? InstallmentPlanMode.Automatic : null,
                    InstallmentCount = count >= 2 ? count : null,
                    FirstInstallmentDate = count >= 2 ? today.AddMonths(1) : null,
                    Frequency = count >= 2 ? InstallmentFrequency.Monthly : null
                }, ct);
                return count >= 2
                    ? $"اتعملت عملية {step.Amount:0.##} جنيه على {count} أقساط شهرية"
                    : $"اتسجلت عملية {step.Amount:0.##} جنيه آجل";
            }
            case "create_flow":
            {
                if (_companyFlowService == null)
                    return "خدمة فلو الشركة غير متاحة في هذه النسخة";
                var existingFlow = await _companyFlowService.GetFlowAsync(userId, ct);
                if (existingFlow != null)
                    return "فلو الشركة موجود أصلًا — افتح شاشة الشركة لمراجعته وتشغيله";
                await _companyFlowService.SaveFlowAsync(userId, new SaveCompanyFlowRequest
                {
                    Name = "حصّل فلوسي",
                    Enabled = false,
                    DefinitionJson = CompanyFlowTemplates.BuildDefinitionJson("collect-overdue")
                }, ct);
                return "اتعمل فلو «حصّل فلوسي» ولسه واقف — شغّله من شاشة الشركة بعد مراجعته";
            }
            case "send_reminder":
            {
                var count = await _reminderScanner.ScanForOwnerAsync(userId, null, ct);
                return $"اتفحصت التذكيرات واتعالج {count} تذكير";
            }
            case "delete_transaction":
                return "الحذف محتاج تحديد العملية بالضبط من شاشة المعاملات — لم أحذف شيئًا";
            case "query_overdue":
            {
                var response = await HandleListOverdueInstallmentsAsync(state, shopId, ct);
                return response.Message;
            }
            case "query_sales":
            {
                var response = await HandleSalesTodayAsync(state, shopId, ct);
                return response.Message;
            }
            default:
                return "خطوة غير معروفة — اتخطيتها";
        }
    }

    /// <summary>Parser عربي آمن: يكتشف طلبًا مركبًا (خطوتين فأكثر) فقط.</summary>
    public static AssistantMultiPlan? ParseMultiRequest(string text)
    {
        var normalized = NormalizeDigits(text.Trim());
        var found = new List<(int Index, AssistantMultiStep Step)>();

        var phone = ExtractPhone(normalized);
        var email = ExtractEmail(normalized);

        var contactMatch = Regex.Match(normalized,
            @"(ضيف|أضف|اضف|سجّل|سجل)\s+(عميل|زبون|طرف)\s+(?:اسمه\s+)?([^\s،,؛;]+(?:\s+[^\s،,؛;]+)?)");
        if (contactMatch.Success)
        {
            var name = CleanName(contactMatch.Groups[3].Value);
            found.Add((contactMatch.Index, new AssistantMultiStep
            {
                Kind = "create_contact",
                Title = $"إضافة عميل {name}",
                ContactName = name,
                PhoneNumber = phone,
                Email = email
            }));
        }

        var installmentIndex = IndexOfAny(normalized, "قسط", "أقساط", "اقساط", "آجل", "اجل");
        if (installmentIndex >= 0 && ContainsAny(normalized, "اعمل", "سجّل", "سجل", "ضيف", "أضف", "على"))
        {
            var amount = ExtractAmount(normalized);
            var countMatch = Regex.Match(normalized, @"على\s+(\d+)\s*(أقساط|اقساط|قسط)");
            int? count = countMatch.Success && int.TryParse(countMatch.Groups[1].Value, out var c) ? c : null;
            found.Add((installmentIndex, new AssistantMultiStep
            {
                Kind = "create_installment",
                Title = amount == null ? "عملية أقساط" : $"عملية {amount:0.##} جنيه" + (count != null ? $" على {count} أقساط" : ""),
                Amount = amount,
                InstallmentsCount = count
            }));
        }

        var flowIndex = IndexOfAny(normalized, "فلو", "شركتي", "حصّل فلوسي", "حصل فلوسي", "شغّل الشركة", "شغل الشركة");
        if (flowIndex >= 0)
        {
            found.Add((flowIndex, new AssistantMultiStep
            {
                Kind = "create_flow",
                Title = "تجهيز فلو الشركة"
            }));
        }

        var reminderIndex = IndexOfAny(normalized, "ابعت تذكير", "أرسل تذكير", "ارسل تذكير", "ذكّر", "ذكر العملاء");
        if (reminderIndex >= 0)
        {
            found.Add((reminderIndex, new AssistantMultiStep
            {
                Kind = "send_reminder",
                Title = "إرسال تذكيرات"
            }));
        }

        var deleteIndex = IndexOfAny(normalized, "احذف معاملة", "امسح معاملة", "احذف العملية", "امسح العملية");
        if (deleteIndex >= 0)
        {
            found.Add((deleteIndex, new AssistantMultiStep
            {
                Kind = "delete_transaction",
                Title = "حذف معاملة"
            }));
        }

        var overdueIndex = IndexOfAny(normalized, "مين متأخر", "المتأخرين", "الأقساط المتأخرة", "الاقساط المتاخرة");
        if (overdueIndex >= 0)
        {
            found.Add((overdueIndex, new AssistantMultiStep
            {
                Kind = "query_overdue",
                Title = "عرض المتأخرين"
            }));
        }

        var salesIndex = IndexOfAny(normalized, "مبيعات النهارده", "مبيعات اليوم", "بعت بكام النهارده");
        if (salesIndex >= 0)
        {
            found.Add((salesIndex, new AssistantMultiStep
            {
                Kind = "query_sales",
                Title = "مبيعات النهارده"
            }));
        }

        if (found.Count < 2) return null;

        // عميل + قسط في نفس الطلب: القسط لنفس العميل
        var contactStep = found.Select(f => f.Step).FirstOrDefault(s => s.Kind == "create_contact");
        if (contactStep != null)
        {
            foreach (var step in found.Select(f => f.Step).Where(s => s.Kind == "create_installment"))
                step.ContactName ??= contactStep.ContactName;
        }

        return new AssistantMultiPlan
        {
            Steps = found.OrderBy(f => f.Index).Select(f => f.Step).ToList(),
            CreatedAt = DateTime.UtcNow
        };
    }

    private static AssistantStepDto ToStepDto(AssistantMultiStep step) => new()
    {
        Title = step.Title,
        Status = step.Status,
        Result = step.Result
    };

    internal static string NormalizeDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= '٠' && chars[i] <= '٩') chars[i] = (char)('0' + (chars[i] - '٠'));
            if (chars[i] >= '۰' && chars[i] <= '۹') chars[i] = (char)('0' + (chars[i] - '۰'));
        }
        return new string(chars);
    }

    internal static string? ExtractPhone(string text)
    {
        var match = Regex.Match(text, @"\b01[0125]\d{8}\b");
        return match.Success ? match.Value : null;
    }

    internal static string? ExtractEmail(string text)
    {
        var match = Regex.Match(text, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}");
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    internal static decimal? ExtractAmount(string text)
    {
        var match = Regex.Match(text, @"(\d+(?:\.\d+)?)\s*(جنيه|ج\.|ج\b)");
        if (!match.Success) match = Regex.Match(text, @"بـ\s*(\d+(?:\.\d+)?)");
        if (!match.Success) return null;
        return decimal.TryParse(match.Groups[1].Value, NumberStyles.Any,
            CultureInfo.InvariantCulture, out var amount) && amount > 0 ? amount : null;
    }

    private static string CleanName(string raw)
    {
        var stopWords = new HashSet<string> { "موبايله", "رقمه", "و", "ثم", "على", "بـ", "ايميله", "إيميله" };
        var words = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .TakeWhile(w => !stopWords.Contains(w)).ToList();
        return string.Join(" ", words).Trim();
    }

    private static int IndexOfAny(string text, params string[] needles)
    {
        var best = -1;
        foreach (var needle in needles)
        {
            var index = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && (best < 0 || index < best)) best = index;
        }
        return best;
    }

    private static bool ContainsAny(string text, params string[] needles)
        => needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));
}
