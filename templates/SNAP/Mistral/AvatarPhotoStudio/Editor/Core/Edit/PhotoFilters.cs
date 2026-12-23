using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 付属のフィルタ。画像のファイル(LUT)は同梱せず、色の調整の値のセットで表す。
    /// 「強さ」で元の色と混ぜる(PhotoComposer)。
    /// </summary>
    public static class PhotoFilters
    {
        public static readonly (string name, ColorAdjust adjust)[] All =
        {
            ("なし", new ColorAdjust()),
            ("ふんわり", new ColorAdjust { Exposure = 0.25f, Contrast = -0.25f, Saturation = -0.1f, Highlights = 0.15f, Fade = 0.12f,
                SplitHighlight = new Color(1f, 0.85f, 0.9f, 0.18f) }),
            ("ビビッド", new ColorAdjust { Contrast = 0.22f, Saturation = 0.4f, Shadows = -0.1f, Vignette = 0.15f }),
            ("シネマ", new ColorAdjust { Contrast = 0.2f, Saturation = -0.15f, Temperature = -0.05f, Shadows = -0.15f, Fade = 0.06f, Vignette = 0.35f,
                SplitShadow = new Color(0.1f, 0.45f, 0.55f, 0.3f), SplitHighlight = new Color(1f, 0.7f, 0.45f, 0.22f) }),
            ("エモい", new ColorAdjust { Exposure = 0.1f, Contrast = -0.12f, Saturation = -0.2f, Temperature = -0.15f, Fade = 0.18f, Grain = 0.25f,
                SplitShadow = new Color(0.35f, 0.4f, 0.8f, 0.3f), SplitHighlight = new Color(1f, 0.8f, 0.85f, 0.2f) }),
            ("モノクロ", new ColorAdjust { Saturation = -1f, Contrast = 0.15f, Grain = 0.15f }),
            ("セピア", new ColorAdjust { Sepia = true, Contrast = 0.05f, Fade = 0.08f, Vignette = 0.3f, Grain = 0.2f }),
            ("夜景", new ColorAdjust { Exposure = -0.2f, Contrast = 0.15f, Saturation = 0.1f, Temperature = -0.35f, Tint = 0.05f, Highlights = 0.2f,
                SplitShadow = new Color(0.2f, 0.25f, 0.7f, 0.35f), Vignette = 0.3f }),
        };

        public static string[] Names
        {
            get
            {
                var n = new string[All.Length];
                for (int i = 0; i < n.Length; i++) n[i] = All[i].name;
                return n;
            }
        }
    }
}
