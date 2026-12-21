using System;
using FamilyForge.Core.Spec;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class SolidMatchToleranceTests
    {
        [Fact]
        public void RoundDiffuserMeasurementsCanMatchWithSmallBooleanVolumeDifference()
        {
            const double expected = 390030.43, actual = 390034.83;
            double centroidDistance = Math.Sqrt(0.08 * 0.08 + 0.01 * 0.01);
            Assert.True(SolidMatchTolerance.SummaryMatches(expected, actual, centroidDistance));
            // The supplied report includes both volumes, but not their Boolean intersection.
            // Exercise a slightly imperfect intersection consistent with those measurements.
            const double intersection = 390020;
            Assert.False(SolidMatchTolerance.IntersectionMatches(expected, actual, intersection, false));
            Assert.True(SolidMatchTolerance.IntersectionMatches(expected, actual, intersection, true));
        }

        [Theory]
        [InlineData(10)]
        [InlineData(1000)]
        [InlineData(390030.43)]
        [InlineData(100000000)]
        public void IntersectionToleranceScalesAcrossPartSizes(double volume)
        {
            Assert.True(SolidMatchTolerance.IntersectionMatches(volume, volume, volume * 0.99995, true));
            Assert.False(SolidMatchTolerance.IntersectionMatches(volume, volume, volume * 0.995, true));
        }

        [Fact]
        public void EqualSummaryCannotHideMissingOrDisplacedGeometry()
        {
            const double volume = 390030.43;
            Assert.True(SolidMatchTolerance.SummaryMatches(volume, volume, 0));
            Assert.False(SolidMatchTolerance.IntersectionMatches(volume, volume, volume * 0.9, true));
            Assert.False(SolidMatchTolerance.IntersectionMatches(volume, volume, 0, true));
            Assert.False(SolidMatchTolerance.SummaryMatches(volume, volume, 1));
            Assert.False(SolidMatchTolerance.SummaryMatches(volume, volume * 1.01, 0));
        }

        [Fact]
        public void ExactIntersectionDoesNotDependOnTessellatedBounds()
        {
            Assert.True(SolidMatchTolerance.IntersectionMatches(100000, 100000, 100000, false));
            Assert.False(SolidMatchTolerance.IntersectionMatches(0.001, 0.001, 0.0005, true));
            Assert.False(SolidMatchTolerance.IntersectionMatches(100000, 100000, 110000, true));
        }
    }
}
