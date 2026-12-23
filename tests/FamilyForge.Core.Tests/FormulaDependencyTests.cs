using System;
using System.Linq;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class FormulaDependencyTests
    {
        private static FamilySpec Damper() => JsonConvert.DeserializeObject<FamilySpec>(@"{
            'name':'Circular Air Duct Damper', 'category':'Generic Models', 'mode':'parametric',
            'parameters':[
                {'name':'Nominal Diameter','kind':'length','value':100},
                {'name':'Wall Thickness','kind':'length','formula':'IF(Nominal Diameter <= 315 mm, 1 mm, IF(Nominal Diameter < 500, 1.2, 1.5))'},
                {'name':'Collar Thickness','kind':'length','formula':'max(Wall Thickness, 1 mm)'},
                {'name':'Band Thickness','kind':'length','formula':'clamp(Nominal Diameter*0.005, 1, 3)'},
                {'name':'Body Radius','kind':'length','formula':'Nominal Diameter/2'},
                {'name':'Bore Radius','kind':'length','formula':'Body Radius - Wall Thickness'},
                {'name':'Blade Clearance','kind':'length','formula':'max(2, Nominal Diameter*0.01)'},
                {'name':'Blade Radius','kind':'length','formula':'Bore Radius - Blade Clearance'},
                {'name':'Blade Thickness','kind':'length','formula':'if(Nominal Diameter>=500, 2, 1)'},
                {'name':'Actuator Scale','kind':'number','formula':'clamp(Nominal Diameter/200 mm, 0.5, 2)'},
                {'name':'Shaft Diameter','kind':'length','formula':'max(6, Nominal Diameter*0.025)'},
                {'name':'Shaft Length','kind':'length','formula':'Nominal Diameter+2*Collar Thickness'},
                {'name':'Bearing Diameter','kind':'length','formula':'Shaft Diameter*2'},
                {'name':'Show Indicator','kind':'yesno','formula':'Nominal Diameter >= 500 mm'}
            ],
            'solids':[
                {'id':'body','kind':'cylinder','axis':'z','center':[0,0],'radius':'Body Radius','innerRadius':'Bore Radius','range':[0,'Nominal Diameter/2']},
                {'id':'blade','kind':'cylinder','axis':'z','center':[0,0],'radius':'Blade Radius','range':[0,'Blade Thickness']}
            ],
            'types':[
                {'name':'DN100','values':{'Nominal Diameter':100}},
                {'name':'DN315','values':{'Nominal Diameter':315}},
                {'name':'DN400','values':{'Nominal Diameter':400}},
                {'name':'DN500','values':{'Nominal Diameter':500}},
                {'name':'DN600','values':{'Nominal Diameter':600}}
            ]
        }");

        [Fact]
        public void AllDamperSizesResolveAllDependentFormulas()
        {
            var s = Damper();
            // Deliberately reverse dependencies; resolution must not depend on declaration order.
            s.Parameters.Reverse();
            var validation = SpecValidator.Validate(s);
            Assert.True(validation.Ok, string.Join("\n", validation.Errors));
            foreach (var type in s.Types)
            {
                var r = new SpecResolver(s, type);
                double diameter = (double)type.Values["Nominal Diameter"];
                double thickness = diameter <= 315 ? 1 : diameter < 500 ? 1.2 : 1.5;
                Assert.Empty(r.FormulaIssues);
                Assert.Equal(thickness, r.Lookup("Wall Thickness").Value, 8);
                Assert.Equal(diameter / 2 - thickness - Math.Max(2, diameter * 0.01), r.Lookup("Blade Radius").Value, 8);
                Assert.Equal(diameter + 2 * Math.Max(thickness, 1), r.Lookup("Shaft Length").Value, 8);
                Assert.Equal(Math.Max(6, diameter * 0.025) * 2, r.Lookup("Bearing Diameter").Value, 8);
                Assert.Equal(diameter >= 500, Visibility.IsOn(s, type, "Show Indicator"));
                Assert.All(s.Parameters, p => Assert.NotNull(r.Lookup(p.Name)));
                Assert.All(s.Solids, solid => Assert.All(r.Resolve(solid).Size, dimension => Assert.True(dimension > 0)));
            }
        }

        [Fact]
        public void RootFormulaErrorReportsDependentsAndIgnoresStaleDefaults()
        {
            var s = Damper();
            var root = s.Parameters.Single(p => p.Name == "Wall Thickness");
            root.Formula = "1 / (Nominal Diameter - Nominal Diameter)";
            root.Value = 0.8;
            var r = new SpecResolver(s, s.Types[0]);
            Assert.Null(r.Lookup("Wall Thickness"));
            Assert.Null(r.Lookup("Blade Radius"));
            Assert.Equal("Wall Thickness", r.FormulaIssues["Blade Radius"].Root);
            var validation = SpecValidator.Validate(s);
            Assert.Equal(s.Types.Count, validation.Errors.Count);
            Assert.All(validation.Errors, e => { Assert.Contains("Division by zero", e); Assert.Contains("Blade Radius", e); });
        }

        [Fact]
        public void CyclicFormulasAreRejectedEvenWithDefaults()
        {
            var s = Damper();
            var wall = s.Parameters.Single(p => p.Name == "Wall Thickness");
            wall.Value = 1;
            wall.Formula = "if(Nominal Diameter > 0, 1, Collar Thickness)";
            s.Parameters.Single(p => p.Name == "Collar Thickness").Value = 2;
            var r = new SpecResolver(s, s.Types[0]);
            Assert.Null(r.Lookup("Wall Thickness"));
            Assert.Contains("Circular formula dependency", r.FormulaIssues["Wall Thickness"].Message);
        }

        [Theory]
        [InlineData("IF(AND(3 <= 3, NOT(4 = 5)), 2 cm, 1/0)", 20)]
        [InlineData("=if(4 <> 5, 2^3, 0)", 8)]
        [InlineData("round(1.267, 2)", 1.27)]
        [InlineData("clamp(4, 1, 3)", 3)]
        [InlineData("1 in + 2.54 cm", 50.8)]
        [InlineData("abs(-2^2)", 4)]
        [InlineData("sin(90 deg) + cos(0)", 2)]
        public void ExtendedExpressionSyntax(string expression, double expected) => Assert.Equal(expected, Expr.Eval(expression, _ => null), 8);

        [Fact]
        public void NativeFormulasUseRevitConditionsAndTypedConstants()
        {
            int Dim(string n) => n.Equals("Nominal Diameter", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            string Name(string n) => n.Equals("Nominal Diameter", StringComparison.OrdinalIgnoreCase) ? "Nominal Diameter" : n;
            Assert.Equal("if(not(Nominal Diameter > 315 mm), 0.8 mm, 1 mm)", FormulaUnits.ToRevit("IF(nominal diameter <= 315, 0.8, 1)", Dim, 1, Name));
            Assert.Equal("if(Nominal Diameter > 100 mm, Nominal Diameter, 100 mm)", FormulaUnits.ToRevit("max(Nominal Diameter, 100)", Dim, 1));
            Assert.Equal("not(Nominal Diameter < 500 mm)", FormulaUnits.ToRevit("Nominal Diameter >= 500", Dim, FormulaUnits.Boolean));
            Assert.Equal("if(Nominal Diameter > 100 mm, 45°, 90°)", FormulaUnits.ToRevit("if(Nominal Diameter > 100, 45, 90)", Dim, FormulaUnits.Angle));
            Assert.Equal("round((Nominal Diameter * 0.02) / 1 mm) * 1 mm", FormulaUnits.ToRevit("round(Nominal Diameter*0.02)", Dim, 1));
        }
    }
}
