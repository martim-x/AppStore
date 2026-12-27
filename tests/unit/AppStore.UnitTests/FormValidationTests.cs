using Project.Services;
using Xunit;

public class FormValidationTests
{
    [Theory]
    [InlineData("ShortName", " ", false)]
    [InlineData("Email", "a@", false)]
    [InlineData("Email", "a@b.org", true)]
    [InlineData("Email", "", true)]
    [InlineData("Price", "-1", false)]
    [InlineData("Price", "2,50", true)]
    [InlineData("Price", "2.50", true)]
    [InlineData("Price", "1.001", false)]
    [InlineData("Price", "0,001", false)]
    [InlineData("Price", "10000000000.00", false)]
    [InlineData("Price", "1.000000000000000000000000000000000000001", false)]
    [InlineData("Price", "1.2300", true)]
    [InlineData("Price", "9999999999.99", true)]
    [InlineData("Price", "1,2.3", false)]
    [InlineData("Price", "0", true)]
    [InlineData("DiscountPercent", "", true)]
    [InlineData("DiscountPercent", "0", true)]
    [InlineData("DiscountPercent", "99", true)]
    [InlineData("DiscountPercent", "99.01", false)]
    [InlineData("DiscountPercent", "100", false)]
    [InlineData("Color", "#00ffAA", true)]
    [InlineData("Color", "#12345g", false)]
    [InlineData("NewPassword", "1234567", false)]
    [InlineData("NewPassword", "12345678", true)]
    [InlineData("Password", "short", true)]
    [InlineData("RegisterLogin", "ab", false)]
    [InlineData("AgeRating", "System.Windows.Controls.ComboBoxItem: 4+", false)]
    [InlineData("AgeRating", "9+", true)]
    [InlineData("AgeRating", "17+", true)]
    [InlineData("TagsText", "C++; C#; .NET; 3D-дизайн; Photo Editing;", true)]
    [InlineData("TagsText", " ; ; ", true)]
    [InlineData("TagsText", "tag|other", false)]
    [InlineData("TagsText", "tag_1", false)]
    [InlineData("TagsText", "tag@other", false)]
    [InlineData("TagsText", "tag\tother", false)]
    [InlineData("TagsText", "tag\nother", false)]
    [InlineData("TagsText", "tag😀", false)]
    public void ChecksInput(string field, string input, bool valid) =>
        Assert.Equal(valid, ValidationService.Check(field, input) == null);

    [Theory]
    [InlineData("FirstName", 80)]
    [InlineData("LastName", 80)]
    [InlineData("Developer", 120)]
    [InlineData("Country", 80)]
    [InlineData("TagsText", 60)]
    [InlineData("RegisterLogin", 32)]
    public void ChecksLimits(string field, int length)
    {
        var text = new string('a', length);
        Assert.Null(ValidationService.Check(field, text));
        Assert.NotNull(ValidationService.Check(field, text + "x"));
    }

    [Fact]
    public void ChecksEachTagAndConfirmation()
    {
        Assert.Null(ValidationService.Check("TagsText", new string('a', 60) + "; b; c;"));
        Assert.NotNull(ValidationService.Check("TagsText", "ok;" + new string('a', 61)));
        Assert.Equal(new[] { "Adobe", "Photo Editing", "C++" },
            ValidationService.ParseTags(" Adobe; ; Photo Editing;Adobe; C++; "));
        Assert.Equal("FieldTagCharacters", ValidationService.Check("TagsText", "tag, other"));
        Assert.Empty(ValidationService.ParseTags(" ; ; "));
        Assert.NotNull(ValidationService.Check("Confirm", "12345678", "12345679"));
        Assert.Null(ValidationService.Check("Confirm", "12345678", "12345678"));
    }
}
