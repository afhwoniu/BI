using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Bi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddParamCenter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "param_codes",
                table: "sys_menu",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_public_options",
                table: "bi_dataset",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "sql_params",
                table: "bi_dataset",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bi_param_def",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "custom"),
                    control_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "daterange"),
                    is_required = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    is_multi = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    default_source = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    default_value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    options_config = table.Column<string>(type: "jsonb", nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    is_preset = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    remark = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_bi_param_def", x => x.id);
                },
                comment: "参数定义表（参数中心）");

            migrationBuilder.CreateIndex(
                name: "IX_bi_param_def_code",
                table: "bi_param_def",
                column: "code",
                unique: true);

            // 预置三个参数（幂等：已存在则跳过）。初始都不设默认值——上线那一刻现有内容的表现不变，
            // 要不要"默认本月"由管理员在参数中心里定。预置参数不可删、编码不可改，名称/默认值等可改。
            migrationBuilder.Sql(@"
INSERT INTO bi_param_def (code, name, role, control_type, is_required, is_multi, default_source, default_value, options_config, sort_order, is_enabled, is_preset, remark, created_at, updated_at)
SELECT 'time', '统计期间', 'time', 'daterange', false, false, NULL, NULL, NULL, 10, true, true, '预置：统计期间（日期范围，前端带今日/本月/上月/今年等快捷项）', now(), now()
WHERE NOT EXISTS (SELECT 1 FROM bi_param_def WHERE code = 'time');

INSERT INTO bi_param_def (code, name, role, control_type, is_required, is_multi, default_source, default_value, options_config, sort_order, is_enabled, is_preset, remark, created_at, updated_at)
SELECT 'org', '院区', 'org', 'select', false, false, NULL, NULL, '{""source"":""orgTree""}', 20, true, true, '预置：院区（组织机构树，单选；业务取值对应机构名称列）', now(), now()
WHERE NOT EXISTS (SELECT 1 FROM bi_param_def WHERE code = 'org');

INSERT INTO bi_param_def (code, name, role, control_type, is_required, is_multi, default_source, default_value, options_config, sort_order, is_enabled, is_preset, remark, created_at, updated_at)
SELECT 'dept', '科室', 'dept', 'select', false, true, NULL, NULL, '{""source"":""orgTree"",""parentParam"":""org""}', 30, true, true, '预置：科室（组织机构树，多选，随院区联动）', now(), now()
WHERE NOT EXISTS (SELECT 1 FROM bi_param_def WHERE code = 'dept');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bi_param_def");

            migrationBuilder.DropColumn(
                name: "param_codes",
                table: "sys_menu");

            migrationBuilder.DropColumn(
                name: "is_public_options",
                table: "bi_dataset");

            migrationBuilder.DropColumn(
                name: "sql_params",
                table: "bi_dataset");
        }
    }
}
