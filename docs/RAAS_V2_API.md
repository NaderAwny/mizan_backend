# ميزان RaaS v2 — عقود API للموبايل (باك إند)

كل الردود بنفس غلاف المشروع: `{ success, message, data }` ما عدا الصوت (WAV خام)
وأخطاء التحقق `{ success: false, message }` أو `{ statusCode, message }` من الـ middleware.
كل الـ endpoints دي محتاجة JWT (`Authorization: Bearer ...`) ما عدا webhook تيليجرام.

## 1) عقل المدير متعدد المهام — `POST /api/assistant/command`

نفس العقد الحالي بالظبط، وبيزيد عليه حقل اختياري في `data`:

```jsonc
"steps": [   // بيظهر بس لما الطلب فيه أكتر من مهمة، وبيتحذف لو مهمة واحدة
  { "title": "تسجيل بيع لأحمد محمود بـ 2,000 جنيه", "agent": "accountant", "status": "done" },
  { "title": "تسجيل سداد من محمد علي بـ 500 جنيه", "agent": "collections", "status": "awaiting_confirmation" }
]
```

- `agent`: `manager | collections | sales | support | accountant`
- `status`: `pending | collecting | awaiting_confirmation | done | cancelled | failed`
- كل خطوة كتابة/مالية بتقف عند `pendingAction` الحالي؛ الموبايل يأكد بنفس
  `POST /api/assistant/sessions/{sessionId}/actions/{actionId}/confirm`، والرد بييجي
  إما ببطاقة تأكيد الخطوة اللي بعدها (مع `steps` محدثة) أو نجاح نهائي بكل الخطوات `done`.
- الإلغاء بنفس endpoint الـ cancel وبيوقف السلسلة كلها ويرجع `steps` بحالة `cancelled`.
- تحقق حواري قبل أي تأكيد: عميل مش موجود → سؤال «أضيفه؟ ابعتلي رقم موبايله»؛
  رقم مصري غلط/ناقص (لازم `01[0125]` + 8 أرقام، وبيقبل `+20`) → سؤال عن الرقم الصح
  ومفيش متابعة/تذكير من غيره؛ نوع عملية ناقص → «بيع ولا شراء؟» مع `options: ["بيع","شراء"]`؛
  طريقة دفع ناقصة → `options: ["كاش","آجل","تقسيط"]`؛ مبلغ/عدد أقساط/تاريخ أول قسط ناقص → سؤال محدد.
  الردود القصيرة («بيع»، الرقم لوحده، «تقسيط») بتتكمل من النص نفسه.
- حقول التقسيط بتوصل للتنفيذ فعلاً وبتظهر في `pendingAction`
  (`isInstallment`, `installmentsCount`, `paymentMethod: "Installments"`, `phoneNumber`).

## 2) الدفتر اللي بيتصوّر — `POST /api/ledger/scan`

`multipart/form-data`، الحقل `file`، حد 8MB، JPEG/PNG/WebP بس (بيتحقق من توقيع الملف نفسه).

```jsonc
{ "success": true, "message": "قرينا 3 سطر من الدفتر...",
  "data": { "lines": [
    { "customerName": "أحمد محمود", "phoneNumber": "01012345678",
      "operationType": "sale", "amount": 2500,
      "installmentsCount": 5, "installmentAmount": 500, "dueDate": "2026-12-01",
      "isOverdue": true, "confidence": 0.92, "note": null }
  ] } }
```

`operationType` لكل سطر: `"sale"` (بيع بالأجل — العميل مديون للمحل) أو
`"purchase"` (شراء بالأجل — المحل مديون للشخص) من قراءة Gemini، و`null` لو
اتجاه الدين مش واضح من الصفحة. التنضيف صارم (قائمة بيضاء: sale/purchase أو
بيع/شراء بالظبط، بتتطبع لحروف صغيرة) — أي قيمة تانية بترجع `null` فشاشة
المراجعة تطلب النوع من صاحب المحل بدل التخمين، ولما النوع معروف الشاشة
بتعبّيه جاهز من غير اختيار يدوي كل مرة.
أي قيمة مش مقروءة بوضوح بترجع `null` (مفيش أرقام مخترعة)، و`isOverdue` محسوب
في السيرفر بتوقيت مصر. الخدمة مفيهاش UnitOfWork أصلاً — **مفيش أي تسجيل**؛
الموبايل يعرض السطور للمراجعة/التعديل وبعدين يسجل بالتأكيد المعتاد.

## 3) صوت السيرفر — `POST /api/assistant/speak`

`{ "text": "..." }` حد 500 حرف → رد `audio/wav` خام (Gemini TTS
`gemini-3.8-flash-lite-tts` قابل للإعداد بـ `Gemini__TtsModel`، نفس المفتاح على السيرفر).
سقف يومي لكل مستخدم بتوقيت مصر (`Speech:DailyLimitPerUser`، افتراضي 100؛
الكاش مش بيتحسب) ورد 429 برسالة عربية عند تجاوزه، وكاش للنصوص المتكررة.

**التدفق من الموبايل (مرحلة دلوقتي):** قسّم رد المساعد لجمل وابعت كل جملة
لـ `/speak` بالترتيب وشغّلها ورا بعض — أول جملة بتبدأ بسرعة والباقي بيتحضر أثناء التشغيل.
فيه أساس بروكسي Gemini Live اختياري مقفل افتراضياً: `GET /api/assistant/live`
(WebSocket + JWT) بيرجع 501 طول ما `Speech:LiveProxyEnabled=false` أو
`Speech:LiveModel` فاضي. لو اتفتح، الموبايل يبعت setup JSON للموديل المسموح بس
والسيرفر بيمرر الإطارات لـ Gemini بمفتاحه — المفتاح مش بيروح للموبايل أبداً.
ليه مقفل؟ الـ Live بيستهلك حصص وبيفتح سطح تكلفة/إساءة أوسع، والمتدفق جملة-جملة
بيغطي تجربة «بيتكلم وهو بيشتغل» من غير مخاطرة؛ الفتح قرار تشغيلي بعد قياس التكلفة.

## 4) فريق الوكلاء

- `GET /api/team/overview` →
  `{ mode, agents[5]{key,name,description,status,statusText,lastActivityAt,lastActivityText},
     morningReport{date,dueTodayAmount,dueTodayCount,overdueAmount,overdueCount,
                   topContactName,topContactAmount,topContactDaysOverdue,summary},
     weeklyProof{fromDate,toDate,collectedAmount,collectionsCount,installmentsPaidAmount,
                 installmentsPaidCount,promisesMade,promisesKept,summary},
     settings{mode,maxPostponeDays,maxDiscountPercent,doNotContact[],updatedAt} }`
  كل الأرقام من بيانات حقيقية (أقساط/تحصيلات/وعود مسجلة) — مفيش أرقام مخترعة.
- `GET|PUT /api/team/settings` — `mode: assistant|autopilot` (الافتراضي `assistant`)،
  `maxPostponeDays`، `maxDiscountPercent`، `doNotContact` (أرقام بتتطبع لصيغة مصرية أو أسماء).
- `GET /api/team/collections` → `{ items[{contactId,contactName,phoneNumber,hasValidPhone,
  doNotContact,totalOverdueAmount,overdueInstallmentsCount,maxDaysOverdue,oldestInstallmentId,
  stage: gentle|firm|escalated,stageText,suggestedMessage}], totalOverdueAmount, promises[] }`
  الرسائل جاهزة للنسخ/الإرسال اليدوي، والإرسال الفعلي للعميل من قناة
  التذكير في قسم 7 (تيليجرام بربط وموافقة العميل، أو إيميل).
- `POST /api/team/collections/promises` `{contactId?,contactName,phoneNumber?,installmentId?,
  amount,promisedDate:"YYYY-MM-DD",note?}` و
  `PUT /api/team/collections/promises/{id}/status` `{status: pending|kept|broken|cancelled}`.

## 5) تيليجرام (مقفل افتراضياً)

- `POST /api/telegram/link-code` (JWT) → `{ code, expiresAt, instructions }`
- `POST /api/telegram/approvals` (JWT) `{ summary, payloadJson? }` →
  `{ id, summary, status, sentToTelegram, createdAt }`
- `POST /api/telegram/webhook` (من غير JWT؛ سر اختياري في header
  `X-Telegram-Bot-Api-Secret-Token`) — أوامر `/start <code>` (صاحب المحل)
  و`/start c_<token>` (ربط عميل، قسم 7) و`STOP` (إلغاء موافقة العميل)
  و`/today` و`/report` وموافقة/رفض inline بتتسجل في `agent_approvals`.
- الإعداد الكامل في `docs/TELEGRAM_SETUP.md`. التوكن من البيئة بس.

## 6) Migrations والصحة

Migration إضافية `20261219180000_AddRaasV2TeamTelegram` (5 جداول جديدة)
و`20261219210000_AddCustomerTelegramReminders` (3 جداول: `contact_telegram_links`
و`contact_telegram_link_tokens` و`collection_reminder_logs`) — من غير تعديل
أي جدول موجود. بره `Testing`: لو فيه migrations معلقة و`RUN_MIGRATIONS` مش
مفعّلة، الإقلاع **بيفشل بصوت عالي** ويلوج أسماءها بدل ما يشتغل بـ schema قديمة.
`GET /health` بيرجع Unhealthy لو فيه migrations معلقة.

## 7) تذكير عملاء التحصيل — تيليجرام + إيميل

**حقيقة تقنية لازم الموبايل يعرضها زي ما هي:** بوت تيليجرام ما يقدرش يبعت
برقم التليفون لوحده. العميل لازم يفتح لينك/QR البوت ويدوس **Start مرة
واحدة**، وساعتها بس بيتربط `chat_id` بيه وبتتسجل موافقته الصريحة وتاريخها.
`STOP` من العميل يلغي الموافقة فوراً. **واتساب الرسمي/SMS/المكالمات مش
متاحة دلوقتي — بعد أول دخل** (محتاجة حسابات مدفوعة واعتمادات قوالب).

تحقق صارم قبل أي إرسال: رقم مصري صحيح على العميل شرط لكل القنوات
(**اللي مش حاطط رقم ما يتبعتلوش أبداً**)، ولتيليجرام ربط + موافقة فعالة +
تيليجرام مفعّل. الإيميل قناة موازية لو موجود وصحيح الشكل (fallback في
`auto`). إلغاء الموافقة الصريح (STOP/صاحب المحل) بيوقف **كل** القنوات لحد
ربط جديد، وقائمة منع التواصل فوق الكل. وضع المساعد: تأكيد صاحب المحل
قبل الإرسال. الطيار الآلي ضمن حدوده: ما يبعتش لوحده لتأخير أكتر من 30
يوم (تصعيد) ولا مرتين في نفس اليوم — دول محتاجين تأكيد برضه.

كل الـ endpoints دي JWT، والغلاف `{ success, message, data }`:

### توليد لينك ربط لعميل

`POST /api/team/collections/contacts/{contactId}/telegram-link` (من غير body)

```jsonc
{ "contactId": "...", "contactName": "أحمد محمود", "phoneNumber": "01012345678",
  "deepLink": "https://t.me/<BotUsername>?start=c_<token>",
  "qrPayload": "https://t.me/<BotUsername>?start=c_<token>",  // ارسمه QR زي ما هو
  "token": "c_<token>", "startCommand": "/start c_<token>",
  "expiresAt": "2026-12-26T...Z", "instructions": "..." }
```

- التوكن بيتحفظ hash بس، صالح 7 أيام افتراضياً (`Telegram:CustomerLinkTokenDays`)،
  بيُستخدم مرة واحدة، وتوليد لينك جديد بيلغي القديم.
- بيرفض (400 عربي) لو: تيليجرام مش مفعّل، `Telegram__BotUsername` مش مضبوط،
  أو العميل من غير رقم/رقمه مش مصري صحيح. عميل مش بتاعك = 404.

### حالة ربط العميل وإلغاؤه

- `GET .../contacts/{contactId}/telegram-link` →
  `{ contactId, contactName, phoneNumber, hasValidPhone, email, hasValidEmail,
     telegramEnabled, isTelegramLinked, telegramUsername, linkedAt,
     consentActive, consentGrantedAt, consentRevokedAt, doNotContact,
     canSendTelegram, canSendEmail, blockReasons[] }`
  (مفيش `chatId` في الرد — صاحب المحل مش محتاجه).
- `DELETE .../contacts/{contactId}/telegram-link` → نفس شكل الحالة بعد
  إلغاء الربط/الموافقة (idempotent: لو مفيش ربط بيرجع الحالة زي ما هي).

### معاينة وإرسال تذكير

`POST .../contacts/{contactId}/reminder/preview` و`POST .../reminder/send`

```jsonc
// الطلب (كله اختياري)
{ "installmentId": null,        // null = أقدم قسط مفتوح للعميل
  "channel": "auto",            // auto (تيليجرام وبعده إيميل) | telegram | email
  "confirmed": true }           // للإرسال بس: تأكيد صاحب المحل
```

```jsonc
// الرد (نفس الشكل للمعاينة والإرسال)
{ "contactId": "...", "contactName": "أحمد محمود", "installmentId": "...",
  "amount": 500, "dueDate": "2026-12-14", "daysOverdue": 5,
  "stage": "gentle",            // upcoming | gentle (1-7) | firm (8-30) | escalated (31+)
  "mode": "assistant",          // assistant | autopilot
  "status": "needs_confirmation",
  // معاينة: ready | needs_confirmation | blocked
  // إرسال:  sent | needs_confirmation | blocked | failed
  "channel": "telegram",        // telegram | email | none
  "requiresConfirmation": true,
  "messageText": "أهلاً أحمد محمود 👋\n...",  // نص تيليجرام بالظبط؛ الإيميل بقالب ميزان بنفس المبلغ والتاريخ
  "checks": [ { "key": "valid_phone", "ok": true, "message": "..." }, ... ],
  // keys: valid_phone, telegram_linked, telegram_consent, telegram_enabled,
  //       email_available, do_not_contact, open_installment, not_reminded_today
  "attempts": [                 // فاضية في المعاينة؛ كل محاولة ليها صف في سجل الإرسال
    { "channel": "telegram", "status": "blocked",
      "blockReason": "confirmation_required", "message": "...", "logId": "..." } ],
  "summary": "..." }
```

- المعاينة ما بتبعتش وما بتسجلش. الإرسال بيسجل كل محاولة
  (قناة/حالة/سبب منع) حتى لو اتمنع.
- أكواد `blockReason`: `missing_phone`، `invalid_phone`،
  `telegram_disabled`، `telegram_not_linked`، `telegram_consent_missing`،
  `consent_revoked`، `email_missing`، `email_invalid`، `do_not_contact`،
  `contact_inactive`، `no_open_installment`، `installment_not_open`،
  `confirmation_required`، `send_failed`.
- في `auto`: لو تيليجرام مش جاهز بيروح للإيميل، ولو إرسال تيليجرام فشل
  فعلاً بيحاول إيميل بعده. قناة صريحة (`telegram`/`email`) مفيهاش fallback.
- قسط مش بتاع العميل = 400، قسط/عميل مش موجود أو مش بتاعك = 404.

### سجل الإرسال

`GET .../contacts/{contactId}/reminder/logs?take=20` →
`[{ id, contactId, installmentId, channel, status, blockReason, messageText,
    amount, dueDate, mode, confirmedByOwner, createdAt }]` الأحدث الأول.
