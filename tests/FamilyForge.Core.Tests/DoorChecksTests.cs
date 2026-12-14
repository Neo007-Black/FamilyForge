using System.Collections.Generic;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class DoorChecksTests
    {
        [Fact]
        public void WarnsWhenDoorSwingOnlyChangesThePlanSymbol()
        {
            var spec = Door();
            spec.Symbols = new List<SymbolSpec>
            {
                new SymbolSpec { Kind = "arc", Angle = new List<JToken> { new JValue(0), new JValue("Swing Angle") } }
            };

            var report = SpecChecks.Run(spec);

            Assert.Contains(report.Notes, note => note.Contains("does not drive 3D door rotation"));
            Assert.DoesNotContain(report.Passed, check => check == "All parts connect.");
        }

        [Fact]
        public void RecognizesDoorSwingThroughAnAngleFormula()
        {
            var spec = Door();
            spec.Parameters.Add(new ParamSpec { Name = "Leaf Turn", Kind = ParamKinds.Angle, Formula = "Swing Angle + 5" });
            spec.Solids[0].Rotate = new RotateSpec { Axis = "z", Angle = new JValue("Leaf Turn") };

            Assert.DoesNotContain(SpecChecks.Run(spec).Notes, note => note.Contains("does not drive 3D door rotation"));
        }

        private static FamilySpec Door() => new FamilySpec
        {
            Category = "Doors",
            Parameters = new List<ParamSpec>
            {
                new ParamSpec { Name = "Swing Angle", Kind = ParamKinds.Angle, Value = new JValue(30) },
            },
            Solids = new List<SolidSpec>
            {
                new SolidSpec
                {
                    Id = "leaf",
                    X = new List<JToken> { new JValue(-400), new JValue(400) },
                    Y = new List<JToken> { new JValue(-20), new JValue(20) },
                    Z = new List<JToken> { new JValue(5), new JValue(2000) },
                },
            },
        };
    }
}
