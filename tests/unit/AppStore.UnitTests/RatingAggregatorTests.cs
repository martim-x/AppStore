using FluentAssertions;
using Project.Services;
using Xunit;

namespace AppStore.UnitTests.Services
{
    /// <summary>
    /// APP-003: агрегат оценок приложения.
    /// Инвариант: средняя оценка = сумма всех оценок / количество оценок;
    /// повторная оценка тем же пользователем заменяет прежнюю, а не добавляет новую.
    /// </summary>
    public class RatingAggregatorTests
    {
        [Fact]
        public void Calculate_EmptyVotesHasZeroRatingAndCount()
        {
            RatingAggregator.Calculate(Array.Empty<int>()).Should().Be((0.0, 0));
        }

        [Fact]
        public void Calculate_UsesEveryVoteAndRoundsOnlyTheFinalAverage()
        {
            RatingAggregator.Calculate(new[] { 4, 4, 5, 5, 4 }).Should().Be((4.4, 5));
            RatingAggregator.Calculate(new[] { 4, 4, 4, 5 }).Should().Be((4.3, 4));
            RatingAggregator.Calculate(new[] { 5, 4, 4, 4 }).Should().Be((4.3, 4));
        }

        [Fact]
        public void StarFor_NoUserRating_ReturnsEmptyStars()
        {
            RatingAggregator.StarFor(null, 1).Should().Be("☆");
            RatingAggregator.StarFor(null, 5).Should().Be("☆");
        }

        [Fact]
        public void StarFor_ThreePoints_FillsThreeStars()
        {
            var stars = Enumerable.Range(1, 5).Select(i => RatingAggregator.StarFor(3, i));

            stars.Should().Equal("★", "★", "★", "☆", "☆");
        }

        [Fact]
        public void StarFor_ChangedRating_UpdatesImmediately()
        {
            var before = Enumerable.Range(1, 5).Select(i => RatingAggregator.StarFor(5, i));
            var after = Enumerable.Range(1, 5).Select(i => RatingAggregator.StarFor(1, i));

            before.Should().OnlyContain(s => s == "★");
            after.Should().Equal("★", "☆", "☆", "☆", "☆");
        }

        [Fact]
        public void StarFor_OutOfRangeIndex_Throws()
        {
            Action act = () => RatingAggregator.StarFor(3, 6);

            act.Should().Throw<ArgumentOutOfRangeException>();
        }
    }
}
