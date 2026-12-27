using System;

namespace Project.Services
{
    public static class StorePricing
    {
        public static decimal FinalPrice(decimal price, decimal? discountPercent)
        {
            if (price < 0m || price > 9999999999.99m || decimal.Truncate(price * 100m) != price * 100m)
                throw new ArgumentOutOfRangeException(nameof(price));

            if (discountPercent < 0m || discountPercent > 99m)
                throw new ArgumentOutOfRangeException(nameof(discountPercent));

            var result = decimal.Round(price * (1m - (discountPercent ?? 0m) / 100m), 2, MidpointRounding.AwayFromZero);
            return price > 0m ? Math.Max(0.01m, result) : 0m;
        }
    }
}
