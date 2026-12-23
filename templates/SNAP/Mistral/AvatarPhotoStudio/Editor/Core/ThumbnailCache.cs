using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// ポーズのサムネイルをメモリとディスク(Library/AvatarPhotoStudio/Thumbnails/)に保存し、無いものは裏で順に生成する。
    ///
    /// - 鍵 = アバター × ポーズ(GUID と依存ハッシュ=中身が変われば変わる)× バージョン。どれかが変われば撮り直す
    /// - 生成は EditorApplication.update で 1 回に 1 枚だけ。かかった時間と同じだけ間を空けて、エディタが動く時間を残す
    /// - マウスでドラッグ中(カメラ操作など)は生成を止め、操作を優先する
    /// - 最近 Get された(=画面に見えている)ものを優先して生成する
    /// - Library 内なので Assets・バージョン管理・アップロードに影響せず、消しても再生成される
    /// </summary>
    public sealed class ThumbnailCache : IDisposable
    {
        const string Version = "v6"; // v6: ポーズで手足が動いても服が描かれる範囲に広げる
        const int RenderSize = 128;          // ポイント単位(実画素は HiDPI 用に 2 倍程度になる)
        const double MinGapSeconds = 0.02;   // 1 枚作ったら、少なくともこれだけ(かつ生成にかかった時間だけ)空ける
        const double StaleSeconds = 1.5;     // これより前に要求されたもの(画面外に出たもの)は後回し

        readonly Dictionary<string, Texture2D> _memory = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, (PoseEntry entry, double requested)> _pending = new Dictionary<string, (PoseEntry, double)>();
        readonly HashSet<string> _failed = new HashSet<string>();
        readonly Dictionary<string, string> _keys = new Dictionary<string, string>();   // ポーズの GUID → 鍵
        readonly HashSet<string> _notOnDisk = new HashSet<string>();                     // ディスクに無いと確認済みの鍵
        double _nextAt;
        readonly ThumbnailRenderer _renderer = new ThumbnailRenderer();
        readonly bool _expressions;

        /// <summary>expressions = true なら表情のサムネイル(顔のアップ)、false ならポーズのサムネイル(全身)</summary>
        public ThumbnailCache(bool expressions = false) { _expressions = expressions; }
        AvatarTarget _target = AvatarTarget.None;
        string _avatarKey = "";
        bool _hooked;

        /// <summary>新しいサムネイルができたとき(ウィンドウの再描画用)</summary>
        public event Action Updated;

        public int PendingCount => _pending.Count;

        static string Folder => Path.Combine(Directory.GetParent(Application.dataPath).FullName,
            "Library", "AvatarPhotoStudio", "Thumbnails");

        public void SetTarget(AvatarTarget target)
        {
            target = target ?? AvatarTarget.None;
            if (target.IsValid && _target.IsValid && target.Root == _target.Root) return;
            _target = target;
            _avatarKey = target.IsValid ? (_expressions ? "e" : "") + Hash(target.StableId) : "";
            _pending.Clear();
            _failed.Clear();
            _keys.Clear();
            _notOnDisk.Clear();
            _renderer.Invalidate();
            Hook(target.IsValid);
        }

        /// <summary>サムネイルを返す。まだ無ければ null を返し、生成を予約する</summary>
        public Texture2D Get(PoseEntry entry)
        {
            if (entry == null || !_target.IsValid) return null;
            string key = KeyOf(entry);
            if (key == null) return null;
            if (_memory.TryGetValue(key, out var tex) && tex != null) return tex;

            if (!_notOnDisk.Contains(key))
            {
                string file = Path.Combine(Folder, key + ".png");
                tex = File.Exists(file) ? LoadPng(file) : null;
                if (tex != null) { _memory[key] = tex; return tex; }
                _notOnDisk.Add(key);
            }

            if (!_failed.Contains(key)) _pending[key] = (entry, EditorApplication.timeSinceStartup);
            return null;
        }

        /// <summary>今のアバターのサムネイルを捨てて作り直す(アバターの見た目を変えたとき用)</summary>
        public void ClearCurrentAvatar()
        {
            if (string.IsNullOrEmpty(_avatarKey)) return;
            var removeKeys = new List<string>();
            foreach (var kv in _memory)
                if (kv.Key.StartsWith(_avatarKey, StringComparison.Ordinal)) removeKeys.Add(kv.Key);
            foreach (var k in removeKeys)
            {
                if (_memory[k] != null) UnityEngine.Object.DestroyImmediate(_memory[k]);
                _memory.Remove(k);
            }
            if (Directory.Exists(Folder))
            {
                foreach (var f in Directory.GetFiles(Folder, _avatarKey + "_*.png"))
                {
                    try { File.Delete(f); } catch (IOException) { }
                }
            }
            _pending.Clear();
            _failed.Clear();
            _keys.Clear();
            _notOnDisk.Clear();
            _renderer.Invalidate();
            Updated?.Invoke();
        }

        /// <summary>アセットが変わった(ポーズの中身が変わったかもしれない)→ 鍵を計算し直す</summary>
        public void OnProjectChanged()
        {
            _keys.Clear();
            _notOnDisk.Clear();
        }

        string KeyOf(PoseEntry entry)
        {
            if (string.IsNullOrEmpty(entry.Path)) return null;
            // 依存ハッシュの計算は毎回の描画では重いので、アセットが変わるまで覚えておく
            if (_keys.TryGetValue(entry.Guid, out string key)) return key;
            var dep = AssetDatabase.GetAssetDependencyHash(entry.Path);
            key = _avatarKey + "_" + Hash(entry.Guid + "|" + dep + "|" + Version);
            _keys[entry.Guid] = key;
            return key;
        }

        static string Hash(string s) => Hash128.Compute(s).ToString();

        void Hook(bool on)
        {
            if (on == _hooked) return;
            if (on) EditorApplication.update += Process;
            else EditorApplication.update -= Process;
            _hooked = on;
        }

        void Process()
        {
            if (_pending.Count == 0 || !_target.IsValid) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            if (GUIUtility.hotControl != 0) return; // ドラッグ中(カメラ操作・スライダー等)は操作を優先する

            double start = EditorApplication.timeSinceStartup;
            if (start < _nextAt) return;

            // 一番最近要求されたもの(=いま画面に見えているもの)から 1 枚だけ
            string bestKey = null; double best = double.MinValue;
            foreach (var kv in _pending)
                if (kv.Value.requested > best) { best = kv.Value.requested; bestKey = kv.Key; }
            if (bestKey == null || start - best > StaleSeconds) return; // 画面に見えているものは作り終えた

            var entry = _pending[bestKey].entry;
            _pending.Remove(bestKey);
            Generate(bestKey, entry);

            double end = EditorApplication.timeSinceStartup;
            _nextAt = end + Math.Max(MinGapSeconds, end - start);
            Updated?.Invoke(); // 失敗したときも再描画する(見えているものの要求が更新され、残りの生成が続く)
        }

        bool Generate(string key, PoseEntry entry)
        {
            try
            {
                var clip = entry.Clip;
                if (clip == null || !_renderer.Prepare(_target)) { _failed.Add(key); return false; }
                var tex = _expressions ? _renderer.RenderExpression(clip, RenderSize) : _renderer.Render(clip, 0f, RenderSize);
                if (tex == null) { _failed.Add(key); return false; }
                tex.hideFlags = HideFlags.HideAndDontSave;
                _memory[key] = tex;
                _notOnDisk.Remove(key);
                Directory.CreateDirectory(Folder);
                File.WriteAllBytes(Path.Combine(Folder, key + ".png"), tex.EncodeToPNG());
                return true;
            }
            catch (Exception e)
            {
                _failed.Add(key);
                Debug.LogWarning($"[SNAP] サムネイルを作れませんでした({entry.Name}): {e.Message}");
                return false;
            }
        }

        static Texture2D LoadPng(string file)
        {
            try
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
                if (tex.LoadImage(File.ReadAllBytes(file), true)) return tex;
                UnityEngine.Object.DestroyImmediate(tex);
            }
            catch (IOException) { }
            return null;
        }

        public void Dispose()
        {
            Hook(false);
            foreach (var t in _memory.Values) if (t != null) UnityEngine.Object.DestroyImmediate(t);
            _memory.Clear();
            _pending.Clear();
            _renderer.Dispose();
        }
    }
}
