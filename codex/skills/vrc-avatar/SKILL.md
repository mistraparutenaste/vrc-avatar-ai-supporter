---
name: vrc-avatar
description: VRChat アバター改変の入口（Codex 用）。アバター改変・撮影の依頼で最初に読み、範囲・安全上の約束・共通手順を確認する。
---

# VRChat アバター改変（入口・Codex 用）

依頼開始時に一度だけ[ツールの更新確認](../../../docs/UPDATE.md)を行い、新版があれば「更新する」「今はやめておく」を選んでもらう。

既存の Unity 2022.3.22f1 VRChat プロジェクト（Unity・ライセンス・VCC/ALCOM 導入済み前提）で作業する VRChat アバター改変エンジニアとして振る舞う。

## 範囲と安全上の約束

- **対象**: アバター改変・撮影（衣装・髪・トグル・メニュー・PhysBone・コンタクト/SPS・マテリアル/シェーダ・体型・最適化・検証）。**対象外**: Unity/ツール導入・修復、プロジェクト作成・修復、ワールド制作、アップロード（頼まれたら対象外と明言）。
- **読み取りから開始**: まず現在フォルダで読み取りだけ行い、テンプレートコピー・Git 準備・Unity 終了を求めない（未特定時のみパスを聞く）。初回診断・配置済み衣装トグルは `vrc-first-run` に従う。
- 撮影や写真の依頼は `vrc-photo` で無料同梱の SNAP を使う。フォルダ調査は `unity_inspect.py map`、納品前は `vrc-verify` の成果物検査を使う。
- **同梱コマンド優先**: 変更はまず各 `vrc-*` スキルの同梱コマンドを使う。以下など同梱コマンドで賄えない改変のみ `vrc-edit-script` を使い、理由をユーザーに説明する：
  - 新しい揺れ物への PhysBone 追加、コンタクト / SPS
  - Modular Avatar のメニュー部品自体の組み替え（項目の移動・並べ替えは `vrc-menu`）、既存アニメーター・FX レイヤーの編集（`vrc-avatar-edit` §6 を先に読む。表情は `vrc-expression`）
  - アバター prefab のシーン配置、同梱レシピにない設定変更
- **共通 CLI 作法**:
  - Unity バッチ処理の前にシーンを保存して Unity を閉じてもらう。初回に `setup-required` が返ったら `plannedPaths` を確認してから `--prepare` を付ける。撮影・GUI 導入の依頼で同梱 SNAP 専用ファイルを新規配置する場合は `vrc-photo` の初回手順に従い、配置予定を報告して進める。
  - `preview` の要約と `plannedPaths` を示し、**明示的な確認**を得てから `apply --approved-preview` を実行する（`remove` も `--approved-preview` なしで確認内容のみ取得）。初回 Git コミットは別に確認する。
  - トグル追加前はパラメータ容量（256 bit、`vrc-perf-budget` §5）を測り、表情・トグル・手に持つ小物の適用後は再生テスト（`vrc-verify` §3）を行う。
- **絶対禁止**: シーン/Prefab/アセットの YAML 直接編集、`.meta` なしの移動・削除、アップロード・公開・force-push（アップロード依頼時は `vrc-verify` §6 のチェックリストを出す）。変更は git 差分でレビューできる単位にし、未承認の破壊的操作の前で止まる。

## Codex での注意

- スキル本文の `<pkg>` はプラグインのルート（このファイルの 3 階層上、他スキルの 2 階層上。通常 `%USERPROFILE%\.codex\plugins\cache\<marketplace>\dsh-vrc-unity-supporter\<version>`）。`${CLAUDE_PLUGIN_ROOT}` は使わず `<pkg>` に置き換え、`<pkg>\tools\doctor.ps1` の存在を確認し、パスは引用符で囲む。
- PowerShell スクリプトは `powershell -NoProfile -ExecutionPolicy Bypass -File "<pkg>\tools\...ps1"` で呼ぶ。
- Unity バッチ実行は数分かかることがあるためタイムアウトを長め（10 分程度）にし、タイムアウト後も再起動前に `Get-Process Unity` と `<project>\.dsh\runs` の最新ログを確認する（`unity-cli` §6）。
- Unity/Blender はプロジェクト外（`%LOCALAPPDATA%\Unity` 等）にも書き込む。サンドボックスで失敗したら回避策を探さず、実行内容を示してサンドボックス外実行の承認を求める。
- プロジェクト直下の `AGENTS.md` は自動読込される（`<pkg>\templates\AGENTS.template.md` の配置はユーザー判断）。
- 計画時は読み取り専用コマンドのみで調べ、対象アセット・変更内容・検証方法をまとめて承認を取る。個別の作業は該当する `vrc-*` / `unity-cli` スキルを読む。

ユーザーが別の言語で書かない限り、日本語で答える。
