using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Justina.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261021201023_IdentityPersistence : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "account_invitations",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                purpose = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                token_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_account_invitations", x => x.id);
                table.CheckConstraint("ck_account_invitations_digest", "token_digest ~ '^[0-9a-f]{64}$'");
                table.CheckConstraint("ck_account_invitations_revision", "revision > 0 AND version > 0");
                table.CheckConstraint("ck_account_invitations_terminal_state", "consumed_at IS NULL OR revoked_at IS NULL");
                table.CheckConstraint("ck_account_invitations_times", "expires_at > created_at AND (consumed_at IS NULL OR consumed_at >= created_at) AND (revoked_at IS NULL OR revoked_at >= created_at)");
            });

        migrationBuilder.CreateTable(
            name: "auth_sessions",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                audience = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_auth_sessions", x => x.id);
                table.CheckConstraint("ck_auth_sessions_audience", "(audience = 'internal' AND partner_id IS NULL) OR (audience = 'partner' AND partner_id IS NOT NULL)");
                table.CheckConstraint("ck_auth_sessions_times", "expires_at > created_at AND (revoked_at IS NULL OR revoked_at >= created_at)");
                table.CheckConstraint("ck_auth_sessions_version", "version > 0");
            });

        migrationBuilder.CreateTable(
            name: "bootstrap_state",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false),
                admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_bootstrap_state", x => x.id);
                table.CheckConstraint("ck_bootstrap_state_singleton", "id = 1 AND version > 0");
            });

        migrationBuilder.CreateTable(
            name: "identity_message_deliveries",
            schema: "justina",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                purpose = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                recipient_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                protected_envelope = table.Column<string>(type: "text", nullable: true),
                attempt_count = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_identity_message_deliveries", x => x.id);
                table.CheckConstraint("ck_identity_message_deliveries_attempts", "attempt_count >= 0 AND version > 0");
                table.CheckConstraint("ck_identity_message_deliveries_envelope", "(accepted_at IS NULL AND expired_at IS NULL) OR protected_envelope IS NULL");
                table.CheckConstraint("ck_identity_message_deliveries_terminal_state", "accepted_at IS NULL OR expired_at IS NULL");
                table.CheckConstraint("ck_identity_message_deliveries_times", "expires_at > created_at AND (last_attempt_at IS NULL OR last_attempt_at >= created_at) AND (accepted_at IS NULL OR accepted_at >= created_at) AND (expired_at IS NULL OR expired_at >= expires_at)");
            });

        migrationBuilder.CreateTable(
            name: "identity_roles",
            schema: "justina",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                NormalizedName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                ConcurrencyStamp = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_identity_roles", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "identity_users",
            schema: "justina",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                admin_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                UserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                NormalizedUserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                Email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                normalized_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                EmailConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                PasswordHash = table.Column<string>(type: "text", nullable: true),
                SecurityStamp = table.Column<string>(type: "text", nullable: true),
                ConcurrencyStamp = table.Column<string>(type: "text", nullable: true),
                PhoneNumber = table.Column<string>(type: "text", nullable: true),
                PhoneNumberConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                TwoFactorEnabled = table.Column<bool>(type: "boolean", nullable: false),
                LockoutEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LockoutEnabled = table.Column<bool>(type: "boolean", nullable: false),
                AccessFailedCount = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_identity_users", x => x.Id);
                table.CheckConstraint("ck_identity_users_admin_user_id", "admin_user_id <> '00000000-0000-0000-0000-000000000000'");
            });

        migrationBuilder.CreateTable(
            name: "identity_role_claims",
            schema: "justina",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                ClaimType = table.Column<string>(type: "text", nullable: true),
                ClaimValue = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_identity_role_claims", x => x.Id);
                table.ForeignKey(
                    name: "FK_identity_role_claims_identity_roles_RoleId",
                    column: x => x.RoleId,
                    principalSchema: "justina",
                    principalTable: "identity_roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "identity_user_claims",
            schema: "justina",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                ClaimType = table.Column<string>(type: "text", nullable: true),
                ClaimValue = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_identity_user_claims", x => x.Id);
                table.ForeignKey(
                    name: "FK_identity_user_claims_identity_users_UserId",
                    column: x => x.UserId,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "identity_user_logins",
            schema: "justina",
            columns: table => new
            {
                LoginProvider = table.Column<string>(type: "text", nullable: false),
                ProviderKey = table.Column<string>(type: "text", nullable: false),
                ProviderDisplayName = table.Column<string>(type: "text", nullable: true),
                UserId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_identity_user_logins", x => new { x.LoginProvider, x.ProviderKey });
                table.ForeignKey(
                    name: "FK_identity_user_logins_identity_users_UserId",
                    column: x => x.UserId,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "identity_user_roles",
            schema: "justina",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                RoleId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_identity_user_roles", x => new { x.UserId, x.RoleId });
                table.ForeignKey(
                    name: "FK_identity_user_roles_identity_roles_RoleId",
                    column: x => x.RoleId,
                    principalSchema: "justina",
                    principalTable: "identity_roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_identity_user_roles_identity_users_UserId",
                    column: x => x.UserId,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "identity_user_tokens",
            schema: "justina",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                LoginProvider = table.Column<string>(type: "text", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                Value = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_identity_user_tokens", x => new { x.UserId, x.LoginProvider, x.Name });
                table.ForeignKey(
                    name: "FK_identity_user_tokens_identity_users_UserId",
                    column: x => x.UserId,
                    principalSchema: "justina",
                    principalTable: "identity_users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ux_account_invitations_open",
            schema: "justina",
            table: "account_invitations",
            columns: new[] { "user_id", "purpose" },
            unique: true,
            filter: "consumed_at IS NULL AND revoked_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_account_invitations_revision",
            schema: "justina",
            table: "account_invitations",
            columns: new[] { "user_id", "purpose", "revision" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_auth_sessions_active_user",
            schema: "justina",
            table: "auth_sessions",
            columns: new[] { "user_id", "expires_at" },
            filter: "revoked_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_auth_sessions_expiry",
            schema: "justina",
            table: "auth_sessions",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "ix_identity_message_deliveries_pending",
            schema: "justina",
            table: "identity_message_deliveries",
            columns: new[] { "expires_at", "created_at" },
            filter: "accepted_at IS NULL AND expired_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_identity_role_claims_RoleId",
            schema: "justina",
            table: "identity_role_claims",
            column: "RoleId");

        migrationBuilder.CreateIndex(
            name: "RoleNameIndex",
            schema: "justina",
            table: "identity_roles",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_identity_user_claims_UserId",
            schema: "justina",
            table: "identity_user_claims",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_identity_user_logins_UserId",
            schema: "justina",
            table: "identity_user_logins",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_identity_user_roles_RoleId",
            schema: "justina",
            table: "identity_user_roles",
            column: "RoleId");

        migrationBuilder.CreateIndex(
            name: "UserNameIndex",
            schema: "justina",
            table: "identity_users",
            column: "NormalizedUserName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_identity_users_admin_user_id",
            schema: "justina",
            table: "identity_users",
            column: "admin_user_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_identity_users_normalized_email",
            schema: "justina",
            table: "identity_users",
            column: "normalized_email",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "account_invitations",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "auth_sessions",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "bootstrap_state",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_message_deliveries",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_role_claims",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_user_claims",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_user_logins",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_user_roles",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_user_tokens",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_roles",
            schema: "justina");

        migrationBuilder.DropTable(
            name: "identity_users",
            schema: "justina");
    }
}
