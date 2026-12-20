using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Project.Services;

namespace Project.Views
{
    public partial class LoginWindow : Window
    {
        private readonly IAuthService _auth;
        private bool _registerMode;
        private readonly FormFields _fields = new();

        public LoginWindow(IAuthService auth)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
            InitializeComponent();
            _fields.Add(LoginBox, () => ValidationService.Check(_registerMode ? "RegisterLogin" : "Login", LoginBox.Text), LoginFieldBorder);
            _fields.Add(PassBox, () => ValidationService.Check(_registerMode ? "NewPassword" : "Password", PassBox.Password), PassFieldBorder);
            _fields.Add(ConfirmBox, () => ValidationService.Check("Confirm", ConfirmBox.Password, PassBox.Password), ConfirmFieldBorder);
            PassBox.PasswordChanged += (_, _) =>
            {
                if (_registerMode && ConfirmBox.Password.Length > 0) _fields.Recheck(ConfirmBox);
            };
            LoginBox.Focus();
        }

        private void OnSignIn(object sender, RoutedEventArgs e) => TryLogin();

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                TryLogin();
        }

        private void TryLogin()
        {
            ErrorBorder.Visibility = Visibility.Collapsed;
            if (!_fields.Validate()) return;
            var login = LoginBox.Text.Trim();
            var password = PassBox.Password;

            if (_registerMode)
            {
                TryRegister(login, password);
                return;
            }

            var user = _auth.Login(login, password);

            if (user != null)
            {
                DialogResult = true;
                Close();
            }
            else
            {
                ShowError("LoginError");
            }
        }

        /// <summary>
        /// Самостоятельная регистрация обычного пользователя (APP-002).
        /// При успехе сессия открывается сразу, окно закрывается с DialogResult = true.
        /// </summary>
        private void TryRegister(string login, string password)
        {
            var result = _auth.Register(login, password);

            if (result.Success)
            {
                DialogResult = true;
                Close();
                return;
            }

            if (result.ErrorKey == "RegisterErrorLoginTaken")
                _fields.Reject(LoginBox, result.ErrorKey);
            else ShowError(result.ErrorKey ?? "LoginError");
        }

        /// <summary>Показать локализованное сообщение об ошибке и подсветить поля.</summary>
        private void ShowError(string resourceKey)
        {
            ErrorText.Text = Localized(resourceKey);
            ErrorBorder.Visibility = Visibility.Visible;

            PassBox.Clear();
            _fields.Reject(PassBox, resourceKey);
        }

        private static string Localized(string resourceKey) =>
            Application.Current.Resources[resourceKey] as string ?? resourceKey;

        private void OnToggleMode(object sender, RoutedEventArgs e)
        {
            _registerMode = !_registerMode;
            ApplyMode();
        }

        /// <summary>Переключить окно между входом и регистрацией.</summary>
        private void ApplyMode()
        {
            SubtitleText.Text = Localized(_registerMode ? "RegisterTitle" : "LoginSubtitle");
            SubmitText.Text = Localized(_registerMode ? "Register" : "SignIn");
            ToggleModeText.Text = Localized(_registerMode ? "HaveAccount" : "NoAccount");

            ConfirmPanel.Visibility = _registerMode ? Visibility.Visible : Visibility.Collapsed;

            ErrorBorder.Visibility = Visibility.Collapsed;
            PassBox.Clear();
            ConfirmBox.Clear();

            PassBox.Focus();
            _fields.Reset();
        }

        private void OnFieldFocus(object sender, RoutedEventArgs e)
        {
            ErrorBorder.Visibility = Visibility.Collapsed;
        }


    }
}
