# lilToon プロパティ対応表

対象シェーダ：`lilToon`、`Hidden/lilToon...`、`_lil/lilToonMulti`。

| 値の形 | 対象プロパティ | 書き方 |
|---|---|---|
| 色 | `_Color`、`_ShadowColor`、`_Shadow2ndColor`、`_Shadow3rdColor`、`_ShadowBorderColor`、`_OutlineColor`、`_EmissionColor`、`_RimColor`、`_MatCapColor`、`_BacklightColor`、`_ReflectionColor` | `"#RRGGBB"`（アルファ維持）、`"#RRGGBBAA"`、`[r, g, b]`（0〜1、HDR は 100 まで） |
| 色調補正 | `_MainTexHSVG`（メイン）、`_OutlineTexHSVG`（輪郭線） | `{"hue": -0.5〜0.5, "saturation": 0〜2, "value": 0〜2, "gamma": 0.01〜2}`（未指定は維持。無変更は hue 0、他 1） |
| 機能 ON/OFF | `_UseShadow`、`_UseRim`、`_UseEmission`、`_UseMatCap`、`_UseReflection`、`_UseBacklight` | `true` / `false` |
| 数値 | 影 `_ShadowStrength`・`_ShadowBorder`・`_ShadowBlur`（2nd・3rd も）・`_ShadowMainStrength`・`_ShadowEnvStrength`、輪郭線 `_OutlineWidth`、リム `_RimBorder`・`_RimBlur`・`_RimFresnelPower`、発光 `_EmissionBlend`・`_EmissionMainStrength`、明るさ `_LightMinLimit`・`_LightMaxLimit`・`_AsUnlit`・`_MonochromeLighting` など | `ranges` の範囲内の数値 |

## 色相の決め方

色相は 1 周 = 1（`_MainTexHSVG.hue` は `-0.5〜0.5` の相対ずらし）。
目安：赤 0、オレンジ 0.08、黄 0.17、緑 0.33、水色 0.5、青 0.6〜0.67、紫 0.75、ピンク 0.9。
**ずらす量 = 目標の色相 − 今の色相**（-0.5〜0.5 に収まるよう ±1。例：青 0.6 → ピンク 0.9 は `+0.3`）。

## よくある頼み方

| 頼み方 | 変える値 |
|---|---|
| 色味・くすみ・明るさ | `_MainTexHSVG`（`hue`/`saturation`/`value`）。全体の色味加算は `_Color` |
| 黒・白・灰色の髪や服 | 色相・彩度・`_Color` はほぼ無効。明るさは `value`・`gamma`（1 未満で暗部が明るく）、色味はリム・輪郭線で足す。明確な色替えは `vrc-texture-variant` |
| 影を薄く・柔らかく・色変更 | `_ShadowStrength`↓、`_ShadowBlur`↑、`_ShadowColor` |
| 輪郭線を細く・色変更 | `_OutlineWidth`、`_OutlineColor`（`outline: false` のシェーダでは無効） |
| 発光・縁光り | `_UseEmission: true` + `_EmissionColor`（発光マスク無しだと全体発光）／`_UseRim: true` + `_RimColor`・`_RimBorder` |
| 暗いワールド対策 | `_LightMinLimit` を少し上げる（0.05 → 0.1〜0.2） |
