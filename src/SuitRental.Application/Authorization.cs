using System.Security.Cryptography;
using System.Text.Json;
using SuitRental.Domain;

namespace SuitRental.Application;

/// <summary>Extensible operation keys. Viewing a module is always separate from changing it.</summary>
public static class PermissionCatalog
{
    public static readonly IReadOnlyDictionary<string, string[]> Sections = new Dictionary<string, string[]>
    {
        ["الحجوزات"] = ["ViewBookings", "CreateBooking", "EditBooking", "CancelBooking", "ManageDelivery", "ConfirmDelivery", "ConfirmReturn", "ManagePayments"],
        ["العملاء والمقاسات"] = ["ViewCustomers", "AddCustomer", "EditCustomer", "DeleteCustomer", "ViewMeasurements", "EditMeasurements"],
        ["المخزون"] = ["ViewInventory", "AddClothing", "EditClothing", "DeleteClothing", "ManageItemStatus"],
        ["الجرد"] = ["ViewStocktake", "PerformStocktake"],
        ["المبيعات"] = ["ViewSalesHistory", "CreateSalesInvoice", "ApplyDiscount", "VoidSale"],
        ["التقارير والمالية"] = ["ViewDashboard", "ViewReports", "ViewAnalytics", "ViewOutstandingBalances", "ViewFinancialInformation"],
        ["الإدارة"] = ["ManageSettings", "ViewOutfits", "ManageOutfits"]
    };
    public static IEnumerable<string> All => Sections.Values.SelectMany(x => x).Distinct();
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["ViewBookings"]="عرض الحجوزات", ["CreateBooking"]="إنشاء حجز", ["EditBooking"]="تعديل حجز", ["CancelBooking"]="إلغاء حجز",
        ["ManageDelivery"]="إدارة التسليم والاسترجاع", ["ConfirmDelivery"]="تأكيد التسليم", ["ConfirmReturn"]="تأكيد الاسترجاع", ["ManagePayments"]="إدارة المدفوعات",
        ["ViewCustomers"]="عرض العملاء", ["AddCustomer"]="إضافة عميل", ["EditCustomer"]="تعديل بيانات العميل", ["DeleteCustomer"]="حذف عميل", ["ViewMeasurements"]="عرض المقاسات", ["EditMeasurements"]="تعديل المقاسات",
        ["ViewInventory"]="عرض المخزون", ["AddClothing"]="إضافة قطعة", ["EditClothing"]="تعديل قطعة", ["DeleteClothing"]="حذف قطعة", ["ManageItemStatus"]="إدارة حالة القطع",
        ["ViewStocktake"]="عرض الجرد", ["PerformStocktake"]="تنفيذ الجرد واعتماده",
        ["ViewSalesHistory"]="عرض سجل المبيعات", ["CreateSalesInvoice"]="إنشاء فاتورة بيع", ["ApplyDiscount"]="تطبيق خصم", ["VoidSale"]="إلغاء فاتورة",
        ["ViewDashboard"]="عرض لوحة المعلومات", ["ViewReports"]="عرض التقارير", ["ViewAnalytics"]="عرض التحليلات", ["ViewOutstandingBalances"]="عرض أرصدة العملاء", ["ViewFinancialInformation"]="عرض المعلومات المالية",
        ["ManageSettings"]="إدارة الإعدادات", ["ViewOutfits"]="عرض الأطقم الجاهزة", ["ManageOutfits"]="إدارة الأطقم الجاهزة"
    };
}

/// <summary>Session principal and centralized service-layer authorization. Owner bypass is unconditional.</summary>
public static class Authorization
{
    private static Employee? _current;
    public static Employee? Current => Volatile.Read(ref _current);
    public static bool IsOwner => Current is { IsOwner: true, IsActive: true };
    public static bool Allows(string permission) =>
        Current is { IsOwner: true, IsActive: true } ||
        Current is { IsOwner: false, IsActive: true } user && ReadPermissions(user).Contains(permission);
    public static void Demand(string permission)
    {
        if (!Allows(permission)) throw new RuleException("ليس لديك صلاحية لتنفيذ هذه العملية.");
    }
    public static void SignIn(Employee employee)
    {
        if (!employee.IsActive) throw new RuleException("هذا الحساب موقوف. تواصل مع المالك.");
        Volatile.Write(ref _current, employee);
    }
    public static void Refresh(Employee employee) { if (Current?.Id == employee.Id) Volatile.Write(ref _current, employee); }
    public static void SignOut() => Volatile.Write(ref _current, null);
    public static HashSet<string> ReadPermissions(Employee employee)
    {
        try { return JsonSerializer.Deserialize<HashSet<string>>(employee.PermissionsJson) ?? new(); }
        catch (JsonException) { return new(); }
    }
    public static string WritePermissions(IEnumerable<string> keys) => JsonSerializer.Serialize(keys.Where(PermissionCatalog.All.Contains).Distinct().ToArray());
}

public static class PasswordHasher
{
    public static string Hash(string password)
    {
        if (password.Length < 8) throw new RuleException("كلمة المرور يجب ألا تقل عن 8 أحرف.");
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);
        return Convert.ToBase64String(salt) + "." + Convert.ToBase64String(hash);
    }
    public static bool Verify(string password, string encoded)
    {
        try
        {
            var parts = encoded.Split('.');
            var hash = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[0]), 210_000, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(hash, Convert.FromBase64String(parts[1]));
        }
        catch (Exception e) when (e is FormatException or IndexOutOfRangeException) { return false; }
    }
}

public sealed class EmployeeService(IDataStore store, IClock clock)
{
    public Task<bool> HasOwnerAsync() => store.ReadAsync(s => s.All<Employee>().Any(e => e.IsOwner));
    public Task<Employee?> SignInAsync(string username, string password) => store.ReadAsync(s =>
    {
        var employee = s.All<Employee>().FirstOrDefault(e => string.Equals(e.Username, username.Trim(), StringComparison.OrdinalIgnoreCase));
        return employee is not null && employee.IsActive && PasswordHasher.Verify(password, employee.PasswordHash) ? employee : null;
    });
    public Task<Employee> CreateOwnerAsync(string name, string username, string password) => store.WriteAsync(s =>
    {
        if (s.All<Employee>().Any(e => e.IsOwner)) throw new RuleException("تم إعداد حساب المالك بالفعل.");
        ValidateIdentity(s, name, username, 0);
        var owner = new Employee { FullName=name.Trim(), Username=username.Trim(), PasswordHash=PasswordHasher.Hash(password), IsOwner=true, IsActive=true, PermissionsJson=Authorization.WritePermissions(PermissionCatalog.All), CreatedAt=clock.Now };
        s.Add(owner); return owner;
    });
    public Task<List<Employee>> ListAsync() { DemandOwner(); return store.ReadAsync(s => s.All<Employee>().OrderBy(e => e.IsOwner ? 0 : 1).ThenBy(e => e.FullName).ToList()); }
    public Task<PagedResult<Employee>> ListPageAsync(string? search, int page, int pageSize = 25)
    {
        DemandOwner();
        var terms = Input.Searchable(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return store.ReadPageAsync(s =>
        {
            var query = s.Query<Employee>();
            foreach (var term in terms)
                query = query.Where(e => Input.Searchable(e.FullName).Contains(term) || Input.Searchable(e.Username).Contains(term));
            return query.OrderBy(e => e.IsOwner ? 0 : 1).ThenBy(e => e.FullName).ThenBy(e => e.Id);
        }, page, pageSize);
    }
    public Task SaveAsync(int id, string name, string username, string? password, bool active, IEnumerable<string> permissions) => store.WriteAsync(s =>
    {
        DemandOwner();
        var employee = id == 0 ? new Employee { CreatedAt=clock.Now } : s.Require<Employee>(id, "الموظف غير موجود.");
        if (employee.IsOwner) throw new RuleException("لا يمكن تعديل حساب المالك من هذه الشاشة.");
        ValidateIdentity(s, name, username, id);
        if (id == 0 && string.IsNullOrWhiteSpace(password)) throw new RuleException("اكتب كلمة مرور للموظف.");
        var selectedPermissions = permissions.Where(PermissionCatalog.All.Contains).Distinct().ToArray();
        if (!selectedPermissions.Any(p => p.StartsWith("View", StringComparison.Ordinal))) throw new RuleException("امنح الموظف صلاحية عرض صفحة واحدة على الأقل.");
        employee.FullName=name.Trim(); employee.Username=username.Trim(); employee.IsActive=active;
        if (!string.IsNullOrWhiteSpace(password)) employee.PasswordHash=PasswordHasher.Hash(password);
        employee.PermissionsJson=Authorization.WritePermissions(selectedPermissions);
        if (id == 0) s.Add(employee);
        Authorization.Refresh(employee); return true;
    });
    public Task SetPasswordAsync(int id, string password) => store.WriteAsync(s =>
    {
        DemandOwner();
        var e=s.Require<Employee>(id,"الموظف غير موجود."); if(e.IsOwner) throw new RuleException("لا يمكن تغيير كلمة مرور المالك من هذه الشاشة.");
        if (Authorization.Current?.Id == id) throw new RuleException("لا يمكنك تغيير كلمة مرور حسابك من هذه الشاشة.");
        e.PasswordHash=PasswordHasher.Hash(password); return true;
    });
    public Task SetActiveAsync(int id, bool active) => store.WriteAsync(s =>
    {
        DemandOwner();
        var e=s.Require<Employee>(id,"الموظف غير موجود.");
        if(e.IsOwner || Authorization.Current?.Id == e.Id) throw new RuleException("لا يمكن إيقاف حساب المالك أو الحساب المستخدم حالياً.");
        e.IsActive=active; return true;
    });
    private static void ValidateIdentity(IDataSession s,string name,string username,int id)
    {
        if(string.IsNullOrWhiteSpace(name) || name.Trim().Length < 2) throw new RuleException("اكتب الاسم الكامل.");
        if(string.IsNullOrWhiteSpace(username) || username.Trim().Length < 3) throw new RuleException("اسم المستخدم يجب ألا يقل عن 3 أحرف.");
        if(s.All<Employee>().Any(e=>e.Id!=id && string.Equals(e.Username,username.Trim(),StringComparison.OrdinalIgnoreCase))) throw new RuleException("اسم المستخدم مستخدم بالفعل.");
    }
    private static void DemandOwner() => Authorization.Demand("ManageEmployees");
}
