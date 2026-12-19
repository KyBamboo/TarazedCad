# The 29.2 chamfer's shape, worked out without either kernel (BlendSurveyTests.TwoInsideChamfersMeetInAMitreAtAnUnpickedRim).
# python3 chamfer_mitre_29_2.py prints each piece; about 15 minutes on two cores. scipy and numpy.
# Body: ball R=12 at the origin joined with an upright cylinder of radius 4.5 (axis through CX,CY) from Z0 to Z1.
# Chamfer by 0.8 of the ball's face's edges (inside edges): at each end of the cylinder a Sphere/Plane arc (A) and
# a Sphere/Cylinder curve (B). A chamfer's cross-section (Rolling.cs): in the plane square to the edge at each of its
# points, the straight cut between the point of each face that is 0.8 (straight distance) from the edge's point.
# Pieces:
#   A alone: A's wedge carried on round its circle, kept where it lies inside the cylinder (flush with C).
#   B alone: B's wedge, kept where it lies on the cylinder's side of the plane (flush with P).
#   corner: where A's wedge carried on past the rim and B's carried on past the plane overlap (the mitre).
import math, sys
import numpy as np
from scipy.integrate import quad
from scipy.optimize import brentq

R = 12.0; RC = 4.5; L = 0.8
CX, CY = -1.6497068962313735, -5.0334204058318495
Z0, Z1 = -10.986899333441118, 11.013100666558882
EPS = 1e-12

# ---- A: the Sphere/Plane chamfer at a plane z = zp (zp < 0: the bottom; the top is the bottom mirrored)
def cone(zp):
    rho0 = math.sqrt(R * R - zp * zp)
    th0 = math.atan2(rho0, zp)            # polar angle from +z
    d = 2 * math.asin(L / (2 * R))
    th1 = th0 + d                          # down the ball, away from the plane
    rs, zs = R * math.sin(th1), R * math.cos(th1)
    # chamfer line in the meridian plane from (rho0+L, zp) to (rs, zs): rho = a + b z
    b = (rho0 + L - rs) / (zp - zs); a = rs - b * zs
    return rho0, rs, zs, a, b

def a_alone(zp, cx=CX, cy=CY):
    rho0, rs, zs, a, b = cone(zp)
    phi_c = math.atan2(cy, cx); half = math.asin(RC / math.hypot(cx, cy))
    def inner(psi):
        iv = disk_interval_c(psi, cx, cy)
        if iv is None: return 0.0
        r1, r2 = iv
        def f(z):
            lo = max(math.sqrt(max(R * R - z * z, 0.0)), r1); hi = min(a + b * z, r2)
            return (hi * hi - lo * lo) / 2 if hi > lo else 0.0
        # breakpoints in z where lo or hi switch
        pts = []
        for r in (r1, r2):
            if r < R:
                zz = -math.sqrt(R * R - r * r)
                if zs < zz < zp: pts.append(zz)
            zz = (r - a) / b
            if zs < zz < zp: pts.append(zz)
        return quad(f, zs, zp, points=sorted(pts) or None, epsabs=1e-14, epsrel=1e-12, limit=400)[0]
    return quad(inner, phi_c - half, phi_c + half, epsabs=1e-13, epsrel=1e-11, limit=800)[0]

# The cylinder about the ball's axis: along the ray at angle psi, rho in [r1, r2] is inside it (None: missed).
def disk_interval_c(psi, cx, cy):
    ux, uy = math.cos(psi), math.sin(psi)
    bb = ux * cx + uy * cy; c = cx * cx + cy * cy - RC * RC
    disc = bb * bb - c
    if disc <= 0: return None
    s = math.sqrt(disc); return (bb - s, bb + s)

# ---- B: the Sphere/Cylinder chamfer, swept along the cut (the bottom loop of the full cylinder through the ball;
# the top loop is the bottom one mirrored). The cut, by the cylinder's angle phi:
def V(x, y, z): return np.array([x, y, z], dtype=float)
def cut(phi):
    x, y = CX + RC * math.cos(phi), CY + RC * math.sin(phi)
    return V(x, y, -math.sqrt(R * R - x * x - y * y))
def cut_d(phi, h=1e-5):
    return (cut(phi + h) - cut(phi - h)) / (2 * h)
def tangent(phi):
    d = cut_d(phi); return d / np.linalg.norm(d)
def tangent_d(phi, h=1e-5):
    return (tangent(phi + h) - tangent(phi - h)) / (2 * h)

def cyl_r(p): return math.hypot(p[0] - CX, p[1] - CY)

def sides(phi):
    """The cross-section at the cut's point: (c, T, Spt, Cpt)."""
    c = cut(phi); T = tangent(phi)
    # the ball's circle in the plane square to the cut at c
    m = (c @ T) * T; v = c - m; rs = math.sqrt(v @ v)
    beta = 2 * math.asin(L / (2 * rs))
    w = np.cross(T, v)
    cands = [m + v * math.cos(beta) + w * s * math.sin(beta) for s in (1, -1)]
    spt = max(cands, key=cyl_r)          # the one away from the cylinder (the ball's face beside the cut)
    # the cylinder in that plane: Newton in (angle, height) from a guess along the cylinder, square to the cut
    nc = V(c[0] - CX, c[1] - CY, 0.0) / RC
    d = np.cross(T, nc); d /= np.linalg.norm(d)
    roots = []
    for sg in (1, -1):
        g = c + sg * L * d
        p2, h = math.atan2(g[1] - CY, g[0] - CX), g[2]
        for it in range(60):
            P = V(CX + RC * math.cos(p2), CY + RC * math.sin(p2), h)
            dP = V(-RC * math.sin(p2), RC * math.cos(p2), 0.0); dH = V(0.0, 0.0, 1.0)
            F = np.array([T @ (P - c), (P - c) @ (P - c) - L * L])
            J = np.array([[T @ dP, T @ dH], [2 * (P - c) @ dP, 2 * (P - c) @ dH]])
            step = np.linalg.solve(J, F)
            p2 -= step[0]; h -= step[1]
            if abs(step[0]) < 1e-16 and abs(step[1]) < 1e-15: break
        roots.append(V(CX + RC * math.cos(p2), CY + RC * math.sin(p2), h))
    cpt = max(roots, key=lambda p: p @ p)   # the one outside the ball (the cylinder's face beside the cut)
    return c, T, spt, cpt

def section_volume(phi_a, phi_b, keep, extra_alpha=0.0, pieces=8):
    """Volume of the union of the cross-sections between phi_a and phi_b, of the part where keep(c, u, t-interval)
    says; keep returns a list of t-intervals to keep along the ray c + t u."""
    def per_phi(phi):
        c, T, spt, cpt = sides(phi)
        dT = tangent_d(phi); speed = np.linalg.norm(cut_d(phi))
        e1 = (spt - c); e1 = e1 - (e1 @ T) * T; e1 /= np.linalg.norm(e1)
        e2 = np.cross(T, e1)
        def ang(p): q = p - c; return math.atan2(q @ e2, q @ e1)
        a_s, a_c = ang(spt), ang(cpt)
        lo, hi = min(a_s, a_c), max(a_s, a_c)
        # the chord's line: points q with n.(q - spt) on c's side
        n = np.cross(T, cpt - spt); side_c = n @ (c - spt)
        def per_alpha(al):
            u = e1 * math.cos(al) + e2 * math.sin(al)
            ivs = [(0.0, math.inf)]
            def cut_iv(ivs, lo_, hi_): return [(max(a, lo_), min(b, hi_)) for a, b in ivs if max(a, lo_) < min(b, hi_)]
            # on c's side of the chord
            nu = n @ u
            if nu * side_c < 0: ivs = cut_iv(ivs, 0, -side_c / nu)
            else: return 0.0
            # outside the ball: t (t + 2 c.u) >= 0
            cu = c @ u
            if cu < 0: ivs = cut_iv(ivs, -2 * cu, math.inf)
            # outside the cylinder: (dx + t ux)^2 + (dy + t uy)^2 >= RC^2, with dx^2 + dy^2 = RC^2
            dx, dy = c[0] - CX, c[1] - CY; qa = u[0] ** 2 + u[1] ** 2; qb = 2 * (dx * u[0] + dy * u[1])
            if qa > 0 and qb < 0: ivs = cut_iv(ivs, -qb / qa, math.inf)
            ivs = keep(c, u, ivs)
            # the sweep's measure: |c'| - q.T' with q = t u (T' per unit phi)
            tu = u @ dT
            return sum(speed * (b * b - a * a) / 2 - tu * (b ** 3 - a ** 3) / 3 for a, b in ivs)
        k = 24; g = [lo + (hi - lo) * i / k for i in range(k + 1)]
        return sum(quad(per_alpha, g[i], g[i + 1], epsabs=1e-15, epsrel=1e-13, limit=200)[0] for i in range(k))
    k = pieces; g = [phi_a + (phi_b - phi_a) * i / k for i in range(k + 1)]
    return per_phi, sum(quad(per_phi, g[i], g[i + 1], epsabs=1e-14, epsrel=1e-12, limit=200)[0] for i in range(k))

def keep_above(zp):
    def keep(c, u, ivs):
        out = []
        for a, b in ivs:
            if abs(u[2]) < 1e-15:
                if c[2] >= zp: out.append((a, b))
                continue
            t0 = (zp - c[2]) / u[2]
            if u[2] > 0: a = max(a, t0)
            else: b = min(b, t0)
            if a < b: out.append((a, b))
        return out
    return keep

def phi_at_plane(zp):
    """The cut's two angles where it crosses z = zp (the corners), round the cylinder's far side."""
    f = lambda p: cut(p)[2] - zp
    far = math.atan2(CY, CX)   # the cylinder's side away from the ball's axis: the cut is highest there
    g = [far + k * 0.01 for k in range(-400, 401)]
    out = []
    for p, q in zip(g, g[1:]):
        if f(p) * f(q) < 0: out.append(brentq(f, p, q, xtol=1e-15))
    return out

def keep_corner(zp):
    """Below the plane and inside A's cone: where A's wedge carried on past the rim overlaps B's (the mitre's piece)."""
    rho0, rs, zs, a, b = cone(zp)
    def keep(c, u, ivs):
        out = []
        for lo, hi in ivs:
            # below the plane
            if abs(u[2]) < 1e-15:
                if c[2] > zp: continue
            else:
                t0 = (zp - c[2]) / u[2]
                if u[2] > 0: hi = min(hi, t0)
                else: lo = max(lo, t0)
            if not lo < hi: continue
            # a + b z >= 0
            k0, k1 = a + b * c[2], b * u[2]
            if abs(k1) < 1e-15:
                if k0 < 0: continue
            else:
                t1 = -k0 / k1
                if k1 > 0: lo = max(lo, t1)
                else: hi = min(hi, t1)
            if not lo < hi: continue
            # rho^2 <= (a + b z)^2: q2 t^2 + q1 t + q0 <= 0
            q2 = u[0] ** 2 + u[1] ** 2 - k1 * k1
            q1 = 2 * (c[0] * u[0] + c[1] * u[1]) - 2 * k0 * k1
            q0 = c[0] ** 2 + c[1] ** 2 - k0 * k0
            pieces = []
            if abs(q2) < 1e-15:
                if abs(q1) < 1e-15:
                    if q0 <= 0: pieces = [(lo, hi)]
                else:
                    tr = -q0 / q1
                    pieces = [(lo, min(hi, tr))] if q1 > 0 else [(max(lo, tr), hi)]
            else:
                disc = q1 * q1 - 4 * q2 * q0
                if disc < 0:
                    if q2 < 0: pieces = [(lo, hi)]
                else:
                    sd = math.sqrt(disc); r1, r2 = sorted(((-q1 - sd) / (2 * q2), (-q1 + sd) / (2 * q2)))
                    if q2 > 0: pieces = [(max(lo, r1), min(hi, r2))]
                    else: pieces = [(lo, min(hi, r1)), (max(lo, r2), hi)]
            out += [(x, y) for x, y in pieces if x < y]
        return out
    return keep

def corner_volume(zp, pc, half=0.3, pieces=12):
    return section_volume(pc - half, pc + half, keep_corner(zp), pieces=pieces)[1]

if __name__ == "__main__":
    import warnings; warnings.filterwarnings("ignore")
    total = 0.0
    for zp, name in ((Z0, "bottom"), (-Z1, "top")):
        a = a_alone(zp); total += a
        print(f"A alone, {name}: {a:.10f}", flush=True)
        pa, pb = phi_at_plane(zp)
        b = section_volume(pa, pb, keep_above(zp), pieces=16)[1] + section_volume(pa - 0.3, pa, keep_above(zp), pieces=4)[1] + section_volume(pb, pb + 0.3, keep_above(zp), pieces=4)[1]
        total += b
        print(f"B alone, {name}: {b:.10f}", flush=True)
        for pc in (pa, pb):
            c = corner_volume(zp, pc); total += c
            print(f"corner, {name}, at {pc:.6f}: {c:.10f}", flush=True)
    print(f"added in all: {total:.10f}")
