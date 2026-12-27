using System;
using System.Windows;
using Project.Services;
using Project.ViewModels;

namespace Project.Views;

public partial class ChangePasswordWindow : Window
{
    private readonly ProfileViewModel _vm;
    private readonly FormFields _fields = new();

    public ChangePasswordWindow(ProfileViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        _fields.Add(OldPasswordBox, () => ValidationService.Check("Password", OldPasswordBox.Password), OldPwBorder);
        _fields.Add(NewPasswordBox, () => ValidationService.Check("NewPassword", NewPasswordBox.Password), NewPwBorder);
        Loaded += (_, _) => OldPasswordBox.Focus();
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        if (!_fields.Validate()) return;

        var errorKey = _vm.ChangePassword(OldPasswordBox.Password, NewPasswordBox.Password);
        if (errorKey == null)
        {
            DialogResult = true;
            return;
        }

        if (errorKey == "FieldOldPassword")
            _fields.Reject(OldPasswordBox, errorKey);
        ErrorText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, errorKey);
        ErrorText.Visibility = Visibility.Visible;
    }

    protected override void OnClosed(EventArgs e)
    {
        OldPasswordBox.Clear();
        NewPasswordBox.Clear();
        base.OnClosed(e);
    }
}
