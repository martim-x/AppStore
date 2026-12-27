using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using AppStore.Core.Data;
using AppStore.Core.Services;
using Project.Services;
using Project.ViewModels;

namespace Project.Views
{
    public partial class ProfilePopup : Window
    {
        private readonly IServiceProvider _services;
        public bool LoggedOut { get; private set; }

        public ProfilePopup(IServiceProvider services)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
            InitializeComponent();
        }

        public void Initialize(Window owner)
        {
            var auth = _services.GetRequiredService<IAuthService>();

            Owner = owner;
            MaxHeight = SystemParameters.WorkArea.Height - 32;
            var user = auth.CurrentUser!;
            AvatarLetter.Text = user.AvatarLetter;
            LoginText.Text = user.Login;
            Loaded += async (_, _) =>
            {
                try
                {
                    var balance = await _services.GetRequiredService<IStoreLibraryService>().GetBalanceAsync();
                    if (balance.HasValue && auth.CurrentUser?.Id == user.Id)
                    {
                        BalanceText.Text = FormattableString.Invariant($"${balance.Value:F2}");
                        return;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Trace.TraceError("Balance lookup failed: {0}", ex.GetType().Name);
                }
                BalanceText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "WalletUnavailable");
            };

            AvatarBorder.Background = new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(user.AvatarColor));

            if (user.Role == UserRole.Admin)
            {
                RoleText.Text = "Admin";
                RoleBadge.Background = new SolidColorBrush(Color.FromRgb(255, 59, 48));
            }
            else
            {
                RoleText.Text = "User";
                RoleBadge.Background = new SolidColorBrush(Color.FromRgb(0, 114, 247));
            }

            var vm = _services.GetRequiredService<ProfileViewModel>();
            DataContext = vm;
            var profile = new FormFields();
            profile.AddBoundFields(this);
            vm.ValidateProfile = profile.Validate;

            // Позиционирование: WindowStartupLocation=CenterOwner в XAML —
            // окно настроек всплывает по центру главного окна
            // (решение автора 15.11.2026, REPORT-010).
        }

        private void OnLogout(object sender, RoutedEventArgs e)
        {
            LoggedOut = true;
            var auth = _services?.GetRequiredService<IAuthService>();
            auth?.Logout();
            Close();
        }

        /// <summary>
        /// Переключение языка из настроек профиля (APP-001).
        /// Команда живёт в MainViewModel — она же обновляет валюту и сохраняет выбор в профиль.
        /// </summary>
        private void OnLanguageClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not string lang)
                return;

            if (Owner is MainWindow main && main.DataContext is MainViewModel vm)
                vm.SwitchLanguageCommand.Execute(lang);
        }

        private void OnChangePassword(object sender, RoutedEventArgs e)
        {
            if (DataContext is ProfileViewModel vm)
                new ChangePasswordWindow(vm) { Owner = this }.ShowDialog();
        }
    }
}
