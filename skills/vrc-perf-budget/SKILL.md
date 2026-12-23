---
name: vrc-perf-budget
description: VRChat 性能ランク（PC/Mobile）の計測・判断と同期パラメータ容量（256 bit）の測定。
---

# 性能予算

依頼開始時に一度だけ[ツールの更新確認](../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

VRChat の Performance Rank は最弱項目で決まる静的解析。**目標は PC で Good（届かなければ Medium）、Mobile は Medium 以内**（Poor 以上はブロックされ、上限超過コンポーネントは丸ごと削除される）。

## 1. 上限値（完全な表は `assets/limits.json`）

ランク判定は手で表を見比べず必ず下の `rank` コマンドを使う。設計時の主な目安のみ記す：
- **PC Good**: Triangles 70,000 / Texture Memory 75 MB / Skinned Meshes 2 / Material Slots 8 / PhysBones 8（対象 Transform 64）/ Colliders 8 / Contacts 16 / Bones 150
- **Mobile Medium**: Triangles 15,000 / Texture Memory 25 MB / Material Slots 2 / PhysBones 6 / Contacts 8

詳細な全ランク・全項目は [assets/limits.json](assets/limits.json) を参照。

## 2. 数え方

Unity で元 Prefab を数え、ビルド前の参考値とする（MA / VRCFury / AAO 適用後の実値は VRChat SDK で確認）。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File `
  "<pkg>\tools\unity-run.ps1" -Project "C:\path\to\Project" `
  -Method "DSH.Editor.DshInspect.Perf"
python -B "<pkg>\tools\unity_inspect.py" rank "<project>\.dsh\runs\<run-id>\result.json" --prefab "<avatar>.prefab" --json
```

- `pc` / `mobile` ごとに `rank`、`limitedBy`、`toReach.reduce`、`notMeasured` が出る。`--prefab` で絞る（`--json` なしで 2 行要約）。三角形数だけ見るときは `{"triangles": 52000}` 等の JSON も渡せる。
- Read/Write 無効メッシュは `unreadableMeshes` に出る。Perf のテクスチャメモリは 1px=4B 概算で高めに出る（`vrc-optimize` の `read`/`try` は取込後サイズで実測）。未計測項目があれば添えて報告する。

## 3. よく効く改善（低コスト順）

1. **AAO Trace and Optimize** — 未使用ボーン/シェイプキー/メッシュ削除、自動統合（`vrc-optimize`）
2. **マテリアル統合** — 同一シェーダのマテリアルを統合（TexTransTool、`vrc-optimize` の `atlas`）
3. **メッシュ統合** — 自動統合で足りない場合は AAO の Merge Skinned Mesh を Unity で設定
4. **PhysBone 統合** — 分かれた PhysBone をまとめる（値・コライダー調整は `vrc-physbone`）
5. **テクスチャ縮小** — 1024 以下へ（TexTransTool、`vrc-optimize` の `textures`）
6. **ポリゴン削減** — 三角形数が `limitedBy` のときだけ Meshia で削減（`vrc-polygon`）

Quest（Android）版は `vrc-quest`（VRCQuestTools）を使う。

## 4. 判断の指針

| 状況 | 判断 |
|---|---|
| 改変で +5,000 tri 程度 | 多くは許容。まず現状を測る |
| Good 上限まで残り 10% 未満 | AAO 導入を提案（`vrc-optimize`） |
| Mobile 版も作る | 最初から 20,000 tri 上限で設計、`vrc-quest` の `try` で計測 |
| SPS を入れる | Contacts 8 個で Excellent 満杯（プラグ+ソケット 1 組で約 8） |

「測ってから言う」。改変前後を計測して差分を報告する。

## 5. パラメータ容量（256 bit）

同期パラメータ上限は **256 bit**（Bool 1 bit、Int/Float 8 bit、Local Only は非計上）。超過するとアップロード不可。トグル追加前に必ず測る：

```powershell
python -B "<pkg>\tools\unity_params.py" measure --project '<project>' --scene 'Assets/Avatar.unity' --avatar 'Avatar' --prepare
```

- 既定で SDK ビルド後コピーも数える（GPU 有り起動）。`unity.built.usedBits`、`byOwner`、`parameters`（bit 降順）が出る（`--no-build` はシーン上のみ）。
- 結果は `.dsh/params` に保存され、各コマンドの `preview` が `parameterBudget` を算出する（256 超過は `apply` 停止。シーン変更後は `stale` で再計測を促す）。
- **削減順**: (1) 自分専用トグルを Local Only 化 → (2) 排他衣装を複数 Bool ではなく 1 つの Int に統合 → (3) VRCFury Parameter Compressor → (4) 未使用ギミック削除。
