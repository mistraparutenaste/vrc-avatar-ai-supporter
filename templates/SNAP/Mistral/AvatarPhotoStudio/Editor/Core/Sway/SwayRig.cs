using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影用の複製の揺れもの(髪・スカート・しっぽ・耳など)を、重力・風・ちょい引っぱりで「落ち着いた形」にする。
    ///
    /// 写真は 1 枚なので、時間を進める揺れの計算(行ったり来たり)はせず、骨の鎖を根元から順に
    /// 「ポーズのままの向き(元に戻ろうとする力 = Pull・Stiffness)」と「重力 + 風 + 引っぱりの力」がつり合う向きへ回す。
    /// 親の骨を回すと子は一緒に回るので、根元から先へ行くほど力の向きへ寄る(自然に垂れる・なびく)。
    /// 次に、コライダー(PhysBone のもの・脚と腕の自動のもの・床)から押し出す。
    /// - 決まった結果になる:同じ姿勢・同じ値・同じ種なら、いつ計算しても同じ形(プレビューと書き出しがそろう)
    /// - 元の姿勢から毎回計算し直す(Apply の前に、ポーズを当て直していること。Reapply は前回の計算前の向きに戻してから計算する)
    /// - 本物の PhysBone とまったく同じ揺れ方にはしない(似た形が目標)
    /// </summary>
    public sealed class SwayRig
    {
        sealed class Node
        {
            public Transform T;          // null = 末端の先に足した点
            public int Parent = -1;
            public readonly List<int> Children = new List<int>();
            public Vector3 TipLocal;     // 末端の先の点(親の骨から見た位置)
            public float Depth01;        // 根元 0 〜 先 1
            public Vector3 DefaultDir;   // 作った時点の、親からこの点への向き(アバターのルートから見た向き。Gravity Falloff 用)
            public bool Fixed;           // 体の骨(Humanoid)は回さない
            public int Exempt;           // 作った時点ですでに入っていた自動コライダー(ビット)。元の形を押し広げないように当てない
        }

        sealed class Chain
        {
            public SwayChainDef Def;
            public SwayGroup Group;
            public readonly List<Node> Nodes = new List<Node>();  // 根元から幅優先の順
            public int ExcludedAuto;                              // この鎖には当てない自動コライダー(ビット。袖の鎖に腕のものなど)
            public Quaternion[] Pre;                              // 前回計算する前の、骨のローカルの向き
            // 計算用の作業領域
            public Vector3[] RestPos, NewPos;
            public Quaternion[] RestRot, Delta;
            // 動画の追従:前のコマ・今のコマの、区間ごとの向き(ワールド)
            public Vector3[] PrevDir, CurDir;
            public bool HasPrev, HasCur;
        }

        struct Capsule { public Vector3 A, B; public float R; }

        // 自動のコライダー(脚・腕・胴)。体の骨 2 つと、骨の長さに対する半径の比。limb の骨より下にある鎖には当てない(LastBone = 階層では外さない)
        static readonly (HumanBodyBones a, HumanBodyBones b, HumanBodyBones limb, float ratio)[] AutoLimbs =
        {
            (HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftUpperLeg, 0.17f),
            (HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftUpperLeg, 0.12f),
            (HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightUpperLeg, 0.17f),
            (HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightUpperLeg, 0.12f),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftUpperArm, 0.14f),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.LeftUpperArm, 0.11f),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightUpperArm, 0.14f),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, HumanBodyBones.RightUpperArm, 0.11f),
            // 胴(腰から首):寝たときに髪・しっぽ・紐が背中や胸の中へ沈まないように。元の形で中に入っている点には当てない
            (HumanBodyBones.Hips, HumanBodyBones.Neck, HumanBodyBones.LastBone, 0.2f),
        };

        const float FloorMargin = 0.01f;   // 床から浮かせる最小の距離(m)
        const int CollisionPasses = 3;

        readonly Transform _root;
        readonly AvatarTarget _target;     // 体の骨(自動のコライダー・体の軸)。無くてもよい
        readonly List<Chain> _chains = new List<Chain>();
        readonly Capsule[] _auto = new Capsule[AutoLimbs.Length];
        readonly bool[] _autoValid = new bool[AutoLimbs.Length];
        readonly Vector3[] _anchorSum = new Vector3[SwayGroups.Count];
        readonly int[] _anchorCount = new int[SwayGroups.Count];
        readonly int[] _groupChains = new int[SwayGroups.Count];
        bool _applied;

        /// <summary>揺れものの本数</summary>
        public int ChainCount => _chains.Count;
        /// <summary>動かせる骨の数(末端の先の点を含む)</summary>
        public int NodeCount { get; private set; }
        /// <summary>読んだコライダーの数(重なりは 1 つ)</summary>
        public int ColliderCount { get; private set; }
        /// <summary>読めなかった部品の数</summary>
        public int Unreadable { get; private set; }
        /// <summary>計算した回数(重さの確認用)</summary>
        public int SolveCount { get; private set; }
        /// <summary>直近の計算にかかった時間(ミリ秒)</summary>
        public double LastSolveMs { get; private set; }

        /// <summary>部位ごとの本数</summary>
        public int GroupChainCount(SwayGroup g) => _groupChains[(int)g];

        /// <summary>直近の計算での、部位の毛先の平均の位置(プレビューの「引っぱる」点)。無ければ null</summary>
        public Vector3? Anchor(SwayGroup g)
        {
            int i = (int)g;
            return _applied && _anchorCount[i] > 0 ? _anchorSum[i] / _anchorCount[i] : (Vector3?)null;
        }

        /// <summary>部位ごとの鎖の名前(確認用)</summary>
        public IEnumerable<(string name, SwayGroup group, Transform root)> Chains
        {
            get { foreach (var c in _chains) yield return (c.Def.Name, c.Group, c.Def.Root); }
        }

        SwayRig(Transform root, AvatarTarget target)
        {
            _root = root;
            _target = target;
        }

        /// <summary>複製のアバターから作る(元の姿勢のときに呼ぶ:今の形を「元の形」として覚える)</summary>
        public static SwayRig Build(AvatarTarget target)
        {
            if (target == null || target.Root == null) return null;
            var defs = PhysBoneReader.Read(target.Root, out int unreadable);
            var rig = FromDefs(target.Root.transform, target, defs);
            rig.Unreadable = unreadable;
            return rig;
        }

        /// <summary>鎖の設定から作る(テスト用にも使う)。root はアバターのルート(向きの基準)</summary>
        public static SwayRig FromDefs(Transform root, AvatarTarget target, IEnumerable<SwayChainDef> defs)
        {
            var rig = new SwayRig(root, target != null && target.IsValid ? target : null);
            var colliders = new HashSet<SwayCollider>();
            rig.ComputeAutoColliders();
            foreach (var def in defs)
            {
                if (def == null || def.Root == null) continue;
                var chain = rig.BuildChain(def);
                if (chain == null) continue;
                rig._chains.Add(chain);
                rig._groupChains[(int)chain.Group]++;
                rig.NodeCount += chain.Nodes.Count;
                foreach (var c in def.Colliders) if (c != null) colliders.Add(c);
            }
            rig.ColliderCount = colliders.Count;
            return rig;
        }

        Chain BuildChain(SwayChainDef def)
        {
            var ignore = new HashSet<Transform>(def.Ignore);
            var humanoid = HumanoidBones();
            var chain = new Chain { Def = def, Group = def.Group ?? Classify(def) };
            chain.Nodes.Add(new Node { T = def.Root, Fixed = humanoid.Contains(def.Root) });
            int maxDepth = 0;
            var depth = new List<int> { 0 };
            for (int i = 0; i < chain.Nodes.Count; i++)
            {
                var n = chain.Nodes[i];
                if (n.T == null) continue;
                int added = 0;
                for (int k = 0; k < n.T.childCount; k++)
                {
                    var child = n.T.GetChild(k);
                    if (ignore.Contains(child)) continue;
                    var cn = new Node { T = child, Parent = i, Fixed = humanoid.Contains(child) };
                    n.Children.Add(chain.Nodes.Count);
                    chain.Nodes.Add(cn);
                    depth.Add(depth[i] + 1);
                    maxDepth = Mathf.Max(maxDepth, depth[i] + 1);
                    added++;
                }
                if (added > 0) continue;
                // 末端の骨:先に点を足す(PhysBone の Endpoint Position・Dynamic Bone の End Length)
                Vector3 tip;
                if (def.Endpoint != Vector3.zero) tip = def.Endpoint;
                else if (def.EndLength > 0f && n.Parent >= 0 && chain.Nodes[n.Parent].T != null)
                    tip = n.T.InverseTransformPoint(n.T.position + (n.T.position - chain.Nodes[n.Parent].T.position) * def.EndLength);
                else continue;
                if (tip.sqrMagnitude < 1e-12f) continue;
                n.Children.Add(chain.Nodes.Count);
                chain.Nodes.Add(new Node { T = null, Parent = i, TipLocal = tip });
                depth.Add(depth[i] + 1);
                maxDepth = Mathf.Max(maxDepth, depth[i] + 1);
            }
            if (chain.Nodes.Count < 2) return null;

            int count = chain.Nodes.Count;
            chain.RestPos = new Vector3[count];
            chain.NewPos = new Vector3[count];
            chain.RestRot = new Quaternion[count];
            chain.Delta = new Quaternion[count];
            chain.Pre = new Quaternion[count];
            chain.PrevDir = new Vector3[count];
            chain.CurDir = new Vector3[count];
            var inv = Quaternion.Inverse(_root.rotation);
            ReadRest(chain);
            for (int i = 0; i < count; i++)
            {
                var n = chain.Nodes[i];
                n.Depth01 = maxDepth > 0 ? (float)depth[i] / maxDepth : 0f;
                if (n.Parent >= 0) n.DefaultDir = inv * (chain.RestPos[i] - chain.RestPos[n.Parent]);
                for (int a = 0; a < AutoLimbs.Length; a++)
                    if (_autoValid[a] && Distance(chain.RestPos[i], _auto[a]) < _auto[a].R + NodeRadius(chain, n) + 0.005f) n.Exempt |= 1 << a;
            }
            for (int a = 0; a < AutoLimbs.Length; a++)
            {
                if (AutoLimbs[a].limb == HumanBodyBones.LastBone) continue;
                var limb = _target?.GetBone(AutoLimbs[a].limb);
                if (limb != null && def.Root.IsChildOf(limb)) chain.ExcludedAuto |= 1 << a;
            }
            return chain;
        }

        HashSet<Transform> HumanoidBones()
        {
            var set = new HashSet<Transform>();
            if (_target == null) return set;
            for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
            {
                var t = _target.GetBone(b);
                if (t != null) set.Add(t);
            }
            return set;
        }

        // ---- 部位の推定(名前から) -------------------------------------------------

        static readonly string[] HairWords = { "hair", "髪", "kami", "bang", "maegami", "ahoge", "twin", "pony", "ushiro", "yokogami", "osage", "front_h", "side_h", "back_h" };
        static readonly string[] TailWords = { "tail", "しっぽ", "尻尾", "shippo", "sippo" };
        static readonly string[] EarWords = { "ear", "耳", "mimi" };
        static readonly string[] ChestWords = { "breast", "bust", "oppai", "胸", "mune", "boob", "chichi" };
        static readonly string[] SkirtWords = { "skirt", "スカート", "hem", "dress", "frill", "フリル", "すそ", "裾", "coat", "cape", "mant", "マント", "cloak" };

        SwayGroup Classify(SwayChainDef def)
        {
            // 鎖の根元・部品の名前、その親(アバターのルートまで)の名前を順に見る。最初に分かった部位にする
            var names = new List<string> { def.Name };
            for (var t = def.Root; t != null && t != _root; t = t.parent) names.Add(t.name);
            foreach (var raw in names)
            {
                string n = raw.ToLowerInvariant();
                if (Any(n, HairWords) && !n.Contains("hairpin") && !n.Contains("hair_acc")) return SwayGroup.Hair;
                if (Any(n, TailWords)) return SwayGroup.Tail;
                if (Any(n, ChestWords)) return SwayGroup.Chest;
                if (Any(n, SkirtWords)) return SwayGroup.Skirt;
                if (Any(n, EarWords) && !n.Contains("earring") && !n.Contains("pierce")) return SwayGroup.Ears;
            }
            // 名前で分からないとき:頭の下なら髪、腰のすぐ下(背骨より下)ならすそ
            if (_target != null)
            {
                var head = _target.GetBone(HumanBodyBones.Head);
                if (head != null && def.Root.IsChildOf(head)) return SwayGroup.Hair;
                var hips = _target.GetBone(HumanBodyBones.Hips);
                var spine = _target.GetBone(HumanBodyBones.Spine);
                if (hips != null && def.Root.IsChildOf(hips) && (spine == null || !def.Root.IsChildOf(spine))
                    && !IsUnderLimb(def.Root)) return SwayGroup.Skirt;
            }
            return SwayGroup.Other;
        }

        bool IsUnderLimb(Transform t)
        {
            foreach (var b in new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg })
            {
                var limb = _target.GetBone(b);
                if (limb != null && t.IsChildOf(limb)) return true;
            }
            return false;
        }

        static bool Any(string s, string[] words)
        {
            foreach (var w in words) if (s.Contains(w)) return true;
            return false;
        }

        // ---- 計算 ----------------------------------------------------------------

        /// <summary>
        /// 今の姿勢(ポーズを当てた直後)から、揺れものを落ち着いた形にする。groundY は床の高さ(ワールド)
        /// </summary>
        public void Apply(SwayParams p, float groundY)
        {
            if (p == null) return;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            foreach (var c in _chains)
                for (int i = 0; i < c.Nodes.Count; i++)
                    if (c.Nodes[i].T != null) c.Pre[i] = c.Nodes[i].T.localRotation;
            Solve(p, groundY);
            _applied = true;
            SolveCount++;
            LastSolveMs = watch.Elapsed.TotalMilliseconds;
        }

        /// <summary>前回の計算の前の向きに戻してから、もう一度計算する(目線などで頭だけ回し直したとき)</summary>
        public void Reapply(SwayParams p, float groundY)
        {
            Restore();
            Apply(p, groundY);
        }

        /// <summary>骨を元の姿勢へ戻した(ポーズの当て直し):前回の計算の前の向きは使えなくなる</summary>
        public void Forget() => _applied = false;

        float _motionTime = float.NaN; // 追従で「今のコマ」として覚えている時刻

        /// <summary>動画の追従を忘れる(動画の始め・終わりに呼ぶ)</summary>
        public void ResetMotion()
        {
            _motionTime = float.NaN;
            foreach (var c in _chains) c.HasPrev = c.HasCur = false;
        }

        /// <summary>前回の計算の前の向き(ポーズのままの形)に戻す</summary>
        public void Restore()
        {
            if (!_applied) return;
            foreach (var c in _chains)
                for (int i = 0; i < c.Nodes.Count; i++)
                    if (c.Nodes[i].T != null) c.Nodes[i].T.localRotation = c.Pre[i];
            _applied = false;
        }

        void Solve(SwayParams p, float groundY)
        {
            Array.Clear(_anchorSum, 0, _anchorSum.Length);
            Array.Clear(_anchorCount, 0, _anchorCount.Length);
            if (p.BodyColliders) ComputeAutoColliders();
            else Array.Clear(_autoValid, 0, _autoValid.Length);

            var rootRot = _root.rotation;
            // 体の軸(広げる・すぼめるの基準):腰から頭へ
            Vector3 axisPoint = _root.position, axis = rootRot * Vector3.up;
            var hips = _target?.GetBone(HumanBodyBones.Hips);
            var head = _target?.GetBone(HumanBodyBones.Head);
            if (hips != null)
            {
                axisPoint = hips.position;
                if (head != null && (head.position - hips.position).sqrMagnitude > 1e-6f) axis = (head.position - hips.position).normalized;
            }

            // 動画の追従:時刻が進んだら、今のコマの形を「前のコマ」にする(同じ時刻で計算し直しても、遅れ方は変わらない)
            bool follow = p.Follow > 1e-4f && p.Time >= 0f;
            if (follow && p.Time != _motionTime)
            {
                foreach (var c in _chains)
                {
                    if (c.HasCur) Array.Copy(c.CurDir, c.PrevDir, c.CurDir.Length);
                    c.HasPrev = c.HasCur;
                    c.HasCur = false;
                }
                _motionTime = p.Time;
            }

            float windMag = p.Wind.magnitude;
            var windDir = windMag > 1e-6f ? p.Wind / windMag : Vector3.zero;
            var flutterAxis = windMag > 1e-6f ? Vector3.Cross(windDir, Vector3.up) : Vector3.zero;
            if (flutterAxis.sqrMagnitude < 1e-6f) flutterAxis = Vector3.Cross(windDir, rootRot * Vector3.forward);
            flutterAxis = flutterAxis.sqrMagnitude > 1e-8f ? flutterAxis.normalized : Vector3.zero;
            float turb = Mathf.Clamp01(p.Turbulence);

            for (int ci = 0; ci < _chains.Count; ci++)
            {
                var c = _chains[ci];
                var tweak = p.TweakOf(c.Group);
                if (tweak.Off) { AddAnchors(c, true); continue; }

                // 毛束ごとのばらつき(種で決まる)
                float yaw = (Rand(p.Seed, ci, 0) * 2f - 1f) * turb * 35f;
                float pitch = (Rand(p.Seed, ci, 1) * 2f - 1f) * turb * 15f;
                float strength = 1f + (Rand(p.Seed, ci, 2) * 2f - 1f) * turb * 0.4f;
                float phase = Rand(p.Seed, ci, 3) * Mathf.PI * 2f;
                if (p.Timed && windMag > 1e-6f)
                {
                    // 動画:毛先の波が進み、風が少し強弱する(動画の長さで整数回まわる)
                    float cycle = p.Time / p.Period;
                    int waves = Mathf.Max(1, Mathf.RoundToInt(p.Period / 1.4f));
                    int gusts = Mathf.Max(1, Mathf.RoundToInt(p.Period / 3.5f));
                    phase += waves * cycle * Mathf.PI * 2f;
                    strength *= 1f + (0.12f + 0.25f * turb) * Mathf.Sin((gusts * cycle + Rand(p.Seed, ci, 4)) * Mathf.PI * 2f);
                    yaw += Mathf.Sin((gusts * cycle + Rand(p.Seed, ci, 5)) * Mathf.PI * 2f) * turb * 12f;
                }
                var wind = windMag > 1e-6f
                    ? Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(pitch, flutterAxis) * p.Wind * strength
                    : Vector3.zero;
                var push = rootRot * tweak.Push;

                ReadRest(c);
                var def = c.Def;
                c.NewPos[0] = c.RestPos[0];
                for (int i = 0; i < c.Nodes.Count; i++)
                {
                    var n = c.Nodes[i];
                    var dParent = n.Parent >= 0 ? c.Delta[n.Parent] : Quaternion.identity;
                    if (n.T == null || n.Children.Count == 0) { c.Delta[i] = dParent; continue; }

                    // 子それぞれについて、力とつり合う向きを求める
                    Vector3 sumCarried = Vector3.zero, sumTarget = Vector3.zero;
                    Vector3 firstCarried = Vector3.zero, firstTarget = Vector3.zero;
                    for (int k = 0; k < n.Children.Count; k++)
                    {
                        int ch = n.Children[k];
                        var carried = dParent * (c.RestPos[ch] - c.RestPos[i]);
                        var target = SolveSegment(c, ch, c.NewPos[i], carried, p, wind, windMag * strength, flutterAxis, turb, phase, push,
                            tweak.Spread, axisPoint, axis, rootRot, groundY, follow);
                        if (follow) c.CurDir[ch] = target.sqrMagnitude > 1e-12f ? target.normalized : Vector3.zero;
                        if (k == 0) { firstCarried = carried; firstTarget = target; }
                        sumCarried += carried.normalized;
                        sumTarget += target.normalized;
                    }

                    Quaternion r;
                    if (n.Fixed) r = Quaternion.identity;
                    else if (n.Children.Count == 1 || def.MultiChild == 1) r = Quaternion.FromToRotation(firstCarried, firstTarget);
                    else if (i == 0 && def.MultiChild == 0) r = Quaternion.identity;
                    else r = sumCarried.sqrMagnitude > 1e-8f && sumTarget.sqrMagnitude > 1e-8f ? Quaternion.FromToRotation(sumCarried, sumTarget) : Quaternion.identity;

                    c.Delta[i] = r * dParent;
                    foreach (int ch in n.Children) c.NewPos[ch] = c.NewPos[i] + c.Delta[i] * (c.RestPos[ch] - c.RestPos[i]);
                }

                if (follow) c.HasCur = true;

                // 骨へ書き込む(根元から。子は親と一緒に動くので、向きだけ決めればよい)
                for (int i = 0; i < c.Nodes.Count; i++)
                {
                    var n = c.Nodes[i];
                    if (n.T != null && !n.Fixed) n.T.rotation = c.Delta[i] * c.RestRot[i];
                }
                AddAnchors(c, false);
            }
        }

        /// <summary>鎖の 1 区間(親 → 子 ch)の、落ち着いた向き(長さ付き)</summary>
        Vector3 SolveSegment(Chain c, int ch, Vector3 parentPos, Vector3 carried, SwayParams p, Vector3 wind, float windMag,
            Vector3 flutterAxis, float turb, float phase, Vector3 push, float spread, Vector3 axisPoint, Vector3 axis, Quaternion rootRot, float groundY,
            bool follow = false)
        {
            float len = carried.magnitude;
            if (len < 1e-6f) return carried;
            var n = c.Nodes[ch];
            var def = c.Def;
            float t = n.Depth01;
            var cd = carried / len;

            float pull = Mathf.Max(0f, def.Pull * Eval(def.PullCurve, t));
            float stiff = Mathf.Clamp01(def.Stiffness * Eval(def.StiffnessCurve, t));
            float grav = def.Gravity * Eval(def.GravityCurve, t) * p.Gravity;
            if (def.Advanced && def.GravityFalloff > 0f)
            {
                // Gravity Falloff:元の向き(アバターを置いた時点)のままなら重力を弱める。姿勢で向きが変わった分だけ重力が効く
                float falloff = Mathf.Clamp01(def.GravityFalloff * Eval(def.FalloffCurve, t));
                var defaultDir = rootRot * n.DefaultDir;
                float change = defaultDir.sqrMagnitude > 1e-10f
                    ? Mathf.Clamp01(Mathf.Abs(Vector3.Angle(cd, Vector3.down) - Vector3.Angle(defaultDir, Vector3.down)) / 90f) : 1f;
                grav *= 1f - falloff * (1f - change);
            }

            var force = Vector3.down * grav;
            if (windMag > 1e-6f)
            {
                force += wind * (0.6f + 0.4f * t);
                force += flutterAxis * (Mathf.Sin(t * Mathf.PI * 2.5f + phase) * turb * 0.35f * windMag);
            }
            force += push;
            if (Mathf.Abs(spread) > 1e-4f)
            {
                var v = parentPos + carried - axisPoint;
                var radial = v - axis * Vector3.Dot(v, axis);
                if (radial.sqrMagnitude > 1e-8f) force += radial.normalized * spread;
            }

            var dir = cd;
            float mag = force.magnitude;
            if (mag > 1e-6f)
            {
                var fdir = force / mag;
                // つり合う割合:1.1 は Gravity がそのまま「力の向きへ寄る割合」、1.0 は Pull・Stiffness との比
                float w = def.Version11 ? Mathf.Clamp01(mag) * (1f - 0.5f * stiff) : mag / (mag + pull + stiff + 1e-4f);
                w = Mathf.Clamp01(w * Mathf.Clamp01(p.Amount));
                float bend = Vector3.Angle(cd, fdir) * w;
                if (def.LimitType != 0) bend = Mathf.Min(bend, Mathf.Max(0f, def.MaxAngle * Eval(def.MaxAngleCurve, t)));
                dir = Vector3.RotateTowards(cd, fdir, bend * Mathf.Deg2Rad, 0f);
            }

            // 動画の追従:前のコマの向きから、力でつり合う向きへ一部だけ寄る(硬いほどよくついてくる)
            if (follow && c.HasPrev)
            {
                var prev = c.PrevDir[ch];
                if (prev.sqrMagnitude > 0.5f)
                {
                    float k = Mathf.Lerp(1f, 0.3f + 0.5f * stiff, Mathf.Clamp01(p.Follow));
                    dir = Vector3.Slerp(prev, dir, k);
                }
            }

            // コライダーから押し出す(押し出した後、骨の長さに戻す)
            float r = NodeRadius(c, n);
            var pos = parentPos + dir * len;
            for (int pass = 0; pass < CollisionPasses; pass++)
            {
                var before = pos;
                foreach (var col in def.Colliders) if (col != null && col.Transform != null) pos = PushOut(col, pos, r);
                for (int a = 0; a < AutoLimbs.Length; a++)
                {
                    int bit = 1 << a;
                    if (!_autoValid[a] || (c.ExcludedAuto & bit) != 0 || (n.Exempt & bit) != 0) continue;
                    pos = PushOutCapsule(_auto[a].A, _auto[a].B, _auto[a].R, pos, r, false);
                }
                var d = pos - parentPos;
                float min = groundY + Mathf.Max(r, FloorMargin);
                if (p.Floor && pos.y < min && min - parentPos.y >= len)
                {
                    // 親が床より骨 1 本ぶん以上も下(ポーズで体が床に沈んでいる):真上へ向けて、少しでも床の上へ出す
                    pos = parentPos + Vector3.up * len;
                }
                else if (p.Floor && pos.y < min)
                {
                    // 床:高さを床の上にそろえたまま、骨の長さになるよう水平に伸ばす(床に沿って寝かせる)
                    float dy = min - parentPos.y;
                    var h = new Vector3(d.x, 0f, d.z);
                    if (h.sqrMagnitude < 1e-10f) h = new Vector3(carried.x, 0f, carried.z);
                    if (h.sqrMagnitude < 1e-10f) h = rootRot * Vector3.forward;
                    h.y = 0f;
                    pos = parentPos + h.normalized * Mathf.Sqrt(Mathf.Max(0f, len * len - dy * dy)) + Vector3.up * dy;
                }
                else
                {
                    if (d.sqrMagnitude < 1e-12f) break;
                    pos = parentPos + d.normalized * len;
                }
                if ((pos - before).sqrMagnitude < 1e-10f) break;
            }
            return pos - parentPos;
        }

        /// <summary>動かせる点(根元以外)の今の位置と、その鎖の根元の位置(確認用)</summary>
        public IEnumerable<(Vector3 pos, Vector3 root, bool tip)> Points
        {
            get
            {
                foreach (var c in _chains)
                {
                    var root = c.Nodes[0].T.position;
                    for (int i = 1; i < c.Nodes.Count; i++) yield return (CurrentPos(c, i), root, c.Nodes[i].Children.Count == 0);
                }
            }
        }

        static float NodeRadius(Chain c, Node n) => Mathf.Max(0f, c.Def.Radius * Eval(c.Def.RadiusCurve, n.Depth01) * c.Def.Scale);

        void AddAnchors(Chain c, bool rest)
        {
            int g = (int)c.Group;
            for (int i = 0; i < c.Nodes.Count; i++)
            {
                if (c.Nodes[i].Children.Count > 0) continue;
                _anchorSum[g] += rest ? CurrentPos(c, i) : c.NewPos[i];
                _anchorCount[g]++;
            }
        }

        static Vector3 CurrentPos(Chain c, int i)
        {
            var n = c.Nodes[i];
            if (n.T != null) return n.T.position;
            var parent = c.Nodes[n.Parent].T;
            return parent != null ? parent.TransformPoint(n.TipLocal) : Vector3.zero;
        }

        /// <summary>今の(ポーズを当てた直後の)骨の位置・向きを読む</summary>
        static void ReadRest(Chain c)
        {
            for (int i = 0; i < c.Nodes.Count; i++)
            {
                var n = c.Nodes[i];
                if (n.T != null)
                {
                    c.RestPos[i] = n.T.position;
                    c.RestRot[i] = n.T.rotation;
                }
                else
                {
                    var parent = c.Nodes[n.Parent].T;
                    c.RestPos[i] = parent.TransformPoint(n.TipLocal);
                    c.RestRot[i] = parent.rotation;
                }
                c.Delta[i] = Quaternion.identity;
            }
        }

        void ComputeAutoColliders()
        {
            for (int a = 0; a < AutoLimbs.Length; a++)
            {
                _autoValid[a] = false;
                var ta = _target?.GetBone(AutoLimbs[a].a);
                var tb = _target?.GetBone(AutoLimbs[a].b);
                if (ta == null || tb == null) continue;
                float len = Vector3.Distance(ta.position, tb.position);
                if (len < 1e-4f) continue;
                _auto[a] = new Capsule { A = ta.position, B = tb.position, R = len * AutoLimbs[a].ratio };
                _autoValid[a] = true;
            }
        }

        // ---- 押し出し --------------------------------------------------------------

        static Vector3 PushOut(SwayCollider col, Vector3 p, float r)
        {
            var t = col.Transform;
            float scale = Mathf.Max(Mathf.Abs(t.lossyScale.x), Mathf.Max(Mathf.Abs(t.lossyScale.y), Mathf.Abs(t.lossyScale.z)));
            var center = t.TransformPoint(col.Position);
            var rot = t.rotation * col.Rotation;
            float radius = col.Radius * scale;
            switch (col.Shape)
            {
                case 2:
                {
                    var normal = rot * Vector3.up;
                    float d = Vector3.Dot(p - center, normal);
                    return d < r ? p + normal * (r - d) : p;
                }
                case 1:
                {
                    var axis = (rot * col.Axis).normalized;
                    float half = Mathf.Max(0f, col.Height * scale * 0.5f - radius);
                    return PushOutCapsule(center - axis * half, center + axis * half, radius, p, r, col.Inside);
                }
                default:
                    return PushOutCapsule(center, center, radius, p, r, col.Inside);
            }
        }

        static Vector3 PushOutCapsule(Vector3 a, Vector3 b, float radius, Vector3 p, float r, bool inside)
        {
            var closest = ClosestOnSegment(a, b, p);
            var v = p - closest;
            float d = v.magnitude;
            if (inside)
            {
                float max = Mathf.Max(0f, radius - r);
                return d > max ? closest + (d > 1e-6f ? v / d : Vector3.up) * max : p;
            }
            float min = radius + r;
            if (d >= min) return p;
            return closest + (d > 1e-6f ? v / d : Vector3.up) * min;
        }

        static float Distance(Vector3 p, Capsule c) => Vector3.Distance(p, ClosestOnSegment(c.A, c.B, p));

        static Vector3 ClosestOnSegment(Vector3 a, Vector3 b, Vector3 p)
        {
            var ab = b - a;
            float l2 = ab.sqrMagnitude;
            if (l2 < 1e-12f) return a;
            return a + ab * Mathf.Clamp01(Vector3.Dot(p - a, ab) / l2);
        }

        static float Eval(AnimationCurve c, float t) => c != null && c.length > 0 ? c.Evaluate(t) : 1f;

        /// <summary>種と番号で決まる 0〜1 の値</summary>
        static float Rand(int seed, int chain, int k)
        {
            unchecked
            {
                uint h = (uint)(seed * 73856093) ^ (uint)(chain * 19349663) ^ (uint)(k * 83492791) ^ 0x9E3779B9u;
                h ^= h >> 16; h *= 0x7feb352dU; h ^= h >> 15; h *= 0x846ca68bU; h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }
    }
}
