using Justina.AdminCore.Administration;
using Justina.Api.Features.Access;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Justina.Api.IntegrationTests.Features.Access;

/// <summary>
/// Uses JUSTINA_TEST_POSTGRES only when it points at an isolated disposable PostgreSQL database
/// whose role can create and drop temporary child databases for migration compatibility checks.
/// </summary>
public sealed class JustinaAdministrationPersistenceTests
{
    [Fact]
    public async Task PostgreSql_contact_access_audit_migration_refuses_legacy_null_actor_rows()
    {
        const string previousMigration = "20261021225659_AccessAdministrationPersistence";
        const string auditMigration = "20261021234116_ContactAccessAudit";
        var cancellationToken = TestContext.Current.CancellationToken;
        var connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString),
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database with CREATEDB access; no migration compatibility result is verified without it.");
        await using var isolatedDatabase = await IsolatedPostgreSqlDatabase.CreateAsync(
            connectionString!, cancellationToken);

        var services = new ServiceCollection();
        services.AddDbContext<JustinaDbContext>(options => options.UseNpgsql(isolatedDatabase.ConnectionString));
        services.AddJustinaAdministration();
        AddIdentityAdapterDependencies(services);
        await using var serviceProvider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();

        await dbContext.Database.MigrateAsync(previousMigration, cancellationToken);

        var actorId = Guid.NewGuid();
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var assignmentId = Guid.NewGuid();
        var levelDefinitionId = Guid.NewGuid();
        var levelVersionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        // This test intentionally targets the pre-audit schema. Seed its historical
        // columns directly so the current EF model does not assume later columns such
        // as admin_users.display_name already exist.
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.admin_users
                (id, audience, state, partner_contact_id, revision, created_at, updated_at)
            VALUES ({actorId}, 'internal', 'active', NULL, 1, {now}, {now})
            """,
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.access_level_definitions
                (id, name, is_active, revision, created_at, updated_at)
            VALUES ({levelDefinitionId}, {"Legacy migration test " + Guid.NewGuid().ToString("N")}, TRUE, 1, {now}, {now})
            """,
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.partners
                (id, kind, name, cpf, cnpj, street, city, state, status, access_revision, created_at, updated_at)
            VALUES ({partnerId}, 'individual', 'Legacy migration test', {NewValidCpf()}, NULL,
                'Rua Teste, 100', 'São Paulo', 'SP', 'active', 1, {now}, {now})
            """,
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.partner_contacts
                (id, partner_id, name, normalized_email, state, access_revision, created_at, updated_at)
            VALUES ({contactId}, {partnerId}, 'Legacy migration test', {"legacy-" + contactId.ToString("N") + "@example.test"},
                'active', 1, {now}, {now})
            """,
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.contact_access_assignments
                (id, partner_id, contact_id, revision, created_at, updated_at)
            VALUES ({assignmentId}, {partnerId}, {contactId}, 1, {now}, {now})
            """,
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.access_level_versions
                (id, definition_id, version, created_by_user_id, created_at)
            VALUES ({levelVersionId}, {levelDefinitionId}, 1, {actorId}, {now})
            """,
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.contact_access_revisions
                (assignment_id, revision, selected_level_version_id, changed_by_user_id, changed_at)
            VALUES ({assignmentId}, 1, {levelVersionId}, NULL, {now})
            """,
            cancellationToken);
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE justina.contact_access_revisions SET changed_by_user_id = NULL WHERE assignment_id = {assignmentId} AND revision = 1",
            cancellationToken);

        var migrationFailure = await Assert.ThrowsAsync<PostgresException>(() => dbContext.Database.MigrateAsync(
            auditMigration,
            cancellationToken));
        Assert.Contains("Cannot require contact access revision actors", migrationFailure.Message, StringComparison.Ordinal);

        var retainedLegacyActor = await dbContext.Database
            .SqlQuery<Guid?>($"SELECT changed_by_user_id AS \"Value\" FROM justina.contact_access_revisions WHERE assignment_id = {assignmentId} AND revision = 1")
            .SingleAsync(cancellationToken);
        Assert.Null(retainedLegacyActor);
        var actorColumnNullability = await dbContext.Database
            .SqlQueryRaw<string>("SELECT is_nullable AS \"Value\" FROM information_schema.columns WHERE table_schema = 'justina' AND table_name = 'contact_access_revisions' AND column_name = 'changed_by_user_id'")
            .SingleAsync(cancellationToken);
        Assert.Equal("YES", actorColumnNullability);
        var stateRevisionTableCount = await dbContext.Database
            .SqlQueryRaw<long>("SELECT COUNT(*) AS \"Value\" FROM information_schema.tables WHERE table_schema = 'justina' AND table_name = 'partner_contact_state_revisions'")
            .SingleAsync(cancellationToken);
        Assert.Equal(0L, stateRevisionTableCount);
        Assert.DoesNotContain(auditMigration,
            await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken));

        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE justina.contact_access_revisions SET changed_by_user_id = {actorId} WHERE assignment_id = {assignmentId} AND revision = 1",
            cancellationToken);
        await dbContext.Database.MigrateAsync(cancellationToken);

        var repairedActor = await dbContext.Database
            .SqlQuery<Guid>($"SELECT changed_by_user_id AS \"Value\" FROM justina.contact_access_revisions WHERE assignment_id = {assignmentId} AND revision = 1")
            .SingleAsync(cancellationToken);
        Assert.Equal(actorId, repairedActor);
        var requiredActorColumnNullability = await dbContext.Database
            .SqlQueryRaw<string>("SELECT is_nullable AS \"Value\" FROM information_schema.columns WHERE table_schema = 'justina' AND table_name = 'contact_access_revisions' AND column_name = 'changed_by_user_id'")
            .SingleAsync(cancellationToken);
        Assert.Equal("NO", requiredActorColumnNullability);
        Assert.Contains(auditMigration,
            await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken));
    }

    [Fact]
    public async Task PostgreSql_round_trips_assignment_snapshots_and_rejects_a_stale_contact_revision()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var connectionString = Environment.GetEnvironmentVariable("JUSTINA_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(connectionString),
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL test database; no relational result is verified without it.");

        var services = new ServiceCollection();
        services.AddDbContext<JustinaDbContext>(options => options.UseNpgsql(connectionString));
        services.AddJustinaAdministration();
        AddIdentityAdapterDependencies(services);
        await using var serviceProvider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = serviceProvider.CreateAsyncScope();

        var serviceProviderForScope = scope.ServiceProvider;
        var dbContext = serviceProviderForScope.GetRequiredService<JustinaDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
        var accessActorProperty = dbContext.Model
            .FindEntityType(typeof(ContactAccessRevisionEntity))!
            .FindProperty(nameof(ContactAccessRevisionEntity.ChangedByUserId));
        Assert.NotNull(accessActorProperty);
        Assert.False(accessActorProperty.IsNullable);
        var accessActorColumnNullability = await dbContext.Database
            .SqlQueryRaw<string>("SELECT is_nullable AS \"Value\" FROM information_schema.columns WHERE table_schema = 'justina' AND table_name = 'contact_access_revisions' AND column_name = 'changed_by_user_id'")
            .SingleAsync(cancellationToken);
        Assert.Equal("NO", accessActorColumnNullability);
        var accessActorColumnDefault = await dbContext.Database
            .SqlQueryRaw<string?>("SELECT column_default AS \"Value\" FROM information_schema.columns WHERE table_schema = 'justina' AND table_name = 'contact_access_revisions' AND column_name = 'changed_by_user_id'")
            .SingleAsync(cancellationToken);
        Assert.Null(accessActorColumnDefault);

        var catalog = serviceProviderForScope.GetRequiredService<JustinaAdministrationCatalog>();
        var store = serviceProviderForScope.GetRequiredService<IAdministrationStore>();
        var administration = serviceProviderForScope.GetRequiredService<AdministrationService>();
        var createLead = new PermissionGrant(
            JustinaAdministrationCatalog.ModuleKeys.Leads,
            JustinaAdministrationCatalog.ResourceKeys.Lead,
            JustinaAdministrationCatalog.ActionKeys.CreateLead);
        var consultMeeting = new PermissionGrant(
            JustinaAdministrationCatalog.ModuleKeys.Meetings,
            JustinaAdministrationCatalog.ResourceKeys.Meeting,
            JustinaAdministrationCatalog.ActionKeys.ConsultMeeting);
        var generateMinutes = new PermissionGrant(
            JustinaAdministrationCatalog.ModuleKeys.Ai,
            JustinaAdministrationCatalog.ResourceKeys.AiWorkflow,
            JustinaAdministrationCatalog.ActionKeys.GenerateMinutes);
        var partnerId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        await administration.RegisterIndividualPartnerAsync(
            partnerId,
            "T020 Administration Test",
            NewValidCpf(),
            new PartnerAddress("Rua Teste, 100", "São Paulo", "SP"),
            PartnerScope.Create([createLead, consultMeeting]),
            cancellationToken);

        var initialActorId = Guid.NewGuid();
        var revisionActorId = Guid.NewGuid();
        dbContext.AdminUsers.AddRange(
            new AdminUserEntity(
                initialActorId,
                AdministrativeAudiences.Internal,
                "active",
                partnerContactId: null,
                revision: 1,
                createdAt: now,
                updatedAt: now),
            new AdminUserEntity(
                revisionActorId,
                AdministrativeAudiences.Internal,
                "active",
                partnerContactId: null,
                revision: 1,
                createdAt: now,
                updatedAt: now));
        await dbContext.SaveChangesAsync(cancellationToken);

        var initialLevel = catalog.InitialAccessLevels[0];
        var setup = new ContactAccessSetup(
            initialLevel.DefinitionId,
            version: 1,
            [new PermissionAdjustment(createLead, isGranted: true)],
            [JustinaAdministrationCatalog.MenuKeys.Meetings]);
        var contact = await administration.AddContactAsync(
            partnerId,
            contactId,
            "Marina Teste",
            $"t020-{contactId:N}@example.test",
            initialAccess: setup,
            changedByAdminUserId: initialActorId,
            cancellationToken: cancellationToken);
        var configuredContact = await administration.ConfigureContactAccessAsync(
            partnerId,
            contactId,
            contact.AccessRevision,
            expectedAssignmentRevision: 1,
            setup: setup,
            changedByAdminUserId: revisionActorId,
            cancellationToken: cancellationToken);

        var persistedContact = await store.FindContactAsync(partnerId, contactId, cancellationToken);
        var persistedAssignment = await store.FindContactAccessAsync(partnerId, contactId, cancellationToken);
        Assert.NotNull(persistedContact);
        Assert.NotNull(persistedAssignment);
        Assert.Equal(configuredContact.AccessRevision, persistedContact.AccessRevision);
        Assert.Equal(configuredContact.Id, persistedAssignment.ContactId);
        Assert.Equal(partnerId, persistedAssignment.PartnerId);
        Assert.Equal(configuredContact.AccessRevision - 1, persistedAssignment.AccessRevision);
        Assert.Contains(createLead, persistedAssignment.SnapshotGrants);
        Assert.Equal(new string[] { JustinaAdministrationCatalog.MenuKeys.Meetings }, persistedAssignment.VisibleMenus);

        var persistedRevisions = await dbContext.ContactAccessRevisions.AsNoTracking()
            .Where(item => item.AssignmentId == persistedAssignment.Id)
            .OrderBy(item => item.Revision)
            .ToArrayAsync(cancellationToken);
        Assert.Equal(new long[] { 1, 2 }, persistedRevisions.Select(item => item.Revision));
        Assert.Equal(initialActorId, persistedRevisions[0].ChangedByUserId);
        Assert.Equal(revisionActorId, persistedRevisions[1].ChangedByUserId);

        var adminUserId = await dbContext.AdminUsers.AsNoTracking()
            .Where(item => item.PartnerContactId == contactId
                && item.Audience == AdministrativeAudiences.Partner)
            .Select(item => item.Id)
            .SingleAsync(cancellationToken);

        var policy = serviceProviderForScope.GetRequiredService<JustinaPartnerAccessAuthorizationPolicy>();
        Assert.True(await policy.IsAllowedAsync(adminUserId, createLead, cancellationToken));
        Assert.False(await policy.IsAllowedAsync(adminUserId, consultMeeting, cancellationToken));
        Assert.False(await policy.IsAllowedAsync(adminUserId, generateMinutes, cancellationToken));

        var currentAssignment = persistedAssignment!;
        var revisedAssignment = currentAssignment.Revise(
            currentAssignment.AccessRevision,
            Array.Empty<PermissionAdjustment>(),
            [JustinaAdministrationCatalog.MenuKeys.Leads]);
        var staleContactUpdate = configuredContact.AssignAccess(revisedAssignment, configuredContact.AccessRevision);
        var conflict = await Assert.ThrowsAsync<AccessRevisionConflictException>(() => store.SaveContactAccessAsync(
            staleContactUpdate,
            revisedAssignment,
            expectedContactRevision: 1,
            expectedAssignmentRevision: currentAssignment.AccessRevision,
            changedByAdminUserId: revisionActorId,
            cancellationToken));

        Assert.Equal(1, conflict.ExpectedRevision);
        Assert.Equal(configuredContact.AccessRevision, conflict.ActualRevision);
        var unchangedContact = await store.FindContactAsync(partnerId, contactId, cancellationToken);
        var unchangedAssignment = await store.FindContactAccessAsync(partnerId, contactId, cancellationToken);
        Assert.Equal(configuredContact.AccessRevision, unchangedContact!.AccessRevision);
        Assert.Equal(currentAssignment.AccessRevision, unchangedAssignment!.AccessRevision);
        Assert.Equal(new string[] { JustinaAdministrationCatalog.MenuKeys.Meetings }, unchangedAssignment.VisibleMenus);

        dbContext.ChangeTracker.Clear();
        var blockActorId = Guid.NewGuid();
        var unblockActorId = Guid.NewGuid();
        dbContext.AdminUsers.AddRange(
            new AdminUserEntity(
                blockActorId,
                AdministrativeAudiences.Internal,
                "active",
                partnerContactId: null,
                revision: 1,
                createdAt: now,
                updatedAt: now),
            new AdminUserEntity(
                unblockActorId,
                AdministrativeAudiences.Internal,
                "active",
                partnerContactId: null,
                revision: 1,
                createdAt: now,
                updatedAt: now));
        await dbContext.SaveChangesAsync(cancellationToken);

        var blockedContact = await administration.BlockContactAsync(
            partnerId,
            contactId,
            configuredContact.AccessRevision,
            blockActorId,
            cancellationToken);
        var unblockedContact = await administration.UnblockContactAsync(
            partnerId,
            contactId,
            blockedContact.AccessRevision,
            unblockActorId,
            cancellationToken);
        var stateRevisions = await dbContext.PartnerContactStateRevisions.AsNoTracking()
            .Where(item => item.ContactId == contactId)
            .OrderBy(item => item.Revision)
            .ToArrayAsync(cancellationToken);

        Assert.Equal(new long[] { blockedContact.AccessRevision, unblockedContact.AccessRevision },
            stateRevisions.Select(item => item.Revision));
        Assert.Equal("active", stateRevisions[0].PreviousState);
        Assert.Equal("blocked", stateRevisions[0].NewState);
        Assert.Equal(blockActorId, stateRevisions[0].ChangedByUserId);
        Assert.Equal("blocked", stateRevisions[1].PreviousState);
        Assert.Equal("pending", stateRevisions[1].NewState);
        Assert.Equal(unblockActorId, stateRevisions[1].ChangedByUserId);

        var missingActorInsert = await Assert.ThrowsAsync<PostgresException>(() => dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO justina.contact_access_revisions
                (assignment_id, revision, selected_level_version_id, changed_by_user_id, changed_at)
            SELECT assignment_id, 999, selected_level_version_id, NULL, {DateTimeOffset.UtcNow}
            FROM justina.contact_access_revisions
            WHERE assignment_id = {persistedAssignment.Id}
            LIMIT 1
            """,
            cancellationToken));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, missingActorInsert.SqlState);

        var rollbackFailure = await Assert.ThrowsAsync<PostgresException>(() => dbContext.Database.MigrateAsync(
            "20261021225659_AccessAdministrationPersistence",
            cancellationToken));
        Assert.Contains("Cannot roll back contact access audit", rollbackFailure.Message, StringComparison.Ordinal);

        var retainedHistoryCount = await dbContext.Database
            .SqlQueryRaw<long>("SELECT COUNT(*) AS \"Value\" FROM justina.partner_contact_state_revisions")
            .SingleAsync(cancellationToken);
        Assert.Equal(2L, retainedHistoryCount);
        var retainedActorColumnNullability = await dbContext.Database
            .SqlQueryRaw<string>("SELECT is_nullable AS \"Value\" FROM information_schema.columns WHERE table_schema = 'justina' AND table_name = 'contact_access_revisions' AND column_name = 'changed_by_user_id'")
            .SingleAsync(cancellationToken);
        Assert.Equal("NO", retainedActorColumnNullability);
        Assert.Contains(
            "20261021234116_ContactAccessAudit",
            await dbContext.Database.GetAppliedMigrationsAsync(cancellationToken));
    }

    private static string NewValidCpf()
    {
        var firstNineDigits = Random.Shared.Next(100_000_000, 1_000_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var firstCheckDigit = CheckDigit(firstNineDigits, [10, 9, 8, 7, 6, 5, 4, 3, 2]);
        var firstTenDigits = $"{firstNineDigits}{firstCheckDigit}";
        var secondCheckDigit = CheckDigit(firstTenDigits, [11, 10, 9, 8, 7, 6, 5, 4, 3, 2]);
        return $"{firstTenDigits}{secondCheckDigit}";
    }

    private static int CheckDigit(string digits, IReadOnlyList<int> weights)
    {
        var remainder = digits.Select((digit, index) => (digit - '0') * weights[index]).Sum() % 11;
        return remainder < 2 ? 0 : 11 - remainder;
    }

    private static void AddIdentityAdapterDependencies(IServiceCollection services)
    {
        services.AddIdentityCore<AppIdentityUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<JustinaDbContext>();
        services.AddScoped<HostIdentityAdapter>();
    }

    private sealed class IsolatedPostgreSqlDatabase(
        string maintenanceConnectionString,
        string databaseName,
        string connectionString) : IAsyncDisposable
    {
        public string ConnectionString { get; } = connectionString;

        public static async Task<IsolatedPostgreSqlDatabase> CreateAsync(
            string maintenanceConnectionString,
            CancellationToken cancellationToken)
        {
            var databaseName = $"justina_contact_access_audit_{Guid.NewGuid():N}";
            using var commandBuilder = new NpgsqlCommandBuilder();
            var quotedDatabaseName = commandBuilder.QuoteIdentifier(databaseName);
            await using var connection = new NpgsqlConnection(maintenanceConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                $"CREATE DATABASE {quotedDatabaseName}",
                connection);
            await command.ExecuteNonQueryAsync(cancellationToken);

            var isolatedConnectionString = new NpgsqlConnectionStringBuilder(maintenanceConnectionString)
            {
                Database = databaseName
            }.ConnectionString;
            return new IsolatedPostgreSqlDatabase(
                maintenanceConnectionString,
                databaseName,
                isolatedConnectionString);
        }

        public async ValueTask DisposeAsync()
        {
            var pooledConnection = new NpgsqlConnection(ConnectionString);
            NpgsqlConnection.ClearPool(pooledConnection);
            await pooledConnection.DisposeAsync();
            using var commandBuilder = new NpgsqlCommandBuilder();
            var quotedDatabaseName = commandBuilder.QuoteIdentifier(databaseName);

            await using var connection = new NpgsqlConnection(maintenanceConnectionString);
            await connection.OpenAsync();
            await using (var terminateConnections = new NpgsqlCommand(
                "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @databaseName AND pid <> pg_backend_pid()",
                connection))
            {
                terminateConnections.Parameters.AddWithValue("databaseName", databaseName);
                await terminateConnections.ExecuteNonQueryAsync();
            }

            await using var dropDatabase = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS {quotedDatabaseName}",
                connection);
            await dropDatabase.ExecuteNonQueryAsync();
        }
    }
}
