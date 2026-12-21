using System.Collections.Generic;
using System.Linq;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class ProtectedFlexRepairTests
    {
        private static FamilySpec Original() => JsonConvert.DeserializeObject<FamilySpec>(@"{
          ""name"": ""Valve component"", ""mode"": ""parametric"", ""parameterControl"": ""main"",
          ""mainParameters"": [""Diameter""],
          ""parameters"": [{""name"": ""Diameter"", ""value"": 50, ""min"": 25, ""max"": 100, ""instance"": true}],
          ""types"": [{""name"": ""DN50"", ""values"": {""Diameter"": 50}}, {""name"": ""DN100"", ""values"": {""Diameter"": 100}}],
          ""solids"": [{""id"": ""wheel"", ""kind"": ""cylinder"", ""axis"": ""z"", ""center"": [0, 0],
                        ""radius"": 25, ""innerRadius"": 15, ""range"": [40, 45]}]
        }");

        private static FamilySpec Repaired()
        {
            var spec = Original();
            spec.Solids.Clear();
            spec.Nested = new List<NestedSpec> { JsonConvert.DeserializeObject<NestedSpec>(@"{
              ""id"": ""handwheel"", ""spec"": {
                ""name"": ""Handwheel"", ""mode"": ""parametric"",
                ""parameters"": [{""name"": ""Wheel Diameter"", ""value"": 50, ""instance"": true}],
                ""solids"": [{""id"": ""wheel"", ""kind"": ""cylinder"", ""axis"": ""z"", ""center"": [0, 0],
                              ""radius"": ""Wheel Diameter/2"", ""innerRadius"": ""Wheel Diameter*0.3"", ""range"": [0, 5]}]
              },
              ""values"": {""Wheel Diameter"": ""Diameter""},
              ""placements"": [{""at"": [0, 0, ""Diameter*0.8""]}]
            }") };
            return spec;
        }

        [Fact]
        public void AllowsSamePhysicalPartRestructuredAsLinkedNestedFamily()
        {
            var original = Original();
            var revised = Repaired();
            Assert.True(SpecValidator.Validate(original).Ok);
            Assert.True(SpecValidator.Validate(revised).Ok);
            Assert.Empty(FlexRepairGuard.Check(original, revised));
            Assert.Empty(ParametricDesign.Check(revised));
        }

        [Fact]
        public void RejectsClosedBoreAndLostTypeEvenIfTheFamilyCanFlex()
        {
            var original = Original();
            var revised = Repaired();
            revised.Nested[0].Spec.Solids[0].InnerRadius = null;
            revised.Types.RemoveAt(1);
            SpecValidator.Validate(original);
            SpecValidator.Validate(revised);
            var errors = FlexRepairGuard.Check(original, revised);
            Assert.Contains(errors, e => e.Contains("reference shape") && e.Contains("wheel"));
            Assert.Contains(errors, e => e.Contains("family types"));
        }

        [Fact]
        public void RequiresHostAssociationsEvenWhenPlacementAlreadyFlexes()
        {
            var spec = Repaired();
            spec.Nested[0].Values["Wheel Diameter"] = 50;
            SpecValidator.Validate(spec);
            Assert.Contains(ParametricDesign.Check(spec), e => e.Contains("no parent association"));
        }

        [Fact]
        public void DetectsFixedAndArtificiallyLinkedGeometry()
        {
            var spec = Original();
            SpecValidator.Validate(spec);
            Assert.Contains(ParametricDesign.Check(spec), e => e.Contains("no shape"));
            spec.Solids[0].Radius = "25 + Diameter * 0";
            Assert.Contains(ParametricDesign.Check(spec), e => e.Contains("stays the same"));
        }

        [Fact]
        public void GeneratesAHostInsertionPlaneFromMainDimensions()
        {
            var spec = Repaired();
            SpecValidator.Validate(spec);
            var prepared = Flex.Prepare(spec, out _);
            string plane = prepared.Nested[0].Placements[0].At[2].Value<string>();
            Assert.Contains(prepared.Planes, p => p.Name == plane);
            Assert.Contains(prepared.Dimensions, d => d.To == plane);
            Assert.Equal(80, new SpecResolver(prepared, prepared.Types[1]).PlaneOffset(plane));
            Assert.Equal("Diameter*0.8", spec.Nested[0].Placements[0].At[2].Value<string>());
        }
    }
}
