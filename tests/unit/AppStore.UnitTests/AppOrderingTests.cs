using System.Linq;
using AppStore.Core.Data;
using FluentAssertions;
using Xunit;

namespace AppStore.UnitTests.Models
{
    public class AppOrderingTests
    {
        [Theory]
        [InlineData("price_asc", "Free", "Paid")]
        [InlineData("price_desc", "Paid", "Free")]
        public void Apply_PriceUsesDiscountThenHigherRating(string sort, string first, string last)
        {
            var apps = new[]
            {
                new App { ShortName = "Paid", Price = 20, Rating = 4.9 },
                new App { ShortName = "Free", Price = 0, Rating = 4.0 },
                new App { ShortName = "Standard", Price = 10, Rating = 3.5 },
                new App { ShortName = "Discounted", Price = 50, DiscountPercent = 80, Rating = 4.5 },
            };

            AppOrdering.Apply(apps, sort).Select(app => app.ShortName)
                .Should().Equal(first, "Discounted", "Standard", last);
        }

        [Theory]
        [InlineData("featured")]
        [InlineData("unknown")]
        public void Apply_DefaultOrderPrioritizesFeaturedThenRating(string sort)
        {
            var apps = new[]
            {
                new App { ShortName = "Regular", Rating = 5 },
                new App { ShortName = "Low", IsFeatured = true, Rating = 2 },
                new App { ShortName = "High", IsFeatured = true, Rating = 4 },
            };

            AppOrdering.Apply(apps, sort).Select(app => app.ShortName)
                .Should().Equal("High", "Low", "Regular");
        }
    }
}
