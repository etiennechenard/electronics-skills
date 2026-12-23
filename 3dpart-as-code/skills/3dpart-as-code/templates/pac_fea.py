"""pac_fea: solves strength cases (linear elastic, NGSolve) for fea.cs.

    python pac_fea.py --cases cases.json --out results.json --threads 6

The one part of the strength check that has to be Python: NGSolve has no
other interface. It measures and never judges: limits and verdicts are in
fea.cs, which writes the cases and reads the results. It runs in its own
environment, because NGSolve brings its own OpenCascade, which must not meet
build123d's.

`at` is a point on a face, or in a hole for its wall. Lengths are mm,
stresses MPa. The part is solved on finer and finer meshes until the figures
stop changing; one that never did has `settled` false. Buckling is the factor
on the whole load at which a perfect part bows sideways, null if there is
none up to `buckling_to`.

`limits` gives for a figure the range in which its exact value matters. One
that is below or above it on three meshes running counts as settled. One
without a range is given as it is.

`read` lists points where the plain von Mises stress is wanted as well, as if
the plastic there were solid and equally strong every way.

A rigid hold's rim and a sharp inside corner have no finite stress to settle
on. `read_at` leaves out everything nearer than that to one, or to any tight
inside curve: printed plastic breaks by the stress a small distance in (the
point method of the theory of critical distances).

`print` makes the part a print: `up`, the depth of its `wall` and `skin`,
`core`, the infill's stiffness as a share of solid plastic, and `strut`, the
stress in its struts as a share of what solid plastic would feel there; `bead`
is how wide the nozzle lays the plastic. `weak` is how many times weaker the
plastic is between layers than along them.
"""

import argparse
import faulthandler
import json
import os
import pathlib
import sys
import time

import numpy as np
from netgen.libngpy._meshing import NgException
from netgen.occ import OCCGeometry, Vertex, gp_Pnt
from ngsolve import (BND, CF, TET, VOL, BilinearForm, Det, Grad, GridFunction, Id,
                     IfPos, InnerProduct, IntegrationRule, Integrate, L2, LinearForm, Mesh,
                     SetNumThreads, Sym, TaskManager, Trace,
                     VectorH1, ds, dx, specialcf, x, y, z)
from ngsolve.comp import IntegrationRuleSpace
from scipy.sparse import csr_matrix
from scipy.sparse.linalg import ArpackNoConvergence, LinearOperator, eigsh
from scipy.spatial import cKDTree

ROUNDS = 6            # meshes at most
MAX_DOF = 600_000     # unknowns at most: about 4 GB of memory
# change from one mesh to the next, twice running; a stress with no finite value climbs
# by 20% or more. In a print movement is slow to settle (the skins slide on the infill,
# which takes a fine mesh all over) and hangs on a stiffness nobody knows to 10%
SETTLED = {"peak": 0.05, "move": 0.1, "buckling": 0.05}
CHECK = IntegrationRule(TET, 4)   # where an element is checked for folding
MESH_SECONDS = 60     # a mesh that takes longer is taken for hung
NO_MESH = 3           # exit code
TOUCH = 1e-4          # mm: a point this close is on the face
SAMPLES = 4           # order of the points that tell wall from infill, 46 to an element; with 24 the stress jumps about
SHARP = 20            # degrees: two faces that meet inwards by more make a corner
TIGHT = 8             # an inside curve counts as a notch up to this many reading distances of radius


class FeaError(Exception):
    pass


# ---------------------------------------------------------------- the model


def pick(shape, at, what):
    """The faces `at` means: the one it lies on, else (a point in a hole) the
    nearest, with any others exactly as near."""
    v = Vertex(gp_Pnt(*at))
    d = np.array([f.Distance(v) for f in shape.faces])
    lo, hi = shape.bounding_box
    size = max(h - l for l, h in zip(lo, hi))
    near = d.min()
    if near > size / 4:
        raise FeaError(f"{what} at {tuple(at)}: no face near it (closest is {near:.1f} mm away)")
    hits = np.flatnonzero(d <= near + TOUCH)
    if near <= TOUCH and len(hits) > 1:
        raise FeaError(f"{what} at {tuple(at)}: on an edge between {len(hits)} faces, move it onto one")
    return [int(i) for i in hits]


def describe(shape, faces):
    lo = np.min([tuple(shape.faces[i].bounding_box[0]) for i in faces], axis=0)
    hi = np.max([tuple(shape.faces[i].bounding_box[1]) for i in faces], axis=0)
    return {"area": round(sum(shape.faces[i].mass for i in faces), 2),
            "lo": [round(float(c), 2) for c in lo], "hi": [round(float(c), 2) for c in hi]}


def check_held(case, points):
    """Refuse a part that could still slide or turn as a whole."""
    rows = []
    for hold, pts in points:
        c = pts - np.mean(np.concatenate([p for _, p in points]), axis=0)
        scale = max(np.abs(c).max(), 1.0)
        for i, axis in enumerate("xyz"):
            if axis not in hold.get("axes", "xyz"):
                continue
            for p in c / scale:
                e = np.eye(3)[i]
                rows.append(np.concatenate([e, np.cross(p, e)]))
    if not rows or np.linalg.matrix_rank(np.array(rows), tol=1e-3) < 6:
        raise FeaError(f"case '{case['name']}': the holds leave the part free to slide or turn")


def curve(mesh):
    """Bend the elements to the part's round faces, all but those that would
    fold over: around a small radius Netgen's own curving turns some inside
    out, and what is computed there is nonsense."""
    mesh.UnsetDeformation()
    mesh.Curve(2)
    V = VectorH1(mesh, order=2)
    bent = GridFunction(V)
    bent.Set(CF((x, y, z)))
    mesh.Curve(1)
    c = bent.vec.FV().NumPy().reshape(3, -1)
    one = V.components[0]
    c[:, [one.GetDofNrs(v)[0] for v in mesh.vertices]] = 0          # corners stay
    # what is left is how far each edge bends; the rows are elements, six edges each
    of = np.array([[one.GetDofNrs(e)[0] for e in el.edges] for el in mesh.Elements(VOL)])
    mesh.SetDeformation(bent)
    size = Det(specialcf.JacobianMatrix(3))
    while True:
        d = size(mesh.MapToAllElements(CHECK, VOL)).reshape(mesh.ne, -1)
        folded = d.min(axis=1) < 0.2 * d.max(axis=1)
        flat = np.unique(of[folded])
        if not c[:, flat].any():
            return
        c[:, flat] = 0


def within(mesh, q):
    """The mesh point at `q`. NGSolve looks it up in the straight mesh, so what
    the bent one moves it by is taken off."""
    g = np.array(q, float)
    for _ in range(8):
        at = mesh(*g)
        g += np.array(q) - CF((x, y, z))(at)
    return mesh(*g)


# ------------------------------------------------------- walls, skin, infill


def skin_samples(mesh, spacing):
    """Points all over the surface, about `spacing` apart, and the outward
    normal at each: every surface triangle, curved ones included, cut into
    enough small ones."""
    six = IntegrationRule([(0, 0, 0), (1, 0, 0), (0, 1, 0), (.5, 0, 0), (0, .5, 0), (.5, .5, 0)], [1 / 12] * 6)
    where = mesh.MapToAllElements(six, BND)
    nodes = CF((x, y, z))(where).reshape(-1, 6, 3)
    out = specialcf.normal(3)(where).reshape(-1, 6, 3)[:, 0]
    a, b, c = nodes[:, 0], nodes[:, 1], nodes[:, 2]
    longest = np.max([np.linalg.norm(p - q, axis=1) for p, q in ((a, b), (b, c), (c, a))], axis=0)
    cuts = np.maximum(1, np.ceil(longest / spacing)).astype(int)
    points, normals = [], []
    for n in np.unique(cuts):
        here = nodes[cuts == n]
        i, j = np.meshgrid(np.arange(n), np.arange(n), indexing="ij")
        up, down = (i + j < n), (i + j < n - 1)
        s = np.concatenate([i[up] + 1 / 3, i[down] + 2 / 3]) / n
        t = np.concatenate([j[up] + 1 / 3, j[down] + 2 / 3]) / n
        r = 1 - s - t
        zero = np.zeros_like(s)
        shape = np.stack([r * (2 * r - 1), s * (2 * s - 1), t * (2 * t - 1), 4 * r * s, 4 * r * t, 4 * s * t])
        ds_ = np.stack([1 - 4 * r, 4 * s - 1, zero, 4 * (r - s), -4 * t, 4 * t])
        dt_ = np.stack([1 - 4 * r, zero, 4 * t - 1, -4 * s, 4 * (r - t), 4 * s])
        points.append(np.einsum("qp,eqk->epk", shape, here).reshape(-1, 3))
        nrm = np.cross(np.einsum("qp,eqk->epk", ds_, here), np.einsum("qp,eqk->epk", dt_, here))
        flip = np.sign(np.einsum("epk,ek->ep", nrm, out[cuts == n]))[..., None]
        normals.append((flip * nrm / np.linalg.norm(nrm, axis=2, keepdims=True)).reshape(-1, 3))
    return np.concatenate(points), np.concatenate(normals)


def solid(points, mesh, plan):
    """Whether a print is solid at each point, rather than infill. A wall is as deep
    as the slicer makes it across a layer, the skin along the print direction:
    on a slope each counts for its part."""
    up, wall, skin = np.array(plan["up"], float), plan["wall"], plan["skin"]
    deep = max(wall, skin)
    spacing = 0.6 * min(wall, skin)
    at, normal = skin_samples(mesh, spacing)
    c = np.abs(normal @ up)
    depth = np.maximum(wall * np.sqrt(np.maximum(0, 1 - c * c)), skin * c)
    yes = np.zeros(len(points), bool)
    far, near = cKDTree(at).query(points, k=6, distance_upper_bound=float(np.hypot(deep, spacing)), workers=-1)
    for k in range(6):
        ok = np.flatnonzero(np.isfinite(far[:, k]))
        s = near[ok, k]
        yes[ok] |= np.abs(((points[ok] - at[s]) * normal[s]).sum(axis=1)) <= depth[s]
    return yes


# ------------------------------------------------------------ sharp places


def notches(mesh, problem, gap, sharp=False):
    """Points, `gap` apart, along every line where the surface turns inwards
    (a sharp corner, a small fillet, the wall of a small hole) and around
    every held face. A hold in one direction (a symmetry plane) lets its face
    shrink and stretch, so it counts for nothing here. `sharp`: only the places
    where a stress has no finite value, the corners and the held rims."""
    where = mesh.MapToAllElements(IntegrationRule([(1 / 3, 1 / 3, 0)], [.5]), BND)
    middle, normal = CF((x, y, z))(where).reshape(-1, 3), specialcf.normal(3)(where).reshape(-1, 3)
    held = {problem.names[i] for h, faces in problem.hold if len(h.get("axes", "xyz")) > 1 for i in faces}
    sides, inside = {}, {}
    for number, el in enumerate(mesh.Elements(BND)):
        for e in el.edges:
            sides.setdefault(e.nr, []).append(number)
            inside[e.nr] = inside.get(e.nr, 0) + (el.mat in held)
    pairs = [(nr, *s) for nr, s in sides.items() if len(s) == 2]
    nr, p, q = np.array(pairs).T
    over = middle[q] - middle[p]
    rises = (normal[p] * over).sum(axis=1) > 0              # the next triangle stands over this one
    turn = np.arccos(np.clip((normal[p] * normal[q]).sum(axis=1), -1, 1))
    tight = turn > (np.radians(SHARP) if sharp else np.linalg.norm(over, axis=1) / (TIGHT * problem.read_at))
    if sharp:
        face = np.array([el.index for el in mesh.Elements(BND)])
        tight &= face[p] != face[q]
    marked = set(nr[rises & tight & (turn > np.radians(1))].tolist()) | {k for k, n in inside.items() if n == 1}
    out = []
    for k in marked:
        a, b = (np.array(mesh[v].point) for v in mesh.edges[k].vertices)
        n = max(1, int(np.ceil(np.linalg.norm(b - a) / gap)))
        out.append(a + np.linspace(0, 1, n + 1)[:, None] * (b - a))
    return np.concatenate(out) if out else np.zeros((0, 3))


# --------------------------------------------------------------- the solver


class Problem:
    def __init__(self, case, folder):
        self.case = case
        self.shape = OCCGeometry(str(folder / case["step"])).shape
        if len(self.shape.solids) != 1:
            raise FeaError(f"{case['step']}: {len(self.shape.solids)} solids, a case needs one")
        n = len(self.shape.faces)
        self.names = [f"f{i}" for i in range(n)]
        for f, name in zip(self.shape.faces, self.names):
            f.name = name
        self.hold = [(h, pick(self.shape, h["at"], "hold")) for h in case["hold"]]
        self.push = [(p, pick(self.shape, p["at"], "push")) for p in case["push"]]
        volume, area = self.shape.mass, sum(f.mass for f in self.shape.faces)
        self.thickness = 2 * volume / area       # a plate's own thickness, a bar's half
        lo, hi = self.shape.bounding_box
        self.size = float(np.linalg.norm([h - l for l, h in zip(lo, hi)]))
        m = case["material"]
        self.e, self.nu = m["e"], m["nu"]
        self.weak = m.get("weak", 1)             # in-plane strength over the strength between layers
        self.print = case.get("print")           # None: solid, the same in every direction
        self.read_at = case.get("read_at", 0)

    def region(self, mesh, faces):
        return mesh.Boundaries("|".join(self.names[i] for i in faces))

    def mesh(self, fine):
        """As coarse as it can be, refine() adds what counts. When netgen
        cannot, its memory is no longer sound: stop at once, and let fea.cs
        start again with a finer mesh."""
        # netgen can also hang; this ends the process from outside Python
        faulthandler.dump_traceback_later(MESH_SECONDS, exit=True)
        try:
            mesh = Mesh(OCCGeometry(self.shape).GenerateMesh(
                maxh=min(2 * self.thickness, self.size / 8) / fine, grading=0.7 / fine ** 0.5,
                curvaturesafety=fine, segmentsperedge=0.5 * fine))
            curve(mesh)
            if abs(Integrate(CF(1), mesh) / self.shape.mass - 1) < 0.05:
                faulthandler.cancel_dump_traceback_later()
                return mesh
        except NgException:
            pass
        sys.stdout.flush()
        os._exit(NO_MESH)

    def stress(self, u):
        mu = self.e / 2 / (1 + self.nu)
        lam = self.e * self.nu / (1 + self.nu) / (1 - 2 * self.nu)
        eps = Sym(Grad(u))
        return 2 * mu * eps + lam * Trace(eps) * Id(3)

    def share(self, mesh):
        """The stiffness at every point as a share of solid material, the
        volume measure that sees it (points enough to feel a wall that is
        thinner than an element), and its mean in every element."""
        if self.print is None:
            return CF(1), dx, np.ones(mesh.ne)
        S = IntegrationRuleSpace(mesh, order=SAMPLES)
        rules = S.GetIntegrationRules()
        points = CF((x, y, z))(mesh.MapToAllElements(rules[TET], VOL)).reshape(-1, 3)
        values = np.where(solid(points, mesh, self.print), 1.0, self.print["core"])
        share = GridFunction(S)
        share.vec.FV().NumPy()[:] = values
        return share, dx(intrules=rules), np.average(values.reshape(mesh.ne, -1), axis=1, weights=rules[TET].weights)

    def traction(self, mesh, push, faces):
        """The push as a load per area on its faces."""
        where = self.region(mesh, faces)
        area = Integrate(CF(1), mesh, BND, definedon=where)
        if "newtons" in push:
            return CF(tuple(c / area for c in push["newtons"])), where
        if "pressure" in push:
            return -push["pressure"] * specialcf.normal(3), where
        c = [Integrate(q, mesh, BND, definedon=where) / area for q in (x, y, z)]
        r = CF((x - c[0], y - c[1], z - c[2]))
        # traction w x r: the w whose moment is the torque asked for
        rr = np.array(Integrate(CF(tuple(r[i] * r[j] for i in range(3) for j in range(3))),
                                mesh, BND, definedon=where)).reshape(3, 3)
        w = np.linalg.solve(np.trace(rr) * np.eye(3) - rr, np.array(push["torque"], float))
        return CF((w[1] * r[2] - w[2] * r[1], w[2] * r[0] - w[0] * r[2], w[0] * r[1] - w[1] * r[0])), where

    def check_pushes(self, mesh):
        """Refuse a push that only presses against what holds its face: the
        part would not feel it, and seem to bear anything."""
        for push, faces in self.push:
            t, where = self.traction(mesh, push, faces)
            total = felt = 0
            for i, axis in enumerate("xyz"):
                held = {f for h, fs in self.hold if axis in h.get("axes", "xyz") for f in fs}
                for f in faces:
                    size = Integrate(IfPos(t[i], t[i], -t[i]), mesh, BND, definedon=self.region(mesh, [f]))
                    total += size
                    felt += 0 if f in held else size
            if felt < 0.01 * total:
                raise FeaError(f"case '{self.case['name']}': the push at {tuple(push['at'])} is on a held face")

    def solve(self, mesh):
        blocked = {a: "|".join(self.names[i] for h, fs in self.hold if a in h.get("axes", "xyz") for i in fs)
                   for a in "xyz"}
        V = VectorH1(mesh, order=2, dirichletx=blocked["x"], dirichlety=blocked["y"], dirichletz=blocked["z"])
        u, v = V.TnT()
        a = BilinearForm(V, symmetric=False)
        share, volume, mean = self.share(mesh)
        a += share * InnerProduct(self.stress(u), Sym(Grad(v))) * volume
        a.Assemble()
        f = LinearForm(V)
        for push, faces in self.push:
            t, where = self.traction(mesh, push, faces)
            f += t * v * ds(definedon=where)
        f.Assemble()
        w = GridFunction(V)
        inv = a.mat.Inverse(V.FreeDofs(), inverse="sparsecholesky")
        w.vec.data = inv * f.vec
        return V, a, inv, w, mean

    def buckling(self, V, a, inv, w, mean, far):
        """The smallest factor on the load at which the part bows, infinite
        beyond `far`: 1/m for the largest m of -G q = m K q, G the stiffness
        the stress adds or takes away. A part that cannot buckle has nothing
        but m near 0, endlessly many; adding c K sets the scale on which they
        are all alike, so the search ends there too."""
        c = 1 / far
        u, v = V.TnT()
        g = BilinearForm(V, symmetric=False)
        # each element's mean will do, and NGSolve's own few points must: near the
        # corners of a strongly curved element there are stresses that are not real
        share = GridFunction(L2(V.mesh, order=0))
        share.vec.FV().NumPy()[:] = mean
        g += share * InnerProduct(Grad(u) * self.stress(w), Grad(v)) * dx
        g.Assemble()
        free = np.flatnonzero(np.array(list(V.FreeDofs()), bool))

        def sparse(mat):
            vals, cols, rows = mat.CSR()
            m = csr_matrix((np.array(vals), np.array(cols), np.array(rows)), shape=(V.ndof, V.ndof))
            return m[free][:, free]

        rhs, sol = w.vec.CreateVector(), w.vec.CreateVector()

        def solve(b):
            rhs.FV().NumPy()[:] = 0
            rhs.FV().NumPy()[free] = b.ravel()
            sol.data = inv * rhs
            return sol.FV().NumPy()[free].copy()

        n, k = len(free), sparse(a.mat)
        try:
            m = eigsh(c * k - sparse(g.mat), k=1, M=k, Minv=LinearOperator((n, n), solve, dtype=float),
                      which="LA", tol=1e-3, maxiter=60, v0=np.random.default_rng(1).standard_normal(n),
                      return_eigenvectors=False)[0] - c
        except ArpackNoConvergence:
            return None
        return float(1 / m) if m > c else float("inf")

# A quadratic element's stress is most accurate at these four inner points;
# TO_CORNERS carries the linear field through them out to the corners.
_IN, _OUT = 0.5854101966249685, 0.1381966011250105
INNER = IntegrationRule([(_OUT, _OUT, _OUT), (_IN, _OUT, _OUT), (_OUT, _IN, _OUT), (_OUT, _OUT, _IN)], [1 / 24] * 4)
CORNERS = IntegrationRule([(0, 0, 0), (1, 0, 0), (0, 1, 0), (0, 0, 1)], [1 / 24] * 4)
TO_CORNERS = np.linalg.inv(np.full((4, 4), _OUT) + (_IN - _OUT) * np.eye(4))


class Field:
    """The stress at every mesh corner, averaged over the elements that meet
    there, and how far each element is from that average (its error)."""

    def __init__(self, mesh, problem, w, mean):
        self.points = np.array([p.point for p in mesh.vertices])
        t = problem.stress(w)
        t = CF((t[0, 0], t[1, 1], t[2, 2], t[0, 1], t[0, 2], t[1, 2]))
        inner = t(mesh.MapToAllElements(INNER, VOL)).reshape(-1, 4, 6)
        raw = np.einsum("ij,ejk->eik", TO_CORNERS, inner).reshape(-1, 6)
        _, node = cKDTree(self.points).query(CF((x, y, z))(mesh.MapToAllElements(CORNERS, VOL)))
        size = np.array(Integrate(CF(1), mesh, VOL, element_wise=True))
        weight = np.repeat(size, 4)           # a sliver has little say
        n = len(self.points)
        total = np.bincount(node, weight, n)
        self.volume = total
        self.stress = np.stack([np.bincount(node, raw[:, i] * weight, n) / total for i in range(6)], axis=1)
        off = ((raw - self.stress[node]) ** 2 * [1, 1, 1, 2, 2, 2]).sum(axis=1).reshape(-1, 4).sum(axis=1)
        self.error = off * size * mean        # what it means for the part: little, in infill
        self.elements = node.reshape(-1, 4)

    def load(self, p, mesh):
        """The stress the solid plastic feels, as one figure to hold against its
        in-plane strength: von Mises, or if it is more, what pulls or shears
        the layers apart times how much weaker they are. Pressing layers
        together does not count. In infill it is what the struts carry."""
        a, b, c, d, e, f = self.stress.T
        mises = np.sqrt(((a - b) ** 2 + (b - c) ** 2 + (c - a) ** 2) / 2 + 3 * (d * d + e * e + f * f))
        if p.print is None:
            return mises
        u = np.array(p.print["up"], float)
        on = np.stack([a * u[0] + d * u[1] + e * u[2], d * u[0] + b * u[1] + f * u[2], e * u[0] + f * u[1] + c * u[2]], axis=1)
        pull = on @ u
        shear = (on ** 2).sum(axis=1) - pull ** 2
        load = np.maximum(mises, p.weak * np.sqrt(np.maximum(pull, 0) ** 2 + np.maximum(shear, 0)))
        plastic = solid(self.points, mesh, p.print)
        load[~plastic] *= p.print["strut"]

        # where walls meet around the infill the model has corners without a
        # radius, a print has none sharper than a bead: inside, take the mean over one.
        # Not where the load is under half the surface's highest: that saves time, and
        # leaving a high point as it is can only read too much
        inside = np.ones(len(load), bool)
        inside[[v.nr for el in mesh.Elements(BND) for v in el.vertices]] = False
        inside &= plastic
        some = np.flatnonzero(plastic)
        top = np.flatnonzero(inside & (load > 0.5 * load[~inside].max()))
        smooth = load.copy()
        for i, near in zip(top, cKDTree(self.points[some]).query_ball_point(self.points[top], p.print["bead"] / 2)):
            smooth[i] = np.average(load[some[near]], weights=self.volume[some[near]])
        return smooth


def moved(mesh, w, n):
    """Displacement size at the mesh corners: their unknowns come first."""
    V = w.space
    per = V.components[0].ndof
    v = w.vec.FV().NumPy()
    return np.linalg.norm(np.stack([v[i * per:i * per + n] for i in range(3)], axis=1), axis=1)


def highest(field, load, near, gap):
    """The highest load at least `gap` from the points `near`, its place and
    the mesh corners it was read from. Where a mesh edge crosses that
    distance the load is read on it, so the answer does not hang on where the
    corners happen to lie."""
    if not gap or not len(near):
        i = int(np.argmax(load))
        return float(load[i]), field.points[i], [i]
    d = cKDTree(near).query(field.points, workers=-1)[0]
    e = field.elements
    pairs = np.concatenate([e[:, [i, j]] for i in range(4) for j in range(i)])
    a, b = pairs[(d[pairs[:, 0]] < gap) != (d[pairs[:, 1]] < gap)].T
    out = np.flatnonzero(d >= gap)
    t = (gap - d[a]) / (d[b] - d[a])
    a, b, t = np.concatenate([a, out]), np.concatenate([b, out]), np.concatenate([t, np.zeros(len(out))])
    if not len(a):
        return None, None, None
    value = load[a] + t * (load[b] - load[a])
    k = int(np.argmax(value))
    return float(value[k]), field.points[a[k]] + t[k] * (field.points[b[k]] - field.points[a[k]]), [int(a[k]), int(b[k])]


def unknowns(mesh):
    return 3 * (mesh.nv + mesh.nedge)


def refine(mesh, field, hot):
    """Split the elements that carry most of the error, and always those at
    the `hot` corners: a stress has only settled if the mesh got finer there."""
    order = np.argsort(field.error)[::-1]
    share = np.cumsum(field.error[order]) / field.error.sum()
    marked = np.zeros(len(order), bool)
    room = (MAX_DOF - unknowns(mesh)) // 240     # a split element adds 110 to 220, neighbours included
    marked[order[:max(1, min(room, int(np.searchsorted(share, 0.6))))]] = True
    marked |= np.isin(field.elements, hot).any(axis=1)
    mesh.UnsetDeformation()
    mesh.SetRefinementFlags(marked.tolist())
    mesh.Refine()
    curve(mesh)


def close(a, b, within):
    return a == b or abs(a - b) <= within * max(abs(a), abs(b)) < float("inf")


def beside(values, span):
    """Whether all of them are below the span, or all above it."""
    return max(values) < span[0] or min(values) > span[1]


def run(case, folder, fine, log):
    started = time.time()
    p = Problem(case, folder)
    mesh, rounds = p.mesh(fine), []
    if unknowns(mesh) > MAX_DOF:
        raise FeaError(f"{case['step']}: {unknowns(mesh)} unknowns on the coarsest mesh, more than {MAX_DOF}; "
                       "simplify the part (tiny fillets and lettering cost the most)")
    p.check_pushes(mesh)
    limits = case["limits"]
    settled = dict.fromkeys(("peak", "move", "buckling"), False)
    for number in range(1, ROUNDS + 1):
        V, a, inv, w, mean = p.solve(mesh)
        field = Field(mesh, p, w, mean)
        if number == 1:
            check_held(case, [(h, np.array([mesh[v].point for v in
                               {v for el in p.region(mesh, fs).Elements() for v in el.vertices}]))
                              for h, fs in p.hold])
        load, move = field.load(p, mesh), moved(mesh, w, len(field.points))
        near = notches(mesh, p, p.read_at / 2 or p.thickness / 20, sharp=not p.read_at)
        peak, peak_at, hot = highest(field, load, near, p.read_at)
        if peak is None:
            raise FeaError(f"case '{case['name']}': every point is within {p.read_at:g} mm of a hold or an inside corner, "
                           "so there is nowhere to read the stress")
        # with no distance kept, a corner or rim that comes close on a coarse mesh wins on a fine one: say where it is
        endless = False
        if not p.read_at and len(near):
            corner = np.where(cKDTree(near).query(field.points)[0] < p.thickness / 20, load, 0)
            if endless := bool(corner.max() > 0.8 * peak):
                hot = [int(np.argmax(corner))]
                peak, peak_at = float(load[hot[0]]), field.points[hot[0]]
        now = {"peak": peak, "move": float(move.max())}
        far = case["buckling_to"]
        if rounds and rounds[-1]["buckling"] == float("inf"):
            now["buckling"] = float("inf")
        else:
            now["buckling"] = p.buckling(V, a, inv, w, mean, far)
        now["dof"] = V.ndof
        if case.get("read"):      # now: the solution is on this mesh, not on the next
            s = p.stress(w)
            dev = s - Trace(s) / 3 * Id(3)
            read, outside = [], None
            for q in case["read"]:
                try:
                    read.append(float(((1.5 * InnerProduct(dev, dev)) ** 0.5)(within(mesh, q))))
                except NgException:     # maybe only just outside a coarse mesh of a round part
                    outside = q
        rounds.append(now)
        log(f"  mesh {number}: {V.ndof} unknowns, peak {now['peak']:.4g} MPa, "
            f"moves {now['move']:.4g} mm, buckles at x{now['buckling'] or float('nan'):.4g} ({time.time() - started:.1f} s)")
        if number > 2:         # one agreement can be luck, on a coarse mesh even at a sharp corner
            settled = {k: all(b[k] is not None and c[k] is not None and close(b[k], c[k], SETTLED[k])
                              for b, c in zip(rounds[-3:], rounds[-2:]))
                       for k in settled}
            for k, span in limits.items():
                last = [r[k] for r in rounds[-3:]]
                settled[k] |= None not in last and beside(last, span)
            settled["peak"] &= not endless
            if all(settled[k] or k not in limits or k == "peak" and endless for k in settled):
                break
        # a mesh with hardly any room to grow would agree with this one and prove nothing
        if number == ROUNDS or unknowns(mesh) > 0.8 * MAX_DOF:
            break
        refine(mesh, field, hot)
        if unknowns(mesh) > MAX_DOF:
            break
    if case.get("read") and outside:
        raise FeaError(f"case '{case['name']}': read point ({', '.join(f'{c:g}' for c in outside)}) is not in the part")
    if now["buckling"] is None:
        raise FeaError(f"case '{case['name']}': no answer to when the part bows, the search for it did not converge; "
                       "a small change to the part or its load may help")
    where = lambda q: [round(float(c), 2) for c in q]
    out = {
        "name": case["name"], "step": case["step"], "settled": settled,
        "meshes": [{k: None if v == float("inf") else v for k, v in m.items()} for m in rounds],
        "held": [describe(p.shape, fs) for _, fs in p.hold],
        "pushed": [describe(p.shape, fs) for _, fs in p.push],
        "peak": now["peak"], "peak_at": where(peak_at),
        "move": now["move"], "move_at": where(field.points[np.argmax(move)]),
        "buckling": now["buckling"] if now["buckling"] != float("inf") else None,   # None: beyond buckling_to
        "seconds": round(time.time() - started, 1),
    }
    if case.get("read"):
        out["read"] = read
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cases", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--fine", type=int, default=1, help="how much finer the first mesh is; exit code 3: try more")
    ap.add_argument("--threads", type=int, required=True)
    args = ap.parse_args()
    path = pathlib.Path(args.cases)
    cases = json.loads(path.read_text(encoding="utf-8"))["cases"]
    SetNumThreads(args.threads)
    results = []
    with TaskManager():
        for case in cases:
            print(f"{case['name']} ({case['step']})", flush=True)
            results.append(run(case, path.parent, args.fine, lambda s: print(s, flush=True)))
    pathlib.Path(args.out).write_text(json.dumps({"cases": results}, indent=1), encoding="utf-8")

if __name__ == "__main__":
    try:
        main()
    except FeaError as e:
        print(f"pac_fea: {e}", file=sys.stderr)
        sys.exit(1)
