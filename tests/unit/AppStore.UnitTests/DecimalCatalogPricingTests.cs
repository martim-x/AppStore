using System.Globalization;
using AppStore.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Newtonsoft.Json;
using Project.Services;
using Xunit;

namespace AppStore.UnitTests;

public class DecimalCatalogPricingTests
{
    [Theory]
    [InlineData("Price", typeof(decimal))]
    [InlineData("FinalPrice", typeof(decimal))]
    [InlineData("DiscountPercent", typeof(decimal?))]
    public void CatalogMoneyUsesDecimalOnBothContracts(string name, Type expected)
    {
        Assert.Equal(expected, typeof(IApp).GetProperty(name)?.PropertyType);
        Assert.Equal(expected, typeof(App).GetProperty(name)?.PropertyType);
    }

    [Theory]
    [InlineData("12.345678901234567890123456789", "12.345678901234567890123456789")]
    [InlineData("null", null)]
    public void JsonCatalogRoundTripsLegacyNumberTokensWithoutLosingDiscount(string token, string? expected)
    {
        var catalog = JsonConvert.DeserializeObject<List<App>>("[{\"Price\":9999999999.99,\"DiscountPercent\":" + token + "}]")!;
        Assert.Equal(9999999999.99m, Assert.Single(catalog).Price);
        var reloaded = JsonConvert.DeserializeObject<List<App>>(JsonConvert.SerializeObject(catalog))!;
        decimal? discount = expected == null ? null : decimal.Parse(expected, CultureInfo.InvariantCulture);
        Assert.Equal(discount, Assert.Single(reloaded).DiscountPercent);
    }

    [Theory]
    [InlineData("99,000000000000001")]
    [InlineData("-0,00000000000000000000000000001")]
    [InlineData("0,00000000000000000000000000001")]
    [InlineData("82,345678901234567890123456789")]
    public void DiscountInputRejectsOutOfRangeOrInexactValues(string text) =>
        Assert.Equal("FieldDiscount", ValidationService.Check("DiscountPercent", text));

    [Fact]
    public void FormParsesMoneyAndNullableDiscountWithoutDouble()
    {
        Assert.True(ValidationService.TryPrice(" 9999999999,99 ", out var price));
        Assert.Equal(9999999999.99m, price);
        Assert.False(ValidationService.TryPrice("2,501", out _));
        Assert.True(ValidationService.TryDiscountPercent("12,345678901234567890123456789", out var discount));
        Assert.Equal(12.345678901234567890123456789m, discount);
        Assert.True(ValidationService.TryDiscountPercent("0,0000000000000000000000000001", out discount));
        Assert.Equal(0.0000000000000000000000000001m, discount);
        Assert.True(ValidationService.TryDiscountPercent(" ", out discount));
        Assert.Null(discount);
    }

    [Fact]
    public void PostgresUsesNumericPriceAndUnscaledNullableDiscount()
    {
        var options = new DbContextOptionsBuilder<PostgreDbContext>().UseNpgsql().Options;
        using var context = new PostgreDbContext(options);
        var app = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(App))!;
        var price = app.FindProperty(nameof(App.Price))!;
        var discount = app.FindProperty(nameof(App.DiscountPercent))!;
        Assert.Equal("numeric(12,2)", price.GetColumnType());
        Assert.False(price.IsNullable);
        Assert.Equal("numeric", discount.GetColumnType());
        Assert.Null(discount.GetScale());
        Assert.True(discount.IsNullable);
        Assert.Null(app.FindProperty(nameof(App.FinalPrice)));
        Assert.Contains(app.GetCheckConstraints(), check => check.Sql.Contains("price >= 0") && check.Sql.Contains("NaN"));
        Assert.Contains(app.GetCheckConstraints(), check => check.Sql.Contains("discount_percent BETWEEN 0 AND 99"));
    }

    [Fact]
    public void PostgresUpgradeScriptChecksLegacyDataBeforeConvertingWithoutImplicitRounding()
    {
        var options = new DbContextOptionsBuilder<PostgreDbContext>().UseNpgsql().Options;
        using var context = new PostgreDbContext(options);
        var sql = context.GetService<IMigrator>().GenerateScript(
            "20261115194714_AddAppDescriptionEn", "20261226080456_DecimalCatalogPricing");
        var validation = sql.IndexOf("RAISE EXCEPTION", StringComparison.Ordinal);
        var conversion = sql.IndexOf("ALTER COLUMN price TYPE numeric(12,2) USING price::text::numeric", StringComparison.Ordinal);
        Assert.True(validation >= 0 && validation < conversion, sql);
        Assert.Contains("SET LOCAL extra_float_digits = 3", sql);
        Assert.Contains("ALTER COLUMN discount_percent TYPE numeric USING discount_percent::text::numeric", sql);
    }
}
