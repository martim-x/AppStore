using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Project.Services;

namespace Project.Views;

internal sealed class FormFields
{
    private readonly List<Field> _fields = new();

    public void Add(Control control, Func<string?> check, FrameworkElement? frame = null) =>
        _fields.Add(new Field(control, frame ?? control, check));

    // Only traverse the form's logical children, not controls inside templates.
    public void AddBoundFields(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is TextBox box)
            {
                if (box.IsReadOnly) continue;
                var path = box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path;
                if (path == null) continue;
                var name = path.Substring(path.LastIndexOf('.') + 1);
                Add(box, () => ValidationService.Check(name, box.Text));
            }
            else if (child is ComboBox combo)
            {
                var binding = combo.GetBindingExpression(ComboBox.SelectedValueProperty)
                    ?? combo.GetBindingExpression(ComboBox.SelectedItemProperty);
                if (binding == null) continue;
                var path = binding.ParentBinding.Path.Path;
                Add(combo, () => ValidationService.Check(path.Substring(path.LastIndexOf('.') + 1), combo.SelectedValue as string));
            }
            else if (child is DependencyObject node && child is not PasswordBox)
                AddBoundFields(node);
        }
    }

    public bool Validate()
    {
        Field? first = null;
        foreach (var field in _fields)
            if (field.Input.IsVisible && !field.Check(false)) first ??= field;
        first?.Focus();
        return first == null;
    }

    public void Reset()
    {
        foreach (var field in _fields) field.Reset();
    }

    public void Recheck(Control input) => _fields.Find(f => f.Input == input)?.Check(true);

    public void Reject(Control input, string key)
    {
        var field = _fields.Find(f => f.Input == input)!;
        field.Reject(key);
        field.Focus();
    }

    private sealed class Field
    {
        public Control Input { get; }
        private readonly FrameworkElement _frame;
        private readonly Func<string?> _check;
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
        private Outline? _outline;
        private bool _invalid;
        private string? _serverError;

        public Field(Control input, FrameworkElement frame, Func<string?> check)
        {
            Input = input;
            _frame = frame;
            _check = check;
            _timer.Tick += (_, _) => Reset();
            input.Unloaded += (_, _) => Reset();
            input.GotKeyboardFocus += (_, _) => { if (!_invalid) Reset(); };
            input.LostKeyboardFocus += (_, _) => { if (input.IsVisible && !input.IsKeyboardFocusWithin) Check(true); };
            if (input is TextBox box) box.TextChanged += (_, _) => Changed();
            if (input is PasswordBox password) password.PasswordChanged += (_, _) => Changed();
            if (input is ComboBox combo) combo.SelectionChanged += (_, _) => Changed();
        }

        private void Changed()
        {
            _serverError = null;
            // WPF can raise TextChanged twice when it reformats a numeric value.
            if (_invalid || _timer.IsEnabled) Check(true);
        }

        public void Focus()
        {
            Input.BringIntoView();
            Input.Focus();
        }

        public void Reject(string key)
        {
            _serverError = key;
            Check(false);
        }

        public bool Check(bool showSuccess)
        {
            var error = _serverError ?? _check();
            ResetVisuals();
            if (error != null)
            {
                _invalid = true;
                Input.SetResourceReference(FrameworkElement.ToolTipProperty, error);
                Input.SetResourceReference(AutomationProperties.HelpTextProperty, error);
                Draw("ErrorBrush");
                return false;
            }
            var filled = Input switch
            {
                TextBox text => !string.IsNullOrWhiteSpace(text.Text),
                PasswordBox password => password.Password.Length > 0,
                ComboBox combo => combo.SelectedItem != null,
                _ => false
            };
            if (showSuccess && filled)
            {
                Draw("GreenBrush");
                _timer.Start();
            }
            else if (Input.IsKeyboardFocusWithin) Draw("AccentBlueBrush");
            return true;
        }

        public void Reset()
        {
            _serverError = null;
            ResetVisuals();
            if (Input.IsVisible && Input.IsKeyboardFocusWithin) Draw("AccentBlueBrush");
        }

        private void ResetVisuals()
        {
            _timer.Stop();
            if (_outline != null && VisualTreeHelper.GetParent(_outline) is AdornerLayer layer) layer.Remove(_outline);
            _outline = null;
            if (!_invalid) return;
            _invalid = false;
            Input.ClearValue(AutomationProperties.HelpTextProperty);
            Input.ClearValue(FrameworkElement.ToolTipProperty);
            if (Input is TextBox box && box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == "TagsText")
                Input.SetResourceReference(FrameworkElement.ToolTipProperty, "TagsHint");
        }

        private void Draw(string brush)
        {
            var layer = AdornerLayer.GetAdornerLayer(_frame);
            if (layer == null) return;
            _outline = new Outline(_frame, brush);
            layer.Add(_outline);
        }
    }

    private sealed class Outline : Adorner
    {
        public Outline(UIElement target, string brush) : base(target)
        {
            IsHitTestVisible = false;
            SetResourceReference(ForegroundProperty, brush);
        }

        private static readonly DependencyProperty ForegroundProperty =
            TextElement.ForegroundProperty.AddOwner(typeof(Outline), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

        protected override void OnRender(DrawingContext dc)
        {
            var size = AdornedElement.RenderSize;
            if (size.Width > 2 && size.Height > 2)
                dc.DrawRoundedRectangle(null, new Pen((Brush)GetValue(ForegroundProperty), 1.5),
                    new Rect(0.75, 0.75, size.Width - 1.5, size.Height - 1.5), 9, 9);
        }
    }
}
