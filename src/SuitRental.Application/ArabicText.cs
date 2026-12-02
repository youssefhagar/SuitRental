using System.Globalization;
using System.Text;
using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>Arabic wording and formatting, kept in one place so screens and reports agree.</summary>
public static class Ar
{
    private static readonly string[] Months =
        { "يناير", "فبراير", "مارس", "أبريل", "مايو", "يونيو", "يوليو", "أغسطس", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

    private static readonly string[] Days =
        { "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };

    public static string Money(decimal value) => $"{Number(value)} ج.م";

    public static string Number(decimal value) => value.ToString("#,##0.##", CultureInfo.InvariantCulture);

    public static string Date(DateOnly d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    public static string Date(DateTime d) => Date(DateOnly.FromDateTime(d));
    public static string LongDate(DateOnly d) => $"{Days[(int)d.DayOfWeek]}، {Date(d)}";
    public static string DayName(DayOfWeek day) => Days[(int)day];
    public static string MonthName(int month) => Months[month - 1];

    public static string DateTimeText(DateTime d) =>
        $"{Date(d)}، {(d.Hour % 12 == 0 ? 12 : d.Hour % 12)}:{d.Minute:00} {(d.Hour < 12 ? "ص" : "م")}";

    public static string Relative(DateOnly date, DateOnly today)
    {
        int diff = date.DayNumber - today.DayNumber;
        return diff switch
        {
            0 => "اليوم",
            1 => "غدًا",
            -1 => "أمس",
            2 => "بعد يومين",
            -2 => "منذ يومين",
            > 2 and <= 10 => $"بعد {diff} أيام",
            > 10 => $"بعد {diff} يومًا",
            >= -10 => $"منذ {-diff} أيام",
            _ => $"منذ {-diff} يومًا"
        };
    }

    public static string Status(BookingStatus s) => s switch
    {
        BookingStatus.Reserved => "محجوزة",
        BookingStatus.Preparing => "تحت التجهيز",
        BookingStatus.Ready => "جاهزة للاستلام",
        BookingStatus.Delivered => "تم التسليم",
        BookingStatus.Returned => "تم الاسترجاع",
        _ => "ملغاة"
    };

    public static string Status(Booking b, DateOnly today) =>
        b.IsLateReturn(today) ? "متأخرة في الإرجاع" :
        b.IsLatePickup(today) ? "متأخرة في الاستلام" : Status(b.Status);

    public static string Status(ProductStatus s) => s switch
    {
        ProductStatus.Available => "متاحة",
        ProductStatus.Reserved => "محجوزة",
        ProductStatus.Preparing => "تحت التجهيز",
        ProductStatus.Ready => "جاهزة للاستلام",
        ProductStatus.Rented => "مؤجرة",
        ProductStatus.Late => "متأخرة",
        ProductStatus.Cleaning => "تحتاج تنظيف",
        ProductStatus.Maintenance => "تحتاج صيانة",
        ProductStatus.Alteration => "تحتاج تعديل",
        ProductStatus.OutOfStock => "نفدت / مباعة",
        _ => "مؤرشفة"
    };

    public static string Care(CareState c) => c switch
    {
        CareState.Cleaning => "تحتاج تنظيف",
        CareState.Maintenance => "تحتاج صيانة",
        CareState.Alteration => "تحتاج تعديل",
        _ => "سليمة وجاهزة"
    };

    public static string Condition(ProductCondition c) => c switch
    {
        ProductCondition.New => "جديدة",
        ProductCondition.Excellent => "ممتازة",
        ProductCondition.Good => "جيدة",
        _ => "تحتاج عناية"
    };

    public static string Kind(ProductKind k) => k == ProductKind.Rental ? "قطعة للإيجار" : "منتج للبيع";

    public static string Kind(PaymentKind k) => k switch
    {
        PaymentKind.Deposit => "عربون",
        PaymentKind.Payment => "دفعة",
        _ => "رد مبلغ"
    };

    public static string Method(PaymentMethod m) => m switch
    {
        PaymentMethod.Cash => "نقدًا",
        PaymentMethod.Card => "بطاقة",
        PaymentMethod.Wallet => "محفظة إلكترونية",
        _ => "تحويل / إنستاباي"
    };

    public static string State(PaymentState p) => p switch
    {
        PaymentState.Paid => "مدفوع بالكامل",
        PaymentState.Partial => "مدفوع جزئيًا",
        _ => "غير مدفوع"
    };

    public static string Status(StocktakeStatus s) => s switch
    {
        StocktakeStatus.InProgress => "قيد الجرد",
        StocktakeStatus.Completed => "مكتمل ومعتمد",
        _ => "ملغي"
    };
}

/// <summary>Reads what people actually type: Arabic or Western digits and separators.</summary>
public static class Input
{
    public static string NormalizeDigits(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c >= '٠' && c <= '٩') sb.Append((char)('0' + c - '٠'));
            else if (c >= '۰' && c <= '۹') sb.Append((char)('0' + c - '۰'));
            else if (c == '٫') sb.Append('.');
            else if (c is '٬' or '‎' or '‏') continue;
            else sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Empty text is zero. Returns false for anything that is not a non-negative amount.</summary>
    public static bool TryAmount(string? text, out decimal value)
    {
        var t = NormalizeDigits(text).Replace(",", "");
        value = 0;
        if (t.Length == 0) return true;
        if (!decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)) return false;
        if (parsed > 100_000_000m) return false;
        value = Domain.Money.Round(parsed);
        return true;
    }

    public static decimal Amount(string? text, string field) =>
        TryAmount(text, out var v) ? v : throw new RuleException($"اكتب رقمًا صحيحًا في خانة «{field}».");

    public static int WholeNumber(string? text, string field)
    {
        var t = NormalizeDigits(text);
        if (t.Length == 0) return 0;
        return int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v <= 1_000_000
            ? v : throw new RuleException($"اكتب عددًا صحيحًا في خانة «{field}».");
    }

    /// <summary>Folds Arabic letter variants so a search for «احمد» also finds «أحمد».</summary>
    public static string Searchable(string? text)
    {
        var t = NormalizeDigits(text).ToLowerInvariant();
        var sb = new StringBuilder(t.Length);
        foreach (var c in t)
        {
            if (c is >= 'ً' and <= 'ْ' or 'ـ') continue;
            sb.Append(c switch { 'أ' or 'إ' or 'آ' => 'ا', 'ى' => 'ي', 'ة' => 'ه', _ => c });
        }
        return sb.ToString();
    }

    public static bool Matches(string? query, params string?[] fields)
    {
        var q = Searchable(query);
        if (q.Length == 0) return true;
        var haystack = Searchable(string.Join(" ", fields));
        return q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(haystack.Contains);
    }
}
