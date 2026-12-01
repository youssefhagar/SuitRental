using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.ViewModels;

public sealed class DamagedProductOption(Product product, IImageStore images) : ObservableObject
{
    public Product Product { get; } = product;
    public string? ImagePath { get; } = images.Resolve(product.ImageFile);
    public string Specs => string.Join(" · ", new[] { Product.Category, Product.Size, Product.Color }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

public sealed class DamagedProductPickerViewModel : ObservableObject
{
    private string _search = "";
    private string _category = "الكل";
    private DamagedProductOption? _selected;
    public DamagedProductPickerViewModel(IImageStore images, IEnumerable<Product> products, int? selectedProductId = null)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(images);
        Products = new(products.Where(p => p is not null && p.Kind == ProductKind.Rental && !p.IsArchived && p.Quantity > 0 && p.Care == CareState.None)
            .Select(p => new DamagedProductOption(p, images)).OrderBy(x => x.Product.Name));
        Categories = new[] { "الكل" }.Concat(Products.Select(x => x.Product.Category).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x)).ToArray();
        // Initialize commands before any selection can be assigned: Selected notifies the command.
        ConfirmCommand = new RelayCommand(() =>
        {
            if (CanConfirm) CloseRequested?.Invoke(true);
        }, () => CanConfirm);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke(false));
        Selected = Products.FirstOrDefault(x => x.Product.Id == selectedProductId);
    }
    public event Action<bool>? CloseRequested;
    public ObservableCollection<DamagedProductOption> Products { get; }
    public IReadOnlyList<string> Categories { get; }
    public string Search { get => _search; set { if (SetProperty(ref _search, value)) { OnPropertyChanged(nameof(VisibleProducts)); OnPropertyChanged(nameof(ResultCount)); } } }
    public string Category { get => _category; set { if (SetProperty(ref _category, value)) { OnPropertyChanged(nameof(VisibleProducts)); OnPropertyChanged(nameof(ResultCount)); } } }
    public DamagedProductOption? Selected
    {
        get => _selected;
        set
        {
            var valid = value is null || Products.Contains(value) && IsEligible(value.Product);
            if (!valid) return;
            if (SetProperty(ref _selected, value))
            {
                OnPropertyChanged(nameof(SelectedProduct));
                OnPropertyChanged(nameof(SelectionSummary));
                OnPropertyChanged(nameof(CanConfirm));
                ConfirmCommand.NotifyCanExecuteChanged();
            }
        }
    }
    public Product? SelectedProduct => Selected?.Product;
    public string SelectionSummary => Selected is null ? "لم يتم اختيار منتج" :
        $"{Selected.Product.Name} · {Selected.Product.Code} · الكمية المسجلة بالمخزون: {Selected.Product.Quantity}";
    public bool CanConfirm => Selected is not null && Products.Contains(Selected) && IsEligible(Selected.Product);
    public IEnumerable<DamagedProductOption> VisibleProducts => Products.Where(x =>
        (Category == "الكل" || x.Product.Category == Category) &&
        (string.IsNullOrWhiteSpace(Search) || Input.Matches(Search, x.Product.Name, x.Product.Code, x.Product.Category, x.Product.Size, x.Product.Color)));
    public int ResultCount => VisibleProducts.Count();
    public IRelayCommand ConfirmCommand { get; }
    public IRelayCommand CancelCommand { get; }

    private static bool IsEligible(Product product) => product.Kind == ProductKind.Rental && !product.IsArchived &&
        product.Quantity > 0 && product.Care == CareState.None;
}
