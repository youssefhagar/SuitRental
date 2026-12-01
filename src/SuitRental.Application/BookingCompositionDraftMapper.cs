using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>Creates immutable-at-the-boundary booking compositions from persisted history.</summary>
public static class BookingCompositionDraftMapper
{
    /// <summary>Copies editor compositions onto a draft while retaining legacy null semantics.</summary>
    public static BookingDraft ApplyCompositionState(BookingDraft draft,
        IEnumerable<BookingComposition> compositions, bool compositionAware)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return new BookingDraft
        {
            Id = draft.Id,
            CustomerId = draft.CustomerId,
            NewCustomer = draft.NewCustomer,
            PickupDate = draft.PickupDate,
            ReturnDate = draft.ReturnDate,
            Lines = draft.Lines.ToList(),
            OutfitCompositions = compositionAware ? CopyForDraft(compositions) : null,
            Discount = draft.Discount,
            ExtraCharges = draft.ExtraCharges,
            ExtraChargesNote = draft.ExtraChargesNote,
            Notes = draft.Notes,
            Deposit = draft.Deposit,
            DepositMethod = draft.DepositMethod
        };
    }

    /// <summary>
    /// Rehydrates the exact composition saved with a booking. It intentionally reads snapshot fields,
    /// not the current outfit template or current product descriptions/prices.
    /// </summary>
    public static List<BookingComposition> FromSavedBooking(Booking booking)
    {
        ArgumentNullException.ThrowIfNull(booking);
        if (booking.OutfitSnapshots.Count == 0) return [];

        var result = new List<BookingComposition>();
        foreach (var outfit in booking.OutfitSnapshots)
        {
            if (outfit.OutfitIdSnapshot is not int outfitId || outfitId <= 0 ||
                string.IsNullOrWhiteSpace(outfit.OutfitNameSnapshot) || outfit.Components.Count == 0)
                throw IncompleteHistory();

            var components = new List<BookingOutfitComponent>();
            var replacements = new List<BookingComponentReplacement>();
            var removed = new List<int>();
            foreach (var component in outfit.Components)
            {
                if (component.ComponentIdSnapshot is not int componentId || componentId <= 0 ||
                    component.OriginalProductIdSnapshot is not int originalId || originalId <= 0)
                    throw IncompleteHistory();

                var original = new BookingProductSnapshot(originalId, component.OriginalProductCodeSnapshot,
                    component.OriginalProductNameSnapshot, component.OriginalRentalPriceSnapshot,
                    component.OriginalProductCategorySnapshot, component.OriginalProductKindSnapshot,
                    component.OriginalProductSizeSnapshot, component.OriginalProductColorSnapshot);
                EnsureProductIdentity(original);
                components.Add(new BookingOutfitComponent(componentId, original, component.IsRequiredSnapshot));

                if (component.Status == BookingComponentSnapshotStatus.Removed)
                {
                    if (component.BookingItemId is not null || component.IsRequiredSnapshot) throw IncompleteHistory();
                    removed.Add(componentId);
                    continue;
                }

                if (component.BookingItemId is not int itemId ||
                    booking.Items.SingleOrDefault(i => i.Id == itemId) is not { } item ||
                    item.OutfitIdSnapshot != outfitId || item.IsAdditionalProductSnapshot)
                    throw IncompleteHistory();

                if (component.Status == BookingComponentSnapshotStatus.Replaced)
                {
                    if (component.ReplacementProductIdSnapshot is not int replacementId || replacementId <= 0 ||
                        component.ReplacementRentalPriceSnapshot is not decimal replacementPrice ||
                        component.ReplacementProductKindSnapshot is not ProductKind replacementKind || item.ProductId != replacementId)
                        throw IncompleteHistory();
                    var replacement = new BookingProductSnapshot(replacementId, component.ReplacementProductCodeSnapshot,
                        component.ReplacementProductNameSnapshot, replacementPrice,
                        component.ReplacementProductCategorySnapshot, replacementKind,
                        component.ReplacementProductSizeSnapshot, component.ReplacementProductColorSnapshot);
                    EnsureProductIdentity(replacement);
                    replacements.Add(new BookingComponentReplacement(componentId, replacement));
                    EnsureItemMatches(item, replacement);
                }
                else if (component.Status == BookingComponentSnapshotStatus.Included)
                {
                    if (item.ProductId != originalId) throw IncompleteHistory();
                    EnsureItemMatches(item, original);
                }
                else
                {
                    throw IncompleteHistory();
                }
            }

            var additions = booking.Items
                .Where(i => i.OutfitIdSnapshot == outfitId && i.IsAdditionalProductSnapshot)
                .Select(i => new BookingAdditionalProduct(ProductFromItem(i)))
                .ToList();
            var expectedItemCount = outfit.Components.Count(c => c.Status != BookingComponentSnapshotStatus.Removed) + additions.Count;
            if (booking.Items.Count(i => i.OutfitIdSnapshot == outfitId) != expectedItemCount)
                throw IncompleteHistory();

            var composition = new BookingComposition
            {
                OutfitId = outfitId,
                OutfitName = outfit.OutfitNameSnapshot,
                PricingMode = outfit.PricingModeSnapshot,
                OriginalConfiguredPrice = outfit.OriginalConfiguredPrice,
                Units = outfit.Units,
                OriginalComponents = components,
                Replacements = replacements,
                RemovedOptionalComponentIds = removed,
                AdditionalProducts = additions
            };
            if (BookingCompositionPricing.Calculate(composition) != outfit.FinalPrice)
                throw IncompleteHistory();
            result.Add(composition);
        }

        if (result.Select(x => x.OutfitId).Distinct().Count() != result.Count)
            throw IncompleteHistory();
        return result;
    }

    /// <summary>Validates and copies editor compositions without mutating their source state.</summary>
    public static List<BookingComposition> CopyForDraft(IEnumerable<BookingComposition> compositions)
    {
        ArgumentNullException.ThrowIfNull(compositions);
        return compositions.Select(composition =>
        {
            _ = BookingCompositionPricing.Calculate(composition);
            return new BookingComposition
            {
                OutfitId = composition.OutfitId,
                OutfitName = composition.OutfitName,
                PricingMode = composition.PricingMode,
                OriginalConfiguredPrice = composition.OriginalConfiguredPrice,
                Units = composition.Units,
                OriginalComponents = composition.OriginalComponents.ToList(),
                Replacements = composition.Replacements.ToList(),
                RemovedOptionalComponentIds = composition.RemovedOptionalComponentIds.ToList(),
                AdditionalProducts = composition.AdditionalProducts.ToList()
            };
        }).ToList();
    }

    private static BookingProductSnapshot ProductFromItem(BookingItem item)
    {
        if (item.ProductId <= 0 || item.ProductNameSnapshot.Length == 0 ||
            item.RentalPriceSnapshot < 0 || item.Price != Money.Round(item.RentalPriceSnapshot))
            throw IncompleteHistory();
        var product = new BookingProductSnapshot(item.ProductId, item.ProductCodeSnapshot, item.ProductNameSnapshot,
            item.RentalPriceSnapshot, item.ProductCategorySnapshot, item.ProductKindSnapshot,
            item.ProductSizeSnapshot, item.ProductColorSnapshot);
        EnsureProductIdentity(product);
        return product;
    }

    private static void EnsureProductIdentity(BookingProductSnapshot product)
    {
        if (string.IsNullOrWhiteSpace(product.Name) || string.IsNullOrWhiteSpace(product.Code) ||
            string.IsNullOrWhiteSpace(product.Category) || product.RentalPrice < 0)
            throw IncompleteHistory();
    }

    private static void EnsureItemMatches(BookingItem item, BookingProductSnapshot product)
    {
        if (item.ProductId != product.ProductId || item.ProductNameSnapshot != product.Name ||
            item.ProductCodeSnapshot != product.Code || item.ProductCategorySnapshot != product.Category ||
            item.ProductKindSnapshot != product.Kind || item.ProductSizeSnapshot != product.Size ||
            item.ProductColorSnapshot != product.Color || item.RentalPriceSnapshot != Money.Round(product.RentalPrice) ||
            item.Price != Money.Round(product.RentalPrice))
            throw IncompleteHistory();
    }

    private static RuleException IncompleteHistory() =>
        new("Saved outfit history is incomplete and cannot be safely resubmitted.");
}
