using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 撮影カメラのリアルタイムプレビュー。出力解像度と同じ縦横比で描き、その上で直接カメラを操作できる。
    ///   左ドラッグ:アバターの周りを回る / 右・中ドラッグ:平行移動 / ホイール:寄る・引く
    /// 三分割線・中心線・SNS 切り抜き枠のガイドを重ねて表示する。
    /// 被写体が 2 人以上なら、頭の上に番号の印を出し、アバターのクリック(ドラッグせずに離す)でその被写体を選ぶ。
    /// 配置モード(右の列の「配置」タブ)では、アバターのドラッグで床の上を動かす(Shift+ドラッグで向きを回す)。
    /// 揺れ(右の列の「揺れ」タブ)では、髪・スカートなど部位ごとの点(●)をドラッグして引っぱる。
    ///
    /// 【負荷対策】撮影カメラで描くのは「何か変わったとき」(MarkDirty)と、表示サイズ・画質が変わったときだけ。
    /// それ以外の再描画(マウスを動かした、サムネイルができた等)では前回の絵をそのまま貼る。
    /// </summary>
    public sealed class PreviewPanel : IDisposable
    {
        RenderTexture _rt;
        Texture2D _checker;
        int _undoGroup = -1;
        int _wheelUndoGroup = -1;
        double _lastWheelTime;
        int _dragButton = -1;
        bool _dirty = true;
        int _rtQuality = -1; // 今の _rt を作ったときの画質(MSAA は環境によって指定どおりの値にならないことがあるので、指定した側を覚える)

        /// <summary>撮影カメラで描いた回数(負荷の確認用)</summary>
        public int RenderCount { get; private set; }

        /// <summary>次の描画で撮影カメラから描き直す</summary>
        public void MarkDirty() => _dirty = true;

        /// <summary>プレビュー画質ごとの (1 ポイントあたりの画素数の上限, MSAA)。0 = 軽量, 1 = 標準, 2 = 高画質</summary>
        static (float maxPixelsPerPoint, int msaa) QualityOf(int quality)
        {
            switch (quality)
            {
                case 0: return (0.75f, 1);
                case 2: return (8f, 4);
                default: return (1f, 2);
            }
        }

        static readonly Color AreaColor = new Color(0.12f, 0.12f, 0.12f);
        static readonly Color GuideColor = new Color(1f, 1f, 1f, 0.35f);
        static readonly Color CropColor = new Color(1f, 0.82f, 0.25f, 0.9f);
        static readonly Color CropShade = new Color(0f, 0f, 0f, 0.35f);
        static readonly GUIContent CameraHint = new GUIContent("", "プレビューの操作\n左ドラッグ:回転 / 右ドラッグ:移動 / ホイール:寄る・引く\n" +
                                                                   "ダブルクリック:ポーズ調整\n画像をドロップ:背景にする / ポーズをドロップ:取り込んで当てる");

        public Rect LastFrame { get; private set; }

        /// <summary>
        /// プレビューを描き、マウス操作を処理する。カメラを動かしたら true を返す。
        /// </summary>
        /// <summary>関節のハンドル(ポーズの微調整)。オンのときはプレビューに重ねて描き、関節のドラッグを先に処理する</summary>
        public PoseHandles Handles;

        /// <summary>ドラッグ中のものを受け付けるなら、プレビューに出す説明を返す(受け付けないなら null)</summary>
        public Func<UnityEngine.Object[], string[], string> DropHint;
        /// <summary>ドロップされたとき(描画の外で呼ぶ)</summary>
        public Action<UnityEngine.Object[], string[]> Dropped;
        /// <summary>ダブルクリックされたとき。処理したら true</summary>
        public Func<Rect, Camera, AvatarTarget, Vector2, bool> DoubleClicked;
        string _dropHint;
        static GUIStyle _overlayStyle, _hintStyle;

        // ---- 被写体(複数人) ----
        /// <summary>配置モード:アバターのドラッグで、その被写体を床の上で動かす</summary>
        public bool PlacementMode;
        /// <summary>アバターをクリックした(ドラッグせずに離した)とき。引数は被写体の番号</summary>
        public Action<int> SubjectClicked;
        /// <summary>配置モードで被写体をつかんだとき(Undo のまとまりを始める)</summary>
        public Action<int> SubjectDragBegin;
        /// <summary>配置モードのドラッグ:(被写体の番号, 床の上で動いた量(ワールド), 向きを回す量(度))</summary>
        public Action<int, Vector3, float> SubjectDragged;
        /// <summary>配置モードのドラッグが終わったとき</summary>
        public Action SubjectDragEnd;
        const float ClickSlop = 4f;        // これ以下しか動かさずに離したらクリック(ポイント)
        /// <summary>「揺れ」タブを開いている間:揺れものの部位の点(●)をドラッグして引っぱれる</summary>
        public bool TugMode;
        /// <summary>引っぱれる点(ワールドの位置・色・名前)。番号は TugBegin などに渡す</summary>
        public Func<List<(Vector3 world, Color color, string label)>> TugPoints;
        /// <summary>点をつかんだ(点の番号)</summary>
        public Action<int> TugBegin;
        /// <summary>点を動かした(点の番号, ワールドでの移動量)。カメラに向いた面の上で動かす</summary>
        public Action<int, Vector3> TugDragged;
        /// <summary>点を離した</summary>
        public Action TugEnd;
        const float TugPickRadius = 14f;
        int _dragTug = -1;
        Plane _tugPlane;
        Vector3 _tugPrev;
        bool _tugPrevValid;

        const float SubjectPickMargin = 16f;
        const float YawSpeed = 0.5f;       // 度 / ポイント
        int _dragSubject = -1;             // 配置モードでつかんでいる被写体
        float _dragFloorY;
        Vector3 _dragPrev;
        bool _dragPrevValid;
        int _downSubject = -1;             // カメラ操作を始めたときにマウスの下にいた被写体(クリックで選ぶ用)
        Vector2 _downPos;
        float _downTravel;
        static Texture2D _markerDot;
        static GUIStyle _markerStyle;

        public bool Draw(Rect area, StudioSceneManager studio, StudioSettings s, OrbitCameraController orbit,
            Vector3 pivotHint, string caption)
        {
            var avatar = studio.Clone != null ? studio.Clone.Target : null;
            var cam = studio.Camera;
            Rect frame = FitAspect(area, s.PreviewAspect);
            LastFrame = frame;
            bool moved = false;

            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(area, AreaColor);
                if (NeedsRender(s, frame))
                {
                    RenderCamera(studio, s, frame, orbit.Pivot);
                    _dirty = false;
                }
                if (s.Background == BackgroundMode.Transparent) DrawChecker(frame);
                if (_rt != null)
                    GUI.DrawTexture(frame, _rt, ScaleMode.StretchToFill, s.Background == BackgroundMode.Transparent);
                DrawGuides(frame, s);
                GUI.Label(frame, CameraHint, GUIStyle.none);
                DrawCaption(frame, caption);
                Handles?.Draw(frame, cam, avatar);
                DrawSubjectMarkers(frame, cam, studio);
                if (TugMode) DrawTugPoints(frame, cam);
                DrawHints(frame);
            }

            HandleDrop(frame);

            // ダブルクリック:ポーズ調整に入る・出る
            var ev = Event.current;
            if (ev.type == EventType.MouseDown && ev.button == 0 && ev.clickCount == 2 && frame.Contains(ev.mousePosition)
                && DoubleClicked != null && cam != null && avatar != null && avatar.IsValid
                && DoubleClicked(frame, cam, avatar, ev.mousePosition))
            {
                if (GUIUtility.hotControl != 0) GUIUtility.hotControl = 0;
                ev.Use();
                _dirty = true;
                return true;
            }

            // 関節をつかんだときはポーズの調整、それ以外はカメラの操作
            if (Handles != null && Handles.HandleEvents(frame, cam, avatar)) { _dirty = true; return true; }
            moved |= HandleMouse(frame, cam, studio, orbit, pivotHint);
            if (moved) _dirty = true;
            return moved;
        }

        static Vector2Int PixelSize(Rect frame, int quality)
        {
            float scale = Mathf.Min(EditorGUIUtility.pixelsPerPoint, QualityOf(quality).maxPixelsPerPoint);
            return new Vector2Int(Mathf.Clamp(Mathf.RoundToInt(frame.width * scale), 16, 4096),
                Mathf.Clamp(Mathf.RoundToInt(frame.height * scale), 16, 4096));
        }

        bool NeedsRender(StudioSettings s, Rect frame)
        {
            if (_dirty || _rt == null || !_rt.IsCreated()) return true;
            var size = PixelSize(frame, s.PreviewQuality);
            return _rt.width != size.x || _rt.height != size.y || _rtQuality != s.PreviewQuality;
        }

        void RenderCamera(StudioSceneManager studio, StudioSettings s, Rect frame, Vector3 pivot)
        {
            var cam = studio.Camera;
            if (cam == null) return;
            var size = PixelSize(frame, s.PreviewQuality);
            int w = size.x, h = size.y;
            int msaa = QualityOf(s.PreviewQuality).msaa;

            if (_rt == null || _rt.width != w || _rt.height != h || _rtQuality != s.PreviewQuality)
            {
                FreeRT();
                _rtQuality = s.PreviewQuality;
                var desc = new RenderTextureDescriptor(w, h, RenderTextureFormat.ARGB32, 24) { sRGB = true, msaaSamples = msaa };
                _rt = new RenderTexture(desc) { name = "PhotoStudio_Preview", hideFlags = HideFlags.HideAndDontSave };
                _rt.Create();
            }

            var prev = cam.targetTexture;
            var prevActive = RenderTexture.active;
            try
            {
                using (studio.BeginRender(s, pivot, s.PreviewAspect))
                {
                    studio.Effects.BeforeRender(cam, s, w, h);
                    cam.targetTexture = _rt;
                    cam.aspect = (float)w / h;
                    cam.Render();
                    cam.targetTexture = prev;
                    studio.ApplyEffects(_rt, s);
                    RenderCount++;
                }
            }
            finally
            {
                cam.targetTexture = prev;
                cam.ResetAspect();
                RenderTexture.active = prevActive;
            }
        }

        bool HandleMouse(Rect frame, Camera cam, StudioSceneManager studio, OrbitCameraController orbit, Vector3 pivotHint)
        {
            if (cam == null) return false;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            var e = Event.current;
            bool hot = GUIUtility.hotControl == id;

            if (hot)
                EditorGUIUtility.AddCursorRect(new Rect(0, 0, 100000, 100000),
                    _dragSubject >= 0 || _dragTug >= 0 ? (e.shift && _dragSubject >= 0 ? MouseCursor.RotateArrow : MouseCursor.MoveArrow)
                    : _dragButton == 0 ? MouseCursor.Orbit : MouseCursor.Pan);
            else
            {
                EditorGUIUtility.AddCursorRect(frame, MouseCursor.Orbit);
                // 配置モードでは、アバターの上は「動かせる」カーソル
                if (PlacementMode && e.type == EventType.Repaint && frame.Contains(e.mousePosition) && PickSubject(frame, cam, studio, e.mousePosition) >= 0)
                    EditorGUIUtility.AddCursorRect(new Rect(e.mousePosition.x - 12f, e.mousePosition.y - 12f, 24f, 24f), MouseCursor.MoveArrow);
                // 揺れ:引っぱれる点の上は「動かせる」カーソル
                if (TugMode && e.type == EventType.Repaint && frame.Contains(e.mousePosition) && PickTug(frame, cam, e.mousePosition, out _, out _))
                    EditorGUIUtility.AddCursorRect(new Rect(e.mousePosition.x - 12f, e.mousePosition.y - 12f, 24f, 24f), MouseCursor.MoveArrow);
            }

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (!frame.Contains(e.mousePosition) || e.button > 2) break;
                    GUIUtility.hotControl = id;
                    _dragButton = e.button;
                    Undo.IncrementCurrentGroup();
                    _undoGroup = Undo.GetCurrentGroup();
                    _downPos = e.mousePosition;
                    _downTravel = 0f;
                    _downSubject = e.button == 0 ? PickSubject(frame, cam, studio, e.mousePosition) : -1;
                    _dragSubject = -1;
                    _dragTug = -1;
                    if (TugMode && e.button == 0 && PickTug(frame, cam, e.mousePosition, out _dragTug, out var tugWorld))
                    {
                        // 揺れ:つかんだ点を、カメラに向いた面の上で動かす(カメラは動かさない)
                        _downSubject = -1;
                        _tugPlane = new Plane(-cam.transform.forward, tugWorld);
                        _tugPrevValid = PlanePoint(frame, cam, e.mousePosition, _tugPlane, out _tugPrev);
                        TugBegin?.Invoke(_dragTug);
                        e.Use();
                        break;
                    }
                    if (PlacementMode && _downSubject >= 0)
                    {
                        // 配置モード:つかんだ被写体を動かす(カメラは動かさない)
                        _dragSubject = _downSubject;
                        var sub = studio.Subjects[_dragSubject];
                        _dragFloorY = sub.Clone != null ? sub.Clone.GroundPosition.y : 0f;
                        _dragPrevValid = FloorPoint(frame, cam, e.mousePosition, _dragFloorY, out _dragPrev);
                        SubjectDragBegin?.Invoke(_dragSubject);
                        e.Use();
                        break;
                    }
                    orbit.SyncFrom(cam.transform); // Scene ビューで動かされていても、今の位置から操作を始める
                    e.Use();
                    break;

                case EventType.MouseDrag:
                    if (!hot) break;
                    _downTravel = Mathf.Max(_downTravel, (e.mousePosition - _downPos).magnitude);
                    if (_dragTug >= 0)
                    {
                        if (PlanePoint(frame, cam, e.mousePosition, _tugPlane, out var now))
                        {
                            if (_tugPrevValid) TugDragged?.Invoke(_dragTug, Vector3.ClampMagnitude(now - _tugPrev, 1f));
                            _tugPrev = now;
                            _tugPrevValid = true;
                        }
                        e.Use();
                        return true;
                    }
                    if (_dragSubject >= 0)
                    {
                        if (e.shift) SubjectDragged?.Invoke(_dragSubject, Vector3.zero, e.delta.x * YawSpeed);
                        else if (FloorPoint(frame, cam, e.mousePosition, _dragFloorY, out var now))
                        {
                            if (_dragPrevValid) SubjectDragged?.Invoke(_dragSubject, Vector3.ClampMagnitude(now - _dragPrev, 2f), 0f);
                            _dragPrev = now;
                            _dragPrevValid = true;
                        }
                        e.Use();
                        return true;
                    }
                    studio.RecordCameraUndo("カメラ操作");
                    if (_dragButton == 0 && !e.alt) orbit.Orbit(e.delta);
                    else orbit.Pan(e.delta, frame.height, cam.fieldOfView);
                    orbit.ApplyTo(cam.transform);
                    e.Use();
                    return true;

                case EventType.MouseUp:
                    if (!hot) break;
                    GUIUtility.hotControl = 0;
                    _dragButton = -1;
                    if (_dragSubject >= 0) SubjectDragEnd?.Invoke();
                    if (_dragTug >= 0) { TugEnd?.Invoke(); _downSubject = -1; }
                    _dragTug = -1;
                    if (_undoGroup >= 0)
                    {
                        Undo.FlushUndoRecordObjects();
                        Undo.CollapseUndoOperations(_undoGroup);
                    }
                    _undoGroup = -1;
                    // ほとんど動かさずに離した → その被写体を選ぶ(2 人以上のとき)
                    if (_dragSubject < 0 && _downSubject >= 0 && _downTravel <= ClickSlop && studio.Subjects.Count >= 2)
                        SubjectClicked?.Invoke(_downSubject);
                    _dragSubject = _downSubject = -1;
                    e.Use();
                    break;

                case EventType.ScrollWheel:
                    if (!frame.Contains(e.mousePosition)) break;
                    double nowWheel = EditorApplication.timeSinceStartup;
                    bool sameWheel = _wheelUndoGroup >= 0 && Undo.GetCurrentGroup() == _wheelUndoGroup && (nowWheel - _lastWheelTime) < 0.4;
                    if (!sameWheel)
                    {
                        Undo.IncrementCurrentGroup();
                        _wheelUndoGroup = Undo.GetCurrentGroup();
                        Undo.SetCurrentGroupName("カメラのズーム");
                    }
                    _lastWheelTime = nowWheel;
                    orbit.SyncFrom(cam.transform);
                    studio.RecordCameraUndo("カメラのズーム");
                    orbit.Zoom(e.delta.y);
                    orbit.ApplyTo(cam.transform);
                    Undo.FlushUndoRecordObjects();
                    if (sameWheel) Undo.CollapseUndoOperations(_wheelUndoGroup);
                    e.Use();
                    return true;
            }
            return false;
        }

        // ---- 被写体(複数人) ------------------------------------------------------

        /// <summary>
        /// mouse の下にいる被写体の番号(いなければ -1)。被写体の Humanoid の骨を画面に写した範囲(余白つき)に入っていて、
        /// いちばん近い骨を持つ被写体
        /// </summary>
        public static int PickSubject(Rect frame, Camera cam, StudioSceneManager studio, Vector2 mouse)
        {
            if (cam == null || studio == null) return -1;
            int best = -1;
            float bestDist = float.MaxValue;
            var subjects = studio.Subjects;
            for (int i = 0; i < subjects.Count; i++)
            {
                var sub = subjects[i];
                if (!sub.Visible || !sub.IsValid) continue;
                var t = sub.Clone.Target;
                bool any = false;
                float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue, nearest = float.MaxValue;
                for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LeftThumbProximal; b++)
                {
                    var tr = t.GetBone(b);
                    if (tr == null || !PoseHandles.ToGui(frame, cam, tr.position, out var g)) continue;
                    any = true;
                    xMin = Mathf.Min(xMin, g.x); xMax = Mathf.Max(xMax, g.x);
                    yMin = Mathf.Min(yMin, g.y); yMax = Mathf.Max(yMax, g.y);
                    nearest = Mathf.Min(nearest, (g - mouse).sqrMagnitude);
                }
                if (!any) continue;
                var box = Rect.MinMaxRect(xMin - SubjectPickMargin, yMin - SubjectPickMargin * 2f, xMax + SubjectPickMargin, yMax + SubjectPickMargin);
                if (!box.Contains(mouse) || nearest >= bestDist) continue;
                best = i;
                bestDist = nearest;
            }
            return best;
        }

        /// <summary>プレビュー上の点 gui から、高さ y の水平な床へ下ろした点</summary>
        static bool FloorPoint(Rect frame, Camera cam, Vector2 gui, float y, out Vector3 point) =>
            PlanePoint(frame, cam, gui, new Plane(Vector3.up, new Vector3(0f, y, 0f)), out point);

        /// <summary>プレビュー上の点 gui から、面 plane へ下ろした点</summary>
        static bool PlanePoint(Rect frame, Camera cam, Vector2 gui, Plane plane, out Vector3 point)
        {
            point = default;
            if (cam == null || frame.width < 1f || frame.height < 1f) return false;
            float prevAspect = cam.aspect;
            cam.aspect = frame.width / frame.height;
            var ray = cam.ViewportPointToRay(new Vector3((gui.x - frame.x) / frame.width, (frame.yMax - gui.y) / frame.height, 0f));
            cam.aspect = prevAspect;
            if (!plane.Raycast(ray, out float d) || d > 200f) return false;
            point = ray.GetPoint(d);
            return true;
        }

        // ---- 揺れ:引っぱる点 ------------------------------------------------------

        /// <summary>mouse のいちばん近くにある、引っぱれる点</summary>
        bool PickTug(Rect frame, Camera cam, Vector2 mouse, out int index, out Vector3 world)
        {
            index = -1;
            world = default;
            var points = TugPoints?.Invoke();
            if (points == null || cam == null) return false;
            float best = TugPickRadius * TugPickRadius;
            for (int i = 0; i < points.Count; i++)
            {
                if (!PoseHandles.ToGui(frame, cam, points[i].world, out var g)) continue;
                float d = (g - mouse).sqrMagnitude;
                if (d > best) continue;
                best = d;
                index = i;
                world = points[i].world;
            }
            return index >= 0;
        }

        /// <summary>引っぱれる点(部位ごとの色の丸と名前)。撮影した画像には写らない</summary>
        void DrawTugPoints(Rect frame, Camera cam)
        {
            var points = TugPoints?.Invoke();
            if (points == null || cam == null) return;
            EnsureMarkerStyle();
            for (int i = 0; i < points.Count; i++)
            {
                if (!PoseHandles.ToGui(frame, cam, points[i].world, out var g) || !frame.Contains(g)) continue;
                bool on = i == _dragTug;
                float size = on ? 16f : 12f;
                var r = new Rect(g.x - size * 0.5f, g.y - size * 0.5f, size, size);
                GUI.DrawTexture(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), _markerDot, ScaleMode.StretchToFill, true, 0f, new Color(0f, 0f, 0f, 0.6f), 0f, 0f);
                GUI.DrawTexture(r, _markerDot, ScaleMode.StretchToFill, true, 0f, points[i].color, 0f, 0f);
                var label = new Rect(g.x + 9f, g.y - 9f, 120f, 18f);
                GUI.Label(new Rect(label.x + 1f, label.y + 1f, label.width, label.height), points[i].label, _tugShadowStyle);
                GUI.Label(label, points[i].label, _tugLabelStyle);
            }
        }

        static GUIStyle _tugLabelStyle, _tugShadowStyle;

        static void EnsureMarkerStyle()
        {
            if (_markerDot == null)
            {
                const int n = 32;
                _markerDot = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
                var px = new Color32[n * n];
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n * 0.5f, n * 0.5f)) / (n * 0.5f);
                    px[y * n + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01((1f - d) * n * 0.5f) * 255));
                }
                _markerDot.SetPixels32(px);
                _markerDot.Apply();
            }
            if (_markerStyle == null)
                _markerStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white }, fontSize = 11 };
            if (_tugLabelStyle == null)
            {
                _tugLabelStyle = new GUIStyle(EditorStyles.miniBoldLabel) { normal = { textColor = Color.white } };
                _tugShadowStyle = new GUIStyle(_tugLabelStyle) { normal = { textColor = new Color(0f, 0f, 0f, 0.8f) } };
            }
        }

        /// <summary>2 人以上のとき、各被写体の頭の上に番号の印を出す(選んでいる人は大きく)。撮影した画像には写らない</summary>
        void DrawSubjectMarkers(Rect frame, Camera cam, StudioSceneManager studio)
        {
            var subjects = studio.Subjects;
            if (cam == null || subjects.Count < 2) return;
            EnsureMarkerStyle();
            int active = studio.ActiveIndex;
            for (int i = 0; i < subjects.Count; i++)
            {
                var sub = subjects[i];
                if (!sub.Visible || !sub.IsValid) continue;
                var head = sub.Clone.Target.GetBone(HumanBodyBones.Head);
                if (head == null || !PoseHandles.ToGui(frame, cam, head.position + Vector3.up * 0.3f, out var g)) continue;
                if (!frame.Contains(g)) continue;
                bool on = i == active;
                float size = on ? 22f : 16f;
                var r = new Rect(g.x - size * 0.5f, g.y - size * 0.5f, size, size);
                var color = StudioSubject.Colors[i % StudioSubject.Colors.Length];
                if (on) GUI.DrawTexture(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), _markerDot, ScaleMode.StretchToFill, true, 0f, Color.white, 0f, 0f);
                color.a = on ? 1f : 0.75f;
                GUI.DrawTexture(r, _markerDot, ScaleMode.StretchToFill, true, 0f, color, 0f, 0f);
                _markerStyle.fontSize = on ? 12 : 10;
                GUI.Label(r, (i + 1).ToString(), _markerStyle);
            }
        }

        // ---- ドラッグ&ドロップ ----------------------------------------------------

        void HandleDrop(Rect frame)
        {
            var e = Event.current;
            if (e.type == EventType.DragExited) { _dropHint = null; return; }
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform) return;
            string hint = frame.Contains(e.mousePosition) && DropHint != null ? DropHint(DragAndDrop.objectReferences, DragAndDrop.paths) : null;
            _dropHint = hint;
            if (hint == null) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                var objects = DragAndDrop.objectReferences; // AcceptDrag の前に受け取る
                var paths = DragAndDrop.paths;
                DragAndDrop.AcceptDrag();
                _dropHint = null;
                // 取り込み(アセットの読み込み・パッケージの画面)は描画の外で行う
                NextUpdate.Run(() => Dropped?.Invoke(objects, paths));
            }
            e.Use();
        }

        void DrawHints(Rect frame)
        {
            if (_overlayStyle == null)
            {
                _overlayStyle = new GUIStyle(EditorStyles.boldLabel)
                {
                    alignment = TextAnchor.MiddleCenter, fontSize = 14, wordWrap = true,
                    normal = { textColor = Color.white },
                };
                _hintStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleRight, normal = { textColor = new Color(1f, 1f, 1f, 0.7f) }, padding = new RectOffset(6, 6, 2, 2),
                };
            }
            if (_dropHint != null)
            {
                EditorGUI.DrawRect(frame, new Color(0.1f, 0.35f, 0.8f, 0.35f));
                DrawFrameLines(new Rect(frame.x + 4f, frame.y + 4f, frame.width - 8f, frame.height - 8f), new Color(0.6f, 0.8f, 1f, 0.95f));
                GUI.Label(frame, _dropHint, _overlayStyle);
                return;
            }
            // マウスが乗っているときだけ、ダブルクリックでポーズ調整に入れることを小さく出す
            if (Handles != null && !Handles.Enabled && DoubleClicked != null && frame.Contains(Event.current.mousePosition))
            {
                var content = new GUIContent("ダブルクリックでポーズ調整");
                var size = _hintStyle.CalcSize(content);
                var r = new Rect(frame.xMax - size.x - 6f, frame.y + 6f, size.x, size.y);
                EditorGUI.DrawRect(r, new Color(0f, 0f, 0f, 0.4f));
                GUI.Label(r, content, _hintStyle);
            }
        }

        // ---- ガイド -------------------------------------------------------------

        static void DrawGuides(Rect f, StudioSettings s)
        {
            Rect guideRect = f;
            // 動画タブ表示中(AspectOverride > 0)は動画枠が優先されるため SNS 枠の二重表示を避ける
            if (s.GuideCrop && s.AspectOverride <= 0.01f)
            {
                float a = StudioSettings.CropAspects[Mathf.Clamp(s.CropAspectIndex, 0, StudioSettings.CropAspects.Length - 1)].aspect;
                Rect c = FitAspect(f, a);
                guideRect = c;
                // 枠の外を少し暗くする
                EditorGUI.DrawRect(new Rect(f.x, f.y, f.width, c.y - f.y), CropShade);
                EditorGUI.DrawRect(new Rect(f.x, c.yMax, f.width, f.yMax - c.yMax), CropShade);
                EditorGUI.DrawRect(new Rect(f.x, c.y, c.x - f.x, c.height), CropShade);
                EditorGUI.DrawRect(new Rect(c.xMax, c.y, f.xMax - c.xMax, c.height), CropShade);
                DrawFrameLines(c, CropColor);
            }
            if (s.GuideThirds)
            {
                for (int i = 1; i <= 2; i++)
                {
                    VLine(guideRect, guideRect.x + guideRect.width * i / 3f, GuideColor);
                    HLine(guideRect, guideRect.y + guideRect.height * i / 3f, GuideColor);
                }
            }
            if (s.GuideCenter)
            {
                VLine(guideRect, guideRect.center.x, GuideColor);
                HLine(guideRect, guideRect.center.y, GuideColor);
            }
        }

        static void VLine(Rect f, float x, Color c) => EditorGUI.DrawRect(new Rect(Mathf.Round(x), f.y, 1f, f.height), c);
        static void HLine(Rect f, float y, Color c) => EditorGUI.DrawRect(new Rect(f.x, Mathf.Round(y), f.width, 1f), c);

        static void DrawFrameLines(Rect r, Color c)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - 1f, r.width, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x, r.y, 1f, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax - 1f, r.y, 1f, r.height), c);
        }

        static GUIStyle _captionStyle;

        static void DrawCaption(Rect f, string caption)
        {
            if (string.IsNullOrEmpty(caption)) return;
            if (_captionStyle == null)
                _captionStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(1f, 1f, 1f, 0.85f) },
                    padding = new RectOffset(6, 6, 2, 2),
                };
            var content = new GUIContent(caption, caption + "\n" + CameraHint.tooltip);
            var size = _captionStyle.CalcSize(content);
            const float margin = 6f;
            if (f.width < size.x + margin * 2f || f.height < size.y + margin * 2f) return;
            var r = new Rect(f.x + margin, f.yMax - size.y - margin, size.x, size.y);
            EditorGUI.DrawRect(r, new Color(0f, 0f, 0f, 0.45f));
            GUI.Label(r, content, _captionStyle);
        }

        void DrawChecker(Rect f)
        {
            if (_checker == null)
            {
                _checker = new Texture2D(2, 2, TextureFormat.RGB24, false)
                {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat,
                };
                var a = new Color(0.8f, 0.8f, 0.8f); var b = new Color(0.62f, 0.62f, 0.62f);
                _checker.SetPixels(new[] { a, b, b, a });
                _checker.Apply();
            }
            const float cell = 10f;
            GUI.DrawTextureWithTexCoords(f, _checker, new Rect(0, 0, f.width / (cell * 2f), f.height / (cell * 2f)));
        }

        /// <summary>area の中に、指定アスペクト比で収まる最大の矩形を中央寄せで返す</summary>
        public static Rect FitAspect(Rect area, float aspect)
        {
            float w = area.width;
            float h = w / Mathf.Max(0.01f, aspect);
            if (h > area.height) { h = area.height; w = h * aspect; }
            return new Rect(Mathf.Round(area.x + (area.width - w) * 0.5f), Mathf.Round(area.y + (area.height - h) * 0.5f),
                Mathf.Round(w), Mathf.Round(h));
        }

        void FreeRT()
        {
            if (_rt == null) return;
            _rt.Release();
            UnityEngine.Object.DestroyImmediate(_rt);
            _rt = null;
        }

        public void Dispose()
        {
            FreeRT();
            if (_checker != null) UnityEngine.Object.DestroyImmediate(_checker);
            _checker = null;
        }
    }
}
