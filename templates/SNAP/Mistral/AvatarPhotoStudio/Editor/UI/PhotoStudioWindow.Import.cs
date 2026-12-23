using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 取り込みの入口:
    ///   ・ポーズの一覧・プレビューへのドラッグ&ドロップ(.anim / FBX / .unitypackage。エクスプローラーからでもよい)
    ///   ・「取り込む…」ボタン
    ///   ・プレビューへ画像をドロップ → 背景の画像にする
    ///   ・プレビューへワールドのシーン(.unity)をドロップ → 背景のワールドにする
    ///   ・プレビューへ Hierarchy のアバターをドロップ → 被写体に加える
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        const string ImportFileFilter = "anim,fbx,unitypackage";

        void InitDrops()
        {
            _preview.DropHint = PreviewDropHint;
            _preview.Dropped = (objects, paths) =>
            {
                var avatar = DraggedSceneAvatar(objects);
                if (avatar != null) AddAvatarFromUser(avatar);
                else if (DroppedWorldScene(objects) is SceneAsset world) SetBackgroundWorld(world);
                else if (DropImporter.CarriesImage(objects, paths)) SetBackgroundImage(objects, paths);
                else ImportPoses(objects, paths);
            };
            _preview.DoubleClicked = OnPreviewDoubleClick;
            _grid.AcceptImports = true;
        }

        string PreviewDropHint(Object[] objects, string[] paths)
        {
            if (DraggedSceneAvatar(objects) != null)
                return _cast.Count == 0 ? "離すと、このアバターを撮影します"
                    : _cast.Count >= StudioSceneManager.MaxSubjects ? "離すと、選んでいる被写体をこのアバターと入れ替えます"
                    : "離すと、このアバターを被写体に加えます";
            if (DroppedWorldScene(objects) != null) return "離すと、このシーンをワールドとして背景にします";
            if (DropImporter.CarriesImage(objects, paths)) return "離すと、この画像を背景にします";
            if (DropImporter.CarriesPose(objects, paths)) return "離すと、ポーズを取り込んで当てます";
            return null;
        }

        void PickPoseFileToImport()
        {
            string file = EditorUtility.OpenFilePanelWithFilters("ポーズを取り込む", "",
                new[] { "ポーズ(.anim / FBX / .unitypackage)", ImportFileFilter, "すべて", "*" });
            if (string.IsNullOrEmpty(file)) return;
            ImportPoses(new Object[0], new[] { file });
        }

        void PickBackgroundImage()
        {
            string file = EditorUtility.OpenFilePanelWithFilters("背景の画像を選ぶ", "",
                new[] { "画像", "png,jpg,jpeg,tga,psd,tif,tiff,bmp,exr,hdr", "すべて", "*" });
            if (string.IsNullOrEmpty(file)) return;
            SetBackgroundImage(new Object[0], new[] { file });
        }

        /// <summary>ポーズを取り込んで一覧に加え、最初の 1 つを当てる</summary>
        void ImportPoses(Object[] objects, string[] paths)
        {
            var r = DropImporter.ImportPoses(objects, paths, clips =>
            {
                if (this == null) return;
                if (clips == null) return; // 取り込みをやめた
                AddImportedPoses(clips, null, true, true);
            });
            AddImportedPoses(r.Clips, r.Problems, !r.PackageStarted, false);
        }

        void AddImportedPoses(List<AnimationClip> clips, List<string> problems, bool reportEmpty, bool fromPackage)
        {
            _library.MarkDirty();
            PoseEntry first = null;
            int count = 0;
            foreach (var clip in clips.Where(c => c != null))
            {
                var entry = _library.FindByClip(clip);
                if (entry == null && _library.AddExtra(clip)) entry = _library.FindByClip(clip);
                if (entry == null) continue;
                count++;
                if (first == null) first = entry;
            }
            _settings.ExtraPoseGuids = _library.ExtraGuids.ToArray();
            SaveSettings();

            if (first != null)
            {
                _leftTab = LeftTab.Pose;
                _search = "";
                if (_target.IsValid) ApplyPose(first);
                _grid.ScrollTo(_library.Filter(_search), first.Guid);
                ShowNotification(new GUIContent(count == 1 ? $"「{first.Name}」を取り込みました" : $"{count} 件のポーズを取り込みました"), 2.0);
            }

            if (problems != null && problems.Count > 0)
                ShowMessage(string.Join("\n", problems.Distinct()), MessageType.Warning);
            else if (count == 0 && reportEmpty)
                ShowMessage(fromPackage
                    ? "パッケージに新しいポーズ(.anim)は入っていませんでした。"
                    : "取り込めるポーズが見つかりませんでした。.anim・アニメーション入りの FBX・.unitypackage を入れてください。", MessageType.Info);
            Repaint();
        }

        static SceneAsset DroppedWorldScene(Object[] objects) => (objects ?? new Object[0]).OfType<SceneAsset>().FirstOrDefault();

        /// <summary>ワールドのシーンを背景にする(背景のタブを開いて、立ち位置を決められるようにする)</summary>
        void SetBackgroundWorld(SceneAsset scene)
        {
            RecordSettingsUndoAction("ワールド「" + scene.name + "」", () => SetWorldScene(_settings, scene), markMoodModified: true);
            _tab = SettingsTab.Background;
            SaveSettings();
            RefreshPreview();
            ShowNotification(new GUIContent($"背景をワールド「{scene.name}」にしました"), 2.0);
        }

        /// <summary>画像を背景にする(背景のタブを開いて、合わせ方を選べるようにする)</summary>
        void SetBackgroundImage(Object[] objects, string[] paths)
        {
            var tex = DropImporter.ImportImage(objects, paths, out var problem);
            if (tex == null) { ShowMessage(problem ?? "画像を読み込めませんでした。", MessageType.Warning); return; }
            RecordSettingsUndoAction("背景画像「" + tex.name + "」", () =>
            {
                _settings.Background = BackgroundMode.Image;
                _settings.BackgroundTextureGuid = StudioSettings.GuidOf(tex);
            }, markMoodModified: true);
            _tab = SettingsTab.Background;
            SaveSettings();
            RefreshPreview();
            ShowNotification(new GUIContent($"背景を「{tex.name}」にしました"), 2.0);
        }

        // ---- ダブルクリック:ポーズ調整に入る・出る --------------------------------

        /// <summary>プレビューをダブルクリックしたとき。処理したら true(関節の操作に渡さない)</summary>
        bool OnPreviewDoubleClick(Rect frame, Camera cam, AvatarTarget avatar, Vector2 mouse)
        {
            if (!_adjustMode)
            {
                // 調整に入る。近くの関節があれば、それを選んで輪を出す
                var near = _handles.PickNearest(frame, cam, avatar, mouse, 48f);
                if (near != HumanBodyBones.LastBone) _handles.Selected = near;
                SetAdjustMode(true);
                return true;
            }
            if (_handles.IsOverHandle(frame, cam, avatar, mouse)) return false; // 関節・輪の上:ふつうの操作
            SetAdjustMode(false);
            return true;
        }

        /// <summary>
        /// ポーズ調整のオン・オフ。画面の並びが変わるので、次の描画の頭(Layout)で切り替える
        /// </summary>
        void SetAdjustMode(bool on)
        {
            _pendingAdjustMode = on;
            Repaint();
        }

        void ApplyPendingAdjustMode()
        {
            if (!_pendingAdjustMode.HasValue || Event.current.type != EventType.Layout) return;
            _adjustMode = _pendingAdjustMode.Value;
            _pendingAdjustMode = null;
            _handles.Enabled = _adjustMode;
            RefreshPreview();
        }

        /// <summary>Esc でポーズ調整を終わる</summary>
        void HandleAdjustKeys()
        {
            var e = Event.current;
            if (_adjustMode && e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && !EditorGUIUtility.editingTextField
                && GUIUtility.hotControl == 0)
            {
                SetAdjustMode(false);
                e.Use();
            }
        }

        /// <summary>ポーズ調整中にプレビューの上に出す帯(調整中だと分かるように、よく使うボタンをまとめる)</summary>
        void DrawAdjustBar()
        {
            if (!_adjustMode) return;
            var prev = GUI.backgroundColor;
            GUI.backgroundColor = new Color(1f, 0.7f, 0.3f);
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUI.backgroundColor = prev;
                GUILayout.Label(new GUIContent("ポーズ調整中", "ポーズ調整中\n" + AdjustHint), EditorStyles.boldLabel, Shrink(84f));
                string sel = _handles.Selected != HumanBodyBones.LastBone ? PoseHandles.LabelOf(_handles.Selected) : "関節をクリック";
                GUILayout.Label(sel, EditorStyles.miniLabel, Shrink());
                GUILayout.FlexibleSpace();
                EditorGUI.BeginChangeCheck();
                bool ik = GUILayout.Toggle(_ikMode, new GUIContent("IK", "IK\nオン:手首・足首のドラッグで、腕・脚ごと引っぱる\nオフ:手首・足首だけ回す"),
                    EditorStyles.toolbarButton, Shrink(30f));
                if (EditorGUI.EndChangeCheck()) { _ikMode = ik; _handles.IkEnabled = ik; }
                using (new EditorGUI.DisabledScope(PoseHandles.HandSideOf(_handles.Selected) == null))
                {
                    if (GUILayout.Button(new GUIContent("手に寄る", "選んでいる手のアップにする(指の関節を動かしやすく)\n全身に戻すときは下の「全身」"), EditorStyles.toolbarButton, Shrink()))
                        FocusSelectedHand();
                }
                if (GUILayout.Button(new GUIContent("左右反転", "今のポーズを左右反転(もう一度押すと戻る)"), EditorStyles.toolbarButton, Shrink()))
                    FlipPose();
                if (GUILayout.Button(new GUIContent("左右をそろえる ▾", "片方の腕・脚を反対側へ写して左右対称にする"), EditorStyles.toolbarDropDown, Shrink()))
                    ShowSymmetryMenu();
                using (new EditorGUI.DisabledScope(_boneOffsets.Count == 0 && !_mirror))
                {
                    if (GUILayout.Button(new GUIContent("リセット", "動かした関節・左右反転を全部戻す(Undo 可)"), EditorStyles.toolbarButton, Shrink()))
                        ClearAdjustments(true);
                }
                if (GUILayout.Button(new GUIContent("保存…", "今のポーズ(調整を含む)を .anim で保存して一覧に追加"), EditorStyles.toolbarButton, Shrink()))
                    NextUpdate.Run(SaveAdjustedPose);
                if (GUILayout.Button(new GUIContent("終了", "ポーズ調整を終わる(ダブルクリック・Esc でも)"), EditorStyles.toolbarButton, Shrink()))
                    SetAdjustMode(false);
            }
            GUI.backgroundColor = prev;
        }
    }
}
