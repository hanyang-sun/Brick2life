using System;
using System.Collections.Generic;

namespace Brick2Life.Vision
{
    // Camera delivery and projector submission both use the same monotonic clock.
    public sealed class ProjectionTimeline
    {
        public const int Capacity = 32;
        public const double MaxDelay = 0.35;
        public const double MaxGap = 0.12;
        private readonly double[] times = new double[Capacity];
        private int next, count;

        public void Clear() => count = next = 0;

        public int Record(double time)
        {
            if (count > 0)
            {
                double delta = time - times[(next + Capacity - 1) % Capacity];
                if (delta < 0 || delta > MaxGap) Clear();
                else if (delta < 0.016) return -1; // Keep at least half a second even at high display rates.
            }
            int slot = next;
            times[slot] = time;
            next = (next + 1) % Capacity;
            count = Math.Min(count + 1, Capacity);
            return slot;
        }

        public int Match(double receivedAt, double delay)
        {
            if (count == 0 || !(delay >= 0 && delay <= MaxDelay) ||
                receivedAt - times[(next + Capacity - 1) % Capacity] > MaxGap) return -1;
            double target = receivedAt - delay;
            for (int i = 1; i <= count; ++i)
            {
                int slot = (next + Capacity - i) % Capacity;
                if (times[slot] <= target) return target - times[slot] <= MaxGap ? slot : -1;
            }
            return -1;
        }

        // Use the first sustained half-rise in the existing black-to-white calibration.
        // No estimate is preferable to treating a late first camera frame as the device delay.
        public static double EstimateDelay(double black, double white, IReadOnlyList<(double time, double level)> trace)
        {
            if (white - black < 12) return 0;
            double threshold = (black + white) / 2;
            double previous = 0;
            for (int i = 0; i + 1 < trace.Count; i++)
            {
                var sample = trace[i];
                if (sample.time <= previous || sample.time - previous > MaxGap || sample.time > MaxDelay) return 0;
                if (sample.level >= threshold && trace[i + 1].level >= threshold &&
                    trace[i + 1].time - sample.time <= MaxGap) return sample.time;
                previous = sample.time;
            }
            return 0;
        }
    }
}
