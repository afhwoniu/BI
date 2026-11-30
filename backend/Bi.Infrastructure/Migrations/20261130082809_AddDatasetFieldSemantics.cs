using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bi.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDatasetFieldSemantics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 去重保护：唯一索引创建前清理历史重复 (dataset_id, field_name)，保留最小 id
            migrationBuilder.Sql("""
                DELETE FROM bi_dataset_field a
                USING bi_dataset_field b
                WHERE a.dataset_id = b.dataset_id
                  AND lower(a.field_name) = lower(b.field_name)
                  AND a.id > b.id;
                """);
            migrationBuilder.DropIndex(
                name: "IX_bi_dataset_field_dataset_id",
                table: "bi_dataset_field");

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "bi_dataset_field",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_filterable",
                table: "bi_dataset_field",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "value_format",
                table: "bi_dataset_field",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_bi_dataset_field_dataset_id_field_name",
                table: "bi_dataset_field",
                columns: new[] { "dataset_id", "field_name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_bi_dataset_field_dataset_id_field_name",
                table: "bi_dataset_field");

            migrationBuilder.DropColumn(
                name: "description",
                table: "bi_dataset_field");

            migrationBuilder.DropColumn(
                name: "is_filterable",
                table: "bi_dataset_field");

            migrationBuilder.DropColumn(
                name: "value_format",
                table: "bi_dataset_field");

            migrationBuilder.CreateIndex(
                name: "IX_bi_dataset_field_dataset_id",
                table: "bi_dataset_field",
                column: "dataset_id");
        }
    }
}
