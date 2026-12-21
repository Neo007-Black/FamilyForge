using System;

namespace FamilyForge.Core.Spec
{
    /// <summary>Physical tolerances for comparing independently calculated and native solid geometry, in mm and mm³.</summary>
    public static class SolidMatchTolerance
    {
        public const double PositionMm = 0.5;
        private const double AbsoluteVolumeMm3 = 0.25 * 0.25 * 0.25;
        private const double SummaryRelativeVolume = 0.001;
        private const double IntersectionRelativeVolume = 0.0001;

        public static double VolumeTolerance(double volume) => Math.Max(AbsoluteVolumeMm3, volume * SummaryRelativeVolume);

        public static bool SummaryMatches(double expected, double actual, double centroidDistance) =>
            expected > 0 && actual > 0 && Math.Abs(expected - actual) <= VolumeTolerance(Math.Max(expected, actual)) &&
            centroidDistance <= PositionMm;

        /// <summary>Check the actual overlapping volume, rather than just two equal volume totals. A slightly
        /// imperfect Boolean result can still verify a part when its world bounds are also within tolerance.</summary>
        public static bool IntersectionMatches(double expected, double actual, double intersection, bool boundsMatch)
        {
            if (!(expected > 0 && actual > 0 && intersection > 0)) return false;
            double volume = Math.Max(expected, actual);
            double difference = Math.Max(Math.Abs(expected - intersection), Math.Abs(actual - intersection));
            // Cap the absolute tolerance for small solids so even a small part must have genuine overlap.
            double exactTolerance = Math.Min(volume * SummaryRelativeVolume, Math.Max(AbsoluteVolumeMm3, volume * 1e-8));
            if (difference <= exactTolerance) return true;
            return boundsMatch && difference <= Math.Max(exactTolerance, volume * IntersectionRelativeVolume);
        }
    }
}
