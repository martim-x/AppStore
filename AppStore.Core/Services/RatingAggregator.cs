using System;
using System.Collections.Generic;
using System.Linq;

namespace Project.Services
{
    /// <summary>
    /// Агрегация оценок приложения (APP-003).
    /// Среднее считается по фактическим оценкам, а не из округлённого среднего.
    /// </summary>
    public static class RatingAggregator
    {
        /// <summary>Допустимый диапазон оценки.</summary>
        public const int MinValue = 1;
        public const int MaxValue = 5;

        /// <summary>Среднее по всем текущим голосам; округление один раз в конце.</summary>
        public static (double rating, int count) Calculate(IReadOnlyCollection<int> values)
        {
            if (values.Count == 0) return (0, 0);
            decimal average = values.Sum(value => (decimal)value) / values.Count;
            return ((double)Math.Round(average, 1, MidpointRounding.AwayFromZero), values.Count);
        }

        /// <summary>
        /// Символ звезды для блока «Ваша оценка»: залитая звезда, если
        /// оценка пользователя не меньше номера звезды.
        /// </summary>
        /// <param name="rating">Оценка пользователя (null — ещё не оценивал).</param>
        /// <param name="index">Номер звезды от 1 до 5.</param>
        public static string StarFor(int? rating, int index)
        {
            if (index < MinValue || index > MaxValue)
                throw new ArgumentOutOfRangeException(nameof(index));

            return (rating ?? 0) >= index ? "★" : "☆";
        }
    }
}
