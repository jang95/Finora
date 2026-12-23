using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Finora.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStockDividendIncome : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TransactionId",
                table: "StockTrades",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_StockTrades_TransactionId",
                table: "StockTrades",
                column: "TransactionId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_StockTrades_Transactions_TransactionId",
                table: "StockTrades",
                column: "TransactionId",
                principalTable: "Transactions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // [직접 쓴 SQL] 이미 가입한 사용자에게 "배당" 수입 대분류를 넣는다 (결정 D31).
            // AddSavings의 "이자" 넣기와 같은 방식이다 (그쪽 설명 참고): 이미 있으면 건너뛰고, 수입 대분류 맨 뒤에 붙인다
            migrationBuilder.Sql("""
                INSERT INTO "Categories" ("UserId", "ParentId", "Name", "Type", "SortOrder", "CreatedAt", "UpdatedAt")
                SELECT u."Id", NULL, '배당', 'Income',
                       COALESCE((SELECT MAX(c."SortOrder") + 1 FROM "Categories" c
                                 WHERE c."UserId" = u."Id" AND c."Type" = 'Income' AND c."ParentId" IS NULL), 0),
                       now(), now()
                FROM "AspNetUsers" u
                WHERE NOT EXISTS (SELECT 1 FROM "Categories" c
                                  WHERE c."UserId" = u."Id" AND c."Type" = 'Income'
                                    AND c."ParentId" IS NULL AND c."Name" = '배당');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 넣은 "배당" 카테고리는 되돌릴 때 지우지 않는다. 그사이 거래에 쓰였을 수 있어서다 (AddSavings와 같음)

            migrationBuilder.DropForeignKey(
                name: "FK_StockTrades_Transactions_TransactionId",
                table: "StockTrades");

            migrationBuilder.DropIndex(
                name: "IX_StockTrades_TransactionId",
                table: "StockTrades");

            migrationBuilder.DropColumn(
                name: "TransactionId",
                table: "StockTrades");
        }
    }
}
