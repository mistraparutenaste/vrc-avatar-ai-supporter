---
name: vrc-avatar-edit
description: 衣装・髪・メニュー・PhysBone・コンタクト/SPS 改変の設計。MA/VRCFury/AAO 順と WriteDefaults。
---

# VRChat アバター改変（設計）

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

「何を・どの順序で・どこに適用するか」を決めるスキル。適用は該当 `vrc-*` スキルの同梱コマンドを優先し、対象外のみ `vrc-edit-script`、確認は `vrc-verify` が担う。

## 1. 最初に事実を確定させる

推測で設計しない。実データで確認する：

| 確認すること | 見る場所 |
|---|---|
| アバターの prefab とシーン | プロジェクト直下の `AGENTS.md` → `unity_inspect.py hierarchy` |
| 導入済みパッケージと版 | `Packages/manifest.json`、`Packages/vpm-lock.json` |
| 改変対象（衣装/髪）の prefab | `unity_inspect.py refs --path <prefab>` |
| 現在の性能値 | `vrc-perf-budget` の手順で計測 |

`AGENTS.md` が無い場合は判明した事実から `templates/AGENTS.template.md` を元に作成を提案する（勝手に作らない）。

## 2. 実行順序（VRChat SDK preprocess callbackOrder）

```
1. NDMF 前半（-11000〜）  … Modular Avatar の衣装統合・メニュー生成
2. VRCFury 本体（-10000） … NDMF プラグインではなく SDK コールバックに直接登録
3. NDMF 後半（-1025〜）   … AAO などの最適化
```

- **MA が先、VRCFury が後、AAO が最後**。VRCFury 生成トグルも AAO の対象になるが、MA 側から「VRCFury 生成メニュー」を前提にはできない。

## 3. 衣装・髪の装着

| 方法 | 使う場面 | 注意 |
|---|---|---|
| **Modular Avatar: Setup Outfit** | アバター付属ガイドが MA 指示（大半） | 衣装 prefab をアバター直下に置いて実行 |
| **VRCFury: Armature Link** | VRCFury 前提の衣装 | ボーン統合挙動が MA と異なる |

- **同一衣装に MA と VRCFury を併用しない**（二重統合でボーン破損、最頻出事故）。
- 髪は MA 設定済みが多い。`unity_inspect.py` で `ModularAvatarBoneProxy` / `ModularAvatarMergeArmature` の有無を確認し、未設定なら頭ボーンへ Bone Proxy 追加。頭 PhysBone との競合も確認する。

## 4. メニューとトグル

- **VRCFury Toggle（推奨）**: アバター直下に空オブジェクトを作り `VRCFury | Toggle` を追加（`Object toggle` / `Menu Path` / `Exclusive Tags` / `Saved Between Worlds` / `Default On`）。複数衣装は同一排他タグ、上下別は `tops` / `bottoms`、全身は `tops,bottoms`。
- **MA Menu Item**: Expression Menu 階層を MA が生成するため手動でアニメーターを触らない。既存メニュー衝突に注意。

## 5. PhysBone / コンタクト / SPS

- **PhysBone**: `integratedLimits` は VRChat 側で強制されるため無効化しない。
- **コンタクト / SPS**: プラグ = sender 2 / receiver 5、ソケット = sender 1。レガシー互換（DPS/TPS/SPS1/2）はソケットあたりライト 2 個等の追加コストがあるため不要なら OFF。性能ランク対象（`vrc-perf-budget`）。

## 6. WriteDefaults とアニメーター

- 既存 FX レイヤーの `Write Defaults` 混在は遷移崩れの原因。レイヤー単位で揃っているか確認し、**勝手に統一しない**（他レイヤーが依存）。
- 新規レイヤー追加は MA / VRCFury 生成を優先。手動編集が必要なら理由を伝えて承認を取る。

## 7. よくある破綻と対処

| 症状 | 原因 | 対処 |
|---|---|---|
| ボーン二重 | MA と VRCFury の併用 | 片方を外す |
| メニュー消失 | 排他タグ忘れ / Menu Path 重複 | タグと Path を確認 |
| 服の貫通 | 体型未追従 / 服の下の体残存 / 非対応衣装 | `vrc-shape-adjust`（追従・削除）、非対応は `vrc-outfit-fit` |
| スカート・紐の貫通 | PhysBone コライダー不足 | `vrc-physbone` で脚などにコライダー追加 |
| 髪が動かない | Bone Proxy 未設定 / PhysBone root 不一致 | 階層を確認 |
| アップロード警告 | WriteDefaults 混在 / 参照切れ | `vrc-verify` へ |
| `error CS0246`（SDK 内） | SDK 要求の `com.unity.*` が `manifest.json` に欠落 | `Packages/com.vrchat.base/package.json` の `dependencies` を `manifest.json` へ追加 |
| `Packages/vpm-manifest.json` 有り | 旧 vrc-get レイアウト | Unity 依存が自動導入されないため上の対処が必要 |

`vrc-get` 導入直後のコンパイル失敗は `Assets/` ではなく `Packages/` の依存宣言不足が多い。

## 8. 委任の原則

同梱コマンドがある改変は各 `vrc-*` スキル（Inspector 値読取は `vrc-inspector`、軽量化は `vrc-optimize` 等）、対象外の構造変更（新規 PhysBone、コンタクト/SPS、MA メニュー部品組み替え、アニメーター編集）のみ `vrc-edit-script`、適用後は `vrc-verify`。判断に迷ったらまず読み取りで事実を揃える。推測でスクリプトを書かない。
