using Microsoft.EntityFrameworkCore;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Time;
using Mizan.Infrastructure.Persistence;
using Xunit;

namespace Mizan.UnitTests.Services;

public class ReminderQueueServiceTests
{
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

    private static async Task<Installment> SeedInstallmentAsync(
        MizanDbContext db,
        User user,
        Shop shop,
        string contactName,
        string? phoneNumber,
        decimal amount,
        DateTime dueDateLocal,
        bool whatsAppOptIn = false)
    {
        var contact = Contact.Create(user.Id, contactName, phoneNumber, null);
        if (whatsAppOptIn)
            contact.SetWhatsAppOptIn(true);
        var transaction = Transaction.Create(
            ownerUserId: user.Id,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: amount,
            transactionDate: DateTime.UtcNow.Date,
            isInstallment: true,
            installmentPlanMode: InstallmentPlanMode.Automatic,
            shopId: shop.Id,
            partyName: contactName);
        var installment = Installment.CreateSingle(transaction.Id, 1, amount, dueDateLocal);

        db.Set<Contact>().Add(contact);
        db.Set<Transaction>().Add(transaction);
        db.Set<Installment>().Add(installment);
        await db.SaveChangesAsync();
        return installment;
    }

    [Fact]
    public async Task GetTodayQueueAsync_GeneratesStagesAndSkipsFarOrPhonelessInstallments()
    {
        var db = CreateDb();
        var service = new ReminderQueueService(new UnitOfWork(db));
        var (user, shop) = await SeedOwnerAsync(db, "owner1@example.com");
        var today = EgyptTime.TodayLocal();

        await SeedInstallmentAsync(db, user, shop, "أحمد محمد", "01012345678", 500m, today);
        await SeedInstallmentAsync(db, user, shop, "محمود علي", "+201098765432", 700m, today.AddDays(2));
        await SeedInstallmentAsync(db, user, shop, "سعيد حسن", "01112345678", 300m, today.AddDays(-3), whatsAppOptIn: true);
        await SeedInstallmentAsync(db, user, shop, "كريم سامي", "01212345678", 900m, today.AddDays(-10));
        await SeedInstallmentAsync(db, user, shop, "عمر خالد", "01512345678", 400m, today.AddDays(10));
        await SeedInstallmentAsync(db, user, shop, "يوسف ناصر", null, 600m, today);

        var queue = await service.GetTodayQueueAsync(user.Id);

        Assert.Equal(4, queue.TotalCount);
        Assert.Contains(queue.Items, i => i.Stage == ReminderQueueService.StageDueToday && i.Amount == 500m);
        Assert.Contains(queue.Items, i => i.Stage == ReminderQueueService.StageUpcoming && i.Amount == 700m);
        Assert.Contains(queue.Items, i => i.Stage == ReminderQueueService.StageOverdue && i.Amount == 300m);
        Assert.Contains(queue.Items, i => i.Stage == ReminderQueueService.StageEscalated && i.Amount == 900m);

        var dueToday = queue.Items.Single(i => i.Stage == ReminderQueueService.StageDueToday);
        Assert.Equal(0, dueToday.DaysOverdue);
        Assert.False(dueToday.WhatsAppOptIn);

        var upcoming = queue.Items.Single(i => i.Stage == ReminderQueueService.StageUpcoming);
        Assert.Equal(0, upcoming.DaysOverdue);
        Assert.False(upcoming.WhatsAppOptIn);

        var overdue = queue.Items.Single(i => i.Stage == ReminderQueueService.StageOverdue);
        Assert.Equal(3, overdue.DaysOverdue);
        Assert.True(overdue.WhatsAppOptIn);

        var escalated = queue.Items.Single(i => i.Stage == ReminderQueueService.StageEscalated);
        Assert.Equal(10, escalated.DaysOverdue);

        Assert.StartsWith("https://wa.me/201012345678?text=", dueToday.WhatsAppUrl);
        Assert.Contains("أحمد محمد", dueToday.MessageText);
        Assert.Contains("500 جنيه", dueToday.MessageText);
    }

    [Fact]
    public async Task GetTodayQueueAsync_CalledTwice_DoesNotDuplicateReminders()
    {
        var db = CreateDb();
        var service = new ReminderQueueService(new UnitOfWork(db));
        var (user, shop) = await SeedOwnerAsync(db, "owner2@example.com");
        var today = EgyptTime.TodayLocal();

        await SeedInstallmentAsync(db, user, shop, "أحمد محمد", "01012345678", 500m, today);

        var first = await service.GetTodayQueueAsync(user.Id);
        var second = await service.GetTodayQueueAsync(user.Id);

        Assert.Single(first.Items);
        Assert.Single(second.Items);
        Assert.Equal(first.Items[0].Id, second.Items[0].Id);
        Assert.Equal(1, await db.Set<OutboundReminder>().CountAsync());
    }

    [Fact]
    public async Task GetTodayQueueAsync_AfterInstallmentPaid_CancelsQueuedReminder()
    {
        var db = CreateDb();
        var service = new ReminderQueueService(new UnitOfWork(db));
        var (user, shop) = await SeedOwnerAsync(db, "owner3@example.com");
        var today = EgyptTime.TodayLocal();

        var installment = await SeedInstallmentAsync(db, user, shop, "أحمد محمد", "01012345678", 500m, today);
        var queue = await service.GetTodayQueueAsync(user.Id);
        Assert.Single(queue.Items);

        installment.MarkAsPaid();
        await db.SaveChangesAsync();

        var afterPayment = await service.GetTodayQueueAsync(user.Id);

        Assert.Empty(afterPayment.Items);
        var reminder = await db.Set<OutboundReminder>().SingleAsync();
        Assert.Equal(OutboundReminderStatus.Cancelled, reminder.Status);
    }

    [Fact]
    public async Task MarkSentAsync_ForAnotherOwnersReminder_ThrowsNotFoundException()
    {
        var db = CreateDb();
        var service = new ReminderQueueService(new UnitOfWork(db));
        var (user1, shop1) = await SeedOwnerAsync(db, "owner4@example.com");
        var (user2, _) = await SeedOwnerAsync(db, "owner5@example.com");
        var today = EgyptTime.TodayLocal();

        await SeedInstallmentAsync(db, user1, shop1, "أحمد محمد", "01012345678", 500m, today);
        var queue = await service.GetTodayQueueAsync(user1.Id);
        var reminderId = queue.Items.Single().Id;

        // قائمة المالك التاني فاضية، ومحاولة تعليم تذكير غيره كمُرسل تترفض
        var otherQueue = await service.GetTodayQueueAsync(user2.Id);
        Assert.Empty(otherQueue.Items);

        await Assert.ThrowsAsync<NotFoundException>(
            () => service.MarkSentAsync(user2.Id, reminderId));

        var result = await service.MarkSentAsync(user1.Id, reminderId);
        Assert.Equal(OutboundReminderStatus.Sent, result.Status);
        Assert.NotNull(result.SentAt);
    }
}
