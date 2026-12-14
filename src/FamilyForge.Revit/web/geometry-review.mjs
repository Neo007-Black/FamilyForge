const AXES = ['x', 'y', 'z'];
const MAX_MOVEMENT_MM = 100000;
const PLANE_TOLERANCE_MM = 0.01;

export function editableBoxes(spec, parts) {
  return parts.length > 0 && parts.every(part => {
    if (part.nestedId || typeof part.id !== 'string') return false;
    const solid = spec?.solids?.find(s => s.id?.toLowerCase() === part.id.toLowerCase());
    return !!solid && solid.kind === 'box' && !solid.void && !solid.repeat && !solid.rotate;
  });
}

export function plainNumericBox(solid) {
  return !solid.fillet && AXES.every(axis => solid[axis]?.length === 2 && solid[axis].every(Number.isFinite));
}

export function boundedEditNumber(value, limit = MAX_MOVEMENT_MM) {
  if (typeof value !== 'string' || value.trim() === '') return null;
  const n = Number(value);
  return Number.isFinite(n) && Math.abs(n) <= limit ? n : null;
}

export function templateSnapTargets(scene) {
  const targets = [];
  if (!scene) return targets;
  const entries = [...(scene.references || []).filter(r => r.kind === 'plane'), ...(scene.hostFaces || [])];
  for (const p of entries) {
    const normal = p.normal;
    if (!Array.isArray(normal) || normal.length !== 3 || !normal.every(Number.isFinite)) continue;
    const axis = normal.findIndex(n => Math.abs(Math.abs(n) - 1) < 1e-6);
    if (axis < 0 || normal.some((n, i) => i !== axis && Math.abs(n) >= 1e-6)) continue;
    const point = p.points?.[0], coordinate = point?.[axis];
    if (!Number.isFinite(coordinate) || Math.abs(coordinate) > MAX_MOVEMENT_MM || p.points.length < 3
      || !p.points.every(v => v?.length === 3 && v.every(Number.isFinite) && Math.abs(v[axis] - coordinate) <= PLANE_TOLERANCE_MM)) continue;
    if (targets.some(t => t.axis === AXES[axis] && Math.abs(t.coordinate - coordinate) <= PLANE_TOLERANCE_MM)) continue;
    targets.push({ axis: AXES[axis], coordinate, label: p.label || 'Template plane' });
  }
  return targets;
}

export function snapOffset(object, face, target) {
  if (!target || !['min', 'max'].includes(face)) return null;
  const axis = AXES.indexOf(target.axis);
  if (axis < 0) return null;
  const bound = object?.[face]?.[axis];
  if (!Number.isFinite(bound) || !Number.isFinite(target.coordinate)) return null;
  const delta = Math.round((target.coordinate - bound) * 1000) / 1000;
  if (!Number.isFinite(delta) || Math.abs(delta) > MAX_MOVEMENT_MM) return null;
  const offset = [0, 0, 0];
  offset[axis] = delta;
  return offset;
}
