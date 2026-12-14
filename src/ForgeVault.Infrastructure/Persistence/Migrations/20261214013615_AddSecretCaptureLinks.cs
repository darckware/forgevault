using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ForgeVault.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSecretCaptureLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "secret_capture_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    environment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    secret_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    secret_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    provider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    allow_rotate = table.Column<bool>(type: "boolean", nullable: false),
                    created_by_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_actor_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_secret_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_secret_capture_links", x => x.id);
                    table.ForeignKey(
                        name: "fk_secret_capture_links_environments_environment_id",
                        column: x => x.environment_id,
                        principalTable: "environments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_secret_capture_links_created_by_identity_id",
                table: "secret_capture_links",
                column: "created_by_identity_id");

            migrationBuilder.CreateIndex(
                name: "ix_secret_capture_links_environment_id",
                table: "secret_capture_links",
                column: "environment_id");

            migrationBuilder.CreateIndex(
                name: "ix_secret_capture_links_expires_at",
                table: "secret_capture_links",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_secret_capture_links_token_hash",
                table: "secret_capture_links",
                column: "token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "secret_capture_links");
        }
    }
}
