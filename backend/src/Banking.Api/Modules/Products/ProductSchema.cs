using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Products;

internal sealed class Product
{
    public Guid Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public bool IsActive { get; set; }
    public required string FormSchemaJson { get; set; }
    public required string EligibilityRulesJson { get; set; }
}

internal sealed class ProductDocument
{
    public Guid ProductId { get; set; }
    public required string DocumentType { get; set; }
    public bool IsMandatory { get; set; }
}

internal sealed record FormOption(string Value, string Label);
internal sealed record ProductField(string Name, string Label, string Type, bool Required, FormOption[]? Options = null,
    decimal? Minimum = null, decimal? Maximum = null, int? MaxLength = null, string? RequiredWhen = null);
internal sealed record ProductFormSchema(ProductField[] Fields);
internal sealed record ProductEligibility(int MinimumAge, decimal? IncomeReviewThresholdInr = null);
internal sealed record RequiredProductDocument(string DocumentType, bool IsMandatory);
internal sealed record ProductDetail(Guid Id, string Code, string Name, string Description, ProductFormSchema FormSchema,
    ProductEligibility Eligibility, RequiredProductDocument[] RequiredDocuments);
internal sealed record FormCheckRequest(JsonElement FormData);
internal sealed record FormCheckResult(bool Valid);

internal static class ProductSchema
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Configure(ModelBuilder model)
    {
        model.Entity<Product>(entity =>
        {
            entity.ToTable("products");
            entity.Property(product => product.Code).HasMaxLength(30);
            entity.Property(product => product.Name).HasMaxLength(80);
            entity.Property(product => product.Description).HasMaxLength(400);
            entity.Property(product => product.FormSchemaJson).HasColumnType("jsonb");
            entity.Property(product => product.EligibilityRulesJson).HasColumnType("jsonb");
            entity.HasIndex(product => product.Code).IsUnique();
        });
        model.Entity<ProductDocument>(entity =>
        {
            entity.ToTable("product_required_documents").HasKey(document => new { document.ProductId, document.DocumentType });
            entity.Property(document => document.DocumentType).HasMaxLength(30);
            entity.HasOne<Product>().WithMany().HasForeignKey(document => document.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        Seed(model, "01", "SAVINGS_ACCOUNT", "Savings account", "Choose a Standard or Premium variant and add a nominee if you wish.", new(18),
            [Choices("variant", "Account variant", "Standard", "Premium"), new("nomineeName", "Nominee name", "text", false, MaxLength: 100),
                new("nomineeRelationship", "Nominee relationship", "select", false, Options("Parent", "Spouse", "Child", "Sibling", "Other"), RequiredWhen: "nomineeName")],
            ["PAN_CARD", "ADDRESS_PROOF", "PHOTO"]);
        Seed(model, "02", "FIXED_DEPOSIT", "Fixed deposit", "Specify a deposit amount and a term from the available options.", new(18),
            [Amount(10_000m, 5_000_000m), Tenure(6, 12, 24, 36, 48, 60)], ["PAN_CARD", "ADDRESS_PROOF"]);
        Seed(model, "03", "CREDIT_CARD", "Credit card", "Choose from the Classic, Gold and Platinum tiers.", new(21, 300_000m),
            [Choices("tier", "Card tier", "Classic", "Gold", "Platinum")], ["PAN_CARD", "ADDRESS_PROOF", "INCOME_PROOF"]);
        Seed(model, "04", "PERSONAL_LOAN", "Personal loan", "Specify a loan amount, term and purpose for review.", new(21, 240_000m),
            [Amount(50_000m, 1_000_000m), Tenure(12, 24, 36, 48, 60),
                Choices("purpose", "Loan purpose", "Education", "Medical", "Home improvement", "Travel", "Personal expenses", "Other")],
            ["PAN_CARD", "ADDRESS_PROOF", "INCOME_PROOF", "BANK_STATEMENT"]);
    }

    public static ProductFormSchema ReadForm(Product product) => JsonSerializer.Deserialize<ProductFormSchema>(product.FormSchemaJson, Json)!;

    private static void Seed(ModelBuilder model, string suffix, string code, string name, string description,
        ProductEligibility eligibility, ProductField[] fields, string[] documents)
    {
        var id = Guid.Parse($"e9073ed1-c981-4faa-8750-ddbf5d476e{suffix}");
        model.Entity<Product>().HasData(new Product
        {
            Id = id,
            Code = code,
            Name = name,
            Description = description,
            IsActive = true,
            FormSchemaJson = JsonSerializer.Serialize(new ProductFormSchema(fields), Json),
            EligibilityRulesJson = JsonSerializer.Serialize(eligibility, Json),
        });
        model.Entity<ProductDocument>().HasData(documents.Select(type => new ProductDocument
        {
            ProductId = id,
            DocumentType = type,
            IsMandatory = true,
        }));
    }

    private static ProductField Amount(decimal minimum, decimal maximum) =>
        new("amountInr", "Amount (INR)", "amount", true, Minimum: minimum, Maximum: maximum);

    private static ProductField Tenure(params int[] months) => new("tenureMonths", "Term", "integer-select", true,
        months.Select(month => new FormOption(month.ToString(CultureInfo.InvariantCulture), $"{month} months")).ToArray());

    private static ProductField Choices(string name, string label, params string[] options) => new(name, label, "select", true, Options(options));
    private static FormOption[] Options(params string[] values) => values.Select(value => new FormOption(value, value)).ToArray();
}
