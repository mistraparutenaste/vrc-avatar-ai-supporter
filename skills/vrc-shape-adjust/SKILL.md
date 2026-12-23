---
name: vrc-shape-adjust
description: FBX 非破壊でシェイプキー体型調整、MA 衣装追従（Blendshape Sync）、AAO 体削除。
---

# 形の調整（シェイプキー・衣装の追従・隠れる部分の削除）

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

元 FBX 非破壊。シーン上のシェイプキー値と追加コンポーネントのみ変更する。レシピは `Assets/DSH/Shapes/<名前>/recipe.json`。

```powershell
$shape = '<pkg>\tools\unity_shape.py'
```

## 1. 読む（ファイルは変えない）

```powershell
python -B $shape shapes --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --filter 'Body' --prepare
```

`renderers[]` に、メッシュのパス、三角形数、シェイプキー（値が 0 のものは名前だけ、それ以外は `{name, weight}`）、
既存の `blendshapeSync`（`ソース:シェイプキー`）と `removeMeshByBlendShape` が出る。
顔のメッシュはシェイプキーが数百あるので、`--filter` で体や衣装に絞る（上限 400 件。`truncated` を確認）。

よくある名前:

| 種類 | 例 | 使い方 |
|---|---|---|
| 体型 | `Breasts_big`、`Chest_flat`、`Waist_slim`、`Hip_narrow` | 値を変える（`weights`） |
| 縮める | `Chest_1_OFF`、`UpperArm_OFF`、`Knee_OFF_L` | 服の下を消す（`remove`） |
| 衣装側の対応キー | `Hoodie_Breasts_big`、`Socks_Hip_narrow` | 体に追従させる（`sync`） |

## 2. レシピを書く

```json
{
  "name": "Fit_Hoodie",
  "weights": [
    {"renderer": "Body_base", "shape": "Chest_flat", "weight": 0},
    {"renderer": "Body_base", "shape": "Breasts_big", "weight": 60}
  ],
  "sync": [
    {"renderer": "Costume_Hoodie", "source": "Body_base", "shapes": ["Breasts_big", "Chest_flat"]}
  ],
  "remove": [
    {"renderer": "Body_base", "shapes": ["Chest_1_OFF", "Spine_1_OFF", "UpperArm_OFF"], "tolerance": 0.001}
  ]
}
```

| 項目 | 内容 |
|---|---|
| `weights` | シェイプキーの値（0〜100）をシーンに保存する |
| `sync` | `renderer`（衣装）のシェイプキーを `source`（体）に追従させる（MA Blendshape Sync）。衣装側の名前は、同名か `_<名前>` で終わる 1 つを自動で選ぶ。違う名前なら `"体の名前=衣装の名前"` と書く |
| `remove` | そのシェイプキーで動く頂点を、ビルド時に削除する（AAO Remove Mesh By BlendShape）。`tolerance` は既定 0.001 |

- 体型を変えるときは、衣装の対応キーが体に追従しているかを `shapes` で確かめる。アバターによっては作者が最初から連動を入れている（すでにある連動は追加しない）。
- `remove` には、その衣装を着ているときに完全に隠れる部位だけを入れる。袖が短い服で `LowerArm_OFF` を入れると腕が消える。
- 書いたら、変える値、追従させるキー、消す部位をユーザーに伝えて確認を取る。

## 3. 撮影して確認する（シーンは保存しない）

```powershell
python -B $shape capture --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --recipe Fit_Hoodie --views front,left,face
```

上段が元、下段がレシピを当てた状態。既定では両方を **SDK でビルドしたコピー** で撮るので、
衣装の追従と隠れる部分の削除が VRChat と同じように反映される。`unity.triangles` に各段の三角形数が出る。
グラフィックス有りで Unity を起動する（GPU が要る）。`--no-build` でビルドせずに撮れる（速いが、削除は反映されない）。

- 首元、袖口、裾など、服と体の境目を見て、貫通や穴（消しすぎ）がないかを確かめる。
- 画像を読めない場合はパスを伝えてユーザーに見てもらう。

## 4. 適用する

```powershell
$a = @('--project', '<project>', '--scene', 'Assets/Avatar.unity', '--avatar', 'Avatar', '--recipe', 'Fit_Hoodie', '--verify-sdk')
python -B $shape preview @a
python -B $shape apply @a --approved-preview '<preview の値>'
```

- `preview` の `summary` と `plannedPaths` を確認して `apply`。`unity.sdkVerification` の三角形数で `vrc-perf-budget` への影響を確認。
- 元に戻す `remove` は `.dsh/shapes/<名前>.json` に記録した DSH 変更分のみ復元し、作者既存の連動は残す（記録が無い場合は Git で復元）。

```powershell
python -B $shape remove --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --recipe Fit_Hoodie [--approved-preview '<値>']
```

## 注意

- AAO のメッシュ処理はグラフィックス有りでないと動かないため、`--verify-sdk` と撮影ではグラフィックス有りで Unity を起動する。
- 衣装に対応キーが無い体型変更は、衣装が体に追従しない。その場合はボーンの大きさ（MA Scale Adjuster）か、Blender で体型キーを衣装にも作る（`vrc-blender-model` の `followShapes`）。
