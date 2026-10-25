using System.Reflection;
using Justina.Api.Features.Documents;
using Justina.Api.Infrastructure.Persistence;

namespace Justina.UnitTests.Documents;

/// <summary>
/// Test-first contract for T052/T054/T055. ChecklistRules is a proposed pure-rule test seam,
/// resolved by reflection so the unit-test project builds before the checklist feature exists.
/// If implementation chooses a different seam, adapt these calls while preserving these contract assertions.
/// </summary>
public sealed class ChecklistRulesTests
{
    private static readonly Assembly ApiAssembly = typeof(JustinaDbContext).Assembly;

    [Fact]
    public void Draft_creation_requires_the_current_approved_template_version_for_the_requested_service()
    {
        Assert.True(CallRule<bool>(
            "CanCreateDraftForService",
            [typeof(string), typeof(string), typeof(string), typeof(long), typeof(long)],
            "approved",
            "business-loan",
            "business-loan",
            3L,
            3L));
        Assert.False(CallRule<bool>(
            "CanCreateDraftForService",
            [typeof(string), typeof(string), typeof(string), typeof(long), typeof(long)],
            "draft",
            "business-loan",
            "business-loan",
            3L,
            3L));
        Assert.False(CallRule<bool>(
            "CanCreateDraftForService",
            [typeof(string), typeof(string), typeof(string), typeof(long), typeof(long)],
            "approved",
            "business-loan",
            "vehicle-loan",
            3L,
            3L));
        Assert.False(CallRule<bool>(
            "CanCreateDraftForService",
            [typeof(string), typeof(string), typeof(string), typeof(long), typeof(long)],
            "approved",
            "business-loan",
            "business-loan",
            2L,
            3L));
    }

    [Fact]
    public void A_draft_is_internal_until_an_explicit_send_publishes_it()
    {
        Assert.False(CallRule<bool>("IsVisibleToPartner", [typeof(string)], "draft"));
        Assert.True(CallRule<bool>("IsVisibleToPartner", [typeof(string)], "sent"));
    }

    [Fact]
    public void Only_an_authorized_actor_can_adjust_the_current_draft_revision()
    {
        Assert.True(CallRule<bool>(
            "CanAdjustDraft",
            [typeof(string), typeof(bool), typeof(long), typeof(long)],
            "draft",
            true,
            4L,
            4L));
        Assert.False(CallRule<bool>(
            "CanAdjustDraft",
            [typeof(string), typeof(bool), typeof(long), typeof(long)],
            "draft",
            false,
            4L,
            4L));
        Assert.False(CallRule<bool>(
            "CanAdjustDraft",
            [typeof(string), typeof(bool), typeof(long), typeof(long)],
            "sent",
            true,
            4L,
            4L));
        Assert.False(CallRule<bool>(
            "CanAdjustDraft",
            [typeof(string), typeof(bool), typeof(long), typeof(long)],
            "draft",
            true,
            5L,
            4L));
    }

    [Fact]
    public void Sending_requires_an_approved_source_and_the_current_draft_revision()
    {
        Assert.True(CallRule<bool>(
            "CanSend",
            [typeof(string), typeof(string), typeof(long), typeof(long)],
            "draft",
            "approved",
            7L,
            7L));
        Assert.False(CallRule<bool>(
            "CanSend",
            [typeof(string), typeof(string), typeof(long), typeof(long)],
            "sent",
            "approved",
            7L,
            7L));
        Assert.False(CallRule<bool>(
            "CanSend",
            [typeof(string), typeof(string), typeof(long), typeof(long)],
            "draft",
            "draft",
            7L,
            7L));
        Assert.False(CallRule<bool>(
            "CanSend",
            [typeof(string), typeof(string), typeof(long), typeof(long)],
            "draft",
            "approved",
            8L,
            7L));
    }

    [Fact]
    public void The_same_list_revision_has_one_stable_notification_intent_key()
    {
        var checklistId = Guid.NewGuid();
        var sameRevisionReplay = CallRule<string>(
            "GetNotificationIntentKey",
            [typeof(Guid), typeof(long)],
            checklistId,
            3L);
        var sameRevisionRetry = CallRule<string>(
            "GetNotificationIntentKey",
            [typeof(Guid), typeof(long)],
            checklistId,
            3L);

        Assert.Equal(sameRevisionReplay, sameRevisionRetry);
        Assert.NotEqual(
            sameRevisionReplay,
            CallRule<string>("GetNotificationIntentKey", [typeof(Guid), typeof(long)], checklistId, 4L));
        Assert.NotEqual(
            sameRevisionReplay,
            CallRule<string>("GetNotificationIntentKey", [typeof(Guid), typeof(long)], Guid.NewGuid(), 3L));
    }

    [Fact]
    public void Notification_failure_does_not_revert_a_published_revision()
    {
        Assert.Equal(
            "sent",
            CallRule<string>(
                "PublicationStateAfterNotificationOutcome",
                [typeof(string), typeof(string)],
                "sent",
                "failed"));
        Assert.Equal(
            "sent",
            CallRule<string>(
                "PublicationStateAfterNotificationOutcome",
                [typeof(string), typeof(string)],
                "sent",
                "unknown"));
    }

    [Fact]
    public void A_received_pdf_can_be_classified_later_without_becoming_sufficient()
    {
        var document = new DocumentEntity(
            Guid.NewGuid(),
            Guid.NewGuid(),
            itemId: null,
            uploadedByUserId: Guid.NewGuid(),
            uploadedAt: DateTimeOffset.Parse("2026-10-22T12:00:00Z"),
            bucketName: "private-documents",
            objectKey: $"initial/{Guid.NewGuid():N}.pdf",
            contentType: "application/pdf",
            sizeBytes: 32,
            sha256Checksum: new string('a', 64),
            idempotencyKeyHash: new string('b', 64),
            requestFingerprint: new string('c', 64));

        Assert.Equal(DocumentEntity.ReceivedState, document.State);
        Assert.Null(document.ItemId);

        var checklistItemId = Guid.NewGuid();
        document.Classify(checklistItemId);

        Assert.Equal(checklistItemId, document.ItemId);
        Assert.Equal("classified", document.State);
        Assert.NotEqual("sufficient", document.State);
        Assert.Equal(2, document.Revision);
    }

    [Fact]
    public void A_pdf_linked_to_a_checklist_item_starts_received_and_is_not_sufficient()
    {
        var itemId = Guid.NewGuid();
        var document = new DocumentEntity(
            Guid.NewGuid(),
            Guid.NewGuid(),
            itemId,
            Guid.NewGuid(),
            DateTimeOffset.Parse("2026-10-22T12:00:00Z"),
            "private-documents",
            $"checklist/{Guid.NewGuid():N}.pdf",
            "application/pdf",
            sizeBytes: 32,
            sha256Checksum: new string('a', 64),
            idempotencyKeyHash: new string('b', 64),
            requestFingerprint: new string('c', 64));

        Assert.Equal(itemId, document.ItemId);
        Assert.Equal(DocumentEntity.ReceivedState, document.State);
        Assert.NotEqual("sufficient", document.State);
    }

    private static T CallRule<T>(string methodName, Type[] parameterTypes, params object?[] arguments)
    {
        var rulesType = ApiAssembly.GetType("Justina.Api.Features.Documents.ChecklistRules");
        Assert.True(
            rulesType is not null,
            "Expected T054/T055 ChecklistRules API; its absence is the test-first baseline before checklist implementation.");

        var method = rulesType!.GetMethod(
            methodName,
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: parameterTypes,
            modifiers: null);
        Assert.True(
            method is not null,
            $"Expected ChecklistRules.{methodName}({string.Join(", ", parameterTypes.Select(type => type.Name))}) as the T052 rule seam.");

        try
        {
            var result = method!.Invoke(null, arguments);
            Assert.IsType<T>(result);
            return (T)result!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}
