using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>撮影カメラの状態(OrbitCameraController と同じ:注視点・左右・上下・距離)</summary>
    [Serializable]
    public struct CamState
    {
        public Vector3 Pivot;
        public float Yaw, Pitch, Distance;

        public Quaternion Rotation => Quaternion.Euler(Pitch, Yaw, 0f);
        public Vector3 Position => Pivot - Rotation * Vector3.forward * Distance;

        public static CamState From(OrbitCameraController o) => new CamState { Pivot = o.Pivot, Yaw = o.Yaw, Pitch = o.Pitch, Distance = o.Distance };

        public void ApplyTo(OrbitCameraController o)
        {
            o.Pivot = Pivot;
            o.Yaw = Mathf.Repeat(Yaw, 360f);
            o.Pitch = Mathf.Clamp(Pitch, -89f, 89f);
            o.Distance = Mathf.Max(0.05f, Distance);
        }

        /// <summary>a と b の間(注視点・角度は直線、距離は比で補間 = 寄る速さが一定に見える)</summary>
        public static CamState Lerp(CamState a, CamState b, float t)
        {
            float da = Mathf.Max(0.01f, a.Distance), db = Mathf.Max(0.01f, b.Distance);
            return new CamState
            {
                Pivot = Vector3.LerpUnclamped(a.Pivot, b.Pivot, t),
                Yaw = a.Yaw + Mathf.DeltaAngle(a.Yaw, b.Yaw) * t,
                Pitch = Mathf.LerpUnclamped(a.Pitch, b.Pitch, t),
                Distance = da * Mathf.Pow(db / da, t),
            };
        }

        /// <summary>position から target を見る状態</summary>
        public static CamState LookAt(Vector3 position, Vector3 target, float fallbackYaw)
        {
            var d = target - position;
            float len = d.magnitude;
            if (len < 1e-5f) return new CamState { Pivot = target, Yaw = fallbackYaw, Pitch = 0f, Distance = 0.05f };
            var n = d / len;
            float yaw = new Vector2(n.x, n.z).sqrMagnitude > 1e-8f ? Mathf.Atan2(n.x, n.z) * Mathf.Rad2Deg : fallbackYaw;
            float pitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(n.y, -1f, 1f)) * Mathf.Rad2Deg, -89f, 89f);
            // fallbackYaw に近い表し方にそろえる(回った回数を保つ)
            yaw = fallbackYaw + Mathf.DeltaAngle(fallbackYaw, yaw);
            return new CamState { Pivot = target, Yaw = yaw, Pitch = pitch, Distance = len };
        }
    }

    /// <summary>
    /// カットの並び(VideoSettings.Cuts)から、動画の時刻 t のカメラと表情を計算する。シーンには触れない(同じ入力なら同じ結果)。
    /// カットは順につながる(前のカットの終わりのカメラから次が始まる)。見上げる だけは足元から始まる
    /// </summary>
    public sealed class VideoPlan
    {
        /// <summary>yaw の向きのまま、preset の構図にしたカメラ(顔アップ・全身)</summary>
        public delegate CamState Framer(float yaw, FramingPreset preset);

        struct Seg
        {
            public int Move, Face;
            public float Start, Seconds, Amount;
            public CamState S, E;
            public Vector3 CamPos, Low, High; // 見上げる
            public bool Linear;
        }

        readonly List<Seg> _segs = new List<Seg>();
        public float Duration { get; private set; }
        public int CutCount => _segs.Count;
        public CamState Start { get; private set; }

        /// <summary>表情を切り替える時間(秒。短いカットはカットの 40%)</summary>
        public const float FaceBlend = 0.8f;

        public static VideoPlan Build(VideoSettings v, CamState start, Framer framer, float groundY)
        {
            var plan = new VideoPlan { Start = start };
            var s = start;
            float t = 0f;
            if (v?.Cuts != null)
            {
                foreach (var cut in v.Cuts)
                {
                    if (cut == null) continue;
                    var seg = new Seg { Move = cut.Move, Face = cut.Face, Start = t, Seconds = Mathf.Max(0.01f, cut.Seconds), Amount = cut.Amount, S = s, E = s };
                    switch (cut.Move)
                    {
                        case VideoMove.Orbit:
                            seg.E.Yaw = s.Yaw + cut.Amount;
                            seg.Linear = Mathf.Abs(cut.Amount) >= 359.9f; // 1 周以上は等速(ループのつなぎ目が見えない)
                            break;
                        case VideoMove.TiltUp:
                        {
                            seg.CamPos = s.Position;
                            seg.High = s.Pivot;
                            float lowY = Mathf.Min(s.Pivot.y, groundY + 0.15f);
                            seg.Low = new Vector3(s.Pivot.x, Mathf.Lerp(s.Pivot.y, lowY, Mathf.Clamp01(cut.Amount)), s.Pivot.z);
                            break;
                        }
                        case VideoMove.PushIn:
                        case VideoMove.PullOut:
                        {
                            var preset = cut.Move == VideoMove.PushIn ? FramingPreset.Face : FramingPreset.FullBody;
                            var f = framer != null ? framer(s.Yaw, preset) : s;
                            f.Yaw = s.Yaw;
                            seg.E = CamState.Lerp(s, f, Mathf.Clamp01(cut.Amount));
                            break;
                        }
                    }
                    plan._segs.Add(seg);
                    t += seg.Seconds;
                    s = seg.E;
                }
            }
            plan.Duration = t;
            return plan;
        }

        static float Ease(float u) { u = Mathf.Clamp01(u); return u * u * (3f - 2f * u); }

        /// <summary>何番目のカットか(t が長さを超えたら最後)</summary>
        public int CutAt(float t)
        {
            for (int i = 0; i < _segs.Count; i++) if (t < _segs[i].Start + _segs[i].Seconds) return i;
            return _segs.Count - 1;
        }

        /// <summary>時刻 t のカメラ</summary>
        public CamState CameraAt(float t)
        {
            if (_segs.Count == 0) return Start;
            int i = CutAt(Mathf.Max(0f, t));
            var g = _segs[i];
            float u = Mathf.Clamp01((t - g.Start) / g.Seconds);
            switch (g.Move)
            {
                case VideoMove.Orbit:
                {
                    var c = g.S;
                    c.Yaw = g.S.Yaw + g.Amount * (g.Linear ? u : Ease(u));
                    return c;
                }
                case VideoMove.Swing:
                {
                    var c = g.S;
                    c.Yaw = g.S.Yaw + g.Amount * Mathf.Sin(u * Mathf.PI * 2f);
                    return c;
                }
                case VideoMove.TiltUp:
                {
                    if (u >= 1f) return g.E;
                    var target = Vector3.Lerp(g.Low, g.High, Ease(u));
                    return CamState.LookAt(g.CamPos, target, g.S.Yaw);
                }
                case VideoMove.PushIn:
                case VideoMove.PullOut:
                    return u >= 1f ? g.E : CamState.Lerp(g.S, g.E, Ease(u));
                default:
                    return g.S;
            }
        }

        /// <summary>
        /// 時刻 t の表情。original は始まりの表情(null = 無表情)、changeTo は「変える」の表情、strength は表情の強さ
        /// </summary>
        public (T clip, float strength) FaceAt<T>(float t, T original, T changeTo, float strength) where T : class
        {
            T current = original;
            T last = original; // 最後に見えていた表情(無表情へ弱めきった後も、強さ 0 でこれを返す)
            foreach (var g in _segs)
            {
                if (g.Face == VideoFace.Keep) continue;
                if (t < g.Start) break;
                T target = g.Face == VideoFace.Change ? changeTo : original;
                float w = Mathf.Min(FaceBlend, g.Seconds * 0.4f);
                float u = w > 1e-4f ? (t - g.Start) / w : 1f;
                if (u < 1f) return Blend(current, target, u, strength);
                current = target;
                if (target != null) last = target;
            }
            return current != null ? (current, strength) : (last, 0f);
        }

        static (T, float) Blend<T>(T a, T b, float u, float strength) where T : class
        {
            if (ReferenceEquals(a, b)) return (a, a != null ? strength : 0f);
            if (a == null) return (b, strength * Ease(u));
            if (b == null) return (a, strength * (1f - Ease(u)));
            return u < 0.5f ? (a, strength * (1f - Ease(u * 2f))) : (b, strength * Ease(u * 2f - 1f));
        }

        /// <summary>表情を変えるカットがあるか</summary>
        public bool ChangesFace
        {
            get { foreach (var g in _segs) if (g.Face == VideoFace.Change) return true; return false; }
        }
    }
}
