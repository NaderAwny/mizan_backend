using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Team;
using Mizan.Application.DTOs.Telegram;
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
/// اختبارات قناة تذكير عملاء التحصيل (تيليجرام + إيميل):
/// منع من غير رقم/ربط/موافقة، توكن deep link مرة واحدة ومنتهي، STOP،
/// إيميل fallback، تأكيد وضع المساعد وحدود الطيار الآلي، وسجل الإرسال.
/// كلها InMemory + Fakes — مفيش شبكة ولا قاعدة حقيقية.
/// </summary>
public class CustomerReminderTests
{
    private class FakeTelegramSender : ITelegramSender
    {
        public List<(long ChatId, string Text)> Messages { get; } = new();
        public bool Result { get; set; } = true;

        public Task<bool> SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default)
        {
            Messages.Add((chatId, text));
            return Task.FromResult(Result);
        }

        public Task<bool> SendApprovalAsync(long chatId, Guid approvalId, string summary, CancellationToken cancellationToken = default)
            => Task.FromResult(Result);

        public Task<bool> AnswerCallbackAsync(string callbackQueryId, string text, CancellationToken cancellationToken = default)
            => Task.FromResult(Result);
    }

    private class FakeEmailService : IEmailService
    {
        public List<(string To, decimal Amount, int DaysUntilDue)> ContactReminders { get; } = new();
        public bool Result { get; set; } = true;

        public Task<bool> SendOtpEmailAsync(string toEmail, string otpCode, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<bool> SendInstallmentReminderEmailAsync(string toEmail, string recipientName, string contactName, decimal amount, DateTime dueDate, int daysUntilDue, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<bool> SendInstallmentReminderToContactEmailAsync(string toEmail, string contactName, string shopOwnerName, decimal amount, DateTime dueDate, int daysUntilDue, CancellationToken cancellationToken = default)
        {
            ContactReminders.Add((toEmail, amount, daysUntilDue));
            return Task.FromResult(Result);
        }

        public Task<bool> SendPeriodicReportEmailAsync(string toEmail, string recipientName, int batchNumber, byte[] pdfBytes, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    private record Fixture(
        MizanDbContext Db,
        Guid UserId,
        Guid ShopId,
        CustomerReminderService Reminders,
        TelegramService Telegram,
        FakeTelegramSender Sender,
        FakeEmailService Email);

    private static async Task<Fixture> CreateFixtureAsync(
        bool telegramEnabled = true, string botUsername = "MizanBot")
    {
        var db = AssistantServiceTests.CreateDb();
        var user = User.Create($"owner_{Guid.NewGuid():N}@test.com", "Test", "Owner");
        var shop = Shop.Create(user.Id, "محل النور");
        await db.Users.AddAsync(user);
        await db.Shops.AddAsync(shop);
        await db.SaveChangesAsync();

        var sender = new FakeTelegramSender();
        var email = new FakeEmailService();
        var options = Options.Create(new TelegramOptions
        {
            Enabled = telegramEnabled,
            BotToken = telegramEnabled ? "test-token" : "",
            BotUsername = botUsername,
            CustomerLinkTokenDays = 7
        });
        var reminders = new CustomerReminderService(
            new UnitOfWork(db), sender, email, options,
            NullLogger<CustomerReminderService>.Instance);
        var telegram = new TelegramService(
            new UnitOfWork(db), new TeamService(new UnitOfWork(db)), reminders,
            sender, options, NullLogger<TelegramService>.Instance);

        return new Fixture(db, user.Id, shop.Id, reminders, telegram, sender, email);
    }

    private static async Task<Contact> AddContactAsync(
        Fixture f, string name, string? phone, string? email = null)
    {
        var contact = Contact.Create(f.UserId, name, phone, null);
        if (email != null)
            contact.SetContactEmail(email);
        await f.Db.Contacts.AddAsync(contact);
        await f.Db.SaveChangesAsync();
        return contact;
    }

    private static async Task<Installment> AddInstallmentAsync(
        Fixture f, Contact contact, decimal amount = 500m, int dueDaysOffset = -5)
    {
        var tx = Transaction.Create(
            ownerUserId: f.UserId,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: amount * 3,
            transactionDate: DateTime.UtcNow,
            isInstallment: true,
            installmentPlanMode: InstallmentPlanMode.Automatic,
            shopId: f.ShopId,
            partyName: contact.Name,
            paymentMethod: PaymentMethod.Deferred);
        await f.Db.Transactions.AddAsync(tx);
        var installment = Installment.CreateSingle(
            tx.Id, 1, amount, EgyptTime.TodayLocal().AddDays(dueDaysOffset));
        await f.Db.Installments.AddAsync(installment);
        await f.Db.SaveChangesAsync();
        return installment;
    }

    private static async Task LinkCustomerAsync(Fixture f, Contact contact, long chatId = 555)
    {
        await f.Db.ContactTelegramLinks.AddAsync(
            ContactTelegramLink.Create(f.UserId, contact.Id, chatId, "customer"));
        await f.Db.SaveChangesAsync();
    }

    private static async Task SetModeAsync(
        Fixture f, AgentMode mode, List<string>? doNotContact = null)
    {
        var settings = AgentSettings.CreateDefault(f.UserId);
        settings.Update(mode, 7, 5m,
            System.Text.Json.JsonSerializer.Serialize(doNotContact ?? new List<string>()));
        await f.Db.AgentSettings.AddAsync(settings);
        await f.Db.SaveChangesAsync();
    }

    private static string WebhookJson(long chatId, string text) =>
        "{\"message\":{\"chat\":{\"id\":" + chatId + "},\"from\":{\"username\":\"customer\"},\"text\":\"" + text + "\"}}";

    // ─── 1) توليد لينك الربط ─────────────────────────────────────────────────

    [Fact]
    public async Task CreateLink_ValidPhone_ReturnsDeepLinkAndQr_StoresHashOnly_RevokesPrevious()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "+201012345678");

        var first = await f.Reminders.CreateCustomerLinkAsync(f.UserId, contact.Id);
        Assert.StartsWith("https://t.me/MizanBot?start=c_", first.DeepLink);
        Assert.Equal(first.DeepLink, first.QrPayload);
        Assert.Equal("01012345678", first.PhoneNumber);
        Assert.True(first.ExpiresAt > DateTime.UtcNow.AddDays(6));

        var stored = await f.Db.ContactTelegramLinkTokens.SingleAsync();
        Assert.NotEqual(first.Token, stored.TokenHash);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(first.Token))),
            stored.TokenHash);

        // توكن جديد بيلغي اللي قبله
        var second = await f.Reminders.CreateCustomerLinkAsync(f.UserId, contact.Id);
        var tokens = await f.Db.ContactTelegramLinkTokens.ToListAsync();
        Assert.Equal(2, tokens.Count);
        Assert.NotNull(tokens.Single(t => t.Id == stored.Id).RevokedAt);
        Assert.NotEqual(first.Token, second.Token);
    }

    [Fact]
    public async Task CreateLink_NoPhoneOrInvalidPhone_Refused()
    {
        var f = await CreateFixtureAsync();
        var noPhone = await AddContactAsync(f, "منى سعد", null);
        var badPhone = await AddContactAsync(f, "خالد حسن", "01312345678");

        var ex1 = await Assert.ThrowsAsync<BadRequestException>(
            () => f.Reminders.CreateCustomerLinkAsync(f.UserId, noPhone.Id));
        Assert.Contains("مش حاطط رقم موبايل", ex1.Message);

        var ex2 = await Assert.ThrowsAsync<BadRequestException>(
            () => f.Reminders.CreateCustomerLinkAsync(f.UserId, badPhone.Id));
        Assert.Contains("مش رقم موبايل مصري صحيح", ex2.Message);
        Assert.Equal(0, await f.Db.ContactTelegramLinkTokens.CountAsync());
    }

    [Fact]
    public async Task CreateLink_TelegramDisabledOrBotUsernameMissing_Refused()
    {
        var disabled = await CreateFixtureAsync(telegramEnabled: false);
        var contact1 = await AddContactAsync(disabled, "أحمد محمود", "01012345678");
        await Assert.ThrowsAsync<BadRequestException>(
            () => disabled.Reminders.CreateCustomerLinkAsync(disabled.UserId, contact1.Id));

        var noUsername = await CreateFixtureAsync(botUsername: "");
        var contact2 = await AddContactAsync(noUsername, "أحمد محمود", "01012345678");
        var ex = await Assert.ThrowsAsync<BadRequestException>(
            () => noUsername.Reminders.CreateCustomerLinkAsync(noUsername.UserId, contact2.Id));
        Assert.Contains("BotUsername", ex.Message);
    }

    // ─── 2) ربط العميل من الـ webhook: مرة واحدة، انتهاء، STOP ───────────────

    [Fact]
    public async Task Webhook_CustomerStart_LinksWithConsent_TokenCannotBeReused()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678");
        var link = await f.Reminders.CreateCustomerLinkAsync(f.UserId, contact.Id);

        var result = await f.Telegram.HandleWebhookAsync(WebhookJson(555, "/start " + link.Token));
        Assert.True(result.Handled);
        Assert.Equal("customer_linked", result.Action);

        var status = await f.Reminders.GetCustomerChannelStatusAsync(f.UserId, contact.Id);
        Assert.True(status.IsTelegramLinked);
        Assert.True(status.ConsentActive);
        Assert.NotNull(status.ConsentGrantedAt);
        Assert.True(status.CanSendTelegram);
        // ربط العميل مش ربط صاحب محل
        Assert.Equal(0, await f.Db.TelegramLinks.CountAsync());
        Assert.Contains(f.Sender.Messages, m => m.ChatId == 555 && m.Text.Contains("STOP"));

        // نفس التوكن من محادثة تانية: مرفوض والربط الأصلي ما يتغيرش
        var reuse = await f.Telegram.HandleWebhookAsync(WebhookJson(777, "/start " + link.Token));
        Assert.Equal("customer_link_invalid", reuse.Action);
        var stored = await f.Db.ContactTelegramLinks.SingleAsync();
        Assert.Equal(555, stored.ChatId);
    }

    [Fact]
    public async Task Webhook_ExpiredCustomerToken_Rejected()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678");

        const string token = "c_expiredtokenexpiredtokenexpired12";
        await f.Db.ContactTelegramLinkTokens.AddAsync(ContactTelegramLinkToken.Create(
            f.UserId, contact.Id,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))),
            DateTime.UtcNow.AddDays(-1)));
        await f.Db.SaveChangesAsync();

        var result = await f.Telegram.HandleWebhookAsync(WebhookJson(555, "/start " + token));
        Assert.Equal("customer_link_invalid", result.Action);
        Assert.Equal(0, await f.Db.ContactTelegramLinks.CountAsync());
    }

    [Fact]
    public async Task Webhook_Stop_RevokesConsent_AndBlocksEveryChannel()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678", "ahmed@test.com");
        await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact);
        f.Sender.Messages.Clear();

        var result = await f.Telegram.HandleWebhookAsync(WebhookJson(555, "STOP"));
        Assert.Equal("customer_consent_revoked", result.Action);

        var status = await f.Reminders.GetCustomerChannelStatusAsync(f.UserId, contact.Id);
        Assert.True(status.IsTelegramLinked);
        Assert.False(status.ConsentActive);
        Assert.NotNull(status.ConsentRevokedAt);
        Assert.False(status.CanSendTelegram);
        Assert.False(status.CanSendEmail); // الإلغاء الصريح بيوقف الكل
        Assert.Contains("consent_revoked", status.BlockReasons);

        f.Sender.Messages.Clear();
        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });
        Assert.Equal("blocked", send.Status);
        Assert.Equal("consent_revoked", send.Attempts.Single().BlockReason);
        Assert.Empty(f.Sender.Messages);
        Assert.Empty(f.Email.ContactReminders);
    }

    // ─── 3) تحقق صارم قبل الإرسال ────────────────────────────────────────────

    [Fact]
    public async Task Send_NoPhone_NeverSent_EvenWithLinkConsentAndEmail()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "منى سعد", null, "mona@test.com");
        await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact); // ربط موجود بس الرقم اتشال/مش موجود

        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });

        Assert.Equal("blocked", send.Status);
        var attempt = Assert.Single(send.Attempts);
        Assert.Equal("none", attempt.Channel);
        Assert.Equal("missing_phone", attempt.BlockReason);
        Assert.Empty(f.Sender.Messages);
        Assert.Empty(f.Email.ContactReminders);

        var log = await f.Db.CollectionReminderLogs.SingleAsync();
        Assert.Equal(ReminderChannel.None, log.Channel);
        Assert.Equal(ReminderSendStatus.Blocked, log.Status);
        Assert.Equal("missing_phone", log.BlockReason);
    }

    [Fact]
    public async Task Send_InvalidPhone_Blocked()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "خالد حسن", "01312345678", "khaled@test.com");
        await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact);

        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });
        Assert.Equal("blocked", send.Status);
        Assert.Equal("invalid_phone", send.Attempts.Single().BlockReason);
        Assert.Empty(f.Sender.Messages);
        Assert.Empty(f.Email.ContactReminders);
    }

    [Fact]
    public async Task Send_NotLinkedAndNoEmail_BlockedWithBothReasonsLogged()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "سارة أحمد", "01212345678");
        await AddInstallmentAsync(f, contact);

        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });

        Assert.Equal("blocked", send.Status);
        Assert.Equal(2, send.Attempts.Count);
        Assert.Contains(send.Attempts, a => a.Channel == "telegram" && a.BlockReason == "telegram_not_linked");
        Assert.Contains(send.Attempts, a => a.Channel == "email" && a.BlockReason == "email_missing");
        Assert.Equal(2, await f.Db.CollectionReminderLogs.CountAsync());
        Assert.Empty(f.Sender.Messages);
    }

    [Fact]
    public async Task Send_DoNotContact_Blocked()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "علي مصطفى", "01012345678", "ali@test.com");
        await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact);
        await SetModeAsync(f, AgentMode.Autopilot, new List<string> { "01012345678" });

        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });
        Assert.Equal("blocked", send.Status);
        Assert.Equal("do_not_contact", send.Attempts.Single().BlockReason);
        Assert.Empty(f.Sender.Messages);
        Assert.Empty(f.Email.ContactReminders);
    }

    // ─── 4) إيميل fallback ───────────────────────────────────────────────────

    [Fact]
    public async Task Send_EmailFallback_WhenTelegramNotLinked()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "سارة أحمد", "01212345678", "sara@test.com");
        await AddInstallmentAsync(f, contact, amount: 750m, dueDaysOffset: -5);

        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });

        Assert.Equal("sent", send.Status);
        Assert.Equal("email", send.Channel);
        var email = Assert.Single(f.Email.ContactReminders);
        Assert.Equal("sara@test.com", email.To);
        Assert.Equal(750m, email.Amount);
        Assert.Equal(-5, email.DaysUntilDue);
        Assert.Empty(f.Sender.Messages);

        var log = await f.Db.CollectionReminderLogs.SingleAsync();
        Assert.Equal(ReminderChannel.Email, log.Channel);
        Assert.Equal(ReminderSendStatus.Sent, log.Status);
    }

    [Fact]
    public async Task Send_TelegramFails_FallsBackToEmailInAuto()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678", "ahmed@test.com");
        await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact);
        f.Sender.Result = false; // تيليجرام فشل فعلاً

        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });

        Assert.Equal("sent", send.Status);
        Assert.Equal("email", send.Channel);
        Assert.Equal(2, send.Attempts.Count);
        Assert.Contains(send.Attempts, a => a.Channel == "telegram" && a.Status == "failed");
        Assert.Contains(send.Attempts, a => a.Channel == "email" && a.Status == "sent");
        Assert.Single(f.Email.ContactReminders);
    }

    [Fact]
    public async Task Send_ExplicitTelegramChannel_NoEmailFallback()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "سارة أحمد", "01212345678", "sara@test.com");
        await AddInstallmentAsync(f, contact);

        var send = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id,
            new SendReminderRequest { Confirmed = true, Channel = "telegram" });

        Assert.Equal("blocked", send.Status);
        Assert.Equal("telegram_not_linked", send.Attempts.Single().BlockReason);
        Assert.Empty(f.Email.ContactReminders);
    }

    // ─── 5) وضع المساعد وحدود الطيار الآلي ───────────────────────────────────

    [Fact]
    public async Task Send_AssistantNeedsConfirmation_ThenConfirmedSends()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678");
        await AddInstallmentAsync(f, contact, amount: 500m, dueDaysOffset: -5);
        await LinkCustomerAsync(f, contact);

        // الافتراضي وضع المساعد: من غير تأكيد مفيش إرسال
        var unconfirmed = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = false });
        Assert.Equal("needs_confirmation", unconfirmed.Status);
        Assert.True(unconfirmed.RequiresConfirmation);
        Assert.Equal("confirmation_required", unconfirmed.Attempts.Single().BlockReason);
        Assert.Empty(f.Sender.Messages);

        var confirmed = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });
        Assert.Equal("sent", confirmed.Status);
        Assert.Equal("telegram", confirmed.Channel);
        var message = Assert.Single(f.Sender.Messages);
        Assert.Equal(555, message.ChatId);
        Assert.Contains("500", message.Text);
        Assert.Contains("محل النور", message.Text);
        Assert.Contains("STOP", message.Text);

        var logs = await f.Reminders.GetReminderLogsAsync(f.UserId, contact.Id);
        Assert.Equal(2, logs.Count);
        Assert.Equal("sent", logs[0].Status);
        Assert.True(logs[0].ConfirmedByOwner);
    }

    [Fact]
    public async Task Send_AutopilotSendsAlone_ButEscalatedNeedsConfirmation()
    {
        var f = await CreateFixtureAsync();
        await SetModeAsync(f, AgentMode.Autopilot);

        var gentle = await AddContactAsync(f, "أحمد محمود", "01012345678");
        await AddInstallmentAsync(f, gentle, dueDaysOffset: -5);
        await LinkCustomerAsync(f, gentle, chatId: 555);

        var escalated = await AddContactAsync(f, "محمد علي", "01112345678");
        await AddInstallmentAsync(f, escalated, dueDaysOffset: -40);
        await LinkCustomerAsync(f, escalated, chatId: 666);

        var auto = await f.Reminders.SendReminderAsync(
            f.UserId, gentle.Id, new SendReminderRequest { Confirmed = false });
        Assert.Equal("sent", auto.Status);
        Assert.Equal("autopilot", auto.Mode);

        var needsConfirm = await f.Reminders.SendReminderAsync(
            f.UserId, escalated.Id, new SendReminderRequest { Confirmed = false });
        Assert.Equal("needs_confirmation", needsConfirm.Status);
        Assert.Equal("escalated", needsConfirm.Stage);
        Assert.DoesNotContain(f.Sender.Messages, m => m.ChatId == 666);
    }

    [Fact]
    public async Task Send_SecondReminderSameDay_NeedsConfirmation()
    {
        var f = await CreateFixtureAsync();
        await SetModeAsync(f, AgentMode.Autopilot);
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678");
        await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact);

        var first = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest());
        Assert.Equal("sent", first.Status);

        var second = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest());
        Assert.Equal("needs_confirmation", second.Status);
        Assert.Single(f.Sender.Messages);

        var confirmedSecond = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });
        Assert.Equal("sent", confirmedSecond.Status);
        Assert.Equal(2, f.Sender.Messages.Count);
    }

    // ─── 6) معاينة وإلغاء صاحب المحل وحالات القسط ────────────────────────────

    [Fact]
    public async Task Preview_DoesNotSendOrLog_AndShowsChecks()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678", "ahmed@test.com");
        var installment = await AddInstallmentAsync(f, contact, amount: 500m, dueDaysOffset: -5);
        await LinkCustomerAsync(f, contact);

        var preview = await f.Reminders.PreviewReminderAsync(
            f.UserId, contact.Id, new ReminderDispatchRequest());

        Assert.Equal("needs_confirmation", preview.Status); // وضع المساعد الافتراضي
        Assert.Equal("telegram", preview.Channel);
        Assert.Equal(installment.Id, preview.InstallmentId);
        Assert.Equal(500m, preview.Amount);
        Assert.Equal(5, preview.DaysOverdue);
        Assert.Contains("500", preview.MessageText);
        Assert.All(preview.Checks.Where(c => c.Key != "not_reminded_today"), c => Assert.True(c.Ok));
        Assert.Empty(preview.Attempts);
        Assert.Empty(f.Sender.Messages);
        Assert.Equal(0, await f.Db.CollectionReminderLogs.CountAsync());
    }

    [Fact]
    public async Task RevokeByOwner_BlocksSend_RelinkRestores()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678");
        await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact);

        var revoked = await f.Reminders.RevokeCustomerLinkAsync(f.UserId, contact.Id);
        Assert.False(revoked.ConsentActive);
        Assert.Contains("consent_revoked", revoked.BlockReasons);

        var blocked = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });
        Assert.Equal("blocked", blocked.Status);
        Assert.Empty(f.Sender.Messages);

        // ربط جديد بلينك جديد بيرجع الموافقة
        var link = await f.Reminders.CreateCustomerLinkAsync(f.UserId, contact.Id);
        var relink = await f.Telegram.HandleWebhookAsync(WebhookJson(555, "/start " + link.Token));
        Assert.Equal("customer_linked", relink.Action);

        f.Sender.Messages.Clear();
        var sent = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id, new SendReminderRequest { Confirmed = true });
        Assert.Equal("sent", sent.Status);
        Assert.Single(f.Sender.Messages);
    }

    [Fact]
    public async Task Send_PaidInstallmentBlocked_OtherContactsInstallmentRejected()
    {
        var f = await CreateFixtureAsync();
        var contact = await AddContactAsync(f, "أحمد محمود", "01012345678");
        var installment = await AddInstallmentAsync(f, contact);
        await LinkCustomerAsync(f, contact);
        installment.MarkAsPaid();
        await f.Db.SaveChangesAsync();

        var blocked = await f.Reminders.SendReminderAsync(
            f.UserId, contact.Id,
            new SendReminderRequest { Confirmed = true, InstallmentId = installment.Id });
        Assert.Equal("blocked", blocked.Status);
        Assert.Equal("installment_not_open", blocked.Attempts.Single().BlockReason);
        Assert.Empty(f.Sender.Messages);

        var other = await AddContactAsync(f, "محمد علي", "01112345678");
        await Assert.ThrowsAsync<BadRequestException>(() => f.Reminders.SendReminderAsync(
            f.UserId, other.Id,
            new SendReminderRequest { Confirmed = true, InstallmentId = installment.Id }));
    }

    [Theory]
    [InlineData("ahmed@test.com", true)]
    [InlineData("a@b.co", true)]
    [InlineData("a@b", false)]
    [InlineData("مش إيميل", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void EmailAddress_ShapeValidation(string? email, bool expected)
    {
        Assert.Equal(expected, EmailAddress.IsValidShape(email));
    }
}
