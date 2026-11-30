using Justina.Api.Features.OpenRouter;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Justina.Api.Infrastructure.Identity;
using Justina.Api.Features.Access;
using Justina.Api.Features.Documents;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Features.Leads;
using Justina.Api.Features.Notifications;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.PreContracts;
using Justina.Api.Features.Scheduling;

namespace Justina.Api.Infrastructure.Persistence;

public sealed class JustinaDbContext(DbContextOptions<JustinaDbContext> options)
    : IdentityDbContext<AppIdentityUser, IdentityRole<Guid>, Guid>(options)
{
    public const string SchemaName = "justina";

    public DbSet<AttendanceEvent> AttendanceEvents => Set<AttendanceEvent>();
    public DbSet<ExternalOperation> ExternalOperations => Set<ExternalOperation>();
    public DbSet<InternalAccountInvitation> AccountInvitations => Set<InternalAccountInvitation>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<BootstrapState> BootstrapStates => Set<BootstrapState>();
    public DbSet<IdentityMessageDelivery> IdentityMessageDeliveries => Set<IdentityMessageDelivery>();
    public DbSet<IdentityRateLimitBucket> IdentityRateLimitBuckets => Set<IdentityRateLimitBucket>();
    public DbSet<PartnerAccessCode> PartnerAccessCodes => Set<PartnerAccessCode>();
    public DbSet<PartnerEntity> Partners => Set<PartnerEntity>();
    public DbSet<PartnerScopeGrantEntity> PartnerScopeGrants => Set<PartnerScopeGrantEntity>();
    public DbSet<PartnerContactEntity> PartnerContacts => Set<PartnerContactEntity>();
    public DbSet<PartnerContactStateRevisionEntity> PartnerContactStateRevisions => Set<PartnerContactStateRevisionEntity>();
    public DbSet<AdminUserEntity> AdminUsers => Set<AdminUserEntity>();
    public DbSet<AccessLevelDefinitionEntity> AccessLevelDefinitions => Set<AccessLevelDefinitionEntity>();
    public DbSet<AccessLevelVersionEntity> AccessLevelVersions => Set<AccessLevelVersionEntity>();
    public DbSet<AccessLevelVersionGrantEntity> AccessLevelVersionGrants => Set<AccessLevelVersionGrantEntity>();
    public DbSet<AccessLevelVersionMenuEntity> AccessLevelVersionMenus => Set<AccessLevelVersionMenuEntity>();
    public DbSet<ContactAccessAssignmentEntity> ContactAccessAssignments => Set<ContactAccessAssignmentEntity>();
    public DbSet<ContactAccessRevisionEntity> ContactAccessRevisions => Set<ContactAccessRevisionEntity>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();
    public DbSet<ContactAccessRevisionGrantEntity> ContactAccessRevisionGrants => Set<ContactAccessRevisionGrantEntity>();
    public DbSet<ContactAccessRevisionMenuEntity> ContactAccessRevisionMenus => Set<ContactAccessRevisionMenuEntity>();
    public DbSet<TemplateDefinitionEntity> TemplateDefinitions => Set<TemplateDefinitionEntity>();
    public DbSet<TemplateVersionEntity> TemplateVersions => Set<TemplateVersionEntity>();
    public DbSet<LeadEntity> Leads => Set<LeadEntity>();
    public DbSet<AttendanceEntity> Attendances => Set<AttendanceEntity>();
    public DbSet<MeetingRequestOptionEntity> MeetingRequestOptions => Set<MeetingRequestOptionEntity>();
    public DbSet<MeetingEmailDeliveryEntity> MeetingEmailDeliveries => Set<MeetingEmailDeliveryEntity>();
    public DbSet<AssignmentPolicyEntity> AssignmentPolicies => Set<AssignmentPolicyEntity>();
    public DbSet<AssignmentEventEntity> AssignmentEvents => Set<AssignmentEventEntity>();
    public DbSet<AttendanceChecklist> AttendanceChecklists => Set<AttendanceChecklist>();
    public DbSet<ChecklistTemplate> ChecklistTemplates => Set<ChecklistTemplate>();
    public DbSet<DocumentEntity> Documents => Set<DocumentEntity>();
    public DbSet<ContractExtractionEntity> ContractExtractions => Set<ContractExtractionEntity>();
    public DbSet<ContractReviewRevision> ContractReviewRevisions => Set<ContractReviewRevision>();
    public DbSet<DocumentObjectCleanupEntity> DocumentObjectCleanupIntents => Set<DocumentObjectCleanupEntity>();
    public DbSet<MeetingEntity> Meetings => Set<MeetingEntity>();
    public DbSet<MeetingRevisionEntity> MeetingRevisions => Set<MeetingRevisionEntity>();
    public DbSet<ParticipantEntity> MeetingParticipants => Set<ParticipantEntity>();
    public DbSet<OrganizerSchedule> OrganizerSchedules => Set<OrganizerSchedule>();
    public DbSet<MeetingReservationEntity> MeetingReservations => Set<MeetingReservationEntity>();
    public DbSet<SchedulingOperationEntity> SchedulingOperations => Set<SchedulingOperationEntity>();
    public DbSet<MeetingOccurrence> MeetingOccurrences => Set<MeetingOccurrence>();
    public DbSet<MeetingContent> MeetingContents => Set<MeetingContent>();
    public DbSet<ContentUseAuthorization> ContentUseAuthorizations => Set<ContentUseAuthorization>();
    public DbSet<ContentUseAuthorizationRevision> ContentUseAuthorizationRevisions => Set<ContentUseAuthorizationRevision>();
    public DbSet<Minute> Minutes => Set<Minute>();
    public DbSet<MinuteVersion> MinuteVersions => Set<MinuteVersion>();
    public DbSet<MinuteField> MinuteFields => Set<MinuteField>();
    public DbSet<MinuteConfirmationReceipt> MinuteConfirmationReceipts => Set<MinuteConfirmationReceipt>();
    public DbSet<PreContract> PreContracts => Set<PreContract>();
    public DbSet<PreContractResumeReceipt> PreContractResumeReceipts => Set<PreContractResumeReceipt>();
    public DbSet<PreContractVersion> PreContractVersions => Set<PreContractVersion>();
    public DbSet<PreContractUsedField> PreContractUsedFields => Set<PreContractUsedField>();
    public DbSet<PreContractGap> PreContractGaps => Set<PreContractGap>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(SchemaName);
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<AiPrompt>().ToTable("ai_prompts").HasKey(x => x.Activity);
        modelBuilder.Entity<AiBudget>().ToTable("ai_budget").HasKey(x => x.Id);
        modelBuilder.Entity<AiBudget>().Property(x => x.Id).ValueGeneratedNever();
        modelBuilder.Entity<AiUsage>().ToTable("ai_usage").HasIndex(x => x.At);
        IdentityConfiguration.ConfigureModel(modelBuilder, SchemaName);
        modelBuilder.ApplyConfiguration(new AttendanceEventConfiguration());
        modelBuilder.ApplyConfiguration(new ExternalOperationConfiguration());
        modelBuilder.ApplyConfiguration(new LeadEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AttendanceEntityConfiguration());
        modelBuilder.ApplyConfiguration(new MeetingRequestOptionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new MeetingEmailDeliveryEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AssignmentPolicyEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AssignmentEventEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DocumentEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ContractExtractionConfiguration());
        modelBuilder.ApplyConfiguration(new ContractReviewRevisionConfiguration());
        modelBuilder.ApplyConfiguration(new DocumentObjectCleanupEntityConfiguration());
        modelBuilder.ApplyConfiguration(new MeetingEntityConfiguration());
        modelBuilder.ApplyConfiguration(new MeetingRevisionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ParticipantEntityConfiguration());
        modelBuilder.ApplyConfiguration(new OrganizerScheduleConfiguration());
        modelBuilder.ApplyConfiguration(new MeetingReservationConfiguration());
        modelBuilder.ApplyConfiguration(new SchedulingOperationConfiguration());
        modelBuilder.ApplyConfiguration(new MeetingOccurrenceConfiguration());
        modelBuilder.ApplyConfiguration(new MeetingContentConfiguration());
        modelBuilder.ApplyConfiguration(new ContentUseAuthorizationConfiguration());
        modelBuilder.ApplyConfiguration(new ContentUseAuthorizationRevisionConfiguration());
        modelBuilder.ApplyConfiguration(new MinuteConfiguration());
        modelBuilder.ApplyConfiguration(new MinuteVersionConfiguration());
        modelBuilder.ApplyConfiguration(new MinuteFieldConfiguration());
        modelBuilder.ApplyConfiguration(new MinuteConfirmationReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new PreContractConfiguration());
        modelBuilder.ApplyConfiguration(new PreContractResumeReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new PreContractVersionConfiguration());
        modelBuilder.ApplyConfiguration(new PreContractUsedFieldConfiguration());
        modelBuilder.ApplyConfiguration(new PreContractGapConfiguration());
        AccessPersistenceConfiguration.ConfigureModel(modelBuilder, SchemaName);
        NotificationConfiguration.ConfigureModel(modelBuilder, SchemaName);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardAppendOnlyHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardAppendOnlyHistory();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void GuardAppendOnlyHistory()
    {
        ChangeTracker.DetectChanges();
        if (ChangeTracker.Entries<AttendanceEvent>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Attendance history is append-only.");
        }

        if (ChangeTracker.Entries<AssignmentEventEntity>()
            .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Assignment history is append-only.");
        }

        if (ChangeTracker.Entries<PartnerContactStateRevisionEntity>()
            .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<ContactAccessRevisionEntity>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Contact access history is append-only.");
        }

        if (ChangeTracker.Entries<TemplateVersionEntity>()
            .Any(entry => entry.State == EntityState.Deleted
                || (entry.State == EntityState.Modified
                    && entry.Property(item => item.State).OriginalValue == TemplateVersionStates.Approved)))
        {
            throw new InvalidOperationException("Approved template versions are immutable and template history is append-only.");
        }

        if (ChangeTracker.Entries<MeetingRevisionEntity>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<ParticipantEntity>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Meeting revision history and its participant snapshots are append-only.");
        }

        if (ChangeTracker.Entries<MeetingOccurrence>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<MeetingContent>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<ContentUseAuthorizationRevision>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<MinuteVersion>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<MinuteField>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<PreContractVersion>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<PreContractUsedField>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            || ChangeTracker.Entries<PreContractGap>()
                .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Meeting content, authorization revisions, minutes and generated artifact history are append-only.");
        }
    }
}

public sealed class JustinaDbContextDesignTimeFactory : IDesignTimeDbContextFactory<JustinaDbContext>
{
    public JustinaDbContext CreateDbContext(string[] args)
    {
        // EF needs the provider to build the model; migrations do not open this connection.
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Justina")
            ?? "Host=localhost;Database=justina;Username=justina;Password=design-time-only";
        var options = new DbContextOptionsBuilder<JustinaDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new JustinaDbContext(options);
    }
}
