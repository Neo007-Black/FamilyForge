// Pure helpers shared by the preview, the app and the tests. No DOM, no Three.js.
// Loaded as a classic script (sets globalThis.FFGeom) so it also works inlined and under Node.
(function (root) {
  'use strict';

  const AXES = { x: [1, 0, 0], y: [0, 1, 0], z: [0, 0, 1] };

  /** Bounding box of scene objects (mm). Voids are ignored unless includeVoids. */
  function fitBox(objects, includeVoids) {
    const min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity];
    let n = 0;
    for (const o of objects || []) {
      if (o.void && !includeVoids) continue;
      for (let i = 0; i < 3; i++) { min[i] = Math.min(min[i], o.min[i]); max[i] = Math.max(max[i], o.max[i]); }
      n++;
    }
    if (!n) return { min: [-500, -500, 0], max: [500, 500, 1000], center: [0, 0, 500], size: [1000, 1000, 1000], radius: 866, empty: true };
    const size = [max[0] - min[0], max[1] - min[1], max[2] - min[2]];
    const center = [(min[0] + max[0]) / 2, (min[1] + max[1]) / 2, (min[2] + max[2]) / 2];
    return { min, max, center, size, radius: Math.hypot(size[0], size[1], size[2]) / 2, empty: false };
  }

  function explodedOffsets(objects, spacing) {
    const offsets = objects.map(() => [0, 0, 0]);
    const parts = objects.map((o, index) => ({ o, index })).filter(({ o }) => !o.hidden && !o.void);
    if (spacing <= 0 || parts.length < 2) return offsets;

    const ov1 = (lo1, hi1, lo2, hi2, eps = 0) => Math.min(hi1, hi2) - Math.max(lo1, lo2) + eps;
    const natAxisOf = (o, sz) => {
      if (o.axis === 'x' || o.plane === 'yz') return 0;
      if (o.axis === 'y' || o.plane === 'xz') return 1;
      if (o.axis === 'z' || o.plane === 'xy') return 2;
      const ord = [0, 1, 2].map(k => ({ k, s: sz[k] })).sort((a, b) => a.s - b.s);
      return ord[0].s < ord[1].s * 0.65 ? ord[0].k : -1;
    };

    const nestGroups = new Map();
    for (const p of parts) {
      const n = p.o.nest;
      const key = n
        ? `nest:${n.id}@${(n.at || [0, 0, 0]).map(v => Number(v).toFixed(3)).join(',')}#${n.rotation || 0}/${n.radialAxis || ''}/${n.radialDeg || 0}`
        : `part:${p.index}`;
      if (!nestGroups.has(key)) nestGroups.set(key, []);
      nestGroups.get(key).push(p);
    }

    const rawGroups = nestGroups.size >= 2 ? [...nestGroups.values()] : parts.map(p => [p]);
    const units = rawGroups.map((members, uid) => {
      const min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity];
      for (const m of members) {
        for (let k = 0; k < 3; k++) {
          min[k] = Math.min(min[k], m.o.min[k]);
          max[k] = Math.max(max[k], m.o.max[k]);
        }
      }
      const size = [0, 1, 2].map(k => Math.max(0, max[k] - min[k]));
      const center = [0, 1, 2].map(k => (min[k] + max[k]) / 2);
      const vol = Math.max(size[0], 0.1) * Math.max(size[1], 0.1) * Math.max(size[2], 0.1);
      const first = members[0].o;
      return {
        uid, members, min, max, size, center, vol,
        sourceGroup: first.nest?.id || first.sourceId || '',
        natAxis: natAxisOf(first, size),
        axis: 2, sign: 1, d: 0, isAnchor: false, batchId: -1,
      };
    });

    const anchor = units.reduce((best, u) => (u.vol > best.vol ? u : best));
    anchor.isAnchor = true;

    const box = fitBox(parts.map(p => p.o));
    const maxDim = Math.max(box.size[0], box.size[1], box.size[2], 1);
    const gap = Math.max(maxDim * 0.08, box.radius * 0.09, 1) * spacing;
    const transTol = Math.min(gap * 0.05, 0.25);

    const aMin = anchor.min, aMax = anchor.max, aCenter = anchor.center, aSize = anchor.size;
    const transRatio = (u, k) => {
      let r = 1;
      for (let m = 0; m < 3; m++) {
        if (m === k) continue;
        const ov = Math.max(0, ov1(u.min[m], u.max[m], aMin[m], aMax[m]));
        const denom = Math.max(1e-3, Math.min(u.size[m], aSize[m]));
        r *= Math.min(1, ov / denom);
      }
      return r;
    };

    const fallbackCycle = [[2, 1], [2, -1], [1, 1], [1, -1], [0, 1], [0, -1]];
    let fallbackIdx = 0;
    const enclosedAxisCount = [0, 0, 0];

    for (const u of units) {
      if (u.isAnchor) continue;
      let bestA = null, bestB = null;
      for (let k = 0; k < 3; k++) {
        const halfA = Math.max(aSize[k] / 2, 1e-3);
        const tol = Math.min(aSize[k], u.size[k]) * 0.25 + 1e-3;
        const tOv = transRatio(u, k);
        const natBonus = u.natAxis === k ? 0.35 : 0;
        for (const s of [1, -1]) {
          const facePos = s > 0 ? aMax[k] : aMin[k];
          const uNear = s > 0 ? u.min[k] : u.max[k];
          const uFar = s > 0 ? u.max[k] : u.min[k];
          const signedNear = s * (uNear - facePos);
          const protrusion = s * (uFar - facePos);
          const normOffset = s * (u.center[k] - aCenter[k]) / halfA;

          if (signedNear >= -tol) {
            const score = tOv * 2.0 + Math.min(normOffset, 3.0) * 0.5 + natBonus;
            if (!bestA || score > bestA.score) bestA = { axis: k, sign: s, score };
          } else if (protrusion > 1e-3) {
            const score = normOffset + 0.5 * (protrusion / Math.max(aSize[k], 1e-3)) + natBonus;
            if (!bestB || score > bestB.score) bestB = { axis: k, sign: s, score };
          }
        }
      }

      if (bestA) {
        u.axis = bestA.axis; u.sign = bestA.sign;
      } else if (bestB) {
        u.axis = bestB.axis; u.sign = bestB.sign;
      } else {
        let bestK = -1, bestNorm = 0;
        for (let k = 0; k < 3; k++) {
          const n = Math.abs(u.center[k] - aCenter[k]) / Math.max(aSize[k] / 2, 1e-3);
          if (n > bestNorm) { bestNorm = n; bestK = k; }
        }
        if (bestNorm > 0.15 && bestK >= 0) {
          u.axis = bestK;
          u.sign = u.center[bestK] >= aCenter[bestK] ? 1 : -1;
        } else if (u.natAxis >= 0) {
          u.axis = u.natAxis;
          u.sign = (enclosedAxisCount[u.natAxis]++ % 2 === 0) ? 1 : -1;
        } else {
          const pick = fallbackCycle[fallbackIdx++ % fallbackCycle.length];
          u.axis = pick[0]; u.sign = pick[1];
        }
      }
    }

    const shiftedBounds = (u, d) => {
      const min = u.min.slice(), max = u.max.slice();
      min[u.axis] += u.sign * d;
      max[u.axis] += u.sign * d;
      return { min, max };
    };
    const overlapTransverse = (b1, b2, ax, tol) => {
      for (let m = 0; m < 3; m++) {
        if (m === ax) continue;
        if (ov1(b1.min[m], b1.max[m], b2.min[m], b2.max[m], tol) <= 0) return false;
      }
      return true;
    };
    const pushPast = (u, blkBounds) => u.sign > 0
      ? blkBounds.max[u.axis] + gap - u.min[u.axis]
      : u.max[u.axis] - (blkBounds.min[u.axis] - gap);

    // Group co-planar identical siblings (e.g. bolt circles, corner legs) so they move together cleanly.
    const batches = [];
    const movable = units.filter(u => !u.isAnchor).sort((a, b) => (a.sign * a.center[a.axis]) - (b.sign * b.center[b.axis]));
    for (const u of movable) {
      let target = null;
      if (u.sourceGroup) {
        for (const batch of batches) {
          const f = batch[0];
          if (f.sourceGroup !== u.sourceGroup || f.axis !== u.axis || f.sign !== u.sign) continue;
          if (Math.abs(f.min[u.axis] - u.min[u.axis]) >= 0.5 || Math.abs(f.max[u.axis] - u.max[u.axis]) >= 0.5) continue;
          if (batch.some(m => overlapTransverse(m, u, u.axis, transTol))) continue;
          target = batch;
          break;
        }
      }
      if (!target) { target = []; batches.push(target); }
      u.batchId = batches.indexOf(target);
      target.push(u);
    }

    const placed = [{ u: anchor, b: { min: anchor.min.slice(), max: anchor.max.slice() } }];
    for (const batch of batches) {
      let d = gap;
      let changed = true, guard = 0;
      while (changed && guard++ < 64) {
        changed = false;
        for (const u of batch) {
          const ub = shiftedBounds(u, d);
          const ax = u.axis;
          for (const p of placed) {
            if (!overlapTransverse(ub, p.b, ax, transTol)) continue;
            const sameRay = p.u.isAnchor || (p.u.axis === ax && p.u.sign === u.sign);
            const tooClose = sameRay
              ? (u.sign > 0 ? ub.min[ax] < p.b.max[ax] + gap - 1e-6 : ub.max[ax] > p.b.min[ax] - gap + 1e-6)
              : ov1(ub.min[ax], ub.max[ax], p.b.min[ax], p.b.max[ax], gap - 1e-6) > 0;
            if (tooClose) {
              const need = pushPast(u, p.b);
              if (need > d + 1e-6) { d = need; changed = true; }
            }
          }
        }
      }
      for (const u of batch) {
        u.d = d;
        placed.push({ u, b: shiftedBounds(u, d) });
      }
    }

    // Global cross-axis zero-overlap guarantee pass.
    const aabbOverlap3D = (b1, b2) =>
      ov1(b1.min[0], b1.max[0], b2.min[0], b2.max[0], 1e-3) > 0 &&
      ov1(b1.min[1], b1.max[1], b2.min[1], b2.max[1], 1e-3) > 0 &&
      ov1(b1.min[2], b1.max[2], b2.min[2], b2.max[2], 1e-3) > 0;

    for (let pass = 0; pass < placed.length * 4; pass++) {
      let any = false;
      for (let i = 0; i < placed.length; i++) {
        for (let j = i + 1; j < placed.length; j++) {
          const p1 = placed[i], p2 = placed[j];
          if (!aabbOverlap3D(p1.b, p2.b)) continue;
          const mover = p1.u.isAnchor ? p2.u
            : p2.u.isAnchor ? p1.u
            : (p2.u.d > p1.u.d + 1e-6 || (Math.abs(p2.u.d - p1.u.d) <= 1e-6 && p2.u.vol <= p1.u.vol)) ? p2.u : p1.u;
          const blk = mover === p1.u ? p2 : p1;
          const need = pushPast(mover, blk.b);
          if (need > mover.d + 1e-6) {
            const bid = mover.batchId;
            for (const item of placed) {
              if (!item.u.isAnchor && (item.u === mover || (bid >= 0 && item.u.batchId === bid))) {
                item.u.d = Math.max(item.u.d, need);
                item.b = shiftedBounds(item.u, item.u.d);
              }
            }
            any = true;
          }
        }
      }
      if (!any) break;
    }

    for (const u of units) {
      if (u.isAnchor || u.d <= 0) continue;
      for (const m of u.members) {
        offsets[m.index][u.axis] = u.sign * u.d;
      }
    }
    return offsets;
  }

  /** Local (u, v, w=extrusion) axes in world space for an extrude sketch plane. */
  function extrudeBasis(plane) {
    switch (plane) {
      case 'xz': return { u: AXES.x, v: AXES.z, w: AXES.y };
      case 'yz': return { u: AXES.y, v: AXES.z, w: AXES.x };
      default: return { u: AXES.x, v: AXES.y, w: AXES.z };
    }
  }

  /** Map a local extrude point (u, v, w) to world [x, y, z]. */
  function extrudePoint(plane, u, v, w) {
    const b = extrudeBasis(plane);
    return [0, 1, 2].map(i => b.u[i] * u + b.v[i] * v + b.w[i] * w);
  }

  /** Signed area (positive = counter-clockwise). */
  function polygonArea(pts) {
    let a = 0;
    for (let i = 0; i < pts.length; i++) {
      const p = pts[i], q = pts[(i + 1) % pts.length];
      a += p[0] * q[1] - q[0] * p[1];
    }
    return a / 2;
  }

  /** Triangulated closed loft between two sections [cx, cy, w, d, z, r] (r > 0 = circle). Returns { positions, indices }. */
  function loftMesh(bottom, top) {
    if ((bottom[5] || 0) > 0 || (top[5] || 0) > 0) return roundLoftMesh(bottom, top, 64);
    const ring = s => [
      [s[0] - s[2] / 2, s[1] - s[3] / 2, s[4]], [s[0] + s[2] / 2, s[1] - s[3] / 2, s[4]],
      [s[0] + s[2] / 2, s[1] + s[3] / 2, s[4]], [s[0] - s[2] / 2, s[1] + s[3] / 2, s[4]],
    ];
    const v = ring(bottom).concat(ring(top));
    const idx = [
      0, 2, 1, 0, 3, 2,       // bottom (facing down)
      4, 5, 6, 4, 6, 7,       // top (facing up)
    ];
    for (let i = 0; i < 4; i++) {
      const a = i, b = (i + 1) % 4, c = b + 4, d = a + 4;
      idx.push(a, b, c, a, c, d);
    }
    return { positions: v.flat(), indices: idx };
  }

  /** Point on a section's outline in direction `a` (radians): circles by radius, rectangles by ray intersection. */
  function sectionPoint(s, a) {
    const c = Math.cos(a), sn = Math.sin(a);
    if ((s[5] || 0) > 0) return [s[0] + s[5] * c, s[1] + s[5] * sn, s[4]];
    const k = Math.min(Math.abs(c) > 1e-9 ? (s[2] / 2) / Math.abs(c) : Infinity, Math.abs(sn) > 1e-9 ? (s[3] / 2) / Math.abs(sn) : Infinity);
    return [s[0] + k * c, s[1] + k * sn, s[4]];
  }

  function roundLoftMesh(bottom, top, n) {
    const pos = [], idx = [];
    for (const s of [bottom, top]) for (let i = 0; i < n; i++) pos.push(...sectionPoint(s, -0.75 * Math.PI + (i / n) * 2 * Math.PI));
    pos.push(bottom[0], bottom[1], bottom[4], top[0], top[1], top[4]); // cap centres
    const cb = 2 * n, ct = 2 * n + 1;
    for (let i = 0; i < n; i++) {
      const j = (i + 1) % n;
      idx.push(i, j, n + j, i, n + j, n + i);   // side
      idx.push(cb, j, i);                        // bottom cap (facing down)
      idx.push(ct, n + i, n + j);                // top cap
    }
    return { positions: pos, indices: idx };
  }

  // ---------------------------------------------------------------- rounded corners and bends (mirror of C# Curves)


  const v3 = { sub: (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]], add: (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]],
    mul: (a, k) => [a[0] * k, a[1] * k, a[2] * k], dot: (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2],
    cross: (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]],
    len: a => Math.hypot(a[0], a[1], a[2]) };
  v3.norm = a => { const l = v3.len(a); return l < 1e-12 ? [0, 0, 0] : v3.mul(a, 1 / l); };
  const angleBetween = (a, b) => { const la = v3.len(a), lb = v3.len(b); return la < 1e-12 || lb < 1e-12 ? 0 : Math.acos(Math.max(-1, Math.min(1, v3.dot(a, b) / (la * lb)))); };

  /** n points around a section { s, poly? } in its plane: circles/rectangles from -135°, polygons resampled by length from the vertex nearest -135°. */
  function ring2D(sec, n) {
    const s = sec.s || sec;
    if (!sec.poly) {
      const out = [];
      for (let i = 0; i < n; i++) { const p = sectionPoint(s, -0.75 * Math.PI + (i / n) * 2 * Math.PI); out.push([p[0], p[1]]); }
      return out;
    }
    let pts = sec.poly.some(p => (p[2] || 0) > 0) ? polyline(fillet2D(sec.poly), 8) : sec.poly.map(p => [p[0], p[1]]);
    if (pts.length > 2 && Math.hypot(pts[0][0] - pts[pts.length - 1][0], pts[0][1] - pts[pts.length - 1][1]) < 1e-6) pts = pts.slice(0, -1);
    if (polygonArea(pts) < 0) pts = pts.slice().reverse(); // anticlockwise like the rectangles
    const cx = pts.reduce((a, p) => a + p[0], 0) / pts.length, cy = pts.reduce((a, p) => a + p[1], 0) / pts.length;
    let k0 = 0, best = -Infinity;
    pts.forEach((p, i) => { const d = (-(p[0] - cx) - (p[1] - cy)) / (Math.hypot(p[0] - cx, p[1] - cy) || 1); if (d > best) { best = d; k0 = i; } });
    pts = pts.slice(k0).concat(pts.slice(0, k0));
    const lens = [0];
    for (let i = 0; i < pts.length; i++) { const a = pts[i], b = pts[(i + 1) % pts.length]; lens.push(lens[i] + Math.hypot(b[0] - a[0], b[1] - a[1])); }
    const total = lens[lens.length - 1], out = [];
    let j = 0;
    for (let i = 0; i < n; i++) {
      const t = (i / n) * total;
      while (lens[j + 1] < t) j++;
      const a = pts[j], b = pts[(j + 1) % pts.length], f = (t - lens[j]) / ((lens[j + 1] - lens[j]) || 1);
      out.push([a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f]);
    }
    return out;
  }

  /** Closed mesh through rings of equal length ([x, y, z] points), capped at both ends by a fan from each end ring's centroid. */
  function ringsMesh(rings) {
    const n = rings[0].length, m = rings.length, pos = [], idx = [];
    for (const r of rings) for (const p of r) pos.push(p[0], p[1], p[2]);
    const centroid = r => [0, 1, 2].map(i => r.reduce((a, p) => a + p[i], 0) / r.length);
    pos.push(...centroid(rings[0]), ...centroid(rings[m - 1]));
    const cb = m * n, ct = m * n + 1;
    for (let k = 0; k < m - 1; k++)
      for (let i = 0; i < n; i++) {
        const j = (i + 1) % n, a = k * n + i, b = k * n + j, c = (k + 1) * n + j, d = (k + 1) * n + i;
        idx.push(a, b, c, a, c, d);
      }
    for (let i = 0; i < n; i++) { const j = (i + 1) % n; idx.push(cb, j, i, ct, (m - 1) * n + i, (m - 1) * n + j); }
    return { positions: pos, indices: idx };
  }

  /** Multi-section loft (Revit blend) as one mesh. */
  function sectionsMesh(sections, n = 64) {
    return ringsMesh(sections.map(sec => ring2D(sec, n).map(p => [p[0], p[1], sec.s[4]])));
  }

  /** Profile plane (u, v) for a path tangent; mirrors FamilyBuilder.ProfileFrame. */
  function profileFrame(t, preferredV) {
    t = v3.norm(t);
    if (preferredV && Math.abs(v3.dot(v3.norm(preferredV), t)) < 0.99) {
      const v = v3.norm(v3.sub(preferredV, v3.mul(t, v3.dot(preferredV, t))));
      return { u: v3.norm(v3.cross(v, t)), v };
    }
    const up = Math.abs(t[2]) < 0.95 ? [0, 0, 1] : [1, 0, 0];
    const u = v3.norm(v3.cross(up, t));
    return { u, v: v3.norm(v3.cross(t, u)) };
  }

  /** Swept blend: start section blending into the end section along a straight (2 pts) or arc (3 pts) path. */
  function sweptBlendMesh(o, steps = 24, n = 48) {
    const [p0, p1, p2] = o.path;
    let at, tan, normal = null;
    if (o.path.length === 3) {
      // circle through three points
      const a = v3.sub(p1, p0), b = v3.sub(p2, p0), nrm = v3.cross(a, b), nn = v3.dot(nrm, nrm);
      const c = v3.add(p0, v3.mul(v3.add(v3.mul(v3.cross(nrm, a), v3.dot(b, b)), v3.mul(v3.cross(b, nrm), v3.dot(a, a))), 1 / (2 * nn)));
      const e1 = v3.norm(v3.sub(p0, c)), R = v3.len(v3.sub(p0, c)), e2 = v3.norm(v3.cross(v3.norm(nrm), e1));
      const ang = q => { const d = v3.sub(q, c); return (Math.atan2(v3.dot(d, e2), v3.dot(d, e1)) + 2 * Math.PI) % (2 * Math.PI); };
      const end = ang(p2) || 2 * Math.PI;
      at = f => v3.add(c, v3.add(v3.mul(e1, R * Math.cos(f * end)), v3.mul(e2, R * Math.sin(f * end))));
      tan = f => v3.add(v3.mul(e1, -Math.sin(f * end)), v3.mul(e2, Math.cos(f * end)));
      normal = nrm;
    } else {
      const last = o.path[o.path.length - 1];
      at = f => v3.add(p0, v3.mul(v3.sub(last, p0), f));
      tan = () => v3.sub(last, p0);
    }
    const local = sec => ring2D(sec.poly ? sec : { s: [0, 0, sec.s[2], sec.s[3], 0, sec.s[5]] }, n);
    const ra = local(o.start), rb = local(o.end), rings = [];
    for (let k = 0; k <= steps; k++) {
      const f = k / steps, p = at(f), fr = profileFrame(tan(f), normal);
      rings.push(ra.map((q, i) => {
        const u = q[0] + (rb[i][0] - q[0]) * f, v = q[1] + (rb[i][1] - q[1]) * f;
        return v3.add(p, v3.add(v3.mul(fr.u, u), v3.mul(fr.v, v)));
      }));
    }
    return ringsMesh(rings);
  }

  function corner(prev, p, next, r) {
    if (!(r > 0)) return { in: p, out: p };
    const d1 = v3.norm(v3.sub(prev, p)), d2 = v3.norm(v3.sub(next, p));
    const th = angleBetween(d1, d2);
    if (th < 1e-3 || Math.PI - th < 1e-4) return { in: p, out: p };
    const t = r / Math.tan(th / 2);
    const a = v3.add(p, v3.mul(d1, t)), b = v3.add(p, v3.mul(d2, t));
    const c = v3.add(p, v3.mul(v3.norm(v3.add(d1, d2)), r / Math.sin(th / 2)));
    return { in: a, out: b, mid: v3.add(c, v3.mul(v3.norm(v3.sub(p, c)), r)), arc: true };
  }

  /** Closed [u, v, r?] polygon → [{ arc, a, b, m }] with points as [u, v, 0]. */
  function fillet2D(pts) {
    const n = pts.length, P = q => [q[0], q[1], 0];
    const cs = pts.map((q, i) => corner(P(pts[(i - 1 + n) % n]), P(q), P(pts[(i + 1) % n]), q[2] || 0));
    const segs = [];
    for (let i = 0; i < n; i++) {
      const j = (i + 1) % n;
      if (v3.len(v3.sub(cs[i].out, cs[j].in)) > 1e-6) segs.push({ arc: false, a: cs[i].out, b: cs[j].in });
      if (cs[j].arc) segs.push({ arc: true, a: cs[j].in, b: cs[j].out, m: cs[j].mid });
    }
    return segs;
  }

  /** Open [x, y, z] path → segments with bend arcs at interior corners. */
  function bend3D(path, bend) {
    const n = path.length;
    const cs = path.map((p, i) => (i === 0 || i === n - 1 ? { in: p, out: p } : corner(path[i - 1], p, path[i + 1], bend)));
    const segs = [];
    for (let i = 0; i < n - 1; i++) {
      if (v3.len(v3.sub(cs[i].out, cs[i + 1].in)) > 1e-6) segs.push({ arc: false, a: cs[i].out, b: cs[i + 1].in });
      if (cs[i + 1].arc) segs.push({ arc: true, a: cs[i + 1].in, b: cs[i + 1].out, m: cs[i + 1].mid });
    }
    return segs;
  }

  /** Points along an arc through a → m → b (any plane). */
  function sampleArc(a, m, b, steps) {
    const v1 = v3.sub(m, a), v2 = v3.sub(b, a), w = v3.cross(v1, v2), ww = v3.dot(w, w);
    if (ww < 1e-12) return [a, b];
    const c = v3.add(a, v3.mul(v3.add(v3.mul(v3.cross(w, v1), v3.dot(v2, v2)), v3.mul(v3.cross(v2, w), v3.dot(v1, v1))), 1 / (2 * ww)));
    const r = v3.len(v3.sub(a, c)), n = v3.norm(w), e1 = v3.norm(v3.sub(a, c)), e2 = v3.cross(n, e1);
    let end = Math.atan2(v3.dot(v3.sub(b, c), e2), v3.dot(v3.sub(b, c), e1));
    if (end <= 0) end += 2 * Math.PI;
    const out = [];
    for (let i = 0; i <= steps; i++) {
      const t = (i / steps) * end;
      out.push(v3.add(c, v3.add(v3.mul(e1, r * Math.cos(t)), v3.mul(e2, r * Math.sin(t)))));
    }
    return out;
  }

  /** Segments → dense polyline (no duplicate joints). */
  function polyline(segs, arcSteps = 12) {
    const out = [];
    for (const s of segs) {
      const pts = s.arc ? sampleArc(s.a, s.m, s.b, arcSteps) : [s.a, s.b];
      for (const p of pts) if (!out.length || v3.len(v3.sub(out[out.length - 1], p)) > 1e-6) out.push(p);
    }
    return out;
  }

  /** mm → display string. */
  function formatLength(mm, units) {
    if (mm === null || mm === undefined || isNaN(mm)) return '';
    if (units !== 'imperial') return `${Math.round(mm * 10) / 10} mm`;
    const totalIn = mm / 25.4;
    const sign = totalIn < 0 ? '-' : '';
    let inches = Math.abs(totalIn);
    let feet = Math.floor(inches / 12);
    inches -= feet * 12;
    let sixteenths = Math.round(inches * 16);
    if (sixteenths === 192) { feet += 1; sixteenths = 0; }
    let whole = Math.floor(sixteenths / 16), frac = sixteenths % 16;
    let fracText = '';
    if (frac) { let n = frac, d = 16; while (n % 2 === 0) { n /= 2; d /= 2; } fracText = ` ${n}/${d}`; }
    return `${sign}${feet}' ${whole}${fracText}"`;
  }

  function formatValue(param, value, units) {
    if (value === null || value === undefined) return '';
    switch (param.kind) {
      case 'length': return formatLength(Number(value), units);
      case 'angle': return `${Math.round(Number(value) * 100) / 100}°`;
      case 'yesno': return (value === true || Number(value) === 1) ? 'Yes' : 'No';
      default: return String(value);
    }
  }

  /** Which solids use each material (by id), for the materials table. */
  function materialUsage(spec) {
    const use = {};
    for (const m of spec.materials || []) use[m.name] = [];
    for (const s of spec.solids || []) if (s.material && use[s.material]) use[s.material].push(s.group || s.id);
    for (const k of Object.keys(use)) use[k] = [...new Set(use[k])];
    return use;
  }

  /** Two endpoints of a reference plane drawn as a line in an orthographic view; null if the plane is not seen edge-on. */
  function planeSegment(plane, view, box) {
    const pad = Math.max(box.size[0], box.size[1], box.size[2]) * 0.25 + 150;
    const o = plane.offset;
    if (view === 'plan') {
      if (plane.axis === 'x') return [[o, box.min[1] - pad, box.max[2] + 1], [o, box.max[1] + pad, box.max[2] + 1]];
      if (plane.axis === 'y') return [[box.min[0] - pad, o, box.max[2] + 1], [box.max[0] + pad, o, box.max[2] + 1]];
      return null;
    }
    if (view === 'front') {
      if (plane.axis === 'x') return [[o, box.min[1] - 1, box.min[2] - pad], [o, box.min[1] - 1, box.max[2] + pad]];
      if (plane.axis === 'z') return [[box.min[0] - pad, box.min[1] - 1, o], [box.max[0] + pad, box.min[1] - 1, o]];
      return null;
    }
    if (view === 'side') {
      if (plane.axis === 'y') return [[box.max[0] + 1, o, box.min[2] - pad], [box.max[0] + 1, o, box.max[2] + pad]];
      if (plane.axis === 'z') return [[box.max[0] + 1, box.min[1] - pad, o], [box.max[0] + 1, box.max[1] + pad, o]];
      return null;
    }
    return null;
  }

  // ---------------------------------------------------------------- spec evaluation (mirror of C# Expr/SpecResolver/PreviewScene)

  /** Parse the same numeric and conditional syntax used by the core evaluator. */
  function parseFormula(text) {
    const s = String(text ?? '');
    let i = 0;
    const ws = () => { while (i < s.length && /\s/.test(s[i])) i++; };
    const fail = m => { throw new Error(`${m} in "${s}"`); };
    const take = token => { ws(); if (!s.startsWith(token, i)) return false; i += token.length; return true; };
    const node = (op, ...args) => ({ op, args });
    function expr() {
      const a = sum();
      for (const [token, op] of [['<=', '<='], ['>=', '>='], ['<>', '!='], ['!=', '!='], ['==', '='], ['≤', '<='], ['≥', '>='], ['≠', '!='], ['<', '<'], ['>', '>'], ['=', '=']])
        if (take(token)) return node(op, a, sum());
      return a;
    }
    function sum() {
      let v = term();
      for (;;) { if (take('+')) v = node('+', v, term()); else if (take('-') || take('−')) v = node('-', v, term()); else return v; }
    }
    function term() {
      let v = unary();
      for (;;) {
        if (take('*') || take('×')) v = node('*', v, unary());
        else if (take('/') || take('÷')) v = node('/', v, unary());
        else return v;
      }
    }
    function unary() {
      if (take('-') || take('−')) return node('neg', unary());
      if (take('+')) return unary();
      const a = primary();
      return take('^') ? node('^', a, unary()) : a;
    }
    function primary() {
      ws();
      if (i >= s.length) fail('Expression ended early');
      const c = s[i];
      if (c === '(') { i++; const v = expr(); ws(); if (s[i] !== ')') fail("Missing ')'"); i++; return v; }
      if (/[0-9.]/.test(c)) {
        const m = /^(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?/.exec(s.slice(i));
        if (!m) fail(`Bad number`);
        i += m[0].length; ws();
        let value = Number(m[0]);
        const unit = /^(mm|cm|dm|m|in|ft|deg|rad|°|'|"|%)(?:(?:\^?([23]))|([²³]))?(?![\p{L}\p{N}_])/iu.exec(s.slice(i));
        if (unit) {
          i += unit[0].length;
          const symbol = unit[1].toLowerCase(), power = Number(unit[2] || (unit[3] === '²' ? 2 : unit[3] === '³' ? 3 : 1));
          if (['deg', 'rad', '°'].includes(symbol)) {
            if (power !== 1) fail('An angle unit cannot have an area or volume exponent');
            if (symbol === 'rad') value *= 180 / Math.PI;
          } else if (symbol === '%') value *= 0.01;
          else value *= ({ mm: 1, cm: 10, dm: 100, m: 1000, in: 25.4, ft: 304.8, "'": 304.8, '"': 25.4 })[symbol] ** power;
        }
        return { op: 'number', value, args: [] };
      }
      if (/[\p{L}_\[]/u.test(c)) {
        let name;
        if (c === '[') { const close = s.indexOf(']', i); if (close < 0) fail("Missing ']'"); name = s.slice(i + 1, close).trim(); i = close + 1; return { op: 'name', name, args: [] }; }
        else { const st = i; while (i < s.length && /[\p{L}\p{N}_ .]/u.test(s[i])) i++; name = s.slice(st, i).trim(); }
        ws();
        if (s[i] === '(') {
          i++; const args = [];
          ws();
          if (s[i] === ')') i++;
          else for (;;) { args.push(expr()); ws(); if (s[i] === ',') { i++; continue; } if (s[i] === ')') { i++; break; } fail("Missing ')'"); }
          const lower = name.toLowerCase();
          const f = ({ ceil: 'roundup', ceiling: 'roundup', floor: 'rounddown', log10: 'log' })[lower] || lower;
          const count = args.length;
          const arity = { if: 3, clamp: 3, pow: 2, pi: 0, not: 1, abs: 1, sqrt: 1, sin: 1, cos: 1, tan: 1, asin: 1, acos: 1, atan: 1, log: 1, ln: 1, exp: 1, rounddown: 1, roundup: 1 };
          const valid = ['min', 'max', 'and', 'or'].includes(f) ? count >= 2 : f === 'round' ? count === 1 || count === 2 : arity[f] === count;
          if (!valid) fail(`Unknown function or incorrect arguments '${name}'`);
          return node(f === 'pow' ? '^' : f, ...args);
        }
        if (['pi', 'π'].includes(name.toLowerCase())) return node('pi');
        if (['true', 'false'].includes(name.toLowerCase())) return { op: 'number', value: name.toLowerCase() === 'true' ? 1 : 0, args: [] };
        return { op: 'name', name, args: [] };
      }
      fail(`Unexpected '${c}'`);
    }
    take('=');
    const v = expr(); ws();
    if (i < s.length) fail(`Unexpected '${s.slice(i)}'`);
    return v;
  }

  function formulaIdentifiers(n) { return n.op === 'name' ? [n.name] : n.args.flatMap(formulaIdentifiers); }
  function evalFormula(n, lookup) {
    const a = () => evalFormula(n.args[0], lookup), b = () => evalFormula(n.args[1], lookup);
    const all = () => n.args.map(arg => evalFormula(arg, lookup));
    let value;
    switch (n.op) {
      case 'number': value = n.value; break;
      case 'pi': value = Math.PI; break;
      case 'name': value = lookup(n.name); if (value == null) throw new Error(`Unknown parameter '${n.name}'`); break;
      case 'neg': value = -a(); break;
      case '+': value = a() + b(); break;
      case '-': value = a() - b(); break;
      case '*': value = a() * b(); break;
      case '/': { const d = b(); if (Math.abs(d) < 1e-12) throw new Error('Division by zero'); value = a() / d; break; }
      case '^': value = a() ** b(); break;
      case '<': value = +(a() < b()); break;
      case '>': value = +(a() > b()); break;
      case '=': value = +(a() === b()); break;
      case '<=': value = +(a() <= b()); break;
      case '>=': value = +(a() >= b()); break;
      case '!=': value = +(a() !== b()); break;
      case 'if': value = a() ? b() : evalFormula(n.args[2], lookup); break;
      case 'and': value = +n.args.every(arg => evalFormula(arg, lookup) !== 0); break;
      case 'or': value = +n.args.some(arg => evalFormula(arg, lookup) !== 0); break;
      case 'not': value = +!a(); break;
      case 'min': value = Math.min(...all()); break;
      case 'max': value = Math.max(...all()); break;
      case 'clamp': value = Math.max(b(), Math.min(a(), evalFormula(n.args[2], lookup))); break;
      case 'abs': case 'sqrt': case 'exp': value = Math[n.op](a()); break;
      case 'log': value = Math.log10(a()); break;
      case 'ln': value = Math.log(a()); break;
      case 'sin': case 'cos': case 'tan': value = Math[n.op](a() * Math.PI / 180); break;
      case 'asin': case 'acos': case 'atan': value = Math[n.op](a()) * 180 / Math.PI; break;
      case 'round': { const x = a(), factor = n.args.length === 2 ? 10 ** b() : 1; value = Math.sign(x * factor) * Math.round(Math.abs(x * factor)) / factor; break; }
      case 'rounddown': value = Math.floor(a() + 1e-9); break;
      case 'roundup': value = Math.ceil(a() - 1e-9); break;
      default: throw new Error(`Unknown operation '${n.op}'`);
    }
    if (!Number.isFinite(value)) throw new Error('Formula result is not a finite number');
    return value;
  }
  function evalExpr(text, lookup) { return evalFormula(parseFormula(text), lookup); }

  const BUILTIN_PLANES = { 'Center (Left/Right)': 'x', 'Center (Front/Back)': 'y', 'Placement Side': 'y', 'Ref. Level': 'z' };
  const NUMERIC = ['length', 'angle', 'number', 'integer'];
  const AXIS = a => (a === 'x' ? 0 : a === 'y' ? 1 : 2);
  const OTHER = ax => (ax === 0 ? [1, 2] : ax === 1 ? [0, 2] : [0, 1]);
  const PLANE_AXES = p => (p === 'xz' ? [0, 2] : p === 'yz' ? [1, 2] : [0, 1]);
  const NORMAL = p => (p === 'xz' ? 1 : p === 'yz' ? 0 : 2);
  const num = t => (typeof t === 'number' ? t : typeof t === 'boolean' ? (t ? 1 : 0) : (typeof t === 'string' && t.trim() !== '' && !isNaN(+t) ? +t : undefined));

  const KIND_ALIASES = { box: 'box', cylinder: 'cylinder', polygon: 'polygon', hex: 'polygon', prism: 'polygon', extrude: 'extrude', revolve: 'revolve',
    loft: 'loft', blend: 'loft', sweep: 'sweep', sweptblend: 'sweptBlend', swept_blend: 'sweptBlend' };

  /** Drawing dimensions vs the resolved scene (mirrors C# SizeCheck): [{ label, measure, drawing, family, ok, note }]. */
  function sizeCheck(dims, objects) {
    const real = (objects || []).filter(o => !o.void);
    const byId = new Map();
    const add = (k, o) => { if (!byId.has(k)) byId.set(k, []); byId.get(k).push(o); };
    for (const o of objects || []) {
      add(String(o.id).replace(/#\d+/g, '').toLowerCase(), o);
      if (o.nest) add(String(o.nest.id).toLowerCase(), o);
    }
    const extent = (list, i) => Math.max(...list.map(o => o.max[i])) - Math.min(...list.map(o => o.min[i]));
    const diameter = o => {
      if ((o.kind === 'cylinder' || o.kind === 'sweep' || o.kind === 'polygon') && o.radius > 0) return 2 * o.radius;
      if (o.kind === 'revolve' && o.profile?.length) return 2 * Math.max(...o.profile.map(p => p[0]));
      return [0, 1, 2].map(i => o.max[i] - o.min[i]).sort((a, b) => b - a)[1];
    };
    return (dims || []).map(d => {
      const row = { label: d.label || d.measure, measure: d.measure, drawing: d.value, family: null, ok: false, note: null };
      const key = String(d.measure || '').trim().toLowerCase();
      const overall = { width: 0, x: 0, depth: 1, y: 1, height: 2, z: 2 }[key];
      if (overall !== undefined) { if (real.length) row.family = extent(real, overall); else row.note = 'No solids'; }
      else {
        const dot = key.lastIndexOf('.');
        const parts = dot > 0 ? byId.get(key.slice(0, dot)) : null;
        const what = dot > 0 ? key.slice(dot + 1) : '';
        if (dot <= 0) row.note = `Can't read '${d.measure}'`;
        else if (!parts) row.note = `No part called '${d.measure.slice(0, dot)}'`;
        else if (what === 'x' || what === 'width') row.family = extent(parts, 0);
        else if (what === 'y' || what === 'depth') row.family = extent(parts, 1);
        else if (what === 'z' || what === 'height') row.family = extent(parts, 2);
        else if (what === 'diameter' || what === 'd') row.family = diameter(parts[0]);
        else if (what === 'count') row.family = parts.length;
        else if (what === 'top') row.family = Math.max(...parts.map(o => o.max[2]));
        else if (what === 'bottom') row.family = Math.min(...parts.map(o => o.min[2]));
        else row.note = `Can't read '.${what}'`;
      }
      if (row.family !== null) {
        row.family = Math.round(row.family * 10) / 10;
        const diff = row.family - d.value;
        row.ok = Math.abs(diff) <= Math.max(2, Math.abs(d.value) * 0.01);
        if (!row.ok) row.note = `${Math.round(Math.abs(diff) * 10) / 10} mm ${diff > 0 ? 'over' : 'under'}`;
      }
      return row;
    });
  }

  /** Bent sheet: open centreline → closed outline of constant thickness, bends inner R − t/2, outer R + t/2 (mirrors C# Curves.Thicken). */
  function thicken(centre, t, bend) {
    const n = centre.length, h = t / 2;
    if (n < 2) throw new Error('a sheet centreline needs at least 2 points');
    if (!(t > 0)) throw new Error("'thickness' must be positive");
    const dirs = [];
    for (let i = 0; i < n - 1; i++) {
      const dx = centre[i + 1][0] - centre[i][0], dy = centre[i + 1][1] - centre[i][1], len = Math.hypot(dx, dy);
      if (len < 1e-6) throw new Error(`sheet centreline points ${i + 1} and ${i + 2} are the same`);
      dirs.push([dx / len, dy / len]);
    }
    const left = [], right = [];
    for (let i = 0; i < n; i++) {
      const p = centre[i];
      if (i === 0 || i === n - 1) {
        const d = dirs[i === 0 ? 0 : n - 2];
        left.push([p[0] - d[1] * h, p[1] + d[0] * h, 0]); right.push([p[0] + d[1] * h, p[1] - d[0] * h, 0]);
        continue;
      }
      const a = dirs[i - 1], b = dirs[i], cross = a[0] * b[1] - a[1] * b[0], dot = a[0] * b[0] + a[1] * b[1];
      if (1 + dot < 1e-6) throw new Error(`the sheet folds back on itself at point ${i + 1}`);
      const nx = -(a[1] + b[1]), ny = a[0] + b[0], k = h / (1 + dot);
      const l = [p[0] + nx * k, p[1] + ny * k, 0], r = [p[0] - nx * k, p[1] - ny * k, 0];
      const R = p[2] > 0 ? p[2] : bend;
      if (Math.abs(cross) > 1e-9 && R > 0) {
        if (R < h) throw new Error(`bend radius ${R} at point ${i + 1} is less than half the thickness`);
        l[2] = cross > 0 ? R - h : R + h; r[2] = cross > 0 ? R + h : R - h;
      }
      left.push(l); right.push(r);
    }
    return left.concat(right.reverse());
  }

  /** Move a resolved solid in place (mirrors ResolvedSolid.Translate). */
  function translate(r, d) {
    for (let i = 0; i < 3; i++) { r.min[i] += d[i]; r.max[i] += d[i]; }
    if (r.rotate) r.rotate = { ...r.rotate, about: r.rotate.about.map((v, i) => v + d[i]) };
    switch (r.kind) {
      case 'cylinder': case 'polygon': case 'revolve': {
        const ax = AXIS(r.axis || 'z'), o = OTHER(ax);
        r.center = [r.center[0] + d[o[0]], r.center[1] + d[o[1]]];
        if (r.kind === 'revolve') r.profile = r.profile.map(p => [p[0], p[1] + d[ax]]);
        else r.range = [r.range[0] + d[ax], r.range[1] + d[ax]];
        break;
      }
      case 'extrude': {
        const uv = PLANE_AXES(r.plane), n = NORMAL(r.plane);
        const mv = p => [p[0] + d[uv[0]], p[1] + d[uv[1]], p[2]];
        r.profile = r.profile.map(mv);
        if (r.holes) r.holes = r.holes.map(h => h.map(mv));
        r.range = [r.range[0] + d[n], r.range[1] + d[n]];
        break;
      }
      case 'loft':
        for (const sec of r.sections) {
          sec.s = [sec.s[0] + d[0], sec.s[1] + d[1], sec.s[2], sec.s[3], sec.s[4] + d[2], sec.s[5]];
          if (sec.poly) sec.poly = sec.poly.map(p => [p[0] + d[0], p[1] + d[1], p[2]]);
        }
        r.bottom = r.sections[0].s; r.top = r.sections[r.sections.length - 1].s;
        break;
      case 'sweep': case 'sweptBlend':
        r.path = r.path.map(p => [p[0] + d[0], p[1] + d[1], p[2] + d[2]]);
        break;
    }
    return r;
  }

  function rotatePlane2D(ax, u, v, cu, cv, deg) {
    const rad = (ax === 1 ? -deg : deg) * Math.PI / 180;
    const c = Math.cos(rad), s = Math.sin(rad), du = u - cu, dv = v - cv;
    return [cu + du * c - dv * s, cv + du * s + dv * c];
  }

  function rotatePoint3D(pt, ax, center, deg) {
    const o = OTHER(ax);
    const [u, v] = rotatePlane2D(ax, pt[o[0]], pt[o[1]], center[o[0]], center[o[1]], deg);
    const res = [pt[0], pt[1], pt[2]];
    res[o[0]] = Math.round(u * 1e6) / 1e6;
    res[o[1]] = Math.round(v * 1e6) / 1e6;
    return res;
  }

  /** Rotate a resolved solid around an axis and 3D centre point (mirrors ResolvedSolid.RotateAround). */
  function rotateAround(r, ax, axisName, center, deg) {
    if (Math.abs(deg) < 1e-9) return r;
    if ((r.kind === 'cylinder' || r.kind === 'polygon') && AXIS(r.axis || 'z') === ax) {
      const o = OTHER(ax);
      const [nu, nv] = rotatePlane2D(ax, r.center[0], r.center[1], center[o[0]], center[o[1]], deg);
      r.center = [Math.round(nu * 1e6) / 1e6, Math.round(nv * 1e6) / 1e6];
      if (r.kind === 'polygon' && r.vertices) {
        r.vertices = r.vertices.map(p => {
          const [pu, pv] = rotatePlane2D(ax, p[0], p[1], 0, 0, deg);
          return [Math.round(pu * 1e6) / 1e6, Math.round(pv * 1e6) / 1e6, p[2] || 0];
        });
      }
      r.min[o[0]] = r.center[0] - r.radius; r.max[o[0]] = r.center[0] + r.radius;
      r.min[o[1]] = r.center[1] - r.radius; r.max[o[1]] = r.center[1] + r.radius;
      return r;
    }
    const bmin = [Infinity, Infinity, Infinity], bmax = [-Infinity, -Infinity, -Infinity];
    if (r.kind === 'box' && !r.boxMin) { r.boxMin = [...r.min]; r.boxMax = [...r.max]; }
    for (let ix = 0; ix < 2; ix++)
      for (let iy = 0; iy < 2; iy++)
        for (let iz = 0; iz < 2; iz++) {
          const p = rotatePoint3D([ix ? r.max[0] : r.min[0], iy ? r.max[1] : r.min[1], iz ? r.max[2] : r.min[2]], ax, center, deg);
          for (let i = 0; i < 3; i++) { bmin[i] = Math.min(bmin[i], p[i]); bmax[i] = Math.max(bmax[i], p[i]); }
        }
    r.min = bmin; r.max = bmax;
    if (r.rotate && r.rotate.axis === axisName && r.rotate.about &&
        Math.abs(r.rotate.about[0] - center[0]) < 1e-6 && Math.abs(r.rotate.about[1] - center[1]) < 1e-6 && Math.abs(r.rotate.about[2] - center[2]) < 1e-6) {
      r.rotate = { ...r.rotate, deg: r.rotate.deg + deg };
    } else if (!r.rotate) {
      r.rotate = { axis: axisName, about: [...center], deg };
    }
    return r;
  }

  function circularParams(rep, ev, bound, count, owner) {
    const axisName = String(rep.axis || '').trim().toLowerCase();
    if (!['x', 'y', 'z'].includes(axisName)) throw new Error(`${owner}: circular 'repeat.axis' must be x, y or z`);
    const ax = AXIS(axisName);
    let center = [0, 0, 0];
    if (rep.center && rep.center.length > 0) {
      if (rep.center.length !== 3) throw new Error(`${owner}: circular 'repeat.center' needs 3 coordinates [x, y, z]`);
      center = [0, 1, 2].map(i => bound(rep.center[i]));
    }
    const totalDeg = rep.angle === undefined || rep.angle === null ? 360 : ev(rep.angle, false);
    if (Math.abs(totalDeg) < 1e-6 || Math.abs(totalDeg) > 360 + 1e-6)
      throw new Error(`${owner}: circular 'repeat.angle' must be between -360 and 360 degrees (non-zero)`);
    const fullCircle = Math.abs(Math.abs(totalDeg) - 360) < 1e-6;
    const stepDeg = fullCircle ? totalDeg / count : (count > 1 ? totalDeg / (count - 1) : 0);
    return { ax, axisName, center, stepDeg };
  }

  /** Evaluate a spec for one type, with optional live overrides { paramName: mm }. */
  function resolver(spec, typeName, overrides) {
    const lc = n => String(n).trim().toLowerCase();
    const values = new Map();
    const parameters = spec.parameters || [];
    const formulaKind = p => NUMERIC.includes(p.kind) || p.kind === 'yesno';
    const formulas = new Map(parameters.filter(p => formulaKind(p) && p.formula?.trim()).map(p => [lc(p.name), p]));
    const booleanValue = v => +!['no', 'false', 'off', '0'].includes(String(v).trim().toLowerCase());
    for (const p of parameters) if (formulaKind(p) && !formulas.has(lc(p.name))) {
      if (num(p.value) !== undefined) values.set(lc(p.name), num(p.value));
      else if (p.kind === 'yesno') values.set(lc(p.name), booleanValue(p.value));
    }
    const type = (spec.types || []).find(t => t.name === typeName) || (spec.types || [])[0];
    for (const source of [type?.values, overrides]) for (const [k, v] of Object.entries(source || {})) if (!formulas.has(lc(k))) {
      if (num(v) !== undefined) values.set(lc(k), num(v));
      else if (parameters.some(p => lc(p.name) === lc(k) && p.kind === 'yesno')) values.set(lc(k), booleanValue(v));
    }
    // Lookup tables (mirrors C# Lookups.Apply): the size (e.g. Nominal Diameter) picks a row that drives the column parameters.
    for (const l of spec.lookups || []) {
      const rows = l.rows || {}, keys = Object.keys(rows);
      if (!keys.length) continue;
      const sizeOf = k => { const m = /-?\d+(\.\d+)?/.exec(k); return m ? Number(m[0]) : NaN; };
      const size = values.get(lc(l.key));
      const hit = size === undefined ? undefined : keys.find(k => Math.abs(sizeOf(k) - size) < 0.01);
      const row = rows[hit ?? keys[0]] || [];
      (l.columns || []).forEach((c, i) => { if (typeof row[i] === 'number') values.set(lc(c), row[i]); });
    }
    const lookup = n => values.get(lc(n));
    for (const key of formulas.keys()) values.delete(key);
    const active = [], issues = new Map();
    function calculate(name) {
      const key = lc(name), f = formulas.get(key);
      if (!f || values.has(key)) return lookup(name);
      if (issues.has(key)) throw issues.get(key);
      const cycle = active.indexOf(key);
      if (cycle >= 0) throw Object.assign(new Error('Circular formula dependency: ' + [...active.slice(cycle), key].join(' -> ')), { root: f.name });
      active.push(key);
      try {
        const syntax = parseFormula(f.formula);
        for (const dep of new Set(formulaIdentifiers(syntax))) if (calculate(dep) == null) throw new Error(`Unknown or nonnumeric parameter '${dep}'`);
        let v = evalFormula(syntax, calculate);
        if (f.kind === 'yesno') v = +(v !== 0);
        values.set(key, v);
        return v;
      } catch (e) {
        if (!e.root) e.root = f.name;
        issues.set(key, e);
        throw e;
      } finally { active.pop(); }
    }
    for (const f of formulas.values()) try { calculate(f.name); } catch (e) { /* recorded in issues */ }
    const formulaErrors = [...new Set(issues.values())].map(e => `Formula of '${e.root}' could not be evaluated: ${e.message}`);
    const planes = new Map((spec.planes || []).map(p => [lc(p.name), p]));
    const cache = new Map();
    const isPlane = n => typeof n === 'string' && (n.trim() in BUILTIN_PLANES || planes.has(lc(n)));
    function planeOffset(n) {
      if (n.trim() in BUILTIN_PLANES) return 0;
      const k = lc(n);
      if (cache.has(k)) return cache.get(k);
      const p = planes.get(k);
      if (!p) throw new Error(`Unknown plane '${n}'`);
      const v = ev(p.offset, false); // offsets use parameters only, so planes cannot recurse
      cache.set(k, v);
      return v;
    }
    function ev(t, allowPlanes = true) {
      if (t === null || t === undefined) throw new Error('Missing value');
      if (typeof t === 'number') return t;
      if (typeof t === 'string') {
        if (allowPlanes && isPlane(t)) return planeOffset(t);
        if (t.trim() !== '' && !isNaN(+t)) return +t;
        return evalExpr(t, lookup);
      }
      throw new Error('Expected a number or expression');
    }
    const bound = t => (isPlane(t) ? planeOffset(t) : ev(t, false));
    const req = (list, i, name) => { if (!list || list.length <= i || list[i] === null || list[i] === undefined) throw new Error(`'${name}' needs ${i + 1} values`); return list[i]; };

    const opt = t => (t === undefined || t === null ? 0 : ev(t));
    const uvr = (pts, name) => (pts || []).map(p => [ev(req(p, 0, name)), ev(req(p, 1, name)), p.length > 2 && p[2] !== null && p[2] !== undefined ? ev(p[2]) : 0]);
    const xyz = (pts, name) => (pts || []).map(p => [ev(req(p, 0, name)), ev(req(p, 1, name)), ev(req(p, 2, name))]);
    const fromPath = (r, half) => {
      r.min = [0, 1, 2].map(i => Math.min(...r.path.map(p => p[i])) - half);
      r.max = [0, 1, 2].map(i => Math.max(...r.path.map(p => p[i])) + half);
    };
    /** { s: [cx, cy, w, d, z, r], poly? } — same as the C# ResolvedSection. */
    function section(x, label, needZ) {
      if (!x) throw new Error(`Missing section '${label}'`);
      const cx = x.center?.length > 0 ? ev(x.center[0]) : 0, cy = x.center?.length > 1 ? ev(x.center[1]) : 0;
      const z = needZ ? bound(x.z) : 0;
      if (x.profile && x.profile.length >= 3) {
        const poly = uvr(x.profile, label + '.profile');
        const xs = poly.map(p => p[0]), ys = poly.map(p => p[1]);
        const [x0, x1, y0, y1] = [Math.min(...xs), Math.max(...xs), Math.min(...ys), Math.max(...ys)];
        return { s: [(x0 + x1) / 2, (y0 + y1) / 2, x1 - x0, y1 - y0, z, 0], poly };
      }
      if (x.radius !== undefined && x.radius !== null) { const rad = ev(x.radius); return { s: [cx, cy, 2 * rad, 2 * rad, z, rad] }; }
      return { s: [cx, cy, ev(req(x.size, 0, label + '.size')), ev(req(x.size, 1, label + '.size')), z, 0] };
    }
    const secMin = (sec, i) => (sec.poly ? Math.min(...sec.poly.map(p => p[i])) : sec.s[i] - sec.s[2 + i] / 2);
    const secMax = (sec, i) => (sec.poly ? Math.max(...sec.poly.map(p => p[i])) : sec.s[i] + sec.s[2 + i] / 2);

    function solid(s) {
      const kind = KIND_ALIASES[String(s.kind || 'box').toLowerCase()] || s.kind;
      s = { ...s, kind };
      const r = { id: s.id, sourceId: s.id, kind, void: !!s.void, material: s.material };
      switch (kind) {
        case 'box':
          r.min = ['x', 'y', 'z'].map(a => bound(req(s[a], 0, a)));
          r.max = ['x', 'y', 'z'].map(a => bound(req(s[a], 1, a)));
          if (opt(s.fillet) > 0) r.fillet = ev(s.fillet);
          break;
        case 'cylinder':
        case 'polygon': {
          r.axis = s.axis || 'z';
          const c0 = ev(req(s.center, 0, 'center')), c1 = ev(req(s.center, 1, 'center'));
          const a0 = bound(req(s.range, 0, 'range')), a1 = bound(req(s.range, 1, 'range'));
          r.center = [c0, c1]; r.range = [a0, a1];
          if (opt(s.innerRadius) > 0) r.innerRadius = ev(s.innerRadius);
          let reach;
          if (s.kind === 'cylinder') { r.radius = ev(s.radius); reach = r.radius; }
          else {
            r.sides = s.sides === undefined || s.sides === null ? 6 : Math.round(ev(s.sides));
            if (r.sides < 3 || r.sides > 64) throw new Error("'sides' must be 3-64");
            const corner = s.acrossFlats !== undefined && s.acrossFlats !== null ? ev(s.acrossFlats) / 2 / Math.cos(Math.PI / r.sides) : ev(s.radius);
            r.radius = corner;
            const rot = opt(s.rotation);
            r.vertices = [];
            for (let i = 0; i < r.sides; i++) {
              const a = rot * Math.PI / 180 + Math.PI / r.sides + i * 2 * Math.PI / r.sides;
              r.vertices.push([corner * Math.cos(a), corner * Math.sin(a), 0]);
            }
            reach = corner;
          }
          const ax = AXIS(r.axis), o = OTHER(ax);
          r.min = [0, 0, 0]; r.max = [0, 0, 0];
          r.min[ax] = Math.min(a0, a1); r.max[ax] = Math.max(a0, a1);
          r.min[o[0]] = c0 - reach; r.max[o[0]] = c0 + reach;
          r.min[o[1]] = c1 - reach; r.max[o[1]] = c1 + reach;
          break;
        }
        case 'extrude': {
          r.plane = s.plane || 'xy';
          r.profile = uvr(s.profile, 'profile');
          if (s.thickness !== undefined && s.thickness !== null) {
            const t = ev(s.thickness);
            r.profile = thicken(r.profile, t, s.bend === undefined || s.bend === null ? 1.5 * t : ev(s.bend));
          }
          const holes = (s.holes || []).map(h => uvr(h, 'hole'));
          if (holes.length) r.holes = holes;
          r.range = [bound(req(s.range, 0, 'range')), bound(req(s.range, 1, 'range'))];
          const uv = PLANE_AXES(r.plane), n = NORMAL(r.plane);
          r.min = [0, 0, 0]; r.max = [0, 0, 0];
          r.min[uv[0]] = Math.min(...r.profile.map(p => p[0])); r.max[uv[0]] = Math.max(...r.profile.map(p => p[0]));
          r.min[uv[1]] = Math.min(...r.profile.map(p => p[1])); r.max[uv[1]] = Math.max(...r.profile.map(p => p[1]));
          r.min[n] = Math.min(...r.range); r.max[n] = Math.max(...r.range);
          break;
        }
        case 'revolve': {
          r.axis = s.axis || 'z';
          const c0 = s.center?.length > 0 ? ev(s.center[0]) : 0, c1 = s.center?.length > 1 ? ev(s.center[1]) : 0;
          r.center = [c0, c1];
          if ((!s.profile || s.profile.length < 3) && s.radius !== undefined && s.bend !== undefined) {
            // A tube (mirrors C#): a round section 'radius' whose centre sits 'bend' from the axis, turned by angle (elbow bodies).
            const tr = ev(s.radius), tb = ev(s.bend), th = s.range?.length ? ev(s.range[0]) : 0;
            r.profile = Array.from({ length: 24 }, (_, i) => [tb + tr * Math.cos(2 * Math.PI * i / 24), th + tr * Math.sin(2 * Math.PI * i / 24)]);
          } else r.profile = (s.profile || []).map(p => [ev(req(p, 0, 'profile')), ev(req(p, 1, 'profile'))]);
          r.angle = [s.angle?.length > 0 ? ev(s.angle[0]) : 0, s.angle?.length > 1 ? ev(s.angle[1]) : 360];
          const R = Math.max(...r.profile.map(p => p[0]));
          const ax = AXIS(r.axis), o = OTHER(ax);
          r.min = [0, 0, 0]; r.max = [0, 0, 0];
          r.min[ax] = Math.min(...r.profile.map(p => p[1])); r.max[ax] = Math.max(...r.profile.map(p => p[1]));
          r.min[o[0]] = c0 - R; r.max[o[0]] = c0 + R;
          r.min[o[1]] = c1 - R; r.max[o[1]] = c1 + R;
          break;
        }
        case 'loft': {
          const list = s.sections && s.sections.length ? s.sections : [s.bottom, s.top];
          if (list.length < 2) throw new Error('A loft needs at least 2 sections');
          r.sections = list.map((x, i) => section(x, i === 0 ? 'bottom' : i === list.length - 1 ? 'top' : `section ${i + 1}`, true));
          r.bottom = r.sections[0].s; r.top = r.sections[r.sections.length - 1].s;
          r.min = [secMinAll(r.sections, 0), secMinAll(r.sections, 1), Math.min(...r.sections.map(x => x.s[4]))];
          r.max = [secMaxAll(r.sections, 0), secMaxAll(r.sections, 1), Math.max(...r.sections.map(x => x.s[4]))];
          break;
        }
        case 'sweep': {
          r.path = xyz(s.path, 'path');
          if (r.path.length < 2) throw new Error("'path' needs at least 2 points");
          let half;
          if (s.profile && s.profile.length >= 3) { r.profile = uvr(s.profile, 'profile'); half = Math.max(...r.profile.map(p => Math.max(Math.abs(p[0]), Math.abs(p[1])))); }
          else if (s.size && s.size.length >= 2) { r.size = [ev(s.size[0]), ev(s.size[1])]; half = Math.max(...r.size) / 2; }
          else { r.radius = ev(s.radius); if (opt(s.innerRadius) > 0) r.innerRadius = ev(s.innerRadius); half = r.radius; }
          r.bend = s.bend === undefined || s.bend === null ? half * 2 : ev(s.bend);
          fromPath(r, half);
          break;
        }
        case 'sweptBlend': {
          r.path = xyz(s.path, 'path');
          if (r.path.length < 2 || r.path.length > 3) throw new Error('a swept blend path needs 2 points (straight) or 3 points (arc)');
          r.start = section(s.start, 'start', false); r.end = section(s.end, 'end', false);
          fromPath(r, Math.max(...[r.start, r.end].map(x => Math.max(x.s[2], x.s[3]) / 2)));
          break;
        }
        default: throw new Error(`Unknown solid kind '${s.kind}'`);
      }
      return r;
    }
    const secMinAll = (secs, i) => Math.min(...secs.map(x => secMin(x, i)));
    const secMaxAll = (secs, i) => Math.max(...secs.map(x => secMax(x, i)));

    /** Repeat → copies with ids "id#k", moved by k × step (mirrors SpecResolver.ResolveAll). */
    /** Solid plus its turn (mirrors SpecResolver.Resolve): rotate { axis, about, deg }, shape left unturned. */
    function solidTurned(s) {
      const r = solid(s);
      if (s.rotate) {
        if (s.rotate.angle === undefined || s.rotate.angle === null) throw new Error(`Solid '${s.id}': 'rotate' needs an 'angle' in degrees`);
        const a = s.rotate.about || [];
        const deg = ev(s.rotate.angle, false);
        if (Math.abs(deg) > 1e-9) r.rotate = { axis: s.rotate.axis || 'z', about: [0, 1, 2].map(i => (a[i] === undefined ? 0 : ev(a[i]))), deg };
      }
      return r;
    }

    function solidAll(s) {
      const first = solidTurned(s);
      if (!s.repeat) return [first];
      const count = Math.round(ev(s.repeat.count));
      if (count < 1 || count > 200) throw new Error("'repeat.count' must be 1-200");
      if (s.repeat.axis) {
        const { ax, axisName, center, stepDeg } = circularParams(s.repeat, ev, bound, count, `Solid '${s.id}'`);
        const out = [first];
        for (let k = 1; k < count; k++) {
          const c = solidTurned(s); c.id = `${s.id}#${k + 1}`;
          rotateAround(c, ax, axisName, center, stepDeg * k);
          out.push(c);
        }
        return out;
      }
      const step = [0, 1, 2].map(i => ev(req(s.repeat.step, i, 'repeat.step')));
      const out = [first];
      for (let k = 1; k < count; k++) {
        const c = solidTurned(s); c.id = `${s.id}#${k + 1}`;
        translate(c, step.map(d => d * k));
        out.push(c);
      }
      return out;
    }
    return { values, lookup, planeOffset, solid, solidAll, type, ev, bound, formulaErrors };
  }

  /** Same shape as one entry of the C# PreviewScene: { objects, planes, values, errors }. */
  function resolveScene(spec, typeName, overrides) {
    const R = resolver(spec, typeName, overrides);
    const mats = new Map((spec.materials || []).map(m => [String(m.name).toLowerCase(), m]));
    const objects = [], errors = [...R.formulaErrors];
    for (const s of spec.solids || []) {
      try {
        const m = mats.get(String(s.material || '').toLowerCase());
        const on = isOn(spec, typeName, s.visible, overrides);
        for (const o of R.solidAll(s)) {
          if (s.detail) o.detail = s.detail;
          if (s.views) o.views = s.views;
          if (s.visible) { o.visible = s.visible; o.hidden = !on; }
          o.color = o.void ? '#FF5A5A' : (m?.color || '#B0B0B0');
          o.opacity = o.void ? 0.25 : 1 - (m?.transparency || 0) / 100;
          for (let i = 0; i < 3; i++) if (o.max[i] - o.min[i] < 0.1) errors.push(`'${o.id}' is flat or inverted along ${'xyz'[i]}`);
          objects.push(o);
        }
      } catch (e) { errors.push(`'${s.id}': ${e.message}`); }
    }
    // Nested families: resolve the component with values from this family, then place each copy (rotation about z, then move).
    for (const n of spec.nested || []) {
      try {
        if (!n.spec) throw new Error('missing spec');
        const sub = n.spec, over = {};
        for (const [k, v] of Object.entries(n.values || {})) {
          const p = (sub.parameters || []).find(x => x.name.toLowerCase() === k.toLowerCase());
          if (p && NUMERIC.includes(p.kind)) over[p.name] = R.ev(v, false);
          else if (p?.kind === 'yesno' && typeof v === 'string') over[p.name] = isOn(spec, typeName, v.trim(), overrides);
        }
        const subType = (sub.types || [])[0]?.name;
        const local = resolveScene(sub, subType, over);
        const spots = [];
        for (const pl of n.placements || []) {
          if (pl.along) { lineBased(n, sub, subType, over, pl); continue; }
          const at = [0, 1, 2].map(i => R.bound(pl.at[i]));
          const rot = pl.rotation === undefined || pl.rotation === null ? 0 : R.ev(pl.rotation, false);
          let count = 1, step = [0, 0, 0];
          if (pl.repeat) {
            count = Math.round(R.ev(pl.repeat.count, false));
            if (count < 1 || count > 200) throw new Error(`placement 'repeat.count' must be 1-200 (it is ${count})`);
            if (pl.repeat.axis) {
              const { ax, center, stepDeg } = circularParams(pl.repeat, R.ev, R.bound, count, `Nested '${n.id}'`);
              for (let c = 0; c < count; c++) {
                const deg = stepDeg * c;
                spots.push({ at: rotatePoint3D(at, ax, center, deg), rot: ax === 2 ? rot + deg : rot,
                  radialAxis: ax === 2 ? undefined : ax, radialDeg: ax === 2 ? 0 : deg });
              }
              continue;
            }
            step = [0, 1, 2].map(i => (pl.repeat.step && pl.repeat.step[i] !== undefined ? R.ev(pl.repeat.step[i], false) : 0));
          }
          for (let c = 0; c < count; c++) spots.push({ at: at.map((v, i) => v + step[i] * c), rot });
        }
        spots.forEach(({ at, rot, radialAxis, radialDeg }, k) => {
          const prefix = n.id + (k === 0 ? '' : `#${k + 1}`);
          for (const o0 of local.objects) {
            const o = { ...o0, id: `${prefix}/${o0.id}`, lmin: o0.min, lmax: o0.max, nest: { id: n.id, at, rotation: rot } };
            if (radialAxis !== undefined) { o.nest.radialAxis = 'xyz'[radialAxis]; o.nest.radialDeg = radialDeg; }
            const b = placeBox(o0.min, o0.max, at, rot, radialAxis, radialDeg);
            o.min = b.min; o.max = b.max;
            objects.push(o);
          }
        });
        for (const e of local.errors) errors.push(`Nested '${n.id}': ${e}`);
      } catch (e) { errors.push(`Nested '${n.id}': ${e.message}`); }
    }
    /**
     * A line-based component (mirrors FamilyBuilder.PlaceLineBased): its line runs from 'at' along 'along'; its +Y
     * points 'facing' and +Z along 'normal'. With 'from'/'to' the line spans those host planes, and its Length
     * follows, so an array inside it shows the right count.
     */
    function lineBased(n, sub, subType, over, pl) {
      const ax = 'xyz'.indexOf(pl.along), fc = String(pl.facing || '+z').toLowerCase().replace(/^([xyz])$/, '+$1');
      const fy = 'xyz'.indexOf(fc[fc.length - 1]), sy = fc[0] === '-' ? -1 : 1;
      if (ax < 0 || fy < 0 || fy === ax) throw new Error("line-based placement needs 'along' and a 'facing' across it");
      const fz = 3 - ax - fy;
      const e = i => [0, 1, 2].map(j => (j === i ? 1 : 0));
      const X = e(ax), Y = e(fy).map(v => v * sy);
      const Z = [X[1] * Y[2] - X[2] * Y[1], X[2] * Y[0] - X[0] * Y[2], X[0] * Y[1] - X[1] * Y[0]]; // right-handed
      const at = [0, 1, 2].map(i => R.bound(pl.at[i]));
      let len = pl.length === undefined || pl.length === null ? NaN : R.ev(pl.length, false);
      if (pl.from && pl.to) { at[ax] = R.planeOffset(pl.from); len = R.planeOffset(pl.to) - at[ax]; }
      if (!(len > 0)) throw new Error('the line has no length');
      const lenParam = (sub.parameters || []).find(x => x.name.toLowerCase() === 'length');
      const local = resolveScene(sub, subType, lenParam ? { ...over, [lenParam.name]: len } : over);
      for (const o0 of local.objects) {
        const min = [0, 0, 0], max = [0, 0, 0];
        for (let i = 0; i < 3; i++) {
          // host i = at + X*lx + Y*ly + Z*lz, each a ±1 on one axis
          const lo = at[i] + X[i] * (X[i] >= 0 ? o0.min[0] : o0.max[0]) + Y[i] * (Y[i] >= 0 ? o0.min[1] : o0.max[1]) + Z[i] * (Z[i] >= 0 ? o0.min[2] : o0.max[2]);
          const hi = at[i] + X[i] * (X[i] >= 0 ? o0.max[0] : o0.min[0]) + Y[i] * (Y[i] >= 0 ? o0.max[1] : o0.min[1]) + Z[i] * (Z[i] >= 0 ? o0.max[2] : o0.min[2]);
          min[i] = Math.round(lo * 1e6) / 1e6 + 0; max[i] = Math.round(hi * 1e6) / 1e6 + 0;
        }
        // Already in host coordinates: no nest matrix (the item's own placement inside the array is folded in above).
        const o = { ...o0, id: `${n.id}/${o0.id}`, min, max, line: { id: n.id, along: pl.along, length: len } };
        delete o.nest; delete o.lmin; delete o.lmax;
        objects.push(o);
      }
      for (const e2 of local.errors) errors.push(`Nested '${n.id}': ${e2}`);
    }
    const planes = [];
    if (spec.mode === 'parametric') for (const p of spec.planes || []) { try { planes.push({ name: p.name, axis: p.axis, offset: R.planeOffset(p.name) }); } catch (e) { errors.push(e.message); } }
    const values = {};
    for (const p of spec.parameters || []) { const v = R.lookup(p.name); if (v !== undefined) values[p.name] = v; }
    const symbols = [];
    for (const [i, y] of (spec.symbols || []).entries()) {
      try { const o = resolveSymbol(y, R); if (y.visible) { o.visible = y.visible; o.hidden = !isOn(spec, typeName, y.visible, overrides); } symbols.push(o); }
      catch (e) { errors.push(`Symbol '${y.id || i + 1}': ${e.message}`); }
    }
    const connectors = [];
    for (const [i, c] of (spec.connectors || []).entries()) {
      try { connectors.push(resolveConnector(c, R)); }
      catch (e) { errors.push(`Connector '${c.id || i + 1}': ${e.message}`); }
    }
    const symbolOnly = !!spec.planSymbol && String(spec.planSymbol.show || 'only').toLowerCase() !== 'with3d';
    // A generic annotation is drawn in printed mm (mirrors C#): the preview shows it at 1:50.
    if (spec.planSymbol && /annotation/i.test(String(spec.planSymbol.as || ''))) {
      const k = 50, S = p => p.map(v => v * k);
      for (const o of symbols) {
        if (o.points) o.points = o.points.map(S);
        if (o.center) o.center = S(o.center);
        if (typeof o.radius === 'number') o.radius *= k;
      }
    }
    return { objects, symbols, connectors, planes, values, errors, symbolOnly };
  }

  /** Value of a yes/no parameter (override, type value, default); true when unknown. Mirrors C# Visibility.IsOn. */
  function isOn(spec, typeName, name, overrides) {
    if (!name) return true;
    const lc = String(name).toLowerCase();
    const pick = obj => { for (const [k, v] of Object.entries(obj || {})) if (k.toLowerCase() === lc) return v; return undefined; };
    const type = (spec.types || []).find(t => t.name === typeName) || (spec.types || [])[0];
    const p = (spec.parameters || []).find(p => p.name.toLowerCase() === lc);
    if (p?.kind === 'yesno' && p.formula?.trim()) return !!resolver(spec, typeName, overrides).lookup(p.name);
    let v = pick(overrides);
    if (v === undefined) v = pick(type?.values);
    if (v === undefined) v = p?.value;
    if (v === undefined || v === null) return true;
    if (typeof v === 'boolean') return v;
    if (typeof v === 'number') return v !== 0;
    return !['no', 'false', 'off', '0'].includes(String(v).trim().toLowerCase());
  }

  /** An MEP connector with numbers (mirrors C# Connectors.Resolve): { domain, shape, at, dir, diameter | width, height }. */
  function resolveConnector(c, R) {
    const domain = String(c.domain || 'duct').toLowerCase().replace(/[\s_]/g, '');
    let vec;
    if (Array.isArray(c.direction)) {
      if (c.direction.length !== 3) throw new Error("'direction' must be [dx, dy, dz]");
      vec = c.direction.map(v => R.ev(v, false));
      const len = Math.hypot(...vec);
      if (len < 1e-9) throw new Error("'direction' must not be [0, 0, 0]");
      vec = vec.map(v => v / len);
    } else {
      let dir = String(c.direction || '-z').toLowerCase(); if (dir.length === 1) dir = '+' + dir;
      const axis = 'xyz'.indexOf(dir[1]);
      if (axis < 0 || (dir[0] !== '+' && dir[0] !== '-')) throw new Error("'direction' must be +x, -x, +y, -y, +z, -z or [dx, dy, dz]");
      vec = [0, 1, 2].map(i => (i === axis ? (dir[0] === '-' ? -1 : 1) : 0));
    }
    if (!Array.isArray(c.at) || c.at.length !== 3) throw new Error("'at' must be [x, y, z]");
    let shape = String(c.shape || (c.width !== undefined && c.height !== undefined ? 'rect' : 'round')).toLowerCase();
    if (shape.startsWith('rect')) shape = 'rect'; else shape = 'round';
    if (domain === 'pipe' || domain === 'conduit') shape = 'round';
    if (domain === 'cabletray') shape = 'rect';
    const o = { id: c.id, domain, shape, system: c.system, label: c.label, flow: c.flow, at: c.at.map(v => R.bound(v)), dir: vec };
    const size = (t, what) => { if (t === undefined || t === null) throw new Error(`'${what}' is required`); const v = R.ev(t, false); if (v < 1) throw new Error(`'${what}' must be at least 1 mm`); return v; };
    if (domain !== 'electrical') {
      if (shape === 'rect') { o.width = size(c.width, 'width'); o.height = size(c.height, 'height'); }
      else o.diameter = size(c.diameter, 'diameter');
    }
    return o;
  }

  /** A plan symbol with numbers (mirrors C# Visibility.Resolve): { kind: 'lines'|'arc'|'mask', points, closed, center, radius, a0, a1 }. */
  function resolveSymbol(y, R) {
    const kind = String(y.kind || 'line').toLowerCase().replace('rectangle', 'rect').replace(/^lines$/, 'polyline');
    const pt = p => { if (!Array.isArray(p) || p.length < 2) throw new Error('points must be [x, y]'); return [R.ev(p[0]), R.ev(p[1])]; };
    const pos = (t, what) => { if (t === undefined || t === null) throw new Error(`'${what}' is required`); const v = R.ev(t, false); if (v < 1) throw new Error(`'${what}' must be at least 1 mm`); return v; };
    const o = { id: y.id };
    if (y.detail) o.detail = y.detail;
    if (kind === 'text') {
      if (!y.text || !String(y.text).trim()) throw new Error("'text' is empty");
      o.kind = 'text'; o.text = String(y.text).trim(); o.height = typeof y.height === 'number' ? y.height : 2.5; o.center = pt(y.center || [0, 0]);
    } else if ((kind === 'mask' || kind === 'filled') && !Array.isArray(y.points) && y.radius !== undefined) {
      // A filled circle, or a pie from 'angle' [start, end] (mirrors C#): the arc plus the two radii.
      o.kind = kind; o.sector = true; o.closed = true; o.center = pt(y.center || [0, 0]); o.radius = pos(y.radius, 'radius');
      o.a0 = 0; o.a1 = 360;
      if (Array.isArray(y.angle) && y.angle.length >= 2) { o.a0 = R.ev(y.angle[0], false); o.a1 = R.ev(y.angle[1], false); if (o.a1 <= o.a0) o.a1 += 360; }
      const full = o.a1 - o.a0 >= 359.999, n = Math.max(8, Math.ceil((o.a1 - o.a0) / 10));
      o.points = [];
      for (let i = 0; i <= (full ? n - 1 : n); i++) { const a = (o.a0 + (o.a1 - o.a0) * i / n) * Math.PI / 180; o.points.push([o.center[0] + o.radius * Math.cos(a), o.center[1] + o.radius * Math.sin(a)]); }
      if (!full) o.points.push([...o.center]);
    } else if (kind === 'line' || kind === 'polyline' || kind === 'mask' || kind === 'filled') {
      const area = kind === 'mask' || kind === 'filled', need = area ? 3 : 2;
      if (!Array.isArray(y.points) || y.points.length < need) throw new Error(`'points' needs at least ${need} points`);
      o.kind = area ? kind : 'lines'; o.points = y.points.map(pt); o.closed = area || (kind === 'polyline' && y.closed === true);
    } else if (kind === 'rect') {
      const c = pt(y.center || [0, 0]);
      if (!Array.isArray(y.size) || y.size.length < 2) throw new Error("'size' must be [width, depth]");
      const w = pos(y.size[0], 'size'), d = pos(y.size[1], 'size');
      o.kind = 'lines'; o.closed = true;
      o.points = [[c[0] - w / 2, c[1] - d / 2], [c[0] + w / 2, c[1] - d / 2], [c[0] + w / 2, c[1] + d / 2], [c[0] - w / 2, c[1] + d / 2]];
    } else if (kind === 'circle' || kind === 'arc') {
      o.kind = 'arc'; o.center = pt(y.center || [0, 0]); o.radius = pos(y.radius, 'radius');
      if (kind === 'circle') { o.a0 = 0; o.a1 = 360; }
      else {
        if (!Array.isArray(y.angle) || y.angle.length < 2) throw new Error("'angle' must be [start, end]");
        o.a0 = R.ev(y.angle[0], false); o.a1 = R.ev(y.angle[1], false); if (o.a1 <= o.a0) o.a1 += 360;
      }
    } else throw new Error(`unknown kind '${y.kind}'`);
    return o;
  }

  /** Bounding box of a local box rotated about z by deg and moved to at (mirrors C# Nested.Place). */
  function placeBox(min, max, at, deg, radialAxis, radialDeg) {
    const points = [];
    for (const x of [min[0], max[0]]) for (const y of [min[1], max[1]]) for (const z of [min[2], max[2]]) {
      let p = rotatePoint3D([x, y, z], 2, [0, 0, 0], deg);
      if (radialAxis !== undefined) p = rotatePoint3D(p, radialAxis, [0, 0, 0], radialDeg);
      points.push(p.map((v, i) => v + at[i]));
    }
    const r = v => Math.round(v * 1e6) / 1e6 + 0; // + 0 turns -0 into 0
    return { min: [0, 1, 2].map(i => r(Math.min(...points.map(p => p[i])))), max: [0, 1, 2].map(i => r(Math.max(...points.map(p => p[i])))) };
  }

  /** Sensible slider range for a numeric parameter. */
  function sliderRange(param, value) {
    const r = sliderRangeDefault(param, value);
    if (typeof param.min === 'number') r.min = param.min;
    if (typeof param.max === 'number') r.max = param.max;
    return r;
  }
  function sliderRangeDefault(param, value) {
    const v = Number(value) || 0;
    if (param.kind === 'angle') return { min: -180, max: 180, step: 0.5 };
    if (param.kind === 'integer') return { min: 0, max: Math.max(10, Math.ceil(v * 3)), step: 1 };
    if (param.kind === 'number') { const m = Math.max(1, Math.abs(v) * 3); return { min: v < 0 ? -m : 0, max: m, step: m > 50 ? 1 : 0.01 }; }
    const max = Math.max(50, Math.ceil(v * 3 / 50) * 50);
    const step = max > 3000 ? 10 : max > 600 ? 5 : 1;
    return { min: step, max, step };
  }

  /** Ramer-Douglas-Peucker: keep the corners of a drawn path, drop the pixel steps. */
  function simplifyPath(pts, eps) {
    if (pts.length < 3) return pts;
    const keep = new Uint8Array(pts.length); keep[0] = keep[pts.length - 1] = 1;
    const st = [[0, pts.length - 1]];
    while (st.length) {
      const [a, b] = st.pop();
      let best = -1, dmax = 0;
      const [ax, ay] = pts[a], [bx, by] = pts[b], L = Math.hypot(bx - ax, by - ay) || 1;
      for (let i = a + 1; i < b; i++) {
        const dd = Math.abs((bx - ax) * (ay - pts[i][1]) - (ax - pts[i][0]) * (by - ay)) / L;
        if (dd > dmax) { dmax = dd; best = i; }
      }
      if (dmax > eps) { keep[best] = 1; st.push([a, best], [best, b]); }
    }
    return pts.filter((_, i) => keep[i]);
  }

  /**
   * Sketch strokes (canvas px) → plan symbols in mm, using m = { s: mm per px, cx, cy: origin in px, digits, snapX?, snapY? }.
   * Plan y points up, the canvas y down. Edges near the snap values land on them (the family outline → reference planes).
   * Segments shorter than 1.2 mm are merged away (Revit's short-line limit).
   */
  function strokesToSymbols(strokes, m) {
    const r = v => Number(v.toFixed(m.digits));
    const snap = (v, list) => { if (!list) return v; let best = v, d = 8 * m.s; for (const c of list) if (Math.abs(c - v) < d) { d = Math.abs(c - v); best = c; } return best; };
    const mm = p => [r(snap((p[0] - m.cx) * m.s, m.snapX)), r(snap((m.cy - p[1]) * m.s, m.snapY))];
    const clean = (pts, closed) => {
      const out = [];
      for (const p of pts) if (!out.length || Math.hypot(p[0] - out[out.length - 1][0], p[1] - out[out.length - 1][1]) >= 1.2) out.push(p);
      if (closed && out.length > 2 && Math.hypot(out[0][0] - out[out.length - 1][0], out[0][1] - out[out.length - 1][1]) < 1.2) out.pop();
      return out;
    };
    const out = [];
    let n = 0;
    const id = k => `${k}-${++n}`;
    for (const st of strokes) {
      const a = st.pts[0], b = st.pts[st.pts.length - 1];
      if (st.tool === 'line') {
        const pts = clean([mm(a), mm(b)]); if (pts.length === 2) out.push({ id: id('line'), kind: 'line', points: pts });
      } else if (st.tool === 'arrow') {
        const A = mm(a), B = mm(b), ang = Math.atan2(B[1] - A[1], B[0] - A[0]), L = Math.max(1.5, Math.hypot(B[0] - A[0], B[1] - A[1]) * 0.15);
        const head = [[r(B[0] - L * Math.cos(ang - 0.4)), r(B[1] - L * Math.sin(ang - 0.4))], B, [r(B[0] - L * Math.cos(ang + 0.4)), r(B[1] - L * Math.sin(ang + 0.4))]];
        if (clean([A, B]).length === 2) out.push({ id: id('arrow'), kind: 'line', points: [A, B] });
        if (clean(head).length === 3) out.push({ id: id('arrow-head'), kind: 'polyline', points: head });
      } else if (st.tool === 'rect') {
        const A = mm(a), B = mm(b), w = Math.abs(B[0] - A[0]), d = Math.abs(B[1] - A[1]);
        if (w >= 1.2 && d >= 1.2) out.push({ id: id('box'), kind: 'rect', center: [r((A[0] + B[0]) / 2), r((A[1] + B[1]) / 2)], size: [r(w), r(d)] });
      } else if (st.tool === 'circle') {
        const rad = Math.hypot(b[0] - a[0], b[1] - a[1]) * m.s;
        if (rad >= 0.6) out.push({ id: id('circle'), kind: 'circle', center: mm(a), radius: r(rad) });
      } else if (st.tool === 'arc') {
        // Half circle tool: canvas degrees run clockwise (y down); plan angles run counter-clockwise, so [a0, a1] becomes [-a1, -a0].
        let a0 = -st.a1, a1 = -st.a0;
        while (a0 <= -180) { a0 += 360; a1 += 360; } while (a0 > 180) { a0 -= 360; a1 -= 360; }
        const rad = st.r * m.s;
        if (rad >= 0.6) out.push({ id: id('arc'), kind: 'arc', center: mm(st.c), radius: r(rad), angle: [Number(a0.toFixed(1)), Number(a1.toFixed(1))] });
      } else if (st.tool === 'fill' && st.sector) {
        // Plan angles run counter-clockwise with y up: the canvas range [a0, a1] becomes [-a1, -a0].
        const q = st.sector, full = q.a1 - q.a0 >= 359.9;
        const y = { id: id('fill'), kind: st.mask ? 'mask' : 'filled', center: mm(q.c), radius: r(q.r * m.s) };
        if (!full) { let a0 = -q.a1, a1 = -q.a0; while (a0 <= -180) { a0 += 360; a1 += 360; } while (a0 > 180) { a0 -= 360; a1 -= 360; } y.angle = [a0, a1]; }
        if (y.radius >= 0.6) out.push(y);
      } else if (st.tool === 'fill') {
        const pts = clean(st.poly.map(mm), true); if (pts.length >= 3) out.push({ id: id('fill'), kind: st.mask ? 'mask' : 'filled', points: pts });
      } else if (st.tool === 'pen') {
        const closed = st.pts.length > 3 && Math.hypot(a[0] - b[0], a[1] - b[1]) < 12;
        const path = simplifyPath(st.pts, 2);
        if (closed && path.length > 3) path.pop();   // the end that came back to the start
        const raw = path.map(mm);
        const pts = clean(raw, closed);
        if (pts.length >= 2) out.push(pts.length === 2 ? { id: id('line'), kind: 'line', points: pts } : { id: id('stroke'), kind: 'polyline', points: pts, closed });
      } else if (st.tool === 'text' && st.text) {
        out.push({ id: id('text'), kind: 'text', center: mm(a), text: st.text, height: 2.5 });
      }
    }
    return out;
  }

  /**
   * The paint bucket filled an area traced as a polygon (canvas px). If that area is a whole circle, or a pie bounded by
   * a circle stroke and lines through its centre (a half-filled sprinkler symbol), return it exactly:
   * { c, r, a0, a1 } in canvas degrees (y down, clockwise on screen). Otherwise null.
   */
  function sectorOf(poly, strokes, tol = 3) {
    for (const st of strokes || []) {
      if (st.tool !== 'circle' && st.tool !== 'arc') continue;
      const c = st.tool === 'arc' ? st.c : st.pts[0], e = st.pts[st.pts.length - 1], r = st.tool === 'arc' ? st.r : Math.hypot(e[0] - c[0], e[1] - c[1]);
      if (r < 4) continue;
      // The traced outline sits just inside the drawn line, by about half its width.
      const inset = (st.width || 2) / 2 + 1;
      const onArc = [], other = [];
      for (const p of poly) {
        const d = Math.hypot(p[0] - c[0], p[1] - c[1]);
        if (Math.abs(d - (r - inset)) < tol + inset) onArc.push(p); else other.push(p);
      }
      if (onArc.length < 3 || onArc.length < poly.length * 0.3) continue;
      if (other.some(p => Math.hypot(p[0] - c[0], p[1] - c[1]) > r + tol)) continue;
      const ang = onArc.map(p => ((Math.atan2(p[1] - c[1], p[0] - c[0]) * 180 / Math.PI) + 360) % 360).sort((a, b) => a - b);
      let gap = 360 - ang[ang.length - 1] + ang[0], at = ang.length - 1;
      for (let i = 1; i < ang.length; i++) if (ang[i] - ang[i - 1] > gap) { gap = ang[i] - ang[i - 1]; at = i - 1; }
      if (gap < 25) return { c: [...c], r, a0: 0, a1: 360 };
      // A pie: some straight edge of the outline runs through the centre (a line across the circle, or two radii).
      // The simplified outline may keep only the line's two ends, so edges are checked, not just corners.
      const segDist = (p, q) => {
        const dx = q[0] - p[0], dy = q[1] - p[1], L2 = dx * dx + dy * dy || 1;
        const t = Math.max(0, Math.min(1, ((c[0] - p[0]) * dx + (c[1] - p[1]) * dy) / L2));
        return Math.hypot(p[0] + t * dx - c[0], p[1] + t * dy - c[1]);
      };
      let throughCentre = false;
      for (let i = 0; i < poly.length; i++) if (segDist(poly[i], poly[(i + 1) % poly.length]) < tol + 6) { throughCentre = true; break; }
      if (!throughCentre) continue;
      let a0 = ang[(at + 1) % ang.length], a1 = ang[at];
      if (a1 <= a0) a1 += 360;
      const snap = v => Math.round(v / 5) * 5;   // hand-drawn lines: 5° steps (a half is exactly 180°)
      a0 = snap(a0); a1 = snap(a1);
      if (a1 - a0 < 5) continue;
      return { c: [...c], r, a0, a1 };
    }
    return null;
  }

  /**
   * The other way round, to edit a ready-made symbol in the sketch: resolved symbols (mm) → sketch strokes (px),
   * with m as in strokesToSymbols. Masks become white fills marked mask, so they come back as masks.
   */
  function symbolsToStrokes(resolved, m) {
    const px = p => [m.cx + p[0] / m.s, m.cy - p[1] / m.s];
    const ink = '#2c2c2a', base = t => ({ tool: t, color: ink, width: 2 });
    const out = [];
    for (const y of resolved || []) {
      if (y.kind === 'text') { out.push({ ...base('text'), pts: [px(y.center)], text: y.text }); continue; }
      if (y.kind === 'arc' && y.a1 - y.a0 >= 359.9) { out.push({ ...base('circle'), pts: [px(y.center), px([y.center[0] + y.radius, y.center[1]])] }); continue; }
      if (y.kind === 'arc') { out.push({ ...base('arc'), pts: [px(y.center)], c: px(y.center), r: y.radius / m.s, a0: -y.a1, a1: -y.a0 }); continue; }
      if (y.kind === 'filled' || y.kind === 'mask') {
        const st = { ...base('fill'), pts: [px(y.points[0])], poly: y.points.map(px) };
        if (y.kind === 'mask') { st.color = '#ffffff'; st.mask = true; }
        if (y.sector) st.sector = { c: px(y.center), r: y.radius / m.s, a0: -y.a1, a1: -y.a0 };
        out.push(st); continue;
      }
      const pts = y.points.map(px);
      if (pts.length === 2 && !y.closed) out.push({ ...base('line'), pts });
      else out.push({ ...base('pen'), pts: y.closed ? pts.concat([pts[0]]) : pts });
    }
    return out;
  }

  const api = { simplifyPath, strokesToSymbols, symbolsToStrokes, sectorOf, fitBox, explodedOffsets, extrudeBasis, extrudePoint, polygonArea, loftMesh, sectionPoint, fillet2D, bend3D, sampleArc, polyline,
    formatLength, formatValue, materialUsage, planeSegment, evalExpr, resolveScene, sliderRange, translate, placeBox, thicken, sizeCheck, ring2D, ringsMesh, sectionsMesh, profileFrame, sweptBlendMesh, isOn, resolveSymbol, resolveConnector };
  root.FFGeom = api;
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
})(typeof globalThis !== 'undefined' ? globalThis : this);
