using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FamilyForge.Core.AI;
using FamilyForge.Core.Generation;
using FamilyForge.Core.Settings;
using FamilyForge.Core.Spec;
using FamilyForge.Core.Standards;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace FamilyForge.Core.Tests
{
    public class ExprTests
    {
        private static double? L(string n) => n switch { "Width" => 1200, "Door Gap" => 3, "Base Height" => 200, _ => (double?)null };

        [Theory]
        [InlineData("Width/2", 600)]
        [InlineData("-Width/2 + 50", -550)]
        [InlineData("Width - 2 * Base Height", 800)]
        [InlineData("(Width - Door Gap) / 2", 598.5)]
        [InlineData("-Door Gap/2 - 50", -51.5)]
        [InlineData("[Base Height] * 2", 400)]
        [InlineData("max(Width, 2000) - min(3, 1)", 1999)]
        [InlineData("1e3 + 0.5", 1000.5)]
        public void Evaluates(string expr, double expected) => Assert.Equal(expected, Expr.Eval(expr, L), 6);

        [Theory]
        [InlineData("Width +")]
        [InlineData("Unknown * 2")]
        [InlineData("Width / 0")]
        [InlineData("(Width")]
        public void Rejects(string expr) => Assert.Throws<FormatException>(() => Expr.Eval(expr, L));

        [Fact]
        public void ListsIdentifiers() => Assert.Equal(new[] { "Width", "Door Gap" }, Expr.Identifiers("Width - Door Gap/2"));
    }

    public class SampleSpecTests
    {
        private static FamilySpec Load(string file)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", file)));
        }

        [Theory]
        [InlineData("base-cabinet.spec.json")]
        [InlineData("diesel-generator.spec.json")]
        [InlineData("kitchen-faucet.spec.json")]
        [InlineData("geometry-showcase.spec.json")]
        [InlineData("base-cabinet-handles.spec.json")]
        [InlineData("strut-channel.spec.json")]
        [InlineData("flex-curved-demo.spec.json")]
        [InlineData("visibility-demo.spec.json")]
        [InlineData("louvre-array.spec.json")]
        [InlineData("louvre-array-nested.spec.json")]
        [InlineData("louvre-blades-angle.spec.json")]
        [InlineData("ceiling-diffuser.spec.json")]
        [InlineData("fan-coil-unit.spec.json")]
        [InlineData("pipe-elbow.spec.json")]
        [InlineData("pipe-elbow-angle.spec.json")]
        public void SamplesValidate(string file)
        {
            var spec = Load(file);
            var v = SpecValidator.Validate(spec);
            Assert.True(v.Ok, v.ToString());
        }

        [Fact]
        public void CabinetFlexesForEveryType()
        {
            var spec = Load("base-cabinet.spec.json");
            foreach (var t in spec.Types)
            {
                var r = new SpecResolver(spec, t);
                var carcass = r.Resolve(spec.Solids.First(s => s.Id == "carcass"));
                Assert.Equal(t.Values["Width"].Value<double>(), carcass.Size[0], 3);
            }
        }

        [Fact]
        public void GeneratorChecksAreClean()
        {
            var spec = Load("diesel-generator.spec.json");
            var c = SpecChecks.Run(spec, SpecValidator.Validate(spec));
            Assert.Empty(c.DisconnectedGroups);
            Assert.Equal(2030, c.OverallSize[0]);
            Assert.DoesNotContain(c.Notes, n => n.Contains("does not cut"));
        }

        [Fact]
        public void PreviewSceneHasOneScenePerType()
        {
            var spec = Load("base-cabinet.spec.json");
            SpecValidator.Validate(spec);
            var scene = PreviewScene.Build(spec);
            Assert.Equal(3, ((JArray)scene["types"]).Count);
            var first = (JObject)scene["scenes"]["1200 x 450 x 850"];
            Assert.Equal(spec.Solids.Count, ((JArray)first["objects"]).Count);
        }
    }

    public class ValidatorTests
    {
        private static FamilySpec Box() => new FamilySpec
        {
            Name = "Test", Mode = SpecModes.Parametric,
            Parameters = { new ParamSpec { Name = "Width", Kind = "length", Value = 1000 }, new ParamSpec { Name = "Height", Kind = "length", Value = 800 } },
            Planes = { new PlaneSpec { Name = "Left", Axis = "x", Offset = "-Width/2" }, new PlaneSpec { Name = "Right", Axis = "x", Offset = "Width/2" }, new PlaneSpec { Name = "Top", Axis = "z", Offset = "Height" } },
            Dimensions = { new DimSpec { From = "Left", To = "Right", Param = "Width" }, new DimSpec { From = "Ref. Level", To = "Top", Param = "Height" } },
            Equalities = { new System.Collections.Generic.List<string> { "Left", "Center (Left/Right)", "Right" } },
            Solids = { new SolidSpec { Id = "body", Kind = "box", X = new() { "Left", "Right" }, Y = new() { -200, 200 }, Z = new() { "Ref. Level", "Top" } } },
        };

        [Fact] public void ValidBoxPasses() => Assert.True(SpecValidator.Validate(Box()).Ok);

        [Fact]
        public void DimensionMismatchIsCaught()
        {
            var s = Box();
            s.Planes[1].Offset = "Width/2 + 10";
            var v = SpecValidator.Validate(s);
            Assert.Contains(v.Errors, e => e.Contains("apart"));
            Assert.Contains(v.Errors, e => e.Contains("not centred"));
        }

        [Fact]
        public void InvertedBoxIsCaught()
        {
            var s = Box();
            s.Solids[0].X = new() { "Right", "Left" };
            Assert.Contains(SpecValidator.Validate(s).Errors, e => e.Contains("inverted") || e.Contains("reversed"));
        }

        [Fact]
        public void NormalizeAddsDefaultsInsteadOfFailing()
        {
            var s = Box();
            s.Solids[0].Material = "Oak";
            var v = SpecValidator.Validate(s);
            Assert.True(v.Ok, v.ToString());
            Assert.Single(s.Materials);
            Assert.Single(s.Types);
        }

        [Fact]
        public void ComplexModeDropsDimensions()
        {
            var s = Box();
            s.Solids[0].X = new() { -500, 500 }; s.Solids[0].Z = new() { 0, 800 };
            var v = SpecValidator.Validate(s, SpecModes.Complex);
            Assert.True(v.Ok, v.ToString());
            Assert.Empty(s.Dimensions);
        }

        [Fact]
        public void SelfCrossingProfileIsCaught()
        {
            var s = Box();
            s.Solids.Add(new SolidSpec { Id = "bow", Kind = "extrude", Plane = "xy", Range = new() { 0, 10 },
                Profile = new() { new() { 0, 0 }, new() { 100, 100 }, new() { 100, 0 }, new() { 0, 100 } } });
            Assert.Contains(SpecValidator.Validate(s).Errors, e => e.Contains("crosses itself"));
        }

        [Fact]
        public void RenameParameterUpdatesEveryReference()
        {
            var s = Box();
            SpecValidator.Validate(s);
            SpecEdits.RenameParameter(s, "Width", "Overall Width");
            Assert.Equal("-Overall Width/2", (string)s.Planes[0].Offset);
            Assert.Equal("Overall Width", s.Dimensions[0].Param);
            Assert.True(SpecValidator.Validate(s).Ok);
        }
    }

    public class JsonExtractTests
    {
        [Fact]
        public void ReadsFencedJsonWithChatter()
        {
            var o = JsonExtract.FirstObject("Sure! Here it is:\n```json\n{ \"name\": \"a } b\", \"x\": { \"y\": 1 } }\n```\nAnything else?");
            Assert.Equal("a } b", (string)o["name"]);
        }

        [Fact] public void ReportsTruncation() => Assert.Throws<FormatException>(() => JsonExtract.FirstObject("{ \"a\": [1, 2"));
    }

    public class StandardsTests
    {
        [Fact]
        public void AppliesPrefixAndCategoryCode()
        {
            var dir = Path.Combine(Path.GetTempPath(), "ff-std-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "familyforge.json"), "{ \"naming_prefix\": \"BP\", \"category_codes\": { \"Electrical Equipment\": \"ELEC\" } }");
            File.WriteAllText(Path.Combine(dir, "naming.md"), "Use Title Case.");
            var fs = FirmStandards.Load(dir);
            Assert.Equal("BP_ELEC_Generator", fs.FamilyName("Electrical Equipment", "Generator"));
            Assert.Equal("BP_Chair", fs.FamilyName("Furniture", "Chair"));
            Assert.Contains("Title Case", fs.PromptSection());
        }
    }

    /// <summary>The whole loop with a scripted fake provider: bad JSON → invalid spec → valid spec.</summary>
    public class GeneratorLoopTests
    {
        [Fact]
        public async Task RecoversSpindleLinksBeforeRequestingAnotherAiReply()
        {
            var ai = new ScriptedProvider(NestedParameterLinksTests.Spindle().ToJson(false));
            var result = await new FamilyGenerator(ai, null, maxRepairs: 0).GenerateAsync(new GenerationRequest
            {
                Description = "A spindle and two bearings", Mode = SpecModes.Parametric, ParameterControl = "main", HasTypeTable = true,
                MainParameters = new List<string> { "Shaft Diameter", "Shaft Length" }
            }, CancellationToken.None);
            Assert.Equal(1, ai.Calls);
            Assert.Empty(ParametricDesign.Check(result.Spec));
            Assert.Contains(result.Validation.Fixes, f => f.Contains("spindle-assembly") && f.Contains("Bearing Width"));
        }

        [Fact]
        public async Task AnUnrelatedAiRepairKeepsPreviouslyRecoveredNestedAssociations()
        {
            var spec = NestedParameterLinksTests.Spindle();
            spec.Solids.Add(new SolidSpec { Id = "body", Kind = SolidKinds.Box, X = new List<JToken> { 0, 100 },
                Y = new List<JToken> { -10, 10 }, Z = new List<JToken> { -10, 10 } });
            int calls = 0;
            var ai = new CapturingProvider(request =>
            {
                if (++calls == 1) return spec.ToJson(false);
                Assert.Contains("Bearing Width", request.Prompt);
                Assert.Contains("Shaft Length *", request.Prompt);
                return @"{""repair"":[{""op"":""replace"",""path"":""/solids/0/x/1"",""value"":""Shaft Length/2""}]}";
            });
            var result = await new FamilyGenerator(ai, null, maxRepairs: 1).GenerateAsync(new GenerationRequest
            {
                Description = "A spindle and two bearings", Mode = SpecModes.Parametric, ParameterControl = "main", HasTypeTable = true,
                MainParameters = new List<string> { "Shaft Diameter", "Shaft Length" }
            }, CancellationToken.None);
            Assert.Equal(2, calls);
            Assert.Contains("Shaft Length", (string)result.Spec.Nested[0].Values["Bearing Width"]);
            Assert.Empty(ParametricDesign.Check(result.Spec));
        }

        private sealed class ScriptedProvider : IAiProvider
        {
            private readonly string[] _replies; private int _i;
            public ScriptedProvider(params string[] replies) { _replies = replies; }
            public AiProviderKind Kind => AiProviderKind.AnthropicApi;
            public string DisplayName => "Scripted";
            public int Calls => _i;
            public Task<AiResponse> CompleteAsync(AiRequest r, CancellationToken ct) =>
                Task.FromResult(new AiResponse { Text = _replies[Math.Min(_i++, _replies.Length - 1)], Provider = Kind });
            public Task<string> CheckAsync(CancellationToken ct) => Task.FromResult("ok");
            public Task<System.Collections.Generic.List<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult(new System.Collections.Generic.List<string>());
        }

        private const string Valid = "{\"name\":\"Block\",\"mode\":\"complex\",\"solids\":[{\"id\":\"b\",\"kind\":\"box\",\"x\":[-100,100],\"y\":[-100,100],\"z\":[0,300]}]}";
        private const string Invalid = "{\"name\":\"Block\",\"mode\":\"complex\",\"solids\":[{\"id\":\"b\",\"kind\":\"box\",\"x\":[100,-100],\"y\":[-100,100],\"z\":[0,300]}]}";

        [Fact]
        public async Task ReviewSendsEveryViewAndReadsTheRequestCheck()
        {
            AiRequest seen = null;
            var ai = new CapturingProvider(r => { seen = r; return "{\"score\": 8, \"good\": [], \"issues\": [], \"requestMet\": false, \"requestNote\": \"Handles are missing\"}"; });
            var gen = new FamilyGenerator(ai, null);
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            var img = new AiImage { Name = "r", MediaType = "image/png", Bytes = new byte[] { 1 } };
            var changes = new ChangeSummary(); changes.Added.Add("Part 'handle'");
            var r = await gen.ReviewAsync(spec, "a block", new System.Collections.Generic.List<AiImage> { img },
                new System.Collections.Generic.List<AiImage> { img, img, img }, null, CancellationToken.None, "add handles", changes);
            Assert.Equal(4, seen.Images.Count);
            Assert.Contains("last 3 image(s)", seen.Prompt);
            Assert.Contains("add handles", seen.Prompt);
            Assert.Contains("+ Part 'handle'", seen.Prompt);
            Assert.False(r.RequestMet);
            Assert.Equal(3, r.Views);

            // Without a change request, a stray requestMet is dropped.
            var r2 = await gen.ReviewAsync(spec, "a block", null, new System.Collections.Generic.List<AiImage> { img }, null, CancellationToken.None);
            Assert.Null(r2.RequestMet);
        }

        [Fact]
        public async Task RefineChecksTheFullSpecBeforeApplyingSelectedFindings()
        {
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            var prompts = new List<AiRequest>();
            const string diagnostic = "Revit reported an invalid offset.";
            const string finding = "Inspect solid 'b' and correct its Z range.";
            var ai = new CapturingProvider(request =>
            {
                prompts.Add(request);
                return request.Purpose == "spec-review"
                    ? JsonConvert.SerializeObject(new ReviewResult { Issues = new List<string> { finding } })
                    : Valid;
            });
            var gen = new FamilyGenerator(ai, null);

            var review = await gen.ReviewSpecAsync(spec, "A 300 mm block", new[] { diagnostic, diagnostic },
                null, null, CancellationToken.None);

            Assert.Equal(finding, Assert.Single(review.Issues));
            var reviewRequest = Assert.Single(prompts);
            Assert.StartsWith("Current family spec JSON:\n" + spec.ToJson(indented: false), reviewRequest.Prompt);
            Assert.Contains("A 300 mm block", reviewRequest.Prompt);
            Assert.Equal(2, reviewRequest.Prompt.Split(new[] { diagnostic }, StringSplitOptions.None).Length);
            Assert.Empty(reviewRequest.Images);

            await gen.ChangeAsync(spec, "", review.Issues, null, "metric", null, CancellationToken.None, verifySpec: true);

            Assert.Contains(spec.ToJson(), prompts[1].Prompt);
            Assert.Contains(finding, prompts[1].Prompt);
            Assert.Contains("Verify the selected findings against the current JSON", prompts[1].Prompt);
        }

        [Fact]
        public async Task SelectedRefinementUsesNestedSourceIdAndRejectsOtherParts()
        {
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            var child = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            spec.Nested = new List<NestedSpec>
            {
                new NestedSpec { Id = "handle", Spec = child, Placements = new List<PlacementSpec>
                {
                    new PlacementSpec { At = new List<JToken> { 250, 0, 0 },
                        Repeat = new RepeatSpec { Count = 2, Step = new List<JToken> { 250, 0, 0 } } },
                } },
            };
            Assert.True(SpecValidator.Validate(spec).Ok);
            var scene = PreviewScene.Build(spec);
            var type = spec.Types[0].Name;
            var second = scene["scenes"][type]["objects"].Single(o => (string)o["id"] == "handle#2/b");
            Assert.Equal("b", (string)second["sourceId"]);
            Assert.Equal("handle", (string)second["nest"]["id"]);

            var pick = new List<PartSelection> { new PartSelection { Id = "b", NestedId = "handle" } };
            var replacement = new SolidSpec { Id = "b", Kind = "box", X = new() { -100, 100 }, Y = new() { -100, 100 }, Z = new() { 0, 350 } };
            var edit = new PartEdit { Id = "b", NestedId = "handle", Solid = replacement };
            var ai = new CapturingProvider(r =>
            {
                Assert.Contains("\"nestedId\":\"handle\"", r.Prompt);
                return JsonConvert.SerializeObject(new { edits = new[] { edit } });
            });
            var proposal = await new FamilyGenerator(ai, null).RefinePartsAsync(spec, pick, "Make the handle taller", "metric", null, CancellationToken.None);
            Assert.False(proposal.RequiresReview);
            Assert.Equal(350, (int)proposal.Spec.Nested[0].Spec.Solids[0].Z[1]);
            Assert.Equal(300, (int)proposal.Spec.Solids[0].Z[1]);
            Assert.Equal(300, (int)spec.Nested[0].Spec.Solids[0].Z[1]);
            Assert.Contains("handle / b", Assert.Single(proposal.Changed));
            edit.NestedId = null;
            Assert.Throws<FormatException>(() => PartRefinement.Apply(spec, pick, new List<PartEdit> { edit }, out _));
        }

        [Fact]
        public async Task SharedPartRefinementIsReviewedAndLeavesOriginalIntact()
        {
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            spec.Parameters.Add(new ParamSpec { Name = "Shared Height", Kind = ParamKinds.Length, Value = 300 });
            Assert.True(SpecValidator.Validate(spec).Ok);
            var pick = new List<PartSelection> { new PartSelection { Id = "b" } };
            var ai = new CapturingProvider(_ => JsonConvert.SerializeObject(new
            {
                edits = Array.Empty<PartEdit>(),
                parameterEdits = new[] { new { name = "Shared Height", value = 350 } },
            }));
            var proposal = await new FamilyGenerator(ai, null).RefinePartsAsync(spec, pick, "Make this part taller", "metric", null, CancellationToken.None);
            Assert.True(proposal.RequiresReview);
            Assert.Contains("Shared Height", Assert.Single(proposal.Changed));
            Assert.Equal(350, (int)proposal.Spec.Parameters.Single().Value);
            Assert.Equal(300, (int)spec.Parameters.Single().Value);
        }

        [Fact]
        public async Task MultiPartRefinementEditsAndRemovesImmediately()
        {
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            spec.Mode = SpecModes.Complex;
            spec.Solids.Add(new SolidSpec { Id = "plate", Kind = SolidKinds.Box, X = new() { -80, 80 }, Y = new() { -80, 80 }, Z = new() { 300, 320 } });
            spec.Solids.Add(new SolidSpec { Id = "cap", Kind = SolidKinds.Box, X = new() { -40, 40 }, Y = new() { -40, 40 }, Z = new() { 320, 350 } });
            var v = SpecValidator.Validate(spec, SpecModes.Complex);
            Assert.True(v.Ok, string.Join("; ", v.Errors));

            var pick = new List<PartSelection>
            {
                new PartSelection { Id = "plate" },
                new PartSelection { Id = "cap" },
            };
            var editedPlate = new SolidSpec { Id = "plate", Kind = SolidKinds.Box, X = new() { -90, 90 }, Y = new() { -90, 90 }, Z = new() { 300, 330 } };
            var ai = new CapturingProvider(r =>
            {
                Assert.Contains("remove", r.System, StringComparison.OrdinalIgnoreCase);
                return JsonConvert.SerializeObject(new
                {
                    edits = new object[]
                    {
                        new { id = "plate", solid = editedPlate },
                        new { id = "cap", remove = true },
                    },
                });
            });

            var result = await new FamilyGenerator(ai, null).RefinePartsAsync(spec, pick, "Make plate thicker and remove cap", "metric", null, CancellationToken.None);
            Assert.False(result.RequiresReview);
            Assert.Equal(2, result.Spec.Solids.Count);
            Assert.DoesNotContain(result.Spec.Solids, s => s.Id == "cap");
            Assert.Contains(result.Spec.Solids, s => s.Id == "b");
            Assert.Equal(330, (int)result.Spec.Solids.Single(s => s.Id == "plate").Z[1]);
            Assert.Equal(3, spec.Solids.Count);
            Assert.Contains(result.Changed, c => c.Contains("cap") && c.Contains("removed"));
        }

        [Fact]
        public async Task RemovingAllNestedSolidsRemovesEmptyNestedComponent()
        {
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            var child = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            spec.Nested = new List<NestedSpec>
            {
                new NestedSpec { Id = "knob", Spec = child, Placements = new List<PlacementSpec> { new PlacementSpec { At = new List<JToken> { 200, 0, 100 } } } },
            };
            Assert.True(SpecValidator.Validate(spec).Ok);

            var pick = new List<PartSelection> { new PartSelection { Id = "b", NestedId = "knob" } };
            var ai = new CapturingProvider(_ => JsonConvert.SerializeObject(new
            {
                edits = new object[] { new { id = "b", nestedId = "knob", remove = true } },
            }));

            var result = await new FamilyGenerator(ai, null).RefinePartsAsync(spec, pick, "Remove the knob", "metric", null, CancellationToken.None);
            Assert.False(result.RequiresReview);
            Assert.Null(result.Spec.Nested);
            Assert.Contains("knob / b · removed", Assert.Single(result.Changed));
            Assert.True(SpecValidator.Validate(result.Spec).Ok);
            Assert.Single(spec.Nested);
        }

        [Fact]
        public async Task FamilySpecClonePreservesExactJsonForFormulaAndLookupParameters()
        {
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            spec.Category = "Pipe Accessories";
            spec.PartType = "ValveNormal";
            spec.Mode = SpecModes.Complex;
            spec.Parameters.Add(new ParamSpec { Name = "Nominal Diameter", Kind = ParamKinds.Length, Value = 50 });
            spec.Parameters.Add(new ParamSpec { Name = "Body Length", Kind = ParamKinds.Length, Value = 95 });
            spec.Parameters.Add(new ParamSpec { Name = "Half Length", Kind = ParamKinds.Length, Formula = "Body Length / 2", Value = null });
            spec.Lookups = new List<LookupSpec>
            {
                new LookupSpec
                {
                    Name = "ValveSizes",
                    Key = "Nominal Diameter",
                    Columns = { "Body Length" },
                    Rows = { ["50"] = new List<double> { 95 } },
                },
            };
            spec.Connectors = new List<ConnectorSpec>
            {
                new ConnectorSpec { Domain = "pipe", At = new() { -47.5, 0, 0 }, Direction = "-x", Diameter = 50 },
                new ConnectorSpec { Domain = "pipe", At = new() { 47.5, 0, 0 }, Direction = "+x", Diameter = 50 },
            };
            spec.Solids.Add(new SolidSpec { Id = "body_turret", Kind = SolidKinds.Cylinder, Axis = "z", Center = new() { 0, 0 }, Radius = 24, Range = new() { -35, 65 } });
            var v = SpecValidator.Validate(spec, SpecModes.Complex);
            Assert.True(v.Ok, string.Join("; ", v.Errors));

            string originalJson = spec.ToJson(false);
            var clone = spec.Clone();
            Assert.Equal(originalJson, clone.ToJson(false));

            var pick = new List<PartSelection> { new PartSelection { Id = "body_turret" } };
            var editedTurret = new SolidSpec { Id = "body_turret", Kind = SolidKinds.Cylinder, Axis = "z", Center = new() { 0, 0 }, Radius = 24, Range = new() { 0, 65 } };
            var ai = new CapturingProvider(_ => JsonConvert.SerializeObject(new
            {
                edits = new object[] { new { id = "body_turret", solid = editedTurret } },
            }));

            var result = await new FamilyGenerator(ai, null).RefinePartsAsync(clone, pick, "bottom side should end at center of pipe", "metric", null, CancellationToken.None);

            Assert.Equal(originalJson, spec.ToJson(false));
            Assert.False(result.RequiresReview);
            Assert.Equal(0, (double)result.Spec.Solids.Single(s => s.Id == "body_turret").Range[0]);
        }

        [Fact]
        public void RemovingOutsideSelectionOrLastSolidThrows()
        {
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            spec.Mode = SpecModes.Complex;
            spec.Solids.Add(new SolidSpec { Id = "plate", Kind = SolidKinds.Box, X = new() { -50, 50 }, Y = new() { -50, 50 }, Z = new() { 300, 320 } });

            var pickPlate = new List<PartSelection> { new PartSelection { Id = "plate" } };
            Assert.Throws<FormatException>(() =>
                PartRefinement.Apply(spec, pickPlate, new List<PartEdit> { new PartEdit { Id = "b", Remove = true } }, out _));

            var single = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            single.Mode = SpecModes.Complex;
            var pickAll = new List<PartSelection> { new PartSelection { Id = "b" } };
            Assert.Throws<FormatException>(() =>
                PartRefinement.Apply(single, pickAll, new List<PartEdit> { new PartEdit { Id = "b", Remove = true } }, out _));
        }

        [Fact]
        public async Task ReadyMadeSymbolsDropBrokenOptions()
        {
            string reply = "{ \"options\": [ { \"name\": \"Pendent\", \"symbols\": [ { \"kind\": \"circle\", \"center\": [0, 0], \"radius\": 2.5 }, { \"kind\": \"filled\", \"center\": [0, 0], \"radius\": 2.5, \"angle\": [-90, 90] } ] }," +
                           " { \"name\": \"Broken\", \"symbols\": [ { \"kind\": \"line\", \"points\": [[0, 0]] } ] } ] }";
            var gen = new FamilyGenerator(new ScriptedProvider(reply), new FirmStandards());
            var spec = JsonConvert.DeserializeObject<FamilySpec>(Valid);
            SpecValidator.Validate(spec);
            var list = await gen.SuggestSymbolsAsync(spec, "a pendent sprinkler", "annotation", null, null, CancellationToken.None);
            Assert.Single(list);
            Assert.Equal("Pendent", list[0].Name);
            Assert.Equal("annotation", list[0].As);
            Assert.Equal(2, list[0].Symbols.Count);
        }

        [Fact]
        public async Task TheGeneratorRefusesStandalone2DFamilies()
        {
            string annotation = "{\"name\":\"Tag\",\"familyKind\":\"annotation\",\"mode\":\"complex\",\"symbols\":[{\"kind\":\"circle\",\"center\":[0,0],\"radius\":3}]}";
            var ai = new ScriptedProvider(annotation, Valid);
            var gen = new FamilyGenerator(ai, new FirmStandards(), maxRepairs: 1);
            var r = await gen.GenerateAsync(new GenerationRequest { Description = "a block", Mode = "complex", Units = "metric", References = new System.Collections.Generic.List<AiImage>() }, CancellationToken.None);
            Assert.Equal(2, r.Attempts);
            Assert.Null(r.Spec.FamilyKind);
        }

        [Fact]
        public async Task QuestionsComeBeforeTheDesignAndAreTidied()
        {
            var ai = new ScriptedProvider("{ \"questions\": [ { \"question\": \"Hole or cap?\", \"options\": [\"Hole\", \"Hole\", \" \", \"Cap\"], \"assumed\": \"Dome\" }, { \"question\": \"One option only\", \"options\": [\"A\"] } ] }");
            var gen = new FamilyGenerator(ai, new FirmStandards());
            var qs = await gen.QuestionsAsync("a socket", "Auto", new List<AiImage>(), null, CancellationToken.None);
            Assert.Single(qs);
            Assert.Equal("q1", qs[0].Id);
            Assert.Equal(new[] { "Hole", "Cap" }, qs[0].Options);
            Assert.Equal("Hole", qs[0].Assumed);
            Assert.Contains("\"questions\": []", Prompts.QuestionsSystem.Replace("\"\"", "\""));
        }

        [Fact]
        public async Task ParametricModeAsksMainOrAllManualParametersAndBuildsInstructions()
        {
            Assert.Contains("ALWAYS ASK PARAMETER CONTROL", Prompts.BuildQuestionsSystem(SpecModes.Parametric, "ask"));
            Assert.DoesNotContain("ALWAYS ASK PARAMETER CONTROL", Prompts.BuildQuestionsSystem(SpecModes.Parametric, "main"));
            Assert.DoesNotContain("ALWAYS ASK PARAMETER CONTROL", Prompts.BuildQuestionsSystem(SpecModes.Complex, "ask"));

            var ai = new ScriptedProvider(@"{ ""questions"": [ { ""id"": ""param_scope"", ""multi"": true,
                ""question"": ""Which parameters should be main?"",
                ""options"": [""Width"", ""Depth"", ""Height"", ""Door Thickness"", ""Plinth Height""],
                ""assumedList"": [""Width"", ""Depth"", ""Unknown""] } ] }");
            var gen = new FamilyGenerator(ai, new FirmStandards());
            var qs = await gen.QuestionsAsync("base cabinet", "Casework", new List<AiImage>(), null, CancellationToken.None, SpecModes.Parametric, "ask");
            Assert.Single(qs);
            Assert.True(qs[0].Multi);
            Assert.Equal(Prompts.AllManualOption, qs[0].Options[0]);
            Assert.Equal(6, qs[0].Options.Count);
            Assert.Equal(new[] { "Width", "Depth" }, qs[0].AssumedList);

            // Even if AI returns empty questions in Parametric 'ask' mode, fallback guarantees asking main vs all manual
            var emptyGen = new FamilyGenerator(new ScriptedProvider(@"{ ""questions"": [] }"), new FirmStandards());
            var fb = await emptyGen.QuestionsAsync("box", "Generic Models", new List<AiImage>(), null, CancellationToken.None, SpecModes.Parametric, "ask");
            Assert.Single(fb);
            Assert.Equal("param_scope", fb[0].Id);
            Assert.True(fb[0].Multi);

            Assert.Contains("ALL PARAMETERS MANUALLY ADJUSTABLE", Prompts.ParametricControlInstruction("all", null));
            Assert.Contains("ALL PARAMETERS MANUALLY ADJUSTABLE", Prompts.ParametricControlInstruction("main", Prompts.AllManualOption));
            Assert.Contains("MAIN PARAMETERS ONLY (Width, Height)", Prompts.ParametricControlInstruction("main", "Width, Height"));
            Assert.Contains("MAIN PARAMETERS ONLY:", Prompts.ParametricControlInstruction("main", ""));
        }

        [Fact]
        public void EmailAccessEnforcesAllowlistAndDpapiTokenExpiry()
        {
            var open = new AppSettings();
            if (!EmailAccess.IsRequired(open))
            {
                var stOpen = EmailAccess.GetStatus(open);
                Assert.False(stOpen.Required);
                Assert.True(stOpen.SignedIn);
            }

            var gated = new AppSettings { AuthEndpoint = "https://script.google.com/macros/s/demo/exec" };
            Assert.True(EmailAccess.IsRequired(gated));
            Assert.False(EmailAccess.GetStatus(gated).SignedIn);
            Assert.Throws<InvalidOperationException>(() => EmailAccess.EnsureAllowed(gated));

            // Valid DPAPI-protected token bound to this device
            string devId = EmailAccess.GetDeviceId(gated);
            gated.WriteAccessToken(new AccessToken
            {
                Email = "user@example.com",
                DeviceId = devId,
                SessionToken = "tok-123",
                VerifiedUtc = DateTime.UtcNow,
                Expires = DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd"),
            });
            var ok = EmailAccess.GetStatus(gated);
            Assert.True(ok.SignedIn);
            Assert.Equal("user@example.com", ok.Email);
            EmailAccess.EnsureAllowed(gated);

            // Different device ID is rejected
            gated.WriteAccessToken(new AccessToken { Email = "user@example.com", DeviceId = "other-pc", SessionToken = "tok-123", VerifiedUtc = DateTime.UtcNow });
            Assert.False(EmailAccess.GetStatus(gated).SignedIn);

            // Expired token
            gated.WriteAccessToken(new AccessToken { Email = "user@example.com", DeviceId = devId, SessionToken = "tok-123", VerifiedUtc = DateTime.UtcNow, Expires = "2020-01-01" });
            Assert.False(EmailAccess.GetStatus(gated).SignedIn);

            // Offline grace exceeded
            gated.WriteAccessToken(new AccessToken { Email = "user@example.com", DeviceId = devId, SessionToken = "tok-123", VerifiedUtc = DateTime.UtcNow.AddDays(-(EmailAccess.OfflineGraceDays + 1)) });
            Assert.False(EmailAccess.GetStatus(gated).SignedIn);
        }

        private sealed class CapturingProvider : IAiProvider
        {
            private readonly Func<AiRequest, string> _reply;
            public CapturingProvider(Func<AiRequest, string> reply) { _reply = reply; }
            public AiProviderKind Kind => AiProviderKind.AnthropicApi;
            public string DisplayName => "Capturing";
            public Task<AiResponse> CompleteAsync(AiRequest r, CancellationToken ct) => Task.FromResult(new AiResponse { Text = _reply(r), Provider = Kind });
            public Task<string> CheckAsync(CancellationToken ct) => Task.FromResult("ok");
            public Task<System.Collections.Generic.List<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult(new System.Collections.Generic.List<string>());
        }

        [Fact]
        public async Task RestoresEnvelopeAndNamedOffsetPlanesWithoutAnotherAiCall()
        {
            const string json = @"{
              ""name"":""Socket"", ""mode"":""parametric"",
              ""parameters"":[
                {""name"":""Width"",""value"":147},
                {""name"":""Depth"",""value"":44},
                {""name"":""Knockout Depth Offset"",""value"":-8}
              ],
              ""types"":[{""name"":""147 × 80 × 44""},{""name"":""180 × 80 × 50"",""values"":{""Width"":180,""Depth"":50,""Knockout Depth Offset"":-10}}],
              ""solids"":[{""id"":""box"",""kind"":""box"",""x"":[""Left"",""Right""],""y"":[""Front"",""Knockout Depth Axis""],""z"":[0,80]}]
            }";
            var ai = new ScriptedProvider(json);
            var result = await new FamilyGenerator(ai, null, maxRepairs: 0).GenerateAsync(
                new GenerationRequest { Description = "a socket", Mode = SpecModes.Parametric, HasTypeTable = true }, CancellationToken.None);

            Assert.Equal(1, ai.Calls);
            Assert.Equal(4, result.Validation.Fixes.Count(fix => fix.StartsWith("Restored reference plane")));
            var larger = new SpecResolver(result.Spec, result.Spec.Types[1]);
            Assert.Equal(-90, larger.PlaneOffset("Left"));
            Assert.Equal(90, larger.PlaneOffset("Right"));
            Assert.Equal(-25, larger.PlaneOffset("Front"));
            Assert.Equal(-10, larger.PlaneOffset("Knockout Depth Axis"));
        }

        [Fact]
        public async Task RepairsAnUnknownCustomOffsetAutomaticallyWithoutLosingRecoveredPlanes()
        {
            const string json = @"{
              ""name"":""Wall socket"", ""mode"":""parametric"", ""templateKind"":""wall based"",
              ""parameters"":[{""name"":""Width"",""value"":147},{""name"":""Depth"",""value"":44}],
              ""planes"":[{""name"":""Back"",""axis"":""y"",""offset"":0}],
              ""dimensions"":[{""from"":""Front"",""to"":""Back"",""param"":""Depth""}],
              ""solids"":[{""id"":""box"",""kind"":""box"",""x"":[""Left"",""Right""],""y"":[""Front"",""Knockout Depth Axis""],""z"":[0,80]}]
            }";
            int calls = 0;
            var ai = new CapturingProvider(request =>
            {
                if (++calls == 1) return json;
                Assert.Contains("Unknown parameter 'Knockout Depth Axis'", request.Prompt);
                Assert.Contains("Define the plane once", request.Prompt);
                Assert.Contains(@"""name"":""Right""", request.Prompt);
                Assert.Contains(@"""name"":""Front""", request.Prompt);
                return @"{""repair"":[{""op"":""add"",""path"":""/planes/-"",""value"":{""name"":""Knockout Depth Axis"",""axis"":""y"",""offset"":-8}}]}";
            });

            var result = await new FamilyGenerator(ai, null, maxRepairs: 1).GenerateAsync(
                new GenerationRequest { Description = "a wall socket", Mode = SpecModes.Parametric }, CancellationToken.None);

            Assert.Equal(2, calls);
            var resolver = new SpecResolver(result.Spec, result.Spec.Types[0]);
            Assert.Equal(-44, resolver.PlaneOffset("Front"));
            Assert.Equal(-8, resolver.PlaneOffset("Knockout Depth Axis"));
        }

        [Fact]
        public async Task RepairsUntilValid()
        {
            var ai = new ScriptedProvider("I think it's a block!", Invalid, Valid);
            var gen = new FamilyGenerator(ai, new FirmStandards(), maxRepairs: 3);
            var r = await gen.GenerateAsync(new GenerationRequest { Description = "a block", Mode = SpecModes.Complex }, CancellationToken.None);
            Assert.Equal(3, r.Attempts);
            Assert.Equal(3, ai.Calls);
            Assert.True(r.Validation.Ok);
        }

        [Fact]
        public async Task RepairChangesOnlyTheInvalidFieldInTheOriginalDraft()
        {
            int calls = 0;
            var ai = new CapturingProvider(request =>
            {
                if (++calls == 1) return Invalid.Replace("Block", "Keep this family name");
                Assert.Contains("\"repair\"", request.Prompt);
                Assert.Contains("Keep this family name", request.Prompt);
                return "{\"repair\":[{\"op\":\"replace\",\"path\":\"/solids/0/x\",\"value\":[-100,100]}]}";
            });
            var result = await new FamilyGenerator(ai, null, maxRepairs: 1)
                .GenerateAsync(new GenerationRequest { Description = "a block", Mode = SpecModes.Complex }, CancellationToken.None);
            Assert.Equal(2, result.Attempts);
            Assert.Equal("Keep this family name", result.Spec.Name);
            Assert.Equal(-100, (int)result.Spec.Solids.Single().X[0]);
            Assert.Equal(300, (int)result.Spec.Solids.Single().Z[1]);
        }

        [Fact]
        public async Task GivesUpAfterTheLimit()
        {
            var ai = new ScriptedProvider(Invalid);
            var gen = new FamilyGenerator(ai, new FirmStandards(), maxRepairs: 1);
            await Assert.ThrowsAsync<AiException>(() => gen.GenerateAsync(new GenerationRequest { Description = "a block", Mode = SpecModes.Complex }, CancellationToken.None));
            Assert.Equal(2, ai.Calls);
        }
    }

    public class HistoryTests
    {
        private static FamilySpec Spec(string name) => new FamilySpec
        {
            Name = name, Mode = SpecModes.Complex,
            Solids = { new SolidSpec { Id = "b", Kind = "box", X = new() { -1, 1 }, Y = new() { -1, 1 }, Z = new() { 0, 1 } } },
        };

        private static Settings.HistoryStore NewStore() =>
            new Settings.HistoryStore(Path.Combine(Path.GetTempPath(), "ff-hist-" + Guid.NewGuid().ToString("N")));

        [Fact]
        public void KeepsFiveNewestAndOnePerFamily()
        {
            var store = NewStore();
            for (int i = 1; i <= 7; i++)
            {
                store.Save(new Settings.HistoryEntry { Name = "Family " + i, Spec = Spec("Family " + i) });
                Thread.Sleep(15);
            }
            store.Save(new Settings.HistoryEntry { Name = "Family 4", Spec = Spec("Family 4 v2") }); // re-approved
            var list = store.List();
            Assert.Equal(5, list.Count);
            Assert.Equal("Family 4", list[0].Name);
            Assert.Single(list, e => e.Name == "Family 4");
            Assert.DoesNotContain(list, e => e.Name == "Family 1" || e.Name == "Family 2");
            Assert.Null(list[0].Spec);                                      // gallery list is light
            Assert.Equal("Family 4 v2", store.Get(list[0].Id).Spec.Name);   // full entry has the latest spec
        }

        [Fact]
        public void IdsAreFileSafe() => Assert.Equal("bp-elec-diesel-generator-2030x850", Settings.HistoryStore.IdFor("BP_ELEC Diesel Generator 2030x850"));
    }

    public class ModelListTests
    {
        [Fact]
        public void OpenAiListKeepsChatModels()
        {
            var ids = new[] { "gpt-5.5", "gpt-5.5-2026-03-01", "text-embedding-3-large", "o4-mini", "dall-e-3", "gpt-4o-audio-preview", "omni-moderation-latest", "chatgpt-4o-latest" };
            var kept = AI.OpenAiApiProvider.FilterOpenAiModels(ids);
            Assert.Contains("gpt-5.5", kept);
            Assert.Contains("o4-mini", kept);
            Assert.Contains("chatgpt-4o-latest", kept);
            Assert.DoesNotContain("gpt-5.5-2026-03-01", kept);
            Assert.DoesNotContain("text-embedding-3-large", kept);
            Assert.DoesNotContain("dall-e-3", kept);
            Assert.DoesNotContain("omni-moderation-latest", kept);
        }

        [Fact]
        public void AntigravityModelsAreParsed()
        {
            var text = "Available models:\n  * gemini-3.5-flash   (default)\n  - gemini-3.5-pro\nUse --model <slug>\n";
            Assert.Equal(new[] { "gemini-3.5-flash", "gemini-3.5-pro" }, AI.AntigravityCliProvider.ParseModelList(text));
        }
    }

    public class GeometryKindTests
    {
        private static FamilySpec Spec(string solidsJson) => JsonConvert.DeserializeObject<FamilySpec>(
            "{ \"name\": \"T\", \"category\": \"Generic Models\", \"mode\": \"complex\", \"parameters\": [], " +
            "\"materials\": [ { \"name\": \"M\", \"color\": \"#808080\" } ], \"solids\": " + solidsJson + ", \"types\": [ { \"name\": \"A\", \"values\": {} } ] }");

        [Fact]
        public void HexAcrossFlatsGivesCornerRadiusAndSixVertices()
        {
            var spec = Spec("[ { \"id\": \"nut\", \"kind\": \"hex\", \"material\": \"M\", \"axis\": \"z\", \"center\": [0, 0], \"acrossFlats\": 30, \"range\": [0, 10] } ]");
            SpecValidator.Normalize(spec, new ValidationResult());
            Assert.Equal(SolidKinds.Polygon, spec.Solids[0].Kind);
            var r = new SpecResolver(spec, spec.Types[0]).Resolve(spec.Solids[0]);
            Assert.Equal(6, r.Points.Count);
            Assert.Equal(15 / Math.Cos(Math.PI / 6), r.Radius, 6);
            Assert.Equal(30, r.Points.Max(p => p[0]) - r.Points.Min(p => p[0]), 6); // flats face ±x at rotation 0
        }

        [Fact]
        public void RepeatMakesMovedCopiesWithNumberedIds()
        {
            var spec = Spec("[ { \"id\": \"slat\", \"kind\": \"box\", \"material\": \"M\", \"x\": [0, 100], \"y\": [0, 5], \"z\": [0, 10], \"repeat\": { \"count\": 4, \"step\": [0, 0, 20] } } ]");
            var all = new SpecResolver(spec, spec.Types[0]).ResolveAll(spec.Solids[0]);
            Assert.Equal(new[] { "slat", "slat#2", "slat#3", "slat#4" }, all.Select(x => x.Id));
            Assert.Equal(60, all[3].Min[2], 6);
            Assert.True(SpecValidator.Validate(spec).Ok);
        }

        [Fact]
        public void ThinRingWallIsRejected()
        {
            var spec = Spec("[ { \"id\": \"ring\", \"kind\": \"cylinder\", \"material\": \"M\", \"axis\": \"z\", \"center\": [0, 0], \"radius\": 20, \"innerRadius\": 19.5, \"range\": [0, 10] } ]");
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("wall is too thin"));
        }

        [Fact]
        public void HoleOutsideProfileIsRejected()
        {
            var spec = Spec("[ { \"id\": \"plate\", \"kind\": \"extrude\", \"material\": \"M\", \"plane\": \"xy\", \"range\": [0, 10], " +
                "\"profile\": [[0,0],[100,0],[100,100],[0,100]], \"holes\": [ [[90,90],[120,90],[120,120],[90,120]] ] } ]");
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("not fully inside"));
        }

        [Fact]
        public void CollinearSweptBlendArcIsRejected()
        {
            var spec = Spec("[ { \"id\": \"sb\", \"kind\": \"swept_blend\", \"material\": \"M\", \"path\": [[0,0,0],[50,0,0],[100,0,0]], " +
                "\"start\": { \"radius\": 20 }, \"end\": { \"size\": [30, 20] } } ]");
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("in a line"));
        }

        [Fact]
        public void LoftSectionsMustRise()
        {
            var spec = Spec("[ { \"id\": \"l\", \"kind\": \"blend\", \"material\": \"M\", \"sections\": [ { \"z\": 0, \"radius\": 20 }, { \"z\": 100, \"radius\": 40 }, { \"z\": 50, \"size\": [60, 60] } ] } ]");
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("must rise"));
        }

        [Fact]
        public void PartialRevolveBoundsFollowTheAxis()
        {
            var spec = Spec("[ { \"id\": \"r\", \"kind\": \"revolve\", \"material\": \"M\", \"axis\": \"x\", \"center\": [0, 200], \"angle\": [0, 180], \"profile\": [[0,0],[50,0],[50,30],[0,30]] } ]");
            var r = new SpecResolver(spec, spec.Types[0]).Resolve(spec.Solids[0]);
            Assert.Equal(new[] { 0.0, -50, 150 }, r.Min);
            Assert.Equal(new[] { 30.0, 50, 250 }, r.Max);
            Assert.True(SpecValidator.Validate(spec).Ok);
        }
    }

    public class FidelityTests
    {
        private static FamilySpec Block(string extra = "") => JsonConvert.DeserializeObject<FamilySpec>(
            "{ \"name\": \"Block\", \"category\": \"Generic Models\", \"mode\": \"complex\", \"parameters\": [ { \"name\": \"W\", \"kind\": \"length\", \"value\": 200 } ], " +
            "\"materials\": [ { \"name\": \"M\", \"color\": \"#808080\" } ], " +
            "\"solids\": [ { \"id\": \"body\", \"kind\": \"box\", \"material\": \"M\", \"x\": [\"-W/2\", \"W/2\"], \"y\": [-50, 50], \"z\": [0, 300] }, " +
            "{ \"id\": \"knob\", \"kind\": \"cylinder\", \"material\": \"M\", \"axis\": \"z\", \"center\": [0, 0], \"radius\": 20, \"range\": [300, 340] } ], " +
            "\"types\": [ { \"name\": \"A\", \"values\": {} } ]" + extra + " }");

        [Fact]
        public void SizeCheckComparesOverallAndPartDimensions()
        {
            var spec = Block(", \"drawingDims\": [ { \"label\": \"Width\", \"value\": 200, \"measure\": \"width\" }, { \"label\": \"Height\", \"value\": 300, \"measure\": \"height\" }, " +
                "{ \"label\": \"Knob\", \"value\": 40, \"measure\": \"knob.diameter\" }, { \"label\": \"Body top\", \"value\": 300, \"measure\": \"body.top\" }, { \"label\": \"Lid\", \"value\": 10, \"measure\": \"lid.z\" } ]");
            var rows = SizeCheck.Run(spec);
            Assert.True(rows[0].Ok);
            Assert.False(rows[1].Ok);                 // 340 with the knob
            Assert.Equal(340, rows[1].Family);
            Assert.Contains("40 mm over", rows[1].Note);
            Assert.True(rows[2].Ok);
            Assert.True(rows[3].Ok);
            Assert.Null(rows[4].Family);
            Assert.Contains("No part called 'lid'", rows[4].Note);
            Assert.Contains(SpecChecks.Run(spec).Notes, n => n.Contains("Height is 340 mm"));
        }

        [Fact]
        public void NormalizeTidiesQuestions()
        {
            var spec = Block(", \"questions\": [ { \"question\": \"Hole or cap?\", \"options\": [\"Hole\", \"Hole\", \"\", \"Cap\"] }, {\"question\": \"a\"}, {\"question\": \"b\"}, {\"question\": \"c\"} ], " +
                "\"drawingDims\": [ { \"value\": 0, \"measure\": \"width\" } ]");
            var v = SpecValidator.Validate(spec);
            Assert.True(v.Ok, v.ToString());
            Assert.Equal(3, spec.Questions.Count);
            Assert.Equal("q1", spec.Questions[0].Id);
            Assert.Equal(new[] { "Hole", "Cap" }, spec.Questions[0].Options);
            Assert.Null(spec.DrawingDims);
        }

        [Fact]
        public void DiffListsAddedChangedAndRemoved()
        {
            var a = Block();
            var b = Block();
            b.Parameters[0].Value = 300;
            b.Solids.RemoveAt(1);
            b.Solids.Add(JsonConvert.DeserializeObject<SolidSpec>("{ \"id\": \"handle\", \"kind\": \"box\", \"material\": \"M\", \"x\": [-20, 20], \"y\": [-70, -50], \"z\": [100, 200] }"));
            b.Materials[0].Color = "#FF0000";
            var d = SpecDiff.Compare(a, b);
            Assert.Contains("Added part 'handle'", d.Added);
            Assert.Contains("Removed part 'knob'", d.Removed);
            Assert.Contains(d.Changed, c => c.StartsWith("W 200 → 300"));
            Assert.Contains(d.Changed, c => c.StartsWith("Overall 200 × 100 × 340 → 300 × 120 × 300"));
            Assert.Contains(d.Changed, c => c.Contains("#808080 → #FF0000"));
            Assert.DoesNotContain(d.Changed, c => c.Contains("'body'"));     // unchanged JSON is not listed
        }

        [Fact]
        public void ReferenceViewsAreTidied()
        {
            var spec = Block(", \"referenceViews\": [ { \"image\": 1, \"view\": \"Side\" }, { \"image\": 2, \"view\": \"plan\" }, { \"image\": 3, \"view\": \"iso\", \"azimuth\": 30 }, { \"image\": 0, \"view\": \"front\" } ]");
            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.Equal(new[] { "right", "top", "3d" }, spec.ReferenceViews.Select(v => v.View));
        }

        [Fact]
        public void ReviewPromptCaptionsEveryRender()
        {
            string p = Prompts.ReviewUser("socket", "summary", 2, null, null,
                new List<string> { "reference image 1 (left) beside the family seen the same way, front (right)", "the family in 3D" });
            Assert.Contains("1. reference image 1 (left)", p);
            Assert.Contains("2. the family in 3D", p);
            Assert.DoesNotContain("Parts list", p);
            Assert.Contains("side by side", Prompts.ReviewSystem);
        }

        [Fact]
        public void FirstAttemptGetsAMatchingExampleAndASelfCheck()
        {
            Assert.Equal("pipe-elbow-angle", Examples.NameFor("Pipe Fittings", "parametric"));
            Assert.Equal("louvre-blades-angle", Examples.NameFor("Auto", "parametric", "Supply damper with adjustable blades"));
            Assert.Equal("pipe-elbow-angle", Examples.NameFor("Auto", "parametric", "Create a pipe elbow"));
            Assert.Equal("base-cabinet-handles", Examples.NameFor("Furniture", "parametric", "Storage box with rotating blades"));
            Assert.Equal("base-cabinet", Examples.NameFor("Auto", "parametric"));
            Assert.Equal("kitchen-faucet", Examples.NameFor("Plumbing Fixtures", "complex"));
            string ex = Examples.For("Pipe Fittings", "parametric");
            Assert.Contains("Pipe Elbow", ex);
            Assert.Contains("Follow its structure", Prompts.DesignUser("elbow", "Pipe Fittings", 0, ex));
            Assert.Contains("GET IT RIGHT FIRST TIME", Prompts.DesignSystem(SpecModes.Parametric, "metric", ""));
        }

        [Fact]
        public void PromptAsksForFidelityFields()
        {
            string p = Prompts.DesignSystem(SpecModes.Complex, "metric", "");
            Assert.Contains("\"drawingDims\"", p);
            Assert.Contains("\"questions\"", p);
            Assert.Contains("READING DRAWINGS", p);
        }
    }

    public class NestedTests
    {
        private static FamilySpec Load()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", "base-cabinet-handles.spec.json")));
        }

        [Fact]
        public void HandlesArePlacedAndFollowTheHost()
        {
            var spec = Load();
            Assert.True(SpecValidator.Validate(spec).Ok);
            var parts = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[0]));
            Assert.Equal(6, parts.Count);
            var bar = parts.Single(p => p.Id == "handle/bar");
            Assert.Equal(170, bar.Max[2] - bar.Min[2], 6);          // Length = Height / 5
            Assert.Equal(-225 - 38, bar.Min[1], 6);                  // in front of the doors
            Assert.Contains(parts, p => p.Id == "handle#2/bar");
            Assert.Contains(SpecChecks.Run(spec).Passed, x => x.Contains("FF Bar Handle ×2"));
        }

        [Fact]
        public void ParentYesNoControlsNestedHardwareInEachType()
        {
            var spec = Load();
            var nested = spec.Nested[0];
            nested.Id = "pad_fasteners";
            spec.Parameters.Add(new ParamSpec { Name = "Show Hardware", Kind = ParamKinds.YesNo, Value = true });
            nested.Spec.Parameters.Add(new ParamSpec { Name = "Show Hardware", Kind = ParamKinds.YesNo, Value = false });
            nested.Spec.Solids.Single(s => s.Id == "bar").Visible = "Show Hardware";
            nested.Values["Show Hardware"] = "show hardware";
            spec.Types[1].Values["Show Hardware"] = false;

            Assert.True(SpecValidator.Validate(spec).Ok);
            var scenes = PreviewScene.Build(spec)["scenes"];
            var on = scenes[spec.Types[0].Name]["objects"];
            var off = scenes[spec.Types[1].Name]["objects"];
            Assert.All(on.Where(o => (string)o["sourceId"] == "bar"), o => Assert.Null(o["hidden"]));
            var hidden = off.Where(o => (string)o["sourceId"] == "bar").ToList();
            Assert.Equal(2, hidden.Count);
            Assert.All(hidden, o => Assert.True((bool)o["hidden"]));

            nested.Values["Show Hardware"] = "Height";
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("must name a Yes/No parameter"));
        }

        [Fact]
        public void RotationTurnsTheBoundsAboutZ()
        {
            Nested.Place(new double[] { 0, -10, 0 }, new double[] { 100, 10, 5 }, new double[] { 50, 0, 20 }, 90, out var min, out var max);
            Assert.Equal(new double[] { 40, 0, 20 }, min);
            Assert.Equal(new double[] { 60, 100, 25 }, max);
        }

        [Fact]
        public void BadValuesAndPlacementsAreReported()
        {
            var spec = Load();
            spec.Nested[0].Values["Nope"] = 5;
            spec.Nested[0].Values["Handle Material"] = "Not A Param";
            spec.Nested[0].Placements.Add(new PlacementSpec { At = new System.Collections.Generic.List<JToken> { 0, 0 } });
            var v = SpecValidator.Validate(spec);
            Assert.Contains(v.Errors, e => e.Contains("'Nope', which the component doesn't have"));
            Assert.Contains(v.Errors, e => e.Contains("must name a material parameter"));
            Assert.Contains(v.Errors, e => e.Contains("needs 'at': [x, y, z]"));
        }

        [Fact]
        public void PreviewKeepsLocalGeometryWithTheTransform()
        {
            var spec = Load();
            SpecValidator.Validate(spec);
            var scene = PreviewScene.Build(spec);
            var bar = scene["scenes"][spec.Types[0].Name]["objects"].OfType<JObject>().Single(o => (string)o["id"] == "handle#2/bar");
            Assert.Equal("handle", (string)bar["nest"]["id"]);
            Assert.Equal(-32, (double)bar["center"][1], 6);          // local coordinates
            Assert.True((double)bar["min"][0] > 0);                  // placed bounds
        }

        [Fact]
        public void RenameUpdatesNestedValues()
        {
            var spec = Load();
            SpecEdits.RenameParameter(spec, "Height", "Cabinet Height");
            SpecEdits.RenameParameter(spec, "Hardware Material", "Metal");
            Assert.Equal("Cabinet Height / 5", (string)spec.Nested[0].Values["Length"]);
            Assert.Equal("Metal", (string)spec.Nested[0].Values["Handle Material"]);
            string json = JsonConvert.SerializeObject(spec);
            Assert.Contains("Plinth Height + Door Gap", json);              // a longer name is left alone
            Assert.DoesNotContain("Plinth Cabinet Height", json);
            Assert.True(SpecValidator.Validate(spec).Ok);
        }
    }

    public class FlexTests
    {
        private static FamilySpec Load()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", "flex-curved-demo.spec.json")));
        }

        [Fact]
        public void CurvedPartsGetDrivenPlanesAndLocks()
        {
            var spec = Load();
            Assert.True(SpecValidator.Validate(spec).Ok);
            var prepared = Flex.Prepare(spec, out var locks);
            Assert.True(SpecValidator.Validate(prepared).Ok, SpecValidator.Validate(prepared).ToString());
            // column: Base Top (existing) and "Height - 120" (new); hood: shares that plane, plus Top; rail: both ends.
            Assert.Contains(locks, l => l.SolidId == "column" && l.Plane == "Base Top" && l.Axis == 2);
            var shared = locks.Single(l => l.SolidId == "column" && l.Plane.StartsWith("FF ")).Plane;
            Assert.Contains(locks, l => l.SolidId == "hood" && l.Plane == shared);
            Assert.Contains(locks, l => l.SolidId == "hood" && l.Plane == "Top");
            Assert.Equal(2, locks.Count(l => l.SolidId == "rail" && l.Axis == 0));
            Assert.Equal("-(-Width/2 + 60)", prepared.Parameters.Single(p => p.Name == "FF rail start").Formula);
            Assert.Contains(prepared.Dimensions, d => d.Param == "FF rail start" && d.From == BuiltInPlanes.CenterLR);
            // The original spec is unchanged, and every type still resolves to the same geometry.
            Assert.DoesNotContain(spec.Planes, p => p.Name.StartsWith("FF "));
            foreach (var t in spec.Types)
            {
                var a = new SpecResolver(spec, t).Resolve(spec.Solids.Single(x => x.Id == "hood"));
                var b = new SpecResolver(prepared, prepared.Types.Single(x => x.Name == t.Name)).Resolve(prepared.Solids.Single(x => x.Id == "hood"));
                Assert.Equal(a.Min, b.Min); Assert.Equal(a.Max, b.Max);
            }
        }

        [Fact]
        public void ComplexModeAndPlainNumbersAreLeftAlone()
        {
            var spec = Load();
            spec.Mode = SpecModes.Complex;
            Assert.Same(spec, Flex.Prepare(spec, out var none));
            Assert.Empty(none);
        }
    }

    public class ArrayTests
    {
        private static FamilySpec Load(string file)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", file)));
        }

        [Theory]
        [InlineData("rounddown((Width - 63) / 42) + 1", 0, "rounddown((Width - 63 mm) / 42 mm) + 1")]
        [InlineData("Height - 120", 1, "Height - 120 mm")]
        [InlineData("Width / 2 - 50", 1, "Width / 2 - 50 mm")]
        [InlineData("Width * 0.5", 1, "Width * 0.5")]
        [InlineData("Count * 2", 0, "Count * 2")]
        [InlineData("roundup(Width / 300)", 0, "roundup(Width / 300 mm)")]
        [InlineData("Width - (Gap + 10) * 2", 1, "Width - (Gap + 10 mm) * 2")]
        public void FormulasGetRevitUnits(string expr, int target, string expected)
        {
            int Dim(string n) => n == "Width" || n == "Height" || n == "Gap" ? 1 : 0;
            Assert.Equal(expected, FormulaUnits.ToRevit(expr, Dim, target));
        }

        [Fact]
        public void RoundingFunctions()
        {
            Assert.Equal(12, Expr.Eval("rounddown(12.9)", _ => null));
            Assert.Equal(13, Expr.Eval("roundup(12.1)", _ => null));
            Assert.Equal(13, Expr.Eval("round(12.5)", _ => null));
            Assert.Equal(2, Expr.Eval("rounddown(84 / 42)", _ => null)); // exact division stays put
        }

        [Fact]
        public void BladeCountFollowsTheWidth()
        {
            var spec = Load("louvre-array.spec.json");
            var blade = spec.Solids.First(s => s.Id == "blade");
            Assert.Equal(13, new SpecResolver(spec, spec.Types[0]).ResolveAll(blade).Count);
            Assert.Equal(20, new SpecResolver(spec, spec.Types[1]).ResolveAll(blade).Count);
        }

        [Fact]
        public void RepeatedBladeBecomesItemArrayAndHost()
        {
            var spec = Load("louvre-array.spec.json");
            var prepared = LineArrays.Prepare(spec, out var made);
            Assert.Equal(new[] { "blade" }, made);
            Assert.DoesNotContain(prepared.Solids, x => x.Id == "blade");
            Assert.Contains(spec.Solids, x => x.Id == "blade");               // the original spec is untouched

            // No face can hold a line along the blades, so the array family is a Generic Model with a Length parameter.
            var n = prepared.Nested.Single(x => x.Id == "blade");
            Assert.Null(n.Fallback);
            var pl = n.Placements[0];
            Assert.Null(pl.Along);
            Assert.Equal("Blade Start", pl.From);                              // its start is locked to the host plane
            Assert.Equal(-289.5, (double)pl.At[0], 6);                         // half a pitch before the first blade's centre
            Assert.Equal(-2, (double)pl.At[1], 6);
            Assert.Equal(30, (double)pl.At[2], 6);                             // blades stand on the fixed bottom bound
            Assert.Null(pl.Repeat);
            Assert.Equal("Blade Span", (string)n.Values["Length"]);
            Assert.Contains(prepared.Dimensions, d => d.From == "Left" && d.To == "Blade Start" && d.Param == "Blade Start");
            Assert.Contains(prepared.Dimensions, d => d.From == "Blade Start" && d.To == "Blade End" && d.Param == "Blade Span");
            Assert.Equal("(Height - 30) - (30)", (string)n.Values["Blade Length"]);
            Assert.Equal("Blade Material", (string)n.Values["Blade Material"]);

            var array = n.Spec;
            Assert.True(LineArrays.IsArrayFamily(array));
            Assert.Equal("Generic Models", array.Category);
            Assert.Empty(array.Solids);
            Assert.Contains(array.Dimensions, d => d.From == "Left" && d.To == "Right" && d.Param == "Length");
            Assert.Equal("round(Length / Spacing)", array.Parameters.Single(p => p.Name == "Count").Formula);
            Assert.Equal(42, (double)array.Parameters.Single(p => p.Name == "Spacing").Value, 6);
            var inner = array.Nested.Single();
            Assert.Equal("Count", (string)inner.Placements[0].Repeat.Count);
            Assert.Equal("Spacing/2", (string)inner.Placements[0].At[0]);
            Assert.Equal("Blade Length", (string)inner.Values["Blade Length"]);

            var item = inner.Spec;
            Assert.Equal("Generic Models", item.Category);
            Assert.Equal(240, (double)item.Parameters.Single(p => p.Name == "Blade Length").Value, 6);
            Assert.Equal(3, (double)item.Parameters.Single(p => p.Name == "Blade Thickness").Value, 6);
            Assert.Equal(28, (double)item.Parameters.Single(p => p.Name == "Blade Width").Value, 6);
            Assert.Contains(item.Planes, x => x.Name == "Item +Z" && (string)x.Offset == "Blade Length");   // up from the array's origin

            var v = SpecValidator.Validate(prepared);
            Assert.True(v.Ok, string.Join("; ", v.Errors));
            foreach (var t in prepared.Types)
            {
                var res = new SpecResolver(prepared, t);
                double start = res.PlaneOffset("Blade Start"), end = res.PlaneOffset("Blade End");
                var blades = new SpecResolver(spec, t).ResolveAll(spec.Solids.Single(x => x.Id == "blade"));
                Assert.Equal(blades.Count * 42, end - start, 6);               // the array holds exactly the blades of each type
                Assert.Equal(blades[0].Min[0] - 19.5, start, 6);
            }
        }

        [Fact]
        public void AFaceAcrossTheBladesHostsALineBasedArrayWithAFallback()
        {
            var spec = Load("louvre-array.spec.json");
            // A sill in front of the blades, as wide as the grille: its back face (y = -14) can hold the line.
            spec.Solids.Add(new SolidSpec
            {
                Id = "sill", Kind = SolidKinds.Box, Material = spec.Solids[0].Material,
                X = new List<JToken> { "Left", "Right" }, Y = new List<JToken> { "Front", -14 }, Z = new List<JToken> { 0, 30 },
            });
            var prepared = LineArrays.Prepare(spec, out var made);
            Assert.Equal(new[] { "blade" }, made);
            var n = prepared.Nested.Single(x => x.Id == "blade");
            Assert.Equal(LineArrays.Category, n.Spec.Category);
            var pl = n.Placements[0];
            Assert.Equal("x", pl.Along);
            Assert.Equal("sill", pl.OnFace);
            Assert.Equal("+y", pl.FaceSide);
            Assert.Equal("+z", pl.Facing);
            Assert.Equal(-14, (double)pl.At[1], 6);                            // on the face
            Assert.Equal(15, (double)pl.At[2], 6);                             // mid-height of the face
            Assert.Equal("Blade Start", pl.From);
            Assert.Equal("Blade End", pl.To);
            Assert.False(n.Values.ContainsKey("Length"));                      // the line's ends set its length
            var item = n.Spec.Nested.Single().Spec;
            Assert.Contains(item.Planes, x => x.Name == "Item -Y" && (double)x.Offset == 15);           // blade starts 15 above the line
            Assert.Contains(item.Planes, x => x.Name == "Item -Z" && (string)x.Offset == "12 - Blade Width/2"); // 12 off the face
            Assert.NotNull(n.Fallback);
            Assert.Equal("Generic Models", n.Fallback.Spec.Category);
            Assert.Equal("Blade Start", n.Fallback.Placements[0].From);
            var v = SpecValidator.Validate(prepared);
            Assert.True(v.Ok, string.Join("; ", v.Errors));
        }

        [Fact]
        public void ArrayItemNamesComeFromThePartId()
        {
            Assert.Equal("Blade", LineArrays.Title("blade"));
            Assert.Equal("Fin Left 2", LineArrays.Title("fin_left-2"));
        }

        [Fact]
        public void FixedCountsAndComplexModeStayGeometry()
        {
            var spec = Load("louvre-array.spec.json");
            spec.Solids.First(x => x.Id == "blade").Repeat.Count = 12;
            LineArrays.Prepare(spec, out var made);
            Assert.Empty(made);
            spec = Load("louvre-array.spec.json");
            spec.Mode = SpecModes.Complex;
            LineArrays.Prepare(spec, out made);
            Assert.Empty(made);
        }

        [Fact]
        public void ParametricArrayNeedsTwoCopiesForEveryType()
        {
            var spec = Load("louvre-array.spec.json");
            spec.Types.Add(new TypeSpec { Name = "Too narrow", Values = new Dictionary<string, JToken> { ["Width"] = 90, ["Height"] = 300 } });
            var v = SpecValidator.Validate(spec);
            Assert.Contains(v.Errors, e => e.Contains("at least 2 for every type"));
        }
    }

    public class AngleTests
    {
        private static FamilySpec Load(string file)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", file)));
        }

        [Fact]
        public void NestedBladesRepeatAndTurnPerType()
        {
            var spec = Load("louvre-blades-angle.spec.json");
            var a = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[0]));
            var b = Nested.ResolveAll(spec, new SpecResolver(spec, spec.Types[1]));
            Assert.Equal(13, a.Count);
            Assert.Equal(20, b.Count);
            Assert.Equal(45, a[0].RotDeg, 6);
            Assert.Equal(20, b[0].RotDeg, 6);
            Assert.Equal(-226.5, a[1].NestAt[0], 6);   // second blade one pitch along
        }

        [Fact]
        public void SafeRangeRefusesTypesOutsideIt()
        {
            var spec = Load("louvre-blades-angle.spec.json");
            spec.Types[1].Values["Blade Angle"] = 85;
            var v = SpecValidator.Validate(spec);
            Assert.Contains(v.Errors, e => e.Contains("outside its safe range"));
        }

        [Fact]
        public void PreviewCarriesTheTurn()
        {
            var spec = Load("louvre-blades-angle.spec.json");
            var objs = (JArray)PreviewScene.Build(spec)["scenes"]["600 x 300"]["objects"];
            var blade = objs.First(o => ((string)o["id"]).StartsWith("blade/"));
            Assert.Equal("z", (string)blade["rotate"]["axis"]);
            Assert.Equal(45, (double)blade["rotate"]["deg"], 6);
        }

        [Fact]
        public void APlainNumberTurnBecomesAnAngleParameter()
        {
            var spec = Load("louvre-blades-angle.spec.json").Nested[0].Spec;
            spec.Solids[0].Rotate.Angle = new JValue(30);
            var v = SpecValidator.Validate(spec);
            Assert.True(v.Ok, string.Join("; ", v.Errors));
            var p = spec.Parameters.Single(x => x.Name == "Blade Angle");
            Assert.Equal(ParamKinds.Angle, p.Kind);
            Assert.Equal(30, (double)p.Value, 6);
            Assert.Equal("Blade Angle", (string)spec.Solids[0].Rotate.Angle);
        }

        [Fact]
        public void RotateNeedsAnAxisAndAngle()
        {
            var spec = Load("louvre-array.spec.json");
            spec.Solids[0].Rotate = new RotateSpec { Axis = "w" };
            var v = SpecValidator.Validate(spec);
            Assert.Contains(v.Errors, e => e.Contains("'rotate.axis' must be x, y or z"));
            Assert.Contains(v.Errors, e => e.Contains("needs an 'angle'"));
        }
    }

    public class ConnectorTests
    {
        private static FamilySpec Load(string file)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", file)));
        }

        [Fact]
        public void ConnectorFollowsTheNeckParameter()
        {
            var spec = Load("ceiling-diffuser.spec.json");
            Assert.True(SpecValidator.Validate(spec).Ok);
            var a = Connectors.ResolveAll(spec, new SpecResolver(spec, spec.Types[0]))[0];
            var b = Connectors.ResolveAll(spec, new SpecResolver(spec, spec.Types[1]))[0];
            Assert.Equal(250, a.Diameter, 6);
            Assert.Equal(315, b.Diameter, 6);
            Assert.Equal("Neck Diameter", a.DiameterParam);
            Assert.Equal(new double[] { 0, 0, 1 }, a.Dir);
        }

        [Fact]
        public void ConnectorNamesAreTidiedAndChecked()
        {
            var spec = Load("ceiling-diffuser.spec.json");
            spec.Connectors.Add(new ConnectorSpec { Domain = "Cable Tray", At = new List<JToken> { 0, 0, 0 }, Direction = "x", Width = 100, Height = 50 });
            spec.Connectors.Add(new ConnectorSpec { Domain = "pipe", At = new List<JToken> { 0, 0, 0 }, Direction = "-y" });
            var v = SpecValidator.Validate(spec);
            Assert.Equal("cabletray", spec.Connectors[1].Domain);
            Assert.Equal("rect", spec.Connectors[1].Shape);
            Assert.Equal("+x", (string)spec.Connectors[1].Direction);
            Assert.Contains(v.Errors, e => e.Contains("'diameter' is required"));
        }

        [Fact]
        public void PreviewListsConnectors()
        {
            var scene = PreviewScene.Build(Load("ceiling-diffuser.spec.json"));
            var c = (JArray)scene["scenes"]["Neck 315"]["connectors"];
            Assert.Single(c);
            Assert.Equal("duct", (string)c[0]["domain"]);
            Assert.Equal(315, (double)c[0]["diameter"], 6);
        }
    }

    public class LookupTests
    {
        private static FamilySpec Load(string file = "fan-coil-unit.spec.json")
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", file)));
        }

        [Fact]
        public void SizePicksTheRow()
        {
            var spec = Load("pipe-elbow-angle.spec.json");
            var t = new TypeSpec { Name = "DN100", Values = new Dictionary<string, JToken> { ["Nominal Diameter"] = 100 } };
            var r = new SpecResolver(spec, t);
            Assert.Equal(114.3, r.Lookup("Outside Diameter").Value, 6);
            Assert.Equal(152, r.Lookup("Bend Radius").Value, 6);
        }

        [Fact]
        public void CsvAndFormulaAreRevitShaped()
        {
            var spec = Load("pipe-elbow-angle.spec.json");
            var l = spec.Lookups[0];
            var csv = Lookups.ToCsv(spec, l).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(",Nominal Diameter##length##millimeters,Outside Diameter##length##millimeters,Bend Radius##length##millimeters", csv[0]);
            Assert.Equal("15,15,21.3,38", csv[1]);
            Assert.Equal("size_lookup(\"Elbow LR Sizes\", \"Outside Diameter\", 21.3 mm, Nominal Diameter)", Lookups.Formula(spec, l, 0));
        }

        [Fact]
        public void TableIsChecked()
        {
            var spec = Load("pipe-elbow-angle.spec.json");
            spec.Types[0].Values["Nominal Diameter"] = 55;
            spec.Lookups[0].Rows["65"] = new List<double> { 1 };
            var v = SpecValidator.Validate(spec);
            Assert.Contains(v.Errors, e => e.Contains("= 55 is not a row"));
            Assert.Contains(v.Errors, e => e.Contains("row '65' has 1 values"));
        }

        [Fact]
        public void TablesAreOnlyForFittings()
        {
            var spec = Load("pipe-elbow-angle.spec.json");
            spec.Category = "Mechanical Equipment"; spec.PartType = null;
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("Lookup tables are for fittings and accessories"));
        }

        [Fact]
        public void ElbowEndTurnsWithAngle()
        {
            var spec = Load("pipe-elbow-angle.spec.json");
            Assert.True(SpecValidator.Validate(spec).Ok, string.Join("; ", SpecValidator.Validate(spec).Errors));
            var t = new TypeSpec { Name = "45", Values = new Dictionary<string, JToken> { ["Angle"] = 45, ["Nominal Diameter"] = 100 } };
            var cs = Connectors.ResolveAll(spec, new SpecResolver(spec, t));
            double c = Math.Cos(Math.PI / 4);
            Assert.Equal(152 * c, cs[1].At[0], 6);
            Assert.Equal(152 * c, cs[1].At[1], 6);
            Assert.Equal(-c, cs[1].Dir[0], 6);
            Assert.Equal(c, cs[1].Dir[1], 6);
            Assert.Equal(new[] { 0.0, -1, 0 }, cs[0].Dir);
        }

        [Fact]
        public void VectorDirectionsReadEveryWay()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            string json = File.ReadAllText(Path.Combine(dir, "samples", "pipe-elbow-angle.spec.json"));
            // The app reads specs through JObject (AI replies, Load spec, history) as well as straight from text.
            var a = JObject.Parse(json).ToObject<FamilySpec>();
            var b = JsonConvert.DeserializeObject<FamilySpec>(json);
            var c = a.Clone();
            foreach (var s in new[] { a, b, c })
            {
                Assert.True(s.Connectors[1].Direction is JArray);
                Assert.True(SpecValidator.Validate(s).Ok);
                Assert.Equal("-y", (string)s.Connectors[0].Direction);
            }
            var noDir = JObject.Parse("{\"id\":\"c\",\"domain\":\"pipe\",\"at\":[0,0,0]}").ToObject<ConnectorSpec>();
            Assert.Null(noDir.Direction);   // Normalize makes it "-z"
            Assert.Equal(new[] { 0.0, 0, 1 }, Connectors.Direction(JToken.FromObject("+z"), null, "c"));
        }

        [Fact]
        public void TrigFormulasGetRevitUnits()
        {
            Assert.Equal("Bend Radius * cos(Angle)", FormulaUnits.ToRevit("Bend Radius * cos(Angle)", n => n == "Bend Radius" ? 1 : 0, 1));
            Assert.Equal(0.5, Expr.Eval("sin(30)", n => null), 9);
        }

        [Fact]
        public void FanCoilHasFiveConnectors()
        {
            var spec = Load();
            var cs = Connectors.ResolveAll(spec, new SpecResolver(spec, spec.Types[1]));
            Assert.Equal(5, cs.Count);
            Assert.Equal(800, cs[0].Width, 6);
            Assert.Equal("Outlet Width", cs[0].WidthParam);
            Assert.Equal(500, cs[2].At[0], 6);     // on the right side for FCU-300
        }
    }

    public class FittingTests
    {
        private static FamilySpec Load()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", "pipe-elbow.spec.json")));
        }

        [Fact]
        public void ElbowConnectorsUseTheFittingSystemAndAngle()
        {
            var spec = Load();
            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.All(spec.Connectors, c => Assert.Equal("Fitting", c.System));   // filled in for fittings
            var c0 = Connectors.ResolveAll(spec, new SpecResolver(spec, spec.Types[1]))[0];
            Assert.Equal(80, c0.Diameter, 6);
            Assert.Equal(90, c0.Angle.Value, 6);
            Assert.Equal("Angle", c0.AngleParam);
        }

        [Fact]
        public void FittingsNeedAPartTypeAndTheRightConnectors()
        {
            var spec = Load();
            spec.PartType = "tee";
            var v = SpecValidator.Validate(spec);
            Assert.Equal("Tee", spec.PartType);
            Assert.Contains(v.Errors, e => e.Contains("A Tee needs 3 connector(s)"));
            spec.PartType = null;
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("needs a 'partType'"));
            spec.PartType = "bend";
            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.Equal("Elbow", spec.PartType);
        }
    }

    public class PlanSymbolTests
    {
        private static FamilySpec Load(string file)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", file)));
        }

        [Fact]
        public void FanCoilShowsItsSymbolInPlan()
        {
            var spec = Load("fan-coil-unit.spec.json");
            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.True(PlanSymbols.SymbolOnly(spec));
            Assert.False(PlanSymbols.AsDetail(spec));
            var y = Visibility.ResolveAll(spec, new SpecResolver(spec, spec.Types[2]));
            Assert.Equal(-600, y[0].Points[0][0], 6);    // the outline follows Width = 1200
            var scene = PreviewScene.Build(spec);
            Assert.True((bool)scene["scenes"]["FCU-300"]["symbolOnly"]);
        }

        [Fact]
        public void SettingsAreTidiedAndChecked()
        {
            var spec = Load("fan-coil-unit.spec.json");
            spec.PlanSymbol = new PlanSymbolSpec { Show = "Symbol + 3D", As = "Detail component" };
            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.Equal(PlanSymbols.With3D, spec.PlanSymbol.Show);
            Assert.Equal(PlanSymbols.Detail, spec.PlanSymbol.As);
            spec.Symbols = null;
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("'planSymbol' needs 'symbols'"));
        }

        [Fact]
        public void FilledPiesAndCirclesResolveExactly()
        {
            var spec = Load("fan-coil-unit.spec.json");
            spec.PlanSymbol = new PlanSymbolSpec { Show = "only", As = "annotation" };
            spec.Symbols = new List<SymbolSpec>
            {
                new SymbolSpec { Kind = "filled", Center = new List<JToken> { 0, 0 }, Radius = 2.5, Angle = new List<JToken> { -90, 90 } },
                new SymbolSpec { Kind = "mask", Center = new List<JToken> { 0, 0 }, Radius = 3 },
            };
            Assert.True(SpecValidator.Validate(spec).Ok, string.Join("; ", SpecValidator.Validate(spec).Errors));
            var y = Visibility.ResolveAll(spec, new SpecResolver(spec, spec.Types[0]));
            Assert.True(y[0].Sector); Assert.Equal(-90, y[0].A0); Assert.Equal(90, y[0].A1);
            Assert.Equal(new[] { 0.0, 0.0 }, y[0].Points.Last());   // a pie closes at the centre
            Assert.True(y[1].Sector); Assert.Equal(360, y[1].A1 - y[1].A0);
        }

        [Fact]
        public void SavedSymbolsMatchTheirNameWords()
        {
            var lib = new List<SavedSymbol>
            {
                new SavedSymbol { Name = "Sprinkler" },
                new SavedSymbol { Name = "Pendent sprinkler" },
                new SavedSymbol { Name = "Upright sprinkler" },
            };
            Assert.Equal("Pendent sprinkler", SymbolLibrary.Match("Pendent glass bulb sprinklers, K80", lib).Name);
            Assert.Equal("Sprinkler", SymbolLibrary.Match("sidewall sprinkler", lib).Name);
            Assert.Null(SymbolLibrary.Match("ceiling diffuser", lib));
            Assert.Null(SymbolLibrary.Match("glass panel", new List<SavedSymbol> { new SavedSymbol { Name = "Gla" } }));
        }

        [Fact]
        public void GenericAnnotationSymbolsArePrintedSizeAndPreviewAt1To50()
        {
            var spec = Load("fan-coil-unit.spec.json");
            spec.PlanSymbol = new PlanSymbolSpec { Show = "only", As = "Generic annotation" };
            spec.Symbols = new List<SymbolSpec> { new SymbolSpec { Kind = "circle", Center = new List<JToken> { 0, 0 }, Radius = 3 } };
            Assert.True(SpecValidator.Validate(spec).Ok);
            Assert.Equal(PlanSymbols.Annotation, spec.PlanSymbol.As);
            Assert.True(PlanSymbols.AsComponent(spec));
            var scene = PreviewScene.Build(spec);
            Assert.Equal(150, (double)scene["scenes"]["FCU-300"]["symbols"][0]["radius"], 6);
        }

    }

    public class VisibilityTests
    {
        private static FamilySpec Load()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "samples"))) dir = Path.GetDirectoryName(dir);
            return JsonConvert.DeserializeObject<FamilySpec>(File.ReadAllText(Path.Combine(dir, "samples", "visibility-demo.spec.json")));
        }

        [Fact]
        public void DetailAndViewNamesAreTidied()
        {
            var spec = Load();
            spec.Solids[1].Detail = new List<string> { "Fine", "MEDIUM", "bogus" };
            spec.Solids[2].Detail = new List<string> { "coarse", "medium", "fine" };   // everywhere → dropped
            spec.Solids[3].Views = new List<string> { "Top", "left" };
            var v = SpecValidator.Validate(spec);
            Assert.True(v.Ok, v.ToString());
            Assert.Equal(new[] { "medium", "fine" }, spec.Solids[1].Detail);
            Assert.Null(spec.Solids[2].Detail);
            Assert.Equal(new[] { "plan", "side" }, spec.Solids[3].Views);
        }

        [Fact]
        public void SubcategoriesAreChecked()
        {
            var spec = Load();
            Assert.Equal("Hardware", spec.Solids.First(x => x.Id == "handle").Subcategory);
            spec.Solids[0].Subcategory = "Bad|Name";
            Assert.Contains(SpecValidator.Validate(spec).Errors, e => e.Contains("Subcategory 'Bad|Name'"));
        }

        [Fact]
        public void VisibleMustNameAYesNoParameter()
        {
            var spec = Load();
            spec.Solids[0].Visible = "Carcass Material";
            var v = SpecValidator.Validate(spec);
            Assert.False(v.Ok);
            Assert.Contains(v.Errors, e => e.Contains("yes/no parameter"));
        }

        [Fact]
        public void PreviewHidesSwitchedOffPartsPerType()
        {
            var scene = PreviewScene.Build(Load());
            var withHandle = (JArray)scene["scenes"]["With handle"]["objects"];
            var handleless = (JArray)scene["scenes"]["Handleless"]["objects"];
            Assert.False((bool)withHandle.First(o => (string)o["id"] == "handle")["hidden"]);
            Assert.True((bool)handleless.First(o => (string)o["id"] == "handle")["hidden"]);
            Assert.Equal("coarse", (string)withHandle.First(o => (string)o["id"] == "standin")["detail"][0]);
            var symbols = (JArray)scene["scenes"]["With handle"]["symbols"];
            Assert.Equal(2, symbols.Count);
            Assert.Equal("arc", (string)symbols[0]["kind"]);
            Assert.Equal(270, (double)symbols[0]["a0"], 6);
        }

        [Fact]
        public void SymbolsAreResolvedAndChecked()
        {
            var spec = Load();
            var res = new SpecResolver(spec, spec.Types[0]);
            var rect = Visibility.Resolve(new SymbolSpec { Kind = "rect", Center = new List<JToken> { 0, 0 }, Size = new List<JToken> { 600, 560 } }, res, "r");
            Assert.True(rect.Closed);
            Assert.Equal(4, rect.Points.Count);
            Assert.Equal(-300, rect.Points[0][0], 6);
            var arc = Visibility.Resolve(new SymbolSpec { Kind = "arc", Radius = 100, Angle = new List<JToken> { 350, 10 } }, res, "a");
            Assert.Equal(370, arc.A1, 6);   // wraps past 360
            spec.Symbols.Add(new SymbolSpec { Kind = "circle", Radius = 0.5 });
            spec.Symbols.Add(new SymbolSpec { Kind = "line", Points = new List<List<JToken>> { new List<JToken> { 0, 0 } } });
            var v = SpecValidator.Validate(spec);
            Assert.Contains(v.Errors, e => e.Contains("at least 1 mm"));
            Assert.Contains(v.Errors, e => e.Contains("at least 2"));
        }
    }

    public class SheetTests
    {
        [Fact]
        public void ThickenKeepsTheWallThroughEveryBend()
        {
            // An L: 100 along x, then 50 up; 2 mm sheet, centreline bend 3 → inner radius 2, outer 4.
            var outline = Curves.Thicken(new List<double[]> { new double[] { 0, 0 }, new double[] { 100, 0 }, new double[] { 100, 50 } }, 2, 3);
            Assert.Equal(6, outline.Count);
            Assert.Equal(new double[] { 0, 1, 0 }, outline[0]);                       // left side starts 1 mm above the centreline
            Assert.Equal(99, outline[1][0], 6); Assert.Equal(1, outline[1][1], 6);   // inside corner of the left turn
            Assert.Equal(2, outline[1][2], 6);                                         // inner radius
            Assert.Equal(101, outline[4][0], 6); Assert.Equal(-1, outline[4][1], 6); // outside corner
            Assert.Equal(4, outline[4][2], 6);                                         // outer radius
            Assert.Null(Curves.CheckProfile(outline));
        }

        [Fact]
        public void ThickenRejectsBendsTighterThanHalfTheSheet()
        {
            var e = Assert.Throws<FormatException>(() => Curves.Thicken(new List<double[]> { new double[] { 0, 0 }, new double[] { 50, 0 }, new double[] { 50, 50 } }, 4, 1));
            Assert.Contains("less than half the thickness", e.Message);
        }
    }

    public class FamilyTemplateTests
    {
        [Theory]
        [InlineData("Create a ceiling-mounted sensor.", "ceiling based")]
        [InlineData("Make it face-based so it can attach to a sloped panel.", "face based")]
        [InlineData("Build a floor-based register.", "floor based")]
        [InlineData("Use a line based template for a trim strip.", "line based")]
        [InlineData("Create a pattern-based panel for a divided surface.", "Pattern Based")]
        [InlineData("Make a roof-based exhaust fan.", "roof based")]
        [InlineData("Build a generic model that spans two levels.", "two level based")]
        [InlineData("Make a bracket mounted on the wall.", "wall based")]
        [InlineData("Make the bracket based on a wall.", "wall based")]
        [InlineData("Use a two-level-based template.", "two level based")]
        [InlineData("Make a wall based on the reference drawing.", null)]
        [InlineData("Build this cabinet based on the photo.", null)]
        [InlineData("Create a chair placed on the floor.", null)]
        [InlineData("Make it face-based, not wall-based.", "face based")]
        [InlineData("It should be wall-based or ceiling-based.", null)]
        public void RecognizesPlacementRequests(string description, string expected)
        {
            Assert.Equal(expected, FamilyTemplates.FromRequest(description));
        }

        [Fact]
        public void KeepsTemplateKindWhenCopyingTheSpec()
        {
            var family = new FamilySpec { TemplateKind = "face based" };
            Assert.Equal("face based", family.Clone().TemplateKind);
        }
    }

    public class CurvesTests
    {
        [Fact]
        public void RoundedRectangleHasFourArcsTangentToTheSides()
        {
            var pts = new System.Collections.Generic.List<double[]> { new double[] { 0, 0, 10 }, new double[] { 100, 0, 10 }, new double[] { 100, 50, 10 }, new double[] { 0, 50, 10 } };
            var segs = Curves.Fillet2D(pts);
            Assert.Equal(8, segs.Count);
            Assert.Equal(4, segs.Count(x => x.IsArc));
            var first = segs.First(x => !x.IsArc);
            Assert.Equal(10, first.A[0], 6); Assert.Equal(90, first.B[0], 6);   // bottom edge shortened by r at both ends
            var arc = segs.First(x => x.IsArc);
            double cx = 90, cy = 10;                                          // corner (100,0) → centre (90,10)
            Assert.Equal(10, Math.Sqrt(Math.Pow(arc.M[0] - cx, 2) + Math.Pow(arc.M[1] - cy, 2)), 6);
            Assert.Null(Curves.CheckProfile(pts));
        }

        [Theory]
        [InlineData(127.0, true)]
        [InlineData(128.0, true)]
        [InlineData(127.999, false)]
        public void RoundedProfileChecksRemainingEdgeWithinNumericalTolerance(double height, bool fits)
        {
            double[][] profile =
            {
                new[] { 0.0, 0.0, 63.5 },
                new[] { 450.0, 0.0, 63.5 },
                new[] { 450.0, height, 63.5 },
                new[] { 0.0, height, 63.5 },
            };

            string error = Curves.CheckProfile(profile);
            if (fits)
                Assert.Null(error);
            else
                Assert.Contains($"{height - 127.0:0.######} mm sliver", error);
        }

        [Fact]
        public void OversizedFilletIsReported()
        {
            var pts = new System.Collections.Generic.List<double[]> { new double[] { 0, 0, 30 }, new double[] { 50, 0, 30 }, new double[] { 50, 50 }, new double[] { 0, 50 } };
            Assert.Contains("only 50", Curves.CheckProfile(pts));
        }

        [Fact]
        public void HandlePathGetsTwoBends()
        {
            var path = new System.Collections.Generic.List<double[]> { new double[] { 0, 0, 0 }, new double[] { 0, -60, 0 }, new double[] { 0, -60, 200 }, new double[] { 0, 0, 200 } };
            var segs = Curves.Bend3D(path, 25);
            Assert.Equal(2, segs.Count(x => x.IsArc));
            Assert.Equal(3, segs.Count(x => !x.IsArc));
            Assert.Null(Curves.CheckPath(path, 25));
            Assert.NotNull(Curves.CheckPath(path, 80)); // 80 mm bends do not fit a 60 mm leg
        }

        [Fact]
        public void SweepAndRoundLoftValidate()
        {
            var s = new FamilySpec
            {
                Name = "Rail", Mode = SpecModes.Complex,
                Solids =
                {
                    new SolidSpec { Id = "rail", Kind = "sweep", Radius = 20, Bend = 60,
                        Path = new() { new() { -500, 0, 900 }, new() { 500, 0, 900 }, new() { 500, 0, 0 } } },
                    new SolidSpec { Id = "duct", Kind = "loft",
                        Bottom = new LoftSection { Z = 0, Center = new() { 0, 0 }, Radius = 100 },
                        Top = new LoftSection { Z = 300, Center = new() { 0, 0 }, Size = new() { 400, 300 } } },
                    new SolidSpec { Id = "slab", Kind = "box", Fillet = 50, X = new() { -300, 300 }, Y = new() { -200, 200 }, Z = new() { 0, 20 } },
                },
            };
            var v = SpecValidator.Validate(s);
            Assert.True(v.Ok, v.ToString());
            var rail = new SpecResolver(s).Resolve(s.Solids[0]);
            Assert.Equal(-520, rail.Min[0], 6); Assert.Equal(920, rail.Max[2], 6);
            var duct = new SpecResolver(s).Resolve(s.Solids[1]);
            Assert.Equal(100, duct.LoftBottom[5], 6);
            s.Solids[2].Fillet = 250;
            Assert.Contains(SpecValidator.Validate(s).Errors, e => e.Contains("too big"));
        }

        [Fact]
        public void DesignEstimateFromRecentRuns()
        {
            var a = new AppSettings();
            Assert.Null(a.DesignEstimate());
            a.RecordDesignTime(40); a.RecordDesignTime(55);
            Assert.Equal("about 60 s", a.DesignEstimate());
            foreach (var v in new[] { 70, 95, 110, 130, 150, 160, 170 }) a.RecordDesignTime(v);
            Assert.Equal(8, a.RecentDesignSeconds.Count);
            Assert.Equal("about 2-3 min", a.DesignEstimate());
        }

        [Fact]
        public void ApprovedExamplesMatchSimilarRequests()
        {
            var spec = Newtonsoft.Json.Linq.JObject.Parse("{\"name\":\"x\"}");
            var lib = new List<SavedExample>
            {
                new SavedExample { Name = "PVC Tee Socket", Category = "Pipe Fittings", Mode = "parametric", Description = "PVC-U socket tee 20-63 mm", Spec = spec },
                new SavedExample { Name = "Pipe Elbow Butt Weld", Category = "Pipe Fittings", Mode = "parametric", Description = "steel elbow with angle", Spec = spec },
                new SavedExample { Name = "Fan Coil Unit", Category = "Mechanical Equipment", Mode = "parametric", Description = "ceiling fan coil", Spec = spec },
            };
            var m = ExampleLibrary.Matches("A PVC tee with solvent sockets, 25 to 110 mm", "Pipe Fittings", "parametric", 2, lib);
            Assert.Equal("PVC Tee Socket", m[0].Name);
            Assert.Empty(ExampleLibrary.Matches("A 3-seat sofa", "Furniture", "parametric", 2, lib));
            // Auto category: two shared words are needed
            Assert.Equal("Fan Coil Unit", ExampleLibrary.Matches("ducted fan coil, 4 pipe", "Auto", "parametric", 2, lib)[0].Name);
            Assert.Empty(ExampleLibrary.Matches("a fan", "Auto", "parametric", 2, lib));
            // The prompt carries the user's examples
            var u = Prompts.DesignUser("tee", "Pipe Fittings", 0, null, new List<(string, string)> { ("PVC Tee Socket", "{}") });
            Assert.Contains("OWN approved families", u); Assert.Contains("[PVC Tee Socket]", u);
        }

        [Fact]
        public void TypeTableFromExcelSetsTypes()
        {
            var t = TypeTable.Parse("Type\tNominal Diameter\tSocket depth\tHas Cap\tColour\nDN20\t20 mm\t16\tyes\tGrey\nDN25\t25\t1,9\tno\tBlue\n");
            Assert.Equal(4, t.Columns.Count); Assert.Equal(2, t.Rows.Count);
            Assert.Contains("| DN25 | 25 |", t.ToPrompt());
            var spec = new FamilySpec();
            spec.Parameters.Add(new ParamSpec { Name = "Nominal Diameter", Kind = ParamKinds.Length, Value = 15 });
            spec.Parameters.Add(new ParamSpec { Name = "Socket Depth", Kind = ParamKinds.Length, Value = 10 });
            spec.Parameters.Add(new ParamSpec { Name = "Has Cap", Kind = ParamKinds.YesNo, Value = false });
            spec.Types.Add(new TypeSpec { Name = "Default", Values = new Dictionary<string, Newtonsoft.Json.Linq.JToken> { ["Nominal Diameter"] = 15 } });
            var notes = t.Apply(spec);
            Assert.Equal(new[] { "DN20", "DN25" }, spec.Types.Select(x => x.Name).ToArray());
            Assert.Equal(20.0, (double)spec.Types[0].Values["Nominal Diameter"]);
            Assert.Equal(16.0, (double)spec.Types[0].Values["Socket Depth"]);
            Assert.True((bool)spec.Types[0].Values["Has Cap"]);
            Assert.False((bool)spec.Types[1].Values["Has Cap"]);
            Assert.Contains(notes, n => n.Contains("Colour"));
        }

        [Fact]
        public void EditExistingMergesTheFamilysParametersAndPlanes()
        {
            var sk = new FamilySpec { Name = "Valve", Category = "Pipe Accessories", EditExisting = true };
            sk.Parameters.Add(new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 120 });
            sk.Planes.Add(new PlaneSpec { Name = "Right", Axis = "x", Offset = 60 });
            sk.Types.Add(new TypeSpec { Name = "DN50", Values = new Dictionary<string, Newtonsoft.Json.Linq.JToken> { ["Width"] = 120 } });
            sk.Types.Add(new TypeSpec { Name = "DN80", Values = new Dictionary<string, Newtonsoft.Json.Linq.JToken> { ["Width"] = 160 } });
            // Additions: only a 2D symbol line using the existing plane offset, no solids.
            var add = Newtonsoft.Json.Linq.JObject.Parse("{\"name\":\"x\",\"category\":\"Generic Models\",\"types\":[{\"name\":\"DN80\",\"values\":{}}],\"symbols\":[{\"kind\":\"line\",\"points\":[[0,0],[\"Width/2\",0]]}]}").ToObject<FamilySpec>();
            Assert.Contains(SpecValidator.Validate(add).Errors, e => e.Contains("At least one solid"));
            EditMerge.Merge(add, sk);
            Assert.True(add.EditExisting); Assert.Equal("Pipe Accessories", add.Category);
            Assert.Equal(new[] { "DN50", "DN80" }, add.Types.Select(t => t.Name).ToArray());
            Assert.Equal(160.0, (double)add.Types[1].Values["Width"]);
            var v = SpecValidator.Validate(add);
            Assert.True(v.Ok, v.ToString());
            string editPrompt = Prompts.EditRequest("Family: Valve", "{}", "add a symbol");
            Assert.Contains("ANALYSE THE EXISTING FAMILY", editPrompt);
            Assert.Contains("WHAT THINGS NEED TO UPDATE", editPrompt);
        }

        [Fact]
        public void EditExistingSupportsElementDeletionsParameterUpdatesAndVoidCuts()
        {
            var sk = new FamilySpec { Name = "Cabinet", Category = "Casework", EditExisting = true };
            sk.Parameters.Add(new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 1000 });
            sk.Parameters.Add(new ParamSpec { Name = "Depth", Kind = ParamKinds.Length, Value = 600 });
            sk.Parameters.Add(new ParamSpec { Name = "Obsolete", Kind = ParamKinds.Text, Value = "old" });
            sk.Parameters.Add(new ParamSpec { Name = "Finish", Kind = ParamKinds.Material, Value = "Oak" });
            sk.Materials.Add(new MaterialSpec { Name = "Oak", Color = "#C8A06A" });
            sk.Planes.Add(new PlaneSpec { Name = "Left", Axis = "x", Offset = "-Width/2" });
            sk.Planes.Add(new PlaneSpec { Name = "Right", Axis = "x", Offset = "Width/2" });
            sk.Types.Add(new TypeSpec { Name = "1000mm", Values = new Dictionary<string, Newtonsoft.Json.Linq.JToken> { ["Width"] = 1000, ["Depth"] = 600 } });
            sk.Types.Add(new TypeSpec { Name = "LegacyType", Values = new Dictionary<string, Newtonsoft.Json.Linq.JToken> { ["Width"] = 800, ["Depth"] = 500 } });

            var editJson = @"{
              ""name"": ""Cabinet"",
              ""deleteElements"": [4012, 4015, 4012],
              ""deleteParameters"": [""Obsolete""],
              ""deleteTypes"": [""LegacyType""],
              ""workPlaneBased"": true,
              ""parameters"": [
                { ""name"": ""Width"", ""kind"": ""length"", ""value"": 1200, ""clearFormula"": true },
                { ""name"": ""Depth"", ""kind"": ""length"", ""formula"": ""Width / 2"" }
              ],
              ""solids"": [
                { ""id"": ""cable_cutout"", ""kind"": ""cylinder"", ""void"": true, ""axis"": ""z"", ""center"": [0, 0], ""radius"": 30, ""range"": [0, 50] }
              ],
              ""types"": [
                { ""name"": ""1000mm"", ""values"": { ""Width"": 1200 } }
              ]
            }";
            var edit = Newtonsoft.Json.JsonConvert.DeserializeObject<FamilySpec>(editJson);
            EditMerge.Merge(edit, sk);
            var v = SpecValidator.Validate(edit);
            Assert.True(v.Ok, v.ToString());
            Assert.Equal(new long[] { 4012, 4015 }, edit.DeleteElements.ToArray());
            Assert.DoesNotContain(edit.Parameters, p => p.Name == "Obsolete");
            Assert.Single(edit.Types);
            Assert.Equal("1000mm", edit.Types[0].Name);
            var w = edit.Parameters.Single(p => p.Name == "Width");
            Assert.True(w.UpdateExisting);
            Assert.True(w.ClearFormula);
            var d = edit.Parameters.Single(p => p.Name == "Depth");
            Assert.Equal("Width / 2", d.Formula);
            var checks = SpecChecks.Run(edit, v);
            Assert.Contains(checks.Passed, p => p.Contains("#4012, #4015"));
            Assert.Contains(checks.Passed, p => p.Contains("Obsolete"));
            Assert.Contains(checks.Passed, p => p.Contains("LegacyType"));
            Assert.DoesNotContain(checks.Notes, n => n.Contains("does not cut any solid"));
        }

        [Fact]
        public void UpdateCheckComparesVersionsAndReadsGitHub()
        {
            Assert.True(UpdateCheck.IsNewer("v3.0.0", "2.0.7"));
            Assert.True(UpdateCheck.IsNewer("v0.2.0", "0.1.0"));
            Assert.True(UpdateCheck.IsNewer("0.1.1-beta", "0.1.0"));
            Assert.False(UpdateCheck.IsNewer("v0.1.0", "0.1.0"));
            Assert.False(UpdateCheck.IsNewer("v0.0.9", "0.1.0"));
            Assert.False(UpdateCheck.IsNewer("latest", "0.1.0"));
            var r = UpdateCheck.ParseRelease("{\"tag_name\":\"v0.2.0\",\"html_url\":\"https://github.com/Neo007-Black/FamilyForge/releases/tag/v0.2.0\",\"assets\":[{\"name\":\"README.txt\",\"browser_download_url\":\"https://x/r\"},{\"name\":\"FamilyForge-Setup.exe\",\"browser_download_url\":\"https://x/s.exe\"}]}");
            Assert.Equal("0.2.0", r.Version); Assert.Equal("https://x/s.exe", r.Download);
        }

        [Fact]
        public void OneOutlineExtrusionsAndExpressionFacesFlex()
        {
            var json = @"{ ""name"": ""Pipe Support"", ""category"": ""Generic Models"", ""mode"": ""parametric"",
              ""parameters"": [ { ""name"": ""Pipe Diameter"", ""kind"": ""length"", ""value"": 60 }, { ""name"": ""Plate Width"", ""kind"": ""length"", ""value"": 120 },
                                { ""name"": ""Plate Thickness"", ""kind"": ""length"", ""value"": 8 } ],
              ""planes"": [ { ""name"": ""Left"", ""axis"": ""x"", ""offset"": ""-Plate Width/2"" }, { ""name"": ""Right"", ""axis"": ""x"", ""offset"": ""Plate Width/2"" } ],
              ""dimensions"": [ { ""from"": ""Left"", ""to"": ""Right"", ""param"": ""Plate Width"" } ],
              ""equalities"": [ [""Left"", ""Center (Left/Right)"", ""Right""] ],
              ""solids"": [
                { ""id"": ""base"", ""kind"": ""extrude"", ""plane"": ""xz"", ""range"": [-30, 30],
                  ""profile"": [[""Left"", 0], [""Right"", 0], [""Right"", ""Plate Thickness""], [""Left"", ""Plate Thickness""]] },
                { ""id"": ""web"", ""kind"": ""box"", ""x"": [-4, 4], ""y"": [-30, 30], ""z"": [""Plate Thickness"", ""Pipe Diameter + 20""] },
                { ""id"": ""clamp"", ""kind"": ""cylinder"", ""axis"": ""y"", ""center"": [0, 100], ""radius"": ""Pipe Diameter/2 + 4"", ""innerRadius"": ""Pipe Diameter/2"", ""range"": [-15, 15] } ],
              ""types"": [ { ""name"": ""DN50"", ""values"": { ""Pipe Diameter"": 60, ""Plate Width"": 120, ""Plate Thickness"": 8 } } ] }";
            var spec = Newtonsoft.Json.JsonConvert.DeserializeObject<FamilySpec>(json);
            Assert.True(SpecValidator.Validate(spec).Ok, string.Join("; ", SpecValidator.Validate(spec).Errors));
            var prep = Flex.Prepare(spec, out var locks);
            Assert.True(SpecValidator.Validate(prep).Ok, string.Join("; ", SpecValidator.Validate(prep).Errors));
            // outline: Left/Right edges lock as they are; the Plate Thickness edge gets a driven plane; the 0 edge stays fixed
            var b = prep.Solids.First(x => x.Id == "base");
            Assert.Contains(locks, l => l.SolidId == "base" && l.Plane == "Left" && l.Axis == 0);
            Assert.Contains(locks, l => l.SolidId == "base" && l.Plane == "Right" && l.Axis == 0);
            var top = locks.Single(l => l.SolidId == "base" && l.Axis == 2);
            Assert.StartsWith("FF base", top.Plane);
            Assert.Equal(top.Plane, (string)b.Profile[2][1]); Assert.Equal(top.Plane, (string)b.Profile[3][1]);
            Assert.Equal(0, (int)b.Profile[0][1]);
            // box faces given as expressions become driven planes (locked by name, no FlexLock)
            var web = prep.Solids.First(x => x.Id == "web");
            Assert.StartsWith("FF web", (string)web.Z[1]);
            Assert.DoesNotContain(locks, l => l.SolidId == "web");
            Assert.Contains(prep.Dimensions, d => d.To == (string)web.Z[1] && d.From == "Ref. Level");
            // the original spec is untouched
            Assert.Equal("Plate Thickness", (string)spec.Solids[0].Profile[2][1]);
            Assert.Contains("ONE OUTLINE FIRST", Prompts.DesignSystem("parametric", "metric", null));
        }

        [Fact]
        public void ImageBreakdownIsAskedAndRead()
        {
            Assert.Contains("BREAK IT DOWN FIRST", Prompts.DesignUser("a valve", "Pipe Accessories", 2));
            Assert.DoesNotContain("BREAK IT DOWN FIRST", Prompts.DesignUser("a valve", "Pipe Accessories", 0));
            var spec = Newtonsoft.Json.JsonConvert.DeserializeObject<FamilySpec>("{\"name\":\"v\",\"imageParts\":[{\"part\":\"Clamp ring\",\"seenIn\":\"front\",\"size\":\"OD 68\",\"source\":\"estimated\",\"ids\":[\"clamp\"]}]}");
            Assert.Equal("estimated", spec.ImageParts[0].Source);
            Assert.Equal("clamp", spec.Clone().ImageParts[0].Ids[0]);
        }

        [Theory]
        [InlineData(0.0, 5.0)]
        [InlineData(0.5, 5.0)]
        [InlineData(5.0, -5.0)]
        public void AutomaticDimensionsSkipOffsetsThatCollapseOrCrossTheDatum(double first, double second)
        {
            var spec = new FamilySpec
            {
                Mode = SpecModes.Parametric,
                Parameters = { new ParamSpec { Name = "Center Shift", Kind = ParamKinds.Length, Value = first } },
                Types =
                {
                    new TypeSpec { Name = "A", Values = new() { ["Center Shift"] = first } },
                    new TypeSpec { Name = "B", Values = new() { ["Center Shift"] = second } },
                },
                Solids =
                {
                    new SolidSpec { Id = "lug", Kind = SolidKinds.Box, X = new() { "Center Shift", "Center Shift + 20" }, Y = new() { 0, 20 }, Z = new() { 0, 20 } },
                },
            };

            var prepared = Flex.Prepare(spec, out _);
            Assert.Equal("Center Shift", (string)prepared.Solids[0].X[0]);
            Assert.Single(prepared.Dimensions);
            Assert.Equal((string)prepared.Solids[0].X[1], prepared.Dimensions[0].To);
        }

        [Fact]
        public void CylinderCentresUseDrivenPlanesAndReuseAlreadyDimensionedPlanes()
        {
            var spec = new FamilySpec
            {
                Mode = SpecModes.Parametric,
                Parameters = { new ParamSpec { Name = "Pitch", Kind = ParamKinds.Length, Value = 50 } },
                Planes =
                {
                    new PlaneSpec { Name = "Lug X", Axis = "x", Offset = "Pitch" },
                    new PlaneSpec { Name = "Lug Height", Axis = "z", Offset = "Pitch + 10" },
                },
                Dimensions = { new DimSpec { From = BuiltInPlanes.CenterLR, To = "Lug X", Param = "Pitch" } },
                Solids =
                {
                    new SolidSpec { Id = "lug", Kind = SolidKinds.Cylinder, Axis = "y", Center = new() { "Lug X", "Lug Height" }, Radius = 10, Range = new() { 0, 20 } },
                    new SolidSpec { Id = "other lug", Kind = SolidKinds.Cylinder, Axis = "y", Center = new() { -30, "Pitch + 10" }, Radius = 10, Range = new() { 0, 20 } },
                },
            };
            var prepared = Flex.Prepare(spec, out _);
            Assert.Equal("Lug X", (string)prepared.Solids[0].Center[0]);
            string driven = (string)prepared.Solids[0].Center[1];
            Assert.NotEqual("Lug Height", driven);
            Assert.Equal(driven, (string)prepared.Solids[1].Center[1]);
            Assert.Equal(2, prepared.Dimensions.Count);
            Assert.Equal(60, new SpecResolver(prepared).Resolve(prepared.Solids[0]).Center[1], 6);
            Assert.Equal("Lug Height", (string)spec.Solids[0].Center[1]);
        }

        [Fact]
        public void ClevisHangerPartsSizedByInstanceFormulasGetDrivenPlanes()
        {
            var json = @"{ ""name"": ""Clevis"", ""category"": ""Generic Models"", ""mode"": ""parametric"",
              ""parameters"": [ { ""name"": ""Pipe Diameter"", ""kind"": ""length"", ""value"": 60.3, ""instance"": true },
                                { ""name"": ""Bolt Diameter"", ""kind"": ""length"", ""value"": 10 },
                                { ""name"": ""Bolt Height"", ""kind"": ""length"", ""formula"": ""Pipe Diameter + 17"", ""instance"": true } ],
              ""solids"": [
                { ""id"": ""bolt"", ""kind"": ""cylinder"", ""axis"": ""x"", ""center"": [0, ""Bolt Height""], ""radius"": ""Bolt Diameter / 2"", ""range"": [""-(Pipe Diameter / 2 + 24)"", ""Pipe Diameter / 2 + 8""] },
                { ""id"": ""lug"", ""kind"": ""box"", ""x"": [""Pipe Diameter / 2 + 8"", ""Pipe Diameter / 2 + 14.5""], ""y"": [-9, 9], ""z"": [""Bolt Height - 8"", ""Bolt Height + 8""] } ],
              ""types"": [ { ""name"": ""A"", ""values"": { ""Bolt Diameter"": 10 } } ] }";
            var spec = Newtonsoft.Json.JsonConvert.DeserializeObject<FamilySpec>(json);
            Nested.PropagateInstance(spec);
            var prep = Flex.Prepare(spec, out var locks);
            Assert.Empty(locks);                                   // boxes and cylinder ends: planes only
            Assert.True(prep.Planes.Count > spec.Planes.Count);     // ... so the builder must still use the prepared spec
            Nested.PropagateInstance(prep);
            Assert.True(prep.Parameters.Where(p => p.Name.StartsWith("FF ")).All(p => p.Instance));
            var v = SpecValidator.Validate(prep); Assert.True(v.Ok, string.Join("; ", v.Errors));
            Assert.StartsWith("FF bolt", (string)prep.Solids[0].Range[0]);
            Assert.StartsWith("FF lug", (string)prep.Solids[1].X[1]);
        }

        [Fact]
        public void PromptsIncludeFittingElevationCenteringAndCircularFlangeNuts()
        {
            var prompt = Prompts.DesignSystem(SpecModes.Parametric, "metric", null);
            Assert.Contains("Center of Elevation", prompt);
            Assert.Contains("Pipe Accessories", prompt);
            Assert.Contains("Circular Array", prompt);
            Assert.Contains("RadialArray", prompt);
            Assert.Contains("Bolt Circle Diameter / 2", prompt);
        }

        [Fact]
        public void CircularRepeatResolvesFlangeNutsAndSkipsLineArrays()
        {
            var spec = new FamilySpec
            {
                Name = "Pipe Flange",
                Category = "Pipe Fittings",
                PartType = "Union",
                Mode = SpecModes.Parametric,
                Parameters =
                {
                    new ParamSpec { Name = "Nominal Diameter", Kind = ParamKinds.Length, Value = 100, Instance = true },
                    new ParamSpec { Name = "Bolt Circle Diameter", Kind = ParamKinds.Length, Value = 180 },
                    new ParamSpec { Name = "Bolt Count", Kind = ParamKinds.Integer, Value = 8 },
                    new ParamSpec { Name = "Flange Thickness", Kind = ParamKinds.Length, Value = 20 },
                },
                Planes =
                {
                    new PlaneSpec { Name = "Back", Axis = "y", Offset = "Flange Thickness / 2" },
                    new PlaneSpec { Name = "Front", Axis = "y", Offset = "-Flange Thickness / 2" },
                },
                Dimensions =
                {
                    new DimSpec { From = "Front", To = "Back", Param = "Flange Thickness" },
                },
                Equalities =
                {
                    new List<string> { "Front", BuiltInPlanes.CenterFB, "Back" },
                },
                Solids =
                {
                    new SolidSpec { Id = "ring", Kind = SolidKinds.Cylinder, Axis = "y", Center = new() { 0, 0 }, Radius = 110, InnerRadius = 57, Range = new() { "Front", "Back" } },
                    new SolidSpec
                    {
                        Id = "nut", Kind = SolidKinds.Polygon, Axis = "y", Sides = 6, AcrossFlats = 24,
                        Center = new() { "Bolt Circle Diameter / 2", 0 }, Range = new() { 10, 24 },
                        Repeat = new RepeatSpec { Count = "Bolt Count", Axis = "y", Center = new() { 0, 0, 0 }, Angle = 360 }
                    },
                },
                Connectors = new()
                {
                    new ConnectorSpec { Id = "a", Domain = "pipe", System = "Fitting", At = new() { 0, -10, 0 }, Direction = "-y", Diameter = "Nominal Diameter" },
                    new ConnectorSpec { Id = "b", Domain = "pipe", System = "Fitting", At = new() { 0, 10, 0 }, Direction = "+y", Diameter = "Nominal Diameter" },
                },
                Types = { new TypeSpec { Name = "DN100", Values = new() { ["Bolt Circle Diameter"] = 180, ["Bolt Count"] = 8, ["Flange Thickness"] = 20 } } },
            };

            var v = SpecValidator.Validate(spec);
            Assert.True(v.Ok, string.Join("; ", v.Errors));

            var prep = LineArrays.Prepare(spec, out var made);
            Assert.Empty(made);
            Assert.Empty(prep.Nested ?? new List<NestedSpec>());

            var res = new SpecResolver(spec, spec.Types[0]);
            var copies = res.ResolveAll(spec.Solids[1]);
            Assert.Equal(8, copies.Count);
            // Radius from Y axis = 90 mm; 8 nuts every 45 deg around Y
            for (int k = 0; k < 8; k++)
            {
                double x = copies[k].Center[0], z = copies[k].Center[1];
                Assert.Equal(90.0, Math.Sqrt(x * x + z * z), 3);
            }
            Assert.Equal(0.0, copies[2].Center[0], 3);
            Assert.Equal(-90.0, copies[2].Center[1], 3);
        }

        [Fact]
        public void FittingAndValvePlanAndElevationCenterCheck()
        {
            var centred = new FamilySpec
            {
                Name = "Ball Valve", Category = "Pipe Accessories", Mode = SpecModes.Complex, PartType = "ValveNormal",
                Solids = { new SolidSpec { Id = "body", Kind = SolidKinds.Cylinder, Axis = "x", Center = new() { 0, 0 }, Radius = 40, Range = new() { -60, 60 } } },
                Connectors = new()
                {
                    new ConnectorSpec { Id = "a", Domain = "pipe", At = new() { -60, 0, 0 }, Direction = "-x", Diameter = 50 },
                    new ConnectorSpec { Id = "b", Domain = "pipe", At = new() { 60, 0, 0 }, Direction = "+x", Diameter = 50 },
                },
            };
            var ok = SpecChecks.Run(centred);
            Assert.DoesNotContain(ok.Notes, n => n.Contains("Ref. Level") || n.Contains("Center Elevation"));
            Assert.DoesNotContain(ok.Notes, n => n.Contains("plan view"));

            var raised = new FamilySpec
            {
                Name = "Raised Valve", Category = "Pipe Accessories", Mode = SpecModes.Complex, PartType = "ValveNormal",
                Solids = { new SolidSpec { Id = "body", Kind = SolidKinds.Cylinder, Axis = "x", Center = new() { 0, 100 }, Radius = 40, Range = new() { -60, 60 } } },
                Connectors = centred.Connectors,
            };
            var warn = SpecChecks.Run(raised);
            Assert.Contains(warn.Notes, n => n.Contains("Center Elevation"));

            var shifted = centred.Clone();
            shifted.Connectors[0].At[1] = 12;
            shifted.Connectors[1].At[1] = 12;
            Assert.Contains(SpecChecks.Run(shifted).Notes, n => n.Contains("plan view") && n.Contains("(0, 12)"));
        }

        [Fact]
        public void WallMountDetectionAndPlacementSidePlane()
        {
            Assert.Equal("on wall", FamilyTemplates.WallMountFromRequest("wall based sconce mounted on wall"));
            Assert.Equal("on wall", FamilyTemplates.WallMountFromRequest("surface-mounted wall cabinet"));
            Assert.Equal("recessed", FamilyTemplates.WallMountFromRequest("recessed wall distribution board"));
            Assert.Equal("recessed", FamilyTemplates.WallMountFromRequest("in-wall electrical panel"));
            Assert.Null(FamilyTemplates.WallMountFromRequest("wall based electrical panel"));

            Assert.True(BuiltInPlanes.TryGet(BuiltInPlanes.PlacementSide, out var axis));
            Assert.Equal("y", axis);

            var onWall = new FamilySpec
            {
                Name = "Wall Switch", Category = "Electrical Fixtures", Mode = SpecModes.Complex, TemplateKind = "wall based",
                Solids = { new SolidSpec { Id = "body", Kind = SolidKinds.Box, X = new() { -45, 45 }, Y = new() { -25, 0 }, Z = new() { 0, 90 } } },
            };
            var ok = SpecChecks.Run(onWall);
            Assert.DoesNotContain(ok.Notes, n => n.Contains("insertion point") || n.Contains("Placement Side"));

            var floating = new FamilySpec
            {
                Name = "Floating Switch", Category = "Electrical Fixtures", Mode = SpecModes.Complex, TemplateKind = "wall based",
                Solids = { new SolidSpec { Id = "body", Kind = SolidKinds.Box, X = new() { -45, 45 }, Y = new() { -80, -30 }, Z = new() { 0, 90 } } },
            };
            var warn = SpecChecks.Run(floating);
            Assert.Contains(warn.Notes, n => n.Contains("Placement Side"));
        }

        [Fact]
        public void ShortCurveValidationRejectsSubMillimeterCurves()
        {
            FamilySpec ComplexOf(SolidSpec s) => new() { Name = "ShortTest", Category = "Generic Models", Mode = SpecModes.Complex, Solids = { s } };

            var shortEdge = ComplexOf(new SolidSpec
            {
                Id = "bevel", Kind = SolidKinds.Extrude, Plane = "xy", Range = new() { 0, 10 },
                Profile = new() { new() { 0, 0 }, new() { 20, 0 }, new() { 20, 0.4 }, new() { 20, 20 }, new() { 0, 20 } },
            });
            Assert.False(SpecValidator.Validate(shortEdge).Ok);

            var tinyArc = ComplexOf(new SolidSpec
            {
                Id = "filletArc", Kind = SolidKinds.Extrude, Plane = "xy", Range = new() { 0, 10 },
                Profile = new() { new() { 0, 0, 0.3 }, new() { 20, 0, 0.3 }, new() { 20, 20, 0.3 }, new() { 0, 20, 0.3 } },
            });
            Assert.False(SpecValidator.Validate(tinyArc).Ok);

            var shortRevolve = ComplexOf(new SolidSpec
            {
                Id = "rev", Kind = SolidKinds.Revolve, Center = new() { 0, 0 },
                Profile = new() { new() { 10, 0 }, new() { 10.4, 0 }, new() { 20, 10 }, new() { 10, 10 } },
            });
            Assert.False(SpecValidator.Validate(shortRevolve).Ok);

            var tinyPoly = ComplexOf(new SolidSpec
            {
                Id = "poly", Kind = SolidKinds.Polygon, Axis = "z", Center = new() { 0, 0 }, Sides = 60, Radius = 5, Range = new() { 0, 10 },
            });
            Assert.False(SpecValidator.Validate(tinyPoly).Ok);

            var tinyBoxFillet = ComplexOf(new SolidSpec
            {
                Id = "box", Kind = SolidKinds.Box, Fillet = 0.5, X = new() { -10, 10 }, Y = new() { -10, 10 }, Z = new() { 0, 10 },
            });
            Assert.False(SpecValidator.Validate(tinyBoxFillet).Ok);

            var validExtrude = ComplexOf(new SolidSpec
            {
                Id = "plate", Kind = SolidKinds.Extrude, Plane = "xy", Range = new() { 0, 10 },
                Profile = new() { new() { 0, 0, 3 }, new() { 20, 0, 3 }, new() { 20, 20, 3 }, new() { 0, 20, 3 } },
            });
            Assert.True(SpecValidator.Validate(validExtrude).Ok, string.Join("; ", SpecValidator.Validate(validExtrude).Errors));
        }

        [Fact]
        public void ExpiredAccessStatusMentionsSupportEmail()
        {
            var s = new AppSettings { DeviceId = "dev12345" };
            string devId = EmailAccess.GetDeviceId(s);
            s.WriteAccessToken(new AccessToken
            {
                Email = "user@example.com",
                Expires = DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd"),
                DeviceId = devId,
                SessionToken = "tok123",
                VerifiedUtc = DateTime.UtcNow,
            });
            var st = EmailAccess.GetStatus(s);
            Assert.True(st.Required);
            Assert.False(st.SignedIn);
            Assert.Contains(EmailAccess.SupportEmail, st.Message);
        }

        [Fact]
        public void SanitizeDiagnosticsRedactsSecretsAndImages()
        {
            string raw = "Revit error: ShortCurveTolerance on end1\n" +
                         "Auth: Bearer abcdef1234567890abcdef\n" +
                         "Anthropic: sk-ant-api03-ABCDEF1234567890\n" +
                         "OpenAI: sk-proj1234567890abcdef1234\n" +
                         "Google: AIzaSyD1234567890abcdef1234567890\n" +
                         "Img: data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAUA";
            string clean = EmailAccess.SanitizeDiagnostics(raw);
            Assert.Contains("ShortCurveTolerance on end1", clean);
            Assert.DoesNotContain("sk-ant-", clean);
            Assert.DoesNotContain("sk-proj", clean);
            Assert.DoesNotContain("AIzaSy", clean);
            Assert.DoesNotContain("abcdef1234567890abcdef", clean);
            Assert.DoesNotContain("iVBORw0KGgo", clean);
            Assert.Contains("[REDACTED]", clean);
            Assert.Contains("[IMAGE_OMITTED]", clean);
        }

        [Fact]
        public void ParametricModeForcesInstanceNonMaterialParamsAndSingleDefaultType()
        {
            var spec = new FamilySpec
            {
                Name = "Cabinet",
                Category = "Casework",
                Mode = SpecModes.Parametric,
                Parameters =
                {
                    new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 800, Instance = false },
                    new ParamSpec { Name = "Board Thickness", Kind = ParamKinds.Length, Formula = "Width / 40", Instance = false },
                    new ParamSpec { Name = "Show Handle", Kind = ParamKinds.YesNo, Value = true, Instance = false },
                    new ParamSpec { Name = "Body Material", Kind = ParamKinds.Material, Value = "Wood", Instance = true },
                },
                Materials = { new MaterialSpec { Name = "Wood", Color = "#A07040", Param = "Body Material" } },
                Solids = { new SolidSpec { Id = "body", Kind = SolidKinds.Box, Material = "Wood", X = new() { -400, 400 }, Y = new() { -200, 200 }, Z = new() { 0, 700 } } },
                Types =
                {
                    new TypeSpec { Name = "600x400", Values = new Dictionary<string, JToken> { ["Width"] = 600 } },
                    new TypeSpec { Name = "900x400", Values = new Dictionary<string, JToken> { ["Width"] = 900 } },
                },
            };

            SpecValidator.ApplyModeParameterRules(spec);

            Assert.True(spec.Parameters.Single(p => p.Name == "Width").Instance);
            Assert.True(spec.Parameters.Single(p => p.Name == "Board Thickness").Instance);
            Assert.True(spec.Parameters.Single(p => p.Name == "Show Handle").Instance);
            Assert.False(spec.Parameters.Single(p => p.Name == "Body Material").Instance);
            Assert.Equal(600, (int)spec.Parameters.Single(p => p.Name == "Width").Value);
            var soleType = Assert.Single(spec.Types);
            Assert.Equal("Cabinet", soleType.Name);
        }

        [Fact]
        public void ParametricModeWithTypeTablePreservesTypesAndTypeColumns()
        {
            var spec = new FamilySpec
            {
                Name = "Bench",
                Category = "Furniture",
                Mode = SpecModes.Parametric,
                Parameters =
                {
                    new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 1200, Instance = true },
                    new ParamSpec { Name = "Seat Height", Kind = ParamKinds.Length, Value = 450, Instance = true },
                    new ParamSpec { Name = "Top Material", Kind = ParamKinds.Material, Value = "Oak", Instance = false },
                },
                Materials = { new MaterialSpec { Name = "Oak", Color = "#C09060", Param = "Top Material" } },
                Solids = { new SolidSpec { Id = "bench", Kind = SolidKinds.Box, Material = "Oak", X = new() { -600, 600 }, Y = new() { -200, 200 }, Z = new() { 0, 450 } } },
            };

            var table = TypeTable.Parse("Type\tWidth\nSmall\t1000\nLarge\t1600");
            table.Apply(spec);
            SpecValidator.ApplyModeParameterRules(spec, preserveTypes: spec.HasTypeTable);

            Assert.True(spec.HasTypeTable);
            Assert.Equal(2, spec.Types.Count);
            Assert.False(spec.Parameters.Single(p => p.Name == "Width").Instance);
            Assert.True(spec.Parameters.Single(p => p.Name == "Seat Height").Instance);
            Assert.False(spec.Parameters.Single(p => p.Name == "Top Material").Instance);
        }

        [Fact]
        public void ComplexModeForcesTypeInfoParametersAndClearsFlexConstraints()
        {
            var spec = new FamilySpec
            {
                Name = "Valve Sculpture",
                Category = "Generic Models",
                Mode = SpecModes.Complex,
                Parameters =
                {
                    new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 500, Instance = true },
                    new ParamSpec { Name = "Model Code", Kind = ParamKinds.Text, Value = "FF-100", Instance = true },
                    new ParamSpec { Name = "Body Material", Kind = ParamKinds.Material, Value = "Steel", Instance = true },
                },
                Materials = { new MaterialSpec { Name = "Steel", Color = "#80858A", Param = "Body Material" } },
                Planes = { new PlaneSpec { Name = "Left", Axis = "x", Offset = -250 } },
                Dimensions = { new DimSpec { From = "Left", To = BuiltInPlanes.CenterLR, Param = "Width" } },
                Solids = { new SolidSpec { Id = "body", Kind = SolidKinds.Box, Material = "Steel", X = new() { -250, 250 }, Y = new() { -100, 100 }, Z = new() { 0, 300 } } },
                Types = { new TypeSpec { Name = "A" }, new TypeSpec { Name = "B" } },
            };

            SpecValidator.ApplyModeParameterRules(spec);

            Assert.All(spec.Parameters, p => Assert.False(p.Instance));
            Assert.Empty(spec.Planes);
            Assert.Empty(spec.Dimensions);
            Assert.Empty(spec.Equalities);
            Assert.Single(spec.Types);
        }

        [Fact]
        public void DoorAndWindowKeepBuiltInTemplateParamsAsTypeAndAllowSillElevation()
        {
            var door = new FamilySpec
            {
                Name = "Flush Door",
                Category = "Doors",
                Mode = SpecModes.Parametric,
                Parameters =
                {
                    new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 900, Instance = true },
                    new ParamSpec { Name = "Height", Kind = ParamKinds.Length, Value = 2100, Instance = true },
                    new ParamSpec { Name = "Frame Width", Kind = ParamKinds.Length, Value = 75, Instance = true },
                    new ParamSpec { Name = "Jamb Depth", Kind = ParamKinds.Length, Value = 150, Instance = false },
                    new ParamSpec { Name = "Frame Material", Kind = ParamKinds.Material, Value = "Timber", Instance = true },
                },
                Materials = { new MaterialSpec { Name = "Timber", Color = "#8B5A2B", Param = "Frame Material" } },
                Solids = { new SolidSpec { Id = "leaf", Kind = SolidKinds.Box, Material = "Timber", X = new() { -420, 420 }, Y = new() { -22, 22 }, Z = new() { 0, 2070 } } },
            };

            SpecValidator.ApplyModeParameterRules(door);

            Assert.False(door.Parameters.Single(p => p.Name == "Width").Instance);
            Assert.False(door.Parameters.Single(p => p.Name == "Height").Instance);
            Assert.False(door.Parameters.Single(p => p.Name == "Frame Width").Instance);
            Assert.True(door.Parameters.Single(p => p.Name == "Jamb Depth").Instance);
            Assert.False(door.Parameters.Single(p => p.Name == "Frame Material").Instance);
            var doorChecks = SpecChecks.Run(door);
            Assert.DoesNotContain(doorChecks.Notes, n => n.Contains("Placement Side"));

            var window = new FamilySpec
            {
                Name = "Casement Window",
                Category = "Windows",
                Mode = SpecModes.Parametric,
                Parameters =
                {
                    new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 1200, Instance = true },
                    new ParamSpec { Name = "Height", Kind = ParamKinds.Length, Value = 1400, Instance = true },
                    new ParamSpec { Name = "Default Sill Height", Kind = ParamKinds.Length, Value = 900, Instance = true },
                    new ParamSpec { Name = "Mullion Width", Kind = ParamKinds.Length, Value = 50, Instance = false },
                },
                Solids = { new SolidSpec { Id = "frame", Kind = SolidKinds.Box, X = new() { -600, 600 }, Y = new() { -50, 50 }, Z = new() { 900, 2300 } } },
            };

            SpecValidator.ApplyModeParameterRules(window);

            Assert.False(window.Parameters.Single(p => p.Name == "Width").Instance);
            Assert.False(window.Parameters.Single(p => p.Name == "Default Sill Height").Instance);
            Assert.True(window.Parameters.Single(p => p.Name == "Mullion Width").Instance);
            var winChecks = SpecChecks.Run(window);
            Assert.DoesNotContain(winChecks.Notes, n => n.Contains("Ref. Level"));
        }

        [Fact]
        public void EditExistingKeepsExistingParameterFlagsAndTypes()
        {
            var spec = new FamilySpec
            {
                Name = "Existing Cabinet",
                Category = "Casework",
                Mode = SpecModes.Parametric,
                EditExisting = true,
                Parameters =
                {
                    new ParamSpec { Name = "Width", Kind = ParamKinds.Length, Value = 800, Instance = false },
                },
                Solids = { new SolidSpec { Id = "body", Kind = SolidKinds.Box, X = new() { -400, 400 }, Y = new() { -200, 200 }, Z = new() { 0, 700 } } },
                Types = { new TypeSpec { Name = "Type A" }, new TypeSpec { Name = "Type B" } },
            };

            SpecValidator.ApplyModeParameterRules(spec);

            Assert.False(spec.Parameters.Single(p => p.Name == "Width").Instance);
            Assert.Equal(2, spec.Types.Count);
        }
}
}
