using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>重ねる物の種類</summary>
    public enum EditLayerKind { Text, Image, BuiltinStamp }

    /// <summary>付属のスタンプ(コードで作る)</summary>
    public enum BuiltinStamp { Heart, Star, Sparkle, Bubble, NewBadge }

    /// <summary>付属のフレーム(コードで作る)</summary>
    public enum BuiltinFrame { None, Polaroid, Line, Cinema }

    /// <summary>文字・スタンプ 1 つ分。位置は仕上がりの画像に対する割合(左下 0,0 〜 右上 1,1)</summary>
    [Serializable]
    public sealed class EditLayer
    {
        public EditLayerKind Kind;
        public Vector2 Position = new Vector2(0.5f, 0.5f); // 中心
        /// <summary>大きさ:文字は 1 行の高さ、画像は高さ。どちらも仕上がりの短い辺に対する割合</summary>
        public float Size = 0.1f;
        public float Rotation;      // 度(反時計回り)
        public float Opacity = 1f;

        // ---- 文字 ----
        public string Text = "テキスト";
        public string Font = "";    // OS のフォント名。空なら日本語の出る既定のフォント
        public Color Color = Color.white;
        public bool Bold = true;
        public int Align = 1;       // 横の寄せ:0 = Position が左端, 1 = 中央, 2 = 右端(複数行の文字の揃えも兼ねる)
        public int VAlign;          // 縦の寄せ:-1 = Position が下端, 0 = 中央, 1 = 上端
        public float Outline = 0.08f;               // 縁取りの太さ(文字の高さに対する割合。0 でなし)
        public Color OutlineColor = new Color(0.12f, 0.12f, 0.16f, 1f);
        public bool Shadow;
        public Color ShadowColor = new Color(0f, 0f, 0f, 0.5f);
        public Vector2 ShadowOffset = new Vector2(0.04f, -0.04f); // 文字の高さに対する割合

        // ---- 画像 ----
        public string ImagePath = "";   // スタンプの PNG(絶対パスか Assets/ からのパス)
        public BuiltinStamp Stamp;
        public Color Tint = Color.white; // 付属のスタンプの色

        public EditLayer Clone() => (EditLayer)MemberwiseClone();

        public static EditLayer NewText(string text) => new EditLayer { Kind = EditLayerKind.Text, Text = text, Size = 0.09f };

        public static EditLayer NewStamp(BuiltinStamp stamp)
        {
            var l = new EditLayer { Kind = EditLayerKind.BuiltinStamp, Stamp = stamp, Size = 0.18f };
            switch (stamp)
            {
                case BuiltinStamp.Heart: l.Tint = new Color(1f, 0.42f, 0.6f); break;
                case BuiltinStamp.Star: l.Tint = new Color(1f, 0.85f, 0.3f); break;
                case BuiltinStamp.Sparkle: l.Tint = new Color(1f, 0.97f, 0.8f); break;
                case BuiltinStamp.Bubble: l.Tint = Color.white; break;
                case BuiltinStamp.NewBadge: l.Tint = new Color(1f, 0.3f, 0.35f); l.Size = 0.12f; break;
            }
            return l;
        }

        public static EditLayer NewImage(string path) => new EditLayer { Kind = EditLayerKind.Image, ImagePath = path, Size = 0.25f };
    }

    /// <summary>
    /// 1 枚の写真の編集内容。{元の名前}_edit.json に保存し、あとから開き直せる。
    /// 新しい項目は既定値で読み込める(JsonUtility の上書き読み込み)。Version は保存した版。
    /// </summary>
    [Serializable]
    public sealed class PhotoEditDoc
    {
        public const int CurrentVersion = 1;
        public int Version = CurrentVersion;
        public string Source = "";      // 元の PNG のファイル名(同じフォルダ)

        // ---- 切り抜き・回転 ----
        public int Rotate90;            // 0〜3(右回りに 90° ずつ)
        public bool FlipX, FlipY;
        public int AspectIndex;         // EditAspects の番号
        public Rect Crop = new Rect(0f, 0f, 1f, 1f); // 回転・反転した後の画像に対する割合(左下原点)

        // ---- 色 ----
        public int Filter;              // PhotoFilters の番号(0 = なし)
        public float FilterAmount = 1f;
        public ColorAdjust Adjust = new ColorAdjust();
        public string LutPath = "";
        public float LutAmount = 1f;

        // ---- ステッカー ----
        public bool Sticker;
        public float StickerWidth = 0.025f;        // 短い辺に対する割合
        public Color StickerColor = Color.white;
        public bool StickerShadow = true;
        public Vector2 StickerShadowOffset = new Vector2(0.012f, -0.012f);
        public float StickerShadowBlur = 0.5f;
        public float StickerShadowStrength = 0.35f;
        public bool StickerBackground;
        public Color StickerBackgroundColor = new Color(0.95f, 0.93f, 0.98f, 1f);

        // ---- 重ねる物 ----
        public List<EditLayer> Layers = new List<EditLayer>();
        public BuiltinFrame Frame;
        public string FramePath = "";              // 自分の PNG のフレーム(Frame より優先)
        public Color FrameColor = Color.white;

        // ---- 透かし ----
        public bool NoWatermark;                   // この写真には自動の透かしを入れない

        public PhotoEditDoc Clone()
        {
            var json = JsonUtility.ToJson(this);
            var d = new PhotoEditDoc();
            JsonUtility.FromJsonOverwrite(json, d);
            d.Sanitize();
            return d;
        }

        public bool IsIdentity => Rotate90 == 0 && !FlipX && !FlipY && Crop == new Rect(0, 0, 1, 1) && Filter == 0 && Adjust.IsIdentity
                                  && string.IsNullOrEmpty(LutPath) && !Sticker && Layers.Count == 0 && Frame == BuiltinFrame.None && string.IsNullOrEmpty(FramePath);

        public void Sanitize()
        {
            Rotate90 = ((Rotate90 % 4) + 4) % 4;
            AspectIndex = Mathf.Clamp(AspectIndex, 0, EditAspects.Length - 1);
            float x = Mathf.Clamp01(Crop.x), y = Mathf.Clamp01(Crop.y);
            float w = Mathf.Clamp(Crop.width, 0.01f, 1f - x), h = Mathf.Clamp(Crop.height, 0.01f, 1f - y);
            if (float.IsNaN(w) || float.IsNaN(h)) { x = y = 0; w = h = 1; }
            Crop = new Rect(x, y, w, h);
            Filter = Mathf.Clamp(Filter, 0, PhotoFilters.All.Length - 1);
            FilterAmount = Mathf.Clamp01(FilterAmount);
            if (Adjust == null) Adjust = new ColorAdjust();
            Adjust.Sanitize();
            if (LutPath == null) LutPath = "";
            LutAmount = Mathf.Clamp01(LutAmount);
            StickerWidth = Mathf.Clamp(StickerWidth, 0.002f, 0.1f);
            StickerShadowBlur = Mathf.Clamp01(StickerShadowBlur);
            StickerShadowStrength = Mathf.Clamp01(StickerShadowStrength);
            if (Layers == null) Layers = new List<EditLayer>();
            Layers.RemoveAll(l => l == null);
            foreach (var l in Layers)
            {
                l.Size = Mathf.Clamp(l.Size, 0.005f, 3f);
                l.Opacity = Mathf.Clamp01(l.Opacity);
                l.Align = Mathf.Clamp(l.Align, 0, 2);
                l.VAlign = Mathf.Clamp(l.VAlign, -1, 1);
                l.Outline = Mathf.Clamp(l.Outline, 0f, 0.3f);
                if (l.Text == null) l.Text = "";
                if (l.Font == null) l.Font = "";
                if (l.ImagePath == null) l.ImagePath = "";
            }
            if (FramePath == null) FramePath = "";
            if (Source == null) Source = "";
        }

        /// <summary>切り抜きの縦横比のプリセット(0 = 自由, 1 = 元のまま)</summary>
        public static readonly (string label, float aspect)[] EditAspects =
        {
            ("自由", 0f), ("元のまま", -1f), ("1:1", 1f), ("4:5", 4f / 5f), ("3:4", 3f / 4f),
            ("9:16", 9f / 16f), ("16:9", 16f / 9f), ("2:1(X 横長)", 2f),
        };

        // ---- ファイル ----

        public const string EditSuffix = "_edit";
        public const string SheetSuffix = "_sheet";

        /// <summary>元の PNG に対する、仕上がりの PNG のパス({元の名前}_edit.png)</summary>
        public static string EditedPngPath(string sourcePng) =>
            Path.Combine(Path.GetDirectoryName(sourcePng) ?? "", Path.GetFileNameWithoutExtension(sourcePng) + EditSuffix + ".png");

        /// <summary>元の PNG に対する、編集内容の JSON のパス</summary>
        public static string DocPath(string sourcePng) => Path.ChangeExtension(EditedPngPath(sourcePng), ".json");

        /// <summary>仕上げで作った PNG(_edit・_sheet)か</summary>
        public static bool IsDerived(string png)
        {
            string n = Path.GetFileNameWithoutExtension(png);
            if (n.EndsWith(EditSuffix, StringComparison.Ordinal)) return true;
            // 同じ名前があったときの _2 などの連番にも対応する
            int u = n.LastIndexOf('_');
            if (u > 0 && int.TryParse(n.Substring(u + 1), out _)) n = n.Substring(0, u);
            return n.EndsWith(EditSuffix, StringComparison.Ordinal) || n.Contains(SheetSuffix + "_");
        }

        /// <summary>保存した編集内容を読む。無い・壊れているときは null</summary>
        public static PhotoEditDoc Load(string sourcePng)
        {
            string path = DocPath(sourcePng);
            if (!File.Exists(path)) return null;
            try
            {
                var d = new PhotoEditDoc();
                JsonUtility.FromJsonOverwrite(File.ReadAllText(path), d);
                d.Sanitize();
                return d;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SNAP] 編集内容を読み込めませんでした({Path.GetFileName(path)}): {e.Message}");
                return null;
            }
        }

        public void Save(string sourcePng)
        {
            Sanitize();
            Source = Path.GetFileName(sourcePng);
            Version = CurrentVersion;
            File.WriteAllText(DocPath(sourcePng), JsonUtility.ToJson(this, true));
        }
    }

    /// <summary>色の調整(フィルタの値のセットにも使う)。0 で変化なし</summary>
    [Serializable]
    public sealed class ColorAdjust
    {
        public float Exposure;      // EV(-2〜2)
        public float Contrast;      // -1〜1
        public float Saturation;    // -1〜1(-1 で白黒)
        public float Temperature;   // -1〜1
        public float Tint;          // -1〜1
        public float Shadows;       // 暗部 -1〜1
        public float Highlights;    // 明部 -1〜1
        public float Fade;          // 0〜1(黒を持ち上げる)
        public float Vignette;      // 0〜1
        public float Grain;         // 0〜1
        public Color SplitShadow = new Color(0.5f, 0.5f, 0.5f, 0f);    // 暗部に寄せる色(a = 強さ)
        public Color SplitHighlight = new Color(0.5f, 0.5f, 0.5f, 0f); // 明部に寄せる色(a = 強さ)
        public bool Sepia;          // 白黒にしてから茶色に寄せる

        public bool IsIdentity => Mathf.Abs(Exposure) < 1e-4f && Mathf.Abs(Contrast) < 1e-4f && Mathf.Abs(Saturation) < 1e-4f
                                  && Mathf.Abs(Temperature) < 1e-4f && Mathf.Abs(Tint) < 1e-4f && Mathf.Abs(Shadows) < 1e-4f
                                  && Mathf.Abs(Highlights) < 1e-4f && Fade < 1e-4f && Vignette < 1e-4f && Grain < 1e-4f
                                  && SplitShadow.a < 1e-4f && SplitHighlight.a < 1e-4f && !Sepia;

        public ColorAdjust Clone() => (ColorAdjust)MemberwiseClone();

        public void Sanitize()
        {
            Exposure = Mathf.Clamp(Exposure, -2f, 2f);
            Contrast = Mathf.Clamp(Contrast, -1f, 1f);
            Saturation = Mathf.Clamp(Saturation, -1f, 1f);
            Temperature = Mathf.Clamp(Temperature, -1f, 1f);
            Tint = Mathf.Clamp(Tint, -1f, 1f);
            Shadows = Mathf.Clamp(Shadows, -1f, 1f);
            Highlights = Mathf.Clamp(Highlights, -1f, 1f);
            Fade = Mathf.Clamp01(Fade);
            Vignette = Mathf.Clamp01(Vignette);
            Grain = Mathf.Clamp01(Grain);
        }
    }

    /// <summary>
    /// 紹介シート(お披露目テンプレ)の内容。{題名}_sheet_{日時}.json に保存し、開き直せる。
    /// 写真はフォルダの中のファイル名(別のフォルダならフルパス)で持つ。
    /// </summary>
    [Serializable]
    public sealed class SheetDoc
    {
        public int Version = 1;
        public int Template = 3;     // SheetTemplates の番号
        public List<string> Photos = new List<string>();
        public List<Vector2> Focus = new List<Vector2>(); // 枠ごとの見せる位置(0〜1。0.5 = 中央)
        public string Title = "改変お披露目";
        public string Subtitle = "";
        public string Credits = "ベース:\n衣装:\n髪:";
        public bool ShowDate = true;
        public string Date = "";     // 空なら作った日
        public int Palette;          // SheetTemplates.Palettes の番号
        public Color Background = Color.white;
        public Color TextColor = new Color(0.15f, 0.15f, 0.2f, 1f);
        public Color Accent = new Color(1f, 0.45f, 0.6f, 1f);
        public string Font = "";
        public bool NoWatermark;

        // ---- 設定資料(三面図)・表情カタログ用の拡張(旧 JSON では既定値で読まれる) ----
        public List<string> SlotLabels = new List<string>();
        public bool ShowSlotLabels = true;
        /// <summary>表情カタログの列数(0 = 枚数から自動、3〜6 = 固定)</summary>
        public int GridColumns;
        public List<Color> PaletteColors = new List<Color>();
        public bool ShowPalette = true;
        public string HeightText = "";
        public bool ShowHeight = true;
        public string SpecText = "";
        public bool ShowSpec;

        public Vector2 FocusOf(int i) => i >= 0 && i < Focus.Count ? Focus[i] : new Vector2(0.5f, 0.5f);

        public void SetFocus(int i, Vector2 f)
        {
            if (i < 0) return;
            while (Focus.Count <= i) Focus.Add(new Vector2(0.5f, 0.5f));
            Focus[i] = new Vector2(Mathf.Clamp01(f.x), Mathf.Clamp01(f.y));
        }

        public string LabelOf(int i, string fallback = "") =>
            i >= 0 && i < SlotLabels.Count ? (SlotLabels[i] ?? "") : fallback;

        public void SetLabel(int i, string text)
        {
            if (i < 0) return;
            while (SlotLabels.Count <= i) SlotLabels.Add("");
            SlotLabels[i] = text ?? "";
        }

        public SheetDoc Clone()
        {
            var d = new SheetDoc();
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(this), d);
            d.Sanitize();
            return d;
        }

        public void Sanitize()
        {
            Template = Mathf.Clamp(Template, 0, SheetTemplates.All.Length - 1);
            Palette = Mathf.Clamp(Palette, 0, SheetTemplates.Palettes.Length - 1);
            if (Photos == null) Photos = new List<string>();
            if (Focus == null) Focus = new List<Vector2>();
            if (Title == null) Title = "";
            if (Subtitle == null) Subtitle = "";
            if (Credits == null) Credits = "";
            if (Date == null) Date = "";
            if (Font == null) Font = "";
            if (SlotLabels == null) SlotLabels = new List<string>();
            if (PaletteColors == null) PaletteColors = new List<Color>();
            if (HeightText == null) HeightText = "";
            if (SpecText == null) SpecText = "";
            if (GridColumns != 0) GridColumns = Mathf.Clamp(GridColumns, 3, 6);
        }

        public static SheetDoc LoadFile(string json)
        {
            try
            {
                var d = new SheetDoc();
                JsonUtility.FromJsonOverwrite(File.ReadAllText(json), d);
                d.Sanitize();
                return d;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SNAP] 紹介シートを読み込めませんでした({Path.GetFileName(json)}): {e.Message}");
                return null;
            }
        }

        /// <summary>写真のパス(ファイル名だけならフォルダに足す)</summary>
        public string PhotoPath(int i, string folder)
        {
            if (i < 0 || i >= Photos.Count || string.IsNullOrEmpty(Photos[i])) return null;
            string p = Photos[i];
            return Path.IsPathRooted(p) ? p : Path.Combine(folder ?? "", p);
        }
    }
}
