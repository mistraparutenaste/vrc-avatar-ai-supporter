"""Code-first rigid accessories. Use Unity XYZ coordinates in metres.

An authored Python script calls these functions. No project file is executed
by the importer or by the accessory workflow.
"""
import hashlib
import json
import math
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


def _unit(v):
    lengths = np.linalg.norm(v, axis=-1, keepdims=True)
    if np.any(lengths < 1e-10):
        raise ValueError("The path repeats a point or doubles back.")
    return v / lengths


def _transport(axis, first, second):
    bisector = _unit(first + second)
    return axis - 2 * np.dot(axis, bisector) * bisector


def sweep(path, radius, segments=16, *, closed=False, taper=1, face=None, tilt=0, band=None):
    """Sweep a round or flat section. The final radius may be zero on an open path."""
    points = np.asarray(path, dtype=float)
    if band is not None:
        segments = 12
    if (points.ndim != 2 or points.shape[1] != 3 or not np.isfinite(points).all()
            or not (3 if closed else 2) <= len(points) <= 4096 or not 3 <= segments <= 256
            or len(points) * segments > 65000):
        raise ValueError("Invalid sweep path or resolution.")
    n = len(points)
    steps = np.diff(np.vstack((points, points[0])) if closed else points, axis=0)
    edges = _unit(steps)
    lengths = np.r_[0., np.linalg.norm(steps, axis=1).cumsum()]
    distance = lengths[:n] / lengths[-1]
    radii = np.array([radius(t) if callable(radius) else radius for t in np.linspace(0, 1, n)], dtype=float)
    radii *= 1 + (taper - 1) * distance
    if not np.isfinite(radii).all() or np.any(radii[:-1] <= 0) or radii[-1] < 0 or (closed and radii[-1] == 0):
        raise ValueError("Radii must be finite and positive except for a possible zero tip.")
    if closed:
        tangents = _unit(np.roll(edges, 1, axis=0) + edges)
    else:
        tangents = np.vstack((edges[0], _unit(edges[1:] + edges[:-1]), edges[-1]))
    x = np.empty_like(points)
    hint = np.eye(3)[np.argmin(abs(tangents[0]))]
    if face is not None and np.linalg.norm(np.cross(face, tangents[0])) > 1e-8:
        hint = face
    x[0] = _unit(np.cross(tangents[0], hint))
    for i in range(1, n):
        x[i] = _transport(x[i-1], tangents[i-1], tangents[i])
    y = np.cross(tangents, x)
    twist = np.full(n, -math.radians(tilt))
    if closed:
        # Distribute residual twist around the loop instead of leaving a seam.
        last = _transport(x[-1], tangents[-1], tangents[0])
        twist -= distance * math.atan2(last @ y[0], last @ x[0])
    co, si = np.cos(twist)[:, None], np.sin(twist)[:, None]
    x, y = x*co + y*si, y*co - x*si
    angle = np.arange(segments) * (2 * np.pi / segments)
    u, v = np.cos(angle), np.sin(angle)
    if band is not None:
        width, depth = band
        if width <= 0 or depth <= 0:
            raise ValueError("Band width and depth must be positive.")
        u = np.sign(u) * np.sqrt(abs(u)) * width / 2
        v = np.sign(v) * np.sqrt(abs(v)) * depth / 2
        radii /= radii[0]
    section = x[:, None] * u[:, None] + y[:, None] * v[:, None]
    count = n - int(radii[-1] == 0)
    rings = points[:count, None] + section[:count] * radii[:count, None, None]
    vertices = rings.reshape(-1, 3)
    ids = np.arange(count * segments).reshape(count, segments)
    nxt = np.roll(ids, -1, axis=1)
    a, b = (ids.ravel(), nxt.ravel()) if closed else (ids[:-1].ravel(), nxt[:-1].ravel())
    c, d = (a + segments) % len(vertices), (b + segments) % len(vertices)
    faces = np.vstack((np.column_stack((a, b, c)), np.column_stack((b, d, c))))
    if not closed:
        vertices = np.vstack((vertices, points[0], points[-1]))
        bottom = np.column_stack((nxt[0], ids[0], np.full(segments, len(vertices)-2)))
        top = np.column_stack((ids[-1], nxt[-1], np.full(segments, len(vertices)-1)))
        faces = np.vstack((faces, bottom, top))
    return tm.Trimesh(vertices, faces, process=False)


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
            # Keep the avatar front (+Z) facing the glTF camera. Convert handedness on X.
            copy = mesh.copy().apply_transform(np.diag([-1, 1, 1, 1]))
            copy.visual = tm.visual.ColorVisuals(mesh=copy, vertex_colors=[*bytes.fromhex(color[1:]), 255])
            scene.add_geometry(copy)
        html = scene_to_html(scene)
        with path.open("x", encoding="utf-8") as handle:
            handle.write(html)
        result["preview"] = str(path.resolve())
    if project:
        result["asset"] = _publish(project, name, payload, replace)
    return result
