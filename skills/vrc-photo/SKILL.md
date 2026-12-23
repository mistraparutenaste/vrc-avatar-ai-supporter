---
name: vrc-photo
description: アバターの写真・宣材・アイコン撮影。無料同梱の SNAP を Unity で使い、ポーズ、構図、背景を指定して PNG を返す。
---

# SNAP で撮影する

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

1. 現在の Unity プロジェクトで `python -B "<pkg>/tools/unity_inspect.py" report . --json` と `map .` から保存済みシーンを特定する。必要なら `hierarchy` で名前を調べる。候補が複数で依頼から決まらないときだけ確認する。Unity 2022.3、Built-in RP、シーン内の有効な Humanoid が対象。起動中なら保存して閉じてもらい、強制終了しない。
2. 写真の依頼は次のコマンドで実行する。明示がなければ自然な立ち姿、全身、淡いグレーの背景。アイコンなら正方形で顔を選ぶ。初回は `--prepare` なしで実行する。`setup-required` のときは `plannedPaths` を確認し、配置先・ファイル数・フォルダの .meta を伝える。撮影・GUI 導入の依頼に伴う同梱 SNAP 専用ファイルの新規配置だけなら、同じコマンドに `--prepare` を付けて進める。調査だけの依頼では配置しない。GUID やアセンブリの衝突時は既存の場所を知らせて止める。

```powershell
python -B "<pkg>/tools/unity_snap.py" capture --project . --scene "Assets/Avatar.unity" --avatar "Avatar" --pose 2 --frame upper --width 1080 --height 1080 --background transparent
```

- 有効な Humanoid が1体なら `--avatar` は省略できる。複数なら名前か階層パスを指定する。
- `--pose 0` は現在の姿勢。ポーズの番号と名前は `python -B "<pkg>/tools/unity_snap.py" poses --project .` で調べる。1 自然に立つ、2 ピース、3 手を振る、20 モデル立ち。構図は `--frame full|upper|face`、横回転は `--yaw`（度）。背景は `transparent` か引用符付きの `"#RRGGBB"`。
- `ok` と `sceneUnchanged` を確認し、`image` の PNG を開いて顔・手足の見切れ、衣装の貫通、色、背景を確認して画像へのリンクを返す。確認できない場合はその旨を書く。失敗時は `error` と `log` を確認する。
- GUI だけの依頼は `python -B "<pkg>/tools/unity_snap.py" install --project .` で同じ初回手順を使う。Unity で **Tools → SNAP → Avatar Photo Studio** を開く。撮影済みの写真は **Tools → SNAP → 写真の仕上げ** で編集できる。元のアバターや保存済みシーンを編集しない。
