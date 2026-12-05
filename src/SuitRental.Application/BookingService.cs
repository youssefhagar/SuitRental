using SuitRental.Domain;

namespace SuitRental.Application;

public sealed record BookingLine(int ProductId, decimal Price, string Notes = "", int Quantity = 1);
public sealed record BookingCustomerDraft(string FullName, string Phone, string Address);

public sealed class BookingDraft
{
    public int? Id { get; set; }
    public int CustomerId { get; set; }
    /// <summary>New customer details created within the booking unit of work.</summary>
    public BookingCustomerDraft? NewCustomer { get; set; }
    public DateOnly PickupDate { get; set; }
    public DateOnly ReturnDate { get; set; }
    /// <summary>Legacy independent lines. When compositions are supplied, these remain outside outfits.</summary>
    public List<BookingLine> Lines { get; set; } = new();
    /// <summary>Null preserves legacy callers that do not submit compositions; empty means no outfits.</summary>
    public List<BookingComposition>? OutfitCompositions { get; set; }
    public decimal Discount { get; set; }
    public decimal ExtraCharges { get; set; }
    public string ExtraChargesNote { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Only used when the booking is first created.</summary>
    public decimal Deposit { get; set; }
    public PaymentMethod DepositMethod { get; set; }
}

public sealed record ReturnChoice(int ProductId, CareState Care, int? Quantity = null);
public enum BookingListFilter { Active, Today, Upcoming, Late, Out, Returned, Cancelled, All }

public sealed class BookingService
{
    private const string Missing = "Ø§Ù„Ø­Ø¬Ø² ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯.";
    private readonly IDataStore _store;
    private readonly IClock _clock;

    private sealed record PreparedComposition(BookingComposition Composition, BookingOutfitSnapshot Snapshot, decimal FinalPrice);
    private sealed record BookingSelection(
        int ProductId, decimal Price, string Notes, BookingProductSnapshot? ProductSnapshot,
        BookingComposition? Composition, int? ComponentId, bool IsAdditionalProduct, int Quantity);

    public BookingService(IDataStore store, IClock clock) { _store = store; _clock = clock; }

    public Task<List<Booking>> ListAsync() { Authorization.Demand("ViewBookings"); return _store.ReadAsync(s =>
        s.All<Booking>().OrderByDescending(b => b.PickupDate).ThenByDescending(b => b.Id).ToList()); }

    public Task<PagedResult<Booking>> ListPageAsync(BookingListFilter filter, string? search, DateOnly today, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewBookings");
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var numberIds = terms.Select(t => t.StartsWith("B-", StringComparison.OrdinalIgnoreCase) && int.TryParse(t.AsSpan(2), out var id) ? id : (int?)null).ToArray();
        return _store.ReadPageAsync(s =>
        {
            var query = s.Query<Booking>();
            query = filter switch
            {
                BookingListFilter.Active => query.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled),
                BookingListFilter.Today => query.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && (b.PickupDate == today || b.ReturnDate == today)),
                BookingListFilter.Upcoming => query.Where(b => b.Status != BookingStatus.Returned && b.Status != BookingStatus.Cancelled && b.Status != BookingStatus.Delivered && b.PickupDate >= today),
                BookingListFilter.Late => query.Where(b => ((b.Status == BookingStatus.Reserved || b.Status == BookingStatus.Preparing || b.Status == BookingStatus.Ready) && b.PickupDate < today) || (b.Status == BookingStatus.Delivered && b.ReturnDate < today)),
                BookingListFilter.Out => query.Where(b => b.Status == BookingStatus.Delivered),
                BookingListFilter.Returned => query.Where(b => b.Status == BookingStatus.Returned),
                BookingListFilter.Cancelled => query.Where(b => b.Status == BookingStatus.Cancelled),
                _ => query
            };
            foreach (var term in terms)
            {
                var numberId = term.StartsWith("B-", StringComparison.OrdinalIgnoreCase) && int.TryParse(term.AsSpan(2), out var parsed) ? parsed : (int?)null;
                query = query.Where(b => (b.Customer != null && (Input.Searchable(b.Customer.FullName).Contains(term) || Input.Searchable(b.Customer.Phone).Contains(term))) ||
                    b.Id.ToString().Contains(term) || (numberId != null && b.Id == numberId) || b.Items.Any(i =>
                        Input.Searchable(i.ProductNameSnapshot).Contains(term) || Input.Searchable(i.ProductCodeSnapshot).Contains(term) || Input.Searchable(i.ProductSizeSnapshot).Contains(term) ||
                        (i.Product != null && (Input.Searchable(i.Product.Name).Contains(term) || Input.Searchable(i.Product.Code).Contains(term) || Input.Searchable(i.Product.Size).Contains(term)))));
            }
            return filter is BookingListFilter.Returned or BookingListFilter.Cancelled or BookingListFilter.All
                ? query.OrderByDescending(b => b.PickupDate).ThenByDescending(b => b.Id)
                : query.OrderBy(b => b.PickupDate).ThenBy(b => b.Id);
        }, page, pageSize);
    }

    public Task<PagedResult<Booking>> ListStatusPageAsync(BookingStatus status, DateOnly? pickupThrough, bool orderByReturn, int page, int pageSize = 25)
    {
        Authorization.Demand("ViewBookings");
        return _store.ReadPageAsync(s =>
        {
            var query = s.Query<Booking>().Where(b => b.Status == status);
            if (pickupThrough is { } through) query = query.Where(b => b.PickupDate <= through);
            return orderByReturn ? query.OrderBy(b => b.ReturnDate).ThenBy(b => b.Id) : query.OrderBy(b => b.PickupDate).ThenBy(b => b.Id);
        }, page, pageSize);
    }

    public Task<int> DueTodayCountAsync(DateOnly today) => _store.CountAsync(s => s.Query<Booking>()
        .Where(b => (b.Status == BookingStatus.Reserved || b.Status == BookingStatus.Preparing || b.Status == BookingStatus.Ready) && b.PickupDate == today));
    public Task<int> ReturnsTodayCountAsync(DateOnly today) => _store.CountAsync(s => s.Query<Booking>()
        .Where(b => b.Status == BookingStatus.Delivered && b.ReturnDate == today));
    public Task<int> LateCountAsync(DateOnly today) => _store.CountAsync(s => s.Query<Booking>()
        .Where(b => ((b.Status == BookingStatus.Reserved || b.Status == BookingStatus.Preparing || b.Status == BookingStatus.Ready) && b.PickupDate < today) ||
            (b.Status == BookingStatus.Delivered && b.ReturnDate < today)));

    public Task<Booking> GetAsync(int id) { Authorization.Demand("ViewBookings"); return _store.ReadAsync(s => s.Require<Booking>(id, Missing)); }

    public async Task<int> SaveAsync(BookingDraft d)
    {
        Authorization.Demand(d.Id is null ? "CreateBooking" : "EditBooking");
        if (d.Discount > 0) Authorization.Demand("ApplyDiscount");
        var booking = await _store.WriteAsync(s =>
        {
            Customer? newCustomer = null;
            if (d.NewCustomer is not null)
            {
                if (d.Id is not null) throw new RuleException("A new customer cannot be supplied while editing a booking.");
                if (d.CustomerId != 0) throw new RuleException("Supply either an existing customer or new customer details, not both.");
                Authorization.Demand("AddCustomer");
                newCustomer = CustomerService.CreateForBooking(s, _clock, d.NewCustomer);
            }
            var previous = d.Id is int existingId ? s.Require<Booking>(existingId, Missing) : null;
            var oldQuantities = previous?.Items.ToDictionary(i => i.ProductId, i => i.Quantity - i.ReturnedQuantity) ?? new Dictionary<int, int>();
            var booking = Save(s, d, newCustomer);
            if (previous is null || previous.StockDeducted)
            {
                var newQuantities = booking.Items.ToDictionary(i => i.ProductId, i => i.Quantity - i.ReturnedQuantity);
                foreach (var productId in oldQuantities.Keys.Union(newQuantities.Keys))
                {
                    var product = s.Require<Product>(productId, "Product not found.");
                    var delta = newQuantities.GetValueOrDefault(productId) - oldQuantities.GetValueOrDefault(productId);
                    if (delta > product.Quantity) throw new RuleException($"Insufficient physical stock for {product.Name}.");
                    product.Quantity -= delta;
                }
                booking.StockDeducted = true;
            }
            return booking;
        });
        return booking.Id;
    }

    private Booking Save(IDataSession s, BookingDraft d, Customer? newCustomer = null)
    {
        if (d.Id is int existingId && d.OutfitCompositions is null &&
            s.Require<Booking>(existingId, Missing).OutfitSnapshots.Count > 0)
            throw new RuleException("Ã™Å Ã˜Â¬Ã˜Â¨ Ã˜Â¥Ã˜Â±Ã˜Â³Ã˜Â§Ã™â€ž Ã˜ÂªÃ™Æ’Ã™Ë†Ã™Å Ã™â€ Ã˜Â§Ã˜Âª Ã˜Â§Ã™â€žÃ˜Â£Ã˜Â·Ã™â€šÃ™â€¦ Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â­Ã™ÂÃ™Ë†Ã˜Â¸Ã˜Â© Ã™â€¦Ã˜Â¹ Ã˜Â§Ã™â€žÃ˜ÂªÃ˜Â¹Ã˜Â¯Ã™Å Ã™â€ž Ã™â€žÃ™â€žÃ˜Â­Ã™ÂÃ˜Â§Ã˜Â¸ Ã˜Â¹Ã™â€žÃ™â€° Ã˜Â§Ã™â€žÃ˜Â³Ã˜Â¬Ã™â€ž Ã˜Â§Ã™â€žÃ˜ÂªÃ˜Â§Ã˜Â±Ã™Å Ã˜Â®Ã™Å .");
        if (d.OutfitCompositions is not null) return SaveWithCompositions(s, d, newCustomer);
        var today = _clock.Today;
        var existing = d.Id is int id ? s.Require<Booking>(id, Missing) : null;
        if (existing is not null && existing.Status is BookingStatus.Returned or BookingStatus.Cancelled)
            throw new RuleException("Ù„Ø§ ÙŠÙ…ÙƒÙ† ØªØ¹Ø¯ÙŠÙ„ Ø­Ø¬Ø² Ù…Ù†ØªÙ‡Ù Ø£Ùˆ Ù…Ù„ØºÙ‰.");

        var customer = newCustomer ?? s.Require<Customer>(d.CustomerId, "Ø§Ø®ØªØ± Ø§Ù„Ø¹Ù…ÙŠÙ„ Ø£ÙˆÙ„Ù‹Ø§.");
        if (d.Lines.Count == 0) throw new RuleException("Ø£Ø¶Ù Ø¨Ø¯Ù„Ø© ÙˆØ§Ø­Ø¯Ø© Ø¹Ù„Ù‰ Ø§Ù„Ø£Ù‚Ù„ Ø¥Ù„Ù‰ Ø§Ù„Ø­Ø¬Ø².");
        if (d.Lines.Select(l => l.ProductId).Distinct().Count() != d.Lines.Count)
            throw new RuleException("ØªÙ…Øª Ø¥Ø¶Ø§ÙØ© Ù†ÙØ³ Ø§Ù„Ù‚Ø·Ø¹Ø© Ø£ÙƒØ«Ø± Ù…Ù† Ù…Ø±Ø©.");
        if (d.ReturnDate < d.PickupDate) throw new RuleException("ØªØ§Ø±ÙŠØ® Ø§Ù„Ø¥Ø±Ø¬Ø§Ø¹ ÙŠØ¬Ø¨ Ø£Ù† ÙŠÙƒÙˆÙ† ÙÙŠ ÙŠÙˆÙ… Ø§Ù„Ø§Ø³ØªÙ„Ø§Ù… Ø£Ùˆ Ø¨Ø¹Ø¯Ù‡.");
        if (d.PickupDate < today && (existing is null || existing.PickupDate != d.PickupDate))
            throw new RuleException("Ù„Ø§ ÙŠÙ…ÙƒÙ† Ø£Ù† ÙŠÙƒÙˆÙ† ØªØ§Ø±ÙŠØ® Ø§Ù„Ø§Ø³ØªÙ„Ø§Ù… ÙÙŠ Ø§Ù„Ù…Ø§Ø¶ÙŠ.");
        if (d.Lines.Any(l => l.Price < 0 || l.Quantity < 1) || d.Discount < 0 || d.ExtraCharges < 0 || d.Deposit < 0)
            throw new RuleException("Ø§Ù„Ù…Ø¨Ø§Ù„Øº Ù„Ø§ ÙŠÙ…ÙƒÙ† Ø£Ù† ØªÙƒÙˆÙ† Ø³Ø§Ù„Ø¨Ø©.");

        // Suits already handed to the customer cannot be swapped on paper.
        if (existing?.Status == BookingStatus.Delivered)
        {
            if (existing.PickupDate != d.PickupDate ||
                !existing.Items.Select(i => (i.ProductId, i.Quantity)).OrderBy(x => x.ProductId).SequenceEqual(d.Lines.Select(l => (l.ProductId, l.Quantity)).OrderBy(x => x.ProductId)))
                throw new RuleException("ØªÙ… ØªØ³Ù„ÙŠÙ… Ø§Ù„Ø¨Ø¯Ù„Ø› ÙŠÙ…ÙƒÙ† ÙÙ‚Ø· ØªØ¹Ø¯ÙŠÙ„ Ù…ÙˆØ¹Ø¯ Ø§Ù„Ø¥Ø±Ø¬Ø§Ø¹ ÙˆØ§Ù„Ø£Ø³Ø¹Ø§Ø± ÙˆØ§Ù„Ù…Ù„Ø§Ø­Ø¸Ø§Øª.");
        }

        var all = s.All<Booking>();
        var buffer = s.Settings().CleaningBufferDays;
        var products = new List<(Product Product, BookingLine Line, decimal Price)>();
        foreach (var line in d.Lines)
        {
            var product = s.Require<Product>(line.ProductId, "Ø¥Ø­Ø¯Ù‰ Ø§Ù„Ù‚Ø·Ø¹ Ø§Ù„Ù…Ø®ØªØ§Ø±Ø© ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯Ø©.");
            var price = TrustedIndependentLinePrice(existing, product, line);
            var alreadyOut = existing?.Status == BookingStatus.Delivered;
            if (alreadyOut)
            {
                // Extending a return date must not run into the next customer's booking.
                var availability = Availability.QuantityFor(product, all, d.PickupDate, d.ReturnDate, today, buffer, existing!.Id);
                if (availability.AvailableQuantity < line.Quantity && d.ReturnDate > existing.ReturnDate)
                    throw new RuleException($"Ù„Ø§ ÙŠÙ…ÙƒÙ† Ù…Ø¯ Ø§Ù„Ø¥Ø±Ø¬Ø§Ø¹: Ø§Ù„ÙƒÙ…ÙŠØ© Ø§Ù„Ù…ØªØ§Ø­Ø© Ù…Ù† Â«{product.Name}Â» Ù„Ø§ ØªÙƒÙÙŠ Ø®Ù„Ø§Ù„ Ø§Ù„Ù…ÙˆØ¹Ø¯ Ø§Ù„Ø¬Ø¯ÙŠØ¯.");
            }
            else
            {
                var result = Availability.Check(product, all, d.PickupDate, d.ReturnDate, today, buffer, existing?.Id, line.Quantity);
                if (!result.IsAvailable) throw new RuleException($"Â«{product.Name}Â» ({product.Code}) â€” {result.Message}");
            }
            products.Add((product, line, price));
        }

        var subtotal = products.Sum(x => x.Price * x.Line.Quantity);
        if (d.Discount > subtotal + d.ExtraCharges) throw new RuleException("Ø§Ù„Ø®ØµÙ… Ø£ÙƒØ¨Ø± Ù…Ù† Ù‚ÙŠÙ…Ø© Ø§Ù„Ø­Ø¬Ø².");
        var total = Money.Round(subtotal - d.Discount + d.ExtraCharges);

        if (existing is not null && total < existing.Collected)
            throw new RuleException($"Ø§Ù„Ø¥Ø¬Ù…Ø§Ù„ÙŠ Ø§Ù„Ø¬Ø¯ÙŠØ¯ Ø£Ù‚Ù„ Ù…Ù† Ø§Ù„Ù…Ø¨Ù„Øº Ø§Ù„Ù…Ø­ØµÙ„ ({Ar.Money(existing.Collected)}). Ø³Ø¬Ù‘Ù„ Ø±Ø¯ Ø§Ù„Ù…Ø¨Ù„Øº Ø£ÙˆÙ„Ù‹Ø§.");
        if (existing is null && d.Deposit > total)
            throw new RuleException("Ø§Ù„Ø¹Ø±Ø¨ÙˆÙ† Ø£ÙƒØ¨Ø± Ù…Ù† Ø¥Ø¬Ù…Ø§Ù„ÙŠ Ø§Ù„Ø­Ø¬Ø².");

        var booking = existing ?? new Booking { CreatedAt = _clock.Now, Status = BookingStatus.Reserved };

        // A prepared booking whose suits change has to be prepared again.
        if (existing is { Status: BookingStatus.Preparing or BookingStatus.Ready } &&
            !existing.Items.Select(i => (i.ProductId, i.Quantity)).OrderBy(x => x.ProductId).SequenceEqual(d.Lines.Select(l => (l.ProductId, l.Quantity)).OrderBy(x => x.ProductId)))
            booking.Status = BookingStatus.Reserved;

        booking.CustomerId = customer.Id;
        booking.Customer = customer;
        booking.PickupDate = d.PickupDate;
        booking.ReturnDate = d.ReturnDate;
        booking.Discount = Money.Round(d.Discount);
        booking.ExtraCharges = Money.Round(d.ExtraCharges);
        booking.ExtraChargesNote = d.ExtraChargesNote.Trim();
        booking.Notes = d.Notes.Trim();

        foreach (var removed in booking.Items.Where(i => d.Lines.All(l => l.ProductId != i.ProductId)).ToList())
        {
            booking.Items.Remove(removed);
            s.Remove(removed);
        }
        foreach (var (product, line, price) in products)
        {
            var item = booking.Items.FirstOrDefault(i => i.ProductId == product.Id);
            if (item is null)
            {
                item = new BookingItem { ProductId = product.Id, Product = product };
                BookingSnapshotFactory.ApplyProductSnapshot(item,
                    new(product.Id, product.Code, product.Name, product.RentalPrice, product.Category, product.Kind, product.Size, product.Color),
                    isAdditionalProduct: false);
                booking.Items.Add(item);
            }
            item.Price = price;
            item.Quantity = line.Quantity;
            item.Notes = line.Notes.Trim();
        }

        if (existing is null)
        {
            if (d.Deposit > 0)
                booking.Payments.Add(new Payment { PaidAt = _clock.Now, Kind = PaymentKind.Deposit, Method = d.DepositMethod, Amount = Money.Round(d.Deposit) });
            booking.IsSample = customer.IsSample && products.All(p => p.Product.IsSample);
            s.Add(booking);
            s.Log(_clock, ActivityKind.Booking, $"Ø­Ø¬Ø² Ø¬Ø¯ÙŠØ¯ Ø¨Ø§Ø³Ù… {customer.FullName} â€” Ø§Ø³ØªÙ„Ø§Ù… {Ar.Date(d.PickupDate)}", booking.IsSample);
        }
        else
        {
            s.Log(_clock, ActivityKind.Booking, $"ØªØ¹Ø¯ÙŠÙ„ Ø§Ù„Ø­Ø¬Ø² {booking.Number} ({customer.FullName})", booking.IsSample);
        }
        return booking;
    }

    private Booking SaveWithCompositions(IDataSession s, BookingDraft d, Customer? newCustomer = null)
    {
        var today = _clock.Today;
        var existing = d.Id is int id ? s.Require<Booking>(id, Missing) : null;
        if (existing is not null && existing.Status is BookingStatus.Returned or BookingStatus.Cancelled)
            throw new RuleException("Ã™â€žÃ˜Â§ Ã™Å Ã™â€¦Ã™Æ’Ã™â€  Ã˜ÂªÃ˜Â¹Ã˜Â¯Ã™Å Ã™â€ž Ã˜Â­Ã˜Â¬Ã˜Â² Ã™â€¦Ã™â€ Ã˜ÂªÃ™â€¡Ã™Â Ã˜Â£Ã™Ë† Ã™â€¦Ã™â€žÃ˜ÂºÃ™â€°.");
        var customer = newCustomer ?? s.Require<Customer>(d.CustomerId, "Ø§Ø®ØªØ± Ø§Ù„Ø¹Ù…ÙŠÙ„ Ø£ÙˆÙ„Ù‹Ø§.");
        if (d.ReturnDate < d.PickupDate) throw new RuleException("Ã˜ÂªÃ˜Â§Ã˜Â±Ã™Å Ã˜Â® Ã˜Â§Ã™â€žÃ˜Â¥Ã˜Â±Ã˜Â¬Ã˜Â§Ã˜Â¹ Ã™Å Ã˜Â¬Ã˜Â¨ Ã˜Â£Ã™â€  Ã™Å Ã™Æ’Ã™Ë†Ã™â€  Ã™ÂÃ™Å  Ã™Å Ã™Ë†Ã™â€¦ Ã˜Â§Ã™â€žÃ˜Â§Ã˜Â³Ã˜ÂªÃ™â€žÃ˜Â§Ã™â€¦ Ã˜Â£Ã™Ë† Ã˜Â¨Ã˜Â¹Ã˜Â¯Ã™â€¡.");
        if (d.PickupDate < today && (existing is null || existing.PickupDate != d.PickupDate))
            throw new RuleException("Ã™â€žÃ˜Â§ Ã™Å Ã™â€¦Ã™Æ’Ã™â€  Ã˜Â£Ã™â€  Ã™Å Ã™Æ’Ã™Ë†Ã™â€  Ã˜ÂªÃ˜Â§Ã˜Â±Ã™Å Ã˜Â® Ã˜Â§Ã™â€žÃ˜Â§Ã˜Â³Ã˜ÂªÃ™â€žÃ˜Â§Ã™â€¦ Ã™ÂÃ™Å  Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â§Ã˜Â¶Ã™Å .");
        if (d.Lines.Any(l => l.Price < 0 || l.Quantity < 1) || d.Discount < 0 || d.ExtraCharges < 0 || d.Deposit < 0)
            throw new RuleException("Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â¨Ã˜Â§Ã™â€žÃ˜Âº Ã™â€žÃ˜Â§ Ã™Å Ã™â€¦Ã™Æ’Ã™â€  Ã˜Â£Ã™â€  Ã˜ÂªÃ™Æ’Ã™Ë†Ã™â€  Ã˜Â³Ã˜Â§Ã™â€žÃ˜Â¨Ã˜Â©.");

        var submittedCompositions = d.OutfitCompositions ?? throw new InvalidOperationException("Composition-aware save requires an explicit outfit list.");
        // Draft composition data crosses a trust boundary. Accept only selection IDs from the
        // caller, then rebuild outfit configuration and product prices from trusted data.
        var compositions = NormalizeCompositions(s, submittedCompositions, existing);
        if (compositions.Select(c => c.OutfitId).Distinct().Count() != compositions.Count)
            throw new RuleException("Ã™â€žÃ˜Â§ Ã™Å Ã™â€¦Ã™Æ’Ã™â€  Ã˜Â¥Ã˜Â¶Ã˜Â§Ã™ÂÃ˜Â© Ã˜Â§Ã™â€žÃ˜Â·Ã™â€šÃ™â€¦ Ã™â€ Ã™ÂÃ˜Â³Ã™â€¡ Ã˜Â£Ã™Æ’Ã˜Â«Ã˜Â± Ã™â€¦Ã™â€  Ã™â€¦Ã˜Â±Ã˜Â© Ã˜Â¥Ã™â€žÃ™â€° Ã˜Â§Ã™â€žÃ˜Â­Ã˜Â¬Ã˜Â².");
        var prepared = compositions.Select(c =>
        {
            var snapshot = BookingSnapshotFactory.CreateOutfitSnapshot(c);
            return new PreparedComposition(c, snapshot, snapshot.FinalPrice);
        }).ToList();
        var selections = new List<BookingSelection>();
        foreach (var line in d.Lines)
        {
            var product = s.Require<Product>(line.ProductId, "The selected rental product is unavailable.");
            selections.Add(new BookingSelection(line.ProductId,
                TrustedIndependentLinePrice(existing, product, line), line.Notes, null, null, null, false, line.Quantity));
        }
        foreach (var outfit in prepared)
        {
            var composition = outfit.Composition;
            var replacements = composition.Replacements.ToDictionary(r => r.OriginalComponentId);
            var removed = composition.RemovedOptionalComponentIds.ToHashSet();
            foreach (var component in composition.OriginalComponents.Where(c => !removed.Contains(c.ComponentId)))
            {
                var product = replacements.TryGetValue(component.ComponentId, out var replacement)
                    ? replacement.Product : component.OriginalProduct;
                selections.Add(new BookingSelection(product.ProductId, product.RentalPrice, "", product,
                    composition, component.ComponentId, false, composition.Units));
            }
            foreach (var addition in composition.AdditionalProducts)
                selections.Add(new BookingSelection(addition.Product.ProductId, addition.Product.RentalPrice, "",
                    addition.Product, composition, null, true, composition.Units));
        }
        if (selections.Count == 0) throw new RuleException("Ã˜Â£Ã˜Â¶Ã™Â Ã˜Â¨Ã˜Â¯Ã™â€žÃ˜Â© Ã™Ë†Ã˜Â§Ã˜Â­Ã˜Â¯Ã˜Â© Ã˜Â¹Ã™â€žÃ™â€° Ã˜Â§Ã™â€žÃ˜Â£Ã™â€šÃ™â€ž Ã˜Â¥Ã™â€žÃ™â€° Ã˜Â§Ã™â€žÃ˜Â­Ã˜Â¬Ã˜Â².");
        if (selections.Select(x => x.ProductId).Distinct().Count() != selections.Count)
            throw new RuleException("Ã˜ÂªÃ™â€¦Ã˜Âª Ã˜Â¥Ã˜Â¶Ã˜Â§Ã™ÂÃ˜Â© Ã™â€ Ã™ÂÃ˜Â³ Ã˜Â§Ã™â€žÃ™â€šÃ˜Â·Ã˜Â¹Ã˜Â© Ã˜Â£Ã™Æ’Ã˜Â«Ã˜Â± Ã™â€¦Ã™â€  Ã™â€¦Ã˜Â±Ã˜Â©.");

        if (existing is { OutfitSnapshots.Count: > 0 })
        {
            if (prepared.Count != existing.OutfitSnapshots.Count ||
                prepared.Any(p => !MatchesSnapshot(p.Composition, p.Snapshot,
                    existing.OutfitSnapshots.SingleOrDefault(x => x.OutfitIdSnapshot == p.Composition.OutfitId), existing.Items)))
                throw new RuleException("Ã™â€žÃ˜Â§ Ã™Å Ã™â€¦Ã™Æ’Ã™â€  Ã˜ÂªÃ˜ÂºÃ™Å Ã™Å Ã˜Â± Ã˜ÂªÃ™Æ’Ã™Ë†Ã™Å Ã™â€  Ã˜Â·Ã™â€šÃ™â€¦ Ã™â€¦Ã˜Â­Ã™ÂÃ™Ë†Ã˜Â¸ Ã™ÂÃ™Å  Ã˜Â§Ã™â€žÃ˜Â­Ã˜Â¬Ã˜Â² Ã˜Â­Ã˜ÂªÃ™â€° Ã™Å Ã˜ÂªÃ™â€¦ Ã˜Â¯Ã˜Â¹Ã™â€¦ Ã˜Â­Ã™ÂÃ˜Â¸ Ã™â€ Ã˜Â³Ã˜Â® Ã˜ÂªÃ˜Â§Ã˜Â±Ã™Å Ã˜Â®Ã™Å Ã˜Â© Ã™â€žÃ™â€žÃ˜ÂªÃ˜Â¹Ã˜Â¯Ã™Å Ã™â€ž.");
        }

        if (existing?.Status == BookingStatus.Delivered &&
            (existing.PickupDate != d.PickupDate ||
             !existing.Items.Select(i => (i.ProductId, i.Quantity)).OrderBy(x => x.ProductId).SequenceEqual(selections.Select(x => (x.ProductId, x.Quantity)).OrderBy(x => x.ProductId))))
            throw new RuleException("Ã˜ÂªÃ™â€¦ Ã˜ÂªÃ˜Â³Ã™â€žÃ™Å Ã™â€¦ Ã˜Â§Ã™â€žÃ˜Â¨Ã˜Â¯Ã™â€žÃ˜â€º Ã™Å Ã™â€¦Ã™Æ’Ã™â€  Ã™ÂÃ™â€šÃ˜Â· Ã˜ÂªÃ˜Â¹Ã˜Â¯Ã™Å Ã™â€ž Ã™â€¦Ã™Ë†Ã˜Â¹Ã˜Â¯ Ã˜Â§Ã™â€žÃ˜Â¥Ã˜Â±Ã˜Â¬Ã˜Â§Ã˜Â¹ Ã™Ë†Ã˜Â§Ã™â€žÃ˜Â£Ã˜Â³Ã˜Â¹Ã˜Â§Ã˜Â± Ã™Ë†Ã˜Â§Ã™â€žÃ™â€¦Ã™â€žÃ˜Â§Ã˜Â­Ã˜Â¸Ã˜Â§Ã˜Âª.");

        var all = s.All<Booking>();
        var buffer = s.Settings().CleaningBufferDays;
        var products = new List<(Product Product, BookingSelection Selection)>();
        foreach (var selection in selections)
        {
            var product = s.Require<Product>(selection.ProductId, "Ã˜Â¥Ã˜Â­Ã˜Â¯Ã™â€° Ã˜Â§Ã™â€žÃ™â€šÃ˜Â·Ã˜Â¹ Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â®Ã˜ÂªÃ˜Â§Ã˜Â±Ã˜Â© Ã˜ÂºÃ™Å Ã˜Â± Ã™â€¦Ã™Ë†Ã˜Â¬Ã™Ë†Ã˜Â¯Ã˜Â©.");
            if (selection.ProductSnapshot is { } snapshot && snapshot.ProductId != product.Id)
                throw new RuleException("Ã™â€¡Ã™Ë†Ã™Å Ã˜Â© Ã˜Â§Ã™â€žÃ™â€šÃ˜Â·Ã˜Â¹Ã˜Â© Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â­Ã™ÂÃ™Ë†Ã˜Â¸Ã˜Â© Ã™â€žÃ˜Â§ Ã˜ÂªÃ˜Â·Ã˜Â§Ã˜Â¨Ã™â€š Ã˜Â§Ã™â€žÃ™â€šÃ˜Â·Ã˜Â¹Ã˜Â© Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â®Ã˜ÂªÃ˜Â§Ã˜Â±Ã˜Â©.");
            if (existing?.Status == BookingStatus.Delivered)
            {
                var requestedQuantity = selections.Where(x => x.ProductId == product.Id).Sum(x => x.Quantity);
                var quantityAvailability = Availability.QuantityFor(product, all, d.PickupDate, d.ReturnDate, today, buffer, existing.Id);
                if (quantityAvailability.AvailableQuantity < requestedQuantity && d.ReturnDate > existing.ReturnDate)
                    throw new RuleException($"Ù„Ø§ ÙŠÙ…ÙƒÙ† Ù…Ø¯ Ø§Ù„Ø¥Ø±Ø¬Ø§Ø¹: Ø§Ù„ÙƒÙ…ÙŠØ© Ø§Ù„Ù…ØªØ§Ø­Ø© Ù…Ù† Â«{product.Name}Â» Ù„Ø§ ØªÙƒÙÙŠ Ø®Ù„Ø§Ù„ Ø§Ù„Ù…ÙˆØ¹Ø¯ Ø§Ù„Ø¬Ø¯ÙŠØ¯.");
            }
            else
            {
                var availability = Availability.Check(product, all, d.PickupDate, d.ReturnDate, today, buffer, existing?.Id, selection.Quantity);
                if (!availability.IsAvailable)
                    throw new RuleException($"Ã‚Â«{product.Name}Ã‚Â» ({product.Code}) Ã¢â‚¬â€ {availability.Message}");
            }
            products.Add((product, selection));
        }

        var subtotal = Money.Round(
            selections.Where(x => x.Composition is null).Sum(x => Money.Round(x.Price) * x.Quantity) +
            prepared.Sum(x => x.FinalPrice));
        if (d.Discount > subtotal + d.ExtraCharges) throw new RuleException("Ã˜Â§Ã™â€žÃ˜Â®Ã˜ÂµÃ™â€¦ Ã˜Â£Ã™Æ’Ã˜Â¨Ã˜Â± Ã™â€¦Ã™â€  Ã™â€šÃ™Å Ã™â€¦Ã˜Â© Ã˜Â§Ã™â€žÃ˜Â­Ã˜Â¬Ã˜Â².");
        var total = Money.Round(subtotal - d.Discount + d.ExtraCharges);
        if (existing is not null && total < existing.Collected)
            throw new RuleException($"Ã˜Â§Ã™â€žÃ˜Â¥Ã˜Â¬Ã™â€¦Ã˜Â§Ã™â€žÃ™Å  Ã˜Â§Ã™â€žÃ˜Â¬Ã˜Â¯Ã™Å Ã˜Â¯ Ã˜Â£Ã™â€šÃ™â€ž Ã™â€¦Ã™â€  Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â¨Ã™â€žÃ˜Âº Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â­Ã˜ÂµÃ™â€ž ({Ar.Money(existing.Collected)}). Ã˜Â³Ã˜Â¬Ã™â€˜Ã™â€ž Ã˜Â±Ã˜Â¯ Ã˜Â§Ã™â€žÃ™â€¦Ã˜Â¨Ã™â€žÃ˜Âº Ã˜Â£Ã™Ë†Ã™â€žÃ™â€¹Ã˜Â§.");
        if (existing is null && d.Deposit > total) throw new RuleException("Ã˜Â§Ã™â€žÃ˜Â¹Ã˜Â±Ã˜Â¨Ã™Ë†Ã™â€  Ã˜Â£Ã™Æ’Ã˜Â¨Ã˜Â± Ã™â€¦Ã™â€  Ã˜Â¥Ã˜Â¬Ã™â€¦Ã˜Â§Ã™â€žÃ™Å  Ã˜Â§Ã™â€žÃ˜Â­Ã˜Â¬Ã˜Â².");

        var booking = existing ?? new Booking { CreatedAt = _clock.Now, Status = BookingStatus.Reserved };
        if (existing is { Status: BookingStatus.Preparing or BookingStatus.Ready } &&
            !existing.Items.Select(i => (i.ProductId, i.Quantity)).OrderBy(x => x.ProductId).SequenceEqual(selections.Select(x => (x.ProductId, x.Quantity)).OrderBy(x => x.ProductId)))
            booking.Status = BookingStatus.Reserved;
        booking.CustomerId = customer.Id;
        booking.Customer = customer;
        booking.PickupDate = d.PickupDate;
        booking.ReturnDate = d.ReturnDate;
        booking.Discount = Money.Round(d.Discount);
        booking.ExtraCharges = Money.Round(d.ExtraCharges);
        booking.ExtraChargesNote = d.ExtraChargesNote.Trim();
        booking.Notes = d.Notes.Trim();

        foreach (var removed in booking.Items.Where(i => selections.All(x => x.ProductId != i.ProductId)).ToList())
        {
            booking.Items.Remove(removed);
            s.Remove(removed);
        }
        var itemsByProduct = new Dictionary<int, BookingItem>();
        foreach (var (product, selection) in products)
        {
            var item = booking.Items.FirstOrDefault(i => i.ProductId == product.Id);
            var isNewItem = item is null;
            if (item is null)
            {
                item = new BookingItem { ProductId = product.Id, Product = product };
                booking.Items.Add(item);
            }
            item.Price = Money.Round(selection.Price);
            item.Quantity = selection.Quantity;
            if (isNewItem || selection.Composition is null || selection.Notes.Length > 0)
                item.Notes = selection.Notes.Trim();
            if (item.ProductNameSnapshot.Length == 0)
            {
                var productSnapshot = selection.ProductSnapshot ??
                    new BookingProductSnapshot(product.Id, product.Code, product.Name, product.RentalPrice,
                        product.Category, product.Kind, product.Size, product.Color);
                BookingSnapshotFactory.ApplyProductSnapshot(item, productSnapshot, selection.IsAdditionalProduct);
            }
            if (selection.Composition is { } composition)
            {
                item.IsAdditionalProductSnapshot = selection.IsAdditionalProduct;
                item.OutfitIdSnapshot = composition.OutfitId;
                item.OutfitNameSnapshot = composition.OutfitName;
                var outfit = prepared.Single(x => ReferenceEquals(x.Composition, composition));
                item.PricingSnapshot = $"{composition.PricingMode}:{Money.Round(composition.OriginalConfiguredPrice)}:{outfit.FinalPrice}";
            }
            itemsByProduct[product.Id] = item;
        }

        if (existing is null || existing.OutfitSnapshots.Count == 0)
        {
            foreach (var outfit in prepared)
            {
                foreach (var component in outfit.Snapshot.Components.Where(x => x.Status != BookingComponentSnapshotStatus.Removed))
                {
                    var selection = selections.Single(x => ReferenceEquals(x.Composition, outfit.Composition) &&
                        x.ComponentId == component.ComponentIdSnapshot);
                    component.BookingItem = itemsByProduct[selection.ProductId];
                }
                booking.OutfitSnapshots.Add(outfit.Snapshot);
            }
        }

        if (existing is null)
        {
            if (d.Deposit > 0)
                booking.Payments.Add(new Payment { PaidAt = _clock.Now, Kind = PaymentKind.Deposit, Method = d.DepositMethod, Amount = Money.Round(d.Deposit) });
            booking.IsSample = customer.IsSample && products.All(p => p.Product.IsSample);
            s.Add(booking);
            s.Log(_clock, ActivityKind.Booking, $"Ã˜Â­Ã˜Â¬Ã˜Â² Ã˜Â¬Ã˜Â¯Ã™Å Ã˜Â¯ Ã˜Â¨Ã˜Â§Ã˜Â³Ã™â€¦ {customer.FullName} Ã¢â‚¬â€ Ã˜Â§Ã˜Â³Ã˜ÂªÃ™â€žÃ˜Â§Ã™â€¦ {Ar.Date(d.PickupDate)}", booking.IsSample);
        }
        else
        {
            s.Log(_clock, ActivityKind.Booking, $"Ã˜ÂªÃ˜Â¹Ã˜Â¯Ã™Å Ã™â€ž Ã˜Â§Ã™â€žÃ˜Â­Ã˜Â¬Ã˜Â² {booking.Number} ({customer.FullName})", booking.IsSample);
        }
        return booking;
    }

    private static decimal TrustedIndependentLinePrice(Booking? existing, Product product, BookingLine line)
    {
        // Existing rows retain their persisted historical amount. New rows always use the
        // current rental catalog amount; the draft amount is only checked for tampering.
        var historical = existing?.Items.FirstOrDefault(x => x.ProductId == product.Id)?.Price;
        var trusted = Money.Round(historical ?? product.RentalPrice);
        if (Money.Round(line.Price) != trusted)
            throw new RuleException("Booking item prices are fixed by the rental catalog and cannot be changed.");
        return trusted;
    }

    private static List<BookingComposition> NormalizeCompositions(IDataSession s,
        IReadOnlyCollection<BookingComposition> submitted, Booking? existing)
    {
        var saved = existing is { OutfitSnapshots.Count: > 0 }
            ? BookingCompositionDraftMapper.FromSavedBooking(existing).ToDictionary(x => x.OutfitId)
            : new Dictionary<int, BookingComposition>();
        var outfits = s.All<ReadyMadeOutfit>().ToDictionary(x => x.Id);
        var products = s.All<Product>().ToDictionary(x => x.Id);

        return submitted.Select(request =>
        {
            BookingComposition basis;
            if (saved.TryGetValue(request.OutfitId, out var historical))
            {
                basis = historical;
            }
            else
            {
                if (!outfits.TryGetValue(request.OutfitId, out var outfit) || !outfit.IsActive)
                    throw new RuleException("The selected ready-made outfit is unavailable.");
                var components = outfit.Components.OrderBy(x => x.DisplayOrder).Select(component =>
                {
                    if (!products.TryGetValue(component.ProductId, out var product))
                        throw new RuleException("A ready-made outfit component is unavailable.");
                    return new BookingOutfitComponent(component.Id, ProductSnapshot(product), component.IsRequired);
                }).ToList();
                if (components.Count == 0) throw new RuleException("A ready-made outfit must contain at least one component.");
                var originalPrice = outfit.PricingMode == OutfitPricingMode.Fixed
                    ? outfit.FixedPrice ?? 0m
                    : components.Sum(x => x.OriginalProduct.RentalPrice);
                basis = new BookingComposition
                {
                    OutfitId = outfit.Id,
                    OutfitName = outfit.Name,
                    PricingMode = outfit.PricingMode,
                    OriginalConfiguredPrice = Money.Round(originalPrice),
                    OriginalComponents = components
                };
            }

            if (request.OutfitName != basis.OutfitName || request.PricingMode != basis.PricingMode ||
                request.OriginalConfiguredPrice != basis.OriginalConfiguredPrice ||
                request.OriginalComponents.Count != basis.OriginalComponents.Count ||
                request.OriginalComponents.Any(component =>
                    !basis.OriginalComponents.Contains(component)))
                throw new RuleException("The ready-made outfit price or configuration was changed in the booking request.");
            if (!saved.ContainsKey(request.OutfitId) && request.AdditionalProducts.Count > 0)
                throw new RuleException("New ready-made outfit bookings must use the outfit's predefined components.");

            var replacementIds = request.Replacements.ToDictionary(x => x.OriginalComponentId, x => x.Product.ProductId);
            var replacements = replacementIds.Select(pair =>
            {
                return new BookingComponentReplacement(pair.Key, ResolveProduct(pair.Value));
            }).ToList();
            var additions = request.AdditionalProducts.Select(x =>
            {
                return new BookingAdditionalProduct(ResolveProduct(x.Product.ProductId));
            }).ToList();

            BookingProductSnapshot ResolveProduct(int productId)
            {
                // Existing booking snapshots are the trusted source for products already
                // attached to that booking; newly selected products use the live catalog.
                var historicalItem = existing?.Items.FirstOrDefault(i =>
                    i.OutfitIdSnapshot == request.OutfitId && i.ProductId == productId);
                if (historicalItem is not null)
                    return new BookingProductSnapshot(historicalItem.ProductId, historicalItem.ProductCodeSnapshot,
                        historicalItem.ProductNameSnapshot, historicalItem.RentalPriceSnapshot,
                        historicalItem.ProductCategorySnapshot, historicalItem.ProductKindSnapshot,
                        historicalItem.ProductSizeSnapshot, historicalItem.ProductColorSnapshot);
                if (!products.TryGetValue(productId, out var product))
                    throw new RuleException("The selected rental product is unavailable.");
                return ProductSnapshot(product);
            }
            var normalized = new BookingComposition
            {
                OutfitId = basis.OutfitId,
                OutfitName = basis.OutfitName,
                PricingMode = basis.PricingMode,
                OriginalConfiguredPrice = basis.OriginalConfiguredPrice,
                Units = request.Units,
                OriginalComponents = basis.OriginalComponents,
                Replacements = replacements,
                RemovedOptionalComponentIds = request.RemovedOptionalComponentIds.ToList(),
                AdditionalProducts = additions
            };
            _ = BookingCompositionPricing.Calculate(normalized);
            return normalized;
        }).ToList();
    }

    private static BookingProductSnapshot ProductSnapshot(Product product) => new(
        product.Id, product.Code, product.Name, product.RentalPrice, product.Category,
        product.Kind, product.Size, product.Color);

    private static bool MatchesSnapshot(
        BookingComposition composition, BookingOutfitSnapshot expected,
        BookingOutfitSnapshot? saved, IReadOnlyCollection<BookingItem> items)
    {
        if (saved is null || saved.OutfitNameSnapshot != expected.OutfitNameSnapshot ||
            saved.PricingModeSnapshot != expected.PricingModeSnapshot ||
            saved.Units != expected.Units ||
            saved.OriginalConfiguredPrice != expected.OriginalConfiguredPrice ||
            saved.FinalPrice != expected.FinalPrice || saved.Components.Count != expected.Components.Count)
            return false;
        if (expected.Components.Any(x => x.ComponentIdSnapshot is null) || saved.Components.Any(x => x.ComponentIdSnapshot is null))
            return false;
        var expectedById = expected.Components.ToDictionary(x => x.ComponentIdSnapshot!.Value);
        var savedById = saved.Components.ToDictionary(x => x.ComponentIdSnapshot!.Value);
        foreach (var (componentId, e) in expectedById)
        {
            if (!savedById.TryGetValue(componentId, out var a) ||
                e.OriginalProductIdSnapshot != a.OriginalProductIdSnapshot ||
                e.OriginalProductNameSnapshot != a.OriginalProductNameSnapshot ||
                e.OriginalProductCodeSnapshot != a.OriginalProductCodeSnapshot ||
                e.OriginalProductCategorySnapshot != a.OriginalProductCategorySnapshot ||
                e.OriginalProductKindSnapshot != a.OriginalProductKindSnapshot ||
                e.OriginalProductSizeSnapshot != a.OriginalProductSizeSnapshot ||
                e.OriginalProductColorSnapshot != a.OriginalProductColorSnapshot ||
                e.OriginalRentalPriceSnapshot != a.OriginalRentalPriceSnapshot ||
                e.IsRequiredSnapshot != a.IsRequiredSnapshot || e.Status != a.Status ||
                e.ReplacementProductIdSnapshot != a.ReplacementProductIdSnapshot ||
                e.ReplacementProductNameSnapshot != a.ReplacementProductNameSnapshot ||
                e.ReplacementProductCodeSnapshot != a.ReplacementProductCodeSnapshot ||
                e.ReplacementProductCategorySnapshot != a.ReplacementProductCategorySnapshot ||
                e.ReplacementProductKindSnapshot != a.ReplacementProductKindSnapshot ||
                e.ReplacementProductSizeSnapshot != a.ReplacementProductSizeSnapshot ||
                e.ReplacementProductColorSnapshot != a.ReplacementProductColorSnapshot ||
                e.ReplacementRentalPriceSnapshot != a.ReplacementRentalPriceSnapshot)
                return false;
            if (a.Status == BookingComponentSnapshotStatus.Removed)
            {
                if (a.BookingItemId is not null) return false;
            }
            else
            {
                var selectedProduct = a.ReplacementProductIdSnapshot ?? a.OriginalProductIdSnapshot;
                var linkedItem = a.BookingItemId is int itemId
                    ? items.SingleOrDefault(i => i.Id == itemId && i.ProductId == selectedProduct)
                    : null;
                if (linkedItem is null || linkedItem.OutfitIdSnapshot != composition.OutfitId ||
                    linkedItem.OutfitNameSnapshot != composition.OutfitName ||
                    linkedItem.RentalPriceSnapshot != (a.ReplacementRentalPriceSnapshot ?? a.OriginalRentalPriceSnapshot) ||
                    linkedItem.Price != Money.Round(a.ReplacementRentalPriceSnapshot ?? a.OriginalRentalPriceSnapshot) ||
                    linkedItem.IsAdditionalProductSnapshot ||
                    linkedItem.ProductNameSnapshot != (a.ReplacementProductIdSnapshot is null ? a.OriginalProductNameSnapshot : a.ReplacementProductNameSnapshot) ||
                    linkedItem.ProductCodeSnapshot != (a.ReplacementProductIdSnapshot is null ? a.OriginalProductCodeSnapshot : a.ReplacementProductCodeSnapshot) ||
                    linkedItem.ProductCategorySnapshot != (a.ReplacementProductIdSnapshot is null ? a.OriginalProductCategorySnapshot : a.ReplacementProductCategorySnapshot) ||
                    linkedItem.ProductKindSnapshot != (a.ReplacementProductKindSnapshot ?? a.OriginalProductKindSnapshot) ||
                    linkedItem.ProductSizeSnapshot != (a.ReplacementProductIdSnapshot is null ? a.OriginalProductSizeSnapshot : a.ReplacementProductSizeSnapshot) ||
                    linkedItem.ProductColorSnapshot != (a.ReplacementProductIdSnapshot is null ? a.OriginalProductColorSnapshot : a.ReplacementProductColorSnapshot))
                    return false;
            }
        }
        var outfitItems = items.Where(i => i.OutfitIdSnapshot == composition.OutfitId).ToList();
        var additions = outfitItems.Where(i => i.IsAdditionalProductSnapshot).ToList();
        if (additions.Count != composition.AdditionalProducts.Count ||
            outfitItems.Count != composition.OriginalComponents.Count(c =>
                !composition.RemovedOptionalComponentIds.Contains(c.ComponentId)) + additions.Count)
            return false;
        foreach (var addition in composition.AdditionalProducts)
        {
            var product = addition.Product;
            if (additions.Count(i => i.ProductId == product.ProductId &&
                i.ProductNameSnapshot == product.Name && i.ProductCodeSnapshot == product.Code &&
                i.ProductCategorySnapshot == product.Category && i.ProductKindSnapshot == product.Kind &&
                i.ProductSizeSnapshot == product.Size && i.ProductColorSnapshot == product.Color &&
                i.RentalPriceSnapshot == Money.Round(product.RentalPrice) &&
                i.Price == Money.Round(product.RentalPrice) && i.OutfitNameSnapshot == composition.OutfitName &&
                i.IsAdditionalProductSnapshot) != 1)
                return false;
        }
        return true;
    }

    public Task AddPaymentAsync(int bookingId, decimal amount, PaymentKind kind, PaymentMethod method, string note = "")
    { Authorization.Demand("ManagePayments"); return
        _store.WriteAsync(s =>
        {
            var b = s.Require<Booking>(bookingId, Missing);
            amount = Money.Round(amount);
            if (amount <= 0) throw new RuleException("Ø§ÙƒØªØ¨ Ù…Ø¨Ù„ØºÙ‹Ø§ Ø£ÙƒØ¨Ø± Ù…Ù† ØµÙØ±.");
            if (kind == PaymentKind.Refund)
            {
                if (amount > b.Collected) throw new RuleException($"Ù„Ø§ ÙŠÙ…ÙƒÙ† Ø±Ø¯ Ø£ÙƒØ«Ø± Ù…Ù† Ø§Ù„Ù…Ø¨Ù„Øº Ø§Ù„Ù…Ø­ØµÙ„ ({Ar.Money(b.Collected)}).");
            }
            else
            {
                if (b.Status == BookingStatus.Cancelled) throw new RuleException("Ø§Ù„Ø­Ø¬Ø² Ù…Ù„ØºÙ‰Ø› Ù„Ø§ ÙŠÙ…ÙƒÙ† ØªØ­ØµÙŠÙ„ Ù…Ø¨Ø§Ù„Øº Ø¹Ù„ÙŠÙ‡.");
                if (amount > b.Remaining) throw new RuleException($"Ø§Ù„Ù…Ø¨Ù„Øº Ø£ÙƒØ¨Ø± Ù…Ù† Ø§Ù„Ù…ØªØ¨Ù‚ÙŠ Ø¹Ù„Ù‰ Ø§Ù„Ø¹Ù…ÙŠÙ„ ({Ar.Money(b.Remaining)}).");
            }
            b.Payments.Add(new Payment { BookingId = b.Id, PaidAt = _clock.Now, Kind = kind, Method = method, Amount = amount, Note = note.Trim() });
            s.Log(_clock, ActivityKind.Payment, $"{Ar.Kind(kind)} {Ar.Money(amount)} â€” {b.Number} ({b.Customer?.FullName})", b.IsSample);
            return true;
        }); }

    public Task StartPreparingAsync(int id) { Authorization.Demand("ManageDelivery"); return MoveAsync(id, BookingStatus.Preparing, BookingStatus.Reserved); }

    public Task MarkReadyAsync(int id) { Authorization.Demand("ManageDelivery"); return _store.WriteAsync(s =>
    {
        var b = s.Require<Booking>(id, Missing);
        Expect(b, BookingStatus.Reserved, BookingStatus.Preparing);
        EnsureSuitsOnShelf(s, b, "ØªØ¬Ù‡ÙŠØ²");
        // "Ready" is the owner confirming that cleaning and alterations on these suits are done.
        foreach (var item in b.Items)
            if (item.Product is { Care: not CareState.None } p) p.Care = CareState.None;
        b.Status = BookingStatus.Ready;
        s.Log(_clock, ActivityKind.Booking, $"{b.Number} Ø¬Ø§Ù‡Ø² Ù„Ù„Ø§Ø³ØªÙ„Ø§Ù… ({b.Customer?.FullName})", b.IsSample);
        return true;
    }); }

    public Task DeliverAsync(int id) { Authorization.Demand("ConfirmDelivery"); return _store.WriteAsync(s =>
    {
        var b = s.Require<Booking>(id, Missing);
        Expect(b, BookingStatus.Ready);
        if (_clock.Today > b.ReturnDate)
            throw new RuleException("Ø§Ù†ØªÙ‡Øª ÙØªØ±Ø© Ù‡Ø°Ø§ Ø§Ù„Ø­Ø¬Ø². Ø¹Ø¯Ù‘Ù„ Ù…ÙˆØ¹Ø¯ Ø§Ù„Ø¥Ø±Ø¬Ø§Ø¹ Ù‚Ø¨Ù„ Ø§Ù„ØªØ³Ù„ÙŠÙ….");
        if (_clock.Today < b.PickupDate)
        {
            // Early hand-over is fine only if nobody else has the suit in between.
            var buffer = s.Settings().CleaningBufferDays;
            var all = s.All<Booking>();
            foreach (var item in b.Items)
            {
                var product = item.Product ?? s.Require<Product>(item.ProductId, "Ø§Ù„Ù…Ù†ØªØ¬ ØºÙŠØ± Ù…ÙˆØ¬ÙˆØ¯.");
                var remaining = Availability.QuantityFor(product, all, _clock.Today, b.ReturnDate, _clock.Today, buffer, b.Id);
                if (remaining.AvailableQuantity < item.Quantity)
                    throw new RuleException($"Ù„Ø§ ÙŠÙ…ÙƒÙ† Ø§Ù„ØªØ³Ù„ÙŠÙ… Ù…Ø¨ÙƒØ±Ù‹Ø§: Ø§Ù„ÙƒÙ…ÙŠØ© Ø§Ù„Ù…ØªØ§Ø­Ø© Ù…Ù† Â«{product.Name}Â» Ù„Ø§ ØªÙƒÙÙŠ Ø®Ù„Ø§Ù„ Ù‡Ø°Ù‡ Ø§Ù„ÙØªØ±Ø©.");
            }
        }
        EnsureSuitsOnShelf(s, b, "ØªØ³Ù„ÙŠÙ…");
        var dirty = b.Items.Select(i => i.Product).FirstOrDefault(p => p is { Care: not CareState.None });
        if (dirty is not null) throw new RuleException($"Â«{dirty.Name}Â» {Ar.Care(dirty.Care)}. Ø£Ù†Ù‡Ù ØªØ¬Ù‡ÙŠØ²Ù‡Ø§ Ù‚Ø¨Ù„ Ø§Ù„ØªØ³Ù„ÙŠÙ….");
        b.Status = BookingStatus.Delivered;
        b.DeliveredAt = _clock.Now;
        s.Log(_clock, ActivityKind.Delivery, $"ØªØ³Ù„ÙŠÙ… {b.Number} Ø¥Ù„Ù‰ {b.Customer?.FullName}", b.IsSample);
        return true;
    }); }

    /// <summary>Receives the suits back. Suits not listed in <paramref name="choices"/> go to cleaning.</summary>
    public Task ReturnAsync(int id, IReadOnlyCollection<ReturnChoice> choices, decimal extraCharge = 0, string extraNote = "")
    { Authorization.Demand("ConfirmReturn"); return
        _store.WriteAsync(s =>
        {
            var b = s.Require<Booking>(id, Missing);
            Expect(b, BookingStatus.Delivered);
            if (extraCharge < 0) throw new RuleException("Ø§Ù„Ù…Ø¨Ù„Øº Ø§Ù„Ø¥Ø¶Ø§ÙÙŠ Ù„Ø§ ÙŠÙ…ÙƒÙ† Ø£Ù† ÙŠÙƒÙˆÙ† Ø³Ø§Ù„Ø¨Ù‹Ø§.");
            var supplied = choices.GroupBy(c => c.ProductId).ToDictionary(g => g.Key, g => g.Single());
            foreach (var item in b.Items)
            {
                var choice = supplied.GetValueOrDefault(item.ProductId);
                if (choices.Count > 0 && choice is null) continue;
                var quantity = choice?.Quantity ?? (item.Quantity - item.ReturnedQuantity);
                if (quantity < 1 || quantity > item.Quantity - item.ReturnedQuantity)
                    throw new RuleException("Returned quantity is outside the outstanding quantity.");
                item.ReturnedQuantity += quantity;
                if (item.Product is { } p)
                {
                    if (b.StockDeducted && choice?.Care != CareState.Maintenance) p.Quantity += quantity;
                    if (b.StockDeducted && choice?.Care == CareState.Maintenance)
                    {
                        for (var unit = 0; unit < quantity; unit++)
                            s.Add(new DamagedItem { ProductId = p.Id, Product = p, DamagedAt = _clock.Now,
                                Reason = "Damage reported on booking return", Status = DamagedItemStatus.AwaitingRepair });
                    }
                    p.Care = choice?.Care ?? CareState.Cleaning;
                }
            }
            if (extraCharge > 0)
            {
                b.ExtraCharges = Money.Round(b.ExtraCharges + extraCharge);
                b.ExtraChargesNote = string.Join("ØŒ ", new[] { b.ExtraChargesNote, extraNote.Trim() }.Where(x => x.Length > 0));
            }
            var fullyReturned = b.Items.All(i => i.ReturnedQuantity == i.Quantity);
            b.Status = fullyReturned ? BookingStatus.Returned : BookingStatus.Delivered;
            if (fullyReturned) b.ReturnedAt = _clock.Now;
            s.Log(_clock, ActivityKind.Return, $"Ø§Ø³ØªØ±Ø¬Ø§Ø¹ {b.Number} Ù…Ù† {b.Customer?.FullName}", b.IsSample);
            return true;
        }); }

    public Task CancelAsync(int id, string reason, decimal refund = 0, PaymentMethod refundMethod = PaymentMethod.Cash)
    { Authorization.Demand("CancelBooking"); return
        _store.WriteAsync(s =>
        {
            var b = s.Require<Booking>(id, Missing);
            Expect(b, BookingStatus.Reserved, BookingStatus.Preparing, BookingStatus.Ready);
            if (string.IsNullOrWhiteSpace(reason)) throw new RuleException("Ø§ÙƒØªØ¨ Ø³Ø¨Ø¨ Ø§Ù„Ø¥Ù„ØºØ§Ø¡.");
            refund = Money.Round(refund);
            if (refund < 0 || refund > b.Collected)
                throw new RuleException($"Ø§Ù„Ù…Ø¨Ù„Øº Ø§Ù„Ù…Ø±Ø¯ÙˆØ¯ ÙŠØ¬Ø¨ Ø£Ù† ÙŠÙƒÙˆÙ† Ø¨ÙŠÙ† ØµÙØ± Ùˆ{Ar.Money(b.Collected)}.");
            if (refund > 0)
                b.Payments.Add(new Payment { BookingId = b.Id, PaidAt = _clock.Now, Kind = PaymentKind.Refund, Method = refundMethod, Amount = refund, Note = "Ø±Ø¯ Ø¹Ù†Ø¯ Ø§Ù„Ø¥Ù„ØºØ§Ø¡" });
            if (b.StockDeducted)
            {
                foreach (var item in b.Items)
                    s.Require<Product>(item.ProductId, "Product not found.").Quantity += item.Quantity - item.ReturnedQuantity;
                b.StockDeducted = false;
            }
            b.Status = BookingStatus.Cancelled;
            b.CancelReason = reason.Trim();
            b.CancelledAt = _clock.Now;
            s.Log(_clock, ActivityKind.Cancellation, $"Ø¥Ù„ØºØ§Ø¡ {b.Number} ({b.Customer?.FullName}): {b.CancelReason}", b.IsSample);
            return true;
        }); }

    private Task MoveAsync(int id, BookingStatus to, params BookingStatus[] from) => _store.WriteAsync(s =>
    {
        var b = s.Require<Booking>(id, Missing);
        Expect(b, from);
        b.Status = to;
        s.Log(_clock, ActivityKind.Booking, $"{b.Number}: {Ar.Status(to)} ({b.Customer?.FullName})", b.IsSample);
        return true;
    });

    private static void Expect(Booking b, params BookingStatus[] allowed)
    {
        if (!allowed.Contains(b.Status))
            throw new RuleException($"Ù„Ø§ ÙŠÙ…ÙƒÙ† ØªÙ†ÙÙŠØ° Ù‡Ø°Ù‡ Ø§Ù„Ø®Ø·ÙˆØ© ÙˆØ§Ù„Ø­Ø¬Ø² ÙÙŠ Ø­Ø§Ù„Ø© Â«{Ar.Status(b.Status)}Â».");
    }

    private static void EnsureSuitsOnShelf(IDataSession s, Booking b, string action)
    {
        var all = s.All<Booking>();
        foreach (var item in b.Items)
        {
            var holder = all.FirstOrDefault(o => o.Id != b.Id && o.Status == BookingStatus.Delivered && o.Items.Any(i => i.ProductId == item.ProductId));
            if (holder is not null)
                throw new RuleException($"Ù„Ø§ ÙŠÙ…ÙƒÙ† {action} Ø§Ù„Ø­Ø¬Ø²: Â«{item.Product?.Name}Â» Ù…Ø§ Ø²Ø§Ù„Øª Ù…Ø¹ {holder.Customer?.FullName} ({holder.Number}).");
        }
    }
}
