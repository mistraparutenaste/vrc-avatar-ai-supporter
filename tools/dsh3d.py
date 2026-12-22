"""Code-first rigid accessories. Use Unity XYZ coordinates in metres.

An authored Python script calls these functions. No project file is executed
by the importer or by the accessory workflow.
"""
import hashlib
import json
import os
from pathlib import Path
import re
import tempfile

try:
    import numpy as np
    import trimesh as tm
    import manifold3d  # noqa: F401 - required by Trimesh's manifold backend
except ImportError as error:
    raise ImportError(f"{error}. Install tools/requirements-dsh3d.txt in the modeling environment.") from error

from unity_inspect import find_project
from unity_toggle import MODELS, WorkflowError, digest, inside, workflow_lock


def bezier(points, rings=24):
    """Sample a cubic Bezier including both ends."""
    p = np.asarray(points, dtype=float)
    if p.shape != (4, 3) or not np.isfinite(p).all() or not 2 <= rings <= 4096:
        raise ValueError("Use four finite XYZ control points and 2–4096 rings.")
    t = np.linspace(0, 1, rings)[:, None]
    u = 1 - t
    return u**3 * p[0] + 3*u*u*t * p[1] + 3*u*t*t * p[2] + t**3 * p[3]


def sweep(path, radius, segments=16):
    """Closed tube along a sampled path. radius(t) may reach zero at the tip."""
    points = np.asarray(path, dtype=float)
    n = len(points)
    if (points.shape != (n, 3) or not np.isfinite(points).all() or not 2 <= n <= 4096
            or not 3 <= segments <= 256 or n * segments > 65000):
        raise ValueError("Use 2–4096 XYZ points, 3–256 segments and at most 65000 ring vertices.")
    radii = np.array([radius(t) if callable(radius) else radius for t in np.linspace(0, 1, n)], dtype=float)
    if not np.isfinite(radii).all() or np.any(radii[:-1] <= 0) or radii[-1] < 0:
        raise ValueError("Radii must be finite and positive except for a possible zero tip.")

    def unit(v):
        lengths = np.linalg.norm(v, axis=-1, keepdims=True)
        if np.any(lengths < 1e-10):
            raise ValueError("The path repeats a point or doubles back.")
        return v / lengths

    edges = unit(np.diff(points, axis=0))
    tangents = np.vstack((edges[0], unit(edges[1:] + edges[:-1]), edges[-1]))
    # Transport the first perpendicular axis with the shortest rotation between
    # successive tangents. Re-selecting a world axis per ring would twist the seam.
    x = np.empty_like(points)
    x[0] = unit(np.cross(tangents[0], np.eye(3)[np.argmin(abs(tangents[0]))]))
    for i in range(1, n):
        a, b = tangents[i-1], tangents[i]
        bisector = unit(a + b)
        x[i] = x[i-1] - 2 * np.dot(x[i-1], bisector) * bisector
    y = np.cross(tangents, x)
    angle = np.arange(segments) * (2 * np.pi / segments)
    circle = x[:, None] * np.cos(angle)[:, None] + y[:, None] * np.sin(angle)[:, None]
    count = n - int(radii[-1] == 0)
    rings = points[:count, None] + circle[:count] * radii[:count, None, None]
    # Use a single tip vertex for a pointed sweep, never a collapsed ring.
    vertices = np.vstack((rings.reshape(-1, 3), points[0], points[-1]))
    ids = np.arange(count * segments).reshape(count, segments)
    nxt = np.roll(ids, -1, axis=1)
    a, b = ids[:-1].ravel(), nxt[:-1].ravel()
    sides = np.vstack((np.column_stack((a, b, a+segments)), np.column_stack((b, b+segments, a+segments))))
    bottom = np.column_stack((nxt[0], ids[0], np.full(segments, len(vertices)-2)))
    top = np.column_stack((ids[-1], nxt[-1], np.full(segments, len(vertices)-1)))
    return tm.Trimesh(vertices, np.vstack((sides, bottom, top)), process=False)


def mirror_pair(mesh, axis="x"):
    """Return both copies, preserving outward winding and the original mesh."""
    if axis not in ("x", "y", "z"):
        raise ValueError("Choose x, y or z.")
    reflection = np.eye(4)
    i = "xyz".index(axis)
    reflection[i, i] = -1
    return tm.util.concatenate([mesh, mesh.copy().apply_transform(reflection)])


def boolean(left, right, operation="difference"):
    if operation not in ("difference", "union", "intersection"):
        raise ValueError("Choose difference, union or intersection.")
    return getattr(left, operation)(right, engine="manifold")


def _encode(parts):
    """Each (Trimesh, #RRGGBB) becomes one submesh and material."""
    if not 1 <= len(parts) <= 16:
        raise ValueError("Use 1–16 parts.")
    data = []
    vertices = triangles = 0
    for mesh, color in parts:
        if not re.fullmatch(r"#[0-9a-fA-F]{6}", color):
            raise ValueError("Use #RRGGBB colors.")
        v = np.asarray(mesh.vertices, dtype=np.float32)
        f = np.asarray(mesh.faces)
        vertices += len(v)
        triangles += len(f)
        if vertices > 65535 or triangles > 131072:
            raise ValueError("Split the model or reduce the resolution (65535 vertices, 131072 triangles max).")
        if (not len(f) or not len(v) or not np.isfinite(v).all() or np.max(abs(v)) > 10
                or f.min() < 0 or f.max() >= len(v)):
            raise ValueError("Expected a nonempty mesh within ±10 metres and valid triangle indices.")
        a, b, c = v[f].transpose(1, 0, 2)
        if not np.cross(b-a, c-a).any(axis=1).all():
            raise ValueError("Degenerate triangle after float32 conversion.")
        data.append(dict(color=color, xyz=v.ravel().tolist(), triangles=f.ravel().tolist()))
    payload = json.dumps(dict(version=1, parts=data), separators=(",", ":"), allow_nan=False).encode()
    return payload, dict(vertices=vertices, triangles=triangles, materials=len(parts))


def _publish(project, name, payload, replace):
    root = find_project(project)
    asset = f"{MODELS}/{name}.dshmesh"
    path = inside(root, asset)
    if path != root / asset:
        raise WorkflowError("Generated model paths cannot be redirected.")
    with workflow_lock(inside(root, ".dsh/dsh3d.lock")):
        current = digest(path) if path.exists() else None
        if current == hashlib.sha256(payload).hexdigest():
            return asset
        if current != replace:
            raise WorkflowError("Output changed or already exists. Check the previous export digest or use a new name.")
        path.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=path.parent, suffix="~", delete=False) as tmp:
            pending = Path(tmp.name)
            tmp.write(payload)
        try:
            if (digest(path) if path.exists() else None) != current:
                raise WorkflowError("The model changed while writing. Kept the edited copy.")
            os.replace(pending, path)
        finally:
            pending.unlink(missing_ok=True)
    return asset


def export(parts, name, *, project=None, preview=None, replace=None):
    """Write a standalone interactive HTML preview and/or a Unity .dshmesh.

    To update a published asset pass the sha256 from the previous export as replace.
    """
    if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,63}", name)
            or re.fullmatch(r"CON|PRN|AUX|NUL|(?:COM|LPT)[0-9]", name, re.I)):
        raise ValueError("Use a model name of 1–64 letters, digits, underscores or hyphens.")
    if not project and not preview:
        raise ValueError("Specify a project or a preview HTML path.")
    payload, result = _encode(parts)
    result.update(name=name, sha256=hashlib.sha256(payload).hexdigest())
    if preview:
        from trimesh.viewer.notebook import scene_to_html
        path = Path(preview)
        if path.suffix.lower() != ".html":
            raise ValueError("Use a new .html preview path.")
        scene = tm.Scene()
        for mesh, color in parts:
            # Unity +Z faces away from the viewer. glTF has the opposite handedness.
            copy = mesh.copy().apply_transform(np.diag([1, 1, -1, 1]))
            copy.visual = tm.visual.ColorVisuals(mesh=copy, vertex_colors=[*bytes.fromhex(color[1:]), 255])
            scene.add_geometry(copy)
        html = scene_to_html(scene)
        with path.open("x", encoding="utf-8") as handle:
            handle.write(html)
        result["preview"] = str(path.resolve())
    if project:
        result["asset"] = _publish(project, name, payload, replace)
    return result
