using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Mizan.Core.Exceptions;
using Mizan.Infrastructure.Services.Email;
using Xunit;

namespace Mizan.UnitTests.Services;

/// <summary>
/// اختبارات EmailService على Brevo الحالي (HttpClient) — من غير أي إرسال فعلي.
/// النصوص بنفس قاعدة الإشعارات: العنوان فيه الاسم والمبلغ، والمتن فيه خطوة جاية.
/// </summary>
public class EmailServiceTests
{
    private class FakeHttpMessageHandler : HttpMessageHandler
    {
        public HttpStatusCode StatusCodeToReturn { get; set; } = HttpStatusCode.Accepted;
        public Exception? ExceptionToThrow { get; set; }
        public List<string> RequestBodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (ExceptionToThrow != null)
                throw ExceptionToThrow;

            RequestBodies.Add(request.Content == null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));

            return new HttpResponseMessage(StatusCodeToReturn)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
        }

        public JsonElement LastJson()
        {
            using var document = JsonDocument.Parse(RequestBodies.Single());
            return document.RootElement.Clone();
        }
    }

    private class FakeHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public FakeHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private static (EmailService Service, FakeHttpMessageHandler Handler) CreateService(
        bool useMockInDevelopment = false,
        string senderEmail = "no-reply@mizanapp.com",
        string senderName = "Mizan")
    {
        var options = Options.Create(new EmailOptions
        {
            ApiKey = "fake-test-key",
            SenderEmail = senderEmail,
            SenderName = senderName,
            UseMockInDevelopment = useMockInDevelopment
        });

        var handler = new FakeHttpMessageHandler();
        var service = new EmailService(
            options,
            new FakeHttpClientFactory(handler),
            NullLogger<EmailService>.Instance);

        return (service, handler);
    }

    [Fact]
    public async Task SendOtpEmailAsync_WhenMockModeEnabled_ReturnsTrueWithoutCallingBrevo()
    {
        var (service, handler) = CreateService(useMockInDevelopment: true);

        var result = await service.SendOtpEmailAsync("test@example.com", "123456");

        Assert.True(result);
        Assert.Empty(handler.RequestBodies);
    }

    [Fact]
    public async Task SendInstallmentReminderEmailAsync_WhenMockModeEnabled_ReturnsTrueWithoutCallingBrevo()
    {
        var (service, handler) = CreateService(useMockInDevelopment: true);

        var result = await service.SendInstallmentReminderEmailAsync(
            "test@example.com", "أحمد", "محمد", 500m, DateTime.UtcNow.AddDays(1), 1);

        Assert.True(result);
        Assert.Empty(handler.RequestBodies);
    }

    [Fact]
    public async Task SendOtpEmailAsync_WhenBrevoReturns2xx_ReturnsTrue()
    {
        var (service, handler) = CreateService();

        var result = await service.SendOtpEmailAsync("user@example.com", "654321");

        Assert.True(result);
        var json = handler.LastJson();
        Assert.Equal("no-reply@mizanapp.com", json.GetProperty("sender").GetProperty("email").GetString());
        Assert.Contains("654321", json.GetProperty("textContent").GetString());
        Assert.Contains("654321", json.GetProperty("htmlContent").GetString());
    }

    [Fact]
    public async Task SendOtpEmailAsync_WhenBrevoReturnsNon2xx_ReturnsFalseWithoutThrowing()
    {
        var (service, handler) = CreateService();
        handler.StatusCodeToReturn = HttpStatusCode.Unauthorized;

        var result = await service.SendOtpEmailAsync("user@example.com", "654321");

        Assert.False(result);
        Assert.Single(handler.RequestBodies);
    }

    [Fact]
    public async Task SendOtpEmailAsync_WhenNetworkExceptionOccurs_ReturnsFalseWithoutThrowing()
    {
        var (service, handler) = CreateService();
        handler.ExceptionToThrow = new HttpRequestException("DNS resolution failed");

        var result = await service.SendOtpEmailAsync("user@example.com", "654321");

        Assert.False(result);
    }

    [Fact]
    public async Task SendInstallmentReminderEmailAsync_SubjectHasContactAndAmount_BodyHasNextStep()
    {
        var (service, handler) = CreateService();
        var dueDate = DateTime.UtcNow.AddDays(2);

        var result = await service.SendInstallmentReminderEmailAsync(
            "user@example.com", "علي", "خالد", 1200m, dueDate, 2);

        Assert.True(result);
        var json = handler.LastJson();
        Assert.Equal(
            "خالد عنده قسط 1,200 جنيه بعد يومين — ميزان",
            json.GetProperty("subject").GetString());

        var plain = json.GetProperty("textContent").GetString();
        var html = json.GetProperty("htmlContent").GetString();
        Assert.Contains("1,200 جنيه", plain);
        Assert.Contains("ابعت تذكير واتساب لخالد", plain);
        Assert.Contains("1,200 جنيه", html);
        Assert.DoesNotContain(dueDate.ToString("yyyy-MM-dd"), plain);
        Assert.DoesNotContain("للطرف", plain);
    }

    [Fact]
    public async Task SendInstallmentReminderToContactEmailAsync_SubjectAndBodyAreRespectfulWithConfirmationStep()
    {
        var (service, handler) = CreateService();
        var dueDate = DateTime.UtcNow.AddDays(-3);

        var result = await service.SendInstallmentReminderToContactEmailAsync(
            "contact@example.com", "خالد", "محل النور", 1500m, dueDate, -3);

        Assert.True(result);
        var json = handler.LastJson();
        Assert.Equal(
            "قسطك لمحل النور 1,500 جنيه متأخر 3 أيام — ميزان",
            json.GetProperty("subject").GetString());

        var plain = json.GetProperty("textContent").GetString();
        Assert.Contains("مرحباً خالد", plain);
        Assert.Contains("تأكيد الدفع", plain);
        Assert.DoesNotContain(dueDate.ToString("yyyy-MM-dd"), plain);
    }

    [Fact]
    public async Task SendInstallmentReminderEmailAsync_WhenBrevoReturnsNon2xx_ReturnsFalseWithoutThrowing()
    {
        var (service, handler) = CreateService();
        handler.StatusCodeToReturn = HttpStatusCode.InternalServerError;

        var result = await service.SendInstallmentReminderEmailAsync(
            "user@example.com", "علي", "خالد", 1200m, DateTime.UtcNow.AddDays(2), 2);

        Assert.False(result);
        Assert.Single(handler.RequestBodies);
    }

    [Fact]
    public async Task SendInstallmentReminderEmailAsync_WhenNetworkExceptionOccurs_ReturnsFalseWithoutThrowing()
    {
        var (service, handler) = CreateService();
        handler.ExceptionToThrow = new TaskCanceledException("Connection timeout");

        var result = await service.SendInstallmentReminderEmailAsync(
            "user@example.com", "علي", "خالد", 1200m, DateTime.UtcNow, 0);

        Assert.False(result);
    }

    [Fact]
    public async Task SendOtpEmailAsync_WhenEmailOrOtpIsEmpty_ThrowsBadRequestException()
    {
        var (service, _) = CreateService();

        await Assert.ThrowsAsync<BadRequestException>(() => service.SendOtpEmailAsync("", "123456"));
        await Assert.ThrowsAsync<BadRequestException>(() => service.SendOtpEmailAsync("user@example.com", ""));
    }

    [Fact]
    public async Task SendInstallmentReminderEmailAsync_WhenEmailIsEmpty_ReturnsFalse()
    {
        var (service, handler) = CreateService();

        var result = await service.SendInstallmentReminderEmailAsync(
            "", "علي", "خالد", 1200m, DateTime.UtcNow, 0);

        Assert.False(result);
        Assert.Empty(handler.RequestBodies);
    }
}
