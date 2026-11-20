using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Justina.Api.Features.Access;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.PreContracts;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Ai;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Security;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.IntegrationTests.Features.PreContracts;

[Collection(AuthApiTestCollection.Name)]
public sealed class PreContractTests
{
    private static readonly Guid RouteAttendanceId = Guid.Parse("00000000-0000-0000-0000-000000000144");

    [Theory]
    [InlineData("minutes/confirm")]
    [InlineData("pre-contract")]
    public async Task Confirmation_and_resume_routes_require_a_session(string relativeRoute)
    {
        using var factory = new PreContractApiFactory();
        using var client = factory.CreateInternalClient();
        var csrf = await GetCsrfAsync(client, TestContext.Current.CancellationToken);
        object body = relativeRoute switch
        {
            "minutes/confirm" => new { version = 1, advanceToProposal = false },
            "pre-contract" => new { version = 1, expectedOperationRevision = 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(relativeRoute), relativeRoute, "Unknown T044 route.")
        };
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            RoutePath(relativeRoute))
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-CSRF-Token", csrf);
        request.Headers.Add("Idempotency-Key", $"t044-anon-{Guid.NewGuid():N}");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Pre_contract_status_route_requires_a_session()
    {
        using var factory = new PreContractApiFactory();
        using var client = factory.CreateInternalClient();

        using var response = await client.GetAsync(
            $"/api/v1/attendances/{RouteAttendanceId:D}/pre-contract/1",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Pre_contract_status_uses_attendance_scoped_consult_permission_and_is_not_cacheable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t050-status-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        factory.AccessPolicy.ConsultMeetingPermissionGranted = true;
        factory.AccessPolicy.ClearRequests();
        using var response = await scenario.Client.GetAsync(
            $"/api/v1/attendances/{scenario.AttendanceId:D}/pre-contract/{scenario.PreContractVersion}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("pending", await ReadStringAsync(response, "state", cancellationToken));
        Assert.Contains(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ConsultMeeting
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.Meeting
            && request.Target.AttendanceId == scenario.AttendanceId);
        Assert.DoesNotContain(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords);
    }

    [Fact]
    public async Task Confirmation_without_proposal_advancement_keeps_the_minutes_and_creates_no_intent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);

        using var response = await ConfirmAsync(
            scenario,
            advanceToProposal: false,
            $"t044-no-advance-{Guid.NewGuid():N}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("not_requested", await ReadStringAsync(response, "preContractState", cancellationToken));
        Assert.Equal(0, await CountGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Confirmation_requires_an_explicit_proposal_advancement_choice()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            RoutePath("minutes/confirm", scenario.AttendanceId))
        {
            Content = JsonContent.Create(new { version = 1 })
        };
        request.Headers.Add("X-CSRF-Token", scenario.Csrf);
        request.Headers.Add("Idempotency-Key", $"t044-missing-advance-{Guid.NewGuid():N}");

        using var response = await scenario.Client.SendAsync(request, cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Confirmation_with_advancement_records_a_pending_intent_without_inline_generation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);

        using var response = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t044-advance-{Guid.NewGuid():N}",
            cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("pending", await ReadStringAsync(response, "preContractState", cancellationToken));
        Assert.False(string.IsNullOrWhiteSpace(await ReadStringAsync(response, "operationId", cancellationToken)));
        Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Replaying_concurrent_advancing_confirmations_creates_exactly_one_pending_intent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);
        var idempotencyKey = $"t044-replay-{Guid.NewGuid():N}";

        var responses = await Task.WhenAll(
            ConfirmAsync(scenario, advanceToProposal: true, idempotencyKey, cancellationToken),
            ConfirmAsync(scenario, advanceToProposal: true, idempotencyKey, cancellationToken));

        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            foreach (var response in responses)
            {
                Assert.Equal("pending", await ReadStringAsync(response, "preContractState", cancellationToken));
            }

            var operationIds = await Task.WhenAll(
                responses.Select(response => ReadStringAsync(response, "operationId", cancellationToken)));
            Assert.Single(operationIds.Distinct(StringComparer.Ordinal));
            Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Replaying_a_non_advancing_confirmation_returns_its_durable_receipt_without_an_intent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);
        var idempotencyKey = $"t044-no-advance-replay-{Guid.NewGuid():N}";

        using var first = await ConfirmAsync(scenario, advanceToProposal: false, idempotencyKey, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("not_requested", await ReadStringAsync(first, "preContractState", cancellationToken));

        using var replay = await ConfirmAsync(scenario, advanceToProposal: false, idempotencyKey, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("not_requested", await ReadStringAsync(replay, "preContractState", cancellationToken));

        using var changedRequest = await ConfirmAsync(scenario, advanceToProposal: true, idempotencyKey, cancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, changedRequest.StatusCode);
        Assert.Equal(1, await CountConfirmationReceiptsAsync(factory, scenario.AttendanceId, cancellationToken));
        Assert.Equal(0, await CountGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Concurrent_non_advancing_confirmations_with_the_same_key_replay_one_receipt()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);
        var idempotencyKey = $"t044-no-advance-concurrent-{Guid.NewGuid():N}";

        var responses = await Task.WhenAll(
            ConfirmAsync(scenario, advanceToProposal: false, idempotencyKey, cancellationToken),
            ConfirmAsync(scenario, advanceToProposal: false, idempotencyKey, cancellationToken));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            foreach (var response in responses)
            {
                Assert.Equal("not_requested", await ReadStringAsync(response, "preContractState", cancellationToken));
            }

            Assert.Equal(1, await CountConfirmationReceiptsAsync(factory, scenario.AttendanceId, cancellationToken));
            Assert.Equal(0, await CountGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Resume_without_an_advanced_confirmation_conflicts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: false,
            $"t044-resume-no-intent-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        Assert.Equal("not_requested", await ReadStringAsync(confirmation, "preContractState", cancellationToken));

        using var resume = await ResumeAsync(scenario, cancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, resume.StatusCode);
    }

    [Fact]
    public async Task Direct_resume_of_pending_intent_returns_403_without_its_own_AI_permission()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t044-resume-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        var pending = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        var operationRevision = await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken);
        using var pendingResume = await ResumeAtRevisionAsync(scenario, operationRevision, cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, pendingResume.StatusCode);

        factory.AccessPolicy.GeneratePreContractPermissionGranted = false;
        using var deniedResume = await ResumeAsync(scenario, cancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, deniedResume.StatusCode);
        Assert.Contains(factory.AccessPolicy.Requests, request =>
            request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow);
    }

    [Fact]
    public async Task Worker_keeps_missing_service_type_pending_without_sending_AI_content()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-missing-fields-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var preContract = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractStates.Pending, preContract.State);
        Assert.Equal(PreContractPendingReasonCodes.ServiceTypeUnavailable, preContract.PendingReasonCode);
        Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Worker_keeps_ambiguous_service_fields_pending_without_sending_AI_content()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(
            scenario,
            cancellationToken,
            includeSyntheticCompatibilityPair: true,
            ambiguousServiceField: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-ambiguous-fields-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var preContract = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractStates.Pending, preContract.State);
        Assert.Equal(PreContractPendingReasonCodes.ServiceTypeAmbiguous, preContract.PendingReasonCode);
    }

    [Fact]
    public async Task Resume_records_a_valid_human_selection_and_replays_the_single_generated_version()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        var firstTemplateId = await CreateApprovedSyntheticTemplateAsync(scenario, "T049 candidate one", cancellationToken);
        var selectedTemplateId = await CreateApprovedSyntheticTemplateAsync(scenario, "T049 candidate two", cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-selection-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);
        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var pending = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractPendingReasonCodes.TemplateAmbiguous, pending.PendingReasonCode);
        Assert.NotEqual(firstTemplateId, selectedTemplateId);
        var operationRevision = await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken);
        var resumeKey = $"t049-lost-202-{Guid.NewGuid():N}";

        using var selection = await ResumeWithSelectionAsync(
            scenario,
            operationRevision,
            selectedTemplateId,
            "A human selected the second synthetic test candidate.",
            cancellationToken,
            resumeKey);

        Assert.Equal(HttpStatusCode.Accepted, selection.StatusCode);
        var selected = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(selectedTemplateId, selected.SelectedTemplateId);
        Assert.Equal(1, selected.SelectedTemplateVersionNumber);
        Assert.Equal("A human selected the second synthetic test candidate.", selected.SelectionReason);
        Assert.Equal(scenario.User.AdminUserId, selected.SelectedByAdminUserId);

        await Task.WhenAll(
            ProcessPendingPreContractsAsync(factory, cancellationToken),
            ProcessPendingPreContractsAsync(factory, cancellationToken));

        Assert.Single(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        Assert.Equal(1, await CountGeneratedVersionsAsync(factory, scenario.AttendanceId, cancellationToken));
        using var replay = await ResumeWithSelectionAsync(
            scenario,
            operationRevision,
            selectedTemplateId,
            "A human selected the second synthetic test candidate.",
            cancellationToken,
            resumeKey);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("generated", await ReadStringAsync(replay, "state", cancellationToken));
        Assert.Equal(1, await CountResumeReceiptsAsync(factory, pending.ExternalOperationId, cancellationToken));

        await ProcessPendingPreContractsAsync(factory, cancellationToken);
        Assert.Single(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        Assert.Equal(1, await CountGeneratedVersionsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Resume_same_key_concurrent_replay_is_safe_and_different_payload_conflicts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-resume-idempotency-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);
        var pending = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        var operationRevision = await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken);
        var resumeKey = $"t049-resume-concurrent-{Guid.NewGuid():N}";
        var duplicateResponses = await Task.WhenAll(
            ResumeAtRevisionAsync(scenario, operationRevision, cancellationToken, resumeKey),
            ResumeAtRevisionAsync(scenario, operationRevision, cancellationToken, resumeKey));
        try
        {
            Assert.All(duplicateResponses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
            Assert.Equal(1, await CountResumeReceiptsAsync(factory, pending.ExternalOperationId, cancellationToken));
            Assert.Equal(operationRevision + 1,
                await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken));

            using var changedPayload = await ResumeWithSelectionAsync(
                scenario,
                operationRevision,
                Guid.NewGuid(),
                "This is a different request payload.",
                cancellationToken,
                resumeKey);
            Assert.Equal(HttpStatusCode.Conflict, changedPayload.StatusCode);
            Assert.Equal("idempotency_key_reused", await ReadStringAsync(changedPayload, "code", cancellationToken));
            Assert.Equal(1, await CountResumeReceiptsAsync(factory, pending.ExternalOperationId, cancellationToken));
            Assert.Null((await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken)).SelectedTemplateId);
        }
        finally
        {
            foreach (var response in duplicateResponses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Resume_rejects_an_empty_selected_template_id_without_recording_a_receipt()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-empty-template-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        var pending = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        var operationRevision = await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken);

        using var response = await ResumeWithSelectionAsync(
            scenario,
            operationRevision,
            Guid.Empty,
            "The selected template id is invalid.",
            cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountResumeReceiptsAsync(factory, pending.ExternalOperationId, cancellationToken));
    }

    [Fact]
    public async Task Concurrent_different_template_choices_at_one_revision_accept_only_the_winner()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        var firstTemplateId = await CreateApprovedSyntheticTemplateAsync(scenario, "T049 concurrent choice one", cancellationToken);
        var secondTemplateId = await CreateApprovedSyntheticTemplateAsync(scenario, "T049 concurrent choice two", cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-concurrent-choices-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);
        var pending = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractPendingReasonCodes.TemplateAmbiguous, pending.PendingReasonCode);
        var operationRevision = await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken);

        var responses = await Task.WhenAll(
            ResumeWithSelectionAsync(
                scenario,
                operationRevision,
                firstTemplateId,
                "The first administrator choice.",
                cancellationToken,
                $"t049-choice-a-{Guid.NewGuid():N}"),
            ResumeWithSelectionAsync(
                scenario,
                operationRevision,
                secondTemplateId,
                "The second administrator choice.",
                cancellationToken,
                $"t049-choice-b-{Guid.NewGuid():N}"));
        try
        {
            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Accepted));
            Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
            var selected = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
            Assert.Contains(selected.SelectedTemplateId, new Guid?[] { firstTemplateId, secondTemplateId });
            Assert.Equal(1, await CountResumeReceiptsAsync(factory, pending.ExternalOperationId, cancellationToken));
            Assert.Equal(operationRevision + 1,
                await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken));
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Resume_advances_the_same_pending_operation_after_a_retryable_policy_failure()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory(approveSyntheticCompatibilityPair: true, policyAvailable: false);
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await CreateApprovedSyntheticTemplateAsync(scenario, "T049 retryable synthetic template", cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-resume-retry-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);
        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var pending = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractPendingReasonCodes.CompatibilityUnavailable, pending.PendingReasonCode);
        var operationRevision = await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken);

        factory.CompatibilityPolicy.PolicyAvailable = true;
        using var resumed = await ResumeAtRevisionAsync(scenario, operationRevision, cancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, resumed.StatusCode);
        Assert.Equal(1, await CountGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
        Assert.True(await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken) > operationRevision);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Single(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        Assert.Equal(1, await CountGeneratedVersionsAsync(factory, scenario.AttendanceId, cancellationToken));
        Assert.Equal(1, await CountGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Unknown_transport_outcome_is_not_retried_by_worker_or_resume()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        var templateId = await CreateApprovedSyntheticTemplateAsync(scenario, "T049 uncertain-outcome synthetic template", cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-unknown-outcome-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        factory.AiTransport.ThrowAfterRecording = true;
        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Single(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var pending = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractStates.Pending, pending.State);
        Assert.Equal(PreContractPendingReasonCodes.TransportOutcomeUnknown, pending.PendingReasonCode);
        Assert.Equal(ExternalOperationState.Unknown, await ReadOperationStateAsync(factory, pending.ExternalOperationId, cancellationToken));
        var operationRevision = await ReadOperationRevisionAsync(factory, pending.ExternalOperationId, cancellationToken);

        using var unrecordedSelection = await ResumeWithSelectionAsync(
            scenario,
            operationRevision,
            templateId,
            "A selection cannot be accepted for an unknown operation.",
            cancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, unrecordedSelection.StatusCode);
        Assert.Equal("precontract.selection_not_recorded", await ReadStringAsync(unrecordedSelection, "code", cancellationToken));
        Assert.Equal(0, await CountResumeReceiptsAsync(factory, pending.ExternalOperationId, cancellationToken));
        Assert.Null((await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken)).SelectedTemplateId);

        factory.AiTransport.ThrowAfterRecording = false;
        using var resume = await ResumeAtRevisionAsync(scenario, operationRevision, cancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, resume.StatusCode);
        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Single(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        Assert.Equal(0, await CountGeneratedVersionsAsync(factory, scenario.AttendanceId, cancellationToken));
        Assert.Equal(1, await CountGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
        Assert.Equal(ExternalOperationState.Unknown, await ReadOperationStateAsync(factory, pending.ExternalOperationId, cancellationToken));
    }

    [Fact]
    public async Task Expired_processing_lease_is_reconciled_to_unknown_without_a_second_AI_send()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory();
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-expired-lease-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        var preContract = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var operation = await dbContext.ExternalOperations.SingleAsync(
                item => item.Id == preContract.ExternalOperationId,
                cancellationToken);
            var trackedPreContract = await dbContext.PreContracts.SingleAsync(
                item => item.Id == preContract.Id,
                cancellationToken);
            var startedAt = DateTimeOffset.UtcNow;
            operation.BeginAttempt(Guid.NewGuid(), startedAt, TimeSpan.FromMilliseconds(1));
            trackedPreContract.MarkProcessing(startedAt);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var reconciled = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractStates.Pending, reconciled.State);
        Assert.Equal(PreContractPendingReasonCodes.TransportOutcomeUnknown, reconciled.PendingReasonCode);
        Assert.Equal(ExternalOperationState.Unknown, await ReadOperationStateAsync(factory, reconciled.ExternalOperationId, cancellationToken));

        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        Assert.Equal(ExternalOperationState.Unknown, await ReadOperationStateAsync(factory, reconciled.ExternalOperationId, cancellationToken));
    }

    [Fact]
    public async Task Worker_keeps_an_unapproved_service_type_pair_pending_without_sending_AI_content()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory(approveSyntheticCompatibilityPair: false);
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await CreateApprovedSyntheticTemplateAsync(scenario, "T049 denied synthetic template", cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-unapproved-pair-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var preContract = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractPendingReasonCodes.CompatibilityUnapproved, preContract.PendingReasonCode);
        Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    [Fact]
    public async Task Worker_keeps_an_unavailable_compatibility_policy_pending_without_sending_AI_content()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new PreContractApiFactory(policyAvailable: false);
        await using var scenario = await CreateScenarioAsync(factory, cancellationToken);
        await CreateApprovedSyntheticTemplateAsync(scenario, "T049 unavailable-policy template", cancellationToken);
        await SaveSyntheticManualMinutesAsync(scenario, cancellationToken, includeSyntheticCompatibilityPair: true);
        using var confirmation = await ConfirmAsync(
            scenario,
            advanceToProposal: true,
            $"t049-unavailable-policy-{Guid.NewGuid():N}",
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);

        await ProcessPendingPreContractsAsync(factory, cancellationToken);

        Assert.Empty(factory.AiTransport.Calls.Where(call => call.AttendanceId == scenario.AttendanceId));
        var preContract = await ReadPreContractAsync(factory, scenario.AttendanceId, cancellationToken);
        Assert.Equal(PreContractPendingReasonCodes.CompatibilityUnavailable, preContract.PendingReasonCode);
        Assert.Equal(1, await CountPendingGenerationIntentsAsync(factory, scenario.AttendanceId, cancellationToken));
    }

    private static async Task<PreContractScenario> CreateScenarioAsync(
        PreContractApiFactory factory,
        CancellationToken cancellationToken)
    {
        await LeadFlowTestSupport.RequireDatabaseAsync(factory, cancellationToken);
        var user = await factory.CreateUserAsync(emailConfirmed: true, cancellationToken);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, cancellationToken);
        var client = factory.CreateInternalClient();
        var csrf = await AccessEndpointTestSupport.LoginInternalAsync(client, user, cancellationToken);
        factory.AccessPolicy.ManageMeetingRecordsPermissionGranted = true;
        var attendanceId = await LeadFlowTestSupport.RegisterLeadAsync(client, csrf, partnerId, cancellationToken);
        var meetingId = await CreateConfirmedMeetingAsync(factory, attendanceId, user.AdminUserId, cancellationToken);
        return new PreContractScenario(
            client,
            user,
            attendanceId,
            meetingId,
            factory.CompatibilityPolicy.ServiceKey,
            factory.CompatibilityPolicy.TypeKey,
            csrf);
    }

    private static async Task<Guid> CreateConfirmedMeetingAsync(
        PreContractApiFactory factory,
        Guid attendanceId,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var id = Guid.NewGuid();
        var createdAt = DateTimeOffset.UtcNow;
        var start = createdAt.AddDays(1);
        var meeting = new MeetingEntity(
            id, attendanceId, actorUserId, "integration-tenant", "organizer@example.test",
            start, start.AddHours(1), "UTC", createdAt);
        meeting.MarkConfirmationPending(createdAt.AddSeconds(1));
        meeting.ConfirmVerified(
            start, start.AddHours(1), "UTC", $"graph-event-{id:N}", null,
            $"https://teams.microsoft.com/l/meetup-join/{id:N}", createdAt.AddSeconds(2));
        dbContext.Meetings.Add(meeting);
        await dbContext.SaveChangesAsync(cancellationToken);
        return id;
    }

    private static async Task SaveSyntheticManualMinutesAsync(
        PreContractScenario scenario,
        CancellationToken cancellationToken,
        bool includeSyntheticCompatibilityPair = false,
        bool ambiguousServiceField = false)
    {
        var fields = !includeSyntheticCompatibilityPair
            ? new[]
            {
                new { name = "field-under-test", value = "synthetic-confirmed-value", origin = "manual" }
            }
            : ambiguousServiceField
                ? new[]
                {
                    new { name = "service", value = scenario.ServiceKey, origin = "manual" },
                    new { name = "Service", value = scenario.ServiceKey, origin = "manual" },
                    new { name = "type", value = scenario.TypeKey, origin = "manual" },
                    new { name = "field-under-test", value = "synthetic-confirmed-value", origin = "manual" }
                }
                : new[]
                {
                    new { name = "service", value = scenario.ServiceKey, origin = "manual" },
                    new { name = "type", value = scenario.TypeKey, origin = "manual" },
                    new { name = "field-under-test", value = "synthetic-confirmed-value", origin = "manual" }
                };

        using var response = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Put,
            RoutePath("minutes", scenario.AttendanceId),
            scenario.Csrf,
            new
            {
                meetingId = scenario.MeetingId,
                expectedVersion = 0,
                fields
            },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> ConfirmAsync(
        PreContractScenario scenario,
        bool advanceToProposal,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            RoutePath("minutes/confirm", scenario.AttendanceId))
        {
            Content = JsonContent.Create(new { version = 1, advanceToProposal })
        };
        request.Headers.Add("X-CSRF-Token", scenario.Csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        var response = await scenario.Client.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            scenario.PreContractVersion = json.RootElement.GetProperty("minuteVersion").GetInt32();
        }

        return response;
    }

    private static async Task<HttpResponseMessage> ResumeAsync(
        PreContractScenario scenario,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            RoutePath("pre-contract", scenario.AttendanceId))
        {
            Content = JsonContent.Create(new { version = scenario.PreContractVersion, expectedOperationRevision = 1 })
        };
        request.Headers.Add("X-CSRF-Token", scenario.Csrf);
        request.Headers.Add("Idempotency-Key", $"t044-resume-{Guid.NewGuid():N}");
        return await scenario.Client.SendAsync(request, cancellationToken);
    }

    private static async Task<HttpResponseMessage> ResumeWithSelectionAsync(
        PreContractScenario scenario,
        long expectedOperationRevision,
        Guid selectedTemplateId,
        string reason,
        CancellationToken cancellationToken,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            RoutePath("pre-contract", scenario.AttendanceId))
        {
            Content = JsonContent.Create(new
            {
                version = scenario.PreContractVersion,
                expectedOperationRevision,
                selectedTemplateId,
                selectedTemplateVersion = 1,
                selectionReason = reason
            })
        };
        request.Headers.Add("X-CSRF-Token", scenario.Csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? $"t049-resume-{Guid.NewGuid():N}");
        return await scenario.Client.SendAsync(request, cancellationToken);
    }

    private static async Task<HttpResponseMessage> ResumeAtRevisionAsync(
        PreContractScenario scenario,
        long expectedOperationRevision,
        CancellationToken cancellationToken,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            RoutePath("pre-contract", scenario.AttendanceId))
        {
            Content = JsonContent.Create(new { version = scenario.PreContractVersion, expectedOperationRevision })
        };
        request.Headers.Add("X-CSRF-Token", scenario.Csrf);
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? $"t049-resume-retry-{Guid.NewGuid():N}");
        return await scenario.Client.SendAsync(request, cancellationToken);
    }

    private static async Task<Guid> CreateApprovedSyntheticTemplateAsync(
        PreContractScenario scenario,
        string name,
        CancellationToken cancellationToken)
    {
        using var createResponse = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            "/api/v1/contract-templates",
            scenario.Csrf,
            new { name, description = "Synthetic test fixture only." },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        using var json = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync(cancellationToken));
        var templateId = json.RootElement.GetProperty("id").GetGuid();
        var revision = json.RootElement.GetProperty("revision").GetInt64();

        using var versionResponse = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            $"/api/v1/contract-templates/{templateId:D}/versions",
            scenario.Csrf,
            new
            {
                content = "Synthetic test template content; not a legal template.",
                service = scenario.ServiceKey,
                type = scenario.TypeKey,
                expectedVersion = revision
            },
            cancellationToken);
        Assert.Equal(HttpStatusCode.Created, versionResponse.StatusCode);

        using var approvalResponse = await AccessEndpointTestSupport.SendJsonAsync(
            scenario.Client,
            HttpMethod.Post,
            $"/api/v1/contract-templates/{templateId:D}/versions/1/approval",
            scenario.Csrf,
            new { },
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, approvalResponse.StatusCode);
        return templateId;
    }

    private static async Task ProcessPendingPreContractsAsync(
        PreContractApiFactory factory,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<GeneratePreContractHandler>();
        await handler.ProcessPendingAsync(cancellationToken);
    }

    private static async Task<PreContract> ReadPreContractAsync(
        PreContractApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.PreContracts.AsNoTracking()
            .SingleAsync(item => item.AttendanceId == attendanceId, cancellationToken);
    }

    private static async Task<long> ReadOperationRevisionAsync(
        PreContractApiFactory factory,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.AsNoTracking()
            .Where(item => item.Id == operationId)
            .Select(item => item.Version)
            .SingleAsync(cancellationToken);
    }

    private static async Task<ExternalOperationState> ReadOperationStateAsync(
        PreContractApiFactory factory,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.AsNoTracking()
            .Where(item => item.Id == operationId)
            .Select(item => item.State)
            .SingleAsync(cancellationToken);
    }

    private static async Task<int> CountGeneratedVersionsAsync(
        PreContractApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.PreContracts
            .Where(item => item.AttendanceId == attendanceId)
            .SelectMany(item => item.Versions)
            .CountAsync(cancellationToken);
    }

    private static async Task<int> CountGenerationIntentsAsync(
        PreContractApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.CountAsync(
            operation => operation.AttendanceId == attendanceId
                && operation.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract,
            cancellationToken);
    }

    private static async Task<int> CountPendingGenerationIntentsAsync(
        PreContractApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.ExternalOperations.CountAsync(
            operation => operation.AttendanceId == attendanceId
                && operation.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
                && operation.State == ExternalOperationState.Pending,
            cancellationToken);
    }

    private static async Task<int> CountConfirmationReceiptsAsync(
        PreContractApiFactory factory,
        Guid attendanceId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.MinuteConfirmationReceipts.CountAsync(
            receipt => receipt.AttendanceId == attendanceId,
            cancellationToken);
    }

    private static async Task<int> CountResumeReceiptsAsync(
        PreContractApiFactory factory,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        return await dbContext.PreContractResumeReceipts.CountAsync(
            receipt => receipt.ExternalOperationId == operationId,
            cancellationToken);
    }

    private static async Task<string?> ReadStringAsync(
        HttpResponseMessage response,
        string propertyName,
        CancellationToken cancellationToken)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return json.RootElement.TryGetProperty(propertyName, out var value) ? value.ToString() : null;
    }

    private static async Task<string> GetCsrfAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var response = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf", cancellationToken);
        Assert.False(string.IsNullOrWhiteSpace(response?.Token));
        return response!.Token;
    }

    private static string RoutePath(string relativeRoute, Guid? attendanceId = null)
    {
        var suffix = relativeRoute switch
        {
            "minutes" => "minutes",
            "minutes/confirm" => "minutes/confirm",
            "pre-contract" => "pre-contract",
            _ => throw new ArgumentOutOfRangeException(nameof(relativeRoute), relativeRoute, "Unknown T044 route.")
        };

        return $"/api/v1/attendances/{(attendanceId ?? RouteAttendanceId):D}/{suffix}";
    }

    private sealed class PreContractScenario(
        HttpClient client,
        AppIdentityUser user,
        Guid attendanceId,
        Guid meetingId,
        string serviceKey,
        string typeKey,
        string csrf) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;
        public AppIdentityUser User { get; } = user;
        public Guid AttendanceId { get; } = attendanceId;
        public Guid MeetingId { get; } = meetingId;
        public string ServiceKey { get; } = serviceKey;
        public string TypeKey { get; } = typeKey;
        public int PreContractVersion { get; set; } = 1;
        public string Csrf { get; } = csrf;

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class PreContractApiFactory(
    bool approveSyntheticCompatibilityPair = true,
    bool policyAvailable = true) : JustinaWebApplicationFactory
{
    private readonly PreContractTestResourceAccessPolicy accessPolicy = new();
    private readonly TestPreContractCompatibilityPolicy compatibilityPolicy = new(approveSyntheticCompatibilityPair, policyAvailable);
    private readonly RecordingPreContractAiTransport aiTransport = new();

    public PreContractTestResourceAccessPolicy AccessPolicy => accessPolicy;
    public TestPreContractCompatibilityPolicy CompatibilityPolicy => compatibilityPolicy;
    public RecordingPreContractAiTransport AiTransport => aiTransport;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IResourceAccessPolicy>();
            services.AddSingleton(accessPolicy);
            services.AddSingleton<IResourceAccessPolicy>(accessPolicy);

            services.RemoveAll<IPreContractCompatibilityPolicy>();
            services.AddSingleton<IPreContractCompatibilityPolicy>(compatibilityPolicy);

            services.RemoveAll<IPreContractAiTransport>();
            services.AddSingleton<IPreContractAiTransport>(aiTransport);
        });
    }
}

internal sealed class TestPreContractCompatibilityPolicy(
    bool approveSyntheticCompatibilityPair,
    bool policyAvailable) : IPreContractCompatibilityPolicy
{
    public string ServiceKey { get; } = $"t049-{Guid.NewGuid():N}-service";
    public string TypeKey { get; } = $"t049-{Guid.NewGuid():N}-type";
    public bool ApproveSyntheticCompatibilityPair { get; set; } = approveSyntheticCompatibilityPair;
    public bool PolicyAvailable { get; set; } = policyAvailable;

    public ValueTask<bool> IsApprovedAsync(string serviceKey, string typeKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!PolicyAvailable)
        {
            return ValueTask.FromException<bool>(new InvalidOperationException("Synthetic test policy is unavailable."));
        }

        return ValueTask.FromResult(
            ApproveSyntheticCompatibilityPair
            && serviceKey == ServiceKey
            && typeKey == TypeKey);
    }
}

internal sealed class RecordingPreContractAiTransport : IPreContractAiTransport
{
    private readonly ConcurrentQueue<PreContractAiRequest> calls = new();

    public IReadOnlyCollection<PreContractAiRequest> Calls => calls.ToArray();
    public bool ThrowAfterRecording { get; set; }

    public Task<PreContractAiResponse> GenerateAsync(PreContractAiRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.Enqueue(request);
        if (ThrowAfterRecording)
        {
            return Task.FromException<PreContractAiResponse>(new TimeoutException("Synthetic provider outcome is uncertain."));
        }

        return Task.FromResult(new PreContractAiResponse($"synthetic://generated/{request.OperationId:N}"));
    }
}

internal sealed class PreContractTestResourceAccessPolicy : IResourceAccessPolicy
{
    private readonly ConcurrentQueue<ResourceAccessRequest> requests = new();

    // Test-only policy fixture for exercising the specific-action 403 path;
    // this does not enable or grant pre-contract generation in production.
    public bool GeneratePreContractPermissionGranted { get; set; } = true;
    public bool ManageMeetingRecordsPermissionGranted { get; set; }
    public bool ConsultMeetingPermissionGranted { get; set; }
    public IReadOnlyCollection<ResourceAccessRequest> Requests => requests.ToArray();

    public void ClearRequests()
    {
        while (requests.TryDequeue(out _))
        {
        }
    }

    public ValueTask<ResourceAccessDecision> EvaluateAsync(
        ResourceAccessRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        requests.Enqueue(request);
        var isPreContractGeneration = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.GeneratePreContract
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.AiWorkflow;
        var isMeetingRecordManagement = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ManageMeetingRecords
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.Meeting;
        var isMeetingConsultation = request.Target.Action == JustinaAdministrationCatalog.ActionKeys.ConsultMeeting
            && request.Target.ResourceType == JustinaAdministrationCatalog.ResourceKeys.Meeting;
        var denied = isPreContractGeneration
            ? !GeneratePreContractPermissionGranted
            : isMeetingRecordManagement && !ManageMeetingRecordsPermissionGranted
                || isMeetingConsultation && !ConsultMeetingPermissionGranted;
        var allowed = !denied;
        return ValueTask.FromResult(allowed ? ResourceAccessDecision.Allowed : ResourceAccessDecision.Forbidden);
    }
}
