using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 仕上げのウィンドウの中央:仕上がりのプレビューと、その上での直接の操作。
    ///   文字・スタンプ … クリックで選ぶ、ドラッグで移動、四隅の四角で拡大縮小、上の丸で回す(Shift で 15° ずつ)
    ///   切り抜きのタブ … 切り抜く前の全体に枠を重ねる。中をドラッグで移動、角・辺で大きさ(縦横比を決めているときは角だけ)
    ///   紹介シート     … 枠をクリックで選ぶ、選んだ枠の中をドラッグで写真の見せる位置をずらす
    ///   X 投稿のタブ   … X のタイムラインで見える範囲を点線の枠で重ねる
    /// PNG をドロップすると、スタンプとして重ねる(紹介シートではその枠に入れる)
    /// </summary>
    public sealed partial class PhotoEditorWindow
    {
        enum DragMode { None, Move, Scale, Rotate, Crop, SlotPan }

        const float HandleSize = 9f;
        const float RotateHandleGap = 24f;

        DragMode _dragMode;
        int _cropHandle;
        Vector2 _dragStartMouse;
        EditLayer _dragStartLayer;
        Rect _dragStartCrop;
        Vector2 _dragStartFocus;
        float _dragStartAngle;
        Rect _imageRect;
        static Texture2D _checker;

        void DrawCanvas(Rect area)
        {
            var e = Event.current;
            if (e.type == EventType.Repaint) EditorGUI.DrawRect(area, new Color(0.14f, 0.14f, 0.15f));
            HandleCanvasDrop(area);
            if (_display == null || !_display.IsCreated())
            {
                if (_display != null) _dirty = true;
                var style = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { fontSize = 12, wordWrap = true };
                string text = _mode == Mode.Sheet ? "紹介シートを描いています…"
                    : _lib.Items.Count == 0 ? "写真がまだありません。\n撮影ウィンドウで撮ると、左の一覧に出ます。"
                    : "左の一覧から写真を選んでください";
                GUI.Label(area, text, style);
                return;
            }
            var inner = new Rect(area.x + 12f, area.y + 12f, area.width - 24f, area.height - 24f);
            var r = PreviewPanel.FitAspect(inner, _display.width / (float)_display.height);
            _imageRect = r;
            if (e.type == EventType.Repaint)
            {
                DrawChecker(r);
                GUI.DrawTexture(r, _display, ScaleMode.StretchToFill, true);
            }

            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (_mode == Mode.Sheet) SheetCanvas(r, id);
            else if (ShowingUncropped) CropCanvas(r, id);
            else LayerCanvas(r, id);
            if (_tab == Tab.X && _es.XGuide) DrawXGuide(r);

            if (e.type == EventType.Repaint)
            {
                string size = $"{_fullSize.x} × {_fullSize.y}";
                var label = new GUIContent(ShowingUncropped ? "切り抜き後: " + size : size);
                var st = EditorStyles.miniLabel;
                var sz = st.CalcSize(label);
                var lr = new Rect(r.x, r.yMax + 1f, sz.x + 8f, 14f);
                if (lr.yMax <= area.yMax) GUI.Label(lr, label, st);
            }
        }

        static void DrawChecker(Rect f)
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

        // ---- 座標 ----

        /// <summary>画像の割合(左下原点)→ 画面の点</summary>
        static Vector2 ToGui(Rect r, Vector2 n) => new Vector2(r.x + n.x * r.width, r.yMax - n.y * r.height);

        /// <summary>画面の点 → 画像の割合(左下原点)</summary>
        static Vector2 ToNorm(Rect r, Vector2 g) => new Vector2((g.x - r.x) / r.width, (r.yMax - g.y) / r.height);

        /// <summary>重ねる物の四隅(画面の点。左下・右下・右上・左上)と、回す丸の位置</summary>
        Vector2[] LayerCorners(Rect r, EditLayer l, out Vector2 rotateHandle, out Vector2 centerGui)
        {
            float W = _fullSize.x, H = _fullSize.y;
            var (c, size) = _composer.LayerBox(l, W, H);
            var rot = Quaternion.Euler(0, 0, l.Rotation);
            var pts = new Vector2[4];
            var signs = new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(1, 1), new Vector2(-1, 1) };
            for (int i = 0; i < 4; i++)
            {
                var v = rot * new Vector3(signs[i].x * size.x * 0.5f, signs[i].y * size.y * 0.5f, 0);
                pts[i] = ToGui(r, new Vector2((c.x + v.x) / W, (c.y + v.y) / H));
            }
            centerGui = ToGui(r, new Vector2(c.x / W, c.y / H));
            var topMid = (pts[2] + pts[3]) * 0.5f;
            var up = (topMid - centerGui).normalized;
            if (up.sqrMagnitude < 1e-4f) up = Vector2.down;
            rotateHandle = topMid + up * RotateHandleGap;
            return pts;
        }

        static bool InQuad(Vector2[] q, Vector2 p, float tol)
        {
            // 四角形(凸)の中か:各辺の同じ側にあるか。tol だけ外側まで許す
            bool? sign = null;
            var center = (q[0] + q[1] + q[2] + q[3]) * 0.25f;
            for (int i = 0; i < 4; i++)
            {
                var a = q[i]; var b = q[(i + 1) % 4];
                var edge = (b - a).normalized;
                var n = new Vector2(-edge.y, edge.x);
                if (Vector2.Dot(center - a, n) < 0) n = -n; // 内向きにそろえる
                float d = Vector2.Dot(p - a, n);
                if (d < -tol) return false;
                sign = true;
            }
            return sign.HasValue;
        }

        // ---- 文字・スタンプ ----

        void LayerCanvas(Rect r, int id)
        {
            var e = Event.current;
            var layers = _doc.Layers;
            if (_selectedLayer >= layers.Count) _selectedLayer = -1;

            // 選んでいるものの枠と印
            Vector2[] sel = null; Vector2 rotHandle = default, center = default;
            if (_selectedLayer >= 0)
            {
                sel = LayerCorners(r, layers[_selectedLayer], out rotHandle, out center);
                if (e.type == EventType.Repaint)
                {
                    Handles.color = new Color(0f, 0f, 0f, 0.5f);
                    Handles.DrawAAPolyLine(4f, sel[0], sel[1], sel[2], sel[3], sel[0]);
                    Handles.color = new Color(0.35f, 0.75f, 1f, 1f);
                    Handles.DrawAAPolyLine(2f, sel[0], sel[1], sel[2], sel[3], sel[0]);
                    Handles.DrawAAPolyLine(2f, (sel[2] + sel[3]) * 0.5f, rotHandle);
                    foreach (var p in sel) DrawHandleBox(p);
                    DrawHandleCircle(rotHandle);
                }
            }

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown when e.button == 0 && r.Contains(e.mousePosition):
                {
                    var m = e.mousePosition;
                    _dragStartMouse = m;
                    if (sel != null && (m - rotHandle).magnitude <= HandleSize + 2f)
                    {
                        _dragMode = DragMode.Rotate;
                        _dragStartLayer = layers[_selectedLayer].Clone();
                        _dragStartAngle = Angle(center, m);
                    }
                    else if (sel != null && sel.Any(p => (m - p).magnitude <= HandleSize + 2f))
                    {
                        _dragMode = DragMode.Scale;
                        _dragStartLayer = layers[_selectedLayer].Clone();
                        _dragStartAngle = Mathf.Max(1f, (m - center).magnitude);
                    }
                    else
                    {
                        // 上に重なっているものから順に当たりを見る
                        int hit = -1;
                        for (int i = layers.Count - 1; i >= 0; i--)
                        {
                            var q = LayerCorners(r, layers[i], out _, out _);
                            if (InQuad(q, m, 4f)) { hit = i; break; }
                        }
                        if (hit < 0)
                        {
                            if (_selectedLayer >= 0) { _selectedLayer = -1; MarkDirty(); }
                            break;
                        }
                        if (hit != _selectedLayer) { _selectedLayer = hit; MarkDirty(); }
                        _dragMode = DragMode.Move;
                        _dragStartLayer = layers[hit].Clone();
                    }
                    Undo.RecordObject(this, _dragMode == DragMode.Rotate ? "回転" : _dragMode == DragMode.Scale ? "大きさ" : "移動");
                    GUIUtility.hotControl = id;
                    e.Use();
                    break;
                }
                case EventType.MouseDrag when GUIUtility.hotControl == id && _selectedLayer >= 0 && _dragStartLayer != null:
                {
                    var l = layers[_selectedLayer];
                    var m = e.mousePosition;
                    switch (_dragMode)
                    {
                        case DragMode.Move:
                        {
                            var d = ToNorm(r, m) - ToNorm(r, _dragStartMouse);
                            l.Position = _dragStartLayer.Position + d;
                            break;
                        }
                        case DragMode.Scale:
                        {
                            float k = (m - center).magnitude / _dragStartAngle;
                            l.Size = Mathf.Clamp(_dragStartLayer.Size * k, 0.005f, 3f);
                            break;
                        }
                        case DragMode.Rotate:
                        {
                            float a = _dragStartLayer.Rotation + Mathf.DeltaAngle(_dragStartAngle, Angle(center, m));
                            if (e.shift) a = Mathf.Round(a / 15f) * 15f;
                            l.Rotation = Mathf.Repeat(a + 180f, 360f) - 180f;
                            break;
                        }
                    }
                    MarkDirty();
                    e.Use();
                    break;
                }
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    _dragMode = DragMode.None;
                    _dragStartLayer = null;
                    e.Use();
                    break;
            }
        }

        /// <summary>画面の点の、中心から見た角度(画像の向き:反時計回りが +)</summary>
        static float Angle(Vector2 center, Vector2 p) => Mathf.Atan2(-(p.y - center.y), p.x - center.x) * Mathf.Rad2Deg;

        static void DrawHandleBox(Vector2 p)
        {
            var rr = new Rect(p.x - HandleSize * 0.5f, p.y - HandleSize * 0.5f, HandleSize, HandleSize);
            EditorGUI.DrawRect(new Rect(rr.x - 1, rr.y - 1, rr.width + 2, rr.height + 2), new Color(0f, 0f, 0f, 0.6f));
            EditorGUI.DrawRect(rr, Color.white);
        }

        static void DrawHandleCircle(Vector2 p)
        {
            Handles.color = new Color(0f, 0f, 0f, 0.6f);
            Handles.DrawSolidDisc(p, Vector3.forward, HandleSize * 0.5f + 1.5f);
            Handles.color = new Color(0.35f, 0.75f, 1f, 1f);
            Handles.DrawSolidDisc(p, Vector3.forward, HandleSize * 0.5f);
        }

        // ---- 切り抜き ----

        /// <summary>切り抜きの縦横比(割合の幅 / 割合の高さ)。0 なら自由</summary>
        float CropNormAspect()
        {
            if (_src == null) return 0f;
            float a = PhotoEditDoc.EditAspects[_doc.AspectIndex].aspect;
            if (a == 0f) return 0f;
            var rs = PhotoComposer.RotatedSize(_src.width, _src.height, _doc.Rotate90);
            if (a < 0f) a = (float)rs.x / rs.y;
            return a * rs.y / rs.x;
        }

        void CropCanvas(Rect r, int id)
        {
            var e = Event.current;
            var c = _doc.Crop;
            var g0 = ToGui(r, new Vector2(c.xMin, c.yMax)); // 左上
            var g1 = ToGui(r, new Vector2(c.xMax, c.yMin)); // 右下
            var cr = Rect.MinMaxRect(g0.x, g0.y, g1.x, g1.y);
            bool locked = CropNormAspect() > 0f;
            // 角:0 左下 1 右下 2 右上 3 左上 / 辺:4 左 5 右 6 下 7 上 / 8 中
            var corners = new[] { new Vector2(cr.xMin, cr.yMax), new Vector2(cr.xMax, cr.yMax), new Vector2(cr.xMax, cr.yMin), new Vector2(cr.xMin, cr.yMin) };
            var edges = new[] { new Vector2(cr.xMin, cr.center.y), new Vector2(cr.xMax, cr.center.y), new Vector2(cr.center.x, cr.yMax), new Vector2(cr.center.x, cr.yMin) };

            if (e.type == EventType.Repaint)
            {
                var dim = new Color(0f, 0f, 0f, 0.55f);
                EditorGUI.DrawRect(Rect.MinMaxRect(r.xMin, r.yMin, r.xMax, cr.yMin), dim);
                EditorGUI.DrawRect(Rect.MinMaxRect(r.xMin, cr.yMax, r.xMax, r.yMax), dim);
                EditorGUI.DrawRect(Rect.MinMaxRect(r.xMin, cr.yMin, cr.xMin, cr.yMax), dim);
                EditorGUI.DrawRect(Rect.MinMaxRect(cr.xMax, cr.yMin, r.xMax, cr.yMax), dim);
                Handles.color = new Color(1f, 1f, 1f, 0.35f);
                for (int i = 1; i < 3; i++)
                {
                    float x = cr.x + cr.width * i / 3f, y = cr.y + cr.height * i / 3f;
                    Handles.DrawAAPolyLine(1f, new Vector3(x, cr.yMin), new Vector3(x, cr.yMax));
                    Handles.DrawAAPolyLine(1f, new Vector3(cr.xMin, y), new Vector3(cr.xMax, y));
                }
                Handles.color = Color.white;
                Handles.DrawAAPolyLine(2f, corners[0], corners[1], corners[2], corners[3], corners[0]);
                foreach (var p in corners) DrawHandleBox(p);
                if (!locked) foreach (var p in edges) DrawHandleBox(p);
            }

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown when e.button == 0 && r.Contains(e.mousePosition):
                {
                    var m = e.mousePosition;
                    int h = -1;
                    for (int i = 0; i < 4 && h < 0; i++) if ((m - corners[i]).magnitude <= HandleSize + 3f) h = i;
                    if (!locked) for (int i = 0; i < 4 && h < 0; i++) if ((m - edges[i]).magnitude <= HandleSize + 3f) h = 4 + i;
                    if (h < 0 && cr.Contains(m)) h = 8;
                    if (h < 0) break;
                    Undo.RecordObject(this, "切り抜き");
                    _cropHandle = h;
                    _dragMode = DragMode.Crop;
                    _dragStartMouse = m;
                    _dragStartCrop = c;
                    GUIUtility.hotControl = id;
                    e.Use();
                    break;
                }
                case EventType.MouseDrag when GUIUtility.hotControl == id && _dragMode == DragMode.Crop:
                    _doc.Crop = DragCrop(_dragStartCrop, _cropHandle, ToNorm(r, _dragStartMouse), ToNorm(r, e.mousePosition), CropNormAspect());
                    MarkDirty();
                    e.Use();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    _dragMode = DragMode.None;
                    e.Use();
                    break;
            }
        }

        /// <summary>切り抜きの枠をドラッグで動かした結果(割合)。ka = 縦横比(割合の幅 / 割合の高さ。0 で自由)</summary>
        public static Rect DragCrop(Rect start, int handle, Vector2 from, Vector2 to, float ka)
        {
            const float min = 0.02f;
            var m = new Vector2(Mathf.Clamp01(to.x), Mathf.Clamp01(to.y));
            if (handle == 8)
            {
                var d = to - from;
                float x = Mathf.Clamp(start.x + d.x, 0f, 1f - start.width), y = Mathf.Clamp(start.y + d.y, 0f, 1f - start.height);
                return new Rect(x, y, start.width, start.height);
            }
            if (handle < 4)
            {
                // 反対の角を止める
                var fixedPt = handle == 0 ? new Vector2(start.xMax, start.yMax) : handle == 1 ? new Vector2(start.xMin, start.yMax)
                            : handle == 2 ? new Vector2(start.xMin, start.yMin) : new Vector2(start.xMax, start.yMin);
                float sx = m.x >= fixedPt.x ? 1f : -1f, sy = m.y >= fixedPt.y ? 1f : -1f;
                float w = Mathf.Max(min, Mathf.Abs(m.x - fixedPt.x)), h = Mathf.Max(min, Mathf.Abs(m.y - fixedPt.y));
                float maxW = sx > 0 ? 1f - fixedPt.x : fixedPt.x, maxH = sy > 0 ? 1f - fixedPt.y : fixedPt.y;
                w = Mathf.Min(w, maxW); h = Mathf.Min(h, maxH);
                if (ka > 0f)
                {
                    if (w / h > ka) w = h * ka; else h = w / ka;
                    if (w > maxW) { w = maxW; h = w / ka; }
                    if (h > maxH) { h = maxH; w = h * ka; }
                }
                float x0 = sx > 0 ? fixedPt.x : fixedPt.x - w, y0 = sy > 0 ? fixedPt.y : fixedPt.y - h;
                return new Rect(x0, y0, Mathf.Max(min, w), Mathf.Max(min, h));
            }
            var rr = start;
            switch (handle)
            {
                case 4: rr.xMin = Mathf.Min(m.x, start.xMax - min); break;
                case 5: rr.xMax = Mathf.Max(m.x, start.xMin + min); break;
                case 6: rr.yMin = Mathf.Min(m.y, start.yMax - min); break;
                case 7: rr.yMax = Mathf.Max(m.y, start.yMin + min); break;
            }
            return rr;
        }

        /// <summary>縦横比に合わせて、今の枠の中心でいちばん大きな枠にする</summary>
        void FitCropToAspect()
        {
            float ka = CropNormAspect();
            if (ka <= 0f) return;
            _doc.Crop = CenteredRect(ka, new Rect(0, 0, 1, 1));
        }

        /// <summary>area(割合)の中で、縦横比 ka(割合の幅 / 高さ)の中央の最大の枠</summary>
        public static Rect CenteredRect(float ka, Rect area)
        {
            float w = area.width, h = w / ka;
            if (h > area.height) { h = area.height; w = h * ka; }
            return new Rect(area.x + (area.width - w) * 0.5f, area.y + (area.height - h) * 0.5f, w, h);
        }

        // ---- X の切り抜き確認 ----

        void DrawXGuide(Rect r)
        {
            if (Event.current.type != EventType.Repaint) return;
            float aspect = r.width / r.height;
            var vis = XShare.VisibleRect(aspect, XShare.DisplayAspect(_es.XCount, _es.XIndex, aspect));
            if (vis.width > 0.999f && vis.height > 0.999f) return;
            var a = ToGui(r, new Vector2(vis.xMin, vis.yMax));
            var b = ToGui(r, new Vector2(vis.xMax, vis.yMin));
            var vr = Rect.MinMaxRect(a.x, a.y, b.x, b.y);
            var dim = new Color(0f, 0f, 0f, 0.5f);
            EditorGUI.DrawRect(Rect.MinMaxRect(r.xMin, r.yMin, r.xMax, vr.yMin), dim);
            EditorGUI.DrawRect(Rect.MinMaxRect(r.xMin, vr.yMax, r.xMax, r.yMax), dim);
            EditorGUI.DrawRect(Rect.MinMaxRect(r.xMin, vr.yMin, vr.xMin, vr.yMax), dim);
            EditorGUI.DrawRect(Rect.MinMaxRect(vr.xMax, vr.yMin, r.xMax, vr.yMax), dim);
            Handles.color = new Color(0.4f, 0.8f, 1f, 1f);
            Handles.DrawDottedLines(new Vector3[]
            {
                new Vector3(vr.xMin, vr.yMin), new Vector3(vr.xMax, vr.yMin), new Vector3(vr.xMax, vr.yMin), new Vector3(vr.xMax, vr.yMax),
                new Vector3(vr.xMax, vr.yMax), new Vector3(vr.xMin, vr.yMax), new Vector3(vr.xMin, vr.yMax), new Vector3(vr.xMin, vr.yMin),
            }, 4f);
            var label = new GUIContent("X のタイムラインで見える範囲(目安)");
            var st = EditorStyles.whiteMiniLabel;
            var sz = st.CalcSize(label);
            var lr = new Rect(vr.x + 4f, vr.y + 4f, sz.x + 6f, sz.y + 2f);
            EditorGUI.DrawRect(lr, new Color(0f, 0f, 0f, 0.6f));
            GUI.Label(new Rect(lr.x + 3f, lr.y + 1f, sz.x, sz.y), label, st);
        }

        // ---- 紹介シート ----

        void SheetCanvas(Rect r, int id)
        {
            var e = Event.current;
            var resolved = SheetTemplates.Resolve(_sheet);
            if (_selectedSlot >= resolved.Slots.Length) _selectedSlot = -1;
            int hover = -1;
            for (int i = 0; i < resolved.Slots.Length; i++)
            {
                var g = SlotGui(r, resolved, i);
                if (g.Contains(e.mousePosition)) hover = i;
                if (e.type == EventType.Repaint && (i == _selectedSlot || i == hover))
                {
                    var c = i == _selectedSlot ? new Color(0.35f, 0.75f, 1f, 1f) : new Color(1f, 1f, 1f, 0.6f);
                    Handles.color = c;
                    Handles.DrawAAPolyLine(i == _selectedSlot ? 3f : 2f, new Vector3(g.xMin, g.yMin), new Vector3(g.xMax, g.yMin), new Vector3(g.xMax, g.yMax), new Vector3(g.xMin, g.yMax), new Vector3(g.xMin, g.yMin));
                    if (i == _selectedSlot)
                    {
                        var label = new GUIContent($"枠 {i + 1}:一覧の写真をクリックで入れる / ドラッグで位置");
                        var st = EditorStyles.whiteMiniLabel;
                        var sz = st.CalcSize(label);
                        var lr = new Rect(g.x + 3f, g.y + 3f, Mathf.Min(sz.x + 6f, g.width - 6f), sz.y + 2f);
                        EditorGUI.DrawRect(lr, new Color(0f, 0f, 0f, 0.6f));
                        GUI.Label(new Rect(lr.x + 3f, lr.y + 1f, lr.width - 3f, sz.y), label, st);
                    }
                }
            }
            if (hover >= 0 && e.type == EventType.MouseMove) Repaint();

            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown when e.button == 0 && r.Contains(e.mousePosition):
                    if (hover < 0) { _selectedSlot = -1; Repaint(); break; }
                    _selectedSlot = hover;
                    if (_sheet.PhotoPath(hover, Folder) != null)
                    {
                        Undo.RecordObject(this, "写真の位置");
                        _dragMode = DragMode.SlotPan;
                        _dragStartMouse = e.mousePosition;
                        _dragStartFocus = _sheet.FocusOf(hover);
                        GUIUtility.hotControl = id;
                    }
                    e.Use();
                    Repaint();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id && _dragMode == DragMode.SlotPan && _selectedSlot >= 0:
                {
                    var tex = SheetPhoto(_selectedSlot);
                    if (tex == null) break;
                    var g = SlotGui(r, resolved, _selectedSlot);
                    var uv = SheetComposer.CoverUv((float)tex.width / tex.height, g.width / g.height, _dragStartFocus);
                    var d = e.mousePosition - _dragStartMouse;
                    var f = _dragStartFocus;
                    if (uv.width < 0.999f) f.x -= d.x / g.width * uv.width / (1f - uv.width);
                    if (uv.height < 0.999f) f.y += d.y / g.height * uv.height / (1f - uv.height);
                    _sheet.SetFocus(_selectedSlot, f);
                    MarkDirty();
                    e.Use();
                    break;
                }
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    _dragMode = DragMode.None;
                    e.Use();
                    break;
            }
        }

        static Rect SlotGui(Rect r, ResolvedSheet resolved, int i)
        {
            var s = resolved.Slots[i];
            var a = ToGui(r, new Vector2(s.xMin, s.yMax));
            var b = ToGui(r, new Vector2(s.xMax, s.yMin));
            return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
        }

        // ---- ドロップ ----

        void HandleCanvasDrop(Rect area)
        {
            var e = Event.current;
            if ((e.type != EventType.DragUpdated && e.type != EventType.DragPerform) || !area.Contains(e.mousePosition)) return;
            var paths = DroppedImages();
            if (paths.Length == 0) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                if (_mode == Mode.Sheet)
                {
                    var resolved = SheetTemplates.Resolve(_sheet);
                    int slot = -1;
                    for (int i = 0; i < resolved.Slots.Length; i++) if (SlotGui(_imageRect, resolved, i).Contains(e.mousePosition)) slot = i;
                    if (slot < 0) slot = Mathf.Max(0, _selectedSlot);
                    int limit = resolved.Template.IsDynamicGrid ? SheetTemplates.MaxCatalogSlots : resolved.Slots.Length;
                    for (int k = 0; k < paths.Length && slot + k < limit; k++) SetSlotPhoto(slot + k, paths[k]);
                }
                else if (_src != null)
                {
                    Undo.RecordObject(this, "スタンプを足す");
                    var at = _imageRect.width > 0 ? ToNorm(_imageRect, e.mousePosition) : new Vector2(0.5f, 0.5f);
                    foreach (var p in paths)
                    {
                        var l = EditLayer.NewImage(p);
                        l.Position = new Vector2(Mathf.Clamp01(at.x), Mathf.Clamp01(at.y));
                        _doc.Layers.Add(l);
                        at += new Vector2(0.04f, -0.04f);
                    }
                    _selectedLayer = _doc.Layers.Count - 1;
                    if (_tab == Tab.Crop) _tab = Tab.Layers;
                    _es.LastStampFolder = Path.GetDirectoryName(PhotoComposer.ResolvePath(paths[0]));
                    MarkDirty();
                }
            }
            e.Use();
        }

        /// <summary>ドラッグ中の画像(エクスプローラーの PNG・JPG か、Project の画像)のパス</summary>
        static string[] DroppedImages()
        {
            var list = new System.Collections.Generic.List<string>();
            foreach (var o in DragAndDrop.objectReferences)
            {
                if (!(o is Texture2D)) continue;
                string p = AssetDatabase.GetAssetPath(o);
                if (!string.IsNullOrEmpty(p)) list.Add(p);
            }
            if (list.Count == 0 && DragAndDrop.paths != null)
            {
                foreach (var p in DragAndDrop.paths)
                {
                    string ext = Path.GetExtension(p).ToLowerInvariant();
                    if (ext == ".png" || ext == ".jpg" || ext == ".jpeg") list.Add(p);
                }
            }
            return list.Distinct().ToArray();
        }

        void SetSlotPhoto(int slot, string path)
        {
            Undo.RecordObject(this, "紹介シートの写真");
            while (_sheet.Photos.Count <= slot) _sheet.Photos.Add("");
            string full = PhotoComposer.ResolvePath(path);
            string dir = Path.GetDirectoryName(full);
            _sheet.Photos[slot] = string.Equals(NormalizeDir(dir), NormalizeDir(Folder), System.StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(full) : full;
            _sheet.SetFocus(slot, new Vector2(0.5f, 0.5f));
            MarkDirty();
        }
    }
}
