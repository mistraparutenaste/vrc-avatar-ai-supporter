# 撮影と成果物の検査

## AI に依頼する

Unity 2022.3（Built-in RP）のシーンに Humanoid アバターを配置し、保存して Unity を閉じます。プロジェクトを開いた Codex、DeepSeek Harness、Antigravity で次のように依頼します。

> このアバターを SNAP で撮影して。ピースで上半身、背景は透過、1080×1080 の PNG にして。

AI はシーンを調べ、初回は無料同梱の SNAP Avatar Photo Studio 1.0.0 と撮影スクリプトを配置します。複数の候補があればアバター名や階層パスで指定できます。撮影対象はプレビューシーン上の複製です。画像と結果ログは実行ごとに `.dsh/runs/<ID>/` に保存します。

初回は `--prepare` を付けずに実行すると、フォルダの .meta を含む作成予定ファイルが `plannedPaths` に表示されます。Assets と Packages に同じ GUID や SNAP のアセンブリが別の場所にあれば停止します。

導入済みの SNAP は、Editor と Poses の内容が検証済みの 1.0.0 または 0.11.0 と一致すればそのまま利用します。追加するのは撮影スクリプトとその .meta だけです。未確認の版や変更済みのファイルがあれば、上書きせずに止まります。

## GUI から撮影する

撮影の依頼後は Unity の **Tools → SNAP → Avatar Photo Studio** からいつでも操作できます。写真の仕上げも同じメニューにあります。AI を使わずに導入するには Unity を閉じ、配布 ZIP を展開した `Script` フォルダまたはリポジトリ直下で次を実行します。

```powershell
python -B tools/unity_snap.py install --project "C:\VRC\Project" --prepare
```

その後 Unity を開いてコンパイルが終わるのを待ちます。アバターを選び、ポーズと背景を設定して撮影します。[GUI の使い方](../templates/SNAP/Mistral/AvatarPhotoStudio/README.md)と[利用規約](../templates/SNAP/Mistral/AvatarPhotoStudio/LICENSE)を参照してください。SNAP の別途購入は不要です。サポートツールの MIT ライセンスは SNAP には適用されません。

## コマンドで確認する

パスは対象プロジェクトに合わせて置き換えます。いずれも JSON を返します。通常の map、qa、verify は読み取り専用です。撮影と `verify --unity` は保存後に Unity を閉じてから実行します。

```powershell
$project = "C:\VRC\Project"
python -B tools/unity_inspect.py map $project --depth 2
python -B tools/unity_inspect.py map $project --filter "Outfit"
python -B tools/blender_model.py qa "C:\Models\Ribbon.blend"
python -B tools/blender_model.py qa --project $project "Assets/Items/Ribbon.fbx" --max-triangles 5000
python -B tools/unity_inspect.py verify --project $project "Assets/Avatar.unity" "Assets/Items/Ribbon.fbx"
python -B tools/unity_inspect.py verify --project $project "Assets/Avatar.unity" --unity
python -B tools/unity_snap.py poses --project $project
python -B tools/unity_snap.py capture --project $project --scene "Assets/Avatar.unity" --pose 2 --frame upper --background transparent --width 1080 --height 1080 --prepare
```

- **構成**　`map` は Assets と Packages をフォルダごとに集計します。候補の調査には `report`、`hierarchy`、`refs` も使えます。
- **3D**　Blender の `build` は一時 FBX を別の Blender プロセスで再読込します。エラーが出た場合や、検査中に入力・出力が変わった場合は、既存の FBX と生成記録を置き換えません。検査結果は `exportQA` で確認できます。`qa` は Blender で .blend の元メッシュや FBX を読みます。モディファイア適用後の形は書き出した FBX で確認します。.dshmesh は `tools/requirements-dsh3d.txt` の環境で頂点・面・色と形状を調べます。空メッシュ、面積ゼロ、無効な座標、指定予算の超過は失敗します。`--sha256` で以前の出力との一致も確認できます。開口部や UV、ウェイトなどの警告は用途に応じて判断します。
- **Unity の成果物**　インポート後に `verify` で空ファイル、.meta の欠落・GUID 重複、Unity YAML の文書とローカル fileID、改行を含む GUID 参照を確認します。外部パッケージ由来で参照を解決できない場合、バイナリや 32 MiB 超で検査を省略した場合は警告します。`--strict` は警告でも終了コード 1 を返します。
- **Unity での読込**　`verify --unity` は Unity を起動し、シーンとプレハブのコンポーネントの欠落や参照切れを確認します。初回に `setup-required` が出たら予定を確認し、`--unity --prepare` で `Assets/DSH/Editor/DshVerify.cs` を配置します。通常のインポート時と同様に Unity はキャッシュや .meta を作成することがあります。指定ファイルの前後のハッシュが異なると失敗します。未解決 GUID の警告は別に残ります。
- **写真**　PNG を再読込し、サイズ、単色・全透明の画像、元シーンの変更を検査します。最後に実際の画像で見切れや貫通を確認してください。撮影オプションは [vrc-photo](../skills/vrc-photo/SKILL.md) にあります。
