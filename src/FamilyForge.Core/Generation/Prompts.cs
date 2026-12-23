using System.Collections.Generic;
using System.Linq;
using System.Text;
using FamilyForge.Core.Spec;

namespace FamilyForge.Core.Generation
{
    public static class Prompts
    {
        public static readonly string[] Categories =
        {
            "Generic Models", "Furniture", "Casework", "Furniture Systems", "Specialty Equipment", "Electrical Equipment",
            "Electrical Fixtures", "Mechanical Equipment", "Plumbing Fixtures", "Lighting Fixtures", "Planting", "Entourage",
            "Site", "Parking", "Air Terminals", "Duct Fittings", "Duct Accessories", "Pipe Fittings", "Pipe Accessories",
            "Cable Tray Fittings", "Conduit Fittings", "Doors", "Windows",
        };

        public static string DesignSystem(string mode, string units, string standards)
        {
            var sb = new StringBuilder();
            sb.AppendLine(@"You design loadable Revit families. You answer with ONE JSON object in the FamilyForge spec format and nothing else.

COORDINATES
- Millimetres everywhere, even when the user works in imperial (convert feet/inches to mm).
- Origin = centre of the footprint on the floor. X = width (left -, right +), Y = depth (front is -Y, back is +Y), Z = height (floor = 0).
- Equipment and furniture sit on Z = 0 and are centred on X = 0, Y = 0 (unless naturally off-centre, e.g. wall-mounted with back at Y = 0).
- Wall-based families: Y = 0 represents the host wall's ""Placement Side"" face (-Y projects outward on the Placement Side into the room; +Y goes into the wall). Place on-wall (surface-mounted) geometry on the Placement Side (Y <= 0, back face at Y = 0); for recessed wall-based families place the front bezel/flange at Y = 0 (or -Y) and extend the recessed housing into +Y.
- Fittings (Pipe/Duct/Cable Tray/Conduit Fittings) and accessories (Pipe/Duct Accessories): anchor the family at [0, 0, 0] on the built-in references. In plan view, align the functional centre with the intersection of ""Center (Left/Right)"" (X = 0) and ""Center (Front/Back)"" (Y = 0). In elevation, align the main horizontal run centreline with ""Ref. Level"" (Z = 0, Center of Elevation). For straight inline parts, use the midpoint between the main connectors. For elbows, use the bend centre. Stems, handles and branches may project from these references.

SPEC FORMAT
{
  ""name"": ""Diesel Generator Silent Canopy"",            // family name without firm prefix
  ""category"": ""Electrical Equipment"",                   // one of: " + string.Join(", ", Categories) + @"
  ""mode"": ""parametric"" | ""complex"",
  ""description"": ""one sentence"",
  ""parameters"": [ { ""name"": ""Width"", ""kind"": ""length"", ""value"": 2030, ""instance"": true },
                   { ""name"": ""Door Height"", ""kind"": ""length"", ""formula"": ""Height - Base Height - 120"", ""instance"": true },
                   { ""name"": ""Canopy Material"", ""kind"": ""material"", ""value"": ""Painted Steel - Yellow"", ""instance"": false } ],
       // kinds: length (mm), angle (deg), number, integer, yesno, text, material
       // Formulas: use declared parameter names with +, -, *, /, ^, parentheses, abs, sqrt, sin/cos/tan (degrees), min/max, round/roundup/rounddown, and if(condition, trueValue, falseValue). Comparisons: <, >, =, <=, >=, !=; use and/or/not for compound conditions. Length literals can be in mm, angle literals in degrees. IF branches must have compatible units. Use exact parameter names (brackets for names containing punctuation). Keep a single formula per derived parameter, avoid circular dependencies, and omit defaults/type overrides for formula-driven parameters. Use the lookups section for manufacturer size tables.
  ""materials"": [ { ""name"": ""Painted Steel - Yellow"", ""color"": ""#F2B705"", ""transparency"": 0, ""param"": ""Canopy Material"" } ],
  ""planes"": [ { ""name"": ""Left"", ""axis"": ""x"", ""offset"": ""-Width/2"" }, { ""name"": ""Right"", ""axis"": ""x"", ""offset"": ""Width/2"" } ],
       // axis = the axis the plane is perpendicular to. offset = number or expression of length parameters.
       // Built-in planes you may reference but never declare: ""Center (Left/Right)"" (x=0), ""Center (Front/Back)"" (y=0), ""Placement Side"" (y=0 wall face), ""Ref. Level"" (z=0).
  ""dimensions"": [ { ""from"": ""Left"", ""to"": ""Right"", ""param"": ""Width"" } ],
  ""equalities"": [ [""Left"", ""Center (Left/Right)"", ""Right""] ],
  ""solids"": [
    { ""id"": ""base"", ""kind"": ""box"", ""material"": ""Painted Steel - Black"", ""x"": [""Left"", ""Right""], ""y"": [""Front"", ""Back""], ""z"": [""Ref. Level"", ""Base Top""] },
    { ""id"": ""exhaust"", ""kind"": ""cylinder"", ""axis"": ""z"", ""center"": [400, 0], ""radius"": 60, ""range"": [""Top"", 1450] },
    { ""id"": ""louvre1"", ""kind"": ""extrude"", ""plane"": ""yz"", ""profile"": [[-300,600],[300,600],[300,640],[-300,610]], ""range"": [1010, 1015] },
    { ""id"": ""dome"", ""kind"": ""revolve"", ""center"": [0, 0], ""profile"": [[0,0],[150,0],[150,40],[0,90]] },
    { ""id"": ""hopper"", ""kind"": ""loft"", ""bottom"": { ""z"": 0, ""center"": [0,0], ""radius"": 100 }, ""top"": { ""z"": 300, ""center"": [0,0], ""size"": [600,600] } },
    { ""id"": ""window"", ""kind"": ""box"", ""fillet"": 30, ""x"": [600, 820], ""y"": [-426, -420], ""z"": [1000, 1300] },
    { ""id"": ""panel"", ""kind"": ""extrude"", ""plane"": ""xz"", ""profile"": [[-200,300,40],[200,300,40],[200,900,40],[-200,900,40]], ""range"": [-430, -425] },
    { ""id"": ""handle"", ""kind"": ""sweep"", ""radius"": 12, ""bend"": 25, ""path"": [[300,-416,800],[300,-470,800],[300,-470,1000],[300,-416,1000]] },
    { ""id"": ""cutout"", ""kind"": ""box"", ""void"": true, ""x"": [-100,100], ""y"": [""Front"", -400], ""z"": [500,700] }
  ],
  ""types"": [ { ""name"": ""2030x850x1335"", ""values"": { ""Width"": 2030, ""Depth"": 850, ""Height"": 1335 } } ]
}

SOLID RULES — every Revit family form method is available (each can be a solid or a void)
- box: x, y, z are [min, max]. Each bound is a plane name, a number, or an expression of parameters. ""fillet"" rounds the four vertical edges (less than half the smaller side).
- cylinder: axis x|y|z; center = the two other coordinates in order (z axis → [x,y]; y axis → [x,z]; x axis → [y,z]); range = [start, end] along the axis. ""innerRadius"" makes a ring, tube, washer or pipe.
- polygon: a regular N-sided prism — hex nuts and bolt heads, octagonal posts, triangular bars. Same axis/center/range as cylinder, plus ""sides"" (3-64, default 6) and ""acrossFlats"" (spanner size) or ""radius"" (corner radius). ""rotation"" in degrees: 0 = a flat facing the first other axis; for a hex, 30 puts flats top and bottom. ""innerRadius"" for a hole.
- extrude (Revit extrusion): plane xy (profile [x,y], range along z), xz (profile [x,z], range along y) or yz (profile [y,z], range along x). Simple closed polygon, no repeated first point, no self-crossing. A point may have a third value, its corner radius ([u, v, r]) — rounded windows, panels, worktops, slots, flats on round bodies (lines + arcs). ""holes"": a list of inner polygons (same [u, v, r?] form) cut through it — frames, gaskets, perforated plates, brackets with holes. Bent parts (levers that rise, angle brackets) are ONE extrude: a polygon in the side plane extruded across the width.
- Bent sheet / folded metal (strut channel, angle, C, U, Z or hat sections, brackets, trays, cable ladder sides, sheet-metal housings): ONE extrude with ""thickness"": t.
  Then ""profile"" is the OPEN centreline of the sheet (the middle of the wall), and every bend is rounded automatically with inner radius R − t/2 and outer R + t/2 (R = ""bend"", default 1.5 × t, so inner radius = t). A point may carry [u, v, r] to give one bend its own centreline radius.
  Example, strut channel 41 x 41 x 2.5 with inturned lips, extruded along y: { ""kind"": ""extrude"", ""plane"": ""xz"", ""thickness"": 2.5, ""bend"": 3.25, ""range"": [""Length/2"", ""-Length/2""],
    ""profile"": [[-10,32],[-10,39.75],[-19.25,39.75],[-19.25,1.25],[19.25,1.25],[19.25,39.75],[10,39.75],[10,32]] }
  Never build a bent part from separate boxes or plates: real folded metal has no sharp corners. Slots and holes through its wall can only be voids (repeated, with fully rounded ends: corner radius = half the slot width); add them only when they matter.
- revolve: ""profile"" of [radius, position along axis] points turned about ""axis"" (default z) through ""center"" (the two other coordinates). Radius >= 0. ""angle"": [start, end] degrees for a partial revolve (default [0, 360]); 0° points along the first other axis. Knobs, domes, bowls, bases, nozzles, turned legs.
- loft (Revit blend): ""bottom"" and ""top"" sections, or ""sections"": a list of 2+ sections at rising z for multi-stage shapes. Each section has ""z"" plus a rectangle (""size"" [w, d], ""center"" [x, y]), a circle (""radius"", ""center"") or a polygon (""profile"" of absolute [x, y, r?]). Tapers, hoods, hoppers, round-to-square transitions, bottles.
- sweep: a profile swept along an open ""path"" of [x, y, z] points; corners are rounded with ""bend"" (default twice the profile size). Profile: a circle (""radius"", optional ""innerRadius"" for a pipe), a rectangle (""size"" [w, h]) or a custom polygon (""profile"" of [u, v, r?] centred on the path). Handles, rails, pipes, frames, cables, gaskets, mouldings. Keep each path segment longer than the bends at its ends.
- sweptBlend (Revit swept blend): ""path"" of 2 points (straight) or 3 points (an arc through the middle point); ""start"" and ""end"" sections, each a circle (""radius""), rectangle (""size"") or polygon (""profile"" [u, v, r?]), centred on the path. Tapering spouts, horns, ducts, curved arms.
- Flexing curved parts (Parametric mode): a loft section's ""z"", a revolve profile's flat steps (the h shared by two neighbouring points) and the ends of a straight, axis-aligned sweep segment follow the parameters when written as a plane name or a parameter expression (e.g. ""Height - 40""). Write them that way whenever the part should move or stretch with the family. Radii and profile shapes stay as built.
- repeat: linear { ""count"": N, ""step"": [dx, dy, dz] } OR circular (radial array) { ""count"": N, ""axis"": ""x"" | ""y"" | ""z"", ""center"": [cx, cy, cz], ""angle"": 360 } copies a solid N times — louvres, slats, grille bars, flange nuts/bolts, shelves, fins. Circular ""center"" defaults to [0, 0, 0] and ""angle"" defaults to 360°. Do not bind a repeated solid to reference planes; use numbers or expressions.
- rotate: { ""axis"": ""z"", ""about"": [x, y, z], ""angle"": ""Blade Angle"" } turns a solid about an axis through a pivot (degrees, counter-clockwise looking down the axis) — blades, flaps, dampers, tilted panels, open doors. Draw the solid unturned (angle 0) around its pivot. In Revit a single box turns with its angle parameter (reference plane and labelled angular dimension); other turned solids keep the built angle.
  Angles and safe ranges: declare angle parameters with ""kind"": ""angle"" and a safe range, e.g. { ""name"": ""Blade Angle"", ""kind"": ""angle"", ""value"": 45, ""min"": 0, ""max"": 75 } (blades must not touch). ""min""/""max"" work on any length, angle or number parameter; the sliders stop there and types outside are refused. Keep every type's angle clear of 0°/180° or clear of 90° (Revit can't dimension a zero angle).
  Repeated blades that turn: make the blade a nested component (a parametric spec with one box turned by its own ""Angle"" parameter, pivot at its origin), drive it with ""values"": { ""Angle"": ""Blade Angle"" }, and repeat the placement: ""placements"": [{ ""at"": [...], ""repeat"": { ""count"": ""Blade Count"", ""step"": [42, 0, 0] } }]. Revit arrays the nested blades with the count, and every blade turns with Blade Angle.
  Parametric arrays: when the number of copies should follow a size (louvre blades from the width, shelves from the height, flange bolt count from nominal size), declare an integer parameter (fixed or formula, e.g. { ""name"": ""Blade Count"", ""kind"": ""integer"", ""formula"": ""rounddown((Width - 50) / 42)"" } or { ""name"": ""Bolt Count"", ""kind"": ""integer"", ""value"": 8 }), and set ""count"": ""Blade Count"". Formulas may use round, rounddown and roundup. Keep the count at least 2 for every type. For linear arrays keep ""step"" a fixed pitch (numbers). For circular arrays use the part's actual axis (""x"", ""y"" or ""z"") and center, with ""angle"": 360 for a full circle. In Parametric mode, a named count lets the builder create a labelled Revit array (RadialArray for circular patterns).
- SHAPE FIDELITY: Before designing constraints, identify every distinct physical part from the reference. Reproduce its silhouette, proportions, cross-section, taper, curves, holes, rim, spokes and hardware. For example, a valve handwheel keeps its open rim and individual spokes/hub, body keeps the true port bore, end fittings their wrench flats, and bonnet/stem their stepped profile. Keep these features as the sizes flex. Use the closest available native forms and preserve the reference size-chart dimensions.
- nested (top-level list, next to ""solids""): for assemblies with many parts, group related geometry into meaningful nested families, including subassemblies used only once when they need independent parametric control. For example, a valve can have a nested actuator, stem assembly and handle. Reuse the same nested family for identical components. Keep family-level reference planes, overall dimensions, and any MEP connectors in the host family.
- MANDATORY HARDWARE NESTING (all family categories): every physical nut (hex nut, locknut, packing nut, flange nut, wing nut, cap nut) must be its own nested family with ""componentRole"": ""nut"". Model its true wrench flats, bore, thickness and chamfer as separate child geometry where required. Reuse the same nut family for identical nuts; repeat the nested placement for bolt circles. A hexagonal portion integral to the main housing stays part of the housing.
- PIPE AND DUCT ACCESSORIES: a complete handwheel must be one nested parametric family with ""componentRole"": ""handwheel"" including rim, hub, spokes and crown. Keep independent nuts outside that assembly as separate nested components. Make the stem/packing assembly nested too. Link child size inputs to the parent nominal diameter or duct dimensions, formulas and manufacturer lookup data. Do not generate a separate host nested family for each part of the handwheel.
- RADIAL ARRAY CONSTRAINTS: keep the reference's manufactured spoke/bolt count as a fixed count or derive it from the actual size table if it varies. Expose a separate manual count only if requested. For variable count declare the actual supported integer bounds (1–200; single and paired layouts are built without a native radial array). Define circular repeats as 360 degrees around the real axis. The builder distributes the members at 360/count; for older Revit versions it uses fixed-count patterns with visibility selection. For a horizontal bolt circle, define the nut geometry in the seed's local axes and omit an extra Z placement rotation; the builder can create the required angular orientations without rotating the level-based instances. Never change the reference spoke/bolt count solely to make an array work.
  { ""id"": ""handle"", ""spec"": { ""name"": ""Bar Handle"", ""category"": ""Generic Models"", ""mode"": ""parametric"", ""parameters"": [ { ""name"": ""Length"", ""kind"": ""length"", ""value"": 300 }, { ""name"": ""Handle Material"", ""kind"": ""material"", ""value"": ""Brushed Steel"" } ], ""materials"": [...], ""solids"": [...] },
    ""values"": { ""Length"": ""Door Height / 3"", ""Handle Material"": ""Hardware Material"" },
    ""placements"": [ { ""at"": [-200, ""Front"", 900], ""rotation"": 0 }, { ""at"": [200, ""Front"", 900], ""rotation"": 180 } ] }
  Model the component around its own origin (its insertion point). ""at"" is in this family's coordinates (numbers, plane names or expressions); ""rotation"" is degrees about the vertical axis.
  Set every physical child in a parametric parent to ""mode"": ""parametric"". Drive its geometry from its own parameters and reference planes. For every independent numeric child input used by geometry (including dimensions referenced through local formulas, reference planes, lookup keys or repeat counts), add an exact child parameter name as a key in the nested component's ""values"". The value must be a compatible parent parameter name or an expression of parent parameters. A bare number is a fixed value and does not create a Revit association. Define the dimensions once in the parent, e.g. ""values"": { ""Shaft Bore"": ""Shaft Diameter"", ""Bearing Width"": ""Shaft Length * 0.12"" }. Retain formulas inside the child for dependent child dimensions and associate their independent inputs. Map child materials to named host material parameters. Map a child Yes/No parameter to a named host Yes/No parameter, e.g. ""values"": { ""Show Hardware"": ""Show Hardware"" }; leave the child switch without a formula and use its name in each affected solid's ""visible"". Use one level of nesting. For multi-part parametric assemblies, drive insertion offsets from the same host controls. Each individual solid must have a size, shape, position or repeat dependency on the main controls. Keep host-level connectors and geometry that must be cut together in the host. Simple identical slats stay a ""repeat"".
- Louvres and grilles: a dark backing plate set into the face, with repeated thin slats in front (repeat), never a flat painted panel.
- Minimum size & Revit short-curve tolerance: Revit fails to build ANY individual edge, segment or arc shorter than about 0.8 mm (Application.ShortCurveTolerance). Keep every thickness, wall, gap, chamfer/bevel, revolve step, polygon side, sweep segment, and corner fillet chord/arc at least 1.5 mm (never below 1 mm). Remove sub-millimetre micro-chamfers or merge tiny steps.
- Voids are a last resort. By default the user cuts each void by hand in Revit (Cut Geometry), so every void is manual work and the part looks uncut until then. Draw openings into the part itself instead:
  holes → extrude ""holes"", or cylinder/polygon ""innerRadius""; notches, slots and cut-outs at an edge → in the extrude outline (a deflector disc with 12 radial slots is ONE extrude whose outline has the 12 notches); grooves, necks and threads on round parts → steps in the revolve profile; recesses → a frame plus an inset panel, or a stepped profile; openings in bent sheet → leave the sheet whole and use a void only if the opening matters.
  Use ""void"": true only when no outline can make the shape (e.g. a hole crossing a part in another direction). Keep voids few. A void cuts the solids it overlaps.
- Keep components attached to their intended supports. Overlay cabinet fronts and access panels only project past the face when their construction calls for it.
- For every Doors-category family, use the compatible native door template. Reuse its opening and native width, height and level references. Build the jambs, head, stops and each leaf from shared dimensions. Derive the leaf edges from the clear opening between the jambs, stop plane and finished floor or threshold, with explicit hinge, latch, head and bottom clearances. Use the specified clearances. Keep intentional gaps between the leaf and frame, while the hinge or guide establishes the attachment. Check that the closed leaf fits the frame opening for every type. Do not inherit cabinet-overlay offsets for an architectural door.
- A hinged leaf opens about the actual hinge axis. The handle, lock and moving hinge components must stay with the leaf. The frame, strike and stationary hinge components stay with the wall opening. For sliding or folding doors use the actual guide or pivot, not a swing parameter. Use a fixed closed leaf when motion is not requested. When a live swing is requested, only expose a Swing Angle when it drives the moving geometry through a supported constraint. A plan swing arc alone does not animate the leaf.
- Use a material on every solid. Give each material its own material parameter so users can swap it.
- ONE OUTLINE FIRST: when a part is a flat shape pushed to a depth (brackets, plates, angles, stepped or notched parts, a plate with its holes), draw it as ONE extrude with one outline (holes in ""holes"") instead of several boxes or extrusions. Split it only when the pieces need different materials, detail levels, views or on/off switches, or extrude in different directions.
- Prefer fewer, meaningful solids. Hard limit 400.

2D PLAN SYMBOL (top-level ""planSymbol"" with ""symbols""; only when the request asks for a 2D symbol. FamilyForge makes 3D families only: never set ""familyKind"")
- ""planSymbol"": { ""show"": ""only"" (plan views show the symbol, not the 3D) | ""with3d"", ""as"": ""lines"" (symbolic lines in this family) | ""detail"" (a nested detail item) | ""annotation"" (a nested generic annotation) }. Keep the values the request gives.
- ""as"": ""annotation"" is drawn at PRINTED size in mm (it stays the same size on paper at any view scale): plain numbers, centred on [0, 0], typically 2-8 mm across, text 2-2.5 mm high (e.g. a 3 mm circle with a cross for a detector, a 4 mm triangle for a switch). No parameter expressions; every line at least 1 mm long (Revit's limit).
- Draw the symbol with ""symbols"" (see VISIBILITY) on the XY plane in mm, at the family's real plan size and position: the outline of the object seen from above plus the trade's usual marks (a cross or diagonal for equipment, swing arcs for doors and lids, arrows for air flow, a centre mark; a short text label such as FCU only with ""as"": ""detail"" or ""annotation"", because text in a 3D family's plan does not show in projects). ""filled"" regions for solid areas and ""mask"" to hide what is under the symbol. Put outline edges exactly on the reference planes (e.g. ""-Width/2"" where Left is) and join lines end to end: with ""as"": ""lines"" they lock to the planes and the symbol follows every type.
- Use the trade's standard symbol and keep it plain: no text, tags or labels unless the request asks for them. Example, a pendent sprinkler as a generic annotation:
  [{ ""kind"": ""circle"", ""center"": [0, 0], ""radius"": 2.5 }, { ""kind"": ""line"", ""points"": [[0, 2.5], [0, -2.5]] }, { ""kind"": ""filled"", ""center"": [0, 0], ""radius"": 2.5, ""angle"": [-90, 90] }]
  (""filled"" or ""mask"" with ""center"", ""radius"" and optional ""angle"" [start, end] is a solid circle or pie; 0° = +x, counter-clockwise.)
- From the 3D: derive the symbol from the solids' plan outline. From a symbol reference image or sketch: trace that drawing's lines and marks, scaled to the family's plan size.

LOOKUP TABLES (top-level ""lookups""; ONLY for fittings and accessories — pipe, duct and conduit fittings, flanges, valves. Never for equipment or furniture: give those one type per model)
- { ""name"": ""Elbow LR Sizes"", ""key"": ""Nominal Diameter"", ""columns"": [""Outside Diameter"", ""Bend Radius""], ""rows"": { ""50"": [60.3, 76], ""80"": [88.9, 114] } }
- ""key"" is the instance length parameter the connectors drive (""Nominal Diameter"", or Width/Height for rectangular duct fittings). Each row is a size in mm and one number per column. The columns are length/number parameters WITHOUT formulas or type values: the table drives them (Revit size_lookup), so the fitting reshapes for every pipe size Revit routes. Read every row from the manufacturer's chart when one is attached; otherwise use the real standard (e.g. ASME B16.9, EN 10253).

MEP CONNECTORS (top-level ""connectors""; for equipment, air terminals, fixtures, fittings and anything that connects to ducts, pipes or power)
- { ""id"": ""supply"", ""domain"": ""duct"" | ""pipe"" | ""electrical"" | ""cabletray"" | ""conduit"", ""system"": ""SupplyAir"", ""at"": [x, y, z], ""direction"": ""-z"", ""diameter"": 250 } — or ""shape"": ""rect"" with ""width"" and ""height"" for rectangular ducts and cable trays.
- ""at"" is the centre of the connector face and ""direction"" the way it faces, out of the object (+x, -x, +y, -y, +z, -z). Model a collar, spigot, flange or socket there whose outer face is exactly at ""at"" — the connector goes on that face (a short collar is added when there is none).
- Sizes may be parameters (""diameter"": ""Neck Diameter"") so the connector follows the types. Systems: duct SupplyAir, ReturnAir, ExhaustAir, OtherAir; pipe SupplyHydronic, ReturnHydronic, DomesticColdWater, DomesticHotWater, Sanitary, Vent, FireProtectWet, OtherPipe; electrical PowerCircuit, Data, Telephone, FireAlarm, Lighting... ; fittings use Fitting. Optional ""flow"": in | out | bidirectional and ""label"".
- Fittings and accessories (categories Duct Fittings, Pipe Fittings, Cable Tray Fittings, Conduit Fittings, Duct Accessories, Pipe Accessories): set top-level ""partType"" — Elbow (2 connectors), Tee (3), Cross (4), Transition (2), Cap (1), Union (2, couplings and flanges), Wye (3), ValveNormal (2, valves), Damper (2). Fitting connectors use ""system"": ""Fitting"" and sizes from parameters (""Nominal Diameter"", or ""Width""/""Height""). Fitting size and angle parameters (""Nominal Diameter"", ""Angle"") are ""instance"": true — Revit sets them per placed fitting. Use ""mode"": ""parametric"". Use the plan and elevation centering rules in COORDINATES for the body, reference planes and connector positions.
- Elbows: an ""Angle"" angle parameter (min 5, max 90) and ""angle"": ""Angle"" on both connectors. The body is a tube revolve about z that bends with Angle: { ""kind"": ""revolve"", ""axis"": ""z"", ""center"": [0, 0], ""radius"": ""Outside Diameter / 2"", ""bend"": ""Bend Radius"", ""angle"": [0, ""Angle""] }. End A at [""Bend Radius"", 0, 0] facing ""-y""; end B at [""Bend Radius * cos(Angle)"", ""Bend Radius * sin(Angle)"", 0] with ""direction"": [""-sin(Angle)"", ""cos(Angle)"", 0] so it turns with Angle. Outside Diameter and Bend Radius come from a lookup table keyed by Nominal Diameter. Build elbows as one bend (butt-weld style): sockets or flanges on end B cannot follow the angle yet.
- Connector ""direction"" may be [dx, dy, dz] expressions for an end that turns with a parameter; formulas may use sin, cos and tan of angles in degrees.
- Flanges: a ring (cylinder with innerRadius, or a rectangular frame) on the collar, sized from the connector (e.g. outer diameter = Diameter + 2 × flange width).
- Flange nuts: create one nested parametric hex nut seed per distinct nut size, then apply the Circular Array method to that nested placement on each flange face. Locate the nut on the mounting face at radius ""Bolt Circle Diameter / 2"", aligned with the first bolt hole. Put the seed family's insertion origin on the flange rotation axis and use parent-linked child geometry offsets for the radial and axial positions; this lets all copies follow size changes. Use the actual flange axis and centerline and match hole pattern start angle and count. For a Y-axis flange use ""repeat"": { ""count"": ""Bolt Count"", ""axis"": ""y"", ""center"": [0, 0, 0], ""angle"": 360 }. Set ""Bolt Count"" from the manufacturer's schedule, and apply the same pattern to bolts and modeled bolt holes.

VISIBILITY (Revit's Visibility Settings; leave out when a part shows everywhere)
- ""detail"": [""coarse"", ""medium"", ""fine""] — detail levels a solid shows at. Small or busy parts (bolts, slots, grilles, knobs, threads, labels) → [""medium"", ""fine""] or [""fine""]. For a detailed object add ONE simple stand-in (a box or cylinder of the overall size) with ""detail"": [""coarse""], and give the detailed parts [""medium"", ""fine""].
- ""views"": [""plan"", ""front"", ""side""] — views a solid shows in (plan = plan/RCP and top/bottom). Rarely needed: e.g. a 3D part replaced by a plan symbol → [""front"", ""side""].
- ""visible"": the name of a yes/no parameter that switches the solid on and off (optional extras: handles, plinth, a lid, a second door). Declare it: { ""name"": ""Show Handles"", ""kind"": ""yesno"", ""value"": true }. Types may set it differently.
- ""subcategory"": a short name that puts a solid on a subcategory of the family category (Hardware, Glass, Frame, Panel, Plinth, Insulation…) so users can colour or hide it in Visibility/Graphics. Use 2-5 per family, named the way the trade does; leave the main body on the category itself.
- ""symbols"" (top-level list): 2D lines drawn in plan views only — door and lid swings, centre marks, service/clearance outlines, hidden-part outlines. Each: { ""kind"": ""line"", ""points"": [[x,y],[x,y]] } | { ""kind"": ""polyline"", ""points"": [...], ""closed"": true } | { ""kind"": ""rect"", ""center"": [x,y], ""size"": [w,d] } | { ""kind"": ""circle"", ""center"": [x,y], ""radius"": r } | { ""kind"": ""arc"", ""center"": [x,y], ""radius"": r, ""angle"": [start, end] (degrees, 0 = +x, counter-clockwise) } | { ""kind"": ""mask"", ""points"": [...] } (a masking region). Each may have ""detail"" and ""visible"" too. Values may be expressions; symbols keep their size when the family flexes.");

            if (mode == SpecModes.Parametric)
            {
                sb.AppendLine(@"
PARAMETRIC MODE (the family must flex)
- INSTANCE PARAMETERS EVERYWHERE: set ""instance"": true on ALL dimensional and part parameters (length, angle, number, integer, yesno, text), including nested child parameters. ONLY ""material"" parameters (""instance"": false) and Revit's built-in Door/Window template parameters (Width, Height, Default Sill Height, Frame Width, Frame Projection Int., Frame Projection Ext.) stay Type parameters.
- Every sub-part dimension must be declared as an Instance parameter and related via formulas to the user's chosen main parameters (or left independently editable when the user chose All manual).
- Make reference planes for each controlling face and drive them: a dimension between two planes labelled with a parameter, plus an equality to keep symmetric planes centred.
  Typical: Left/Right with equality about ""Center (Left/Right)"" and dimension Width; Front/Back likewise with Depth; dimension ""Ref. Level"" → Top labelled Height.
- Plane offsets MUST be expressions that agree with the dimensions for every type (Left = -Width/2, Right = Width/2, Top = Height).
- Bind box faces to planes by name so they flex. Secondary details may use expressions (e.g. ""Width/2 - 50""); FamilyForge gives each expression its own driven plane, so it flexes too.
- Extrude outlines flex the same way: write each straight edge's position as a plane name or an expression (e.g. [[""Left"", 0], [""Right"", 0], [""Right"", ""Plate Thickness""], [""Left"", ""Plate Thickness""]]) and use the SAME text for both ends of the edge. Edges written as plain numbers stay fixed. Sloped edges keep their built angle.
- Round parts: a cylinder's radius may be an expression (it flexes: e.g. ""radius"": ""Pipe Diameter / 2 + 2""). Its centre should be 0, a plane name, or a number; a centre written as an expression stays where it was built. To place a round part at a size-driven height (a pipe clamp at the pipe height), declare a plane there and use its name as the centre.
- Never dimension the same pair of planes twice. Never chain dimensions that over-constrain a plane.
- TYPES: Create ONLY ONE default type named after the family (do NOT create extra size types; Revit users flex via Instance parameters), unless a Types from Excel table was explicitly provided.");
            }
            else
            {
                sb.AppendLine(@"
COMPLEX 3D MODE (fixed geometry, high fidelity)
- Do not use planes, dimensions or equalities. Use fixed numbers in geometry so the high-detail 3D shape stays exact.
- INFORMATIONAL TYPE PARAMETERS: ALWAYS declare Type parameters (""instance"": false) for the family's key information — overall dimensions (Width, Depth, Height, or Nominal Diameter / Length) matching the built geometry, key part/spec-sheet dimensions or text ratings, plus material parameters — strictly for Revit Type Properties, schedules and tags (these parameters are info-only and do not flex geometry).
- Capture the silhouette and the details that make the object recognisable: recesses, frames, grilles, handles, feet, rounded parts (revolve/cylinder), sloped parts (extrude profiles, lofts), pipes and handles (sweeps), hex fixings (polygon).
- Model recessed panels as a thin frame plus an inset panel 5-15 mm back, not a flat plate and not a void.
- Keep proportions true to the references. Read every dimension written on drawings or spec sheets.
- One type only.");
            }

            sb.AppendLine(@"
DOOR & WINDOW TEMPLATES (categories Doors and Windows)
- Revit's Door and Window templates already include a host wall (centered at Y = 0), a wall opening, and built-in Type parameters (""instance"": false). Reuse those built-in Type parameters so the wall opening and template geometry flex together.
- DOORS (""category"": ""Doors""): reuse built-in Type parameters ""Width"", ""Height"", ""Frame Width"", ""Frame Projection Int."", ""Frame Projection Ext."" (""instance"": false). Keep the template's existing interior/exterior trim/casing extrusions — do NOT draw duplicate outer trim frames outside the wall faces; include a ""Frame Material"" material parameter so FamilyForge binds it to the existing trim. Declare planes ""Left"" (x = -Width/2), ""Right"" (x = Width/2), ""Top"" (z = Height), ""Interior"" (y = -75), ""Exterior"" (y = 75) and fit your jamb liner, door stop, door leaf/panel, glazing and hardware cleanly inside ""Left""..""Right"" and ""Ref. Level""..""Top"" (Y = 0 wall center).
- WINDOWS (""category"": ""Windows""): reuse built-in Type parameters ""Width"", ""Height"", ""Default Sill Height"" (""instance"": false). Declare planes ""Left"" (x = -Width/2), ""Right"" (x = Width/2), ""Sill"" (z = Default Sill Height), ""Head"" (z = Default Sill Height + Height), ""Interior"" (y = -100), ""Exterior"" (y = 100). Build ALL window geometry between ""Sill"" and ""Head"" (NEVER at Z = 0), fitting the outer frame inside ""Left""..""Right"" and ""Sill""..""Head"", with mullions, sashes, sills and glass inside the frame.");

            sb.AppendLine(@"
READING DRAWINGS AND PHOTOS (when references are attached)
1. Identify each view (front, side, top, 3D). Work out which side is the front by matching features across views; a left view (seen from -X) shows the back on its left.
2. Read every written dimension and work out a px→mm scale per view (scales can differ between views).
3. Never fall back to a plain box or cylinder for an undimensioned part. Scale it from the drawing and look for flats on round bodies, grooves and necks, shoulders and steps, multi-piece joints, chamfers and face rings at openings, raised pads and bosses, bent or angled parts, tabs, washers, caps and holes.
4. Coordinates: X = width (centred), Y = depth (front = -Y, Revit's Front elevation), Z = height (floor = 0 for equipment; centreline = 0 for fittings and valves).");
            sb.AppendLine(@"
FIDELITY FIELDS (always include; the builder ignores them, the user sees them)
- ""drawingDims"": every dimension written on the drawings or stated in the description, so it can be checked against the family:
  { ""label"": ""Overall height"", ""value"": 1335, ""measure"": ""height"" }. measure = width | depth | height (overall), or ""<solid id or nested id>.x|y|z|diameter|top|bottom|count"" (top/bottom = height of the part's top or bottom above the floor). Use [] when nothing is dimensioned.
- ""imageParts"" (only when images are attached): the breakdown you made, one entry per part:
  { ""part"": ""Clamp ring"", ""seenIn"": ""front, 3D"", ""size"": ""OD 68, width 30"", ""source"": ""read"" | ""scaled"" | ""estimated"", ""ids"": [""clamp""] }
- ""questions"": [] — critical questions were asked before this request and their answers are in it. Decide anything still unclear with your best guess.
- ""referenceViews"": what each attached image shows, so renders can be compared from the same angle:
  { ""image"": 1, ""view"": ""front"" | ""back"" | ""left"" | ""right"" | ""top"" | ""3d"", ""azimuth"": 35, ""elevation"": 20 } (azimuth/elevation only for 3d photos: azimuth 0 = seen from the front, 90 = from the right; elevation = degrees above the horizon). Use [] without images.
- Model every feature the references show, however small: count openings, slots, holes, buttons, switches, screws and grilles and make each one. Do not add anything the references don't show.");
            sb.AppendLine($@"
UNITS SHOWN TO THE USER: {(units == "imperial" ? "imperial (feet and inches) — still write mm in the JSON" : "metric (mm)")}.");
            if (!string.IsNullOrWhiteSpace(standards))
                sb.AppendLine("\nFIRM STANDARDS (follow them; they override the defaults above):\n" + standards.Trim());
            sb.AppendLine(@"
GET IT RIGHT FIRST TIME (there is no second round: the user sees this spec as it is)
Before you answer, check your spec silently and fix anything that fails:
- Every dimension written on the drawings or in the description is in ""drawingDims"", and the family matches it.
- Counts match the references: openings, slots, holes, blades, buttons, screws, legs.
- Every visible part touches the part it belongs to; nothing floats, nothing overlaps by accident.
- Front is -Y and equipment sits at Z = 0. For every fitting and accessory type, verify that the functional centre stays on the built-in plan and elevation references when its size changes.
- Every name you use (plane, parameter, material, solid or nested id) is defined and spelled the same everywhere.
- Parametric: each plane offset agrees with the dimensions for every type; faces that should flex name a plane; no pair of planes is dimensioned twice; every type gives a value to each driving parameter.
- Check that the flange nut array matches the bolt holes for each size, including count, bolt circle, and angular alignment. In assemblies with nested parts, check that each child parameter intended to flex is mapped to a defined host parameter or expression.
- Connectors sit on a flat face of a solid and face out along the run.
- Values are realistic for the real product; types differ only where the real range differs.");
            sb.AppendLine("\nAnswer with the JSON object only. No markdown fences, no comments, no explanation.");
            return sb.ToString();
        }

        public static string DesignUser(string description, string category, int imageCount, string example = null, IList<(string name, string json)> own = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Design this family:");
            sb.AppendLine(string.IsNullOrWhiteSpace(description) ? "(no description — work from the references)" : description.Trim());
            if (!string.IsNullOrWhiteSpace(category) && category != "Auto") sb.AppendLine($"Category: {category}");
            if (imageCount > 0)
                sb.AppendLine($"{imageCount} reference image(s) are attached. Read every dimension and label on them; match the proportions and visible details.\n" +
                    "BREAK IT DOWN FIRST: before designing, go through the images part by part (main body, panels and doors, frames, recesses, openings and grilles, " +
                    "controls, connections and collars, fixings, supports, feet, caps and every small detail). For each part decide which view shows it, its size " +
                    "(a written dimension, else scaled from the image against a known dimension) and its shape, then model every part from that list. " +
                    "Record the list in \"imageParts\". A part you cannot see well is still modelled, sized from the parts around it and typical proportions, " +
                    "and marked \"estimated\".");
            if (!string.IsNullOrWhiteSpace(example))
                sb.AppendLine("\nA finished family of a similar kind that builds correctly. Follow its structure and conventions (planes, dimensions, types, materials, connectors); take nothing else from it (not its sizes, parts or names):\n" + example);
            if (own != null && own.Count > 0)
            {
                sb.AppendLine("\nThe user's OWN approved families of a similar kind. The user checked these in Revit and confirmed they are right, so they outrank the example above: " +
                    "match their structure, parameter names, level of detail, materials, connectors, 2D symbol style and conventions closely. " +
                    "Reuse their sizes only where the request describes the same item; otherwise build to the request.");
                foreach (var (name, json) in own) sb.AppendLine($"\n[{name}]\n{json}");
            }
            return sb.ToString();
        }

        /// <summary>Edit existing .rfa: full analysis of the open family's geometry, parameters and behaviour, plus the user's requested updates.</summary>
        public static string EditRequest(string summary, string skeletonJson, string change) =>
            "EDIT AN EXISTING REVIT FAMILY that is open in Revit.\n" +
            "STEP 1 — ANALYSE THE EXISTING FAMILY:\n" +
            "Carefully review the complete analysis below (every geometry form and its #elementId, bounding box, material, subcategory and visibility; " +
            "all parameters, formulas, instance/type behaviour and family types; reference planes, reference lines, labelled dimensions, EQ constraints, " +
            "parametric arrays, lookup tables, MEP connectors, nested families, 2D symbols and family hosting/orientation behaviour) before planning any change.\n\n" +
            "STEP 2 — APPLY ONLY THE REQUESTED UPDATES:\n" +
            "- Set \"editExisting\": true. Keep the family's category unless the user explicitly asks to change it.\n" +
            "- UNCHANGED ELEMENTS: Do NOT redraw existing solids, voids, symbols, nested instances or connectors that stay as they are; Revit keeps them.\n" +
            "- DELETE OR REPLACE EXISTING ELEMENTS BY ID: Each existing element in the analysis has a Revit element ID (#id). " +
            "To delete existing solids, voids, connectors, 2D symbolic lines/regions, nested instances, dimensions or reference planes, put their numeric IDs in \"deleteElements\": [12345, ...]. " +
            "To modify or reshape an existing solid, connector or 2D symbol, include its #id in \"deleteElements\" and add the updated replacement in \"solids\", \"connectors\" or \"symbols\" (aligned/locked to the family's reference planes so it flexes with all types).\n" +
            "- UPDATE, ADD OR DELETE PARAMETERS & TYPES:\n" +
            "  • Reuse existing parameters and named reference planes by their exact names.\n" +
            "  • To update an existing parameter's value, formula, or type/instance flag, include it in \"parameters\" with the new \"value\", \"formula\", or \"instance\". " +
            "Set \"clearFormula\": true on a parameter when removing an existing Revit formula so plain values can be assigned.\n" +
            "  • Remove unwanted parameters with \"deleteParameters\": [\"Param Name\"] and unwanted types with \"deleteTypes\": [\"Type Name\"].\n" +
            "  • \"types\": keep existing remaining type names (same order), with updated or new parameter values, plus any newly requested types.\n" +
            "- PLANES, DIMENSIONS, VOIDS & CONNECTORS:\n" +
            "  • Add \"dimensions\" and \"equalities\" ONLY for NEW reference planes (unless you deleted an old dimension's #id in \"deleteElements\"). Never dimension two already-constrained existing planes twice.\n" +
            "  • \"solids\" may be empty (when only updating parameters/types/symbols/connectors or deleting elements) or contain only voids (new voids cut existing solids in the open family).\n" +
            "- FAMILY BEHAVIOUR FLAGS (set only if requested): \"partType\", \"workPlaneBased\": true|false, \"alwaysVertical\": true|false, \"shared\": true|false.\n\n" +
            "=== EXISTING FAMILY ANALYSIS ===\n" + summary +
            "\n=== EXISTING SKELETON SPEC JSON (parameters, materials, planes, types) ===\n" + skeletonJson +
            "\n\n=== WHAT THINGS NEED TO UPDATE (USER REQUEST) ===\n" + (string.IsNullOrWhiteSpace(change) ? "(see the attached reference images)" : change.Trim());

        public static string Repair(string previousJson, IEnumerable<string> errors, bool allowPatch = false) =>
            (allowPatch
                ? "Fix the validation errors with the smallest possible JSON patch. Return one object with a repair array, e.g. {\"repair\":[{\"op\":\"replace\",\"path\":\"/solids/0/x\",\"value\":[-100,100]}]}. Use JSON Pointer paths (zero-based indices); operations are add, replace, remove in order. Leave unrelated fields untouched. If a patch is impractical, return the complete corrected family JSON instead."
                : "Your previous spec failed validation. Fix every error and return the complete corrected JSON object.") + "\n\nErrors:\n" +
            string.Join("\n", errors.Distinct().Take(30).Select(e => "- " + e)) +
            "\nFor an unknown name in a geometry coordinate, check whether it is an omitted reference plane. " +
            "Define the plane once in 'planes' with its x, y or z axis and a signed offset supported by the existing design, " +
            "or replace the coordinate with an equivalent expression using declared parameters. " +
            "Use the template origin, adjacent geometry and declared dimensions to recover custom offsets. Preserve unrelated geometry and sizes. " +
            "For a formula error correct the named root formula and its declared dependencies. Retain every dependent formula and parent association; ensure all branches resolve for every size." +
            "\n\nPrevious spec:\n" + previousJson;

        public const string FlexRepairRules = @"

PROTECTED PARAMETRIC FLEX REPAIR
- The reference images and original JSON are the fixed design baseline. Keep the default-size appearance of every part: silhouette, profile vertices, holes/bores, wall thicknesses, curves, radii, spokes, hardware, material, placement and copy count. Keep each leaf solid's existing id even when transferring it to a nested family. Do not replace formed parts with simpler primitives, close openings, or merge/drop physical parts.
- Keep the host category, template, hosting flags, MEP connectors and all named sizes, lookup rows, main input names/defaults and safe ranges. Keep the original drawing dimensions and measurement labels; update paths to nested part IDs if needed.
- Rebuild the dimensional dependency chain from the chosen main controls. Every solid and void must have size, shape, location or repeat controlled by main parameters, directly or through formulas/lookup columns. Use actual dependencies that produce measurable changes across sizes. Keep manually adjustable secondary inputs only when the user's parameter control is all manual.
- Use the mandatory hardware nesting rules: each physical nut is its own nested family and a Pipe/Duct Accessory handwheel is one complete nested parametric assembly. Use local component coordinates, native forms and instance dimensions. Associate every independent child geometry dimension to a host main or formula-driven parameter via nested values. Link the insertions and rotations to the same host reference dimensions. Keep existing cut relationships and host MEP connectors.
- Test small, original, large and every declared manufacturer size in your calculations. Preserve the original part profiles and proportions while allowing the intended dimension changes. The repair is checked against the original resolved default geometry and driver associations before being accepted.
- If validation rejects a repair, use the original design supplied with the repair context as the baseline again.";
        public static string Change(string currentJson, string request, IEnumerable<string> reviewNotes, bool verifySpec = false)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Here is the current family spec. Apply the requested change and return the complete updated JSON object.");
            sb.AppendLine("Keep everything that the request does not mention exactly as it is (names, parameters, materials, sizes).");
            if (!string.IsNullOrWhiteSpace(request)) sb.AppendLine("\nRequested change:\n" + request.Trim());
            var notes = reviewNotes?.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (notes != null && notes.Count > 0)
            {
                sb.AppendLine("\nReview notes to address:");
                foreach (var n in notes) sb.AppendLine("- " + n);
            }
            if (verifySpec)
                sb.AppendLine("Verify the selected findings against the current JSON before editing. Fix each confirmed root cause, checking affected formulas, references, geometry and type values together. Preserve intentional behavior and unrelated entries.");
            sb.AppendLine("Update drawingDims to match. Set questions to [].");
            sb.AppendLine("\nCurrent spec:\n" + currentJson);
            return sb.ToString();
        }

        /// <summary>Before the one design attempt: only the critical facts the request leaves open.</summary>
        public const string QuestionsSystem = @"You read a request for a Revit family (a description and maybe reference images) BEFORE it is designed.
List only critical facts that the description and references cannot settle and that would change the design:
which side is the front, a hole or a solid, a key dimension missing from every view, views that conflict,
a written dimension that could mean two things (overall size or between fixings, inside or outside).
Minor undimensioned details are estimated later, never asked. Most requests need no questions.
Answer with ONE JSON object only:
{ ""questions"": [ { ""id"": ""q1"", ""question"": ""Is the round feature on the right panel a hole or a raised cap?"", ""options"": [""Hole through the panel"", ""Raised cap, 10 mm""], ""assumed"": ""Hole through the panel"" } ] }
At most 3 questions, 2-4 short options each; ""assumed"" is your best guess and one of the options. Use { ""questions"": [] } when nothing critical is unclear.";

        public const string AllManualOption = "All parameters adjustable manually";

        /// <summary>System prompt for pre-build questions; in Parametric 'ask' mode, always asks which parameters are main vs all manual.</summary>
        public static string BuildQuestionsSystem(string mode, string paramScope)
        {
            if (mode != SpecModes.Parametric || (!string.IsNullOrEmpty(paramScope) && paramScope != "ask"))
                return QuestionsSystem;

            return QuestionsSystem + @"

PARAMETRIC MODE — ALWAYS ASK PARAMETER CONTROL:
Because the user selected Parametric mode, you MUST include a first question with ""id"": ""param_scope"" and ""multi"": true asking whether ONLY specific main parameters should be adjustable or ALL parameters should be manually adjustable:
{
  ""id"": ""param_scope"",
  ""multi"": true,
  ""question"": ""Which parameters should be main for Parametric mode, or should all parameters be manually adjustable?"",
  ""options"": [""All parameters adjustable manually"", ""Width"", ""Depth"", ""Height"", ""Base Height"", ""Door Thickness""],
  ""assumedList"": [""Width"", ""Depth"", ""Height""]
}
Rules for ""param_scope"":
- Always put ""All parameters adjustable manually"" as the FIRST item in ""options"".
- Follow it with 3 to 7 concrete parameter names tailored to this specific object (or to the requested updates if editing an existing family), covering both its primary overall sizes and its likely sub-part parameters (thicknesses, offsets, angles, counts, diameters).
- Set ""assumedList"" to the 2 to 4 primary MAIN parameters you recommend as the best default.
- You may include at most 2 additional single-choice questions (""multi"": false, 2-4 options, ""assumed"" set) ONLY if critical geometry facts are unclear.";
        }

        /// <summary>Instructions telling the AI how to structure parameters when Parametric mode is active.</summary>
        public static string ParametricControlInstruction(string paramScope, string mainParams)
        {
            string scope = (paramScope ?? "").Trim().ToLowerInvariant();
            string cleanedMain = (mainParams ?? "").Trim();
            if (scope == "all" || cleanedMain.IndexOf(AllManualOption, System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "\nPARAMETRIC PARAMETER CONTROL — ALL PARAMETERS MANUALLY ADJUSTABLE:\n" +
                       "- The user chose ALL parameters to be manually adjustable by hand.\n" +
                       "- Declare independent, manually editable Instance parameters (\"instance\": true, without formulas locking them; material parameters stay \"instance\": false; built-in Door/Window template parameters stay Type) for EVERY meaningful dimension and feature: " +
                       "overall envelope (Width, Depth, Height) AND sub-component dimensions (frame/panel/wall thicknesses, plinth/base heights, clearances, offsets, collar/hole diameters, spacings, angles, counts), with realistic defaults and safe \"min\"/\"max\" bounds where appropriate.\n" +
                       "- Do NOT create extra size types; include ONLY ONE default type named after the family (unless a Types from Excel table was supplied).\n" +
                       "- Do NOT hardcode sub-component sizes as plain numbers when a user could reasonably adjust them, and use formulas only where strictly needed to keep geometry valid.\n" +
                       "- Avoid over-constraining Revit planes: use primary reference planes + dimensions/equalities for the main envelope, and position sub-parts with parameter expressions (e.g. \"-Width/2 + Frame Width\", \"Base Height\", \"Height - Top Rail\") so FamilyForge generates clean driven planes without double-dimensioning plane chains.";
            }
            if (!string.IsNullOrWhiteSpace(cleanedMain))
            {
                return $"\nPARAMETRIC PARAMETER CONTROL — MAIN PARAMETERS ONLY ({cleanedMain}):\n" +
                       $"- The user selected ONLY these driving main parameters: {cleanedMain} (plus material parameters and any required MEP connector parameters).\n" +
                       "- Set \"instance\": true on ALL dimensional and part parameters (material parameters stay \"instance\": false; Door/Window built-in template parameters Width, Height, Default Sill Height, Frame Width, Frame Projection Int./Ext. stay Type).\n" +
                       $"- Declare every part dimension/offset/thickness as a named Instance parameter related via \"formula\" to the user's chosen main parameters ({cleanedMain}), rather than leaving part sizes as unlabelled numbers. Keep ONLY ONE default type (no extra size types) unless a Types from Excel table was supplied.";
            }
            return "\nPARAMETRIC PARAMETER CONTROL — MAIN PARAMETERS ONLY:\n" +
                   "- Keep primary driving inputs to 2-4 main parameters (such as Width, Depth, Height, or Nominal Diameter / Angle for fittings, plus material parameters).\n" +
                   "- Set \"instance\": true on ALL non-material parameters (except Revit's built-in Door/Window template parameters), relate sub-part parameters via formulas to those main parameters, and keep ONLY ONE default type unless a Types from Excel table was supplied.";
        }

        /// <summary>Ready-made 2D symbols for a family, on request.</summary>
        public const string SymbolSuggestSystem = @"You suggest ready-made 2D plan symbols for a Revit family, the way they appear on drawings and in office legends.
Give 3 to 5 options: the trade's standard symbol for this object first, then its usual variants (for a sprinkler: pendent, upright, sidewall, concealed, dry pendent;
for a socket outlet: single, twin, switched; for a fan coil: ceiling concealed, cassette). Keep each one plain: no text, tags or labels unless the standard symbol has them.
Answer with ONE JSON object only:
{ ""options"": [ { ""name"": ""Pendent"", ""symbols"": [ { ""kind"": ""circle"", ""center"": [0, 0], ""radius"": 2.5 }, { ""kind"": ""line"", ""points"": [[0, 2.5], [0, -2.5]] },
  { ""kind"": ""filled"", ""center"": [0, 0], ""radius"": 2.5, ""angle"": [-90, 90] } ] } ] }
Symbol kinds: line (2 points), polyline (points, closed), rect (center, size), circle (center, radius), arc (center, radius, angle [start, end]),
filled or mask (points, or center + radius + optional angle for a solid circle or pie), text (center, text, height). Degrees: 0 = +x, counter-clockwise.
Numbers only, in mm. Every line at least 1 mm long; no two neighbouring points closer than 1 mm.";

        public static string SymbolSuggestUser(string summary, string description, string asWhat, double[] planMin, double[] planMax, IEnumerable<string> avoid)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Family: " + summary);
            if (!string.IsNullOrWhiteSpace(description)) sb.AppendLine("The user's description: " + description.Trim());
            if (asWhat == "annotation")
                sb.AppendLine("Draw them as a generic annotation: PRINTED size, centred on [0, 0], typically 3-8 mm across, text 2-2.5 mm high.");
            else
                sb.AppendLine($"Draw them at REAL size in the family's plan, which spans x {planMin[0]:0} to {planMax[0]:0} mm and y {planMin[1]:0} to {planMax[1]:0} mm (front = -y); " +
                              "outline edges exactly on that extent so they lock to the reference planes.");
            var list = (avoid ?? Enumerable.Empty<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
            if (list.Count > 0) sb.AppendLine("Already shown, give different ones: " + string.Join(", ", list) + ".");
            return sb.ToString();
        }

        public const string SpecReviewSystem = @"Review a FamilyForge family by inspecting the complete current JSON spec. Any images are original design references.
Check the relevant parameters, formulas and lookup values across types, reference planes and constraints, geometry and arrays, nested family links, and connectors. Use the design request and supplied references to identify intended behavior.
Treat Check and Revit diagnostics as clues. Trace each failure to its JSON definition where supported by the evidence. If the evidence only points to the Revit builder, state that a spec edit may not resolve it. Group repeated symptoms with the same cause.
Return one JSON object only: { ""score"": 0-10, ""good"": [""short strengths""], ""issues"": [""actionable findings""] }.
List at most 10 findings, most important first. Name the JSON field, solid ID, parameter or affected types when possible. Use an empty issues list when no actionable problems are found.";

        public static string SpecReviewUser(string currentJson, string description, IEnumerable<string> diagnostics)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Current family spec JSON:\n" + currentJson);
            if (!string.IsNullOrWhiteSpace(description)) sb.AppendLine("\nOriginal design request:\n" + description.Trim());
            var clues = diagnostics?.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()).Distinct().Take(30).ToList();
            if (clues != null && clues.Count > 0)
                sb.AppendLine("\nCheck and Revit diagnostics:\n" + string.Join("\n", clues.Select(d => "- " + d)));
            return sb.ToString();
        }

        public const string ReviewSystem = @"You check a Revit family against the user's request and reference images, as strictly as a BIM manager would.
Earlier images are the user's references. The last images are renders of the family; their captions say what each one is.
Some renders are side by side: the user's reference on the LEFT, the family from the same view on the RIGHT. Compare them feature by feature.
Check: overall proportions, the count, position, size and shape of every feature (openings, slots, holes, switches, buttons, screws, grilles, handles),
rounded versus sharp corners and bends, which side is the front, and anything in the family that is NOT in the references.
Answer with ONE JSON object only:
{ ""score"": 0-10, ""good"": [""short strengths""],
  ""issues"": [""specific, actionable fixes with sizes in mm, e.g. 'Add the two horizontal slots 7 x 4 mm under each earth slot'""],
  ""requestMet"": true | false | null, ""requestNote"": ""one sentence"" }
requestMet / requestNote: only when a change request is given, say whether the listed changes do what was asked (null otherwise).
At most 10 issues, most important first. Do not invent requirements the user did not ask for. Score 9 or more only when every feature matches.";

        public static string ReviewUser(string description, string specSummary, int renderCount = 1, string changeRequest = null, string changes = null,
            List<string> renderCaptions = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("User request:\n" + (string.IsNullOrWhiteSpace(description) ? "(see references)" : description.Trim()));
            sb.AppendLine("\nFamily summary:\n" + specSummary);
            if (renderCaptions != null && renderCaptions.Count > 0)
            {
                sb.AppendLine($"\nThe last {renderCaptions.Count} image(s) are renders of the family, in this order:");
                for (int i = 0; i < renderCaptions.Count; i++) sb.AppendLine($"{i + 1}. {renderCaptions[i]}");
            }
            else sb.AppendLine($"\nThe last {renderCount} image(s) are renders of the family.");
            if (!string.IsNullOrWhiteSpace(changeRequest))
            {
                sb.AppendLine("\nThe user just asked for this change:\n" + changeRequest.Trim());
                sb.AppendLine("\nWhat changed in the spec:\n" + (string.IsNullOrWhiteSpace(changes) ? "(nothing)" : changes));
            }
            return sb.ToString();
        }
    }
}

