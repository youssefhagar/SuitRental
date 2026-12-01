using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>A product's identity and rental price captured when booking composition is built.</summary>
public sealed record BookingProductSnapshot(
    int ProductId, string Code, string Name, decimal RentalPrice,
    string Category = "", ProductKind Kind = ProductKind.Rental, string Size = "", string Color = "");

/// <summary>A component as it was configured on the outfit when the booking was composed.</summary>
public sealed record BookingOutfitComponent(int ComponentId, BookingProductSnapshot OriginalProduct, bool IsRequired);

/// <summary>A replacement remains explicitly attached to the component it replaces.</summary>
public sealed record BookingComponentReplacement(int OriginalComponentId, BookingProductSnapshot Product);

/// <summary>A product added independently of the selected outfit.</summary>
public sealed record BookingAdditionalProduct(BookingProductSnapshot Product);

/// <summary>
/// A booking-time copy of an outfit and its customization. It deliberately contains snapshots,
/// so pricing does not depend on later edits to the outfit or its products.
/// </summary>
public sealed class BookingComposition
{
    public int OutfitId { get; set; }
    public string OutfitName { get; set; } = "";
    public OutfitPricingMode PricingMode { get; set; }
    /// <summary>Fixed bundle price, or the original component total captured at composition time.</summary>
    public decimal OriginalConfiguredPrice { get; set; }
    public int Units { get; set; } = 1;
    public IReadOnlyList<BookingOutfitComponent> OriginalComponents { get; set; } = [];
    public IReadOnlyList<BookingComponentReplacement> Replacements { get; set; } = [];
    public IReadOnlyList<int> RemovedOptionalComponentIds { get; set; } = [];
    public IReadOnlyList<BookingAdditionalProduct> AdditionalProducts { get; set; } = [];
}

/// <summary>Validates and calculates a booking composition using captured prices only.</summary>
public static class BookingCompositionPricing
{
    public static decimal Calculate(BookingComposition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        if (composition.OutfitId <= 0) throw new RuleException("الطقم المحدد غير صالح.");
        if (!Enum.IsDefined(composition.PricingMode)) throw new RuleException("طريقة تسعير الطقم غير صالحة.");
        if (string.IsNullOrWhiteSpace(composition.OutfitName)) throw new RuleException("اسم الطقم مطلوب.");
        if (composition.Units < 1) throw new RuleException("عدد الأطقم يجب أن يكون واحدًا على الأقل.");
        NonNegative(composition.OriginalConfiguredPrice, "سعر الطقم الأصلي");
        if (composition.PricingMode == OutfitPricingMode.Fixed && composition.OriginalConfiguredPrice <= 0)
            throw new RuleException("يجب أن يكون سعر الطقم الثابت أكبر من صفر.");
        if (composition.OriginalComponents.Count == 0)
            throw new RuleException("يجب أن يحتوي الطقم على قطعة واحدة على الأقل.");

        if (composition.OriginalComponents.Select(c => c.ComponentId).Distinct().Count() != composition.OriginalComponents.Count ||
            composition.OriginalComponents.Any(c => c.ComponentId <= 0))
            throw new RuleException("مكونات الطقم غير صالحة أو مكررة.");
        var components = composition.OriginalComponents.ToDictionary(c => c.ComponentId);
        foreach (var component in composition.OriginalComponents)
        {
            if (component.OriginalProduct.ProductId <= 0) throw new RuleException("قطعة أصلية غير صالحة.");
            NonNegative(component.OriginalProduct.RentalPrice, "سعر القطعة الأصلية");
        }
        if (composition.OriginalComponents.Select(c => c.OriginalProduct.ProductId).Distinct().Count() != composition.OriginalComponents.Count)
            throw new RuleException("لا يمكن تكرار القطعة الأصلية داخل الطقم.");

        var removed = composition.RemovedOptionalComponentIds.ToHashSet();
        if (removed.Count != composition.RemovedOptionalComponentIds.Count)
            throw new RuleException("لا يمكن إزالة المكون نفسه أكثر من مرة.");
        foreach (var componentId in removed)
        {
            if (!components.TryGetValue(componentId, out var component))
                throw new RuleException("المكون المراد إزالته لا يتبع هذا الطقم.");
            if (component.IsRequired) throw new RuleException("لا يمكن إزالة مكون مطلوب من الطقم.");
        }

        if (composition.Replacements.Select(r => r.OriginalComponentId).Distinct().Count() != composition.Replacements.Count)
            throw new RuleException("لا يمكن استبدال المكون نفسه أكثر من مرة.");
        var replacements = composition.Replacements.ToDictionary(r => r.OriginalComponentId);
        foreach (var replacement in composition.Replacements)
        {
            if (!components.ContainsKey(replacement.OriginalComponentId) || removed.Contains(replacement.OriginalComponentId))
                throw new RuleException("الاستبدال غير مرتبط بمكون أصلي متاح.");
            if (replacement.Product.ProductId <= 0) throw new RuleException("قطعة الاستبدال غير صالحة.");
            NonNegative(replacement.Product.RentalPrice, "سعر قطعة الاستبدال");
        }

        var selectedIds = new HashSet<int>();
        foreach (var component in composition.OriginalComponents.Where(c => !removed.Contains(c.ComponentId)))
        {
            var selectedId = replacements.TryGetValue(component.ComponentId, out var replacement)
                ? replacement.Product.ProductId : component.OriginalProduct.ProductId;
            if (!selectedIds.Add(selectedId)) throw new RuleException("لا يمكن إضافة القطعة نفسها أكثر من مرة إلى الحجز.");
        }
        foreach (var additional in composition.AdditionalProducts)
        {
            if (additional.Product.ProductId <= 0) throw new RuleException("القطعة الإضافية غير صالحة.");
            NonNegative(additional.Product.RentalPrice, "سعر القطعة الإضافية");
            if (!selectedIds.Add(additional.Product.ProductId))
                throw new RuleException("لا يمكن إضافة القطعة نفسها أكثر من مرة إلى الحجز.");
        }

        decimal total;
        if (composition.PricingMode == OutfitPricingMode.Fixed)
        {
            total = composition.OriginalConfiguredPrice;
            foreach (var (componentId, replacement) in replacements)
                total += replacement.Product.RentalPrice - components[componentId].OriginalProduct.RentalPrice;
            total -= removed.Sum(id => components[id].OriginalProduct.RentalPrice);
        }
        else
        {
            total = composition.OriginalComponents
                .Where(c => !removed.Contains(c.ComponentId))
                .Sum(c => replacements.TryGetValue(c.ComponentId, out var replacement)
                    ? replacement.Product.RentalPrice : c.OriginalProduct.RentalPrice);
        }
        total += composition.AdditionalProducts.Sum(p => p.Product.RentalPrice);
        if (total < 0) throw new RuleException("إجمالي سعر التكوين لا يمكن أن يكون سالبًا.");
        return Money.Round(total * composition.Units);
    }

    private static void NonNegative(decimal value, string field)
    {
        if (value < 0) throw new RuleException($"{field} لا يمكن أن يكون سالبًا.");
    }
}
