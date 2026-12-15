import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import vm from 'node:vm';
import * as templateReview from '../../src/FamilyForge.Revit/web/template-review.mjs';

const require = createRequire(import.meta.url);
const geom = require('../../src/FamilyForge.Revit/web/geom.js');
const appSource = readFileSync(new URL('../../src/FamilyForge.Revit/web/app.js', import.meta.url), 'utf8')
  .replace(/^import .* from ['"]\.\/(preview\.js|template-review\.mjs)['"];\r?$/gm, '');

function element(value = '') {
  const classes = new Set();
  return {
    value,
    textContent: '',
    checked: false,
    disabled: false,
    dataset: {},
    style: { setProperty() {} },
    validity: { valid: true },
    classList: {
      contains: name => classes.has(name),
      add: name => classes.add(name),
      remove: name => classes.delete(name),
      toggle(name, active = !classes.has(name)) {
        if (active) classes.add(name); else classes.delete(name);
        return active;
      },
    },
    options: [{}, {}],
    add(option) { this.options.push(option); },
    replaceChildren(...children) { this.options = children; },
    addEventListener() {},
    setAttribute() {},
    appendChild() {},
    append() {},
    scrollIntoView() {},
    querySelector: () => element(),
    getContext: () => ({}),
  };
}

const wall = String.raw`C:\Test\Wall.rft`;
const ceiling = String.raw`C:\Test\Ceiling.rft`;
const scene = {
  schema: 1, units: 'mm', origin: [0, 0, 0], originInDocumentMm: [0, 0, 0],
  host: [{
    id: 'wall', label: 'Wall fixture',
    triangles: [-500, 0, -20, 500, 0, -20, 500, 120, 700, -500, 0, -20, 500, 120, 700, -500, 120, 700],
    thicknessMm: 120,
  }],
  references: [{ id: 'placement', label: 'Placement Side', kind: 'plane', points: [[-100, 0, 0], [100, 0, 0]] }],
  openings: [],
  dimensions: [],
  parameters: [],
  notes: [],
};

function fixture(specOverrides = {}) {
  const elements = new Map();
  const find = id => {
    if (!elements.has(id)) elements.set(id, element());
    return elements.get(id);
  };
  find('templateCategoryPolicy').value = 'target';
  find('biTemplate').checked = true;
  const buildRadios = [find('biTemplate'), find('biActive')];
  const toggles = ['templateShowHost', 'templateShowReferences', 'templateShowOrigin', 'templateShowOpenings', 'templateShowDimensions'];
  const layerInputs = toggles.map(find);
  for (const input of layerInputs) input.checked = true;
  layerInputs.push(find('templateHostOpacity'), find('templateHostThickness'));
  const document = {
    body: element(),
    getElementById: find,
    createElement: () => element(),
    addEventListener() {},
    querySelector: selector => element(selector.includes('symbolSource') ? 'none' : 'metric'),
    querySelectorAll(selector) {
      if (selector === 'input[name=buildInto]') return buildRadios;
      if (selector === '#templateReviewLayers input') return layerInputs;
      return [];
    },
  };
  const sent = [];
  const layers = [];
  const snapshots = [];
  const rendered = [];
  let pickPart;
  const layerOptions = [];
  let listener;
  const preview = new Proxy({
    show: value => rendered.push(value),
    setTemplateScene: (...args) => layers.push(args),
    setTemplateLayers: options => layerOptions.push(structuredClone(options)),
    snapshot: (...args) => {
      snapshots.push(args);
      return 'data:image/png;base64,AA==';
    },
  }, { get: (target, key) => target[key] ?? (() => {}) });
  const bridge = {
    postMessage: m => sent.push(structuredClone(m)),
    addEventListener(name, callback) { if (name === 'message') listener = callback; },
  };
  const context = vm.createContext({
    window: { chrome: { webview: bridge } },
    document, console, FFGeom: geom,
    setTimeout() {}, clearTimeout() {},
    Option: function Option(text, value) { Object.assign(this, { text, value, scrollIntoView() {} }); },
    ...templateReview,
    createPreview: (_container, pick) => { pickPart = pick; return preview; },
  });
  vm.runInContext(`${appSource}\nwindow.seedReview = result => { state.result = result; preview = result ? createPreview() : null; };`, context, { filename: 'app.js' });
  const result = {
    spec: Object.freeze({ name: 'Test diffuser', category: 'Air Terminals', builtInCategory: 'OST_DuctTerminal', templateKind: 'wall based', solids: [], ...specOverrides }),
    checks: {},
    scene: Object.freeze({
      types: Object.freeze(['Test type']),
      scenes: Object.freeze({
        'Test type': Object.freeze({ objects: Object.freeze([{ min: [-300, -100, 0], max: [300, 0, 100] }]) }),
      }),
    }),
  };
  context.window.seedReview(result);
  const receive = data => listener({ data });
  const select = path => {
    const el = find('templateSelect');
    el.value = path;
    el.onchange({ target: el });
    return sent.findLast(message => message.type === 'inspectTemplateMetadata');
  };
  const click = id => find(id).onclick({ target: find(id) });
  const accept = (request, path, token) => receive({
    type: 'templateMetadata', requestId: request.requestId, path, reviewToken: token, category: 'Air Terminals',
    placement: 'wall based', capability: 'supported', scene,
  });
  return { accept, click, find, layers, layerOptions, receive, result, select, sent, snapshots, rendered, resetReview: () => context.window.seedReview(null), pick: (index, extend = false) => pickPart(index, extend) };
}

test('Automatic Review requires its returned token and keeps host context out of creation', () => {
  const { accept, click, layers, select, sent } = fixture();
  const request = select('');
  assert.ok(request?.requestId);
  assert.ok(!request.path, 'automatic resolution must not invent an explicit template path');
  click('btnCreate');
  assert.equal(sent.filter(m => m.type === 'create').length, 0, 'pending inspection blocked create');

  accept(request, wall, 'reviewed-automatic');
  assert.equal(layers.at(-1)[0], scene);
  click('btnCreate');
  const create = sent.findLast(m => m.type === 'create');
  assert.equal(create.reviewToken, 'reviewed-automatic');
  assert.equal(create.buildInto, 'template');
  assert.equal(create.categoryPolicy, 'target');
  assert.deepEqual(create.expectedSize, [600, 100, 100]);
  assert.equal('scene' in create, false);
  assert.equal('host' in create, false);
});

test('rapid template switches ignore stale scenes and create uses only the latest token', () => {
  const { accept, click, layers, select, sent } = fixture();
  const earlier = select(wall);
  const latest = select(ceiling);
  assert.notEqual(earlier.requestId, latest.requestId);
  assert.ok(sent.some(m => m.type === 'cancelTemplateInspection' && m.requestId === earlier.requestId));

  accept(earlier, wall, 'stale');
  assert.ok(!layers.some(([candidate]) => candidate === scene));
  accept(latest, ceiling, 'latest');
  assert.equal(layers.at(-1)[0], scene);
  accept(earlier, wall, 'still-stale');
  click('btnCreate');
  const create = sent.findLast(m => m.type === 'create');
  assert.equal(create.reviewToken, 'latest');
  assert.equal(create.templatePath, ceiling);
});

test('overlay controls stay local, and provider snapshots and spec export omit host context', () => {
  const { accept, click, find, layerOptions, receive, result, select, sent, snapshots } = fixture();
  const before = JSON.stringify(result);
  const request = select(wall);
  accept(request, wall, 'local');
  const messageCount = sent.length;

  for (const id of ['templateShowHost', 'templateShowReferences', 'templateShowOrigin', 'templateShowOpenings', 'templateShowDimensions']) {
    const el = find(id);
    el.checked = !el.checked;
    (el.onchange ?? el.oninput)({ target: el });
  }
  const opacity = find('templateHostOpacity');
  opacity.value = '40';
  (opacity.oninput ?? opacity.onchange)({ target: opacity });
  assert.equal(sent.length, messageCount, 'local controls must not call the bridge or provider');
  assert.deepEqual(layerOptions.at(-1), {
    host: false, opacity: 0.4, references: false, origin: false, openings: false, dimensions: false, thicknessMm: null,
  });
  assert.equal(JSON.stringify(result), before);

  receive({ type: 'snapshotRequest', id: 'check-shot', views: ['front'] });
  assert.deepEqual(snapshots.at(-1), ['front', 1200]);
  assert.deepEqual(sent.findLast(m => m.type === 'snapshot'), {
    type: 'snapshot', id: 'check-shot', dataUrls: ['data:image/png;base64,AA=='],
  });
  click('btnExportSpec');
  assert.deepEqual(sent.at(-1), { type: 'exportSpec' });
});

test('active-family creation clears template context and bypasses the template token', () => {
  const { accept, click, find, layers, receive, select, sent } = fixture();
  const request = select(wall);
  accept(request, wall, 'outside-active-mode');
  receive({ type: 'templates', active: 'Disposable family', activeForms: 0, templates: [] });
  find('biTemplate').checked = false;
  const active = find('biActive');
  active.checked = true;
  active.onchange({ target: active });
  assert.equal(layers.at(-1)[0], null);

  click('btnCreate');
  const create = sent.findLast(m => m.type === 'create');
  assert.equal(create.buildInto, 'active');
  assert.equal(create.templatePath, '');
  assert.equal('reviewToken' in create, false);
});

test('cancel is final for the pending request and retry creates a new review identity', () => {
  const { accept, click, layers, select, sent } = fixture();
  const request = select(wall);
  click('templateInspectionCancel');
  assert.ok(sent.some(m => m.type === 'cancelTemplateInspection' && m.requestId === request.requestId));
  accept(request, wall, 'cancelled-token');
  click('btnCreate');
  assert.ok(!layers.some(([candidate]) => candidate === scene));
  assert.ok(!sent.some(m => m.type === 'create'));

  click('templateInspectionCancel');
  const retry = sent.findLast(m => m.type === 'inspectTemplateMetadata');
  assert.notEqual(retry.requestId, request.requestId);
  assert.equal(retry.path, wall);
  accept(retry, wall, 'fresh-token');
  click('btnCreate');
  assert.equal(sent.findLast(m => m.type === 'create').reviewToken, 'fresh-token');
});

test('thickness simulation anchors the visible placement surface using millimetres', () => {
  assert.deepEqual(templateReview.hostThickness(scene, 'wall based'), { axis: 1, anchor: 0, valueMm: 120 });
  const horizontal = {
    ...scene,
    host: scene.host.map(host => ({
      ...host,
      triangles: host.triangles.map((_, index, vertices) => {
        const component = index % 3;
        return component === 0 ? vertices[index] : vertices[index + (component === 1 ? 1 : -1)];
      }),
    })),
  };
  assert.deepEqual(templateReview.hostThickness(horizontal, 'floor based'), { axis: 2, anchor: 0, valueMm: 120 });
  assert.deepEqual(templateReview.hostThickness({ ...scene, origin: [0, 120, 0] }, 'wall based'), {
    axis: 1, anchor: 120, valueMm: 120,
  });
});

test('thickness simulation rejects missing, ambiguous, off-axis or invalid host geometry', () => {
  assert.equal(templateReview.hostThickness(scene, 'face based'), null);
  assert.equal(templateReview.hostThickness({ ...scene, host: [] }, 'wall based'), null);
  assert.equal(templateReview.hostThickness({ ...scene, host: [...scene.host, ...scene.host] }, 'wall based'), null);
  assert.equal(templateReview.hostThickness({ ...scene, origin: [0, 30, 0] }, 'wall based'), null);
  assert.equal(templateReview.hostThickness({ ...scene, host: [{ triangles: [0, 0, 0] }] }, 'wall based'), null);
  const corrupt = [{ ...scene.host[0], triangles: [...scene.host[0].triangles] }];
  corrupt[0].triangles[1] = NaN;
  assert.equal(templateReview.hostThickness({ ...scene, host: corrupt }, 'wall based'), null);
});

test('Create Family shows the template blocker near the button and clears it on approval', () => {
  const { find, receive, select, accept } = fixture();
  const request = select('');
  assert.match(find('createTemplateBlocker').textContent, /Inspecting/);
  receive({ type: 'templateMetadata', requestId: request.requestId, path: wall, capability: 'experimental',
    error: 'The template category conflicts with the requested Doors category.' });
  assert.equal(find('btnCreate').disabled, true);
  assert.match(find('createTemplateBlocker').textContent, /conflicts/);
  const accepted = select(wall);
  accept(accepted, wall, 'native-template-approved');
  assert.equal(find('btnCreate').disabled, false);
  assert.equal(find('createTemplateBlocker').classList.contains('hidden'), true);
});

test('strict parametric defaults from an imported spec and can be changed for a template build', () => {
  const { accept, click, find, select, sent } = fixture({ mode: 'parametric', strictParametric: true });
  const request = select('');
  assert.equal(find('strictParametricRow').classList.contains('hidden'), false);
  assert.equal(find('strictParametric').checked, true);
  click('btnCreate');
  assert.ok(!sent.some(m => m.type === 'create'), 'strict selection must not bypass template approval');
  accept(request, wall, 'approved');
  click('btnCreate');
  assert.equal(sent.at(-1).strictParametric, true);

  const checkbox = find('strictParametric');
  checkbox.checked = false;
  checkbox.onchange({ target: checkbox });
  click('btnCreate');
  assert.equal(sent.at(-1).strictParametric, false);
});

test('strict parametric is opt-in and stays out of active-family build messages', () => {
  const { accept, click, find, receive, select, sent } = fixture({ mode: 'parametric' });
  accept(select(wall), wall, 'approved');
  click('btnCreate');
  assert.equal(sent.at(-1).strictParametric, false);

  const checkbox = find('strictParametric');
  checkbox.checked = true;
  checkbox.onchange({ target: checkbox });
  receive({ type: 'templates', active: 'Disposable family', activeForms: 0, templates: [] });
  const active = find('biActive');
  find('biTemplate').checked = false;
  active.checked = true;
  active.onchange({ target: active });
  assert.equal(find('strictParametricRow').classList.contains('hidden'), true);
  assert.equal(checkbox.disabled, true);
  click('btnCreate');
  assert.equal(sent.at(-1).buildInto, 'active');
  assert.ok(!Object.hasOwn(sent.at(-1), 'strictParametric'));
});

test('complex template builds omit the strict switch and parameter', () => {
  const { accept, click, find, select, sent } = fixture({ mode: 'complex' });
  accept(select(wall), wall, 'approved');
  assert.equal(find('strictParametricRow').classList.contains('hidden'), true);
  click('btnCreate');
  assert.ok(!Object.hasOwn(sent.at(-1), 'strictParametric'));
});

test('native checks separate measured passes, failed bounds, and unsupported geometry', () => {
  const { find, receive } = fixture({ mode: 'parametric' });
  receive({ type: 'buildReport', build: { ok: false, warnings: [], errors: [], flexChecks: [
    { type: 'Small', part: 'Box', status: 'passed' },
    { type: 'Large', part: '<Box>', status: 'failed', toleranceMm: 0.5,
      expectedMinMm: [-5, 1, 2], expectedMaxMm: [5, 9, 12], actualMinMm: [-5, 1, 2], actualMaxMm: [5, 9, 10], message: 'Height < expected' },
    { type: 'Medium', part: 'Sweep', status: 'unsupported', message: 'Cannot measure profile' },
  ] } });
  const content = find('checks').innerHTML;
  assert.match(content, /Native type measurements · 1 passed · 1 failed · 1 unsupported/);
  assert.match(content, /Large · &lt;Box&gt;/);
  assert.match(content, /Height &lt; expected/);
  assert.match(content, /Measured -5 to 5 \/ 1 to 9 \/ 2 to 10 mm .*tolerance 0.5 mm/);
  assert.equal(find('checksBadge').textContent, 1);
  assert.equal(find('buildChecksSection').open, true);
});

test('a fresh result opens Review, renders the family and enables preview part picking', () => {
  const { find, receive, rendered, resetReview, pick } = fixture();
  resetReview();
  const spec = { name: 'Test valve', category: 'Generic Models', mode: 'parametric',
    solids: [{ id: 'body' }], parameters: [], types: [], materials: [] };
  const previewScene = { objects: [{ id: 'body', sourceId: 'body', kind: 'box',
    min: [-20, -20, 0], max: [20, 20, 50] }], planes: [], dimensions: [] };

  receive({ type: 'result', revision: 'review-one', spec, familyName: 'Test valve',
    checks: { notes: [], passed: [] }, scene: { types: ['Default'], scenes: { Default: previewScene } } });

  assert.equal(find('viewReview').classList.contains('hidden'), false);
  assert.equal(find('viewDescribe').classList.contains('hidden'), true);
  assert.ok(rendered.includes(previewScene));
  assert.equal(find('partList').options[0].text, 'body');
  pick(0);
  assert.equal(find('partList').options[0].selected, true);
  assert.equal(find('partRefinePanel').classList.contains('hidden'), false);
});

test('scratch-project placement is opt-in for a reviewed native door', () => {
  const { find, receive, select, click, sent } = fixture({ mode: 'parametric' });
  const request = select(wall);
  assert.equal(find('projectCheckRow').classList.contains('hidden'), true);
  receive({ type: 'templateMetadata', requestId: request.requestId, path: wall, reviewToken: 'approved-door',
    placement: 'wall based', targetBuiltInCategory: 'OST_Doors' });
  assert.equal(find('projectCheckRow').classList.contains('hidden'), false);
  click('btnCreate');
  assert.ok(!Object.hasOwn(sent.at(-1), 'projectCheck'));
  find('projectCheck').checked = true;
  click('btnCreate');
  assert.equal(sent.at(-1).projectCheck, true);
  select(ceiling);
  assert.equal(find('projectCheck').disabled, true);
});

test('scratch-project failures appear in Checks without marking the saved RFA as failed', () => {
  const { find, receive } = fixture();
  receive({ type: 'buildReport', build: { ok: true, fileBytes: 1000, warnings: [], errors: [], projectChecks: [
    { type: '910 × 2100', part: 'Wall opening', status: 'failed', message: 'No <opening>' },
    { type: '910 × 2100', part: 'Leaf fit', status: 'unsupported' },
  ] } });
  assert.match(find('buildFacts').innerHTML, /Built/);
  assert.match(find('checks').innerHTML, /Scratch-project placement · 1 failed · 1 unsupported/);
  assert.match(find('checks').innerHTML, /No &lt;opening&gt;/);
  assert.equal(find('checksBadge').textContent, 1);
  assert.equal(find('buildChecksSection').open, true);
});

test('a saved draft shows approval blockers and only approved families can be saved as examples', () => {
  const { find, receive } = fixture();
  receive({ type: 'created', message: 'Saved RFA' });
  receive({ type: 'approval', review: { blockers: ['Missing <wall opening>'], unverified: ['Door swing'] } });
  assert.equal(find('btnApproveFamily').disabled, true);
  assert.equal(find('btnLearn').classList.contains('hidden'), true);
  assert.match(find('approvalDetails').innerHTML, /Missing &lt;wall opening&gt;/);
  assert.match(find('approvalDetails').innerHTML, /Door swing/);

  receive({ type: 'approval', review: { blockers: [], unverified: [] } });
  assert.equal(find('btnApproveFamily').disabled, false);
  assert.equal(find('btnLearn').classList.contains('hidden'), true);

  receive({ type: 'approval', review: { approved: true, blockers: [], unverified: [] } });
  assert.equal(find('btnApproveFamily').classList.contains('hidden'), true);
  assert.equal(find('btnLearn').classList.contains('hidden'), false);
});
