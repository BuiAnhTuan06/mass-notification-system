using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class CreateCampaignEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class CampaignApiTestFactory : WebApplicationFactory<Program>
    {
        private readonly string _databaseName = $"campaigns-test-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Postgres", string.Empty);
            builder.UseSetting("Database:AutoMigrate", "false");

            builder.ConfigureServices(services =>
            {
                services.AddDbContext<NotificationDbContext>(options =>
                    options.UseInMemoryDatabase(_databaseName));
            });
        }
    }

    [Fact]
    public async Task PostCampaigns_ValidEmailCampaignWithDuplicates_Returns201AndPersistsNormalizedRecipients()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest request = new(
            Name: "  Thông báo lịch thi HK1  ",
            Channel: NotificationChannel.Email,
            Subject: "  Lịch thi học kỳ 1  ",
            Body: "  Sinh viên xem chi tiết lịch thi trên cổng đào tạo.  ",
            Recipients:
            [
                new CreateRecipientInput("User@Example.COM", "  Nguyễn Văn A  "),
                new CreateRecipientInput("  user@example.com  ", "Trùng lặp"),
                new CreateRecipientInput("sv02@ictu.edu.vn", null)
            ]
        );

        HttpResponseMessage httpResponse = await client.PostAsJsonAsync("/campaigns", request, JsonOptions);

        Assert.Equal(HttpStatusCode.Created, httpResponse.StatusCode);

        CreateCampaignResponse? body = await httpResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(body);
        Assert.Equal($"/campaigns/{body.Id}", httpResponse.Headers.Location?.OriginalString);
        Assert.Equal("Thông báo lịch thi HK1", body.Name);
        Assert.Equal(NotificationChannel.Email, body.Channel);
        Assert.Equal("Lịch thi học kỳ 1", body.Subject);
        Assert.Equal(CampaignStatus.Draft, body.Status);
        Assert.Equal(2, body.TotalRecipients);
        Assert.Equal(1, body.DuplicateRecipientsRemoved);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        Campaign? saved = await db.Campaigns
            .Include(c => c.Recipients)
            .SingleOrDefaultAsync(c => c.Id == body.Id);

        Assert.NotNull(saved);
        Assert.Equal(2, saved.Recipients.Count);
        Assert.Contains(saved.Recipients, r => r.NormalizedAddress == "user@example.com" && r.DisplayName == "Nguyễn Văn A");
        Assert.Contains(saved.Recipients, r => r.NormalizedAddress == "sv02@ictu.edu.vn" && r.DisplayName is null);
    }

    [Fact]
    public async Task PostCampaigns_EmailCampaignWithoutSubject_Returns400ValidationProblem()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest request = new(
            Name: "Chiến dịch thiếu tiêu đề",
            Channel: NotificationChannel.Email,
            Subject: "   ",
            Body: "Nội dung thông báo",
            Recipients:
            [
                new CreateRecipientInput("sv01@ictu.edu.vn")
            ]
        );

        HttpResponseMessage httpResponse = await client.PostAsJsonAsync("/campaigns", request, JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, httpResponse.StatusCode);
    }

    [Fact]
    public async Task PostCampaigns_EmptyRecipientsOrInvalidAddress_Returns400ValidationProblem()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest emptyRecipients = new(
            Name: "Không có người nhận",
            Channel: NotificationChannel.Email,
            Subject: "Tiêu đề",
            Body: "Nội dung",
            Recipients: []
        );

        HttpResponseMessage emptyResponse = await client.PostAsJsonAsync("/campaigns", emptyRecipients, JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResponse.StatusCode);

        CreateCampaignRequest invalidEmail = new(
            Name: "Email sai định dạng",
            Channel: NotificationChannel.Email,
            Subject: "Tiêu đề",
            Body: "Nội dung",
            Recipients:
            [
                new CreateRecipientInput("khong-phai-email")
            ]
        );

        HttpResponseMessage invalidEmailResponse = await client.PostAsJsonAsync("/campaigns", invalidEmail, JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidEmailResponse.StatusCode);

        CreateCampaignRequest invalidSms = new(
            Name: "SMS sai định dạng",
            Channel: NotificationChannel.Sms,
            Subject: null,
            Body: "Nội dung SMS",
            Recipients:
            [
                new CreateRecipientInput("123-abc")
            ]
        );

        HttpResponseMessage invalidSmsResponse = await client.PostAsJsonAsync("/campaigns", invalidSms, JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidSmsResponse.StatusCode);
    }

    [Fact]
    public async Task PostCampaigns_ValidSmsCampaignWithoutSubject_Returns201AndNormalizesPhoneNumbers()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest request = new(
            Name: "Nhắc lịch bảo vệ",
            Channel: NotificationChannel.Sms,
            Subject: "   ",
            Body: "Đúng 8h sáng mai có mặt tại phòng bảo vệ.",
            Recipients:
            [
                new CreateRecipientInput("+84 912-345-678", "Sinh viên 1"),
                new CreateRecipientInput("+84912345678", "Trùng SĐT")
            ]
        );

        HttpResponseMessage httpResponse = await client.PostAsJsonAsync("/campaigns", request, JsonOptions);

        Assert.Equal(HttpStatusCode.Created, httpResponse.StatusCode);

        CreateCampaignResponse? body = await httpResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(body);
        Assert.Null(body.Subject);
        Assert.Equal(NotificationChannel.Sms, body.Channel);
        Assert.Equal(1, body.TotalRecipients);
        Assert.Equal(1, body.DuplicateRecipientsRemoved);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        Recipient? savedRecipient = await db.Recipients.SingleOrDefaultAsync(r => r.CampaignId == body.Id);
        Assert.NotNull(savedRecipient);
        Assert.Equal("+84912345678", savedRecipient.NormalizedAddress);
    }
}
