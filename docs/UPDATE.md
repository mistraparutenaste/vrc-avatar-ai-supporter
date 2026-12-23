# サポートツールの更新確認

Codex、DeepSeek Harness、Antigravity でアバター作業を始めるとき、依頼ごとに一度だけ実行する。スキルの切り替えや確認への返答は同じ依頼に含める。通信禁止のときは省略する。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "<pkg>\tools\check-update.ps1"
```

`<pkg>` は実行中のスキルが属するパッケージのルート。GitHub の正式リリースとこのパッケージの版を比較する。Unity プロジェクトの情報は送らない。

## 新版がある場合だけ選択を求める

- `status` が `available` の場合だけ、`current`、`latest`、`releaseUrl` を使って次のように知らせる。同じ会話で見送った版は再通知しない。
- `up-to-date`、`unknown`、通信失敗、実行不可なら通知や再試行をせず、元の依頼を続ける。確認できなかったときは最新版と断定しない。

> アバターサポートツールの新版があります（v{current} → v{latest}）。[変更内容]({releaseUrl}) を確認できます。今すぐ更新しますか？
>
> 1. 更新する
> 2. 今はやめておく

選択 UI があればこの二択を出す。なければチャットで尋ねる。回答を待ち、明示的に「更新する」が選ばれるまでダウンロードも変更もしない。「今はやめておく」なら設定やファイルを変更せず、現在の版で元の依頼を続ける。

## 「更新する」が選ばれた場合

対象は今使っているアプリのサポートツールだけ。アバター、プロジェクト内の SNAP、Claude Code には触れない。提示した版と導入元を確認し、別の版への変更・ローカル編集の上書き・強制終了はしない。

- **ZIP 版**　`zipUrl` をプロジェクト外の新しい一時フォルダに取得し、`Get-FileHash -Algorithm SHA256` が `sha256` と一致してから展開する。`Script/package.json` の名前と版が一致したら、展開先の `Script/installer/setup-core.ps1` を読み込み、`Install-SetupPluginForAgent -AgentId codex -PackageRoot "<展開先>\Script" -SourceMode local` を実行する。Antigravity は `-AgentId antigravity` と既存の `-AntigravityTargetDir` を指定する。実行中の DSH は、終了後に展開先の `Installer.bat` で DSH だけを更新するよう案内する。
- **Git 版の Antigravity**　公式リポジトリのクリーンなプラグインだけを、提示したタグへ `git merge --ff-only` で更新する。**GitHub 版の Codex** は公式マーケットプレイスの対象版を確認してから [README の再導入手順](../README.md) を使う。
- 導入元が不明、ZIP やハッシュがない、照合失敗、権限不足などの場合は自動処理を止め、理由と公式リリースページを示す。更新後は導入先の版を確認し、必要なら新しい会話で元の作業を再開できるよう引き継ぐ。
