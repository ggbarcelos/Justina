using System.Collections;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Justina.UnitTests.Minutes;

/// <summary>
/// T043 test-first contract for the future Minutes domain. Reflection keeps this
/// project buildable before T045 adds the entities and rules. Role and purpose
/// values are placeholders for scope checks; no business policy is approved by
/// these tests, and authorization must remain fail-closed without one.
/// Proposed API: ContentUseAuthorization.Record/Revoke, MinuteRules, Minute,
/// MinuteVersion, and MinuteField in Justina.Api.Features.Minutes.
/// </summary>
public sealed class MinuteRulesTests
{
    private static readonly Assembly ApiAssembly = Assembly.Load("Justina.Api");
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Content_authorization_is_scoped_to_the_exact_meeting_source_and_purpose()
    {
        var meetingId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        const string purpose = "purpose-under-review";
        var authorization = RecordAuthorization(
            meetingId, sourceId, purpose, actorRoleVerified: true, evidenceReference: "audit:evidence-1");

        Assert.True(MatchesScope(authorization, meetingId, sourceId, purpose));
        Assert.False(MatchesScope(authorization, Guid.NewGuid(), sourceId, purpose));
        Assert.False(MatchesScope(authorization, meetingId, Guid.NewGuid(), purpose));
        Assert.False(MatchesScope(authorization, meetingId, sourceId, "another-purpose-under-review"));
        Assert.False(IsContentUseAuthorized(
            authorization, meetingId, sourceId, purpose, rolePolicyApproved: false, purposePolicyApproved: false));
    }

    [Fact]
    public void Verified_actor_role_and_evidence_are_required_but_no_role_is_assumed_eligible()
    {
        var meetingId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        const string purpose = "purpose-under-review";

        var verified = RecordAuthorization(
            meetingId, sourceId, purpose, actorRoleVerified: true, evidenceReference: "audit:evidence-2");
        var unverified = RecordAuthorization(
            meetingId, sourceId, purpose, actorRoleVerified: false, evidenceReference: "audit:evidence-3");
        var missingEvidence = RecordAuthorization(
            meetingId, sourceId, purpose, actorRoleVerified: true, evidenceReference: null);

        Assert.False(IsContentUseAuthorized(
            verified, meetingId, sourceId, purpose, rolePolicyApproved: false, purposePolicyApproved: false));
        Assert.False(IsContentUseAuthorized(
            verified, meetingId, sourceId, purpose, rolePolicyApproved: false, purposePolicyApproved: true));
        Assert.False(IsContentUseAuthorized(
            unverified, meetingId, sourceId, purpose, rolePolicyApproved: true, purposePolicyApproved: true));
        Assert.False(IsContentUseAuthorized(
            missingEvidence, meetingId, sourceId, purpose, rolePolicyApproved: true, purposePolicyApproved: true));

        var actorUserId = Assert.IsType<Guid>(Read(verified, "ActorUserId"));
        Assert.NotEqual(Guid.Empty, actorUserId);
        Assert.Equal("role-under-review", Read(verified, "ActorRole"));
        Assert.Equal("audit:evidence-2", Read(verified, "EvidenceReference"));
    }

    [Fact]
    public void Revocation_is_versioned_without_rewriting_history_or_approving_the_scope()
    {
        var meetingId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        const string purpose = "purpose-under-review";
        var authorization = RecordAuthorization(
            meetingId, sourceId, purpose, actorRoleVerified: true, evidenceReference: "audit:evidence-4");
        var originalVersion = Convert.ToInt64(Read(authorization, "Version"));

        CallVoid(authorization, "Revoke", Guid.NewGuid(), "consent-withdrawn", Now.AddMinutes(1));

        Assert.False(IsContentUseAuthorized(
            authorization,
            meetingId,
            sourceId,
            purpose,
            rolePolicyApproved: true,
            purposePolicyApproved: true,
            now: Now.AddMinutes(2)));
        Assert.NotNull(Read(authorization, "RevokedAt"));
        Assert.True(Convert.ToInt64(Read(authorization, "Version")) > originalVersion);
    }

    [Fact]
    public void Automatic_generation_fails_closed_without_an_approved_content_policy_even_with_AI_permission()
    {
        var meetingId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        const string purpose = "purpose-under-review";
        var authorization = RecordAuthorization(
            meetingId, sourceId, purpose, actorRoleVerified: true, evidenceReference: "audit:evidence-5");

        Assert.False(CanGenerateAutomatically(
            authorization, meetingId, sourceId, purpose,
            rolePolicyApproved: false,
            purposePolicyApproved: false,
            hasGenerateMinutesPermission: false,
            sourceOrigin: "transcript",
            sourceAvailable: true));
        Assert.False(CanGenerateAutomatically(
            authorization, meetingId, sourceId, purpose,
            rolePolicyApproved: false,
            purposePolicyApproved: false,
            hasGenerateMinutesPermission: true,
            sourceOrigin: "transcript",
            sourceAvailable: true));
        Assert.False(CanGenerateAutomatically(
            authorization, meetingId, sourceId, purpose,
            rolePolicyApproved: false,
            purposePolicyApproved: true,
            hasGenerateMinutesPermission: true,
            sourceOrigin: "transcript",
            sourceAvailable: true));

        var action = Justina.Api.Features.Access.JustinaAdministrationCatalog.Default.Actions
            .Single(candidate => candidate.Grant.ActionKey == Justina.Api.Features.Access.JustinaAdministrationCatalog.ActionKeys.GenerateMinutes);
        Assert.Equal(Justina.Api.Features.Access.JustinaAdministrationCatalog.ResourceKeys.AiWorkflow, action.Grant.ResourceKey);
        Assert.False(action.IsEnabled);
        Assert.False(action.IsPartnerAssignable);
    }

    [Fact]
    public void A_Teams_link_without_a_transcript_is_not_a_content_source()
    {
        var rules = RulesType();

        Assert.True(Convert.ToBoolean(CallStatic(rules, "IsUsableSourceOrigin", "transcript")));
        Assert.False(Convert.ToBoolean(CallStatic(rules, "IsUsableSourceOrigin", "teams-link")));
        Assert.True(Convert.ToBoolean(CallStatic(
            rules, "IsUsableTranscriptSource", "transcript", "transcript", "private/transcript-1")));
        Assert.False(Convert.ToBoolean(CallStatic(
            rules, "IsUsableTranscriptSource", "teams-link", "transcript", "private/transcript-1")));
        Assert.False(Convert.ToBoolean(CallStatic(
            rules, "IsUsableTranscriptSource", "transcript", "recording", "private/transcript-1")));
        Assert.False(Convert.ToBoolean(CallStatic(
            rules, "IsUsableTranscriptSource", "transcript", "transcript", "  ")));
    }

    [Fact]
    public void Proposed_AI_fields_remain_unconfirmed_until_a_human_confirms_them()
    {
        var actorId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var proposed = CreateField("service", "consultoria", "proposed", "transcript", sourceId, actorId);
        var pending = CreateField("paymentTerms", null, "pending", "transcript", sourceId, actorId);
        var manual = CreateField("scope", "análise inicial", "corrected", "manual", null, actorId);

        Assert.False(Convert.ToBoolean(CallStatic(RulesType(), "IsFieldConfirmed", proposed)));
        Assert.False(Convert.ToBoolean(CallStatic(RulesType(), "IsFieldConfirmed", pending)));
        Assert.Equal("transcript", Read(proposed, "SourceOrigin"));
        Assert.Equal("manual", Read(manual, "SourceOrigin"));

        CallVoid(proposed, "Confirm", actorId, Now.AddMinutes(1));
        Assert.True(Convert.ToBoolean(CallStatic(RulesType(), "IsFieldConfirmed", proposed)));
        Assert.Equal(actorId, Read(proposed, "ConfirmedByUserId"));
    }

    [Fact]
    public void Minute_versions_are_append_only_and_keep_pending_fields_visible()
    {
        var minute = CallStatic(MinuteType("Minute"), "Create", Guid.NewGuid(), Now);
        var firstPending = CreateField("service", null, "pending", "manual", null, Guid.NewGuid());
        var first = Call(minute, "AddVersion", TypedFieldArray(firstPending), Guid.NewGuid(), Now);
        var correctedField = CreateField("service", "consultoria", "corrected", "manual", null, Guid.NewGuid());
        var second = Call(minute, "AddVersion", TypedFieldArray(correctedField), Guid.NewGuid(), Now.AddMinutes(1));

        Assert.Equal(1, Convert.ToInt32(Read(first, "Number")));
        Assert.Equal(2, Convert.ToInt32(Read(second, "Number")));
        Assert.Equal("pending", Read(firstPending, "State"));
        Assert.Equal("corrected", Read(correctedField, "State"));
        Assert.Contains(ReadObjects(first, "PendingFields"), field => ReferenceEquals(field, firstPending));
        Assert.Equal(2, ReadObjects(minute, "Versions").Count);
    }

    [Fact]
    public void Confirmation_confirms_every_populated_field_including_manual_pending_fields()
    {
        var authorId = Guid.NewGuid();
        var confirmerId = Guid.NewGuid();
        var minute = CallStatic(MinuteType("Minute"), "Create", Guid.NewGuid(), Now);
        var manualPending = CreateField("manual", "typed by a person", "pending", "manual", null, authorId);
        var proposed = CreateField("proposal", "from transcript", "proposed", "transcript", Guid.NewGuid(), authorId);
        var corrected = CreateField("corrected", "reviewed value", "corrected", "manual", null, authorId);
        var empty = CreateField("empty", "  ", "pending", "manual", null, authorId);
        var sourceVersion = Call(
            minute,
            "AddVersion",
            TypedFieldArray(manualPending, proposed, corrected, empty),
            authorId,
            Now);

        var confirmedVersion = Call(minute, "ConfirmVersion", 1, confirmerId, Now.AddMinutes(1));
        var confirmedFields = ReadObjects(confirmedVersion, "Fields");

        Assert.Equal(2, Convert.ToInt32(Read(confirmedVersion, "Number")));
        Assert.Equal("pending", Read(manualPending, "State"));
        Assert.Equal("pending", Read(empty, "State"));
        foreach (var fieldName in new[] { "manual", "proposal", "corrected" })
        {
            var field = Assert.Single(confirmedFields, field => Equals(Read(field, "Name"), fieldName));
            Assert.Equal("confirmed", Read(field, "State"));
            Assert.Equal(confirmerId, Read(field, "ConfirmedByUserId"));
        }

        var stillPending = Assert.Single(confirmedFields, field => Equals(Read(field, "Name"), "empty"));
        Assert.Equal("pending", Read(stillPending, "State"));
        Assert.Contains(confirmedFields, field => Equals(Read(field, "SourceOrigin"), "manual"));
        Assert.Equal(1, Convert.ToInt32(Read(sourceVersion, "Number")));
    }

    private static object RecordAuthorization(
        Guid meetingId,
        Guid sourceId,
        string purpose,
        bool actorRoleVerified,
        string? evidenceReference) =>
        CallStatic(
            MinuteType("ContentUseAuthorization"),
            "Record",
            meetingId,
            sourceId,
            purpose,
            Guid.NewGuid(),
            "role-under-review",
            actorRoleVerified,
            evidenceReference,
            Now);

    private static bool IsContentUseAuthorized(
        object authorization,
        Guid meetingId,
        Guid sourceId,
        string purpose,
        bool rolePolicyApproved,
        bool purposePolicyApproved,
        DateTimeOffset? now = null) =>
        Convert.ToBoolean(CallStatic(
            RulesType(),
            "IsContentUseAuthorized",
            authorization,
            meetingId,
            sourceId,
            purpose,
            rolePolicyApproved,
            purposePolicyApproved,
            now ?? Now));

    private static bool MatchesScope(object authorization, Guid meetingId, Guid sourceId, string purpose) =>
        Convert.ToBoolean(Call(authorization, "MatchesScope", meetingId, sourceId, purpose));

    private static bool CanGenerateAutomatically(
        object authorization,
        Guid meetingId,
        Guid sourceId,
        string purpose,
        bool rolePolicyApproved,
        bool purposePolicyApproved,
        bool hasGenerateMinutesPermission,
        string sourceOrigin,
        bool sourceAvailable) =>
        Convert.ToBoolean(CallStatic(
            RulesType(),
            "CanGenerateAutomatically",
            authorization,
            meetingId,
            sourceId,
            purpose,
            rolePolicyApproved,
            purposePolicyApproved,
            hasGenerateMinutesPermission,
            sourceOrigin,
            sourceAvailable,
            Now));

    private static object CreateField(
        string name,
        string? value,
        string state,
        string sourceOrigin,
        Guid? sourceId,
        Guid authorUserId) =>
        CallStatic(
            MinuteType("MinuteField"),
            "Create",
            name,
            value,
            state,
            sourceOrigin,
            sourceId,
            authorUserId,
            Now);

    private static Type RulesType() => MinuteType("MinuteRules");

    private static Type MinuteType(string simpleName) =>
        ApiAssembly.GetType($"Justina.Api.Features.Minutes.{simpleName}")
        ?? throw new InvalidOperationException(
            $"T045 must add the test-first Minutes contract type 'Justina.Api.Features.Minutes.{simpleName}'.");

    private static object CallStatic(Type owner, string methodName, params object?[] arguments) =>
        Invoke(owner, null, methodName, BindingFlags.Public | BindingFlags.Static, arguments)
        ?? throw new InvalidOperationException($"T043 expects {owner.FullName}.{methodName} to return a value.");

    private static object Call(object target, string methodName, params object?[] arguments) =>
        Invoke(target.GetType(), target, methodName, BindingFlags.Public | BindingFlags.Instance, arguments)
        ?? throw new InvalidOperationException($"T043 expects {target.GetType().FullName}.{methodName} to return a value.");

    private static void CallVoid(object target, string methodName, params object?[] arguments) =>
        _ = Invoke(target.GetType(), target, methodName, BindingFlags.Public | BindingFlags.Instance, arguments);

    private static object? Invoke(
        Type owner,
        object? target,
        string methodName,
        BindingFlags bindingFlags,
        object?[] arguments)
    {
        var method = owner.GetMethods(bindingFlags)
            .Where(candidate => candidate.Name == methodName && candidate.GetParameters().Length == arguments.Length)
            .SingleOrDefault(candidate => ParametersAccept(candidate.GetParameters(), arguments));
        if (method is null)
        {
            throw new InvalidOperationException(
                $"T043 expects {owner.FullName}.{methodName} with {arguments.Length} compatible parameters.");
        }

        try
        {
            return method.Invoke(target, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static bool ParametersAccept(ParameterInfo[] parameters, object?[] arguments) =>
        parameters.Zip(arguments).All(pair =>
            pair.Second is null
                ? !pair.First.ParameterType.IsValueType
                    || Nullable.GetUnderlyingType(pair.First.ParameterType) is not null
                : pair.First.ParameterType.IsInstanceOfType(pair.Second)
                    || Nullable.GetUnderlyingType(pair.First.ParameterType)?.IsInstanceOfType(pair.Second) == true);

    private static object? Read(object owner, string propertyName) =>
        owner.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(owner)
        ?? (owner.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance) is null
            ? throw new InvalidOperationException($"T043 expects {owner.GetType().FullName}.{propertyName}.")
            : null);

    private static IReadOnlyList<object> ReadObjects(object owner, string propertyName) =>
        Read(owner, propertyName) is IEnumerable enumerable
            ? enumerable.Cast<object>().ToArray()
            : throw new InvalidOperationException($"T043 expects {owner.GetType().FullName}.{propertyName} to be enumerable.");

    private static Array TypedFieldArray(params object[] fields)
    {
        var fieldType = MinuteType("MinuteField");
        var result = Array.CreateInstance(fieldType, fields.Length);
        for (var index = 0; index < fields.Length; index++)
        {
            result.SetValue(fields[index], index);
        }

        return result;
    }
}
