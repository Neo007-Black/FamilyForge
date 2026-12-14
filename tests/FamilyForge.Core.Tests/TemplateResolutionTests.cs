using System;
using System.IO;
using FamilyForge.Core.Spec;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class TemplateResolutionTests
    {
        private const string InstallRoot = @"C:\Revit\Family Templates\English";

        [Theory]
        [InlineData("ceiling")]
        [InlineData("face")]
        public void AirTerminalRanksNativeBeforeCompatibleGeneric(string host)
        {
            string nativeMetric = $"Metric Air Terminal {host} based.rft";
            string nativeImperial = $"Air Terminal {host} based.rft";
            string genericMetric = $"Metric Generic Model {host} based.rft";
            string nativePath = $@"C:\Revit\Family Templates\English_I\{nativeImperial}";
            string genericPath = $@"{InstallRoot}\{genericMetric}";
            string wrongHost = $@"{InstallRoot}\Metric Generic Model wall based.rft";
            var native = new[] { nativeMetric, nativeImperial };
            var generic = new[] { genericMetric };

            var ranked = FamilyTemplates.RankTemplatePaths(
                new[] { wrongHost, genericPath, nativePath }, native, generic, true, InstallRoot);

            Assert.Collection(ranked,
                group => Assert.Equal(nativePath, Assert.Single(group)),
                group => Assert.Equal(genericPath, Assert.Single(group)));
            var fallback = FamilyTemplates.RankTemplatePaths(
                new[] { wrongHost, genericPath }, native, generic, true, InstallRoot);
            Assert.Equal(genericPath, Assert.Single(Assert.Single(fallback)));
            Assert.Empty(FamilyTemplates.RankTemplatePaths(
                new[] { wrongHost, genericPath }, native, generic, false, InstallRoot));
            Assert.Empty(FamilyTemplates.RankTemplatePaths(
                new[] { wrongHost }, native, generic, true, InstallRoot));
        }

        [Fact]
        public void PrefersConfiguredFolderAndReturnsSameRankMatchesTogether()
        {
            const string fileName = "Metric Casework.rft";
            string preferred = $@"{InstallRoot}\{fileName.ToUpperInvariant()}";
            string firstTie = $@"{InstallRoot}\Architecture\{fileName}";
            string other = $@"{InstallRoot}_Custom\{fileName}";

            var ranked = FamilyTemplates.RankTemplatePaths(
                new[] { other, preferred, firstTie, preferred },
                new[] { fileName }, Array.Empty<string>(), false, InstallRoot);

            Assert.Collection(ranked,
                group =>
                {
                    Assert.Equal(2, group.Count);
                    Assert.Contains(preferred, group);
                    Assert.Contains(firstTie, group);
                },
                group => Assert.Equal(other, Assert.Single(group)));
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData("  Ceiling Based  ", "ceiling based")]
        [InlineData("work plane based", "work plane based")]
        [InlineData("non hosted", "non hosted")]
        public void AcceptsMatchingPlacementOrOmittedRequirement(string requested, string actual)
        {
            Assert.Null(FamilyTemplates.PlacementError(requested, actual));
        }

        [Theory]
        [InlineData("ceiling based", "wall based")]
        [InlineData("face based", "work plane based")]
        [InlineData("non hosted", "ceiling based")]
        [InlineData("floor based", null)]
        [InlineData("roof based", "unrecognized")]
        public void ExplicitPlacementRequiresMatchingInspectedEvidence(string requested, string actual)
        {
            string error = FamilyTemplates.PlacementError(requested, actual);

            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Contains(requested, error, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void HostedDiffuserRoundTripsStableCategoryAndExplicitPlacement()
        {
            var spec = LoadSample("ceiling-diffuser.spec.json");
            spec.BuiltInCategory = "OST_DuctTerminal";
            spec.TemplateKind = " Ceiling Based ";

            var validation = SpecValidator.Validate(spec);
            Assert.True(validation.Ok, validation.ToString());

            var json = JObject.Parse(spec.ToJson());
            Assert.Equal("OST_DuctTerminal", (string)json["builtInCategory"]);
            Assert.Equal("ceiling based", (string)json["templateKind"]);
            var copy = json.ToObject<FamilySpec>();
            Assert.Equal("Air Terminals", copy.Category);
            Assert.Equal(spec.BuiltInCategory, copy.BuiltInCategory);
            Assert.Equal(spec.TemplateKind, copy.TemplateKind);
            Assert.Equal("supply", Assert.Single(copy.Connectors).Id);
        }

        [Fact]
        public void InvalidTemplateKindRemainsAnErrorAfterRevalidation()
        {
            var spec = LoadSample("base-cabinet.spec.json");
            spec.TemplateKind = "ceiling baesd";

            for (int attempt = 0; attempt < 2; attempt++)
            {
                var validation = SpecValidator.Validate(spec);
                Assert.False(validation.Ok);
                Assert.Contains(validation.Errors, error => error.Contains("ceiling baesd"));
                Assert.Equal("ceiling baesd", spec.TemplateKind);
            }
        }

        [Fact]
        public void StableCategoryRequiresAnApiIdentifier()
        {
            var spec = LoadSample("ceiling-diffuser.spec.json");
            spec.BuiltInCategory = "Air Terminals";

            var validation = SpecValidator.Validate(spec);

            Assert.False(validation.Ok);
            Assert.Contains(validation.Errors, error => error.Contains("builtInCategory"));
            Assert.Equal("Air Terminals", spec.BuiltInCategory);
        }

        [Theory]
        [InlineData("detail-plywood-section.spec.json", "Detail Items", "detail item")]
        [InlineData("annotation-equipment-tag.spec.json", "Generic Annotations", "annotation")]
        public void TwoDimensionalSpecKeepsItsTemplateClass(string fileName, string category, string placement)
        {
            var spec = LoadSample(fileName);
            var legacyValidation = SpecValidator.Validate(spec);
            Assert.True(legacyValidation.Ok, legacyValidation.ToString());
            Assert.Equal(category, spec.Category);
            Assert.Null(spec.TemplateKind);

            spec.TemplateKind = placement;
            var explicitValidation = SpecValidator.Validate(spec);
            Assert.True(explicitValidation.Ok, explicitValidation.ToString());
            Assert.Equal(placement, spec.TemplateKind);

            spec.TemplateKind = "face based";
            var incompatibleValidation = SpecValidator.Validate(spec);
            Assert.False(incompatibleValidation.Ok);
            Assert.Contains(incompatibleValidation.Errors, error => error.Contains("face based"));
        }

        [Theory]
        [InlineData("base-cabinet.spec.json", "Casework")]
        [InlineData("geometry-showcase.spec.json", "Mechanical Equipment")]
        public void LegacyNonHostedSamplesKeepTheirCategoryAndDefaults(string fileName, string category)
        {
            var spec = LoadSample(fileName);
            var validation = SpecValidator.Validate(spec);

            Assert.True(validation.Ok, validation.ToString());
            Assert.Equal(category, spec.Category);
            Assert.Null(spec.TemplateKind);
            Assert.Null(spec.BuiltInCategory);
            Assert.Null(JObject.Parse(spec.ToJson())["builtInCategory"]);
        }

        private static FamilySpec LoadSample(string fileName)
        {
            string directory = AppContext.BaseDirectory;
            while (directory != null && !Directory.Exists(Path.Combine(directory, "samples")))
                directory = Path.GetDirectoryName(directory);
            Assert.NotNull(directory);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(directory, "samples", fileName)));
        }
    }
}
