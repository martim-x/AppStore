using System;
using System.Windows;
using System.Windows.Documents;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Project.Views
{
    public partial class ConfirmDialog : Window
    {
        public ConfirmDialog(
            string title,
            string message,
            string confirmLabel,
            bool isDanger = false,
            bool showCancel = true
        )
        {
            InitializeComponent();
            TitleText.Text = title;
            MessageText.Text = message;
            ConfirmBtn.Content = confirmLabel;
            CancelBtn.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;
            FooterButtons.Columns = showCancel ? 2 : 1;
            if (!showCancel) ConfirmBtn.Margin = new Thickness(0);
            ConfirmBtn.Background = new SolidColorBrush(
                isDanger ? Color.FromRgb(255, 59, 48) : Color.FromRgb(0, 114, 247)
            );
        }

        public void SetEmphasizedMessage(string template, string appName, string price = "", string? footer = null)
        {
            MessageText.Inlines.Clear();
            foreach (var part in Regex.Split(template, @"(\{[01]\})"))
            {
                var run = new Run(part switch { "{0}" => appName, "{1}" => price, _ => part });
                if (part is "{0}" or "{1}")
                    run.SetResourceReference(TextElement.ForegroundProperty, "TitleTextBrush");
                MessageText.Inlines.Add(run);
            }
            if (!string.IsNullOrEmpty(footer))
            {
                MessageText.Inlines.Add(new LineBreak());
                MessageText.Inlines.Add(new Run(footer));
            }
        }

        private void OnConfirm(object s, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void OnCancel(object s, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
