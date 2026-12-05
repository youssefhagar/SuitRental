using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SuitRental.Desktop.ViewModels;

public sealed record PaginationPage(int Number, string Label, bool IsCurrent, bool IsEllipsis);

/// <summary>Reusable presentation state for paged collections. Data filtering and sorting happen before SetTotalItems.</summary>
public sealed class PaginationViewModel : ObservableObject
{
    public const int DefaultPageSize = 25;
    private int _currentPage = 1;
    private int _totalItems;

    public PaginationViewModel()
    {
        PreviousCommand = new RelayCommand(() => MoveTo(CurrentPage - 1), () => HasPreviousPage);
        NextCommand = new RelayCommand(() => MoveTo(CurrentPage + 1), () => HasNextPage);
        GoToPageCommand = new RelayCommand<int>(MoveTo, page => page >= 1 && page <= TotalPages && page != CurrentPage);
        RebuildPages();
    }

    public int PageSize => DefaultPageSize;
    public int CurrentPage => _currentPage;
    public int TotalItems => _totalItems;
    public int TotalPages => _totalItems == 0 ? 0 : (int)Math.Ceiling(_totalItems / (double)PageSize);
    public bool HasPreviousPage => CurrentPage > 1;
    public bool HasNextPage => CurrentPage < TotalPages;
    public bool HasMultiplePages => TotalPages > 1;
    public int FirstItem => TotalItems == 0 ? 0 : (CurrentPage - 1) * PageSize + 1;
    public int LastItem => Math.Min(CurrentPage * PageSize, TotalItems);
    public string RangeText => $"عرض {FirstItem}–{LastItem} من {TotalItems}";
    public ObservableCollection<PaginationPage> Pages { get; } = new();
    public IRelayCommand PreviousCommand { get; }
    public IRelayCommand NextCommand { get; }
    public IRelayCommand<int> GoToPageCommand { get; }
    public event EventHandler? PageChanged;

    /// <summary>Sets the filtered result count and clamps the current page after deletes or filtering.</summary>
    public void SetTotalItems(int total)
    {
        if (total < 0) throw new ArgumentOutOfRangeException(nameof(total));
        var oldPage = _currentPage;
        _totalItems = total;
        var pages = TotalPages;
        _currentPage = pages == 0 ? 1 : Math.Min(_currentPage, pages);
        NotifyState(oldPage != _currentPage);
    }

    public void ResetToFirstPage()
    {
        if (_currentPage == 1) return;
        _currentPage = 1;
        NotifyState(pageChanged: true);
    }

    public void MoveTo(int page)
    {
        if (TotalPages == 0) page = 1;
        else page = Math.Clamp(page, 1, TotalPages);
        if (_currentPage == page) return;
        _currentPage = page;
        NotifyState(pageChanged: true);
        PageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyState(bool pageChanged)
    {
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(TotalItems));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(HasMultiplePages));
        OnPropertyChanged(nameof(FirstItem));
        OnPropertyChanged(nameof(LastItem));
        OnPropertyChanged(nameof(RangeText));
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        GoToPageCommand.NotifyCanExecuteChanged();
        RebuildPages();
        if (pageChanged) OnPropertyChanged(nameof(CurrentPage));
    }

    private void RebuildPages()
    {
        var values = new SortedSet<int>();
        if (TotalPages <= 7)
        {
            for (var page = 1; page <= TotalPages; page++) values.Add(page);
        }
        else
        {
            values.Add(1);
            values.Add(TotalPages);
            for (var page = Math.Max(2, CurrentPage - 1); page <= Math.Min(TotalPages - 1, CurrentPage + 1); page++) values.Add(page);
        }

        var items = new List<PaginationPage>();
        var previous = 0;
        foreach (var page in values)
        {
            if (previous != 0 && page - previous > 1) items.Add(new PaginationPage(0, "…", false, true));
            items.Add(new PaginationPage(page, page.ToString(), page == CurrentPage, false));
            previous = page;
        }
        Pages.Reset(items);
    }
}
