using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>StudioWall は UI では「単色」+「壁と床を出す」。World はワールド用のシーンを背景にする(→ WorldBackdrop)</summary>
    public enum BackgroundMode { SolidColor, Image, Skybox, Transparent, Gradient, StudioWall, World }

    /// <summary>
    /// ツールの設定。EditorPrefs に「プロジェクトごと」に保存する(シーンやアセットには書かない)。
    /// </summary>
    [Serializable]
    public sealed class StudioSettings
    {
        // ---- ポーズ ----
        public string PoseFolder = "";
        public string[] ExtraPoseGuids = Array.Empty<string>();
        public float ThumbnailSize = 96f;

        // ---- 書き出し ----
        public string OutputFolder = "";
        public int Width = 1920;
        public int Height = 1080;
        public int SuperSampling = 1;

        // ---- 背景 ----
        public BackgroundMode Background = BackgroundMode.SolidColor;
        public Color BackgroundColor = new Color(0.82f, 0.84f, 0.88f, 1f);
        public string BackgroundTextureGuid = "";
        public float ImageDistance = 1.5f;
        public float ImageSize = 1f;
        public float ImageOffsetY = 0f;
        public float ImageOffsetX = 0f;      // 画面に合わせる:左右にずらす量(m)
        public float ImageRoll = 0f;         // 画面に合わせる:画像の回転(度)。地平線の傾きを合わせる用
        /// <summary>0 = 画面に合わせる(カメラについてくる), 1 = 空間に置く(1 枚の板をその場に固定し、位置・向きを自分で合わせる)</summary>
        public int ImagePlacement;
        public static readonly string[] ImagePlacementLabels = { "画面に合わせる", "空間に置く" };
        // 空間に置く:アバターの足元から見た位置(右・上・前。m)と向き(度)・高さ(m)。既定はアバターの 2 m 後ろ
        public Vector3 ImageWorldOffset = new Vector3(0f, 1.2f, -2f);
        public float ImageWorldYaw = 0f;
        public float ImageWorldPitch = 0f;
        public float ImageWorldRoll = 0f;
        public float ImageWorldHeight = 3f;
        public string SkyboxGuid = "";
        // グラデーション(→ FxTextures.Gradient。画面を覆う板を被写体の奥に置く)
        public Color GradTop = new Color(0.93f, 0.94f, 0.96f, 1f);
        public Color GradBottom = new Color(0.72f, 0.74f, 0.79f, 1f);
        public float GradGlow = 0.35f;          // 光だまり(画面の中央やや上の明るい円)の強さ(0〜1)
        public Color GradGlowColor = Color.white;

        /// <summary>グラデーションの色の組み合わせ(名前・上・下・光だまりの強さ・色)</summary>
        public static readonly (string name, Color top, Color bottom, float glow, Color glowColor)[] GradientPresets =
        {
            ("白", new Color(0.95f, 0.95f, 0.96f), new Color(0.76f, 0.77f, 0.8f), 0.35f, Color.white),
            ("空", new Color(0.5f, 0.72f, 0.95f), new Color(0.88f, 0.93f, 0.98f), 0.25f, Color.white),
            ("夕焼け", new Color(0.36f, 0.25f, 0.5f), new Color(1f, 0.6f, 0.36f), 0.5f, new Color(1f, 0.85f, 0.6f)),
            ("夜", new Color(0.03f, 0.04f, 0.1f), new Color(0.12f, 0.1f, 0.25f), 0.25f, new Color(0.4f, 0.45f, 0.9f)),
            ("桜", new Color(1f, 0.86f, 0.9f), new Color(0.97f, 0.7f, 0.8f), 0.45f, Color.white),
            ("ミント", new Color(0.8f, 0.96f, 0.92f), new Color(0.55f, 0.82f, 0.8f), 0.35f, Color.white),
        };

        public void ApplyGradientPreset(int index)
        {
            var p = GradientPresets[index];
            Background = BackgroundMode.Gradient;
            GradTop = p.top; GradBottom = p.bottom; GradGlow = p.glow; GradGlowColor = p.glowColor;
        }

        // ---- スタジオ壁(光と影を受ける R 付きホリゾント → StudioCyclorama) ----
        /// <summary>0 = 白ホリ, 1 = モルタル, 2 = 漆喰, 3 = 暗幕</summary>
        // ---- ワールド(ワールド用のシーンを背景にする → WorldBackdrop) ----
        public string WorldSceneGuid = "";
        /// <summary>アバターが立つ、ワールドの中の点(ワールドの座標。m)</summary>
        public Vector3 WorldStand = Vector3.zero;
        /// <summary>ワールドの中でアバターが向く向き(度)</summary>
        public float WorldYaw;
        /// <summary>操作パネルや表示できない物を隠す</summary>
        public bool WorldHideExtras = true;
        /// <summary>ワールドの光(まわりの色)をアバターに当てる強さ。0 = 当てない</summary>
        public float WorldAmbient = 1f;

        public int StudioWallStyle;
        public Color StudioWallColor = new Color(0.95f, 0.95f, 0.96f, 1f);
        public float StudioWallDistance = 2.6f;     // アバター中心から後ろ壁までの距離(m)
        public float StudioWallTexStrength = 0.5f;  // 質感の強さ(0〜1)
        public bool StudioWallFollowCamera = true;  // true = カメラに追従, false = ステージに固定
        public static readonly string[] StudioWallFollowLabels = { "カメラに追従", "ステージに固定" };

        public static readonly (string name, int style, Color color, float tex)[] StudioWallPresets =
        {
            ("白ホリ", 0, new Color(0.95f, 0.95f, 0.96f, 1f), 0.35f),
            ("モルタル", 1, new Color(0.60f, 0.61f, 0.63f, 1f), 0.72f),
            ("漆喰", 2, new Color(0.90f, 0.87f, 0.82f, 1f), 0.65f),
            ("暗幕", 3, new Color(0.12f, 0.12f, 0.15f, 1f), 0.75f),
        };

        public static readonly string[] StudioWallPresetTips =
        {
            "白ホリ: 床から後ろ壁まで継ぎ目のない定番の白い曲面ホリゾント",
            "モルタル: コンクリート打ちっぱなし風のグレー質感",
            "漆喰: 温かみのある塗り壁風のマット質感",
            "暗幕: 光を吸収する暗いスタジオ幕",
        };

        public void ApplyStudioWallPreset(int index)
        {
            var p = StudioWallPresets[index];
            Background = BackgroundMode.StudioWall;
            StudioWallStyle = p.style;
            StudioWallColor = p.color;
            StudioWallTexStrength = p.tex;
        }

        // ---- 鏡面・水面リフレクション床(全背景と組み合わせ可 → ReflectionFloor) ----
        public bool ReflectionOn;
        /// <summary>0 = 鏡面, 1 = 濡れた路面, 2 = 水鏡, 3 = 大理石</summary>
        public int ReflectionStyle;
        public float ReflectionStrength = 0.65f;
        public float ReflectionRoughness = 0.12f;
        public Color ReflectionColor = new Color(0.08f, 0.10f, 0.14f, 1f);
        public float ReflectionRipple;
        public float ReflectionRippleScale = 1.5f;
        public float ReflectionFade = 4.5f;
        /// <summary>透過背景のとき:0 = 鏡像を半透明で残す, 1 = 残さない</summary>
        public int ReflectionTransparent;
        public static readonly string[] ReflectionTransparentLabels = { "残す", "残さない" };
        public bool ReflectionBounce = true; // 床からの照り返し(SH 下半球へ床色をうっすら加算)

        public static readonly (string name, int style, float strength, float roughness, Color color, float ripple, float rippleScale, float fade)[] ReflectionPresets =
        {
            ("鏡面", 0, 0.72f, 0.04f, new Color(0.07f, 0.08f, 0.11f, 1f), 0f, 1.5f, 4.5f),
            ("濡れた路面", 1, 0.68f, 0.22f, new Color(0.06f, 0.07f, 0.09f, 1f), 0.08f, 2.2f, 5.0f),
            ("水鏡", 2, 0.78f, 0.08f, new Color(0.04f, 0.08f, 0.16f, 1f), 0.35f, 1.6f, 5.5f),
            ("大理石", 3, 0.56f, 0.16f, new Color(0.84f, 0.85f, 0.88f, 1f), 0f, 1.5f, 4.5f),
        };

        public void ApplyReflectionPreset(int index)
        {
            var p = ReflectionPresets[index];
            ReflectionOn = true;
            ReflectionStyle = p.style;
            ReflectionStrength = p.strength;
            ReflectionRoughness = p.roughness;
            ReflectionColor = p.color;
            ReflectionRipple = p.ripple;
            ReflectionRippleScale = p.rippleScale;
            ReflectionFade = p.fade;
        }

        // ---- プレビューのガイド ----
        public bool GuideThirds = true;
        public bool GuideCenter;
        public bool GuideCrop;
        public int CropAspectIndex;

        // ---- プレビュー ----
        /// <summary>0 = 軽量, 1 = 標準, 2 = 高画質(書き出す PNG の画質には影響しない)</summary>
        public int PreviewQuality = 1;

        // ---- 表情・目線 ----
        public string ExpressionFolder = "";
        public string[] ExtraExpressionGuids = Array.Empty<string>();
        public float ExpressionStrength = 1f;
        public bool GazeOn;
        public float GazeHead = 0.5f;
        public float GazeEyes = 1f;

        // ---- ライト ----
        /// <summary>0 = 元のシーンのライトをまねる, 1 = このツールのライト(下の値)。既定はスッキリしたスタジオ補正</summary>
        public int LightingMode = 1;
        public static readonly string[] LightingModeLabels = { "シーンのライト", "このツールのライト" };
        public float KeySide = 25f;        // キーライトの左右(カメラから見た角度。+ で右から)
        public float KeyHeight = 30f;      // キーライトの高さ(度)
        public float KeyIntensity = 0.78f;
        public Color KeyColor = Color.white;
        public float FillIntensity = 0.48f; // 反対側からの光(影をスッキリ起こす)
        public float RimIntensity = 0.35f;  // 後ろからの光(輪郭を光らせる)
        public Color RimColor = Color.white;
        public Color AmbientColor = new Color(0.45f, 0.45f, 0.48f, 1f);
        public bool Shadows = true;
        public float BodyShadowStrength = 0.35f; // 体に落ちる影の濃さ(メインの光の影の濃さ。0〜1)
        /// <summary>体に落ちる影の輪郭:0 = くっきり, 1 = ふつう, 2 = やわらか(影の地図の細かさで決める)</summary>
        public int BodyShadowEdge = 2;
        public static readonly string[] BodyShadowEdgeLabels = { "くっきり", "ふつう", "やわらか" };

        // ---- 光の模様(3D 空間ゴボ投影 → GoboPatterns / PostEffects) ----
        public int GoboKind;                                        // 0 = なし
        public float GoboStrength = 0.75f;                          // 0〜1
        public Color GoboColor = new Color(1f, 0.96f, 0.88f, 1f);
        public float GoboScale = 1.0f;                              // 0.3〜3.0
        public float GoboSoftness = 0.20f;                          // 0〜1
        public float GoboRotation;                                  // -180〜180(度)
        public Vector2 GoboOffset = Vector2.zero;                   // -1〜1
        /// <summary>0 = ライトに合わせる, 1 = カメラ正面から</summary>
        public int GoboDirMode;
        public static readonly string[] GoboDirModeLabels = { "ライトに合わせる", "カメラ正面から" };

        public bool HasGobo => GoboKind > GoboPatterns.None && GoboKind < GoboPatterns.Count && GoboStrength > 1e-3f;

        // ---- 体の陰(撮影用の複製のマテリアルだけに当てる → ToonShadeOverride) ----
        public float ToonShadeDarken;          // 陰の色を濃くする量(0 = マテリアルのまま 〜 1 = いちばん濃く)
        public float ToonShadeSharp;           // 陰の境目をくっきりさせる量(0 = マテリアルのまま 〜 1 = いちばんくっきり)

        // ---- 環境遮蔽(AO。物が重なる所・くぼみを暗くする → PostEffects) ----
        public float AoStrength;               // 0 でなし
        public float AoRadius = 0.12f;         // 暗くなる範囲(m)

        // ---- 影(影だけを受ける床 → ShadowFloor) ----
        public bool FloorShadow;
        public float ShadowStrength = 0.55f;   // 影の濃さ(0〜1)
        public Color ShadowColor = new Color(0.08f, 0.08f, 0.12f, 1f);
        public float ShadowSoftness = 0.4f;    // ぼけ(0 = くっきり 〜 1 = ふんわり)
        /// <summary>0 = ライトに合わせる, 1 = 自分で決める(下の角度)</summary>
        public int ShadowDirMode;
        public static readonly string[] ShadowDirModeLabels = { "ライトに合わせる", "自分で決める" };
        public float ShadowSide = 40f;         // 影を作る光の左右(カメラから見た角度。+ で右から = 影は左へ)
        public float ShadowHeight = 55f;       // 影を作る光の高さ(度)。低いほど影が長い
        public float ContactStrength = 0.6f;   // 接地影の濃さ(0 でなし)
        public float ContactHeight = 0.08f;    // 接地影が出る、床からの高さ(m)
        public float ContactSpread = 0.06f;    // 接地影の広がり(m)
        /// <summary>0 = 自動(足元と体のいちばん低い所の低いほう), 1 = 手動(足元からの高さ)</summary>
        public int FloorHeightMode;
        public static readonly string[] FloorHeightModeLabels = { "自動", "手動" };
        public float FloorHeight;              // 手動:アバターの足元からの高さ(m)

        /// <summary>影のプリセット(名前と、設定する値)</summary>
        public static readonly (string name, float strength, float softness, float contact, float contactHeight, float contactSpread)[] ShadowPresets =
        {
            ("くっきり", 0.7f, 0.08f, 0.5f, 0.05f, 0.03f),
            ("やわらか", 0.55f, 0.4f, 0.6f, 0.08f, 0.06f),
            ("ふんわり", 0.4f, 0.85f, 0.65f, 0.12f, 0.1f),
            ("接地影だけ", 0f, 0.4f, 0.8f, 0.1f, 0.08f),
        };

        public void ApplyShadowPreset(int index)
        {
            var p = ShadowPresets[index];
            FloorShadow = true;
            ShadowStrength = p.strength; ShadowSoftness = p.softness;
            ContactStrength = p.contact; ContactHeight = p.contactHeight; ContactSpread = p.contactSpread;
        }

        /// <summary>ライトのプリセット(名前と、設定する値)</summary>
        public static readonly (string name, float side, float height, float key, Color keyColor, float fill, float rim, Color rimColor, Color ambient)[] LightingPresets =
        {
            ("スタジオ", 25f, 30f, 0.78f, Color.white, 0.48f, 0.35f, Color.white, new Color(0.45f, 0.45f, 0.48f)),
            ("やわらか", 20f, 25f, 0.6f, new Color(1f, 0.98f, 0.95f), 0.45f, 0.2f, Color.white, new Color(0.45f, 0.45f, 0.48f)),
            ("逆光", 30f, 20f, 0.3f, Color.white, 0.2f, 1.3f, new Color(1f, 0.9f, 0.75f), new Color(0.28f, 0.28f, 0.32f)),
            ("夕方", 70f, 10f, 0.95f, new Color(1f, 0.6f, 0.36f), 0.18f, 0.55f, new Color(1f, 0.7f, 0.45f), new Color(0.3f, 0.24f, 0.34f)),
            ("夜", 35f, 30f, 0.35f, new Color(0.6f, 0.72f, 1f), 0.1f, 0.6f, new Color(0.55f, 0.65f, 1f), new Color(0.07f, 0.08f, 0.14f)),
            // 強い光 1 つだけ。影側の光と環境光をほぼ消して、影を深く落とす
            ("一灯", 55f, 40f, 1.35f, new Color(1f, 0.98f, 0.95f), 0.03f, 0.3f, Color.white, new Color(0.07f, 0.07f, 0.08f)),
        };

        /// <summary>初期状態の「スッキリした明るいスタジオ補正」にする(影は薄くやわらかく)</summary>
        public void ApplyCleanDefaultLighting()
        {
            ApplyLightingPreset(0);
            Shadows = true;
            BodyShadowStrength = 0.35f;
            BodyShadowEdge = 2;
        }

        /// <summary>
        /// 設定資料(三面図)向けの無影フラット照明にする:絵師がスポイトしても色がズレないよう、
        /// 均等な白色光＋中立環境光にし、影・陰の上書き・AO・色調補正・演出をすべて外す
        /// </summary>
        public void ApplyFlatReferenceLighting()
        {
            LightingMode = 1;
            KeySide = 10f;
            KeyHeight = 15f;
            KeyIntensity = 0.60f;
            KeyColor = Color.white;
            FillIntensity = 0.45f;
            RimIntensity = 0f;
            RimColor = Color.white;
            AmbientColor = new Color(0.58f, 0.58f, 0.58f, 1f);
            Shadows = false;
            FloorShadow = false;
            ToonShadeDarken = 0f;
            ToonShadeSharp = 0f;
            AoStrength = 0f;
            ApplyEffectPreset(0);
            RaysStrength = 0f;
            FlareStrength = 0f;
            LeakStrength = 0f;
            Grain = 0f;
            GoboKind = 0;
            ReflectionOn = false;
            FogStrength = 0f;
            BlackMist = 0f;
            ForegroundKind = 0;
            if (Fx1 != null) Fx1.On = false;
            if (Fx2 != null) Fx2.On = false;
        }

        /// <summary>
        /// SNS でよく見る「深い影」の写真にまとめて設定する:一灯のライト、くっきりした体の影、
        /// 陰の色をほどよく濃く(撮影用の複製のマテリアルだけ)、環境遮蔽、締まったトーン、周辺減光、床の影
        /// </summary>
        public void ApplyDeepShadowLook()
        {
            ApplyLightingPreset(Array.FindIndex(LightingPresets, p => p.name == "一灯"));
            KeyIntensity = 1.12f;
            FillIntensity = 0.14f;
            AmbientColor = new Color(0.18f, 0.18f, 0.21f);
            Shadows = true;
            BodyShadowStrength = 0.72f;
            BodyShadowEdge = 0;
            ToonShadeDarken = 0.40f;
            ToonShadeSharp = 0.35f;
            AoStrength = 0.38f;
            AoRadius = 0.12f;
            Contrast = 0.12f;
            ToneShadows = -0.18f;
            ToneHighlights = 0.05f;
            ToneBlack = 0.015f;
            Vignette = Mathf.Max(Vignette, 0.25f);
            ApplyShadowPreset(Array.FindIndex(ShadowPresets, p => p.name == "くっきり"));
            ShadowStrength = 0.55f;
            ShadowDirMode = 0;
        }

        /// <summary>ライト・影・効果・演出をノーマル状態(既定値)に戻す</summary>
        public void ResetLookToNormal()
        {
            CopyLookFrom(new StudioSettings());
        }

        public void ApplyLightingPreset(int index)
        {
            var p = LightingPresets[index];
            LightingMode = 1;
            KeySide = p.side; KeyHeight = p.height; KeyIntensity = p.key; KeyColor = p.keyColor;
            FillIntensity = p.fill; RimIntensity = p.rim; RimColor = p.rimColor; AmbientColor = p.ambient;
        }

        // ---- 揺れ(髪・スカートなどの PhysBone を重力・風でなじませる → SwayRig) ----
        public bool SwayOn;
        public float SwayAmount = 1f;          // なじませる強さ(0 = ポーズのまま 〜 1 = 計算どおり)
        public float SwayGravity = 1f;         // 重力の倍率(アバターの Gravity に掛ける。0〜3)
        public bool SwayFloor = true;          // 床にめり込ませない
        public bool SwayBody = true;           // 体(胴・脚・腕)へのめり込みを防ぐ(自動のコライダー)
        public float WindStrength;             // 風の強さ(0 でなし。重力 1 と同じ単位。0〜1.5)
        public float WindAzimuth;              // 風上の向き(度。① の正面から見て、0 = 前から・90 = 右から・180 = 後ろから)
        public float WindElevation;            // 風上の高さ(度。+ で下から吹き上げる。-60〜80)
        public float WindTurbulence = 0.3f;    // なびき(毛束ごとのばらつきと波打ち。0〜1)
        public int WindSeed = 1;               // ばらつきの種

        /// <summary>
        /// 風のプリセットを当てる。向きはカメラから見た角度なので、今のカメラとステージ(① の正面)の向きから、ステージから見た向きに直す
        /// </summary>
        public void ApplyWindPreset(int index, Quaternion stage, Vector3 cameraForward)
        {
            var p = WindPresets.All[index];
            WindStrength = p.strength;
            WindElevation = p.elevation;
            WindTurbulence = p.turbulence;
            if (p.strength <= 0f) return;
            // カメラの方向から吹く向き(fromAngle 0)を、ステージの正面から見た角度にする
            var toCamera = Vector3.ProjectOnPlane(-cameraForward, Vector3.up);
            if (toCamera.sqrMagnitude < 1e-6f) toCamera = stage * Vector3.forward;
            var from = Quaternion.AngleAxis(-p.fromAngle, Vector3.up) * toCamera.normalized; // + で画面の右へ回す
            var local = Quaternion.Inverse(stage) * from;
            WindAzimuth = Mathf.Repeat(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg + 180f, 360f) - 180f;
        }

        /// <summary>風(ワールドの向き × 強さ)。stage はステージ(① の足元)の向き</summary>
        public Vector3 WindVector(Quaternion stage)
        {
            if (WindStrength <= 1e-4f) return Vector3.zero;
            // 風上の向き:ステージの正面から WindAzimuth 回し、WindElevation だけ下へ傾ける(下から吹く)。風はその逆へ吹く
            var from = stage * Quaternion.Euler(WindElevation, WindAzimuth, 0f) * Vector3.forward;
            return -from * WindStrength;
        }

        // ---- 効果(被写界深度・色の調整など。プレビューと撮影の両方にかかる) ----
        public bool DofOn;
        /// <summary>0 = 顔に合わせる, 1 = 距離で決める</summary>
        public int DofFocus;
        public static readonly string[] DofFocusLabels = { "顔に合わせる", "距離で決める" };
        public float DofDistance = 2f;     // ピントの距離(m)
        public float DofRange = 0.25f;     // ピントの合う幅(前後それぞれ。m)
        public float DofStrength = 0.5f;   // ぼかしの強さ(1 で画像の高さの 3% の半径)
        public float Exposure;             // 明るさ(EV。-2〜2)
        public float Contrast;             // -1〜1
        public float Saturation;           // -1〜1
        public float Temperature;          // 色温度(- で青く、+ で黄色く)
        public float Tint;                 // 色かぶり(- でマゼンタ、+ で緑)
        public float BloomIntensity;       // 明るい所のにじみ(0〜2)
        public float BloomThreshold = 0.8f;
        public float Vignette;             // 周辺減光(0〜1)
        // トーンカーブ
        public float ToneShadows;          // 暗部(- で沈める、+ で持ち上げる。-1〜1)
        public float ToneHighlights;       // 明部(+ で明るく、- で抑える。-1〜1)
        public float ToneBlack;            // 黒の締まり(この明るさ以下を黒にする。0〜0.3)
        // ブラックミスト & 前景ボケフレーム(→ PostEffects / ForegroundFrames)
        public float BlackMist;            // 映画的ハイライトにじみ(0 = なし 〜 1)
        public int ForegroundKind;         // 0 = なし
        public float ForegroundStrength = 0.70f;
        public float ForegroundBlur = 0.50f;
        public Color ForegroundColor = Color.white;
        public float ForegroundScale = 1.0f;
        public Vector2 ForegroundOffset = Vector2.zero;

        public bool HasForeground => ForegroundKind > ForegroundFrames.None && ForegroundKind < ForegroundFrames.Count && ForegroundStrength > 1e-3f;

        /// <summary>色の調整・トーンカーブ・ブルーム・周辺減光のどれかがかかっているか</summary>
        public bool HasColorEffects =>
            Mathf.Abs(Exposure) > 1e-3f || Mathf.Abs(Contrast) > 1e-3f || Mathf.Abs(Saturation) > 1e-3f || Mathf.Abs(Temperature) > 1e-3f
            || Mathf.Abs(Tint) > 1e-3f || BloomIntensity > 1e-3f || Vignette > 1e-3f
            || Mathf.Abs(ToneShadows) > 1e-3f || Mathf.Abs(ToneHighlights) > 1e-3f || ToneBlack > 1e-4f;

        /// <summary>効果のプリセット(名前と値)。「なし」で全部外す</summary>
        public static readonly (string name, float exposure, float contrast, float saturation, float temperature, float tint, float bloom, float threshold, float vignette, bool dof, float dofStrength, float toneShadows, float toneHighlights, float toneBlack)[] EffectPresets =
        {
            ("なし", 0f, 0f, 0f, 0f, 0f, 0f, 0.8f, 0f, false, 0.5f, 0f, 0f, 0f),
            ("ポートレート", 0.1f, 0.05f, 0.05f, 0.1f, 0f, 0.15f, 0.85f, 0.25f, true, 0.6f, 0f, 0f, 0f),
            ("やわらか", 0.15f, -0.15f, -0.05f, 0.15f, 0f, 0.35f, 0.7f, 0.15f, false, 0.5f, 0.15f, 0f, 0f),
            ("あざやか", 0f, 0.2f, 0.3f, 0f, 0f, 0.1f, 0.85f, 0.1f, false, 0.5f, 0f, 0f, 0f),
            ("映画風", -0.1f, 0.25f, -0.2f, -0.15f, 0.05f, 0.2f, 0.8f, 0.45f, false, 0.5f, -0.2f, 0f, 0.02f),
            ("夜景", -0.3f, 0.15f, 0.1f, -0.3f, 0f, 0.6f, 0.6f, 0.35f, true, 0.7f, -0.15f, 0.1f, 0f),
            ("深い影", 0f, 0.12f, 0f, 0f, 0f, 0.1f, 0.85f, 0.25f, false, 0.5f, -0.18f, 0.05f, 0.015f),
        };

        public void ApplyEffectPreset(int index)
        {
            var p = EffectPresets[index];
            Exposure = p.exposure; Contrast = p.contrast; Saturation = p.saturation; Temperature = p.temperature; Tint = p.tint;
            BloomIntensity = p.bloom; BloomThreshold = p.threshold; Vignette = p.vignette; DofOn = p.dof; DofStrength = p.dofStrength;
            ToneShadows = p.toneShadows; ToneHighlights = p.toneHighlights; ToneBlack = p.toneBlack;
            if (index == 0)
            {
                BlackMist = 0f;
                ForegroundKind = 0;
            }
        }

        // ---- 演出:粒(2 層 → ParticleField) ----
        public FxLayer Fx1 = new FxLayer();
        public FxLayer Fx2 = FxLayer.Of(FxKinds.Glow);
        /// <summary>透過の背景のとき:0 = 粒・光を半透明で残す, 1 = 残さない(アバターと影だけ)</summary>
        public int FxTransparent;
        public static readonly string[] FxTransparentLabels = { "残す", "残さない" };

        // ---- 演出:光(→ PostEffects) ----
        /// <summary>光源の画面上の位置:0 = ライトに合わせる, 1 = 自分で決める(LightPos)</summary>
        public int LightPosMode;
        public static readonly string[] LightPosModeLabels = { "ライトに合わせる", "自分で決める" };
        public Vector2 LightPos = new Vector2(0.8f, 0.85f);   // 画面の割合(左下 0,0 〜 右上 1,1。外も可)
        public float RaysStrength;                             // 光の筋(0〜2)
        public Color RaysColor = new Color(1f, 0.93f, 0.8f, 1f);
        public float RaysLength = 0.6f;                        // 光の筋の長さ(0〜1)
        public float FlareStrength;                            // レンズフレア(0〜2)
        public float LeakStrength;                             // 光の漏れ(0〜2)
        public Color LeakColor = new Color(1f, 0.55f, 0.25f, 1f);
        public int LeakSide;                                   // 差し込む所
        public static readonly string[] LeakSideLabels = { "左上", "上", "右上", "右", "左" };
        public float Grain;                                    // 粒子感(0〜1)

        // ---- 演出:霧・ミスト(足元ミスト / 奥行きフォグ → PostEffects) ----
        /// <summary>0 = 足元ミスト, 1 = 深度フォグ, 2 = 両方</summary>
        public int FogMode;
        public static readonly string[] FogModeLabels = { "足元ミスト", "深度フォグ", "両方" };
        public float FogStrength;                              // 0 = なし 〜 1
        public Color FogColor = new Color(0.86f, 0.91f, 0.98f, 1f);
        public float FogHeight = 0.55f;                        // 足元ミストの高さ(m)
        public float FogOffsetY;                               // 足元ミストの基準高さずらし(m)
        public float FogStart = 2.5f;                          // 奥行きフォグの開始距離(m)
        public float FogRange = 6.0f;                          // 奥行きフォグが広がる幅(m)

        public bool HasFog => FogStrength > 1e-3f;

        /// <summary>SP7 のポスト処理(ゴボ・霧・ブラックミスト・前景ボケ)のいずれかが有効か</summary>
        public bool HasDramaPost => HasGobo || HasFog || BlackMist > 1e-3f || HasForeground;

        /// <summary>光の筋・フレア・光の漏れ・粒子感のどれかがかかっているか</summary>
        public bool HasLightFx => RaysStrength > 1e-3f || FlareStrength > 1e-3f || LeakStrength > 1e-3f || Grain > 1e-3f;

        /// <summary>粒の層のどれかが出ているか</summary>
        public bool HasParticles => (Fx1 != null && Fx1.Active) || (Fx2 != null && Fx2.Active);

        // ---- 雰囲気スタジオ(→ MoodPresets) ----
        /// <summary>プリセットで変える部分(MoodPart の組み合わせ)</summary>
        public int MoodParts = MoodPart.All;
        /// <summary>最後に当てた雰囲気の名前(表示用)</summary>
        public string MoodName = "";

        /// <summary>
        /// 撮影セット用:見た目に関わる値(背景・ライト・効果・揺れと風・書き出しサイズ・表情の強さ・目線)だけを o から写す。
        /// フォルダ・一覧・ガイド・プレビュー画質・保存先・カメラは写さない
        /// </summary>
        public void CopyLookFrom(StudioSettings o)
        {
            if (o == null) return;
            Width = o.Width; Height = o.Height; SuperSampling = o.SuperSampling;
            Background = o.Background; BackgroundColor = o.BackgroundColor; BackgroundTextureGuid = o.BackgroundTextureGuid;
            ImageDistance = o.ImageDistance; ImageSize = o.ImageSize; ImageOffsetY = o.ImageOffsetY; ImageOffsetX = o.ImageOffsetX; ImageRoll = o.ImageRoll;
            ImagePlacement = o.ImagePlacement; ImageWorldOffset = o.ImageWorldOffset; ImageWorldYaw = o.ImageWorldYaw; ImageWorldPitch = o.ImageWorldPitch;
            ImageWorldRoll = o.ImageWorldRoll; ImageWorldHeight = o.ImageWorldHeight; SkyboxGuid = o.SkyboxGuid;
            ExpressionStrength = o.ExpressionStrength; GazeOn = o.GazeOn; GazeHead = o.GazeHead; GazeEyes = o.GazeEyes;
            LightingMode = o.LightingMode; KeySide = o.KeySide; KeyHeight = o.KeyHeight; KeyIntensity = o.KeyIntensity; KeyColor = o.KeyColor;
            FillIntensity = o.FillIntensity; RimIntensity = o.RimIntensity; RimColor = o.RimColor; AmbientColor = o.AmbientColor; Shadows = o.Shadows;
            BodyShadowStrength = o.BodyShadowStrength; BodyShadowEdge = o.BodyShadowEdge;
            ToonShadeDarken = o.ToonShadeDarken; ToonShadeSharp = o.ToonShadeSharp; AoStrength = o.AoStrength; AoRadius = o.AoRadius;
            FloorShadow = o.FloorShadow; ShadowStrength = o.ShadowStrength; ShadowColor = o.ShadowColor; ShadowSoftness = o.ShadowSoftness;
            ShadowDirMode = o.ShadowDirMode; ShadowSide = o.ShadowSide; ShadowHeight = o.ShadowHeight;
            ContactStrength = o.ContactStrength; ContactHeight = o.ContactHeight; ContactSpread = o.ContactSpread;
            FloorHeightMode = o.FloorHeightMode; FloorHeight = o.FloorHeight;
            DofOn = o.DofOn; DofFocus = o.DofFocus; DofDistance = o.DofDistance; DofRange = o.DofRange; DofStrength = o.DofStrength;
            Exposure = o.Exposure; Contrast = o.Contrast; Saturation = o.Saturation; Temperature = o.Temperature; Tint = o.Tint;
            BloomIntensity = o.BloomIntensity; BloomThreshold = o.BloomThreshold; Vignette = o.Vignette;
            ToneShadows = o.ToneShadows; ToneHighlights = o.ToneHighlights; ToneBlack = o.ToneBlack;
            SwayOn = o.SwayOn; SwayAmount = o.SwayAmount; SwayGravity = o.SwayGravity; SwayFloor = o.SwayFloor; SwayBody = o.SwayBody;
            WindStrength = o.WindStrength; WindAzimuth = o.WindAzimuth; WindElevation = o.WindElevation; WindTurbulence = o.WindTurbulence; WindSeed = o.WindSeed;
            GradTop = o.GradTop; GradBottom = o.GradBottom; GradGlow = o.GradGlow; GradGlowColor = o.GradGlowColor;
            Fx1 = (o.Fx1 ?? new FxLayer()).Clone(); Fx2 = (o.Fx2 ?? FxLayer.Of(FxKinds.Glow)).Clone(); FxTransparent = o.FxTransparent;
            LightPosMode = o.LightPosMode; LightPos = o.LightPos;
            RaysStrength = o.RaysStrength; RaysColor = o.RaysColor; RaysLength = o.RaysLength; FlareStrength = o.FlareStrength;
            LeakStrength = o.LeakStrength; LeakColor = o.LeakColor; LeakSide = o.LeakSide; Grain = o.Grain;
            StudioWallStyle = o.StudioWallStyle; StudioWallColor = o.StudioWallColor; StudioWallDistance = o.StudioWallDistance;
            StudioWallTexStrength = o.StudioWallTexStrength; StudioWallFollowCamera = o.StudioWallFollowCamera;
            WorldSceneGuid = o.WorldSceneGuid ?? ""; WorldStand = o.WorldStand; WorldYaw = o.WorldYaw;
            WorldHideExtras = o.WorldHideExtras; WorldAmbient = o.WorldAmbient;
            ReflectionOn = o.ReflectionOn; ReflectionStyle = o.ReflectionStyle; ReflectionStrength = o.ReflectionStrength;
            ReflectionRoughness = o.ReflectionRoughness; ReflectionColor = o.ReflectionColor; ReflectionRipple = o.ReflectionRipple;
            ReflectionRippleScale = o.ReflectionRippleScale; ReflectionFade = o.ReflectionFade;
            ReflectionTransparent = o.ReflectionTransparent; ReflectionBounce = o.ReflectionBounce;
            GoboKind = o.GoboKind; GoboStrength = o.GoboStrength; GoboColor = o.GoboColor; GoboScale = o.GoboScale;
            GoboSoftness = o.GoboSoftness; GoboRotation = o.GoboRotation; GoboOffset = o.GoboOffset; GoboDirMode = o.GoboDirMode;
            FogMode = o.FogMode; FogStrength = o.FogStrength; FogColor = o.FogColor;
            FogHeight = o.FogHeight; FogOffsetY = o.FogOffsetY; FogStart = o.FogStart; FogRange = o.FogRange;
            BlackMist = o.BlackMist; ForegroundKind = o.ForegroundKind; ForegroundStrength = o.ForegroundStrength;
            ForegroundBlur = o.ForegroundBlur; ForegroundColor = o.ForegroundColor; ForegroundScale = o.ForegroundScale;
            ForegroundOffset = o.ForegroundOffset;
            MoodName = o.MoodName;
            Sanitize();
        }

        /// <summary>
        /// 雰囲気・深い影の「戻す」用:o の見た目(背景・ライト・影・効果・演出)に戻す。
        /// 雰囲気・深い影が変えない値(書き出しサイズ・表情の強さ・目線・揺れと風)は、今の値のまま残す
        /// </summary>
        public void RestoreLookFrom(StudioSettings o)
        {
            if (o == null) return;
            int w = Width, h = Height, ss = SuperSampling;
            float expr = ExpressionStrength, gazeHead = GazeHead, gazeEyes = GazeEyes;
            bool gazeOn = GazeOn, swayOn = SwayOn, swayFloor = SwayFloor, swayBody = SwayBody;
            float swayAmount = SwayAmount, swayGravity = SwayGravity;
            float windStrength = WindStrength, windAzimuth = WindAzimuth, windElevation = WindElevation, windTurbulence = WindTurbulence;
            int windSeed = WindSeed;
            CopyLookFrom(o);
            Width = w; Height = h; SuperSampling = ss;
            ExpressionStrength = expr; GazeOn = gazeOn; GazeHead = gazeHead; GazeEyes = gazeEyes;
            SwayOn = swayOn; SwayAmount = swayAmount; SwayGravity = swayGravity; SwayFloor = swayFloor; SwayBody = swayBody;
            WindStrength = windStrength; WindAzimuth = windAzimuth; WindElevation = windElevation; WindTurbulence = windTurbulence; WindSeed = windSeed;
            Sanitize();
        }

        // 撮影カメラ(撮影用シーンは保存されないので、位置はここに覚える)
        public bool CameraSaved;
        public OrbitCameraController Camera = new OrbitCameraController();
        public float FieldOfView = StudioSceneManager.DefaultFov;
        public static readonly string[] PreviewQualityLabels = { "軽量", "標準", "高画質" };

        // ---- 解像度プリセット ----
        public static readonly Vector2Int[] ResolutionPresets =
        {
            new Vector2Int(1920, 1080),
            new Vector2Int(1080, 1920),
            new Vector2Int(2048, 2048),
            new Vector2Int(1080, 1080),
            new Vector2Int(3840, 2160),
            new Vector2Int(2160, 3840),
        };

        public static readonly string[] ResolutionPresetLabels =
        {
            "横画面 1920 × 1080 (16:9)",
            "縦画面 1080 × 1920 (9:16)",
            "正方形 2048 × 2048 (1:1)",
            "正方形 1080 × 1080 (1:1)",
            "横画面 4K 3840 × 2160",
            "縦画面 4K 2160 × 3840",
        };

        public static readonly int[] SuperSamplingOptions = { 1, 2, 4 };

        /// <summary>SNS 切り抜き枠の候補(幅:高さ)</summary>
        public static readonly (string label, float aspect)[] CropAspects =
        {
            ("1:1(正方形)", 1f),
            ("4:5(Instagram 縦)", 4f / 5f),
            ("16:9(横長)", 16f / 9f),
            ("4:3(VRChat サムネイル)", 4f / 3f),
            ("9:16(縦長)", 9f / 16f),
        };

        public static readonly string[] CropShortLabels = { "1:1", "4:5", "16:9", "4:3", "9:16" };

        public float OutputAspect => Height > 0 ? (float)Width / Height : 1f;

        /// <summary>
        /// プレビューの表示枠(動画タブ / SNS 枠 / 通常)に一致する実際の撮影サイズと縦 FOV を返す。
        /// SNS 枠オン時は長辺を維持して画質を落とさず、プレビューの黄色枠と 1px もズレない縦 FOV へ補正する。
        /// </summary>
        public void ResolveCaptureFrame(float baseFov, out int outW, out int outH, out float outFov, out string frameTag, bool applyFrameCrop = true)
        {
            outW = Width;
            outH = Height;
            outFov = baseFov;
            frameTag = null;
            if (!applyFrameCrop) return;

            if (AspectOverride > 0.01f)
            {
                var vs = Video != null ? Video.OutputSize(Width, Height) : new Vector2Int(Width, Height);
                outW = Mathf.Clamp(vs.x, 16, 16384);
                outH = Mathf.Clamp(vs.y, 16, 16384);
                outFov = baseFov;
                frameTag = "動画枠";
                return;
            }

            if (!GuideCrop) return;

            int ci = Mathf.Clamp(CropAspectIndex, 0, CropAspects.Length - 1);
            float cropAspect = Mathf.Max(0.05f, CropAspects[ci].aspect);
            float baseAspect = Mathf.Max(0.05f, OutputAspect);
            int longSide = Mathf.Max(Width, Height);

            if (cropAspect >= 1f)
            {
                outW = Mathf.Clamp(longSide, 16, 16384);
                outH = Mathf.Clamp(Mathf.RoundToInt(longSide / cropAspect), 16, 16384);
            }
            else
            {
                outH = Mathf.Clamp(longSide, 16, 16384);
                outW = Mathf.Clamp(Mathf.RoundToInt(longSide * cropAspect), 16, 16384);
            }

            // 横長枠が縦長プレビュー内に収まっている場合(cropAspect > baseAspect)だけ、縦の画角を黄色枠の高さに合わせて縮める
            if (cropAspect > baseAspect + 1e-4f)
            {
                float halfTan = Mathf.Tan(Mathf.Clamp(baseFov, 1f, 170f) * 0.5f * Mathf.Deg2Rad);
                outFov = Mathf.Clamp(2f * Mathf.Atan(halfTan * (baseAspect / cropAspect)) * Mathf.Rad2Deg, 1f, 170f);
            }
            frameTag = "SNS枠 " + CropShortLabels[ci];
        }

        // ---- 動画(→ VideoSettings。撮影セット・雰囲気スタジオでは変えない) ----
        public VideoSettings Video = new VideoSettings();

        // ---- 設定資料(三面図)・全表情カタログの前回オプション(撮影セットには含めない) ----
        /// <summary>三面図のポーズ:0 = 自然に立つ(付属), 1 = 元の姿勢(A/T), 2 = 今のポーズのまま</summary>
        public int RefPoseMode;
        public bool RefFlatLight = true;
        /// <summary>三面図の横向き:0 = 右向き(+90°), 1 = 左向き(-90°)</summary>
        public int RefSideDir;
        public bool RefOrtho = true;
        public bool RefTransparent = true;
        public bool RefShowPalette = true;
        public bool RefShowHeight = true;
        public bool RefShowSpec;

        /// <summary>表情カタログ出力:0 = 表情一覧シート, 1 = EX アイコン連写, 2 = 両方まとめて</summary>
        public int ExprOutputMode;
        /// <summary>表情カタログ対象:0 = 一覧の全部, 1 = 選択中の表情</summary>
        public int ExprScopeMode;
        public bool ExprIncludeDefault = true;
        /// <summary>表情カタログ構図:0 = 顔アップ(自動), 1 = 上半身(自動), 2 = 今のカメラのまま</summary>
        public int ExprFramingMode;
        public bool ExprTransparent = true;
        /// <summary>EX アイコンの解像度:0 = 256×256, 1 = 512×512</summary>
        public int ExprIconSize;

        // ---- 右側メニュー:白フチステッカー撮影の既定設定 ----
        public float StickerWidth = 0.025f;
        public Color StickerColor = Color.white;
        public bool StickerShadow = true;
        public float StickerShadowStrength = 0.35f;
        public float StickerShadowBlur = 0.5f;
        public float StickerShadowOffset = 0.012f;
        public bool StickerBackground;
        public Color StickerBackgroundColor = new Color(0.95f, 0.93f, 0.98f, 1f);
        public bool StickerKeepShadow;

        public PhotoEditDoc BuildStickerDoc() => new PhotoEditDoc
        {
            Sticker = true,
            StickerWidth = Mathf.Clamp(StickerWidth, 0.002f, 0.1f),
            StickerColor = StickerColor,
            StickerShadow = StickerShadow,
            StickerShadowStrength = Mathf.Clamp01(StickerShadowStrength),
            StickerShadowBlur = Mathf.Clamp01(StickerShadowBlur),
            StickerShadowOffset = new Vector2(Mathf.Clamp(StickerShadowOffset, 0f, 0.05f), -Mathf.Clamp(StickerShadowOffset, 0f, 0.05f)),
            StickerBackground = StickerBackground,
            StickerBackgroundColor = StickerBackgroundColor,
        };

        /// <summary>プレビューの枠の縦横比を一時的に変える(動画タブを開いている間は動画の縦横比。0 = 書き出しの大きさ)。保存しない</summary>
        [NonSerialized] public float AspectOverride;

        /// <summary>プレビューの枠・構図のボタンに使う縦横比</summary>
        public float PreviewAspect => AspectOverride > 0.01f ? AspectOverride : OutputAspect;

        /// <summary>既定の保存先:プロジェクト直下の Screenshots/(Assets の外なので Unity に取り込まれない)</summary>
        public static string DefaultOutputFolder =>
            Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Screenshots");

        public string ResolvedOutputFolder => string.IsNullOrEmpty(OutputFolder) ? DefaultOutputFolder : OutputFolder;

        public Texture2D LoadBackgroundTexture() => LoadByGuid<Texture2D>(BackgroundTextureGuid);
        public Material LoadSkybox() => LoadByGuid<Material>(SkyboxGuid);

        public static string GuidOf(UnityEngine.Object asset)
        {
            if (asset == null) return "";
            string path = AssetDatabase.GetAssetPath(asset);
            return string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path);
        }

        static T LoadByGuid<T>(string guid) where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(guid)) return null;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<T>(path);
        }

        // ---- 保存・読込 ----

        /// <summary>設定の版(旧版の既定値からスッキリ初期補正へ 1 回だけ移行するために使う)</summary>
        public const int CurrentSettingsVersion = 1;
        public int SettingsVersion = CurrentSettingsVersion;

        static string PrefsKey => "SNAP.AvatarPhotoStudio.Settings." + PlayerSettings.productGUID;

        public static StudioSettings Load()
        {
            var s = new StudioSettings();
            string json = EditorPrefs.GetString(PrefsKey, "");
            if (!string.IsNullOrEmpty(json))
            {
                s.SettingsVersion = 0; // 旧版の JSON にはキーが無いため 0 として判定する
                try { JsonUtility.FromJsonOverwrite(json, s); }
                catch (Exception e) { Debug.LogWarning($"[SNAP] 設定を読み込めなかったため既定値を使います: {e.Message}"); }
                if (s.SettingsVersion < 1)
                {
                    // 旧既定(シーンのライト、または影の濃さが最大 1.0 のままの標準状態)なら、スッキリした初期補正へ移行する
                    bool wasLegacyDefault = s.LightingMode == 0
                        || (s.LightingMode == 1 && s.BodyShadowStrength >= 0.99f && s.ToonShadeDarken <= 1e-3f
                            && s.AoStrength <= 1e-3f && string.IsNullOrEmpty(s.MoodName));
                    if (wasLegacyDefault) s.ApplyCleanDefaultLighting();
                    s.SettingsVersion = CurrentSettingsVersion;
                }
            }
            else
            {
                // 初めて使うとき:同梱のポーズを一覧に出す
                string bundled = CameraPresetStore.BundledPosesFolder();
                if (AssetDatabase.IsValidFolder(bundled)) s.PoseFolder = bundled;
                s.SettingsVersion = CurrentSettingsVersion;
            }
            s.Sanitize();
            return s;
        }

        public void Save()
        {
            SettingsVersion = CurrentSettingsVersion;
            Sanitize();
            EditorPrefs.SetString(PrefsKey, JsonUtility.ToJson(this));
        }

        /// <summary>
        /// Undo / Redo 用のスナップショット JSON を返す。
        /// 色・光・影・背景・反射・効果・演出・雰囲気・揺れ・解像度・SNS 枠・ステッカー・動画など編集対象の全項目を含め、
        /// カメラ(ウィンドウ側の _orbit / _fov で個別 Undo)とフォルダ等の環境設定・被写体ごとの既定値は除外する。
        /// </summary>
        public string CaptureUndoSnapshot()
        {
            var c = (StudioSettings)MemberwiseClone();
            c.CameraSaved = false;
            c.Camera = null;
            c.FieldOfView = 0f;
            c.PoseFolder = "";
            c.ExtraPoseGuids = null;
            c.ThumbnailSize = 0f;
            c.OutputFolder = "";
            c.PreviewQuality = 0;
            c.ExpressionFolder = "";
            c.ExtraExpressionGuids = null;
            c.ExpressionStrength = 0f;
            c.GazeOn = false;
            c.GazeHead = 0f;
            c.GazeEyes = 0f;
            c.RefPoseMode = 0;
            c.RefFlatLight = false;
            c.RefSideDir = 0;
            c.RefOrtho = false;
            c.RefTransparent = false;
            c.RefShowPalette = false;
            c.RefShowHeight = false;
            c.RefShowSpec = false;
            c.ExprOutputMode = 0;
            c.ExprScopeMode = 0;
            c.ExprIncludeDefault = false;
            c.ExprFramingMode = 0;
            c.ExprTransparent = false;
            c.ExprIconSize = 0;
            c.SettingsVersion = 0;
            return JsonUtility.ToJson(c);
        }

        /// <summary>
        /// 撮影結果(CaptureOnce の絵)に影響する設定だけの指紋 JSON。
        /// タブ切替・検索・プレビュー専用ガイド(三分割/中心)・フォルダ・動画設定の変更で偽陽性が出ないように除外する。
        /// </summary>
        public string CaptureRenderSignature()
        {
            var c = (StudioSettings)MemberwiseClone();
            c.CameraSaved = false;
            c.Camera = null;
            c.FieldOfView = 0f;
            c.PoseFolder = "";
            c.ExtraPoseGuids = null;
            c.ThumbnailSize = 0f;
            c.OutputFolder = "";
            c.PreviewQuality = 0;
            c.GuideThirds = false;
            c.GuideCenter = false;
            c.ExpressionFolder = "";
            c.ExtraExpressionGuids = null;
            c.ExpressionStrength = 0f;
            c.GazeOn = false;
            c.GazeHead = 0f;
            c.GazeEyes = 0f;
            c.RefPoseMode = 0;
            c.RefFlatLight = false;
            c.RefSideDir = 0;
            c.RefOrtho = false;
            c.RefTransparent = false;
            c.RefShowPalette = false;
            c.RefShowHeight = false;
            c.RefShowSpec = false;
            c.ExprOutputMode = 0;
            c.ExprScopeMode = 0;
            c.ExprIncludeDefault = false;
            c.ExprFramingMode = 0;
            c.ExprTransparent = false;
            c.ExprIconSize = 0;
            c.StickerWidth = 0f;
            c.StickerColor = default;
            c.StickerShadow = false;
            c.StickerShadowStrength = 0f;
            c.StickerShadowBlur = 0f;
            c.StickerShadowOffset = 0f;
            c.StickerBackground = false;
            c.StickerBackgroundColor = default;
            c.StickerKeepShadow = false;
            c.Video = null;
            c.SettingsVersion = 0;
            return JsonUtility.ToJson(c);
        }

        /// <summary>CaptureUndoSnapshot() で取ったスナップショットを復元する(カメラ・フォルダ等の環境設定は保持)</summary>
        public void ApplyUndoSnapshot(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            bool camSaved = CameraSaved;
            var cam = Camera;
            float fov = FieldOfView;
            string poseFolder = PoseFolder;
            var extraPose = ExtraPoseGuids;
            float thumbSize = ThumbnailSize;
            string outFolder = OutputFolder;
            int previewQ = PreviewQuality;
            string exprFolder = ExpressionFolder;
            var extraExpr = ExtraExpressionGuids;
            float exprStr = ExpressionStrength;
            bool gazeOn = GazeOn;
            float gazeHead = GazeHead, gazeEyes = GazeEyes;
            int refPose = RefPoseMode, refSide = RefSideDir;
            bool refFlat = RefFlatLight, refOrtho = RefOrtho, refTrans = RefTransparent, refPal = RefShowPalette, refH = RefShowHeight, refSpec = RefShowSpec;
            int exprOut = ExprOutputMode, exprScope = ExprScopeMode, exprFrame = ExprFramingMode, exprIcon = ExprIconSize;
            bool exprDef = ExprIncludeDefault, exprTrans = ExprTransparent;
            int version = SettingsVersion;

            // FromJsonOverwrite は既存のクラス参照(Camera 等)をその場で上書きするため、
            // 呼び出し側が保持している参照を壊さないよう一時インスタンスへ切り離してから復元する
            Camera = new OrbitCameraController();
            ExtraPoseGuids = null;
            ExtraExpressionGuids = null;

            JsonUtility.FromJsonOverwrite(json, this);

            Camera = cam ?? new OrbitCameraController();
            CameraSaved = camSaved;
            FieldOfView = fov;
            PoseFolder = poseFolder;
            ExtraPoseGuids = extraPose;
            ThumbnailSize = thumbSize;
            OutputFolder = outFolder;
            PreviewQuality = previewQ;
            ExpressionFolder = exprFolder;
            ExtraExpressionGuids = extraExpr;
            ExpressionStrength = exprStr;
            GazeOn = gazeOn;
            GazeHead = gazeHead;
            GazeEyes = gazeEyes;
            RefPoseMode = refPose;
            RefFlatLight = refFlat;
            RefSideDir = refSide;
            RefOrtho = refOrtho;
            RefTransparent = refTrans;
            RefShowPalette = refPal;
            RefShowHeight = refH;
            RefShowSpec = refSpec;
            ExprOutputMode = exprOut;
            ExprScopeMode = exprScope;
            ExprIncludeDefault = exprDef;
            ExprFramingMode = exprFrame;
            ExprTransparent = exprTrans;
            ExprIconSize = exprIcon;
            SettingsVersion = version;
            Sanitize();
        }

        void Sanitize()
        {
            Width = Mathf.Clamp(Width, 16, 16384);
            Height = Mathf.Clamp(Height, 16, 16384);
            if (!SuperSamplingOptions.Contains(SuperSampling)) SuperSampling = 1;
            ThumbnailSize = Mathf.Clamp(ThumbnailSize, 56f, 192f);
            ImageDistance = Mathf.Clamp(ImageDistance, 0.1f, 50f);
            ImageSize = Mathf.Clamp(ImageSize, 0.1f, 5f);
            ImageOffsetY = Mathf.Clamp(ImageOffsetY, -5f, 5f);
            ImageOffsetX = Mathf.Clamp(ImageOffsetX, -5f, 5f);
            ImageRoll = Mathf.Clamp(ImageRoll, -180f, 180f);
            ImagePlacement = Mathf.Clamp(ImagePlacement, 0, ImagePlacementLabels.Length - 1);
            ImageWorldHeight = Mathf.Clamp(ImageWorldHeight, 0.1f, 200f);
            CropAspectIndex = Mathf.Clamp(CropAspectIndex, 0, CropAspects.Length - 1);
            PreviewQuality = Mathf.Clamp(PreviewQuality, 0, PreviewQualityLabels.Length - 1);
            if (Camera == null) { Camera = new OrbitCameraController(); CameraSaved = false; }
            if (ExtraExpressionGuids == null) ExtraExpressionGuids = Array.Empty<string>();
            if (ExpressionFolder == null) ExpressionFolder = "";
            ExpressionStrength = Mathf.Clamp01(ExpressionStrength);
            GazeHead = Mathf.Clamp01(GazeHead);
            GazeEyes = Mathf.Clamp01(GazeEyes);
            LightingMode = Mathf.Clamp(LightingMode, 0, LightingModeLabels.Length - 1);
            KeySide = Mathf.Clamp(KeySide, -180f, 180f);
            KeyHeight = Mathf.Clamp(KeyHeight, -30f, 90f);
            KeyIntensity = Mathf.Clamp(KeyIntensity, 0f, 3f);
            FillIntensity = Mathf.Clamp(FillIntensity, 0f, 2f);
            RimIntensity = Mathf.Clamp(RimIntensity, 0f, 3f);
            BodyShadowStrength = Mathf.Clamp01(BodyShadowStrength);
            BodyShadowEdge = Mathf.Clamp(BodyShadowEdge, 0, BodyShadowEdgeLabels.Length - 1);
            ToonShadeDarken = Mathf.Clamp01(ToonShadeDarken);
            ToonShadeSharp = Mathf.Clamp01(ToonShadeSharp);
            AoStrength = Mathf.Clamp01(AoStrength);
            AoRadius = Mathf.Clamp(AoRadius, 0.02f, 0.5f);
            ShadowStrength = Mathf.Clamp01(ShadowStrength);
            ShadowSoftness = Mathf.Clamp01(ShadowSoftness);
            ShadowDirMode = Mathf.Clamp(ShadowDirMode, 0, ShadowDirModeLabels.Length - 1);
            ShadowSide = Mathf.Clamp(ShadowSide, -180f, 180f);
            ShadowHeight = Mathf.Clamp(ShadowHeight, 15f, 90f);
            ContactStrength = Mathf.Clamp01(ContactStrength);
            ContactHeight = Mathf.Clamp(ContactHeight, 0.01f, 0.3f);
            ContactSpread = Mathf.Clamp(ContactSpread, 0.005f, 0.3f);
            FloorHeightMode = Mathf.Clamp(FloorHeightMode, 0, FloorHeightModeLabels.Length - 1);
            FloorHeight = Mathf.Clamp(FloorHeight, -2f, 2f);
            FieldOfView = Mathf.Clamp(FieldOfView, 5f, 90f);
            DofFocus = Mathf.Clamp(DofFocus, 0, DofFocusLabels.Length - 1);
            DofDistance = Mathf.Clamp(DofDistance, 0.1f, 100f);
            DofRange = Mathf.Clamp(DofRange, 0f, 10f);
            DofStrength = Mathf.Clamp01(DofStrength);
            Exposure = Mathf.Clamp(Exposure, -2f, 2f);
            Contrast = Mathf.Clamp(Contrast, -1f, 1f);
            Saturation = Mathf.Clamp(Saturation, -1f, 1f);
            Temperature = Mathf.Clamp(Temperature, -1f, 1f);
            Tint = Mathf.Clamp(Tint, -1f, 1f);
            BloomIntensity = Mathf.Clamp(BloomIntensity, 0f, 2f);
            BloomThreshold = Mathf.Clamp(BloomThreshold, 0f, 1.5f);
            Vignette = Mathf.Clamp01(Vignette);
            ToneShadows = Mathf.Clamp(ToneShadows, -1f, 1f);
            ToneHighlights = Mathf.Clamp(ToneHighlights, -1f, 1f);
            ToneBlack = Mathf.Clamp(ToneBlack, 0f, 0.3f);
            SwayAmount = Mathf.Clamp01(SwayAmount);
            SwayGravity = Mathf.Clamp(SwayGravity, 0f, 3f);
            WindStrength = Mathf.Clamp(WindStrength, 0f, 1.5f);
            WindAzimuth = Mathf.Clamp(WindAzimuth, -180f, 180f);
            WindElevation = Mathf.Clamp(WindElevation, -60f, 80f);
            WindTurbulence = Mathf.Clamp01(WindTurbulence);
            if (!Enum.IsDefined(typeof(BackgroundMode), Background)) Background = BackgroundMode.SolidColor;
            if (WorldSceneGuid == null) WorldSceneGuid = "";
            WorldAmbient = Mathf.Clamp(WorldAmbient, 0f, 3f);
            if (float.IsNaN(WorldStand.x) || float.IsNaN(WorldStand.y) || float.IsNaN(WorldStand.z)) WorldStand = Vector3.zero;
            GradGlow = Mathf.Clamp01(GradGlow);
            if (Fx1 == null) Fx1 = new FxLayer();
            if (Fx2 == null) Fx2 = FxLayer.Of(FxKinds.Glow);
            Fx1.Sanitize(); Fx2.Sanitize();
            FxTransparent = Mathf.Clamp(FxTransparent, 0, FxTransparentLabels.Length - 1);
            LightPosMode = Mathf.Clamp(LightPosMode, 0, LightPosModeLabels.Length - 1);
            LightPos = new Vector2(Mathf.Clamp(LightPos.x, -0.5f, 1.5f), Mathf.Clamp(LightPos.y, -0.5f, 1.5f));
            RaysStrength = Mathf.Clamp(RaysStrength, 0f, 2f);
            RaysLength = Mathf.Clamp01(RaysLength);
            FlareStrength = Mathf.Clamp(FlareStrength, 0f, 2f);
            LeakStrength = Mathf.Clamp(LeakStrength, 0f, 2f);
            LeakSide = Mathf.Clamp(LeakSide, 0, LeakSideLabels.Length - 1);
            Grain = Mathf.Clamp01(Grain);
            StudioWallStyle = Mathf.Clamp(StudioWallStyle, 0, StudioWallPresets.Length - 1);
            StudioWallDistance = Mathf.Clamp(StudioWallDistance, 0.8f, 8.0f);
            StudioWallTexStrength = Mathf.Clamp01(StudioWallTexStrength);
            ReflectionStyle = Mathf.Clamp(ReflectionStyle, 0, ReflectionPresets.Length - 1);
            ReflectionStrength = Mathf.Clamp01(ReflectionStrength);
            ReflectionRoughness = Mathf.Clamp01(ReflectionRoughness);
            ReflectionRipple = Mathf.Clamp01(ReflectionRipple);
            ReflectionRippleScale = Mathf.Clamp(ReflectionRippleScale, 0.5f, 4.0f);
            ReflectionFade = Mathf.Clamp(ReflectionFade, 0.8f, 12.0f);
            ReflectionTransparent = Mathf.Clamp(ReflectionTransparent, 0, ReflectionTransparentLabels.Length - 1);
            GoboKind = Mathf.Clamp(GoboKind, 0, GoboPatterns.Count - 1);
            GoboStrength = Mathf.Clamp01(GoboStrength);
            GoboScale = Mathf.Clamp(GoboScale, 0.3f, 3.0f);
            GoboSoftness = Mathf.Clamp01(GoboSoftness);
            GoboRotation = Mathf.Clamp(GoboRotation, -180f, 180f);
            GoboOffset = new Vector2(Mathf.Clamp(GoboOffset.x, -1f, 1f), Mathf.Clamp(GoboOffset.y, -1f, 1f));
            GoboDirMode = Mathf.Clamp(GoboDirMode, 0, GoboDirModeLabels.Length - 1);
            FogMode = Mathf.Clamp(FogMode, 0, FogModeLabels.Length - 1);
            FogStrength = Mathf.Clamp01(FogStrength);
            FogHeight = Mathf.Clamp(FogHeight, 0.1f, 3.0f);
            FogOffsetY = Mathf.Clamp(FogOffsetY, -1.0f, 2.0f);
            FogStart = Mathf.Clamp(FogStart, 0.2f, 20.0f);
            FogRange = Mathf.Clamp(FogRange, 0.5f, 30.0f);
            BlackMist = Mathf.Clamp01(BlackMist);
            ForegroundKind = Mathf.Clamp(ForegroundKind, 0, ForegroundFrames.Count - 1);
            ForegroundStrength = Mathf.Clamp01(ForegroundStrength);
            ForegroundBlur = Mathf.Clamp01(ForegroundBlur);
            ForegroundScale = Mathf.Clamp(ForegroundScale, 0.6f, 1.5f);
            ForegroundOffset = new Vector2(Mathf.Clamp(ForegroundOffset.x, -0.5f, 0.5f), Mathf.Clamp(ForegroundOffset.y, -0.5f, 0.5f));
            MoodParts &= MoodPart.All;
            if (Video == null) Video = new VideoSettings();
            Video.Sanitize();
            RefPoseMode = Mathf.Clamp(RefPoseMode, 0, 2);
            RefSideDir = Mathf.Clamp(RefSideDir, 0, 1);
            ExprOutputMode = Mathf.Clamp(ExprOutputMode, 0, 2);
            ExprScopeMode = Mathf.Clamp(ExprScopeMode, 0, 1);
            ExprFramingMode = Mathf.Clamp(ExprFramingMode, 0, 2);
            ExprIconSize = Mathf.Clamp(ExprIconSize, 0, 1);
            StickerWidth = Mathf.Clamp(StickerWidth, 0.002f, 0.1f);
            StickerShadowStrength = Mathf.Clamp01(StickerShadowStrength);
            StickerShadowBlur = Mathf.Clamp01(StickerShadowBlur);
            StickerShadowOffset = Mathf.Clamp(StickerShadowOffset, 0f, 0.05f);
            if (MoodName == null) MoodName = "";
            if (ExtraPoseGuids == null) ExtraPoseGuids = Array.Empty<string>();
            if (PoseFolder == null) PoseFolder = "";
            if (OutputFolder == null) OutputFolder = "";
        }
    }
}
