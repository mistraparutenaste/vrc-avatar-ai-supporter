# 非対応の衣装・髪を合わせる（`kind: fit`）

```json
{
  "name": "Hoodie_Fit",
  "kind": "fit",
  "outfit": "Assets/Booth/Hoodie/FBX/Hoodie_ForOtherAvatar.fbx",
  "avatar": "Assets/Amatousagi/Salt/FBX/Salt.fbx",
  "source": "Assets/Booth/OtherAvatar/FBX/OtherAvatar.fbx",
  "body": "",
  "avatarShapes": {"Breasts_big": 40},
  "followShapes": ["Waist_slim"],
  "weights": "keep",
  "push": 0.002,
  "boneMap": {"J_Bip_C_UpperChest": "Chest"},
  "exclude": [],
  "scale": "auto",
  "offset": [0, 0, 0]
}
```

## 処理順

1. 衣装ボーンをアバターボーンに対応づけ（`boneMap` → 同名 → Humanoid 綴り揺れ）。
2. 対応ボーンの付け根と向きを合わせ衣装とシェイプキーを変形。`scaleBones`（既定 true）で全体に「腰〜頭高さ」と「肩幅」比の平均（`bodyScale`）を掛け、腕・脚は長さ比（全体の 0.8〜1.25 倍、`boneScales`）に合わせ、非対応ボーン（スカート・袖・リボン）は親を継承。
3. `source`（衣装の元アバター）があれば体の表面差（胸・腰・腕の太さ等）を衣装に転写。
4. 姿勢を基本姿勢にして対応ボーン名をアバターに統一（`weights: keep`）。
5. `body` 内側の頂点を表面から `push`（既定 0.002m）外へ押出し。
6. `followShapes` の体型キーを同名で衣装メッシュに生成。

## レシピ項目

| 項目 | 内容 |
|---|---|
| `weights` | `keep`: 衣装ウェイトと揺れボーンを維持。`transfer`: 体からウェイト転写し骨組み置換（リグ破損・欠損時。スカート等の揺れボーンは消える） |
| `source` / `sourceBody` | 衣装が作られた元アバター FBX と体メッシュ名（省略時自動）。あると体型差まで反映、無ければ骨格合わせ＋押出しのみ |
| `body` | アバターの体メッシュ名（省略時は衣装ボーンを最も広く覆うメッシュ。全身服は体、髪は頭） |
| `avatarShapes` / `sourceShapes` | 体型キー値（0〜100）。シーンの体型に合わせる |
| `followShapes` | 衣装にも作る体型キー（`vrc-shape-adjust` の `sync` で追従）。縮めるキー（`*_OFF`）・顔キー・`avatarShapes` と重複するキーは入れない |
| `push` / `exclude` | `push`: 押出し距離（0〜0.02m、0 で無効）。`exclude`: 除外する衣装メッシュ名（付属素体など、`inspect` の名前） |
| `scale` / `offset` | 最上位対応ボーンへの拡大・ずらし（x 右、y 上、z 前、メートル）。`scale: "auto"`（既定）は Head のみの髪・帽子で頭に埋まる頂点の 8 割が出る倍率を自動探索（`headScale`/`insideAt1`）。全身衣装は `bodyScale` を使い `"auto"` は何もしない。数値指定で固定 |

## 結果の見方と装着

- `verticesInsideBody`（`afterFit` / `afterPush`）：`afterPush` が大きく残るなら `push` を上げるか `vrc-shape-adjust` の `remove` で体側を削除。
- `unmatchedHumanoidBones`：主要ボーンが残っていれば `boneMap` で補う（つま先は無視可）。揺れボーン等は `unmatchedOtherBones`。
- `bodyScale` の `height`/`width` 比が 0.2 以上離れている場合はプロポーション差が大きい。膨張・収縮があれば `boneScales` の外れ値から `boneMap` を点検。
- `surfaceFit.matchedPoints` が半分未満なら `source` または `sourceBody` の指定誤り。
- 装着は `vrc-accessory` で `mode: armature`（Head 始まりの髪・帽子は `mode: bone`、`bone: Head`）とし、`materialsFrom` に元衣装・髪の prefab を指定する（書き出し FBX は Standard マテリアルになるため）。
- 一連の着せ替え手順は `vrc-outfit-fit` を参照。
