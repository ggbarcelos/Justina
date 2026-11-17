using Justina.Api.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Features.Access;

internal static class AccessPersistenceConfiguration
{
    public static void ConfigureModel(ModelBuilder modelBuilder, string schema)
    {
        ConfigurePartner(modelBuilder, schema);
        ConfigurePartnerScopeGrant(modelBuilder, schema);
        ConfigurePartnerContact(modelBuilder, schema);
        ConfigurePartnerContactStateRevision(modelBuilder, schema);
        ConfigureAdminUser(modelBuilder, schema);
        ConfigureAccessLevel(modelBuilder, schema);
        ConfigureContactAccess(modelBuilder, schema);
        ConfigureTemplates(modelBuilder, schema);

        modelBuilder.Entity<AppIdentityUser>()
            .HasOne<AdminUserEntity>()
            .WithOne()
            .HasForeignKey<AppIdentityUser>(user => user.AdminUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_identity_users_admin_user");
    }

    private static void ConfigurePartner(ModelBuilder modelBuilder, string schema)
    {
        var partner = modelBuilder.Entity<PartnerEntity>();
        partner.ToTable("partners", schema, table =>
        {
            table.HasCheckConstraint(
                "ck_partners_kind_identification",
                "(kind = 'individual' AND cpf ~ '^[0-9]{11}$' AND cnpj IS NULL) OR (kind = 'company' AND cnpj ~ '^[A-Z0-9]{12}[0-9]{2}$' AND cpf IS NULL)");
            table.HasCheckConstraint("ck_partners_state", "status IN ('active', 'inactive')");
            table.HasCheckConstraint("ck_partners_access_revision", "access_revision > 0");
        });
        partner.HasKey(item => item.Id).HasName("pk_partners");
        partner.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        partner.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(16).IsRequired();
        partner.Property(item => item.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        partner.Property(item => item.Cpf).HasColumnName("cpf").HasMaxLength(11);
        partner.Property(item => item.Cnpj).HasColumnName("cnpj").HasMaxLength(14);
        partner.Property(item => item.Street).HasColumnName("street").HasMaxLength(256).IsRequired();
        partner.Property(item => item.City).HasColumnName("city").HasMaxLength(128).IsRequired();
        partner.Property(item => item.State).HasColumnName("state").HasMaxLength(2).IsRequired();
        partner.Property(item => item.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        partner.Property(item => item.AccessRevision).HasColumnName("access_revision").IsConcurrencyToken();
        partner.Property(item => item.CreatedAt).HasColumnName("created_at");
        partner.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        partner.HasIndex(item => item.Cpf)
            .IsUnique()
            .HasFilter("cpf IS NOT NULL")
            .HasDatabaseName("ux_partners_cpf");
        partner.HasIndex(item => item.Cnpj)
            .IsUnique()
            .HasFilter("cnpj IS NOT NULL")
            .HasDatabaseName("ux_partners_cnpj");
    }

    private static void ConfigurePartnerScopeGrant(ModelBuilder modelBuilder, string schema)
    {
        var grant = modelBuilder.Entity<PartnerScopeGrantEntity>();
        grant.ToTable("partner_scope_grants", schema);
        grant.HasKey(item => new { item.PartnerId, item.ModuleKey, item.ResourceKey, item.ActionKey })
            .HasName("pk_partner_scope_grants");
        grant.Property(item => item.PartnerId).HasColumnName("partner_id");
        grant.Property(item => item.ModuleKey).HasColumnName("module_key").HasMaxLength(64).IsRequired();
        grant.Property(item => item.ResourceKey).HasColumnName("resource_key").HasMaxLength(128).IsRequired();
        grant.Property(item => item.ActionKey).HasColumnName("action_key").HasMaxLength(128).IsRequired();
        grant.HasOne<PartnerEntity>()
            .WithMany()
            .HasForeignKey(item => item.PartnerId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_partner_scope_grants_partners_partner_id");
    }

    private static void ConfigurePartnerContact(ModelBuilder modelBuilder, string schema)
    {
        var contact = modelBuilder.Entity<PartnerContactEntity>();
        contact.ToTable("partner_contacts", schema, table =>
        {
            table.HasCheckConstraint(
                "ck_partner_contacts_state_revision",
                "state IN ('pending', 'active', 'blocked') AND access_revision > 0");
        });
        contact.HasKey(item => item.Id).HasName("pk_partner_contacts");
        contact.HasAlternateKey(item => new { item.Id, item.PartnerId }).HasName("ak_partner_contacts_id_partner_id");
        contact.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        contact.Property(item => item.PartnerId).HasColumnName("partner_id");
        contact.Property(item => item.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        contact.Property(item => item.NormalizedEmail).HasColumnName("normalized_email").HasMaxLength(320).IsRequired();
        contact.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        contact.Property(item => item.AccessRevision).HasColumnName("access_revision").IsConcurrencyToken();
        contact.Property(item => item.CreatedAt).HasColumnName("created_at");
        contact.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        contact.HasIndex(item => item.NormalizedEmail)
            .IsUnique()
            .HasDatabaseName("ux_partner_contacts_normalized_email");
        contact.HasOne<PartnerEntity>()
            .WithMany()
            .HasForeignKey(item => item.PartnerId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_partner_contacts_partners_partner_id");
    }

    private static void ConfigureAdminUser(ModelBuilder modelBuilder, string schema)
    {
        var user = modelBuilder.Entity<AdminUserEntity>();
        user.ToTable("admin_users", schema, table =>
        {
            table.HasCheckConstraint(
                "ck_admin_users_audience_contact",
                "(audience = 'internal' AND partner_contact_id IS NULL) OR (audience = 'partner' AND partner_contact_id IS NOT NULL)");
            table.HasCheckConstraint(
                "ck_admin_users_state_revision",
                "state IN ('pending', 'invited', 'active', 'blocked') AND revision > 0");
        });
        user.HasKey(item => item.Id).HasName("pk_admin_users");
        user.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        user.Property(item => item.Audience).HasColumnName("audience").HasMaxLength(24).IsRequired();
        user.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        user.Property(item => item.PartnerContactId).HasColumnName("partner_contact_id");
        user.Property(item => item.DisplayName).HasColumnName("display_name").HasMaxLength(256);
        user.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken();
        user.Property(item => item.CreatedAt).HasColumnName("created_at");
        user.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        user.HasIndex(item => item.PartnerContactId)
            .IsUnique()
            .HasFilter("partner_contact_id IS NOT NULL")
            .HasDatabaseName("ux_admin_users_partner_contact");
        user.HasOne<PartnerContactEntity>()
            .WithMany()
            .HasForeignKey(item => item.PartnerContactId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_admin_users_partner_contacts_partner_contact_id");
    }

    private static void ConfigurePartnerContactStateRevision(ModelBuilder modelBuilder, string schema)
    {
        var revision = modelBuilder.Entity<PartnerContactStateRevisionEntity>();
        revision.ToTable("partner_contact_state_revisions", schema, table =>
        {
            table.HasCheckConstraint(
                "ck_partner_contact_state_revisions_transition",
                "revision > 0 AND previous_state IN ('pending', 'active', 'blocked') AND new_state IN ('pending', 'active', 'blocked') AND previous_state <> new_state");
        });
        revision.HasKey(item => new { item.ContactId, item.Revision })
            .HasName("pk_partner_contact_state_revisions");
        revision.Property(item => item.ContactId).HasColumnName("contact_id");
        revision.Property(item => item.PartnerId).HasColumnName("partner_id");
        revision.Property(item => item.Revision).HasColumnName("revision");
        revision.Property(item => item.PreviousState).HasColumnName("previous_state").HasMaxLength(24).IsRequired();
        revision.Property(item => item.NewState).HasColumnName("new_state").HasMaxLength(24).IsRequired();
        revision.Property(item => item.ChangedByUserId).HasColumnName("changed_by_user_id").IsRequired();
        revision.Property(item => item.ChangedAt).HasColumnName("changed_at");
        revision.HasIndex(item => new { item.ContactId, item.PartnerId })
            .HasDatabaseName("ix_partner_contact_state_revisions_contact_partner");
        revision.HasIndex(item => item.ChangedByUserId)
            .HasDatabaseName("ix_partner_contact_state_revisions_changed_by_user_id");
        revision.HasOne<PartnerContactEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.ContactId, item.PartnerId })
            .HasPrincipalKey(item => new { item.Id, item.PartnerId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_partner_contact_state_revisions_contact_partner");
        revision.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ChangedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_partner_contact_state_revisions_admin_users_changed_by_user_id");
    }

    private static void ConfigureAccessLevel(ModelBuilder modelBuilder, string schema)
    {
        var definition = modelBuilder.Entity<AccessLevelDefinitionEntity>();
        definition.ToTable("access_level_definitions", schema, table =>
            table.HasCheckConstraint("ck_access_level_definitions_revision", "revision > 0"));
        definition.HasKey(item => item.Id).HasName("pk_access_level_definitions");
        definition.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        definition.Property(item => item.Name).HasColumnName("name").HasMaxLength(128).IsRequired();
        definition.Property(item => item.IsActive).HasColumnName("is_active");
        definition.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken();
        definition.Property(item => item.CreatedAt).HasColumnName("created_at");
        definition.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        definition.HasIndex(item => item.Name)
            .IsUnique()
            .HasDatabaseName("ux_access_level_definitions_name");

        var version = modelBuilder.Entity<AccessLevelVersionEntity>();
        version.ToTable("access_level_versions", schema, table =>
            table.HasCheckConstraint("ck_access_level_versions_number", "version > 0"));
        version.HasKey(item => item.Id).HasName("pk_access_level_versions");
        version.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        version.Property(item => item.DefinitionId).HasColumnName("definition_id");
        version.Property(item => item.Version).HasColumnName("version");
        version.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
        version.Property(item => item.CreatedAt).HasColumnName("created_at");
        version.HasIndex(item => new { item.DefinitionId, item.Version })
            .IsUnique()
            .HasDatabaseName("ux_access_level_versions_definition_version");
        version.HasOne<AccessLevelDefinitionEntity>()
            .WithMany()
            .HasForeignKey(item => item.DefinitionId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_access_level_versions_definitions_definition_id");
        version.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_access_level_versions_admin_users_created_by_user_id");

        var versionGrant = modelBuilder.Entity<AccessLevelVersionGrantEntity>();
        versionGrant.ToTable("access_level_version_grants", schema);
        versionGrant.HasKey(item => new { item.VersionId, item.ModuleKey, item.ResourceKey, item.ActionKey })
            .HasName("pk_access_level_version_grants");
        versionGrant.Property(item => item.VersionId).HasColumnName("version_id");
        versionGrant.Property(item => item.ModuleKey).HasColumnName("module_key").HasMaxLength(64).IsRequired();
        versionGrant.Property(item => item.ResourceKey).HasColumnName("resource_key").HasMaxLength(128).IsRequired();
        versionGrant.Property(item => item.ActionKey).HasColumnName("action_key").HasMaxLength(128).IsRequired();
        versionGrant.HasOne<AccessLevelVersionEntity>()
            .WithMany()
            .HasForeignKey(item => item.VersionId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_access_level_version_grants_versions_version_id");

        var versionMenu = modelBuilder.Entity<AccessLevelVersionMenuEntity>();
        versionMenu.ToTable("access_level_version_menus", schema);
        versionMenu.HasKey(item => new { item.VersionId, item.MenuKey }).HasName("pk_access_level_version_menus");
        versionMenu.Property(item => item.VersionId).HasColumnName("version_id");
        versionMenu.Property(item => item.MenuKey).HasColumnName("menu_key").HasMaxLength(128).IsRequired();
        versionMenu.HasOne<AccessLevelVersionEntity>()
            .WithMany()
            .HasForeignKey(item => item.VersionId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_access_level_version_menus_versions_version_id");
    }

    private static void ConfigureContactAccess(ModelBuilder modelBuilder, string schema)
    {
        var assignment = modelBuilder.Entity<ContactAccessAssignmentEntity>();
        assignment.ToTable("contact_access_assignments", schema, table =>
            table.HasCheckConstraint("ck_contact_access_assignments_revision", "revision > 0"));
        assignment.HasKey(item => item.Id).HasName("pk_contact_access_assignments");
        assignment.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        assignment.Property(item => item.PartnerId).HasColumnName("partner_id");
        assignment.Property(item => item.ContactId).HasColumnName("contact_id");
        assignment.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken();
        assignment.Property(item => item.CreatedAt).HasColumnName("created_at");
        assignment.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        assignment.HasIndex(item => item.ContactId).IsUnique().HasDatabaseName("ux_contact_access_assignments_contact");
        assignment.HasOne<PartnerEntity>()
            .WithMany()
            .HasForeignKey(item => item.PartnerId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contact_access_assignments_partners_partner_id");
        assignment.HasOne<PartnerContactEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.ContactId, item.PartnerId })
            .HasPrincipalKey(item => new { item.Id, item.PartnerId })
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contact_access_assignments_partner_contacts_contact_partner");

        var revision = modelBuilder.Entity<ContactAccessRevisionEntity>();
        revision.ToTable("contact_access_revisions", schema, table =>
            table.HasCheckConstraint("ck_contact_access_revisions_revision", "revision > 0"));
        revision.HasKey(item => new { item.AssignmentId, item.Revision }).HasName("pk_contact_access_revisions");
        revision.Property(item => item.AssignmentId).HasColumnName("assignment_id");
        revision.Property(item => item.Revision).HasColumnName("revision");
        revision.Property(item => item.SelectedLevelVersionId).HasColumnName("selected_level_version_id");
        revision.Property(item => item.ChangedByUserId).HasColumnName("changed_by_user_id").IsRequired();
        revision.Property(item => item.ChangedAt).HasColumnName("changed_at");
        revision.HasOne<ContactAccessAssignmentEntity>()
            .WithMany()
            .HasForeignKey(item => item.AssignmentId)
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_contact_access_revisions_assignments_assignment_id");
        revision.HasOne<AccessLevelVersionEntity>()
            .WithMany()
            .HasForeignKey(item => item.SelectedLevelVersionId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contact_access_revisions_level_versions_selected_level_version_id");
        revision.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ChangedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contact_access_revisions_admin_users_changed_by_user_id");

        var grant = modelBuilder.Entity<ContactAccessRevisionGrantEntity>();
        grant.ToTable("contact_access_revision_grants", schema);
        grant.HasKey(item => new { item.AssignmentId, item.Revision, item.ModuleKey, item.ResourceKey, item.ActionKey })
            .HasName("pk_contact_access_revision_grants");
        grant.Property(item => item.AssignmentId).HasColumnName("assignment_id");
        grant.Property(item => item.Revision).HasColumnName("revision");
        grant.Property(item => item.ModuleKey).HasColumnName("module_key").HasMaxLength(64).IsRequired();
        grant.Property(item => item.ResourceKey).HasColumnName("resource_key").HasMaxLength(128).IsRequired();
        grant.Property(item => item.ActionKey).HasColumnName("action_key").HasMaxLength(128).IsRequired();
        grant.HasOne<ContactAccessRevisionEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.AssignmentId, item.Revision })
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_contact_access_revision_grants_revisions_assignment_revision");

        var menu = modelBuilder.Entity<ContactAccessRevisionMenuEntity>();
        menu.ToTable("contact_access_revision_menus", schema);
        menu.HasKey(item => new { item.AssignmentId, item.Revision, item.MenuKey })
            .HasName("pk_contact_access_revision_menus");
        menu.Property(item => item.AssignmentId).HasColumnName("assignment_id");
        menu.Property(item => item.Revision).HasColumnName("revision");
        menu.Property(item => item.MenuKey).HasColumnName("menu_key").HasMaxLength(128).IsRequired();
        menu.HasOne<ContactAccessRevisionEntity>()
            .WithMany()
            .HasForeignKey(item => new { item.AssignmentId, item.Revision })
            .OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_contact_access_revision_menus_revisions_assignment_revision");
    }

    private static void ConfigureTemplates(ModelBuilder modelBuilder, string schema)
    {
        var template = modelBuilder.Entity<TemplateDefinitionEntity>();
        template.ToTable("template_definitions", schema, table =>
        {
            table.HasCheckConstraint(
                "ck_template_definitions_kind_revision",
                "kind IN ('contract', 'opinion') AND revision > 0");
            table.HasCheckConstraint(
                "ck_template_definitions_times",
                "updated_at >= created_at");
            table.HasCheckConstraint(
                "ck_template_definitions_name",
                "length(btrim(name)) > 0");
        });
        template.HasKey(item => item.Id).HasName("pk_template_definitions");
        template.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        template.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(24).IsRequired();
        template.Property(item => item.Name).HasColumnName("name").HasMaxLength(128).IsRequired();
        template.Property(item => item.Description).HasColumnName("description");
        template.Property(item => item.IsActive).HasColumnName("is_active");
        template.Property(item => item.Revision).HasColumnName("revision").IsConcurrencyToken();
        template.Property(item => item.CreatedAt).HasColumnName("created_at");
        template.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        template.HasIndex(item => new { item.Kind, item.IsActive, item.Name })
            .HasDatabaseName("ix_template_definitions_kind_active_name");

        var version = modelBuilder.Entity<TemplateVersionEntity>();
        version.ToTable("template_versions", schema, table =>
        {
            table.HasCheckConstraint(
                "ck_template_versions_version_state",
                "version > 0 AND state IN ('draft', 'approved')");
            table.HasCheckConstraint(
                "ck_template_versions_service_type",
                "length(btrim(service)) > 0 AND length(btrim(type)) > 0");
            table.HasCheckConstraint(
                "ck_template_versions_source",
                "(content IS NOT NULL AND length(btrim(content)) > 0 AND artifact_reference IS NULL) OR (content IS NULL AND artifact_reference IS NOT NULL AND length(btrim(artifact_reference)) > 0)");
            table.HasCheckConstraint(
                "ck_template_versions_approval",
                "(state = 'draft' AND approved_by_user_id IS NULL AND approved_at IS NULL) OR (state = 'approved' AND approved_by_user_id IS NOT NULL AND approved_at IS NOT NULL AND approved_at >= created_at)");
        });
        version.HasKey(item => new { item.TemplateId, item.Version })
            .HasName("pk_template_versions");
        version.Property(item => item.TemplateId).HasColumnName("template_id");
        version.Property(item => item.Version).HasColumnName("version");
        version.Property(item => item.Service).HasColumnName("service").HasMaxLength(128).IsRequired();
        version.Property(item => item.Type).HasColumnName("type").HasMaxLength(128).IsRequired();
        version.Property(item => item.Content).HasColumnName("content");
        version.Property(item => item.ArtifactReference).HasColumnName("artifact_reference");
        version.Property(item => item.State).HasColumnName("state").HasMaxLength(24).IsRequired();
        version.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
        version.Property(item => item.CreatedAt).HasColumnName("created_at");
        version.Property(item => item.ApprovedByUserId).HasColumnName("approved_by_user_id");
        version.Property(item => item.ApprovedAt).HasColumnName("approved_at");
        version.HasOne<TemplateDefinitionEntity>()
            .WithMany()
            .HasForeignKey(item => item.TemplateId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_template_versions_definitions_template_id");
        version.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_template_versions_admin_users_created_by_user_id");
        version.HasOne<AdminUserEntity>()
            .WithMany()
            .HasForeignKey(item => item.ApprovedByUserId)
            .OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_template_versions_admin_users_approved_by_user_id");
        version.HasIndex(item => new { item.TemplateId, item.State })
            .HasDatabaseName("ix_template_versions_template_state");
    }
}
