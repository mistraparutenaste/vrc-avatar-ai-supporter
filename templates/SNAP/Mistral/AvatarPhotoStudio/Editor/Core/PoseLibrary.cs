using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>ポーズ一覧の 1 件</summary>
    public sealed class PoseEntry
    {
        public string Guid;
        public string Path;
        public string Name;
        /// <summary>フォルダ外から D&D で足したもの</summary>
        public bool IsExtra;
        /// <summary>アバターから自動で見つけたもの(表情)</summary>
        public bool IsAuto;

        AnimationClip _clip;
        public AnimationClip Clip
        {
            get
            {
                if (_clip == null) _clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Path);
                return _clip;
            }
        }
    }

    /// <summary>
    /// ポーズ用フォルダ(サブフォルダ含む)の .anim と、D&D で追加した .anim をまとめて一覧にする。
    /// 表情の一覧にも使う(アバターから自動で見つけたもの + フォルダ + D&D。フォルダ内はシェイプキーを持つものだけ)。
    /// </summary>
    public sealed class PoseLibrary
    {
        readonly List<PoseEntry> _all = new List<PoseEntry>();
        readonly List<string> _extraGuids = new List<string>();
        readonly List<string> _autoGuids = new List<string>();

        /// <summary>フォルダ内と手動で追加したクリップをこの条件で絞る(null なら全部)</summary>
        public Func<AnimationClip, bool> Accept;
        string _folder = "";
        bool _dirty = true;
        string _filterSearch;
        List<PoseEntry> _filtered;

        public string Folder => _folder;
        public IReadOnlyList<string> ExtraGuids => _extraGuids;

        public void SetFolder(string folder)
        {
            folder = folder ?? "";
            if (folder == _folder) return;
            _folder = folder;
            _dirty = true;
        }

        public void SetExtraGuids(IEnumerable<string> guids)
        {
            _extraGuids.Clear();
            _extraGuids.AddRange(guids.Where(g => !string.IsNullOrEmpty(g)).Distinct());
            _dirty = true;
        }

        /// <summary>アバターから自動で見つけたクリップ(一覧から外せない)</summary>
        public void SetAutoGuids(IEnumerable<string> guids)
        {
            var list = guids?.Where(g => !string.IsNullOrEmpty(g)).Distinct().ToList() ?? new List<string>();
            if (list.SequenceEqual(_autoGuids)) return;
            _autoGuids.Clear();
            _autoGuids.AddRange(list);
            _dirty = true;
        }

        public int AutoCount => _autoGuids.Count;

        /// <summary>D&D で追加。追加したら true</summary>
        public bool AddExtra(AnimationClip clip)
        {
            if (clip == null || (Accept != null && !Accept(clip))) return false;
            string path = AssetDatabase.GetAssetPath(clip);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) return false;
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (_extraGuids.Contains(guid)) return false;
            _extraGuids.Add(guid);
            _dirty = true;
            return true;
        }

        public void RemoveExtra(string guid)
        {
            if (_extraGuids.Remove(guid)) _dirty = true;
        }

        public void MarkDirty() => _dirty = true;

        /// <summary>名前順の全件</summary>
        public IReadOnlyList<PoseEntry> All
        {
            get
            {
                if (_dirty) Rebuild();
                return _all;
            }
        }

        /// <summary>
        /// 検索語で絞り込んだ一覧(大文字小文字は区別しない。空白区切りで AND)。
        /// 毎回の描画で呼ばれるので、一覧と検索語が変わらない間は前回の結果を返す(書き換えないこと)
        /// </summary>
        public IReadOnlyList<PoseEntry> Filter(string search)
        {
            var all = All; // 必要なら作り直す(このとき前回の結果は捨てられる)
            search = search ?? "";
            if (_filtered != null && _filterSearch == search) return _filtered;
            if (string.IsNullOrWhiteSpace(search)) _filtered = all.ToList();
            else
            {
                var words = search.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries);
                _filtered = all.Where(e => words.All(w => e.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            }
            _filterSearch = search;
            return _filtered;
        }

        public PoseEntry FindByClip(AnimationClip clip)
        {
            if (clip == null) return null;
            string path = AssetDatabase.GetAssetPath(clip);
            return All.FirstOrDefault(e => e.Path == path);
        }

        void Rebuild()
        {
            _dirty = false;
            _filtered = null;
            _all.Clear();
            var seen = new HashSet<string>();

            if (!string.IsNullOrEmpty(_folder) && AssetDatabase.IsValidFolder(_folder))
            {
                foreach (var guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { _folder }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) continue; // FBX 内のクリップは対象外
                    if (Accept != null && !Accept(AssetDatabase.LoadAssetAtPath<AnimationClip>(path))) continue;
                    if (!seen.Add(guid)) continue;
                    _all.Add(Make(guid, path, false));
                }
            }

            foreach (var guid in _autoGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !seen.Add(guid)) continue;
                var e = Make(guid, path, false);
                e.IsAuto = true;
                _all.Add(e);
            }

            foreach (var guid in _extraGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || seen.Contains(guid)) continue;
                if (Accept != null && !Accept(AssetDatabase.LoadAssetAtPath<AnimationClip>(path))) continue;
                seen.Add(guid);
                _all.Add(Make(guid, path, true));
            }

            _all.Sort((a, b) => EditorUtility.NaturalCompare(a.Name, b.Name));
        }

        static PoseEntry Make(string guid, string path, bool extra) => new PoseEntry
        {
            Guid = guid,
            Path = path,
            Name = System.IO.Path.GetFileNameWithoutExtension(path),
            IsExtra = extra,
        };
    }
}
