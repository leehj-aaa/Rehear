using System.Collections.Generic;
using System;

namespace Rehear.Evc.Presentation
{
	public sealed class PresenterGazeAssessment
	{
		private const double MaxSampleGap = 0.3;

		private const double AwayGraceSeconds = 1.5;

		private const double HistorySeconds = 30.0;
		private const double BaselineSeconds = 18.0;
		private const double MinimumBaselineSeconds = 8.0;

		private readonly Queue<(double From, double To, PresenterGazeTarget Target, double PenalizeFrom)> intervals = new Queue<(double, double, PresenterGazeTarget, double)>();

		private double lastTime;

		private double awaySince;

		public PresenterGazeTarget Target { get; private set; }

		public void Reset()
		{
			intervals.Clear();
			Target = PresenterGazeTarget.Unavailable;
			lastTime = (awaySince = 0.0);
		}

		public void Observe(double time, PresenterGazeTarget target)
		{
			double num = time - lastTime;
			bool flag = num > 0.0 && num <= 0.3;
			if (flag && Target != PresenterGazeTarget.Unavailable)
			{
				intervals.Enqueue((lastTime, time, Target, awaySince + 1.5));
			}
			while (intervals.Count > 0 && intervals.Peek().To < time - 30.0)
			{
				intervals.Dequeue();
			}
			if (!flag || Target != PresenterGazeTarget.Away)
			{
				awaySince = time;
			}
			Target = target;
			lastTime = time;
		}

		public float? Score(double from, double to)
		{
			if (to <= from)
			{
				return null;
			}
			double num = 0.0;
			double num2 = 0.0;
			double num3 = 0.0;
			foreach (var interval in intervals)
			{
				double num4 = Math.Max(from, interval.From);
				double num5 = Math.Min(to, interval.To);
				if (!(num5 <= num4))
				{
					double num6 = num5 - num4;
					num += num6;
					if (interval.Target == PresenterGazeTarget.Audience)
					{
						num2 += num6;
					}
					if (interval.Target == PresenterGazeTarget.Away)
					{
						num3 += Math.Max(0.0, num5 - Math.Max(num4, interval.PenalizeFrom));
					}
				}
			}
			if (num < Math.Max(0.35, (to - from) * 0.6))
			{
				return null;
			}
			return (float)((0.35 * num2 - 0.65 * num3) / num);
		}

		public float? ScoreRelativeToRecentGaze(double from, double to)
		{
			float? score = Score(from, to);
			if (!score.HasValue)
			{
				return null;
			}
			double baselineFrom = Math.Max(0.0, from - BaselineSeconds);
			float? baseline = from - baselineFrom >= MinimumBaselineSeconds ? Score(baselineFrom, from) : null;
			return baseline.HasValue
				? Math.Max(-0.65f, Math.Min(0.35f, score.Value - baseline.Value))
				: Math.Max(0f, score.Value);
		}
	}
}
