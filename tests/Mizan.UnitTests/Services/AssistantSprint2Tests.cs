using Microsoft.EntityFrameworkCore;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.Helpers;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Xunit;

namespace Mizan.UnitTests.Services;

/// <summary>
/// Sprint 2 backend tests: SpokenText, local read-only parser,
/// daily command limit, and audit log on confirmed execution.
/// All tests use in-memory DB + FakeGeminiClient (no network, no real DB).
/// </summary>
public class AssistantSprint2Tests
{
    // ─── SpokenText ──────────────────────────────────────────────────────────

    [Fact]
    public void SpokenText_Confirmation_UsesSpokenConfirmationPhrase()
    {
        var response = new AssistantResponse
        {
            Type = "confirmation",
            Message = "سجّل إن أحمد أخد بضاعة بـ 2,000 جنيه (آجل)؟ اضغط تأكيد للتنفيذ."
        };

        AssistantSpokenTextBuilder.EnsureSpokenText(response);

        Assert.NotNull(response.SpokenText);
        Assert.Contains("أكّد عشان أنفّذ", response.SpokenText);
        Assert.DoesNotContain("اضغط", response.SpokenText);
    }

    [Fact]
    public void SpokenText_ClarificationWithOptions_SpeaksOptionCountNotList()
    {
        var response = new AssistantResponse
        {
            Type = "clarification",
            Message = "لقيت 3 عملاء بالاسم ده، تقصد مين؟",
            Options = new List<string> { "1. أحمد محمد", "2. أحمد علي", "3. أحمد سعيد" }
        };

        AssistantSpokenTextBuilder.EnsureSpokenText(response);

        Assert.NotNull(response.SpokenText);
        Assert.Contains("اختار رقم من 1 لـ 3", response.SpokenText);
    }

    [Fact]
    public void SpokenText_LongMessage_IsTruncated()
    {
        var response = new AssistantResponse
        {
            Type = "answer",
            Message = string.Join(" ", Enumerable.Repeat("دي جملة طويلة للاختبار.", 40))
        };

        AssistantSpokenTextBuilder.EnsureSpokenText(response);

        Assert.NotNull(response.SpokenText);
        Assert.True(response.SpokenText!.Length <= 241);
    }

    [Fact]
    public void SpokenText_EmptyMessage_StaysNull()
    {
        var response = new AssistantResponse { Type = "answer", Message = "   " };

        AssistantSpokenTextBuilder.EnsureSpokenText(response);

        Assert.Null(response.SpokenText);
    }

    // ─── Local read-only parser ──────────────────────────────────────────────

    [Theory]
    [InlineData("مبيعات النهارده كام؟", AssistantIntent.SalesToday)]
    [InlineData("اجمالي الديون كام", AssistantIntent.TotalDebts)]
    [InlineData("مين عنده قسط متأخر؟", AssistantIntent.ListOverdueInstallments)]
    [InlineData("أقساط النهارده", AssistantIntent.ListDueToday)]
    public void LocalParser_ExactReadOnlyPhrases_MapToIntent(string text, AssistantIntent expected)
    {
        var parsed = AssistantLocalCommandParser.TryParse(text);

        Assert.NotNull(parsed);
        Assert.Equal(expected, parsed!.Intent);
    }

    [Theory]
    [InlineData("سجّل إن أحمد أخد بضاعة بـ 2000 جنيه")]
    [InlineData("أحمد دفع 500")]
    [InlineData("أحمد عليه كام؟")]
    [InlineData("امسح عملية محمد")]
    public void LocalParser_WriteOrNamedCommands_ReturnNullForGemini(string text)
    {
        Assert.Null(AssistantLocalCommandParser.TryParse(text));
    }

    [Fact]
    public async Task Process_LocalPhrase_BypassesGeminiAndLogsAcceptedCommand()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var geminiCalls = 0;
        gemini.Handler = (t, c, h, s) =>
        {
            geminiCalls++;
            return new ParsedCommand { Intent = AssistantIntent.Unknown };
        };
        var userId = Guid.NewGuid();

        var response = await service.ProcessAsync(userId, null, "مبيعات النهارده كام؟");

        Assert.Equal(0, geminiCalls);
        Assert.Equal("answer", response.Type);
        Assert.False(string.IsNullOrWhiteSpace(response.SpokenText));

        var logs = await db.AssistantActionLogs.Where(l => l.OwnerUserId == userId).ToListAsync();
        Assert.Single(logs);
        Assert.Equal(AssistantLogEventType.Command, logs[0].EventType);
        Assert.Equal(AssistantLogResult.Accepted, logs[0].Result);
    }

    // ─── Daily command limit ─────────────────────────────────────────────────

    [Fact]
    public async Task Process_DailyLimitReached_ReturnsArabicErrorAndKeepsSession()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService(dailyCommandLimit: 1);
        var geminiCalls = 0;
        gemini.Handler = (t, c, h, s) =>
        {
            geminiCalls++;
            return new ParsedCommand { Intent = AssistantIntent.Unknown };
        };
        var userId = Guid.NewGuid();

        var first = await service.ProcessAsync(userId, null, "مبيعات النهارده كام؟");
        var second = await service.ProcessAsync(userId, first.SessionId, "اجمالي الديون كام");

        Assert.Equal("answer", first.Type);
        Assert.Equal("error", second.Type);
        Assert.Contains("الحد اليومي", second.Message);
        Assert.False(string.IsNullOrWhiteSpace(second.SpokenText));
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal(0, geminiCalls);

        var logs = await db.AssistantActionLogs
            .Where(l => l.OwnerUserId == userId)
            .OrderBy(l => l.CreatedAt)
            .ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.Equal(AssistantLogResult.Accepted, logs[0].Result);
        Assert.Equal(AssistantLogResult.RateLimited, logs[1].Result);
    }

    // ─── Audit log on confirmed execution ────────────────────────────────────

    [Fact]
    public async Task Confirm_ExecutedAction_WritesSafeAuditLog()
    {
        var (service, db, _, _) = AssistantServiceTests.CreateService();
        var userId = Guid.NewGuid();

        var user = User.Create("audit@test.com", "Audit", "User");
        // AssistantService scopes by the authenticated user id; align the row id via a fresh user is not
        // possible (Id is generated), so the audit FK is satisfied by using the created user's id.
        userId = user.Id;
        await db.Users.AddAsync(user);
        var shop = Shop.Create(userId, "محل التدقيق");
        await db.Shops.AddAsync(shop);
        var contact = Contact.Create(userId, "محمد علي", "01012345678", null);
        await db.Contacts.AddAsync(contact);

        var session = AssistantSession.Create(userId);
        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.CreateTransaction,
            TransactionType = TransactionType.Sale,
            PaymentMethod = PaymentMethod.Deferred,
            Status = PendingActionStatus.AwaitingConfirmation,
            ExpiresAt = DateTime.UtcNow.AddMinutes(5),
            Payload = new PendingActionPayload
            {
                ContactId = contact.Id,
                ContactName = contact.Name,
                Amount = 1000m
            }
        };
        session.SetState(new SessionState { PendingAction = pa });
        await db.AssistantSessions.AddAsync(session);
        await db.SaveChangesAsync();

        var response = await service.ConfirmAsync(userId, session.Id, pa.ActionId);

        Assert.Equal("success", response.Type);
        Assert.False(string.IsNullOrWhiteSpace(response.SpokenText));

        var audit = await db.AssistantActionLogs
            .Where(l => l.OwnerUserId == userId && l.EventType == AssistantLogEventType.ActionExecuted)
            .ToListAsync();
        Assert.Single(audit);
        Assert.Equal(session.Id, audit[0].SessionId);
        Assert.Equal(pa.ActionId, audit[0].ActionId);
        Assert.Equal(nameof(AssistantIntent.CreateTransaction), audit[0].Intent);
        Assert.Equal("confirmation_card", audit[0].ConfirmationMethod);
        Assert.Equal(AssistantLogResult.Succeeded, audit[0].Result);
        // Safe summary: no contact name, phone, or amount leaks into the audit log.
        Assert.DoesNotContain("محمد علي", audit[0].Summary);
        Assert.DoesNotContain("01012345678", audit[0].Summary);
        Assert.DoesNotContain("1000", audit[0].Summary);
    }
}
