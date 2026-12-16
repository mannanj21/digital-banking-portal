using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Banking.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CustomerProfilesAndProducts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "customer_profiles",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    FullName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DateOfBirth = table.Column<DateOnly>(type: "date", nullable: true),
                    Mobile = table.Column<string>(type: "character varying(13)", maxLength: 13, nullable: true),
                    AddressLine1 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AddressLine2 = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    State = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    PinCode = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: true),
                    PanEncrypted = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    PanLast4 = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    PanHmac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    AadhaarLast4 = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    EmploymentType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    AnnualIncomeInr = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    EmailUpdatesEnabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_profiles", x => x.UserId);
                    table.CheckConstraint("ck_customer_income_nonnegative", "\"AnnualIncomeInr\" >= 0");
                    table.ForeignKey(
                        name: "FK_customer_profiles_identity_users_UserId",
                        column: x => x.UserId,
                        principalTable: "identity_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "products",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Description = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    FormSchemaJson = table.Column<string>(type: "jsonb", nullable: false),
                    EligibilityRulesJson = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_products", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "product_required_documents",
                columns: table => new
                {
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    IsMandatory = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_required_documents", x => new { x.ProductId, x.DocumentType });
                    table.ForeignKey(
                        name: "FK_product_required_documents_products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "products",
                columns: new[] { "Id", "Code", "Description", "EligibilityRulesJson", "FormSchemaJson", "IsActive", "Name" },
                values: new object[,]
                {
                    { new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e01"), "SAVINGS_ACCOUNT", "Choose a Standard or Premium variant and add a nominee if you wish.", "{\"minimumAge\":18,\"incomeReviewThresholdInr\":null}", "{\"fields\":[{\"name\":\"variant\",\"label\":\"Account variant\",\"type\":\"select\",\"required\":true,\"options\":[{\"value\":\"Standard\",\"label\":\"Standard\"},{\"value\":\"Premium\",\"label\":\"Premium\"}],\"minimum\":null,\"maximum\":null,\"maxLength\":null,\"requiredWhen\":null},{\"name\":\"nomineeName\",\"label\":\"Nominee name\",\"type\":\"text\",\"required\":false,\"options\":null,\"minimum\":null,\"maximum\":null,\"maxLength\":100,\"requiredWhen\":null},{\"name\":\"nomineeRelationship\",\"label\":\"Nominee relationship\",\"type\":\"select\",\"required\":false,\"options\":[{\"value\":\"Parent\",\"label\":\"Parent\"},{\"value\":\"Spouse\",\"label\":\"Spouse\"},{\"value\":\"Child\",\"label\":\"Child\"},{\"value\":\"Sibling\",\"label\":\"Sibling\"},{\"value\":\"Other\",\"label\":\"Other\"}],\"minimum\":null,\"maximum\":null,\"maxLength\":null,\"requiredWhen\":\"nomineeName\"}]}", true, "Savings account" },
                    { new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e02"), "FIXED_DEPOSIT", "Specify a deposit amount and a term from the available options.", "{\"minimumAge\":18,\"incomeReviewThresholdInr\":null}", "{\"fields\":[{\"name\":\"amountInr\",\"label\":\"Amount (INR)\",\"type\":\"amount\",\"required\":true,\"options\":null,\"minimum\":10000,\"maximum\":5000000,\"maxLength\":null,\"requiredWhen\":null},{\"name\":\"tenureMonths\",\"label\":\"Term\",\"type\":\"integer-select\",\"required\":true,\"options\":[{\"value\":\"6\",\"label\":\"6 months\"},{\"value\":\"12\",\"label\":\"12 months\"},{\"value\":\"24\",\"label\":\"24 months\"},{\"value\":\"36\",\"label\":\"36 months\"},{\"value\":\"48\",\"label\":\"48 months\"},{\"value\":\"60\",\"label\":\"60 months\"}],\"minimum\":null,\"maximum\":null,\"maxLength\":null,\"requiredWhen\":null}]}", true, "Fixed deposit" },
                    { new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e03"), "CREDIT_CARD", "Choose from the Classic, Gold and Platinum tiers.", "{\"minimumAge\":21,\"incomeReviewThresholdInr\":300000}", "{\"fields\":[{\"name\":\"tier\",\"label\":\"Card tier\",\"type\":\"select\",\"required\":true,\"options\":[{\"value\":\"Classic\",\"label\":\"Classic\"},{\"value\":\"Gold\",\"label\":\"Gold\"},{\"value\":\"Platinum\",\"label\":\"Platinum\"}],\"minimum\":null,\"maximum\":null,\"maxLength\":null,\"requiredWhen\":null}]}", true, "Credit card" },
                    { new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e04"), "PERSONAL_LOAN", "Specify a loan amount, term and purpose for review.", "{\"minimumAge\":21,\"incomeReviewThresholdInr\":240000}", "{\"fields\":[{\"name\":\"amountInr\",\"label\":\"Amount (INR)\",\"type\":\"amount\",\"required\":true,\"options\":null,\"minimum\":50000,\"maximum\":1000000,\"maxLength\":null,\"requiredWhen\":null},{\"name\":\"tenureMonths\",\"label\":\"Term\",\"type\":\"integer-select\",\"required\":true,\"options\":[{\"value\":\"12\",\"label\":\"12 months\"},{\"value\":\"24\",\"label\":\"24 months\"},{\"value\":\"36\",\"label\":\"36 months\"},{\"value\":\"48\",\"label\":\"48 months\"},{\"value\":\"60\",\"label\":\"60 months\"}],\"minimum\":null,\"maximum\":null,\"maxLength\":null,\"requiredWhen\":null},{\"name\":\"purpose\",\"label\":\"Loan purpose\",\"type\":\"select\",\"required\":true,\"options\":[{\"value\":\"Education\",\"label\":\"Education\"},{\"value\":\"Medical\",\"label\":\"Medical\"},{\"value\":\"Home improvement\",\"label\":\"Home improvement\"},{\"value\":\"Travel\",\"label\":\"Travel\"},{\"value\":\"Personal expenses\",\"label\":\"Personal expenses\"},{\"value\":\"Other\",\"label\":\"Other\"}],\"minimum\":null,\"maximum\":null,\"maxLength\":null,\"requiredWhen\":null}]}", true, "Personal loan" }
                });

            migrationBuilder.InsertData(
                table: "product_required_documents",
                columns: new[] { "DocumentType", "ProductId", "IsMandatory" },
                values: new object[,]
                {
                    { "ADDRESS_PROOF", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e01"), true },
                    { "PAN_CARD", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e01"), true },
                    { "PHOTO", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e01"), true },
                    { "ADDRESS_PROOF", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e02"), true },
                    { "PAN_CARD", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e02"), true },
                    { "ADDRESS_PROOF", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e03"), true },
                    { "INCOME_PROOF", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e03"), true },
                    { "PAN_CARD", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e03"), true },
                    { "ADDRESS_PROOF", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e04"), true },
                    { "BANK_STATEMENT", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e04"), true },
                    { "INCOME_PROOF", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e04"), true },
                    { "PAN_CARD", new Guid("e9073ed1-c981-4faa-8750-ddbf5d476e04"), true }
                });

            migrationBuilder.CreateIndex(
                name: "IX_customer_profiles_PanHmac",
                table: "customer_profiles",
                column: "PanHmac",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_products_Code",
                table: "products",
                column: "Code",
                unique: true);

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT, UPDATE ON customer_profiles TO banking_runtime;
                GRANT SELECT ON products, product_required_documents TO banking_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_profiles");

            migrationBuilder.DropTable(
                name: "product_required_documents");

            migrationBuilder.DropTable(
                name: "products");
        }
    }
}
