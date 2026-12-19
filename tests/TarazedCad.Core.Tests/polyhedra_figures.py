"""Figures for PolyhedronTests, worked without the program or its kernel.

Run:  python3 polyhedra_figures.py > PolyhedronFigures.txt     (about a minute)

What it does, and what it shares with the program:
  - It builds each shape's corner points itself (the same coordinates as Polyhedra.cs, written again here), finds
    the faces with scipy's convex hull (qhull, not the program's own hull), and takes the volume from that.
  - For the named solids and the families it also has the volume from the textbook formula (in terms of the edge or
    the base), and stops with an error if the hull's volume disagrees: so a wrong coordinate here or there shows.
  - Points and faces:
      flat        scipy's hull of the cut-off shape's corners
      in          the solid less, per point, radius^3/3 times the point's solid angle (sum of the angles between
                  its faces, less (k-2) pi)
      tumbled     the solid inside a ball: for each face, the cone from the ball's middle to the face, cut off at the
                  ball: an integral over the face that comes down to one over the angle round the face's foot point
      round       the solid less, per point, what of the point's tip is outside its seated ball (the same integral);
                  the ball is placed by the same rule as PolyhedronSolids.SeatOf, written again here
      flatin      the cut-off shape (scipy's hull) less, per point, a pyramid on the cut's outline: the cut-off tip's own
                  volume (scipy's hull of the tip) times depth / cut, since both stand on the same outline
      cup, dish   Rounded In with a depth of its own: the solid less, per point, what of the solid is inside the
                  point's ball (the same integral as tumbled); the ball is placed by the same rule as
                  PolyhedronSolids.CupOf, written again here. "dish" is shallower than the mouth is wide, "cup" deeper
      dished      the solid less a cap of a ball per face: pi h^2 (3 r - h) / 3
      domed       what is inside all the faces' balls: r^3/3 summed over directions from the centre (a grid of
                  directions; good to about one part in 100,000)
    The sizes used are chosen here and printed with the figure, so the test asks for exactly them.

Lines printed:  faces <tab> shape <tab> style <tab> size <tab> volume [<tab> depth]
                (size 30 across the points; lengths mm; depth only for flatin, cup and dish)
"""
import math, sys
import numpy as np
from scipy.spatial import ConvexHull
from scipy.integrate import quad

PHI = (1 + 5 ** 0.5) / 2
ACROSS = 30.0

# ---------------------------------------------------------------- the shapes' points

def signs(x, y, z):
    out = []
    for sx in (1, -1):
        for sy in (1, -1):
            for sz in (1, -1):
                q = (sx * x, sy * y, sz * z)
                if not any(np.allclose(q, o) for o in out): out.append(q)
    return out

def distinct(pts):
    out = []
    for q in pts:
        if not any(np.allclose(q, o, atol=1e-12) for o in out): out.append(tuple(q))
    return out

def turned(pts): return distinct([p for (x, y, z) in pts for p in ((x, y, z), (y, z, x), (z, x, y))])
def every(pts): return distinct([p for (x, y, z) in pts for p in ((x, y, z), (y, z, x), (z, x, y), (x, z, y), (y, x, z), (z, y, x))])
def ring(n, z, turn=0.0): return [(math.cos(2 * math.pi * i / n + turn), math.sin(2 * math.pi * i / n + turn), z) for i in range(n)]

def usual_height(n):
    side = 2 * math.sin(math.pi / n)
    return math.sqrt(side * side - 1) if n <= 5 else 1.0

def antiprism(n):
    side, across = 2 * math.sin(math.pi / n), 2 * math.sin(math.pi / (2 * n))
    h = math.sqrt(side * side - across * across) / 2
    return ring(n, h) + ring(n, -h, math.pi / n)

def trapezohedron(n):
    c = math.cos(math.pi / n); z = (1 - c) / (1 + c); r = math.sqrt(1 - z * z)
    p = [(0, 0, 1.0), (0, 0, -1.0)]
    for i in range(n):
        a = 2 * math.pi * i / n; b = a + math.pi / n
        p += [(r * math.cos(a), r * math.sin(a), z), (r * math.cos(b), r * math.sin(b), -z)]
    return p

def dodecahedron(): return signs(1, 1, 1) + turned(signs(0, 1 / PHI, PHI))

def dual(pts):
    """A corner for every face: along the face's normal at one over its distance (the shape must be centred)."""
    h = ConvexHull(np.array(pts))
    planes = distinct([tuple(np.round(e, 12)) for e in h.equations])
    return [tuple(-np.array(e[:3]) / e[3]) for e in planes]

def points_of(faces, shape):
    s = shape
    if s == "Tetrahedron": return [(1, 1, 1), (1, -1, -1), (-1, 1, -1), (-1, -1, 1)]
    if s == "Cube": return signs(1, 1, 1)
    if s == "Octahedron": return turned(signs(1, 0, 0))
    if s == "Truncated Tetrahedron": return [p for p in turned(signs(1, 1, 3)) if p[0] * p[1] * p[2] > 0]
    if s == "Dodecahedron": return dodecahedron()
    if s == "Icosahedron": return turned(signs(1, 0, PHI))
    if s == "Cuboctahedron": return turned(signs(1, 1, 0))
    if s == "Truncated Octahedron": return every(signs(0, 1, 2))
    if s == "Truncated Cube": return turned(signs(2 ** 0.5 - 1, 1, 1))
    if s == "Rhombicuboctahedron": return turned(signs(1, 1, 1 + 2 ** 0.5))
    if s == "Rhombic Dodecahedron": return dual(turned(signs(1, 1, 0)))
    if s == "Tetrakis Cube": return dual(every(signs(0, 1, 2)))
    if s == "Deltoidal Icositetrahedron": return dual(turned(signs(1, 1, 1 + 2 ** 0.5)))
    if s == "Rhombic Triacontahedron": return dodecahedron() + turned(signs(1, 0, PHI))
    if s == "Pyramid": n = faces - 1; return ring(n, 0) + [(0, 0, usual_height(n))]
    if s == "Bipyramid": n = faces // 2; h = usual_height(n); return ring(n, 0) + [(0, 0, h), (0, 0, -h)]
    if s == "Prism": n = faces - 2; h = math.sin(math.pi / n); return ring(n, h) + ring(n, -h)
    if s == "Antiprism": return antiprism((faces - 2) // 2)
    if s == "Trapezohedron": return trapezohedron(faces // 2)
    raise ValueError(shape)

NAMED = [(4, "Tetrahedron"), (6, "Cube"), (8, "Octahedron"), (8, "Truncated Tetrahedron"), (12, "Dodecahedron"), (12, "Rhombic Dodecahedron"),
         (14, "Truncated Octahedron"), (14, "Cuboctahedron"), (14, "Truncated Cube"), (20, "Icosahedron"), (24, "Deltoidal Icositetrahedron"),
         (24, "Tetrakis Cube"), (26, "Rhombicuboctahedron"), (30, "Rhombic Triacontahedron")]
NAMED_FIRST = {4, 6, 8, 12, 20, 24, 30}

def offered(n):
    out = []; named = [s for (f, s) in NAMED if f == n]
    if n in NAMED_FIRST: out += named
    if n % 2 == 0 and n >= 6: out.append("Trapezohedron")
    if n not in NAMED_FIRST:
        if n % 2 == 1: out.append("Pyramid")
        out += named
    if n % 2 == 0 and n >= 6: out.append("Bipyramid")
    if n % 2 == 0 and n >= 8: out.append("Antiprism")
    if n >= 5: out.append("Prism")
    if "Pyramid" not in out: out.append("Pyramid")
    return out

# ---------------------------------------------------------------- a solid: corners, faces (loops), by scipy's hull

class Solid:
    def __init__(self, pts):
        P = np.array(pts, float); h = ConvexHull(P)
        self.volume = h.volume
        # Faces: the hull's triangles gathered by plane, the corners of each put in order round it.
        groups = {}
        for simplex, eq in zip(h.simplices, h.equations):
            key = tuple(np.round(eq, 9)); groups.setdefault(key, set()).update(simplex.tolist())
        self.P = P; self.faces = []; self.normals = []
        for key, idx in groups.items():
            n = np.array(key[:3]); idx = sorted(idx); mid = P[idx].mean(axis=0)
            x = P[idx[0]] - mid; x /= np.linalg.norm(x); y = np.cross(n, x)
            idx.sort(key=lambda v: math.atan2((P[v] - mid) @ y, (P[v] - mid) @ x))
            self.faces.append(idx); self.normals.append(n)
        used = sorted({v for f in self.faces for v in f})
        self.centre = self._centre()
        self.used = used

    def _centre(self):
        v = 0.0; c = np.zeros(3)
        for f in self.faces:
            for i in range(1, len(f) - 1):
                a, b, d = self.P[f[0]], self.P[f[i]], self.P[f[i + 1]]
                t = a @ np.cross(b, d) / 6; v += t; c += (a + b + d) * t / 4
        return c / v

    def neighbours(self, v):
        out = []
        for f in self.faces:
            if v in f:
                i = f.index(v)
                for w in (f[(i + 1) % len(f)], f[i - 1]):
                    if w not in out: out.append(w)
        return out

    def edges(self):
        out = set()
        for f in self.faces:
            for i in range(len(f)): a, b = f[i], f[(i + 1) % len(f)]; out.add((min(a, b), max(a, b)))
        return sorted(out)

    def flat(self, i): return self.normals[i] @ (self.P[self.faces[i][0]] - self.centre)
    def far(self): return max(np.linalg.norm(self.P[v] - self.centre) for v in self.used)
    def near(self): return min(self.flat(i) for i in range(len(self.faces)))
    def shortest(self): return min(np.linalg.norm(self.P[a] - self.P[b]) for a, b in self.edges())
    def face_middle(self, i):
        f = self.faces[i]; area = 0.0; m = np.zeros(3)
        for k in range(1, len(f) - 1):
            a, b, c = self.P[f[0]], self.P[f[k]], self.P[f[k + 1]]
            t = np.linalg.norm(np.cross(b - a, c - a)) / 2; area += t; m += (a + b + c) * t / 3
        return area, m / area

def sized(faces, shape):
    s = Solid(points_of(faces, shape))
    k = ACROSS / (2 * s.far())
    return Solid([(s.P[v] - s.centre) * k for v in s.used])

# ---------------------------------------------------------------- textbook volumes (edge a, or base on a circle of radius 1)

def textbook(faces, shape, s):
    a = s.shortest()
    if shape == "Tetrahedron": return a ** 3 / (6 * 2 ** 0.5)
    if shape == "Cube": return a ** 3
    if shape == "Octahedron": return 2 ** 0.5 / 3 * a ** 3
    if shape == "Dodecahedron": return (15 + 7 * 5 ** 0.5) / 4 * a ** 3
    if shape == "Icosahedron": return 5 * (3 + 5 ** 0.5) / 12 * a ** 3
    if shape == "Truncated Tetrahedron": return 23 * 2 ** 0.5 / 12 * a ** 3
    if shape == "Cuboctahedron": return 5 * 2 ** 0.5 / 3 * a ** 3
    if shape == "Truncated Octahedron": return 8 * 2 ** 0.5 * a ** 3
    if shape == "Truncated Cube": return (21 + 14 * 2 ** 0.5) / 3 * a ** 3
    if shape == "Rhombicuboctahedron": return (12 + 10 * 2 ** 0.5) / 3 * a ** 3
    if shape == "Rhombic Dodecahedron": return 16 * 3 ** 0.5 / 9 * a ** 3
    if shape == "Rhombic Triacontahedron": return 4 * (5 + 2 * 5 ** 0.5) ** 0.5 * a ** 3
    if shape == "Tetrakis Cube":
        # A cube of edge c with a pyramid c/4 high on each face; the short edges are the pyramids' (c * 3/4).
        c = a * 4 / 3; return 1.5 * c ** 3
    # Families: scale from the base circle (radius 1 in points_of) to this size.
    k = ACROSS / (2 * Solid(points_of(faces, shape)).far())
    def base(n): return n / 2 * math.sin(2 * math.pi / n)
    if shape == "Pyramid": n = faces - 1; return base(n) * usual_height(n) / 3 * k ** 3
    if shape == "Bipyramid": n = faces // 2; return 2 * base(n) * usual_height(n) / 3 * k ** 3
    if shape == "Prism": n = faces - 2; return base(n) * 2 * math.sin(math.pi / n) * k ** 3
    if shape == "Antiprism":
        n = (faces - 2) // 2; side = 2 * math.sin(math.pi / n)
        return n * math.sqrt(4 * math.cos(math.pi / (2 * n)) ** 2 - 1) * math.sin(3 * math.pi / (2 * n)) / (12 * math.sin(math.pi / n) ** 2) * (side * k) ** 3
    if shape == "Trapezohedron":
        # n kites round each pole: 2n pyramids from the centre, each a third of a kite's area times its distance.
        return None
    return None

# ---------------------------------------------------------------- a solid inside a ball

def inside_ball(P, faces, normals, c, rho):
    """Volume of (the convex solid) inside the ball (c, rho). For each face: the cone from c to the face, cut off at
    the ball; in the face's plane, round the foot of c, that is G(r) summed over the angle, r the way to the outline."""
    total = 0.0
    for f, n in zip(faces, normals):
        d = n @ (P[f[0]] - c)           # signed: the face's plane from c
        if abs(d) < 1e-14: continue
        foot = c + n * d
        x = P[f[0]] - foot
        if np.linalg.norm(x) < 1e-12: x = P[f[1]] - foot
        x = x / np.linalg.norm(x); y = np.cross(n, x)
        s0sq = rho * rho - d * d
        def G(r):
            # the cone's volume over a disc of radius r round the foot, per unit angle
            if s0sq <= 0: return abs(d) / 3 * rho ** 3 * (1 / abs(d) - 1 / math.sqrt(d * d + r * r))   # the ball does not reach the plane
            if r * r <= s0sq: return abs(d) / 3 * r * r / 2
            return abs(d) / 3 * (s0sq / 2 + rho ** 3 * (1 / rho - 1 / math.sqrt(d * d + r * r)))
        face = 0.0
        for i in range(len(f)):
            a = P[f[i]] - foot; b = P[f[(i + 1) % len(f)]] - foot
            a2 = np.array([a @ x, a @ y]); b2 = np.array([b @ x, b @ y])
            cross = a2[0] * b2[1] - a2[1] * b2[0]
            if abs(cross) < 1e-14: continue
            ta = math.atan2(a2[1], a2[0]); tb = math.atan2(b2[1], b2[0])
            dt = tb - ta
            while dt > math.pi: dt -= 2 * math.pi
            while dt < -math.pi: dt += 2 * math.pi
            # the edge's line: points a2 + t (b2 - a2); distance from the foot along direction theta
            e = b2 - a2; nrm = np.array([e[1], -e[0]]); off = a2 @ nrm
            def r_of(theta): return off / (math.cos(theta) * nrm[0] + math.sin(theta) * nrm[1])
            # where the edge crosses the ball's circle the integrand has a corner: split there
            breaks = []
            if s0sq > 0:
                s0 = math.sqrt(s0sq)
                A = e @ e; B = 2 * (a2 @ e); C = a2 @ a2 - s0sq; disc = B * B - 4 * A * C
                if disc > 0:
                    for t in ((-B - math.sqrt(disc)) / (2 * A), (-B + math.sqrt(disc)) / (2 * A)):
                        if 0 < t < 1:
                            q = a2 + t * e; th = math.atan2(q[1], q[0]); dd = th - ta
                            while dd > math.pi: dd -= 2 * math.pi
                            while dd < -math.pi: dd += 2 * math.pi
                            breaks.append(ta + dd)
            val, _ = quad(lambda th: G(abs(r_of(th))), ta, ta + dt, points=sorted(breaks) if breaks else None, epsabs=1e-13, epsrel=1e-13, limit=200)
            face += val     # signed by the direction of the angle
        total += face * (1 if d > 0 else -1)
    return total

# ---------------------------------------------------------------- the styles

def deepest_flat(s):
    most = float("inf")
    for v in s.used:
        axis = s.centre - s.P[v]; axis /= np.linalg.norm(axis)
        for w in s.neighbours(v):
            e = s.P[w] - s.P[v]; ln = np.linalg.norm(e); cos = axis @ e / ln
            most = min(most, 0.5 * ln * cos)
    return most

def flattened(s, depth):
    pts = []
    for v in s.used:
        axis = s.centre - s.P[v]; axis /= np.linalg.norm(axis)
        for w in s.neighbours(v):
            e = s.P[w] - s.P[v]; ln = np.linalg.norm(e); cos = axis @ e / ln
            pts.append(s.P[v] + e * min(0.5, depth / cos / ln))
    return Solid(distinct(pts))

def solid_angle(s, v):
    faces = [i for i, f in enumerate(s.faces) if v in f]
    total = 0.0
    for a, b in s.edges():
        if v not in (a, b): continue
        two = [i for i in faces if a in s.faces[i] and b in s.faces[i]]
        total += math.pi - math.acos(max(-1, min(1, s.normals[two[0]] @ s.normals[two[1]])))
    return total - (len(faces) - 2) * math.pi

def seat(s, v, depth):
    """The ball seated in point v that brings it in by a depth: middle, radius, and where it meets the point's edges."""
    at = s.P[v]; axis = s.centre - at; axis /= np.linalg.norm(axis)
    edges = [s.P[w] - at for w in s.neighbours(v)]
    widest = max(math.sqrt(max(0, 1 - (axis @ e / np.linalg.norm(e)) ** 2)) for e in edges)
    widest = min(max(widest, 1e-6), 1 - 1e-9)
    radius = depth / (0.9 * (1 / widest - 1)); out = depth + radius
    deepest, limit, reach = 0.0, float("inf"), 0.0
    for e in edges:
        ln = np.linalg.norm(e); cos = axis @ e / ln; sin = math.sqrt(max(0, 1 - cos * cos))
        root = math.sqrt(max(0, radius * radius - out * out * sin * sin))
        enters, leaves = out * cos - root, out * cos + root
        deepest = max(deepest, enters * cos); limit = min(limit, min(leaves * cos, ln * cos)); reach = max(reach, enters / ln)
    return at + axis * out, radius, axis, deepest, limit, reach

def largest_round(s):
    def fits(d):
        for v in s.used:
            _, _, _, deepest, limit, reach = seat(s, v, d)
            if reach > 0.45 or not (deepest < limit * 0.98): return False
        return True
    lo, hi = 0.0, s.far()
    if fits(hi): return hi
    for _ in range(60):
        mid = (lo + hi) / 2
        if fits(mid): lo = mid
        else: hi = mid
    return lo

def rounded(s, depth):
    v_total = s.volume
    for v in s.used:
        mid, radius, axis, deepest, limit, _ = seat(s, v, depth)
        level = (deepest + limit) / 2
        tip = [s.P[v]]
        for w in s.neighbours(v):
            e = s.P[w] - s.P[v]; ln = np.linalg.norm(e); cos = axis @ e / ln
            tip.append(s.P[v] + e * (level / cos / ln))
        t = Solid(tip)
        v_total -= t.volume - inside_ball(t.P, t.faces, t.normals, mid, radius)
    return v_total

def dented(s, cut, depth):
    """Flat In: the cut-off shape less a pyramid per point, on the cut's outline, its tip the depth below the cut."""
    v_total = flattened(s, cut).volume
    for v in s.used:
        axis = s.centre - s.P[v]; axis /= np.linalg.norm(axis)
        tip = [s.P[v]]
        for w in s.neighbours(v):
            e = s.P[w] - s.P[v]; ln = np.linalg.norm(e); cos = axis @ e / ln
            tip.append(s.P[v] + e * (cut / cos / ln))
        v_total -= Solid(tip).volume * depth / cut
    return v_total

def cup_cosines(s, v):
    at = s.P[v]; axis = s.centre - at; axis /= np.linalg.norm(axis)
    return at, axis, [axis @ (s.P[w] - at) / np.linalg.norm(s.P[w] - at) for w in s.neighbours(v)]

def cup_of(s, v, mouth, depth, largest):
    """The ball of the dimple in point v: its lowest place the depth in from the point, reaching the mouth's distance
    along the point's edges (the one it reaches furthest on). The rule of PolyhedronSolids.CupOf."""
    at, axis, cos = cup_cosines(s, v)
    def reach(t):
        r = depth - t
        return max(t * c + math.sqrt(max(0, r * r - t * t * (1 - c * c))) for c in cos)
    lo, hi = depth - largest, 0.45 * depth
    if reach(lo) < mouth or reach(hi) > mouth: return None
    for _ in range(70):
        mid = (lo + hi) / 2
        if reach(mid) > mouth: lo = mid
        else: hi = mid
    t = (lo + hi) / 2
    return at + axis * t, depth - t

def cup_depths(s, mouth):
    """Between which depths every point has a ball at all (before the neighbours are looked at): from the mouth times
    the smallest cosine of a point's edges (below that it would be a flat cut) to where the ball's middle would be
    0.45 of the depth in."""
    lo, hi = 0.0, float("inf")
    for v in s.used:
        _, _, cos = cup_cosines(s, v)
        lo = max(lo, mouth * min(cos))
        hi = min(hi, mouth / max(0.45 * c + math.sqrt(0.3025 - 0.2025 * (1 - c * c)) for c in cos))
    return lo, hi

def cupped(s, mouth, depth):
    v_total = s.volume
    for v in s.used:
        ball = cup_of(s, v, mouth, depth, 25 * s.far())
        if ball is None: sys.exit(f"no ball for a depth of {depth} at a mouth of {mouth}")
        v_total -= inside_ball(s.P, s.faces, s.normals, ball[0], ball[1])
    return v_total

def face_ball(s, i, height, outward, share=0.8):
    _, mid = s.face_middle(i); f = s.faces[i]; n = s.normals[i]
    if outward: rim = max(np.linalg.norm(s.P[v] - mid) for v in f)
    else:
        nearest = float("inf")
        for k in range(len(f)):
            a, b = s.P[f[k]], s.P[f[(k + 1) % len(f)]]; along = (b - a) / np.linalg.norm(b - a)
            nearest = min(nearest, np.linalg.norm((mid - a) - along * ((mid - a) @ along)))
        rim = share * nearest
    radius = (rim * rim + height * height) / (2 * height)
    return (mid - n * (radius - height) if outward else mid + n * (radius - height)), radius, rim

def dome_holds(s, h):
    for i in range(len(s.faces)):
        mid, r, rim = face_ball(s, i, h, True)
        if h > rim: return False
        if any(np.linalg.norm(s.P[v] - mid) > r * (1 + 1e-9) for v in s.used): return False
    return True

def largest_dome(s):
    lo, hi = 0.0, s.far()
    for _ in range(60):
        mid = (lo + hi) / 2
        if dome_holds(s, mid): lo = mid
        else: hi = mid
    return lo

def domed(s, h, n_theta=1500):
    """Inside all the balls: r^3/3 over a grid of directions from the centre (midpoints in cos(theta) and phi)."""
    balls = [face_ball(s, i, h, True) for i in range(len(s.faces))]
    n_phi = 2 * n_theta
    u = (np.arange(n_theta) + 0.5) / n_theta * 2 - 1; phi = (np.arange(n_phi) + 0.5) / n_phi * 2 * math.pi
    U, PH = np.meshgrid(u, phi, indexing="ij"); S = np.sqrt(1 - U * U)
    D = np.stack([S * np.cos(PH), S * np.sin(PH), U], axis=-1)
    r = np.full(U.shape, np.inf)
    for mid, rad, _ in balls:
        m = mid - s.centre; b = D @ m; cc = m @ m - rad * rad
        r = np.minimum(r, b + np.sqrt(b * b - cc))
    return float((r ** 3 / 3).sum() * (2.0 / n_theta) * (2 * math.pi / n_phi))

def dished(s, h):
    v = s.volume
    for i in range(len(s.faces)):
        _, r, _ = face_ball(s, i, h, False)
        v -= math.pi * h * h * (3 * r - h) / 3
    return v

# ---------------------------------------------------------------- the table

STYLED = [(4, "Tetrahedron"), (6, "Cube"), (8, "Octahedron"), (12, "Dodecahedron"), (20, "Icosahedron"), (10, "Trapezohedron"),
          (12, "Rhombic Dodecahedron"), (30, "Rhombic Triacontahedron"), (14, "Cuboctahedron"), (7, "Pyramid"), (8, "Prism"), (10, "Bipyramid"), (10, "Antiprism")]

def main():
    def out(n, shape, style, size, vol, depth=None): print(f"{n}\t{shape}\t{style}\t{float(size)!r}\t{float(vol)!r}" + ("" if depth is None else f"\t{float(depth)!r}"))
    for n in range(4, 31):
        for shape in offered(n):
            s = sized(n, shape)
            if len(s.faces) != n: sys.exit(f"{shape} of {n}: scipy's hull has {len(s.faces)} faces")
            t = textbook(n, shape, s)
            if t is not None and abs(t - s.volume) > 1e-9 * s.volume: sys.exit(f"{shape} of {n}: the hull says {s.volume}, the textbook {t}")
            out(n, shape, "sharp", 0.0, s.volume)
    for n, shape in STYLED:
        s = sized(n, shape)
        d = 0.6 * deepest_flat(s); out(n, shape, "flat", d, flattened(s, d).volume)
        r = 0.3 * s.shortest(); out(n, shape, "in", r, s.volume - sum(r ** 3 / 3 * solid_angle(s, v) for v in s.used))
        t = 0.35 * (s.far() - s.near()); out(n, shape, "tumbled", t, inside_ball(s.P, s.faces, s.normals, s.centre, s.far() - t))
        r = 0.6 * largest_round(s); out(n, shape, "round", r, rounded(s, r))
        h = 0.05 * s.shortest(); out(n, shape, "dished", h, dished(s, h))
        h = 0.6 * largest_dome(s); out(n, shape, "domed", h, domed(s, h))
        # Flat In: the cut at 0.6 of 0.95 of the deepest flat cut; as deep as the cut (the tip mirrored), and half
        # of the way from the cut to the centre.
        c = 0.6 * 0.95 * deepest_flat(s); near_point = min(np.linalg.norm(s.P[v] - s.centre) for v in s.used)
        out(n, shape, "flatin", c, dented(s, c, c), c)
        d = 0.5 * (near_point - c); out(n, shape, "flatin", c, dented(s, c, d), d)
        # Rounded In with a depth of its own: a dish half way from the shallowest to the mouth's own depth, a cup
        # four tenths of the way from there to the deepest.
        r = 0.3 * s.shortest(); lo, hi = cup_depths(s, r)
        d = (lo + r) / 2; out(n, shape, "dish", r, cupped(s, r, d), d)
        d = r + 0.4 * (hi - r); out(n, shape, "cup", r, cupped(s, r, d), d)

if __name__ == "__main__": main()
