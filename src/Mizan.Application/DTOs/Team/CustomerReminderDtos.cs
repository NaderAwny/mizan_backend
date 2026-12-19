namespace Mizan.Application.DTOs.Team;

/// <summary>
/// عقود قناة تذكير عملاء التحصيل (تيليجرام + إيميل).
/// الحقيقة التقنية: بوت تيليجرام ما يقدرش يبعت برقم التليفون لوحده — العميل
/// لازم يفتح لينك/QR البوت ويدوس Start مرة واحدة عشان يتربط chat_id بموافقته.
/// واتساب الرسمي/SMS/المكالمات مش متاحة دلوقتي (بعد أول دخل).
/// </summary>
public class CustomerTelegramLinkResponse
{
    public Guid ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;

    /// <summary>رقم العميل المطبع (01xxxxxxxxx) — شرط أساسي قبل أي ربط/إرسال.</summary>
    public string PhoneNumber { get; set; } = string.Empty;

    /// <summary>https://t.me/&lt;bot&gt;?start=&lt;token&gt; — يتبعت للعميل أو يتعرض له.</summary>
    public string DeepLink { get; set; } = string.Empty;

    /// <summary>نفس الـ deep link — الموبايل يرسمه QR زي ما هو.</summary>
    public string QrPayload { get; set; } = string.Empty;

    /// <summary>التوكن الخام (موجود أصلاً جوه اللينك) — بيُستخدم مرة واحدة وبيتحفظ hash بس.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>بديل يدوي لو اللينك مش شغال: العميل يبعت ده للبوت بنفسه.</summary>
    public string StartCommand { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }
    public string Instructions { get; set; } = string.Empty;
}

public class CustomerChannelStatusResponse
{
    public Guid ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;

    /// <summary>رقم العميل زي ما هو مسجل، أو null لو مش حاطط رقم.</summary>
    public string? PhoneNumber { get; set; }
    public bool HasValidPhone { get; set; }

    public string? Email { get; set; }
    public bool HasValidEmail { get; set; }

    /// <summary>تيليجرام مفعّل على السيرفر (Enabled + توكن من البيئة).</summary>
    public bool TelegramEnabled { get; set; }

    /// <summary>العميل داس Start قبل كده واتربط chat_id بيه (حتى لو الموافقة اتلغت بعدها).</summary>
    public bool IsTelegramLinked { get; set; }
    public string? TelegramUsername { get; set; }
    public DateTime? LinkedAt { get; set; }

    /// <summary>موافقة صريحة فعالة على تذكيرات تيليجرام.</summary>
    public bool ConsentActive { get; set; }
    public DateTime? ConsentGrantedAt { get; set; }
    public DateTime? ConsentRevokedAt { get; set; }

    /// <summary>العميل في قائمة منع التواصل بتاعة صاحب المحل.</summary>
    public bool DoNotContact { get; set; }

    public bool CanSendTelegram { get; set; }
    public bool CanSendEmail { get; set; }

    /// <summary>أكواد كل أسباب المنع الحالية لكل قناة (ممكن تبقى موجودة حتى لو قناة تانية جاهزة).</summary>
    public List<string> BlockReasons { get; set; } = new();
}

public class ReminderDispatchRequest
{
    /// <summary>قسط بعينه، أو null = أقدم قسط مفتوح للعميل.</summary>
    public Guid? InstallmentId { get; set; }

    /// <summary>auto (تيليجرام وبعده إيميل) | telegram | email. الافتراضي auto.</summary>
    public string? Channel { get; set; }
}

public class SendReminderRequest : ReminderDispatchRequest
{
    /// <summary>
    /// تأكيد صاحب المحل الصريح. مطلوب في وضع المساعد، وفي الطيار الآلي
    /// للمرحلة المتصعدة (تأخير أكتر من 30 يوم) أو إعادة الإرسال في نفس اليوم.
    /// </summary>
    public bool Confirmed { get; set; }
}

public class ReminderCheckDto
{
    /// <summary>valid_phone | telegram_linked | telegram_consent | telegram_enabled |
    /// email_available | do_not_contact | open_installment | not_reminded_today</summary>
    public string Key { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class ReminderAttemptDto
{
    /// <summary>telegram | email | none</summary>
    public string Channel { get; set; } = "none";

    /// <summary>sent | failed | blocked</summary>
    public string Status { get; set; } = "blocked";

    /// <summary>كود سبب المنع/الفشل أو null لو اتبعت.</summary>
    public string? BlockReason { get; set; }
    public string Message { get; set; } = string.Empty;
    public Guid? LogId { get; set; }
}

/// <summary>رد المعاينة والإرسال بنفس الشكل عشان الموبايل يعرضهم بنفس الكارت.</summary>
public class ReminderDispatchResponse
{
    public Guid ContactId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public Guid? InstallmentId { get; set; }
    public decimal? Amount { get; set; }

    /// <summary>تاريخ الاستحقاق بتوقيت مصر YYYY-MM-DD، أو null لو مفيش قسط مفتوح.</summary>
    public string? DueDate { get; set; }
    public int? DaysOverdue { get; set; }

    /// <summary>gentle | firm | escalated | upcoming (لسه ما استحقش)</summary>
    public string? Stage { get; set; }

    /// <summary>assistant | autopilot</summary>
    public string Mode { get; set; } = "assistant";

    /// <summary>
    /// معاينة: ready | needs_confirmation | blocked.
    /// إرسال: sent | needs_confirmation | blocked | failed.
    /// </summary>
    public string Status { get; set; } = "blocked";

    /// <summary>القناة اللي اتبعت عليها فعلاً (أو المفضلة في المعاينة): telegram | email | none.</summary>
    public string Channel { get; set; } = "none";

    public bool RequiresConfirmation { get; set; }

    /// <summary>نص رسالة تيليجرام بالظبط؛ الإيميل بيتبعت بقالب ميزان بنفس المبلغ والتاريخ.</summary>
    public string? MessageText { get; set; }

    public List<ReminderCheckDto> Checks { get; set; } = new();

    /// <summary>محاولات الإرسال الفعلية (فاضية في المعاينة) — كل واحدة ليها صف في سجل الإرسال.</summary>
    public List<ReminderAttemptDto> Attempts { get; set; } = new();

    public string Summary { get; set; } = string.Empty;
}

public class CollectionReminderLogDto
{
    public Guid Id { get; set; }
    public Guid ContactId { get; set; }
    public Guid? InstallmentId { get; set; }

    /// <summary>none | telegram | email</summary>
    public string Channel { get; set; } = "none";

    /// <summary>sent | failed | blocked</summary>
    public string Status { get; set; } = "blocked";
    public string? BlockReason { get; set; }
    public string? MessageText { get; set; }
    public decimal? Amount { get; set; }
    public string? DueDate { get; set; }
    public string Mode { get; set; } = "assistant";
    public bool ConfirmedByOwner { get; set; }
    public DateTime CreatedAt { get; set; }
}
