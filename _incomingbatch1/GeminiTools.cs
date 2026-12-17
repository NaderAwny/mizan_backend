namespace Mizan.Infrastructure.Services.Gemini;

/// <summary>تعريف الأدوات اللي Gemini يقدر يستدعيها (Function Calling).</summary>
internal static class GeminiTools
{
    private static object Str(string description, params string[] enumValues) =>
        enumValues.Length > 0
            ? new { type = "STRING", description, @enum = enumValues }
            : new { type = "STRING", description };

    private static object Num(string description) => new { type = "NUMBER", description };
    private static object Int(string description) => new { type = "INTEGER", description };
    private static object Bool(string description) => new { type = "BOOLEAN", description };

    // Gemini بيرفض parameters لو properties فاضية، فبنحذفها للأدوات بدون معطيات
    private static object Fn(string name, string description, object? properties = null, string[]? required = null)
    {
        var d = new Dictionary<string, object> { ["name"] = name, ["description"] = description };
        if (properties != null)
        {
            var p = new Dictionary<string, object> { ["type"] = "OBJECT", ["properties"] = properties };
            if (required is { Length: > 0 }) p["required"] = required;
            d["parameters"] = p;
        }
        return d;
    }

    public static readonly object[] Declarations =
    [
        Fn("get_statistics",
            "مبيعات و/أو مشتريات لفترة. السيرفر هو اللي بيحسب التواريخ.",
            new
            {
                metric = Str("المقياس المطلوب", "sales", "purchases", "both"),
                period = Str("الفترة. استخدم today لو المستخدم ما حددش",
                    "today", "yesterday", "this_week", "last_week", "this_month", "last_month", "specific_date", "specific_month"),
                date = Str("YYYY-MM-DD، بس لو period=specific_date"),
                year = Int("السنة، بس لو period=specific_month"),
                month = Int("الشهر 1-12، بس لو period=specific_month"),
                show_transactions = Bool("true لو المستخدم عايز تفاصيل العمليات مش الإجمالي بس")
            },
            ["metric"]),

        Fn("get_debts_overview",
            "إجمالي الديون المستحقة وحالة الأقساط بشكل عام (متأخر، مستحق النهارده، قادم)."),

        Fn("list_installments",
            "قائمة الأقساط حسب الحالة.",
            new { status = Str("حالة الأقساط", "overdue", "due_today", "upcoming", "paid") },
            ["status"]),

        Fn("get_contact_info",
            "حساب عميل أو مورد: كام عليه، وآخر عملياته.",
            new { contact_name = Str("اسم العميل كما قاله المستخدم") },
            ["contact_name"]),

        Fn("list_vip_contacts", "قائمة العملاء المميزين."),

        Fn("search_contacts",
            "بحث عن عملاء بالاسم.",
            new { query = Str("جزء من الاسم") },
            ["query"]),

        Fn("list_notifications",
            "الإشعارات.",
            new { unread_only = Bool("true لو عايز غير المقروءة بس") }),

        Fn("perform_action",
            "أي حاجة بتغيّر بيانات (بيع، شراء، سداد، تذكير) أو متابعة لحاجة معلّقة. التنفيذ دايماً بيعدي على تأكيد المستخدم.",
            new
            {
                intent = Str("نوع العملية",
                    "CreateTransaction", "RecordPayment", "MarkInstallmentPaid", "SendReminder", "Unknown"),
                followUpType = Str("نوع المتابعة",
                    "None", "FillMissing", "ModifyPending", "SelectOption", "RepeatLastQuery", "ApplyToLastResults", "CancelPending"),
                transactionType = Str("نوع العملية المالية",
                    "Sale", "Purchase", "InstallmentCollection", "InstallmentPayment"),
                paymentMethod = Str("طريقة الدفع", "Cash", "BankTransfer", "Deferred"),
                contactName = Str("اسم العميل أو المورد كما قاله المستخدم"),
                amount = Num("المبلغ بالجنيه"),
                dueDate = Str("YYYY-MM-DD لو ذكر تاريخ"),
                notes = Str("ملاحظات"),
                selectedOptionIndex = Int("رقم الخيار المختار، يبدأ من 1")
            },
            ["intent", "followUpType"])
    ];
}
