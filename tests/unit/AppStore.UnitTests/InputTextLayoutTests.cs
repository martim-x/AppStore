using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace AppStore.UnitTests.Layout;

public class InputTextLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void FormTextBoxContentHost_UsesTextBoxScrollSettings()
    {
        var document = LoadXaml(Path.Combine("Resources", "Styles", "CommonAppStyles.xaml"));
        var style = document.Descendants(Presentation + "Style")
            .Single(element => (string?)element.Attribute(Xaml + "Key") == "FormTextBoxStyle");
        var host = style.Descendants(Presentation + "ScrollViewer")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "PART_ContentHost");

        Assert.Equal("{TemplateBinding ScrollViewer.HorizontalScrollBarVisibility}",
            (string?)host.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("{TemplateBinding ScrollViewer.VerticalScrollBarVisibility}",
            (string?)host.Attribute("VerticalScrollBarVisibility"));
    }

    [Fact]
    public void SearchBoxContentHost_IsNotVerticallyCentered()
    {
        var document = LoadXaml(Path.Combine("Resources", "Styles", "CommonAppStyles.xaml"));
        var style = document.Descendants(Presentation + "Style")
            .Single(element => (string?)element.Attribute(Xaml + "Key") == "SearchBoxStyle");
        var host = style.Descendants(Presentation + "ScrollViewer")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "PART_ContentHost");

        Assert.NotEqual("Center", (string?)host.Attribute("VerticalAlignment"));
    }

    [Fact]
    public void BothThemes_MergeCommonStylesWithoutRedefiningThem()
    {
        var shared = LoadXaml(Path.Combine("Resources", "Styles", "CommonAppStyles.xaml"));
        var sharedStyleKeys = shared.Root!.Elements(Presentation + "Style")
            .Select(e => (string?)e.Attribute(Xaml + "Key") ?? (string?)e.Attribute("TargetType")).ToArray();
        foreach (var theme in new[] { "LightAppTheme.xaml", "DarkAppTheme.xaml" })
        {
            var document = LoadXaml(Path.Combine("Resources", "Styles", theme));
            var root = document.Root!;
            Assert.Contains(root.Descendants(Presentation + "ResourceDictionary"),
                e => (string?)e.Attribute("Source") == "CommonAppStyles.xaml");
            Assert.DoesNotContain(root.Elements(Presentation + "Style"),
                e => sharedStyleKeys.Contains((string?)e.Attribute(Xaml + "Key") ?? (string?)e.Attribute("TargetType")));
        }
    }

    [Fact]
    public void ProfileTextInputs_WrapAndGrowWithoutInnerVerticalScrollbars()
    {
        var document = LoadXaml(Path.Combine("Views", "ProfilePopup.xaml"));

        foreach (var property in new[] { "FirstName", "LastName", "Email" })
        {
            var textBox = FindTextBox(document, property);
            Assert.Equal("Wrap", (string?)textBox.Attribute("TextWrapping"));
            Assert.Equal("Disabled", (string?)textBox.Attribute("HorizontalScrollBarVisibility"));
            Assert.Equal("Disabled", (string?)textBox.Attribute("VerticalScrollBarVisibility"));
            Assert.Null(textBox.Attribute("Height"));
        }
    }

    [Fact]
    public void ProfilePopup_UsesOneOuterVerticalScrollViewer()
    {
        var document = LoadXaml(Path.Combine("Views", "ProfilePopup.xaml"));
        var scrollViewer = document.Descendants(Presentation + "ScrollViewer")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "ProfileContentScroll");

        Assert.Equal("Auto", (string?)scrollViewer.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", (string?)scrollViewer.Attribute("HorizontalScrollBarVisibility"));
    }

    [Fact]
    public void AddEditTextInputs_WrapAndGrowWhileDescriptionsUseTheParentScrollViewer()
    {
        var document = LoadXaml(Path.Combine("Views", "AddEditWindow.xaml"));

        foreach (var property in new[] { "App.ShortName", "App.FullName", "App.Developer", "App.Description", "App.DescriptionEn", "TagsText" })
        {
            var textBox = FindTextBox(document, property);
            Assert.Equal("Wrap", (string?)textBox.Attribute("TextWrapping"));
            Assert.Equal("Disabled", (string?)textBox.Attribute("HorizontalScrollBarVisibility"));
            Assert.Equal("Disabled", (string?)textBox.Attribute("VerticalScrollBarVisibility"));
            Assert.Null(textBox.Attribute("Height"));
        }

        foreach (var property in new[] { "App.Description", "App.DescriptionEn" })
        {
            var textBox = FindTextBox(document, property);
            Assert.Equal("80", (string?)textBox.Attribute("MinHeight"));
        }

        var formScrollViewer = document.Descendants(Presentation + "ScrollViewer")
            .Single(element => (string?)element.Attribute("Grid.Row") == "1");
        Assert.Equal("Auto", (string?)formScrollViewer.Attribute("VerticalScrollBarVisibility"));
    }

    [Fact]
    public void AuthInputs_ShareStretchedTemplatesAndFixedFrame()
    {
        var styles = LoadXaml(Path.Combine("Resources", "Styles", "AuthFields.xaml"));
        var allStyles = styles.Descendants(Presentation + "Style").ToArray();
        var input = Assert.Single(allStyles, e => (string?)e.Attribute(Xaml + "Key") == "AuthInputStyle");
        Assert.Contains(input.Elements(Presentation + "Setter"),
            e => (string?)e.Attribute("Property") == "Padding" && (string?)e.Attribute("Value") == "8,7");
        var hosts = styles.Descendants(Presentation + "ScrollViewer").ToArray();
        Assert.Equal(2, hosts.Length);
        Assert.All(hosts, host => Assert.NotEqual("Center", (string?)host.Attribute("VerticalAlignment")));

        var login = LoadXaml(Path.Combine("Views", "LoginWindow.xaml"));
        var changePassword = LoadXaml(Path.Combine("Views", "ChangePasswordWindow.xaml"));
        var loginBox = Assert.Single(login.Descendants(Presentation + "TextBox"));
        Assert.Equal("{StaticResource AuthTextBoxStyle}", (string?)loginBox.Attribute("Style"));
        var passwords = login.Descendants(Presentation + "PasswordBox")
            .Concat(changePassword.Descendants(Presentation + "PasswordBox")).ToArray();
        Assert.Equal(4, passwords.Length);
        Assert.All(passwords, field =>
            Assert.Equal("{StaticResource AuthPasswordBoxStyle}", (string?)field.Attribute("Style")));
    }

    [Fact]
    public void RestoreButton_IsVisibleOnlyToAdmin()
    {
        var button = LoadXaml(Path.Combine("Views", "MainWindow.xaml"))
            .Descendants(Presentation + "Button").Single(b => (string?)b.Attribute("Click") == "OnRestoreData");
        Assert.Equal("{Binding IsAdmin, Converter={StaticResource BoolToVis}}", (string?)button.Attribute("Visibility"));
    }

    private static XElement FindTextBox(XDocument document, string bindingProperty) =>
        document.Descendants(Presentation + "TextBox")
            .Single(element => ((string?)element.Attribute("Text"))?.Contains($"Binding {bindingProperty},", StringComparison.Ordinal) == true);

    private static XDocument LoadXaml(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Project.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return XDocument.Load(Path.Combine(directory!.FullName, relativePath));
    }
}