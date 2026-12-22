"""Build validated static v0.27 make recipes without running Blender."""
import math

import manifold3d
import numpy as np
import trimesh as tm

from dsh3d import mirror_pair, sweep
from unity_toggle import WorkflowError


def check_static(request):
    if request["kind"] != "make" or request.get("avatar") or not request.get("join", True):
        raise WorkflowError("Fitting, avatar surfaces and join:false need --backend blender.")
    for part in request["parts"]:
        for key in ("sway", "conform", "bevel", "subdivide"):
            if part.get(key):
                raise WorkflowError(f"'{key}' needs --backend blender. No mesh has been written.")
        if part.get("closed") and part.get("taper", 1) != 1:
            raise WorkflowError("Use taper:1 for a closed tube or choose --backend blender.")


def _outline(p):
    shape = p["outline"]
    if isinstance(shape, list):
        return np.asarray(shape)
    if shape == "diamond":
        xy = np.array([[0, 1], [-1, 0], [0, -1], [1, 0]])
    elif shape == "star":
        a = np.arange(p["corners"] * 2) * math.pi / p["corners"] + math.pi / 2
        xy = np.column_stack((np.cos(a), np.sin(a)))
        xy[1::2] *= p["inner"]
    elif shape == "heart":
        a = np.arange(64) * math.tau / 64
        xy = np.column_stack((16 * np.sin(a)**3, 13 * np.cos(a) - 5 * np.cos(2*a)
                              - 2 * np.cos(3*a) - np.cos(4*a)))
    else:
        a = np.arange(48) * math.tau / 48
        xy = np.column_stack((np.cos(a), np.sin(a)))
    return (xy - (xy.max(0) + xy.min(0)) / 2) * p["size"][:2] / np.ptp(xy, axis=0)


def _extrude(p):
    xy = _outline(p)
    section = manifold3d.CrossSection([xy], manifold3d.FillRule.EvenOdd)
    if section.is_empty():
        raise ValueError("The outline has no area.")
    raw = section.extrude(p["depth"]).to_mesh()
    mesh = tm.Trimesh(raw.vert_properties[:, :3], raw.tri_verts, process=False)
    return mesh.apply_translation([0, 0, -p["depth"] / 2])


def _path(points, closed, steps):
    """Centripetal Catmull-Rom, with the same end extrapolation as the Blender recipe."""
    pts = np.asarray(points, dtype=float)
    if closed:
        pts = np.vstack((pts[-1], pts, pts[:2]))
    else:
        pts = np.vstack((2*pts[0]-pts[1], pts, 2*pts[-1]-pts[-2]))
    intervals = np.sqrt(np.linalg.norm(np.diff(pts, axis=0), axis=1))
    if np.any(intervals < 1e-5):
        raise ValueError("A tube cannot repeat adjacent points or repeat the start of a closed path.")
    times = np.r_[0, intervals.cumsum()]
    spans = len(pts) - 3
    t = times[1:-2, None] + intervals[1:-1, None] * np.arange(steps) / steps
    values = [pts[i:i+spans, None, :] for i in range(4)]
    for level in range(1, 4):
        for i in range(4-level):
            start = times[i:i+spans, None]
            end = times[i+level:i+level+spans, None]
            ratio = ((t - start) / (end - start))[:, :, None]
            values[i] = values[i] * (1-ratio) + values[i+1] * ratio
    samples = values[0].reshape(-1, 3)
    return samples if closed else np.vstack((samples, points[-1]))


def _surface(p):
    shape = p["shape"]
    n = p["segments"]
    if shape == "cube":
        return tm.creation.box(extents=p["size"])
    if shape == "sphere":
        mesh = tm.creation.uv_sphere(count=[max(4, n//2), max(2, n//2)])
        return mesh.apply_scale(np.asarray(p["size"]) / mesh.extents)
    if shape == "extrude":
        return _extrude(p)
    if shape == "torus":
        tube = p["thickness"] / 2
        if tube >= .25:
            raise ValueError("A torus needs thickness below 0.5 to leave a central hole.")
        mesh = tm.creation.torus(.5 - tube, tube, major_sections=n, minor_sections=max(6, n//3))
        x, y, z = p["size"]
        mesh.apply_scale(np.array([x, z, y]) / mesh.extents)
    elif shape in ("lathe", "cone", "cylinder"):
        if shape == "lathe":
            profile = list(p["profile"])
        else:
            ratio = p["topRatio"] if shape == "cone" else 1
            profile = [[.5, -.5], [.5*ratio, .5]]
        if p.get("caps", True):
            if profile[0][0]:
                profile.insert(0, [0, profile[0][1]])
            if profile[-1][0]:
                profile.append([0, profile[-1][1]])
        mesh = tm.creation.revolve(profile, sections=n)
        if shape != "lathe":
            x, y, z = p["size"]
            mesh.apply_scale([x, z, y])
    else:
        raise ValueError(f"Unsupported shape {shape}")
    return mesh.apply_transform(tm.transformations.rotation_matrix(-math.pi/2, (1, 0, 0)))


def build_parts(request):
    check_static(request)
    groups = {}
    total = 0
    for p in request["parts"]:
        # Unity applies Euler rotations z, x, y, followed by the translation.
        x, y, z = np.radians(p["rotation"])
        transform = tm.transformations.euler_matrix(z, x, y, axes="szxy")
        transform[:3, 3] = p["position"]
        if p["shape"] == "tube":
            points = tm.transform_points(p["points"], transform)
            path = _path(points, p["closed"], max(2, min(16, p["segments"]//5)))
            mesh = sweep(path, p["radius"], max(6, p["segments"]//3), closed=p["closed"],
                         taper=p["taper"], face=p.get("face", [0, 0, 1]), tilt=p["tilt"],
                         band=(p["width"], p["depth"]) if p["section"] == "flat" else None)
        else:
            mesh = _surface(p).apply_transform(transform)
        if p["mirror"]:
            mesh = mirror_pair(mesh)
        if not p.get("smooth", p["shape"] not in ("cube", "extrude")):
            mesh.unmerge_vertices()
        total += len(mesh.vertices)
        if total > 65535:
            raise WorkflowError("Reduce the part count or segments to fit 65535 vertices.")
        groups.setdefault(p["color"].upper(), []).append(mesh)
    return [(tm.util.concatenate(meshes), color) for color, meshes in groups.items()]
