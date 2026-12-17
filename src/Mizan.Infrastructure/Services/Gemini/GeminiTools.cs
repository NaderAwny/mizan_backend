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

        Fn("get_notifications",
            "الإشعارات مع إمكانية الفلترة بفترة أو تاريخ أو غير المقروءة فقط.",
            new
            {
                period = Str("الفترة", "today", "yesterday", "this_week", "last_week", "this_month", "last_month", "specific_date", "range"),
                date = Str("YYYY-MM-DD لو تاريخ محدد"),
                from = Str("YYYY-MM-DD بداية النطاق"),
                to = Str("YYYY-MM-DD نهاية النطاق"),
                unread_only = Bool("true لو عايز غير المقروءة بس")
            }),

        Fn("list_notifications",
            "الإشعارات (اختصار).",
            new { unread_only = Bool("true لو عايز غير المقروءة بس") }),

        Fn("get_transaction_details",
            "عرض تفاصيل عملية مالية معينة (بيع، شراء، تحصيل، أقساطها).",
            new
            {
                transaction_id = Str("معرف العملية إذا كان معروفاً"),
                contact_name = Str("اسم الطرف أو العميل في العملية"),
                date = Str("تاريخ العملية YYYY-MM-DD إن وجد"),
                amount = Num("مبلغ العملية إن وجد")
            }),

        Fn("search_transactions",
            "بحث في العمليات المالية بالطرف أو النوع أو الفترة أو المبلغ.",
            new
            {
                contact_name = Str("اسم الطرف أو العميل"),
                type = Str("نوع العملية", "Sale", "Purchase", "InstallmentCollection", "InstallmentPayment"),
                period = Str("الفترة", "today", "yesterday", "this_week", "last_week", "this_month", "last_month"),
                min_amount = Num("أقل مبلغ"),
                max_amount = Num("أقصى مبلغ")
            }),

        Fn("get_installments_of_transaction",
            "عرض جدول أقساط عملية معينة ومواعيدها وحالتها.",
            new
            {
                transaction_id = Str("معرف العملية إن وجد"),
                contact_name = Str("اسم العميل"),
                date = Str("تاريخ العملية YYYY-MM-DD")
            }),

        Fn("get_voice_recordings_summary",
            "ملخص الملاحظات والتسجيلات الصوتية: إجمالي المبيعات والمشتريات والصافي وعدد العمليات المسجلة بالصوت.",
            new
            {
                period = Str("الفترة", "today", "yesterday", "this_week", "last_week", "this_month", "last_month", "this_year")
            }),

        Fn("list_voice_recordings",
            "قائمة بالتسجيلات الصوتية المسجلة وتفاصيلها.",
            new
            {
                period = Str("الفترة إن وُجدت"),
                limit = Int("العدد الأقصى المطلوب (حتى 20)")
            }),

        Fn("get_voice_recording_details",
            "تفاصيل تسجيل صوتي معين.",
            new
            {
                id = Str("معرف التسجيل الصوتي إن وُجد"),
                ordinal = Int("ترتيب التسجيل في القائمة السابقة")
            }),

        // WRITE TOOLS
        Fn("create_contact",
            "إضافة طرف جديد (عميل أو مورد) عادي أو مميز (VIP) مع رقم الهاتف.",
            new
            {
                name = Str("اسم الطرف"),
                phone = Str("رقم الهاتف إن ذكر"),
                is_vip = Bool("true لو العميل مميز أو VIP")
            },
            ["name"]),

        Fn("set_contact_vip",
            "تحويل عميل إلى عميل مميز (VIP) أو إلغاء تمييزه.",
            new
            {
                contact_name = Str("اسم العميل"),
                is_vip = Bool("true لتحويله لمميز، false لإلغاء التمييز")
            },
            ["contact_name", "is_vip"]),

        Fn("update_contact_phone",
            "تحديث أو إضافة رقم هاتف لعميل.",
            new
            {
                contact_name = Str("اسم العميل"),
                phone = Str("رقم الهاتف الجديد")
            },
            ["contact_name", "phone"]),

        Fn("update_contact_name",
            "تعديل اسم طرف أو عميل مسجل.",
            new
            {
                contact_name = Str("الاسم الحالي للعميل"),
                new_name = Str("الاسم الجديد المطلوب")
            },
            ["contact_name", "new_name"]),

        Fn("create_transaction",
            "تسجيل عملية بيع أو شراء (كاش، آجل، تقسيط تلقائي، تقسيط يدوي). يتم عبر بطاقة تأكيد.",
            new
            {
                type = Str("نوع العملية", "Sale", "Purchase"),
                contact_name = Str("اسم العميل أو الطرف"),
                amount = Num("المبلغ الإجمالي بالجنيه"),
                payment_method = Str("طريقة الدفع: Cash للكاش، Deferred للآجل، Installments للتقسيط", "Cash", "Deferred", "Installments"),
                installment_mode = Str("نوع خطة التقسيط", "Automatic", "Custom"),
                installments_count = Int("عدد الأقساط (للتقسيط التلقائي، لا يقل عن 2)"),
                first_installment_date = Str("تاريخ أول قسط YYYY-MM-DD"),
                interval = Str("دورية القسط", "Monthly", "Weekly", "Yearly"),
                date = Str("تاريخ العملية إن ذكره المستخدم YYYY-MM-DD"),
                notes = Str("ملاحظات إضافية")
            },
            ["type"]),

        Fn("pay_installment",
            "سداد قسط لعميل (قسط متأخر، القادم، أو برقم القسط). يتطلب تأكيداً.",
            new
            {
                contact_name = Str("اسم العميل"),
                transaction_id = Str("معرف العملية إن وجد"),
                installment_number = Int("رقم القسط إن حدده"),
                amount = Num("المبلغ المدفوع إن ذكره")
            }),

        Fn("delete_transaction",
            "حذف عملية مالية. يتطلب تأكيداً صريحاً وقوياً لأنه يلغي الأقساط غير المدفوعة.",
            new
            {
                transaction_id = Str("معرف العملية إن وجد"),
                contact_name = Str("اسم الطرف في العملية"),
                date = Str("تاريخ العملية YYYY-MM-DD إن وجد"),
                amount = Num("مبلغ العملية إن وجد")
            }),

        Fn("perform_action",
            "أي حاجة بتغيّر بيانات أو متابعة لحاجة معلّقة.",
            new
            {
                intent = Str("نوع العملية",
                    "CreateTransaction", "RecordPayment", "MarkInstallmentPaid", "SendReminder", "CreateContact", "SetContactVip", "UpdateContactPhone", "UpdateContactName", "DeleteTransaction", "Unknown"),
                followUpType = Str("نوع المتابعة",
                    "None", "FillMissing", "ModifyPending", "SelectOption", "RepeatLastQuery", "ApplyToLastResults", "CancelPending"),
                transactionType = Str("نوع العملية المالية",
                    "Sale", "Purchase", "InstallmentCollection", "InstallmentPayment"),
                paymentMethod = Str("طريقة الدفع", "Cash", "BankTransfer", "Deferred"),
                contactName = Str("اسم العميل أو المورد كما قاله المستخدم"),
                amount = Num("المبلغ بالجنيه"),
                dueDate = Str("YYYY-MM-DD لو ذكر تاريخ"),
                notes = Str("ملاحظات"),
                selectedOptionIndex = Int("رقم الخيار المختار، يبدأ من 1"),
                phoneNumber = Str("رقم الهاتف إن وجد"),
                isVip = Bool("true لو عميل مميز"),
                newName = Str("الاسم الجديد للتعديل"),
                isInstallment = Bool("true لو العملية بالتقسيط"),
                installmentsCount = Int("عدد الأقساط"),
                firstInstallmentDate = Str("تاريخ أول قسط YYYY-MM-DD")
            },
            ["intent", "followUpType"])
    ];
}
