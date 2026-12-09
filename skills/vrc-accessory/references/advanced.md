# 小物装着の応用機能（手持ち・ワールド固定・揺れ・マテリアル転写）

## レシピの応用項目

| 項目 | 内容 |
|---|---|
| `materialsFrom` | 同名メッシュのマテリアルを転写する元 prefab / FBX（シーン上の上書きとして保存、FBX 非破壊）。Blender で合わせた FBX は Unity 標準マテリアルになるため元衣装・髪の prefab を指定する。マテリアルやシェーダが欠けていればエラー停止し、`preview` の `missingMaterials` に不足数が出る。BOOTH 衣装はアバター別パッケージとは別に共通パッケージ（`_Material` / `Common` 等）でマテリアルを配布することがあるため、不足時は共通パッケージごとインポートしてもらう |
| `hold` | 手に持つ小物（`true` または `{"drop": "Props/Put down"}`）。Bone Proxy の代わりに VRC Parent Constraint で `bone`（`RightHand` 等）に追従。`drop` 指定で「置く」トグルが生成され、ON の間はその場（ワールド）に残り、OFF で手に戻る（VRChat SDK 3.7+、追加パラメータ 1 bit） |
| `world` | `true` でワールド固定（MA World Fixed Object）。読込時の位置に置かれアバター移動に追従しない |
| `physBones` | 小物自身のボーンに VRC PhysBone を付与。例：`[{"root": "Tail_R_Sway", "preset": "heavy"}]`。`root` は `vrc-blender-model` の `build` 結果の `sway` に出る名前（根元固定・先端揺れ）。`preset`（既定 `soft`）と `values` は `vrc-physbone` と同じ（リボンの端は `heavy` が自然） |

## 使い分けと検証

- **手持ち小物（剣・カップ等）**：`mode: bone`、`bone: RightHand`（または `LeftHand`）、`origin: bone`、`hold` で撮影しながら `position`/`rotation` を手のひらに合わせる。`hold` と `world` は `mode: bone` 専用で `scale: "auto"` と併用不可。
- **`vrc-blender-model` で作った小物**：`mode: bone`、`origin: bone`、`position: [0, 0, 0]`、`bone` は作成時と同じボーン。揺れボーンがあれば `physBones` を書く。
- **別アバター用の髪・帽子（Head 始まり）を Blender で合わせた FBX**：`mode: bone`、`bone: Head`、`origin: auto`、`materialsFrom` に元 prefab。
- **適用後の検証**：
  - `physBones` 指定時：`unity.sdkVerification.physBones` でビルド後残存数（`2/2` 等）を確認し、揺れ方は `vrc-physbone` の `simulate --filter Sway` で測定。
  - `hold` / `world`：`unity.sdkVerification` の `follows`・`dropAnimation`・`parentAfterBuild` を確認。`drop` の動きは撮影では見えないため、再生テスト（`vrc-verify` §3）のあと Gesture Manager で確認してもらう。
