using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Company;
using Mizan.Application.DTOs.CompanyFlow;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Interfaces;
using Mizan.Infrastructure.Persistence;
using Mizan.Infrastructure.Persistence.Repositories;
using Xunit;

namespace Mizan.UnitTests.Services;

public class CompanyServiceTests
{
    private sealed class Fixture
    {
        public MizanDbContext Db = null!;
        public Guid OwnerId;
        public Contact Contact = null!;
        public Installment Installment = null!;
        public CompanyRepository Repo = null!;
        public CompanyFlowRepository FlowRepo = null!;
        public CompanyService Company = null!;
        public CustomerCardService Card = null!;
    }

    private static async Task<Fixture> CreateFixtureAsync()
    {
        var options = new DbContextOptionsBuilder<MizanDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new MizanDbContext(options);
        var user = User.Create("owner@test.com", "صاحب", "المحل", "shop_owner");
        await db.Users.AddAsync(user);
        var shop = Shop.Create(user.Id, "محل الاختبار");
        await db.Shops.AddAsync(shop);
        var contact = Contact.Create(user.Id, "أحمد", "01012345678", null);
        await db.Contacts.AddAsync(contact);
        var transaction = Transaction.Create(
            user.Id, contact.Id, TransactionType.Sale, 1000m, DateTime.UtcNow.AddDays(-40),
            isInstallment: true, installmentPlanMode: InstallmentPlanMode.Automatic,
            shopId: shop.Id, partyName: "أحمد", paymentMethod: PaymentMethod.Deferred);
        await db.Transactions.AddAsync(transaction);
        var installment = Installment.CreateSingle(
            transaction.Id, 1, 500m, DateTime.UtcNow.AddDays(-3));
        await db.Installments.AddAsync(installment);
        await db.SaveChangesAsync();

        var repo = new CompanyRepository(db);
        var flowRepo = new CompanyFlowRepository(db);
        var replyHandler = new CompanyReplyHandler(repo);
        return new Fixture
        {
            Db = db,
            OwnerId = user.Id,
            Contact = contact,
            Installment = installment,
            Repo = repo,
            FlowRepo = flowRepo,
            Company = new CompanyService(repo, flowRepo,
                Options.Create(new TelegramOptions()), Options.Create(new WebPushOptions())),
            Card = new CustomerCardService(repo, replyHandler,
                Options.Create(new CompanyOptions { PublicBaseUrl = "https://example.test" }),
                Options.Create(new WebPushOptions()))
        };
    }

    // ── حارس القواعد ──
    [Fact]
    public void Guardrails_BlocksOutsideEgyptWorkHours_AndOptOut_AndDailyLimit()
    {
        // 20:00 UTC = 22:00/23:00 مصر — خارج 9-21
        var night = new DateTime(2026, 12, 19, 20, 0, 0, DateTimeKind.Utc);
        Assert.False(CompanyGuardrails.Evaluate(night, 9, 21, false, true, true, 0, 1, false).Allowed);
        // 10:00 UTC = 12:00/13:00 مصر — داخل ساعات الشغل
        var noon = new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);
        Assert.True(CompanyGuardrails.Evaluate(noon, 9, 21, false, true, true, 0, 1, false).Allowed);
        Assert.False(CompanyGuardrails.Evaluate(noon, 9, 21, true, true, true, 0, 1, false).Allowed);
        Assert.False(CompanyGuardrails.Evaluate(noon, 9, 21, false, false, true, 0, 1, false).Allowed);
        Assert.False(CompanyGuardrails.Evaluate(noon, 9, 21, false, true, false, 0, 1, false).Allowed);
        Assert.False(CompanyGuardrails.Evaluate(noon, 9, 21, false, true, true, 1, 1, false).Allowed);
        Assert.False(CompanyGuardrails.Evaluate(noon, 9, 21, false, true, true, 0, 1, true).Allowed);
    }

    [Theory]
    [InlineData("هدفع بكرة", "pay_tomorrow")]
    [InlineData("دفعت خلاص", "paid")]
    [InlineData("عندي ظرف صعب", "circumstance")]
    [InlineData("/stop", "opt_out")]
    [InlineData("تمام", "unknown")]
    public void ReplyClassifier_UnderstandsArabicReplies(string text, string expected)
        => Assert.Equal(expected, CustomerReplyClassifier.Classify(text));

    [Fact]
    public void Templates_AllValidateWithAllowedNodes()
    {
        foreach (var template in CompanyFlowTemplates.All)
            CompanyFlowService.ValidateDefinition(CompanyFlowTemplates.BuildDefinitionJson(template.Id));
        Assert.Equal(4, CompanyFlowTemplates.All.Length);
    }

    // ── شات الفلو: fallback محلي + Gemini مقيد ──
    private sealed class FakeFlowRepo : ICompanyFlowRepository
    {
        public Task<CompanyFlow?> GetByOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken = default)
            => Task.FromResult<CompanyFlow?>(null);
        public Task AddAsync(CompanyFlow flow, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveChangesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<OverdueInstallmentRow>> GetOverdueInstallmentsAsync(
            Guid ownerUserId, DateTime nowUtc, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OverdueInstallmentRow>>(Array.Empty<OverdueInstallmentRow>());
    }

    private sealed class FakeGemini : IGeminiClient
    {
        private readonly string? _response;
        public FakeGemini(string? response) => _response = response;
        public Task<ParsedCommand> ParseCommandAsync(string text, AssistantContext context,
            IReadOnlyList<ChatMessageDto> history, SessionState? state, CancellationToken cancellationToken = default)
            => Task.FromResult(new ParsedCommand { Intent = AssistantIntent.Unknown });
        public Task<string?> GenerateTextAsync(string systemInstruction, string userText,
            CancellationToken cancellationToken = default)
            => Task.FromResult(_response);
    }

    [Fact]
    public async Task FlowChat_LocalFallback_AddsAndExplains()
    {
        var service = new CompanyFlowService(new FakeFlowRepo(), new FakeGemini(null));
        var result = await service.ChatAsync(Guid.NewGuid(), new CompanyFlowChatRequest
        {
            Message = "اشرح الفلو",
            FlowJson = CompanyFlowTemplates.BuildDefinitionJson("collect-overdue")
        });
        Assert.False(result.UsedGemini);
        Assert.Contains("الفلو هيمشي", result.Explanation);
    }

    [Fact]
    public async Task FlowChat_GeminiWithDisallowedNode_FallsBackLocally()
    {
        var bad = """{"reply":"تمام","explanation":"شرح","flow":{"nodes":[{"id":"n1","type":"send_whatsapp_now"}],"edges":[]}}""";
        var service = new CompanyFlowService(new FakeFlowRepo(), new FakeGemini(bad));
        var result = await service.ChatAsync(Guid.NewGuid(), new CompanyFlowChatRequest
        {
            Message = "كمّل على الفلو",
            FlowJson = """{"nodes":[{"id":"n1","type":"trigger_overdue"}],"edges":[]}"""
        });
        Assert.False(result.UsedGemini);
        CompanyFlowService.ValidateDefinition(result.Flow.GetRawText());
    }

    [Fact]
    public async Task FlowChat_GeminiValid_UsedAndValidated()
    {
        var good = """{"reply":"ضفت كارت العميل","explanation":"هيتبعت تذكير","flow":{"nodes":[{"id":"n1","type":"trigger_overdue","x":700,"y":60,"title":"متأخر"},{"id":"n2","type":"customer_card","x":500,"y":60,"title":"كارت"}],"edges":[{"from":"n1","to":"n2"}]}}""";
        var service = new CompanyFlowService(new FakeFlowRepo(), new FakeGemini(good));
        var result = await service.ChatAsync(Guid.NewGuid(), new CompanyFlowChatRequest
        {
            Message = "ضيف كارت عميل",
            FlowJson = """{"nodes":[{"id":"n1","type":"trigger_overdue"}],"edges":[]}"""
        });
        Assert.True(result.UsedGemini);
        Assert.Contains("كارت", result.Reply);
    }

    // ── كارت العميل + موافقة ──
    [Fact]
    public async Task CustomerCard_PaidReply_CreatesApprovalOnly_ThenOwnerApprovesIdempotently()
    {
        var f = await CreateFixtureAsync();
        var link = await f.Card.CreateLinkAsync(f.OwnerId, f.Contact.Id);
        Assert.Contains("/customer-card/", link.Url);

        var card = await f.Card.GetCardAsync(link.Token);
        Assert.Equal("أحمد", card.CustomerName);
        Assert.Equal(500m, card.Amount);
        Assert.Equal("overdue", card.Status);
        Assert.True(card.CanReply);

        await f.Card.ReplyAsync(link.Token, new CustomerCardReplyRequest { Reply = "paid" });

        // «دفعت» لا تسجل فلوس وحدها
        var installment = await f.Db.Installments.FindAsync(f.Installment.Id);
        Assert.NotEqual(InstallmentStatus.Paid, installment!.Status);
        var approvals = await f.Company.GetApprovalsAsync(f.OwnerId, "pending");
        var approval = Assert.Single(approvals);

        var approved = await f.Company.ApproveAsync(f.OwnerId, approval.Id);
        Assert.Equal("approved", approved.Status);
        installment = await f.Db.Installments.FindAsync(f.Installment.Id);
        Assert.Equal(InstallmentStatus.Paid, installment!.Status);

        // idempotent: ضغطة تانية لا تكرر ولا ترمي
        var again = await f.Company.ApproveAsync(f.OwnerId, approval.Id);
        Assert.Equal("approved", again.Status);

        var dashboard = await f.Company.GetDashboardAsync(f.OwnerId);
        Assert.Equal(500m, dashboard.CollectedThisMonth);
        Assert.Equal(1, dashboard.CollectedInstallmentsCount);
        Assert.Equal(0, dashboard.PendingApprovalsCount);
    }

    [Fact]
    public async Task CustomerCard_PayTomorrow_CreatesPromise()
    {
        var f = await CreateFixtureAsync();
        var link = await f.Card.CreateLinkAsync(f.OwnerId, f.Contact.Id);
        await f.Card.ReplyAsync(link.Token, new CustomerCardReplyRequest { Reply = "pay_tomorrow" });
        var promises = await f.Repo.ActivePromisesAsync(f.OwnerId);
        Assert.Single(promises);
        var dashboard = await f.Company.GetDashboardAsync(f.OwnerId);
        Assert.Equal(1, dashboard.PromisesTomorrowCount);
    }

    [Fact]
    public async Task Transfer_CreatesApprovalWithSuggestedMatch_WithoutRecording()
    {
        var f = await CreateFixtureAsync();
        var approval = await f.Company.CreateTransferAsync(f.OwnerId, new CreateTransferRequest
        {
            Amount = 500m,
            SenderName = "أحمد",
            Channel = "instapay",
            Reference = "REF1"
        });
        Assert.Equal("pending", approval.Status);
        Assert.Equal(f.Installment.Id, approval.InstallmentId);
        var installment = await f.Db.Installments.FindAsync(f.Installment.Id);
        Assert.NotEqual(InstallmentStatus.Paid, installment!.Status);
    }

    [Fact]
    public async Task Suggestions_FromRealData_AcceptModifiesFlow_DismissHides()
    {
        var f = await CreateFixtureAsync();
        // فلو بلا كارت عميل
        await f.Db.CompanyFlows.AddAsync(CompanyFlow.Create(f.OwnerId, "حصّل فلوسي", false,
            """{"nodes":[{"id":"n1","type":"trigger_overdue"}],"edges":[]}"""));
        await f.Db.SaveChangesAsync();

        var suggestions = await f.Company.GetSuggestionsAsync(f.OwnerId);
        Assert.Contains(suggestions, s => s.Id == "add-customer-card");

        var accepted = await f.Company.AcceptSuggestionAsync(f.OwnerId, "add-customer-card");
        Assert.Contains("customer_card", accepted.Flow.DefinitionJson);

        var after = await f.Company.GetSuggestionsAsync(f.OwnerId);
        Assert.DoesNotContain(after, s => s.Id == "add-customer-card");

        var dismissTarget = after.FirstOrDefault();
        if (dismissTarget != null)
        {
            await f.Company.DismissSuggestionAsync(f.OwnerId, dismissTarget.Id);
            var final = await f.Company.GetSuggestionsAsync(f.OwnerId);
            Assert.DoesNotContain(final, s => s.Id == dismissTarget.Id);
        }
    }

    [Fact]
    public async Task StopAndStart_ToggleCompanyHonestly()
    {
        var f = await CreateFixtureAsync();
        var started = await f.Company.StartAsync(f.OwnerId);
        Assert.True(started.IsActive);
        var stopped = await f.Company.StopAllAsync(f.OwnerId);
        Assert.False(stopped.IsActive);
        var activity = await f.Company.GetActivityAsync(f.OwnerId);
        Assert.Contains(activity, a => a.Type == "company_stopped");
    }

    // ── يا ميزان متعدد ──
    [Fact]
    public void AssistantParser_MultiRequest_ContactInstallmentFlow()
    {
        var plan = AssistantService.ParseMultiRequest(
            "ضيف عميل أحمد موبايله 01012345678 واعمل قسط 3000 جنيه على 3 أقساط واعمل فلو الشركة");
        Assert.NotNull(plan);
        Assert.Equal(3, plan!.Steps.Count);
        Assert.Equal("create_contact", plan.Steps[0].Kind);
        Assert.Equal("01012345678", plan.Steps[0].PhoneNumber);
        Assert.Equal("create_installment", plan.Steps[1].Kind);
        Assert.Equal(3000m, plan.Steps[1].Amount);
        Assert.Equal(3, plan.Steps[1].InstallmentsCount);
        Assert.Equal("create_flow", plan.Steps[2].Kind);
    }

    [Fact]
    public void AssistantParser_SingleRequest_NotMulti()
    {
        Assert.Null(AssistantService.ParseMultiRequest("مبيعات النهارده كام؟"));
        Assert.Null(AssistantService.ParseMultiRequest("ضيف عميل أحمد"));
    }
}
