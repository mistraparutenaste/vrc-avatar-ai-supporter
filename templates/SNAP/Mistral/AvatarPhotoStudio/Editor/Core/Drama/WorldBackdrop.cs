using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 背景の「ワールド」:ワールド用に作られたシーン(.unity)を、Hierarchy に出さずに撮影用シーンへ読み込む。
    ///
    /// - シーンファイルは「見えないシーン」として開き(EditorSceneManager.OpenPreviewScene。2022.3 では非公開なのでリフレクション)、
    ///   中身を撮影用シーンへ移してすぐ閉じる。今開いているシーン・Hierarchy・元のアバターには触れない。保存もしない
    /// - 焼き込んだ照明(ライトマップ)は、開くだけでは中身が空になる。各レンダラーの番号とずれはシーンに入っているので、
    ///   照明データ(LightingData)が参照しているライトマップの画像を集め、描く間だけ LightmapSettings に入れて戻す(BeginLightmaps / EndLightmaps)
    /// - ワールドに付いている操作パネル(Canvas)・カメラ・音・表示できない物(シェーダーの無いマテリアル)は隠す
    /// - アバターはワールドのライトプローブで照らされないことが多いので、アバターの位置からワールドを 6 方向に描いて
    ///   環境光(SH)を作り、アバターに当てる(ComputeAmbient)
    /// - 立ち位置:ワールドの中の点(WorldStand)が、ステージ(① の元のアバターの足元)に来るようにワールドの側を動かす
    /// </summary>
    public sealed class WorldBackdrop : IDisposable
    {
        GameObject _root;
        Scene _scene;
        string _loadedGuid;
        bool _loadedHideExtras;
        Renderer[] _renderers = Array.Empty<Renderer>();
        readonly List<Light> _lights = new List<Light>();
        readonly List<Renderer> _hiddenExtras = new List<Renderer>();
        readonly HashSet<Renderer> _hiddenExtrasSet = new HashSet<Renderer>();
        readonly List<GameObject> _hiddenObjects = new List<GameObject>();
        readonly RaycastHit[] _hitBuf = new RaycastHit[32];
        LightmapData[] _maps = Array.Empty<LightmapData>();
        bool _directional;
        Camera _probeCam;
        Bounds _localBounds;
        bool _localBoundsValid;

        // 環境光
        SphericalHarmonicsL2 _ambient;
        bool _ambientValid;
        Vector4 _ambientKey = new Vector4(float.NaN, 0f, 0f, 0f);
        Matrix4x4 _ambientRootKey;

        /// <summary>読み込めなかったときの理由(読み込めたら null)</summary>
        public string Error { get; private set; }

        /// <summary>注意(Bakery など。読み込めても出す)</summary>
        public string Notice { get; private set; }

        public bool Loaded => _root != null;
        public Material Skybox { get; private set; }
        public int LightmapCount => _maps.Length;
        public int HiddenCount => _hiddenExtras.Count + _hiddenObjects.Count;
        public IReadOnlyList<Renderer> Renderers => _renderers;
        public bool AmbientValid => _ambientValid;
        public SphericalHarmonicsL2 Ambient => _ambient;

        /// <summary>ワールドの、アバターも照らすライト(焼き込み専用でないもの)</summary>
        public bool HasLights => _lights.Any(l => l != null && l.gameObject.activeInHierarchy && l.intensity > 0f);

        /// <summary>ワールドのいちばん強い平行光(床の影の向きに使う)。無ければ null</summary>
        public Light MainLight => _lights.Where(l => l != null && l.gameObject.activeInHierarchy && l.type == LightType.Directional && l.intensity > 0f)
            .OrderByDescending(l => l.intensity).FirstOrDefault();

        public static string SceneName(string guid)
        {
            var path = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? "" : Path.GetFileNameWithoutExtension(path);
        }

        // ---- 毎回の更新 --------------------------------------------------------------

        /// <summary>
        /// 背景がワールドなら読み込んで(必要なときだけ)立ち位置に置き、そうでなければ隠す。
        /// 読み込み直したら true(影の地図などを作り直す合図)
        /// </summary>
        public bool Update(Scene scene, StudioSettings s, Pose stage, bool toolLights)
        {
            bool on = s != null && s.Background == BackgroundMode.World && !string.IsNullOrEmpty(s.WorldSceneGuid) && scene.IsValid();
            if (!on)
            {
                if (_root != null && _root.activeSelf) _root.SetActive(false);
                if (s != null && string.IsNullOrEmpty(s.WorldSceneGuid)) { Error = null; Notice = null; }
                return false;
            }

            bool reloaded = false;
            if (_loadedGuid != s.WorldSceneGuid || _scene != scene || (_root == null && Error == null))
            {
                Load(scene, s.WorldSceneGuid, s.WorldHideExtras);
                reloaded = true;
            }
            if (_root == null) return reloaded;
            if (_loadedHideExtras != s.WorldHideExtras) SetExtrasHidden(s.WorldHideExtras);
            if (!_root.activeSelf) _root.SetActive(true);

            // ワールドの中の WorldStand が、ステージ(アバターの足元)に来るように置く
            var rot = stage.rotation * Quaternion.Euler(0f, -s.WorldYaw, 0f);
            var pos = stage.position - rot * s.WorldStand;
            var t = _root.transform;
            if ((t.position - pos).sqrMagnitude > 1e-10f || Quaternion.Angle(t.rotation, rot) > 1e-3f)
                t.SetPositionAndRotation(pos, rot);

            // 「このツールのライト」のときは、ワールドのライトでアバターを照らさない
            foreach (var l in _lights) if (l != null && l.enabled == toolLights) l.enabled = !toolLights;
            return reloaded;
        }

        // ---- 読み込み ----------------------------------------------------------------

        static MethodInfo _openPreview;
        static bool _openPreviewSearched;

        static Scene OpenAsPreview(string path)
        {
            if (!_openPreviewSearched)
            {
                _openPreviewSearched = true;
                _openPreview = typeof(EditorSceneManager).GetMethod("OpenPreviewScene",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string) }, null);
            }
            if (_openPreview != null)
            {
                try { return (Scene)_openPreview.Invoke(null, new object[] { path }); }
                catch (Exception e) { Debug.LogWarning("[SNAP] ワールドを見えないシーンとして開けませんでした。別の方法で読み込みます: " + (e.InnerException ?? e).Message); }
            }
            // 代わり:いったん追加で開き、中身を見えないシーンへ移してすぐ閉じる(保存しない)
            // 今開いているシーンと同じ場合は上書き・閉鎖してしまうためフォールバックしない
            if (SceneManager.GetSceneByPath(path).IsValid())
                throw new InvalidOperationException("今開いているシーンと同じシーンは背景として読み込めません。");
            var preview = EditorSceneManager.NewPreviewScene();
            var added = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            foreach (var go in added.GetRootGameObjects()) SceneManager.MoveGameObjectToScene(go, preview);
            EditorSceneManager.CloseScene(added, true);
            return preview;
        }

        void Load(Scene scene, string guid, bool hideExtras)
        {
            Unload();
            _loadedGuid = guid;
            _scene = scene;
            Error = null;
            Notice = null;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Error = "ワールドのシーンが見つかりません。もう一度指定してください。";
                return;
            }

            Scene src = default;
            try
            {
                src = OpenAsPreview(path);
                if (!src.IsValid()) { Error = "ワールドのシーンを開けませんでした。"; return; }

                // 空(Skybox)はワールドのものを使う
                Unsupported.SetOverrideLightingSettings(src);
                try { Skybox = RenderSettings.skybox; }
                finally { Unsupported.RestoreOverrideLightingSettings(); }

                _root = EditorUtility.CreateGameObjectWithHideFlags("PhotoStudio_World", HideFlags.HideAndDontSave);
                SceneManager.MoveGameObjectToScene(_root, scene);
                foreach (var go in src.GetRootGameObjects())
                {
                    SceneManager.MoveGameObjectToScene(go, scene);
                    go.transform.SetParent(_root.transform, true);
                }
                foreach (var tr in _root.GetComponentsInChildren<Transform>(true)) tr.gameObject.hideFlags = HideFlags.HideAndDontSave;

                // 撮影に要らないものを止める
                foreach (var c in _root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                foreach (var a in _root.GetComponentsInChildren<AudioSource>(true)) a.enabled = false;
                foreach (var a in _root.GetComponentsInChildren<AudioListener>(true)) a.enabled = false;
                foreach (var l in _root.GetComponentsInChildren<Light>(true))
                {
                    if (l.lightmapBakeType == LightmapBakeType.Baked) { l.enabled = false; continue; } // ライトマップに焼き込み済み
                    if (l.enabled && l.gameObject.activeInHierarchy) _lights.Add(l);
                }

                _renderers = _root.GetComponentsInChildren<Renderer>(true);
                FindExtras();
                SetExtrasHidden(hideExtras);
                CollectLightmaps(path);
                _ambientValid = false;
                _ambientKey = new Vector4(float.NaN, 0f, 0f, 0f);
            }
            catch (Exception e)
            {
                Error = "ワールドを読み込めませんでした: " + e.Message;
                Debug.LogWarning("[SNAP] " + Error + "\n" + e);
                Unload();
                _loadedGuid = guid;
            }
            finally
            {
                if (src.IsValid()) EditorSceneManager.ClosePreviewScene(src);
            }
        }

        /// <summary>次の更新で読み込み直す(ボタン用。ワールドを作り直したとき)</summary>
        public void Reload() { Unload(); Error = null; }

        void Unload()
        {
            if (_root != null) Object.DestroyImmediate(_root);
            _root = null;
            _renderers = Array.Empty<Renderer>();
            _lights.Clear();
            _hiddenExtras.Clear();
            _hiddenExtrasSet.Clear();
            _hiddenObjects.Clear();
            _maps = Array.Empty<LightmapData>();
            _directional = false;
            Skybox = null;
            _ambientValid = false;
            _localBoundsValid = false;
            _loadedGuid = null;
        }

        /// <summary>隠す候補:操作パネル(Canvas)と、表示できない(シェーダーの無い・エラーの)マテリアルを使う物</summary>
        void FindExtras()
        {
            foreach (var canvas in _root.GetComponentsInChildren<Canvas>(true))
                if (canvas.isRootCanvas && canvas.gameObject.activeSelf) _hiddenObjects.Add(canvas.gameObject);
            foreach (var r in _renderers)
            {
                if (r == null || !r.enabled) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m != null && (m.shader == null || !m.shader.isSupported || m.shader.name == "Hidden/InternalErrorShader"))
                    { _hiddenExtras.Add(r); _hiddenExtrasSet.Add(r); break; }
                }
            }
        }

        void SetExtrasHidden(bool hide)
        {
            _loadedHideExtras = hide;
            foreach (var go in _hiddenObjects) if (go != null) go.SetActive(!hide);
            foreach (var r in _hiddenExtras) if (r != null) r.enabled = !hide;
            _ambientValid = false;
            _localBoundsValid = false;
        }

        // ---- ライトマップ ------------------------------------------------------------

        static readonly Regex LightingDataRe = new Regex(@"m_LightingDataAsset:\s*\{fileID:\s*-?\d+,\s*guid:\s*([0-9a-f]{32})");
        static readonly Regex LightmapNameRe = new Regex(@"^Lightmap-(\d+)_comp_(light|dir|shadowmask)$");

        void CollectLightmaps(string scenePath)
        {
            var byIndex = new SortedDictionary<int, LightmapData>();
            void Add(string assetPath)
            {
                var m = LightmapNameRe.Match(Path.GetFileNameWithoutExtension(assetPath));
                if (!m.Success) return;
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                if (tex == null) return;
                int i = int.Parse(m.Groups[1].Value);
                if (!byIndex.TryGetValue(i, out var d)) byIndex[i] = d = new LightmapData();
                switch (m.Groups[2].Value)
                {
                    case "light": d.lightmapColor = tex; break;
                    case "dir": d.lightmapDir = tex; break;
                    default: d.shadowMask = tex; break;
                }
            }

            // 1. 照明データが参照している画像(巨大な .unity 全体を読み込まず行単位で検索)
            string ldaPath = null;
            try
            {
                using (var sr = new StreamReader(scenePath))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (line.IndexOf("m_LightingDataAsset:", StringComparison.Ordinal) < 0) continue;
                        var m = LightingDataRe.Match(line);
                        if (m.Success) { ldaPath = AssetDatabase.GUIDToAssetPath(m.Groups[1].Value); break; }
                    }
                }
            }
            catch (IOException) { }
            if (!string.IsNullOrEmpty(ldaPath))
                foreach (var dep in AssetDatabase.GetDependencies(ldaPath, false)) Add(dep);

            // 2. 見つからなければ、シーンと同じ名前のフォルダ(Unity の既定の置き場所)
            if (byIndex.Count == 0)
            {
                var dir = Path.Combine(Path.GetDirectoryName(scenePath) ?? "", Path.GetFileNameWithoutExtension(scenePath)).Replace('\\', '/');
                if (AssetDatabase.IsValidFolder(dir))
                    foreach (var g in AssetDatabase.FindAssets("Lightmap- t:Texture2D", new[] { dir })) Add(AssetDatabase.GUIDToAssetPath(g));
            }

            // 3. Bakery(ftLightmapsStorage。スクリプトがプロジェクトにあるときだけ読める)
            if (byIndex.Count == 0 && TryBakery()) return;

            int max = byIndex.Count > 0 ? byIndex.Keys.Max() : -1;
            _maps = new LightmapData[max + 1];
            for (int i = 0; i <= max; i++) _maps[i] = byIndex.TryGetValue(i, out var d) ? d : new LightmapData();
            _directional = _maps.Any(d => d.lightmapDir != null);

            int lightmapped = _renderers.Count(r => r != null && r.lightmapIndex >= 0 && r.lightmapIndex < 0xFFFE);
            if (_maps.Length == 0 && lightmapped > 0)
                Notice = "ワールドの焼き込んだ照明(ライトマップ)が見つかりませんでした。Bakery で焼いたワールドなどでは、暗く・平たく写ることがあります。";
        }

        bool TryBakery()
        {
            var storage = _root.GetComponentsInChildren<MonoBehaviour>(true).FirstOrDefault(c => c != null && c.GetType().Name == "ftLightmapsStorage");
            if (storage == null) return false;
            using (var so = new SerializedObject(storage))
            {
                var maps = so.FindProperty("maps");
                var dirs = so.FindProperty("dirMaps");
                var masks = so.FindProperty("masks");
                var br = so.FindProperty("bakedRenderers");
                var bi = so.FindProperty("bakedIDs");
                var bs = so.FindProperty("bakedScaleOffset");
                if (maps == null || !maps.isArray || maps.arraySize == 0) return false;
                var list = new List<LightmapData>();
                for (int i = 0; i < maps.arraySize; i++)
                    list.Add(new LightmapData
                    {
                        lightmapColor = maps.GetArrayElementAtIndex(i).objectReferenceValue as Texture2D,
                        lightmapDir = dirs != null && dirs.isArray && i < dirs.arraySize ? dirs.GetArrayElementAtIndex(i).objectReferenceValue as Texture2D : null,
                        shadowMask = masks != null && masks.isArray && i < masks.arraySize ? masks.GetArrayElementAtIndex(i).objectReferenceValue as Texture2D : null,
                    });
                if (br != null && bi != null && bs != null && br.isArray)
                {
                    for (int i = 0; i < br.arraySize && i < bi.arraySize && i < bs.arraySize; i++)
                    {
                        if (!(br.GetArrayElementAtIndex(i).objectReferenceValue is Renderer r) || r == null) continue;
                        r.lightmapIndex = bi.GetArrayElementAtIndex(i).intValue;
                        r.lightmapScaleOffset = bs.GetArrayElementAtIndex(i).vector4Value;
                    }
                }
                _maps = list.ToArray();
                _directional = _maps.Any(d => d.lightmapDir != null);
                return true;
            }
        }

        public struct LightmapSwap
        {
            public bool Active;
            public LightmapData[] Maps;
            public LightmapsMode Mode;
        }

        /// <summary>描く間だけ、ワールドのライトマップを入れる(EndLightmaps で必ず戻す)</summary>
        public LightmapSwap BeginLightmaps()
        {
            if (_root == null || !_root.activeInHierarchy || _maps.Length == 0) return default;
            var swap = new LightmapSwap { Active = true, Maps = LightmapSettings.lightmaps, Mode = LightmapSettings.lightmapsMode };
            LightmapSettings.lightmapsMode = _directional ? LightmapsMode.CombinedDirectional : LightmapsMode.NonDirectional;
            LightmapSettings.lightmaps = _maps;
            return swap;
        }

        public static void EndLightmaps(LightmapSwap swap)
        {
            if (!swap.Active) return;
            LightmapSettings.lightmaps = swap.Maps ?? Array.Empty<LightmapData>();
            LightmapSettings.lightmapsMode = swap.Mode;
        }

        // ---- 立ち位置 ----------------------------------------------------------------

        /// <summary>立ち位置(ワールドの中の点)の真下の床の高さ。見つからなければ null</summary>
        /// <summary>直近の FloorBelow の調べ方(テスト・不具合調査用)</summary>
        public string LastFloorInfo { get; private set; } = "";

        public float? FloorBelow(Vector3 stand)
        {
            LastFloorInfo = "";
            if (_root == null) return null;
            var t = _root.transform;
            var origin = t.TransformPoint(stand + Vector3.up * 1.2f);
            var down = t.TransformDirection(Vector3.down);
            Physics.SyncTransforms();
            var phys = _root.scene.GetPhysicsScene();
            if (phys.IsValid())
            {
                // アバター側のコライダーや非表示オブジェクトを誤検出しないよう、ワールド配下のみを対象にする
                int n = phys.Raycast(origin, down, _hitBuf, 50f, ~0, QueryTriggerInteraction.Ignore);
                float bestPhys = float.MaxValue;
                Vector3 bestPoint = default;
                for (int i = 0; i < n; i++)
                {
                    var h = _hitBuf[i];
                    if (h.collider == null || !h.collider.transform.IsChildOf(t)) continue;
                    if (_loadedHideExtras && h.collider.TryGetComponent<Renderer>(out var hr) && _hiddenExtrasSet.Contains(hr)) continue;
                    if (h.distance < bestPhys) { bestPhys = h.distance; bestPoint = h.point; }
                }
                if (bestPhys < 50f)
                {
                    LastFloorInfo = $"origin={origin} physics=hit dist={bestPhys:0.00}";
                    return t.InverseTransformPoint(bestPoint).y;
                }
            }

            // コライダーが無い・撮影用シーンで当たらないとき:Terrain およびメッシュの三角形に直接当てる
            float bestDist = float.MaxValue;
            foreach (var ter in _root.GetComponentsInChildren<Terrain>(false))
            {
                if (ter == null || ter.terrainData == null) continue;
                var tp = ter.transform.position;
                var sz = ter.terrainData.size;
                if (origin.x < tp.x || origin.x > tp.x + sz.x || origin.z < tp.z || origin.z > tp.z + sz.z) continue;
                float hy = ter.SampleHeight(origin) + tp.y;
                float d = origin.y - hy;
                if (d > 1e-4f && d < bestDist) bestDist = d;
            }
            int cand = 0, tested = 0, unreadable = 0;
            foreach (var r in _renderers)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || !(r is MeshRenderer)) continue;
                var b = r.bounds;
                if (origin.x < b.min.x || origin.x > b.max.x || origin.z < b.min.z || origin.z > b.max.z || b.min.y > origin.y) continue;
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                cand++;
                if (mesh == null) continue;
                if (!mesh.isReadable) unreadable++;
                var m = r.transform.localToWorldMatrix;
                Vector3[] verts;
                try { verts = mesh.vertices; } catch { continue; }   // エディターでは読み書き不可のメッシュでも読める
                if (verts == null || verts.Length == 0) continue;
                tested++;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    var tris = mesh.GetTriangles(sub);
                    for (int k = 0; k + 2 < tris.Length; k += 3)
                    {
                        if (RayTriangle(origin, down, m.MultiplyPoint3x4(verts[tris[k]]), m.MultiplyPoint3x4(verts[tris[k + 1]]),
                                m.MultiplyPoint3x4(verts[tris[k + 2]]), out float d) && d < bestDist)
                            bestDist = d;
                    }
                }
            }
            LastFloorInfo = $"origin={origin} physics={phys.IsValid()} renderers={_renderers.Length} candidates={cand} meshesTested={tested} unreadable={unreadable} hitDist={(bestDist < float.MaxValue ? bestDist.ToString("0.00") : "none")}";
            if (bestDist < 50f) return t.InverseTransformPoint(origin + down * bestDist).y;
            return null;
        }

        /// <summary>レイと三角形の交差(両面)。当たれば距離</summary>
        static bool RayTriangle(Vector3 o, Vector3 dir, Vector3 a, Vector3 b, Vector3 c, out float dist)
        {
            dist = 0f;
            var e1 = b - a; var e2 = c - a;
            var p = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-9f) return false;
            float inv = 1f / det;
            var tv = o - a;
            float u = Vector3.Dot(tv, p) * inv;
            if (u < 0f || u > 1f) return false;
            var q = Vector3.Cross(tv, e1);
            float v = Vector3.Dot(dir, q) * inv;
            if (v < 0f || u + v > 1f) return false;
            dist = Vector3.Dot(e2, q) * inv;
            return dist > 1e-4f;
        }

        /// <summary>
        /// ワールドの主な範囲(立ち位置の目安)。遠景の板・海・空など遠く離れた物で広がらないように、
        /// 物の中心の中央値に近い 8 割だけで囲む。読み込んでいなければ原点まわり 10m
        /// </summary>
        public Bounds LocalBounds()
        {
            if (_root == null) return new Bounds(Vector3.zero, Vector3.one * 20f);
            if (_localBoundsValid) return _localBounds;
            var rootInv = _root.transform.worldToLocalMatrix;
            var items = new List<Bounds>();
            foreach (var r in _renderers)
            {
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                var lb = TransformBounds(rootInv * r.transform.localToWorldMatrix, r.localBounds);
                if (lb.size.magnitude > 500f) continue; // 海・空などの巨大な物
                items.Add(lb);
            }
            if (items.Count == 0)
            {
                _localBounds = new Bounds(Vector3.zero, Vector3.one * 20f);
                _localBoundsValid = true;
                return _localBounds;
            }
            float Median(IEnumerable<float> v) { var a = v.OrderBy(x => x).ToArray(); return a[a.Length / 2]; }
            var med = new Vector3(Median(items.Select(x => x.center.x)), Median(items.Select(x => x.center.y)), Median(items.Select(x => x.center.z)));
            var keep = items.OrderBy(x => (x.center - med).sqrMagnitude).Take(Mathf.Max(1, Mathf.CeilToInt(items.Count * 0.8f))).ToList();
            var b = keep[0];
            foreach (var x in keep) b.Encapsulate(x);
            _localBounds = b;
            _localBoundsValid = true;
            return _localBounds;
        }

        static Bounds TransformBounds(Matrix4x4 m, Bounds lb)
        {
            var c = m.MultiplyPoint3x4(lb.center);
            var e = lb.extents;
            var ax = new Vector3(Mathf.Abs(m.m00), Mathf.Abs(m.m10), Mathf.Abs(m.m20)) * e.x;
            var ay = new Vector3(Mathf.Abs(m.m01), Mathf.Abs(m.m11), Mathf.Abs(m.m21)) * e.y;
            var az = new Vector3(Mathf.Abs(m.m02), Mathf.Abs(m.m12), Mathf.Abs(m.m22)) * e.z;
            return new Bounds(c, (ax + ay + az) * 2f);
        }

        // ---- アバターに当てる環境光 ---------------------------------------------------

        /// <summary>at(アバターの体の中心)が前回から動いた・ワールドを置き直したときだけ、環境光を作り直す必要がある</summary>
        public bool NeedsAmbient(Vector3 at)
        {
            if (_root == null) return false;
            var key = new Vector4(Mathf.Round(at.x * 4f), Mathf.Round(at.y * 4f), Mathf.Round(at.z * 4f), 1f);
            return !_ambientValid || key != _ambientKey || _ambientRootKey != _root.transform.localToWorldMatrix;
        }

        /// <summary>
        /// アバターの位置からワールドを 6 方向に描き、環境光(SH)にする。
        /// 撮影用シーンの照明設定・ワールドのライトマップを入れた状態で呼ぶ。hide(アバターなど)は描かない
        /// </summary>
        public void ComputeAmbient(Scene scene, Vector3 at, IList<Renderer> hide)
        {
            if (_root == null) return;
            _ambientKey = new Vector4(Mathf.Round(at.x * 4f), Mathf.Round(at.y * 4f), Mathf.Round(at.z * 4f), 1f);
            _ambientRootKey = _root.transform.localToWorldMatrix;
            if (_probeCam == null)
            {
                var go = EditorUtility.CreateGameObjectWithHideFlags("PhotoStudio_WorldProbe", HideFlags.HideAndDontSave);
                SceneManager.MoveGameObjectToScene(go, scene);
                _probeCam = go.AddComponent<Camera>();
                _probeCam.enabled = false;
                _probeCam.fieldOfView = 90f;
                _probeCam.aspect = 1f;
                _probeCam.nearClipPlane = 0.05f;
                _probeCam.farClipPlane = 2000f;
                _probeCam.clearFlags = CameraClearFlags.Skybox;
                _probeCam.allowHDR = true;
                _probeCam.allowMSAA = false;
            }
            if (_probeCam.gameObject.scene != scene) SceneManager.MoveGameObjectToScene(_probeCam.gameObject, scene);
            _probeCam.scene = scene;

            const int N = 16;
            var rt = RenderTexture.GetTemporary(N, N, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            var read = new Texture2D(N, N, TextureFormat.RGBAHalf, false, true) { hideFlags = HideFlags.HideAndDontSave };
            var prevActive = RenderTexture.active;
            var prevForce = new bool[hide?.Count ?? 0];
            for (int i = 0; i < prevForce.Length; i++)
                if (hide[i] != null) { prevForce[i] = hide[i].forceRenderingOff; hide[i].forceRenderingOff = true; }
            var sh = new SphericalHarmonicsL2();
            try
            {
                var faces = new (Vector3 fwd, Vector3 up)[]
                {
                    (Vector3.right, Vector3.up), (Vector3.left, Vector3.up), (Vector3.forward, Vector3.up), (Vector3.back, Vector3.up),
                    (Vector3.up, Vector3.back), (Vector3.down, Vector3.forward),
                };
                foreach (var f in faces)
                {
                    var rot = Quaternion.LookRotation(f.fwd, f.up);
                    _probeCam.transform.SetPositionAndRotation(at, rot);
                    _probeCam.targetTexture = rt;
                    _probeCam.Render();
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, N, N), 0, 0, false);
                    read.Apply(false);
                    var px = read.GetPixels();
                    for (int y = 0; y < N; y++)
                    {
                        float v = (y + 0.5f) / N * 2f - 1f;
                        for (int x = 0; x < N; x++)
                        {
                            float u = (x + 0.5f) / N * 2f - 1f;
                            var c = px[y * N + x];
                            // NaN/Inf/負値で SH 全体が壊れるのを防ぎ、太陽などの極端な高輝度も抑える
                            float r = (float.IsNaN(c.r) || float.IsInfinity(c.r)) ? 0f : Mathf.Clamp(c.r, 0f, 4f);
                            float g = (float.IsNaN(c.g) || float.IsInfinity(c.g)) ? 0f : Mathf.Clamp(c.g, 0f, 4f);
                            float b = (float.IsNaN(c.b) || float.IsInfinity(c.b)) ? 0f : Mathf.Clamp(c.b, 0f, 4f);
                            float w = 1f + u * u + v * v;
                            float solid = 4f / (N * N) / (w * Mathf.Sqrt(w));
                            var dir = rot * new Vector3(u, v, 1f).normalized;
                            // Unity の SphericalHarmonicsL2.AddDirectionalLight は内部で 2×(16/17) 係数が入るため、
                            // 一様な明るさ L の環境が AddAmbientLight(L) と揃うよう立体角 / (2π) を重みにする
                            sh.AddDirectionalLight(dir, new Color(r, g, b, 1f), solid / (2f * Mathf.PI));
                        }
                    }
                }
                _ambient = sh;
                _ambientValid = true;
            }
            finally
            {
                _probeCam.targetTexture = null;
                RenderTexture.active = prevActive;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(read);
                for (int i = 0; i < prevForce.Length; i++) if (hide[i] != null) hide[i].forceRenderingOff = prevForce[i];
            }
        }

        public void Dispose()
        {
            Unload();
            if (_probeCam != null) Object.DestroyImmediate(_probeCam.gameObject);
            _probeCam = null;
        }
    }
}
