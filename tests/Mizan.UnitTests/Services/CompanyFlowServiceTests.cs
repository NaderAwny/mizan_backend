using Mizan.Application.DTOs.CompanyFlow;
using Mizan.Application.Services;
using Mizan.Core.Entities;
using Mizan.Core.Exceptions;
using Mizan.Core.Interfaces;
using Xunit;

namespace Mizan.UnitTests.Services;

public class CompanyFlowServiceTests
{
    private const string ValidDefinition =
        """{"nodes":[{"id":"n1","type":"trigger_overdue","x":700,"y":60},{"id":"n2","type":"customer_card","x":500,"y":60}],"edges":[{"from":"n1","to":"n2"}]}""";

    private sealed class FakeRepository : ICompanyFlowRepository
    {
        public CompanyFlow? Stored { get; private set; }
        public List<OverdueInstallmentRow> Overdue { get; } = new();

        public Task<CompanyFlow?> GetByOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken = default)
            => Task.FromResult(Stored);

        public Task AddAsync(CompanyFlow flow, CancellationToken cancellationToken = default)
        {
            Stored = flow;
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<OverdueInstallmentRow>> GetOverdueInstallmentsAsync(
            Guid ownerUserId, DateTime nowUtc, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OverdueInstallmentRow>>(Overdue);
    }

    [Fact]
    public void ValidateDefinition_AcceptsKnownNodesAndEdges()
    {
        CompanyFlowService.ValidateDefinition(ValidDefinition);
    }

    [Theory]
    [InlineData("""{"nodes":[{"id":"n1","type":"send_whatsapp_now"}]}""")]
    [InlineData("""{"nodes":[{"id":"n1","type":"telegram"},{"id":"n1","type":"telegram"}]}""")]
    [InlineData("""{"nodes":[{"id":"n1","type":"telegram"}],"edges":[{"from":"n1","to":"missing"}]}""")]
    [InlineData("""{"nodes":[]}""")]
    [InlineData("not json")]
    public void ValidateDefinition_RejectsUnsafeDefinitions(string definition)
    {
        Assert.Throws<DomainException>(() => CompanyFlowService.ValidateDefinition(definition));
    }

    [Fact]
    public async Task SaveFlow_CreatesThenUpdatesSameFlow()
    {
        var repository = new FakeRepository();
        var service = new CompanyFlowService(repository);
        var ownerId = Guid.NewGuid();

        var created = await service.SaveFlowAsync(ownerId, new SaveCompanyFlowRequest
        {
            Name = "حصّل فلوسي",
            Enabled = false,
            DefinitionJson = ValidDefinition
        });
        var updated = await service.SaveFlowAsync(ownerId, new SaveCompanyFlowRequest
        {
            Name = "حصّل فلوسي",
            Enabled = true,
            DefinitionJson = ValidDefinition
        });

        Assert.False(created.Enabled);
        Assert.True(updated.Enabled);
        Assert.NotNull(repository.Stored);
    }

    [Fact]
    public async Task DryRun_NeverSends_AndReportsOverdue()
    {
        var repository = new FakeRepository();
        repository.Overdue.Add(new OverdueInstallmentRow(
            "أحمد", 500m, DateTime.UtcNow.AddDays(-3), "01000000000", null));
        var service = new CompanyFlowService(repository);

        var result = await service.DryRunAsync(Guid.NewGuid());

        Assert.False(result.Sent);
        var recipient = Assert.Single(result.Recipients);
        Assert.Equal("أحمد", recipient.CustomerName);
        Assert.True(recipient.HasPhone);
        Assert.False(recipient.HasEmail);
        Assert.Contains("أحمد", result.SampleMessage);
    }

    [Fact]
    public async Task DryRun_NoOverdue_ReturnsHonestEmpty()
    {
        var service = new CompanyFlowService(new FakeRepository());

        var result = await service.DryRunAsync(Guid.NewGuid());

        Assert.False(result.Sent);
        Assert.Empty(result.Recipients);
        Assert.Equal(string.Empty, result.SampleMessage);
    }
}
