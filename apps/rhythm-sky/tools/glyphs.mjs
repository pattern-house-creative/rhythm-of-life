// The face's small glyphs as pixels, worked out from the shapes in docs/dev/rhythm-sky-watch-face.md#glyphs.
// A pixel is on when its centre lies inside the shape. Each glyph is a list of runs, [row, first column, length],
// against the glyph's own origin; source/Layout.mc holds the same numbers, and tools/layout.test.mjs checks that
// they still match these shapes. `node apps/rhythm-sky/tools/glyphs.mjs` prints them as Monkey C.
import { pathToFileURL } from "node:url";

function inPolygon(x, y, pts) {
  let inside = false;
  for (let i = 0, j = pts.length - 1; i < pts.length; j = i++) {
    const [xi, yi] = pts[i], [xj, yj] = pts[j];
    if (yi > y !== yj > y && x < ((xj - xi) * (y - yi)) / (yj - yi) + xi) inside = !inside;
  }
  return inside;
}

function inRoundedRect(x, y, x0, y0, x1, y1, r) {
  if (x < x0 || x > x1 || y < y0 || y > y1) return false;
  const cx = Math.min(Math.max(x, x0 + r), x1 - r), cy = Math.min(Math.max(y, y0 + r), y1 - r);
  return (x - cx) ** 2 + (y - cy) ** 2 <= r * r;
}

function runs(inside, cols, rows) {
  const out = [];
  for (let j = rows[0]; j <= rows[1]; j++) {
    let start = null;
    for (let i = cols[0]; i <= cols[1] + 1; i++) {
      const on = i <= cols[1] && inside(i + 0.5, j + 0.5);
      if (on && start === null) start = i;
      if (!on && start !== null) {
        out.push([j, start, i - start]);
        start = null;
      }
    }
  }
  return out;
}

// Heart, 18 × 16: two circles of radius 4.5 and a triangle.
export function heart() {
  const triangle = [[0, 6], [18, 6], [9, 16]];
  return runs(
    (x, y) =>
      (x - 4.5) ** 2 + (y - 4.5) ** 2 <= 4.5 ** 2 ||
      (x - 13.5) ** 2 + (y - 4.5) ** 2 <= 4.5 ** 2 ||
      inPolygon(x, y, triangle),
    [0, 17],
    [0, 15],
  );
}

// One upward chevron: the line (0, 8) to (9, 0) to (18, 8) drawn with a 3 px pen, square ends and a mitred point.
// A downward chevron is the same runs with row r moved to row 7 - r.
export function chevronOutline() {
  const hw = 1.5, A = [0, 8], B = [9, 0], C = [18, 8];
  const len = Math.hypot(B[0] - A[0], B[1] - A[1]);
  const u1 = [(B[0] - A[0]) / len, (B[1] - A[1]) / len]; // along the left arm, upwards
  const u2 = [(C[0] - B[0]) / len, (C[1] - B[1]) / len]; // along the right arm, downwards
  const n1 = [-u1[1], u1[0]]; // the left arm's side under the chevron
  const n2 = [u2[1], -u2[0]].map((v) => -v); // the right arm's side under the chevron
  const miter = hw / n1[1]; // how far the point's corners sit above and below B
  const aEnd = [A[0] - u1[0] * hw, A[1] - u1[1] * hw];
  const cEnd = [C[0] + u2[0] * hw, C[1] + u2[1] * hw];
  return [
    [aEnd[0] - n1[0] * hw, aEnd[1] - n1[1] * hw],
    [B[0], B[1] - miter],
    [cEnd[0] - n2[0] * hw, cEnd[1] - n2[1] * hw],
    [cEnd[0] + n2[0] * hw, cEnd[1] + n2[1] * hw],
    [B[0], B[1] + miter],
    [aEnd[0] + n1[0] * hw, aEnd[1] + n1[1] * hw],
  ];
}

export function chevron() {
  const outline = chevronOutline();
  return runs((x, y) => inPolygon(x, y, outline), [-4, 22], [-4, 12]);
}

// Phone, 10 × 16: a rounded outline (the path inset 1 px, corner radius 2, drawn with a 2 px pen) and a 2 px bar
// 5 px above its foot, in soft; and a 2 px slash from 1 px beyond its lower left to 1 px beyond its upper right, in
// amber, drawn over them.
export function phone() {
  const slash = (x, y) => {
    const [ax, ay, bx, by] = [-1, 16, 11, 0];
    const L = Math.hypot(bx - ax, by - ay);
    const t = ((x - ax) * (bx - ax) + (y - ay) * (by - ay)) / L;
    const d = Math.abs((x - ax) * (by - ay) - (y - ay) * (bx - ax)) / L;
    return t >= 0 && t <= L && d <= 1;
  };
  const body = (x, y) =>
    (inRoundedRect(x, y, 0, 0, 10, 16, 3) && !inRoundedRect(x, y, 2, 2, 8, 14, 1)) ||
    (x >= 3 && x <= 7 && y >= 11 && y <= 13);
  return {
    soft: runs((x, y) => body(x, y) && !slash(x, y), [-2, 12], [-2, 18]),
    amber: runs(slash, [-2, 12], [-2, 18]),
  };
}

export function asMonkeyC() {
  const flat = (r) => r.flat().join(", ");
  const p = phone();
  return [
    `    const HEART_RUNS = [${flat(heart())}] as Array<Number>;`,
    `    const CHEVRON_RUNS = [${flat(chevron())}] as Array<Number>;`,
    `    const PHONE_RUNS = [${flat(p.soft)}] as Array<Number>;`,
    `    const PHONE_SLASH_RUNS = [${flat(p.amber)}] as Array<Number>;`,
  ].join("\n");
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) console.log(asMonkeyC());
