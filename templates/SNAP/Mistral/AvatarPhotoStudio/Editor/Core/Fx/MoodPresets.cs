using System;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>雰囲気スタジオのプリセット 1 つ。4 つの部分(ライト・影 / 効果 / 背景 / 演出)に分けて設定を書く</summary>
    public sealed class MoodPreset
    {
        public string Name;
        public string Description;
        public Action<StudioSettings> Light, Effects, Background, Fx;
    }

    /// <summary>
    /// 雰囲気スタジオ:ライト・影・効果・背景・演出を 1 クリックでまとめて切り替える。
    /// 押すと「変えるもの」でチェックした部分だけを、いったん既定に戻してからプリセットの値にする
    /// (揺れ・風、書き出しの大きさ、カメラ、ポーズ、床の高さは変えない)
    /// </summary>
    public static class MoodPresets
    {
        public static readonly MoodPreset[] All =
        {
            new MoodPreset
            {
                Name = "白スタジオ", Description = "BOOTH の商品写真に。明るいグレーの背景と、やわらかい光・影",
                Light = s => { Lights(s, 30f, 35f, 0.8f, Color.white, 0.45f, 0.45f, Color.white, G(0.42f, 0.42f, 0.45f)); FloorShadow(s, 1, 0.4f); s.AoStrength = 0.25f; },
                Effects = s => { s.Exposure = 0.1f; s.Contrast = 0.05f; Bloom(s, 0.15f, 0.85f); s.Vignette = 0.1f; },
                Background = s => Gradient(s, G(0.97f, 0.97f, 0.98f), G(0.8f, 0.81f, 0.84f), 0.4f, Color.white),
                Fx = s => { },
            },
            new MoodPreset
            {
                Name = "やわらか光", Description = "ふんわり明るく。光の粒と、暖かい光の漏れ",
                Light = s => { Lights(s, 20f, 25f, 0.65f, G(1f, 0.97f, 0.92f), 0.5f, 0.35f, G(1f, 0.92f, 0.8f), G(0.48f, 0.46f, 0.45f)); FloorShadow(s, 2, 0.3f); },
                Effects = s => { s.Exposure = 0.15f; s.Contrast = -0.12f; s.Saturation = -0.05f; s.Temperature = 0.15f; Bloom(s, 0.4f, 0.7f); s.Vignette = 0.1f; s.ToneShadows = 0.15f; },
                Background = s => Gradient(s, G(1f, 0.97f, 0.93f), G(0.93f, 0.86f, 0.8f), 0.5f, G(1f, 0.98f, 0.9f)),
                Fx = s => { Layer(s.Fx1, FxKinds.Glow, 0.35f, FxRegion.All, G(1f, 0.92f, 0.75f), 1.2f); Leak(s, 0.5f, G(1f, 0.75f, 0.5f), 2); },
            },
            new MoodPreset
            {
                Name = "夕焼け", Description = "エモい夕方。低い暖色の光、後ろからの光の筋とフレア",
                Light = s => { Lights(s, 70f, 10f, 0.95f, G(1f, 0.6f, 0.36f), 0.15f, 0.9f, G(1f, 0.65f, 0.35f), G(0.3f, 0.24f, 0.34f)); FloorShadow(s, 0, 0.5f); s.ShadowSoftness = 0.3f; },
                Effects = s => { s.Contrast = 0.1f; s.Saturation = 0.1f; s.Temperature = 0.3f; Bloom(s, 0.45f, 0.7f); s.Vignette = 0.3f; s.ToneShadows = -0.1f; },
                Background = s => Gradient(s, G(0.32f, 0.22f, 0.48f), G(1f, 0.58f, 0.35f), 0.55f, G(1f, 0.82f, 0.55f)),
                Fx = s =>
                {
                    LightAt(s, 0.82f, 0.74f);
                    s.RaysStrength = 0.9f; s.RaysColor = G(1f, 0.75f, 0.45f); s.RaysLength = 0.7f;
                    s.FlareStrength = 0.35f;
                    Leak(s, 0.5f, G(1f, 0.5f, 0.2f), 3);
                    Layer(s.Fx2, FxKinds.Glow, 0.25f, FxRegion.Back, G(1f, 0.75f, 0.45f), 1.2f);
                },
            },
            new MoodPreset
            {
                Name = "後光", Description = "強い逆光と、上から差し込む光の筋",
                Light = s => { Lights(s, 20f, 30f, 0.55f, Color.white, 0.3f, 1.1f, G(1f, 0.95f, 0.85f), G(0.32f, 0.32f, 0.35f)); FloorShadow(s, 1, 0.35f); },
                Effects = s => { s.Contrast = 0.12f; Bloom(s, 0.35f, 0.8f); s.Vignette = 0.3f; s.ToneShadows = -0.1f; },
                Background = s => Gradient(s, G(0.62f, 0.6f, 0.56f), G(0.3f, 0.3f, 0.33f), 0.6f, G(1f, 0.96f, 0.85f)),
                Fx = s =>
                {
                    LightAt(s, 0.5f, 1.02f);
                    s.RaysStrength = 1.2f; s.RaysColor = G(1f, 0.95f, 0.8f); s.RaysLength = 0.8f;
                    Layer(s.Fx2, FxKinds.Glow, 0.3f, FxRegion.Around, G(1f, 0.95f, 0.8f), 1f);
                },
            },
            new MoodPreset
            {
                Name = "夜のネオン", Description = "夜の街。マゼンタとシアンの光、ボケた光の粒",
                Light = s => { Lights(s, -50f, 20f, 0.55f, G(0.55f, 0.6f, 1f), 0.25f, 1.4f, G(1f, 0.35f, 0.85f), G(0.1f, 0.08f, 0.18f)); s.BodyShadowEdge = 0; s.ToonShadeDarken = 0.3f; FloorShadow(s, 1, 0.5f); },
                Effects = s => { s.Contrast = 0.2f; s.Saturation = 0.25f; s.Temperature = -0.25f; s.Tint = -0.1f; Bloom(s, 0.9f, 0.55f); s.Vignette = 0.4f; s.ToneShadows = -0.15f; s.DofOn = true; s.DofStrength = 0.6f; },
                Background = s => Gradient(s, G(0.04f, 0.03f, 0.12f), G(0.2f, 0.06f, 0.28f), 0.35f, G(0.9f, 0.3f, 0.9f)),
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Glow, 0.5f, FxRegion.Back, G(1f, 0.35f, 0.85f), 1.6f); s.Fx1.Variety = 1f;
                    Layer(s.Fx2, FxKinds.Sparkle, 0.2f, FxRegion.Around, G(0.6f, 0.9f, 1f), 1f);
                    Leak(s, 0.35f, G(0.3f, 0.5f, 1f), 4);
                },
            },
            new MoodPreset
            {
                Name = "星空", Description = "夜空。青い光と、星とキラキラ",
                Light = s => { Lights(s, 35f, 30f, 0.4f, G(0.6f, 0.72f, 1f), 0.1f, 0.8f, G(0.55f, 0.65f, 1f), G(0.07f, 0.08f, 0.16f)); FloorShadow(s, 1, 0.4f); },
                Effects = s => { s.Exposure = -0.1f; s.Contrast = 0.1f; s.Temperature = -0.3f; Bloom(s, 0.7f, 0.6f); s.Vignette = 0.45f; s.ToneShadows = -0.1f; },
                Background = s => Gradient(s, G(0.01f, 0.02f, 0.07f), G(0.08f, 0.1f, 0.25f), 0.3f, G(0.35f, 0.4f, 0.85f)),
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Star, 0.45f, FxRegion.Back, FxKinds.All[FxKinds.Star].Color, 0.9f);
                    Layer(s.Fx2, FxKinds.Sparkle, 0.35f, FxRegion.Around, G(0.85f, 0.9f, 1f), 1f);
                },
            },
            new MoodPreset
            {
                Name = "桜", Description = "春。桜色の背景と、手前・奥に舞う花びら",
                Light = s => { Lights(s, 25f, 30f, 0.75f, G(1f, 0.96f, 0.96f), 0.45f, 0.5f, G(1f, 0.85f, 0.9f), G(0.45f, 0.4f, 0.43f)); FloorShadow(s, 1, 0.35f); },
                Effects = s => { s.Exposure = 0.1f; s.Contrast = -0.05f; s.Saturation = 0.05f; s.Temperature = 0.05f; s.Tint = -0.08f; Bloom(s, 0.3f, 0.75f); s.Vignette = 0.15f; s.DofOn = true; s.DofStrength = 0.5f; },
                Background = s => Gradient(s, G(1f, 0.88f, 0.92f), G(0.96f, 0.72f, 0.82f), 0.45f, Color.white),
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Petal, 0.45f, FxRegion.All, FxKinds.All[FxKinds.Petal].Color, 1f);
                    Layer(s.Fx2, FxKinds.Glow, 0.25f, FxRegion.Around, G(1f, 0.9f, 0.95f), 1f);
                    Leak(s, 0.35f, G(1f, 0.6f, 0.75f), 0);
                },
            },
            new MoodPreset
            {
                Name = "雪の日", Description = "冬。青白い背景と冷たい光、降る雪",
                Light = s => { Lights(s, 30f, 35f, 0.7f, G(0.88f, 0.93f, 1f), 0.45f, 0.45f, G(0.85f, 0.92f, 1f), G(0.42f, 0.45f, 0.52f)); FloorShadow(s, 1, 0.3f); },
                Effects = s => { s.Exposure = 0.1f; s.Contrast = 0.05f; s.Saturation = -0.2f; s.Temperature = -0.25f; Bloom(s, 0.25f, 0.8f); s.Vignette = 0.15f; },
                Background = s => Gradient(s, G(0.78f, 0.85f, 0.95f), G(0.95f, 0.97f, 1f), 0.3f, Color.white),
                Fx = s => Layer(s.Fx1, FxKinds.Snow, 0.5f, FxRegion.All, Color.white, 1f),
            },
            new MoodPreset
            {
                Name = "ゆめかわ", Description = "パステル。ハートとキラキラ",
                Light = s => { Lights(s, 20f, 30f, 0.7f, G(1f, 0.95f, 1f), 0.5f, 0.7f, G(1f, 0.75f, 0.95f), G(0.5f, 0.45f, 0.55f)); FloorShadow(s, 2, 0.3f); },
                Effects = s => { s.Exposure = 0.15f; s.Contrast = -0.1f; s.Saturation = 0.1f; s.Tint = -0.1f; Bloom(s, 0.5f, 0.7f); s.ToneShadows = 0.15f; },
                Background = s => Gradient(s, G(0.98f, 0.82f, 0.95f), G(0.78f, 0.75f, 1f), 0.5f, G(1f, 0.95f, 1f)),
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Heart, 0.45f, FxRegion.Around, FxKinds.All[FxKinds.Heart].Color, 1f);
                    Layer(s.Fx2, FxKinds.Sparkle, 0.35f, FxRegion.Around, G(1f, 0.9f, 1f), 1f);
                },
            },
            new MoodPreset
            {
                Name = "水中", Description = "涼しげ。上から差し込む光の筋と泡",
                Light = s => { Lights(s, 0f, 60f, 0.7f, G(0.7f, 0.95f, 1f), 0.3f, 0.6f, G(0.5f, 0.9f, 1f), G(0.18f, 0.3f, 0.38f)); FloorShadow(s, 2, 0.3f); s.ShadowSoftness = 0.8f; },
                Effects = s => { s.Contrast = 0.05f; s.Saturation = 0.1f; s.Temperature = -0.35f; s.Tint = 0.05f; Bloom(s, 0.4f, 0.7f); s.Vignette = 0.35f; },
                Background = s => Gradient(s, G(0.12f, 0.5f, 0.62f), G(0.02f, 0.12f, 0.25f), 0.35f, G(0.5f, 0.9f, 1f)),
                Fx = s =>
                {
                    LightAt(s, 0.55f, 1.05f);
                    s.RaysStrength = 1f; s.RaysColor = G(0.7f, 0.95f, 1f); s.RaysLength = 0.9f;
                    Layer(s.Fx1, FxKinds.Bubble, 0.5f, FxRegion.All, FxKinds.All[FxKinds.Bubble].Color, 1f);
                    Layer(s.Fx2, FxKinds.Glow, 0.2f, FxRegion.Around, G(0.7f, 0.95f, 1f), 1f);
                },
            },
            new MoodPreset
            {
                Name = "お祝い", Description = "お披露目・告知に。紙吹雪とキラキラ",
                Light = s => { Lights(s, 30f, 35f, 0.85f, Color.white, 0.4f, 0.5f, Color.white, G(0.4f, 0.4f, 0.42f)); FloorShadow(s, 1, 0.45f); },
                Effects = s => { s.Exposure = 0.1f; s.Contrast = 0.1f; s.Saturation = 0.2f; Bloom(s, 0.3f, 0.8f); s.Vignette = 0.1f; },
                Background = s => Gradient(s, G(1f, 0.95f, 0.8f), G(0.98f, 0.82f, 0.7f), 0.5f, Color.white),
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Confetti, 0.5f, FxRegion.All, FxKinds.All[FxKinds.Confetti].Color, 1f);
                    Layer(s.Fx2, FxKinds.Sparkle, 0.3f, FxRegion.Around, FxKinds.All[FxKinds.Sparkle].Color, 1f);
                },
            },
            new MoodPreset
            {
                Name = "フィルム風", Description = "写真っぽく。くすんだ色、光の漏れ、粒子感",
                Light = s => { Lights(s, 45f, 30f, 0.85f, G(1f, 0.93f, 0.85f), 0.3f, 0.3f, Color.white, G(0.35f, 0.32f, 0.3f)); FloorShadow(s, 0, 0.5f); },
                Effects = s => { s.Contrast = -0.05f; s.Saturation = -0.25f; s.Temperature = 0.2f; s.Tint = 0.05f; Bloom(s, 0.2f, 0.8f); s.Vignette = 0.4f; s.ToneBlack = 0.04f; s.ToneShadows = 0.1f; s.ToneHighlights = -0.1f; },
                Background = s => Gradient(s, G(0.78f, 0.74f, 0.68f), G(0.55f, 0.5f, 0.46f), 0.3f, G(1f, 0.92f, 0.8f)),
                Fx = s => { Leak(s, 0.7f, G(1f, 0.45f, 0.2f), 0); s.Grain = 0.55f; },
            },
            new MoodPreset
            {
                Name = "深い影", Description = "陰影のあるクールな写真。一灯の光とくっきりした影",
                Light = s => KeepEffects(s, () => s.ApplyDeepShadowLook()),
                Effects = s => { s.Contrast = 0.12f; s.ToneShadows = -0.18f; s.ToneHighlights = 0.05f; s.ToneBlack = 0.015f; s.Vignette = 0.25f; },
                Background = s => Gradient(s, G(0.22f, 0.22f, 0.25f), G(0.10f, 0.10f, 0.12f), 0.22f, G(0.45f, 0.45f, 0.5f)),
                Fx = s => { },
            },
            new MoodPreset
            {
                Name = "透過ステッカー", Description = "白フチステッカー用。透過の背景・床の影なし・明るい光",
                Light = s => { Lights(s, 20f, 30f, 0.75f, Color.white, 0.55f, 0.4f, Color.white, G(0.5f, 0.5f, 0.52f)); s.FloorShadow = false; },
                Effects = s => { s.Exposure = 0.05f; s.Contrast = 0.05f; s.Saturation = 0.05f; },
                Background = s => s.Background = BackgroundMode.Transparent,
                Fx = s => { },
            },
            new MoodPreset
            {
                Name = "透過", Description = "背景なし(透明)・効果と演出なし。そのまま透過 PNG で書き出せます",
                Light = s => { s.LightingMode = 0; s.FloorShadow = false; },
                Effects = s => { },
                Background = s => s.Background = BackgroundMode.Transparent,
                Fx = s => { },
            },
            new MoodPreset
            {
                Name = "青空", Description = "晴天の爽やかな青空と、明るい太陽光・くっきりした影",
                Light = s => { Lights(s, 40f, 50f, 0.9f, G(1f, 0.99f, 0.96f), 0.45f, 0.45f, G(0.8f, 0.92f, 1f), G(0.42f, 0.48f, 0.58f)); FloorShadow(s, 0, 0.42f); s.ShadowSoftness = 0.25f; },
                Effects = s => { s.Exposure = 0.12f; s.Contrast = 0.08f; s.Saturation = 0.12f; s.Temperature = -0.08f; Bloom(s, 0.2f, 0.82f); },
                Background = s => Gradient(s, G(0.22f, 0.58f, 0.95f), G(0.76f, 0.91f, 1f), 0.45f, Color.white),
                Fx = s => { Layer(s.Fx1, FxKinds.Glow, 0.2f, FxRegion.Back, G(1f, 0.98f, 0.9f), 1.1f); },
            },
            new MoodPreset
            {
                Name = "朝の光", Description = "澄んだ朝。斜め上から差し込むやわらかい光の筋と透明感",
                Light = s => { Lights(s, -35f, 45f, 0.8f, G(1f, 0.98f, 0.92f), 0.5f, 0.6f, G(0.92f, 0.97f, 1f), G(0.46f, 0.49f, 0.54f)); FloorShadow(s, 1, 0.32f); },
                Effects = s => { s.Exposure = 0.15f; s.Contrast = -0.04f; s.Temperature = -0.05f; Bloom(s, 0.35f, 0.78f); s.ToneShadows = 0.1f; },
                Background = s => Gradient(s, G(0.75f, 0.88f, 0.98f), G(0.98f, 0.97f, 0.94f), 0.55f, Color.white),
                Fx = s =>
                {
                    LightAt(s, 0.2f, 0.96f);
                    s.RaysStrength = 0.75f; s.RaysColor = G(1f, 0.98f, 0.9f); s.RaysLength = 0.75f;
                    Layer(s.Fx1, FxKinds.Glow, 0.3f, FxRegion.Around, G(1f, 0.98f, 0.9f), 0.9f);
                },
            },
            new MoodPreset
            {
                Name = "紅葉", Description = "秋。茜色の背景に舞う落ち葉風の花びらと暖かい西日",
                Light = s => { Lights(s, 55f, 22f, 0.88f, G(1f, 0.82f, 0.62f), 0.3f, 0.7f, G(1f, 0.65f, 0.35f), G(0.36f, 0.28f, 0.24f)); FloorShadow(s, 1, 0.45f); },
                Effects = s => { s.Contrast = 0.08f; s.Saturation = 0.12f; s.Temperature = 0.25f; Bloom(s, 0.3f, 0.75f); s.Vignette = 0.22f; },
                Background = s => Gradient(s, G(0.62f, 0.24f, 0.18f), G(0.95f, 0.64f, 0.32f), 0.45f, G(1f, 0.86f, 0.58f)),
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Petal, 0.45f, FxRegion.All, G(0.95f, 0.32f, 0.18f), 1.15f); s.Fx1.Variety = 0.6f;
                    Leak(s, 0.45f, G(1f, 0.55f, 0.2f), 2);
                },
            },
            new MoodPreset
            {
                Name = "カフェ", Description = "落ち着いた暖色の室内。やさしい電球色の光と穏やかな影",
                Light = s => { Lights(s, 35f, 35f, 0.78f, G(1f, 0.9f, 0.78f), 0.42f, 0.35f, G(1f, 0.85f, 0.68f), G(0.38f, 0.33f, 0.29f)); FloorShadow(s, 2, 0.38f); s.AoStrength = 0.2f; },
                Effects = s => { s.Exposure = 0.05f; s.Contrast = 0.02f; s.Saturation = -0.08f; s.Temperature = 0.22f; Bloom(s, 0.25f, 0.78f); s.Vignette = 0.22f; s.ToneShadows = 0.05f; },
                Background = s => Gradient(s, G(0.86f, 0.78f, 0.68f), G(0.45f, 0.34f, 0.26f), 0.4f, G(1f, 0.92f, 0.8f)),
                Fx = s => { Layer(s.Fx1, FxKinds.Glow, 0.2f, FxRegion.Back, G(1f, 0.86f, 0.62f), 1.3f); Leak(s, 0.25f, G(1f, 0.78f, 0.5f), 0); },
            },
            new MoodPreset
            {
                Name = "ゴシック", Description = "漆黒と深紅。ドラマチックな赤い逆光と控えめなきらめき",
                Light = s => { Lights(s, -45f, 35f, 0.72f, G(0.95f, 0.92f, 0.96f), 0.16f, 1.15f, G(0.95f, 0.2f, 0.32f), G(0.14f, 0.1f, 0.14f)); s.ToonShadeDarken = 0.35f; s.AoStrength = 0.3f; FloorShadow(s, 0, 0.55f); },
                Effects = s => { s.Contrast = 0.16f; s.Saturation = 0.08f; s.Temperature = -0.08f; Bloom(s, 0.45f, 0.68f); s.Vignette = 0.42f; s.ToneShadows = -0.15f; },
                Background = s => Gradient(s, G(0.06f, 0.04f, 0.08f), G(0.32f, 0.05f, 0.10f), 0.3f, G(0.8f, 0.18f, 0.26f)),
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Sparkle, 0.25f, FxRegion.Around, G(1f, 0.75f, 0.82f), 0.9f);
                    Layer(s.Fx2, FxKinds.Petal, 0.22f, FxRegion.Back, G(0.75f, 0.12f, 0.2f), 1.05f);
                },
            },
            new MoodPreset
            {
                Name = "モノクロ", Description = "白黒ポートレート。陰影の映える一灯とフィルムの粒子感",
                Light = s => { Lights(s, 48f, 36f, 1.0f, Color.white, 0.22f, 0.55f, Color.white, G(0.24f, 0.24f, 0.25f)); s.ToonShadeDarken = 0.25f; s.AoStrength = 0.25f; FloorShadow(s, 0, 0.5f); },
                Effects = s => { s.Contrast = 0.18f; s.Saturation = -1f; s.Vignette = 0.32f; s.ToneShadows = -0.1f; s.ToneHighlights = 0.08f; },
                Background = s => Gradient(s, G(0.32f, 0.32f, 0.34f), G(0.12f, 0.12f, 0.13f), 0.35f, G(0.65f, 0.65f, 0.68f)),
                Fx = s => { s.Grain = 0.42f; },
            },
            new MoodPreset
            {
                Name = "朝の窓辺", Description = "漆喰の壁に落ちる窓枠の朝陽と、透けるレースの前景ボケ",
                Light = s =>
                {
                    Lights(s, -42f, 36f, 0.90f, G(1f, 0.96f, 0.88f), 0.40f, 0.48f, G(1f, 0.95f, 0.84f), G(0.42f, 0.40f, 0.38f));
                    FloorShadow(s, 1, 0.46f); s.AoStrength = 0.20f;
                    Gobo(s, GoboPatterns.Window, 0.72f, G(1f, 0.96f, 0.86f), 0.95f, 0.28f, -8f, 0);
                },
                Effects = s =>
                {
                    s.Exposure = 0.08f; s.Temperature = 0.12f; Bloom(s, 0.28f, 0.78f); s.BlackMist = 0.35f; s.Vignette = 0.14f;
                    Foreground(s, ForegroundFrames.LaceCurtain, 0.45f, 0.65f, G(1f, 0.98f, 0.94f), 1.0f);
                },
                Background = s => { s.ApplyStudioWallPreset(2); s.StudioWallDistance = 2.4f; },
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Glow, 0.22f, FxRegion.Around, G(1f, 0.95f, 0.82f), 0.9f);
                    Leak(s, 0.32f, G(1f, 0.86f, 0.65f), 0);
                },
            },
            new MoodPreset
            {
                Name = "ブラインド光", Description = "モルタル壁と頬を横切る斜めのブラインド光。映画的な陰影",
                Light = s =>
                {
                    Lights(s, 52f, 28f, 1.08f, G(1f, 0.92f, 0.80f), 0.18f, 0.45f, G(1f, 0.85f, 0.68f), G(0.22f, 0.22f, 0.25f));
                    s.BodyShadowStrength = 0.65f; s.BodyShadowEdge = 0; s.ToonShadeDarken = 0.28f; s.AoStrength = 0.30f;
                    FloorShadow(s, 0, 0.58f);
                    Gobo(s, GoboPatterns.Blinds, 0.85f, G(1f, 0.88f, 0.72f), 1.15f, 0.14f, -14f, 0);
                },
                Effects = s =>
                {
                    s.Contrast = 0.16f; s.Temperature = 0.08f; Bloom(s, 0.22f, 0.80f);
                    s.BlackMist = 0.30f; s.Vignette = 0.36f; s.ToneShadows = -0.14f; s.DofOn = true; s.DofStrength = 0.45f;
                },
                Background = s => { s.ApplyStudioWallPreset(1); s.StudioWallColor = G(0.36f, 0.37f, 0.40f); s.StudioWallDistance = 2.2f; },
                Fx = s => { s.Grain = 0.25f; Layer(s.Fx1, FxKinds.Glow, 0.15f, FxRegion.Around, G(1f, 0.90f, 0.75f), 0.8f); },
            },
            new MoodPreset
            {
                Name = "森の木漏れ日", Description = "葉の隙間から降る木漏れ日と、手前の草葉・足元ミスト",
                Light = s =>
                {
                    Lights(s, 36f, 46f, 0.92f, G(1f, 0.97f, 0.86f), 0.35f, 0.58f, G(0.92f, 1f, 0.78f), G(0.32f, 0.38f, 0.30f));
                    FloorShadow(s, 1, 0.44f); s.AoStrength = 0.20f;
                    Gobo(s, GoboPatterns.Komorebi, 0.80f, G(1f, 0.97f, 0.84f), 1.0f, 0.24f, 0f, 0);
                },
                Effects = s =>
                {
                    s.Exposure = 0.08f; s.Temperature = 0.12f; Bloom(s, 0.34f, 0.75f);
                    s.BlackMist = 0.28f; s.Vignette = 0.20f; s.DofOn = true; s.DofStrength = 0.48f;
                    Foreground(s, ForegroundFrames.Foliage, 0.65f, 0.55f, Color.white, 1.0f);
                },
                Background = s => Gradient(s, G(0.24f, 0.40f, 0.26f), G(0.13f, 0.22f, 0.14f), 0.45f, G(0.92f, 0.98f, 0.72f)),
                Fx = s =>
                {
                    LightAt(s, 0.78f, 0.96f);
                    s.RaysStrength = 0.65f; s.RaysColor = G(1f, 0.97f, 0.80f); s.RaysLength = 0.70f;
                    Layer(s.Fx1, FxKinds.Glow, 0.28f, FxRegion.Around, G(1f, 0.98f, 0.78f), 1.0f);
                    Mist(s, 0, 0.28f, G(0.92f, 0.96f, 0.86f), 0.55f, 2.5f, 6f);
                },
            },
            new MoodPreset
            {
                Name = "ステンドグラス", Description = "大聖堂の色ガラス光が全身と床に映える幻想スタジオ",
                Light = s =>
                {
                    Lights(s, 38f, 34f, 0.78f, G(0.94f, 0.94f, 1f), 0.18f, 0.62f, G(0.76f, 0.82f, 1f), G(0.16f, 0.16f, 0.22f));
                    s.ToonShadeDarken = 0.26f; s.AoStrength = 0.28f; FloorShadow(s, 0, 0.52f);
                    Gobo(s, GoboPatterns.StainedGlass, 0.88f, Color.white, 0.85f, 0.16f, 0f, 1);
                },
                Effects = s =>
                {
                    s.Contrast = 0.12f; s.Saturation = 0.14f; Bloom(s, 0.45f, 0.68f);
                    s.BlackMist = 0.42f; s.Vignette = 0.36f;
                },
                Background = s =>
                {
                    s.ApplyStudioWallPreset(1); s.StudioWallColor = G(0.18f, 0.18f, 0.23f); s.StudioWallDistance = 2.3f;
                    s.ApplyReflectionPreset(0); s.ReflectionStrength = 0.52f; s.ReflectionRoughness = 0.16f;
                },
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Glow, 0.22f, FxRegion.Around, G(0.95f, 0.86f, 1f), 0.95f);
                    Mist(s, 0, 0.24f, G(0.55f, 0.60f, 0.82f), 0.50f, 2.5f, 6f);
                },
            },
            new MoodPreset
            {
                Name = "雨上がりの鏡面", Description = "濡れた路面の映り込み、雨粒ガラス、青い足元ミスト",
                Light = s =>
                {
                    Lights(s, -44f, 26f, 0.65f, G(0.74f, 0.84f, 1f), 0.24f, 1.10f, G(0.92f, 0.45f, 0.95f), G(0.14f, 0.16f, 0.25f));
                    s.ToonShadeDarken = 0.24f; s.AoStrength = 0.28f; FloorShadow(s, 1, 0.42f);
                },
                Effects = s =>
                {
                    s.Contrast = 0.16f; s.Saturation = 0.15f; s.Temperature = -0.22f; Bloom(s, 0.65f, 0.62f);
                    s.BlackMist = 0.48f; s.Vignette = 0.35f; s.DofOn = true; s.DofStrength = 0.52f;
                    Foreground(s, ForegroundFrames.RainGlass, 0.55f, 0.35f, G(0.88f, 0.94f, 1f), 1.0f);
                },
                Background = s =>
                {
                    Gradient(s, G(0.05f, 0.09f, 0.20f), G(0.14f, 0.15f, 0.30f), 0.35f, G(0.55f, 0.48f, 0.92f));
                    s.ApplyReflectionPreset(1); s.ReflectionStrength = 0.72f; s.ReflectionRoughness = 0.18f;
                },
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Glow, 0.35f, FxRegion.Back, G(0.62f, 0.78f, 1f), 1.35f); s.Fx1.Variety = 0.8f;
                    Mist(s, 0, 0.34f, G(0.42f, 0.58f, 0.82f), 0.62f, 2.5f, 6f);
                },
            },
            new MoodPreset
            {
                Name = "水鏡の星空", Description = "さざ波揺れる水鏡に星空とシルエットが映り込む幻想の夜",
                Light = s =>
                {
                    Lights(s, 30f, 32f, 0.50f, G(0.70f, 0.82f, 1f), 0.18f, 0.88f, G(0.62f, 0.78f, 1f), G(0.10f, 0.12f, 0.22f));
                    FloorShadow(s, 1, 0.35f);
                },
                Effects = s =>
                {
                    s.Contrast = 0.10f; s.Temperature = -0.24f; Bloom(s, 0.65f, 0.62f);
                    s.BlackMist = 0.45f; s.Vignette = 0.36f;
                },
                Background = s =>
                {
                    Gradient(s, G(0.02f, 0.03f, 0.11f), G(0.10f, 0.16f, 0.34f), 0.38f, G(0.45f, 0.58f, 0.95f));
                    s.ApplyReflectionPreset(2); s.ReflectionStrength = 0.82f; s.ReflectionRoughness = 0.06f; s.ReflectionRipple = 0.32f; s.ReflectionFade = 6.0f;
                },
                Fx = s =>
                {
                    Layer(s.Fx1, FxKinds.Star, 0.42f, FxRegion.Back, FxKinds.All[FxKinds.Star].Color, 0.9f);
                    Layer(s.Fx2, FxKinds.Sparkle, 0.32f, FxRegion.Around, G(0.85f, 0.92f, 1f), 1.0f);
                    Mist(s, 0, 0.24f, G(0.32f, 0.48f, 0.84f), 0.48f, 2.5f, 6f);
                },
            },
        };

        public static readonly string[] Names = Array.ConvertAll(All, p => p.Name);

        /// <summary>index 番目のプリセットを、parts(MoodPart の組み合わせ)の部分だけ s に当てる</summary>
        public static void Apply(int index, StudioSettings s, int parts)
        {
            if (s == null || index < 0 || index >= All.Length) return;
            var p = All[index];
            if ((parts & MoodPart.Light) != 0) { ResetLight(s); p.Light?.Invoke(s); }
            if ((parts & MoodPart.Effects) != 0) { ResetEffects(s); p.Effects?.Invoke(s); }
            if ((parts & MoodPart.Background) != 0)
            {
                // ワールドを背景にしている間は、背景を変えない(光・効果・演出だけを当てる)。透過の雰囲気だけは切り替える
                bool keepWorld = s.Background == BackgroundMode.World;
                if (keepWorld && p.Background != null)
                {
                    var probe = new StudioSettings();
                    p.Background(probe);
                    keepWorld = probe.Background != BackgroundMode.Transparent;
                }
                if (!keepWorld) { ResetBackground(s); p.Background?.Invoke(s); }
            }
            if ((parts & MoodPart.Fx) != 0) { ResetFx(s); p.Fx?.Invoke(s); }
            s.MoodName = p.Name;
        }

        /// <summary>parts で選んだ部分をノーマル(既定値)に戻し、雰囲気の選択を外す</summary>
        public static void ResetToNormal(StudioSettings s, int parts)
        {
            if (s == null) return;
            if ((parts & MoodPart.Light) != 0)
            {
                ResetLight(s);
                s.FloorShadow = false;
            }
            if ((parts & MoodPart.Effects) != 0) ResetEffects(s);
            if ((parts & MoodPart.Background) != 0 && s.Background != BackgroundMode.World)
            {
                ResetBackground(s);
                var def = new StudioSettings();
                s.Background = def.Background;
                s.BackgroundColor = def.BackgroundColor;
                s.GradTop = def.GradTop;
                s.GradBottom = def.GradBottom;
                s.GradGlow = def.GradGlow;
                s.GradGlowColor = def.GradGlowColor;
            }
            if ((parts & MoodPart.Fx) != 0) ResetFx(s);
            s.MoodName = "";
        }

        /// <summary>プリセットの背景の上・下の色(サムネイルを描くまでの見本。透過なら null)</summary>
        public static (Color top, Color bottom)? Swatch(int index)
        {
            if (index < 0 || index >= All.Length) return null;
            if (_swatches == null)
            {
                _swatches = new (Color, Color)?[All.Length];
                for (int i = 0; i < All.Length; i++)
                {
                    var tmp = new StudioSettings();
                    All[i].Background?.Invoke(tmp);
                    if (tmp.Background == BackgroundMode.Transparent) _swatches[i] = null;
                    else if (tmp.Background == BackgroundMode.StudioWall)
                        _swatches[i] = (tmp.StudioWallColor, new Color(tmp.StudioWallColor.r * 0.72f, tmp.StudioWallColor.g * 0.72f, tmp.StudioWallColor.b * 0.72f, 1f));
                    else _swatches[i] = (tmp.GradTop, tmp.GradBottom);
                }
            }
            return _swatches[index];
        }

        static (Color top, Color bottom)?[] _swatches;

        // ---- 既定に戻す ----------------------------------------------------------

        static void ResetLight(StudioSettings s)
        {
            s.ApplyCleanDefaultLighting();
            s.ToonShadeDarken = 0f;
            s.ToonShadeSharp = 0f;
            s.AoStrength = 0f;
            s.AoRadius = 0.12f;
            s.ShadowColor = new Color(0.08f, 0.08f, 0.12f, 1f);
            s.ShadowDirMode = 0;
            s.ApplyShadowPreset(1);
            s.GoboKind = 0;
            s.GoboStrength = 0.75f;
            s.GoboColor = new Color(1f, 0.96f, 0.88f, 1f);
            s.GoboScale = 1.0f;
            s.GoboSoftness = 0.20f;
            s.GoboRotation = 0f;
            s.GoboOffset = Vector2.zero;
            s.GoboDirMode = 0;
        }

        static void ResetEffects(StudioSettings s)
        {
            s.ApplyEffectPreset(0);
            s.BlackMist = 0f;
            s.ForegroundKind = 0;
            s.ForegroundStrength = 0.70f;
            s.ForegroundBlur = 0.50f;
            s.ForegroundColor = Color.white;
            s.ForegroundScale = 1.0f;
            s.ForegroundOffset = Vector2.zero;
        }

        static void ResetBackground(StudioSettings s)
        {
            s.ReflectionOn = false;
            s.ReflectionStyle = 0;
            s.ReflectionStrength = 0.65f;
            s.ReflectionRoughness = 0.12f;
            s.ReflectionColor = new Color(0.08f, 0.10f, 0.14f, 1f);
            s.ReflectionRipple = 0f;
            s.ReflectionRippleScale = 1.5f;
            s.ReflectionFade = 4.5f;
            s.ReflectionBounce = true;
            s.StudioWallStyle = 0;
            s.StudioWallColor = new Color(0.95f, 0.95f, 0.96f, 1f);
            s.StudioWallDistance = 2.6f;
            s.StudioWallTexStrength = 0.5f;
            s.StudioWallFollowCamera = true;
        }

        static void ResetFx(StudioSettings s)
        {
            s.Fx1.On = false;
            s.Fx2.On = false;
            s.LightPosMode = 0;
            s.RaysStrength = 0f; s.RaysLength = 0.6f; s.RaysColor = new Color(1f, 0.93f, 0.8f, 1f);
            s.FlareStrength = 0f;
            s.LeakStrength = 0f;
            s.Grain = 0f;
            s.FogMode = 0;
            s.FogStrength = 0f;
            s.FogColor = new Color(0.86f, 0.91f, 0.98f, 1f);
            s.FogHeight = 0.55f;
            s.FogOffsetY = 0f;
            s.FogStart = 2.5f;
            s.FogRange = 6.0f;
        }

        // ---- 書き方の部品 --------------------------------------------------------

        static Color G(float r, float g, float b) => new Color(r, g, b, 1f);

        static void Lights(StudioSettings s, float side, float height, float key, Color keyColor, float fill, float rim, Color rimColor, Color ambient)
        {
            s.LightingMode = 1;
            s.KeySide = side; s.KeyHeight = height; s.KeyIntensity = key; s.KeyColor = keyColor;
            s.FillIntensity = fill; s.RimIntensity = rim; s.RimColor = rimColor; s.AmbientColor = ambient;
        }

        /// <summary>床の影を影のプリセット(0 くっきり・1 やわらか・2 ふんわり)にして、濃さを strength に</summary>
        static void FloorShadow(StudioSettings s, int preset, float strength)
        {
            s.ApplyShadowPreset(preset);
            s.ShadowStrength = strength;
        }

        static void Bloom(StudioSettings s, float intensity, float threshold) { s.BloomIntensity = intensity; s.BloomThreshold = threshold; }

        static void Gradient(StudioSettings s, Color top, Color bottom, float glow, Color glowColor)
        {
            s.Background = BackgroundMode.Gradient;
            s.GradTop = top; s.GradBottom = bottom; s.GradGlow = glow; s.GradGlowColor = glowColor;
        }

        /// <summary>粒の層を種類の既定にしてから、量・範囲・色・大きさを決める(配置の種はそのまま)</summary>
        static void Layer(FxLayer l, int kind, float amount, int region, Color color, float size)
        {
            l.SetKind(kind);
            l.On = true;
            l.Amount = amount;
            l.Region = region;
            l.Color = color;
            l.Size = size;
            l.Opacity = 1f;
            l.Spread = 1f;
            l.Offset = Vector3.zero;
        }

        static void Leak(StudioSettings s, float strength, Color color, int side)
        {
            s.LeakStrength = strength; s.LeakColor = color; s.LeakSide = side;
        }

        static void LightAt(StudioSettings s, float x, float y)
        {
            s.LightPosMode = 1;
            s.LightPos = new Vector2(x, y);
        }

        static void Gobo(StudioSettings s, int kind, float strength, Color color, float scale, float soft, float rot, int dirMode)
        {
            s.GoboKind = kind; s.GoboStrength = strength; s.GoboColor = color;
            s.GoboScale = scale; s.GoboSoftness = soft; s.GoboRotation = rot; s.GoboDirMode = dirMode;
            s.GoboOffset = Vector2.zero;
        }

        static void Foreground(StudioSettings s, int kind, float strength, float blur, Color color, float scale)
        {
            s.ForegroundKind = kind; s.ForegroundStrength = strength; s.ForegroundBlur = blur;
            s.ForegroundColor = color; s.ForegroundScale = scale; s.ForegroundOffset = Vector2.zero;
        }

        static void Mist(StudioSettings s, int mode, float strength, Color color, float height, float start, float range)
        {
            s.FogMode = mode; s.FogStrength = strength; s.FogColor = color;
            s.FogHeight = height; s.FogOffsetY = 0f; s.FogStart = start; s.FogRange = range;
        }

        /// <summary>action が効果の値(トーン・コントラスト・周辺減光)を変えても、元に戻す(ライト・影の部分だけ当てるため)</summary>
        static void KeepEffects(StudioSettings s, Action action)
        {
            float contrast = s.Contrast, sh = s.ToneShadows, hi = s.ToneHighlights, black = s.ToneBlack, vig = s.Vignette;
            action();
            s.Contrast = contrast; s.ToneShadows = sh; s.ToneHighlights = hi; s.ToneBlack = black; s.Vignette = vig;
        }
    }
}
