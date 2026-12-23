---
name: vrc-accessory
description: 帽子・髪・小物・衣装の装着（ボーン・骨組み統合・手持ち/設置・ワールド固定）とメニュー切替。
---

# 小物・髪・衣装を付ける

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

元の prefab / FBX とアバター本体は変えない。アバター直下に `DSH Accessory <名前>` を作って配置し、レシピは `Assets/DSH/Accessories/<名前>/recipe.json` に置く。Modular Avatar 必須（`menu` 使用時は VRCFury も）。

```powershell
$acc = '<pkg>\tools\unity_accessory.py'
```

## 1. 探す（ファイルは変えない）

```powershell
python -B $acc candidates --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --filter 'Hat' --prepare
```

`unity.assets[]`（最大 60 件、`kind`: `armature` は Hips 付き衣装 / `rigid` は帽子・髪・小物）、`unity.bones`（Humanoid ボーン名）、`unity.attached`（装着済み DSH 小物）を返す。

## 2. レシピを書く

```json
{
  "name": "WolfHair",
  "asset": "Assets/Booth/WolfHair/Salt_WolfHair.prefab",
  "mode": "bone",
  "bone": "Head",
  "origin": "auto",
  "position": [0, 0, 0],
  "rotation": [0, 0, 0],
  "scale": 1,
  "menu": "Accessory/WolfHair",
  "hide": ["Hair"],
  "defaultOn": true
}
```

| 項目 | 内容 |
|---|---|
| `asset` | 付ける `.prefab` / `.fbx` / `.dshmesh`（`Assets/` からのパス）。`vrc-model` で作る `.dshmesh` は `mode: bone`、`origin: bone`。アバター自体は付けられない |
| `materialStyle` | 生成小物の陰影を合わせる。自動選択（`auto`）、参照する `.mat` のパス、元の見た目（`original`）。`.dshmesh` は既定で自動。生成小物の撮影前に [見た目の合わせ方](references/material-style.md) を読む |
| `mode` / `bone` | `bone`: 1 ボーンへ装着（MA Bone Proxy、`bone` 既定 `Head`）。`armature`: 骨組み統合（MA Setup Outfit）。`auto`（既定）は `kind` で決定 |
| `origin` | `avatar`: 元位置のまま（専用髪・小物）。`bone`: 原点をボーン位置へ（汎用帽子・Blender 製）。`auto`（既定）はメッシュがボーンから 0.5m 以内なら `avatar` |
| `position` / `rotation` / `scale` | 微調整（x 右、y 上、z 前、メートル・度、ボーン中心）。汎用帽子は `bone: Head`、`scale: "auto"` で頭幅に自動合わせ（結果の `headFit`）してから微調整 |
| `menu` / `defaultOn` | メニューパス（空なら常時表示）。`defaultOn` 既定 true（ワールド間保存） |
| `hide` | 装着中だけ隠すアバター側オブジェクトパス（元の髪など、`unity_shape.py shapes --filter Hair` 等で確認）。`menu` 空時はシーン上 OFF（取り外すと ON に戻る） |

**手持ち/設置（`hold`）・ワールド固定（`world`）・小物自身の揺れ（`physBones`）・マテリアル転写（`materialsFrom`）** を使う場合は [references/advanced.md](references/advanced.md) を読む。

- 専用髪・小物は `mode: bone` / `origin: auto`、ボーン名一致の衣装は `mode: armature`（不一致は `vrc-blender-model` で合わせてから装着）。
- 書いたら付けるもの・付け方・メニュー名・隠すものを伝えて確認を取る。

## 3. 撮影して位置を調整する（シーンは保存しない）

```powershell
python -B $acc capture --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --recipe WolfHair --views front,left,face
```

上段が小物なし、下段が適用後（既定で SDK ビルド後コピー）。浮き・めり込み・向きを見て `position`/`rotation`/`scale` を 1〜2cm・数度単位で調整する（画像を読めない場合はパスをユーザーへ伝える）。

## 4. 適用・一覧・取り外し

```powershell
$a = @('--project', '<project>', '--scene', 'Assets/Avatar.unity', '--avatar', 'Avatar', '--recipe', 'WolfHair', '--verify-sdk')
python -B $acc preview @a
python -B $acc apply @a --approved-preview '<preview の値>'
python -B $acc list --project '<project>'
python -B $acc remove --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --recipe WolfHair [--approved-preview '<値>'] [--keep-files]
```

- `preview` の `plannedPaths` と `parameterBudget`（`vrc-perf-budget` §5）を確認して `apply`。適用後の位置微調整だけは再 `preview`/`apply` 可（付け方・アセット・メニュー変更は一度 `remove` してから）。
- `unity.sdkVerification` で `attachedTo` / `mergedRenderers` / `menuLocation` / `toggleAnimation` を確認し、再生テスト（`vrc-verify` §3）を実施してから Gesture Manager 確認を依頼する。
- `remove` は `DSH Accessory <名前>` とレシピフォルダを削除（`--keep-files` で残す。元の prefab / FBX は残る）。

## 注意

- 三角形数・マテリアル数はそのまま増加するため `unity.triangles` と `vrc-perf-budget` で確認。既存の PhysBone 付き髪はそのまま動く（揺れ確認は Build & Test）。配布物の規約はユーザーに確認してもらう。
