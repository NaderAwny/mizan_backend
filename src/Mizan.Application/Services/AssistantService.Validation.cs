using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Contacts;
using Mizan.Application.Helpers;
using Mizan.Core.Entities;
using Mizan.Core.Enums;

namespace Mizan.Application.Services;

/// <summary>
/// تحقق حواري قبل أي تأكيد: عميل مش موجود → اقتراح إضافة + سؤال عن الرقم،
/// رقم مصري ناقص/غلط → سؤال عنه ومفيش متابعة من غير رقم صحيح،
/// نوع عملية/مبلغ/بيانات تقسيط ناقصة → سؤال محدد بدل افتراض قيم.
/// </summary>
public partial class AssistantService
{
    /// <summary>
    /// إعادة حساب الحقول الناقصة من حالة الـ PendingAction الحالية،
    /// وإرجاع سؤال عن أول نقص أو بطاقة التأكيد لو كله كامل.
    /// </summary>
    private AssistantResponse ContinuePendingAction(
        SessionState state,
        PendingAction pa,
        List<ContactLookupDto> contacts)
    {
        state.PendingAction = pa;
        pa.MissingFields = ComputeMissingFields(pa, contacts);

        if (pa.MissingFields.Count == 0)
            return BuildConfirmationCard(pa);

        pa.Status = PendingActionStatus.Collecting;
        pa.ExpiresAt = DateTime.UtcNow.AddMinutes(_options.PendingActionMinutes);
        var missing = pa.MissingFields[0];
        return new AssistantResponse
        {
            Type = "question",
            Message = QuestionForMissingField(pa, missing),
            Options = missing switch
            {
                "TransactionType" => new List<string> { "بيع", "شراء" },
                "PaymentMethod" => new List<string> { "كاش", "آجل", "تقسيط" },
                _ => null
            }
        };
    }

    private static List<string> ComputeMissingFields(PendingAction pa, List<ContactLookupDto> contacts)
    {
        var missing = new List<string>();
        var p = pa.Payload;

        // تطبيع الرقم لو صحيح؛ لو غلط يفضل زي ما هو عشان السؤال يوضّح المشكلة
        var normalizedPhone = EgyptianPhone.TryNormalize(p.PhoneNumber);
        if (normalizedPhone != null)
            p.PhoneNumber = normalizedPhone;

        switch (pa.Intent)
        {
            case AssistantIntent.CreateContact:
                if (string.IsNullOrWhiteSpace(p.ContactName))
                    missing.Add("ContactName");
                else if (!string.IsNullOrWhiteSpace(p.PhoneNumber) && normalizedPhone == null)
                    missing.Add("PhoneNumber");
                break;

            case AssistantIntent.UpdateContactPhone:
                if (string.IsNullOrWhiteSpace(p.ContactName))
                    missing.Add("ContactName");
                else if (normalizedPhone == null)
                    missing.Add("PhoneNumber");
                break;

            case AssistantIntent.UpdateContactName:
                if (string.IsNullOrWhiteSpace(p.ContactName))
                    missing.Add("ContactName");
                else if (string.IsNullOrWhiteSpace(p.NewName))
                    missing.Add("NewName");
                break;

            case AssistantIntent.SetContactVip:
                if (string.IsNullOrWhiteSpace(p.ContactName))
                    missing.Add("ContactName");
                break;

            case AssistantIntent.CreateTransaction:
                if (string.IsNullOrWhiteSpace(p.ContactName))
                    missing.Add("ContactName");
                if (pa.TransactionType == null)
                    missing.Add("TransactionType");
                if (!p.Amount.HasValue || p.Amount.Value <= 0)
                    missing.Add("Amount");
                if (p.IsInstallment == true)
                {
                    if (p.InstallmentPlanMode == InstallmentPlanMode.Custom)
                    {
                        if (p.CustomInstallments == null || p.CustomInstallments.Count < 2)
                            missing.Add("InstallmentsCount");
                    }
                    else
                    {
                        if (!p.InstallmentsCount.HasValue || p.InstallmentsCount.Value < 2)
                            missing.Add("InstallmentsCount");
                        else if (!p.FirstInstallmentDate.HasValue)
                            missing.Add("FirstInstallmentDate");
                    }
                }
                else if (pa.PaymentMethod == null)
                {
                    missing.Add("PaymentMethod");
                }
                if (p.NeedsNewContact && normalizedPhone == null)
                    missing.Add("PhoneNumber");
                break;

            case AssistantIntent.RecordPayment:
            case AssistantIntent.MarkInstallmentPaid:
                if (string.IsNullOrWhiteSpace(p.ContactName))
                    missing.Add("ContactName");
                if (!p.Amount.HasValue || p.Amount.Value <= 0)
                    missing.Add("Amount");
                if (p.NeedsNewContact && normalizedPhone == null)
                    missing.Add("PhoneNumber");
                break;

            case AssistantIntent.SendReminder:
                if (string.IsNullOrWhiteSpace(p.ContactName) &&
                    (p.TargetContactIds == null || p.TargetContactIds.Count == 0))
                {
                    missing.Add("ContactName");
                }
                else if (p.TargetContactIds == null || p.TargetContactIds.Count == 0)
                {
                    // متابعة/تذكير لعميل واحد ما تكملش من غير رقم مصري صحيح
                    var knownPhone = normalizedPhone ??
                        EgyptianPhone.TryNormalize(
                            contacts.FirstOrDefault(c => c.Id == p.ContactId)?.PhoneNumber);
                    if (knownPhone == null)
                        missing.Add("PhoneNumber");
                    else
                        p.PhoneNumber = knownPhone;
                }
                break;
        }

        return missing;
    }

    private static string QuestionForMissingField(PendingAction pa, string missing)
    {
        var name = pa.Payload.ContactName;
        return missing switch
        {
            "ContactName" => pa.Intent switch
            {
                AssistantIntent.CreateContact => "اسم العميل الجديد إيه؟",
                AssistantIntent.SendReminder => "مين العميل اللي تحب تفكره بالقسط؟",
                AssistantIntent.RecordPayment or AssistantIntent.MarkInstallmentPaid => "سداد لمين من العملاء؟",
                _ => "مين العميل أو الطرف؟"
            },
            "TransactionType" => "دي عملية بيع ولا شراء؟",
            "Amount" => pa.Intent is AssistantIntent.RecordPayment or AssistantIntent.MarkInstallmentPaid
                ? "كام المبلغ المدفوع؟"
                : "كام المبلغ؟",
            "PaymentMethod" => "الدفع كاش ولا آجل ولا تقسيط؟",
            "InstallmentsCount" => "التقسيط على كام قسط؟ (لازم قسطين على الأقل)",
            "FirstInstallmentDate" => "أول قسط يستحق إمتى؟ (مثال: 2027-01-15)",
            "NewName" => "الاسم الجديد إيه؟",
            "PhoneNumber" => PhoneQuestion(pa, name),
            _ => $"يرجى تحديد {missing}."
        };
    }

    private static string PhoneQuestion(PendingAction pa, string? name)
    {
        var hasBadPhone = !string.IsNullOrWhiteSpace(pa.Payload.PhoneNumber) &&
                          EgyptianPhone.TryNormalize(pa.Payload.PhoneNumber) == null;

        if (pa.Payload.NeedsNewContact)
        {
            return hasBadPhone
                ? $"الرقم ده مش رقم موبايل مصري صحيح. «{name}» مش موجود عندك — أضيفه؟ ابعتلي رقمه الصح (11 رقم بيبدأ بـ 010 أو 011 أو 012 أو 015)."
                : $"«{name}» مش موجود عندك. أضيفه؟ ابعتلي رقم موبايله (11 رقم بيبدأ بـ 010 أو 011 أو 012 أو 015) وأكمل على طول.";
        }

        return hasBadPhone
            ? "الرقم ده مش رقم موبايل مصري صحيح. ابعتلي الرقم الصح (11 رقم بيبدأ بـ 010 أو 011 أو 012 أو 015)."
            : $"محتاج رقم موبايل «{name}» الصح عشان أكمل المتابعة (11 رقم بيبدأ بـ 010 أو 011 أو 012 أو 015).";
    }

    /// <summary>
    /// استخراج حتمي من نص الرد نفسه (رقم موبايل / بيع-شراء / كاش-آجل-تقسيط / عدد أقساط)
    /// عشان إجابة صاحب المحل القصيرة تكمل حتى لو Gemini ما رجّعهاش منظمة.
    /// بيشتغل بس لما فيه PendingAction بيجمع بيانات ناقصة.
    /// </summary>
    private static void EnrichParsedFromText(ParsedCommand parsed, string text, SessionState state)
    {
        var pa = state.PendingAction;
        if (pa == null || pa.Status != PendingActionStatus.Collecting)
            return;

        var normalized = ArabicTextNormalizer.Normalize(EgyptianPhone.ToLatinDigits(text));

        if (pa.MissingFields.Contains("PhoneNumber") && string.IsNullOrWhiteSpace(parsed.PhoneNumber))
        {
            parsed.PhoneNumber = EgyptianPhone.ExtractFromText(text) ?? text.Trim();
            if (parsed.FollowUpType == FollowUpType.None || parsed.Intent == AssistantIntent.Unknown)
                parsed.FollowUpType = FollowUpType.FillMissing;
        }

        if (pa.MissingFields.Contains("TransactionType") && parsed.TransactionType == null)
        {
            if (normalized.Contains("بيع") || normalized.Contains("بعت") || normalized == "sale")
                parsed.TransactionType = TransactionType.Sale;
            else if (normalized.Contains("شراء") || normalized.Contains("اشتريت") || normalized == "purchase")
                parsed.TransactionType = TransactionType.Purchase;

            if (parsed.TransactionType != null &&
                (parsed.FollowUpType == FollowUpType.None || parsed.Intent == AssistantIntent.Unknown))
                parsed.FollowUpType = FollowUpType.FillMissing;
        }

        if (pa.MissingFields.Contains("PaymentMethod") && parsed.PaymentMethod == null && parsed.IsInstallment != true)
        {
            if (normalized.Contains("تقسيط") || normalized.Contains("اقساط") || normalized.Contains("أقساط"))
                parsed.IsInstallment = true;
            else if (normalized.Contains("كاش") || normalized.Contains("نقدي"))
                parsed.PaymentMethod = PaymentMethod.Cash;
            else if (normalized.Contains("اجل") || normalized.Contains("آجل") || normalized.Contains("علي الحساب") || normalized.Contains("شكك"))
                parsed.PaymentMethod = PaymentMethod.Deferred;

            if ((parsed.PaymentMethod != null || parsed.IsInstallment == true) &&
                (parsed.FollowUpType == FollowUpType.None || parsed.Intent == AssistantIntent.Unknown))
                parsed.FollowUpType = FollowUpType.FillMissing;
        }

        if (pa.MissingFields.Contains("InstallmentsCount") && parsed.InstallmentsCount == null)
        {
            var digits = new string(normalized.Where(char.IsDigit).ToArray());
            if (int.TryParse(digits, out var count) && count >= 2 && count <= 500)
            {
                parsed.InstallmentsCount = count;
                if (parsed.FollowUpType == FollowUpType.None || parsed.Intent == AssistantIntent.Unknown)
                    parsed.FollowUpType = FollowUpType.FillMissing;
            }
        }

        if (pa.MissingFields.Contains("FirstInstallmentDate") && parsed.FirstInstallmentDate == null &&
            parsed.DueDate.HasValue)
        {
            parsed.FirstInstallmentDate = parsed.DueDate;
        }
    }

    /// <summary>
    /// قبل تنفيذ خطوة مالية/متابعة: لو العميل جديد (NeedsNewContact) بنضيفه الأول
    /// بالرقم الصحيح اللي صاحب المحل أكّده، ولو التذكير لعميل موجود برقم جديد بنحدّث رقمه.
    /// </summary>
    private async Task EnsureContactForExecutionAsync(
        Guid userId,
        PendingAction pa,
        CancellationToken cancellationToken)
    {
        var p = pa.Payload;
        var phone = EgyptianPhone.TryNormalize(p.PhoneNumber);

        if (p.NeedsNewContact && !p.ContactId.HasValue && !string.IsNullOrWhiteSpace(p.ContactName))
        {
            if (phone == null)
                throw new Core.Exceptions.BadRequestException("محتاج رقم موبايل مصري صحيح للعميل الجديد قبل ما أكمل.");

            if (_contactService != null)
            {
                var created = await _contactService.CreateAsync(
                    userId,
                    new CreateContactRequest { Name = p.ContactName, PhoneNumber = phone },
                    cancellationToken);
                p.ContactId = created.Id;
                p.ContactName = created.Name;
            }
            else
            {
                var contact = Contact.Create(userId, p.ContactName, phone, null);
                await _unitOfWork.Contacts.AddAsync(contact, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                p.ContactId = contact.Id;
                p.ContactName = contact.Name;
            }

            p.PhoneNumber = phone;
            p.NeedsNewContact = false;
            return;
        }

        if (pa.Intent == AssistantIntent.SendReminder &&
            p.ContactId.HasValue && phone != null && _contactService != null)
        {
            var current = await _contactService.GetByIdAsync(userId, p.ContactId.Value, cancellationToken);
            if (EgyptianPhone.TryNormalize(current.PhoneNumber) != phone)
            {
                await _contactService.UpdateAsync(
                    userId,
                    p.ContactId.Value,
                    new UpdateContactRequest { Name = current.Name, PhoneNumber = phone },
                    cancellationToken);
            }
        }
    }
}
