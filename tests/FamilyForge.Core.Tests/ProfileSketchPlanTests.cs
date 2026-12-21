using System;
using System.Collections.Generic;
using System.Linq;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class ProfileSketchPlanTests
    {
        private static FamilySpec DiffuserSpec() => new FamilySpec
        {
            Name = "Round Diffuser",
            Parameters = { new ParamSpec { Name = "Duct Nominal Size", Value = 100, Min = 100, Max = 600, Instance = true } },
            Types = { new TypeSpec { Name = "Default" } },
            Solids = { new SolidSpec { Id = "outer_flange", Kind = SolidKinds.Revolve, Axis = "z", Profile = new List<List<JToken>>
                {
                    new List<JToken> { "Duct Nominal Size * 0.8", 0 },
                    new List<JToken> { "Duct Nominal Size * 0.8", "Duct Nominal Size * 0.02" },
                    new List<JToken> { "Duct Nominal Size * 0.7", "Duct Nominal Size * 0.096" },
                    new List<JToken> { "Duct Nominal Size * 0.68", "Duct Nominal Size * 0.096" },
                    new List<JToken> { "Duct Nominal Size * 0.76", "Duct Nominal Size * 0.02" },
                    new List<JToken> { "Duct Nominal Size * 0.76", 0 }
                } } }
        };

        private static void AssertEveryCoordinateCovered(ProfileSketchLoop loop)
        {
            for (int i = 0; i < loop.Points.Count; i++)
                for (int coordinate = 0; coordinate < 2; coordinate++)
                {
                    var matches = loop.Constraints.Where(c => c.Coordinate == coordinate &&
                        (c.Vertex == i || c.AlongEdge && (c.Vertex + 1) % loop.Points.Count == i)).ToList();
                    var constraint = Assert.Single(matches);
                    Assert.Equal(loop.Points[i][coordinate], constraint.Expression);
                }
        }

        [Fact]
        public void RevolveConstrainsInternalRadiiAndSlopedVerticesAtEveryDiffuserSize()
        {
            var spec = DiffuserSpec();
            var prepared = Flex.Prepare(spec, out _);
            var plan = ProfileSketchPlan.ForSolid(prepared, prepared.Solids[0]);
            Assert.True(plan.IsDriven(prepared));
            var loop = Assert.Single(plan.Loops);
            AssertEveryCoordinateCovered(loop);
            Assert.Contains(loop.Constraints, c => !c.AlongEdge && c.Coordinate == 0);
            Assert.Contains(loop.Constraints, c => c.AlongEdge && c.Coordinate == 1);
            foreach (int size in new[] { 100, 120, 150, 225, 250, 350, 475, 550, 600 })
            {
                var type = new TypeSpec { Name = "Probe", Values = { ["Duct Nominal Size"] = size } };
                var resolver = new SpecResolver(prepared, type);
                var resolved = resolver.Resolve(prepared.Solids[0]);
                for (int vertex = 0; vertex < loop.Points.Count; vertex++)
                    for (int coordinate = 0; coordinate < 2; coordinate++)
                        Assert.Equal(resolved.Points[vertex][coordinate], resolver.Eval(new JValue(loop.Points[vertex][coordinate])), 7);
                double outer = resolver.Eval(new JValue(loop.Points[0][0]));
                double inner = resolver.Eval(new JValue(loop.Points[5][0]));
                Assert.Equal(size * 0.04, outer - inner, 7);
            }
        }

        [Fact]
        public void ExtrusionUsesTheSameConstraintsForOuterAndInternalLoops()
        {
            var spec = DiffuserSpec();
            var s = new SolidSpec { Kind = SolidKinds.Extrude, Plane = "yz", Range = new List<JToken> { 0, 10 },
                Profile = new List<List<JToken>> { new List<JToken> { "-Duct Nominal Size", 0 }, new List<JToken> { 0, 0 },
                    new List<JToken> { "Duct Nominal Size", 0 }, new List<JToken> { "Duct Nominal Size", "Duct Nominal Size/2" },
                    new List<JToken> { "-Duct Nominal Size", "Duct Nominal Size/2" } },
                Holes = new List<List<List<JToken>>> { new List<List<JToken>> { new List<JToken> { "-Duct Nominal Size/4", "Duct Nominal Size/8" },
                    new List<JToken> { "Duct Nominal Size/4", "Duct Nominal Size/8" }, new List<JToken> { 0, "Duct Nominal Size/3" } } } };
            var plan = ProfileSketchPlan.ForSolid(spec, s, 10);
            Assert.Equal(new[] { 1, 2 }, plan.Axes);
            Assert.Equal(2, plan.Loops.Count);
            foreach (var loop in plan.Loops) AssertEveryCoordinateCovered(loop);
            var resolver = new SpecResolver(spec, new TypeSpec { Name = "Large", Values = { ["Duct Nominal Size"] = 600 } });
            Assert.Equal(-140, resolver.Eval(new JValue(plan.Loops[1].Points[0][0])), 7);
            Assert.Equal(75, resolver.Eval(new JValue(plan.Loops[1].Points[0][1])), 7);
            Assert.True(plan.Datum(spec, 0) < -590);
        }

        [Fact]
        public void LoftRectangleRetainsIndependentWidthHeightAndCenterFormulas()
        {
            var spec = DiffuserSpec();
            var section = new LoftSection { Center = new List<JToken> { "Duct Nominal Size/10", 0 },
                Size = new List<JToken> { "Duct Nominal Size*2", "Duct Nominal Size/2" }, Z = 100 };
            var plan = ProfileSketchPlan.ForLoftSection(spec, section, 5);
            var loop = Assert.Single(plan.Loops);
            AssertEveryCoordinateCovered(loop);
            var resolver = new SpecResolver(spec, new TypeSpec { Name = "Large", Values = { ["Duct Nominal Size"] = 600 } });
            Assert.Equal(-540, resolver.Eval(new JValue(loop.Points[0][0])), 7);
            Assert.Equal(660, resolver.Eval(new JValue(loop.Points[1][0])), 7);
            Assert.Equal(-145, resolver.Eval(new JValue(loop.Points[0][1])), 7);
            Assert.Equal(155, resolver.Eval(new JValue(loop.Points[2][1])), 7);
        }

        [Fact]
        public void HorizontalRevolutionUsesItsOwnAxisAndTransverseCenter()
        {
            var spec = DiffuserSpec();
            var solid = spec.Solids[0];
            solid.Axis = "x";
            solid.Center = new List<JToken> { "Duct Nominal Size/10", 0 };
            var plan = ProfileSketchPlan.ForSolid(spec, solid, 5);
            Assert.Equal(new[] { 1, 0 }, plan.Axes);
            var resolver = new SpecResolver(spec, spec.Types[0]);
            Assert.Equal(15, resolver.Eval(new JValue(plan.RevolutionAxis)), 7);
            Assert.Equal(95, resolver.Eval(new JValue(plan.Loops[0].Points[0][0])), 7);
        }

        [Fact]
        public void CircularProfilesKeepOuterAndInnerRadiiAndRevolveAxialPosition()
        {
            var spec = DiffuserSpec();
            var tube = new SolidSpec { Kind = SolidKinds.Revolve, Axis = "z", Bend = "Duct Nominal Size*2",
                Radius = "Duct Nominal Size/4", InnerRadius = "Duct Nominal Size/4-2", Range = new List<JToken> { "Duct Nominal Size/10" } };
            var plan = ProfileSketchPlan.ForSolid(spec, tube);
            Assert.True(plan.IsDriven(spec));
            Assert.Equal(2, plan.Circles.Count);
            var resolver = new SpecResolver(spec, new TypeSpec { Name = "Large", Values = { ["Duct Nominal Size"] = 600 } });
            Assert.Equal(1200, resolver.Eval(new JValue(plan.Circles[0].Center[0])), 7);
            Assert.Equal(60, resolver.Eval(new JValue(plan.Circles[0].Center[1])), 7);
            Assert.Equal(150, resolver.Eval(new JValue(plan.Circles[0].Radius)), 7);
            Assert.Equal(148, resolver.Eval(new JValue(plan.Circles[1].Radius)), 7);
        }

        [Fact]
        public void ReviewedTemplateOriginMovesEveryProfileCoordinateExactlyOnce()
        {
            var spec = DiffuserSpec();
            var solid = new SolidSpec { Kind = SolidKinds.Revolve, Axis = "z", Bend = 100, Radius = 20, InnerRadius = 18,
                Range = new List<JToken> { 10 } };
            var plan = ProfileSketchPlan.ForSolid(spec, solid).Translate(new[] { 50d, 80d, 30d });
            var resolver = new SpecResolver(spec, spec.Types[0]);
            Assert.Equal(50, resolver.Eval(new JValue(plan.RevolutionAxis)), 7);
            foreach (var circle in plan.Circles)
            {
                Assert.Equal(150, resolver.Eval(new JValue(circle.Center[0])), 7);
                Assert.Equal(40, resolver.Eval(new JValue(circle.Center[1])), 7);
            }
            var loopPlan = ProfileSketchPlan.ForSolid(spec, spec.Solids[0]).Translate(new[] { 50d, 80d, 30d });
            AssertEveryCoordinateCovered(Assert.Single(loopPlan.Loops));
            Assert.Equal(130, resolver.Eval(new JValue(loopPlan.Loops[0].Points[0][0])), 7);
            Assert.Equal(30, resolver.Eval(new JValue(loopPlan.Loops[0].Points[0][1])), 7);
        }

        [Fact]
        public void StraightSweepMapsItsLocalProfileToTheWorldFrame()
        {
            var spec = DiffuserSpec();
            var section = new LoftSection { Size = new List<JToken> { "Duct Nominal Size/2", "Duct Nominal Size/4" } };
            var plan = ProfileSketchPlan.ForSweepSection(spec, section, null, new List<JToken> { 0, "Duct Nominal Size/10", 0 },
                new[] { 1, 2 }, new[] { -1, 1 }, 5);
            var loop = Assert.Single(plan.Loops);
            AssertEveryCoordinateCovered(loop);
            var resolver = new SpecResolver(spec, spec.Types[0]);
            Assert.Equal(40, resolver.Eval(new JValue(loop.Points[0][0])), 7);
            Assert.Equal(-12.5, resolver.Eval(new JValue(loop.Points[0][1])), 7);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RoundedAndBentSheetSketchesFollowOriginalFilletGeometry(bool sheet)
        {
            var spec = DiffuserSpec();
            var solid = new SolidSpec { Id = "profile", Kind = SolidKinds.Extrude, Plane = "xy", Range = new List<JToken> { 0, 10 },
                Profile = sheet ? new List<List<JToken>> { new List<JToken> { 0, 0 }, new List<JToken> { "Duct Nominal Size", 0 },
                    new List<JToken> { "Duct Nominal Size", "Duct Nominal Size/2" } } :
                    new List<List<JToken>> { new List<JToken> { 0, 0, "Duct Nominal Size/10" },
                        new List<JToken> { "Duct Nominal Size", 0, "Duct Nominal Size/10" },
                        new List<JToken> { "Duct Nominal Size", "Duct Nominal Size/2", "Duct Nominal Size/10" },
                        new List<JToken> { 0, "Duct Nominal Size/2", "Duct Nominal Size/10" } },
                Thickness = sheet ? new JValue("Duct Nominal Size/50") : null };
            var plan = ProfileSketchPlan.ForSolid(spec, solid);
            var loop = Assert.Single(plan.Loops);
            Assert.NotEmpty(loop.Arcs);
            AssertEveryCoordinateCovered(loop);
            foreach (int size in new[] { 100, 150, 350, 600 })
            {
                var resolver = new SpecResolver(spec, new TypeSpec { Name = "Probe", Values = { ["Duct Nominal Size"] = size } });
                var native = Curves.Fillet2D(resolver.Resolve(solid).Points);
                Assert.Equal(native.Count, loop.Points.Count);
                for (int i = 0; i < loop.Points.Count; i++)
                {
                    var a = loop.Points[i].Select(f => resolver.Eval(new JValue(f))).ToArray();
                    var b = loop.Points[(i + 1) % loop.Points.Count].Select(f => resolver.Eval(new JValue(f))).ToArray();
                    bool Near(double[] p, double[] q) => Math.Abs(p[0] - q[0]) < 1e-6 && Math.Abs(p[1] - q[1]) < 1e-6;
                    Assert.Contains(native, s => s.IsArc == loop.Arcs.ContainsKey(i) && Near(s.A, a) && Near(s.B, b));
                }
            }
        }
    }
}
