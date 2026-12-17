using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Mizan.API.Controllers;
using Mizan.Application.DTOs.Reminders;
using Mizan.Application.DTOs.WhatsApp;
using Mizan.Application.Interfaces;
using Xunit;

namespace Mizan.UnitTests.Services;

/// <summary>GET /api/reminders/settings — حالات منطقية فقط، من غير تسريب أسرار.</summary>
public class ReminderSettingsTests
{
    private class FakeReminderQueueService : IReminderQueueService
    {
        public Task<TodayReminderQueueResponse> GetTodayQueueAsync(Guid ownerUserId, CancellationToken cancellationToken = default)
            => Task.FromResult(new TodayReminderQueueResponse());

        public Task<ReminderActionResponse> MarkSentAsync(Guid ownerUserId, Guid reminderId, CancellationToken cancellationToken = default)
            => Task.FromResult(new ReminderActionResponse());

        public Task<ReminderActionResponse> SkipAsync(Guid ownerUserId, Guid reminderId, string? reason, CancellationToken cancellationToken = default)
            => Task.FromResult(new ReminderActionResponse());
    }

    private static (bool Success, ReminderSettingsResponse Data, string Json) GetSettings(WhatsAppApiOptions options)
    {
        var controller = new RemindersController(
            new FakeReminderQueueService(), Options.Create(options));

        var result = Assert.IsType<OkObjectResult>(controller.GetSettings());
        string json = JsonSerializer.Serialize(
            result.Value, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var data = JsonSerializer.Deserialize<ReminderSettingsResponse>(
            root.GetProperty("data").GetRawText(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        return (root.GetProperty("success").GetBoolean(), data, json);
    }

    [Fact]
    public void GetSettings_NotConfigured_ManualOnly()
    {
        var (success, data, _) = GetSettings(new WhatsAppApiOptions { Enabled = false });

        Assert.True(success);
        Assert.False(data.WhatsAppApiConfigured);
        Assert.False(data.AutoSendEnabled);
        Assert.True(data.ManualSendEnabled);
    }

    [Fact]
    public void GetSettings_EnabledButIncomplete_NotConfigured()
    {
        var (_, data, _) = GetSettings(new WhatsAppApiOptions
        {
            Enabled = true,
            PhoneNumberId = "123",
            // AccessToken/TemplateName ناقصين
        });

        Assert.False(data.WhatsAppApiConfigured);
        Assert.False(data.AutoSendEnabled);
        Assert.True(data.ManualSendEnabled);
    }

    [Fact]
    public void GetSettings_FullyConfigured_AutoEnabled_AndNoSecretsLeak()
    {
        var (_, data, json) = GetSettings(new WhatsAppApiOptions
        {
            Enabled = true,
            PhoneNumberId = "123456",
            AccessToken = "secret-token-value",
            TemplateName = "installment_reminder",
            AppSecret = "secret-app-value",
            VerifyToken = "secret-verify-value",
            DailyMessageCapPerOwner = 50
        });

        Assert.True(data.WhatsAppApiConfigured);
        Assert.True(data.AutoSendEnabled);
        Assert.True(data.ManualSendEnabled);
        Assert.DoesNotContain("secret-token-value", json);
        Assert.DoesNotContain("secret-app-value", json);
        Assert.DoesNotContain("secret-verify-value", json);
        Assert.DoesNotContain("123456", json);
    }
}
