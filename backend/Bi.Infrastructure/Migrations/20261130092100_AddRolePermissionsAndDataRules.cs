using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRolePermissionsAndDataRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "permissions",
                table: "sys_role",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "data_values",
                table: "sys_org",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "permission_fields",
                table: "bi_datasource",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "permission_fields",
                table: "bi_dataset",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bi_data_rule",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    role_id = table.Column<long>(type: "bigint", nullable: false),
                    scope_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    scope_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    allowed_values = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bi_data_rule", x => x.id);
                    table.ForeignKey(
                        name: "FK_bi_data_rule_sys_role_role_id",
                        column: x => x.role_id,
                        principalTable: "sys_role",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                },
                comment: "数据范围规则表");

            migrationBuilder.CreateIndex(
                name: "IX_bi_data_rule_role_id",
                table: "bi_data_rule",
                column: "role_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bi_data_rule");

            migrationBuilder.DropColumn(
                name: "permissions",
                table: "sys_role");

            migrationBuilder.DropColumn(
                name: "data_values",
                table: "sys_org");

            migrationBuilder.DropColumn(
                name: "permission_fields",
                table: "bi_datasource");

            migrationBuilder.DropColumn(
                name: "permission_fields",
                table: "bi_dataset");
        }
    }
}
