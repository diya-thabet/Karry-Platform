using System.Text.RegularExpressions;
using Karry.SharedKernel.Results;

namespace Karry.Modules.Sales.Domain;

/// <summary>Product input rules (US-P3-SAL-02 AC1).</summary>
public static partial class ProductRules
{
    public const int CodeMaxLength = 20;
    public const int NameMaxLength = 200;

    public static readonly Error CodeInvalid = Error.Validation(
        "sales.product_code_invalid", "A code is 1 to 20 capital letters, digits, dashes, dots or slashes, starting with a letter or digit.");

    public static readonly Error NameInvalid = Error.Validation("sales.product_name_invalid", $"The name is 1 to {NameMaxLength} characters.");

    public static readonly Error MaterialRequired = Error.Validation("sales.product_material_required", "A product is a material fraction: give its material.");

    public static readonly Error SaleUnitInvalid = Error.Validation("sales.product_sale_unit_invalid", "The sale unit is t or m3-loose.");

    /// <summary>Codes like "G-8/16" or "SAB-0.4": fractions are written with slashes and dots.</summary>
    public static Result<string> Code(string? code)
    {
        var value = code?.Trim().ToUpperInvariant();
        return value is not null && CodePattern().IsMatch(value) ? value : CodeInvalid;
    }

    public static Result<ProductDetails> Details(string? name, Guid? materialId, string? saleUnit)
    {
        var tidyName = name?.Trim();
        if (tidyName is not { Length: > 0 and <= NameMaxLength })
        {
            return NameInvalid;
        }

        if (materialId is not { } material || material == Guid.Empty)
        {
            return MaterialRequired;
        }

        var unit = CustomerRules.Basis(saleUnit ?? "t");
        return unit.IsSuccess ? new ProductDetails(tidyName, material, unit.Value) : SaleUnitInvalid;
    }

    [GeneratedRegex("^[A-Z0-9][A-Z0-9./-]{0,19}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
