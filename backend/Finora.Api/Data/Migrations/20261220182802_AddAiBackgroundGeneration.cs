using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Api.Data.Migrations
{
    // AI 분석을 뒤에서 만들기 (결정 D39): 진행 상태 칸(Status, RequestedAt, ErrorCode, ErrorMessage)을 더하고,
    // 아직 한 번도 성공하지 못한 행(만드는 중·실패)도 있을 수 있게 결과 칸(ResultJson, Model, CreatedAt)을 null 허용으로 바꾼다.
    // 기존 행은 모두 성공한 분석이므로 Status = Completed, RequestedAt = CreatedAt으로 채운다
    /// <inheritdoc />
    public partial class AddAiBackgroundGeneration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "ResultJson",
                table: "AiMonthlyReports",
                type: "jsonb",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "jsonb");

            migrationBuilder.AlterColumn<string>(
                name: "Model",
                table: "AiMonthlyReports",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "AiMonthlyReports",
                type: "timestamp with time zone",
                nullable: true,
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone");

            migrationBuilder.AddColumn<string>(
                name: "ErrorCode",
                table: "AiMonthlyReports",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ErrorMessage",
                table: "AiMonthlyReports",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RequestedAt",
                table: "AiMonthlyReports",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<string>(
                name: "Status",
                table: "AiMonthlyReports",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Completed");

            // 기존 행: 요청 시각을 만든 시각으로 (새 칸의 기본값 0001-01-01 대신)
            migrationBuilder.Sql("""UPDATE "AiMonthlyReports" SET "RequestedAt" = "CreatedAt" WHERE "CreatedAt" IS NOT NULL""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 되돌릴 때: 결과가 없는 행(만드는 중·실패)은 예전 구조(결과 칸 필수)에 넣을 수 없어서 지운다
            migrationBuilder.Sql("""DELETE FROM "AiMonthlyReports" WHERE "ResultJson" IS NULL""");

            migrationBuilder.DropColumn(
                name: "ErrorCode",
                table: "AiMonthlyReports");

            migrationBuilder.DropColumn(
                name: "ErrorMessage",
                table: "AiMonthlyReports");

            migrationBuilder.DropColumn(
                name: "RequestedAt",
                table: "AiMonthlyReports");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "AiMonthlyReports");

            migrationBuilder.AlterColumn<string>(
                name: "ResultJson",
                table: "AiMonthlyReports",
                type: "jsonb",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "jsonb",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Model",
                table: "AiMonthlyReports",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(64)",
                oldMaxLength: 64,
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTime>(
                name: "CreatedAt",
                table: "AiMonthlyReports",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified),
                oldClrType: typeof(DateTime),
                oldType: "timestamp with time zone",
                oldNullable: true);
        }
    }
}
