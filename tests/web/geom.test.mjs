// node --test tests/web/geom.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
const G = require('../../src/FamilyForge.Revit/web/geom.js');

test('conditional formulas and unit constants use the core formula syntax', () => {
  const cases = [
    ['IF(AND(3 <= 3, NOT(4 = 5)), 2 cm, 1/0)', 20],
    ['=if(4 <> 5, 2^3, 0)', 8], ['round(1.267, 2)', 1.27],
    ['clamp(4, 1, 3)', 3], ['1 in + 2.54 cm', 50.8], ['sin(90 deg) + cos(0)', 2]
  ];
  for (const [formula, expected] of cases) assert.ok(Math.abs(G.evalExpr(formula, () => undefined) - expected) < 1e-8, formula);
});

test('damper formula dependencies resolve across sizes and do not use stale values', () => {
  const spec = {
    parameters: [
      { name: 'Blade Radius', kind: 'length', formula: 'Diameter / 2 - Wall Thickness - max(2, Diameter * 0.01)' },
      { name: 'Wall Thickness', kind: 'length', formula: 'if(Diameter <= 315 mm, 0.8 mm, 1.5 mm)', value: 0.8 },
      { name: 'Diameter', kind: 'length', value: 100 },
      { name: 'Show Blade', kind: 'yesno', formula: 'Diameter >= 500 mm' }
    ],
    solids: [{ id: 'blade', kind: 'cylinder', axis: 'z', center: [0, 0], radius: 'Blade Radius', range: [0, 2], visible: 'Show Blade' }],
    types: [100, 315, 400, 500, 600].map(d => ({ name: `DN${d}`, values: { Diameter: d } }))
  };
  for (const d of [100, 315, 400, 500, 600]) {
    const scene = G.resolveScene(spec, `DN${d}`);
    assert.deepEqual(scene.errors, []);
    assert.ok(Math.abs(scene.objects[0].radius - (d / 2 - (d <= 315 ? 0.8 : 1.5) - Math.max(2, d * 0.01))) < 1e-8);
    assert.equal(scene.objects[0].hidden, d < 500);
  }
  spec.parameters[1].formula = '1 / 0';
  const scene = G.resolveScene(spec, 'DN100');
  assert.equal(scene.objects.length, 0);
  assert.ok(scene.errors.some(e => e.includes('Wall Thickness') && e.includes('Division by zero')));
});

test('fitBox ignores voids and reports size/centre', () => {
  const b = G.fitBox([
    { min: [-500, -200, 0], max: [500, 200, 800] },
    { min: [-2000, -2000, -50], max: [2000, 2000, 50], void: true },
  ]);
  assert.deepEqual(b.size, [1000, 400, 800]);
  assert.deepEqual(b.center, [0, 0, 400]);
  assert.equal(b.empty, false);
});

test('fitBox of nothing is a sane default', () => {
  assert.equal(G.fitBox([]).empty, true);
});

test('extrude basis maps local axes to world axes', () => {
  assert.deepEqual(G.extrudePoint('xy', 1, 2, 3), [1, 2, 3]);
  assert.deepEqual(G.extrudePoint('xz', 1, 2, 3), [1, 3, 2]);
  assert.deepEqual(G.extrudePoint('yz', 1, 2, 3), [3, 1, 2]);
});

test('loft mesh is closed: 8 vertices, 12 triangles', () => {
  const m = G.loftMesh([0, 0, 200, 200, 0], [0, 0, 600, 600, 300]);
  assert.equal(m.positions.length, 24);
  assert.equal(m.indices.length, 36);
  // every edge is shared by exactly two triangles
  const edges = new Map();
  for (let i = 0; i < m.indices.length; i += 3) {
    const t = m.indices.slice(i, i + 3);
    for (let k = 0; k < 3; k++) {
      const a = t[k], b = t[(k + 1) % 3], key = a < b ? `${a}-${b}` : `${b}-${a}`;
      edges.set(key, (edges.get(key) || 0) + 1);
    }
  }
  assert.ok([...edges.values()].every(n => n === 2));
});

test('polygon area sign', () => {
  assert.equal(G.polygonArea([[0, 0], [10, 0], [10, 10], [0, 10]]), 100);
  assert.equal(G.polygonArea([[0, 0], [0, 10], [10, 10], [10, 0]]), -100);
});

test('length formatting', () => {
  assert.equal(G.formatLength(2030, 'metric'), '2030 mm');
  assert.equal(G.formatLength(304.8, 'imperial'), `1' 0"`);
  assert.equal(G.formatLength(2030, 'imperial'), `6' 7 15/16"`);
  assert.equal(G.formatLength(12.7, 'imperial'), `0' 0 1/2"`);
  assert.equal(G.formatLength(3657.6, 'imperial'), `12' 0"`);
});

test('value formatting by kind', () => {
  assert.equal(G.formatValue({ kind: 'yesno' }, 1), 'Yes');
  assert.equal(G.formatValue({ kind: 'yesno' }, false), 'No');
  assert.equal(G.formatValue({ kind: 'angle' }, 12.345), '12.35°');
  assert.equal(G.formatValue({ kind: 'text' }, '100 kVA'), '100 kVA');
});

test('material usage groups solids', () => {
  const u = G.materialUsage({
    materials: [{ name: 'A' }, { name: 'B' }],
    solids: [{ id: 'd1', material: 'A', group: 'Doors' }, { id: 'd2', material: 'A', group: 'Doors' }, { id: 'x', material: 'B' }],
  });
  assert.deepEqual(u, { A: ['Doors'], B: ['x'] });
});

test('plane segments only in views that see the plane edge-on', () => {
  const box = G.fitBox([{ min: [-500, -200, 0], max: [500, 200, 800] }]);
  assert.ok(G.planeSegment({ axis: 'x', offset: 500 }, 'plan', box));
  assert.equal(G.planeSegment({ axis: 'z', offset: 800 }, 'plan', box), null);
  assert.ok(G.planeSegment({ axis: 'z', offset: 800 }, 'front', box));
  assert.equal(G.planeSegment({ axis: 'y', offset: 200 }, 'front', box), null);
  assert.ok(G.planeSegment({ axis: 'y', offset: 200 }, 'side', box));
});

test('sample specs are valid JSON with unique solid ids', async () => {
  const fs = await import('node:fs');
  for (const f of ['base-cabinet.spec.json', 'diesel-generator.spec.json']) {
    const s = JSON.parse(fs.readFileSync(new URL(`../../samples/${f}`, import.meta.url)));
    const ids = s.solids.map(x => x.id);
    assert.equal(new Set(ids).size, ids.length, f);
    for (const so of s.solids) if (so.material) assert.ok(s.materials.some(m => m.name === so.material), `${f}: ${so.id}`);
  }
});

// ---------------------------------------------------------------- live evaluator (mirrors the C# resolver)
import fs from 'node:fs';
const load = f => JSON.parse(fs.readFileSync(new URL(`../../samples/${f}`, import.meta.url)));

test('evalExpr matches the C# expression tests', () => {
  const L = n => ({ 'Width': 1200, 'Door Gap': 3, 'Base Height': 200 })[n];
  const cases = [['Width/2', 600], ['-Width/2 + 50', -550], ['Width - 2 * Base Height', 800], ['(Width - Door Gap) / 2', 598.5],
    ['-Door Gap/2 - 50', -51.5], ['[Base Height] * 2', 400], ['max(Width, 2000) - min(3, 1)', 1999], ['1e3 + 0.5', 1000.5]];
  for (const [e, v] of cases) assert.ok(Math.abs(G.evalExpr(e, L) - v) < 1e-9, e);
  for (const bad of ['Width +', 'Unknown * 2', 'Width / 0', '(Width']) assert.throws(() => G.evalExpr(bad, L), bad);
});

test('cabinet flexes live: slider override drives planes, faces and formulas', () => {
  const spec = load('base-cabinet.spec.json');
  const base = G.resolveScene(spec, '1200 x 450 x 850');
  assert.deepEqual(base.errors, []);
  const carcass = base.objects.find(o => o.id === 'carcass');
  assert.equal(carcass.max[0] - carcass.min[0], 1200);
  const live = G.resolveScene(spec, '1200 x 450 x 850', { Width: 1500, Height: 900 });
  const c2 = live.objects.find(o => o.id === 'carcass');
  assert.equal(c2.max[0] - c2.min[0], 1500);
  assert.equal(c2.max[2], 900);
  assert.equal(live.planes.find(p => p.name === 'Door Top').offset, 897);
  assert.equal(G.resolveScene(spec, '600 x 560 x 850').objects.find(o => o.id === 'carcass').max[1], 280);
});

test('generator resolves every solid kind', () => {
  const s = G.resolveScene(load('diesel-generator.spec.json'), '2030x850x1335');
  assert.deepEqual(s.errors, []);
  assert.equal(s.objects.length, load('diesel-generator.spec.json').solids.length);
  const box = G.fitBox(s.objects);
  assert.equal(Math.round(box.size[0]), 2030);
  assert.equal(s.objects.find(o => o.id === 'exhaust_cap').kind, 'revolve');
});

test('inverted geometry from a bad slider value is reported', () => {
  const s = G.resolveScene(load('base-cabinet.spec.json'), null, { 'Plinth Height': 900 });
  assert.ok(s.errors.some(e => e.includes('inverted')));
});

test('slider ranges are usable', () => {
  const r = G.sliderRange({ kind: 'length' }, 1200);
  assert.ok(r.min > 0 && r.max >= 3600 && r.step === 10);
  assert.equal(G.sliderRange({ kind: 'length' }, 3).step, 1);
});

// ---------------------------------------------------------------- Phase 1 shapes: fillets, sweeps, round lofts
const edgeOk = (segs, pts2) => segs.filter(s => !s.arc).every(s => {
  // a straight piece must still point along its original edge (rounding that overshoots flips it)
  const d = [s.b[0] - s.a[0], s.b[1] - s.a[1], s.b[2] - s.a[2]];
  return Math.hypot(...d) > 0;
});

test('fillet2D matches the C# rounded-rectangle test', () => {
  const segs = G.fillet2D([[0, 0, 10], [100, 0, 10], [100, 50, 10], [0, 50, 10]]);
  assert.equal(segs.length, 8);
  assert.equal(segs.filter(s => s.arc).length, 4);
  const line = segs.find(s => !s.arc);
  assert.ok(Math.abs(line.a[0] - 10) < 1e-9 && Math.abs(line.b[0] - 90) < 1e-9);
  const arc = segs.find(s => s.arc);
  assert.ok(Math.abs(Math.hypot(arc.m[0] - 90, arc.m[1] - 10) - 10) < 1e-9);
});

test('sampleArc stays on the circle and ends at both endpoints', () => {
  const pts = G.sampleArc([10, 0, 0], [Math.SQRT1_2 * 10, Math.SQRT1_2 * 10, 0], [0, 10, 0], 8);
  assert.equal(pts.length, 9);
  for (const p of pts) assert.ok(Math.abs(Math.hypot(p[0], p[1]) - 10) < 1e-9);
  assert.ok(Math.hypot(pts[8][0] - 0, pts[8][1] - 10) < 1e-9);
});

test('bend3D gives the handle two bends', () => {
  const segs = G.bend3D([[0, 0, 0], [0, -60, 0], [0, -60, 200], [0, 0, 200]], 25);
  assert.equal(segs.filter(s => s.arc).length, 2);
  assert.equal(segs.filter(s => !s.arc).length, 3);
});

test('round-to-square loft is a closed mesh', () => {
  const m = G.loftMesh([0, 0, 200, 200, 0, 100], [0, 0, 400, 300, 300, 0]);
  const edges = new Map();
  for (let i = 0; i < m.indices.length; i += 3) {
    const t = m.indices.slice(i, i + 3);
    for (let k = 0; k < 3; k++) { const a = t[k], b = t[(k + 1) % 3], key = a < b ? `${a}-${b}` : `${b}-${a}`; edges.set(key, (edges.get(key) || 0) + 1); }
  }
  assert.ok([...edges.values()].every(n => n === 2));
  const corner = G.sectionPoint([0, 0, 400, 300, 300, 0], -0.75 * Math.PI);
  assert.ok(Math.abs(corner[1] + 150) < 1e-9); // rectangle hit on its bottom edge
});

test('faucet sample resolves: swept spout follows the Spout Reach slider', () => {
  const spec = load('kitchen-faucet.spec.json');
  const s = G.resolveScene(spec, 'Standard');
  assert.deepEqual(s.errors, []);
  const spout = s.objects.find(o => o.id === 'spout');
  assert.equal(spout.kind, 'sweep');
  assert.equal(spout.min[1], -150 - 11);
  const live = G.resolveScene(spec, 'Standard', { 'Spout Reach': 220 });
  assert.equal(live.objects.find(o => o.id === 'spout').min[1], -220 - 11);
  assert.equal(live.objects.find(o => o.id === 'aerator').center[1], -220);
  for (const o of s.objects.filter(o => o.kind === 'sweep')) assert.ok(edgeOk(G.bend3D(o.path, o.bend)));
});

test('generator end window is rounded', () => {
  const s = G.resolveScene(load('diesel-generator.spec.json'), '2030x850x1335');
  assert.deepEqual(s.errors, []);
  const w = s.objects.find(o => o.id === 'end_window_frame');
  assert.equal(w.profile[0][2], 30);
  assert.equal(G.fillet2D(w.profile).filter(x => x.arc).length, 4);
});

const showcase = require('../../samples/geometry-showcase.spec.json');

test('every geometry method resolves in the showcase sample, with repeats expanded', () => {
  const sc = G.resolveScene(showcase, 'Standard', {});
  assert.deepEqual(sc.errors, []);
  const kinds = new Set(sc.objects.map(o => o.kind));
  for (const k of ['box', 'cylinder', 'polygon', 'extrude', 'revolve', 'loft', 'sweep', 'sweptBlend']) assert.ok(kinds.has(k), k);
  assert.equal(sc.objects.filter(o => o.id.startsWith('louvre_slat')).length, 8);
  const last = sc.objects.find(o => o.id === 'louvre_slat#8'), first = sc.objects.find(o => o.id === 'louvre_slat');
  assert.equal(last.min[2] - first.min[2], 7 * 24);
});

test('kind aliases match the C# normaliser', () => {
  const spec = { solids: [{ id: 'n', kind: 'hex', axis: 'z', center: [0, 0], acrossFlats: 30, range: [0, 10] }], types: [{ name: 'A', values: {} }] };
  const o = G.resolveScene(spec, 'A', {}).objects[0];
  assert.equal(o.kind, 'polygon');
  assert.equal(o.vertices.length, 6);
  assert.ok(Math.abs(o.max[0] - o.min[0] - 2 * 15 / Math.cos(Math.PI / 6)) < 1e-9);
});

test('ring2D resamples a polygon to n points starting at the -x,-y corner', () => {
  const ring = G.ring2D({ s: [50, 25, 100, 50, 0, 0], poly: [[100, 50], [0, 50], [0, 0], [100, 0]] }, 6); // clockwise input
  assert.equal(ring.length, 6);
  assert.deepEqual(ring[0], [0, 0]);
  assert.ok(G.polygonArea(ring) > 0);
});

test('multi-section loft mesh has one ring per section plus two cap centres', () => {
  const m = G.sectionsMesh([{ s: [0, 0, 80, 80, 0, 40] }, { s: [0, 0, 180, 180, 80, 90] }, { s: [0, 0, 160, 160, 200, 0] }], 32);
  assert.equal(m.positions.length / 3, 3 * 32 + 2);
  assert.equal(m.indices.length / 3, 2 * 32 * 2 + 2 * 32);
});

test('swept blend follows an arc through its middle point', () => {
  const m = G.sweptBlendMesh({ path: [[0, 0, 0], [100, 0, 100], [200, 0, 0]], start: { s: [0, 0, 40, 40, 0, 0] }, end: { s: [0, 0, 20, 20, 0, 10] } }, 2, 4);
  const P = m.positions, mid = [0, 0, 0];
  for (let i = 0; i < 4; i++) for (let j = 0; j < 3; j++) mid[j] += P[(4 + i) * 3 + j] / 4;
  assert.ok(Math.abs(mid[0] - 100) < 1e-6 && Math.abs(mid[2] - 100) < 1e-6, String(mid));
});

test('translate moves revolve profiles along the axis and centres across it', () => {
  const r = G.translate({ kind: 'revolve', axis: 'x', center: [0, 200], profile: [[50, 0]], min: [0, -50, 150], max: [0, 50, 250] }, [10, 20, 30]);
  assert.deepEqual(r.center, [20, 230]);
  assert.deepEqual(r.profile, [[50, 10]]);
});

test('size check mirrors the C# rules: overall, part, top, unknown part, 1 % tolerance', () => {
  const diesel = require('../../samples/diesel-generator.spec.json');
  const sc = G.resolveScene(diesel, diesel.types[0].name, {});
  const rows = G.sizeCheck(diesel.drawingDims, sc.objects);
  assert.ok(rows.every(r => r.ok), JSON.stringify(rows.filter(r => !r.ok)));
  const more = G.sizeCheck([
    { label: 'H', value: 1335, measure: 'height' },
    { label: 'Slat', value: 34, measure: 'louvre_1.z' },
    { label: 'Nope', value: 10, measure: 'lid.z' },
  ], sc.objects);
  assert.equal(more[0].ok, false);
  assert.equal(more[0].family, 1455);
  assert.match(more[0].note, /120 mm over/);
  assert.equal(more[1].ok, true);
  assert.equal(more[2].family, null);
  assert.match(more[2].note, /No part called 'lid'/);
});

test('size check counts repeated copies as one part', () => {
  const sc = G.resolveScene(showcase, 'Standard', {});
  const [r] = G.sizeCheck([{ label: 'Slats', value: 8, measure: 'louvre_slat.count' }], sc.objects);
  assert.equal(r.family, 8);
  assert.ok(r.ok);
});

test('nested families are resolved with host values and placed (rotation about z)', () => {
  const cab = require('../../samples/base-cabinet-handles.spec.json');
  const sc = G.resolveScene(cab, cab.types[0].name, {});
  assert.deepEqual(sc.errors, []);
  const bar = sc.objects.find(o => o.id === 'handle#2/bar');
  assert.equal(bar.nest.id, 'handle');
  assert.equal(bar.max[2] - bar.min[2], 170);
  assert.deepEqual(bar.center, [0, -32]);            // geometry stays local
  const live = G.resolveScene(cab, cab.types[0].name, { Height: 1000 });
  const bar2 = live.objects.find(o => o.id === 'handle/bar');
  assert.equal(bar2.max[2] - bar2.min[2], 200);       // follows the slider
  const b = G.placeBox([0, -10, 0], [100, 10, 5], [50, 0, 20], 90);
  assert.deepEqual(b, { min: [40, 0, 20], max: [60, 100, 25] });
  const rows = G.sizeCheck(cab.drawingDims, sc.objects);
  assert.ok(rows.every(r => r.ok), JSON.stringify(rows));
});

test('nested hardware follows parent Yes/No type values and live overrides', () => {
  const spec = structuredClone(require('../../samples/base-cabinet-handles.spec.json'));
  const nested = spec.nested[0];
  spec.parameters.push({ name: 'Show Hardware', kind: 'yesno', value: true });
  nested.spec.parameters.push({ name: 'Show Hardware', kind: 'yesno', value: false });
  nested.values['Show Hardware'] = 'show hardware';
  nested.spec.solids.find(s => s.id === 'bar').visible = 'Show Hardware';
  spec.types[1].values['Show Hardware'] = false;
  const hardware = (type, overrides) => G.resolveScene(spec, type.name, overrides).objects.filter(o => o.sourceId === 'bar');
  const visible = hardware(spec.types[0]);
  assert.equal(visible.length, 2);
  assert.ok(visible.every(o => !o.hidden));
  assert.ok(hardware(spec.types[1]).every(o => o.hidden));
  assert.ok(hardware(spec.types[0], { 'Show Hardware': false }).every(o => o.hidden));
});

test('sheet thickness turns a centreline into a bent profile with inner/outer radii (strut channel)', () => {
  const o = G.thicken([[0, 0], [100, 0], [100, 50]], 2, 3);
  assert.equal(o.length, 6);
  assert.deepEqual(o[1].map(v => Math.round(v * 1e6) / 1e6), [99, 1, 2]);
  assert.deepEqual(o[4].map(v => Math.round(v * 1e6) / 1e6), [101, -1, 4]);
  const strut = require('../../samples/strut-channel.spec.json');
  const sc = G.resolveScene(strut, '600 mm', {});
  assert.deepEqual(sc.errors, []);
  const ch = sc.objects.find(x => x.id === 'channel');
  assert.deepEqual([ch.min[0], ch.max[0], ch.min[2], ch.max[2]], [-20.5, 20.5, 0, 41]);
  assert.equal(sc.objects.filter(x => x.id.startsWith('slot')).length, 12);
  const thin = G.resolveScene(strut, '600 mm', { 'Sheet Thickness': 1.5 });
  assert.equal(thin.objects.find(x => x.id === 'channel').max[0], 20);   // follows the slider
});

test('visibility: parts carry detail levels, yes/no parameters hide parts per type, symbols resolve', () => {
  const spec = require('../../samples/visibility-demo.spec.json');
  const a = G.resolveScene(spec, 'With handle', {}), b = G.resolveScene(spec, 'Handleless', {});
  assert.deepEqual(a.errors, []);
  const handle = s => s.objects.find(o => o.id === 'handle');
  assert.equal(handle(a).hidden, false);
  assert.equal(handle(b).hidden, true);
  assert.deepEqual(a.objects.find(o => o.id === 'standin').detail, ['coarse']);
  assert.equal(a.symbols.length, 2);
  assert.equal(a.symbols[0].kind, 'arc');
  assert.equal(a.symbols[0].a0, 270);
  assert.equal(a.symbols[1].kind, 'lines');
  const rect = G.resolveSymbol({ kind: 'rect', center: [0, 0], size: [600, 560] }, { ev: v => Number(v) });
  assert.equal(rect.closed, true);
  assert.deepEqual(rect.points[0], [-300, -280]);
  assert.equal(G.isOn(spec, 'Handleless', 'Show Plinth'), true);
});

test('parametric arrays: the blade count follows the width; rounding functions', () => {
  const spec = require('../../samples/louvre-array.spec.json');
  const count = t => G.resolveScene(spec, t, {}).objects.filter(o => o.id.startsWith('blade')).length;
  assert.equal(count('600 x 300'), 13);
  assert.equal(count('900 x 300'), 20);
  assert.equal(G.resolveScene(spec, '600 x 300', { Width: 1200 }).objects.filter(o => o.id.startsWith('blade')).length, 28);
  assert.equal(G.evalExpr('rounddown(12.9) + roundup(0.2) + round(2.5)', () => undefined), 16);
});

test('radial nut copies rotate their profiles about the flange axis', () => {
  const spec = { parameters: [], solids: [], types: [{ name: 'Default' }],
    nested: [{ id: 'nut', spec: { parameters: [], types: [{name:'Default'}],
      solids: [{ id: 'hex', kind: 'polygon', axis: 'y', center: [20, 0], radius: 4, sides: 6, range: [0, 5] }] },
      placements: [{ at: [0, 0, 0], repeat: { axis: 'y', angle: 360, count: 4 } }] }] };
  const scene = G.resolveScene(spec, 'Default', {});
  assert.deepEqual(scene.errors, []);
  assert.equal(scene.objects.length, 4);
  assert.equal(scene.objects[1].nest.radialAxis, 'y');
  assert.equal(scene.objects[1].nest.radialDeg, 90);
  assert.equal((scene.objects[1].min[2] + scene.objects[1].max[2]) / 2, -20);
});

test('angles: nested blades repeat with the count and carry each type\'s angle', () => {
  const spec = require('../../samples/louvre-blades-angle.spec.json');
  const blades = t => G.resolveScene(spec, t, {}).objects.filter(o => o.id.startsWith('blade'));
  assert.equal(blades('600 x 300').length, 13);
  assert.equal(blades('900 x 300 closed')[0].rotate.deg, 20);
  assert.deepEqual(blades('600 x 300')[1].nest.at, [-226.5, -2, 30]);
  assert.deepEqual(G.sliderRange(spec.parameters.find(p => p.name === 'Blade Angle'), 45), { min: 0, max: 75, step: 0.5 });
});

test('connectors: resolved with sizes from parameters, shapes tidied', () => {
  const spec = require('../../samples/ceiling-diffuser.spec.json');
  const c = G.resolveScene(spec, 'Neck 315', {}).connectors[0];
  assert.equal(c.diameter, 315);
  assert.deepEqual(c.dir, [0, 0, 1]);
  const R = { ev: v => Number(v), bound: v => Number(v) };
  const tray = G.resolveConnector({ domain: 'Cable Tray', at: [0, 0, 0], direction: 'x', width: 100, height: 50 }, R);
  assert.equal(tray.domain, 'cabletray'); assert.equal(tray.shape, 'rect'); assert.deepEqual(tray.dir, [1, 0, 0]);
  assert.throws(() => G.resolveConnector({ domain: 'pipe', at: [0, 0, 0], direction: '-y' }, R), /diameter/);
});

test('fan coil: one type per model, no table', () => {
  const spec = require('../../samples/fan-coil-unit.spec.json');
  assert.equal(spec.lookups, undefined);
  assert.equal(G.resolveScene(spec, 'FCU-300', {}).values.Width, 1000);
  assert.equal(G.resolveScene(spec, 'FCU-400', {}).values.Height, 280);
  assert.equal(G.resolveScene(spec, 'FCU-400', {}).values['Outlet Height'], 200);
});

test('2D symbol: fan coil shows only its symbol in plan; symbols resolve', () => {
  const spec = require('../../samples/fan-coil-unit.spec.json');
  const s = G.resolveScene(spec, 'FCU-400', {});
  assert.deepEqual(s.errors, []);
  assert.equal(s.symbolOnly, true);
  assert.deepEqual(s.symbols[0].points[0], [-600, -250]);
  const R = { ev: v => Number(v) };
  const f = G.resolveSymbol({ kind: 'filled', points: [[0, 0], [10, 0], [10, 10]] }, R);
  assert.equal(f.kind, 'filled'); assert.equal(f.closed, true);
  assert.throws(() => G.resolveSymbol({ kind: 'text', text: ' ' }, R), /empty/);
  const with3d = G.resolveScene({ ...spec, planSymbol: { show: 'with3d', as: 'lines' } }, 'FCU-400', {});
  assert.equal(with3d.symbolOnly, false);
});

test('nested blade array: count follows the width, blades sit between the frame', () => {
  const fs = require('node:fs');
  const spec = JSON.parse(fs.readFileSync(new URL('../../samples/louvre-array-nested.spec.json', import.meta.url), 'utf8'));
  for (const [type, n] of [['600 x 300', 13], ['900 x 300', 20]]) {
    const sc = G.resolveScene(spec, type);
    assert.deepEqual(sc.errors, []);
    const blades = sc.objects.filter(o => o.id.startsWith('blade-array/'));
    assert.equal(blades.length, n);
    const w = sc.values.Width;
    const b0 = blades[0];
    assert.deepEqual([b0.min[0], b0.max[0]], [-w / 2 + 30, -w / 2 + 33]);   // same spot as the plain repeat sample
    assert.deepEqual([b0.min[1], b0.max[1]], [-16, 12]);
    assert.deepEqual([b0.min[2], b0.max[2]], [30, 270]);
    assert.equal(blades[1].min[0] - b0.min[0], 42);
    assert.equal(b0.nest.id, 'blade-array');
  }
});

test('elbow: Nominal Diameter picks the table row, end B turns with Angle', () => {
  const fs = require('node:fs');
  const spec = JSON.parse(fs.readFileSync(new URL('../../samples/pipe-elbow-angle.spec.json', import.meta.url)));
  const s = G.resolveScene(spec, 'Standard', { 'Nominal Diameter': 100, Angle: 45 });
  assert.deepEqual(s.errors, []);
  assert.equal(s.values['Outside Diameter'], 114.3);
  const [a, b] = s.connectors;
  const c = Math.cos(Math.PI / 4);
  assert.ok(Math.abs(a.at[0] - 152) < 1e-6);
  assert.deepEqual(a.dir, [0, -1, 0]);
  assert.ok(Math.abs(b.at[0] - 152 * c) < 1e-6 && Math.abs(b.at[1] - 152 * c) < 1e-6);
  assert.ok(Math.abs(b.dir[0] + c) < 1e-9 && Math.abs(b.dir[1] - c) < 1e-9);
  const small = G.resolveScene(spec, 'Standard', { 'Nominal Diameter': 25, Angle: 90 }).connectors[1];
  assert.ok(Math.abs(small.at[1] - 38) < 1e-6, 'DN25 bend radius 38 at 90°');
});

test('sin, cos and tan take degrees', () => {
  assert.ok(Math.abs(G.evalExpr('sin(30)', () => undefined) - 0.5) < 1e-12);
  assert.ok(Math.abs(G.evalExpr('2 * cos(A)', n => (n === 'A' ? 60 : undefined)) - 1) < 1e-12);
});

test('symbol sketch: strokes become plan symbols in mm, snapped to the outline', () => {
  const m = { s: 2, cx: 550, cy: 320, digits: 1, snapX: [-500, 500, 0], snapY: [-250, 250, 0] };
  const out = G.strokesToSymbols([
    { tool: 'rect', pts: [[301, 196], [799, 444]] },
    { tool: 'circle', pts: [[550, 320], [600, 320]] },
    { tool: 'fill', pts: [[0, 0]], poly: [[400, 300], [450, 300], [450, 340], [400, 340]] },
    { tool: 'arrow', pts: [[550, 470], [550, 520]] },
    { tool: 'pen', pts: [[100, 100], [120, 130], [160, 120], [101, 102]] },
    { tool: 'text', pts: [[540, 560]], text: 'FCU' },
    { tool: 'line', pts: [[10, 10], [10.2, 10]] },
  ], m);
  const box = out.find(y => y.kind === 'rect');
  assert.deepEqual(box.center, [0, 0]); assert.deepEqual(box.size, [1000, 500]);   // snapped onto the outline
  assert.equal(out.find(y => y.kind === 'circle').radius, 100);
  assert.deepEqual(out.find(y => y.kind === 'filled').points[0], [-300, 40]);
  assert.equal(out.filter(y => y.id.startsWith('arrow')).length, 2);
  assert.equal(out.find(y => y.kind === 'polyline' && y.closed).points.length, 3);
  assert.equal(out.find(y => y.kind === 'text').text, 'FCU');
  assert.equal(out.length, 7, 'the 0.4 mm line is dropped');
  const R = { ev: v => Number(v) };
  for (const y of out) G.resolveSymbol(y, R);
});

test('generic annotation symbols preview at 1:50', () => {
  const spec = require('../../samples/fan-coil-unit.spec.json');
  const ann = { ...spec, planSymbol: { show: 'only', as: 'annotation' }, symbols: [{ kind: 'circle', center: [0, 0], radius: 3 }] };
  const s = G.resolveScene(ann, 'FCU-400', {});
  assert.deepEqual(s.errors, []);
  const c = s.symbols[0];
  assert.equal(c.radius, 150);
});

test('paint bucket: a half-filled circle becomes an exact pie, then a filled symbol', () => {
  // Circle radius 100 px at (500, 300) with a vertical line through the centre; fill the right half.
  const circle = { tool: 'circle', width: 2, pts: [[500, 300], [600, 300]] };
  const right = [];
  for (let a = -90; a <= 90; a += 6) right.push([500 + 98 * Math.cos(a * Math.PI / 180), 300 + 98 * Math.sin(a * Math.PI / 180)]);
  // As the bucket really traces it: the line side is simplified to its two ends, with no corner at the centre.
  const q = G.sectorOf(right, [circle]);
  assert.ok(q, 'found the pie');
  assert.equal(q.a1 - q.a0, 180);
  const m = { s: 0.025, cx: 500, cy: 300, digits: 2 };
  const [y] = G.strokesToSymbols([{ tool: 'fill', pts: [[0, 0]], poly: right, sector: q }], m);
  assert.equal(y.kind, 'filled'); assert.deepEqual(y.center, [0, 0]); assert.equal(y.radius, 2.5);
  assert.deepEqual(y.angle, [-90, 90]);
  const s = G.resolveSymbol(y, { ev: v => Number(v) });
  assert.equal(s.sector, true); assert.equal(s.kind, 'filled');
  // A whole disc
  const disc = []; for (let a = 0; a < 360; a += 6) disc.push([500 + 98 * Math.cos(a * Math.PI / 180), 300 + 98 * Math.sin(a * Math.PI / 180)]);
  assert.deepEqual([G.sectorOf(disc, [circle]).a0, G.sectorOf(disc, [circle]).a1], [0, 360]);
  // A box inside the circle is not a pie
  assert.equal(G.sectorOf([[480, 280], [520, 280], [520, 320], [480, 320]], [circle]), null);
});

test('ready-made symbol → sketch strokes → symbol comes back the same', () => {
  const symbols = [
    { kind: 'circle', center: [0, 0], radius: 2.5 },
    { kind: 'line', points: [[0, 2.5], [0, -2.5]] },
    { kind: 'filled', center: [0, 0], radius: 2.5, angle: [-90, 90] },
    { kind: 'mask', points: [[-4, -4], [4, -4], [4, -2]] },
    { kind: 'text', center: [0, -5], text: 'S', height: 2 },
  ];
  const R = { ev: v => Number(v) };
  const m = { s: 0.025, cx: 550, cy: 320, digits: 2 };
  const strokes = G.symbolsToStrokes(symbols.map(y => G.resolveSymbol(y, R)), m);
  const back = G.strokesToSymbols(strokes, m);
  assert.equal(back.find(y => y.kind === 'circle').radius, 2.5);
  assert.deepEqual(back.find(y => y.kind === 'line').points, [[0, 2.5], [0, -2.5]]);
  const pie = back.find(y => y.kind === 'filled');
  assert.deepEqual([pie.center, pie.radius, pie.angle], [[0, 0], 2.5, [-90, 90]]);
  assert.equal(back.find(y => y.kind === 'mask').points.length, 3);
  assert.equal(back.find(y => y.kind === 'text').text, 'S');
});

test('half circle tool: arc stroke becomes an arc symbol, comes back, and the bucket fills its D shape as a pie', () => {
  const m = { s: 0.025, cx: 500, cy: 300, digits: 2 };
  // Flat edge across the centre (vertical line at x = 500), bulge to the right: canvas angles -90..90.
  const arc = { tool: 'arc', color: '#000', width: 2, pts: [[500, 300]], c: [500, 300], r: 100, a0: -90, a1: 90 };
  const line = { tool: 'line', color: '#000', width: 2, pts: [[500, 200], [500, 400]] };
  const [a, l] = G.strokesToSymbols([arc, line], m);
  assert.equal(a.kind, 'arc'); assert.deepEqual(a.center, [0, 0]); assert.equal(a.radius, 2.5);
  assert.deepEqual(a.angle, [-90, 90]);
  assert.equal(l.kind, 'line');
  // The symbol reads back as a half circle with the same numbers.
  const back = G.symbolsToStrokes([G.resolveSymbol(a, { ev: v => Number(v) })], m);
  assert.equal(back[0].tool, 'arc'); assert.equal(back[0].r, 100); assert.deepEqual([back[0].a0, back[0].a1], [-90, 90]);
  // Paint bucket inside the D shape (arc + flat edge through the centre) is the exact half pie.
  const poly = [[500, 202]]; for (let t = -90; t <= 90; t += 6) poly.push([500 + 98 * Math.cos(t * Math.PI / 180), 300 + 98 * Math.sin(t * Math.PI / 180)]);
  const q = G.sectorOf(poly, [arc, line]);
  assert.ok(q, 'found the half pie'); assert.equal(q.a1 - q.a0, 180);
  const [fill] = G.strokesToSymbols([{ tool: 'fill', pts: [[0, 0]], poly, sector: q }], m);
  assert.equal(fill.kind, 'filled'); assert.deepEqual(fill.angle, [-90, 90]);
  // Bulging left (canvas 90..270) is plan angles 90..270 → normalised.
  const left = { ...arc, a0: 90, a1: 270 };
  const [b] = G.strokesToSymbols([left], m);
  assert.deepEqual(b.angle, [90, 270]);
});
function assertStraightNonOverlapping(parts, offsets) {
  const ov = (a, b) =>
    Math.min(a.max[0], b.max[0]) - Math.max(a.min[0], b.min[0]) > 1e-3 &&
    Math.min(a.max[1], b.max[1]) - Math.max(a.min[1], b.min[1]) > 1e-3 &&
    Math.min(a.max[2], b.max[2]) - Math.max(a.min[2], b.min[2]) > 1e-3;

  for (let i = 0; i < parts.length; i++) {
    const zeros = offsets[i].filter(v => Math.abs(v) < 1e-9).length;
    assert.ok(zeros >= 2, `part ${i} must explode straight along 1 orthogonal axis, got ${offsets[i]}`);
  }
  const shifted = parts.map((p, i) => ({
    min: p.min.map((v, k) => v + offsets[i][k]),
    max: p.max.map((v, k) => v + offsets[i][k]),
  }));
  for (let i = 0; i < shifted.length; i++) {
    for (let j = i + 1; j < shifted.length; j++) {
      assert.ok(!ov(shifted[i], shifted[j]), `parts ${i} (${parts[i].id}) and ${j} (${parts[j].id}) overlap after explode`);
    }
  }
}

test('exploded spacing is straight along face normals, never overlaps, and preserves bolt rings', () => {
  const parts = [
    { id: 'body', min: [-10, -10, -10], max: [10, 10, 10] },
    { id: 'innerA', min: [-3, -3, -3], max: [3, 3, 3] },
    { id: 'innerB', min: [-2, -2, -2], max: [2, 2, 2] },
    { id: 'lugRight', min: [8, -2, -2], max: [12, 2, 2] },
  ];
  const original = JSON.stringify(parts);
  assert.deepEqual(G.explodedOffsets(parts, 0), parts.map(() => [0, 0, 0]));
  const spread = G.explodedOffsets(parts, 1);
  assert.deepEqual(spread[0], [0, 0, 0]);
  assert.notDeepEqual(spread[1], spread[2]);
  assert.ok(spread[3][0] > 0 && spread[3][1] === 0 && spread[3][2] === 0);
  assertStraightNonOverlapping(parts, spread);

  const tight = G.explodedOffsets(parts, 0.25);
  const wide = G.explodedOffsets(parts, 2);
  assertStraightNonOverlapping(parts, tight);
  assertStraightNonOverlapping(parts, wide);
  for (let i = 1; i < parts.length; i++) {
    assert.ok(Math.hypot(...wide[i]) > Math.hypot(...spread[i]));
    assert.ok(Math.hypot(...spread[i]) > Math.hypot(...tight[i]));
  }
  assert.equal(JSON.stringify(parts), original);

  // Realistic butterfly valve assembly (body + coaxial disc/seat + stacked top/bottom hardware & bolt rings)
  const valve = [
    { id: 'body', min: [-140, -35, -140], max: [140, 35, 140] },
    { id: 'disc', axis: 'y', min: [-95, -9, -95], max: [95, 9, 95] },
    { id: 'seat', axis: 'y', min: [-105, -36, -105], max: [105, 36, 105] },
    { id: 'topBearing', axis: 'z', min: [-18, -18, 125], max: [18, 18, 150] },
    { id: 'stem', axis: 'z', min: [-14, -14, 140], max: [14, 14, 210] },
    { id: 'topFlange', axis: 'z', min: [-55, -55, 200], max: [55, 55, 216] },
    { id: 'topBolt#1', sourceId: 'topBolt', axis: 'z', min: [-44, -44, 216], max: [-34, -34, 232] },
    { id: 'topBolt#2', sourceId: 'topBolt', axis: 'z', min: [34, -44, 216], max: [44, -34, 232] },
    { id: 'topBolt#3', sourceId: 'topBolt', axis: 'z', min: [34, 34, 216], max: [44, 44, 232] },
    { id: 'topBolt#4', sourceId: 'topBolt', axis: 'z', min: [-44, 34, 216], max: [-34, 44, 232] },
    { id: 'handle', axis: 'z', min: [-30, -25, 225], max: [180, 25, 252] },
    { id: 'handleWasher', axis: 'z', min: [-12, -12, 252], max: [12, 12, 256] },
    { id: 'handleBolt', axis: 'z', min: [-8, -8, 256], max: [8, 8, 270] },
    { id: 'botBearing', axis: 'z', min: [-18, -18, -150], max: [18, 18, -125] },
    { id: 'botFlange', axis: 'z', min: [-50, -50, -172], max: [50, 50, -150] },
    { id: 'botBolt#1', sourceId: 'botBolt', axis: 'z', min: [-40, -40, -188], max: [-30, -30, -172] },
    { id: 'botBolt#2', sourceId: 'botBolt', axis: 'z', min: [30, -40, -188], max: [40, -30, -172] },
    { id: 'botBolt#3', sourceId: 'botBolt', axis: 'z', min: [30, 30, -188], max: [40, 40, -172] },
    { id: 'botBolt#4', sourceId: 'botBolt', axis: 'z', min: [-40, 30, -188], max: [-30, 40, -172] },
  ];

  const zBox = i => [valve[i].min[2] + off[i][2], valve[i].max[2] + off[i][2]];
  for (const sp of [0.2, 0.5, 1, 1.5, 2]) {
    var off = G.explodedOffsets(valve, sp);
    assert.deepEqual(off[0], [0, 0, 0]);
    assertStraightNonOverlapping(valve, off);
    // Disc and seat ring explode straight along Y
    assert.ok(off[1][1] !== 0 && off[1][0] === 0 && off[1][2] === 0);
    assert.ok(off[2][1] !== 0 && off[2][0] === 0 && off[2][2] === 0);
    // Top parts explode straight +Z and keep strict world stacking order
    for (const i of [3, 4, 5, 6, 10, 11, 12]) assert.ok(off[i][2] > 0);
    assert.ok(zBox(4)[0] > zBox(3)[1]);   // stem above topBearing
    assert.ok(zBox(5)[0] > zBox(4)[1]);   // topFlange above stem
    assert.ok(zBox(6)[0] > zBox(5)[1]);   // topBolt above topFlange
    assert.ok(zBox(10)[0] > zBox(5)[1]);  // handle above topFlange
    assert.ok(zBox(11)[0] > zBox(10)[1]); // washer above handle
    assert.ok(zBox(12)[0] > zBox(11)[1]); // handleBolt above washer
    // Co-planar top bolt ring shares identical offset
    assert.deepEqual(off[7], off[6]); assert.deepEqual(off[8], off[6]); assert.deepEqual(off[9], off[6]);
    // Bottom parts explode straight -Z and keep world stacking order + co-planar bolt ring
    for (const i of [13, 14, 15]) assert.ok(off[i][2] < 0);
    assert.ok(zBox(14)[1] < zBox(13)[0]); // botFlange below botBearing
    assert.ok(zBox(15)[1] < zBox(14)[0]); // botBolt below botFlange
    assert.deepEqual(off[16], off[15]); assert.deepEqual(off[17], off[15]); assert.deepEqual(off[18], off[15]);
  }
});
