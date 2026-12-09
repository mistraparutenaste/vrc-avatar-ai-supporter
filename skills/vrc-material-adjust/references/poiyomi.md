# Poiyomi プロパティ対応表

対象シェーダ：Poiyomi Toon 9 / 10（`.poiyomi/...`）。

## ロックの注意

- **ロック済み**（`Hidden/Locked/...`、`locked: true`）は値が焼き込まれているため、Unity で Lock を外してもらってから実行する。
- アップロード時は Poiyomi が元マテリアルも FX アニメーション内の複製も自動でロックし、変更値が焼き込まれる。`--verify-sdk` では VRCFury がロックを止めるためマテリアルは変わらない。

## 変更できるプロパティ

読み取り結果 `materialValues[].properties` の名前と一致する。

| 値の形 | Poiyomi の値 |
|---|---|
| 色 | `_Color`、`_LightingShadowColor`（影の色味）、`_ShadowColor`、`_LineColor`（輪郭線）、`_EmissionColor`、`_RimLightColor`、`_MatcapColor`（書き方は `"#RRGGBB"` / `"#RRGGBBAA"` / `[r,g,b]`） |
| 色調整 | `_MainHueShift`（0〜1 の回転）、`_Saturation`（-1〜10、無変更 0）、`_MainBrightness`（-1〜2、無変更 0）、`_MainGamma`（0.01〜5、無変更 1）。書くと必要な `_MainColorAdjustToggle`・`_MainHueShiftToggle` も自動 ON |
| 機能 ON/OFF | `_EnableOutlines`、`_EnableEmission`、`_EnableRimLighting`、`_MatcapEnable`（シェーダキーワードも連動切替） |
| 数値 | 影 `_ShadowStrength`・`_ShadowBorder`・`_ShadowBlur`、明るさ `_LightingMinLightBrightness`・`_LightingCap`、輪郭線 `_LineWidth`・`_OutlineTintMix`、発光 `_EmissionStrength`、リム `_RimWidth`・`_RimStrength`、マットキャップ `_MatcapIntensity` |

## 色相の決め方とよくある頼み方

- `_MainHueShift` は 1 周 = 1（0〜1）。目安：赤 0、オレンジ 0.08、黄 0.17、緑 0.33、水色 0.5、青 0.6〜0.67、紫 0.75、ピンク 0.9。**ずらす量 = 目標 − 現在**（負なら +1）。
- 髪の色変更：`_MainHueShift` + `_Saturation`。輪郭線が無いなら `_EnableOutlines: true` + `_LineColor`。
- 暗いワールド対策：`_LightingMinLightBrightness` を少し上げる。
- 黒・白・灰色の無彩色は色相・彩度がほぼ効かないため、明確な色替えは PSD（`vrc-texture-variant`）を使う。
