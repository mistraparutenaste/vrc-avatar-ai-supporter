# 小物を作る（`kind: make`）

```json
{
  "name": "Bow",
  "kind": "make",
  "avatar": "Assets/Amatousagi/Salt/FBX/Salt.fbx",
  "bone": "Head",
  "snap": true,
  "toward": [0, 0, 1],
  "parts": [
    {"name": "Knot", "shape": "sphere", "size": [0.022, 0.028, 0.016], "position": [0, 0.07, -0.12], "color": "#d84a6e"},
    {"name": "Wing", "shape": "tube", "section": "flat", "width": 0.032, "depth": 0.002, "closed": true, "mirror": true,
     "points": [[0.006, 0.07, -0.116], [0.035, 0.074, -0.111], [0.064, 0.072, -0.115], [0.064, 0.066, -0.125],
                [0.035, 0.068, -0.129], [0.006, 0.07, -0.124]], "color": "#d84a6e"},
    {"name": "Tail", "shape": "tube", "section": "flat", "width": 0.02, "depth": 0.002, "taper": 0.85, "mirror": true, "sway": 4,
     "points": [[0.004, 0.064, -0.126], [0.016, 0.035, -0.128], [0.024, 0, -0.129], [0.032, -0.03, -0.128]], "color": "#d84a6e"}
  ]
}
```

座標は `bone`（既定 Head）位置が原点で x 右、y 上、z 前（Unity と同じ向き、メートル）。装着時は `vrc-accessory` で `mode: bone`、`origin: bone`、`position: [0, 0, 0]` にする。`avatar` が無い場合は表面沿わせとアバター併写プレビュー無し。

## 部品の形（`parts[]`、最大 64）

| `shape` | 内容と項目 |
|---|---|
| `cube` `sphere` `cylinder` `cone` `torus` | `size`（幅 x・高さ y・奥行き z の外形）、`bevel`（cube/cylinder の角丸め）、`thickness`（torus の輪の太さ比）、`topRatio`（cone 上面半径比） |
| `tube` | `points`（2〜64 点）を通る帯・紐。`section: round`（`radius`）か `flat`（`width`・`depth`）。`taper`（先端太さ比、0 で角）、`closed`（輪）、`face`（平面の向き、既定 `[0, 0, 1]`）、`tilt`（軸まわりひねり角） |
| `lathe` | `profile`（`[半径, 高さ]` を下から 2〜64 点）を上下軸まわりに回転（ボタン・鈴等）。`caps: false` で上下開放 |
| `extrude` | `outline`（`[x, y]` 3〜256 点）または `star`/`heart`/`circle`/`diamond` を厚み `depth` の板化（`size` x・y が外形、star は `corners`・`inner`）。`bevel` で縁丸め |

## 全形状共通の項目

| 項目 | 内容 |
|---|---|
| `position` / `rotation` | 位置と回転（度）。tube は `points` にもかかる |
| `color` | `#RRGGBB`。色ごとに 1 マテリアル（Unity では Standard。lilToon 化は Unity で差し替え） |
| `mirror` | 左右対称生成（`<名前>_R` が右 = +x、`<名前>_L` が左） |
| `subdivide` / `segments` | `subdivide` 0〜3（三角形 4 倍ずつ増）、`segments` 既定 32（3〜128） |
| `smooth` | `false` で角ばった表示（既定は形状に合わせ縁を立てて丸く見せる） |
| `conform` / `toward` | `snap`: 部品を直線移動してアバター外側表面に当てる。`surface`（tube のみ）: 点を表面に載せ平面を沿わせる（カチューシャ等）。`avatar` 必須。`toward` 省略時はボーン中心方向 |
| `sway` | tube のみ。揺れ用ボーン数（1〜8、`true` で 4）。`closed` 不可 |

## レシピ全体の項目

| 項目 | 内容 |
|---|---|
| `avatar` / `bone` | アバター FBX と付ける Humanoid ボーン（`vrc-accessory` の `bone` と一致） |
| `surfaces` | 沿わせるアバターメッシュ名。省略時はボーン周辺の体・髪・耳（cloth/costume/hood/shoe/sock 等の服は除外）。結果の `avatar.surfaces` で確認 |
| `avatarShapes` | アバターの体型キー値（0〜100）。シーン設定に合わせる |
| `snap` / `toward` | `true` で全体を一塊として動かし表面に当てる |
| `gap` / `push` / `join` | `gap`: 表面からの距離（既定 0.001m、0〜0.02）。`push`: 既定 true（2cm 以内の内側頂点を押出し）。`join`: 1 メッシュ統合（既定 true） |

## 結果の見方と調整

- `parts[]`: `gapMm`（表面最短距離）、`insideVertices`、`snap`（`movedMm`・`offset`）、`sway`（揺れ根元ボーン名、例 `Tail_R_Sway` → `vrc-accessory` の `physBones` に指定）。
- `push`・`quality`: 押出し前後の内側頂点数、三角形数、`openEdges`、`nonManifoldEdges`、UV、マテリアル数。`warnings` に残りや過多（1 万超・4 マテリアル超）が出たら調整。
- 髪や耳は薄いため表面 2cm 内のみ判定。めり込みは `vrc-accessory` の `capture` で確認。
- プレビューで浮き・めり込み・向きを見て `position`/`points` を 2〜5mm ずつ調整。羽が線に見えるときは輪の点を前後（z）に並べて平らにする。帯の向きは `face`/`tilt` で調整。
- UV は自動展開（tube は長さ方向）。テクスチャ描画は Unity で lilToon 等へ差し替える。
