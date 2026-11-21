using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TFG.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoiceImportPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ImportBatch",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    InitiatedByMembershipId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FileName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    FileFormat = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    DetectedCount = table.Column<int>(type: "integer", nullable: false),
                    ProcessedCount = table.Column<int>(type: "integer", nullable: false),
                    DraftCreatedCount = table.Column<int>(type: "integer", nullable: false),
                    RejectedCount = table.Column<int>(type: "integer", nullable: false),
                    DuplicateCount = table.Column<int>(type: "integer", nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ErrorMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportBatch", x => x.Id);
                    table.UniqueConstraint("AK_ImportBatch_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.CheckConstraint("CK_ImportBatch_Counts_NonNegative", "\"DetectedCount\" >= 0 AND \"ProcessedCount\" >= 0 AND \"DraftCreatedCount\" >= 0 AND \"RejectedCount\" >= 0 AND \"DuplicateCount\" >= 0");
                    table.CheckConstraint("CK_ImportBatch_Format", "\"FileFormat\" IN ('CSV', 'XLSX')");
                    table.CheckConstraint("CK_ImportBatch_Status", "\"Status\" BETWEEN 0 AND 5");
                    table.ForeignKey(
                        name: "FK_ImportBatch_OrganizationMembership_InitiatedByMembershipId_~",
                        columns: x => new { x.InitiatedByMembershipId, x.OrganizationId },
                        principalTable: "OrganizationMembership",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportBatch_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportedInvoiceFingerprint",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    CanonicalizationVersion = table.Column<short>(type: "smallint", nullable: false),
                    Sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    OriginalImportResultId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportedInvoiceFingerprint", x => x.Id);
                    table.UniqueConstraint("AK_ImportedInvoiceFingerprint_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.CheckConstraint("CK_ImportedInvoiceFingerprint_Sha256", "\"Sha256\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("CK_ImportedInvoiceFingerprint_Version", "\"CanonicalizationVersion\" > 0");
                    table.ForeignKey(
                        name: "FK_ImportedInvoiceFingerprint_Invoice_InvoiceId_OrganizationId",
                        columns: x => new { x.InvoiceId, x.OrganizationId },
                        principalTable: "Invoice",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportedInvoiceFingerprint_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportResult",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                    DuplicateOfFingerprintId = table.Column<Guid>(type: "uuid", nullable: true),
                    OperationId = table.Column<string>(type: "text", nullable: false),
                    SourceRowsJson = table.Column<string>(type: "jsonb", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ErrorMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportResult", x => x.Id);
                    table.UniqueConstraint("AK_ImportResult_Id_OrganizationId", x => new { x.Id, x.OrganizationId });
                    table.CheckConstraint("CK_ImportResult_InvoiceStatus", "(\"Status\" = 2 AND \"InvoiceId\" IS NOT NULL AND \"DuplicateOfFingerprintId\" IS NULL) OR (\"Status\" = 4 AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NOT NULL) OR (\"Status\" IN (0, 1, 3) AND \"InvoiceId\" IS NULL AND \"DuplicateOfFingerprintId\" IS NULL)");
                    table.CheckConstraint("CK_ImportResult_Status", "\"Status\" BETWEEN 0 AND 4");
                    table.ForeignKey(
                        name: "FK_ImportResult_ImportBatch_ImportBatchId_OrganizationId",
                        columns: x => new { x.ImportBatchId, x.OrganizationId },
                        principalTable: "ImportBatch",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportResult_ImportedInvoiceFingerprint_DuplicateOfFingerpr~",
                        columns: x => new { x.DuplicateOfFingerprintId, x.OrganizationId },
                        principalTable: "ImportedInvoiceFingerprint",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportResult_Invoice_InvoiceId_OrganizationId",
                        columns: x => new { x.InvoiceId, x.OrganizationId },
                        principalTable: "Invoice",
                        principalColumns: new[] { "Id", "OrganizationId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportResult_Organization_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organization",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ImportBatch_InitiatedByMembershipId_OrganizationId",
                table: "ImportBatch",
                columns: new[] { "InitiatedByMembershipId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportBatch_Organization_ReceivedAt",
                table: "ImportBatch",
                columns: new[] { "OrganizationId", "ReceivedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_ImportedInvoiceFingerprint_InvoiceId_OrganizationId",
                table: "ImportedInvoiceFingerprint",
                columns: new[] { "InvoiceId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportedInvoiceFingerprint_OriginalImportResultId_Organizat~",
                table: "ImportedInvoiceFingerprint",
                columns: new[] { "OriginalImportResultId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "UX_ImportedInvoiceFingerprint_Organization_OriginalResult",
                table: "ImportedInvoiceFingerprint",
                columns: new[] { "OrganizationId", "OriginalImportResultId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ImportedInvoiceFingerprint_Organization_Version_Hash",
                table: "ImportedInvoiceFingerprint",
                columns: new[] { "OrganizationId", "CanonicalizationVersion", "Sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ImportResult_DuplicateOfFingerprintId_OrganizationId",
                table: "ImportResult",
                columns: new[] { "DuplicateOfFingerprintId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportResult_ImportBatchId_OrganizationId",
                table: "ImportResult",
                columns: new[] { "ImportBatchId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportResult_InvoiceId_OrganizationId",
                table: "ImportResult",
                columns: new[] { "InvoiceId", "OrganizationId" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportResult_Organization_Batch_Status",
                table: "ImportResult",
                columns: new[] { "OrganizationId", "ImportBatchId", "Status" });

            migrationBuilder.CreateIndex(
                name: "UX_ImportResult_Organization_Batch_Operation",
                table: "ImportResult",
                columns: new[] { "OrganizationId", "ImportBatchId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ImportResult_Organization_Invoice",
                table: "ImportResult",
                columns: new[] { "OrganizationId", "InvoiceId" },
                unique: true,
                filter: "\"InvoiceId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_ImportedInvoiceFingerprint_ImportResult_OriginalImportResul~",
                table: "ImportedInvoiceFingerprint",
                columns: new[] { "OriginalImportResultId", "OrganizationId" },
                principalTable: "ImportResult",
                principalColumns: new[] { "Id", "OrganizationId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(
                """
                ALTER TABLE public."ImportBatch" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportBatch" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportResult" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportResult" FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportedInvoiceFingerprint" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportedInvoiceFingerprint" FORCE ROW LEVEL SECURITY;

                CREATE POLICY "P_ImportBatch_Owner" ON public."ImportBatch" FOR ALL TO tfg_owner
                    USING (true) WITH CHECK (true);
                CREATE POLICY "P_ImportBatch_Runtime" ON public."ImportBatch" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                CREATE POLICY "P_ImportResult_Owner" ON public."ImportResult" FOR ALL TO tfg_owner
                    USING (true) WITH CHECK (true);
                CREATE POLICY "P_ImportResult_Runtime" ON public."ImportResult" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);
                CREATE POLICY "P_ImportedInvoiceFingerprint_Owner" ON public."ImportedInvoiceFingerprint" FOR ALL TO tfg_owner
                    USING (true) WITH CHECK (true);
                CREATE POLICY "P_ImportedInvoiceFingerprint_Runtime" ON public."ImportedInvoiceFingerprint" FOR ALL TO tfg_runtime
                    USING ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid)
                    WITH CHECK ("OrganizationId" = NULLIF(current_setting('app.organization_id', true), '')::uuid);

                REVOKE ALL PRIVILEGES ON TABLE public."ImportBatch", public."ImportResult", public."ImportedInvoiceFingerprint" FROM PUBLIC;
                GRANT SELECT, INSERT, UPDATE ON TABLE public."ImportBatch", public."ImportResult" TO tfg_runtime;
                GRANT SELECT, INSERT ON TABLE public."ImportedInvoiceFingerprint" TO tfg_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                REVOKE ALL PRIVILEGES ON TABLE public."ImportBatch", public."ImportResult", public."ImportedInvoiceFingerprint" FROM tfg_runtime, PUBLIC;
                DROP POLICY "P_ImportBatch_Runtime" ON public."ImportBatch";
                DROP POLICY "P_ImportBatch_Owner" ON public."ImportBatch";
                DROP POLICY "P_ImportResult_Runtime" ON public."ImportResult";
                DROP POLICY "P_ImportResult_Owner" ON public."ImportResult";
                DROP POLICY "P_ImportedInvoiceFingerprint_Runtime" ON public."ImportedInvoiceFingerprint";
                DROP POLICY "P_ImportedInvoiceFingerprint_Owner" ON public."ImportedInvoiceFingerprint";
                ALTER TABLE public."ImportBatch" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportBatch" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportResult" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportResult" DISABLE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportedInvoiceFingerprint" NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE public."ImportedInvoiceFingerprint" DISABLE ROW LEVEL SECURITY;
                """);
            migrationBuilder.DropForeignKey(
                name: "FK_ImportedInvoiceFingerprint_ImportResult_OriginalImportResul~",
                table: "ImportedInvoiceFingerprint");

            migrationBuilder.DropTable(
                name: "ImportResult");

            migrationBuilder.DropTable(
                name: "ImportBatch");

            migrationBuilder.DropTable(
                name: "ImportedInvoiceFingerprint");
        }
    }
}
