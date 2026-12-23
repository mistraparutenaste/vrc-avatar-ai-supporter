---
name: vrc-polygon
description: Meshia でビルド時にポリゴン数（三角形数）を削減し性能ランクを上げる（FBX 非破壊）。
---

# ポリゴン削減

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

FBX・メッシュ非破壊。各メッシュに Meshia Mesh Simplifier（NDMF）を付けビルド時に削減する。レシピは `Assets/DSH/Polygons/<名前>/recipe.json`。
**Meshia**（`com.ramtype0.meshia.mesh-simplification`、`https://ramtype0.github.io/VpmRepository/`）を VCC/ALCOM で導入済みであること。三角形数が `limitedBy` のときのみ使用（Skinned Mesh / マテリアル数は `vrc-optimize`、服の下の体は `vrc-shape-adjust` が先）。

```powershell
$pg = '<pkg>\tools\unity_polygon.py'
```

## 1. 読む（ファイルは変えない）

```powershell
python -B $pg read --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --prepare
```

- `unity.renderers`：メッシュのパス、三角形数（多い順）、`face`（Lip Sync のメッシュ）、`blendShapes`、すでにある Meshia の目標。
- `unity.meshia`：Meshia が入っているか。
- `rank.counts`：シーンのアバター（ビルド前）の PC / Mobile のランクと、それを決めている項目（`limitedBy`）。

## 2. レシピを書く

```json
{
  "name": "Light",
  "total": 69000,
  "keep": ["Body"],
  "renderers": [{"path": "Hair_Back", "ratio": 0.6}]
}
```

| 項目 | 内容 |
|---|---|
| `total` | アバター全体の三角形数の目標。名前を挙げたメッシュ、`keep`、顔、小さいメッシュを除いた残りを、同じ割合で減らす |
| `renderers[]` | メッシュごとの指定。`ratio`（0.05〜1、元の何割にするか）か `triangles`（三角形数）のどちらか |
| `keep` | 減らさないメッシュ |
| `keepFace` | 顔（Lip Sync のメッシュ）を減らさない（既定 true）。表情やリップシンクの崩れを避ける |
| `smallest` | `total` で、これより三角形の少ないメッシュは減らさない（既定 1000。目・歯・小物） |
| `preserveBorders` | 新しく付ける Meshia で、メッシュの縁（服の裾、髪の先）を保つ |

- 目安：PC の Good は 70,000、Excellent は 32,000。Mobile の Medium は 15,000（`vrc-perf-budget` §1）。
- 残りを 1 割未満に減らすことになるレシピは止まる。目標を上げるか、`keep` を見直す。
- 元の半分以下にすると、髪の房や指、服のしわが崩れやすい。顔に近い髪は割合を高めに（0.7 以上）する。

## 3. 撮影して確認する（シーンは保存しない）

```powershell
python -B $pg capture --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --recipe Light
```

上が元、下がレシピ。どちらも SDK のビルドを通すので、Meshia が実際に減らした形が出る。`trianglesAfterBuild` に
ビルド後の三角形数。崩れている部分があれば、その `renderers` の割合を上げるか `keep` に入れる。

## 4. 適用する・外す

```powershell
$a = @('--project', '<project>', '--scene', 'Assets/Avatar.unity', '--avatar', 'Avatar', '--recipe', 'Light')
python -B $pg preview @a --verify-sdk
python -B $pg apply @a --verify-sdk --approved-preview '<preview の値>'
python -B $pg remove @a                                  # 戻す内容だけを返す
python -B $pg remove @a --approved-preview '<値>'
```

- `preview` の `summary` と `plannedPaths` を確認して `apply`。`unity.targets` に前後、`unity.sdkVerification.renderers` と `rank."sdkVerification.countsAfterBuild"` にビルド後が出る（AAO がメッシュ統合するとメッシュ別は `inconclusive`、全体は `countsAfterBuild` で見る）。
- 再 `apply` で目標を再設定（除外メッシュは復元）。`remove` は DSH 追加 Meshia と変更値を戻しレシピは残す。最終ランクは SDK Builder で確認してもらう。
