using Justina.Api.Features.Documents;
using Justina.Api.Infrastructure.Http;
using Justina.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Justina.Api.Features.Leads;

public static class LeadEndpoints
{
    public static IServiceCollection AddLeadFeature(this IServiceCollection services)
    {
        services.TryAddScoped<IAssignmentAuthorizationPolicy, IdentityAssignmentAuthorizationPolicy>();
        services.AddScoped<IResourceAccessPolicy, LeadAttendanceResourceAccessPolicy>();
        services.AddScoped<LeadCommandHandler>();
        services.AddScoped<LeadRegistrationDocuments>();
        return services;
    }

    public static IEndpointRouteBuilder MapLeadEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ApiDefaults.ApiV1Prefix).WithTags("Leads and attendances");

        group.MapPost("/leads", async (
                HttpContext context,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.RegisterRequestAsync(context, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPut("/attendances/{attendanceId:guid}/lead", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] LeadEditRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.UpdatePartnerLeadAsync(context, attendanceId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapDelete("/attendances/{attendanceId:guid}/lead", async (
                Guid attendanceId,
                [FromQuery] long? expectedVersion,
                HttpContext context,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.DeleteLeadAsync(context, attendanceId, expectedVersion, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapGet("/attendances/{attendanceId:guid}/published-contract-review",
            (Guid attendanceId, HttpContext context, [FromServices] LeadCommandHandler handler, CancellationToken cancellationToken) =>
                handler.GetPublishedContractReviewAsync(context, attendanceId, cancellationToken))
            .RequireAuthorization();

        group.MapGet("/attendances", async (
                HttpContext context,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ListAsync(context, cancellationToken))
            .RequireAuthorization();

        group.MapGet("/attendances/{attendanceId:guid}", async (
                Guid attendanceId,
                HttpContext context,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.GetAsync(context, attendanceId, cancellationToken))
            .RequireAuthorization();

        group.MapGet("/attendances/{attendanceId:guid}/history", async (
                Guid attendanceId,
                HttpContext context,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.GetHistoryAsync(context, attendanceId, cancellationToken))
            .RequireAuthorization();

        group.MapPost("/attendances/{attendanceId:guid}/assignment", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] AssignmentRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.AssignAsync(context, attendanceId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPut("/attendances/{attendanceId:guid}/commercial-follow-up", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] CommercialFollowUpRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.UpdateCommercialFollowUpAsync(context, attendanceId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPut("/settings/assignment", async (
                HttpContext context,
                [FromBody] AssignmentPolicyRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ConfigureAssignmentAsync(context, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        if (endpoints.ServiceProvider.GetService<HistoricalCrmFixtures>() is not null)
            MapHistoricalMeetingEndpoints(group);

        return endpoints;
    }

    // The isolated integration host still verifies the pre-transition behavior.
    private static void MapHistoricalMeetingEndpoints(RouteGroupBuilder group)
    {
        group.MapPost("/attendances/{attendanceId:guid}/meeting-request", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] MeetingRequestCreateRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.RequestMeetingAsync(context, attendanceId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapGet("/meeting-requests", async (
                HttpContext context,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ListMeetingRequestsAsync(context, cancellationToken))
            .RequireAuthorization();

        group.MapGet("/meeting-request-participants", async (
                HttpContext context,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ListMeetingRequestParticipantsAsync(context, cancellationToken))
            .RequireAuthorization();

        group.MapPut("/attendances/{attendanceId:guid}/meeting-request/forward", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] MeetingRequestForwardRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ForwardMeetingRequestAsync(context, attendanceId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPut("/attendances/{attendanceId:guid}/meeting-request/more-options", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] MeetingRequestVersionRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.RequestMoreMeetingOptionsAsync(context, attendanceId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();

        group.MapPut("/attendances/{attendanceId:guid}/meeting-request/schedule", async (
                Guid attendanceId,
                HttpContext context,
                [FromBody] MeetingRequestScheduleRequest request,
                [FromServices] LeadCommandHandler handler,
                CancellationToken cancellationToken) =>
                await handler.ScheduleMeetingRequestAsync(context, attendanceId, request, cancellationToken))
            .RequireAuthorization()
            .AddEndpointFilter<CsrfEndpointFilter>();
    }
}

public sealed class HistoricalCrmFixtures;
