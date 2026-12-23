---
name: vrc-material-adjust
description: PSD なしで lilToon・Poiyomi の色・影・輪郭線・発光・リムを調整し複製マテリアルで切替。
---

# lilToon・Poiyomi の調整（マテリアルの値 → バリエーション）

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

テクスチャは描き変えず、マテリアルを複製して値だけを変える（PSD・PhotoCraft 不要、VRCFury で切替）。
CLI とフォルダ（`Assets/DSH/Variants/<名前>/recipe.json`）は `vrc-texture-variant` と共通で、1 レシピで `textures` と `materials` を併用可。

```powershell
$tex = '<pkg>\tools\unity_texture.py'
```

対象は **lilToon** か **Poiyomi Toon 9 / 10** のみ（UTS 等は対象外。Poiyomi の `locked: true` は Unity で Lock 解除が必要）。

## 1. 読む（ファイルは変えない）

```powershell
python -B $tex materials --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --prepare
python -B $tex materials --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --filter 'Hair' --properties
```

- まず `--properties` なしで `slots` を見て、**`active: true`（表示中）の Renderer のマテリアルを選ぶ**（付け替え後の元 `Hair` 等は `active: false`）。
- `--properties` は 1 マテリアル約 3 KB（最大 12 件）出るため `--filter` で絞る。`materialValues[]` に `family`（lilToon / Poiyomi）、`multi`、`outline`、現在値、`ranges` が出る。
- 同一マテリアルを複数 Renderer が共有していれば全部変わるため事前に伝える。

## 2. レシピを書く

```json
{
  "name": "Hair_Ash",
  "menu": "Color/Hair Ash",
  "exclusiveTag": "DSH Hair Color",
  "defaultOn": true,
  "materials": [
    {
      "material": "Assets/Avatar/Materials/Hair.mat",
      "set": {
        "_MainTexHSVG": {"hue": -0.05, "saturation": 0.6, "value": 0.95},
        "_ShadowColor": "#7C7F99",
        "_UseRim": true, "_RimColor": "#D8E4FFFF", "_RimBorder": 0.6
      }
    }
  ]
}
```

変更可能なプロパティ一覧・色相の決め方は `family` に応じて参照を読む：
- **lilToon**: [references/liltoon.md](references/liltoon.md)
- **Poiyomi**: [references/poiyomi.md](references/poiyomi.md)

- `materials` は元マテリアルパス（最大 16 個、1 つにつき最大 48 値）。対応表にない値（描画モード・透過・ステンシル・テクスチャ差替）は変更不可。
- 常時適用したい変更は `defaultOn: true`、複数候補から選ばせるなら `defaultOn: false` + 同一 `exclusiveTag`。
- 書いたら変えるマテリアル・値（前 → 後）・メニュー名・初期状態を要約して確認を取る。

## 3. 撮影して確認する（シーンは保存しない）

```powershell
python -B $tex capture --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --variant Hair_Ash
```

上段が元、下段が変更後（`unity.image`）。`unity.warning`（`visibleSwappedSlots: 0`）が出たら非表示 Renderer のマテリアルを選んでいるので見直す（メニューで出す衣装なら問題ない旨を伝える）。値だけのレシピでは `render` 不要。

## 4. 適用・一覧・削除

```powershell
$v = @('--project', '<project>', '--scene', 'Assets/Avatar.unity', '--avatar', 'Avatar', '--variant', 'Hair_Ash', '--verify-sdk')
python -B $tex preview @v
python -B $tex apply @v --approved-preview '<preview の値>'
python -B $tex list --project '<project>'
python -B $tex remove --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --variant Hair_Ash [--approved-preview '<値>'] [--keep-files]
```

- `preview` の `request.edits` と `plannedPaths` を確認して `apply`（元マテリアル複製＋`DSH Color Variant <名前>` に VRCFury トグル作成）。
- 同一マテリアルを触る別バリエーションは同時 ON で競合（`overlappingVariants`）するため、同一 `exclusiveTag` か 1 レシピにまとめる。`list` の `render` は値のみなら `not-needed`。
- `remove` で他アセットからの参照があれば `otherReferences` で止まる。

## 禁止事項

- 元マテリアルの上書き（変えるのは複製のみ）。
- 対応表にない値を Editor スクリプトで直接書き換えること（描画モードやステンシルを崩す）。
