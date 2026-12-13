using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ForgeVault.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrganizationCreatedBy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "created_by",
                table: "organizations",
                type: "uuid",
                nullable: true);

            // Backfill organization creator from ORGANIZATION_CREATE audit records and grant
            // ProjectAdmin on already-created orgs owned by Agent login users.
            migrationBuilder.Sql("""
                UPDATE organizations o
                SET created_by = a.actor_id::uuid
                FROM audit_logs a
                WHERE a.action = 'ORGANIZATION_CREATE'
                  AND a.resource_type = 'organization'
                  AND a.resource_id = o.id
                  AND o.created_by IS NULL
                  AND a.actor_id ~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$';

                INSERT INTO role_assignments (id, identity_id, role, scope_type, scope_id, created_at)
                SELECT
                    md5(o.id::text || ':' || o.created_by::text || ':ProjectAdmin')::uuid,
                    o.created_by,
                    'ProjectAdmin',
                    'Organization',
                    o.id,
                    NOW()
                FROM organizations o
                INNER JOIN users u ON u.id = o.created_by AND u.access_profile = 'Agent'
                WHERE NOT EXISTS (
                    SELECT 1
                    FROM role_assignments r
                    WHERE r.identity_id = o.created_by
                      AND r.scope_type = 'Organization'
                      AND r.scope_id = o.id
                      AND r.revoked_at IS NULL
                )
                ON CONFLICT (id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "created_by",
                table: "organizations");
        }
    }
}
