using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSavingTaxType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsHighIncome",
                table: "Savings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "TaxType",
                table: "Savings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                // 자동 생성된 값은 ""였다. 빈 글자는 enum으로 읽을 수 없어 기존 저금이 오류가 나므로 "General"로 바꿨다
                defaultValue: "General");

            // 기존 저금의 세율로 과세 유형을 채운다 (결정 D32). 직접 쓴 SQL은 AddSavings Migration 설명 참고.
            // 예전 화면 선택지는 15.4 / 9.5 / 0 세 가지였지만 API로 1.4(상호금융)를 넣었을 수 있어 같이 옮긴다.
            // 그 밖의 값은 General로 남고, 다음에 수정·저장할 때 15.4로 다시 계산된다
            migrationBuilder.Sql("""
                UPDATE "Savings" SET "TaxType" = 'Preferential' WHERE "TaxRate" = 9.5;
                UPDATE "Savings" SET "TaxType" = 'TaxFree' WHERE "TaxRate" = 0;
                UPDATE "Savings" SET "TaxType" = 'MutualLowRate' WHERE "TaxRate" = 1.4;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsHighIncome",
                table: "Savings");

            migrationBuilder.DropColumn(
                name: "TaxType",
                table: "Savings");
        }
    }
}
