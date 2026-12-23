---
name: vrc-model
description: Python コードや make レシピから小物を生成。Blender 不要。HTML プレビューと Unity 用 .dshmesh 出力。
---

# Python で小物を作る

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

静的な小物向け。FBX の調査、衣装・髪の骨格やウェイトの調整、揺れ物は `vrc-blender-model` を使う。
生成だけなら Unity も Blender も起動しない。モデルの Python は実行コードなので、出所不明のスクリプトは実行しない。

## 準備とプレビュー

パッケージのルートはこのスキルの 2 階層上。追加ライブラリはモデリング用の環境だけに入れる。

```powershell
$tools = '<pkg>\tools'
$venv = "$env:LOCALAPPDATA\DSH3D\venv"
$py = "$venv\Scripts\python.exe"
# 初回のみ
python -m venv $venv
& $py -m pip install --only-binary=:all: -r "$tools\requirements-dsh3d.txt"
# 新しい HTML を作り、結果の preview をブラウザで開く
& $py -B "$tools\dsh3d_horns.py" --height 0.14 --segments 20 --preview "$env:TEMP\Horns14.html"
```

角の高さは 0.06〜0.5 m、断面の分割数は 6〜64。既存の HTML は上書きしない。
以下は独自モデルの例。自分の作業フォルダに Python ファイルを保存し、実行時に `$env:PYTHONPATH = $tools` でライブラリを読めるようにする。

```python
from dsh3d import bezier, sweep, mirror_pair, export

path = bezier([(.06, 0, 0), (.06, .05, 0), (.12, .10, -.02), (.09, .14, -.04)])
horn = sweep(path, radius=lambda t: .02 * (1 - t), segments=16)
parts = [(mirror_pair(horn), "#543366")]
print(export(parts, "ShortHorns", preview="ShortHorns.html"))
```

- 軸は Unity と同じ x 右、y 上、z 前。単位はメートル。原点を取り付け位置にする。
- `bezier(points, rings=24)` は制御点 4 個の 3 次曲線。`sweep(path, radius, segments=16)` の半径は定数または 0〜1 を取る関数。末端だけ 0 可。急カーブや太すぎる断面の自己交差はプレビューで確認する。
- `mirror_pair(mesh, axis="x")` は左右を複製。`boolean(a, b, operation="difference")` は閉じた立体で使う。和は `union`、共通部分は `intersection`。
- `export` は Trimesh と色の組のリストを受け取る。1 モデル 16 色分まで、合計 65,535 頂点、131,072 三角形まで。これはファイル形式の制限。VRChat の負荷はアバター全体で確認する。UV、テクスチャ、ボーン、ウェイトは含まない。

## 既存の make レシピを使う

[ハート付きリボンの例](assets/HeartBow.json) を使う場合は、プロジェクトの `Assets/DSH/Models/HeartBow/recipe.json` に新規保存する。既存ファイルは保護する。内容を確認後、次を実行する。

```powershell
& $py -B "$tools\blender_model.py" build --backend dsh3d --model HeartBow --project '<project>'
& $py -B "$tools\blender_model.py" list --project '<project>'
```

- `--backend dsh3d` で Blender を起動せずに `Assets/DSH/Models/HeartBow.dshmesh` と HTML を生成。反復中は `--no-preview` で HTML を省略できる。装着時の `asset` には出力のパスを使う。
- `kind: make` の cube / sphere / cylinder / cone / torus / tube / lathe / extrude に対応。色をまとめ、1 メッシュで出力。形状指定は `vrc-blender-model` の make レシピを参照。FBX と頂点配置や陰影は異なる。
- アバター指定、表面合わせ、揺れ、分割細分化、角丸、個別メッシュ、UV が必要なら `--backend blender` を使用。閉じた tube は `taper: 1`、torus は `thickness < 0.5` にする。
- `list` は FBX と dshmesh の状態を別々に返す。`current` は最新、`stale` は要再生成、`missing` は出力なし。`edited` と `standalone`（レシピの生成記録なし）は上書きしない。別名で作る。

## Unity に渡す

HTML は形状と配色の確認用。装着先の見た目は Unity で合わせる。`.dshmesh` は `vrc-accessory` の `materialStyle` が既定で `auto`。撮影で陰影と輪郭を確認し、用途に合わない場合は同じ質感の服や髪の `.mat` を参照先に指定する。

```powershell
& $py -B "$tools\dsh3d_horns.py" --height 0.14 --segments 20 --project '<project>'
python -B "$tools\unity_toggle.py" helpers --project '<project>'
```

独自モデルでは `export(parts, "ShortHorns", project="プロジェクトのパス")` とする。
出力の `asset` と `sha256` を控える。Python から直接書き出したモデルの形を変えて再出力するときは前回の `sha256` を `--replace`（Python は `replace=`）に渡す。
既存ファイルが変更されていたら別名を使う。シーンは自動変更されない。

初回はヘルパーの変更対象を提示し、了承後に上の helpers コマンドに `--prepare` を付ける。
Unity が DshMeshImporter.cs を取り込むと、モデルは GameObject として読み込まれる。スクリプトはプロジェクトに残す。
`vrc-accessory` のレシピに `asset` を転記し、撮影・確認・適用の順に進む。角の位置は頭のサイズに合わせて調整する。

```json
{"name":"DemonHorns","asset":"Assets/DSH/Models/DemonHorns.dshmesh","mode":"bone","bone":"Head","origin":"bone","position":[0,0.12,0]}
```

## 作成中と書き出し後の検査

作成途中の .blend と書き出した .fbx または .dshmesh に `python -B "<pkg>/tools/blender_model.py" qa "<file>"` を実行する。元ファイルは変更しない。三角形数の指定があれば `--max-triangles N`、既知のハッシュとの照合には `--sha256 <hex>` を使う。エラーは修正して再検査し、開口部・ウェイト・UV 等の警告は用途に照らして判断する。正面・側面とポーズ変更時の見た目を確認し、未確認項目と残した警告の理由を伝える。
