# WhatsApp Cloud API — إعداد وتفعيل (Sprint 4)

## القرار الحالي
الحل المجاني اليدوي هو الأساس: قائمة "تذكيرات النهاردة" وروابط `wa.me` من موبايل صاحب المحل.
الإرسال التلقائي الرسمي المدفوع مبني لكنه **مقفل افتراضياً** (`WhatsAppApi:Enabled=false`)،
ولا يرسل أي رسالة من غير إعدادات كاملة وموافقة صريحة (`WhatsAppOptIn`) لكل عميل.

## ما يحتاجه نادر عند التفعيل
1. حساب Meta Business ورقم هاتف بيزنس مخصص (مش رقم صاحب محل شخصي).
2. إنشاء تطبيق Meta وربط WhatsApp Cloud API، والحصول على:
   - `PhoneNumberId`
   - Access Token دائم (System User)
   - `AppSecret`
3. قالب Utility معتمد بالعربية (`ar_EG`) بثلاثة متغيرات جسم بالترتيب:
   `{{1}}` اسم العميل، `{{2}}` المبلغ، `{{3}}` تاريخ الاستحقاق.
   مثال: "أهلاً {{1}}، بنفكرك إن قسطك بقيمة {{2}} جنيه مستحق يوم {{3}}."
4. ضبط Webhook في Meta على:
   - URL: `https://<domain>/api/whatsapp/webhook`
   - Verify Token: نفس قيمة `WhatsAppApi__VerifyToken`
   - الاشتراك في حقل `messages` (يشمل الحالات والردود).
5. متغيرات بيئة على السيرفر (لا تُكتب في الكود أو appsettings أبداً):
   - `WhatsAppApi__AccessToken`
   - `WhatsAppApi__AppSecret`
   - `WhatsAppApi__VerifyToken`
6. إعدادات غير سرية في appsettings/البيئة:
   - `WhatsAppApi:Enabled=true`
   - `WhatsAppApi:PhoneNumberId`
   - `WhatsAppApi:TemplateName`
   - `WhatsAppApi:DailyMessageCapPerOwner` (سقف يومي لكل مالك، افتراضي 50)
7. إعادة تشغيل الخدمة بعد الإعداد، وتجربة على عميل واحد موافق صراحة قبل التعميم.
8. التأكد من رصيد/فوترة Meta: رسايل Utility لرقم مصري مدفوعة لكل رسالة مُسلَّمة،
   والسعر يتغير — راجع Rate Card الحالي قبل التسعير للعميل.

## قواعد الأمان المدمجة
- لا إرسال لعميل من غير `WhatsAppOptIn=true`.
- سقف رسايل يومي لكل مالك بتوقيت مصر.
- الرد على التذكير يوقف سلسلة التصعيد لهذا القسط.
- رد "دفعت" ينبّه صاحب المحل داخلياً فقط، ولا يسجّل دفعاً تلقائياً أبداً.
- رد "إيقاف/STOP" يلغي الموافقة ويوقف التذكيرات المنتظرة للعميل.
- التحقق من توقيع Webhook (`X-Hub-Signature-256`) عند ضبط `AppSecret`.
- التوكن لا يظهر في اللوجز؛ أخطاء المزود تُختصر في كود آمن.

## تقرير النتيجة والفوترة
- `GET /api/reports/results/monthly?year=2026&month=12`
- الرسم المقترح رقم فقط: `ResultsBilling:FeePercent` و`ResultsBilling:FeeCapMonthly`
  (صفر افتراضياً حتى يُقرر التسعير). لا يوجد تحصيل تلقائي.
- نسخة PDF من التقرير الشهري مؤجلة عمداً: `ReportPdfGenerator` الحالي مربوط بنموذج
  التقارير الدورية ومُعلَّم obsolete، وإضافة نموذج عربي جديد تحتاج مراجعة اتجاه/خطوط
  منفصلة بدل ترقيع سريع.
