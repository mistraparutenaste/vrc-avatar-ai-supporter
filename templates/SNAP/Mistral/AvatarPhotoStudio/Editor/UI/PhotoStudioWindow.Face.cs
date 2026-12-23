using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// メインウィンドウの左「表情・目線」タブ。
    ///   表情 … アバターの FX の表情アニメ(自動)+ フォルダ + D&D の一覧。クリックで当てる。強さで加減できる
    ///   シェイプキーの微調整 … 顔のメッシュのシェイプキーを名前で探して、表情の上から値を決める
    ///   目線 … 顔と目を撮影カメラ(または、ほかの被写体の顔)の方へ向ける
    /// どれも撮影用の複製にだけ当たり、元のアバターのシェイプキー・骨は変わらない。
    /// 被写体が複数いるときは、選んでいる被写体にだけ当たる(強さ・目線も被写体ごと)。
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        const int MaxShapeRows = 40;
        string[] _faceShapeNames;
        SkinnedMeshRenderer _faceShapeNamesFor;

        void DrawFacePanel()
        {
            // 左の欄は幅が狭いので、ラベルを短めにしてスライダーが見えるようにする
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 64f;
            try { DrawFacePanelInner(); }
            finally { EditorGUIUtility.labelWidth = labelWidth; }
        }

        void DrawFacePanelInner()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("表情", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!_studio.Exists))
                {
                    if (GUILayout.Button(new GUIContent("カタログ…", "表情一覧シート・EX メニュー用アイコンを自動連写する"), EditorStyles.miniButton))
                        OpenExpressionCatalogDialog();
                }
                if (GUILayout.Button(new GUIContent("サムネイル更新", "表情のサムネイルを撮り直す(見た目を変えたとき)"), EditorStyles.miniButton))
                    _exprThumbs.ClearCurrentAvatar();
            }

            int auto = _exprLibrary.AutoCount;
            EditorGUILayout.LabelField(auto > 0 ? $"アバターの表情 {auto} 件(FX から自動で読み込み)" : "アバターの FX に表情は見つかりませんでした",
                EditorStyles.wordWrappedMiniLabel);
            DrawExpressionFolderField();
            _exprSearch = DrawSearchField(_exprSearch);

            var items = _exprLibrary.Filter(_exprSearch);
            Rect gridRect = GUILayoutUtility.GetRect(10f, 10f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            var r = _exprGrid.Draw(gridRect, items, _target.IsValid ? _exprThumbs : null, _appliedExprGuid, _settings.ThumbnailSize);
            if (r.Apply != null) ApplyExpression(r.Apply);
            if (r.DroppedClips != null)
            {
                int added = r.DroppedClips.Count(c => _exprLibrary.AddExtra(c));
                if (added < r.DroppedClips.Length)
                    ShowMessage("顔のシェイプキーを動かさない .anim(またはすでに一覧にあるもの)は追加しませんでした。", MessageType.Info);
                _settings.ExtraExpressionGuids = _exprLibrary.ExtraGuids.ToArray();
                SaveSettings();
                var first = r.DroppedClips.Select(c => _exprLibrary.FindByClip(c)).FirstOrDefault(e => e != null);
                if (added > 0 && first != null) { ApplyExpression(first); _exprGrid.ScrollTo(_exprLibrary.Filter(_exprSearch), first.Guid); }
            }
            if (r.DroppedFolder != null) SetExpressionFolder(r.DroppedFolder);
            var removed = _exprGrid.TakePendingRemove();
            if (removed != null)
            {
                _exprLibrary.RemoveExtra(removed.Guid);
                _settings.ExtraExpressionGuids = _exprLibrary.ExtraGuids.ToArray();
                SaveSettings();
            }

            if (_exprGrid.Selection.Count > 1)
                EditorGUILayout.LabelField($"{_exprGrid.Selection.Count} 件選択中(一括撮影できます)", EditorStyles.miniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                float strength = EditorGUILayout.Slider(new GUIContent("強さ", "表情のかかり具合(1:アニメどおり / 0:元の顔)"),
                    ActiveState.ExprStrength, 0f, 1f);
                if (EditorGUI.EndChangeCheck())
                {
                    RecordStateSliderUndo("表情の強さ");
                    ActiveState.ExprStrength = strength;
                    _settings.ExpressionStrength = strength; // 次に加える被写体の既定値
                    _pose.SetExpressionStrength(strength);
                }
                using (new EditorGUI.DisabledScope(_pose.Expression == null))
                {
                    if (GUILayout.Button("表情なし", EditorStyles.miniButton, GUILayout.Width(60f))) ApplyExpression(null);
                }
            }

            DrawShapeKeys();
            DrawGaze();
        }

        void ApplyExpression(PoseEntry entry, bool recordUndo = true)
        {
            var clip = entry?.Clip;
            if (entry != null && clip == null) { ShowMessage($"「{entry.Name}」を読み込めませんでした。", MessageType.Warning); return; }
            if (recordUndo)
            {
                FinishSettingsUndoBurst();
                Undo.RecordObject(this, entry != null ? "表情「" + entry.Name + "」" : "表情なし");
            }
            _pose.SetExpression(clip);
            _appliedExprGuid = entry?.Guid;
            Repaint();
        }

        void RefreshExpressionLibrary(bool force = false)
        {
            var root = _target.IsValid ? _target.Root : null;
            var face = AvatarClone.FindFaceMesh(root);
            string path = ExpressionSource.FacePath(root, face);
            var mesh = face != null ? face.sharedMesh : null;
            if (!force && !_expressionsStale && _facePath == path && _expressionMesh == mesh) return;

            _expressionsStale = false;
            _facePath = path;
            _expressionMesh = mesh;
            _exprLibrary.MarkDirty();
            _exprLibrary.SetAutoGuids(ExpressionSource.FindAvatarExpressionGuids(root, path, mesh));
            if (_appliedExprGuid != null && !ExpressionSource.MovesFace(_pose.Expression, path, mesh))
                ApplyExpression(null, recordUndo: false);
        }

        void DrawExpressionFolderField()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var current = string.IsNullOrEmpty(_settings.ExpressionFolder) ? null : AssetDatabase.LoadAssetAtPath<DefaultAsset>(_settings.ExpressionFolder);
                var picked = (DefaultAsset)EditorGUILayout.ObjectField(
                    new GUIContent("フォルダ", "表情の .anim のフォルダ(任意)。顔のシェイプキーを動かすものだけ追加"),
                    current, typeof(DefaultAsset), false);
                if (picked != current)
                {
                    string path = picked != null ? AssetDatabase.GetAssetPath(picked) : "";
                    if (picked != null && !AssetDatabase.IsValidFolder(path)) ShowMessage("フォルダを指定してください。", MessageType.Info);
                    else SetExpressionFolder(path);
                }
                if (GUILayout.Button("…", EditorStyles.miniButton, GUILayout.Width(24f)))
                {
                    string abs = EditorUtility.OpenFolderPanel("表情のフォルダを選ぶ", Application.dataPath, "");
                    if (!string.IsNullOrEmpty(abs))
                    {
                        string rel = ToAssetPath(abs);
                        if (rel == null) ShowMessage("プロジェクトの Assets 内のフォルダを選んでください。", MessageType.Warning);
                        else SetExpressionFolder(rel);
                    }
                }
            }
        }

        void SetExpressionFolder(string folder)
        {
            _settings.ExpressionFolder = folder ?? "";
            _exprLibrary.SetFolder(_settings.ExpressionFolder);
            SaveSettings();
            Repaint();
        }

        // ---- シェイプキーの微調整 ------------------------------------------------

        static void ApplyFaceShapesToPose(SubjectState st, PoseApplier pose)
        {
            if (pose == null) return;
            pose.ClearFaceShapes();
            if (st?.FaceShapes == null) return;
            foreach (var entry in st.FaceShapes)
                if (!string.IsNullOrEmpty(entry.Name)) pose.SetFaceShape(entry.Name, entry.Weight);
        }

        void SetActiveFaceShape(string name, float value)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (value < 0f)
            {
                FinishSettingsUndoBurst();
                Undo.RecordObject(this, "シェイプキーを戻す");
                ActiveState.FaceShapes.RemoveAll(e => e.Name == name);
                _pose.SetFaceShape(name, -1f);
                return;
            }
            RecordStateSliderUndo("シェイプキー調整");
            float clamped = Mathf.Clamp(value, 0f, 100f);
            int idx = ActiveState.FaceShapes.FindIndex(e => e.Name == name);
            var entry = new FaceShapeEntry { Name = name, Weight = clamped };
            if (idx >= 0) ActiveState.FaceShapes[idx] = entry;
            else ActiveState.FaceShapes.Add(entry);
            _pose.SetFaceShape(name, clamped);
        }

        void ClearActiveFaceShapes()
        {
            if (ActiveState.FaceShapes.Count == 0 && _pose.FaceShapes.Count == 0) return;
            FinishSettingsUndoBurst();
            Undo.RecordObject(this, "シェイプキーを全部戻す");
            ActiveState.FaceShapes.Clear();
            _pose.ClearFaceShapes();
        }

        void DrawShapeKeys()
        {
            var shapes = _pose.FaceShapes;
            _shapesOpen = EditorGUILayout.Foldout(_shapesOpen,
                shapes.Count > 0 ? $"シェイプキーの微調整({shapes.Count} 件)" : "シェイプキーの微調整", true);
            if (!_shapesOpen) return;

            var face = _studio.Clone?.FaceMesh;
            if (face == null || face.sharedMesh == null)
            {
                EditorGUILayout.LabelField("シェイプキーのある顔のメッシュが見つかりません。", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            if (_faceShapeNamesFor != face)
            {
                var mesh = face.sharedMesh;
                _faceShapeNames = Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).ToArray();
                _faceShapeNamesFor = face;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _shapeSearch = DrawSearchField(_shapeSearch);
                using (new EditorGUI.DisabledScope(shapes.Count == 0))
                {
                    if (GUILayout.Button(new GUIContent("全部戻す", "微調整をやめて表情どおりに戻す"), EditorStyles.miniButton, GUILayout.Width(60f)))
                        ClearActiveFaceShapes();
                }
            }

            // 検索語があればそれに合うもの、無ければ微調整中のものだけを出す
            IEnumerable<string> names = string.IsNullOrWhiteSpace(_shapeSearch)
                ? _faceShapeNames.Where(n => shapes.ContainsKey(n))
                : _faceShapeNames.Where(n => n.IndexOf(_shapeSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            var list = names.Take(MaxShapeRows + 1).ToList();
            if (list.Count == 0)
            {
                EditorGUILayout.LabelField(string.IsNullOrWhiteSpace(_shapeSearch)
                    ? $"名前で探してください(例: blink、mouth、あ)。{_faceShapeNames.Length} 件あります。"
                    : "見つかりません。", EditorStyles.wordWrappedMiniLabel);
                return;
            }

            _shapeScroll = EditorGUILayout.BeginScrollView(_shapeScroll, GUILayout.MaxHeight(150f));
            foreach (var name in list.Take(MaxShapeRows))
            {
                int index = face.sharedMesh.GetBlendShapeIndex(name);
                bool overridden = shapes.TryGetValue(name, out float value);
                if (!overridden) value = face.GetBlendShapeWeight(index);
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    var label = new GUIContent(name, name);
                    float v = EditorGUILayout.Slider(label, value, 0f, 100f);
                    if (EditorGUI.EndChangeCheck()) SetActiveFaceShape(name, v);
                    using (new EditorGUI.DisabledScope(!overridden))
                    {
                        if (GUILayout.Button(new GUIContent("×", "微調整をやめる"), EditorStyles.miniButton, GUILayout.Width(20f)))
                            SetActiveFaceShape(name, -1f);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
            if (list.Count > MaxShapeRows)
                EditorGUILayout.LabelField($"ほかにもあります。名前をもう少し入れて絞ってください。", EditorStyles.miniLabel);
        }

        // ---- 目線 ----------------------------------------------------------------

        void DrawGaze()
        {
            EditorGUILayout.Space(4f);
            GUILayout.Label("目線", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            var st = ActiveState;
            bool many = _cast.Count >= 2;
            bool on = EditorGUILayout.ToggleLeft(many
                    ? new GUIContent("目線を向ける", "目線を向ける\nオン:顔と目を「見る先」へ向ける(カメラ・相手が動くとついてくる)\nオフ:ポーズの向きのまま")
                    : new GUIContent("カメラを見る", "カメラを見る\nオン:顔と目をカメラへ向ける(カメラを動かすとついてくる)\nオフ:ポーズの向きのまま"),
                st.GazeOn);
            float head, eyes;
            int at = st.GazeAt;
            using (new EditorGUI.DisabledScope(!on))
            {
                if (many) at = DrawGazeTargetPopup(at);
                head = EditorGUILayout.Slider(new GUIContent("顔の向き", "顔を見る先へ向ける量(0:ポーズのまま)"), st.GazeHead, 0f, 1f);
                eyes = EditorGUILayout.Slider(new GUIContent("目", "目を見る先へ向ける量"), st.GazeEyes, 0f, 1f);
            }
            if (EditorGUI.EndChangeCheck())
            {
                RecordStateSliderUndo("目線");
                st.GazeOn = on;
                st.GazeHead = head;
                st.GazeEyes = eyes;
                st.GazeAt = at;
                // 次に加える被写体の既定値
                _settings.GazeOn = on;
                _settings.GazeHead = head;
                _settings.GazeEyes = eyes;
                _pose.SetGaze(on, head, eyes);
                UpdateGazeTargets();
            }
            if (on && _studio.Clone != null && _studio.Clone.Target.GetBone(HumanBodyBones.LeftEye) == null)
                EditorGUILayout.LabelField("このアバターには目のボーンが無いため、顔の向きだけ変わります。", EditorStyles.wordWrappedMiniLabel);
        }
    }
}
