using Microsoft.EntityFrameworkCore;
using Mizan.Application.DTOs.ImportedPayments;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Exceptions;
using Mizan.Core.Time;
using Mizan.Infrastructure.Persistence;
using Xunit;

namespace Mizan.UnitTests.Services;

public class ImportedPaymentServiceTests
{
    private static MizanDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<MizanDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new MizanDbContext(options);
    }

    private class FakeReportPdfGenerator : IReportPdfGenerator
    {
        public byte[] GenerateReportPdf(Mizan.Application.DTOs.Reports.PeriodicReportPdfModel model) =>
            new byte[] { 0x25, 0x50, 0x44, 0x46 };
    }

    private class FakeHostEnvironment : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Mizan";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static ImportedPaymentService CreateService(MizanDbContext db)
    {
        var uow = new UnitOfWork(db);
        var transactionService = new TransactionService(
            uow,
            Microsoft.Extensions.Options.Options.Create(new Mizan.Application.DTOs.Reports.PeriodicReportsOptions()),
            Microsoft.Extensions.Options.Options.Create(new Mizan.Application.DTOs.Notifications.RemindersOptions()),
            new FakeReportPdfGenerator(),
            new Mizan.Infrastructure.Channels.PeriodicReportEmailChannel(),
            new Mizan.Infrastructure.Channels.ReminderTriggerChannel(),
            new FakeHostEnvironment(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<TransactionService>.Instance);

        return new ImportedPaymentService(
            uow,
            transactionService,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ImportedPaymentService>.Instance);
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

    private static async Task<(Contact Contact, Installment Installment)> SeedInstallmentAsync(
        MizanDbContext db,
        User user,
        Shop shop,
        string contactName,
        string phoneNumber,
        decimal amount)
    {
        var contact = Contact.Create(user.Id, contactName, phoneNumber, null);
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
        var installment = Installment.CreateSingle(
            transaction.Id, 1, amount, EgyptTime.TodayLocal());

        db.Set<Contact>().Add(contact);
        db.Set<Transaction>().Add(transaction);
        db.Set<Installment>().Add(installment);
        await db.SaveChangesAsync();
        return (contact, installment);
    }

    private static CreateImportedPaymentRequest VodafoneCashRequest(
        decimal amount = 500m,
        string? externalReference = "VC-123456",
        string? senderPhone = "+201012345678")
    {
        return new CreateImportedPaymentRequest
        {
            Provider = ImportedPaymentProvider.VodafoneCash,
            Amount = amount,
            Direction = ImportedPaymentDirection.Incoming,
            SenderName = "أحمد محمد",
            SenderPhone = senderPhone,
            ExternalReference = externalReference,
            OccurredAt = DateTime.UtcNow,
            Confidence = 0.95m
        };
    }

    [Fact]
    public async Task CreateAsync_SameExternalReferenceTwice_ReturnsExistingWithoutDuplicate()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (user, _) = await SeedOwnerAsync(db, "imported1@example.com");

        var first = await service.CreateAsync(user.Id, VodafoneCashRequest());
        var second = await service.CreateAsync(user.Id, VodafoneCashRequest());

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await db.Set<ImportedPaymentEvent>().CountAsync());
    }

    [Fact]
    public async Task CreateAsync_NoReference_SameFingerprintWithinWindow_ReturnsExisting()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (user, _) = await SeedOwnerAsync(db, "imported2@example.com");

        var request = VodafoneCashRequest(externalReference: null);
        var first = await service.CreateAsync(user.Id, request);
        var second = await service.CreateAsync(user.Id, request);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await db.Set<ImportedPaymentEvent>().CountAsync());
    }

    [Fact]
    public async Task GetListAsync_Pending_SuggestsContactByPhoneAndMatchingInstallment()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (user, shop) = await SeedOwnerAsync(db, "imported3@example.com");
        var (contact, installment) = await SeedInstallmentAsync(
            db, user, shop, "أحمد محمد", "01012345678", 500m);

        await service.CreateAsync(user.Id, VodafoneCashRequest());
        var list = await service.GetListAsync(user.Id, "pending");

        var item = Assert.Single(list.Items);
        Assert.Equal(contact.Id, item.SuggestedContactId);
        Assert.Equal(installment.Id, item.SuggestedInstallmentId);
        Assert.NotNull(item.SuggestionReason);
        Assert.Contains("مطابق", item.SuggestionReason);
    }

    [Fact]
    public async Task ConfirmAsync_WithInstallment_RecordsTransactionPaysInstallmentAndIsIdempotent()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (user, shop) = await SeedOwnerAsync(db, "imported4@example.com");
        var (contact, installment) = await SeedInstallmentAsync(
            db, user, shop, "أحمد محمد", "01012345678", 500m);

        var created = await service.CreateAsync(user.Id, VodafoneCashRequest());
        var confirmRequest = new ConfirmImportedPaymentRequest
        {
            ContactId = contact.Id,
            InstallmentId = installment.Id
        };

        var first = await service.ConfirmAsync(user.Id, created.Id, confirmRequest);
        var second = await service.ConfirmAsync(user.Id, created.Id, confirmRequest);

        Assert.Equal(ImportedPaymentStatus.Confirmed, first.Status);
        Assert.NotNull(first.TransactionId);
        Assert.Equal(first.TransactionId, second.TransactionId);

        // معاملة البيع الأصلية + معاملة تحصيل واحدة بس رغم التأكيد المكرر.
        Assert.Equal(2, await db.Set<Transaction>().CountAsync());

        var collection = await db.Set<Transaction>()
            .SingleAsync(t => t.Id == first.TransactionId);
        Assert.Equal(TransactionType.InstallmentCollection, collection.Type);
        Assert.Equal(PaymentMethod.VodafoneCash, collection.PaymentMethod);
        Assert.Equal(TransactionSource.NotificationImport, collection.Source);
        Assert.Equal("VC-123456", collection.ExternalReference);
        Assert.Equal(contact.Id, collection.ContactId);

        var paidInstallment = await db.Set<Installment>().SingleAsync(i => i.Id == installment.Id);
        Assert.Equal(InstallmentStatus.Paid, paidInstallment.Status);
    }

    [Fact]
    public async Task ConfirmAsync_WithoutInstallment_RecordsSaleWithProviderPaymentMethod()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (user, _) = await SeedOwnerAsync(db, "imported5@example.com");

        var request = VodafoneCashRequest(amount: 250m, externalReference: "VC-999");
        request.Provider = ImportedPaymentProvider.InstaPay;
        var created = await service.CreateAsync(user.Id, request);

        var confirmed = await service.ConfirmAsync(user.Id, created.Id, new ConfirmImportedPaymentRequest());

        var transaction = await db.Set<Transaction>().SingleAsync(t => t.Id == confirmed.TransactionId);
        Assert.Equal(TransactionType.Sale, transaction.Type);
        Assert.Equal(PaymentMethod.InstaPay, transaction.PaymentMethod);
        Assert.Equal(TransactionSource.NotificationImport, transaction.Source);
    }

    [Fact]
    public async Task IgnoreAsync_ThenConfirm_ThrowsAndRecordsNothing()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (user, _) = await SeedOwnerAsync(db, "imported6@example.com");

        var created = await service.CreateAsync(user.Id, VodafoneCashRequest());
        var ignored = await service.IgnoreAsync(user.Id, created.Id);
        var ignoredAgain = await service.IgnoreAsync(user.Id, created.Id);

        Assert.Equal(ImportedPaymentStatus.Ignored, ignored.Status);
        Assert.Equal(ImportedPaymentStatus.Ignored, ignoredAgain.Status);

        await Assert.ThrowsAsync<DomainException>(
            () => service.ConfirmAsync(user.Id, created.Id, new ConfirmImportedPaymentRequest()));
        Assert.Equal(0, await db.Set<Transaction>().CountAsync());
    }

    [Fact]
    public async Task OwnerIsolation_OtherOwnerCannotSeeOrConfirmEvent()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (owner, _) = await SeedOwnerAsync(db, "imported7@example.com");
        var (other, _) = await SeedOwnerAsync(db, "imported8@example.com");

        var created = await service.CreateAsync(owner.Id, VodafoneCashRequest());

        var otherList = await service.GetListAsync(other.Id, "pending");
        Assert.Equal(0, otherList.TotalCount);

        await Assert.ThrowsAsync<NotFoundException>(
            () => service.ConfirmAsync(other.Id, created.Id, new ConfirmImportedPaymentRequest()));
        await Assert.ThrowsAsync<NotFoundException>(
            () => service.IgnoreAsync(other.Id, created.Id));
    }

    [Fact]
    public async Task ConfirmAsync_InstallmentOfAnotherOwner_ThrowsNotFound()
    {
        var db = CreateDb();
        var service = CreateService(db);
        var (owner, _) = await SeedOwnerAsync(db, "imported9@example.com");
        var (other, otherShop) = await SeedOwnerAsync(db, "imported10@example.com");
        var (_, otherInstallment) = await SeedInstallmentAsync(
            db, other, otherShop, "محمود علي", "01098765432", 500m);

        var created = await service.CreateAsync(owner.Id, VodafoneCashRequest());

        await Assert.ThrowsAsync<NotFoundException>(() => service.ConfirmAsync(
            owner.Id,
            created.Id,
            new ConfirmImportedPaymentRequest { InstallmentId = otherInstallment.Id }));
    }
}
