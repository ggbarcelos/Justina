using Justina.Api.Infrastructure.Identity;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Justina.Api.IntegrationTests.Features.Access;

[Collection(AuthApiTestCollection.Name)]
public sealed class BootstrapAdminTests
{
    [Fact]
    public async Task Concurrent_runs_and_repeat_create_only_one_initial_administrator()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new AuthApiFactory();
        Assert.SkipWhen(!factory.HasDatabase,
            "Set JUSTINA_TEST_POSTGRES to an isolated disposable PostgreSQL database to run bootstrap administrator tests.");
        await factory.MigrateAsync(cancellationToken);
        var email = $"bootstrap-{Guid.NewGuid():N}@example.test";
        var configuration = CreateConfiguration(email);

        await Task.WhenAll(
            RunJobAsync(factory, configuration, reissue: false, cancellationToken),
            RunJobAsync(factory, configuration, reissue: false, cancellationToken));
        await RunJobAsync(factory, configuration, reissue: false, cancellationToken);

        await using var initialScope = factory.Services.CreateAsyncScope();
        var initialDbContext = initialScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var initialMarker = await initialDbContext.BootstrapStates.SingleAsync(cancellationToken);
        var initialUser = await initialDbContext.Users.SingleAsync(item => item.AdminUserId == initialMarker.AdminUserId, cancellationToken);
        Assert.Equal(email.ToUpperInvariant(), initialUser.NormalizedEmail);
        Assert.False(initialUser.EmailConfirmed);
        Assert.Null(initialUser.PasswordHash);
        Assert.Equal(1, await initialDbContext.AdminUsers.CountAsync(item => item.Id == initialMarker.AdminUserId, cancellationToken));
        Assert.Single(await initialDbContext.AccountInvitations.Where(item => item.UserId == initialUser.Id).ToListAsync(cancellationToken));
        Assert.Single(await initialDbContext.IdentityMessageDeliveries.Where(item => item.UserId == initialUser.Id).ToListAsync(cancellationToken));

        var role = await initialDbContext.Roles.SingleAsync(item => item.NormalizedName == "ADMINISTRATOR", cancellationToken);
        var superRole = await initialDbContext.Roles.SingleAsync(item => item.NormalizedName == "SUPERADMIN", cancellationToken);
        var assignments = await initialDbContext.UserRoles.Where(item => item.UserId == initialUser.Id).ToListAsync(cancellationToken);
        Assert.Equal(2, assignments.Count);
        Assert.Contains(assignments, item => item.RoleId == role.Id);
        Assert.Contains(assignments, item => item.RoleId == superRole.Id);

        var firstInvitationId = (await initialDbContext.AccountInvitations.SingleAsync(item => item.UserId == initialUser.Id, cancellationToken)).Id;
        var firstDeliveryId = (await initialDbContext.IdentityMessageDeliveries.SingleAsync(item => item.UserId == initialUser.Id, cancellationToken)).Id;
        var firstDelivery = await initialDbContext.IdentityMessageDeliveries.SingleAsync(item => item.Id == firstDeliveryId, cancellationToken);
        Assert.NotNull(firstDelivery.ProtectedEnvelope);
        Assert.Null((await initialDbContext.AccountInvitations.SingleAsync(item => item.Id == firstInvitationId, cancellationToken)).RevokedAt);
        await initialScope.DisposeAsync();

        await RunJobAsync(factory, configuration, reissue: true, cancellationToken);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
            var marker = await dbContext.BootstrapStates.SingleAsync(cancellationToken);
            var user = await dbContext.Users.SingleAsync(item => item.AdminUserId == marker.AdminUserId, cancellationToken);
            var invitations = await dbContext.AccountInvitations.Where(item => item.UserId == user.Id)
                .OrderBy(item => item.Revision).ToListAsync(cancellationToken);
            var deliveries = await dbContext.IdentityMessageDeliveries.Where(item => item.UserId == user.Id)
                .OrderBy(item => item.CreatedAt).ToListAsync(cancellationToken);
            Assert.Equal(2, invitations.Count);
            Assert.NotNull(invitations[0].RevokedAt);
            Assert.Null(invitations[1].RevokedAt);
            Assert.Equal(2, deliveries.Count);
            Assert.NotNull(deliveries[0].CancelledAt);
            Assert.NotNull(deliveries[1].ProtectedEnvelope);
            Assert.Single(await dbContext.Users.Where(item => item.NormalizedEmail == email.ToUpperInvariant()).ToListAsync(cancellationToken));
            Assert.Equal(1, await dbContext.BootstrapStates.CountAsync(cancellationToken));
        }

        var otherEmail = $"not-bootstrap-{Guid.NewGuid():N}@example.test";
        var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(
            () => RunJobAsync(factory, CreateConfiguration(otherEmail), reissue: true, cancellationToken));
        Assert.Contains("different configured email", mismatch.Message, StringComparison.Ordinal);

        // Recreate the legacy state: the bootstrap marker and administrator already exist.
        await using var legacyScope = factory.Services.CreateAsyncScope();
        var legacyDb = legacyScope.ServiceProvider.GetRequiredService<JustinaDbContext>();
        var migrator = legacyDb.GetService<IMigrator>();
        await legacyDb.Database.ExecuteSqlAsync($"""
            DELETE FROM "__EFMigrationsHistory"
            WHERE "MigrationId" = {"20261209110000_BootstrapSuperadmin"}
            """, cancellationToken);
        await legacyDb.UserRoles.Where(item => item.UserId == initialUser.Id && item.RoleId == superRole.Id)
            .ExecuteDeleteAsync(cancellationToken);
        await migrator.MigrateAsync(cancellationToken: cancellationToken);
        Assert.True(await legacyDb.UserRoles.AnyAsync(item => item.UserId == initialUser.Id &&
            item.RoleId == superRole.Id, cancellationToken));
    }

    private static IConfiguration CreateConfiguration(string email) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BootstrapAdmin:Email"] = email,
            ["TrustedProxy:DashboardOrigin"] = "https://dashboard.justina.test"
        })
        .Build();

    private static async Task RunJobAsync(
        JustinaWebApplicationFactory factory,
        IConfiguration configuration,
        bool reissue,
        CancellationToken cancellationToken)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var serviceProvider = scope.ServiceProvider;
        var job = new BootstrapAdminJob(
            serviceProvider.GetRequiredService<JustinaDbContext>(),
            serviceProvider.GetRequiredService<UserManager<AppIdentityUser>>(),
            serviceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
            serviceProvider.GetRequiredService<IdentityMessageEnvelopeProtector>(),
            serviceProvider.GetRequiredService<IOptions<IdentitySecurityOptions>>());
        await job.ExecuteAsync(configuration, reissue, cancellationToken);
    }
}
