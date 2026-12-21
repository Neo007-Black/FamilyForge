using System.Collections.Generic;
using System.Linq;
using FamilyForge.Core.Spec;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class FlexTestValuesTests
    {
        [Fact]
        public void SamplesBothEndsAndIntermediateValuesAndKeepsDeclaredSizes()
        {
            var parameter = new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 600, Min = 300, Max = 1200 };
            var spec = new FamilySpec { Parameters = { parameter }, Types = { new TypeSpec { Name = "Special", Values = { ["Width"] = new JValue(835) } } } };
            var sizes = FlexTestValues.Candidates(spec, parameter, 600);
            Assert.Contains(300, sizes);
            Assert.Contains(1200, sizes);
            Assert.Contains(835, sizes);
            Assert.True(sizes.Count(v => v != 600 && v != 300 && v != 1200) >= 5);
            Assert.All(sizes, size => Assert.InRange(size, 300, 1200));
            Assert.True(FlexTestValues.Required(spec, parameter, 600, 1200));
        }

        [Fact]
        public void IncludesEveryLookupRowAndDoesNotProbeLookupDrivenColumns()
        {
            var diameter = new ParamSpec { Name = "Diameter", Kind = ParamKinds.Length, Value = 50 };
            var outside = new ParamSpec { Name = "Outside Diameter", Kind = ParamKinds.Length, Value = 60 };
            var spec = new FamilySpec { Parameters = { diameter, outside }, Lookups = new List<LookupSpec>
            {
                new LookupSpec { Key = diameter.Name, Columns = new List<string> { outside.Name }, Rows = new Dictionary<string, List<double>>
                {
                    ["15"] = new List<double> { 21.3 }, ["DN50"] = new List<double> { 60.3 }, ["100 mm"] = new List<double> { 114.3 },
                    ["300"] = new List<double> { 323.8 },
                } },
            } };
            Assert.Equal(new[] { 15.0, 50.0, 100.0, 300.0 }, FlexTestValues.Candidates(spec, diameter, 50));
            Assert.True(FlexTestValues.Required(spec, diameter, 50, 300));
            Assert.False(FlexTestValues.IsDriven(spec, diameter));
            Assert.True(FlexTestValues.IsDriven(spec, outside));
        }

        [Fact]
        public void EnumeratesEveryValueForSmallIntegerRanges()
        {
            var count = new ParamSpec { Name = "Count", Kind = ParamKinds.Integer, Value = 4, Min = 2, Max = 8 };
            Assert.Equal(Enumerable.Range(2, 7).Select(n => (double)n), FlexTestValues.Candidates(new FamilySpec(), count, 4));
        }

        [Fact]
        public void KeepsSizesFromOtherTypesOutsideTheDefaultSliderRange()
        {
            var width = new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 100 };
            var spec = new FamilySpec { Parameters = { width }, Types = { new TypeSpec { Name = "Large", Values = { ["Width"] = new JValue(900) } } } };
            Assert.Contains(900, FlexTestValues.Candidates(spec, width, 100));
        }

        [Fact]
        public void TestsEveryDeclaredIntegerWithinTheSupportedArrayRange()
        {
            var count = new ParamSpec { Name = "Count", Kind = ParamKinds.Integer, Value = 10, Min = 2, Max = 80 };
            Assert.Equal(Enumerable.Range(2, 79).Select(n => (double)n), FlexTestValues.Candidates(new FamilySpec(), count, 10));
        }
    }
}
