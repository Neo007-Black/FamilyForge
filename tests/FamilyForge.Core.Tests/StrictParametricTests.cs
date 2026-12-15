using System.Collections.Generic;
using System.Linq;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class StrictParametricTests
    {
        [Fact]
        public void LegacyDefaultsStayOffAndAreOmittedFromJson()
        {
            var spec = Panel();
            spec.StrictParametric = false;

            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.Null(JObject.Parse(spec.ToJson())["strictParametric"]);
            Assert.Null(JObject.Parse(spec.ToJson())["solids"][0]["intentionalFixed"]);
            Assert.Empty(StrictParametric.RangeSamples(spec));
        }

        [Fact]
        public void StrictRangeChecksOnlyExplicitWritableGeometryDrivers()
        {
            var spec = Panel();
            spec.Parameters.Add(new ParamSpec { Name = "Nominal", Value = 150, Min = 100, Max = 200 });
            spec.Parameters.Add(new ParamSpec { Name = "Idle", Value = 140, Min = 100, Max = 200 });
            spec.Types[0].Values["Nominal"] = 150;
            spec.Lookups = new List<LookupSpec> { new LookupSpec { Name = "Sizes", Key = "Nominal" } };

            var probes = StrictParametric.RangeSamples(spec);

            Assert.Equal(new[] { 100d, 150d, 200d }, probes.Select(t => (double)t.Values["Width"]));
            Assert.All(probes, t => Assert.Equal(150d, (double)t.Values["Nominal"]));
            Assert.All(probes, t => Assert.False(t.Values.ContainsKey("Idle")));
            Assert.Equal("Default", spec.Types.Single().Name);
            Assert.Equal(130, (double)spec.Types[0].Values["Width"]);
        }

        [Fact]
        public void RangeCrossingMinimumSizeFailsBeforeNativeBuild()
        {
            var spec = Panel();
            spec.Parameters[0].Min = 0.1;

            var errors = SpecValidator.Validate(spec).Errors;

            Assert.Contains(errors, message => message.StartsWith("Strict parametric range check:") && message.Contains("minimum"));
        }

        [Fact]
        public void FixedAndUnsupportedFormsCannotSilentlyPassStrict()
        {
            var spec = Panel();
            spec.Solids[0].X[1] = 130;
            Assert.Contains(SpecValidator.Validate(spec).Errors, message => message.Contains("intentionalFixed"));

            spec.Solids[0].IntentionalFixed = true;
            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.True(spec.Clone().Solids[0].IntentionalFixed);

            spec.Solids[0].Fillet = 5;
            Assert.Contains(SpecValidator.Validate(spec).Errors, message => message.Contains("outside the measured scope"));

            spec.StrictParametric = false;
            Assert.True(SpecValidator.Validate(spec).Ok);
        }

        [Fact]
        public void ClosedCylinderWithAnExplicitDiameterRangeIsEligible()
        {
            var spec = Panel();
            spec.Solids[0] = new SolidSpec
            {
                Id = "drum", Kind = SolidKinds.Cylinder, Axis = "z",
                Radius = new JValue("Width / 2"),
                Center = new List<JToken> { 0, 0 }, Range = new List<JToken> { 0, 30 },
            };

            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.Equal(3, StrictParametric.RangeSamples(spec).Count);

            spec.Solids[0].InnerRadius = 25;
            Assert.Contains(SpecValidator.Validate(spec).Errors, message => message.Contains("outside the measured scope"));
        }

        private static FamilySpec Panel() => new FamilySpec
        {
            Name = "Day 4 panel", StrictParametric = true,
            Parameters = new List<ParamSpec>
            {
                new ParamSpec { Name = "Width", Value = 130, Min = 100, Max = 200 },
                new ParamSpec { Name = "Other Edge", Formula = "Width" },
            },
            Types = new List<TypeSpec>
            {
                new TypeSpec { Name = "Default", Values = new Dictionary<string, JToken> { ["Width"] = 130 } },
            },
            Solids = new List<SolidSpec>
            {
                new SolidSpec
                {
                    Id = "panel", X = new List<JToken> { 0, "Other Edge" },
                    Y = new List<JToken> { 0, 15 }, Z = new List<JToken> { 0, 30 },
                },
            },
        };
    }
}
