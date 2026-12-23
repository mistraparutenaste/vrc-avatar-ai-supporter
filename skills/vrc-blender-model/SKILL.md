---
name: vrc-blender-model
description: Blender で小物作成（頭沿わせ・揺れボーン付）や非対応衣装/髪の骨格合わせ FBX 出力・調査。
---

# Blender でモデルを作る・合わせる

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

元の FBX / `.blend` は変えない。出力は `Assets/DSH/Models/<名前>/<名前>.fbx`（レシピは同フォルダの `recipe.json`）。
静的な小物を Python で生成するときは `vrc-model` の `--backend dsh3d` を使える。以下は FBX 出力の手順。
Blender が必要（未検出時は環境変数 `DSH_BLENDER` に `blender.exe` のパスを設定）。Unity は閉じなくてよい（開いていれば出力 FBX を自動取込）。

```powershell
$model = '<pkg>\tools\blender_model.py'
```

## 1. 調べる（ファイルは変えない）

```powershell
python -B $model inspect 'Assets/Booth/Outfit/Outfit.fbx' --project '<project>'
python -B $model inspect 'Assets/Avatar.fbx' --project '<project>' --shapes '<メッシュ名>' --filter '<文字>'
```

- `meshes[]`（名前・頂点数・三角形数・シェイプキー数・アーマチュア）、`armatures[]`（ボーン数・Humanoid ボーン）、`sizeUnity`（メートル）を返す。
- `--shapes` で体型キー（`avatarShapes` / `followShapes`）や縮めるキー名を確認できる。アバター FBX の場所は `vrc-asset-read` の `refs` 等で探す。

## 2. レシピを書く（目的に応じて参照を読む）

- **小物を作る（`kind: make`）**: リボン・角・カチューシャ・チョーカー・ボタン等、表面沿わせ・揺れボーン対応 → [references/make.md](references/make.md) を読む。
- **非対応の衣装・髪を合わせる（`kind: fit`）**: 骨格合わせ・体型転写・押出し・`followShapes` → [references/fit.md](references/fit.md) を読む（一連の着せ替えは `vrc-outfit-fit`）。

書いたらレシピ内容を確認してから `build` する。

## 3. build と一覧

```powershell
python -B $model build --project '<project>' --model Hoodie_Fit
python -B $model list --project '<project>'
```

- 結果の `preview` 画像で大きなずれを確認し、最終的な見た目は `vrc-accessory` の `capture` で確認する。
- 書き出し先 FBX を手で編集していると `build` は上書きせず止まる。`list` の `fbx` が `current` / `stale` / `edited` / `missing` を示す。
- 作り直せば Unity で付けた小物はそのまま新しい FBX を使う（レシピ不要変更）。

## 注意

- 自動対応は「骨格の位置・向き・長さ」「元アバターとの体型差（`source` 指定時）」「押出し」「体型キー追従」まで。デザイン差（丈・袖幅・大きな体型差）は Blender での手作業が必要と伝える。
- 衣装・アバターの利用規約（改変・他アバター流用の可否）はユーザーに確認してもらう。
- 出力 FBX は Unity で `Generic` として取り込まれる（Humanoid 変更不要、MA が統合する）。

## 作成中と書き出し後の検査

作成途中の .blend と書き出した .fbx または .dshmesh に `python -B "<pkg>/tools/blender_model.py" qa "<file>"` を実行する。元ファイルは変更しない。三角形数の指定があれば `--max-triangles N`、既知のハッシュとの照合には `--sha256 <hex>` を使う。エラーは修正して再検査し、開口部・ウェイト・UV 等の警告は用途に照らして判断する。正面・側面とポーズ変更時の見た目を確認し、未確認項目と残した警告の理由を伝える。
