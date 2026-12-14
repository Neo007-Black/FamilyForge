using System;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class GeometryEditTests
    {
        private static FamilySpec Panel() => JsonConvert.DeserializeObject<FamilySpec>(
            """
            {
              "name":"Review Test Panel", "category":"Air Terminals", "templateKind":"wall based",
              "mode":"parametric",
              "parameters":[
                {"name":"Width","kind":"length","value":200},
                {"name":"Height","kind":"length","value":200},
                {"name":"Diameter","kind":"length","value":80}
              ],
              "planes":[{"name":"Guide","axis":"y","offset":-5}],
              "solids":[
                {"id":"panel","kind":"box","x":[100,"100 + Width"],"y":[-80,0],"z":[100,"100 + Height"]},
                {"id":"witness","kind":"box","x":[-180,-140],"y":[-80,0],"z":[100,130]}
              ],
              "connectors":[{"id":"duct","domain":"duct","system":"SupplyAir","shape":"round",
                "at":["100 + Width / 2",-40,"100 + Height"],"direction":"+z","diameter":"Diameter","flow":"in"}],
              "types":[
                {"name":"Small","values":{"Width":200,"Height":200,"Diameter":80}},
                {"name":"Large","values":{"Width":260,"Height":250,"Diameter":100}}
              ]
            }
            """);

        private static JObject Edit(string action, params string[] parts)
        {
            var picks = new JArray();
            foreach (string part in parts) picks.Add(new JObject { ["id"] = part });
            return new JObject { ["action"] = action, ["parts"] = picks };
        }

        [Fact]
        public void MoveResizeAndReloadPreserveFormulasAndConnectorAcrossTypes()
        {
            var original = Panel();
            var before = original.ToJson();
            var move = Edit("move", "panel");
            move["offset"] = new JArray(40, 0, 20);
            var moved = SpecEdits.ApplyGeometryEdit(original, move);
            var resize = Edit("resize", "panel");
            resize["axis"] = "z"; resize["face"] = "max"; resize["delta"] = 20;
            var edited = SpecEdits.ApplyGeometryEdit(moved, resize);
            var reloaded = JsonConvert.DeserializeObject<FamilySpec>(edited.ToJson());

            Assert.Equal(before, original.ToJson());
            Assert.True(JToken.DeepEquals(JObject.FromObject(original.Solids[1]), JObject.FromObject(reloaded.Solids[1])));
            Assert.Contains("Width", reloaded.Solids[0].X[1].Value<string>());
            Assert.Contains("Height", reloaded.Solids[0].Z[1].Value<string>());
            Assert.True(JToken.DeepEquals(PreviewScene.Build(edited), PreviewScene.Build(reloaded)));
            for (int index = 0; index < reloaded.Types.Count; index++)
            {
                var resolver = new SpecResolver(reloaded, reloaded.Types[index]);
                var part = resolver.Resolve(reloaded.Solids[0]);
                var connector = Connectors.Resolve(reloaded.Connectors[0], resolver, "duct");
                Assert.Equal(new double[] { 140, -80, 120 }, part.Min);
                Assert.Equal(index == 0 ? new double[] { 340, 0, 340 } : new double[] { 400, 0, 390 }, part.Max);
                Assert.Equal(index == 0 ? new double[] { 240, -40, 340 } : new double[] { 270, -40, 390 }, connector.At);
                Assert.Equal(index == 0 ? 80 : 100, connector.Diameter);
                Assert.Equal(new double[] { 0, 0, 1 }, connector.Dir);
                Assert.Equal("SupplyAir", reloaded.Connectors[0].System);
            }
        }

        [Fact]
        public void MultiPartMoveAffectsBothBoxesAndOnlyOneConnector()
        {
            var edit = Edit("move", "panel", "witness");
            edit["offset"] = new JArray(40, 0, 20);
            var changed = SpecEdits.ApplyGeometryEdit(Panel(), edit);
            var resolver = new SpecResolver(changed, changed.Types[0]);
            Assert.Equal(new double[] { -140, -80, 120 }, resolver.Resolve(changed.Solids[1]).Min);
            Assert.Single(changed.Connectors);
            Assert.Equal(new double[] { 240, -40, 320 }, Connectors.Resolve(changed.Connectors[0], resolver, "duct").At);
        }

        [Fact]
        public void AlignAndMoveKeepReferencePlaneAndNativeDimension()
        {
            var align = Edit("alignLock", "witness");
            align["axis"] = "y"; align["face"] = "max"; align["plane"] = "Guide";
            var aligned = SpecEdits.ApplyGeometryEdit(Panel(), align);
            Assert.Equal("Guide", aligned.Solids[1].Y[1].Value<string>());
            var move = Edit("move", "witness");
            move["offset"] = new JArray(0, -10, 0);
            var moved = SpecEdits.ApplyGeometryEdit(aligned, move);
            var dim = Assert.Single(moved.Dimensions);
            Assert.Equal("Guide", dim.From);
            Assert.Equal(dim.To, moved.Solids[1].Y[1].Value<string>());
            Assert.Equal(-15, new SpecResolver(moved, moved.Types[0]).Resolve(moved.Solids[1]).Max[1]);
        }

        [Fact]
        public void QuarterTurnSwapsNumericAxesWithoutMovingCenter()
        {
            var rotate = Edit("rotate", "witness");
            rotate["axis"] = "z"; rotate["angle"] = 90;
            var changed = SpecEdits.ApplyGeometryEdit(Panel(), rotate);
            var box = new SpecResolver(changed, changed.Types[0]).Resolve(changed.Solids[1]);
            Assert.Equal(new double[] { -200, -60, 100 }, box.Min);
            Assert.Equal(new double[] { -120, -20, 130 }, box.Max);
        }

        [Theory]
        [InlineData("bad-resize")]
        [InlineData("non-finite")]
        [InlineData("duplicate")]
        [InlineData("off-center")]
        [InlineData("formula-crosses-datum")]
        public void InvalidEditsRejectAtomically(string test)
        {
            var spec = Panel();
            var edit = Edit("move", "panel");
            edit["offset"] = new JArray(0, 0, 20);
            switch (test)
            {
                case "bad-resize":
                    edit = Edit("resize", "panel");
                    edit["axis"] = "z"; edit["face"] = "max"; edit["delta"] = -10000;
                    break;
                case "non-finite":
                    edit["offset"] = new JArray(0, double.NaN, 0);
                    break;
                case "duplicate":
                    edit["parts"] = Edit("move", "panel", "Panel")["parts"];
                    break;
                case "off-center":
                    spec.Connectors[0].At[1] = -30;
                    break;
                case "formula-crosses-datum":
                    edit["offset"] = new JArray(-340, 0, 0);
                    break;
            }
            string before = spec.ToJson();
            Assert.Throws<FormatException>(() => SpecEdits.ApplyGeometryEdit(spec, edit));
            Assert.Equal(before, spec.ToJson());
        }
    }
}
