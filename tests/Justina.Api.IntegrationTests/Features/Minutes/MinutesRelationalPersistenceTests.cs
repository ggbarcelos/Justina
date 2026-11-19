using Justina.Api.Features.Access;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.PreContracts;
using Justina.Api.Features.Scheduling;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Features.Access;
using Justina.Api.IntegrationTests.Features.Leads;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Justina.Api.IntegrationTests.Features.Minutes;

[Collection(AuthApiTestCollection.Name)]
public sealed class MinutesRelationalPersistenceTests
{
    [Fact]
    public async Task Meeting_records_minutes_and_precontract_preserve_provenance_and_constraints()
    {
        var ct = TestContext.Current.CancellationToken;
        using var factory = new MinutesApiFactory();
        Assert.SkipWhen(!factory.HasDatabase, "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database.");
        await factory.MigrateAsync(ct);
        var user = await factory.CreateUserAsync(true, ct);
        var partnerId = await LeadFlowTestSupport.CreatePartnerAsync(factory, ct);
        try
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = new DateTimeOffset(2040, 5, 12, 14, 0, 0, TimeSpan.Zero);
            var leadId = Guid.NewGuid();
            var attendanceId = Guid.NewGuid();
            var actor = user.AdminUserId;
            db.Leads.Add(new LeadEntity(leadId, partnerId, actor, "Test", "contact", "test@example.test", "reason", "internal", now));
            db.Attendances.Add(new AttendanceEntity(attendanceId, leadId, partnerId, actor, null, now));
            await db.SaveChangesAsync(ct);
            var meeting = new MeetingEntity(Guid.NewGuid(), attendanceId, actor, "tenant", "organizer@example.test", now.AddHours(1), now.AddHours(2), "UTC", now);
            db.Meetings.Add(meeting);
            await db.SaveChangesAsync(ct);
            var occurrence = new MeetingOccurrence(Guid.NewGuid(), meeting.Id, now.AddHours(1), actor, now.AddHours(2), "manual", "private://occurrence");
            var content = new MeetingContent(Guid.NewGuid(), meeting.Id, "graph", "transcript", "private://transcript", actor, now.AddHours(2), now.AddHours(1), "artifact-id");
            db.MeetingOccurrences.Add(occurrence);
            db.MeetingContents.Add(content);
            await db.SaveChangesAsync(ct);
            var authorization = ContentUseAuthorization.Record(meeting.Id, content.Id, "minutes.generate", actor, "synthetic-role", true, "private://grant", now.AddHours(2));
            db.ContentUseAuthorizations.Add(authorization);
            await db.SaveChangesAsync(ct);
            authorization.Revoke(actor, "synthetic-role", true, "withdrawn", "private://revocation", now.AddHours(3));
            await db.SaveChangesAsync(ct);
            var minute = Minute.Create(attendanceId, meeting.Id, now.AddHours(3));
            var field = MinuteField.Create("subject", "value", MinuteFieldStates.Corrected, "graph", content.Id, actor, now.AddHours(3));
            minute.AddVersion([field], actor, now.AddHours(3));
            var confirmed = minute.ConfirmVersion(1, actor, now.AddHours(4));
            db.Minutes.Add(minute);
            await db.SaveChangesAsync(ct);
            var templateId = Guid.NewGuid();
            db.TemplateDefinitions.Add(new TemplateDefinitionEntity(templateId, "contract", "Synthetic template", null, true, 1, now, now));
            var template = new TemplateVersionEntity(templateId, 1, "synthetic-service", "synthetic-type", "template", null, actor, now);
            db.TemplateVersions.Add(template);
            await db.SaveChangesAsync(ct);
            var operation = new ExternalOperation(attendanceId, PreContractOperation.Type, user.Id, "precontract.generate", PreContractOperation.ResourceType, confirmed.Id, confirmed.Number, "idempotency-key", new string('a', 64), now.AddHours(4));
            db.ExternalOperations.Add(operation);
            await db.SaveChangesAsync(ct);
            var contract = new PreContract(Guid.NewGuid(), attendanceId, confirmed, operation, now.AddHours(4));
            var generated = contract.AddGeneratedVersion(template, "private://generated", actor, now.AddHours(5), confirmed.Fields, [new PreContractGapInput("missing", "not_provided")]);
            db.PreContracts.Add(contract);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            var loadedOccurrence = await db.MeetingOccurrences.AsNoTracking().SingleAsync(x => x.Id == occurrence.Id, ct);
            Assert.Equal(meeting.Id, loadedOccurrence.MeetingId);
            Assert.Equal(actor, loadedOccurrence.RecordedByUserId);
            Assert.Equal("private://occurrence", loadedOccurrence.EvidenceReference);
            var loadedContent = await db.MeetingContents.AsNoTracking().SingleAsync(x => x.Id == content.Id, ct);
            Assert.Equal("private://transcript", loadedContent.ContentReference);
            Assert.Equal("artifact-id", loadedContent.GraphArtifactId);
            Assert.Equal("graph", loadedContent.SourceOrigin);
            Assert.Equal("transcript", loadedContent.ContentType);
            var loadedAuth = await db.ContentUseAuthorizations.AsNoTracking().Include(x => x.Revisions).SingleAsync(x => x.Id == authorization.Id, ct);
            Assert.Equal((meeting.Id, content.Id, "minutes.generate"), (loadedAuth.MeetingId, loadedAuth.SourceId, loadedAuth.Purpose));
            Assert.Equal(actor, loadedAuth.ActorUserId);
            Assert.Equal("synthetic-role", loadedAuth.ActorRole);
            Assert.True(loadedAuth.ActorRoleVerified);
            Assert.Equal("private://grant", loadedAuth.EvidenceReference);
            Assert.Equal("private://revocation", loadedAuth.RevocationEvidenceReference);
            Assert.Equal(now.AddHours(3), loadedAuth.RevokedAt);
            Assert.Equal(2, loadedAuth.Version);
            Assert.Equal(new[] { "recorded", "revoked" }, loadedAuth.Revisions.OrderBy(x => x.Version).Select(x => x.Action));
            var revocation = loadedAuth.Revisions.Single(x => x.Version == 2);
            Assert.Equal(actor, revocation.ActorUserId);
            Assert.Equal("synthetic-role", revocation.ActorRole);
            Assert.True(revocation.ActorRoleVerified);
            Assert.Equal("private://revocation", revocation.EvidenceReference);
            Assert.Equal("withdrawn", revocation.Reason);
            var loadedMinute = await db.Minutes.AsNoTracking().Include(x => x.Versions).ThenInclude(x => x.Fields).SingleAsync(x => x.Id == minute.Id, ct);
            Assert.Equal(2, loadedMinute.CurrentVersion);
            var loadedConfirmed = loadedMinute.Versions.Single(x => x.Number == 2);
            Assert.Equal(MinuteVersionStates.Confirmed, loadedConfirmed.State);
            var confirmedField = Assert.Single(loadedConfirmed.Fields);
            Assert.Equal(MinuteFieldStates.Confirmed, confirmedField.State);
            Assert.Equal(content.Id, confirmedField.SourceContentId);
            Assert.Equal("graph", confirmedField.SourceOrigin);
            Assert.Equal("value", confirmedField.Value);
            Assert.Equal(actor, confirmedField.AuthoredByUserId);
            Assert.Equal(actor, confirmedField.ConfirmedByUserId);
            var loadedContract = await db.PreContracts.AsNoTracking().Include(x => x.Versions).ThenInclude(x => x.UsedFields).Include(x => x.Versions).ThenInclude(x => x.Gaps).AsSplitQuery().SingleAsync(x => x.Id == contract.Id, ct);
            Assert.Equal(operation.Id, loadedContract.ExternalOperationId);
            Assert.Equal(confirmed.Id, loadedContract.MinuteVersionId);
            var version = Assert.Single(loadedContract.Versions);
            Assert.Equal(generated.Id, version.Id);
            Assert.Equal(templateId, version.TemplateId);
            Assert.Equal(1, version.TemplateVersionNumber);
            Assert.Equal("private://generated", version.GeneratedContentReference);
            Assert.Equal(actor, version.GeneratedByUserId);
            Assert.Equal(confirmedField.Id, Assert.Single(version.UsedFields).MinuteFieldId);
            Assert.Equal("missing", Assert.Single(version.Gaps).FieldKey);

            await RejectAsync(transaction, db, $"UPDATE justina.meeting_occurrences SET source = {"other"} WHERE id = {occurrence.Id}", null, ct);
            await RejectAsync(transaction, db, $"DELETE FROM justina.content_use_authorization_revisions WHERE authorization_id = {authorization.Id}", null, ct);
            await RejectAsync(transaction, db, $"UPDATE justina.minute_fields SET value = {"changed"} WHERE id = {confirmedField.Id}", null, ct);
            await RejectAsync(transaction, db, $"UPDATE justina.pre_contract_versions SET generated_content_reference = {"changed"} WHERE id = {version.Id}", null, ct);
            await RejectAsync(transaction, db, $"UPDATE justina.content_use_authorizations SET source_id = {Guid.NewGuid()} WHERE id = {authorization.Id}", "fk_content_use_authorizations_meeting_contents_source_meeting", ct);
            await RejectAsync(transaction, db, $"UPDATE justina.pre_contracts SET external_operation_id = {Guid.NewGuid()} WHERE id = {contract.Id}", "fk_pre_contracts_external_operations_business_scope", ct);
            await RejectAsync(transaction, db, $"INSERT INTO justina.pre_contracts (id, attendance_id, minute_version_id, minute_version_number, minute_version_state, external_operation_id, operation_type, operation_resource_type, operation_resource_id, operation_resource_version, state, created_at, updated_at, revision) SELECT {Guid.NewGuid()}, attendance_id, minute_version_id, minute_version_number, minute_version_state, {Guid.NewGuid()}, operation_type, operation_resource_type, operation_resource_id, operation_resource_version, state, created_at, updated_at, revision FROM justina.pre_contracts WHERE id = {contract.Id}", "ux_pre_contracts_attendance_minute_version", ct, allowAlternateUnique: true);
            await transaction.RollbackAsync(ct);
        }
        finally
        {
            await LeadFlowTestSupport.DeletePartnerAsync(factory, partnerId, ct);
            await factory.DeleteUserAsync(user.Id, ct);
        }
    }

    private static async Task RejectAsync(IDbContextTransaction tx, JustinaDbContext db, FormattableString sql, string? constraint, CancellationToken ct, bool allowAlternateUnique = false)
    {
        await tx.CreateSavepointAsync("invalid", ct);
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(sql, ct));
        if (constraint is null)
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        else
            Assert.True(error.ConstraintName == constraint || (allowAlternateUnique && error.ConstraintName == "ux_pre_contracts_attendance_version_number"), $"Unexpected constraint: {error.ConstraintName}");
        await tx.RollbackToSavepointAsync("invalid", ct);
    }
}
