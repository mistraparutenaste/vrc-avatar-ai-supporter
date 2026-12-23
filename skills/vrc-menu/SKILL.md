---
name: vrc-menu
description: ビルド後の Expressions メニューを一覧し、項目の移動・改名・アイコン設定・並べ替えを行う。
---

# メニューの整理

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

作者メニューアセットは非破壊。`DSH Menu <名前>` に VRCFury の Move/Rename・Set Icon・Reorder を付与しビルド最後に適用するため、作者・VRCFury・MA・DSH の全項目を動かせる。レシピは `Assets/DSH/Menus/<名前>/recipe.json`、VRCFury 必須。

```powershell
$mn = '<pkg>\tools\unity_menu.py'
```

## 1. 読む（ファイルは変えない）

```powershell
python -B $mn read --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --prepare
python -B $mn read ... --no-build      # 作者のメニューのアセットだけ（速いが、ツールが足す項目は出ない）
```

- `items`：上から順に、`path`（レシピで使う形。ページは含まない）、`type`（SubMenu、Toggle、Button、RadialPuppet など）、
  `index`（そのフォルダの中の位置。0 が最初）、`parameter`、`icon`、`page`（「Next」をたどる必要があるとき、その道筋）。
- `holders`：すでにある `DSH Menu ...` と、その中身。
- 1 ページは 8 項目まで。あふれた分は VRCFury が「Next」に送る。整理の提案では、`page` のある項目を前に出すか、
  サブメニューにまとめて、よく使う項目が 1 ページ目に来るようにする。

ラベルに `/` を含む項目は、パスの中で `\/` と書く。

## 2. レシピを書く

```json
{
  "name": "Tidy",
  "moves": [
    {"from": "Color/Hair Pink", "to": "Hair/Pink Hair"},
    {"from": "Accessory", "to": "Costume/Accessory"}
  ],
  "icons": [{"path": "Hair/Pink Hair", "icon": "Assets/MyIcons/pink.png"}],
  "order": [{"path": "Facial Set", "position": 0}]
}
```

| 項目 | 内容 |
|---|---|
| `moves[]` | `from` の項目を `to` に動かす。同じフォルダの中で名前だけ変えれば改名、フォルダごと動かすこともできる。`to` のフォルダが無ければ作られる |
| `icons[]` | `path` の項目のアイコン。Assets の中の画像（png など）。動かす項目は、動かした後のパスで書く |
| `order[]` | `path` の項目のフォルダの中の位置。0 が最初、1 が 2 番目、999 が最後、-1 が最後から 2 番目 |

- 変更は合わせて 50 個まで。かかる順番は moves → icons → order。
- ユーザーにはメニューの前後を短い木の形で見せ、明示的な確認を得る。
- 別のレシピや VRCFury の部品が同じ項目を動かしていると、後からかかったものが勝つ。`holders` と `read` の結果を見て重ならないようにする。

## 3. 適用する・外す

```powershell
$a = @('--project', '<project>', '--scene', 'Assets/Avatar.unity', '--avatar', 'Avatar', '--recipe', 'Tidy')
python -B $mn preview @a --verify-sdk
python -B $mn apply @a --verify-sdk --approved-preview '<preview の値>'
python -B $mn remove @a                                  # 外す内容だけを返す
python -B $mn remove @a --approved-preview '<値>'
python -B $mn recipes --project '<project>'              # レシピと適用先のシーン
```

- `preview` の `summary` と `plannedPaths` を確認して `apply`。`unity.sdkVerification.checks` で移動・アイコン・位置を検証し、`vrc-verify` §3 の再生テストでトグル動作を確認する（パラメータ容量は増えない）。
- 再 `apply` で中身入替、`remove` は `DSH Menu <名前>` を削除（レシピ残存）。
