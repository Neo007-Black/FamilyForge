using System.Collections.Generic;
using System.Linq;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class NestedParameterLinksTests
    {
        internal static FamilySpec Spindle() => JsonConvert.DeserializeObject<FamilySpec>(@"{
          ""name"":""Spindle"", ""mode"":""parametric"", ""parameterControl"":""main"", ""hasTypeTable"":true,
          ""mainParameters"":[""Shaft Diameter"",""Shaft Length""],
          ""parameters"":[{""name"":""Shaft Diameter"",""value"":40,""min"":20,""max"":80},
            {""name"":""Shaft Length"",""value"":200,""min"":100,""max"":400},
            {""name"":""Bearing Outer Diameter"",""value"":60,""formula"":""Shaft Diameter*1.5""}],
          ""types"":[{""name"":""Small""},{""name"":""Large"",""values"":{""Shaft Diameter"":60,""Shaft Length"":300}}],
          ""nested"":[{""id"":""spindle-assembly"", ""spec"":{
            ""name"":""Spindle assembly"", ""mode"":""complex"",
            ""parameters"":[{""name"":""Shaft Diameter"",""value"":40},{""name"":""Active Length"",""value"":200},
              {""name"":""Bearing Outside Diameter"",""value"":60},{""name"":""Bearing Width"",""value"":20},
              {""name"":""Axial Datum"",""value"":0},{""name"":""Bore Radius"",""value"":20,""formula"":""Shaft Diameter/2""}],
            ""solids"":[{""id"":""through-shaft"",""kind"":""cylinder"",""axis"":""x"",""center"":[0,0],
              ""radius"":""Shaft Diameter/2"",""range"":[""Axial Datum"",""Active Length""]},
              {""id"":""drive-bearing"",""kind"":""cylinder"",""axis"":""x"",""center"":[0,0],
              ""radius"":""Bearing Outside Diameter/2"",""innerRadius"":""Bore Radius"",""range"":[0,""Bearing Width""]},
              {""id"":""return-bearing"",""kind"":""cylinder"",""axis"":""x"",""center"":[0,0],
              ""radius"":""Bearing Outside Diameter/2"",""innerRadius"":""Bore Radius"",""range"":[""Active Length-Bearing Width"",""Active Length""]}]
          },""values"":{""Shaft Diameter"":40,""Bearing Outside Diameter"":60,""Bore Radius"":20},""placements"":[{""at"":[0,0,0]}]}]
        }");

        [Fact]
        public void AllSpindlePartsInheritTheCorrectParentDimensionsAcrossSizes()
        {
            var spec = Spindle();
            Assert.True(SpecValidator.Validate(spec).Ok);
            var original = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[0]));
            Assert.Contains(ParametricDesign.Check(spec), e => e.Contains("no parent association"));
            var validation = SpecValidator.Validate(spec, recoverNestedLinks: true);
            Assert.True(validation.Ok, validation.ToString());
            var nested = Assert.Single(spec.Nested);
            Assert.Equal(SpecModes.Parametric, nested.Spec.Mode);
            Assert.Equal("Shaft Diameter", (string)nested.Values["Shaft Diameter"]);
            Assert.Equal("Shaft Length", (string)nested.Values["Active Length"]);
            Assert.Equal("Bearing Outer Diameter", (string)nested.Values["Bearing Outside Diameter"]);
            Assert.Contains("Shaft Length", (string)nested.Values["Bearing Width"]);
            Assert.False(nested.Values.ContainsKey("Bore Radius")); // The child retains its local formula.
            var datum = spec.Parameters.Single(p => p.Name == (string)nested.Values["Axial Datum"]);
            Assert.Equal("0", datum.Formula);
            Assert.All(nested.Spec.Parameters.Where(p => string.IsNullOrEmpty(p.Formula)), p => Assert.True(p.Instance));
            var first = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[0]));
            for (int i = 0; i < original.Count; i++)
            {
                Assert.Equal(original[i].Min, first[i].Min);
                Assert.Equal(original[i].Max, first[i].Max);
            }
            var large = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[1]));
            Assert.Equal(300, large.First(p => p.Id.EndsWith("through-shaft")).Size[0], 7);
            Assert.All(large.Where(p => p.Id.EndsWith("bearing")), p =>
            {
                Assert.Equal(30, p.Size[0], 7);
                Assert.Equal(45, p.Local.Radius, 7);
                Assert.Equal(30, p.Local.InnerRadius, 7);
            });
            var wider = Nested.ResolveAll(spec, new SpecResolver(spec, new TypeSpec { Name = "Wider", Values = { ["Shaft Diameter"] = 80 } }));
            Assert.Equal(20, wider.First(p => p.Id.EndsWith("drive-bearing")).Size[0], 7);
            Assert.Equal(60, wider.First(p => p.Id.EndsWith("drive-bearing")).Local.Radius, 7);
            var longer = Nested.ResolveAll(spec, new SpecResolver(spec, new TypeSpec { Name = "Longer", Values = { ["Shaft Length"] = 400 } }));
            Assert.Equal(40, longer.First(p => p.Id.EndsWith("drive-bearing")).Size[0], 7);
            Assert.Equal(30, longer.First(p => p.Id.EndsWith("drive-bearing")).Local.Radius, 7);
            Assert.Empty(ParametricDesign.Check(spec));
            // Recovery can run again on saved specifications without duplicating parent parameters.
            string json = spec.ToJson(false);
            Assert.True(SpecValidator.Validate(spec, recoverNestedLinks: true).Ok);
            Assert.Equal(json, spec.ToJson(false));
        }

        [Fact]
        public void ASelectedChildDimensionCanBecomeAParentInputWhenMissingFromTheHost()
        {
            var spec = Spindle();
            spec.ParameterControl = "all";
            // In all-manual mode, an unmatched independent child input should become editable in the parent.
            var validation = SpecValidator.Validate(spec, recoverNestedLinks: true);
            Assert.True(validation.Ok, validation.ToString());
            var n = spec.Nested[0];
            string name = (string)n.Values["Bearing Width"];
            var parent = Assert.Single(spec.Parameters, p => p.Name == name);
            Assert.Null(parent.Formula);
            Assert.Contains(name, ParametricDesign.MainInputs(spec));
            var probe = new TypeSpec { Name = "Probe", Values = { [name] = 25 } };
            var bearing = Nested.ResolveAll(spec, new SpecResolver(spec, probe)).First(p => p.Id.EndsWith("drive-bearing"));
            Assert.Equal(25, bearing.Size[0]);
        }

        [Fact]
        public void ExistingLookupAssociationAndNamedPlaneDependenciesAreKept()
        {
            var spec = Spindle();
            spec.Category = "Pipe Accessories";
            spec.PartType = "ValveNormal";
            spec.Connectors = new List<ConnectorSpec>
            {
                new ConnectorSpec { Domain = "pipe", At = new List<JToken> { 0, 0, 0 }, Direction = "-x", Diameter = "Shaft Diameter" },
                new ConnectorSpec { Domain = "pipe", At = new List<JToken> { "Shaft Length", 0, 0 }, Direction = "+x", Diameter = "Shaft Diameter" }
            };
            var parameter = spec.Parameters.Single(p => p.Name == "Bearing Outer Diameter");
            parameter.Formula = null;
            spec.Lookups = new List<LookupSpec> { new LookupSpec { Name = "Manufacturer", Key = "Shaft Diameter",
                Columns = new List<string> { parameter.Name }, Rows = new Dictionary<string, List<double>> {
                    ["40"] = new List<double> { 60 }, ["60"] = new List<double> { 92 } } } };
            var n = spec.Nested[0];
            n.Values["Bearing Outside Diameter"] = parameter.Name;
            n.Spec.Planes.Add(new PlaneSpec { Name = "Active Length", Axis = "x", Offset = "Active Length" });
            n.Spec.Solids[0].Range[1] = "Active Length";
            var validation = SpecValidator.Validate(spec, recoverNestedLinks: true);
            Assert.True(validation.Ok, validation.ToString());
            Assert.Equal(parameter.Name, (string)n.Values["Bearing Outside Diameter"]);
            Assert.Equal("Shaft Length", (string)n.Values["Active Length"]);
            var bearing = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[1])).First(p => p.Id.EndsWith("drive-bearing"));
            Assert.Equal(46, bearing.Local.Radius);
            Assert.Empty(ParametricDesign.Check(spec));
        }

        [Fact]
        public void RecoveryDoesNotCreateAnAssociationToUnrelatedInstanceCounts()
        {
            var spec = Spindle();
            var n = spec.Nested[0];
            n.Spec.Parameters.Add(new ParamSpec { Name = "Fixed Rotation", Kind = ParamKinds.Angle, Value = 15 });
            n.Spec.Solids[0].Rotate = new RotateSpec { Axis = "x", Angle = "Fixed Rotation", About = new List<JToken> { 0, 0, 0 } };
            Assert.True(SpecValidator.Validate(spec, recoverNestedLinks: true).Ok);
            string name = (string)n.Values["Fixed Rotation"];
            var parent = spec.Parameters.Single(p => p.Name == name);
            Assert.Equal(ParamKinds.Angle, parent.Kind);
            Assert.Equal("15", parent.Formula);
            Assert.Empty(ParametricDesign.Check(spec));
        }

        [Fact]
        public void ParentReferencesUsedDirectlyInChildGeometryAreDeclaredAndAssociated()
        {
            var spec = Spindle();
            var n = spec.Nested[0];
            n.Spec.Parameters.RemoveAll(p => p.Name == "Shaft Diameter" || p.Name == "Active Length");
            n.Values["Shaft Diameter"] = "Shaft Diameter";
            n.Values["Active Length"] = "Shaft Length";
            var validation = SpecValidator.Validate(spec, recoverNestedLinks: true);
            Assert.True(validation.Ok, validation.ToString());
            Assert.Contains(n.Spec.Parameters, p => p.Name == "Shaft Diameter" && p.Instance);
            Assert.Contains(n.Spec.Parameters, p => p.Name == "Active Length" && p.Instance);
            Assert.Equal("Shaft Diameter", (string)n.Values["Shaft Diameter"]);
            Assert.Equal("Shaft Length", (string)n.Values["Active Length"]);
            Assert.Empty(ParametricDesign.Check(spec));
        }

        [Fact]
        public void BearingBorePrefersTheShaftDiameterOverTheBearingOutsideDimension()
        {
            var spec = Spindle();
            var n = spec.Nested[0];
            n.Spec.Parameters.RemoveAll(p => p.Name == "Bore Radius");
            n.Values.Remove("Bore Radius");
            n.Spec.Parameters.Add(new ParamSpec { Name = "Bearing Bore Diameter", Value = 40 });
            foreach (var solid in n.Spec.Solids.Where(s => s.Id.EndsWith("bearing"))) solid.InnerRadius = "Bearing Bore Diameter/2";
            Assert.True(SpecValidator.Validate(spec, recoverNestedLinks: true).Ok);
            Assert.Equal("Shaft Diameter", (string)n.Values["Bearing Bore Diameter"]);
            Assert.Empty(ParametricDesign.Check(spec));
        }

        [Fact]
        public void EveryNestedAssemblyAndItsFallbackReceivesAssociations()
        {
            var spec = Spindle();
            var second = JObject.FromObject(spec.Nested[0]).ToObject<NestedSpec>();
            second.Id = "second-spindle";
            second.Fallback = JObject.FromObject(spec.Nested[0]).ToObject<NestedSpec>();
            second.Fallback.Id = "second-spindle-fallback";
            spec.Nested.Add(second);
            var validation = SpecValidator.Validate(spec, recoverNestedLinks: true);
            Assert.True(validation.Ok, validation.ToString());
            foreach (var part in new[] { spec.Nested[0], second, second.Fallback })
            {
                Assert.Equal("Shaft Diameter", (string)part.Values["Shaft Diameter"]);
                Assert.Equal("Shaft Length", (string)part.Values["Active Length"]);
                Assert.Contains("Shaft Length", (string)part.Values["Bearing Width"]);
            }
            Assert.Empty(ParametricDesign.Check(spec));
        }
    }
}
