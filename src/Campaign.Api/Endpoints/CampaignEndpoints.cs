using MassNotification.CampaignApi.Campaigns;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Endpoints;

/// <summary>
/// Định nghĩa các Minimal API endpoint quản trị chiến dịch.
/// </summary>
public static class CampaignEndpoints
{
    private const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapCampaignEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/campaigns")
            .WithTags("Campaigns");

        group.MapPost("/", CreateCampaignAsync)
            .WithName("CreateCampaign")
            .Produces<CreateCampaignResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem();

        group.MapGet("/", GetCampaignsAsync)
            .WithName("GetCampaigns")
            .Produces<PagedResponse<CampaignSummaryResponse>>(StatusCodes.Status200OK)
            .ProducesValidationProblem();

        group.MapGet("/{id:guid}", GetCampaignByIdAsync)
            .WithName("GetCampaignById")
            .Produces<CampaignDetailResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/start", StartCampaignAsync)
            .WithName("StartCampaign")
            .Produces<StartCampaignResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/retry-failed", RetryFailedDeliveriesAsync)
            .WithName("RetryFailedDeliveries")
            .Produces<RetryFailedDeliveriesResponse>(StatusCodes.Status202Accepted)
            .Produces<RetryFailedDeliveriesResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}/deliveries", GetCampaignDeliveriesAsync)
            .WithName("GetCampaignDeliveries")
            .Produces<PagedResponse<CampaignDeliveryItemResponse>>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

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

    private static async Task<IResult> GetCampaignsAsync(
        NotificationDbContext dbContext,
        string? status = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        if (page < 1)
        {
            errors["page"] = ["Số trang (page) phải lớn hơn hoặc bằng 1."];
        }

        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            errors["pageSize"] = [$"Kích thước trang (pageSize) phải nằm trong khoảng từ 1 đến {MaxPageSize}."];
        }

        CampaignStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            string trimmedStatus = status.Trim();
            if (int.TryParse(trimmedStatus, out _)
                || !Enum.TryParse<CampaignStatus>(trimmedStatus, ignoreCase: true, out CampaignStatus parsed)
                || !Enum.IsDefined(parsed))
            {
                errors["status"] = ["Trạng thái lọc không hợp lệ (chỉ hỗ trợ Draft, Running hoặc Completed)."];
            }
            else
            {
                parsedStatus = parsed;
            }
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        IQueryable<Campaign> query = dbContext.Campaigns.AsNoTracking();
        if (parsedStatus.HasValue)
        {
            query = query.Where(c => c.Status == parsedStatus.Value);
        }

        int totalCount = await query.CountAsync(cancellationToken);

        var pageRows = await query
            .OrderByDescending(c => c.CreatedAtUtc)
            .ThenByDescending(c => c.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Channel,
                c.Subject,
                c.Status,
                c.TotalRecipients,
                c.CreatedAtUtc,
                c.StartedAtUtc,
                c.CompletedAtUtc
            })
            .ToListAsync(cancellationToken);

        Dictionary<(Guid CampaignId, DeliveryStatus Status), int> countsByCampaign = new();
        if (pageRows.Count > 0)
        {
            Guid[] campaignIds = pageRows.Select(c => c.Id).ToArray();
            var groupedCounts = await dbContext.Deliveries
                .AsNoTracking()
                .Where(d => campaignIds.Contains(d.CampaignId))
                .GroupBy(d => new { d.CampaignId, d.Status })
                .Select(g => new
                {
                    g.Key.CampaignId,
                    g.Key.Status,
                    Count = g.Count()
                })
                .ToListAsync(cancellationToken);

            foreach (var row in groupedCounts)
            {
                countsByCampaign[(row.CampaignId, row.Status)] = row.Count;
            }
        }

        List<CampaignSummaryResponse> items = pageRows
            .Select(c => new CampaignSummaryResponse(
                c.Id,
                c.Name,
                c.Channel,
                c.Subject,
                c.Status,
                c.TotalRecipients,
                countsByCampaign.GetValueOrDefault((c.Id, DeliveryStatus.Pending)),
                countsByCampaign.GetValueOrDefault((c.Id, DeliveryStatus.Sent)),
                countsByCampaign.GetValueOrDefault((c.Id, DeliveryStatus.Failed)),
                c.CreatedAtUtc,
                c.StartedAtUtc,
                c.CompletedAtUtc
            ))
            .ToList();

        int totalPages = totalCount == 0
            ? 0
            : (int)Math.Ceiling((double)totalCount / pageSize);

        return Results.Ok(new PagedResponse<CampaignSummaryResponse>(
            items,
            totalCount,
            page,
            pageSize,
            totalPages
        ));
    }

    private static async Task<IResult> GetCampaignByIdAsync(
        Guid id,
        NotificationDbContext dbContext,
        CancellationToken cancellationToken)
    {
        Campaign? campaign = await dbContext.Campaigns
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (campaign is null)
        {
            return Results.Problem(
                title: "Không tìm thấy chiến dịch.",
                detail: $"Chiến dịch với mã '{id}' không tồn tại.",
                statusCode: StatusCodes.Status404NotFound);
        }

        var statusCounts = await dbContext.Deliveries
            .AsNoTracking()
            .Where(d => d.CampaignId == id)
            .GroupBy(d => d.Status)
            .Select(g => new
            {
                Status = g.Key,
                Count = g.Count()
            })
            .ToListAsync(cancellationToken);

        Dictionary<DeliveryStatus, int> countByStatus = statusCounts.ToDictionary(x => x.Status, x => x.Count);

        CampaignDetailResponse response = new(
            campaign.Id,
            campaign.Name,
            campaign.Channel,
            campaign.Subject,
            campaign.Body,
            campaign.Status,
            campaign.TotalRecipients,
            countByStatus.GetValueOrDefault(DeliveryStatus.Pending),
            countByStatus.GetValueOrDefault(DeliveryStatus.Sent),
            countByStatus.GetValueOrDefault(DeliveryStatus.Failed),
            campaign.CreatedAtUtc,
            campaign.StartedAtUtc,
            campaign.CompletedAtUtc,
            campaign.UpdatedAtUtc
        );

        return Results.Ok(response);
    }

    private static async Task<IResult> StartCampaignAsync(
        Guid id,
        HttpContext httpContext,
        CampaignJobGenerator jobGenerator,
        CancellationToken cancellationToken)
    {
        string? correlationId = httpContext.Request.Headers[MessagingConstants.CorrelationIdHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = $"corr-{Guid.CreateVersion7():N}";
        }
        else
        {
            correlationId = correlationId.Trim();
        }

        httpContext.Response.Headers[MessagingConstants.CorrelationIdHeader] = correlationId;

        CampaignJobGenerator.StartResult result = await jobGenerator.StartCampaignAsync(
            id,
            correlationId,
            cancellationToken);

        return result.Outcome switch
        {
            CampaignJobGenerator.StartOutcome.NotFound => Results.Problem(
                title: "Không tìm thấy chiến dịch.",
                detail: $"Chiến dịch với mã '{id}' không tồn tại.",
                statusCode: StatusCodes.Status404NotFound),
            CampaignJobGenerator.StartOutcome.InvalidState => Results.Problem(
                title: "Không thể kích hoạt chiến dịch.",
                detail: result.ConflictDetail
                    ?? $"Chiến dịch '{id}' đang ở trạng thái '{result.CurrentStatus}', chỉ cho phép kích hoạt từ trạng thái 'Draft'.",
                statusCode: StatusCodes.Status409Conflict),
            _ => Results.Accepted($"/campaigns/{id}", result.Response)
        };
    }

    private static async Task<IResult> RetryFailedDeliveriesAsync(
        Guid id,
        HttpContext httpContext,
        CampaignJobGenerator jobGenerator,
        CancellationToken cancellationToken)
    {
        string? correlationId = httpContext.Request.Headers[MessagingConstants.CorrelationIdHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = $"corr-{Guid.CreateVersion7():N}";
        }
        else
        {
            correlationId = correlationId.Trim();
        }

        httpContext.Response.Headers[MessagingConstants.CorrelationIdHeader] = correlationId;

        CampaignJobGenerator.RetryResult result = await jobGenerator.RetryFailedDeliveriesAsync(
            id,
            correlationId,
            cancellationToken);

        return result.Outcome switch
        {
            CampaignJobGenerator.RetryOutcome.NotFound => Results.Problem(
                title: "Không tìm thấy chiến dịch.",
                detail: $"Chiến dịch với mã '{id}' không tồn tại.",
                statusCode: StatusCodes.Status404NotFound),
            CampaignJobGenerator.RetryOutcome.InvalidState => Results.Problem(
                title: "Không thể chạy lại các lượt gửi thất bại.",
                detail: result.ConflictDetail
                    ?? $"Chiến dịch '{id}' đang ở trạng thái '{result.CurrentStatus}', chưa thể chạy lại job thất bại.",
                statusCode: StatusCodes.Status409Conflict),
            CampaignJobGenerator.RetryOutcome.NoEligibleDeliveries => Results.Ok(result.Response),
            _ => Results.Accepted($"/campaigns/{id}", result.Response)
        };
    }

    private static async Task<IResult> GetCampaignDeliveriesAsync(
        Guid id,
        NotificationDbContext dbContext,
        string? status = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        if (page < 1)
        {
            errors["page"] = ["Số trang (page) phải lớn hơn hoặc bằng 1."];
        }

        if (pageSize < 1 || pageSize > MaxPageSize)
        {
            errors["pageSize"] = [$"Kích thước trang (pageSize) phải nằm trong khoảng từ 1 đến {MaxPageSize}."];
        }

        DeliveryStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            string trimmedStatus = status.Trim();
            if (int.TryParse(trimmedStatus, out _)
                || !Enum.TryParse<DeliveryStatus>(trimmedStatus, ignoreCase: true, out DeliveryStatus parsed)
                || !Enum.IsDefined(parsed))
            {
                errors["status"] = ["Trạng thái lọc không hợp lệ (chỉ hỗ trợ Pending, Sent hoặc Failed)."];
            }
            else
            {
                parsedStatus = parsed;
            }
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        bool campaignExists = await dbContext.Campaigns
            .AsNoTracking()
            .AnyAsync(c => c.Id == id, cancellationToken);

        if (!campaignExists)
        {
            return Results.Problem(
                title: "Không tìm thấy chiến dịch.",
                detail: $"Chiến dịch với mã '{id}' không tồn tại.",
                statusCode: StatusCodes.Status404NotFound);
        }

        IQueryable<Delivery> query = dbContext.Deliveries
            .AsNoTracking()
            .Where(d => d.CampaignId == id);

        if (parsedStatus.HasValue)
        {
            query = query.Where(d => d.Status == parsedStatus.Value);
        }

        int totalCount = await query.CountAsync(cancellationToken);

        List<CampaignDeliveryItemResponse> items = await query
            .OrderByDescending(d => d.UpdatedAtUtc)
            .ThenByDescending(d => d.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(d => new CampaignDeliveryItemResponse(
                d.Id,
                d.RecipientId,
                d.Recipient.Address,
                d.Recipient.DisplayName,
                d.Status,
                d.AttemptCount,
                d.ManualRetryCount,
                d.LastError,
                d.LastAttemptAtUtc,
                d.SentAtUtc,
                d.ProcessedByWorker,
                d.CreatedAtUtc,
                d.UpdatedAtUtc))
            .ToListAsync(cancellationToken);

        int totalPages = totalCount == 0
            ? 0
            : (int)Math.Ceiling((double)totalCount / pageSize);

        return Results.Ok(new PagedResponse<CampaignDeliveryItemResponse>(
            items,
            totalCount,
            page,
            pageSize,
            totalPages));
    }
}
