using RmmTraceroute.Core.Probing;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Acceptance criterion 20 — the two ceilings themselves. Enforcement at the command level,
    /// including that zero probes are sent, is asserted in the CLI test project.
    /// </summary>
    public sealed class ProbeBudgetTests
    {
        [Fact]
        public void TheDefaultDiscoveryRunIsWellInsideBothCeilings()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(30, 1, 0, 0, 50);

            Assert.True(budget.IsWithinBudget);
            Assert.Equal(30, budget.TotalProbes);
            Assert.Equal(20.0, budget.ProbesPerSecond);
        }

        /// <summary>The handoff's extended defaults, around 450 probes, must still fit.</summary>
        [Fact]
        public void TheExtendedAnalysisDefaultStillFits()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(30, 15, 0, 0, 50);

            Assert.True(budget.IsWithinBudget);
            Assert.Equal(450, budget.TotalProbes);
        }

        [Fact]
        public void ExactlyTheCeilingIsAllowed()
        {
            Assert.True(ProbeBudget.Evaluate(100, 10, 0, 0, 40).IsWithinBudget);
        }

        [Fact]
        public void OneProbeOverTheCeilingIsRefused()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(100, 10, 1, 0, 40);

            Assert.False(budget.IsWithinBudget);
            Assert.Equal(1001, budget.TotalProbes);
            Assert.Contains("1001", budget.BreachMessage);
            Assert.Contains("1000", budget.BreachMessage);
        }

        /// <summary>The mistyped component variable the ceiling exists for.</summary>
        [Fact]
        public void TheMistypedVariableCaseIsRefused()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(64, 100, 0, 0, 50);

            Assert.False(budget.IsWithinBudget);
            Assert.Equal(6400, budget.TotalProbes);
        }

        [Fact]
        public void ExactlyTheRateCeilingIsAllowed()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(30, 1, 0, 0, 40);

            Assert.True(budget.IsWithinBudget);
            Assert.Equal(25.0, budget.ProbesPerSecond);
        }

        [Fact]
        public void AFasterPaceThanTheCeilingIsRefused()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(30, 1, 0, 0, 39);

            Assert.False(budget.IsWithinBudget);
            Assert.Contains("Probe rate exceeded", budget.BreachMessage);
        }

        /// <summary>Zero spacing is an unbounded burst, which is exactly what is being refused.</summary>
        [Fact]
        public void ZeroSpacingIsRefusedAsAnUnboundedBurst()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(30, 1, 0, 0, 0);

            Assert.False(budget.IsWithinBudget);
            Assert.Contains("unbounded", budget.BreachMessage);
        }

        /// <summary>
        /// Nothing is clamped and there is no override: the only outcomes are within budget or
        /// refused (doc/decisions.md).
        /// </summary>
        [Fact]
        public void AnOverBudgetPlanReportsTheComputedValueRatherThanAReducedOne()
        {
            ProbeBudget budget = ProbeBudget.Evaluate(255, 10, 0, 0, 50);

            Assert.False(budget.IsWithinBudget);
            Assert.Equal(2550, budget.TotalProbes);
        }

        [Fact]
        public void TheMinimumSpacingMatchesTheRateCeiling()
        {
            Assert.Equal(40, ProbeBudget.MinimumSpacingMs);
        }

        [Fact]
        public void ACompliantRunDescribesItsVolumeAndPace()
        {
            string described = ProbeBudget.Evaluate(30, 1, 0, 0, 50).Describe();

            Assert.Equal("Probe budget: 30 of 1000 probes, 20 of 25 probes/sec.", described);
        }
    }
}
