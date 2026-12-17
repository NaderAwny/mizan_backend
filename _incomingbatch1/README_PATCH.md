# الدفعة 1: المساعد بنظام الأدوات (قراءة)

> الكود ده **ما اتجرّبش ولا اتعمله build** (مفيش .NET عندي). متوقع أخطاء بسيطة، ابعتها لي.

## الملفات (انسخها على نفس المسارات)

| الملف | الإجراء |
|---|---|
| `src/Mizan.Application/DTOs/Assistant/AssistantPlan.cs` | **جديد** |
| `src/Mizan.Application/Interfaces/IGeminiClient.cs` | **استبدال** (فيه `PlanAsync` بتنفيذ افتراضي، فالاختبارات ماتتكسرش) |
| `src/Mizan.Infrastructure/Services/Gemini/GeminiClient.cs` | **استبدال كامل** |
| `src/Mizan.Infrastructure/Services/Gemini/GeminiTools.cs` | **جديد** |
| `src/Mizan.Infrastructure/Services/Gemini/GeminiPlannerPrompt.cs` | **جديد** |
| `src/Mizan.Application/Services/AssistantService.Tools.cs` | **جديد** |

لو مسار الـ namespace عندك مختلف (مثلاً GeminiClient في فولدر تاني) عدّل `namespace` و`using` حسب مكانهم.

## تعديلات صغيرة في `AssistantService.cs` (3 تعديلات)

### 1) خليه `partial`
```csharp
public partial class AssistantService : IAssistantService
```

### 2) أضف خدمتين اختياريتين في آخر الـ constructor
(اختيارية عشان اختبارات الوحدة اللي بتبني الكلاس ما تتكسرش)

```csharp
private readonly INotificationService? _notificationService;
private readonly IContactService? _contactService;

public AssistantService(
    /* ...نفس البارامترات الحالية... */
    ILogger<AssistantService> logger,
    INotificationService? notificationService = null,
    IContactService? contactService = null)
{
    /* ...نفس الأسطر الحالية... */
    _notificationService = notificationService;
    _contactService = contactService;
}
```
لو `INotificationService` مش لاقيه، دوّر على namespace بتاعه (غالباً `Mizan.Application.Interfaces`) وضيف الـ `using`.

### 3) في `ProcessAsync` استبدل سطر نداء Gemini
**القديم:**
```csharp
// 3. Call Gemini
var parsed = await _geminiClient.ParseCommandAsync(text, assistantContext, history, state, cancellationToken);
```
**الجديد:**
```csharp
// 3. Plan with Gemini (tool-calling)
var plan = await _geminiClient.PlanAsync(text, assistantContext, history, state, cancellationToken);

if (plan.Tools.Count > 0)
{
    var toolResponse = await ExecuteReadToolsAsync(
        plan.Tools, state, contactLookups, shopId, userId, cancellationToken);
    toolResponse.SessionReset = sessionReset;
    toolResponse.SessionId = session.Id;
    return await SaveSessionAndReturnAsync(session, state, text, toolResponse, cancellationToken);
}

if (plan.Action == null)
{
    var sayResponse = new AssistantResponse
    {
        Type = "answer",
        Message = string.IsNullOrWhiteSpace(plan.Say) ? "ممكن توضّحلي أكتر؟" : plan.Say!.Trim(),
        SessionReset = sessionReset,
        SessionId = session.Id
    };
    return await SaveSessionAndReturnAsync(session, state, text, sayResponse, cancellationToken);
}

var parsed = plan.Action;
```
باقي `ProcessAsync` (التحقق من المبلغ، والـ `switch (parsed.FollowUpType)`، والكتابة والتأكيد) **يفضل زي ما هو**.

### (اختياري) عدد العملاء المحلي
`GetPagedByOwnerAsync(userId, 1, 100, ...)` ← غيّر 100 لـ 500. العملاء دلوقتي **ما بيتبعتوش لـ Gemini**، المطابقة محلية.

## إعدادات
- `Gemini:Model` = `gemini-3.5-flash-lite` (راجع الاسم الحالي في AI Studio).
- المفتاح من متغير البيئة `Gemini__ApiKey` فقط. **المفتاح القديم اتحذف وجديد اتعمل؟**

## جمل الاختبار في Apidog (افتح جلسة جديدة الأول)

| الجملة | المتوقع |
|---|---|
| مبيعات النهارده كام؟ | إحصائيات اليوم |
| اشتريت بكام الشهر ده؟ | مشتريات الشهر |
| مبيعات الشهر اللي فات؟ | شهر الماضي |
| امبارح حصل إيه؟ | مبيعات ومشتريات أمس |
| حركة الأسبوع ده | أسبوع (من السبت) |
| مشتريات يوم 15 نوفمبر | تاريخ محدد |
| عايز تفاصيل مبيعات النهارده | قائمة العمليات |
| مين متأخر عليا؟ | أقساط متأخرة |
| إيه الأقساط الجاية؟ | أقساط قادمة |
| الديون كام؟ | نظرة عامة |
| محمد عليه كام؟ | حساب + آخر عملياته |
| مين العملاء المميزين؟ | قائمة VIP |
| في إشعارات جديدة؟ | إشعارات غير مقروءة |
| هات المتأخرين ومشتريات الشهر | **أداتين في رد واحد** |
| أهلاً / تعمل إيه؟ | رد نصي بأمثلة |
| سجل إن محمد أخد بضاعة آجل ← ألفين | المسار القديم (تأكيد) |

**ما تأكدش أي عملية على بيانات حقيقية لسه** (مشكلة سداد القسط الجزئي لسه قايمة).

## معلومات الملاحظة
- شغّل كل جملة وسجّل: الرد الصح؟ والزمن؟ (الرد بيستخدم نداء Gemini واحد فقط)
- لو رجع "أهلاً بك في ميزان!" تاني، فالمشكلة في الاتصال بـ Gemini. شوف الـ logs.
