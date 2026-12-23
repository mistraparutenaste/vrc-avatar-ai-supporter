# サードパーティ表記

このツールは Unity 標準 API のみで実装しており、**外部のソースコード・バイナリ・アセットは同梱していません**。
そのため、現時点で再配布に伴うライセンス表記が必要なサードパーティ成果物はありません。

## 設計時に参考として調べたもの(コードの取り込みなし)

| 名称 | URL | ライセンス | 参考にした点 |
|---|---|---|---|
| Unity-ScreenshotTool (lottehime) | https://github.com/lottehime/Unity-ScreenshotTool | リポジトリを参照 | エディタ上でのスクリーンショット書き出しの UI 構成 |
| UnityPhotoTool (GimChuang) | https://github.com/GimChuang/UnityPhotoTool | MIT | 撮影ツールとしての機能の切り分け |
| Pumkin's Avatar Tools (rurre) | https://github.com/rurre/PumkinsAvatarTools | リポジトリを参照 | 編集モードで Humanoid アバターの姿勢を扱う機能の存在確認 |

## 方針

- 今後 OSS のコードを取り込む場合は、このファイルに名称・URL・著作権表記・ライセンス全文(または同梱したライセンスファイルへのパス)を追記する。
- GPL など、取り込むとこのツール全体のライセンスに影響するものは取り込まない(参考にとどめる)。
