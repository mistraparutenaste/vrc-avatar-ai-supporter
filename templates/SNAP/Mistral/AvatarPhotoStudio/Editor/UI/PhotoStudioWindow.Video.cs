using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 右の列の「動画」タブ:ショート動画・ターンテーブルを作る(→ VideoPlan・VideoSink)。
    ///   動きのプリセット … 1 クリックでカットの並びにする(ターンテーブル・お披露目 など)
    ///   カット          … カメラの動き・秒数・量・表情(そのまま/変える/戻す)
    ///   プレビュー      … その場で再生、時刻のスライダーでそのコマを表示
    ///   書き出し        … MP4・GIF・連番 PNG
    /// 再生・時刻の表示・書き出しの間は「動画のセッション」で、始める前のカメラ・表情・ポーズの時刻・揺れを覚えておき、終わったら戻す。
    /// 動画タブの外(プレビュー・左の一覧・ほかのタブ)を触ると、セッションを終えて元に戻す
    /// </summary>
    public sealed partial class PhotoStudioWindow
    {
        const float VideoSwayFollow = 0.6f;   // 動画での髪の追従(0〜1)
        const long XGifLimit = 15L * 1024 * 1024;

        /// <summary>動画のセッション(再生・時刻の表示・書き出しの間だけ)</summary>
        sealed class VideoSession
        {
            public VideoSettings V;
            public VideoPlan Plan;
            public CamState BaseCam;
            public float BaseFov;
            public int Active;
            public AnimationClip ChangeTo;
            public float Time;
            public float Aspect;
            public readonly List<SubjectSnap> Subjects = new List<SubjectSnap>();
        }

        struct SubjectSnap
        {
            public PoseApplier Pose;
            public AnimationClip Clip, Expression;
            public float Time, Strength;
            public SwayParams Sway;
        }

        VideoSession _video;
        bool _videoPlaying;
        double _videoPlayStart;
        double _lastVideoStep = double.MinValue;
        float _videoScrub;
        string _lastVideoPath;
        long _lastVideoBytes;
        string _videoNote;

        bool VideoTabOpen => SidePanelShown && !_sideAdjusting && _tab == SettingsTab.Video;

        // ---- セッション ------------------------------------------------------------

        /// <summary>動画のセッションを始める(始める前の状態を覚え、カットの並びを計算する)</summary>
        bool BeginVideoSession()
        {
            if (_video != null) return true;
            if (!_studio.Exists) return false;
            var v = _settings.Video.Clone();
            v.Sanitize();
            var session = new VideoSession
            {
                V = v,
                BaseCam = CamState.From(_orbit),
                BaseFov = _fov,
                Active = ActiveSubjectIndex,
                Aspect = v.Aspect(_settings.Width, _settings.Height),
                ChangeTo = FindVideoFace(v.FaceGuid),
            };
            foreach (var sub in _studio.Subjects)
            {
                var pose = sub.Pose;
                session.Subjects.Add(new SubjectSnap
                {
                    Pose = pose, Clip = pose.Clip, Time = pose.Time, Expression = pose.Expression, Strength = pose.ExpressionStrength, Sway = pose.Sway,
                });
                pose.ResetMotion();
            }
            session.Plan = BuildVideoPlan(v, session.BaseCam, session.Aspect);
            _video = session;

            // 回り方:カメラが回り込むなら、ライトと粒をその場に固定する
            _studio.LightTurnCenter = session.BaseCam.Pivot;
            if (v.Turn == VideoTurn.Camera) _studio.LockFxFrameNow(session.Aspect);
            return true;
        }

        VideoPlan BuildVideoPlan(VideoSettings v, CamState start, float aspect)
        {
            float ground = _studio.Stage.position.y;
            return VideoPlan.Build(v, start, (yaw, preset) =>
            {
                var o = new OrbitCameraController();
                start.ApplyTo(o);
                var forward = -(Quaternion.Euler(0f, yaw, 0f) * Vector3.forward); // この向きから見る構図
                bool ok = FrameAll
                    ? o.Frame(_studio.VisibleTargets(), preset, _fov, aspect, forward)
                    : o.Frame(new List<AvatarTarget> { StudioAvatar }, preset, _fov, aspect, forward);
                var c = ok ? CamState.From(o) : start;
                c.Yaw = yaw;
                return c;
            }, ground);
        }

        /// <summary>動画のセッションを終えて、始める前の状態に戻す</summary>
        void EndVideoSession()
        {
            _videoPlaying = false;
            if (_video == null) return;
            var session = _video;
            _video = null;
            if (_studio == null) return;
            _studio.ClearVideoState();
            session.BaseCam.ApplyTo(_orbit);
            _fov = session.BaseFov;
            ApplyCameraState();
            var subjects = _studio.Subjects;
            for (int i = 0; i < session.Subjects.Count; i++)
            {
                var snap = session.Subjects[i];
                if (i >= subjects.Count || subjects[i].Pose != snap.Pose) continue; // 被写体が入れ替わった(作り直しで当て直される)
                snap.Pose.ResetMotion();
                snap.Pose.SetMotionFrame(snap.Time, snap.Expression, snap.Strength, SwayParamsFor(i));
            }
            UpdateGazeTargets();
            RefreshPreview();
        }

        /// <summary>動画タブの外を触ったら、セッションを終える(元の状態に戻してから、その操作をする)</summary>
        void GuardVideoSession()
        {
            if (_video == null) return;
            var ev = Event.current;
            bool interact = ev.type == EventType.MouseDown || ev.type == EventType.KeyDown || ev.type == EventType.DragPerform || ev.type == EventType.ScrollWheel;
            if (!VideoTabOpen || (interact && !_sidePanelRect.Contains(ev.mousePosition))) EndVideoSession();
        }

        /// <summary>時刻 t のコマを当てる(カメラ・ライト・粒・表情・ポーズの時刻・揺れ)</summary>
        void ApplyVideoFrame(float t, int frameIndex)
        {
            var session = _video;
            if (session == null) return;
            var v = session.V;
            session.Time = t;
            float duration = Mathf.Max(0.01f, session.Plan.Duration);

            var cam = session.Plan.CameraAt(t);
            cam.ApplyTo(_orbit);
            ApplyCameraState();

            if (v.Turn == VideoTurn.Camera)
            {
                _studio.LightYawLock = session.BaseCam.Yaw;
                _studio.LightYawOffset = 0f;
            }
            else
            {
                _studio.LightYawLock = null;
                _studio.LightYawOffset = cam.Yaw - session.BaseCam.Yaw;
            }
            _studio.FxTime = new StudioSceneManager.FxTimeInfo { Animate = v.FxMotion, Time = t, Period = duration, GrainFrame = frameIndex + 1 };

            UpdateGazeTargets();
            var subjects = _studio.Subjects;
            for (int i = 0; i < subjects.Count && i < session.Subjects.Count; i++)
            {
                var snap = session.Subjects[i];
                if (subjects[i].Pose != snap.Pose || !subjects[i].IsValid) continue;
                float time = snap.Time;
                if (v.PoseMotion && snap.Clip != null && IsMotionClip(snap.Clip)) time = Mathf.Repeat(t, snap.Clip.length);
                var expr = snap.Expression;
                float strength = snap.Strength;
                if (i == session.Active && session.Plan.ChangesFace)
                {
                    float full = snap.Expression != null ? Mathf.Max(0.05f, snap.Strength) : Mathf.Max(0.05f, _settings.ExpressionStrength);
                    (expr, strength) = session.Plan.FaceAt(t, snap.Expression, session.ChangeTo, full);
                }
                snap.Pose.SetMotionFrame(time, expr, strength, SwayParamsFor(i));
            }
        }

        static bool IsMotionClip(AnimationClip clip)
        {
            float fr = clip.frameRate > 0f ? clip.frameRate : 60f;
            return clip.length > 1f / fr + 1e-4f;
        }

        /// <summary>動きのあるポーズのクリップのいちばん長い長さ(無ければ 0)</summary>
        float LongestMotionClip()
        {
            float len = 0f;
            foreach (var sub in _studio.Subjects)
                if (sub.Pose.Clip != null && IsMotionClip(sub.Pose.Clip)) len = Mathf.Max(len, sub.Pose.Clip.length);
            return len;
        }

        AnimationClip FindVideoFace(string guid)
        {
            if (string.IsNullOrEmpty(guid) || _exprLibrary == null) return null;
            foreach (var e in _exprLibrary.All) if (e.Guid == guid) return e.Clip;
            return null;
        }

        // ---- 再生・時刻 ------------------------------------------------------------

        void UpdateVideoPlayback(double now)
        {
            if (!_videoPlaying) return;
            if (_video == null || !_studio.Exists || !VideoTabOpen) { EndVideoSession(); return; }
            // EditorApplication.update は毎秒数百回呼ばれるため、動画の fps に合わせて更新間隔を制限する
            double minGap = 1.0 / Mathf.Clamp(_video.V.Fps, 10, 60);
            if (now - _lastVideoStep < minGap) return;
            _lastVideoStep = now;
            float d = Mathf.Max(0.01f, _video.Plan.Duration);
            float t = (float)((now - _videoPlayStart) % d);
            _videoScrub = t;
            ApplyVideoFrame(t, Mathf.FloorToInt(t * _video.V.Fps));
            RefreshPreview();
        }

        void PlayVideo()
        {
            if (!BeginVideoSession()) return;
            _videoPlaying = true;
            _lastVideoStep = double.MinValue;
            _videoPlayStart = EditorApplication.timeSinceStartup - _videoScrub;
        }

        void ShowVideoTime(float t)
        {
            if (!BeginVideoSession()) return;
            _videoPlaying = false;
            _videoScrub = Mathf.Clamp(t, 0f, _video.Plan.Duration);
            ApplyVideoFrame(_videoScrub, Mathf.FloorToInt(_videoScrub * _video.V.Fps));
            RefreshPreview();
        }

        /// <summary>動画の設定が変わった:セッション中なら、始めの状態からカットを計算し直して今の時刻を当て直す</summary>
        void OnVideoSettingsChanged()
        {
            if (_video == null) return;
            bool playing = _videoPlaying;
            float t = _videoScrub;
            EndVideoSession();
            if (!BeginVideoSession()) return;
            _videoScrub = Mathf.Min(t, _video.Plan.Duration);
            if (playing) PlayVideo();
            else ShowVideoTime(_videoScrub);
        }

        // ---- 右の列 ----------------------------------------------------------------

        void DrawVideoTab()
        {
            var v = _settings.Video;
            if (!_studio.Exists) { EditorGUILayout.HelpBox("アバターを指定すると設定できます。", MessageType.Info); return; }

            EditorGUI.BeginChangeCheck();
            SideHeader("動きのプリセット");
            int preset = VideoPresetButtons();
            if (preset >= 0)
            {
                VideoPresets.Apply(preset, v, LongestMotionClip());
                _videoScrub = 0f;
            }

            GUILayout.Space(4f);
            using (new EditorGUILayout.HorizontalScope())
            {
                SideHeader("カット");
                GUILayout.FlexibleSpace();
                GUILayout.Label($"合計 {v.Duration:0.0} 秒", EditorStyles.miniLabel);
            }
            DrawVideoCuts(v);

            bool needsFace = v.Cuts.Any(c => c.Face == VideoFace.Change);
            DrawVideoFacePicker(v, needsFace);

            GUILayout.Space(4f);
            v.Turn = GUILayout.Toolbar(v.Turn, new[]
            {
                new GUIContent(VideoTurn.Labels[0], VideoTurn.Tooltips[0]), new GUIContent(VideoTurn.Labels[1], VideoTurn.Tooltips[1]),
            }, EditorStyles.miniButton);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("動かす", EditorStyles.miniLabel, GUILayout.Width(36f));
                v.PoseMotion = GUILayout.Toggle(v.PoseMotion, new GUIContent("ポーズ", "動きのあるポーズのクリップを、動画の時刻で再生する"), EditorStyles.miniButtonLeft);
                v.FxMotion = GUILayout.Toggle(v.FxMotion, new GUIContent("粒", "演出の粒を降らせる・昇らせる・きらめかせる"), EditorStyles.miniButtonMid);
                v.SwayMotion = GUILayout.Toggle(v.SwayMotion, new GUIContent("風・髪", "風で髪をなびかせ、動きに髪を追従させる(揺れタブがオンのとき)"), EditorStyles.miniButtonRight);
            }
            bool changed = EditorGUI.EndChangeCheck();
            if (changed)
            {
                v.Sanitize();
                OnVideoSettingsChanged();
            }

            GUILayout.Space(6f);
            DrawVideoPreviewControls(v);
            GUILayout.Space(6f);
            DrawVideoExport(v);
        }

        int VideoPresetButtons()
        {
            const int perRow = 3;
            int clicked = -1;
            var all = VideoPresets.All;
            for (int start = 0; start < all.Length; start += perRow)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int i = start; i < start + perRow; i++)
                    {
                        if (i < all.Length)
                        {
                            bool current = _settings.Video.PresetName == all[i].Name;
                            if (GUILayout.Button(new GUIContent(current ? "● " + all[i].Name : all[i].Name, all[i].Tooltip), EditorStyles.miniButton,
                                    GUILayout.MinWidth(10f), GUILayout.ExpandWidth(true)))
                                clicked = i;
                        }
                        else GUILayout.Label("", GUILayout.MinWidth(10f), GUILayout.ExpandWidth(true));
                    }
                }
            }
            return clicked;
        }

        void DrawVideoCuts(VideoSettings v)
        {
            int remove = -1, up = -1;
            for (int i = 0; i < v.Cuts.Count; i++)
            {
                var cut = v.Cuts[i];
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label((i + 1).ToString(), EditorStyles.miniBoldLabel, GUILayout.Width(14f));
                        int move = EditorGUILayout.Popup(cut.Move, VideoMove.Labels, GUILayout.MinWidth(60f));
                        if (move != cut.Move) { cut.SetMove(move); v.PresetName = ""; }
                        float sec = EditorGUILayout.FloatField(cut.Seconds, GUILayout.Width(36f));
                        if (!Mathf.Approximately(sec, cut.Seconds)) cut.Seconds = sec;
                        GUILayout.Label("秒", EditorStyles.miniLabel, GUILayout.Width(14f));
                        using (new EditorGUI.DisabledScope(i == 0))
                        {
                            if (GUILayout.Button(new GUIContent("▲", "このカットを前へ"), EditorStyles.miniButtonLeft, GUILayout.Width(20f))) up = i;
                        }
                        using (new EditorGUI.DisabledScope(v.Cuts.Count <= 1))
                        {
                            if (GUILayout.Button(new GUIContent("×", "このカットを消す"), EditorStyles.miniButtonRight, GUILayout.Width(20f))) remove = i;
                        }
                    }
                    var amount = VideoMove.AmountOf(cut.Move);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (amount.name != null)
                        {
                            GUILayout.Label(new GUIContent(amount.name, amount.tip ?? VideoMove.Tooltips[cut.Move]), EditorStyles.miniLabel, GUILayout.Width(36f));
                            if (amount.unit == "°")
                                cut.Amount = Mathf.Round(GUILayout.HorizontalSlider(cut.Amount, amount.min, amount.max, GUILayout.MinWidth(40f)) / 5f) * 5f;
                            else
                                cut.Amount = GUILayout.HorizontalSlider(cut.Amount, amount.min, amount.max, GUILayout.MinWidth(40f));
                            GUILayout.Label(amount.unit == "°" ? $"{cut.Amount:0}°" : $"{cut.Amount:0.00}", EditorStyles.miniLabel, GUILayout.Width(34f));
                        }
                        else GUILayout.Label(new GUIContent("カメラ固定", VideoMove.Tooltips[cut.Move]), EditorStyles.miniLabel, GUILayout.MinWidth(40f));
                        GUILayout.FlexibleSpace();
                        GUILayout.Label(new GUIContent("表情", "このカットでの表情(そのまま / 変える / 戻す)"), EditorStyles.miniLabel, GUILayout.Width(24f));
                        cut.Face = EditorGUILayout.Popup(cut.Face, VideoFace.Labels, GUILayout.Width(62f));
                    }
                }
            }
            if (up > 0) { (v.Cuts[up - 1], v.Cuts[up]) = (v.Cuts[up], v.Cuts[up - 1]); v.PresetName = ""; GUI.changed = true; }
            if (remove >= 0) { v.Cuts.RemoveAt(remove); v.PresetName = ""; GUI.changed = true; }
            using (new EditorGUI.DisabledScope(v.Cuts.Count >= VideoSettings.MaxCuts || v.Duration >= VideoSettings.MaxTotalSeconds - 0.5f))
            {
                if (GUILayout.Button(new GUIContent("カットを足す", "最後に「止める 1 秒」を足す(動きは足した後で変えられる)"), EditorStyles.miniButton))
                {
                    v.Cuts.Add(VideoCut.Of(VideoMove.Hold, 1f));
                    v.PresetName = "";
                    GUI.changed = true;
                }
            }
        }

        void DrawVideoFacePicker(VideoSettings v, bool needed)
        {
            var entries = _exprLibrary != null ? _exprLibrary.All : (IReadOnlyList<PoseEntry>)Array.Empty<PoseEntry>();
            var names = new List<string> { "(なし = 無表情)" };
            int current = 0;
            for (int i = 0; i < entries.Count; i++)
            {
                names.Add(entries[i].Name);
                if (entries[i].Guid == v.FaceGuid) current = i + 1;
            }
            using (new EditorGUI.DisabledScope(!needed))
            {
                int picked = EditorGUILayout.Popup(new GUIContent("変える表情",
                        "カットの表情を「変える」にしたとき、この表情に切り替える(選んでいる人の表情の一覧から)"), current, names.ToArray());
                if (picked != current) v.FaceGuid = picked == 0 ? "" : entries[picked - 1].Guid;
            }
            if (needed && string.IsNullOrEmpty(v.FaceGuid))
                EditorGUILayout.LabelField("「変える」のカットがあります。変える表情を選ぶと、そこで表情が切り替わります(なしなら無表情になります)。", EditorStyles.wordWrappedMiniLabel);
        }

        void DrawVideoPreviewControls(VideoSettings v)
        {
            SideHeader("プレビュー");
            float duration = v.Duration;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (!_videoPlaying)
                {
                    if (GUILayout.Button(new GUIContent("▶ 再生", "プレビューで動きを再生する(描ける速さで。書き出しの絵と同じ)"), EditorStyles.miniButtonLeft)) PlayVideo();
                }
                else if (GUILayout.Button(new GUIContent("❚❚ 一時停止", "このコマで止める"), EditorStyles.miniButtonLeft))
                    _videoPlaying = false;
                using (new EditorGUI.DisabledScope(_video == null))
                {
                    if (GUILayout.Button(new GUIContent("■ 止めて戻す", "動画のプレビューをやめて、始める前のカメラ・表情・ポーズに戻す"), EditorStyles.miniButtonRight))
                    {
                        EndVideoSession();
                        _videoScrub = 0f;
                    }
                }
            }
            EditorGUI.BeginChangeCheck();
            float t = EditorGUILayout.Slider(new GUIContent("時刻", "このコマを表示する(秒)"), Mathf.Min(_videoScrub, duration), 0f, Mathf.Max(0.01f, duration));
            if (EditorGUI.EndChangeCheck()) ShowVideoTime(t);
        }

        void DrawVideoExport(VideoSettings v)
        {
            SideHeader("書き出し");
            EditorGUI.BeginChangeCheck();
            int format = v.EffectiveFormat;
            int pickedFormat = GUILayout.Toolbar(format, new[]
            {
                new GUIContent("MP4", "MP4(H.264)。X・ショート動画にそのまま載せられる。Windows / macOS のエディタだけ"),
                new GUIContent("GIF", "ループ GIF(このツールで作る)。X は 15 MB まで"),
                new GUIContent("連番 PNG", "1 コマずつの PNG(ほかのソフトで動画にする用)"),
            }, EditorStyles.miniButton);
            if (pickedFormat != format) v.Format = pickedFormat;
            if (v.Format == VideoFormat.Mp4 && !VideoFormat.Mp4Available)
                EditorGUILayout.HelpBox("MP4 は Windows / macOS のエディタだけで書き出せます。この環境では GIF で書き出します。", MessageType.Info);

            v.Size = GUILayout.Toolbar(v.Size, VideoSize.Labels.Select((l, i) => new GUIContent(l, VideoSize.Tooltips[i])).ToArray(), EditorStyles.miniButton);
            format = v.EffectiveFormat;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (format == VideoFormat.Gif)
                {
                    GUILayout.Label(new GUIContent("GIF の短い辺", "GIF は大きいとファイルが重くなるので、短い辺をこの大きさに縮める"), EditorStyles.miniLabel, GUILayout.Width(70f));
                    int gi = Array.IndexOf(VideoSize.GifShortSides, v.GifShortSide);
                    gi = GUILayout.Toolbar(Mathf.Max(0, gi), VideoSize.GifShortSides.Select(x => x.ToString()).ToArray(), EditorStyles.miniButton);
                    v.GifShortSide = VideoSize.GifShortSides[gi];
                }
                GUILayout.FlexibleSpace();
                var fpsList = format == VideoFormat.Gif ? VideoSize.GifFps : VideoSize.Mp4Fps;
                int fi = Array.IndexOf(fpsList, v.Fps);
                fi = EditorGUILayout.Popup(Mathf.Max(0, fi), fpsList.Select(x => x + " fps").ToArray(), GUILayout.Width(64f));
                if (format == VideoFormat.Gif) v.GifFps = fpsList[fi]; else v.Mp4Fps = fpsList[fi];
            }
            v.SuperSampling = GUILayout.Toolbar(v.SuperSampling >= 2 ? 1 : 0, new[]
            {
                new GUIContent("ふつう", "そのままの大きさで描く(速い)"), new GUIContent("きれい(2x)", "2 倍で描いて縮める(輪郭のギザギザが減る。時間は約 2〜4 倍)"),
            }, EditorStyles.miniButton) == 1 ? 2 : 1;
            if (EditorGUI.EndChangeCheck())
            {
                v.Sanitize();
                OnVideoSettingsChanged();
            }

            var size = v.OutputSize(_settings.Width, _settings.Height);
            EditorGUILayout.LabelField($"{size.x} × {size.y} / {v.Fps} fps / {v.FrameCount} コマ / {v.Duration:0.0} 秒", EditorStyles.miniLabel);
            if (_settings.Background == BackgroundMode.Transparent)
                EditorGUILayout.LabelField(format == VideoFormat.Mp4 ? "背景が透過です。MP4 は透過できないので、背景の色の上に重ねます。"
                    : format == VideoFormat.Gif ? "背景が透過です。透過 GIF にします(半透明は透明か不透明のどちらかになります)。" : "背景が透過です。透過 PNG で書き出します。",
                    EditorStyles.wordWrappedMiniLabel);

            if (_shootStyle == null) _shootStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, fontSize = 13 };
            if (GUILayout.Button(new GUIContent("動画を書き出す", "今の設定で動画を書き出す(Esc / キャンセルで中止)"), _shootStyle, GUILayout.Height(28f)))
                NextUpdate.Run(() => { if (this != null) ExportVideo(); });

            if (!string.IsNullOrEmpty(_lastVideoPath))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(new GUIContent("書き出した動画: " + Path.GetFileName(_lastVideoPath) + $"({ScreenshotCapturer.FormatBytes(_lastVideoBytes)})", _lastVideoPath),
                        EditorStyles.miniLabel, GUILayout.MinWidth(10f));
                    if (GUILayout.Button(new GUIContent("開く", "既定のアプリで開く"), EditorStyles.miniButtonLeft, GUILayout.Width(34f)))
                        EditorUtility.OpenWithDefaultApp(_lastVideoPath);
                    if (GUILayout.Button(new GUIContent("場所", "フォルダを開く"), EditorStyles.miniButtonRight, GUILayout.Width(34f)))
                        EditorUtility.RevealInFinder(_lastVideoPath);
                }
                if (!string.IsNullOrEmpty(_videoNote)) EditorGUILayout.LabelField(_videoNote, EditorStyles.wordWrappedMiniLabel);
            }
        }

        // ---- 書き出し --------------------------------------------------------------

        /// <summary>動画を書き出す。書き出したファイル(連番 PNG はフォルダ)のパスを返す(失敗・キャンセルは null)</summary>
        internal string ExportVideo(bool showProgress = true)
        {
            if (this == null || !_studio.Exists) return null;
            var v = _settings.Video;
            v.Sanitize();
            int format = v.EffectiveFormat;
            var size = v.OutputSize(_settings.Width, _settings.Height);
            int fps = v.Fps, frames = v.FrameCount, ss = v.SuperSampling;
            string err = ScreenshotCapturer.Validate(size.x, size.y, ss);
            if (err != null) { ShowMessage(err, MessageType.Error); return null; }

            EndVideoSession();
            if (!BeginVideoSession()) return null;
            var session = _video;
            bool transparent = _settings.Background == BackgroundMode.Transparent;
            CastFileNames(out string avatarName, out _);
            string name = ScreenshotCapturer.MakeFileName(avatarName, string.IsNullOrEmpty(v.PresetName) ? "Video" : v.PresetName, DateTime.Now);
            VideoSink sink = null;
            bool ok = false, cancelled = false;
            var cam = _studio.Camera;
            try
            {
                Directory.CreateDirectory(_settings.ResolvedOutputFolder);
                sink = VideoSink.Create(format, Path.Combine(_settings.ResolvedOutputFolder, name), size.x, size.y, fps, transparent, _settings.BackgroundColor);
                for (int i = 0; i < frames; i++)
                {
                    float t = i / (float)fps;
                    if (showProgress && EditorUtility.DisplayCancelableProgressBar("動画の書き出し", $"{VideoFormat.Labels[format]}  {i + 1} / {frames} コマ", (float)i / frames))
                    {
                        cancelled = true;
                        break;
                    }
                    ApplyVideoFrame(t, i);
                    Texture2D tex = null;
                    try
                    {
                        using (_studio.BeginRender(_settings, _orbit.Pivot, session.Aspect))
                        {
                            tex = ScreenshotCapturer.Render(cam, size.x, size.y, ss, transparent,
                                (w, h) => _studio.Effects.BeforeRender(cam, _settings, w, h), rt => _studio.ApplyEffects(rt, _settings));
                        }
                        sink.Add(tex);
                    }
                    finally
                    {
                        if (tex != null) DestroyImmediate(tex);
                    }
                }
                if (!cancelled)
                {
                    ok = sink.Finish(p => showProgress && EditorUtility.DisplayCancelableProgressBar("動画の書き出し", "GIF にまとめています…", p));
                    cancelled = !ok;
                }
            }
            catch (Exception e)
            {
                ShowMessage("動画の書き出しに失敗しました: " + e.Message, MessageType.Error);
                Debug.LogException(e);
                ok = false;
            }
            finally
            {
                if (showProgress) EditorUtility.ClearProgressBar();
                string path = sink?.OutputPath;
                long bytes = sink?.Bytes ?? 0;
                sink?.Dispose(); // 仕上がっていなければ、作りかけを消す
                EndVideoSession();
                if (ok)
                {
                    _lastVideoPath = path;
                    _lastVideoBytes = bytes;
                    _videoNote = format == VideoFormat.Gif && bytes > XGifLimit
                        ? $"GIF が {ScreenshotCapturer.FormatBytes(bytes)} あります。X に載せるには 15 MB 以下が必要です。GIF の短い辺・fps・秒数を下げるか、MP4 にしてください。"
                        : null;
                }
            }
            if (ok) ShowNotification(new GUIContent("動画を保存しました"), 2.0);
            else if (cancelled) ShowNotification(new GUIContent("書き出しをやめました"), 1.5);
            Repaint();
            return ok ? _lastVideoPath : null;
        }
    }
}
