---
name: vrc-outfit-fit
description: 非対応衣装・髪を着せる一連の手順（Blender 合わせ→MA 装着→体型追従・体削除→検証）。
---

# 非対応衣装を着せる（一連の流れ）

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

各段の詳細は `vrc-blender-model`（`references/fit.md`）・`vrc-accessory`・`vrc-shape-adjust`・`vrc-verify` を参照。ここではつなぎ方と判定基準を扱う。元 FBX・prefab・アバターは非破壊。各段の適用前に明示的な確認を取る。

```powershell
$model = '<pkg>\tools\blender_model.py'
$acc   = '<pkg>\tools\unity_accessory.py'
$shape = '<pkg>\tools\unity_shape.py'
```

## 0. 規約と素材の確認

- 衣装・アバターの利用規約で他アバターへの改変・流用が許可されているかユーザーに確認してもらう。
- 揃える素材（すべて `Assets/` 配下にインポート済み）：
  - **必須**: 衣装 FBX（`outfit`）、着せるアバター FBX（`avatar`）。
  - **推奨**: 衣装 prefab（`materialsFrom` でマテリアル・PhysBone 転写。無ければ Standard マテリアル）、**元アバター FBX**（`source`、体型差転写。衣装に素体同梱の例あり。無ければ骨格合わせ＋押出しのみと伝えて進める）。
- **マテリアル欠落の注意**: 衣装は Materials・Textures ごとインポート済みかつシェーダ（lilToon 等）導入済みであること。BOOTH 衣装はアバター別パッケージとは別に共通パッケージ（`_Material`/`Common` 等）でマテリアルを配布することがあるため、`preview` の `missingMaterials` が出たら共通パッケージの導入を案内する（`exclude` で外したメッシュ分だけなら問題ない）。
- 着せるアバターが保存済みシーンに配置済みであること（無ければ配置してもらうか `vrc-edit-script` の `PrefabUtility.InstantiatePrefab` で配置）。3 以降は Git チェックポイント必須（`vrc-first-run`）。

## 1. 調べる（ファイルは変えない）

```powershell
python -B $model inspect 'Assets/Booth/Coat/FBX/Coat.fbx' --project '<project>'
python -B $model inspect 'Assets/Booth/Selestia/SELESTIA.fbx' --project '<project>'
python -B $model inspect 'Assets/Amatousagi/Salt/FBX/Salt.fbx' --project '<project>' --shapes 'Body_base'
python -B $shape shapes --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --filter 'Body' --prepare
```

衣装メッシュ名（付属素体は `exclude`）・`humanoid`、アバターの体メッシュ・体型キー・`*_OFF` キー、現在の体型値（0 以外のキー → `avatarShapes`）を確認する。

## 2. 合わせる（`vrc-blender-model`）

`Assets/DSH/Models/Coat_Fit/recipe.json` に `kind: "fit"`（`outfit` / `avatar` / `source` / `avatarShapes` / `followShapes` / `exclude`）を書き、`python -B $model build --project '<project>' --model Coat_Fit` を実行。

| 結果 | 合格基準 | 直し方 |
|---|---|---|
| `preview` 画像 | 肩・袖・裾・靴が体位置にある | 大ずれは `boneMap` |
| `bodyScale` | `used` 0.8〜1.3、`height`/`width` が近い | 極端なら `boneMap` 点検 |
| `unmatchedHumanoidBones` | 空（つま先程度なら可） | `boneMap` で補う |
| `surfaceFit.matchedPoints` | 半分以上 | `source` / `sourceBody` 見直し |
| `verticesInsideBody.afterPush` | 各メッシュ数十以下 | `push` 微増、または 4 で体側削除 |
| `followedShapes` | 必要な体型キーが衣装に付いた | キー名を `inspect` に合わせる |

- `avatarShapes` と `followShapes` に同じキーを入れない（二重変形）。`*_OFF` や顔キーは `followShapes` に入れない。
- 髪・帽子（Head 始まり）は `scale` 省略で自動探索（`headScale`）、3 では `mode: bone`、`bone: Head` で装着。
- アバターに体型・縮めキーが無い場合（`inspect --shapes` が空）は 4 を省略し、動作時貫通が残りうる旨を伝える。

## 3. 付ける（`vrc-accessory`）

`Assets/DSH/Accessories/Coat/recipe.json` に `asset: "Assets/DSH/Models/Coat_Fit/Coat_Fit.fbx"`、`mode: "armature"`、`menu`（VRCFury 無し・常時着用なら空）、`hide`（重なる元服）、`materialsFrom`（元衣装 prefab）を書き、`capture` → `preview` → 確認 → `apply --verify-sdk`。

- 撮影で大ずれしていれば 2 のレシピを直して再 `build`（小物は新 FBX をそのまま参照）。
- 途中で別パッケージを追加インポート等して `git.blockingChanges` で止まったら、意図した変更か確認して了承を得てから `git add --all` → `git commit` し再 `preview`（`checkpoint` は初回専用）。

## 4. 体型追従と服の下の体削除（`vrc-shape-adjust`）

3 適用後に `python -B $shape shapes --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --filter 'DSH Accessory Coat'` で衣装メッシュパスを確認し、`Assets/DSH/Shapes/Coat/recipe.json` に `sync`（2 の `followedShapes`）と `remove`（完全に隠れる部位の `*_OFF` のみ）を書いて `capture` → `preview` → 確認 → `apply --verify-sdk`。

- V ネック・襟開き・透けるストッキングの下は `remove` に入れない（穴になる）。メニューで脱げる衣装で体を消すと脱いだとき穴が開くためユーザーに判断してもらう。

## 5. 確認（`vrc-verify`）と伝えること

首元・袖口・裾・股・脇の貫通、揺れ物、三角形数（`vrc-perf-budget`）を確認し、動作時の貫通は Gesture Manager / Build & Test で確認してもらう。
自動対応は骨格・表面差・押出し・体型キー追従までで、デザイン差や動作時貫通は手直しが要る場合があること、やり直しは該当段のレシピ修正、シーン復元は Git で戻せることを伝える。
