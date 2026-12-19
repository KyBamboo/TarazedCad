"""Figures for KindOneTests, worked out without a kernel.

A round is "what a ball leaves": along a circle between a cylinder and a flat face square to its axis the round's
strip is a ring whose cross-section is the corner square of side r less a quarter disc of radius r. Where a part
joined on covers some of the faces, the rule is: the strip made as if the faces were whole, the part left as it
is. So what the round adds (an inside edge) or takes (an outside edge) is the strip's volume outside the part.
For a ball joined on that is integrated here: for each place (angle, distance from the axis) the strip's height
there is cut short by the ball's sphere, and the heights are summed by Gauss-Legendre panels, fine enough that
halving them changes the eighth figure. For a collar it has a formula, and the same sum is run beside it.

The shapes (all rounded by 0.8):
 1. Inside edge. A post of radius 10 with a square groove (floor at radius 8, from z = -1.2 to 1.2) and a ball of
    radius 10 about (6, 0, 8.8) joined on, which dips into the groove from above: within 28 degrees of the x axis
    it covers the floor where the round of the groove's lower root would touch it, down to 0.2 mm from the root;
    the root itself it never covers. The lower root rounded.
 2. Outside edge. A post of radius 10 with its top at z = 15, and a collar of radius 12 round it up to z = 14.5:
    half a millimetre of the post's side shows, all the way round. The top rim rounded. Formula: the ring above
    z = 14.5, pi * [14.72 h - 18.4 S + (0.8^3 - 0.3^3)/3] with h = 0.5 and S the area under the arc from 0.3 to 0.8.
 3. Outside edge. The same post with a ball of radius sqrt(39.04) about (14, 0, 10) joined onto its side: at the
    x axis it comes up to 0.2 mm below the rim; the rim itself it never covers. The top rim rounded.
Two more, where the ball covers the edge itself as well, so that the round ends in the ball (these the kernel made
before, by rolling alone; they are here to hold the sum to the kernel and the kernel to the sum):
 4. Inside edge. Shape 1 with a ball of radius sqrt(109): it covers the lower root within 18.6 degrees.
 5. Outside edge. The post through a ball of radius sqrt(261) about (5.66, 0, 0): it covers the rim within 32 degrees.
"""
import numpy as np

def gauss(n):
    x, w = np.polynomial.legendre.leggauss(n)
    return 0.5 * (x + 1), 0.5 * w

def panels(a, b, count, order=6):
    x, w = gauss(order)
    edges = np.linspace(a, b, count + 1)
    h = np.diff(edges)
    return (edges[:-1, None] + h[:, None] * x[None, :]).ravel(), (h[:, None] * w[None, :]).ravel()

def root(ball, c, nr, nphi, rad=0.8, R0=8.0, zw=-1.2):
    """The ring a round adds at the foot of a wall (floor a cylinder of radius R0, wall flat at zw), outside a ball."""
    c = np.array(c)
    r, wr = panels(R0, R0 + rad, nr)
    top = (zw + rad) - np.sqrt(np.maximum(rad * rad - (r - (R0 + rad)) ** 2, 0))    # the round's arc above the wall
    phi, wp = panels(0, np.pi, nphi)                                                # (the other half by symmetry)
    total = 0.0
    for p, w in zip(phi, wp):
        d2 = (r * np.cos(p) - c[0]) ** 2 + (r * np.sin(p) - c[1]) ** 2
        inside = d2 < ball * ball
        half = np.sqrt(np.maximum(ball * ball - d2, 0))
        lo = np.where(inside, c[2] - half, np.inf); hi = np.where(inside, c[2] + half, -np.inf)
        covered = np.clip(np.minimum(top, hi) - np.maximum(zw, lo), 0, None)
        total += w * np.sum(wr * ((top - zw) - covered) * r)
    whole = 2 * np.pi * (rad * rad * (R0 + rad / 2) - (np.pi / 4 * rad * rad) * ((R0 + rad) - 4 * rad / (3 * np.pi)))
    return 2 * total, whole

def rim(ball, c, nr, nphi, rad=0.8, R0=10.0, zt=15.0, below=None):
    """The ring a round takes off a rim (side a cylinder of radius R0, top flat at zt), outside a ball, or above a level."""
    r, wr = panels(R0 - rad, R0, nr)
    bottom = (zt - rad) + np.sqrt(np.maximum(rad * rad - (r - (R0 - rad)) ** 2, 0))   # the round's arc: the strip is above it
    phi, wp = panels(0, np.pi, nphi)
    total = 0.0
    for p, w in zip(phi, wp):
        if below is not None:
            covered = np.clip(below - bottom, 0, None)
        else:
            d2 = (r * np.cos(p) - c[0]) ** 2 + (r * np.sin(p) - c[1]) ** 2
            inside = d2 < ball * ball
            half = np.sqrt(np.maximum(ball * ball - d2, 0))
            lo = np.where(inside, c[2] - half, np.inf); hi = np.where(inside, c[2] + half, -np.inf)
            covered = np.clip(np.minimum(zt, hi) - np.maximum(bottom, lo), 0, None)
        total += w * np.sum(wr * ((zt - bottom) - covered) * r)
    whole = 2 * np.pi * (rad * rad * (R0 - rad / 2) - (np.pi / 4 * rad * rad) * ((R0 - rad) + 4 * rad / (3 * np.pi)))
    return 2 * total, whole

def collar(rad=0.8, R0=10.0, gap=0.5):
    """Formula: the ring of the rim's round above the collar's top, which is 'gap' below the rim."""
    a, lo = rad, rad - gap
    under = lambda h: 0.5 * (h * np.sqrt(a * a - h * h) + a * a * np.arcsin(h / a))   # area under the arc, from 0
    S = under(a) - under(lo)
    Ri = R0 - rad
    # for each height h above the arc's centre: pi (R0^2 - (Ri + s)^2), s = sqrt(a^2 - h^2)
    return np.pi * ((R0 * R0 - Ri * Ri - a * a) * (a - lo) - 2 * Ri * S + (a ** 3 - lo ** 3) / 3)

if __name__ == "__main__":
    shapes = (
        ("1 (inside edge: the groove's root, the ball over the floor only)", lambda n, m: root(10.0, (6.0, 0.0, 8.8), n, m)),
        ("3 (outside edge: the top rim, the ball on the side only)", lambda n, m: rim(np.sqrt(39.04), (14.0, 0.0, 10.0), n, m)),
        ("4 (inside edge: the groove's root, ending in the ball)", lambda n, m: root(np.sqrt(109.0), (6.0, 0.0, 8.8), n, m)),
        ("5 (outside edge: the top rim, ending in the ball)", lambda n, m: rim(np.sqrt(261.0), (5.66, 0.0, 0.0), n, m)),
    )
    for name, f in shapes:
        a, whole = f(1500, 3000)
        b, _ = f(3000, 6000)
        print(f"shape {name}: the whole ring {whole:.9f}; outside the ball {b:.9f} (coarser {a:.9f}, apart {abs(a - b):.2e})")
    a, whole = rim(0, None, 3000, 8, below=14.5)
    print(f"shape 2 (outside edge: the top rim above a collar): the whole ring {whole:.9f}; above the collar by the formula {collar():.9f}, by the sum {a:.9f}")
