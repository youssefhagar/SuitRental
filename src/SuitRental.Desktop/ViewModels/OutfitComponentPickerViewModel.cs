using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public sealed class OutfitPickerProduct : ObservableObject
{
    private bool _isSelected;
    public OutfitPickerProduct(Product product, bool isSelected)
    {
        Product = product;
        _isSelected = isSelected;
    }
    public Product Product { get; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public string Attributes => string.Join(" · ", new[] { Product.Size, Product.Color }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public bool IsRental => Product.Kind == ProductKind.Rental;
    public string PriceAmount => Ar.Money(IsRental ? Product.RentalPrice : Product.SalePrice);
    public string PriceCaption => IsRental ? "ج.م / إيجار" : "ج.م / بيع";
}

/// <summary>Temporary product selection state. The outfit editor is updated only after confirmation.</summary>
public sealed class OutfitComponentPickerViewModel : DialogViewModel
{
    private const string AllCategories = "الكل";
    private string _search = "";
    private string _category = AllCategories;

    public OutfitComponentPickerViewModel(Ui ui, IEnumerable<Product> products, IEnumerable<int> selectedProductIds)
        : base(ui)
    {
        var selected = selectedProductIds.ToHashSet();
        Products = new ObservableCollection<OutfitPickerProduct>(products
            .GroupBy(p => p.Id).Select(group => group.First())
            .Select(product => new OutfitPickerProduct(product, selected.Contains(product.Id))));
        foreach (var item in Products)
            item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OutfitPickerProduct.IsSelected)) RefreshSelection(); };

        Categories = new[] { AllCategories }.Concat(Products.Select(p => p.Product.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)).ToList();
        FilteredProducts = new ObservableCollection<OutfitPickerProduct>();
        SelectedProducts = new ObservableCollection<OutfitPickerProduct>();
        SelectVisibleCommand = new RelayCommand(SelectVisible);
        RemoveSelectedCommand = Commands.For<OutfitPickerProduct>(RemoveSelected);
        FilterProducts();
        RefreshSelection();
    }

    public override string Title => "اختيار مكونات الطقم";
    public override string Subtitle => "ابحث عن القطع وحدد كل ما تريد إضافته إلى هذا الطقم.";
    public override string ConfirmText => "تم";
    public override string CancelText => "إلغاء";
    public override double Width => 1180;

    public ObservableCollection<OutfitPickerProduct> Products { get; }
    public ObservableCollection<OutfitPickerProduct> FilteredProducts { get; }
    public ObservableCollection<OutfitPickerProduct> SelectedProducts { get; }
    public IReadOnlyList<string> Categories { get; }
    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value ?? "")) FilterProducts(); }
    }
    public string Category
    {
        get => _category;
        set { if (SetProperty(ref _category, value ?? AllCategories)) FilterProducts(); }
    }
    public int SelectedCount => SelectedProducts.Count;
    public int VisibleCount => FilteredProducts.Count;
    public bool HasVisibleProducts => VisibleCount > 0;
    public bool IsAllVisibleSelected => HasVisibleProducts && FilteredProducts.All(p => p.IsSelected);
    public string FilterSummary => $"{(string.IsNullOrWhiteSpace(Search) ? "" : $"بحث «{Search}» · ")}{(Category == AllCategories ? "كل الفئات" : Category)} · {VisibleCount} نتيجة";
    public string SelectVisibleText => IsAllVisibleSelected ? "إلغاء تحديد الظاهر" : "تحديد الكل الظاهر";

    public IRelayCommand SelectVisibleCommand { get; }
    public IRelayCommand<object> RemoveSelectedCommand { get; }

    private void FilterProducts()
    {
        var filtered = Products.Where(option =>
            (Category == AllCategories || option.Product.Category.Equals(Category, StringComparison.CurrentCultureIgnoreCase)) &&
            Input.Matches(Search, option.Product.Name, option.Product.Code, option.Product.Category,
                option.Product.Model, option.Product.Size, option.Product.Color));
        FilteredProducts.Reset(filtered);
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(HasVisibleProducts));
        OnPropertyChanged(nameof(IsAllVisibleSelected));
        OnPropertyChanged(nameof(SelectVisibleText));
        OnPropertyChanged(nameof(FilterSummary));
    }

    private void SelectVisible()
    {
        var select = !IsAllVisibleSelected;
        foreach (var product in FilteredProducts) product.IsSelected = select;
    }

    private void RemoveSelected(OutfitPickerProduct? product)
    {
        if (product is not null) product.IsSelected = false;
    }

    private void RefreshSelection()
    {
        SelectedProducts.Reset(Products.Where(product => product.IsSelected));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(IsAllVisibleSelected));
        OnPropertyChanged(nameof(SelectVisibleText));
    }
}
