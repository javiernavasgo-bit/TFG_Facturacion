using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddImportResultFailures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportResult_InvoiceStatus",
                table: "ImportResult");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportResult_Status",
                table: "ImportResult");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportBatch_Counts_NonNegative",
                table: "ImportBatch");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportBatch_Format",
                table: "ImportBatch");

            migrationBuilder.AddColumn<int>(
                name: "FailedCount",
                table: "ImportBatch",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportResult_InvoiceStatus",
                table: "ImportResult",
                sql: "(\"Status\" = 2 AND \"InvoiceId\" IS NOT NULL AND \"DuplicateOfFingerprintId\" IS NULL) OR (\"Status\" = 4 AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NOT NULL) OR (\"Status\" IN (0, 1, 3, 5) AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportResult_Status",
                table: "ImportResult",
                sql: "\"Status\" BETWEEN 0 AND 5");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportBatch_Counts_NonNegative",
                table: "ImportBatch",
                sql: "\"DetectedCount\" >= 0 AND \"ProcessedCount\" >= 0 AND \"DraftCreatedCount\" >= 0 AND \"RejectedCount\" >= 0 AND \"DuplicateCount\" >= 0 AND \"FailedCount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportBatch_Format",
                table: "ImportBatch",
                sql: "\"FileFormat\" IN ('CSV', 'XLSX', 'OTHER')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportResult_InvoiceStatus",
                table: "ImportResult");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportResult_Status",
                table: "ImportResult");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportBatch_Counts_NonNegative",
                table: "ImportBatch");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ImportBatch_Format",
                table: "ImportBatch");

            migrationBuilder.DropColumn(
                name: "FailedCount",
                table: "ImportBatch");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportResult_InvoiceStatus",
                table: "ImportResult",
                sql: "(\"Status\" = 2 AND \"InvoiceId\" IS NOT NULL AND \"DuplicateOfFingerprintId\" IS NULL) OR (\"Status\" = 4 AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NOT NULL) OR (\"Status\" IN (0, 1, 3) AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportResult_Status",
                table: "ImportResult",
                sql: "\"Status\" BETWEEN 0 AND 4");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportBatch_Counts_NonNegative",
                table: "ImportBatch",
                sql: "\"DetectedCount\" >= 0 AND \"ProcessedCount\" >= 0 AND \"DraftCreatedCount\" >= 0 AND \"RejectedCount\" >= 0 AND \"DuplicateCount\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ImportBatch_Format",
                table: "ImportBatch",
                sql: "\"FileFormat\" IN ('CSV', 'XLSX')");
        }
    }
}
