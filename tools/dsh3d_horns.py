"""Example Python model. Copy and edit this script to design another accessory."""
import argparse
import json
import math
import sys

from dsh3d import WorkflowError, bezier, boolean, export, mirror_pair, sweep, tm


def horns(height=0.18, segments=20):
    path = bezier([(0, 0, 0), (0, height*.45, 0),
                   (.09, height*.75, -.035), (.035, height, -.06)], rings=32)
    horn = sweep(path, radius=lambda t: .025 * (1-t)**.8, segments=segments)
    # Trimesh cylinders use Z as their axis. Turn the cut collar upright.
    outer = tm.creation.cylinder(radius=.028, height=.011, sections=segments*2)
    inner = tm.creation.cylinder(radius=.022, height=.02, sections=segments*2)
    collar = boolean(outer, inner)
    collar.apply_transform(tm.transformations.rotation_matrix(-math.pi / 2, (1, 0, 0)))
    horn.apply_translation([.073, 0, 0])
    collar.apply_translation([.073, .006, 0])
    return [(mirror_pair(horn), "#423453"), (mirror_pair(collar), "#D9AB60")]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", help="Publish the mesh under Assets/DSH/Models")
    parser.add_argument("--preview", help="Write an interactive preview to a new .html file")
    parser.add_argument("--replace", help="Previous export sha256 for an intentional model update")
    parser.add_argument("--name", default="DemonHorns")
    parser.add_argument("--height", type=float, default=.18, help="Height in metres (0.06–0.5)")
    parser.add_argument("--segments", type=int, default=20, help="Sides per ring (6–64)")
    args = parser.parse_args()
    try:
        if not .06 <= args.height <= .5 or not 6 <= args.segments <= 64:
            raise ValueError("Use --height 0.06–0.5 and --segments 6–64.")
        result = export(horns(args.height, args.segments), args.name, project=args.project,
                        preview=args.preview, replace=args.replace)
    except (ValueError, WorkflowError, OSError, SystemExit) as error:
        print(json.dumps(dict(ok=False, error=str(error))))
        return 1
    print(json.dumps(dict(ok=True, **result)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
