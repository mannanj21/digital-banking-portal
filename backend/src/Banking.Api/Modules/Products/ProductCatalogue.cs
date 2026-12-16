using System.Globalization;
using System.Text.Json;
using Banking.Api.Modules.Identity;
using Banking.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Banking.Api.Modules.Products;

internal static class ProductEndpoints
{
    public static void MapProductCatalogue(this WebApplication app)
    {
        var products = app.MapGroup("/api/v1/products").WithTags("Product catalogue");
        products.MapGet("", (int? page, int? pageSize, ProductCatalogue catalogue, CancellationToken cancellationToken) =>
            catalogue.List(page, pageSize, cancellationToken)).WithName("ListProducts");
        products.MapGet("/{id:guid}", async (Guid id, ProductCatalogue catalogue, CancellationToken cancellationToken) =>
            await catalogue.Find(id, cancellationToken) is { } product ? Results.Ok(product) : Results.NotFound())
            .WithName("GetProduct").Produces<ProductDetail>().ProducesProblem(404);
        products.MapPost("/{id:guid}/validate-form", async (Guid id, FormCheckRequest request,
            ProductCatalogue catalogue, CancellationToken cancellationToken) =>
        {
            var product = await catalogue.Find(id, cancellationToken);
            if (product is null)
            {
                return Results.NotFound();
            }
            var errors = ProductFormValidation.Validate(product.FormSchema, request.FormData);
            return errors.Count == 0 ? Results.Ok(new FormCheckResult(true)) : Results.ValidationProblem(errors);
        }).RequireAuthorization(policy => policy.RequireRole(PortalRoles.Customer))
            .WithName("ValidateProductForm").Produces<FormCheckResult>().ProducesValidationProblem().ProducesProblem(404);
    }
}

internal interface IProductDefinitions
{
    Task<ProductDetail?> Find(Guid id, CancellationToken cancellationToken);
}

internal sealed class ProductCatalogue(PortalDbContext db) : IProductDefinitions
{
    public async Task<ProductDetail[]> List(int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var size = Math.Clamp(pageSize ?? 25, 1, 100);
        var offset = (Math.Clamp(page ?? 1, 1, 1000) - 1) * size;
        var products = await db.Products.AsNoTracking().Where(product => product.IsActive)
            .OrderBy(product => product.Name).ThenBy(product => product.Id).Skip(offset).Take(size).ToArrayAsync(cancellationToken);
        var ids = products.Select(product => product.Id).ToArray();
        var documents = await db.ProductRequiredDocuments.AsNoTracking().Where(document => ids.Contains(document.ProductId))
            .OrderBy(document => document.DocumentType).ToArrayAsync(cancellationToken);
        var byProduct = documents.ToLookup(document => document.ProductId);
        return products.Select(product => Detail(product, byProduct[product.Id])).ToArray();
    }

    public async Task<ProductDetail?> Find(Guid id, CancellationToken cancellationToken)
    {
        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.IsActive, cancellationToken);
        if (product is null)
        {
            return null;
        }
        var documents = await db.ProductRequiredDocuments.AsNoTracking().Where(document => document.ProductId == id)
            .OrderBy(document => document.DocumentType).ToArrayAsync(cancellationToken);
        return Detail(product, documents);
    }

    private static ProductDetail Detail(Product product, IEnumerable<ProductDocument> documents) => new(product.Id, product.Code,
        product.Name, product.Description, ProductSchema.ReadForm(product),
        JsonSerializer.Deserialize<ProductEligibility>(product.EligibilityRulesJson, ProductSchema.Json)!,
        documents.Select(document => new RequiredProductDocument(document.DocumentType, document.IsMandatory)).ToArray());
}

internal static class ProductFormValidation
{
    public static Dictionary<string, string[]> Validate(ProductFormSchema schema, JsonElement data, bool requireComplete = true)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (data.ValueKind != JsonValueKind.Object)
        {
            errors["formData"] = ["Send the product form as an object."];
            return errors;
        }

        var known = schema.Fields.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in data.EnumerateObject())
        {
            if (!known.Contains(property.Name) || !values.TryAdd(property.Name, property.Value))
            {
                errors["formData"] = ["Send only the supported fields, once each."];
                return errors;
            }
        }

        foreach (var field in schema.Fields)
        {
            var required = requireComplete && (field.Required || field.RequiredWhen is { } dependency && Present(values.GetValueOrDefault(dependency)));
            var input = values.GetValueOrDefault(field.Name);
            if (!Present(input))
            {
                if (required)
                {
                    errors[field.Name] = [$"{field.Label} is required."];
                }
                continue;
            }

            var valid = field.Type switch
            {
                "select" => input.ValueKind == JsonValueKind.String && Choice(field, input.GetString()),
                "integer-select" => input.ValueKind == JsonValueKind.Number && input.TryGetInt32(out var integer) &&
                    Choice(field, integer.ToString(CultureInfo.InvariantCulture)),
                "amount" => input.ValueKind == JsonValueKind.Number && input.TryGetDecimal(out var amount) &&
                    amount >= field.Minimum && amount <= field.Maximum && decimal.Round(amount, 2) == amount,
                "text" => input.ValueKind == JsonValueKind.String && input.GetString() is { } text &&
                    text.Trim().Length <= field.MaxLength && !text.Any(char.IsControl),
                _ => false,
            };
            if (!valid)
            {
                errors[field.Name] = [$"Enter a valid value for {field.Label.ToLowerInvariant()}."];
            }
        }
        return errors;
    }

    private static bool Present(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => false,
        JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
        _ => true,
    };

    private static bool Choice(ProductField field, string? value) => field.Options?.Any(option => option.Value == value) == true;
}
