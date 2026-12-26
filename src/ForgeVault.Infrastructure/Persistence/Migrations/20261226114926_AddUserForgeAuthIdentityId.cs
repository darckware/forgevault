using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ForgeVault.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserForgeAuthIdentityId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "forgeauth_identity_id",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "uq_users_forgeauth_identity_id",
                table: "users",
                column: "forgeauth_identity_id",
                unique: true,
                filter: "forgeauth_identity_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_users_forgeauth_identity_id",
                table: "users");

            migrationBuilder.DropColumn(
                name: "forgeauth_identity_id",
                table: "users");
        }
    }
}
