using System;
using System.Collections.Generic;
using System.Linq;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class HardwareRadialTests
    {
        private static FamilySpec Fixture() => JsonConvert.DeserializeObject<FamilySpec>(@"{
          ""name"": ""Gate valve"", ""mode"": ""parametric"", ""category"": ""Pipe Accessories"", ""partType"": ""ValveNormal"",
          ""connectors"": [
            {""domain"": ""pipe"", ""at"": [-20,0,0], ""direction"": ""-x"", ""diameter"": ""Diameter""},
            {""domain"": ""pipe"", ""at"": [20,0,0], ""direction"": ""+x"", ""diameter"": ""Diameter""}
          ],
          ""parameters"": [
            {""name"": ""Diameter"", ""value"": 20, ""min"": 15, ""max"": 100, ""instance"": true},
            {""name"": ""Spoke Count"", ""kind"": ""integer"", ""value"": 8, ""min"": 2, ""max"": 8, ""instance"": true}
          ],
          ""solids"": [
            {""id"": ""handwheel_rim"", ""kind"": ""cylinder"", ""center"": [0,0], ""radius"": ""Diameter*1.5"", ""innerRadius"": ""Diameter*1.3"", ""range"": [10,15]},
            {""id"": ""handwheel_spoke"", ""kind"": ""box"", ""x"": [""Diameter/2"", ""Diameter*1.5""], ""y"": [-2,2], ""z"": [10,15],
             ""repeat"": {""count"": ""Spoke Count"",""axis"": ""z"", ""center"": [0,0,0], ""angle"":360}},
            {""id"": ""packing_nut"", ""kind"": ""polygon"", ""center"": [0,0], ""sides"":6, ""acrossFlats"": ""Diameter/2"", ""innerRadius"": ""Diameter/8"", ""range"": [2,7]}
          ]
        }");

        [Fact]
        public void AccessoryHardwareRequiresWholeWheelAndSeparateNut()
        {
            var spec = Fixture();
            SpecValidator.Validate(spec);
            var errors = HardwareNesting.Check(spec);
            Assert.Contains(errors, e => e.Contains("packing_nut"));
            Assert.Contains(errors, e => e.Contains("handwheel_rim"));
            Assert.Contains(errors, e => e.Contains("handwheel_spoke"));
            spec.Category = "Furniture";
            Assert.Single(HardwareNesting.Check(spec));
        }

        [Fact]
        public void LegacyNutAndCircularSeedKeepGeometryAndDriverLinks()
        {
            var spec = Fixture();
            SpecValidator.Validate(spec);
            var prepared = HardwareNesting.Prepare(spec);
            Assert.Single(prepared.Solids);
            Assert.Equal(2, prepared.Nested.Count);
            var validation = SpecValidator.Validate(prepared);
            Assert.True(validation.Ok, validation.ToString());
            var nested = Nested.ResolveAll(prepared, new SpecResolver(prepared, prepared.Types[0]));
            Assert.Equal(9, nested.Count);
            var nut = prepared.Nested.Single(n => n.Id == "packing_nut");
            Assert.Equal("nut", nut.ComponentRole);
            Assert.Equal("Diameter", nut.Values["Diameter"].Value<string>());
            Assert.Same(nut.Spec, HardwareNesting.Prepare(nut.Spec, true));
            Assert.Equal(8, nested.Count(n => n.NestId == "handwheel_spoke"));
        }

        [Fact]
        public void FullCircleDomainAndPitchCoverEveryDeclaredCount()
        {
            var spec = Fixture();
            SpecValidator.Validate(spec);
            var repeat = spec.Solids.Single(s => s.Repeat != null).Repeat;
            Assert.Equal(Enumerable.Range(2, 7), RadialPatterns.Counts(spec, repeat));
            Assert.Equal(180, RadialPatterns.MemberAngle(360, 2));
            Assert.Equal(120, RadialPatterns.MemberAngle(360, 3));
            Assert.Equal(45, RadialPatterns.MemberAngle(360, 8));
            Assert.Equal(-45, RadialPatterns.MemberAngle(-360, 8));
            var copies = new SpecResolver(spec, spec.Types[0]).ResolveAll(spec.Solids.Single(s => s.Repeat != null));
            Assert.Equal(copies[0].BoxMin, copies[1].BoxMin);
            Assert.Equal(copies[0].BoxMax, copies[1].BoxMax);
            Assert.Equal(45, copies[1].RotDeg);
        }

        [Fact]
        public void NonVerticalNutCopiesRotateTheirGeometryWithTheFlangeAxis()
        {
            var spec = Fixture();
            SpecValidator.Validate(spec);
            var nut = HardwareNesting.Seed(spec, spec.Solids.Single(s => s.Id == "packing_nut"));
            nut.Placements[0].Repeat = new RepeatSpec { Count = 4, Axis = "y", Angle = 360 };
            spec.Nested = new List<NestedSpec> { nut };
            var parts = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[0]));
            Assert.Equal(1, parts[1].NestRadialAxis);
            Assert.Equal(90, parts[1].NestRadialDeg);
            Assert.Equal(2, RadialPatterns.NativeMinimum - 1);
        }

        [Fact]
        public void OrientedNutSeedKeepsRotatedCenterAndAcrossFlatsFormula()
        {
            var seed = new FamilySpec { Name = "Flange nut", Parameters =
                { new ParamSpec { Name = "Bolt Radius", Value = 40 }, new ParamSpec { Name = "Flats", Value = 14 } },
                Solids = { new SolidSpec { Id = "nut", Kind = SolidKinds.Polygon, Axis = "y", Center =
                    new List<JToken> { "Bolt Radius", 0 }, AcrossFlats = "Flats", Sides = 6, Range = new List<JToken> { 6, "6+Flats/4" } } },
                Types = { new TypeSpec { Name = "Default" } } };
            var rotated = RadialPatterns.OrientedComponent(seed, "y", 90);
            var probe = new TypeSpec { Name = "Larger", Values = { ["Bolt Radius"] = 50, ["Flats"] = 20 } };
            var shape = new SpecResolver(rotated, probe).Resolve(rotated.Solids[0]);
            Assert.Equal(0, shape.Center[0], 6);
            Assert.Equal(-50, shape.Center[1], 6);
            Assert.Equal(-90, shape.Rotation, 6);
            Assert.Equal(20 / 2d / Math.Cos(Math.PI / 6), shape.Radius, 6);
            var centered = RadialPatterns.CenterProfileComponents(rotated, "y");
            Assert.True(SpecValidator.Validate(centered).Ok);
            Assert.Empty(centered.Solids);
            var part = Assert.Single(Nested.ResolveAll(centered, new SpecResolver(centered, probe)));
            Assert.Equal(new[] { 0d, 0d }, part.Local.Center);
            Assert.Equal(6, part.NestAt[1], 6);
            Assert.Equal(-50, part.NestAt[2], 6);
            Assert.Equal(shape.Radius, part.Local.Radius, 6);
            Assert.Equal(0, part.Local.RangeStart, 6);
            Assert.Equal(5, part.Local.RangeEnd, 6);
            Assert.Equal(shape.Min[1], part.Min[1], 6);
            Assert.Equal(shape.Max[1], part.Max[1], 6);
            Assert.Equal(shape.Min[2], part.Min[2], 6);
            Assert.Equal(shape.Max[2], part.Max[2], 6);
        }

        [Fact]
        public void HorizontalMemberInsertionFollowsBoltDiameterAtEveryOrientation()
        {
            var spec = Fixture();
            Assert.True(SpecValidator.Validate(spec).Ok);
            var placement = new PlacementSpec { At = new List<JToken> { "Diameter/2", 6, 0 },
                Repeat = new RepeatSpec { Axis = "y", Count = 8, Angle = 360 } };
            var copies = Enumerable.Range(0, 8).Select(i => (id: "flange_nut", placement: RadialPatterns.OrientedPlacement(spec, placement, 45 * i))).ToList();
            var prepared = Flex.Prepare(spec, out _, copies);
            Assert.True(SpecValidator.Validate(prepared).Ok);
            foreach (var diameter in new[] { 15, 20, 25, 32, 40, 50, 65, 80, 100 })
            {
                var type = new TypeSpec { Name = "Probe", Values = { ["Diameter"] = diameter } };
                var resolver = new SpecResolver(prepared, type);
                for (int i = 0; i < copies.Count; i++)
                {
                    var p = copies[i].placement.At.Select(resolver.Bound).ToArray();
                    double angle = i * Math.PI / 4;
                    Assert.Equal(diameter / 2d * Math.Cos(angle), p[0], 6);
                    Assert.Equal(6, p[1], 6);
                    Assert.Equal(-diameter / 2d * Math.Sin(angle), p[2], 6);
                }
            }
            Assert.True(prepared.Planes.Count > spec.Planes.Count);
        }

        [Fact]
        public void LookupDrivenBoltCountsUseTheManufacturerRows()
        {
            var spec = Fixture();
            spec.Parameters.Single(p => p.Name == "Spoke Count").Min = null;
            spec.Parameters.Single(p => p.Name == "Spoke Count").Max = null;
            spec.Lookups = new List<LookupSpec> { new LookupSpec { Name = "Size Schedule", Key = "Diameter",
                Columns = new List<string> { "Spoke Count" }, Rows = new Dictionary<string, List<double>>
                {
                    ["15"] = new List<double> { 4 }, ["20"] = new List<double> { 8 }, ["100"] = new List<double> { 12 }
                } } };
            SpecValidator.Validate(spec);
            Assert.Equal(new[] { 4, 8, 12 }, RadialPatterns.Counts(spec, spec.Solids.Single(s => s.Repeat != null).Repeat));
        }
    }
}
