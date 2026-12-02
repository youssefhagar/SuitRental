namespace SuitRental.Domain;

/// <summary>Rental = one physical suit tracked on its own. Retail = stock sold by quantity.</summary>
public enum ProductKind { Rental, Retail }

public enum CareState { None, Cleaning, Maintenance, Alteration }

public enum ProductCondition { New, Excellent, Good, NeedsAttention }

public enum StocktakeStatus { InProgress, Completed, Cancelled }

/// <summary>Stored booking stage. "Late" is never stored; it is derived from the dates.</summary>
public enum BookingStatus { Reserved, Preparing, Ready, Delivered, Returned, Cancelled }

public enum PaymentKind { Deposit, Payment, Refund }

public enum PaymentMethod { Cash, Card, Wallet, Transfer }

public enum PaymentState { Unpaid, Partial, Paid }

/// <summary>What the shop sees for a product right now.</summary>
public enum ProductStatus { Available, Reserved, Preparing, Ready, Rented, Late, Cleaning, Maintenance, Alteration, OutOfStock, Archived }

public enum ActivityKind { Booking, Delivery, Return, Payment, Inventory, Customer, Sale, Cancellation, System }
