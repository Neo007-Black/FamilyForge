// Three.js preview of a FamilyForge scene (Z-up, millimetres). Used by the app and the standalone viewer.
import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { CSS2DRenderer, CSS2DObject } from 'three/addons/renderers/CSS2DRenderer.js';

const G = globalThis.FFGeom;
const VIEW_DIRECTIONS = { plan: [0, 0, 1], front: [0, -1, 0], side: [1, 0, 0], section: [1, 0, 0] };

const THEMES = {
  dark: { grid1: 0x23252b, grid2: 0x1a1c21, edge: 0x07080a, edgeOpacity: 0.55, dim: 0xc9a96e, plane: 0x6b7a99, guide: 0x9aa0ad },
  light: { grid1: 0xd9d2c4, grid2: 0xe6e0d5, edge: 0x3a3631, edgeOpacity: 0.45, dim: 0x9c7a3c, plane: 0x8a94ab, guide: 0x555047 },
};

export function createPreview(container, onPartPick) {
  const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true, preserveDrawingBuffer: true });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
  container.appendChild(renderer.domElement);
  // Dimension labels are HTML (crisp at any zoom) laid over the canvas.
  const labels = new CSS2DRenderer();
  labels.domElement.style.position = 'absolute';
  labels.domElement.style.inset = '0';
  labels.domElement.style.pointerEvents = 'none';
  container.appendChild(labels.domElement);

  const scene = new THREE.Scene();
  scene.add(new THREE.HemisphereLight(0xffffff, 0x8a8f99, 1.1));
  const sun = new THREE.DirectionalLight(0xffffff, 1.6);
  sun.position.set(-0.6, -1, 1.4);
  scene.add(sun);
  const fill = new THREE.DirectionalLight(0xffffff, 0.5);
  fill.position.set(1, 0.6, 0.4);
  scene.add(fill);

  const persp = new THREE.PerspectiveCamera(35, 1, 1, 1e6);
  persp.up.set(0, 0, 1);
  const ortho = new THREE.OrthographicCamera(-1, 1, 1, -1, -1e6, 1e6);
  ortho.up.set(0, 0, 1);
  let camera = persp;

  const controls = new OrbitControls(persp, renderer.domElement);
  controls.enableDamping = true;

  const content = new THREE.Group();
  const moveHandles = new THREE.Group();
  scene.add(moveHandles);
  let moveParts = [], onMove, moveDrag;

  const planeGroup = new THREE.Group();
  const dimGroup = new THREE.Group();
  const symbolGroup = new THREE.Group();
  const connectorGroup = new THREE.Group();
  const guideGroup = new THREE.Group();
  const template = new THREE.Group();
  const templateHost = new THREE.Group();
  const templateReferences = new THREE.Group();
  const templateOrigin = new THREE.Group();
  const templateOpenings = new THREE.Group();
  const templateDimensions = new THREE.Group();
  template.add(templateHost, templateReferences, templateOrigin, templateOpenings, templateDimensions);
  scene.add(content, planeGroup, dimGroup, symbolGroup, connectorGroup, guideGroup, template);
  const section = new THREE.Plane(new THREE.Vector3(-1, 0, 0), 0);
  const templateAppearance = { host: true, opacity: 0.25, references: true, origin: true, openings: true, dimensions: false };
  let thicknessSource = null;
  let grid = null;

  let current = null, box = G.fitBox([]), view = '3d', detail = 'fine', showVoids = false, showPlanes = true, showDims = true;
  let theme = THEMES.dark, units = 'metric';
  let exploded = false, spacing = 1, layoutBox = box, offsets = [];
  let selected = new Set();
  const highlight = 0xe68c26;

  if (onPartPick) {
    const canvas = renderer.domElement;
    const ray = new THREE.Raycaster();
    let down;
    canvas.addEventListener('pointerdown', e => {
      down = e.isPrimary && e.button === 0 ? [e.clientX, e.clientY] : null;
    });
    canvas.addEventListener('pointerup', e => {
      const start = down;
      down = null;
      if (!start || !e.isPrimary || e.button !== 0 || Math.hypot(e.clientX - start[0], e.clientY - start[1]) > 4) return;
      const rect = canvas.getBoundingClientRect();
      ray.setFromCamera(new THREE.Vector2((e.clientX - rect.left) / rect.width * 2 - 1, 1 - (e.clientY - rect.top) / rect.height * 2), camera);
      const hits = ray.intersectObjects(content.children.filter(m => m.isMesh && m.visible), false);
      const hit = view === 'section' ? hits.find(h => section.distanceToPoint(h.point) >= 0) : hits[0];
      onPartPick(hit?.object.userData.partIndex ?? -1, e.ctrlKey || e.metaKey);
    });
    canvas.addEventListener('pointercancel', () => { down = null; });
  }

  function drawMoveHandles() {
    clear(moveHandles);
    if (exploded || !moveParts.length || !current) return;
    const parts = moveParts.map(i => current.objects?.[i]).filter(Boolean);
    if (!parts.length) return;
    const fit = G.fitBox(parts);
    const length = Math.min(Math.max(fit.radius * 0.45, 30), Math.max(box.radius * 0.45, 30));
    const pivot = new THREE.Vector3(...fit.center);
    const colors = [0xe86b62, 0x75bd65, 0x73a9f3];
    for (let axis = 0; axis < 3; axis++) {
      const dir = new THREE.Vector3().setComponent(axis, 1);
      const arrow = new THREE.ArrowHelper(dir, pivot, length, colors[axis], length * 0.26, length * 0.16);
      const handle = new THREE.Mesh(
        new THREE.CylinderGeometry(length * 0.07, length * 0.07, length, 8),
        new THREE.MeshBasicMaterial({ visible: false })
      );
      handle.position.copy(pivot).addScaledVector(dir, length / 2);
      handle.quaternion.setFromUnitVectors(new THREE.Vector3(0, 1, 0), dir);
      handle.userData = { axis, pivot, length };
      moveHandles.add(arrow, handle);
      arrow.traverse(item => {
        if (item.material) { item.material.depthTest = false; item.renderOrder = 20; }
      });
    }
  }

  function positionMovedParts(delta) {
    for (const mesh of content.children) {
      const index = mesh.userData.partIndex;
      if (moveParts.includes(index))
        mesh.position.set(...offsets[index]).add(delta);
    }
    moveHandles.position.copy(delta);
  }

  function endMoveDrag(commit) {
    if (!moveDrag) return;
    const drag = moveDrag;
    moveDrag = null;
    positionMovedParts(new THREE.Vector3());
    controls.enabled = true;
    const canvas = renderer.domElement;
    if (canvas.hasPointerCapture(drag.pointer)) canvas.releasePointerCapture(drag.pointer);
    if (commit && drag.delta !== 0 && onMove) {
      const offset = [0, 0, 0];
      offset[drag.axis] = drag.delta;
      onMove(offset);
    }
  }

  if (onPartPick) {
    const canvas = renderer.domElement;
    const ray = new THREE.Raycaster();
    canvas.addEventListener('pointerdown', e => {
      if (e.button !== 0 || !e.isPrimary || !moveHandles.children.length) return;
      const bounds = canvas.getBoundingClientRect();
      const screen = pt => {
        const v = pt.clone().project(camera);
        return [(v.x + 1) * bounds.width / 2, (1 - v.y) * bounds.height / 2];
      };
      ray.setFromCamera(new THREE.Vector2((e.clientX - bounds.left) / bounds.width * 2 - 1, 1 - (e.clientY - bounds.top) / bounds.height * 2), camera);
      moveHandles.updateMatrixWorld(true);
      const handles = moveHandles.children.filter(item => item.userData.axis !== undefined);
      for (const hit of ray.intersectObjects(handles, false)) {
        const { axis, pivot, length } = hit.object.userData;
        const start = screen(pivot), end = screen(pivot.clone().setComponent(axis, pivot.getComponent(axis) + length));
        const sx = end[0] - start[0], sy = end[1] - start[1], pixels = Math.hypot(sx, sy);
        if (pixels < 8) continue;
        e.stopImmediatePropagation();
        controls.enabled = false;
        moveDrag = { pointer: e.pointerId, x: e.clientX, y: e.clientY, axis, sx, sy, pixels, length, delta: 0 };
        canvas.setPointerCapture(e.pointerId);
        break;
      }
    }, true);
    canvas.addEventListener('pointermove', e => {
      const d = moveDrag;
      if (!d || d.pointer !== e.pointerId) return;
      e.stopImmediatePropagation();
      const travel = (e.clientX - d.x) * d.sx + (e.clientY - d.y) * d.sy;
      d.delta = Math.abs(travel / d.pixels) < 3 ? 0 : Math.round(travel * d.length / (d.pixels ** 2) * 10) / 10;
      positionMovedParts(new THREE.Vector3().setComponent(d.axis, d.delta));
    }, true);
    canvas.addEventListener('pointerup', e => {
      if (moveDrag?.pointer !== e.pointerId) return;
      e.stopImmediatePropagation();
      endMoveDrag(true);
    }, true);
    canvas.addEventListener('pointercancel', () => endMoveDrag(false));
    canvas.addEventListener('lostpointercapture', () => endMoveDrag(false));
  }

  function drawGuides() {
    clear(guideGroup);
    if (!exploded || !current?.objects?.length) return;
    const dashSize = Math.max(layoutBox.radius / 42, 1);
    const gapSize = Math.max(layoutBox.radius / 64, 1);
    for (const [i, o] of current.objects.entries()) {
      if (o.hidden || o.void) continue;
      if (o.detail && !o.detail.includes(detail)) continue;
      if (o.views && view !== '3d' && !o.views.includes(view === 'section' ? 'side' : view)) continue;
      const shift = offsets[i];
      if (!shift || !shift.some(v => Math.abs(v) > 1e-6)) continue;
      const isSel = selected.has(i);
      const start = new THREE.Vector3(...o.min.map((v, k) => (v + o.max[k]) / 2));
      const line = new THREE.Line(
        new THREE.BufferGeometry().setFromPoints([start, start.clone().add(new THREE.Vector3(...shift))]),
        new THREE.LineDashedMaterial({
          color: isSel ? highlight : theme.guide,
          transparent: true,
          opacity: isSel ? 0.9 : 0.45,
          dashSize,
          gapSize,
        })
      );
      line.computeLineDistances();
      guideGroup.add(line);
    }
  }

  function applySelection() {
    for (const mesh of content.children) {
      const active = selected.has(mesh.userData.partIndex);
      if (mesh.userData.edge) {
        mesh.material.color.setHex(active ? highlight : theme.edge);
        mesh.material.opacity = active ? 1 : theme.edgeOpacity;
      } else if (mesh.material.emissive) {
        mesh.material.emissive.setHex(active ? highlight : 0);
        mesh.material.emissiveIntensity = active ? 0.42 : 0;
      }
    }
    drawGuides();
  }

  function positionParts() {
    const objects = current?.objects || [];
    offsets = G.explodedOffsets(objects, exploded ? spacing : 0);
    for (const mesh of content.children) mesh.position.set(...offsets[mesh.userData.partIndex]);
    layoutBox = exploded && objects.length ? G.fitBox(objects.flatMap((o, index) => {
      if (o.hidden || o.void) return [];
      const shift = offsets[index];
      return [{ min: o.min.map((v, i) => v + shift[i]), max: o.max.map((v, i) => v + shift[i]) }];
    })) : box;
    drawGuides();
  }

  function material(o) {
    const color = new THREE.Color(o.color || '#b0b0b0');
    if (o.void) return new THREE.MeshBasicMaterial({ color, transparent: true, opacity: 0.22, depthWrite: false, side: THREE.DoubleSide });
    return new THREE.MeshStandardMaterial({
      color, roughness: 0.75, metalness: 0.05, side: THREE.DoubleSide,
      transparent: o.opacity < 1, opacity: o.opacity ?? 1,
      polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1,
    });
  }

  const V2 = p => new THREE.Vector2(p[0], p[1]);
  const V3 = p => new THREE.Vector3(p[0], p[1], p[2]);
  const outline = pts => (pts.some(p => (p[2] || 0) > 0) ? G.polyline(G.fillet2D(pts)) : pts);

  function circlePath(cx, cy, r, PathType = THREE.Path) {
    const path = new PathType();
    path.absarc(cx, cy, r, 0, Math.PI * 2, false);
    return path;
  }

  function fromMesh(mesh) {
    const g = new THREE.BufferGeometry();
    g.setAttribute('position', new THREE.Float32BufferAttribute(mesh.positions, 3));
    g.setIndex(mesh.indices);
    g.computeVertexNormals();
    return g;
  }

  /** Extrude a 2D shape (in the u,v axes) along w from `start` by `depth`. */
  function extrudeIn(shape, u, v, w, start, depth) {
    const g = new THREE.ExtrudeGeometry(shape, { depth, bevelEnabled: false, curveSegments: 24 });
    g.applyMatrix4(new THREE.Matrix4().makeBasis(V3(u), V3(v), V3(w)));
    g.translate(w[0] * start, w[1] * start, w[2] * start);
    return g;
  }

  const UNIT = [[1, 0, 0], [0, 1, 0], [0, 0, 1]];
  const OTHER = ax => (ax === 0 ? [1, 2] : ax === 1 ? [0, 2] : [0, 1]);
  const AXIS = a => (a === 'x' ? 0 : a === 'y' ? 1 : 2);

  function geometry(o) {
    switch (o.kind) {
      case 'box': {
        if (o.fillet > 0) {
          const f = o.fillet;
          const rect = [[o.min[0], o.min[1], f], [o.max[0], o.min[1], f], [o.max[0], o.max[1], f], [o.min[0], o.max[1], f]];
          const shape = new THREE.Shape(G.polyline(G.fillet2D(rect)).map(V2));
          const g = new THREE.ExtrudeGeometry(shape, { depth: o.max[2] - o.min[2], bevelEnabled: false, curveSegments: 16 });
          g.translate(0, 0, o.min[2]);
          return g;
        }
        const s = [o.max[0] - o.min[0], o.max[1] - o.min[1], o.max[2] - o.min[2]];
        const g = new THREE.BoxGeometry(s[0], s[1], s[2]);
        g.translate((o.min[0] + o.max[0]) / 2, (o.min[1] + o.max[1]) / 2, (o.min[2] + o.max[2]) / 2);
        return g;
      }
      case 'cylinder':
      case 'polygon': {
        // Circle or regular polygon (optionally hollow) in the two other axes, extruded along the axis.
        const ax = AXIS(o.axis || 'z'), oth = OTHER(ax);
        const [c0, c1] = o.center;
        const shape = o.kind === 'cylinder'
          ? circlePath(c0, c1, o.radius, THREE.Shape)
          : new THREE.Shape(o.vertices.map(p => V2([c0 + p[0], c1 + p[1]])));
        if (o.innerRadius > 0) shape.holes.push(circlePath(c0, c1, o.innerRadius));
        return extrudeIn(shape, UNIT[oth[0]], UNIT[oth[1]], UNIT[ax], Math.min(...o.range), Math.abs(o.range[1] - o.range[0]));
      }
      case 'extrude': {
        const shape = new THREE.Shape(outline(o.profile).map(V2));
        for (const h of o.holes || []) shape.holes.push(new THREE.Path(outline(h).map(V2)));
        const b = G.extrudeBasis(o.plane);
        return extrudeIn(shape, b.u, b.v, b.w, Math.min(o.range[0], o.range[1]), Math.abs(o.range[1] - o.range[0]));
      }
      case 'revolve': {
        // Lathe turns (r, h) about +Y; map +Y â†’ axis, +Z â†’ first other axis (angle 0), +X â†’ axis Ã— that.
        const ax = AXIS(o.axis || 'z'), oth = OTHER(ax);
        const a = UNIT[ax], e = UNIT[oth[0]], f = [a[1] * e[2] - a[2] * e[1], a[2] * e[0] - a[0] * e[2], a[0] * e[1] - a[1] * e[0]];
        const origin = [0, 0, 0]; origin[oth[0]] = o.center[0]; origin[oth[1]] = o.center[1];
        const [a0, a1] = o.angle || [0, 360];
        const len = Math.min(360, Math.abs(a1 - a0)) * Math.PI / 180;
        const parts = [new THREE.LatheGeometry(o.profile.map(V2), 64, a0 * Math.PI / 180, len)];
        if (len < 2 * Math.PI - 1e-6) {
          // Cap both cut faces of a partial revolve with the profile.
          for (const ang of [a0, a0 + len * 180 / Math.PI]) {
            const cap = new THREE.ShapeGeometry(new THREE.Shape(o.profile.map(V2)));
            const t = ang * Math.PI / 180;
            cap.applyMatrix4(new THREE.Matrix4().makeBasis(new THREE.Vector3(Math.sin(t), 0, Math.cos(t)), new THREE.Vector3(0, 1, 0), new THREE.Vector3(Math.cos(t), 0, -Math.sin(t))));
            parts.push(cap);
          }
        }
        const m = new THREE.Matrix4().makeBasis(V3(f), V3(a), V3(e)).setPosition(V3(origin));
        return parts.map(g => g.applyMatrix4(m));
      }
      case 'sweep': {
        const pts = G.polyline(G.bend3D(o.path, o.bend), 16).map(V3);
        const path = new THREE.CurvePath();
        for (let i = 0; i < pts.length - 1; i++) path.add(new THREE.LineCurve3(pts[i], pts[i + 1]));
        const steps = Math.max(8, pts.length * 2);
        let shape = null;
        if (o.profile) shape = new THREE.Shape(outline(o.profile).map(V2));
        else if (o.size) {
          const [w, h] = o.size;
          shape = new THREE.Shape([V2([-w / 2, -h / 2]), V2([w / 2, -h / 2]), V2([w / 2, h / 2]), V2([-w / 2, h / 2])]);
        } else if (o.innerRadius > 0) {
          shape = circlePath(0, 0, o.radius, THREE.Shape);
          shape.holes.push(circlePath(0, 0, o.innerRadius));
        }
        if (shape) return new THREE.ExtrudeGeometry(shape, { steps, extrudePath: path, bevelEnabled: false, curveSegments: 20 });
        return new THREE.TubeGeometry(path, steps, o.radius, 20, false);
      }
      case 'loft':
        return fromMesh(o.sections ? G.sectionsMesh(o.sections) : G.loftMesh(o.bottom, o.top));
      case 'sweptBlend':
        return fromMesh(G.sweptBlendMesh(o));
    }
    return null;
  }

  function clear(group) {
    for (const c of [...group.children]) {
      group.remove(c);
      c.traverse(n => { n.geometry?.dispose(); n.material?.dispose?.(); n.element?.remove(); });
    }
  }

  function addTemplateLine(group, points, color, label = null) {
    if (!Array.isArray(points) || points.length < 2 || !points.every(p => p?.length === 3 && p.every(Number.isFinite))) return;
    const vertices = points.map(V3);
    const g = new THREE.BufferGeometry().setFromPoints(vertices);
    group.add(new THREE.Line(g, new THREE.LineBasicMaterial({ color, transparent: true, opacity: 0.85, depthWrite: false })));
    if (label) addTemplateLabel(group, label, vertices[0].clone().lerp(vertices[vertices.length - 1], 0.5));
  }

  function addTemplateLabel(group, text, position) {
    const element = document.createElement('div');
    element.className = 'dim-label template-label';
    element.textContent = text;
    const label = new CSS2DObject(element);
    label.position.copy(position);
    group.add(label);
  }

  function setTemplateLayers(options) {
    Object.assign(templateAppearance, options);
    const layers = templateAppearance;
    templateHost.visible = layers.host;
    templateReferences.visible = layers.references;
    templateOrigin.visible = layers.origin;
    templateOpenings.visible = layers.openings;
    templateDimensions.visible = layers.dimensions;
    for (const mesh of templateHost.children) {
      mesh.material.opacity = Number.isFinite(layers.opacity) ? layers.opacity : 0.25;
      mesh.scale.set(1, 1, 1);
      mesh.position.set(0, 0, 0);
      if (!thicknessSource || !Number.isFinite(layers.thicknessMm) || layers.thicknessMm < 1 || layers.thicknessMm > 100000) continue;
      const { axis, anchor, valueMm } = thicknessSource;
      const ratio = layers.thicknessMm / valueMm;
      mesh.scale.setComponent(axis, ratio);
      mesh.position.setComponent(axis, anchor * (1 - ratio));
    }
  }

  function setTemplateScene(data, thickness) {
    for (const group of template.children) clear(group);
    thicknessSource = thickness;
    if (data) {
      for (const host of data.host || []) {
        const vertices = host.triangles;
        if (!Array.isArray(vertices) || vertices.length < 9 || vertices.length % 9 || !vertices.every(Number.isFinite)) continue;
        const g = new THREE.BufferGeometry();
        g.setAttribute('position', new THREE.Float32BufferAttribute(vertices, 3));
        g.computeVertexNormals();
        templateHost.add(new THREE.Mesh(g, new THREE.MeshStandardMaterial({
          color: 0x829fbc, transparent: true, depthWrite: false, side: THREE.DoubleSide,
        })));
      }
      for (const reference of data.references || []) {
        addTemplateLine(templateReferences, reference.points, reference.kind === 'level' ? 0x668c78 : 0x6c9fce);
      }
      for (const opening of data.openings || []) addTemplateLine(templateOpenings, opening.points, 0xca815b);
      for (const dimension of data.dimensions || []) {
        const formatted = dimension.text || (Number.isFinite(dimension.valueMm) ? `${Math.round(dimension.valueMm * 10) / 10} mm` : '');
        addTemplateLine(templateDimensions, dimension.points, 0x888cca, formatted || dimension.label);
      }
      const o = data.insertionOrigin || data.origin;
      if (o?.length === 3 && o.every(Number.isFinite)) {
        const size = Math.max(12, Math.min(150, box.radius * 0.08));
        for (let axis = 0; axis < 3; axis++) {
          const a = [...o], b = [...o];
          a[axis] -= size;
          b[axis] += size;
          addTemplateLine(templateOrigin, [a, b], 0xd19340);
        }
        addTemplateLabel(templateOrigin, data.insertionOrigin ? 'Template insertion origin' : 'Build origin', V3(o));
      }
    }
    setTemplateLayers({ thicknessMm: null });
  }

  function show(sceneData, opts = {}) {
    endMoveDrag(false);
    current = sceneData;
    clear(content);
    for (const [partIndex, o] of (sceneData.objects || []).entries()) {
      if (o.hidden) continue; // switched off by its yes/no parameter
      // Nested-family parts are drawn in their own coordinates, then rotated about z and moved to the insertion point.
      const made = geometry(o.nest ? { ...o, min: o.lmin, max: o.lmax } : o);
      if (!made) continue;
      const nestMatrix = o.nest
        ? new THREE.Matrix4().makeTranslation(o.nest.at[0], o.nest.at[1], o.nest.at[2]).multiply(new THREE.Matrix4().makeRotationZ((o.nest.rotation || 0) * Math.PI / 180))
        : null;
      // Turned parts (blades, flaps): rotate about the pivot, in the part's own coordinates.
      let turn = null;
      if (o.rotate) {
        const p = o.rotate.about, a = o.rotate.deg * Math.PI / 180;
        const r = o.rotate.axis === 'x' ? new THREE.Matrix4().makeRotationX(a) : o.rotate.axis === 'y' ? new THREE.Matrix4().makeRotationY(a) : new THREE.Matrix4().makeRotationZ(a);
        turn = new THREE.Matrix4().makeTranslation(p[0], p[1], p[2]).multiply(r).multiply(new THREE.Matrix4().makeTranslation(-p[0], -p[1], -p[2]));
      }
      for (const g of Array.isArray(made) ? made : [made]) {
      if (turn) g.applyMatrix4(turn);
      if (nestMatrix) g.applyMatrix4(nestMatrix);
      const mesh = new THREE.Mesh(g, material(o));
      mesh.userData = { id: o.id, partIndex, isVoid: !!o.void, detail: o.detail, views: o.views };
      mesh.visible = shown(mesh.userData);
      content.add(mesh);
      if (!o.void) {
        const edges = new THREE.LineSegments(new THREE.EdgesGeometry(g, 25), new THREE.LineBasicMaterial({ color: theme.edge, transparent: true, opacity: theme.edgeOpacity }));
        edges.userData = { edge: true, partIndex, detail: o.detail, views: o.views };
        edges.visible = shown(edges.userData);
        content.add(edges);
      }
      }
    }
    const prev = box;
    box = G.fitBox((sceneData.objects || []).length ? sceneData.objects : symbolBoxes(sceneData.symbols));
    positionParts();
    drawMoveHandles();
    applySelection();
    if (grid) { scene.remove(grid); grid.geometry.dispose(); }
    const span = Math.max(2000, Math.ceil(box.radius * 4 / 500) * 500);
    grid = new THREE.GridHelper(span, Math.round(span / 250), theme.grid1, theme.grid2);
    grid.rotateX(Math.PI / 2);
    grid.position.set(box.center[0], box.center[1], 0);
    scene.add(grid);
    drawPlanes();
    drawDims();
    drawSymbols();
    drawConnectors();
    if (opts.keepCamera) return; // live slider: no camera jumps
    const sizeChanged = !prev || Math.abs(prev.radius - box.radius) > box.radius * 0.2;
    if (sizeChanged || view !== '3d') setView(view, true);
  }

  function drawPlanes() {
    clear(planeGroup);
    if (!current || exploded || !showPlanes || view === '3d') return;
    const mat = new THREE.LineDashedMaterial({ color: theme.plane, dashSize: 40, gapSize: 25 });
    for (const p of current.planes || []) {
      const seg = G.planeSegment(p, view === 'section' ? 'side' : view, box);
      if (!seg) continue;
      const g = new THREE.BufferGeometry().setFromPoints(seg.map(v => new THREE.Vector3(...v)));
      const line = new THREE.Line(g, mat);
      line.computeLineDistances();
      planeGroup.add(line);
    }
  }

  /** Overall W / D / H as gold dimension lines with end ticks, offset from the object. */
  function drawDims() {
    for (const c of [...dimGroup.children]) { dimGroup.remove(c); c.geometry?.dispose(); c.material?.dispose(); if (c.element) c.element.remove(); }
    if (!current || exploded || !showDims || box.empty) return;
    const [x0, y0, z0] = box.min, [x1, y1, z1] = box.max;
    const off = Math.max(box.size[0], box.size[1], box.size[2]) * 0.08 + 60, tick = off * 0.35;
    const mat = new THREE.LineBasicMaterial({ color: theme.dim });
    const segs = [];
    const dim = (a, b, tickDir, value, labelAt) => {
      segs.push(a, b);
      for (const p of [a, b]) segs.push(p.clone().addScaledVector(tickDir, -tick / 2), p.clone().addScaledVector(tickDir, tick / 2));
      const el = document.createElement('div');
      el.className = 'dim-label';
      el.textContent = fmt(value);
      const lbl = new CSS2DObject(el);
      lbl.position.copy(labelAt);
      dimGroup.add(lbl);
    };
    const V = (x, y, z) => new THREE.Vector3(x, y, z);
    if (view !== 'side' && view !== 'section') dim(V(x0, y0 - off, z0), V(x1, y0 - off, z0), V(0, 1, 0), x1 - x0, V((x0 + x1) / 2, y0 - off, z0));
    if (view !== 'front') dim(V(x1 + off, y0, z0), V(x1 + off, y1, z0), V(1, 0, 0), y1 - y0, V(x1 + off, (y0 + y1) / 2, z0));
    if (view !== 'plan') dim(V(x0 - off, y0, z0), V(x0 - off, y0, z1), V(1, 0, 0), z1 - z0, V(x0 - off, y0, (z0 + z1) / 2));
    dimGroup.add(new THREE.LineSegments(new THREE.BufferGeometry().setFromPoints(segs), mat));
  }

  function fmt(mm) {
    if (units === 'imperial') return G.formatLength(mm, 'imperial');
    return Math.round(mm).toLocaleString('en-US').replace(/,/g, '\u2009');
  }

  /** Revit-style visibility: detail level, the view it shows in, voids toggle. */
  function shown(u) {
    if (u.isVoid) return showVoids;
    if (u.detail && !u.detail.includes(detail)) return false;
    if (u.views && view !== '3d' && !u.views.includes(view === 'section' ? 'side' : view)) return false;
    if (view === 'plan' && current?.symbolOnly && !exploded) return false;   // the 2D symbol replaces the 3D in plan
    return true;
  }
  function applyVisibility() {
    content.children.forEach(m => { m.visible = shown(m.userData); });
    drawSymbols();
  }

  /** MEP connectors: a ring (or rectangle) on the connector face and a short arrow the way it faces, coloured by domain. */
  const CONNECTOR_COLORS = { duct: 0x378ADD, pipe: 0xD85A30, electrical: 0xBA7517, cabletray: 0x7F77DD, conduit: 0x7F77DD };
  function drawConnectors() {
    clear(connectorGroup);
    if (exploded) return;
    for (const c of current?.connectors || []) {
      const color = CONNECTOR_COLORS[c.domain] ?? 0x378ADD;
      const mat = new THREE.LineBasicMaterial({ color, depthTest: false, transparent: true });
      const dir = new THREE.Vector3(...c.dir), at = new THREE.Vector3(...c.at);
      // Two directions across the face.
      const a = Math.abs(c.dir[2]) > 0.5 ? new THREE.Vector3(1, 0, 0) : new THREE.Vector3(0, 0, 1);
      const b = new THREE.Vector3().crossVectors(dir, a).normalize();
      const size = c.diameter || Math.max(c.width || 0, c.height || 0) || 40;
      let pts;
      if (c.shape === 'rect' && c.width) {
        const w = c.width / 2, h = c.height / 2;
        pts = [[-w, -h], [w, -h], [w, h], [-w, h], [-w, -h]].map(([x, y]) => at.clone().addScaledVector(a, x).addScaledVector(b, y));
      } else {
        const r = (c.diameter || 30) / 2;
        pts = Array.from({ length: 41 }, (_, i) => { const t = i / 40 * Math.PI * 2; return at.clone().addScaledVector(a, Math.cos(t) * r).addScaledVector(b, Math.sin(t) * r); });
      }
      const ring = new THREE.Line(new THREE.BufferGeometry().setFromPoints(pts), mat);
      ring.renderOrder = 10; connectorGroup.add(ring);
      const tip = at.clone().addScaledVector(dir, Math.max(40, size * 0.6));
      const arrow = new THREE.Line(new THREE.BufferGeometry().setFromPoints([at, tip]), mat);
      arrow.renderOrder = 10; connectorGroup.add(arrow);
      const head = new THREE.Mesh(new THREE.ConeGeometry(Math.max(5, size * 0.06), Math.max(12, size * 0.15), 16), new THREE.MeshBasicMaterial({ color, depthTest: false }));
      head.position.copy(tip); head.quaternion.setFromUnitVectors(new THREE.Vector3(0, 1, 0), dir); head.renderOrder = 10;
      connectorGroup.add(head);
    }
  }

  /** 2D plan symbols: symbolic lines on the floor, shown in Plan only (as in Revit). */
  function drawSymbols() {
    clear(symbolGroup);
    if (!current || exploded || view !== 'plan') return;
    const mat = () => new THREE.LineBasicMaterial({ color: theme.edge, transparent: true, opacity: Math.max(0.85, theme.edgeOpacity) });
    for (const y of current.symbols || []) {
      if (y.hidden || (y.detail && !y.detail.includes(detail))) continue;
      if (y.kind === 'text') { symbolGroup.add(textSprite(y)); continue; }
      let pts;
      if (y.kind === 'arc') {
        const n = Math.max(12, Math.ceil((y.a1 - y.a0) / 5));
        pts = Array.from({ length: n + 1 }, (_, i) => { const a = (y.a0 + (y.a1 - y.a0) * i / n) * Math.PI / 180; return [y.center[0] + y.radius * Math.cos(a), y.center[1] + y.radius * Math.sin(a)]; });
      } else pts = y.closed ? [...y.points, y.points[0]] : y.points;
      const g = new THREE.BufferGeometry().setFromPoints(pts.map(p => new THREE.Vector3(p[0], p[1], 1)));
      symbolGroup.add(new THREE.Line(g, mat()));
      if (y.kind === 'mask' || y.kind === 'filled') {
        const sh = new THREE.Shape(y.points.map(p => new THREE.Vector2(p[0], p[1])));
        const m = new THREE.Mesh(new THREE.ShapeGeometry(sh), new THREE.MeshBasicMaterial(y.kind === 'filled'
          ? { color: theme.edge, transparent: true, opacity: 0.55, depthWrite: false }
          : { color: 0xffffff, transparent: true, opacity: 0.35, depthWrite: false }));
        m.position.z = 0.5; symbolGroup.add(m);
      }
    }
  }

  /** 2D families have no solids: frame their drawing instead (a thin box per symbol). */
  function symbolBoxes(symbols) {
    return (symbols || []).map(y => {
      const pts = y.points || (y.kind === 'arc' ? [[y.center[0] - y.radius, y.center[1] - y.radius], [y.center[0] + y.radius, y.center[1] + y.radius]] : y.center ? [y.center] : []);
      if (!pts.length) return null;
      const xs = pts.map(p => p[0]), ys = pts.map(p => p[1]);
      return { min: [Math.min(...xs), Math.min(...ys), 0], max: [Math.max(...xs) + 1, Math.max(...ys) + 1, 1] };
    }).filter(Boolean);
  }

  /** Text as a flat label on the floor; height is mm on paper, drawn at 1:20 so it reads at model scale. */
  function textSprite(y) {
    const px = 64, cv = document.createElement('canvas'), g = cv.getContext('2d');
    g.font = `${px}px sans-serif`;
    const w = Math.ceil(g.measureText(y.text).width) + 8;
    cv.width = w; cv.height = px + 16;
    g.font = `${px}px sans-serif`; g.fillStyle = '#' + new THREE.Color(theme.edge).getHexString(); g.textBaseline = 'middle'; g.textAlign = 'center';
    g.fillText(y.text, w / 2, cv.height / 2);
    const tex = new THREE.CanvasTexture(cv);
    const h = y.height * 20 * cv.height / px, ww = h * w / cv.height;
    const m = new THREE.Mesh(new THREE.PlaneGeometry(ww, h), new THREE.MeshBasicMaterial({ map: tex, transparent: true, depthWrite: false }));
    m.position.set(y.center[0], y.center[1], 1.5);
    return m;
  }

  function setView(v, refit) {
    view = v;
    renderer.clippingPlanes = v === 'section' ? [section] : [];
    for (const group of [templateOrigin, templateDimensions]) {
      for (const item of group.children) {
        if (item.isCSS2DObject) item.visible = v !== 'section' || section.distanceToPoint(item.position) >= 0;
      }
    }
    applyVisibility();
    const c = new THREE.Vector3(...layoutBox.center);
    const r = Math.max(layoutBox.radius, 200);
    if (v === '3d') {
      camera = persp;
      controls.object = persp;
      controls.enableRotate = true;
      if (refit !== false) {
        const dir = new THREE.Vector3(1.1, -1.7, 1.0).normalize();
        persp.position.copy(c).addScaledVector(dir, r * 3.2);
        controls.target.copy(c);
      }
    } else {
      camera = ortho;
      controls.object = ortho;
      controls.enableRotate = false;
      ortho.up.set(...(v === 'plan' ? [0, 1, 0] : [0, 0, 1]));
      ortho.position.copy(c).addScaledVector(new THREE.Vector3(...VIEW_DIRECTIONS[v]), r * 4);
      ortho.zoom = 1;
      controls.target.copy(c);
      fitOrtho(r * 1.25);
    }
    persp.lookAt(controls.target);
    controls.update();
    drawPlanes();
    drawDims();
  }

  /** Render now and return a PNG (or a JPEG at most maxSide px, on the panel's background). */
  function capture(maxSide) {
    renderer.render(scene, camera);
    let url = renderer.domElement.toDataURL('image/png');
    if (maxSide) {
      const src = renderer.domElement, k = Math.min(1, maxSide / Math.max(src.width, src.height));
      const c = document.createElement('canvas');
      c.width = Math.round(src.width * k); c.height = Math.round(src.height * k);
      const g = c.getContext('2d');
      let el = container, bg = 'rgba(0, 0, 0, 0)';
      while (el && (bg === 'rgba(0, 0, 0, 0)' || bg === 'transparent')) { bg = getComputedStyle(el).backgroundColor; el = el.parentElement; }
      g.fillStyle = bg && bg !== 'rgba(0, 0, 0, 0)' ? bg : '#131418';
      g.fillRect(0, 0, c.width, c.height);
      g.drawImage(src, 0, 0, c.width, c.height);
      url = c.toDataURL('image/jpeg', 0.85);
    }
    return url;
  }

  // The host scene is review context and stays local when rendering AI inputs or saved thumbnails.
  function captureGenerated(maxSide) {
    const wasVisible = template.visible;
    template.visible = false;
    moveHandles.visible = false;
    const displacement = moveDrag ? moveHandles.position.clone() : null;
    if (displacement) positionMovedParts(new THREE.Vector3());
    try { return capture(maxSide); }
    finally {
      template.visible = wasVisible;
      moveHandles.visible = true;
      if (displacement) positionMovedParts(displacement);
    }
  }

  function fitOrtho(half) {
    const w = container.clientWidth || 1, h = container.clientHeight || 1, aspect = w / h;
    ortho.left = -half * aspect; ortho.right = half * aspect; ortho.top = half; ortho.bottom = -half;
    ortho.updateProjectionMatrix();
  }

  function resize() {
    const w = container.clientWidth || 1, h = container.clientHeight || 1;
    renderer.setSize(w, h, false);
    labels.setSize(w, h);
    renderer.domElement.style.width = '100%';
    renderer.domElement.style.height = '100%';
    persp.aspect = w / h;
    persp.updateProjectionMatrix();
    if (camera === ortho) fitOrtho((ortho.top - ortho.bottom) / 2 || box.radius * 1.25);
  }

  const ro = new ResizeObserver(resize);
  ro.observe(container);
  resize();

  let running = true;
  (function loop() {
    if (!running) return;
    requestAnimationFrame(loop);
    controls.update();
    renderer.render(scene, camera);
    labels.render(scene, camera);
  })();

  return {
    show,
    setTemplateScene,
    setTemplateLayers,
    setView: v => setView(v, true),
    setMoveHandles(indices, callback) {
      endMoveDrag(false);
      moveParts = indices;
      onMove = callback;
      drawMoveHandles();
    },
    setSelectedParts(indices) { selected = new Set(indices); applySelection(); },
    setExplosion(on, value, refit = true) {
      endMoveDrag(false);
      const previous = layoutBox;
      const wasExploded = exploded;
      exploded = !!(on && value > 0);
      spacing = value;
      positionParts();
      drawConnectors();
      if (wasExploded !== exploded) {
        applyVisibility();
        drawPlanes();
        drawDims();
      }
      if (refit || view !== '3d') setView(view, true);
      else {
        const shift = new THREE.Vector3(...layoutBox.center).sub(new THREE.Vector3(...previous.center));
        controls.target.add(shift);
        persp.position.add(shift);
        const scale = Math.max(layoutBox.radius, 200) / Math.max(previous.radius, 200);
        persp.position.sub(controls.target).multiplyScalar(scale).add(controls.target);
        controls.update();
      }
    },
    setShowVoids(on) { showVoids = on; applyVisibility(); },
    /** 'coarse' | 'medium' | 'fine' */
    setDetail(level) { detail = ['coarse', 'medium', 'fine'].includes(level) ? level : 'fine'; applyVisibility(); },
    setShowPlanes(on) { showPlanes = on; drawPlanes(); },
    setShowDims(on) { showDims = on; drawDims(); },
    setUnits(u) { units = u; drawDims(); },
    /** 'dark' | 'light': grid, edges, planes and dimension colours follow the app theme. */
    setTheme(name) {
      theme = THEMES[name] || THEMES.dark;
      applySelection();
      if (grid) { scene.remove(grid); grid.geometry.dispose(); grid = null; }
      if (current) {
        const span = Math.max(2000, Math.ceil(box.radius * 4 / 500) * 500);
        grid = new THREE.GridHelper(span, Math.round(span / 250), theme.grid1, theme.grid2);
        grid.rotateX(Math.PI / 2); grid.position.set(box.center[0], box.center[1], 0); scene.add(grid);
      }
      drawPlanes(); drawDims();
    },
    get view() { return view; },
    /** PNG data URL of the current view (used for the AI review when Revit image export is unavailable). */
    /** PNG of the current view, or of a named view ('3d', 'front', 'side', 'plan'; true = '3d'); JPEG when maxSide is set. */
    snapshot(view3d = true, maxSide = 0) {
      const before = view;
      const want = typeof view3d === 'string' ? view3d : view3d ? '3d' : null;
      if (want && view !== want) setView(want, true);
      try { return captureGenerated(maxSide); }
      finally { if (before !== view) setView(before, true); }
    },
    /**
     * A clean render for the AI check (no planes or dimensions): { view } for a named view, { az, el } for a camera
     * direction in degrees (az 0 = from the front, 90 = from the right), and { focus: [ids] } to frame only those parts.
     */
    shot(o = {}, maxSide = 1200) {
      const before = view;
      const pv = planeGroup.visible, dv = dimGroup.visible;
      planeGroup.visible = false; dimGroup.visible = false;
      try {
        let c = new THREE.Vector3(...box.center), r = Math.max(box.radius, 200);
        if (o.focus && current) {
          const ids = new Set(o.focus.map(x => String(x).toLowerCase()));
          const mine = current.objects.filter(x => !x.void && ids.has(String(x.id).replace(/#\d+/g, '').toLowerCase()));
          if (mine.length) {
            const mn = [0, 1, 2].map(i => Math.min(...mine.map(x => x.min[i]))), mx = [0, 1, 2].map(i => Math.max(...mine.map(x => x.max[i])));
            c = new THREE.Vector3((mn[0] + mx[0]) / 2, (mn[1] + mx[1]) / 2, (mn[2] + mx[2]) / 2);
            r = Math.max(Math.hypot(mx[0] - mn[0], mx[1] - mn[1], mx[2] - mn[2]) / 2, 20);
          }
        }
        if (o.az !== undefined && o.az !== null) {
          setView('3d', true);
          const az = o.az * Math.PI / 180, el = (o.el || 0) * Math.PI / 180;
          const dir = new THREE.Vector3(Math.sin(az) * Math.cos(el), -Math.cos(az) * Math.cos(el), Math.sin(el));
          persp.position.copy(c).addScaledVector(dir, r * 3.2);
          controls.target.copy(c);
          persp.lookAt(c);
        } else {
          setView(o.view || '3d', true);
          if (o.focus) {
            if (camera === persp) {
              const dir = new THREE.Vector3(1.1, -1.7, 1.0).normalize();
              persp.position.copy(c).addScaledVector(dir, r * 3.2);
              controls.target.copy(c); persp.lookAt(c);
            } else {
              ortho.position.copy(c).addScaledVector(new THREE.Vector3(...VIEW_DIRECTIONS[view]), r * 4);
              controls.target.copy(c); fitOrtho(r * 1.25);
            }
          }
        }
        controls.update();
        return captureGenerated(maxSide);
      } finally {
        planeGroup.visible = pv; dimGroup.visible = dv;
        setView(before, true);
      }
    },
    dispose() {
      running = false;
      ro.disconnect();
      for (const group of [content, planeGroup, dimGroup, symbolGroup, connectorGroup, guideGroup, template, moveHandles]) clear(group);
      renderer.dispose();
      renderer.domElement.remove();
      labels.domElement.remove();
    },
  };
}
