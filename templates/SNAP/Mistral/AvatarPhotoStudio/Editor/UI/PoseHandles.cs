using System;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// プレビュー上の関節のハンドル(ポーズの微調整)。「ポーズ調整」がオンのときだけ出る。
    ///   関節をドラッグ … その関節から先の骨が、マウスについてくる(ひじをドラッグ → 前腕の先がマウスの動いた向きへ)。
    ///                     動かした量 = 骨の先の動く量なので、関節の真上でマウスを少し動かしても急に回らない
    ///   Shift+ドラッグ … ねじる(骨の向きを軸に回す)
    ///   Ctrl+ドラッグ  … 手前・奥へ倒す
    ///   選んだ関節の輪 … 輪に沿ってドラッグすると、その輪の軸で回る(赤=曲げる / 緑=開く / 青=ねじる)。
    ///                     どちらへ回せばよいかの目安になる(イラスト用の 3D モデルの回転ハンドルと同じ考え方)
    ///   手首・足首をドラッグ(IK オン)… 手先・足先を引っぱると、ひじ・ひざが曲がって腕・脚全体がついてくる。
    ///                     ひじ・ひざの曲がる向きは今の向きを保ち、手首・足首の向きもそのまま。
    ///                     まっすぐ伸びた腕・脚(T ポーズなど)は、体の構造どおりの向き(LimbHinge)に曲げる。
    ///                     腕・ももは、ひじ・ひざの曲がる軸が曲げる面に合うようにねじる(横へ折れたように見えないように)
    /// 関節以外をドラッグしたときは、今までどおりカメラの操作になる。
    /// 回した量は PoseApplier に「骨ごとの調整」として渡す(撮影用の複製にだけ当たる)。
    /// </summary>
    public sealed class PoseHandles
    {
        /// <summary>(骨, ねじるときの軸を決める子の骨, 表示名)</summary>
        static readonly (HumanBodyBones bone, HumanBodyBones child, string label)[] Joints =
        {
            (HumanBodyBones.Hips, HumanBodyBones.Spine, "腰(体全体)"),
            (HumanBodyBones.Spine, HumanBodyBones.Chest, "背骨"),
            (HumanBodyBones.Chest, HumanBodyBones.Neck, "胸"),
            (HumanBodyBones.Neck, HumanBodyBones.Head, "首"),
            (HumanBodyBones.Head, HumanBodyBones.LastBone, "頭"),
            (HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm, "左肩"),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, "左腕"),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, "左ひじ"),
            (HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleProximal, "左手首"),
            (HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm, "右肩"),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, "右腕"),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, "右ひじ"),
            (HumanBodyBones.RightHand, HumanBodyBones.RightMiddleProximal, "右手首"),
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, "左もも"),
            (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, "左ひざ"),
            (HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, "左足首"),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, "右もも"),
            (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, "右ひざ"),
            (HumanBodyBones.RightFoot, HumanBodyBones.RightToes, "右足首"),
        };

        /// <summary>指の関節(手か指を選んでいるときだけ、その手の分を出す)</summary>
        static readonly (HumanBodyBones bone, HumanBodyBones child, string label)[] FingerJoints = BuildFingerJoints();

        static (HumanBodyBones, HumanBodyBones, string)[] BuildFingerJoints()
        {
            var fingers = new[] { ("Thumb", "親指"), ("Index", "人差し指"), ("Middle", "中指"), ("Ring", "薬指"), ("Little", "小指") };
            var segs = new[] { ("Proximal", "付け根"), ("Intermediate", "第 2 関節"), ("Distal", "先") };
            var list = new System.Collections.Generic.List<(HumanBodyBones, HumanBodyBones, string)>();
            foreach (var (side, sideLabel) in new[] { ("Left", "左"), ("Right", "右") })
                foreach (var (finger, fingerLabel) in fingers)
                    for (int i = 0; i < segs.Length; i++)
                    {
                        var bone = (HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), side + finger + segs[i].Item1);
                        var child = i + 1 < segs.Length ? (HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), side + finger + segs[i + 1].Item1) : HumanBodyBones.LastBone;
                        list.Add((bone, child, sideLabel + fingerLabel + "(" + segs[i].Item2 + ")"));
                    }
            return list.ToArray();
        }

        /// <summary>体と指の全部の関節(骨の先・名前を調べるとき用)</summary>
        static readonly (HumanBodyBones bone, HumanBodyBones child, string label)[] AllJoints = BuildAllJoints();

        static (HumanBodyBones, HumanBodyBones, string)[] BuildAllJoints()
        {
            var list = new System.Collections.Generic.List<(HumanBodyBones, HumanBodyBones, string)>();
            foreach (var j in Joints) list.Add(j);
            foreach (var j in FingerJoints) list.Add(j);
            return list.ToArray();
        }

        public static bool IsFinger(HumanBodyBones b) => b >= HumanBodyBones.LeftThumbProximal && b <= HumanBodyBones.RightLittleDistal;
        static bool IsLeftSide(HumanBodyBones b) => b.ToString().StartsWith("Left", StringComparison.Ordinal);
        static bool IsThumb(HumanBodyBones b) => b.ToString().Contains("Thumb");

        /// <summary>手か指を選んでいたら、その手(左なら true)。どちらでもなければ null</summary>
        public static bool? HandSideOf(HumanBodyBones b)
        {
            if (b == HumanBodyBones.LeftHand) return true;
            if (b == HumanBodyBones.RightHand) return false;
            if (IsFinger(b)) return IsLeftSide(b);
            return null;
        }

        /// <summary>今出している関節:体の関節 + 選んでいる手の指</summary>
        System.Collections.Generic.IEnumerable<(HumanBodyBones bone, HumanBodyBones child, string label)> ActiveJoints()
        {
            foreach (var j in Joints) yield return j;
            var side = HandSideOf(_dragging != HumanBodyBones.LastBone ? _dragging : Selected);
            if (side == null) yield break;
            foreach (var j in FingerJoints) if (IsLeftSide(j.bone) == side.Value) yield return j;
        }

        /// <summary>(親の骨, 子の骨)の線(骨組みとして描く)</summary>
        static readonly (HumanBodyBones a, HumanBodyBones b)[] Lines =
        {
            (HumanBodyBones.Hips, HumanBodyBones.Spine), (HumanBodyBones.Spine, HumanBodyBones.Chest),
            (HumanBodyBones.Chest, HumanBodyBones.Neck), (HumanBodyBones.Neck, HumanBodyBones.Head),
            (HumanBodyBones.Chest, HumanBodyBones.LeftShoulder), (HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm), (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.Chest, HumanBodyBones.RightShoulder), (HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm), (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
            (HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg), (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg),
            (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            (HumanBodyBones.Hips, HumanBodyBones.RightUpperLeg), (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg),
            (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot),
        };

        const float PickRadius = 9f;     // 関節をつかめる距離(ポイント)
        const float DotSize = 10f;
        const float FingerPickRadius = 6f;
        const float FingerDotSize = 7f;
        const float TwistSpeed = 0.5f;   // 度 / ポイント
        const float RingRadius = 42f;    // 回転の輪の半径(ポイント)
        const float RingPick = 6f;       // 輪をつかめる距離(ポイント)
        const int RingSegments = 48;

        /// <summary>輪の種類(軸の決め方)と色・名前</summary>
        enum RingAxis { Bend, Open, Twist }
        static readonly Color[] RingColors = { new Color(1f, 0.35f, 0.35f), new Color(0.4f, 0.9f, 0.4f), new Color(0.35f, 0.6f, 1f) };
        public static readonly string[] RingNames = { "曲げる", "開く", "ねじる" };

        public bool Enabled;
        /// <summary>手首・足首のドラッグで、腕・脚全体を動かす(IK)</summary>
        public bool IkEnabled = true;
        public HumanBodyBones Selected = HumanBodyBones.LastBone;

        enum DragKind { None, Dot, Ring, Ik }
        DragKind _kind;
        RingAxis _ring;
        int _hoverRing = -1;
        Vector2 _ringTangent;
        Vector3 _ringAxis;      // つかんだときの輪の軸(ドラッグ中は変えない)
        Vector3 _ringPrev;      // 輪の面の上の、前回のマウスの位置(輪の中心から)
        bool _ringPlane;        // 輪の面とマウスの交点で回す(輪を真横から見ているときは、輪に沿った移動量で回す)
        Vector3 _ikTarget;
        Vector3 _ikPole;        // ひじ・ひざの曲がる向き(ドラッグの初めに決めて変えない)
        Vector3 _ikHingeLocal;  // ひじ・ひざの曲がる軸(腕・ももの骨から見た向き。ドラッグの初めに決める)
        Vector3 _tipTarget;     // 関節ドラッグ:骨の先を動かしたい位置

        /// <summary>ドラッグを始めるとき(Undo の記録用)</summary>
        public Action<string> BeginEdit;
        /// <summary>骨をワールドの回転だけ回す</summary>
        public Action<HumanBodyBones, Quaternion> Rotate;
        /// <summary>手首・足首(end)の腕・脚の、ひじ・ひざが体の構造どおりに曲がる軸(ワールド)。分からなければ null</summary>
        public Func<HumanBodyBones, Vector3?> LimbHinge;
        /// <summary>ドラッグが終わったとき</summary>
        public Action EndEdit;

        HumanBodyBones _hover = HumanBodyBones.LastBone;
        HumanBodyBones _dragging = HumanBodyBones.LastBone;
        static Texture2D _dot;
        static GUIStyle _labelStyle;

        public static string LabelOf(HumanBodyBones bone)
        {
            foreach (var j in AllJoints) if (j.bone == bone) return j.label;
            return bone.ToString();
        }

        /// <summary>
        /// マウス操作を処理する。関節の操作に使ったら true(カメラの操作はしない)。
        /// avatar は撮影用の複製、aspect はプレビューの縦横比
        /// </summary>
        public bool HandleEvents(Rect frame, Camera cam, AvatarTarget avatar)
        {
            if (!Enabled || cam == null || avatar == null || !avatar.IsValid) return false;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            var e = Event.current;

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseMove:
                {
                    var h = Pick(frame, cam, avatar, e.mousePosition);
                    int ring = h == HumanBodyBones.LastBone ? PickRing(frame, cam, avatar, e.mousePosition, out _) : -1;
                    if (h != _hover || ring != _hoverRing) { _hover = h; _hoverRing = ring; e.Use(); } // 使ったイベントはウィンドウを描き直させる(プレビューは描き直さない)
                    break;
                }
                case EventType.MouseDown:
                {
                    if (e.button != 0 || !frame.Contains(e.mousePosition)) break;
                    var h = Pick(frame, cam, avatar, e.mousePosition);
                    if (h != HumanBodyBones.LastBone)
                    {
                        Selected = _dragging = h;
                        bool ik = IkEnabled && IkChain(h, out _, out _) && !e.shift && !(e.control || e.command);
                        _kind = ik ? DragKind.Ik : DragKind.Dot;
                        if (ik)
                        {
                            _ikTarget = avatar.GetBone(h).position;
                            BeginIk(avatar, h);
                        }
                        else _tipTarget = TipOf(avatar, h, avatar.GetBone(h));
                        BeginEdit?.Invoke(LabelOf(h) + (ik ? "を引っぱる" : "を動かす"));
                    }
                    else
                    {
                        int ring = PickRing(frame, cam, avatar, e.mousePosition, out var tangent);
                        if (ring < 0) break;
                        _dragging = Selected;
                        _kind = DragKind.Ring;
                        _ring = (RingAxis)ring;
                        _ringTangent = tangent;
                        var st = avatar.GetBone(Selected);
                        _ringAxis = AxisOf(avatar, Selected, st, _ring);
                        _ringPlane = RingPlaneVector(frame, cam, st.position, _ringAxis, e.mousePosition, out _ringPrev);
                        BeginEdit?.Invoke(LabelOf(Selected) + "を" + RingNames[ring]);
                    }
                    GUIUtility.hotControl = id;
                    e.Use();
                    return true;
                }
                case EventType.MouseDrag:
                {
                    if (GUIUtility.hotControl != id || _dragging == HumanBodyBones.LastBone) break;
                    switch (_kind)
                    {
                        case DragKind.Ring:
                        {
                            var t = avatar.GetBone(_dragging);
                            if (t != null)
                            {
                                float angle = RingDragAngle(frame, cam, t.position, e);
                                if (Mathf.Abs(angle) > 1e-4f) Rotate?.Invoke(_dragging, Quaternion.AngleAxis(angle, _ringAxis));
                            }
                            break;
                        }
                        case DragKind.Ik:
                            DragIk(frame, cam, avatar, _dragging, e.delta);
                            break;
                        default:
                        {
                            var rot = e.shift || e.control || e.command
                                ? DragRotation(cam, avatar, _dragging, e)
                                : DragTip(frame, cam, avatar, _dragging, e.delta);
                            if (rot.HasValue && !(e.shift || e.control || e.command))
                                rot = ConstrainFinger(avatar, _dragging, avatar.GetBone(_dragging), rot.Value);
                            if (rot.HasValue) Rotate?.Invoke(_dragging, rot.Value);
                            // 指は曲がる向きに絞って回したので、次の目標は実際の指先から続ける
                            if (IsFinger(_dragging)) _tipTarget = TipOf(avatar, _dragging, avatar.GetBone(_dragging));
                            break;
                        }
                    }
                    e.Use();
                    return true;
                }
                case EventType.MouseUp:
                {
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    _dragging = HumanBodyBones.LastBone;
                    _kind = DragKind.None;
                    EndEdit?.Invoke();
                    e.Use();
                    return true;
                }
            }
            return false;
        }

        // ---- 回転の輪 ------------------------------------------------------------

        /// <summary>
        /// 輪の軸。ねじる = 骨の向き、曲げる = 骨とアバターの正面に垂直な軸(ひざ・ひじが前後に曲がる向き)、
        /// 開く = 骨と「曲げる」軸の両方に垂直な軸(体の横へ開く向き)
        /// </summary>
        static Vector3 AxisOf(AvatarTarget avatar, HumanBodyBones bone, Transform t, RingAxis ring)
        {
            var d = BoneDirection(avatar, bone, t);
            if (ring == RingAxis.Twist) return d;
            var bend = Vector3.Cross(d, avatar.Forward);
            if (bend.sqrMagnitude < 1e-4f) bend = Vector3.Cross(d, Vector3.up);
            bend.Normalize();
            return ring == RingAxis.Bend ? bend : Vector3.Cross(bend, d).normalized;
        }

        /// <summary>選んだ関節の輪を画面の点の列にする(増える向き = 軸まわりに正の向きに回る向き)</summary>
        static bool RingPoints(Rect frame, Camera cam, Vector3 center, Vector3 axis, Vector2[] points)
        {
            var camT = cam.transform;
            float depth = Vector3.Dot(center - camT.position, camT.forward);
            if (depth <= cam.nearClipPlane) return false;
            float worldPerPoint = 2f * depth * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1f, frame.height);
            float r = RingRadius * worldPerPoint;
            var u = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up).normalized;
            var v = Vector3.Cross(axis, u);
            for (int i = 0; i < points.Length; i++)
            {
                float a = i * Mathf.PI * 2f / (points.Length - 1);
                if (!ToGui(frame, cam, center + r * (Mathf.Cos(a) * u + Mathf.Sin(a) * v), out points[i])) return false;
            }
            return true;
        }

        /// <summary>
        /// 輪のドラッグで回す角度。輪の面とマウスの交わる点が、輪の中心のまわりに回った角度(カーソルについてくる)。
        /// 輪を真横から見ているときは交点が不安定なので、輪に沿った移動量を輪の半径で割った角度にする
        /// </summary>
        float RingDragAngle(Rect frame, Camera cam, Vector3 center, Event e)
        {
            float angle;
            if (_ringPlane)
            {
                float minR = RingRadius * 0.25f * WorldPerPoint(frame, cam, center);
                if (!RingPlaneVector(frame, cam, center, _ringAxis, e.mousePosition, out var v) || v.magnitude < minR) return 0f; // 中心の近く:向きが定まらないので待つ
                angle = Vector3.SignedAngle(_ringPrev, v, _ringAxis);
                _ringPrev = v;
            }
            else angle = Vector2.Dot(e.delta, _ringTangent) / RingRadius * Mathf.Rad2Deg;
            return Mathf.Clamp(angle, -45f, 45f); // 1 回のイベントで大きく飛ばない
        }

        /// <summary>マウスの位置を輪の面に落とした点(輪の中心から、面の上のベクトル)。面を真横から見ているときは false</summary>
        static bool RingPlaneVector(Rect frame, Camera cam, Vector3 center, Vector3 axis, Vector2 mouse, out Vector3 v)
        {
            v = Vector3.zero;
            var ray = GuiRay(frame, cam, mouse);
            float denom = Vector3.Dot(ray.direction, axis);
            if (Mathf.Abs(denom) < 0.35f) return false;
            float dist = Vector3.Dot(center - ray.origin, axis) / denom;
            if (dist <= 0f) return false;
            v = ray.origin + ray.direction * dist - center;
            v -= Vector3.Dot(v, axis) * axis;
            return v.sqrMagnitude > 1e-12f;
        }

        static Ray GuiRay(Rect frame, Camera cam, Vector2 mouse)
        {
            float prevAspect = cam.aspect;
            cam.aspect = frame.width / Mathf.Max(1f, frame.height);
            var ray = cam.ViewportPointToRay(new Vector3((mouse.x - frame.x) / Mathf.Max(1f, frame.width), (frame.yMax - mouse.y) / Mathf.Max(1f, frame.height), 0f));
            cam.aspect = prevAspect;
            return ray;
        }

        /// <summary>world の奥行きで、画面の 1 ポイントが何 m にあたるか</summary>
        static float WorldPerPoint(Rect frame, Camera cam, Vector3 world)
        {
            var camT = cam.transform;
            float depth = Mathf.Max(0.05f, Vector3.Dot(world - camT.position, camT.forward));
            return 2f * depth * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1f, frame.height);
        }

        readonly Vector2[] _ringBuf = new Vector2[RingSegments + 1];
        readonly Vector3[] _ringLine = new Vector3[RingSegments + 1];

        /// <summary>選んだ関節の輪のうち、マウスに近いもの(無ければ -1)。tangent は輪に沿った正の向き(画面)</summary>
        int PickRing(Rect frame, Camera cam, AvatarTarget avatar, Vector2 mouse, out Vector2 tangent)
        {
            tangent = Vector2.zero;
            var t = Selected != HumanBodyBones.LastBone && !IsFinger(Selected) ? avatar.GetBone(Selected) : null; // 指は小さいので輪は出さない
            if (t == null || !frame.Contains(mouse)) return -1;
            int best = -1;
            float bestDist = RingPick;
            for (int ring = 0; ring < 3; ring++)
            {
                if (!RingPoints(frame, cam, t.position, AxisOf(avatar, Selected, t, (RingAxis)ring), _ringBuf)) continue;
                for (int i = 0; i < _ringBuf.Length - 1; i++)
                {
                    var a = _ringBuf[i]; var b = _ringBuf[i + 1];
                    var ab = b - a;
                    float k = ab.sqrMagnitude < 1e-6f ? 0f : Mathf.Clamp01(Vector2.Dot(mouse - a, ab) / ab.sqrMagnitude);
                    float dist = Vector2.Distance(mouse, a + ab * k);
                    if (dist >= bestDist || ab.sqrMagnitude < 1e-6f) continue;
                    bestDist = dist;
                    best = ring;
                    tangent = ab.normalized;
                }
            }
            return best;
        }

        // ---- IK(手首・足首を引っぱる)--------------------------------------------

        /// <summary>手首・足首なら、その上の 2 つの骨(腕・ひじ / もも・ひざ)</summary>
        static bool IkChain(HumanBodyBones end, out HumanBodyBones upper, out HumanBodyBones lower)
        {
            switch (end)
            {
                case HumanBodyBones.LeftHand: upper = HumanBodyBones.LeftUpperArm; lower = HumanBodyBones.LeftLowerArm; return true;
                case HumanBodyBones.RightHand: upper = HumanBodyBones.RightUpperArm; lower = HumanBodyBones.RightLowerArm; return true;
                case HumanBodyBones.LeftFoot: upper = HumanBodyBones.LeftUpperLeg; lower = HumanBodyBones.LeftLowerLeg; return true;
                case HumanBodyBones.RightFoot: upper = HumanBodyBones.RightUpperLeg; lower = HumanBodyBones.RightLowerLeg; return true;
            }
            upper = lower = HumanBodyBones.LastBone;
            return false;
        }

        /// <summary>
        /// 手首・足首をマウスの移動ぶん(カメラの面の上で)動かし、腕・脚を 2 本の骨の IK で合わせる。
        /// ひじ・ひざは今の曲がる向きを保つ(まっすぐのときは、ひざは前・ひじは後ろへ曲げる)。手首・足首の向きは変えない
        /// </summary>
        void DragIk(Rect frame, Camera cam, AvatarTarget avatar, HumanBodyBones end, Vector2 mouseDelta)
        {
            if (!IkChain(end, out var upperBone, out var lowerBone)) return;
            var U = avatar.GetBone(upperBone);
            var L = avatar.GetBone(lowerBone);
            var E = avatar.GetBone(end);
            if (U == null || L == null || E == null) return;

            var camT = cam.transform;
            _ikTarget += (camT.right * mouseDelta.x - camT.up * mouseDelta.y) * WorldPerPoint(frame, cam, E.position);

            Vector3 u = U.position, l = L.position;
            float a = Vector3.Distance(u, l), b = Vector3.Distance(l, E.position);
            var toTarget = _ikTarget - u;
            var dir = toTarget.sqrMagnitude > 1e-8f ? toTarget.normalized : (E.position - u).normalized;
            float reach = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(a - b) + 1e-4f, a + b - 1e-4f);
            // 届かないところへ引っぱったぶんは貯めない(戻すとすぐ曲がり始める)
            if (toTarget.magnitude > a + b) _ikTarget = u + dir * (a + b);

            // ひじ・ひざは、ドラッグの初めに決めた向きへ曲げる(まっすぐに近くなっても、逆向きに折れない)
            var bendRef = _ikPole - Vector3.Dot(_ikPole, dir) * dir;
            if (bendRef.sqrMagnitude < 1e-6f)
            {
                bendRef = Vector3.Cross(dir, Vector3.Cross(_ikPole, dir));
                if (bendRef.sqrMagnitude < 1e-6f) bendRef = Vector3.Cross(dir, Vector3.right);
            }
            bendRef.Normalize();
            float cosA = Mathf.Clamp((a * a + reach * reach - b * b) / (2f * a * reach), -1f, 1f);
            float sinA = Mathf.Sqrt(1f - cosA * cosA);
            var knee = u + a * (cosA * dir + sinA * bendRef);

            var endRot = E.rotation;
            var upperRot = Quaternion.FromToRotation(L.position - U.position, knee - U.position);
            // 腕・ももをねじって、ひじ・ひざの曲がる軸を曲げる面(引っぱる向きと曲がる向きの面)に合わせる。
            // 合わせないと、引っぱる向きが変わるにつれて、ひじ・ひざが横へ折れたように曲がる
            var upperDir = (knee - u).normalized;
            var hinge = upperRot * (U.rotation * _ikHingeLocal);
            var wantHinge = Vector3.Cross(bendRef, dir);
            hinge -= Vector3.Dot(hinge, upperDir) * upperDir;
            wantHinge -= Vector3.Dot(wantHinge, upperDir) * upperDir;
            if (hinge.sqrMagnitude > 1e-6f && wantHinge.sqrMagnitude > 1e-6f)
                upperRot = Quaternion.AngleAxis(Vector3.SignedAngle(hinge, wantHinge, upperDir), upperDir) * upperRot;
            Rotate?.Invoke(upperBone, upperRot);
            Rotate?.Invoke(lowerBone, Quaternion.FromToRotation(E.position - L.position, _ikTarget - L.position));
            Rotate?.Invoke(end, endRot * Quaternion.Inverse(E.rotation)); // 手首・足首の向きは元のまま
        }

        /// <summary>
        /// ドラッグの初めに、ひじ・ひざの曲がる向き(_ikPole)と曲がる軸(_ikHingeLocal)を決める(途中で変えると、まっすぐを越えたときに逆へ折れるため)。
        ///   はっきり曲がっている(15° 超)… 今の曲がり方のまま(ポーズの形を保つ)
        ///   ほぼまっすぐ(T ポーズなど)… 体の構造どおりの向き(LimbHinge)。分からなければ ひざ = 前 / ひじ = 後ろ。
        ///                               元の姿勢の腕・脚はわずかに逆向きに曲がっていることがあり、その向きに合わせると逆に折れるため
        /// </summary>
        void BeginIk(AvatarTarget avatar, HumanBodyBones end)
        {
            bool leg = end == HumanBodyBones.LeftFoot || end == HumanBodyBones.RightFoot;
            var natural = leg ? avatar.Forward : -avatar.Forward;
            _ikPole = natural;
            _ikHingeLocal = Vector3.zero;
            if (!IkChain(end, out var ub, out var lb)) return;
            Transform U = avatar.GetBone(ub), L = avatar.GetBone(lb), E = avatar.GetBone(end);
            if (U == null || L == null || E == null) return;

            Vector3 hinge;
            var d1 = L.position - U.position;
            var d2 = E.position - L.position;
            var line = (E.position - U.position).normalized;
            var bent = d1 - Vector3.Dot(d1, line) * line;
            float bendAngle = Vector3.Angle(d1, d2);
            if (bendAngle > 15f && bent.sqrMagnitude > 1e-10f)
            {
                _ikPole = bent.normalized;
                hinge = Vector3.Cross(d1, d2).normalized;
            }
            else
            {
                var h = LimbHinge?.Invoke(end); // 調べるときに当て直すが、姿勢は同じに戻る
                var pole = h.HasValue ? Vector3.Cross(line, h.Value) : Vector3.zero;
                if (pole.sqrMagnitude > 0.1f)
                {
                    _ikPole = pole.normalized;
                    hinge = h.Value;
                }
                else
                {
                    if (bendAngle > 5f && Vector3.Dot(bent, natural) > 0f) _ikPole = bent.normalized; // 少し曲がっていて、向きが自然ならそのまま
                    var p = _ikPole - Vector3.Dot(_ikPole, line) * line;
                    if (p.sqrMagnitude < 1e-6f) p = Vector3.Cross(line, Vector3.Cross(Vector3.right, line)); // 自然な向きと腕・脚が平行(ふつうは無い)
                    hinge = Vector3.Cross(p.normalized, line).normalized;
                }
            }
            _ikHingeLocal = Quaternion.Inverse(U.rotation) * hinge;
        }

        /// <summary>
        /// 関節ドラッグ:その関節から先の骨の先端(ひじなら手首)を、マウスの動いたぶん動かす回転。
        /// 骨の長さは変えないので、先端は関節を中心にした球の上を動く
        /// </summary>
        Quaternion? DragTip(Rect frame, Camera cam, AvatarTarget avatar, HumanBodyBones bone, Vector2 delta)
        {
            var t = avatar.GetBone(bone);
            if (t == null) return null;
            var pivot = t.position;
            var tip = TipOf(avatar, bone, t);
            float len = Vector3.Distance(pivot, tip);
            if (len < 1e-4f) return null;
            var camT = cam.transform;
            _tipTarget += (camT.right * delta.x - camT.up * delta.y) * WorldPerPoint(frame, cam, _tipTarget);
            var to = _tipTarget - pivot;
            if (to.sqrMagnitude < 1e-10f) return null;
            var newTip = pivot + to.normalized * len;
            _tipTarget = newTip; // 届かないぶんは貯めない(戻すとすぐ戻り始める)
            return Quaternion.FromToRotation(tip - pivot, newTip - pivot);
        }

        /// <summary>Shift = ねじる / Ctrl = 手前・奥へ倒す(どちらもマウスの移動量で)</summary>
        Quaternion? DragRotation(Camera cam, AvatarTarget avatar, HumanBodyBones bone, Event e)
        {
            var t = avatar.GetBone(bone);
            if (t == null) return null;
            Vector3 boneDir = BoneDirection(avatar, bone, t);
            if (e.shift)
                return Quaternion.AngleAxis(e.delta.x * TwistSpeed, boneDir); // ねじる
            var axis = Vector3.Cross(boneDir, cam.transform.forward);
            if (axis.sqrMagnitude < 1e-6f) axis = cam.transform.right;
            return Quaternion.AngleAxis(e.delta.y * TwistSpeed, axis.normalized); // 手前・奥へ倒す
        }

        /// <summary>骨の先端(子の関節)。子のない骨(頭など)は、骨の向きに少し伸ばした点</summary>
        static Vector3 TipOf(AvatarTarget avatar, HumanBodyBones bone, Transform t)
        {
            foreach (var j in AllJoints)
            {
                if (j.bone != bone || j.child == HumanBodyBones.LastBone) continue;
                var c = avatar.GetBone(j.child);
                if (c != null && (c.position - t.position).sqrMagnitude > 1e-8f) return c.position;
            }
            if (IsFinger(bone) && t.parent != null && (t.position - t.parent.position).sqrMagnitude > 1e-10f)
                return t.position + (t.position - t.parent.position) * 0.8f; // 指先:ひとつ前の節と同じ向きに少し伸ばす
            if (bone == HumanBodyBones.Head)
            {
                var neck = avatar.GetBone(HumanBodyBones.Neck);
                var d = neck != null && (t.position - neck.position).sqrMagnitude > 1e-8f ? (t.position - neck.position).normalized : Vector3.up;
                return t.position + d * 0.15f;
            }
            if (bone == HumanBodyBones.LeftFoot || bone == HumanBodyBones.RightFoot) return t.position + avatar.Forward * 0.1f;
            return t.position + t.up * 0.1f;
        }

        static Vector3 BoneDirection(AvatarTarget avatar, HumanBodyBones bone, Transform t)
        {
            var d = TipOf(avatar, bone, t) - t.position;
            return d.sqrMagnitude > 1e-10f ? d.normalized : t.up;
        }

        /// <summary>mouse から radius ポイント以内でいちばん近い関節(オフのときも使える)。なければ LastBone</summary>
        public HumanBodyBones PickNearest(Rect frame, Camera cam, AvatarTarget avatar, Vector2 mouse, float radius)
        {
            if (cam == null || avatar == null || !avatar.IsValid || !frame.Contains(mouse)) return HumanBodyBones.LastBone;
            var best = HumanBodyBones.LastBone;
            float bestDist = radius * radius;
            foreach (var j in Joints)
            {
                var t = avatar.GetBone(j.bone);
                if (t == null || !ToGui(frame, cam, t.position, out var p)) continue;
                float d = (p - mouse).sqrMagnitude;
                if (d <= bestDist) { bestDist = d; best = j.bone; }
            }
            return best;
        }

        /// <summary>関節の印か、選んだ関節の輪の上か</summary>
        public bool IsOverHandle(Rect frame, Camera cam, AvatarTarget avatar, Vector2 mouse)
        {
            if (!Enabled || cam == null || avatar == null || !avatar.IsValid) return false;
            return Pick(frame, cam, avatar, mouse) != HumanBodyBones.LastBone || PickRing(frame, cam, avatar, mouse, out _) >= 0;
        }

        HumanBodyBones Pick(Rect frame, Camera cam, AvatarTarget avatar, Vector2 mouse)
        {
            if (!frame.Contains(mouse)) return HumanBodyBones.LastBone;
            var best = HumanBodyBones.LastBone;
            float bestDist = float.MaxValue;
            foreach (var j in ActiveJoints())
            {
                var t = avatar.GetBone(j.bone);
                if (t == null || !ToGui(frame, cam, t.position, out var p)) continue;
                float d = (p - mouse).sqrMagnitude;
                float r = IsFinger(j.bone) ? FingerPickRadius : PickRadius;
                if (d <= r * r && d < bestDist) { bestDist = d; best = j.bone; }
            }
            return best;
        }

        /// <summary>関節の点と骨組みの線を描く(Repaint のときに呼ぶ)</summary>
        public void Draw(Rect frame, Camera cam, AvatarTarget avatar)
        {
            if (!Enabled || cam == null || avatar == null || !avatar.IsValid || Event.current.type != EventType.Repaint) return;
            InitStyles();

            GUI.BeginClip(frame);
            var local = new Rect(0, 0, frame.width, frame.height);
            Handles.BeginGUI();
            Handles.color = new Color(0f, 0f, 0f, 0.55f);
            foreach (var (a, b) in Lines) DrawLine(local, cam, avatar, a, b, 3f);
            Handles.color = new Color(1f, 1f, 1f, 0.8f);
            foreach (var (a, b) in Lines) DrawLine(local, cam, avatar, a, b, 1.5f);
            DrawMovingPart(local, cam, avatar);
            DrawFingerLines(local, cam, avatar);
            var sel = Selected != HumanBodyBones.LastBone && !IsFinger(Selected) ? avatar.GetBone(Selected) : null;
            if (sel != null)
            {
                for (int ring = 0; ring < 3; ring++)
                {
                    if (!RingPoints(local, cam, sel.position, AxisOf(avatar, Selected, sel, (RingAxis)ring), _ringBuf)) continue;
                    for (int i = 0; i < _ringBuf.Length; i++) _ringLine[i] = _ringBuf[i];
                    bool hot = ring == _hoverRing || (_kind == DragKind.Ring && (int)_ring == ring);
                    Handles.color = new Color(0f, 0f, 0f, 0.45f);
                    Handles.DrawAAPolyLine(hot ? 5f : 3.5f, _ringLine);
                    var c = RingColors[ring];
                    c.a = hot ? 1f : 0.85f;
                    Handles.color = c;
                    Handles.DrawAAPolyLine(hot ? 3f : 2f, _ringLine);
                }
            }
            Handles.EndGUI();

            foreach (var j in ActiveJoints())
            {
                var t = avatar.GetBone(j.bone);
                if (t == null || !ToGui(local, cam, t.position, out var p)) continue;
                bool finger = IsFinger(j.bone);
                Color c = j.bone == Selected ? new Color(1f, 0.6f, 0.15f) : j.bone == _hover ? new Color(1f, 0.9f, 0.3f)
                    : finger ? new Color(0.55f, 0.95f, 0.75f) : new Color(0.3f, 0.75f, 1f);
                float baseSize = finger ? FingerDotSize : DotSize;
                float size = j.bone == Selected || j.bone == _hover ? baseSize + 3f : baseSize;
                var r = new Rect(p.x - size * 0.5f, p.y - size * 0.5f, size, size);
                var prev = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.6f);
                GUI.DrawTexture(new Rect(r.x - 1.5f, r.y - 1.5f, r.width + 3f, r.height + 3f), _dot);
                GUI.color = c;
                GUI.DrawTexture(r, _dot);
                GUI.color = prev;
                if (j.bone == _hover || j.bone == Selected)
                {
                    string text = j.label;
                    if (j.bone == Selected && _hoverRing >= 0) text += ":" + RingNames[_hoverRing];
                    else if (j.bone == _hover && IkEnabled && IkChain(j.bone, out _, out _)) text += "(ドラッグで引っぱる・クリックで指を出す)";
                    else if (j.bone == _hover) text += "(ドラッグで先を動かす)";
                    var content = new GUIContent(text);
                    var sz = _labelStyle.CalcSize(content);
                    var lr = new Rect(p.x + 8f, p.y - sz.y - 4f, sz.x, sz.y);
                    EditorGUI.DrawRect(lr, new Color(0f, 0f, 0f, 0.6f));
                    GUI.Label(lr, content, _labelStyle);
                }
            }
            GUI.EndClip();
        }

        /// <summary>出している指の骨組み(手首から指先まで)</summary>
        void DrawFingerLines(Rect frame, Camera cam, AvatarTarget avatar)
        {
            var side = HandSideOf(_dragging != HumanBodyBones.LastBone ? _dragging : Selected);
            if (side == null) return;
            var hand = avatar.GetBone(side.Value ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            if (hand == null) return;
            foreach (var j in FingerJoints)
            {
                if (IsLeftSide(j.bone) != side.Value) continue;
                var t = avatar.GetBone(j.bone);
                if (t == null) continue;
                bool first = j.label.EndsWith("(付け根)", StringComparison.Ordinal);
                var from = first ? hand.position : t.parent != null ? t.parent.position : hand.position;
                if (!ToGui(frame, cam, from, out var pa) || !ToGui(frame, cam, t.position, out var pb)) continue;
                Handles.color = new Color(0f, 0f, 0f, 0.5f);
                Handles.DrawAAPolyLine(2.5f, pa, pb);
                Handles.color = new Color(0.85f, 1f, 0.9f, 0.85f);
                Handles.DrawAAPolyLine(1.2f, pa, pb);
            }
        }

        /// <summary>
        /// 指の第 2・第 3 関節は蝶番のように曲がる向きにだけ回す(横や逆へ折れないように)。
        /// 回す軸 = 指の向きと手のひらの向きに垂直な軸。親指はそのまま
        /// </summary>
        static Quaternion ConstrainFinger(AvatarTarget avatar, HumanBodyBones bone, Transform t, Quaternion rot)
        {
            if (!IsFinger(bone) || IsThumb(bone) || bone.ToString().EndsWith("Proximal", StringComparison.Ordinal)) return rot;
            bool left = IsLeftSide(bone);
            var hand = avatar.GetBone(left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            var index = avatar.GetBone(left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal);
            var little = avatar.GetBone(left ? HumanBodyBones.LeftLittleProximal : HumanBodyBones.RightLittleProximal);
            if (hand == null || index == null || little == null) return rot;
            var palm = Vector3.Cross(index.position - hand.position, little.position - hand.position);
            var hinge = Vector3.Cross(BoneDirection(avatar, bone, t), palm);
            if (hinge.sqrMagnitude < 1e-12f) return rot;
            hinge.Normalize();
            rot.ToAngleAxis(out float angle, out Vector3 axis);
            if (float.IsInfinity(axis.x) || float.IsNaN(axis.x)) return Quaternion.identity;
            return Quaternion.AngleAxis(angle * Vector3.Dot(axis, hinge), hinge);
        }

        /// <summary>マウスを乗せた・ドラッグ中の関節で、動く骨をなぞる(どこが動くか先に分かるように)</summary>
        void DrawMovingPart(Rect frame, Camera cam, AvatarTarget avatar)
        {
            var bone = _dragging != HumanBodyBones.LastBone ? _dragging : _hover;
            if (bone == HumanBodyBones.LastBone || _kind == DragKind.Ring) return;
            var ev = Event.current;
            bool ik = _dragging != HumanBodyBones.LastBone ? _kind == DragKind.Ik
                : IkEnabled && IkChain(bone, out _, out _) && !ev.shift && !(ev.control || ev.command);
            var pts = new System.Collections.Generic.List<Vector3>();
            if (ik && IkChain(bone, out var ub, out var lb))
            {
                foreach (var b in new[] { ub, lb, bone })
                {
                    var tb = avatar.GetBone(b);
                    if (tb != null && ToGui(frame, cam, tb.position, out var p)) pts.Add(p);
                }
            }
            else
            {
                var t = avatar.GetBone(bone);
                if (t != null && ToGui(frame, cam, t.position, out var p0) && ToGui(frame, cam, TipOf(avatar, bone, t), out var p1))
                {
                    pts.Add(p0);
                    pts.Add(p1);
                }
            }
            if (pts.Count < 2) return;
            var arr = pts.ToArray();
            Handles.color = new Color(0f, 0f, 0f, 0.5f);
            Handles.DrawAAPolyLine(7f, arr);
            Handles.color = new Color(1f, 0.6f, 0.15f, 0.95f);
            Handles.DrawAAPolyLine(4f, arr);
        }

        static void DrawLine(Rect frame, Camera cam, AvatarTarget avatar, HumanBodyBones a, HumanBodyBones b, float width)
        {
            var ta = avatar.GetBone(a);
            var tb = avatar.GetBone(b);
            if (ta == null || tb == null) return;
            if (!ToGui(frame, cam, ta.position, out var pa) || !ToGui(frame, cam, tb.position, out var pb)) return;
            Handles.DrawAAPolyLine(width, pa, pb);
        }

        /// <summary>ワールドの点を、プレビュー(frame)上の GUI の座標にする。カメラの後ろなら false</summary>
        internal static bool ToGui(Rect frame, Camera cam, Vector3 world, out Vector2 gui)
        {
            float prevAspect = cam.aspect;
            cam.aspect = frame.width / Mathf.Max(1f, frame.height);
            var v = cam.WorldToViewportPoint(world);
            cam.aspect = prevAspect;
            gui = new Vector2(frame.x + v.x * frame.width, frame.yMax - v.y * frame.height);
            return v.z > 0f;
        }

        static void InitStyles()
        {
            if (_dot == null)
            {
                const int n = 32;
                _dot = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n * 0.5f, n * 0.5f)) / (n * 0.5f);
                    byte a = (byte)(Mathf.Clamp01((1f - d) * n * 0.5f) * 255);
                    px[y * n + x] = new Color32(255, 255, 255, a);
                }
                _dot.SetPixels32(px);
                _dot.Apply();
            }
            if (_labelStyle == null)
                _labelStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Color.white }, padding = new RectOffset(4, 4, 1, 1) };
        }
    }
}
