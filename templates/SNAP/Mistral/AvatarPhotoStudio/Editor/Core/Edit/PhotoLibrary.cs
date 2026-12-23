using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>写真の一覧の 1 枚</summary>
    public sealed class PhotoEntry
    {
        public string Path;
        public string Name;
        public DateTime Time;
        public long Size;
        public bool Derived;    // 仕上げで作った PNG(_edit・_sheet)
        public bool HasEdit;    // 編集内容(.json)がある

        public string Key => Path + "|" + Time.Ticks + "|" + Size;
    }

    /// <summary>
    /// 保存先フォルダの PNG を新しい順に並べ、サムネイルを作る。
    /// - フォルダは 2 秒ごとに見て、増えた・変わったら並べ直す(撮った写真がすぐ出る)
    /// - サムネイルはメモリと Library/AvatarPhotoStudio/PhotoThumbs/ に置く。無いものは 1 回の更新で 1 枚ずつ作る(エディタを固めない)
    /// </summary>
    public sealed class PhotoLibrary : IDisposable
    {
        const int ThumbSize = 256;
        const double PollSeconds = 2.0;
        const int MemoryLimit = 300;

        public string Folder { get; private set; } = "";
        public bool ShowDerived;
        public readonly List<PhotoEntry> Items = new List<PhotoEntry>();
        public event Action Updated;

        readonly Dictionary<string, Texture2D> _thumbs = new Dictionary<string, Texture2D>();
        readonly List<string> _order = new List<string>(); // 古い順(メモリの上限を超えたら古いものから捨てる)
        readonly Dictionary<string, PhotoEntry> _pending = new Dictionary<string, PhotoEntry>();
        readonly HashSet<string> _failed = new HashSet<string>();
        double _lastPoll;
        string _signature = "";

        static string CacheFolder => System.IO.Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Library", "AvatarPhotoStudio", "PhotoThumbs");

        public void SetFolder(string folder, bool showDerived)
        {
            folder = folder ?? "";
            if (folder == Folder && showDerived == ShowDerived) return;
            Folder = folder;
            ShowDerived = showDerived;
            _signature = "";
            Refresh();
        }

        /// <summary>今すぐ読み直す。変わったら true</summary>
        public bool Refresh()
        {
            _lastPoll = NowSeconds;
            var list = new List<PhotoEntry>();
            try
            {
                if (Directory.Exists(Folder))
                {
                    foreach (var fi in new DirectoryInfo(Folder).GetFiles("*.png"))
                    {
                        bool derived = PhotoEditDoc.IsDerived(fi.FullName);
                        if (derived && !ShowDerived) continue;
                        list.Add(new PhotoEntry
                        {
                            Path = fi.FullName, Name = System.IO.Path.GetFileNameWithoutExtension(fi.Name), Time = fi.LastWriteTime, Size = fi.Length,
                            Derived = derived, HasEdit = !derived && File.Exists(PhotoEditDoc.DocPath(fi.FullName)),
                        });
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[SNAP] 写真のフォルダを読めませんでした: " + e.Message); }
            list.Sort((a, b) => b.Time.CompareTo(a.Time));
            string sig = string.Join("\n", list.Select(e => e.Key + (e.HasEdit ? "e" : "")));
            if (sig == _signature) return false;
            _signature = sig;
            Items.Clear();
            Items.AddRange(list);
            return true;
        }

        /// <summary>時々フォルダを見直す(EditorApplication.update から)。変わったら true</summary>
        public bool Poll()
        {
            if (NowSeconds - _lastPoll < PollSeconds) return false;
            return Refresh();
        }

        static double NowSeconds => UnityEditor.EditorApplication.timeSinceStartup;

        public PhotoEntry Find(string path) => Items.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

        /// <summary>サムネイル(無ければ作る予約をして null)</summary>
        public Texture2D Thumb(PhotoEntry e)
        {
            if (e == null) return null;
            if (_thumbs.TryGetValue(e.Key, out var t) && t != null) return t;
            if (!_failed.Contains(e.Key)) _pending[e.Key] = e;
            return null;
        }

        /// <summary>予約されたサムネイルを 1 枚作る。作ったら true</summary>
        public bool Tick()
        {
            if (_pending.Count == 0) return false;
            var e = _pending.Values.First();
            _pending.Remove(e.Key);
            Texture2D thumb = null;
            try { thumb = LoadOrMake(e); }
            catch (Exception ex) { Debug.LogWarning($"[SNAP] サムネイルを作れませんでした({e.Name}): {ex.Message}"); }
            if (thumb == null) { _failed.Add(e.Key); return false; }
            _thumbs[e.Key] = thumb;
            _order.Add(e.Key);
            while (_order.Count > MemoryLimit)
            {
                if (_thumbs.TryGetValue(_order[0], out var old) && old != null) Object.DestroyImmediate(old);
                _thumbs.Remove(_order[0]);
                _order.RemoveAt(0);
            }
            Updated?.Invoke();
            return true;
        }

        public int PendingCount => _pending.Count;

        Texture2D LoadOrMake(PhotoEntry e)
        {
            string cache = System.IO.Path.Combine(CacheFolder, Hash(e.Key) + ".png");
            if (File.Exists(cache))
            {
                var t = NewDisplayTexture();
                if (t.LoadImage(File.ReadAllBytes(cache), false)) return t;
                Object.DestroyImmediate(t);
            }
            var full = PhotoComposer.LoadImage(e.Path, out _);
            if (full == null) return null;
            try
            {
                var small = Downscale(full, ThumbSize);
                try
                {
                    Directory.CreateDirectory(CacheFolder);
                    File.WriteAllBytes(cache, small.EncodeToPNG());
                    return PhotoComposer.ToDisplay(small, null);
                }
                finally { Object.DestroyImmediate(small); }
            }
            finally { Object.DestroyImmediate(full); }
        }

        static Texture2D NewDisplayTexture() => new Texture2D(2, 2, TextureFormat.RGBA32, false, false)
        {
            hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "PhotoStudio_PhotoThumb",
        };

        /// <summary>長辺が max 以下になるまで半分ずつ縮める(値はそのまま。リニア扱いの Texture2D を返す)</summary>
        public static Texture2D Downscale(Texture2D src, int max)
        {
            float scale = Mathf.Min(1f, max / (float)Mathf.Max(src.width, src.height));
            int tw = Mathf.Max(1, Mathf.RoundToInt(src.width * scale)), th = Mathf.Max(1, Mathf.RoundToInt(src.height * scale));
            var prev = RenderTexture.active;
            Texture from = src;
            RenderTexture cur = null;
            int w = src.width, h = src.height;
            while (w / 2 >= tw && h / 2 >= th)
            {
                w /= 2; h /= 2;
                var next = PhotoComposer.Temp(w, h);
                Graphics.Blit(from, next);
                PhotoComposer.Release(cur);
                cur = next; from = next;
            }
            var dst = PhotoComposer.Temp(tw, th);
            Graphics.Blit(from, dst);
            PhotoComposer.Release(cur);
            var tex = PhotoComposer.ReadBack(dst);
            PhotoComposer.Release(dst);
            RenderTexture.active = prev;
            return tex;
        }

        static string Hash(string s)
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                foreach (char c in s) { h ^= c; h *= 1099511628211UL; }
                return h.ToString("x16");
            }
        }

        public void Dispose()
        {
            foreach (var t in _thumbs.Values) if (t != null) Object.DestroyImmediate(t);
            _thumbs.Clear();
            _order.Clear();
            _pending.Clear();
        }
    }
}
