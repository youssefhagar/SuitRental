using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.Views;

public partial class LoginWindow : Window, INotifyPropertyChanged
{
    private readonly EmployeeService _employees;
    private bool _setup;
    private bool _busy;
    private bool _showPassword;
    private bool _syncingPassword;
    private bool _isSuccess;
    private string _fullName = "";
    private string _username = "";
    private string _passwordText = "";
    private string _error = "";

    public LoginWindow(EmployeeService employees, bool setup)
    {
        _employees = employees;
        _setup = setup;
        InitializeComponent();
        DataContext = this;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Func<Employee, Task>? AuthenticationSucceeded;

    public string FullName { get => _fullName; set => Set(ref _fullName, value); }
    public string Username { get => _username; set => Set(ref _username, value); }
    public string PasswordText
    {
        get => _passwordText;
        set
        {
            if (_passwordText == value) return;
            _passwordText = value;
            Changed();
            if (_syncingPassword) return;
            _syncingPassword = true;
            Password.Password = value;
            _syncingPassword = false;
        }
    }
    public string Error { get => _error; private set { if (Set(ref _error, value)) Changed(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool IsSuccess => _isSuccess;
    public bool CanSubmit => !_busy;
    public bool IsBusy => _busy;
    public string Heading => _setup ? "إعداد حساب المالك" : "مرحباً بعودتك";
    public string SectionLabel => _setup ? "الإعداد الأول" : "تسجيل الدخول";
    public string Intro => _setup
        ? "أنشئ حساب المالك للبدء في استخدام نظام إدارة المحل."
        : "سجّل الدخول للمتابعة إلى نظام إدارة المحل.";
    public string SubmitText => _setup ? "إنشاء حساب المالك" : "تسجيل الدخول";
    public Visibility SetupVisibility => _setup ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PasswordBoxVisibility => _showPassword ? Visibility.Collapsed : Visibility.Visible;
    public Visibility VisiblePasswordVisibility => _showPassword ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SubmitTextVisibility => _busy ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LoadingVisibility => _busy ? Visibility.Visible : Visibility.Collapsed;
    public string PasswordToggleLabel => _showPassword ? "إخفاء" : "إظهار";
    public Employee? SignedIn { get; private set; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UsernameBox.Focus();
        Keyboard.Focus(UsernameBox);
    }

    private void OnUsernameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (string.IsNullOrWhiteSpace(Username)) { UsernameBox.Focus(); return; }
        FocusPassword();
    }

    private void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnSubmit(sender, new RoutedEventArgs());
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || sender != Password) return;
        _syncingPassword = true;
        _passwordText = Password.Password;
        VisiblePassword.Text = _passwordText;
        Changed(nameof(PasswordText));
        _syncingPassword = false;
    }

    private void OnVisiblePasswordChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingPassword || !_showPassword) return;
        _syncingPassword = true;
        _passwordText = VisiblePassword.Text;
        Password.Password = _passwordText;
        Changed(nameof(PasswordText));
        _syncingPassword = false;
    }

    private void OnTogglePassword(object sender, RoutedEventArgs e)
    {
        _showPassword = !_showPassword;
        Changed(nameof(PasswordBoxVisibility));
        Changed(nameof(VisiblePasswordVisibility));
        Changed(nameof(PasswordToggleLabel));
        FocusPassword();
    }

    private void FocusPassword()
    {
        if (_showPassword)
        {
            VisiblePassword.Focus();
            VisiblePassword.CaretIndex = VisiblePassword.Text.Length;
            Keyboard.Focus(VisiblePassword);
        }
        else
        {
            Password.Focus();
            Keyboard.Focus(Password);
        }
    }

    private async void OnSubmit(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _isSuccess = false;
        Changed(nameof(IsSuccess));
        Error = "";
        SetBusy(true);
        try
        {
            if (_setup)
            {
                if (string.IsNullOrWhiteSpace(FullName)) throw new RuleException("اكتب الاسم الكامل.");
                if (string.IsNullOrWhiteSpace(Username)) throw new RuleException("اكتب اسم المستخدم.");
                if (PasswordText != ConfirmPassword.Password) throw new RuleException("كلمتا المرور غير متطابقتين.");
                await _employees.CreateOwnerAsync(FullName, Username, PasswordText);
                _setup = false;
                Changed(nameof(SetupVisibility));
                Changed(nameof(Heading));
                Changed(nameof(SectionLabel));
                Changed(nameof(Intro));
                Changed(nameof(SubmitText));
                _isSuccess = true;
                Changed(nameof(IsSuccess));
                Error = "تم إنشاء حساب المالك. سجّل الدخول للمتابعة.";
                PasswordText = "";
                ConfirmPassword.Clear();
                UsernameBox.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(PasswordText))
                throw new RuleException("أدخل اسم المستخدم وكلمة المرور.");
            var employee = await _employees.SignInAsync(Username, PasswordText);
            if (employee is null) throw new RuleException("اسم المستخدم أو كلمة المرور غير صحيحة، أو أن الحساب موقوف.");

            Authorization.SignIn(employee);
            try
            {
                if (AuthenticationSucceeded is null) throw new InvalidOperationException("تعذر فتح النافذة الرئيسية.");
                await AuthenticationSucceeded.Invoke(employee);
                SignedIn = employee;
                DialogResult = true;
            }
            catch
            {
                Authorization.SignOut();
                throw;
            }
        }
        catch (RuleException ex)
        {
            Error = ex.Message;
        }
        catch (Exception ex)
        {
            Error = $"تعذر إكمال العملية. {ex.Message}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        Changed(nameof(IsBusy));
        Changed(nameof(CanSubmit));
        Changed(nameof(SubmitTextVisibility));
        Changed(nameof(LoadingVisibility));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(property);
        return true;
    }

    private void Changed([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
