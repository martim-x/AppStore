using System;
using System.Collections.Generic;
using AppStore.Core.Data;
using Project.Services;
using Xunit;
using FluentAssertions;

namespace AppStore.UnitTests.Models
{
    public class AppTests
    {
        [Fact]
        public void RatingChangesNotifyOnlyChangedRatingProperties()
        {
            var app = new App { CanOpenOwned = true };
            List<string?> changes = [];
            app.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

            app.Rating = 4.5;
            app.RatingCount = 2;
            app.Rating = 4.5;
            app.RatingCount = 2;

            changes.Should().Equal(nameof(App.Rating), nameof(App.RatingCount));
            app.CanOpenOwned.Should().BeTrue();
        }

        [Fact]
        public void FinalPrice_NoDiscount_ReturnsPrice()
        {
            var app = new App { Price = 100m, DiscountPercent = null };
            app.FinalPrice.Should().Be(100m);
        }

        [Fact]
        public void FinalPrice_WithDiscount_CalculatesCorrectly()
        {
            var app = new App { Price = 100m, DiscountPercent = 20.5m };
            app.FinalPrice.Should().Be(79.50m);
        }

        [Fact]
        public void FinalPrice_With100PercentDiscount_Throws()
        {
            var app = new App { Price = 100m, DiscountPercent = 100m };
            Action act = () => _ = app.FinalPrice;
            act.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void Tags_DefaultIsEmptyList()
        {
            var app = new App();
            app.Tags.Should().NotBeNull();
            app.Tags.Should().BeEmpty();
        }

    }

    public class StorePricingTests
    {
        [Fact]
        public void FinalPrice_AcceptsPriceAndDiscountBoundaries()
        {
            StorePricing.FinalPrice(0m, null).Should().Be(0m);
            StorePricing.FinalPrice(0m, 99m).Should().Be(0m);
            StorePricing.FinalPrice(0.01m, 99m).Should().Be(0.01m);
            StorePricing.FinalPrice(9999999999.99m, null).Should().Be(9999999999.99m);
            StorePricing.FinalPrice(9999999999.99m, 0m).Should().Be(9999999999.99m);
            StorePricing.FinalPrice(1.2300m, null).Should().Be(1.23m);
        }

        [Fact]
        public void FinalPrice_RoundsMidpointAwayFromZero()
        {
            StorePricing.FinalPrice(0.10m, 95m).Should().Be(0.01m);
            StorePricing.FinalPrice(1m, 1.5m).Should().Be(0.99m);
            StorePricing.FinalPrice(10m, 15m).Should().Be(8.50m);
        }

        [Fact]
        public void FinalPrice_RejectsPricesOutsideBoundsOrWithFractionalCents()
        {
            Action negative = () => StorePricing.FinalPrice(-0.01m, null);
            Action tooLarge = () => StorePricing.FinalPrice(10000000000m, null);
            Action fractionalCent = () => StorePricing.FinalPrice(1.001m, null);
            negative.Should().Throw<ArgumentOutOfRangeException>();
            tooLarge.Should().Throw<ArgumentOutOfRangeException>();
            fractionalCent.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void FinalPrice_RejectsDiscountsOutsideBounds()
        {
            Action negative = () => StorePricing.FinalPrice(1m, -0.01m);
            Action tooLarge = () => StorePricing.FinalPrice(1m, 99.01m);
            Action hundred = () => StorePricing.FinalPrice(1m, 100m);
            negative.Should().Throw<ArgumentOutOfRangeException>();
            tooLarge.Should().Throw<ArgumentOutOfRangeException>();
            hundred.Should().Throw<ArgumentOutOfRangeException>();
        }
    }

    public class UserTests
    {
        [Fact]
        public void AvatarLetter_FromLogin_ReturnsUppercaseFirstChar()
        {
            var user = new User { Login = "testuser" };
            user.AvatarLetter.Should().Be("T");
        }

        [Fact]
        public void AvatarLetter_EmptyLogin_ReturnsQuestionMark()
        {
            var user = new User { Login = "" };
            user.AvatarLetter.Should().Be("?");
        }

        [Fact]
        public void AvatarLetter_NullLogin_ReturnsQuestionMark()
        {
            var user = new User { Login = null! };
            user.AvatarLetter.Should().Be("?");
        }

        [Fact]
        public void Role_DefaultIsUser()
        {
            var user = new User();
            user.Role.Should().Be(UserRole.User);
        }

    }

    public class UsersAppsTests
    {
        [Fact]
        public void Constructor_SetsInstalledAtToNow()
        {
            var before = DateTime.Now.AddSeconds(-1);
            var link = new UsersApps { UserId = Guid.NewGuid(), AppId = Guid.NewGuid() };
            var after = DateTime.Now.AddSeconds(1);

            link.InstalledAt.Should().BeOnOrAfter(before);
            link.InstalledAt.Should().BeOnOrBefore(after);
        }
    }
}
