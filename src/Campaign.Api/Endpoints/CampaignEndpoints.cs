using MassNotification.CampaignApi.Campaigns;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Endpoints;

/// <summary>
/// Định nghĩa các Minimal API endpoint quản trị chiến dịch.
/// </summary>
public static class CampaignEndpoints
{
    public static IEndpointRouteBuilder MapCampaignEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/campaigns")
            .WithTags("Campaigns");

        group.MapPost("/", CreateCampaignAsync)
            .WithName("CreateCampaign")
            .Produces<CreateCampaignResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem();

        return app;
    }

    private static async Task<IResult> CreateCampaignAsync(
        CreateCampaignRequest request,
        NotificationDbContext dbContext,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        CreateCampaignValidator.ValidationResult validation = CreateCampaignValidator.ValidateAndNormalize(request);
        if (!validation.IsValid || validation.Data is null)
        {
            return Results.ValidationProblem(validation.Errors);
        }

        CreateCampaignValidator.ValidatedCampaignData data = validation.Data;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        Campaign campaign = new()
        {
            Id = Guid.CreateVersion7(),
            Name = data.Name,
            Channel = data.Channel,
            Subject = data.Subject,
            Body = data.Body,
            Status = CampaignStatus.Draft,
            TotalRecipients = data.Recipients.Count,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        foreach (CreateCampaignValidator.NormalizedRecipient item in data.Recipients)
        {
            campaign.Recipients.Add(new Recipient
            {
                Id = Guid.CreateVersion7(),
                CampaignId = campaign.Id,
                Address = item.Address,
                NormalizedAddress = item.NormalizedAddress,
                DisplayName = item.DisplayName,
                CreatedAtUtc = now
            });
        }

        dbContext.Campaigns.Add(campaign);
        await dbContext.SaveChangesAsync(cancellationToken);

        ILogger logger = loggerFactory.CreateLogger("MassNotification.CampaignApi.CampaignEndpoints");
        logger.LogInformation(
            "Đã tạo chiến dịch {CampaignId} kênh {Channel} với {TotalRecipients} người nhận (đã loại bỏ {Duplicates} trùng lặp).",
            campaign.Id,
            campaign.Channel,
            campaign.TotalRecipients,
            data.DuplicateRecipientsRemoved);

        CreateCampaignResponse response = new(
            campaign.Id,
            campaign.Name,
            campaign.Channel,
            campaign.Subject,
            campaign.Body,
            campaign.Status,
            campaign.TotalRecipients,
            data.DuplicateRecipientsRemoved,
            campaign.CreatedAtUtc
        );

        return Results.Created($"/campaigns/{campaign.Id}", response);
    }
}
