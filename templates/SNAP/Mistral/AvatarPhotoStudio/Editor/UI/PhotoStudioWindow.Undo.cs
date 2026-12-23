using System;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 色・光・影・背景・効果・演出・雰囲気・揺れなどの設定変更を Unity の Undo / Redo に載せる仕組みと、
    /// Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z (macOS: Cmd+Z / Cmd+Shift+Z / Cmd+Y) のショートカット処理。
    /// スライダーのドラッグや ColorPicker の連続変更は 1 回の操作(1 Undo ステップ)にまとめる。
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        const double ColorPickerBurstWindowSec = 0.7;
        const double TextFieldBurstWindowSec = 2.0;

        // Unity の Undo スタックに乗る設定スナップショット(再コンパイル・Undo/Redo で復元される)
        [SerializeField] string _settingsUndoJson = "";

        // 実行時トラッキング(現在の _settings に反映済みの値と、連続ドラッグのグループ)
        string _lastAppliedSettingsJson = "";
        int _settingsUndoGroup = -1;
        int _settingsUndoHotControl;
        int _settingsUndoKbControl;
        bool _settingsUndoColorPicker;
        double _settingsUndoLastTime;
        string _pendingSettingsUndoLabel;

        // SubjectState 系のスライダー(表情の強さ・シェイプキー・目線)を 1 ドラッグ = 1 ステップにまとめるグループ
        int _stateSliderUndoGroup = -1;
        int _stateSliderHotControl;

        void InitSettingsUndo()
        {
            string snap = _settings != null ? _settings.CaptureUndoSnapshot() : "";
            _settingsUndoJson = snap;
            _lastAppliedSettingsJson = snap;
            _settingsUndoGroup = -1;
            _settingsUndoHotControl = 0;
            _settingsUndoKbControl = 0;
            _settingsUndoColorPicker = false;
            _pendingSettingsUndoLabel = null;
            _stateSliderUndoGroup = -1;
            _stateSliderHotControl = 0;
        }

        /// <summary>進行中のドラッグ / ColorPicker の Undo グループを閉じる</summary>
        void FinishSettingsUndoBurst()
        {
            if (_settingsUndoGroup >= 0)
            {
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(_settingsUndoGroup);
                _settingsUndoGroup = -1;
            }
            _settingsUndoHotControl = 0;
            _settingsUndoKbControl = 0;
            _settingsUndoColorPicker = false;

            if (_stateSliderUndoGroup >= 0)
            {
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(_stateSliderUndoGroup);
                _stateSliderUndoGroup = -1;
            }
            _stateSliderHotControl = 0;
        }

        /// <summary>エディタのアイドル更新で、ウィンドウ外でマウスを離したドラッグも確実に閉じる</summary>
        void PollSettingsUndoBurstEnd()
        {
            if (GUIUtility.hotControl == 0)
            {
                if (_settingsUndoHotControl != 0) FinishSettingsUndoBurst();
                else if (_stateSliderHotControl != 0) FinishSettingsUndoBurst();
                else if (_settingsUndoColorPicker && EditorApplication.timeSinceStartup - _settingsUndoLastTime >= ColorPickerBurstWindowSec)
                    FinishSettingsUndoBurst();
            }
        }

        /// <summary>ボタンや非同期処理から設定をまとめて変えるとき、1 ステップの Undo として記録する</summary>
        void RecordSettingsUndoAction(string label, Action edit, bool markMoodModified = false)
        {
            if (_settings == null || edit == null) return;
            FinishSettingsUndoBurst();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.RecordObject(this, label);
            Undo.SetCurrentGroupName(label);
            edit();
            string next = _settings.CaptureUndoSnapshot();
            _settingsUndoJson = next;
            _lastAppliedSettingsJson = next;
            if (markMoodModified && !string.IsNullOrEmpty(_settings.MoodName)) _moodModified = true;
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(group);
        }

        /// <summary>PreviewPanel のドラッグ・ホイールから呼ばれるカメラ Undo 記録(グループ管理は PreviewPanel 側)</summary>
        void RecordCameraUndo(string label)
        {
            Undo.RecordObject(this, label);
        }

        /// <summary>単発ボタン(全身/上半身/顔アップ/Scene ビューに合わせる/プリセット呼び出し等)のカメラ Undo を独立グループで記録する</summary>
        void RecordDiscreteCameraUndo(string label)
        {
            FinishSettingsUndoBurst();
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(label);
            Undo.RecordObject(this, label);
        }

        /// <summary>
        /// SubjectState のスライダー(表情の強さ・シェイプキー・目線など)の変更前に呼ぶ。
        /// 同じスライダーのドラッグ中は 1 つの Undo グループにまとめる。
        /// </summary>
        void RecordStateSliderUndo(string label)
        {
            int hot = GUIUtility.hotControl;
            bool same = _stateSliderUndoGroup >= 0 && hot != 0 && hot == _stateSliderHotControl;
            if (!same)
            {
                if (_stateSliderUndoGroup >= 0)
                {
                    Undo.FlushUndoRecordObjects();
                    Undo.CollapseUndoOperations(_stateSliderUndoGroup);
                }
                Undo.IncrementCurrentGroup();
                _stateSliderUndoGroup = Undo.GetCurrentGroup();
                _stateSliderHotControl = hot;
                Undo.SetCurrentGroupName(label);
            }
            Undo.RecordObject(this, label);
            if (same)
                Undo.CollapseUndoOperations(_stateSliderUndoGroup);
        }

        /// <summary>
        /// OnGUI の末尾で _settings の変化を検知して Unity Undo に記録する。
        /// スライダーの連続ドラッグ・ColorPicker の連続調整・数値欄入力は自動で 1 ステップにまとめる。
        /// 変化があれば true を返す。
        /// </summary>
        bool CommitSettingsUndoIfChanged(bool isColorPicker, int hotBefore, int hotAfter, bool allowMarkMoodMod)
        {
            if (_settings == null) return false;
            string current = _settings.CaptureUndoSnapshot();
            if (current == _lastAppliedSettingsJson)
            {
                if (hotAfter == 0 && !isColorPicker && !EditorGUIUtility.editingTextField
                    && (_settingsUndoHotControl != 0 || _settingsUndoKbControl != 0))
                    FinishSettingsUndoBurst();
                return false;
            }

            double now = EditorApplication.timeSinceStartup;
            int activeHot = hotAfter != 0 ? hotAfter : hotBefore;
            int kb = EditorGUIUtility.editingTextField ? GUIUtility.keyboardControl : 0;

            bool sameControl = _settingsUndoGroup >= 0 && activeHot != 0 && activeHot == _settingsUndoHotControl && !_settingsUndoColorPicker;
            bool samePicker = _settingsUndoGroup >= 0 && isColorPicker && _settingsUndoColorPicker
                              && (now - _settingsUndoLastTime) < ColorPickerBurstWindowSec;
            bool sameText = _settingsUndoGroup >= 0 && kb != 0 && kb == _settingsUndoKbControl
                            && (now - _settingsUndoLastTime) < TextFieldBurstWindowSec;
            bool continuing = sameControl || samePicker || sameText;

            string label = !string.IsNullOrEmpty(_pendingSettingsUndoLabel)
                ? _pendingSettingsUndoLabel
                : DefaultSettingsUndoLabel();
            _pendingSettingsUndoLabel = null;

            if (!continuing)
            {
                FinishSettingsUndoBurst();
                Undo.IncrementCurrentGroup();
                _settingsUndoGroup = Undo.GetCurrentGroup();
                _settingsUndoHotControl = isColorPicker ? 0 : activeHot;
                _settingsUndoKbControl = isColorPicker ? 0 : kb;
                _settingsUndoColorPicker = isColorPicker;
                Undo.SetCurrentGroupName(label);
            }
            _settingsUndoLastTime = now;

            bool markMood = allowMarkMoodMod && _tab != SettingsTab.Mood
                            && !string.IsNullOrEmpty(_settings.MoodName) && IsLookTab(_tab);

            // _settingsUndoJson にはまだ「変更前」のスナップショットが入っているため、そのまま RecordObject すれば直前状態が保存される
            Undo.RecordObject(this, label);
            _settingsUndoJson = current;
            _lastAppliedSettingsJson = current;
            if (markMood) _moodModified = true;

            Undo.FlushUndoRecordObjects();
            if (continuing && _settingsUndoGroup >= 0)
                Undo.CollapseUndoOperations(_settingsUndoGroup);

            // 単発クリック(ボタン・チェックボックス・ポップアップ)やドラッグ完了のフレームはその場でグループを閉じる
            if (hotAfter == 0 && !isColorPicker && kb == 0)
                FinishSettingsUndoBurst();

            return true;
        }

        /// <summary>Undo / Redo 実行後に _settingsUndoJson から _settings を復元する</summary>
        void SyncSettingsFromUndo()
        {
            FinishSettingsUndoBurst();
            // スライダー横の数値欄が古い値をキャッシュしたままにならないようにフォーカスを解放
            GUIUtility.keyboardControl = 0;

            if (_settings == null) return;
            if (!string.IsNullOrEmpty(_settingsUndoJson) && _settingsUndoJson != _lastAppliedSettingsJson)
            {
                _settings.ApplyUndoSnapshot(_settingsUndoJson);
                _lastAppliedSettingsJson = _settingsUndoJson;
            }
        }

        string DefaultSettingsUndoLabel()
        {
            switch (_tab)
            {
                case SettingsTab.Light: return "ライトの変更";
                case SettingsTab.Shadow: return "影の変更";
                case SettingsTab.Background: return "背景・反射の変更";
                case SettingsTab.Effects: return "効果・色補正の変更";
                case SettingsTab.Fx: return "演出の変更";
                case SettingsTab.Mood: return "雰囲気の変更";
                case SettingsTab.Sway: return "揺れ・風の変更";
                case SettingsTab.Export: return "撮影サイズの変更";
                case SettingsTab.Sticker: return "ステッカー設定の変更";
                case SettingsTab.Video: return "動画設定の変更";
                default: return "設定の変更";
            }
        }

        void PerformUndoAction()
        {
            FinishSettingsUndoBurst();
            GUIUtility.keyboardControl = 0;
            Undo.PerformUndo();
        }

        void PerformRedoAction()
        {
            FinishSettingsUndoBurst();
            GUIUtility.keyboardControl = 0;
            Undo.PerformRedo();
        }

        void HandleUndoRedoKeys()
        {
            HandleUndoRedoShortcut(Event.current, PerformUndoAction, PerformRedoAction);
        }

        /// <summary>
        /// 撮影ウィンドウ・仕上げウィンドウ共通の Undo / Redo ショートカット処理。
        /// Windows: Ctrl+Z で戻す、Ctrl+Y または Ctrl+Shift+Z で進む。
        /// macOS:   Cmd+Z で戻す、Cmd+Shift+Z または Cmd+Y で進む。
        /// テキスト入力中やドラッグ中は横取りしない。
        /// </summary>
        internal static bool HandleUndoRedoShortcut(Event e, Action onUndo, Action onRedo)
        {
            if (e == null || e.type != EventType.KeyDown) return false;
            if (EditorGUIUtility.editingTextField || GUIUtility.hotControl != 0) return false;
            if (e.alt) return false;

            bool primary = Application.platform == RuntimePlatform.OSXEditor
                ? (e.command && !e.control)
                : (e.control && !e.command);
            if (!primary) return false;

            if (e.keyCode == KeyCode.Z && !e.shift)
            {
                onUndo?.Invoke();
                e.Use();
                return true;
            }
            if ((e.keyCode == KeyCode.Y && !e.shift) || (e.keyCode == KeyCode.Z && e.shift))
            {
                onRedo?.Invoke();
                e.Use();
                return true;
            }
            return false;
        }

        /// <summary>上部ツールバー用のコンパクトな「戻す / やり直す」ボタン(ショートカット表示つき)</summary>
        internal static void DrawUndoRedoToolbarButtons(Action onUndo, Action onRedo)
        {
            bool mac = Application.platform == RuntimePlatform.OSXEditor;
            string undoTip = mac ? "元に戻す (Cmd+Z)" : "元に戻す (Ctrl+Z)";
            string redoTip = mac ? "やり直す (Cmd+Shift+Z / Cmd+Y)" : "やり直す (Ctrl+Y / Ctrl+Shift+Z)";
            if (GUILayout.Button(new GUIContent("戻す", undoTip), EditorStyles.toolbarButton, GUILayout.Width(40f)))
                onUndo?.Invoke();
            if (GUILayout.Button(new GUIContent("やり直す", redoTip), EditorStyles.toolbarButton, GUILayout.Width(58f)))
                onRedo?.Invoke();
        }

        // ---- 自動テスト用フック ----
        internal StudioSettings SettingsForTest => _settings;
        internal OrbitCameraController OrbitForTest => _orbit;
        internal float FovForTest { get => _fov; set => _fov = value; }
        internal bool MoodModifiedForTest => _moodModified;
        internal void ApplyMoodForTest(int index) => ApplyMood(index);
        internal void RestoreBeforeMoodForTest() => RestoreBeforeMood();
        internal bool CommitSettingsUndoForTest(bool isColorPicker = false, int hotBefore = 0, int hotAfter = 0, bool allowMarkMoodMod = true)
            => CommitSettingsUndoIfChanged(isColorPicker, hotBefore, hotAfter, allowMarkMoodMod);
        internal void RecordSettingsUndoActionForTest(string label, Action edit, bool markMoodModified = false)
            => RecordSettingsUndoAction(label, edit, markMoodModified);
        internal void RecordDiscreteCameraUndoForTest(string label) => RecordDiscreteCameraUndo(label);
        internal void FinishSettingsUndoBurstForTest() => FinishSettingsUndoBurst();
        internal void PerformUndoForTest() => PerformUndoAction();
        internal void PerformRedoForTest() => PerformRedoAction();
        internal void SetTabForTest(int tabIndex) => _tab = (SettingsTab)tabIndex;
    }
}
