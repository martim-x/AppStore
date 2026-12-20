using System;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using AppStore.Core.Data;
using Project.ViewModels;

namespace Project.Views
{
    public partial class AddEditWindow : Window
    {
        private readonly IServiceProvider _services;

        public AddEditWindow(IServiceProvider services)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
            InitializeComponent();

            var repository = _services.GetRequiredService<IRepository>();
            var vm = new AddEditAppViewModel(repository);
            vm.OnSaved = () =>
            {
                DialogResult = true;
                Close();
            };
            vm.OnCancelled = () =>
            {
                DialogResult = false;
                Close();
            };
            // Удаление из формы правки (REPORT-010): подтверждение и закрытие.
            vm.OnDeleted = () =>
            {
                var confirm = new ConfirmDialog(
                    (string)Application.Current.Resources["DeleteConfirmTitle"],
                    (string)Application.Current.Resources["DeleteConfirmMsg"],
                    (string)Application.Current.Resources["DeleteBtn"],
                    isDanger: true
                )
                { Owner = this };

                confirm.ShowDialog();

                if (confirm.DialogResult == true)
                {
                    DialogResult = true;
                    Close();
                }
            };
            DataContext = vm;
            var fields = new FormFields();
            fields.AddBoundFields(this);
            vm.ValidateForm = fields.Validate;
            Title = "Add New App";
        }

        public void Initialize(App existing)
        {
            if (DataContext is AddEditAppViewModel vm)
            {
                vm.LoadExisting(existing);
                Title = existing != null ? "Edit App" : "Add New App";
            }
        }
    }
}