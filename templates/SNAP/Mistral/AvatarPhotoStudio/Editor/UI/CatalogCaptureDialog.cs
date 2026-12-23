using System;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 設定資料(三面図)・表情カタログ / EX アイコン撮影前の軽量オプション小窓。
    /// 選んだ設定は StudioSettings に保存され、2 回目以降はそのまま「撮影する」を押すだけで連写できる。
    /// </summary>
    public sealed class CatalogCaptureDialog : EditorWindow
    {
        enum Kind { ReferenceSheet, ExpressionCatalog }

        static readonly string[] RefPoseLabels = { "自然に立つ(付属)", "元の姿勢(T/Aポーズ)", "今のポーズのまま" };
        static readonly string[] RefSideLabels = { "右向き (+90°)", "左向き (-90°)" };
        static readonly string[] ExprOutputLabels = { "表情一覧シート", "EX アイコン連写", "両方まとめて" };
        static readonly string[] ExprFramingLabels = { "顔アップ(自動)", "上半身(自動)", "今のカメラのまま" };
        static readonly string[] ExprIconSizeLabels = { "256 × 256 (VRC 標準)", "512 × 512 (高精細)" };

        Kind _kind;
        StudioSettings _settings;
        int _totalExpr;
        int _selectedExpr;
        Action _onConfirm;

        public static void ShowReferenceSheet(StudioSettings settings, Action onConfirm)
        {
            var w = CreateInstance<CatalogCaptureDialog>();
            w._kind = Kind.ReferenceSheet;
            w._settings = settings;
            w._onConfirm = onConfirm;
            w.titleContent = new GUIContent("設定資料(三面図)を撮る");
            w.minSize = w.maxSize = new Vector2(410f, 326f);
            w.ShowUtility();
            w.CenterOnMainWin();
        }

        public static void ShowExpressionCatalog(StudioSettings settings, int totalExpr, int selectedExpr, Action onConfirm)
        {
            var w = CreateInstance<CatalogCaptureDialog>();
            w._kind = Kind.ExpressionCatalog;
            w._settings = settings;
            w._totalExpr = Mathf.Max(0, totalExpr);
            w._selectedExpr = Mathf.Max(0, selectedExpr);
            // 2 件以上選択中なら既定で「選択中」にする。選択が無ければ「一覧の全部」に戻す
            if (settings != null)
            {
                if (w._selectedExpr >= 2) settings.ExprScopeMode = 1;
                else if (w._selectedExpr == 0 && settings.ExprScopeMode == 1) settings.ExprScopeMode = 0;
            }
            w._onConfirm = onConfirm;
            w.titleContent = new GUIContent("表情カタログ / EX アイコンを撮る");
            w.minSize = w.maxSize = new Vector2(410f, 346f);
            w.ShowUtility();
            w.CenterOnMainWin();
        }

        void CenterOnMainWin()
        {
            var main = EditorGUIUtility.GetMainWindowPosition();
            var r = position;
            r.x = main.x + (main.width - r.width) * 0.5f;
            r.y = main.y + (main.height - r.height) * 0.5f;
            position = r;
        }

        void OnGUI()
        {
            if (_settings == null) { Close(); return; }

            var e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { Close(); e.Use(); return; }

            EditorGUIUtility.labelWidth = 148f;
            using (new EditorGUILayout.VerticalScope(new GUIStyle { padding = new RectOffset(12, 12, 10, 10) }))
            {
                if (_kind == Kind.ReferenceSheet) DrawReferenceBody();
                else DrawExpressionBody();
            }
        }

        void DrawReferenceBody()
        {
            var s = _settings;

            s.RefPoseMode = EditorGUILayout.Popup(new GUIContent("ポーズ", "三面図を撮るときの姿勢(撮影後は元のポーズに戻ります)"), s.RefPoseMode, RefPoseLabels);
            s.RefSideDir = EditorGUILayout.Popup(new GUIContent("横向き", "横カットの向き"), s.RefSideDir, RefSideLabels);
            s.RefOrtho = EditorGUILayout.Toggle(new GUIContent("平行投影(無歪み)", "遠近の歪みをなくし、正面・横・後ろの頭頂と足元を水平に揃えます"), s.RefOrtho);
            s.RefFlatLight = EditorGUILayout.Toggle(new GUIContent("フラット照明(正確な色)", "影や色調補正を一時的に外し、絵師がスポイトしてもズレない発色で撮ります"), s.RefFlatLight);
            s.RefTransparent = EditorGUILayout.Toggle(new GUIContent("透過で撮る", "シートの配色(白・黒・パステル等)に綺麗に馴染みます"), s.RefTransparent);

            GUILayout.Space(6f);
            GUILayout.Label("シートに最初から載せる項目(あとから変更できます)", EditorStyles.miniBoldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                s.RefShowPalette = EditorGUILayout.ToggleLeft("カラーパレット", s.RefShowPalette, GUILayout.Width(114f));
                s.RefShowHeight = EditorGUILayout.ToggleLeft("身長・ガイド", s.RefShowHeight, GUILayout.Width(104f));
                s.RefShowSpec = EditorGUILayout.ToggleLeft(new GUIContent("スペック(△/PB)", "三角ポリゴン数・マテリアル数・メッシュ数・PhysBone 数を載せます"), s.RefShowSpec);
            }

            GUILayout.FlexibleSpace();
            DrawFooter("設定資料を撮る", true);
        }

        void DrawExpressionBody()
        {
            var s = _settings;

            s.ExprOutputMode = GUILayout.Toolbar(s.ExprOutputMode, ExprOutputLabels);
            GUILayout.Space(6f);

            var scopeLabels = new[] { $"一覧の全部 ({_totalExpr} 件)", $"選択中 ({_selectedExpr} 件)" };
            using (new EditorGUI.DisabledScope(_selectedExpr == 0))
            {
                s.ExprScopeMode = EditorGUILayout.Popup("対象の表情", _selectedExpr == 0 ? 0 : s.ExprScopeMode, scopeLabels);
            }
            s.ExprIncludeDefault = EditorGUILayout.Toggle(new GUIContent("デフォルト顔を含める", "先頭に「表情なし(Default)」を入れます"), s.ExprIncludeDefault);
            s.ExprFramingMode = EditorGUILayout.Popup(new GUIContent("構図", "連写するときのカメラの寄り方"), s.ExprFramingMode, ExprFramingLabels);
            s.ExprTransparent = EditorGUILayout.Toggle(new GUIContent("透過で撮る", "EX メニューの丸枠やシート配色に綺麗に馴染みます"), s.ExprTransparent);

            if (s.ExprOutputMode != 0)
                s.ExprIconSize = EditorGUILayout.Popup(new GUIContent("アイコン解像度", "EX メニュー用 PNG の大きさ"), s.ExprIconSize, ExprIconSizeLabels);

            int targetCount = (s.ExprScopeMode == 1 && _selectedExpr > 0 ? _selectedExpr : _totalExpr) + (s.ExprIncludeDefault ? 1 : 0);
            if (_totalExpr == 0)
                EditorGUILayout.HelpBox("アバターの FX に表情が見つかりませんでした。左の「表情・目線」タブでフォルダ指定や .anim のドロップで追加できます。", MessageType.Info);
            else if (targetCount > SheetTemplates.MaxCatalogSlots && s.ExprOutputMode != 1)
                EditorGUILayout.HelpBox($"対象は {targetCount} 件です。表情一覧シートには先頭 {SheetTemplates.MaxCatalogSlots} 件を配置します(EX アイコン連写は全件出力されます)。", MessageType.Info);
            else
                EditorGUILayout.LabelField($"撮影枚数: {targetCount} 枚", EditorStyles.miniLabel);

            GUILayout.FlexibleSpace();
            string btn = s.ExprOutputMode == 0 ? "表情シートを撮る" : s.ExprOutputMode == 1 ? "EX アイコンを連写" : "シートとアイコンを撮る";
            DrawFooter(btn, targetCount > 0 && (_totalExpr > 0 || s.ExprIncludeDefault));
        }

        void DrawFooter(string confirmLabel, bool canConfirm)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("キャンセル", GUILayout.Width(86f), GUILayout.Height(26f)))
                {
                    Close();
                    return;
                }
                using (new EditorGUI.DisabledScope(!canConfirm))
                {
                    if (GUILayout.Button(confirmLabel, GUILayout.Width(160f), GUILayout.Height(26f)))
                    {
                        _settings.Save();
                        var cb = _onConfirm;
                        Close();
                        NextUpdate.Run(() => cb?.Invoke());
                    }
                }
            }
        }
    }
}
