# Unity 6 への備え

2026-12-09 時点のメモ。VRChat がアップロードを受け付けるのは **2022.3.22f1** のまま（[公式の案内](https://creators.vrchat.com/sdk/upgrade/current-unity-version/)）。Unity 6 用の SDK の正式な告知はまだない。

## DSH 側の対応

- 対応版は `tools/unity-environment.ps1` の `Get-DshVrchatUnityVersion` にまとめた。`Get-DshUnityVersionSupport` は `supported` / `unity6`（6000.x）/ `other` を返す。
- `doctor.ps1` とセットアップ GUI は、Unity 6 のプロジェクトを WARN（改変はできるがアップロードは 2022.3.22f1）として扱う。
- Unity の実行は、もとからプロジェクトの `ProjectVersion.txt` に合う Editor を選ぶので、Unity 6 のプロジェクトは Unity 6 で開く。
- Unity 6 は、アップグレード後に初めてシーンを開いたとき `ProjectSettings/SceneTemplateSettings.json` に `PhysicsMaterial` を足す。ユーザーの変更ではないので、Unity が書き換えるファイルとして扱う（`UNITY_REWRITES`）。

## 6000.3.21f1 で試したこと

TestPro の複製（`ALCOM/Projects/TestPro-Unity6`、元の TestPro はそのまま）を 6000.3.21f1 にアップグレードして確かめた。

| 項目 | 結果 |
| --- | --- |
| `templates/Editor/*.cs` を Unity 6 のアセンブリでコンパイル | 通る。廃止 API の警告もない（`UNITY_EDITOR_DATA` を 6000.3.21f1 にして `tests/test_editor_helpers_compile.py`） |
| doctor | Unity 6 を WARN、Editor は 6000.3.21f1 を検出 |
| 衣装トグルの対象検出・プレビュー・適用・削除 | 通る |
| VRChat SDK の前処理（`--verify-sdk`） | 通る（SDK 3.10.6、MA 1.19.0、NDMF、AAO 1.9.23） |
| 再生テスト（`unity_playback.py test --auto`、描画あり） | 通る。lilToon の描画も問題なし |

## 見つかった問題（DSH の外）

- **VRCFury 1.1499.0〜1.1536.0 は 6000.3.21f1 でコンパイルできない。** `EditorChanges.cs` が `UNITY_6000_3_OR_NEWER` で `change.entityId` を使うが、6000.3.21f1 の `ChangeGameObjectOrComponentPropertiesEventArgs` には `instanceId` しかない。さらに `InstanceIDToObject` は廃止扱いで、VRCFury は警告をエラーにしているため、古い分岐に戻すだけでも通らない。試験用の複製ではこの1行だけ書き換えて進めた。VRCFury は別の Unity 6 のパッチ版を前提にしていると思われるので、VRChat が対応版を発表したら、その版で入れ直して確かめる。
- VRCFury は起動時に「failed to hook into some parts of Unity properly」と出す（`EditorGUIUtility.PingObject` のパッチ失敗）。改変と検証には影響しなかった。

## VRChat が Unity 6 に移ったらやること

1. `Get-DshVrchatUnityVersion` を新しい版にし、README 各言語・プラグイン説明・`rules/AGENTS.md`・`skills/vrc-avatar*` の版の記載を合わせる。
2. 新しい版の Editor で `tests/test_editor_helpers_compile.py` と、TestPro の複製での実機確認（上の表）をやり直す。
3. 2022.3.22f1 のプロジェクトをいつまで受け付けるかを決める。
