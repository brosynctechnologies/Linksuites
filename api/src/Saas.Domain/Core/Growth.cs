using Saas.Domain.Common;

namespace Saas.Domain.Core;

/// <summary>
/// Wave 4 (admin console 4e.3): an announcement email a super admin sends to a chosen group of businesses' people. Not tenant-owned.
/// The recipients are fixed (<see cref="EmailCampaignRecipient"/>) when sending starts, then queued into the email outbox a few at a time
/// under the daily cap, so a large send spreads over hours or days.
/// </summary>
public class EmailCampaign : Entity
{
    public required string Subject { get; set; }
    /// <summary>Plain text with simple markdown (headings, bold, italics, links, bullet lists).</summary>
    public required string Body { get; set; }

    // The audience. Empty lists mean "any".
    public List<string> Products { get; set; } = [];
    /// <summary>Current plan codes; <c>free</c> also matches a business with no running subscription.</summary>
    public List<string> PlanCodes { get; set; } = [];
    /// <summary>Only people who signed in within this many days; null means anyone.</summary>
    public int? ActiveWithinDays { get; set; }
    /// <summary>Every active team member of the matching businesses, not only the owners.</summary>
    public bool AllMembers { get; set; }

    public CampaignStatus Status { get; set; } = CampaignStatus.Draft;
    /// <summary>When sending starts (set when it is scheduled or sent now).</summary>
    public DateTimeOffset? ScheduledFor { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

/// <summary>Draft until scheduled; Sending while recipients are still waiting under the cap; Sent when none are left.</summary>
public enum CampaignStatus { Draft, Scheduled, Sending, Sent, Cancelled }

/// <summary>One person a campaign goes to, fixed when sending starts. One row per person per campaign, however many businesses matched.</summary>
public class EmailCampaignRecipient : Entity
{
    public Guid CampaignId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>A business through which the person matched; sending skips them if it has been suspended since.</summary>
    public Guid TenantId { get; set; }
    public required string Email { get; set; }
    public CampaignRecipientStatus Status { get; set; } = CampaignRecipientStatus.Pending;
    /// <summary>The outbox email, once queued; its status says sent or failed.</summary>
    public Guid? NotificationId { get; set; }
    public DateTimeOffset? QueuedAt { get; set; }
    /// <summary>When they followed this campaign's unsubscribe link.</summary>
    public DateTimeOffset? UnsubscribedAt { get; set; }
}

/// <summary>Skipped: opted out of marketing email, or the business was suspended, before their turn came.</summary>
public enum CampaignRecipientStatus { Pending, Queued, Skipped, Cancelled }

/// <summary>Wave 4 (admin console 4e.4): a named report-builder definition, shared by Finance and super admins.</summary>
public class SavedReport : Entity
{
    public required string Name { get; set; }
    /// <summary>Measure keys from the fixed set (ReportMeasures).</summary>
    public List<string> Measures { get; set; } = [];
    /// <summary>Empty means every product.</summary>
    public List<string> Products { get; set; } = [];
    /// <summary>day, week or month.</summary>
    public required string Period { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public bool ByProduct { get; set; }
    public Guid CreatedBy { get; set; }
}
