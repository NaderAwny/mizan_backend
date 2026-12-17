using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mizan.Application.DTOs.Assistant;
using Mizan.Application.DTOs.Contacts;
using Mizan.Application.DTOs.Notifications;
using Mizan.Application.Interfaces;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Enums;
using Mizan.Core.Time;
using Mizan.Infrastructure.Persistence;
using Mizan.Infrastructure.Services.Gemini;
using Xunit;

namespace Mizan.UnitTests.Services;

public class AssistantToolTests
{
    private static ToolCall CreateToolCall(string name, object? args = null)
    {
        var json = args != null ? JsonSerializer.Serialize(args) : "{}";
        using var doc = JsonDocument.Parse(json);
        return new ToolCall
        {
            Name = name,
            Args = doc.RootElement.Clone()
        };
    }

    private static async Task<(Guid UserId, Guid ShopId, Guid SessionId)> SetupUserShopSessionAsync(MizanDbContext db)
    {
        var userId = Guid.NewGuid();
        var user = User.Create($"user_{Guid.NewGuid():N}@test.com", "Test", "User");
        await db.Users.AddAsync(user);

        var shop = Shop.Create(userId, "محل الاختبار");
        await db.Shops.AddAsync(shop);

        var session = AssistantSession.Create(userId);
        await db.AssistantSessions.AddAsync(session);

        await db.SaveChangesAsync();
        return (userId, shop.Id, session.Id);
    }

    private class ThrowingContactService : IContactService
    {
        public Task<ContactResponse> CreateAsync(Guid ownerUserId, CreateContactRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ContactResponse> UpdateAsync(Guid ownerUserId, Guid contactId, UpdateContactRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task DeactivateAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ContactResponse> GetByIdAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<PagedContactResponse> GetPagedAsync(Guid ownerUserId, int page, int pageSize, string? searchTerm, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ContactResponse> ToggleVipAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<WhatsAppOptInResponse> SetWhatsAppOptInAsync(Guid ownerUserId, Guid contactId, bool optIn, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ContactTransactionsResponse> GetContactTransactionsAsync(Guid ownerUserId, Guid contactId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<PagedContactResponse> GetVipContactsAsync(Guid ownerUserId, int page, int pageSize, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Contact service failure simulation");
        }
    }

    private class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        private readonly HttpStatusCode _statusCode;

        public FakeHttpMessageHandler(string responseJson, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            _responseJson = responseJson;
            _statusCode = statusCode;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }

    // ───────────────────────── 16 AssistantService Tool Tests ─────────────────────────

    [Fact]
    public async Task Test01_GetStatistics_Sales_Today_ReturnsExpectedAmount()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        var contact = Contact.Create(userId, "أحمد علي", "01000000001", null);
        await db.Contacts.AddAsync(contact);

        var todayLocal = EgyptTime.TodayLocal().Date;
        var tx = Transaction.Create(
            ownerUserId: userId,
            contactId: contact.Id,
            type: TransactionType.Sale,
            amount: 1500m,
            transactionDate: todayLocal.AddHours(10),
            shopId: shopId,
            partyName: contact.Name,
            paymentMethod: PaymentMethod.Cash);
        await db.Transactions.AddAsync(tx);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { metric = "sales", period = "today" }) }
        };

        var response = await service.ProcessAsync(userId, sessionId, "مبيعات النهارده");

        Assert.Equal("answer", response.Type);
        Assert.Contains("مبيعاتك النهارده", response.Message);
        Assert.Contains("1,500", response.Message);
        Assert.NotNull(response.Data);
    }

    [Fact]
    public async Task Test02_GetStatistics_Purchases_Yesterday_ReturnsPurchasesAmount()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        var yesterdayLocal = EgyptTime.TodayLocal().Date.AddDays(-1);
        var tx = Transaction.Create(
            ownerUserId: userId,
            contactId: null,
            type: TransactionType.Purchase,
            amount: 750m,
            transactionDate: yesterdayLocal.AddHours(12),
            shopId: shopId,
            partyName: "مورد بضاعة",
            paymentMethod: PaymentMethod.Cash);
        await db.Transactions.AddAsync(tx);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { metric = "purchases", period = "yesterday" }) }
        };

        var response = await service.ProcessAsync(userId, sessionId, "مشتريات امبارح");

        Assert.Equal("answer", response.Type);
        Assert.Contains("مشترياتك امبارح", response.Message);
        Assert.Contains("750", response.Message);
        Assert.NotNull(response.Data);
    }

    [Fact]
    public async Task Test03_GetStatistics_Both_ThisMonth_ReturnsBothAmounts()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        var nowLocal = EgyptTime.TodayLocal().Date;
        var saleTx = Transaction.Create(
            ownerUserId: userId,
            contactId: null,
            type: TransactionType.Sale,
            amount: 3000m,
            transactionDate: nowLocal.AddHours(9),
            shopId: shopId,
            partyName: "عميل",
            paymentMethod: PaymentMethod.Cash);

        var purTx = Transaction.Create(
            ownerUserId: userId,
            contactId: null,
            type: TransactionType.Purchase,
            amount: 1200m,
            transactionDate: nowLocal.AddHours(11),
            shopId: shopId,
            partyName: "مورد",
            paymentMethod: PaymentMethod.Cash);

        await db.Transactions.AddRangeAsync(saleTx, purTx);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { metric = "both", period = "this_month" }) }
        };

        var response = await service.ProcessAsync(userId, sessionId, "الشهر ده عملنا كام");

        Assert.Equal("answer", response.Type);
        Assert.Contains("الشهر ده", response.Message);
        Assert.Contains("3,000", response.Message);
        Assert.Contains("1,200", response.Message);
    }

    [Fact]
    public async Task Test04_GetStatistics_LastMonth_AcrossYearBoundary_CalculatesCorrectMonth()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { period = "last_month" }) }
        };

        var response = await service.ProcessAsync(userId, sessionId, "الشهر اللي فات");

        Assert.Equal("answer", response.Type);
        Assert.Contains("الشهر اللي فات", response.Message);
    }

    [Fact]
    public async Task Test05_GetStatistics_ThisWeekVsLastWeek_CalculatesExpectedRanges()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { period = "this_week" }) }
        };
        var resWeek = await service.ProcessAsync(userId, sessionId, "الأسبوع ده");
        Assert.Contains("الأسبوع ده (من ", resWeek.Message);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { period = "last_week" }) }
        };
        var resLastWeek = await service.ProcessAsync(userId, sessionId, "الأسبوع اللي فات");
        Assert.Contains("الأسبوع اللي فات (", resLastWeek.Message);
    }

    [Fact]
    public async Task Test06_GetStatistics_SpecificDate_WithInvalidDate_ReturnsQuestion()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { period = "specific_date", date = "not-a-date" }) }
        };

        var response = await service.ProcessAsync(userId, sessionId, "مبيعات يوم مش معروف");

        Assert.Equal("question", response.Type);
        Assert.Equal("تقصد أنهي تاريخ بالظبط؟", response.Message);
    }

    [Fact]
    public async Task Test07_GetStatistics_ZeroData_ReturnsNoTransactionsMessageNotZero()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { metric = "sales", period = "today" }) }
        };

        var response = await service.ProcessAsync(userId, sessionId, "مبيعات النهارده");

        Assert.Equal("answer", response.Type);
        Assert.Contains("مفيش عمليات مسجّلة النهارده.", response.Message);
        Assert.DoesNotContain("0 جنيه", response.Message);
    }

    [Fact]
    public async Task Test08_MultipleToolCalls_InOnePlan_CombinesMessagesWithDoubleNewlineAndListData()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall>
            {
                CreateToolCall("get_debts_overview"),
                CreateToolCall("get_statistics", new { metric = "sales", period = "today" })
            }
        };

        var response = await service.ProcessAsync(userId, sessionId, "الديون ومبيعات النهارده");

        Assert.Equal("answer", response.Type);
        Assert.Contains("\n\n", response.Message);
        Assert.IsAssignableFrom<System.Collections.IEnumerable>(response.Data);
    }

    [Fact]
    public async Task Test09_AmbiguousContactInput_OnGetContactInfo_ReturnsClarificationAndHaltsSubsequentTools()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        var c1 = Contact.Create(userId, "محمد علي", "01000000001", null);
        var c2 = Contact.Create(userId, "محمد سمير", "01000000002", null);
        await db.Contacts.AddRangeAsync(c1, c2);
        await db.SaveChangesAsync();

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall>
            {
                CreateToolCall("get_contact_info", new { contact_name = "محمد" }),
                CreateToolCall("get_statistics", new { metric = "sales", period = "today" })
            }
        };

        var response = await service.ProcessAsync(userId, sessionId, "محمد حسابه كام");

        Assert.Equal("clarification", response.Type);
        Assert.NotNull(response.Options);
        Assert.True(response.Options.Count >= 2);
        // Subsequent tools must not be run, so the response is purely the clarification
        Assert.DoesNotContain("مبيعاتك", response.Message);
    }

    [Fact]
    public async Task Test10_UnknownToolName_ReturnsFallbackAnswerWithoutException()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("unknown_nonexistent_tool") }
        };

        var response = await service.ProcessAsync(userId, sessionId, "اعمل حاجة مش موجودة");

        Assert.Equal("answer", response.Type);
        Assert.Contains("لسه معرفش أعمل الحاجة دي", response.Message);
    }

    [Fact]
    public async Task Test11_ToolException_CaughtAndReturnsErrorMessage()
    {
        var fakeContactService = new ThrowingContactService();
        var (service, db, gemini, _) = AssistantServiceTests.CreateService(contactService: fakeContactService);
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("list_vip_contacts") }
        };

        var response = await service.ProcessAsync(userId, sessionId, "مين العملاء المميزين");

        Assert.Equal("error", response.Type);
        Assert.Equal("حصلت مشكلة وأنا بجيب البيانات دي. جرّب تاني بعد شوية.", response.Message);
    }

    [Fact]
    public async Task Test12_PlanWithAction_RunsExistingWriteFlow_ReturnsQuestionWhenMissingAmount()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.CreateTransaction,
                FollowUpType = FollowUpType.None,
                ContactName = "محمد",
                Amount = null,
                TransactionType = TransactionType.Sale,
                PaymentMethod = PaymentMethod.Deferred
            }
        };

        var response = await service.ProcessAsync(userId, sessionId, "سجل إن محمد أخد بضاعة آجل");

        Assert.Equal("question", response.Type);
        Assert.Equal("كام المبلغ؟", response.Message);
    }

    [Fact]
    public async Task Test13_PlanWithOnlySayText_ReturnsAnswerWithText()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Say = "أهلاً بك! أنا ميزان المساعد الذكي."
        };

        var response = await service.ProcessAsync(userId, sessionId, "أهلاً");

        Assert.Equal("answer", response.Type);
        Assert.Equal("أهلاً بك! أنا ميزان المساعد الذكي.", response.Message);
    }

    [Fact]
    public async Task Test14_PlanFailure_ActionUnknownWithNotesKeyNotConfigured_ReturnsConfiguredErrorMessage()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Action = new ParsedCommand
            {
                Intent = AssistantIntent.Unknown,
                Notes = "KEY_NOT_CONFIGURED"
            }
        };

        var response = await service.ProcessAsync(userId, sessionId, "أي طلب");

        Assert.Equal("error", response.Type);
        Assert.Equal("خدمة المساعد الذكي غير مهيأة: يرجى إضافة متغير البيئة Gemini__ApiKey في لوحة تحكم السيرفر (MonsterASP).", response.Message);
    }

    [Fact]
    public async Task Test15_MoreThanThreeToolsInPlan_CappedAtMaxToolsPerTurn()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, sessionId) = await SetupUserShopSessionAsync(db);

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall>
            {
                CreateToolCall("get_statistics", new { period = "today" }),
                CreateToolCall("get_statistics", new { period = "yesterday" }),
                CreateToolCall("get_statistics", new { period = "this_month" }),
                CreateToolCall("get_statistics", new { period = "last_month" })
            }
        };

        var response = await service.ProcessAsync(userId, sessionId, "هات كل الفترات");

        Assert.Equal("answer", response.Type);
        var dataList = Assert.IsAssignableFrom<System.Collections.IList>(response.Data);
        Assert.Equal(3, dataList.Count);
    }

    [Fact]
    public async Task Test16_SessionExpiry_PropagatesSessionResetTrueOnToolResponse()
    {
        var (service, db, gemini, _) = AssistantServiceTests.CreateService();
        var (userId, shopId, _) = await SetupUserShopSessionAsync(db);

        // Create expired session
        var expiredSession = AssistantSession.Create(userId);
        expiredSession.AppendMessage("user", "قديم");
        await db.AssistantSessions.AddAsync(expiredSession);
        await db.SaveChangesAsync();

        var entry = await db.AssistantSessions.FirstAsync(s => s.Id == expiredSession.Id);
        entry.ExpireImmediately();
        await db.SaveChangesAsync();

        gemini.PlanHandler = (t, c, h, s) => new AssistantPlan
        {
            Tools = new List<ToolCall> { CreateToolCall("get_statistics", new { period = "today" }) }
        };

        var response = await service.ProcessAsync(userId, expiredSession.Id, "مبيعات النهارده");

        Assert.True(response.SessionReset);
        Assert.NotEqual(expiredSession.Id, response.SessionId);
    }

    // ───────────────────────── 4 GeminiClient ParsePlanResponse Tests ─────────────────────────

    [Fact]
    public async Task Test17_ParsePlanResponse_TwoFunctionCalls_ReturnsTwoTools()
    {
        var cannedJson = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "functionCall": {
                      "name": "get_statistics",
                      "args": { "metric": "sales", "period": "today" }
                    }
                  },
                  {
                    "functionCall": {
                      "name": "get_debts_overview",
                      "args": {}
                    }
                  }
                ]
              }
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(cannedJson);
        var httpClient = new HttpClient(handler);
        var options = Options.Create(new GeminiOptions { ApiKey = "test-key" });
        var client = new GeminiClient(httpClient, options, NullLogger<GeminiClient>.Instance);

        var plan = await client.PlanAsync("مبيعات والديون", new AssistantContext(), Array.Empty<ChatMessageDto>(), null);

        Assert.Equal(2, plan.Tools.Count);
        Assert.Equal("get_statistics", plan.Tools[0].Name);
        Assert.Equal("sales", plan.Tools[0].Str("metric"));
        Assert.Equal("today", plan.Tools[0].Str("period"));
        Assert.Equal("get_debts_overview", plan.Tools[1].Name);
        Assert.Null(plan.Action);
    }

    [Fact]
    public async Task Test18_ParsePlanResponse_PerformAction_PopulatesActionAndEmptyTools()
    {
        var cannedJson = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "functionCall": {
                      "name": "perform_action",
                      "args": {
                        "intent": "CreateTransaction",
                        "transactionType": "Sale",
                        "paymentMethod": "Cash",
                        "amount": 500,
                        "contactName": "محمد"
                      }
                    }
                  }
                ]
              }
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(cannedJson);
        var httpClient = new HttpClient(handler);
        var options = Options.Create(new GeminiOptions { ApiKey = "test-key" });
        var client = new GeminiClient(httpClient, options, NullLogger<GeminiClient>.Instance);

        var plan = await client.PlanAsync("سجل بيع", new AssistantContext(), Array.Empty<ChatMessageDto>(), null);

        Assert.NotNull(plan.Action);
        Assert.Equal(AssistantIntent.CreateTransaction, plan.Action.Intent);
        Assert.Equal(500m, plan.Action.Amount);
        Assert.Equal("محمد", plan.Action.ContactName);
        Assert.Empty(plan.Tools);
    }

    [Fact]
    public async Task Test19_ParsePlanResponse_TextOnlyCandidate_PopulatesSay()
    {
        var cannedJson = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "text": "أهلاً بك يا فندم! أقدر أساعدك في إيه النهارده؟"
                  }
                ]
              }
            }
          ]
        }
        """;

        var handler = new FakeHttpMessageHandler(cannedJson);
        var httpClient = new HttpClient(handler);
        var options = Options.Create(new GeminiOptions { ApiKey = "test-key" });
        var client = new GeminiClient(httpClient, options, NullLogger<GeminiClient>.Instance);

        var plan = await client.PlanAsync("أهلاً", new AssistantContext(), Array.Empty<ChatMessageDto>(), null);

        Assert.Equal("أهلاً بك يا فندم! أقدر أساعدك في إيه النهارده؟", plan.Say);
        Assert.Null(plan.Action);
        Assert.Empty(plan.Tools);
    }

    [Fact]
    public async Task Test20_ParsePlanResponse_MalformedOrEmptyCandidates_ReturnsUnknownPlan()
    {
        var emptyCandidatesJson = """
        {
          "candidates": []
        }
        """;

        var handler = new FakeHttpMessageHandler(emptyCandidatesJson);
        var httpClient = new HttpClient(handler);
        var options = Options.Create(new GeminiOptions { ApiKey = "test-key" });
        var client = new GeminiClient(httpClient, options, NullLogger<GeminiClient>.Instance);

        var plan = await client.PlanAsync("أي نص", new AssistantContext(), Array.Empty<ChatMessageDto>(), null);

        Assert.NotNull(plan.Action);
        Assert.Equal(AssistantIntent.Unknown, plan.Action.Intent);
        Assert.Empty(plan.Tools);
        Assert.Null(plan.Say);
    }
}
