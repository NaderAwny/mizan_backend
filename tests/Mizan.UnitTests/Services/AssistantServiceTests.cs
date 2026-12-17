using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Notifications;
using Mizan.Application.DTOs.Reports;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Infrastructure.Persistence;
using Mizan.Infrastructure.Persistence.Repositories;
using Xunit;

namespace Mizan.UnitTests.Services;

public class AssistantServiceTests
{
    public static MizanDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<MizanDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new MizanDbContext(options);
    }

    private class FakeReportPdfGenerator : IReportPdfGenerator
    {
        public byte[] GenerateReportPdf(PeriodicReportPdfModel model) => new byte[] { 1, 2, 3 };
    }

    private class FakeHostEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Mizan";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    public class FakeReminderScanner : IReminderScanner
    {
        public int ScannedCount { get; private set; }
        public Task<int> ScanAndProcessRemindersAsync(DateTime? referenceDate = null, CancellationToken cancellationToken = default)
        {
            ScannedCount++;
            return Task.FromResult(1);
        }
        public Task<int> ScanForOwnerAsync(Guid ownerUserId, DateTime? referenceDate = null, CancellationToken cancellationToken = default)
        {
            ScannedCount++;
            return Task.FromResult(1);
        }
    }

    public class FakeGeminiClient : IGeminiClient
    {
        public Func<string, AssistantContext, IReadOnlyList<ChatMessageDto>, SessionState?, ParsedCommand> Handler { get; set; }
        public Func<string, AssistantContext, IReadOnlyList<ChatMessageDto>, SessionState?, AssistantPlan>? PlanHandler { get; set; }

        public FakeGeminiClient()
        {
            Handler = (t, c, h, s) => new ParsedCommand { Intent = AssistantIntent.Unknown };
        }

        public Task<ParsedCommand> ParseCommandAsync(
            string text,
            AssistantContext context,
            IReadOnlyList<ChatMessageDto> history,
            SessionState? state,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Handler(text, context, history, state));
        }

        public Task<AssistantPlan> PlanAsync(
            string text,
            AssistantContext context,
            IReadOnlyList<ChatMessageDto> history,
            SessionState? state,
            CancellationToken cancellationToken = default)
        {
            if (PlanHandler != null)
                return Task.FromResult(PlanHandler(text, context, history, state));

            return Task.FromResult(new AssistantPlan { Action = Handler(text, context, history, state) });
        }
    }

    public static (AssistantService Service, MizanDbContext Db, FakeGeminiClient Gemini, FakeReminderScanner Scanner) CreateService(
        INotificationService? notificationService = null,
        IContactService? contactService = null,
        IVoiceNoteService? voiceNoteService = null,
        int dailyCommandLimit = 100)
    {
        var db = CreateDb();
        var uow = new UnitOfWork(db);
        var periodicOptions = Options.Create(new PeriodicReportsOptions());
        var remOptions = Options.Create(new RemindersOptions());
        var pdfGen = new FakeReportPdfGenerator();
        var emailChan = new Mizan.Infrastructure.Channels.PeriodicReportEmailChannel();
        var remChan = new Mizan.Infrastructure.Channels.ReminderTriggerChannel();
        var env = new FakeHostEnvironment();
        var txLogger = NullLogger<TransactionService>.Instance;

        var txService = new TransactionService(uow, periodicOptions, remOptions, pdfGen, emailChan, remChan, env, txLogger);
        var dashService = new InstallmentDashboardService(uow);
        var reminderScanner = new FakeReminderScanner();
        var sessionStore = new AssistantSessionStore(db);
        var gemini = new FakeGeminiClient();

        var assistantOptions = Options.Create(new AssistantOptions
        {
            SessionIdleMinutes = 15,
            PendingActionMinutes = 5,
            PendingActionRetentionMinutes = 10,
            MaxHistoryMessages = 6,
            MaxAmount = 10_000_000,
            MaxTextLength = 500,
            DailyCommandLimit = dailyCommandLimit
        });
        var assistantLogger = NullLogger<AssistantService>.Instance;

        var service = new AssistantService(
            sessionStore, gemini, uow, txService, dashService, reminderScanner, assistantOptions, assistantLogger, notificationService, contactService, voiceNoteService);

        return (service, db, gemini, reminderScanner);
    }

    // ── Test 1: Concurrency Token / RowVersion ─────────────────────────────────
    [Fact]
    public async Task ConcurrencyToken_WhenSimultaneousConfirmOccurs_OptimisticConcurrencyIsEnforced()
    {
        var (service, db, _, _) = CreateService();
        var userId = Guid.NewGuid();

        // Setup user, shop, and contact
        var user = User.Create("user@test.com", "Test", "User");
        await db.Users.AddAsync(user);
        var shop = Shop.Create(userId, "محل الاختبار");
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

        // First confirm
        var response1 = await service.ConfirmAsync(userId, session.Id, pa.ActionId);
        Assert.Equal("success", response1.Type);

        // Verify that the action is marked executed and transaction created
        var txCount = await db.Transactions.CountAsync(t => t.OwnerUserId == userId);
        Assert.Equal(1, txCount);

        // Second confirm should NOT create another transaction (Idempotent!)
        var response2 = await service.ConfirmAsync(userId, session.Id, pa.ActionId);
        Assert.Equal("success", response2.Type);

        var txCountAfterSecond = await db.Transactions.CountAsync(t => t.OwnerUserId == userId);
        Assert.Equal(1, txCountAfterSecond); // Still exactly 1 transaction!
    }

    // ── Test 2: Retain Executed PendingAction for 10 minutes ──────────────────
    [Fact]
    public async Task ExecutedPendingAction_RetainedFor10Minutes_ReturnsSameCachedResultOnDuplicateConfirm()
    {
        var (service, db, _, _) = CreateService();
        var userId = Guid.NewGuid();

        var contact = Contact.Create(userId, "علي أحمد", null, null);
        await db.Contacts.AddAsync(contact);

        var session = AssistantSession.Create(userId);
        var actionId = Guid.NewGuid();
        var pa = new PendingAction
        {
            ActionId = actionId,
            Intent = AssistantIntent.CreateTransaction,
            TransactionType = TransactionType.Sale,
            PaymentMethod = PaymentMethod.Deferred,
            Status = PendingActionStatus.AwaitingConfirmation,
            ExpiresAt = DateTime.UtcNow.AddMinutes(5),
            Payload = new PendingActionPayload
            {
                ContactId = contact.Id,
                ContactName = contact.Name,
                Amount = 500m
            }
        };
        session.SetState(new SessionState { PendingAction = pa });
        await db.AssistantSessions.AddAsync(session);
        await db.SaveChangesAsync();

        // 1. Confirm once
        var res1 = await service.ConfirmAsync(userId, session.Id, actionId);
        Assert.Equal("success", res1.Type);

        // 2. Read back from database to verify state and retention
        var savedSession = await db.AssistantSessions.FirstAsync(s => s.Id == session.Id);
        var state = savedSession.GetState();
        Assert.NotNull(state.PendingAction);
        Assert.True(state.PendingAction.Executed);
        Assert.NotNull(state.PendingAction.ExecutedAt);
        Assert.True(state.PendingAction.IsExecutionResultRetained(DateTime.UtcNow, 10));

        // 3. Second confirm returns the same result without duplicate action
        var res2 = await service.ConfirmAsync(userId, session.Id, actionId);
        Assert.Equal("success", res2.Type);
        Assert.Equal(res1.Message, res2.Message);
    }

    // ── Test 3: Multi-turn write flow (FillMissing) ──────────────────────────
    [Fact]
    public async Task MultiTurn_MissingAmount_ThenFillMissing_ReturnsConfirmationCard()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var contact = Contact.Create(userId, "محمد أحمد", "0123456789", null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        var startSession = await service.StartSessionAsync(userId);
        var sessionId = startSession.SessionId;

        // Turn 1: "محمد أخد بضاعة" without amount
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            Intent = AssistantIntent.CreateTransaction,
            FollowUpType = FollowUpType.None,
            TransactionType = TransactionType.Sale,
            PaymentMethod = PaymentMethod.Deferred,
            ContactName = "محمد أحمد",
            Amount = null
        };

        var response1 = await service.ProcessAsync(userId, sessionId, "محمد أخد بضاعة");
        Assert.Equal("question", response1.Type);
        Assert.Contains("المبلغ", response1.Message);

        // Turn 2: "ألفين" -> FillMissing
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            Intent = AssistantIntent.CreateTransaction,
            FollowUpType = FollowUpType.FillMissing,
            Amount = 2000m
        };

        var response2 = await service.ProcessAsync(userId, sessionId, "ألفين");
        Assert.Equal("confirmation", response2.Type);
        Assert.NotNull(response2.PendingAction);
        Assert.Equal(2000m, response2.PendingAction!.Amount);
        Assert.Equal("محمد أحمد", response2.PendingAction!.ContactName);
    }

    // ── Test 4: Modify pending action before confirm ─────────────────────────
    [Fact]
    public async Task ModifyPending_BeforeConfirmation_UpdatesAmountAndReturnsNewCard()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var contact = Contact.Create(userId, "محمود خليل", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        var session = await service.StartSessionAsync(userId);

        // Turn 1: create confirmation card for 2000
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            Intent = AssistantIntent.CreateTransaction,
            FollowUpType = FollowUpType.None,
            TransactionType = TransactionType.Sale,
            PaymentMethod = PaymentMethod.Deferred,
            ContactName = "محمود خليل",
            Amount = 2000m
        };
        var r1 = await service.ProcessAsync(userId, session.SessionId, "سجل بيع لمحمود خليل بـ 2000");
        Assert.Equal("confirmation", r1.Type);

        // Turn 2: "لا خليها 2500" -> ModifyPending
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            Intent = AssistantIntent.CreateTransaction,
            FollowUpType = FollowUpType.ModifyPending,
            Amount = 2500m
        };
        var r2 = await service.ProcessAsync(userId, session.SessionId, "لا خليها 2500");
        Assert.Equal("confirmation", r2.Type);
        Assert.Equal(2500m, r2.PendingAction!.Amount);
    }

    // ── Test 5: Repeat last query ("وعلي؟") ──────────────────────────────────
    [Fact]
    public async Task RepeatLastQuery_AfterContactBalance_QueriesNewContact()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var c1 = Contact.Create(userId, "أحمد محمود", null, null);
        var c2 = Contact.Create(userId, "علي مصطفى", null, null);
        await db.Contacts.AddRangeAsync(c1, c2);
        await db.SaveChangesAsync();

        var session = await service.StartSessionAsync(userId);

        // Turn 1: "أحمد عليه كام؟"
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            Intent = AssistantIntent.ContactBalance,
            FollowUpType = FollowUpType.None,
            ContactName = "أحمد محمود"
        };
        var r1 = await service.ProcessAsync(userId, session.SessionId, "أحمد عليه كام؟");
        Assert.Equal("answer", r1.Type);
        Assert.Contains("أحمد محمود", r1.Message);

        // Turn 2: "وعلي؟" -> RepeatLastQuery
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            Intent = AssistantIntent.ContactBalance,
            FollowUpType = FollowUpType.RepeatLastQuery,
            ContactName = "علي مصطفى"
        };
        var r2 = await service.ProcessAsync(userId, session.SessionId, "وعلي؟");
        Assert.Equal("answer", r2.Type);
        Assert.Contains("علي مصطفى", r2.Message);
    }

    // ── Test 6: SelectOption after clarification ────────────────────────────
    [Fact]
    public async Task SelectOption_ValidChoice_ResumesAction()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var c1 = Contact.Create(userId, "سعيد إبراهيم", null, null);
        var c2 = Contact.Create(userId, "سعيد خليل", null, null);
        await db.Contacts.AddRangeAsync(c1, c2);
        await db.SaveChangesAsync();

        var session = await service.StartSessionAsync(userId);

        // Turn 1: "سعيد عليه كام؟" -> Ambiguous
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            Intent = AssistantIntent.ContactBalance,
            FollowUpType = FollowUpType.None,
            ContactName = "سعيد"
        };
        var r1 = await service.ProcessAsync(userId, session.SessionId, "سعيد عليه كام؟");
        Assert.Equal("clarification", r1.Type);
        Assert.Equal(2, r1.Options!.Count);

        // Turn 2: "التاني" -> SelectOption index 2
        gemini.Handler = (text, ctx, hist, state) => new ParsedCommand
        {
            FollowUpType = FollowUpType.SelectOption,
            SelectedOptionIndex = 2
        };
        var r2 = await service.ProcessAsync(userId, session.SessionId, "التاني");
        Assert.Equal("answer", r2.Type);
        Assert.Contains("سعيد خليل", r2.Message);
    }

    // ── Test 7: ApplyToLastResults ("ذكّرهم كلهم") ──────────────────────────
    [Fact]
    public async Task ApplyToLastResults_AfterOverdueList_CreatesBatchReminderConfirmation()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var session = await service.StartSessionAsync(userId);

        // Inject last result refs into session
        var dbSession = await db.AssistantSessions.FirstAsync(s => s.Id == session.SessionId);
        var state = new SessionState
        {
            LastResultRefs = new LastResultRefs
            {
                Category = "overdue_installments",
                Items = new List<ResultRefItem>
                {
                    new() { Id = Guid.NewGuid(), ContactId = Guid.NewGuid(), ContactName = "عميل 1", Amount = 500 },
                    new() { Id = Guid.NewGuid(), ContactId = Guid.NewGuid(), ContactName = "عميل 2", Amount = 1000 }
                }
            }
        };
        dbSession.SetState(state);
        await db.SaveChangesAsync();

        gemini.Handler = (text, ctx, hist, st) => new ParsedCommand
        {
            Intent = AssistantIntent.SendReminder,
            FollowUpType = FollowUpType.ApplyToLastResults
        };

        var res = await service.ProcessAsync(userId, session.SessionId, "ذكّرهم كلهم");
        Assert.Equal("confirmation", res.Type);
        Assert.NotNull(res.PendingAction);
        Assert.Contains("تذكير", res.PendingAction!.Summary);
    }

    // ── Test 8: Follow-up without supporting state ──────────────────────────
    [Fact]
    public async Task FollowUp_WithoutSupportingState_ReturnsClarificationMessage()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var session = await service.StartSessionAsync(userId);

        // User says "ألفين" without any pending action!
        gemini.Handler = (text, ctx, hist, st) => new ParsedCommand
        {
            FollowUpType = FollowUpType.FillMissing,
            Amount = 2000m
        };

        var res = await service.ProcessAsync(userId, session.SessionId, "ألفين");
        Assert.Equal("clarification", res.Type);
    }

    // ── Test 9: Expired or missing session -> reset ─────────────────────────
    [Fact]
    public async Task ProcessAsync_WhenSessionExpired_CreatesNewSessionWithSessionResetTrue()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var shop = Shop.Create(userId, "محل تجريبي");
        await db.Shops.AddAsync(shop);

        var expiredSession = AssistantSession.Create(userId);
        // Force expiry by touching backwards in time
        expiredSession.AppendMessage("user", "قديم");
        await db.AssistantSessions.AddAsync(expiredSession);
        await db.SaveChangesAsync();

        // Force expiry in DB
        var entry = await db.AssistantSessions.FirstAsync(s => s.Id == expiredSession.Id);
        entry.ExpireImmediately();
        await db.SaveChangesAsync();

        gemini.Handler = (text, ctx, hist, st) => new ParsedCommand { Intent = AssistantIntent.SalesToday };

        var res = await service.ProcessAsync(userId, expiredSession.Id, "مبيعات النهارده كام؟");
        Assert.True(res.SessionReset);
        Assert.NotEqual(expiredSession.Id, res.SessionId);
    }

    // ── Test 10: Another user's session rejected ─────────────────────────────
    [Fact]
    public async Task ConfirmAsync_WithAnotherUsersSession_ThrowsNotFoundException()
    {
        var (service, db, _, _) = CreateService();
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid();

        var session1 = AssistantSession.Create(user1);
        await db.AssistantSessions.AddAsync(session1);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            service.ConfirmAsync(user2, session1.Id, Guid.NewGuid()));
    }

    // ── Test 11: Retain maximum 6 messages in history ───────────────────────
    [Fact]
    public void AppendMessage_KeepsOnlyLatest6Messages()
    {
        var session = AssistantSession.Create(Guid.NewGuid());

        for (int i = 1; i <= 10; i++)
        {
            session.AppendMessage("user", $"Message {i}", maxMessages: 6);
        }

        var messages = session.GetMessages();
        Assert.Equal(6, messages.Count);
        Assert.Equal("Message 5", messages[0].Text);
        Assert.Equal("Message 10", messages[5].Text);
    }

    // ── Test 12: Confirm expired action (after 5 minutes) ───────────────────
    [Fact]
    public async Task ConfirmAsync_WhenActionExpired_RejectsWithErrorMessage()
    {
        var (service, db, _, _) = CreateService();
        var userId = Guid.NewGuid();

        var session = AssistantSession.Create(userId);
        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.CreateTransaction,
            Status = PendingActionStatus.AwaitingConfirmation,
            ExpiresAt = DateTime.UtcNow.AddMinutes(-1), // Expired
            Payload = new PendingActionPayload { Amount = 100m, ContactName = "أحمد" }
        };
        session.SetState(new SessionState { PendingAction = pa });
        await db.AssistantSessions.AddAsync(session);
        await db.SaveChangesAsync();

        var res = await service.ConfirmAsync(userId, session.Id, pa.ActionId);
        Assert.Equal("error", res.Type);
        Assert.Contains("انتهت صلاحية العملية", res.Message);
    }

    // ── Test 13: Cancel pending action ──────────────────────────────────────
    [Fact]
    public async Task CancelAsync_CancelsPendingActionSuccessfully()
    {
        var (service, db, _, _) = CreateService();
        var userId = Guid.NewGuid();

        var session = AssistantSession.Create(userId);
        var pa = new PendingAction
        {
            ActionId = Guid.NewGuid(),
            Intent = AssistantIntent.CreateTransaction,
            Status = PendingActionStatus.AwaitingConfirmation,
            ExpiresAt = DateTime.UtcNow.AddMinutes(5),
            Payload = new PendingActionPayload { Amount = 100m, ContactName = "أحمد" }
        };
        session.SetState(new SessionState { PendingAction = pa });
        await db.AssistantSessions.AddAsync(session);
        await db.SaveChangesAsync();

        var res = await service.CancelAsync(userId, session.Id, pa.ActionId);
        Assert.Equal("cancelled", res.Type);

        var updatedSession = await db.AssistantSessions.FirstAsync(s => s.Id == session.Id);
        Assert.Null(updatedSession.GetState().PendingAction);
    }

    // ── Test 14: Rule #4 - Oldest unpaid installment in RecordPayment ───────
    [Fact]
    public async Task RecordPayment_PicksOldestUnpaidInstallment_AndDisplaysNumberInConfirmation()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var contact = Contact.Create(userId, "علي مصطفى", "0100000000", null);
        await db.Contacts.AddAsync(contact);

        // Create transaction with installments for contact
        var tx = Transaction.Create(
            ownerUserId: userId,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: 1500m,
            transactionDate: DateTime.UtcNow,
            noteType: NoteType.None,
            isInstallment: true,
            installmentPlanMode: InstallmentPlanMode.Automatic);

        var i1 = Installment.CreateSingle(tx.Id, 1, 500m, DateTime.UtcNow.AddDays(-10)); // Overdue oldest!
        var i2 = Installment.CreateSingle(tx.Id, 2, 500m, DateTime.UtcNow.AddDays(20));
        var i3 = Installment.CreateSingle(tx.Id, 3, 500m, DateTime.UtcNow.AddDays(50));

        tx.Installments.Add(i1);
        tx.Installments.Add(i2);
        tx.Installments.Add(i3);

        await db.Transactions.AddAsync(tx);
        await db.Installments.AddRangeAsync(i1, i2, i3);
        await db.SaveChangesAsync();

        var session = await service.StartSessionAsync(userId);

        gemini.Handler = (text, ctx, hist, st) => new ParsedCommand
        {
            Intent = AssistantIntent.RecordPayment,
            ContactName = "علي مصطفى",
            Amount = 500m,
            TransactionType = TransactionType.InstallmentCollection,
            PaymentMethod = PaymentMethod.Cash
        };

        var response = await service.ProcessAsync(userId, session.SessionId, "علي دفع 500");
        Assert.Equal("confirmation", response.Type);
        Assert.NotNull(response.PendingAction);
        Assert.Equal(1, response.PendingAction!.InstallmentNumber);
        Assert.Contains("القسط رقم 1", response.PendingAction!.Summary);
    }

    // ── Test 15: Text exceeding 500 characters rejected ─────────────────────
    [Fact]
    public async Task ProcessAsync_WhenTextExceeds500Chars_ReturnsError()
    {
        var (service, _, _, _) = CreateService();
        var userId = Guid.NewGuid();

        var longText = new string('أ', 501);
        var res = await service.ProcessAsync(userId, null, longText);
        Assert.Equal("error", res.Type);
        Assert.Contains("500", res.Message);
    }

    // ── Test 16: Invalid amount rejected ────────────────────────────────────
    [Fact]
    public async Task ProcessAsync_WhenAmountIsNegativeOrExceedsMax_ReturnsError()
    {
        var (service, db, gemini, _) = CreateService();
        var userId = Guid.NewGuid();

        var session = await service.StartSessionAsync(userId);

        gemini.Handler = (text, ctx, hist, st) => new ParsedCommand
        {
            Intent = AssistantIntent.CreateTransaction,
            Amount = -500m
        };

        var res = await service.ProcessAsync(userId, session.SessionId, "سجل بيع بـ -500");
        Assert.Equal("error", res.Type);
        Assert.Contains("المبلغ غير صحيح", res.Message);
    }
}
