using MassNotification.CampaignApi.Domain.Entities;
using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Domain;

/// <summary>
/// Các sự kiện kích hoạt chuyển đổi trạng thái chiến dịch.
/// </summary>
public enum CampaignTrigger
{
    Start = 0,
    Complete = 1,
    RetryFailed = 2
}

/// <summary>
/// Kết quả đánh giá chuyển đổi trạng thái chiến dịch.
/// </summary>
public sealed record StateTransitionDecision(
    bool IsAllowed,
    CampaignStatus TargetStatus,
    string? DenialReason = null
);

/// <summary>
/// Máy trạng thái thuần túy kiểm soát vòng đời chiến dịch: Draft -> Running -> Completed (và RetryFailed).
/// </summary>
public static class CampaignStateMachine
{
    public static StateTransitionDecision Evaluate(
        CampaignStatus currentStatus,
        CampaignTrigger trigger,
        int pendingDeliveries = 0,
        int failedDeliveries = 0)
    {
        return trigger switch
        {
            CampaignTrigger.Start => currentStatus == CampaignStatus.Draft
                ? new StateTransitionDecision(true, CampaignStatus.Running)
                : new StateTransitionDecision(
                    false,
                    currentStatus,
                    $"Chiến dịch đang ở trạng thái '{currentStatus}', chỉ cho phép kích hoạt từ trạng thái 'Draft'."),

            CampaignTrigger.Complete => EvaluateComplete(currentStatus, pendingDeliveries),

            CampaignTrigger.RetryFailed => EvaluateRetryFailed(currentStatus, failedDeliveries),

            _ => new StateTransitionDecision(false, currentStatus, $"Trigger không hợp lệ: '{trigger}'.")
        };
    }

    public static StateTransitionDecision Apply(
        Campaign campaign,
        CampaignTrigger trigger,
        DateTimeOffset timestampUtc,
        int pendingDeliveries = 0,
        int failedDeliveries = 0)
    {
        ArgumentNullException.ThrowIfNull(campaign);

        StateTransitionDecision decision = Evaluate(
            campaign.Status,
            trigger,
            pendingDeliveries,
            failedDeliveries);

        if (!decision.IsAllowed)
        {
            return decision;
        }

        campaign.Status = decision.TargetStatus;
        campaign.UpdatedAtUtc = timestampUtc;

        switch (trigger)
        {
            case CampaignTrigger.Start:
                campaign.StartedAtUtc = timestampUtc;
                campaign.CompletedAtUtc = null;
                break;

            case CampaignTrigger.Complete:
                campaign.CompletedAtUtc = timestampUtc;
                break;

            case CampaignTrigger.RetryFailed:
                campaign.CompletedAtUtc = null;
                break;
        }

        return decision;
    }

    private static StateTransitionDecision EvaluateComplete(CampaignStatus currentStatus, int pendingDeliveries)
    {
        if (currentStatus != CampaignStatus.Running)
        {
            return new StateTransitionDecision(
                false,
                currentStatus,
                $"Chiến dịch đang ở trạng thái '{currentStatus}', chỉ chiến dịch 'Running' mới có thể hoàn tất.");
        }

        if (pendingDeliveries > 0)
        {
            return new StateTransitionDecision(
                false,
                currentStatus,
                $"Chiến dịch vẫn còn {pendingDeliveries} job ở trạng thái 'Pending'.");
        }

        return new StateTransitionDecision(true, CampaignStatus.Completed);
    }

    private static StateTransitionDecision EvaluateRetryFailed(CampaignStatus currentStatus, int failedDeliveries)
    {
        if (currentStatus == CampaignStatus.Draft)
        {
            return new StateTransitionDecision(
                false,
                currentStatus,
                "Chiến dịch đang ở trạng thái 'Draft', chưa thể chạy lại job thất bại.");
        }

        if (failedDeliveries <= 0)
        {
            return new StateTransitionDecision(
                false,
                currentStatus,
                "Không có job 'Failed' nào để chạy lại.");
        }

        return new StateTransitionDecision(true, CampaignStatus.Running);
    }
}
