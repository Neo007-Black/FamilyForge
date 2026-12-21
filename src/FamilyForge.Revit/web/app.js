import { createPreview } from './preview.js';
import { hostThickness } from './template-review.mjs';

const G = globalThis.FFGeom;
const $ = id => document.getElementById(id);
const host = window.chrome?.webview;

const state = {
  settings: null,
  references: [],
  changeRefs: [],
  symbolRefs: [],
  result: null,
  review: null,
  busy: false,
  canPrevious: false,
  versions: 0,
  created: false,
  typeName: null,
  overrides: {},
  steps: [],
  view: 'describe',
  history: [],
  templates: null,       // { active, activeForms, templates, remembered }
  templateChoice: null,  // null until explicitly changed, including a choice of Automatic ('')
  pickedTemplate: null,
  templateMetadata: null,
  templateMetadataSequence: 0,
  templateReviewScene: null,
  editAnalysis: null,    // FamilyReader structured analysis of the open .rfa
  models: {},            // provider → [names]
  closedGroups: new Set(),
  exploded: false,
  explodeSpacing: 100,
  partScene: null,
  partSelection: new Set(),
  multiSelectParts: false,
  partProposal: null,
  waitingForPartProposal: false,
  resetProjectCheckOnResult: false,
  lastError: '',
};
let preview = null;

// ================================================================ bridge

function send(type, payload = {}) {
  if (['generate', 'loadSpec', 'openHistory', 'editExisting', 'previous'].includes(type))
    state.resetProjectCheckOnResult = true;
  const msg = { type, ...payload };
  if (host) host.postMessage(msg); else console.log('[no host]', msg);
}
if (host) host.addEventListener('message', e => onMessage(e.data));
else window.__ff = m => onMessage(m); // outside Revit: lets a test page drive the UI

function onMessage(m) {
  switch (m.type) {
    case 'init': onInit(m); break;
    case 'settings': applySettings(m.settings); break;
    case 'progress': addStep(m); break;
    case 'busy': setBusy(m.busy); if (!m.busy) batchNext(); break;
    case 'state': state.canPrevious = m.canPrevious; state.versions = m.versions || 0; renderVersions(); syncActions(); break;
    case 'result': onResult(m); batchOnResult(m); break;
    case 'partProposal': onPartProposal(m); break;
    case 'buildReport':
      if (m.build?.errors?.length) state.lastError = m.build.errors.join('\n');
      if (state.result) {
        state.result.build = m.build;
        renderFamilyMeta();
        renderChecks();
        if (m.build?.flexFailures?.length || m.build?.flexPassed?.length || m.build?.flexSkipped?.length)
          $('checks').closest('details').open = true;
        syncActions();
      }
      break;
    case 'fullscreen': state.full = !!m.on; $('btnFullScreen').classList.toggle('on', state.full); break;
    case 'refineResult': onRefineResult(m); break;
    case 'sizeCheckRevit': onRevitSize(m); break;
    case 'symbolSuggestions': state.suggestions = (m.more ? state.suggestions || [] : []).concat(m.items || []); renderSuggestions(); break;
    case 'preQuestions': state.preQuestions = m.questions || []; state.answers = {}; renderQuestions(); break;
    case 'error':
      state.resetProjectCheckOnResult = false;
      state.lastError = m.message || '';
      if (!$('emailAuthModal').classList.contains('hidden')) $('authStatusMsg').textContent = m.message || 'Sign-in failed.';
      toast(m.message, 9000, { reportable: true, errorText: m.message }); batchOnError(m); break;
    case 'issueReportResult': onIssueReportResult(m); break;
    case 'toast': toast(m.message); break;
    case 'folder': onFolder(m); break;
    case 'providerStatus': onProviderStatus(m); break;
    case 'snapshotRequest':
      if (m.shots && m.shots.length) { takeShots(m); break; }
      if (m.views && m.views.length) {
        const urls = m.views.map(v => (preview ? preview.snapshot(v, 1200) : null));
        state.pendingShots = m.views.map((v, i) => ({ view: v, url: urls[i] })).filter(x => x.url);
        send('snapshot', { id: m.id, dataUrls: urls });
      }
      else send('snapshot', { id: m.id, dataUrl: preview ? preview.snapshot(true, m.thumbnail ? 360 : 0) : null });
      break;
    case 'created': state.created = true; toast(m.message, 5000); syncActions(); send('templateInfo'); break;
    case 'history': state.history = m.items || []; renderHistory(); break;
    case 'examples': state.examples = m.items || []; renderExamples(); break;
    case 'historyOpened': onHistoryOpened(m); break;
    case 'templates': onTemplates(m); updateEditBar(); break;
    case 'update': state.update = m; $('updateText').textContent = `FamilyForge ${m.version} is available (you have ${m.current}).`; $('updateBanner').classList.remove('hidden'); break;
    case 'editMode': state.editTitle = m.title || null; syncEditMode(); break;
    case 'familyAnalyzed': onFamilyAnalyzed(m.analysis || null); break;
    case 'accessStatus': onAccessStatus(m); break;
    case 'emailCodeSent': onEmailCodeSent(m); break;
    case 'rfaOpened': send('templateInfo'); break;
    case 'templatePicked': onTemplatePicked(m); break;
    case 'templateMetadata': onTemplateMetadata(m); break;
    case 'models': onModels(m); break;
  }
}

function onInit(m) {
  $('versionLabel').textContent = `v${m.version} · Revit ${m.revit}`;
  const cat = $('category');
  cat.innerHTML = '';
  for (const c of m.categories) cat.add(new Option(c === 'Auto' ? 'Auto · AI picks' : c, c));
  const mep = /Fittings|Accessories/;
  cat.addEventListener('change', () => $('partTypeBox').classList.toggle('hidden', !mep.test(cat.value)));
  applySettings(m.settings);
  if (m.access) onAccessStatus(m.access);
}

function onAccessStatus(a) {
  state.access = a;
  const req = !!(a && a.required);
  $('accountBox').classList.toggle('hidden', !req);
  if (req) {
    $('accountEmail').textContent = a.signedIn
      ? (a.email + (a.expires ? ` (expires ${a.expires})` : ''))
      : 'Not signed in';
  }
  const showGate = req && !a.signedIn;
  $('emailAuthModal').classList.toggle('hidden', !showGate);
  if (showGate) {
    if (a.email && !$('authEmail').value) $('authEmail').value = a.email;
    $('authStatusMsg').textContent = a.message || '';
  }
}

function onEmailCodeSent(m) {
  $('authCodeBox').classList.remove('hidden');
  $('btnAuthVerify').classList.remove('hidden');
  $('btnAuthSendCode').textContent = 'Resend code';
  $('authStatusMsg').textContent = m.message || 'Verification code sent.';
  $('authCode').focus();
}

const providerLabels = { ClaudeCode: 'Claude Code', Codex: 'ChatGPT · Codex', Antigravity: 'Antigravity', AnthropicApi: 'Anthropic API', OpenAiApi: 'OpenAI API' };

function applySettings(s) {
  state.settings = s;
  $('providerName').textContent = providerLabels[s.provider] || s.provider;
  $('providerModel').textContent = s.model ? '· ' + s.model : '';
  $('standardsFolder').value = s.standardsFolder || '';
  if (!$('saveFolder').value) $('saveFolder').value = s.saveFolder || '';
  $('cutVoids').checked = !!s.cutVoids;
  applyTheme(s.theme || 'dark');
}

// ================================================================ theme

const systemLight = window.matchMedia ? window.matchMedia('(prefers-color-scheme: light)') : null;
function resolvedTheme(setting) { return setting === 'system' ? (systemLight?.matches ? 'light' : 'dark') : setting; }
function applyTheme(setting) {
  const t = resolvedTheme(setting);
  document.body.classList.toggle('light', t === 'light');
  document.body.classList.toggle('dark', t !== 'light');
  document.querySelectorAll('.theme-toggle button').forEach(b => b.classList.toggle('on', b.dataset.theme === t));
  preview?.setTheme(t);
}
systemLight?.addEventListener?.('change', () => { if (state.settings?.theme === 'system') applyTheme('system'); });
function setTheme(setting) {
  if (state.settings) state.settings.theme = setting;
  applyTheme(setting);
  send('saveSettings', { settings: { theme: setting } });
}

// ================================================================ status

function addStep(m) {
  const list = state.steps;
  if (list.length && list[list.length - 1].state === 'run') list.pop();
  list.push({ text: m.text, state: m.state === 'done' ? 'ok' : m.state, seconds: m.seconds });
  if (list.length > 30) list.shift();
  const render = (el, items) => {
    el.innerHTML = '';
    for (const s of items) {
      const d = document.createElement('div');
      d.className = s.state; d.textContent = s.text;
      if (s.seconds !== undefined) { const t = document.createElement('span'); t.className = 't'; t.textContent = `${s.seconds} s`; d.appendChild(t); }
      el.appendChild(d);
    }
    el.scrollTop = el.scrollHeight;
  };
  render($('progressDescribe'), list);
  render($('progressReview'), state.busy || m.state === 'error' ? list.slice(-3) : []);
  $('statusLine').textContent = m.text.split('\n')[0];
}

function setBusy(busy) {
  state.busy = busy;
  if (!busy) state.waitingForPartProposal = false;
  $('spinner').classList.toggle('hidden', !busy);
  $('btnGenerate').disabled = busy;
  $('btnUpdate').disabled = busy; $('btnRefine').disabled = busy; $('btnRefineFix').disabled = busy;
  $('btnAnswer').disabled = busy; $('btnSkipQuestions').disabled = busy;
  if (busy) $('providerDot').className = 'dot run';
  else {
    if ($('providerDot').classList.contains('run')) $('providerDot').className = 'dot ok';
    setTimeout(() => { if (!state.busy) $('progressReview').innerHTML = ''; }, 6000);
  }
  syncActions();
}

function syncActions() {
  $('btnStop').classList.toggle('hidden', !state.busy);
  $('btnOpenFamily').classList.toggle('hidden', !state.created);
  $('btnLearn').classList.toggle('hidden', !state.created);
  $('btnLearn').disabled = state.busy;
  $('btnPrevious').disabled = state.busy || !state.canPrevious;
  $('btnOpenFamily').disabled = state.busy;
  const build = $('btnCreate');
  const templateBlocked = !isActiveBuild() && !!state.result && !templateReviewToken();
  build.disabled = state.busy || !state.result || templateBlocked;
  const info = $('createTemplateBlocker');
  const inspection = state.templateMetadata;
  info.classList.toggle('hidden', !templateBlocked || state.busy);
  info.textContent = !templateBlocked ? '' : inspection?.result?.error
    || (inspection?.cancelled ? 'Template inspection cancelled. Choose Inspect again.' :
      inspection?.result ? 'Template inspection did not approve this build. Choose Inspect again or select a different template.' :
        'Inspecting the template…');
  info.title = info.textContent;
  const projectCheckAvailable = canRequestProjectCheck();
  $('projectCheckRow').classList.toggle('hidden', !projectCheckAvailable);
  $('projectCheck').disabled = state.busy || !projectCheckAvailable;
  const flexFix = $('btnFixFlex');
  if (flexFix) flexFix.disabled = state.busy;
  syncPartActions();
}

let toastTimer = null;
function toast(text, ms = 3200, opts = null) {
  const t = $('toast');
  t.innerHTML = '';
  const msg = document.createElement('span');
  msg.textContent = text;
  t.appendChild(msg);
  if (opts?.reportable) {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'toast-action';
    b.textContent = 'Send to support';
    b.onclick = () => { t.classList.add('hidden'); openReportModal(opts.errorText || text); };
    t.appendChild(b);
  }
  t.classList.remove('hidden');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.add('hidden'), ms);
}

function openReportModal(prefillError = '') {
  const buildErrs = (state.result?.build?.errors || []).join('\n');
  $('reportErrorText').value = prefillError || state.lastError || buildErrs || '';
  $('reportIncludeSpec').checked = true;
  $('reportStatusMsg').textContent = '';
  $('btnSendReport').disabled = false;
  $('btnSendReport').textContent = 'Send report';
  $('reportIssueModal').classList.remove('hidden');
  ($('reportErrorText').value ? $('reportUserNote') : $('reportErrorText')).focus();
}

function onIssueReportResult(m) {
  $('btnSendReport').disabled = false;
  $('btnSendReport').textContent = 'Send report';
  if (m && m.ok) {
    $('reportIssueModal').classList.add('hidden');
    $('reportUserNote').value = '';
    $('reportStatusMsg').textContent = '';
    toast(m.message || 'Issue report sent.', 5000);
  } else {
    $('reportStatusMsg').textContent = (m && m.message) || 'Could not send issue report.';
  }
}

// ================================================================ views

function showView(name) {
  if (name === 'review' && !state.result) return;
  state.view = name;
  $('viewDescribe').classList.toggle('hidden', name !== 'describe');
  $('viewReview').classList.toggle('hidden', name !== 'review');
  if (name === 'review' && !preview) {
    preview = createPreview($('preview3d'), pickPart);
    preview.setTheme(resolvedTheme(state.settings?.theme || 'dark'));
    preview.setShowPlanes($('showPlanes').checked);
    preview.setShowDims($('showDims').checked);
  }
  $('crumbDescribe').textContent = state.result ? 'Describe' : 'New family';
  syncActions();
}

function units() { return document.querySelector('input[name=units]:checked').value; }

function setPreviewView(v) {
  preview?.setView(v);
  document.querySelectorAll('#viewModes button[data-view]').forEach(x => x.classList.toggle('on', x.dataset.view === v));
  document.querySelectorAll('#viewCube polygon').forEach(p => p.classList.toggle('on', p.dataset.view === v));
}

// ================================================================ results

function syncExplosionSlider(val) {
  const el = $('explosionSpacing');
  el.value = String(val);
  $('explosionValue').textContent = `${val}%`;
  el.style.setProperty('--fill', `${(val / 200) * 100}%`);
}

function syncAssemblyButtons(exploded) {
  state.exploded = exploded;
  document.querySelectorAll('[data-assembly]').forEach(button => {
    const active = (button.dataset.assembly === 'exploded') === exploded;
    button.classList.toggle('on', active);
    button.setAttribute('aria-pressed', String(active));
  });
}

function setAssemblyMode(exploded) {
  syncAssemblyButtons(exploded);
  const val = exploded ? (state.explodeSpacing > 0 ? state.explodeSpacing : 100) : 0;
  syncExplosionSlider(val);
  preview?.setExplosion(exploded, val / 100, true);
  if (exploded) setPreviewView('3d');
}

function partIdentity(o) {
  return { id: o.sourceId, nestedId: o.nest?.id || o.line?.id || undefined };
}

function partKey(o) { return JSON.stringify(partIdentity(o)); }

function setPartScene(scene) {
  const objects = scene.objects || [];
  state.partScene = scene;
  const list = $('partList');
  list.replaceChildren();
  objects.forEach((o, i) => {
    if (o.hidden || !o.sourceId) return;
    const item = document.createElement('button');
    item.type = 'button';
    item.className = 'part-item';
    item.setAttribute('role', 'option');
    item.setAttribute('aria-selected', 'false');
    item.dataset.index = String(i);
    const check = document.createElement('span');
    check.className = 'part-check';
    const label = document.createElement('span');
    label.className = 'part-name';
    label.textContent = o.void ? `${o.id} (void)` : o.id;
    item.append(check, label);
    item.onclick = e => pickPart(i, e.ctrlKey || e.metaKey || e.shiftKey);
    list.appendChild(item);
  });
  $('partsPanel').classList.toggle('hidden', list.children.length === 0);
  setPartSelection([]);
}

function pickPart(index, extend) {
  if (state.busy) return;
  const multi = extend || state.multiSelectParts;
  if (index < 0) {
    if (!multi) setPartSelection([]);
    return;
  }
  const selected = multi ? new Set(state.partSelection) : new Set();
  if (multi) {
    if (selected.has(index)) selected.delete(index);
    else selected.add(index);
  } else if (!(state.partSelection.size === 1 && state.partSelection.has(index))) {
    selected.add(index);
  }
  $('partsPanel').open = true;
  setPartSelection(selected);
  const option = $('partList').querySelector(`.part-item[data-index="${index}"]`);
  option?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

function selectedSources() {
  const objects = state.partScene?.objects || [];
  const sources = new Map();
  for (const i of state.partSelection) {
    const object = objects[i];
    if (object?.sourceId) sources.set(partKey(object), partIdentity(object));
  }
  return sources;
}

function updatePartScope(sources = selectedSources()) {
  const instances = (state.partScene?.objects || []).filter(o => !o.hidden && sources.has(partKey(o))).length;
  $('partScope').textContent = sources.size === 0
    ? (state.multiSelectParts ? 'Multi-select is on: click parts in the preview or list to pick several.' : 'Select a part here or in the preview. Turn on Multi-select or Ctrl-click for more.')
    : instances > sources.size ? `${sources.size} selected · applies to all ${instances} matching copies in this type.`
    : sources.size === 1 ? '1 part selected' : `${sources.size} parts selected`;
}

function setPartSelection(indices) {
  state.partSelection = new Set(indices);
  clearPartProposal();
  for (const item of $('partList').querySelectorAll('.part-item')) {
    const on = state.partSelection.has(Number(item.dataset.index));
    item.classList.toggle('on', on);
    item.setAttribute('aria-selected', String(on));
    item.querySelector('.part-check').textContent = on ? '✓' : '';
  }
  preview?.setSelectedParts(state.partSelection);
  const sources = selectedSources();
  if (sources.size === 0) $('partPrompt').value = '';
  $('partRefinePanel').classList.toggle('hidden', sources.size === 0);
  $('btnClearParts').classList.toggle('hidden', state.partSelection.size === 0);
  const chips = $('partChips');
  chips.replaceChildren();
  chips.classList.toggle('hidden', sources.size === 0);
  const objects = state.partScene?.objects || [];
  for (const [key, src] of sources.entries()) {
    const chip = document.createElement('span');
    chip.className = 'part-chip';
    const text = document.createElement('span');
    text.textContent = src.nestedId ? `${src.nestedId} / ${src.id}` : src.id;
    const x = document.createElement('button');
    x.type = 'button';
    x.textContent = '×';
    x.title = `Deselect ${text.textContent}`;
    x.onclick = () => {
      if (state.busy) return;
      const next = [...state.partSelection].filter(i => objects[i] && partKey(objects[i]) !== key);
      setPartSelection(next);
    };
    chip.append(text, x);
    chips.appendChild(chip);
  }
  updatePartScope(sources);
  syncPartActions();
}

function clearPartProposal() {
  if (state.partProposal) send('discardPartRefinement', { id: state.partProposal });
  state.partProposal = null;
  state.waitingForPartProposal = false;
  $('partProposal').classList.add('hidden');
}

function syncPartActions() {
  for (const item of $('partList').querySelectorAll('.part-item')) item.disabled = state.busy;
  $('partMultiSelect').disabled = state.busy;
  $('btnClearParts').disabled = state.busy;
  $('partPrompt').disabled = state.busy;
  $('btnRefineParts').disabled = state.busy || state.waitingForPartProposal || state.partSelection.size === 0 || !$('partPrompt').value.trim();
  $('btnApplyParts').disabled = state.busy || !state.partProposal;
}

function onPartProposal(m) {
  if (!state.waitingForPartProposal) return;
  state.waitingForPartProposal = false;
  state.partProposal = m.id || null;
  $('partProposal').classList.remove('hidden');
  $('partProposalNote').textContent = m.id ? 'Review changes that affect family settings beyond the selection.' + (m.note ? ' ' + m.note : '')
    : m.note || 'No geometry edits were proposed.';
  $('partProposalActions').classList.toggle('hidden', !m.id);
  const list = $('partProposalChanges');
  list.replaceChildren(...(m.changes || []).map(change => {
    const item = document.createElement('li');
    item.textContent = change;
    return item;
  }));
  syncPartActions();
}

function onResult(m) {
  const first = !state.result;
  const previousSpec = state.result?.spec;
  const templateChanged = previousSpec?.templateKind !== m.spec.templateKind
    || previousSpec?.category !== m.spec.category
    || previousSpec?.builtInCategory !== m.spec.builtInCategory
    || previousSpec?.familyKind !== m.spec.familyKind
    || !!previousSpec?.editExisting !== !!m.spec.editExisting;
  state.created = !!m.saved;
  if (state.resetProjectCheckOnResult || templateChanged) $('projectCheck').checked = false;
  state.resetProjectCheckOnResult = false;
  state.result = m;
  state.review = m.review || null;
  $('refineBox').classList.add('hidden'); $('revitSizeBox').classList.add('hidden');
  state.overrides = {};
  showView('review');
  preview.setUnits(units());
  const types = m.scene.types;
  state.typeName = types.includes(state.typeName) ? state.typeName : types[0];
  const sel = $('typeSelect');
  sel.innerHTML = '';
  for (const t of types) sel.add(new Option(t, t));
  sel.value = state.typeName;
  const scene = m.scene.scenes[state.typeName];
  setPartScene(scene);
  preview.show(scene);
  if (!$('familyName').dataset.touched) $('familyName').value = m.familyName;
  const s = m.spec;
  const drawing = ['detail', 'annotation'].includes(s.familyKind);
  document.querySelectorAll('#viewModes button[data-view]:not([data-view="plan"]):not(#sectionView)').forEach(button => button.classList.toggle('hidden', drawing));
  $('viewCube').classList.toggle('hidden', drawing);
  $('btnHome').classList.toggle('hidden', drawing);
  if (drawing && preview.view !== 'plan') setPreviewView('plan');
  $('crumbReview').textContent = $('familyName').value || s.name;
  $('crumbReview').classList.remove('hidden');
  $('crumbSep').classList.remove('hidden');
  renderFamilyMeta();
  renderTypeChips();
  renderParams();
  renderDetailSwitch();
  renderMaterials();
  renderConnectors();
  renderSymbolCard();
  if (!m.review) { state.reviewShots = []; state.aiCheck = null; }
  state.answers = {};
  renderChecks();
  state.preQuestions = []; renderQuestions();
  renderChanges();
  renderSizeCheck();
  updateHud(m.scene.scenes[state.typeName]);
  if (templateChanged) {
    $('templateCategoryPolicy').value = 'target';
    renderTemplateOptions();
  } else syncBuildInto();
  if (first || templateChanged || !state.templates) send('templateInfo');
  syncActions();
}

function renderFamilyMeta() {
  const { spec: s, build } = state.result;
  $('familyMeta').textContent = `${state.result.targetCategory || s.builtInCategory || s.category || 'Generic Models'} · ${s.mode === 'complex' ? 'Complex 3D' : 'Parametric'} · ${s.solids.length} solids` +
    (s.deleteElements?.length ? ` · ${s.deleteElements.length} deleted` : '') +
    (s.planSymbol ? ' · 2D symbol' : '') +
    (build?.template ? ` · ${build.template}` : '');
}

function updateHud(scene) {
  const b = G.fitBox(scene.objects);
  const f = v => (units() === 'imperial' ? G.formatLength(v, 'imperial') : Math.round(v).toLocaleString('en-US').replace(/,/g, ' '));
  $('sizeHud').textContent = b.empty ? '' : `W ${f(b.size[0])}  ·  D ${f(b.size[1])}  ·  H ${f(b.size[2])}`;
}

function setType(name) {
  if (name === state.typeName) return;
  state.typeName = name;
  state.overrides = {};
  $('typeSelect').value = name;
  const scene = state.result.scene.scenes[name];
  setPartScene(scene);
  preview.show(scene, { keepCamera: true });
  renderSizeCheck();
  renderTypeChips();
  renderParams();
  updateHud(state.result.scene.scenes[name]);
}

function renderTypeChips() {
  const el = $('typeChips');
  el.innerHTML = '';
  const types = state.result.spec.types;
  if (types.length < 2) return;
  for (const t of types) {
    const b = document.createElement('button');
    b.textContent = t.name;
    b.classList.toggle('on', t.name === state.typeName);
    b.onclick = () => setType(t.name);
    el.appendChild(b);
  }
}

function renderVersions() {
  const el = $('versionDots');
  el.innerHTML = '';
  const n = Math.max(state.versions, state.result ? 1 : 0);
  for (let i = 0; i < Math.min(n, 8); i++) {
    const d = document.createElement('i');
    if (i === Math.min(n, 8) - 1) d.className = 'cur';
    d.title = `Version ${n - Math.min(n, 8) + i + 1}`;
    el.appendChild(d);
  }
}

// ---------------------------------------------------------------- parameters

const toDisplay = (p, mm) => (p.kind === 'length' && units() === 'imperial' ? mm / 25.4 : mm);
const fromDisplay = (p, v) => (p.kind === 'length' && units() === 'imperial' ? v * 25.4 : v);
const round = x => Math.round(x * 1000) / 1000;

function currentValue(p) {
  if (p.name in state.overrides) return state.overrides[p.name];
  const scene = state.result.scene.scenes[state.typeName];
  if (scene.values && p.name in scene.values) return scene.values[p.name];
  const t = state.result.spec.types.find(x => x.name === state.typeName);
  return t?.values?.[p.name] ?? p.value;
}

/** The 2D symbol card: what the symbol is, how plan views show it, and how it is made. */
function renderSymbolCard() {
  const s = state.result?.spec;
  if (!s) return;
  const ps = s.planSymbol, n = (s.symbols || []).length;
  $('symbolSummary').textContent = ps
    ? `${n} item${n === 1 ? '' : 's'} · ${ps.show === 'with3d' ? 'symbol and 3D' : 'symbol only'} in plan · ${{ detail: 'detail item', annotation: 'generic annotation (printed size)' }[ps.as] || 'symbolic lines'}`
    : n ? `${n} plan line${n === 1 ? '' : 's'} (swings, marks)` : 'none';
  $('symbolSettings').classList.toggle('hidden', !ps);
  if (ps) {
    document.querySelector(`input[name=cardShow][value=${ps.show === 'with3d' ? 'with3d' : 'only'}]`).checked = true;
    document.querySelector(`input[name=cardAs][value=${['detail', 'annotation'].includes(ps.as) ? ps.as : 'lines'}]`).checked = true;
  }
  $('btnSymbolRedraw').textContent = ps ? 'Redraw' : 'Add from the 3D';
  $('btnSymbolRemove').classList.toggle('hidden', !ps);
}

/** Overall width, height and largest radius (mm) of a symbol drawing. */
function symbolExtent(symbols) {
  let x0 = Infinity, x1 = -Infinity, y0 = Infinity, y1 = -Infinity, rad = 0;
  const add = (x, y) => { x0 = Math.min(x0, x); x1 = Math.max(x1, x); y0 = Math.min(y0, y); y1 = Math.max(y1, y); };
  for (const y of symbols) {
    if (y.points) for (const p of y.points) add(p[0], p[1]);
    if (y.kind === 'rect') { add(y.center[0] - y.size[0] / 2, y.center[1] - y.size[1] / 2); add(y.center[0] + y.size[0] / 2, y.center[1] + y.size[1] / 2); }
    if ((y.kind === 'circle' || y.kind === 'arc' || y.radius) && y.center) {
      add(y.center[0] - y.radius, y.center[1] - y.radius); add(y.center[0] + y.radius, y.center[1] + y.radius); rad = Math.max(rad, y.radius);
    }
  }
  return x0 === Infinity ? null : { w: x1 - x0, h: y1 - y0, rad };
}

/** Scale a symbol drawing about the family origin. Text keeps its height. */
function scaleSymbols(symbols, k) {
  const r = v => Number((v * k).toFixed(2)), pt = p => [r(p[0]), r(p[1])];
  return symbols.map(y => {
    const o = { ...y };
    if (o.points) o.points = o.points.map(pt);
    if (o.center) o.center = pt(o.center);
    if (o.size) o.size = o.size.map(v => r(v));
    if (o.radius) o.radius = r(o.radius);
    return o;
  });
}

/** Ask for the real size of a drawn symbol (mm). Resolves to a scale factor, or null to keep the drawn size. */
function askSymbolSize(symbols) {
  const ext = symbolExtent(symbols);
  if (!ext) return Promise.resolve(null);
  return new Promise(resolve => {
    const modal = $('symbolSizeModal'), w = $('sizeWidth'), rd = $('sizeRadius');
    const f = v => String(Number(v.toFixed(2)));
    w.value = f(ext.w); $('sizeDrawn').textContent = `Drawn: ${f(ext.w)} x ${f(ext.h)} mm` + (ext.rad ? `, radius ${f(ext.rad)} mm` : '');
    $('sizeRadiusRow').classList.toggle('hidden', !ext.rad);
    rd.value = ext.rad ? f(ext.rad) : '';
    // Width and radius move together: whichever the user types sets the scale and updates the other.
    w.oninput = () => { const k = Number(w.value) / ext.w; if (ext.rad && k > 0) rd.value = f(ext.rad * k); };
    rd.oninput = () => { const k = Number(rd.value) / ext.rad; if (k > 0) w.value = f(ext.w * k); };
    const done = k => { modal.classList.add('hidden'); $('sizeUse').onclick = $('sizeSkip').onclick = null; resolve(k); };
    $('sizeSkip').onclick = () => done(null);
    $('sizeUse').onclick = () => {
      const k = Number(w.value) / ext.w;
      if (!(k > 0) || !isFinite(k)) { toast('Enter a size in mm.'); return; }
      done(k);
    };
    modal.classList.remove('hidden'); w.focus(); w.select();
  });
}

/**
 * How the symbol sketch maps to mm. Symbolic lines and detail items: the family's plan outline at scale, real mm.
 * Generic annotation: a printed-size grid (1 and 5 mm), printed mm. Plan y points up; the canvas y points down.
 */
function symbolMap(annotation) {
  const W = 1100, H = 640;
  if (annotation) {
    const s = 0.025;   // mm per px: about 27 x 16 printed mm
    return {
      s, cx: W / 2, cy: H / 2, digits: 2,
      hint: 'Draw the symbol at printed size on the grid (big squares are 5 mm). Lines, boxes, circles, half circles, fills and text become the generic annotation; the centre cross is the family origin. Half circle: click both ends of the flat edge, move the mouse to the side it should bulge, then click.',
      draw(g, w, h) { grid(g, w, h, this, 1, 5); },
    };
  }
  const objs = (state.result?.scene?.scenes?.[state.typeName]?.objects || []).filter(o => !o.void && o.min && o.max);
  let x0 = -500, x1 = 500, y0 = -500, y1 = 500;
  if (objs.length) {
    x0 = Math.min(...objs.map(o => o.min[0])); x1 = Math.max(...objs.map(o => o.max[0]));
    y0 = Math.min(...objs.map(o => o.min[1])); y1 = Math.max(...objs.map(o => o.max[1]));
  }
  const s = Math.max((x1 - x0) / (W * 0.7), (y1 - y0) / (H * 0.7), 0.1);
  const mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
  // Edges drawn near the outline snap onto it, so they land on the reference planes and lock.
  const xs = [0, ...objs.flatMap(o => [o.min[0], o.max[0]])], ys = [0, ...objs.flatMap(o => [o.min[1], o.max[1]])];
  return {
    s, cx: W / 2 - mx / s, cy: H / 2 + my / s, digits: 1, snapX: xs, snapY: ys,
    hint: 'Draw over the family\'s plan outline (grey, to scale). Lines, boxes, circles, half circles, fills and text become the symbol exactly as drawn (half circle: click both ends of the flat edge, move to the bulging side, click); snap your edges to the outline so they lock to the reference planes.',
    draw(g) {
      g.save(); g.strokeStyle = '#b8bcc4'; g.lineWidth = 1; g.setLineDash([]);
      for (const o of objs) {
        const a = this.toPx([o.min[0], o.max[1]]), b = this.toPx([o.max[0], o.min[1]]);
        g.strokeRect(a[0], a[1], b[0] - a[0], b[1] - a[1]);
      }
      cross(g, this.toPx([0, 0]));
      const bar = niceBar(this.s * 150), p0 = [30, 620];
      g.strokeStyle = '#5f6368'; g.fillStyle = '#5f6368'; g.lineWidth = 2;
      g.beginPath(); g.moveTo(p0[0], p0[1]); g.lineTo(p0[0] + bar / this.s, p0[1]); g.stroke();
      g.font = '12px Segoe UI, sans-serif'; g.fillText(`${bar} mm`, p0[0], p0[1] - 6);
      g.restore();
    },
    toPx(p) { return [this.cx + p[0] / this.s, this.cy - p[1] / this.s]; },
  };
}
function cross(g, p) { g.save(); g.strokeStyle = '#d0453a'; g.lineWidth = 1; g.beginPath(); g.moveTo(p[0] - 10, p[1]); g.lineTo(p[0] + 10, p[1]); g.moveTo(p[0], p[1] - 10); g.lineTo(p[0], p[1] + 10); g.stroke(); g.restore(); }
function grid(g, w, h, m, minor, major) {
  g.save();
  for (const [step, colour] of [[minor, '#eceef1'], [major, '#cfd3d9']]) {
    g.strokeStyle = colour; g.lineWidth = 1; g.beginPath();
    const n = step / m.s;
    for (let x = m.cx % n; x < w; x += n) { g.moveTo(x, 0); g.lineTo(x, h); }
    for (let y = m.cy % n; y < h; y += n) { g.moveTo(0, y); g.lineTo(w, y); }
    g.stroke();
  }
  g.restore(); cross(g, [m.cx, m.cy]);
}
function niceBar(mm) { const e = Math.pow(10, Math.floor(Math.log10(mm))); return [1, 2, 5, 10].map(k => k * e).filter(v => v <= mm).pop() || e; }



/** Ready-made symbols (asked for with the button): thumbnails; click uses one, ✎ opens it in the sketch. */
function renderSuggestions() {
  const items = state.suggestions || [];
  $('symbolSuggest').classList.toggle('hidden', !items.length);
  const grid = $('symbolSuggestGrid');
  grid.innerHTML = '';
  for (const it of items) {
    const card = document.createElement('div');
    card.className = 'suggest-card';
    card.title = `Use ${it.name}`;
    card.innerHTML = `${symbolsSvg(it.symbols)}<div class="nm">${esc(it.name)}</div><div class="src ${it.source === 'mine' ? 'mine' : ''}">${it.source === 'mine' ? 'My symbol' : 'Suggested'}</div><span class="edit" title="Edit in the sketch">✎</span>`;
    card.onclick = e => {
      if (state.busy) { toast('Busy · try again when the AI is done.'); return; }
      if (e.target.classList.contains('edit')) {
        const map = symbolMap(it.as === 'annotation');
        sketch.open(null, (url, strokes) => {
          const symbols = G.strokesToSymbols(strokes, map);
          if (!symbols.length) { toast('Nothing to turn into a symbol.'); return; }
          sendSymbol('set', { symbols, as: it.as });
        }, { vector: map, strokes: G.symbolsToStrokes(resolveAll(it.symbols), map) });
        return;
      }
      sendSymbol('set', { symbols: it.symbols, as: it.as });
    };
    grid.appendChild(card);
  }
}

/** Symbols resolved with the current type's values (ready-made ones are plain numbers). */
function resolveAll(symbols) {
  const values = state.result?.scene?.scenes?.[state.typeName]?.values || {};
  const R = { ev: v => (typeof v === 'number' ? v : G.evalExpr(String(v), n => values[n])) };
  const out = [];
  for (const y of symbols || []) { try { out.push(G.resolveSymbol(y, R)); } catch { /* skipped */ } }
  return out;
}

/** A small SVG of a symbol, fitted to its own extent. */
function symbolsSvg(symbols) {
  const ys = resolveAll(symbols);
  const pts = [];
  for (const y of ys) {
    if (y.points) pts.push(...y.points);
    if (y.center && y.radius) pts.push([y.center[0] - y.radius, y.center[1] - y.radius], [y.center[0] + y.radius, y.center[1] + y.radius]);
    else if (y.center) pts.push(y.center);
  }
  if (!pts.length) return '<svg viewBox="0 0 10 10"></svg>';
  const x0 = Math.min(...pts.map(p => p[0])), x1 = Math.max(...pts.map(p => p[0])), y0 = Math.min(...pts.map(p => p[1])), y1 = Math.max(...pts.map(p => p[1]));
  const pad = Math.max(x1 - x0, y1 - y0, 1) * 0.12, w = x1 - x0 + 2 * pad, h = y1 - y0 + 2 * pad, sw = Math.max(w, h) / 60;
  const P = p => `${(p[0]).toFixed(3)},${(-p[1]).toFixed(3)}`;
  const arcPath = (c, r, a0, a1, pie) => {
    const s = [c[0] + r * Math.cos(a0 * Math.PI / 180), c[1] + r * Math.sin(a0 * Math.PI / 180)];
    const e = [c[0] + r * Math.cos(a1 * Math.PI / 180), c[1] + r * Math.sin(a1 * Math.PI / 180)];
    const big = a1 - a0 > 180 ? 1 : 0;
    return `M${pie ? P(c) + ' L' : ''}${P(s)} A${r},${r} 0 ${big} 0 ${P(e)}${pie ? ' Z' : ''}`;
  };
  const ink = 'currentColor';
  let body = '';
  for (const y of ys) {
    if (y.kind === 'text') { body += `<text x="${y.center[0]}" y="${-y.center[1]}" font-size="${y.height}" fill="${ink}" text-anchor="middle">${esc(y.text)}</text>`; continue; }
    const fill = y.kind === 'filled' ? ink : y.kind === 'mask' ? 'var(--panel, #fff)' : 'none';
    if (y.kind === 'arc' && y.a1 - y.a0 >= 359.9) { body += `<circle cx="${y.center[0]}" cy="${-y.center[1]}" r="${y.radius}" fill="none" stroke="${ink}" stroke-width="${sw}"/>`; continue; }
    if (y.kind === 'arc') { body += `<path d="${arcPath(y.center, y.radius, y.a0, y.a1, false)}" fill="none" stroke="${ink}" stroke-width="${sw}"/>`; continue; }
    if (y.sector && y.a1 - y.a0 >= 359.9) { body += `<circle cx="${y.center[0]}" cy="${-y.center[1]}" r="${y.radius}" fill="${fill}"/>`; continue; }
    if (y.sector) { body += `<path d="${arcPath(y.center, y.radius, y.a0, y.a1, true)}" fill="${fill}"/>`; continue; }
    const d = y.points.map((p, i) => (i ? 'L' : 'M') + P(p)).join(' ') + (y.closed ? ' Z' : '');
    body += `<path d="${d}" fill="${fill}" stroke="${y.kind === 'lines' ? ink : 'none'}" stroke-width="${sw}"/>`;
  }
  return `<svg viewBox="${x0 - pad} ${-(y1 + pad)} ${w} ${h}" preserveAspectRatio="xMidYMid meet">${body}</svg>`;
}

/** Choices for a new symbol from the card: the Describe panel's, or the card's when a symbol exists. */
function symbolChoice() {
  const ps = state.result?.spec?.planSymbol;
  return {
    show: ps?.show || document.querySelector('input[name=symbolShow]:checked')?.value || 'only',
    as: ps?.as || document.querySelector('input[name=symbolAs]:checked')?.value || 'lines',
  };
}

function sendSymbol(action, extra = {}) {
  if (state.busy) { toast('Busy · try again when the AI is done.'); return; }
  send('symbol', { action, ...symbolChoice(), ...extra });
}

/** Coarse / Medium / Fine: shown only when the family sets detail levels. */
function setDetail(level) {
  state.detail = level;
  document.querySelectorAll('#viewModes button[data-detail]').forEach(b => b.classList.toggle('on', b.dataset.detail === level));
  preview?.setDetail?.(level);
}

function renderDetailSwitch() {
  const spec = state.result?.spec;
  const used = !!spec && ((spec.solids || []).some(s => s.detail) || (spec.symbols || []).some(y => y.detail));
  document.querySelectorAll('#viewModes [data-detail], #detailGap').forEach(e => e.classList.toggle('hidden', !used));
  if (!used && state.detail && state.detail !== 'fine') setDetail('fine');
}

function renderParams() {
  const spec = state.result.spec;
  const list = $('paramList');
  list.innerHTML = '';
  if (spec.mode === 'complex' && !spec.editExisting) {
    const note = document.createElement('div');
    note.className = 'param-mode-note';
    note.textContent = 'Type info (non-flexing) · saved to Revit Type Properties';
    list.appendChild(note);
  }
  const groups = [
    ['Dimensions', p => p.kind === 'length' || p.kind === 'angle'],
    ['Values', p => p.kind === 'number' || p.kind === 'integer'],
    ['Materials', p => p.kind === 'material'],
    ['Other', p => p.kind === 'yesno' || p.kind === 'text'],
  ];
  for (const [label, pick] of groups) {
    const ps = spec.parameters.filter(pick);
    if (!ps.length) continue;
    const head = document.createElement('button');
    head.className = 'pgroup' + (state.closedGroups.has(label) ? ' closed' : '');
    head.innerHTML = `<span>${label} · ${ps.length}</span>`;
    head.onclick = () => { head.classList.toggle('closed'); state.closedGroups[head.classList.contains('closed') ? 'add' : 'delete'](label); };
    const body = document.createElement('div');
    body.className = 'pbody';
    for (const p of ps) body.appendChild(paramRow(p));
    list.append(head, body);
  }
}

function paramRow(p) {
  const row = document.createElement('div');
  row.className = 'prow';
  row.dataset.param = p.name;
  const v = currentValue(p);
  const fromTable = (state.result.spec.lookups || []).find(l => (l.columns || []).some(c => String(c).toLowerCase() === p.name.toLowerCase()));
  const tag = p.formula ? '<span class="fx">ƒx</span>' : fromTable ? '<span class="fx" title="From the lookup table">Table</span>' : `<span class="inst">${p.instance ? 'Instance' : 'Type'}</span>`;
  row.innerHTML = `<div class="ptop"><span class="pname"><span class="rename"></span></span><span class="pval"></span>${tag}</div>`;
  const nameEl = row.querySelector('.rename');
  nameEl.textContent = p.name; nameEl.title = 'Click to rename';
  nameEl.onclick = () => renamePrompt('renameParam', p.name);
  row.querySelector('.pval').textContent = G.formatValue(p, v, units());
  if (p.formula) {
    const f = document.createElement('div'); f.className = 'pformula'; f.textContent = '= ' + p.formula; row.appendChild(f);
    return row;
  }
  if (fromTable) {
    const f = document.createElement('div'); f.className = 'pformula'; f.textContent = `From ${fromTable.name} by ${fromTable.key}`; row.appendChild(f);
    return row;
  }
  const keyOf = (state.result.spec.lookups || []).find(l => String(l.key).toLowerCase() === p.name.toLowerCase());
  if (p.kind === 'yesno') {
    const on = v === true || v === 1 || (typeof v === 'string' && !['no', 'false', 'off', '0'].includes(v.trim().toLowerCase())) || v === undefined || v === null;
    const sw = document.createElement('button');
    sw.className = 'sw pswitch' + (on ? '' : ' off'); sw.setAttribute('aria-label', p.name); sw.setAttribute('role', 'switch'); sw.setAttribute('aria-checked', String(on));
    row.querySelector('.pval').replaceWith(sw);
    sw.onclick = () => {
      if (state.busy) { toast('Busy · try again when the AI is done.'); return; }
      const next = sw.classList.contains('off');
      sw.classList.toggle('off', !next); sw.setAttribute('aria-checked', String(next));
      state.overrides[p.name] = next;
      liveUpdate();
      send('setParam', { type: state.typeName, name: p.name, value: next });
    };
    return row;
  }
  if (p.kind === 'text') {
    const ctl = document.createElement('div'); ctl.className = 'pctl info-ctl';
    const box = document.createElement('input');
    box.type = 'text'; box.value = v == null ? '' : String(v);
    box.addEventListener('change', () => {
      if (state.busy) { toast('Busy · try again when the AI is done.'); return; }
      send('setParam', { type: state.typeName, name: p.name, value: box.value });
    });
    ctl.appendChild(box);
    row.appendChild(ctl);
    return row;
  }
  if (!['length', 'angle', 'number', 'integer'].includes(p.kind)) return row;

  if (state.result.spec.mode === 'complex' && !state.result.spec.editExisting) {
    const ctl = document.createElement('div'); ctl.className = 'pctl info-ctl';
    const box = document.createElement('input');
    box.type = 'number'; box.step = p.kind === 'integer' ? 1 : 'any';
    box.value = round(toDisplay(p, Number(v)));
    const unit = p.kind === 'angle' ? '°' : p.kind === 'length' ? (units() === 'imperial' ? 'in' : 'mm') : '';
    box.title = unit;
    box.addEventListener('change', () => commit(p, fromDisplay(p, Number(box.value))));
    ctl.appendChild(box);
    if (unit) { const u = document.createElement('span'); u.className = 'hint'; u.textContent = unit; ctl.appendChild(u); }
    row.appendChild(ctl);
    return row;
  }

  const r = G.sliderRange(p, Number(v));
  const ctl = document.createElement('div'); ctl.className = 'pctl';
  const slider = document.createElement('input');
  slider.type = 'range'; slider.min = r.min; slider.max = r.max; slider.step = r.step; slider.value = v;
  slider.setAttribute('aria-label', p.name);
  const box = document.createElement('input');
  box.type = 'number'; box.step = p.kind === 'length' && units() === 'imperial' ? 0.0625 : r.step;
  box.value = round(toDisplay(p, Number(v)));
  box.title = p.kind === 'length' ? (units() === 'imperial' ? 'inches' : 'mm') : '';
  ctl.append(slider, box);
  row.appendChild(ctl);
  if (typeof p.min === 'number' || typeof p.max === 'number') {
    const unit = p.kind === 'angle' ? '°' : p.kind === 'length' ? (units() === 'imperial' ? '"' : ' mm') : '';
    const f = x => (typeof x === 'number' ? round(toDisplay(p, x)) + unit : '…');
    const hint = document.createElement('div'); hint.className = 'pformula'; hint.textContent = `Safe range ${f(p.min)} – ${f(p.max)}`;
    row.appendChild(hint);
  }
  if (keyOf) {
    const hint = document.createElement('div'); hint.className = 'pformula';
    hint.textContent = `Sizes ${Object.keys(keyOf.rows || {}).join(', ')} · drives ${(keyOf.columns || []).join(', ')}`;
    row.appendChild(hint);
  }
  paintFill(slider);

  const live = mm => {
    state.overrides[p.name] = mm;
    if (mm > Number(slider.max)) slider.max = Math.ceil(mm * 1.5);
    slider.value = mm; paintFill(slider);
    box.value = round(toDisplay(p, mm));
    liveUpdate();
  };
  slider.addEventListener('input', () => live(Number(slider.value)));
  slider.addEventListener('change', () => commit(p, Number(slider.value)));
  box.addEventListener('input', () => { const mm = fromDisplay(p, Number(box.value)); if (isFinite(mm)) live(mm); });
  box.addEventListener('change', () => commit(p, fromDisplay(p, Number(box.value))));
  return row;
}

function paintFill(slider) {
  const pct = ((slider.value - slider.min) / (slider.max - slider.min || 1)) * 100;
  slider.style.setProperty('--fill', `${Math.max(0, Math.min(100, pct))}%`);
}

let liveFrame = 0;
function liveUpdate() {
  cancelAnimationFrame(liveFrame);
  liveFrame = requestAnimationFrame(() => {
    const scene = G.resolveScene(state.result.spec, state.typeName, state.overrides);
    setPartScene(scene, true);
    preview.show(scene, { keepCamera: true });
    renderSizeCheck(scene);
    updateHud(scene);
    for (const p of state.result.spec.parameters) {
      const el = document.querySelector(`.prow[data-param="${CSS.escape(p.name)}"] .pval`);
      if (el && scene.values[p.name] !== undefined) el.textContent = G.formatValue(p, scene.values[p.name], units());
    }
    document.querySelectorAll('.prow').forEach(r => r.classList.toggle('bad', scene.errors.length > 0 && r.dataset.param in state.overrides));
    $('statusLine').textContent = scene.errors.length ? `This value breaks the family: ${scene.errors[0]}` : 'Live preview · release to keep the value';
  });
}

function commit(p, mm) {
  if (!isFinite(mm)) return;
  if (state.busy) { toast('Busy · try again when the AI is done.'); return; }
  send('setParam', { type: state.typeName, name: p.name, value: mm });
}

// ---------------------------------------------------------------- inspector

/** MEP connectors: domain and system, size and the parameters that drive it. */
const CONNECTOR_COLORS = { duct: '#378ADD', pipe: '#D85A30', electrical: '#BA7517', cabletray: '#7F77DD', conduit: '#7F77DD' };
function renderConnectors() {
  const spec = state.result.spec, list = $('connList');
  const cs = spec.connectors || [];
  $('connBox').classList.toggle('hidden', cs.length === 0);
  $('connCount').textContent = cs.length;
  list.innerHTML = '';
  const scene = state.result.scene?.scenes?.[state.typeName];
  cs.forEach((c, i) => {
    const r = scene?.connectors?.[i] || {};
    const domain = String(c.domain || 'duct').toLowerCase();
    const title = { duct: 'Duct', pipe: 'Pipe', electrical: 'Electrical', cabletray: 'Cable tray', conduit: 'Conduit' }[domain] || domain;
    const sys = c.label || (c.system ? String(c.system).replace(/([a-z])([A-Z])/g, '$1 $2') : '');
    const size = r.diameter ? `Ø ${Math.round(r.diameter)}` : r.width ? `${Math.round(r.width)} × ${Math.round(r.height)}` : '';
    const params = [c.diameter, c.width, c.height].filter(v => typeof v === 'string' && isNaN(Number(v)));
    const row = document.createElement('div'); row.className = 'mrow';
    row.innerHTML = '<span class="swatch round"></span><div class="mtext"><span></span><small></small></div>';
    row.querySelector('.swatch').style.background = CONNECTOR_COLORS[domain] || '#378ADD';
    row.querySelector('.mtext span').textContent = sys ? `${title} · ${sys}` : title;
    row.querySelector('small').textContent = [size, params.join(', '), typeof c.direction === 'string' ? `faces ${c.direction}` : c.direction ? 'faces along its end' : ''].filter(Boolean).join(' · ');
    list.appendChild(row);
  });
}

function renderMaterials() {
  const spec = state.result.spec;
  const use = G.materialUsage(spec);
  const list = $('matList');
  list.innerHTML = '';
  $('matCount').textContent = spec.materials.length;
  for (const m of spec.materials) {
    const row = document.createElement('div'); row.className = 'mrow';
    row.innerHTML = `<span class="swatch"></span><div class="mtext"><span class="rename"></span><small></small></div>`;
    row.querySelector('.swatch').style.background = m.color;
    const n = row.querySelector('.rename'); n.textContent = m.name; n.title = 'Click to rename';
    n.onclick = () => renamePrompt('renameMaterial', m.name);
    const u = use[m.name] || [];
    row.querySelector('small').textContent = `${m.param ? m.param + ' · ' : ''}${u.length > 3 ? u.slice(0, 3).join(', ') + ` +${u.length - 3}` : u.join(', ') || 'unused'}`;
    list.appendChild(row);
  }
}

// ---------------------------------------------------------------- fidelity

// ---------------------------------------------------------------- AI check


/** Load an image from a data URL. */
const loadImg = url => new Promise(res => { const i = new Image(); i.onload = () => res(i); i.onerror = () => res(null); i.src = url; });

/** Reference on the left, render on the right, same height, in one JPEG. */
async function sideBySide(refUrl, renderUrl, h = 800) {
  const [a, b] = await Promise.all([loadImg(refUrl), loadImg(renderUrl)]);
  if (!a || !b) return renderUrl;
  const wa = Math.min(1400, Math.round(a.width * h / a.height)), wb = Math.min(1400, Math.round(b.width * h / b.height)), gap = 16;
  const c = document.createElement('canvas');
  c.width = wa + gap + wb; c.height = h;
  const g = c.getContext('2d');
  g.fillStyle = '#ffffff'; g.fillRect(0, 0, c.width, c.height);
  g.drawImage(a, 0, 0, wa, h);
  g.fillStyle = '#c9a96e'; g.fillRect(wa + gap / 2 - 1, 0, 2, h);
  g.drawImage(b, wa + gap, 0, wb, h);
  return c.toDataURL('image/jpeg', 0.85);
}

/** The AI check's renders: clean views, same-angle pairs with the references, close-ups. */
async function takeShots(m) {
  const urls = [], shown = [];
  const names = { '3d': '3D', front: 'Front', side: 'Side', plan: 'Top' };
  for (const sh of m.shots) {
    let url = null;
    try { url = preview ? preview.shot(sh, 1200) : null; } catch (e) { url = null; }
    const ref = Number.isInteger(sh.ref) ? state.references[sh.ref] : null;
    if (url && ref) url = await sideBySide(ref.dataUrl, url);
    urls.push(url);
    if (url) shown.push({ view: ref ? `Ref ${sh.ref + 1} | match` : sh.focus ? 'Close-up' : names[sh.view] || 'View', url });
  }
  state.pendingShots = shown;
  send('snapshot', { id: m.id, dataUrls: urls });
}

const ALL_MANUAL_OPTION = 'All parameters adjustable manually';

function paramScopeValue() {
  return document.querySelector('input[name=paramScope]:checked')?.value || 'ask';
}

/** Critical questions asked before the one design attempt; supports both single-select and multi-select (parametric control). */
function renderQuestions() {
  const qs = state.preQuestions || [];
  $('questionsCard').classList.toggle('hidden', !qs.length);
  $('qCount').textContent = qs.length ? `${qs.length} question${qs.length > 1 ? 's' : ''}` : '';
  $('btnAnswer').textContent = state.describeMode === 'edit' ? 'Edit family' : 'Build';
  const box = $('questionList');
  box.innerHTML = '';
  for (const q of qs) {
    const item = document.createElement('div');
    item.className = 'qitem';
    item.innerHTML = `<p>${esc(q.question)}</p><div class="qopts"></div><input placeholder="${q.multi ? 'Add custom parameter names, comma-separated' : 'Or type your answer'}" class="hidden">`;
    const opts = item.querySelector('.qopts'), other = item.querySelector('input');

    if (q.multi) {
      const defaults = (q.assumedList && q.assumedList.length)
        ? q.assumedList
        : (q.options || []).filter(o => o !== ALL_MANUAL_OPTION).slice(0, 3);
      const picked = new Set(defaults);
      let allManual = false;
      const buttons = new Map();

      const syncMulti = () => {
        for (const [opt, btn] of buttons.entries()) {
          const on = opt === ALL_MANUAL_OPTION ? allManual : (!allManual && picked.has(opt));
          btn.classList.toggle('on', on);
          const mark = btn.querySelector('.qcheck');
          if (mark) mark.textContent = on ? '✓ ' : '+ ';
        }
        const extraText = !other.classList.contains('hidden') ? other.value.trim() : '';
        let answer = '';
        if (allManual) answer = ALL_MANUAL_OPTION;
        else {
          const list = [...picked];
          if (extraText) list.push(extraText);
          answer = list.join(', ');
        }
        state.answers[q.id] = { id: q.id, question: q.question, answer };
      };

      for (const o of q.options || []) {
        const b = document.createElement('button');
        const isAll = o.toLowerCase() === ALL_MANUAL_OPTION.toLowerCase();
        if (isAll) b.classList.add('all-opt');
        const isAssumed = !isAll && defaults.includes(o);
        b.innerHTML = `<span class="qcheck"></span>${esc(o)}` + (isAssumed ? '<span class="assumed">main</span>' : '');
        b.onclick = () => {
          if (isAll) {
            allManual = !allManual;
            if (!allManual && picked.size === 0) defaults.forEach(d => picked.add(d));
          } else {
            allManual = false;
            if (picked.has(o)) picked.delete(o); else picked.add(o);
          }
          syncMulti();
        };
        opts.appendChild(b);
        buttons.set(isAll ? ALL_MANUAL_OPTION : o, b);
      }
      const ob = document.createElement('button');
      ob.dataset.other = '1';
      ob.textContent = '+ Custom…';
      ob.onclick = () => {
        const open = other.classList.toggle('hidden');
        ob.classList.toggle('on', !open);
        if (!open) { allManual = false; other.focus(); }
        syncMulti();
      };
      opts.appendChild(ob);
      other.oninput = () => { if (other.value.trim()) allManual = false; syncMulti(); };
      syncMulti();
      box.appendChild(item);
      continue;
    }

    const pick = (btn, val) => {
      state.answers[q.id] = { id: q.id, question: q.question, answer: val };
      opts.querySelectorAll('button').forEach(b => b.classList.toggle('on', b === btn));
    };
    for (const o of q.options || []) {
      const b = document.createElement('button');
      b.dataset.val = o;
      b.innerHTML = esc(o) + (o === q.assumed ? '<span class="assumed">best guess</span>' : '');
      b.onclick = () => { other.classList.add('hidden'); pick(b, o); };
      opts.appendChild(b);
      if (o === (q.assumed || q.options[0])) pick(b, o);
    }
    const ob = document.createElement('button');
    ob.dataset.other = '1';
    ob.textContent = 'Other…';
    ob.onclick = () => { other.classList.remove('hidden'); other.focus(); pick(ob, other.value.trim()); };
    opts.appendChild(ob);
    other.oninput = () => { state.answers[q.id] = { id: q.id, question: q.question, answer: other.value.trim() }; };
    box.appendChild(item);
  }
}

function answerQuestions() {
  const qs = state.preQuestions || [];
  const answers = qs.map(q => state.answers[q.id]).filter(a => a && a.answer);
  if (!answers.length) { toast('Pick at least one parameter or answer first, or skip to use best guesses.'); return; }
  if (state.describeMode === 'edit') startEdit({ answers });
  else startGenerate({ answers });
}

/** Generate, with the Describe screen's choices; answers or skipQuestions after the questions step. */
function startGenerate(extra = {}) {
  state.steps = []; state.created = false;
  $('familyName').dataset.touched = '';
  state.preQuestions = []; renderQuestions();
  state.suggestions = []; renderSuggestions();
  send('generate', {
    description: $('description').value, units: units(),
    mode: document.querySelector('input[name=mode]:checked').value,
    paramScope: paramScopeValue(),
    mainParams: $('mainParamsInput').value.trim(),
    category: $('category').value, simplifiedPlan: $('simplifiedPlan').checked,
    partType: $('partTypeBox').classList.contains('hidden') ? '' : $('partType').value,
    references: state.references,
    typeTable: state.typeTable || '',
    symbol: {
      source: document.querySelector('input[name=symbolSource]:checked')?.value || 'none',
      show: document.querySelector('input[name=symbolShow]:checked')?.value || 'only',
      as: document.querySelector('input[name=symbolAs]:checked')?.value || 'lines',
      references: state.symbolRefs,
    },
    ...extra,
  });
}

function renderChanges() {
  const c = state.result?.changes, r = state.review;
  $('changesBox').classList.toggle('hidden', !c);
  if (!c) return;
  const li = (cls, t) => `<li class="${cls}">${esc(t)}</li>`;
  const items = [...(c.added || []).map(t => li('add', t)), ...(c.changed || []).map(t => li('chg', t)), ...(c.removed || []).map(t => li('del', t))];
  $('changeList').innerHTML = items.length ? items.slice(0, 12).join('') + (items.length > 12 ? `<li class="chg">${items.length - 12} more</li>` : '') : '<li class="chg">Nothing changed in the spec</li>';
  const note = $('requestNote');
  const met = r && r.requestMet !== undefined && r.requestMet !== null;
  note.classList.toggle('hidden', !met);
  if (met) {
    note.className = 'request-note ' + (r.requestMet ? 'ok' : 'bad');
    note.textContent = (r.requestMet ? '✓ ' : '⚠ ') + (r.requestNote || (r.requestMet ? 'Matches your request.' : "Doesn't fully match your request."));
  }
}

/** Live: recomputed from the current preview scene, so sliders update it too. */
function renderSizeCheck(scene) {
  const dims = state.result?.spec?.drawingDims || [];
  $('sizeFold').classList.toggle('hidden', !dims.length);
  if (!dims.length) return;
  scene = scene || state.result.scene.scenes[state.typeName];
  const rows = G.sizeCheck(dims, scene?.objects || []);
  const bad = rows.filter(r => !r.ok).length;
  $('sizeBadge').textContent = bad;
  $('sizeBadge').classList.toggle('hidden', !bad);
  $('sizeCount').textContent = bad ? '' : `${rows.length} match`;
  if (bad && !state.sizeFoldTouched) $('sizeFold').open = true;
  const f = (v, r) => (v === null || v === undefined ? '–' : /\.count$/i.test(r.measure || '') ? String(v) : G.formatLength(v, units()));
  $('sizeTable').innerHTML = `<colgroup><col style="width:40%"><col><col><col style="width:22px"></colgroup>
    <tr><th>Dimension</th><th style="text-align:right">Drawing</th><th style="text-align:right">Family</th><th></th></tr>` +
    rows.map(r => `<tr class="${r.ok ? '' : 'bad'}" title="${esc(r.measure)}"><td>${esc(r.label)}${r.note ? `<small>${esc(r.note)}</small>` : ''}</td>
      <td class="num">${f(r.drawing, r)}</td><td class="num">${f(r.family, r)}</td><td class="st ${r.ok ? 'ok' : 'bad'}">${r.ok ? '✓' : '⚠'}</td></tr>`).join('');
  $('sizeHint').textContent = bad ? 'Change with AI can fix the mismatches.' : '';
}

function renderNativeFlex(checks, title = 'Native type measurements') {
  if (!Array.isArray(checks) || !checks.length) return '';
  const labels = { passed: 'Passed', failed: 'Failed', unsupported: 'Unsupported' };
  const statuses = Object.keys(labels);
  const known = checks.filter(check => check && statuses.includes(check.status));
  if (!known.length) return '';
  const summary = statuses.map(status => {
    const count = known.filter(check => check.status === status).length;
    return count ? `${count} ${labels[status].toLowerCase()}` : '';
  }).filter(Boolean).join(' · ');
  const range = (min, max) => {
    if (![min, max].every(vector => Array.isArray(vector) && vector.length === 3 && vector.every(Number.isFinite))) return '';
    return `${min.map((value, axis) => `${Number(value.toFixed(2))} to ${Number(max[axis].toFixed(2))}`).join(' / ')} mm (X / Y / Z)`;
  };
  const rows = known.map(check => {
    const expected = range(check.expectedMinMm, check.expectedMaxMm);
    const actual = range(check.actualMinMm, check.actualMaxMm);
    const tolerance = Number.isFinite(check.toleranceMm) ? ` · tolerance ${esc(check.toleranceMm)} mm` : '';
    return `<li class="native-flex-${check.status}"><strong>${labels[check.status]}</strong> · ${esc(check.type || 'All types')} · ${esc(check.part || 'Family')}
      ${check.message ? `<div>${esc(check.message)}</div>` : ''}
      ${expected ? `<div>Expected ${esc(expected)}</div>` : ''}
      ${actual ? `<div>Measured ${esc(actual)}${tolerance}</div>` : ''}</li>`;
  }).join('');
  return `<details class="native-flex"${known.some(check => check.status === 'failed') ? ' open' : ''}><summary>${title} · ${summary}</summary><ul>${rows}</ul></details>`;
}

function renderChecks() {
  if (!state.result) return;
  const b = state.result.build, c = state.result.checks, r = state.review;
  const size = c.overallSize ? c.overallSize.map(v => G.formatLength(v, units())).join(' × ') : '–';
  $('buildFacts').innerHTML = b
    ? `<b>Revit</b><span style="color:var(${b.ok ? '--ok' : '--err'})">${b.ok ? 'Built' : 'Failed'} · ${(b.fileBytes / 1048576).toFixed(2)} MB</span>
       <b>Overall</b><span>${size}</span><b>Forms</b><span>${b.formCount}${state.result.spec.mode === 'parametric' ? ` · ${b.lockedFaces} faces locked` : ''}</span>
       <b>Types</b><span>${b.typeCount}</span><b>Template</b><span>${esc(b.template || '')}</span>`
    : `<b>Revit</b><span>Preview only · not built yet</span><b>Overall</b><span>${size}</span>
       <b>Solids</b><span>${c.solidCount}</span><b>Types</b><span>${c.typeCount}</span><b>Params</b><span>${c.parameterCount} (${c.formulaCount} formulas)</span>`;
  const bb = b || { errors: [], warnings: [], passed: [] };
  const flexChecks = Array.isArray(bb.flexChecks) ? bb.flexChecks : [];
  const projectChecks = Array.isArray(bb.projectChecks) ? bb.projectChecks : [];
  const failedFlex = flexChecks.filter(check => check?.status === 'failed').length;
  const failedProject = projectChecks.filter(check => check?.status === 'failed').length;
  if (failedFlex || projectChecks.length) $('buildChecksSection').open = true;
  const list = (cls, title, items) => items && items.length ? `<div class="${cls}"><h4>${title}</h4><ul>${items.map(i => `<li>${esc(i)}</li>`).join('')}</ul></div>` : '';
  $('checks').innerHTML =
    list('err', 'Revit errors', bb.errors) +
    (bb.errors?.length ? '<div class="gap-top"><button type="button" class="ghost-btn sm accent" id="btnReportBuildErr">Send error to support</button></div>' : '') +
    list('err', 'Parametric tests · failed', bb.flexFailures) +
    (bb.flexFailures?.length || bb.flexFixedParts?.length || bb.flexUnverifiedParts?.length ? '<div class="gap-top"><button type="button" class="ghost-btn sm accent" id="btnFixFlex">Fix with AI</button></div>' : '') +
    list('', 'Parametric tests · passed', bb.flexPassed) +
    list('note', 'Parametric tests · unverified', bb.flexSkipped) +
    list('note', 'Parts fixed across tested sizes', bb.flexFixedParts) +
    list('note', 'Parts needing further verification', bb.flexUnverifiedParts) +
    list('', 'Individual part checks', bb.flexPartChecks) +
    renderNativeFlex(flexChecks) +
    renderNativeFlex(projectChecks, 'Scratch-project placement') +
    (r ? list('note', 'Could be better', r.issues) : '') +
    list('note', 'Notes', [...(c.notes || []), ...(bb.warnings || []).filter(w => !bb.flexFailures?.includes(w))]) +
    (bb.toCut?.length ? list('cut', 'To cut in Revit · Modify → Cut Geometry', bb.toCut) : '') +
    (r ? list('', 'Good', r.good) : '') +
    list('', 'Passed', [...(c.passed || []), ...(bb.passed || [])]);
  const repBtn = $('btnReportBuildErr');
  if (repBtn) repBtn.onclick = () => openReportModal((bb.errors || []).join('\n'));
  const flexFix = $('btnFixFlex');
  if (flexFix) {
    flexFix.disabled = state.busy;
    flexFix.onclick = () => send('fixFlex');
  }
  const count = (bb.errors?.length || 0) + (bb.flexFailures?.length || 0) + (r?.issues?.length || 0) +
    (!bb.errors?.length ? failedFlex : 0) + failedProject;
  $('checksBadge').textContent = count;
  $('checksBadge').classList.toggle('hidden', !count);
}

function renamePrompt(type, oldName) {
  if (state.busy) return;
  const n = prompt(`Rename "${oldName}" to:`, oldName);
  if (n && n.trim() && n.trim() !== oldName) send(type, { old: oldName, new: n.trim() });
}

const esc = s => String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

// ---------------------------------------------------------------- build into: open family or template

function onTemplates(m) {
  state.templates = m;
  if (m.active) {
    $('activeInfo').textContent = `Open in Revit: ${m.active}` + (m.activeForms ? ` · already has ${m.activeForms} forms` : '');
  } else {
    $('activeInfo').textContent = 'No family is open in Revit. Open a family template to build into it.';
    if ($('biActive').checked) $('biTemplate').checked = true;
  }
  renderTemplateOptions(true);
}

const sameTemplatePath = (a, b) => !!a && !!b && a.toLowerCase() === b.toLowerCase();

function renderTemplateOptions(allowRemembered = false) {
  const sel = $('templateSelect');
  const spec = state.result?.spec;
  const kind = spec?.templateKind;
  const templates = state.templates?.templates || [];
  const remembered = allowRemembered && !kind && templates.find(t =>
    sameTemplatePath(t.path, state.templates?.remembered) && t.placement?.toLowerCase() === 'non hosted'
    && ['supported', 'experimental'].includes(t.capability));
  const path = state.templateChoice ?? (remembered ? remembered.path : '');
  const previousPath = sel.value;
  const automatic = new Option(kind ? `Automatic · ${kind}` : 'Automatic · default for the category', '');
  sel.replaceChildren(automatic);
  for (const t of templates) sel.add(templateOption(t));
  if (path && !templates.some(t => sameTemplatePath(t.path, path))) {
    const picked = state.pickedTemplate;
    sel.add(templateOption(sameTemplatePath(picked?.path, path) ? picked : { name: path.split(/[\\/]/).pop(), path }));
  }
  sel.value = templates.find(t => sameTemplatePath(t.path, path))?.path ?? path;
  if (previousPath !== sel.value) $('templateCategoryPolicy').value = 'target';
  syncBuildInto();
}

function templateOption(t) {
  const label = [t.name, t.folder, t.placement, t.capability || 'Inspection pending'].filter(Boolean).join(' · ');
  const option = new Option(label, t.path);
  option.title = t.path;
  return option;
}

const isActiveBuild = () => !!state.editTitle || $('biActive').checked;
function templateReviewToken() {
  const token = state.templateMetadata?.result?.reviewToken;
  return typeof token === 'string' && token.length ? token : null;
}

function stopTemplateInspection() {
  const pending = state.templateMetadata;
  if (pending && !pending.result && !pending.cancelled) {
    pending.cancelled = true;
    send('cancelTemplateInspection', { requestId: pending.requestId });
  }
}

function templateLayerOptions() {
  const thicknessInput = $('templateHostThickness');
  preview?.setTemplateLayers({
    host: $('templateShowHost').checked,
    opacity: Number($('templateHostOpacity').value) / 100,
    references: $('templateShowReferences').checked,
    origin: $('templateShowOrigin').checked,
    openings: $('templateShowOpenings').checked,
    dimensions: $('templateShowDimensions').checked,
    thicknessMm: thicknessInput.value !== '' && thicknessInput.validity.valid ? thicknessInput.valueAsNumber : null,
  });
}

function renderTemplateReview(metadata) {
  const source = metadata?.scene;
  const scene = source?.schema === 1 && source.units === 'mm' ? source : null;
  if (scene === state.templateReviewScene) return;
  state.templateReviewScene = scene;
  const thickness = hostThickness(scene, metadata?.placement);
  preview?.setTemplateScene(scene, thickness);
  $('templateReviewLayers').classList.toggle('hidden', !scene);
  const twoD = ['annotation', 'detail'].includes(state.result?.spec?.familyKind);
  const sectionAvailable = !!scene && !twoD && !!scene.host?.length;
  $('sectionView').classList.toggle('hidden', !sectionAvailable);
  if (!sectionAvailable && preview?.view === 'section') setPreviewView(twoD ? 'plan' : 'side');
  if (!scene) return;

  const actualHost = !!scene.host?.length;
  $('templateShowHost').disabled = !actualHost;
  $('templateHostOpacity').disabled = !actualHost;
  $('templateShowReferences').disabled = !scene.references?.length;
  $('templateShowOpenings').disabled = !scene.openings?.length;
  $('templateShowDimensions').disabled = !scene.dimensions?.length;
  $('templateShowOrigin').disabled = !(scene.insertionOrigin || scene.origin);
  $('templateThicknessRow').classList.toggle('hidden', !thickness);
  $('templateHostThickness').value = '';
  $('templateHostThickness').placeholder = thickness ? String(Math.round(thickness.valueMm * 10) / 10) : '';
  const summary = $('templateSceneSummary');
  const native = actualHost ? 'Host geometry extracted from Revit.' : 'Revit did not expose host geometry.';
  summary.textContent = [native, ...(scene.notes || [])].join(' ');
  const values = (scene.parameters || []).map(p => [p.label, p.text ?? 'Value unavailable']);
  for (const d of scene.dimensions || []) {
    if (d.points?.length > 1) continue;
    const value = d.text || (Number.isFinite(d.valueMm) ? `${Math.round(d.valueMm * 10) / 10} mm` : null);
    if (value) values.push([d.label, value]);
  }
  const facts = $('templateSceneFacts');
  facts.replaceChildren();
  for (const [label, value] of values) {
    const term = document.createElement('dt');
    term.textContent = label;
    const definition = document.createElement('dd');
    definition.textContent = value;
    facts.append(term, definition);
  }
  templateLayerOptions();
}

function canRequestProjectCheck() {
  const meta = state.templateMetadata?.result;
  return !isActiveBuild() && !!templateReviewToken() &&
    (meta?.placement === 'wall based' && ['OST_Doors', 'OST_Windows'].includes(meta.targetBuiltInCategory) ||
     meta?.placement === 'ceiling based' && meta.targetBuiltInCategory === 'OST_DuctTerminal');
}

function syncBuildInto() {
  const active = isActiveBuild();
  const path = $('templateSelect').value;
  $('buildIntoOptions').classList.toggle('hidden', !!state.editTitle);
  $('templateRow').classList.toggle('hidden', active);
  $('activeInfo').classList.toggle('hidden', !active && !!state.templates?.active);
  $('templatePolicyRow').classList.toggle('hidden', active || !path);
  const spec = state.result?.spec;
  const category = state.result?.targetCategory || spec?.builtInCategory || spec?.category || 'Generic Models';
  const target = $('templateCategoryPolicy').options[0];
  target.textContent = `Apply ${category}`;
  target.title = spec?.builtInCategory || category;
  const template = (state.templates?.templates || []).find(t => sameTemplatePath(t.path, path))
    ?? (sameTemplatePath(state.pickedTemplate?.path, path) ? state.pickedTemplate : null);
  const hint = $('templateBuildHint');
  const inspection = $('templateInspection');
  if (active || !spec) {
    stopTemplateInspection();
    state.templateMetadata = null;
    inspection.classList.add('hidden');
    renderTemplateReview(null);
    syncActions();
    return;
  }
  const categoryPolicy = path ? $('templateCategoryPolicy').value : 'target';
  const key = JSON.stringify([path, categoryPolicy, units(), spec.category, spec.builtInCategory, spec.familyKind, spec.templateKind, spec.editExisting]);
  if (state.templateMetadata?.key !== key) {
    stopTemplateInspection();
    const requestId = String(++state.templateMetadataSequence);
    state.templateMetadata = { key, requestId };
    send('inspectTemplateMetadata', { requestId, path: path || null, categoryPolicy });
  }
  const { result, cancelled } = state.templateMetadata;
  if (result) {
    const name = result.path?.split(/[\\/]/).pop() || template?.name;
    hint.textContent = [name, result.category, result.placement, result.capability, result.error]
      .filter(Boolean).join(' · ');
  } else {
    hint.textContent = cancelled ? 'Template inspection cancelled.' : 'Inspecting template…';
  }
  const button = $('templateInspectionCancel');
  button.textContent = result || cancelled ? 'Inspect again' : 'Cancel inspection';
  inspection.classList.remove('hidden');
  renderTemplateReview(result);
  syncActions();
}

function onTemplateMetadata(m) {
  const pending = state.templateMetadata;
  if (!pending || m.requestId !== pending.requestId || pending.cancelled) return;
  pending.result = m;
  syncBuildInto();
}

function toggleTemplateInspection() {
  if (state.templateMetadata?.result || state.templateMetadata?.cancelled) state.templateMetadata = null;
  else stopTemplateInspection();
  syncBuildInto();
}

function onTemplatePicked(m) {
  state.templateChoice = m.path;
  state.pickedTemplate = m;
  $('biTemplate').checked = true;
  renderTemplateOptions();
}

function create() {
  if (state.busy || !state.result) return;
  const active = isActiveBuild();
  if (active && !state.editTitle) {
    if (!state.templates?.active) { toast('Open a family template in Revit first, or choose Template.'); return; }
    if (state.templates.activeForms > 0 && !confirm(`"${state.templates.active}" already has ${state.templates.activeForms} forms. Add this family to it anyway?`)) return;
  }
  const firstScene = state.result?.scene?.scenes?.[state.result.scene.types[0]];
  const fb = firstScene ? G.fitBox(firstScene.objects) : null;
  $('revitSizeBox').classList.add('hidden');
  const templatePath = active ? '' : $('templateSelect').value;
  const reviewToken = active ? null : templateReviewToken();
  if (!active && !reviewToken) { toast('Inspect a compatible template before building.'); return; }
  send('create', {
    expectedSize: fb && !fb.empty ? fb.size.map(v => Math.round(v * 10) / 10) : null,
    simplifiedPlan: $('simplifiedPlan').checked,
    familyName: $('familyName').value, folder: $('saveFolder').value,
    buildInto: active ? 'active' : 'template', templatePath,
    ...(!active && { categoryPolicy: templatePath ? $('templateCategoryPolicy').value : 'target', reviewToken }),
    ...(canRequestProjectCheck() && $('projectCheck').checked && { projectCheck: true }),
  });
}

// ---------------------------------------------------------------- history

function renderHistory() {
  const items = state.history;
  $('recentSection').classList.toggle('hidden', !items.length);
  for (const [el, cls] of [[$('recentGrid'), 'grid'], [$('recentList'), 'list']]) {
    el.innerHTML = '';
    for (const h of items) {
      const card = document.createElement('div');
      card.className = 'recent-card';
      card.tabIndex = 0;
      card.title = h.description || h.name;
      const img = document.createElement('div');
      img.className = 'img';
      if (h.thumbnail) img.style.backgroundImage = `url("${h.thumbnail}")`;
      const text = document.createElement('div');
      text.style.minWidth = '0';
      const n = document.createElement('div'); n.className = 'n'; n.textContent = h.name;
      const d = document.createElement('div'); d.className = 'd';
      d.textContent = [h.category, new Date(h.savedAt).toLocaleDateString()].filter(Boolean).join(' · ');
      text.append(n, d);
      const x = document.createElement('button'); x.className = 'x'; x.textContent = '✕'; x.title = 'Remove from history';
      x.onclick = e => { e.stopPropagation(); if (confirm(`Remove "${h.name}" from history? The .rfa file is not deleted.`)) send('deleteHistory', { id: h.id }); };
      card.append(img, text, x);
      card.onclick = () => send('openHistory', { id: h.id });
      card.onkeydown = e => { if (e.key === 'Enter') card.click(); };
      el.appendChild(card);
    }
    if (!items.length && cls === 'list') el.innerHTML = '<p class="hint">Families appear here after Create family.</p>';
  }
}

function onHistoryOpened(m) {
  $('description').value = m.description || '';
  document.querySelector(`input[name=units][value=${m.units === 'imperial' ? 'imperial' : 'metric'}]`).checked = true;
  $('familyName').value = m.name; $('familyName').dataset.touched = '1';
  state.created = !!m.rfaPath;
  $('recentDrawer').classList.add('hidden');
}

// ================================================================ references and sketch

function readFiles(files, target, render) {
  for (const f of files) {
    if (!f.type.startsWith('image/')) { toast(`${f.name} is not an image.`); continue; }
    if (f.size > 15 * 1024 * 1024) { toast(`${f.name} is larger than 15 MB.`); continue; }
    const r = new FileReader();
    r.onload = () => downscale(r.result, 2000).then(url => { target.push({ name: f.name || 'pasted.png', dataUrl: url }); render(); });
    r.readAsDataURL(f);
  }
}

function downscale(dataUrl, maxSide) {
  return new Promise(resolve => {
    const img = new Image();
    img.onload = () => {
      const k = Math.min(1, maxSide / Math.max(img.width, img.height));
      if (k >= 1 && dataUrl.length < 4e6) return resolve(dataUrl);
      const c = document.createElement('canvas');
      c.width = Math.round(img.width * k); c.height = Math.round(img.height * k);
      const g = c.getContext('2d'); g.fillStyle = '#fff'; g.fillRect(0, 0, c.width, c.height); g.drawImage(img, 0, 0, c.width, c.height);
      resolve(c.toDataURL('image/jpeg', 0.9));
    };
    img.onerror = () => resolve(dataUrl);
    img.src = dataUrl;
  });
}

function renderThumbs(listEl, refs, countEl) {
  listEl.innerHTML = '';
  refs.forEach((r, i) => {
    const d = document.createElement('div'); d.className = 'thumb'; d.title = r.name;
    const img = document.createElement('img'); img.src = r.dataUrl; d.appendChild(img);
    const x = document.createElement('button'); x.textContent = '✕'; x.title = 'Remove';
    x.onclick = () => { refs.splice(i, 1); renderThumbs(listEl, refs, countEl); };
    d.appendChild(x); listEl.appendChild(d);
  });
  if (countEl) countEl.textContent = refs.length ? `${refs.length} reference${refs.length > 1 ? 's' : ''} attached` : 'or paste / drop images';
}
const renderMainThumbs = () => renderThumbs($('thumbs'), state.references, $('refCount'));
const renderChangeThumbs = () => renderThumbs($('changeThumbs'), state.changeRefs, null);

function wireDrop(el, target, render) {
  el.addEventListener('dragover', e => { e.preventDefault(); el.classList.add('drag'); });
  el.addEventListener('dragleave', () => el.classList.remove('drag'));
  el.addEventListener('drop', e => { e.preventDefault(); el.classList.remove('drag'); readFiles(e.dataTransfer.files, target, render); });
}

document.addEventListener('paste', e => {
  const files = [...(e.clipboardData?.items || [])].filter(i => i.kind === 'file').map(i => i.getAsFile()).filter(Boolean);
  if (!files.length) return;
  e.preventDefault();
  if (state.view === 'review') { readFiles(files, state.changeRefs, renderChangeThumbs); $('aiFold').open = true; }
  else readFiles(files, state.references, renderMainThumbs);
});

const sketch = (() => {
  const canvas = $('sketchCanvas'), g = canvas.getContext('2d');
  let tool = 'pen', strokes = [], drawing = null, background = null, onDone = null, vector = null, half = null, halfCount = 0;
  const pos = e => { const r = canvas.getBoundingClientRect(); return [(e.clientX - r.left) * canvas.width / r.width, (e.clientY - r.top) * canvas.height / r.height]; };
  function redraw() {
    g.fillStyle = '#fff'; g.fillRect(0, 0, canvas.width, canvas.height);
    if (background) {
      const k = Math.min(canvas.width / background.width, canvas.height / background.height);
      g.drawImage(background, (canvas.width - background.width * k) / 2, (canvas.height - background.height * k) / 2, background.width * k, background.height * k);
    }
    if (vector) vector.draw(g, canvas.width, canvas.height);
    for (const s of strokes.concat(drawing ? [drawing] : [])) paint(s);
    for (const s of halfPreview()) paint(s);
  }
  /**
   * Half circle: click one end of the flat edge, click the other end (or drag), then move the mouse to the side the
   * curve should bulge and click. It becomes an arc plus its flat edge, so the paint bucket can fill it.
   */
  function halfStrokes(h, color, width) {
    const [p1, p2] = [h.p1, h.p2], d = [p2[0] - p1[0], p2[1] - p1[1]];
    const len = Math.hypot(d[0], d[1]);
    if (len < 8) return [];
    const th = Math.atan2(d[1], d[0]) * 180 / Math.PI, c = [(p1[0] + p2[0]) / 2, (p1[1] + p2[1]) / 2];
    const side = h.side || 1;
    const [a0, a1] = side > 0 ? [th, th + 180] : [th + 180, th + 360];
    return [
      { tool: 'arc', color, width, pts: [c], c, r: len / 2, a0, a1 },
      { tool: 'line', color, width, pts: [p1, p2] },
    ];
  }
  function halfPreview() {
    if (!half) return [];
    const color = $('sketchColor').value, width = +$('sketchWidth').value;
    if (half.stage === 1) return half.p2 ? [{ tool: 'line', color, width, pts: [half.p1, half.p2] }] : [];
    return halfStrokes(half, color, width);
  }
  function cancelHalf() { if (!half) return false; half = null; redraw(); return true; }
  function paint(s, ctx = g) {
    ctx.strokeStyle = s.color; ctx.fillStyle = s.color; ctx.lineWidth = s.width; ctx.lineCap = 'round'; ctx.lineJoin = 'round';
    const a = s.pts[0], b = s.pts[s.pts.length - 1];
    ctx.beginPath();
    if (s.tool === 'pen' || s.tool === 'erase') {
      if (s.tool === 'erase') { ctx.strokeStyle = '#fff'; ctx.lineWidth = s.width * 4; }
      s.pts.forEach((p, i) => (i ? ctx.lineTo(p[0], p[1]) : ctx.moveTo(p[0], p[1]))); ctx.stroke();
    } else if (s.tool === 'line' || s.tool === 'arrow') {
      ctx.moveTo(a[0], a[1]); ctx.lineTo(b[0], b[1]); ctx.stroke();
      if (s.tool === 'arrow') {
        const ang = Math.atan2(b[1] - a[1], b[0] - a[0]), L = 10 + s.width * 3;
        ctx.beginPath(); ctx.moveTo(b[0], b[1]);
        ctx.lineTo(b[0] - L * Math.cos(ang - 0.4), b[1] - L * Math.sin(ang - 0.4));
        ctx.lineTo(b[0] - L * Math.cos(ang + 0.4), b[1] - L * Math.sin(ang + 0.4)); ctx.closePath(); ctx.fill();
      }
    } else if (s.tool === 'rect') ctx.strokeRect(a[0], a[1], b[0] - a[0], b[1] - a[1]);
    else if (s.tool === 'circle') { ctx.arc(a[0], a[1], Math.hypot(b[0] - a[0], b[1] - a[1]), 0, 2 * Math.PI); ctx.stroke(); }
    else if (s.tool === 'arc') { ctx.arc(s.c[0], s.c[1], s.r, s.a0 * Math.PI / 180, s.a1 * Math.PI / 180); ctx.stroke(); }
    else if (s.tool === 'fill' && s.sector) {
      const q = s.sector;
      if (q.a1 - q.a0 >= 359.9) ctx.arc(q.c[0], q.c[1], q.r, 0, 2 * Math.PI);
      else { ctx.moveTo(q.c[0], q.c[1]); ctx.arc(q.c[0], q.c[1], q.r, q.a0 * Math.PI / 180, q.a1 * Math.PI / 180); ctx.closePath(); }
      ctx.fill();
    }
    else if (s.tool === 'fill') { s.poly.forEach((p, i) => (i ? ctx.lineTo(p[0], p[1]) : ctx.moveTo(p[0], p[1]))); ctx.closePath(); ctx.fill(); }
    else if (s.tool === 'text') { ctx.font = `${12 + s.width * 4}px Segoe UI, sans-serif`; ctx.fillText(s.text, a[0], a[1]); }
  }
  canvas.addEventListener('pointerdown', e => {
    const p = pos(e);
    const base = { tool, color: $('sketchColor').value, width: +$('sketchWidth').value, pts: [p] };
    if (tool === 'half') {
      if (!half) { half = { p1: p, p2: null, stage: 1 }; canvas.setPointerCapture(e.pointerId); return; }
      if (half.stage === 1) {
        if (Math.hypot(p[0] - half.p1[0], p[1] - half.p1[1]) < 8) return;
        half.p2 = p; half.stage = 2; half.side = 1; redraw(); return;
      }
      const grp = ++halfCount;
      for (const st of halfStrokes(half, base.color, base.width)) strokes.push({ ...st, grp });
      half = null; redraw(); return;
    }
    if (tool === 'text') { const text = prompt('Text (for example "W 1200 mm"):'); if (text) { strokes.push({ ...base, text }); redraw(); } return; }
    if (tool === 'fill') {
      const poly = fillRegion(strokes, p, canvas.width, canvas.height);
      if (!poly) { toast('Click inside a closed area (lines, a box or a circle that close it).'); return; }
      strokes.push({ ...base, poly, sector: G.sectorOf(poly, strokes) }); redraw(); return;
    }
    drawing = base; canvas.setPointerCapture(e.pointerId);
  });
  canvas.addEventListener('pointermove', e => {
    if (half) {
      const p = pos(e);
      if (half.stage === 1) half.p2 = p;
      else {
        const d = [half.p2[0] - half.p1[0], half.p2[1] - half.p1[1]], v = [p[0] - half.p1[0], p[1] - half.p1[1]];
        const cr = d[0] * v[1] - d[1] * v[0];
        if (Math.abs(cr) > 1) half.side = cr > 0 ? 1 : -1;
      }
      redraw(); return;
    }
    if (!drawing) return;
    const p = pos(e);
    if (drawing.tool === 'pen' || drawing.tool === 'erase') drawing.pts.push(p); else drawing.pts[1] = p;
    redraw();
  });
  canvas.addEventListener('pointerup', e => {
    if (half && half.stage === 1) {
      const p = pos(e);
      if (Math.hypot(p[0] - half.p1[0], p[1] - half.p1[1]) >= 8) { half.p2 = p; half.stage = 2; half.side = 1; redraw(); }
      return;
    }
    if (drawing) { strokes.push(drawing); drawing = null; redraw(); }
  });
  document.querySelectorAll('#sketchTools button').forEach(b => b.onclick = () => {
    half = null; tool = b.dataset.tool; document.querySelectorAll('#sketchTools button').forEach(x => x.classList.toggle('on', x === b));
  });
  $('sketchUndo').onclick = () => {
    if (half) { half = null; redraw(); return; }
    const last = strokes.pop();
    while (last && last.grp && strokes.length && strokes[strokes.length - 1].grp === last.grp) strokes.pop();
    redraw();
  };
  $('sketchClear').onclick = () => { strokes = []; half = null; redraw(); };
  $('sketchUse').onclick = () => {
    if (!strokes.length && !background) { toast('Draw something first.'); return; }
    onDone && onDone(canvas.toDataURL('image/png'), strokes.slice());
    $('sketchModal').classList.add('hidden');
  };

  /**
   * Paint bucket: flood-fill the closed area under the click (on the strokes alone), then trace its outline into a
   * polygon, so the fill is a shape that can become a filled region. Null when the area is open to the edge.
   */
  function fillRegion(list, p, w, h) {
    const off = document.createElement('canvas'); off.width = w; off.height = h;
    const gg = off.getContext('2d');
    gg.fillStyle = '#fff'; gg.fillRect(0, 0, w, h);
    for (const s of list) { if (s.tool !== 'text') paint(s, gg); }
    const data = gg.getImageData(0, 0, w, h).data;
    const empty = i => data[i * 4] > 235 && data[i * 4 + 1] > 235 && data[i * 4 + 2] > 235;
    const x0 = Math.round(p[0]), y0 = Math.round(p[1]);
    if (x0 < 0 || y0 < 0 || x0 >= w || y0 >= h || !empty(y0 * w + x0)) return null;
    const mask = new Uint8Array(w * h), stack = [y0 * w + x0];
    mask[y0 * w + x0] = 1;
    while (stack.length) {
      const i = stack.pop(), x = i % w, y = (i - x) / w;
      if (x === 0 || y === 0 || x === w - 1 || y === h - 1) return null;   // leaks to the edge: not closed
      for (const j of [i - 1, i + 1, i - w, i + w]) if (!mask[j] && empty(j)) { mask[j] = 1; stack.push(j); }
    }
    const poly = G.simplifyPath(traceOutline(mask, w, h), 1.5);
    if (poly.length > 3 && Math.hypot(poly[0][0] - poly[poly.length - 1][0], poly[0][1] - poly[poly.length - 1][1]) < 3) poly.pop();
    return poly.length >= 3 ? poly : null;
  }

  /** Moore-neighbour tracing of the filled area's outer boundary, as [x, y] pixel points. */
  function traceOutline(mask, w, h) {
    let start = -1;
    for (let i = 0; i < mask.length; i++) if (mask[i]) { start = i; break; }
    const dirs = [[1, 0], [1, 1], [0, 1], [-1, 1], [-1, 0], [-1, -1], [0, -1], [1, -1]];
    const pts = [];
    let cx = start % w, cy = (start - cx) / w, d = 6, guard = 0;
    const sx = cx, sy = cy;
    do {
      pts.push([cx + 0.5, cy + 0.5]);
      let found = false;
      for (let k = 0; k < 8; k++) {
        const nd = (d + 6 + k) % 8, nx = cx + dirs[nd][0], ny = cy + dirs[nd][1];
        if (nx >= 0 && ny >= 0 && nx < w && ny < h && mask[ny * w + nx]) { cx = nx; cy = ny; d = nd; found = true; break; }
      }
      if (!found) break;
    } while ((cx !== sx || cy !== sy) && ++guard < 200000);
    return pts;
  }



  return {
    cancelHalf,
    open(bgUrl, done, opts = {}) {
      strokes = (opts.strokes || []).slice(); drawing = null; half = null; onDone = done; background = null; vector = opts.vector || null;
      $('sketchErase').classList.toggle('hidden', !!vector);
      document.querySelector('#sketchTools [data-tool=half]').classList.toggle('hidden', !vector);
      if (!vector && tool === 'half') tool = 'pen';
      if (vector && tool === 'erase') tool = 'pen';
      document.querySelectorAll('#sketchTools button').forEach(x => x.classList.toggle('on', x.dataset.tool === tool));
      $('sketchHint').textContent = vector ? vector.hint
        : 'Sketch the shape, write dimensions (for example "W 1200") and point at details. The sketch is attached as a reference.';
      $('sketchUse').textContent = vector ? 'Use as symbol' : 'Attach sketch';
      $('sketchModal').classList.remove('hidden');
      if (bgUrl) { const img = new Image(); img.onload = () => { background = img; redraw(); }; img.src = bgUrl; }
      redraw();
    },
  };
})();

// ================================================================ settings and models

function openSettings() {
  const s = state.settings || {};
  $('setProvider').value = s.provider || 'ClaudeCode';
  $('setClaudePath').value = s.claudePath || '';
  $('setCodexPath').value = s.codexPath || '';
  $('setAntigravityPath').value = s.antigravityPath || '';
  $('setAnthropicKey').value = ''; $('setOpenAiKey').value = '';
  $('anthropicKeyState').textContent = s.hasAnthropicKey ? '· saved' : '· not set';
  $('openAiKeyState').textContent = s.hasOpenAiKey ? '· saved' : '· not set';
  $('setTimeout').value = s.timeoutMinutes || 10;
  const th = document.querySelector(`input[name=setTheme][value=${s.theme || 'dark'}]`); if (th) th.checked = true;
  $('checkResult').textContent = '';
  showProviderFields();
  renderModelSelect(s.model || '');
  if (!state.models[$('setProvider').value]) requestModels();
  $('settingsModal').classList.remove('hidden');
}

function showProviderFields() {
  const p = $('setProvider').value;
  document.querySelectorAll('.provider-fields').forEach(el => el.classList.toggle('hidden', el.dataset.for !== p));
}

function requestModels() {
  $('modelsHint').textContent = 'Asking the provider for its models…';
  send('listModels', { provider: $('setProvider').value });
}

function onModels(m) {
  state.models[m.provider] = m.models || [];
  if ($('setProvider').value !== m.provider) return;
  const keep = currentModelChoice();
  renderModelSelect(keep);
  $('modelsHint').textContent = m.error
    ? `Couldn't load the list (${m.error}). You can still type a model name.`
    : `${m.models.length} model${m.models.length === 1 ? '' : 's'} available.`;
}

function renderModelSelect(current) {
  const sel = $('setModelSelect');
  const models = state.models[$('setProvider').value] || [];
  sel.innerHTML = '';
  sel.add(new Option('Provider default', ''));
  for (const id of models) sel.add(new Option(id, id));
  if (current && !models.includes(current)) sel.add(new Option(current, current));
  sel.add(new Option('Custom…', '__custom'));
  sel.value = current || '';
  $('setModel').classList.add('hidden');
}

function currentModelChoice() {
  const v = $('setModelSelect').value;
  return v === '__custom' ? $('setModel').value.trim() : v;
}

function collectSettings() {
  const s = {
    provider: $('setProvider').value, model: currentModelChoice(),
    claudePath: $('setClaudePath').value.trim(), codexPath: $('setCodexPath').value.trim(), antigravityPath: $('setAntigravityPath').value.trim(),
    timeoutMinutes: +$('setTimeout').value || 10,
    theme: document.querySelector('input[name=setTheme]:checked')?.value || 'dark',
  };
  if ($('setAnthropicKey').value.trim()) s.anthropicKey = $('setAnthropicKey').value.trim();
  if ($('setOpenAiKey').value.trim()) s.openAiKey = $('setOpenAiKey').value.trim();
  return s;
}

function onProviderStatus(m) {
  $('checkResult').textContent = m.text;
  $('checkResult').style.color = m.state === 'error' ? 'var(--err)' : m.state === 'ok' ? 'var(--ok)' : '';
  $('providerDot').className = 'dot ' + (m.state === 'ok' ? 'ok' : m.state === 'error' ? 'err' : 'run');
}

function onFolder(m) {
  if (m.target === 'standards') { $('standardsFolder').value = m.path; send('saveSettings', { settings: { standardsFolder: m.path } }); }
  else { $('saveFolder').value = m.path; send('saveSettings', { settings: { saveFolder: m.path } }); }
}

// ================================================================ wiring

const modeHints = {
  parametric: 'Reference planes and size parameters. Every type flexes.',
  complex: 'Fixed, detailed geometry for curved or intricate shapes. Materials stay swappable.',
};

function wire() {
  document.querySelectorAll('[data-assembly]').forEach(button => {
    button.onclick = () => setAssemblyMode(button.dataset.assembly === 'exploded');
  });
  $('explosionSpacing').oninput = () => {
    const val = Number($('explosionSpacing').value);
    const wasExploded = state.exploded;
    syncExplosionSlider(val);
    if (val > 0) {
      state.explodeSpacing = val;
      syncAssemblyButtons(true);
      preview?.setExplosion(true, val / 100, !wasExploded);
      if (!wasExploded) setPreviewView('3d');
    } else {
      syncAssemblyButtons(false);
      preview?.setExplosion(false, 0, false);
    }
  };
  $('partMultiSelect').onchange = () => {
    state.multiSelectParts = $('partMultiSelect').checked;
    updatePartScope();
  };
  $('btnClearParts').onclick = () => { if (!state.busy) setPartSelection([]); };
  $('partPrompt').oninput = () => { clearPartProposal(); syncPartActions(); };
  $('btnRefineParts').onclick = () => {
    const parts = [...selectedSources().values()];
    if (state.busy || state.waitingForPartProposal || !parts.length || !$('partPrompt').value.trim()) return;
    clearPartProposal();
    state.waitingForPartProposal = true;
    syncPartActions();
    send('refineParts', { parts, text: $('partPrompt').value.trim() });
  };
  $('btnApplyParts').onclick = () => {
    if (state.partProposal && !state.busy) send('applyPartRefinement', { id: state.partProposal });
  };
  $('btnDiscardParts').onclick = () => { clearPartProposal(); syncPartActions(); };
  // top bar
  document.querySelectorAll('.theme-toggle button').forEach(b => b.onclick = () => setTheme(b.dataset.theme));
  $('btnNewWindow').onclick = () => send('newWindow');
  $('btnFullScreen').onclick = () => send('fullscreen');
  $('btnProvider').onclick = openSettings;
  $('btnRecent').onclick = () => $('recentDrawer').classList.remove('hidden');
  $('recentDrawer').addEventListener('click', e => { if (e.target === $('recentDrawer')) $('recentDrawer').classList.add('hidden'); });
  $('crumbDescribe').onclick = () => showView('describe');
  $('crumbReview').onclick = () => showView('review');

  // settings
  $('setProvider').onchange = () => { showProviderFields(); renderModelSelect(''); if (!state.models[$('setProvider').value]) requestModels(); else $('modelsHint').textContent = ''; };
  $('setModelSelect').onchange = () => { const c = $('setModelSelect').value === '__custom'; $('setModel').classList.toggle('hidden', !c); if (c) $('setModel').focus(); };
  $('btnRefreshModels').onclick = () => { send('saveSettings', { settings: collectSettings() }); requestModels(); };
  document.querySelectorAll('input[name=setTheme]').forEach(r => r.onchange = () => applyTheme(r.value));
  $('btnSaveSettings').onclick = () => { send('saveSettings', { settings: collectSettings() }); $('settingsModal').classList.add('hidden'); toast('Settings saved'); };
  $('btnCheck').onclick = () => { send('saveSettings', { settings: collectSettings() }); send('checkProvider'); };
  $('btnCheckAccess').onclick = () => send('checkEmailAccess');
  $('btnSignOutEmail').onclick = () => { $('settingsModal').classList.add('hidden'); send('signOutEmail'); };
  $('btnAuthSendCode').onclick = () => { $('authStatusMsg').textContent = 'Sending code…'; send('requestEmailCode', { email: $('authEmail').value }); };
  $('btnAuthVerify').onclick = () => { $('authStatusMsg').textContent = 'Verifying…'; send('verifyEmailCode', { email: $('authEmail').value, code: $('authCode').value }); };
  $('btnActivity').onclick = () => send('openActivity');
  document.querySelectorAll('[data-close]').forEach(b => b.onclick = () => {
    b.closest('.modal, .drawer-scrim').classList.add('hidden');
    if (b.closest('#settingsModal')) applyTheme(state.settings?.theme || 'dark'); // undo a previewed theme on cancel
  });
  document.querySelectorAll('[data-browse]').forEach(b => b.onclick = () =>
    send('browseFolder', { target: b.dataset.browse, current: b.dataset.browse === 'save' ? $('saveFolder').value : $('standardsFolder').value }));

  // describe
  $('btnAddRef').onclick = () => $('fileRef').click();
  $('fileRef').onchange = e => { readFiles(e.target.files, state.references, renderMainThumbs); e.target.value = ''; };
  $('btnDraw').onclick = () => sketch.open(null, url => { state.references.push({ name: 'sketch.png', dataUrl: url }); renderMainThumbs(); });
  $('btnLoadSpec').onclick = () => $('fileSpec').click();
  $('fileSpec').onchange = e => { const f = e.target.files[0]; if (f) f.text().then(json => send('loadSpec', { json })); e.target.value = ''; };
  wireDrop($('dropZone'), state.references, renderMainThumbs);
  const paramScopeHints = {
    ask: 'AI will ask which parameters are main vs all manually adjustable before building.',
    main: 'Only main parameters get manual sliders; secondary parts follow via formulas.',
    all: 'All meaningful part dimensions, thicknesses, offsets and counts are manually adjustable.',
  };
  const syncParamScope = () => {
    const m = document.querySelector('input[name=mode]:checked')?.value || 'parametric';
    const sc = paramScopeValue();
    $('paramScopeBox').classList.toggle('hidden', m !== 'parametric');
    $('mainParamsInput').classList.toggle('hidden', m !== 'parametric' || sc !== 'main');
    $('modeHint').textContent = m === 'parametric' ? (paramScopeHints[sc] || modeHints.parametric) : modeHints.complex;
  };
  document.querySelectorAll('input[name=mode], input[name=paramScope]').forEach(r => r.addEventListener('change', syncParamScope));
  syncParamScope();
  $('cutVoids').onchange = () => send('saveSettings', { settings: { cutVoids: $('cutVoids').checked } });
  // 2D symbol (Describe)
  const renderSymbolThumbs = () => renderThumbs($('symbolThumbs'), state.symbolRefs, null);
  const symbolHints = {
    none: 'No 2D symbol: plan views show the 3D.',
    from3d: 'The AI draws the plan symbol from the 3D.',
    reference: 'The AI traces your symbol drawing or sketch.',
  };
  const syncSymbol = () => {
    const src = document.querySelector('input[name=symbolSource]:checked').value;
    $('symbolOpts').classList.toggle('hidden', src === 'none');
    $('symbolRefsBox').classList.toggle('hidden', src !== 'reference');
    $('symbolHint').textContent = symbolHints[src];
  };
  document.querySelectorAll('input[name=symbolSource]').forEach(r => r.addEventListener('change', syncSymbol));
  $('btnSymbolImage').onclick = () => $('fileSymbol').click();
  $('fileSymbol').onchange = e => { readFiles(e.target.files, state.symbolRefs, renderSymbolThumbs); e.target.value = ''; };
  $('btnSymbolSketch').onclick = () => sketch.open(null, url => { state.symbolRefs.push({ name: 'symbol-sketch.png', dataUrl: url }); renderSymbolThumbs(); });
  wireDrop($('symbolRefsBox'), state.symbolRefs, renderSymbolThumbs);

  // 2D symbol (review card)
  $('btnSymbolRedraw').onclick = () => sendSymbol('redraw');
  $('btnSymbolFromImage').onclick = () => $('fileSymbolCard').click();
  $('fileSymbolCard').onchange = e => {
    const imgs = [];
    const files = e.target.files;
    let left = files.length;
    readFiles(files, imgs, () => { if (--left <= 0 && imgs.length) sendSymbol('image', { references: imgs }); });
    e.target.value = '';
  };
  // Drawn over the family's plan at scale (or on a printed-size grid for an annotation): the drawing becomes the symbol, no AI.
  $('btnSymbolFromSketch').onclick = () => {
    const choice = symbolChoice();
    const map = symbolMap(choice.as === 'annotation');
    sketch.open(null, async (url, strokes) => {
      let symbols = G.strokesToSymbols(strokes, map);
      if (!symbols.length) { toast('Nothing to turn into a symbol: draw lines, boxes, circles, half circles or fills.'); return; }
      // A printed-size symbol: ask for the real size the user needs, then scale the drawing to it.
      if (choice.as === 'annotation') {
        const k = await askSymbolSize(symbols);
        if (k && Math.abs(k - 1) > 1e-6) symbols = scaleSymbols(symbols, k);
      }
      sendSymbol('set', { symbols });
    }, { vector: map });
  };
  $('btnSymbolRemove').onclick = () => sendSymbol('remove');
  const suggestAs = () => state.result?.spec?.planSymbol?.as || symbolChoice().as;
  $('btnSymbolSuggest').onclick = () => { if (!state.busy) send('suggestSymbols', { as: suggestAs(), more: false }); };
  $('btnSymbolMore').onclick = () => { if (!state.busy) send('suggestSymbols', { as: suggestAs(), more: true }); };
  $('btnSymbolSave').onclick = () => {
    if (state.busy) { toast('Busy · try again when the AI is done.'); return; }
    const guess = String(state.result?.spec?.name || '').replace(/\s*[-–].*$/, '').trim();
    const name = prompt('Save the symbol as (families whose description has these words will use it):', guess);
    if (name && name.trim()) send('saveSymbol', { name: name.trim() });
  };
  document.querySelectorAll('input[name=cardShow], input[name=cardAs]').forEach(r => r.addEventListener('change', () => {
    if (state.busy) { toast('Busy · try again when the AI is done.'); renderSymbolCard(); return; }
    send('symbol', {
      action: 'settings',
      show: document.querySelector('input[name=cardShow]:checked')?.value || 'only',
      as: document.querySelector('input[name=cardAs]:checked')?.value || 'lines',
    });
  }));
  $('btnGenerate').onclick = () => state.describeMode === 'edit' ? startEdit() : startGenerate();
  $('description').dataset.newPlaceholder = $('description').placeholder;
  $('describeLead').dataset.newLead = $('describeLead').textContent;
  document.querySelectorAll('#modeTabs button').forEach(b => b.onclick = () => setDescribeMode(b.dataset.mode));
  $('btnPickRfa').onclick = () => send('pickRfa');
  $('btnHelp').onclick = () => $('helpDrawer').classList.remove('hidden');
  $('helpDrawer').addEventListener('click', e => { if (e.target === $('helpDrawer')) $('helpDrawer').classList.add('hidden'); });
  $('btnReportIssue').onclick = () => openReportModal();
  $('reportIssueModal').addEventListener('click', e => { if (e.target === $('reportIssueModal')) $('reportIssueModal').classList.add('hidden'); });
  $('btnSendReport').onclick = () => {
    $('btnSendReport').disabled = true;
    $('btnSendReport').textContent = 'Sending…';
    $('reportStatusMsg').textContent = 'Sending report to support…';
    send('reportIssue', {
      errorSummary: $('reportErrorText').value.trim(),
      userNote: $('reportUserNote').value.trim(),
      includeSpec: $('reportIncludeSpec').checked,
      recentSteps: state.steps.slice(-15).map(s => `[${s.state}] ${s.text}`),
    });
  };
  $('btnHelpReleases').onclick = () => send('openUrl', { url: 'https://github.com/Neo007-Black/FamilyForge-Download/releases' });
  $('btnUpdateGet').onclick = () => { send('openUrl', { url: state.update?.download || state.update?.page }); $('updateBanner').classList.add('hidden'); };
  $('btnUpdateLater').onclick = () => { send('skipUpdate', { version: state.update?.version }); $('updateBanner').classList.add('hidden'); };
  $('btnEditRefresh').onclick = () => { send('templateInfo'); if (!state.busy) send('analyzeExisting', { auto: false }); };

  // review: viewport
  document.querySelectorAll('#viewModes button[data-view]').forEach(b => b.onclick = () => setPreviewView(b.dataset.view));
  document.querySelectorAll('#viewModes button[data-detail]').forEach(b => b.onclick = () => setDetail(b.dataset.detail));
  document.querySelectorAll('#viewCube polygon').forEach(p => p.addEventListener('click', () => setPreviewView(p.dataset.view)));
  $('btnHome').onclick = () => setPreviewView('3d');
  $('showVoids').onchange = () => preview?.setShowVoids($('showVoids').checked);
  $('showPlanes').onchange = () => preview?.setShowPlanes($('showPlanes').checked);
  $('showDims').onchange = () => preview?.setShowDims($('showDims').checked);
  $('typeSelect').onchange = () => setType($('typeSelect').value);

  // review: inspector
  $('familyName').oninput = () => { $('familyName').dataset.touched = '1'; $('crumbReview').textContent = $('familyName').value; };
  document.querySelectorAll('input[name=buildInto]').forEach(r => r.onchange = () => { syncBuildInto(); send('templateInfo'); });
  $('templateSelect').onchange = e => {
    state.templateChoice = e.target.value;
    $('templateCategoryPolicy').value = 'target';
    syncBuildInto();
  };
  $('templateCategoryPolicy').onchange = syncBuildInto;
  $('templateInspectionCancel').onclick = toggleTemplateInspection;
  document.querySelectorAll('#templateReviewLayers input').forEach(input => input.oninput = templateLayerOptions);
  document.querySelectorAll('input[name=units]').forEach(input => input.addEventListener('change', syncBuildInto));
  $('btnBrowseTemplate').onclick = () => send('browseTemplate');
  $('btnChangeRef').onclick = () => $('fileChangeRef').click();
  $('fileChangeRef').onchange = e => { readFiles(e.target.files, state.changeRefs, renderChangeThumbs); e.target.value = ''; };
  $('btnSnapDraw').onclick = () => sketch.open(preview?.snapshot(false), url => { state.changeRefs.push({ name: 'markup.png', dataUrl: url }); renderChangeThumbs(); });
  $('btnAnswer').onclick = () => { if (!state.busy) answerQuestions(); };
  $('btnSkipQuestions').onclick = () => {
    if (state.busy) return;
    if (state.describeMode === 'edit') startEdit({ skipQuestions: true });
    else startGenerate({ skipQuestions: true });
  };
  $('sizeFold').querySelector('summary').addEventListener('click', () => { state.sizeFoldTouched = true; });
  $('btnUpdate').onclick = () => {
    send('update', { text: $('changeText').value, references: state.changeRefs });
    $('changeText').value = ''; state.changeRefs = []; renderChangeThumbs();
  };

  // refine: one check on request, then one fix pass
  $('btnRefine').onclick = () => {
    $('refineBox').classList.remove('hidden'); $('refineBox').open = true;
    $('refineHint').textContent = 'Checking the current JSON spec…';
    $('refineList').innerHTML = ''; $('refineNotes').value = '';
    $('btnRefineFix').disabled = true;
    send('refine');
  };
  $('btnRefineClose').onclick = () => $('refineBox').classList.add('hidden');
  $('btnRefineFix').onclick = () => {
    const issues = [...document.querySelectorAll('#refineList input:checked')].map(i => i.dataset.issue);
    send('refineFix', { issues, notes: $('refineNotes').value });
    $('refineBox').classList.add('hidden');
  };

  // dock
  $('btnBack').onclick = () => showView('describe');
  $('btnPrevious').onclick = () => send('previous');
  $('btnStop').onclick = () => send('stop');
  $('btnBrowser').onclick = () => send('openInBrowser', { typeName: state.typeName });
  $('btnCreate').onclick = create;
  $('createTemplateBlocker').onclick = () => {
    $('templateSelect').scrollIntoView({ block: 'center' });
    $('templateInspectionCancel').focus();
  };
  $('btnOpenFamily').onclick = () => send('openFamily');
  $('btnLearn').onclick = () => {
    if (state.busy || !state.created) return;
    const name = prompt('Name for this example:', state.result?.spec?.name || state.result?.name || 'My family');
    if (name && name.trim()) send('learn', { name: name.trim(), revision: state.result?.revision });
  };
  // batch
  const batchLines = () => $('batchText').value.split('\n').map(l => l.trim()).filter(Boolean);
  $('btnBatch').onclick = () => { $('batchModal').classList.remove('hidden'); $('batchText').focus(); $('batchCount').textContent = ''; };
  $('batchText').oninput = () => { const n = batchLines().length; $('batchCount').textContent = n ? `${n} famil${n > 1 ? 'ies' : 'y'}` : ''; };
  $('batchStart').onclick = () => {
    const lines = batchLines();
    if (!lines.length) { toast('Write at least one family, one per line.'); return; }
    if (state.busy) { toast('Busy — wait or press Stop.'); return; }
    state.batch = { items: lines.map(d => ({ desc: d, status: 'wait' })), running: true };
    $('batchModal').classList.add('hidden');
    renderBatch(); batchNext();
  };
  $('batchStop').onclick = () => { if (state.batch) { state.batch.running = false; renderBatch(); } };
  $('batchClose').onclick = () => { if (state.batch && !state.batch.running) { state.batch = null; renderBatch(); } else toast('Stop the batch first.'); };

  // types from Excel
  $('btnTypeTable').onclick = () => { $('typeTableText').value = state.typeTable || ''; renderTypeTable(); $('typeTableModal').classList.remove('hidden'); $('typeTableText').focus(); };
  $('typeTableText').oninput = renderTypeTable;
  $('typeTableClear').onclick = () => { $('typeTableText').value = ''; renderTypeTable(); };
  $('typeTableUse').onclick = () => {
    const t = parseTypeTable($('typeTableText').value);
    if ($('typeTableText').value.trim() && !t) { toast('Paste a header row and at least one type row.'); return; }
    state.typeTable = t ? $('typeTableText').value : '';
    $('btnTypeTable').textContent = t ? `Types from Excel (${t.rows.length})` : 'Types from Excel';
    $('btnTypeTable').classList.toggle('on', !!t);
    $('typeTableModal').classList.add('hidden');
  };
  $('btnMyExamples').onclick = () => { $('examplesDrawer').classList.remove('hidden'); send('examples'); };
  $('examplesDrawer').addEventListener('click', e => { if (e.target === $('examplesDrawer')) $('examplesDrawer').classList.add('hidden'); });
  $('btnExportSpec').onclick = () => send('exportSpec');

  document.addEventListener('keydown', e => {
    if (e.key === 'Escape' && sketch.cancelHalf()) return;
    if (e.key === 'Escape') document.querySelectorAll('.modal, .drawer-scrim').forEach(m => m.classList.add('hidden'));
    if (e.key === 'F11') { e.preventDefault(); send('fullscreen'); }
    if (e.key === 'Escape' && state.full && !document.querySelector('.modal:not(.hidden)')) send('fullscreen', { on: false });
    if (e.key === 'Enter' && e.ctrlKey && state.view === 'describe') $('btnGenerate').click();
  });
}

wire();
renderMainThumbs();
renderHistory();
applyTheme('dark');
syncExplosionSlider(0);
syncActions();
send('ready');

/** Refine's check result: strengths, then each mismatch with a tick box (all ticked to start). */
function onRefineResult(m) {
  const list = $('refineList'); list.innerHTML = '';
  for (const g of m.good || []) { const li = document.createElement('li'); li.className = 'ok'; li.textContent = '✓ ' + g; list.appendChild(li); }
  for (const t of m.issues || []) {
    const li = document.createElement('li'); li.className = 'warn';
    const lab = document.createElement('label'), cb = document.createElement('input');
    cb.type = 'checkbox'; cb.checked = true; cb.dataset.issue = t;
    lab.append(cb, ' ⚠ ' + t); li.appendChild(lab); list.appendChild(li);
  }
  const n = (m.issues || []).length;
  $('refineBadge').textContent = n; $('refineBadge').classList.toggle('hidden', n === 0);
  $('refineHint').textContent = n === 0 ? 'No issues found in the JSON spec. You can still add notes below.' : 'Select the findings to address, add any optional notes, then click Fix.';
  $('btnRefineFix').disabled = state.busy;
}

/** My examples: the families the user saved as examples, newest first, each with a remove button. */
function renderExamples() {
  const el = $('examplesList'); el.innerHTML = '';
  const items = state.examples || [];
  if (!items.length) { const p = document.createElement('p'); p.className = 'hint'; p.textContent = 'None yet. After Create family, check it in Revit and press "Looks right, learn from this".'; el.appendChild(p); return; }
  for (const x of items) {
    const row = document.createElement('div'); row.className = 'example-row';
    const t = document.createElement('div'); t.style.minWidth = '0';
    const n = document.createElement('div'); n.className = 'n'; n.textContent = x.name;
    const d = document.createElement('div'); d.className = 'd'; d.textContent = `${x.category || ''} · ${x.mode || ''} · ${new Date(x.saved).toLocaleDateString()}`;
    t.append(n, d);
    const del = document.createElement('button'); del.className = 'ghost-btn sm'; del.textContent = 'Remove';
    del.onclick = () => { if (confirm(`Stop learning from "${x.name}"?`)) send('deleteExample', { name: x.name }); };
    row.append(t, del); el.appendChild(row);
  }
}

/** Size check in Revit: the built family's width, depth and height against the preview (first type). */
function onRevitSize(m) {
  const box = $('revitSizeBox'), list = $('revitSizeList');
  list.innerHTML = '';
  const f = v => units() === 'imperial' ? G.formatLength(v, 'imperial') : `${Math.round(v * 10) / 10} mm`;
  for (const it of m.items || []) {
    const li = document.createElement('li'); li.className = it.ok ? 'ok' : 'bad';
    li.textContent = it.ok ? `✓ ${it.name} ${f(it.revit)} matches` : `✕ ${it.name} ${f(it.revit)} in Revit, preview says ${f(it.preview)}`;
    list.appendChild(li);
  }
  $('revitSizeHint').textContent = m.ok ? `Type "${m.type || ''}" as built in Revit.` : 'Press Refine and add a note about the size that differs, or fix it in Revit.';
  box.classList.remove('hidden'); box.open = true;
}

/** Same reading as the Revit side: tabs (Excel), else semicolons or commas; header row, then one row per type. */
function parseTypeTable(text) {
  const lines = (text || '').replace(/\r/g, '').split('\n').filter(l => l.trim());
  if (lines.length < 2) return null;
  const sep = lines[0].includes('\t') ? '\t' : lines[0].includes(';') ? ';' : ',';
  const head = lines[0].split(sep).map(c => c.trim());
  const rows = lines.slice(1).map(l => l.split(sep).map(c => c.trim())).filter(r => r[0]);
  return head.length > 1 && rows.length ? { head, rows } : null;
}

function renderTypeTable() {
  const t = parseTypeTable($('typeTableText').value), el = $('typeTablePreview');
  if (!t) { el.innerHTML = $('typeTableText').value.trim() ? '<p class="hint">Needs a header row and at least one type row.</p>' : ''; return; }
  const rows = t.rows.slice(0, 8);
  el.innerHTML = `<p class="hint">${t.rows.length} type(s) · ${t.head.length - 1} parameter(s)</p><table><tr>${t.head.map(h => `<th>${esc(h)}</th>`).join('')}</tr>` +
    rows.map(r => `<tr>${t.head.map((_, i) => `<td>${esc(r[i] || '')}</td>`).join('')}</tr>`).join('') + '</table>' + (t.rows.length > 8 ? '<p class="hint">…</p>' : '');
}

// ---------------------------------------------------------------- batch from list

/** Start the next waiting family of the batch (when idle), or finish. */
function batchNext() {
  const b = state.batch;
  if (!b || state.busy) return;
  const cur = b.items.find(x => x.status === 'run');
  if (cur) { cur.status = 'error'; cur.msg = cur.msg || 'Stopped before a result'; }
  if (!b.running && !cur) return;   // finished earlier: other work going idle is not the batch
  const next = b.running ? b.items.find(x => x.status === 'wait') : null;
  if (!next) {
    b.running = false; renderBatch();
    const ok = b.items.filter(x => x.status === 'ok').length;
    toast(`Batch finished: ${ok} of ${b.items.length} ready to review. Click one in the Batch list to open it.`, 6000);
    return;
  }
  next.status = 'run'; renderBatch();
  startGenerate({ description: next.desc, references: [], typeTable: '', skipQuestions: true });
}

function batchOnResult(m) {
  const cur = state.batch?.items.find(x => x.status === 'run');
  if (!cur) return;
  cur.status = 'ok'; cur.spec = m.spec; cur.name = m.spec?.name || cur.desc;
  renderBatch();
}

function batchOnError(m) {
  const cur = state.batch?.items.find(x => x.status === 'run');
  if (cur) cur.msg = m.message;
}

function renderBatch() {
  const b = state.batch, box = $('batchBox');
  box.classList.toggle('hidden', !b);
  if (!b) return;
  box.open = true;
  const done = b.items.filter(x => x.status === 'ok' || x.status === 'error').length;
  $('batchBadge').textContent = `${done}/${b.items.length}`;
  $('batchStop').classList.toggle('hidden', !b.running);
  const el = $('batchList'); el.innerHTML = '';
  b.items.forEach((x, i) => {
    const li = document.createElement('li'); li.className = x.status;
    const mark = { wait: '○', run: '◌', ok: '✓', error: '✕' }[x.status];
    li.textContent = `${mark} ${i + 1}. ${x.name || x.desc}`;
    if (x.status === 'error') li.title = x.msg || '';
    if (x.status === 'ok') {
      li.title = 'Open this one to review and create it';
      li.onclick = () => { if (state.busy) { toast('Busy — wait for the batch to finish this one.'); return; } send('loadSpec', { json: JSON.stringify(x.spec), description: x.desc }); state.created = false; syncActions(); };
    }
    el.appendChild(li);
  });
}

// ---------------------------------------------------------------- edit existing .rfa

function setDescribeMode(mode) {
  state.describeMode = mode;
  document.querySelectorAll('#modeTabs button').forEach(b => b.classList.toggle('on', b.dataset.mode === mode));
  const edit = mode === 'edit';
  $('editBar').classList.toggle('hidden', !edit);
  for (const id of ['btnBatch', 'btnTypeTable']) $(id).classList.toggle('hidden', edit);
  $('btnGenerate').firstChild.textContent = edit ? 'Edit family ' : 'Generate ';
  syncDescribePrompt();
  if (edit) {
    send('templateInfo');
    if (!state.busy) send('analyzeExisting', { auto: true });
  }
}

function syncDescribePrompt() {
  if (state.describeMode !== 'edit') {
    $('editAnalysisCard').classList.add('hidden');
    $('describeTitle').textContent = 'What should we build?';
    $('describeLead').textContent = $('describeLead').dataset.newLead || '';
    $('description').placeholder = $('description').dataset.newPlaceholder || '';
    return;
  }
  const a = state.editAnalysis;
  $('editAnalysisCard').classList.toggle('hidden', !a);
  if (a) {
    $('describeTitle').textContent = 'What things need to update?';
    $('describeLead').textContent = 'Whole family geometry, parameters and behaviour have been analysed above. Describe what to update, replace, delete (by #id or name) or add.';
    $('description').placeholder = 'e.g. Change Width to 1500 mm, add formula Depth = Width / 2, replace solid #1234 with a filleted extrusion, add a 25 mm pipe connector on the right face, or update the 2D plan symbol.';
  } else {
    $('describeTitle').textContent = 'Select an existing family first';
    $('describeLead').textContent = 'Press "Open .rfa…" or switch to an open family in Revit and press "Analyse active family". FamilyForge will analyse its geometry, parameters and behaviour first, then ask what things need to update.';
    $('description').placeholder = 'Select or open an .rfa above first — once analysed, tell FamilyForge what things need to update.';
  }
}

function onFamilyAnalyzed(a) {
  state.editAnalysis = a;
  if (a?.title && state.templates) state.templates.active = a.title;
  updateEditBar();
  renderEditAnalysis(a);
  syncDescribePrompt();
  if (a && state.describeMode === 'edit' && state.view === 'describe') {
    $('description').focus();
  }
}

function renderEditAnalysis(a) {
  if (!a) return;
  $('analysisName').textContent = a.title || a.name || '';
  const sz = a.overallSize ? ` · ${Math.round(a.overallSize[0])} × ${Math.round(a.overallSize[1])} × ${Math.round(a.overallSize[2])} mm` : '';
  $('analysisSub').textContent = `${a.category || 'Family'}${sz}`;

  const tagsEl = $('analysisTags'); tagsEl.innerHTML = '';
  for (const tag of (a.behavior || [])) {
    const span = document.createElement('span');
    span.className = 'analysis-badge';
    span.textContent = tag;
    tagsEl.appendChild(span);
  }

  const c = a.counts || {};
  const stats = [
    `${c.solids || 0} solid${c.solids === 1 ? '' : 's'}${c.voids ? ` · ${c.voids} void${c.voids === 1 ? '' : 's'}` : ''}`,
    `${c.params || 0} param${c.params === 1 ? '' : 's'}${c.formulas ? ` (${c.formulas} fx)` : ''}`,
    `${c.types || 0} type${c.types === 1 ? '' : 's'}`,
    `${c.planes || 0} plane${c.planes === 1 ? '' : 's'} · ${c.labelledDims || 0} dim${c.labelledDims === 1 ? '' : 's'}${c.equalities ? ` · ${c.equalities} EQ` : ''}`,
  ];
  if (c.arrays) stats.push(`${c.arrays} array${c.arrays === 1 ? '' : 's'}`);
  if (c.connectors) stats.push(`${c.connectors} connector${c.connectors === 1 ? '' : 's'}`);
  if (c.nested) stats.push(`${c.nested} nested`);
  if (c.symbols) stats.push(`${c.symbols} 2D item${c.symbols === 1 ? '' : 's'}`);
  if (c.lookups) stats.push(`${c.lookups} lookup table${c.lookups === 1 ? '' : 's'}`);
  const statsEl = $('analysisStats'); statsEl.innerHTML = '';
  for (const st of stats) {
    const pill = document.createElement('span');
    pill.className = 'stat-chip';
    pill.textContent = st;
    statsEl.appendChild(pill);
  }

  const fillList = (el, rows, emptyText) => {
    el.innerHTML = '';
    if (!rows.length) {
      const li = document.createElement('li'); li.className = 'muted'; li.textContent = emptyText;
      el.appendChild(li); return;
    }
    for (const r of rows) {
      const li = document.createElement('li');
      if (typeof r === 'string') li.textContent = r;
      else {
        const b = document.createElement('b'); b.textContent = r.head;
        li.appendChild(b);
        if (r.sub) li.appendChild(document.createTextNode(' ' + r.sub));
      }
      el.appendChild(li);
    }
  };

  const geomRows = (a.geometry || []).map(g => {
    const extras = [g.size, g.subcategory ? `[${g.subcategory}]` : '', g.material || '', g.visibility || ''].filter(Boolean).join(' · ');
    return { head: `#${g.id} ${g.isVoid ? 'Void ' : ''}${g.kind}`, sub: extras ? '· ' + extras : '' };
  });
  fillList($('analysisGeom'), geomRows, 'No 3D solid/void forms in this family.');

  const paramRows = [];
  if (a.types?.length) {
    paramRows.push({ head: `Types (${a.types.length}):`, sub: a.types.join(', ') });
  }
  for (const p of (a.parameters || [])) {
    const scope = p.instance ? 'inst' : 'type';
    const valOrFx = p.formula ? `= ${p.formula} (${p.value})` : p.value;
    paramRows.push({ head: p.name, sub: `(${p.kind}, ${scope}) · ${valOrFx}` });
  }
  fillList($('analysisParams'), paramRows, 'No custom parameters.');

  const behRows = [];
  if (a.subcategories?.length) behRows.push({ head: 'Subcategories:', sub: a.subcategories.join(', ') });
  for (const x of (a.constraints || [])) behRows.push(x);
  for (const x of (a.connectors || [])) behRows.push('MEP ' + x);
  for (const x of (a.nestedAnd2d || [])) behRows.push(x);
  fillList($('analysisBehavior'), behRows, 'No constraints, connectors, nested families or 2D symbols.');
}

function updateEditBar() {
  const t = state.editAnalysis?.title || state.templates?.active;
  $('editTarget').textContent = t || 'none open — press Open .rfa… or Analyse active family';
}

function startEdit(extra = {}) {
  const active = state.editAnalysis?.title || state.templates?.active;
  if (!active) { toast('Select or open a family (.rfa) in Revit first so FamilyForge can analyse it.'); return; }
  state.steps = []; state.created = false;
  state.preQuestions = []; renderQuestions();
  send('editExisting', {
    description: $('description').value, units: units(),
    mode: document.querySelector('input[name=mode]:checked').value,
    paramScope: paramScopeValue(),
    mainParams: $('mainParamsInput').value.trim(),
    references: state.references,
    ...extra,
  });
}

/** On the review screen: what Create family does while editing an existing family. */
function syncEditMode() {
  const t = state.editTitle;
  $('btnCreate').textContent = t ? `Apply updates to ${t}` : 'Create family';
  $('btnCreate').title = t ? `Applies updates, replacements, deletions and additions to ${t} (open in Revit) and saves it` : '';
  syncBuildInto();
}
