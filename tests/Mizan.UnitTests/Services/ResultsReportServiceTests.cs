using Microsoft.EntityFrameworkCore;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Time;
using Mizan.Infrastructure.Persistence;
using Xunit;

namespace Mizan.UnitTests.Services;

public class ResultsReportServiceTests
{
    private static MizanDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<MizanDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new MizanDbContext(options);
    }

    private static async Task<(User User, Shop Shop, Contact Contact)> SeedOwnerAsync(MizanDbContext db, string email)
    {
        var user = User.Create(email, "نادر", "عوني", "shop_owner");
        var shop = Shop.Create(user.Id, "محل ميزان");
        var contact = Contact.Create(user.Id, "أحمد محمد", "01012345678", null);
        db.Set<User>().Add(user);
        db.Set<Shop>().Add(shop);
        db.Set<Contact>().Add(contact);
        await db.SaveChangesAsync();
        return (user, shop, contact);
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

    private static async Task SeedSentReminderAsync(
        MizanDbContext db, User user, Shop shop, Contact contact, Installment installment, string stage, DateTime sentAt)
    {
        var reminder = OutboundReminder.Create(
            user.Id, shop.Id, contact.Id, installment.Id,
            ReminderChannel.WhatsAppManual, stage, "رسالة تذكير");
        reminder.MarkSent(sentAt);
        db.Set<OutboundReminder>().Add(reminder);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task GetResultsAsync_CountsPaidWithinSevenDaysAfterReminder_OncePerInstallment()
    {
        var db = CreateDb();
        var service = new ResultsReportService(new UnitOfWork(db));
        var (user, shop, contact) = await SeedOwnerAsync(db, "results1@example.com");
        var today = EgyptTime.TodayLocal();
        var now = DateTime.UtcNow;

        // قسط اتدفع بعد تذكيرين (مرحلتين) خلال 7 أيام — يتحسب مرة واحدة
        var paidInWindow = await SeedInstallmentAsync(db, user, shop, contact, 500m, today.AddDays(-2));
        await SeedSentReminderAsync(db, user, shop, contact, paidInWindow, "overdue", now.AddDays(-2));
        await SeedSentReminderAsync(db, user, shop, contact, paidInWindow, "due_today", now.AddDays(-3));
        paidInWindow.MarkAsPaid();
        await db.SaveChangesAsync();

        // قسط اتدفع بعد أكتر من 7 أيام من التذكير — ما يتحسبش نتيجة للتذكير
        var paidLate = await SeedInstallmentAsync(db, user, shop, contact, 700m, today.AddDays(-10));
        await SeedSentReminderAsync(db, user, shop, contact, paidLate, "overdue", now.AddDays(-8));
        paidLate.MarkAsPaid();
        await db.SaveChangesAsync();

        // قسط متأخر لسه ما اتدفعش
        await SeedInstallmentAsync(db, user, shop, contact, 300m, today.AddDays(-4));

        var result = await service.GetResultsAsync(user.Id, "week");

        Assert.Equal(2, result.RemindersSent); // التذكير من 8 أيام بره فترة الأسبوع
        Assert.Equal(1, result.InstallmentsPaidAfterReminder);
        Assert.Equal(500m, result.CollectedAfterReminder);
        Assert.Equal(1, result.OverdueCount);
        Assert.Equal(300m, result.OverdueAmount);
    }

    [Fact]
    public async Task GetResultsAsync_InvalidPeriod_ThrowsBadRequestException()
    {
        var db = CreateDb();
        var service = new ResultsReportService(new UnitOfWork(db));
        var (user, _, _) = await SeedOwnerAsync(db, "results2@example.com");

        await Assert.ThrowsAsync<BadRequestException>(
            () => service.GetResultsAsync(user.Id, "year"));
    }

    [Fact]
    public async Task GetResultsAsync_ForAnotherOwner_ReturnsZeros()
    {
        var db = CreateDb();
        var service = new ResultsReportService(new UnitOfWork(db));
        var (user1, shop1, contact1) = await SeedOwnerAsync(db, "results3@example.com");
        var (user2, _, _) = await SeedOwnerAsync(db, "results4@example.com");
        var today = EgyptTime.TodayLocal();

        var installment = await SeedInstallmentAsync(db, user1, shop1, contact1, 500m, today.AddDays(-2));
        await SeedSentReminderAsync(db, user1, shop1, contact1, installment, "overdue", DateTime.UtcNow.AddDays(-1));
        installment.MarkAsPaid();
        await db.SaveChangesAsync();

        var result = await service.GetResultsAsync(user2.Id, "month");

        Assert.Equal(0, result.RemindersSent);
        Assert.Equal(0, result.InstallmentsPaidAfterReminder);
        Assert.Equal(0m, result.CollectedAfterReminder);
        Assert.Equal(0, result.OverdueCount);
    }
}
