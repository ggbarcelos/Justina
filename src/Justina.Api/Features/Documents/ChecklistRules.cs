namespace Justina.Api.Features.Documents;

/// <summary>Pure publication and authorization rules for document checklists.</summary>
public static class ChecklistRules
{
    private const string DraftState = "draft";
    private const string ApprovedState = "approved";
    private const string SentState = "sent";

    public static bool CanCreateDraftForService(
        string templateState,
        string templateService,
        string requestedService,
        long templateVersion,
        long approvedVersion)
    {
        return string.Equals(templateState, ApprovedState, StringComparison.Ordinal)
            && HasMatchingService(templateService, requestedService)
            && IsCurrentRevision(templateVersion, approvedVersion);
    }

    public static bool IsVisibleToPartner(string publicationState)
    {
        return string.Equals(publicationState, SentState, StringComparison.Ordinal);
    }

    public static bool CanAdjustDraft(
        string publicationState,
        bool actorIsAuthorized,
        long expectedRevision,
        long currentRevision)
    {
        return string.Equals(publicationState, DraftState, StringComparison.Ordinal)
            && actorIsAuthorized
            && IsCurrentRevision(expectedRevision, currentRevision);
    }

    public static bool CanSend(
        string publicationState,
        string templateState,
        long expectedRevision,
        long currentRevision)
    {
        return string.Equals(publicationState, DraftState, StringComparison.Ordinal)
            && string.Equals(templateState, ApprovedState, StringComparison.Ordinal)
            && IsCurrentRevision(expectedRevision, currentRevision);
    }

    public static string GetNotificationIntentKey(Guid checklistId, long revision)
    {
        if (checklistId == Guid.Empty)
        {
            throw new ArgumentException("Checklist is required for a notification intent.", nameof(checklistId));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        return $"checklist:{checklistId:N}:{revision}";
    }

    public static string PublicationStateAfterNotificationOutcome(string publicationState, string notificationOutcome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicationState);
        ArgumentException.ThrowIfNullOrWhiteSpace(notificationOutcome);

        // Delivery is a separate concern; once sent, a failed or unknown notification cannot unpublish it.
        return publicationState;
    }

    private static bool HasMatchingService(string templateService, string requestedService)
    {
        return !string.IsNullOrWhiteSpace(templateService)
            && !string.IsNullOrWhiteSpace(requestedService)
            && string.Equals(templateService, requestedService, StringComparison.Ordinal);
    }

    private static bool IsCurrentRevision(long expectedRevision, long currentRevision)
    {
        return expectedRevision > 0 && currentRevision > 0 && expectedRevision == currentRevision;
    }
}
