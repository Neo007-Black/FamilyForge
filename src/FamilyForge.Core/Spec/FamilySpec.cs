using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FamilyForge.Core.Spec
{
    /// <summary>
    /// The editable specification that sits between the AI and Revit.
    /// The AI writes this JSON; the validator checks it; the Revit builder turns it into an .rfa.
    /// All lengths are millimetres. Origin = centre of the footprint, Z = 0 at the bottom (Ref. Level).
    /// X = left/right (width), Y = front/back (depth, front is -Y), Z = up (height).
    /// </summary>
    public class FamilySpec
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("category")] public string Category { get; set; } = "Generic Models";
        /// <summary>Optional stable Revit BuiltInCategory name, such as OST_DuctTerminal. Omit to resolve the legacy category name.</summary>
        [JsonProperty("builtInCategory", NullValueHandling = NullValueHandling.Ignore)] public string BuiltInCategory { get; set; }
        /// <summary>"parametric" (reference planes + labelled dimensions) or "complex" (fixed free-form solids).</summary>
        [JsonProperty("mode")] public string Mode { get; set; } = SpecModes.Parametric;
        /// <summary>Require measured native flex for supported forms. Omitted or false keeps regular build behavior.</summary>
        /// <summary>Modifications and additions to a family that is open in Revit ("Edit existing .rfa"): its parameters and planes are reused, existing elements/parameters/types can be updated or deleted, and new elements added.</summary>
        [JsonProperty("editExisting", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool EditExisting { get; set; }
        /// <summary>Edit existing .rfa: Revit element IDs (solids, voids, connectors, symbolic lines, regions, nested instances, dimensions, planes) to delete before applying updates/replacements.</summary>
        [JsonProperty("deleteElements", NullValueHandling = NullValueHandling.Ignore)] public List<long> DeleteElements { get; set; }
        /// <summary>Edit existing .rfa: names of existing family parameters to remove.</summary>
        [JsonProperty("deleteParameters", NullValueHandling = NullValueHandling.Ignore)] public List<string> DeleteParameters { get; set; }
        /// <summary>Edit existing .rfa: names of existing family types to delete.</summary>
        [JsonProperty("deleteTypes", NullValueHandling = NullValueHandling.Ignore)] public List<string> DeleteTypes { get; set; }
        /// <summary>Optional family hosting/orientation flags (when set, applied to OwnerFamily built-in parameters).</summary>
        [JsonProperty("workPlaneBased", NullValueHandling = NullValueHandling.Ignore)] public bool? WorkPlaneBased { get; set; }
        [JsonProperty("alwaysVertical", NullValueHandling = NullValueHandling.Ignore)] public bool? AlwaysVertical { get; set; }
        [JsonProperty("shared", NullValueHandling = NullValueHandling.Ignore)] public bool? Shared { get; set; }
        [JsonProperty("description")] public string Description { get; set; } = "";
        /// <summary>Optional required Revit placement, independent of category and the selected template file.</summary>
        [JsonProperty("templateKind", NullValueHandling = NullValueHandling.Ignore)] public string TemplateKind { get; set; }
        [JsonProperty("parameters")] public List<ParamSpec> Parameters { get; set; } = new List<ParamSpec>();
        [JsonProperty("materials")] public List<MaterialSpec> Materials { get; set; } = new List<MaterialSpec>();
        [JsonProperty("planes")] public List<PlaneSpec> Planes { get; set; } = new List<PlaneSpec>();
        [JsonProperty("dimensions")] public List<DimSpec> Dimensions { get; set; } = new List<DimSpec>();
        [JsonProperty("equalities")] public List<List<string>> Equalities { get; set; } = new List<List<string>>();
        [JsonProperty("solids")] public List<SolidSpec> Solids { get; set; } = new List<SolidSpec>();
        [JsonProperty("types")] public List<TypeSpec> Types { get; set; } = new List<TypeSpec>();

        /// <summary>Nested families: a small component (handle, hinge, knob, caster) built once and placed one or more times.</summary>
        [JsonProperty("nested", NullValueHandling = NullValueHandling.Ignore)] public List<NestedSpec> Nested { get; set; }
        /// <summary>Size tables for fittings and accessories: the connector size (e.g. Nominal Diameter) picks a row that drives several parameters (Revit lookup table + size_lookup).</summary>
        [JsonProperty("lookups", NullValueHandling = NullValueHandling.Ignore)] public List<LookupSpec> Lookups { get; set; }
        /// <summary>Internal: "detail" for the nested detail component that carries a plan symbol. FamilyForge makes 3D families only.</summary>
        [JsonProperty("familyKind", NullValueHandling = NullValueHandling.Ignore)] public string FamilyKind { get; set; }
        /// <summary>Revit Part Type for fittings and accessories: Elbow, Tee, Cross, Transition, Cap, Union, Wye, ValveNormal, Damper…</summary>
        [JsonProperty("partType", NullValueHandling = NullValueHandling.Ignore)] public string PartType { get; set; }
        /// <summary>MEP connectors: duct, pipe, electrical, cable tray and conduit.</summary>
        [JsonProperty("connectors", NullValueHandling = NullValueHandling.Ignore)] public List<ConnectorSpec> Connectors { get; set; }
        /// <summary>2D symbols drawn in plan views: swing arcs, centre marks, outlines.</summary>
        [JsonProperty("symbols", NullValueHandling = NullValueHandling.Ignore)] public List<SymbolSpec> Symbols { get; set; }
        /// <summary>The family's 2D plan symbol (drawn with "symbols"): whether plan views show it alone or with the 3D, and how it is made.</summary>
        [JsonProperty("planSymbol", NullValueHandling = NullValueHandling.Ignore)] public PlanSymbolSpec PlanSymbol { get; set; }

        // ---- fidelity (read by the UI and checks; the Revit builder ignores these)
        /// <summary>True when types came from a user-supplied Types from Excel table.</summary>
        [JsonProperty("hasTypeTable", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool HasTypeTable { get; set; }
        /// <summary>Parameter control chosen on the Describe screen, retained for later repairs.</summary>
        [JsonProperty("parameterControl", NullValueHandling = NullValueHandling.Ignore)] public string ParameterControl { get; set; }
        /// <summary>Names of the independent parent size parameters selected for parametric control.</summary>
        [JsonProperty("mainParameters", NullValueHandling = NullValueHandling.Ignore)] public List<string> MainParameters { get; set; }
        /// <summary>Critical questions the AI could not answer from the references (at most 3). The spec is still its best guess.</summary>
        [JsonProperty("questions", NullValueHandling = NullValueHandling.Ignore)] public List<QuestionSpec> Questions { get; set; }
        /// <summary>Dimensions written on the user's drawings or description, compared with the family by the size check.</summary>
        [JsonProperty("drawingDims", NullValueHandling = NullValueHandling.Ignore)] public List<DrawingDim> DrawingDims { get; set; }
        /// <summary>When images are attached: the parts the AI read from them before designing (the builder ignores it).</summary>
        [JsonProperty("imageParts", NullValueHandling = NullValueHandling.Ignore)] public List<ImagePart> ImageParts { get; set; }
        /// <summary>What each reference image shows, so the AI check can render the family from the same view and compare side by side.</summary>
        [JsonProperty("referenceViews", NullValueHandling = NullValueHandling.Ignore)] public List<ReferenceView> ReferenceViews { get; set; }

        public FamilySpec Clone() => JsonConvert.DeserializeObject<FamilySpec>(ToJson(indented: false));
        public string ToJson(bool indented = true) =>
            JsonConvert.SerializeObject(this, indented ? Formatting.Indented : Formatting.None,
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
    }

    public class NestedSpec
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        /// <summary>Physical component role, e.g. nut, handwheel or stemPacking.</summary>
        [JsonProperty("componentRole", NullValueHandling = NullValueHandling.Ignore)] public string ComponentRole { get; set; }
        /// <summary>The component's own spec (complex or parametric; no further nesting). Its origin is its insertion point.</summary>
        [JsonProperty("spec")] public FamilySpec Spec { get; set; }
        /// <summary>
        /// Drives the component's parameters from this family: { "Handle Length": "Door Height / 3", "Handle Material": "Hardware Material" }.
        /// Numbers and expressions for length/number parameters; a material parameter of this family for material parameters.
        /// </summary>
        [JsonProperty("values", NullValueHandling = NullValueHandling.Ignore)] public Dictionary<string, JToken> Values { get; set; }
        [JsonProperty("placements")] public List<PlacementSpec> Placements { get; set; } = new List<PlacementSpec>();
        /// <summary>Built too, and placed instead when this component can't be placed (a line-based array whose face route fails).</summary>
        [JsonProperty("fallback", NullValueHandling = NullValueHandling.Ignore)] public NestedSpec Fallback { get; set; }
    }

    public class PlacementSpec
    {
        /// <summary>[x, y, z] insertion point; each a number, plane name or expression.</summary>
        [JsonProperty("at")] public List<JToken> At { get; set; } = new List<JToken>();
        /// <summary>Degrees about the vertical axis.</summary>
        [JsonProperty("rotation", NullValueHandling = NullValueHandling.Ignore)] public JToken Rotation { get; set; }
        /// <summary>Copies of this placement: { count, step: [dx, dy, dz] }. A count from a parameter becomes a labelled Revit array.</summary>
        [JsonProperty("repeat", NullValueHandling = NullValueHandling.Ignore)] public RepeatSpec Repeat { get; set; }
        /// <summary>Line-based components: the host axis the line runs along from "at" (x, y or z), its length, and the axis of the host plane's normal it is placed on.</summary>
        [JsonProperty("along", NullValueHandling = NullValueHandling.Ignore)] public string Along { get; set; }
        [JsonProperty("length", NullValueHandling = NullValueHandling.Ignore)] public JToken Length { get; set; }
        [JsonProperty("normal", NullValueHandling = NullValueHandling.Ignore)] public string Normal { get; set; }
        /// <summary>Host planes locked to: a line-based component's line start and end; a point-placed one locks its Left/Front/Bottom plane to "from".</summary>
        [JsonProperty("from", NullValueHandling = NullValueHandling.Ignore)] public string From { get; set; }
        [JsonProperty("to", NullValueHandling = NullValueHandling.Ignore)] public string To { get; set; }
        /// <summary>Line-based components: host direction ("+z", "-x", …) the component's +Y must face; the line is reversed if not.</summary>
        [JsonProperty("facing", NullValueHandling = NullValueHandling.Ignore)] public string Facing { get; set; }
        /// <summary>Line-based components: the solid whose face hosts the line, and which face ("-y", "+z", …). Revit's API can't host one on a reference plane.</summary>
        [JsonProperty("onFace", NullValueHandling = NullValueHandling.Ignore)] public string OnFace { get; set; }
        [JsonProperty("faceSide", NullValueHandling = NullValueHandling.Ignore)] public string FaceSide { get; set; }
    }

    public class ReferenceView
    {
        /// <summary>1-based number of the reference image, in the order attached.</summary>
        [JsonProperty("image")] public int Image { get; set; }
        /// <summary>"front" | "back" | "left" | "right" | "top" | "3d".</summary>
        [JsonProperty("view")] public string View { get; set; } = "3d";
        /// <summary>For "3d": camera direction, degrees. Azimuth 0 = looking from the front, 90 = from the right; elevation above the horizon.</summary>
        [JsonProperty("azimuth", NullValueHandling = NullValueHandling.Ignore)] public double? Azimuth { get; set; }
        [JsonProperty("elevation", NullValueHandling = NullValueHandling.Ignore)] public double? Elevation { get; set; }
    }

    public class QuestionSpec
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("question")] public string Question { get; set; } = "";
        [JsonProperty("options")] public List<string> Options { get; set; } = new List<string>();
        /// <summary>Which option the current spec assumes (single-select).</summary>
        [JsonProperty("assumed", NullValueHandling = NullValueHandling.Ignore)] public string Assumed { get; set; }
        /// <summary>True when the user can select multiple options (e.g. choosing main adjustable parameters).</summary>
        [JsonProperty("multi", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool Multi { get; set; }
        /// <summary>When multi is true: the default pre-selected options.</summary>
        [JsonProperty("assumedList", NullValueHandling = NullValueHandling.Ignore)] public List<string> AssumedList { get; set; }
    }

    /// <summary>One part read from the reference images: what it is, where it is seen, its size and how sure the reading is.</summary>
    public class ImagePart
    {
        [JsonProperty("part")] public string Part { get; set; }
        [JsonProperty("seenIn")] public string SeenIn { get; set; }
        [JsonProperty("size")] public string Size { get; set; }
        /// <summary>"read" (a written dimension), "scaled" (measured from the image) or "estimated" (hidden or unclear).</summary>
        [JsonProperty("source")] public string Source { get; set; }
        /// <summary>The solid or nested ids that model it.</summary>
        [JsonProperty("ids", NullValueHandling = NullValueHandling.Ignore)] public List<string> Ids { get; set; }
    }

    public class DrawingDim
    {
        [JsonProperty("label")] public string Label { get; set; } = "";
        [JsonProperty("value")] public double Value { get; set; }
        /// <summary>"width" | "depth" | "height" (overall), or "&lt;solid id&gt;.x|y|z|diameter|top|bottom|count".</summary>
        [JsonProperty("measure")] public string Measure { get; set; } = "";
    }

    public static class SpecModes
    {
        public const string Parametric = "parametric";
        public const string Complex = "complex";
    }

    public static class ParamKinds
    {
        public const string Length = "length";
        public const string Angle = "angle";
        public const string Number = "number";
        public const string Integer = "integer";
        public const string YesNo = "yesno";
        public const string Text = "text";
        public const string Material = "material";
        public static readonly string[] All = { Length, Angle, Number, Integer, YesNo, Text, Material };
    }

    public class ParamSpec
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("kind")] public string Kind { get; set; } = ParamKinds.Length;
        /// <summary>Default value. Number for length/angle/number/integer, bool for yesno, string for text, material name for material.</summary>
        [JsonProperty("value")] public JToken Value { get; set; }
        [JsonProperty("instance")] public bool Instance { get; set; }
        /// <summary>Optional Revit formula, e.g. "Width - 2 * Panel Thickness".</summary>
        [JsonProperty("formula", NullValueHandling = NullValueHandling.Ignore)] public string Formula { get; set; }
        /// <summary>Edit existing .rfa: true to clear an existing Revit formula on this parameter so plain values can be set.</summary>
        [JsonProperty("clearFormula", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool ClearFormula { get; set; }
        /// <summary>Set when the AI explicitly specifies this parameter during Edit existing .rfa (allows updating instance/type or formula).</summary>
        [JsonProperty("updateExisting", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool UpdateExisting { get; set; }
        /// <summary>Safe range (length mm, angle degrees, number): sliders stop here and types outside it are refused.</summary>
        [JsonProperty("min", NullValueHandling = NullValueHandling.Ignore)] public double? Min { get; set; }
        [JsonProperty("max", NullValueHandling = NullValueHandling.Ignore)] public double? Max { get; set; }
    }

    public class MaterialSpec
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("color")] public string Color { get; set; } = "#9E9E9E";
        [JsonProperty("transparency")] public int Transparency { get; set; }
        /// <summary>Family material parameter that drives this material (created automatically if missing).</summary>
        [JsonProperty("param", NullValueHandling = NullValueHandling.Ignore)] public string Param { get; set; }
    }

    public class PlaneSpec
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        /// <summary>Axis the plane is perpendicular to: x, y or z.</summary>
        [JsonProperty("axis")] public string Axis { get; set; } = "x";
        /// <summary>Offset from origin in mm: a number or an expression of length parameters, e.g. "-Width/2".</summary>
        [JsonProperty("offset")] public JToken Offset { get; set; }
    }

    public class DimSpec
    {
        [JsonProperty("from")] public string From { get; set; } = "";
        [JsonProperty("to")] public string To { get; set; } = "";
        [JsonProperty("param")] public string Param { get; set; } = "";
    }

    public static class SolidKinds
    {
        public const string Box = "box";
        public const string Cylinder = "cylinder";
        public const string Extrude = "extrude";
        public const string Revolve = "revolve";
        public const string Loft = "loft";
        public const string Sweep = "sweep";
        public const string Polygon = "polygon";
        public const string SweptBlend = "sweptBlend";
        public static readonly string[] All = { Box, Cylinder, Polygon, Extrude, Revolve, Loft, Sweep, SweptBlend };
        /// <summary>Kinds built as native Revit extrusions in Parametric mode (their faces can lock to reference planes).</summary>
        /// <summary>Kinds whose faces can lock to reference planes (native extrusions). Every kind is built as a native Revit form when possible.</summary>
        public static readonly string[] Native = { Box, Cylinder, Polygon, Extrude };
    }

    public class SolidSpec
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        /// <summary>Physical part role used to check required nested hardware.</summary>
        [JsonProperty("componentRole", NullValueHandling = NullValueHandling.Ignore)] public string ComponentRole { get; set; }
        [JsonProperty("kind")] public string Kind { get; set; } = SolidKinds.Box;
        [JsonProperty("material", NullValueHandling = NullValueHandling.Ignore)] public string Material { get; set; }
        [JsonProperty("void")] public bool IsVoid { get; set; }
        /// <summary>Allow a supported detail to keep deliberately fixed geometry in a strict build.</summary>
        [JsonProperty("intentionalFixed", DefaultValueHandling = DefaultValueHandling.Ignore)] public bool IntentionalFixed { get; set; }
        /// <summary>Optional group label for checks and plan graphics, e.g. "Doors".</summary>
        [JsonProperty("group", NullValueHandling = NullValueHandling.Ignore)] public string Group { get; set; }
        /// <summary>Revit subcategory of the family's category (Hardware, Glass, Frame…) for Visibility/Graphics and object styles.</summary>
        [JsonProperty("subcategory", NullValueHandling = NullValueHandling.Ignore)] public string Subcategory { get; set; }

        // box: each range is [min, max]; each bound is a plane name, a number or an expression.
        [JsonProperty("x", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> X { get; set; }
        [JsonProperty("y", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Y { get; set; }
        [JsonProperty("z", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Z { get; set; }
        /// <summary>box: radius of the four vertical edges (rounded corners in plan).</summary>
        [JsonProperty("fillet", NullValueHandling = NullValueHandling.Ignore)] public JToken Fillet { get; set; }

        // cylinder: axis + centre (in the two other axes, ordered x,y / x,z / y,z) + radius + range along axis.
        [JsonProperty("axis", NullValueHandling = NullValueHandling.Ignore)] public string Axis { get; set; }
        [JsonProperty("center", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Center { get; set; }
        [JsonProperty("radius", NullValueHandling = NullValueHandling.Ignore)] public JToken Radius { get; set; }
        [JsonProperty("range", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Range { get; set; }
        /// <summary>cylinder / polygon / round sweep: hollow centre (rings, tubes, pipes, washers).</summary>
        [JsonProperty("innerRadius", NullValueHandling = NullValueHandling.Ignore)] public JToken InnerRadius { get; set; }

        // polygon: regular N-gon prism (hex nuts, octagonal posts). Uses axis, center, range, innerRadius.
        [JsonProperty("sides", NullValueHandling = NullValueHandling.Ignore)] public JToken Sides { get; set; }
        /// <summary>Distance between opposite flats (spanner size). Alternative: radius = corner radius.</summary>
        [JsonProperty("acrossFlats", NullValueHandling = NullValueHandling.Ignore)] public JToken AcrossFlats { get; set; }
        /// <summary>Degrees about the axis. 0 = a flat facing the first other axis.</summary>
        [JsonProperty("rotation", NullValueHandling = NullValueHandling.Ignore)] public JToken Rotation { get; set; }

        // extrude: sketch plane (xy, xz, yz), closed polygon profile in that plane's (u,v[,corner radius]), range along its normal.
        [JsonProperty("plane", NullValueHandling = NullValueHandling.Ignore)] public string Plane { get; set; }
        [JsonProperty("profile", NullValueHandling = NullValueHandling.Ignore)] public List<List<JToken>> Profile { get; set; }
        /// <summary>extrude: inner loops cut through the profile (each a polygon of [u, v, r?]).</summary>
        [JsonProperty("holes", NullValueHandling = NullValueHandling.Ignore)] public List<List<List<JToken>>> Holes { get; set; }
        /// <summary>Extrude only: makes "profile" an open centreline of a bent sheet this thick (bends rounded by "bend").</summary>
        [JsonProperty("thickness", NullValueHandling = NullValueHandling.Ignore)] public JToken Thickness { get; set; }

        // revolve: profile of [r, h] pairs (radius, position along the axis) around an axis (default z) through center.
        /// <summary>revolve: [start, end] in degrees for a partial revolution (default full 360).</summary>
        [JsonProperty("angle", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Angle { get; set; }

        // loft (Revit blend): bottom/top sections, or a list of 2+ sections at rising z for multi-stage shapes.
        [JsonProperty("bottom", NullValueHandling = NullValueHandling.Ignore)] public LoftSection Bottom { get; set; }
        [JsonProperty("top", NullValueHandling = NullValueHandling.Ignore)] public LoftSection Top { get; set; }
        [JsonProperty("sections", NullValueHandling = NullValueHandling.Ignore)] public List<LoftSection> Sections { get; set; }

        // sweptBlend: one section at each end of a 2-point (straight) or 3-point (arc through the middle point) path.
        // Sections are centred on the path (center ignored); a profile is [u, v, r?] relative to the path point.
        [JsonProperty("start", NullValueHandling = NullValueHandling.Ignore)] public LoftSection Start { get; set; }
        [JsonProperty("end", NullValueHandling = NullValueHandling.Ignore)] public LoftSection End { get; set; }

        /// <summary>Copies of this solid: louvres, slats, bolts, shelves.</summary>
        [JsonProperty("repeat", NullValueHandling = NullValueHandling.Ignore)] public RepeatSpec Repeat { get; set; }

        // sweep: a circle (radius) or rectangle (size [w, h]) swept along an open 3D path with rounded bends.
        [JsonProperty("path", NullValueHandling = NullValueHandling.Ignore)] public List<List<JToken>> Path { get; set; }
        [JsonProperty("size", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Size { get; set; }
        /// <summary>Bend radius at path corners (default: twice the profile size).</summary>
        [JsonProperty("bend", NullValueHandling = NullValueHandling.Ignore)] public JToken Bend { get; set; }

        // Visibility (Revit's Visibility Settings and Visible parameter). Omitted = shown everywhere.
        /// <summary>Detail levels it shows at: any of "coarse", "medium", "fine".</summary>
        [JsonProperty("detail", NullValueHandling = NullValueHandling.Ignore)] public List<string> Detail { get; set; }
        /// <summary>Views it shows in: any of "plan" (plan/RCP and top/bottom), "front" (front/back), "side" (left/right).</summary>
        [JsonProperty("views", NullValueHandling = NullValueHandling.Ignore)] public List<string> Views { get; set; }
        /// <summary>A yes/no parameter that switches the part on and off.</summary>
        [JsonProperty("visible", NullValueHandling = NullValueHandling.Ignore)] public string Visible { get; set; }

        /// <summary>Turns the solid about an axis through a pivot by an angle (degrees, may be a parameter): blades, flaps, tilted panels.</summary>
        [JsonProperty("rotate", NullValueHandling = NullValueHandling.Ignore)] public RotateSpec Rotate { get; set; }
    }

    public class RotateSpec
    {
        /// <summary>x | y | z</summary>
        [JsonProperty("axis")] public string Axis { get; set; } = "z";
        /// <summary>[x, y, z] point on the axis (default the origin).</summary>
        [JsonProperty("about", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> About { get; set; }
        /// <summary>Degrees, counter-clockwise looking down the axis; a number, angle parameter or expression.</summary>
        [JsonProperty("angle")] public JToken Angle { get; set; }
    }

    public class LookupSpec
    {
        /// <summary>Table name (letters, digits, spaces); also the CSV file name in Revit.</summary>
        [JsonProperty("name")] public string Name { get; set; } = "";
        /// <summary>The text parameter whose value picks the row, e.g. "Model".</summary>
        [JsonProperty("key")] public string Key { get; set; } = "";
        /// <summary>The parameters the table drives (length, number, angle or integer), in row order.</summary>
        [JsonProperty("columns")] public List<string> Columns { get; set; } = new List<string>();
        /// <summary>Key value → values in column order: { "FCU-300": [1000, 450, 250] }.</summary>
        [JsonProperty("rows")] public Dictionary<string, List<double>> Rows { get; set; } = new Dictionary<string, List<double>>();
    }

    public class ConnectorSpec
    {
        [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)] public string Id { get; set; }
        /// <summary>duct | pipe | electrical | cabletray | conduit</summary>
        [JsonProperty("domain")] public string Domain { get; set; } = "duct";
        /// <summary>Revit system classification, e.g. SupplyAir, ReturnAir, ExhaustAir, SupplyHydronic, ReturnHydronic, DomesticColdWater, Sanitary, PowerCircuit, Fitting.</summary>
        [JsonProperty("system", NullValueHandling = NullValueHandling.Ignore)] public string System { get; set; }
        /// <summary>round | rect (pipes and conduits are round).</summary>
        [JsonProperty("shape", NullValueHandling = NullValueHandling.Ignore)] public string Shape { get; set; }
        /// <summary>[x, y, z] centre of the connector face.</summary>
        [JsonProperty("at")] public List<JToken> At { get; set; }
        /// <summary>The way the connector faces: +x, -x, +y, -y, +z, -z, or [dx, dy, dz] expressions (an elbow end that turns with Angle).</summary>
        /// <remarks>No default value here: Json.NET would try to reuse a default JValue and refuse an array. Normalize fills in "-z".</remarks>
        [JsonProperty("direction")] public JToken Direction { get; set; }
        [JsonProperty("diameter", NullValueHandling = NullValueHandling.Ignore)] public JToken Diameter { get; set; }
        [JsonProperty("width", NullValueHandling = NullValueHandling.Ignore)] public JToken Width { get; set; }
        [JsonProperty("height", NullValueHandling = NullValueHandling.Ignore)] public JToken Height { get; set; }
        /// <summary>in | out | bidirectional</summary>
        [JsonProperty("flow", NullValueHandling = NullValueHandling.Ignore)] public string Flow { get; set; }
        /// <summary>Fittings: the connector's Angle, usually the family's "Angle" parameter (elbows).</summary>
        [JsonProperty("angle", NullValueHandling = NullValueHandling.Ignore)] public JToken Angle { get; set; }
        /// <summary>Optional label for the preview and Checks, e.g. "Supply air".</summary>
        [JsonProperty("label", NullValueHandling = NullValueHandling.Ignore)] public string Label { get; set; }
    }

    /// <summary>How a 3D family carries its 2D plan symbol.</summary>
    public class PlanSymbolSpec
    {
        /// <summary>only (plan views hide the 3D and show the symbol) | with3d (both).</summary>
        [JsonProperty("show")] public string Show { get; set; } = PlanSymbols.Only;
        /// <summary>lines (symbolic lines in this family) | detail (a nested detail item) | annotation (a nested generic annotation, printed size).</summary>
        [JsonProperty("as")] public string As { get; set; } = PlanSymbols.Lines;
    }

    /// <summary>A 2D plan symbol: symbolic lines drawn in plan views (or a masking region).</summary>
    public class SymbolSpec
    {
        [JsonProperty("id", NullValueHandling = NullValueHandling.Ignore)] public string Id { get; set; }
        /// <summary>line | polyline | rect | circle | arc | mask | filled (filled region) | text</summary>
        [JsonProperty("kind")] public string Kind { get; set; } = "line";
        /// <summary>line, polyline, mask: [x, y] points.</summary>
        [JsonProperty("points", NullValueHandling = NullValueHandling.Ignore)] public List<List<JToken>> Points { get; set; }
        /// <summary>polyline: join the last point back to the first.</summary>
        [JsonProperty("closed", NullValueHandling = NullValueHandling.Ignore)] public bool? Closed { get; set; }
        /// <summary>rect, circle, arc: [x, y].</summary>
        [JsonProperty("center", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Center { get; set; }
        /// <summary>rect: [width, depth].</summary>
        [JsonProperty("size", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Size { get; set; }
        [JsonProperty("radius", NullValueHandling = NullValueHandling.Ignore)] public JToken Radius { get; set; }
        /// <summary>arc: [start, end] degrees, 0 = +x, counter-clockwise.</summary>
        [JsonProperty("angle", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Angle { get; set; }
        [JsonProperty("detail", NullValueHandling = NullValueHandling.Ignore)] public List<string> Detail { get; set; }
        [JsonProperty("visible", NullValueHandling = NullValueHandling.Ignore)] public string Visible { get; set; }
        /// <summary>text: the words, drawn at ""center"".</summary>
        [JsonProperty("text", NullValueHandling = NullValueHandling.Ignore)] public string Text { get; set; }
        /// <summary>text: height of the letters on paper, mm (default 2.5).</summary>
        [JsonProperty("height", NullValueHandling = NullValueHandling.Ignore)] public double? Height { get; set; }
    }

    public class RepeatSpec
    {
        [JsonProperty("count")] public JToken Count { get; set; }
        /// <summary>Linear array: [dx, dy, dz] in mm between copies.</summary>
        [JsonProperty("step", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Step { get; set; }
        /// <summary>Circular (radial) array axis: "x", "y" or "z".</summary>
        [JsonProperty("axis", NullValueHandling = NullValueHandling.Ignore)] public string Axis { get; set; }
        /// <summary>Circular array centre [x, y, z] in mm (default [0, 0, 0]).</summary>
        [JsonProperty("center", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Center { get; set; }
        /// <summary>Circular array sweep angle in degrees (default 360).</summary>
        [JsonProperty("angle", NullValueHandling = NullValueHandling.Ignore)] public JToken Angle { get; set; }

        [JsonIgnore] public bool IsCircular => !string.IsNullOrWhiteSpace(Axis);
    }

    /// <summary>A rectangle (size), circle (radius) or polygon (profile, absolute [x, y, r?]) — at height z for lofts.</summary>
    public class LoftSection
    {
        [JsonProperty("z", NullValueHandling = NullValueHandling.Ignore)] public JToken Z { get; set; }
        [JsonProperty("center", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Center { get; set; }
        [JsonProperty("profile", NullValueHandling = NullValueHandling.Ignore)] public List<List<JToken>> Profile { get; set; }
        [JsonProperty("size", NullValueHandling = NullValueHandling.Ignore)] public List<JToken> Size { get; set; }
        /// <summary>Round section instead of a rectangle.</summary>
        [JsonProperty("radius", NullValueHandling = NullValueHandling.Ignore)] public JToken Radius { get; set; }
    }

    public class TypeSpec
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("values")] public Dictionary<string, JToken> Values { get; set; } = new Dictionary<string, JToken>();
    }

    public static class BuiltInPlanes
    {
        public const string CenterLR = "Center (Left/Right)"; // x = 0
        public const string CenterFB = "Center (Front/Back)"; // y = 0
        public const string PlacementSide = "Placement Side"; // y = 0 (mapped to wall Placement Side)
        public const string RefLevel = "Ref. Level";          // z = 0

        public static bool TryGet(string name, out string axis)
        {
            switch (name)
            {
                case CenterLR: axis = "x"; return true;
                case CenterFB: axis = "y"; return true;
                case PlacementSide: axis = "y"; return true;
                case RefLevel: axis = "z"; return true;
                default: axis = null; return false;
            }
        }
    }
}
