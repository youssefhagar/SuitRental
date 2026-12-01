using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>Maps the booking composition into persistence snapshot rows without changing its source.</summary>
public static class BookingSnapshotFactory
{
    public static BookingOutfitSnapshot CreateOutfitSnapshot(BookingComposition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        var finalPrice = BookingCompositionPricing.Calculate(composition);
        var replacements = composition.Replacements.ToDictionary(r => r.OriginalComponentId);
        var removed = composition.RemovedOptionalComponentIds.ToHashSet();
        var snapshot = new BookingOutfitSnapshot
        {
            OutfitIdSnapshot = composition.OutfitId,
            OutfitNameSnapshot = composition.OutfitName,
            PricingModeSnapshot = composition.PricingMode,
            OriginalConfiguredPrice = Money.Round(composition.OriginalConfiguredPrice),
            FinalPrice = finalPrice,
            Units = composition.Units
        };
        foreach (var component in composition.OriginalComponents)
        {
            var original = component.OriginalProduct;
            var row = new BookingOutfitComponentSnapshot
            {
                ComponentIdSnapshot = component.ComponentId,
                OriginalProductIdSnapshot = original.ProductId,
                OriginalProductNameSnapshot = original.Name,
                OriginalProductCodeSnapshot = original.Code,
                OriginalProductCategorySnapshot = original.Category,
                OriginalProductKindSnapshot = original.Kind,
                OriginalProductSizeSnapshot = original.Size,
                OriginalProductColorSnapshot = original.Color,
                OriginalRentalPriceSnapshot = Money.Round(original.RentalPrice),
                IsRequiredSnapshot = component.IsRequired,
                Status = removed.Contains(component.ComponentId)
                    ? BookingComponentSnapshotStatus.Removed
                    : replacements.ContainsKey(component.ComponentId)
                        ? BookingComponentSnapshotStatus.Replaced
                        : BookingComponentSnapshotStatus.Included
            };
            if (replacements.TryGetValue(component.ComponentId, out var replacement))
            {
                var product = replacement.Product;
                row.ReplacementProductIdSnapshot = product.ProductId;
                row.ReplacementProductNameSnapshot = product.Name;
                row.ReplacementProductCodeSnapshot = product.Code;
                row.ReplacementProductCategorySnapshot = product.Category;
                row.ReplacementProductKindSnapshot = product.Kind;
                row.ReplacementProductSizeSnapshot = product.Size;
                row.ReplacementProductColorSnapshot = product.Color;
                row.ReplacementRentalPriceSnapshot = Money.Round(product.RentalPrice);
            }
            snapshot.Components.Add(row);
        }
        return snapshot;
    }

    /// <summary>Copies independently selected item identity into its booking row.</summary>
    public static void ApplyProductSnapshot(BookingItem item, BookingProductSnapshot product, bool isAdditionalProduct)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(product);
        item.ProductId = product.ProductId;
        item.ProductNameSnapshot = product.Name;
        item.ProductCodeSnapshot = product.Code;
        item.ProductCategorySnapshot = product.Category;
        item.ProductKindSnapshot = product.Kind;
        item.ProductSizeSnapshot = product.Size;
        item.ProductColorSnapshot = product.Color;
        item.RentalPriceSnapshot = Money.Round(product.RentalPrice);
        item.IsAdditionalProductSnapshot = isAdditionalProduct;
    }
}
