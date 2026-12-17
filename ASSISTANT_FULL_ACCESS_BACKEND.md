# ميزان – المساعد "مستخدم شغّال" (Backend)

> ضع هذا الملف في المشروع: `docs/ASSISTANT_FULL_ACCESS_BACKEND.md`
> الملف فيه مرحلتين. **نفّذ المرحلة 1 الأول، وابعتلي نتيجتها، وبعدها المرحلة 2.**
> أنا ما شفتش كود الـ controllers والـ services، فمفيش في الملف أسماء أعضاء (members) مفترضة. كل اسم لازم الـ IDE يتأكد منه من الكود الفعلي.

---

## 1) الهدف

المساعد "يا ميزان" يعمل كل اللي المستخدم بيعمله في التطبيق، من غير ما يقول "مش بعمل ده" إلا لو العملية فعلاً مش موجودة في النظام (وساعتها يقول بالظبط إيه الناقص):

| المجال | المطلوب |
|---|---|
| العملاء | إضافة عميل (عادي / مميز)، تحويل عادي ↔ مميز، إضافة/تعديل رقم تليفون، تعديل الاسم، البحث |
| العمليات | بيع / شراء بـ: **كاش**، **آجل**، **تقسيط تلقائي** (عدد أقساط + أول تاريخ + فاصل)، **تقسيط يدوي** (تواريخ ومبالغ يحددها المستخدم) |
| العمليات القائمة | عرض تفاصيل عملية، البحث عن عملية، حذف عملية |
| الأقساط | عرض أقساط عملية، سداد قسط (متأخر أو قادم)، تأجيل قسط، عرض "مين دفع إيه" |
| الإشعارات | إشعارات النهارده / امبارح / الأسبوع / الشهر اللي فات / نطاق تاريخ، مع الفلترة |
| التسجيلات الصوتية | إجمالي + مبيعات + مشتريات + صافي للتسجيلات الصوتية، تفاصيل كل تسجيل، رابط/معرّف للاستماع |
| الاستكمال | لو في بيانات ناقصة، المساعد يسأل عنها واحدة واحدة لحد ما العملية تكتمل 100% |

## 2) قواعد ثابتة (لا تتغير)

1. **أي كتابة (إضافة/تعديل/حذف/سداد) = بطاقة تأكيد + تنفيذ بعد التأكيد فقط.** نفس مسار `pending action` + `actionId` الموجود. الحذف يحتاج تأكيد أقوى (نص صريح في البطاقة مع اسم العملية ومبلغها وتاريخها).
2. **المساعد لا يخمّن.** مبلغ ناقص، عميل غامض، تاريخ غير منطقي، مجموع أقساط لا يساوي الإجمالي ← يسأل.
3. **"آجل" لا تتحول "كاش" أبداً، و"تقسيط" لا تتحول "آجل" أو "كاش".** طريقة الدفع تتحدد من كلام المستخدم أو بسؤاله، ولا يوجد default صامت.
4. كل التواريخ بتوقيت القاهرة. التخزين بـ UTC. التحويل عبر نفس الأداة الموجودة (`EgyptTime` أو ما يعادلها في الكود). التاريخ المرسل دايماً UTC بصيغة `Z`.
5. **لا تغييرات في شكل الـ API الحالي** (أنواع الردود: answer / question / confirmation / clarification / success / cancelled / error) إلا بإضافة حقول اختيارية.
6. **أسرار:** لا تطبع ولا تنسخ مفاتيح أو connection strings أو توكنات. لا تعدّل `appsettings*.json` ولا user-secrets.
7. **ممنوع** أي اتصال بـ Gemini الحقيقي أو شبكة أو قاعدة بيانات حقيقية في الاختبارات. كله mocks.
8. **ممنوع** migrations على أي قاعدة غير محلية جديدة. لو الميزة محتاجة عمود/جدول جديد: **وقّف واكتب ده في التقرير** بدل ما تعمل migration.
9. لا commit ولا push. اشتغل على branch `feature/assistant-full-access`.
10. النصوص العربية تفضل حرفياً كما هي.
11. أصغر تغيير ممكن، من غير refactor لكود غير مرتبط.

## 3) مشكلة معروفة لازم تتقفل قبل ما المساعد يسدد أقساط

**سداد القسط الجزئي:** لو القسط 1000 والمستخدم قال "دفع 500"، النظام ممكن يعلّم القسط كله Paid.
المرحلة 1 لازم توثّق السلوك الحالي بالظبط. وفي المرحلة 2: **أداة سداد القسط لا تُفعَّل** إلا بإحدى قاعدتين:
- (أ) الخدمة الحالية تدعم سداد جزئي صح (متبقي، وتعليم Partially Paid) ← المساعد يسمح بيه.
- (ب) لا تدعمه ← المساعد يقبل **المبلغ الكامل للقسط فقط**، ولو المبلغ أقل أو أكبر يسأل المستخدم ويشرح، ولا ينفّذ سداد جزئي.

---

# المرحلة 1: جرد (READ-ONLY)

انسخ الـ prompt ده في Antigravity:

```text
You are auditing the "Mizan" ASP.NET Core backend. READ-ONLY.

RULES
1. Do not modify, create (except the single report below), delete, format, or commit any file. Do not run the app, do not run migrations, do not touch any database or network.
2. Never print or copy secrets (keys, tokens, connection strings, passwords). Use key names only.
3. Quote code VERBATIM where I say "full code". If something does not exist, write NOT FOUND and say where you searched. Never invent members.
4. Keep Arabic strings exactly as they are.

Write ONE file: docs/ASSISTANT_CAPABILITY_INVENTORY.md

## A. Capability matrix
A table with one row per operation below. Columns: Operation | Controller + route + HTTP verb | Service method (interface + signature) | Request DTO (full code) | Needs migration/new column? | Exists? (YES/PARTIAL/NO) | Notes.
Operations:
 1. Create contact (normal)            2. Create contact (VIP / "مميز")
 3. Convert normal -> VIP and VIP -> normal
 4. Add / update contact phone number  5. Update contact name   6. Search / list contacts (page size caps)
 7. Sale: cash   8. Sale: deferred ("آجل")   9. Sale: installments AUTOMATIC (count + first date + interval)
10. Sale: installments MANUAL (user-provided dates and amounts)   11. Same four for Purchase (if supported)
12. Get transaction details by id   13. Search transactions (by contact / date range / type / amount)
14. Delete transaction (hard or soft? side effects on installments, balances, stats?)
15. List installments of a transaction   16. Pay installment fully   17. Pay installment PARTIALLY
18. Postpone / reschedule an installment   19. Overdue / upcoming installments (already used by assistant tools)
20. Notifications list with date range / unread filter / mark as read
21. Voice recordings: how they are created, stored, listed, played (file storage? URL? transcript?), and whether each one is linked to a transaction with amount and type.
22. Any other user action in the app's controllers that is not listed here.

## B. Current assistant flow (full code)
Full code of: AssistantService (all partial files), AssistantPlan, GeminiTools, GeminiPlannerPrompt, ParsedCommand, the pending-action / confirmation classes, IAssistantSessionStore and its state class (PendingChoice etc.), and every enum for follow-up types and payment types.
List: which write actions the assistant can already execute today, and the exact required fields for each.

## C. Business rules found in code
For each of: installment creation (automatic and manual), deferred sales, deletion, installment payment, VIP conversion, phone validation, duplicate contact names. State the validation rules and exceptions exactly as coded (e.g. manual installments must sum to total? minimum count? max count? date in past allowed?).

## D. Partial payment finding
Trace what happens when an installment of 1000 gets a payment of 500 through (1) the normal API and (2) the assistant. Quote the relevant code. State: is the whole installment marked Paid? Is an InstallmentCollection transaction created? Is the remainder tracked?

## E. Voice recordings data model
Entities and DTOs related to voice recordings (full code), how amount/type are derived, and how the existing "monthly net balance / sales / purchases" card (shown on the home screen) is calculated, so a voice-only version can reuse the same logic.

## F. Test infrastructure
Test projects, framework, mocking library, how existing AssistantService tests construct the service.

## G. Gaps
A short list of everything the assistant CANNOT do today that the matrix says the API can do, and everything the API cannot do at all.

FINAL: print the report path and size. Do not suggest or make code changes.
```

---

# المرحلة 2: التنفيذ (بعد ما أراجع الجرد)

> **ما تنفّذش المرحلة 2 قبل ما تبعتلي `docs/ASSISTANT_CAPABILITY_INVENTORY.md`.** الـ prompt ده هيتعدّل بحسب اللي هيطلع في الجرد.

```text
You are extending the AI assistant of the "Mizan" ASP.NET Core solution so it can act like a real user of the app. Read docs/ASSISTANT_CAPABILITY_INVENTORY.md and docs/ASSISTANT_FULL_ACCESS_BACKEND.md FIRST. Follow every rule in section 2 of the latter. Work on branch `feature/assistant-full-access` (create it if the git tree is clean).

SCOPE
Expose the operations marked YES/PARTIAL in the inventory as assistant tools, reusing the EXISTING services (never duplicate business logic, never write to the DB directly from the assistant). If an operation is marked NO, do not build it: add it to the report under "Blocked: needs product/DB decision" with exactly what is missing.

TOOL CATALOG (names are proposals; adapt to existing naming conventions)
READ tools (execute immediately, no confirmation):
- get_notifications { period: today|yesterday|this_week|last_week|this_month|last_month|specific_date|range, from?, to?, unread_only? }
- get_transaction_details { contact_name?, date?, amount?, transaction_id? }   (if several match -> clarification with options)
- search_transactions { contact_name?, type?, period/range?, min_amount?, max_amount? }
- get_installments_of_transaction { transaction reference as above }
- get_voice_recordings_summary { period }  -> totals: sales, purchases, net, count
- list_voice_recordings { period, limit<=20 } -> each with id, date, amount, type, transcript snippet, playback reference
- get_voice_recording_details { id | ordinal }
WRITE tools (all go through the existing pending-action + confirmation flow; nothing executes before confirm):
- create_contact { name, phone?, is_vip? }
- set_contact_vip { contact, is_vip }
- update_contact_phone { contact, phone }
- update_contact_name { contact, new_name }
- create_transaction { type: sale|purchase, contact, amount, payment: cash|deferred|installments_auto|installments_manual, date?, installments_count?, first_installment_date?, interval?, manual_installments?: [{date, amount}], notes? }
- pay_installment { transaction reference, installment (number | "the overdue one" | "next"), amount? }   (obey section 3 of the spec re: partial payment)
- postpone_installment { transaction reference, installment, new_date }
- delete_transaction { transaction reference }   (strong confirmation text)

PLANNER / PROMPT
Extend GeminiTools and GeminiPlannerPrompt with the new tools. Rules to put in the planner prompt (in Egyptian Arabic wording where the existing prompt uses Arabic; keep the existing Arabic literals untouched):
 - Payment type must come from the user's words: "كاش"->cash, "آجل"->deferred, "تقسيط/أقساط"->installments. If not stated, ASK. Never default to cash.
 - If the user gives explicit installment dates/amounts -> installments_manual. If the user gives count + first date (+ interval) -> installments_auto. If only "تقسيط" -> ask for count and first date.
 - Never refuse an operation that has a tool. Refuse only when no tool exists, and then state exactly what is missing.
 - Ask for ONE missing field at a time, in the same order every time (contact -> amount -> payment type -> installment details -> date).
 - Preserve everything the user already provided across follow-up turns.

VALIDATION (server side, before building the confirmation card; return type "question" or "clarification", never throw)
 1. Amount > 0, within the existing max; otherwise ask.
 2. Contact: not found -> offer "create it?" as a confirmation-style question (only for sale/purchase on credit/installments; cash may proceed without contact only if the existing flow allows it). Multiple matches -> clarification with options. Never guess.
 3. Installments_auto: count within the existing allowed range; first date valid; interval default = monthly ONLY if the existing app does the same, otherwise ask.
 4. Installments_manual: sum(amounts) must equal the total (compare with decimal, exact). If it does not, tell the user the difference and ask which to change. Dates must be in order; flag duplicates.
 5. Dates: parse relative expressions in Cairo time ("النهارده", "امبارح", "أول الشهر", "بعد 10 أيام"). A date more than 1 year in the past or 5 years in the future -> ask to confirm.
 6. pay_installment: amount > remaining -> ask; already paid -> say so; no unpaid installments -> say so.
 7. delete_transaction: show contact, amount, date, payment type, and whether it has paid installments; if the service forbids deletion in that state, say why.
 8. Pending-action expiry, "cancel" text, double confirm (idempotent) must keep working exactly as today.

DTO / RESPONSE
Only add OPTIONAL fields. Confirmation payload must show every collected field (so the user can verify before confirming). For voice summary add a Data object with: totalSales, totalPurchases, net, count, period (same field names/casing as the existing statistics responses where applicable).

VOICE RECORDINGS SUMMARY ENDPOINT (for the app card shown on the home screen: net balance / sales / purchases)
 - Add GET /api/voice-recordings/summary?period=this_month|today|last_month|from=&to= following existing controller conventions and auth.
 - Reuse the same calculation logic as the existing monthly card, restricted to transactions that originated from voice recordings. If the inventory says recordings are not linked to transactions or have no amount/type: DO NOT invent a schema; report it as Blocked and stop that item.
 - Also GET /api/voice-recordings (list, paged) and GET /api/voice-recordings/{id} only if they do not already exist.
 - Use Cairo day/month boundaries (same helper as statistics).

TESTS (existing framework + mocking library; fakes for IGeminiClient, no network, no real DB)
For EACH tool: happy path, missing field -> question, ambiguous contact -> clarification, service throws -> error type with no exception escaping, and (for writes) nothing executes before confirmation. Plus explicitly:
 1. "آجل" never becomes cash; "تقسيط" never becomes deferred.
 2. Installments auto: correct count, dates spaced per interval, amounts sum to total (remainder handled deterministically).
 3. Installments manual: sum mismatch -> question with the difference; matching sum -> confirmation.
 4. Date given by user is carried to the created transaction exactly (Cairo -> UTC conversion at the boundary: 00:30 and 23:30 Cairo).
 5. Missing-field loop: start with "سجل بيع لمحمد" -> asks amount -> asks payment type -> (installments) asks count -> asks first date -> confirmation with all fields; earlier answers are preserved.
 6. delete_transaction: confirmation shows details; cancel text cancels; confirm twice deletes once.
 7. pay_installment per section 3 of the spec (both branches covered by the behavior the code really has).
 8. set_contact_vip both directions; update phone invalid format -> question.
 9. get_notifications for today / yesterday / last_month boundaries (Cairo).
 10. Voice summary: totals = sales - purchases = net; zero data -> "no operations" message, not "0".
 11. Existing 328+ tests still pass (dotnet test). If a test hard-codes old behavior, explain; do not weaken tests.

BUILD & VERIFY
 dotnet build (0 errors; list new warnings), dotnet test (skip anything needing a real DB/network and say so).

REPORT: create docs/FULL_ACCESS_REPORT.md (do not commit) containing:
 - Files added/changed + short diffs of changed hunks in existing files.
 - Tool-by-tool table: tool | implemented? | service reused | confirmation required | tests.
 - "Blocked: needs product/DB decision" list with exact missing pieces.
 - Every adaptation you made and why.
 - Build/test commands and results table (name | pass/fail; failures with assertion message and diagnosis).
 - Risks you noticed (list only).
 - Checklist: (a) no secrets printed (b) no network calls (c) no DB/migration changes (d) nothing committed (e) existing write/confirm/cancel behavior unchanged.
Finally print the report path and a 10-line summary. Stop. Do not deploy.
```

---

## 4) أمثلة جمل لازم تشتغل بعد التنفيذ (اختبار يدوي في Apidog – local)

| الجملة | المتوقع |
|---|---|
| "ضيف عميل مميز اسمه سامي رقمه 01012345678" | بطاقة تأكيد: عميل مميز + الرقم |
| "خلّي محمد تجريبي مميز" | بطاقة تأكيد تحويل لمميز |
| "سجل بيع آجل لسامي" | يسأل عن المبلغ، وبعدين بطاقة **آجل** (مش كاش) |
| "بيع لمحمد 3000 تقسيط 3 شهور من أول الشهر الجاي" | بطاقة تقسيط تلقائي: 3 أقساط، التواريخ والمبالغ ظاهرة |
| "بيع لمحمد 3000 تقسيط: 1000 يوم 1/12 و 1000 يوم 1/1 و 1000 يوم 1/2" | بطاقة تقسيط يدوي |
| نفس الجملة بس مجموع الأقساط 2500 | يسأل: "الأقساط ناقصة 500، تعدّل إيه؟" |
| "هات إشعارات امبارح" / "إشعارات الشهر اللي فات" | قائمة الإشعارات في النطاق |
| "فرجني عملية أحمد سامي" | تفاصيل العملية (أو clarification لو أكتر من واحدة) |
| "أحمد سامي دفع القسط المتأخر" | بطاقة سداد (حسب قاعدة القسط الجزئي) |
| "امسح عملية سامي بتاعة امبارح" | بطاقة حذف بتأكيد قوي |
| "إجمالي التسجيلات الصوتية الشهر ده" | صافي + مبيعات + مشتريات للتسجيلات الصوتية فقط |

## 5) ملاحظات لازم تعرفها

- **ما أقدرش أضمن إن كل عملية موجودة كـ API.** لو الجرد قال NO على حاجة (مثلاً تأجيل قسط)، ما بنبنيهاش من غير قرار منك.
- **الخصوصية:** أسماء العملاء والمبالغ في الأدوات ترجع للمستخدم من السيرفر. اللي بيروح لـ Gemini لازم يفضل أقل ما يمكن (القاعدة اللي مشينا عليها في الدفعة الأولى).
- **كارد الصوت في Flutter** (نفس تصميم صافي الرصيد / المبيعات / المشتريات) هو شغل منفصل في التطبيق، بيستهلك endpoint `GET /api/voice-recordings/summary` فوق.
- بعد التنفيذ ابعتلي `docs/FULL_ACCESS_REPORT.md` وأراجعه قبل أي رفع على السيرفر.
