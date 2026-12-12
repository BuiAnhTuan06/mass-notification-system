using System.Net;
using System.Text;
using MassNotification.UnitTests.TestInfrastructure;

namespace MassNotification.UnitTests;

public class ApiErrorHandlingTests
{
    [Fact]
    public async Task PostCampaigns_MalformedJson_Returns400ProblemDetails()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        using HttpClient client = factory.CreateClient();
        using StringContent content = new("{ \"name\": \"broken-json\"", Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PostAsync("/campaigns", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task PostCampaigns_UnknownChannelEnumString_Returns400ProblemDetails()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        using HttpClient client = factory.CreateClient();
        const string payload = """
            {
              "name": "Chiến dịch sai kênh",
              "channel": "Push",
              "subject": "Tiêu đề",
              "body": "Nội dung",
              "recipients": [{ "address": "sv01@ictu.edu.vn" }]
            }
            """;
        using StringContent content = new(payload, Encoding.UTF8, "application/json");

        HttpResponseMessage response = await client.PostAsync("/campaigns", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task GetCampaigns_NonNumericPageQuery_Returns400ProblemDetails()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/campaigns?page=abc");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
