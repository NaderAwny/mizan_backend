using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Ledger;
using Mizan.Application.DTOs.Telegram;
using Mizan.Application.DTOs.Team;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Time;
using Mizan.Infrastructure.Persistence;
using Xunit;

namespace Mizan.UnitTests.Services;

/// <summary>
/// اختبارات RaaS v2: سلسلة مهام بتأكيدين، تحقق حواري (عميل/رقم/نوع/تقسيط)،
/// مسح دفتر بـ Fake، حدود صوت وكاش، نظرة فريق، وتيليجرام مقفل.
/// كلها InMemory + Fakes — مفيش شبكة ولا قاعدة حقيقية.
/// </summary>
public class RaasV2Tests
{
    private static async Task<(Guid UserId, Guid ShopId, Guid SessionId)> SetupAsync(MizanDbContext db)
    {
        var userId = Guid.NewGuid();
        var user = User.Create($"u_{Guid.NewGuid():N}@test.com", "Test", "User");
        var shop = Shop.Create(userId, "محل الاختبار");
        var session = AssistantSession.Create(userId);
        await db.Users.AddAsync(user);
        await db.Shops.AddAsync(shop);
        await db.AssistantSessions.AddAsync(session);
        await db.SaveChangesAsync();
        return (userId, shop.Id, session.Id);
    }

    // ─── 1) سلسلة مهام: تأكيدين ورا بعض ───────────────────────────────────────

    [Fact]
    public async Task Chain_TwoFinancialSteps_ConfirmTwice_ExecutesBothWithChecklist()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, _, sessionId) = await SetupAsync(db);

        var ahmed = Contact.Create(userId, "أحمد محمود", "01012345678", null);
        var mohamed = Contact.Create(userId, "محمد علي", "01112345678", null);
        await db.Contacts.AddRangeAsync(ahmed, mohamed);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Actions = new List<ParsedCommand>
            {
                new()
                {
                    Intent = AssistantIntent.CreateTransaction,
                    ContactName = "أحمد محمود",
                    Amount = 2000m,
                    TransactionType = TransactionType.Sale,
                    PaymentMethod = PaymentMethod.Cash
                },
                new()
                {
                    Intent = AssistantIntent.RecordPayment,
                    ContactName = "محمد علي",
                    Amount = 500m
                }
            }
        };

        var first = await svc.ProcessAsync(userId, sessionId, "سجل بيع لأحمد 2000 كاش ومحمد دفع 500");
        Assert.Equal("confirmation", first.Type);
        Assert.NotNull(first.Steps);
        Assert.Equal(2, first.Steps!.Count);
        Assert.Equal("awaiting_confirmation", first.Steps[0].Status);
        Assert.Equal("pending", first.Steps[1].Status);
        Assert.Equal("accountant", first.Steps[0].Agent);
        Assert.Equal("collections", first.Steps[1].Agent);

        // تأكيد الخطوة الأولى بيكمل للثانية على طول
        var second = await svc.ConfirmAsync(userId, sessionId, first.PendingAction!.ActionId);
        Assert.Equal("confirmation", second.Type);
        Assert.NotNull(second.Steps);
        Assert.Equal("done", second.Steps![0].Status);
        Assert.Equal("awaiting_confirmation", second.Steps[1].Status);
        Assert.Contains("تم تسجيل العملية", second.Message);

        var final = await svc.ConfirmAsync(userId, sessionId, second.PendingAction!.ActionId);
        Assert.Equal("success", final.Type);
        Assert.NotNull(final.Steps);
        Assert.All(final.Steps!, s => Assert.Equal("done", s.Status));

        var txCount = await db.Transactions.CountAsync(t => t.OwnerUserId == userId);
        Assert.Equal(2, txCount);
    }

    [Fact]
    public async Task Chain_InstallmentFields_ReachExecution()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, _, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "سارة أحمد", "01212345678", null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        var firstDate = EgyptTime.TodayLocal().AddMonths(1);
        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.CreateTransaction,
                ContactName = "سارة أحمد",
                Amount = 3000m,
                TransactionType = TransactionType.Sale,
                IsInstallment = true,
                InstallmentsCount = 3,
                FirstInstallmentDate = firstDate,
                InstallmentFrequency = InstallmentFrequency.Monthly
            }
        };

        var confirm = await svc.ProcessAsync(userId, sessionId, "بيع لسارة 3000 تقسيط على 3 شهور");
        Assert.Equal("confirmation", confirm.Type);
        Assert.Contains("تقسيط", confirm.Message);
        Assert.Equal(3, confirm.PendingAction!.InstallmentsCount);

        var done = await svc.ConfirmAsync(userId, sessionId, confirm.PendingAction.ActionId);
        Assert.Equal("success", done.Type);

        var installments = await db.Installments.ToListAsync();
        Assert.Equal(3, installments.Count);
        Assert.Equal(3000m, installments.Sum(i => i.Amount));
    }

    // ─── 2) تحقق حواري ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("01012345678", "01012345678")]
    [InlineData("+201012345678", "01012345678")]
    [InlineData("00201112345678", "01112345678")]
    [InlineData("012 1234 5678", "01212345678")]
    [InlineData("٠١٥١٢٣٤٥٦٧٨", "01512345678")]
    [InlineData("0101234567", null)]      // ناقص رقم
    [InlineData("01312345678", null)]     // بادئة مش موبايل مصري
    [InlineData("12345", null)]
    [InlineData("", null)]
    public void EgyptianPhone_NormalizesAndValidates(string input, string? expected)
    {
        Assert.Equal(expected, EgyptianPhone.TryNormalize(input));
    }

    [Fact]
    public async Task UnknownContact_AsksForPhone_ThenBadPhoneAsksAgain_ThenValidPhoneConfirms()
    {
        var db = AssistantServiceTests.CreateDb();
        var (svc, _, gemini, _) = AssistantServiceTests.CreateService(
            contactService: new ContactService(new UnitOfWork(db)),
            existingDb: db);
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.CreateTransaction,
                ContactName = "عميل جديد",
                Amount = 1000m,
                TransactionType = TransactionType.Sale,
                PaymentMethod = PaymentMethod.Deferred
            }
        };

        var ask = await svc.ProcessAsync(userId, sessionId, "بيع لعميل جديد 1000 آجل");
        Assert.Equal("question", ask.Type);
        Assert.Contains("مش موجود", ask.Message);
        Assert.Contains("رقم موبايله", ask.Message);

        // رقم غلط: يسأل تاني ومايكملش
        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { FollowUpType = FollowUpType.FillMissing, PhoneNumber = "12345" }
        };
        var bad = await svc.ProcessAsync(userId, sessionId, "12345");
        Assert.Equal("question", bad.Type);
        Assert.Contains("مش رقم موبايل مصري صحيح", bad.Message);

        // رقم صحيح بصيغة +20: بطاقة تأكيد تشمل إضافة العميل
        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { FollowUpType = FollowUpType.FillMissing, PhoneNumber = "+201012345678" }
        };
        var confirm = await svc.ProcessAsync(userId, sessionId, "+201012345678");
        Assert.Equal("confirmation", confirm.Type);
        Assert.Contains("إضافة عميل جديد", confirm.Message);
        Assert.Contains("01012345678", confirm.Message);

        var done = await svc.ConfirmAsync(userId, sessionId, confirm.PendingAction!.ActionId);
        Assert.Equal("success", done.Type);
        var createdContact = await db.Contacts.FirstOrDefaultAsync(c => c.OwnerUserId == userId);
        Assert.NotNull(createdContact);
        Assert.Equal("01012345678", createdContact!.PhoneNumber);
        Assert.Equal(1, await db.Transactions.CountAsync(t => t.OwnerUserId == userId));
    }

    [Fact]
    public async Task MissingTransactionType_AsksSaleOrPurchase_ThenInstallmentDetails()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, _, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "خالد حسن", "01012345678", null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.CreateTransaction,
                ContactName = "خالد حسن",
                Amount = 4000m,
                IsInstallment = true
                // لا نوع عملية ولا عدد أقساط
            }
        };

        var askType = await svc.ProcessAsync(userId, sessionId, "سجل لخالد 4000 تقسيط");
        Assert.Equal("question", askType.Type);
        Assert.Contains("بيع ولا شراء", askType.Message);

        // الرد القصير «بيع» بيتلقط حتمياً حتى لو Gemini رجّع Unknown
        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.Unknown }
        };
        var askCount = await svc.ProcessAsync(userId, sessionId, "بيع");
        Assert.Equal("question", askCount.Type);
        Assert.Contains("كام قسط", askCount.Message);
    }

    [Fact]
    public async Task Reminder_ContactWithoutValidPhone_DoesNotProceed()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, _, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "منى سعد", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.SendReminder,
                ContactName = "منى سعد"
            }
        };

        var ask = await svc.ProcessAsync(userId, sessionId, "فكر منى بالقسط");
        Assert.Equal("question", ask.Type);
        Assert.Contains("رقم موبايل", ask.Message);
        Assert.Null(ask.PendingAction);
    }

    // ─── 3) مسح الدفتر ─────────────────────────────────────────────────────────

    private class FakeLedgerGemini : IGeminiClient
    {
        public LedgerScanResponse Result { get; set; } = new();

        public Task<ParsedCommand> ParseCommandAsync(
            string text, AssistantContext context, IReadOnlyList<ChatMessageDto> history,
            SessionState? state, CancellationToken cancellationToken = default)
            => Task.FromResult(new ParsedCommand { Intent = AssistantIntent.Unknown });

        public Task<LedgerScanResponse> ScanLedgerAsync(
            byte[] imageBytes, string mimeType, CancellationToken cancellationToken = default)
            => Task.FromResult(Result);
    }

    [Fact]
    public async Task LedgerScan_SanitizesStrictly_AndComputesOverdueInEgyptTime()
    {
        var yesterday = EgyptTime.TodayLocal().AddDays(-1).ToString("yyyy-MM-dd");
        var fake = new FakeLedgerGemini
        {
            Result = new LedgerScanResponse
            {
                Lines = new List<LedgerLineDto>
                {
                    new()
                    {
                        CustomerName = "  أحمد   محمود ",
                        PhoneNumber = "+201012345678",
                        OperationType = "Sale", // بتتطبع sale صغيرة
                        Amount = 2500m,
                        InstallmentsCount = 5,
                        InstallmentAmount = 500m,
                        DueDate = yesterday,
                        Confidence = 1.7, // بره النطاق
                        Note = "  قسط   شهري "
                    },
                    new() { CustomerName = "", Amount = 999m },                 // من غير اسم: يتشال
                    new() { CustomerName = "سارة", PhoneNumber = "123", Amount = -5m, DueDate = "مش تاريخ", Confidence = 0.4, OperationType = "مش معروف" },
                    new() { CustomerName = "منى", Amount = 800m, Confidence = 0.9, OperationType = " شراء " }
                }
            }
        };
        var service = new LedgerScanService(fake, NullLogger<LedgerScanService>.Instance);

        var result = await service.ScanAsync(new byte[] { 1, 2, 3 }, "image/jpeg");

        Assert.Equal(3, result.Lines.Count);
        var first = result.Lines[0];
        Assert.Equal("أحمد محمود", first.CustomerName);
        Assert.Equal("01012345678", first.PhoneNumber);
        Assert.Equal("sale", first.OperationType);
        Assert.True(first.IsOverdue);
        Assert.Equal(1.0, first.Confidence);

        var second = result.Lines[1];
        Assert.Null(second.PhoneNumber);   // رقم غلط ما بيعديش
        Assert.Null(second.Amount);        // مبلغ سالب ما بيعديش
        Assert.Null(second.DueDate);
        Assert.False(second.IsOverdue);
        Assert.Null(second.OperationType); // نوع مش معروف = null، الموبايل يسأل صاحب المحل

        Assert.Equal("purchase", result.Lines[2].OperationType);
    }

    [Theory]
    [InlineData("sale", "sale")]
    [InlineData("Sale", "sale")]
    [InlineData(" purchase ", "purchase")]
    [InlineData("PURCHASE", "purchase")]
    [InlineData("بيع", "sale")]
    [InlineData("شراء", "purchase")]
    [InlineData("sales", null)]
    [InlineData("بيع بالأجل", null)]
    [InlineData("InstallmentCollection", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void LedgerScan_CleanOperationType_StrictWhitelist(string? raw, string? expected)
    {
        Assert.Equal(expected, LedgerScanService.CleanOperationType(raw));
    }

    // ─── 4) الصوت: حدود وكاش ───────────────────────────────────────────────────

    private class FakeSpeechGemini : IGeminiClient
    {
        public int SpeakCalls { get; private set; }

        public Task<ParsedCommand> ParseCommandAsync(
            string text, AssistantContext context, IReadOnlyList<ChatMessageDto> history,
            SessionState? state, CancellationToken cancellationToken = default)
            => Task.FromResult(new ParsedCommand { Intent = AssistantIntent.Unknown });

        public Task<byte[]> SpeakAsync(string text, CancellationToken cancellationToken = default)
        {
            SpeakCalls++;
            return Task.FromResult(new byte[] { 82, 73, 70, 70 }); // RIFF
        }
    }

    [Fact]
    public async Task Speech_DailyLimitAndCache()
    {
        var fake = new FakeSpeechGemini();
        var service = new AssistantSpeechService(
            fake,
            Options.Create(new SpeechOptions { DailyLimitPerUser = 2, MaxTextLength = 500, CacheMinutes = 60 }),
            NullLogger<AssistantSpeechService>.Instance);
        var userId = Guid.NewGuid();
        var unique = Guid.NewGuid().ToString("N")[..8];

        await service.SpeakAsync(userId, $"أهلاً {unique}");
        await service.SpeakAsync(userId, $"أهلاً {unique}"); // كاش — مش بيتحسب ولا بينده Gemini
        Assert.Equal(1, fake.SpeakCalls);

        await service.SpeakAsync(userId, $"تاني {unique}");
        Assert.Equal(2, fake.SpeakCalls);

        // تالت نص جديد = فوق السقف اليومي
        await Assert.ThrowsAsync<TooManyRequestsException>(
            () => service.SpeakAsync(userId, $"تالت {unique}"));

        // الكاش لسه شغال حتى بعد السقف
        var cached = await service.SpeakAsync(userId, $"أهلاً {unique}");
        Assert.NotEmpty(cached);

        await Assert.ThrowsAsync<BadRequestException>(
            () => service.SpeakAsync(userId, new string('أ', 501)));
    }

    // ─── 5) فريق الوكلاء ───────────────────────────────────────────────────────

    [Fact]
    public async Task TeamOverview_FiveAgents_MorningReportAndSettingsDefaultAssistant()
    {
        var db = AssistantServiceTests.CreateDb();
        var (userId, shopId, _) = await SetupAsync(db);

        var contact = Contact.Create(userId, "علي مصطفى", "01012345678", null);
        await db.Contacts.AddAsync(contact);

        var tx = Transaction.Create(
            ownerUserId: userId,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: 1500m,
            transactionDate: DateTime.UtcNow,
            isInstallment: true,
            installmentPlanMode: InstallmentPlanMode.Automatic,
            shopId: shopId,
            partyName: "علي مصطفى",
            paymentMethod: PaymentMethod.Deferred);
        await db.Transactions.AddAsync(tx);
        await db.Installments.AddAsync(
            Installment.CreateSingle(tx.Id, 1, 500m, EgyptTime.TodayLocal().AddDays(-10)));
        await db.Installments.AddAsync(
            Installment.CreateSingle(tx.Id, 2, 500m, EgyptTime.TodayLocal()));
        await db.SaveChangesAsync();

        var team = new TeamService(new UnitOfWork(db));
        var overview = await team.GetOverviewAsync(userId);

        Assert.Equal("assistant", overview.Mode); // الافتراضي مساعد
        Assert.Equal(
            new[] { "manager", "collections", "sales", "support", "accountant" },
            overview.Agents.Select(a => a.Key).ToArray());
        Assert.Equal(500m, overview.MorningReport.OverdueAmount);
        Assert.Equal(500m, overview.MorningReport.DueTodayAmount);
        Assert.Equal("علي مصطفى", overview.MorningReport.TopContactName);

        var collections = await team.GetCollectionsAsync(userId);
        var item = Assert.Single(collections.Items);
        Assert.Equal("firm", item.Stage); // 10 أيام تأخير
        Assert.True(item.HasValidPhone);
        Assert.Contains("علي مصطفى", item.SuggestedMessage);

        var updated = await team.UpdateSettingsAsync(userId, new UpdateAgentSettingsRequest
        {
            Mode = "autopilot",
            MaxPostponeDays = 7,
            MaxDiscountPercent = 5m,
            DoNotContact = new List<string> { "+201012345678" }
        });
        Assert.Equal("autopilot", updated.Mode);
        Assert.Contains("01012345678", updated.DoNotContact);

        // بعد قائمة المنع، الرسالة المقترحة بتمنع التواصل
        var afterBlock = await team.GetCollectionsAsync(userId);
        Assert.True(afterBlock.Items[0].DoNotContact);
    }

    // ─── 6) تيليجرام مقفل ──────────────────────────────────────────────────────

    private class FakeTelegramSender : ITelegramSender
    {
        public int SentCount { get; private set; }

        public Task<bool> SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default)
        {
            SentCount++;
            return Task.FromResult(true);
        }

        public Task<bool> SendApprovalAsync(long chatId, Guid approvalId, string summary, CancellationToken cancellationToken = default)
        {
            SentCount++;
            return Task.FromResult(true);
        }

        public Task<bool> AnswerCallbackAsync(string callbackQueryId, string text, CancellationToken cancellationToken = default)
        {
            SentCount++;
            return Task.FromResult(true);
        }
    }

    private class FakeEmailService : IEmailService
    {
        public Task<bool> SendOtpEmailAsync(string toEmail, string otpCode, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
        public Task<bool> SendInstallmentReminderEmailAsync(string toEmail, string recipientName, string contactName, decimal amount, DateTime dueDate, int daysUntilDue, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
        public Task<bool> SendInstallmentReminderToContactEmailAsync(string toEmail, string contactName, string shopOwnerName, decimal amount, DateTime dueDate, int daysUntilDue, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
        public Task<bool> SendPeriodicReportEmailAsync(string toEmail, string recipientName, int batchNumber, byte[] pdfBytes, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    [Fact]
    public async Task Telegram_DisabledByDefault_WebhookIgnoredAndNothingSent()
    {
        var db = AssistantServiceTests.CreateDb();
        var (userId, _, _) = await SetupAsync(db);
        var sender = new FakeTelegramSender();
        var team = new TeamService(new UnitOfWork(db));
        var telegramOptions = Options.Create(new TelegramOptions { Enabled = false, BotToken = "" });
        var customerReminders = new CustomerReminderService(
            new UnitOfWork(db), sender, new FakeEmailService(), telegramOptions,
            NullLogger<CustomerReminderService>.Instance);
        var telegram = new TelegramService(
            new UnitOfWork(db),
            team,
            customerReminders,
            sender,
            telegramOptions,
            NullLogger<TelegramService>.Instance);

        Assert.False(telegram.IsEnabled);

        var result = await telegram.HandleWebhookAsync(
            """{"message":{"chat":{"id":123},"text":"/today"}}""");
        Assert.False(result.Handled);
        Assert.Equal("disabled", result.Action);
        Assert.Equal(0, sender.SentCount);

        await Assert.ThrowsAsync<BadRequestException>(() => telegram.CreateLinkCodeAsync(userId));

        // طلب موافقة بيتسجل محلياً بس مش بيتبعت
        var approval = await telegram.CreateApprovalAsync(
            userId, new CreateAgentApprovalRequest { Summary = "تأجيل قسط علي 7 أيام" });
        Assert.False(approval.SentToTelegram);
        Assert.Equal(0, sender.SentCount);
        Assert.Equal(1, await db.AgentApprovals.CountAsync());
    }
}
