using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Contacts;
using Mizan.Application.DTOs.Notifications;
using Mizan.Application.DTOs.Transactions;
using Mizan.Application.DTOs.VoiceNotes;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Time;
using Mizan.Infrastructure.Persistence;
using Xunit;
using System.Text.Json;

namespace Mizan.UnitTests.Services;

/// <summary>
/// Phase 2 tests: Full-access assistant — contacts CRUD, delete transaction,
/// voice recordings summary, notifications with period filter.
/// All tests use in-memory DB + FakeGeminiClient (no network, no real DB).
/// </summary>
public class AssistantFullAccessTests
{
    // ─── Fake contact service ───────────────────────────────────────────────────

    private class FakeContactService : IContactService
    {
        public List<ContactResponse> Contacts { get; } = new();
        public List<Guid> ToggleVipCalled { get; } = new();
        public List<(Guid Id, UpdateContactRequest Req)> UpdateCalled { get; } = new();
        public List<CreateContactRequest> CreateCalled { get; } = new();

        public Task<ContactResponse> CreateAsync(Guid ownerUserId, CreateContactRequest request, CancellationToken cancellationToken = default)
        {
            CreateCalled.Add(request);
            var c = new ContactResponse { Id = Guid.NewGuid(), Name = request.Name, PhoneNumber = request.PhoneNumber, IsVip = false };
            Contacts.Add(c);
            return Task.FromResult(c);
        }

        public Task<ContactResponse> UpdateAsync(Guid ownerUserId, Guid contactId, UpdateContactRequest request, CancellationToken cancellationToken = default)
        {
            UpdateCalled.Add((contactId, request));
            var c = Contacts.FirstOrDefault(x => x.Id == contactId) ?? new ContactResponse { Id = contactId, Name = request.Name };
            c.Name = request.Name;
            if (request.PhoneNumber != null) c.PhoneNumber = request.PhoneNumber;
            return Task.FromResult(c);
        }

        public Task DeactivateAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<ContactResponse> GetByIdAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default)
        {
            var c = Contacts.FirstOrDefault(x => x.Id == contactId)
                    ?? new ContactResponse { Id = contactId, Name = "مجهول", IsVip = false };
            return Task.FromResult(c);
        }

        public Task<PagedContactResponse> GetPagedAsync(Guid ownerUserId, int page, int pageSize, string? searchTerm, CancellationToken cancellationToken = default)
        {
            var items = string.IsNullOrWhiteSpace(searchTerm)
                ? Contacts
                : Contacts.Where(c => c.Name.Contains(searchTerm, StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(new PagedContactResponse { Items = items.Take(pageSize).ToList(), TotalCount = items.Count, Page = page, PageSize = pageSize });
        }

        public Task<ContactResponse> ToggleVipAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default)
        {
            ToggleVipCalled.Add(contactId);
            var c = Contacts.FirstOrDefault(x => x.Id == contactId) ?? new ContactResponse { Id = contactId, Name = "؟" };
            c.IsVip = !c.IsVip;
            return Task.FromResult(c);
        }

        public Task<WhatsAppOptInResponse> SetWhatsAppOptInAsync(Guid ownerUserId, Guid contactId, bool optIn, CancellationToken cancellationToken = default)
        {
            var c = Contacts.FirstOrDefault(x => x.Id == contactId) ?? new ContactResponse { Id = contactId, Name = "؟" };
            c.WhatsAppOptIn = optIn;
            c.WhatsAppOptInAt = optIn ? DateTime.UtcNow : null;
            return Task.FromResult(new WhatsAppOptInResponse
            {
                Id = contactId,
                WhatsAppOptIn = c.WhatsAppOptIn,
                WhatsAppOptInAt = c.WhatsAppOptInAt
            });
        }

        public Task<ContactTransactionsResponse> GetContactTransactionsAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default)
            => Task.FromResult(new ContactTransactionsResponse { TotalTransactions = 0, Transactions = new List<TransactionResponse>() });

        public Task<PagedContactResponse> GetVipContactsAsync(Guid ownerUserId, int page, int pageSize, CancellationToken cancellationToken = default)
        {
            var vips = Contacts.Where(c => c.IsVip).ToList();
            return Task.FromResult(new PagedContactResponse { Items = vips, TotalCount = vips.Count, Page = page, PageSize = pageSize });
        }
    }

    // ─── Fake voice note service ────────────────────────────────────────────────

    private class FakeVoiceNoteService : IVoiceNoteService
    {
        public VoiceNoteSummaryResponseDto SummaryResult { get; set; } = new()
        {
            TotalSales = 5000m,
            TotalPurchases = 2000m,
            Net = 3000m,
            Count = 7,
            Period = "this_month"
        };

        public Task<VoiceNoteSummaryResponseDto> GetSummaryAsync(Guid ownerUserId, string? period, DateTime? from, DateTime? to, CancellationToken ct = default)
            => Task.FromResult(SummaryResult);

        public Task<PagedVoiceNoteResponse> GetPagedAsync(Guid ownerUserId, int page, int pageSize, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedVoiceNoteResponse { Items = new List<VoiceNoteResponse>(), TotalCount = 0 });

        public Task<VoiceNoteResponse> GetByIdAsync(Guid ownerUserId, Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(new VoiceNoteResponse { Id = id });

        public Task<VoiceNoteResponse> CreateAsync(Guid ownerUserId, CreateVoiceNoteRequest request, Stream audioStream, string originalFileName, CancellationToken cancellationToken = default)
            => Task.FromResult(new VoiceNoteResponse());

        public Task DeleteAsync(Guid ownerUserId, Guid id, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    // ─── Fake notification service ──────────────────────────────────────────────

    private class FakeNotificationService : INotificationService
    {
        public List<NotificationResponse> Notifications { get; set; } = new();

        public Task<PagedNotificationResponse> GetPagedAsync(Guid userId, int page, int pageSize, bool unreadOnly, CancellationToken ct)
        {
            var items = unreadOnly ? Notifications.Where(n => !n.IsRead).ToList() : Notifications;
            return Task.FromResult(new PagedNotificationResponse { Items = items.ToList(), TotalCount = items.Count });
        }

        public Task MarkAsReadAsync(Guid userId, Guid notificationId, CancellationToken ct) => Task.CompletedTask;
        public Task MarkAllAsReadAsync(Guid userId, CancellationToken ct) => Task.CompletedTask;
        public Task<NotificationResponse> GetByIdAsync(Guid userId, Guid notificationId, CancellationToken ct) => Task.FromResult(new NotificationResponse());
        public Task<UnreadCountResponse> GetUnreadCountAsync(Guid userId, CancellationToken ct) => Task.FromResult(new UnreadCountResponse());
    }

    // ─── Helpers ────────────────────────────────────────────────────────────────

    private static ToolCall CreateToolCall(string name, object? args = null)
    {
        var json = args != null ? JsonSerializer.Serialize(args) : "{}";
        using var doc = JsonDocument.Parse(json);
        return new ToolCall { Name = name, Args = doc.RootElement.Clone() };
    }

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

    // ─── Contact CRUD Tests ─────────────────────────────────────────────────────

    [Fact]
    public async Task CreateContact_MissingName_ReturnsQuestion()
    {
        var contactSvc = new FakeContactService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.CreateContact, FollowUpType = FollowUpType.None, Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "أضف عميل جديد");

        Assert.Equal("question", resp.Type);
        Assert.Contains("اسم", resp.Message);
    }

    [Fact]
    public async Task CreateContact_WithName_ReturnsConfirmation()
    {
        var contactSvc = new FakeContactService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.CreateContact, FollowUpType = FollowUpType.None, ContactName = "خالد محمود", Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "أضف عميل اسمه خالد محمود");

        Assert.Equal("confirmation", resp.Type);
        Assert.NotNull(resp.PendingAction);
        Assert.Contains("خالد محمود", resp.Message);
    }

    [Fact]
    public async Task CreateContact_Confirm_CallsCreateAsync()
    {
        var contactSvc = new FakeContactService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.CreateContact, FollowUpType = FollowUpType.None, ContactName = "خالد محمود", Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "أضف عميل اسمه خالد محمود");
        Assert.Equal("confirmation", resp.Type);

        var confirmResp = await svc.ConfirmAsync(userId, sessionId, resp.PendingAction!.ActionId);

        Assert.Equal("success", confirmResp.Type);
        Assert.Single(contactSvc.CreateCalled);
        Assert.Equal("خالد محمود", contactSvc.CreateCalled[0].Name);
    }

    [Fact]
    public async Task CreateContact_WithVipFlag_CallsToggleVipAfterCreate()
    {
        var contactSvc = new FakeContactService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.CreateContact, FollowUpType = FollowUpType.None, ContactName = "سارة أحمد", IsVip = true, Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "أضف عميل VIP اسمها سارة");
        var confirmResp = await svc.ConfirmAsync(userId, sessionId, resp.PendingAction!.ActionId);

        Assert.Equal("success", confirmResp.Type);
        Assert.Single(contactSvc.CreateCalled);
        Assert.Single(contactSvc.ToggleVipCalled); // ToggleVip called after create
    }

    [Fact]
    public async Task SetContactVip_UnknownContact_ReturnsNotFound()
    {
        var contactSvc = new FakeContactService(); // empty list
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        // Add a real contact to DB for lookup list
        var contact = Contact.Create(userId, "محمد علي", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.SetContactVip, FollowUpType = FollowUpType.None, ContactName = "اسم غير موجود", IsVip = true, Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "حول اسم غير موجود لـ VIP");

        Assert.Equal("answer", resp.Type);
        Assert.Contains("مش لاقي", resp.Message);
    }

    [Fact]
    public async Task UpdateContactPhone_MissingPhone_ReturnsQuestion()
    {
        var contactSvc = new FakeContactService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "أحمد سعيد", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.UpdateContactPhone, FollowUpType = FollowUpType.None, ContactName = "أحمد سعيد", Confidence = 0.9 }
            // No PhoneNumber
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "عدّل رقم أحمد سعيد");

        Assert.Equal("question", resp.Type);
        Assert.Contains("الرقم", resp.Message);
    }

    [Fact]
    public async Task UpdateContactPhone_WithPhone_ReturnsConfirmation()
    {
        var contactSvc = new FakeContactService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "أحمد سعيد", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.UpdateContactPhone, FollowUpType = FollowUpType.None, ContactName = "أحمد سعيد", PhoneNumber = "01099999999", Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "عدّل رقم أحمد سعيد لـ 01099999999");

        Assert.Equal("confirmation", resp.Type);
        Assert.Contains("01099999999", resp.Message);
    }

    [Fact]
    public async Task UpdateContactName_MissingNewName_ReturnsQuestion()
    {
        var contactSvc = new FakeContactService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(contactService: contactSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "محمد حسن", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.UpdateContactName, FollowUpType = FollowUpType.None, ContactName = "محمد حسن", Confidence = 0.9 }
            // No NewName
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "غيّر اسم محمد حسن");

        Assert.Equal("question", resp.Type);
        Assert.Contains("الاسم الجديد", resp.Message);
    }

    // ─── Delete Transaction Tests ───────────────────────────────────────────────

    [Fact]
    public async Task DeleteTransaction_MissingContactAndId_ReturnsQuestion()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.DeleteTransaction, FollowUpType = FollowUpType.None, Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "احذف عملية");

        Assert.Equal("question", resp.Type);
    }

    [Fact]
    public async Task DeleteTransaction_WithContactName_ReturnsConfirmation()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "علي كمال", null, null);
        await db.Contacts.AddAsync(contact);
        var tx = Transaction.Create(
            ownerUserId: userId,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: 1000m,
            transactionDate: EgyptTime.TodayLocal().Date.AddHours(10),
            shopId: shopId,
            partyName: "علي كمال",
            paymentMethod: PaymentMethod.Cash);
        await db.Transactions.AddAsync(tx);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.DeleteTransaction, FollowUpType = FollowUpType.None, ContactName = "علي كمال", Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "احذف عملية علي كمال");

        Assert.Equal("confirmation", resp.Type);
        Assert.NotNull(resp.PendingAction);
    }

    [Fact]
    public async Task DeleteTransaction_Confirm_CallsDeactivateAsync()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "علي كمال", null, null);
        await db.Contacts.AddAsync(contact);
        var tx = Transaction.Create(
            ownerUserId: userId,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: 1000m,
            transactionDate: EgyptTime.TodayLocal().Date.AddHours(10),
            shopId: shopId,
            partyName: "علي كمال",
            paymentMethod: PaymentMethod.Cash);
        await db.Transactions.AddAsync(tx);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand { Intent = AssistantIntent.DeleteTransaction, FollowUpType = FollowUpType.None, TransactionId = tx.Id, Confidence = 0.9 }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "احذف عملية علي كمال");
        Assert.Equal("confirmation", resp.Type);

        var confirmResp = await svc.ConfirmAsync(userId, sessionId, resp.PendingAction!.ActionId);

        Assert.Equal("success", confirmResp.Type);
        Assert.Contains("تم حذف", confirmResp.Message);

        // Verify soft-delete in DB
        var deleted = await db.Transactions.FindAsync(tx.Id);
        Assert.NotNull(deleted);
        Assert.False(deleted!.IsActive);
    }

    // ─── Voice Recordings Summary Test ─────────────────────────────────────────

    [Fact]
    public async Task VoiceRecordingsSummary_ReturnsSummaryData()
    {
        var voiceSvc = new FakeVoiceNoteService();
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(voiceNoteService: voiceSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_voice_recordings_summary", new { period = "this_month" }) }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "ملخص التسجيلات الصوتية");

        Assert.Equal("answer", resp.Type);
        Assert.Contains("5,000", resp.Message);  // TotalSales
        Assert.Contains("2,000", resp.Message);  // TotalPurchases
        Assert.Contains("3,000", resp.Message);  // Net
    }

    [Fact]
    public async Task VoiceRecordingsSummary_ServiceNull_ReturnsUnavailable()
    {
        // voiceNoteService = null
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_voice_recordings_summary", new { period = "this_month" }) }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "ملخص التسجيلات");

        Assert.Equal("answer", resp.Type);
        Assert.Contains("مش متاحة", resp.Message);
    }

    // ─── Notifications with Period Filter Test ──────────────────────────────────

    [Fact]
    public async Task Notifications_WithTodayPeriod_FiltersCorrectly()
    {
        var notifSvc = new FakeNotificationService();
        var todayUtc = DateTime.UtcNow;
        var yesterdayUtc = todayUtc.AddDays(-1);

        notifSvc.Notifications = new List<NotificationResponse>
        {
            new() { Id = Guid.NewGuid(), Title = "إشعار اليوم", Message = "رسالة اليوم", CreatedAt = todayUtc, IsRead = false },
            new() { Id = Guid.NewGuid(), Title = "إشعار أمس", Message = "رسالة أمس", CreatedAt = yesterdayUtc, IsRead = false }
        };

        var (svc, db, gemini, _) = AssistantServiceTests.CreateService(notificationService: notifSvc);
        var (userId, _, sessionId) = await SetupAsync(db);

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_notifications", new { period = "today", unread_only = false }) }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "إشعارات النهارده");

        Assert.Equal("answer", resp.Type);
        // Should show today's notification but not yesterday's
        Assert.Contains("إشعار اليوم", resp.Message);
        Assert.DoesNotContain("إشعار أمس", resp.Message);
    }

    // ─── CreateTransaction: payment type never defaults ─────────────────────────

    [Fact]
    public async Task CreateTransaction_CashPayment_ConfirmationShowsKash()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "فريد عمر", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.CreateTransaction,
                FollowUpType = FollowUpType.None,
                ContactName = "فريد عمر",
                Amount = 2000m,
                TransactionType = TransactionType.Sale,
                PaymentMethod = PaymentMethod.Cash,
                Confidence = 0.95
            }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "بيع لفريد عمر 2000 كاش");

        Assert.Equal("confirmation", resp.Type);
        Assert.Contains("نقدي", resp.Message);
        Assert.DoesNotContain("آجل", resp.Message);
    }

    [Fact]
    public async Task CreateTransaction_DeferredPayment_ConfirmationShowsAjel()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "فريد عمر", null, null);
        await db.Contacts.AddAsync(contact);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.CreateTransaction,
                FollowUpType = FollowUpType.None,
                ContactName = "فريد عمر",
                Amount = 1500m,
                TransactionType = TransactionType.Sale,
                PaymentMethod = PaymentMethod.Deferred,
                Confidence = 0.95
            }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "بيع لفريد عمر 1500 آجل");

        Assert.Equal("confirmation", resp.Type);
        Assert.Contains("آجل", resp.Message);
        Assert.DoesNotContain("نقدي", resp.Message);
    }

    // ─── Search Transactions Tool ───────────────────────────────────────────────

    [Fact]
    public async Task SearchTransactions_WithData_ReturnsResults()
    {
        var (svc, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupAsync(db);

        var contact = Contact.Create(userId, "منى سعد", null, null);
        await db.Contacts.AddAsync(contact);
        var tx = Transaction.Create(
            ownerUserId: userId,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: 800m,
            transactionDate: EgyptTime.TodayLocal().Date.AddHours(9),
            shopId: shopId,
            partyName: "منى سعد",
            paymentMethod: PaymentMethod.Cash);
        await db.Transactions.AddAsync(tx);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (_, _, _, _) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("search_transactions", new { period = "today" }) }
        };

        var resp = await svc.ProcessAsync(userId, sessionId, "عمليات النهارده");

        Assert.Equal("answer", resp.Type);
        Assert.Contains("800", resp.Message);
    }
}
