"""pac_fea: solves strength cases (linear elastic, NGSolve) for fea.cs.

    python pac_fea.py --cases cases.json --out results.json --threads 6

The one part of the strength check that has to be Python: NGSolve has no
other interface. It measures and never judges: limits and verdicts are in
fea.cs, which writes the cases and reads the results. It runs in its own
environment, because NGSolve brings its own OpenCascade, which must not meet
build123d's.

`at` is a point on a face, or in a hole for its wall. Lengths are mm,
stresses MPa. The part is solved on finer and finer meshes until the figures
stop changing; one that never did has `settled` false, as at a sharp inside
corner or the rim of a rigid hold, where there is no finite stress to settle
on. Buckling is the factor on the whole load at which a perfect part bows
sideways, null if there is none up to `buckling_to`.
"""

import argparse
import json
import pathlib
import sys
import time

import numpy as np
from netgen.occ import OCCGeometry, Vertex, gp_Pnt
from ngsolve import (BND, CF, VOL, BilinearForm, Grad, GridFunction, Id,
                     InnerProduct, IntegrationRule, Integrate, LinearForm, Mesh,
                     SetNumThreads, Sym, TaskManager, Trace,
                     VectorH1, ds, dx, specialcf, x, y, z)
from scipy.sparse import csr_matrix
from scipy.sparse.linalg import ArpackNoConvergence, LinearOperator, eigsh
from scipy.spatial import cKDTree

ROUNDS = 6            # meshes at most
MAX_DOF = 600_000     # unknowns at most: about 4 GB of memory
SETTLED = 0.05        # change from one mesh to the next, twice running; a stress with no
                      # finite value climbs by 20% or more
TOUCH = 1e-4          # mm: a point this close is on the face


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
        for p, fs in self.push:
            acts = {a for a, n in zip("xyz", p.get("newtons", (1, 1, 1))) if n}
            if any(set(fs) & set(held) and acts <= set(h.get("axes", "xyz")) for h, held in self.hold):
                raise FeaError(f"case '{case['name']}': the push at {tuple(p['at'])} is on a held face")
        volume, area = self.shape.mass, sum(f.mass for f in self.shape.faces)
        self.thickness = 2 * volume / area       # a plate's own thickness, a bar's half
        lo, hi = self.shape.bounding_box
        self.size = float(np.linalg.norm([h - l for l, h in zip(lo, hi)]))
        m = case["material"]
        self.e, self.nu = m["e"], m["nu"]

    def region(self, mesh, faces):
        return mesh.Boundaries("|".join(self.names[i] for i in faces))

    def mesh(self):
        h = min(2 * self.thickness, self.size / 8)
        mesh = Mesh(OCCGeometry(self.shape).GenerateMesh(
            maxh=h, grading=0.7, curvaturesafety=1, segmentsperedge=0.5))   # coarse: refine() adds what counts
        mesh.Curve(2)
        return mesh

    def stress(self, u):
        mu = self.e / 2 / (1 + self.nu)
        lam = self.e * self.nu / (1 + self.nu) / (1 - 2 * self.nu)
        eps = Sym(Grad(u))
        return 2 * mu * eps + lam * Trace(eps) * Id(3)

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

    def solve(self, mesh):
        blocked = {a: "|".join(self.names[i] for h, fs in self.hold if a in h.get("axes", "xyz") for i in fs)
                   for a in "xyz"}
        V = VectorH1(mesh, order=2, dirichletx=blocked["x"], dirichlety=blocked["y"], dirichletz=blocked["z"])
        u, v = V.TnT()
        a = BilinearForm(V, symmetric=False)
        a += InnerProduct(self.stress(u), Sym(Grad(v))) * dx
        a.Assemble()
        f = LinearForm(V)
        for push, faces in self.push:
            t, where = self.traction(mesh, push, faces)
            f += t * v * ds(definedon=where)
        f.Assemble()
        w = GridFunction(V)
        inv = a.mat.Inverse(V.FreeDofs(), inverse="sparsecholesky")
        w.vec.data = inv * f.vec
        return V, a, inv, w

    def buckling(self, V, a, inv, w, far):
        """The smallest factor on the load at which the part bows, infinite
        beyond `far`: 1/m for the largest m of -G q = m K q, G the stiffness
        the stress adds or takes away. A part that cannot buckle has nothing
        but m near 0, endlessly many; adding c K sets the scale on which they
        are all alike, so the search ends there too."""
        c = 1 / far
        u, v = V.TnT()
        g = BilinearForm(V, symmetric=False)
        g += InnerProduct(Grad(u) * self.stress(w), Grad(v)) * dx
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

    def __init__(self, mesh, problem, w):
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
        self.stress = np.stack([np.bincount(node, raw[:, i] * weight, n) / total for i in range(6)], axis=1)
        off = ((raw - self.stress[node]) ** 2 * [1, 1, 1, 2, 2, 2]).sum(axis=1).reshape(-1, 4).sum(axis=1)
        self.error = off * size
        self.elements = node.reshape(-1, 4)

    @property
    def mises(self):
        a, b, c, d, e, f = self.stress.T
        return np.sqrt(((a - b) ** 2 + (b - c) ** 2 + (c - a) ** 2) / 2 + 3 * (d * d + e * e + f * f))


def moved(mesh, w, n):
    """Displacement size at the mesh corners: their unknowns come first."""
    V = w.space
    per = V.components[0].ndof
    v = w.vec.FV().NumPy()
    return np.linalg.norm(np.stack([v[i * per:i * per + n] for i in range(3)], axis=1), axis=1)


def rim_points(mesh, problem):
    """Points along the outline of every held face, where the stress of a
    rigid hold has no finite value. A hold in one direction (a symmetry
    plane) lets the face shrink and stretch, so it has no such outline."""
    out = []
    for hold, faces in problem.hold:
        if len(hold.get("axes", "xyz")) == 1:
            continue
        inside = {problem.names[i] for i in faces}
        edges = {}
        for el in mesh.Boundaries("|".join(inside)).Elements():
            for e in el.edges:
                edges[e.nr] = edges.get(e.nr, 0) + 1
        for nr, count in edges.items():
            if count == 1:
                a, b = (np.array(mesh[v].point) for v in mesh.edges[nr].vertices)
                out += [a, (a + b) / 2, b]
    return np.array(out).reshape(-1, 3)


def unknowns(mesh):
    return 3 * (mesh.nv + mesh.nedge)


def refine(mesh, field, hot):
    """Split the elements that carry most of the error, and always those at
    the `hot` corners: a stress has only settled if the mesh got finer there."""
    order = np.argsort(field.error)[::-1]
    share = np.cumsum(field.error[order]) / field.error.sum()
    marked = np.zeros(len(order), bool)
    room = (MAX_DOF - unknowns(mesh)) // 180     # a split element adds 110 to 150, neighbours included
    marked[order[:max(1, min(room, int(np.searchsorted(share, 0.6))))]] = True
    marked |= np.isin(field.elements, hot).any(axis=1)
    mesh.SetRefinementFlags(marked.tolist())
    mesh.Refine()
    mesh.Curve(2)


def close(a, b):
    return a == b or abs(a - b) <= SETTLED * max(abs(a), abs(b))


def run(case, folder, log=lambda s: None):
    started = time.time()
    p = Problem(case, folder)
    mesh, rounds = p.mesh(), []
    if unknowns(mesh) > MAX_DOF:
        raise FeaError(f"{case['step']}: {unknowns(mesh)} unknowns on the coarsest mesh, more than {MAX_DOF}; "
                       "simplify the part (tiny fillets and lettering cost the most)")
    settled = dict.fromkeys(("peak", "rim", "move", "buckling"), False)
    for number in range(1, ROUNDS + 1):
        V, a, inv, w = p.solve(mesh)
        field = Field(mesh, p, w)
        if number == 1:
            check_held(case, [(h, np.array([mesh[v].point for v in
                               {v for el in p.region(mesh, fs).Elements() for v in el.vertices}]))
                              for h, fs in p.hold])
        mises, move = field.mises, moved(mesh, w, len(field.points))
        rim = rim_points(mesh, p)
        away = cKDTree(rim).query(field.points)[0] > p.thickness / 2 if len(rim) else np.ones(len(mises), bool)
        if not away.any():
            raise FeaError(f"case '{case['name']}': the holds cover the whole part")
        hot = int(np.argmax(np.where(away, mises, 0)))
        edge = int(np.argmax(np.where(away, 0, mises)))
        now = {"peak": float(mises[hot]), "rim": float(mises[edge]) if len(rim) else 0.0, "move": float(move.max())}
        far = case["buckling_to"]
        if rounds and rounds[-1]["buckling"] == float("inf"):
            now["buckling"] = float("inf")
        else:
            now["buckling"] = p.buckling(V, a, inv, w, far)
        now["dof"] = V.ndof
        rounds.append(now)
        log(f"  mesh {number}: {V.ndof} unknowns, peak {now['peak']:.4g} MPa, at the holds {now['rim']:.4g} MPa, "
            f"moves {now['move']:.4g} mm, buckles at x{now['buckling'] or float('nan'):.4g} ({time.time() - started:.1f} s)")
        if number > 2:         # one agreement can be luck, on a coarse mesh even at a sharp corner
            settled = {k: all(b[k] is not None and c[k] is not None and close(b[k], c[k])
                              for b, c in zip(rounds[-3:], rounds[-2:]))
                       for k in settled}
            if settled["peak"] and settled["move"] and settled["buckling"]:
                break
        if number == ROUNDS:
            break
        refine(mesh, field, [hot, edge])
        if unknowns(mesh) > MAX_DOF:
            break
    where = lambda i: [round(float(c), 2) for c in field.points[i]]
    out = {
        "name": case["name"], "step": case["step"], "settled": settled,
        "meshes": [{k: None if v == float("inf") else v for k, v in m.items()} for m in rounds],
        "held": [describe(p.shape, fs) for _, fs in p.hold],
        "pushed": [describe(p.shape, fs) for _, fs in p.push],
        "peak": now["peak"], "peak_at": where(hot), "rim": now["rim"], "rim_at": where(edge),
        "move": now["move"], "move_at": where(int(np.argmax(move))),
        "buckling": now["buckling"] if now["buckling"] != float("inf") else None,   # None: beyond buckling_to
        "seconds": round(time.time() - started, 1),
    }
    if case.get("read"):
        s = p.stress(w)
        dev = s - Trace(s) / 3 * Id(3)
        vm = (1.5 * InnerProduct(dev, dev)) ** 0.5
        out["read"] = [float(vm(mesh(*q))) for q in case["read"]]
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--cases", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--threads", type=int, required=True)
    args = ap.parse_args()
    path = pathlib.Path(args.cases)
    cases = json.loads(path.read_text(encoding="utf-8"))["cases"]
    SetNumThreads(args.threads)
    results = []
    with TaskManager():
        for case in cases:
            print(f"{case['name']} ({case['step']})", flush=True)
            results.append(run(case, path.parent, lambda s: print(s, flush=True)))
    pathlib.Path(args.out).write_text(json.dumps({"cases": results}, indent=1), encoding="utf-8")

if __name__ == "__main__":
    try:
        main()
    except FeaError as e:
        print(f"pac_fea: {e}", file=sys.stderr)
        sys.exit(1)
