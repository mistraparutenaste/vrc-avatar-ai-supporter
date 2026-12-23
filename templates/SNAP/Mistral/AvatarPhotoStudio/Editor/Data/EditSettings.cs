using System;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 写真の仕上げ(PhotoEditorWindow)の設定:透かし・X の投稿文・紹介シートの前回の内容など。
    /// EditorPrefs に「プロジェクトごと」に保存する(シーンやアセットには書かない)。
    /// </summary>
    [Serializable]
    public sealed class EditSettings
    {
        // ---- 一覧 ----
        public string Folder = "";          // 空なら撮影の保存先
        public bool ShowDerived;            // 仕上げ済み(_edit・_sheet)も一覧に出す
        public float ThumbSize = 110f;

        // ---- 透かし ----
        public bool WatermarkAuto;          // 保存・コピー・X 投稿のときに自動で入れる
        public bool WatermarkOnCapture;     // 撮影した PNG にも入れる
        public int WatermarkKind;           // 0 = 文字, 1 = 画像
        public string WatermarkText = "";
        public string WatermarkImage = "";
        public int WatermarkCorner;         // WatermarkCorners の番号
        public float WatermarkSize = 0.035f;  // 文字の高さ(画像は高さ)。短い辺に対する割合
        public float WatermarkMargin = 0.025f;
        public float WatermarkOpacity = 0.8f;
        public Color WatermarkColor = Color.white;
        public bool WatermarkOutline = true;
        public string WatermarkFont = "";

        public static readonly string[] WatermarkKindLabels = { "文字", "画像" };
        public static readonly string[] WatermarkCorners = { "右下", "左下", "右上", "左上", "中央下" };

        // ---- X 投稿 ----
        public string PostTemplate = "{アバター}を撮りました📸\n{ハッシュタグ}";
        public string Hashtags = "#VRChat #VRChat_アバター紹介 #SNAP_PhotoStudio";
        public int XCount = 1;              // 何枚で投稿するか(切り抜き確認)
        public int XIndex;                  // 何枚目か
        public bool XGuide = true;          // キャンバスに X の枠を出す
        public bool HideXPasteGuide;        // X を開く前の Ctrl+V 貼り付け案内を出さない

        // ---- 紹介シート(前回の内容) ----
        public int SheetTemplate = 3;
        public string SheetTitle = "改変お披露目";
        public string SheetCredits = "ベース:\n衣装:\n髪:";
        public int SheetPalette;
        public string LastLutFolder = "";
        public string LastStampFolder = "";

        public bool HasWatermark => WatermarkKind == 0 ? !string.IsNullOrWhiteSpace(WatermarkText) : !string.IsNullOrEmpty(WatermarkImage);

        static string PrefsKey => "SNAP.AvatarPhotoStudio.Edit." + PlayerSettings.productGUID;

        /// <summary>変わったときに開いているウィンドウへ知らせる(撮影ウィンドウと仕上げのウィンドウで共有)</summary>
        public static event Action Changed;

        public static EditSettings Load()
        {
            var s = new EditSettings();
            string json = EditorPrefs.GetString(PrefsKey, "");
            if (!string.IsNullOrEmpty(json))
            {
                try { JsonUtility.FromJsonOverwrite(json, s); }
                catch (Exception e) { Debug.LogWarning($"[SNAP] 仕上げの設定を読み込めなかったため既定値を使います: {e.Message}"); }
            }
            s.Sanitize();
            return s;
        }

        public void Save()
        {
            Sanitize();
            EditorPrefs.SetString(PrefsKey, JsonUtility.ToJson(this));
            Changed?.Invoke();
        }

        public void Sanitize()
        {
            if (Folder == null) Folder = "";
            ThumbSize = Mathf.Clamp(ThumbSize, 64f, 220f);
            WatermarkKind = Mathf.Clamp(WatermarkKind, 0, 1);
            WatermarkCorner = Mathf.Clamp(WatermarkCorner, 0, WatermarkCorners.Length - 1);
            WatermarkSize = Mathf.Clamp(WatermarkSize, 0.01f, 0.3f);
            WatermarkMargin = Mathf.Clamp(WatermarkMargin, 0f, 0.2f);
            WatermarkOpacity = Mathf.Clamp01(WatermarkOpacity);
            if (WatermarkText == null) WatermarkText = "";
            if (WatermarkImage == null) WatermarkImage = "";
            if (WatermarkFont == null) WatermarkFont = "";
            if (PostTemplate == null) PostTemplate = "";
            if (Hashtags == null) Hashtags = "";
            XCount = Mathf.Clamp(XCount, 1, 4);
            XIndex = Mathf.Clamp(XIndex, 0, XCount - 1);
            SheetTemplate = Mathf.Clamp(SheetTemplate, 0, SheetTemplates.All.Length - 1);
            SheetPalette = Mathf.Clamp(SheetPalette, 0, SheetTemplates.Palettes.Length - 1);
            if (SheetTitle == null) SheetTitle = "";
            if (SheetCredits == null) SheetCredits = "";
            if (LastLutFolder == null) LastLutFolder = "";
            if (LastStampFolder == null) LastStampFolder = "";
        }

        /// <summary>透かしを 1 つの重ねる物として作る(仕上がりの縦横比に合わせて位置を決める)</summary>
        public EditLayer WatermarkLayer(float aspect, out bool imageFile)
        {
            imageFile = WatermarkKind == 1;
            var l = imageFile ? EditLayer.NewImage(WatermarkImage) : EditLayer.NewText(WatermarkText);
            l.Size = WatermarkSize;
            l.Opacity = WatermarkOpacity;
            l.Color = WatermarkColor;
            l.Bold = true;
            l.Outline = WatermarkOutline ? 0.1f : 0f;
            l.OutlineColor = new Color(0f, 0f, 0f, 0.55f);
            l.Font = WatermarkFont;
            // 位置:短い辺を 1 としたときの余白を、横・縦それぞれの割合に直す。角に合わせて、文字・画像の端を Position に寄せる
            float shortSide = Mathf.Min(aspect, 1f);
            float mx = WatermarkMargin * shortSide / aspect, my = WatermarkMargin * shortSide;
            switch (WatermarkCorner)
            {
                case 0: l.Position = new Vector2(1f - mx, my); l.Align = 2; l.VAlign = -1; break;
                case 1: l.Position = new Vector2(mx, my); l.Align = 0; l.VAlign = -1; break;
                case 2: l.Position = new Vector2(1f - mx, 1f - my); l.Align = 2; l.VAlign = 1; break;
                case 3: l.Position = new Vector2(mx, 1f - my); l.Align = 0; l.VAlign = 1; break;
                default: l.Position = new Vector2(0.5f, my); l.Align = 1; l.VAlign = -1; break;
            }
            return l;
        }

    }
}
