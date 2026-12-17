docs/BATCH1_REPORT.md

# Mizan Backend - Batch 1 Implementation Report
**AI Assistant ("Ya Mizan") Function-Calling Migration (Read Tools)**

---

## 1. Files Placed / Changed

### Newly Placed Files (from `_incomingbatch1/`)
- `src/Mizan.Application/DTOs/Assistant/AssistantPlan.cs` (DTO containing `AssistantPlan` and `ToolCall`)
- `src/Mizan.Infrastructure/Services/Gemini/GeminiTools.cs` (Tool schema declarations for Gemini function calling)
- `src/Mizan.Infrastructure/Services/Gemini/GeminiPlannerPrompt.cs` (Concise Arabic system instruction for the planner)
- `src/Mizan.Application/Services/AssistantService.Tools.cs` (Partial class executing read tools against application services)

### Modified Existing Files
- `src/Mizan.Application/Interfaces/IGeminiClient.cs` (Added `PlanAsync` with default interface fallback to `ParseCommandAsync`)
- `src/Mizan.Infrastructure/Services/Gemini/GeminiClient.cs` (Replaced with tool-calling implementation while preserving options, logging, and error handling)
- `src/Mizan.Application/Services/AssistantService.cs` (Made partial, added optional trailing dependencies, integrated `PlanAsync` dispatching and 500 contacts page size)

### Test Files Added / Updated
- `tests/Mizan.UnitTests/Services/AssistantToolTests.cs` (Added 20 new tests for read tools and Gemini planner parsing)
- `tests/Mizan.UnitTests/Services/AssistantServiceTests.cs` (Updated `FakeGeminiClient` with `PlanHandler` and exposed optional services on `CreateService`)

---

## 2. Unified Diff of Changes in AssistantService.cs

```diff
--- a/src/Mizan.Application/Services/AssistantService.cs
+++ b/src/Mizan.Application/Services/AssistantService.cs
@@ -13,7 +13,7 @@ using Mizan.Core.Time;
 
 namespace Mizan.Application.Services;
 
-public class AssistantService : IAssistantService
+public partial class AssistantService : IAssistantService
 {
     private static readonly JsonSerializerOptions JsonOptions = new()
     {
@@ -28,6 +28,8 @@ public class AssistantService : IAssistantService
     private readonly IReminderScanner _reminderScanner;
     private readonly AssistantOptions _options;
     private readonly ILogger<AssistantService> _logger;
+    private readonly INotificationService? _notificationService;
+    private readonly IContactService? _contactService;
 
     public AssistantService(
         IAssistantSessionStore sessionStore,
@@ -37,7 +39,9 @@ public class AssistantService : IAssistantService
         IInstallmentDashboardService installmentDashboardService,
         IReminderScanner reminderScanner,
         IOptions<AssistantOptions> options,
-        ILogger<AssistantService> logger)
+        ILogger<AssistantService> logger,
+        INotificationService? notificationService = null,
+        IContactService? contactService = null)
     {
         _sessionStore = sessionStore;
         _geminiClient = geminiClient;
@@ -47,6 +51,8 @@ public class AssistantService : IAssistantService
         _reminderScanner = reminderScanner;
         _options = options.Value;
         _logger = logger;
+        _notificationService = notificationService;
+        _contactService = contactService;
     }
 
     public async Task<SessionDto> StartSessionAsync(Guid userId, CancellationToken cancellationToken = default)
@@ -131,7 +137,7 @@ public class AssistantService : IAssistantService
 
         // 2. Prepare Lightweight Context
         var egyptToday = EgyptTime.TodayLocal();
-        (var contactsList, _) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(userId, 1, 100, null, cancellationToken);
+        (var contactsList, _) = await _unitOfWork.Contacts.GetPagedByOwnerAsync(userId, 1, 500, null, cancellationToken);
         var contactLookups = contactsList.Select(c => new ContactLookupDto { Id = c.Id, Name = c.Name }).ToList();
 
         var assistantContext = new AssistantContext
@@ -147,8 +153,31 @@ public class AssistantService : IAssistantService
 
         var history = session.GetMessages();
 
-        // 3. Call Gemini
-        var parsed = await _geminiClient.ParseCommandAsync(text, assistantContext, history, state, cancellationToken);
+        // 3. Plan with Gemini (tool-calling)
+        var plan = await _geminiClient.PlanAsync(text, assistantContext, history, state, cancellationToken);
+
+        if (plan.Tools.Count > 0)
+        {
+            var toolResponse = await ExecuteReadToolsAsync(
+                plan.Tools, state, contactLookups, shopId, userId, cancellationToken);
+            toolResponse.SessionReset = sessionReset;
+            toolResponse.SessionId = session.Id;
+            return await SaveSessionAndReturnAsync(session, state, text, toolResponse, cancellationToken);
+        }
+
+        if (plan.Action == null)
+        {
+            var sayResponse = new AssistantResponse
+            {
+                Type = "answer",
+                Message = string.IsNullOrWhiteSpace(plan.Say) ? "ممكن توضّحلي أكتر؟" : plan.Say!.Trim(),
+                SessionReset = sessionReset,
+                SessionId = session.Id
+            };
+            return await SaveSessionAndReturnAsync(session, state, text, sayResponse, cancellationToken);
+        }
+
+        var parsed = plan.Action;
 
         // Fallback pattern matching for common Egyptian queries if Gemini returned Unknown or was not configured/failed
         if (parsed.Intent == AssistantIntent.Unknown)
```

---

## 3. Adaptations Made to Patch Files

1. **`AssistantService.Tools.cs`**:
   - Added `using Mizan.Application.Interfaces;`.
   - **Reason**: The incoming patch file referenced `IContactService` and `INotificationService` without importing their namespace (`Mizan.Application.Interfaces`).

2. **`AssistantService.cs` Downstream Fallback Preservation**:
   - Ensured `var parsed = plan.Action;` feeds directly into the existing fallback blocks (`TryFallbackPatternMatching`, `KEY_NOT_CONFIGURED`, and `GEMINI_` error handling) so that error propagation and offline fallbacks remain completely intact.

---

## 4. Build Results

- **Command**: `dotnet build --nologo`
- **Status**: Successful (Exit Code 0)
- **Compiler Errors**: 0
- **Compiler Warnings**: 0 new warnings.
- **Pre-existing Package Advisory**: 1 warning `NU1903` regarding `Microsoft.Bcl.Memory 9.0.0` (pre-existing dependency advisory, unaffected by patch).

---

## 5. Test Results

- **Total Solution Unit Tests**: 328
- **Passed**: 328
- **Failed**: 0
- **Skipped**: 0
- **Duration**: ~1-2 seconds

### Breakdown of the 20 New Tests (`AssistantToolTests.cs`)

| # | Test Name | Target / Verification | Result | Duration |
|---|-----------|-----------------------|--------|----------|
| 1 | `Test01_GetStatistics_Sales_Today_ReturnsExpectedAmount` | `get_statistics` (sales, today) calls stats with Egypt today and returns amount | **Pass** | < 50ms |
| 2 | `Test02_GetStatistics_Purchases_Yesterday_ReturnsPurchasesAmount` | `get_statistics` (purchases, yesterday) returns purchases amount | **Pass** | < 20ms |
| 3 | `Test03_GetStatistics_Both_ThisMonth_ReturnsBothAmounts` | `get_statistics` (both, this_month) returns both sales and purchases | **Pass** | < 20ms |
| 4 | `Test04_GetStatistics_LastMonth_AcrossYearBoundary_CalculatesCorrectMonth` | `get_statistics` (last_month) computes correct year/month across boundaries | **Pass** | < 20ms |
| 5 | `Test05_GetStatistics_ThisWeekVsLastWeek_CalculatesExpectedRanges` | `get_statistics` verifies Saturday start-of-week calculation for this/last week | **Pass** | < 20ms |
| 6 | `Test06_GetStatistics_SpecificDate_WithInvalidDate_ReturnsQuestion` | Invalid `date` parameter returns `Type: question` without querying DB | **Pass** | < 15ms |
| 7 | `Test07_GetStatistics_ZeroData_ReturnsNoTransactionsMessageNotZero` | Empty period returns "مفيش عمليات مسجّلة" rather than "0 جنيه" | **Pass** | < 15ms |
| 8 | `Test08_MultipleToolCalls_InOnePlan_CombinesMessagesWithDoubleNewlineAndListData` | 2 tools combined with `\n\n` separator and list payload in `Data` | **Pass** | < 25ms |
| 9 | `Test09_AmbiguousContactInput_OnGetContactInfo_ReturnsClarificationAndHaltsSubsequentTools` | Ambiguous contact name returns `clarification`, sets `PendingChoice`, halts remaining tools | **Pass** | < 30ms |
| 10 | `Test10_UnknownToolName_ReturnsFallbackAnswerWithoutException` | Unrecognized tool name returns friendly answer without crashing | **Pass** | < 15ms |
| 11 | `Test11_ToolException_CaughtAndReturnsErrorMessage` | Internal tool exception caught, returns `Type: error`, prevents unhandled exceptions | **Pass** | < 20ms |
| 12 | `Test12_PlanWithAction_RunsExistingWriteFlow_ReturnsQuestionWhenMissingAmount` | Action execution flows into existing write path, asking for missing amount | **Pass** | < 25ms |
| 13 | `Test13_PlanWithOnlySayText_ReturnsAnswerWithText` | Direct conversational response returns `Type: answer` with given text | **Pass** | < 15ms |
| 14 | `Test14_PlanFailure_ActionUnknownWithNotesKeyNotConfigured_ReturnsConfiguredErrorMessage` | `KEY_NOT_CONFIGURED` yields configured system error message | **Pass** | < 20ms |
| 15 | `Test15_MoreThanThreeToolsInPlan_CappedAtMaxToolsPerTurn` | Plans with >3 tools are capped at `MaxToolsPerTurn = 3` | **Pass** | < 20ms |
| 16 | `Test16_SessionExpiry_PropagatesSessionResetTrueOnToolResponse` | Expired sessions propagate `SessionReset: true` and allocate fresh session ID | **Pass** | < 30ms |
| 17 | `Test17_ParsePlanResponse_TwoFunctionCalls_ReturnsTwoTools` | `GeminiClient` parses 2 function calls into `plan.Tools` | **Pass** | < 15ms |
| 18 | `Test18_ParsePlanResponse_PerformAction_PopulatesActionAndEmptyTools` | `perform_action` maps into `plan.Action` and leaves `plan.Tools` empty | **Pass** | < 15ms |
| 19 | `Test19_ParsePlanResponse_TextOnlyCandidate_PopulatesSay` | Text-only model output maps into `plan.Say` | **Pass** | < 15ms |
| 20 | `Test20_ParsePlanResponse_MalformedOrEmptyCandidates_ReturnsUnknownPlan` | Empty/malformed candidate list yields `UnknownPlan` | **Pass** | < 15ms |

---

## 6. Risks & Observations in Patch Logic

1. **Timezone Handling**:
   - `AssistantService.Tools.cs` explicitly calls `EgyptTime.TodayLocal()` for current dates, starts weeks from Egyptian Saturday (`DayOfWeek.Saturday`), and converts UTC database timestamps using `TimeZoneInfo.ConvertTimeFromUtc(..., EgyptTime.Zone)`.
   - **Conclusion**: There is no assumption of server local time; all calculations strictly adhere to Egypt Standard Time (UTC+2 / UTC+3 DST aware).

2. **Precedence when Model Returns Both Tool Call and Action**:
   - In `AssistantService.ProcessAsync`:
     ```csharp
     if (plan.Tools.Count > 0)
     {
         var toolResponse = await ExecuteReadToolsAsync(...);
         ...
         return await SaveSessionAndReturnAsync(...);
     }
     ```
   - **Conclusion**: **Tools win over Action**. If Gemini hallucinates or outputs both a read tool call and `perform_action`, the read tool executes and returns immediately, and the action is ignored in that turn.

3. **Contact Privacy / Payload Size**:
   - **Are contacts sent to Gemini in this patch?**
   - **NO**. `GeminiClient.cs` explicitly passes `includeContacts: false` into `BuildContextPrompt`. Contacts are queried locally in `AssistantService.cs` (`GetPagedByOwnerAsync(userId, 1, 500)`) solely for local matching (`ArabicTextNormalizer.MatchContact`) inside tool handlers.

4. **Estimated Token Usage per Turn**:
   - **System Instruction (`GeminiPlannerPrompt`)**: ~35 lines (~350-400 tokens).
   - **Tool Declarations (`GeminiTools`)**: 7 read functions + `perform_action` (~700-800 tokens).
   - **User Input & Context (history + state)**: ~150-300 tokens.
   - **Total Request Input**: ~1,200 - 1,500 tokens. This represents a significant token savings compared to serializing hundreds of contacts into the prompt, and runs comfortably within `gemini-3.5-flash-lite` or `gemini-1.5-flash` quotas.

---

## 7. Confirmation Checklist

- [x] **No secrets logged or printed**: API keys, connection strings, and tokens were never printed, committed, or hardcoded.
- [x] **No external network calls made**: All Gemini and notification/contact calls in tests use fakes and canned HTTP handlers.
- [x] **No DB migrations or modifications**: Zero EF migrations or DB schema changes were performed. Tests run in an isolated in-memory DB.
- [x] **Nothing committed / pushed**: Git working tree remains uncommitted on branch `feature/assistant-tools`.
- [x] **`_incomingbatch1/` untouched**: The source directory was read-only and preserved intact.
