using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Structure;
using FamilyForge.Core.Spec;

namespace FamilyForge.Revit.RevitOps
{
    /// <summary>Placement checks in an unsaved project. No Revit element escapes the project.</summary>
    internal static class ProjectFamilyCheck
    {
        private const int MaxTypes = 6;
        private const double LinearToleranceMm = 1;
        private static readonly double DirectionTolerance = Math.Cos(Math.PI / 180);

        public static void Run(Application application, FamilySpec spec, BuildReport report, CancellationToken cancellation)
        {
            Document project = null;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                if (report.Placement != "wall based" && report.Placement != "ceiling based")
                {
                    Add(report, null, "Placement", "unsupported", "The scratch-project check covers wall-hosted doors and windows and ceiling-hosted air terminals.");
                    return;
                }
                if (report.Placement == "wall based" && report.BuiltInCategory != "OST_Doors" && report.BuiltInCategory != "OST_Windows" ||
                    report.Placement == "ceiling based" && report.BuiltInCategory != "OST_DuctTerminal")
                {
                    Add(report, null, "Placement", "unsupported", "The inspected category and host combination is outside the scratch-project check.");
                    return;
                }
#if REVIT2018 || REVIT2019 || REVIT2020 || REVIT2021
                if (report.Placement == "ceiling based")
                {
                    Add(report, null, "Ceiling placement", "unsupported", "This Revit version cannot create the scratch ceiling through the supported API.");
                    return;
                }
#endif
                project = application.NewProjectDocument(UnitSystem.Metric);
                if (project == null) throw new InvalidOperationException("Revit could not create a scratch project.");
                Family family;
                using (var load = new Transaction(project, "Load family for placement checks"))
                {
                    QuietFailures.Attach(load);
                    if (load.Start() != TransactionStatus.Started ||
                        !project.LoadFamily(report.RfaPath, new OverwriteLoadOptions(), out family) || family == null ||
                        load.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit could not load the family into the scratch project.");
                }

                var symbols = family.GetFamilySymbolIds().Select(id => project.GetElement(id)).OfType<FamilySymbol>()
                    .ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
                var tested = spec.Types.Count <= MaxTypes ? spec.Types :
                    spec.Types.Take(MaxTypes - 1).Concat(new[] { spec.Types.Last() }).ToList();
                foreach (var type in tested)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!symbols.TryGetValue(type.Name, out var symbol))
                    {
                        Add(report, type.Name, "Load type", "failed", "The declared type was not found in the loaded family.");
                        continue;
                    }
                    using (var check = new Transaction(project, "Scratch placement " + type.Name))
                    {
                        QuietFailures.Attach(check);
                        try
                        {
                            if (check.Start() != TransactionStatus.Started)
                                throw new InvalidOperationException("Revit could not start a placement check.");
                            if (!symbol.IsActive) symbol.Activate();
                            var level = new FilteredElementCollector(project).OfClass(typeof(Level)).Cast<Level>()
                                .OrderBy(l => Math.Abs(l.ProjectElevation)).FirstOrDefault() ?? Level.Create(project, 0);
                            if (report.Placement == "wall based") CheckWall(project, symbol, level, type, report);
#if !(REVIT2018 || REVIT2019 || REVIT2020 || REVIT2021)
                            else CheckCeiling(project, spec, symbol, level, type, report);
#endif
                        }
                        catch (Autodesk.Revit.Exceptions.RegenerationFailedException) { throw; }
                        catch (Exception e) { Add(report, type.Name, "Placement check", "failed", e.Message); }
                        finally
                        {
                            if (check.HasStarted() && !check.HasEnded() && check.RollBack() != TransactionStatus.RolledBack)
                                throw new InvalidOperationException("Revit could not roll back the scratch placement.");
                        }
                    }
                }
                if (spec.Types.Count > MaxTypes)
                    Add(report, null, "Type coverage", "unsupported", $"Checked the first {MaxTypes - 1} types and the final type out of {spec.Types.Count} declared types.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Add(report, null, "Scratch project", "failed", e.Message); }
            finally
            {
                if (project != null && project.IsValidObject)
                {
                    try
                    {
                        if (!project.Close(false))
                            Add(report, null, "Scratch project cleanup", "failed", "Revit did not close the unsaved test project.");
                    }
                    catch (Exception e) { Add(report, null, "Scratch project cleanup", "failed", e.Message); }
                }
            }
        }

        private static void CheckWall(Document project, FamilySymbol symbol, Level level, TypeSpec type, BuildReport report)
        {
            var wallType = new FilteredElementCollector(project).OfClass(typeof(WallType)).Cast<WallType>()
                .FirstOrDefault(t => t.Kind == WallKind.Basic && t.Width > U.Mm(50));
            if (wallType == null)
            {
                Add(report, type.Name, "Wall placement", "unsupported", "The scratch project has no suitable basic wall type.");
                return;
            }
            var width = Size(symbol, BuiltInParameter.FAMILY_WIDTH_PARAM, BuiltInParameter.DOOR_WIDTH, BuiltInParameter.WINDOW_WIDTH);
            var height = Size(symbol, BuiltInParameter.FAMILY_HEIGHT_PARAM, BuiltInParameter.DOOR_HEIGHT, BuiltInParameter.WINDOW_HEIGHT);
            var half = Math.Max(3000, U.ToMm(width) / 2 + 1000);
            var wall = Wall.Create(project, Line.CreateBound(U.P(-half, 0, U.ToMm(level.ProjectElevation)),
                U.P(half, 0, U.ToMm(level.ProjectElevation))), wallType.Id, level.Id, Math.Max(U.Mm(4500), height + U.Mm(2200)), 0, false, false);
            project.Regenerate();
            var before = Volume(wall);
            var instance = project.Create.NewFamilyInstance(new XYZ(0, 0, level.ProjectElevation), symbol, wall, level, StructuralType.NonStructural);
            project.Regenerate();
            var hosted = instance.Host?.Id == wall.Id;
            Add(report, type.Name, "Wall placement", hosted ? "passed" : "failed", hosted ? "The instance references the scratch wall." : "The instance does not reference the intended wall.");
            var cut = before - Volume(wall);
            var mmPerFoot = U.ToMm(1);
            var area = cut / wall.Width * mmPerFoot * mmPerFoot;
            var cutPresent = before > 0 && area > 1;
            Add(report, type.Name, "Wall opening", cutPresent ? "passed" : "failed",
                cutPresent ? $"Wall solid volume decreased. Equivalent full-depth cut area: {area:0} mm²."
                    : "Revit did not expose a measurable wall volume reduction.");
            if (width > 0 && height > 0)
            {
                var expected = U.ToMm(width) * U.ToMm(height);
                bool matches = cutPresent && Math.Abs(area - expected) <= Math.Max(100, expected * 0.02);
                Add(report, type.Name, "Nominal opening area", matches ? "passed" : "failed",
                    $"Compared {area:0} mm² measured equivalent cut area with {expected:0} mm² from native Width × Height (2% area tolerance). Rough or nonrectangular openings need separate verification.");
            }
            else Add(report, type.Name, "Nominal opening area", "unsupported", "The family does not expose positive native Width and Height.");
            if (report.BuiltInCategory == "OST_Windows") CheckSill(project, instance, type.Name, report);
            CheckFlip(project, wall, instance, type.Name, report, cutPresent, before, cut);
            Add(report, type.Name, "Leaf or sash fit", "unsupported", "Frame clearance, hardware and swing require a separate Family Editor check.");
        }

        private static void CheckSill(Document project, FamilyInstance instance, string name, BuildReport report)
        {
            var sill = instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
            if (sill == null || sill.IsReadOnly || sill.StorageType != StorageType.Double)
            {
                Add(report, name, "Sill offset", "unsupported", "The placed instance has no writable sill height.");
                return;
            }
            var start = (instance.Location as LocationPoint)?.Point;
            var target = sill.AsDouble() + U.Mm(100);
            bool set = sill.Set(target);
            project.Regenerate();
            var end = (instance.Location as LocationPoint)?.Point;
            bool moved = set && start != null && end != null &&
                Math.Abs(U.ToMm(end.Z - start.Z) - 100) <= LinearToleranceMm &&
                Math.Abs(U.ToMm(sill.AsDouble() - target)) <= LinearToleranceMm;
            Add(report, name, "Sill offset", moved ? "passed" : "failed",
                moved ? "A 100 mm increase in sill height raised the instance by 100 mm." : "A 100 mm sill adjustment did not produce the expected instance movement.");
        }

        private static void CheckFlip(Document project, Wall wall, FamilyInstance instance, string name, BuildReport report,
            bool cutPresent, double before, double cut)
        {
            var flips = new[]
            {
                (name: "Hand flip", supported: instance.CanFlipHand, value: (Func<bool>)(() => instance.HandFlipped), flip: (Func<bool>)instance.flipHand),
                (name: "Facing flip", supported: instance.CanFlipFacing, value: (Func<bool>)(() => instance.FacingFlipped), flip: (Func<bool>)instance.flipFacing),
            };
            foreach (var flip in flips)
            {
                if (!flip.supported)
                {
                    Add(report, name, flip.name, "unsupported", "The family does not expose this native flip control.");
                    continue;
                }
                var wasFlipped = flip.value();
                var changed = flip.flip();
                project.Regenerate();
                var cutAfter = before - Volume(wall);
                var ok = changed && flip.value() != wasFlipped && instance.Host?.Id == wall.Id &&
                    (!cutPresent || Math.Abs(cut - cutAfter) <= Math.Max(1e-6, cut * 0.02));
                Add(report, name, flip.name, ok ? "passed" : "failed",
                    ok ? (cutPresent ? "The orientation flipped and the instance kept its wall host and measured cut volume." :
                        "The orientation flipped and the instance kept its wall host.")
                        : "The flip did not preserve the expected orientation, host or cut volume.");
            }
        }

#if !(REVIT2018 || REVIT2019 || REVIT2020 || REVIT2021)
        private static void CheckCeiling(Document project, FamilySpec spec, FamilySymbol symbol, Level level, TypeSpec type, BuildReport report)
        {
            var ceilingType = new FilteredElementCollector(project).OfClass(typeof(CeilingType)).Cast<CeilingType>().FirstOrDefault();
            if (ceilingType == null)
            {
                Add(report, type.Name, "Ceiling placement", "unsupported", "The scratch project has no ceiling type.");
                return;
            }
            var corners = new[] { U.P(-2000, -2000, 0), U.P(2000, -2000, 0), U.P(2000, 2000, 0), U.P(-2000, 2000, 0) };
            var loop = CurveLoop.Create(Enumerable.Range(0, 4)
                .Select(i => (Curve)Line.CreateBound(corners[i], corners[(i + 1) % 4])).ToList());
            var ceiling = Ceiling.Create(project, new List<CurveLoop> { loop }, ceilingType.Id, level.Id);
            var offset = ceiling.get_Parameter(BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM);
            if (offset != null && !offset.IsReadOnly) offset.Set(U.Mm(2700));
            project.Regenerate();
            var bounds = ceiling.get_BoundingBox(null);
            if (bounds == null) throw new InvalidOperationException("The scratch ceiling has no measurable surface.");
            var origin = new XYZ(0, 0, bounds.Min.Z);
            var instance = project.Create.NewFamilyInstance(origin, symbol, ceiling, level, StructuralType.NonStructural);
            project.Regenerate();
            bool hosted = instance.Host?.Id == ceiling.Id;
            Add(report, type.Name, "Ceiling placement", hosted ? "passed" : "failed",
                hosted ? "The air terminal references the scratch ceiling." : "The instance does not reference the intended ceiling.");

            var expected = FamilyForge.Core.Spec.Connectors.ResolveAll(spec, new SpecResolver(spec, type));
            var actual = instance.MEPModel?.ConnectorManager?.Connectors.Cast<Connector>()
                .Where(c => c.Domain == Domain.DomainHvac && c.ConnectorType == ConnectorType.End).ToList() ?? new List<Connector>();
            if (expected.Count != 1 || expected[0].Domain != "duct")
            {
                Add(report, type.Name, "Duct connection", "unsupported", "The scratch check supports a diffuser with one declared duct connector.");
                return;
            }
            if (actual.Count != 1)
            {
                Add(report, type.Name, "Duct connector", "failed", $"Expected one physical duct connector. Revit exposed {actual.Count}.");
                return;
            }
            var e = expected[0];
            var c = actual[0];
            CheckDuctConnector(project, type, report, instance, origin, e, c, level);
        }

        private static void CheckDuctConnector(Document project, TypeSpec type, BuildReport report, FamilyInstance instance,
            XYZ origin, ResolvedConnector expected, Connector actual, Level level)
        {
            var transform = instance.GetTransform();
            var insertion = (instance.Location as LocationPoint)?.Point ?? origin;
            var specifiedPosition = insertion + transform.OfVector(U.P(expected.At[0], expected.At[1], expected.At[2]));
            var specifiedDirection = transform.OfVector(new XYZ(expected.Dir[0], expected.Dir[1], expected.Dir[2])).Normalize();
            var direction = actual.CoordinateSystem.BasisZ.Normalize();
            var error = U.ToMm(actual.Origin.DistanceTo(specifiedPosition));
            bool size = expected.Shape == "rect"
                ? actual.Shape == ConnectorProfileType.Rectangular && Math.Abs(U.ToMm(actual.Width) - expected.Width) <= LinearToleranceMm &&
                  Math.Abs(U.ToMm(actual.Height) - expected.Height) <= LinearToleranceMm
                : actual.Shape == ConnectorProfileType.Round && Math.Abs(U.ToMm(actual.Radius * 2) - expected.Diameter) <= LinearToleranceMm;
            bool system = string.IsNullOrWhiteSpace(expected.System) ||
                string.Equals(actual.DuctSystemType.ToString(), expected.System, StringComparison.OrdinalIgnoreCase);
            bool ok = size && system && error <= LinearToleranceMm && direction.DotProduct(specifiedDirection) >= DirectionTolerance;
            Add(report, type.Name, "Duct connector", ok ? "passed" : "failed",
                $"Origin error {error:0.##} mm. Size {(size ? "matches" : "differs")}. Direction {(direction.DotProduct(specifiedDirection) >= DirectionTolerance ? "matches" : "differs")}. Revit system {actual.DuctSystemType}.");
            var ductType = new FilteredElementCollector(project).OfClass(typeof(DuctType)).Cast<DuctType>()
                .FirstOrDefault(t => t.Shape == actual.Shape);
            if (ductType == null || !ok)
            {
                Add(report, type.Name, "Duct connection", "unsupported", "A verified connector and an available duct type are required.");
                return;
            }
            var duct = Duct.Create(project, ductType.Id, level.Id, actual, actual.Origin + direction * U.Mm(600));
            project.Regenerate();
            bool connected = duct.ConnectorManager.Connectors.Cast<Connector>().Any(c => actual.IsConnectedTo(c));
            Add(report, type.Name, "Duct connection", connected ? "passed" : "failed",
                connected ? "Revit connected a 600 mm duct directly to the diffuser." : "Revit did not report a direct physical connection to the test duct.");
        }
#endif

        private static double Size(FamilySymbol symbol, params BuiltInParameter[] ids)
        {
            foreach (var id in ids)
            {
                var value = symbol.get_Parameter(id);
                if (value?.StorageType == StorageType.Double && value.AsDouble() > 0) return value.AsDouble();
            }
            return 0;
        }

        private static double Volume(Element host)
        {
            using (var options = new Options { DetailLevel = ViewDetailLevel.Fine })
            {
                var geometry = host.get_Geometry(options);
                return geometry?.OfType<Solid>().Where(s => s.Faces.Size > 0).Sum(s => s.Volume) ?? 0;
            }
        }

        private static void Add(BuildReport report, string type, string part, string status, string message) =>
            report.ProjectChecks.Add(new Newtonsoft.Json.Linq.JObject
            {
                ["type"] = type, ["part"] = part, ["status"] = status, ["message"] = message
            });
    }
}
