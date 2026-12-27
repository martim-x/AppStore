using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using AppStore.Core.Data;
using Project.ViewModels;

namespace Project.Views
{
    public partial class AddEditWindow : Window
    {
        private readonly AddEditAppViewModel _vm;

        public AddEditWindow(IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(services);
            _vm = services.GetRequiredService<AddEditAppViewModel>();
            InitializeComponent();

            var vm = _vm;
            vm.OnSaved = () => DialogResult = true;
            vm.OnCancelled = () =>
            {
                DialogResult = false;
                Close();
            };
            vm.ConfirmReplacement = () => new ConfirmDialog(
                (string)Application.Current.Resources["PackageReplaceTitle"],
                (string)Application.Current.Resources["PackageReplaceMessage"],
                (string)Application.Current.Resources["PackageReplaceConfirm"])
                { Owner = this }.ShowDialog() == true;
            DataContext = vm;
            var fields = new FormFields();
            fields.AddBoundFields(this);
            vm.ValidateForm = fields.Validate;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            SetResourceReference(TitleProperty, "AddApp");
        }

        public void Initialize(App? existing)
        {
            _vm.LoadExisting(existing);
            SetResourceReference(TitleProperty, existing == null ? "AddApp" : "EditApp");
        }

        private async void OnChooseZip(object sender, RoutedEventArgs e)
        {
            if (!_vm.CanChooseArchive) return;

            var dialog = new OpenFileDialog
            {
                Title = (string)FindResource("PackageChooseZip"),
                Filter = (string)FindResource("PackageZipFilter"),
                CheckFileExists = true,
                RestoreDirectory = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) == true)
                await _vm.SelectZipAsync(dialog.FileName);
        }

        private void OnClearZip(object sender, RoutedEventArgs e) => _vm.ClearZipSelection();

        private void OnZipDragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
            e.Effects = _vm.CanChooseArchive && GetDroppedZip(e) != null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private async void OnZipDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop, false)) return;
            var path = _vm.CanChooseArchive ? GetDroppedZip(e) : null;
            e.Effects = path != null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            if (path != null) await _vm.SelectZipAsync(path);
        }

        private static string? GetDroppedZip(DragEventArgs e) =>
            (e.AllowedEffects & DragDropEffects.Copy) != 0 &&
            e.Data.GetData(DataFormats.FileDrop, false) is string[] { Length: 1 } files &&
            string.Equals(Path.GetExtension(files[0]), ".zip", StringComparison.OrdinalIgnoreCase)
                ? files[0]
                : null;

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AddEditAppViewModel.ArchiveErrorKey))
            {
                SetError(ArchiveError, _vm.ArchiveErrorKey);
                if (_vm.ArchiveErrorKey is string key)
                    PackagePanel.SetResourceReference(ToolTipProperty, key);
                else
                    PackagePanel.ClearValue(ToolTipProperty);
            }
            else if (e.PropertyName == nameof(AddEditAppViewModel.SaveErrorKey))
            {
                SetError(SaveError, _vm.SaveErrorKey);
            }
        }

        private static void SetError(TextBlock target, string? resourceKey)
        {
            target.Visibility = resourceKey == null ? Visibility.Collapsed : Visibility.Visible;
            if (resourceKey == null)
                target.ClearValue(TextBlock.TextProperty);
            else
                target.SetResourceReference(TextBlock.TextProperty, resourceKey);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_vm.IsSaving) e.Cancel = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.CancelArchiveCheck();
            base.OnClosed(e);
        }
    }
}