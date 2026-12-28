using System.Collections.Concurrent;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain;
using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Campaigns;

/// <summary>
/// Điều phối chuyển trạng thái chiến dịch nguyên tử trên CSDL, chống xung đột khi nhiều request gọi đồng thời.
/// </summary>
public sealed class CampaignStateCoordinator(NotificationDbContext dbContext)
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryLocks = new();

    public enum TransitionOutcome
    {
        Succeeded = 0,
        NotFound = 1,
        Conflict = 2
    }

    public sealed record TransitionAttemptResult(
        TransitionOutcome Outcome,
        CampaignStatus? CurrentStatus = null,
        string? ErrorDetail = null
    );

    public async Task<TransitionAttemptResult> TryStartAsync(
        Guid campaignId,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.IsRelational())
        {
            int affected = await dbContext.Campaigns
                .Where(c => c.Id == campaignId && c.Status == CampaignStatus.Draft)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(c => c.Status, CampaignStatus.Running)
                    .SetProperty(c => c.StartedAtUtc, startedAtUtc)
                    .SetProperty(c => c.CompletedAtUtc, (DateTimeOffset?)null)
                    .SetProperty(c => c.UpdatedAtUtc, startedAtUtc),
                    cancellationToken);

            if (affected == 1)
            {
                return new TransitionAttemptResult(TransitionOutcome.Succeeded, CampaignStatus.Running);
            }

            CampaignStatus? currentStatus = await dbContext.Campaigns
                .AsNoTracking()
                .Where(c => c.Id == campaignId)
                .Select(c => (CampaignStatus?)c.Status)
                .FirstOrDefaultAsync(cancellationToken);

            if (!currentStatus.HasValue)
            {
                return new TransitionAttemptResult(TransitionOutcome.NotFound);
            }

            StateTransitionDecision denial = CampaignStateMachine.Evaluate(
                currentStatus.Value,
                CampaignTrigger.Start);

            return new TransitionAttemptResult(
                TransitionOutcome.Conflict,
                currentStatus.Value,
                denial.DenialReason);
        }

        SemaphoreSlim gate = InMemoryLocks.GetOrAdd(campaignId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            Campaign? campaign = await dbContext.Campaigns
                .FirstOrDefaultAsync(c => c.Id == campaignId, cancellationToken);

            if (campaign is null)
            {
                return new TransitionAttemptResult(TransitionOutcome.NotFound);
            }

            StateTransitionDecision decision = CampaignStateMachine.Apply(
                campaign,
                CampaignTrigger.Start,
                startedAtUtc);

            if (!decision.IsAllowed)
            {
                return new TransitionAttemptResult(
                    TransitionOutcome.Conflict,
                    campaign.Status,
                    decision.DenialReason);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            return new TransitionAttemptResult(TransitionOutcome.Succeeded, campaign.Status);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> TryCompleteIfNoPendingAsync(
        Guid campaignId,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.IsRelational())
        {
            int affected = await dbContext.Campaigns
                .Where(c => c.Id == campaignId
                    && c.Status == CampaignStatus.Running
                    && !dbContext.Deliveries.Any(d => d.CampaignId == campaignId && d.Status == DeliveryStatus.Pending))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(c => c.Status, CampaignStatus.Completed)
                    .SetProperty(c => c.CompletedAtUtc, completedAtUtc)
                    .SetProperty(c => c.UpdatedAtUtc, completedAtUtc),
                    cancellationToken);

            return affected == 1;
        }

        SemaphoreSlim gate = InMemoryLocks.GetOrAdd(campaignId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            Campaign? campaign = await dbContext.Campaigns
                .FirstOrDefaultAsync(c => c.Id == campaignId, cancellationToken);

            if (campaign is null)
            {
                return false;
            }

            int pendingCount = await dbContext.Deliveries
                .CountAsync(d => d.CampaignId == campaignId && d.Status == DeliveryStatus.Pending, cancellationToken);

            StateTransitionDecision decision = CampaignStateMachine.Apply(
                campaign,
                CampaignTrigger.Complete,
                completedAtUtc,
                pendingDeliveries: pendingCount);

            if (!decision.IsAllowed)
            {
                return false;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<TransitionAttemptResult> TryPrepareRetryFailedAsync(
        Guid campaignId,
        DateTimeOffset retriedAtUtc,
        int eligibleFailedDeliveries,
        CancellationToken cancellationToken = default)
    {
        if (dbContext.Database.IsRelational())
        {
            if (eligibleFailedDeliveries > 0)
            {
                int affected = await dbContext.Campaigns
                    .Where(c => c.Id == campaignId && c.Status != CampaignStatus.Draft)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(c => c.Status, CampaignStatus.Running)
                        .SetProperty(c => c.CompletedAtUtc, (DateTimeOffset?)null)
                        .SetProperty(c => c.UpdatedAtUtc, retriedAtUtc),
                        cancellationToken);

                if (affected == 1)
                {
                    return new TransitionAttemptResult(TransitionOutcome.Succeeded, CampaignStatus.Running);
                }
            }

            CampaignStatus? currentStatus = await dbContext.Campaigns
                .AsNoTracking()
                .Where(c => c.Id == campaignId)
                .Select(c => (CampaignStatus?)c.Status)
                .FirstOrDefaultAsync(cancellationToken);

            if (!currentStatus.HasValue)
            {
                return new TransitionAttemptResult(TransitionOutcome.NotFound);
            }

            StateTransitionDecision denial = CampaignStateMachine.Evaluate(
                currentStatus.Value,
                CampaignTrigger.RetryFailed,
                failedDeliveries: eligibleFailedDeliveries);

            return new TransitionAttemptResult(
                TransitionOutcome.Conflict,
                currentStatus.Value,
                denial.DenialReason);
        }

        SemaphoreSlim gate = InMemoryLocks.GetOrAdd(campaignId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            Campaign? campaign = await dbContext.Campaigns
                .FirstOrDefaultAsync(c => c.Id == campaignId, cancellationToken);

            if (campaign is null)
            {
                return new TransitionAttemptResult(TransitionOutcome.NotFound);
            }

            StateTransitionDecision decision = CampaignStateMachine.Apply(
                campaign,
                CampaignTrigger.RetryFailed,
                retriedAtUtc,
                failedDeliveries: eligibleFailedDeliveries);

            if (!decision.IsAllowed)
            {
                return new TransitionAttemptResult(
                    TransitionOutcome.Conflict,
                    campaign.Status,
                    decision.DenialReason);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            return new TransitionAttemptResult(TransitionOutcome.Succeeded, campaign.Status);
        }
        finally
        {
            gate.Release();
        }
    }
}
