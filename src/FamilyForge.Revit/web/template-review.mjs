// Host thickness is derived from extracted geometry in FamilyForge millimetres.
export function hostThickness(scene, placement) {
  const axis = placement === 'wall based' ? 1
    : ['ceiling based', 'floor based'].includes(placement) ? 2 : null;
  if (axis === null || scene?.host?.length !== 1) return null;

  const points = scene.host[0].triangles;
  if (!Array.isArray(points) || points.length < 9 || points.length % 9 !== 0 || !points.every(Number.isFinite)) return null;
  let min = Infinity, max = -Infinity;
  for (let i = axis; i < points.length; i += 3) {
    min = Math.min(min, points[i]);
    max = Math.max(max, points[i]);
  }

  const valueMm = max - min;
  const origin = scene.origin?.[axis];
  if (!Number.isFinite(origin) || !Number.isFinite(valueMm) || valueMm < 1 || valueMm > 100000) return null;
  const nativeThickness = scene.host[0].thicknessMm;
  if (nativeThickness != null && (!Number.isFinite(nativeThickness) || Math.abs(nativeThickness - valueMm) > 1)) return null;

  const nearMin = Math.abs(origin - min), nearMax = Math.abs(origin - max);
  if (Math.min(nearMin, nearMax) > Math.min(1, valueMm / 10)) return null;
  return { axis, anchor: nearMin < nearMax ? min : max, valueMm };
}
