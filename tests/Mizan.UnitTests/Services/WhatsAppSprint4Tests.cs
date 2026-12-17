using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Reports;
using Mizan.Application.DTOs.WhatsApp;
using Mizan.Application.Helpers;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Time;
using Mizan.Infrastructure.Persistence;
using Mizan.Infrastructure.Services.WhatsApp;
using Xunit;

namespace Mizan.UnitTests.Services;

/// <summary>
/// Sprint 4: WhatsApp API مقفل افتراضياً، OptIn شرط، سقف يومي،
/// Webhook توقيع/رد/إيقاف، تقرير شهري ورسم مقترح، وكشف شذوذ.
/// لا إرسال فعلي في أي اختبار (fake sender / counting handler).
/// </summary>
public class WhatsAppSprint4Tests
{
    // ───────────────────────── Helpers ─────────────────────────

    private static MizanDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<MizanDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new MizanDbContext(options);
    }

    private static async Task<(User User, Shop Shop)> SeedOwnerAsync(MizanDbContext db, string email)
    {
        var user = User.Create(email, "نادر", "عوني", "shop_owner");
        var shop = Shop.Create(user.Id, "محل ميزان");
        db.Set<User>().Add(user);
        db.Set<Shop>().Add(shop);
        await db.SaveChangesAsync();
        return (user, shop);
    }

    private static async Task<Contact> SeedContactAsync(
        MizanDbContext db, User user, string name, string phone, bool optIn = false, bool vip = false)
    {
        var contact = Contact.Create(user.Id, name, phone, null);
        if (optIn)
            contact.SetWhatsAppOptIn(true);
        if (vip)
            contact.SetVip(true);
        db.Set<Contact>().Add(contact);
        await db.SaveChangesAsync();
        return contact;
    }

    private static async Task<Installment> SeedInstallmentAsync(
        MizanDbContext db, User user, Shop shop, Contact contact, decimal amount, DateTime dueDateLocal)
    {
        var transaction = Transaction.Create(
            ownerUserId: user.Id,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: amount,
            transactionDate: DateTime.UtcNow.Date,
            isInstallment: true,
            installmentPlanMode: InstallmentPlanMode.Automatic,
            shopId: shop.Id,
            partyName: contact.Name);
        var installment = Installment.CreateSingle(transaction.Id, 1, amount, dueDateLocal);

        db.Set<Transaction>().Add(transaction);
        db.Set<Installment>().Add(installment);
        await db.SaveChangesAsync();
        return installment;
    }

    private static void SetPaidAt(Installment installment, DateTime paidAtUtc)
    {
        if (installment.Status != InstallmentStatus.Paid)
            installment.MarkAsPaid();
        typeof(Installment).GetProperty(nameof(Installment.PaidAt))!
            .GetSetMethod(nonPublic: true)!
            .Invoke(installment, new object[] { paidAtUtc });
    }

    private static WhatsAppApiOptions EnabledOptions(int dailyCap = 50) => new()
    {
        Enabled = true,
        PhoneNumberId = "1234567890",
        AccessToken = "test-token-not-real",
        TemplateName = "installment_reminder",
        TemplateLanguage = "ar_EG",
        VerifyToken = "verify-secret",
        AppSecret = "app-secret",
        DailyMessageCapPerOwner = dailyCap
    };

    private sealed class FakeWhatsAppSender : IWhatsAppSender
    {
        public bool IsConfigured { get; set; } = true;
        public List<WhatsAppTemplateMessage> Messages { get; } = new();

        public Task<WhatsAppSendResult> SendTemplateAsync(
            WhatsAppTemplateMessage message,
            CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            return Task.FromResult(new WhatsAppSendResult(
                true, $"wamid.fake-{Messages.Count}", null));
        }
    }

    private sealed class FakePushNotificationService : IPushNotificationService
    {
        public int SentCount { get; private set; }

        public Task<PushSendResult> SendToUserAsync(Guid userId, PushMessage message, CancellationToken ct = default)
        {
            SentCount++;
            return Task.FromResult(new PushSendResult(1, 1, 0));
        }

        public Task<IReadOnlyList<string>> SendDebugVariantsAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class CountingHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        public int CallCount { get; private set; }
        public string? LastRequestUri { get; private set; }
        public string? LastAuthorization { get; private set; }
        public string? LastBody { get; private set; }

        public CountingHttpMessageHandler(string responseJson)
        {
            _responseJson = responseJson;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequestUri = request.RequestUri?.ToString();
            LastAuthorization = request.Headers.Authorization?.ToString();
            LastBody = request.Content == null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
            };
        }
    }

    private static WhatsAppAutoReminderService CreateAutoService(
        MizanDbContext db, FakeWhatsAppSender sender, WhatsAppApiOptions options)
        => new(
            new UnitOfWork(db),
            sender,
            Options.Create(options),
            NullLogger<WhatsAppAutoReminderService>.Instance);

    // ───────────────────────── Sender: مقفل افتراضياً ─────────────────────────

    [Fact]
    public async Task Sender_DisabledByDefault_DoesNotCallNetwork()
    {
        var handler = new CountingHttpMessageHandler("{}");
        var sender = new WhatsAppCloudApiSender(
            new HttpClient(handler),
            Options.Create(new WhatsAppApiOptions()),
            NullLogger<WhatsAppCloudApiSender>.Instance);

        var result = await sender.SendTemplateAsync(new WhatsAppTemplateMessage(
            "201012345678", "أحمد", 500m, EgyptTime.TodayLocal(), "due_today"));

        Assert.False(sender.IsConfigured);
        Assert.False(result.Success);
        Assert.Equal("not_configured", result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Sender_EnabledButMissingConfig_DoesNotCallNetwork()
    {
        var handler = new CountingHttpMessageHandler("{}");
        var options = EnabledOptions();
        options.AccessToken = string.Empty;
        var sender = new WhatsAppCloudApiSender(
            new HttpClient(handler),
            Options.Create(options),
            NullLogger<WhatsAppCloudApiSender>.Instance);

        var result = await sender.SendTemplateAsync(new WhatsAppTemplateMessage(
            "201012345678", "أحمد", 500m, EgyptTime.TodayLocal(), "due_today"));

        Assert.False(result.Success);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Sender_Configured_SendsTemplateAndReturnsProviderId()
    {
        var handler = new CountingHttpMessageHandler(
            """{"messages":[{"id":"wamid.test-1"}]}""");
        var sender = new WhatsAppCloudApiSender(
            new HttpClient(handler),
            Options.Create(EnabledOptions()),
            NullLogger<WhatsAppCloudApiSender>.Instance);

        var result = await sender.SendTemplateAsync(new WhatsAppTemplateMessage(
            "201012345678", "أحمد محمد", 1500m, new DateTime(2026, 12, 20), "due_today"));

        Assert.True(result.Success);
        Assert.Equal("wamid.test-1", result.ProviderMessageId);
        Assert.Equal(1, handler.CallCount);
        Assert.Contains("1234567890/messages", handler.LastRequestUri);
        Assert.Contains("installment_reminder", handler.LastBody);
        Assert.Contains("ar_EG", handler.LastBody);
        Assert.Contains("201012345678", handler.LastBody);
        // متغير المبلغ منسق بفواصل آلاف، والتاريخ عربي مش ISO
        Assert.Contains("1,500", handler.LastBody);
        Assert.DoesNotContain("2026-12-20", handler.LastBody);
    }

    // ───────────────────────── Auto service ─────────────────────────

    [Fact]
    public async Task AutoService_Disabled_SendsNothingAndCreatesNothing()
    {
        var db = CreateDb();
        var (user, shop) = await SeedOwnerAsync(db, "wa-disabled@example.com");
        var contact = await SeedContactAsync(db, user, "أحمد محمد", "01012345678", optIn: true);
        await SeedInstallmentAsync(db, user, shop, contact, 500m, EgyptTime.TodayLocal());

        var sender = new FakeWhatsAppSender();
        var service = CreateAutoService(db, sender, new WhatsAppApiOptions { Enabled = false });

        int sent = await service.SendDueRemindersAsync();

        Assert.Equal(0, sent);
        Assert.Empty(sender.Messages);
        Assert.Empty(await db.Set<OutboundReminder>().ToListAsync());
    }

    [Fact]
    public async Task AutoService_OptInRequired_OnlyOptedInContactGetsMessage()
    {
        var db = CreateDb();
        var (user, shop) = await SeedOwnerAsync(db, "wa-optin@example.com");
        var optedIn = await SeedContactAsync(db, user, "أحمد محمد", "01012345678", optIn: true);
        var notOptedIn = await SeedContactAsync(db, user, "محمود علي", "01098765432", optIn: false);
        await SeedInstallmentAsync(db, user, shop, optedIn, 500m, EgyptTime.TodayLocal());
        await SeedInstallmentAsync(db, user, shop, notOptedIn, 700m, EgyptTime.TodayLocal());

        var sender = new FakeWhatsAppSender();
        var service = CreateAutoService(db, sender, EnabledOptions());

        int sent = await service.SendDueRemindersAsync();

        Assert.Equal(1, sent);
        Assert.Single(sender.Messages);
        Assert.Equal("201012345678", sender.Messages[0].ToPhoneDigits);
        var reminders = await db.Set<OutboundReminder>().ToListAsync();
        Assert.Single(reminders);
        Assert.Equal(optedIn.Id, reminders[0].ContactId);
        Assert.Equal(OutboundReminderStatus.Sent, reminders[0].Status);
        Assert.Equal("wamid.fake-1", reminders[0].ProviderMessageId);
    }

    [Fact]
    public async Task AutoService_DailyCapRespected()
    {
        var db = CreateDb();
        var (user, shop) = await SeedOwnerAsync(db, "wa-cap@example.com");
        var names = new[] { "أحمد محمد", "محمود علي", "سعيد حسن" };
        for (int i = 0; i < 3; i++)
        {
            var contact = await SeedContactAsync(
                db, user, names[i], $"0101234567{i}", optIn: true);
            await SeedInstallmentAsync(db, user, shop, contact, 100m, EgyptTime.TodayLocal());
        }

        var sender = new FakeWhatsAppSender();
        var service = CreateAutoService(db, sender, EnabledOptions(dailyCap: 2));

        int sent = await service.SendDueRemindersAsync();

        Assert.Equal(2, sent);
        Assert.Equal(2, sender.Messages.Count);
    }

    [Fact]
    public async Task AutoService_PaidOrRepliedInstallment_NotSent()
    {
        var db = CreateDb();
        var (user, shop) = await SeedOwnerAsync(db, "wa-stop@example.com");
        var contact = await SeedContactAsync(db, user, "أحمد محمد", "01012345678", optIn: true);
        var today = EgyptTime.TodayLocal();

        // قسط اتدفع: لا إرسال
        var paid = await SeedInstallmentAsync(db, user, shop, contact, 500m, today);
        paid.MarkAsPaid();
        await db.SaveChangesAsync();

        // قسط العميل رد على تذكيره قبل كده: السلسلة واقفة
        var replied = await SeedInstallmentAsync(db, user, shop, contact, 700m, today.AddDays(-2));
        var previous = OutboundReminder.Create(
            user.Id, shop.Id, contact.Id, replied.Id,
            ReminderChannel.WhatsAppApi, "due_today", "رسالة سابقة");
        previous.MarkSent(providerMessageId: "wamid.old");
        previous.MarkReplied();
        db.Set<OutboundReminder>().Add(previous);
        await db.SaveChangesAsync();

        var sender = new FakeWhatsAppSender();
        var service = CreateAutoService(db, sender, EnabledOptions());

        int sent = await service.SendDueRemindersAsync();

        Assert.Equal(0, sent);
        Assert.Empty(sender.Messages);
    }

    // ───────────────────────── Webhook ─────────────────────────

    [Fact]
    public void WebhookSignature_ValidAndInvalid()
    {
        const string body = """{"entry":[]}""";
        const string secret = "app-secret";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var signature = "sha256=" + Convert.ToHexString(
            hmac.ComputeHash(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

        Assert.True(WhatsAppWebhookSignature.IsValid(body, signature, secret));
        Assert.False(WhatsAppWebhookSignature.IsValid(body, "sha256=deadbeef", secret));
        Assert.False(WhatsAppWebhookSignature.IsValid(body, null, secret));
        // من غير AppSecret مضبوط: التحقق يمر حسب قرار المنتج (مع تحذير في اللوج)
        Assert.True(WhatsAppWebhookSignature.IsValid(body, null, string.Empty));

        Assert.True(WhatsAppWebhookSignature.VerifyTokenMatches("verify-secret", "verify-secret"));
        Assert.False(WhatsAppWebhookSignature.VerifyTokenMatches("wrong", "verify-secret"));
        Assert.False(WhatsAppWebhookSignature.VerifyTokenMatches("verify-secret", string.Empty));
    }

    private static async Task<(User User, Shop Shop, Contact Contact, Installment Installment, OutboundReminder Reminder)>
        SeedSentApiReminderAsync(MizanDbContext db, string email)
    {
        var (user, shop) = await SeedOwnerAsync(db, email);
        var contact = await SeedContactAsync(db, user, "أحمد محمد", "01012345678", optIn: true);
        var installment = await SeedInstallmentAsync(
            db, user, shop, contact, 500m, EgyptTime.TodayLocal());
        var reminder = OutboundReminder.Create(
            user.Id, shop.Id, contact.Id, installment.Id,
            ReminderChannel.WhatsAppApi, "due_today", "رسالة تذكير");
        reminder.MarkSent(providerMessageId: "wamid.123");
        db.Set<OutboundReminder>().Add(reminder);
        await db.SaveChangesAsync();
        return (user, shop, contact, installment, reminder);
    }

    [Fact]
    public async Task Webhook_DeliveredStatus_MarksDelivered()
    {
        var db = CreateDb();
        var (_, _, _, _, reminder) = await SeedSentApiReminderAsync(db, "wa-delivered@example.com");
        var service = new WhatsAppWebhookService(
            new UnitOfWork(db), new FakePushNotificationService(),
            NullLogger<WhatsAppWebhookService>.Instance);

        var payload = """
        {"entry":[{"changes":[{"value":{"statuses":[
          {"id":"wamid.123","status":"delivered","timestamp":"1766000000"}
        ]}}]}]}
        """;

        var result = await service.HandleAsync(payload);

        Assert.Equal(1, result.StatusesProcessed);
        var updated = await db.Set<OutboundReminder>().SingleAsync(r => r.Id == reminder.Id);
        Assert.Equal(OutboundReminderStatus.Delivered, updated.Status);
        Assert.NotNull(updated.DeliveredAt);
    }

    [Fact]
    public async Task Webhook_PaidReply_NotifiesOwnerWithoutMarkingInstallmentPaid()
    {
        var db = CreateDb();
        var (user, shop, contact, installment, reminder) =
            await SeedSentApiReminderAsync(db, "wa-paid@example.com");

        // تذكير يدوي منتظر لنفس القسط يجب أن يقف عند الرد
        var queuedManual = OutboundReminder.Create(
            user.Id, shop.Id, contact.Id, installment.Id,
            ReminderChannel.WhatsAppManual, "overdue", "رسالة يدوية");
        db.Set<OutboundReminder>().Add(queuedManual);
        await db.SaveChangesAsync();

        var push = new FakePushNotificationService();
        var service = new WhatsAppWebhookService(
            new UnitOfWork(db), push, NullLogger<WhatsAppWebhookService>.Instance);

        var payload = """
        {"entry":[{"changes":[{"value":{"messages":[
          {"from":"201012345678","id":"wamid.reply-1","timestamp":"1766000000",
           "type":"text","text":{"body":"دفعت القسط"}}
        ]}}]}]}
        """;

        var result = await service.HandleAsync(payload);

        Assert.Equal(1, result.RepliesProcessed);
        Assert.Equal(0, result.OptOutsProcessed);

        var updatedReminder = await db.Set<OutboundReminder>().SingleAsync(r => r.Id == reminder.Id);
        Assert.Equal(OutboundReminderStatus.Replied, updatedReminder.Status);
        Assert.NotNull(updatedReminder.RepliedAt);

        var updatedInstallment = await db.Set<Installment>().SingleAsync(i => i.Id == installment.Id);
        Assert.Equal(InstallmentStatus.Pending, updatedInstallment.Status);

        var updatedQueued = await db.Set<OutboundReminder>().SingleAsync(r => r.Id == queuedManual.Id);
        Assert.Equal(OutboundReminderStatus.Cancelled, updatedQueued.Status);

        var notifications = await db.Set<Notification>().ToListAsync();
        Assert.Single(notifications);
        Assert.Equal(NotificationType.WhatsAppReply, notifications[0].Type);
        Assert.Equal(1, push.SentCount);
    }

    [Fact]
    public async Task Webhook_StopReply_OptOutAndCancelsQueued()
    {
        var db = CreateDb();
        var (user, shop, contact, _, _) = await SeedSentApiReminderAsync(db, "wa-stop-reply@example.com");

        var otherInstallment = await SeedInstallmentAsync(
            db, user, shop, contact, 300m, EgyptTime.TodayLocal().AddDays(2));
        var queued = OutboundReminder.Create(
            user.Id, shop.Id, contact.Id, otherInstallment.Id,
            ReminderChannel.WhatsAppApi, "upcoming", "رسالة قادمة");
        db.Set<OutboundReminder>().Add(queued);
        await db.SaveChangesAsync();

        var service = new WhatsAppWebhookService(
            new UnitOfWork(db), new FakePushNotificationService(),
            NullLogger<WhatsAppWebhookService>.Instance);

        var payload = """
        {"entry":[{"changes":[{"value":{"messages":[
          {"from":"201012345678","id":"wamid.reply-2","timestamp":"1766000000",
           "type":"text","text":{"body":"إيقاف"}}
        ]}}]}]}
        """;

        var result = await service.HandleAsync(payload);

        Assert.Equal(1, result.OptOutsProcessed);
        var updatedContact = await db.Set<Contact>().SingleAsync(c => c.Id == contact.Id);
        Assert.False(updatedContact.WhatsAppOptIn);
        var updatedQueued = await db.Set<OutboundReminder>().SingleAsync(r => r.Id == queued.Id);
        Assert.Equal(OutboundReminderStatus.Cancelled, updatedQueued.Status);
    }

    // ───────────────────────── Monthly report + fee ─────────────────────────

    [Fact]
    public void CalculateSuggestedFee_PercentAndCap()
    {
        Assert.Equal(0m, ResultsReportService.CalculateSuggestedFee(10000m, 0m, 0m));
        Assert.Equal(0m, ResultsReportService.CalculateSuggestedFee(0m, 3m, 0m));
        Assert.Equal(300m, ResultsReportService.CalculateSuggestedFee(10000m, 3m, 0m));
        Assert.Equal(200m, ResultsReportService.CalculateSuggestedFee(10000m, 3m, 200m));
    }

    [Fact]
    public async Task MonthlyReport_CollectedAfterReminderAndSuggestedFeeWithCap()
    {
        var db = CreateDb();
        var (user, shop) = await SeedOwnerAsync(db, "wa-monthly@example.com");
        var contact = await SeedContactAsync(db, user, "أحمد محمد", "01012345678", optIn: true);

        var today = EgyptTime.TodayLocal();
        var monthStartLocal = new DateTime(today.Year, today.Month, 1);
        var (monthStartUtc, _) = EgyptTime.LocalDateRangeToUtc(monthStartLocal, monthStartLocal);

        // قسط اتحصّل بعد تذكير داخل الشهر
        var collected = await SeedInstallmentAsync(
            db, user, shop, contact, 500m, monthStartLocal.AddDays(2));
        var reminder = OutboundReminder.Create(
            user.Id, shop.Id, contact.Id, collected.Id,
            ReminderChannel.WhatsAppApi, "due_today", "رسالة");
        reminder.MarkSent(monthStartUtc.AddDays(2), "wamid.monthly");
        db.Set<OutboundReminder>().Add(reminder);
        SetPaidAt(collected, monthStartUtc.AddDays(3));

        // قسط متأخر من قبل الشهر ولسه ما اتدفعش
        await SeedInstallmentAsync(db, user, shop, contact, 300m, monthStartLocal.AddDays(-5));

        // قسط كان مستحق قبل الشهر واتدفع قبل بدايته
        var paidBefore = await SeedInstallmentAsync(
            db, user, shop, contact, 700m, monthStartLocal.AddDays(-10));
        SetPaidAt(paidBefore, monthStartUtc.AddDays(-9));
        await db.SaveChangesAsync();

        var service = new ResultsReportService(
            new UnitOfWork(db),
            Options.Create(new ResultsBillingOptions { FeePercent = 10m, FeeCapMonthly = 40m }));

        var result = await service.GetMonthlyResultsAsync(user.Id, today.Year, today.Month);

        Assert.Equal(1, result.RemindersSent);
        Assert.Equal(1, result.InstallmentsPaidAfterReminder);
        Assert.Equal(500m, result.CollectedAfterReminder);
        Assert.Equal(40m, result.SuggestedFee); // 10% من 500 = 50، بس السقف 40
        Assert.Equal(1, result.OverdueCountAtMonthStart);
        Assert.Equal(300m, result.OverdueAmountAtMonthStart);
        Assert.Equal(0.3m, result.OverdueRatioAtMonthStart);
        Assert.Equal(300m, result.OverdueAmountAtMonthEnd);
        Assert.Equal(result.OverdueCountAtMonthEnd, result.OverdueCount);
        Assert.Equal(result.OverdueAmountAtMonthEnd, result.OverdueAmount);
    }

    // ───────────────────────── Anomaly ─────────────────────────

    [Fact]
    public async Task Anomaly_DetectsLateVsPatternSalesDropAndVipAbsent()
    {
        var db = CreateDb();
        var (user, shop) = await SeedOwnerAsync(db, "wa-anomaly@example.com");
        var today = EgyptTime.TodayLocal();

        // عميل ملتزم عادة واتأخر عن نمطه
        var regular = await SeedContactAsync(db, user, "أحمد محمد", "01012345678");
        foreach (int daysAgo in new[] { 30, 20, 10 })
        {
            var paid = await SeedInstallmentAsync(
                db, user, shop, regular, 100m, today.AddDays(-daysAgo));
            SetPaidAt(paid, today.AddDays(-daysAgo + 1));
        }
        await SeedInstallmentAsync(db, user, shop, regular, 400m, today.AddDays(-8));
        await db.SaveChangesAsync();

        // مبيعات نازلة: 2000 الأسبوع اللي فات، 500 الأسبوع ده
        db.Set<Transaction>().Add(Transaction.Create(
            user.Id, null, TransactionType.Sale, 2000m, today.AddDays(-10), partyName: "بيع قديم"));
        db.Set<Transaction>().Add(Transaction.Create(
            user.Id, null, TransactionType.Sale, 500m, today.AddDays(-2), partyName: "بيع جديد"));

        // عميل VIP غايب من 40 يوم
        var vip = await SeedContactAsync(db, user, "عميل مميز", "01055555555", vip: true);
        db.Set<Transaction>().Add(Transaction.Create(
            user.Id, vip.Id, TransactionType.Sale, 100m, today.AddDays(-40),
            shopId: shop.Id, partyName: vip.Name));
        await db.SaveChangesAsync();

        var service = new AnomalyDetectionService(new UnitOfWork(db));
        var anomalies = await service.GetAnomaliesAsync(user.Id);

        Assert.Contains(anomalies, a => a.Type == "late_vs_pattern");
        Assert.Contains(anomalies, a => a.Type == "sales_drop");
        Assert.Contains(anomalies, a => a.Type == "vip_absent");

        var late = anomalies.Single(a => a.Type == "late_vs_pattern");
        Assert.Contains("أحمد محمد متأخر 8 أيام عن 400 جنيه", late.Title);
        Assert.Contains("كلّم أحمد محمد النهاردة", late.Message);

        var drop = anomalies.Single(a => a.Type == "sales_drop");
        Assert.Contains("مبيعات آخر 7 أيام 1,200 جنيه، نازلة 40%", drop.Title);
        Assert.Contains("2,000 جنيه", drop.Message);

        var vipAnomaly = anomalies.Single(a => a.Type == "vip_absent");
        Assert.Contains("عميل مميز ماجاش من 40 يوم", vipAnomaly.Title);
        Assert.Contains("آخر تعامل معاه كان", vipAnomaly.Message);
        Assert.Contains("كلّم عميل مميز النهاردة", vipAnomaly.Message);
    }

    // ───────────────────────── Entity transitions ─────────────────────────

    [Fact]
    public void OutboundReminder_DeliveredRepliedFailedTransitions()
    {
        var reminder = OutboundReminder.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ReminderChannel.WhatsAppApi, "due_today", "رسالة");

        Assert.Throws<DomainException>(() => reminder.MarkDelivered());
        Assert.Throws<DomainException>(() => reminder.MarkReplied());

        reminder.MarkSent(providerMessageId: "wamid.1");
        Assert.Equal("wamid.1", reminder.ProviderMessageId);

        reminder.MarkDelivered();
        Assert.Equal(OutboundReminderStatus.Delivered, reminder.Status);
        Assert.NotNull(reminder.DeliveredAt);

        reminder.MarkReplied();
        Assert.Equal(OutboundReminderStatus.Replied, reminder.Status);
        Assert.NotNull(reminder.RepliedAt);

        // التكرار لا يغيّر الحالة
        reminder.MarkDelivered();
        reminder.MarkReplied();
        Assert.Equal(OutboundReminderStatus.Replied, reminder.Status);

        var failed = OutboundReminder.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ReminderChannel.WhatsAppApi, "due_today", "رسالة");
        failed.MarkFailed("provider_131026");
        Assert.Equal(OutboundReminderStatus.Failed, failed.Status);
        Assert.Equal("provider_131026", failed.FailureReason);
    }
}
