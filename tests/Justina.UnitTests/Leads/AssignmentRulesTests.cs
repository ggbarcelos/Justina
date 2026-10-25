using System.Reflection;
using Justina.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Justina.UnitTests.Leads;

/// <summary>
/// Tests-first contract for T028/T029. The Leads rule API is intentionally
/// resolved by reflection so this suite compiles before the feature exists.
/// A missing entity/rule reports the expected implementation gap; failure to
/// load the API assembly or build its EF model remains an ordinary test error.
/// </summary>
public sealed class AssignmentRulesTests
{
    private static readonly Assembly ApiAssembly = typeof(JustinaDbContext).Assembly;

    [Fact]
    public void Attendance_requires_a_partner_foreign_key_and_keeps_creator_as_a_separate_identity()
    {
        var attendance = RequireEntity("AttendanceEntity");
        var partnerId = attendance.FindProperty("PartnerId");
        var creatorId = attendance.FindProperty("CreatedByUserId");

        Assert.True(partnerId is not null, "T028 test-first expectation: AttendanceEntity must expose PartnerId.");
        Assert.True(creatorId is not null, "T028 test-first expectation: AttendanceEntity must expose CreatedByUserId.");
        var requiredPartnerId = partnerId!;
        var requiredCreatorId = creatorId!;
        Assert.False(requiredPartnerId.IsNullable, "PartnerId must be required at the persistence boundary.");
        Assert.False(requiredCreatorId.IsNullable, "CreatedByUserId must identify the actor independently of the partner.");
        Assert.NotSame(requiredPartnerId, requiredCreatorId);
        Assert.Contains(attendance.GetForeignKeys(), foreignKey =>
            foreignKey.Properties.Contains(requiredPartnerId)
            && foreignKey.PrincipalEntityType.ClrType.Name == "PartnerEntity");
        Assert.DoesNotContain(attendance.GetForeignKeys(), foreignKey =>
            foreignKey.Properties.Contains(requiredCreatorId)
            && foreignKey.PrincipalEntityType.ClrType.Name == "PartnerEntity");
    }

    [Fact]
    public void Manual_assignment_stays_pending_even_when_active_commercial_users_exist()
    {
        var eligible = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var assigned = SelectNext(mode: "manual", eligible, cursor: null);

        Assert.Null(ReadAssignedUserId(assigned));
    }

    [Fact]
    public void Rotation_selects_the_first_eligible_user_then_advances_after_the_cursor()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var eligible = new[] { first, second };

        Assert.Equal(first, ReadAssignedUserId(SelectNext("rotation", eligible, cursor: null)));
        Assert.Equal(second, ReadAssignedUserId(SelectNext("rotation", eligible, cursor: first)));
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("rotation")]
    public void Assignment_remains_pending_when_there_are_no_eligible_commercial_users(string mode)
    {
        var assigned = SelectNext(mode, Array.Empty<Guid>(), cursor: null);

        Assert.Null(ReadAssignedUserId(assigned));
    }

    [Fact]
    public void Attendance_version_is_a_concurrency_token_for_competing_assignments()
    {
        var attendance = RequireEntity("AttendanceEntity");
        var version = attendance.FindProperty("Version") ?? attendance.FindProperty("Revision");

        Assert.True(
            version is not null,
            "T028 test-first expectation: AttendanceEntity must persist a version/revision for assignment concurrency.");
        Assert.True(
            version!.IsConcurrencyToken,
            "Competing assignment writes must use the persisted attendance version as a concurrency token.");
    }

    private static IEntityType RequireEntity(string simpleName)
    {
        using var context = CreateContext();
        var entity = context.Model.GetEntityTypes().SingleOrDefault(type => type.ClrType.Name == simpleName);
        Assert.True(
            entity is not null,
            $"Expected T028 domain type {simpleName} in {ApiAssembly.GetName().Name}; null is the known tests-first baseline until T028 adds it.");
        return entity!;
    }

    private static object? SelectNext(string mode, IReadOnlyCollection<Guid> eligible, Guid? cursor)
    {
        var rulesType = ApiAssembly.GetType("Justina.Api.Features.Leads.AssignmentRules");
        Assert.True(
            rulesType is not null,
            "Expected T028/T029 public Leads rule type AssignmentRules; its absence is the known tests-first baseline.");

        var method = rulesType!.GetMethod(
            "SelectNext",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: [typeof(string), typeof(IReadOnlyCollection<Guid>), typeof(Guid?)],
            modifiers: null);
        Assert.True(
            method is not null,
            "Expected AssignmentRules.SelectNext(string mode, IReadOnlyCollection<Guid> eligibleUserIds, Guid? cursor).");

        try
        {
            return method!.Invoke(null, [mode, eligible, cursor]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static Guid? ReadAssignedUserId(object? result)
    {
        if (result is null)
        {
            return null;
        }

        if (result is Guid userId)
        {
            return userId;
        }

        var property = result.GetType().GetProperty("AssignedUserId")
            ?? result.GetType().GetProperty("CommercialUserId")
            ?? result.GetType().GetProperty("UserId");
        Assert.True(
            property is not null,
            "AssignmentRules.SelectNext must return Guid? or expose AssignedUserId/CommercialUserId/UserId.");
        return (Guid?)property!.GetValue(result);
    }

    private static JustinaDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql("Host=localhost;Database=justina_model_only;Username=justina;Password=unused")
            .Options;
        return new JustinaDbContext(options);
    }
}
