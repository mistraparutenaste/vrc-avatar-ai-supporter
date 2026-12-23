using System;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 右の列の「雰囲気」タブ(雰囲気スタジオ):ライト・影・効果・背景・演出を 1 クリックでまとめて切り替える。
    /// 見本は今のアバター・ポーズ・カメラで各プリセットを当てた絵(タブを開いている間、1 枚ずつ描く)
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        const float MoodCellHeight = 92f;

        // 最初にプリセットを押す前の見た目の設定(「元に戻す」で戻す。Undo とも連動する)
        [SerializeField] string _beforeMood = "";
        [SerializeField] bool _moodModified;
        MoodThumbnails _moodThumbs;
        int _poseVersion;   // ポーズ・表情などが変わった回数(サムネイルを描き直すかの判定用)
        double _lastMoodCheck;
        string _cachedMoodKey;
        Vector3 _lastMoodCamPos;
        Quaternion _lastMoodCamRot = Quaternion.identity;
        float _lastMoodFov;
        int _lastMoodPoseVer = -1, _lastMoodVis = -1, _lastMoodParts = -1;

        void OnPoseChangedForMood() => _poseVersion++;

        void DrawMoodTab()
        {
            var s = _settings;
            SideHeader("雰囲気スタジオ");

            // 変えるもの(ライト・影 / 効果 / 背景 / 演出 の切り替え)
            for (int row = 0; row < 2; row++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int k = row * 2; k < row * 2 + 2; k++)
                    {
                        int bit = MoodPart.Each[k];
                        bool on = (s.MoodParts & bit) != 0;
                        bool now = GUILayout.Toggle(on, new GUIContent(MoodPart.Labels[k], MoodPart.Tooltips[k]), EditorStyles.miniButton, GUILayout.MinWidth(10f), GUILayout.ExpandWidth(true));
                        if (now != on) s.MoodParts = now ? s.MoodParts | bit : s.MoodParts & ~bit;
                    }
                }
            }
            if (s.MoodParts == 0) EditorGUILayout.HelpBox("変更対象(ライト・影 / 効果 / 背景 / 演出)を 1 つ以上選んでください。", MessageType.Info);

            GUILayout.Space(4f);
            if (!_studio.Exists) EditorGUILayout.LabelField("アバターを指定すると、見本の絵が出ます。", EditorStyles.wordWrappedMiniLabel);

            // 見本(2 列)
            var presets = MoodPresets.All;
            for (int i = 0; i < presets.Length; i += 2)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int k = i; k < i + 2; k++)
                    {
                        var rect = GUILayoutUtility.GetRect(10f, MoodCellHeight, GUILayout.ExpandWidth(true));
                        if (k < presets.Length) DrawMoodCell(rect, k);
                    }
                }
            }
        }

        /// <summary>雰囲気タブ下部の固定バー(スクロールせずいつでも「元に戻す」「パーティクル再生成」を押せる)</summary>
        void DrawMoodStickyFooter()
        {
            var s = _settings;
            GUILayout.Space(2f);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_beforeMood)))
                {
                    if (GUILayout.Button(new GUIContent("元に戻す", "雰囲気を当てる前の見た目に戻す"), GUILayout.Width(76f)))
                        RestoreBeforeMood();
                }
                using (new EditorGUI.DisabledScope(!s.HasParticles))
                {
                    if (GUILayout.Button(new GUIContent("パーティクル再生成", "パーティクルの配置(種)を新しく生成し直す")))
                        ReseedFx();
                }
            }
            if (!string.IsNullOrEmpty(s.MoodName))
                EditorGUILayout.LabelField("適用中: " + s.MoodName + (_moodModified ? " (調整あり)" : ""), EditorStyles.miniLabel);
        }

        void DrawMoodCell(Rect rect, int index)
        {
            var preset = MoodPresets.All[index];
            rect = new Rect(rect.x + 2f, rect.y + 2f, rect.width - 4f, rect.height - 4f);
            const float labelH = 15f;
            var image = new Rect(rect.x, rect.y, rect.width, rect.height - labelH);
            var label = new Rect(rect.x, rect.yMax - labelH, rect.width, labelH);

            var tex = _moodThumbs != null ? _moodThumbs.Get(index) : null;
            if (Event.current.type == EventType.Repaint)
            {
                if (tex != null)
                {
                    float aspect = (float)tex.width / tex.height;
                    var fit = Fit(image, aspect);
                    EditorGUI.DrawRect(image, new Color(0.12f, 0.12f, 0.12f));
                    if (_settings.Background == BackgroundMode.Transparent || MoodPresets.Swatch(index) == null) EditorGUI.DrawTextureTransparent(fit, tex, ScaleMode.StretchToFill);
                    else GUI.DrawTexture(fit, tex, ScaleMode.StretchToFill, false);
                }
                else DrawSwatch(image, index);
                bool current = _settings.MoodName == preset.Name && !_moodModified;
                if (current) DrawFrame(image, new Color(0.3f, 0.65f, 1f), 2f);
            }
            GUI.Label(label, preset.Name, EditorStyles.centeredGreyMiniLabel);
            if (GUI.Button(rect, new GUIContent("", preset.Name + "\n" + preset.Description + "\n(当てたあと、もう一度押すと元に戻ります)"), GUIStyle.none)) ApplyMood(index);
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
        }

        static Rect Fit(Rect r, float aspect)
        {
            float w = r.width, h = w / aspect;
            if (h > r.height) { h = r.height; w = h * aspect; }
            return new Rect(r.center.x - w * 0.5f, r.center.y - h * 0.5f, w, h);
        }

        /// <summary>見本を描くまでの代わり:背景の色の帯</summary>
        static void DrawSwatch(Rect r, int index)
        {
            var sw = MoodPresets.Swatch(index);
            if (sw == null)
            {
                EditorGUI.DrawRect(r, new Color(0.75f, 0.75f, 0.75f));
                float cell = 8f;
                for (float y = r.y; y < r.yMax; y += cell)
                for (float x = r.x + ((int)((y - r.y) / cell) % 2) * cell; x < r.xMax; x += cell * 2f)
                    EditorGUI.DrawRect(new Rect(x, y, Mathf.Min(cell, r.xMax - x), Mathf.Min(cell, r.yMax - y)), new Color(0.9f, 0.9f, 0.9f));
                return;
            }
            const int bands = 8;
            for (int b = 0; b < bands; b++)
            {
                var c = Color.Lerp(sw.Value.top, sw.Value.bottom, (b + 0.5f) / bands);
                EditorGUI.DrawRect(new Rect(r.x, r.y + r.height * b / bands, r.width, r.height / bands + 1f), c);
            }
        }

        static void DrawFrame(Rect r, Color c, float t)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - t, r.width, t), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, t, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        /// <summary>index 番目の雰囲気を、「変えるもの」の部分だけ当てる(戻したいときは固定バーの「元に戻す」または Ctrl+Z)</summary>
        void ApplyMood(int index)
        {
            if (index < 0 || index >= MoodPresets.All.Length) return;
            if (_settings.MoodParts == 0) { ShowNotification(new GUIContent("変えるものを選んでください"), 1.2); return; }
            // 当てたままの雰囲気をもう一度押すと、当てる前の見た目に戻す(0.10.3 と同じ)
            if (_settings.MoodName == MoodPresets.All[index].Name && !_moodModified)
            {
                if (!string.IsNullOrEmpty(_beforeMood)) RestoreBeforeMood();
                else
                {
                    RecordSettingsUndoAction("雰囲気を外す", () =>
                    {
                        MoodPresets.ResetToNormal(_settings, _settings.MoodParts);
                        _beforeDeepShadow = "";
                    });
                    SaveSettings();
                    RefreshPreview();
                    GUI.changed = true;
                }
                ShowNotification(new GUIContent("雰囲気を外しました"), 1.0);
                return;
            }
            RecordSettingsUndoAction("雰囲気「" + MoodPresets.All[index].Name + "」", () =>
            {
                if (string.IsNullOrEmpty(_beforeMood)) _beforeMood = JsonUtility.ToJson(_settings);
                MoodPresets.Apply(index, _settings, _settings.MoodParts);
                _beforeDeepShadow = "";
                _moodModified = false;
            });
            SaveSettings();
            RefreshPreview();
            GUI.changed = true;
            ShowNotification(new GUIContent(MoodPresets.All[index].Name), 0.8);
        }

        void RestoreBeforeMood()
        {
            if (string.IsNullOrEmpty(_beforeMood)) return;
            RecordSettingsUndoAction("雰囲気を元に戻す", () =>
            {
                var before = new StudioSettings();
                JsonUtility.FromJsonOverwrite(_beforeMood, before);
                _settings.RestoreLookFrom(before); // 書き出しサイズ・揺れと風などは雰囲気が変えないので、今の値のまま
                _beforeMood = "";
                _beforeDeepShadow = "";
                _moodModified = false;
            });
            SaveSettings();
            RefreshPreview();
            GUI.changed = true;
        }

        /// <summary>雰囲気タブを開いている間、見本の絵を 1 枚ずつ描き直す(カメラ・ポーズ・設定が止まってから)</summary>
        void UpdateMoodThumbnails(double now)
        {
            if (_tab != SettingsTab.Mood || !SidePanelShown || _sideAdjusting || !_visible || !_studio.Exists || GUIUtility.hotControl != 0) return;
            if (_moodThumbs == null) _moodThumbs = new MoodThumbnails();
            // 毎 EditorApplication.update で JSON 変換を繰り返さないよう、カメラ・ポーズ・被写体の変化か一定間隔(0.2 秒)のときだけ鍵を作り直す
            var cam = _studio.Camera;
            var t = cam.transform;
            bool quickChanged = _cachedMoodKey == null
                || (t.position - _lastMoodCamPos).sqrMagnitude > 1e-8f
                || Quaternion.Dot(t.rotation, _lastMoodCamRot) < 0.999999f
                || !Mathf.Approximately(cam.fieldOfView, _lastMoodFov)
                || _poseVersion != _lastMoodPoseVer
                || _studio.VisibleCount != _lastMoodVis
                || _settings.MoodParts != _lastMoodParts;
            if (quickChanged || now - _lastMoodCheck >= 0.2)
            {
                _lastMoodCamPos = t.position;
                _lastMoodCamRot = t.rotation;
                _lastMoodFov = cam.fieldOfView;
                _lastMoodPoseVer = _poseVersion;
                _lastMoodVis = _studio.VisibleCount;
                _lastMoodParts = _settings.MoodParts;
                _lastMoodCheck = now;
                _cachedMoodKey = MoodKey();
            }
            if (_moodThumbs.Step(_studio, _settings, _orbit.Pivot, _cachedMoodKey, now)) Repaint();
        }

        /// <summary>見本の絵を描き直すかどうかを決める値(カメラ・ポーズ・設定・被写体)</summary>
        string MoodKey()
        {
            var cam = _studio.Camera;
            var t = cam.transform;
            // 設定は「プリセットを当てた後」で比べる(プリセットで上書きされる値が変わっても描き直さない。押した直後に全部描き直さないように)
            var probe = new StudioSettings();
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(_settings), probe);
            MoodPresets.Apply(0, probe, _settings.MoodParts == 0 ? MoodPart.All : _settings.MoodParts);
            return $"{t.position}{t.rotation}{cam.fieldOfView:0.##}|{_poseVersion}|{_studio.VisibleCount}|{_settings.MoodParts}|{JsonUtility.ToJson(probe)}";
        }
    }

    /// <summary>雰囲気スタジオの見本の絵。プリセットを当てた設定の写しで、今のカメラから小さく描く</summary>
    public sealed class MoodThumbnails : IDisposable
    {
        const double Settle = 0.25;   // 変化が止まってから描き始めるまで(秒)
        const int LongSide = 240;
        const double FrameBudgetSec = 0.018; // 1 回の更新で使う描画予算(約 18 ms まで複数枚進めて体感待ちを短縮)

        readonly RenderTexture[] _rts = new RenderTexture[MoodPresets.All.Length];
        readonly bool[] _fresh = new bool[MoodPresets.All.Length];
        readonly PostEffects _effects = new PostEffects();
        string _key;
        double _changedAt;
        int _next = -1;

        /// <summary>描き終えた枚数(今の値で)</summary>
        public int FreshCount { get { int n = 0; foreach (var f in _fresh) if (f) n++; return n; } }

        /// <summary>index 番目の見本(まだなら null。古い値で描いたものは、描き直すまでそのまま出す)</summary>
        public Texture Get(int index) => index >= 0 && index < _rts.Length && _rts[index] != null && _rts[index].IsCreated() ? _rts[index] : null;

        /// <summary>1 枚以上描いたら true(描き直しを始める・待つだけなら false)</summary>
        public bool Step(StudioSceneManager studio, StudioSettings s, Vector3 pivot, string key, double now)
        {
            if (key != _key)
            {
                _key = key;
                _changedAt = now;
                _next = 0;
                Array.Clear(_fresh, 0, _fresh.Length);
                return false;
            }
            if (_next < 0 || now - _changedAt < Settle) return false;

            string baseJson = JsonUtility.ToJson(s);
            int parts = s.MoodParts == 0 ? MoodPart.All : s.MoodParts;
            double start = EditorApplication.timeSinceStartup;
            bool drewAny = false;
            for (int batch = 0; batch < 4 && _next >= 0; batch++)
            {
                int i = _next;
                var look = new StudioSettings();
                JsonUtility.FromJsonOverwrite(baseJson, look);
                MoodPresets.Apply(i, look, parts);
                // 見本は小さいので、書き出しの縦横比で長い辺を LongSide にする
                float aspect = look.OutputAspect;
                int w = aspect >= 1f ? LongSide : Mathf.Max(16, Mathf.RoundToInt(LongSide * aspect));
                int h = aspect >= 1f ? Mathf.Max(16, Mathf.RoundToInt(LongSide / aspect)) : LongSide;
                var rt = _rts[i];
                if (rt == null || rt.width != w || rt.height != h)
                {
                    if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
                    rt = new RenderTexture(new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, 24) { sRGB = true, msaaSamples = 2 })
                    {
                        name = "PhotoStudio_MoodThumb", hideFlags = HideFlags.HideAndDontSave,
                    };
                    rt.Create();
                    _rts[i] = rt;
                }
                studio.RenderLook(look, pivot, rt, _effects);
                _fresh[i] = true;
                _next = i + 1 < _rts.Length ? i + 1 : -1;
                drewAny = true;
                if (EditorApplication.timeSinceStartup - start >= FrameBudgetSec) break;
            }
            return drewAny;
        }

        public void Dispose()
        {
            for (int i = 0; i < _rts.Length; i++)
            {
                if (_rts[i] == null) continue;
                _rts[i].Release();
                Object.DestroyImmediate(_rts[i]);
                _rts[i] = null;
            }
            _effects.Dispose();
        }
    }
}
