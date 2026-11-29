using System.ComponentModel;
using System.Windows;
using SuitRental.Application;
using SuitRental.Domain;

namespace SuitRental.Desktop.Views;

public partial class LoginWindow : Window, INotifyPropertyChanged
{
    private readonly EmployeeService _employees;
    private bool _setup;
    private string _username = "", _fullName = "", _error = "";
    public LoginWindow(EmployeeService employees, bool setup)
    {
        InitializeComponent(); _employees=employees; _setup=setup; DataContext=this;
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Intro => _setup ? "أنشئ حساب المالك الأول للبدء. احتفظ ببيانات الدخول في مكان آمن." : "سجل الدخول بحساب الموظف لمتابعة العمل.";
    public string FullName { get=>_fullName; set { _fullName=value; Changed(nameof(FullName)); } }
    public string Username { get=>_username; set { _username=value; Changed(nameof(Username)); } }
    public string Error { get=>_error; set { _error=value; Changed(nameof(Error)); } }
    public string SubmitText => _setup ? "إنشاء حساب المالك" : "تسجيل الدخول";
    public Visibility SetupVisibility => _setup ? Visibility.Visible : Visibility.Collapsed;
    public Employee? SignedIn { get; private set; }
    public event Func<Employee, Task>? AuthenticationSucceeded;
    private async void OnSubmit(object sender, RoutedEventArgs e)
    {
        Error="";
        try
        {
            Employee? user;
            if (_setup)
            {
                if (Password.Password != ConfirmPassword.Password) throw new RuleException("كلمتا المرور غير متطابقتين.");
                user=await _employees.CreateOwnerAsync(FullName,Username,Password.Password);
                _setup=false;
                Changed(nameof(SetupVisibility)); Changed(nameof(SubmitText)); Changed(nameof(Intro));
            }
            else user=await _employees.SignInAsync(Username,Password.Password);
            if (user is null) throw new RuleException("اسم المستخدم أو كلمة المرور غير صحيحة، أو أن الحساب موقوف.");
            Authorization.SignIn(user);
            try
            {
                if (AuthenticationSucceeded is null) throw new InvalidOperationException("لم يتم إعداد انتقال نافذة تسجيل الدخول.");
                await AuthenticationSucceeded(user);
                SignedIn=user;
                DialogResult=true;
            }
            catch
            {
                Authorization.SignOut();
                SignedIn=null;
                throw;
            }
        }
        catch(RuleException ex) { Error=ex.Message; }
        catch(Exception ex) { Error="تعذر تسجيل الدخول: "+ex.Message; }
    }
    private void OnPasswordChanged(object sender, RoutedEventArgs e) { }
    private void Changed(string property)=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(property));
}
